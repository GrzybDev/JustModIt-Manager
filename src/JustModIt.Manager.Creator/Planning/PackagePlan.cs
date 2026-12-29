using System.Globalization;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Steps;

namespace JustModIt.Manager.Creator.Planning;

/// <summary>Why a package takes the format it does.</summary>
public enum FormatReason
{
    /// <summary>It only writes files, so a plain archive that players can also unpack by hand holds it.</summary>
    CopiesOnly,

    /// <summary>Only the app can apply a patch.</summary>
    PatchesFiles,

    /// <summary>Only the app can rename game files.</summary>
    RenamesFiles,

    /// <summary>Only the app can delete game files.</summary>
    DeletesFiles,

    /// <summary>Only the app can run the modules that make files on the player's computer.</summary>
    RunsModules,

    /// <summary>
    /// The app tells the kinds apart by content, and a plain archive of these files could be taken for a damaged manifest
    /// package: it has a <c>manifest.json</c> at its root, or nothing outside a manifest package's payload folders.
    /// </summary>
    ReadsAsManifestPackage,

    /// <summary>It carries a third-party tool, whose licence and source only a manifest can name.</summary>
    CarriesThirdPartyNotices,

    /// <summary>It names files its software changes while the game runs, which only a manifest can name.</summary>
    DeclaresRuntimeFiles,
}

public sealed record PackageFormatDecision(PackageKind Kind, ValueList<FormatReason> Reasons)
{
    /// <summary>
    /// The archive entries a package of this format holds: one per payload, each file of custom steps once, the list of pieces of
    /// each item that has one, and the manifest.
    /// </summary>
    /// <param name="operations">The plan's operations.</param>
    public int EntryCount(IReadOnlyList<PlannedOperation> operations) =>
        operations.Count(operation => operation.HasPayload) + StepEntries(operations).Count()
        + operations.Count(operation => operation.Item?.ModulePaths.ContainsKey(StepParts.Variable) == true) + (Kind == PackageKind.Manifest ? 1 : 0);

    /// <summary>The archive entries that hold the author's files of custom steps, each once.</summary>
    /// <param name="operations">The plan's operations.</param>
    internal static IEnumerable<(string Entry, FileReference File)> StepEntries(IEnumerable<PlannedOperation> operations) =>
        operations.SelectMany(operation => operation.Item?.Entries ?? []).DistinctBy(file => file.Entry, PackagePath.Comparer);

    /// <summary>The bytes of the author's files a package holds whole.</summary>
    /// <param name="operations">The plan's operations.</param>
    internal static long WholeBytes(IReadOnlyList<PlannedOperation> operations) =>
        operations.Where(operation => operation.Kind == OperationKind.Copy).Sum(operation => operation.SourceFile?.Stamp.Size ?? 0)
        + StepEntries(operations).Sum(file => file.File.Stamp.Size);

    /// <summary>The format the operations need, with every reason for it.</summary>
    /// <param name="operations">The plan's operations, in order.</param>
    /// <param name="layout">Where the project's folders lie on the game, which is where the package holds its files.</param>
    /// <param name="carriesThirdPartyTools">The package carries a tool that needs a <see cref="ToolNotice"/>.</param>
    /// <param name="declaresRuntimeFiles">The package names files its software changes while the game runs.</param>
    public static PackageFormatDecision For(IReadOnlyList<PlannedOperation> operations, FolderLayout layout, bool carriesThirdPartyTools,
        bool declaresRuntimeFiles)
    {
        List<FormatReason> reasons =
        [
            .. operations.Select(operation => operation.Kind switch
                {
                    OperationKind.Patch => FormatReason.PatchesFiles,
                    OperationKind.Rename => FormatReason.RenamesFiles,
                    OperationKind.Delete => FormatReason.DeletesFiles,
                    OperationKind.Custom => FormatReason.RunsModules,
                    _ => (FormatReason?)null,
                })
                .OfType<FormatReason>()
                .Distinct()
                .Order(),
        ];
        // The operations say enough about a tool, so its notice is a reason only for a package that otherwise only copies.
        if (reasons.Count == 0 && carriesThirdPartyTools)
        {
            reasons.Add(FormatReason.CarriesThirdPartyNotices);
        }

        if (declaresRuntimeFiles)
        {
            reasons.Add(FormatReason.DeclaresRuntimeFiles);
        }

        if (reasons.Count > 0)
        {
            return new PackageFormatDecision(PackageKind.Manifest, [.. reasons]);
        }

        var paths = operations.Select(operation => layout.ToGame(operation.Path)).ToList();
        return paths.Contains(PackageLayout.ManifestEntry) || (paths.Count > 0 && paths.All(PackageLayout.IsPayload))
                ? new PackageFormatDecision(PackageKind.Manifest, [FormatReason.ReadsAsManifestPackage])
                : new PackageFormatDecision(PackageKind.Zip, [FormatReason.CopiesOnly]);
    }

