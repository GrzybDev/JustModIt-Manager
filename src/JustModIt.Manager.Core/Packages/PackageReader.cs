using System.IO.Compression;
using JustModIt.Manager.Core.Games;

namespace JustModIt.Manager.Core.Packages;

/// <summary>A package validated in full when it was opened, so its steps can be used as they are.</summary>
public interface IPackage : IAsyncDisposable
{
    /// <summary>The kind the package's content shows, whatever its extension.</summary>
    PackageKind Kind { get; }

    /// <summary>The package file's name, without its folder.</summary>
    string FileName { get; }

    /// <summary>Null for a plain .zip.</summary>
    PackageManifest? Manifest { get; }

    /// <summary>The changes the package makes, in order.</summary>
    IReadOnlyList<PackageStep> Steps { get; }

    /// <summary>Game files the package's software changes while the game runs; none for a plain .zip, which cannot declare any.</summary>
    IReadOnlyList<RuntimeFile> RuntimeFiles { get; }

    /// <summary>The folders its software fills while the game runs, as they lie on the game it was opened for.</summary>
    IReadOnlyList<string> RuntimeFolders => [];

    /// <summary>Streams exactly the declared size of an entry, or fails with <see cref="InvalidPackageException"/>.</summary>
    /// <param name="entry">The entry's normalised name, as a step names it.</param>
    /// <param name="cancellationToken">Cancels opening it.</param>
    Task<Stream> OpenEntryAsync(string entry, CancellationToken cancellationToken);
}

/// <summary>
/// Opens packages of either kind, telling them apart by content, never by extension, since a manifest package unpacked
/// as a plain archive would spill its manifest and payload folders into the game.
/// </summary>
/// <param name="limits">The limits to enforce; null for the defaults.</param>
public sealed class PackageReader(PackageLimits? limits = null)
{
    private const int BufferSize = 1 << 16;

    private readonly PackageLimits _limits = limits ?? PackageLimits.Default;

    /// <summary>What the app can install, which a test may widen.</summary>
    internal IReadOnlySet<string> Supported { get; init; } = PackageCapabilities.Supported;

    /// <summary>Opens a package file as it is written and validates it in full.</summary>
    /// <param name="path">The package's full path.</param>
    /// <param name="cancellationToken">Cancels the validation.</param>
    /// <exception cref="InvalidPackageException">The package is malformed, unsafe or made for a newer app.</exception>
    public Task<IPackage> OpenAsync(string path, CancellationToken cancellationToken) => OpenAsync(path, null, null, cancellationToken);

    /// <summary>Opens a package file for a game, with what the site says of a plain archive's layout, and validates it in full.</summary>
    /// <param name="path">The package's full path.</param>
    /// <param name="game">The game, whose target says where a manifest package's folders lie on it; null for the package as written.</param>
    /// <param name="folders">Where a plain archive's folders lie on the game; null for the archive as written.</param>
    /// <param name="cancellationToken">Cancels the validation.</param>
    /// <exception cref="InvalidPackageException">The package is malformed, unsafe or made for a newer app.</exception>
    public async Task<IPackage> OpenAsync(string path, GameKey? game, IReadOnlyList<FolderRename>? folders, CancellationToken cancellationToken)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        ZipArchive archive;
        try
        {
            archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException exception)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw new InvalidPackageException(PackageError.NotAnArchive, Path.GetFileName(path), exception);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        try
        {
            var kind = await DetectKindAsync(archive, cancellationToken).ConfigureAwait(false);
            var files = await ArchiveEntries.ValidateAsync(archive, _limits,
                kind == PackageKind.Manifest ? IsManifestPackageEntry : _ => true, cancellationToken).ConfigureAwait(false);
            var manifest = kind == PackageKind.Manifest ? await ReadManifestAsync(files, cancellationToken).ConfigureAwait(false) : null;
            var steps = manifest is null ? ZipSteps(files, folders) : ManifestSteps.From(manifest, files, game);
            var runtimeFiles = manifest is null ? [] : RuntimeDeclarations.From(manifest, game);
            var runtimeFolders = manifest is null ? [] : RuntimeDeclarations.FoldersFrom(manifest, game);
            return new ZipPackage(kind, Path.GetFileName(path), archive, files, manifest, steps, runtimeFiles, runtimeFolders);
        }
        catch
        {
            await archive.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static bool IsManifestPackageEntry(string path) => path == PackageLayout.ManifestEntry || PackageLayout.IsPayload(path);

    // A root manifest makes a package when everything else sits in the payload folders, or when it declares a format,
    // since a plain archive may ship a game's own manifest.json; payload folders without a manifest lost it.
    private async Task<PackageKind> DetectKindAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        ZipArchiveEntry? manifest = null;
        var onlyPayload = true;
        foreach (var entry in archive.Entries)
        {
            var name = PackagePath.NormalizeEntryName(entry.FullName);
            if (name == PackageLayout.ManifestEntry)
            {
                manifest = entry;
            }
            else if (!PackageLayout.IsPayload(name))
            {
                onlyPayload = false;
            }
        }

        if (manifest is null)
        {
            return onlyPayload && archive.Entries.Count > 0
                ? throw new InvalidPackageException(PackageError.MissingManifest)
                : PackageKind.Zip;
        }

        if (onlyPayload || manifest.Length > _limits.MaxManifestBytes)
        {
            return PackageKind.Manifest;
        }

        try
        {
            var json = await ReadEntryAsync(manifest, cancellationToken).ConfigureAwait(false);
            return ManifestReader.DeclaresFormatVersion(json) ? PackageKind.Manifest : PackageKind.Zip;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or InvalidPackageException)
        {
            return PackageKind.Zip;
        }
    }

