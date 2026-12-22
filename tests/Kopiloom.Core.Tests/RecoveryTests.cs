using Kopiloom.Core;

namespace Kopiloom.Core.Tests;

/// <summary>One test per row of the recovery table in the plan: crash at a point, resume, check the result.</summary>
public sealed class RecoveryTests : IDisposable
{
    const int LargeSize = 1 << 20;

    readonly TempFolder temp = new();
    readonly Journal journal;
    readonly string src, dst;

    public RecoveryTests()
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

    static Func<ItemRecord, bool> Named(string rel) => i => i.Rel == rel;

    [Fact]
    public async Task Move_resumed_after_source_folders_were_removed_but_not_recorded_finishes_cleanly()
    {
        Tree.Mixed(src);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Move, src, dst));
        var (first, _) = await Engine.Run(journal, id, Engine.Settings(allowRename: false));
        Assert.Equal(JobState.Done, first);
        Assert.False(Directory.Exists(src));

        // As if the agent was killed after deleting the source folders and before their records were written.
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={journal.Path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"UPDATE items SET state = {(int)ItemState.Pending} WHERE job_id = {id} AND is_dir = 1";
            Assert.True(cmd.ExecuteNonQuery() > 1);
        }
        journal.SetJobState(id, JobState.Active);

        var (state, progress) = await Engine.Run(journal, id, Engine.Settings(allowRename: false));

        Assert.Equal(JobState.Done, state);
        Assert.Equal(0, progress.FailedItems);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Crash_mid_file_resumes_from_the_last_durable_offset()
    {
        Tree.Write(src, "large.bin", LargeSize);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));

        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterCheckpoint, skip: 2)));
        var item = journal.LoadItems(id).Single(i => i.Rel == "large.bin");
        Assert.Equal(ItemState.Copying, item.State);
        Assert.Equal(3 * 128 * 1024, item.Durable);

        var (state, progress) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Assert.Equal(LargeSize - item.Durable, progress.TransferredBytes);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Crash_mid_file_then_source_change_copies_the_file_again()
    {
        Tree.Write(src, "large.bin", LargeSize);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));
        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterCheckpoint, skip: 2)));

        Tree.Write(src, "large.bin", LargeSize + 5000, seed: 7);
        var expected = Tree.Snapshot(src);
        var (state, progress) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Assert.Equal(LargeSize + 5000, progress.TransferredBytes);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Crash_mid_file_with_the_part_file_gone_copies_the_file_again()
    {
        Tree.Write(src, "large.bin", LargeSize);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));
        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterCheckpoint, skip: 2)));

        File.Delete(Path.Combine(dst, "src", "large.bin" + JobRunner.PartSuffix));
        var (state, progress) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Assert.Equal(LargeSize, progress.TransferredBytes);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Theory]
    [InlineData("large.bin")]
    [InlineData("small.txt")]
    public async Task Crash_before_the_rename_finishes_the_part_file(string name)
    {
        Tree.Write(src, "large.bin", LargeSize);
        Tree.Write(src, "small.txt", 5000);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));

        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.BeforeRename, Named(name))));
        Assert.True(File.Exists(Path.Combine(dst, "src", name + JobRunner.PartSuffix)));
        Assert.False(File.Exists(Path.Combine(dst, "src", name)));

        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Crash_between_the_rename_and_its_record_accepts_the_placed_file()
    {
        Tree.Write(src, "large.bin", LargeSize);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));

        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterRename)));
        Assert.Equal(ItemState.Copying, journal.LoadItems(id).Single(i => i.Rel == "large.bin").State);

        var (state, progress) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Assert.Equal(0, progress.TransferredBytes);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Move_crash_after_the_placed_record_deletes_the_source_on_resume()
    {
        Tree.Write(src, "large.bin", LargeSize);
        Tree.Write(src, "small.txt", 5000);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Move, src, dst));

        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterPlacedRecord, Named("large.bin")), allowRename: false));
        Assert.Equal(ItemState.Placed, journal.LoadItems(id).Single(i => i.Rel == "large.bin").State);
        Assert.True(File.Exists(Path.Combine(src, "large.bin")));

        var (state, progress) = await Engine.Run(journal, id, Engine.Settings(allowRename: false));

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
        Assert.False(Directory.Exists(src));
        Assert.True(progress.TransferredBytes < LargeSize);
    }

    [Fact]
    public async Task Move_crash_after_deleting_the_source_finishes_without_errors()
    {
        Tree.Write(src, "large.bin", LargeSize);
        Tree.Write(src, "small.txt", 5000);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Move, src, dst));

        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterSourceDelete, Named("large.bin")), allowRename: false));
        Assert.False(File.Exists(Path.Combine(src, "large.bin")));

        var (state, _) = await Engine.Run(journal, id, Engine.Settings(allowRename: false));

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
        Assert.False(Directory.Exists(src));
    }

    [Fact]
    public async Task Crash_mid_file_with_source_and_part_gone_fails_only_that_file()
    {
        Tree.Write(src, "large.bin", LargeSize);
        Tree.Write(src, "small.txt", 5000);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));
        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterCheckpoint)));

        File.Delete(Path.Combine(src, "large.bin"));
        File.Delete(Path.Combine(dst, "src", "large.bin" + JobRunner.PartSuffix));
        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.DoneWithErrors, state);
        var item = journal.LoadItems(id).Single(i => i.Rel == "large.bin");
        Assert.Equal(ItemState.Failed, item.State);
        Assert.Contains("no longer exists", item.Error);
        Assert.True(File.Exists(Path.Combine(dst, "src", "small.txt")));
    }

    [Fact]
    public async Task Crash_during_the_scan_finds_the_rest_on_resume()
    {
        for (int i = 0; i < 40; i++) Tree.Write(src, $@"d{i % 5}\f{i}.txt", 100 + i);
        var expected = Tree.Snapshot(src);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));

        await Engine.CrashRun(journal, id, Engine.Settings(new CrashAt(CrashPoint.AfterRename, skip: 3)));
        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }
}
