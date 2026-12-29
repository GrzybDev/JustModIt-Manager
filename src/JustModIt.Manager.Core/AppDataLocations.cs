namespace JustModIt.Manager.Core;

/// <summary>
/// Where the app keeps its own data: outside the install folder, which updates replace and uninstalling removes, so the
/// install records survive both and installed projects can still be uninstalled.
/// </summary>
public sealed class AppDataLocations
{
    /// <summary>Takes the app's folders, each a fully qualified path.</summary>
    /// <param name="dataDirectory">The folder for state that must not be lost.</param>
    /// <param name="cacheDirectory">The folder for data that can be fetched again.</param>
    /// <param name="logsDirectory">The folder for the logs.</param>
    public AppDataLocations(string dataDirectory, string cacheDirectory, string logsDirectory)
    {
        DataDirectory = RequireFullyQualified(dataDirectory);
        CacheDirectory = RequireFullyQualified(cacheDirectory);
        LogsDirectory = RequireFullyQualified(logsDirectory);
    }

    /// <summary>Settings, install records and other state that must not be lost.</summary>
    public string DataDirectory { get; }

    /// <summary>Catalogue pages, images and downloads, all of which can be fetched again.</summary>
    public string CacheDirectory { get; }

    public string LogsDirectory { get; }

    /// <summary>The last catalogue, index and project pages read from the site, shown while it cannot be reached.</summary>
    public string CatalogueCacheDirectory => Path.Combine(CacheDirectory, "catalogue");

    /// <summary>
    /// Downloaded packages, kept while they are installed or may be tried again, so reinstalling counts no new download.
    /// </summary>
    public string DownloadsDirectory => Path.Combine(CacheDirectory, "downloads");

    /// <summary>The images the window downloaded from the site, such as covers, shown again without the network.</summary>
    public string ImageCacheDirectory => Path.Combine(CacheDirectory, "images");

    /// <summary>What custom steps keep: the files they made for games, the app's own modules and the files of running steps.</summary>
    public string CustomStepsDirectory => Path.Combine(CacheDirectory, "steps");

    /// <summary>Where the package creator's custom steps work, which the window empties as it starts.</summary>
    public string CreatorWorkDirectory => Path.Combine(CacheDirectory, "creator");

    /// <summary>The copies of the program that an AppImage's windows run from, one per version, which are no data of the app.</summary>
    public string ProgramCopiesDirectory => Path.Combine(CacheDirectory, "program");

    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    /// <summary>Automation history and the last library snapshot.</summary>
    public string StateDirectory => Path.Combine(DataDirectory, "state");

    /// <summary>The last library snapshot, which the first window shows before any scan.</summary>
    public string LibrarySnapshotFile => Path.Combine(StateDirectory, "library.json");

    /// <summary>The failed jobs that stay on their games until a job succeeds or the player dismisses them.</summary>
    public string FailuresFile => Path.Combine(StateDirectory, "failures.json");

    /// <summary>What the automation did and announced, which holds back its repeats.</summary>
    public string AutomationHistoryFile => Path.Combine(StateDirectory, "automation.json");

    /// <summary>The launch options the app added for installs that are gone and still has to take out of Steam.</summary>
    public string LaunchOptionsFile => Path.Combine(StateDirectory, "launch-options.json");

    /// <summary>
    /// The version the last run started the updater for, which tells the next start that applying it failed while it is
    /// still pending.
    /// </summary>
    public string UpdateAttemptFile => Path.Combine(StateDirectory, "update-attempt");

    /// <summary>The installs that replacements under way removed, which a start after a stop puts back.</summary>
    public string ReplacingDirectory => Path.Combine(StateDirectory, "replacing");

    /// <summary>One folder per install record, holding the record and its journal.</summary>
    public string InstallsDirectory => Path.Combine(DataDirectory, "installs");

    /// <summary>
    /// One folder per install forgotten with its game, holding its record and file list while the originals it kept
    /// outside the game folder remain.
    /// </summary>
    public string LeftoversDirectory => Path.Combine(DataDirectory, "leftovers");

    /// <summary>Backups of original game files, one folder per game, when the player keeps them here.</summary>
    public string BackupsDirectory => Path.Combine(DataDirectory, "backups");

    /// <summary>The package creator's projects, one folder each, which only the window's process reads and writes.</summary>
    public string CreatorDirectory => Path.Combine(DataDirectory, "creator");

    /// <summary>The app's folders, named after its vendor and its instance name.</summary>
    /// <param name="identity">Gives the vendor id and the instance name.</param>
    /// <exception cref="AppDataUnavailableException">The system does not say where the user's data belongs.</exception>
    public static AppDataLocations ForCurrentUser(AppIdentity identity)
    {
        return Resolve(AppPlatforms.Current, Environment.GetEnvironmentVariable,
            folder => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify), identity.VendorId,
            identity.InstanceName);
    }

    /// <summary>The app's folders by the conventions of the given system.</summary>
    /// <param name="platform">The system whose conventions apply.</param>
    /// <param name="environment">Reads an environment variable; null when it is not set.</param>
    /// <param name="folders">Resolves a system folder; empty when the system does not know it.</param>
    /// <param name="vendorName">The folder above the app's own.</param>
    /// <param name="instanceName">The app's own folder.</param>
    /// <exception cref="AppDataUnavailableException">The system does not say where the user's data belongs.</exception>
    internal static AppDataLocations Resolve(AppPlatform platform, Func<string, string?> environment,
        Func<Environment.SpecialFolder, string> folders, string vendorName, string instanceName)
    {
        switch (platform)
        {
            case AppPlatform.Windows:
            {
                var data = Path.Combine(Base(folders(Environment.SpecialFolder.LocalApplicationData)), vendorName, instanceName);
                return new AppDataLocations(data, Path.Combine(data, "cache"), Path.Combine(data, "logs"));
            }

            case AppPlatform.MacOS:
            {
                var library = Path.Combine(Home(environment, folders), "Library");
                return new AppDataLocations(
                    Path.Combine(library, "Application Support", vendorName, instanceName),
                    Path.Combine(library, "Caches", vendorName, instanceName),
                    Path.Combine(library, "Logs", vendorName, instanceName));
            }

            default:
            {
                // The XDG base directory specification says to ignore relative values.
                string Xdg(string variable, string fallback) =>
                    environment(variable) is { } value && Path.IsPathFullyQualified(value)
                        ? value
                        : Path.Combine(Home(environment, folders), fallback);

                return new AppDataLocations(
                    Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(".local", "share")), vendorName, instanceName),
                    Path.Combine(Xdg("XDG_CACHE_HOME", ".cache"), vendorName, instanceName),
                    Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(".local", "state")), vendorName, instanceName,
                        "logs"));
            }
        }
    }

    private static string Home(Func<string, string?> environment, Func<Environment.SpecialFolder, string> folders) =>
        Base(environment("HOME") is { Length: > 0 } home ? home : folders(Environment.SpecialFolder.UserProfile));

    // A relative base would put the data under the current directory, possibly inside the install folder.
    private static string Base(string? folder) =>
        folder is { Length: > 0 } && Path.IsPathFullyQualified(folder) ? folder : throw new AppDataUnavailableException();

    private static string RequireFullyQualified(string path)
    {
        return Path.IsPathFullyQualified(path)
            ? path
            : throw new ArgumentException("An app data location must be a fully qualified path.", nameof(path));
    }
}
