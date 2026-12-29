using System.Globalization;
using JustModIt.Manager.Core.Collections;

namespace JustModIt.Manager.Creator.Films;

/// <summary>The frames of a film as FFmpeg lists them without decoding it.</summary>
/// <param name="Times">When each frame shows, in seconds from the film's start, in order.</param>
public sealed record FrameList(ValueList<double> Times)
{
    // VP8 keeps frames that are never shown as packets of their own, a tick away from the next one.
    private const double ShortestFrame = 0.002;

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
        var tick = 0d;
        List<double> packets = [];
        foreach (var line in lines)
        {
            // #tb 0: 1/24000
            if (line.StartsWith("#tb 0: ", StringComparison.Ordinal) && line[7..].Split('/') is [var numerator, var denominator])
            {
                tick = double.Parse(numerator, CultureInfo.InvariantCulture) / double.Parse(denominator, CultureInfo.InvariantCulture);
            }
            // 0, dts, pts, duration, size, hash
            else if (!line.StartsWith('#') && line.Split(',') is [_, _, var time, ..] && long.TryParse(time, CultureInfo.InvariantCulture, out var ticks))
            {
                packets.Add(ticks * tick);
            }
        }

        packets.Sort();
        return new FrameList([.. packets.Where((time, index) => index == 0 || time - packets[index - 1] >= ShortestFrame)]);
    }
}
