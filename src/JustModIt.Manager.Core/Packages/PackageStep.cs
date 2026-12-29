namespace JustModIt.Manager.Core.Packages;

public enum PackageKind
{
    /// <summary>A ZIP with a manifest of operations; only the app installs it.</summary>
    Manifest,

    /// <summary>A ZIP of files laid out relative to the game folder, which players can also unpack by hand.</summary>
    Zip,
}

/// <summary>
/// One validated change a package makes, whichever kind it came from, with game-relative paths, <c>Entry</c> naming the
/// archive entry holding the payload, and lower-case hex hashes.
/// </summary>
public abstract record PackageStep;

/// <summary>Copies a payload file into the game.</summary>
/// <param name="Path">The game-relative destination.</param>
/// <param name="Entry">The archive entry holding the file.</param>
/// <param name="Size">The file's size in bytes.</param>
/// <param name="Sha256">Null for a plain .zip, which carries no hashes.</param>
public sealed record CopyStep(string Path, string Entry, long Size, string? Sha256) : PackageStep
{
    /// <summary>What the path may hold before the copy; null when the package does not say.</summary>
    public IReadOnlyList<FileContent>? Originals { get; init; }
}

/// <summary>Patches a game file with a payload.</summary>
/// <param name="Path">The game-relative file to patch.</param>
/// <param name="Entry">The archive entry holding the xdelta3 patch.</param>
/// <param name="SourceSize">The original's size in bytes.</param>
/// <param name="SourceSha256">The original's SHA-256.</param>
/// <param name="TargetSize">The patched file's size in bytes.</param>
/// <param name="TargetSha256">The patched file's SHA-256.</param>
public sealed record PatchStep(string Path, string Entry, long SourceSize, string SourceSha256, long TargetSize,
    string TargetSha256) : PackageStep;

/// <summary>Patches a game file with whichever patch fits what the path holds at this point of the install.</summary>
/// <param name="Path">The game-relative file to patch.</param>
/// <param name="Alternatives">The patches, each for another original.</param>
public sealed record PatchChoiceStep(string Path, IReadOnlyList<PatchStep> Alternatives) : PackageStep;

/// <summary>Renames a game file.</summary>
/// <param name="From">The game-relative file to rename.</param>
/// <param name="To">Its new game-relative path.</param>
public sealed record RenameStep(string From, string To) : PackageStep;

/// <summary>Deletes a game file.</summary>
/// <param name="Path">The game-relative file to delete.</param>
public sealed record DeleteStep(string Path) : PackageStep;

/// <summary>Makes files of the game by running modules in the sandbox, which is done before the install changes anything.</summary>
/// <param name="Title">The author's words for the step; null for none.</param>
/// <param name="Inputs">The game files the modules read, as the steps before this one leave them.</param>
/// <param name="Payloads">The package files they read, a folder's each on its own.</param>
/// <param name="Outputs">The files they make and where those go in the game.</param>
/// <param name="Modules">The modules its runs name, each <see cref="PackageModule.Source"/> naming the archive entry.</param>
/// <param name="Runs">What runs, in order.</param>
/// <param name="Results">What each set of originals gives.</param>
/// <param name="Paths">
/// Where the modules see the inputs, payloads and outputs, by the variables that name them, for <see cref="StepArguments.Expand"/>.
/// </param>
public sealed record RunModulesStep(string? Title, IReadOnlyList<StepFile> Inputs, IReadOnlyList<StepPayload> Payloads,
    IReadOnlyList<StepFile> Outputs, IReadOnlyList<PackageModule> Modules, IReadOnlyList<ModuleRun> Runs, IReadOnlyList<CustomResult> Results,
    IReadOnlyDictionary<string, string> Paths) : PackageStep;

/// <summary>A game file that modules read or make.</summary>
/// <param name="Name">Its name in the step, by which a <see cref="CustomResult"/> tells its content.</param>
/// <param name="Path">The game-relative file.</param>
/// <param name="ModulePath">Where the modules see it, e.g. <c>/in/video.mp4</c>.</param>
public sealed record StepFile(string Name, string Path, string ModulePath);

/// <summary>A package file that modules read.</summary>
/// <param name="ModulePath">Where the modules see it, e.g. <c>/pkg/fonts/serif.ttf</c>.</param>
/// <param name="Entry">The archive entry holding the file.</param>
/// <param name="Size">The file's size in bytes.</param>
public sealed record StepPayload(string ModulePath, string Entry, long Size);
