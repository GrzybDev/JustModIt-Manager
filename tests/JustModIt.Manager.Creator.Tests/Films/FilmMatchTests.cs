using System.Collections.Immutable;
using System.Text;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Tests.TestSupport;

namespace JustModIt.Manager.Creator.Tests.Films;

public sealed class FilmMatchTests
{
    [Fact]
    public async Task Subtitles_go_to_the_film_with_the_longest_name_they_start_with_and_the_rest_are_named()
    {
        using var workspace = new Workspace();
        foreach (var film in new[] { "Movies/intro.mp4", "Movies/ending.mp4", "Movies/ending_a.mp4", "Videos/intro.webm", "Movies/credits.bik", "Movies/duel.emov" })
        {
            workspace.Game(film, "film");
        }

        workspace.Game("sounds/step.ogg", "a sound is no film");
        foreach (var file in new[] { "subs/Intro_pl.ass", "subs/intro.srt", "Videos/intro.srt", "subs/ending_a_pl.ass", "subs/ending.polish.srt", "subs/introduction.srt", "subs/duel.srt", "voices/intro.wav",
            "other fonts/Ember.ttf", "fonts/Ember.otf" })
        {
            workspace.Author(file, "file");
        }

        var comparison = await workspace.CompareAsync();
        var match = FilmMatch.Of(comparison, FilmMatch.SubtitleExtensions);

        match.Films.Should().Equal(("Movies/duel.emov", "subs/duel.srt"), ("Movies/ending.mp4", "subs/ending.polish.srt"), ("Movies/ending_a.mp4", "subs/ending_a_pl.ass"), ("Movies/intro.mp4", "subs/Intro_pl.ass"),
            ("Videos/intro.webm", "Videos/intro.srt"));
        match.FilmCount.Should().Be(6);
        match.Unmatched.Should().Equal("subs/introduction.srt");
        FilmMatch.Of(comparison, FilmMatch.SoundExtensions).Films.Should().ContainSingle().Which.File.Should().Be("voices/intro.wav");
        FilmMatch.FontsFolder(comparison).Should().Be("fonts");
    }

    // Lines of the module's own log.
    [Fact]
    public void A_missing_font_and_a_missing_letter_are_told_apart()
    {
        var check = SubtitleCheck.Read(new FilmRunResult(null, """
            [Parsed_subtitles_1 @ 0xd79d80] can't find selected font provider
            [Parsed_subtitles_1 @ 0xd79fc0] fontselect: failed to find any fallback with glyph 0x0 for font: (Ember Sans, 400, 0)
            [Parsed_subtitles_1 @ 0xd79d80] fontselect: failed to find any fallback with glyph 0x65E5 for font: (Georgia, 400, 0)
            [Parsed_subtitles_1 @ 0xd79d80] fontselect: failed to find any fallback with glyph 0x672C for font: (Georgia, 400, 0)
            [Parsed_subtitles_1 @ 0xd79d80] fontselect: failed to find any fallback with glyph 0x65E5 for font: (Georgia, 400, 0)
            """, []));

        check.Should().Be(new SubtitleCheck(IsSubtitles: true, IsReadable: true, ["Ember Sans"], [("Georgia", "日本")]));
        SubtitleCheck.Read(new FilmRunResult(null, "[srt @ 0xd7ca20] Invalid UTF-8 in decoded subtitles text; maybe missing -sub_charenc option", [])).IsReadable.Should().BeFalse();
        SubtitleCheck.Read(new FilmRunResult(StepProblem.ModuleFailed, "[Parsed_subtitles_1 @ 0xb9df10] Unable to open /pkg/subtitles.srt", [])).IsSubtitles.Should().BeFalse();
    }

    [Fact]
    public void A_whole_subtitle_file_is_checked_without_its_film()
    {
        // The filter could not take the file's own name.
        var subtitles = new PlannedStepFile("subtitles", "It's [a, b] 100%.ass", "/pkg/subtitles.ass", new FileReference("D:/work/It's [a, b] 100%.ass", default));
        var film = new PlannedItem(0, "", new StepItem())
        {
            Payloads = [subtitles],
            ModulePaths = new(ImmutableDictionary<string, string>.Empty.Add("pkg:subtitles", "/pkg/subtitles.ass").Add("pkg:fonts", "/pkg/fonts")),
        };

        var run = SubtitleCheck.RunFor(film, FilmArguments.Subtitles(), 600.04);

        run.Inputs.Should().Equal(new ModuleInput("/pkg/subtitles.ass", "D:/work/It's [a, b] 100%.ass"));
        string.Join(' ', run.Arguments).Should().EndWith("-filter_complex color=size=64x36:rate=5:duration=600.04,subtitles=/pkg/subtitles.ass:fontsdir=/pkg/fonts -f null -");
    }

    [Fact]
    public void A_file_that_is_not_in_Unicode_takes_the_code_page_of_the_target_language()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var old = Encoding.GetEncoding(1250).GetBytes("Zażółć gęślą jaźń");

        SubtitleFile.Read(old, "pl").CodePage.Should().Be(1250);
        SubtitleFile.Read(old, "").CodePage.Should().Be(1252);
    }

    [Fact]
    public void The_times_of_subtitles_are_read_from_every_format_in_the_order_of_the_film()
    {
        const string Styled = "[Events]\r\nFormat: Layer, Start, End, Style, Text\r\nDialogue: 0,0:01:02.50,0:01:04.00,Default,,0,0,0,,Second\r\nComment: 0,0:00:03.00,0:00:04.00,Default,No\r\nDialogue: 1,0:00:01.00,0:00:02.25,Sign,First\r\n";
        const string Plain = "1\n00:00:01,000 --> 00:00:02,250\nFirst\n\n2\n00:01:02,500 --> 00:01:04,000\nSecond, at 0:10,5\n";
        const string Web = "WEBVTT\n\n00:01.000 --> 00:02.250 line:1\nFirst\n\n01:02.500 --> 01:04.000\nSecond\n";

        foreach (var content in new[] { Encoding.UTF8.GetBytes(Styled), Encoding.UTF8.GetBytes(Plain), Encoding.UTF8.GetBytes(Web), [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Plain)] })
        {
            SubtitleFile.Read(content, "pl").Should().Be(new SubtitleFile(null, [(1, 2.25), (62.5, 64)]));
        }

        SubtitleFile.Read([.. Encoding.UTF8.GetBytes(Plain), 0xBF], "pl").Should().Be(new SubtitleFile(1250, [(1, 2.25), (62.5, 64)]));
        SubtitleFile.Read([0x4B, 0x42, 0x32], "pl").Lines.Should().BeEmpty();
    }
}
