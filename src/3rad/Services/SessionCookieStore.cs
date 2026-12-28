using System.IO;
using ThreeRad.Security;

namespace ThreeRad.Services;

/// <summary>
/// One session cookie as saved between launches. Only the fields needed to set the cookie again.
/// </summary>
internal sealed record SessionCookieRecord(
    string Name,
    string Value,
    string Domain,
    string Path,
    bool Secure,
    bool HttpOnly,
    int SameSite);

/// <summary>
/// WebView2 forgets session cookies (those without an expiry date) when the app closes, so a site that
/// signs the user in with one asks for a new login after every restart. This store keeps them, encrypted
/// with the same DPAPI-protected store as the other local data.
/// </summary>
internal static class SessionCookieStore
{
    private const string FileName = "session-cookies.json";

    public static List<SessionCookieRecord> Load(string dataRoot) =>
        EncryptedJsonStore.LoadOrMigrate(Path.Combine(dataRoot, FileName), static () => new List<SessionCookieRecord>());

    public static void Save(string dataRoot, IReadOnlyList<SessionCookieRecord> items) =>
        EncryptedJsonStore.Save(Path.Combine(dataRoot, FileName), items.ToList());

    /// <summary>Removes the saved copy. Used when the user clears cookies, so they do not come back.</summary>
    public static void Delete(string dataRoot)
    {
        var path = Path.Combine(dataRoot, FileName);
        foreach (var file in new[] { path, path + ".enc" })
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
