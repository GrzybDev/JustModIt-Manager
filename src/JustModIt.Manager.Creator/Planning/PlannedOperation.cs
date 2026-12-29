using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;

namespace JustModIt.Manager.Creator.Planning;

public enum OperationKind
{
    Copy,
    Patch,
    Rename,
    Delete,

    /// <summary>Makes files on the player's computer by running modules, one operation for each item of the author's step.</summary>
    Custom,
}

/// <summary>Why the plan holds an operation.</summary>
public enum OperationReason
{
    /// <summary>The game has no such file.</summary>
    NewFile,

    /// <summary>The author changed a game file, so the package carries only the difference.</summary>
    ChangedFile,

    /// <summary>The author chose to carry a changed game file whole.</summary>
    ReplacedFile,

    /// <summary>A changed game file is carried whole because the package renames its original away first.</summary>
    OriginalRenamedAway,

    /// <summary>A new file holds a game file's content, so the package renames that game file instead of copying it.</summary>
    RenamedGameFile,

    /// <summary>The author removed the game file and confirmed that the package deletes it.</summary>
    RemovedFile,

    /// <summary>A step the author added in simple mode.</summary>
    AddedStep,

    /// <summary>A step of an advanced project.</summary>
    Step,
}

/// <summary>A file on disk as the plan relies on it.</summary>
/// <param name="FullPath">The file on disk.</param>
/// <param name="Stamp">The file as the comparison listed it.</param>
public sealed record FileReference(string FullPath, FileStamp Stamp);

/// <summary>A game file the package's software writes while the game runs, as the plan declares it in the manifest.</summary>
/// <param name="Path">The game-relative path, spelt as the game spells it.</param>
/// <param name="Kind">Whether the game has the file or the software creates it.</param>
/// <param name="GameFile">The game's own file at the path, whose content the manifest names; null when the game has none.</param>
/// <param name="WrittenByPackage">An operation of the package copies, renames or deletes the path too.</param>
/// <param name="FromChoice">A file of the comparison declared with <see cref="FileChoice.Runtime"/>.</param>
public sealed record PlannedRuntimeFile(string Path, RuntimeFileKind Kind, FileReference? GameFile, bool WrittenByPackage, bool FromChoice)
{
    /// <summary>The tool whose preset declares the file, by its id in the hosting rules; null for the author's own declaration.</summary>
    public string? Tool { get; init; }
}

/// <summary>A third-party tool the package carries, as the hosting rules tell it.</summary>
/// <param name="Id">The tool's id in the hosting rules.</param>
/// <param name="Folder">The game folder that holds the tool, which its preset's paths are relative to; empty for the game's own.</param>
/// <param name="Paths">The package's copies that are the tool's files.</param>
/// <param name="Recognized">What the version resource of the file that told the tool says; null when its folder or a name did.</param>
public sealed record PlannedTool(string Id, string Folder, ValueList<string> Paths, VersionDescription? Recognized);

/// <summary>A file of a custom step's item.</summary>
/// <param name="Name">The name of the variable that stands for it, or for the folder holding it.</param>
/// <param name="Path">Its game path in the project's layout, or its path relative to the author's folder.</param>
/// <param name="ModulePath">Where the modules see it.</param>
/// <param name="File">The file on disk; null for a file that a custom step makes.</param>
/// <param name="MadeBy">For an input that another custom step makes: that step's output.</param>
public sealed record PlannedStepFile(string Name, string Path, string ModulePath, FileReference? File = null, StepOutput? MadeBy = null);

/// <summary>A file that a custom operation makes.</summary>
/// <param name="Operation">The operation, resolved.</param>
/// <param name="Name">The name of its output.</param>
public sealed record StepOutput(PlannedOperation Operation, string Name);

