using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ThreeRad.Services;

namespace ThreeRad;

public partial class PasswordManagerWindow : Window
{
    private readonly PasswordVault _vault;
    private IReadOnlyList<SavedCredential> _all = [];
    private SavedCredential? _selected;

    internal PasswordManagerWindow(PasswordVault vault)
    {
        InitializeComponent();
        _vault = vault;
        RefreshList();
        DeleteButton.IsEnabled = false;
    }

    private void RefreshList()
    {
        _all = _vault.GetAll();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text.Trim();
        CountText.Text = _all.Count switch
        {
            0 => "Пока нет сохранённых входов",
            1 => "1 сохранённый вход · шифрование 3rad",
            _ => _all.Count + " сохранённых входов · шифрование 3rad"
        };
        CredentialsList.ItemsSource = _all.Where(item =>
            query.Length == 0 ||
            item.Host.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    /// <summary>Set by the main window: receives the host of a clicked site link.</summary>
    internal Action<string>? OpenSite { get; set; }

    private void SiteLink_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string host } || string.IsNullOrWhiteSpace(host) || OpenSite is null)
            return;
        e.Handled = true;
        OpenSite(host);
        Close();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void CredentialsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = CredentialsList.SelectedItem as SavedCredential;
        if (_selected is null)
        {
            DeleteButton.IsEnabled = false;
            return;
        }

        HostBox.Text = _selected.Host;
        DisplayNameBox.Text = _selected.DisplayName;
        UsernameBox.Text = _selected.Username;
        PasswordBox.Password = _selected.Password;
        PasswordTextBox.Text = _selected.Password;
        DeleteButton.IsEnabled = true;
        StatusText.Text = "Обновлено: " + _selected.UpdatedUtc.ToLocalTime().ToString("g");
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        _selected = null;
        CredentialsList.SelectedItem = null;
        HostBox.Clear();
        DisplayNameBox.Clear();
        UsernameBox.Clear();
        PasswordBox.Clear();
        PasswordTextBox.Clear();
        StatusText.Text = "Новая запись — укажите сайт и учётные данные.";
        DeleteButton.IsEnabled = false;
        HostBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var host = HostBox.Text.Trim();
            var username = UsernameBox.Text.Trim();
            var password = ShowPasswordCheck.IsChecked == true ? PasswordTextBox.Text : PasswordBox.Password;
            var name = string.IsNullOrWhiteSpace(DisplayNameBox.Text) ? host : DisplayNameBox.Text.Trim();
            _vault.Save(new SavedCredential(host, username, password, name, DateTime.UtcNow));
            RefreshList();
            var savedHost = _vault.FindForHost(host).FirstOrDefault(item =>
                item.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            if (savedHost is not null)
                CredentialsList.SelectedItem = CredentialsList.Items.Cast<SavedCredential>()
                    .FirstOrDefault(item => item.Host.Equals(savedHost.Host, StringComparison.OrdinalIgnoreCase) &&
                                            item.Username.Equals(savedHost.Username, StringComparison.OrdinalIgnoreCase));
            StatusText.Text = "Изменения сохранены.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось сохранить: " + ex.Message;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
            return;
        if (!DialogWindow.Show(this, "Удалить пароль?",
                $"Удалить сохранённые данные для {_selected.Host} ({_selected.Username})?",
                accept: "Удалить", cancel: "Оставить"))
            return;

        _vault.Delete(_selected.Host, _selected.Username);
        New_Click(sender, e);
        RefreshList();
        StatusText.Text = "Запись удалена.";
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%_-+";
        var password = new char[24];
        for (var index = 0; index < password.Length; index++)
            password[index] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        var generated = new string(password);
        PasswordBox.Password = generated;
        PasswordTextBox.Text = generated;
        StatusText.Text = "Создан случайный пароль из 24 символов.";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var password = ShowPasswordCheck.IsChecked == true ? PasswordTextBox.Text : PasswordBox.Password;
        if (password.Length == 0)
            return;
        Clipboard.SetText(password);
        StatusText.Text = "Пароль скопирован. Очистите буфер обмена после использования.";
    }

    private void ShowPasswordCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (PasswordBox is null || PasswordTextBox is null)
            return;
        if (ShowPasswordCheck.IsChecked == true)
        {
            PasswordTextBox.Text = PasswordBox.Password;
            PasswordTextBox.Visibility = Visibility.Visible;
            PasswordBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            PasswordBox.Password = PasswordTextBox.Text;
            PasswordBox.Visibility = Visibility.Visible;
            PasswordTextBox.Visibility = Visibility.Collapsed;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); }
            catch (InvalidOperationException) { }
        }
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
