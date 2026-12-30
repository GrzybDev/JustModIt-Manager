using System.Collections.Concurrent;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Core.Library;
using JustModIt.Manager.Core.Platform;
using JustModIt.Manager.Creator.Planning;

namespace JustModIt.Manager.Creator.Films;

/// <summary>What is known of a film.</summary>
/// <param name="Facts">What FFmpeg says of it; null for a file it cannot read.</param>
/// <param name="Unreadable">The format of a film that FFmpeg cannot read at all; null for a damaged one, too.</param>
public sealed record FilmReading(FilmFacts? Facts, string? Unreadable = null);

/// <summary>What is known of the films and the subtitles the author works on, each file read once until it changes.</summary>
/// <param name="runs">Asks FFmpeg.</param>
/// <param name="access">Reads from drives that may not answer.</param>
/// <param name="fileSystem">Reads the files.</param>
/// <param name="language">The language of the app's translations as a BCP 47 tag; empty for none.</param>
public sealed class FilmReader(FilmRuns runs, LibraryAccess access, IFileSystem fileSystem, string language)
{
    private readonly ConcurrentDictionary<FileReference, FilmReading> _films = new();
    private readonly ConcurrentDictionary<FileReference, SubtitleFile> _subtitles = new();
    private readonly ConcurrentDictionary<FileReference, bool> _closed = new();

    /// <summary>What is known of a film.</summary>
    /// <param name="film">The film.</param>
    /// <returns>Null for one still to be read.</returns>
    public FilmReading? FilmOf(FileReference film) => _films.GetValueOrDefault(film);

    /// <summary>What is known of a subtitle file.</summary>
    /// <param name="file">The file.</param>
    /// <returns>Null for one still to be read.</returns>
    public SubtitleFile? SubtitlesOf(FileReference file) => _subtitles.GetValueOrDefault(file);

    /// <summary>Whether a film or a subtitle file could not be opened, e.g. as another program holds it.</summary>
    /// <param name="file">The file.</param>
    public bool IsClosed(FileReference file) => _closed.ContainsKey(file);

    /// <summary>Lets the files that could not be opened be tried again.</summary>
    public void TryAgain() => _closed.Clear();

    /// <summary>Reads subtitle files; one that cannot be opened is <see cref="IsClosed"/>.</summary>
    /// <param name="files">At least one.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <exception cref="TimeoutException">The drive did not answer.</exception>
    public Task ReadSubtitlesAsync(IReadOnlyList<FileReference> files, CancellationToken cancellationToken) => access.ReadAsync(files[0].FullPath, async token =>
    {
        foreach (var file in files)
        {
            try
            {
                _subtitles[file] = SubtitleFile.Read(await fileSystem.ReadAllBytesAsync(file.FullPath, SubtitleFile.MaxSize, token).ConfigureAwait(false), language);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _closed[file] = true;
            }
        }

        return true;
    }, cancellationToken);

    /// <summary>Asks FFmpeg about films behind one start of the module; one that cannot be opened is <see cref="IsClosed"/>.</summary>
    /// <param name="films">At least one, read a few at a time in this order.</param>
    /// <param name="answered">Called on any thread after each answer.</param>
    /// <param name="cancellationToken">Ends FFmpeg at once.</param>
    /// <returns>Why FFmpeg could not run at all; null when it did.</returns>
    /// <exception cref="TimeoutException">The drive did not answer.</exception>
    public async Task<StepProblem?> AskAsync(IReadOnlyList<FileReference> films, Action answered, CancellationToken cancellationToken)
    {
        await access.ReadAsync(films[0].FullPath, token =>
        {
            foreach (var film in films.TakeWhile(_ => !token.IsCancellationRequested))
            {
                TellUnreadable(film);
            }

            return Task.FromResult(true);
        }, cancellationToken).ConfigureAwait(false);
        List<FileReference> questions = [.. films.Where(film => !_films.ContainsKey(film) && !IsClosed(film))];
        if (questions.Count == 0)
        {
            return null;
        }

        StepProblem? problem = null;
        await runs.RunAsync([.. questions.Select(film => FilmFacts.RunFor(film.FullPath))], (index, answer) =>
        {
            // Only a module that ended with an error tells something of the file.
            if (answer.Problem is null or StepProblem.ModuleFailed)
            {
                _films[questions[index]] = new FilmReading(FilmFacts.Read(answer));
            }
            else
            {
                problem = answer.Problem;
            }

            answered();
        }, cancellationToken).ConfigureAwait(false);
        return problem;
    }

    private void TellUnreadable(FileReference film)
    {
        var start = new byte[4];
        try
        {
            using var file = fileSystem.OpenRead(film.FullPath, FileShare.ReadWrite | FileShare.Delete);
            if (FilmFacts.UnreadableFormat(start.AsSpan(0, file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false))) is { } format)
            {
                _films[film] = new FilmReading(null, format);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _closed[film] = true;
        }
    }
}
