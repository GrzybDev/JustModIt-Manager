using System.Diagnostics.CodeAnalysis;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Library.StoreFiles;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Creator.Comparison;

/// <summary>
/// A file's size and time as the creator saw them; a build refuses a file that changed since, as the plan was made
/// from it.
/// </summary>
/// <param name="Size">In bytes.</param>
/// <param name="LastWriteTime">In UTC.</param>
public readonly record struct FileStamp(long Size, DateTimeOffset LastWriteTime)
{
    /// <summary>The stamp of a listed file.</summary>
    /// <param name="entry">The file as the file system listed it.</param>
    internal static FileStamp Of(FileEntry entry) => new(entry.Length, entry.LastWriteTimeUtc);

    /// <summary>Whether a file as listed now is still the one this stamp describes.</summary>
    /// <param name="entry">The file as the file system lists it now; null when nothing is there.</param>
    internal bool Matches(FileEntry? entry) => entry is { IsDirectory: false } file && Of(file) == this;
}

/// <summary>A file of the game folder as the index listed it.</summary>
/// <param name="Path">Relative to the game in the index's layout, in the game's own spelling.</param>
/// <param name="FullPath">The file on disk.</param>
/// <param name="Stamp">The file as listed.</param>
public sealed record GameFile(string Path, string FullPath, FileStamp Stamp);

/// <summary>What a file is set against at a path of the game: what the store ships there, as far as its list says, else the file on this computer.</summary>
/// <param name="File">The file on this computer; null when there is none.</param>
/// <param name="Shipped">Each content the store ships there; empty while that is unknown.</param>
internal readonly record struct Counterpart(GameFile? File, ValueList<StoreFileContent> Shipped)
{
    /// <summary>Whether a file of a size may hold the content, which only its hash then tells.</summary>
    /// <param name="size">In bytes.</param>
    public bool MayHold(long size) => Shipped.Count > 0
        ? Shipped.Any(content => content.Size is not { } shipped || shipped == size)
        : File?.Stamp.Size == size;
}

/// <summary>
/// The game folder listed once for its comparisons, so every lookup agrees on what the game holds, ignoring letter case like
/// Windows and returning the game's spelling, which a package needs on case-sensitive file systems. With the store's list of
/// the game's files, only those it names are game files, since the others are not in a clean game.
/// </summary>
public sealed class GameIndex
{
    private static readonly EnumerationOptions TopLevel = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    // Hidden and system files of a game are still game files.
    private static readonly EnumerationOptions Everything =
        new() { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = true };

    private readonly Dictionary<string, GameFile> _files = new(PackagePath.Comparer);
    private readonly Dictionary<string, GameFile> _unlisted = new(PackagePath.Comparer);
    private readonly Dictionary<string, string> _directories = new(PackagePath.Comparer);

    // Only a case-sensitive file system lists two spellings of one path, which Windows and Wine take for one.
    private readonly Dictionary<string, (string First, string Second)> _twins = new(PackagePath.Comparer);
    private Dictionary<long, List<Counterpart>>? _bySize;
    private Dictionary<string, List<GameFile>>? _byDirectory;
    private ILookup<string, string>? _byName;

    private GameIndex(string root, string hiddenFolderName, StoreFileList? storeFiles)
    {
        Root = root;
        HiddenFolderName = hiddenFolderName;
        StoreFiles = storeFiles;
    }

    public string Root { get; }

    public string HiddenFolderName { get; }

    /// <summary>What the store ships, by the paths on this game; null while it is unknown, and every file then counts as the game's.</summary>
    public StoreFileList? StoreFiles { get; }

    /// <summary>Where the project's folders lie on this game, which its paths are keyed by; empty as listed.</summary>
    public FolderLayout Layout { get; private init; }

    public int FileCount => _files.Count;

    /// <summary>The game's files, each game-relative.</summary>
    internal IEnumerable<string> Files => _files.Values.Select(file => file.Path);

    /// <summary>The game's folders, each game-relative.</summary>
    internal IEnumerable<string> Directories => _directories.Keys;

