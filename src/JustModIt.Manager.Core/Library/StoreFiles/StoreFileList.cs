using System.Runtime.InteropServices;
using System.Security.Cryptography;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library.Epic;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Core.Library.StoreFiles;

/// <summary>What a store ships at a path of a game.</summary>
/// <param name="Size">The size in bytes; null when the store's list does not say.</param>
/// <param name="Hash">The hash in lower-case hex.</param>
/// <param name="Algorithm">The hash's algorithm, SHA-1 or MD5.</param>
public readonly record struct StoreFileContent(long? Size, string Hash, HashAlgorithmName Algorithm);

/// <summary>
/// The files of a game as its store lists them, which tells them from what the game, a mod or the player added to its folder.
/// </summary>
public sealed class StoreFileList
{
    private const int MaxLength = 256 << 20;

    // What GOG's installer and client put beside a game, which its lists leave out.
    private static readonly string[] GogsOwnFiles = ["goggame-*", "gog.ico", "goglog.ini", "support.ico", "unins000.*", "Launch *.lnk"];

    private readonly Dictionary<string, ValueList<StoreFileContent>> _files = new(PackagePath.Comparer);

    /// <summary>
    /// Every listed file by its game-relative, '/'-separated path in any letter case, with each content the store ships there,
    /// since two parts of a game may ship one path; with none where the store makes or keeps the file per user.
    /// </summary>
    public IReadOnlyDictionary<string, ValueList<StoreFileContent>> Files => _files;

    /// <summary>
    /// Reads the lists of a game's store as one: those a scan named, else those the store keeps in the game's folder.
    /// </summary>
    /// <param name="fileSystem">Reads the lists.</param>
    /// <param name="gameDirectory">The game's folder.</param>
    /// <param name="lists">The full paths a scan named (<see cref="Games.InstalledGame.FileLists"/>).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Null when there is no list or one of them is missing, damaged or in a layout the app does not read.</returns>
    public static async Task<StoreFileList?> ReadAsync(IFileSystem fileSystem, string gameDirectory, IReadOnlyList<string> lists,
        CancellationToken cancellationToken)
    {
        var files = new StoreFileList();
        if (lists.Count == 0)
        {
            lists = ListsIn(fileSystem, gameDirectory, files);
        }

        try
        {
            foreach (var list in lists)
            {
                files.Read(await fileSystem.ReadAllBytesAsync(list, MaxLength, cancellationToken).ConfigureAwait(false));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }

        return lists.Count > 0 ? files : null;
    }

    /// <summary>Adds a file of one list to what the lists before it say of its path.</summary>
    /// <param name="path">The game-relative, '/'-separated path.</param>
    /// <param name="content">What the store ships there; null for a file it makes or keeps per user.</param>
    internal void Add(string path, StoreFileContent? content)
    {
        ref var contents = ref CollectionsMarshal.GetValueRefOrAddDefault(_files, path, out var isListed);
        if (content is not { } shipped)
        {
            contents = [];
        }
        else if (!isListed || (contents.Count > 0 && !contents.Contains(shipped)))
        {
            contents = contents.Add(shipped);
        }
    }

    /// <summary>Reads the whole of a list's compressed part.</summary>
    /// <param name="stream">The decompressing stream.</param>
    /// <param name="length">The length the list names for it.</param>
    /// <exception cref="InvalidDataException">The part is damaged, shorter than named or longer than any list.</exception>
    internal static byte[] Unpack(Stream stream, long length)
    {
        if (length > MaxLength)
        {
            throw new InvalidDataException($"A file list names {length} bytes, more than the {MaxLength} allowed.");
        }

        var content = new byte[length];
        return stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false) == length
            ? content
            : throw new InvalidDataException("A file list's compressed part is cut short.");
    }

    // GOG keeps one list per product, DLC included, and the Epic Games Launcher one per app installed in the folder.
    private static List<string> ListsIn(IFileSystem fileSystem, string gameDirectory, StoreFileList files)
    {
        var lists = fileSystem.TryList(gameDirectory, "goggame-*.hashdb", FileListing.AnyCase);
        if (lists.Count == 0)
        {
            lists = fileSystem.TryList(Path.Join(gameDirectory, EpicGameFolder.StoreFolderName), "*.manifest", FileListing.AnyCase);
        }
        else
        {
            foreach (var own in GogsOwnFiles.SelectMany(name => fileSystem.TryList(gameDirectory, name, FileListing.AnyCase)))
            {
                files.Add(own.Name, null);
            }
        }

        return [.. lists.Select(list => list.FullPath)];
    }

    // Steam and Epic name their lists alike, so the content tells them apart.
    private void Read(byte[] data)
    {
        switch (new ByteReader(data).ReadUInt32())
        {
            case GogHashDatabase.Magic:
                GogHashDatabase.Read(data, this);
                break;
            case EpicManifest.Magic:
                EpicManifest.Read(data, this);
                break;
            default:
                SteamDepotManifest.Read(data, this);
                break;
        }
    }
}
