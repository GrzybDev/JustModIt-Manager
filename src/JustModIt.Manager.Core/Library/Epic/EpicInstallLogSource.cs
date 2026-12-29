using System.Text.Json;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Platform;

namespace JustModIt.Manager.Core.Library.Epic;

/// <summary>
/// Reads the log that the rewritten Epic Games Launcher appends each change of an install to, taking what the log leaves out,
/// names and categories, from the catalogue the launcher saves or the old launcher's manifest it took the install over from.
/// </summary>
/// <param name="fileSystem">Reads the launcher's files.</param>
/// <param name="dataDirectory">The launcher's data folder.</param>
/// <param name="startsGames">Whether the launcher is known to start a game by its link on this system.</param>
internal sealed class EpicInstallLogSource(IFileSystem fileSystem, string dataDirectory, bool startsGames) : IInstallSource<EpicInstallRecord>
{
    private const int LogVersion = 1;

    private string LogFile => Path.Join(dataDirectory, "installations.jsonl");

    /// <summary>Gives the launcher's data folder on this platform; null when the user has no folder for it.</summary>
    /// <param name="environment">The user's folders.</param>
    public static string? DataDirectory(LibraryEnvironment environment)
    {
        var parent = environment.Platform switch
        {
            AppPlatform.Windows => environment.LocalApplicationData,
            AppPlatform.MacOS => Path.Join(environment.HomeDirectory, "Library", "Application Support"),
            _ => environment.DataDirectory,
        };
        return parent is null ? null : Path.Join(parent, "com.epicgames.eglv2");
    }

    public Task<SourceScan<EpicInstallRecord>> ScanAsync(LibraryScanContext context, CancellationToken cancellationToken) =>
        context.Access.ReadAsync(LogFile, ReadAsync, cancellationToken);

    private async Task<SourceScan<EpicInstallRecord>> ReadAsync(CancellationToken cancellationToken)
    {
        var watch = WatchPlan.ForFolders(WatchedFolder.Toward(fileSystem, LogFile));
        if (!fileSystem.FileExists(LogFile))
        {
            return new([], [], watch);
        }

        var library = fileSystem.GetCanonicalPath(LogFile);
        List<EpicInstallation> installs;
        try
        {
            installs = ReadLog(await fileSystem.ReadAllBytesAsync(library, LauncherJson.MaxFileLength, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (LauncherJson.IsUnreadable(exception))
        {
            return new([new LibraryLocation(library, EpicLauncherSource.LibrarySource, library, LibraryState.Unreadable)], [], watch);
        }

        var catalogue = installs.Count > 0 ? await ReadCatalogueAsync(installs, cancellationToken).ConfigureAwait(false) : [];
        var records = new List<EpicInstallRecord>();
        foreach (var install in installs)
        {
            var item = catalogue.GetValueOrDefault(install.ItemId ?? "") ?? await LauncherJson.TryReadAsync(fileSystem,
                Path.Join(dataDirectory, "import-scan", "v1-items", $"{install.InstallationId}.item"), LauncherJsonContext.Default.EpicItem,
                cancellationToken).ConfigureAwait(false);
            if (ToRecord(install, item, library) is { } record)
            {
                records.Add(record);
            }
        }

        return new([new LibraryLocation(library, EpicLauncherSource.LibrarySource, library, LibraryState.Online)],
            EpicInstallRecord.FoldDlc(records), watch);
    }

    // The installs that may be games, each as its last line tells; a line without its line feed is still being written.
    private static List<EpicInstallation> ReadLog(ReadOnlySpan<byte> log)
    {
        var reader = new Utf8JsonReader(log[..(log.LastIndexOf((byte)'\n') + 1)], new JsonReaderOptions { AllowMultipleValues = true });
        if (!reader.Read()
            || JsonSerializer.Deserialize(ref reader, LauncherJsonContext.Default.EpicInstallLogHeader)?.Version != LogVersion)
        {
            throw new InvalidDataException("The log of installs starts with no header of a known version.");
        }

        var installs = new Dictionary<string, EpicInstallation>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (JsonSerializer.Deserialize(ref reader, LauncherJsonContext.Default.EpicInstallation) is { InstallationId: { } id } install)
            {
                installs[id] = install;
            }
        }

        return [.. installs.Values.Where(install => install is { IsDeleted: false, IsFab: false } && !EpicItem.IsEngine(install.Namespace))];
    }

    // The launcher rewrites its catalogue often, so one caught mid-write costs only what it tells, never the games.
    private async Task<Dictionary<string, EpicItem>> ReadCatalogueAsync(List<EpicInstallation> installs, CancellationToken cancellationToken)
    {
        try
        {
            var catalogue = await fileSystem.ReadAllBytesAsync(Path.Join(dataDirectory, "cache", "prod", "catalog-cache.json"),
                LauncherJson.MaxFileLength, cancellationToken).ConfigureAwait(false);
            return PickItems(catalogue, installs.Select(install => install.ItemId).ToHashSet());
        }
        catch (Exception exception) when (LauncherJson.IsUnreadable(exception))
        {
            return [];
        }
    }

    // The catalogue describes everything the account owns, so only the installed items become objects.
    private static Dictionary<string, EpicItem> PickItems(ReadOnlySpan<byte> catalogue, HashSet<string?> ids)
    {
        var picked = new Dictionary<string, EpicItem>(StringComparer.Ordinal);
        var reader = new Utf8JsonReader(catalogue);
        while (reader.Read())
        {
            // The names at this depth are the ids in the root's "items".
            if (reader is not { TokenType: JsonTokenType.PropertyName, CurrentDepth: 2 })
            {
                continue;
            }

            var id = reader.GetString()!;
            reader.Read();
            if (!ids.Contains(id))
            {
                reader.Skip();
            }
            else if (JsonSerializer.Deserialize(ref reader, LauncherJsonContext.Default.EpicCatalogueEntry)?.Item is { } item)
            {
                picked[id] = new EpicItem
                {
                    DisplayName = item.Title,
                    AppCategories = [.. (item.Categories ?? []).Select(category => category.Path).OfType<string>()],
                };
            }
        }

        return picked;
    }

    private EpicInstallRecord? ToRecord(EpicInstallation install, EpicItem? item, string libraryId)
    {
        var isDlc = LauncherJson.NullIfBlank(install.ParentInstallationId) is not null || item?.IsDlc == true;
        if ((!isDlc && item is { IsGame: false })
            || LauncherJson.NullIfBlank(install.Namespace) is not { } catalogNamespace
            || LauncherJson.NullIfBlank(install.ArtifactId) is not { } appName
            || LauncherJson.NullIfBlank(install.Directory) is not { } directory)
        {
            return null;
        }

        var catalogItemId = LauncherJson.NullIfBlank(install.ItemId);
        var version = LauncherJson.NullIfBlank(install.Version);
        return new EpicInstallRecord(catalogNamespace, directory, libraryId)
        {
            AppName = appName,
            CatalogItemId = catalogItemId,
            Name = LauncherJson.NullIfBlank(item?.DisplayName)
                ?? LauncherJson.NullIfBlank(Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))),
            BuildId = version,
            IsDlc = isDlc,
            Platform = EpicInstallRecord.PlatformOf(install.Platform),
            Launch = startsGames ? EpicLauncherSource.LauncherLink(catalogNamespace, catalogItemId, appName) : null,
            // A first install has no version until it is complete.
            Activity = install.IsComplete ? null : version is null ? GameInstallState.Installing : GameInstallState.Updating,
            ActivityAt = install.WrittenAt,
        };
    }
}
