using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Creator.Comparison;

public enum FileDifference
{
    /// <summary>The game has no such file.</summary>
    New,

    /// <summary>The author's version of a game file.</summary>
    Changed,

    /// <summary>
    /// The same content as the game's file, which is what the store ships where its list says it, or as another version's at this
    /// path, which is no work of the author's either, or as a file on this computer that the store does not ship
    /// (<see cref="ComparedFile.RepeatsUnlisted"/>).
    /// </summary>
    Identical,

    /// <summary>
    /// A game file that the author's folder lacks although it holds most of that folder's files, so the author has
    /// probably removed it.
    /// </summary>
    Missing,
}

/// <summary>How a file of the game on this computer stands against what its store ships at the path.</summary>
public enum GameContent
{
    /// <summary>The store's list is unknown, or it names no content for the file.</summary>
    Unknown,

    /// <summary>The very file the store ships.</summary>
    Original,

    /// <summary>Another content than the store ships, e.g. as a mod or the author's own files were put into the game.</summary>
    Altered,
}

public sealed record ComparedFile
{
    /// <summary>In the project's layout, spelled like the game wherever the game has the file or its folders.</summary>
    public required string Path { get; init; }

    public required FileDifference Difference { get; init; }

    /// <summary>The author's file relative to the author's folder, as the author spells it; null when missing.</summary>
    public string? AuthorPath { get; init; }

    /// <summary>The author's file as listed; null when missing.</summary>
    public FileStamp? Author { get; init; }

    /// <summary>The game's file at <see cref="Path"/>; null when the game has none.</summary>
    public GameFile? Game { get; init; }

    /// <summary>What <see cref="Game"/> holds, told only for a file that <see cref="FileDifference.Changed"/> marks.</summary>
    public GameContent GameContent { get; init; }

    /// <summary>The game on this computer has a file at <see cref="Path"/> that its store does not ship, so players may lack it.</summary>
    public bool IsUnlisted { get; init; }

    /// <summary>
    /// The author's file is the very one on this computer that the store does not ship, such as a mod the author has in the game
    /// already, so only the author can tell whether the package needs it.
    /// </summary>
    public bool RepeatsUnlisted => IsUnlisted && Difference == FileDifference.Identical && CopyOf != Path;

    /// <summary>
    /// Another version of the game on this computer has the author's very file at <see cref="Path"/>, while its store's list is
    /// unknown and this version's is not: it may be that version's own file or the author's, put there by hand, so only the author can tell.
    /// </summary>
    public bool RepeatsOtherVersion { get; init; }

    /// <summary>
    /// A game file, of this version or another, with the same content as the author's file, which a package must not carry;
    /// searched only for new files and for files whose size differs from the game's, from 1 KiB up.
    /// </summary>
    public string? CopyOf { get; init; }

    /// <summary>
    /// For a new file: the game file it most likely was before the author renamed it, e.g. an original library moved
    /// aside for a proxy; each game file is proposed for one new file at most.
    /// </summary>
    public string? RenameFrom { get; init; }

    /// <summary>
    /// For a new file at the top of the author's folder: the one game folder that holds a file of this name, where the
    /// author most likely meant to put it, since the game will not read it where it is.
    /// </summary>
    public string? ExpectedFolder { get; init; }
}

/// <summary>What a comparison sets against each other.</summary>
/// <param name="Game">The game as listed, in the layout the comparison's paths take.</param>
/// <param name="AuthorDirectory">The author's folder, laid out like the game or like the project.</param>
/// <param name="SkippedFolders">Folders within it that hold other packages' files, which the comparison leaves out.</param>
public sealed record ComparisonRequest(GameIndex Game, string AuthorDirectory, IReadOnlyList<string> SkippedFolders)
{
    /// <summary>
    /// The other versions of the game that share the author's folder, in the project's layout. The folder was made on one of
    /// them, so what it holds of their files is no work of the author's on this version either.
    /// </summary>
    public IReadOnlyList<GameIndex> OtherVersions { get; init; } = [];
}

public enum ComparisonStage
{
    ListingFiles,
    Comparing,
    FindingCopies,
}

/// <summary>How far a comparison has got.</summary>
/// <param name="Stage">What the comparison is doing.</param>
/// <param name="CurrentFile">The game path of the author's file being worked on; null while listing and at the end.</param>
/// <param name="FilesDone">The author's files compared so far.</param>
/// <param name="FileCount">The author's files in all.</param>
/// <param name="BytesDone">Bytes hashed so far.</param>
/// <param name="BytesTotal">Bytes to hash in all; 0 when nothing needs hashing.</param>
public readonly record struct CompareProgress(ComparisonStage Stage, string? CurrentFile, int FilesDone, int FileCount,
    long BytesDone, long BytesTotal);

/// <summary>The author's files set against the game, and the game as it was listed for that.</summary>
public sealed class FolderComparison
{
    // The header of a 32-bit image, the shorter of the two.
    private const int ElfHeaderSize = 52;

    private static ReadOnlySpan<byte> ElfMagic => [0x7F, (byte)'E', (byte)'L', (byte)'F'];

    private readonly Dictionary<string, ComparedFile> _byAuthorPath;
    private readonly Dictionary<string, ComparedFile> _byPath;
    private readonly IFileSystem _fileSystem;

    // Plans are made again after every change, also while an earlier pass still runs, so each header is read once for all of them.
    private readonly ConcurrentDictionary<string, byte[]> _headers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, VersionDescription?> _descriptions = new(StringComparer.Ordinal);

    // Lazy, so a pass waits for the hash an earlier one is still making instead of reading a large file again beside it.
    private readonly ConcurrentDictionary<string, Lazy<GameContent>> _contents = new(StringComparer.Ordinal);

