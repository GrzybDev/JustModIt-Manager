using JustModIt.Manager.Agent.Lifetime;
using JustModIt.Manager.Agent.Tests.TestSupport;
using JustModIt.Manager.Agent.Tray;
using JustModIt.Manager.Agent.Ui;
using JustModIt.Manager.Agent.Updates;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Settings;
using JustModIt.Manager.Protocol.Activation;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Protocol.Transport;
using JustModIt.Manager.Protocol.Views;
using Microsoft.Extensions.DependencyInjection;

namespace JustModIt.Manager.Agent.Tests.Updates;

public sealed class UpdateServiceTests : IAsyncDisposable
{
    private const string ReleaseNotes = "## What's new\n\n- The settings show the app's data.";

    private static readonly UpdateSchedule Soon = new(_ => TimeSpan.FromMilliseconds(10), TimeSpan.FromHours(4), TimeSpan.FromHours(1));

    private readonly FakeUpdater _updater;
    private readonly AgentHarness _agent;

    public UpdateServiceTests()
    {
        _updater = new FakeUpdater();
        _agent = Harness(_updater, Soon);
    }

    private static TimeSpan Timeout => TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_copy_that_cannot_update_itself_never_looks()
    {
        await using var agent = Harness(new FakeUpdater { IsSupported = false }, Soon);
        agent.Start();
        var window = await agent.ConnectWindowAsync();

        (await window.StateAsync(state => state.IsLoaded)).Update.State.Should().Be(AppUpdateState.Unavailable);
    }

    [Fact]
    public async Task The_newest_version_needs_nothing()
    {
        _agent.Start();
        var window = await _agent.ConnectWindowAsync();

        var state = await window.StateAsync(state => state.Update.State == AppUpdateState.UpToDate);

        state.Update.CheckedAt.Should().NotBeNull();
        _updater.Applied.Task.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task An_update_is_applied_quietly_when_no_window_is_open_and_the_app_comes_back_in_the_tray()
    {
        _updater.Newest = "1.1.0";
        _agent.Start();

        (await _updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should().Equal("--background");
        await _agent.Run.WaitAsync(Timeout, AgentHarness.Token);
    }

    [Fact]
    public async Task An_update_waits_for_the_window_to_close_which_gets_the_notes_it_carries()
    {
        var updater = new FakeUpdater { Newest = "1.1.0", Notes = ReleaseNotes };
        await using var agent = Harness(updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan });
        agent.Start();
        var window = await agent.ConnectWindowAsync();
        await window.RequestAsync(new CheckNow());

        var ready = await window.StateAsync(state => state.Update.State == AppUpdateState.Ready);

        ready.Update.Should().Match<AppUpdateView>(update => update.Version == "1.1.0" && update.ReleaseNotes == ReleaseNotes);
        await Eventually.HoldsAsync(() => agent.Tray.Menu.Any(item => item.Command == TrayCommands.RestartToUpdate));
        await Task.Delay(200, AgentHarness.Token);
        updater.Applied.Task.IsCompleted.Should().BeFalse();

        await window.Connection.DisposeAsync();
        (await updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should().Equal("--background");
    }

    [Fact]
    public async Task A_waiting_update_tells_what_the_release_says_now_rather_than_the_notes_it_was_packed_with()
    {
        var updater = new FakeUpdater { Newest = "1.1.0", Notes = "- A commit", FeedNotes = "## First text" };
        await using var agent = Harness(updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan });
        agent.Start();
        var window = await agent.ConnectWindowAsync();

        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update is { State: AppUpdateState.Ready, ReleaseNotes: "## First text" });
        updater.FeedNotes = ReleaseNotes;
        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update is { State: AppUpdateState.Ready, ReleaseNotes: ReleaseNotes });
        updater.FeedNotes = null;
        await window.RequestAsync(new CheckNow());

