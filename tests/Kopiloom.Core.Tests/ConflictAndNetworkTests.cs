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
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, ConflictPolicy.LeaveFailed));

        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.DoneWithErrors, state);
        Assert.Equal(before, File.ReadAllBytes(existing));
        Assert.Contains("already at the destination", journal.LoadItems(id).Single(i => i.Rel == "a.txt").Error);
    }

    [Fact]
    public async Task Retrying_a_conflict_with_overwrite_replaces_the_file()
    {
        var (file, existing) = Conflicting(Older);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, ConflictPolicy.LeaveFailed));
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
    public async Task Asking_sets_conflicts_aside_copies_the_rest_and_applies_each_answer()
    {
        for (int i = 0; i < 30; i++) Tree.Write(src, $"f{i:00}.txt", 100 + i);
        Tree.Write(dst, @"src\f03.txt", 7, seed: 5);
        Tree.Write(dst, @"src\f10.txt", 8, seed: 5);
        Tree.Write(dst, @"src\f20.txt", 9, seed: 5);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, ConflictPolicy.Prompt, workers: 2));
        using var runner = new JobRunner(journal, id, Engine.Settings());
        var run = runner.RunAsync(CancellationToken.None);

        for (int i = 0; i < 500 && (runner.Progress.ConflictCount < 3 || runner.Progress.DoneFiles < 27); i++) await Task.Delay(10);
        Assert.Equal(3, runner.Progress.ConflictCount);
        Assert.Equal(27, runner.Progress.DoneFiles);
        Assert.False(run.IsCompleted);
        var first = runner.Progress.Conflicts[0];
        Assert.Equal(@"src\f03.txt", first.Path);
        Assert.Equal((103L, 7L), (first.SourceSize, first.DestinationSize));

        Assert.Equal(1, runner.Resolve(first.ItemId, ConflictPolicy.KeepBoth, forAll: false));
        Assert.Throws<InvalidOperationException>(() => runner.Resolve(first.ItemId, ConflictPolicy.Skip, forAll: false));
        Assert.Equal(2, runner.Resolve(null, ConflictPolicy.Overwrite, forAll: true));
        var state = await run;

        Assert.Equal(JobState.Done, state);
        Assert.Equal(7, new FileInfo(Path.Combine(dst, @"src\f03.txt")).Length);
        Assert.Equal(103, new FileInfo(Path.Combine(dst, @"src\f03 (2).txt")).Length);
        Assert.Equal(110, new FileInfo(Path.Combine(dst, @"src\f10.txt")).Length);
        Assert.Equal(120, new FileInfo(Path.Combine(dst, @"src\f20.txt")).Length);
        Assert.Equal(ConflictPolicy.Overwrite, journal.GetJob(id)!.Options.Conflict);
    }

    [Fact]
    public async Task Pausing_with_many_files_queued_stops_promptly_and_resumes_the_rest()
    {
        for (int i = 0; i < 2000; i++) Tree.Write(src, $@"d{i % 20}\f{i}.txt", 50);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, workers: 2));
        using var pause = new CancellationTokenSource();
        var settings = Engine.Settings(new ActAt(CrashPoint.AfterPlacedRecord, _ => pause.Cancel(), skip: 10));

        JobState state;
        JobProgress progress;
        using (var runner = new JobRunner(journal, id, settings))
        {
            state = await runner.RunAsync(pause.Token);
            progress = runner.Progress;
        }

        Assert.Equal(JobState.Paused, state);
        Assert.True(progress.DoneFiles < 100, $"{progress.DoneFiles} files were copied after the pause.");
        var (resumed, _) = await Engine.Run(journal, id);
        Assert.Equal(JobState.Done, resumed);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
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
