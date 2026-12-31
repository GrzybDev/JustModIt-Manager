using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Tests.TestSupport;

namespace JustModIt.Manager.Creator.Tests.Planning;

public sealed class CustomPlanTests : IDisposable
{
    private const string Intro = "Movies/Intro.mp4";
    private const string Extra = "Movies/extra.mp4";

    private readonly Workspace _workspace = new();

    public CustomPlanTests()
    {
        _workspace.Game(Intro, "the intro as the store ships it");
        _workspace.Author("subs/intro_pl.srt", "subtitles of the intro");
        _workspace.Author("subs/extra_pl.srt", "subtitles of the extra film");
        _workspace.Author("fonts/Ember.ttf", "a font");
        _workspace.Author("fonts/bold/Ember.ttf", "a bold font");
        _workspace.Author("tools/baker.wasm", "a module");
    }

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Each_item_is_an_operation_and_the_steps_after_it_see_its_results()
    {
        _workspace.Author("extra.mp4", "the author's film");

        var plan = await PlanAsync(
            new CopyFileStep("extra.mp4", Extra),
            new CustomStep { Title = "Films with subtitles", Items = [Film("movies/intro.mp4", "subs/intro_pl.srt"), Film(Extra, "subs/extra_pl.srt")] },
            new RenameFileStep(Intro, "Movies/intro_pl.mp4"),
            new CustomStep { Items = [Item(new StepRun("ffmpeg", ["{in:film}", "{out:still}"]), ("in:film", "Movies/intro_pl.mp4"), ("out:still", "Movies/intro.png"))] });

        plan.Findings.Should().BeEmpty();
        plan.Format.Should().Be(new PackageFormatDecision(PackageKind.Manifest, [FormatReason.RenamesFiles, FormatReason.RunsModules]));
        plan.Operations.Select(operation => (operation.Kind, operation.Path, operation.StepIndex, operation.Item?.Index)).Should().Equal(
            (OperationKind.Copy, Extra, 0, null), (OperationKind.Custom, Intro, 1, 0), (OperationKind.Custom, Extra, 1, 1),
            (OperationKind.Rename, "Movies/intro_pl.mp4", 2, null), (OperationKind.Custom, "Movies/intro.png", 3, 0));
        var (intro, extra, still) = (plan.Operations[1].Item!, plan.Operations[2].Item!, plan.Operations[4].Item!);
        intro.Inputs.Single().Should().Match<PlannedStepFile>(file => file.Path == Intro && file.ModulePath == "/in/video.mp4"
            && file.File!.FullPath == Path.Combine(plan.GameDirectory, "Movies", "Intro.mp4"));
        intro.Payloads.Select(file => (file.Path, file.ModulePath)).Should().Equal(("fonts/bold/Ember.ttf", "/pkg/fonts/bold/Ember.ttf"),
            ("fonts/Ember.ttf", "/pkg/fonts/Ember.ttf"), ("subs/intro_pl.srt", "/pkg/subtitles.srt"));
        extra.Inputs.Single().File!.FullPath.Should().Be(Path.Combine(plan.AuthorDirectory, "extra.mp4"), "the copy came first");
        still.Inputs.Single().MadeBy.Should().Be(new StepOutput(plan.Operations[1], "video"), "the rename moved the film that the step made");
        plan.CopiedBytes.Should().Be("the author's film".Length + "subtitles of the intro".Length + "subtitles of the extra film".Length + "a font".Length + "a bold font".Length,
            "both films take the same fonts");
    }

