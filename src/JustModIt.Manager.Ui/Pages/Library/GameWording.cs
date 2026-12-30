using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Protocol.Views;
using JustModIt.Manager.Ui.Pages.Game;

namespace JustModIt.Manager.Ui.Pages.Library;

/// <summary>Words the player's games and their installs in the window's texts, from the typed states the agent sends.</summary>
internal static class GameWording
{
    /// <summary>Where what needs the player waits in Game Mode, whose Steam shows no system notifications.</summary>
    public static string NotificationsInGameMode =>
        Text.Format(Strings.Settings_NotificationsInGameMode, ("todo", Strings.Library_Todo), ("library", Strings.Shell_Library));

    public static string StoreName(StoreId store) => store.Value switch
    {
        "steam" => Strings.Library_StoreSteam,
        "gog" => Strings.Library_StoreGog,
        "epic" => Strings.Library_StoreEpic,
        _ => store.Value,
    };

    /// <summary>A release's version as the site names it, or its number; empty when neither says anything.</summary>
    public static string Version(string? label, int? number)
    {
        var version = label is { Length: > 0 } ? Formats.Version(label) : "";
        return version.Length > 0 ? version : number is > 0 ? Formats.Number(number.Value) : "";
    }

    public static string Version(ReleaseView? release) => release is null ? "" : Version(release.Name, release.Version);

    public static string Version(InstallView install) => Version(install.ReleaseLabel, install.ReleaseVersion);

    /// <summary>A short version label such as "v2"; empty for no version.</summary>
    public static string ShortVersion(string version) =>
        version.Length == 0 ? "" : Text.Format(Strings.Library_ShortVersion, ("version", version));

    /// <summary>What the store does with a game that is not ready, e.g. that it updates it.</summary>
    public static string GameState(GameInstallState state, GameStateReason reason, StoreId store) =>
        Text.Format(Strings.Library_GameState, ("state", state.ToString()), ("reason", reason.ToString()), ("store", StoreName(store)));

    /// <summary>The release's age and date, as the site tells when a release came out.</summary>
    public static string Released(ReleaseView release, TimeProvider clock) =>
        release.Date is { } date
            ? Text.Format(release.DateKind == ReleaseDateKind.Released ? Strings.Library_Released : Strings.Library_ReleaseChanged,
                ("age", Formats.CalendarAge(date, clock)), ("date", Formats.LongDate(date, clock.LocalTimeZone)))
            : "";

    /// <summary>Why a job failed, as one sentence.</summary>
    /// <param name="failure">The failure; null for a job that was cancelled.</param>
    /// <param name="store">The game's store.</param>
    /// <param name="game">The game's name.</param>
    /// <param name="volumes">The system's drives and shares, which name the drive of the failure's place.</param>
    public static string FailureReason(JobFailureView? failure, StoreId store, string game, IReadOnlyList<NamedVolume> volumes)
    {
        if (failure is null)
        {
            return Strings.GamePage_FailureCancelled;
        }

        if (failure.Step is { } step)
        {
            return step.Problem == StepProblem.SandboxMissing ? Strings.GamePage_StepsUnavailable
                : Text.Format(Strings.GamePage_StepFailure, ("problem", step.Problem.ToString()), ("file", step.File));
        }

        var drive = Drive(failure.Location ?? "", volumes);
        var state = failure.GameState is { } gameState ? GameState(gameState, failure.StateReason ?? GameStateReason.None, store) : "";
        return Text.Format(Strings.GamePage_FailureReason,
            ("reason", failure.Reason.ToString()),
            ("store", StoreName(store)),
            ("storeId", store.Value),
            ("game", game),
            ("state", state),
            ("processes", string.Join(", ", failure.Processes)),
            ("file", failure.Files.Count > 0 ? failure.Files[0] : ""),
            ("files", failure.Files.Count),
            ("volume", failure.Location is null ? "none" : drive.Kind),
            ("drive", drive.Name),
            ("known", failure.RequiredBytes is null ? "false" : "true"),
            ("location", failure.Location ?? ""),
            ("required", failure.RequiredBytes is { } required ? Formats.FileSize(required) : ""),
            ("available", failure.AvailableBytes is { } available ? Formats.FileSize(available) : ""),
            ("app", failure.OtherApp ?? ""),
            ("unavailability", failure.Unavailability?.ToString() ?? ""));
    }

    /// <summary>For a package made for another build, which builds the package and the game have; empty otherwise.</summary>
    /// <param name="failure">The failure.</param>
    public static string FailureBuilds(JobFailureView failure) =>
        failure.PackageBuildId is { } package
            ? Text.Format(Strings.GamePage_FailureBuilds, ("package", package), ("game", failure.GameBuildId ?? ""),
                ("known", failure.GameBuildId is null ? "false" : "true"))
            : "";

    /// <summary>
    /// The files a failure is about, folded under its sentence: those that do not fit the package with how each differs, or
    /// the files concerned unless the sentence names the only one; null when there are none to list.
    /// </summary>
    /// <param name="failure">The failure.</param>
    public static FileListView? FailureFiles(JobFailureView failure)
    {
        if (failure.Mismatches.Count > 0)
        {
            var count = failure.Mismatches.Count;
            return new FileListView([.. failure.Mismatches.Select(file => file.Path)], Text.Format(Strings.GamePage_MismatchShow, ("count", count)),
                Text.Format(Strings.GamePage_MismatchHide, ("count", count)))
            {
                Notes = [.. failure.Mismatches.Select(file => Text.Format(Strings.GamePage_FileMismatch, ("kind", file.Kind.ToString())))],
                Name = Strings.GamePage_MismatchFiles,
            };
        }

        var named = failure.Reason is JobFailureReason.PermissionRequired or JobFailureReason.GameCaseTwins ? 1 : 0;
        return failure.Files.Count > named ? FoldedFiles(failure.Files) : null;
    }

