using JustModIt.Manager.Agent;
using JustModIt.Manager.Core;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Library.Watching;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Host.Tests.TestSupport;

/// <summary>The agent's services as an app composes them on this system, over folders of its own and a computer without stores.</summary>
internal sealed class ComposedAgent : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SettingsService _settings;
    private Task _scans = Task.CompletedTask;

    private ComposedAgent(string folder, SettingsService settings, ServiceProvider services)
    {
        Folder = folder;
        _settings = settings;
        Services = services;
    }

    /// <summary>Holds everything of the agent's and of the test's.</summary>
    public string Folder { get; }

    public ServiceProvider Services { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Composes the services; none runs yet.</summary>
    /// <param name="environment">The app.</param>
    /// <param name="configure">The app's own registrations; null for none.</param>
    public static async Task<ComposedAgent> CreateAsync(HostEnvironment environment, Action<IServiceCollection, AgentOptions>? configure = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ExampleApp.Tests", Guid.NewGuid().ToString("N"))).FullName;
        var data = Path.Combine(folder, "data");
        var options = environment.AgentOptions() with { Locations = new AppDataLocations(data, Path.Combine(data, "cache"), Path.Combine(data, "logs")) };
        var settings = await SettingsService.LoadAsync(options.Locations, TimeProvider.System, NullLoggerFactory.Instance, Token);
        var services = new ServiceCollection().AddAgent(options, settings, NullLoggerFactory.Instance);
        AgentPlatform.Compose(services, options, environment.Product.DesktopCategories, app: null, configure: app =>
        {
            app.AddSingleton(new LibraryEnvironment { Platform = AppPlatforms.Current, HomeDirectory = folder });
            app.AddSingleton<IRegistry>(NoWindowsRecords.Instance);
            app.AddSingleton<IRegistryWatcher>(NoWindowsRecords.Instance);
            app.AddSingleton<ISqliteReader>(NoWindowsRecords.Instance);
            configure?.Invoke(app, options);
        });
        // Building checks what every constructor takes.
        return new ComposedAgent(folder, settings, services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
    }

    /// <summary>Starts the engine and tells it of a game of GOG's in a folder that the player added.</summary>
    /// <param name="files">The game's files by their paths.</param>
    public async Task<InstalledGame> AddGameAsync(params (string Path, byte[] Content)[] files)
    {
        var game = Path.Combine(Folder, "Lantern Isle");
        foreach (var (path, content) in files.Append(("goggame-1100000001.info", """
            { "gameId": "1100000001", "rootGameId": "1100000001", "name": "Lantern Isle", "buildId": "5550001",
              "playTasks": [{ "isPrimary": true, "type": "FileTask", "path": "Isle.exe" }] }
            """u8.ToArray())))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(game, path))!);
            await File.WriteAllBytesAsync(Path.Combine(game, path), content, Token);
            // A job waits a while after the store last wrote to a game.
            File.SetLastWriteTimeUtc(Path.Combine(game, path), DateTime.UtcNow.AddDays(-1));
        }

        var library = Services.GetRequiredService<LibraryService>();
        _scans = library.RunAsync(_stop.Token);
        (await library.AddLibraryFolderAsync(game, Token)).Folder.Should().NotBeNull();
        await library.CheckNowAsync(Token);
        await Services.GetRequiredService<JobRunner>().RecoverAsync(Token);
        return library.Snapshot.Games.Values.Single();
    }

    /// <summary>Runs a job to its end.</summary>
    /// <param name="request">The job.</param>
    public Task<JobResult> RunAsync(JobRequest request) => Services.GetRequiredService<JobRunner>().Start(request).Completion.WaitAsync(Token);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _scans.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await Services.DisposeAsync();
        await _settings.DisposeAsync();
        _stop.Dispose();
        Directory.Delete(Folder, recursive: true);
    }
}
