using Avalonia.Media;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Creator.Rules;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>Words the creator's typed results in the window's texts.</summary>
internal static class CreatorWording
{
    /// <summary>What keeps the creator from comparing, in a few words.</summary>
    /// <param name="block">The reason the creator refused.</param>
    /// <param name="gameFolder">The game's folder, which tells the game's own folder from one overlapping it.</param>
    public static string BlockTitle(CreatorBlock block, string gameFolder) =>
        Text.Format(Strings.Creator_BlockTitle, ("reason", Reason(block, gameFolder)));

    /// <summary>What keeps the creator from comparing, and what to do about it.</summary>
    /// <param name="block">The reason the creator refused.</param>
    /// <param name="gameFolder">The game's folder, which tells the game's own folder from one overlapping it.</param>
    public static string Block(CreatorBlock block, string gameFolder) =>
        Text.Format(Strings.Creator_Block, ("reason", Reason(block, gameFolder)), ("path", Wrappable(block.Path ?? "")), ("app", block.App ?? ""));

    /// <summary>A full path as a sentence names it: it may wrap after any of its folders, never within its drive's root.</summary>
    /// <param name="path">The path.</param>
    public static string Wrappable(string path)
    {
        // The line-breaking rules allow a break only after a drive's colon, which leaves "C:" alone at the end of a line; a word
        // joiner keeps it with its separator, and a zero-width space after every further separator gives the path its own breaks.
        // Both slashes count, since a package's paths take '/' on every system and Windows' own paths take '\'.
        var root = CreatorProjectStore.RootOf(path).Length;
        return path[..root].Replace(":", ":⁠", StringComparison.Ordinal)
            + path[root..].Replace("\\", "\\​", StringComparison.Ordinal).Replace("/", "/​", StringComparison.Ordinal);
    }

    /// <summary>An operation's kind as its chip says it.</summary>
    /// <param name="kind">The operation's kind.</param>
    public static (string Text, Geometry Icon, Tone Tone) Kind(OperationKind kind) => kind switch
    {
        OperationKind.Copy => (Strings.Creator_KindCopy, Icons.Copy, Tone.Neutral),
        OperationKind.Patch => (Strings.Creator_KindPatch, Icons.FileDiff, Tone.Neutral),
        OperationKind.Rename => (Strings.Creator_KindRename, Icons.FilePen, Tone.Neutral),
        OperationKind.Custom => (Strings.Creator_KindCustom, Icons.WandSparkles, Tone.Neutral),
        _ => (Strings.Creator_KindDelete, Icons.FileX, Tone.Danger),
    };

    /// <summary>How a pill names a choice for a file.</summary>
    /// <param name="choice">The choice.</param>
    /// <param name="difference">How the file differs from the game's.</param>
    public static string Choice(FileChoice choice, FileDifference difference) =>
        Text.Format(Strings.Creator_Choice, ("choice", choice.ToString()), ("difference", difference.ToString()));

    /// <summary>A finding as a sentence beside what it is about.</summary>
    /// <param name="finding">The finding.</param>
    /// <param name="isStep">It is about a custom step, which some sentences word otherwise.</param>
    public static string Finding(PlanFinding finding, bool isStep = false)
    {
        if (finding.Kind == FindingKind.StepModuleTooLarge)
        {
            return Text.Format(Strings.Creator_ModuleProblem, ("problem", nameof(ModuleProblem.TooLarge)), ("file", GameIndexName(finding.Path!)), ("detail", ""));
        }

        var sentence = Text.Format(Strings.Creator_Finding, [.. Arguments(finding, ""), ("step", isStep ? "true" : "false")]);
        return finding.SuggestedPath is { } suggested
            ? Text.Format(Strings.Creator_FindingSuggestion, ("finding", sentence), ("path", suggested))
            : sentence;
    }

