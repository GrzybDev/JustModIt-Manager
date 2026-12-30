using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using JustModIt.Manager.Core.Collections;

namespace JustModIt.Manager.Creator.Films;

/// <summary>What the creator reads of a subtitle file by itself.</summary>
/// <param name="CodePage">The code page FFmpeg has to be told, that of the language's old Windows files; null for a file in Unicode.</param>
/// <param name="Lines">When each subtitle shows, in seconds, in the film's order; empty for a file that is none of subtitles.</param>
public sealed partial record SubtitleFile(int? CodePage, ValueList<(double Start, double End)> Lines)
{
    /// <summary>The largest file that is read.</summary>
    internal const long MaxSize = 64 << 20;

    /// <summary>How long a film has to be for all of them to show, in seconds.</summary>
    public double Length => Lines.Select(line => line.End).DefaultIfEmpty(1).Max();

    /// <summary>Whether a file's subtitles carry no look of their own, so they need a font and a size.</summary>
    /// <param name="path">The file's path.</param>
    public static bool IsPlain(string path) => Path.GetExtension(path).ToLowerInvariant() is ".srt" or ".vtt";

    /// <summary>Reads a subtitle file.</summary>
    /// <param name="content">The file.</param>
    /// <param name="language">The language of the app's translations as a BCP 47 tag; empty for none.</param>
    public static SubtitleFile Read(byte[] content, string language)
    {
        // The times are written alike in every encoding of one byte a letter.
        using var reader = new StreamReader(new MemoryStream(content), Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
        return new SubtitleFile(CodePageOf(content, language),
            [.. Line().Matches(reader.ReadToEnd()).Select(line => (Start: Seconds(line.Groups[1].Value), End: Seconds(line.Groups[2].Value))).Where(line => line.End > line.Start).Distinct().Order()]);
    }

    private static int? CodePageOf(ReadOnlySpan<byte> content, string language) =>
        Utf8.IsValid(content) || content.StartsWith(Encoding.Unicode.Preamble) || content.StartsWith(Encoding.BigEndianUnicode.Preamble) ? null
        : language.Length > 0 ? CultureInfo.GetCultureInfo(language).TextInfo.ANSICodePage : 1252;

    private static double Seconds(string time) =>
        time.Replace(',', '.').Split(':').Aggregate(0d, (sum, part) => (60 * sum) + double.Parse(part, CultureInfo.InvariantCulture));

    // 00:00:01,500 --> 00:00:03,000 of .srt and .vtt, or Dialogue: 0,0:00:01.50,0:00:03.00, of .ass.
    [GeneratedRegex(@"^(?:Dialogue:[^,\r\n]*,)?\s*((?:\d+:)?\d+:\d+[.,]\d+)\s*(?:,|-->)\s*((?:\d+:)?\d+:\d+[.,]\d+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Line();
}
