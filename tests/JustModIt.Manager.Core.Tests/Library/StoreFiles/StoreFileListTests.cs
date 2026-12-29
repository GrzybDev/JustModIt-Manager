using System.Security.Cryptography;
using System.Text;
using JustModIt.Manager.Core.Library.StoreFiles;
using JustModIt.Manager.Core.Tests.TestSupport;

namespace JustModIt.Manager.Core.Tests.Library.StoreFiles;

public sealed class StoreFileListTests
{
    private const int UserConfig = 1;
    private const int VersionedUserConfig = 2;
    private const int Folder = 64;
    private const int CustomExecutable = 128;
    private const int InstallScript = 256;
    private const int Symlink = 512;

    private static readonly string Game = TestPaths.Rooted('D', "Games", "Quiet Harbor");
    private static readonly string Cache = TestPaths.Rooted('C', "Steam", "depotcache");

    private static readonly StoreListEntry[] Files = [new("Data/Żagle.dat", "sails"), new("game.exe", "program")];

    private readonly InMemoryFileSystem _files = new();

    public static TheoryData<string, byte[]> UnreadableLists => new()
    {
        { "a Steam manifest with encrypted names", StoreListWriter.Steam(Files, hasEncryptedNames: true) },
        { "a GOG hash database of another version", StoreListWriter.Gog(Files, version: 2) },
        { "an Epic manifest with a longer header", StoreListWriter.Epic(Files, headerLength: 45) },
        { "an encrypted Epic manifest", StoreListWriter.Epic(Files, storage: 3) },
        { "an Epic manifest with a newer list of files", StoreListWriter.Epic(Files, fileListVersion: 3) },
        { "the JSON manifest of an older Epic game", Encoding.UTF8.GetBytes("""{ "ManifestFileVersion": "013000000000" }""") },
    };

    [Fact]
    public async Task Steams_depots_make_one_list_of_what_the_store_ships_at_each_path()
    {
        var game = Add(Cache, "1001_1.manifest", StoreListWriter.Steam(
        [
            new("Data", Flags: Folder), new(@"Data\Voices.pak", "English voices"), new(@"Data\Żagle.dat", "sails"), new("empty.txt"),
            new("current", "Data", Symlink), new("settings.ini", "defaults", UserConfig), new("install.vdf", "script", InstallScript),
        ]));
        var language = Add(Cache, "1002_2.manifest", StoreListWriter.Steam(
        [
            new(@"data\voices.pak", "Polish voices"), new(@"Data\Żagle.dat", "sails"), new("settings.ini", "other defaults"),
            new("keys.ini", "keys", VersionedUserConfig), new("game.exe", "program", CustomExecutable),
        ]));

        var list = await ReadAsync(game, language);

        list!.Files.Keys.Should().BeEquivalentTo(
            "Data/Voices.pak", "Data/Żagle.dat", "empty.txt", "settings.ini", "install.vdf", "keys.ini", "game.exe");
        list.Files["DATA/VOICES.PAK"].Should().Equal(Shipped("English voices"), Shipped("Polish voices"));
        list.Files["Data/Żagle.dat"].Should().Equal(Shipped("sails"));
        list.Files["empty.txt"].Should().Equal(Shipped(""));
        list.Files["install.vdf"].Should().Equal(Shipped("script"));
        list.Files["settings.ini"].Should().BeEmpty("the player's settings replace the ones Steam installs");
        list.Files["keys.ini"].Should().BeEmpty();
        list.Files["game.exe"].Should().BeEmpty();

        static StoreFileContent Shipped(string content) =>
            new(Encoding.UTF8.GetByteCount(content), StoreListWriter.Sha1(content), HashAlgorithmName.SHA1);
    }

