using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Library.Steam;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Tests.TestSupport;

namespace JustModIt.Manager.Core.Tests.Library.Steam;

public sealed class SteamLibraryProviderTests
{
    private static readonly GameKey Quest = new(StoreId.Steam, "1001");

    private readonly SteamTree _steam = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_installed_game_is_reported_with_its_details()
    {
        var written = new DateTimeOffset(2026, 4, 2, 8, 30, 0, TimeSpan.Zero);
        // Linux reads the build's system from Steam's cache; elsewhere it is the app's own.
        _steam.AddAppInfo();
        _steam.AddApp(1000, "Example Quest", writtenAt: written, buildId: "4242",
            extra: "\"UserConfig\" { \"language\" \"polish\" } " + Depots("1003"));

        var scan = await _steam.ScanAsync();

        scan.IsPresent.Should().BeTrue();
        scan.IsComplete.Should().BeTrue();
        scan.RecheckAt.Should().BeNull();
        scan.Libraries.Should().Equal(new LibraryLocation(_steam.RootId, SteamLibraryProvider.LibrarySource, _steam.RootId, LibraryState.Online));
        scan.Games.Should().Equal(new InstalledGame
        {
            Key = new GameKey(StoreId.Steam, "1000"),
            Name = "Example Quest",
            InstallDirectory = _steam.GameFolder("Example Quest", _steam.RootId),
            LibraryId = _steam.RootId,
            BuildId = "4242",
            State = GameInstallState.Installed,
            Reason = GameStateReason.None,
            StoreActivityAt = written,
            Platform = TestEnvironments.HostSystem,
            Languages = ["pl"],
            Content = ["1003@1"],
            FileLists = [Path.Join(_steam.RootId, "depotcache", "1003_1.manifest")],
            Launch = LaunchLink.TryCreate("steam://rungameid/1000"),
        });
    }

    [Fact]
    public async Task On_linux_the_installed_depots_tell_a_proton_build_from_a_native_one_and_the_cache_misses_are_read_again()
    {
        var steam = new SteamTree(Path.Join(TestEnvironments.Linux.HomeDirectory, ".local", "share", "Steam"), registered: false);
        steam.AddAppInfo();
        steam.AddApp(1000, "Run Through Proton", extra: Depots("1001", "1003"));
        steam.AddApp(3000, "Native", extra: Depots("3001"));
        steam.AddApp(2000, "Without Depots Of One System", extra: Depots("2001"));
        steam.AddApp(5000, "Without Any List", extra: Depots("5001"));
        steam.AddApp(7000, "Not Cached Yet", writtenAt: steam.Time.GetUtcNow() - TimeSpan.FromMinutes(25));
        var provider = steam.CreateProvider(TestEnvironments.Linux);

        var scan = await provider.ScanAsync(LibraryScanContext.Empty, Token);
        var probed = await provider.ProbeAsync(scan.Games.Single(game => game.Name == "Run Through Proton"), LibraryScanContext.Empty, Token);
        steam.AddAppInfo([.. SteamTree.AppInfo.Take(100)]);
        var damaged = await provider.ScanAsync(LibraryScanContext.Empty, Token);

        scan.Games.ToDictionary(game => game.Name, game => game.Platform).Should().BeEquivalentTo(new Dictionary<string, OperatingSystemKind>
        {
            ["Run Through Proton"] = OperatingSystemKind.Windows,
            ["Native"] = OperatingSystemKind.Linux,
            ["Without Depots Of One System"] = OperatingSystemKind.Windows,
            ["Without Any List"] = OperatingSystemKind.Windows,
            ["Not Cached Yet"] = OperatingSystemKind.Unknown,
        });
        scan.RecheckAt.Should().Be(steam.Time.GetUtcNow() + TimeSpan.FromMinutes(25), "the longer a game goes unnamed, the later it is looked for");
        probed!.Platform.Should().Be(OperatingSystemKind.Windows);
        damaged.Games.Should().HaveCount(5).And.OnlyContain(game => game.Platform == OperatingSystemKind.Unknown && game.IsReady);
        damaged.IsComplete.Should().BeTrue();
        steam.Time.Advance(TimeSpan.FromDays(1));
        (await provider.ScanAsync(LibraryScanContext.Empty, Token)).RecheckAt.Should().BeNull("after a day only the next scan looks again");
    }

