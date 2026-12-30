using JustModIt.Manager.Agent.Notifications;
using JustModIt.Manager.Agent.Tray;
using JustModIt.Manager.Core.Automation;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.State;
using JustModIt.Manager.Protocol.Views;

namespace JustModIt.Manager.Agent.Tests.Tray;

public sealed class TrayContentTests
{
    private static readonly GameKey Game = new(StoreId.Steam, "1000");

    private static readonly AppStateView Loaded = new() { IsLoaded = true };

    [Fact]
    public void Says_it_is_starting_until_the_local_data_is_read() =>
        TrayContent.Status(new AppStateView()).Should().Be("Starting…");

    [Fact]
    public void An_idle_app_is_up_to_date_unless_a_visible_game_needs_attention()
    {
        TrayContent.Status(Loaded).Should().Be("Everything is up to date");
        TrayContent.Status(Loaded with { Games = [Attention(hidden: true)] }).Should().Be("Everything is up to date");
        TrayContent.Status(Loaded with { Games = [Attention(), Attention()] }).Should().Be("2 games need attention");
    }

    [Theory]
    [InlineData(JobKind.Install, "Installing for Example Game…")]
    [InlineData(JobKind.TestInstall, "Installing for Example Game…")]
    [InlineData(JobKind.Update, "Updating for Example Game…")]
    [InlineData(JobKind.Repair, "Repairing for Example Game…")]
    [InlineData(JobKind.Uninstall, "Uninstalling from Example Game…")]
    [InlineData(JobKind.MoveBackups, "Moving the backups of Example Game…")]
    [InlineData(JobKind.FollowMove, "Following Example Game to its new folder…")]
    public void One_job_is_named_with_its_game(JobKind kind, string status) =>
        TrayContent.Status(Loaded with { Jobs = [Job(kind)] }).Should().Be(status);

    [Fact]
    public void A_job_waiting_for_the_game_asks_to_close_it() =>
        TrayContent.Status(Loaded with { Jobs = [Job(JobKind.Update) with { Stage = JobStage.Waiting, WaitReason = JobWaitReason.GameRunning }] })
            .Should().Be("Waiting for Example Game to close…");

    [Fact]
    public void A_job_that_makes_files_says_so() =>
        TrayContent.Status(Loaded with { Jobs = [Job(JobKind.Install) with { Stage = JobStage.Preparing, Step = new StepProgress("intro.mp4", 2, 4) }] })
            .Should().Be("Making files for Example Game…");

    [Fact]
    public void Jobs_come_before_checks_and_a_pending_exit_before_jobs()
    {
        var busy = Loaded with
        {
            Jobs = [Job(JobKind.Install), Job(JobKind.Update)],
            Activity = new ActivityView { IsChecking = true },
            Catalogue = new CatalogueView { State = CatalogueState.Refreshing },
        };

        TrayContent.Status(busy).Should().Be("2 jobs in progress");
        TrayContent.Status(busy with { Jobs = [] }).Should().Be("Checking games…");
        TrayContent.Status(busy with { Activity = new ActivityView { IsExitPending = true } }).Should().Be("Exits once the running jobs are done");
    }

    [Fact]
    public void The_tooltip_names_the_app_and_what_it_does() =>
        TrayContent.Tooltip(Loaded, "Example App").Should().Be("Example App – Everything is up to date");

    [Fact]
    public void The_menu_opens_the_app_shows_the_status_checks_and_exits()
    {
        var menu = TrayContent.Menu(Loaded, "Example App");

        menu.Select(item => (item.Command, item.Text, item.IsEnabled, item.IsDefault)).Should().Equal(
            (TrayCommands.Open, "Open Example App", true, true),
            (TrayCommands.Status, "Everything is up to date", false, false),
            ("", "", true, false),
            (TrayCommands.CheckNow, "Check now", true, false),
            ("", "", true, false),
            (TrayCommands.Exit, "Exit", true, false));
    }

    [Fact]
    public void While_jobs_run_the_menu_offers_to_exit_after_them_or_now_and_a_waiting_exit_can_only_be_cut_short()
    {
        var busy = Loaded with { Jobs = [Job(JobKind.Install)] };

        Exits(busy).Should().Equal((TrayCommands.Exit, "Exit after the jobs finish"), (TrayCommands.ExitNow, "Exit now"));
        Exits(busy with { Activity = new ActivityView { IsExitPending = true } }).Should().Equal((TrayCommands.ExitNow, "Exit now"));
    }

