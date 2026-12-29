using System.Globalization;
using System.Text;
using JustModIt.Manager.Core.Packages;

namespace JustModIt.Manager.Creator.Steps;

/// <summary>The list of the pieces that a run of a custom step makes, which the creator writes for the run that joins them.</summary>
public static class StepParts
{
    /// <summary>The variable that names the list, which no file of a step takes.</summary>
    public const string Variable = StepItem.PayloadPrefix + Name;

    internal const string Name = "parts";

    internal const string FileName = "parts.txt";

    /// <summary>The list for FFmpeg's <c>concat</c>, which puts each piece where it belongs instead of after the last frame of the one before.</summary>
    /// <param name="item">The item whose run makes pieces, each run's last argument being its piece.</param>
    /// <returns>Null for an item without pieces.</returns>
    public static string? TextOf(StepItem item)
    {
        if (item.Runs.FirstOrDefault(run => run.Segments is not null) is not { Segments: { } segments } cut)
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var piece in StepArguments.Expand(cut.ToModuleRun(cut.Module), item.Files))
        {
            text.Append(CultureInfo.InvariantCulture, $"file {piece[^1]}\ninpoint 0\nduration {segments.Length:0.###}\n");
        }

        return text.ToString();
    }
}
