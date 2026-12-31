using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Tests.TestSupport;

namespace JustModIt.Manager.Creator.Tests.Planning;

public sealed class AdvancedPlanTests : IDisposable
{
    private readonly Workspace _workspace = new();

    public AdvancedPlanTests()
    {
        _workspace.Game("Data/Strings.pak", "original strings");
        _workspace.Game("Data/fonts/main.ttf", "font");
        _workspace.Game("bin/engine.dll", "engine");
        _workspace.Author("strings.pak", "customized strings");
        _workspace.Author("readme.txt", "notes");
    }

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task Patches_a_renamed_game_file_against_its_original()
    {
        var plan = await PlanAsync(
            new RenameFileStep("data/strings.pak", "data/strings_xx.pak"),
            new PatchFileStep("strings.pak", "data/strings_xx.pak"));

        plan.Findings.Should().BeEmpty();
        plan.Operations.Select(operation => (operation.From, operation.Path)).Should().Equal(
            ("Data/Strings.pak", "Data/strings_xx.pak"),
            ((string?)null, "Data/strings_xx.pak"));
        plan.Operations[1].Original!.FullPath.Should().Be(Path.Combine(plan.GameDirectory, "Data", "Strings.pak"));
        plan.Operations[1].SourceFile!.FullPath.Should().Be(Path.Combine(plan.AuthorDirectory, "strings.pak"));
        plan.Operations.Should().OnlyContain(operation => operation.Reason == OperationReason.Step);
    }

    [Fact]
    public async Task Patches_a_file_an_earlier_step_copied_against_that_copy()
    {
        var plan = await PlanAsync(
            new CopyFileStep("readme.txt", "docs/readme.txt"),
            new PatchFileStep("strings.pak", "docs/readme.txt"));

        plan.Findings.Should().BeEmpty();
        plan.Operations[1].Original!.FullPath.Should().Be(Path.Combine(plan.AuthorDirectory, "readme.txt"));
    }

    [Fact]
    public async Task Writes_a_deleted_path_again_in_place_of_the_game_file()
    {
        var plan = await PlanAsync(
            new DeleteFileStep("bin/engine.dll"),
            new CopyFileStep("readme.txt", "bin/engine.dll"));

        plan.Operations[1].Replaces!.Path.Should().Be("bin/engine.dll");
        plan.Findings.Should().ContainSingle().Which.Kind.Should().Be(FindingKind.WholeGameFile);
    }