    [Fact]
    public async Task On_linux_a_split_cache_tells_each_build_from_the_file_steam_keeps_the_game_in_and_a_damaged_file_costs_only_its_games()
    {
        var steam = new SteamTree(Path.Join(TestEnvironments.Linux.HomeDirectory, ".local", "share", "Steam"), registered: false);
        steam.AddAppInfo([]);
        steam.AddSplitAppInfo("appinfo_58.vdf", SteamTree.SplitAppInfo(1000));
        steam.AddSplitAppInfo("appinfo_fa.vdf", SteamTree.SplitAppInfo(3000));
        steam.AddApp(1000, "Run Through Proton", extra: Depots("1001", "1003"));
        steam.AddApp(3000, "Native", extra: Depots("3001"));
        var provider = steam.CreateProvider(TestEnvironments.Linux);

        var scan = await provider.ScanAsync(LibraryScanContext.Empty, Token);
        steam.AddSplitAppInfo("appinfo_fa.vdf", [.. SteamTree.SplitAppInfo(3000).Take(100)]);
        var damaged = await provider.ScanAsync(LibraryScanContext.Empty, Token);

        scan.Games.Select(game => (game.Name, game.Platform)).Should().BeEquivalentTo(
            [("Run Through Proton", OperatingSystemKind.Windows), ("Native", OperatingSystemKind.Linux)]);
        damaged.Games.Select(game => (game.Name, game.Platform)).Should().BeEquivalentTo(
            [("Run Through Proton", OperatingSystemKind.Windows), ("Native", OperatingSystemKind.Unknown)]);
    }

    [Fact]
    public async Task Queued_and_uninstalled_apps_are_hidden_even_with_a_leftover_folder()
    {
        _steam.AddApp(1001, "Queued", stateFlags: 2);
        _steam.AddApp(1003, "Uninstalled", stateFlags: 1);

        (await _steam.ScanAsync()).Games.Should().BeEmpty();
    }

    [Fact]
    public async Task An_installed_app_without_its_folder_is_broken()
    {
        _steam.AddApp(1001, "Example Quest", createFolder: false);

        var game = (await _steam.ScanAsync()).Games.Single();

        game.State.Should().Be(GameInstallState.Broken);
        game.Reason.Should().Be(GameStateReason.InstallDirectoryMissing);
        game.InstallDirectory.Should().BeEquivalentTo(_steam.GameFolder("Example Quest"));
    }

    [Fact]
    public async Task A_game_folder_spelled_in_another_letter_case_than_its_manifest_is_found()
    {
        _steam.AddApp(1001, "Example Quest", createFolder: false);
        _steam.Files.AddDirectory(_steam.GameFolder("EXAMPLE QUEST"));

        var game = (await _steam.ScanAsync()).Games.Single();

        game.State.Should().Be(GameInstallState.Installed);
        game.InstallDirectory.Should().BeEquivalentTo(_steam.GameFolder("EXAMPLE QUEST"));
    }

    [Fact]
    public async Task Soundtracks_and_tools_are_not_games()
    {
        _steam.AddApp(1001, "Example Soundtrack", createFolder: false);
        _steam.Files.AddDirectory(Path.Join(_steam.Root, "steamapps", "music", "Example Soundtrack"));
        _steam.AddApp(228980, "Steamworks Common Redistributables");
        _steam.AddApp(1003, "Proton 11.0");

        (await _steam.ScanAsync()).Games.Should().BeEmpty();
    }

    [Fact]
    public async Task A_damaged_manifest_is_reported_without_hiding_the_others()
    {
        _steam.AddApp(1001, "Example Quest");
        var written = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
        _steam.Files.AddFile(_steam.ManifestPath(1003), "\"AppState\" { \"appid\" \"1003\"", written);
        _steam.Files.AddFile(_steam.ManifestPath(1004), "\"AppState\" { \"appid\" \"1005\" \"installdir\" \"Copy\" }",
            SteamTree.WrittenAt);

        var scan = await _steam.ScanAsync();

        scan.Games.Select(game => game.Key).Should().Equal(Quest);
        scan.UnreadableGames.Should().Equal(
            new UnreadableGame(new GameKey(StoreId.Steam, "1003"), _steam.RootId, written),
            new UnreadableGame(new GameKey(StoreId.Steam, "1004"), _steam.RootId, SteamTree.WrittenAt));
        scan.Libraries.Single().UnreadableEntries.Should().Be(2);
    }

    [Fact]
    public async Task Only_files_named_exactly_like_manifests_are_read()
    {
        _steam.AddApp(1001, "Example Quest");
        foreach (var name in (string[])["appmanifest_1003.acf.tmp", "appmanifest_1004.acf.bak", "appmanifest_x.acf", "old_appmanifest_1005.acf"])
        {
            _steam.Files.AddFile(Path.Join(_steam.Root, "steamapps", name), "broken");
        }

        var scan = await _steam.ScanAsync();

        scan.Games.Select(game => game.Key).Should().Equal(Quest);
        scan.UnreadableGames.Should().BeEmpty();
    }

