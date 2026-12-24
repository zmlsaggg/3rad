using Microsoft.Maui.Controls;

namespace ThreeRad.Mobile;

public sealed class App : Application
{
    private readonly MobileHistoryStore _history = new();

    public App()
    {
        MainPage = new NavigationPage(new MainPage());
    }

    protected override async void OnSleep()
    {
        base.OnSleep();
        if (MobileBrowserSettings.Load().ClearHistoryOnExit)
            await _history.ClearAsync();
    }
}
