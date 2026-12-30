using System.Collections.Immutable;
using System.Text.Json.Serialization;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Projects;

namespace JustModIt.Manager.Creator;

/// <summary>
/// One change a package makes, written by the author and run on the game folder as the steps before it left it, the
/// way the installer replays a manifest; paths are game-relative and '/'-separated.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(CopyFileStep), "copy")]
[JsonDerivedType(typeof(PatchFileStep), "patch")]
[JsonDerivedType(typeof(RenameFileStep), "rename")]
[JsonDerivedType(typeof(DeleteFileStep), "delete")]
[JsonDerivedType(typeof(CustomStep), "custom")]
public abstract record ProjectStep
{
    /// <summary>The versions of the game the step runs on; empty means every version.</summary>
    [JsonIgnore]
    public ValueList<GameKey> Only { get; init; }

    // The serializer cannot build a ValueList by itself, so a project file goes through this list.
    [JsonInclude]
    [JsonPropertyName("only")]
    internal List<GameKey>? OnlyInFile
    {
        get => Only.Count > 0 ? [.. Only] : null;
        init => Only = [.. value ?? []];
    }
}

/// <summary>Puts the author's file at a path of the game.</summary>
/// <param name="Source">The author's file, relative to the author's folder.</param>
/// <param name="Path">Where the file goes; whatever is there is replaced.</param>
public sealed record CopyFileStep(string Source, string Path) : ProjectStep;

/// <summary>Turns the file at <paramref name="Path"/>, as the steps before left it, into the author's file.</summary>
/// <param name="Source">The author's file, relative to the author's folder.</param>
/// <param name="Path">The game file to patch.</param>
public sealed record PatchFileStep(string Source, string Path) : ProjectStep;

/// <summary>Moves a file of the game, as the steps before left it, to another path.</summary>
/// <param name="From">The file's path.</param>
/// <param name="To">Its new path.</param>
public sealed record RenameFileStep(string From, string To) : ProjectStep;

/// <summary>Deletes a file of the game, as the steps before left it.</summary>
/// <param name="Path">The file's path.</param>
public sealed record DeleteFileStep(string Path) : ProjectStep;

/// <summary>Runs modules in the sandbox over files of the game and of the author's folder and puts their results into the game.</summary>
public sealed record CustomStep : ProjectStep
{
    /// <summary>What players read while the step's files are made; empty for the app's own words.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>The preset that draws subtitles into films.</summary>
    public const string SubtitlesPreset = "subtitles";

    /// <summary>The preset that gives films another sound track.</summary>
    public const string AudioPreset = "audio";

    /// <summary>The preset of films that wrote the arguments; empty for arguments the author wrote.</summary>
    public string Preset { get; init; } = string.Empty;

    /// <summary>What the preset was given, such as a font, by name.</summary>
    [JsonIgnore]
    public ValueDictionary<string, string> Options { get; init; }

    /// <summary>One per operation of the package, such as a film.</summary>
    [JsonIgnore]
    public ValueList<StepItem> Items { get; init; }

    [JsonInclude]
    [JsonPropertyName("options")]
    internal Dictionary<string, string>? OptionsInFile
    {
        get => Options.Count > 0 ? StepItem.Sorted(Options) : null;
        init => Options = new((value ?? []).ToImmutableDictionary());
    }

    [JsonInclude]
    [JsonPropertyName("items")]
    internal List<StepItem>? ItemsInFile
    {
        get => [.. Items];
        init => Items = CreatorProjectStore.Items(value);
    }

    /// <summary>The step runs a module of the author's rather than one of the app's.</summary>
    [JsonIgnore]
    public bool RunsOwnModule => Items.Any(item => item.Runs.Any(run => run.IsOwn));

    /// <summary>The author's files and folders the step takes, its modules among them.</summary>
    internal IEnumerable<string> Sources => Items.SelectMany(item => item.Files.Where(file => file.Key.StartsWith(StepItem.PayloadPrefix, StringComparison.Ordinal))
        .Select(file => file.Value).Concat(item.Runs.Where(run => run.IsOwn).Select(run => run.Module))).Where(source => source.Length > 0);
}

/// <summary>One result of a custom step, or several made together.</summary>
public sealed record StepItem
{
    /// <summary>What the variables of the game's files begin with.</summary>
    public const string InputPrefix = "in:";

    /// <summary>What the variables of the author's files and folders begin with.</summary>
    public const string PayloadPrefix = "pkg:";

    /// <summary>What the variables of the step's results begin with.</summary>
    public const string OutputPrefix = "out:";

    /// <summary>
    /// Game paths, files or folders of the author and result paths, by the variable that names them, e.g. <c>in:video</c>; an empty
    /// one is still to be chosen.
    /// </summary>
    [JsonIgnore]
    public ValueDictionary<string, string> Files { get; init; }

    [JsonIgnore]
    public ValueList<StepRun> Runs { get; init; }

    /// <summary>The size of the game file the arguments were made from; null for arguments that do not depend on it.</summary>
    public long? MadeFrom { get; init; }

    [JsonInclude]
    [JsonPropertyName("files")]
    internal Dictionary<string, string>? FilesInFile
    {
        get => Sorted(Files);
        init => Files = new((value ?? []).ToImmutableDictionary());
    }

    [JsonInclude]
    [JsonPropertyName("runs")]
    internal List<StepRun>? RunsInFile
    {
        get => [.. Runs];
        init => Runs = CreatorProjectStore.Items(value);
    }

    /// <summary>The entries in an order of their own, since an immutable dictionary enumerates by a hash that differs per process.</summary>
    /// <param name="entries">The entries.</param>
    internal static Dictionary<string, string> Sorted(ValueDictionary<string, string> entries) =>
        entries.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToDictionary();
}

/// <summary>A run of a module, or several side by side that each make a piece.</summary>
/// <param name="Module">The id of one of the app's modules, or the author's <c>.wasm</c>, relative to the author's folder.</param>
/// <param name="Arguments">With variables in braces (<see cref="StepArguments"/>).</param>
/// <param name="Segments">The pieces the run makes; null for one.</param>
public sealed record StepRun(string Module, [property: JsonIgnore] ValueList<string> Arguments, StepSegments? Segments = null)
{
    [JsonConstructor]
    internal StepRun(string module, StepSegments? segments = null, List<string>? argumentsInFile = null)
        : this(module, CreatorProjectStore.Items(argumentsInFile), segments)
    {
    }

    [JsonInclude]
    [JsonPropertyName("arguments")]
    internal List<string> ArgumentsInFile => [.. Arguments];

    /// <summary>The module is the author's, since an id of the app's has no dot.</summary>
    [JsonIgnore]
    public bool IsOwn => !StepArguments.IsName(Module);

    /// <summary>The run as a package's manifest names it.</summary>
    /// <param name="module">What the manifest calls the module.</param>
    public ModuleRun ToModuleRun(string module) => new(module, [.. Arguments], Segments);
}
