using Kopiloom.Core;

namespace Kopiloom.Core.Tests;

public sealed class ConflictAndNetworkTests : IDisposable
{
    readonly TempFolder temp = new();
    readonly Journal journal;
    readonly string src, dst;

    public ConflictAndNetworkTests()
    {
        journal = new Journal(temp.Sub("journal.db"));
        src = temp.Sub("src");
        dst = temp.Sub("dst");
    }

    public void Dispose()
    {
        journal.Dispose();
        temp.Dispose();
    }

    (string SourceFile, string Existing) Conflicting(DateTime existingTime)
    {
        string file = Tree.Write(src, "a.txt", 100, seed: 1, lastWriteUtc: new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        string existing = Tree.Write(Path.Combine(dst, "src"), "a.txt", 50, seed: 2, lastWriteUtc: existingTime);
        return (file, existing);
    }

    static readonly DateTime Older = new(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime Newer = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Ask_leaves_the_file_failed_and_the_existing_file_untouched()
    {
        var (_, existing) = Conflicting(Older);
        byte[] before = File.ReadAllBytes(existing);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, ConflictPolicy.Ask));

        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.DoneWithErrors, state);
        Assert.Equal(before, File.ReadAllBytes(existing));
        Assert.Contains("already at the destination", journal.LoadItems(id).Single(i => i.Rel == "a.txt").Error);
    }

    [Fact]
    public async Task Retrying_a_conflict_with_overwrite_replaces_the_file()
    {
        var (file, existing) = Conflicting(Older);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, ConflictPolicy.Ask));
        await Engine.Run(journal, id);

        Assert.Equal(1, journal.ResetFailed(id, ConflictPolicy.Overwrite));
        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(existing));
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip, false)]
    [InlineData(ConflictPolicy.Overwrite, true)]
    public async Task Skip_keeps_and_overwrite_replaces(ConflictPolicy policy, bool replaced)
    {
        var (file, existing) = Conflicting(Newer);
        var (state, _) = await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, policy)));

        Assert.Equal(JobState.Done, state);
        Assert.Equal(replaced, File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(existing)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Overwrite_if_older_replaces_only_older_files(bool existingIsOlder)
    {
        var (file, existing) = Conflicting(existingIsOlder ? Older : Newer);
        var (state, _) = await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, ConflictPolicy.OverwriteIfOlder)));

        Assert.Equal(JobState.Done, state);
        Assert.Equal(existingIsOlder, File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(existing)));
    }

    [Fact]
    public async Task Keep_both_copies_under_a_free_name()
    {
        var (file, existing) = Conflicting(Older);
        byte[] before = File.ReadAllBytes(existing);

        var (state, _) = await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, ConflictPolicy.KeepBoth)));

        Assert.Equal(JobState.Done, state);
        Assert.Equal(before, File.ReadAllBytes(existing));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(dst, "src", "a (2).txt")));
    }

    [Fact]
    public async Task Losing_the_source_mid_job_waits_and_then_finishes_without_errors()
    {
        for (int i = 0; i < 20; i++) Tree.Write(src, $"f{i:00}.txt", 2000 + i);
        var expected = Tree.Snapshot(src);
        string away = temp.Sub("away");
        bool sawWaiting = false;
        JobRunner? runner = null;

        var cutOff = new ActAt(CrashPoint.AfterRename, item =>
        {
            Directory.Move(src, away);
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 100 && !sawWaiting; i++)
                {
                    sawWaiting |= runner!.Progress.WaitingFor is not null;
                    await Task.Delay(10);
                }
                Directory.Move(away, src);
            });
        }, skip: 4);

        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));
        runner = new JobRunner(journal, id, Engine.Settings(cutOff));
        JobState state;
        using (runner) state = await runner.RunAsync(CancellationToken.None);

        Assert.True(sawWaiting);
        Assert.Equal(JobState.Done, state);
        Assert.All(journal.LoadItems(id), i => Assert.Equal(0, i.Attempts));
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Cancelling_pauses_the_job_and_running_it_again_finishes()
    {
        for (int i = 0; i < 30; i++) Tree.Write(src, $"f{i:00}.bin", 300_000);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));
        using var cts = new CancellationTokenSource();

        var pauseAfterFive = new ActAt(CrashPoint.AfterRename, _ => cts.Cancel(), skip: 4);
        using (var runner = new JobRunner(journal, id, Engine.Settings(pauseAfterFive)))
            Assert.Equal(JobState.Paused, await runner.RunAsync(cts.Token));
        Assert.Equal(JobState.Paused, journal.GetJob(id)!.State);

        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }
}
