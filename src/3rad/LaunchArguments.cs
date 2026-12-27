namespace ThreeRad;

/// <summary>A web link passed on the command line, for example when 3rad is the default browser.</summary>
internal static class LaunchArguments
{
    private static string? _url;

    /// <summary>Raised when a later launch sends a link to this running instance (empty = just activate).</summary>
    public static event Action<string>? Received;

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

    public static void Deliver(string url) => Received?.Invoke(url);

    /// <summary>Returns the link once. The first window that finishes starting takes it.</summary>
    public static string? TakeUrl()
    {
        var url = _url;
        _url = null;
        return url;
    }
}
