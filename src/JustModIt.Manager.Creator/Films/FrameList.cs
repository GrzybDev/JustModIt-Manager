using System.Globalization;
using JustModIt.Manager.Core.Collections;

namespace JustModIt.Manager.Creator.Films;

/// <summary>The frames of a film as FFmpeg lists them without decoding it.</summary>
/// <param name="Codec">The picture's codec as FFmpeg names it, e.g. <c>h264</c>.</param>
/// <param name="Width">The picture's width in pixels.</param>
/// <param name="Height">Its height.</param>
/// <param name="Times">When each frame shows, in seconds from the film's start, in order.</param>
public sealed record FrameList(string Codec, int Width, int Height, ValueList<double> Times)
{
    // VP8 keeps frames that are never shown as packets of their own, a tick away from the next one.
    private const double ShortestFrame = 0.002;

    // The most that H.264 allows.
    private const int LargestReorderDepth = 16;

    /// <summary>How many frames a player has to hold back, since they are stored before one that shows earlier; 0 for none.</summary>
    public int ReorderDepth { get; init; }

    /// <summary>The arguments that write the list of a film's frames.</summary>
    /// <param name="film">Where the module sees the film.</param>
    /// <param name="list">Where it writes the list.</param>
    /// <param name="isDecoded">
    /// Lists the pictures a player shows, decoded without care for how they look, instead of all that the file stores, among which
    /// may be frames that the film hides and empty ones.
    /// </param>
    internal static IReadOnlyList<string> Arguments(string film, string list, bool isDecoded = false) =>
    [
        "-hide_banner", "-nostats", "-y", "-copyts", "-start_at_zero", .. isDecoded ? new[] { "-skip_loop_filter", "all" } : [], "-i", film, "-map", "0:v:0",
        .. isDecoded ? new[] { "-vf", "scale=32:-2:flags=neighbor", "-enc_time_base", "-1", "-fps_mode", "passthrough" } : ["-c", "copy"], "-f", "framemd5", list,
    ];

    /// <summary>Reads a list that FFmpeg wrote.</summary>
    /// <param name="lines">The list's lines.</param>
    internal static FrameList Read(IEnumerable<string> lines)
    {
        var (codec, width, height, tick) = ("", 0, 0, 0d);
        List<double> packets = [];
        foreach (var line in lines)
        {
            switch (line.Split([' ', ',', '/'], StringSplitOptions.RemoveEmptyEntries))
            {
                case ["#tb", "0:", var numerator, var denominator]:
                    tick = double.Parse(numerator, CultureInfo.InvariantCulture) / double.Parse(denominator, CultureInfo.InvariantCulture);
                    break;
                case ["#codec_id", "0:", var name]:
                    codec = name;
                    break;
                case ["#dimensions", "0:", var size] when size.Split('x') is [var x, var y]:
                    (width, height) = (int.Parse(x, CultureInfo.InvariantCulture), int.Parse(y, CultureInfo.InvariantCulture));
                    break;
                // Stream, decoding time, time, duration, size, hash; the smallest number stands for a time that WMV files often leave out.
                case ["0", var decoded, var time, _, _, ..] when long.TryParse(time, CultureInfo.InvariantCulture, out var ticks):
                    packets.Add((ticks == long.MinValue ? long.Parse(decoded, CultureInfo.InvariantCulture) : ticks) * tick);
                    break;
            }
        }

        var depth = packets.Select((time, index) => packets.Take(Math.Max(0, index - LargestReorderDepth)..index).Count(before => before > time)).DefaultIfEmpty().Max();
        packets.Sort();
        return new FrameList(codec, width, height, [.. packets.Where((time, index) => index == 0 || time - packets[index - 1] >= ShortestFrame)]) { ReorderDepth = depth };
    }
}
