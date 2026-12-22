using Microsoft.Data.Sqlite;

namespace Kopiloom.Core;

/// <summary>The SQLite file that records every job and the state of each of its files.</summary>
/// <remarks>Reads go through this class; every write during a run goes through <see cref="JournalWriter"/>,
/// which owns its own connection.</remarks>
public sealed class Journal : IDisposable
{
    const int SchemaVersion = 1;

    readonly SqliteConnection connection;
    readonly object sync = new();

    public string Path { get; }

    public Journal(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        connection = Open(Path);
        EnsureSchema();
    }

    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("KOPILOOM_JOURNAL") is { Length: > 0 } custom
            ? custom
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kopiloom", "journal.db");

    internal static SqliteConnection Open(string path)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        c.Open();
        Execute(c, "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=10000;");
        return c;
    }

    internal static void Execute(SqliteConnection c, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        cmd.ExecuteNonQuery();
    }

    void EnsureSchema()
    {
        using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA user_version";
        long version = (long)check.ExecuteScalar()!;
        if (version == SchemaVersion) return;
        if (version != 0)
            throw new InvalidOperationException($"The journal at {Path} has schema version {version}; this build reads version {SchemaVersion}.");

        using var tx = connection.BeginTransaction();
        Execute(connection, """
            CREATE TABLE jobs(
                id INTEGER PRIMARY KEY,
                operation INTEGER NOT NULL,
                destination TEXT NOT NULL,
                workers INTEGER NOT NULL,
                verify INTEGER NOT NULL,
                conflict INTEGER NOT NULL,
                state INTEGER NOT NULL,
                scan_complete INTEGER NOT NULL DEFAULT 0,
                created_utc INTEGER NOT NULL,
                finished_utc INTEGER);
            CREATE TABLE job_sources(
                job_id INTEGER NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
                idx INTEGER NOT NULL,
                path TEXT NOT NULL,
                rename_state INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(job_id, idx));
            CREATE TABLE items(
                id INTEGER PRIMARY KEY,
                job_id INTEGER NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
                source_idx INTEGER NOT NULL,
                rel TEXT NOT NULL,
                is_dir INTEGER NOT NULL,
                size INTEGER NOT NULL,
                mtime INTEGER NOT NULL,
                ctime INTEGER NOT NULL,
                attrs INTEGER NOT NULL,
                state INTEGER NOT NULL,
                durable INTEGER NOT NULL DEFAULT 0,
                attempts INTEGER NOT NULL DEFAULT 0,
                target_name TEXT,
                error TEXT,
                note TEXT);
            CREATE UNIQUE INDEX items_path ON items(job_id, source_idx, rel);
            """, tx);
        Execute(connection, $"PRAGMA user_version={SchemaVersion}", tx);
        tx.Commit();
    }

    long CreateJobLocked(JobSpec spec)
    {
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO jobs(operation, destination, workers, verify, conflict, state, created_utc)
            VALUES($op, $dest, $workers, $verify, $conflict, $state, $created) RETURNING id
            """;
        cmd.Parameters.AddWithValue("$op", (int)spec.Operation);
        cmd.Parameters.AddWithValue("$dest", Normalize(spec.Destination));
        cmd.Parameters.AddWithValue("$workers", spec.Options.Workers);
        cmd.Parameters.AddWithValue("$verify", spec.Options.Verify ? 1 : 0);
        cmd.Parameters.AddWithValue("$conflict", (int)spec.Options.Conflict);
        cmd.Parameters.AddWithValue("$state", (int)JobState.Active);
        cmd.Parameters.AddWithValue("$created", DateTime.UtcNow.Ticks);
        long id = (long)cmd.ExecuteScalar()!;

        for (int i = 0; i < spec.Sources.Count; i++)
        {
            using var src = connection.CreateCommand();
            src.Transaction = tx;
            src.CommandText = "INSERT INTO job_sources(job_id, idx, path) VALUES($job, $idx, $path)";
            src.Parameters.AddWithValue("$job", id);
            src.Parameters.AddWithValue("$idx", i);
            src.Parameters.AddWithValue("$path", Normalize(spec.Sources[i]));
            src.ExecuteNonQuery();
        }
        tx.Commit();
        return id;
    }

    public long CreateJob(JobSpec spec) { lock (sync) return CreateJobLocked(spec); }
    public List<JobRecord> ListJobs() { lock (sync) return ListJobs(null); }
    public JobRecord? GetJob(long id) { lock (sync) return ListJobs(id).FirstOrDefault(); }
    public List<ItemRecord> LoadItems(long jobId) { lock (sync) return LoadItemsLocked(jobId); }

    /// <summary>Puts failed items back to pending so the next run tries them again, and marks the job active.</summary>
    /// <param name="itemIds">Only these items; every failed item of the job when null.</param>
    /// <returns>The number of items reset.</returns>
    public int ResetFailed(long jobId, ConflictPolicy? conflict, IReadOnlyList<long>? itemIds = null)
    {
        lock (sync) return ResetFailedLocked(jobId, conflict, itemIds, skip: false);
    }

    /// <summary>Marks failed items skipped, and marks the job active so the next run finishes it.</summary>
    /// <inheritdoc cref="ResetFailed"/>
    public int SkipFailed(long jobId, IReadOnlyList<long>? itemIds = null)
    {
        lock (sync) return ResetFailedLocked(jobId, null, itemIds, skip: true);
    }

    public void SetJobState(long jobId, JobState state) { lock (sync) SetJobStateLocked(jobId, state); }

    public static string Normalize(string path) => System.IO.Path.GetFullPath(path).TrimEnd('\\') is { Length: > 2 } p ? p : System.IO.Path.GetFullPath(path);

    /// <summary>The newest unfinished job with the same operation, sources and destination.</summary>
    public JobRecord? FindUnfinished(JobSpec spec)
    {
        string dest = Normalize(spec.Destination);
        var sources = spec.Sources.Select(Normalize).ToList();
        return ListJobs()
            .Where(j => j.IsUnfinished && j.Operation == spec.Operation &&
                        string.Equals(j.Destination, dest, StringComparison.OrdinalIgnoreCase) &&
                        j.Sources.Select(s => s.Path).SequenceEqual(sources, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(j => j.Id)
            .FirstOrDefault();
    }


    

    List<JobRecord> ListJobs(long? onlyId)
    {
        var jobs = new Dictionary<long, JobRecord>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, operation, destination, workers, verify, conflict, state, scan_complete, created_utc, finished_utc FROM jobs"
                              + (onlyId is null ? "" : " WHERE id = $id") + " ORDER BY id";
            if (onlyId is not null) cmd.Parameters.AddWithValue("$id", onlyId.Value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var job = new JobRecord
                {
                    Id = r.GetInt64(0),
                    Operation = (Operation)r.GetInt32(1),
                    Destination = r.GetString(2),
                    Options = new JobOptions { Workers = r.GetInt32(3), Verify = r.GetInt32(4) != 0, Conflict = (ConflictPolicy)r.GetInt32(5) },
                    State = (JobState)r.GetInt32(6),
                    ScanComplete = r.GetInt32(7) != 0,
                    CreatedUtc = new DateTime(r.GetInt64(8), DateTimeKind.Utc),
                    FinishedUtc = r.IsDBNull(9) ? null : new DateTime(r.GetInt64(9), DateTimeKind.Utc),
                };
                jobs[job.Id] = job;
            }
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT job_id, idx, path, rename_state FROM job_sources"
                              + (onlyId is null ? "" : " WHERE job_id = $id") + " ORDER BY job_id, idx";
            if (onlyId is not null) cmd.Parameters.AddWithValue("$id", onlyId.Value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                if (jobs.TryGetValue(r.GetInt64(0), out var job))
                    job.Sources.Add(new JobSource { Index = r.GetInt32(1), Path = r.GetString(2), Rename = (RenameState)r.GetInt32(3) });
        }
        return [.. jobs.Values];
    }

    List<ItemRecord> LoadItemsLocked(long jobId)
    {
        var items = new List<ItemRecord>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, source_idx, rel, is_dir, size, mtime, ctime, attrs, state, durable, attempts, target_name, error, note
            FROM items WHERE job_id = $job ORDER BY id
            """;
        cmd.Parameters.AddWithValue("$job", jobId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) items.Add(ReadItem(r));
        return items;
    }

    /// <summary>Reads the columns <c>id, source_idx, rel, is_dir, size, mtime, ctime, attrs, state, durable,
    /// attempts, target_name, error, note</c>, in that order.</summary>
    internal static ItemRecord ReadItem(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        SourceIndex = r.GetInt32(1),
        Rel = r.GetString(2),
        IsDir = r.GetInt32(3) != 0,
        Size = r.GetInt64(4),
        LastWriteTicks = r.GetInt64(5),
        CreationTicks = r.GetInt64(6),
        Attributes = (FileAttributes)r.GetInt32(7),
        State = (ItemState)r.GetInt32(8),
        Durable = r.GetInt64(9),
        Attempts = r.GetInt32(10),
        TargetName = r.IsDBNull(11) ? null : r.GetString(11),
        Error = r.IsDBNull(12) ? null : r.GetString(12),
        Note = r.IsDBNull(13) ? null : r.GetString(13),
    };

    /// <summary>The highest item id of a job. Each job's ids start at <c>jobId &lt;&lt; 32</c>, so jobs running
    /// at the same time never pick the same id.</summary>
    public long MaxItemId(long jobId)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT IFNULL(MAX(id), $base) FROM items WHERE job_id = $job";
            cmd.Parameters.AddWithValue("$base", jobId << 32);
            cmd.Parameters.AddWithValue("$job", jobId);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    int ResetFailedLocked(long jobId, ConflictPolicy? conflict, IReadOnlyList<long>? itemIds, bool skip)
    {
        using var tx = connection.BeginTransaction();
        int count = 0;
        // SQLite allows a limited number of parameters per statement, so long id lists go in batches.
        var batches = itemIds is null ? [null] : itemIds.Chunk(500).Select(c => (long[]?)c).ToList();
        foreach (var batch in batches)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = (skip
                ? "UPDATE items SET state = $skipped, error = NULL, note = $note"
                : "UPDATE items SET state = $pending, attempts = 0, error = NULL")
                + " WHERE job_id = $job AND state = $failed"
                + (batch is null ? "" : $" AND id IN ({string.Join(",", batch.Select((_, i) => "$i" + i))})");
            cmd.Parameters.AddWithValue("$pending", (int)ItemState.Pending);
            cmd.Parameters.AddWithValue("$skipped", (int)ItemState.Skipped);
            cmd.Parameters.AddWithValue("$note", ItemNotes.SkippedByUser);
            cmd.Parameters.AddWithValue("$failed", (int)ItemState.Failed);
            cmd.Parameters.AddWithValue("$job", jobId);
            if (batch is not null)
                for (int i = 0; i < batch.Length; i++) cmd.Parameters.AddWithValue("$i" + i, batch[i]);
            count += cmd.ExecuteNonQuery();
        }

        using var job = connection.CreateCommand();
        job.Transaction = tx;
        job.CommandText = "UPDATE jobs SET state = $active, finished_utc = NULL" + (conflict is null ? "" : ", conflict = $conflict") + " WHERE id = $job";
        job.Parameters.AddWithValue("$active", (int)JobState.Active);
        job.Parameters.AddWithValue("$job", jobId);
        if (conflict is not null) job.Parameters.AddWithValue("$conflict", (int)conflict.Value);
        job.ExecuteNonQuery();
        tx.Commit();
        return count;
    }

    /// <summary>Deletes finished jobs and their items from the journal. Unfinished jobs are left alone.</summary>
    /// <returns>The number of jobs deleted.</returns>
    public int RemoveFinished(IReadOnlyList<long> jobIds)
    {
        lock (sync)
        {
            using var tx = connection.BeginTransaction();
            int count = 0;
            foreach (long id in jobIds)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM jobs WHERE id = $job AND state IN ($done, $errors, $cancelled)";
                cmd.Parameters.AddWithValue("$job", id);
                cmd.Parameters.AddWithValue("$done", (int)JobState.Done);
                cmd.Parameters.AddWithValue("$errors", (int)JobState.DoneWithErrors);
                cmd.Parameters.AddWithValue("$cancelled", (int)JobState.Cancelled);
                count += cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return count;
        }
    }

    void SetJobStateLocked(long jobId, JobState state)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET state = $state, finished_utc = $finished WHERE id = $job";
        cmd.Parameters.AddWithValue("$state", (int)state);
        cmd.Parameters.AddWithValue("$finished", state is JobState.Done or JobState.DoneWithErrors or JobState.Cancelled ? DateTime.UtcNow.Ticks : DBNull.Value);
        cmd.Parameters.AddWithValue("$job", jobId);
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => connection.Dispose();
}
