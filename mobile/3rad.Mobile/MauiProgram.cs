using Microsoft.Maui;
using Microsoft.Maui.Hosting;

namespace ThreeRad.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        MobilePrivacyPlatform.Register();
        return MauiApp.CreateBuilder()
            .UseMauiApp<App>()
            .Build();
    }
}
