using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Safety;

namespace JustModIt.Manager.Core.Installation;

/// <summary>What the check before an install found out, for the install to reuse.</summary>
/// <param name="Steps">The steps to run in order, each patch the one the check found fits.</param>
/// <param name="Paths">The full path of every game-relative path the steps and declarations use.</param>
/// <param name="Hashes">Hashes the check took, which the install reuses for files that did not change since.</param>
/// <param name="MovesOriginals">The backup folder is on the game's volume, so originals are moved there, not copied.</param>
/// <param name="BytesTotal">Bytes the install reads and writes, for progress.</param>
/// <param name="Runtime">The files the package's software changes while the game runs.</param>
internal sealed record InstallPlan(
    IReadOnlyList<PackageStep> Steps,
    IReadOnlyDictionary<string, string> Paths,
    IReadOnlyDictionary<string, DiskHash> Hashes,
    bool MovesOriginals,
    long BytesTotal,
    RuntimePlan Runtime);

/// <summary>What other installs on the game own, by full path.</summary>
/// <param name="Files">The files their lists name.</param>
/// <param name="Folders">The folders their packages' software fills, which their uninstalls remove with what they hold.</param>
internal sealed record InstallOwners(IReadOnlyDictionary<string, Guid> Files, IReadOnlyDictionary<string, Guid> Folders);

/// <summary>The files the packages' software changes while the game runs, as the check placed them.</summary>
/// <param name="Files">The declared files, one per file.</param>
/// <param name="Inherited">Entries of kept-files records the install takes over, by full path.</param>
internal sealed record RuntimePlan(IReadOnlyList<DeclaredFile> Files, IReadOnlyDictionary<string, InheritedFile> Inherited)
{
    /// <summary>The declared folders the game lacks before the install, game-relative.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
}

/// <summary>Everything an install needs to know before its first change, gathered so every problem is reported at once.</summary>
/// <param name="locks">Tells which files are in use, and by whom.</param>
/// <param name="volumes">Tells whether originals move or are copied, and how much space is free.</param>
/// <param name="slowCopyBytes">Copying this much to another drive takes long enough to tell the player why.</param>
/// <param name="results">The files that custom steps made already.</param>
internal sealed class InstallPreflight(FileLockProbe locks, IVolumes volumes, long slowCopyBytes, StepResults results)
{
    /// <summary>Room for the journal, the record and file system overhead on top of the files themselves.</summary>
    internal const long SpaceMargin = 64L << 20;

