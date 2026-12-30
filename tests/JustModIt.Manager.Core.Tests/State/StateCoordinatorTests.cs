using System.Collections.Immutable;
using JustModIt.Manager.Core.Automation;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Core.Settings;
using JustModIt.Manager.Core.State;
using JustModIt.Manager.Core.Tests.Jobs;
using JustModIt.Manager.Core.Tests.TestSupport;
using static JustModIt.Manager.Core.Tests.TestSupport.TestProjects;

namespace JustModIt.Manager.Core.Tests.State;

public sealed class StateCoordinatorTests
{
    private static readonly GameKey Unlisted = new(StoreId.Steam, "5000");

    private static readonly VerificationResult Modified = new([new FileVerification("data/strings.pak", FileChange.Replaced, FileIntegrity.Modified)]);

    [Fact]
    public async Task Publishes_the_first_state_from_local_data_before_any_network_or_hashing()
    {
        await using var app = new CoordinatorHarness();
        app.Library.Publish([Installed()], cached: true);
        app.Catalogue.Cached = new CatalogueSnapshot
        {
            State = CatalogueState.Cached,
            Index = new InstallableIndex(Now, [Entry(release: Release(ReleaseOne, 1, File(FileOne)))]),
            FetchedAt = Now,
        };
        app.Engine.Add(Record());
        app.Engine.VerifyGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var state = await app.StartAsync();

        var game = state.Games.Should().ContainSingle().Which;
        game.Status.State.Should().Be(MyGameState.Installed);
        state.IsLibraryCached.Should().BeTrue();
        state.CatalogueState.Should().Be(CatalogueState.Cached);
        app.Catalogue.PageRequests.Should().BeEmpty();
        app.Engine.Calls.Should().StartWith(["recover", "load records"]);
        app.Engine.VerifyGate.SetResult();
    }

    [Fact]
    public async Task A_system_that_cannot_run_custom_steps_says_so_and_plans_no_project_that_needs_them()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Catalogue.Publish(CatalogueState.Fresh,
            Entry(release: Release(ReleaseOne, 1, File(FileOne) with { CustomSteps = new CustomStepsSummary(1, 60, 60) })));

        var state = await app.StartAsync();

