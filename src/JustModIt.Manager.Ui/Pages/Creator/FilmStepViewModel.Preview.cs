using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.Collections;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Localization;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The still picture of the chosen film with a subtitle on it, drawn by FFmpeg a moment after the last change; the newest change wins.
public sealed partial class FilmStepViewModel
{
    // The author may go on to the next subtitle, film or size, and FFmpeg takes seconds to start.
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(0.5);

    // What the still shows, without what a film's reading or its step's name changes.
    private (ValueList<PlannedStepFile> Files, FileReference Film, string Filter, double Time)? _still;
    private CancellationTokenSource? _drawing;
    private string _stillOf = "";
    private int _line;

    /// <summary>The page shows how the subtitles look on the chosen film.</summary>
    public bool HasPreview => Step.Preset == CustomStep.SubtitlesPreset && Items.Count > 0;

    /// <summary>The still; the last one while the next is drawn, and null when there is nothing to show.</summary>
    [ObservableProperty]
    public partial Bitmap? Still { get; private set; }

    /// <summary>Which picture of the film the still is.</summary>
    [ObservableProperty]
    public partial string StillName { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsDrawing { get; private set; }

    /// <summary>Why FFmpeg drew no still; empty while nothing went wrong.</summary>
    [ObservableProperty]
    public partial string StillProblem { get; private set; } = "";

    /// <summary>What FFmpeg said when it drew no still; null for nothing.</summary>
    [ObservableProperty]
    public partial StepLogView? StillLog { get; private set; }

    [RelayCommand(CanExecute = nameof(HasPreviousLine))]
    private void PreviousLine() => ShowLine(_line - 1);

    [RelayCommand(CanExecute = nameof(HasNextLine))]
    private void NextLine() => ShowLine(_line + 1);

    private bool HasPreviousLine() => _still is not null && _line > 0;

    private bool HasNextLine() => _still is not null && Chosen is { Index: var index } && _line < LinesOf(index).Count - 1;

    private void ShowLine(int line)
    {
        _line = line;
        ShowPreview();
    }

    // The subtitles that show while the film runs.
    private List<(double Start, double End)> LinesOf(int index)
    {
        var length = FilmOf(index) is { } film ? Page.Creator.Films?.FilmOf(film)?.Facts?.Seconds : null;
        return [.. (SubtitlesOf(index)?.Lines ?? []).Where(line => length is null || line.Start < length)];
    }

    // The film may be drawn on before it is read, but not once it turned out to be none.
    private FilmStill? Wanted(int index)
    {
        if (!CanRun || !_hasFfmpeg || FontFiles.Count == 0 || FilterOf(Step, index) is not { } filter || FilmOf(index) is not { } film || Page.Creator.Films is not { } films
            || films.FilmOf(film) is { Facts: null })
        {
            return null;
        }

        var lines = LinesOf(index);
        return new FilmStill(OperationsOf(index).First().Planned.Item!, film, filter, _line < lines.Count ? (lines[_line].Start + lines[_line].End) / 2 : (films.FilmOf(film)?.Facts?.Seconds ?? 0) / 10);
    }

    private void ShowPreview()
    {
        OnPropertyChanged(nameof(HasPreview));
        if (Chosen?.Name != _stillOf)
        {
            (_stillOf, _line, Still) = (Chosen?.Name ?? "", 0, null);
        }

        var wanted = HasPreview && Chosen is { Index: var index } ? Wanted(index) : null;
        (ValueList<PlannedStepFile>, FileReference, string, double)? still = wanted is null ? null : (wanted.Film.Payloads, wanted.Original, wanted.Filter, wanted.Time);
        if (still != _still)
        {
            _still = still;
            _drawing?.Cancel();
            _ = DrawAsync(wanted);
        }

        PreviousLineCommand.NotifyCanExecuteChanged();
        NextLineCommand.NotifyCanExecuteChanged();
    }

    private async Task DrawAsync(FilmStill? still)
    {
        (IsDrawing, StillProblem, StillLog) = (still is not null, "", null);
        StillName = still is null ? "" : Text.Format(Strings.Creator_StillName, ("time", Formats.Position(TimeSpan.FromSeconds(still.Time))));
        if (still is null)
        {
            Still = null;
            return;
        }

        using var drawing = _drawing = CancellationTokenSource.CreateLinkedTokenSource(_left.Token);
        try
        {
            await Task.Delay(Pause, Page.Services.Clock, drawing.Token).ConfigureAwait(true);
            var answer = await Page.Creator.Films!.DrawAsync(still, drawing.Token).ConfigureAwait(true);
            var picture = answer.Output.Length == 0 ? null : await Task.Run(() => new Bitmap(new MemoryStream(answer.Output)), drawing.Token).ConfigureAwait(true);
            if (!drawing.IsCancellationRequested)
            {
                Still = picture;
                if (picture is null)
                {
                    StillProblem = CreatorWording.FfmpegProblem(answer.Problem ?? StepProblem.ModuleFailed);
                    StillLog = answer.Log.Length > 0 ? CreatorWording.StepLog(isOwn: false, answer.Log) : null;
                }
            }
        }
        catch (OperationCanceledException) when (drawing.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            LogLookFailed(Page.Creator.Log, exception);
            (Still, StillProblem) = (null, Text.Format(Strings.Creator_Unexpected, ("error", exception.GetType().Name)));
        }
        finally
        {
            // A newer still goes on.
            if (_drawing == drawing)
            {
                (_drawing, IsDrawing) = (null, false);
            }
        }
    }
}
