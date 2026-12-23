using System.Text.Json;
using Kopiloom.Core.Tests;
using Kopiloom.Protocol;
using Xunit.Abstractions;

namespace Kopiloom.Agent.Tests;

public sealed class ProtocolTests
{
    public static TheoryData<Message> Messages() =>
    [
        new StartJobRequest(JobOperation.Move, [@"\\server\share\a", @"C:\b"], @"D:\dest", 8, true, JobConflict.KeepBoth) { Id = 3 },
        new ListJobsRequest { Id = 1 },
        new PauseRequest(null),
        new RetryRequest(5, JobConflict.Overwrite),
        new WatchRequest(7),
        new ErrorResponse("Source not found") { Id = 9 },
        new StartJobResponse(12, true),
        new JobsResponse([new JobInfo(1, JobOperation.Copy, ["a"], "b", JobStatus.Queued, DateTime.UtcNow, null)]),
        new StartJobRequest(JobOperation.Copy, ["a"], "b", AfterOthers: true),
        new SkipRequest(4, [1L << 32, (1L << 32) + 5]),
        new RetryRequest(4, null, [7]),
        new GetJobDetailsRequest(3),
        new ListItemsRequest(3, ItemFilter.Failed, "sub", 500, 500),
        new RemoveJobsRequest([1, 2]),
        new ReloadSettingsRequest(),
        new ShutdownRequest(KeepJobsActive: true),
        new PickDestinationRequest(JobOperation.Move, @"C:\a"),
        new ClipboardRequest(JobOperation.Copy, @"C:\a"),
        new PasteRequest(@"D:\b"),
        new ResolveConflictRequest(3, 1L << 32, JobConflict.KeepBoth, ForAll: true),
        new PickDestinationResponse(JobOperation.Copy, [@"C:\a", @"C:\b"]),
        new ItemsResponse([new JobItem(9, @"src\a.txt", false, 100, ItemStatus.Failed, "Access is denied.", null)], 1),
        new JobDetailsResponse(new JobDetails(
            new JobInfo(1, JobOperation.Move, ["a"], "b", JobStatus.Done, DateTime.UtcNow, DateTime.UtcNow) { TotalFiles = 3, DoneBytes = 7 },
            8, true, JobConflict.Skip, [new FolderProgress(@"src\sub", false, 3, 30, 1, 10, 1)], 2)),
        new SnapshotEvent([new JobSnapshot { Id = 2, Operation = JobOperation.Copy, Sources = ["a"], Destination = "b", Status = JobStatus.Running,
            TotalBytes = 10, DoneBytes = 4, WaitingFor = @"\\server\share", Current = ["a\\x.bin"], QueuedBehind = 1, AfterOthers = true,
            ConflictCount = 2, Conflict = new ConflictQuestion(9, @"src\a.txt", @"D:\dst\src\a.txt", 10, DateTime.UtcNow, 20, DateTime.UtcNow) }]),
    ];

    [Theory]
    [MemberData(nameof(Messages))]
    public void Every_message_survives_a_round_trip(Message message)
    {
        string json = JsonSerializer.Serialize(message, ProtocolJson.Default.Message);
        var back = JsonSerializer.Deserialize(json, ProtocolJson.Default.Message)!;

        Assert.Equal(message.GetType(), back.GetType());
        Assert.Equal(json, JsonSerializer.Serialize(back, ProtocolJson.Default.Message));
    }
}

public sealed class AgentTests : IDisposable
{
    readonly TempFolder temp = new();
    readonly ITestOutputHelper output;
    readonly AgentHost agent;
    readonly string src, dst;

    public AgentTests(ITestOutputHelper output)
    {
        this.output = output;
        agent = new AgentHost(temp);
        src = temp.Sub("src");
        dst = temp.Sub("dst");
    }

    public void Dispose()
    {
        agent.Dispose();
        temp.Dispose();
    }