        (state.CannotMakeFiles, state.Find(Game)!.Project!.Plan).Should().Be((true, null));
    }

    [Fact]
    public async Task A_job_shows_at_once_and_its_outcome_arrives_together_with_the_install()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        await app.StartAsync();
        app.Catalogue.PageGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        app.Jobs.Start(JobsHarness.Install());
        var busy = await app.GameAsync(game => game.Status.State == MyGameState.Busy, "the game is busy");

        busy.Jobs.Should().ContainSingle();
        app.Catalogue.PageGate.SetResult();
        var done = await app.GameAsync(game => game.Job is null, "the job finished");
        var installed = done.Find(Game)!;
        installed.Status.State.Should().Be(MyGameState.Installed);
        installed.Installs.Single().Record.Source!.ReleaseId.Should().Be(ReleaseOne.ToString("D"));
        done.Jobs.Should().BeEmpty();
    }

    [Fact]
    public async Task Under_an_apps_one_project_rule_another_project_takes_the_installed_ones_place()
    {
        await using var app = new CoordinatorHarness(policy: new OneProjectPolicy()).WithGameAndProject();
        var record = app.Engine.Add(Record());
        app.Catalogue.Add(Page(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), teamSlug: "paper-team"));
        await app.StartAsync();
        await app.GameAsync(game => game.NewInstall?.Replaces == record, "installing another project replaces the install");

        var result = await app.RunJobAsync(new InstallJobRequest(Game, "Example Game", Locator(OtherProject, "paper-team")));

        await app.GameAsync(game => game.Installs is [{ Record: var only }] && only == result.Installed && game.NewInstall?.Replaces == only,
            "the other project is the one install on the game");
    }

    [Fact]
    public async Task By_the_platforms_rule_another_project_joins_the_installed_one_and_each_is_removed_on_its_own()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var record = app.Engine.Add(Record());
        app.Catalogue.Add(Page(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), teamSlug: "paper-team"));
        await app.StartAsync();

        var joined = (await app.RunJobAsync(new InstallJobRequest(Game, "Example Game", Locator(OtherProject, "paper-team")))).Installed;
        await app.GameAsync(game => game.Installs.Count == 2 && game.NewInstall == InstallAdmission.Alongside, "both projects are installed");
        await app.RunJobAsync(new UninstallJobRequest(record));

        await app.GameAsync(game => game.Installs is [{ Record: var left }] && left == joined, "the other project stays");
    }

    [Fact]
    public async Task Verifies_an_install_on_first_sight_and_shows_that_it_needs_repair()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        app.Engine.OnVerify = _ => Modified;

        await app.StartAsync();

        await app.GameAsync(game => game.Status.Repair == RepairReason.FilesModified, "the install needs repair");
        app.Engine.Verifications.Should().Be(1);
    }

    [Fact]
    public async Task Verifies_again_after_a_new_build_once_the_store_is_done_daily_and_when_asked()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        await app.Time.WakeAsync(() => _ = app.StartAsync(), "the first check is done");
        app.Engine.Verifications.Should().Be(1);

        await app.Time.WakeAsync(() => app.Library.Publish(Installed()), "the unchanged game is looked at");
        app.Engine.Verifications.Should().Be(1, "nothing changed");

        await app.Time.WakeAsync(() => app.Library.Publish(Installed(build: "101")), "the new build is checked");
        app.Engine.Verifications.Should().Be(2);

        app.Library.Publish(Installed(state: GameInstallState.Validating, build: "101"));
        // Nothing falls due while the store works on the game, so the loop starts no timer that would tell it went back to sleep.
        await Eventually.SettleAsync();
        app.Engine.Verifications.Should().Be(2, "nothing is checked while the store works on the game");
        await app.Time.WakeAsync(() => app.Library.Publish(Installed(build: "101")), "the game is checked once the store is done");
        app.Engine.Verifications.Should().Be(3);

        app.Time.Advance(VerificationSchedule.Interval - TimeSpan.FromHours(1));
        app.Engine.Verifications.Should().Be(3, "a day has not passed yet");
        await app.Time.AdvanceAndWaitAsync(TimeSpan.FromHours(1));
        app.Engine.Verifications.Should().Be(4, "a day later");

        await app.Time.WakeAsync(() => app.Coordinator.RequestVerification(Game), "the player opened the game");
        app.Engine.Verifications.Should().Be(5);
    }

    [Fact]
    public async Task Waits_for_the_store_to_leave_the_game_alone_before_checking_it()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed() with { StoreActivityAt = Now.AddSeconds(-5) });
        app.Engine.Add(Record());

        await app.Time.WakeAsync(() => _ = app.StartAsync(), "the check waits for the store's quiet period");
        app.Engine.Verifications.Should().Be(0);
        await app.Time.AdvanceAndWaitAsync(SafetyGate.QuietPeriod);
        app.Engine.Verifications.Should().Be(1, "the store left the game alone");
    }

    [Fact]
    public async Task A_check_that_fails_lets_the_others_run_and_waits_a_day()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed(), Installed(OtherGame));
        var failing = app.Engine.Add(Record());
        app.Engine.Add(Record(OtherGame));
        app.Engine.OnVerify = id => id == failing.Id ? throw new IOException("The drive went to sleep.") : new VerificationResult([]);

        await app.Time.WakeAsync(() => _ = app.StartAsync(), "both installs are checked");
        app.Engine.Verifications.Should().Be(2);
        app.Time.Advance(TimeSpan.FromHours(1));
        await Eventually.SettleAsync();

        app.Engine.Verifications.Should().Be(2, "a check that failed waits as long as one that worked");
        app.Coordinator.Current.Games.Should().HaveCount(2).And.NotContain(game => game.Status.State == MyGameState.NeedsRepair);
    }

    [Fact]
    public async Task Shows_what_recovery_could_not_finish()
    {
        await using var app = new CoordinatorHarness();
        var failed = new RecoveredOperation(Guid.NewGuid(), RecoveryOutcome.Failed, GameFolder(Game));
        var waiting = new RecoveredOperation(Guid.NewGuid(), RecoveryOutcome.Unavailable, GameFolder(OtherGame));
        app.Engine.Recovery = new TaskCompletionSource<IReadOnlyList<RecoveredOperation>>();
        app.Engine.Recovery.SetResult([failed, new RecoveredOperation(Guid.NewGuid(), RecoveryOutcome.RolledBack, GameFolder(Game)), waiting]);

        var state = await app.StartAsync();

        state.PendingRecoveries.Should().Equal(failed, waiting);
    }

    [Fact]
    public async Task Follows_a_moved_game_once_the_player_stops_playing()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        var moved = Installed(folder: Path.Join("Library B", "Example"));
        app.Library.Publish(moved);
        app.Library.Runs(Game, "ExampleGame");

        await app.StartAsync();
        await Eventually.HoldsAsync(() => app.RunningGames.Waits == 1, "the move waits for the game to exit");
        app.Library.Probes.Clear();
        app.RunningGames.ExitAll();

        await app.GameAsync(game => game.Job is null && game.Installs.Any(install => install.Record.InstallDirectory == moved.InstallDirectory),
            "the install follows the game");
        await Eventually.SettleAsync();
        app.Engine.Calls.Count(call => call == "adopt").Should().Be(1);
    }

    [Fact]
    public async Task Never_checks_a_game_a_job_works_on()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var record = app.Engine.Add(Record());
        await app.StartAsync();
        await Eventually.HoldsAsync(() => app.Engine.Verifications == 1, "the first check");
        app.Catalogue.PageGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repair = app.Jobs.Start(new RepairJobRequest(record));
        await app.GameAsync(game => game.Status.State == MyGameState.Busy, "the repair runs");

        app.Coordinator.RequestVerification(Game);
        await Eventually.SettleAsync();

        app.Engine.Verifications.Should().Be(1);
        app.Catalogue.PageGate.SetResult();
        await repair.Completion;
        await Eventually.HoldsAsync(() => app.Engine.Verifications == 2, "the repaired install is checked");
    }

    [Fact]
    public async Task Follows_a_game_the_store_moved_once_with_every_install_found_there()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var first = app.Engine.Add(Record());
        var second = app.Engine.Add(Record(source: Source(ReleaseOne, FileOne, 1, project: OtherProject)));
        var moved = Installed(folder: Path.Join("Library B", "Example"));
        app.Library.Publish(moved);

        await app.StartAsync();

        var state = await app.GameAsync(game => game.Job is null
            && game.Installs.All(install => install.Record.InstallDirectory == moved.InstallDirectory), "every install follows the game");
        state.Find(Game)!.Installs.Select(install => install.Record.Id).Should().BeEquivalentTo([first.Id, second.Id]);
        await Eventually.SettleAsync();
        app.Engine.Calls.Count(call => call == "adopt").Should().Be(2);
    }

    [Fact]
    public async Task Follows_a_moved_game_the_store_is_busy_with_only_once_the_store_changed_something()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        var moved = Installed(folder: Path.Join("Library B", "Example"));
        app.Library.Publish(moved);
        app.Library.Describe(moved with { State = GameInstallState.Updating, Reason = GameStateReason.StoreBusy });

        await app.StartAsync();
        await Eventually.HoldsAsync(() => app.Library.ProbeCount > 0 && !app.Jobs.IsBusy, "the move waits for the store");
        await Eventually.SettleAsync();
        app.Library.ProbeCount.Should().Be(1, "a busy store is not asked again before it changed something");

        app.Library.Probes.Clear();
        app.Library.Publish(moved);

        await app.GameAsync(game => game.Job is null && game.Installs.Any(install => install.Record.InstallDirectory == moved.InstallDirectory),
            "the install follows the game");
        app.Engine.Calls.Count(call => call == "adopt").Should().Be(1);
    }

    [Fact]
    public async Task Leaves_a_moved_game_orphaned_when_the_install_is_not_there_and_does_not_try_again()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        app.Engine.OnAdopt = (_, _) => null;
        app.Library.Publish(Installed(folder: Path.Join("Library B", "Example")));

        await app.StartAsync();
        await Eventually.HoldsAsync(() => app.Engine.Calls.Contains("adopt"), "the install is looked for");
        app.Library.Publish(Installed(folder: Path.Join("Library B", "Example")) with { BuildId = "101" });

        var state = await app.GameAsync(game => game.Job is null && game.Status.Orphan == OrphanReason.GameMoved, "the game stays orphaned");
        state.Find(Game)!.NeedsAttention.Should().BeTrue();
        await Eventually.SettleAsync();
        app.Engine.Calls.Count(call => call == "adopt").Should().Be(1);
    }

    [Fact]
    public async Task An_install_whose_originals_cannot_be_reached_is_reported_until_the_player_finds_them_back()
    {
        using var drive = new TempDirectory();
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var record = app.Engine.Add(Record(backup: new BackupFolder(BackupLocation.CustomFolder,
            Path.Join(drive.Path, "unplugged", "ExampleApp", "steam-1", "install"))));
        app.Engine.Backups[record.Id] = true;

        await app.StartAsync();

        var state = await app.GameAsync(game => game.Status.State == MyGameState.BackupsUnavailable, "the originals cannot be reached");
        state.Find(Game)!.Status.BackupDirectory.Should().Be(record.Backup.Directory);
        state.Find(Game)!.Installs.Single().BackupsUnavailable.Should().BeTrue();
        Directory.CreateDirectory(record.Backup.Directory);
        app.Coordinator.RequestVerification(Game);
        await app.GameAsync(game => game.Status.State == MyGameState.Installed, "the originals are back");
    }

    [Fact]
    public async Task A_deleted_backup_folder_has_the_files_checked_at_once_and_holds_the_install_until_the_store_brings_the_originals_back()
    {
        using var drive = new TempDirectory();
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var record = app.Engine.Add(Record(backup: new BackupFolder(BackupLocation.AppData, Path.Join(drive.Path, "backups", "steam-1", "install"))));
        app.Engine.Backups[record.Id] = true;
        Directory.CreateDirectory(record.Backup.Directory);
        ValueList<string> missing = [];
        app.Engine.OnVerify = _ => new VerificationResult([]) { MissingOriginals = missing };
        await app.StartAsync();
        await app.GameAsync(game => game.Status.State == MyGameState.Installed, "the originals are there");
        await Eventually.SettleAsync();

        Directory.Delete(record.Backup.Directory);
        missing = ["data/strings.pak"];
        app.Library.Publish(Installed());

        var state = await app.GameAsync(game => game.Status.State == MyGameState.BackupsUnavailable, "the originals are gone");
        state.Find(Game)!.Installs.Single().MissingOriginals.Should().Equal("data/strings.pak");
        state.Find(Game)!.Installs.Single().BackupsUnavailable.Should().BeFalse("the folder's drive is there");
        missing = [];
        app.Coordinator.RequestVerification(Game);
        await app.GameAsync(game => game.Status.State == MyGameState.Installed, "the store brought the originals back");
    }

    [Fact]
    public async Task A_failed_job_needs_attention_and_stays_saved_until_a_job_succeeds()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        await app.StartAsync();
        app.Downloader.Failure = new CatalogueException(CatalogueErrorReason.Offline, "No connection.");

        await app.RunJobAsync(JobsHarness.Install());

        var failed = await app.GameAsync(game => game.LastFailure is not null, "the failure shows");
        var failure = failed.Find(Game)!.LastFailure!;
        failure.Failure!.Reason.Should().Be(JobFailureReason.Offline);
        failure.PackageFileIds.Should().Equal(FileOne);
        failed.Find(Game)!.NeedsAttention.Should().BeTrue();
        await Eventually.HoldsAsync(() => app.Failures.Stored?.Failures.ContainsKey(new FailureKey(Game, null)) == true,
            "the failure is saved");

        app.Downloader.Failure = null;
        await app.RunJobAsync(JobsHarness.Install());

        await app.GameAsync(game => game.LastFailure is null && game.Installs.Count > 0, "the failure is cleared");
        await Eventually.HoldsAsync(() => app.Failures.Stored?.Failures.Count == 0, "the cleared failure is saved");
    }

    [Fact]
    public async Task A_saved_failure_shows_after_a_start_until_the_player_dismisses_it()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var failure = new FailedAttempt(JobKind.Update, JobOrigin.Automatic, Now.AddHours(-1), null) { LostPrevious = true };
        await app.Failures.SaveAsync(new FailedAttempts(new ValueDictionary<FailureKey, FailedAttempt>(
            ImmutableDictionary<FailureKey, FailedAttempt>.Empty.Add(new FailureKey(Game, null), failure))), CoordinatorHarness.Token);

        var state = await app.StartAsync();

        state.Find(Game)!.LastFailure.Should().Be(failure);
        app.Coordinator.DismissFailure(Game, null);
        await app.GameAsync(game => game.LastFailure is null, "the failure is dismissed");
    }

    [Fact]
    public async Task A_job_that_failed_on_one_install_shows_on_that_install_alone_until_the_player_dismisses_it()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var kept = app.Engine.Add(Record());
        var failing = app.Engine.Add(Record(source: Source(ReleaseOne, FileOne, 1, project: OtherProject)));
        await app.StartAsync();

        (await app.RunJobAsync(new RepairJobRequest(failing))).Failure!.Reason.Should().Be(JobFailureReason.ProjectNotFound);

        var failed = (await app.GameAsync(game => game.FindInstall(failing.Id)?.LastFailure is not null, "the failure shows")).Find(Game)!;
        failed.LastFailure.Should().BeNull();
        failed.FindInstall(kept.Id)!.LastFailure.Should().BeNull();
        app.Coordinator.DismissFailure(Game, failing.Id);
        await app.GameAsync(game => !game.NeedsAttention, "the failure is dismissed");
    }

    [Fact]
    public async Task A_game_an_automatic_job_found_running_shows_as_running_until_it_exits()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        await app.StartAsync();
        app.Library.Runs(Game, "ExampleGame");

        (await app.RunJobAsync(JobsHarness.Install(origin: JobOrigin.Automatic))).Outcome.Should().Be(JobOutcome.Deferred);

        var running = await app.GameAsync(game => game.Status.GameState == GameInstallState.Running, "the game runs");
        running.Find(Game)!.RunningProcesses.Should().Equal("ExampleGame");
        app.RunningGames.ExitAll();
        await app.GameAsync(game => game.Status.State == MyGameState.NotInstalled, "the game exited");
    }

    [Fact]
    public async Task Asks_the_next_refresh_for_an_installed_project_where_the_site_last_showed_it()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        app.Catalogue.Publish(CatalogueState.Fresh, Entry(release: Release(ReleaseOne, 1, File(FileOne)), teamSlug: "renamed-team"));

        await app.StartAsync();

        app.Coordinator.IndexRequestForRefresh().InstalledProjects.Should().Equal(Locator(teamSlug: "renamed-team"));
    }

    [Fact]
    public async Task Indexes_games_found_after_the_catalogue_refresh_from_the_saved_catalogue()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Catalogue.Publish(CatalogueState.Fresh, Entry(release: Release(ReleaseOne, 1, File(FileOne))),
            Entry(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), OtherGame));
        await app.StartAsync();
        app.Library.Publish(Installed(), Installed(OtherGame));
        await app.StateAsync(state => state.Games.Count == 2, "both games are seen");
        app.Coordinator.IndexRequestForRefresh().Games.Should().BeEquivalentTo([Game, OtherGame]);
        app.Catalogue.Rebuilds.Should().BeEmpty("the catalogue's next refresh indexes them");

        app.Library.Publish(Installed(), Installed(OtherGame), Installed(Unlisted));

        await Eventually.HoldsAsync(() => !app.Catalogue.Rebuilds.IsEmpty, "the new game is indexed");
        app.Catalogue.Rebuilds.Single().Games.Should().BeEquivalentTo([Game, OtherGame, Unlisted]);
    }

    [Fact]
    public async Task Removes_old_downloads_after_a_job_but_keeps_those_of_installs_and_of_failed_jobs()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed(), Installed(OtherGame));
        app.Catalogue.Publish(CatalogueState.Fresh, Entry(release: Release(ReleaseOne, 1, File(FileOne))),
            Entry(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), OtherGame));
        app.Catalogue.Add(Page(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), OtherGame));
        var stale = Guid.NewGuid();
        app.Downloader.Cached[stale] = true;
        await app.StartAsync();
        await app.RunJobAsync(JobsHarness.Install());
        app.Engine.NextInstalls.Enqueue((_, _, _) => throw new InstallBlockedException([new MissingFileIssue("data/strings.pak")]));

        await app.RunJobAsync(new InstallJobRequest(OtherGame, "Other Game", Locator(OtherProject)));

        await Eventually.HoldsAsync(() => !app.Downloader.Cached.ContainsKey(stale), "the old download is removed");
        app.Downloader.Cached.Keys.Should().BeEquivalentTo([FileOne, FileTwo]);
    }

    [Fact]
    public async Task Keeps_the_download_of_a_failed_job_at_every_later_prune_too()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed(), Installed(OtherGame));
        app.Catalogue.Publish(CatalogueState.Fresh, Entry(release: Release(ReleaseOne, 1, File(FileOne))),
            Entry(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), OtherGame));
        app.Catalogue.Add(Page(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), OtherGame));
        await app.StartAsync();
        app.Engine.NextInstalls.Enqueue((_, _, _) => throw new InstallBlockedException([new MissingFileIssue("data/strings.pak")]));
        await app.RunJobAsync(new InstallJobRequest(OtherGame, "Other Game", Locator(OtherProject)));
        await Eventually.HoldsAsync(() => app.Downloader.Prunes.Count == 1, "the downloads are pruned after the failed job");
        var stale = Guid.NewGuid();
        app.Downloader.Cached[stale] = true;

        await app.RunJobAsync(JobsHarness.Install());

        await Eventually.HoldsAsync(() => !app.Downloader.Cached.ContainsKey(stale), "the old download is removed");
        app.Downloader.Cached.Keys.Should().BeEquivalentTo([FileOne, FileTwo], "a retry of the failed job must not count a new download");
    }

    [Fact]
    public async Task Keeps_the_files_custom_steps_made_for_installs_and_drops_others_a_week_after_their_last_use()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var installed = await app.KeepResultAsync("installed film");
        var stranger = await app.KeepResultAsync("film of a job that failed");
        app.Library.Publish(Installed(), Installed(OtherGame));
        app.Engine.Add(Record(OtherGame) with { StepResults = [installed.Sha256] });
        app.Time.Advance(TimeSpan.FromDays(8));
        await app.StartAsync();

        await app.RunJobAsync(JobsHarness.Install());

        await Eventually.HoldsAsync(() => !app.Results.Has(stranger), "the old file is removed");
        app.Results.Has(installed).Should().BeTrue();
    }

    [Fact]
    public async Task Keeps_the_download_of_every_package_of_an_install_by_the_download_it_came_from()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var otherFile = Guid.NewGuid();
        app.Engine.Add(Record() with
        {
            Parts =
            [
                new InstalledPart(new InstalledPackage(PackageKind.Zip, "base.zip"), ReleaseFileId: FileOne.ToString("D")),
                new InstalledPart(new InstalledPackage(PackageKind.Manifest, "voices.examplemod"), "voices", "Voices",
                    VoiceFile.ToString("D"), FileTwo.ToString("D")),
            ],
        });
        app.Library.Publish(Installed(), Installed(OtherGame));
        app.Catalogue.Add(Page(OtherProject, Release(ReleaseTwo, 1, File(otherFile)), OtherGame));
        foreach (var file in new[] { FileOne, FileTwo, VoiceFile })
        {
            app.Downloader.Cached[file] = true;
        }

        await app.StartAsync();
        await app.RunJobAsync(new InstallJobRequest(OtherGame, "Other Game", Locator(OtherProject)));

        await Eventually.HoldsAsync(() => !app.Downloader.Cached.ContainsKey(VoiceFile), "a copy's own file, never downloaded, goes");
        app.Downloader.Cached.Keys.Should().BeEquivalentTo([FileOne, FileTwo, otherFile]);
    }

    [Fact]
    public async Task Forgets_an_install_once_its_folder_is_gone_for_good_and_says_so_once()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        app.Library.Publish(Installed(OtherGame));
        await app.StartAsync();

        await Eventually.HoldsAsync(() => app.Engine.Calls.Contains("forget if gone"), "the install's folder is looked for");
        await Eventually.SettleAsync();
        app.Coordinator.Current.Find(Game)!.Status.Orphan.Should().Be(OrphanReason.GameNotDetected, "its folder is still there");
        app.Engine.Calls.Count(call => call == "forget if gone").Should().Be(1, "it is looked for again only after a change");

        app.Engine.Forgetting = ForgetOutcome.ForgottenKeepingBackups;
        app.Library.Publish(Installed(OtherGame));

        (await app.NoticeAsync()).Should().BeEquivalentTo(new
        {
            Kind = NoticeKind.Forgotten,
            Game = (GameKey?)Game,
            ProjectName = (string?)null,
            KeptBackups = true,
        });
        await app.StateAsync(state => state.Find(Game) is null, "the game leaves the list");
        app.Library.Publish(Installed(OtherGame));
        await Eventually.SettleAsync();
        app.Coordinator.Notices.TryRead(out _).Should().BeFalse();
    }

    [Fact]
    public async Task Forgets_the_installs_of_a_gone_game_together_and_names_each_project()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        app.Engine.Add(Record(source: Source(ReleaseOne, FileOne, 1, project: OtherProject) with { ProjectName = "Other Project" }));
        app.Engine.Forgetting = ForgetOutcome.Forgotten;
        app.Library.Publish(Installed(OtherGame));

        await app.StartAsync();

        new[] { await app.NoticeAsync(), await app.NoticeAsync() }.Select(notice => (notice.Kind, notice.ProjectName))
            .Should().BeEquivalentTo([(NoticeKind.Forgotten, "Example Project"), (NoticeKind.Forgotten, "Other Project")]);
        await app.StateAsync(state => state.Find(Game) is null, "the game leaves the list");
    }

    [Fact]
    public async Task Forgets_the_install_of_a_hidden_game_without_a_word()
    {
        await using var app = new CoordinatorHarness(AppSettings.Default.WithGame(Game, preferences => preferences with { IsHidden = true }))
            .WithGameAndProject();
        app.Engine.Add(Record());
        app.Engine.Forgetting = ForgetOutcome.ForgottenKeepingBackups;
        app.Library.Publish(Installed(OtherGame));

        await app.StartAsync();

        await app.StateAsync(state => state.Find(Game) is null, "the install is forgotten");
        await Eventually.SettleAsync();
        app.Coordinator.Notices.TryRead(out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("cached")]
    [InlineData("incomplete")]
    [InlineData("offline library")]
    public async Task Never_forgets_an_install_on_a_partial_look_at_the_store(string look)
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        app.Engine.Forgetting = ForgetOutcome.Forgotten;
        var library = new LibraryLocation("library-1", "steam-library", "library", LibraryState.Online);
        var steam = new StoreStatus(StoreId.Steam, IsPresent: true, ScanFailed: false, IsComplete: look != "incomplete",
            [look == "offline library" ? library with { State = LibraryState.Offline } : library]);
        app.Library.Publish([], cached: look == "cached", steam);
        await app.StartAsync();
        await Eventually.SettleAsync();

        app.Engine.Calls.Should().NotContain("forget if gone");
        app.Library.Publish();
        await app.StateAsync(state => state.Find(Game) is null, "a full look lets the install go");
    }

    [Fact]
    public async Task Forgets_an_install_only_once_no_job_works_on_its_game()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var record = app.Engine.Add(Record());
        app.Engine.Forgetting = ForgetOutcome.Forgotten;
        var uninstalling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Engine.OnUninstall = async (_, token) =>
        {
            await uninstalling.Task.WaitAsync(token);
            throw new InstallBlockedException([new BackupFolderUnavailableIssue("backups")]);
        };
        await app.StartAsync();
        app.Jobs.Start(new UninstallJobRequest(record));
        await Eventually.HoldsAsync(() => app.Engine.Calls.Contains("uninstall"), "the uninstall runs");

        app.Library.Publish();
        await Eventually.SettleAsync();

        app.Engine.Calls.Should().NotContain("forget if gone");
        uninstalling.SetResult();
        await app.StateAsync(state => state.Find(Game) is null, "the install is forgotten once the job is done");
    }

    [Fact]
    public async Task Forgets_what_a_moved_game_left_behind_only_once_its_new_folder_was_looked_through_in_vain()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Engine.Add(Record());
        app.Engine.Forgetting = ForgetOutcome.Forgotten;
        app.Engine.OnAdopt = (_, _) => throw new IOException("The new folder could not be read.");
        app.Library.Publish(Installed(folder: Path.Join("Library B", "Example")));

        await app.StartAsync();
        await app.GameAsync(game => game.Job is null && app.Engine.Calls.Contains("adopt"), "the install is looked for");
        await Eventually.SettleAsync();
        app.Engine.Calls.Should().NotContain("forget if gone", "a look that failed proves nothing");

        app.Engine.OnAdopt = (_, _) => null;
        app.Library.Publish(Installed(folder: Path.Join("Library C", "Example")));

        (await app.NoticeAsync()).Kind.Should().Be(NoticeKind.Forgotten);
        await app.GameAsync(game => game.Installs.Count == 0 && game.Status.State == MyGameState.NotInstalled, "the game is offered afresh");
    }

    [Fact]
    public async Task An_uninstall_that_kept_or_doubted_files_the_software_changed_advises_the_store_s_check_once()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var record = app.Engine.Add(Record());
        LeaveFiles(app, new KeptFile("tool/list.dat", KeptReason.OriginalUnknown), new KeptFile("data/strings.pak", KeptReason.ChangedSinceInstall),
            new KeptFile("tool/state.dat", KeptReason.GameUpdatedSinceInstall));
        await app.StartAsync();

        await app.RunJobAsync(new UninstallJobRequest(record));

        (await app.NoticeAsync()).Should().BeEquivalentTo(new
        {
            Kind = NoticeKind.StoreCheckAdvised,
            Game = (GameKey?)Game,
            GameName = record.GameName,
            ProjectName = (string?)null,
            Kept = (KeptReason?)KeptReason.GameUpdatedSinceInstall,
        });
        await Eventually.SettleAsync();
        app.Coordinator.Notices.TryRead(out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("a file changed after the install")]
    [InlineData("a test install")]
    [InlineData("a hidden game")]
    public async Task An_uninstall_advises_no_store_check_for(string what)
    {
        var settings = what == "a hidden game" ? AppSettings.Default.WithGame(Game, preferences => preferences with { IsHidden = true }) : null;
        await using var app = new CoordinatorHarness(settings).WithGameAndProject();
        var record = app.Engine.Add(Record() with { IsTest = what == "a test install" });
        LeaveFiles(app, new KeptFile("data/strings.pak", what == "a file changed after the install"
            ? KeptReason.ChangedSinceInstall
            : KeptReason.GameUpdatedSinceInstall));
        await app.StartAsync();

        await app.RunJobAsync(new UninstallJobRequest(record));

        await Eventually.SettleAsync();
        app.Coordinator.Notices.TryRead(out _).Should().BeFalse("a changed file is the store's own, and a test or a hidden game is told elsewhere");
    }

    [Fact]
    public async Task Moves_the_backups_of_every_install_when_the_player_picks_another_place()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed(), Installed(OtherGame));
        app.Engine.Add(Record());
        app.Engine.Add(Record(source: Source(ReleaseOne, FileOne, 1, project: OtherProject)));
        app.Engine.Add(Record(OtherGame));
        await app.StartAsync();
        await app.StateAsync(state => state.Games.Sum(game => game.Installs.Count) == 3, "every install is listed");

        app.Coordinator.MoveBackups(new BackupChoice(BackupLocation.AppData));

        await app.StateAsync(state => state.Jobs.Count == 0
            && state.Games.SelectMany(game => game.Installs).All(install => install.Record.Backup.Location == BackupLocation.AppData),
            "every install's backups moved, one job at a time on each game");
    }

    [Fact]
    public async Task Moves_only_the_backups_that_are_not_in_the_new_place_yet_and_can_be_reached()
    {
        using var drive = new TempDirectory();
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed(), Installed(OtherGame));
        var there = app.Engine.Add(Record(backup: new BackupFolder(BackupLocation.CustomFolder,
            Path.Join(drive.Path, "ExampleApp", "steam-1", "there"))));
        var elsewhere = app.Engine.Add(Record(source: Source(ReleaseOne, FileOne, 1, project: OtherProject)));
        var gone = app.Engine.Add(Record(OtherGame, backup: new BackupFolder(BackupLocation.CustomFolder,
            Path.Join(drive.Path, "unplugged", "ExampleApp", "steam-2", "gone"))));
        app.Engine.Backups[gone.Id] = true;
        await app.StartAsync();
        await app.StateAsync(state => state.Find(OtherGame)?.Installs.SingleOrDefault()?.Status.State == MyGameState.BackupsUnavailable,
            "the originals of one install cannot be reached");

        app.Coordinator.MoveBackups(new BackupChoice(BackupLocation.CustomFolder, drive.Path));

        await app.StateAsync(state => state.Jobs.Count == 0 && state.PendingBackupMoves == 0
            && state.Find(Game)!.Installs.All(install => install.Record.Backup.Location == BackupLocation.CustomFolder),
            "the install outside the folder moved into it");
        await Eventually.SettleAsync();
        app.Engine.Calls.Count(call => call == "move backups").Should().Be(1,
            "an install already in the folder is not moved again, and one whose originals cannot be reached would only fail");
        app.Engine.Records[there.Id].Backup.Should().Be(there.Backup);
        app.Engine.Records[gone.Id].Backup.Should().Be(gone.Backup);
        app.Engine.Records[elsewhere.Id].Backup.Location.Should().Be(BackupLocation.CustomFolder);
    }

    [Fact]
    public async Task Moves_the_backups_of_the_release_an_update_running_meanwhile_installs_in_the_old_place()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var record = app.Engine.Add(Record());
        await app.StartAsync();
        app.PublishReleaseTwo();
        var installing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Engine.NextInstalls.Enqueue(async (request, _, token) =>
        {
            installing.SetResult();
            await gate.Task.WaitAsync(token);
            return await app.Engine.InstallNowAsync(request);
        });
        var update = app.Jobs.Start(new UpdateJobRequest(record));
        await installing.Task.WaitAsync(TimeSpan.FromSeconds(10), CoordinatorHarness.Token);

        app.Coordinator.MoveBackups(new BackupChoice(BackupLocation.AppData));
        await app.StateAsync(state => state.PendingBackupMoves == 1, "the game's move waits for the update");
        gate.SetResult();

        (await update.Completion).Outcome.Should().Be(JobOutcome.Succeeded);
        await app.StateAsync(state => state.Jobs.Count == 0 && state.PendingBackupMoves == 0
            && state.Find(Game)?.Installs.SingleOrDefault()?.Record.Backup.Location == BackupLocation.AppData,
            "the new release's backups follow the old one's to the new place");
        app.Engine.Calls.Count(call => call == "move backups").Should().Be(1);
    }

    [Fact]
    public async Task Stopping_the_moves_lets_the_running_one_finish_and_starts_no_other()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed());
        app.Engine.Add(Record());
        app.Engine.Add(Record(source: Source(ReleaseOne, FileOne, 1, project: OtherProject)));
        app.Engine.MoveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await app.StartAsync();
        await app.StateAsync(state => state.Games.Sum(game => game.Installs.Count) == 2, "both installs are listed");

        app.Coordinator.MoveBackups(new BackupChoice(BackupLocation.AppData));
        await app.StateAsync(state => state.Jobs.Any(job => job.Kind == JobKind.MoveBackups) && state.PendingBackupMoves == 0,
            "one install moves while the other waits for the game, which counts among the jobs and not again as waiting");
        app.Coordinator.StopMovingBackups();
        app.Engine.MoveGate.SetResult();

        await app.StateAsync(state => state.Jobs.Count == 0 && state.Games.SelectMany(game => game.Installs)
            .Count(install => install.Record.Backup.Location == BackupLocation.AppData) == 1, "the running move finishes");
        await Eventually.SettleAsync();
        app.Engine.Calls.Count(call => call == "move backups").Should().Be(1, "no other move starts");
    }

    [Fact]
    public async Task Uninstalls_every_install_one_job_at_a_time_on_each_game_but_one_whose_originals_were_deleted()
    {
        using var drive = new TempDirectory();
        await using var app = new CoordinatorHarness().WithGameAndProject();
        app.Library.Publish(Installed(), Installed(OtherGame));
        app.Engine.Add(Record());
        app.Engine.Add(Record(source: Source(ReleaseOne, FileOne, 1, project: OtherProject)));
        var gone = app.Engine.Add(Record(OtherGame, backup: new BackupFolder(BackupLocation.AppData, Path.Join(drive.Path, "backups", "steam-2", "gone"))));
        app.Engine.Backups[gone.Id] = true;
        app.Engine.OnVerify = id => new VerificationResult([]) { MissingOriginals = id == gone.Id ? ["data/strings.pak"] : [] };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uninstalls = 0;
        app.Engine.OnUninstall = async (record, token) =>
        {
            await gate.Task.WaitAsync(token);
            if (Interlocked.Increment(ref uninstalls) == 1)
            {
                throw new IOException("A file is in use.");
            }

            app.Engine.Records.TryRemove(record, out _);
            return new UninstallResult([]);
        };
        await app.StartAsync();
        await app.StateAsync(state => state.Find(OtherGame)?.Installs.SingleOrDefault()?.Status.State == MyGameState.BackupsUnavailable,
            "the originals of one install were deleted");

        app.Coordinator.UninstallEverything();
        await app.StateAsync(state => state.Jobs.Any(job => job.Kind == JobKind.Uninstall) && state.PendingUninstalls == 0,
            "one install is uninstalled while the other waits for the game, which counts among the jobs and not again as waiting");
        app.Coordinator.UninstallEverything();
        gate.SetResult();

        await app.StateAsync(state => state.Jobs.Count == 0 && state.Find(Game)?.Installs.Count == 1,
            "the game's other install is uninstalled after the one that failed");
        await Eventually.SettleAsync();
        app.Engine.Records.Should().HaveCount(2).And.ContainKey(gone.Id);
        app.Engine.Calls.Count(call => call == "uninstall").Should().Be(2,
            "an uninstall that runs when the player asks again is not tried again once it fails, and originals that cannot be "
            + "reached could not be put back");
    }

    [Theory]
    [InlineData("an update")]
    [InlineData("an update that fails and puts the release back")]
    [InlineData("another project taking its place")]
    public async Task Uninstalls_what_a_job_running_when_the_player_asks_leaves_in_the_place_of_an_install(string job)
    {
        await using var app = new CoordinatorHarness(policy: new OneProjectPolicy()).WithGameAndProject();
        var record = app.Engine.Add(Record());
        app.Downloader.Cached[FileOne] = true;
        await app.StartAsync();
        JobRequest request = new UpdateJobRequest(record);
        if (job == "another project taking its place")
        {
            app.Catalogue.Add(Page(OtherProject, Release(ReleaseTwo, 1, File(FileTwo)), teamSlug: "paper-team"));
            request = new InstallJobRequest(Game, "Example Game", Locator(OtherProject, "paper-team"));
        }
        else
        {
            app.PublishReleaseTwo();
        }

        if (job == "an update that fails and puts the release back")
        {
            app.Engine.NextInstalls.Enqueue((_, _, _) => throw new IOException("A file is in use."));
        }

        app.Downloader.Gates[FileTwo] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = app.Jobs.Start(request);
        await Eventually.HoldsAsync(() => app.Downloader.Downloads.Contains(FileTwo), "the job downloads");

        app.Coordinator.UninstallEverything();
        await app.StateAsync(state => state.PendingUninstalls == 1, "the game's uninstall waits for the job");
        app.Downloader.Gates[FileTwo].SetResult();

        (await running.Completion).Installed.Should().NotBeNull("the job leaves an install of its own in the place of the one asked for");
        await app.StateAsync(state => state.Jobs.Count == 0 && state.PendingUninstalls == 0 && state.Find(Game) is { Installs.Count: 0 },
            "the install the job left is uninstalled");
        app.Engine.Records.Should().BeEmpty();
        app.Engine.Calls.Count(call => call == "uninstall").Should().Be(2, "the job's own uninstall and then the one the player asked for");
    }

    [Fact]
    public async Task A_slow_reader_gets_the_latest_state_without_the_ones_in_between()
    {
        await using var app = new CoordinatorHarness().WithGameAndProject();
        var first = await app.StartAsync();

        app.Library.Publish(Installed(build: "101"));
        app.Library.Publish(Installed(build: "102"));
        var shown = await app.StateAsync(state => state.Find(Game)?.Game?.BuildId == "102", "the last build shows");

        var latest = app.Coordinator.WaitForChangeAsync(first.Version, CoordinatorHarness.Token);

        latest.IsCompletedSuccessfully.Should().BeTrue();
        (await latest).Version.Should().BeGreaterThanOrEqualTo(shown.Version);
    }

    private static void LeaveFiles(CoordinatorHarness app, params KeptFile[] kept) =>
        app.Engine.OnUninstall = (id, token) =>
        {
            app.Engine.Records.TryRemove(id, out _);
            return Task.FromResult(new UninstallResult([.. kept]));
        };
}
