using System.IO.Compression;
using JustModIt.Manager.Core;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Patching;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Creator.Tests.TestSupport;
using static JustModIt.Manager.Creator.Tests.TestSupport.StepWorkshop;

namespace JustModIt.Manager.Creator.Tests.Building;

public sealed class StepBuildTests : IDisposable
{
    private static readonly IReadOnlySet<string> SupportedWithSteps = PackageCapabilities.Supported.Union([PackageCapabilities.ForOperation(PackageCapabilities.Custom),
        PackageCapabilities.WasiSandbox, PackageCapabilities.ForModule("ffmpeg", Ffmpeg)]).ToHashSet();

    private readonly Guid _id = Guid.NewGuid();
    private readonly StepWorkshop _shop = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _shop.Dispose();

    [Fact]
    public async Task A_player_s_computer_makes_the_very_files_from_the_package_alone()
    {
        // A version with other folders and spelling, whose package names its files as they lie there.
        Directory.Move(_shop.Gog.GamePath("Data"), _shop.Gog.GamePath("GameData"));
        File.Move(_shop.Gog.GamePath("GameData/ending.mp4"), _shop.Gog.GamePath("GameData/Ending.MP4"));
        var project = Project(new CustomStep { Title = "Films", Items = [Film("intro"), Film("ending")] },
            new RenameFileStep("Data/intro.mp4", "Data/intro_pl.mp4"),
            new CustomStep { Items = [Item([new StepRun("tools/baker.wasm", ["{in:film}", "baked", "{out:atlas}"])], ("in:film", "Data/intro_pl.mp4"), ("out:atlas", "Data/atlas.dat"))] });
        var version = await _shop.Gog.VersionAsync(project, Workspace.Gog, new FolderLayout([new FolderRename("Data", "GameData")]), _shop.Steam.AuthorDirectory);

        var built = (await BuildAsync([("", [version])])).Single();

        var manifest = built.Result.Manifest!;
        manifest.Requires.Should().Equal("op:custom", "op:rename", "sandbox:wasi@1");
        manifest.Modules!.Select(module => (module.Id, module.Source, module.Notice)).Should().Equal(("ffmpeg", null, null), ("module-2", "files/modules/tools/baker.wasm", "Font Baker"));
        await using var archive = await ZipFile.OpenReadAsync(built.Package.Path, Token);
        archive.Entries.Select(entry => entry.FullName).Should().OnlyHaveUniqueItems("both films take the same font");
        await using var package = await new PackageReader { Supported = SupportedWithSteps }.OpenAsync(built.Package.Path, null, null, Token);
        var game = Directory.GetFiles(_shop.Gog.GameDirectory, "*", SearchOption.AllDirectories).ToDictionary(file => PackagePath.FromFullPath(_shop.Gog.GameDirectory, file), File.ReadAllText);
        foreach (var step in package.Steps)
        {
            if (step is RenameStep rename)
            {
                game.Remove(rename.From, out var moved);
                game[rename.To] = moved!;
                continue;
            }

            var made = step.Should().BeOfType<RunModulesStep>().Subject;
            version.Plan.Operations.Should().ContainSingle(operation => operation.Path == made.Outputs[0].Path.Replace("GameData", "Data", StringComparison.Ordinal))
                .Which.Item!.ModulePaths.Should().BeEquivalentTo(made.Paths, "the modules see the same names on both computers");
            var files = made.Inputs.ToDictionary(input => input.ModulePath, input => game[input.Path]);
            foreach (var payload in made.Payloads)
            {
                using var reader = new StreamReader(await archive.GetEntry(payload.Entry)!.OpenAsync(Token));
                files[payload.ModulePath] = await reader.ReadToEndAsync(Token);
            }

            made.Results.Single().Inputs.Should().BeEquivalentTo(made.Inputs.ToDictionary(input => input.Name, input => ContentOf(game[input.Path])));
            files = _shop.Runner.Run(made.Runs.Select(run => StepArguments.Expand(run, made.Paths)), files);
            foreach (var output in made.Outputs)
            {
                game[output.Path] = files[output.ModulePath];
                made.Results.Single().Outputs[output.Name].Should().Be(ContentOf(game[output.Path]));
                _shop.Results.Has(ContentOf(game[output.Path])).Should().BeTrue("a test install takes the file as it is");
            }
        }

        game.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["GameData/intro_pl.mp4"] = "INTRO[intro's subtitles](font)0INTRO[intro's subtitles](font)1",
            ["GameData/Ending.MP4"] = "ENDING[ending's subtitles](font)0ENDING[ending's subtitles](font)1",
            ["GameData/atlas.dat"] = "INTRO[intro's subtitles](font)0INTRO[intro's subtitles](font)1baked",
        });
        Directory.EnumerateFileSystemEntries(_shop.Work).Should().BeEmpty();
    }

    [Fact]
    public async Task A_build_makes_only_what_no_earlier_run_made()
    {
        var project = Project(new CustomStep { Items = [Film("intro"), Film("ending")] });
        async Task<IEnumerable<string>> MadeByAsync(Workspace workspace, Guid? id = null)
        {
            _shop.Runner.Works.Clear();
            var version = await workspace.VersionAsync(project, workspace == _shop.Steam ? Workspace.Steam : Workspace.Gog, authorDirectory: _shop.Steam.AuthorDirectory);
            var record = await _shop.Library.ReadBuildAsync(_id, Token);
            var known = version.Plan.Operations.Count(operation => StepMaker.Find(operation, record) is not null);
            await BuildAsync([("", [version])]);
            return [.. _shop.Made, $"{known} known"];
        }

        (await MadeByAsync(_shop.Steam)).Should().Equal("/out/video.mp4", "/out/video.mp4", "0 known");
        (await _shop.Library.ReadBuildAsync(_id, Token))!.Parts.Single().Folders.Single().Files["subs/intro.srt"].Sha256.Should()
            .Be(ContentOf("[intro's subtitles]").Sha256, "a file that is only touched counts as no change");
        Directory.Delete(Path.Combine(_shop.Steam.Root, "steps"), recursive: true);
        (await MadeByAsync(_shop.Steam)).Should().Equal(["2 known"], "a package names only hashes, so the record is enough");
        File.SetLastWriteTimeUtc(_shop.Steam.GamePath("Data/intro.mp4"), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        (await MadeByAsync(_shop.Steam)).Should().Equal("1 known");
        (await MadeByAsync(_shop.Gog)).Should().Equal(["0 known"], "the other store ships the same films");
        (await MadeByAsync(_shop.Steam)).Should().Equal("2 known");
        _shop.Steam.Author("subs/ending.srt", "[better subtitles]");
        (await MadeByAsync(_shop.Steam)).Should().Equal("/out/video.mp4", "1 known");

        await _shop.Library.UpdateBuildAsync(_id, record => record! with { Steps = [.. record.Steps!.Select(step => step with { Definition = "made in an older sandbox" })] }, Token);
        (await MadeByAsync(_shop.Steam)).Should().Equal("/out/video.mp4", "/out/video.mp4", "0 known");
        var steps = (await _shop.Library.ReadBuildAsync(_id, Token))!.Steps!;
        steps.Should().HaveCount(2).And.OnlyContain(step => step.Definition == "64c85adcef342bb54e2b8278fabd371e720e4015b4f421dd6424277f9def5652",
            "nothing in the project makes the others any more, and a definition stays the same between versions of the app");
    }

    [Fact]
    public async Task Versions_with_equal_films_share_a_package_and_others_do_not()
    {
        _shop.Gog.Game("Data/ending.mp4", "GNIDNE");
        var addOn = Project(new CustomStep { Items = [Film("intro")] });
        var project = Project(new CustomStep { Items = [Film("intro"), Film("ending")] });
        List<BuildVersion> shared = [];
        List<BuildVersion> apart = [];
        foreach (var (workspace, key) in new[] { (_shop.Steam, Workspace.Steam), (_shop.Gog, Workspace.Gog) })
        {
            shared.Add(await workspace.VersionAsync(addOn, key, authorDirectory: _shop.Steam.AuthorDirectory));
            apart.Add(await workspace.VersionAsync(project, key, authorDirectory: _shop.Steam.AuthorDirectory));
        }

        var built = await BuildAsync([("", shared), ("Voices", apart)]);

        built.Select(package => (package.Part, package.Package.Versions.Count)).Should().Equal(("", 2), ("Voices", 1), ("Voices", 1));
        _shop.Made.Should().HaveCount(3, "the intro is one file, and each version has an ending of its own");
        PackageGroups.Shared(apart[0].Plan, apart[1].Plan).Files.Should().Be(2, "their sizes are equal, which is all that is told without reading them");
    }

    [Fact]
    public async Task A_stopped_build_goes_on_with_the_next_file()
    {
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Film("intro"), Film("ending")] }), Workspace.Steam);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        List<StepMakingProgress> reports = [];
        var run = () => BuildAsync([("", [version])], new InlineProgress<ProjectBuildProgress>(progress =>
        {
            if (progress.Making is { } making)
            {
                reports.Add(making);
            }

            if (reports.Exists(making => making.Number == 2))
            {
                stop.Cancel();
            }
        }), stop.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        reports.Select(making => (making.File, making.Number, making.Count)).Should().Equal(("intro.mp4", 1, 2), ("ending.mp4", 2, 2));
        reports.Select(making => making.Fraction).Should().BeInAscendingOrder();
        Directory.EnumerateFiles(_shop.Steam.OutputDirectory).Should().BeEmpty();

        _shop.Runner.Works.Clear();
        await BuildAsync([("", [version])]);
        _shop.Made.Should().ContainSingle();
    }

    [Fact]
    public async Task The_question_about_files_in_the_way_comes_before_the_long_work()
    {
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Film("intro")] }), Workspace.Steam);
        await File.WriteAllTextAsync(_shop.Steam.Output("package.examplemod"), "someone's own file", Token);

        (await BuildAsync([("", [version])])).Should().BeEmpty();

        _shop.Made.Should().BeEmpty();
    }

    [Fact]
    public async Task A_step_that_fails_stops_the_build_and_is_told_with_its_part_and_versions()
    {
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Film("intro")] }), Workspace.Steam);
        _shop.Runner.OnJob = (_, _) => Task.FromResult<StepProblem?>(StepProblem.ModuleFailed);

        var failed = (await FluentActions.Awaiting(() => BuildAsync([("Voices", [version])])).Should().ThrowAsync<PackageBuildException>()).Which;

        (failed.Failure, failed.Problem, failed.Part, failed.Versions.Single(), failed.Log).Should()
            .Be((BuildFailure.StepFailed, StepProblem.ModuleFailed, "Voices", Workspace.Steam, "the module's log"));
        Directory.EnumerateFiles(_shop.Steam.OutputDirectory).Should().BeEmpty();
    }

    [Theory]
    [InlineData("game/Data/intro.mp4")]
    [InlineData("author/subs/intro.srt")]
    [InlineData("author/fonts/Ember.ttf")]
    public async Task A_file_that_changes_after_its_film_was_made_stops_the_build(string file)
    {
        var path = Path.Combine([_shop.Steam.Root, .. file.Split('/')]);
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Film("intro")] }), Workspace.Steam);
        _shop.Runner.OnEnd = () => File.WriteAllBytes(path, [.. File.ReadAllBytes(path).Reverse()]);

        var failed = (await FluentActions.Awaiting(() => BuildAsync([("", [version])])).Should().ThrowAsync<PackageBuildException>()).Which;

        failed.Failure.Should().Be(BuildFailure.FilesChanged);
        failed.Paths.Select(Path.GetFileName).Should().Equal(Path.GetFileName(path));
        Directory.EnumerateFiles(_shop.Steam.OutputDirectory).Should().BeEmpty();
    }

    // Never replaces a file that is in the way.
    private Task<IReadOnlyList<FinishedPackage>> BuildAsync((string, IReadOnlyList<BuildVersion>)[] parts, IProgress<ProjectBuildProgress>? progress = null,
        CancellationToken? cancellationToken = null) =>
        new ProjectBuilder(new XDelta3Patcher(), Workspace.Options, _shop.Library, maker: _shop.Maker()).BuildAsync(new ProjectBuildRequest
        {
            ProjectId = _id,
            OutputFolder = _shop.Steam.OutputDirectory,
            Parts = parts,
            PackageName = (_, _) => "package",
            FallbackName = "package",
            ReplaceFiles = _ => Task.FromResult(false),
        }, progress, cancellationToken ?? Token);
}
