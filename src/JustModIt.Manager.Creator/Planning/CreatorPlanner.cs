using System.Collections.Immutable;
using System.Globalization;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Rules;

namespace JustModIt.Manager.Creator.Planning;

/// <summary>A compared file with what the package does with it.</summary>
/// <param name="File">The file as the comparison found it.</param>
/// <param name="Choice">The author's choice, or the detected one.</param>
/// <param name="Choices">What the author may choose for the file; the first one is the detected choice.</param>
/// <param name="Reason">Why the package holds the file; null when it leaves the file out.</param>
public sealed record ReviewEntry(ComparedFile File, FileChoice Choice, ValueList<FileChoice> Choices, OperationReason? Reason)
{
    public FileChoice DefaultChoice => Choices[0];

    public bool IsChangedByAuthor => Choice != DefaultChoice;

    /// <summary>The choice that puts the file into the package: the detected one, else the first of the others.</summary>
    public FileChoice Including => DefaultChoice == FileChoice.Skip ? Choices[1] : DefaultChoice;
}

/// <summary>What the author reviews before a build.</summary>
/// <param name="Entries">
/// The compared files with their choices, by path; in advanced mode only the author's files that no step takes.
/// </param>
/// <param name="Plan">The checked plan, in both modes.</param>
public sealed record CreatorReview(ValueList<ReviewEntry> Entries, PackagePlan Plan);

