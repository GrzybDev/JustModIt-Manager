using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Core.Tests.Installation;

public sealed class CustomStepInstallTests
{
    private const string Film = "movies/intro.bik";

    private static CancellationToken Token => InstallHarness.Token;

    [Fact]
    public async Task An_install_names_the_missing_files_and_changes_nothing()
    {
        await using var harness = new InstallHarness();
        await harness.KeepResultAsync("video+subs");
        var before = harness.Snapshot();
        var package = harness.ManifestPackage(new TestPackage().Copy("readme.txt", "Translated").Make(Film, "video", "+subs")
            .Make(Film, "video+subs", "+logo", "movies/logo.bik"));

        var install = () => harness.InstallAsync(package);

        var missing = (await install.Should().ThrowAsync<StepsPendingException>()).Which.Steps.Should().ContainSingle().Which;
        missing.File.Should().Be("logo.bik");
        missing.Inputs.Should().ContainSingle().Which.WrittenBy.Should().Be(new WriteResultStep(Film, TestPackage.ContentOf("video+subs")));
        harness.Snapshot().Should().BeEquivalentTo(before);
        harness.AppFiles().Should().BeEmpty();
    }

    [Theory]
    [InlineData("game folder")]
    [InlineData("custom folder on another drive")]
    public async Task An_install_with_made_files_and_its_uninstall_leave_every_file_as_it_was(string location)
    {
        await using var harness = InstallHarness.At(location);
        await harness.KeepResultAsync("video+subs");
        await harness.KeepResultAsync("video+subs+logo");
        var before = harness.Snapshot();

        var installed = await harness.InstallAsync(harness.ManifestPackage(new TestPackage().Make(Film, "video", "+subs")
            .Make(Film, "video+subs", "+logo", "movies/pl/logo.bik")));

        harness.ReadGameFile(Film).Should().Be("video+subs");
        harness.ReadGameFile("movies/pl/logo.bik").Should().Be("video+subs+logo");
        (await harness.Engine.LoadRecordsAsync(Token)).Should().ContainSingle().Which.StepResults.Should()
            .Equal(TestPackage.ContentOf("video+subs").Sha256, TestPackage.ContentOf("video+subs+logo").Sha256);
        (await harness.Engine.VerifyAsync(installed.Record.Id, null, Token)).IsIntact.Should().BeTrue();
        (await harness.UninstallAsync(installed.Record.Id)).KeptFiles.Should().BeEmpty();
        harness.Snapshot().Should().BeEquivalentTo(before);
        harness.AppFiles().Should().BeEmpty();
    }

    [Theory]
    [InlineData("video", null)]
    [InlineData("other store's video", null)]
    [InlineData("a newer video", false)]
    [InlineData("other result", true)]
    public async Task A_step_takes_the_file_made_from_the_original_the_game_holds(string held, bool? alreadyMade)
    {
        await using var harness = new InstallHarness();
        await harness.KeepResultAsync("video+subs");
        await harness.KeepResultAsync("other result");
        harness.WriteGameFile(Film, held);
        var package = harness.ManifestPackage(new TestPackage().Make(Film, "video", "+subs").Change(step => step with
        {
            Results =
            [
                .. step.Results, new CustomResult(new Dictionary<string, FileContent> { ["film"] = TestPackage.ContentOf("other store's video") },
                    new Dictionary<string, FileContent> { ["film"] = TestPackage.ContentOf("other result") }, step.Results[0].Measured),
            ],
        }));

        if (alreadyMade is { } made)
        {
            (await harness.InstallBlockedAsync(package)).Issues.Should().Equal(new FileMismatchIssue(Film, made)
            {
                Sources = [TestPackage.ContentOf("video"), TestPackage.ContentOf("other store's video")],
            });
            return;
        }

        await harness.InstallAsync(package);

        harness.ReadGameFile(Film).Should().Be(held == "video" ? "video+subs" : "other result");
    }

