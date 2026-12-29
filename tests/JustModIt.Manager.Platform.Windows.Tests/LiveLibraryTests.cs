using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Library.Epic;
using JustModIt.Manager.Core.Library.Gog;
using JustModIt.Manager.Core.Library.Steam;
using JustModIt.Manager.Core.Library.StoreFiles;
using JustModIt.Manager.Core.Library.Watching;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Safety;
using JustModIt.Manager.Core.Settings;
using JustModIt.Manager.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Platform.Windows.Tests;

[SupportedOSPlatform("windows")]
public sealed class LiveLibraryTests
{
    public LiveLibraryTests() =>
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("MANAGER_LIVE_TESTS") == "1",
            "Live tests run only with MANAGER_LIVE_TESTS=1 on Windows.");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_real_steam_library_scans_to_sane_results()
    {
        var provider = new SteamLibraryProvider(PhysicalFileSystem.Instance, WindowsRegistry.Instance,
            LibraryEnvironment.ForCurrentUser(), TimeProvider.System, NullLogger<SteamLibraryProvider>.Instance);

        var scan = await provider.ScanAsync(LibraryScanContext.Empty, Token);

        scan.IsPresent.Should().BeTrue();
        scan.IsComplete.Should().BeTrue();
        scan.Libraries.Should().NotBeEmpty().And.OnlyContain(library => Path.IsPathFullyQualified(library.Id));
        scan.Games.Select(game => game.Key).Should().OnlyHaveUniqueItems();
        scan.Games.Select(game => game.InstallDirectory).Should().OnlyHaveUniqueItems();
        scan.Games.Should().OnlyContain(game => scan.Libraries.Any(library => library.Id == game.LibraryId)
            && !string.IsNullOrWhiteSpace(game.Name) && game.Platform == OperatingSystemKind.Windows);
        scan.Games.Select(game => game.Key.StoreGameId).Should().NotContain(["228980", "250820"], "tools are not games");
        scan.Watch.Folders.Should().NotBeEmpty();

        var steamGames = LiveGames.Load().SteamGames;
        var owned = scan.Games.Where(game => steamGames.Contains(game.Key.StoreGameId)).ToList();
        owned.Select(game => game.Key.StoreGameId).Should().BeEquivalentTo(steamGames, "the live tests' games are installed through Steam");
        owned.Should().OnlyContain(game => Directory.Exists(game.InstallDirectory) && !string.IsNullOrEmpty(game.BuildId));
        foreach (var game in owned.Where(game => game.IsReady))
        {
            var probed = await provider.ProbeAsync(game, LibraryScanContext.Empty, Token);
            probed!.Key.Should().Be(game.Key);
            probed.InstallDirectory.Should().Be(game.InstallDirectory);
        }

        (await provider.InspectFolderAsync(owned[0].InstallDirectory, Token)).Folder.Should().Be(owned[0].LibraryId);
    }

    [Fact]
    public async Task The_real_steam_app_info_cache_names_windows_for_every_installed_game_that_names_a_system()
    {
        var environment = LibraryEnvironment.ForCurrentUser();
        var root = SteamInstallation.FindRoot(PhysicalFileSystem.Instance, WindowsRegistry.Instance, environment)!;
        var games = (await new SteamLibraryProvider(PhysicalFileSystem.Instance, WindowsRegistry.Instance, environment,
            TimeProvider.System, NullLogger<SteamLibraryProvider>.Instance).ScanAsync(LibraryScanContext.Empty, Token)).Games;

        var reading = Stopwatch.StartNew();
        var systems = new Dictionary<uint, SteamAppSystems>();
        foreach (var (file, apps) in SteamAppInfo.FilesOf(PhysicalFileSystem.Instance, root, games.Select(AppId).ToHashSet()))
        {
            using var stream = PhysicalFileSystem.Instance.OpenRead(file, SharedFileRead.Sharing);
            foreach (var (appId, named) in SteamAppInfo.Read(stream, apps))
            {
                systems.Add(appId, named);
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Read {systems.Count} installed apps in {reading.ElapsedMilliseconds} ms.");
        systems.Should().HaveSameCount(games, "Steam keeps the information of every app it installed");
        foreach (var game in games)
        {
            var app = systems[AppId(game)];
            game.Content.Select(depot => app.DepotOsLists.GetValueOrDefault(depot.Split('@')[0])).Append(app.CommonOsList).OfType<string>()
                .Should().OnlyContain(list => list.Contains("windows", StringComparison.OrdinalIgnoreCase), $"{game.Name} is installed on Windows");
        }

        static uint AppId(InstalledGame game) => uint.Parse(game.Key.StoreGameId, CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task The_library_service_scans_and_watches_the_real_stores()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ExampleApp.Tests", Guid.NewGuid().ToString("N"));
        var time = TimeProvider.System;
        await using var settings = await SettingsService.LoadAsync(
            new JsonDocumentStore<AppSettings>(Path.Combine(directory, "settings.json"), SettingsFormat.Instance, time,
                NullLogger<JsonDocumentStore<AppSettings>>.Instance),
            time, NullLogger<SettingsService>.Instance, Token);
        using var systemEvents = new WindowsSystemEvents(NullLogger<WindowsSystemEvents>.Instance);
        await using var service = new LibraryService(
            RealStores(),
            settings,
            new RunningGameDetector(WindowsProcessSource.Instance, PhysicalFileSystem.Instance, time),
            PhysicalFileSystem.Instance,
            FileSystemFolderWatcher.Instance,
            WindowsRegistryWatcher.Instance,
            systemEvents,
            new JsonDocumentStore<LibrarySnapshot>(Path.Combine(directory, "library.json"), LibrarySnapshotFormat.Instance, time,
                NullLogger<JsonDocumentStore<LibrarySnapshot>>.Instance),
            time,
            NullLogger<LibraryService>.Instance);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = service.RunAsync(stop.Token);
        try
        {
            await service.CheckNowAsync(Token).WaitAsync(TimeSpan.FromMinutes(1), Token);

            var snapshot = service.Snapshot;
            snapshot.IsCached.Should().BeFalse();
            snapshot.FindStore(StoreId.Steam)!.IsPresent.Should().BeTrue();
            service.ActiveWatchCount.Should().BeGreaterThan(0);
            DetectionReport.From(snapshot).Stores.Should().Contain(store => store.Store == StoreId.Steam && store.GameCount > 0)
                .And.Contain(store => store.Store == StoreId.Epic);
            var steamGames = LiveGames.TryLoad()?.SteamGames ?? [];
            var owned = snapshot.Games.Values.FirstOrDefault(game => game.Key.Store == StoreId.Steam && steamGames.Contains(game.Key.StoreGameId));
            if (owned is not null)
            {
                var probe = await service.ProbeAsync(owned.Key, Token);
                probe.Game!.InstallDirectory.Should().Be(owned.InstallDirectory);
            }

            File.Exists(Path.Combine(directory, "library.json")).Should().BeTrue();
        }
        finally
        {
            await stop.CancelAsync();
            await FluentActions.Awaiting(() => running).Should().ThrowAsync<OperationCanceledException>();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Reading_each_real_library_within_the_time_limit_finds_what_an_unlimited_scan_finds()
    {
        var limited = LibraryScanContext.Empty with { Access = new LibraryAccess(TimeProvider.System, PhysicalFileSystem.Instance) };

        foreach (var provider in RealStores())
        {
            var unlimited = await provider.ScanAsync(LibraryScanContext.Empty, Token);
            var scan = await provider.ScanAsync(limited, Token);

            scan.IsComplete.Should().Be(unlimited.IsComplete);
            scan.Libraries.Should().Equal(unlimited.Libraries);
            scan.Games.Select(game => (game.Key, game.InstallDirectory)).Should().Equal(unlimited.Games.Select(game => (game.Key, game.InstallDirectory)));
            scan.UnansweredGames.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task The_real_gog_library_scans_to_sane_results()
    {
        var provider = GogLibraryProvider.Create(PhysicalFileSystem.Instance, WindowsRegistry.Instance, WindowsSqliteReader.Instance,
            LibraryEnvironment.ForCurrentUser(), NullLogger<GogLibraryProvider>.Instance);

        var scan = await provider.ScanAsync(LibraryScanContext.Empty, Token);

        Assert.SkipUnless(scan.IsPresent, "GOG is not installed on this machine.");
        scan.IsComplete.Should().BeTrue();
        scan.Games.Select(game => game.Key).Should().OnlyHaveUniqueItems();
        scan.Games.Should().OnlyContain(game => scan.Libraries.Any(library => library.Id == game.LibraryId)
            && game.Key.StoreGameId.All(char.IsAsciiDigit) && !string.IsNullOrWhiteSpace(game.Name));
        foreach (var game in scan.Games.Where(game => game.IsReady && game.Reason == GameStateReason.None))
        {
            Directory.Exists(game.InstallDirectory).Should().BeTrue();
            (await provider.InspectFolderAsync(game.InstallDirectory, Token)).IsAccepted.Should().BeTrue();
            (await provider.ProbeAsync(game, LibraryScanContext.Empty, Token))!.State.Should().Be(GameInstallState.Installed);
        }

        var galaxyInstalled = WindowsRegistry.Instance.ReadKey(RegistryHive.LocalMachine, RegistryView.Registry32,
            @"SOFTWARE\GOG.com\GalaxyClient") is not null;
        var galaxy = GalaxyDatabase.Locate(PhysicalFileSystem.Instance, WindowsSqliteReader.Instance, LibraryEnvironment.ForCurrentUser())!
            .Read();
        foreach (var game in scan.Games.Where(game => game.LibraryId == GogRegistrySource.LibrarySource))
        {
            (game.Launch is LaunchLink link && link.Uri.StartsWith("goggalaxy:", StringComparison.Ordinal)).Should().Be(
                galaxyInstalled && galaxy.Manages(game.Key.StoreGameId, game.InstallDirectory), "only Galaxy's own games open in Galaxy");
        }
    }

    [Fact]
    public async Task The_real_stores_lists_name_exactly_the_files_of_at_least_one_installed_game()
    {
        var output = TestContext.Current.TestOutputHelper!;
        var everyFile = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        var matches = 0;
        foreach (var provider in RealStores())
        {
            var games = (await provider.ScanAsync(LibraryScanContext.Empty, Token)).Games.Where(game => game.IsReady).ToList();
            var listed = 0;
            foreach (var game in games)
            {
                var root = game.InstallDirectory;
                if (await StoreFileList.ReadAsync(PhysicalFileSystem.Instance, root, game.FileLists, Token) is not { } list)
                {
                    continue;
                }

                listed++;
                var files = PhysicalFileSystem.Instance.Enumerate(root, "*", everyFile).Where(file => !file.IsDirectory)
                    .ToDictionary(file => PackagePath.FromFullPath(root, file.FullPath), PackagePath.Comparer);
                List<string> unlisted = [.. files.Keys.Where(path => !list.Files.ContainsKey(path))];
                List<string> resized = [.. list.Files.Where(file => file.Value.Count > 0 && files.TryGetValue(file.Key, out var found)
                    && file.Value.All(content => content.Size is { } size && size != found.Length)).Select(file => file.Key)];
                var missing = list.Files.Keys.Count(path => !files.ContainsKey(path));
                if (unlisted.Count + resized.Count + missing == 0)
                {
                    matches++;
                    continue;
                }

                output.WriteLine($"{game.Key} {game.Name}: {list.Files.Count} listed, {missing} missing, {resized.Count} of another size "
                    + $"[{string.Join(", ", resized.Take(5))}], {unlisted.Count} not listed [{string.Join(", ", unlisted.Take(5))}]");
            }

            output.WriteLine($"{provider.Store}: {games.Count} games, {listed} with every list, {matches} matching in full so far");
        }

        matches.Should().BePositive("a store lists what it installed");
    }

    [Fact]
    public async Task The_real_epic_library_finds_the_configured_game_and_no_engine_content()
    {
        var environment = LibraryEnvironment.ForCurrentUser();
        var provider = EpicLibraryProvider.Create(PhysicalFileSystem.Instance, WindowsRegistry.Instance, environment,
            NullLogger<EpicLibraryProvider>.Instance);

        var scan = await provider.ScanAsync(LibraryScanContext.Empty, Token);

        Assert.SkipUnless(scan.IsPresent, "Neither the Epic Games Launcher nor Legendary is installed on this machine.");
        scan.IsComplete.Should().BeTrue();
        scan.Libraries.Should().OnlyContain(library => library.State == LibraryState.Online);
        scan.Games.Select(game => game.Key).Should().OnlyHaveUniqueItems();
        scan.Games.Should().NotContain(game => game.Key.StoreGameId == "ue" || game.Name.Contains("Unreal", StringComparison.Ordinal),
            "the engine and its plugins are no games");
        var epic = LiveGames.Load().Epic;
        Assert.SkipWhen(epic is null, $"{LiveGames.FileName} names no Epic game.");
        var owned = scan.Games.FirstOrDefault(game => game.Key == epic.Key);
        // Legendary goes on listing a game whose folder was deleted.
        Assert.SkipWhen(owned is null || !Directory.Exists(owned.InstallDirectory),
            "The Epic game the live tests name is not installed on this machine.");
        owned.Should().Match<InstalledGame>(game => game.IsReady && !string.IsNullOrEmpty(game.BuildId)
            && game.Platform == OperatingSystemKind.Windows);
        owned.Launch.Should().Be(LaunchLink.TryCreate($"heroic://launch?appName={epic.AppName}&runner=legendary"));
        (await provider.ProbeAsync(owned, LibraryScanContext.Empty, Token)).Should().Be(owned);
        (await provider.InspectFolderAsync(owned.InstallDirectory, Token)).Folder.Should().Be(owned.InstallDirectory);

        var steam = await new SteamLibraryProvider(PhysicalFileSystem.Instance, WindowsRegistry.Instance, environment, TimeProvider.System,
            NullLogger<SteamLibraryProvider>.Instance).ScanAsync(LibraryScanContext.Empty, Token);
        steam.Games.Should().NotContain(game => PathComparison.AreSame(game.InstallDirectory, owned.InstallDirectory),
            "Steam has no manifest for a game Legendary installed into its library");
    }

    [Fact]
    public async Task The_real_log_of_the_rewritten_epic_launcher_gives_the_configured_game_alone()
    {
        var provider = EpicLibraryProvider.Create(PhysicalFileSystem.Instance, WindowsRegistry.Instance, LibraryEnvironment.ForCurrentUser(),
            NullLogger<EpicLibraryProvider>.Instance);

        var scan = await provider.ScanAsync(LibraryScanContext.Empty, Token);

        var log = scan.Libraries.FirstOrDefault(library => Path.GetFileName(library.Path) == "installations.jsonl");
        Assert.SkipWhen(log is null, "The rewritten Epic Games Launcher is not installed on this machine.");
        TestContext.Current.TestOutputHelper!.WriteLine($"{log}: {string.Join(", ", scan.Games.Where(game => game.LibraryId == log.Id))}");
        log.State.Should().Be(LibraryState.Online);
        var expected = LiveGames.Load().EpicLauncher;
        Assert.SkipWhen(expected is null, $"{LiveGames.FileName} names no game of the rewritten Epic Games Launcher.");
        var game = scan.Games.Should().ContainSingle(game => game.LibraryId == log.Id, "the engine and its plugins are no games").Which;
        (game.Key, game.Name, game.BuildId, game.Platform, game.IsReady)
            .Should().Be((expected.Key, expected.Title, expected.Version, OperatingSystemKind.Windows, true));
        game.Launch.Should().Be(EpicLauncherSource.LauncherLink(expected.Key.StoreGameId, expected.ItemId, expected.AppName));
        (await provider.ProbeAsync(game, LibraryScanContext.Empty, Token)).Should().Be(game);
        (await StoreFileList.ReadAsync(PhysicalFileSystem.Instance, game.InstallDirectory, game.FileLists, Token))
            .Should().NotBeNull("the launcher keeps the game's file list in its folder, as the old one does");
    }

    private static ILibraryProvider[] RealStores()
    {
        var environment = LibraryEnvironment.ForCurrentUser();
        return
        [
            new SteamLibraryProvider(PhysicalFileSystem.Instance, WindowsRegistry.Instance, environment, TimeProvider.System,
                NullLogger<SteamLibraryProvider>.Instance),
            GogLibraryProvider.Create(PhysicalFileSystem.Instance, WindowsRegistry.Instance, WindowsSqliteReader.Instance, environment,
                NullLogger<GogLibraryProvider>.Instance),
            EpicLibraryProvider.Create(PhysicalFileSystem.Instance, WindowsRegistry.Instance, environment,
                NullLogger<EpicLibraryProvider>.Instance),
        ];
    }
}
