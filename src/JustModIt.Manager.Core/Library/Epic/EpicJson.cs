using System.Text.Json.Serialization;

namespace JustModIt.Manager.Core.Library.Epic;

/// <summary>An old Epic Games Launcher's <c>.item</c> manifest: one installed game, DLC, engine or plugin.</summary>
internal sealed class EpicItem
{
    public string? AppName { get; init; }

    public string? CatalogNamespace { get; init; }

    public string? CatalogItemId { get; init; }

    public string? DisplayName { get; init; }

    public string? InstallLocation { get; init; }

    public string? InstallationGuid { get; init; }

    /// <summary>Set for content installed into another item's folder, such as an engine's plugin.</summary>
    public string? HostInstallationGuid { get; init; }

    public string? AppVersionString { get; init; }

    public string? TechnicalType { get; init; }

    public IReadOnlyList<string>? AppCategories { get; init; }

    public IReadOnlyList<string>? CompatibleApps { get; init; }

    [JsonPropertyName("bIsIncompleteInstall")]
    public bool IsIncompleteInstall { get; init; }

    [JsonPropertyName("bNeedsValidation")]
    public bool NeedsValidation { get; init; }

    public bool IsDlc => !IsEngineContent && Has("addons") && !Has("addons/launchable");

    public bool IsGame => !IsEngineContent && Has("games") && LauncherJson.NullIfBlank(HostInstallationGuid) is null;

    // The launcher installs Unreal Engine and its plugins too; none of them is a game.
    private bool IsEngineContent =>
        IsEngine(CatalogNamespace)
        || (CompatibleApps ?? []).Any(app => app.StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
        || (AppCategories ?? []).Concat((TechnicalType ?? "").Split(',', StringSplitOptions.TrimEntries))
            .Select(category => category.Split('/')[0])
            .Any(kind => kind.Equals("plugins", StringComparison.OrdinalIgnoreCase)
                || kind.Equals("engines", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a catalog namespace is Unreal Engine's, which its own plugins share.</summary>
    /// <param name="catalogNamespace">The namespace; may be null.</param>
    public static bool IsEngine(string? catalogNamespace) => string.Equals(catalogNamespace, "ue", StringComparison.OrdinalIgnoreCase);

    private bool Has(string category) => AppCategories?.Contains(category, StringComparer.OrdinalIgnoreCase) == true;
}

/// <summary>The first line of the rewritten launcher's <c>installations.jsonl</c>.</summary>
internal sealed class EpicInstallLogHeader
{
    public int Version { get; init; }
}

/// <summary>Any other line of <c>installations.jsonl</c>: an install of a game, DLC, engine or plugin as it was then.</summary>
internal sealed class EpicInstallation
{
    public string? InstallationId { get; init; }

    [JsonPropertyName("deleted")]
    public bool IsDeleted { get; init; }

    /// <summary>False while the launcher installs or updates it.</summary>
    [JsonPropertyName("complete")]
    public bool IsComplete { get; init; }

    [JsonPropertyName("dir")]
    public string? Directory { get; init; }

    public string? Platform { get; init; }

    public string? Namespace { get; init; }

    public string? ItemId { get; init; }

    /// <summary>What the old launcher calls the app name.</summary>
    public string? ArtifactId { get; init; }

    /// <summary>The version installed, so none until a first install is complete.</summary>
    public string? Version { get; init; }

    /// <summary>The install that DLC or a plugin belongs to.</summary>
    public string? ParentInstallationId { get; init; }

    /// <summary>Set for content of Epic's asset store, Fab.</summary>
    public bool IsFab { get; init; }

    public DateTimeOffset? WrittenAt { get; init; }
}

/// <summary>An entry of the rewritten launcher's <c>catalog-cache.json</c>.</summary>
internal sealed class EpicCatalogueEntry
{
    public EpicCatalogueItem? Item { get; init; }
}

internal sealed class EpicCatalogueItem
{
    /// <summary>In the launcher's language.</summary>
    public string? Title { get; init; }

    public IReadOnlyList<EpicCatalogueCategory>? Categories { get; init; }
}

internal sealed class EpicCatalogueCategory
{
    public string? Path { get; init; }
}

/// <summary><c>LauncherInstalled.dat</c>, which names each item's version only once an update is complete.</summary>
internal sealed class LauncherInstalledFile
{
    public IReadOnlyList<LauncherInstallation>? InstallationList { get; init; }
}

/// <summary>An entry of <c>LauncherInstalled.dat</c>.</summary>
internal sealed class LauncherInstallation
{
    public string? AppName { get; init; }

    public string? AppVersion { get; init; }
}

/// <summary>An entry of Legendary's <c>installed.json</c>.</summary>
internal sealed class LegendaryInstalledGame
{
    [JsonPropertyName("app_name")]
    public string? AppName { get; init; }

    public string? Title { get; init; }

    [JsonPropertyName("install_path")]
    public string? InstallPath { get; init; }

    /// <summary><c>Windows</c>, <c>Win32</c> or <c>Mac</c>: the build Legendary installed.</summary>
    public string? Platform { get; init; }

    public string? Version { get; init; }

    [JsonPropertyName("is_dlc")]
    public bool IsDlc { get; init; }

    [JsonPropertyName("needs_verification")]
    public bool NeedsVerification { get; init; }
}

/// <summary>The file Legendary keeps in its <c>metadata</c> folder for each installed app.</summary>
internal sealed class LegendaryMetadataFile
{
    public LegendaryMetadata? Metadata { get; init; }
}

internal sealed class LegendaryMetadata
{
    /// <summary>The catalog item id.</summary>
    public string? Id { get; init; }

    public string? Namespace { get; init; }
}

/// <summary>A <c>.mancpn</c> file in a game's <c>.egstore</c> folder: what the folder holds, as the launcher installed it.</summary>
internal sealed class EpicFolderManifest
{
    public string? CatalogNamespace { get; init; }

    public string? CatalogItemId { get; init; }

    public string? AppName { get; init; }
}
