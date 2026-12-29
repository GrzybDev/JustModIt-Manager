using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Library.StoreFiles;

/// <summary>
/// Reads the hashes of a product's files that GOG keeps in the game's folder (<c>goggame-&lt;id&gt;.hashdb</c>): a zip of one
/// file, a header and then entries of one length, each a path and an MD5 in hex.
/// </summary>
internal static class GogHashDatabase
{
    /// <summary>What the file opens with, as any zip.</summary>
    public const uint Magic = 0x04034B50;

    private const uint HeaderLength = 12;
    private const uint Version = 1;
    private const int PathLength = 1024;

    /// <summary>Adds the product's files to <paramref name="files"/>.</summary>
    /// <param name="data">The whole file.</param>
    /// <param name="files">The list that takes the files.</param>
    /// <exception cref="InvalidDataException">The file is damaged or in another layout.</exception>
    public static void Read(byte[] data, StoreFileList files)
    {
        using var archive = new ZipArchive(new MemoryStream(data));
        if (archive.Entries is not [var only])
        {
            throw new InvalidDataException("A GOG hash database does not hold one file.");
        }

        using var content = only.Open();
        var reader = new ByteReader(StoreFileList.Unpack(content, only.Length));
        if (reader.ReadUInt32() != HeaderLength || reader.ReadUInt32() != Version)
        {
            throw new InvalidDataException("A GOG hash database is in a layout this app does not read.");
        }

        Span<byte> hash = stackalloc byte[MD5.HashSizeInBytes];
        for (var left = reader.ReadUInt32(); left > 0; left--)
        {
            var path = new ByteReader(reader.Take(PathLength)).TakeText();
            if (path.IsEmpty || Convert.FromHexString(reader.Take(MD5.HashSizeInBytes * 2), hash, out _, out _) != OperationStatus.Done)
            {
                throw new InvalidDataException("A GOG hash database holds a file without its path or hash.");
            }

            files.Add(PackagePath.NormalizeEntryName(Encoding.UTF8.GetString(path)),
                new StoreFileContent(null, Convert.ToHexStringLower(hash), HashAlgorithmName.MD5));
        }

        if (!reader.IsAtEnd)
        {
            throw new InvalidDataException("A GOG hash database holds more than its entries.");
        }
    }
}
