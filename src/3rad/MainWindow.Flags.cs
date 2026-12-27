using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;

namespace ThreeRad;

// Messages from the flags page (yourbrowser://flags, shown as 3rad://flags) and the relaunch that applies
// restart flags. Only the flags page's own origin reaches these handlers, see WebMessageReceived.
public partial class MainWindow
{
    /// <summary>Restart-flag states that the running WebView2 environment was created with.</summary>
    private Dictionary<string, bool> _startupRestartFlags = new();

    // Every text the flags page shows comes from here, so the page follows the Windows language.
    private static readonly string[] FlagsLabelKeys =
    [
        "flags.title", "flags.subtitle", "flags.warning", "flags.search", "flags.option.default",
        "flags.option.enabled", "flags.option.disabled", "flags.resetAll", "flags.relaunch",
        "flags.restartNeeded", "flags.reset", "flags.catOwn", "flags.catWebView", "flags.live",
        "flags.restart", "flags.active", "flags.inactive", "flags.noResults", "flags.runtime",
        "flags.defaultOn", "flags.defaultOff", "flags.saveError",
    ];

    private Task HandleFlagsMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        var type = ReadString(root, "type");
        switch (type)
        {
            case "ready":
                PostFlagsState(core);
                break;
            case "set":
                if (!BrowserFlags.TrySet(_settings, ReadString(root, "id"), ReadString(root, "value"), out var setError))
                {
                    PostFlagsError(core, setError);
                    break;
                }
                SaveFlagsAndPost(core);
                break;
            case "reset":
                var resetId = ReadString(root, "id");
                if (BrowserFlags.Find(resetId) is null)
                {
                    PostFlagsError(core, "unknown-flag");
                    break;
                }
                BrowserFlags.Reset(_settings, resetId!);
                SaveFlagsAndPost(core);
                break;
            case "resetAll":
                BrowserFlags.ResetAll(_settings);
                SaveFlagsAndPost(core);
                break;
            case "relaunch":
                RelaunchApplication();
                break;
        }

        return Task.CompletedTask;
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private void SaveFlagsAndPost(CoreWebView2 core)
    {
        try
        {
            if (!_isPrivateBrowsing)
                _settings.Save(SettingsPath);
        }
        catch (Exception ex)
        {
            CrashLog.Write("save flags", ex);
            PostFlagsError(core, "save-failed");
        }

        PostFlagsState(core);
    }

    private static void PostFlagsError(CoreWebView2 core, string? error) =>
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "error", error }, JsonSerializerOptions.Web));

    private void PostFlagsState(CoreWebView2 core)
    {
        var flags = BrowserFlags.All.Select(flag =>
        {
            var on = BrowserFlags.IsOn(_settings, flag.Id);
            // Own flags apply at once. A restart flag is active only when the running WebView2 was started with the
            // same value; otherwise the page asks for a restart.
            var startedWith = _startupRestartFlags.TryGetValue(flag.Id, out var started) ? started : (bool?)null;
            var active = flag.Kind == FlagKind.Live || startedWith == on;
            return new
            {
                id = flag.Id,
                category = flag.Category == FlagCategory.Own ? "own" : "webview",
                kind = flag.Kind == FlagKind.Live ? "live" : "restart",
                option = BrowserFlags.GetOption(_settings, flag.Id),
                on,
                defaultOn = flag.DefaultOn,
                active,
                needsRestart = !active,
                switchName = flag.WebViewArgument is null ? null : "--" + flag.WebViewArgument,
                title = Loc.T("flag." + flag.Id + ".title"),
                description = Loc.T("flag." + flag.Id + ".desc"),
            };
        }).ToArray();

        var labels = FlagsLabelKeys.ToDictionary(key => key, key => Loc.T(key));
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "state",
            flags,
            labels,
            runtime = _environment?.BrowserVersionString ?? string.Empty,
        }, JsonSerializerOptions.Web));
    }

    /// <summary>
    /// Starts a new process and closes this one. The new process waits for the single-instance lock
    /// (see App.Main), so the two never fight over it. Open tabs are saved on close and restored at start.
    /// </summary>
    private void RelaunchApplication()
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                ArgumentList = { SingleInstance.RelaunchArgument },
            });
        }
        catch (Exception ex)
        {
            // Without a new process, closing would lose the window; keep it open and report in the log.
            CrashLog.Write("relaunch", ex);
            return;
        }

        // The confirmation for several open tabs is skipped: the user asked for the restart.
        _closeConfirmed = true;
        Close();
    }
}
