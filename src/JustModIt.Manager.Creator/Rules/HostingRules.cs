using System.Globalization;
using System.IO.Enumeration;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Planning;

namespace JustModIt.Manager.Creator.Rules;

/// <summary>
/// Checks a plan against what the site hosts: the team's own work, never game files, store libraries or ways around
/// copy protection, so game files change only through patches, renames and deletions, which carry none of their content.
/// </summary>
internal static class HostingRules
{
    // A plugin of the ASI loaders, which load it as a library.
    private const string LoaderPluginExtension = ".asi";

    /// <summary>What the rules find in a plan's operations.</summary>
    /// <param name="comparison">The comparison the plan was made from.</param>
    /// <param name="operations">The resolved operations, in order.</param>
    /// <param name="rules">The rules to apply.</param>
    /// <param name="choices">The tool each file the author attributed belongs to, by game path; an empty id for none.</param>
    public static IEnumerable<PlanFinding> Check(FolderComparison comparison, IReadOnlyList<PlannedOperation> operations,
        HostingRuleSet rules, IReadOnlyDictionary<string, string> choices)
    {
        for (var i = 0; i < operations.Count; i++)
        {
            foreach (var finding in CheckOperation(comparison, operations[i], rules, choices))
            {
                yield return finding with { OperationIndex = i, StepIndex = operations[i].StepIndex };
            }
        }

        foreach (var tool in ToolsOf(comparison, operations, rules, choices))
        {
            var index = operations.Index().First(found => found.Item.Kind == OperationKind.Copy
                && PackagePath.Comparer.Equals(found.Item.Path, tool.Paths[0])).Index;
            yield return new PlanFinding(FindingKind.ThirdPartyTool, tool.Paths[0])
            {
                ToolId = tool.Id,
                OperationIndex = index,
                StepIndex = operations[index].StepIndex,
                AcknowledgementKey = AcknowledgementKeys.For(FindingKind.ThirdPartyTool, tool.Id),
            };
        }

        foreach (var (index, module) in operations.Index().SelectMany(found => (found.Item.Item?.Modules ?? []).Select(module => (found.Index, module.Module)))
            .DistinctBy(found => found.Module, PackagePath.Comparer))
        {
            yield return new PlanFinding(FindingKind.StepModule, module)
            {
                OperationIndex = index,
                StepIndex = operations[index].StepIndex,
                AcknowledgementKey = AcknowledgementKeys.For(FindingKind.StepModule, module),
            };
        }
    }

    /// <summary>The third-party tools the package carries, in the order their first files are copied.</summary>
    /// <param name="comparison">The comparison the plan was made from, which reads the version resources of the author's files.</param>
    /// <param name="operations">The operations, resolved or as planned.</param>
    /// <param name="rules">Name the tools.</param>
    /// <param name="choices">The tool each file the author attributed belongs to, by game path; an empty id for none.</param>
    public static List<PlannedTool> ToolsOf(FolderComparison comparison, IReadOnlyList<PlannedOperation> operations, HostingRuleSet rules,
        IReadOnlyDictionary<string, string> choices)
    {
        var copies = operations.Where(operation => operation.Kind == OperationKind.Copy).ToList();
        var carried = rules.ThirdPartyTools.Where(tool => copies.Any(copy => InFolderOf(tool, copy.Path)))
            .Select(tool => tool.Id).ToHashSet(StringComparer.Ordinal);
        var tools = new List<PlannedTool>();
        foreach (var copy in copies)
        {
            var description = Describe(comparison, copy, rules);
            if (ToolOf(copy.Path, rules, choices, carried, description) is not { } tool)
            {
                continue;
            }

            var recognized = description is not null && tool.Descriptions.Contains(description.Description, StringComparer.OrdinalIgnoreCase)
                ? description
                : null;
            var index = tools.FindIndex(found => found.Id == tool.Id);
            if (index < 0)
            {
                tools.Add(new PlannedTool(tool.Id, FolderOf(tool, copy.Path), [copy.Path], recognized));
            }
            else
            {
                tools[index] = tools[index] with { Paths = tools[index].Paths.Add(copy.Path), Recognized = tools[index].Recognized ?? recognized };
            }
        }

        return tools;
    }