    /// <summary>
    /// Lists <paramref name="root"/> without the app's own folder, which holds backups, and without the stores' folders
    /// (<see cref="StoreFolders"/>), which hold their downloads and records; neither holds game files.
    /// </summary>
    /// <param name="fileSystem">Lists the folder.</param>
    /// <param name="root">The game folder, canonical.</param>
    /// <param name="hiddenFolderName">The app's own folder at the game's root.</param>
    /// <param name="storeFiles">What the store ships; null when it is unknown.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    public static GameIndex Build(IFileSystem fileSystem, string root, string hiddenFolderName, StoreFileList? storeFiles,
        CancellationToken cancellationToken)
    {
        var index = new GameIndex(root, hiddenFolderName, storeFiles);
        foreach (var entry in fileSystem.Enumerate(root, "*", TopLevel))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory && AppFolders.IsReservedTopFolder(entry.Name, hiddenFolderName))
            {
                continue;
            }

            if (!index.Add(entry) || !entry.IsDirectory)
            {
                continue;
            }

            foreach (var inner in fileSystem.Enumerate(entry.FullPath, "*", Everything))
            {
                cancellationToken.ThrowIfCancellationRequested();
                index.Add(inner);
            }
        }

        return index;
    }

    /// <summary>
    /// The same listing keyed by project paths, so everything that reads the game through the index works in the project's
    /// layout, while <see cref="GameFile.FullPath"/> stays where the file lies.
    /// </summary>
    /// <param name="layout">Where the project's folders lie on this game.</param>
    internal GameIndex InLayout(FolderLayout layout)
    {
        var index = new GameIndex(Root, HiddenFolderName, StoreFiles) { Layout = layout };
        foreach (var (files, laidOut) in new[] { (_files, index._files), (_unlisted, index._unlisted) })
        {
            foreach (var file in files.Values)
            {
                var path = layout.ToPackage(file.Path);
                laidOut.TryAdd(path, file with { Path = path });
            }
        }

        foreach (var directory in _directories.Keys)
        {
            var path = layout.ToPackage(directory);
            index._directories.TryAdd(path, path);
        }

        foreach (var (path, (first, second)) in _twins)
        {
            index._twins.TryAdd(layout.ToPackage(path), (layout.ToPackage(first), layout.ToPackage(second)));
        }

        return index;
    }

    /// <summary>Looks up a game file in any letter case.</summary>
    /// <param name="path">Game-relative.</param>
    /// <param name="file">The file, in the game's spelling; null when the game has none.</param>
    public bool TryGetFile(string path, [NotNullWhen(true)] out GameFile? file) =>
        _files.TryGetValue(path, out file);

    /// <summary>Looks up a file the store does not ship, which the game, a mod or the player put there, in any letter case.</summary>
    /// <param name="path">Game-relative.</param>
    /// <param name="file">The file, in the spelling on the disk; null for none and while the store's list is unknown.</param>
    public bool TryGetUnlisted(string path, [NotNullWhen(true)] out GameFile? file) =>
        _unlisted.TryGetValue(path, out file);

    /// <summary>The game's own file at a path in any letter case, without one the store does not ship.</summary>
    /// <param name="path">Game-relative.</param>
    internal Counterpart CounterpartAt(string path) =>
        new(_files.GetValueOrDefault(path), StoreFiles?.Files.GetValueOrDefault(Layout.ToGame(path)) ?? default);

    /// <summary>Whether the game has a folder at the path.</summary>
    /// <param name="path">Game-relative; empty for the game's root.</param>
    public bool IsDirectory(string path) => path.Length == 0 || _directories.ContainsKey(path);

    /// <summary>
    /// The game's spelling of <paramref name="path"/>: of the file when its folder has it, otherwise of the longest folder
    /// the game has, followed by the rest as given.
    /// </summary>
    /// <param name="path">Game-relative, in any letter case.</param>
    public string Spell(string path)
    {
        if (TryGetFile(path, out var file) || TryGetUnlisted(path, out file))
        {
            return file.Path;
        }

        if (_directories.TryGetValue(path, out var directory))
        {
            return directory;
        }

        for (var separator = path.LastIndexOf(PackagePath.Separator); separator > 0;
             separator = path.LastIndexOf(PackagePath.Separator, separator - 1))
        {
            if (_directories.TryGetValue(path[..separator], out var parent))
            {
                return parent + path[separator..];
            }
        }

        return path;
    }

    /// <summary>
    /// Two entries of the game at the path, or at the nearest folder above it that has two, whose names differ only in letter
    /// case, so it is not clear which one the game reads.
    /// </summary>
    /// <param name="path">Game-relative, in any letter case.</param>
    /// <returns>The spelling listed first and the other; null when the game spells the path and its folders one way.</returns>
    internal (string First, string Second)? CaseTwinOf(string path)
    {
        for (var current = path; current.Length > 0; current = DirectoryOf(current))
        {
            if (_twins.TryGetValue(current, out var twins))
            {
                return twins;
            }
        }

        return null;
    }

    /// <summary>
    /// The game files on this computer that have a size as the store ships them, or as they are here where its list names no content;
    /// those it names without a size are in <see cref="WithoutSize"/>.
    /// </summary>
    /// <param name="size">In bytes.</param>
    internal IReadOnlyList<Counterpart> WithSize(long size)
    {
        _bySize ??= _files.Values.Select(file => CounterpartAt(file.Path))
            .SelectMany(file => (file.Shipped.Count == 0 ? [file.File!.Stamp.Size] : file.Shipped.Select(content => content.Size).OfType<long>().Distinct())
                .Select(shipped => (Size: shipped, File: file)))
            .GroupBy(sized => sized.Size, sized => sized.File)
            .ToDictionary(group => group.Key, group => group.ToList());
        return _bySize.TryGetValue(size, out var files) ? files : [];
    }

    /// <summary>
    /// The game files on this computer whose contents the store's list names by their hashes alone, since the size here says nothing of
    /// a file that was changed.
    /// </summary>
    internal IEnumerable<Counterpart> WithoutSize() =>
        _files.Values.Select(file => CounterpartAt(file.Path)).Where(file => file.Shipped.Any(content => content.Size is null));

    /// <summary>The game files directly in a folder.</summary>
    /// <param name="directory">Game-relative; empty for the game's root.</param>
    internal IReadOnlyList<GameFile> FilesIn(string directory)
    {
        _byDirectory ??= _files.Values
            .GroupBy(file => DirectoryOf(file.Path), PackagePath.Comparer)
            .ToDictionary(group => group.Key, group => group.ToList(), PackagePath.Comparer);
        return _byDirectory.TryGetValue(directory, out var files) ? files : [];
    }

    /// <summary>The game files anywhere below a folder, each relative to it.</summary>
    /// <param name="folder">Game-relative.</param>
    internal IEnumerable<string> FilesBelow(string folder)
    {
        var prefix = folder + PackagePath.Separator;
        return _files.Keys.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(path => path[prefix.Length..]);
    }

    /// <summary>Game-relative folders holding a file of this name, in any letter case.</summary>
    /// <param name="name">A file name without its folders.</param>
    internal IEnumerable<string> FoldersWith(string name)
    {
        _byName ??= _files.Values.ToLookup(file => NameOf(file.Path), file => DirectoryOf(file.Path), PackagePath.Comparer);
        return _byName[name];
    }

    /// <summary>The folder of a game path; empty at the game's root.</summary>
    /// <param name="path">Game-relative.</param>
    internal static string DirectoryOf(string path)
    {
        var separator = path.LastIndexOf(PackagePath.Separator);
        return separator < 0 ? string.Empty : path[..separator];
    }

    /// <summary>The file name of a game path.</summary>
    /// <param name="path">Game-relative.</param>
    internal static string NameOf(string path) => path[(path.LastIndexOf(PackagePath.Separator) + 1)..];

    // A link describes itself rather than its target, and the installer refuses links that lead out of the game, so a
    // link is no game file to compare with.
    private bool Add(FileEntry entry)
    {
        if (entry.IsLink)
        {
            return false;
        }

        var path = PackagePath.FromFullPath(Root, entry.FullPath);
        if ((TryGetFile(path, out var file) || TryGetUnlisted(path, out file) ? file.Path : _directories.GetValueOrDefault(path)) is { } listed)
        {
            _twins.TryAdd(path, (listed, path));
        }

        if (entry.IsDirectory)
        {
            _directories.TryAdd(path, path);
        }
        else
        {
            (StoreFiles?.Files.ContainsKey(path) == false ? _unlisted : _files).TryAdd(path, new GameFile(path, entry.FullPath, FileStamp.Of(entry)));
        }

        return true;
    }
}
