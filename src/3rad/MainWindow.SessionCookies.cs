using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;

namespace ThreeRad;

// Keeps session cookies between launches (see SessionCookieStore).
public partial class MainWindow
{
    // Restored cookies get this lifetime, so a login lasts across restarts without being kept forever.
    private static readonly TimeSpan SessionCookieLifetime = TimeSpan.FromDays(30);
    private const int MaxSessionCookies = 2000;

    private bool _sessionCookiesRestored;
    private DispatcherTimer? _sessionCookieTimer;

    private void StartSessionCookieSaving()
    {
        if (_isPrivateBrowsing || _sessionCookieTimer is not null)
            return;
        _sessionCookieTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _sessionCookieTimer.Tick += async (_, _) => await SaveSessionCookiesAsync();
        _sessionCookieTimer.Start();
    }

    /// <summary>Copies the current session cookies to the encrypted store.</summary>
    private async Task SaveSessionCookiesAsync()
    {
        if (_isPrivateBrowsing || _environment is null)
            return;
        var core = _tabs.Select(tab => tab.View?.CoreWebView2).FirstOrDefault(view => view is not null);
        if (core is null)
            return;
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync(string.Empty);
            var records = cookies
                .Where(cookie => cookie.IsSession && !string.IsNullOrWhiteSpace(cookie.Domain))
                .Take(MaxSessionCookies)
                .Select(cookie => new SessionCookieRecord(
                    cookie.Name, cookie.Value, cookie.Domain, cookie.Path,
                    cookie.IsSecure, cookie.IsHttpOnly, (int)cookie.SameSite))
                .ToList();
            SessionCookieStore.Save(_dataRoot, records);
        }
        catch (Exception ex)
        {
            CrashLog.Write("session cookies save", ex);
        }
    }

    /// <summary>Sets the saved session cookies again. Runs once, before the first page is requested.</summary>
    private void RestoreSessionCookies(CoreWebView2 core)
    {
        if (_sessionCookiesRestored)
            return;
        _sessionCookiesRestored = true;
        if (_isPrivateBrowsing)
            return;

        List<SessionCookieRecord> records;
        try
        {
            records = SessionCookieStore.Load(_dataRoot);
        }
        catch (Exception ex)
        {
            CrashLog.Write("session cookies load", ex);
            return;
        }

        var expires = DateTime.UtcNow + SessionCookieLifetime;
        foreach (var record in records)
        {
            try
            {
                var cookie = core.CookieManager.CreateCookie(record.Name, record.Value, record.Domain, record.Path);
                cookie.IsSecure = record.Secure;
                cookie.IsHttpOnly = record.HttpOnly;
                cookie.SameSite = (CoreWebView2CookieSameSiteKind)record.SameSite;
                cookie.Expires = expires;
                core.CookieManager.AddOrUpdateCookie(cookie);
            }
            catch (Exception ex)
            {
                // One malformed cookie must not stop the others from being restored.
                CrashLog.Write("session cookie restore", ex);
            }
        }
    }
}
