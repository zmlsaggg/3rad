using System.IO;
using System.IO.Pipes;
using System.Text;

namespace ThreeRad.Services;

/// <summary>
/// Only one 3rad window process runs per user. A second launch (for example a link opened from
/// another program) hands its link to the running window through a named pipe and exits, so the
/// running window opens it in a new tab instead of starting a second WebView2 session.
/// </summary>
internal static class SingleInstance
{
    public const string MutexName = "3rad-single-instance-v1";

    /// <summary>Passed by a relaunch so the new process waits for the old one to release the lock.</summary>
    public const string RelaunchArgument = "--relaunched";
    private const string PipeName = "3rad-open-links-v1";
    private const int MaximumMessageChars = 4096;

    /// <summary>Sends a link (or an empty string to just bring the window forward) to the running instance.</summary>
    public static void SendToRunningInstance(string? url)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(3000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            writer.Write(url ?? string.Empty);
            writer.Flush();
        }
        catch (Exception ex)
        {
            CrashLog.Write("send link to running instance", ex);
        }
    }

    /// <summary>Listens for links from later launches. Runs until the process exits.</summary>
    public static void StartListening(Action<string> onMessage)
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var buffer = new char[MaximumMessageChars];
                    var count = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
                    onMessage(new string(buffer, 0, count).Trim());
                }
                catch (Exception ex)
                {
                    CrashLog.Write("single instance listener", ex);
                    await Task.Delay(TimeSpan.FromSeconds(1));
                }
            }
        });
    }
}
