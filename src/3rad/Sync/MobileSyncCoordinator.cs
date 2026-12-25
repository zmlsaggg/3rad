using System.Net.Http;
namespace ThreeRad.Sync;

/// <summary>Android coordinator. Google Play Services supplies a short-lived access token on demand.</summary>
internal sealed class MobileSyncCoordinator(Func<CancellationToken, Task<string>> getAccessToken)
{
    private readonly GoogleDriveAppDataClient _drive = new(new HttpClient(), getAccessToken);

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
            var encrypted = await _drive.DownloadAsync(file.Id, cancellationToken);
            snapshots.Add(SyncCrypto.Decrypt(encrypted, masterPassword));
        }

        var merged = SyncMerge.Merge(snapshots, local.DeviceId);
        merged.UpdatedUtc = DateTime.UtcNow;
        var packet = SyncCrypto.Encrypt(merged, masterPassword);
        await _drive.UploadAsync($"sync-{local.DeviceId}.bin", packet, cancellationToken);
        await _drive.UploadAsync("sync.bin", packet, cancellationToken);
        return merged;
    }
}