    [Theory]
    [InlineData(NoticeKind.Installed, "Installed for Example Game", "The project is ready. Have fun!")]
    [InlineData(NoticeKind.Repaired, "Installed again for Example Game", "The store changed the game's files, so the project was installed again.")]
    [InlineData(NoticeKind.PreviousReleaseLost, "The update for Example Game failed",
        "The previous release could not be put back, so the game has its original files. The project can be installed again.")]
    [InlineData(NoticeKind.RepairNeeded, "Repair needed for Example Game",
        "The store changed the game's files, so the project needs to be installed again.")]
    [InlineData(NoticeKind.ChoiceNeeded, "Several projects for Example Game",
        "Different teams made them, so one of them needs to be chosen.")]
    public void Notices_are_told_in_the_apps_words(NoticeKind kind, string title, string message) =>
        NoticeTexts.For(new AutomationNotice(kind) { Game = Game, GameName = "Example Game" }).Should().Be((title, message));

    [Fact]
    public void An_automatic_install_of_a_package_made_for_another_build_says_so_after_the_fact() =>
        NoticeTexts.For(new AutomationNotice(NoticeKind.Repaired)
        {
            Game = Game,
            GameName = "Example Game",
            Unconfirmed = UnconfirmedVersion.OtherBuild,
        }).Message.Should().Be("The store changed the game's files, so the project was installed again.\n"
            + "The package was made for another build of the game.");

    [Theory]
    [InlineData(NoticeKind.UpdateAvailable, null, "Update for Example Project (Example Game)", "A new release is ready to install.")]
    [InlineData(NoticeKind.Repaired, null, "Installed Example Project again (Example Game)",
        "The store changed the game's files, so the project was installed again.")]
    [InlineData(NoticeKind.Failed, JobKind.Update, "Could not update Example Project (Example Game)", "Open the app to see what went wrong.")]
    [InlineData(NoticeKind.PreviousReleaseLost, JobKind.Update, "The update of Example Project (Example Game) failed",
        "The previous release could not be put back, so the files it had changed are original again. The project can be installed again.")]
    [InlineData(NoticeKind.Forgotten, null, "Example Project (Example Game) is no longer installed",
        "The game's folder is gone, so the project installed in it was removed from the list.")]
    public void A_notice_about_one_of_several_installs_on_a_game_names_its_project(NoticeKind kind, JobKind? job, string title,
        string message) =>
        NoticeTexts.For(new AutomationNotice(kind) { Game = Game, GameName = "Example Game", ProjectName = "Example Project", Job = job })
            .Should().Be((title, message));

    [Theory]
    [InlineData(KeptReason.GameUpdatedSinceInstall, null, "The files of Example Game need a check",
        "The game was updated while the project was installed, so files its software changed stay as they are; copies of their originals are "
        + "kept. Checking the game's files in its store brings the game's own back.")]
    [InlineData(KeptReason.OriginalUnknown, null, "The files of Example Game need a check",
        "Files the project's software changed are as they were before it was installed, but had been changed already then. Checking the "
        + "game's files in its store brings the game's own back.")]
    [InlineData(KeptReason.BackupDamaged, "Example Project", "The files of Example Game need a check after Example Project",
        "Some files stay as the project left them, since copies of their originals are missing or damaged. Checking the game's files in its "
        + "store brings the game's own back.")]
    public void A_store_check_is_advised_by_the_most_pressing_reason(KeptReason reason, string? project, string title, string message) =>
        NoticeTexts.For(new AutomationNotice(NoticeKind.StoreCheckAdvised) { Game = Game, GameName = "Example Game", ProjectName = project, Kept = reason })
            .Should().Be((title, message));

    [Fact]
    public void An_available_project_names_its_team_unless_the_game_speaks_the_language_already()
    {
        var notice = new AutomationNotice(NoticeKind.Available) { Game = Game, GameName = "Example Game", TeamName = "Lantern Team" };

        NoticeTexts.For(notice).Should().Be(("New for Example Game", "Lantern Team's project for it can be installed."));
        NoticeTexts.For(notice with { TeamName = null }).Message.Should().Be("A project for it can be installed.");
        NoticeTexts.For(notice with { OffersTargetLanguage = true }).Message
            .Should().Be("The game is officially in this language, but a project can be installed too.");
        NoticeTexts.For(new AutomationNotice(NoticeKind.AvailableSummary) { Games = [Game, Game] })
            .Should().Be(("New for games on this computer", "2 games have a project to install."));
    }

    [Fact]
    public void Achievement_texts_that_came_on_by_themselves_name_their_games_and_whether_Steam_has_to_restart()
    {
        GameKey second = new(StoreId.Steam, "2000"), third = new(StoreId.Steam, "3000");
        var one = new AutomationNotice(NoticeKind.AchievementTexts) { Game = Game, GameName = "Example Game", Games = [Game], GameNames = ["Example Game"] };

        NoticeTexts.For(one).Should().Be(("Achievement translation: Example Game", "Turned on automatically; the game's page can turn it off."));
        NoticeTexts.For(one with { SteamRestartNeeded = true }).Message.Should().Be("It shows in Steam once Steam restarts.");
        NoticeTexts.For(new AutomationNotice(NoticeKind.AchievementTexts)
            {
                Games = [Game, second, third],
                GameNames = ["Example Game", "Second Game", "Third Game"],
                SteamRestartNeeded = true,
            })
            .Should().Be(("Achievement translation for 3 games", "Example Game, Second Game and 1 other game. They show once Steam restarts."));
        NoticeTexts.For(new AutomationNotice(NoticeKind.AchievementTexts) { Games = [Game, second], GameNames = ["Example Game", "Second Game"] })
            .Message.Should().Be("Example Game and Second Game.");
    }