/// <summary>
/// Turns a comparison and the author's project into a checked plan. It runs again after every edit, so it reads only what the
/// comparison could not tell, once for all passes over it: a file's header or version, and a game's file set against the store's list.
/// </summary>
public static class CreatorPlanner
{
    /// <summary>Plans one package of a project for one version of the game over a comparison.</summary>
    /// <param name="comparison">The folders as last compared.</param>
    /// <param name="project">What the project's packages share: the metadata, notices and acknowledgements.</param>
    /// <param name="part">The author's choices and steps for the package.</param>
    /// <param name="version">The version of the game, which decides the steps limited to some versions.</param>
    /// <param name="options">The app's limits and hosting rules.</param>
    /// <param name="keptPaths">
    /// The game's paths that an undone test left as the package's software wrote them, by the app's records; null for none.
    /// </param>
    /// <param name="basePlan">The plan of the base on the same version, whose package installs before an add-on's; null for the base.</param>
    /// <param name="storeUpdatedAt">When the store last installed or updated the version's game; null when unknown.</param>
    public static CreatorReview Plan(FolderComparison comparison, CreatorProject project, ProjectPart part, ProjectVersion version,
        CreatorOptions options, IReadOnlySet<string>? keptPaths = null, PackagePlan? basePlan = null, DateTimeOffset? storeUpdatedAt = null)
    {
        var (entries, operations) = part.Mode == CreatorMode.Advanced
            ? ([], [.. Operations(part.Steps, version, OperationReason.Step, comparison.Game)])
            : Simple(comparison, part, version);
        var carried = HostingRules.ToolsOf(comparison, operations, options.Rules, project.ToolChoices);
        var (resolved, findings, runtime) = PlanReplay.Run(comparison, operations,
            Declarations(comparison, part, version, entries, carried, options.Rules), keptPaths, basePlan?.Operations);
        findings.AddRange(part.Mode == CreatorMode.Simple
            ? RenamesNotReplaced(comparison, resolved)
            : RenamesOfWrittenFiles(comparison, resolved));
        if (part.Mode == CreatorMode.Simple)
        {
            // A step names its source, while simple mode knows a file only by its path, and which of the two is the author's work no plan can tell.
            findings.AddRange(comparison.Files.Where(file => file.AuthorPath is not null).GroupBy(file => file.Path, PackagePath.Comparer)
                .Where(files => files.Skip(1).Any())
                .Select(files => new PlanFinding(FindingKind.AuthorFilesOnOnePath, files.First().AuthorPath) { RelatedPath = files.Last().AuthorPath }));
        }

        findings.AddRange(ChangedAfterStoreInstall(comparison, resolved, storeUpdatedAt));
        findings.AddRange(ChangedStoreFiles(comparison, resolved, options.Rules));
        findings.AddRange(HostingRules.Check(comparison, resolved, options.Rules, project.ToolChoices));
        findings.AddRange(HostingRules.CheckRuntime(comparison, runtime, resolved, options.Rules));
        findings.AddRange(NotFromStore(comparison, entries, resolved));
        if (part.Mode == CreatorMode.Advanced)
        {
            entries = OutsideSteps(comparison, part, version);
            findings.AddRange(entries.Select(entry => new PlanFinding(FindingKind.OutsideSteps, entry.File.Path)
            {
                Size = entry.File.Author?.Size,
                IsAcknowledged = part.IsLeftOut(entry.File.Path),
            }));
        }

        var tools = findings.Where(finding => finding.Kind == FindingKind.ThirdPartyTool).Select(finding => finding.ToolId!).ToList();
        var libraries = findings.Where(finding => finding.Kind == FindingKind.AddedLibrary)
            .Select(finding => (Path: finding.Path!, Notice: project.LibraryNoticeOf(finding.Path!)))
            .Where(library => library.Notice is not null).ToList();
        var modules = findings.Where(finding => finding.Kind == FindingKind.StepModule)
            .ToDictionary(finding => finding.Path!, finding => project.LibraryNoticeOf(finding.Path!) is { IsComplete: true } notice ? NoticeOf(finding.Path!, notice) : null);
        // Notices still to be filled in count too: each one blocks the build until it is complete anyway.
        if (tools.Count + libraries.Count + modules.Count > ThirdPartyNotice.MaxPerPackage)
        {
            findings.Add(new PlanFinding(FindingKind.TooManyThirdPartyNotices));
        }

        var carriesCode = tools.Count > 0 || HostingRules.CarriesCode(comparison, resolved, options.Rules);
        if (runtime.Count > 0 && !carriesCode)
        {
            findings.Add(new PlanFinding(FindingKind.RuntimeWithoutCode));
        }

        var folders = RuntimeFolders(comparison, carried, resolved, runtime, options.Rules);
        var layout = comparison.Game.Layout;
        var format = PackageFormatDecision.For(resolved, layout, carriesThirdPartyTools: tools.Count > 0 || libraries.Count > 0,
            declaresRuntimeFiles: runtime.Count > 0 || folders.Count > 0);
        findings.AddRange(PackageChecks(resolved, format, layout, project.Metadata, options));
        var plan = new PackagePlan
        {
            GameDirectory = comparison.GameDirectory,
            AuthorDirectory = comparison.AuthorDirectory,
            Operations = [.. resolved],
            Layout = layout,
            Format = format,
            Findings = [.. findings.Select(finding => Acknowledge(finding, project, options.Rules))],
            Metadata = project.Metadata,
            ThirdPartyNotices =
            [
                .. tools.Select(tool => NoticeOf(tool, project, options.Rules)).OfType<ThirdPartyNotice>(),
                .. libraries.Where(library => library.Notice!.IsComplete).Select(library => NoticeOf(library.Path, library.Notice!) with { Paths = [layout.ToGame(library.Path)] }),
                .. modules.Values.OfType<ThirdPartyNotice>(),
            ],
            ModuleNotices = new(modules.Where(module => module.Value is not null).ToImmutableDictionary(module => module.Key, module => module.Value!.Name)),
            Compared = comparison.Files,
            RuntimeFiles = [.. runtime],
            RuntimeFolders = [.. folders],
            Tools = [.. carried],
            CarriesCode = carriesCode,
        };
        return new CreatorReview([.. entries], plan);
    }