    [Fact]
    public async Task Downloads_show_work_the_manifest_does_not_and_left_over_data_only_warns()
    {
        var touched = _steam.Time.GetUtcNow() - TimeSpan.FromSeconds(20);
        _steam.AddApp(1001, "Left Over");
        _steam.AddDownload(1001);
        _steam.AddApp(1003, "Starting");
        _steam.AddDownload(1003, changedAt: touched);
        _steam.AddApp(1004, "First Install", stateFlags: 2);
        _steam.Files.AddFile(Path.Join(_steam.Root, "steamapps", "downloading", "state_1004_1005.patch"), "");

        var scan = await _steam.ScanAsync();

        var games = scan.Games.ToDictionary(game => game.Name);
        games["Left Over"].Should().Match<InstalledGame>(game => game.IsReady && game.Reason == GameStateReason.UnfinishedDownload);
        games["Starting"].Should().Match<InstalledGame>(game =>
            game.State == GameInstallState.Updating && game.Reason == GameStateReason.DownloadInProgress);
        games["First Install"].State.Should().Be(GameInstallState.Installing);
        scan.RecheckAt.Should().Be(touched + SteamDownloads.ActiveWindow,
            "the starting game is read again once its data counts as left over");
    }

    [Fact]
    public async Task The_registry_shows_an_update_the_manifest_does_not_and_is_watched()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Steam on Windows keeps its apps' updates in the registry.");
        _steam.AddApp(1001, "Example Quest");
        _steam.SetUpdating(1001);

        var scan = await _steam.ScanAsync();