    /// <summary>Small files and a few large ones, so a kill often lands inside a large file.</summary>
    void MakeSource(int largeFiles = 4, int largeSize = 48 << 20)
    {
        for (int i = 0; i < 200; i++) Tree.Write(src, $@"d{i % 10}\f{i}.bin", 1000 + i * 37);
        for (int i = 0; i < largeFiles; i++) Tree.Write(src, $"large{i}.bin", largeSize + i * 4321);
    }

    [Fact]
    public async Task A_copy_through_the_agent_finishes_and_matches()
    {
        MakeSource();
        var expected = Tree.Snapshot(src);
        agent.Start();
        using var client = await agent.ConnectAsync();

        var started = await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst));
        var job = await AgentHost.WaitForAsync(client, started.JobId, AgentHost.Finished);

        Assert.Equal(JobStatus.Done, job.Status);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Watching_a_job_streams_snapshots_until_it_is_done()
    {
        MakeSource();
        agent.Start();
        using var client = await agent.ConnectAsync();
        var snapshots = new List<JobSnapshot>();
        var done = new TaskCompletionSource();
        client.Snapshot += e =>
        {
            lock (snapshots) snapshots.AddRange(e.Jobs);
            if (e.Jobs.Any(j => j.IsFinished)) done.TrySetResult();
        };

        var started = await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst));
        await client.RequestAsync<OkResponse>(new WatchRequest(started.JobId));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(60));

        lock (snapshots)
        {
            Assert.All(snapshots, s => Assert.Equal(started.JobId, s.Id));
            Assert.Equal(JobStatus.Done, snapshots[^1].Status);
            Assert.Equal(snapshots[^1].TotalBytes, snapshots[^1].DoneBytes);
        }
    }

    [Fact]
    public async Task Pause_then_resume_finishes_and_cancel_removes_part_files()
    {
        MakeSource(largeFiles: 6, largeSize: 96 << 20);
        var expected = Tree.Snapshot(src);
        agent.Start();
        using var client = await agent.ConnectAsync();

        long id = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst, Workers: 2))).JobId;
        await Task.Delay(150);
        await client.RequestAsync<OkResponse>(new PauseRequest(id));
        await AgentHost.WaitForAsync(client, id, s => s is JobStatus.Paused || AgentHost.Finished(s));
        await client.RequestAsync<OkResponse>(new ResumeRequest(id));
        Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, id, AgentHost.Finished)).Status);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));

        string dst2 = temp.Sub("dst2");
        long second = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst2, Workers: 2))).JobId;
        await Task.Delay(150);
        await client.RequestAsync<OkResponse>(new CancelRequest(second));
        Assert.Equal(JobStatus.Cancelled, (await AgentHost.WaitForAsync(client, second, AgentHost.Finished)).Status);
        Assert.Empty(Directory.Exists(dst2) ? Directory.EnumerateFiles(dst2, "*" + Core.JobRunner.PartSuffix, SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task Jobs_on_the_same_disk_run_one_after_another()
    {
        MakeSource(largeFiles: 4, largeSize: 96 << 20);
        agent.Start();
        using var client = await agent.ConnectAsync();

        long first = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], temp.Sub("a"), Workers: 1))).JobId;
        long second = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], temp.Sub("b"), Workers: 1))).JobId;
        var jobs = (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs;

        Assert.Equal(JobStatus.Queued, jobs.Single(j => j.Id == second).Status);
        Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, first, AgentHost.Finished)).Status);
        Assert.Equal(JobStatus.Done, (await AgentHost.WaitForAsync(client, second, AgentHost.Finished)).Status);
    }

    [Fact]
    public async Task Watching_all_jobs_includes_one_that_just_finished()
    {
        MakeSource(largeFiles: 1, largeSize: 1 << 20);
        agent.Start();
        using var client = await agent.ConnectAsync();
        long id = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst))).JobId;
        await AgentHost.WaitForAsync(client, id, AgentHost.Finished);

        var first = new TaskCompletionSource<SnapshotEvent>();
        client.Snapshot += e => first.TrySetResult(e);
        await client.RequestAsync<OkResponse>(new WatchRequest(null));

        var snapshot = await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(snapshot.Jobs, j => j.Id == id && j.Status == JobStatus.Done);
    }

    [Fact]
    public async Task Not_now_at_logon_pauses_interrupted_jobs_instead_of_resuming_them()
    {
        MakeSource(largeFiles: 6, largeSize: 96 << 20);
        agent.Start();
        long id;
        using (var client = await agent.ConnectAsync())
        {
            id = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [src], dst, Workers: 1))).JobId;
            await Task.Delay(200);
        }
        agent.Kill();

        agent.Start(logon: true);
        using (var client = await agent.ConnectAsync())
        {
            Assert.Equal(JobStatus.Interrupted, (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs.Single(j => j.Id == id).Status);
            await client.RequestAsync<OkResponse>(new PauseRequest(null, InterruptedOnly: true));
            await Task.Delay(TimeSpan.FromSeconds(11));
            Assert.Equal(JobStatus.Paused, (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs.Single(j => j.Id == id).Status);
        }
    }

    [Fact]
    public async Task A_missing_source_is_refused()
    {
        agent.Start();
        using var client = await agent.ConnectAsync();

        var e = await Assert.ThrowsAsync<AgentException>(() =>
            client.RequestAsync<StartJobResponse>(new StartJobRequest(JobOperation.Copy, [temp.Sub("nothing-here")], dst)));
        Assert.Contains("Source not found", e.Message);
    }

    /// <summary>The kill harness: kills the agent at random moments, starts it again each time, and checks
    /// the job finishes by itself with the destination matching the source. Set <c>KOPILOOM_KILLS</c> for
    /// a longer run.</summary>
    [Theory]
    [InlineData(JobOperation.Copy)]
    [InlineData(JobOperation.Move)]
    public async Task Killing_the_agent_again_and_again_loses_nothing(JobOperation operation)
    {
        int kills = int.TryParse(Environment.GetEnvironmentVariable("KOPILOOM_KILLS"), out int k) ? k : 8;
        // About one large file per two kills, so the job is still running when the later kills land.
        MakeSource(largeFiles: Math.Max(4, kills / 2), largeSize: 64 << 20);
        var expected = Tree.Snapshot(src);
        var random = new Random(operation == JobOperation.Copy ? 1 : 2);

        agent.Start();
        long id;
        using (var client = await agent.ConnectAsync())
            id = (await client.RequestAsync<StartJobResponse>(new StartJobRequest(operation, [src], dst, Workers: 4))).JobId;

        int killedWhileRunning = 0;
        for (int i = 0; i < kills; i++)
        {
            await Task.Delay(random.Next(20, 250));
            using (var client = await agent.ConnectAsync())
            {
                var job = (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs.Single(j => j.Id == id);
                if (AgentHost.Finished(job.Status)) break;
            }
            agent.Kill();
            killedWhileRunning++;
            agent.Start();
        }

        using (var client = await agent.ConnectAsync())
        {
            var status = (await AgentHost.WaitForAsync(client, id, AgentHost.Finished)).Status;
            if (status != JobStatus.Done)
            {
                var failed = (await client.RequestAsync<ErrorsResponse>(new GetErrorsRequest(id))).Items;
                Assert.Fail($"The job ended {status}: " + string.Join("; ", failed.Select(f => $"{f.Path}: {f.Error}")));
            }
        }

        output.WriteLine($"{operation}: the agent was killed {killedWhileRunning} time(s) while the job ran.");
        Assert.True(killedWhileRunning > 0, "The job finished before the first kill; make the source larger.");
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
        Assert.Empty(Directory.EnumerateFiles(dst, "*" + Core.JobRunner.PartSuffix, SearchOption.AllDirectories));
        if (operation == JobOperation.Move) Assert.False(Directory.Exists(src));
    }
}
