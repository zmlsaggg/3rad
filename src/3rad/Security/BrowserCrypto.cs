using System.IO;
using System.Security.Cryptography;
using System.Text;
using Blake3;
using Konscious.Security.Cryptography;

namespace ThreeRad.Security;

/// <summary>
/// Cryptographic utilities used by 3rad. Hashes are for integrity/content identity;
/// Argon2id is for password verification; neither is an encryption mechanism.
/// </summary>
internal static class BrowserCrypto
{
    private const int HashBufferSize = 1024 * 1024;
    private const int ArgonSaltSize = 16;
    private const int ArgonHashSize = 32;
    private const int ArgonMemoryKiB = 64 * 1024;
    private const int ArgonIterations = 3;
    private const int ArgonParallelism = 2;

    public static async Task<string> HashFileBlake3Async(
        string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            HashBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var hash = await Hasher.HashAsync(stream, cancellationToken).ConfigureAwait(false);
        return hash.ToString();
    }

    public static async Task<string> HashFileSha256Async(
        string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            HashBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<string> HashPasswordArgon2idAsync(
        string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var salt = RandomNumberGenerator.GetBytes(ArgonSaltSize);

        try
        {
            var derived = await Task.Run(() =>
            {
                using var argon2 = new Argon2id(passwordBytes)
                {
                    Salt = salt,
                    MemorySize = ArgonMemoryKiB,
                    Iterations = ArgonIterations,
                    DegreeOfParallelism = ArgonParallelism
                };

                return argon2.GetBytes(ArgonHashSize);
            }, cancellationToken).ConfigureAwait(false);

            try
            {
                return "argon2id$v=19$m=" + ArgonMemoryKiB +
                       ",t=" + ArgonIterations +
                       ",p=" + ArgonParallelism +
                       "$" + Convert.ToBase64String(salt) +
                       "$" + Convert.ToBase64String(derived);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(derived);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(salt);
        }
    }

    public static async Task<bool> VerifyPasswordArgon2idAsync(
        string password, string encodedHash, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        ArgumentException.ThrowIfNullOrEmpty(encodedHash);

        var parts = encodedHash.Split('$');
        if (parts.Length != 5 || parts[0] != "argon2id" || parts[1] != "v=19")
            throw new FormatException("Unsupported Argon2id password hash format.");

        var parameters = parts[2].Split(',');
        if (parameters.Length != 3 ||
            !TryGetParameter(parameters[0], "m", out var memory) ||
            !TryGetParameter(parameters[1], "t", out var iterations) ||
            !TryGetParameter(parameters[2], "p", out var parallelism))
            throw new FormatException("Invalid Argon2id parameters.");

        if (memory is < 8192 or > 262144 ||
            iterations is < 1 or > 10 ||
            parallelism is < 1 or > 8)
            throw new FormatException("Argon2id parameters are outside accepted limits.");

        var salt = Convert.FromBase64String(parts[3]);
        var expected = Convert.FromBase64String(parts[4]);
        if (salt.Length is < 8 or > 64 || expected.Length is < 16 or > 64)
            throw new FormatException("Invalid Argon2id salt or digest length.");

        var passwordBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            var actual = await Task.Run(() =>
            {
                using var argon2 = new Argon2id(passwordBytes)
                {
                    Salt = salt,
                    MemorySize = memory,
                    Iterations = iterations,
                    DegreeOfParallelism = parallelism
                };
                return argon2.GetBytes(expected.Length);
            }, cancellationToken).ConfigureAwait(false);

            try
            {
                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(actual);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(expected);
        }
    }

    private static bool TryGetParameter(string value, string key, out int result)
    {
        result = 0;
        var prefix = key + "=";
        return value.StartsWith(prefix, StringComparison.Ordinal) &&
               int.TryParse(value.AsSpan(prefix.Length), out result);
    }
}
