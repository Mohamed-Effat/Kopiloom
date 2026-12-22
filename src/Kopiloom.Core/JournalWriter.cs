using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace Kopiloom.Core;

/// <summary>Writes journal records on its own thread, many per transaction.</summary>
/// <remarks>
/// Records are committed about every 250 ms. A record passed with <c>urgent: true</c> is committed at once,
/// together with whatever else is waiting, so workers that each wait for an urgent record share one commit.
/// Records are committed in the order they were queued.
/// </remarks>
public sealed class JournalWriter : IDisposable
{
    static readonly TimeSpan BatchWindow = TimeSpan.FromMilliseconds(250);
    const int MaxBatch = 5000;

    abstract class Op
    {
        public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Urgent;
        public abstract void Apply(JournalWriter w);
    }

    sealed class InsertOp(long jobId, ItemRecord item) : Op
    {
        readonly ItemSnapshot s = new(item);
        public override void Apply(JournalWriter w) => w.Insert(jobId, s);
    }

    sealed class UpdateOp(ItemRecord item) : Op
    {
        readonly ItemSnapshot s = new(item);
        public override void Apply(JournalWriter w) => w.Update(s);
    }

    sealed class SqlOp(Action<SqliteConnection, SqliteTransaction> action) : Op
    {
        public override void Apply(JournalWriter w) => action(w.connection, w.transaction!);
    }

    readonly record struct ItemSnapshot(
        long Id, int SourceIndex, string Rel, bool IsDir, long Size, long LastWriteTicks, long CreationTicks,
        FileAttributes Attributes, ItemState State, long Durable, int Attempts, string? TargetName, string? Error, string? Note)
    {
        public ItemSnapshot(ItemRecord i) : this(i.Id, i.SourceIndex, i.Rel, i.IsDir, i.Size, i.LastWriteTicks, i.CreationTicks,
            i.Attributes, i.State, i.Durable, i.Attempts, i.TargetName, i.Error, i.Note) { }
    }

    readonly SqliteConnection connection;
    readonly BlockingCollection<Op> queue = new();
    readonly Thread thread;
    readonly SqliteCommand insert, update;
    SqliteTransaction? transaction;
    volatile bool abandoned;
    Exception? failure;

