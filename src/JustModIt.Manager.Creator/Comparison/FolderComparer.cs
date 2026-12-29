using JustModIt.Manager.Core;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Library.StoreFiles;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Creator.Comparison;

/// <summary>
/// Sets the author's folder, laid out like the game, against the game as its store ships it, or against the game folder where
/// the store's list is unknown: size first, a hash only where the sizes agree, one listing of the game for everything. Each file
/// is hashed once however many comparisons need it, so a comparer lasts for one pass over the folders.
/// </summary>
/// <param name="options">The app's folder names in games.</param>
/// <param name="fileSystem">Lists and reads the folders; null for the real file system.</param>
/// <param name="access">Gives up on opening a folder whose drive does not answer; null waits for it.</param>
public sealed class FolderComparer(CreatorOptions options, IFileSystem? fileSystem = null, LibraryAccess? access = null)
{
    private readonly IFileSystem _fileSystem = fileSystem ?? PhysicalFileSystem.Instance;
    private readonly LibraryAccess _access = access ?? LibraryAccess.Unlimited;
    private readonly ContentHashes _hashes = new(fileSystem ?? PhysicalFileSystem.Instance);

    /// <summary>Lists a game folder off the calling thread, once however many packages are compared with it.</summary>
    /// <param name="gameDirectory">The game folder.</param>
    /// <param name="fileLists">The lists of the store's files that a scan named for the game (<see cref="InstalledGame.FileLists"/>).</param>
    /// <param name="installs">Every install the app keeps a record of; one on the game refuses the listing.</param>
    /// <param name="cancellationToken">Stops the listing, or the wait for one that a drive holds up.</param>
    /// <exception cref="CreatorBlockedException">
    /// The folder is missing, the game holds an install, or another app manages files of it.
    /// </exception>
    /// <exception cref="TimeoutException">The folder's drive does not answer.</exception>
    public Task<GameIndex> ListGameAsync(string gameDirectory, IReadOnlyList<string> fileLists, IReadOnlyList<ExistingInstall> installs,
        CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            if (!await FileChanges.FolderExistsAsync(_access, _fileSystem, gameDirectory, cancellationToken).ConfigureAwait(false))
            {
                throw new CreatorBlockedException([new CreatorBlock(CreatorBlockReason.GameFolderMissing, gameDirectory)]);
            }

            var game = _fileSystem.GetCanonicalPath(gameDirectory);
            CreatorBlockedException.ThrowIfManaged(game, installs, _fileSystem, options);
            return GameIndex.Build(_fileSystem, game, options.HiddenFolderName,
                await ReadStoreFilesAsync(game, fileLists, cancellationToken).ConfigureAwait(false), cancellationToken);
        }, cancellationToken).WaitAsync(cancellationToken);

    /// <summary>Compares the author's folder with the game as listed, off the calling thread.</summary>
    /// <param name="request">The game, the author's folder and what to leave out of it.</param>
    /// <param name="progress">Receives the comparison's progress; null for none.</param>
    /// <param name="cancellationToken">Cancels the comparison, or the wait for one that a drive holds up.</param>
    /// <exception cref="CreatorBlockedException">The folder is missing, its drive does not answer, or it overlaps the game's.</exception>
    public Task<FolderComparison> CompareAsync(ComparisonRequest request, IProgress<CompareProgress>? progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => CompareCoreAsync(request, progress, cancellationToken), cancellationToken).WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Whether the game's files are no longer as a comparison judged them: the store's list that it lacked is there now, or a file
    /// that differed from the store's changed since, most likely as the store's check of the files put the original back.
    /// </summary>
    /// <param name="comparison">The comparison.</param>
    /// <param name="altered">The game's files that differed from the store's, by path.</param>
    /// <param name="fileLists">The lists of the store's files that a scan named for the game.</param>
    /// <param name="cancellationToken">Stops the look, or the wait for one that a drive holds up.</param>
    /// <returns>False also while the game's drive does not answer.</returns>
    public Task<bool> HasGameChangedAsync(FolderComparison comparison, IReadOnlyList<string> altered, IReadOnlyList<string> fileLists,
        CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var game = comparison.Game;
            if (game.StoreFiles is null)
            {
                return await ReadStoreFilesAsync(game.Root, fileLists, cancellationToken).ConfigureAwait(false) is not null;
            }

            try
            {
                return altered.Count > 0 && await _access.ReadAsync(game.Root, _ => Task.FromResult(altered.Any(path =>
                    game.TryGetFile(path, out var file) && !file.Stamp.Matches(_fileSystem.GetEntry(file.FullPath)))), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return false;
            }
        }, cancellationToken).WaitAsync(cancellationToken);

    // The lists may lie on another drive than the game, and one that does not answer leaves them as unknown as missing ones.
    private async Task<StoreFileList?> ReadStoreFilesAsync(string game, IReadOnlyList<string> lists, CancellationToken cancellationToken)
    {
        try
        {
            return await _access.ReadAsync(lists is [var first, ..] ? first : game, token => StoreFileList.ReadAsync(_fileSystem, game, lists, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private async Task<FolderComparison> CompareCoreAsync(ComparisonRequest request, IProgress<CompareProgress>? progress,
        CancellationToken cancellationToken)
    {
        CreatorBlockReason? unopened;
        try
        {
            unopened = await FileChanges.FolderExistsAsync(_access, _fileSystem, request.AuthorDirectory, cancellationToken).ConfigureAwait(false)
                ? null
                : CreatorBlockReason.AuthorFolderMissing;
        }
        catch (TimeoutException)
        {
            unopened = CreatorBlockReason.AuthorFolderUnavailable;
        }

        if (unopened is { } reason)
        {
            throw new CreatorBlockedException([new CreatorBlock(reason, request.AuthorDirectory)]);
        }

        var game = request.Game;
        var authorDirectory = _fileSystem.GetCanonicalPath(request.AuthorDirectory);
        if (PathComparison.Overlaps(game.Root, authorDirectory))
        {
            throw new CreatorBlockedException([new CreatorBlock(CreatorBlockReason.FoldersOverlap, authorDirectory)]);
        }

        progress?.Report(new CompareProgress(ComparisonStage.ListingFiles, null, 0, 0, 0, 0));
        var candidates = ListAuthorFiles(request, authorDirectory, cancellationToken);
        var copySearch = new CopySearch(game, request.OtherVersions, candidates);
        var bytesTotal = _hashes.BytesToRead(candidates.SelectMany(candidate => candidate.Reads.Concat(candidate.GameReads)).Concat(copySearch.Reads()));
        var tracker = new Tracker(progress, candidates.Count, bytesTotal);

        var files = new List<ComparedFile>(candidates.Count);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            tracker.Start(ComparisonStage.Comparing, candidate.Path, files.Count);
            files.Add(await ClassifyAsync(candidate, request, tracker.Bytes, cancellationToken).ConfigureAwait(false));
            // The game's file is read only when the author's differs from the store's.
            tracker.Skip(_hashes.BytesToRead(candidate.GameReads));
        }

        var missing = RemovedFiles(game, files);
        var copies = await copySearch.RunAsync(files, missing, _hashes, tracker, cancellationToken).ConfigureAwait(false);
        tracker.Finish();
        ValueList<ComparedFile> compared =
        [
            .. files.Select(file => Misplaced(copies.TryGetValue(file.Path, out var found)
                    // Players get a renamed game file from the package alone, also where this computer holds it already.
                    ? file with { CopyOf = found.CopyOf, RenameFrom = found.RenameFrom, Difference = found.RenameFrom is null ? file.Difference : FileDifference.New }
                    : file, game))
                .Concat(missing)
                .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase),
        ];
        return new FolderComparison(game.Root, authorDirectory, compared, game, _fileSystem);
    }

    private List<Candidate> ListAuthorFiles(ComparisonRequest request, string authorDirectory, CancellationToken cancellationToken)
    {
        var game = request.Game;
        var candidates = new List<Candidate>();
        foreach (var entry in FileChanges.List(_fileSystem, authorDirectory, request.SkippedFolders, cancellationToken))
        {
            var authorPath = PackagePath.FromFullPath(authorDirectory, entry.FullPath);
            // A version's own folder may lie like that version; a path in the project's layout stays as it is.
            var path = game.Spell(game.Layout.ToPackage(authorPath));
            var isUnlisted = game.TryGetUnlisted(path, out var unlisted);
            candidates.Add(new Candidate(path, authorPath, entry.FullPath, FileStamp.Of(entry),
                isUnlisted ? new Counterpart(unlisted, default) : game.CounterpartAt(path), isUnlisted));
        }

        candidates.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return candidates;
    }

    private async Task<ComparedFile> ClassifyAsync(Candidate candidate, ComparisonRequest request, IProgress<long> bytes,
        CancellationToken cancellationToken)
    {
        var file = new ComparedFile
        {
            Path = candidate.Path,
            AuthorPath = candidate.AuthorPath,
            Author = candidate.Stamp,
            Game = candidate.Game,
            Difference = candidate.Game is null ? FileDifference.New : FileDifference.Changed,
            IsUnlisted = candidate.IsUnlisted,
        };
        var isSame = await _hashes.HoldsAsync(candidate.FullPath, candidate.Stamp.Size, candidate.Counterpart, bytes, cancellationToken).ConfigureAwait(false)
            ?? throw Unreadable(candidate);
        if (isSame && !candidate.IsUnlisted)
        {
            return file with { Difference = FileDifference.Identical, CopyOf = candidate.Path };
        }

        // Off the progress: it only takes what differs from this version, and the other version's comparison mostly hashed it already.
        // Beside this version's list, a file of a version without one is only a hint.
        foreach (var other in request.OtherVersions)
        {
            if (await _hashes.HoldsAsync(candidate.FullPath, candidate.Stamp.Size, other.CounterpartAt(candidate.Path), null, cancellationToken).ConfigureAwait(false) != true)
            {
                continue;
            }

            if (request.Game.StoreFiles is null || other.StoreFiles is not null)
            {
                return file with { Difference = FileDifference.Identical, CopyOf = candidate.Path };
            }

            file = file with { RepeatsOtherVersion = true };
        }

        if (isSame)
        {
            return file with { Difference = FileDifference.Identical };
        }

        if (candidate is not { Game: { } game, Counterpart: { Shipped.Count: > 0 } shipped })
        {
            return file;
        }

        var isOriginal = await _hashes.HoldsAsync(game.FullPath, game.Stamp.Size, shipped, bytes, cancellationToken).ConfigureAwait(false) ?? throw Unreadable(candidate);
        return file with { GameContent = isOriginal ? GameContent.Original : GameContent.Altered };
    }

    private static IOException Unreadable(Candidate candidate) => new($"{candidate.Path} cannot be read in the author's or the game's folder.");

    // A new file at the top of the author's folder whose name the game keeps in one folder only was most likely meant
    // for that folder, so it is no rename even when its content is the game's.
    private static ComparedFile Misplaced(ComparedFile file, GameIndex game) =>
        file.Difference == FileDifference.New && !file.AuthorPath!.Contains(PackagePath.Separator, StringComparison.Ordinal)
        && game.FoldersWith(file.Path).Distinct(PackagePath.Comparer).ToList() is [var folder]
            ? file with { ExpectedFolder = folder, RenameFrom = null }
            : file;

    // A folder the author copied whole shows which of its files the author deleted. A folder holding some of the game's
    // files says nothing about the others, so only folders where the author kept three quarters of them count.
    private static List<ComparedFile> RemovedFiles(GameIndex game, List<ComparedFile> files)
    {
        var present = files.Where(file => file.Game is not null).Select(file => file.Path).ToHashSet(PackagePath.Comparer);
        return
        [
            .. files.Select(file => GameIndex.DirectoryOf(file.Path))
                .Distinct(PackagePath.Comparer)
                .Select(game.FilesIn)
                .Where(inFolder => inFolder.Count(file => present.Contains(file.Path)) is var kept && kept >= 2
                    && kept * 4 >= inFolder.Count * 3)
                .SelectMany(inFolder => inFolder.Where(file => !present.Contains(file.Path)))
                .Select(file => new ComparedFile { Path = file.Path, Difference = FileDifference.Missing, Game = file }),
        ];
    }

    /// <summary>An author's file before it is classified.</summary>
    /// <param name="Path">In the project's layout, spelled like the game wherever the game has the file or its folders.</param>
    /// <param name="AuthorPath">Relative to the author's folder, as the author spells it.</param>
    /// <param name="FullPath">The author's file on disk.</param>
    /// <param name="Stamp">The author's file as listed.</param>
    /// <param name="Counterpart">What the file is compared with.</param>
    /// <param name="IsUnlisted">The counterpart is a file on this computer that the store does not ship.</param>
    internal sealed record Candidate(string Path, string AuthorPath, string FullPath, FileStamp Stamp, Counterpart Counterpart, bool IsUnlisted)
    {
        /// <summary>The game's file at <see cref="Path"/>; null when the game has none.</summary>
        public GameFile? Game => IsUnlisted ? null : Counterpart.File;

        /// <summary>What comparing the file hashes.</summary>
        public IReadOnlyList<FileRead> Reads => ContentHashes.ReadsFor(FullPath, Stamp.Size, Counterpart);

        /// <summary>What telling the game's file from the store's hashes, once the author's differs from both.</summary>
        public IReadOnlyList<FileRead> GameReads =>
            Counterpart is { File: { } file, Shipped.Count: > 0 } ? ContentHashes.ReadsFor(file.FullPath, file.Stamp.Size, Counterpart) : [];
    }

    /// <summary>Reports a comparison's progress, with the bytes hashed counted across its stages.</summary>
    /// <param name="sink">Receives the progress; null for none.</param>
    /// <param name="fileCount">The author's files in all.</param>
    /// <param name="bytesTotal">Bytes to hash in all.</param>
    internal sealed class Tracker(IProgress<CompareProgress>? sink, int fileCount, long bytesTotal)
    {
        private ComparisonStage _stage;
        private string? _file;
        private int _filesDone;
        private long _bytesDone;

        /// <summary>Receives the bytes hashed.</summary>
        public IProgress<long> Bytes => field ??= new InlineProgress<long>(AddBytes);

        /// <summary>Reports the stage and the file being worked on.</summary>
        /// <param name="stage">What the comparison is doing now.</param>
        /// <param name="file">The game path of the author's file; null for none.</param>
        /// <param name="filesDone">The author's files compared so far.</param>
        public void Start(ComparisonStage stage, string? file, int filesDone)
        {
            (_stage, _file, _filesDone) = (stage, file, filesDone);
            Report();
        }

        /// <summary>Reports the copy search at an author's file; every file is compared by then.</summary>
        /// <param name="file">The game path of the author's file.</param>
        public void Searching(string file) => Start(ComparisonStage.FindingCopies, file, fileCount);

        /// <summary>Takes bytes that turned out to need no hashing off the total, so the bar never moves back.</summary>
        /// <param name="bytes">How many.</param>
        public void Skip(long bytes) => bytesTotal -= bytes;

        /// <summary>
        /// Reports the end with every byte done, since an author's file that could not be read leaves the game files of
        /// its size unhashed.
        /// </summary>
        public void Finish()
        {
            _bytesDone = bytesTotal;
            Start(ComparisonStage.FindingCopies, null, fileCount);
        }

        private void AddBytes(long bytes)
        {
            _bytesDone += bytes;
            Report();
        }

        private void Report() =>
            sink?.Report(new CompareProgress(_stage, _file, _filesDone, fileCount, Math.Min(_bytesDone, bytesTotal), bytesTotal));
    }
}
