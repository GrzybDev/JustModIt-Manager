using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Comparison;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Localization;
using Microsoft.Extensions.Logging;

namespace JustModIt.Manager.Ui.Pages.Creator;

// What the page finds out by itself: the films the author's files belong to, how subtitles are written, whether they show with the
// fonts there are, and what each film is. All of it runs off the UI thread and ends with the page. What it tells goes into the
// project at once, which is planned again and comes back here for what is still unknown.
public sealed partial class FilmStepViewModel
{
    private readonly CancellationTokenSource _left = new();
    private bool _isLooking;
    private bool _hasFfmpeg;
    private CancellationTokenSource? _asking;
    private List<object> _asked = [];
    private FilmMatch? _match;
    private string? _fontsFound;
    private (FolderComparison Comparison, string Preset)? _matched;

    // The films that the author's files for the preset belong to; null until they are looked for.
    private FilmMatch? Match => _matched?.Preset == Step.Preset ? _match : null;

    /// <summary>Films are still to be read, which nothing but time holds up.</summary>
    [ObservableProperty]
    public partial bool IsReading { get; private set; }

    partial void OnIsReadingChanged(bool value) => Page.ShowBar();

    public override void Dispose()
    {
        _left.Cancel();
        base.Dispose();
        GC.SuppressFinalize(this);
    }

    [RelayCommand]
    private async Task FetchAsync()
    {
        FfmpegProblem = "";
        await Page.Creator.LookForSandboxAsync().ConfigureAwait(true);
        if (!Page.Creator.HasSandbox)
        {
            return;
        }

        var fetched = Page.Creator.PrepareModuleAsync(ModuleCatalogue.Ffmpeg);
        await Task.WhenAny(fetched, Task.Delay(Patience, Page.Services.Clock)).ConfigureAwait(true);
        IsFetching = !fetched.IsCompleted;
        var failure = (await fetched.ConfigureAwait(true)).Failure;
        IsFetching = false;
        FfmpegProblem = failure is { } reason ? Text.Format(Strings.Creator_ModuleFetchFailed, ("size", DownloadSize), ("reason", reason.ToString())) : "";
        _hasFfmpeg = failure is null;
        ShowSettled();
    }

    internal override void ShowBlock()
    {
        base.ShowBlock();
        ShowPreview();
        _ = LookAsync();
    }

    // The film as the game has it on the version the page speaks of; a film that an earlier step makes is as its original.
    private FileReference? FilmOf(int index)
    {
        var film = InputOf(OperationsOf(index).FirstOrDefault()?.Planned);
        while (film?.MadeBy is { } made)
        {
            film = InputOf(made.Operation);
        }

        return film?.File;

        static PlannedStepFile? InputOf(PlannedOperation? operation) => operation?.Item?.Inputs.Items.FirstOrDefault();
    }

    // Only the sound matters to another sound track, so a film of any size is read at once.
    private FilmReading? ReadingOf(FileReference? file) => file is null ? null : Page.Creator.Films?.FilmOf(file, IsAudio);

    private StepRun? TrackOf(CustomStep step, StepItem item, FilmFacts film, FilmSound recording) =>
        FilmArguments.Track(film, FileOf(item, Film), recording, step.Options.GetValueOrDefault(PlaceOption) == BesidePlace, Page.Services.Context.TargetLanguage);

    private IEnumerable<PlannedStepFile> PayloadsOf(int index, string variable) =>
        OperationsOf(index).FirstOrDefault()?.Planned.Item!.Payloads.Where(file => StepItem.PayloadPrefix + file.Name == variable) ?? [];

    private SubtitleFile? SubtitlesOf(int index) => PayloadsOf(index, Subtitles).FirstOrDefault()?.File is { } file ? Page.Creator.Films?.SubtitlesOf(file) : null;

    private SubtitleCheck? CheckOf(int index, CustomStep? step = null) =>
        FilterOf(step ?? Step, index) is { } filter && OperationsOf(index).FirstOrDefault()?.Planned.Item is { } film ? Page.Creator.Films?.CheckOf(film, filter) : null;

    // How a film's subtitles are drawn; null while the file or the fonts are still to be read.
    private string? FilterOf(CustomStep step, int index) =>
        SubtitlesOf(index) is not { } subtitles ? null
        : !SubtitleFile.IsPlain(FileOf(step.Items[index], Subtitles)) ? FilmArguments.Subtitles(codePage: subtitles.CodePage)
        : FontOf(step) is { } font ? FilmArguments.Subtitles(font, SizeOf(step), subtitles.CodePage) : null;

