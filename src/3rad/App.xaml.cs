using System.Threading.Tasks;
using System.Windows.Threading;
using ThreeRad.Services;
using Velopack;

namespace ThreeRad;

public partial class App : System.Windows.Application
{
    public App()
    {
        // Without these handlers any exception on the UI thread, in an async void handler or in a
        // timer silently terminates the process. They are logged so the cause can be found.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog.Write("Dispatcher.UnhandledException", e.Exception);
        // A single failed UI action should not close every open tab. The error is in crash.log.
        e.Handled = true;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run();
        LaunchArguments.Capture(args);
        Loc.Initialize();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
