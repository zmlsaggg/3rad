namespace ThreeRad;

/// <summary>A web link passed on the command line, for example when 3rad is the default browser.</summary>
internal static class LaunchArguments
{
    private static readonly object Gate = new();
    private static readonly List<Action<string>> Receivers = [];
    private static string? _url;

    public static void Capture(string[] args)
    {
        var url = FindUrl(args);
        if (url is not null)
            _url = url;
    }

    public static string? FindUrl(string[] args)
    {
        foreach (var arg in args)
        {
            if (Uri.TryCreate(arg.Trim('"'), UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https"))
                return uri.AbsoluteUri;
        }
        return null;
    }

    /// <summary>
    /// A window that can take links from later launches. Each window subscribes when it opens and must unsubscribe
    /// when it closes; a link goes to the newest subscriber only, so it never lands in a window that is gone.
    /// </summary>
    public static void Subscribe(Action<string> receiver)
    {
        lock (Gate)
            Receivers.Add(receiver);
    }

    public static void Unsubscribe(Action<string> receiver)
    {
        lock (Gate)
            Receivers.Remove(receiver);
    }

    /// <summary>Hands a link to the newest window. With no window open, the link waits for the next one.</summary>
    public static void Deliver(string url)
    {
        Action<string>? receiver;
        lock (Gate)
        {
            receiver = Receivers.Count > 0 ? Receivers[^1] : null;
            if (receiver is null)
            {
                _url = url;
                return;
            }
        }
        receiver(url);
    }

    /// <summary>Returns the link once. The first window that finishes starting takes it.</summary>
    public static string? TakeUrl()
    {
        lock (Gate)
        {
            var url = _url;
            _url = null;
            return url;
        }
    }
}
