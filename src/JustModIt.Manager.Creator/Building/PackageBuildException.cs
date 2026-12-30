using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Creator.Planning;

namespace JustModIt.Manager.Creator.Building;

public enum BuildFailure
{
    /// <summary>A package inside the game or the author's folder would be compared as one of their files next time.</summary>
    OutputInGameFolder,

    OutputInAuthorFolder,

    /// <summary>A folder's drive did not answer in time; <see cref="PackageBuildException.Paths"/> names the folder.</summary>
    FolderUnavailable,

    /// <summary>The game the caller names lives in another folder than the one the plan was made for.</summary>
    OtherGame,

    /// <summary>The store is changing the game, so its files are no baseline for patches.</summary>
    GameNotReady,

    /// <summary>Files changed or disappeared since the comparison; <see cref="PackageBuildException.Paths"/> names them.</summary>
    FilesChanged,

    /// <summary>A file could not be read, e.g. because another program holds it; <see cref="PackageBuildException.Paths"/> names it.</summary>
    Unreadable,

    TooManyEntries,
    TooLarge,
    ManifestTooLarge,

    /// <summary>
    /// A custom step gave no file that a package could name, for the reason in <see cref="PackageBuildException.Problem"/>. This and the
    /// failures below name the file by its path in the game.
    /// </summary>
    StepFailed,

    /// <summary>A file that a custom step made is a program by its first bytes, whatever its name says.</summary>
    StepResultIsProgram,

    /// <summary>A film cut into pieces has fewer frames than its original.</summary>
    FramesLost,

    /// <summary>The folder with fonts lacks one that a film's subtitles need, without which FFmpeg leaves them out and ends well.</summary>
    FontMissing,

    /// <summary>A film's subtitles are not in the encoding FFmpeg takes them for, which leaves a part of them out.</summary>
    SubtitlesUnreadable,

    /// <summary>A custom step's files are still to be made, and this computer lacks the sandbox for that.</summary>
    StepsUnavailable,

    /// <summary>One of the app's own modules could not be downloaded.</summary>
    ModuleUnavailable,

    /// <summary>The disk with the app's cache is too full for the files being made.</summary>
    NoSpaceForSteps,
}

/// <summary>The package was not built, and nothing was written.</summary>
public sealed class PackageBuildException : Exception
{
    /// <summary>Creates the exception for a build that failed.</summary>
    /// <param name="failure">Why the package was not built.</param>
    /// <param name="paths">Full paths of the files or folders the failure is about.</param>
    public PackageBuildException(BuildFailure failure, IReadOnlyList<string>? paths = null)
        : base($"The package was not built: {failure}.")
    {
        Failure = failure;
        Paths = [.. paths ?? []];
    }

    public BuildFailure Failure { get; }

    public ValueList<string> Paths { get; }

    /// <summary>The part of a project whose package failed; null when no package of a run had started.</summary>
    public string? Part { get; init; }

    /// <summary>The versions of the game that package serves.</summary>
    public ValueList<GameKey> Versions { get; init; }

    /// <summary>Why a custom step failed; null for a module that ended well without writing the file.</summary>
    public StepProblem? Problem { get; init; }

    /// <summary>The end of what the custom step's modules wrote.</summary>
    public string Log { get; init; } = string.Empty;

    /// <summary>The operation whose files could not be made.</summary>
    public PlannedOperation? Operation { get; init; }

    /// <summary>The failure with the package of a project that it belongs to.</summary>
    /// <param name="part">The package's part; null when none is known.</param>
    /// <param name="versions">The versions of the game it serves.</param>
    internal PackageBuildException For(string? part, IEnumerable<BuildVersion> versions) =>
        new(Failure, Paths) { Part = part, Versions = [.. versions.Select(version => version.Game.Key)], Problem = Problem, Log = Log, Operation = Operation };
}
