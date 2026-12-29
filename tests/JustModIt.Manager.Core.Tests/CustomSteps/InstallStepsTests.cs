using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Core.Tests.CustomSteps;

public sealed class InstallStepsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly PackageReader _packages = new() { Supported = TestPackage.SupportedWithSteps };
    private readonly FakeModuleRunner _runner = new();
    private readonly StepResults _results;
    private readonly InstallSteps _steps;
    private readonly JobContext _job;

    public InstallStepsTests()
    {
        _results = new StepResults(_temp.Combine("steps"), TimeProvider.System);
        _steps = new InstallSteps(_results, _packages, TimeProvider.System, NullLogger<InstallSteps>.Instance, _runner);
        _job = Job(JobOrigin.User);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _steps.Dispose();
        _cancellation.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task A_step_sees_only_its_own_files_and_leaves_nothing_behind()
    {
        var pending = await PendingAsync(new TestPackage().Make("intro.mp4", "intro", "+subs").Make("credits.mp4", "credits", "+names"),
            OnDisk("intro.mp4", "intro"), OnDisk("credits.mp4", "credits"));

        await _steps.MakeAsync(_job, pending, Token);

        _runner.Seen.Should().BeEquivalentTo(
        [
            new Dictionary<string, string> { ["/in/film.mp4"] = "intro", ["/pkg/added.txt"] = "+subs" },
            new Dictionary<string, string> { ["/in/film.mp4"] = "credits", ["/pkg/added.txt"] = "+names" },
        ]);
        ResultsShouldBe("intro+subs", "credits+names");
        File.ReadAllText(_temp.Combine("game/intro.mp4")).Should().Be("intro");
        // Twice what the author's computer took and 64 MB, and half an hour of the processor at least.
        const long spare = 64 << 20;
        var job = _runner.Works.Single().Jobs[0];
        job.Limits.Should().Be(new StepLimits((2 << 20) + spare, spare, TimeSpan.FromMinutes(30)));
        job.Outputs.Single().Limit.Should().Be((2 * "intro+subs".Length) + spare, "some tools make a file longer than it ends up");
    }

    [Fact]
    public async Task Pieces_all_end_before_the_next_run_starts()
    {
        ModuleRun[] runs =
        [
            new("join", ["{in:film}", "{tmp}/{segment:index}"], new StepSegments(3, 10)),
            new("join", ["{tmp}/0", "{tmp}/1", "{tmp}/2", "{pkg:added}", "{out:film}"]),
        ];
        var pending = await PendingAsync(new TestPackage().Make(runs, [("intro.mp4", "intro ")], "end", "intro.mp4", "intro intro intro end"),
            OnDisk("intro.mp4", "intro "));

        await _steps.MakeAsync(_job, pending, Token);

        ResultsShouldBe("intro intro intro end");
        _runner.Works.Should().ContainSingle().Which.Jobs.Should().ContainSingle().Which.Stages.Select(stage => stage.Runs.Count).Should().Equal(3, 1);
    }

    [Fact]
    public async Task An_input_is_built_from_a_copy_a_patch_a_rename_and_an_earlier_result()
    {
        var patch = await TestPatch.CreateAsync("the copied film"u8.ToArray(), "the patched film"u8.ToArray());
        var package = new TestPackage().Copy("copied.mp4", "the copied film").Patch("copied.mp4", patch).Make("intro.mp4", "intro", "+subs").Make(
            [new ModuleRun("join", ["{in:film}", "{in:film-2}", "{in:film-3}", "{in:film-4}", "{out:film}"])],
            [("bonus.mp4", "the copied film"), ("copied.mp4", "the patched film"), ("renamed.mp4", "old name"), ("intro.mp4", "intro+subs")],
            "", "all.mp4", "the copied filmthe patched filmold nameintro+subs");
        var pending = await PendingAsync(package, steps =>
        {
            var copy = new SimulatedFile(1, null, null) { WrittenBy = steps.OfType<CopyStep>().Single() };
            return
            [
                [OnDisk("intro.mp4", "intro")],
                [
                    copy, new SimulatedFile(1, null, null) { WrittenBy = steps.OfType<PatchStep>().Single(), Patched = copy },
                    OnDisk("before.mp4", "old name"),
                    new SimulatedFile(1, null, null) { WrittenBy = new WriteResultStep("intro.mp4", TestPackage.ContentOf("intro+subs")) },
                ],
            ];
        });

        await _steps.MakeAsync(_job, pending, Token);

        ResultsShouldBe("intro+subs", "the copied filmthe patched filmold nameintro+subs");
        _runner.Works.Should().HaveCount(2, "the second step reads what the first one makes");
    }

    [Fact]
    public async Task An_earlier_result_that_is_damaged_is_dropped_so_the_next_check_has_it_made_again()
    {
        var earlier = TestPackage.ContentOf("intro+subs");
        _temp.Write("steps/results/" + earlier.Sha256, "INTRO+SUBS");
        var pending = await PendingAsync(new TestPackage().Make("intro.mp4", "intro+subs", "+logo"),
            new SimulatedFile(1, null, null) { WrittenBy = new WriteResultStep("intro.mp4", earlier) });

        await _steps.MakeAsync(_job, pending, Token);

        _runner.Works.Should().BeEmpty();
        ResultsShouldBe();
    }

    [Fact]
    public async Task A_result_unlike_the_recorded_one_never_enters_the_store()
    {
        var pending = await PendingAsync(new TestPackage().Make("intro.mp4", "intro", "+subs", result: "intro+SUBS"), OnDisk("intro.mp4", "intro"));

        var make = () => _steps.MakeAsync(_job, pending, Token);

        (await make.Should().ThrowAsync<InstallBlockedException>()).Which.Issues.Should()
            .Equal(new StepFailedIssue(new StepFailure(StepProblem.ResultDiffers, "intro.mp4")));
        ResultsShouldBe();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_film_that_is_locked_or_changed_in_the_second_group_keeps_the_others_and_ends_the_job_the_second_time_in_a_row(bool isLocked)
    {
        Assert.SkipWhen(isLocked && !OperatingSystem.IsWindows(), "Linux locks no file that a program holds.");
        var package = new TestPackage();
        var films = Enumerable.Range(0, InstallSteps.MaxAtOnce + 3).Select(index => $"film {index:00}").ToList();
        films.ForEach(film => package.Make(film + ".mp4", film, "+subs"));
        var pending = await PendingAsync(package, [.. films.Select(film => OnDisk(film + ".mp4", film))]);
        var last = _temp.Combine($"game/{films[^2]}.mp4");
        await using var held = isLocked ? new FileStream(last, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        if (!isLocked)
        {
            await File.WriteAllTextAsync(last, "FILM 09", Token);
        }

        var make = () => _steps.MakeAsync(_job, pending, Token);

        await make();
        ResultsShouldBe([.. films.Except([films[^2]]).Select(film => film + "+subs")]);
        _runner.Works.Select(work => work.Jobs.Count).Should().Equal(InstallSteps.MaxAtOnce, 2);
        await make();
        (await make.Should().ThrowAsync<InstallBlockedException>()).Which.Issues.Should().Equal(isLocked
            ? new FileLockedIssue(films[^2] + ".mp4", []) : new FileMismatchIssue(films[^2] + ".mp4", AlreadyPatched: false));
    }

    [Fact]
    public async Task A_job_of_the_player_s_waits_for_another_one_but_never_for_an_automatic_one()
    {
        var pending = await PendingAsync(new TestPackage().Make("intro.mp4", "intro", "+subs"), OnDisk("intro.mp4", "intro"));
        var gate = new TaskCompletionSource<StepProblem?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.OnJob = (_, _) => gate.Task;
        var automatic = Job(JobOrigin.Automatic);
        var player = Job(JobOrigin.User);
        var second = Job(JobOrigin.User);

        var background = _steps.MakeAsync(automatic, pending, Token);
        var first = _steps.MakeAsync(player, pending, Token);
        await Eventually.HoldsAsync(() => _runner.Works.Count == 2, "both make their files");
        var waiting = _steps.MakeAsync(second, pending, Token);

        (player.Snapshot.Stage, second.Snapshot.Stage).Should().Be((JobStage.Preparing, JobStage.Queued));
        _runner.Works.Select(work => (work.IsBackground, work.Parallel)).Should().BeEquivalentTo(
            [(true, StepLimits.RunsAtOnce(1 << 20, isBackground: true)), (false, StepLimits.RunsAtOnce(1 << 20, isBackground: false))]);
        gate.SetResult(null);
        await Task.WhenAll(background, first, waiting);
        _runner.Works.Should().HaveCount(2, "the third finds the file that the others made");
        ResultsShouldBe("intro+subs");
    }

    [Fact]
    public async Task A_module_that_cannot_be_fetched_ends_the_job_before_any_file_of_the_game_is_copied()
    {
        var hash = new string('a', 64);
        var packages = new PackageReader { Supported = TestPackage.SupportedWithSteps.Append(PackageCapabilities.ForModule("join", hash)).ToHashSet() };
        List<string> copied = [];
        using var steps = new InstallSteps(_results, packages, TimeProvider.System, NullLogger<InstallSteps>.Instance, _runner, (module, _, _) =>
        {
            copied.AddRange(Directory.EnumerateFiles(_results.Root, "*", SearchOption.AllDirectories));
            throw new CatalogueException(CatalogueErrorReason.Offline, module.Id + " cannot be fetched.");
        });
        var pending = await PendingAsync(new TestPackage().Make("intro.mp4", "intro", "+subs").AppModules(hash), _ => [[OnDisk("intro.mp4", "intro")]], packages);

        var make = () => steps.MakeAsync(_job, pending, Token);

        (await make.Should().ThrowAsync<CatalogueException>()).Which.Reason.Should().Be(CatalogueErrorReason.Offline);
        copied.Should().BeEmpty();
        ResultsShouldBe();
    }

    private JobContext Job(JobOrigin origin) => new(new InstallJobRequest(TestProjects.Game, "Example Game", TestProjects.Locator(), origin),
        _cancellation, (_, _) => { }, TimeProvider.System);

    private Task<StepsPendingException> PendingAsync(TestPackage package, params SimulatedFile[] inputs) =>
        PendingAsync(package, _ => [.. inputs.Select(input => new[] { input })]);

    // The steps of a package as a check gives them, with what each one's inputs hold.
    private async Task<StepsPendingException> PendingAsync(TestPackage package, Func<IReadOnlyList<PackageStep>, SimulatedFile[][]> inputs,
        PackageReader? packages = null)
    {
        var request = new InstallRequest(TestProjects.Installed(folder: _temp.Combine("game")),
            package.WriteManifestPackage(_temp.Combine("package.examplemod")), BackupChoice.GameFolder);
        await using var opened = await request.OpenPackagesAsync(packages ?? _packages, Token);
        return new StepsPendingException(request,
        [
            .. opened.Steps.OfType<RunModulesStep>().Zip(inputs(opened.Steps)).Select(step => new PendingStep(step.First, step.First.Results[0], step.Second, Part: null)),
        ]);
    }

    private SimulatedFile OnDisk(string path, string content) => SimulatedFile.OnDisk(_temp.Write("game/" + path, content))!;

    private void ResultsShouldBe(params string[] contents) => Directory.EnumerateFiles(_temp.Path, "*", SearchOption.AllDirectories)
        .Where(file => file.StartsWith(_results.Root, StringComparison.Ordinal)).Select(File.ReadAllText).Should().BeEquivalentTo(contents);
}
