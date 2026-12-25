using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ThreeRad.Sync;

internal sealed class SyncPromptWindow : Window
{
    private readonly PasswordBox _password = new();
    private readonly PasswordBox _confirm = new();

    public string MasterPassword => _password.Password;

    public SyncPromptWindow()
    {
        Title = "Синхронизация устройств · 3rad";
        Width = 470;
        Height = 350;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(17, 18, 22));
        Foreground = Brushes.White;
        ShowInTaskbar = false;

        var layout = new StackPanel { Margin = new Thickness(26), VerticalAlignment = VerticalAlignment.Center };
        layout.Children.Add(new TextBlock
        {
            Text = "Облачная синхронизация",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 8)
        });
        layout.Children.Add(new TextBlock
        {
            Text = "Мастер-пароль шифрует историю, cookies и сохранённые пароли перед отправкой в Google Drive. Он одинаковый на всех устройствах и не отправляется в облако.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(177, 181, 193)),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 16)
        });
        layout.Children.Add(new TextBlock { Text = "Мастер-пароль (не менее 10 символов)", Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 5) });
        _password.PasswordChar = '●';
        _password.Padding = new Thickness(10, 8, 10, 8);
        _password.Background = new SolidColorBrush(Color.FromRgb(36, 40, 50));
        _password.Foreground = Brushes.White;
        layout.Children.Add(_password);
        layout.Children.Add(new TextBlock { Text = "Повторите пароль", Foreground = Brushes.White, Margin = new Thickness(0, 12, 0, 5) });
        _confirm.PasswordChar = '●';
        _confirm.Padding = new Thickness(10, 8, 10, 8);
        _confirm.Background = new SolidColorBrush(Color.FromRgb(36, 40, 50));
        _confirm.Foreground = Brushes.White;
        layout.Children.Add(_confirm);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancel = new Button { Content = "Отмена", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var sync = new Button
        {
            Content = "Синхронизировать",
            Padding = new Thickness(16, 8, 16, 8),
            Background = new SolidColorBrush(Color.FromRgb(69, 64, 168)),
            Foreground = Brushes.White,
            IsDefault = true
        };
        cancel.Click += (_, _) => DialogResult = false;
        sync.Click += (_, _) =>
        {
            if (_password.Password.Length < 10)
            {
                MessageBox.Show(this, "Мастер-пароль должен содержать не менее 10 символов.", "3rad", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!string.Equals(_password.Password, _confirm.Password, StringComparison.Ordinal))
            {
                MessageBox.Show(this, "Пароли не совпадают.", "3rad", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(sync);
        layout.Children.Add(buttons);
        Content = layout;
    }
}
