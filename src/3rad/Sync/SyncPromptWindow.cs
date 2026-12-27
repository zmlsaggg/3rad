using System.Windows;
using System.Windows.Media;

namespace ThreeRad.Sync;

/// <summary>Asks for the master password that encrypts sync data. Returns DialogResult true when accepted.</summary>
public partial class SyncPromptWindow : Window
{
    private FrameworkElement? _anchor;

    public SyncPromptWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            PlaceUnderAnchor();
            MasterBox.Focus();
        };
    }

    /// <summary>Opens the dialog right below the button that asked for it, aligned to its right edge.</summary>
    public void PlaceUnderAnchor(FrameworkElement? anchor = null)
    {
        if (anchor is not null)
            _anchor = anchor;
        if (_anchor is null || !_anchor.IsVisible || PresentationSource.FromVisual(_anchor) is null)
            return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        var bottomRight = _anchor.PointToScreen(new System.Windows.Point(_anchor.ActualWidth, _anchor.ActualHeight));
        var dpi = PresentationSource.FromVisual(_anchor)!.CompositionTarget.TransformFromDevice.Transform(bottomRight);
        var area = SystemParameters.WorkArea;
        Left = Math.Clamp(dpi.X - ActualWidth, area.Left + 8, Math.Max(area.Left + 8, area.Right - ActualWidth - 8));
        Top = Math.Clamp(dpi.Y + 8, area.Top + 8, Math.Max(area.Top + 8, area.Bottom - ActualHeight - 8));
    }

    public string MasterPassword => MasterBox.Password;

    private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
        {
            try { DragMove(); }
            catch (InvalidOperationException) { }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Sync_Click(object sender, RoutedEventArgs e)
    {
        if (MasterBox.Password.Length < 10)
        {
            ShowError("Мастер-пароль должен содержать не менее 10 символов.");
            return;
        }
        if (!string.Equals(MasterBox.Password, ConfirmBox.Password, StringComparison.Ordinal))
        {
            ShowError("Пароли не совпадают. Введите одинаковый мастер-пароль дважды.");
            return;
        }
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
