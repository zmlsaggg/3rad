using Microsoft.Maui;
using Microsoft.Maui.Hosting;

namespace ThreeRad.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp() =>
        MauiApp.CreateBuilder()
            .UseMauiApp<App>()
            .Build();
}
