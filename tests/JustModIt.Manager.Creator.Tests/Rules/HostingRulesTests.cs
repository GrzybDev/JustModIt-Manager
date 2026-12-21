using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Rules;
using JustModIt.Manager.Creator.Tests.TestSupport;

namespace JustModIt.Manager.Creator.Tests.Rules;

public sealed class HostingRulesTests : IDisposable
{
    private static readonly CreatorProject Project = Workspace.Project();
    private static readonly ProjectPart Part = new();

    private readonly Workspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("bin/steam_api64.dll", OperationKind.Patch, true)]
    [InlineData("Binaries/Win64/EOSSDK-Win64-Shipping.dll", OperationKind.Rename, true)]
    [InlineData("EpicOnlineServices/EpicOnlineServicesInstaller.exe", OperationKind.Copy, false)]
    [InlineData("Galaxy64.dll", OperationKind.Copy, true)]
    [InlineData("bin/STEAMCLIENT.DLL", OperationKind.Delete, true)]
    public async Task Never_lets_a_package_touch_store_libraries(string library, OperationKind kind, bool inGame)
    {
        if (inGame)
        {
            _workspace.Game(library, Workspace.Bytes(4096, 1));
        }

        if (kind is OperationKind.Patch or OperationKind.Copy)
        {
            _workspace.Author(library, Workspace.Bytes(4000, 2));
        }

        var part = kind switch
        {
            OperationKind.Rename => Part.WithExtraStep(new RenameFileStep(library, library + ".bak")),
            OperationKind.Delete => Part.WithExtraStep(new DeleteFileStep(library)),
            OperationKind.Copy when inGame => Part.WithChoice((await ReviewAsync(Project)).Entries.Single(), FileChoice.Copy),
            _ => Part,
        };

        var plan = await PlanAsync(Workspace.Project(part));

        plan.Operations.Should().ContainSingle().Which.Kind.Should().Be(kind);
        plan.Findings.Where(finding => finding.Kind == FindingKind.StoreLibrary).Should().ContainSingle()
            .Which.Severity.Should().Be(FindingSeverity.Error);
    }

    [Theory]
    [InlineData("bin/game.cdx")]
    [InlineData("steam_settings/force_language.txt")]
    [InlineData("bin/SmartSteamEmu.ini")]
    [InlineData("OnlineFix64.dll")]
    [InlineData("Binaries/Win64/ScreamAPI.json")]
    public async Task Refuses_files_of_cracks_and_emulators(string path)
    {
        _workspace.Author(path, "data");

        var plan = await PlanAsync(Project);

        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.CircumventionFile && finding.Path == path && finding.BlocksBuild);
    }

    [Fact]
    public async Task Accepts_files_that_only_look_alike()
    {
        _workspace.Author("settings/steam.txt", "text");
        _workspace.Author("data/galaxy_names.txt", "names");
        _workspace.Author("docs/codex.txt", "lore");
        _workspace.Author("bin/GalaxyMap.dll", "map");

        var plan = await PlanAsync(Project);

        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.AddedLibrary && finding.Path == "bin/GalaxyMap.dll" && !finding.BlocksBuild);
    }

    [Fact]
    public async Task Refuses_to_carry_a_copy_of_a_game_file_when_no_single_original_can_be_renamed()
    {
        var content = Workspace.Bytes(4096, 1);
        _workspace.Game("a/one.bin", content);
        _workspace.Game("b/two.bin", content);
        _workspace.Author("c/three.bin", content);

        var plan = await PlanAsync(Project);

        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.CopyOfGameFile && finding.Path == "c/three.bin" && finding.RelatedPath != null);
        plan.Operations.Should().NotContain(operation => operation.Kind == OperationKind.Rename);
    }

    [Fact]
    public async Task Renaming_instead_of_copying_carries_no_game_file()
    {
        var original = Workspace.Bytes(8192, 1);
        _workspace.Game("bin/engine.dll", original);
        _workspace.Author("bin/engine.dll", Workspace.Bytes(6000, 2));
        _workspace.Author("bin/engine_o.dll", original);
        var review = await ReviewAsync(Project);

        var copied = await ReviewAsync(Workspace.Project(Part.WithChoice(
            review.Entries.Single(entry => entry.File.Path == "bin/engine_o.dll"), FileChoice.Copy)));

        review.Plan.Findings.Should().ContainSingle().Which.Kind.Should().Be(FindingKind.AddedLibrary,
            "the library put in place of the renamed one is the author's, unless the author says otherwise");
        copied.Plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.CopyOfGameFile && finding.RelatedPath == "bin/engine.dll");
    }

    [Fact]
    public async Task Asks_to_acknowledge_a_changed_archive_carried_whole_in_place_of_its_renamed_original()
    {
        var original = Workspace.Bytes(8192, 1);
        _workspace.Game("data/strings.pak", original);
        _workspace.Author("data/strings.pak", Workspace.Bytes(8200, 2));
        _workspace.Author("data/strings.pak.bak", original);

        var plan = await PlanAsync(Project);

        plan.Operations.Select(operation => operation.Kind).Should().Equal(OperationKind.Rename, OperationKind.Copy);
        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.WholeGameArchive && finding.Path == "data/strings.pak" && finding.Size == 8200
            && finding.BlocksBuild);
    }

    [Theory]
    [InlineData("Game.exe")]
    [InlineData("Game.x86_64")]
    [InlineData("bin/Game")]
    public async Task Lets_a_game_program_change_only_through_a_patch(string path)
    {
        _workspace.Game(path, Elf(4096, 1));
        _workspace.Author(path.ToLowerInvariant(), Elf(4200, 2));
        _workspace.Author("tools/converter.exe", Workspace.Bytes(2048, 3));
        var review = await ReviewAsync(Project);

        var copied = await ReviewAsync(Workspace.Project(Part.WithChoice(review.Entries.Single(entry => entry.File.Path == path), FileChoice.Copy)));

        review.Plan.Findings.Should().BeEmpty();
        copied.Plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.WholeGameExecutable && finding.Path == path);
    }

    [Fact]
    public async Task Tells_a_program_without_an_extension_by_its_header_never_by_its_mode()
    {
        var level = _workspace.Game("Data/level0", Workspace.Bytes(4096, 1));
        if (!OperatingSystem.IsWindows())
        {
            // As Steam leaves every game file, data files included.
            File.SetUnixFileMode(level, File.GetUnixFileMode(level) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute);
        }

        _workspace.Game("bin/server", Elf(4096, 2));
        _workspace.Author("Data/level0", Workspace.Bytes(4100, 3));
        _workspace.Author("tools/notes", "how the package was made");
        var part = Part.WithChoice((await ReviewAsync(Project)).Entries.Single(entry => entry.File.Path == "Data/level0"), FileChoice.Copy);

        var data = await PlanAsync(Workspace.Project(part));
        _workspace.Author("tools/patcher", Elf(2048, 4));
        var program = await PlanAsync(Workspace.Project(part.WithRuntimeFile(new RuntimeFileChoice("bin/server", RuntimeFileKind.ChangesGameFile))));

        data.Findings.Should().ContainSingle().Which.Kind.Should().Be(FindingKind.WholeGameFile);
        data.CarriesCode.Should().BeFalse();
        program.CarriesCode.Should().BeTrue();
        program.Findings.Should().Contain(finding => finding.Kind == FindingKind.RuntimeCode && finding.Path == "bin/server");
    }

    [Theory]
    [InlineData("data/config.xml", 64, FindingKind.WholeGameFile)]
    [InlineData("data/strings.pak", 64, FindingKind.WholeGameArchive)]
    [InlineData("data/voices.xyz", 4096, FindingKind.WholeGameArchive)]
    public async Task Asks_to_acknowledge_a_whole_game_file(string path, int size, FindingKind kind)
    {
        _workspace.Game(path, Workspace.Bytes(size, 1));
        _workspace.Author(path, Workspace.Bytes(size + 1, 2));
        var options = Workspace.Options with { Rules = HostingRuleSet.Default with { LargeFileBytes = 4096 } };
        var review = await _workspace.ReviewAsync(Project, options);
        var project = Workspace.Project(Part.WithChoice(review.Entries.Single(), FileChoice.Copy));

        var finding = (await _workspace.ReviewAsync(project, options)).Plan.Findings.Should().ContainSingle().Subject;
        var acknowledged = await _workspace.ReviewAsync(project.Acknowledge(finding.AcknowledgementKey!), options);
        _workspace.Author(path, Workspace.Bytes(size + 2, 3));
        var changed = await _workspace.ReviewAsync(project.Acknowledge(finding.AcknowledgementKey!), options);

        finding.Should().Match<PlanFinding>(found => found.Kind == kind && found.Severity == FindingSeverity.Warning
            && found.Size == size + 1 && found.BlocksBuild);
        acknowledged.Plan.CanBuild.Should().BeTrue();
        changed.Plan.CanBuild.Should().BeFalse("the file changed since the author acknowledged it");
    }

    [Fact]
    public async Task Takes_a_tools_licence_and_source_from_its_preset_until_the_author_gives_others_and_asks_without_one()
    {
        _workspace.Author("BepInEx/core/BepInEx.dll", "loader");
        _workspace.Author("doorstop_config.ini", "config");
        _workspace.Author("BepInEx/plugins/ExampleMod.dll", "plugin");
        var withoutPresets = Workspace.Options with
        {
            Rules = HostingRuleSet.Default with
            {
                ThirdPartyTools = [.. HostingRuleSet.Default.ThirdPartyTools.Select(tool => tool with { License = null, SourceUrl = null })],
            },
        };

        var preset = await PlanAsync(Project);
        var asked = (await _workspace.ReviewAsync(Project, withoutPresets)).Plan;
        var finding = asked.Findings.Should().ContainSingle().Subject;
        var plainly = (await _workspace.ReviewAsync(Project.Acknowledge(finding.AcknowledgementKey!), withoutPresets)).Plan;
        var noSource = await PlanAsync(Project.WithToolNotice(new ToolNotice("bepinex", "LGPL-2.1", "not a link")));
        var longLicence = await PlanAsync(Project.WithToolNotice(new ToolNotice("bepinex",
            new string('L', ThirdPartyNotice.MaxTextLength + 1), "https://example.com/loader/source")));
        var noticed = await PlanAsync(Project
            .WithToolNotice(new ToolNotice("bepinex", " LGPL-2.1 ", "https://example.com/loader/source"))
            .WithToolNotice(new ToolNotice("ue4ss", "MIT", "https://example.com/scripting/source")));

        preset.CanBuild.Should().BeTrue();
        preset.ThirdPartyNotices.Should().Equal(
            new ThirdPartyNotice { Name = "BepInEx", License = "LGPL-2.1", SourceUrl = "https://github.com/BepInEx/BepInEx" });
        finding.Should().Match<PlanFinding>(found => found.Kind == FindingKind.ThirdPartyTool && found.ToolId == "bepinex"
            && found.Path == "BepInEx/core/BepInEx.dll" && found.BlocksBuild);
        plainly.CanBuild.Should().BeFalse();
        noSource.CanBuild.Should().BeFalse("the author's notice takes the preset's place");
        longLicence.CanBuild.Should().BeFalse("the manifest could not carry the licence");
        noticed.CanBuild.Should().BeTrue();
        noticed.ThirdPartyNotices.Should().Equal(
            new ThirdPartyNotice { Name = "BepInEx", License = "LGPL-2.1", SourceUrl = "https://example.com/loader/source" });
        asked.Format.Should().Be(new PackageFormatDecision(PackageKind.Manifest, [FormatReason.CarriesThirdPartyNotices]),
            "a plain zip of these copies could not carry the notice");
    }

    [Fact]
    public async Task Takes_an_added_library_for_the_authors_code_unless_the_author_names_it_another_authors_tool()
    {
        _workspace.Author("plugins/subtitles.dll", "the translation's own library");
        _workspace.Author("plugins/hook.DLL", "a hooking library of another author");
        _workspace.Author("lib/libsubtitles.so.2", "the translation's own library for Linux");
        const string Source = "https://code.example.com/hook";

        var own = await PlanAsync(Project);
        var asked = await PlanAsync(Project.WithLibraryNotice(new LibraryNotice("plugins/hook.dll", "MIT", "")));
        var named = await PlanAsync(Project.WithLibraryNotice(new LibraryNotice("plugins/hook.dll", " MIT ", Source)));
        var titled = await PlanAsync(Project.WithLibraryNotice(new LibraryNotice("plugins/hook.dll", "MIT", Source, " Example Hook ")));
        var ownAgain = await PlanAsync(Project.WithLibraryNotice(new LibraryNotice("plugins/hook.dll", "MIT", Source))
            .WithoutLibraryNotice("plugins/HOOK.dll"));

        own.Findings.Should().HaveCount(3).And.OnlyContain(finding => finding.Kind == FindingKind.AddedLibrary && !finding.BlocksBuild);
        own.Format.Kind.Should().Be(PackageKind.Zip);
        asked.Findings.Single(finding => finding.BlocksBuild).Path.Should().Be("plugins/hook.DLL");
        asked.Format.Should().Be(new PackageFormatDecision(PackageKind.Manifest, [FormatReason.CarriesThirdPartyNotices]));
        named.CanBuild.Should().BeTrue();
        named.ThirdPartyNotices.Should().ContainSingle().Which.Should().BeEquivalentTo(new ThirdPartyNotice
        {
            Name = "hook.DLL", License = "MIT", SourceUrl = Source, Paths = ["plugins/hook.DLL"],
        });
        titled.ThirdPartyNotices.Should().ContainSingle().Which.Name.Should().Be("Example Hook", "the author named the tool");
        ownAgain.Should().BeEquivalentTo(own);
    }

    [Fact]
    public async Task Names_at_most_as_many_tools_and_libraries_as_a_manifest_holds_counting_those_still_to_be_filled_in()
    {
        _workspace.Author("dinput8.dll", "loader");
        for (var i = 0; i < ThirdPartyNotice.MaxPerPackage; i++)
        {
            _workspace.Author($"plugins/hook{i}.dll", $"hook {i}");
        }

        var full = Enumerable.Range(0, ThirdPartyNotice.MaxPerPackage - 1).Aggregate(
            Project.WithToolNotice(new ToolNotice("asi-loader", "MIT", "https://example.com/loader/source")),
            (project, i) => project.WithLibraryNotice(new LibraryNotice($"plugins/hook{i}.dll", "MIT", "https://code.example.com/hooks")));

        var atLimit = await PlanAsync(full);
        var overLimit = await PlanAsync(full.WithLibraryNotice(
            new LibraryNotice($"plugins/hook{ThirdPartyNotice.MaxPerPackage - 1}.dll", License: "", SourceUrl: "")));

        atLimit.CanBuild.Should().BeTrue();
        atLimit.ThirdPartyNotices.Should().HaveCount(ThirdPartyNotice.MaxPerPackage);
        overLimit.Findings.Should().ContainSingle(finding => finding.Kind == FindingKind.TooManyThirdPartyNotices)
            .Which.BlocksBuild.Should().BeTrue();
    }

    [Fact]
    public async Task Tells_loaders_apart()
    {
        _workspace.Author("scripts/example-mod.asi", "plugin");
        _workspace.Author("dinput8.dll", "loader");
        _workspace.Author("ue4ss/Mods/ExampleMod/main.lua", "mod");
        _workspace.Author("MelonLoader/MelonLoader.dll", "loader");

        var plan = await PlanAsync(Project);

        plan.Findings.Select(finding => finding.ToolId).Should().BeEquivalentTo("asi-loader", "ue4ss", "melonloader");
    }

    [Theory]
    [InlineData("MelonLoader/net35/MelonLoader.dll", "melonloader")]
    [InlineData("BepInEx/core/BepInEx.dll", "bepinex")]
    public async Task A_proxy_library_that_several_loaders_use_belongs_to_the_loader_the_package_carries(string loader, string tool)
    {
        _workspace.Author(loader, "loader");
        _workspace.Author("winhttp.dll", "bootstrap");

        var plan = await PlanAsync(Project);

        plan.Findings.Where(finding => finding.Kind == FindingKind.ThirdPartyTool).Should().ContainSingle()
            .Which.ToolId.Should().Be(tool);
        plan.Findings.Should().NotContain(finding => finding.Kind == FindingKind.AddedLibrary, "the bootstrap is the loader's own file");
    }

    [Fact]
    public async Task Warns_of_a_game_file_the_package_needs_that_changed_well_after_the_store_installed_the_game()
    {
        var installed = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(_workspace.Game("UserData/Loader.cfg", "rewritten by an earlier run of a loader"), installed.AddDays(3).UtcDateTime);
        File.SetLastWriteTimeUtc(_workspace.Game("data/strings.bin", "as the store installed it"), installed.AddMinutes(30).UtcDateTime);
        _workspace.Author("UserData/Loader.cfg", "the translation's settings");
        _workspace.Author("data/strings.bin", "translated strings");
        var comparison = await _workspace.CompareAsync();
        PackagePlan Plan(CreatorProject project, DateTimeOffset? updated) =>
            CreatorPlanner.Plan(comparison, project, project.Parts[0], Workspace.Version, Workspace.Options, storeUpdatedAt: updated).Plan;

        var warned = Plan(Project, installed);
        var finding = warned.Findings.Should().ContainSingle(found => found.Kind == FindingKind.ChangedAfterStoreInstall).Subject;
        var accepted = Plan(Project.Acknowledge(finding.AcknowledgementKey!), installed);

        warned.Operations.Select(operation => (operation.Kind, operation.Path)).Should().Contain(
            [(OperationKind.Patch, "UserData/Loader.cfg"), (OperationKind.Patch, "data/strings.bin")]);
        finding.Should().Match<PlanFinding>(found => found.Path == "UserData/Loader.cfg" && found.BlocksBuild,
            "a file written within the hour of the install is the store's own");
        accepted.Findings.Should().NotContain(found => found.BlocksBuild);
        Plan(Project, updated: null).Findings.Should().NotContain(found => found.Kind == FindingKind.ChangedAfterStoreInstall,
            "a store that names no time warns of nothing");
    }

    [Fact]
    public async Task The_author_says_which_tool_a_file_belongs_to_or_that_it_is_none_s()
    {
        _workspace.Author("MelonLoader/net35/MelonLoader.dll", "loader");
        _workspace.Author("winhttp.dll", "bootstrap");

        var told = await PlanAsync(Project.WithToolChoice("winhttp.dll", "bepinex"));
        var none = await PlanAsync(Project.WithToolChoice("winhttp.dll", ""));
        var unknown = await PlanAsync(Project.WithToolChoice("winhttp.dll", "a-tool-the-rules-dropped"));

        told.Tools.Select(tool => (tool.Id, string.Join(',', tool.Paths))).Should().Equal(
            ("melonloader", "MelonLoader/net35/MelonLoader.dll"), ("bepinex", "winhttp.dll"));
        none.Tools.Should().ContainSingle().Which.Paths.Should().Equal("MelonLoader/net35/MelonLoader.dll");
        none.Findings.Should().ContainSingle(finding => finding.Kind == FindingKind.AddedLibrary).Which.Path.Should().Be("winhttp.dll");
        unknown.Tools.Should().ContainSingle().Which.Paths.Should().HaveCount(2, "a tool the rules no longer name leaves the file to them");
    }

    [Fact]
    public async Task A_library_belongs_to_the_tool_its_version_resource_names_before_its_folder_or_its_name()
    {
        // A managed assembly carries a version resource on every system, which a native loader's library has only on Windows.
        var assembly = typeof(HostingRuleSet).Assembly.Location;
        var description = System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly).FileDescription!;
        _workspace.Author("BepInEx/core/BepInEx.dll", "loader");
        _workspace.Author("winhttp.dll", File.ReadAllBytes(assembly));
        _workspace.Author("plugins/renamed.dll", File.ReadAllBytes(assembly));
        var options = Workspace.Options with
        {
            Rules = HostingRuleSet.Default with
            {
                ThirdPartyTools =
                [
                    .. HostingRuleSet.Default.ThirdPartyTools,
                    new ThirdPartyTool("example-loader", "Example Loader", [], []) { Descriptions = [description.ToUpperInvariant()] },
                ],
            },
        };

        var plan = (await _workspace.ReviewAsync(Project, options)).Plan;

        description.Should().NotBeNullOrWhiteSpace();
        plan.Tools.Select(tool => (tool.Id, tool.Paths.Count, tool.Recognized?.Description)).Should().Equal(
            ("bepinex", 1, null), ("example-loader", 2, description));
        plan.Findings.Should().NotContain(finding => finding.Kind == FindingKind.AddedLibrary);
    }

    [Theory]
    [InlineData("saves/slot1.dat", FindingKind.RuntimeSave)]
    [InlineData("Profile/AUTOSAVE.SAV", FindingKind.RuntimeSave)]
    [InlineData("bin/steam_api64.dll", FindingKind.StoreLibrary)]
    [InlineData("steam_settings/force_language.txt", FindingKind.CircumventionFile)]
    public async Task Never_lets_software_of_a_package_change_a_save_a_store_library_or_a_crack_file(string path, FindingKind kind)
    {
        _workspace.Author("tools/streamer.exe", "program");

        var plan = await PlanAsync(Workspace.Project(Part.WithRuntimeFile(new RuntimeFileChoice(path, RuntimeFileKind.CreatesFile))));

        plan.Findings.Should().Contain(finding => finding.Kind == kind && finding.Severity == FindingSeverity.Error
            && finding.RuntimeIndex == 0);
    }

    [Fact]
    public async Task Asks_about_program_code_and_game_settings_the_software_changes_until_the_author_accepts()
    {
        _workspace.Author("tools/streamer.exe", "program");
        _workspace.Game("config/settings.ini", "volume=5");
        var project = Workspace.Project(Part
            .WithRuntimeFile(new RuntimeFileChoice("scripts/cache.asi", RuntimeFileKind.CreatesFile))
            .WithRuntimeFile(new RuntimeFileChoice("config/settings.ini", RuntimeFileKind.ChangesGameFile)));

        var asked = await PlanAsync(project);
        var acknowledged = asked.Findings.Aggregate(project, (accepted, finding) => accepted.Acknowledge(finding.AcknowledgementKey!));
        var accepted = await PlanAsync(acknowledged);
        _workspace.Game("config/settings.ini", "volume=10");
        var changed = await PlanAsync(acknowledged);

        asked.Findings.Select(finding => (finding.Kind, finding.AcknowledgementKey, finding.BlocksBuild)).Should().Equal(
            (FindingKind.RuntimeCode, "runtime-code:scripts/cache.asi", true),
            (FindingKind.RuntimeSettings, "runtime-settings:config/settings.ini:8", true));
        accepted.CanBuild.Should().BeTrue();
        changed.Findings.Where(finding => finding.BlocksBuild).Should().ContainSingle()
            .Which.Kind.Should().Be(FindingKind.RuntimeSettings);
    }

    [Fact]
    public async Task Takes_the_settings_the_package_writes_for_its_own()
    {
        _workspace.Author("tools/streamer.exe", "program");
        _workspace.Game("tools/streamer.ini", "default");
        _workspace.Author("tools/streamer.ini", "the settings of the package");
        var review = await ReviewAsync(Project);

        var plan = await PlanAsync(Workspace.Project(Part
            .WithChoice(review.Entries.Single(entry => entry.File.Path == "tools/streamer.ini"), FileChoice.Copy)
            .WithRuntimeFile(new RuntimeFileChoice("tools/streamer.ini", RuntimeFileKind.ChangesGameFile))));

        plan.Findings.Should().NotContain(finding => finding.Kind == FindingKind.RuntimeSettings);
    }

    private static byte[] Elf(int size, int seed) => [0x7F, (byte)'E', (byte)'L', (byte)'F', .. Workspace.Bytes(size - 4, seed)];

    private Task<CreatorReview> ReviewAsync(CreatorProject project) => _workspace.ReviewAsync(project);

    private async Task<PackagePlan> PlanAsync(CreatorProject project) => (await ReviewAsync(project)).Plan;
}
