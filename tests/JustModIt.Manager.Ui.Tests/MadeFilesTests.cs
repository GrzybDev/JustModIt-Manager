using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using JustModIt.Manager.Core.Automation;
using JustModIt.Manager.Core.Catalog;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.State;
using JustModIt.Manager.Core.Tests.TestSupport;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Protocol.Views;
using JustModIt.Manager.Ui.Navigation;
using JustModIt.Manager.Ui.Pages.Game;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Tests.TestSupport;
using static JustModIt.Manager.Ui.Tests.TestSupport.TestGames;

namespace JustModIt.Manager.Ui.Tests;

/// <summary>Packages whose files are made on the player's computer.</summary>
public sealed class MadeFilesTests
{
    private const string Untouched = "Pliki gry zostały bez zmian. Pobrana paczka i gotowe pliki czekają na następną próbę.";

    // The longest run alone takes 200 s, so the estimate is the same from four processor threads up.
    private static readonly CustomStepsSummary FourFilms = new(4, 200, 200);

    private static readonly FeatureView Films = Feature("filmy", "Filmy z napisami", isOn: true, size: 0) with
    {
        Package = Package("filmy", 1_572_864) with { CustomSteps = FourFilms },
    };

    private static readonly ProjectOfferView WithFilms = Offer("Ember Isles", features: [Films]);

    private static readonly ProjectOfferView OnlyFilms = WithFilms with { Base = Films.Package, Features = [] };

    private static readonly GameView Game = Available("Ember Isles", "4300", WithFilms);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_install_tells_how_long_its_files_take_shows_each_and_waits_for_the_game_to_close(bool inGameMode)
    {
        using var ui = await OpenAsync(Seen(Game), inGameMode);
        var page = Page(ui);

        page.Step!.Text.Should().StartWith("Instalacja przygotuje na tym komputerze 4 pliki z zainstalowanej gry, co potrwa ok.\u00A04\u00A0min.");
        ui.Click(Shown<Button>(ui, "FeatureToggle"));
        AutomationProperties.GetHelpText(Pill(ui)).Should().Be("Przygotowywane na tym komputerze, ok.\u00A04\u00A0min");
        Pill(ui).Focus(NavigationMethod.Tab);
        await RenderAsync(ui, "before-install", "FeaturePills");
        Pill(ui).Focus(NavigationMethod.Pointer);
        ToolTip.SetIsOpen(Pill(ui), false);
        ui.Click(Pill(ui));
        page.Step.Text.Should().StartWith("Potrwa to kilka sekund.", "nothing is made without the add-on");
        ui.Click(Pill(ui));
        ui.Click(Shown<Button>(ui, "PrimaryButton"));

        var job = Job(Game, JobKind.Install, JobStage.Queued, fraction: null) with { BytesTotal = null, AreFilesMade = false };
        ui.Push(Seen(Busy(Game, job)));
        (page.Step.Kind, page.Step.Text).Should().Be((StepKind.Queued, Strings.GamePage_QueuedSteps));
        await RenderAsync(ui, "queued");

        var making = job with
        {
            Stage = JobStage.Preparing,
            Fraction = 0.46,
            Step = new StepProgress("credits.mp4", 2, 4, "Filmy z napisami"),
            SecondsLeft = 118,
            Sequence = 2,
        };
        ui.Push(Seen(Busy(Game, making)) with { Version = 3 });
        (page.Step.Text, page.CanLaunch).Should().Be((Strings.GamePage_StepText, true), "the game can be played while its files are made");
        Stages(page).Should().Equal(("Pobieranie", StepState.Done), ("Przygotowywanie plików", StepState.Current), ("Instalowanie", StepState.Pending));
        (page.StageText, page.PercentText).Should().Be(("Filmy z napisami: plik 2 z 4 (credits.mp4)", "46% · zostało ok. 2\u00A0min"));
        (ui.Shell.Status.Title, ui.Shell.Status.Detail).Should().Be(("Przygotowywanie plików", "Ember Isles · 46%"));
        await RenderAsync(ui, "making");
        ui.Agent.Progress(making with { Step = new StepProgress("ending.mp4", 3, 4), Fraction = 0.7, SecondsLeft = 41, Sequence = 3 });
        UiHarness.Settle();
        (page.StageText, page.PercentText).Should().Be(("Plik 3 z 4 (ending.mp4)", "70% · zostało ok. 41\u00A0s"));

        var made = job with { Stage = JobStage.Checking, AreFilesMade = true, Sequence = 4 };
        ui.Push(Seen(Busy(Game, made)) with { Version = 4 });
        (page.Step.Text, page.CanLaunch).Should().Be((Strings.GamePage_DontRun, false));
        var running = Game with { Detected = Game.Detected! with { State = GameInstallState.Running, Reason = GameStateReason.GameRunning } };
        ui.Push(Seen(Busy(running, made with { Stage = JobStage.Waiting, WaitReason = JobWaitReason.GameRunning, Sequence = 5 })) with { Version = 5 });
        page.Step.Text.Should().Be("Wszystko jest gotowe. Instalacja ruszy po zamknięciu gry.");
        Stages(page).Select(stage => stage.State).Should().Equal(StepState.Done, StepState.Done, StepState.Pending);
        await RenderAsync(ui, "waiting-for-game");

        ui.Click(Shown<Button>(ui, "SecondaryButton"));
        ui.Push(Seen(Game) with { Version = 6 });
        page.Step.Text.Should().Be(Untouched);
        await RenderAsync(ui, "cancelled");
    }

