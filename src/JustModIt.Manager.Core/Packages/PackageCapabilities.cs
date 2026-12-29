using System.Collections.Frozen;
using JustModIt.Manager.Core.CustomSteps;

namespace JustModIt.Manager.Core.Packages;

/// <summary>
/// What a package may need from the app, such as an operation (<c>op:patch</c>) or the sandbox its modules run in
/// (<c>sandbox:wasi@1</c>); a manifest that omits <see cref="PackageManifest.Requires"/> needs those of the operations it uses.
/// </summary>
public static class PackageCapabilities
{
    public const string Copy = "copy";
    public const string Patch = "patch";
    public const string Rename = "rename";
    public const string Delete = "delete";
    public const string Custom = "custom";

    /// <summary>The package declares game files its software changes while the game runs (<see cref="PackageManifest.RuntimeFiles"/>).</summary>
    public const string RuntimeFiles = "runtime:files@1";

    /// <summary>The package declares folders its software fills while the game runs (<see cref="PackageManifest.RuntimeFolders"/>).</summary>
    public const string RuntimeFolders = "runtime:folders@1";

    /// <summary>The package's targets name where its folders lie on each game (<see cref="PackageTarget.Folders"/>).</summary>
    public const string TargetFolders = "targets:folders@1";

    /// <summary>The package's operations name the stores they run on (<see cref="PackageOperation.Only"/>).</summary>
    public const string TargetsOnly = "targets:only@1";

    /// <summary>The package's patches offer one patch per original (<see cref="PatchOperation.Alternatives"/>).</summary>
    public const string PatchAlternatives = "patch:alternatives@1";

    /// <summary>
    /// The sandbox that modules run in, which stands for all that decides the bytes they give, such as the files, clock and
    /// random numbers they see, so any change of those is another capability.
    /// </summary>
    public const string WasiSandbox = "sandbox:wasi@1";

    private const string OperationPrefix = "op:";

    /// <summary>Everything this version of the app can install.</summary>
    public static FrozenSet<string> Supported { get; } = FrozenSet.Create(StringComparer.Ordinal,
        [.. new[] { Copy, Patch, Rename, Delete, Custom }.Select(ForOperation), RuntimeFiles, RuntimeFolders, TargetFolders, TargetsOnly,
            PatchAlternatives, WasiSandbox, .. ModuleCatalogue.All.Select(module => ForModule(module.Id, module.Sha256))]);

    /// <summary>The capability an operation needs.</summary>
    /// <param name="type">The operation's type as the manifest names it, e.g. <c>patch</c>.</param>
    public static string ForOperation(string type) => OperationPrefix + type;

    /// <summary>What a package needs that names one of the app's own modules.</summary>
    /// <param name="id">The module's id.</param>
    /// <param name="sha256">The SHA-256 of its file in hex.</param>
    public static string ForModule(string id, string sha256) => $"module:{id}@{sha256.ToLowerInvariant()}";

    /// <summary>The capabilities a package with these operations needs, in a stable order, for its manifest.</summary>
    /// <param name="operations">The package's operations.</param>
    /// <param name="declaresFiles">The package declares files its software changes while the game runs.</param>
    /// <param name="declaresFolders">The package declares folders its software fills while the game runs.</param>
    public static IReadOnlyList<string> Of(IReadOnlyList<PackageOperation> operations, bool declaresFiles = false, bool declaresFolders = false)
    {
        return
        [
            .. operations
                .Select(operation => ForOperation(operation switch
                {
                    CopyOperation => Copy,
                    PatchOperation => Patch,
                    RenameOperation => Rename,
                    DeleteOperation => Delete,
                    CustomOperation => Custom,
                    _ => throw new ArgumentException($"Unknown operation {operation.GetType().Name}.", nameof(operations)),
                }))
                .Concat(operations.OfType<CustomOperation>().Any() ? [WasiSandbox] : [])
                .Concat(declaresFiles ? [RuntimeFiles] : [])
                .Concat(declaresFolders ? [RuntimeFolders] : [])
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }
}
