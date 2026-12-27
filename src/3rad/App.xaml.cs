using System.Threading.Tasks;
using System.Windows.Threading;
using ThreeRad.Services;
using Velopack;
using System.Threading;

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
        // Velopack runs first: its install/update hooks must not be blocked by the single-instance check.
        VelopackApp.Build().Run();

        var url = LaunchArguments.FindUrl(args);
        // A relaunch (after a flag change) starts while the old window is still closing, so it waits for the lock.
        var relaunching = args.Contains(SingleInstance.RelaunchArgument, StringComparer.Ordinal);
        using var singleInstance = new Mutex(initiallyOwned: false, SingleInstance.MutexName);
        bool isFirstInstance;
        try
        {
            isFirstInstance = singleInstance.WaitOne(relaunching ? TimeSpan.FromSeconds(20) : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // The previous owner exited without releasing the lock; this process owns it now.
            isFirstInstance = true;
        }
        if (!isFirstInstance)
        {
            // Another 3rad window is running: give it this link (or just ask it to come forward).
            SingleInstance.SendToRunningInstance(url);
            return;
        }

        LaunchArguments.Capture(args);
        Loc.Initialize();
        SingleInstance.StartListening(LaunchArguments.Deliver);

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