    // The author's list first, then the files of the comparison chosen as changed while the game runs, then what the presets
    // of the tools the package carries name, each path once; a path the author's list holds twice stays twice, so the replay
    // can say so. A preset's file is one the tool creates, so a game that holds it ran the tool before, and a file the store does
    // not ship is one the software creates for players, also where the author found it in the game.
    private static List<RuntimeDeclaration> Declarations(FolderComparison comparison, ProjectPart part, ProjectVersion version,
        List<ReviewEntry> entries, List<PlannedTool> tools, HostingRuleSet rules)
    {
        List<RuntimeDeclaration> declarations =
        [
            .. part.RuntimeFiles.Where(file => IsOn(file.Only, version))
                .Select(file => new RuntimeDeclaration(comparison.Game.Spell(file.Path),
                    comparison.Game.TryGetUnlisted(file.Path, out _) ? RuntimeFileKind.CreatesFile : file.Kind, FromChoice: false)),
        ];
        var listed = declarations.Select(declaration => declaration.Path).ToHashSet(PackagePath.Comparer);
        foreach (var entry in entries.Where(entry => entry.Choice == FileChoice.Runtime && listed.Add(entry.File.Path)))
        {
            var kind = entry.File.Difference == FileDifference.Changed ? RuntimeFileKind.ChangesGameFile : RuntimeFileKind.CreatesFile;
            declarations.Add(new RuntimeDeclaration(entry.File.Path, kind, FromChoice: true));
        }

        foreach (var tool in tools)
        {
            foreach (var file in RuleOf(tool, rules).RuntimeFiles.Select(file => comparison.Game.Spell(PresetPath(tool, file))).Where(listed.Add))
            {
                declarations.Add(new RuntimeDeclaration(file, RuntimeFileKind.CreatesFile, FromChoice: false) { Tool = tool.Id });
            }
        }

        return declarations;
    }

    // A folder the package itself writes into holds the package's files, which its uninstall takes back anyway, and the
    // tool's files there would go with a declaration.
    private static List<string> RuntimeFolders(FolderComparison comparison, List<PlannedTool> tools, IReadOnlyList<PlannedOperation> operations,
        IReadOnlyList<PlannedRuntimeFile> runtime, HostingRuleSet rules) =>
    [
        .. tools.SelectMany(tool => RuleOf(tool, rules).RuntimeFolders.Select(folder => comparison.Game.Spell(PresetPath(tool, folder))))
            .Where(folder => PackagePath.IsValid(folder)
                && !operations.SelectMany(operation => operation.Writes)
                    .Any(path => path.StartsWith(folder + PackagePath.Separator, StringComparison.OrdinalIgnoreCase))
                && !runtime.Any(file => PackagePath.Comparer.Equals(file.Path, folder)))
            .Distinct(PackagePath.Comparer),
    ];

    // A store writes a game's files before it records the install, so only a file written well after that is someone else's,
    // such as a loader's configuration from an earlier run of the game, which a fresh copy does not hold.
    private static readonly TimeSpan StoreWriteSlack = TimeSpan.FromHours(1);

    private static IEnumerable<PlanFinding> ChangedAfterStoreInstall(FolderComparison comparison, List<PlannedOperation> operations,
        DateTimeOffset? storeUpdatedAt)
    {
        if (storeUpdatedAt is not { } updated)
        {
            yield break;
        }

        foreach (var (index, path) in operations.Index().SelectMany(found => PathsOf(found.Item).Select(path => (found.Index, path))))
        {
            if (comparison.Game.TryGetFile(path, out var file) && comparison.Game.CounterpartAt(file.Path).Shipped.Count == 0
                && file.Stamp.LastWriteTime > updated + StoreWriteSlack)
            {
                yield return new PlanFinding(FindingKind.ChangedAfterStoreInstall, file.Path)
                {
                    OperationIndex = index,
                    StepIndex = operations[index].StepIndex,
                    AcknowledgementKey = AcknowledgementKeys.For(FindingKind.ChangedAfterStoreInstall, file.Path,
                        file.Stamp.LastWriteTime.UtcTicks.ToString(CultureInfo.InvariantCulture)),
                };
            }
        }

        static IEnumerable<string> PathsOf(PlannedOperation operation) => operation.Kind switch
        {
            OperationKind.Patch or OperationKind.Delete => [operation.Path],
            OperationKind.Rename => [operation.From!],
            OperationKind.Custom => operation.Item!.Inputs.Select(input => input.Path),
            _ => [],
        };
    }