    private async Task<PackageManifest> ReadManifestAsync(OrderedDictionary<string, ZipArchiveEntry> files,
        CancellationToken cancellationToken)
    {
        if (!files.TryGetValue(PackageLayout.ManifestEntry, out var entry))
        {
            throw new InvalidPackageException(PackageError.MissingManifest);
        }

        if (entry.Length > _limits.MaxManifestBytes)
        {
            throw new InvalidPackageException(PackageError.TooLarge, entry.FullName);
        }

        return ManifestReader.Parse(await ReadEntryAsync(entry, cancellationToken).ConfigureAwait(false), Supported);
    }

    private static async Task<byte[]> ReadEntryAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        var content = new byte[entry.Length];
        var stream = new BoundedReadStream(await entry.OpenAsync(cancellationToken).ConfigureAwait(false), entry.Length,
            entry.FullName);
        await using (stream.ConfigureAwait(false))
        {
            await stream.ReadExactlyAsync(content, cancellationToken).ConfigureAwait(false);
            // Reading past the declared end, which the stream refuses when more comes, proves the entry does not inflate further.
            await stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false);
        }

        return content;
    }

    // The archive was validated under its own names, so the paths a rule makes of them are checked here.
    private static List<PackageStep> ZipSteps(OrderedDictionary<string, ZipArchiveEntry> files, IReadOnlyList<FolderRename>? folders)
    {
        if (files.Count == 0)
        {
            throw new InvalidPackageException(PackageError.Empty);
        }

        if (folders?.All(FolderRename.IsSafe) == false)
        {
            throw new InvalidPackageException(PackageError.UnsafeEntryName, "folders");
        }

        var paths = new HashSet<string>(PackagePath.Comparer);
        List<PackageStep> steps = [];
        foreach (var (entry, file) in files)
        {
            var path = FolderRename.Map(folders, entry);
            if (!PackagePath.IsValid(path))
            {
                throw new InvalidPackageException(PackageError.UnsafeEntryName, path);
            }

            if (!paths.Add(path))
            {
                throw new InvalidPackageException(PackageError.DuplicateEntry, path);
            }

            steps.Add(new CopyStep(path, entry, file.Length, Sha256: null));
        }

        return steps;
    }

    private sealed class ZipPackage(
        PackageKind kind,
        string fileName,
        ZipArchive archive,
        OrderedDictionary<string, ZipArchiveEntry> files,
        PackageManifest? manifest,
        IReadOnlyList<PackageStep> steps,
        IReadOnlyList<RuntimeFile> runtimeFiles,
        IReadOnlyList<string> runtimeFolders) : IPackage
    {
        public PackageKind Kind => kind;

        public string FileName => fileName;

        public PackageManifest? Manifest => manifest;

        public IReadOnlyList<PackageStep> Steps => steps;

        public IReadOnlyList<RuntimeFile> RuntimeFiles => runtimeFiles;

        public IReadOnlyList<string> RuntimeFolders => runtimeFolders;

        public async Task<Stream> OpenEntryAsync(string entry, CancellationToken cancellationToken) =>
            files.TryGetValue(entry, out var found)
                ? new BoundedReadStream(await found.OpenAsync(cancellationToken).ConfigureAwait(false), found.Length, entry)
                : throw new InvalidPackageException(PackageError.MissingPayload, entry);

        public ValueTask DisposeAsync() => archive.DisposeAsync();
    }
}
