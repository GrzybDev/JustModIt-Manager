using System.Collections.ObjectModel;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Settings;

namespace JustModIt.Manager.Core.Installation;

/// <summary>Where a new install keeps originals, as the settings say at the time.</summary>
/// <param name="Location">Which kind of folder holds them.</param>
/// <param name="CustomFolder">The player's folder for <see cref="BackupLocation.CustomFolder"/>.</param>
public sealed record BackupChoice(BackupLocation Location, string? CustomFolder = null)
{
    public static BackupChoice GameFolder { get; } = new(BackupLocation.GameFolder);

    /// <summary>The choice the settings make now.</summary>
    /// <param name="settings">The player's settings.</param>
    public static BackupChoice From(AppSettings settings)
    {
        return new BackupChoice(settings.BackupLocation, settings.CustomBackupFolder);
    }
}

/// <summary>Packages to install on a game as one install, the first of a release's being its base.</summary>
/// <param name="Game">The game as the library detected it.</param>
/// <param name="Parts">The packages in the order they install, so a later one's file replaces an earlier one's.</param>
/// <param name="Backup">Where the install keeps the originals.</param>
/// <param name="Source">What the site says about the packages, kept in the record.</param>
/// <param name="IsTest">Packages the package creator installs to try them out, which are never updated.</param>
public sealed record InstallRequest(InstalledGame Game, IReadOnlyList<InstallPart> Parts, BackupChoice Backup, InstallSource? Source = null,
    bool IsTest = false)
{
    /// <summary>A request to install one package.</summary>
    /// <param name="game">The game as the library detected it.</param>
    /// <param name="packagePath">The package file's full path.</param>
    /// <param name="backup">Where the install keeps the originals.</param>
    /// <param name="source">What the site says about the package, kept in the record.</param>
    /// <param name="isTest">A package the package creator installs to try it out, which is never updated.</param>
    public InstallRequest(InstalledGame game, string packagePath, BackupChoice backup, InstallSource? source = null, bool isTest = false)
        : this(game, [new InstallPart(packagePath)], backup, source, isTest)
    {
    }

    /// <summary>
    /// The install a replacement removed that this one puts back, taking over what its uninstall left for later; null for any
    /// other install.
    /// </summary>
    public Guid? Restores { get; init; }

    /// <summary>The launch options the project needs on the game, kept in the record; null when it needs none.</summary>
    public InstalledLaunchOptions? LaunchOptions { get; init; }

    /// <summary>The site marks the game's store version as not confirmed for the project.</summary>
    public bool NotConfirmedOnSite { get; init; }

    /// <summary>
    /// The install stops before any change with <see cref="UnconfirmedVersionIssue"/> when the package was made for another
    /// version of the game, for the player to confirm.
    /// </summary>
    public bool AsksAboutOtherVersion { get; init; }

    /// <summary>
    /// The add-ons that the replaced install went without on this release and build of the game, so the packages lack them;
    /// the record names them on, or they would count as new ones to install.
    /// </summary>
    public IReadOnlyList<LeftOutFeature> LeftOutBefore { get; init; } = [];

    /// <summary>
    /// Why the job could not make the files of packages the install may go without, by the packages' paths; the install leaves
    /// those out while their files are missing.
    /// </summary>
    public IReadOnlyDictionary<string, StepFailure> StepFailures { get; init; } = ReadOnlyDictionary<string, StepFailure>.Empty;

    /// <summary>Opens the packages for the game, each validated in full.</summary>
    /// <param name="reader">Opens and validates one package.</param>
    /// <param name="cancellationToken">Stops opening them.</param>
    /// <exception cref="InvalidPackageException">
    /// A package is malformed or unsafe, or one the install needs was made for a newer app.
    /// </exception>
    internal Task<CompositePackage> OpenPackagesAsync(PackageReader reader, CancellationToken cancellationToken) =>
        CompositePackage.OpenAsync(reader, [.. Parts.Select(part => (part.PackagePath, part.IsOptional, part.Folders))], Game.Key, cancellationToken);
}

/// <summary>One package of an install, with what the site says about it for the install's record.</summary>
/// <param name="PackagePath">The package file's full path.</param>
public sealed record InstallPart(string PackagePath)
{
    /// <summary>
    /// The install may go without the part when its own check fails on the game, such as an add-on; never set on a part the
    /// install is for, such as a release's base.
    /// </summary>
    public bool IsOptional { get; init; }

    /// <summary>The add-on the part installs, by its key in the release; null for the base.</summary>
    public string? FeatureKey { get; init; }

    /// <summary>The add-on's name, shown offline.</summary>
    public string? FeatureName { get; init; }

    /// <summary>The release file the package is; null for a package the package creator built.</summary>
    public string? ReleaseFileId { get; init; }

    /// <summary>
    /// The download the package's bytes came from, when not fetched for this file: one it copies or replaces, or its own
    /// archive from before its layout.
    /// </summary>
    public string? CachedFileId { get; init; }

    /// <summary>Where a plain archive's folders lie on the game, as the site says of the file; null for the archive as it is written.</summary>
    public IReadOnlyList<FolderRename>? Folders { get; init; }
}
