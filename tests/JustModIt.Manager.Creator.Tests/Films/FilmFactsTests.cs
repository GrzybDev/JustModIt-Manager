using System.Text;
using System.Text.RegularExpressions;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Tests.TestSupport;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Creator.Tests.TestSupport;

namespace JustModIt.Manager.Creator.Tests.Films;

public sealed class FilmFactsTests
{
    /// <summary>What the FFmpeg module wrote for a short film of each codec and for two files that are none.</summary>
    internal static readonly IReadOnlyDictionary<string, FilmRunResult> Kept = File.ReadAllText(Path.Join(AppContext.BaseDirectory, "Films", "Fixtures", "films.txt"))
        .Split("== ", StringSplitOptions.RemoveEmptyEntries).Select(film => film.Split("\n--\n"))
        .ToDictionary(film => film[0].Split(' ')[0], film => new FilmRunResult(film[0].Split('\n')[0].EndsWith('0') ? null : StepProblem.ModuleFailed, film[0], Encoding.UTF8.GetBytes(film[1])));

    [Theory]
    [InlineData("h264.mp4", "H264", 320, 180, 8, 0, 0.291958, true, "aac 48000 6")]
    [InlineData("late.mkv", "H264", 320, 180, 9, 0.722, 0.989, true, "aac 48000 1")]
    [InlineData("hevc.mp4", "HEVC", 320, 180, 8, 0, 0.233333, false, "", false)]
    [InlineData("vp8.webm", "VP8", 320, 180, 9, 0.003, 0.27, false, "vorbis 48000 2")]
    [InlineData("vp9.webm", "VP9", 320, 180, 12, 0.007, 0.191, true, "opus 48000 1")]
    [InlineData("av1.webm", "AV1", 320, 180, 9, 0.007, 0.274, false, "opus 48000 1", false)]
    [InlineData("theora.ogv", "THEORA", 320, 180, 9, 0, 0.266933, true, "vorbis 48000 1")]
    [InlineData("wmv1.wmv", "WMV1", 320, 180, 8, 0.043, 0.323, false, "wmav2 48000 1")]
    [InlineData("wmv2.wmv", "WMV2", 320, 180, 8, 0.043, 0.323, false, "wmav2 48000 1")]
    [InlineData("mpeg4.avi", "MPEG4", 320, 180, 8, 0, 0.32, false, "mp3 48000 1")]
    [InlineData("mjpeg.avi", "MJPEG", 320, 180, 8, 0, 0.28, false, "pcm_s16le 48000 1")]
    [InlineData("mpeg1.mpg", "MPEG1VIDEO", 320, 180, 8, 0, 0.28, false, "mp2 48000 1")]
    [InlineData("mpeg2.mpg", "MPEG2VIDEO", 720, 480, 9, 0, 0.266933, true, "ac3 48000 6")]
    public void The_facts_of_a_film_come_from_what_the_module_wrote(string film, string codec, int width, int height, int frames, double first, double last,
        bool hasFractionalRate, string sound, bool canWrite = true)
    {
        var facts = FilmFacts.Read(Kept[film])!;

        (facts.CodecName, facts.Frames.Width, facts.Frames.Height, facts.Frames.Times.Count).Should().Be((codec, width, height, frames));
        facts.Frames.Times[0].Should().BeApproximately(first, 1e-6);
        facts.Frames.Times[^1].Should().BeApproximately(last, 1e-6);
        facts.Seconds.Should().BeInRange(last, last + 0.15);
        facts.HasFractionalRate.Should().Be(hasFractionalRate);
        string.Join(", ", facts.Sounds.Select(track => $"{track.Codec} {track.SampleRate} {track.Channels}")).Should().Be(sound);
        FilmArguments.CanWrite(facts).Should().Be(canWrite);
    }

    [Theory]
    [InlineData("h264.mp4", "High", 2)]
    [InlineData("late.mkv", "High", 2)]
    [InlineData("vp8.webm", null, 0)]
    [InlineData("wmv2.wmv", null, 0)]
    [InlineData("mpeg4.avi", "Simple Profile", 0)]
    public void What_a_player_has_to_know_of_the_codec_is_read_as_well(string film, string? profile, int reorderDepth)
    {
        var facts = FilmFacts.Read(Kept[film])!;

        (facts.Profile, facts.Frames.ReorderDepth).Should().Be((profile, reorderDepth));
    }