    [Theory]
    [InlineData("../outside.txt", FindingKind.PathEscapesFolder)]
    [InlineData("C:/Windows/evil.dll", FindingKind.PathEscapesFolder)]
    [InlineData("data/CON", FindingKind.InvalidPath)]
    [InlineData("data/name.", FindingKind.InvalidPath)]
    [InlineData(".example-app/backup.bin", FindingKind.ReservedPath)]
    [InlineData(".egstore/example.manifest", FindingKind.ReservedPath)]
    [InlineData("data/.cache/owner.json", FindingKind.ReservedPath)]
    [InlineData("data", FindingKind.PathConflict)]
    [InlineData("bin/engine.dll/inner.txt", FindingKind.PathConflict)]
    public async Task Refuses_paths_a_package_cannot_write(string path, FindingKind kind)
    {
        var plan = await PlanAsync(new CopyFileStep("readme.txt", path));

        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == kind && finding.StepIndex == 0 && finding.OperationIndex == 0);
    }

    [Fact]
    public async Task Reports_every_step_that_cannot_run_and_checks_the_rest_without_it()
    {
        var plan = await PlanAsync(
            new CopyFileStep("missing.txt", "data/missing.txt"),
            new PatchFileStep("strings.pak", "data/absent.pak"),
            new DeleteFileStep("bin/engine.dll"),
            new RenameFileStep("bin/engine.dll", "bin/engine_o.dll"),
            new RenameFileStep("data/fonts/main.ttf", "data/fonts/MAIN.ttf"),
            new CopyFileStep("readme.txt", "notes.txt"),
            new DeleteFileStep("notes.txt"),
            new RenameFileStep("data/fonts/main.ttf", "data/strings.pak"),
            new DeleteFileStep("data/fonts"));

        plan.Findings.Select(finding => (finding.Kind, finding.StepIndex)).Should().Equal(
            (FindingKind.AuthorFileMissing, 0),
            (FindingKind.GameFileMissing, 1),
            (FindingKind.FileRemovedEarlier, 3),
            (FindingKind.ConflictingOperations, 4),
            (FindingKind.ConflictingOperations, 6),
            (FindingKind.RenameOverwritesFile, 7),
            (FindingKind.PathConflict, 8));
        plan.Findings.Single(finding => finding.Kind == FindingKind.RenameOverwritesFile).BlocksBuild.Should().BeFalse();
    }

    [Fact]
    public async Task A_file_the_store_does_not_ship_can_only_be_carried_whole()
    {
        _workspace.Shipped("bin/engine.dll", "engine");

        var plan = await PlanAsync(
            new PatchFileStep("strings.pak", "data/strings.pak"),
            new RenameFileStep("data/strings.pak", "data/strings_o.pak"),
            new DeleteFileStep("data/strings.pak"),
            new CopyFileStep("readme.txt", "data/strings.pak"),
            new PatchFileStep("strings.pak", "data/strings.pak"));

        plan.Findings.Select(finding => (finding.Kind, finding.Path, finding.StepIndex, finding.BlocksBuild)).Should().Equal(
            (FindingKind.GameFileNotFromStore, "Data/Strings.pak", 0, true),
            (FindingKind.GameFileNotFromStore, "Data/Strings.pak", 1, true),
            (FindingKind.GameFileNotFromStore, "Data/Strings.pak", 2, true),
            (FindingKind.NotFromStore, "Data/Strings.pak", 3, false));
    }

    [Theory]
    [InlineData("data/strings.pka", "Data/Strings.pak")]
    [InlineData("data/font/main.ttf", "Data/fonts/main.ttf")]
    [InlineData("docs/readme.tx", "docs/readme.txt")]
    [InlineData("bin/engine.dl", null)]
    [InlineData("video/intro.bik", null)]
    public async Task Suggests_the_file_a_mistyped_game_path_most_likely_means_as_the_steps_before_left_the_game(string path,
        string? suggested)
    {
        var plan = await PlanAsync(
            new CopyFileStep("readme.txt", "docs/readme.txt"),
            new DeleteFileStep("bin/engine.dll"),
            new PatchFileStep("strings.pak", path));

        plan.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.GameFileMissing && finding.StepIndex == 2 && finding.SuggestedPath == suggested);
    }

    [Fact]
    public async Task Reports_a_path_written_twice_in_any_letter_case()
    {
        var plan = await PlanAsync(
            new CopyFileStep("readme.txt", "docs/notes.txt"),
            new CopyFileStep("strings.pak", "DOCS/Notes.txt"),
            new RenameFileStep("bin/engine.dll", "docs/NOTES.txt"));

        plan.Findings.Select(finding => (finding.Kind, finding.StepIndex)).Should().Equal(
            (FindingKind.DuplicatePath, 1),
            (FindingKind.DuplicatePath, 2));
    }

    [Fact]
    public async Task Refuses_a_path_whose_entry_in_the_package_would_be_too_long()
    {
        var path = string.Join('/', Enumerable.Repeat(new string('x', 250), 4)) + "/" + new string('y', 16);
        var copy = new CopyFileStep("readme.txt", path);

        var zip = await PlanAsync(copy);
        var manifestPackage = await PlanAsync(copy, new DeleteFileStep("bin/engine.dll"));

        path.Length.Should().Be(PackagePath.MaxLength - 4);
        zip.Findings.Should().BeEmpty("a plain zip holds the file under its own path");
        manifestPackage.Findings.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.Kind == FindingKind.InvalidPath && finding.Path == path && finding.StepIndex == 0);
    }

    [Fact]
    public async Task A_step_for_another_version_is_not_in_the_plan_and_keeps_its_number()
    {
        var plan = await PlanAsync(
            new CopyFileStep("readme.txt", "docs/other.txt") { Only = [new GameKey(StoreId.Gog, "1100000002000000001")] },
            new CopyFileStep("readme.txt", "docs/readme.txt") { Only = [Workspace.Version.Game.Key] },
            new CopyFileStep("missing.txt", "docs/missing.txt"));

        plan.Operations.Select(operation => (operation.Path, operation.StepIndex)).Should().Equal(
            ("docs/readme.txt", 1), ("docs/missing.txt", 2));
        plan.Findings.Should().ContainSingle().Which.StepIndex.Should().Be(2);
    }

    [Theory]
    [InlineData(OperationKind.Copy, "data/fonts/main.ttf", 1)]
    [InlineData(OperationKind.Copy, "docs/new.txt", null)]
    [InlineData(OperationKind.Patch, "data/fonts/main.ttf", null)]
    public async Task A_rename_of_a_file_an_earlier_step_wrote_keeps_the_plan_from_building_until_it_moves(OperationKind writer, string path,
        int? moveBefore)
    {
        ProjectStep write = writer == OperationKind.Copy ? new CopyFileStep("strings.pak", path) : new PatchFileStep("strings.pak", path);
        var rename = new RenameFileStep(path, path + ".kept");
        var otherVersion = new CopyFileStep("readme.txt", "docs/other.txt") { Only = [new GameKey(StoreId.Gog, "1100000002000000001")] };

        var plan = await PlanAsync(otherVersion, write, rename);

        var found = plan.Findings.Where(finding => finding.Kind == FindingKind.RenameOfWrittenFile).ToList();
        if (moveBefore is null)
        {
            found.Should().BeEmpty("the step leaves the game's original where the rename finds it, or the game has none");
            return;
        }

        found.Should().ContainSingle().Which.Should().Match<PlanFinding>(finding =>
            finding.BlocksBuild && finding.Path == "Data/fonts/main.ttf" && finding.StepIndex == 2 && finding.OperationIndex == 1
            && finding.MoveBefore == moveBefore);
        plan.CanBuild.Should().BeFalse();
        (await PlanAsync(otherVersion, rename, write)).CanBuild.Should().BeTrue("the rename now sets the game's original aside");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_patch_from_a_changed_store_file_is_refused_under_its_new_name_too_and_where_no_file_was_compared(bool isFromGog)
    {
        using var workspace = new Workspace { IsFromGog = isFromGog };
        workspace.Shipped("Data/Strings.pak", "the strings the store ships");
        workspace.Game("Data/Strings.pak", "the strings of some old mod");
        workspace.Shipped("Data/fonts/main.ttf", "the font the store ships");
        workspace.Shipped("bin/engine.dll", "engine");
        workspace.Game("bin/engine.dll", "altered engine");
        workspace.Author("strings.pak", "customized strings");
        workspace.Author("bin/engine.dll", "customized engine");

        var plan = await PlanAsync(workspace,
            new PatchFileStep("strings.pak", "data/strings.pak"),
            new RenameFileStep("bin/engine.dll", "bin/engine_o.dll"),
            new PatchFileStep("bin/engine.dll", "bin/engine_o.dll"),
            new CopyFileStep("strings.pak", "docs/readme.txt"),
            new PatchFileStep("bin/engine.dll", "docs/readme.txt"),
            new PatchFileStep("strings.pak", "data/fonts/main.ttf"));

        plan.Findings.Select(finding => (finding.Kind, finding.Path, finding.StepIndex)).Should().Equal(
            (FindingKind.ChangedStoreFile, "Data/Strings.pak", 0),
            (FindingKind.ChangedStoreFile, "bin/engine.dll", 2));
    }

    [Fact]
    public async Task A_file_no_step_takes_is_told_until_the_author_puts_it_in_or_leaves_it_out()
    {
        _workspace.Shipped("Data/Strings.pak", "original strings");
        _workspace.Shipped("Data/fonts/main.ttf", "font");
        _workspace.Game("mods/voices.pak", "a mod's voices");
        _workspace.Author("Data/Strings.pak", "customized strings");
        _workspace.Author("Data/fonts/main.ttf", "font");
        _workspace.Author("mods/voices.pak", "a mod's voices");
        _workspace.Author("films/insert.webm", "a scene");
        _workspace.Author("films/font.ttf", "another font");
        _workspace.Author("saves/slot.sav", "a save of the author's");
        var film = StepWorkshop.Item([new StepRun("ffmpeg", ["{in:video}", "{pkg:films}", "{out:video}"])],
            ("in:video", "Data/fonts/main.ttf"), ("pkg:films", "films"), ("out:video", "Data/intro.webm"));
        var part = new ProjectPart
        {
            Mode = CreatorMode.Advanced,
            Steps = [new CopyFileStep("strings.pak", "docs/strings.pak"), new CustomStep { Items = [film] }],
            RuntimeFiles = [new RuntimeFileChoice("saves/slot.sav", RuntimeFileKind.CreatesFile)],
        };

        var told = await _workspace.ReviewAsync(Workspace.Project(part));
        var steps = ProjectPart.StepsFor(new HashSet<string> { "Data/Strings.pak", "mods/voices.pak" }, [(Workspace.Steam, told)]);
        var answered = (part with { Steps = [.. part.Steps, .. steps] }).LeaveOut(["readme.txt"], isLeftOut: true);
        var after = await _workspace.ReviewAsync(Workspace.Project(answered));
        var again = await _workspace.ReviewAsync(Workspace.Project(answered.LeaveOut(["README.TXT"], isLeftOut: false)));
        var simple = await _workspace.ReviewAsync(Workspace.Project(answered with { Mode = CreatorMode.Simple, Steps = default }));

        Outside(told).Should().Equal([("Data/Strings.pak", 18, false), ("mods/voices.pak", 14, false), ("readme.txt", 5, false)],
            "a step takes the others, one of them with a whole folder, the software writes the save, and the game has the font already");
        steps.Should().Equal(new PatchFileStep("Data/Strings.pak", "Data/Strings.pak"), new CopyFileStep("mods/voices.pak", "mods/voices.pak"));
        Outside(after).Should().Equal(("readme.txt", 5, true));
        Outside(again).Should().Equal(("readme.txt", 5, false));
        simple.Entries.Single(entry => entry.File.Path == "readme.txt").Choice.Should().Be(FileChoice.Skip);
        told.Plan.Findings.Should().NotContain(finding => finding.Kind == FindingKind.OutsideSteps && finding.BlocksBuild);
    }

    [Fact]
    public async Task A_file_put_in_runs_on_the_versions_that_need_it_the_way_each_does()
    {
        using var other = new Workspace();
        other.Game("data/list.idx", "the list another store ships");
        foreach (var workspace in new[] { _workspace, other })
        {
            workspace.Author("Data/list.idx", "a list");
            workspace.Author("Data/new.pak", "new");
            workspace.Author("bin/engine.dll", "engine");
        }

        var part = new ProjectPart { Mode = CreatorMode.Advanced, Steps = [new CopyFileStep("strings.pak", "strings.pak"), new CopyFileStep("readme.txt", "readme.txt")] };
        var project = Workspace.Project(part);
        List<(GameKey, CreatorReview)> reviews =
        [
            (Workspace.Steam, await _workspace.ReviewAsync(project)),
            (Workspace.Gog, CreatorPlanner.Plan(await other.CompareAsync(), project, part, new ProjectVersion(new ProjectGame(Workspace.Gog, "Lantern Isle")), Workspace.Options)),
        ];

        var steps = ProjectPart.StepsFor(new HashSet<string>(PackagePath.Comparer) { "Data/list.idx", "Data/new.pak", "bin/engine.dll" }, reviews);
        var onSteam = Workspace.Project(part with { Steps = [.. part.Steps, .. steps.Where(step => !step.Only.Contains(Workspace.Gog))] });
        var gog = CreatorPlanner.Plan(await other.CompareAsync(), onSteam, onSteam.Parts[0], new ProjectVersion(new ProjectGame(Workspace.Gog, "Lantern Isle")), Workspace.Options);

        steps.Should().BeEquivalentTo<ProjectStep>(
        [
            new CopyFileStep("Data/list.idx", "Data/list.idx") { Only = [Workspace.Steam] },
            new PatchFileStep("Data/list.idx", "data/list.idx") { Only = [Workspace.Gog] },
            new CopyFileStep("Data/new.pak", "Data/new.pak"),
            new CopyFileStep("bin/engine.dll", "bin/engine.dll") { Only = [Workspace.Gog] },
        ], options => options.ComparingByValue<ProjectStep>());
        Outside(await _workspace.ReviewAsync(onSteam)).Should().BeEmpty();
        Outside(gog).Select(file => file.Item1).Should().Equal(["bin/engine.dll", "data/list.idx"], "a step of another version puts nothing in here");
    }

    [Fact]
    public async Task A_game_s_file_under_a_new_name_is_renamed_only_when_another_takes_its_place_with_it()
    {
        var original = Workspace.Bytes(2048, seed: 1);
        _workspace.Game("bin/engine.dll", original);
        _workspace.Author("bin/engine_o.dll", original);
        _workspace.Author("bin/engine.dll", Workspace.Bytes(2100, seed: 2));
        var part = new ProjectPart { Mode = CreatorMode.Advanced, Steps = [new CopyFileStep("readme.txt", "readme.txt"), new CopyFileStep("strings.pak", "strings.pak")] };
        List<(GameKey, CreatorReview)> reviews = [(Workspace.Steam, await _workspace.ReviewAsync(Workspace.Project(part)))];

        var alone = ProjectPart.StepsFor(new HashSet<string> { "bin/engine_o.dll" }, reviews);
        var together = ProjectPart.StepsFor(new HashSet<string> { "bin/engine.dll", "bin/engine_o.dll" }, reviews);
        var plan = await PlanAsync([.. alone]);

        alone.Should().Equal(new CopyFileStep("bin/engine_o.dll", "bin/engine_o.dll"));
        plan.Findings.Should().Contain(finding => finding.Kind == FindingKind.CopyOfGameFile && finding.BlocksBuild, "the game would otherwise lose its own file");
        together.Should().Equal(new RenameFileStep("bin/engine.dll", "bin/engine_o.dll"), new CopyFileStep("bin/engine.dll", "bin/engine.dll"));
    }

    [Fact]
    public async Task A_file_left_out_in_simple_mode_stays_left_out_as_steps()
    {
        var project = Workspace.Project();
        var review = await _workspace.ReviewAsync(project);
        var part = project.Parts[0].WithChoice(review.Entries.Single(entry => entry.File.Path == "readme.txt"), FileChoice.Skip);

        var advanced = part.ToAdvanced([(Workspace.Steam, (await _workspace.ReviewAsync(Workspace.Project(part))).Plan)]);

        Outside(await _workspace.ReviewAsync(Workspace.Project(advanced))).Should().Equal(("readme.txt", 5, true));
    }

    private static IEnumerable<(string?, long?, bool)> Outside(CreatorReview review) => review.Plan.Findings
        .Where(finding => finding.Kind == FindingKind.OutsideSteps).Select(finding => (finding.Path, finding.Size, finding.IsAcknowledged));

    private Task<PackagePlan> PlanAsync(params ProjectStep[] steps) => PlanAsync(_workspace, steps);

    private static async Task<PackagePlan> PlanAsync(Workspace workspace, params ProjectStep[] steps) =>
        Workspace.OfSteps((await workspace.ReviewAsync(Workspace.Project(new ProjectPart { Mode = CreatorMode.Advanced, Steps = [.. steps] }))).Plan);
}
