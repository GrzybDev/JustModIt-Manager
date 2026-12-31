using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Creator;
using JustModIt.Manager.Ui.Tests.TestSupport;

namespace JustModIt.Manager.Ui.Tests;

/// <summary>The files of the author's folder that no step of an advanced part takes.</summary>
public sealed class CreatorOutsideTests : IDisposable
{
    private readonly CreatorWorkspace _work = new();

    public void Dispose() => _work.Dispose();

    [AvaloniaFact]
    public async Task A_file_added_after_the_steps_goes_in_with_one_click_or_stays_out_for_good()
    {
        using var ui = await _work.OpenAsync();
        ui.Agent.Answer = _work.Answer;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        page.Session!.ChangePart(part => part.ToAdvanced([(page.Cell!.Key.Version, page.Session.Review!.Plan)]));
        page.Session.Change(project => project with { OutputFolder = Path.Combine(_work.Root, "Packages") });
        await page.ReleaseAsAsync("1.0");
        await BuildAsync(ui);
        var steps = page.Session.Part.Steps.Count;
        page.Review.OutsideRules.Should().BeEmpty();

        _work.Author("mods/voices.pak", "the voices of a new scene");
        _work.Author("data/strings.bin", "strings changed once more for the next release");
        ui.Window.Activate();
        await UiHarness.WaitUntilAsync(() => page.Review.OutsideRules.Count == 1);
        await page.ReleaseAsAsync("1.1");
        var row = page.Review.OutsideRules[0];
        row.Title.Should().Be("mods/voices.pak nie jest w żadnym kroku");
        row.Text.Should().Be("Paczka go nie zawiera. Jeśli należy do spolszczenia, dołącz go.");
        page.Cell!.ChangedText.Should().Be("Od paczki v1.0 zmieniły się 2 pliki:");
        page.Cell.Changes.Select(change => (change.KindText, change.Name, change.KindTone)).Should().Equal(
            ("Łatka", "strings.bin", Tone.Neutral), ("Poza paczką", "voices.pak", Tone.Info));
        page.BeforeItems.Should().ContainSingle(item => item.Text == "Poza paczką: 1 plik" && !item.IsMissing);
        await UiHarness.WaitUntilAsync(() => page.CanBuild, () => page.BlockedText);
        ui.Unnamed().Should().BeEmpty();
        await ui.RenderBothAsync("creator-outside-one", () => ui.Button(Strings.Creator_Include, row).BringIntoView());
        await ui.RenderAsync("creator-outside-one-whole", 1600);

        Tap(ui, ui.Button(Strings.Creator_Include, row));
        await UiHarness.WaitUntilAsync(() => page.Review.OutsideRules.Count == 0);
        page.Session.Part.Steps[^1].Should().Be(new CopyFileStep("mods/voices.pak", "mods/voices.pak"));
        var toast = ui.Shell.Toasts.Items[^1];
        toast.Title.Should().Be($"voices.pak jest teraz krokiem {steps + 1}");
        page.ShowOperationsCommand.Execute(null);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        page.Review.Steps[^1].IsAdded.Should().BeTrue();
        await ui.RenderAsync("creator-outside-put-in", 1600);
        ui.Click(ui.Button(Strings.Creator_UndoAccept, toast));
        await UiHarness.WaitUntilAsync(() => page.Review.OutsideRules.Count == 1);
        page.Session.Part.Steps.Should().HaveCount(steps);

        foreach (var file in new[] { "notes.txt", "projects/scene.psd", "projects/scene.aep" })
        {
            _work.Author(file, "a working file");
        }

        ui.Window.Activate();
        await UiHarness.WaitUntilAsync(() => page.Review.OutsideRules is [{ Members.Count: 4 }]);
        row = page.Review.OutsideRules[0];
        row.Title.Should().Be("4 pliki z folderu nie są w żadnym kroku");
        row.Files!.AreShown = true;
        await ui.RenderAsync("creator-outside-several", 2100);
        Tap(ui, ui.Button(Strings.Creator_AnswerEachFile, row));
        await UiHarness.WaitUntilAsync(() => page.Review.OutsideRules.Count == 4);
        ui.Button(Strings.Creator_Skip, page.Review.OutsideRules.Single(rule => rule.Path == "notes.txt")).Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        await UiHarness.WaitUntilAsync(() => page.Review.AcceptedRules.Count == 1);
        (ui.Window.FocusManager?.GetFocusedElement() as Button)?.Content.Should().Be(Strings.Creator_UndoAccept, "what was pressed can be taken back at once");
        page.Review.AcceptedRules[0].Title.Should().Be("notes.txt zostaje poza paczką");
        page.Review.Counts.Should().Be("2 kroki · 1 łatka · 1 kopia");
        foreach (var file in new[] { "projects/scene.psd", "projects/scene.aep" })
        {
            Tap(ui, ui.Button(Strings.Creator_Skip, page.Review.OutsideRules.Single(rule => rule.Path == file)));
            await UiHarness.WaitUntilAsync(() => page.Review.OutsideRules.All(rule => rule.Path != file));
        }

        await ui.RenderAsync("creator-outside-left-out", 1600);
        Tap(ui, ui.Button(Strings.Creator_Include, page.Review.OutsideRules.Single()));
        await UiHarness.WaitUntilAsync(() => page.Review.OutsideRules.Count == 0 && page.CanBuild);
        page.BeforeItems.Should().NotContain(item => item.Text.StartsWith("Poza paczką", StringComparison.Ordinal));
        await BuildAsync(ui);
        page.Session.Review!.Plan.Operations.Select(operation => operation.Path).Should().Contain("mods/voices.pak").And.NotContain("notes.txt");

        _work.Author("notes.txt", "notes that grow with every release");
        ui.Window.Activate();
        await UiHarness.WaitUntilAsync(() => page.Cell!.Changes.Count == 1);
        page.Cell.Changes[0].Should().Match<OperationRow>(change => change.Name == "notes.txt" && change.KindTone == Tone.Neutral);
        page.Review.OutsideRules.Should().BeEmpty("the author left the file out for good");
    }

