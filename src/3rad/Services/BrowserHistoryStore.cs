using System.IO;
using Microsoft.Data.Sqlite;
using ThreeRad.Security;

namespace ThreeRad.Services;

internal sealed record BrowserHistoryEntry(string Url, string Title, DateTime LastVisitedUtc, int VisitCount);
internal sealed record BrowserTopSite(string Url, string Title, string Domain, int Visits, string? IconDataUrl = null);

/// <summary>Local searchable history stored in an AES-GCM/DPAPI protected file.</summary>
internal sealed class BrowserHistoryStore
{
    private readonly string _encryptedStorePath;
    private readonly string _legacyDatabasePath;
    private readonly object _gate = new();
    private List<BrowserHistoryEntry> _entries;

    public BrowserHistoryStore(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath)
                        ?? throw new ArgumentException("A history directory is required.", nameof(databasePath));
        Directory.CreateDirectory(directory);
        _legacyDatabasePath = databasePath;
        _encryptedStorePath = Path.ChangeExtension(databasePath, ".json");

        if (!File.Exists(_encryptedStorePath + ".enc") &&
            !File.Exists(_encryptedStorePath) &&
            File.Exists(_legacyDatabasePath))
        {
            try
            {
                _entries = ReadLegacyDatabase();
                SaveUnsafe();
                RemoveLegacyDatabase();
            }
            catch (SqliteException)
            {
                // Keep an unreadable legacy database intact; never replace it with an empty file.
                _entries = new List<BrowserHistoryEntry>();
            }
        }
        else
        {
            _entries = EncryptedJsonStore.LoadOrMigrate(
                _encryptedStorePath, static () => new List<BrowserHistoryEntry>());
            NormalizeEntries();
            if (File.Exists(_legacyDatabasePath))
            {
                try
                {
                    Import(ReadLegacyDatabase());
                    RemoveLegacyDatabase();
                }
                catch (SqliteException)
                {
                    // Preserve the old database if migration cannot read it.
                }
            }
        }
    }

    public void RecordVisit(string url, string title)
    {
        if (!IsWebUrl(url))
            return;

        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var index = _entries.FindIndex(entry =>
                entry.Url.Equals(url, StringComparison.Ordinal));
            if (index >= 0)
            {
                var old = _entries[index];
                _entries.RemoveAt(index);
                _entries.Insert(0, old with
                {
                    Title = string.IsNullOrEmpty(title) ? old.Title : title,
                    LastVisitedUtc = old.LastVisitedUtc > now ? old.LastVisitedUtc : now,
                    VisitCount = old.VisitCount < int.MaxValue ? old.VisitCount + 1 : int.MaxValue
                });
            }
            else
            {
                _entries.Insert(0, new BrowserHistoryEntry(url, title ?? string.Empty, now, 1));
            }

            TrimEntries();
            SchedulePersistUnsafe();
        }
    }

    // Every page load used to rewrite and re-encrypt the whole history file on a thread-pool thread.
    // Changes are now written once, a few seconds after the last change (and on shutdown).
    private System.Threading.Timer? _persistTimer;
    private bool _persistPending;

    private void SchedulePersistUnsafe()
    {
        _persistTimer ??= new System.Threading.Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        if (_persistPending)
            return;
        _persistPending = true;
        _persistTimer.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
    }

    /// <summary>Writes pending history changes now. Called by the timer and when the browser closes.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (!_persistPending)
                return;
            _persistPending = false;
            SaveUnsafe();
        }
    }

    public void Import(IEnumerable<BrowserHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_gate)
        {
            foreach (var entry in entries)
            {
                if (entry is null || !IsWebUrl(entry.Url))
                    continue;

                var index = _entries.FindIndex(existing =>
                    existing.Url.Equals(entry.Url, StringComparison.Ordinal));
                var normalized = entry with { VisitCount = Math.Max(1, entry.VisitCount) };
                if (index < 0)
                    _entries.Add(normalized);
                else
                {
                    var existing = _entries[index];
                    _entries[index] = existing with
                    {
                        Title = string.IsNullOrWhiteSpace(normalized.Title) ? existing.Title : normalized.Title,
                        LastVisitedUtc = existing.LastVisitedUtc > normalized.LastVisitedUtc
                            ? existing.LastVisitedUtc : normalized.LastVisitedUtc,
                        VisitCount = Math.Max(existing.VisitCount, normalized.VisitCount)
                    };
                }
            }

            _entries = _entries.OrderByDescending(entry => entry.LastVisitedUtc).ToList();
            TrimEntries();
            SaveUnsafe();
        }
    }

    internal IReadOnlyList<BrowserHistoryEntry> ExportAll()
    {
        lock (_gate)
            return _entries.ToArray();
    }

    public IReadOnlyList<BrowserHistoryEntry> Search(string? query = null, int limit = 500)
    {
        lock (_gate)
        {
            IEnumerable<BrowserHistoryEntry> results = _entries;
            if (!string.IsNullOrWhiteSpace(query))
            {
                var value = query.Trim();
                results = results.Where(entry =>
                    entry.Url.Contains(value, StringComparison.OrdinalIgnoreCase) ||
                    entry.Title.Contains(value, StringComparison.OrdinalIgnoreCase));
            }

            return results
                .Take(Math.Clamp(limit, 1, 2000))
                .ToArray();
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
            .Take(Math.Clamp(limit, 1, 200))
            .ToArray();
    }

    /// <summary>Removes the entries last visited at or after the given UTC time.</summary>
    public void ClearSince(DateTime sinceUtc)
    {
        lock (_gate)
        {
            _entries.RemoveAll(entry => entry.LastVisitedUtc >= sinceUtc);
            SaveUnsafe();
            RemoveLegacyDatabase();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            SaveUnsafe();
            RemoveLegacyDatabase();
        }
    }

    internal static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        string.IsNullOrEmpty(uri.UserInfo);

    private List<BrowserHistoryEntry> ReadLegacyDatabase()
    {
        var migrated = new List<BrowserHistoryEntry>();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _legacyDatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT url, title, last_visited_ms, visit_count
            FROM history
            ORDER BY last_visited_ms DESC;
            """;

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var url = reader.GetString(0);
            if (!IsWebUrl(url))
                continue;
            try
            {
                migrated.Add(new BrowserHistoryEntry(
                    url,
                    reader.GetString(1),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)).UtcDateTime,
                    Math.Max(1, reader.GetInt32(3))));
            }
            catch (ArgumentOutOfRangeException)
            {
                // Ignore a malformed timestamp rather than aborting the migration.
            }
        }

        return migrated;
    }

    private void NormalizeEntries()
    {
        _entries = _entries
            .Where(entry => entry is not null && IsWebUrl(entry.Url))
            .GroupBy(entry => entry.Url, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(entry => entry.LastVisitedUtc).First())
            .OrderByDescending(entry => entry.LastVisitedUtc)
            .ToList();
    }

    private void TrimEntries()
    {
        // History remains complete; do not silently discard older visits during encryption.
    }

    private void SaveUnsafe() => EncryptedJsonStore.Save(_encryptedStorePath, _entries);

    private void RemoveLegacyDatabase()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            TryDeleteSensitiveFile(_legacyDatabasePath + suffix);
    }

    private static void TryDeleteSensitiveFile(string path)
    {
        if (!File.Exists(path))
            return;
        try
        {
            var length = new FileInfo(path).Length;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                var zeros = new byte[8192];
                while (length > 0)
                {
                    var count = (int)Math.Min(zeros.Length, length);
                    stream.Write(zeros, 0, count);
                    length -= count;
                }
                stream.Flush(flushToDisk: true);
            }
        }
        catch
        {
            // SSD wear levelling and snapshots mean this is only best-effort sanitization.
        }
        try { File.Delete(path); } catch { }
    }
}
