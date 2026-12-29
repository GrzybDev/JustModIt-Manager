using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JustModIt.Manager.Ui.Theme;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>What the modules of a custom step wrote, folded under a link.</summary>
/// <param name="title">Whose log it is.</param>
/// <param name="text">The end of the log.</param>
public sealed partial class StepLogView(string title, string text) : ObservableObject
{
    public string Title { get; } = title;

    public string Text { get; } = text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleIcon))]
    public partial bool IsShown { get; set; }

    public Geometry ToggleIcon => IsShown ? Icons.ChevronUp : Icons.ChevronDown;

    [RelayCommand]
    private void Toggle() => IsShown = !IsShown;
}