    [AvaloniaFact]
    public async Task An_update_makes_files_before_it_removes_anything_so_cancelling_it_puts_nothing_back()
    {
        GameView Update(ProjectOfferView offer) => WithStatus(Installed("Ember Isles", "4300", version: 1, offer: offer),
            new GameStatusView(MyGameState.UpdateAvailable) { Update = UpdateState.Available, UpdateKind = UpdateKind.NewRelease, UpdateSize = 317_440 });
        var game = Update(OnlyFilms);
        using var ui = await OpenAsync(Seen(game));
        var page = Page(ui);

        page.Step!.Text.Should().Be("Najpierw na tym komputerze powstaną najwyżej 4 pliki (do ok.\u00A04\u00A0min) i w tym czasie można grać. Potem nowa wersja zastąpi obecną, a gra musi być wtedy wyłączona.");
        await RenderAsync(ui, "before-update");
        ui.Push(Seen(WithStatus(game, new GameStatusView(MyGameState.NeedsRepair) { Repair = RepairReason.OriginalsRestored })) with { Version = 3 });
        page.Step.Note.Should().Be("Na tym komputerze powstaną najwyżej 4 pliki (do ok.\u00A04\u00A0min).", "the install may hold them already");
        await RenderAsync(ui, "before-repair");
        ui.Push(Seen(Update(OnlyFilms with { Base = Films.Package with { CustomSteps = new CustomStepsSummary(1, 8, 8) } })) with { Version = 4 });
        page.Step.Text.Should().Be(Strings.GamePage_UpdateText, "nobody waits for a few seconds");
        ui.Push(Seen(Update(Offer("Ember Isles"))) with { Version = 5 });
        page.Step.Text.Should().Be(Strings.GamePage_UpdateText, "an older site does not say");

        var job = Job(game, JobKind.Update, JobStage.Preparing) with { Step = new StepProgress("intro.mp4", 1, 4), SecondsLeft = 200, AreFilesMade = false };
        ui.Push(Seen(Busy(game, job)) with { Version = 6 });
        Stages(page).Select(stage => stage.Label).Should().Equal("Pobieranie", "Przygotowywanie plików", "Usuwanie starej wersji", "Instalowanie");
        await RenderAsync(ui, "making-for-update");
        ui.Click(Shown<Button>(ui, "SecondaryButton"));
        ui.Push(Seen(game) with { Version = 7 });
        page.Step.Text.Should().Be(Untouched);

        ui.Push(Seen(Busy(game, job)) with { Version = 8 });
        ui.Shell.Navigator.Navigate(new LibraryRoute());
        UiHarness.Settle();
        Card(ui).Line.Label.Should().Be("Przygotowywanie plików · 42%");
        await RenderAsync(ui, "card");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_way_a_file_could_not_be_made_has_its_words_and_the_logs_can_be_saved_where_a_file_can_be_picked(bool inGameMode)
    {
        GameView Failed(JobFailureView failure) =>
            Game with { NeedsAttention = true, LastFailure = new FailureView(JobKind.Install, JobOrigin.User, TestStates.Now.AddMinutes(-3), failure) };
        JobFailureView Of(StepProblem problem) => new(JobFailureReason.InstallFailed) { Step = new StepFailure(problem, "Movies/intro.mp4") };
        using var ui = await OpenAsync(Seen(Failed(Of(StepProblem.ResultDiffers))), inGameMode);
        var page = Page(ui);
        ui.Pickers.SaveFile = TestPaths.Rooted('D', "Raporty", "raport.zip");
        List<string> texts = [];
        foreach (var problem in Enum.GetValues<StepProblem>())
        {
            ui.Push(Seen(Failed(Of(problem))) with { Version = 10 + (int)problem });
            var isIsolated = problem != StepProblem.SandboxMissing;
            (page.Step!.Primary, page.Step.OffersReport).Should().Be((Strings.Library_Retry, isIsolated && !inGameMode));
            page.Step.Text.Contains(Strings.GamePage_StepsKept, StringComparison.Ordinal).Should().Be(isIsolated, "a computer that cannot isolate the tool made nothing");
            texts.Add(page.Step.Text);
            await RenderAsync(ui, $"failed-{problem}");
        }

        texts.Should().OnlyHaveUniqueItems().And.NotContain(text => text.Contains("Coś poszło nie tak", StringComparison.Ordinal));
        ui.Push(Seen(Failed(new JobFailureView(JobFailureReason.NotEnoughSpace) { Location = TestPaths.Rooted('C', "Users") })) with { Version = 20 });
        page.Step!.Text.Should().Be("Za mało miejsca na dysku C:.", "nobody measured what the files being made still need");
        await RenderAsync(ui, "failed-no-space");
        if (inGameMode)
        {
            return;
        }

        var blocked = Of(StepProblem.Blocked);
        ui.Push(Seen(Failed(blocked)) with { Version = 21 });
        ui.Click(Shown<Button>(ui, "SaveReport"));
        await UiHarness.WaitUntilAsync(() => ui.Shell.Toasts.Items.Any(toast => toast.Title == "Raport zapisano jako raport.zip."));
        ui.Agent.Requests.OfType<SaveDiagnosticReport>().Should().Equal(new SaveDiagnosticReport(ui.Pickers.SaveFile));
        ui.Agent.Notice(new NoticeView(NoticeKind.Failed) { Game = Game.Key, GameName = Game.Name, Job = JobKind.Install, Failure = blocked });
        ui.Shell.Navigator.Navigate(new LibraryRoute());
        UiHarness.Settle();
        var told = ((LibraryPageViewModel)ui.Shell.Navigator.Current!).TodoRows.Single().Line.Detail;
        told.Should().StartWith("System nie pozwolił uruchomić programu, który przygotowuje plik Movies/intro.mp4.");
        ui.Shell.Toasts.Items.Select(toast => toast.Message).Should().Contain($"Ember Isles – {told}");
        await RenderAsync(ui, "failed-to-do");
    }

    [AvaloniaFact]
    public async Task A_computer_that_cannot_isolate_the_tool_is_offered_no_install_that_needs_it()
    {
        // The agent's plan goes without the add-on already.
        var films = Films with { IsOn = false, Description = "Polskie napisy w scenkach." };
        AppStateView Without(GameView game, int version) => Seen(game) with { CannotMakeFiles = true, Version = version };
        using var ui = await OpenAsync(Without(Available("Ember Isles", "4300", WithFilms with { Features = [films] }), 1));
        var page = Page(ui);

        page.Step!.Kind.Should().Be(StepKind.Install);
        ui.Click(Shown<Button>(ui, "FeatureToggle"));
        (Pill(ui).IsEffectivelyEnabled, Pill(ui).IsChecked).Should().Be((false, false));
        AutomationProperties.GetHelpText(Pill(ui)).Should().Be(films.Description + Environment.NewLine + Strings.GamePage_FeatureStepsUnavailable);
        ToolTip.SetIsOpen(Pill(ui), true);
        await RenderAsync(ui, "no-sandbox-add-on", "FeaturePills");

        var needsFilms = Available("Ember Isles", "4300", OnlyFilms);
        ui.Push(Without(needsFilms, 3));
        (page.Step.Title, page.Step.Text, page.Step.HasPrimary).Should()
            .Be(("Tego spolszczenia nie można tu zainstalować", Strings.GamePage_StepsUnavailable, false));
        await RenderAsync(ui, "no-sandbox");
        ui.Push(Without(WithStatus(Installed("Ember Isles", "4300", version: 1, offer: OnlyFilms),
            new GameStatusView(MyGameState.Installed) { Update = UpdateState.NotForThisGame }), 4));
        page.Step.Title.Should().Be("Nowej wersji nie można tu zainstalować");
        await RenderAsync(ui, "no-sandbox-update");

        ui.Push(Without(needsFilms, 5));
        ui.Shell.Navigator.Navigate(new LibraryRoute());
        UiHarness.Settle();
        Card(ui).Line.Label.Should().Be("Tego spolszczenia nie można tu zainstalować");
        await RenderAsync(ui, "no-sandbox-card");
    }

    [AvaloniaFact]
    public async Task An_add_on_left_out_can_be_turned_on_again_only_when_another_try_may_end_otherwise()
    {
        var offer = WithFilms with { Features = [Films with { IsOn = false }] };
        var game = Installed("Ember Isles", "4300", offer: offer);
        AppStateView LeftOut(StepProblem problem, int version)
        {
            var feature = new LeftOutFeature("filmy", "Filmy z napisami", PartLeftOutReason.GameVersion, problem);
            return Seen(game with { Installs = [game.Installs[0] with { ReleaseId = offer.Release!.Id, LeftOut = [feature] }] }) with { Version = version };
        }

        using var ui = await OpenAsync(LeftOut(StepProblem.ResultDiffers, 1));
        var detail = () => Page(ui).Installs.Single().Detail;

        detail().Should().Be("Składnika „Filmy z napisami” nie udało się przygotować na tym komputerze.");
        ui.Click(Shown<Button>(ui, "FeatureToggle"));
        Pill(ui).IsEffectivelyEnabled.Should().BeFalse();
        await RenderAsync(ui, "left-out-for-good", "FeaturePills");
        ui.Push(LeftOut(StepProblem.SandboxMissing, 3));
        detail().Should().EndWith("nie udało się przygotować na tym komputerze.");

        ui.Push(LeftOut(StepProblem.OutOfMemory, 4));
        detail().Should().StartWith("Tym razem nie udało się przygotować składnika „Filmy z napisami”.");
        await RenderAsync(ui, "left-out-for-now", "FeaturePills");
        ui.Click(Pill(ui));
        ui.Click(Shown<Button>(ui, "ApplyFeatures"));
        ui.Agent.Requests.OfType<ApplyFeatures>().Should().ContainSingle().Which.Choices.Should().Contain("filmy", true);
    }

    // The controls hint of Game Mode, shown once, would lie over the page.
    private static AppStateView Seen(params GameView[] games) =>
        State(games) with { Settings = TestStates.Idle().Settings with { ControlsHintShown = true } };

    private static GameView WithStatus(GameView game, GameStatusView status) =>
        game with { Status = status, Installs = [game.Installs[0] with { Status = status }] };

    private static IEnumerable<(string Label, StepState State)> Stages(GamePageViewModel page) => page.Steps.Select(step => (step.Label, step.State));

    // The step's template stands twice in the page, for a tall window and for a short one, and one of them shows.
    private static T Shown<T>(UiHarness ui, string name)
        where T : Control =>
        ui.Find<T>().First(control => control.Name == name && control.IsEffectivelyVisible);

    private static ToggleButton Pill(UiHarness ui) => ui.Find<ToggleButton>().Single(toggle => toggle.DataContext is FeaturePill);

    private static GameCardViewModel Card(UiHarness ui) =>
        ((LibraryPageViewModel)ui.Shell.Navigator.Current!).GridItems.OfType<GameCardViewModel>().Single();

    private static GamePageViewModel Page(UiHarness ui) => (GamePageViewModel)ui.Shell.Navigator.Current!;

    private static async Task<UiHarness> OpenAsync(AppStateView state, bool inGameMode = false)
    {
        var ui = new UiHarness(state, answer: TestPages.Answer(WithFilms),
            context: context => inGameMode ? context with { Frame = WindowFrame.Screen } : context);
        if (inGameMode)
        {
            ui.SizeToDeck();
        }

        ui.Shell.Navigator.Open([new LibraryRoute(), new GameRoute(state.Games[0].Key)]);
        await UiHarness.WaitUntilAsync(() => Page(ui).Details is not null);
        UiHarness.Settle();
        return ui;
    }

    // Both window sizes on the desktop, the Steam Deck's in Game Mode.
    private static async Task RenderAsync(UiHarness ui, string name, string? part = null)
    {
        void Reveal() => ui.Find<Control>().FirstOrDefault(control => control.Name == part && control.IsEffectivelyVisible)?.BringIntoView();
        if (ui.Shell.Frame == WindowFrame.Screen)
        {
            await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
            Reveal();
            ui.Render($"player-deck-{name}");
        }
        else
        {
            await ui.RenderBothAsync($"player-{name}", part is null ? null : Reveal);
        }
    }
}