    [AvaloniaFact]
    public async Task A_table_tells_of_a_file_outside_the_steps_in_every_version_s_cell()
    {
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        using var ui = await _work.OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([.. _work.Detected, gog]) : null;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.HasOffer);
        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.Cells.All(cell => cell is { IsCompared: true, Review: not null }));
        page.Session!.ChangePart(part => part.ToAdvanced([.. page.Cells.Select(cell => (cell.Key.Version, cell.Review!.Plan))]));
        _work.Author("mods/voices.pak", "the voices of a new scene");
        ui.Window.Activate();

        await UiHarness.WaitUntilAsync(() => page.Cells.All(cell => cell.Brief.Label == "Poza paczką: 1 plik"), () => string.Join('|', page.Cells.Select(cell => cell.Brief.Label)));
        page.BeforeItems.Should().ContainSingle(item => item.Text == "Poza paczką: 1 plik", "the versions share the file");
        await ui.RenderBothAsync("creator-outside-table");
        ui.Click(ui.Button(page.Cells[1].Name));
        await UiHarness.WaitUntilAsync(() => page.IsPanelOpen && page.Review.OutsideRules.Count == 1);
        await ui.RenderBothAsync("creator-outside-panel", () => ui.Button(Strings.Creator_Include, page.Review.OutsideRules[0]).BringIntoView());
        Tap(ui, ui.Button(Strings.Creator_Include, page.Review.OutsideRules[0]));

        await UiHarness.WaitUntilAsync(() => page.Cells.All(cell => cell.Review!.Plan.Operations.Any(operation => operation.Path == "mods/voices.pak")));
        page.Session.Part.Steps[^1].Only.Should().BeEmpty("both versions take it the same way");
    }

    private static async Task BuildAsync(UiHarness ui)
    {
        var page = ui.Page();
        await UiHarness.WaitUntilAsync(() => page.CanBuild, () => page.BlockedText);
        var built = page.Build.First?.Path;
        // The toasts stand over the button.
        ui.Shell.Toasts.Items.ToList().ForEach(ui.Shell.Toasts.Dismiss);
        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.IsBuilt && page.Build.First?.Path != built, () => page.Build.ProblemText);
    }

    private static void Tap(UiHarness ui, Control control)
    {
        control.BringIntoView();
        UiHarness.Settle();
        ui.Click(control);
    }
}