    [Fact]
    public async Task The_lists_in_a_games_folder_count_when_none_is_named_with_those_of_its_dlc()
    {
        Add(Game, "goggame-1001.hashdb", StoreListWriter.Gog([new(@"Data\Żagle.dat", "sails"), new("game.exe", "program")]));
        Add(Game, "goggame-1002.hashdb", StoreListWriter.Gog([new(@"Data\Island.dat", "island")]));
        Add(Game, "unins000.exe", []);
        Add(Game, "Launch Quiet Harbor.lnk", []);
        Add(Game, "save.dat", []);
        Add(Path.Join(Game, ".egstore"), "0A1B2C.manifest", StoreListWriter.Epic(Files));

        var list = await ReadAsync();

        list!.Files.Keys.Should().BeEquivalentTo("Data/Żagle.dat", "game.exe", "Data/Island.dat",
            "goggame-1001.hashdb", "goggame-1002.hashdb", "unins000.exe", "Launch Quiet Harbor.lnk");
        list.Files["unins000.exe"].Should().BeEmpty("GOG's installer makes it, and the lists do not name it");
        list.Files["Data/Żagle.dat"].Should().Equal(new StoreFileContent(null, StoreListWriter.Md5("sails"), HashAlgorithmName.MD5));
        list.Files["Data/Island.dat"].Should().Equal(new StoreFileContent(null, StoreListWriter.Md5("island"), HashAlgorithmName.MD5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Epics_manifest_in_the_games_folder_lists_its_files_but_no_links_nor_an_update_under_way(byte storage)
    {
        var store = Path.Join(Game, ".egstore");
        Add(store, "0A1B2C.manifest", StoreListWriter.Epic([.. Files, new("current", Link: "Data")], storage));
        Add(Path.Join(store, "Pending"), "3D4E5F.manifest", StoreListWriter.Epic([new("next.dat", "next")]));

        var list = await ReadAsync();

        list!.Files.Keys.Should().BeEquivalentTo("Data/Żagle.dat", "game.exe");
        list.Files["Data/Żagle.dat"].Should().Equal(new StoreFileContent(null, StoreListWriter.Sha1("sails"), HashAlgorithmName.SHA1));
    }

    [Fact]
    public async Task A_missing_or_damaged_list_or_none_at_all_leaves_the_games_files_unknown()
    {
        var read = Add(Cache, "1001_1.manifest", StoreListWriter.Steam(Files));
        var damaged = Add(Cache, "1002_2.manifest", StoreListWriter.Steam(Files)[..^1]);

        (await ReadAsync(read)).Should().NotBeNull();
        (await ReadAsync(read, damaged)).Should().BeNull();
        (await ReadAsync(read, Path.Join(Cache, "1003_3.manifest"))).Should().BeNull();
        (await ReadAsync()).Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(UnreadableLists))]
    public async Task A_list_in_a_layout_the_app_does_not_read_leaves_the_games_files_unknown(string what, byte[] list)
    {
        (await ReadAsync(Add(Cache, "1001_1.manifest", list))).Should().BeNull(what);
    }

    [Fact]
    public void A_list_cut_short_is_damaged_and_one_changed_in_any_byte_fails_in_no_other_way()
    {
        Check(StoreListWriter.Steam(Files), (data, files) => SteamDepotManifest.Read(data, files));
        Check(StoreListWriter.Gog(Files), GogHashDatabase.Read);
        Check(StoreListWriter.Epic(Files), EpicManifest.Read);
        Check(StoreListWriter.Epic(Files, storage: 0), EpicManifest.Read);

        static void Check(byte[] list, Action<byte[], StoreFileList> read)
        {
            for (var length = 0; length < list.Length; length++)
            {
                FluentActions.Invoking(() => read(list[..length], new StoreFileList())).Should()
                    .Throw<InvalidDataException>($"the list ends after {length} of its {list.Length} bytes");
            }

            for (var changed = 0; changed < list.Length; changed++)
            {
                foreach (byte value in (byte[])[0, 0x7F, 0x80, 0xFF])
                {
                    var other = list.ToArray();
                    other[changed] = value;
                    try
                    {
                        read(other, new StoreFileList());
                    }
                    catch (InvalidDataException)
                    {
                    }
                }
            }
        }
    }

    private string Add(string folder, string name, byte[] list) => _files.AddFile(Path.Join(folder, name), list);

    private Task<StoreFileList?> ReadAsync(params string[] lists) =>
        StoreFileList.ReadAsync(_files, Game, lists, TestContext.Current.CancellationToken);
}
