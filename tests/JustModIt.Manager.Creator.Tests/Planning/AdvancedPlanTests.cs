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

    private Task<PackagePlan> PlanAsync(params ProjectStep[] steps) => PlanAsync(_workspace, steps);

    private static async Task<PackagePlan> PlanAsync(Workspace workspace, params ProjectStep[] steps) =>
        (await workspace.ReviewAsync(Workspace.Project(new ProjectPart { Mode = CreatorMode.Advanced, Steps = [.. steps] }))).Plan;
}
