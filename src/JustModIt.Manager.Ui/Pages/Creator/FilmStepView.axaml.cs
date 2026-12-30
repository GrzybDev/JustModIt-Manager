using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>What the page of a step with films shows: what is done to them, the films with the author's files, and the fonts of subtitles.</summary>
public sealed partial class FilmStepView : UserControl
{
    // Below this width the films keep too little room beside the preview, so it stands under them.
    private const double NarrowBelow = 800;

    /// <summary>Creates the view.</summary>
    public FilmStepView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Classes.Set("narrow", e.NewSize.Width < NarrowBelow);
        AddHandler(KeyDownEvent, OnKeyDown);
    }

    // The arrows go from choice to choice of a group, and only Space or Enter makes one, since it may set every film anew.
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Source: RadioButton choice, Key: Key.Left or Key.Right, KeyModifiers: KeyModifiers.None } && choice.FindAncestorOfType<ItemsControl>() is { } group)
        {
            e.Handled = TopLevel.GetTopLevel(this)?.FocusManager?.TryMoveFocus(e.Key == Key.Left ? NavigationDirection.Left : NavigationDirection.Right,
                new FindNextElementOptions { SearchRoot = group }) == true;
        }
    }
}
