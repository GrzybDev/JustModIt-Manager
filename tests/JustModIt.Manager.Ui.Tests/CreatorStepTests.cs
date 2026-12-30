using System.Collections.Immutable;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Tests.TestSupport;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Ui.Pages.Creator;
using JustModIt.Manager.Ui.Tests.TestSupport;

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
    public async Task An_author_gives_a_step_its_files_and_arguments_and_builds_a_package_with_them()
    {
        using var ui = await _work.OpenAsync(steps: _runner);
        var page = await StepsAsync(ui, new CopyFileStep("glyphs/a.png", "glyphs/a.png"),
            new CustomStep { Items = [new StepItem { Files = new(new Dictionary<string, string> { ["in:ui-atlas"] = "" }.ToImmutableDictionary()), Runs = [new StepRun(Module, [])] }] });
        var step = await OpenAsync(ui, 1);
        ui.Pickers.File = Game(Atlas);
        ui.Click(ui.Button(step.Files[0].ChangeName));
        await UiHarness.WaitUntilAsync(() => step.Files[0].Path == Atlas);
        ui.Pickers.Folder = Author("glyphs");
        ui.Click(ui.Button(Kind("folder")));
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 2);
        ui.Shell.Toasts.Items.Should().ContainSingle().Which.Title.Should().Be(Text.Format(Strings.Creator_CopiesTaken, ("count", 1)));
        ui.Click(ui.Button(Kind("out")));
        await UiHarness.WaitUntilAsync(() => step.Files is [_, _, { IsAsking: true }]);
        step.Files.Select(file => file.Name).Should().Equal("{in:ui-atlas}", "{pkg:glyphs}", "{out:result}");
        page.Review.Steps.Should().ContainSingle("the letters belong to the step now");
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
        await UiHarness.WaitUntilAsync(() => !page.HasBlockedText);
        ui.Shell.Toasts.Items.ToList().ForEach(ui.Shell.Toasts.Dismiss);
        await ui.RenderAsync("k3-done-whole", 1350);

        ui.Press(Key.Escape);
        await UiHarness.WaitUntilAsync(() => page.StepPage is null && page.CanBuild == page.Session!.Project.Metadata.Version.Length > 0);
        var row = page.Review.Steps.Single();
        (row.Summary, row.Detail, row.MadeText).Should().Be(("Czcionka z polskimi znakami", "font-baker.wasm · 1 wynik", "jeszcze nie przetworzono"));
        await page.ReleaseAsAsync("1.0");
        await UiHarness.WaitUntilAsync(() => page.CanBuild);
        page.BeforeItems.Should().Contain(item => item.Text == "Do przetworzenia: 1 plik");
        await ui.RenderBothAsync("k1-row");

        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.IsBuilt, () => page.Build.ProblemText);
        _runner.Works.Should().HaveCount(2, "the module runs twice, so one that gives another file every time is told");
        await UiHarness.WaitUntilAsync(() => row.MadeText == "gotowe");
        await ui.RenderBothAsync("k1-row-made", () => ui.Find<StepList>().Single(list => list.IsEffectivelyVisible).BringIntoView());
        await using var package = await ZipFile.OpenReadAsync(page.Build.First!.Path, TestContext.Current.CancellationToken);
        package.Entries.Select(entry => entry.FullName).Should().BeEquivalentTo(
            "files/modules/tools/font-baker.wasm", "files/steps/glyphs/a.png", "files/steps/glyphs/e.png", "manifest.json");

        _work.Author("glyphs/a.png", "ą, drawn anew");
        page.OnWindowActivated();
        await UiHarness.WaitUntilAsync(() => page.Cell!.Changes.Count > 0 && row.MadeText == "jeszcze nie przetworzono");
        page.Cell!.Changes.Select(change => change.Name).Should().Equal(["ui_atlas.dat"], "it is made with the changed letter");
    }

    [AvaloniaFact]
    public async Task Every_way_back_leads_from_a_step_s_page_to_the_steps_and_a_step_taken_off_comes_back()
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
        ui.Press(Key.Down);
        step.Chosen!.Index.Should().Be(1);
        step.Files.Select(file => file.Path).Should().Equal(Titles, "glyphs", Titles);
        page.Session.Part.Steps.Should().Equal(baker, new DeleteFileStep("data/config.xml"));

        ui.Click(ui.Button(step.Row!.RemoveName));
        await UiHarness.WaitUntilAsync(() => page.StepPage is null && page.Review.Steps.Count == 1);
        ui.Click(ui.Button(Strings.Creator_UndoAccept));
        await UiHarness.WaitUntilAsync(() => page.Review.Steps.Count == 2);
        page.Session.Part.Steps.Should().Equal(baker, new DeleteFileStep("data/config.xml"));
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