    [Fact]
    public async Task An_add_on_reads_what_its_base_makes_and_cannot_patch_it()
    {
        using var addOn = new Workspace();
        addOn.Author("intro.mp4", "the add-on's own intro");
        var basePlan = await PlanAsync(new CustomStep { Items = [Film(Intro, "subs/intro_pl.srt")] }, new RenameFileStep(Intro, "Movies/intro_pl.mp4"));
        var project = Workspace.Project(new ProjectPart
        {
            Name = "Voices",
            Mode = CreatorMode.Advanced,
            Steps =
            [
                new CustomStep { Items = [Item(new StepRun("ffmpeg", ["{in:film}", "{out:film}"]), ("in:film", "movies/intro_pl.mp4"), ("out:film", "Movies/voices.mp4"))] },
                new PatchFileStep("intro.mp4", "Movies/intro_pl.mp4"),
            ],
        });

        var plan = CreatorPlanner.Plan(await _workspace.CompareAsync(authorDirectory: addOn.AuthorDirectory), project, project.Parts[0], Workspace.Version,
            Workspace.Options, basePlan: basePlan).Plan;

        plan.Operations[0].Item!.Inputs.Single().MadeBy.Should().Be(new StepOutput(basePlan.Operations[0], "video"));
        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding => finding.Kind == FindingKind.PatchOfStepResult && finding.StepIndex == 1);
    }

    [Fact]
    public async Task Every_problem_of_a_step_is_told_at_once_with_the_file_it_is_about()
    {
        _workspace.Author("copied.mp4", new string('x', 2000));
        _workspace.Game("Movies/other.mp4", new string('x', 2000));
        _workspace.Game("bin/ExampleGame", "\u007fELF, a program that only Linux starts");
        var broken = Item(new StepRun("ffmpeg", ["{in:video}", "{pkg:sutitles}", "%{pts}"]), ("in:video", "Movies/intr.mp4"), ("pkg:subtitles", ""),
            ("pkg:fonts", "font"), ("pkg:film", "copied.mp4"), ("out:video", "Movies/tool.dll"), ("out:again", "movies/TOOL.dll"),
            ("out:program", "bin/ExampleGame"));

        var plan = await PlanAsync(
            new CustomStep(),
            new CustomStep { Items = [broken] },
            new CustomStep { Items = [Film(Intro, "subs/intro_pl.srt")] },
            new RenameFileStep(Intro, "Movies/intro.exe"),
            new CustomStep { Items = [Film(Intro, "subs/intro_pl.srt")] },
            new CustomStep { Items = [Item(new StepRun("ffmpeg", [.. Enumerable.Repeat("{in:video}", ModuleRun.MaxArgs + 1)]))] });

        plan.CanBuild.Should().BeFalse();
        plan.Findings.Select(finding => (finding.StepIndex, finding.Kind, finding.RelatedPath ?? finding.SuggestedPath ?? finding.Path)).Should().BeEquivalentTo(
        [
            (0, FindingKind.StepWithoutItems, ""),
            (1, FindingKind.GameFileMissing, Intro),
            (1, FindingKind.StepFileNotChosen, "{pkg:subtitles}"),
            (1, FindingKind.AuthorFileMissing, "font"),
            (1, FindingKind.CopyOfGameFile, "Movies/other.mp4"),
            (1, FindingKind.StepResultIsProgram, "Movies/tool.dll"),
            (1, FindingKind.StepResultIsProgram, "Movies/TOOL.dll"),
            (1, FindingKind.StepResultIsProgram, "bin/ExampleGame"),
            (1, FindingKind.DuplicatePath, "Movies/tool.dll"),
            (1, FindingKind.StepUnknownVariable, "{pkg:sutitles}"),
            (3, FindingKind.StepResultIsProgram, "Movies/intro.exe"),
            (4, FindingKind.FileRemovedEarlier, Intro),
            (5, FindingKind.StepWithoutItems, ""),
            (5, FindingKind.StepArgumentsTooLong, ""),
        ]);
    }

    [Fact]
    public async Task A_step_that_no_package_can_hold_is_told_before_the_build()
    {
        foreach (var (module, size) in new[] { ("debug", PackageModule.MaxSize + 1), ("release", PackageModule.MaxSize) })
        {
            using var file = File.Create(_workspace.Author($"tools/{module}.wasm", ""));
            file.SetLength(size);
        }

        StepItem Make(string module, params (string, string)[] files) => Item(new StepRun($"tools/{module}.wasm", ["{out:made}"]), [("out:made", $"Movies/{module}.mp4"), .. files]);
        var project = Workspace.Project(new ProjectPart
        {
            Mode = CreatorMode.Advanced,
            Steps =
            [
                new CustomStep { Items = [Make("debug")] }, new CustomStep { Items = [Make("release")] },
                new CustomStep { Items = [Make("baker", [.. Enumerable.Range(0, CustomOperation.MaxNames).Select(number => ($"pkg:subtitles-{number}", "subs/intro_pl.srt"))])] },
            ],
        });

        Workspace.OfSteps((await _workspace.ReviewAsync(project)).Plan).Findings.Where(finding => finding.Kind != FindingKind.StepModule).Select(finding => (finding.Kind, finding.Path, finding.BlocksBuild))
            .Should().BeEquivalentTo([(FindingKind.StepModuleTooLarge, "tools/debug.wasm", true), (FindingKind.TooManyFiles, "Movies/baker.mp4", true), (FindingKind.PackageTooLarge, (string?)null, true)]);
    }

    [Fact]
    public async Task A_film_the_store_ships_otherwise_or_the_software_rewrites_is_refused_like_a_patch_s_original()
    {
        _workspace.Shipped(Intro, "the intro as the store ships it");
        _workspace.Game(Intro, "the intro of some old mod");
        _workspace.Game("Movies/made.mp4", "a film that only this computer has");
        CustomStep step = new() { Items = [Film(Intro, "subs/intro_pl.srt"), Film("Movies/made.mp4", "subs/extra_pl.srt")] };
        var project = Workspace.Project(new ProjectPart { Mode = CreatorMode.Advanced, Steps = [step] }.WithRuntimeFile(new RuntimeFileChoice(Intro, RuntimeFileKind.ChangesGameFile)));

        var plan = Workspace.OfSteps((await _workspace.ReviewAsync(project)).Plan);

        plan.Findings.Where(finding => finding.Kind != FindingKind.RuntimeWithoutCode).Select(finding => (finding.Kind, finding.Path)).Should().BeEquivalentTo(
        [
            (FindingKind.GameFileNotFromStore, "Movies/made.mp4"), (FindingKind.ChangedStoreFile, Intro), (FindingKind.RuntimeFilePatched, Intro),
            (FindingKind.RuntimeFileAltered, Intro),
        ]);
    }

    [Fact]
    public async Task What_a_step_reads_counts_like_a_patch_s_original_and_what_it_makes_like_a_copy()
    {
        var installed = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(_workspace.GamePath(Intro), installed.AddDays(3).UtcDateTime);
        _workspace.Author("MelonLoader/net35/MelonLoader.dll", "a loader, which fills some folders while the game runs");
        var project = Workspace.Project(new ProjectPart
        {
            Mode = CreatorMode.Advanced,
            Steps =
            [
                new CopyFileStep("MelonLoader/net35/MelonLoader.dll", "MelonLoader/net35/MelonLoader.dll"),
                new CustomStep { Items = [Item(new StepRun("ffmpeg", ["{in:film}", "{out:film}"]), ("in:film", Intro), ("out:film", "UserLibs/intro.mp4"))] },
            ],
        });

        var plan = CreatorPlanner.Plan(await _workspace.CompareAsync(), project, project.Parts[0], Workspace.Version, Workspace.Options, storeUpdatedAt: installed).Plan;

        plan.Findings.Where(finding => finding.Kind == FindingKind.ChangedAfterStoreInstall).Should().ContainSingle()
            .Which.Should().Match<PlanFinding>(finding => finding.Path == Intro && finding.StepIndex == 1 && finding.BlocksBuild);
        plan.RuntimeFolders.Should().Equal(["MelonLoader/Logs", "Mods", "Plugins"], "the film lies in the fourth, whose uninstall takes the package's own files anyway");
    }

    [Fact]
    public async Task Another_store_s_film_of_another_size_is_told_on_that_version_until_the_step_is_limited_to_its_own()
    {
        using var gog = new Workspace();
        gog.Game(Intro, "the intro as another store ships it, a little longer");
        CustomStep step = new() { Items = [Film(Intro, "subs/intro_pl.srt") with { MadeFrom = "the intro as the store ships it".Length }] };
        async Task<PackagePlan> OnGogAsync(CustomStep on) => Workspace.OfSteps((await gog.VersionAsync(
            Workspace.Project(new ProjectPart { Mode = CreatorMode.Advanced, Steps = [on] }), Workspace.Gog, authorDirectory: _workspace.AuthorDirectory)).Plan);

        (await PlanAsync(step)).Findings.Should().BeEmpty();
        (await OnGogAsync(step)).Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.StepInputChanged && finding.Path == Intro && finding.StepIndex == 0 && finding.BlocksBuild);
        (await OnGogAsync(step with { Only = [Workspace.Steam] })).Findings.Should().ContainSingle().Which.Kind.Should().Be(FindingKind.EmptyPackage);
    }

    [Fact]
    public async Task An_own_module_holds_the_build_until_its_licence_and_source_are_there()
    {
        var project = Workspace.Project(new ProjectPart
        {
            Mode = CreatorMode.Advanced,
            Steps = [new CustomStep { Items = [Item(new StepRun("tools/baker.wasm", ["{in:film}", "{out:film}"]), ("in:film", Intro), ("out:film", Intro))] }],
        });

        var plan = Workspace.OfSteps((await _workspace.ReviewAsync(project)).Plan);
        var named = Workspace.OfSteps((await _workspace.ReviewAsync(project.WithLibraryNotice(new LibraryNotice("tools/baker.wasm", "MIT", "https://code.example.com/baker", "Font Baker")))).Plan);

        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.StepModule && finding.Path == "tools/baker.wasm" && finding.BlocksBuild);
        named.CanBuild.Should().BeTrue();
        named.ThirdPartyNotices.Should().ContainSingle().Which.Should().Be(new ThirdPartyNotice { Name = "Font Baker", License = "MIT", SourceUrl = "https://code.example.com/baker" });
        named.CarriesCode.Should().BeFalse("a module never runs with the game");
    }

    [Fact]
    public async Task Files_a_step_takes_are_no_longer_copied_into_the_game()
    {
        _workspace.Author("readme.txt", "notes");
        var simple = Workspace.Project();
        var part = simple.Parts[0].ToAdvanced([(Workspace.Steam, (await _workspace.ReviewAsync(simple)).Plan)]);
        CustomStep step = new() { Items = [Film(Intro, "subs/intro_pl.srt")] };

        var changed = part.WithCustomStep(step);
        var again = (changed with { Steps = changed.Steps.Add(new CopyFileStep("fonts/Ember.ttf", "fonts/Ember.ttf")) })
            .WithCustomStep(step with { Title = "Films" }, changed.Steps.Items.IndexOf(step));

        part.Steps.Should().HaveCount(6).And.AllBeOfType<CopyFileStep>();
        changed.Steps.Should().Equal(new CopyFileStep("readme.txt", "readme.txt"), new CopyFileStep("subs/extra_pl.srt", "subs/extra_pl.srt"),
            new CopyFileStep("tools/baker.wasm", "tools/baker.wasm"), step);
        again.Steps.Should().HaveCount(5, "a copy the author added afterwards is meant");
    }

    private static StepItem Film(string film, string subtitles) => Item(
        new StepRun("ffmpeg", ["-i", "{in:video}", "-vf", "subtitles={pkg:subtitles}:fontsdir={pkg:fonts}", "{tmp}/{segment:index}.mp4"], new StepSegments(2, 10)),
        ("in:video", film), ("pkg:subtitles", subtitles), ("pkg:fonts", "fonts"), ("out:video", film));

    private static StepItem Item(StepRun run, params (string Variable, string Path)[] files) =>
        StepWorkshop.Item([run, new StepRun(run.Module, [run.Segments is null ? "{tmp}" : "{pkg:parts}"])], files);

    private async Task<PackagePlan> PlanAsync(params ProjectStep[] steps) =>
        Workspace.OfSteps((await _workspace.ReviewAsync(Workspace.Project(new ProjectPart { Mode = CreatorMode.Advanced, Steps = [.. steps] }))).Plan);
}
