using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ThreeRad.Sync;

internal static class SyncDeviceIdentity
{
    public static string GetOrCreate(string dataRoot)
    {
        Directory.CreateDirectory(dataRoot);
        var path = Path.Combine(dataRoot, "sync-device-id.txt");
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (Guid.TryParseExact(existing, "N", out _))
                return existing;
        }

        var id = Guid.NewGuid().ToString("N");
        var bytes = Encoding.ASCII.GetBytes(id);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
        CryptographicOperations.ZeroMemory(bytes);
        return id;
    }
}
