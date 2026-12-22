using System.Text;
using Microsoft.Data.Sqlite;

namespace Kopiloom.Core;

/// <summary>Counts of one job's files, read from the journal.</summary>
public sealed record ItemTotals(long TotalFiles, long TotalBytes, long DoneFiles, long DoneBytes, long Failed, long Skipped, long Changed)
{
    public static readonly ItemTotals Empty = new(0, 0, 0, 0, 0, 0, 0);
}

/// <summary>One top-level folder of a source.</summary>
/// <param name="Folder">The folder's name; <c>*</c> for the files directly inside the source folder, and empty for
/// a source that is a single file.</param>
public sealed record FolderTotals(int SourceIndex, string Folder, ItemTotals Totals);

public enum ItemQuery { All, Failed, Skipped, Changed, NotDone, Done }

/// <summary>The dashboard's queries, on a read-only connection of their own.</summary>
/// <remarks>In WAL mode a reader never blocks the journal's writer, so a large query here cannot slow a running job.</remarks>
public sealed class JournalQueries : IDisposable
{
    readonly SqliteConnection connection;
    readonly Lock sync = new();

    public JournalQueries(string path)
    {
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        Journal.Execute(connection, "PRAGMA busy_timeout=5000;");
    }

    // Same rules as JobProgress.Load: a file counts as done when Done or Skipped, and a file being copied
    // counts its durable bytes.
    const string TotalsColumns = $"""
        SUM(is_dir = 0),
        TOTAL(CASE WHEN is_dir = 0 THEN size END),
        SUM(is_dir = 0 AND state IN (4, 6)),
        TOTAL(CASE WHEN is_dir = 0 AND state IN (4, 6) THEN size WHEN is_dir = 0 AND state = 1 THEN durable END),
        SUM(state = 5),
        SUM(is_dir = 0 AND state = 6),
        SUM(note = '{ItemNotes.SourceChanged}')
        """;

    static ItemTotals ReadTotals(SqliteDataReader r, int first) => new(
        r.IsDBNull(first) ? 0 : r.GetInt64(first),
        (long)r.GetDouble(first + 1),
        r.IsDBNull(first + 2) ? 0 : r.GetInt64(first + 2),
        (long)r.GetDouble(first + 3),
        r.IsDBNull(first + 4) ? 0 : r.GetInt64(first + 4),
        r.IsDBNull(first + 5) ? 0 : r.GetInt64(first + 5),
        r.IsDBNull(first + 6) ? 0 : r.GetInt64(first + 6));

    /// <summary>Totals of every job that has items.</summary>
    public Dictionary<long, ItemTotals> AllTotals()
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT job_id, {TotalsColumns} FROM items GROUP BY job_id";
            using var r = cmd.ExecuteReader();
            var all = new Dictionary<long, ItemTotals>();
            while (r.Read()) all[r.GetInt64(0)] = ReadTotals(r, 1);
            return all;
        }
    }

    public ItemTotals Totals(long jobId)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT {TotalsColumns} FROM items WHERE job_id = $job";
            cmd.Parameters.AddWithValue("$job", jobId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadTotals(r, 0) : ItemTotals.Empty;
        }
    }

    /// <summary>Totals per top-level folder of each source, leaving out folders with no files and no failures.</summary>
    public List<FolderTotals> Folders(long jobId, int limit = 1000)
    {
        lock (sync)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT source_idx, top, files, bytes, done_files, done_bytes, failed, skipped, changed FROM (
                    SELECT source_idx,
                           CASE WHEN instr(rel, '\') > 0 THEN substr(rel, 1, instr(rel, '\') - 1)
                                WHEN is_dir = 1 OR rel = '' THEN rel ELSE '*' END AS top,
                           SUM(is_dir = 0) AS files,
                           TOTAL(CASE WHEN is_dir = 0 THEN size END) AS bytes,
                           SUM(is_dir = 0 AND state IN (4, 6)) AS done_files,
                           TOTAL(CASE WHEN is_dir = 0 AND state IN (4, 6) THEN size WHEN is_dir = 0 AND state = 1 THEN durable END) AS done_bytes,
                           SUM(state = 5) AS failed,
                           SUM(is_dir = 0 AND state = 6) AS skipped,
                           SUM(note = '{ItemNotes.SourceChanged}') AS changed
                    FROM items WHERE job_id = $job GROUP BY source_idx, top)
                WHERE files > 0 OR failed > 0
                ORDER BY source_idx, top NOT IN ('', '*'), top COLLATE NOCASE
                LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$job", jobId);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var r = cmd.ExecuteReader();
            var list = new List<FolderTotals>();
            while (r.Read()) list.Add(new FolderTotals(r.GetInt32(0), r.GetString(1), ReadTotals(r, 2)));
            return list;
        }
    }

    /// <summary>One page of a job's items, in the order they were found, and how many match in all.</summary>
    /// <param name="search">Part of the path relative to the source, matched without regard to case.</param>
    public (List<ItemRecord> Items, long Total) Items(long jobId, ItemQuery query, string? search, int offset, int limit)
    {
        var where = new StringBuilder("job_id = $job");
        where.Append(query switch
        {
            ItemQuery.Failed => " AND state = 5",
            ItemQuery.Skipped => " AND state = 6",
            ItemQuery.Changed => $" AND note = '{ItemNotes.SourceChanged}'",
            ItemQuery.NotDone => " AND state IN (0, 1, 2, 3)",
            ItemQuery.Done => " AND state = 4",
            // Folders only matter in the full list when something went wrong with them.
            _ => " AND (is_dir = 0 OR state = 5)",
        });
        if (query != ItemQuery.All && query != ItemQuery.Failed) where.Append(" AND is_dir = 0");
        if (!string.IsNullOrWhiteSpace(search)) where.Append(@" AND rel LIKE $search ESCAPE '^'");

        lock (sync)
        {
            using var count = connection.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM items WHERE {where}";
            AddParameters(count);
            long total = (long)count.ExecuteScalar()!;

            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT id, source_idx, rel, is_dir, size, mtime, ctime, attrs, state, durable, attempts, target_name, error, note
                FROM items WHERE {where} ORDER BY id LIMIT $limit OFFSET $offset
                """;
            AddParameters(cmd);
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.Parameters.AddWithValue("$offset", offset);
            using var r = cmd.ExecuteReader();
            var items = new List<ItemRecord>();
            while (r.Read()) items.Add(Journal.ReadItem(r));
            return (items, total);
        }

        void AddParameters(SqliteCommand c)
        {
            c.Parameters.AddWithValue("$job", jobId);
            if (!string.IsNullOrWhiteSpace(search))
                c.Parameters.AddWithValue("$search", "%" + search.Trim().Replace("^", "^^").Replace("%", "^%").Replace("_", "^_") + "%");
        }
    }

    public void Dispose() => connection.Dispose();
}
