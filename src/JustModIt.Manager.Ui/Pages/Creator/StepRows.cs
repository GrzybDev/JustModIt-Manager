using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Creator.Building;
using JustModIt.Manager.Creator.Planning;
using JustModIt.Manager.Localization;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>What makes a result of a custom step on a version of the game.</summary>
/// <param name="Store">The version's store.</param>
/// <param name="Planned">The operation.</param>
/// <param name="Findings">What is wrong with it.</param>
internal sealed record StepOperation(string Store, PlannedOperation Planned, IReadOnlyList<PlanFinding> Findings)
{
    /// <summary>Nothing keeps the result from being made.</summary>
    public bool CanRun => !Findings.Any(finding => finding.BlocksBuild);
}

/// <summary>How the making of a custom step's result ended.</summary>
/// <param name="Problem">Why it could not be made; empty when it was, or when the author stopped it.</param>
/// <param name="Log">What the modules wrote, unfolded after a failure; null for nothing.</param>
/// <param name="Failure">What the problem is; null for none or an unexpected one.</param>
public sealed record StepEnding(string Problem, StepLogView? Log = null, BuildFailure? Failure = null)
{
    /// <summary>The author stopped the making.</summary>
    public bool IsStopped { get; init; }
}

/// <summary>A result of a custom step on its page, such as a set of files: what it is made from and how it stands.</summary>
/// <param name="index">Its place in the step.</param>
public sealed partial class StepItemRow(int index) : ObservableObject
{
    public int Index { get; } = index;

    [ObservableProperty]
    public partial Geometry Icon { get; set; } = Icons.File;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken), nameof(RemoveName), nameof(ShortName))]
    public partial string Name { get; set; } = "";

    /// <summary>The name without a film's folders, for a place that has no room for them.</summary>
    public string ShortName => CreatorWording.GameIndexName(Name);

    /// <summary>The files it takes, in a few words.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken))]
    public partial string Detail { get; set; } = "";

    /// <summary>Whether its files are made, or how far their making is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken))]
    public partial LineContent State { get; set; } = new(Icons.File, Tone.Neutral, "");

    /// <summary>What keeps its files from being made; empty for nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(ShowsState), nameof(Spoken))]
    public partial string Problem { get; set; } = "";

    public bool HasProblem => Problem.Length > 0;

    /// <summary>The row's end tells its state, which a problem and a way out of it take the place of.</summary>
    public bool ShowsState => !HasProblem && !HasAction;

    /// <summary>What the author may want to change, though nothing is wrong; empty for nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote), nameof(Spoken))]
    public partial string Note { get; set; } = "";

    public bool HasNote => Note.Length > 0;

    /// <summary>The words of the link that gets the result on its way again; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAction), nameof(ShowsState))]
    public partial string ActionText { get; set; } = "";

    public bool HasAction => ActionText.Length > 0;

    /// <summary>What the link does.</summary>
    public Func<Task>? Act { get; set; }

    [RelayCommand]
    private Task SolveAsync() => Act?.Invoke() ?? Task.CompletedTask;

    /// <summary>The name of the button that picks another file of the author's for the result; empty for no such button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    public partial string ChangeName { get; set; } = "";

    public bool CanChange => ChangeName.Length > 0;

    /// <summary>Picks the file.</summary>
    public Func<Task>? Pick { get; set; }

    [RelayCommand]
    private Task ChangeAsync() => Pick?.Invoke() ?? Task.CompletedTask;

    /// <summary>The row as a screen reader names it.</summary>
    public string Spoken => GameWording.Join([Name, Detail, HasProblem ? Problem : State.Label, Note]);

    public string RemoveName => Text.Format(Strings.Creator_TakeOff, ("name", Name));
}

/// <summary>One of a few choices about a step's films, as a pill, kept while the choices stay, so a pressed one keeps the keyboard's focus.</summary>
/// <param name="key">What it stands for.</param>
/// <param name="name">Its words.</param>
/// <param name="hint">What it does; empty for a choice whose name says it.</param>
/// <param name="use">Makes the choice, by its key.</param>
public sealed partial class FilmChoice(string key, string name, string hint, IRelayCommand use) : ObservableObject
{
    public string Key { get; } = key;

    public string Name { get; } = name;

    public string Hint { get; } = hint;

    public IRelayCommand Use { get; } = use;

    [ObservableProperty]
    public partial bool IsOn { get; private set; }

