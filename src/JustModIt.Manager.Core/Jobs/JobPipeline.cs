using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Downloads;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Safety;
using JustModIt.Manager.Core.Settings;
using Microsoft.Extensions.Logging;

namespace JustModIt.Manager.Core.Jobs;

/// <summary>The packages downloaded for a job, with where they came from.</summary>
/// <param name="Parts">The packages in the order they install, each with its release file.</param>
/// <param name="ReleaseId">The release the files belong to.</param>
/// <param name="Source">What the install's record keeps of where it came from.</param>
/// <param name="LaunchOptions">The launch options the project needs on the game; null when it needs none.</param>
internal sealed record PreparedPackage(IReadOnlyList<InstallPart> Parts, Guid ReleaseId, InstallSource Source,
    InstalledLaunchOptions? LaunchOptions)
{
    /// <summary>The site marks the game's store version as not confirmed for the project.</summary>
    public bool NotConfirmedOnSite { get; init; }
}

/// <summary>The steps of every kind of job, none of which changes a game before its package is downloaded and checked.</summary>
/// <param name="engine">Changes game files and reads install records.</param>
/// <param name="catalogue">Reads the release to install fresh from the site.</param>
/// <param name="downloader">Downloads and keeps packages.</param>
/// <param name="library">Gives a fresh look at a game before any write.</param>
/// <param name="runningGames">Waits for a game's processes to exit.</param>
/// <param name="settings">Where new installs keep their backups.</param>
/// <param name="policy">The app's rule for installs of several projects on one game.</param>
/// <param name="markers">Keeps a replacement's removed install until the new one commits or it is put back.</param>
/// <param name="steps">Makes the files of custom steps before an install.</param>
/// <param name="downloadSlot">The single download slot that all jobs share.</param>
/// <param name="time">The clock for waits.</param>
/// <param name="logger">Logs what a job did besides its outcome.</param>
/// <param name="halting">Cancelled only by an exit that does not wait for jobs, which alone stops putting a previous release back.</param>
internal sealed partial class JobPipeline(
    IInstallEngine engine,
    ICatalogue catalogue,
    IPackageDownloader downloader,
    ILibraryService library,
    IRunningGameDetector runningGames,
    ISettingsService settings,
    IInstallPolicy policy,
    ReplacementMarkers markers,
    InstallSteps steps,
    SemaphoreSlim downloadSlot,
    TimeProvider time,
    ILogger logger,
    CancellationToken halting)
{
    /// <summary>How long a job waits for a busy store before it looks again, in case no change of the library is reported.</summary>
    public static readonly TimeSpan StoreBusyRecheck = TimeSpan.FromMinutes(1);

    /// <summary>The pause after the engine found the game in use although the job's own look had not.</summary>
    public static readonly TimeSpan InUseRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Runs the steps of the job's kind.</summary>
    /// <param name="job">The job, whose token cancels it.</param>
    /// <returns>How the job ended; most failures, a cancellation and a deferral throw instead.</returns>
    public Task<JobResult> RunAsync(JobContext job) => job.Request switch
    {
        InstallJobRequest install => InstallAsync(job, install),
        UninstallJobRequest uninstall => UninstallAsync(job, uninstall.Record),
        ReinstallJobRequest reinstall => ReinstallAsync(job, reinstall.Record),
        RestoreJobRequest restore => RestoreAsync(job, restore.Marker),
        TestInstallJobRequest test => TestInstallAsync(job, test),
        MoveBackupsJobRequest move => MoveBackupsAsync(job, move),
        FollowMoveJobRequest follow => FollowMoveAsync(job, follow.Record),
        _ => throw new ArgumentException($"Unknown job request {job.Request.GetType().Name}.", nameof(job)),
    };

    private async Task<JobResult> InstallAsync(JobContext job, InstallJobRequest request)
    {
        // Looking first means a game the store is not done with fails before anything is downloaded. Once the package is
        // downloaded, even an automatic job waits rather than leave it to be downloaded, and counted, again.
        var game = await WaitUntilSafeAsync(job, job.Origin == JobOrigin.Automatic, job.Token).ConfigureAwait(false);
        await EnsureNoOtherAppAsync(game, job.Token).ConfigureAwait(false);
        if (await AdmitAsync(job, game, request.Project.ProjectUuid).ConfigureAwait(false) is { } replaced)
        {
            // Only the player swaps the project they have for another.
            return job.Origin == JobOrigin.Automatic
                ? throw new JobFailedException(new JobFailure(JobFailureReason.OtherProjectInstalled))
                : await ReplaceAsync(job, replaced, game, request.Project).ConfigureAwait(false);
        }

        var package = await PrepareAsync(job, game, request.Project, record: null).ConfigureAwait(false);
        var installed = await InstallPackageAsync(job, package.Parts, package.Source, package.LaunchOptions, isTest: false, job.Token,
            confirming: package).ConfigureAwait(false);
        return job.Succeeded() with { Installed = installed.Record, Warnings = installed.Warnings };
    }

    private async Task<JobResult> TestInstallAsync(JobContext job, TestInstallJobRequest request)
    {
        var game = await WaitUntilSafeAsync(job, canDefer: false, job.Token).ConfigureAwait(false);
        // A package on trial has no kept release to be put back from, so it never takes an install's place.
        if (await AdmitAsync(job, game, project: null).ConfigureAwait(false) is not null)
        {
            throw new JobFailedException(new JobFailure(JobFailureReason.OtherProjectInstalled));
        }

        // Every package on trial is needed, so a clash between them shows before anything changes.
        var installed = await InstallPackageAsync(job, [.. request.PackagePaths.Select(path => new InstallPart(path))], request.Source,
            launchOptions: null, isTest: true, job.Token).ConfigureAwait(false);
        return job.Succeeded() with { Installed = installed.Record, Warnings = installed.Warnings };
    }

    private async Task<JobResult> UninstallAsync(JobContext job, InstallRecord record)
    {
        job.Enter(JobStage.Checking);
        // A game no longer detected in the install's folder has no store state to wait for; the engine still refuses
        // while anything runs from the folder.
        var detected = library.Snapshot.Find(record.Game) is { } game && PathComparison.AreSame(game.InstallDirectory, record.InstallDirectory);
        try
        {
            var result = await WhenSafeAsync(job, detected, canDefer: false,
                _ => engine.UninstallAsync(record.Id, replacedBy: null, job.InstallProgress, job.Token), job.Token).ConfigureAwait(false);
            return Removing(job.Succeeded() with { KeptFiles = result.KeptFiles }, record);
        }
        catch (InstallBlockedException blocked) when (blocked.Issues.All(issue => issue is GameFolderMissingIssue))
        {
            if (await engine.ForgetIfGoneAsync(record.Id, keepBackups: false, job.Token).ConfigureAwait(false) == ForgetOutcome.Kept)
            {
                throw;
            }

            LogForgotten(record.Game);
            return Removing(job.Succeeded() with { Forgotten = true }, record);
        }
    }

    private async Task<JobResult> ReinstallAsync(JobContext job, InstallRecord record)
    {
        var project = catalogue.Current.Index.Locate(InstallSources.ProjectOf(record.Source)
            ?? throw new JobFailedException(new JobFailure(JobFailureReason.ProjectNotFound)));
        var game = await WaitUntilSafeAsync(job, job.Origin == JobOrigin.Automatic, job.Token).ConfigureAwait(false);
        await EnsureNoOtherAppAsync(game, job.Token).ConfigureAwait(false);
        return await ReplaceAsync(job, record, game, project).ConfigureAwait(false);
    }

    private async Task<JobResult> ReplaceAsync(JobContext job, InstallRecord record, InstalledGame game, ProjectLocator project)
    {
        foreach (var installedFile in record.PackageFileIds)
        {
            job.Protect(installedFile);
        }

        // Originals that cannot be put back would refuse the replacement, so the package is not downloaded, and counted, in vain.
        if (await engine.CheckOriginalsAsync(record.Id, job.Token).ConfigureAwait(false) is { Count: > 0 } missing)
        {
            throw new InstallBlockedException(missing);
        }

        // Downloading first means a missing connection or package leaves the installed release as it is.
        // The add-ons of the project's own install count; another project's say nothing about this one's.
        var same = record.Source?.ProjectUuid == project.ProjectUuid;
        var package = await PrepareAsync(job, game, project, same ? record : null).ConfigureAwait(false);
        // What the app added for the install and its replacement needs too stays the app's to take back, whichever project it is.
        package = package with { LaunchOptions = package.LaunchOptions?.Keeping(record.LaunchOptions) };
        job.Enter(JobStage.Checking);
        var marker = new ReplacementMarker(record, job.Kind, job.Origin, project.ProjectUuid);
        var halted = false;
        try
        {
            var removed = await WhenSafeAsync(job, detected: true, canDefer: false, async current =>
            {
                if (record.StepResults is not null)
                {
                    // While the installed release still has them: putting it back must not depend on a module that may not run by then.
                    await steps.KeepInstalledAsync(record, await engine.LoadFilesAsync(record.Id, job.Token).ConfigureAwait(false), job.Token)
                        .ConfigureAwait(false);
                }

                var prediction = await EnsureReplaceableAsync(job, record, package, current!).ConfigureAwait(false);
                // Before anything is removed, so a stop before the new install commits leaves the start to put this one back.
                await markers.SaveAsync(marker, job.Token).ConfigureAwait(false);
                // Only the packages that will install take over the files their software changes.
                var leftOut = prediction.LeftOut.Select(part => part.Index).ToHashSet();
                return await engine.UninstallAsync(record.Id, [.. package.Parts.Where((_, index) => !leftOut.Contains(index))
                    .Select(part => part.PackagePath)], job.InstallProgress, job.Token).ConfigureAwait(false);
            }, job.Token).ConfigureAwait(false);
            try
            {
                var installed = await InstallPackageAsync(job, package.Parts, package.Source, package.LaunchOptions, isTest: false,
                    job.Token, previous: record).ConfigureAwait(false);
                return Removing(job.Succeeded() with
                {
                    Installed = installed.Record,
                    Warnings = installed.Warnings,
                    KeptFiles = removed.KeptFiles,
                }, record);
            }
            catch (Exception exception)
            {
                // Not everything can be foreseen, e.g. a file locked meanwhile, and the player may cancel; either way the
                // player must not lose the release that worked.
                LogReplacementFailed(record.Game, exception.GetType().Name);
                (var restored, halted) = await TryRestoreAsync(job, record).ConfigureAwait(false);
                var cancelled = exception is OperationCanceledException && job.Token.IsCancellationRequested;
                var ended = cancelled ? job.Result(JobOutcome.Cancelled) : job.Result(JobOutcome.Failed, JobFailures.From(exception));
                return Removing(ended with
                {
                    RemovedPrevious = true,
                    RestoredPrevious = restored is not null,
                    Installed = restored,
                    // The release put back takes over what the uninstall left, so only a lost one leaves files for the player.
                    KeptFiles = restored is null ? removed.KeptFiles : [],
                }, record);
            }
        }
        finally
        {
            // An exit that does not wait for the jobs leaves putting the previous release back to the next start.
            if (!halted)
            {
                markers.Remove(record.Id);
            }
        }
    }

    // Ends as the replacement the stop cut short would have ended after a failure, with the previous release back or lost;
    // putting it back counts as done, which also clears the loss that an exit cutting the job short may have reported.
    private async Task<JobResult> RestoreAsync(JobContext job, ReplacementMarker marker)
    {
        var (restored, halted) = await TryRestoreAsync(job, marker.Previous).ConfigureAwait(false);
        if (!halted)
        {
            markers.Remove(marker.Previous.Id);
        }

        return Removing((restored is null ? job.Result(JobOutcome.Cancelled) : job.Succeeded()) with
        {
            RemovedPrevious = true,
            RestoredPrevious = restored is not null,
            Installed = restored,
        }, marker.Previous);
    }

    private async Task<JobResult> MoveBackupsAsync(JobContext job, MoveBackupsJobRequest request)
    {
        job.Enter(JobStage.MovingBackups);
        var moved = await engine.MoveBackupsAsync(request.Record.Id, request.Destination, job.InstallProgress, job.Token)
            .ConfigureAwait(false);
        return job.Succeeded() with { Installed = moved };
    }

    // The result has no Installed when the install's files are not in the game's new folder.
    private async Task<JobResult> FollowMoveAsync(JobContext job, InstallRecord record)
    {
        var game = await WaitUntilSafeAsync(job, canDefer: true, job.Token).ConfigureAwait(false);
        job.Enter(JobStage.Verifying);
        var adopted = await engine.AdoptMovedAsync(record.Id, game, job.InstallProgress, job.Token).ConfigureAwait(false);
        return job.Succeeded() with { Installed = adopted };
    }

    // Returns the game as a fresh look describes it. With canDefer, an automatic job that has changed nothing yet ends
    // instead of waiting, possibly for hours, for a game that is in use.
    private async Task<InstalledGame> WaitUntilSafeAsync(JobContext job, bool canDefer, CancellationToken cancellationToken)
    {
        var skewLogged = false;
        while (true)
        {
            using var changed = new LibraryChangeSignal(library);
            var probe = await library.ProbeAsync(job.Game, cancellationToken).ConfigureAwait(false);
            var verdict = SafetyGate.Check(probe, job.Kind, time.GetUtcNow());
            if (verdict.ClockSkewIgnored && !skewLogged)
            {
                skewLogged = true;
                LogClockSkew(job.Game);
            }

            if (verdict.Status == GateStatus.Ready)
            {
                job.Resume();
                return probe.Game!;
            }

            if (verdict.Status == GateStatus.Fail)
            {
                throw new JobFailedException(verdict.Failure!);
            }

            var reason = verdict.WaitReason!.Value;
            if (canDefer && reason is JobWaitReason.GameRunning or JobWaitReason.StoreBusy)
            {
                throw new JobDeferredException(reason, verdict.Processes);
            }

            job.Wait(reason, [.. verdict.Processes.Select(process => process.Name).Distinct(StringComparer.OrdinalIgnoreCase)]);
            await (reason switch
            {
                JobWaitReason.GameRunning when verdict.Processes.Count > 0 =>
                    runningGames.WaitForExitAsync(verdict.Processes, cancellationToken),
                JobWaitReason.QuietPeriod =>
                    time.WaitForSignalAsync(_ => changed.Task, verdict.WaitUntil!.Value - time.GetUtcNow(), cancellationToken),
                _ => time.WaitForSignalAsync(_ => changed.Task, StoreBusyRecheck, cancellationToken),
            }).ConfigureAwait(false);
        }
    }

    // A game not detected where the operation works has nothing to wait for.
    private async Task<T> WhenSafeAsync<T>(JobContext job, bool detected, bool canDefer, Func<InstalledGame?, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var game = detected ? await WaitUntilSafeAsync(job, canDefer, cancellationToken).ConfigureAwait(false) : null;
            try
            {
                return await operation(game).ConfigureAwait(false);
            }
            catch (InstallBlockedException blocked) when (detected && SafetyGate.IsOnlyInUse(blocked.Issues))
            {
                // The game started, or the store began working on it, between the job's look and the engine's own.
                LogInUse(job.Game);
                await Task.Delay(InUseRetryDelay, time, cancellationToken).ConfigureAwait(false);
            }
            catch (StepsPendingException pending)
            {
                // The game is unchanged and may be played meanwhile, so the operation looks at it anew afterwards.
                await steps.MakeAsync(job, pending, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Returns the install the new one replaces; null when it goes next to the others.
    private async Task<InstallRecord?> AdmitAsync(JobContext job, InstalledGame game, Guid? project)
    {
        var admission = InstallAdmission.For(policy, game, await engine.LoadRecordsAsync(job.Token).ConfigureAwait(false), project);
        return admission.Refusal is { } refusal ? throw new JobFailedException(new JobFailure(refusal)) : admission.Replaces;
    }

    // A game another app manages would refuse the package, so it is not downloaded, and counted, in vain.
    private async Task EnsureNoOtherAppAsync(InstalledGame game, CancellationToken cancellationToken)
    {
        if (await engine.FindOtherAppsAsync(game.InstallDirectory, cancellationToken).ConfigureAwait(false) is { Count: > 0 } others)
        {
            throw new InstallBlockedException(others);
        }
    }

    // The record is the install the job replaces, whose add-ons and choices the plan keeps. It alone vouches for the kept download
    // of a file a planned one replaces: on another copy of the game that file would fail or land in another layout.
    private async Task<PreparedPackage> PrepareAsync(JobContext job, InstalledGame game, ProjectLocator project, InstallRecord? record)
    {
        IReadOnlyList<InstalledPart> installed = record is null ? [] : PartsOf(record);
        for (var attempt = 1; ; attempt++)
        {
            var (detail, selection, plan) = await PlanAsync(job, game, project, record).ConfigureAwait(false);
            var release = selection.Release!;
            var files = plan.Parts.Select(part => part.File).ToList();
            // After a repair the record names the replacing file itself, with the download it came from. A part without a rule of
            // a file that has one by now came from the file's derived archive, an earlier app's, so the file's id names two kinds of bytes.
            var held = files.Select(file => installed.FirstOrDefault(part => (Guid.TryParse(part.ReleaseFileId, out var id)
                && (file.Replaces.Contains(id) || (id == file.Uuid && part.Folders is null && file.Layout is not null)))
                || (part.KeptDownload is { } kept && file.Replaces.Contains(kept)))).ToList();
            var locator = new ReleaseLocator(detail.Team.Slug, detail.Slug, release.Uuid);
            foreach (var file in files)
            {
                job.Protect(file.Uuid);
                if (file.CopiedFrom is { } original)
                {
                    job.Protect(original);
                }
            }

            job.PackageFileIds = [.. files.Select(file => file.Uuid)];
            job.ReleaseId = release.Uuid;
            IReadOnlyList<DownloadedPackage> downloaded;
            try
            {
                // Only a backend that says which add-ons a release has gives a release's files in one request.
                downloaded = await DownloadAsync(job, new ReleaseDownload(locator, [.. files.Select((file, index) =>
                    PackageRequest.For(new ReleaseFileLocator(locator.TeamSlug, locator.ProjectSlug, release.Uuid, file.Uuid), file) with
                    {
                        HeldDownload = held[index]?.KeptDownload,
                        HeldIsSharedObject = held[index]?.Folders is not null,
                    })],
                    ResolveTogether: release.Features is not null)).ConfigureAwait(false);
            }
            catch (CatalogueException exception) when (exception.Reason == CatalogueErrorReason.InvalidSelection && attempt == 1)
            {
                // Nothing was counted; a file was most likely replaced since the page was read, so it is read and planned again.
                LogSelectionRefused(job.Game);
                continue;
            }

            job.PackageFileIds = [.. files.Select((file, index) => downloaded[index].CopyOf ?? file.Uuid)];
            var source = new InstallSource
            {
                ProjectId = detail.Uuid.ToString("D"),
                ProjectSlug = detail.Slug,
                ProjectName = detail.Name,
                GameSlug = detail.Game.Slug,
                GameName = detail.Game.Name,
                TeamSlug = detail.Team.Slug,
                TeamName = detail.Team.Name,
                ReleaseId = release.Uuid.ToString("D"),
                ReleaseLabel = release.NameRaw.Length > 0 ? release.NameRaw : null,
                ReleaseVersion = release.Version > 0 ? release.Version : null,
                ReleasePublishedAt = release.FirstPublishedAt,
                ReleaseFileId = files[0].Uuid.ToString("D"),
                VariantName = plan.Variant,
                HadVariantChoice = selection.IsLegacy && selection.Features.Count > 1,
                CoverUrl = CoverOf(detail),
            };
            var launchOptions = InstalledLaunchOptions.From(selection.LaunchOptions);
            return new PreparedPackage([.. plan.Parts.Select((part, index) => new InstallPart(downloaded[index].Path)
            {
                IsOptional = part.IsOptional,
                FeatureKey = part.FeatureKey,
                FeatureName = part.FeatureName,
                ReleaseFileId = part.File.Uuid.ToString("D"),
                CachedFileId = downloaded[index].CopyOf?.ToString("D"),
                // A kept download keeps its own layout; old bytes never take the new file's rule.
                Folders = held[index] is { } kept && kept.KeptDownload == downloaded[index].CopyOf ? kept.Folders : part.File.Layout?.Folders,
            })], release.Uuid, source, launchOptions)
            {
                NotConfirmedOnSite = ProjectOffer.IsUnconfirmed(detail.StorefrontLinks, selection.Links, detail.IsOutdated),
            };
        }
    }

    // The packages to install, the base's first, from the project's page as the site has it now and the player's choices.
    private async Task<(ProjectPage Page, ReleaseSelection Selection, ReleasePlan Plan)> PlanAsync(JobContext job, InstalledGame game,
        ProjectLocator project, InstallRecord? record)
    {
        job.Enter(JobStage.Preparing);
        // The release and file ids must be the site's current ones.
        var page = await catalogue.GetProjectPageAsync(project, PageFreshness.Fresh, job.Token).ConfigureAwait(false);
        if (page is null or { IsGone: true })
        {
            throw new JobFailedException(new JobFailure(JobFailureReason.ProjectNotFound));
        }

        var detail = page.Page;
        // The player chose an install already there, so it keeps its updates, repairs and add-ons whatever the project's status.
        if (job.Request is InstallJobRequest && detail.Status is not { IsCompleted: true })
        {
            throw new JobFailedException(new JobFailure(JobFailureReason.ProjectNotCompleted));
        }

        var selection = ReleaseSelector.Select(detail, game.Key, game.Platform);
        if (selection.Release is null)
        {
            throw new JobFailedException(new JobFailure(JobFailureReason.ReleaseUnavailable));
        }

        // An add-on the site added since the state was made follows its author's default and is remembered nowhere.
        var choices = InstallChoices.For(settings.Current.GetGame(game.Key), detail.Uuid, record, game.BuildId,
            retriesSteps: job.Origin == JobOrigin.User) with { CannotMakeFiles = !steps.IsAvailable };
        var plan = selection.Plan(choices) ?? throw new JobFailedException(selection.IsInstallable
            ? JobFailures.OfStep(new StepFailure(StepProblem.SandboxMissing, ""))
            : new JobFailure(JobFailureReason.NoPackage) { Unavailability = selection.Unavailable });
        // The automation never removes the player's add-on or variant, nor gives an install from before add-ons any, so
        // what only the player may do fails before anything is downloaded, and counted.
        if (job.Origin == JobOrigin.Automatic && record is not null && InstallChoices.InstalledReleaseOf(record) is { } installed
            && ReleaseUpdates.Check(installed, selection, choices).WaitsForPlayer)
        {
            throw new JobFailedException(new JobFailure(JobFailureReason.NoPackage));
        }

        return (detail, selection, plan);
    }

    private async Task<IReadOnlyList<DownloadedPackage>> DownloadAsync(JobContext job, ReleaseDownload download)
    {
        // Kept packages are handed out without waiting for another game's download.
        var kept = new List<DownloadedPackage>();
        foreach (var file in download.Files)
        {
            if (await downloader.FindCachedAsync(file, job.Token).ConfigureAwait(false) is not { } cached)
            {
                break;
            }

            kept.Add(cached);
        }

        if (kept.Count == download.Files.Count)
        {
            return kept;
        }

        // Held for the whole set, so its files arrive one after another under one bar.
        if (!await downloadSlot.WaitAsync(0, job.Token).ConfigureAwait(false))
        {
            job.Wait(JobWaitReason.Download, []);
            await downloadSlot.WaitAsync(job.Token).ConfigureAwait(false);
        }

        try
        {
            job.Enter(JobStage.Downloading);
            return await downloader.DownloadReleaseAsync(download, job.DownloadProgress, job.Token).ConfigureAwait(false);
        }
        finally
        {
            downloadSlot.Release();
        }
    }

    // Only a package the job planned asks the player about another version of the game: a test, a release put back and the
    // install of a replacement whose prediction was asked about go ahead.
    private Task<InstallResult> InstallPackageAsync(JobContext job, IReadOnlyList<InstallPart> parts, InstallSource? source,
        InstalledLaunchOptions? launchOptions, bool isTest, CancellationToken cancellationToken, Guid? restores = null,
        PreparedPackage? confirming = null, InstallRecord? previous = null)
    {
        job.Enter(JobStage.Checking);
        return WhenSafeAsync(job, detected: true, canDefer: false,
            game => engine.InstallAsync(new InstallRequest(game!, parts, BackupChoice.From(settings.Current), source, isTest)
            {
                Restores = restores,
                LaunchOptions = launchOptions,
                NotConfirmedOnSite = confirming?.NotConfirmedOnSite ?? false,
                AsksAboutOtherVersion = confirming is not null && !AcceptsOtherVersion(job, game!, confirming.ReleaseId),
                StepFailures = job.Steps.Failures,
                LeftOutBefore = previous is { LeftOutFeatures: { } leftOut } && previous.GameBuildId == game!.BuildId
                    && previous.Source?.ReleaseId == source?.ReleaseId
                        ? [.. leftOut.Where(feature => parts.All(part => part.FeatureKey != feature.Key))]
                        : [],
            }, job.InstallProgress, cancellationToken),
            cancellationToken);
    }

    // The automation goes ahead as it always has, since every update of a game changes its build, and says so afterwards; the
    // player confirms once per release and build.
    private bool AcceptsOtherVersion(JobContext job, InstalledGame game, Guid release)
    {
        var version = new AcceptedVersion(release, game.BuildId);
        if (job.Origin == JobOrigin.Automatic || settings.Current.GetGame(game.Key).AcceptedVersion == version)
        {
            return true;
        }

        if (!job.Request.AcceptsOtherVersion)
        {
            return false;
        }

        settings.Update(current => current.WithGame(game.Key, preferences => preferences with { AcceptedVersion = version }));
        return true;
    }

    // Uninstalling a release that the new packages cannot replace would leave the player with none.
    private async Task<PreflightReport> EnsureReplaceableAsync(JobContext job, InstallRecord record, PreparedPackage package,
        InstalledGame game)
    {
        var request = new InstallRequest(game, package.Parts, BackupChoice.From(settings.Current), package.Source) { StepFailures = job.Steps.Failures };
        var report = await engine.PredictReplacementAsync(record.Id, request, job.InstallProgress, job.Token).ConfigureAwait(false);
        if (report.CanProceed)
        {
            if (UnconfirmedVersionIssue.Of(report.Warnings, package.NotConfirmedOnSite) is { } unconfirmed
                && !AcceptsOtherVersion(job, game, package.ReleaseId))
            {
                throw new InstallBlockedException([unconfirmed]) { Warnings = report.Warnings };
            }

            // An automatic update must not cost the player an add-on, so a new release whose add-on no longer fits waits for
            // the player, who may update without it.
            var installed = InstallChoices.FeaturesOf(record).Select(feature => feature.Key).ToHashSet(StringComparer.Ordinal);
            if (job is { Kind: JobKind.Update, Origin: JobOrigin.Automatic }
                && report.LeftOut.FirstOrDefault(part => part.Part.FeatureKey is { } key && installed.Contains(key)) is { } lost)
            {
                throw new JobFailedException(lost.Step is null ? new JobFailure(JobFailureReason.NewReleaseIncompatible)
                    : JobFailures.OfStep(job.Steps.Failures[lost.Part.PackagePath]));
            }

            return report.PendingSteps.Count == 0 ? report : throw new StepsPendingException(request, report.PendingSteps);
        }

        if (SafetyGate.IsOnlyInUse(report.Issues))
        {
            throw new InstallBlockedException(report.Issues);
        }

        var failure = JobFailures.FromIssues(report.Issues, report.Warnings);
        var isNewRelease = record.Source?.ReleaseUuid != package.ReleaseId;
        throw new JobFailedException(failure.Reason switch
        {
            JobFailureReason.UnsupportedGameVersion when isNewRelease => failure with { Reason = JobFailureReason.NewReleaseIncompatible },
            // The store's check of the files would not help: the uninstall holds them back again from what they then hold.
            JobFailureReason.KeptFilesPending when report.Issues.OfType<KeptFileIssue>().Any(issue => issue.RecordId == record.Id) =>
                failure with { Reason = JobFailureReason.KeptFilesBlockReplacement },
            _ => failure,
        });
    }

    // The player's cancel does not stop this, since a job cancelled half-way must still end with the release it started
    // from; only an exit without waiting for jobs does, which Halted tells.
    private async Task<(InstallRecord? Restored, bool Halted)> TryRestoreAsync(JobContext job, InstallRecord record)
    {
        var parts = PartsOf(record);
        if (record.Source is not { TeamSlug: { } team, ProjectSlug: { } project, ReleaseUuid: { } release } source || parts.Count == 0
            || parts.Any(part => !Guid.TryParse(part.ReleaseFileId, out _)))
        {
            return (null, false);
        }

        job.Enter(JobStage.RestoringPrevious);
        var listed = source.ProjectUuid is { } projectId ? catalogue.Current.Index.FindProject(projectId) : null;
        try
        {
            var restoring = new List<InstallPart>();
            foreach (var part in parts)
            {
                var locator = new ReleaseFileLocator(listed?.Team.Slug ?? team, listed?.ProjectSlug ?? project, release,
                    Guid.Parse(part.ReleaseFileId!));
                var path = await FindPreviousPackageAsync(locator, Guid.TryParse(part.CachedFileId, out var cached) ? cached : (Guid?)null,
                    part.Package.Kind, sharedObject: part.Folders is not null).ConfigureAwait(false);
                // The install that worked before should work again; an add-on that no longer does still lets the rest come back.
                restoring.Add(new InstallPart(path)
                {
                    IsOptional = part.FeatureKey is not null,
                    FeatureKey = part.FeatureKey,
                    FeatureName = part.FeatureName,
                    ReleaseFileId = part.ReleaseFileId,
                    CachedFileId = part.CachedFileId,
                    Folders = part.Folders,
                });
            }

            var restored = await InstallPackageAsync(job, restoring, source, record.LaunchOptions, isTest: false, halting, restores: record.Id,
                previous: record).ConfigureAwait(false);
            LogRestored(record.Game);
            return (restored.Record, false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !halting.IsCancellationRequested)
        {
            LogRestoreFailed(record.Game, exception);
            return (null, false);
        }
        catch (OperationCanceledException)
        {
            return (null, true);
        }
    }

    // The install is gone, and the launch options the app added for it that the install in its place does not keep go too.
    private static JobResult Removing(JobResult result, InstallRecord removed) => result with
    {
        RemovedRecord = removed.Id,
        RemovedLaunchOptions = InstalledLaunchOptions.TakenBack(removed.LaunchOptions, result.Installed?.LaunchOptions),
    };

    // A record from before installs had parts names its one package by the source's file.
    private static IReadOnlyList<InstalledPart> PartsOf(InstallRecord record) =>
        record.Parts ?? (record.Source?.ReleaseFileId is { } single ? [new InstalledPart(record.Package, ReleaseFileId: single)] : []);

    // The package of an install is kept for exactly this, so a download here is rare; it still has to stay bounded. A copy of
    // another release's file was taken from that file's download, which is kept under its own id. A part with a rule came from
    // a shared object, and one without never takes one, whose bytes would land as they are written.
    private async Task<string> FindPreviousPackageAsync(ReleaseFileLocator locator, Guid? cachedAs, PackageKind kind, bool sharedObject)
    {
        var request = new PackageRequest(locator, kind == PackageKind.Manifest ? PackageFormat.Manifest : PackageFormat.Zip, null)
        {
            HeldDownload = cachedAs ?? locator.FileUuid,
            HeldIsSharedObject = sharedObject,
            IsSharedObject = sharedObject,
        };
        return (await downloader.DownloadAsync(request, null, halting).ConfigureAwait(false)).Path;
    }

    private static Uri? CoverOf(ProjectPage page) =>
        Uri.TryCreate(page.CoverImage.Length > 0 ? page.CoverImage : page.Game.Cover, UriKind.Absolute, out var cover)
        && cover.Scheme == Uri.UriSchemeHttps
            ? cover
            : null;

    [LoggerMessage(Level = LogLevel.Information, Message = "The folder of an install on {Game} is gone for good, so the install was forgotten")]
    private partial void LogForgotten(GameKey game);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Replacing the install on {Game} failed ({Error}); putting the previous release back")]
    private partial void LogReplacementFailed(GameKey game, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "The previous release of {Game} was put back")]
    private partial void LogRestored(GameKey game);

    [LoggerMessage(Level = LogLevel.Error, Message = "The previous release of {Game} could not be put back")]
    private partial void LogRestoreFailed(GameKey game, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The store's last change to {Game} lies far in the future; the quiet period is skipped")]
    private partial void LogClockSkew(GameKey game);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "The site refused the files of the release for {Game} asked for together; reading the release again")]
    private partial void LogSelectionRefused(GameKey game);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game} came into use right before it was to change; waiting again")]
    private partial void LogInUse(GameKey game);
}

/// <summary>Completes on the library's next change, e.g. when the store finished what the job waits for.</summary>
internal sealed class LibraryChangeSignal : IDisposable
{
    private readonly ILibraryService _library;
    private readonly TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Starts listening for the library's next change.</summary>
    /// <param name="library">The library to listen to.</param>
    public LibraryChangeSignal(ILibraryService library)
    {
        _library = library;
        _library.Changed += OnChanged;
    }

    public Task Task => _changed.Task;

    public void Dispose() => _library.Changed -= OnChanged;

    private void OnChanged(object? sender, LibrarySnapshot snapshot) => _changed.TrySetResult();
}
