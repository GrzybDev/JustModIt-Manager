using System.Text.Json;
using System.Text.Json.Serialization;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Library.Epic;
using JustModIt.Manager.Core.Library.Heroic;
using JustModIt.Manager.Core.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Core.Tests.Library.Epic;

public sealed class EpicInstallLogSourceTests
{
    private const string Header = """{"version":1,"writtenAt":"2026-03-01T08:00:00Z","entries":1}""";
    private const string Namespace = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";
    private const string ItemId = "11112222333344445555666677778888";
    private const string Id = "4FBDA9F39E21FE6564A51AAB980BCE51";
    private const string Torn = """{"installationId":"A0000000000000000000000000000009","complete":tr""";

    private static readonly string Data = EpicInstallLogSource.DataDirectory(TestEnvironments.Host)!;
    private static readonly string Log = Path.Join(Data, "installations.jsonl");
    private static readonly string Folder = TestPaths.Rooted('D', "Epic Games", "Example");
    private static readonly DateTimeOffset WrittenAt = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions LeavingOutNulls = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly InMemoryFileSystem _files = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_last_line_of_each_install_counts_and_only_games_are_listed()
    {
        AddCatalogue(
            ("item-not-installed", "Another Game", ["games"]),
            (ItemId, "Example Game", ["public", "games", "applications"]),
            ("item-tool", "Example Tool", ["public", "applications"]),
            ("item-expansion", "Example Expansion", ["games", "addons"]));
        WriteLog(
            Line(Id, Folder, version: null, complete: false),
            Line("A0000000000000000000000000000001", Place("Removed"), "removed", "item-removed"),
            Line("A0000000000000000000000000000002", Place("Engine"), "ue", "item-engine"),
            Line("A0000000000000000000000000000003", Place("Assets"), "assets", "item-assets", isFab: true),
            Line("A0000000000000000000000000000004", Folder, Namespace, "item-dlc", parent: Id),
            Line("A0000000000000000000000000000005", Place("Tool"), "tool", "item-tool"),
            Line("A0000000000000000000000000000006", Place("Expansion"), "expansion", "item-expansion"),
            Line(Id, Folder, version: "1.2.3"),
            """{"installationId":"A0000000000000000000000000000001","deleted":true}""");
        _files.AddFile(Log, await _files.ReadAllTextAsync(Log, int.MaxValue, Token) + Torn);

        var scan = await Scan();

        scan.Libraries.Should().Equal(new LibraryLocation(Log, "epic-launcher", Log, LibraryState.Online));
        scan.Games.Should().Equal(new InstalledGame
        {
            Key = new GameKey(StoreId.Epic, Namespace),
            Name = "Example Game",
            InstallDirectory = Folder,
            LibraryId = Log,
            BuildId = "1.2.3",
            State = GameInstallState.Installed,
            StoreActivityAt = WrittenAt,
            Platform = OperatingSystemKind.Windows,
            // No one has checked yet that the launcher takes its links on Linux.
            Launch = OperatingSystem.IsWindows()
                ? LaunchLink.TryCreate($"com.epicgames.launcher://apps/{Namespace}%3A{ItemId}%3AExample%20App?action=launch&silent=true")
                : null,
        });
        scan.Watch.Folders.Should().Contain(new WatchedFolder(Data, ["installations.jsonl"]));
    }

    [Fact]
    public async Task A_name_comes_from_the_catalogue_then_from_the_old_launchers_manifest_then_from_the_folder()
    {
        const string taken = "A0000000000000000000000000000001";
        const string plugin = "A0000000000000000000000000000002";
        WriteLog(
            Line(Id, Folder),
            Line(taken, Place("Taken Over"), "taken", "item-taken"),
            Line(plugin, Place("Plugin"), "plugin", "item-plugin"));
        AddManifest(Id, "Older Name", "\"games\"");
        AddManifest(taken, "Kept Name", "\"games\"");
        AddManifest(plugin, "Example Plugin", "\"games\", \"plugins/engine\"");
        AddCatalogue((ItemId, "Example Game", ["games"]));

        (await Scan()).Games.Select(game => game.Name).Should().BeEquivalentTo("Example Game", "Kept Name");

        _files.AddFile(Path.Join(Data, "cache", "prod", "catalog-cache.json"), """{"items":{"11112222""");
        _files.Remove(Path.Join(Data, "import-scan"));

        (await Scan()).Games.Select(game => game.Name).Should().BeEquivalentTo(["Example", "Taken Over", "Plugin"],
            "a catalogue caught mid-write costs the names and categories, never a game");
    }

