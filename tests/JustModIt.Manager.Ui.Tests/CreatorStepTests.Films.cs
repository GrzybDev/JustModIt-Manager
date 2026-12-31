using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Creator.Tests.TestSupport;
using JustModIt.Manager.Host;
using JustModIt.Manager.Host.Tests.TestSupport;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Platform.Windows;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Protocol.Views;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Creator;
using JustModIt.Manager.Ui.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace JustModIt.Manager.Ui.Tests;

// The presets of a step with films, over a stand-in of FFmpeg that knows a film's codec by what the film's file says.
public sealed partial class CreatorStepTests
{
    private const string Subtitles = "subtitles={pkg:subtitles}:fontsdir={pkg:fonts}";

    [AvaloniaFact]
    public async Task Films_with_matching_subtitles_are_there_when_the_step_is_added_and_the_build_makes_them_with_one_copy_of_the_fonts()
    {
        AddFilms("intro", "credits", "ending_a", "logo");
        _work.Author("subs/ending_pl.ass", Ass("Do zobaczenia"));
        await AddFontAsync();
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas), new CopyFileStep("subs/intro_pl.ass", "subs/intro_pl.ass"));
        var hold = Hold();
        var step = await AddFfmpegAsync(ui);

        step.Items.Select(row => (row.Name, row.State.Label)).Should().Equal(
            ("Movies/credits.mp4", "Odczytywanie filmu"), ("Movies/ending_a.mp4", "Odczytywanie filmu"), ("Movies/intro.mp4", "Odczytywanie filmu"));
        page.Session!.Part.Steps.Should().HaveCount(2, "the subtitles are the step's own now");
        (page.CanBuild, page.BlockedText).Should().Be((false, ""), "a build waits for the films, with nothing for the author to put right");
        await ui.RenderBothAsync("k2-reading");
        hold.SetResult();
        await UiHarness.WaitUntilAsync(() => step.Items.All(row => row.State.Label == "jeszcze nie przetworzono") && step.MatchedText.Length > 0);
        step.MatchedText.Should().Be("Dopasowano po nazwie: 3 z 4 filmów w grze");
        step.FontsText.Should().Be("Czcionki: fonts/ (Inter)");
        step.Items[2].Detail.Should().Be("subs/intro_pl.ass · zastępuje plik gry");
        step.About.Should().Be("FFmpeg · U gracza od ok. 1 do 2 min, zależnie od komputera · W paczce: 303,2\u00a0KB", "the size and the length of its films tell how long it takes");
        ItemsOf(page).Should().OnlyContain(item => item.Runs.Count == 2 && item.Runs[0].Segments == new StepSegments(2, 10) && item.MadeFrom == 9);
        step.Title = "Filmy z napisami";
        ui.Unnamed().Should().BeEmpty();
        await ui.RenderBothAsync("k2-subtitles");
        await ui.RenderAsync("k2-subtitles-whole", 1300);

        ui.Pickers.File = Game("Movies/logo.mp4");
        ui.Click(ui.Button(Strings.Creator_ChooseFilm));
        await UiHarness.WaitUntilAsync(() => step.Items is [_, _, _, { State.Label: "jeszcze nie przetworzono" }]);
        step.Unmatched.Should().BeEmpty();
        ui.Click(ui.Find<ListBox>("ItemList"));
        ui.Press(Key.Home);
        ui.Press(Key.Delete);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 3);
        ui.Click(ui.Button(Strings.Creator_UndoAccept, ui.Shell.Toasts.Items[^1]));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 4 && page.HasBlockedText == false);

        step.Chosen = step.Items[0];
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => step.Items[0].State.Tone == Tone.Success);
        await page.ReleaseAsAsync("1.1");
        await UiHarness.WaitUntilAsync(() => page.CanBuild);
        page.BeforeItems.Should().Contain(item => item.Text.StartsWith("Do przetworzenia: 3 pliki (ok. ", StringComparison.Ordinal));
        // The toasts stand over the button.
        await UiHarness.WaitUntilAsync(() => ui.Shell.Toasts.Items.Count == 0);
        hold = Hold();
        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.Stage.Contains("Plik 1 z 3", StringComparison.Ordinal) && _runner.Report is not null);
        ui.Clock.Advance(TimeSpan.FromMinutes(1));
        _runner.Report!(0.9);
        await UiHarness.WaitUntilAsync(() => page.Build.TimeLeft == "30% · zostało ok. 3\u00a0min", () => page.Build.TimeLeft);
        await ui.RenderBothAsync("k2-building");
        hold.SetResult();
        await UiHarness.WaitUntilAsync(() => page.Build.IsBuilt, () => page.Build.ProblemText);
        // The ready package comes into sight from under the step's page.
        await UiHarness.WaitUntilAsync(() => TopOf(ui.Find<BuiltCard>().Single()) + 100 < TopOf(ui.Find<Button>("BuildButton")));
        await using var package = await ZipFile.OpenReadAsync(page.Build.First!.Path, TestContext.Current.CancellationToken);
        package.Entries.Select(entry => entry.FullName).Where(entry => !entry.StartsWith("files/steps/parts-", StringComparison.Ordinal)).Should().BeEquivalentTo("manifest.json",
            "files/steps/fonts/Inter-Regular.ttf", "files/steps/subs/intro_pl.ass", "files/steps/subs/credits_pl.ass", "files/steps/subs/ending_a_pl.ass", "files/steps/subs/ending_pl.ass");

        _work.Author("subs/intro_pl.ass", Ass("Witaj"));
        page.OnWindowActivated();
        await UiHarness.WaitUntilAsync(() => step.Items[2].State.Tone == Tone.Neutral);
        step.Chosen = step.Items[2];
        step.CanMake.Should().BeTrue();
        ui.Push(TestStates.Idle(creatorMode: true) with { Version = 100, Games = [_work.LanternWithTestInstall(Guid.NewGuid())] });
        await UiHarness.WaitUntilAsync(() => !step.CanMake);
        step.StillName.Should().BeEmpty("the game holds the package's film now");
        await ui.RenderAsync("k2-test-installed", 1200);

        double TopOf(Control control) => control.TranslatePoint(default, ui.Window)!.Value.Y;
    }

    [AvaloniaTheory]
    [InlineData("lost-frames", "Film Movies/intro.mp4 pocięty na części gubi klatki. Krok może przetworzyć go w całości.")]
    [InlineData("no-space", "Na dysku z danymi aplikacji brakuje miejsca na przygotowywane pliki.")]
    [InlineData("no-ffmpeg", "Nie udało się pobrać FFmpeg, więc nie można przetworzyć filmów.")]
    public async Task A_build_that_stops_at_a_film_says_why(string reason, string text)
    {
        AddFilms("intro");
        await AddFontAsync();
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);
        await page.ReleaseAsAsync("1.0");
        await UiHarness.WaitUntilAsync(() => page.CanBuild && !step.IsReading && ItemsOf(page)[0].Runs.Count == 2);
        page.CloseStep();
        var ffmpeg = _runner.OnRun!;
        _runner.OnRun = (args, files) => reason == "lost-frames" && args[^1] == "/out/.result" ? FakeFfmpeg.Frames(199) : ffmpeg(args, files);
        _runner.OnJob = (_, _) => reason == "no-space" ? throw IOErrors.DiskFull() : Task.FromResult<StepProblem?>(null);
        ui.Agent.Answer = request => request is PrepareModule ? reason == "no-ffmpeg" ? new ModulePrepared(Failure: JobFailureReason.Offline) : new ModulePrepared(Author(Module)) : null;

        ui.Click(ui.Find<Button>("BuildButton"));
        await UiHarness.WaitUntilAsync(() => page.Build.HasProblem);

        page.Build.ProblemText.Replace("\u200b", "", StringComparison.Ordinal).Should().Be(text);
        await ui.RenderAsync($"k1-build-{reason}");
        if (reason == "lost-frames")
        {
            ui.Click(ui.Button(Strings.Creator_ShowStep));
            await UiHarness.WaitUntilAsync(() => page.StepPage is { Items: [{ ActionText: "Przetwarzaj w całości" }] });
            (page.CanBuild, page.BlockedText).Should().Be((false, "Najpierw trzeba poprawić problem w kroku 2."), "the film would lose them again");
        }
    }

    [AvaloniaFact]
    public async Task Every_film_says_what_stands_in_its_way_and_how_the_author_gets_past_it()
    {
        AddFilms("a", "d", "e", "f", "g", "h", "i_the_ending_of_the_first_chapter_as_the_credits_begin");
        _work.Game("Movies/b.bk2", "KB2, a film of Bink 2");
        _work.Author("subs/b.ass", Ass("b"));
        _work.Game("Movies/c.mp4", "hevc film");
        _work.Author("subs/c.ass", Ass("c"));
        _work.Game("Movies/logo.mp4", "h264 film");
        await AddFontAsync();
        _runner.OnJob = (job, _) => Task.FromResult<StepProblem?>(job.Inputs[0].HostPath.EndsWith("d.mp4", StringComparison.Ordinal) || job.Inputs.Any(input => input.HostPath.EndsWith("e_pl.ass", StringComparison.Ordinal)) ? StepProblem.ModuleFailed : null);
        _runner.OnLog = job => job.Inputs.Any(input => input.HostPath.EndsWith("f_pl.ass", StringComparison.Ordinal)) ? "Invalid UTF-8 in decoded subtitles text" : "";
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);
        ui.Pickers.Files = [Game("Movies/logo.mp4")];
        ui.Click(ui.Find<Button>("AddItem"));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 10 && step.Items.Count(row => row.HasProblem) == 6, () => string.Join('\n', step.Items.Select(row => row.Spoken)));

        step.Items.Where(row => row.HasProblem).Select(row => (row.Name, row.Problem, row.ActionText)).Should().Equal(
            ("Movies/b.bk2", "Filmów Bink 2 nie można odczytać ani zapisać. Gotowy film można dołączyć do paczki krokiem „Skopiuj plik”.", ""),
            ("Movies/c.mp4", "HEVC można odczytać, ale nie zapisać, więc film nie zachowa formatu", ""), ("Movies/d.mp4", "Pliku nie można odczytać jako filmu", ""),
            ("Movies/e.mp4", "subs/e_pl.ass nie jest plikiem napisów", ""), ("Movies/f.mp4", "Nie można odczytać pliku subs/f_pl.ass; pomoże zapisanie go w UTF-8", ""),
            ("Movies/logo.mp4", "Brak napisów o tej nazwie", "Wybierz napisy…"));
        page.BlockedText.Should().Be("Najpierw trzeba poprawić 6 problemów w kroku 2.", "each of these films would stop the build, the last one after hours");
        step.Chosen = step.Items[4];
        step.CanMake.Should().BeFalse("its subtitles would not show");
        var frames = _runner.OnRun!;
        _runner.OnRun = (args, files) => args[^1] == "/out/.result" ? FakeFfmpeg.Frames(199) : frames(args, files);
        step.Chosen = step.Items[6];
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => step.Items[6].ActionText.Length > 0);
        step.Items[6].Problem.Should().Be("Film pocięty na części gubi klatki");
        _runner.OnRun = frames;
        step.Chosen = step.Items[7];
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => step.Items[7].HasNote);
        step.Items[7].Note.Should().Be("Wynik jest 2,3× większy od oryginału. Mniejszy plik da wyższa wartość -crf w argumentach.");
        var hold = Hold();
        step.Chosen = step.Items[8];
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => _runner.Report is not null);
        ui.Clock.Advance(TimeSpan.FromMinutes(1));
        _runner.Report!(0.3);
        await UiHarness.WaitUntilAsync(() => step.TimeLeft.Length > 0);
        step.MakingName.Should().BeEmpty("the page shows the film");
        await ui.RenderBothAsync("k2-making-with-preview", () => ui.Find<Border>("Preview").BringIntoView());
        step.Chosen = step.Items[0];
        UiHarness.Settle();
        step.MakingName.Should().StartWith("i_the_ending");
        step.IsMaking.Should().BeTrue("the author may look at another film meanwhile");
        string[] asked = [.. ui.Pickers.Asked];
        step.Items[8].State.Label.Should().Be("Przetwarzanie 30%");
        ui.Find<Button>("EditArguments").IsEffectivelyEnabled.Should().BeFalse();
        ui.Click(ui.Find<ListBox>("ItemList"));
        ui.Press(Key.Delete);
        ui.Press(Key.Enter);
        (ItemsOf(page).Count, ui.Pickers.Asked).Should().BeEquivalentTo((10, asked), "the list's keys do no more than its buttons, which are off");
        step.Chosen = step.Items[0];
        UiHarness.Settle();
        await ui.RenderAsync("k2-states-making", 1300);
        ui.Click(ui.Button(Strings.Creator_Stop));
        await UiHarness.WaitUntilAsync(() => !step.IsMaking);
        hold.SetResult();
        step.Items[8].State.Label.Should().Be("przerwano");
        await ui.RenderAsync("k2-states", 1300);
        ui.Find<ListBox>("ItemList").ScrollIntoView(9);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(600));
        await ui.RenderAsync("k2-states-end", 1300);

        step.Chosen = step.Items[6];
        UiHarness.Settle();
        ui.Find<ListBox>("ItemList").ContainerFromIndex(6)!.Focus();
        ui.Press(Key.Enter);
        await UiHarness.WaitUntilAsync(() => !step.Items[6].HasProblem);
        ItemsOf(page)[6].Runs.Should().ContainSingle().Which.Segments.Should().BeNull("Enter does what the row's link says");
        _work.Author("subs/title.srt", "1\n00:00:01,000 --> 00:00:02,000\nLogo\n");
        page.OnWindowActivated();
        await UiHarness.WaitUntilAsync(() => step.Unmatched.Count == 1);
        step.Chosen = step.Items[9];
        UiHarness.Settle();
        ui.Pickers.File = Author("subs/title.srt");
        // Films that are read while the author holds the button show the rows anew, which must not take the press away.
        var choose = ui.Button("Wybierz napisy…");
        ui.Hold(choose);
        step.Show();
        ui.Release(choose);
        await UiHarness.WaitUntilAsync(() => step.Items[9].State.Label == "jeszcze nie przetworzono" && !step.Items[9].HasProblem);
    }

    [AvaloniaFact]
    public async Task A_film_that_another_store_ships_otherwise_needs_a_step_of_its_own()
    {
        AddFilms("intro", "credits");
        await AddFontAsync();
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        await File.WriteAllTextAsync(Path.Combine(gog.Game.InstallDirectory, "Movies", "intro.mp4"), "h264 film, another cut", TestContext.Current.CancellationToken);
        using var ui = await OpenWithFfmpegAsync(gog);
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        await UiHarness.WaitUntilAsync(() => page.HasOffer);
        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.Cells.All(cell => cell.Review is not null));
        page.ShowOperationsCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => ui.Find<StepList>().Any(list => list.IsEffectivelyVisible));
        var step = await AddFfmpegAsync(ui);

        await UiHarness.WaitUntilAsync(() => step.Items is [{ HasProblem: false }, { HasProblem: true }]);
        step.Items[1].Problem.Should().Be("W wersji GOG ten film jest innym plikiem. Ta wersja potrzebuje osobnego kroku, a oba kroki trzeba ograniczyć do ich wersji.");
        page.BlockedText.Should().Be("Podstawa · GOG: Najpierw trzeba poprawić problem w kroku 2.", "the release has no version yet, which is not what keeps GOG's package back");
        await ui.RenderBothAsync("k2-other-version");
        step.Row!.Versions[1].IsOn = false;
        await UiHarness.WaitUntilAsync(() => !step.Items[1].HasProblem);
        ItemsOf(page).Should().OnlyContain(item => item.MadeFrom == 9 && item.Runs.Count == 2);

        // The store updates the film, which leaves the step without a version it was made for.
        await File.WriteAllTextAsync(Game("Movies/intro.mp4"), "h264 film, remastered", TestContext.Current.CancellationToken);
        page.OnWindowActivated();
        await page.CheckAsync(anyway: true);
        await UiHarness.WaitUntilAsync(() => ItemsOf(page)[1].MadeFrom == 21 && !step.Items[1].HasProblem);
    }

    [AvaloniaFact]
    public async Task Hundreds_of_films_are_read_behind_the_author_s_changes_and_scroll_in_a_list_of_their_own()
    {
        AddFilms([.. Enumerable.Range(1, 300).Select(film => $"film_{film:000}_with_a_name")]);
        _work.Author("subs/other.ass", Ass("other"));
        await AddFontAsync();
        using var ui = await OpenWithFfmpegAsync();
        await StepsAsync(ui, new DeleteFileStep(Atlas));
        var film = new TaskCompletionSource();
        _runner.OnJob = async (job, token) =>
        {
            await (job.Stages[0].Runs[0].Contains("framemd5") ? film.Task.WaitAsync(token) : Task.CompletedTask);
            return null;
        };
        var step = await AddFfmpegAsync(ui);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 300 && _runner.Works.Count == 1);
        ui.Pickers.File = Author("subs/other.ass");
        ui.Click(ui.Button(step.Items[0].ChangeName));
        await UiHarness.WaitUntilAsync(() => _runner.Works.Count == 2);
        _runner.Works.Last().Jobs[0].Inputs.Should().Contain(input => input.HostPath.EndsWith("other.ass", StringComparison.Ordinal), "the author's change does not wait for hundreds of films");
        step.Chosen = step.Items[249];
        await UiHarness.WaitUntilAsync(() => _runner.Works.Count == 3);
        _runner.Works.Last().Jobs.First(job => job.Stages[0].Runs[0].Contains("framemd5")).Inputs.Should().ContainSingle().Which.HostPath.Should().EndWith("film_250_with_a_name.mp4", "nor does the film the author chose");
        film.SetResult();
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 300 && step.Items.All(row => row.State.Label == "jeszcze nie przetworzono"), () => step.Items.Count(row => row.State.IsBusy).ToString(Text.Culture));

        _runner.Works.Should().HaveCount(3, "FFmpeg starts once for all that is left");
        var list = ui.Find<ListBox>("ItemList");
        list.GetRealizedContainers().Count().Should().BeLessThan(20);
        ui.Click(list);
        ui.Press(Key.End);
        step.Chosen!.Index.Should().Be(299);
        await ui.RenderBothAsync("k2-300-films");
        list.ContainerFromIndex(299)!.IsEffectivelyVisible.Should().BeTrue();
        await ui.RenderAsync("k2-300-films-whole", 1300);
    }

    [AvaloniaFact]
    public async Task Without_fonts_the_app_s_own_goes_into_the_folder_and_plain_subtitles_take_the_look_the_author_gives_them()
    {
        AddFilms("intro", "outro");
        File.Delete(Author("subs/intro_pl.ass"));
        _work.Author("subs/intro_pl.srt", "");
        await File.WriteAllBytesAsync(Author("subs/intro_pl.srt"), [.. "1\n00:00:01,000 --> 00:00:02,000\nZa"u8, 0xBF, .. "\n"u8], TestContext.Current.CancellationToken);
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);

        await UiHarness.WaitUntilAsync(() => step.LacksFonts);
        page.BlockedText.Should().Be("Najpierw trzeba poprawić problem w kroku 2.", "FFmpeg would leave the subtitles out without a word");
        page.Review.Steps[1].Findings.Select(line => line.Text).Should().Equal("Brakuje folderu z czcionkami");
        await ui.RenderBothAsync("k2-no-fonts");
        ui.Click(ui.Find<Button>("UseInter"));
        await UiHarness.WaitUntilAsync(() => step.AsksForLook && ItemsOf(page)[0].Runs.Count == 2);
        Directory.GetFiles(Author("fonts")).Select(Path.GetFileName).Should().BeEquivalentTo("Inter-Regular.ttf", "Inter-Bold.ttf");
        step.FontsText.Should().Be("Czcionki: fonts/ (Inter)");
        step.Items[0].Detail.Should().Be("subs/intro_pl.srt · kodowanie Windows-1250 · zastępuje plik gry");
        await ui.RenderAsync("k2-inter");

        await AddFontAsync("Ember");
        page.OnWindowActivated();
        await UiHarness.WaitUntilAsync(() => step.HasFontChoice);
        ui.Click(Pill(ui, "Ember"));
        ui.Click(Pill(ui, "Duża"));
        await UiHarness.WaitUntilAsync(() => !page.Session!.IsPlanning && step.SizeChoices[2].IsOn);
        ItemsOf(page)[0].Runs[0].Arguments.Should().Contain(argument => argument.Contains(Subtitles + ":force_style='FontName=Ember,FontSize=22':charenc=CP1250", StringComparison.Ordinal));
        _runner.OnLog = job => job.Outputs.Count == 1 && job.Inputs.Any(input => input.ModulePath.StartsWith("/pkg/", StringComparison.Ordinal))
            ? "fontselect: failed to find any fallback with glyph 0x0 for font: (Ember Serif, 400, 0)\nfontselect: failed to find any fallback with glyph 0x105 for font: (Ember, 400, 0)\nfontselect: failed to find any fallback with glyph 0x17C for font: (Ember, 400, 0)"
            : "";
        ui.Click(Pill(ui, "Mała"));
        await UiHarness.WaitUntilAsync(() => step.FontProblems.Count == 2);
        step.FontProblems.Should().Equal("W folderze z czcionkami nie ma „Ember Serif”.", "Czcionka „Ember” nie ma znaków: ą ż.");
        ui.Unnamed().Should().BeEmpty();
        await UiHarness.WaitUntilAsync(() => page.BlockedText == "Najpierw trzeba poprawić problem w kroku 2.", () => page.BlockedText);
        page.CanBuild.Should().BeFalse("FFmpeg would leave the subtitles out without a word");
        await ui.RenderBothAsync("k2-font-problems");

        _runner.OnLog = null;
        File.Delete(Author("fonts/Ember-Regular.ttf"));
        page.OnWindowActivated();
        await UiHarness.WaitUntilAsync(() => !step.HasFontChoice && step.FontProblems.Count == 0
            && ItemsOf(page).TrueForAll(item => item.Runs.Any(run => run.Arguments.Any(argument => argument.Contains(item.Files["pkg:subtitles"].EndsWith(".srt", StringComparison.Ordinal) ? "FontName=Inter" : Subtitles, StringComparison.Ordinal)))));
    }

    [AvaloniaFact]
    public async Task Subtitles_finished_later_go_to_their_film_and_a_film_that_is_not_on_the_list_is_told_until_it_is_added()
    {
        AddFilms("credits", "intro", "logo", "outro");
        File.Delete(Author("subs/credits_pl.ass"));
        await AddFontAsync();
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);
        ui.Pickers.Files = [Game("Movies/logo.mp4")];
        ui.Click(ui.Find<Button>("AddItem"));
        await UiHarness.WaitUntilAsync(() => step.Items is [_, _, { HasProblem: true }]);
        step.MatchedText.Should().Be("Dopasowano po nazwie: 2 z 4 filmów w grze");

        _work.Author("subs/credits_pl.ass", Ass("Napisy"));
        _work.Author("subs/logo_pl.ass", Ass("Logo"));
        page.OnWindowActivated();
        await UiHarness.WaitUntilAsync(() => step.Items is [_, _, { HasProblem: false }] && step.Unmatched.Count == 1);
        (step.Unmatched[0].Text, step.MatchedText).Should().Be(("subs/credits_pl.ass pasuje do filmu Movies/credits.mp4", "Dopasowano po nazwie: 3 z 4 filmów w grze"));
        await ui.RenderBothAsync("k2-late-files");
        ui.Click(ui.Button(Strings.Creator_AddToList));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 4 && step.Unmatched.Count == 0);

        step.Chosen!.Name.Should().Be("Movies/credits.mp4");
        ui.Click(ui.Button(step.Items[0].RemoveName));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 3);
        (step.Chosen!.Name, step.Unmatched.Single().Film).Should().Be(("Movies/credits.mp4", "Movies/intro.mp4"), "the page goes on with the film it shows");
        ui.Click(ui.Button(Strings.Creator_UndoAccept, ui.Shell.Toasts.Items[^1]));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 4);
        (step.Items[0].Name, step.Chosen!.Name).Should().Be(("Movies/intro.mp4", "Movies/credits.mp4"));

        // A look at another preset loses nothing the author chose.
        var before = page.Session!.Part.Steps[1];
        ui.Click(Pill(ui, "Inna ścieżka dźwięku"));
        await UiHarness.WaitUntilAsync(() => step.IsAudio);
        ui.Click(ui.Button(Strings.Creator_UndoAccept, ui.Shell.Toasts.Items[^1]));
        await UiHarness.WaitUntilAsync(() => !step.IsAudio);
        page.Session.Part.Steps[1].Should().Be(before);
    }

    [AvaloniaFact]
    public async Task A_file_that_another_program_holds_keeps_back_only_its_own_film_until_it_is_tried_again()
    {
        AddFilms("a", "b", "c");
        await AddFontAsync();
        using var ui = await OpenWithFfmpegAsync();
        await StepsAsync(ui, new DeleteFileStep(Atlas));
        FilmStepViewModel step;
        using (File.Open(Author("subs/a_pl.ass"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (File.Open(Game("Movies/b.mp4"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            step = await AddFfmpegAsync(ui);
            await UiHarness.WaitUntilAsync(() => step.Items.Count(row => row.HasProblem) == 2 && !step.IsReading);
            step.Items.Select(row => row.Problem).Should().Equal("Nie udało się odczytać pliku subs/a_pl.ass, np. bo używa go inny program.", "Nie udało się odczytać pliku Movies/b.mp4, np. bo używa go inny program.", "");
            (step.Items[2].State.Label, step.FfmpegProblem, step.CanMake).Should().Be(("jeszcze nie przetworzono", "", false));
            await ui.RenderAsync("k2-held-files");
        }

        ui.Click(ui.Button(Strings.Library_Retry));
        await UiHarness.WaitUntilAsync(() => step.Items.All(row => !row.HasProblem) && !step.IsReading && step.CanMake);
    }

    [AvaloniaFact]
    public async Task An_author_works_through_the_films_by_the_keyboard_alone()
    {
        AddFilms("a", "b", "c");
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);
        await UiHarness.WaitUntilAsync(() => step is { Items.Count: 3, LacksFonts: true });
        var asked = ui.Pickers.Asked.Count;
        object? Focused() => ui.Window.FocusManager!.GetFocusedElement();
        var list = ui.Find<ListBox>("ItemList");

        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
        ui.Press(Key.End);
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Focused().Should().Be(ui.Button(step.Items[2].RemoveName), "Tab goes through the chosen row's buttons");
        ui.Press(Key.Tab);
        Focused().Should().Be(ui.Find<Button>("ShowArguments"), "and leaves the list without the other rows");
        ui.Button(step.Items[2].RemoveName).Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 2 && Focused() == list.ContainerFromIndex(1));
        ui.Pickers.Asked.Should().HaveCount(asked, "a button's key is the button's");
        ui.Press(Key.Delete);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 1 && Focused() == list.ContainerFromIndex(0));
        ui.Press(Key.Delete);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 0 && Focused() == ui.Find<Button>("AddItem"));
        ui.Button(Strings.Creator_AddToList).Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 1 && Focused() == list.ContainerFromIndex(0));

        ui.Find<Button>("UseInter").Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        await UiHarness.WaitUntilAsync(() => !step.LacksFonts && Focused() is not null);
        Pill(ui, "Napisy w filmie").Focus(NavigationMethod.Tab);
        ui.Press(Key.Right);
        (Focused(), step.IsAudio).Should().Be((Pill(ui, "Inna ścieżka dźwięku"), false), "the arrows look for a choice, and Space makes it");
        ui.Press(Key.Space);
        await UiHarness.WaitUntilAsync(() => step.IsAudio);
        Focused().Should().Be(Pill(ui, "Inna ścieżka dźwięku"));
        ui.Button(step.Row!.RemoveName).Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        await UiHarness.WaitUntilAsync(() => page is { StepPage: null, Review.Steps.Count: 1 } && Focused() is Button { DataContext: StepRow { Index: 0 } });
    }

    [AvaloniaFact]
    public async Task All_that_a_step_s_page_runs_ends_with_the_page()
    {
        AddFilms("intro");
        await AddFontAsync();
        List<string> started = [], ended = [];
        var held = "framemd5";
        _runner.OnJob = async (job, token) =>
        {
            var run = job.Stages[0].Runs[0];
            if (held != "libx264" ? run.Contains(held) : job.Stages.Count > 1)
            {
                started.Add(held);
                await Task.Delay(Timeout.Infinite, token).ContinueWith(_ => ended.Add(held), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
            }

            return null;
        };
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));

        await AddFfmpegAsync(ui);
        await UiHarness.WaitUntilAsync(() => started.Count == 1);
        ui.Press(Key.Escape);
        await UiHarness.WaitUntilAsync(() => ended.Count == 1);
        held = "image2";
        await OpenAsync(ui, 1);
        await UiHarness.WaitUntilAsync(() =>
        {
            ui.Clock.Advance(TimeSpan.FromSeconds(0.1));
            return started.Count == 2;
        });
        ui.Press(Key.Escape);
        await UiHarness.WaitUntilAsync(() => ended.Count == 2);
        held = "libx264";
        var step = await OpenAsync(ui, 1);
        ui.Shell.Toasts.Items.ToList().ForEach(ui.Shell.Toasts.Dismiss);
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => started.Count == 3);
        ui.Press(Key.Escape);
        await UiHarness.WaitUntilAsync(() => ended.Count == 3);
        ui.Shell.Toasts.Items.Should().ContainSingle().Which.Title.Should().Be("Przerwano przetwarzanie pliku intro.mp4");

        // The page closes while the change before the making is still being planned.
        step = await OpenAsync(ui, 1);
        await UiHarness.WaitUntilAsync(() => step.CanMake);
        step.Title = "Filmy z napisami";
        var making = step.MakeCommand.ExecuteAsync(null);
        page.CloseStep();
        await making;
        started.Should().HaveCount(3);
        await OpenAsync(ui, 1);
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => started.Count == 4);
        await page.CloseAsync();
        await UiHarness.WaitUntilAsync(() => ended.Count == 4);
    }

    [AvaloniaFact]
    public async Task A_still_of_the_chosen_film_follows_the_subtitles_and_only_the_newest_change_is_drawn()
    {
        AddFilms("intro", "credits");
        await AddFontAsync();
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);
        await UiHarness.WaitUntilAsync(() => !step.IsReading && step.StillName.Length > 0);
        List<string> drawn = [];
        TaskCompletionSource? hold = new();
        _runner.OnJob = async (job, token) =>
        {
            if (TimeOf(job) is { } time)
            {
                drawn.Add(time);
                await (hold?.Task.WaitAsync(token) ?? Task.CompletedTask);
            }

            return null;
        };
        (step.StillName, step.PreviousLineCommand.CanExecute(null), step.NextLineCommand.CanExecute(null)).Should().Be(("Klatka z 0:03", false, true));

        await DrawAsync(() => drawn.Count == 1);
        await ui.RenderBothAsync("k2-still-drawing", () => ui.Find<Border>("Preview").BringIntoView());
        ui.Click(ui.Find<Button>("NextLine"));
        step.StillName.Should().Be("Klatka z 0:13");
        hold.SetResult();
        await DrawAsync(() => step.Still is not null);
        drawn.Should().Equal("3", "13.25");
        step.Still!.PixelSize.Should().Be(new PixelSize(840, 472));
        step.Title = "Filmy z napisami";
        await UiHarness.WaitUntilAsync(() => !page.Session!.IsPlanning);
        step.IsDrawing.Should().BeFalse("the step's name changes no picture");
        ui.Unnamed().Should().BeEmpty();
        await ui.RenderBothAsync("k2-still", () => ui.Find<CustomStepView>().Single().BringIntoView());
        await ui.RenderAsync("k2-still-whole", 1200);
        (ui.Window.Width, ui.Window.Height) = (960, 600);
        UiHarness.Settle();
        ui.Find<Border>("Preview").BringIntoView();
        await ui.RenderAsync("k2-still-under-960");
        (ui.Window.Width, ui.Window.Height) = (1280, 800);

        // Two films passed over in a moment draw one still.
        step.Chosen = step.Items[1];
        ui.Clock.Advance(TimeSpan.FromSeconds(0.3));
        step.Chosen = step.Items[0];
        _runner.OnLog = _ => "[in#0] moov atom not found\nError opening input: Invalid data";
        _runner.OnJob = (job, _) => Task.FromResult<StepProblem?>(TimeOf(job) is null ? null : StepProblem.ModuleFailed);
        await DrawAsync(() => step.StillProblem.Length > 0);
        (step.StillProblem, step.StillLog!.Text).Should().Be(("FFmpeg przerwał pracę", "[in#0] moov atom not found\nError opening input: Invalid data"));
        step.StillLog.ToggleCommand.Execute(null);
        await ui.RenderAsync("k2-still-failed", 1200);

        async Task DrawAsync(Func<bool> isThere) => await UiHarness.WaitUntilAsync(() =>
        {
            ui.Clock.Advance(TimeSpan.FromSeconds(0.1));
            return isThere();
        });

        static string? TimeOf(ModuleJob job) => job.Stages[0].Runs[0] is var run && run.Contains("image2") ? run[run.ToList().IndexOf("-ss") + 1] : null;
    }

    [AvaloniaFact]
    public async Task Recordings_named_after_films_become_their_sound_track_in_place_of_the_original_or_beside_it()
    {
        foreach (var (film, recording) in new[] { ("a.mp4", "a_pl.wav"), ("b.mp4", "b_pl.wav"), ("c.flv", "c_pl.wav"), ("d.mp4", "d_pl.wav"), ("e.mp4", "") })
        {
            _work.Game("Movies/" + film, film == "b.mp4" ? "mp3 film" : "aac film");
            if (recording.Length > 0)
            {
                _work.Author("audio/" + recording, film == "d.mp4" ? "silence" : "pcm_s16le recording");
            }
        }

        _runner.OnLog = job => File.ReadAllText(job.Inputs[0].HostPath).Split(' ')[0] is var codec and not "silence"
            ? $"  Duration: 00:01:20.04, start: 0.000000\n  Stream #0:1[0x2](eng): Audio: {codec} (LC), 48000 Hz, stereo, fltp\n" : "  Duration: 00:01:20.04\n";
        _runner.OnRun = (args, _) => args[^1] == "/out/video.mp4" ? "film" : null;
        using var ui = await OpenWithFfmpegAsync();
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);
        step.EmptyText.Should().Contain("intro_pl.ass");
        ui.Click(Pill(ui, "Inna ścieżka dźwięku"));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 4 && !step.IsReading);
        ui.Pickers.Files = [Game("Movies/e.mp4")];
        ui.Click(ui.Find<Button>("AddItem"));
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 5 && step.Items[3].HasProblem && step.Items[4].HasProblem);

        step.MatchedText.Should().Be("Dopasowano po nazwie: 4 z 5 filmów w grze");
        step.Items.Select(row => (row.Name, row.HasProblem ? row.Problem : row.Detail, row.ActionText)).Should().Equal(
            ("Movies/a.mp4", "audio/a_pl.wav · zastępuje plik gry", ""), ("Movies/b.mp4", "Dźwięku MP3 nie można zapisać, więc ten film nie może dostać innej ścieżki", ""),
            ("Movies/c.flv", "audio/c_pl.wav · zastępuje plik gry", ""), ("Movies/d.mp4", "audio/d_pl.wav nie jest nagraniem", ""), ("Movies/e.mp4", "Brak nagrania o tej nazwie", "Wybierz nagranie…"));
        RunOf(0).Should().Contain("-map 1:a:0").And.Contain("-c:a:0 aac").And.Contain("language=pol").And.Contain("-t 80.04").And.NotContain("-map 0:a?");
        step.Chosen = step.Items[0];
        await ui.RenderBothAsync("k2-audio");
        ui.Shell.Toasts.Items.Should().Contain(toast => toast.HasAction, "the subtitles can come back");
        await StartMakingAsync(ui);
        ui.Shell.Toasts.Items.Should().OnlyContain(toast => toast.IsClosing || !toast.HasAction, "a film being made keeps its place on the list");
        await UiHarness.WaitUntilAsync(() => step.Items[0].State.Tone == Tone.Success);

        ui.Click(ui.Find<RadioButton>().Single(tile => tile.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(tile) == "Obok oryginalnej"));
        await UiHarness.WaitUntilAsync(() => step.Items[2].HasProblem);
        step.Items[2].Problem.Should().Be("Film FLV mieści tylko jedną ścieżkę dźwięku");
        RunOf(0).Should().Contain("-map 0:a? -map 1:a:0").And.Contain("-c:a:1 aac");
        step.Items[0].State.Label.Should().Be("jeszcze nie przetworzono");
        ui.Unnamed().Should().BeEmpty();
        await ui.RenderAsync("k2-audio-whole", 1300);

        ui.Click(Pill(ui, "Własne argumenty"));
        await UiHarness.WaitUntilAsync(() => step.WritesArguments && step.Arguments.Length > 0);
        step.Arguments.Should().StartWith("-i {in:video} -i {pkg:audio}").And.NotContain("-t ", "one list serves films of every length");
        ui.Click(Pill(ui, "Inna ścieżka dźwięku"));
        await UiHarness.WaitUntilAsync(() => step.HasPreset && RunOf(0).Contains("-t 80.04", StringComparison.Ordinal));
        ui.Click(ui.Button(Strings.Creator_UndoAccept, ui.Shell.Toasts.Items[^1]));
        await UiHarness.WaitUntilAsync(() => step.WritesArguments);

        var sound = page.CostOf(step.OperationsOf(0).Single().Planned)!.Value.CpuSeconds;
        AddFilms("a");
        await page.CheckAsync(anyway: true);
        ui.Click(Pill(ui, "Napisy w filmie"));
        await UiHarness.WaitUntilAsync(() => step.OperationsOf(0).Any(operation => operation.Planned.Item!.Payloads.Any(file => file.Path == "subs/a_pl.ass")));
        page.CostOf(step.OperationsOf(0).Single().Planned)?.CpuSeconds.Should().NotBe(sound, "what the sound took says nothing of the picture");

        string RunOf(int index) => string.Join(' ', ItemsOf(page)[index].Runs.SelectMany(run => run.Arguments));
    }

    [AvaloniaFact]
    public async Task The_real_ffmpeg_draws_subtitles_into_a_still_and_the_films_of_a_build_adds_a_sound_track_and_runs_a_pasted_command()
    {
        var module = Environment.GetEnvironmentVariable("MANAGER_FFMPEG_MODULE") ?? "";
        Assert.SkipWhen(module.Length == 0, "MANAGER_FFMPEG_MODULE does not name the FFmpeg module.");
        var app = HostEnvironment.Create(new ProductSettings
        {
            ProductName = "Example App", AppId = "ExampleApp", VendorId = "ExampleVendor", AppSlug = "example-app", DesktopId = "org.example.ExampleApp", PackageExtension = ".examplemod",
            CreatorProjectExtension = ".exampleproj", ApiUrl = "https://api.example.com/", ModulesUrl = "https://modules.example.com/", IsDevelopmentBuild = true, DevelopmentName = "UiTests",
        }, new InstallLocation(Environment.ProcessPath!, AppContext.BaseDirectory, IsInstalled: false));
        var runner = AgentPlatform.StepRunner(app.Identity, NullLoggerFactory.Instance)!;
        Assert.SkipUnless(runner.IsAvailable, "This system lacks the sandbox.");
        var films = new FilmRuns(runner, (_, _) => Task.FromResult(module), Path.Combine(_work.Root, "films"));
        _work.Game("Movies/intro.mp4", "");
        await File.WriteAllBytesAsync(Game("Movies/intro.mp4"), (await AskAsync(new FilmRun([],
        [
            .. FilmArguments.Common, "-filter_complex", "color=0x24405A:size=640x360:rate=25:duration=12[picture];sine=duration=12[sound]", "-map", "[picture]", "-map", "[sound]",
            "-c:v", "libx264", "-preset", "veryfast", "-c:a", "aac", "-f", "mp4", FilmRun.OutputPath,
        ]))).Output, TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Author("audio"));
        await File.WriteAllBytesAsync(Author("audio/intro_pl.wav"), (await AskAsync(new FilmRun([], [.. FilmArguments.Common, "-filter_complex", "sine=880:duration=15", "-f", "wav", FilmRun.OutputPath]))).Output,
            TestContext.Current.CancellationToken);
        _work.Author("subs/intro_pl.srt", "1\n00:00:00,500 --> 00:00:03,500\nZażółć gęślą jaźń\n\n2\n00:00:09,000 --> 00:00:11,500\nWyspy pamiętają każdego\n");
        await AddFontAsync();
        using var ui = await _work.OpenAsync(steps: runner);
        ui.Agent.Answer = request => request is PrepareModule ? new ModulePrepared(module) : _work.Answer(request);
        var page = await StepsAsync(ui, new DeleteFileStep(Atlas));
        var step = await AddFfmpegAsync(ui);

        var first = await LettersAsync("0:02");
        step.FontProblems.Should().BeEmpty();
        ui.Click(ui.Find<Button>("NextLine"));
        var second = await LettersAsync("0:10");
        first.Should().BeGreaterThan(500, "the plain picture has no white of its own").And.BeLessThan(second, "the second subtitle is longer");
        await ui.RenderAsync("k2-real-still", 1200);

        await BuildAsync("1.0");
        await using var package = await ZipFile.OpenReadAsync(page.Build.First!.Path, TestContext.Current.CancellationToken);
        package.Entries.Select(entry => entry.FullName).Should().BeEquivalentTo("files/steps/fonts/Inter-Regular.ttf", "files/steps/parts-1.txt", "files/steps/subs/intro_pl.srt", "manifest.json");
        using var manifest = await JsonDocument.ParseAsync(await package.GetEntry("manifest.json")!.OpenAsync(TestContext.Current.CancellationToken), default, TestContext.Current.CancellationToken);
        manifest.RootElement.ToString().Should().Contain(page.Record!.Steps![0].Outputs.Single().Value.Sha256);
        (await MadeAsync()).Frames.Times.Should().HaveCount(300, "twelve seconds at 25 frames each");
        await PlayAsync(page.Build.First.Path);

        ui.Click(Pill(ui, "Inna ścieżka dźwięku"));
        await UiHarness.WaitUntilAsync(() => step.IsAudio && ItemsOf(page)[0].Runs.Count == 1);
        step.UsePlaceCommand.Execute("beside");
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => !step.IsMaking, () => step.MakingText, TimeSpan.FromMinutes(5));
        step.MakingProblem.Should().BeEmpty(step.Log?.Text);
        step.Log?.Text.Should().NotContain("Multiple", "each track is told one codec");
        var dubbed = await MadeAsync();
        (dubbed.Sounds.Count, dubbed.Frames.Times.Count).Should().Be((2, 300));
        dubbed.Seconds.Should().BeApproximately(12, 0.1, "a longer recording does not make the film longer");

        ui.Click(Pill(ui, "Napisy w filmie"));
        await UiHarness.WaitUntilAsync(() => step.HasPreview && ItemsOf(page)[0].Runs.Count == 2);
        ui.Click(Pill(ui, "Własne argumenty"));
        await UiHarness.WaitUntilAsync(() => step.Files.Count == 4);
        step.Arguments.Should().StartWith("-i {in:video} -map 0:v:0 ", "the preset's arguments are where the author starts");
        step.Arguments = "ffmpeg -i {in:video} -vf \"subtitles={pkg:subtitles}:fontsdir={pkg:fonts}:force_style='FontName=Inter'\" -c:v libx264 -preset veryfast -c:a copy {out:video}";
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => !step.IsMaking, () => step.MakingText, TimeSpan.FromMinutes(5));
        step.MakingProblem.Should().BeEmpty(step.Log?.Text);
        await ui.RenderAsync("k2-real-film", 1500);
        await BuildAsync("1.1");
        await PlayAsync(page.Build.First!.Path);

        // The first line is in Windows-1250, which the arguments do not say; FFmpeg leaves it out and ends well thanks to the last one.
        await File.WriteAllBytesAsync(Author("subs/intro_pl.srt"), [.. "1\n00:00:00,500 --> 00:00:03,500\nWi"u8, 0xEA, .. "cej\n\n2\n00:00:09,000 --> 00:00:11,500\nTak\n"u8], TestContext.Current.CancellationToken);
        await page.CheckAsync(anyway: true);
        await StartMakingAsync(ui);
        await UiHarness.WaitUntilAsync(() => !step.IsMaking, () => step.MakingText, TimeSpan.FromMinutes(5));
        step.MakingProblem.Should().StartWith("Nie można odczytać części napisów filmu intro.mp4", step.Log?.Text);
        if (OperatingSystem.IsWindows())
        {
            AppContainerSandbox.DeleteProfile(app.Identity.InstanceName);
        }

        async Task BuildAsync(string version)
        {
            await page.ReleaseAsAsync(version);
            await UiHarness.WaitUntilAsync(() => page.CanBuild);
            ui.Click(ui.Find<Button>("BuildButton"));
            await UiHarness.WaitUntilAsync(() => page.Build.IsBuilt || page.Build.HasProblem, () => page.Build.Stage, TimeSpan.FromMinutes(5));
            page.Build.ProblemText.Should().BeEmpty(page.Build.StepFailure?.Text);
        }

        async Task<FilmRunResult> AskAsync(FilmRun run)
        {
            var answer = (await films.RunAsync([run], TestContext.Current.CancellationToken))[0];
            answer.Problem.Should().BeNull(answer.Log);
            return answer;
        }

        async Task<FilmFacts> MadeAsync()
        {
            var made = page.Record!.Steps![0].Outputs.Single().Value.Sha256;
            return FilmFacts.Read(await AskAsync(FilmFacts.RunFor(Directory.EnumerateFiles(page.Creator.Services.Context.CustomStepsDirectory, made, SearchOption.AllDirectories).Single())))!;
        }

        // On a player's computer, which has only the game and the package.
        async Task PlayAsync(string path)
        {
            var original = await File.ReadAllBytesAsync(Game("Movies/intro.mp4"), TestContext.Current.CancellationToken);
            await using var agent = await ComposedAgent.CreateAsync(app, new TestSite(CreatorWorkspace.Lantern, module).Connect);
            var game = await agent.AddGameAsync(("Movies/intro.mp4", original), (Atlas, "letters"u8.ToArray()));
            var film = Path.Combine(game.InstallDirectory, "Movies", "intro.mp4");

            var installed = await agent.RunAsync(new TestInstallJobRequest(game.Key, game.Name, [path]));
            installed.Failure.Should().BeNull();
            Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(film, TestContext.Current.CancellationToken))).Should().Be(page.Record!.Steps![0].Outputs.Single().Value.Sha256);

            (await agent.RunAsync(new UninstallJobRequest(installed.Installed!))).Failure.Should().BeNull();
            (await File.ReadAllBytesAsync(film, TestContext.Current.CancellationToken)).Should().Equal(original);
        }

        async Task<int> LettersAsync(string time)
        {
            await UiHarness.WaitUntilAsync(() =>
            {
                ui.Clock.Advance(TimeSpan.FromSeconds(0.1));
                return step.StillName == "Klatka z " + time && !step.IsDrawing && (step.Still is not null || step.StillProblem.Length > 0);
            }, limit: TimeSpan.FromMinutes(2));
            step.StillProblem.Should().BeEmpty(step.StillLog?.Text);
            Directory.CreateDirectory(UiHarness.RendersDirectory);
            var file = Path.Combine(UiHarness.RendersDirectory, $"real-still-{time.Replace(':', '-')}.png");
            step.Still!.Save(file, new PngBitmapEncoderOptions());
            using var picture = SKBitmap.Decode(file);
            return picture.Pixels.Count(pixel => pixel is { Red: > 200, Green: > 200, Blue: > 200 });
        }
    }

    // What FFmpeg would draw: a landscape with a subtitle.
    private static byte[] Picture()
    {
        using var surface = SKSurface.Create(new SKImageInfo(840, 472));
        using var sky = SKShader.CreateLinearGradient(default, new SKPoint(0, 472), [new SKColor(0x24, 0x40, 0x5A), new SKColor(0x3B, 0x64, 0x78), new SKColor(0x1F, 0x3B, 0x3C), new SKColor(0x12, 0x23, 0x26)], [0, 0.45f, 0.46f, 1], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = sky };
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 38);
        surface.Canvas.DrawPaint(paint);
        surface.Canvas.DrawText("Wyspy pamiętają każdego, kto odpłynął.", 420, 430, SKTextAlign.Center, font, white);
        using var picture = surface.Snapshot();
        using var png = picture.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    public static string Ass(string text) => $"[Script Info]\nScriptType: v4.00+\n\n[Events]\nFormat: Layer, Start, End, Style, Text\nDialogue: 0,0:00:01.00,0:00:05.00,Default,{text}\nDialogue: 0,0:00:12.00,0:00:14.50,Default,Wyspy pamiętają każdego, kto odpłynął.\n";

    private static List<StepItem> ItemsOf(ProjectPageViewModel page) => [.. page.Session!.Part.Steps.OfType<CustomStep>().Single().Items];

    private static RadioButton Pill(UiHarness ui, string text) => ui.Find<RadioButton>().Single(pill => pill.IsEffectivelyVisible && pill.Content as string == text);

    // Films of twenty seconds, whose subtitles are named after them but for the logo's.
    private void AddFilms(params string[] names)
    {
        foreach (var name in names)
        {
            _work.Game($"Movies/{name}.mp4", "h264 film");
            if (name != "logo")
            {
                _work.Author($"subs/{name}_pl.ass", Ass(name));
            }
        }

        _runner.OnRun = (args, files) => args.Contains("framemd5") ? FakeFfmpeg.Frames(200, files.FirstOrDefault(file => file.Key.StartsWith("/in/", StringComparison.Ordinal)).Value.Split(' ')[0])
            : args[^1] == "/out/video.mp4" ? "a film with subtitles" : null;
        _runner.OnOutput = job => job.Stages[0].Runs[0].Contains("image2") ? Picture() : null;
    }

    // The app's own typeface, optionally under another name of five letters, which only its table of names tells.
    private async Task AddFontAsync(string name = "Inter")
    {
        await using var font = AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-Regular.ttf"));
        using var content = new MemoryStream();
        await font.CopyToAsync(content, TestContext.Current.CancellationToken);
        var bytes = content.ToArray();
        for (var from = 0; bytes.AsSpan(from).IndexOf(Encoding.BigEndianUnicode.GetBytes("Inter")) is >= 0 and var at; from += at)
        {
            Encoding.BigEndianUnicode.GetBytes(name).CopyTo(bytes, from + at);
            if (name == "Inter")
            {
                break;
            }
        }

        Directory.CreateDirectory(Author("fonts"));
        await File.WriteAllBytesAsync(Author($"fonts/{name}-Regular.ttf"), bytes, TestContext.Current.CancellationToken);
    }

    private async Task<UiHarness> OpenWithFfmpegAsync(params DetectedGameEntry[] others)
    {
        var ui = await _work.OpenAsync(steps: _runner);
        ui.Agent.Answer = request => request switch
        {
            GetDetectedGames => new DetectedGames([.. _work.Detected, .. others]),
            PrepareModule => new ModulePrepared(Author(Module)),
            _ => null,
        };
        return ui;
    }

    private static async Task<FilmStepViewModel> AddFfmpegAsync(UiHarness ui)
    {
        ui.Find<Button>("AddCustom").BringIntoView();
        UiHarness.Settle();
        ui.Click(ui.Find<Button>("AddCustom"));
        await ui.AnswerAsync(Strings.Creator_CustomFfmpeg);
        await UiHarness.WaitUntilAsync(() => ui.Page().StepPage?.Row is not null);
        return (FilmStepViewModel)ui.Page().StepPage!;
    }
}
