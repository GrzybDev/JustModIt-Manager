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
    // How the last making of each result ended, which holds while the result stays as it was.
    private readonly Dictionary<StepItem, StepEnding> _endings = [];
    private CancellationTokenSource? _making;

    // The author may look at other results while one is made.
    private int _made;

    /// <summary>Files are being made, which freezes the step until it ends or is stopped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit), nameof(TellsOfMaking))]
    public partial bool IsMaking { get; private set; }

    partial void OnIsMakingChanged(bool value) => Page.ShowBar();

    /// <summary>The words of the button that makes the chosen result.</summary>
    public abstract string MakeText { get; }

    /// <summary>When making it here is of use; null for nothing to tell.</summary>
    public virtual string? MakeHint => null;

    public bool CanEdit => !IsMaking && Page.Creator.HasSandbox;

    /// <summary>The modules can run over the game, which holds its own files, and not those of a package installed on it.</summary>
    protected bool CanRun => Page.Creator.HasSandbox && Page.Cell is not { IsBlocked: true };

    /// <summary>The chosen result has all it takes, and its files are not made yet.</summary>
    [ObservableProperty]
    public partial bool CanMake { get; private set; }

    /// <summary>What is being made, while the page shows another film; one of several sets of files is always named.</summary>
    public string MakingName => IsMaking && Items.Count > 1 && (IsOwn || _made != _chosen) ? Items[_made].ShortName : "";

    /// <summary>How far the making is, in percent.</summary>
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
    [NotifyPropertyChangedFor(nameof(ShowsLog), nameof(TellsOfMaking))]
    public partial string MakingProblem { get; private set; } = "";

    /// <summary>What the modules wrote the last time; null for nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLog), nameof(TellsOfMaking))]
    public partial StepLogView? Log { get; private set; }

    /// <summary>The chosen result is being made, or its last making left something to tell.</summary>
    public bool TellsOfMaking => IsMaking || MakingProblem.Length > 0 || Log is not null;

    /// <summary>The log stands by itself, since no problem holds it.</summary>
    public bool ShowsLog => Log is not null && MakingProblem.Length == 0;

    /// <summary>What a made result is, in a few words.</summary>
    /// <param name="made">Its row in the project's record.</param>
    protected virtual string SizeOf(StepRecord made) => Formats.FileSize(made.Outputs.Values.Sum(output => output.Size));

    /// <summary>What making a result showed, beside the way to make it.</summary>
    /// <param name="made">Its row in the project's record.</param>
    protected virtual string Tell(StepRecord made) => SizeOf(made);

    /// <summary>How the last making of a result ended; null for one that was not made here as it is now.</summary>
    /// <param name="index">The result's place.</param>
    protected StepEnding? EndOf(int index) => _endings.Count == 0 ? null : _endings.GetValueOrDefault(Step.Items[index]);

    /// <summary>How many of the step's films lost frames in pieces and would again, until the author has them made whole.</summary>
    internal int FilmsLosingFrames => _endings.Count == 0 ? 0 : Step.Items.Count(item => _endings.GetValueOrDefault(item)?.Failure == BuildFailure.FramesLost);

    /// <summary>Takes why a build could not make one of the step's results, as if it was made here.</summary>
    /// <param name="failed">The failure.</param>
    internal void TakeFailure(PackageBuildException failed)
    {
        if (failed.Operation?.Item is { } item)
        {
            _endings[item.Step] = Ending(failed);
        }
    }

    private StepEnding Ending(PackageBuildException failed)
    {
        var log = failed.Log.Length > 0 ? CreatorWording.StepLog(IsOwn, failed.Log) : null;
        log?.IsShown = true;
        return new StepEnding(CreatorWording.StepFailure(failed, CreatorWording.GameIndexName(failed.Paths[0].Replace('\\', '/'))), log, failed.Failure);
    }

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

        _made = _chosen;
        var (item, ended) = (Step.Items[_made], new StepEnding(""));
        List<PlannedOperation> operations = [.. _operations[_made].Where(operation => operation.CanRun).Select(operation => operation.Planned)];
        using var making = _making = new CancellationTokenSource();
        try
        {
            _endings.Remove(item);
            IsMaking = true;
            ShowProgress(null);
            var made = await Page.Creator.Maker.MakeAsync(Page.ProjectId, operations, new LatestProgress<StepMakingProgress>(ShowProgress), making.Token).ConfigureAwait(true);
            ended = ended with { Log = made[operations[0]].Log is { Length: > 0 } log ? CreatorWording.StepLog(IsOwn, log) : null };
        }
        catch (OperationCanceledException) when (making.IsCancellationRequested)
        {
            ended = ended with { IsStopped = true };
        }
        catch (PackageBuildException failed)
        {
            ended = Ending(failed);
        }
        // Anything else ends the making like the failures above rather than the window.
        catch (Exception exception)
        {
            LogMakingFailed(Page.Creator.Log, exception);
            ended = ended with { Problem = Text.Format(Strings.Creator_Unexpected, ("error", exception.GetType().Name)) };
        }
        finally
        {
            _making = null;
        }

        _endings[item] = ended;
        await Page.ReadRecordAsync().ConfigureAwait(true);
        if (Page.StepPage != this)
        {
            return;
        }

        IsMaking = false;
        Show();
        if (ended.Failure == BuildFailure.FilesChanged)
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
            Text.Format(Strings.Creator_FilmState, ("state", "Making"), ("percent", Formats.Percent(percent))),
            progress is { Count: > 1 } ? Text.Format(Strings.Creator_FileOf, ("number", progress.Number), ("count", progress.Count))
                : IsOwn ? Text.Format(Strings.Creator_TrialRun, ("second", percent >= 50 ? "true" : "false")) : "",
        ]);
        TimeLeft = GameWording.TimeLeft(progress?.Left);
        Items[_made].State = StateOf(_made);
        OnPropertyChanged(nameof(MakingName));
    }

    /// <summary>Follows what keeps the version's game from being used, such as a test package installed on it.</summary>
    internal virtual void ShowBlock() => ShowMaking();

    private void ShowMaking()
    {
        var (ended, made) = (EndOf(_chosen), MadeOf(_chosen));
        CanMake = made is null && CanRun && _operations[_chosen].FirstOrDefault() is { CanRun: true };
        Outcome = made is null ? StateOf(_chosen) : new LineContent(Icons.Check, Tone.Success, Tell(made));
        (MakingProblem, Log) = (ended?.Problem ?? "", ended?.Log);
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(MakingName));
    }

    /// <summary>What made a result here; null while it is still to be made.</summary>
    /// <param name="index">The result's place.</param>
    protected StepRecord? MadeOf(int index) => _operations[index].Select(operation => Page.MadeOf(operation.Planned)).FirstOrDefault();

    /// <summary>Whether a result is made, or how far its making is.</summary>
    /// <param name="index">The result's place.</param>
    protected virtual LineContent StateOf(int index)
    {
        if (IsMaking && index == _made)
        {
            return new LineContent(Icons.LoaderCircle, Tone.Info, Text.Format(Strings.Creator_FilmState, ("state", "Making"), ("percent", Formats.Percent((int)Progress))),
                TimeLeft.Length > 0 ? TimeLeft : null) { IsBusy = true };
        }

        return MadeOf(index) is { } made ? new LineContent(Icons.Check, Tone.Success, SizeOf(made))
            : new LineContent(Icons.Hourglass, Tone.Neutral, Text.Format(Strings.Creator_FilmState, ("state", EndOf(index) is { IsStopped: true } ? "Stopped" : "NotMade")));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The files of a custom step could not be made")]
    private static partial void LogMakingFailed(ILogger logger, Exception exception);
}