    /// <summary>What the rules find in the files the package's software writes while the game runs.</summary>
    /// <param name="comparison">The comparison the plan was made from, which tells a program without an extension.</param>
    /// <param name="files">The declared files, in the plan's order.</param>
    /// <param name="operations">The resolved operations, which may write some of the files too.</param>
    /// <param name="rules">The rules to apply.</param>
    public static IEnumerable<PlanFinding> CheckRuntime(FolderComparison comparison, IReadOnlyList<PlannedRuntimeFile> files,
        IReadOnlyList<PlannedOperation> operations, HostingRuleSet rules)
    {
        for (var i = 0; i < files.Count; i++)
        {
            if (!PackagePath.IsValid(files[i].Path))
            {
                continue;
            }

            foreach (var finding in CheckRuntimeFile(comparison, files[i], operations, rules))
            {
                yield return finding with { RuntimeIndex = i };
            }
        }
    }

    /// <summary>Whether the package carries a program, the only thing that can change files while the game runs.</summary>
    /// <param name="comparison">The comparison the plan was made from, which tells a program without an extension.</param>
    /// <param name="operations">The resolved operations.</param>
    /// <param name="rules">Name the extensions of programs and libraries.</param>
    public static bool CarriesCode(FolderComparison comparison, IReadOnlyList<PlannedOperation> operations, HostingRuleSet rules) =>
        operations.Any(operation => operation.Kind is OperationKind.Copy or OperationKind.Rename
            && IsCode(comparison, operation.Path, operation.SourceFile ?? operation.Original, rules));

    /// <summary>Whether a patch carries most of its file, as one of an encrypted or recompressed archive does.</summary>
    /// <param name="rules">Hold the thresholds.</param>
    /// <param name="patchSize">In bytes.</param>
    /// <param name="targetSize">The patched file's size, in bytes.</param>
    public static bool IsLargePatch(HostingRuleSet rules, long patchSize, long targetSize) =>
        targetSize >= rules.LargePatchMinimumBytes && patchSize > targetSize * rules.LargePatchRatio;

    private static IEnumerable<PlanFinding> CheckOperation(FolderComparison comparison, PlannedOperation operation,
        HostingRuleSet rules, IReadOnlyDictionary<string, string> choices)
    {
        var description = operation.Kind == OperationKind.Copy ? Describe(comparison, operation, rules) : null;
        if (new[] { operation.From, operation.Path }.OfType<string>().Concat(operation.Writes)
                .FirstOrDefault(path => Matches(rules.StoreLibraries, GameIndex.NameOf(path))) is { } library)
        {
            yield return new PlanFinding(FindingKind.StoreLibrary, library);
        }

        if (operation.Kind != OperationKind.Patch && operation.Writes.FirstOrDefault(path => IsCircumvention(path, rules)) is { } circumvention)
        {
            yield return new PlanFinding(FindingKind.CircumventionFile, circumvention);
        }

        foreach (var file in operation.Item?.Payloads ?? [])
        {
            if (comparison.FindAuthorFile(file.Path) is { } compared
                && (compared.CopyOf ?? (compared.Difference == FileDifference.Identical ? compared.Path : null)) is { } copied)
            {
                yield return new PlanFinding(FindingKind.CopyOfGameFile, file.Path) { RelatedPath = copied };
            }
        }

        if (operation.Kind != OperationKind.Copy)
        {
            yield break;
        }

        var game = comparison.Game.TryGetFile(operation.Path, out var found) ? found : null;
        var size = operation.SourceFile?.Stamp.Size ?? operation.Replaces?.Stamp.Size ?? 0;
        if (game is not null && IsProgram(comparison, game, rules))
        {
            yield return new PlanFinding(FindingKind.WholeGameExecutable, operation.Path);
        }
        else if (operation.Source is { } source && comparison.FindAuthorFile(source)?.CopyOf is { } copyOf)
        {
            yield return new PlanFinding(FindingKind.CopyOfGameFile, operation.Path) { RelatedPath = copyOf };
        }
        else if (operation.Replaces is { } replaced)
        {
            yield return WholeGameFile(IsArchive(replaced.Path, replaced.Stamp.Size, rules), operation.Path, size);
        }
        // With its original renamed away, the file is the author's own, like a proxy library, unless it is an archive or
        // a large file: then most likely the game's, changed, with the original kept under another name by the author.
        else if (game is not null && IsArchive(game.Path, size, rules))
        {
            yield return WholeGameFile(isArchive: true, operation.Path, size);
        }
        else if (IsUnknownLibrary(operation.Path, rules, choices, description))
        {
            yield return new PlanFinding(FindingKind.AddedLibrary, operation.Path);
        }
    }