    // Told by the file the patch or the custom step is made from, which an earlier step may have renamed.
    private static IEnumerable<PlanFinding> ChangedStoreFiles(FolderComparison comparison, List<PlannedOperation> operations, HostingRuleSet rules)
    {
        foreach (var (index, original) in operations.Index().SelectMany(found => found.Item.Originals.Select(original => (found.Index, original))))
        {
            if (PathComparison.IsWithin(comparison.GameDirectory, original.FullPath)
                && comparison.Game.TryGetFile(comparison.Game.Layout.ToPackage(PackagePath.FromFullPath(comparison.GameDirectory, original.FullPath)), out var file)
                && comparison.ContentOf(file) == GameContent.Altered)
            {
                yield return new PlanFinding(FindingKind.ChangedStoreFile, file.Path)
                {
                    Size = file.Stamp.Size,
                    IsProgram = HostingRules.IsProgram(comparison, file, rules),
                    OperationIndex = index,
                    StepIndex = operations[index].StepIndex,
                };
            }
        }
    }

    // Worth knowing and nothing to accept: a cache the game makes and a mod's file look alike here, and only the author can tell them apart.
    private static IEnumerable<PlanFinding> NotFromStore(FolderComparison comparison, List<ReviewEntry> entries, List<PlannedOperation> operations)
    {
        foreach (var (index, operation) in operations.Index())
        {
            if (operation is { Kind: OperationKind.Copy, SourceFile: { } source } && comparison.Game.TryGetUnlisted(operation.Path, out _))
            {
                yield return new PlanFinding(FindingKind.NotFromStore, operation.Path)
                {
                    Size = source.Stamp.Size,
                    OperationIndex = index,
                    StepIndex = operation.StepIndex,
                };
            }
        }

        foreach (var file in entries.Where(entry => entry.Choice == FileChoice.Skip).Select(entry => entry.File)
            .Where(file => file.RepeatsUnlisted || file.RepeatsOtherVersion))
        {
            yield return new PlanFinding(file.RepeatsUnlisted ? FindingKind.LeftOutNotFromStore : FindingKind.LeftOutLikeOtherVersion, file.Path)
            {
                Size = file.Author?.Size,
            };
        }
    }