    /// <summary>Holds the result of a comparison.</summary>
    /// <param name="gameDirectory">The game folder, canonical.</param>
    /// <param name="authorDirectory">The author's folder, canonical.</param>
    /// <param name="files">The compared files, by path.</param>
    /// <param name="game">The game listing the comparison used.</param>
    /// <param name="fileSystem">Reads the headers of the files the hosting rules ask about.</param>
    internal FolderComparison(string gameDirectory, string authorDirectory, ValueList<ComparedFile> files, GameIndex game,
        IFileSystem fileSystem)
    {
        _fileSystem = fileSystem;
        GameDirectory = gameDirectory;
        AuthorDirectory = authorDirectory;
        Files = files;
        Game = game;
        _byAuthorPath = files.Where(file => file.AuthorPath is not null)
            .DistinctBy(file => file.AuthorPath, PackagePath.Comparer)
            .ToDictionary(file => file.AuthorPath!, PackagePath.Comparer);
        _byPath = files.Where(file => file.AuthorPath is not null)
            .DistinctBy(file => file.Path, PackagePath.Comparer)
            .ToDictionary(file => file.Path, PackagePath.Comparer);
    }

    /// <summary>Canonical.</summary>
    public string GameDirectory { get; }

    /// <summary>Canonical.</summary>
    public string AuthorDirectory { get; }

    /// <summary>The author's files and the game files the author probably removed, by path.</summary>
    public ValueList<ComparedFile> Files { get; }

    public GameIndex Game { get; }

    /// <summary>The full path of an author's file.</summary>
    /// <param name="authorPath">Relative to the author's folder.</param>
    public string AuthorFullPath(string authorPath) => PackagePath.ToFullPath(AuthorDirectory, authorPath);

    /// <summary>The compared file of an author's file; null when the comparison has none.</summary>
    /// <param name="path">Relative to the author's folder or else a project path, in any letter case.</param>
    public ComparedFile? FindAuthorFile(string path) => _byAuthorPath.GetValueOrDefault(path) ?? _byPath.GetValueOrDefault(path);

    /// <summary>How a game's file stands against the store's; one the comparison did not tell is hashed, once for every plan pass over it.</summary>
    /// <param name="file">A file of <see cref="Game"/>.</param>
    /// <returns>Unknown also for a file that cannot be read.</returns>
    internal GameContent ContentOf(GameFile file) =>
        _byPath.GetValueOrDefault(file.Path)?.GameContent is { } told and not GameContent.Unknown ? told
        : _contents.GetOrAdd(file.FullPath, _ => new Lazy<GameContent>(() => ReadContent(file))).Value;

    /// <summary>
    /// Whether an author's or a game's file is an ELF image, a native program on Linux, which only its header tells from a data
    /// file, since Steam leaves every game file executable. The hosting rules ask only about a path without an extension.
    /// </summary>
    /// <param name="fullPath">The file on disk.</param>
    /// <param name="stamp">The file as the comparison listed it.</param>
    /// <returns>False also for a file that cannot be read.</returns>
    internal bool IsElf(string fullPath, FileStamp stamp) =>
        // A pipe lists as empty, and opening one would wait for a writer.
        stamp.Size >= ElfHeaderSize && _headers.GetOrAdd(fullPath, ReadHeader).AsSpan().SequenceEqual(ElfMagic);

    /// <summary>Whether a game's file holds a program or a script, also under a name that does not tell.</summary>
    /// <param name="file">A file of <see cref="Game"/>.</param>
    /// <returns>False also for a file that cannot be read.</returns>
    internal bool StartsLikeProgram(GameFile file) =>
        file.Stamp.Size > 0 && ProgramNames.StartsLikeProgram(_headers.GetOrAdd(file.FullPath, ReadHeader));

    /// <summary>What a file's version resource says it is, read once for every plan pass over the comparison.</summary>
    /// <param name="fullPath">The file on disk.</param>
    /// <returns>Null for a file without a description and for one that cannot be read.</returns>
    internal VersionDescription? DescriptionOf(string fullPath) => _descriptions.GetOrAdd(fullPath, ReadDescription);

    private GameContent ReadContent(GameFile file)
    {
        var store = Game.CounterpartAt(file.Path);
        if (store.Shipped.Count == 0)
        {
            return GameContent.Unknown;
        }

        if (!store.MayHold(file.Stamp.Size))
        {
            return GameContent.Altered;
        }

        try
        {
            using var stream = _fileSystem.OpenRead(file.FullPath, FileShare.Read);
            var hash = Convert.ToHexString(CryptographicOperations.HashData(store.Shipped[0].Algorithm, stream));
            return store.Shipped.Any(content => FileHash.Matches(hash, content.Hash)) ? GameContent.Original : GameContent.Altered;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return GameContent.Unknown;
        }
    }

    private static VersionDescription? ReadDescription(string fullPath)
    {
        try
        {
            // Off Windows, .NET reads the version of managed assemblies only, so a native loader is told by its folder or name there.
            var info = FileVersionInfo.GetVersionInfo(fullPath);
            if (string.IsNullOrWhiteSpace(info.FileDescription))
            {
                return null;
            }

            var version = info.FileMajorPart + info.FileMinorPart + info.FileBuildPart > 0
                ? $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}"
                : null;
            return new VersionDescription(info.FileDescription.Trim(), version);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private byte[] ReadHeader(string fullPath)
    {
        try
        {
            using var stream = _fileSystem.OpenRead(fullPath, SharedFileRead.Sharing);
            var header = new byte[ProgramNames.StartLength];
            return header[..stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>What a file's version resource says it is.</summary>
/// <param name="Description">The file's description, such as a loader's name.</param>
/// <param name="Version">The file's version without its private part; null when it has none.</param>
public sealed record VersionDescription(string Description, string? Version);
