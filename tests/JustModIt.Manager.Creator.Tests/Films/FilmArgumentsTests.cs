using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Steps;

namespace JustModIt.Manager.Creator.Tests.Films;

public sealed class FilmArgumentsTests
{
    private const string Common = "-hide_banner -nostats -loglevel warning -y ";
    private const string Subtitles = "subtitles={pkg:subtitles}:fontsdir={pkg:fonts}";
    private const string Join = "-f concat -safe 0 -i {pkg:parts} -i {in:video} -map 0:v -map 1:a? -map 1:s? -map_metadata 1 -map_chapters 1 -disposition:v default -c copy ";

    [Theory]
    [InlineData("h264.mp4", 7 * 240240 * (1d / 24000), true, 8, "libx264 -preset veryfast -crf 18 -profile:v high -enc_time_base -1 -fps_mode passthrough -movie_timescale 90000", "-movie_timescale 90000 -movflags +faststart ")]
    [InlineData("late.mkv", 24.9, true, 3, "libx264 -preset veryfast -crf 18 -profile:v high -enc_time_base -1 -fps_mode passthrough", "")]
    [InlineData("vp8.webm", 20, false, 3, "libvpx -crf 10 -b:v 8M -deadline good -cpu-used 4 -enc_time_base -1 -fps_mode passthrough", "")]
    [InlineData("theora.ogv", 19.99, true, 2, "libtheora -q:v 8 -fps_mode cfr", "")]
    [InlineData("wmv1.wmv", 20.2, false, 3, "wmv2 -q:v 3 -enc_time_base -1 -fps_mode passthrough", "")]
    public void Subtitles_are_drawn_in_pieces_that_keep_every_frame_s_time(string film, double last, bool hasFractionalRate, int pieces, string encoder,
        string container)
    {
        var facts = FilmFacts.Read(FilmFactsTests.Kept[film])!;
        var first = facts.Frames.Times[0];
        facts = facts with { Frames = facts.Frames with { Times = [first, last] }, HasFractionalRate = hasFractionalRate };

        var runs = FilmArguments.Picture(facts, "Movies/" + film, FilmArguments.Subtitles());

        var extension = Path.GetExtension(film);
        Text(runs[0]).Should().Be(Common + "-seek_timestamp 1 -ss {segment:seek} -copyts -start_at_zero -i {in:video} -map 0:v:0 -vf trim=start={segment:start}:end={segment:end}," + Subtitles
            + ",setpts=PTS-{segment:start}/TB -c:v " + encoder + " {tmp}/{segment:index}" + extension);
        Text(runs[1]).Should().Be(Common + (first > 0 ? FormattableString.Invariant($"-itsoffset {first:0.###} ") : "") + Join + container + "{out:video}");
        StepParts.TextOf(new StepItem { Runs = runs }).Should().Be(string.Concat(Enumerable.Range(0, pieces)
                .Select(piece => $"file /tmp/{piece}{extension}\ninpoint 0\nduration {(hasFractionalRate ? "10.01" : "10")}\n")),
            "a film that ends where a piece begins still has a frame in it, and no piece is empty");
        var other = FilmArguments.Subtitles("Ember Sans", 22, 1250);
        FilmArguments.WithSubtitles(runs, other).Should().Equal(FilmArguments.Picture(facts, film, other), "a film is read once, whatever its subtitles become");
        FilmArguments.Whole(runs, film).Should().Equal(FilmArguments.Picture(facts, film, FilmArguments.Subtitles(), isWhole: true));
    }

    [Theory]
    [InlineData("mpeg2.mpg", false, "mpeg2video -q:v 3 -c:a copy -c:s copy ")]
    [InlineData("h264.mp4", true, "libx264 -preset veryfast -crf 18 -profile:v high -enc_time_base -1 -fps_mode passthrough -movie_timescale 90000 -c:a copy -c:s copy -movie_timescale 90000 -movflags +faststart ")]
    public void A_film_that_loses_frames_when_it_is_cut_is_made_in_one_piece(string film, bool isWhole, string rest) =>
        Text(FilmArguments.Picture(FilmFacts.Read(FilmFactsTests.Kept[film])!, film, FilmArguments.Subtitles(), isWhole).Should().ContainSingle().Which)
            .Should().Be(Common + "-i {in:video} -map 0:v:0 -map 0:a? -map 0:s? -vf " + Subtitles + " -c:v " + rest + "{out:video}");