    private static IEnumerable<PlanFinding> CheckRuntimeFile(FolderComparison comparison, PlannedRuntimeFile file,
        IReadOnlyList<PlannedOperation> operations, HostingRuleSet rules)
    {
        var name = GameIndex.NameOf(file.Path);
        if (Matches(rules.StoreLibraries, name))
        {
            yield return new PlanFinding(FindingKind.StoreLibrary, file.Path);
        }

        if (IsCircumvention(file.Path, rules))
        {
            yield return new PlanFinding(FindingKind.CircumventionFile, file.Path);
        }

        if (Matches(rules.SaveNames, name) || FoldersOf(file.Path).Any(folder => Matches(rules.SaveNames, folder)))
        {
            yield return new PlanFinding(FindingKind.RuntimeSave, file.Path);
        }
        else if (IsCode(comparison, file.Path, file.GameFile, rules))
        {
            yield return new PlanFinding(FindingKind.RuntimeCode, file.Path)
            {
                AcknowledgementKey = AcknowledgementKeys.For(FindingKind.RuntimeCode, file.Path),
            };
        }
        // A settings file the package writes is the package's own, and goes back as the package left it anyway.
        else if (file.GameFile is { } game && rules.SettingsExtensions.Contains(Path.GetExtension(file.Path), StringComparer.OrdinalIgnoreCase)
            && !operations.Any(operation => operation.Writes.Contains(file.Path, PackagePath.Comparer)))
        {
            yield return new PlanFinding(FindingKind.RuntimeSettings, file.Path)
            {
                Size = game.Stamp.Size,
                AcknowledgementKey = AcknowledgementKeys.For(FindingKind.RuntimeSettings, file.Path,
                    game.Stamp.Size.ToString(CultureInfo.InvariantCulture)),
            };
        }
    }

    private static bool IsCode(FolderComparison comparison, string path, FileReference? file, HostingRuleSet rules) =>
        Path.GetExtension(path).Equals(LoaderPluginExtension, StringComparison.OrdinalIgnoreCase) || IsLibrary(path, rules)
        || IsProgram(comparison, path, file, rules);

    /// <summary>Whether a game's file is a program, which a package may only patch.</summary>
    /// <param name="comparison">The comparison the plan was made from, which tells a program without an extension.</param>
    /// <param name="game">The game's file.</param>
    /// <param name="rules">Name the extensions of programs.</param>
    public static bool IsProgram(FolderComparison comparison, GameFile game, HostingRuleSet rules) =>
        IsProgram(comparison, game.Path, new FileReference(game.FullPath, game.Stamp), rules);

