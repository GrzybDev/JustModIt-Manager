using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform;
using JustModIt.Manager.Core;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Core.Tests.TestSupport;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Host;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Platform.Windows;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Creator;
using JustModIt.Manager.Ui.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustModIt.Manager.Ui.Tests;

public sealed class CreatorStepTests : IDisposable
{
    private const string Module = "tools/font-baker.wasm";
    private const string Atlas = "data/fonts/ui_atlas.dat";
    private const string Titles = "data/fonts/title_atlas.dat";

    private readonly CreatorWorkspace _work = new();
    private readonly FakeModuleRunner _runner = new();

    public CreatorStepTests()
    {
        _work.Author("data/strings.bin", "strings of the original game");
        File.Delete(Author("data/extra/credits.txt"));
        _work.Author(Module, "join");
        _work.Author("glyphs/a.png", "ą");
        _work.Author("glyphs/e.png", "ę");
        _work.Game(Atlas, "the interface's letters");
        _work.Game(Titles, "the titles' letters");
    }

    [AvaloniaFact]
    public async Task An_author_adds_a_module_tries_it_on_two_sets_of_files_and_builds_a_package_that_makes_both()
    {
        using var ui = await _work.OpenAsync(steps: _runner);
        var page = await StepsAsync(ui);
        var entry = ui.Find<Button>("AddCustom");
        await ui.RenderBothAsync("k1-entry", () => entry.BringIntoView());
        ui.Window.MouseMove(entry.TranslatePoint(new Point(200, 30), ui.Window)!.Value);
        await ui.RenderAsync("k1-entry-hovered");
        ui.Window.MouseMove(default);
        entry.Focus(NavigationMethod.Tab);
        await ui.RenderAsync("k1-entry-focused");
        ui.Click(entry);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        ui.Pickers.File = Author(Module);
        await ui.AnswerAsync(Strings.Creator_CustomModule);
        await UiHarness.WaitUntilAsync(() => page.StepPage?.Row is not null);
        var step = page.StepPage!;
        ui.Shell.Toasts.Items.Should().ContainSingle().Which.Title.Should().Be(Text.Format(Strings.Creator_CopiesTaken, ("count", 1)));
        page.BlockedText.Should().Contain("w kroku 3");
        ui.Find<Button>("AddSecondItem").IsEffectivelyVisible.Should().BeFalse("the first set has no files yet");
        await ui.RenderBothAsync("k3-fresh");
        ui.Click(ui.Button(Strings.Creator_UndoAccept));
        await UiHarness.WaitUntilAsync(() => step.Crumb == "krok 4");
        page.Session!.Part.Steps[2].Should().Be(new CopyFileStep(Module, Module), "the author may want the module in the game as well");
        page.Review.RemoveStepCommand.Execute(page.Review.Steps[2]);
        await UiHarness.WaitUntilAsync(() => step.Crumb == "krok 3");

        ui.Pickers.File = Game(Atlas);
        ui.Click(ui.Button(Kind("in")));
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 1);
        ui.Pickers.Folder = Author("glyphs");
        ui.Click(ui.Button(Kind("folder")));
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 2);
        ui.Click(ui.Button(Kind("out")));
        await UiHarness.WaitUntilAsync(() => step.Files is [_, _, { IsAsking: true }]);
        step.Files.Select(file => file.Name).Should().Equal("{in:ui-atlas}", "{pkg:glyphs}", "{out:result}");
        page.Review.Steps.Should().ContainSingle("the module and the letters belong to the step now");
        await ui.RenderBothAsync("k3-files", () => ui.Find<Border>("StepFiles").BringIntoView());
        ui.Click(ui.Button(StepFileRow.InsteadText));
        await UiHarness.WaitUntilAsync(() => step.Files[2].HasPath);

        ui.Click(ui.Button(step.Files[0].InsertText));
        step.Arguments += " {pkg:glyph}/a.png {out:result}";
        await UiHarness.WaitUntilAsync(() => step.HasArgumentsProblem);
        step.ArgumentsProblems.Should().ContainSingle().Which.Text.Should().Be("{pkg:glyph} nie należy do plików kroku.");
        step.Files.Should().OnlyContain(file => !file.HasProblem);
        await ui.RenderAsync("k3-unknown-variable");
        step.Arguments = "{in:ui-atlas} {pkg:glyphs}/a.png {out:result}";
        step.Title = "Czcionka z polskimi znakami";
        ((ModuleStepViewModel)step).Notice.License = "MIT";
        ((ModuleStepViewModel)step).Notice.Source = "https://example.org/font-baker";
        await UiHarness.WaitUntilAsync(() => step.CanMake && !page.HasBlockedText);
        ui.Shell.Toasts.Items.ToList().ForEach(ui.Shell.Toasts.Dismiss);
        var hold = Hold();
        await StartMakingAsync(ui);
        page.CanBuild.Should().BeFalse("the file is being made here");
        await UiHarness.WaitUntilAsync(() => _runner.Report is not null);
        // The first of two runs is nearly done after a minute, so the second one takes as long.
        ui.Clock.Advance(TimeSpan.FromMinutes(1));
        _runner.Report!(0.92);
        await UiHarness.WaitUntilAsync(() => step.TimeLeft.Length > 0);
        (step.MakingText, step.TimeLeft).Should().Be(("Przetwarzanie 46% · pierwsze uruchomienie", "zostało ok. 2\u00a0min"));
        await ui.RenderBothAsync("k3-trial", () => ui.Find<Border>("Making").BringIntoView());
        hold.SetResult();
        await UiHarness.WaitUntilAsync(() => !step.IsMaking);
        step.Outcome.Label.Should().Be(Text.Format(Strings.Creator_TrialDone, ("size", Formats.FileSize(25)), ("time", Formats.Duration(TimeSpan.FromSeconds(2)))));
        step.Log!.Text.Should().Be("the module's log");
        await ui.RenderBothAsync("k3-done", () => ui.Find<CustomStepView>().Single().BringIntoView());
        await ui.RenderAsync("k3-done-whole", 1350);

        ui.Click(ui.Find<Button>("AddSecondItem"));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 2 && step.Chosen?.Index == 1);
        step.Files.Select(file => file.Path).Should().Equal(["", "glyphs", ""], "a folder is shared, and the files are the set's own");
        await ui.RenderAsync("k3-sets", 1500);
        ui.Pickers.File = Game(Titles);
        ui.Click(ui.Button(step.Files[0].ChangeName));
        ui.Click(ui.Button(StepFileRow.InsteadText));
        await UiHarness.WaitUntilAsync(() => step.CanMake);
        ui.Press(Key.Escape);
        await UiHarness.WaitUntilAsync(() => page.StepPage is null && page.CanBuild == page.Session!.Project.Metadata.Version.Length > 0);
        var row = page.Review.Steps.Single();
        (row.Summary, row.Detail, row.MadeText).Should().Be(("Czcionka z polskimi znakami", "font-baker.wasm · 2 wyniki", "jeszcze nie przetworzono"));
        await page.ReleaseAsAsync("1.0");
        await UiHarness.WaitUntilAsync(() => page.CanBuild);
        page.BeforeItems.Should().Contain(item => item.Text == "Do przetworzenia: 1 plik");
        await ui.RenderBothAsync("k1-row");

        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.IsBuilt, () => page.Build.ProblemText);
        _runner.Works.Should().HaveCount(4, "each set runs twice, and the one tried on the page is not made again");
        await UiHarness.WaitUntilAsync(() => row.MadeText == "gotowe");
        await ui.RenderBothAsync("k1-row-made", () => ui.Find<StepList>().Single(list => list.IsEffectivelyVisible).BringIntoView());
        await using var package = await ZipFile.OpenReadAsync(page.Build.First!.Path, TestContext.Current.CancellationToken);
        package.Entries.Select(entry => entry.FullName).Should().BeEquivalentTo(
            "files/modules/tools/font-baker.wasm", "files/steps/glyphs/a.png", "files/steps/glyphs/e.png", "manifest.json");

        _work.Author("glyphs/a.png", "ą, drawn anew");
        page.OnWindowActivated();
        await UiHarness.WaitUntilAsync(() => page.Cell!.Changes.Count > 0 && row.MadeText == "jeszcze nie przetworzono");
        page.Cell!.Changes.Select(change => change.Name).Should().Equal(["ui_atlas.dat", "title_atlas.dat"], "both are made with the changed letter");
    }

    [AvaloniaTheory]
    [InlineData(ModuleProblem.NotModule, null, "font-baker.wasm nie jest modułem WebAssembly.")]
    [InlineData(ModuleProblem.Component, null, "font-baker.wasm jest komponentem WASI. Aplikacja uruchamia moduły skompilowane do wasm32-wasip1.")]
    [InlineData(ModuleProblem.Library, null, "font-baker.wasm jest biblioteką bez funkcji startowej, więc nie ma czego uruchomić.")]
    [InlineData(ModuleProblem.Threads, null, "font-baker.wasm wymaga wątków, których piaskownica nie ma.")]
    [InlineData(ModuleProblem.TooLarge, null, "font-baker.wasm przekracza 32 MB, a większego modułu nie można użyć.")]
    [InlineData(ModuleProblem.MissingImport, "env.log", "font-baker.wasm wymaga funkcji env.log, której piaskownica nie ma.")]
    [InlineData(null, "blocked", "System nie pozwolił uruchomić programu, który wykonuje moduły. Przyczyną może być program antywirusowy albo zasady ustawione na tym komputerze.")]
    [InlineData(null, "outside", "Moduł musi leżeć w folderze z plikami.")]
    public async Task A_file_that_cannot_run_as_a_module_says_why_and_adds_no_step(ModuleProblem? problem, string? detail, string text)
    {
        _runner.OnInspect = path => detail == "blocked" ? throw new RunnerBlockedException("blocked") : new ModuleInfo(problem, detail);
        using var ui = await _work.OpenAsync(steps: _runner);
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));

        ui.Pickers.File = detail == "outside" ? Path.Combine(_work.Root, "font-baker.wasm") : Author(Module);
        ui.Click(ui.Find<Button>("AddCustom"));
        await ui.AnswerAsync(Strings.Creator_CustomModule);
        await UiHarness.WaitUntilAsync(() => page.HasProblem);

        page.ProblemText.Should().Be(text);
        (page.StepPage, page.Session!.Part.Steps.Count).Should().Be((null, 1));
        if (problem == ModuleProblem.Component)
        {
            await ui.RenderAsync("k1-not-a-module");
        }
    }

    [AvaloniaFact]
    public async Task A_trial_that_fails_says_why_with_the_module_s_log_and_a_stopped_one_can_start_again()
    {
        var id = Guid.NewGuid();
        using var library = new ProjectLibrary(Path.Combine(_work.Root, "library"), TimeProvider.System);
        await library.Store(id).SaveAsync(new CreatorProject { Id = id, Name = "Tidewater" }.WithLibraryNotice(
            new LibraryNotice("mods/font-baker.wasm", "MIT", "https://example.org/font-baker", "Font Baker")), TestContext.Current.CancellationToken);
        using var ui = await _work.OpenAsync(creatorDirectory: Path.Combine(_work.Root, "library"), steps: _runner);
        var page = await StepsAsync(ui, Baker(Atlas));
        var step = await OpenAsync(ui, 0);
        await UiHarness.WaitUntilAsync(() => step.CanMake);
        ui.Unnamed().Should().BeEmpty();
        await ui.RenderBothAsync("k3-known-licence");
        ui.Click(ui.Button("Użyj danych z projektu Tidewater"));
        await UiHarness.WaitUntilAsync(() => !page.HasBlockedText);
        string[] texts =
        [
            await TryAsync("k3-failed", StepProblem.ModuleFailed, "baked"), await TryAsync("k3-memory", StepProblem.OutOfMemory, "baked"),
            await TryAsync("k3-too-long", StepProblem.TimedOut, "baked"), await TryAsync("k3-blocked", StepProblem.Blocked, "baked"),
            await TryAsync("k3-not-written", null, ""), await TryAsync("k3-program", null, "MZ, a program"), await TryAsync("k3-differs", null, null),
        ];

        texts.Should().Equal("Moduł zakończył pracę z błędem.", "Modułowi zabrakło pamięci.", "Moduł działał zbyt długo i został zatrzymany.",
            "System nie pozwolił uruchomić programu, który wykonuje moduły. Przyczyną może być program antywirusowy albo zasady ustawione na tym komputerze.",
            "Moduł zakończył pracę, ale nie zapisał {out:atlas}.",
            "Plik ui_atlas.dat okazał się programem, a krok niestandardowy nie może tworzyć programów, bibliotek ani skryptów, bo nikt nie może ich obejrzeć przed instalacją.",
            "Dwa uruchomienia dały różne pliki, więc żaden gracz nie dostałby pliku autora. Moduł nie może zależeć od czasu, losowości ani kolejności plików w folderze.");
        Hold();
        await StartMakingAsync(ui);
        ui.Click(ui.Find<Button>("StopMaking"));
        await UiHarness.WaitUntilAsync(() => !step.IsMaking);
        (step.Outcome.Label, step.MakingProblem, step.CanMake).Should().Be(("przerwano", "", true));

        async Task<string> TryAsync(string render, StepProblem? problem, string? output)
        {
            _runner.OnJob = (_, _) => Task.FromResult(problem);
            _runner.OnRun = (_, _) => output ?? $"baked {_runner.Seen.Count}";
            var earlier = step.Log;
            await StartMakingAsync(ui);
            await UiHarness.WaitUntilAsync(() => !step.IsMaking && step.Log != earlier);
            step.Log.Should().Match<StepLogView>(log => log.IsShown && log.Text == "the module's log");
            await ui.RenderAsync(render, 1350);
            return step.MakingProblem;
        }
    }

    [AvaloniaFact]
    public async Task An_author_adds_films_pastes_a_command_and_makes_one_while_ffmpeg_comes_first()
    {
        var download = new TaskCompletionSource();
        JobFailureReason? failure = JobFailureReason.Offline;
        using var ui = await _work.OpenAsync(steps: _runner);
        ui.Agent.Held = request => request is PrepareModule ? download.Task : Task.CompletedTask;
        ui.Agent.Answer = request => request switch
        {
            GetDetectedGames => new DetectedGames(_work.Detected),
            PrepareModule { Id: "ffmpeg" } => failure is { } reason ? new ModulePrepared(Failure: reason) : new ModulePrepared(Author(Module)),
            _ => null,
        };
        _work.Game("Movies/intro.mp4", "the intro");
        _work.Game("Movies/credits.mp4", "the credits, longer");
        _work.Author("subs/burned.srt", "napisy");
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));

        ui.Click(ui.Find<Button>("AddCustom"));
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        await ui.RenderBothAsync("k1-chooser");
        await ui.AnswerAsync(Strings.Creator_CustomFfmpeg);
        await UiHarness.WaitUntilAsync(() => page.StepPage?.Row is not null);
        var step = (FilmStepViewModel)page.StepPage!;
        step.IsFetching.Should().BeFalse("a module that is here answers at once");
        await UiHarness.WaitUntilAsync(() =>
        {
            ui.Clock.Advance(TimeSpan.FromSeconds(1));
            return step.IsFetching;
        });
        await ui.RenderBothAsync("k2-fetching");
        download.SetResult();
        await UiHarness.WaitUntilAsync(() => step.FetchProblem.Length > 0);
        step.FetchProblem.Should().Be("Nie udało się pobrać modułu FFmpeg (3,5\u00a0MB). Brak połączenia z serwerem.");
        await ui.RenderBothAsync("k2-fetch-failed");
        failure = null;
        ui.Click(ui.Button(Strings.Library_Retry));
        await UiHarness.WaitUntilAsync(() => step.FetchProblem.Length == 0 && !step.IsFetching);

        ui.Pickers.Files = [Game("Movies/intro.mp4"), Game("Movies/credits.mp4"), Path.Combine(_work.Root, "elsewhere.mp4")];
        ui.Click(ui.Find<Button>("AddItem"));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 2 && step.Files.Count == 2);
        step.Items.Select(row => (row.Name, row.Detail)).Should().Equal(("Movies/intro.mp4", "zastępuje plik gry"), ("Movies/credits.mp4", "zastępuje plik gry"));
        step.Files.Should().OnlyContain(file => !file.CanRemove, "a film is made of a film");
        ui.Pickers.File = Author("subs/burned.srt");
        ui.Click(ui.Button(Kind("pkg")));
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 3);
        step.Arguments = "ffmpeg.exe -i {in:video} -vf subtitles={pkg:font}\n -c:a copy {out:video}";
        await UiHarness.WaitUntilAsync(() => step.HasArgumentsProblem);
        ui.Unnamed().Should().BeEmpty();
        await ui.RenderAsync("k2-own-arguments", 1500);
        step.Arguments = "ffmpeg -i {in:video} {pkg:burned} {out:video}";
        await UiHarness.WaitUntilAsync(() => step.CanMake);
        var run = FilmArguments.Run(["-i", "{in:video}", "{pkg:burned}", "{out:video}"]);
        ((CustomStep)page.Session!.Part.Steps[1]).Items.Should().OnlyContain(item => item.Runs.Single() == run);
        ui.Click(ui.Find<ListBox>("ItemList"));
        await UiHarness.WaitUntilAsync(() => step.Items[1].HasProblem);
        ui.Press(Key.Down);
        ui.Click(ui.Button(step.Files[1].ChangeName));
        await UiHarness.WaitUntilAsync(() => step.CanMake);

        var hold = Hold();
        ui.Find<TextBox>("Box").Focus();
        ui.Press(Key.Enter, RawInputModifiers.Control);
        await UiHarness.WaitUntilAsync(() => step.IsMaking);
        await ui.RenderBothAsync("k2-making", () => ui.Find<Border>("StepItems").BringIntoView());
        hold.SetResult();
        await UiHarness.WaitUntilAsync(() => !step.IsMaking);
        await UiHarness.WaitUntilAsync(() => step.Items[1].State.Tone == Tone.Success);
        await ui.RenderAsync("k2-made", 1500);
        await ui.RenderBothAsync("k2-made-window");
        _runner.OnJob = (_, _) => Task.FromResult<StepProblem?>(StepProblem.ModuleFailed);
        ui.Click(ui.Find<ListBox>("ItemList"));
        ui.Press(Key.Up);
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => step.MakingProblem.Length > 0);
        step.MakingProblem.Should().Be("FFmpeg przerwał pracę");
        await ui.RenderAsync("k2-failed", 1500);

        // The store updates the film while it is being made, so the page looks at the game's files anew.
        var compared = page.Session.Comparison;
        _runner.OnJob = (_, _) =>
        {
            _work.Game("Movies/intro.mp4", "the intro, remastered");
            return Task.FromResult<StepProblem?>(null);
        };
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => !step.IsMaking && page.Session.Comparison != compared && step.CanMake);
        ui.Press(Key.Escape);
        await UiHarness.WaitUntilAsync(() => page.StepPage is null);
        page.Review.Steps[1].Detail.Should().Be("FFmpeg · 2 filmy");
    }

    [AvaloniaFact]
    public async Task A_pasted_ffmpeg_command_makes_a_film_in_the_sandbox_and_the_build_packs_it()
    {
        var module = Environment.GetEnvironmentVariable("MANAGER_FFMPEG_MODULE") ?? "";
        Assert.SkipWhen(module.Length == 0, "MANAGER_FFMPEG_MODULE does not name the FFmpeg module.");
        var app = new AppIdentity("ExampleApp", "ExampleVendor", "example-app", "org.example.ExampleApp", isDevelopmentBuild: true, "UiTests");
        var runner = AgentPlatform.StepRunner(app, NullLoggerFactory.Instance)!;
        Assert.SkipUnless(runner.IsAvailable, "This system lacks the sandbox.");
        var films = new FilmRuns(runner, (_, _) => Task.FromResult(module), Path.Combine(_work.Root, "films"));
        _work.Game("Movies/intro.mp4", "");
        await File.WriteAllBytesAsync(Game("Movies/intro.mp4"), (await AskAsync(new FilmRun([],
        [
            .. FilmArguments.Common, "-filter_complex", "testsrc2=size=320x180:rate=25:duration=4[picture];sine=duration=4[sound]", "-map", "[picture]", "-map", "[sound]",
            "-c:v", "libx264", "-preset", "veryfast", "-c:a", "aac", "-f", "mp4", FilmRun.OutputPath,
        ]))).Output, TestContext.Current.CancellationToken);
        _work.Author("subs/intro_pl.srt", "1\n00:00:00,500 --> 00:00:03,500\nZażółć gęślą jaźń\n");
        _work.Author("fonts/Inter-Regular.ttf", "");
        await using (var font = AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-Regular.ttf")))
        await using (var file = File.Create(Author("fonts/Inter-Regular.ttf")))
        {
            await font.CopyToAsync(file, TestContext.Current.CancellationToken);
        }

        using var ui = await _work.OpenAsync(steps: runner);
        ui.Agent.Answer = request => request switch
        {
            GetDetectedGames => new DetectedGames(_work.Detected),
            PrepareModule => new ModulePrepared(module),
            _ => null,
        };
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        ui.Click(ui.Find<Button>("AddCustom"));
        await ui.AnswerAsync(Strings.Creator_CustomFfmpeg);
        await UiHarness.WaitUntilAsync(() => page.StepPage?.Row is not null);
        var step = page.StepPage!;
        ui.Pickers.Files = [Game("Movies/intro.mp4")];
        ui.Click(ui.Find<Button>("AddItem"));
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 2);
        (ui.Pickers.File, ui.Pickers.Folder) = (Author("subs/intro_pl.srt"), Author("fonts"));
        ui.Click(ui.Button(Kind("pkg")));
        ui.Click(ui.Button(Kind("folder")));
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 4);
        step.Arguments = "ffmpeg -i {in:video} -vf \"subtitles={pkg:intro-pl}:fontsdir={pkg:fonts}:force_style='FontName=Inter'\" -c:v libx264 -preset veryfast -c:a copy {out:video}";
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => !step.IsMaking, () => step.MakingText, TimeSpan.FromMinutes(5));
        step.MakingProblem.Should().BeEmpty(step.Log?.Text);
        await ui.RenderAsync("k2-real-film", 1500);

        await page.ReleaseAsAsync("1.0");
        await UiHarness.WaitUntilAsync(() => page.CanBuild);
        page.BeforeItems.Should().NotContain(item => item.IsWork, "the film made on the page is the build's as well");
        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.IsBuilt, () => page.Build.ProblemText);
        await using var package = await ZipFile.OpenReadAsync(page.Build.First!.Path, TestContext.Current.CancellationToken);
        package.Entries.Select(entry => entry.FullName).Should().BeEquivalentTo("files/steps/fonts/Inter-Regular.ttf", "files/steps/subs/intro_pl.srt", "manifest.json");
        using var manifest = await JsonDocument.ParseAsync(await package.GetEntry("manifest.json")!.OpenAsync(TestContext.Current.CancellationToken), default, TestContext.Current.CancellationToken);
        var sha256 = page.Record!.Steps!.Single().Outputs.Single().Value.Sha256;
        manifest.RootElement.ToString().Should().Contain(sha256);
        var made = Directory.EnumerateFiles(page.Creator.Services.Context.CustomStepsDirectory, sha256, SearchOption.AllDirectories).Single();
        FilmFacts.Read(await AskAsync(FilmFacts.RunFor(made)))!.Frames.Times.Should().HaveCount(100, "four seconds at 25 frames each");
        if (OperatingSystem.IsWindows())
        {
            AppContainerSandbox.DeleteProfile(app.InstanceName);
        }

        async Task<FilmRunResult> AskAsync(FilmRun run)
        {
            var answer = (await films.RunAsync([run], TestContext.Current.CancellationToken))[0];
            answer.Problem.Should().BeNull(answer.Log);
            return answer;
        }
    }

    [AvaloniaFact]
    public async Task Every_way_back_leads_from_a_step_s_page_to_the_steps_and_a_step_or_set_taken_off_comes_back()
    {
        using var ui = await _work.OpenAsync(steps: _runner);
        var page = await StepsAsync(ui, new DeleteFileStep("data/config.xml"), Baker(Atlas, Titles));
        var baker = page.Session!.Part.Steps[1];
        foreach (var goBack in new Action[]
        {
            () => ui.Press(Key.Escape), () => ui.Shell.Navigator.GoBackCommand.Execute(null), () => ui.Click(ui.Button(Strings.Creator_PartBase)),
        })
        {
            var opened = await OpenAsync(ui, 1);
            opened.Crumb.Should().Be("krok 2");
            goBack();
            await UiHarness.WaitUntilAsync(() => page.StepPage is null && ui.Find<Button>().Any(button => button.IsFocused && button.DataContext == page.Review.Steps[1]));
            page.ShowsOperations.Should().BeTrue("the way back leads one step");
        }

        var step = await OpenAsync(ui, 1);
        ui.Click(ui.Button(step.Row!.MoveUpName));
        await UiHarness.WaitUntilAsync(() => step.Crumb == "krok 1");
        ui.Click(ui.Find<ListBox>("ItemList"));
        ui.Press(Key.Up);
        ui.Press(Key.Down);
        step.Chosen!.Index.Should().Be(1);
        ui.Press(Key.Delete);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 1 && Focused() == ui.Find<Button>("AddSecondItem"));
        ui.Shell.Toasts.Items.Single().Title.Should().Be("Usunięto z listy: Zestaw 2");
        ui.Click(ui.Button(Strings.Creator_UndoAccept));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 2);
        page.Session.Part.Steps.Should().Equal(baker, new DeleteFileStep("data/config.xml"));

        ui.Click(ui.Button(step.Row!.RemoveName));
        await UiHarness.WaitUntilAsync(() => page.StepPage is null && page.Review.Steps.Count == 1);
        (page.Review.Steps[0].Summary, page.Review.Steps[0].MadeText).Should().Be(("data/config.xml", ""), "only a custom step has files to make");
        ui.Click(ui.Button(Strings.Creator_UndoAccept));
        await UiHarness.WaitUntilAsync(() => page.Review.Steps.Count == 2);
        page.Session.Part.Steps.Should().Equal(baker, new DeleteFileStep("data/config.xml"));

        step = await OpenAsync(ui, 0);
        ui.Button(step.Files[0].RemoveName).Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 2 && Focused() == ui.Button("Plik gry"));

        object? Focused() => ui.Window.FocusManager!.GetFocusedElement();
    }

    [AvaloniaFact]
    public async Task A_build_that_stops_at_a_step_shows_the_log_and_leads_to_the_set_that_failed()
    {
        using var ui = await _work.OpenAsync(steps: _runner);
        var page = await StepsAsync(ui, Baker("data/config.xml") with { Title = "Another step" }, Baker(Atlas, Titles));
        page.Session!.Change(project => project.WithLibraryNotice(new LibraryNotice(Module, "MIT", "https://example.org/font-baker", "Font Baker")));
        await page.ReleaseAsAsync("1.1");
        _runner.Log = string.Join('\n', Enumerable.Range(1, 40).Select(line => $"font-baker: glyph {line} has no outline"));
        _runner.OnJob = (job, _) => Task.FromResult<StepProblem?>(File.ReadAllText(job.Inputs[0].HostPath).StartsWith("the titles", StringComparison.Ordinal) ? StepProblem.ModuleFailed : null);
        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.HasProblem);

        page.Build.ProblemText.Should().Be("Nie udało się przygotować pliku data/\u200bfonts/\u200btitle_atlas.dat. Powód jest w dzienniku.");
        await ui.RenderBothAsync("k1-build-failed");
        ui.Click(ui.Button("Dziennik modułu"));
        await ui.RenderBothAsync("k1-build-failed-log");
        (ui.Window.Width, ui.Window.Height) = (960, 600);
        UiHarness.Settle();
        var bar = ui.Find<Border>("BuildBar");
        bar.TranslatePoint(new Point(0, bar.Bounds.Height), ui.Window)!.Value.Y.Should().BeLessThan(600, "the bar stays in the smallest window under the log");
        (ui.Window.Width, ui.Window.Height) = (1280, 800);
        page.Review.RemoveStepCommand.Execute(page.Review.Steps[0]);
        await UiHarness.WaitUntilAsync(() => page.Review.Steps.Count == 1);
        ui.Click(ui.Button(Strings.Creator_ShowStep));
        await UiHarness.WaitUntilAsync(() => page.StepPage is { Crumb: "krok 1", Chosen.Index: 1 });

        var hold = Hold();
        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.Stage == "Przygotowywanie plików · ui_atlas.dat · Plik 1 z 2");
        page.Build.TimeLeft.Should().StartWith("0%");
        ui.Find<CustomStepView>().Single().IsEffectivelyEnabled.Should().BeFalse("the project stands still under its build");
        await ui.RenderBothAsync("k1-building");
        ui.Click(ui.Button(Strings.Creator_Stop));
        await UiHarness.WaitUntilAsync(() => page.Build.HasProblem);
        page.Build.ProblemText.Should().Be("Gotowe pliki zostają, a następne budowanie przygotuje pozostałe.");
        hold.SetResult();
    }

    [AvaloniaFact]
    public async Task The_author_looks_at_another_set_while_one_is_made_and_each_keeps_how_its_making_ended()
    {
        using var ui = await _work.OpenAsync(steps: _runner);
        var page = await StepsAsync(ui, Baker(Atlas, Titles));
        page.Session!.Change(project => project.WithLibraryNotice(new LibraryNotice(Module, "MIT", "https://example.org/font-baker", "Font Baker")));
        var step = await OpenAsync(ui, 0);
        Hold();
        await StartMakingAsync(ui);
        ui.Click(ui.Find<ListBox>("ItemList"));
        ui.Press(Key.End);
        (step.IsMaking, step.Chosen!.Index, step.Items[0].State.Label).Should().Be((true, 1, "Przetwarzanie 0%"));
        ui.Press(Key.Delete);
        step.Items.Should().HaveCount(2, "the list's keys do no more than its buttons, which are off");
        await ui.RenderBothAsync("k3-making-another");
        ui.Click(ui.Find<Button>("StopMaking"));
        await UiHarness.WaitUntilAsync(() => !step.IsMaking);

        _runner.OnJob = (job, _) => Task.FromResult<StepProblem?>(File.ReadAllText(job.Inputs[0].HostPath).StartsWith("the titles", StringComparison.Ordinal) ? StepProblem.ModuleFailed : null);
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => step.Items[1].HasProblem);
        (step.Items[0].State.Label, step.Items[1].Problem).Should().Be(("przerwano", "Moduł zakończył pracę z błędem."));
        page.CloseStep();
        await page.ReleaseAsAsync("1.0");
        await UiHarness.WaitUntilAsync(() => page.CanBuild);
        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.HasProblem);
        ui.Click(ui.Button(Strings.Creator_ShowStep));
        await UiHarness.WaitUntilAsync(() => page.StepPage is { Chosen: { Index: 1, HasProblem: true } });
        page.StepPage!.MakingProblem.Should().Be("Moduł zakończył pracę z błędem.", "the page tells what stopped the build");
        page.StepPage.CanMake.Should().BeTrue();
        ui.Push(TestStates.Idle(creatorMode: true) with { Version = 100, Games = [_work.LanternWithTestInstall(Guid.NewGuid())] });
        await UiHarness.WaitUntilAsync(() => !page.StepPage.CanMake);
    }

    [AvaloniaFact]
    public async Task Without_the_sandbox_steps_can_be_read_but_neither_added_nor_changed()
    {
        using var look = new ManualResetEventSlim();
        (_runner.IsAvailable, _runner.Look) = (false, look);
        using var ui = await _work.OpenAsync(steps: _runner);
        var page = await StepsAsync(ui, Baker(Atlas));
        var step = await OpenAsync(ui, 0);
        step.CanEdit.Should().BeTrue("the look at the sandbox takes a moment");
        look.Set();
        await UiHarness.WaitUntilAsync(() => !ui.Find<TextBox>("StepName").IsEffectivelyEnabled);
        page.CloseStep();
        await UiHarness.WaitUntilAsync(() => ui.Find<StepList>().Any(list => list.IsEffectivelyVisible));
        ui.Find<Button>("AddCustom").IsEffectivelyEnabled.Should().BeFalse();
        await ui.RenderBothAsync("k1-no-sandbox", () => ui.Find<Button>("AddCustom").BringIntoView(new Rect(0, 0, 10, 200)));

        step = await OpenAsync(ui, 0);
        (step.CanEdit, step.CanMake).Should().Be((false, false));
        ui.Find<TextBox>("StepName").IsEffectivelyEnabled.Should().BeFalse();
        await ui.RenderAsync("k3-no-sandbox");
    }

    [AvaloniaFact]
    public async Task A_step_s_row_names_what_each_set_lacks_and_the_versions_it_runs_on()
    {
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        using var ui = await _work.OpenAsync(steps: _runner);
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([.. _work.Detected, gog]) : null;
        var page = await StepsAsync(ui, Baker("data/ui.dat", "data/titles.dat", "data/menu.dat", "data/map.dat", Atlas), Baker(Titles) with { Only = [CreatorWorkspace.Lantern], Title = "" });
        await UiHarness.WaitUntilAsync(() => page.HasOffer);
        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.Cells.All(cell => cell.Review is not null) && page.Review.Steps[0].HasVersions);

        page.Review.Steps[0].Findings.Select(line => line.Text).Should().Equal(
            "Zestaw 1: Nie ma pliku „data/ui.dat” w grze ani w krokach przed tym.", "Zestaw 2: Nie ma pliku „data/titles.dat” w grze ani w krokach przed tym.",
            "Zestaw 3: Nie ma pliku „data/menu.dat” w grze ani w krokach przed tym.", "i jeszcze 1");
        page.Review.Steps.Select(row => (row.Summary, row.VersionsText, row.MadeText)).Should().Equal(("Czcionka z polskimi znakami", "Wszystkie wersje", ""),
            ("Własny moduł", "Tylko Steam", "jeszcze nie przetworzono"));
        await ui.RenderBothAsync("k1-problems", () => ui.Find<StepList>().Single(list => list.IsEffectivelyVisible).BringIntoView());
        var step = await OpenAsync(ui, 1);
        step.Row!.Versions.Select(version => version.IsOn).Should().Equal(true, false);
        await ui.RenderBothAsync("k3-versions");
    }

    public void Dispose() => _work.Dispose();

    // A step that makes one of the game's letters anew.
    private static CustomStep Baker(params string[] atlases) => new()
    {
        Title = "Czcionka z polskimi znakami",
        Items = [.. atlases.Select(atlas => new StepItem
        {
            Files = new(new Dictionary<string, string> { ["in:atlas"] = atlas, ["pkg:glyphs"] = "glyphs", ["out:atlas"] = atlas }.ToImmutableDictionary()),
            Runs = [new StepRun(Module, ["{in:atlas}", "{pkg:glyphs}/a.png", "{out:atlas}"])],
        })],
    };

    private static string Kind(string kind) => Text.Format(Strings.Creator_AddStepFile, ("kind", kind));

    private string Author(string path) => Path.Combine(_work.AuthorFolder, path);

    private string Game(string path) => Path.Combine(_work.GameFolder, path);

    // Keeps the module from ending with a file of the game until the test lets it.
    private TaskCompletionSource Hold()
    {
        var hold = new TaskCompletionSource();
        _runner.OnJob = async (job, token) =>
        {
            await (job.Inputs.Any(input => input.ModulePath.StartsWith("/in/", StringComparison.Ordinal)) ? hold.Task.WaitAsync(token) : Task.CompletedTask);
            return null;
        };
        return hold;
    }

    // Presses the page's button once the plan of the last change is there, which may move the button.
    private static async Task StartMakingAsync(UiHarness ui)
    {
        var step = ui.Page().StepPage!;
        var isStarted = false;
        step.PropertyChanged += (_, _) => isStarted |= step.IsMaking;
        // The list brings the chosen result into sight, which scrolls the page, too.
        UiHarness.Settle();
        await UiHarness.WaitUntilAsync(() => !ui.Page().Session!.IsPlanning && step.CanMake);
        ui.Click(ui.Find<Button>("Make"));
        await UiHarness.WaitUntilAsync(() => isStarted);
    }

    // The page of a custom step, opened by its row's pencil.
    private static async Task<CustomStepViewModel> OpenAsync(UiHarness ui, int index)
    {
        await UiHarness.WaitUntilAsync(() => ui.Find<StepList>().Any(list => list.IsEffectivelyVisible));
        ui.Find<ItemsControl>("StepRows").ScrollIntoView(index);
        UiHarness.Settle();
        ui.Click(ui.Button(ui.Page().Review.Steps[index].EditName));
        await UiHarness.WaitUntilAsync(() => ui.Page().StepPage?.Row is not null && ui.Find<CustomStepView>().Any());
        return ui.Page().StepPage!;
    }

    // The base in advanced mode with its steps in sight; every new file is a copy step, unless the test gives other steps.
    private async Task<ProjectPageViewModel> StepsAsync(UiHarness ui, params ProjectStep[] steps)
    {
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        page.Session!.Change(project => project with { OutputFolder = Path.Combine(_work.Root, "Packages") });
        page.ShowOperationsCommand.Execute(null);
        if (steps.Length > 0)
        {
            page.Session.ChangePart(part => part with { Mode = CreatorMode.Advanced, Steps = [.. steps] });
        }
        else
        {
            await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
            ui.Click(ui.Find<RadioButton>("AdvancedMode"));
            await ui.AnswerAsync(Strings.Creator_ToAdvancedConfirm);
        }

        await UiHarness.WaitUntilAsync(() => page.Review.IsAdvanced && page.Review.Steps.Count > 0);
        return page;
    }
}
