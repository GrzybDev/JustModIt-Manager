using System.Collections.Concurrent;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Creator.Planning;

namespace JustModIt.Manager.Creator.Films;

/// <summary>What is known of a film.</summary>
/// <param name="Facts">What FFmpeg says of it; null for a file it cannot read.</param>
public sealed record FilmReading(FilmFacts? Facts);

/// <summary>What is known of the films and the subtitles the author works on, each file read once until it changes.</summary>
/// <param name="runs">Asks FFmpeg.</param>
/// <param name="access">Reads from drives that may not answer.</param>
/// <param name="fileSystem">Reads the files.</param>
/// <param name="language">The language of the app's translations as a BCP 47 tag; empty for none.</param>
public sealed class FilmReader(FilmRuns runs, LibraryAccess access, IFileSystem fileSystem, string language)
{
    private readonly ConcurrentDictionary<FileReference, FilmReading> _films = new();
    private readonly ConcurrentDictionary<FileReference, SubtitleFile> _subtitles = new();

    /// <summary>What is known of a film.</summary>
    /// <param name="film">The film.</param>
    /// <returns>Null for one still to be read.</returns>
    public FilmReading? FilmOf(FileReference film) => _films.GetValueOrDefault(film);

    /// <summary>What is known of a subtitle file.</summary>
    /// <param name="file">The file.</param>
    /// <returns>Null for one still to be read.</returns>
    public SubtitleFile? SubtitlesOf(FileReference file) => _subtitles.GetValueOrDefault(file);

    /// <summary>Reads subtitle files.</summary>
    /// <param name="files">At least one.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <exception cref="TimeoutException">The drive did not answer.</exception>
    public Task ReadSubtitlesAsync(IReadOnlyList<FileReference> files, CancellationToken cancellationToken) => access.ReadAsync(files[0].FullPath, async token =>
    {
        foreach (var file in files)
        {
            _subtitles[file] = SubtitleFile.Read(await fileSystem.ReadAllBytesAsync(file.FullPath, SubtitleFile.MaxSize, token).ConfigureAwait(false), language);
        }

        return true;
    }, cancellationToken);

    /// <summary>Asks FFmpeg about films behind one start of the module.</summary>
    /// <param name="films">At least one, read a few at a time in this order.</param>
    /// <param name="answered">Called on any thread after each answer.</param>
    /// <param name="cancellationToken">Ends FFmpeg at once.</param>
    /// <returns>Why FFmpeg could not run at all; null when it did.</returns>
    public async Task<StepProblem?> AskAsync(IReadOnlyList<FileReference> films, Action answered, CancellationToken cancellationToken)
    {
        StepProblem? problem = null;
        await runs.RunAsync([.. films.Select(film => FilmFacts.RunFor(film.FullPath))], (index, answer) =>
        {
            // Only a module that ended with an error tells something of the file.
            if (answer.Problem is null or StepProblem.ModuleFailed)
            {
                _films[films[index]] = new FilmReading(FilmFacts.Read(answer));
            }
            else
            {
                problem = answer.Problem;
            }

            answered();
        }, cancellationToken).ConfigureAwait(false);
        return problem;
    }
}
