using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;

namespace ThreeRad;

/// <summary>The extensions page: catalog, installation, updates and switches.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan ExtensionCheckInterval = TimeSpan.FromHours(24);

    // What is happening to an extension, or why it failed. Shown next to it until the next action.
    private sealed record ExtensionJob(string Text, bool Busy);

    // One store for the whole process: each window used to create its own store with its own HttpClient,
    // which was never disposed, so every new window left sockets and threads behind.
    private static readonly ExtensionStore _extensionStore = new();
    private readonly ExtensionManager _extensions;
    private readonly Dictionary<string, ExtensionJob> _extensionJobs = new();
    private string _extensionStatus = string.Empty;
    private bool _extensionCheckBusy;

    private Task OpenExtensionsAsync() => OpenInternalPageAsync(InternalPages.ExtensionsUrl);

    private async Task StartExtensionsAsync(CoreWebView2Profile profile)
    {
        try
        {
            await _extensions.StartAsync(profile);
        }
        catch (Exception ex)
        {
            _extensionStatus = "Встроенные расширения не установлены: " + ex.Message;
            SendExtensionsState();
            return;
        }

        SendExtensionsState();
        await UpdateExtensionsAsync(force: false);
    }

    private static string? JsonString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool JsonBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Installs an extension from a folder that holds its manifest.json (developer mode style). The folder is
    /// copied into the profile folder, so the original can change or go away afterwards.
    /// </summary>
    private async Task LoadUnpackedExtensionAsync(CoreWebView2 core)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Выберите папку распакованного расширения (с manifest.json)"
        };
        if (picker.ShowDialog(this) != true)
            return;

        var folder = picker.FolderName;
        var manifestPath = Path.Combine(folder, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            DialogWindow.Show(this, "Расширение не загружено",
                "В выбранной папке нет manifest.json. Выберите папку, где лежит распакованное расширение.",
                accept: "Понятно");
            return;
        }

        try
        {
            var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath));
            var name = manifest?["name"]?.GetValue<string>() ?? Path.GetFileName(folder);
            var version = manifest?["version"]?.GetValue<string>() ?? "0";
            var candidate = new ImportedBrowserExtension(
                "local-" + Path.GetFileName(folder), name, version, folder);
            var imported = await _extensions.ImportUnpackedAsync(core.Profile, [candidate]);
            if (imported == 0)
                DialogWindow.Show(this, "Расширение не загружено",
                    "Проверьте, что manifest.json совместим (Manifest V2 или V3) и папка не повреждена.",
                    accept: "Понятно");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            CrashLog.Write("load unpacked extension", ex);
            DialogWindow.Show(this, "Расширение не загружено",
                "Не удалось прочитать папку расширения: " + ex.Message, accept: "Понятно");
        }
        SendExtensionsState();
    }

    private async Task HandleExtensionsMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        // Pages send partial messages; a missing field must not throw on the UI thread.
        var type = JsonString(root, "type");
        switch (type)
        {
            case "ready":
                core.PostWebMessageAsJson(BuildExtensionsState());
                return;
            case "list":
                await SendStoreItemsAsync(core, JsonString(root, "source") ?? "", JsonString(root, "value") ?? "");
                return;
            case "update":
                await UpdateExtensionsAsync(force: true);
                return;
            case "loadUnpacked":
                await LoadUnpackedExtensionAsync(core);
                return;
        }

        var id = JsonString(root, "id");
        if (id is null || !ExtensionStore.IsId(id))
            return;

        var installed = _extensions.Installed.FirstOrDefault(extension => extension.Id == id);
        switch (type)
        {
            case "pin":
                var pinned = JsonBool(root, "value");
                if (pinned)
                {
                    if (!_settings.PinnedExtensions.Contains(id, StringComparer.OrdinalIgnoreCase))
                        _settings.PinnedExtensions.Add(id);
                }
                else
                {
                    _settings.PinnedExtensions.RemoveAll(item => item.Equals(id, StringComparison.OrdinalIgnoreCase));
                }
                _settings.Save(SettingsPath);
                RefreshPinnedExtensions();
                SendExtensionsState();
                break;
            case "details":
                await SendStoreDetailsAsync(core, id);
                break;
            case "install":
                await InstallExtensionAsync(core.Profile, id, pinAfterInstall: true);
                break;
            case "enable":
                var enabled = JsonBool(root, "value");
                await RunExtensionJobAsync(id, enabled ? "Включаем…" : "Выключаем…",
                    () => _extensions.SetEnabledAsync(core.Profile, id, enabled));
                break;
            case "options" when installed?.OptionsUrl is { } options:
                await CreateTabAsync(options);
                break;
            case "popup" when installed?.PopupUrl is { } popup:
                OpenExtensionPopup(id, popup, ExtensionsMenuButton);
                break;
            case "remove" when installed is { BuiltIn: false }:
                // A dialog must not run its message loop inside the WebView2 event that asked for it.
                await Dispatcher.Yield();
                if (DialogWindow.Show(this, $"Удалить «{installed.Name}»?", "Настройки расширения тоже будут удалены.",
                        accept: "Удалить", cancel: "Отмена"))
                {
                    await RunExtensionJobAsync(id, "Удаляем…", async () =>
                    {
                        await ForgetFarewellPageAsync(core.Profile, id);
                        await _extensions.RemoveAsync(core.Profile, id);
                    });
                }
                break;
        }
    }

    /// <summary>
    /// Many extensions ask Chromium to open a page once they are removed. WebView2 has no tab for it and shows
    /// a bare window outside of 3rad, so the address is cleared first. Only the extension itself can do that.
    /// </summary>
    private async Task ForgetFarewellPageAsync(CoreWebView2Profile profile, string id)
    {
        CoreWebView2Controller? hidden = null;
        try
        {
            // A disabled extension cannot open its own pages.
            await _extensions.SetEnabledAsync(profile, id, enabled: true);

            hidden = await _environment!.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(this).Handle);
            hidden.IsVisible = false;
            var loaded = new TaskCompletionSource();
            hidden.CoreWebView2.NavigationCompleted += (_, _) => loaded.TrySetResult();
            hidden.CoreWebView2.Navigate($"chrome-extension://{_settings.Extensions[id]}/manifest.json");
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await hidden.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                """{"expression":"chrome.runtime.setUninstallURL('')","awaitPromise":true}""")
                .WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // The extension is still removed; at worst its page appears.
        }
        finally
        {
            hidden?.Close();
        }
    }

    private static readonly System.Text.RegularExpressions.Regex StorePackageId =
        new(@"[?&]x=id%3D([a-p]{32})|[?&]x=id=([a-p]{32})|[?&]id=([a-p]{32})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Takes over a Chrome Web Store package download (clients2.google.com/service/update2/crx) and installs the
    /// extension through 3rad's store path. Returns false for every other download.
    /// </summary>
    private bool TryInstallStorePackage(CoreWebView2 core, CoreWebView2DownloadStartingEventArgs args)
    {
        var source = args.DownloadOperation.Uri;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            !uri.Host.Equals("clients2.google.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.StartsWith("/service/update2/crx", StringComparison.OrdinalIgnoreCase))
            return false;

        var match = StorePackageId.Match(Uri.UnescapeDataString(uri.Query));
        var id = match.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).FirstOrDefault(group => group.Success)?.Value;
        if (id is null || !ExtensionStore.IsId(id))
            return false;

        args.Cancel = true;
        args.Handled = true;
        _ = InstallExtensionAsync(core.Profile, id, pinAfterInstall: false);
        return true;
    }

    private Task InstallExtensionAsync(CoreWebView2Profile profile, string id, bool pinAfterInstall = false) =>
        RunExtensionJobAsync(id, "Загрузка…", async () =>
        {
            await _extensions.InstallAsync(
                profile, _extensionStore, id, _environment!.BrowserVersionString.Split(' ')[0],
                percent => SetExtensionJob(id, new ExtensionJob(
                    percent < 100 ? $"Загрузка {percent} %" : "Проверяем подпись…", Busy: true)));

            if (pinAfterInstall && !_isPrivateBrowsing)
            {
                if (!_settings.PinnedExtensions.Contains(id, StringComparer.OrdinalIgnoreCase))
                    _settings.PinnedExtensions.Add(id);
                _settings.Save(SettingsPath);
                RefreshPinnedExtensions();
            }
        });

    private async Task RunExtensionJobAsync(string id, string text, Func<Task> action)
    {
        if (_extensionJobs.GetValueOrDefault(id) is { Busy: true })
            return;

        SetExtensionJob(id, new ExtensionJob(text, Busy: true));
        try
        {
            await action();
            SetExtensionJob(id, null);
        }
        catch (Exception ex)
        {
            SetExtensionJob(id, new ExtensionJob("Не получилось: " + ex.Message, Busy: false));
        }
    }

    private void SetExtensionJob(string id, ExtensionJob? job)
    {
        if (job is null)
            _extensionJobs.Remove(id);
        else
            _extensionJobs[id] = job;
        SendExtensionsState();
    }

    /// <summary>Installs newer store versions. Filter lists of ad blockers only arrive this way.</summary>
    private async Task UpdateExtensionsAsync(bool force)
    {
        if (_extensionCheckBusy ||
            !force && DateTime.UtcNow - _settings.LastExtensionCheckUtc < ExtensionCheckInterval)
            return;

        _extensionCheckBusy = true;
        _extensionStatus = "Проверяем обновления…";
        SendExtensionsState();
        try
        {
            var updates = await _extensions.FindUpdatesAsync(_extensionStore);
            foreach (var id in updates)
            {
                if (_tabs.Select(tab => tab.View?.CoreWebView2).FirstOrDefault(core => core is not null) is { } core)
                    await InstallExtensionAsync(core.Profile, id);
            }

            var failed = updates.Count(id => _extensionJobs.ContainsKey(id));
            _extensionStatus = updates.Count == 0 ? "Обновлений нет"
                : failed > 0 ? $"Обновлено: {updates.Count - failed}, с ошибкой: {failed}"
                : $"Обновлено: {updates.Count}";
            _settings.LastExtensionCheckUtc = DateTime.UtcNow;
            _settings.Save(SettingsPath);
        }
        catch (Exception ex)
        {
            _extensionStatus = "Не удалось проверить обновления: " + ex.Message;
        }

        _extensionCheckBusy = false;
        SendExtensionsState();
    }

    private async Task SendStoreItemsAsync(CoreWebView2 core, string source, string value)
    {
        try
        {
            var items = source switch
            {
                "search" => await _extensionStore.SearchAsync(value),
                "category" => await _extensionStore.GetCategoryAsync(value),
                _ => await _extensionStore.GetPopularAsync()
            };
            PostToExtensionsPage(core, new
            {
                type = "list", source, value,
                items = items.Select(item => new { item.Id, item.Name, item.Icon, item.Rating, item.Users, item.Summary })
            });
        }
        catch (Exception ex)
        {
            PostToExtensionsPage(core, new { type = "list", source, value, error = ex.Message });
        }
    }

    private async Task SendStoreDetailsAsync(CoreWebView2 core, string id)
    {
        try
        {
            PostToExtensionsPage(core, new { type = "details", id, details = await _extensionStore.GetDetailsAsync(id) });
        }
        catch (Exception ex)
        {
            PostToExtensionsPage(core, new { type = "details", id, error = ex.Message });
        }
    }

    private void PostToExtensionsPage(CoreWebView2 core, object message)
    {
        // The tab may have been closed or have left the page while the store was answering.
        if (_tabs.Any(tab => tab.View?.CoreWebView2 == core) && InternalPages.IsExtensions(core.Source))
            core.PostWebMessageAsJson(JsonSerializer.Serialize(message, JsonSerializerOptions.Web));
    }

    private void SendExtensionsState()
    {
        RefreshPinnedExtensions();
        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is { } core && InternalPages.IsExtensions(core.Source))
                core.PostWebMessageAsJson(BuildExtensionsState());
        }

        SendSettingsState();
    }

    private string BuildExtensionsState() => JsonSerializer.Serialize(new
    {
        type = "state",
        installed = _extensions.Installed.Select(extension => new
        {
            extension.Id,
            extension.Name,
            extension.Version,
            extension.Enabled,
            extension.BuiltIn,
            pinned = _settings.PinnedExtensions.Contains(extension.Id, StringComparer.OrdinalIgnoreCase),
            hasOptions = extension.OptionsUrl is not null,
            hasPopup = extension.PopupUrl is not null
        }),
        jobs = _extensionJobs,
        status = _extensionStatus,
        checking = _extensionCheckBusy
    }, JsonSerializerOptions.Web);

    private ExtensionPopupWindow? _extensionPopup;
    private DateTime _extensionPopupClosedAt = DateTime.MinValue;

    /// <summary>
    /// Shows an extension's popup under its toolbar button. One popup window with one view serves every open;
    /// a click on the same button hides it (the window deactivates on mouse down first, so a reopen within
    /// half a second of hiding is ignored). If the view cannot start, the page opens in a tab instead.
    /// </summary>
    private void OpenExtensionPopup(string extensionId, string popupUrl, FrameworkElement anchor)
    {
        if (_extensionPopup is { IsOpen: true } open)
        {
            open.Dismiss();
            return;
        }
        if (DateTime.UtcNow - _extensionPopupClosedAt < TimeSpan.FromMilliseconds(500))
            return;
        if (_environment is null)
        {
            _ = CreateTabAsync(popupUrl);
            return;
        }

        if (_extensionPopup is null)
        {
            _extensionPopup = new ExtensionPopupWindow { Owner = this, OptionsPageFor = OptionsPageFor };
            _extensionPopup.Gone += () => _extensionPopupClosedAt = DateTime.UtcNow;
        }
        var core = _activeTab?.View?.CoreWebView2;
        var activeUrl = core?.Source is { Length: > 0 } source ? source : (_activeTab?.Url ?? string.Empty);
        var activeTitle = core?.DocumentTitle ?? string.Empty;
        _ = OpenExtensionPopupAsync(_extensionPopup, popupUrl, anchor, activeUrl, activeTitle);
        DiagLog.Event("extension popup: " + extensionId);
    }

    private async Task OpenExtensionPopupAsync(ExtensionPopupWindow popup, string popupUrl, FrameworkElement anchor,
        string activeUrl, string activeTitle)
    {
        var shown = await popup.OpenAsync(_environment!, popupUrl, anchor, activeUrl, activeTitle,
            url => _ = CreateTabAsync(url));
        if (shown)
            return;

        // A popup whose view failed once keeps failing, so it is replaced by a new window, and the page is tried once more.
        CrashLog.Info("Extension popup unavailable; a new popup window is tried once.");
        popup.Shutdown();
        var fresh = new ExtensionPopupWindow { Owner = this, OptionsPageFor = OptionsPageFor };
        fresh.Gone += () => _extensionPopupClosedAt = DateTime.UtcNow;
        _extensionPopup = fresh;
        shown = await fresh.OpenAsync(_environment!, popupUrl, anchor, activeUrl, activeTitle,
            url => _ = CreateTabAsync(url));
        if (shown)
            return;

        // Both popup views failed: WebView2 cannot start another view right now. The page still opens, in a tab,
        // so the extension works instead of showing a dead-end message.
        CrashLog.Info("Extension popup unavailable after a retry; the page opens in a tab.");
        fresh.Shutdown();
        _extensionPopup = null;
        _ = CreateTabAsync(popupUrl);
    }

    /// <summary>Reads the options page of an installed extension from its manifest (options_ui, or options_page for MV2).</summary>
    private (string Url, bool InTab)? OptionsPageFor(string extensionId)
    {
        try
        {
            var text = _extensions.ReadPackageText(extensionId, "manifest.json");
            if (text is null || System.Text.Json.Nodes.JsonNode.Parse(text) is not System.Text.Json.Nodes.JsonObject manifest)
                return null;
            string? page;
            bool inTab;
            if (manifest["options_ui"] is System.Text.Json.Nodes.JsonObject ui)
            {
                page = ui["page"]?.GetValue<string>();
                inTab = ui["open_in_tab"]?.GetValue<bool>() == true;
            }
            else
            {
                page = manifest["options_page"]?.GetValue<string>();
                inTab = true;
            }
            if (string.IsNullOrWhiteSpace(page) || page.Contains("..", StringComparison.Ordinal))
                return null;
            return ($"chrome-extension://{extensionId}/{page.TrimStart('/')}", inTab);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException or IOException)
        {
            CrashLog.Write("extension options page", ex);
            return null;
        }
    }

    private void RefreshPinnedExtensions()
    {
        PinnedExtensionsPanel.Children.Clear();
        foreach (var id in _settings.PinnedExtensions.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var extension = _extensions.Installed.FirstOrDefault(item =>
                item.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && item.Enabled);
            if (extension is null) continue;

            object content;
            if (_extensions.FindIcon(id) is { } iconPath)
            {
                try
                {
                    var icon = new BitmapImage();
                    icon.BeginInit();
                    icon.CacheOption = BitmapCacheOption.OnLoad;
                    icon.DecodePixelWidth = 24;
                    icon.UriSource = new Uri(iconPath, UriKind.Absolute);
                    icon.EndInit();
                    icon.Freeze();
                    content = new Image { Source = icon, Width = 20, Height = 20, Stretch = Stretch.Uniform };
                }
                catch
                {
                    content = new TextBlock { Text = extension.Name.Length > 0 ? extension.Name[..1].ToUpperInvariant() : "E",
                        FontWeight = FontWeights.SemiBold, VerticalAlignment = System.Windows.VerticalAlignment.Center };
                }
            }
            else
            {
                content = new TextBlock { Text = extension.Name.Length > 0 ? extension.Name[..1].ToUpperInvariant() : "E",
                    FontWeight = FontWeights.SemiBold, VerticalAlignment = System.Windows.VerticalAlignment.Center };
            }

            var button = new Button
            {
                Style = (Style)FindResource("ToolbarButton"),
                Content = content,
                Width = 34,
                Height = 34,
                Padding = new Thickness(5),
                Margin = new Thickness(1, 0, 1, 0),
                ToolTip = extension.Name
            };
            button.Click += (_, _) =>
            {
                if (extension.PopupUrl is { } popup)
                    OpenExtensionPopup(extension.Id, popup, button);
                else
                    _ = CreateTabAsync(extension.OptionsUrl ?? InternalPages.ExtensionsUrl);
            };
            button.ContextMenu = BuildExtensionMenu(extension);
            PinnedExtensionsPanel.Children.Add(button);
        }
    }

    /// <summary>Dropdown next to the menu button: every installed extension, with pin and open actions.</summary>
    private void OpenExtensionsMenu()
    {
        ExtensionsMenuList.Children.Clear();
        var installed = _extensions.Installed.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (installed.Count == 0)
        {
            ExtensionsMenuList.Children.Add(new TextBlock
            {
                Text = "Расширений пока нет",
                Margin = new Thickness(14, 10, 14, 10),
                Foreground = (Brush)FindResource("MutedForeground")
            });
        }
        foreach (var extension in installed)
            ExtensionsMenuList.Children.Add(BuildExtensionMenuRow(extension));
        ExtensionsMenu.IsOpen = true;
    }

    private UIElement BuildExtensionMenuRow(InstalledExtension extension)
    {
        var id = extension.Id;
        var pinned = _settings.PinnedExtensions.Contains(id, StringComparer.OrdinalIgnoreCase);

        var row = new Grid { Margin = new Thickness(6, 1, 6, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new StackPanel { Orientation = Orientation.Horizontal };
        if (_extensions.FindIcon(id) is { } iconPath)
        {
            try
            {
                var icon = new BitmapImage();
                icon.BeginInit();
                icon.CacheOption = BitmapCacheOption.OnLoad;
                icon.DecodePixelWidth = 20;
                icon.UriSource = new Uri(iconPath, UriKind.Absolute);
                icon.EndInit();
                icon.Freeze();
                label.Children.Add(new Image { Source = icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), Stretch = Stretch.Uniform });
            }
            catch { /* A broken icon file leaves only the name. */ }
        }
        label.Children.Add(new TextBlock
        {
            Text = extension.Enabled ? extension.Name : extension.Name + " · выключено",
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        // A click opens the extension's own page (its popup or settings) in a tab.
        var open = new Button
        {
            Style = (Style)FindResource("SoftButton"),
            Content = label,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = 34,
            Padding = new Thickness(8, 0, 8, 0),
            IsEnabled = extension.Enabled,
            ToolTip = extension.Name
        };
        open.Click += (_, _) =>
        {
            ExtensionsMenu.IsOpen = false;
            if (extension.PopupUrl is { } popup)
                OpenExtensionPopup(extension.Id, popup, ExtensionsMenuButton);
            else
                _ = CreateTabAsync(extension.OptionsUrl ?? InternalPages.ExtensionsUrl);
        };
        Grid.SetColumn(open, 0);

        var pin = new Button
        {
            Style = (Style)FindResource("ToolbarButton"),
            Content = pinned ? "\uE77A" : "\uE718",
            Width = 34,
            Height = 34,
            ToolTip = pinned ? "Открепить от панели" : "Закрепить на панели",
            IsEnabled = extension.Enabled || pinned
        };
        pin.Click += (_, _) =>
        {
            if (pinned)
                _settings.PinnedExtensions.RemoveAll(item => item.Equals(id, StringComparison.OrdinalIgnoreCase));
            else if (!_settings.PinnedExtensions.Contains(id, StringComparer.OrdinalIgnoreCase))
                _settings.PinnedExtensions.Add(id);
            _settings.Save(SettingsPath);
            RefreshPinnedExtensions();
            OpenExtensionsMenu();
        };
        Grid.SetColumn(pin, 1);

        // Turning the extension on or off from the menu, also when it is off (its page cannot open then).
        var toggle = new Button
        {
            Style = (Style)FindResource("SoftButton"),
            Content = extension.Enabled ? "Выкл." : "Вкл.",
            Height = 34,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = extension.Enabled ? "Выключить расширение" : "Включить расширение",
            IsEnabled = _activeTab?.View?.CoreWebView2 is not null
        };
        toggle.Click += (_, _) =>
        {
            var core = _activeTab?.View?.CoreWebView2;
            if (core is null)
                return;
            _ = HandleExtensionsMessageAsync(core, JsonSerializer.Serialize(new { type = "enable", id, value = !extension.Enabled }));
            ExtensionsMenu.IsOpen = false;
        };
        Grid.SetColumn(toggle, 2);

        row.Children.Add(open);
        row.Children.Add(pin);
        row.Children.Add(toggle);
        return row;
    }

    /// <summary>Right-click menu of a pinned extension: open, settings, store page, unpin, enable, remove.</summary>
    private ContextMenu BuildExtensionMenu(InstalledExtension extension)
    {
        var menu = new ContextMenu();
        var id = extension.Id;
        var core = _activeTab?.View?.CoreWebView2;

        void Add(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add("Открыть во вкладке", () => _ = CreateTabAsync(extension.PopupUrl ?? extension.OptionsUrl ?? InternalPages.ExtensionsUrl));
        Add("Настройки расширения", () => _ = CreateTabAsync(extension.OptionsUrl!), extension.OptionsUrl is not null);
        Add("Страница в Chrome Web Store", () => _ = CreateTabAsync("https://chromewebstore.google.com/detail/" + id),
            !extension.BuiltIn);
        Add("Открепить от панели", () => UnpinExtension(id));
        Add(extension.Enabled ? "Выключить" : "Включить", () => _ = HandleExtensionsMessageAsync(core!,
            JsonSerializer.Serialize(new { type = "enable", id, value = !extension.Enabled })), core is not null);
        Add("Сведения", () => DialogWindow.Show(this, extension.Name,
            "Версия: " + extension.Version + "\n" +
            "Состояние: " + (extension.Enabled ? "включено" : "выключено") + "\n" +
            "Встроенное: " + (extension.BuiltIn ? "да" : "нет") + "\n" +
            "Страница настроек: " + (extension.OptionsUrl is null ? "нет" : "есть") + "\n" +
            "Идентификатор: " + id, accept: "Закрыть"));
        menu.Items.Add(new Separator());
        Add("Удалить расширение…", () => _ = HandleExtensionsMessageAsync(core!,
            JsonSerializer.Serialize(new { type = "remove", id })), core is not null && !extension.BuiltIn);
        return menu;
    }

    private void UnpinExtension(string id)
    {
        _settings.PinnedExtensions.RemoveAll(item => item.Equals(id, StringComparison.OrdinalIgnoreCase));
        _settings.Save(SettingsPath);
        RefreshPinnedExtensions();
        SendExtensionsState();
    }
}