    /// <summary>A finding of the hosting rules as the title of its row.</summary>
    /// <param name="finding">The finding.</param>
    /// <param name="tool">The tool's name, for a third-party tool.</param>
    /// <param name="store">The name of the store the game comes from.</param>
    public static string RuleTitle(PlanFinding finding, string tool = "", string store = "") =>
        Text.Format(Strings.Creator_RuleTitle, [.. Arguments(finding, tool), ("store", store)]);

    /// <summary>
    /// How many of a package's files are a tool's and which, its folders by name and the files beside them, with what told the
    /// tool when its file's description did.
    /// </summary>
    /// <param name="tool">The tool as the hosting rules name it.</param>
    /// <param name="carried">The tool as the plan found it.</param>
    public static string ToolFiles(ThirdPartyTool tool, PlannedTool carried)
    {
        var prefix = carried.Folder.Length == 0 ? "" : carried.Folder + PackagePath.Separator;
        List<string> parts =
        [
            .. carried.Paths.Select(path => IsInFolderOf(tool, carried, path)
                    ? Text.Format(Strings.Creator_ToolFolder, ("name", path[prefix.Length..].Split(PackagePath.Separator)[0]))
                    : path)
                .Distinct(StringComparer.Ordinal),
        ];
        // More than a few loose files say more as a count alone than as a list cut short.
        var files = parts.Count > 4
            ? Text.Format(Strings.Creator_FileCount, ("count", carried.Paths.Count))
            : Text.Format(Strings.Creator_ToolFiles, ("count", carried.Paths.Count), ("parts", parts.Count == 1 ? parts[0]
                : Text.Format(Strings.Catalogue_And, ("first", parts[..^1].Aggregate((first, second) =>
                    Text.Format(Strings.Creator_ListComma, ("first", first), ("second", second)))), ("second", parts[^1]))));
        return carried.Recognized is { } recognized
            ? GameWording.Join([files, Text.Format(Strings.Creator_ToolRecognized, ("description", recognized.Description))])
            : files;
    }

