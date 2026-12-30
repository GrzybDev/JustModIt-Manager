using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Ui.Controls;
using JustModIt.Manager.Ui.Pages.Library;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>A result of a custom step on its page, such as a set of files: what it is made from and how it stands.</summary>
/// <param name="index">Its place in the step.</param>
public sealed partial class StepItemRow(int index) : ObservableObject
{
    public int Index { get; } = index;

    [ObservableProperty]
    public partial Geometry Icon { get; set; } = Icons.File;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken))]
    public partial string Name { get; set; } = "";

    /// <summary>The files it takes, in a few words.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken))]
    public partial string Detail { get; set; } = "";

    /// <summary>Whether its files are made.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Spoken))]
    public partial LineContent State { get; set; } = new(Icons.File, Tone.Neutral, "");

    /// <summary>What keeps its files from being made; empty for nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(Spoken))]
    public partial string Problem { get; set; } = "";

    public bool HasProblem => Problem.Length > 0;

    /// <summary>The row as a screen reader names it.</summary>
    public string Spoken => GameWording.Join([Name, Detail, HasProblem ? Problem : State.Label]);
}

/// <summary>What the modules of a custom step wrote, folded under a link.</summary>
/// <param name="title">Whose log it is.</param>
/// <param name="text">The end of the log; empty hides the link.</param>
public sealed partial class StepLogView(string title, string text) : ObservableObject
{
    public string Title { get; } = title;

    public string Text { get; } = text;

    /// <summary>Opens the step's page; null once the step is gone.</summary>
    [ObservableProperty]
    public partial IRelayCommand? ShowStep { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleIcon))]
    public partial bool IsShown { get; set; }

    public Geometry ToggleIcon => IsShown ? Icons.ChevronUp : Icons.ChevronDown;

    [RelayCommand]
    private void Toggle() => IsShown = !IsShown;
}
