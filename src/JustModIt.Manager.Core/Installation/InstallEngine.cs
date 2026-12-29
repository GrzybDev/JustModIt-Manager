using System.Threading.Channels;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Safety;
using JustModIt.Manager.Core.Settings;
using Microsoft.Extensions.Logging;

namespace JustModIt.Manager.Core.Installation;

/// <summary>A committed install and what to tell the player about it.</summary>
/// <param name="Record">The install's record.</param>
/// <param name="Warnings">What the check found that did not stop the install.</param>
public sealed record InstallResult(InstallRecord Record, ValueList<InstallWarning> Warnings)
{
    /// <summary>The optional parts the install went without, since their own checks failed on the game.</summary>
    public ValueList<LeftOutPart> LeftOut { get; init; }
}

/// <summary>
/// Installs, uninstalls, verifies and recovers packages one operation at a time on a single background queue, so no two
/// operations ever touch game files at once and no caller ever waits on file I/O; recover first after a start.
/// </summary>
public sealed partial class InstallEngine : IInstallEngine, IAsyncDisposable
{
    private readonly InstallEngineOptions _options;
    private readonly PackageReader _packages;
    private readonly StepResults _results;
    private readonly FileLockProbe _locks;
    private readonly IGameProbe _games;
    private readonly IVolumes _volumes;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly InstallRecordStore _store;
    private readonly InstallRecordStore _leftovers;
    private readonly LibraryAccess _folderChecks;
    private readonly GameFolderOwnership _ownership;
    private readonly ChangeHook _hook;
    private readonly Channel<Func<Task>> _queue = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
    {
        SingleReader = true,
    });

    private readonly Task _worker;

    /// <summary>Creates the engine and starts its queue.</summary>
    /// <param name="options">The app's data folders and names.</param>
    /// <param name="packages">Opens and validates packages.</param>
    /// <param name="results">The files that custom steps made, which installs copy into the game.</param>
    /// <param name="locks">Tells which files are in use, and by whom.</param>
    /// <param name="games">A fresh look at a game right before its files change, which the library service provides.</param>
    /// <param name="volumes">Tells whether originals can be moved or must be copied, and whether a folder is gone for good.</param>
    /// <param name="time">The clock for records and folder checks.</param>
    /// <param name="logger">Logs every operation.</param>
    public InstallEngine(InstallEngineOptions options, PackageReader packages, StepResults results, FileLockProbe locks,
        IGameProbe games, IVolumes volumes, TimeProvider time, ILogger<InstallEngine> logger)
    {
        _options = options;
        _packages = packages;
        _results = results;
        _locks = locks;
        _games = games;
        _volumes = volumes;
        _time = time;
        _logger = logger;
        _store = new InstallRecordStore(options.InstallsDirectory, time);
        _leftovers = new InstallRecordStore(options.LeftoversDirectory, time);
        _folderChecks = new LibraryAccess(time, PhysicalFileSystem.Instance);
        _ownership = new GameFolderOwnership(_store, options);
        _hook = new ChangeHook(options.BeforeChange);
        _worker = Task.Run(ProcessAsync);
    }

    public Task<IReadOnlyList<RecoveredOperation>> RecoverAsync(CancellationToken cancellationToken) =>
        EnqueueAsync(() => new InstallRecovery(_store, _leftovers, _options, _ownership, _volumes, _hook, _logger)
            .RunAsync(cancellationToken), cancellationToken);

    public Task<IReadOnlyList<GameManagedByOtherAppIssue>> FindOtherAppsAsync(string gameDirectory, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        // Only reads, so it need not wait for the operations queued before it, such as a long install of another game.
        return Task.Run(() => _ownership.OtherApps(PathCanonicalizer.Canonicalize(gameDirectory)), cancellationToken);
    }

    public Task<PreflightReport> CheckInstallAsync(InstallRequest request, IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        return EnqueueAsync(async () =>
        {
            var package = await OpenAsync(request, cancellationToken).ConfigureAwait(false);
            await using (package.ConfigureAwait(false))
            {
                var game = OpenGame(request.Game.InstallDirectory);
                var records = await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false);
                var id = Guid.NewGuid();
                var checkedParts = await CheckLeavingOutAsync(package, request.Parts, (included, hashes) => CheckAsync(included, game,
                    request, id, records, replacing: null, baseline: null, left: null, hashes, progress, cancellationToken))
                    .ConfigureAwait(false);
                return checkedParts.Report;
            }
        }, cancellationToken);
    }

    public Task<InstallResult> InstallAsync(InstallRequest request, IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        return EnqueueAsync(() => InstallCoreAsync(request, progress, cancellationToken), cancellationToken);
    }

    public Task<InstallRecord> MoveBackupsAsync(Guid recordId, BackupChoice destination, IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        return EnqueueAsync(() => MoveBackupsCoreAsync(recordId, destination, progress, cancellationToken), cancellationToken);
    }

    public Task<InstallRecord?> SetLaunchOptionsAsync(Guid recordId, InstalledLaunchOptions launchOptions, CancellationToken cancellationToken)
    {
        return EnqueueAsync<InstallRecord?>(async () =>
        {
            var folder = _store.FolderOf(recordId);
            if (folder.HasJournal)
            {
                throw new InstallBlockedException([new RecoveryPendingIssue(recordId)]);
            }

            if ((await InstallRecordStore.LoadAsync(folder, cancellationToken).ConfigureAwait(false)).Record is not { } record)
            {
                return null;
            }

            var changed = record with { LaunchOptions = launchOptions };
            _hook.Before(ChangeKind.Record);
            await _store.SaveRecordAsync(changed, cancellationToken).ConfigureAwait(false);
            return changed;
        }, cancellationToken);
    }

    // Only reads, so it need not wait for the operations queued before it, such as a long install of another game.
    public Task<IReadOnlyList<InstallRecord>> LoadRecordsAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<InstallRecord>>(async () =>
            [.. (await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false)).Select(load => load.Record)
                .OfType<InstallRecord>()],
            cancellationToken);

    public Task<InstalledFiles> LoadFilesAsync(Guid recordId, CancellationToken cancellationToken) =>
        EnqueueAsync(async () => (await LoadAsync(recordId, cancellationToken).ConfigureAwait(false)).Files, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }

    private async Task<InstallResult> InstallCoreAsync(InstallRequest request, IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var package = await OpenAsync(request, cancellationToken).ConfigureAwait(false);
        await using (package.ConfigureAwait(false))
        {
            var game = OpenGame(request.Game.InstallDirectory);
            using var gameLock = Lock(game);
            var records = await _store.LoadAllAsync(cancellationToken).ConfigureAwait(false);
            var id = Guid.NewGuid();
            var (report, plan, backup, parts) = await CheckLeavingOutAsync(package, request.Parts, (included, hashes) =>
                CheckAsync(included, game, request, id, records, replacing: null, baseline: null, left: null, hashes, progress,
                    cancellationToken)).ConfigureAwait(false);
            if (!report.CanProceed)
            {
                throw new InstallBlockedException(report.Issues) { Warnings = report.Warnings };
            }

            if (request.AsksAboutOtherVersion && UnconfirmedVersionIssue.Of(report.Warnings, request.NotConfirmedOnSite) is { } unconfirmed)
            {
                throw new InstallBlockedException([unconfirmed]) { Warnings = report.Warnings };
            }

            // Asked last, so nobody waits for files that another problem would leave unused.
            if (report.PendingSteps.Count > 0)
            {
                throw new StepsPendingException(request, report.PendingSteps);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var record = await RunInstallAsync(request, parts, report.LeftOut, game, id, backup, plan, progress, cancellationToken)
                .ConfigureAwait(false);
            return new InstallResult(record, report.Warnings) { LeftOut = report.LeftOut };
        }
    }

    private async Task<InstallRecord> RunInstallAsync(InstallRequest request, CompositePackage package, ValueList<LeftOutPart> leftOut,
        GameFolder game, Guid id, BackupFolder backup, InstallPlan plan, IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var folder = _store.FolderOf(id);
        var gameVolume = _volumes.GetVolumeId(game.Root);
        using var transaction = InstallTransaction.Begin(game, folder, backup, gameVolume, plan, _hook);
        InstallRecord record;
        InstalledFiles files;
        try
        {
            await _ownership.ClaimAsync(game.Root, cancellationToken).ConfigureAwait(false);
            // Another app may have checked the game at the same time; as each claims it before looking again, one of the
            // two sees the other.
            ThrowIfAny([.. _ownership.OtherApps(game.Root, plan.Paths.Values)]);
            await transaction.ExecuteAsync(package, _results, new ProgressTracker(progress, InstallStage.Installing, plan.Steps.Count,
                plan.BytesTotal), cancellationToken).ConfigureAwait(false);
            files = transaction.Result();
            record = new InstallRecord
            {
                Id = id,
                Game = request.Game.Key,
                GameName = request.Game.Name,
                InstallDirectory = game.Root,
                GameVolume = gameVolume,
                GameBuildId = request.Game.BuildId,
                GameVersion = GameVersion.Of(request.Game),
                InstalledAt = _time.GetUtcNow(),
                Package = InstalledPackage.From(package.Parts[0].Package!),
                Parts = [.. package.Parts.Select(part => InstalledPartOf(part, request.Parts[part.Index]))],
                LeftOutFeatures = LeftOutFeaturesOf(request, leftOut),
                StepResults = plan.Steps.OfType<WriteResultStep>().Select(step => step.Content.Sha256).Distinct().ToList()
                    is { Count: > 0 } made ? made : null,
                Source = request.Source,
                LaunchOptions = WineLibraryOverrides.Add(request.LaunchOptions, request.Game, _options.Platform, files.Files,
                    folder => HoldsProgram(game, folder)),
                Backup = backup,
                FileCount = files.Files.Count(file => file.Change != FileChange.Unchanged),
                IsTest = request.IsTest,
            };
            await transaction.CommitAsync(record, files, _store, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            progress?.Report(new InstallProgress(InstallStage.RollingBack, null, 0, 0, 0, 0));
            var rolledBack = await transaction.RollBackAsync(_logger).ConfigureAwait(false);
            if (rolledBack)
            {
                await LeaveAsync(game.Root, id, () => TransactionCleanup.RemoveUncommitted(transaction.Journal.Header, folder))
                    .ConfigureAwait(false);
            }

            _logger.InstallFailed(id, rolledBack, exception);
            if (rolledBack && exception is OperationCanceledException or InstallBlockedException)
            {
                throw;
            }

            throw new InstallFailedException(rolledBack, exception);
        }

        // Before the journal goes, so recovery does it again after a crash.
        await TidyKeptFilesAsync(game, id, files).ConfigureAwait(false);
        transaction.Tidy(folder, _logger);
        _logger.Installed(package.FileName, request.Game.Key.ToString(), id);
        return record;
    }

    private static bool HoldsProgram(GameFolder game, string folder) =>
        PhysicalFileSystem.Instance.TryList(PackagePath.ToFullPath(game.Root, folder), "*.exe", FileListing.AnyCase)
            .Any(entry => !entry.IsDirectory);

    private async Task TidyKeptFilesAsync(GameFolder game, Guid recordId, InstalledFiles files)
    {
        try
        {
            var kept = await KeptFiles.LoadForAsync(_leftovers, _store, game.Root, CancellationToken.None).ConfigureAwait(false);
            await KeptFiles.TidyAsync(files, kept, game, _leftovers, _hook, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.CleanupFailed(recordId, exception);
        }
    }

    private async Task<InstallRecord> MoveBackupsCoreAsync(Guid recordId, BackupChoice destination,
        IProgress<InstallProgress>? progress, CancellationToken cancellationToken)
    {
        var folder = _store.FolderOf(recordId);
        var (record, files) = await LoadAsync(recordId, cancellationToken).ConfigureAwait(false);
        var game = GameFolder.TryOpen(record.InstallDirectory, _options.HiddenFolderName);
        // Gigabytes of originals are not moved about a game that another interrupted operation left half changed.
        var issues = PendingOn(game?.Root ?? record.InstallDirectory);
        if (folder.HasJournal && !issues.Contains(new RecoveryPendingIssue(recordId)))
        {
            issues.Add(new RecoveryPendingIssue(recordId));
        }

        if (destination.Location == BackupLocation.GameFolder && game is null)
        {
            issues.Add(new GameFolderMissingIssue(record.InstallDirectory));
        }

        var target = BackupFolders.For(destination, game?.Root ?? record.InstallDirectory, record.Game, recordId, _options);
        if (target is null)
        {
            issues.Add(new BackupFolderUnavailableIssue(destination.CustomFolder ?? string.Empty));
        }
        else if (PathComparison.AreSame(target.Directory, record.Backup.Directory))
        {
            return record;
        }

        if (BackupsUnavailable(record, files) is { } unavailable)
        {
            issues.Add(unavailable);
        }

        var moves = target is not null && _volumes.AreOnSameVolume(record.Backup.Directory, target.Directory);
        if (target is not null && !moves && InstallPreflight.SpaceIssue(_volumes, target.Directory,
                files.Files.Sum(file => file.Backup is null ? 0 : file.Original?.Size ?? 0)) is { } space)
        {
            issues.Add(space);
        }

        ThrowIfAny(issues);

        using var gameLock = game is null ? null : Lock(game);
        if (game is not null)
        {
            await _ownership.ClaimAsync(game.Root, cancellationToken).ConfigureAwait(false);
        }

        return await BackupRelocation.RunAsync(record, files, target!, folder, _store, moves,
            game?.StagingDirectory(recordId) ?? string.Empty, _hook, progress, _logger, cancellationToken).ConfigureAwait(false);
    }

    private static InstalledPart InstalledPartOf(CompositePart part, InstallPart requested) =>
        new(InstalledPackage.From(part.Package!), requested.FeatureKey, requested.FeatureName, requested.ReleaseFileId,
            requested.CachedFileId, requested.Folders);

    private static List<LeftOutFeature>? LeftOutFeaturesOf(InstallRequest request, ValueList<LeftOutPart> leftOut)
    {
        List<LeftOutFeature> features = [.. request.LeftOutBefore, .. leftOut.Where(part => part.Part.FeatureKey is not null)
            .Select(part => new LeftOutFeature(part.Part.FeatureKey!, part.Part.FeatureName ?? part.Part.FeatureKey!, part.Reason, part.Step))];
        return features.Count > 0 ? features : null;
    }

    // An install of optional parts alone could end up installing nothing.
    private Task<CompositePackage> OpenAsync(InstallRequest request, CancellationToken cancellationToken) =>
        request.Parts.Any(part => !part.IsOptional)
            ? request.OpenPackagesAsync(_packages, cancellationToken)
            : throw new ArgumentException("An install needs a package it cannot go without.", nameof(request));

    // An optional part whose own check fails is left out and the rest checked again without it, so it never holds back the
    // parts the install is for; any other issue refuses the install as a whole, without the optional parts' issues.
    private static async Task<CheckedParts> CheckLeavingOutAsync(CompositePackage package, IReadOnlyList<InstallPart> requested,
        Func<CompositePackage, IReadOnlyDictionary<string, DiskHash>?, Task<(PreflightReport Report, InstallPlan Plan, BackupFolder Backup)>>
            check)
    {
        var leftOut = new List<LeftOutPart>();
        var included = package;
        IReadOnlyDictionary<string, DiskHash>? hashes = null;
        while (true)
        {
            var (report, plan, backup) = await check(included, hashes).ConfigureAwait(false);
            var ofParts = report.Issues.Where(issue => issue.Part is not null).ToList();
            if (ofParts.Count == 0 || ofParts.Count < report.Issues.Count)
            {
                var issues = ofParts.Count == 0 ? report.Issues : [.. report.Issues.Where(issue => issue.Part is null)];
                return new CheckedParts(report with { Issues = issues, LeftOut = [.. leftOut] }, plan, backup, included);
            }

            leftOut.AddRange(ofParts.GroupBy(issue => issue.Part!.Value)
                .Select(issues => new LeftOutPart(issues.Key, requested[issues.Key], LeftOutPart.ReasonOf(issues))
                {
                    Step = issues.OfType<StepFailedIssue>().FirstOrDefault()?.Failure.Problem,
                }));
            included = package.Without(leftOut.Select(part => part.Index).ToHashSet());
            hashes = plan.Hashes;
        }
    }

    /// <summary>What the check before an install found, with the packages it goes ahead with.</summary>
    /// <param name="Report">Every problem and warning, and the optional parts left out.</param>
    /// <param name="Plan">The plan the install follows when it can go ahead.</param>
    /// <param name="Backup">Where the install keeps the originals.</param>
    /// <param name="Parts">The packages without the ones left out.</param>
    private sealed record CheckedParts(PreflightReport Report, InstallPlan Plan, BackupFolder Backup, CompositePackage Parts);

    // Left is the kept-files record a replaced install's uninstall will write, which the install that follows meets.
    private async Task<(PreflightReport Report, InstallPlan Plan, BackupFolder Backup)> CheckAsync(CompositePackage package,
        GameFolder game, InstallRequest request, Guid recordId, IReadOnlyList<RecordLoad> records, Guid? replacing,
        Func<string, SimulatedFile?>? baseline, KeptFilesRecord? left, IReadOnlyDictionary<string, DiskHash>? hashes,
        IProgress<InstallProgress>? progress, CancellationToken cancellationToken)
    {
        var installation = request.Game;
        var issues = PendingOn(game.Root);
        var owners = await OwnersAsync(records, game.Root, replacing, issues, cancellationToken).ConfigureAwait(false);
        var backup = BackupFolders.For(request.Backup, game.Root, installation.Key, recordId, _options);
        if (backup is null)
        {
            issues.Add(new BackupFolderUnavailableIssue(request.Backup.CustomFolder ?? string.Empty));
            backup = BackupFolders.For(BackupChoice.GameFolder, game.Root, installation.Key, recordId, _options)!;
        }

        var kept = (await KeptFiles.LoadForAsync(_leftovers, _store, game.Root, cancellationToken).ConfigureAwait(false))
            .Select(record => record with { IsPutBack = record.Record.Id == request.Restores })
            .ToList();
        if (left is not null)
        {
            kept.Add(left);
        }

        var preflight = new InstallPreflight(_locks, _volumes, _options.SlowBackupCopyBytes, _results);
        var (report, plan) = await preflight.CheckAsync(package, game, installation, backup, owners, kept, issues, baseline, hashes,
            progress, cancellationToken).ConfigureAwait(false);
        var others = _ownership.OtherApps(game.Root, plan.Paths.Values);
        // Asked last, because hashing the files of a large package takes long enough for the store to start an update.
        var probe = await _games.ProbeAsync(installation.Key, cancellationToken).ConfigureAwait(false);
        List<InstallWarning> storeWarnings =
            probe.Game?.Reason == GameStateReason.UnfinishedDownload ? [new UnfinishedStoreDownloadWarning()] : [];
        report = report with
        {
            Issues = [.. report.Issues, .. StepIssues(request, report.PendingSteps), .. others, .. ReadinessIssues(probe, forUninstall: false)],
            Warnings = [.. report.Warnings, .. storeWarnings],
        };
        if (report.Issues.Count > 0 || report.Warnings.Count > 0)
        {
            _logger.CheckFound(recordId, report.Issues.ToString(), report.Warnings.ToString());
        }

        return (report, plan, backup);
    }

    // An add-on whose files the job could not make is left out, unless they are there by now.
    private static IEnumerable<InstallIssue> StepIssues(InstallRequest request, IEnumerable<PendingStep> pending)
    {
        foreach (var part in pending.Select(step => step.Part).OfType<int>().Distinct())
        {
            if (request.StepFailures.TryGetValue(request.Parts[part].PackagePath, out var failure))
            {
                yield return new StepFailedIssue(failure) { Part = part };
            }
        }
    }

    // An interrupted operation on this game blocks it until recovery has run, and so does a journal that cannot be read at
    // all, since installing over its half-done changes would back them up as originals.
    private List<InstallIssue> PendingOn(string gameRoot) =>
        [.. _store.Folders().Where(folder => InstallRecordStore.IsPendingOn(folder, gameRoot))
            .Select(folder => new RecoveryPendingIssue(folder.Id))];

    // By full path. An install on the game folder that cannot be read is an issue, since it may own any of the files.
    private static async Task<InstallOwners> OwnersAsync(IReadOnlyList<RecordLoad> records, string gameRoot, Guid? except,
        List<InstallIssue> issues, CancellationToken cancellationToken)
    {
        var owners = new Dictionary<string, Guid>(PathComparison.Comparer);
        var folders = new Dictionary<string, Guid>(PathComparison.Comparer);
        foreach (var load in records.Where(load => load.Folder.Id != except))
        {
            if (load.Record is not { } record)
            {
                if (load.IsUnreadable && (load.InstallDirectory is null || PathComparison.Overlaps(load.InstallDirectory, gameRoot)))
                {
                    issues.Add(new UnreadableInstallIssue(load.Folder.Id));
                }

                continue;
            }

            if (!PathComparison.Overlaps(record.InstallDirectory, gameRoot))
            {
                continue;
            }

            try
            {
                var files = await InstallRecordStore.LoadFilesAsync(load.Folder, cancellationToken).ConfigureAwait(false);
                foreach (var file in files.Files)
                {
                    owners[PackagePath.ToFullPath(record.InstallDirectory, file.Path)] = record.Id;
                }

                foreach (var folder in files.RuntimeDirectories ?? [])
                {
                    folders[PackagePath.ToFullPath(record.InstallDirectory, folder)] = record.Id;
                }
            }
            catch (InvalidDataException)
            {
                issues.Add(new UnreadableInstallIssue(record.Id));
            }
        }

        return new InstallOwners(owners, folders);
    }

    private static IEnumerable<InstallIssue> ReadinessIssues(GameProbe probe, bool forUninstall)
    {
        foreach (var process in probe.RunningProcesses)
        {
            yield return new GameRunningIssue(process.Name);
        }

        if (probe.Game is not { } game)
        {
            if (!forUninstall)
            {
                yield return new GameNotInstalledIssue();
            }

            yield break;
        }

        if (!probe.AllowsChange(forUninstall))
        {
            var (state, reason) = game.TrustedState();
            yield return new GameNotReadyIssue(state, reason);
        }
    }

    // A record that keeps backups needs its backup folder; one on a disconnected drive is never recreated empty. A deleted
    // one is no reason by itself: only originals the operation has to put back are missed, and the plan names them.
    private static BackupFolderUnavailableIssue? BackupsUnavailable(InstallRecord record, InstalledFiles files) =>
        BackupFolders.KeepsOriginals(files) && !BackupFolders.IsReachable(record.Backup.Directory)
            ? new BackupFolderUnavailableIssue(record.Backup.Directory)
            : null;

    private async Task<(InstallRecord Record, InstalledFiles Files)> LoadAsync(Guid recordId, CancellationToken cancellationToken)
    {
        var folder = _store.FolderOf(recordId);
        var load = await InstallRecordStore.LoadAsync(folder, cancellationToken).ConfigureAwait(false);
        if (load.Record is not { } record)
        {
            throw new InstallBlockedException(
                [load.IsUnreadable ? new UnreadableInstallIssue(recordId) : new InstallNotFoundIssue(recordId)]);
        }

        try
        {
            return (record, await InstallRecordStore.LoadFilesAsync(folder, cancellationToken).ConfigureAwait(false));
        }
        catch (InvalidDataException exception)
        {
            throw new InstallBlockedException([new UnreadableInstallIssue(recordId)], exception);
        }
    }

    private GameFolder OpenGame(string directory) =>
        GameFolder.TryOpen(directory, _options.HiddenFolderName)
            ?? throw new InstallBlockedException([new GameFolderMissingIssue(directory)]);

    private static GameFolderLock Lock(GameFolder game)
    {
        try
        {
            return GameFolderLock.TryAcquire(game) ?? throw new InstallBlockedException([new GameBusyIssue()]);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new InstallBlockedException([new PermissionRequiredIssue(".")], exception);
        }
    }

    private static void ThrowIfAny(List<InstallIssue> issues)
    {
        if (issues.Count > 0)
        {
            throw new InstallBlockedException(issues);
        }
    }

    private void Tidy(Guid recordId, Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.CleanupFailed(recordId, exception);
        }
    }

    // The game is given up before the cleanup removes the journal, so recovery tries again when giving it up fails.
    private async Task LeaveAsync(string gameRoot, Guid recordId, Action? cleanup = null)
    {
        try
        {
            await _ownership.ReleaseAsync(gameRoot, recordId).ConfigureAwait(false);
            cleanup?.Invoke();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.CleanupFailed(recordId, exception);
        }
    }

    private Task<T> EnqueueAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A caller that gives up while the operation waits for its turn must not wait for the ones before it.
        var waiting = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        var queued = _queue.Writer.TryWrite(async () =>
        {
            waiting.Dispose();
            if (completion.Task.IsCompleted)
            {
                return;
            }

            try
            {
                completion.TrySetResult(await work().ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        });
        if (!queued)
        {
            waiting.Dispose();
            return Task.FromException<T>(new ObjectDisposedException(nameof(InstallEngine)));
        }

        return completion.Task;
    }

    private async Task ProcessAsync()
    {
        await foreach (var work in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await work().ConfigureAwait(false);
        }
    }
}