    /// <summary>Files folded under a sentence that is about all of them.</summary>
    /// <param name="paths">The files, game-relative.</param>
    /// <param name="notes">A note for each, in the same order; null for none.</param>
    public static FileListView FoldedFiles(IReadOnlyList<string> paths, IReadOnlyList<string>? notes = null) =>
        new(paths, Text.Format(Strings.GamePage_FailureFilesShow, ("count", paths.Count)), Text.Format(Strings.GamePage_FailureFilesHide, ("count", paths.Count)))
        {
            Notes = notes ?? [],
            Name = Strings.GamePage_FailureFiles,
        };

    /// <summary>
    /// The volume a path lies on: the deepest one the agent lists that holds it, else the path's root as the system that wrote
    /// the path names it, such as a Windows drive.
    /// </summary>
    /// <param name="path">A full path; any other, such as a project's folder from another system, lies on no listed volume.</param>
    /// <param name="volumes">The system's drives and shares from the agent's state.</param>
    public static NamedVolume Volume(string path, IReadOnlyList<NamedVolume> volumes)
    {
        NamedVolume? found = null;
        // A folder written on another system, such as a project's from Windows on Linux, lies on no drive here.
        if (Path.IsPathFullyQualified(path))
        {
            foreach (var volume in volumes)
            {
                if (PathComparison.IsWithin(volume.MountPoint, path) && volume.MountPoint.Length >= (found?.MountPoint.Length ?? 0))
                {
                    found = volume;
                }
            }
        }

        return found ?? new NamedVolume(CreatorProjectStore.RootOf(path));
    }

    /// <summary>
    /// How the drive texts name the drive a path lies on: <c>home</c> for the disk with the home folder, else <c>other</c>
    /// with the drive's label, its mount point or its letter.
    /// </summary>
    /// <param name="path">A full path; an empty one names no drive.</param>
    /// <param name="volumes">The system's drives and shares from the agent's state.</param>
    public static (string Kind, string Name) Drive(string path, IReadOnlyList<NamedVolume> volumes)
    {
        var volume = Volume(path, volumes);
        // A drive letter reads without its separator, as in "E:", and Linux's root has nothing else to read.
        var point = volume.MountPoint.TrimEnd('\\', '/') is { Length: > 0 } trimmed ? trimmed : volume.MountPoint;
        return (volume.HoldsHome ? "home" : "other", volume.Label ?? point);
    }

    /// <summary>A path under the user's home folder written from <c>~</c>, as Linux users write it; any other path as it is.</summary>
    /// <param name="path">A full path.</param>
    public static string FromHome(string path)
    {
        var home = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolderOption.DoNotVerify));
        return home.Length > 0 && path.Length > home.Length && PathComparison.IsWithin(home, path) ? "~" + path[home.Length..] : path;
    }

    /// <summary>What a job is doing now, e.g. "Downloading".</summary>
    public static string Stage(JobView job) => job.Step is null
        ? Text.Format(Strings.Library_JobStage, ("stage", job.Stage.ToString()), ("kind", job.Kind.ToString()))
        : Text.Format(Strings.GamePage_Step, ("step", "Process"));

    /// <summary>What making the files of packages takes on this computer, as an install tells it beforehand.</summary>
    /// <param name="packages">The packages that install.</param>
    /// <returns>How many files and about how long; null below a minute, and when the site does not say.</returns>
    public static (int Files, string Time)? FilesToMake(IEnumerable<PackageView> packages)
    {
        List<CustomStepsSummary> steps = [.. packages.Select(package => package.CustomSteps).OfType<CustomStepsSummary>()];
        var time = StepTime.Estimate(StepCost.Total([.. steps.Select(step => new StepCost(step.CpuSeconds, step.LongestSeconds))]),
            Environment.ProcessorCount);
        return time < TimeSpan.FromMinutes(1) ? null : (steps.Sum(step => step.Files), MakingTime(time));
    }

    /// <summary>Whether a project's files would have to be made on this computer, which cannot do it.</summary>
    /// <param name="state">The agent's state.</param>
    /// <param name="project">The project; null for none.</param>
    public static bool CannotMake(AppStateView state, ProjectOfferView? project) => state.CannotMakeFiles && project is not null
        && (project.IsLegacy ? project.Features.All(variant => variant.Package.CustomSteps is not null) : project.Base?.CustomSteps is not null);

    /// <summary>How long making files takes about, in whole minutes from one on, since more would promise more than an estimate knows.</summary>
    /// <param name="estimate">The estimate.</param>
    public static string MakingTime(TimeSpan estimate) => Formats.Duration(WholeMinutes(estimate));

    /// <summary>How long making files still takes; empty while nothing tells it.</summary>
    /// <param name="left">The estimate.</param>
    public static string TimeLeft(TimeSpan? left) => left is { } known ? Formats.TimeRemaining(WholeMinutes(known)) : "";

    /// <summary>The share of a job done, rounded down; null while the job cannot tell.</summary>
    public static string? Percent(JobView job) => job.Fraction is { } fraction ? Formats.Percent((int)Math.Floor(fraction * 100)) : null;

    /// <summary>Parts of a detail line joined by the separator the texts use, e.g. a stage, its bytes and the time left.</summary>
    public static string Join(IEnumerable<string> parts) =>
        parts.Where(part => part.Length > 0).Aggregate("", (line, part) =>
            line.Length == 0 ? part : Text.Format(Strings.Library_Joined, ("first", line), ("second", part)));

    private static TimeSpan WholeMinutes(TimeSpan time) => time.TotalMinutes < 1 ? time : TimeSpan.FromMinutes(Math.Ceiling(time.TotalMinutes));
}
