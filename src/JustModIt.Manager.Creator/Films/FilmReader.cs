using System.Collections.Concurrent;
using JustModIt.Manager.Core.Collections;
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
    private readonly ConcurrentDictionary<(FileReference File, bool IsSound), FilmReading> _films = new();
    private readonly ConcurrentDictionary<FileReference, SubtitleFile> _subtitles = new();
    private readonly ConcurrentDictionary<(ValueList<PlannedStepFile> Files, string Filter), SubtitleCheck> _checks = new();
    private readonly ConcurrentDictionary<FileReference, bool> _closed = new();

    /// <summary>What is known of a film.</summary>
    /// <param name="film">The film, or a recording when only the sound matters.</param>
    /// <param name="isSound">Only its length and its sound matter.</param>
    /// <returns>Null for one still to be read.</returns>
    public FilmReading? FilmOf(FileReference film, bool isSound = false) => _films.GetValueOrDefault((film, isSound));

    /// <summary>What is known of a subtitle file.</summary>
    /// <param name="file">The file.</param>
    /// <returns>Null for one still to be read.</returns>
    public SubtitleFile? SubtitlesOf(FileReference file) => _subtitles.GetValueOrDefault(file);

    /// <summary>Whether a film or a subtitle file could not be opened, e.g. as another program holds it.</summary>
    /// <param name="file">The file.</param>
    public bool IsClosed(FileReference file) => _closed.ContainsKey(file);

    /// <summary>Lets the files that could not be opened be tried again.</summary>
    public void TryAgain() => _closed.Clear();

    /// <summary>What would keep a film's subtitles from showing.</summary>
    /// <param name="film">The film's item of a plan.</param>
    /// <param name="filter">What <see cref="FilmArguments.Subtitles"/> gives for them.</param>
    /// <returns>Null while they are still to be checked.</returns>
    public SubtitleCheck? CheckOf(PlannedItem film, string filter) => _checks.GetValueOrDefault((film.Payloads, filter));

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

    /// <summary>
    /// Asks FFmpeg about subtitles and films behind one start of the module, the subtitles first, since they take no time. A film that
    /// cannot be opened is <see cref="IsClosed"/>.
    /// </summary>
    /// <param name="subtitles">Films whose subtitles are to be checked, with the filter that draws them.</param>
    /// <param name="films">Films to read, a few at a time in this order.</param>
    /// <param name="isSound">Only their length and their sound matter, which their heads tell.</param>
    /// <param name="answered">Called on any thread after each answer.</param>
    /// <param name="cancellationToken">Ends FFmpeg at once.</param>
    /// <returns>Why FFmpeg could not run at all; null when it did.</returns>
    /// <exception cref="TimeoutException">The drive did not answer.</exception>
    public async Task<StepProblem?> AskAsync(IReadOnlyList<(PlannedItem Film, string Filter)> subtitles, IReadOnlyList<FileReference> films, bool isSound,
        Action answered, CancellationToken cancellationToken)
    {
        if (films.Count > 0)
        {
            await access.ReadAsync(films[0].FullPath, token =>
            {
                foreach (var film in films.TakeWhile(_ => !token.IsCancellationRequested))
                {
                    TellUnreadable(film, isSound);
                }

                return Task.FromResult(true);
            }, cancellationToken).ConfigureAwait(false);
        }

        List<(FilmRun Run, Action<FilmRunResult> Take)> questions =
        [
            .. subtitles.Select(each => (SubtitleCheck.RunFor(each.Film, each.Filter, LengthOf(each.Film)), (Action<FilmRunResult>)(answer => _checks[(each.Film.Payloads, each.Filter)] = SubtitleCheck.Read(answer)))),
            .. films.Where(film => FilmOf(film, isSound) is null && !IsClosed(film)).Select(film => (isSound ? FilmFacts.SoundRunFor(film.FullPath) : FilmFacts.RunFor(film.FullPath),
                (Action<FilmRunResult>)(answer => _films[(film, isSound)] = new FilmReading(isSound ? FilmFacts.ReadSounds(answer) : FilmFacts.Read(answer))))),
        ];
        if (questions.Count == 0)
        {
            return null;
        }

        StepProblem? problem = null;
        await runs.RunAsync([.. questions.Select(question => question.Run)], (index, answer) =>
        {
            // Only a module that ended with an error tells something of the file.
            if (answer.Problem is null or StepProblem.ModuleFailed)
            {
                questions[index].Take(answer);
            }
            else
            {
                problem = answer.Problem;
            }

            answered();
        }, cancellationToken).ConfigureAwait(false);
        return problem;
    }

    /// <summary>Draws a picture of a film with its subtitles.</summary>
    /// <param name="still">The picture.</param>
    /// <param name="cancellationToken">Ends FFmpeg at once.</param>
    /// <returns>The picture as a PNG, or why there is none.</returns>
    public async Task<FilmRunResult> DrawAsync(FilmStill still, CancellationToken cancellationToken) => (await runs.RunAsync([still.Run()], cancellationToken).ConfigureAwait(false))[0];

    private void TellUnreadable(FileReference film, bool isSound)
    {
        var start = new byte[4];
        try
        {
            using var file = fileSystem.OpenRead(film.FullPath, FileShare.ReadWrite | FileShare.Delete);
            if (FilmFacts.UnreadableFormat(start.AsSpan(0, file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false))) is { } format)
            {
                _films[(film, isSound)] = new FilmReading(null, format);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _closed[film] = true;
        }
    }

    private double LengthOf(PlannedItem film) => film.Payloads.Select(file => SubtitlesOf(file.File!)).OfType<SubtitleFile>().Max(file => file.Length);
}
