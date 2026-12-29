using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace JustModIt.Manager.Tests;

/// <summary>A file as the store lists it.</summary>
/// <param name="Path">The path as the store writes it.</param>
/// <param name="Content">What the store ships there.</param>
/// <param name="Flags">Steam's flags of the file.</param>
/// <param name="Link">What Epic's link at the path points to; empty for a file.</param>
internal sealed record StoreListEntry(string Path, string Content = "", int Flags = 0, string Link = "");

/// <summary>Writes the lists of a game's files as Steam, GOG and Epic write them.</summary>
internal static class StoreListWriter
{
    /// <summary>Writes the manifest of a Steam depot.</summary>
    /// <param name="files">The depot's files and folders.</param>
    /// <param name="hasEncryptedNames">What the manifest says of its names, which are written as they are.</param>
    public static byte[] Steam(IEnumerable<StoreListEntry> files, bool hasEncryptedNames = false)
    {
        var payload = files.SelectMany(file =>
        {
            var content = Encoding.UTF8.GetBytes(file.Content);
            byte[] chunk = [.. Bytes(1, new byte[20]), .. Fixed32(2, 7), .. Number(3, 0), .. Number(4, content.Length)];
            return Bytes(1,
            [
                .. Bytes(1, Encoding.UTF8.GetBytes(file.Path)), .. Number(2, content.Length), .. Number(3, file.Flags), .. Bytes(4, new byte[20]),
                .. Bytes(5, content.Length == 0 ? new byte[20] : Sha1(content)), .. Bytes(6, chunk),
            ]);
        });
        byte[] details = [.. Number(1, 1001), .. Number(2, 7_000_000_000_000_000_000), .. Number(4, hasEncryptedNames ? 1 : 0)];
        return
        [
            .. Section(0x71F617D0, [.. payload]), .. Section(0x1F4812BE, details), .. Section(0x1B81B817, Bytes(1, new byte[128])),
            .. BitConverter.GetBytes(0x32C415ABu),
        ];

        static byte[] Section(uint magic, byte[] content) => [.. BitConverter.GetBytes(magic), .. BitConverter.GetBytes(content.Length), .. content];

        static byte[] Number(int field, long value) => [.. VarInt((ulong)field << 3), .. VarInt((ulong)value)];

        static byte[] Fixed32(int field, int value) => [.. VarInt(((ulong)field << 3) | 5), .. BitConverter.GetBytes(value)];

        static byte[] Bytes(int field, byte[] value) => [.. VarInt(((ulong)field << 3) | 2), .. VarInt((ulong)value.Length), .. value];

        static IEnumerable<byte> VarInt(ulong value)
        {
            for (; value > 0x7F; value >>= 7)
            {
                yield return (byte)(value | 0x80);
            }

            yield return (byte)value;
        }
    }

    /// <summary>Writes the hash database of a GOG product.</summary>
    /// <param name="files">The product's files.</param>
    /// <param name="version">The version of the layout.</param>
    public static byte[] Gog(IReadOnlyCollection<StoreListEntry> files, int version = 1)
    {
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        using (var content = new BinaryWriter(zip.CreateEntry("goggame.hashdb").Open()))
        {
            content.Write(12);
            content.Write(version);
            content.Write(files.Count);
            foreach (var file in files)
            {
                var path = new byte[1024];
                Encoding.UTF8.GetBytes(file.Path, path);
                content.Write(path);
                content.Write(Encoding.ASCII.GetBytes(Md5(file.Content)));
            }
        }

        return archive.ToArray();
    }

    /// <summary>Writes the binary manifest of an Epic build, its names in ASCII where they fit and else in UTF-16.</summary>
    /// <param name="files">The build's files and links.</param>
    /// <param name="storage">How the header says the data is stored; 1 compresses it.</param>
    /// <param name="fileListVersion">The version of the list of files.</param>
    /// <param name="headerLength">The length the header gives for itself.</param>
    public static byte[] Epic(IReadOnlyCollection<StoreListEntry> files, byte storage = 1, byte fileListVersion = 2, int headerLength = 41)
    {
        byte[] list =
        [
            fileListVersion, .. BitConverter.GetBytes(files.Count), .. files.SelectMany(file => Text(file.Path)),
            .. files.SelectMany(file => Text(file.Link)), .. files.SelectMany(file => Sha1(Encoding.UTF8.GetBytes(file.Content))),
            .. new byte[files.Count],
        ];
        byte[] data = [.. Part([2, 21, 0, 0, 0]), .. Part([0, 0, 0, 0, 0]), .. Part(list), .. Part([0])];
        using var stored = new MemoryStream();
        using (var zlib = new ZLibStream(stored, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        var body = storage == 1 ? stored.ToArray() : data;
        return
        [
            .. BitConverter.GetBytes(0x44BEC00Cu), .. BitConverter.GetBytes(headerLength), .. BitConverter.GetBytes(data.Length),
            .. BitConverter.GetBytes(body.Length), .. Sha1(data), storage, .. BitConverter.GetBytes(21), .. body,
        ];

        static byte[] Part(byte[] content) => [.. BitConverter.GetBytes(content.Length + 4), .. content];

        static byte[] Text(string text) =>
            text.Length == 0 ? [0, 0, 0, 0]
            : Ascii.IsValid(text) ? [.. BitConverter.GetBytes(text.Length + 1), .. Encoding.ASCII.GetBytes(text + '\0')]
            : [.. BitConverter.GetBytes(-text.Length - 1), .. Encoding.Unicode.GetBytes(text + '\0')];
    }

    /// <summary>The SHA-1 of a file's content, as the app gives it.</summary>
    /// <param name="content">The file's text.</param>
    public static string Sha1(string content) => Convert.ToHexStringLower(Sha1(Encoding.UTF8.GetBytes(content)));

    /// <summary>The MD5 of a file's content, as the app gives it.</summary>
    /// <param name="content">The file's text.</param>
    public static string Md5(string content) =>
        Convert.ToHexStringLower(CryptographicOperations.HashData(HashAlgorithmName.MD5, Encoding.UTF8.GetBytes(content)));

    private static byte[] Sha1(byte[] content) => CryptographicOperations.HashData(HashAlgorithmName.SHA1, content);
}
