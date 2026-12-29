using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;

namespace JustModIt.Manager.Core.Jobs;

public enum JobFailureReason
{
    /// <summary>Another job for the same game is queued or running.</summary>
    AlreadyRunning,

    GameNotDetected,

    /// <summary>The store reports the game broken, offline or waiting for an update; see <see cref="JobFailure.GameState"/>.</summary>
    GameNotReady,

    GameRunning,

    GameFolderMissing,

    /// <summary>Another install, uninstall or recovery works on the same game folder, possibly in another copy of the app.</summary>
    GameBusy,

    /// <summary>Files are held open by <see cref="JobFailure.Processes"/>.</summary>
    FilesLocked,

    /// <summary>The user may not change <see cref="JobFailure.Files"/>, e.g. a game under Program Files.</summary>
    PermissionRequired,

    NotEnoughSpace,

    /// <summary>The package names the games it was made for in the game's own store, and this one is not among them.</summary>
    OtherGame,

    /// <summary>The game's files are not the version the package was made for; see <see cref="JobFailure.Mismatches"/>.</summary>
    UnsupportedGameVersion,

    /// <summary>
    /// The package fits the files it changes but was made for another version of the game, which the player has to confirm;
    /// see <see cref="JobFailure.Unconfirmed"/>.
    /// </summary>
    OtherVersionUnconfirmed,

    /// <summary>
    /// The game holds entries whose names differ only in letter case on paths of the package (<see cref="JobFailure.Files"/>),
    /// so it is not clear which one the game reads.
    /// </summary>
    GameCaseTwins,

    /// <summary>The project's new release was made for another version of the game, so the installed one was kept.</summary>
    NewReleaseIncompatible,

    /// <summary>The game's files already have the package's content, e.g. from a manual install.</summary>
    AlreadyApplied,

    /// <summary>Another project's install owns files this one would change.</summary>
    ConflictingInstall,

    /// <summary>
    /// Files an earlier uninstall left as the package's software changed them still hold what it left (<see cref="JobFailure.Files"/>),
    /// so the store's check of the game's files comes first.
    /// </summary>
    KeptFilesPending,

    /// <summary>
    /// The install's own uninstall would leave files as the package's software changed them (<see cref="JobFailure.Files"/>),
    /// and what takes its place writes them, so only uninstalling, the store's check of the game's files and installing again
    /// get past it.
    /// </summary>
    KeptFilesBlockReplacement,

    /// <summary>
    /// Another project is installed on the game, and this one may neither join it, by the app's rule, nor take its place:
    /// a test install never does, and only the player swaps projects.
    /// </summary>
    OtherProjectInstalled,

    /// <summary>
    /// Another app, or another build of this one, manages the game's files (<see cref="JobFailure.OtherApp"/>, whose folder
    /// is <see cref="JobFailure.Location"/>); once it has uninstalled, the game is free.
    /// </summary>
    ManagedByOtherApp,

    /// <summary>An interrupted operation on this game could not be finished or undone yet.</summary>
    RecoveryPending,

    /// <summary>The install is gone, e.g. it was uninstalled meanwhile.</summary>
    InstallNotFound,

    /// <summary>The install's record cannot be read, e.g. it was written by a newer version of the app.</summary>
    UnreadableInstall,

    /// <summary>The folder holding the originals cannot be reached, e.g. on a disconnected drive; see <see cref="JobFailure.Location"/>.</summary>
    BackupFolderUnavailable,

    /// <summary>
    /// Files the job would have to put back hold no original any more (<see cref="JobFailure.Files"/>), since their copies
    /// were deleted; checking or reinstalling the game's files in the store brings the originals back.
    /// </summary>
    OriginalsMissing,

    ProjectNotFound,

    /// <summary>The project is not completed, so it is not installed anew; an install already there keeps its updates.</summary>
    ProjectNotCompleted,

    /// <summary>The site no longer offers the release for download, e.g. because staff hid it.</summary>
    ReleaseUnavailable,

    /// <summary>Nothing in the release fits the game's store and system; see <see cref="JobFailure.Unavailability"/>.</summary>
    NoPackage,

    Offline,

    ServerError,

    DownloadCorrupt,

    InvalidPackage,

    /// <summary>The package was made for a newer version of the app.</summary>
    AppUpdateRequired,

    /// <summary>
    /// A custom step of the package failed, or gave another file than the one the authors checked, as it would again on the
    /// same build of the game; see <see cref="JobFailure.Step"/>.
    /// </summary>
    StepFailed,

    /// <summary>
    /// This computer could not run a custom step of the package, which another try may get past; see <see cref="JobFailure.Step"/>.
    /// </summary>
    StepNotRun,

    /// <summary>The operation failed part-way and every change was undone.</summary>
    InstallFailed,

    /// <summary>The operation failed part-way and some changes could not be undone yet; recovery tries again at the next start.</summary>
    RollbackIncomplete,

    AccessDenied,

    DiskError,

    Unexpected,
}

/// <summary>How a game file differs from what a package was made for, in the order the player hears of them.</summary>
public enum FileMismatch
{
    /// <summary>The game lacks a file the package patches or renames.</summary>
    Missing,

    /// <summary>A folder stands where the package needs a file, or a file where it needs a folder.</summary>
    Layout,

    /// <summary>The file holds other content than the original the package's patch was made from.</summary>
    OtherContent,
}

/// <summary>A game file that does not fit a package.</summary>
/// <param name="Path">The game-relative path.</param>
/// <param name="Kind">How it differs.</param>
public sealed record MismatchedFile(string Path, FileMismatch Kind);

/// <summary>Why a job failed, with the details the app needs to tell the player.</summary>
/// <param name="Reason">What went wrong; the other properties carry the details that apply to it.</param>
public sealed record JobFailure(JobFailureReason Reason)
{
    /// <summary>Game-relative paths of the files concerned.</summary>
    public ValueList<string> Files { get; init; }

    /// <summary>The game's files that do not fit the package, missing ones and other layouts first, each by path.</summary>
    public ValueList<MismatchedFile> Mismatches { get; init; }

    /// <summary>The build the package was made with, when it names another one than the game's.</summary>
    public string? PackageBuildId { get; init; }

    /// <summary>The game's build next to <see cref="PackageBuildId"/>; null when its store names none.</summary>
    public string? GameBuildId { get; init; }

    /// <summary>Why the player has to confirm the version, for <see cref="JobFailureReason.OtherVersionUnconfirmed"/>.</summary>
    public UnconfirmedVersion? Unconfirmed { get; init; }

    /// <summary>Running game processes, or the programs holding locked files, by name.</summary>
    public ValueList<string> Processes { get; init; }

    public GameInstallState? GameState { get; init; }

    public GameStateReason? StateReason { get; init; }

    public SelectionUnavailability? Unavailability { get; init; }

    public CatalogueErrorReason? CatalogueError { get; init; }

    public long? RequiredBytes { get; init; }

    public long? AvailableBytes { get; init; }

    /// <summary>
    /// A full path: the folder whose volume lacks space, the backup folder that is not there, or another app's folder.
    /// </summary>
    public string? Location { get; init; }

    /// <summary>The app that manages the game's files, as it names itself in its folder.</summary>
    public string? OtherApp { get; init; }

    /// <summary>
    /// The custom step that gave no file, for <see cref="JobFailureReason.StepFailed"/> and <see cref="JobFailureReason.StepNotRun"/>.
    /// </summary>
    public StepFailure? Step { get; init; }
}