    // The film is still to be read: nothing was made of it yet, or the store changed it since on every version.
    private bool NeedsReading(int index, StepItem item) => FileOf(item, Second).Length > 0 && (item.Runs.Count == 0 || IsReplaced(index, item));

    private bool IsReplaced(int index, StepItem item) =>
        item.MadeFrom is not null && OperationsOf(index).ToList() is { Count: > 0 } operations && operations.TrueForAll(operation => operation.Findings.Any(finding => finding.Kind == FindingKind.StepInputChanged));

    private bool IsWaiting(int index) => CanRun && FfmpegProblem.Length == 0 && NeedsReading(index, Step.Items[index]) && Unread(index).Any();

    private IEnumerable<FileReference> Unread(int index) =>
        new[] { FilmOf(index), IsAudio ? PayloadsOf(index, Audio).FirstOrDefault()?.File : null }.OfType<FileReference>().Where(file => ReadingOf(file) is null && !IsClosed(file));

    private bool IsClosed(FileReference file) => Page.Creator.Films?.IsClosed(file) == true;

    // The film or its file that could not be opened, by its path; null for none.
    private string? ClosedOf(int index) => PayloadsOf(index, Second).FirstOrDefault()?.File is { } file && IsClosed(file) ? FileOf(Step.Items[index], Second)
        : FilmOf(index) is { } film && IsClosed(film) ? FileOf(Step.Items[index], Film) : null;

    // The step with all that is known put into it.
    private CustomStep Settled(CustomStep step)
    {
        var options = step.Options;
        if (HasPlainSubtitles && FontOf(step) is { } font)
        {
            options = options.SetItem(FontOption, font);
        }

        return step with { Options = options, Items = [.. step.Items.Select((item, index) => Settled(step, index, item))] };
    }

    private StepItem Settled(CustomStep step, int index, StepItem item)
    {
        // The author may have finished the film's file since.
        if (FileOf(item, Second).Length == 0 && FileFor(Match, FileOf(item, Film)) is { Length: > 0 } found)
        {
            return item with { Files = item.Files.SetItem(Second, found) };
        }

        if (IsAudio)
        {
            return FilmOf(index) is not { } original || Unread(index).Any() || PayloadsOf(index, Audio).FirstOrDefault()?.File is not { } file ? item
                : ReadingOf(original)?.Facts is { } sounding && ReadingOf(file)?.Facts is { Sounds: [var recording, ..] } && TrackOf(step, item, sounding, recording) is { } run
                    ? item with { Runs = [run], MadeFrom = original.Stamp.Size } : item with { Runs = default, MadeFrom = null };
        }

        var filter = FilterOf(step, index);
        // The author may have put fonts into the folder since.
        var settled = item.Files.Count > 0 && FileOf(item, Fonts).Length == 0 && _fontsFound is { } fonts ? item with { Files = item.Files.SetItem(Fonts, fonts) } : item;
        // A film whose subtitles would not show has nothing to run, which holds the build back until that is put right.
        return CheckOf(index, step) is { ShowsAll: false } ? settled with { Runs = default, MadeFrom = null }
            : !NeedsReading(index, item) ? filter is null ? settled : settled with { Runs = FilmArguments.WithSubtitles(item.Runs, filter) }
            : filter is not null && FilmOf(index) is { } film && Page.Creator.Films?.FilmOf(film)?.Facts is { } facts && FilmArguments.CanWrite(facts)
                ? settled with { Runs = FilmArguments.Picture(facts, FileOf(item, Film), filter), MadeFrom = film.Stamp.Size }
                : settled with { Runs = default, MadeFrom = null };
    }

    // Shows what was found out, unless a plan on its way shows it with what it finds.
    private void ShowSettled()
    {
        if (Page.StepPage == this && !Session.IsPlanning)
        {
            Show();
        }
    }

    private async Task LookAsync()
    {
        if (!HasPreset)
        {
            _asking?.Cancel();
        }

        if (!HasPreset || Session.IsPlanning)
        {
            return;
        }

        if (CanEdit && !Page.Build.IsBuilding && Settled(Step) is var settled && settled != Step)
        {
            Change(_ => settled);
        }
        else if (!_isLooking && NextLook() is { } look)
        {
            _isLooking = true;
            await TryAsync(look).ConfigureAwait(true);
            _isLooking = false;
            ShowSettled();
        }
        else if (!_isLooking)
        {
            await AskAsync().ConfigureAwait(true);
        }
    }

