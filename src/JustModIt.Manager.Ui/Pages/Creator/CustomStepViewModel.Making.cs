using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;
using Microsoft.Extensions.Logging;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The making of the chosen result's files, which ends with the page, and what the modules said.
public abstract partial class CustomStepViewModel
{
    private CancellationTokenSource? _making;

    // How the last making ended, which holds until the result changes.
    private (StepItem Item, bool IsStopped, string Problem, StepLogView? Log)? _ended;

    /// <summary>Files are being made, which freezes the step until it ends or is stopped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    public partial bool IsMaking { get; private set; }

    partial void OnIsMakingChanged(bool value) => Page.ShowBar();

    /// <summary>The words of the button that makes the chosen result.</summary>
    public abstract string MakeText { get; }

    /// <summary>When making it here is of use; null for nothing to tell.</summary>
    public virtual string? MakeHint => null;

    public bool CanEdit => !IsMaking && Page.Creator.HasSandbox;

    /// <summary>The chosen result has all it takes, and its files are not made yet.</summary>
    [ObservableProperty]
    public partial bool CanMake { get; private set; }

    /// <summary>What is being made and how far it is, in percent.</summary>
    [ObservableProperty]
    public partial string MakingText { get; private set; } = "";

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string TimeLeft { get; private set; } = "";

    /// <summary>How the chosen result stands: made, stopped or still to be made.</summary>
    [ObservableProperty]
    public partial LineContent Outcome { get; private set; } = new(Icons.Hourglass, Tone.Neutral, "");

    /// <summary>Why the chosen result could not be made; empty while nothing went wrong.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLog))]
    public partial string MakingProblem { get; private set; } = "";

    /// <summary>What the modules wrote the last time; null for nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLog))]
    public partial StepLogView? Log { get; private set; }

    /// <summary>The log stands by itself, since no problem holds it.</summary>
    public bool ShowsLog => Log is not null && MakingProblem.Length == 0;

    /// <summary>What a made result is, in a few words.</summary>
    /// <param name="made">Its row in the project's record.</param>
    protected virtual string SizeOf(StepRecord made) => Formats.FileSize(made.Outputs.Values.Sum(output => output.Size));

    /// <summary>What making a result showed, beside the way to make it.</summary>
    /// <param name="made">Its row in the project's record.</param>
    protected virtual string Tell(StepRecord made) => SizeOf(made);

    [RelayCommand]
    private async Task MakeAsync()
    {
        // A change made a moment ago may not be planned yet.
        await Session.SettledAsync().ConfigureAwait(true);
        if (Page.StepPage != this || IsMaking || !CanMake)
        {
            return;
        }

        // The step stands still while its files are made.
        Page.Review.CloseWaysBack();

        var item = Step.Items[_chosen];
        List<PlannedOperation> operations = [.. _operations[_chosen]];
        var (problem, log, isStopped, compares) = ("", "", false, false);
        using var making = _making = new CancellationTokenSource();
        try
        {
            (_ended, IsMaking) = (null, true);
            ShowProgress(null);
            var made = await Page.Creator.Maker.MakeAsync(Page.ProjectId, operations, new LatestProgress<StepMakingProgress>(ShowProgress), making.Token).ConfigureAwait(true);
            log = made[operations[0]].Log;
        }
        catch (OperationCanceledException) when (making.IsCancellationRequested)
        {
            isStopped = true;
        }
        catch (PackageBuildException failed)
        {
            compares = failed.Failure == BuildFailure.FilesChanged;
            (problem, log) = (CreatorWording.StepFailure(failed, CreatorWording.GameIndexName(failed.Paths[0].Replace('\\', '/'))), failed.Log);
        }
        // Anything else ends the making like the failures above rather than the window.
        catch (Exception exception)
        {
            LogMakingFailed(Page.Creator.Log, exception);
            problem = Text.Format(Strings.Creator_Unexpected, ("error", exception.GetType().Name));
        }
        finally
        {
            _making = null;
        }

        _ended = (item, isStopped, problem, log.Length > 0 ? CreatorWording.StepLog(IsOwn, log) : null);
        _ended?.Log?.IsShown = problem.Length > 0;
        await Page.ReadRecordAsync().ConfigureAwait(true);
        if (Page.StepPage != this)
        {
            return;
        }

        IsMaking = false;
        Show();
        if (compares)
        {
            await Page.CheckAsync(anyway: true).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void StopMaking() => _making?.Cancel();

    private void ShowProgress(StepMakingProgress? progress)
    {
        if (_making is null)
        {
            return;
        }

        var percent = (int)Math.Min(99, 100 * (progress?.Fraction ?? 0));
        Progress = percent;
        MakingText = GameWording.Join(
        [
            Items.Count > 1 ? Chosen?.Name ?? "" : "",
            Text.Format(Strings.Creator_FilmState, ("state", "Making"), ("percent", Formats.Percent(percent))),
            progress is { Count: > 1 } ? Text.Format(Strings.Creator_FileOf, ("number", progress.Number), ("count", progress.Count))
                : IsOwn ? Text.Format(Strings.Creator_TrialRun, ("second", percent >= 50 ? "true" : "false")) : "",
        ]);
        TimeLeft = GameWording.TimeLeft(progress?.Left);
        if (Chosen is { } row)
        {
            row.State = StateOf(row.Index);
        }
    }

    private void ShowMaking()
    {
        var item = Step.Items[_chosen];
        var ended = _ended is { } last && last.Item == item ? last : default;
        var made = _operations[_chosen].Select(Page.MadeOf).FirstOrDefault();
        CanMake = made is null && _operations[_chosen].Any() && Page.Creator.HasSandbox && item.Files.Values.All(path => path.Length > 0)
            && !Problems.Concat(ArgumentsProblems).Concat(Files.SelectMany(row => row.Findings)).Any(line => line.Tone == Tone.Danger);
        Outcome = made is null ? StateOf(_chosen) : new LineContent(Icons.Check, Tone.Success, Tell(made));
        (MakingProblem, Log) = (ended.Problem ?? "", ended.Log);
        OnPropertyChanged(nameof(CanEdit));
    }

    private LineContent StateOf(int index)
    {
        if (IsMaking && index == _chosen)
        {
            return new LineContent(Icons.LoaderCircle, Tone.Info, Text.Format(Strings.Creator_FilmState, ("state", "Making"), ("percent", Formats.Percent((int)Progress))),
                TimeLeft.Length > 0 ? TimeLeft : null) { IsBusy = true };
        }

        return _operations[index].Select(Page.MadeOf).FirstOrDefault() is { } made ? new LineContent(Icons.Check, Tone.Success, SizeOf(made))
            : new LineContent(Icons.Hourglass, Tone.Neutral, Text.Format(Strings.Creator_FilmState,
                ("state", _ended is { IsStopped: true } ended && ended.Item == Step.Items.ElementAtOrDefault(index) ? "Stopped" : "NotMade")));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The files of a custom step could not be made")]
    private static partial void LogMakingFailed(ILogger logger, Exception exception);
}
