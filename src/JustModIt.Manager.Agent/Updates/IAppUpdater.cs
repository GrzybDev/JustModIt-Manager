using JustModIt.Manager.Core.Settings;
using Velopack;
using Velopack.Sources;

namespace JustModIt.Manager.Agent.Updates;

/// <summary>A version of the app on its update feed.</summary>
/// <param name="Version">The version.</param>
/// <param name="Notes">What it changes, in Markdown, as it was packed with it; null when it carries no notes.</param>
public sealed record AppRelease(string Version, string? Notes);

/// <summary>Where the app's own updates come from and how they are applied.</summary>
public interface IAppUpdater
{
    /// <summary>This copy can update itself: it was installed, and the app has an update feed.</summary>
    bool IsSupported { get; }

    /// <summary>A version downloaded earlier that was not applied yet.</summary>
    AppRelease? Pending { get; }

    /// <summary>Looks for a newer version on the feed.</summary>
    /// <param name="cancellationToken">Stops waiting for the feed.</param>
    /// <returns>The newer version, or null when this is the newest.</returns>
    Task<AppRelease?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>Reads what the feed says now of the version found or downloaded, which may have been rewritten since it was packed.</summary>
    /// <param name="version">The version.</param>
    /// <param name="cancellationToken">Stops waiting for the feed.</param>
    /// <returns>Markdown; null when the feed does not tell.</returns>
    Task<string?> ReadNotesAsync(string version, CancellationToken cancellationToken);

    /// <summary>Downloads the version <see cref="CheckAsync"/> found.</summary>
    /// <param name="progress">Receives the percentage done.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken);

    /// <summary>
    /// Starts the updater, which waits for this process to exit, applies the downloaded version and starts the app
    /// again with <paramref name="restartArgs"/>.
    /// </summary>
    /// <param name="restartArgs">The command line to restart with; empty opens the window.</param>
    void ApplyAfterExit(IReadOnlyList<string> restartArgs);
}

/// <summary>Velopack with the app's GitHub releases.</summary>
internal sealed class VelopackUpdater : IAppUpdater
{
    private readonly string? _url;
    private readonly ISettingsService _settings;
    private readonly ReleaseNotesSource? _notes;
    private UpdateManager? _manager;
    private bool _includesPrereleases;
    private UpdateInfo? _found;

    /// <summary>Creates the updater; a copy that was not installed, or has no feed, cannot update itself.</summary>
    /// <param name="options">The app's update feed.</param>
    /// <param name="settings">Whether the player takes the app's test versions.</param>
    /// <param name="http">Reads the releases' texts.</param>
    public VelopackUpdater(AgentOptions options, ISettingsService settings, HttpClient http)
    {
        _settings = settings;
        if (options.UpdateUrl is { } url)
        {
            _includesPrereleases = settings.Current.UpdatePrereleases;
            var manager = Create(url, _includesPrereleases);
            if (manager.IsInstalled)
            {
                (_url, _manager, _notes) = (url, manager, new ReleaseNotesSource(http, url));
            }
        }
    }

    public bool IsSupported => _manager is not null;

    public AppRelease? Pending => _manager?.UpdatePendingRestart is { } pending ? Release(pending) : null;

    public async Task<AppRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        // Velopack's GitHub source takes pre-releases or not when it is made, so a changed setting needs a new one.
        if (_url is not null && _settings.Current.UpdatePrereleases != _includesPrereleases)
        {
            _includesPrereleases = !_includesPrereleases;
            _manager = Create(_url, _includesPrereleases);
        }

        _found = await Manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return _found is null ? null : Release(_found.TargetFullRelease);
    }

    public async Task<string?> ReadNotesAsync(string version, CancellationToken cancellationToken) =>
        _notes is not null && new[] { _found?.TargetFullRelease, Manager.UpdatePendingRestart }.FirstOrDefault(asset => asset?.Version.ToString() == version) is { } package
            ? await _notes.ReadAsync(package.FileName, cancellationToken).ConfigureAwait(false) : null;

    public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken) =>
        Manager.DownloadUpdatesAsync(_found ?? throw new InvalidOperationException("No update was found to download."), progress,
            cancellationToken);

    public void ApplyAfterExit(IReadOnlyList<string> restartArgs) =>
        Manager.WaitExitThenApplyUpdates(Manager.UpdatePendingRestart, silent: true, restart: true, [.. restartArgs]);

    private UpdateManager Manager => _manager ?? throw new InvalidOperationException("This copy of the app cannot update itself.");

    private static UpdateManager Create(string url, bool includesPrereleases) =>
        new(new GithubSource(url, accessToken: null, prerelease: includesPrereleases));

    private static AppRelease Release(VelopackAsset asset) =>
        new(asset.Version.ToString(), string.IsNullOrWhiteSpace(asset.NotesMarkdown) ? null : asset.NotesMarkdown);
}
