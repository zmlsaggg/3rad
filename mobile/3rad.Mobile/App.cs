using Microsoft.Maui.Controls;

namespace ThreeRad.Mobile;

public sealed class App : Application
{
    public App()
    {
        MainPage = new NavigationPage(new MainPage());
    }
}