    [Theory]
    [InlineData("Baseline", 0, "-crf 18 -profile:v baseline -bf 0 ")]
    [InlineData("Constrained Baseline", 0, "-crf 18 -profile:v baseline -bf 0 ")]
    [InlineData("Main", 1, "-crf 18 -profile:v main -b-pyramid none ")]
    [InlineData("High 10", 2, "-crf 18 ")]
    [InlineData(null, 0, "-crf 18 -bf 0 ")]
    public void H264_asks_no_more_of_a_player_than_the_original(string? profile, int reorderDepth, string settings)
    {
        var facts = FilmFacts.Read(FilmFactsTests.Kept["h264.mp4"])!;

        Text(FilmArguments.Picture(facts with { Profile = profile, Frames = facts.Frames with { ReorderDepth = reorderDepth } }, "intro.avi", "null")[0]).Should().Contain(settings + "-fps_mode cfr");
    }

    [Fact]
    public void Sound_that_comes_before_the_picture_stays_there()
    {
        var log = FilmFactsTests.Kept["h264.mp4"].Log.Split('\n').ToList();
        var (picture, sound) = (log.FindIndex(line => line.Contains(": Video: ", StringComparison.Ordinal)), log.FindIndex(line => line.Contains(": Audio: ", StringComparison.Ordinal)));
        (log[picture], log[sound]) = (log[sound], log[picture]);
        var facts = FilmFacts.Read(FilmFactsTests.Kept["h264.mp4"] with { Log = string.Join('\n', log) })!;

        var runs = FilmArguments.Picture(facts, "intro.mp4", "null");
        Text(runs[1]).Should().Contain("-map 1:a? -map 0:v -map 1:s?");
        Text(FilmArguments.Picture(facts, "intro.mp4", "null", isWhole: true)[0]).Should().Contain("-map 0:a? -map 0:v:0 -map 0:s?");
        FilmArguments.Whole(runs, "intro.mp4").Should().Equal(FilmArguments.Picture(facts, "intro.mp4", "null", isWhole: true));
    }

    [Fact]
    public void A_film_that_a_later_app_cut_otherwise_starts_from_plain_arguments()
    {
        var runs = FilmArguments.Picture(FilmFacts.Read(FilmFactsTests.Kept["h264.mp4"])!, "intro.mp4", "null");

        foreach (var arguments in new[] { "-i {in:video} {tmp}/{segment:index}.mp4", "-vf null {tmp}/{segment:index}.mp4" })
        {
            FilmArguments.Whole([runs[0] with { Arguments = [.. arguments.Split(' ')] }, runs[1]], "intro.mp4").Should().Equal(FilmArguments.Plain);
        }
    }

    [Theory]
    [InlineData("h264.mp4", ".M4V", "mp4")]
    [InlineData("vp9.webm", ".emov", "webm")]
    public void The_module_is_told_the_format_of_a_name_it_does_not_know(string film, string extension, string format) =>
        FilmArguments.Picture(FilmFacts.Read(FilmFactsTests.Kept[film])!, "Intro" + extension, FilmArguments.Subtitles()).Select(run => string.Join(' ', run.Arguments.TakeLast(3)))
            .Should().Equal($"-f {format} {{tmp}}/{{segment:index}}{extension.ToLowerInvariant()}", $"-f {format} {{out:video}}");

    [Fact]
    public void A_font_and_an_encoding_reach_the_filter_as_they_are_called()
    {
        FilmArguments.Subtitles("Ember Sans", 22, 1250).Should().Be(Subtitles + ":force_style='FontName=Ember Sans,FontSize=22':charenc=CP1250");
        FilmArguments.Subtitles("D'Art: x").Should().Be(Subtitles + @":force_style='FontName=D\'\''Art\: x,FontSize=18'");
    }

    private static string Text(StepRun run) => string.Join(' ', run.Arguments);
}
