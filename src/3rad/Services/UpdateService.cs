using Velopack;
using Velopack.Sources;

namespace ThreeRad.Services;

internal sealed class UpdateService
{
    private const string RepositoryUrl = "https://github.com/zmlsaggg/3rad";

    private readonly UpdateManager _manager = new(
        new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));

    public bool IsInstalled => _manager.IsInstalled;

    public static Version CurrentVersion
    {
        get
        {
            var version = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 1, 0);
            return new Version(
                Math.Max(0, version.Major),
                Math.Max(0, version.Minor),
                Math.Max(0, version.Build));
        }
    }

    public Task<UpdateInfo?> CheckForUpdateAsync() =>
        _manager.CheckForUpdatesAsync();

    public Task DownloadUpdateAsync(UpdateInfo update, Action<int>? progress = null) =>
        _manager.DownloadUpdatesAsync(update, progress);

    public void ApplyUpdateAndRestart(UpdateInfo update) =>
        _manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
}
