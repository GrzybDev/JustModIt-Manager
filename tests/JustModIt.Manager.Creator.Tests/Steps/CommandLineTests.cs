using JustModIt.Manager.Creator.Steps;

namespace JustModIt.Manager.Creator.Tests.Steps;

public sealed class CommandLineTests
{
    [Theory]
    [InlineData("-vf  scale=-2:1080\t-c copy\r\n{out:video}", "-vf", "scale=-2:1080", "-c", "copy", "{out:video}")]
    [InlineData("-i {in:video} \\\n  -map 0 \\\r\n  -c copy", "-i", "{in:video}", "-map", "0", "-c", "copy")]
    [InlineData("""-vf "subtitles=a b.srt:force_style='FontName=Ember Sans'" """, "-vf", "subtitles=a b.srt:force_style='FontName=Ember Sans'")]
    [InlineData("""'one two' it's say="\"hi\" there" C:\in ""  """, "one two", "it's", "say=\"hi\" there", @"C:\in", "")]
    [InlineData("--name \"never closed", "--name", "never closed")]
    public void A_pasted_command_is_read_as_a_terminal_would(string text, params string[] arguments) =>
        CommandLine.Parse(text).Should().Equal(arguments);

    [Theory]
    [InlineData("ffmpeg -y {out:video}")]
    [InlineData("FFmpeg.exe -y {out:video}")]
    [InlineData(@"C:\tools\ffmpeg.exe -y {out:video}")]
    [InlineData("/usr/bin/ffmpeg -y {out:video}")]
    [InlineData("-y {out:video}")]
    public void The_program_s_name_before_a_pasted_command_is_no_argument(string text) =>
        CommandLine.Parse(text, "ffmpeg").Should().Equal("-y", "{out:video}");

    [Fact]
    public void Arguments_written_as_a_text_are_read_back_as_they_were()
    {
        string[] arguments = ["-vf", "", "a b", "a\"b", "a\\\"b c", "'quoted'", "it's", @"C:\fonts\", @"a folder\\", "\"\\", "\\\"", "line\nend", "force_style='FontName=Ember Sans'"];

        CommandLine.Parse(CommandLine.Format(arguments)).Should().Equal(arguments);
    }
}
