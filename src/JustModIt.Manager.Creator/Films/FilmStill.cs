using System.Globalization;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Creator.Planning;

namespace JustModIt.Manager.Creator.Films;

/// <summary>A picture of a film with its subtitles.</summary>
/// <param name="Film">The film's item of a plan, which gives the files as the step takes them.</param>
/// <param name="Original">The film itself.</param>
/// <param name="Filter">What <see cref="FilmArguments.Subtitles"/> gives.</param>
/// <param name="Time">Which picture, in seconds from the film's start.</param>
public sealed record FilmStill(PlannedItem Film, FileReference Original, string Filter, double Time)
{
    /// <summary>The run that draws it as a PNG, which reads the film only from the last whole picture before it.</summary>
    internal FilmRun Run()
    {
        var time = Time.ToString("0.###", CultureInfo.InvariantCulture);
        var film = "/in/video" + Path.GetExtension(Original.FullPath);
        return FilmRun.Over(Film, ["-ss", time, "-i", film, "-frames:v", "1", "-update", "1", "-vf", $"setpts=PTS+{time}/TB,{Filter},scale=840:-2", "-c:v", "png", "-f", "image2", FilmRun.OutputPath],
            new ModuleInput(film, Original.FullPath));
    }
}
