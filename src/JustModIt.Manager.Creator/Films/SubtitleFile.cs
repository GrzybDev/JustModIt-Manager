using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace JustModIt.Manager.Creator.Films;

/// <summary>What the creator reads of a subtitle file by itself.</summary>
/// <param name="CodePage">The code page FFmpeg has to be told, that of the language's old Windows files; null for a file in Unicode.</param>
public sealed record SubtitleFile(int? CodePage)
{
    /// <summary>The largest file that is read.</summary>
    internal const long MaxSize = 64 << 20;

    /// <summary>Reads a subtitle file.</summary>
    /// <param name="content">The file.</param>
    /// <param name="language">The language of the app's translations as a BCP 47 tag; empty for none.</param>
    public static SubtitleFile Read(byte[] content, string language) => new(CodePageOf(content, language));

    private static int? CodePageOf(ReadOnlySpan<byte> content, string language) =>
        Utf8.IsValid(content) || content.StartsWith(Encoding.Unicode.Preamble) || content.StartsWith(Encoding.BigEndianUnicode.Preamble) ? null
        : language.Length > 0 ? CultureInfo.GetCultureInfo(language).TextInfo.ANSICodePage : 1252;
}
