using System.Security.Cryptography;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Core.Installation;

/// <summary>The content a path holds at some point of an install: known by its hash, or still the file on disk.</summary>
/// <param name="Size">The content's size in bytes.</param>
/// <param name="Sha256">The content's hash; null for a file on disk until it is needed.</param>
/// <param name="DiskPath">The file on disk that holds the content; null for content the install writes.</param>
internal sealed record SimulatedFile(long Size, string? Sha256, string? DiskPath)
{
    /// <summary>The step that writes the content; null for content on disk.</summary>
    public PackageStep? WrittenBy { get; init; }

    /// <summary>What the patch that gives the content is applied to; null for any other content.</summary>
    public SimulatedFile? Patched { get; init; }

    /// <summary>The content comes from a custom step, so nobody could look at it before the install.</summary>
    public bool IsMade => WrittenBy is WriteResultStep || Patched is { IsMade: true };

    /// <summary>The file on disk at a path; null when there is none.</summary>
    /// <param name="path">A full path.</param>
    public static SimulatedFile? OnDisk(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new SimulatedFile(file.Length, Sha256: null, path) : null;
    }
}

/// <summary>A hash taken of a file on disk, reusable while its size and time are unchanged.</summary>
/// <param name="Size">The file's size when it was hashed.</param>
/// <param name="LastWriteTimeUtc">The file's time before it was hashed.</param>
/// <param name="Sha256">The hash.</param>
internal sealed record DiskHash(long Size, DateTime LastWriteTimeUtc, string Sha256)
{
    /// <summary>The hash as a snapshot of the file; null once the file changed.</summary>
    /// <param name="path">The file the hash was taken of.</param>
    public FileSnapshot? ForUnchanged(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length == Size && file.LastWriteTimeUtc == LastWriteTimeUtc ? new FileSnapshot(Size, Sha256) : null;
    }
}

/// <summary>A file the package declares, as the check before the install resolved it.</summary>
/// <param name="Declaration">The manifest's entry.</param>
/// <param name="FullPath">The resolved full path.</param>
/// <param name="RelativePath">The game-relative path in its spelling on disk.</param>
/// <param name="TouchedByStep">A step of the package copies, renames or deletes the file as well.</param>
/// <param name="IsTargetBuild">
/// The game is the very build a target of the declaring package's manifest names, so its store's files are the originals
/// the package names.
/// </param>
internal sealed record DeclaredFile(RuntimeFile Declaration, string FullPath, string RelativePath, bool TouchedByStep,
    bool IsTargetBuild);

