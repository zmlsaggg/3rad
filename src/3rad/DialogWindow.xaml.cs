using System.Windows;

namespace ThreeRad;

public partial class DialogWindow : Window
{
    private DialogWindow()
    {
        InitializeComponent();
        AcceptButton.Click += (_, _) => DialogResult = true;
    }

    /// <summary>Shows a themed message. Returns true when the user accepts it.</summary>
    public static bool Show(Window owner, string title, string message, string accept, string? cancel = null)
    {
        var dialog = new DialogWindow { Owner = owner, Title = title };
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        dialog.AcceptButton.Content = accept;
        dialog.CancelButton.Content = cancel;
        dialog.CancelButton.Visibility = cancel is null ? Visibility.Collapsed : Visibility.Visible;
        return dialog.ShowDialog() == true;
    }
}
