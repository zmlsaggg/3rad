using System.Windows;

namespace ThreeRad.Sync;

/// <summary>Asks for the master password that encrypts sync data. Returns DialogResult true when accepted.</summary>
public partial class SyncPromptWindow : Window
{
    public SyncPromptWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => MasterBox.Focus();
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