    [Theory]
    [InlineData("game folder")]
    [InlineData("custom folder on another drive")]
    public async Task A_replacement_makes_its_files_from_the_originals_in_the_backup(string location)
    {
        await using var harness = InstallHarness.At(location);
        await harness.KeepResultAsync("video+one");
        var before = harness.Snapshot();
        var installed = await harness.InstallAsync(harness.ManifestPackage(new TestPackage().Make(Film, "video", "+one")));
        var request = harness.Request(harness.ManifestPackage(new TestPackage().Make(Film, "video", "+two")));

        var report = await harness.Engine.PredictReplacementAsync(installed.Record.Id, request, null, Token);
        await MakeAsync(harness, new StepsPendingException(request, report.PendingSteps));

        report.CanProceed.Should().BeTrue();
        harness.ReadGameFile(Film).Should().Be("video+one", "the installed release stays until the new files are there");
        await harness.UninstallAsync(installed.Record.Id);
        var replaced = await harness.Engine.InstallAsync(request, null, Token);
        harness.ReadGameFile(Film).Should().Be("video+two");
        await harness.UninstallAsync(replaced.Record.Id);
        harness.Snapshot().Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task An_add_on_whose_files_could_not_be_made_is_left_out_while_they_are_missing()
    {
        await using var harness = new InstallHarness();
        var addOn = harness.ManifestPackage(new TestPackage().Make(Film, "video", "+subs"));
        var request = harness.Request(new InstallPart(harness.Zip(new TestPackage().Entry("readme.txt", "Translated"))), InstallHarness.AddOn(addOn)) with
        {
            StepFailures = new Dictionary<string, StepFailure> { [addOn] = new(StepProblem.OutOfMemory, "intro.bik") },
        };

        var without = await harness.Engine.InstallAsync(request, null, Token);

        harness.ReadGameFile("readme.txt").Should().Be("Translated");
        harness.ReadGameFile(Film).Should().Be("video");
        (await harness.Engine.LoadRecordsAsync(Token)).Should().ContainSingle().Which.LeftOutFeatures.Should()
            .Equal(new LeftOutFeature("voices", "Example voices", PartLeftOutReason.GameVersion, StepProblem.OutOfMemory));
        await harness.UninstallAsync(without.Record.Id);
        await harness.KeepResultAsync("video+subs");
        (await harness.Engine.InstallAsync(request, null, Token)).LeftOut.Should().BeEmpty();
        harness.ReadGameFile(Film).Should().Be("video+subs");
    }

    [Fact]
    public async Task A_damaged_file_is_dropped_and_the_game_put_back()
    {
        await using var harness = new InstallHarness();
        await harness.KeepResultAsync("video+subs");
        var before = harness.Snapshot();
        await File.WriteAllTextAsync(Directory.EnumerateFiles(Path.Join(harness.Results.Root, "results")).Single(), "video+SUBS", Token);
        var package = harness.ManifestPackage(new TestPackage().Copy("readme.txt", "Translated").Make(Film, "video", "+subs"));

        var install = () => harness.InstallAsync(package);

        var failed = (await install.Should().ThrowAsync<InstallFailedException>()).Which;
        failed.RolledBack.Should().BeTrue();
        failed.InnerException.Should().BeOfType<IOException>();
        harness.Snapshot().Should().BeEquivalentTo(before);
        harness.AppFiles().Should().BeEmpty();
        await install.Should().ThrowAsync<StepsPendingException>("the next try makes the file again");
    }

    [Fact]
    public async Task A_made_file_cannot_be_renamed_to_a_program()
    {
        await using var harness = new InstallHarness();
        await harness.KeepResultAsync("video+subs");
        var patch = await TestPatch.CreateAsync("video+subs"u8.ToArray(), "patched"u8.ToArray());
        TestPackage Made() => new TestPackage().Make(Film, "video", "+subs", "movies/made.dat");

        var renamed = await harness.InstallBlockedAsync(harness.ManifestPackage(Made().Rename("movies/made.dat", "bin/tool.EXE")));
        var patched = await harness.InstallBlockedAsync(harness.ManifestPackage(Made().Patch("movies/made.dat", patch)
            .Rename("movies/made.dat", "movies/next.dat").Rename("movies/next.dat", "bin/libtool.so.1")));
        var byAddOn = await harness.Engine.InstallAsync(harness.Request(new InstallPart(harness.ManifestPackage(Made())),
            InstallHarness.AddOn(harness.ManifestPackage(new TestPackage().Rename("movies/made.dat", "bin/tool.exe")))), null, Token);

        renamed.Issues.Should().Equal(new UnsafePathIssue("bin/tool.EXE"));
        patched.Issues.Should().Equal(new UnsafePathIssue("bin/libtool.so.1"));
        byAddOn.LeftOut.Should().ContainSingle();
        File.Exists(harness.GameFile("bin/tool.exe")).Should().BeFalse();
    }

    [Theory]
    [InlineData("\u007fELF, the game")]
    [InlineData("MZ, the game")]
    [InlineData("#!/bin/sh")]
    public async Task A_made_file_cannot_take_the_place_of_a_program_that_no_name_tells(string program)
    {
        await using var harness = new InstallHarness();
        harness.WriteGameFile("bin/ExampleGame", program);
        await harness.KeepResultAsync("video+subs");

        var blocked = await harness.InstallBlockedAsync(harness.ManifestPackage(new TestPackage().Make(Film, "video", "+subs", "bin/ExampleGame")));

        blocked.Issues.Should().Equal(new UnsafePathIssue("bin/ExampleGame"));
    }

    [Fact]
    public async Task Room_is_counted_for_the_files_of_every_step_of_the_package()
    {
        await using var harness = new InstallHarness();
        const string cacheVolume = "VOLUME-CACHE";
        harness.Volumes.Assign(harness.Results.Root, cacheVolume);
        const int films = InstallSteps.MaxAtOnce + 2;
        var package = new TestPackage();
        for (var film = 0; film < films; film++)
        {
            harness.WriteGameFile($"movies/{film}.bik", "film");
            package.Make($"movies/{film}.bik", "film", new string('+', 1000));
        }

        harness.Volumes.Available[cacheVolume] = 0;
        var blocked = await harness.InstallBlockedAsync(harness.ManifestPackage(package));

        blocked.Issues.OfType<NotEnoughSpaceIssue>().Should().ContainSingle().Which.RequiredBytes.Should().Be(
            (films * (1004 + 1000)) + (InstallSteps.MaxAtOnce * (1004 + 4)) + InstallPreflight.SpaceMargin,
            "every finished film and text stays, and of the films made at once also what goes in and comes out");
    }

    [Theory]
    [InlineData("game")]
    [InlineData("backups")]
    [InlineData("cache")]
    public async Task Room_for_making_files_is_counted_together_with_what_else_goes_to_that_drive(string sharedWith)
    {
        await using var harness = new InstallHarness();
        harness.PutBackupsOnAnotherVolume();
        harness.Backup = InstallHarness.InAppData;
        const string cacheVolume = "VOLUME-CACHE";
        const long temporary = 1L << 30;
        var volume = sharedWith switch { "game" => InstallHarness.GameVolume, "backups" => InstallHarness.OtherVolume, _ => cacheVolume };
        harness.Volumes.Assign(harness.Results.Root, volume);
        // The film and its text are copied and the result made and kept, besides what goes to the game or the backups.
        var bytes = "video".Length + "+subs".Length + (2 * "video+subs".Length) + temporary
            + (sharedWith switch { "game" => "video+subs".Length, "backups" => "video".Length, _ => 0 }) + InstallPreflight.SpaceMargin;
        var package = harness.ManifestPackage(new TestPackage().Make(Film, "video", "+subs").Change(step => step with
        {
            Results = [step.Results[0] with { Measured = step.Results[0].Measured with { TemporaryBytes = temporary } }],
        }));

        harness.Volumes.Available[volume] = bytes - 1;
        var blocked = await harness.InstallBlockedAsync(package);
        harness.Volumes.Available[volume] = bytes;
        var install = () => harness.InstallAsync(package);

        var issue = blocked.Issues.Should().ContainSingle().Which.Should().BeOfType<NotEnoughSpaceIssue>().Which;
        (issue.RequiredBytes, harness.Volumes.GetVolumeId(issue.Location)).Should().Be((bytes, volume));
        await install.Should().ThrowAsync<StepsPendingException>("there is just enough room");
    }

    private static async Task MakeAsync(InstallHarness harness, StepsPendingException pending)
    {
        using var steps = new InstallSteps(harness.Results, harness.Reader, harness.Time, NullLogger<InstallSteps>.Instance, new FakeModuleRunner());
        using var cancellation = new CancellationTokenSource();
        await steps.MakeAsync(new JobContext(new TestInstallJobRequest(TestProjects.Game, "Example Game", []), cancellation, (_, _) => { },
            TimeProvider.System), pending, Token);
    }
}
