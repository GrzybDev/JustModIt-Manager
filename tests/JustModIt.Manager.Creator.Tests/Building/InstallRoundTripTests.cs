using System.Collections.Immutable;
using JustModIt.Manager.Core;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Patching;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Safety;
using JustModIt.Manager.Core.Tests.TestSupport;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Creator.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Creator.Tests.Building;

public sealed class InstallRoundTripTests : IDisposable
{
    private static readonly GameKey Key = new(StoreId.Steam, "1000001");
    private static readonly byte[] Original = Workspace.Bytes(8192, 11);
    private static readonly byte[] Proxy = Workspace.Bytes(6000, 12);
    private static readonly byte[] Strings = Workspace.Bytes(100_000, 13);

    private readonly Workspace _workspace = new();

    public InstallRoundTripTests()
    {
        _workspace.Game("ExampleGame.exe", Workspace.Bytes(4096, 10));
        _workspace.Game("dx11/lang_x64.dll", Original);
        _workspace.Game("data/strings.bin", Strings);
        _workspace.Author("dx11/lang_x64.dll", Proxy);
        _workspace.Author("dx11/lang_x64_o.dll", Original);
        _workspace.Author("data/strings.bin", Changed(Strings));
        _workspace.Author("data/fonts/extra.ttf", "font");
    }

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData(CreatorMode.Simple)]
    [InlineData(CreatorMode.Advanced)]
    public async Task Installs_the_proxy_package_and_restores_the_game_on_uninstall(CreatorMode mode)
    {
        var project = new CreatorProject { Metadata = new PackageMetadata { Title = "Example package", Version = "1" } };
        var comparison = await _workspace.CompareAsync();
        var plan = CreatorPlanner.Plan(comparison, project, project.Parts[0], Workspace.Version, Workspace.Options).Plan;
        if (mode == CreatorMode.Advanced)
        {
            plan = CreatorPlanner.Plan(comparison, project, project.Parts[0].ToAdvanced([(Workspace.Steam, plan)]), Workspace.Version, Workspace.Options).Plan;
        }

        var game = Workspace.Installed(plan.GameDirectory, Key, "100");
        var built = await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(plan,
            new BuildRequest { OutputPath = _workspace.Output("example.examplemod"), Game = game }, progress: null,
            TestContext.Current.CancellationToken);
        var before = Snapshot();
        await using var engine = Engine(game);

        var installed = await engine.InstallAsync(new InstallRequest(game, built.OutputPath, BackupChoice.GameFolder), progress: null,
            TestContext.Current.CancellationToken);

        built.Operations.OfType<RenameOperation>().Should().ContainSingle();
        installed.Warnings.Should().BeEmpty();
        Read("dx11/lang_x64.dll").Should().Equal(Proxy);
        Read("dx11/lang_x64_o.dll").Should().Equal(Original);
        Read("data/strings.bin").Should().Equal(Changed(Strings));
        Read("data/fonts/extra.ttf").Should().Equal(Workspace.Text("font"));

        await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null, TestContext.Current.CancellationToken);

        Snapshot().Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task Declared_files_come_back_after_the_software_changed_them()
    {
        using var workspace = new Workspace();
        workspace.Game("ExampleGame.exe", "exe");
        workspace.Game("data/list.idx", Workspace.Bytes(3000, 21));
        workspace.Author("tools/streamer.exe", "a program that rewrites the list");
        var plan = (await workspace.ReviewAsync(Workspace.Project(new ProjectPart()
            .WithRuntimeFile(new RuntimeFileChoice("data/list.idx", RuntimeFileKind.ChangesGameFile))
            .WithRuntimeFile(new RuntimeFileChoice("data/list_original.idx", RuntimeFileKind.CreatesFile))))).Plan;
        var game = Workspace.Installed(plan.GameDirectory, Key, "100");
        var built = await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(plan,
            new BuildRequest { OutputPath = workspace.Output("example.examplemod"), Game = game }, progress: null,
            TestContext.Current.CancellationToken);
        var before = Snapshot(workspace);
        await using var engine = Engine(game, workspace);
        var installed = await engine.InstallAsync(new InstallRequest(game, built.OutputPath, BackupChoice.GameFolder), progress: null,
            TestContext.Current.CancellationToken);

        File.Copy(workspace.GamePath("data/list.idx"), workspace.GamePath("data/list_original.idx"));
        await File.WriteAllBytesAsync(workspace.GamePath("data/list.idx"), Workspace.Bytes(2800, 22), TestContext.Current.CancellationToken);
        var uninstalled = await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null,
            TestContext.Current.CancellationToken);

        uninstalled.KeptFiles.Should().BeEmpty();
        Snapshot(workspace).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task Files_of_custom_steps_install_without_running_a_module_and_the_uninstall_leaves_the_game_as_it_was()
    {
        const string Hash = "2f27c020ef22a1368b5d6609ae6db32bb7da54ca805f5dd8c4d32d84881960e3";
        var token = TestContext.Current.CancellationToken;
        using var workspace = new Workspace();
        workspace.Game("Movies/intro.mp4", "INTRO");
        workspace.Author("subs/intro.srt", "[subtitles]");
        workspace.Author("ffmpeg.wasm", FakeModuleRunner.Module);
        StepItem Item(string from, string to) => new()
        {
            Files = new(ImmutableDictionary<string, string>.Empty.Add("in:film", from).Add("pkg:subtitles", "subs/intro.srt").Add("out:film", to)),
            Runs = [new StepRun("ffmpeg", ["{in:film}", "{pkg:subtitles}", "{out:film}"])],
        };
        var version = await workspace.VersionAsync(Workspace.Project(new ProjectPart
        {
            Mode = CreatorMode.Advanced,
            Steps =
            [
                new CustomStep { Title = "Films", Items = [Item("Movies/intro.mp4", "Movies/intro.mp4")] },
                new RenameFileStep("Movies/intro.mp4", "Movies/intro_pl.mp4"),
                new CustomStep { Items = [Item("Movies/intro_pl.mp4", "Movies/twice.mp4")] },
            ],
        }), Key);
        using var library = new ProjectLibrary(Path.Combine(workspace.Root, "library"), TimeProvider.System);
        var results = new StepResults(Path.Combine(workspace.Root, "app-data", "steps"), TimeProvider.System);
        var maker = new StepMaker(new FakeModuleRunner(), (_, _) => Task.FromResult(workspace.AuthorFile("ffmpeg.wasm")), results, library,
            Path.Combine(workspace.Root, "work"));
        var built = (await new ProjectBuilder(new XDelta3Patcher(), Workspace.Options, library, maker: maker).BuildAsync(new ProjectBuildRequest
        {
            ProjectId = Guid.NewGuid(),
            OutputFolder = workspace.OutputDirectory,
            Parts = [("", [version])],
            PackageName = (_, _) => "package",
            FallbackName = "package",
            ReplaceFiles = _ => Task.FromResult(false),
        }, null, token)).Single();
        var before = Snapshot(workspace);
        await using var engine = Engine(version.Game, workspace, new PackageReader
        {
            Supported = PackageCapabilities.Supported.Union([PackageCapabilities.ForOperation(PackageCapabilities.Custom), PackageCapabilities.WasiSandbox,
                PackageCapabilities.ForModule("ffmpeg", Hash)]).ToHashSet(),
        });

        var installed = await engine.InstallAsync(new InstallRequest(version.Game, built.Package.Path, BackupChoice.GameFolder), progress: null, token);

        File.Exists(workspace.GamePath("Movies/intro.mp4")).Should().BeFalse();
        (await File.ReadAllTextAsync(workspace.GamePath("Movies/intro_pl.mp4"), token)).Should().Be("INTRO[subtitles]");
        (await File.ReadAllTextAsync(workspace.GamePath("Movies/twice.mp4"), token)).Should().Be("INTRO[subtitles][subtitles]");

        await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null, token);

        Snapshot(workspace).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task Installs_a_plain_zip()
    {
        using var workspace = new Workspace();
        workspace.Game("ExampleGame.exe", "exe");
        workspace.Author("data/lang/xx.txt", "customized");
        var plan = (await workspace.ReviewAsync(new CreatorProject())).Plan;
        var game = Workspace.Installed(plan.GameDirectory, Key, "100");
        var built = await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(plan,
            new BuildRequest { OutputPath = workspace.Output("example.zip"), Game = game }, progress: null, TestContext.Current.CancellationToken);
        await using var engine = Engine(game, workspace);

        await engine.InstallAsync(new InstallRequest(game, built.OutputPath, BackupChoice.GameFolder), progress: null,
            TestContext.Current.CancellationToken);

        (await File.ReadAllTextAsync(workspace.GamePath("data/lang/xx.txt"), TestContext.Current.CancellationToken))
            .Should().Be("customized");
    }

    [Fact]
    public async Task A_changed_file_the_game_made_here_installs_where_the_game_made_none_or_another()
    {
        const string Frame = "cache/236/llu";
        var token = TestContext.Current.CancellationToken;
        using var author = new Workspace();
        using var clean = new Workspace();
        using var played = new Workspace();
        author.Game("LanternIsle.exe", "exe");
        author.Game("data/strings.txt", "original strings");
        author.Game(Frame, "a frame of this computer's screen");
        author.Author("data/strings.txt", "customized strings");
        author.Author(Frame, "the author's frame");
        // The project was saved while every file of the folder still counted as the store's, which made a patch of the frame.
        var frame = (await author.ReviewAsync(Workspace.Project())).Entries.Single(entry => entry.File.Path == Frame);
        var project = Workspace.Project(new ProjectPart().WithChoice(frame, FileChoice.Copy));
        foreach (var workspace in new[] { author, clean, played })
        {
            workspace.Shipped("LanternIsle.exe", "exe");
            workspace.Shipped("data/strings.txt", "original strings");
        }

        played.Game(Frame, "a frame of another player's screen");

        var plan = (await author.ReviewAsync(project)).Plan;
        var built = await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(plan,
            new BuildRequest { OutputPath = author.Output("example.examplemod"), Game = Workspace.Installed(plan.GameDirectory, Key, "100") },
            progress: null, token);

        frame.DefaultChoice.Should().Be(FileChoice.Patch);
        built.Operations.OfType<PatchOperation>().Should().ContainSingle().Which.Path.Should().Be("data/strings.txt");
        built.Operations.OfType<CopyOperation>().Should().ContainSingle().Which.Should().Match<CopyOperation>(copy => copy.Path == Frame && copy.Originals == null);
        foreach (var workspace in new[] { clean, played })
        {
            var before = Snapshot(workspace);
            var game = Workspace.Installed(workspace.GameDirectory, Key, "100");
            await using var engine = Engine(game, workspace);

            var installed = await engine.InstallAsync(new InstallRequest(game, built.OutputPath, BackupChoice.GameFolder), progress: null, token);

            installed.Warnings.Should().BeEmpty();
            File.ReadAllBytes(workspace.GamePath(Frame)).Should().Equal(Workspace.Text("the author's frame"));
            File.ReadAllBytes(workspace.GamePath("data/strings.txt")).Should().Equal(Workspace.Text("customized strings"));
            await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null, token);
            Snapshot(workspace).Should().BeEquivalentTo(before);
        }
    }

    [Fact]
    public async Task Files_the_author_already_copied_into_the_game_are_packaged_once_the_store_put_the_originals_back()
    {
        var token = TestContext.Current.CancellationToken;
        using var author = new Workspace();
        using var player = new Workspace();
        string original = new('o', 5000), proxy = new('p', 3000);
        foreach (var workspace in new[] { author, player })
        {
            workspace.Shipped("LanternIsle.exe", "exe");
            workspace.Shipped("data/strings.txt", "original strings");
            workspace.Shipped("bin/lang.dll", original);
        }

        foreach (var write in new Func<string, string, string>[] { author.Author, author.Game })
        {
            write("data/strings.txt", "customized strings");
            write("bin/lang.dll", proxy);
            write("bin/lang_o.dll", original);
        }

        var refused = (await author.ReviewAsync(Workspace.Project())).Plan;
        author.Game("data/strings.txt", "original strings");
        var plan = (await author.ReviewAsync(Workspace.Project())).Plan;
        var built = await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(plan,
            new BuildRequest { OutputPath = author.Output("example.examplemod"), Game = Workspace.Installed(plan.GameDirectory, Key, "100") }, progress: null, token);
        var before = Snapshot(player);
        var game = Workspace.Installed(player.GameDirectory, Key, "100");
        await using var engine = Engine(game, player);
        var installed = await engine.InstallAsync(new InstallRequest(game, built.OutputPath, BackupChoice.GameFolder), progress: null, token);

        refused.Findings.Should().ContainSingle(finding => finding.BlocksBuild).Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.ChangedStoreFile && finding.Path == "data/strings.txt");
        plan.Operations.Select(operation => (operation.Kind, operation.From, operation.Path)).Should().Equal(
            (OperationKind.Rename, "bin/lang.dll", "bin/lang_o.dll"), (OperationKind.Copy, null, "bin/lang.dll"), (OperationKind.Patch, null, "data/strings.txt"));
        installed.Warnings.Should().BeEmpty();
        Snapshot(player).Should().BeEquivalentTo(Snapshot(author.AuthorDirectory).Append(KeyValuePair.Create("LanternIsle.exe", before["LanternIsle.exe"])));
        await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null, token);
        Snapshot(player).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task Each_version_installs_byte_for_byte_in_its_own_layout()
    {
        var token = TestContext.Current.CancellationToken;
        using var steam = new Workspace();
        using var gog = new Workspace();
        foreach (var (workspace, folder) in new[] { (steam, "Ember Isles_Data"), (gog, "EmberIsles_Data") })
        {
            workspace.Game("EmberIsles.exe", "exe");
            workspace.Game($"{folder}/strings.bin", Strings);
            workspace.Game($"{folder}/lang_x64.dll", Original);
            workspace.Game($"{folder}/list.idx", Workspace.Bytes(3000, 14));
        }

        steam.Author("Ember Isles_Data/strings.bin", Changed(Strings));
        steam.Author("Ember Isles_Data/lang_x64.dll", Proxy);
        steam.Author("Ember Isles_Data/lang_x64_o.dll", Original);
        steam.Author("Ember Isles_Data/fonts/extra.ttf", "font");
        var part = new ProjectPart().WithRuntimeFile(new RuntimeFileChoice("Ember Isles_Data/list.idx", RuntimeFileKind.ChangesGameFile));
        var comparer = new FolderComparer(Workspace.Options);
        var project = await comparer.ListGameAsync(steam.GameDirectory, [], [], token);

        foreach (var (workspace, key, folder) in new[]
        {
            (steam, Key, "Ember Isles_Data"),
            (gog, Workspace.Gog, "EmberIsles_Data"),
        })
        {
            var listed = await comparer.ListGameAsync(workspace.GameDirectory, [], [], token);
            var comparison = await comparer.CompareAsync(new ComparisonRequest(listed.InLayout(FolderLayout.Detect(project, listed)), steam.AuthorDirectory, []),
                progress: null, token);
            var plan = CreatorPlanner.Plan(comparison, Workspace.Project(part), part, new ProjectVersion(new ProjectGame(key, "Ember Isles")),
                Workspace.Options).Plan;
            var game = Workspace.Installed(plan.GameDirectory, key, "100");
            var built = await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(plan,
                new BuildRequest { OutputPath = workspace.Output("example.examplemod"), Game = game }, progress: null, token);
            var before = Snapshot(workspace);
            await using var engine = Engine(game, workspace);

            var installed = await engine.InstallAsync(new InstallRequest(game, built.OutputPath, BackupChoice.GameFolder), progress: null, token);

            built.Operations.OfType<RenameOperation>().Should().ContainSingle().Which
                .Should().Be(new RenameOperation($"{folder}/lang_x64.dll", $"{folder}/lang_x64_o.dll"));
            built.Operations.OfType<CopyOperation>().Select(copy => copy.Path).Should().OnlyContain(path => path.StartsWith(folder + "/", StringComparison.Ordinal));
            built.Manifest!.RuntimeFiles!.Should().ContainSingle().Which.Path.Should().Be($"{folder}/list.idx");
            installed.Warnings.Should().BeEmpty();
            File.ReadAllBytes(workspace.GamePath($"{folder}/lang_x64.dll")).Should().Equal(Proxy);
            File.ReadAllBytes(workspace.GamePath($"{folder}/lang_x64_o.dll")).Should().Equal(Original);
            File.ReadAllBytes(workspace.GamePath($"{folder}/strings.bin")).Should().Equal(Changed(Strings));
            File.ReadAllBytes(workspace.GamePath($"{folder}/fonts/extra.ttf")).Should().Equal(Workspace.Text("font"));
            Directory.EnumerateDirectories(workspace.GameDirectory).Select(Path.GetFileName)
                .Should().BeEquivalentTo(folder, Workspace.HiddenFolderName);

            await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null, token);

            Snapshot(workspace).Should().BeEquivalentTo(before);
        }
    }

    [Fact]
    public async Task One_package_installs_on_both_versions_it_names_without_a_warning()
    {
        var token = TestContext.Current.CancellationToken;
        using var steam = new Workspace();
        using var gog = new Workspace();
        foreach (var workspace in new[] { steam, gog })
        {
            workspace.Game("LanternIsle.exe", "exe");
            workspace.Game("data/strings.bin", Strings);
            workspace.Game("data/lang_x64.dll", Original);
        }

        steam.Author("data/strings.bin", Changed(Strings));
        steam.Author("data/lang_x64.dll", Proxy);
        steam.Author("data/lang_x64_o.dll", Original);
        steam.Author("data/fonts/extra.ttf", "font");
        var project = Workspace.Project();
        var versions = new[] { await steam.VersionAsync(project, Key), await gog.VersionAsync(project, Workspace.Gog, authorDirectory: steam.AuthorDirectory) };
        var one = (await PackageGroups.GroupAsync(versions, new ContentHashes(PhysicalFileSystem.Instance), new InlineProgress<BuildProgress>(_ => { }), token))
            .Should().ContainSingle().Subject;

        var built = await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(one[0].Plan,
            new BuildRequest { OutputPath = steam.Output("example.examplemod"), Game = one[0].Game, AlsoFor = one[1..] }, progress: null, token);

        built.Manifest!.Targets.Select(target => target.Store).Should().Equal(StoreId.Steam, StoreId.Gog);
        built.Manifest.Targets.Should().OnlyContain(target => target.Folders == null);
        built.Manifest.Operations.Should().OnlyContain(operation => operation.Only == null);
        built.Manifest.Operations.OfType<PatchOperation>().Should().NotBeEmpty().And.OnlyContain(patch => patch.Alternatives == null);
        built.Manifest.Requires.Should().NotContain([PackageCapabilities.TargetFolders, PackageCapabilities.TargetsOnly, PackageCapabilities.PatchAlternatives]);
        foreach (var (workspace, version) in new[] { steam, gog }.Zip(versions))
        {
            var before = Snapshot(workspace);
            await using var engine = Engine(version.Game, workspace);

            var installed = await engine.InstallAsync(new InstallRequest(version.Game, built.OutputPath, BackupChoice.GameFolder), progress: null, token);

            installed.Warnings.Should().BeEmpty();
            File.ReadAllBytes(workspace.GamePath("data/strings.bin")).Should().Equal(Changed(Strings));
            File.ReadAllBytes(workspace.GamePath("data/lang_x64.dll")).Should().Equal(Proxy);
            File.ReadAllBytes(workspace.GamePath("data/lang_x64_o.dll")).Should().Equal(Original);
            await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null, token);
            Snapshot(workspace).Should().BeEquivalentTo(before);
        }
    }

    [Fact]
    public async Task An_add_on_patches_the_file_its_base_wrote()
    {
        var token = TestContext.Current.CancellationToken;
        var subtitled = Changed(Strings);
        Workspace.Bytes(300, 7).CopyTo(subtitled, 40_000);
        var addOn = Path.Combine(_workspace.Root, "subtitles");
        foreach (var (path, content) in new[] { ("data/strings.bin", subtitled), ("data/fonts/extra.ttf", Workspace.Text("subtitle font")) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(addOn, path))!);
            await File.WriteAllBytesAsync(Path.Combine(addOn, path), content, token);
        }

        var project = Workspace.Project();
        var basePlan = CreatorPlanner.Plan(await _workspace.CompareAsync(), project, project.Parts[0], Workspace.Version, Workspace.Options).Plan;
        var plan = CreatorPlanner.Plan(await _workspace.CompareAsync(authorDirectory: addOn), project, new ProjectPart { Name = "Subtitles" },
            Workspace.Version, Workspace.Options, basePlan: basePlan).Plan;

        plan.Operations.Select(operation => (operation.Kind, operation.Path, operation.Original?.FullPath)).Should().Equal(
            (OperationKind.Copy, "data/fonts/extra.ttf", null),
            (OperationKind.Patch, "data/strings.bin", _workspace.AuthorFile(Path.Combine("data", "strings.bin"))));
        plan.Findings.Should().BeEmpty("the add-on writes over what its base installs first");
        var game = Workspace.Installed(plan.GameDirectory, Key, "100");
        var packages = new List<string>();
        foreach (var (each, name) in new[] { (basePlan, "base.examplemod"), (plan, "subtitles.examplemod") })
        {
            packages.Add((await new PackageBuilder(new XDelta3Patcher(), Workspace.Options).BuildAsync(each,
                new BuildRequest { OutputPath = _workspace.Output(name), Game = game }, progress: null, token)).OutputPath);
        }

        var before = Snapshot();
        await using var engine = Engine(game);

        var installed = await engine.InstallAsync(new InstallRequest(game, [.. packages.Select(package => new InstallPart(package))], BackupChoice.GameFolder),
            progress: null, token);

        installed.LeftOut.Should().BeEmpty();
        Read("data/strings.bin").Should().Equal(subtitled);
        Read("data/fonts/extra.ttf").Should().Equal(Workspace.Text("subtitle font"));
        Read("dx11/lang_x64.dll").Should().Equal(Proxy);
        await engine.UninstallAsync(installed.Record.Id, replacedBy: null, progress: null, token);
        Snapshot().Should().BeEquivalentTo(before);
    }

    private static byte[] Changed(byte[] content)
    {
        var changed = (byte[])content.Clone();
        Workspace.Bytes(500, 99).CopyTo(changed, 1000);
        return changed;
    }

    private InstallEngine Engine(InstalledGame game, Workspace? workspace = null, PackageReader? packages = null)
    {
        var data = Path.Combine((workspace ?? _workspace).Root, "app-data");
        var options = new InstallEngineOptions
        {
            InstanceName = "ExampleApp",
            HiddenFolderName = Workspace.HiddenFolderName,
            InstallsDirectory = Path.Combine(data, "installs"),
            LeftoversDirectory = Path.Combine(data, "leftovers"),
            BackupsDirectory = Path.Combine(data, "backups"),
        };
        return new InstallEngine(options, packages ?? new PackageReader(), new StepResults(Path.Combine(data, "steps"), TimeProvider.System), new FileLockProbe(new NoHolders()),
            new FixedProbe(game), PhysicalVolumes.Instance, TimeProvider.System, NullLogger<InstallEngine>.Instance);
    }

    private byte[] Read(string path) => File.ReadAllBytes(_workspace.GamePath(path));

    private Dictionary<string, string> Snapshot() => Snapshot(_workspace);

    private static Dictionary<string, string> Snapshot(Workspace workspace) => Snapshot(workspace.GameDirectory);

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(folder, file).StartsWith(Workspace.HiddenFolderName, StringComparison.Ordinal))
            .ToDictionary(file => Path.GetRelativePath(folder, file), file => Convert.ToHexString(File.ReadAllBytes(file)));

    private sealed class FixedProbe(InstalledGame game) : IGameProbe
    {
        public Task<GameProbe> ProbeAsync(GameKey key, CancellationToken cancellationToken) =>
            Task.FromResult(new GameProbe(key, game, []));
    }

    private sealed class NoHolders : ILockHolderSource
    {
        public IReadOnlyList<FileHolder> FindHolders(IReadOnlyList<string> paths) => [];
    }
}
