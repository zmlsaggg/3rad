using Microsoft.Maui;
using Microsoft.Maui.Hosting;

namespace ThreeRad.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        try { MobilePrivacyPlatform.Register(); }
        catch { /* Optional privacy hooks must never prevent the mobile app from launching. */ }
        return MauiApp.CreateBuilder()
            .UseMauiApp<App>()
            .Build();
    }
}