    public JournalWriter(Journal journal)
    {
        connection = Journal.Open(journal.Path);
        insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO items(id, job_id, source_idx, rel, is_dir, size, mtime, ctime, attrs, state, durable, attempts, target_name, error, note)
            VALUES($id, $job, $src, $rel, $dir, $size, $mtime, $ctime, $attrs, $state, $durable, $attempts, $target, $error, $note)
            """;
        update = connection.CreateCommand();
        update.CommandText = """
            UPDATE items SET size = $size, mtime = $mtime, ctime = $ctime, attrs = $attrs, state = $state, durable = $durable,
                attempts = $attempts, target_name = $target, error = $error, note = $note
            WHERE id = $id
            """;
        foreach (var name in new[] { "$id", "$job", "$src", "$rel", "$dir", "$size", "$mtime", "$ctime", "$attrs", "$state", "$durable", "$attempts", "$target", "$error", "$note" })
        {
            insert.Parameters.Add(new SqliteParameter(name, null));
            if (name is not ("$job" or "$src" or "$rel" or "$dir"))
                update.Parameters.Add(new SqliteParameter(name, null));
        }
        thread = new Thread(Run) { IsBackground = true, Name = "Kopiloom journal writer" };
        thread.Start();
    }

    public Task Insert(long jobId, ItemRecord item, bool urgent = false) => Enqueue(new InsertOp(jobId, item), urgent);

    public Task Update(ItemRecord item, bool urgent = false) => Enqueue(new UpdateOp(item), urgent);

    public Task Execute(Action<SqliteConnection, SqliteTransaction> action, bool urgent = false) => Enqueue(new SqlOp(action), urgent);

    /// <summary>Completes when everything queued so far is committed.</summary>
    public Task Flush() => Enqueue(new SqlOp((_, _) => { }), urgent: true);

    Task Enqueue(Op op, bool urgent)
    {
        if (failure is not null) return Task.FromException(failure);
        if (abandoned) return Task.FromException(new ObjectDisposedException(nameof(JournalWriter), "The journal writer was abandoned."));
        op.Urgent = urgent;
        try { queue.Add(op); }
        catch (InvalidOperationException) { return Task.FromException(new ObjectDisposedException(nameof(JournalWriter))); }
        return op.Done.Task;
    }

    /// <summary>Stops without committing what is still queued, as a crash would. Pending records fail.</summary>
    public void Abandon()
    {
        abandoned = true;
        queue.CompleteAdding();
        thread.Join();
        while (queue.TryTake(out var op))
            op.Done.TrySetException(new ObjectDisposedException(nameof(JournalWriter), "The journal writer was abandoned."));
    }

    void Run()
    {
        var batch = new List<Op>();
        try
        {
            while (!abandoned && queue.TryTake(out var first, Timeout.Infinite))
            {
                batch.Add(first);
                var deadline = DateTime.UtcNow + BatchWindow;
                bool urgent = first.Urgent;
                while (batch.Count < MaxBatch && !abandoned)
                {
                    int wait = urgent ? 0 : Math.Max(0, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                    if (!queue.TryTake(out var next, wait)) break;
                    batch.Add(next);
                    urgent |= next.Urgent;
                }
                if (abandoned)
                {
                    foreach (var op in batch) op.Done.TrySetException(new ObjectDisposedException(nameof(JournalWriter), "The journal writer was abandoned."));
                    batch.Clear();
                    break;
                }
                Commit(batch);
                batch.Clear();
            }
        }
        catch (InvalidOperationException) when (queue.IsAddingCompleted) { }
        catch (Exception e)
        {
            failure = e;
            foreach (var op in batch) op.Done.TrySetException(e);
            while (queue.TryTake(out var op)) op.Done.TrySetException(e);
        }
    }

    void Commit(List<Op> batch)
    {
        transaction = connection.BeginTransaction();
        insert.Transaction = transaction;
        update.Transaction = transaction;
        foreach (var op in batch) op.Apply(this);
        transaction.Commit();
        transaction.Dispose();
        transaction = null;
        foreach (var op in batch) op.Done.TrySetResult();
    }

    void Insert(long jobId, ItemSnapshot s)
    {
        Set(insert, s);
        insert.Parameters["$job"].Value = jobId;
        insert.Parameters["$src"].Value = s.SourceIndex;
        insert.Parameters["$rel"].Value = s.Rel;
        insert.Parameters["$dir"].Value = s.IsDir ? 1 : 0;
        insert.ExecuteNonQuery();
    }

    void Update(ItemSnapshot s)
    {
        Set(update, s);
        update.ExecuteNonQuery();
    }

    static void Set(SqliteCommand cmd, ItemSnapshot s)
    {
        cmd.Parameters["$id"].Value = s.Id;
        cmd.Parameters["$size"].Value = s.Size;
        cmd.Parameters["$mtime"].Value = s.LastWriteTicks;
        cmd.Parameters["$ctime"].Value = s.CreationTicks;
        cmd.Parameters["$attrs"].Value = (int)s.Attributes;
        cmd.Parameters["$state"].Value = (int)s.State;
        cmd.Parameters["$durable"].Value = s.Durable;
        cmd.Parameters["$attempts"].Value = s.Attempts;
        cmd.Parameters["$target"].Value = (object?)s.TargetName ?? DBNull.Value;
        cmd.Parameters["$error"].Value = (object?)s.Error ?? DBNull.Value;
        cmd.Parameters["$note"].Value = (object?)s.Note ?? DBNull.Value;
    }

    public void Dispose()
    {
        if (!abandoned)
        {
            queue.CompleteAdding();
            thread.Join();
        }
        insert.Dispose();
        update.Dispose();
        connection.Dispose();
        queue.Dispose();
    }
}
