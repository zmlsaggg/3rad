using Microsoft.Maui;
using Microsoft.Maui.Controls;

namespace ThreeRad.Mobile;

public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new NavigationPage(new MainPage())
        {
            BarBackgroundColor = Color.FromArgb("#151820"),
            BarTextColor = Colors.White
        });
}
