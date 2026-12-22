using Kopiloom.Core;

namespace Kopiloom.Core.Tests;

/// <summary>The dashboard's read-only queries, and retrying, skipping and removing from it.</summary>
public sealed class DashboardQueryTests : IDisposable
{
    readonly TempFolder temp = new();
    readonly Journal journal;
    readonly JournalQueries queries;
    readonly string src, dst;

    public DashboardQueryTests()
    {
        journal = new Journal(temp.Sub("journal.db"));
        queries = new JournalQueries(journal.Path);
        src = temp.Sub("src");
        dst = temp.Sub("dst");
    }

    public void Dispose()
    {
        queries.Dispose();
        journal.Dispose();
        temp.Dispose();
    }

    /// <summary>A copy of <see cref="Tree.Mixed"/> where two files conflict with different files at the destination.</summary>
    async Task<long> JobWithTwoFailures()
    {
        Tree.Mixed(src);
        Tree.Write(dst, @"src\a.txt", 55, seed: 9);
        Tree.Write(dst, @"src\sub\b.dat", 66, seed: 9);
        long id = journal.CreateJob(Engine.Spec(Operation.Copy, src, dst));
        var (state, _) = await Engine.Run(journal, id);
        Assert.Equal(JobState.DoneWithErrors, state);
        return id;
    }

    [Fact]
    public async Task Totals_match_the_engine_counts()
    {
        long id = await JobWithTwoFailures();
        var progress = Snapshots.ProgressFromJournal(journal, id);

        var totals = queries.Totals(id);

        Assert.Equal(progress.TotalFiles, totals.TotalFiles);
        Assert.Equal(progress.TotalBytes, totals.TotalBytes);
        Assert.Equal(progress.DoneFiles, totals.DoneFiles);
        Assert.Equal(progress.DoneBytes, totals.DoneBytes);
        Assert.Equal(2, totals.Failed);
        Assert.Equal(totals, queries.AllTotals()[id]);
    }

    [Fact]
    public async Task Folders_split_a_source_by_its_top_level_folders()
    {
        long id = await JobWithTwoFailures();

        var folders = queries.Folders(id);

        Assert.Equal(["*", "big", "sub"], folders.Select(f => f.Folder));
        var loose = folders[0].Totals;
        Assert.Equal(3, loose.TotalFiles);
        Assert.Equal(1, loose.Failed);
        Assert.Equal(3, folders[2].Totals.TotalFiles);
        Assert.Equal(1, folders[2].Totals.Failed);
        Assert.Equal(folders.Sum(f => f.Totals.TotalBytes), queries.Totals(id).TotalBytes);
    }

    [Fact]
    public async Task Items_filter_search_and_page()
    {
        long id = await JobWithTwoFailures();

        var (failed, failedTotal) = queries.Items(id, ItemQuery.Failed, null, 0, 100);
        Assert.Equal(2, failedTotal);
        Assert.All(failed, i => Assert.Equal(ItemState.Failed, i.State));

        var (found, foundTotal) = queries.Items(id, ItemQuery.All, "DEEP", 0, 100);
        Assert.Equal(1, foundTotal);
        Assert.Equal(@"sub\deep\deeper\c.bin", found.Single().Rel);

        var (page, total) = queries.Items(id, ItemQuery.All, null, 2, 3);
        Assert.Equal(8, total);
        Assert.Equal(3, page.Count);

        Assert.Equal(0, queries.Items(id, ItemQuery.All, "100%_^", 0, 10).Total);
    }

    [Fact]
    public async Task Retrying_chosen_items_leaves_the_others_failed()
    {
        long id = await JobWithTwoFailures();
        var failed = queries.Items(id, ItemQuery.Failed, null, 0, 10).Items;
        var a = failed.Single(i => i.Rel == "a.txt");

        Assert.Equal(1, journal.ResetFailed(id, ConflictPolicy.Overwrite, [a.Id]));
        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.DoneWithErrors, state);
        Assert.Equal(@"sub\b.dat", queries.Items(id, ItemQuery.Failed, null, 0, 10).Items.Single().Rel);
        Assert.Equal(100, new FileInfo(Path.Combine(dst, "src", "a.txt")).Length);
    }

    [Fact]
    public async Task Skipping_every_failed_item_finishes_the_job_without_errors()
    {
        long id = await JobWithTwoFailures();

        Assert.Equal(2, journal.SkipFailed(id));
        var (state, _) = await Engine.Run(journal, id);

        Assert.Equal(JobState.Done, state);
        var skipped = queries.Items(id, ItemQuery.Skipped, null, 0, 10).Items;
        Assert.Contains(skipped, i => i.Note == ItemNotes.SkippedByUser && i.Rel == "a.txt");
        Assert.Equal(55, new FileInfo(Path.Combine(dst, "src", "a.txt")).Length);
    }

    [Fact]
    public async Task Removing_deletes_finished_jobs_only()
    {
        long finished = await JobWithTwoFailures();
        long unfinished = journal.CreateJob(Engine.Spec(Operation.Copy, src, temp.Sub("other")));

        Assert.Equal(1, journal.RemoveFinished([finished, unfinished]));

        Assert.Null(journal.GetJob(finished));
        Assert.NotNull(journal.GetJob(unfinished));
        Assert.Equal(0, queries.Totals(finished).TotalFiles);
        Assert.True(File.Exists(Path.Combine(dst, "src", "readonly.txt")));
    }
}
