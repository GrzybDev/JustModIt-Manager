using JustModIt.Manager.Agent.Diagnostics;
using JustModIt.Manager.Agent.Lifetime;
using JustModIt.Manager.Agent.Shell;
using JustModIt.Manager.Agent.Steam;
using JustModIt.Manager.Agent.Storage;
using JustModIt.Manager.Agent.Updates;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Settings;
using JustModIt.Manager.Core.State;
using JustModIt.Manager.Core.Steam;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Protocol.Transport;
using JustModIt.Manager.Protocol.Views;

namespace JustModIt.Manager.Agent.Ipc;

/// <summary>
/// Carries out the window's commands; jobs are only started here, and how they go reaches the window with the state.
/// </summary>
/// <param name="coordinator">The engine's state, to find games and installs.</param>
/// <param name="jobs">Starts and cancels jobs.</param>
/// <param name="engine">Removes leftover backups.</param>
/// <param name="settings">Takes the player's settings and choices.</param>
/// <param name="library">The detected games and the library folders the player added.</param>
/// <param name="volumes">Tells the drives apart, to check a backup folder.</param>
/// <param name="fileSystem">Finds a game's program.</param>
/// <param name="checks">Runs a check the player asks for.</param>
/// <param name="updates">Restarts into a ready update.</param>
/// <param name="status">Tells whether an update is ready, and forgets how the previous run ended once the window told the player.</param>
/// <param name="lifetime">Exits the app.</param>
/// <param name="shell">Opens folders and links and starts programs.</param>
/// <param name="steam">Starts Steam's games through Steam.</param>
/// <param name="options">The app's folders, the logs among them, the folder it is installed in and its last unclean exit.</param>
/// <param name="storage">Clears the app's cache.</param>
/// <param name="modules">Fetches the app's own modules for the package creator.</param>
/// <param name="time">Dates the player's confirmation of being an adult.</param>
/// <param name="steamUi">Starts Steam again; null where the app has no way into Steam's interface.</param>
/// <param name="uninstaller">Uninstalls the app itself; null where the system uninstalls it instead.</param>
/// <param name="steamShortcut">Adds the app to Steam's library; null where the app offers no shortcut there.</param>
internal sealed class AgentCommands(
    StateCoordinator coordinator,
    JobRunner jobs,
    IInstallEngine engine,
    ISettingsService settings,
    ILibraryService library,
    IVolumes volumes,
    IFileSystem fileSystem,
    Checks checks,
    UpdateService updates,
    AgentStatus status,
    AgentLifetime lifetime,
    IDesktopShell shell,
    ISteamClient steam,
    AgentOptions options,
    AppStorage storage,
    ModuleSource modules,
    TimeProvider time,
    ISteamUi? steamUi = null,
    AppUninstaller? uninstaller = null,
    SteamShortcutService? steamShortcut = null)
{
    /// <summary>Carries out one of the window's commands.</summary>
    /// <param name="request">A command, as opposed to a query.</param>
    /// <param name="cancellationToken">Cancelled when the window's connection closes.</param>
    /// <returns>The answer's payload; null for an empty answer.</returns>
    public async ValueTask<Message?> HandleAsync(Message request, CancellationToken cancellationToken) => request switch
    {
        InstallProject install => Start(Install(install) with { AcceptsOtherVersion = install.AcceptOtherVersion }),
        UpdateProject update => Start(new UpdateJobRequest(FindInstall(update.Install).Record) { AcceptsOtherVersion = update.AcceptOtherVersion }),
        RepairProject repair => Start(new RepairJobRequest(FindInstall(repair.Install).Record) { AcceptsOtherVersion = repair.AcceptOtherVersion }),
        UninstallProject uninstall => Start(new UninstallJobRequest(FindInstall(uninstall.Install).Record)),
        ReapplyLaunchOptions reapply => Done(() => coordinator.ReapplyLaunchOptions(FindInstall(reapply.Install).Record.Id)),
        TestInstallPackage test => Start(TestInstall(test)),
        MoveBackups => Done(() => coordinator.MoveBackups(BackupChoice.From(settings.Current))),
        StopMovingBackups => Done(coordinator.StopMovingBackups),
        UninstallEverything => Done(coordinator.UninstallEverything),
        ClearCache => await ClearCacheAsync(cancellationToken).ConfigureAwait(false),
        UninstallApp => StartUninstall(),
        AddToSteam => await AddToSteamAsync(cancellationToken).ConfigureAwait(false),
        RemoveLeftoverBackups remove => await RemoveLeftoverBackupsAsync(remove.RecordIds, cancellationToken).ConfigureAwait(false),
        CancelJob cancel => Done(() => jobs.Cancel(cancel.Job)),
        DismissFailure dismiss => Done(() => coordinator.DismissFailure(dismiss.Game, dismiss.Install)),
        OpenedGame opened => Done(() => coordinator.RequestVerification(opened.Game)),
        CheckNow => Done(() => _ = checks.CheckNowAsync()),
        ChangeSettings change => ChangeSettings(change.Settings),
        SetGameAutomation automation => Done(() => settings.Update(current => ChooseAutomation(current, automation))),
        // The player's choice stays even when it is what the texts do by themselves now, which a change of the settings may undo.
        SetAchievementTexts texts => Done(() => settings.Update(current => current.WithGame(texts.Game, preferences =>
            preferences with { AchievementTexts = texts.IsOn }))),
        RestartSteam => RestartSteamClient(),
        ChooseProject choose => Done(() => settings.Update(current =>
            current.WithGame(choose.Game, preferences => preferences with { ProjectId = choose.ProjectId }))),
        ChooseFeatures choose => Done(() => ChooseFeatures(choose)),
        ApplyFeatures apply => Start(ApplyFeatures(apply) with { AcceptsOtherVersion = apply.AcceptOtherVersion }),
        HideGame hide => Done(() => settings.Update(current =>
            current.WithGame(hide.Game, preferences => preferences with { IsHidden = hide.IsHidden }))),
        ConfirmAdultContent => Done(() => settings.Update(current => current.ConfirmAdultContent(time.GetUtcNow()))),
        RevealAdultPictures reveal => Done(() => settings.Update(current => current.RevealAdultPictures(reveal.Game))),
        ForgetRecentCreatorProjects forget => Done(() => settings.Update(current => current with
        {
            RecentCreatorProjects = current.RecentCreatorProjects.RemoveAll(path => forget.Paths.Contains(path, PathComparison.Comparer)),
        })),
        LaunchGame launch => Launch(library.Snapshot.Find(launch.Game)),
        OpenFolder open => new FolderToOpen(FolderOf(open)),
        AddLibraryFolder add => await AddLibraryFolderAsync(add.Path, cancellationToken).ConfigureAwait(false),
        RemoveLibraryFolder remove => Done(() => library.RemoveLibraryFolder(new LibraryFolder(StoreOf(remove.Store), remove.Path))),
        ValidateBackupFolder validate => CheckBackupFolder(validate.Folder) is { } problem
            ? new BackupFolderChecked(problem)
            : new BackupFolderChecked(AvailableBytes: volumes.GetAvailableBytes(validate.Folder)),
        DismissUncleanExit => Done(ForgetUncleanExit),
        SaveDiagnosticReport save => await SaveReportAsync(save.Path, cancellationToken).ConfigureAwait(false),
        PrepareModule prepare => await PrepareModuleAsync(prepare.Id, cancellationToken).ConfigureAwait(false),
        ApplyAppUpdate apply => RestartToUpdate(apply.KeepWindow),
        ExitApp exit => Done(() => _ = lifetime.RequestExitAsync(exit.Mode)),
        _ => throw new RequestFailedException(ErrorCode.Unsupported),
    };

    private static Message? Done(Action action)
    {
        action();
        return null;
    }

    private static RequestFailedException Invalid(string detail) => new(ErrorCode.InvalidRequest, detail);

    private void ForgetUncleanExit()
    {
        status.ForgetUncleanExit();
        options.PreviousExit?.Forget();
    }

    private static StoreId StoreOf(string store) =>
        StoreId.TryParse(store, out var id) ? id : throw Invalid("The store is not a store id.");

    private static AppSettings ChooseAutomation(AppSettings current, SetGameAutomation automation)
    {
        if (automation.AutoInstall is { } install)
        {
            current = current.ChooseAutoInstall(automation.Game, install);
        }

        return automation.AutoUpdate is { } update ? current.ChooseAutoUpdate(automation.Game, update) : current;
    }

    private MyGame Find(GameKey game) => coordinator.Current.Find(game) ?? throw Invalid("The game is not among the player's games.");

    private InstalledGame Detected(GameKey game) => Find(game).Game ?? throw Invalid("No store reports the game.");

    private MyInstall FindInstall(Guid install) =>
        coordinator.Current.Games.Select(game => game.FindInstall(install)).OfType<MyInstall>().FirstOrDefault()
        ?? throw Invalid("The install is not among the player's games.");

    private ProjectOffer Offer(GameKey game, Guid project) =>
        Find(game).Projects.FirstOrDefault(offer => offer.Project.ProjectUuid == project)
        ?? throw Invalid("The project is not on offer for the game.");

    private InstallJobRequest Install(InstallProject request)
    {
        var game = Detected(request.Game);
        var offer = Offer(request.Game, request.ProjectId);
        if (request.Choices is { Count: > 0 } choices)
        {
            settings.Update(current => current.WithGame(request.Game, preferences =>
                Remember(preferences, offer.Selection, request.ProjectId, choices, [])));
        }

        return new InstallJobRequest(game.Key, game.Name, offer.Project.Locator);
    }

    private void ChooseFeatures(ChooseFeatures request)
    {
        var offer = Offer(request.Game, request.ProjectId);
        settings.Update(current => current.WithGame(request.Game, preferences =>
            Remember(preferences, offer.Selection, request.ProjectId, request.Choices, [])));
    }

    // The install is looked for among all the player's games, so a project no longer on offer, e.g. one whose team took it
    // back to work in progress, still changes its add-ons. Its pending update or repair takes the change, each worded as
    // itself, so there is never a second job for one change.
    private ReinstallJobRequest ApplyFeatures(ApplyFeatures request)
    {
        var install = FindInstall(request.Install);
        if (install is not { Project.Selection: var selection, Record.Source.ProjectUuid: { } project })
        {
            throw Invalid("The install's project is not in the catalogue.");
        }

        var record = install.Record;
        IReadOnlyCollection<string> installed = [.. InstallChoices.FeaturesOf(record).Select(feature => feature.Key),
            .. record.Source?.VariantName is { } variant ? [variant] : Array.Empty<string>()];
        settings.Update(current => current.WithGame(record.Game, preferences =>
            Remember(preferences, selection, project, request.Choices, installed)));
        return install.Status.State switch
        {
            MyGameState.UpdateAvailable => new UpdateJobRequest(record),
            MyGameState.NeedsRepair => new RepairJobRequest(record),
            _ => new ChangeFeaturesJobRequest(record),
        };
    }

    // A choice among the variants of a release from before add-ons replaces the one remembered before add-ons existed.
    private static GamePreferences Remember(GamePreferences preferences, ReleaseSelection selection, Guid project,
        IReadOnlyDictionary<string, bool?> changes, IReadOnlyCollection<string> installed)
    {
        var updated = preferences.WithFeatures(project, selection.Remember(preferences.FeaturesOf(project), changes, installed));
        return selection.IsLegacy && changes.Count > 0 ? updated with { VariantName = null } : updated;
    }

    // A package is made for a game no project is on offer for yet, which the player's games do not list.
    private TestInstallJobRequest TestInstall(TestInstallPackage request)
    {
        var game = library.Snapshot.Find(request.Game) ?? throw Invalid("No store reports the game.");
        return request.PackagePaths.Count > 0 && request.PackagePaths.All(Path.IsPathFullyQualified)
            ? new TestInstallJobRequest(game.Key, game.Name, request.PackagePaths)
            : throw Invalid("A package path is not fully qualified.");
    }

    private JobStarted Start(JobRequest request)
    {
        var handle = jobs.Start(request);
        // A refused job comes back finished, without any event the window would learn it from.
        if (handle.Completion is { IsCompletedSuccessfully: true, Result: var refused })
        {
            if (refused.Failure?.Reason == JobFailureReason.AlreadyRunning)
            {
                throw new RequestFailedException(ErrorCode.Failed, "The game already has a job.");
            }

            if (refused.Outcome == JobOutcome.Cancelled)
            {
                throw new RequestFailedException(ErrorCode.ShuttingDown, "The app is exiting and starts no new jobs.");
            }
        }

        return new JobStarted(handle.Job.Id);
    }

    private async Task<Message?> RemoveLeftoverBackupsAsync(IReadOnlyList<Guid> recordIds, CancellationToken cancellationToken)
    {
        foreach (var record in recordIds)
        {
            await engine.RemoveLeftoverBackupsAsync(record, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    // Installs keep their packages and the files made for them, so putting a release back after a failed update or repair
    // downloads and makes nothing.
    private async Task<Message?> ClearCacheAsync(CancellationToken cancellationToken)
    {
        var installed = coordinator.Current.Games.SelectMany(game => game.Installs).Select(install => install.Record).ToList();
        return await storage.ClearCacheAsync(installed.SelectMany(record => record.PackageFileIds).ToHashSet(),
            installed.SelectMany(record => record.StepResults ?? []).ToHashSet(), cancellationToken).ConfigureAwait(false)
            ? null
            : throw new RequestFailedException(ErrorCode.Failed, "A job is running.");
    }

    private async Task<Message?> AddToSteamAsync(CancellationToken cancellationToken)
    {
        await (steamShortcut ?? throw new RequestFailedException(ErrorCode.Unsupported)).AddAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    // The agent leaves once the app is gone, which cancels a running job, undoing what it did, and drops the uninstalls and
    // moves of backups that wait.
    private Message? StartUninstall()
    {
        if (uninstaller is null)
        {
            throw new RequestFailedException(ErrorCode.Unsupported);
        }

        if (jobs.IsBusy || coordinator.Current is { PendingUninstalls: > 0 } or { PendingBackupMoves: > 0 })
        {
            throw new RequestFailedException(ErrorCode.Failed, "A job is running.");
        }

        return uninstaller.Start() ? null : throw new RequestFailedException(ErrorCode.Failed, "The app is being uninstalled.");
    }

    private Message? ChangeSettings(SettingsView view)
    {
        var current = settings.Current;
        var choosesFolder = view.BackupLocation == BackupLocation.CustomFolder;
        if (choosesFolder && view.CustomBackupFolder is null)
        {
            throw Invalid("A custom backup location needs a folder.");
        }

        // A folder checked when it was picked may be gone by the time the player switches back to it.
        if (view.CustomBackupFolder is { } folder
            && (!string.Equals(folder, current.CustomBackupFolder, StringComparison.Ordinal)
                || (choosesFolder && current.BackupLocation != BackupLocation.CustomFolder)))
        {
            if (CheckBackupFolder(folder) is { } problem)
            {
                throw Invalid($"The backup folder is refused: {problem}.");
            }

            view = view with { CustomBackupFolder = PathCanonicalizer.Canonicalize(folder) };
        }

        var updated = settings.Update(view.ApplyTo);
        // The automation waited for the first-run setup; a check now fills the player's list and acts on their choices.
        if (!current.OnboardingCompleted && updated.OnboardingCompleted)
        {
            _ = checks.CheckNowAsync();
        }

        return null;
    }

    // Requests are answered on the thread pool, so the check's file system calls hold up no other request.
    private BackupFolderProblem? CheckBackupFolder(string folder)
    {
        var gameFolders = library.Snapshot.Games.Values.Select(game => game.InstallDirectory)
            .Concat(coordinator.Current.Games.SelectMany(game => game.Installs).Select(install => install.Record.InstallDirectory))
            .ToList();
        return BackupFolderPolicy.Check(folder, gameFolders, options.InstallDirectory, volumes);
    }

    private async Task<Message> AddLibraryFolderAsync(string path, CancellationToken cancellationToken)
    {
        var result = await library.AddLibraryFolderAsync(path, cancellationToken).ConfigureAwait(false);
        return new LibraryFolderAdded(result.Folder?.Store.Value, result.Folder?.Path, result.Rejection);
    }

    private string FolderOf(OpenFolder request)
    {
        if (request.Folder is AppFolder.Logs or AppFolder.Data)
        {
            var folder = request.Folder == AppFolder.Logs ? options.Locations.LogsDirectory : options.Locations.DataDirectory;
            Directory.CreateDirectory(folder);
            return folder;
        }

        if (request.Folder == AppFolder.InstallBackups)
        {
            var install = request.Install ?? throw Invalid("The folder belongs to an install, which is missing.");
            return FindInstall(install).Record.Backup.Directory;
        }

        var game = Find(request.Game ?? throw Invalid("The folder belongs to a game, which is missing."));
        return game.Game?.InstallDirectory ?? (game.Installs is [var first, ..] ? first.Record.InstallDirectory : null)
            ?? throw Invalid("The game has no such folder.");
    }

    private async Task<Message?> SaveReportAsync(string path, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw Invalid("The report's path is not fully qualified.");
        }

        try
        {
            await DiagnosticReport.WriteAsync(options.Locations.LogsDirectory, path, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new RequestFailedException(ErrorCode.Failed, "The report could not be written.");
        }
    }

    private async Task<Message> PrepareModuleAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            return new ModulePrepared(await modules.GetAsync(ModuleCatalogue.Newest(id), progress: null, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is CatalogueException or IOException or UnauthorizedAccessException)
        {
            return new ModulePrepared(Failure: JobFailures.From(exception).Reason);
        }
    }

    private Message? RestartSteamClient()
    {
        if (steamUi is null)
        {
            throw new RequestFailedException(ErrorCode.Unsupported);
        }

        var result = steamUi.RestartSteam();
        return result == SteamRestartResult.Restarting ? null : throw new RequestFailedException(ErrorCode.Failed, $"Steam was not restarted: {result}.");
    }

    // Answered before the window is asked to close, since closing ends the connection the answer would take.
    private Message? RestartToUpdate(bool keepWindow) => status.Update.State == AppUpdateState.Ready
        ? Done(() => _ = updates.RestartToUpdateAsync(keepWindow))
        : throw Invalid("No update is ready.");

    private Message? Open(string target) =>
        shell.Open(target) ? null : throw new RequestFailedException(ErrorCode.Failed, "The system could not open it.");

    private Message? Launch(InstalledGame? game) => game?.Launch switch
    {
        LaunchLink link when link.Uri.StartsWith("steam:", StringComparison.OrdinalIgnoreCase) => steam.Open(link.Uri)
            ? null
            : throw new RequestFailedException(ErrorCode.Failed, "Steam could not be asked to start it."),
        LaunchLink link => Open(link.Uri),
        LaunchProgram program => StartProgram(program.Resolve(fileSystem, game.InstallDirectory)
            ?? throw new RequestFailedException(ErrorCode.Failed, "The game's program is missing or leads out of its folder.")),
        _ => throw new RequestFailedException(ErrorCode.Unsupported),
    };

    private Message? StartProgram(ProgramStart program) =>
        shell.Start(program) ? null : throw new RequestFailedException(ErrorCode.Failed, "The system could not start it.");
}
