using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using JustModIt.Manager.Core.Games;
using JustModIt.Manager.Core.Installation;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Protocol.Messages;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Navigation;
using JustModIt.Manager.Ui.Overlays;
using JustModIt.Manager.Ui.Pages.Creator;
using JustModIt.Manager.Ui.Tests.TestSupport;

namespace JustModIt.Manager.Ui.Tests;

public sealed class CreatorReviewTests : IDisposable
{
    private static readonly string Original = new('o', 2048);
    private static readonly string Movies = new('m', 2048);

    private readonly CreatorWorkspace _work = new();

    // The author kept the game's library under another name and put a library of their own in its place, changed a
    // config file and added three new files: the case of a translation that wraps the game's localisation library.
    public CreatorReviewTests()
    {
        _work.Game("dx11/lantern_loc.dll", Original);
        _work.Author("dx11/lantern_loc_o.dll", Original);
        _work.Author("dx11/lantern_loc.dll", new string('n', 2100));
        _work.Game("data/config.xml", "<config language=\"en\" quality=\"high\" />");
        _work.Author("data/config.xml", "<config language=\"pl\" quality=\"high\" />");
        _work.Author("data/pl/fonts.dat", "fonts of the translation");
        _work.Author("data/pl/notes.txt", "notes of the author, not for players");
        _work.Author("data/pl/subtitles.dat", "subtitles of the translation");
    }