    /// <summary>Whether a tool's file lies in one of the tool's own folders, which only the tool's files fill.</summary>
    /// <param name="tool">The tool as the hosting rules name it.</param>
    /// <param name="carried">The tool as the plan found it.</param>
    /// <param name="path">One of the tool's files.</param>
    public static bool IsInFolderOf(ThirdPartyTool tool, PlannedTool carried, string path)
    {
        var prefix = carried.Folder.Length == 0 ? "" : carried.Folder + PackagePath.Separator;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && path[prefix.Length..].Split(PackagePath.Separator) is { Length: > 1 } segments
            && tool.Folders.Contains(segments[0], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What a custom step's modules wrote, folded.</summary>
    /// <param name="isOwn">The module is the author's own rather than FFmpeg.</param>
    /// <param name="log">What it wrote.</param>
    public static StepLogView StepLog(bool isOwn, string log) => new(Text.Format(Strings.Creator_StepLog, ("own", isOwn ? "true" : "false")), log);

    /// <summary>The counts of a list of operations or steps, e.g. "8 operations · 1 rename · 6 copies".</summary>
    /// <param name="operations">The operations, in order.</param>
    /// <param name="advanced">Whether they are an advanced project's steps.</param>
    /// <param name="excluded">The files the author left out.</param>
    public static string Counts(IReadOnlyList<PlannedOperation> operations, bool advanced, int excluded)
    {
        // A custom step has an operation for each of its results.
        operations = advanced ? [.. operations.DistinctBy(operation => operation.StepIndex)] : operations;
        return GameWording.Join(
        [
            Text.Format(advanced ? Strings.Creator_CountSteps : Strings.Creator_CountOperations, ("count", operations.Count)),
            Count(operations, OperationKind.Rename, Strings.Creator_CountRenames),
            Count(operations, OperationKind.Patch, Strings.Creator_CountPatches),
            Count(operations, OperationKind.Copy, Strings.Creator_CountCopies),
            Count(operations, OperationKind.Delete, Strings.Creator_CountDeletes),
            Count(operations, OperationKind.Custom, Strings.Creator_CountCustom),
            excluded > 0 ? Text.Format(Strings.Creator_CountExcluded, ("count", excluded)) : "",
        ]);
    }

    /// <summary>Why FFmpeg did not do what it was asked for.</summary>
    /// <param name="problem">How it ended.</param>
    public static string FfmpegProblem(StepProblem problem) => problem == StepProblem.ModuleFailed ? Text.Format(Strings.Creator_FilmState, ("state", "Failed"))
        : Text.Format(Strings.Creator_TrialProblem, ("problem", problem.ToString()), ("name", ""));

    /// <summary>Why a custom step gave no file, as sentences.</summary>
    /// <param name="failed">The failure.</param>
    /// <param name="file">The file it is about, as the author knows it.</param>
    public static string StepFailure(PackageBuildException failed, string file) => failed.Failure != BuildFailure.StepFailed
        ? Text.Format(Strings.Creator_BuildFailed, ("failure", failed.Failure.ToString()), ("files", failed.Paths.Count), ("file", file))
        : failed is { Problem: { } ended, Operation.Item.Modules.Count: 0 } ? FfmpegProblem(ended)
        : Text.Format(Strings.Creator_TrialProblem, ("problem", failed.Problem switch
            {
                null => "NotWritten",
                StepProblem.ResultDiffers => "Differs",
                var problem => problem.ToString(),
            }), ("name", failed.Operation?.Item?.Outputs.FirstOrDefault(output => output.Path == failed.Paths[0]) is { } output ? $"{{{StepItem.OutputPrefix}{output.Name}}}" : file));

    /// <summary>Items as a list within a sentence, e.g. "2, 3 and 5".</summary>
    /// <param name="items">At least one, in the order the sentence names them.</param>
    public static string List(IReadOnlyList<string> items)
    {
        var list = items[0];
        for (var i = 1; i < items.Count; i++)
        {
            list = Text.Format(i == items.Count - 1 ? Strings.Creator_ListLast : Strings.Creator_ListNext, ("list", list), ("item", items[i]));
        }

        return list;
    }

    /// <summary>A game-relative path's folder with its separator, as the review shows it before the name.</summary>
    /// <param name="path">Game-relative, '/'-separated.</param>
    public static string FolderOf(string path) => path[..(path.LastIndexOf('/') + 1)];

    /// <summary>A game-relative path's file name.</summary>
    /// <param name="path">Game-relative, '/'-separated.</param>
    public static string GameIndexName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string Count(IReadOnlyList<PlannedOperation> operations, OperationKind kind, string pattern) =>
        operations.Count(operation => operation.Kind == kind) is > 0 and var count ? Text.Format(pattern, ("count", count)) : "";

    /// <summary>What the texts call a finding: its kind, but for a file the author leaves out, which has words of its own.</summary>
    /// <param name="finding">The finding.</param>
    public static string KindOf(PlanFinding finding) => finding is { Kind: FindingKind.OutsideSteps, IsAcknowledged: true } ? "LeftOutside" : finding.Kind.ToString();

    private static (string, object?)[] Arguments(PlanFinding finding, string tool) =>
    [
        ("kind", KindOf(finding)),
        ("path", finding.Path ?? ""),
        ("related", finding.RelatedPath ?? ""),
        ("size", finding.Size is { } size ? Formats.FileSize(size) : ""),
        ("tool", tool),
        ("files", RuntimeFile.MaxPerPackage),
        ("notices", ThirdPartyNotice.MaxPerPackage),
        ("arguments", ModuleRun.MaxArgs),
        ("characters", ModuleRun.MaxArgLength),
    ];

    // The creator reports the game's own folder as an overlap too, but it is the likelier slip and gets words of its own.
    private static string Reason(CreatorBlock block, string gameFolder) =>
        block.Reason == CreatorBlockReason.FoldersOverlap && block.Path is { } path && PathComparison.AreSame(path, gameFolder)
            ? "GameFolder"
            : block.Reason.ToString();
}
