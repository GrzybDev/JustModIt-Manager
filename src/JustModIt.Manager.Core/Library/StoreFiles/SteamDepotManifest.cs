using System.Security.Cryptography;
using System.Text;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Library.StoreFiles;

/// <summary>
/// Reads the manifest of a depot that Steam keeps in its <c>depotcache</c>: a section each for the files, the depot's details
/// and the signature, each a magic number, a length and a protobuf message.
/// </summary>
internal static class SteamDepotManifest
{
    private const uint FilesMagic = 0x71F617D0;
    private const uint DetailsMagic = 0x1F4812BE;
    private const uint SignatureMagic = 0x1B81B817;
    private const uint EndMagic = 0x32C415AB;

    // User configuration, versioned user configuration and an executable made for each user.
    private const ulong PerUserFlags = 1 | 2 | 128;

    // A folder and a symbolic link.
    private const ulong NoFileFlags = 64 | 512;

    // The SHA-1 of no bytes, since Steam lists an empty file with a hash of zeros.
    private const string EmptyHash = "da39a3ee5e6b4b0d3255bfef95601890afd80709";

    /// <summary>Adds the depot's files to <paramref name="files"/>.</summary>
    /// <param name="data">The whole manifest.</param>
    /// <param name="files">The list that takes the files.</param>
    /// <exception cref="InvalidDataException">The manifest is damaged, in another layout or holds encrypted names.</exception>
    public static void Read(ReadOnlySpan<byte> data, StoreFileList files)
    {
        var reader = new ByteReader(data);
        var listed = ReadSection(ref reader, FilesMagic);
        var details = ReadSection(ref reader, DetailsMagic);
        ReadSection(ref reader, SignatureMagic);
        if (reader.ReadUInt32() != EndMagic)
        {
            throw new InvalidDataException("A Steam manifest does not end after its signature.");
        }

        while (!details.IsAtEnd)
        {
            if (ReadField(ref details, out var areNamesEncrypted, out _) == 4 && areNamesEncrypted != 0)
            {
                throw new InvalidDataException("A Steam manifest holds encrypted names.");
            }
        }

        while (!listed.IsAtEnd)
        {
            if (ReadField(ref listed, out _, out var file) == 1)
            {
                AddFile(new ByteReader(file), files);
            }
        }
    }

    private static void AddFile(ByteReader file, StoreFileList files)
    {
        ReadOnlySpan<byte> name = default, hash = default;
        ulong size = 0, flags = 0;
        while (!file.IsAtEnd)
        {
            switch (ReadField(ref file, out var number, out var bytes))
            {
                case 1:
                    name = bytes;
                    break;
                case 2:
                    size = number;
                    break;
                case 3:
                    flags = number;
                    break;
                case 5:
                    hash = bytes;
                    break;
            }
        }

        if ((flags & NoFileFlags) != 0)
        {
            return;
        }

        if (name.IsEmpty || size > long.MaxValue || hash.Length != SHA1.HashSizeInBytes)
        {
            throw new InvalidDataException("A Steam manifest holds a file without its name, size or hash.");
        }

        files.Add(PackagePath.NormalizeEntryName(Encoding.UTF8.GetString(name)), (flags & PerUserFlags) != 0 ? null
            : new StoreFileContent((long)size, size == 0 ? EmptyHash : Convert.ToHexStringLower(hash), HashAlgorithmName.SHA1));
    }

    private static ByteReader ReadSection(ref ByteReader reader, uint magic) =>
        reader.ReadUInt32() == magic
            ? new ByteReader(reader.Take(reader.ReadUInt32()))
            : throw new InvalidDataException("A Steam manifest is in a layout this app does not read.");

    // Gives the field's id, and its number or its bytes, whichever it holds; a file's chunks are passed over as bytes.
    private static ulong ReadField(scoped ref ByteReader message, out ulong number, out ReadOnlySpan<byte> bytes)
    {
        var tag = message.ReadVarInt();
        number = 0;
        bytes = default;
        switch (tag & 7)
        {
            case 0:
                number = message.ReadVarInt();
                break;
            case 1:
                message.Take(8);
                break;
            case 2:
                bytes = message.Take(message.ReadVarInt());
                break;
            case 5:
                message.Take(4);
                break;
            default:
                throw new InvalidDataException("A Steam manifest holds a field of an unknown type.");
        }

        return tag >> 3;
    }
}