    [Theory]
    [InlineData("first install", GameInstallState.Installing, GameStateReason.StoreBusy)]
    [InlineData("update", GameInstallState.Updating, GameStateReason.StoreBusy)]
    [InlineData("dlc install", GameInstallState.Installing, GameStateReason.StoreBusy)]
    [InlineData("pending download", GameInstallState.Updating, GameStateReason.DownloadInProgress)]
    [InlineData("update of another launcher", GameInstallState.Updating, GameStateReason.StoreBusy)]
    public async Task What_a_launcher_does_with_a_game_blocks_writing_it(string signal, GameInstallState state, GameStateReason reason)
    {
        WriteLog(
            Line(Id, Folder, version: signal == "first install" ? null : "1.0", complete: signal is not ("first install" or "update")),
            Line("A0000000000000000000000000000001", Folder, Namespace, "item-dlc", version: signal == "dlc install" ? null : "1.0",
                complete: signal != "dlc install", parent: Id));
        if (signal == "pending download")
        {
            _files.AddFile(Path.Join(Folder, ".egstore", "Pending", "Example.pak"), "chunk");
        }
        else if (signal == "update of another launcher")
        {
            var legendary = Path.Join(HeroicLauncher.ConfigDirectories(TestEnvironments.Host)[0], "legendaryConfig", "legendary");
            _files.AddFile(Path.Join(legendary, "installed.json"), $$"""
                { "ExampleApp": { "app_name": "ExampleApp", "install_path": "{{TestPaths.Escaped(Folder)}}", "platform": "Windows" } }
                """);
            _files.AddFile(Path.Join(legendary, "metadata", "ExampleApp.json"), $$"""{ "metadata": { "namespace": "{{Namespace}}" } }""");
            _files.AddFile(Path.Join(legendary, "tmp", "ExampleApp.resume"), "");
        }

        var game = (await Scan()).Games.Should().ContainSingle().Which;

        (game.State, game.Reason).Should().Be((state, reason));
    }

    [Theory]
    [InlineData(Header + "\n" + Torn + "\n")]
    [InlineData(Header + "\n[]\n")]
    [InlineData("""{"version":2,"entries":0}""" + "\n")]
    [InlineData(Header)]
    [InlineData("")]
    public async Task A_log_that_cannot_be_read_keeps_the_launchers_games_as_they_were(string log)
    {
        _files.AddFile(Log, log);

        var scan = await Scan();

        scan.Games.Should().BeEmpty();
        scan.Libraries.Should().Equal(new LibraryLocation(Log, "epic-launcher", Log, LibraryState.Unreadable));
    }

    [Fact]
    public async Task The_launcher_is_looked_for_in_each_systems_folder_and_awaited_until_it_is_there()
    {
        var linux = TestEnvironments.Linux;
        var xdg = TestPaths.Rooted('H', "xdg");
        _files.AddDirectory(Path.GetDirectoryName(Data)!);

        var scan = await Scan();

        scan.IsPresent.Should().BeFalse();
        scan.Watch.Folders.Should().Contain(new WatchedFolder(Path.GetDirectoryName(Data)!, ["com.epicgames.eglv2"]));
        EpicInstallLogSource.DataDirectory(TestEnvironments.Windows).Should().Be(
            TestPaths.Rooted('C', "Users", "Player", "AppData", "Local", "com.epicgames.eglv2"));
        EpicInstallLogSource.DataDirectory(linux).Should().Be(Path.Join(linux.HomeDirectory, ".local", "share", "com.epicgames.eglv2"));
        EpicInstallLogSource.DataDirectory(linux with { XdgDataHome = xdg }).Should().Be(Path.Join(xdg, "com.epicgames.eglv2"));
        EpicInstallLogSource.DataDirectory(linux with { Platform = AppPlatform.MacOS }).Should().Be(
            Path.Join(linux.HomeDirectory, "Library", "Application Support", "com.epicgames.eglv2"));
    }

    private Task<StoreScan> Scan() =>
        EpicLibraryProvider.Create(_files, new InMemoryRegistry(), TestEnvironments.Host, NullLogger<EpicLibraryProvider>.Instance)
            .ScanAsync(LibraryScanContext.Empty, Token);

    private void WriteLog(params string[] lines) => _files.AddFile(Log, string.Concat(lines.Prepend(Header).Select(line => line + "\n")));

    private string Line(string id, string folder, string catalogNamespace = Namespace, string itemId = ItemId, string? version = "1.0",
        bool complete = true, string? parent = null, bool isFab = false) =>
        JsonSerializer.Serialize(new
        {
            installationId = id,
            complete,
            dir = _files.AddDirectory(folder),
            platform = "Windows",
            @namespace = catalogNamespace,
            itemId,
            artifactId = "Example App",
            version,
            pendingVersion = complete ? null : "2.0",
            parentInstallationId = parent,
            isFab,
            sidecar = new { revision = 0 },
            writtenAt = WrittenAt,
        }, LeavingOutNulls);

    private void AddManifest(string id, string name, string categories) =>
        _files.AddFile(Path.Join(Data, "import-scan", "v1-items", $"{id}.item"),
            $$"""{ "DisplayName": "{{name}}", "AppCategories": [ {{categories}} ], "HostInstallationGuid": "" }""");

    private void AddCatalogue(params (string ItemId, string Title, string[] Categories)[] items) =>
        _files.AddFile(Path.Join(Data, "cache", "prod", "catalog-cache.json"), JsonSerializer.Serialize(new
        {
            items = items.ToDictionary(item => item.ItemId, item => new
            {
                item = new { id = item.ItemId, title = item.Title, categories = item.Categories.Select(path => new { path }) },
                cachedAt = 1,
            }),
            schemaVersion = 1,
            locale = "en",
        }));

    private static string Place(string name) => TestPaths.Rooted('D', "Epic Games", name);
}
