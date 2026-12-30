using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Core.CustomSteps;
using JustModIt.Manager.Creator;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Creator.Projects;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Overlays;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>
/// The page of a custom step, in place of the part's steps: its name, versions and order, its results with the files each takes, the
/// arguments of its modules and the making of its files, which a build does as well. What the results are is each page's own.
/// </summary>
public abstract partial class CustomStepViewModel : ObservableObject, IDisposable
{
    // Rough bounds of players' computers: a fast one of twelve threads and a handheld of four.
    private static readonly (int Threads, double Slowness) FastComputer = (12, 1.3);
    private static readonly (int Threads, double Slowness) SlowComputer = (4, 2.7);

    private readonly string _part;
    private int _chosen;
    private ILookup<int, StepOperation> _operations = Enumerable.Empty<StepOperation>().ToLookup(_ => 0);

    /// <summary>Opens the page of a step.</summary>
    /// <param name="page">The project's page.</param>
    /// <param name="index">The step's place in the part shown.</param>
    /// <param name="item">The place in the step of the result to show.</param>
    protected CustomStepViewModel(ProjectPageViewModel page, int index, int item)
    {
        (Page, Session, Index, _part, _chosen) = (page, page.Session!, index, page.Session!.Part.Name, item);
        Title = Step.Title;
        _ = FollowSandboxAsync();
    }

    public ProjectPageViewModel Page { get; }

    protected CreatorSession Session { get; }

    /// <summary>The step's place among the part's steps, which follows the step.</summary>
    public int Index { get; private set; }

    protected CustomStep Step => (CustomStep)Session.Part.Steps[Index];

    /// <summary>The step's row in the list of steps, which holds its number, versions and order.</summary>
    [ObservableProperty]
    public partial StepRow? Row { get; private set; }

    /// <summary>The step's place, as the breadcrumb names it.</summary>
    [ObservableProperty]
    public partial string Crumb { get; private set; } = "";

    /// <summary>What players read while the step's files are made.</summary>
    [ObservableProperty]
    public partial string Title { get; set; } = "";

    /// <summary>What the step runs, how long that takes players and what the package carries for it.</summary>
    [ObservableProperty]
    public partial string About { get; private set; } = "";

    /// <summary>What is wrong with the step as a whole, such as a result that would be a program.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<FindingLine> Problems { get; private set; } = [];

    public ObservableCollection<StepItemRow> Items { get; } = [];

    /// <summary>The result whose files the page shows and makes; null while the step has none.</summary>
    [ObservableProperty]
    public partial StepItemRow? Chosen { get; set; }

    /// <summary>The step has a result whose files can be chosen and made.</summary>
    public virtual bool HasFiles => true;

    /// <summary>The author writes the arguments, which name the files, rather than a preset.</summary>
    public virtual bool WritesArguments => true;

    public bool ShowsFiles => HasFiles && WritesArguments;

    /// <summary>Making the chosen result has a card of its own at the page's end.</summary>
    public virtual bool ShowsMaking => HasFiles;

    /// <summary>The page lists the step's results; one set of files needs no list.</summary>
    public abstract bool ShowsItems { get; }

    /// <summary>The files' card offers a second result, since no list does and the first one has files.</summary>
    public bool OffersSecond => !ShowsItems && Files.Count > 0;

    /// <summary>What the list of results is called.</summary>
    public abstract string ItemsName { get; }

    /// <summary>The words of the button that adds a result.</summary>
    public abstract string AddItemText { get; }

    /// <summary>What adding a result does, beside its button.</summary>
    public abstract string AddItemHint { get; }

    /// <summary>Whether the module is the author's own, which gives its files twice, rather than FFmpeg.</summary>
    protected abstract bool IsOwn { get; }

    /// <summary>What the page says of the step's modules under its name.</summary>
    protected abstract string ModuleText { get; }

    /// <summary>Adds a result to the step.</summary>
    [RelayCommand]
    protected abstract Task AddItemAsync();

    /// <summary>Tells a result's row what it is, once the row tells its state and its first problem.</summary>
    /// <param name="row">The row.</param>
    /// <param name="item">The result as the author set it up.</param>
    protected abstract void Describe(StepItemRow row, StepItem item);

