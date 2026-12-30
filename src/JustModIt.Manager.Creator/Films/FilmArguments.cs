using System.Globalization;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Creator.Films;

/// <summary>
/// FFmpeg's arguments for what the creator does to a film. The film keeps its format, since the game expects what it had. The
/// variables are <c>in:video</c>, <c>out:video</c>, <c>pkg:subtitles</c> and <c>pkg:fonts</c>.
/// </summary>
public static class FilmArguments
{
    /// <summary>The name of a film's subtitles among the author's files.</summary>
    internal const string SubtitlesName = "subtitles";

    private const string DrawsSubtitles = $"subtitles={{pkg:{SubtitlesName}}}";
    private const string OnePiece = "trim=start={segment:start}:end={segment:end},";
    private const string FromItsStart = ",setpts=PTS-{segment:start}/TB";

    /// <summary>What stands in front of every list, which a page does not show.</summary>
    public static readonly ValueList<string> Common = ["-hide_banner", "-nostats", "-loglevel", "warning", "-y"];

    /// <summary>The run an author who writes the arguments starts from.</summary>
    public static readonly ValueList<StepRun> Plain = [Run(["-i", "{in:video}", "{out:video}"])];

    /// <summary>Whether a film's picture can be written in the codec it has, or in the one that took its place.</summary>
    /// <param name="film">The film.</param>
    public static bool CanWrite(FilmFacts film) => PictureEncoder(film) is not null;

    /// <summary>The filter that draws subtitles into the picture.</summary>
    /// <param name="font">The family of the font for subtitles that name none, <c>.srt</c> and <c>.vtt</c>; null for the others.</param>
    /// <param name="fontSize">That font's size.</param>
    /// <param name="codePage">The code page of a file that is not in Unicode; null for one that is.</param>
    public static string Subtitles(string? font = null, int fontSize = 18, int? codePage = null)
    {
        var filter = DrawsSubtitles + ":fontsdir={pkg:fonts}";
        if (font is not null)
        {
            // Read twice: as one option of the filter, then as a quoted text within the list of filters.
            var option = font.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(":", "\\:", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
            filter += $":force_style='FontName={option.Replace("'", "'\\''", StringComparison.Ordinal)},FontSize={fontSize.ToString(CultureInfo.InvariantCulture)}'";
        }

        return codePage is { } page ? $"{filter}:charenc=CP{page.ToString(CultureInfo.InvariantCulture)}" : filter;
    }

    /// <summary>The runs that change a film's picture, in pieces side by side where its format keeps every frame's time.</summary>
    /// <param name="film">A film that <see cref="CanWrite"/> allows.</param>
    /// <param name="path">The film's path, whose extension the result keeps.</param>
    /// <param name="filter">What changes the picture.</param>
    /// <param name="isWhole">Makes the film in one piece all the same, for one that loses frames when it is cut.</param>
    public static ValueList<StepRun> Picture(FilmFacts film, string path, string filter, bool isWhole = false)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var encoder = PictureEncoder(film)!;
        if (isWhole || TimesOf(extension) is not { } times)
        {
            return [InOnePiece(extension, TracksOf(film.IsSoundFirst, "0:v:0", "0:a?"), filter, [.. encoder, .. TimesOf(extension) ?? []])];
        }

        // A whole number of frames of every usual rate, which formats that count frames instead of keeping times need.
        var length = film.HasFractionalRate ? 10.01m : 10m;
        return
        [
            // FFmpeg looks for the start by the times frames are decoded at, and some films show theirs later, so it starts early.
            Run(["-seek_timestamp", "1", "-ss", "{segment:seek}", "-copyts", "-start_at_zero", "-i", "{in:video}", "-map", "0:v:0",
                "-vf", OnePiece + filter + FromItsStart,
                .. encoder, .. times, .. FormatOf(extension), "{tmp}/{segment:index}" + extension], new StepSegments((int)((decimal)film.Frames.Times[^1] / length) + 1, length)),
            Run([.. OffsetOf(film.Frames.Times[0]), "-f", "concat", "-safe", "0", "-i", "{pkg:parts}", "-i", "{in:video}",
                .. TracksOf(film.IsSoundFirst, "0:v", "1:a?"), "-map", "1:s?", "-map_metadata", "1", "-map_chapters", "1", "-disposition:v", "default", "-c", "copy", .. Container(extension), "{out:video}"]),
        ];
    }

    /// <summary>The runs that <see cref="Picture"/> gave with other subtitles, so a film need not be read again for them.</summary>
    /// <param name="runs">The runs.</param>
    /// <param name="filter">What <see cref="Subtitles"/> gives now.</param>
    public static ValueList<StepRun> WithSubtitles(ValueList<StepRun> runs, string filter) => SubtitlesOf(runs) is not { } drawn ? runs
        : [.. runs.Select(run => run with { Arguments = [.. run.Arguments.Select(argument => argument.Replace(drawn, filter, StringComparison.Ordinal))] })];

    /// <summary>The filter that draws the author's subtitles in a film's runs.</summary>
    /// <param name="runs">The runs, also of arguments the author wrote.</param>
    /// <returns>Null for runs that draw none.</returns>
    internal static string? SubtitlesOf(ValueList<StepRun> runs)
    {
        var filter = runs.SelectMany(run => run.Arguments).FirstOrDefault(argument => argument.Contains(DrawsSubtitles, StringComparison.Ordinal));
        return filter?[filter.IndexOf(DrawsSubtitles, StringComparison.Ordinal)..^(filter.EndsWith(FromItsStart, StringComparison.Ordinal) ? FromItsStart.Length : 0)];
    }

