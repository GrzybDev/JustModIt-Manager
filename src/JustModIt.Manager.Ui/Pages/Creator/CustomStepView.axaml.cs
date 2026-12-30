using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>The view of <see cref="CustomStepViewModel"/>, with what the kind of step adds under its head.</summary>
public sealed partial class CustomStepView : UserControl
{
    // What the keyboard had the focus on last; null once the mouse chose.
    private Control? _focused;

    /// <summary>Creates the view.</summary>
    public CustomStepView()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, (_, e) => _focused = e.NavigationMethod == NavigationMethod.Pointer ? null : e.Source as Control);
        LayoutUpdated += (_, _) => KeepFocus();
    }

    // What had the focus may go with a change of the step, such as the button that asks where a result goes. The focus then goes on to
    // what comes next.
    private void KeepFocus()
    {
        if (_focused is not { } lost || TopLevel.GetTopLevel(this)?.FocusManager is not { } focus || focus.GetFocusedElement() is not null)
        {
            return;
        }

        // A window that is not in front has no focus either.
        if (lost.IsAttachedToVisualTree() && lost is { IsEffectivelyVisible: false } or { IsEffectivelyEnabled: false })
        {
            focus.FindNextElement(NavigationDirection.Next, new FindNextElementOptions { FocusedElement = lost, SearchRoot = this })?.Focus(NavigationMethod.Tab);
        }
    }
}
