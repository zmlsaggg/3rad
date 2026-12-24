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
        if (!message.RootElement.TryGetProperty("type", out var type) || type.GetString() != "importTheme")
            return;
        await System.Windows.Threading.Dispatcher.Yield();
        await ImportBrowserThemeAsync();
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
            MessageBox.Show(this,
                $"Тема «{imported.Name}» импортирована и применена. Прочитана только цветовая палитра; код расширения не запускался.",
                "Импорт оформления", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось импортировать тему.\n\n" + ex.Message,
                "Импорт оформления", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
