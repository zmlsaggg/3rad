using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ThreeRad.Security;

/// <summary>Reads CRX3 packages: a header with signatures, followed by a ZIP archive.</summary>
internal static class CrxPackage
{
    // Field numbers from Chromium's crx3.proto.
    private const int RsaProofs = 2;
    private const int SignedHeader = 10000;
    private const int PublicKey = 1;
    private const int Signature = 2;

    /// <summary>
    /// Checks that the package is signed with the key its extension ID is derived from and unpacks it.
    /// </summary>
    /// <returns>That public key.</returns>
    public static byte[] Extract(string packagePath, string extensionId, string folder)
    {
        using var package = File.OpenRead(packagePath);
        using var reader = new BinaryReader(package);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("Cr24"u8) || reader.ReadUInt32() != 3)
            throw new InvalidDataException("Загруженный файл не похож на расширение.");

        var headerLength = reader.ReadInt32();
        if (headerLength is < 0 or > 1024 * 1024)
            throw new InvalidDataException("Повреждён заголовок расширения.");

        var header = ReadFields(reader.ReadBytes(headerLength)).ToLookup(field => field.Number, field => field.Value);
        var signedHeader = header[SignedHeader].Single();
        var proof = header[RsaProofs]
                        .Select(value => ReadFields(value).ToDictionary(field => field.Number, field => field.Value))
                        .FirstOrDefault(value => GetExtensionId(value[PublicKey]) == extensionId)
                    ?? throw new CryptographicException("Расширение подписано не своим автором.");

        // The archive is copied out because ZipFile expects it at the start of a file.
        var archivePath = packagePath + ".zip";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var signedLength = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(signedLength, signedHeader.Length);
        hash.AppendData("CRX3 SignedData\0"u8);
        hash.AppendData(signedLength);
        hash.AppendData(signedHeader);
        try
        {
            using (var archive = File.Create(archivePath))
            {
                var buffer = new byte[81920];
                for (int read; (read = package.Read(buffer)) > 0;)
                {
                    hash.AppendData(buffer, 0, read);
                    archive.Write(buffer, 0, read);
                }
            }

            using var key = RSA.Create();
            key.ImportSubjectPublicKeyInfo(proof[PublicKey], out _);
            if (!key.VerifyHash(hash.GetHashAndReset(), proof[Signature], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new CryptographicException("Подпись расширения не совпадает.");

            ZipFile.ExtractToDirectory(archivePath, folder);
        }
        finally
        {
            File.Delete(archivePath);
        }

        return proof[PublicKey];
    }

    // An ID is the start of the key's SHA-256 with the hex digits written as the letters a to p.
    private static string GetExtensionId(byte[] publicKey) => string.Concat(
        Convert.ToHexString(SHA256.HashData(publicKey), 0, 16).Select(digit => (char)('a' + Uri.FromHex(digit))));

    // All fields of the header are length-delimited protobuf fields.
    private static List<(int Number, byte[] Value)> ReadFields(byte[] message)
    {
        var fields = new List<(int, byte[])>();
        using var reader = new BinaryReader(new MemoryStream(message));
        while (reader.BaseStream.Position < message.Length)
        {
            var tag = reader.Read7BitEncodedInt();
            if ((tag & 7) != 2)
                throw new InvalidDataException("Повреждён заголовок расширения.");

            fields.Add((tag >> 3, reader.ReadBytes(reader.Read7BitEncodedInt())));
        }

        return fields;
    }
}