    /// <summary>The runs that <see cref="Picture"/> gave as one that makes the film in one piece; <see cref="Plain"/> for runs that a later app cut otherwise.</summary>
    /// <param name="runs">The runs.</param>
    /// <param name="path">The film's path.</param>
    public static ValueList<StepRun> Whole(ValueList<StepRun> runs, string path)
    {
        if (runs is not [{ Segments: not null, Arguments: var cut }, { Arguments: var join }])
        {
            return runs;
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var filter = cut.Items.IndexOf("-vf") + 1;
        if (filter == 0 || filter + FormatOf(extension).Count + 1 >= cut.Count
            || !cut[filter].StartsWith(OnePiece, StringComparison.Ordinal) || !cut[filter].EndsWith(FromItsStart, StringComparison.Ordinal))
        {
            return Plain;
        }

        var isSoundFirst = join.Items.IndexOf("1:a?") < join.Items.IndexOf("0:v");
        return [InOnePiece(extension, TracksOf(isSoundFirst, "0:v:0", "0:a?"), cut[filter][OnePiece.Length..^FromItsStart.Length], cut.Items[(filter + 1)..^(1 + FormatOf(extension).Count)])];
    }

    /// <summary>The processor time that changing a film's picture takes about, as measured for each codec.</summary>
    /// <param name="film">The film.</param>
    public static double CpuSeconds(FilmFacts film) => film.Frames.Times.Count * (double)film.Frames.Width * film.Frames.Height * film.Frames.Codec switch
    {
        "vp8" => 80e-9,
        "theora" => 74e-9,
        "vp9" => 50e-9,
        "h264" => 43e-9,
        _ => 20e-9,
    };

    /// <summary>A run of arguments the author wrote.</summary>
    /// <param name="arguments">The arguments, without the program's name.</param>
    /// <param name="segments">The pieces the run makes; null for one.</param>
    public static StepRun Run(IEnumerable<string> arguments, StepSegments? segments = null) => new(ModuleCatalogue.Ffmpeg, [.. Common, .. arguments], segments);

    private static StepRun InOnePiece(string extension, IEnumerable<string> tracks, string filter, IEnumerable<string> encoder) =>
        Run(["-i", "{in:video}", .. tracks, "-map", "0:s?", "-vf", filter, .. encoder, "-c:a", "copy", "-c:s", "copy", .. Container(extension), "{out:video}"]);

    // The film's own codec, with settings that keep its look. WMV 7 has no encoder, and what plays it plays WMV 8.
    private static IReadOnlyList<string>? PictureEncoder(FilmFacts film) => film.Frames.Codec switch
    {
        "h264" => ["-c:v", "libx264", "-preset", "veryfast", "-crf", "18", .. H264Of(film)],
        "vp8" => ["-c:v", "libvpx", "-crf", "10", "-b:v", "8M", "-deadline", "good", "-cpu-used", "4"],
        "vp9" => ["-c:v", "libvpx-vp9", "-crf", "28", "-b:v", "0", "-deadline", "realtime", "-cpu-used", "7"],
        "theora" => ["-c:v", "libtheora", "-q:v", "8"],
        "wmv1" or "wmv2" => ["-c:v", "wmv2", "-q:v", "3"],
        "mpeg4" or "mpeg1video" or "mpeg2video" or "mjpeg" => ["-c:v", film.Frames.Codec, "-q:v", "3"],
        _ => null,
    };

    // What plays the original may give no more than it asks for: AVI, for one, cannot say when a frame shows that is stored out of order.
    private static IReadOnlyList<string> H264Of(FilmFacts film) =>
    [
        .. film.Profile switch
        {
            "Baseline" or "Constrained Baseline" => ["-profile:v", "baseline"],
            "Main" => ["-profile:v", "main"],
            "High" => ["-profile:v", "high"],
            _ => Array.Empty<string>(),
        },
        .. film.Frames.ReorderDepth switch { 0 => ["-bf", "0"], 1 => ["-b-pyramid", "none"], _ => Array.Empty<string>() },
    ];

    // In the original's order, by which a player may know them.
    private static IReadOnlyList<string> TracksOf(bool isSoundFirst, string picture, string sound) =>
        isSoundFirst ? ["-map", sound, "-map", picture] : ["-map", picture, "-map", sound];

    // How a piece keeps every frame's exact time; null for formats that lose some when they are cut.
    private static IReadOnlyList<string>? TimesOf(string extension) => extension switch
    {
        // MP4 rounds a piece's start to a millisecond otherwise.
        ".mp4" or ".m4v" or ".mov" => ["-enc_time_base", "-1", "-fps_mode", "passthrough", "-movie_timescale", "90000"],
        ".mkv" or ".webm" or ".emov" or ".wmv" => ["-enc_time_base", "-1", "-fps_mode", "passthrough"],
        ".avi" or ".ogv" => ["-fps_mode", "cfr"],
        _ => null,
    };

    // FFmpeg would move a picture that comes later than the sound to the start.
    private static IReadOnlyList<string> OffsetOf(double first) => first > 0.0005 ? ["-itsoffset", Seconds(first)] : [];

    private static IReadOnlyList<string> Container(string extension) =>
        [.. extension is ".mp4" or ".m4v" or ".mov" ? ["-movie_timescale", "90000", "-movflags", "+faststart"] : Array.Empty<string>(), .. FormatOf(extension)];

    // The module does not know this name of MP4, nor the one that some games give WebM.
    private static IReadOnlyList<string> FormatOf(string extension) => extension switch
    {
        ".m4v" => ["-f", "mp4"],
        ".emov" => ["-f", "webm"],
        _ => [],
    };

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
