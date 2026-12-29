using System;
using System.Linq;
using System.Windows;
using ThreeRad.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using ThreeRad.Themes;

namespace ThreeRad;

public partial class MainWindow
{
    private Task OpenStoreAsync() => CreateTabAsync(InternalPages.StoreUrl);

    private async Task HandleStoreMessageAsync(CoreWebView2 core, string json)
    {
        using var message = System.Text.Json.JsonDocument.Parse(json);
        if (!message.RootElement.TryGetProperty("type", out var typeElement) || typeElement.GetString() is not { } type)
            return;

        switch (type)
        {
            case "ready":
                core.PostWebMessageAsJson(BuildStoreState());
                break;
            case "applyTheme":
                if (message.RootElement.TryGetProperty("id", out var idElement) && idElement.GetString() is { } id &&
                    ThemeCatalog.GetAll(_settings.ImportedThemes).Any(theme => theme.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                {
                    _settings.ThemeId = id;
                    SaveAndApplySettings();
                    core.PostWebMessageAsJson(BuildStoreState());
                }
                break;
            case "importTheme":
                await System.Windows.Threading.Dispatcher.Yield();
                await ImportBrowserThemeAsync();
                break;
            case "toggleAnimation":
                // Turns the wallpaper animation of the current theme on or off; the switch in settings shows the same value.
                _settings.AnimateWallpaper = !WallpaperAnimated;
                SaveAndApplySettings();
                core.PostWebMessageAsJson(BuildStoreState());
                break;
        }
    }

    private string BuildStoreState() => System.Text.Json.JsonSerializer.Serialize(new
    {
        type = "state",
        themeId = Theme.Id,
        animateWallpaper = WallpaperAnimated,
        animatable = Theme.Animatable,
        themes = ThemeCatalog.GetAll(_settings.ImportedThemes).Select(theme => new
        {
            id = theme.Id,
            name = theme.Name,
            page = ThemeColors.Css(theme.Page),
            strip = ThemeColors.Css(theme.TabStrip),
            toolbar = ThemeColors.Css(theme.Toolbar),
            address = ThemeColors.Css(theme.Address),
            text = ThemeColors.Css(theme.Text),
            wallpaper = theme.Wallpaper,
            animated = theme.AnimatedByDefault,
            animatable = theme.Animatable
        })
    }, System.Text.Json.JsonSerializerOptions.Web);

    private void SendStoreState()
    {
        var json = BuildStoreState();
        foreach (var tab in _tabs)
            if (tab.View?.CoreWebView2 is { } core && InternalPages.IsStore(core.Source))
                core.PostWebMessageAsJson(json);
    }

    private async Task ImportBrowserThemeAsync()
    {
        var picker = new OpenFileDialog
        {
            Title = "Импорт цветовой темы",
            Filter = "Темы Chrome/Edge/Firefox (*.crx;*.xpi)|*.crx;*.xpi",
            CheckFileExists = true,
            Multiselect = false
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var imported = await Task.Run(() => BrowserThemeImporter.Import(picker.FileName));
            _settings.ImportedThemes ??= [];
            _settings.ImportedThemes.RemoveAll(theme => theme.Id.Equals(imported.Id, StringComparison.OrdinalIgnoreCase));
            _settings.ImportedThemes.Add(imported);
            _settings.ImportedThemes = _settings.ImportedThemes.TakeLast(64).ToList();
            _settings.ThemeId = imported.Id;
            SaveAndApplySettings();
            SendSettingsState();
            SendStoreState();
            DialogWindow.Show(this, "Импорт оформления",
                $"Тема «{imported.Name}» импортирована и применена. Прочитана только цветовая палитра; код расширения не запускался.",
                accept: "Понятно");
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Импорт оформления", "Не удалось импортировать тему.\n\n" + ex.Message,
                accept: "Понятно");
        }
    }
}
