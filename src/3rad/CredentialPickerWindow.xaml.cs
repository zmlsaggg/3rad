using ThreeRad.Services;
using System.Windows;

namespace ThreeRad;

public partial class CredentialPickerWindow : Window
{
    internal SavedCredential? SelectedCredential => CredentialsList.SelectedItem as SavedCredential;

    internal CredentialPickerWindow(IReadOnlyList<SavedCredential> credentials)
    {
        InitializeComponent();
        CredentialsList.ItemsSource = credentials;
        if (credentials.Count > 0)
            CredentialsList.SelectedIndex = 0;
    }

    private void Select_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCredential is null)
            return;

        DialogResult = true;
    }
}