    // Only a program without an extension has its file's header read.
    private static bool IsProgram(FolderComparison comparison, string path, FileReference? file, HostingRuleSet rules) =>
        Path.GetExtension(path) is { Length: > 0 } extension
            ? rules.ProgramExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)
            : file is not null && comparison.IsElf(file.FullPath, file.Stamp);

    internal static bool IsLibrary(string path, HostingRuleSet rules) =>
        rules.LibraryExtensions.Contains(ProgramNames.ExtensionOf(path), StringComparer.OrdinalIgnoreCase);

    private static PlanFinding WholeGameFile(bool isArchive, string path, long size)
    {
        var kind = isArchive ? FindingKind.WholeGameArchive : FindingKind.WholeGameFile;
        return new PlanFinding(kind, path)
        {
            Size = size,
            AcknowledgementKey = AcknowledgementKeys.For(kind, path, size.ToString(CultureInfo.InvariantCulture)),
        };
    }

    private static bool IsCircumvention(string path, HostingRuleSet rules) =>
        Matches(rules.CircumventionFiles, GameIndex.NameOf(path))
        || FoldersOf(path).Any(folder => Matches(rules.CircumventionFolders, folder));

    private static bool IsUnknownLibrary(string path, HostingRuleSet rules, IReadOnlyDictionary<string, string> choices,
        VersionDescription? description) =>
        PackagePath.IsValid(path) && IsLibrary(path, rules)
        && !Matches(rules.StoreLibraries, GameIndex.NameOf(path)) && !IsCircumvention(path, rules)
        && ToolOf(path, rules, choices, description: description) is null;

    // Only a library's version resource is read, the author's file a copy takes.
    private static VersionDescription? Describe(FolderComparison comparison, PlannedOperation copy, HostingRuleSet rules) =>
        !IsLibrary(copy.Path, rules) ? null
        : copy.SourceFile?.FullPath is { } full ? comparison.DescriptionOf(full)
        : copy.Source is { } source && comparison.FindAuthorFile(source) is { AuthorPath: { } authorPath }
            ? comparison.DescriptionOf(comparison.AuthorFullPath(authorPath))
            : null;

    private static bool IsArchive(string path, long size, HostingRuleSet rules) =>
        size >= rules.LargeFileBytes || rules.ArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // The author's word wins. Loaders load through the same proxy libraries (winhttp.dll is BepInEx's and MelonLoader's), so a
    // file several tools name belongs to the one its version resource names, else whose folder the package carries, else to one
    // known by its files alone, such as the ASI loader.
    private static ThirdPartyTool? ToolOf(string path, HostingRuleSet rules, IReadOnlyDictionary<string, string> choices,
        HashSet<string>? carried = null, VersionDescription? description = null)
    {
        if (choices.TryGetValue(path, out var chosen) && (chosen.Length == 0 || rules.ThirdPartyTools.Any(tool => tool.Id == chosen)))
        {
            return rules.ThirdPartyTools.FirstOrDefault(tool => tool.Id == chosen);
        }

        if (description is not null
            && rules.ThirdPartyTools.FirstOrDefault(tool => tool.Descriptions.Contains(description.Description, StringComparer.OrdinalIgnoreCase)) is { } described)
        {
            return described;
        }

        if (rules.ThirdPartyTools.FirstOrDefault(tool => InFolderOf(tool, path)) is { } inFolder)
        {
            return inFolder;
        }

        var named = rules.ThirdPartyTools.Where(tool => Matches(tool.Files, GameIndex.NameOf(path))).ToList();
        return named.Find(tool => carried?.Contains(tool.Id) == true) ?? named.Find(tool => tool.Folders.Count == 0) ?? named.FirstOrDefault();
    }

    private static bool InFolderOf(ThirdPartyTool tool, string path) =>
        FoldersOf(path).Any(folder => tool.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase));

    // The folder above the tool's own, else the one holding a file that told the tool.
    private static string FolderOf(ThirdPartyTool tool, string path)
    {
        var folders = FoldersOf(path);
        var own = Array.FindIndex(folders, folder => tool.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase));
        return string.Join(PackagePath.Separator, folders[..(own < 0 ? folders.Length : own)]);
    }

    private static bool Matches(IEnumerable<string> patterns, string name) =>
        patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));

    private static string[] FoldersOf(string path) => path.Split(PackagePath.Separator)[..^1];
}
