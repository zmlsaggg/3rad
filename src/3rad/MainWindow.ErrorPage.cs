using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;

namespace ThreeRad;

// Our own page for failed connections. WebView2's built-in page carries Microsoft Edge branding.
public partial class MainWindow
{
    private sealed record FailedPage(string Url, string Status);

    private readonly Dictionary<CoreWebView2, FailedPage> _failedPages = new();

    /// <summary>
    /// Replaces a failed page with 3rad's error page. Certificate problems keep WebView2's own warning,
    /// because it is a security decision and must not be softened.
    /// </summary>
    private bool ShowOwnErrorPage(CoreWebView2 core, CoreWebView2WebErrorStatus status, string? tabUrl = null)
    {
        var name = status.ToString();
        if (name.StartsWith("Certificate", StringComparison.Ordinal) ||
            name == "ClientCertificateContainsErrors" || name == "OperationCanceled")
            return false;
        // After a connection error WebView2 can report a service address as the source. The address the tab
        // was going to is then the failed page, so the own error page still replaces Edge's page.
        var failedUrl = BrowserHistoryStore.IsWebUrl(core.Source) ? core.Source : tabUrl ?? string.Empty;
        // An error on the error page itself must not start a loop.
        if (InternalPages.IsInternal(failedUrl) || !BrowserHistoryStore.IsWebUrl(failedUrl))
            return false;

        _failedPages[core] = new FailedPage(failedUrl, name);
        core.Navigate(InternalPages.ErrorUrl);
        return true;
    }

    private readonly Dictionary<BrowserTab, List<DateTime>> _autoReloads = new();

    /// <summary>At most three automatic reloads of one tab within two minutes.</summary>
    private bool AllowAutoReload(BrowserTab tab)
    {
        if (!_autoReloads.TryGetValue(tab, out var times))
            _autoReloads[tab] = times = new List<DateTime>();
        var now = DateTime.UtcNow;
        times.RemoveAll(time => now - time > TimeSpan.FromMinutes(2));
        if (times.Count >= 3)
            return false;
        times.Add(now);
        return true;
    }

    private static string ReasonText(string status) => status switch
    {
        "ConnectionAborted" => "Подключение прервано",
        "ConnectionReset" => "Соединение сброшено",
        "Disconnected" => "Соединение потеряно",
        "Timeout" => "Сайт слишком долго не отвечает",
        "ServerUnreachable" => "Сервер недоступен",
        "CannotConnect" => "Не удаётся подключиться к сайту",
        "HostNameNotResolved" => "Адрес сайта не найден",
        "RedirectFailed" => "Ошибка перенаправления",
        "ErrorHttpInvalidServerResponse" => "Сервер вернул некорректный ответ",
        "ValidAuthenticationCredentialsRequired" or "ValidProxyAuthenticationRequired" => "Требуется авторизация",
        _ => "Не удалось открыть страницу"
    };

    private void HandleErrorMessage(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var type = message.RootElement.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        var hasFailure = _failedPages.TryGetValue(core, out var failed);

        switch (type)
        {
            case "ready":
                if (hasFailure)
                    core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                    {
                        type = "state",
                        url = failed!.Url,
                        reason = ReasonText(failed.Status)
                    }, JsonSerializerOptions.Web));
                else
                    core.Navigate(InternalPages.StartUrl);
                break;
            case "retry":
                if (hasFailure)
                {
                    _failedPages.Remove(core);
                    core.Navigate(failed!.Url);
                }
                break;
            case "back":
                _failedPages.Remove(core);
                if (core.CanGoBack)
                    core.GoBack();
                else
                    core.Navigate(InternalPages.StartUrl);
                break;
        }
    }
}