    /// <summary>
    /// Checks the packages of an install against the game without changing anything, marking each problem that an optional
    /// package's own steps, declarations or targets raise with that package.
    /// </summary>
    /// <param name="package">The opened packages.</param>
    /// <param name="game">The game folder.</param>
    /// <param name="installation">The game as its store reports it.</param>
    /// <param name="backup">Where the install would keep the originals.</param>
    /// <param name="owners">Records of other installs on this game, by the full path of each file they own.</param>
    /// <param name="keptRecords">The game's kept-files records, which the install takes over, is refused by or drops.</param>
    /// <param name="knownIssues">Problems the caller found already.</param>
    /// <param name="baseline">What a path holds before the install, when that is not the file on disk; null for the disk.</param>
    /// <param name="knownHashes">Hashes an earlier check of the game took, reused for files unchanged since.</param>
    /// <param name="progress">Reports the check.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    /// <returns>Every problem and warning, and the plan the install follows when it can go ahead.</returns>
    public async Task<(PreflightReport Report, InstallPlan Plan)> CheckAsync(CompositePackage package, GameFolder game,
        InstalledGame installation, BackupFolder backup, InstallOwners owners,
        IReadOnlyList<KeptFilesRecord> keptRecords, IEnumerable<InstallIssue> knownIssues, Func<string, SimulatedFile?>? baseline,
        IReadOnlyDictionary<string, DiskHash>? knownHashes, IProgress<InstallProgress>? progress, CancellationToken cancellationToken)
    {
        var tracker = new ProgressTracker(progress, InstallStage.Checking, package.Steps.Count,
            InstallSimulation.BytesToHash(package.Steps));
        var simulation = new InstallSimulation(package, game, tracker, baseline);
        simulation.Reuse(knownHashes ?? new Dictionary<string, DiskHash>());
        var issues = knownIssues.ToList();
        var warnings = new List<InstallWarning>();
        foreach (var part in package.Parts)
        {
            simulation.Part = part.IsOptional ? part.Index : null;
            if (part.Package is { } opened)
            {
                await simulation.RunAsync(part.Steps, cancellationToken).ConfigureAwait(false);
                CheckTargets(opened.Manifest, installation, simulation.Part, issues, warnings);
            }
            else
            {
                issues.Add(new NewerAppRequiredIssue(part.Refusal!.Value) { Part = part.Index });
            }
        }

        // Declared after every step, so a declared file any step touches counts as that step's.
        foreach (var part in package.Parts.Where(part => part.Package is not null))
        {
            simulation.Part = part.IsOptional ? part.Index : null;
            simulation.Declare(part.Package!.RuntimeFiles, IsTargetBuild(part.Package.Manifest, installation));
            simulation.DeclareFolders(part.Package.RuntimeFolders);
        }

        simulation.Part = null;
        var kept = await KeptFiles.CheckAsync(keptRecords, game, simulation, cancellationToken).ConfigureAwait(false);
        issues.AddRange(simulation.Issues);
        issues.AddRange(OwnerIssues(simulation, owners.Files));
        issues.AddRange(FolderOwnerIssues(simulation, owners, game));
        issues.AddRange(kept.Issues);
        // A file is replaced by a rename into its folder, and its original moved out of it.
        issues.AddRange(AccessIssues(locks.Probe([.. simulation.Originals.Keys, .. simulation.RuntimeOriginals.Keys], cancellationToken),
            [game.Root, .. simulation.TargetDirectories, .. simulation.Originals.Keys.Select(path => Path.GetDirectoryName(path)!)], game));

        var movesOriginals = volumes.AreOnSameVolume(game.Root, backup.Directory);
        var newBytes = simulation.CopiedBytes + simulation.PatchedBytes;
        var originalBytes = simulation.Originals.Values.Sum();
        // Originals of declared files are copied even where originals move, since the software goes on using them.
        var runtimeBytes = simulation.RuntimeOriginals.Values.Sum() + kept.CopiedBytes;
        var backupBytes = movesOriginals ? 0 : originalBytes + runtimeBytes;
        if (backupBytes > 0 && backupBytes >= slowCopyBytes)
        {
            warnings.Add(new SlowBackupCopyWarning(backupBytes));
        }

        // A renamed original reaches its new name as a copy, since the original itself moves to the backup folder.
        var gameBytes = newBytes + (movesOriginals ? simulation.RenamedOriginalBytes + runtimeBytes : 0);
        List<PendingStep> pending = [.. simulation.CustomSteps.Where(step => !step.IsMade(results))];
        // What goes to one drive is counted together, since checks apart would each find room for their own part.
        var stepBytes = BytesToMake(pending);
        if (volumes.AreOnSameVolume(game.Root, results.Root))
        {
            gameBytes += stepBytes;
        }
        else if (backupBytes > 0 && volumes.AreOnSameVolume(backup.Directory, results.Root))
        {
            backupBytes += stepBytes;
        }
        else if (stepBytes > 0)
        {
            CheckSpace(results.Root, stepBytes, issues);
        }

        CheckSpace(game.Root, gameBytes, issues);
        if (backupBytes > 0)
        {
            CheckSpace(backup.Directory, backupBytes, issues);
        }

        // Moved originals are hashed unless the check already did, and renamed ones are copied to their new name;
        // copied originals are written and read back. New content is written once.
        var hashed = simulation.Originals.Where(original => simulation.Hashes.ContainsKey(original.Key))
            .Sum(original => original.Value);
        var bytesTotal = newBytes + 2 * runtimeBytes + (movesOriginals
            ? originalBytes - hashed + simulation.RenamedOriginalBytes
            : 2 * originalBytes);
        var runtime = new RuntimePlan(simulation.Declared, kept.Inherited) { Folders = [.. simulation.AbsentFolders.Values] };
        return (new PreflightReport([.. issues], [.. warnings.Distinct()]) { PendingSteps = pending },
            new InstallPlan(simulation.Planned, simulation.Paths, simulation.Hashes, movesOriginals, bytesTotal, runtime));
    }

    // Every finished file stays, and so does each file of the packages until the last step is made; the steps made in one go also
    // keep what else they read and write.
    private static long BytesToMake(IReadOnlyList<PendingStep> steps)
    {
        return steps.Sum(Made) + steps.SelectMany(step => step.Step.Payloads).DistinctBy(payload => payload.Entry).Sum(payload => payload.Size)
            + steps.Select(step => Made(step) + step.Result.Inputs.Values.Sum(input => input.Size) + step.Result.Measured.TemporaryBytes)
                .OrderDescending().Take(InstallSteps.MaxAtOnce).Sum();

        static long Made(PendingStep step) => step.Result.Outputs.Values.Sum(output => output.Size);
    }

