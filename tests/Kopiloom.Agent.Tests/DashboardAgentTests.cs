using Kopiloom.Core.Tests;
using Kopiloom.Protocol;

namespace Kopiloom.Agent.Tests;

/// <summary>The requests the dashboard and Explorer's menu send, against a real agent process.</summary>
public sealed class DashboardAgentTests : IDisposable
{
    readonly TempFolder temp = new();
    readonly AgentHost agent;
    readonly string src, dst;

    public DashboardAgentTests()
    {
        agent = new AgentHost(temp);
        src = temp.Sub("src");
        dst = temp.Sub("dst");
    }

    public void Dispose()
    {
        agent.Dispose();
        temp.Dispose();
    }

    static async Task<JobSnapshot> SnapshotAsync(AgentClient client, long id)
    {
        var watch = new TaskCompletionSource<JobSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Snapshot += e => { if (e.Jobs.FirstOrDefault(j => j.Id == id) is { } s) watch.TrySetResult(s); };
        await client.RequestAsync<OkResponse>(new WatchRequest(id));
        return await watch.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Failed_files_can_be_listed_skipped_and_retried_one_by_one()
    {
        for (int i = 0; i < 20; i++) Tree.Write(src, $@"d{i % 4}\f{i}.txt", 500 + i);
        Tree.Write(dst, @"src\d0\f0.txt", 7, seed: 3);
        Tree.Write(dst, @"src\d1\f1.txt", 8, seed: 3);
        agent.Start();
        using var client = await agent.ConnectAsync();
        long id = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst, Conflict: JobConflict.LeaveFailed))).JobId;
        Assert.Equal(JobStatus.DoneWithErrors, (await AgentHost.WaitForAsync(client, id, AgentHost.Finished)).Status);

        var details = (await client.RequestAsync<JobDetailsResponse>(new GetJobDetailsRequest(id))).Details;
        Assert.Equal([@"src\d0", @"src\d1", @"src\d2", @"src\d3"], details.Folders.Select(f => f.Name));
        Assert.Equal(20, details.Info.TotalFiles);
        Assert.Equal(2, details.Info.FailedItems);

        var failed = (await client.RequestAsync<ItemsResponse>(new ListItemsRequest(id, ItemFilter.Failed, null, 0, 100))).Items;
        Assert.Equal(2, failed.Count);
        var first = failed.Single(f => f.Path == @"src\d0\f0.txt");
        var second = failed.Single(f => f.Path == @"src\d1\f1.txt");

        await client.RequestAsync<OkResponse>(new SkipRequest(id, [first.Id]));
        Assert.Equal(JobStatus.DoneWithErrors, (await AgentHost.WaitForAsync(client, id, AgentHost.Finished)).Status);
        await client.RequestAsync<OkResponse>(new RetryRequest(id, JobConflict.Overwrite, [second.Id]));
        var done = await AgentHost.WaitForAsync(client, id, AgentHost.Finished);

        Assert.Equal(JobStatus.Done, done.Status);
        Assert.Equal(1, done.SkippedFiles);
        Assert.Equal(7, new FileInfo(Path.Combine(dst, @"src\d0\f0.txt")).Length);
        Assert.Equal(501, new FileInfo(Path.Combine(dst, @"src\d1\f1.txt")).Length);

        await client.RequestAsync<OkResponse>(new RemoveJobsRequest([id]));
        Assert.DoesNotContain((await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs, j => j.Id == id);
        Assert.True(File.Exists(Path.Combine(dst, @"src\d3\f3.txt")));
    }

    [Fact]
    public async Task A_file_in_the_way_waits_for_an_answer_sent_through_the_agent()
    {
        for (int i = 0; i < 10; i++) Tree.Write(src, $"f{i}.txt", 100 + i);
        Tree.Write(dst, @"src\f4.txt", 7, seed: 3);
        agent.Start();
        using var client = await agent.ConnectAsync();
        long id = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst, Conflict: JobConflict.Ask))).JobId;

        JobSnapshot snapshot;
        do snapshot = await SnapshotAsync(client, id);
        while (snapshot.ConflictCount == 0 && snapshot.Status == JobStatus.Running);
        Assert.Equal(1, snapshot.ConflictCount);
        Assert.Equal(@"src\f4.txt", snapshot.Conflict!.Path);
        Assert.Equal(7, snapshot.Conflict.DestinationSize);

        await client.RequestAsync<OkResponse>(new ResolveConflictRequest(id, snapshot.Conflict.ItemId, JobConflict.Overwrite, ForAll: false));
        Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, id, AgentHost.Finished)).Status);
        Assert.Equal(104, new FileInfo(Path.Combine(dst, @"src\f4.txt")).Length);
    }

    [Fact]
    public async Task New_jobs_take_their_defaults_from_the_settings_and_a_reload()
    {
        Tree.Write(src, "a.txt", 100);
        agent.WriteSettings(new KopiloomSettings { DefaultWorkers = 3, VerifyByDefault = true, DefaultConflict = JobConflict.Overwrite });
        agent.Start();
        using var client = await agent.ConnectAsync();

        long first = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], temp.Sub("one")))).JobId;
        var d1 = (await client.RequestAsync<JobDetailsResponse>(new GetJobDetailsRequest(first))).Details;
        Assert.Equal((3, true, JobConflict.Overwrite), (d1.Workers, d1.Verify, d1.Conflict));

        agent.WriteSettings(new KopiloomSettings { DefaultWorkers = 5 });
        await client.RequestAsync<OkResponse>(new ReloadSettingsRequest());
        long second = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], temp.Sub("two")))).JobId;
        var d2 = (await client.RequestAsync<JobDetailsResponse>(new GetJobDetailsRequest(second))).Details;
        Assert.Equal((5, false, JobConflict.Ask), (d2.Workers, d2.Verify, d2.Conflict));
    }

    [Fact]
    public async Task A_job_added_to_the_queue_waits_for_the_jobs_ahead()
    {
        for (int i = 0; i < 3; i++) Tree.Write(src, $"big{i}.bin", 48 << 20);
        string other = temp.Sub("other");
        Tree.Write(other, "small.txt", 100);
        agent.Start();
        using var client = await agent.ConnectAsync();
        long ahead = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst, Workers: 1))).JobId;
        long queued = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [other], temp.Sub("dst2"), AfterOthers: true))).JobId;

        var snapshot = await SnapshotAsync(client, queued);
        Assert.Equal(JobStatus.Queued, snapshot.Status);
        Assert.Equal(ahead, snapshot.QueuedBehind);
        Assert.True(snapshot.AfterOthers);

        Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, queued, AgentHost.Finished)).Status);
        var aheadJob = (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs.Single(j => j.Id == ahead);
        var queuedJob = (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs.Single(j => j.Id == queued);
        Assert.Equal(JobStatus.Done, aheadJob.Status);
        Assert.True(queuedJob.FinishedUtc >= aheadJob.FinishedUtc);
    }

    [Fact]
    public async Task Items_from_Explorer_that_arrive_together_open_one_picker()
    {
        var paths = Enumerable.Range(0, 4).Select(i => Tree.Write(src, $"f{i}.txt", 10 + i)).ToList();
        agent.Start();
        var clients = new List<AgentClient>();
        for (int i = 0; i < paths.Count; i++) clients.Add(await agent.ConnectAsync());
        try
        {
            var answers = await Task.WhenAll(paths.Select((p, i) => clients[i].RequestAsync<Response>(new PickDestinationRequest(JobOperation.Move, p))));

            var group = Assert.Single(answers.OfType<PickDestinationResponse>());
            Assert.Equal(JobOperation.Move, group.Operation);
            Assert.Equal(paths.Order(), group.Paths.Order());
            Assert.Equal(paths.Count - 1, answers.Count(a => a is OkResponse));
        }
        finally
        {
            foreach (var c in clients) c.Dispose();
        }
    }

    [Fact]
    public async Task Copied_items_are_pasted_as_one_job_and_a_cut_is_forgotten_after_its_paste()
    {
        string a = Tree.Write(src, "a.txt", 100), b = Tree.Write(src, @"sub\b.txt", 200);
        agent.Start();
        using var client = await agent.ConnectAsync();
        await Assert.ThrowsAsync<AgentException>(() => client.RequestAsync<StartJobResponse>(new PasteRequest(dst)));

        await client.RequestAsync<OkResponse>(new ClipboardRequest(JobOperation.Copy, a));
        await client.RequestAsync<OkResponse>(new ClipboardRequest(JobOperation.Copy, Path.Combine(src, "sub")));
        long copy = (await client.RequestAsync<StartJobResponse>(new PasteRequest(dst))).JobId;
        Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, copy, AgentHost.Finished)).Status);
        Assert.True(File.Exists(Path.Combine(dst, "a.txt")) && File.Exists(Path.Combine(dst, @"sub\b.txt")));

        string moved = temp.Sub("moved");
        await client.RequestAsync<OkResponse>(new ClipboardRequest(JobOperation.Move, a));
        long move = (await client.RequestAsync<StartJobResponse>(new PasteRequest(moved))).JobId;
        Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, move, AgentHost.Finished)).Status);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(Path.Combine(moved, "a.txt")));
        await Assert.ThrowsAsync<AgentException>(() => client.RequestAsync<StartJobResponse>(new PasteRequest(temp.Sub("again"))));
    }

    [Fact]
    public async Task Stopping_for_an_update_leaves_jobs_to_resume_at_the_next_start()
    {
        for (int i = 0; i < 4; i++) Tree.Write(src, $"big{i}.bin", 48 << 20);
        var expected = Tree.Snapshot(src);
        agent.Start();
        long id;
        using (var client = await agent.ConnectAsync())
        {
            id = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst, Workers: 1))).JobId;
            await Task.Delay(300);
            await client.RequestAsync<OkResponse>(new ShutdownRequest(KeepJobsActive: true));
        }
        for (int i = 0; i < 200 && !agent.HasExited; i++) await Task.Delay(100);
        Assert.True(agent.HasExited);

        agent.Start();
        using (var client = await agent.ConnectAsync())
            Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, id, AgentHost.Finished)).Status);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }
}
