using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileSyncPasswordPage : ContentPage
{
    private readonly Entry _password = new() { IsPassword = true, Placeholder = "Мастер-пароль", MaxLength = 128 };
    private readonly Entry _confirm = new() { IsPassword = true, Placeholder = "Повторите мастер-пароль", MaxLength = 128 };
    private readonly TaskCompletionSource<string?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private MobileSyncPasswordPage()
    {
        Title = "Синхронизация 3rad";
        BackgroundColor = Color.FromArgb("#111216");
        var content = new VerticalStackLayout
        {
            Padding = 24,
            Spacing = 14,
            Children =
            {
                new Label { Text = "Мастер-пароль синхронизации", TextColor = Colors.White, FontSize = 21, FontAttributes = FontAttributes.Bold },
                new Label
                {
                    Text = "Один и тот же пароль используется на всех устройствах. Он шифрует данные до отправки в Google Drive и не передаётся Google. Не забудьте его: восстановить пароль невозможно.",
                    TextColor = Color.FromArgb("#a5a9b5"),
                    FontSize = 13
                },
                _password,
                _confirm,
                new Button
                {
                    Text = "Продолжить",
                    BackgroundColor = Color.FromArgb("#4540a8"),
                    TextColor = Colors.White,
                    CornerRadius = 12,
                    Command = new Command(async () => await CompleteAsync())
                },
                new Button
                {
                    Text = "Отмена",
                    BackgroundColor = Color.FromArgb("#252832"),
                    TextColor = Colors.White,
                    CornerRadius = 12,
                    Command = new Command(async () => await CancelAsync())
                }
            }
        };
        Content = new ScrollView { Content = content };
    }

    public static async Task<string?> ShowAsync(Page owner)
    {
        var page = new MobileSyncPasswordPage();
        await owner.Navigation.PushModalAsync(new NavigationPage(page));
        return await page._completion.Task;
    }

    private async Task CompleteAsync()
    {
        if ((_password.Text?.Length ?? 0) < 10)
        {
            await DisplayAlertAsync("Мастер-пароль", "Используйте не менее 10 символов.", "Понятно");
            return;
        }
        if (!string.Equals(_password.Text, _confirm.Text, StringComparison.Ordinal))
        {
            await DisplayAlertAsync("Мастер-пароль", "Пароли не совпадают.", "Понятно");
            return;
        }
        _completion.TrySetResult(_password.Text!);
        await Navigation.PopModalAsync();
    }

    private async Task CancelAsync()
    {
        _completion.TrySetResult(null);
        await Navigation.PopModalAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        _completion.TrySetResult(null);
        return base.OnBackButtonPressed();
    }
}