    [AvaloniaFact]
    public async Task The_bar_lists_what_blocks_and_the_build_is_the_confirmation()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);

        var rows = review.Operations.OfType<OperationRow>().ToList();
        rows.Select(row => (row.Number, row.KindText, row.Folder + row.Name)).Should().Equal(
            ("1", Strings.Creator_KindRename, "dx11/lantern_loc_o.dll"),
            ("2", Strings.Creator_KindPatch, "data/config.xml"),
            ("3", Strings.Creator_KindCopy, "data/extra/credits.txt"),
            ("4", Strings.Creator_KindCopy, "data/pl/fonts.dat"),
            ("5", Strings.Creator_KindCopy, "data/pl/notes.txt"),
            ("6", Strings.Creator_KindCopy, "data/pl/subtitles.dat"),
            ("7", Strings.Creator_KindPatch, "data/strings.bin"),
            ("8", Strings.Creator_KindCopy, "dx11/lantern_loc.dll"));
        rows[0].FromName.Should().Be("lantern_loc.dll");
        rows[0].EditText.Should().Contain("lantern_loc.dll", "a rename says which game file it takes");
        rows[7].Reason.Should().Be(Text.Format(Strings.Creator_Why, ("reason", nameof(OperationReason.OriginalRenamedAway)),
            ("name", "lantern_loc.dll"), ("from", ""), ("number", 1)));
        review.Operations.OfType<OperationGroup>().Should().ContainSingle().Which.Folder.Should().Be("data/pl");
        review.RulesMet.Should().BeTrue();
        await ui.RenderAsync("creator-review", 1700);

        ui.Page().HasBlockedText.Should().BeFalse("a missing version is said by its item and its box");
        ui.Page().BeforeItems.Should().Contain(item => item.Text == Strings.Creator_RulesTitle && item.IsMet);
        var noVersion = Text.Format(Strings.Creator_BeforeItem, ("item", "NoVersion"));
        ui.Page().BeforeItems.Should().Contain(item => item.IsMissing && item.Text == noVersion);
        ui.Page().CanBuild.Should().BeFalse();
        ui.Page().Description.Version = "1.0";
        await UiHarness.WaitUntilAsync(() => ui.Page().CanBuild);
    }

    [AvaloniaFact]
    public async Task Leaving_a_file_out_or_carrying_a_whole_game_file_plans_again_and_asks_for_the_author_s_word()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var notes = Row(review, "notes.txt");

        Reveal(ui, notes);
        ui.Click(ui.Button(Strings.Creator_Exclude, notes));
        await UiHarness.WaitUntilAsync(() => Row(review, "notes.txt").IsExcluded);
        review.Counts.Should().Contain(Text.Format(Strings.Creator_CountExcluded, ("count", 1)));
        Reveal(ui, Row(review, "notes.txt"));
        ui.Click(ui.Button(Strings.Creator_Restore, Row(review, "notes.txt")));
        await UiHarness.WaitUntilAsync(() => !Row(review, "notes.txt").IsExcluded);

        var config = Row(review, "config.xml");
        Reveal(ui, config);
        ui.Click(ui.Button(Strings.Creator_EditOperation, config));
        ui.Click(Pill(ui, CreatorWording.Choice(FileChoice.Copy, Creator.Comparison.FileDifference.Changed)));
        await UiHarness.WaitUntilAsync(() => Rules(review).Any(rule => rule.IsAccept));
        ui.Page().HasBlockedText.Should().BeTrue("a whole game file needs the author's word first");
        await ui.RenderAsync("creator-review-whole-file", 1900);

        var whole = Rules(review).Single(rule => rule.IsAccept);
        ui.Click(ui.Button(Strings.Creator_Accept, whole));
        await UiHarness.WaitUntilAsync(() => !ui.Page().HasBlockedText && review.AcceptedRules.Contains(whole));
        await UiHarness.WaitUntilAsync(() => Focused(ui) == Strings.Creator_UndoAccept, () => $"the focus is on {Focused(ui)}");
        ui.Page().Session!.Project.Acknowledged.Should().ContainSingle();
        ui.Page().Cell!.Brief.Detail.Should().Be(Text.Format(Strings.Creator_CellDetail, ("detail", "Accepted"), ("count", 1)));
        ui.Click(ui.Button(Strings.Creator_UndoAccept, whole));
        await UiHarness.WaitUntilAsync(() => ui.Page().HasBlockedText && review.OpenRules.Contains(whole));
        await UiHarness.WaitUntilAsync(() => Focused(ui) == Strings.Creator_Accept, () => $"the focus is on {Focused(ui)}");
        ui.Page().Session!.Project.Acknowledged.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Files_that_one_rule_finds_share_a_row_and_one_answer_until_the_author_answers_for_each()
    {
        for (var i = 1; i <= 4; i++)
        {
            _work.Game($"text/chapter{i}.txt", $"chapter {i} of the original game");
            _work.Author($"text/chapter{i}.txt", $"chapter {i} written anew by the author");
        }

        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var page = ui.Page();
        page.Description.Version = "1.0";
        async Task CarryWholeAsync(params string[] names)
        {
            var entries = names.Select(name => Row(review, name).Entry!).ToList();
            page.Session!.ChangePart(part => entries.Aggregate(part, (changed, entry) => changed.WithChoice(entry, FileChoice.Copy)));
            await page.Session.SettledAsync();
            await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(100));
        }

        await CarryWholeAsync("chapter1.txt", "chapter2.txt", "chapter3.txt");
        var shared = Rules(review).Single(rule => rule.IsAccept);
        (shared.Title, shared.Files!.Paths.Count, page.CanBuild).Should().Be(("3 pliki zastąpią pliki gry w całości", 3, false));
        page.Cell!.Brief.Label.Should().Be(Text.Format(Strings.Creator_CellState, ("state", "Decisions"), ("count", 2)), "the added library and one answer for all three files");
        shared.Files.AreShown = true;
        await ui.RenderBothAsync("creator-rule-group", () => ui.Button(Strings.Creator_AcceptAll, shared).BringIntoView());

        ui.Click(ui.Button(Strings.Creator_AcceptAll, shared));
        await UiHarness.WaitUntilAsync(() => page.CanBuild && review.AcceptedRules.Contains(shared));
        await UiHarness.WaitUntilAsync(() => Focused(ui) == Strings.Creator_UndoAccept, () => $"the focus is on {Focused(ui)}");
        page.Session!.Project.Acknowledged.Should().HaveCount(3);
        shared.Files.AreShown.Should().BeTrue("the same files stay unfolded");

        await CarryWholeAsync("chapter4.txt");
        var late = review.OpenRules.Single(rule => rule.IsAccept);
        (late.IsGroup, late.Path, review.AcceptedRules.Single(rule => rule.IsAccept).Members.Count).Should().Be((false, "text/chapter4.txt", 3));
        ui.Click(ui.Button(Strings.Creator_Accept, late));
        await UiHarness.WaitUntilAsync(() => page.CanBuild && review.AcceptedRules.Any(rule => rule.Members.Count == 4));
        await UiHarness.WaitUntilAsync(() => Focused(ui) == Strings.Creator_UndoAccept, () => $"the focus is on {Focused(ui)}");

        var all = review.AcceptedRules.Single(rule => rule.IsGroup);
        ui.Click(ui.Button(Strings.Creator_AnswerEachFile, all));
        await UiHarness.WaitUntilAsync(() => review.AcceptedRules.Count(rule => rule.IsAccept && !rule.IsGroup) == 4);
        ui.Click(ui.Button(Strings.Creator_UndoAccept, review.AcceptedRules.Single(rule => rule.Path == "text/chapter2.txt")));
        await UiHarness.WaitUntilAsync(() => !page.CanBuild && review.OpenRules.Count(rule => rule.IsAccept) == 1);
        page.Session.Project.Acknowledged.Should().HaveCount(3);
    }

    [AvaloniaFact]
    public async Task Files_the_store_does_not_ship_are_told_without_a_question_and_go_in_or_out_at_once()
    {
        string[] frames = ["cache/024/236/llu", "cache/034/143/llu", "cache/079/071/llu"];
        foreach (var frame in frames)
        {
            _work.Game(frame, "a frame of this computer's screen");
            _work.Author(frame, $"the author's {frame}");
        }

        string[] mods = ["mods/loader.cfg", "mods/voices.pak"];
        foreach (var mod in mods)
        {
            _work.Game(mod, mod);
            _work.Author(mod, mod);
        }

        _work.ListFiles([.. frames, .. mods]);
        using var ui = await OpenAsync();
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        page.Description.Version = "1.0";
        await UiHarness.WaitUntilAsync(() => page.CanBuild);
        var review = page.Review;

        review.OpenRules.Select(rule => (rule.Kind, rule.Tone, rule.Members.Count)).Should().Equal(
            (RuleKind.Library, Tone.Neutral, 0), (RuleKind.Information, Tone.Info, 3), (RuleKind.Information, Tone.Info, 2));
        var (carried, leftOut) = (review.OpenRules[1], review.OpenRules[2]);
        (carried.Title, leftOut.Title).Should().Be(("3 pliki nie pochodzą ze sklepu Steam", "2 pliki są już w grze, ale nie pochodzą ze sklepu Steam"));
        review.RulesMet.Should().BeTrue();
        page.Cell!.Brief.Label.Should().Be(Text.Format(Strings.Creator_CellState, ("state", "Decisions"), ("count", 1)), "only the added library is a decision");
        carried.Files!.AreShown = true;
        await ui.RenderBothAsync("creator-rule-not-from-store", () => ui.Button(Strings.Creator_ExcludeAll, carried).BringIntoView());
        await ui.RenderBothAsync("creator-rule-left-out-not-from-store", () => ui.Button(Strings.Creator_IncludeAll, leftOut).BringIntoView());
        ui.Unnamed().Should().BeEmpty();

        ui.Button(Strings.Creator_IncludeAll, leftOut).BringIntoView();
        ui.Click(ui.Button(Strings.Creator_IncludeAll, leftOut));
        await UiHarness.WaitUntilAsync(() => carried.Members.Count == 5 && !review.OpenRules.Contains(leftOut) && page.CanBuild);
        page.Session!.Part.Choices.Should().BeEquivalentTo(mods.Select(mod => KeyValuePair.Create(mod, FileChoice.Copy)));

        Tap(ui, ui.Button(Strings.Creator_AnswerEachFile, carried));
        await UiHarness.WaitUntilAsync(() => review.OpenRules.Count(rule => rule.Kind == RuleKind.Information) == 5);
        Tap(ui, ui.Button(Strings.Creator_Exclude, review.OpenRules.Single(rule => rule.Path == mods[0])));
        await UiHarness.WaitUntilAsync(() => review.OpenRules.Any(rule => rule.CanInclude));
        var single = review.OpenRules.Single(rule => rule.CanInclude);
        (single.Title, single.IncludeText, page.CanBuild).Should().Be(("mods/loader.cfg jest już w grze, ale nie pochodzi ze sklepu Steam", Strings.Creator_Include, true));
        await ui.RenderBothAsync("creator-rule-left-out-single", () => ui.Button(Strings.Creator_Include, single).BringIntoView());
        Tap(ui, ui.Button(Strings.Creator_Exclude, review.OpenRules.Single(rule => rule.Path == frames[0])));
        await UiHarness.WaitUntilAsync(() => review.OpenRules.All(rule => rule.Path != frames[0]));
        page.Session.Review!.Plan.Operations.Select(operation => operation.Path).Should().Contain([frames[1], frames[2], mods[1]])
            .And.NotContain([frames[0], mods[0]]);
    }

    [AvaloniaFact]
    public async Task The_keyboard_stays_at_the_files_that_go_in_and_out_of_the_package()
    {
        string[] files = ["cache/024/llu", "cache/034/llu", "mods/loader.cfg", "mods/voices.pak"];
        foreach (var file in files)
        {
            _work.Game(file, file);
            _work.Author(file, file.StartsWith("mods", StringComparison.Ordinal) ? file : $"the author's {file}");
        }

        _work.ListFiles(files);
        using var ui = await OpenAsync();
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        async Task PressAsync(string button, string path, string next, string nextPath)
        {
            ui.Button(button, page.Review.OpenRules.Single(rule => rule.Path == path)).Focus(NavigationMethod.Tab);
            ui.Press(Key.Enter);
            await UiHarness.WaitUntilAsync(() => (Focused(ui), FocusedRow(ui)?.Path) == (next, nextPath), () => $"the focus is on {Focused(ui)} of {FocusedRow(ui)?.Path}");
        }

        await PressAsync(Strings.Creator_IncludeAll, files[2], Strings.Creator_ExcludeAll, files[0]);
        await PressAsync(Strings.Creator_AnswerEachFile, files[0], Strings.Creator_Exclude, files[0]);
        await PressAsync(Strings.Creator_Exclude, files[2], Strings.Creator_Include, files[2]);
        await PressAsync(Strings.Creator_Exclude, files[0], Strings.Creator_Exclude, files[1]);
    }

    [AvaloniaFact]
    public async Task Long_answers_wrap_in_the_panel_beside_a_table()
    {
        string[] mods = ["mods/loader.cfg", "mods/voices.pak"];
        foreach (var mod in mods)
        {
            _work.Game(mod, "the mod's own");
            _work.Author(mod, mod);
        }

        _work.ListFiles(mods);
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        using var ui = await OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([.. _work.Detected, gog]) : null;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.HasOffer);
        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.Cells.All(cell => cell.Review is not null));
        ui.Click(ui.Button(page.Cells[0].Name));
        await UiHarness.WaitUntilAsync(() => page.IsPanelOpen && page.Review.OpenRules.Any(rule => rule.CanExclude));
        await ui.RenderBothAsync("creator-panel-not-from-store", () => ui.Button(Strings.Creator_ExcludeAll).BringIntoView());

        var button = ui.Button(Strings.Creator_ExcludeAll);
        var label = button.GetVisualDescendants().OfType<TextBlock>().Single();
        label.TranslatePoint(new Point(label.Bounds.Width, 0), button)!.Value.X.Should().BeLessThanOrEqualTo(button.Bounds.Width - button.Padding.Right);
    }

    [AvaloniaFact]
    public async Task A_folder_of_files_already_in_the_game_makes_a_package_when_the_store_does_not_ship_them()
    {
        _work.Game("mods/voices.pak", "voices of the mod");
        _work.ListFiles("mods/voices.pak");
        using var ui = await OpenAsync();
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.Folder("Voices", ("mods/voices.pak", "voices of the mod")), "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        page.Description.Version = "1.0";
        await UiHarness.WaitUntilAsync(() => page.HasBlockedText);
        await ui.RenderBothAsync("creator-only-left-out");

        Tap(ui, ui.Button(Strings.Creator_Include, page.Review.OpenRules.Single()));

        await UiHarness.WaitUntilAsync(() => page.CanBuild);
        page.Review.OpenRules.Single().Title.Should().Be("mods/voices.pak nie pochodzi ze sklepu Steam");
    }

    [AvaloniaFact]
    public async Task Patches_from_changed_game_files_hold_the_build_until_the_store_puts_the_originals_back_or_the_files_go_in_whole()
    {
        _work.ListFiles();
        // The author tried the files out in the game by hand.
        _work.Game("data/strings.bin", "strings changed by the author, a little longer");
        _work.Game("data/config.xml", "<config language=\"pl\" quality=\"high\" />");
        using var ui = await OpenAsync();
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        page.Description.Version = "1.0";
        await UiHarness.WaitUntilAsync(() => page.HasBlockedText);
        var review = page.Review;

        var changed = review.OpenRules.Single(rule => rule.IsError);
        (changed.Title, changed.Tone, changed.CanExclude).Should().Be(("2 pliki gry różnią się od plików ze sklepu Steam", Tone.Danger, false));
        changed.Files!.Paths.Should().Equal("data/config.xml", "data/strings.bin");
        page.Cell!.Brief.Label.Should().Be(Text.Format(Strings.Creator_CellState, ("state", "Decisions"), ("count", 2)), "the changed files and the added library");
        review.LacksStoreList.Should().BeFalse();
        review.Operations.OfType<OperationRow>().Should().NotContain(row => row.BreaksRules, "no rule of the site speaks of the game on this computer");
        changed.Files.AreShown = true;
        await ui.RenderBothAsync("creator-rule-changed-store-files", () => ui.Button(Strings.Creator_IncludeWhole, changed).BringIntoView());
        ui.Unnamed().Should().BeEmpty();

        Tap(ui, ui.Button(Strings.Creator_AnswerEachFile, changed));
        await UiHarness.WaitUntilAsync(() => review.OpenRules.Count(rule => rule.IsError) == 2);
        page.Cell.Brief.Label.Should().Be(Text.Format(Strings.Creator_CellState, ("state", "Decisions"), ("count", 3)), "each file now has an answer of its own");
        page.BlockedText.Should().Be(Text.Format(Strings.Creator_ConfirmBlocked, ("what", Text.Format(Strings.Creator_BlockedRules, ("case", "errors"), ("errors", 2), ("questions", 0)))));
        var config = review.OpenRules.Single(rule => rule.Path == "data/config.xml");
        config.Title.Should().Be("data/config.xml różni się od pliku ze sklepu Steam");
        await ui.RenderBothAsync("creator-rule-changed-store-file", () => ui.Button(Strings.Creator_IncludeWhole, config).BringIntoView());
        Tap(ui, ui.Button(Strings.Creator_IncludeWhole, config));
        await UiHarness.WaitUntilAsync(() => review.OpenRules.Any(rule => rule.IsAccept) && review.OpenRules.Count(rule => rule.IsError) == 1);
        Tap(ui, ui.Button(Strings.Creator_Accept, review.OpenRules.Single(rule => rule.IsAccept)));

        Tap(ui, ui.Button(review.CheckFilesLabel));
        ui.Links.Opened.Should().Equal(new Uri("steam://validate/5100"));
        var compared = page.Session!.Comparison;
        ui.Window.Activate();
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        page.Session.Comparison.Should().BeSameAs(compared, "the store has changed nothing yet");
        _work.Game("data/strings.bin", "strings of the original game");
        ui.Window.Activate();

        await UiHarness.WaitUntilAsync(() => page.Session.Comparison != compared && page.CanBuild, () => page.BlockedText);
        review.OpenRules.Should().NotContain(rule => rule.IsError);
        page.Session.Review!.Plan.Operations.Select(operation => (operation.Kind, operation.Path)).Should().Contain(
            [(OperationKind.Copy, "data/config.xml"), (OperationKind.Patch, "data/strings.bin")]);
    }

    [AvaloniaFact]
    public async Task A_changed_program_of_the_game_only_waits_for_the_store_when_the_files_beside_it_go_in_whole()
    {
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        CreatorWorkspace.ListFiles(gog);
        File.WriteAllText(Path.Combine(gog.Game.InstallDirectory, "bin", "lantern.exe"), "lantern executable of some tool");
        File.WriteAllText(Path.Combine(gog.Game.InstallDirectory, "data", "config.xml"), "<config changed=\"by hand\" />");
        Directory.Delete(_work.GameFolder, recursive: true);
        _work.Author("bin/lantern.exe", "lantern executable with the author's letters");
        using var ui = await OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([gog]) : null;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));

        var changed = page.Review.OpenRules.Single(rule => rule.IsError);
        (changed.Title, changed.Text).Should().Be(("2 pliki gry różnią się od plików ze sklepu GOG",
            "Łatka zrobiona z takiego pliku nie zadziała u graczy. Ponowna instalacja gry przywróci oryginały, a Kreator porówna pliki ponownie."),
            "GOG has no check of the files to send the author to");
        ui.Button(Strings.Creator_IncludeWhole, changed).Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        await UiHarness.WaitUntilAsync(() => Focused(ui) == Strings.Creator_Accept, () => $"the focus is on {Focused(ui)}");

        FocusedRow(ui)!.Path.Should().Be("data/config.xml", "the author now answers for the whole file");
        page.Review.OpenRules.Single(rule => rule.IsError).Should().Match<RuleRow>(rule => rule.Path == "bin/lantern.exe" && !rule.CanInclude && !rule.HasActions
            && rule.Title == "bin/lantern.exe różni się od pliku ze sklepu GOG");
        page.Session!.Part.Choices.Should().BeEquivalentTo([KeyValuePair.Create("data/config.xml", FileChoice.Copy)]);
        await ui.RenderBothAsync("creator-rule-changed-program", () => ui.Button(Strings.Creator_Accept).BringIntoView());
    }

    [AvaloniaFact]
    public async Task Files_tried_out_in_a_version_without_a_list_are_told_to_the_other_which_compares_again_once_the_store_puts_the_originals_back()
    {
        const string Changed = "strings changed by the author, a little longer";
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        CreatorWorkspace.ListFiles(gog);
        _work.Game("data/strings.bin", Changed);
        _work.Game("data/extra/credits.txt", "credits of the author's work");
        using var ui = await OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([.. _work.Detected, gog]) : null;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.Folder("Short", ("data/strings.bin", Changed), ("data/extra/credits.txt", "credits of the author's work")), "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.HasNothingToPackage && page.HasOffer);
        page.Description.Version = "1.0";
        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.Cells[1] is { IsCompared: true, Review: not null });
        ui.Click(ui.Button(page.Cells[1].Name));
        await UiHarness.WaitUntilAsync(() => page.Review.OpenRules is [{ CanInclude: true }]);

        var left = page.Review.OpenRules[0];
        (left.Kind, left.Title).Should().Be((RuleKind.Information, "2 pliki są takie same jak w innej wersji gry na tym komputerze"));
        await ui.RenderBothAsync("creator-panel-like-other-version", () => ui.Button(Strings.Creator_IncludeAll, left).BringIntoView());
        ui.Unnamed().Should().BeEmpty();
        Tap(ui, ui.Button(Strings.Creator_IncludeAll, left));
        await UiHarness.WaitUntilAsync(() => page.Cells[1].Review!.Plan.Operations.Count == 2);
        page.Cells[1].Review!.Plan.Operations.Select(operation => (operation.Kind, operation.Path)).Should().Equal(
            (OperationKind.Copy, "data/extra/credits.txt"), (OperationKind.Patch, "data/strings.bin"));
        page.Session!.ChangePart(part => part with { Choices = default });
        await UiHarness.WaitUntilAsync(() => page.Review.OpenRules is [{ CanInclude: true }]);

        _work.Game("data/strings.bin", "strings of the original game");
        File.Delete(Path.Combine(_work.GameFolder, "data", "extra", "credits.txt"));
        _work.ListFiles();
        ui.Window.Activate();

        await UiHarness.WaitUntilAsync(() => page.CanBuild, () => page.BlockedText);
        page.Review.OpenRules.Should().BeEmpty();
        page.Cells.Should().OnlyContain(cell => cell.Review!.Plan.Operations.Count == 2);
    }

    [AvaloniaFact]
    public async Task An_advanced_step_that_patches_a_changed_game_file_only_waits_for_the_store()
    {
        _work.ListFiles();
        _work.Game("data/config.xml", "<config changed=\"by hand\" />");
        _work.Author("texts/config.xml", "<config language=\"pl\" />");
        using var ui = await OpenAsync();
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);

        page.Session!.ChangePart(part => part with { Mode = CreatorMode.Advanced, Steps = [new PatchFileStep("texts/config.xml", "data/config.xml")] });
        await UiHarness.WaitUntilAsync(() => page.Review.IsAdvanced && page.Review.OpenRules.Count == 1);
        page.Review.OpenRules[0].Should().Match<RuleRow>(rule => rule.IsError && rule.OffersStoreCheck && !rule.CanInclude && !rule.CanExclude && !rule.CanAnswerEach);

        _work.Game("data/config.xml", "<config language=\"en\" quality=\"high\" />");
        ui.Window.Activate();
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Review.OpenRules.Count == 0);
    }

    [AvaloniaFact]
    public async Task A_version_without_the_store_s_list_says_so_beside_one_with_it_until_the_list_comes()
    {
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        using var ui = await OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([.. _work.Detected, gog]) : null;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.HasOffer);
        page.Description.Version = "1.0";
        await UiHarness.WaitUntilAsync(() => page.CanBuild, () => page.BlockedText);
        page.Review.NoStoreList.Should().Be("Na tym komputerze nie ma listy plików tej gry ze sklepu Steam, więc Kreator nie sprawdzi, czy łatki powstają z oryginałów. "
            + "Sprawdzenie spójności plików powinno ją pobrać.");
        await ui.RenderBothAsync("creator-no-store-list", () => ui.Find<Callout>().Single(callout => callout is { Name: "NoStoreList", IsEffectivelyVisible: true }).BringIntoView());
        Tap(ui, ui.Button(page.Review.CheckFilesLabel));
        ui.Links.Opened.Should().Equal(new Uri("steam://validate/5100"));

        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.CanBuild, () => page.BlockedText);
        _work.ListFiles();
        _work.Game("data/strings.bin", "strings changed by the author, a little longer");
        ui.Window.Activate();
        await UiHarness.WaitUntilAsync(() => page.HasBlockedText && page.Cells.All(cell => cell.IsCompared));
        ui.Click(ui.Button(page.Cells[0].Name));
        await UiHarness.WaitUntilAsync(() => page.Review.OpenRules.Any(rule => rule.IsError));
        page.Review.LacksStoreList.Should().BeFalse();
        await ui.RenderBothAsync("creator-panel-changed-store-file", () => ui.Button(page.Review.CheckFilesLabel).BringIntoView());

        ui.Click(ui.Button(page.Cells[1].Name));
        await UiHarness.WaitUntilAsync(() => page.Review.LacksStoreList);
        page.Review.NoStoreList.Should().EndWith("czy łatki powstają z oryginałów.", "only Steam's check downloads a list");
        page.Review.OpenRules.Should().NotContain(rule => rule.IsError);
        page.Review.CanCheckFiles.Should().BeFalse();
        await ui.RenderBothAsync("creator-panel-no-store-list", () => ui.Find<Callout>().Single(callout => callout is { Name: "NoStoreList", IsEffectivelyVisible: true }).BringIntoView());
        ui.Unnamed().Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Copies_of_game_files_leave_the_package_at_once()
    {
        _work.Game("movies/intro.bin", Movies);
        _work.Author("movies/intro.bin", "the author's film");
        _work.Author("backup/first.bin", Movies);
        _work.Author("backup/second.bin", Movies);
        _work.Author("backup/third.bin", Movies);
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var copies = Rules(review).Single(rule => rule.IsError);

        copies.Title.Should().Be("2 pliki to kopie plików gry");
        await ui.RenderAsync("creator-rule-copies", 1300);
        ui.Click(ui.Button(Strings.Creator_ExcludeAll, copies));

        await UiHarness.WaitUntilAsync(() => !Rules(review).Any(rule => rule.IsError));
        ui.Page().Session!.Review!.Plan.Operations.Should().NotContain(operation => operation.Kind == OperationKind.Copy && operation.Path.StartsWith("backup/"));
    }

    [AvaloniaFact]
    public async Task Accepting_a_warning_and_taking_it_back_changes_what_blocks_the_build()
    {
        // The author kept the game's film under another name and put none in its place, so the rename leaves the game without it.
        _work.Game("data/movies.bin", Movies);
        _work.Author("data/movies_backup.bin", Movies);
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        ui.Page().Description.Version = "1.0";
        FindingLine Warning() => Row(review, "movies_backup.bin").Findings.Single();
        await UiHarness.WaitUntilAsync(() => Warning().CanAcknowledge && !ui.Page().CanBuild);

        Reveal(ui, Row(review, "movies_backup.bin"));
        ui.Click(ui.Button(Strings.Creator_Accept, Warning()));
        await UiHarness.WaitUntilAsync(() => Warning().IsAccepted && ui.Page().CanBuild, () => ui.Page().BlockedText);
        await UiHarness.WaitUntilAsync(() => Focused(ui) == Strings.Creator_UndoAccept, () => $"the focus is on {Focused(ui)}");
        Warning().Tone.Should().Be(Tone.Success, "the line stays, with the way back");
        await ui.RenderAsync("creator-operation-accepted");

        ui.Click(ui.Button(Strings.Creator_UndoAccept, Warning()));
        await UiHarness.WaitUntilAsync(() => Warning().CanAcknowledge && !ui.Page().CanBuild);
        await UiHarness.WaitUntilAsync(() => Focused(ui) == Strings.Creator_Accept, () => $"the focus is on {Focused(ui)}");
        ui.Page().Session!.Project.Acknowledged.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task A_store_library_is_refused_until_it_is_left_out_and_a_known_tool_takes_its_presets_licence_until_the_author_edits_it()
    {
        _work.Game("bin/steam_api64.dll", "the store's own library");
        _work.Author("bin/steam_api64.dll", "the store's library, changed");
        _work.Author("dinput8.dll", "an asi loader that the translation needs");
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);

        Rules(review).Select(rule => rule.Kind).Should().BeEquivalentTo([RuleKind.Error, RuleKind.Library, RuleKind.Tool]);
        ui.Page().HasBlockedText.Should().BeTrue();
        ui.Page().BlockedText.Should().Be("Najpierw trzeba poprawić błąd w „Zasadach Bazy Spolszczeń”.");
        var tool = Rules(review).Single(rule => rule.IsTool);
        tool.Should().Match<RuleRow>(rule => rule.IsPreset && rule.License == "MIT"
            && rule.Source == "https://github.com/ThirteenAG/Ultimate-ASI-Loader" && rule.ToolFiles == "1 plik: dinput8.dll");
        await ui.RenderAsync("creator-review-rules", 2250);

        ui.Click(ui.Button(Strings.Creator_Exclude, Rules(review).Single(rule => rule.IsError)));
        await UiHarness.WaitUntilAsync(() => !ui.Page().HasBlockedText);
        tool.Source = "https://code.example.com/asi-loader";

        await UiHarness.WaitUntilAsync(() => ui.Page().Session!.Project.ToolNotices.Count == 1 && !tool.IsPreset);
        ui.Page().Session!.Project.ToolNotices.Should().Equal(new ToolNotice("asi-loader", "MIT", "https://code.example.com/asi-loader"));
        ui.Page().HasBlockedText.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task A_carried_loader_s_preset_says_what_it_writes_in_the_game()
    {
        _work.Author("MelonLoader/net35/MelonLoader.dll", "the loader");
        _work.Author("winhttp.dll", "the loader's bootstrap");
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var tool = Rules(review).Single(rule => rule.IsTool);

        tool.ToolFiles.Should().Be("2 pliki: folder MelonLoader i winhttp.dll");
        tool.WritesTitle.Should().Be("Co MelonLoader zapisuje w grze · odinstalowanie to usunie");
        tool.Writes.Should().Equal("UserData/Loader.cfg", "UserData/MelonPreferences.cfg", "MelonLoader/Latest.log", "MelonLoader/Logs/",
            "Mods/", "Plugins/", "UserLibs/");
        tool.WriteNotes.Should().StartWith(["plik, który tworzy"]).And.EndWith(["folder, który wypełnia"]);
        await ui.RenderBothAsync("creator-loader-preset", () =>
            ui.Window.GetVisualDescendants().OfType<PathList>().First(list => list.IsEffectivelyVisible).BringIntoView());
    }

    [AvaloniaFact]
    public async Task The_author_gives_a_loader_s_file_to_none_and_answers_for_a_folder_of_mods_at_once_or_one_by_one()
    {
        _work.Author("MelonLoader/net35/MelonLoader.dll", "the loader");
        _work.Author("winhttp.dll", "the loader's bootstrap");
        _work.Author("Mods/ExampleSubtitles.dll", "subtitles");
        _work.Author("Mods/ExampleFonts.dll", "fonts");
        _work.Author("Mods/ExampleMenus.dll", "menus");
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var tool = Rules(review).Single(rule => rule.IsTool);
        var mods = Rules(review).Single(rule => rule.IsGroup);

        tool.LooseFiles.Should().Equal(new ToolFile("winhttp.dll", "winhttp.dll należy do MelonLoader"));
        mods.Title.Should().Be("3 biblioteki w Mods");
        mods.Members.Should().Equal("Mods/ExampleFonts.dll", "Mods/ExampleMenus.dll", "Mods/ExampleSubtitles.dll");
        var change = Text.Format(Strings.Creator_ChangeToolName, ("file", "winhttp.dll"));
        await ui.RenderBothAsync("creator-tool-files", () => ui.Button(change).BringIntoView());

        ui.Click(ui.Button(change));
        await UiHarness.WaitUntilAsync(() => ui.Shell.Dialogs.Current is ChoiceDialogViewModel);
        var choice = (ChoiceDialogViewModel)ui.Shell.Dialogs.Current!;
        choice.Choices.Select(tile => tile.Title).Should().Equal("BepInEx", "MelonLoader", "UE4SS", "Ultimate ASI Loader",
            Strings.Creator_LibraryOwnCode, Strings.Creator_LibraryThirdParty);
        await ui.RenderAsync("creator-tool-choice");
        choice.ChooseCommand.Execute(choice.Choices[4]);

        await UiHarness.WaitUntilAsync(() => Rules(review).Any(rule => rule.IsSingleLibrary && rule.Path == "winhttp.dll"));
        ui.Page().Session!.Project.ToolChoices.Should().Equal(new Dictionary<string, string> { ["winhttp.dll"] = "" });
        Rules(review).Single(rule => rule.IsTool).LooseFiles.Should().BeEmpty();

        ui.Click(ui.Button(Strings.Creator_LibraryThirdParty, Rules(review).Single(rule => rule.IsGroup)));
        await UiHarness.WaitUntilAsync(() => Rules(review).Count(rule => rule.IsSingleLibrary && rule.IsThirdParty) == 3);
        ui.Page().Session!.Project.LibraryNotices.Select(notice => notice.Path).Should().BeEquivalentTo(mods.Members,
            "one answer gives every library of the folder its notice, which each fills in on its own row");
    }

    [AvaloniaFact]
    public async Task A_game_file_changed_after_the_store_installed_the_game_warns_with_the_store_s_check()
    {
        using var ui = await OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames
            ? new DetectedGames([.. _work.Detected.Select(entry => entry.Key == CreatorWorkspace.Lantern
                ? entry with { Game = entry.Game with { StoreUpdatedAt = DateTimeOffset.UtcNow.AddDays(-7) } }
                : entry)])
            : null;
        var review = await ReviewAsync(ui);

        await UiHarness.WaitUntilAsync(() => Row(review, "config.xml").OffersStoreCheck);
        Row(review, "config.xml").Findings.Should().ContainSingle(line => line.CanAcknowledge)
            .Which.Text.Should().StartWith("„data/config.xml” zmienił się po instalacji lub aktualizacji gry przez sklep");
        ui.Page().HasBlockedText.Should().BeTrue();
        await ui.RenderBothAsync("creator-changed-after-store", () => ui.Button(review.CheckFilesLabel).BringIntoView());

        ui.Click(ui.Button(review.CheckFilesLabel));
        ui.Links.Opened.Should().Equal(new Uri("steam://validate/" + CreatorWorkspace.Lantern.StoreGameId));
    }

    [AvaloniaFact]
    public async Task A_tool_s_licence_from_another_project_is_offered_and_not_taken_unasked()
    {
        _work.Author("dinput8.dll", "an asi loader that the translation needs");
        using var ui = await OpenAsync();
        var known = new ToolNotice("asi-loader", "MIT", "https://code.example.com/asi-loader");
        using (var library = new ProjectLibrary(ui.CreatorDirectory, TimeProvider.System))
        {
            var id = Guid.NewGuid();
            await library.Store(id).SaveAsync(new CreatorProject { Id = id, Name = "Tidewater", ToolNotices = [known] }, CancellationToken.None);
        }

        ui.Shell.Navigator.Navigate(new SettingsRoute());
        ui.Shell.Navigator.Navigate(new CreatorRoute());
        await UiHarness.WaitUntilAsync(() => ui.Shell.Navigator.Current is CreatorPageViewModel { Cards: var cards } && cards.Any());
        var review = await ReviewAsync(ui);
        var tool = Rules(review).Single(rule => rule.IsTool);
        tool.UseNoticeText.Should().BeEmpty("the preset's licence and source are complete");
        tool.License = "";

        await UiHarness.WaitUntilAsync(() => tool.UseNoticeText.Length > 0);
        tool.UseNoticeText.Should().Be(Text.Format(Strings.Creator_UseNotice, ("project", "Tidewater")));
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        ui.Page().Session!.Project.ToolNotices.Should().Equal([new ToolNotice("asi-loader", "", "https://github.com/ThirteenAG/Ultimate-ASI-Loader")],
            "another project's licence is only offered");
        ui.Page().HasBlockedText.Should().BeTrue();
        await ui.RenderBothAsync("creator-known-notice", () => Box(ui, Strings.GamePage_LicenseSource).BringIntoView());

        ui.Click(ui.Button(tool.UseNoticeText));
        await UiHarness.WaitUntilAsync(() => !ui.Page().HasBlockedText);
        ui.Page().Session!.Project.ToolNotices.Should().Equal(known);
        tool.UseNoticeText.Should().BeEmpty("a complete licence needs nothing more");
    }

    [AvaloniaFact]
    public async Task A_library_the_package_adds_is_the_author_s_code_until_the_author_names_it_another_author_s_tool()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var library = Rules(review).Should().ContainSingle().Subject;

        library.Should().Match<RuleRow>(rule => rule.IsLibrary && !rule.IsThirdParty && !rule.NeedsNotice);
        library.Title.Should().Be(CreatorWording.RuleTitle(new PlanFinding(FindingKind.AddedLibrary, "dx11/lantern_loc.dll")));
        review.RulesMet.Should().BeTrue();
        ui.Page().HasBlockedText.Should().BeFalse();
        (review.OpenRules.Single(), ui.Page().Cell!.Brief.Label).Should().Be((library, Text.Format(Strings.Creator_CellState, ("state", "Decisions"), ("count", 1))),
            "a library waits for the author's word though it holds nothing back");
        ui.Click(Pill(ui, Strings.Creator_LibraryThirdParty));
        await UiHarness.WaitUntilAsync(() => library.NeedsNotice);
        ui.Find<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).Should()
            .Contain(Strings.Creator_LibraryHint, "the caption names the library's name too").And.NotContain(Strings.Creator_ToolHint);
        review.RulesState.Should().Be(Text.Format(Strings.Creator_RulesQuestions, ("count", 1)));
        ui.Page().HasBlockedText.Should().BeTrue("another author's tool needs its licence and source");
        await ui.RenderAsync("creator-review-library", 1900);
        var (width, height) = (ui.Window.Width, ui.Window.Height);
        (ui.Window.Width, ui.Window.Height) = (960, 600);
        UiHarness.Settle();
        Pill(ui, Strings.Creator_LibraryThirdParty).BringIntoView();
        await ui.RenderAsync("creator-review-library-960");
        (ui.Window.Width, ui.Window.Height) = (width, height);
        UiHarness.Settle();

        library.License = "MIT";
        library.Source = "https://code.example.com/lantern-hook";
        await UiHarness.WaitUntilAsync(() => !ui.Page().HasBlockedText);
        ui.Page().Session!.Review!.Plan.ThirdPartyNotices.Should().ContainSingle().Which.Paths.Should().Equal("dx11/lantern_loc.dll");
        ui.Click(Pill(ui, Strings.Creator_LibraryOwnCode));
        await UiHarness.WaitUntilAsync(() => !library.IsThirdParty);
        ui.Page().Session!.Project.LibraryNotices.Should().Equal(
            new LibraryNotice("dx11/lantern_loc.dll", "MIT", "https://code.example.com/lantern-hook", "lantern_loc.dll", IsOwn: true));
        ui.Click(ui.Button(Strings.Creator_LibraryRemoveNotice));
        await UiHarness.WaitUntilAsync(() => !library.NeedsNotice);
        ui.Page().Session!.Project.LibraryNotices.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task The_author_s_own_library_may_carry_a_licence_and_source_which_the_package_names_like_a_tool_s()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var library = Rules(review).Should().ContainSingle().Subject;

        ui.Click(ui.Button(Strings.Creator_LibraryAddNotice));
        await UiHarness.WaitUntilAsync(() => library.NeedsNotice);
        library.IsThirdParty.Should().BeFalse();
        ui.Page().HasBlockedText.Should().BeTrue("a licence once added is given whole");
        Box(ui, Strings.Creator_LibraryName).Text.Should().Be("lantern_loc.dll", "the tool is named after its file until the author names it");
        Box(ui, Strings.Creator_LibraryName).Text = "Lantern Streamer";
        library.License = "GPL-3.0-or-later";
        library.Source = "https://code.example.com/lantern-streamer";
        await UiHarness.WaitUntilAsync(() => !ui.Page().HasBlockedText);
        await ui.RenderAsync("creator-review-library-own-licence", 1900);

        ui.Page().Session!.Project.LibraryNotices.Should().Equal(new LibraryNotice("dx11/lantern_loc.dll", "GPL-3.0-or-later",
            "https://code.example.com/lantern-streamer", "Lantern Streamer", IsOwn: true));
        ui.Page().Session!.Review!.Plan.ThirdPartyNotices.Should().ContainSingle().Which.Should().BeEquivalentTo(new ThirdPartyNotice
        {
            Name = "Lantern Streamer", License = "GPL-3.0-or-later", SourceUrl = "https://code.example.com/lantern-streamer",
            Paths = ["dx11/lantern_loc.dll"],
        });
        Pill(ui, Strings.Creator_LibraryOwnCode).IsChecked.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Naming_more_tools_and_libraries_than_the_package_s_description_holds_blocks_the_confirmation_until_one_goes()
    {
        for (var i = 1; i <= ThirdPartyNotice.MaxPerPackage; i++)
        {
            _work.Author($"plugins/hook{i}.dll", $"hook {i}");
        }

        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        ui.Page().Session!.Change(project => Enumerable.Range(1, ThirdPartyNotice.MaxPerPackage - 1).Aggregate(
            project.WithLibraryNotice(new LibraryNotice("dx11/lantern_loc.dll", "MIT", "https://code.example.com/lantern-hook")),
            (named, i) => named.WithLibraryNotice(new LibraryNotice($"plugins/hook{i}.dll", "MIT", "https://code.example.com/hooks"))));
        await UiHarness.WaitUntilAsync(() => !ui.Page().HasBlockedText && Rules(review).Count(rule => rule.HasNotice) == ThirdPartyNotice.MaxPerPackage);
        var last = Rules(review).Single(rule => rule.Path == $"plugins/hook{ThirdPartyNotice.MaxPerPackage}.dll");

        ui.Click(Pill(ui, Strings.Creator_LibraryThirdParty, last));
        await UiHarness.WaitUntilAsync(() => review.HasProblems);

        review.Problems.Select(line => line.Text).Should().Equal("Opis paczki mieści licencję i kod źródłowy najwyżej 32 narzędzi i bibliotek.");
        ui.Page().HasBlockedText.Should().BeTrue();
        ui.Page().BlockedText.Should().Be(
            "Najpierw trzeba odpowiedzieć na pytanie w „Zasadach Bazy Spolszczeń” i rozwiązać problem zaznaczony w szczegółach.");
        ui.Find<ItemsControl>().Single(items => items.ItemsSource == review.Problems).BringIntoView();
        await ui.RenderAsync("creator-review-too-many-notices");

        ui.Click(Pill(ui, Strings.Creator_LibraryOwnCode, last));
        await UiHarness.WaitUntilAsync(() => !review.HasProblems && !ui.Page().HasBlockedText);
    }

    [AvaloniaFact]
    public async Task A_store_library_renamed_away_and_replaced_stands_in_one_row_that_leaves_out_both_operations()
    {
        var store = new string('s', 2048);
        _work.Game("bin/steam_api64.dll", store);
        _work.Author("bin/steam_api64_o.dll", store);
        _work.Author("bin/steam_api64.dll", "a proxy of the store's library");
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var refused = Rules(review).Should().ContainSingle(rule => rule.IsError).Subject;
        refused.Findings.Select(finding => finding.OperationIndex).Should().HaveCount(2);

        await ui.Page().Cell!.CompareAsync();
        await ui.Page().Session!.SettledAsync();
        Rules(review).Should().ContainSingle(rule => rule.IsError).Which.Should().BeSameAs(refused, "the row stays across plans");

        ui.Click(ui.Button(Strings.Creator_Exclude, refused));
        await UiHarness.WaitUntilAsync(() => Rules(review).All(rule => !rule.IsError));
        ui.Page().Session!.Review!.Plan.Operations.Should().NotContain(operation =>
            operation.Path.StartsWith("bin/steam_api64", StringComparison.Ordinal));
        ui.Page().HasBlockedText.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task A_package_of_thousands_of_files_puts_only_the_rows_in_sight_on_the_screen()
    {
        for (var i = 0; i < 2000; i++)
        {
            _work.Game($"data/text/line{i:D4}.txt", $"original line {i}");
            _work.Author($"data/text/line{i:D4}.txt", $"translated line {i}");
        }

        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);

        review.Operations.Should().HaveCountGreaterThan(2000);
        ui.Find<ItemsControl>("OperationRows").GetRealizedContainers().Should().HaveCountLessThan(40);
        var last = review.Operations[^1];
        Reveal(ui, last);
        ui.Find<ItemsControl>("OperationRows").ContainerFromItem(last).Should().NotBeNull("a row scrolled to gets its controls");
    }

    [AvaloniaFact]
    public async Task A_game_file_the_author_removed_stays_in_the_game_unless_its_deletion_is_chosen()
    {
        _work.Game("video/intro.bik", "intro film");
        _work.Game("video/outro.bik", "outro film");
        _work.Game("video/credits.bik", "credits film");
        _work.Game("video/legal.bik", "legal film");
        foreach (var film in new[] { "intro", "outro", "credits" })
        {
            _work.Author($"video/{film}.bik", $"{film} film with subtitles");
        }

        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var legal = Row(review, "legal.bik");
        legal.IsDecision.Should().BeTrue();
        legal.Number.Should().Be("–");

        Reveal(ui, legal);
        ui.Click(Pill(ui, CreatorWording.Choice(FileChoice.Delete, Creator.Comparison.FileDifference.Missing)));

        await UiHarness.WaitUntilAsync(() => Row(review, "legal.bik").KindText == Strings.Creator_KindDelete);
        ui.Page().Session!.Review!.Plan.Operations.Should().Contain(operation =>
            operation.Kind == OperationKind.Delete && operation.Path == "video/legal.bik");
    }

    [AvaloniaFact]
    public async Task Advanced_mode_keeps_the_package_and_says_when_a_rename_takes_a_file_an_earlier_step_wrote()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var operations = ui.Page().Session!.Review!.Plan.Operations;

        ui.Click(Pill(ui, Strings.Creator_ModeAdvanced));
        await ui.AnswerAsync(Strings.Creator_ToAdvancedConfirm);
        await UiHarness.WaitUntilAsync(() => review.IsAdvanced && review.Steps.Count == operations.Count);
        review.Title.Should().Be(Text.Format(Strings.Creator_StepsTitle, ("part", Strings.Creator_PartBase)));
        review.Steps.Should().OnlyContain(step => !step.IsEditing && !step.HasVersions, "a project of one version limits no step");
        await ui.RenderBothAsync("creator-advanced", () => ScrollTo(ui.Find<RadioButton>("AdvancedMode")));
        ui.Page().Session!.Review!.Plan.Operations.Select(operation => (operation.Kind, operation.Path))
            .Should().Equal(operations.Select(operation => (operation.Kind, operation.Path)));
        ui.Page().PartLine.Should().Contain(Text.Format(Strings.Creator_PartMode, ("mode", nameof(CreatorMode.Advanced))));

        review.MoveStep(7, 0);
        await UiHarness.WaitUntilAsync(() => review.Steps[1].MoveBefore == 0);
        review.Steps[2].Second = "data/config.xlm";
        await UiHarness.WaitUntilAsync(() => review.Steps[2].HasProblem);
        var (moved, mistyped) = (review.Steps[1], review.Steps[2]);
        moved.Should().Match<StepRow>(row => row.HasProblem && row.IsFirstFaulty && !row.IsSecondFaulty);
        mistyped.Findings.Should().ContainSingle().Which.Text.Should().Be(CreatorWording.Finding(
            new PlanFinding(FindingKind.GameFileMissing, "data/config.xlm") { SuggestedPath = "data/config.xml" }));
        mistyped.Should().Match<StepRow>(row => row.HasProblem && row.IsSecondFaulty && !row.IsFirstFaulty);
        ui.Page().HasBlockedText.Should().BeTrue("the rename would set the author's library aside instead of the game's");
        ui.Page().BlockedText.Should().Be("Najpierw trzeba odpowiedzieć na pytanie w „Zasadach Bazy Spolszczeń”"
            + " i poprawić 2 problemy w krokach 2 i 3.");
        review.Steps.Where(step => step.IsEditing).Should().Equal([moved, mistyped], "a problem opens the step's fields");
        await ui.RenderBothAsync("creator-advanced-problem", () => ShowStep(ui, 1));

        ui.Find<ItemsControl>("StepRows").ScrollIntoView(mistyped);
        ui.Click(ui.Button(Text.Format(Strings.Creator_FixPath, ("name", "config.xml"))));
        await UiHarness.WaitUntilAsync(() => !mistyped.HasProblem);
        mistyped.Second.Should().Be("data/config.xml");
        ui.Click(ui.Button(moved.MoveBeforeAction));
        await UiHarness.WaitUntilAsync(() => review.Steps[0].Kind == OperationKind.Rename && !ui.Page().HasBlockedText);
        review.Steps.Should().OnlyContain(step => step.MoveBefore == null);
        review.Steps[0].IsEditing.Should().BeTrue("the fields opened by a problem follow their step until the author folds them");

        ui.Click(Pill(ui, Strings.Creator_ModeSimple));
        await ui.AnswerAsync(Strings.Creator_ToSimpleConfirm);
        await UiHarness.WaitUntilAsync(() => !review.IsAdvanced && !ui.Page().HasBlockedText);
        ui.Page().Session!.Part.Steps.Should().BeEmpty();
        ui.Page().PartLine.Should().Contain(Text.Format(Strings.Creator_PartMode, ("mode", nameof(CreatorMode.Simple))));
    }

    [AvaloniaFact]
    public async Task Editing_a_step_keeps_the_versions_it_is_limited_to()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        ui.Click(Pill(ui, Strings.Creator_ModeAdvanced));
        await ui.AnswerAsync(Strings.Creator_ToAdvancedConfirm);
        await UiHarness.WaitUntilAsync(() => review.IsAdvanced);
        var session = ui.Page().Session!;
        session.ChangePart(part => part with { Steps = new(part.Steps.Items.SetItem(1, part.Steps[1] with { Only = [CreatorWorkspace.Lantern] })) });
        var limited = session.Part.Steps[1];

        review.Steps[1].Second = "data/edited.bin";

        session.Part.Steps[1].Should().NotBe(limited);
        session.Part.Steps[1].Only.Should().Equal(CreatorWorkspace.Lantern);
    }

    [AvaloniaFact]
    public async Task A_removed_step_comes_back_to_its_place()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        ui.Click(Pill(ui, Strings.Creator_ModeAdvanced));
        await ui.AnswerAsync(Strings.Creator_ToAdvancedConfirm);
        await UiHarness.WaitUntilAsync(() => review.IsAdvanced);
        var session = ui.Page().Session!;
        var steps = session.Part.Steps;
        review.Steps[^1].IsEditing = true;

        review.RemoveStepCommand.Execute(review.Steps[1]);
        await UiHarness.WaitUntilAsync(() => review.Steps.Count == steps.Count - 1);
        session.Part.Steps.Should().Equal(steps.Where((_, index) => index != 1));
        ui.Shell.Toasts.Items.Should().ContainSingle().Which.Title.Should().Be(Text.Format(Strings.Creator_StepRemoved, ("number", "2")));
        await ui.RenderAsync("creator-step-removed");
        ui.Click(ui.Button(Strings.Creator_UndoAccept));

        await UiHarness.WaitUntilAsync(() => review.Steps.Count == steps.Count);
        session.Part.Steps.Should().Equal(steps);
        review.Steps.Where(step => step.IsEditing).Should().Equal([review.Steps[^1]], "open fields follow their step");
    }

    [AvaloniaFact]
    public async Task A_step_limited_to_one_version_is_absent_from_the_other_s_package()
    {
        for (var i = 0; i < 9; i++)
        {
            _work.Author($"data/text/line{i}.txt", $"line {i} of the translation");
        }

        _work.Game("video/intro_en.usm", "the intro with English subtitles burnt in");
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        // The copy ships another original of the file the author changed, so the patch meets two originals.
        File.WriteAllText(Path.Combine(gog.Game.InstallDirectory, "data", "strings.bin"), "strings of the original game, as the other store ships them");
        using var ui = await OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([.. _work.Detected, gog]) : null;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.HasOffer);
        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.Cells.All(cell => cell.Review is not null));
        page.ShowOperationsCommand.Execute(null);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        var (review, session) = (page.Review, page.Session!);
        ui.Click(Pill(ui, Strings.Creator_ModeAdvanced));
        await ui.AnswerAsync(Strings.Creator_ToAdvancedConfirm);
        await UiHarness.WaitUntilAsync(() => review.IsAdvanced);

        session.Part.Steps.Should().OnlyContain(step => step.Only.Count == 0, "both versions' packages hold the same steps");
        review.VersionsLead.Should().Be(Strings.Creator_StepsEveryVersion);
        ui.Click(ui.Button(Strings.Creator_AddDeleteStep));
        await UiHarness.WaitUntilAsync(() => review.Steps.Count == 18 && review.Steps[17].IsEditing);
        // After the second patch, so the copies after it fold.
        review.MoveStep(17, 7);
        await UiHarness.WaitUntilAsync(() => review.Steps[7] is { Kind: OperationKind.Delete, IsEditing: true });
        review.Steps[7].First = "video/intro_en.usm";
        await UiHarness.WaitUntilAsync(() => !review.Steps[7].HasProblem);
        ui.Find<ItemsControl>("StepRows").ScrollIntoView(review.Steps[7]);
        UiHarness.Settle();
        ui.Click(ui.Find<ToggleButton>().First(pill => pill.IsEffectivelyVisible && pill.DataContext is StepVersion { Key: var key } version
            && key == CreatorWorkspace.Lantern && review.Steps[7].Versions.Contains(version)));

        await UiHarness.WaitUntilAsync(() => session.Part.Steps[7].Only.Count == 1);
        await session.SettledAsync();
        session.Part.Steps[7].Only.Should().Equal(gog.Key);
        session.ReviewOf(new CellKey("", CreatorWorkspace.Lantern))!.Plan.Operations.Should().NotContain(operation => operation.Kind == OperationKind.Delete);
        session.ReviewOf(new CellKey("", gog.Key))!.Plan.Operations.Should().ContainSingle(operation => operation.Kind == OperationKind.Delete)
            .Which.Path.Should().Be("video/intro_en.usm");
        review.Steps.Where(step => step.Kind == OperationKind.Patch).Select(step => (step.Second, step.Detail)).Should().Equal(
            ("data/config.xml", ""), ("data/strings.bin", Text.Format(Strings.Creator_PatchVariants, ("count", 2))));
        (review.Steps[0].VersionsText, review.Steps[7].VersionsText).Should().Be((Text.Format(Strings.Creator_StepVersions, ("all", "true"), ("stores", "")),
            Text.Format(Strings.Creator_StepVersions, ("all", "false"), ("stores", "GOG"))));
        review.Steps[7].Versions.Single(version => version.IsOn).CanTurn.Should().BeFalse("a step on no version would run on every one");
        (review.Steps.Count, review.MoreSteps).Should().Be((9, Text.Format(Strings.Creator_MoreSteps, ("count", 9))), "the tail of copies folds past its first");
        await ui.RenderBothAsync("creator-advanced-versions", () => ShowStep(ui, 6));

        ui.Click(ui.Button(review.Steps[7].EditName));
        await ui.RenderBothAsync("creator-advanced-folded", () => ShowStep(ui, 5));
        ui.Click(ui.Find<Button>("ShowAllSteps"));
        (review.Steps.Count, review.HasMoreSteps).Should().Be((18, false));
    }

    [AvaloniaFact]
    public async Task A_part_can_be_advanced_while_another_stays_simple()
    {
        using var ui = await OpenAsync();
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared);
        ui.Pickers.Folder = _work.Folder("Captions", ("data/captions/intro.srt", "captions of the intro"));
        page.AddPartCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.Cells.Count == 2 && page.Cells.All(cell => cell.Review is not null));
        page.SelectCellCommand.Execute(page.Cells[1]);
        page.ShowOperationsCommand.Execute(null);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));

        ui.Click(Pill(ui, Strings.Creator_ModeAdvanced));
        await ui.AnswerAsync(Strings.Dialog_Cancel);
        (Pill(ui, Strings.Creator_ModeAdvanced).IsChecked, Pill(ui, Strings.Creator_ModeSimple).IsChecked).Should().Be((false, true),
            "a switch declined leaves the mode as it is");
        ui.Click(Pill(ui, Strings.Creator_ModeAdvanced));
        await ui.AnswerAsync(Strings.Creator_ToAdvancedConfirm);

        await UiHarness.WaitUntilAsync(() => page.Review.IsAdvanced);
        page.Session!.Project.Parts.Select(part => part.Mode).Should().Equal(CreatorMode.Simple, CreatorMode.Advanced);
        page.Review.Title.Should().Be(Text.Format(Strings.Creator_StepsTitle, ("part", "Captions")));
        (page.Rows[0].Caption, page.Rows[1].Mode).Should().Be((Text.Format(Strings.Creator_PartMode, ("mode", "Simple")),
            Text.Format(Strings.Creator_PartMode, ("mode", "Advanced"))));
        page.SelectCellCommand.Execute(page.Cells[0]);
        await UiHarness.WaitUntilAsync(() => !page.Review.IsAdvanced);
        page.Review.Title.Should().Be(Strings.Creator_OperationsTitle);
    }

    [AvaloniaFact]
    public async Task A_package_with_a_program_asks_which_files_it_writes_while_the_game_runs_without_holding_the_check_up()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        await RuntimeTabAsync(ui);

        review.ShowsRuntimePrompt.Should().BeTrue();
        review.RuntimeRows.Should().BeEmpty();
        review.RuntimeCount.Should().BeEmpty();
        ui.Page().BeforeItems.Should().Contain(item => item.Text == Strings.Creator_BeforeRuntime && item.IsReminder);
        ui.Page().HasBlockedText.Should().BeFalse();
        ui.Find<Border>("RuntimeCard").BringIntoView();
        await ui.RenderAsync("creator-runtime-prompt");

    }

    [AvaloniaTheory]
    [InlineData(1280, 800, "")]
    [InlineData(960, 600, "-minimum")]
    public async Task A_file_the_software_creates_that_the_game_already_has_is_refused_with_the_ways_to_fix_it(double width, double height,
        string suffix)
    {
        _work.Game("data/movies.idx", Movies);
        _work.Game("data/movies_original.idx", Movies);
        using var ui = await OpenAsync(width, height);
        var review = await ReviewAsync(ui);
        await RuntimeTabAsync(ui);
        ui.Pickers.File = Path.Combine(_work.GameFolder, "data", "movies.idx");

        ui.Click(ui.Find<Button>("AddRuntimeChanges"));
        await UiHarness.WaitUntilAsync(() => review.RuntimeRows.Count == 1);
        ui.Click(ui.Find<Button>("AddRuntimeCreates"));
        await UiHarness.WaitUntilAsync(() => review.IsTypingRuntime);
        review.RuntimePath = "data/movies_original.idx";
        ui.Click(ui.Find<Button>("ConfirmRuntimePath"));
        await UiHarness.WaitUntilAsync(() => review.RuntimeRows.Count == 2 && review.HasRuntimeProblems);

        review.RuntimeRows.Select(row => (row.Folder + row.Name, row.State)).Should().Equal(
            ("data/movies.idx", "W grze (2,0\u00A0KB) – zostanie skopiowany i przywrócony"),
            ("data/movies_original.idx", "Nowy – tworzy go oprogramowanie"));
        review.RuntimeCount.Should().Be("2 pliki");
        review.RuntimeProblems.Should().Be("Do poprawienia: 1 problem");
        ui.Page().HasBlockedText.Should().BeTrue();
        ui.Page().BlockedText.Should().Be("Najpierw trzeba poprawić problem na karcie „Pliki zmieniane w grze”.");
        ui.Page().Session!.Part.RuntimeFiles.Should().Equal(
            new RuntimeFileChoice("data/movies.idx", RuntimeFileKind.ChangesGameFile),
            new RuntimeFileChoice("data/movies_original.idx", RuntimeFileKind.CreatesFile));
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        var refusedRow = ui.Find<Border>().Last(border => border.Classes.Contains("runtimeRow"));
        ScrollTo(refusedRow);
        ui.Render("creator-runtime-in-game" + suffix, width < 1280 ? null : 2450);

        var refused = review.RuntimeRows[1];
        refused.OffersFixes.Should().BeTrue();
        ui.Find<ItemsControl>("RuntimeRows").BringIntoView();
        UiHarness.Settle();
        Tap(ui, ui.Button(review.CheckFilesLabel));
        ui.Links.Opened.Should().Equal(new Uri("steam://validate/5100"));
        Tap(ui, ui.Button(Strings.Creator_Reveal, refused));
        ui.Links.Folders.Should().Equal(Path.Combine(_work.GameFolder, "data"));
        File.Delete(Path.Combine(_work.GameFolder, "data", "movies_original.idx"));
        await ui.Page().Cell!.CompareAsync();
        await UiHarness.WaitUntilAsync(() => ui.Page() is { Review.HasRuntimeProblems: false, HasBlockedText: false }
            && ui.Page().Session!.Review!.Plan.Findings.All(finding => finding.RuntimeIndex is null));
        var compared = ui.Page().Review;
        compared.RuntimeCount.Should().Be("2 pliki");
        ui.Find<Border>("RuntimeCard").BringIntoView();
        await ui.RenderAsync("creator-runtime" + suffix);
    }

    [AvaloniaTheory]
    [InlineData(1280, 800, "")]
    [InlineData(960, 600, "-minimum")]
    public async Task A_path_typed_for_a_file_the_software_creates_is_checked_as_it_is_typed(double width, double height, string suffix)
    {
        _work.Game("data/movies.idx", Movies);
        using var ui = await OpenAsync(width, height);
        var review = await ReviewAsync(ui);
        await RuntimeTabAsync(ui);
        ui.Pickers.File = Path.Combine(_work.GameFolder, "data", "movies.idx");
        ui.Click(ui.Find<Button>("AddRuntimeChanges"));
        await UiHarness.WaitUntilAsync(() => review.RuntimeRows.Count == 1);

        ui.Click(ui.Find<Button>("AddRuntimeCreates"));
        await UiHarness.WaitUntilAsync(() => review.IsTypingRuntime);
        review.RuntimePath = @"..\movies_original.idx";

        review.RuntimePathProblem.Should().Be("Ścieżka „..\\movies_original.idx” wychodzi poza folder gry.");
        review.CanConfirmRuntimePath.Should().BeFalse();
        ui.Find<TextBox>("RuntimePath").Classes.Should().Contain("faulty");
        UiHarness.Settle();
        ui.Find<Grid>("RuntimePathError").BringIntoView();
        await ui.RenderAsync("creator-runtime-typing" + suffix);

        review.RuntimePath = "data/movies.idx";
        review.RuntimePathProblem.Should().NotBeEmpty("the list names the file already");
        review.RuntimePath = "data/movies_original.idx";
        review.CanConfirmRuntimePath.Should().BeTrue();
        ui.Click(ui.Button(Strings.Creator_RuntimeCancel));
        review.IsTypingRuntime.Should().BeFalse();
        ui.Page().Session!.Part.RuntimeFiles.Should().ContainSingle();
    }

    [AvaloniaFact]
    public async Task A_file_chosen_in_the_folder_as_one_the_software_changes_stands_in_the_card_and_goes_back_to_its_operation()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        var config = Row(review, "config.xml");
        Reveal(ui, config);
        ui.Click(ui.Button(Strings.Creator_EditOperation, config));

        ui.Click(Pill(ui, CreatorWording.Choice(FileChoice.Runtime, Creator.Comparison.FileDifference.Changed)));
        await UiHarness.WaitUntilAsync(() => review.RuntimeRows.Count == 1);

        var row = review.RuntimeRows.Single();
        (row.Folder + row.Name, row.IsFromChoice).Should().Be(("data/config.xml", true));
        row.Reason.Should().Be(Strings.Creator_RuntimeWhy);
        review.Operations.OfType<OperationRow>().Should().NotContain(operation => operation.Name == "config.xml");
        Rules(review).Should().Contain(rule => rule.Kind == RuleKind.Accept, "a game's settings file asks first");
        await RuntimeTabAsync(ui);
        ui.Click(ui.Find<Button>().First(button => button.DataContext == row && ToolTip.GetTip(button) as string == row.RemoveName));

        await UiHarness.WaitUntilAsync(() => review.RuntimeRows.Count == 0);
        review.Operations.OfType<OperationRow>().Should().Contain(operation => operation.Name == "config.xml");
    }

    [AvaloniaFact]
    public async Task A_mistyped_game_file_offers_the_file_it_most_likely_means_in_its_place_on_the_list()
    {
        _work.Game("data/movies.idx", Movies);
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        await RuntimeTabAsync(ui);
        ui.Page().Session!.ChangePart(part => part
            .WithRuntimeFile(new RuntimeFileChoice("data/movie.idx", RuntimeFileKind.ChangesGameFile))
            .WithRuntimeFile(new RuntimeFileChoice("logs/streamer.log", RuntimeFileKind.CreatesFile)));
        await UiHarness.WaitUntilAsync(() => review.HasRuntimeProblems);

        var mistyped = review.RuntimeRows[0];
        mistyped.State.Should().BeEmpty("the game has no such file");
        mistyped.SuggestionText.Should().Be(Text.Format(Strings.Creator_FixPath, ("name", "movies.idx")));
        Tap(ui, ui.Button(mistyped.SuggestionText, mistyped));

        await UiHarness.WaitUntilAsync(() => !review.HasRuntimeProblems);
        ui.Page().Session!.Part.RuntimeFiles.Select(file => file.Path).Should().Equal("data/movies.idx", "logs/streamer.log");
    }

    [AvaloniaFact]
    public async Task A_game_file_an_undone_test_left_as_the_software_changed_it_is_refused_until_the_kept_copies_go()
    {
        _work.Game("data/movies.idx", Movies);
        var kept = new LeftoverBackup(Guid.NewGuid(), CreatorWorkspace.Lantern, "Lantern Isle", Path.Combine(_work.GameFolder, ".example"), 2048)
        {
            GameDirectory = _work.GameFolder,
            Kept = new KeptFilesSummary(["data/movies.idx"], 1, TestStates.Now, KeptReason.OriginalUnknown),
        };
        var leftovers = new List<LeftoverBackup> { kept };
        using var ui = await OpenAsync(answer: request => request is GetLeftoverBackups ? new LeftoverBackups([.. leftovers]) : null);
        var review = await ReviewAsync(ui);
        await RuntimeTabAsync(ui);

        ui.Page().Session!.ChangePart(part => part.WithRuntimeFile(new RuntimeFileChoice("data/movies.idx", RuntimeFileKind.ChangesGameFile)));
        await UiHarness.WaitUntilAsync(() => review.HasRuntimeProblems);

        review.RuntimeRows.Single().Findings.Should().ContainSingle();
        review.RuntimeRows.Single().OffersFixes.Should().BeTrue();
        leftovers.Clear();
        await ui.Page().Cell!.CompareAsync();
        await UiHarness.WaitUntilAsync(() => ui.Page() is { Review.HasRuntimeProblems: false, HasBlockedText: false });
    }

    [AvaloniaFact]
    public async Task A_declared_file_that_is_not_the_store_s_waits_for_the_store_s_check()
    {
        _work.Game("data/movies.idx", Movies);
        _work.ListFiles();
        _work.Game("data/movies.idx", new string('x', Movies.Length));
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        await RuntimeTabAsync(ui);
        ui.Page().Session!.ChangePart(part => part.WithRuntimeFile(new RuntimeFileChoice("data/movies.idx", RuntimeFileKind.ChangesGameFile)));
        await UiHarness.WaitUntilAsync(() => review.HasRuntimeProblems);

        review.RuntimeRows.Single().Findings.Single().Text.Should().Contain("„data/movies.idx” różni się teraz od pliku ze sklepu");
        await ui.RenderBothAsync("creator-runtime-changed-store-file", () => ui.Button(review.CheckFilesLabel).BringIntoView());
        ui.Unnamed().Should().BeEmpty();
        _work.Game("data/movies.idx", Movies);
        ui.Window.Activate();

        await UiHarness.WaitUntilAsync(() => !review.HasRuntimeProblems);
    }

    [AvaloniaFact]
    public async Task Only_the_files_an_undone_test_left_in_the_game_s_current_folder_are_refused()
    {
        _work.Game("data/movies.idx", Movies);
        _work.Game("data/sounds.idx", "sounds of the original game");
        LeftoverBackup Kept(string folder, string path) =>
            new(Guid.NewGuid(), CreatorWorkspace.Lantern, "Lantern Isle", Path.Combine(folder, ".example"), 2048)
            {
                GameDirectory = folder,
                Kept = new KeptFilesSummary([path], 1, TestStates.Now, KeptReason.OriginalUnknown),
            };
        LeftoverBackups leftovers = new([Kept(_work.GameFolder, "data/sounds.idx"), Kept(_work.GameFolder + " (old)", "data/movies.idx")]);
        using var ui = await OpenAsync(answer: request => request is GetLeftoverBackups ? leftovers : null);
        var review = await ReviewAsync(ui);
        await RuntimeTabAsync(ui);

        ui.Page().Session!.ChangePart(part => part
            .WithRuntimeFile(new RuntimeFileChoice("data/movies.idx", RuntimeFileKind.ChangesGameFile))
            .WithRuntimeFile(new RuntimeFileChoice("data/sounds.idx", RuntimeFileKind.ChangesGameFile)));
        await UiHarness.WaitUntilAsync(() => review.HasRuntimeProblems);

        review.RuntimeRows.Select(row => row.Findings.Count).Should().Equal([0, 1], "copies kept from another folder of the game say nothing of this one");
    }

    [AvaloniaFact]
    public async Task The_store_check_follows_the_store_and_falls_back_to_words()
    {
        _work.Game("data/movies_original.idx", Movies);
        var gog = _work.CopyOfLantern(new GameKey(StoreId.Gog, "1205100"));
        using var ui = await OpenAsync();
        ui.Agent.Answer = request => request is GetDetectedGames ? new DetectedGames([.. _work.Detected, gog]) : null;
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.HasOffer);
        page.Session!.ChangePart(part => part.WithRuntimeFile(new RuntimeFileChoice("data/movies_original.idx", RuntimeFileKind.CreatesFile)));
        page.AddOfferCommand.Execute(null);
        await UiHarness.WaitUntilAsync(() => page.IsTable && page.Cells.All(cell => cell.Review is not null));
        await RuntimeTabAsync(ui);
        await UiHarness.WaitUntilAsync(() => page.Review.RuntimeRows is [{ OffersFixes: true }]);
        (page.Review.CanCheckFiles, page.Review.CheckStore, page.Review.CellLine).Should().Be((true, "steam", "Podstawa · Steam"));

        page.Tab = ProjectTab.Release;
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        ui.Click(ui.Button(page.Cells[1].Name));
        ui.Press(Key.Escape);
        await RuntimeTabAsync(ui);

        (page.IsPanelOpen, page.Review.CheckStore, page.Review.CanCheckFiles, page.Review.CellLine).Should().Be((false, "gog", false, "Podstawa · GOG"),
            "the tab shows the cell chosen last");
        page.Review.StoreCheckWords.Should().Be(Text.Format(Strings.Creator_StoreCheckWords, ("storeId", "gog"), ("store", "GOG")));
        ui.Find<TextBlock>().Should().Contain(text => text.IsEffectivelyVisible && text.Text == page.Review.StoreCheckWords);
        ui.Find<Border>("RuntimeCard").BringIntoView();
        await ui.RenderAsync("creator-runtime-gog");
    }

    [AvaloniaFact]
    public async Task The_check_names_every_control_for_screen_readers()
    {
        using var ui = await OpenAsync();
        var review = await ReviewAsync(ui);
        Reveal(ui, Row(review, "config.xml"));
        ui.Click(ui.Button(Strings.Creator_EditOperation, Row(review, "config.xml")));
        ui.Page().Session!.ChangePart(part => part.WithRuntimeFile(new RuntimeFileChoice("data/movies.idx", RuntimeFileKind.CreatesFile)));
        await UiHarness.WaitUntilAsync(() => review.RuntimeRows.Count == 1);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        ui.Unnamed().Should().BeEmpty();
        await RuntimeTabAsync(ui);
        ui.Click(ui.Find<Button>("AddRuntimeCreates"));
        await UiHarness.WaitUntilAsync(() => review.IsTypingRuntime);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));

        ui.Unnamed().Should().BeEmpty();
        ui.Page().Tab = ProjectTab.Release;
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        ui.Click(Pill(ui, Strings.Creator_ModeAdvanced));
        await ui.AnswerAsync(Strings.Creator_ToAdvancedConfirm);
        await UiHarness.WaitUntilAsync(() => review.IsAdvanced);
        review.Steps[1].Second = "data/missing.bin";
        await UiHarness.WaitUntilAsync(() => review.Steps[1].IsEditing);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        ui.Unnamed().Should().BeEmpty();
    }

    public void Dispose() => _work.Dispose();

    private async Task<UiHarness> OpenAsync(double width = 1280, double height = 800, Func<Message, Message?>? answer = null)
    {
        var ui = await _work.OpenAsync(width: width, height: height);
        ui.Agent.Answer = request => _work.Answer(request) ?? answer?.Invoke(request);
        return ui;
    }

    private async Task<ReviewViewModel> ReviewAsync(UiHarness ui)
    {
        var page = await CreatorWorkspace.NewProjectAsync(ui, _work.AuthorFolder, "Lantern Isle");
        await UiHarness.WaitUntilAsync(() => page.Cell!.IsCompared && page.Session!.Review is not null);
        page.ShowOperationsCommand.Execute(null);
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
        return page.Review;
    }

    private static async Task RuntimeTabAsync(UiHarness ui)
    {
        ui.Page().Tab = ProjectTab.Runtime;
        await UiHarness.WaitAsync(TimeSpan.FromMilliseconds(400));
    }

    private static List<RuleRow> Rules(ReviewViewModel review) => [.. review.OpenRules, .. review.AcceptedRules];

    private static OperationRow Row(ReviewViewModel review, string name) =>
        review.Operations.OfType<OperationRow>().Single(row => row.Name == name);

    // Only the rows in sight have controls, as a player scrolling the list would find them.
    private static void Reveal(UiHarness ui, IReviewRow row)
    {
        ui.Find<ItemsControl>("OperationRows").ScrollIntoView(row);
        UiHarness.Settle();
    }

    // Only the steps in sight have controls.
    private static void ShowStep(UiHarness ui, int index)
    {
        var steps = ui.Find<ItemsControl>("StepRows");
        steps.ScrollIntoView(index);
        UiHarness.Settle();
        ScrollTo(steps.ContainerFromIndex(index)!, 0);
    }

    // The operations above are virtualised, so the page's height is an estimate that settles only as it scrolls.
    private static void ScrollTo(Control control, double above = 120)
    {
        var viewer = control.FindAncestorOfType<ScrollViewer>()!;
        for (var i = 0; i < 8; i++)
        {
            UiHarness.Settle();
            var below = control.TranslatePoint(default, viewer)!.Value.Y - above;
            if (Math.Abs(below) < 2)
            {
                return;
            }

            viewer.Offset = viewer.Offset.WithY(Math.Max(0, viewer.Offset.Y + below));
        }
    }

    private static void Tap(UiHarness ui, Control control)
    {
        control.BringIntoView();
        UiHarness.Settle();
        ui.Click(control);
    }

    private static string? Focused(UiHarness ui) => (ui.Window.FocusManager?.GetFocusedElement() as Button)?.Content as string;

    private static RuleRow? FocusedRow(UiHarness ui) => (ui.Window.FocusManager?.GetFocusedElement() as Button)?.CommandParameter as RuleRow;

    private static RadioButton Pill(UiHarness ui, string name, object? context = null) =>
        ui.Find<RadioButton>().First(pill => pill.IsEffectivelyVisible && (context is null || pill.DataContext == context)
            && ControlAutomationPeer.CreatePeerForElement(pill).GetName() == name);

    private static TextBox Box(UiHarness ui, string name) =>
        ui.Find<TextBox>().First(box => box.IsEffectivelyVisible && ControlAutomationPeer.CreatePeerForElement(box).GetName() == name);

}