/// <summary>
/// Plays a package's steps over the game folder without changing it, only hashing patch sources, so a wrong game version
/// is found before any change together with every other problem.
/// </summary>
/// <param name="package">The package, whose copied files are hashed where it does not say their hashes.</param>
/// <param name="game">The game folder.</param>
/// <param name="progress">Counts steps and hashed bytes.</param>
/// <param name="baseline">What a path holds before the install; the file on disk unless told otherwise.</param>
internal sealed partial class InstallSimulation(IPackage package, GameFolder game, ProgressTracker progress,
    Func<string, SimulatedFile?>? baseline = null)
{
    private readonly Func<string, SimulatedFile?> _baseline = baseline ?? SimulatedFile.OnDisk;

    // A path missing here is as the baseline has it; a null value means the install has removed it by then.
    private readonly Dictionary<string, SimulatedFile?> _overlay = new(PathComparison.Comparer);
    private readonly HashSet<string> _createdDirectories = new(PathComparison.Comparer);

    // Who touches each full path: a part the install needs, and the optional parts.
    private readonly HashSet<string> _touchedByRequired = new(PathComparison.Comparer);
    private readonly Dictionary<string, SortedSet<int>> _touchedByOptional = new(PathComparison.Comparer);

    public List<InstallIssue> Issues { get; } = [];

    /// <summary>The optional part whose steps or declarations are played now; the issues they raise carry it.</summary>
    public int? Part { get; set; }

    /// <summary>The full path of every game-relative path the steps use.</summary>
    public Dictionary<string, string> Paths { get; } = new(PackagePath.Comparer);

    /// <summary>Existing files the install changes, which get backed up and must not be locked, by full path.</summary>
    public Dictionary<string, long> Originals { get; } = new(PathComparison.Comparer);

    /// <summary>Every full path the install touches, by game-relative path.</summary>
    public Dictionary<string, string> Touched { get; } = new(PathComparison.Comparer);

    /// <summary>Existing folders that receive new files or folders, which must be writable.</summary>
    public HashSet<string> TargetDirectories { get; } = new(PathComparison.Comparer);

    /// <summary>Hashes taken of files on disk, which the install reuses while the files are unchanged.</summary>
    public Dictionary<string, DiskHash> Hashes { get; } = new(PathComparison.Comparer);

    /// <summary>The files the package declares, one per file however many spellings reach it, in the order declared.</summary>
    public List<DeclaredFile> Declared { get; } = [];

    /// <summary>Declared folders the game lacks before the install: game-relative, by full path.</summary>
    public Dictionary<string, string> AbsentFolders { get; } = new(PathComparison.Comparer);

    /// <summary>
    /// The steps played so far as the install runs them, each patch the one that fits what its path holds by then and each
    /// custom step the writes of its files.
    /// </summary>
    public List<PackageStep> Planned { get; } = [];

    /// <summary>Declared files no step touches that the game has, which the install copies, by full path.</summary>
    public Dictionary<string, long> RuntimeOriginals { get; } = new(PathComparison.Comparer);

    public long CopiedBytes { get; private set; }

    public long PatchedBytes { get; private set; }

    /// <summary>Originals a rename takes away, whose content reaches the new name as a copy when originals are moved.</summary>
    public long RenamedOriginalBytes { get; private set; }

    /// <summary>Bytes a patch source must be hashed for, which is the bulk of a check.</summary>
    /// <param name="steps">The package's steps.</param>
    public static long BytesToHash(IEnumerable<PackageStep> steps) => steps.Sum(step => step switch
    {
        PatchStep patch => patch.SourceSize,
        PatchChoiceStep choice => choice.Alternatives.Max(patch => patch.SourceSize),
        CopyStep { Originals: { } originals } => originals.Max(original => original.Size),
        RunModulesStep run => run.Inputs.Sum(input => run.Results.Max(result => result.Inputs[input.Name].Size)),
        _ => 0,
    });

    /// <summary>Plays the steps in order, collecting every problem in <see cref="Issues"/>.</summary>
    /// <param name="steps">The package's steps.</param>
    /// <param name="cancellationToken">Stops the simulation.</param>
    public async Task RunAsync(IEnumerable<PackageStep> steps, CancellationToken cancellationToken)
    {
        foreach (var step in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<PackageStep> planned = [step];
            switch (step)
            {
                case CopyStep copy:
                    await CopyAsync(copy, cancellationToken).ConfigureAwait(false);
                    break;
                case PatchStep patch:
                    planned = [await PatchAsync(patch.Path, [patch], cancellationToken).ConfigureAwait(false) ?? step];
                    break;
                case PatchChoiceStep choice:
                    planned = [await PatchAsync(choice.Path, choice.Alternatives, cancellationToken).ConfigureAwait(false) ?? step];
                    break;
                case RenameStep rename:
                    Rename(rename);
                    break;
                case DeleteStep delete:
                    Delete(delete);
                    break;
                case RunModulesStep run:
                    planned = await RunModulesAsync(run, cancellationToken).ConfigureAwait(false);
                    break;
            }

            // A step that fits nothing raised an issue, so the install never runs what is planned here.
            Planned.AddRange(planned);
            progress.FinishFile();
        }
    }

    /// <summary>
    /// Places the files a package declares on the folder as the steps leave it, collecting their problems in
    /// <see cref="Issues"/>; a declared file a step touches counts as that step's.
    /// </summary>
    /// <param name="files">The package's declarations.</param>
    /// <param name="isTargetBuild">The game is the very build a target of the package's manifest names.</param>
    public void Declare(IReadOnlyList<RuntimeFile> files, bool isTargetBuild)
    {
        var declared = new HashSet<string>(PathComparison.Comparer);
        foreach (var file in files)
        {
            // Declarations that reach one file through a link or another spelling are one, recorded as the first resolves.
            if (Resolve(file.Path) is not { } path || !declared.Add(path))
            {
                continue;
            }

            var byStep = IsTouched(path);
            if (!byStep)
            {
                if (!CanHoldFile(path, file.Path))
                {
                    continue;
                }

                Touched[game.RelativePathOf(path)] = path;
                NoteToucher(path);
                if (StateOf(path) is { } current)
                {
                    RuntimeOriginals[path] = current.Size;
                    TargetDirectories.Add(Path.GetDirectoryName(path)!);
                }
                else
                {
                    PlanParents(path);
                }
            }

            Declared.Add(new DeclaredFile(file, path, game.RelativePathOf(path), byStep, isTargetBuild));
        }
    }

    /// <summary>
    /// Places the folders a package declares, collecting their problems in <see cref="Issues"/>; those the game lacks
    /// before the install go to <see cref="AbsentFolders"/>.
    /// </summary>
    /// <param name="folders">The package's declared folders, game-relative.</param>
    public void DeclareFolders(IReadOnlyList<string> folders)
    {
        foreach (var folder in folders)
        {
            if (Resolve(folder) is not { } path)
            {
                continue;
            }

            if (StateOf(path) is not null || AncestorIsFile(path))
            {
                Raise(new PathConflictIssue(folder));
            }
            else if (!Directory.Exists(path) && !AbsentFolders.ContainsKey(path))
            {
                AbsentFolders[path] = game.RelativePathOf(path);
            }
        }
    }

    /// <summary>Whether a step of the package touches a file.</summary>
    /// <param name="fullPath">The file's resolved full path.</param>
    public bool IsTouched(string fullPath) => _overlay.ContainsKey(fullPath);

    /// <summary>The optional parts that touch a path.</summary>
    /// <param name="fullPath">The resolved full path.</param>
    /// <returns>Null when a part the install needs touches the path as well; otherwise the optional parts, in order.</returns>
    public IReadOnlyCollection<int>? OptionalPartsTouching(string fullPath) =>
        _touchedByRequired.Contains(fullPath) ? null
        : _touchedByOptional.TryGetValue(fullPath, out var parts) ? parts
        : [];

    /// <summary>Lets the check reuse hashes an earlier check of the game took of files that have not changed since.</summary>
    /// <param name="hashes">The earlier check's hashes.</param>
    public void Reuse(IReadOnlyDictionary<string, DiskHash> hashes)
    {
        foreach (var (path, hash) in hashes)
        {
            if (hash.ForUnchanged(path) is not null)
            {
                Hashes[path] = hash;
            }
        }
    }

    private async Task CopyAsync(CopyStep step, CancellationToken cancellationToken)
    {
        if (Resolve(step.Path) is not { } target || !CanHoldFile(target, step.Path))
        {
            return;
        }

        // A copy that names what it overwrites leaves a file the game changed since; it carries the whole file, so it needs none there.
        if (step.Originals is { } originals && !await FitsAsync(target, step, originals, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        Write(target, step.Path, new SimulatedFile(step.Size, step.Sha256, DiskPath: null) { WrittenBy = step });
    }

    private void Write(string target, string path, SimulatedFile content)
    {
        Touch(target, path);
        PlanParents(target);
        _overlay[target] = content;
        CopiedBytes += content.Size;
    }

    private async Task<PatchStep?> PatchAsync(string path, IReadOnlyList<PatchStep> alternatives, CancellationToken cancellationToken)
    {
        if (Resolve(path) is not { } target)
        {
            return null;
        }

        progress.StartFile(path);
        if (Touch(target, path) is not { } current)
        {
            Raise(new MissingFileIssue(path));
            return null;
        }

        foreach (var step in alternatives)
        {
            if (await HasContentAsync(current, step.SourceSize, step.SourceSha256, cancellationToken).ConfigureAwait(false))
            {
                _overlay[target] = new SimulatedFile(step.TargetSize, step.TargetSha256, DiskPath: null) { WrittenBy = step, Patched = current };
                PatchedBytes += step.TargetSize;
                return step;
            }
        }

        var alreadyPatched = false;
        foreach (var step in alternatives)
        {
            alreadyPatched |= await HasContentAsync(current, step.TargetSize, step.TargetSha256, cancellationToken).ConfigureAwait(false);
        }

        Raise(new FileMismatchIssue(path, alreadyPatched)
        {
            Sources = alternatives.Count > 1 ? [.. alternatives.Select(step => new FileContent(step.SourceSize, step.SourceSha256))] : [],
        });
        return null;
    }

    private void Rename(RenameStep step)
    {
        if (Resolve(step.From) is not { } source || Resolve(step.To) is not { } target)
        {
            return;
        }

        if (StateOf(source) is not { } renamed)
        {
            Raise(new MissingFileIssue(step.From));
            return;
        }

        if (renamed.IsMade && ProgramNames.IsProgram(step.To))
        {
            Raise(new UnsafePathIssue(step.To));
            return;
        }

        // Only the letter case differs and the file system ignores it: the file stays where it is.
        if (PathComparison.AreSame(source, target) || !CanHoldFile(target, step.To))
        {
            return;
        }

        var isOriginal = !_overlay.ContainsKey(source);
        var moved = Touch(source, step.From);
        if (isOriginal && moved is not null)
        {
            RenamedOriginalBytes += moved.Size;
        }

        Touch(target, step.To);
        PlanParents(target);
        _overlay[target] = moved;
        _overlay[source] = null;
    }

    private void Delete(DeleteStep step)
    {
        if (Resolve(step.Path) is not { } target)
        {
            return;
        }

        if (IsDirectory(target))
        {
            Raise(new PathConflictIssue(step.Path));
            return;
        }

        Touch(target, step.Path);
        _overlay[target] = null;
    }

    private string? Resolve(string path)
    {
        if (Paths.TryGetValue(path, out var resolved))
        {
            return resolved;
        }

        if (game.TryResolve(path) is not { } full)
        {
            Raise(new UnsafePathIssue(path));
            return null;
        }

        if (game.HasCaseTwins(path))
        {
            // The game's own folder holds the problem, so no part is left out for it.
            Issues.Add(new GameCaseTwinsIssue(path));
            return null;
        }

        Paths[path] = full;
        return full;
    }

    private SimulatedFile? StateOf(string path) => _overlay.TryGetValue(path, out var current) ? current : _baseline(path);

    // The first touch records what was there as an original.
    private SimulatedFile? Touch(string path, string relativePath)
    {
        var current = StateOf(path);
        if (_overlay.TryAdd(path, current))
        {
            Touched[relativePath] = path;
            if (current is not null)
            {
                Originals[path] = current.Size;
            }
        }

        NoteToucher(path);
        return current;
    }

    private void NoteToucher(string path)
    {
        if (Part is not { } part)
        {
            _touchedByRequired.Add(path);
        }
        else if (!_touchedByOptional.TryGetValue(path, out var parts))
        {
            _touchedByOptional[path] = [part];
        }
        else
        {
            parts.Add(part);
        }
    }

    private void Raise(InstallIssue issue) => Issues.Add(Part is { } part ? issue with { Part = part } : issue);

    // Folders an earlier step creates count as folders, so a later file cannot take their place.
    private void PlanParents(string path)
    {
        for (var directory = Path.GetDirectoryName(path); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(directory))
            {
                TargetDirectories.Add(directory);
                return;
            }

            if (!_createdDirectories.Add(directory))
            {
                return;
            }
        }
    }

    private bool IsDirectory(string path) =>
        _createdDirectories.Contains(path) || (!_overlay.ContainsKey(path) && Directory.Exists(path));

    private bool CanHoldFile(string path, string relativePath)
    {
        var blocked = IsDirectory(path) || AncestorIsFile(path);
        if (blocked)
        {
            Raise(new PathConflictIssue(relativePath));
        }

        return !blocked;
    }

    private bool AncestorIsFile(string path)
    {
        for (var directory = Path.GetDirectoryName(path);
             directory is not null && !PathComparison.AreSame(directory, game.Root);
             directory = Path.GetDirectoryName(directory))
        {
            if (StateOf(directory) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> FitsAsync(string target, CopyStep step, IReadOnlyList<FileContent> originals, CancellationToken cancellationToken)
    {
        progress.StartFile(step.Path);
        if (StateOf(target) is not { } current)
        {
            return true;
        }

        if (await HoldsAnyAsync(current, originals, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        var alreadyCopied = step.Sha256 is { } sha256 && await HasContentAsync(current, step.Size, sha256, cancellationToken).ConfigureAwait(false);
        Raise(new FileMismatchIssue(step.Path, alreadyCopied));
        return false;
    }

    private async Task<bool> HoldsAnyAsync(SimulatedFile file, IReadOnlyList<FileContent> contents, CancellationToken cancellationToken)
    {
        foreach (var content in contents)
        {
            if (await HasContentAsync(file, content.Size, content.Sha256, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> HasContentAsync(SimulatedFile file, long size, string sha256, CancellationToken cancellationToken)
    {
        if (file.Size != size)
        {
            return false;
        }

        var actual = file switch
        {
            { Sha256: { } known } => known,
            { DiskPath: { } disk } => await HashOnDiskAsync(disk, cancellationToken).ConfigureAwait(false),
            // A plain archive says no hashes, and a later package may still change what it copies.
            { WrittenBy: CopyStep copy } => await HashEntryAsync(copy.Entry, cancellationToken).ConfigureAwait(false),
            _ => null,
        };
        return actual is not null && FileHash.Matches(actual, sha256);
    }

    private async Task<string> HashEntryAsync(string entry, CancellationToken cancellationToken)
    {
        var content = await package.OpenEntryAsync(entry, cancellationToken).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
        {
            return await FileHash.ComputeAsync(content, HashAlgorithmName.SHA256, progress.Bytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string> HashOnDiskAsync(string path, CancellationToken cancellationToken)
    {
        if (!Hashes.TryGetValue(path, out var hash))
        {
            var before = File.GetLastWriteTimeUtc(path);
            var snapshot = await FileOperations.HashAsync(path, progress.Bytes, cancellationToken).ConfigureAwait(false);
            hash = new DiskHash(snapshot.Size, before, snapshot.Sha256);
            Hashes[path] = hash;
        }

        return hash.Sha256;
    }
}
