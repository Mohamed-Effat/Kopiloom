using Kopiloom.Core;

namespace Kopiloom.Core.Tests;

public sealed class CopyAndMoveTests : IDisposable
{
    readonly TempFolder temp = new();
    readonly Journal journal;

    public CopyAndMoveTests() => journal = new Journal(temp.Sub("journal.db"));

    public void Dispose()
    {
        journal.Dispose();
        temp.Dispose();
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(8, false)]
    [InlineData(4, true)]
    public async Task Copy_puts_an_identical_tree_inside_the_destination(int workers, bool verify)
    {
        string src = temp.Sub("src"), dst = temp.Sub("dst");
        Tree.Mixed(src);
        var expected = Tree.Snapshot(src);

        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst, workers: workers, verify: verify));
        var (state, progress) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
        Assert.Equal(Tree.Directories(src), Tree.Directories(Path.Combine(dst, "src")));
        Assert.Equal(expected.Count, progress.DoneFiles);
        Assert.Equal(progress.TotalBytes, progress.DoneBytes);
        Assert.Empty(Directory.EnumerateFiles(dst, "*" + JobRunner.PartSuffix, SearchOption.AllDirectories));
        Tree.AssertSame(expected, src);
    }

    [Fact]
    public async Task Copying_again_skips_files_already_at_the_destination()
    {
        string src = temp.Sub("src"), dst = temp.Sub("dst");
        Tree.Mixed(src);
        await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Copy, src, dst)));

        var (state, progress) = await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Copy, src, dst)));

        Assert.Equal(JobState.Done, state);
        Assert.Equal(0, progress.TransferredBytes);
        Assert.Equal(progress.TotalFiles, progress.SkippedFiles);
    }

    [Fact]
    public async Task Copy_of_a_single_file_puts_it_in_the_destination()
    {
        string file = Tree.Write(temp.Sub("src"), "one.bin", 500_000);
        string dst = temp.Sub("dst");

        var (state, _) = await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Copy, file, dst)));

        Assert.Equal(JobState.Done, state);
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(dst, "one.bin")));
    }

    [Fact]
    public async Task Move_across_volumes_copies_then_removes_the_source()
    {
        string src = temp.Sub("src"), dst = temp.Sub("dst");
        Tree.Mixed(src);
        var expected = Tree.Snapshot(src);
        var directories = Tree.Directories(src);

        var (state, _) = await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Move, src, dst, workers: 4)),
            Engine.Settings(allowRename: false));

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
        Assert.Equal(directories, Tree.Directories(Path.Combine(dst, "src")));
        Assert.False(Directory.Exists(src));
    }

    [Fact]
    public async Task Move_within_a_volume_renames_the_source()
    {
        string src = temp.Sub("src"), dst = temp.Sub("dst");
        Tree.Mixed(src);
        var expected = Tree.Snapshot(src);

        long id = journal.CreateJob(Engine.Spec(Operation.Move, src, dst));
        var (state, progress) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
        Assert.False(Directory.Exists(src));
        Assert.Equal(0, progress.TransferredBytes);
        Assert.Equal(RenameState.Renamed, journal.GetJob(id)!.Sources[0].Rename);
    }

    [Fact]
    public async Task Paths_longer_than_260_characters_are_copied()
    {
        string src = temp.Sub("src"), dst = temp.Sub("dst");
        string rel = string.Join('\\', Enumerable.Range(0, 12).Select(i => $"folder-number-{i:00}-with-a-long-name")) + @"\file.txt";
        Tree.Write(src, rel, 2000);
        Tree.Write(src, Path.Combine(Path.GetDirectoryName(rel)!, "large.bin"), 600_000);
        Assert.True(Path.Combine(dst, "src", rel).Length > 300);
        var expected = Tree.Snapshot(src);

        var (state, _) = await Engine.Run(journal, journal.CreateJob(Engine.Spec(Operation.Copy, src, dst)));

        Assert.Equal(JobState.Done, state);
        Tree.AssertSame(expected, Path.Combine(dst, "src"));
    }

    [Fact]
    public async Task Junctions_are_recorded_as_skipped_and_not_followed()
    {
        string src = temp.Sub("src"), dst = temp.Sub("dst"), elsewhere = temp.Sub("elsewhere");
        Tree.Write(src, "a.txt", 10);
        Tree.Write(elsewhere, "outside.txt", 10);
        var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(src, "junction")}\" \"{elsewhere}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        await mklink.WaitForExitAsync();

        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));
        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        Assert.True(File.Exists(Path.Combine(dst, @"src\a.txt")));
        Assert.False(Directory.Exists(Path.Combine(dst, @"src\junction")));
        Assert.Contains(journal.LoadItems(id), i => i.Rel == "junction" && i.State == ItemState.Skipped);
    }

    [Fact]
    public async Task The_destination_cannot_be_inside_the_source()
    {
        string src = temp.Sub("src");
        Tree.Write(src, "a.txt", 10);

        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, Path.Combine(src, "inner")));
        using var runner = new JobRunner(journal, id, Engine.Settings());

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(CancellationToken.None));
    }
}