/// <summary>What a custom operation runs, for one item of the author's step.</summary>
/// <param name="Index">The item's place in the step.</param>
/// <param name="Title">What players read while the step's files are made; empty for the app's own words.</param>
/// <param name="Step">The item as the author set it up.</param>
public sealed record PlannedItem(int Index, string Title, StepItem Step)
{
    private const string FilesFolder = PackageLayout.FilesFolder + "steps/";
    private const string ModulesFolder = PackageLayout.FilesFolder + "modules/";

    /// <summary>The game files its modules read, as the operations before this one leave them.</summary>
    public ValueList<PlannedStepFile> Inputs { get; init; }

    /// <summary>The author's files they read, a folder's each on its own.</summary>
    public ValueList<PlannedStepFile> Payloads { get; init; }

    public ValueList<PlannedStepFile> Outputs { get; init; }

    /// <summary>The author's modules, by the paths its runs name them with.</summary>
    public ValueList<(string Module, FileReference File)> Modules { get; init; }

    /// <summary>Where its modules see each file and folder, by the variable that names it.</summary>
    public ValueDictionary<string, string> ModulePaths { get; init; }

    /// <summary>The archive entries that hold the author's files; several items may take one file.</summary>
    internal IEnumerable<(string Entry, FileReference File)> Entries =>
        Payloads.Select(file => (EntryOf(file.Path), file.File!)).Concat(Modules.Select(module => (EntryOfModule(module.Module), module.File)));

    /// <summary>The archive entry of a file or folder of the author's that modules read.</summary>
    /// <param name="path">Relative to the author's folder.</param>
    internal static string EntryOf(string path) => FilesFolder + path;

    /// <summary>The archive entry of a module of the author's.</summary>
    /// <param name="path">Relative to the author's folder.</param>
    internal static string EntryOfModule(string path) => ModulesFolder + path;
}

/// <summary>One change the package makes, with '/'-separated paths in the project's layout.</summary>
public sealed record PlannedOperation
{
    public required OperationKind Kind { get; init; }

    /// <summary>Where a copy, patch or rename writes, the first file a custom operation makes, or the file a delete removes.</summary>
    public required string Path { get; init; }

    /// <summary>The file a rename takes.</summary>
    public string? From { get; init; }

    /// <summary>The author's file a copy or patch puts in place, relative to the author's folder.</summary>
    public string? Source { get; init; }

    public required OperationReason Reason { get; init; }

    /// <summary>The author's step it comes from: an extra step in simple mode, a step in advanced mode.</summary>
    public int? StepIndex { get; init; }

    /// <summary>The author's file behind <see cref="Source"/>, once the plan has checked that it is there.</summary>
    public FileReference? SourceFile { get; init; }

    /// <summary>
    /// The file a patch is made against, or a rename takes: the game's file at that point of the package, or an
    /// author's file that an earlier step put there.
    /// </summary>
    public FileReference? Original { get; init; }

    /// <summary>The game file whose content a copy overwrites; null when the path is new or a rename freed it.</summary>
    public GameFile? Replaces { get; init; }

    /// <summary>The store's list confirms <see cref="Replaces"/> as the file it ships, so players have the same one.</summary>
    public bool ReplacesOriginal { get; init; }

    /// <summary>What a custom operation runs; null for the other kinds.</summary>
    public PlannedItem? Item { get; init; }

    public bool HasPayload => Kind is OperationKind.Copy or OperationKind.Patch;

    /// <summary>
    /// The files on disk whose very content the operation needs: a patch's original, or a custom operation's inputs and those of the
    /// operations that make its inputs.
    /// </summary>
    internal IEnumerable<FileReference> Originals => Kind switch
    {
        OperationKind.Patch when Original is not null => [Original],
        OperationKind.Custom => Item!.Inputs.SelectMany(input => input.File is { } file ? [file] : input.MadeBy!.Operation.Originals),
        _ => [],
    };

    /// <summary>The game paths the operation puts a file at.</summary>
    public IEnumerable<string> Writes => Kind switch
    {
        OperationKind.Delete => [],
        OperationKind.Custom => Item!.Outputs.Select(output => output.Path),
        _ => [Path],
    };
}
