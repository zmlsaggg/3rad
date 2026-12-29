using System.IO;
using System.Net.Http;
namespace ThreeRad.Sync;

/// <summary>
/// Offline-first merge coordinator. Per-device encrypted snapshots are the durable source of truth;
/// sync.bin is the merged convenience snapshot. This avoids two devices silently overwriting each
/// other's only copy when they sync at nearly the same time.
/// </summary>
internal sealed class SyncCoordinator
{
    private readonly GoogleOAuthDesktop _oauth;
    private readonly GoogleDriveAppDataClient _drive;

        private static readonly HttpClient SharedHttp = new();

    public SyncCoordinator(string dataRoot)
    {
        _oauth = new GoogleOAuthDesktop(
            Path.Combine(dataRoot, "sync-refresh-token.dpapi"),
            Secrets.GoogleClientId,
            Secrets.GoogleClientSecret);
        // A shared client: each coordinator used to create a new HttpClient that was never disposed.
        _drive = new GoogleDriveAppDataClient(
            SharedHttp,
            cancellationToken => _oauth.GetAccessTokenAsync(cancellationToken));
    }

    public async Task<SyncPayload> SynchronizeAsync(
        SyncPayload local,
        string masterPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(local.DeviceId))
            throw new InvalidOperationException("Не задан идентификатор устройства.");

        var files = await _drive.ListSyncFilesAsync(cancellationToken);
        var snapshots = new List<SyncPayload> { local };

        foreach (var file in files)
        {
            // sync.bin is a merged cache. Device snapshots prevent lost updates if two devices
            // upload their merged cache concurrently.
            var encrypted = await _drive.DownloadAsync(file.Id, cancellationToken);
            var decoded = SyncCrypto.Decrypt(encrypted, masterPassword);
            snapshots.Add(decoded);
        }

        var merged = SyncMerge.Merge(snapshots, local.DeviceId);
        merged.UpdatedUtc = DateTime.UtcNow;
        var packet = SyncCrypto.Encrypt(merged, masterPassword);

        await _drive.UploadAsync($"sync-{local.DeviceId}.bin", packet, cancellationToken);
        await _drive.UploadAsync("sync.bin", packet, cancellationToken);
        return merged;
    }
}
