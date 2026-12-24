using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ThreeRad.Security;

/// <summary>Reads CRX3 packages, verifies the extension ID signature, and safely extracts the ZIP payload.</summary>
internal static class CrxPackage
{
    private const long MaximumPackageBytes = 128L * 1024 * 1024;
    private const long MaximumArchiveBytes = 120L * 1024 * 1024;
    private const long MaximumEntryBytes = 128L * 1024 * 1024;
    private const long MaximumExpandedBytes = 512L * 1024 * 1024;
    private const int MaximumEntries = 10_000;

    private const int RsaProofs = 2;
    private const int SignedHeader = 10000;
    private const int PublicKey = 1;
    private const int Signature = 2;

    public static byte[] Extract(string packagePath, string extensionId, string folder)
    {
        var packageInfo = new FileInfo(packagePath);
        if (!packageInfo.Exists || packageInfo.Length is < 12 or > MaximumPackageBytes)
            throw new InvalidDataException("Пакет расширения отсутствует или превышает 128 МБ.");

        using var package = File.OpenRead(packagePath);
        using var reader = new BinaryReader(package);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("Cr24"u8) || reader.ReadUInt32() != 3)
            throw new InvalidDataException("Загруженный файл не похож на расширение.");

        var headerLength = reader.ReadInt32();
        if (headerLength is < 0 or > 1024 * 1024 || package.Length - package.Position < headerLength)
            throw new InvalidDataException("Повреждён заголовок расширения.");

        var headerBytes = reader.ReadBytes(headerLength);
        if (headerBytes.Length != headerLength)
            throw new InvalidDataException("Заголовок расширения обрезан.");

        var header = ReadFields(headerBytes).ToLookup(field => field.Number, field => field.Value);
        var signedHeader = header[SignedHeader].Single();
        var proof = header[RsaProofs]
            .Select(value => ReadFields(value).ToDictionary(field => field.Number, field => field.Value))
            .FirstOrDefault(value => value.TryGetValue(PublicKey, out var key) && GetExtensionId(key) == extensionId)
            ?? throw new CryptographicException("Расширение подписано не своим автором.");

        var archivePath = packagePath + ".zip";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var signedLength = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(signedLength, signedHeader.Length);
        hash.AppendData("CRX3 SignedData\0"u8);
        hash.AppendData(signedLength);
        hash.AppendData(signedHeader);

        try
        {
            using (var archive = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long archiveBytes = 0;
                for (int read; (read = package.Read(buffer, 0, buffer.Length)) > 0;)
                {
                    archiveBytes += read;
                    if (archiveBytes > MaximumArchiveBytes)
                        throw new InvalidDataException("ZIP-часть расширения превышает допустимый размер.");
                    hash.AppendData(buffer, 0, read);
                    archive.Write(buffer, 0, read);
                }
            }

            using var key = RSA.Create();
            key.ImportSubjectPublicKeyInfo(proof[PublicKey], out _);
            if (!key.VerifyHash(hash.GetHashAndReset(), proof[Signature], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new CryptographicException("Подпись расширения не совпадает.");

            ExtractZipSafely(archivePath, folder);
        }
        finally
        {
            try { File.Delete(archivePath); } catch { }
        }

        return proof[PublicKey];
    }

    private static void ExtractZipSafely(string archivePath, string destination)
    {
        var root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > MaximumEntries)
            throw new InvalidDataException("В расширении слишком много файлов.");

        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            var parts = name.Split('/');
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('/') || Path.IsPathRooted(name) ||
                name.Contains(':') || parts.Any(part => part is ".." or "."))
                throw new InvalidDataException("В расширении обнаружен недопустимый путь.");

            // Unix file type 0xA000 indicates a symbolic link. Never unpack extension symlinks.
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType == 0xA000)
                throw new InvalidDataException("Символические ссылки в расширениях запрещены.");

            var target = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Файл расширения выходит за пределы каталога.");

            var isDirectory = name.EndsWith("/", StringComparison.Ordinal);
            if (isDirectory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.Length < 0 || entry.Length > MaximumEntryBytes ||
                expandedBytes + entry.Length > MaximumExpandedBytes ||
                (entry.Length > 0 && (entry.CompressedLength <= 0 ||
                    entry.Length / Math.Max(1, entry.CompressedLength) > 1000)))
                throw new InvalidDataException("Расширение превышает ограничения распаковки.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long entryWritten = 0;
            for (int read; (read = source.Read(buffer, 0, buffer.Length)) > 0;)
            {
                entryWritten += read;
                expandedBytes += read;
                if (entryWritten > MaximumEntryBytes || expandedBytes > MaximumExpandedBytes)
                    throw new InvalidDataException("Распакованное расширение превышает 512 МБ.");
                output.Write(buffer, 0, read);
            }

            if (entryWritten != entry.Length)
                throw new InvalidDataException("Размер файла расширения не совпадает с ZIP-записью.");
        }
    }


    public static byte[] ExtractTheme(string packagePath, string destination)
    {
        var info = new FileInfo(packagePath);
        if (!info.Exists || info.Length is < 12 or > MaximumPackageBytes)
            throw new InvalidDataException("Пакет темы отсутствует или превышает 128 МБ.");

        using var package = File.OpenRead(packagePath);
        using var reader = new BinaryReader(package);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("Cr24"u8) || reader.ReadUInt32() != 3)
            throw new InvalidDataException("Поддерживаются только подписанные CRX3-пакеты Chrome.");

        var headerLength = reader.ReadInt32();
        if (headerLength is < 0 or > 1024 * 1024 || package.Length - package.Position < headerLength)
            throw new InvalidDataException("Повреждён заголовок CRX.");

        var headerBytes = reader.ReadBytes(headerLength);
        if (headerBytes.Length != headerLength)
            throw new InvalidDataException("Заголовок CRX обрезан.");

        var header = ReadFields(headerBytes).ToLookup(field => field.Number, field => field.Value);
        var proof = header[RsaProofs]
            .Select(value => ReadFields(value).ToDictionary(field => field.Number, field => field.Value))
            .FirstOrDefault(value => value.TryGetValue(PublicKey, out var key) && key.Length > 0)
            ?? throw new CryptographicException("В CRX отсутствует подпись издателя.");

        // Derive the CRX id from its signing key, then run the same signature/path/size checks
        // as a normal browser extension. The imported theme manifest is read only; no code runs.
        var id = GetExtensionId(proof[PublicKey]);
        return Extract(packagePath, id, destination);
    }

    private static string GetExtensionId(byte[] publicKey) => string.Concat(
        Convert.ToHexString(SHA256.HashData(publicKey), 0, 16).Select(digit => (char)('a' + Uri.FromHex(digit))));

    private static List<(int Number, byte[] Value)> ReadFields(byte[] message)
    {
        var fields = new List<(int, byte[])>();
        using var reader = new BinaryReader(new MemoryStream(message));
        while (reader.BaseStream.Position < message.Length)
        {
            var tag = reader.Read7BitEncodedInt();
            if ((tag & 7) != 2)
                throw new InvalidDataException("Повреждён заголовок расширения.");

            var length = reader.Read7BitEncodedInt();
            if (length < 0 || length > 1024 * 1024)
                throw new InvalidDataException("Поле заголовка расширения превышает допустимый размер.");
            var value = reader.ReadBytes(length);
            if (value.Length != length)
                throw new InvalidDataException("Поле заголовка расширения обрезано.");
            fields.Add((tag >> 3, value));
        }

        return fields;
    }
}