    [Fact]
    public void A_file_that_is_no_film_says_so_and_a_recording_still_tells_its_sound()
    {
        FilmFacts.Read(Kept["text.mp4"]).Should().BeNull();
        FilmFacts.Read(Kept["sound.mp3"]).Should().BeNull();
        FilmFacts.SoundsOf(Kept["sound.mp3"].Log).Should().Equal(new FilmSound("mp3", 44100, 1));
        FilmFacts.ReadSounds(new FilmRunResult(null, "  Duration: 00:00:15.04, bitrate: 705 kb/s\n  Stream #0:0: Audio: pcm_s16le ([1][0][0][0] / 0x0001), 44100 Hz, 1 channels, s16, 705 kb/s\n"
            + "Output #0, null, to 'pipe:':\n  Stream #0:0: Audio: pcm_s16le ([1][0][0][0] / 0x0001), 44100 Hz, 1 channels, s16, 705 kb/s\n", [])).Should().Match<FilmFacts>(facts =>
            facts.Seconds == 15.04 && facts.Sounds.SequenceEqual(new[] { new FilmSound("pcm_s16le", 44100, 1) }), "what the run writes is listed as well");
        FilmFacts.UnreadableFormat("KB2n"u8).Should().Be("Bink 2");
        FilmFacts.UnreadableFormat("CRID"u8).Should().Be("CRI USM");
        FilmFacts.UnreadableFormat("BIKi"u8).Should().BeNull();
    }

    [Fact]
    public void A_slow_film_of_whole_frames_is_not_taken_for_a_fractional_one() =>
        FilmFacts.Read(Kept["mpeg4.avi"] with { Log = Kept["mpeg4.avi"].Log.Replace("25 tbr", "5 tbr", StringComparison.Ordinal) })!.HasFractionalRate.Should().BeFalse();

    [Fact]
    public void Pictures_that_are_never_shown_are_no_frames() =>
        // VP8's hidden picture lies a tick after the one before it.
        FrameList.Read(["#tb 0: 1/1000", "0, 0, 0, 33, 10, a", "0, 1, 1, 0, 90, b", "0, 33, 33, 33, 10, c", "0, 67, 67, 33, 10, d"]).Times.Should().Equal(0, 0.033, 0.067);

    [Fact]
    public void A_film_that_leaves_out_when_its_frames_show_is_named_and_refused_not_taken_for_damaged()
    {
        // As the module lists VC-1.
        var frames = Regex.Replace(Encoding.UTF8.GetString(Kept["wmv2.wmv"].Output).Replace("wmv2", "vc1", StringComparison.Ordinal), @"^(0, +\d+), +\d+", "$1, -9223372036854775808", RegexOptions.Multiline);

        var facts = FilmFacts.Read(Kept["wmv2.wmv"] with { Output = Encoding.UTF8.GetBytes(frames) })!;

        (facts.CodecName, facts.Frames.Times.Count, FilmArguments.CanWrite(facts)).Should().Be(("VC-1", 8, false));
    }

    [Fact]
    public async Task Questions_about_several_films_share_one_start_of_the_module_and_leave_nothing_behind()
    {
        using var workspace = new Workspace();
        var films = new[] { workspace.Game("intro.mp4", "INTRO"), workspace.Game("ending.webm", "ENDING") };
        var module = workspace.Author("ffmpeg.wasm", FakeModuleRunner.Module);
        var runner = new FakeModuleRunner
        {
            OnRun = FakeFfmpeg.Write,
            OnJob = (job, _) => Task.FromResult<StepProblem?>(job.Inputs[0].ModulePath == "/in/video.webm" ? StepProblem.SandboxMissing : null),
        };
        var work = Path.Combine(workspace.Root, "work");

        var answers = await new FilmRuns(runner, (id, _) => Task.FromResult(id == "ffmpeg" ? module : ""), work)
            .RunAsync([.. films.Select(FilmFacts.RunFor)], TestContext.Current.CancellationToken);

        answers.Select(answer => (answer.Problem, answer.Log)).Should().Equal((null, "the module's log"), (StepProblem.SandboxMissing, "the module's log"));
        FrameList.Read(Encoding.UTF8.GetString(answers[0].Output).Split('\n')).Times.Should().HaveCount(200);
        runner.Works.Should().ContainSingle();
        Directory.EnumerateFileSystemEntries(work).Should().BeEmpty();
    }
}
