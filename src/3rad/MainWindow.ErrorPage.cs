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

        // A short connection drop is retried silently, with no error page, as long as the drop repeats.
        // The error page appears only after the retries are used up.
        if (TransientStatuses.Contains(name))
        {
            _quietRetries.TryGetValue(core, out var done);
            if (done < QuietRetryDelays.Length)
            {
                _quietRetries[core] = done + 1;
                RetryQuietlyAsync(core, failedUrl, QuietRetryDelays[done]);
                return true;
            }
        }

        _failedPages[core] = new FailedPage(failedUrl, name);
        core.Navigate(InternalPages.ErrorUrl);
        return true;
    }

    private static readonly HashSet<string> TransientStatuses = new()
    {
        "ConnectionAborted", "ConnectionReset", "Disconnected", "CannotConnect"
    };

    private static readonly TimeSpan[] QuietRetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    /// <summary>Silent retries used by each page since its last successful navigation.</summary>
    private readonly Dictionary<CoreWebView2, int> _quietRetries = new();

    private async void RetryQuietlyAsync(CoreWebView2 core, string url, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay);
            await Dispatcher.InvokeAsync(() => core.Navigate(url));
        }
        catch (Exception ex)
        {
            CrashLog.Write("quiet retry failed", ex);
        }
    }

    /// <summary>
    /// A page on this computer (for example a local router the website pairs with) that does not answer.
    /// Saying which address failed is more useful than a generic network message.
    /// </summary>
    internal static string? LoopbackReason(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !uri.Host.Equals("127.0.0.1", StringComparison.Ordinal) && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return null;
        // Connection refused on loopback: nothing listens on that port. The program is not running, or it listens elsewhere.
        return $"На этом компьютере ничего не отвечает по адресу {uri.Host}:{uri.Port}. Локальная программа не запущена " +
               "или работает на другом порту. Запустите её и нажмите «Повторить».";
    }

    /// <summary>The error code as Chromium-based browsers name it, shown under the reason so the cause is visible.</summary>
    private static string ErrorCode(string status) => status switch
    {
        "ConnectionAborted" => "ERR_CONNECTION_ABORTED",
        "ConnectionReset" => "ERR_CONNECTION_RESET",
        "Disconnected" => "ERR_INTERNET_DISCONNECTED",
        "Timeout" => "ERR_TIMED_OUT",
        "ServerUnreachable" => "ERR_ADDRESS_UNREACHABLE",
        "CannotConnect" => "ERR_CONNECTION_FAILED",
        "HostNameNotResolved" => "ERR_NAME_NOT_RESOLVED",
        "ErrorHttpInvalidServerResponse" => "ERR_INVALID_RESPONSE",
        _ => status
    };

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
                        reason = LoopbackReason(failed.Url) ?? ReasonText(failed.Status),
                        code = ErrorCode(failed.Status)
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
