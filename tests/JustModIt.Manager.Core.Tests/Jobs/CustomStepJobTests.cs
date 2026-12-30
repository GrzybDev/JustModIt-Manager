using System.Runtime.Versioning;
using System.Text.Json;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Tests.Installation;
using JustModIt.Manager.Core.Tests.TestSupport;
using static JustModIt.Manager.Core.Tests.TestSupport.TestProjects;

namespace JustModIt.Manager.Core.Tests.Jobs;

/// <summary>Jobs over the real engine and packages whose files a fake module makes from the game's.</summary>
public sealed class CustomStepJobTests : IAsyncLifetime
{
    private const string Film = "movies/intro.bik";
    private static readonly Guid VoicesFile = Guid.Parse("33333333-0000-4000-8000-0000000000a1");

    private readonly InstallHarness _game = new();
    private JobsHarness _jobs = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _jobs = await JobsHarness.CreateAsync(engine: _game.Engine, results: _game.Results);
        _jobs.Library.Publish(_game.Game);
        _jobs.Downloader.Folder = Directory.CreateDirectory(Path.Join(_game.Packages, "downloads")).FullName;
        _game.WriteGameFile("movies/credits.bik", "credits");
    }

    public async ValueTask DisposeAsync()
    {
        await _jobs.DisposeAsync();
        await _game.DisposeAsync();
    }

    [Fact]
    public async Task An_update_makes_its_files_before_the_installed_release_goes()
    {
        var before = _game.Snapshot();
        var installed = await InstallReleaseOneAsync(new TestPackage().Make(Film, "video", "+one"));
        Publish(ReleaseTwo, new TestPackage().Make(Film, "video", "+two").Copy("readme.txt", "Release two"));
        List<string> meanwhile = [];
        _jobs.Modules.OnJob = (_, _) =>
        {
            meanwhile.Add(_game.ReadGameFile(Film));
            return Task.FromResult<StepProblem?>(null);
        };

        var updated = await _jobs.RunAsync(new UpdateJobRequest(installed));

        updated.Outcome.Should().Be(JobOutcome.Succeeded);
        meanwhile.Should().Equal("video+one");
        _game.ReadGameFile(Film).Should().Be("video+two");
        (await _jobs.RunAsync(new UninstallJobRequest(updated.Installed!))).Outcome.Should().Be(JobOutcome.Succeeded);
        _game.Snapshot().Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task An_update_that_fails_after_the_cache_was_deleted_puts_the_previous_release_back_without_running_a_module()
    {
        var installed = await InstallReleaseOneAsync(new TestPackage().Make(Film, "video", "+one"));
        Directory.Delete(_game.Results.Root, recursive: true);
        Publish(ReleaseTwo, Broken());
        _jobs.Modules.Works.Clear();
        _jobs.Modules.IsAvailable = false;

        var result = await _jobs.RunAsync(new UpdateJobRequest(installed));

        result.Failure!.Reason.Should().Be(JobFailureReason.InvalidPackage);
        result.RestoredPrevious.Should().BeTrue();
        _game.ReadGameFile(Film).Should().Be("video+one");
        _jobs.Modules.Works.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_update_takes_a_file_that_did_not_change_from_the_game_and_leaves_out_one_the_store_changed(bool isDamaged)
    {
        var installed = await InstallReleaseOneAsync(new TestPackage().Make(Film, "video", "+one").Make("movies/credits.bik", "credits", "+names"));
        foreach (var kept in Directory.GetFiles(Path.Join(_game.Results.Root, "results")))
        {
            // The disk may lose bytes without the file getting shorter.
            await (isDamaged ? System.IO.File.WriteAllBytesAsync(kept, new byte[new FileInfo(kept).Length], Token) : Task.Run(() => System.IO.File.Delete(kept), Token));
        }

        _game.WriteGameFile("movies/credits.bik", "store's names");
        Publish(ReleaseTwo, new TestPackage().Copy("readme.txt", "Release two").Make(Film, "video", "+one"));
        _jobs.Modules.IsAvailable = false;

        var updated = await _jobs.RunAsync(new UpdateJobRequest(installed));

        updated.Outcome.Should().Be(JobOutcome.Succeeded);
        _game.ReadGameFile(Film).Should().Be("video+one");
        ShouldKeep("video+one");
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_film_that_nobody_may_write_can_be_updated_once_its_kept_file_is_gone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only Unix keeps permission bits.");
        System.IO.File.SetUnixFileMode(_game.GameFile(Film), UnixFileMode.UserRead);
        var installed = await InstallReleaseOneAsync(new TestPackage().Make(Film, "video", "+one"));
        Directory.Delete(_game.Results.Root, recursive: true);
        Publish(ReleaseTwo, new TestPackage().Copy("readme.txt", "Release two").Make(Film, "video", "+one"));

        var updated = await _jobs.RunAsync(new UpdateJobRequest(installed));

        updated.Outcome.Should().Be(JobOutcome.Succeeded);
        System.IO.File.GetUnixFileMode(_game.GameFile(Film)).Should().Be(UnixFileMode.UserRead);
    }

    [Fact]
    public async Task An_update_waits_for_a_game_that_was_started_during_its_download_and_holds_a_film()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux locks no file that a program holds.");
        var installed = await InstallReleaseOneAsync(new TestPackage().Make(Film, "video", "+one"));
        Directory.Delete(_game.Results.Root, recursive: true);
        Publish(ReleaseTwo, new TestPackage().Make(Film, "video", "+two"));
        _jobs.Downloader.Cached.TryRemove(FileTwo, out _);
        var download = _jobs.Downloader.Gates[FileTwo] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = _jobs.Runner.Start(new UpdateJobRequest(installed));
        await Eventually.HoldsAsync(() => !_jobs.Downloader.Downloads.IsEmpty, "the package is being downloaded");

        _jobs.Library.Runs(Game, "ExampleGame");
        var held = new FileStream(_game.GameFile(Film), FileMode.Open, FileAccess.Read, FileShare.None);
        download.SetResult();
        await _jobs.WaitsAsync(handle.Job.Id, JobWaitReason.GameRunning);
        await Eventually.HoldsAsync(() => _jobs.RunningGames.Waits == 1, "the job waits for the game to exit");
        await held.DisposeAsync();
        _jobs.Library.Probes.Clear();
        _jobs.RunningGames.ExitAll();

        (await handle.Completion).Outcome.Should().Be(JobOutcome.Succeeded);
        _game.ReadGameFile(Film).Should().Be("video+two");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_question_about_another_version_of_the_game_comes_before_the_long_work(bool isUpdate)
    {
        var film = new TestPackage().Make(Film, "video", "+two").Targets(new PackageTarget(Game.Store, Game.StoreGameId, "41"));
        var installed = isUpdate ? await InstallReleaseOneAsync(new TestPackage().Copy("readme.txt", "Release one")) : null;
        Publish(isUpdate ? ReleaseTwo : ReleaseOne, film);
        JobRequest request = installed is null ? JobsHarness.Install() : new UpdateJobRequest(installed);

        (await _jobs.RunAsync(request)).Failure!.Reason.Should().Be(JobFailureReason.OtherVersionUnconfirmed);

        _jobs.Modules.Works.Should().BeEmpty();
        (await _jobs.RunAsync(request with { AcceptsOtherVersion = true })).Outcome.Should().Be(JobOutcome.Succeeded);
        _jobs.Modules.Works.Should().ContainSingle();
    }

    [Fact]
    public async Task A_module_that_is_not_the_one_the_package_names_never_runs()
    {
        var package = new TestPackage().Make(Film, "video", "+one");
        package.RawManifest(JsonSerializer.Serialize(package.Manifest(), PackageJsonContext.Default.PackageManifest)
            .Replace(TestPackage.Sha256(FakeModuleRunner.Module), new string('0', 64), StringComparison.Ordinal));
        Publish(ReleaseOne, package);

        var result = await _jobs.RunAsync(JobsHarness.Install());

        result.Failure!.Reason.Should().Be(JobFailureReason.InvalidPackage);
        _jobs.Modules.Works.Should().BeEmpty();
    }

    [Fact]
    public async Task One_film_at_two_places_of_the_game_is_made_once()
    {
        _game.WriteGameFile("movies/pl/intro.bik", "video");
        Publish(ReleaseOne, new TestPackage().Make(Film, "video", "+one").Make("movies/pl/intro.bik", "video", "+one"));

        (await _jobs.RunAsync(JobsHarness.Install())).Outcome.Should().Be(JobOutcome.Succeeded);

        _jobs.Modules.Seen.Should().ContainSingle();
        new[] { Film, "movies/pl/intro.bik" }.Select(_game.ReadGameFile).Should().AllBe("video+one");
    }

    [Fact]
    public async Task A_release_put_back_at_the_start_has_its_files_made_again_even_when_the_player_cancels()
    {
        var installed = await InstallReleaseOneAsync(new TestPackage().Make(Film, "video", "+one"));
        // The stop came after the uninstall, and the cache was deleted before the start.
        await _game.UninstallAsync(installed.Id);
        Directory.Delete(_game.Results.Root, recursive: true);
        _jobs.Modules.OnJob = (_, _) =>
        {
            _jobs.Runner.Cancel(_jobs.Runner.Active.Single().Id);
            return Task.FromResult<StepProblem?>(null);
        };

        var restored = await _jobs.RunAsync(new RestoreJobRequest(new ReplacementMarker(installed, JobKind.Update, JobOrigin.User, Project)));

        restored.RestoredPrevious.Should().BeTrue();
        _game.ReadGameFile(Film).Should().Be("video+one");
    }

    [Fact]
    public async Task A_game_started_meanwhile_only_holds_up_the_install()
    {
        Publish(ReleaseOne, new TestPackage().Make(Film, "video", "+one").Make("movies/credits.bik", "credits", "+names"));
        var before = _game.Snapshot();
        _jobs.Modules.OnJob = (_, _) =>
        {
            _jobs.Library.Runs(Game, "ExampleGame");
            return Task.FromResult<StepProblem?>(null);
        };

        var handle = _jobs.Runner.Start(JobsHarness.Install());
        await _jobs.WaitsAsync(handle.Job.Id, JobWaitReason.GameRunning);
        await Eventually.HoldsAsync(() => _jobs.RunningGames.Waits == 1, "the job waits for the game to exit");

        _jobs.Runner.Active.Single().AreFilesMade.Should().BeTrue();
        _game.Snapshot().Should().BeEquivalentTo(before);
        ShouldKeep("video+one", "credits+names");
        _jobs.Library.Probes.Clear();
        _jobs.RunningGames.ExitAll();
        (await handle.Completion).Outcome.Should().Be(JobOutcome.Succeeded);
        _jobs.Modules.Works.Should().ContainSingle();
        _game.ReadGameFile(Film).Should().Be("video+one");
    }

    [Fact]
    public async Task A_store_update_between_two_groups_ends_as_another_version_with_the_game_unchanged()
    {
        var package = new TestPackage();
        var films = Enumerable.Range(0, InstallSteps.MaxAtOnce + 1).Select(index => $"film {index}").ToList();
        films.ForEach(film => _game.WriteGameFile($"movies/{film}.bik", film));
        films.ForEach(film => package.Make($"movies/{film}.bik", film, "+subs"));
        Publish(ReleaseOne, package);
        Dictionary<string, string>? updated = null;
        _jobs.Modules.OnJob = (_, _) =>
        {
            _game.WriteGameFile($"movies/{films[^1]}.bik", "a newer film");
            updated ??= _game.Snapshot();
            return Task.FromResult<StepProblem?>(null);
        };

        var result = await _jobs.RunAsync(JobsHarness.Install());

        result.Failure!.Reason.Should().Be(JobFailureReason.UnsupportedGameVersion);
        result.Failure.Mismatches.Should().Equal(new MismatchedFile($"movies/{films[^1]}.bik", FileMismatch.OtherContent));
        _game.Snapshot().Should().BeEquivalentTo(updated);
        ShouldKeep([.. films.SkipLast(1).Select(film => film + "+subs")]);
    }

    [Fact]
    public async Task A_cancelled_job_leaves_its_finished_files_for_the_next_try()
    {
        Publish(ReleaseOne, new TestPackage().Make(Film, "video", "+one").Make("movies/credits.bik", "credits", "+names"));
        var before = _game.Snapshot();
        _jobs.Modules.OnJob = (job, token) =>
        {
            if (System.IO.File.ReadAllText(job.Inputs[0].HostPath) == "credits")
            {
                _jobs.Runner.Cancel(_jobs.Runner.Active.Single().Id);
                token.ThrowIfCancellationRequested();
            }

            return Task.FromResult<StepProblem?>(null);
        };

        var cancelled = await _jobs.RunAsync(JobsHarness.Install());

        (cancelled.Outcome, cancelled.CancelledByPlayer).Should().Be((JobOutcome.Cancelled, true));
        _game.Snapshot().Should().BeEquivalentTo(before);
        ShouldKeep("video+one");
        _jobs.Modules.OnJob = null;
        (await _jobs.RunAsync(JobsHarness.Install())).Outcome.Should().Be(JobOutcome.Succeeded);
        _jobs.Modules.Works.Last().Jobs.Should().ContainSingle("the first film was kept");
    }

    [Theory]
    [InlineData(1, JobOutcome.Succeeded)]
    [InlineData(2, JobOutcome.Failed)]
    public async Task A_finished_file_that_vanishes_is_made_once_more_and_no_oftener(int times, JobOutcome outcome)
    {
        Publish(ReleaseOne, new TestPackage().Make(Film, "video", "+one"));
        _jobs.Modules.OnEnd = () =>
        {
            if (_jobs.Modules.Works.Count <= times)
            {
                _game.Results.Remove(TestPackage.ContentOf("video+one").Sha256);
            }
        };

        var result = await _jobs.RunAsync(JobsHarness.Install());

        result.Outcome.Should().Be(outcome);
        result.Failure?.Reason.Should().Be(JobFailureReason.DiskError);
        _jobs.Modules.Works.Should().HaveCount(2);
        _game.ReadGameFile(Film).Should().Be(outcome == JobOutcome.Succeeded ? "video+one" : "video");
    }

    [Theory]
    [InlineData(StepProblem.SandboxMissing, JobFailureReason.StepNotRun)]
    [InlineData(StepProblem.Blocked, JobFailureReason.StepNotRun)]
    [InlineData(StepProblem.ModuleFailed, JobFailureReason.StepFailed)]
    public async Task A_file_the_update_needs_that_cannot_be_made_leaves_the_installed_release(StepProblem problem, JobFailureReason reason)
    {
        var installed = await InstallReleaseOneAsync(new TestPackage().Copy("readme.txt", "Release one"));
        _game.WriteGameFile("movies/logo.bik", "logo");
        Publish(ReleaseTwo, new TestPackage().Copy("readme.txt", "Release two").Make(Film, "video", "+two").Make("movies/credits.bik", "credits", "+names")
            .Make("movies/logo.bik", "logo", "+two"));
        var before = _game.Snapshot();
        var isMissing = problem == StepProblem.SandboxMissing;
        _jobs.Modules.IsAvailable = !isMissing;
        _jobs.Modules.OnJob = (_, _) => Task.FromResult(_jobs.Modules.Seen.Count == 1 ? (StepProblem?)null : problem);

        var result = await _jobs.RunAsync(new UpdateJobRequest(installed));

        result.Failure.Should().Be(new JobFailure(reason) { Step = new StepFailure(problem, isMissing ? Film : "movies/credits.bik") });
        result.RemovedPrevious.Should().BeFalse();
        _game.Snapshot().Should().BeEquivalentTo(before);
        _jobs.Modules.Seen.Count.Should().Be(isMissing ? 0 : 2, "nothing more is made once the install cannot go ahead");
        ShouldKeep(isMissing ? [] : ["video+two"]);
        _jobs.MarkerFiles.Should().BeEmpty();
    }

    [Fact]
    public async Task Nothing_is_downloaded_for_files_this_system_cannot_make_once_the_site_tells_of_them()
    {
        _jobs.Modules.IsAvailable = false;
        var steps = new CustomStepsSummary(1, 60, 60);
        Publish(ReleaseOne, new TestPackage().Make(Film, "video", "+one"), steps);

        var refused = await _jobs.RunAsync(JobsHarness.Install());
        PublishWithVoices(ReleaseTwo, new TestPackage().Make(Film, "video", "+voices"), steps);
        var installed = await _jobs.RunAsync(JobsHarness.Install());

        refused.Failure.Should().Be(new JobFailure(JobFailureReason.StepNotRun) { Step = new StepFailure(StepProblem.SandboxMissing, "") });
        refused.PackageFileIds.Should().BeEmpty();
        installed.PackageFileIds.Should().Equal(FileTwo);
        (installed.Installed!.LeftOutFeatures, _game.ReadGameFile("readme.txt")).Should().Be((null, "Release two"));
    }

    [Fact]
    public async Task A_finished_file_that_another_program_never_lets_go_ends_the_job_with_the_game_unchanged()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps a file that a program holds from being moved.");
        Publish(ReleaseOne, new TestPackage().Make(Film, "video", "+one"));
        var before = _game.Snapshot();
        FileStream? held = null;
        _jobs.Modules.OnJob = (job, _) =>
        {
            held = new FileStream(job.Outputs[0].HostPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return Task.FromResult<StepProblem?>(null);
        };

        var result = await _jobs.RunAsync(JobsHarness.Install());

        await held!.DisposeAsync();
        result.Failure.Should().Be(new JobFailure(JobFailureReason.DiskError));
        _game.Snapshot().Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task A_full_disk_ends_the_job_naming_the_cache_with_nothing_removed()
    {
        var installed = await InstallReleaseOneAsync(new TestPackage().Copy("readme.txt", "Release one"));
        Publish(ReleaseTwo, new TestPackage().Make(Film, "video", "+two"));
        _jobs.Modules.OnJob = (_, _) => throw SystemErrors.IOException("The disk is full.", windowsError: 112, linuxErrno: 28);

        var result = await _jobs.RunAsync(new UpdateJobRequest(installed));

        result.Failure.Should().Be(new JobFailure(JobFailureReason.NotEnoughSpace) { Location = _game.Results.Root });
        _game.ReadGameFile("readme.txt").Should().Be("Release one");
        ShouldKeep();
    }

    [Fact]
    public async Task An_add_on_left_out_for_low_memory_can_be_turned_on_again_and_causes_no_update_by_itself()
    {
        PublishWithVoices(ReleaseOne, new TestPackage().Make("movies/credits.bik", "credits", "+voices").Make(Film, "video", "+voices"));
        _jobs.Modules.OnJob = (job, _) => Task.FromResult<StepProblem?>(StepProblem.OutOfMemory);

        var without = await _jobs.RunAsync(JobsHarness.Install());
        var runs = _jobs.Modules.Works.Count;
        var state = InstallChoices.For(_jobs.Settings.Current.GetGame(Game), Project, without.Installed, "42");
        var repaired = await _jobs.RunAsync(new RepairJobRequest(without.Installed!, JobOrigin.Automatic));

        without.Outcome.Should().Be(JobOutcome.Succeeded);
        without.Installed!.LeftOutFeatures.Should().Equal(
            new LeftOutFeature("voices", "Voices", PartLeftOutReason.GameVersion, StepProblem.OutOfMemory));
        _game.ReadGameFile("readme.txt").Should().Be("Release one");
        _game.ReadGameFile(Film).Should().Be("video");
        ReleaseUpdates.Check(InstallChoices.InstalledReleaseOf(without.Installed)!, Selection(), state).State.Should().Be(UpdateState.UpToDate);
        repaired.Installed!.LeftOutFeatures.Should().Equal(without.Installed.LeftOutFeatures);
        _jobs.Modules.Works.Should().HaveCount(runs, "the automation does not try the add-on again");

        _jobs.Modules.OnJob = null;
        var turnedOn = await _jobs.RunAsync(new ChangeFeaturesJobRequest(repaired.Installed));

        turnedOn.Installed!.LeftOutFeatures.Should().BeNull();
        _game.ReadGameFile(Film).Should().Be("video+voices");
        _game.ReadGameFile("movies/credits.bik").Should().Be("credits+voices");
    }

    [Fact]
    public async Task An_add_on_that_failed_runs_no_further_step_and_the_rest_installs()
    {
        var voices = new TestPackage();
        var films = Enumerable.Range(0, InstallSteps.MaxAtOnce + 1).Select(index => $"movies/film {index}.bik").ToList();
        films.ForEach(film => _game.WriteGameFile(film, film));
        films.ForEach(film => voices.Make(film, film, "+voices"));
        PublishWithVoices(ReleaseOne, voices);
        _jobs.Modules.OnJob = (_, _) => Task.FromResult(_jobs.Modules.Seen.Count == 1 ? StepProblem.ModuleFailed : (StepProblem?)null);

        var result = await _jobs.RunAsync(JobsHarness.Install());

        result.Outcome.Should().Be(JobOutcome.Succeeded);
        result.Installed!.LeftOutFeatures.Should().ContainSingle().Which.Step.Should().Be(StepProblem.ModuleFailed);
        _jobs.Modules.Seen.Should().HaveCount(InstallSteps.MaxAtOnce, "the last film's step is not run for an add-on that is left out");
        films.Select(_game.ReadGameFile).Should().Equal(films);
    }

    [Theory]
    [InlineData(StepProblem.OutOfMemory, JobFailureReason.StepNotRun)]
    [InlineData(StepProblem.ResultDiffers, JobFailureReason.StepFailed)]
    public async Task An_automatic_update_that_would_cost_an_installed_add_on_ends_with_what_failed(StepProblem problem, JobFailureReason reason)
    {
        PublishWithVoices(ReleaseOne, new TestPackage().Make(Film, "video", "+voices"));
        var installed = (await _jobs.RunAsync(JobsHarness.Install())).Installed!;
        PublishWithVoices(ReleaseTwo, new TestPackage().Make(Film, "video", "+new voices"));
        var before = _game.Snapshot();
        _jobs.Modules.OnJob = (_, _) => Task.FromResult<StepProblem?>(problem);

        var automatic = await _jobs.RunAsync(new UpdateJobRequest(installed, JobOrigin.Automatic));

        automatic.Failure.Should().Be(new JobFailure(reason) { Step = new StepFailure(problem, Film) });
        _game.Snapshot().Should().BeEquivalentTo(before);
        (await _jobs.RunAsync(new UpdateJobRequest(installed))).Installed!.LeftOutFeatures.Should().ContainSingle("the player may update without it");
    }

    [Fact]
    public async Task A_job_shows_the_file_it_makes_and_the_time_left()
    {
        Publish(ReleaseOne, new TestPackage().Make(Film, "video", "+one").Make("movies/credits.bik", "credits", "+names"));
        var estimate = StepTime.Estimate(new StepCost(20, 10), Environment.ProcessorCount);
        List<JobSnapshot> shown = [];
        _jobs.Modules.OnJob = (_, _) =>
        {
            shown.Add(_jobs.Runner.Active.Single());
            _jobs.Time.Advance(TimeSpan.FromSeconds(20));
            return Task.FromResult<StepProblem?>(null);
        };

        var result = await _jobs.RunAsync(JobsHarness.Install());

        shown.Select(job => (job.Stage, job.Step)).Should().Equal(
            (JobStage.Preparing, new StepProgress("intro.bik", 1, 2, "Films with subtitles")),
            (JobStage.Preparing, new StepProgress("credits.bik", 2, 2, "Films with subtitles")));
        shown.Should().OnlyContain(job => job.AreFilesMade == false);
        shown.Select(job => (job.Fraction, job.TimeLeft)).Should().Equal([(0, estimate), (0.5, TimeSpan.FromSeconds(20))],
            "the estimate gives way to the pace");
        result.Job.Should().Match<JobSnapshot>(job => job.Stage == JobStage.Installing && job.Step == null && job.TimeLeft == null
            && job.AreFilesMade == true);
    }

    [Fact]
    public async Task A_start_deletes_what_steps_cut_short_left_and_keeps_the_finished_files()
    {
        await _game.KeepResultAsync("video+one");
        var left = Directory.CreateDirectory(Path.Join(_game.Results.Root, "work", "0123456789abcdef")).FullName;
        await System.IO.File.WriteAllTextAsync(Path.Join(left, "in-film"), "video", Token);

        await using var start = await JobsHarness.CreateAsync(engine: _game.Engine, results: _game.Results);

        Directory.Exists(Path.GetDirectoryName(left)).Should().BeFalse();
        _game.Results.Has(TestPackage.ContentOf("video+one")).Should().BeTrue();
    }

    private async Task<InstallRecord> InstallReleaseOneAsync(TestPackage package)
    {
        Publish(ReleaseOne, package);
        var installed = await _jobs.RunAsync(JobsHarness.Install());
        installed.Outcome.Should().Be(JobOutcome.Succeeded);
        return installed.Installed!;
    }

    // A package whose copy does not hold what its manifest says, which shows only while the game changes.
    private static TestPackage Broken() => new TestPackage()
        .Operation(new CopyOperation("readme.txt", "files/readme.txt", 11, new string('0', 64))).Entry("files/readme.txt", "Release two");

    private void Publish(Guid release, TestPackage package, CustomStepsSummary? steps = null)
    {
        var file = release == ReleaseOne ? FileOne : FileTwo;
        Keep(file, package);
        _jobs.Catalogue.Add(Page(release: Release(release, release == ReleaseOne ? 1 : 2, File(file, requiresManager: true) with { CustomSteps = steps })));
    }

    // A base with a read me of its own and an add-on that is on by default.
    private void PublishWithVoices(Guid release, TestPackage voices, CustomStepsSummary? steps = null)
    {
        var (file, version, name) = release == ReleaseOne ? (FileOne, 1, "Release one") : (FileTwo, 2, "Release two");
        var addOn = release == ReleaseOne ? VoicesFile : VoiceFile;
        Keep(file, new TestPackage().Copy("readme.txt", name));
        Keep(addOn, voices);
        _jobs.Catalogue.Add(Page(release: Release(release, version, File(file, "", requiresManager: true)) with
        {
            Features = [Feature("voices", "Voices", files: AddOn(addOn) with { CustomSteps = steps })],
        }));
    }

    private void Keep(Guid file, TestPackage package)
    {
        package.WriteManifestPackage(_jobs.Downloader.PathOf(file, PackageFormat.Manifest));
        _jobs.Downloader.Cached[file] = true;
    }

    private ReleaseSelection Selection() => ReleaseSelector.Select(_jobs.Catalogue.Pages[Project], Game, _game.Game.Platform);

    // The finished files, and nothing else, lie in the custom steps' folder.
    private void ShouldKeep(params string[] contents) => (Directory.Exists(_game.Results.Root)
        ? Directory.EnumerateFiles(_game.Results.Root, "*", SearchOption.AllDirectories).Select(System.IO.File.ReadAllText) : []).Should().BeEquivalentTo(contents);
}