        scan.Games.Single().State.Should().Be(GameInstallState.Updating);
        scan.Watch.RegistryKeys.Should().Equal(
            new WatchedRegistryKey(RegistryHive.CurrentUser, RegistryView.Default, SteamTree.SteamKey, IncludeSubkeys: false),
            new WatchedRegistryKey(RegistryHive.CurrentUser, RegistryView.Default, $@"{SteamTree.SteamKey}\Apps", IncludeSubkeys: true));
    }

    [Fact]
    public async Task A_folder_shared_by_several_apps_is_claimed_by_the_installed_one()
    {
        _steam.AddApp(1001, "Example Quest", installDir: "Shared", sizeOnDisk: 10);
        _steam.AddApp(1003, "Example Quest Playtest", installDir: "Shared", sizeOnDisk: 50, createFolder: false, stateFlags: 0x24);

        var game = (await _steam.ScanAsync()).Games.Should().ContainSingle().Subject;

        game.Key.Should().Be(Quest);
        game.State.Should().Be(GameInstallState.Installed);
    }

    [Fact]
    public async Task A_download_dated_far_ahead_by_a_wrong_clock_is_left_over_and_not_waited_for()
    {
        var now = _steam.Time.GetUtcNow();
        _steam.AddApp(1001, "Slightly Ahead");
        _steam.AddDownload(1001, changedAt: now + SafetyGate.ClockSkewTolerance);
        _steam.AddApp(1003, "Far Ahead");
        _steam.AddDownload(1003, changedAt: now + TimeSpan.FromDays(2));

        var scan = await _steam.ScanAsync();

        var games = scan.Games.ToDictionary(game => game.Name);
        games["Slightly Ahead"].State.Should().Be(GameInstallState.Updating);
        games["Far Ahead"].Should().Match<InstalledGame>(game => game.IsReady && game.Reason == GameStateReason.UnfinishedDownload);
        scan.RecheckAt.Should().Be(now + SafetyGate.ClockSkewTolerance + SteamDownloads.ActiveWindow);
    }

    [Fact]
    public async Task A_shared_folder_is_busy_while_another_app_in_it_updates()
    {
        var later = SteamTree.WrittenAt.AddMinutes(5);
        _steam.AddApp(1001, "Example Quest", installDir: "Shared", sizeOnDisk: 50);
        _steam.AddApp(1003, "Example Quest Episode", installDir: "Shared", stateFlags: 1030, writtenAt: later);

        var game = (await _steam.ScanAsync()).Games.Should().ContainSingle().Subject;

        game.Key.Should().Be(Quest);
        game.State.Should().Be(GameInstallState.Updating);
        game.Reason.Should().Be(GameStateReason.SharedFolderBusy);
        game.StoreActivityAt.Should().Be(later);
    }

    [Fact]
    public async Task Games_of_every_library_are_found_and_a_library_listed_twice_is_scanned_once()
    {
        var library = _steam.AddLibrary(TestPaths.Rooted('D', "SteamLibrary"));
        _steam.AddLibrary(library + Path.DirectorySeparatorChar);
        _steam.AddApp(1001, "Example Quest", library: library);
        _steam.AddApp(1003, "Root Game");

        var scan = await _steam.ScanAsync();

        scan.Libraries.Select(location => location.Id).Should().Equal(_steam.RootId, library);
        scan.Games.Single(game => game.Key == Quest).LibraryId.Should().Be(library);
        scan.Games.Should().HaveCount(2);
    }

    [Fact]
    public async Task Steam_keeps_the_file_lists_of_every_library_and_of_each_app_in_a_shared_folder_in_its_own_folder()
    {
        var library = _steam.AddLibrary(TestPaths.Rooted('D', "SteamLibrary"));
        var added = TestPaths.Rooted('E', "Games");
        _steam.Files.AddDirectory(Path.Join(added, "steamapps"));
        _steam.AddApp(1001, "Example Quest", library: library, installDir: "Shared", sizeOnDisk: 5000, extra: Depots("1002", "1003"));
        _steam.AddApp(1004, "Example Quest Episode", library: library, installDir: "Shared", extra: Depots("1003", "1005"));
        _steam.AddApp(2001, "Added By Hand", library: added, extra: Depots("2002"));

        var games = (await _steam.ScanAsync(added)).Games;
        var quest = games.Single(game => game.Key == Quest);
        var probed = await _steam.CreateProvider().ProbeAsync(quest, LibraryScanContext.Empty, Token);

        quest.FileLists.Should().Equal(Lists("1002_1", "1003_1", "1005_1"));
        games.Single(game => game.Key != Quest).FileLists.Should().Equal(Lists("2002_1"));
        probed.Should().Be(quest, "a probe that differs has the whole store read again");

        IEnumerable<string> Lists(params string[] names) =>
            names.Select(name => Path.Join(_steam.RootId, "depotcache", $"{name}.manifest"));
    }

    [Fact]
    public async Task A_library_reached_through_a_link_is_scanned_once()
    {
        var library = _steam.AddLibrary(TestPaths.Rooted('D', "SteamLibrary"));
        var linked = _steam.Files.AddDirectoryLink(TestPaths.Rooted('E', "Linked"), library);
        _steam.AddLibrary(linked, create: false);
        _steam.AddApp(1001, "Example Quest", library: library);

        var scan = await _steam.ScanAsync();

        scan.Libraries.Select(location => location.Id).Should().Equal(_steam.RootId, library);
        scan.Games.Should().ContainSingle();
    }

    [Fact]
    public async Task Unavailable_libraries_are_offline_but_a_root_is_always_online()
    {
        var missing = _steam.AddLibrary(TestPaths.Rooted('D', "Missing"), create: false);
        var unmounted = _steam.AddLibrary(TestPaths.Rooted('E', "Unmounted"), mounted: false);
        var noSteamApps = _steam.AddLibrary(_steam.Files.AddDirectory(TestPaths.Rooted('F', "NoSteamApps")), create: false);
        _steam.AddLibrary(_steam.Root, mounted: false);

        var scan = await _steam.ScanAsync();

        scan.Libraries.Select(location => (location.Id, location.State)).Should().Equal(
            (_steam.RootId, LibraryState.Online),
            (missing, LibraryState.Offline),
            (unmounted, LibraryState.Offline),
            (noSteamApps, LibraryState.Offline));
    }

    [Fact]
    public async Task The_old_list_format_and_the_config_copy_are_both_read()
    {
        var old = TestPaths.Rooted('D', "Old");
        var current = TestPaths.Rooted('E', "New");
        _steam.Files.AddDirectory(Path.Join(old, "steamapps"));
        _steam.Files.AddDirectory(Path.Join(current, "steamapps"));
        _steam.Files.AddFile(Path.Join(_steam.Root, "steamapps", "libraryfolders.vdf"),
            $"\"LibraryFolders\" {{ \"ContentStatsID\" \"1\" \"1\" \"{TestPaths.Escaped(old)}\" }}");
        _steam.Files.AddFile(Path.Join(_steam.Root, "config", "libraryfolders.vdf"),
            $"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{TestPaths.Escaped(current)}\" }} }}");

        var scan = await _steam.ScanAsync();

        scan.Libraries.Select(location => location.Id).Should().Equal(_steam.RootId, old, current);
        scan.IsComplete.Should().BeTrue();
    }

    [Fact]
    public async Task An_unreadable_library_list_keeps_the_root_and_marks_the_scan_incomplete()
    {
        _steam.AddApp(1001, "Example Quest");
        _steam.Files.AddFile(Path.Join(_steam.Root, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" {");
        _steam.Files.AddFile(Path.Join(_steam.Root, "config", "libraryfolders.vdf"), "\"libraryfolders\" { \"0\" ");

        var scan = await _steam.ScanAsync();

        scan.IsComplete.Should().BeFalse();
        scan.Libraries.Select(location => location.Id).Should().Equal(_steam.RootId);
        scan.Games.Should().ContainSingle();
    }

    [Fact]
    public async Task One_readable_copy_of_the_library_list_is_enough()
    {
        var library = _steam.AddLibrary(TestPaths.Rooted('D', "SteamLibrary"));
        _steam.Files.AddFile(Path.Join(_steam.Root, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" {");

        var scan = await _steam.ScanAsync();

        scan.IsComplete.Should().BeTrue();
        scan.Libraries.Select(location => location.Id).Should().Contain(library);
    }

    [Fact]
    public async Task Relative_library_paths_are_ignored()
    {
        _steam.Files.AddFile(Path.Join(_steam.Root, "config", "libraryfolders.vdf"),
            "\"libraryfolders\" { \"1\" { \"path\" \"SteamLibrary\" } }");

        (await _steam.ScanAsync()).Libraries.Should().ContainSingle();
    }

    [Fact]
    public async Task Roots_come_from_the_user_registry_then_the_machine_registry_then_program_files()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Steam on Windows keeps its folder in the registry.");
        var steam = new SteamTree(@"C:\Program Files (x86)\Steam", registered: false);
        steam.Files.AddDirectory(@"D:\Machine32\steamapps");
        steam.Files.AddDirectory(@"E:\Machine64\steamapps");
        steam.Files.AddDirectory(@"F:\User\steamapps");
        steam.Registry.SetText(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath", @"D:\Machine32");
        steam.Registry.SetText(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Valve\Steam", "InstallPath", @"E:\Machine64");
        steam.Registry.SetText(RegistryHive.CurrentUser, RegistryView.Default, SteamTree.SteamKey, "SteamPath", "f:/user");
        steam.Registry.SetText(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Other", "SteamPath", @"G:\Ignored");

        var scan = await steam.ScanAsync();

        scan.Libraries.Select(location => location.Id).Should().Equal(@"f:\user", @"D:\Machine32", @"E:\Machine64",
            @"C:\Program Files (x86)\Steam");
    }

    [Fact]
    public async Task Candidates_without_steamapps_are_not_roots()
    {
        _steam.Files.Remove(Path.Join(_steam.Root, "steamapps"));

        var scan = await _steam.ScanAsync();

        scan.IsPresent.Should().BeFalse();
        scan.Libraries.Should().BeEmpty();
    }

    [Fact]
    public async Task A_steam_whose_own_drive_is_gone_is_not_taken_for_uninstalled()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows tells a drive that is not attached from a folder that is gone.");
        var steam = new SteamTree(TestPaths.Rooted('E', "Steam"));
        steam.Files.AddDirectory(TestEnvironments.Windows.ProgramFilesX86!);
        var library = steam.AddLibrary(TestPaths.Rooted('D', "Library"));
        steam.AddApp(1001, "Example Quest", library: library);
        steam.AddApp(1003, "Root Game");
        var games = (await steam.ScanAsync()).Games;

        steam.Files.Remove(TestPaths.Rooted('E'));
        var unplugged = await steam.ScanAsync();
        steam.Files.AddDirectory(TestPaths.Rooted('E'));
        var uninstalled = await steam.ScanAsync();

        games.Should().HaveCount(2);
        unplugged.IsPresent.Should().BeTrue();
        unplugged.IsComplete.Should().BeFalse();
        games.Should().OnlyContain(game => unplugged.Describe(game) != null, "a game kept from an incomplete scan is not gone");
        uninstalled.IsPresent.Should().BeFalse();
        games.Should().OnlyContain(game => uninstalled.Describe(game) == null);
    }

    [Fact]
    public async Task Linux_roots_are_searched_natively_then_in_flatpak_and_snap()
    {
        var home = TestEnvironments.Linux.HomeDirectory;
        var files = new SteamTree(TestPaths.Rooted('U', "Unused"), registered: false);
        string[] roots =
        [
            Path.Join(home, "data", "Steam"),
            Path.Join(home, ".steam", "debian-installation"),
            Path.Join(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
            Path.Join(home, "snapdata", "steam", "common", ".steam", "root"),
        ];
        foreach (var root in roots)
        {
            files.Files.AddDirectory(Path.Join(root, "steamapps"));
        }

        files.Files.AddDirectoryLink(Path.Join(home, ".steam", "steam"), roots[0]);
        var linux = TestEnvironments.Linux with { XdgDataHome = Path.Join(home, "data"), SnapUserData = Path.Join(home, "snapdata") };

        var scan = await files.CreateProvider(linux).ScanAsync(LibraryScanContext.Empty, Token);

        scan.Libraries.Select(location => location.Id).Should().Equal(roots.Select(PathComparison.Normalize));
        scan.Watch.RegistryKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task The_mac_root_is_under_application_support()
    {
        var steam = new SteamTree(TestPaths.Rooted('U', "Unused"), registered: false);
        var mac = TestEnvironments.Windows with { Platform = AppPlatform.MacOS };
        var root = steam.Files.AddDirectory(Path.Join(mac.HomeDirectory, "Library", "Application Support", "Steam", "steamapps"));

        var scan = await steam.CreateProvider(mac).ScanAsync(LibraryScanContext.Empty, Token);

        scan.Libraries.Select(location => location.Id).Should().Equal(Path.GetDirectoryName(root));
    }

    [Fact]
    public async Task The_watch_plan_follows_the_libraries()
    {
        var library = _steam.AddLibrary(TestPaths.Rooted('D', "SteamLibrary"));
        _steam.AddLibrary(TestPaths.Rooted('E', "Unplugged"), create: false);
        var drive = _steam.Files.AddDirectory(TestPaths.Rooted('E'));
        _steam.AddDownload(1001);

        var watch = (await _steam.ScanAsync()).Watch;

        string[] entries = ["appmanifest_*.acf", "downloading", "libraryfolders.vdf"];
        watch.Folders.Should().Equal(
            new WatchedFolder(Path.Join(_steam.RootId, "steamapps"), entries),
            new WatchedFolder(Path.Join(_steam.RootId, "steamapps", "downloading"), []),
            new WatchedFolder(Path.Join(library, "steamapps"), entries),
            new WatchedFolder(drive, ["Unplugged"]),
            new WatchedFolder(Path.Join(_steam.RootId, "config"), ["libraryfolders.vdf"]));
    }

    [Fact]
    public async Task Without_steam_the_places_it_may_be_installed_to_are_watched()
    {
        var steam = new SteamTree(TestPaths.Rooted('U', "Unused"), registered: false);
        var programFiles = steam.Files.AddDirectory(TestEnvironments.Windows.ProgramFilesX86!);
        var home = steam.Files.AddDirectory(TestEnvironments.Linux.HomeDirectory);

        var windows = await steam.CreateProvider(TestEnvironments.Windows).ScanAsync(LibraryScanContext.Empty, Token);
        var linux = await steam.CreateProvider(TestEnvironments.Linux).ScanAsync(LibraryScanContext.Empty, Token);

        windows.IsPresent.Should().BeFalse();
        windows.Watch.Folders.Should().Equal(new WatchedFolder(programFiles, ["Steam"]));
        linux.IsPresent.Should().BeFalse();
        linux.Watch.Folders.Should().Equal(new WatchedFolder(home, [".local"]), new WatchedFolder(home, [".steam"]),
            new WatchedFolder(home, [".var"]), new WatchedFolder(home, ["snap"]));
    }

    [Fact]
    public async Task A_folder_the_player_added_is_scanned_as_a_library()
    {
        var steam = new SteamTree(TestPaths.Rooted('U', "Unused"), registered: false);
        var games = TestPaths.Rooted('E', "Games");
        var unplugged = TestPaths.Rooted('F', "Unplugged");
        steam.Files.AddDirectory(Path.Join(games, "steamapps"));
        steam.AddApp(1001, "Example Quest", library: games);

        var scan = await steam.ScanAsync(games, unplugged);

        scan.IsPresent.Should().BeTrue();
        scan.Libraries.Should().Equal(
            new LibraryLocation(games, SteamLibraryProvider.LibrarySource, games, LibraryState.Online, IsManual: true),
            new LibraryLocation(unplugged, SteamLibraryProvider.LibrarySource, unplugged, LibraryState.Offline, IsManual: true));
        scan.Games.Single().Key.Should().Be(Quest);
    }

    [Fact]
    public async Task A_library_whose_drive_does_not_answer_is_offline_while_the_others_are_read()
    {
        var slow = _steam.AddLibrary(TestPaths.Rooted('D', "Slow"));
        var other = _steam.AddLibrary(TestPaths.Rooted('E', "Other"));
        _steam.AddApp(1001, "Example Quest", library: slow);
        _steam.AddApp(1003, "Other Quest", library: other);
        using var files = new HangingFileSystem(_steam.Files);
        files.Hang(slow);

        var scan = await ScanRunningOutOfTimeAsync(files);

        scan.Libraries.Select(location => (location.Id, location.State)).Should().Equal(
            (_steam.RootId, LibraryState.Online),
            (slow, LibraryState.Offline),
            (other, LibraryState.Online));
        scan.Games.Select(game => game.Key.StoreGameId).Should().Equal("1003");
        scan.IsComplete.Should().BeFalse("a listed path that did not answer may stand for a library known under another one");
        scan.Watch.Folders.Should().NotContain(folder => PathComparison.IsWithin(slow, folder.Directory));
    }

    [Fact]
    public async Task A_root_whose_drive_does_not_answer_leaves_steam_present_and_the_scan_incomplete()
    {
        var games = TestPaths.Rooted('E', "Games");
        _steam.Files.AddDirectory(Path.Join(games, "steamapps"));
        _steam.AddApp(1001, "Example Quest", library: games);
        using var files = new HangingFileSystem(_steam.Files);
        files.Hang(_steam.Root);

        var scan = await ScanRunningOutOfTimeAsync(files, games);

        scan.IsPresent.Should().BeTrue();
        scan.IsComplete.Should().BeFalse();
        scan.Libraries.Select(location => location.Id).Should().Equal(games);
        scan.Games.Should().ContainSingle();
    }

    [Fact]
    public async Task A_probe_of_a_game_whose_drive_does_not_answer_is_offline()
    {
        var library = _steam.AddLibrary(TestPaths.Rooted('D', "Slow"));
        _steam.AddApp(1001, "Example Quest", library: library);
        var known = (await _steam.ScanAsync()).Games.Single();
        using var files = new HangingFileSystem(_steam.Files);
        files.Hang(library);
        var time = new CountingTimeProvider();

        var probing = _steam.CreateProvider(files: files).ProbeAsync(known, LibraryScanContext.Empty with { Access = new LibraryAccess(time, files) }, Token);
        await files.RunOutOfTimeAsync(time);
        var probed = await probing;

        probed!.State.Should().Be(GameInstallState.Offline);
        probed.Reason.Should().Be(GameStateReason.LibraryOffline);
        probed.LibraryId.Should().Be(known.LibraryId);
    }

    [Fact]
    public async Task A_probe_where_no_cache_tells_the_builds_waits_for_no_drive_but_the_games()
    {
        var steam = new SteamTree(TestPaths.Rooted('C', "Program Files (x86)", "Steam"), registered: false);
        var library = steam.AddLibrary(TestPaths.Rooted('D', "Games"));
        steam.AddApp(1001, "Example Quest", library: library);
        var known = (await steam.CreateProvider(TestEnvironments.Windows).ScanAsync(LibraryScanContext.Empty, Token)).Games.Single();
        using var files = new HangingFileSystem(steam.Files);
        files.Hang(steam.Root);

        var probed = await steam.CreateProvider(TestEnvironments.Windows, files)
            .ProbeAsync(known, LibraryScanContext.Empty with { Access = new LibraryAccess(new CountingTimeProvider(), files) }, Token)
            .WaitAsync(TimeSpan.FromSeconds(30), Token);

        probed!.State.Should().Be(GameInstallState.Installed);
    }

    [Fact]
    public async Task A_probe_reads_the_game_again()
    {
        _steam.AddApp(1001, "Example Quest");
        var provider = _steam.CreateProvider();
        var known = (await provider.ScanAsync(LibraryScanContext.Empty, Token)).Games.Single();
        _steam.AddApp(1001, "Example Quest", stateFlags: 1030);

        var probed = await provider.ProbeAsync(known, LibraryScanContext.Empty, Token);

        probed!.State.Should().Be(GameInstallState.Updating);
    }

    [Fact]
    public async Task A_probe_tells_a_download_steam_just_started_from_one_it_left_behind()
    {
        _steam.AddApp(1001, "Example Quest");
        var provider = _steam.CreateProvider();
        var known = (await provider.ScanAsync(LibraryScanContext.Empty, Token)).Games.Single();
        _steam.AddDownload(1001, changedAt: _steam.Time.GetUtcNow());

        var starting = await provider.ProbeAsync(known, LibraryScanContext.Empty, Token);
        _steam.Time.Advance(SteamDownloads.ActiveWindow);
        var leftOver = await provider.ProbeAsync(known, LibraryScanContext.Empty, Token);

        starting!.State.Should().Be(GameInstallState.Updating);
        leftOver!.IsReady.Should().BeTrue();
        leftOver.Reason.Should().Be(GameStateReason.UnfinishedDownload);
    }

    [Fact]
    public async Task A_probe_blocks_writing_when_the_game_cannot_be_read_or_its_library_is_gone()
    {
        _steam.AddApp(1001, "Example Quest");
        var provider = _steam.CreateProvider();
        var known = (await provider.ScanAsync(LibraryScanContext.Empty, Token)).Games.Single();

        _steam.Files.AddFile(_steam.ManifestPath(1001), "\"AppState\" {");
        var unreadable = await provider.ProbeAsync(known, LibraryScanContext.Empty, Token);
        _steam.Files.Remove(Path.Join(_steam.Root, "steamapps"));
        var offline = await provider.ProbeAsync(known, LibraryScanContext.Empty, Token);

        unreadable!.State.Should().Be(GameInstallState.Unknown);
        unreadable.Reason.Should().Be(GameStateReason.UnreadableStoreData);
        offline!.State.Should().Be(GameInstallState.Offline);
        offline.Reason.Should().Be(GameStateReason.LibraryOffline);
    }

    [Fact]
    public async Task A_probe_finds_a_game_moved_to_another_library_and_misses_an_uninstalled_one()
    {
        _steam.AddApp(1001, "Example Quest");
        _steam.AddApp(1003, "Uninstalled Later");
        var provider = _steam.CreateProvider();
        var games = (await provider.ScanAsync(LibraryScanContext.Empty, Token)).Games;
        var library = _steam.AddLibrary(TestPaths.Rooted('D', "SteamLibrary"));
        _steam.Files.Remove(_steam.ManifestPath(1001));
        _steam.AddApp(1001, "Example Quest", library: library);
        _steam.Files.Remove(_steam.ManifestPath(1003));

        var moved = await provider.ProbeAsync(games.Single(game => game.Key == Quest), LibraryScanContext.Empty, Token);
        var gone = await provider.ProbeAsync(games.Single(game => game.Key != Quest), LibraryScanContext.Empty, Token);

        moved!.LibraryId.Should().Be(library);
        gone.Should().BeNull();
    }

    [Theory]
    [InlineData]
    [InlineData("steamapps")]
    [InlineData("steamapps", "common")]
    [InlineData("steamapps", "common", "Example Quest")]
    public async Task A_library_with_manifests_or_a_folder_inside_it_is_evidence_of_that_library(params string[] below)
    {
        var library = _steam.Files.AddDirectory(TestPaths.Rooted('D', "SteamLibrary"));
        _steam.AddApp(1001, "Example Quest", library: library);

        var evidence = await _steam.CreateProvider().InspectFolderAsync(Path.Join([library, .. below]), Token);

        evidence.Should().Be(LibraryFolderEvidence.Accepted(library));
    }

    [Fact]
    public async Task A_folder_without_manifests_is_no_evidence_and_a_game_outside_a_library_is_named()
    {
        var empty = TestPaths.Rooted('D', "Empty");
        var game = TestPaths.Rooted('D', "Copied", "Game");
        var native = TestPaths.Rooted('D', "Copied", "Native");
        _steam.Files.AddDirectory(Path.Join(empty, "steamapps"));
        _steam.Files.AddFile(Path.Join(game, "steam_api64.dll"), "");
        _steam.Files.AddFile(Path.Join(native, "LibSteam_API.so"), "");

        var provider = _steam.CreateProvider();

        (await provider.InspectFolderAsync(empty, Token)).Should().Be(LibraryFolderEvidence.None);
        (await provider.InspectFolderAsync(game, Token))
            .Should().Be(LibraryFolderEvidence.Rejected(LibraryFolderRejection.GameOutsideLibrary));
        (await provider.InspectFolderAsync(native, Token))
            .Should().Be(LibraryFolderEvidence.Rejected(LibraryFolderRejection.GameOutsideLibrary));
    }

    private static string Depots(params string[] depots) =>
        "\"InstalledDepots\" { " + string.Concat(depots.Select(depot => $"\"{depot}\" {{ \"manifest\" \"1\" }} ")) + "}";

    private async Task<StoreScan> ScanRunningOutOfTimeAsync(HangingFileSystem files, params string[] manualFolders)
    {
        var time = new CountingTimeProvider();
        var scanning = _steam.CreateProvider(files: files)
            .ScanAsync(new LibraryScanContext([.. manualFolders]) { Access = new LibraryAccess(time, files) }, Token);
        await files.RunOutOfTimeAsync(time);
        return await scanning;
    }
}
