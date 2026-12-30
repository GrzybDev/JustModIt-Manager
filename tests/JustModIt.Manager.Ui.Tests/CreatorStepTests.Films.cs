using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.IO;
using JustModIt.Manager.Core.Jobs;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Tests.TestSupport;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Protocol.Views;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Creator;
using JustModIt.Manager.Ui.Tests.TestSupport;

namespace JustModIt.Manager.Ui.Tests;

// The presets of a step with films, over a stand-in of FFmpeg that knows a film's codec by what the film's file says.
public sealed partial class CreatorStepTests
{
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
        step.FontsText.Should().Be("Czcionki: fonts/");
        step.Items[2].Detail.Should().Be("subs/intro_pl.ass · zastępuje plik gry");
        step.About.Should().Be("FFmpeg · U gracza od ok. 1 do 2 min, zależnie od komputera · W paczce: 303,2\u00a0KB", "the size and the length of its films tell how long it takes");
        ItemsOf(page).Should().OnlyContain(item => item.Runs.Count == 2 && item.Runs[0].Segments == new StepSegments(2, 10) && item.MadeFrom == 9);
        step.Title = "Filmy z napisami";
        ui.Unnamed().Should().BeEmpty();
        await ui.RenderBothAsync("k2-subtitles");
        await ui.RenderAsync("k2-subtitles-whole", 1300);

        ui.Pickers.Files = [Game("Movies/logo.mp4")];
        ui.Click(ui.Find<Button>("AddItem"));
        await UiHarness.WaitUntilAsync(() => step.Items is [_, _, _, { Problem: "Brak napisów o tej nazwie" }]);
        page.BlockedText.Should().Be("Najpierw trzeba poprawić problem w kroku 2.");
        ui.Pickers.File = Author("subs/ending_pl.ass");
        ui.Click(ui.Button(Strings.Creator_ChooseFilmFile));
        await UiHarness.WaitUntilAsync(() => step.Items is [_, _, _, { State.Label: "jeszcze nie przetworzono" }]);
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
        await ui.RenderAsync("k2-test-installed", 1200);
    }

    [AvaloniaFact]
    public async Task Hundreds_of_films_are_read_the_chosen_one_first_and_scroll_in_a_list_of_their_own()
    {
        AddFilms([.. Enumerable.Range(1, 300).Select(film => $"film_{film:000}_with_a_name")]);
        await AddFontAsync();
        using var ui = await OpenWithFfmpegAsync();
        await StepsAsync(ui, new DeleteFileStep(Atlas));
        var film = new TaskCompletionSource();
        _runner.OnJob = async (_, token) =>
        {
            await film.Task.WaitAsync(token);
            return null;
        };
        var step = await AddFfmpegAsync(ui);
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 300 && _runner.Works.Count == 1);
        step.Chosen = step.Items[249];
        await UiHarness.WaitUntilAsync(() => _runner.Works.Count == 2);
        _runner.Works.Last().Jobs[0].Inputs.Should().ContainSingle().Which.HostPath.Should().EndWith("film_250_with_a_name.mp4", "the film the author chose does not wait for hundreds of others");
        film.SetResult();
        await UiHarness.WaitUntilAsync(() => step.Items.Count == 300 && step.Items.All(row => row.State.Label == "jeszcze nie przetworzono"), () => step.Items.Count(row => row.State.IsBusy).ToString(Text.Culture));

        _runner.Works.Should().HaveCount(2, "FFmpeg starts once for all that is left");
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
    public async Task Without_fonts_the_step_waits_for_the_folder_that_the_author_chooses_and_old_subtitles_keep_their_encoding()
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
        page.Review.Steps[1].Findings.Select(line => line.Text).Should().Equal("Brakuje folderu z czcionkami, a bez niego napisy się nie pokażą");
        await ui.RenderBothAsync("k2-no-fonts");
        await AddFontAsync();
        Directory.Move(Author("fonts"), Author("typefaces"));
        ui.Pickers.Folder = Author("typefaces");
        page.OnWindowActivated();
        await page.CheckAsync(anyway: true);
        ui.Click(ui.Button(Strings.Creator_ChooseFonts));
        await UiHarness.WaitUntilAsync(() => !step.LacksFonts && ItemsOf(page).TrueForAll(item => item.Runs.Count == 2));
        step.FontsText.Should().Be("Czcionki: typefaces/");
        step.Items[0].Detail.Should().Be("subs/intro_pl.srt · kodowanie Windows-1250 · zastępuje plik gry");
        ItemsOf(page)[0].Runs[0].Arguments.Should().Contain(argument => argument.Contains("subtitles={pkg:subtitles}:fontsdir={pkg:fonts}:charenc=CP1250", StringComparison.Ordinal));
    }

    public static string Ass(string text) => $"[Script Info]\nScriptType: v4.00+\n\n[Events]\nFormat: Layer, Start, End, Style, Text\nDialogue: 0,0:00:01.00,0:00:05.00,Default,{text}\nDialogue: 0,0:00:42.00,0:00:46.50,Default,Wyspy pamiętają każdego, kto odpłynął.\n";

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
    }

    // The app's own typeface.
    private async Task AddFontAsync()
    {
        Directory.CreateDirectory(Author("fonts"));
        await using var font = AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-Regular.ttf"));
        await using var file = File.Create(Author("fonts/Inter-Regular.ttf"));
        await font.CopyToAsync(file, TestContext.Current.CancellationToken);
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
        ui.Click(ui.Find<Button>("AddCustom"));
        await ui.AnswerAsync(Strings.Creator_CustomFfmpeg);
        await UiHarness.WaitUntilAsync(() => ui.Page().StepPage?.Row is not null);
        return (FilmStepViewModel)ui.Page().StepPage!;
    }
}
