using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Tests.TestSupport;

namespace JustModIt.Manager.Core.Tests.Installation;

public sealed class RuntimeFolderTests : IAsyncDisposable
{
    private readonly InstallHarness _harness = new();

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task Uninstalling_removes_a_declared_folder_the_game_lacked_with_what_the_software_wrote_and_leaves_one_it_had()
    {
        _harness.WriteGameFile("Plugins/player-plugin.dll", "the player's own plugin");
        var before = _harness.Snapshot();
        var result = await InstallAsync(new TestPackage().Copy("Loader/loader.dll", "loader").Copy("Loader/Logs/readme.txt", "logs go here")
            .DeclareFolder("Loader/Logs").DeclareFolder("UserLibs").DeclareFolder("Plugins"));
        var files = await _harness.FilesOnDiskAsync(result.Record.Id);
        _harness.WriteGameFile("Loader/Logs/26-12-20_21-5-7.log", "a run");
        _harness.WriteGameFile("Loader/Logs/old/26-12-19_9-1-2.log", "an older run");
        Directory.CreateDirectory(_harness.GameFile("UserLibs"));
        _harness.WriteGameFile("Plugins/written-by-the-loader.cfg", "the loader's");

        var uninstalled = await _harness.UninstallAsync(result.Record.Id);

        files.RuntimeDirectories.Should().Equal(["Loader/Logs", "UserLibs"], "the game had Plugins before the install");
        files.FormatVersion.Should().Be(InstalledFiles.CurrentFormatVersion, "an older version would leave what the folders hold");
        uninstalled.KeptFiles.Should().BeEmpty();
        var after = _harness.Snapshot();
        after.Remove("Plugins/written-by-the-loader.cfg").Should().BeTrue("a folder the game had keeps whatever lands in it");
        after.Should().BeEquivalentTo(before);
        Directory.Exists(_harness.GameFile("Loader")).Should().BeFalse();
        Directory.Exists(_harness.GameFile("UserLibs")).Should().BeFalse();
        _harness.AppFiles().Should().BeEmpty();
    }

    [Fact]
    public async Task A_declared_folder_never_takes_another_install_s_files_and_no_file_may_stand_where_it_goes()
    {
        var declaring = await InstallAsync(new TestPackage().Copy("Loader/loader.dll", "loader").DeclareFolder("Mods"));

        var writing = await _harness.InstallBlockedAsync(_harness.ManifestPackage(new TestPackage().Copy("Mods/other.dll", "another mod")));
        await _harness.UninstallAsync(declaring.Record.Id);
        _harness.WriteGameFile("Logs", "a file where the folder goes");
        var overFile = await _harness.InstallBlockedAsync(_harness.ManifestPackage(new TestPackage().Copy("Loader/loader.dll", "loader")
            .DeclareFolder("Logs")));

        writing.Issues.Should().Equal(new FileOwnedByOtherInstallIssue("Mods/other.dll", declaring.Record.Id));
        overFile.Issues.Should().Equal(new PathConflictIssue("Logs"));
    }

    [Fact]
    public async Task A_link_inside_a_declared_folder_is_never_followed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The link is a junction.");
        _harness.WriteGameFile("saves/slot1.sav", "the player's save");
        var result = await InstallAsync(new TestPackage().Copy("Loader/loader.dll", "loader").DeclareFolder("Loader/Logs"));
        Directory.CreateDirectory(_harness.GameFile("Loader/Logs"));
        _harness.LinkDirectory("Loader/Logs/saves", _harness.GameFile("saves"));

        await _harness.UninstallAsync(result.Record.Id);

        _harness.ReadGameFile("saves/slot1.sav").Should().Be("the player's save");
        Directory.Exists(_harness.GameFile("Loader/Logs/saves")).Should().BeTrue("the link stays, and so does the folder that holds it");
    }

    private Task<InstallResult> InstallAsync(TestPackage package) => _harness.InstallAsync(_harness.ManifestPackage(package));
}