    [Fact]
    public void A_summary_tells_projects_updates_and_repairs_apart()
    {
        GameKey updated = new(StoreId.Steam, "2000"), broken = new(StoreId.Gog, "3000");
        var notice = new AutomationNotice(NoticeKind.AvailableSummary) { Games = [Game, updated, broken], Updates = [updated], Repairs = [broken] };

        NoticeTexts.For(notice).Message.Should().Be("1 game has a project to install. 1 game has an update ready to install. "
            + "1 game needs its project installed again.");
        NoticeTexts.For(notice with { Games = [updated, broken] }).Message.Should().Be("1 game has an update ready to install. "
            + "1 game needs its project installed again.");
        NoticeTexts.For(notice with { Games = [Game, broken], Updates = [broken] }).Message.Should().Be("1 game has a project to install. "
            + "1 game has an update ready to install. 1 game needs its project installed again.",
            "one install on a game may have an update while another needs a repair");
    }

    [Fact]
    public void A_forgotten_install_says_whether_its_originals_are_kept()
    {
        var notice = new AutomationNotice(NoticeKind.Forgotten) { Game = Game, GameName = "Example Game" };

        NoticeTexts.For(notice).Should().Be(("Example Game is no longer installed",
            "The game's folder is gone, so the project installed in it was removed from the list."));
        NoticeTexts.For(notice with { KeptBackups = true }).Message.Should().EndWith(
            "The backed-up original files are kept and can be removed in the settings.");
    }

    [Theory]
    [InlineData(JobKind.Install, "Could not install for Example Game")]
    [InlineData(JobKind.Update, "Could not update for Example Game")]
    [InlineData(JobKind.Uninstall, "Could not uninstall from Example Game")]
    [InlineData(JobKind.MoveBackups, "Something went wrong with Example Game")]
    public void A_failure_names_what_failed(JobKind job, string title) =>
        NoticeTexts.For(new AutomationNotice(NoticeKind.Failed) { Game = Game, GameName = "Example Game", Job = job })
            .Should().Be((title, "Open the app to see what went wrong."));

    [Fact]
    public void A_failure_says_when_the_release_is_no_longer_available()
    {
        var notice = new AutomationNotice(NoticeKind.Failed)
        {
            Game = Game,
            GameName = "Example Game",
            Job = JobKind.Update,
            Failure = new JobFailure(JobFailureReason.ReleaseUnavailable),
        };

        NoticeTexts.For(notice).Message.Should().Be("The release is no longer available for download, so nothing was changed.");
    }

    [Fact]
    public void An_update_names_the_version_when_the_team_named_the_release()
    {
        var notice = new AutomationNotice(NoticeKind.Updated) { Game = Game, GameName = "Example Game", ReleaseLabel = "v2" };

        NoticeTexts.For(notice).Message.Should().Be("Version 2 is installed.");
        NoticeTexts.For(notice with { ReleaseLabel = "Final cut" }).Message.Should().Be("Version Final cut is installed.");
        NoticeTexts.For(notice with { ReleaseLabel = "Version" }).Message.Should().Be("The newest release is installed.");
        NoticeTexts.For(notice with { ReleaseLabel = null }).Message.Should().Be("The newest release is installed.");
        NoticeTexts.For(notice with { Kind = NoticeKind.UpdateAvailable }).Should().Be(("Update for Example Game",
            "Version 2 is ready to install."));
        NoticeTexts.For(notice with { Kind = NoticeKind.UpdateAvailable, ReleaseLabel = null }).Message
            .Should().Be("A new release is ready to install.");
    }

    private static IEnumerable<(string Command, string Text)> Exits(AppStateView state) =>
        TrayContent.Menu(state, "Example App").Where(item => item.Command is TrayCommands.Exit or TrayCommands.ExitNow)
            .Select(item => (item.Command, item.Text));

    private static GameView Attention(bool hidden = false) => new()
    {
        Key = Game,
        Name = "Example Game",
        Status = new GameStatusView(MyGameState.NeedsRepair),
        NeedsAttention = true,
        IsHidden = hidden,
    };

    private static JobView Job(JobKind kind) => new()
    {
        Id = Guid.NewGuid(),
        Game = Game,
        GameName = "Example Game",
        Kind = kind,
        Origin = JobOrigin.User,
        Stage = JobStage.Installing,
    };
}