    /// <summary>The archive entry that holds a copy's or a patch's payload; another payload of its path gets a number.</summary>
    /// <param name="operation">A copy or a patch.</param>
    /// <param name="number">Counts the payloads of one path from 1.</param>
    public string EntryFor(PlannedOperation operation, int number = 1)
    {
        var suffix = number > 1 ? "." + number.ToString(CultureInfo.InvariantCulture) : string.Empty;
        return operation.Kind == OperationKind.Patch
            ? PackageLayout.PatchesFolder + operation.Path + suffix + PackageLayout.PatchExtension
            : (Kind == PackageKind.Zip ? string.Empty : PackageLayout.FilesFolder) + operation.Path + suffix;
    }
}

/// <summary>An ordered, checked list of what the package does, the one source for its review, rules and build.</summary>
public sealed record PackagePlan
{
    /// <summary>Canonical.</summary>
    public required string GameDirectory { get; init; }

    /// <summary>Canonical.</summary>
    public required string AuthorDirectory { get; init; }

    /// <summary>In the project's layout, as is every path of the plan; <see cref="Layout"/> gives where they lie on the game.</summary>
    public required ValueList<PlannedOperation> Operations { get; init; }

    /// <summary>Where the project's folders lie on the game the package is built for.</summary>
    public FolderLayout Layout { get; init; }

    public required PackageFormatDecision Format { get; init; }

    public required ValueList<PlanFinding> Findings { get; init; }

    public required PackageMetadata Metadata { get; init; }

    /// <summary>What the manifest names: each tool and library the package carries whose notice the author completed.</summary>
    public ValueList<ThirdPartyNotice> ThirdPartyNotices { get; init; }

    /// <summary>The name in <see cref="ThirdPartyNotices"/> of each module of the author's, by its path in the author's folder.</summary>
    public ValueDictionary<string, string> ModuleNotices { get; init; }

    /// <summary>The game files the package's software writes while the game runs, which the manifest names.</summary>
    public ValueList<PlannedRuntimeFile> RuntimeFiles { get; init; }

    /// <summary>The game folders the package's software fills while the game runs, which the manifest names.</summary>
    public ValueList<string> RuntimeFolders { get; init; }

    /// <summary>The third-party tools the package carries.</summary>
    public ValueList<PlannedTool> Tools { get; init; }

    /// <summary>The package carries a program, such as a library, which may write files while the game runs.</summary>
    public bool CarriesCode { get; init; }

    /// <summary>The comparison's files, whose stamps a build records so a later look can tell what changed since.</summary>
    public ValueList<ComparedFile> Compared { get; init; }

    public bool CanBuild => !Findings.Any(finding => finding.BlocksBuild);

    /// <summary>The bytes of the author's files the package holds; null when it patches a file, whose size only a build tells.</summary>
    public long? CopiedBytes => Operations.Any(operation => operation.Kind == OperationKind.Patch) ? null : PackageFormatDecision.WholeBytes(Operations);
}
