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
        return new FilmFacts(frames, SecondsOf(result.Log) ?? frames.Times[^1],
            // The log rounds a rate to two decimals.
            rate != Math.Round(rate) && Math.Abs((Math.Round(rate) / 1.001) - rate) < 0.01,
            SoundsOf(result.Log))
        {
            Profile = ProfileName().Match(result.Log) is { Success: true } named ? named.Groups[1].Value : null,
            IsSoundFirst = ListsSoundFirst(result.Log),
        };
    }

    /// <summary>The run that tells only the length and the sound tracks of a film or a recording, from its head, however large it is.</summary>
    /// <param name="file">The file's full path.</param>
    public static FilmRun SoundRunFor(string file)
    {
        var path = "/in/file" + Path.GetExtension(file);
        return new FilmRun([new(path, file)], ["-hide_banner", "-i", path, "-map", "0:v?", "-map", "0:a?", "-t", "0", "-c", "copy", "-f", "null", "-"]);
    }

    /// <summary>Reads what the run told, which names no frames.</summary>
    /// <param name="result">What came of <see cref="SoundRunFor"/>.</param>
    /// <returns>Null for a file that is neither a film nor a recording.</returns>
    public static FilmFacts? ReadSounds(FilmRunResult result) =>
        result.Problem is null ? new FilmFacts(new FrameList("", 0, 0, []), SecondsOf(result.Log) ?? 0, HasFractionalRate: false, SoundsOf(result.Log)) { IsSoundFirst = ListsSoundFirst(result.Log) } : null;

    private static bool ListsSoundFirst(string log) =>
        log.IndexOf(": Audio: ", StringComparison.Ordinal) is >= 0 and var sound && sound < log.IndexOf(": Video: ", StringComparison.Ordinal);

    private static double? SecondsOf(string log) =>
        Duration().Match(log) is { Success: true } length ? TimeSpan.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture).TotalSeconds : null;

    /// <summary>The sound tracks of a film or a recording.</summary>
    /// <param name="log">What FFmpeg said of the file.</param>
    internal static ValueList<FilmSound> SoundsOf(string log) =>
    [
        // What a run writes is listed after what it reads, a copied track once more.
        .. Sound().Matches(log.Split("\nOutput #0")[0]).Select(sound => new FilmSound(sound.Groups[1].Value, int.Parse(sound.Groups[2].Value, CultureInfo.InvariantCulture),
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
