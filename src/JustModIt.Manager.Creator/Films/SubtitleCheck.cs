using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;
using JustModIt.Manager.Creator.Planning;

namespace JustModIt.Manager.Creator.Films;

/// <summary>What would keep subtitles, or a part of them, from showing, none of which stops FFmpeg.</summary>
/// <param name="IsSubtitles">The file is one of subtitles.</param>
/// <param name="IsReadable">Its text is in the encoding FFmpeg was told.</param>
/// <param name="MissingFonts">The fonts it needs that the folder with fonts lacks.</param>
/// <param name="MissingLetters">The characters that fonts it has lack.</param>
public sealed partial record SubtitleCheck(bool IsSubtitles, bool IsReadable, ValueList<string> MissingFonts, ValueList<(string Font, string Letters)> MissingLetters)
{
    /// <summary>All of the subtitles show, though perhaps without some characters.</summary>
    public bool ShowsAll => IsSubtitles && IsReadable && MissingFonts.Count == 0;

    /// <summary>
    /// The run that draws a whole subtitle file over an empty picture of a few pixels, which takes a fraction of a second for
    /// ten minutes, since no film is read.
    /// </summary>
    /// <param name="film">A film's item of a plan, which gives the files as the step takes them.</param>
    /// <param name="filter">What <see cref="FilmArguments.Subtitles"/> gives for them.</param>
    /// <param name="seconds">How long the film is.</param>
    public static FilmRun RunFor(PlannedItem film, string filter, double seconds)
    {
        var run = FilmArguments.Run(["-filter_complex", $"color=size=64x36:rate=5:duration={seconds.ToString("0.###", CultureInfo.InvariantCulture)},{filter}", "-f", "null", "-"]);
        return new FilmRun([.. film.Payloads.Select(file => new ModuleInput(file.ModulePath, file.File!.FullPath))],
            StepArguments.Expand(run.ToModuleRun(run.Module), film.ModulePaths)[0]);
    }

    /// <summary>Reads what the run told.</summary>
    /// <param name="result">What came of <see cref="RunFor"/>.</param>
    public static SubtitleCheck Read(FilmRunResult result)
    {
        // Glyph 0 is asked of a font that is not there.
        var missing = Glyph().Matches(result.Log).Select(match => (Font: match.Groups[2].Value, Letter: int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)))
            .Distinct().ToLookup(glyph => glyph.Letter == 0);
        return new SubtitleCheck(result.Problem is null, !result.Log.Contains("Invalid UTF-8", StringComparison.Ordinal), [.. missing[true].Select(glyph => glyph.Font)],
            [.. missing[false].GroupBy(glyph => glyph.Font).Select(font => (font.Key, string.Concat(font.Select(glyph => new Rune(glyph.Letter)))))]);
    }

    [GeneratedRegex(@"failed to find any fallback with glyph 0x([0-9A-F]+) for font: \((.+), \d+, \d+\)", RegexOptions.CultureInvariant)]
    private static partial Regex Glyph();
}
