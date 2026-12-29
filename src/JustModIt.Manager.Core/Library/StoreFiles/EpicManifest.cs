using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using JustModIt.Manager.Core.IO;

namespace JustModIt.Manager.Core.Library.StoreFiles;

/// <summary>
/// Reads the binary manifest of a build that the Epic Games Launcher keeps in the game's folder and Legendary in its own: a
/// header, then the build's details, its chunks and its files, each part opening with its length, mostly compressed.
/// </summary>
internal static class EpicManifest
{
    /// <summary>What the manifest opens with; the JSON manifest of an older game does not.</summary>
    public const uint Magic = 0x44BEC00C;

    // A header of another length holds something this app does not know, such as a key.
    private const int HeaderLength = 41;
    private const byte Stored = 0;
    private const byte Compressed = 1;

    // Later versions only added MD5, MIME type and SHA-256 behind what is read here.
    private const byte NewestFileListVersion = 2;

    /// <summary>Adds the build's files to <paramref name="files"/>.</summary>
    /// <param name="data">The whole manifest.</param>
    /// <param name="files">The list that takes the files.</param>
    /// <exception cref="InvalidDataException">The manifest is damaged or in another layout.</exception>
    public static void Read(byte[] data, StoreFileList files)
    {
        var header = new ByteReader(data);
        if (header.ReadUInt32() != Magic || header.ReadUInt32() != HeaderLength)
        {
            throw new InvalidDataException("An Epic manifest is in a layout this app does not read.");
        }

        var length = header.ReadUInt32();
        var storedLength = header.ReadUInt32();
        var expected = header.Take(SHA1.HashSizeInBytes);
        var storage = header.Take(1)[0];
        // The version of the tool that made the build, which changes no layout by itself.
        header.ReadUInt32();
        var body = header.Take(storedLength);
        var content = storage switch
        {
            Stored => body,
            Compressed => Inflate(data, body.Length, length),
            _ => throw new InvalidDataException("An Epic manifest is encrypted or stored in a way this app does not read."),
        };
        if (!expected.SequenceEqual(CryptographicOperations.HashData(HashAlgorithmName.SHA1, content)))
        {
            throw new InvalidDataException("An Epic manifest does not match its hash.");
        }

        var reader = new ByteReader(content);
        TakePart(ref reader);
        TakePart(ref reader);
        var list = TakePart(ref reader);
        if (list.Take(1)[0] > NewestFileListVersion)
        {
            throw new InvalidDataException("An Epic manifest lists its files in a layout this app does not read.");
        }

        AddFiles(list.ReadUInt32(), list, files);
    }

    private static ReadOnlySpan<byte> Inflate(byte[] data, int storedLength, uint length)
    {
        using var stream = new ZLibStream(new MemoryStream(data, HeaderLength, storedLength), CompressionMode.Decompress);
        return StoreFileList.Unpack(stream, length);
    }

    // Every file's name comes first, then every link's target, then every hash, so each is read on its own.
    private static void AddFiles(uint count, ByteReader names, StoreFileList files)
    {
        var links = names;
        for (var i = 0; i < count; i++)
        {
            TakeText(ref links, out _);
        }

        var hashes = links;
        for (var i = 0; i < count; i++)
        {
            TakeText(ref hashes, out _);
        }

        for (var i = 0; i < count; i++)
        {
            var name = TakeText(ref names, out var encoding);
            var isLink = !TakeText(ref links, out _).IsEmpty;
            var hash = hashes.Take(SHA1.HashSizeInBytes);
            if (name.IsEmpty)
            {
                throw new InvalidDataException("An Epic manifest lists a file without a name.");
            }

            if (!isLink)
            {
                files.Add(encoding.GetString(name), new StoreFileContent(null, Convert.ToHexStringLower(hash), HashAlgorithmName.SHA1));
            }
        }
    }

    // The length counts itself.
    private static ByteReader TakePart(ref ByteReader reader)
    {
        var length = reader.ReadUInt32();
        return length >= sizeof(uint)
            ? new ByteReader(reader.Take(length - sizeof(uint)))
            : throw new InvalidDataException("An Epic manifest holds a part without its length.");
    }

    // The length counts the terminator and is negative for UTF-16.
    private static ReadOnlySpan<byte> TakeText(ref ByteReader reader, out Encoding encoding)
    {
        var length = (long)(int)reader.ReadUInt32();
        encoding = length < 0 ? Encoding.Unicode : Encoding.UTF8;
        var text = reader.Take((ulong)(length < 0 ? length * -2 : length));
        return length == 0 ? text : text[..^(length < 0 ? 2 : 1)];
    }
}
