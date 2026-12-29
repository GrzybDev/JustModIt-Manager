using System.Globalization;
using System.Text.RegularExpressions;
using JustModIt.Manager.Core.Collections;

namespace JustModIt.Manager.Creator.Films;

/// <summary>What FFmpeg says of a film without decoding it.</summary>
/// <param name="Frames">The picture's codec, size and frames.</param>
/// <param name="Seconds">How long the film is.</param>
/// <param name="HasFractionalRate">The film shows 23.976, 29.97 or 59.94 frames a second, or another whole number divided by 1.001.</param>
/// <param name="Sounds">The film's sound tracks.</param>
public sealed partial record FilmFacts(FrameList Frames, double Seconds, bool HasFractionalRate, ValueList<FilmSound> Sounds)
{
    /// <summary>What a player has to know of the picture's codec, as FFmpeg names it, e.g. <c>Main</c>; null where it names nothing.</summary>
    public string? Profile { get; init; }

    /// <summary>Whether the file holds its sound before the picture.</summary>
    public bool IsSoundFirst { get; init; }

    /// <summary>What people call the picture's codec.</summary>
    public string CodecName => Frames.Codec switch
    {
        "binkvideo" => "Bink",
        "smackvideo" => "Smacker",
        "vc1" => "VC-1",
        var codec => codec.ToUpperInvariant(),
    };

    /// <summary>The format of a film that FFmpeg cannot even read, told by the file's first bytes.</summary>
    /// <param name="start">The file's first four bytes.</param>
    /// <returns>Null for any other file, which FFmpeg has to be asked about.</returns>
    public static string? UnreadableFormat(ReadOnlySpan<byte> start) =>
        start.StartsWith("KB2"u8) ? "Bink 2" : start.StartsWith("CRID"u8) ? "CRI USM" : null;

    /// <summary>The run that tells the facts of a film, a fraction of a second for a small one.</summary>
    /// <param name="film">The film's full path.</param>
    public static FilmRun RunFor(string film)
    {
        var path = "/in/video" + Path.GetExtension(film);
        return new FilmRun([new(path, film)], FrameList.Arguments(path, FilmRun.OutputPath));
    }

    /// <summary>Reads what the run told.</summary>
    /// <param name="result">What came of <see cref="RunFor"/>.</param>
    /// <returns>Null for a file that is no film or is damaged.</returns>
    public static FilmFacts? Read(FilmRunResult result)
    {
        if (result.Problem is not null || FrameList.Read(result.OutputLines) is not { Times.Count: > 0 } frames)
        {
            return null;
        }

        var rate = Rate().Match(result.Log) is { Success: true } shown ? double.Parse(shown.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var length = Duration().Match(result.Log);
        return new FilmFacts(frames,
            length.Success ? TimeSpan.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture).TotalSeconds : frames.Times[^1],
            // The log rounds a rate to two decimals.
            rate != Math.Round(rate) && Math.Abs((Math.Round(rate) / 1.001) - rate) < 0.01,
            SoundsOf(result.Log))
        {
            Profile = ProfileName().Match(result.Log) is { Success: true } named ? named.Groups[1].Value : null,
            IsSoundFirst = result.Log.IndexOf(": Audio: ", StringComparison.Ordinal) is >= 0 and var sound && sound < result.Log.IndexOf(": Video: ", StringComparison.Ordinal),
        };
    }

    /// <summary>The sound tracks of a film or a recording, which FFmpeg lists also when it finds no picture.</summary>
    /// <param name="log">What came of <see cref="RunFor"/>.</param>
    public static ValueList<FilmSound> SoundsOf(string log) =>
    [
        .. Sound().Matches(log).Select(sound => new FilmSound(sound.Groups[1].Value, int.Parse(sound.Groups[2].Value, CultureInfo.InvariantCulture),
            ChannelsOf(sound.Groups[3].Value))),
    ];

    // By FFmpeg's names of layouts, e.g. stereo, 5.1(side) or 3 channels.
    private static int ChannelsOf(string layout) => layout switch
    {
        "mono" => 1,
        "stereo" => 2,
        _ => layout.TakeWhile(letter => char.IsAsciiDigit(letter) || letter == '.').Where(char.IsAsciiDigit).Sum(digit => digit - '0') is > 0 and var channels ? channels : 2,
    };

    [GeneratedRegex(@"^  Duration: (\d+:\d+:\d+\.\d+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Duration();

    [GeneratedRegex(@"^  Stream #0:\d+.*: Video: .* (\d+(?:\.\d+)?) tbr", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Rate();

    // The tag of a codec stands in brackets too, with a slash.
    [GeneratedRegex(@"^  Stream #0:\d+.*: Video: \w+ \(([^)/]+)\)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ProfileName();

    [GeneratedRegex(@"^  Stream #0:\d+.*: Audio: (\w+).*?, (\d+) Hz, ([^,]+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Sound();
}

/// <summary>A sound track of a film, or a recording for one.</summary>
/// <param name="Codec">Its codec as FFmpeg names it, e.g. <c>aac</c>.</param>
/// <param name="SampleRate">Samples a second.</param>
/// <param name="Channels">How many channels it has.</param>
public sealed record FilmSound(string Codec, int SampleRate, int Channels);