        (await agent.ServiceAsync<AgentStatus>()).Update.Should().Match<AppUpdateView>(update => update.State == AppUpdateState.Ready && update.ReleaseNotes == ReleaseNotes);
        updater.Checks.Should().Be(1, "a downloaded update is not looked for again");
    }

    [Fact]
    public async Task An_announced_update_keeps_the_release_s_text_at_checks_that_cannot_read_it()
    {
        var updater = new FakeUpdater { Newest = "1.1.0", Notes = "- A commit", FeedNotes = ReleaseNotes };
        await using var agent = Harness(updater, Soon with { Interval = TimeSpan.FromMilliseconds(20) });
        await agent.SaveSettingsAsync(AppSettings.Default with { AutoUpdateApp = false });
        agent.Start();
        var window = await agent.ConnectWindowAsync();
        await window.StateAsync(state => state.Update is { State: AppUpdateState.Available, ReleaseNotes: ReleaseNotes });

        updater.FeedNotes = null;
        var checks = updater.Checks;
        await Eventually.HoldsAsync(() => updater.Checks > checks + 2);

        (await agent.ServiceAsync<AgentStatus>()).Update.ReleaseNotes.Should().Be(ReleaseNotes);
    }

    [Fact]
    public async Task An_update_waits_for_running_jobs()
    {
        var engine = new HeldRecoveryEngine();
        await using var agent = Harness(_updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan }, engine);
        _updater.Newest = "1.1.0";
        agent.Start();
        await HeldRecoveryEngine.StartJobAsync(agent);
        await Eventually.HoldsAsync(() => agent.Tray.Tooltip is not null);

        agent.Tray.Pick(TrayCommands.CheckNow);

        await Eventually.HoldsAsync(() => agent.Tray.Menu.Any(item => item.Command == TrayCommands.RestartToUpdate));
        await Task.Delay(200, AgentHarness.Token);
        _updater.Applied.Task.IsCompleted.Should().BeFalse();
        engine.Release();
        (await _updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should().Equal("--background");
    }

    [Fact]
    public async Task An_exit_after_the_jobs_leaves_a_ready_update_for_the_next_start()
    {
        var engine = new HeldRecoveryEngine();
        await using var agent = Harness(_updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan }, engine);
        _updater.Newest = "1.1.0";
        agent.Start();
        await HeldRecoveryEngine.StartJobAsync(agent);
        await Eventually.HoldsAsync(() => agent.Tray.Tooltip is not null);
        agent.Tray.Pick(TrayCommands.CheckNow);
        await Eventually.HoldsAsync(() => agent.Tray.Menu.Any(item => item.Command == TrayCommands.RestartToUpdate));
        var lifetime = await agent.ServiceAsync<AgentLifetime>();

        agent.Tray.Pick(TrayCommands.Exit);
        await Eventually.HoldsAsync(() => lifetime.IsExiting);
        engine.Release();

        await agent.Run.WaitAsync(Timeout, AgentHarness.Token);
        _updater.Applied.Task.IsCompleted.Should().BeFalse("an exit the player chose must not bring the app back in the tray");
    }

    [Fact]
    public async Task An_update_waits_while_a_window_is_on_its_way()
    {
        await using var agent = Harness(_updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan });
        _updater.Newest = "1.1.0";
        agent.Start();
        await agent.ServiceAsync<UiLauncher>();
        agent.Tray.Click();
        await Eventually.HoldsAsync(() => agent.Shell.WindowStarts == 1);

        agent.Tray.Pick(TrayCommands.CheckNow);

        await Eventually.HoldsAsync(() => agent.Tray.Menu.Any(item => item.Command == TrayCommands.RestartToUpdate));
        await Task.Delay(200, AgentHarness.Token);
        _updater.Applied.Task.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task An_update_waits_while_a_windows_process_holds_its_lock_and_applies_once_the_window_closed()
    {
        var updater = new FakeUpdater { PendingVersion = "1.1.0" };
        await using var agent = Harness(updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan });
        // A launch that becomes the window takes the window's lock before it starts the agent.
        using (InstanceLock.TryAcquire(agent.Options.Names.UiLock))
        {
            agent.Start();
            var window = await agent.ConnectWindowAsync();
            await window.StateAsync(state => state.Update.State == AppUpdateState.Ready);
            updater.Applied.Task.IsCompleted.Should().BeFalse();

            // The window's process holds its lock until it ends, after the window closed.
            await window.Connection.DisposeAsync();
            (await updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should().Equal("--background");
        }

        if (!OperatingSystem.IsWindows())
        {
            File.Delete(agent.Options.Names.UiLock);
        }
    }

    [Fact]
    public async Task Without_automatic_updates_a_new_version_is_only_announced_until_the_player_asks()
    {
        await _agent.SaveSettingsAsync(AppSettings.Default with { AutoUpdateApp = false });
        _updater.Newest = "1.1.0";
        _agent.Start();
        var window = await _agent.ConnectWindowAsync();

        (await window.StateAsync(state => state.Update.State == AppUpdateState.Available)).Update.Version.Should().Be("1.1.0");

        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update.State == AppUpdateState.Ready);
        await window.Connection.DisposeAsync();
        await Task.Delay(200, AgentHarness.Token);
        _updater.Applied.Task.IsCompleted.Should().BeFalse("the player decides when to restart");
    }

    [Fact]
    public async Task A_check_the_player_asks_for_during_a_scheduled_one_still_downloads()
    {
        var updater = new FakeUpdater { Newest = "1.1.0", SlowFirstCheck = new TaskCompletionSource() };
        await using var agent = Harness(updater, Soon);
        await agent.SaveSettingsAsync(AppSettings.Default with { AutoUpdateApp = false });
        agent.Start();
        var window = await agent.ConnectWindowAsync();
        await updater.FirstCheckStarted.Task.WaitAsync(Timeout, AgentHarness.Token);

        await window.RequestAsync(new CheckNow());
        updater.SlowFirstCheck.SetResult();

        (await window.StateAsync(state => state.Update.State == AppUpdateState.Ready)).Update.Version.Should().Be("1.1.0");
    }

    [Theory]
    [InlineData(WindowReturn.Tray)]
    [InlineData(WindowReturn.StoreLibrary)]
    public async Task Restarting_from_the_window_closes_it_first_and_brings_it_back_after_the_update_unless_only_the_stores_library_shows_it(
        WindowReturn windowReturn)
    {
        await _agent.SaveSettingsAsync(AppSettings.Default with { AutoUpdateApp = false });
        _updater.Newest = "1.1.0";
        _agent.Tray.ReturnBy(windowReturn);
        _agent.Start();
        var window = await _agent.ConnectWindowAsync();
        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update.State == AppUpdateState.Ready && state.Activity.WindowReturn == windowReturn);

        await window.RequestAsync(new ApplyAppUpdate());

        (await window.ShutdownRequests.Reader.ReadAsync(AgentHarness.Token)).Should().Be(ShutdownReason.Update);
        (await _updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should()
            .Equal(windowReturn == WindowReturn.StoreLibrary ? [LaunchArguments.BackgroundSwitch] : []);
        await _agent.Run.WaitAsync(Timeout, AgentHarness.Token);
    }

    [Fact]
    public async Task A_restart_the_player_asks_for_while_jobs_run_waits_for_them()
    {
        var engine = new HeldRecoveryEngine();
        await using var agent = Harness(_updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan }, engine);
        _updater.Newest = "1.1.0";
        agent.Start();
        var window = await agent.ConnectWindowAsync();
        await HeldRecoveryEngine.StartJobAsync(agent);
        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update.State == AppUpdateState.Ready);

        await window.RequestAsync(new ApplyAppUpdate());

        await Task.Delay(200, AgentHarness.Token);
        window.ShutdownRequests.Reader.TryRead(out _).Should().BeFalse();
        engine.Release();
        (await window.ShutdownRequests.Reader.ReadAsync(AgentHarness.Token)).Should().Be(ShutdownReason.Update);
        (await _updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should().BeEmpty();
    }

    [Fact]
    public async Task Restarting_to_update_with_the_window_kept_does_not_close_it_also_after_waiting_for_jobs()
    {
        var engine = new HeldRecoveryEngine();
        await using var agent = Harness(_updater, Soon with { FirstCheck = _ => System.Threading.Timeout.InfiniteTimeSpan }, engine);
        _updater.Newest = "1.1.0";
        agent.Start();
        var window = await agent.ConnectWindowAsync();
        await HeldRecoveryEngine.StartJobAsync(agent);
        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update.State == AppUpdateState.Ready);

        await window.RequestAsync(new ApplyAppUpdate { KeepWindow = true });
        engine.Release();

        (await _updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should().Equal("--background");
        window.ShutdownRequests.Reader.TryRead(out _).Should().BeFalse("the window starts anew in the new version itself");
    }

    [Fact]
    public async Task A_window_with_unsaved_work_keeps_the_update_waiting()
    {
        await _agent.SaveSettingsAsync(AppSettings.Default with { AutoUpdateApp = false });
        _updater.Newest = "1.1.0";
        _agent.Start();
        var window = await _agent.ConnectWindowAsync(acceptsShutdown: false);
        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update.State == AppUpdateState.Ready);

        await window.RequestAsync(new ApplyAppUpdate());

        (await window.ShutdownRequests.Reader.ReadAsync(AgentHarness.Token)).Should().Be(ShutdownReason.Update);
        await Task.Delay(200, AgentHarness.Token);
        _updater.Applied.Task.IsCompleted.Should().BeFalse();
        _agent.Run.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task Restarting_is_refused_while_no_update_is_ready()
    {
        _agent.Start();
        var window = await _agent.ConnectWindowAsync();
        await window.StateAsync(state => state.Update.State == AppUpdateState.UpToDate);

        var restart = () => window.RequestAsync(new ApplyAppUpdate());

        (await restart.Should().ThrowAsync<RequestFailedException>()).Which.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [Fact]
    public async Task A_failed_check_is_reported_and_the_app_keeps_running()
    {
        _updater.CheckFails = true;
        _agent.Start();
        var window = await _agent.ConnectWindowAsync();

        await window.StateAsync(state => state.Update.State == AppUpdateState.Failed);

        _updater.CheckFails = false;
        await window.RequestAsync(new CheckNow());
        await window.StateAsync(state => state.Update.State == AppUpdateState.UpToDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_update_downloaded_earlier_is_applied_before_anything_starts_and_the_app_comes_back_as_it_was_launched(bool unit)
    {
        _updater.PendingVersion = "1.1.0";

        _agent.Start(unit
            ? new LaunchArguments(ProcessRole.Agent, Background: true, Target: null)
            : new LaunchArguments(ProcessRole.Launcher, Background: false, new SettingsTarget()));

        await _agent.Run.WaitAsync(Timeout, AgentHarness.Token);
        (await _updater.Applied.Task).Should().Equal(unit ? ["--background"] : ["example-app://settings"],
            "the updater starts a launch, which starts the agent's unit again where the agent runs as one");
        File.ReadAllText(_agent.Options.Locations.UpdateAttemptFile).Should().Be("1.1.0");
        _agent.Shell.WindowStarts.Should().Be(0);
    }

    [Fact]
    public async Task An_update_the_last_run_failed_to_apply_waits_for_the_player_instead_of_restarting_again()
    {
        var updater = new FakeUpdater { PendingVersion = "1.1.0", Notes = ReleaseNotes };
        await using var agent = Harness(updater, Soon);
        await Attempted(agent, "1.1.0");
        agent.Start();

        await Eventually.HoldsAsync(() => agent.Tray.Menu.Any(item => item.Command == TrayCommands.RestartToUpdate));
        await Task.Delay(200, AgentHarness.Token);
        updater.Applied.Task.IsCompleted.Should().BeFalse();
        updater.Checks.Should().Be(0, "an update downloaded earlier is ready without looking again");
        (await agent.ServiceAsync<AgentStatus>()).Update.ReleaseNotes.Should().Be(ReleaseNotes, "its notes came with it");

        agent.Tray.Pick(TrayCommands.RestartToUpdate);
        (await updater.Applied.Task.WaitAsync(Timeout, AgentHarness.Token)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_update_that_was_applied_forgets_its_attempt()
    {
        await Attempted(_agent, _agent.Options.Version);
        _agent.Start();
        var window = await _agent.ConnectWindowAsync();

        await window.StateAsync(state => state.IsLoaded);
        File.Exists(_agent.Options.Locations.UpdateAttemptFile).Should().BeFalse();
    }

    [Fact]
    public async Task An_updater_that_does_not_start_keeps_the_app_running_and_leaves_no_failed_attempt()
    {
        await using var agent = Harness(new FakeUpdater { PendingVersion = "1.1.0", ApplyFails = true }, Soon);
        agent.Start();
        var window = await agent.ConnectWindowAsync();

        await window.StateAsync(state => state.IsLoaded);
        agent.Run.IsCompleted.Should().BeFalse();
        File.Exists(agent.Options.Locations.UpdateAttemptFile).Should().BeFalse("an updater that never ran did not fail to apply the version");
    }

    [Fact]
    public async Task Downloads_that_cannot_be_read_do_not_keep_the_app_from_starting()
    {
        await using var agent = Harness(new FakeUpdater { PendingUnreadable = true }, Soon);
        agent.Start();
        var window = await agent.ConnectWindowAsync();

        await window.StateAsync(state => state.IsLoaded && state.Update.State == AppUpdateState.UpToDate);
    }

    public async ValueTask DisposeAsync() => await _agent.DisposeAsync();

    private static async Task Attempted(AgentHarness agent, string version)
    {
        Directory.CreateDirectory(agent.Options.Locations.StateDirectory);
        await File.WriteAllTextAsync(agent.Options.Locations.UpdateAttemptFile, version, AgentHarness.Token);
    }

    private static AgentHarness Harness(FakeUpdater updater, UpdateSchedule schedule, IInstallEngine? engine = null) => new()
    {
        Configure = services =>
        {
            services.AddSingleton<IAppUpdater>(updater);
            services.AddSingleton(schedule);
            if (engine is not null)
            {
                services.AddSingleton(engine);
            }
        },
    };
}
