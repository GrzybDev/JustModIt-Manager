using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Films;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Creator.Steps;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Pages.Library;

namespace JustModIt.Manager.Ui.Pages.Creator;

// The project's custom steps: the page of the one the author works on, and which of their files are made.
public sealed partial class ProjectPageViewModel
{
    // The processor time that another sound track takes for a second of a film, which was measured between 0.03 and 0.09.
    private const double SoundCpuSeconds = 0.1;

    private Dictionary<PlannedOperation, StepRecord> _made = [];
    private int _looks;

    /// <summary>The custom step the author works on, whose page stands in place of the part's steps; null while none is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStepView), nameof(IsPartListed), nameof(ShowsTabs))]
    public partial CustomStepViewModel? StepPage { get; private set; }

    /// <summary>The page shows a custom step, which the breadcrumb names.</summary>
    public bool IsStepView => IsPartView && StepPage is not null;

    /// <summary>The page offers the project's views, except above a custom step, which is part of one.</summary>
    public bool ShowsTabs => HasVersion && !IsStepView;

    /// <summary>The page shows the part's operations or steps themselves.</summary>
    public bool IsPartListed => IsPartView && StepPage is null;

    /// <summary>What made an operation's files; null while they are still to be made.</summary>
    /// <param name="operation">A custom operation of one of the project's plans.</param>
    internal StepRecord? MadeOf(PlannedOperation operation) => _made.GetValueOrDefault(operation);

    /// <summary>Opens the page of a custom step of the part shown.</summary>
    /// <param name="step">The step's place.</param>
    /// <param name="item">The place in the step of the result to show.</param>
    /// <param name="failed">Why a build could not make that result; null for no such failure.</param>
    internal void OpenStep(int step, int item = 0, PackageBuildException? failed = null)
    {
        CloseStep();
        if (Session?.Part.Steps.ElementAtOrDefault(step) is CustomStep custom)
        {
            (Tab, ShowsOperations) = (ProjectTab.Release, true);
            StepPage = custom.RunsOwnModule ? new ModuleStepViewModel(this, step, item) : new FilmStepViewModel(this, step, item);
            if (failed is not null)
            {
                StepPage.TakeFailure(failed);
            }

            // A step added a moment ago is shown with the plan that holds it.
            if (!Session.IsPlanning)
            {
                StepPage.Show();
                ShowBar();
            }
        }
    }

    /// <summary>Opens the page of the custom step that a build stopped at.</summary>
    /// <param name="cell">The cell whose package the build made.</param>
    /// <param name="step">The step's place.</param>
    /// <param name="item">The place in the step of the result that failed.</param>
    /// <param name="failed">Why it failed.</param>
    internal void ShowStep(CellKey cell, int step, int item, PackageBuildException failed)
    {
        if (Session is { } session && session.Cells.Contains(cell))
        {
            session.Select(cell);
            OpenStep(step, item, failed);
        }
    }

    /// <summary>Goes back from a custom step's page to the part's steps, ending what the page runs.</summary>
    [RelayCommand]
    internal void CloseStep()
    {
        if (StepPage is { } page)
        {
            StepPage = null;
            page.Dispose();
            Review.CloseWaysBack();
            ShowBar();
        }
    }

    // A record is told by hashes of what each step runs, so the look runs off the UI thread, the newest one winning.
    private async Task LookAtStepsAsync()
    {
        var look = ++_looks;
        var record = Record;
        List<PlannedOperation> operations = [.. CustomOperations()];
        if (operations.Count == 0 && _made.Count == 0)
        {
            return;
        }

        var made = await Task.Run(() => operations.Select(operation => (Operation: operation, Row: StepMaker.Find(operation, record))).Where(found => found.Row is not null)
            .DistinctBy(found => found.Operation).ToDictionary(found => found.Operation, found => found.Row!)).ConfigureAwait(true);
        if (look == _looks)
        {
            _made = made;
            Review.ShowMade();
            ShowBar();
        }
    }

    private IEnumerable<PlannedOperation> CustomOperations() =>
        Cells.Select(cell => cell.Review?.Plan).OfType<PackagePlan>().SelectMany(plan => plan.Operations).Where(operation => operation.Item is not null);

    // What a build makes first. Two versions that ship one film make it once, and the time is told once it is known of every file.
    private BeforeItem? FilesToMake()
    {
        List<PlannedOperation> missing = [.. CustomOperations().Where(operation => MadeOf(operation) is null)
            .DistinctBy(operation => (operation.Item!.Step, string.Join('|', operation.Item.Inputs.Select(input => input.File?.Stamp.Size))))];
        if (missing.Count == 0)
        {
            return null;
        }

        List<StepCost> costs = [.. missing.Select(CostOf).OfType<StepCost>()];
        var time = StepTime.Estimate(StepCost.Total(costs), Environment.ProcessorCount);
        return new BeforeItem(Text.Format(Strings.Creator_BeforeResults, ("count", missing.Count), ("hasTime", costs.Count == missing.Count ? "true" : "false"),
            ("time", GameWording.MakingTime(time))), false, IsPending: StepPage is { IsMaking: true }) { IsNote = true };
    }

    /// <summary>
    /// What making an operation's files costs, as an earlier make of the same kind on this computer tells, whatever its arguments were,
    /// or else the film's size for one whose picture changes and its length for one that gets another sound track.
    /// </summary>
    /// <param name="operation">A custom operation of one of the project's plans.</param>
    /// <returns>Null when nothing tells it.</returns>
    internal StepCost? CostOf(PlannedOperation operation)
    {
        var original = operation.Item!.Inputs.Items.FirstOrDefault()?.File;
        var seconds = original is null ? null
            : Record?.Steps?.FirstOrDefault(row => row.Files.Count > 0 && row.Files[0].Path == original.FullPath && IsAlike(row))?.Measured.CpuSeconds
                ?? (operation.Item.Step.Files.ContainsKey(FilmStepViewModel.Subtitles) && _creator.Films?.FilmOf(original)?.Facts is { } film ? FilmArguments.CpuSeconds(film)
                    : operation.Item.Step.Files.ContainsKey(FilmStepViewModel.Audio) && _creator.Films?.FilmOf(original, isSound: true)?.Facts is { } sounding ? sounding.Seconds * SoundCpuSeconds : null);
        return seconds is { } known ? StepCost.Of(known, operation.Item.Step.Runs.Select(run => run.ToModuleRun(run.Module))) : null;

        // Another sound track takes seconds where subtitles take minutes.
        bool IsAlike(StepRecord row) => operation.Item.Payloads.Count == 0 || row.Files.Any(file => operation.Item.Payloads.Any(payload => payload.ModulePath == file.Name));
    }
}