    // An uninstall removes a declared folder with what it holds, so another install may own nothing inside the package's,
    // and the package may write nothing inside another install's.
    private static IEnumerable<InstallIssue> FolderOwnerIssues(InstallSimulation simulation, InstallOwners owners, GameFolder game)
    {
        foreach (var (folder, relative) in simulation.AbsentFolders)
        {
            foreach (var (owned, owner) in owners.Files.Concat(owners.Folders).Where(owned => PathComparison.Overlaps(folder, owned.Key)))
            {
                yield return new FileOwnedByOtherInstallIssue(PathComparison.IsWithin(folder, owned) ? game.RelativePathOf(owned) : relative, owner);
            }
        }

        foreach (var (folder, owner) in owners.Folders)
        {
            foreach (var (relative, _) in simulation.Touched.Where(touched => PathComparison.IsWithin(folder, touched.Value)))
            {
                yield return new FileOwnedByOtherInstallIssue(relative, owner);
            }
        }
    }

    // A file another install owns is the issue of each optional part that touches it, unless a part the install needs does.
    private static IEnumerable<InstallIssue> OwnerIssues(InstallSimulation simulation, IReadOnlyDictionary<string, Guid> owners)
    {
        foreach (var (relative, path) in simulation.Touched)
        {
            if (!owners.TryGetValue(path, out var owner))
            {
                continue;
            }

            if (simulation.OptionalPartsTouching(path) is not { } parts)
            {
                yield return new FileOwnedByOtherInstallIssue(relative, owner);
                continue;
            }

            foreach (var part in parts)
            {
                yield return new FileOwnedByOtherInstallIssue(relative, owner) { Part = part };
            }
        }
    }

    // On the very build the package was made on, the store's files are known, so a declared file unlike them was changed.
    private static bool IsTargetBuild(PackageManifest? manifest, InstalledGame game) =>
        manifest?.Targets.Any(target => target.Store == game.Key.Store && target.Id == game.Key.StoreGameId
            && target.BuildId is { } build && build == game.BuildId) == true;

    // Only another id in the game's own store is certainly another game; another store's version or another build only
    // warns, since patches check every file they change anyway.
    private static void CheckTargets(PackageManifest? manifest, InstalledGame game, int? part, List<InstallIssue> issues,
        List<InstallWarning> warnings)
    {
        if (manifest is null || manifest.Targets.Count == 0)
        {
            return;
        }

        var sameStore = manifest.Targets.Where(target => target.Store == game.Key.Store).ToList();
        if (sameStore.Count == 0)
        {
            warnings.Add(new OtherStoreWarning([.. manifest.Targets]));
        }
        else if (sameStore.FirstOrDefault(target => target.Id == game.Key.StoreGameId) is not { } target)
        {
            issues.Add(new OtherGameIssue([.. manifest.Targets]) { Part = part });
        }
        else if (target.BuildId is { } build && build != game.BuildId)
        {
            warnings.Add(new OtherGameBuildWarning(build, game.BuildId));
        }
    }

    /// <summary>
    /// Files other programs hold or the user may not write, and existing folders that will receive files but take none;
    /// permissions are never reported as a lock, since closing programs does not help.
    /// </summary>
    /// <param name="files">What the lock probe found for the files to change.</param>
    /// <param name="directories">Existing folders that will receive new or replaced files.</param>
    /// <param name="game">The game folder, which the issues' paths are relative to.</param>
    public static IEnumerable<InstallIssue> AccessIssues(FileLockReport files, IEnumerable<string> directories, GameFolder game)
    {
        foreach (var path in files.InUse)
        {
            yield return new FileLockedIssue(game.RelativePathOf(path), files.Holders);
        }

        foreach (var path in files.AccessDenied)
        {
            yield return new PermissionRequiredIssue(game.RelativePathOf(path));
        }

        foreach (var directory in directories.Distinct(PathComparison.Comparer).Where(directory => !CanCreateFilesIn(directory)))
        {
            yield return new PermissionRequiredIssue(PathComparison.AreSame(directory, game.Root) ? "." : game.RelativePathOf(directory));
        }
    }

    // A missing folder or a full disk is reported by the checks made for them.
    private static bool CanCreateFilesIn(string directory) => FileOperations.TryCreateProbe(directory) != false;

    /// <summary>Whether a volume lacks room for some bytes and <see cref="SpaceMargin"/>.</summary>
    /// <param name="volumes">Tells the free space.</param>
    /// <param name="location">A full path on the volume.</param>
    /// <param name="bytes">The bytes to write there.</param>
    /// <returns>Null when the volume has room for the bytes, or when its free space is unknown.</returns>
    public static NotEnoughSpaceIssue? SpaceIssue(IVolumes volumes, string location, long bytes)
    {
        var required = bytes + SpaceMargin;
        return volumes.GetAvailableBytes(location) is { } available && available < required
            ? new NotEnoughSpaceIssue(location, required, available)
            : null;
    }

    private void CheckSpace(string location, long bytes, List<InstallIssue> issues)
    {
        if (SpaceIssue(volumes, location, bytes) is { } issue)
        {
            issues.Add(issue);
        }
    }
}