    /// <summary>Shows the step as the project, its plans and its record are now; a step that is gone closes the page.</summary>
    internal virtual void Show()
    {
        if (Session.Part.Name != _part || Session.Part.Steps.ElementAtOrDefault(Index) is not CustomStep step)
        {
            Page.CloseStep();
            return;
        }

        // The chosen version's plan speaks, or the first one's that runs the step.
        _operations = Page.Review.OperationsOf(Index).ToLookup(operation => operation.Planned.Item!.Index);
        (Row, Crumb) = (Page.Review.RowOf(Index), Text.Format(Strings.Creator_StepNumber, ("number", Index + 1)));
        // Not while the author types a space at its end.
        if (Title.Trim() != step.Title)
        {
            Title = step.Title;
        }

        ShowItems(step);
        _chosen = Math.Clamp(_chosen, 0, Math.Max(Items.Count - 1, 0));
        Chosen = Items.ElementAtOrDefault(_chosen);
        // Only a film's step carries little enough beside its module to be worth telling.
        var carried = IsOwn ? 0 : _operations.SelectMany(each => each).SelectMany(operation => operation.Planned.Item!.Payloads).DistinctBy(file => file.Path).Sum(file => file.File?.Stamp.Size ?? 0);
        About = GameWording.Join([ModuleText, TimeOf(step), carried > 0 ? Text.Format(Strings.Creator_StepCarries, ("size", Formats.FileSize(carried))) : ""]);
        ShowFiles(step.Items[_chosen], FindingsOf(_chosen));
        ShowMaking();
        OnPropertyChanged(nameof(ShowsItems));
        OnPropertyChanged(nameof(OffersSecond));
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(WritesArguments));
        OnPropertyChanged(nameof(ShowsFiles));
        OnPropertyChanged(nameof(ShowsMaking));
    }

    // The look at the sandbox starts a program, so the page may be there before it ends.
    private async Task FollowSandboxAsync()
    {
        await Page.Creator.LookForSandboxAsync().ConfigureAwait(true);
        if (Page.StepPage == this)
        {
            ShowBlock();
        }
    }

    /// <summary>Follows the step to its new place among the steps; a step that went closes the page, which keeps the place it was at.</summary>
    /// <param name="places">The steps of the new list by their places in the old one, null for one that was not there.</param>
    internal void Follow(List<int?> places)
    {
        if (places.IndexOf(Index) is >= 0 and var place)
        {
            Index = place;
        }
        else
        {
            Page.CloseStep();
        }
    }

    public virtual void Dispose()
    {
        if (_making is { } making)
        {
            making.Cancel();
            Page.Services.Toasts.Show(new ToastViewModel(ToastTone.Info, Icons.Hourglass,
                Text.Format(Strings.Creator_MakingStopped, ("file", CreatorWording.GameIndexName(_operations[_made].First().Planned.Path))), null));
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>What makes a result, on each version of the game that runs the step, the version the page speaks of first.</summary>
    /// <param name="index">The result's place.</param>
    internal IEnumerable<StepOperation> OperationsOf(int index) => _operations[index];

    /// <summary>What is wrong with a result on the version the page speaks of.</summary>
    /// <param name="index">The result's place.</param>
    protected IReadOnlyList<PlanFinding> FindingsOf(int index) => _operations[index].FirstOrDefault()?.Findings ?? [];

    /// <summary>Changes the step in the project.</summary>
    /// <param name="change">Turns the step into the changed one.</param>
    protected void Change(Func<CustomStep, CustomStep> change)
    {
        var changed = change(Step);
        if (changed != Step)
        {
            Page.Review.ChangeCustom(Index, changed);
        }
    }

    /// <summary>Changes one of the step's results in the project.</summary>
    /// <param name="index">The result's place.</param>
    /// <param name="change">Turns the result into the changed one.</param>
    protected void ChangeItem(int index, Func<StepItem, StepItem> change) =>
        Change(step => step with { Items = new(step.Items.Items.SetItem(index, change(step.Items[index]))) });

    /// <summary>Adds results to the step and shows the first of them.</summary>
    /// <param name="items">The results.</param>
    protected void AddItems(IReadOnlyList<StepItem> items)
    {
        _chosen = IsEmpty(Step) ? 0 : Step.Items.Count;
        Change(step => step with { Items = IsEmpty(step) ? [.. items] : [.. step.Items, .. items] });
    }

    [RelayCommand]
    private void RemoveItem(StepItemRow row)
    {
        // The list keeps its keys while a result is made, since the author may look at others.
        if (!CanEdit)
        {
            return;
        }

        var (index, item) = (row.Index, Step.Items[row.Index]);
        // The page goes on with the result it shows.
        _chosen -= index < _chosen ? 1 : 0;
        Change(step => step with { Items = step.Items.Count > 1 ? new(step.Items.Items.RemoveAt(index)) : [new StepItem { Runs = item.Runs }] });
        Page.Review.ShowWayBack(Icons.Trash, Text.Format(Strings.Creator_StepFileRemoved, ("file", row.Name)), () => PutBack(index, item));
    }

    private void PutBack(int index, StepItem item)
    {
        var items = Step.Items;
        // The author's arguments are every result's, also those written meanwhile.
        item = WritesArguments ? item with { Runs = items[0].Runs } : item;
        if (IsEmpty(Step))
        {
            Change(step => step with { Items = [item] });
            return;
        }

        index = Math.Min(index, items.Count);
        _chosen += index <= _chosen ? 1 : 0;
        Change(step => step with { Items = new(items.Items.Insert(index, item)) });
    }

    partial void OnTitleChanged(string value) => Change(step => step with { Title = value.Trim() });

    partial void OnChosenChanged(StepItemRow? value)
    {
        // The list clears its choice while its rows change.
        if (value is not null && value.Index != _chosen)
        {
            _chosen = value.Index;
            Show();
        }
    }

    // A step without files keeps its module and arguments in one empty result, which the first real one replaces.
    private static bool IsEmpty(CustomStep step) => step.Items is [{ Files.Count: 0 }];

    /// <summary>What keeps a result from being made; empty for nothing.</summary>
    /// <param name="index">The result's place.</param>
    protected virtual string ProblemOf(int index) =>
        FindingsOf(index).FirstOrDefault(finding => finding.BlocksBuild) is { } finding ? CreatorWording.Finding(finding, isStep: true) : EndOf(index)?.Problem ?? "";

    // Every value of a row is set once, since a button that goes and comes back lets go of a press and of the keyboard's focus.
    private void ShowItems(CustomStep step)
    {
        var count = IsEmpty(step) ? 0 : step.Items.Count;
        while (Items.Count > count)
        {
            Items.RemoveAt(Items.Count - 1);
        }

        while (Items.Count < count)
        {
            Items.Add(new StepItemRow(Items.Count));
        }

        foreach (var row in Items)
        {
            (row.State, row.Problem) = (StateOf(row.Index), ProblemOf(row.Index));
            Describe(row, step.Items[row.Index]);
        }
    }

    // How long players wait, told once it is known of every file.
    private string TimeOf(CustomStep step)
    {
        List<StepCost> costs = [.. step.Items.Select((_, index) => _operations[index].Select(operation => Page.CostOf(operation.Planned)).FirstOrDefault()).OfType<StepCost>()];
        if (costs.Count < step.Items.Count)
        {
            return "";
        }

        var cost = StepCost.Total(costs);
        var (from, to) = (StepTime.Estimate(cost, FastComputer.Threads, FastComputer.Slowness).TotalMinutes, StepTime.Estimate(cost, SlowComputer.Threads, SlowComputer.Slowness).TotalMinutes);
        var least = Math.Max(1, Whole(from));
        return Text.Format(Strings.Creator_StepTime, ("kind", to < 1.0 / 6 ? "seconds" : "minutes"), ("from", least), ("to", Math.Max(least + 1, Whole(to))));

        // From ten minutes on only fives, since nobody can tell it closer.
        static int Whole(double minutes) => minutes < 10 ? (int)Math.Round(minutes) : (int)(5 * Math.Round(minutes / 5));
    }
}