    /// <summary>Shows choices with one of them on.</summary>
    /// <param name="pills">The pills shown.</param>
    /// <param name="choices">The choices.</param>
    /// <param name="on">The key of the one that is on.</param>
    /// <param name="use">Makes one of the choices, by its key.</param>
    /// <param name="hintOf">Tells what a choice does by its key; null for choices whose names say it.</param>
    internal static void Show(ObservableCollection<FilmChoice> pills, IEnumerable<(string Key, string Name)> choices, string on, IRelayCommand use, Func<string, string>? hintOf = null)
    {
        CardGrid.Sync(pills, [.. choices.Select(choice => pills.FirstOrDefault(pill => pill.Key == choice.Key) ?? new FilmChoice(choice.Key, choice.Name, hintOf?.Invoke(choice.Key) ?? "", use))]);
        foreach (var pill in pills)
        {
            pill.IsOn = pill.Key == on;
        }
    }
}

/// <summary>A file of the author's that belongs to no film by its name, or to one that is not on the list.</summary>
/// <param name="File">Its path in the author's folder.</param>
/// <param name="Text">The sentence that says so.</param>
/// <param name="Film">The film it belongs to; null for none.</param>
public sealed record UnmatchedFile(string File, string Text, string? Film = null)
{
    /// <summary>The words of the link that gives it a film.</summary>
    public string ActionText => Film is null ? Strings.Creator_ChooseFilm : Strings.Creator_AddToList;
}

/// <summary>A kind of file that a button adds to a custom step.</summary>
/// <param name="Key">The kind.</param>
/// <param name="Text">The button's words.</param>
public sealed record StepFileKind(string Key, string Text);

/// <summary>A file or folder that the modules of a custom step see, by the variable that names it in the arguments.</summary>
/// <param name="variable">The variable, without braces.</param>
/// <param name="canRemove">The step can do without the file.</param>
public sealed partial class StepFileRow(string variable, bool canRemove) : ObservableObject
{
    public string Variable { get; } = variable;

    public bool CanRemove { get; } = canRemove;

    public string Name => $"{{{Variable}}}";

    /// <summary>The button's words that put the variable into the arguments.</summary>
    public string InsertText => Text.Format(Strings.Creator_InsertVariable, ("name", Name));

    public static string InsteadText => Text.Format(Strings.Creator_ResultPlace, ("kind", "instead"));

    public static string NewText => Text.Format(Strings.Creator_ResultPlace, ("kind", "new"));

    public string RemoveName => Text.Format(Strings.Creator_TakeOff, ("name", Name));

    public string ChangeName => Text.Format(Strings.Creator_ChangeFileName, ("name", Name));

    [ObservableProperty]
    public partial Geometry Icon { get; set; } = Icons.File;

    /// <summary>What the file is to the step.</summary>
    [ObservableProperty]
    public partial string Kind { get; set; } = "";

    /// <summary>Where it lies in the game or in the author's folder; empty until it is chosen. The author types a new file's here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPath), nameof(IsAsking), nameof(ShowsPath), nameof(ChangeText))]
    public partial string Path { get; set; } = "";

    /// <summary>How many files a folder holds, after a separator; empty for a file.</summary>
    [ObservableProperty]
    public partial string Count { get; set; } = "";

    public bool HasPath => Path.Length > 0;

    /// <summary>The file is a result, which goes in place of a game file or is new to the game.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(ShowsPath))]
    public partial bool IsResult { get; set; }

    /// <summary>The author types the path of a result that is new to the game.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(ShowsPath))]
    public partial bool IsNew { get; set; }

    /// <summary>The row asks where the result goes.</summary>
    public bool IsAsking => IsResult && !IsNew && !HasPath;

    public bool ShowsPath => HasPath && !IsNew;

    public string ChangeText => HasPath ? Strings.Creator_ChangeOutput : Strings.Creator_ChooseFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial IReadOnlyList<FindingLine> Findings { get; set; } = [];

    public bool HasProblem => Findings.Any(finding => finding.Tone == Tone.Danger);

    /// <summary>Called when the author typed the path.</summary>
    public Action<StepFileRow>? Edited { get; set; }

    partial void OnPathChanged(string value) => Edited?.Invoke(this);
}

/// <summary>What the modules of a custom step wrote, folded under a link.</summary>
/// <param name="title">Whose log it is.</param>
/// <param name="text">The end of the log; empty hides the link.</param>
public sealed partial class StepLogView(string title, string text) : ObservableObject
{
    public string Title { get; } = title;

    public string Text { get; } = text;

    /// <summary>Opens the step's page; null where the log stands on it, or once the step is gone.</summary>
    [ObservableProperty]
    public partial IRelayCommand? ShowStep { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleIcon))]
    public partial bool IsShown { get; set; }

    public Geometry ToggleIcon => IsShown ? Icons.ChevronUp : Icons.ChevronDown;

    [RelayCommand]
    private void Toggle() => IsShown = !IsShown;
}
