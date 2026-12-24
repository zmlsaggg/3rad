using System.IO;
using Microsoft.Data.Sqlite;

namespace ThreeRad.Services;

internal sealed record BrowserHistoryEntry(string Url, string Title, DateTime LastVisitedUtc, int VisitCount);
internal sealed record BrowserTopSite(string Url, string Title, string Domain, int Visits);

/// <summary>Local searchable history, including entries imported from other Chromium browsers.</summary>
internal sealed class BrowserHistoryStore
{
    private readonly string _databasePath;
    private readonly object _gate = new();

    public BrowserHistoryStore(string databasePath)
    {
        _databasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS history (
                url TEXT PRIMARY KEY,
                title TEXT NOT NULL DEFAULT '',
                last_visited_ms INTEGER NOT NULL,
                visit_count INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS ix_history_last_visited ON history(last_visited_ms DESC);
            """;
        command.ExecuteNonQuery();
    }

    public void RecordVisit(string url, string title)
    {
        if (!IsWebUrl(url))
            return;

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO history(url, title, last_visited_ms, visit_count)
                VALUES($url, $title, $visited, 1)
                ON CONFLICT(url) DO UPDATE SET
                    title = CASE WHEN excluded.title <> '' THEN excluded.title ELSE history.title END,
                    last_visited_ms = MAX(history.last_visited_ms, excluded.last_visited_ms),
                    visit_count = history.visit_count + 1;
                """;
            command.Parameters.AddWithValue("$url", url);
            command.Parameters.AddWithValue("$title", title ?? string.Empty);
            command.Parameters.AddWithValue("$visited", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }
    }

    public void Import(IEnumerable<BrowserHistoryEntry> entries)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            foreach (var entry in entries)
            {
                if (!IsWebUrl(entry.Url))
                    continue;

                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO history(url, title, last_visited_ms, visit_count)
                    VALUES($url, $title, $visited, $count)
                    ON CONFLICT(url) DO UPDATE SET
                        title = CASE WHEN excluded.title <> '' THEN excluded.title ELSE history.title END,
                        last_visited_ms = MAX(history.last_visited_ms, excluded.last_visited_ms),
                        visit_count = MAX(history.visit_count, excluded.visit_count);
                    """;
                command.Parameters.AddWithValue("$url", entry.Url);
                command.Parameters.AddWithValue("$title", entry.Title ?? string.Empty);
                command.Parameters.AddWithValue("$visited", new DateTimeOffset(entry.LastVisitedUtc).ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$count", Math.Max(1, entry.VisitCount));
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    public IReadOnlyList<BrowserHistoryEntry> Search(string? query = null, int limit = 500)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            var hasQuery = !string.IsNullOrWhiteSpace(query);
            command.CommandText = hasQuery
                ? """
                  SELECT url, title, last_visited_ms, visit_count
                  FROM history
                  WHERE url LIKE $query ESCAPE '\' OR title LIKE $query ESCAPE '\'
                  ORDER BY last_visited_ms DESC LIMIT $limit;
                  """
                : """
                  SELECT url, title, last_visited_ms, visit_count
                  FROM history ORDER BY last_visited_ms DESC LIMIT $limit;
                  """;
            if (hasQuery)
                command.Parameters.AddWithValue("$query", "%" + EscapeLike(query!.Trim()) + "%");
            command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 2000));

            using var reader = command.ExecuteReader();
            var results = new List<BrowserHistoryEntry>();
            while (reader.Read())
            {
                results.Add(new BrowserHistoryEntry(
                    reader.GetString(0),
                    reader.GetString(1),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)).UtcDateTime,
                    reader.GetInt32(3)));
            }
            return results;
        }
    }


    public IReadOnlyList<BrowserTopSite> GetTopSites(int limit, Func<string, bool> isExcluded)
    {
        var entries = Search(limit: 2000);
        return entries
            .Select(entry =>
            {
                if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri))
                    return null;
                var domain = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
                return new { Entry = entry, Uri = uri, Domain = domain };
            })
            .Where(item => item is not null && !isExcluded(item.Entry.Url))
            .GroupBy(item => item!.Domain, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var latest = group.OrderByDescending(item => item!.Entry.LastVisitedUtc).First()!;
                var title = string.IsNullOrWhiteSpace(latest.Entry.Title) ? latest.Domain : latest.Entry.Title;
                return new BrowserTopSite(
                    latest.Uri.GetLeftPart(UriPartial.Authority) + "/",
                    title,
                    latest.Domain,
                    group.Sum(item => item!.Entry.VisitCount));
            })
            .OrderByDescending(item => item.Visits)
            .ThenByDescending(item => item.Domain, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(limit, 1, 24))
            .ToArray();
    }

    public void Clear()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM history;";
            command.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString());
        connection.Open();
        return connection;
    }

    internal static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