    // What simple mode would put into the package, or ask about, that no step does. The paths that steps write and the files the software
    // changes count as taken, since the author's file there is accounted for.
    private static List<ReviewEntry> OutsideSteps(FolderComparison comparison, ProjectPart part, ProjectVersion version)
    {
        var taken = part.Steps.Where(step => IsOn(step.Only, version)).SelectMany(PathsOf)
            .Concat(part.RuntimeFiles.Where(file => IsOn(file.Only, version)).Select(file => file.Path)).ToHashSet(PackagePath.Comparer);
        return [.. Simple(comparison, part with { ExtraSteps = part.Steps }, version).Entries.Where(entry => entry.File.AuthorPath is { } source
            && entry.Choices.Any(choice => choice != FileChoice.Skip) && !IsTaken(source) && !IsTaken(entry.File.Path))];

        // A custom step may take a whole folder.
        bool IsTaken(string path) => taken.Contains(path) || (path.LastIndexOf(PackagePath.Separator) is > 0 and var end && IsTaken(path[..end]));

        static IEnumerable<string> PathsOf(ProjectStep step) => step switch
        {
            CopyFileStep copy => [copy.Source, copy.Path],
            PatchFileStep patch => [patch.Source, patch.Path],
            RenameFileStep rename => [rename.To],
            CustomStep custom => custom.Sources.Concat(custom.Items.SelectMany(item => item.Files)
                .Where(file => file.Key.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal)).Select(file => file.Value)),
            _ => [],
        };
    }

    private static ThirdPartyTool RuleOf(PlannedTool tool, HostingRuleSet rules) => rules.ThirdPartyTools.First(rule => rule.Id == tool.Id);

    private static string PresetPath(PlannedTool tool, string path) =>
        tool.Folder.Length == 0 ? path : tool.Folder + PackagePath.Separator + path;

    /// <summary>What keeps a path the author types from being declared as a file the package's software writes.</summary>
    /// <param name="path">The game-relative path as typed.</param>
    /// <param name="options">Name the app's own folder in the game.</param>
    /// <returns>The finding the plan would report for the path; null when nothing keeps it.</returns>
    public static FindingKind? RuntimePathProblem(string path, CreatorOptions options)
    {
        return PlanReplay.RuntimePathProblem(path, options.HiddenFolderName);
    }

    // The site takes another author's code only with its licence and source, so no plain acknowledgement stands in for
    // them. The author's own library needs neither, but once the author adds them they are taken whole, as a tool's.
    private static PlanFinding Acknowledge(PlanFinding finding, CreatorProject project, HostingRuleSet rules) => finding switch
    {
        { Kind: FindingKind.AddedLibrary } => project.LibraryNoticeOf(finding.Path!) is { } library
            ? finding with
            {
                AcknowledgementKey = AcknowledgementKeys.For(FindingKind.AddedLibrary, finding.Path!),
                IsAcknowledged = library.IsComplete,
            }
            : finding,
        { Kind: FindingKind.StepModule } => finding with { IsAcknowledged = project.LibraryNoticeOf(finding.Path!)?.IsComplete == true },
        { AcknowledgementKey: null } => finding,
        { Kind: FindingKind.ThirdPartyTool } => finding with { IsAcknowledged = CompleteNotice(finding.ToolId!, project, rules) is not null },
        _ => finding with { IsAcknowledged = project.Acknowledged.Contains(finding.AcknowledgementKey) },
    };

    // The author's notice, once there is one, else the licence and source the rules know for the tool.
    private static ToolNotice? CompleteNotice(string toolId, CreatorProject project, HostingRuleSet rules) =>
        project.ToolNotices.FirstOrDefault(notice => notice.ToolId == toolId) is { } own
            ? own.IsComplete ? own : null
            : rules.ThirdPartyTools.FirstOrDefault(tool => tool.Id == toolId)?.Preset;

    // Names no paths: the rules tell a tool by its folder and loader names, which also hold the author's own plugins, so
    // the creator cannot tell which files the tool's licence covers.
    private static ThirdPartyNotice? NoticeOf(string toolId, CreatorProject project, HostingRuleSet rules) =>
        CompleteNotice(toolId, project, rules) is { } notice
            ? new ThirdPartyNotice
            {
                Name = rules.ThirdPartyTools.First(tool => tool.Id == toolId).Name,
                License = notice.License.Trim(),
                SourceUrl = notice.SourceUrl.Trim(),
            }
            : null;

    // The file of a library or a module is all the creator knows of the tool, so it names the notice unless the author names the tool.
    private static ThirdPartyNotice NoticeOf(string path, LibraryNotice library) => new()
    {
        Name = string.IsNullOrWhiteSpace(library.Name) ? LibraryNotice.NameAfterFile(path) : library.Name.Trim(),
        License = library.License.Trim(),
        SourceUrl = library.SourceUrl.Trim(),
    };

    // The author's extra steps run first, then renames and deletions, then the files in path order, so a game file can
    // be renamed away and replaced, as a proxy library needs.
    private static (List<ReviewEntry> Entries, List<PlannedOperation> Operations) Simple(FolderComparison comparison,
        ProjectPart part, ProjectVersion version)
    {
        var extra = Operations(part.ExtraSteps, version, OperationReason.AddedStep, comparison.Game).ToList();
        var renamedAway = extra.Where(operation => operation.Kind == OperationKind.Rename).Select(operation => operation.From!)
            .ToHashSet(PackagePath.Comparer);
        var entries = new Dictionary<string, ReviewEntry>(PackagePath.Comparer);
        // Renames go first: whether a game file stays in place decides what may happen to its changed version.
        foreach (var file in comparison.Files.Where(file => file.RenameFrom is not null))
        {
            var entry = Entry(file, part, renamed: false, FileChoice.Rename, FileChoice.Copy, FileChoice.Runtime, FileChoice.Skip);
            entries[file.Path] = entry;
            if (entry.Choice == FileChoice.Rename)
            {
                renamedAway.Add(file.RenameFrom!);
            }
        }

        foreach (var file in comparison.Files.Where(file => file.RenameFrom is null))
        {
            var renamed = renamedAway.Contains(file.Path);
            var entry = file.Difference switch
            {
                FileDifference.New => Entry(file, part, renamed, FileChoice.Copy, FileChoice.Runtime, FileChoice.Skip),
                // A patch needs its original in place, and the rename has moved it.
                FileDifference.Changed when renamed => Entry(file, part, renamed, FileChoice.Copy, FileChoice.Runtime, FileChoice.Skip),
                FileDifference.Changed => Entry(file, part, renamed, FileChoice.Patch, FileChoice.Copy, FileChoice.Runtime, FileChoice.Skip),
                FileDifference.Identical when file.RepeatsUnlisted => Entry(file, part, renamed, FileChoice.Skip, FileChoice.Copy),
                FileDifference.Identical => Entry(file, part, renamed, FileChoice.Skip),
                _ when renamed => null,
                _ => Entry(file, part, renamed, FileChoice.Skip, FileChoice.Delete),
            };
            if (entry is not null)
            {
                entries[file.Path] = entry;
            }
        }

        var ordered = comparison.Files.Select(file => entries.GetValueOrDefault(file.Path)).OfType<ReviewEntry>().Distinct().ToList();
        var operations = extra
            .Concat(ordered.Where(entry => entry.Choice == FileChoice.Rename).Select(OperationOf))
            .Concat(ordered.Where(entry => entry.Choice == FileChoice.Delete).Select(OperationOf))
            .Concat(ordered.Where(entry => entry.Choice is FileChoice.Copy or FileChoice.Patch).Select(OperationOf))
            .ToList();
        return (ordered, operations);
    }

    // renamed: the package renames the game's file at this path away. A file that another version has too stays out until the author
    // chooses anything for it, and then goes in as the choices that are left allow.
    private static ReviewEntry Entry(ComparedFile file, ProjectPart part, bool renamed, params ReadOnlySpan<FileChoice> choices)
    {
        var isChosen = part.Choices.TryGetValue(file.Path, out var chosen);
        var choice = isChosen && choices.Contains(chosen) ? chosen
            : file.RepeatsOtherVersion && !isChosen ? FileChoice.Skip
            : choices[0];
        ValueList<FileChoice> offered = file.RepeatsOtherVersion ? [FileChoice.Skip, .. choices.ToArray().Where(other => other != FileChoice.Skip)] : [.. choices];
        return new ReviewEntry(file, choice, offered, ReasonFor(file.Difference, choice, renamed));
    }

    private static OperationReason? ReasonFor(FileDifference difference, FileChoice choice, bool renamed) => (difference, choice) switch
    {
        (_, FileChoice.Rename) => OperationReason.RenamedGameFile,
        (_, FileChoice.Delete) => OperationReason.RemovedFile,
        (_, FileChoice.Patch) => OperationReason.ChangedFile,
        (FileDifference.Changed, FileChoice.Copy) => renamed ? OperationReason.OriginalRenamedAway : OperationReason.ReplacedFile,
        (_, FileChoice.Copy) => OperationReason.NewFile,
        _ => null,
    };

    private static PlannedOperation OperationOf(ReviewEntry entry) => entry.Choice switch
    {
        FileChoice.Rename => new PlannedOperation
        {
            Kind = OperationKind.Rename, From = entry.File.RenameFrom, Path = entry.File.Path, Reason = entry.Reason!.Value,
        },
        FileChoice.Delete => new PlannedOperation { Kind = OperationKind.Delete, Path = entry.File.Path, Reason = entry.Reason!.Value },
        _ => new PlannedOperation
        {
            Kind = entry.Choice == FileChoice.Patch ? OperationKind.Patch : OperationKind.Copy,
            Path = entry.File.Path,
            Source = entry.File.AuthorPath,
            Reason = entry.Reason!.Value,
        },
    };

    // A step limited to other versions is left out, and the others keep their numbers, so a finding names the step the author
    // sees.
    private static IEnumerable<PlannedOperation> Operations(ValueList<ProjectStep> steps, ProjectVersion version, OperationReason reason,
        GameIndex game) =>
        steps.Select((step, index) => (Step: step, Index: index))
            .Where(item => IsOn(item.Step.Only, version))
            .SelectMany(item => item.Step is CustomStep custom ? ToOperations(custom, reason, item.Index, game) : [ToOperation(item.Step, reason, item.Index, game)]);

    private static bool IsOn(ValueList<GameKey> only, ProjectVersion version) => only.Count == 0 || only.Contains(version.Game.Key);

    // A step without items is an operation as well, so the plan can say that it makes no file.
    private static IEnumerable<PlannedOperation> ToOperations(CustomStep step, OperationReason reason, int index, GameIndex game) =>
        step.Items.DefaultIfEmpty(new StepItem()).Select((item, place) => new PlannedOperation
        {
            Kind = OperationKind.Custom,
            Path = game.Spell(item.Files.Where(file => file.Key.StartsWith(StepItem.OutputPrefix, StringComparison.Ordinal))
                .OrderBy(file => file.Key, StringComparer.Ordinal).Select(file => file.Value).FirstOrDefault(string.Empty)),
            Reason = reason,
            StepIndex = index,
            Item = new PlannedItem(place, step.Title, item),
        });

    private static PlannedOperation ToOperation(ProjectStep step, OperationReason reason, int index, GameIndex game) => step switch
    {
        CopyFileStep copy => new PlannedOperation
        {
            Kind = OperationKind.Copy, Source = copy.Source, Path = game.Spell(copy.Path), Reason = reason, StepIndex = index,
        },
        PatchFileStep patch => new PlannedOperation
        {
            Kind = OperationKind.Patch, Source = patch.Source, Path = game.Spell(patch.Path), Reason = reason, StepIndex = index,
        },
        RenameFileStep rename => new PlannedOperation
        {
            Kind = OperationKind.Rename, From = game.Spell(rename.From), Path = game.Spell(rename.To), Reason = reason,
            StepIndex = index,
        },
        DeleteFileStep delete => new PlannedOperation
        {
            Kind = OperationKind.Delete, Path = game.Spell(delete.Path), Reason = reason, StepIndex = index,
        },
        _ => throw new ArgumentException($"Unknown step {step.GetType().Name}.", nameof(step)),
    };

    // Renaming a game file that the author neither removed nor replaces leaves the game without it. That is right for
    // a file the author moved, and wrong for one the author only duplicated, which the comparison cannot tell apart.
    private static IEnumerable<PlanFinding> RenamesNotReplaced(FolderComparison comparison, List<PlannedOperation> operations)
    {
        var removed = comparison.Files.Where(file => file.Difference == FileDifference.Missing).Select(file => file.Path)
            .ToHashSet(PackagePath.Comparer);
        for (var i = 0; i < operations.Count; i++)
        {
            var rename = operations[i];
            if (rename.Reason != OperationReason.RenamedGameFile || removed.Contains(rename.From!)
                || operations.Skip(i + 1).Any(later => later.HasPayload && PackagePath.Comparer.Equals(later.Path, rename.From)))
            {
                continue;
            }

            yield return new PlanFinding(FindingKind.RenamedFileNotReplaced, rename.Path)
            {
                RelatedPath = rename.From,
                OperationIndex = i,
                AcknowledgementKey = AcknowledgementKeys.For(FindingKind.RenamedFileNotReplaced, rename.From!, rename.Path),
            };
        }
    }

    // A rename of a game file that an earlier step copied over takes the author's file instead of the game's original,
    // which the author most likely meant to set aside first. Only the first step at that path finds the original there,
    // and a file new to the game has none. A patch needs the original in place, so patching and then renaming is no
    // mistake: it gives what renaming and then patching the new name gives.
    private static IEnumerable<PlanFinding> RenamesOfWrittenFiles(FolderComparison comparison, List<PlannedOperation> operations)
    {
        for (var i = 0; i < operations.Count; i++)
        {
            if (operations[i] is { Kind: OperationKind.Rename, From: { } from, Original: { } original } rename
                && PathComparison.IsWithin(comparison.AuthorDirectory, original.FullPath)
                && operations.Take(i).FirstOrDefault(earlier => PackagePath.Comparer.Equals(earlier.Path, from)
                    || PackagePath.Comparer.Equals(earlier.From, from)) is { Replaces: not null } writer)
            {
                yield return new PlanFinding(FindingKind.RenameOfWrittenFile, from)
                {
                    OperationIndex = i,
                    StepIndex = rename.StepIndex,
                    MoveBefore = writer.StepIndex,
                };
            }
        }
    }

    private static IEnumerable<PlanFinding> PackageChecks(List<PlannedOperation> operations, PackageFormatDecision format,
        FolderLayout layout, PackageMetadata metadata, CreatorOptions options)
    {
        if (format.EntryCount(operations) > options.Limits.MaxEntries)
        {
            yield return new PlanFinding(FindingKind.TooManyFiles);
        }

        if (PackageFormatDecision.WholeBytes(operations) > options.Limits.MaxUncompressedBytes
            || operations.SelectMany(operation => operation.Item?.Modules ?? []).Distinct().Sum(module => module.File.Stamp.Size) > PackageModule.MaxTotalSize)
        {
            yield return new PlanFinding(FindingKind.PackageTooLarge);
        }

        // An entry name is longer than its game path, and the app refuses entries whose names are no valid paths.
        for (var i = 0; i < operations.Count; i++)
        {
            var operation = operations[i];
            var isTooLong = operation.HasPayload && PackagePath.IsValid(operation.Path)
                && !PackagePath.IsValid(format.EntryFor(operation with { Path = layout.ToGame(operation.Path) }));
            var stepFile = operation.Item?.Entries.Select(file => file.Entry).FirstOrDefault(entry => !PackagePath.IsValid(entry));
            if (isTooLong || stepFile is not null)
            {
                yield return new PlanFinding(FindingKind.InvalidPath, stepFile ?? operation.Path)
                {
                    OperationIndex = i,
                    StepIndex = operation.StepIndex,
                };
            }
        }

        if (format.Kind != PackageKind.Manifest)
        {
            yield break;
        }

        if (string.IsNullOrWhiteSpace(metadata.Title))
        {
            yield return new PlanFinding(FindingKind.MissingTitle);
        }

        if (string.IsNullOrWhiteSpace(metadata.Version))
        {
            yield return new PlanFinding(FindingKind.MissingVersion);
        }
    }
}
