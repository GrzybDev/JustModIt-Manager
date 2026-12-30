using JustModIt.Manager.Core;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Creator.Tests.TestSupport;
using static JustModIt.Manager.Creator.Tests.TestSupport.StepWorkshop;

namespace JustModIt.Manager.Creator.Tests.Steps;

public sealed class StepMakerTests : IDisposable
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly StepWorkshop _shop = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _shop.Dispose();

    [Fact]
    public async Task Another_file_of_the_same_size_and_time_is_not_taken_for_the_one_that_was_made()
    {
        foreach (var (file, content) in new[] { ("Data/1.dat", "11"), ("Data/2.dat", "22") })
        {
            File.SetLastWriteTimeUtc(_shop.Steam.Game(file, content), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        var plan = (await _shop.Steam.VersionAsync(Project(new CustomStep
        {
            Items = [.. Enumerable.Range(1, 2).Select(name => Item([new StepRun("ffmpeg", ["{in:file}", "{out:file}"])], ("in:file", $"Data/{name}.dat"), ("out:file", $"Data/{name}.dat")))],
        }), Workspace.Steam)).Plan;

        await _shop.Maker().MakeAsync(_id, [plan.Operations[0]], null, Token);

        var record = await _shop.Library.ReadBuildAsync(_id, Token);
        StepMaker.Find(plan.Operations[0], record).Should().NotBeNull();
        StepMaker.Find(plan.Operations[1], record).Should().BeNull();
    }

    [Fact]
    public async Task An_add_on_s_step_gets_its_base_s_file_made_anew_once_it_is_no_longer_kept()
    {
        var basePlan = (await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Film("intro")] }), Workspace.Steam)).Plan;
        var addOn = Project(new CustomStep { Items = [Item([new StepRun("ffmpeg", ["{in:film}", "voices", "{out:film}"])], ("in:film", "Data/intro.mp4"), ("out:film", "Data/voices.mp4"))] });
        var step = CreatorPlanner.Plan(await _shop.Steam.CompareAsync(), addOn, addOn.Parts[0], Workspace.Version, Workspace.Options, basePlan: basePlan).Plan.Operations.Single();
        await _shop.Maker().MakeAsync(_id, basePlan.Operations, null, Token);
        Directory.Delete(Path.Combine(_shop.Steam.Root, "steps"), recursive: true);

        var made = await _shop.Maker().MakeAsync(_id, [step], null, Token);

        made[step].Outputs["film"].Should().Be(ContentOf("INTRO[intro's subtitles](font)0INTRO[intro's subtitles](font)1voices"));
        _shop.Made.Should().Equal("/out/video.mp4", "/out/video.mp4", "/out/film.mp4");
    }

    [Fact]
    public async Task A_project_of_someone_else_s_cannot_have_a_result_written_outside_the_work_folder()
    {
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep
        {
            Items = [Item([new StepRun("ffmpeg", ["{in:film}", "{out:../../../escaped}"])], ("in:film", "Data/intro.mp4"), ("out:../../../escaped", "Data/new.mp4"))],
        }), Workspace.Steam);
        List<string> written = [];
        _shop.Runner.OnJob = (job, _) =>
        {
            written.AddRange(job.Outputs.Select(output => Path.GetFullPath(output.HostPath)));
            return Task.FromResult<StepProblem?>(null);
        };

        await _shop.Maker().MakeAsync(_id, version.Plan.Operations, null, Token);

        written.Should().ContainSingle().Which.Should().StartWith(_shop.Work);
    }

    [Theory]
    [InlineData("other bytes", BuildFailure.StepFailed, StepProblem.ResultDiffers)]
    [InlineData("more memory", BuildFailure.StepFailed, StepProblem.OutOfMemory)]
    [InlineData("more room", BuildFailure.StepFailed, StepProblem.ModuleFailed)]
    [InlineData("no file", BuildFailure.StepFailed, null)]
    [InlineData("a program", BuildFailure.StepResultIsProgram, StepProblem.ModuleFailed)]
    [InlineData("changed input", BuildFailure.FilesChanged, null)]
    [InlineData("lost frames", BuildFailure.FramesLost, null)]
    [InlineData("missing font", BuildFailure.FontMissing, null)]
    [InlineData("subtitles in another encoding", BuildFailure.SubtitlesUnreadable, null)]
    [InlineData("no sandbox", BuildFailure.StepsUnavailable, null)]
    [InlineData("no module", BuildFailure.ModuleUnavailable, null)]
    [InlineData("full disk", BuildFailure.NoSpaceForSteps, null)]
    public async Task What_no_player_could_make_again_is_not_recorded(string how, BuildFailure failure, StepProblem? problem)
    {
        CustomStep own = new() { Items = [Item([new StepRun("tools/baker.wasm", ["{in:film}", "baked", "{out:film}"])], ("in:film", "Data/intro.mp4"), ("out:film", "Data/intro.mp4"))] };
        var version = await _shop.Steam.VersionAsync(Project(how is "lost frames" or "missing font" or "subtitles in another encoding" or "no module" ? new CustomStep { Items = [Film("intro")] } : own), Workspace.Steam);
        _shop.Runner.IsAvailable = how != "no sandbox";
        _shop.Runner.Log = how switch
        {
            "missing font" => "fontselect: failed to find any fallback with glyph 0x0 for font: (Ember Serif, 400, 0)",
            "subtitles in another encoding" => "Invalid UTF-8 in decoded subtitles text; maybe missing -sub_charenc option\nError decoding: Invalid data found when processing input (ignored)",
            _ => "the module's log",
        };
        _shop.Runner.OnRun = (args, files) => how switch
        {
            "other bytes" => $"baked {_shop.Runner.Seen.Count}",
            "no file" => "",
            "a program" => "MZ, baked",
            "lost frames" when args[^1] == "/out/.result" => FakeFfmpeg.Frames(199),
            _ => FakeFfmpeg.Write(args, files),
        };
        _shop.Runner.OnJob = (job, _) =>
        {
            if (how == "changed input")
            {
                _shop.Steam.Game("Data/intro.mp4", "another film");
            }

            return Task.FromResult<StepProblem?>(how switch
            {
                "more memory" when job.Limits.Memory < StepLimits.MaxBytes => StepProblem.OutOfMemory,
                // It writes a gigabyte and then cuts the file, for which players' computers have no room.
                "more room" when job.Outputs[0].Limit < 1L << 30 => StepProblem.ResultDiffers,
                "full disk" => throw IOErrors.DiskFull(),
                _ => null,
            });
        };

        var maker = _shop.Maker(how == "no module" ? _ => throw new CatalogueException(CatalogueErrorReason.Offline, "offline") : null);

        var failed = (await FluentActions.Awaiting(() => maker.MakeAsync(_id, version.Plan.Operations, null, Token)).Should().ThrowAsync<PackageBuildException>()).Which;

        (failed.Failure, failed.Problem).Should().Be((failure, problem));
        failed.Paths.Should().Equal(how == "changed input" ? Path.Combine(version.Plan.GameDirectory, "Data", "intro.mp4") : "Data/intro.mp4");
        failed.Log.Should().Be(failure is BuildFailure.StepFailed or BuildFailure.StepResultIsProgram or BuildFailure.FramesLost or BuildFailure.FontMissing or BuildFailure.SubtitlesUnreadable ? _shop.Runner.Log : "");
        (await _shop.Library.ReadBuildAsync(_id, Token))?.Steps.Should().BeNull();
        Directory.EnumerateFileSystemEntries(Directory.CreateDirectory(_shop.Work).FullName).Should().BeEmpty();
    }

    [Fact]
    public async Task Subtitles_that_would_not_show_stop_the_build_before_any_film_is_made()
    {
        static StepItem Drawn(string name) => Film(name) with { Runs = [new StepRun("ffmpeg", ["-vf", FilmArguments.Subtitles(), "{out:video}"])] };
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Drawn("intro"), Drawn("ending")] }), Workspace.Steam);
        _shop.Runner.OnLog = job => job.Inputs.Any(input => input.HostPath.EndsWith("ending.srt", StringComparison.Ordinal))
            ? "fontselect: failed to find any fallback with glyph 0x0 for font: (Ember Serif, 400, 0)" : "";

        var failed = (await FluentActions.Awaiting(() => _shop.Maker().MakeAsync(_id, version.Plan.Operations, null, Token)).Should().ThrowAsync<PackageBuildException>()).Which;

        (failed.Failure, failed.Paths[0]).Should().Be((BuildFailure.FontMissing, "Data/ending.mp4"));
        _shop.Runner.Works.Should().ContainSingle("a film may take hours").Which.Jobs.Should().OnlyContain(job => job.Inputs.All(input => input.ModulePath.StartsWith("/pkg/", StringComparison.Ordinal)));
    }

    [Fact]
    public void What_the_runs_of_a_window_that_was_killed_left_goes_with_the_next_one()
    {
        Directory.CreateDirectory(Path.Combine(_shop.Work, "run", "pieces"));
        File.WriteAllText(Path.Combine(_shop.Work, "run", "pieces", "0.mp4"), "gigabytes");

        StepMaker.EmptyWorkFolder(_shop.Work);
        StepMaker.EmptyWorkFolder(Path.Combine(_shop.Work, "none"));

        Directory.EnumerateFileSystemEntries(_shop.Work).Should().BeEmpty();
    }

    [Fact]
    public async Task A_film_that_stores_more_frames_than_it_shows_is_counted_by_what_it_shows_before_it_is_kept()
    {
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Film("intro")] }), Workspace.Steam);
        _shop.Runner.OnRun = (args, files) => args[^1] == "/out/.original" && args.Contains("copy") ? FakeFfmpeg.Frames(203) : FakeFfmpeg.Write(args, files);
        List<(int Calls, bool IsRecorded, double Fraction)> told = [];

        var made = await _shop.Maker().MakeAsync(_id, version.Plan.Operations, new InlineProgress<StepMakingProgress>(progress => told.Add((_shop.Runner.Works.Count,
            _shop.Library.ReadBuildAsync(_id, Token).GetAwaiter().GetResult() is not null, progress.Fraction))), Token);

        told.Should().Equal((0, false, 0), (1, false, 0.5), (2, true, 1));
        made.Values.Should().ContainSingle().Which.Measured.CpuSeconds.Should().Be(2, "players count no frames");
        _shop.Runner.Works.Last().Jobs.Should().ContainSingle().Which.Inputs.Should().ContainSingle().Which.ModulePath.Should().Be("/in/video.mp4");
    }

    [Fact]
    public void As_many_runs_of_4K_films_go_on_at_once_as_a_common_computer_has_memory_for()
    {
        // The most that VP9 took.
        const long Largest = 983L << 20;
        const long Computer = 16L << 30;

        (StepLimits.RunsAtOnce(StepMaker.ExpectedMemory, threads: 16, Computer, isBackground: false) * Largest).Should().BeLessThan(Computer / 2);
    }

    [Fact]
    public async Task A_film_whose_gaps_are_filled_in_may_get_more_frames()
    {
        var version = await _shop.Steam.VersionAsync(Project(new CustomStep { Items = [Film("intro")] }), Workspace.Steam);
        _shop.Runner.OnRun = (args, files) => args[^1] == "/out/.result" ? FakeFfmpeg.Frames(211) : FakeFfmpeg.Write(args, files);

        (await _shop.Maker().MakeAsync(_id, version.Plan.Operations, null, Token)).Should().ContainSingle();
    }
}