    // A failure stops the looks until the author tries again.
    private async Task TryAsync(Func<Task> look)
    {
        try
        {
            await look().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            LogLookFailed(Page.Creator.Log, exception);
            FfmpegProblem = exception is TimeoutException ? Text.Format(Strings.Creator_BlockTitle, ("reason", nameof(CreatorBlockReason.AuthorFolderUnavailable)), ("app", ""))
                : Text.Format(Strings.Creator_Unexpected, ("error", exception.GetType().Name));
        }
    }

    // The next small thing that is still unknown and needs no FFmpeg.
    private Func<Task>? NextLook()
    {
        if (Session.Comparison is { } comparison && (comparison, Step.Preset) != _matched)
        {
            return () => MatchAsync(Step.Preset);
        }

        if (Page.Creator.Films is not { } films || FfmpegProblem.Length > 0)
        {
            return null;
        }

        List<FileReference> subtitles = [.. Items.SelectMany(row => PayloadsOf(row.Index, Subtitles)).Select(file => file.File!).Distinct().Where(file => films.SubtitlesOf(file) is null && !films.IsClosed(file))];
        return subtitles.Count > 0 ? () => films.ReadSubtitlesAsync(subtitles, _left.Token)
            : FontFiles is var fonts && fonts != _fontFiles ? () => ReadFamiliesAsync(fonts) : null;
    }

    // All that only FFmpeg can tell, behind one start of it: whether subtitles show, which takes no time, and then what the films are,
    // the chosen one first. What the author changes or chooses meanwhile starts it again with that first, keeping the answers so far.
    private async Task AskAsync()
    {
        if (!_hasFfmpeg || FfmpegProblem.Length > 0)
        {
            return;
        }

        List<int> places = [.. (CanRun ? Items : []).Select(row => row.Index).OrderByDescending(index => index == Chosen?.Index)];
        List<(PlannedItem Film, string Filter)> checks = _fontFiles.Count == 0 ? [] : [.. places.Where(index => FilterOf(Step, index) is not null && CheckOf(index) is null)
            .Select(index => (OperationsOf(index).First().Planned.Item!, FilterOf(Step, index)!))];
        // A film is read once for its arguments, since that takes as long as copying it; its sound is told at once.
        List<FileReference> unread = [.. places.Where(index => IsAudio || IsWaiting(index)).SelectMany(Unread).Distinct()];
        List<object> questions = [.. checks.Select(check => (object)(check.Film.Payloads, check.Filter)), .. unread.Select(file => (object)(file, IsAudio))];
        if (_asking is { } running)
        {
            var open = questions.ToHashSet();
            if (questions.Count == 0 || !_asked.Where(open.Contains).Take(FilmRuns.MostAtOnce).Contains(questions[0]))
            {
                await running.CancelAsync().ConfigureAwait(true);
            }

            return;
        }

        if (questions.Count == 0)
        {
            return;
        }

        _asked = questions;
        using (_asking = CancellationTokenSource.CreateLinkedTokenSource(_left.Token))
        {
            var answers = new LatestProgress<bool>(_ => ShowSettled());
            await TryAsync(async () =>
            {
                if (await Page.Creator.Films!.AskAsync(checks, unread, IsAudio, () => answers.Report(true), _asking.Token).ConfigureAwait(true) is { } failed)
                {
                    FfmpegProblem = CreatorWording.FfmpegProblem(failed);
                }
            }).ConfigureAwait(true);
        }

        _asking = null;
        ShowSettled();
    }

    private async Task<FilmMatch?> MatchAsync(string preset)
    {
        if (Session.Comparison is not { } comparison)
        {
            return null;
        }

        if ((comparison, preset) != _matched)
        {
            var extensions = preset == CustomStep.AudioPreset ? FilmMatch.SoundExtensions : FilmMatch.SubtitleExtensions;
            (_match, _fontsFound) = await Task.Run(() => (FilmMatch.Of(comparison, extensions), FilmMatch.FontsFolder(comparison))).ConfigureAwait(true);
            _matched = (comparison, preset);
        }

        return _match;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The films of a custom step could not be read")]
    private static partial void LogLookFailed(ILogger logger, Exception exception);
}
