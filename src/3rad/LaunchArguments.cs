namespace ThreeRad;

/// <summary>A web link passed on the command line, for example when 3rad is the default browser.</summary>
internal static class LaunchArguments
{
    private static string? _url;

    public static void Capture(string[] args)
    {
        foreach (var arg in args)
        {
            if (Uri.TryCreate(arg.Trim('"'), UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https"))
            {
                _url = uri.AbsoluteUri;
                return;
            }
        }
    }

    /// <summary>Returns the link once. The first window that finishes starting takes it.</summary>
    public static string? TakeUrl()
    {
        var url = _url;
        _url = null;
        return url;
    }
}
