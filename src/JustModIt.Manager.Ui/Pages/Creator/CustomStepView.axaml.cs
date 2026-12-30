using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>The view of <see cref="CustomStepViewModel"/>, with what the kind of step adds under its head.</summary>
public sealed partial class CustomStepView : UserControl
{
    // What the keyboard had the focus on last, and whether it was one of the step's files; null once the mouse chose.
    private (Control Control, bool IsFile)? _focused;

    /// <summary>Creates the view.</summary>
    public CustomStepView()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, (_, e) => _focused = e.NavigationMethod != NavigationMethod.Pointer && e.Source is Control control ? (control, StepFiles.IsVisualAncestorOf(control)) : null);
        // The mouse may take the focus out of the page, too, such as to a notice.
        AddHandler(LostFocusEvent, (_, e) => _focused = e.NavigationMethod == NavigationMethod.Pointer ? null : _focused);
        LayoutUpdated += (_, _) => KeepFocus();
    }

    // What had the focus may go with a change of the step, such as the last film or the button that adds fonts. The focus then goes on
    // to what comes next, from a file that is gone to the buttons that add one, and from a result to the one chosen now, else to the
    // button that adds one.
    private void KeepFocus()
    {
        if (_focused is not var (lost, isFile) || TopLevel.GetTopLevel(this)?.FocusManager is not { } focus || focus.GetFocusedElement() is not null)
        {
            return;
        }

        var isThere = lost.IsAttachedToVisualTree();
        // A window that is not in front has no focus either.
        if (!isThere || lost is { IsEffectivelyVisible: false } or { IsEffectivelyEnabled: false })
        {
            var next = (isThere ? focus.FindNextElement(NavigationDirection.Next, new FindNextElementOptions { FocusedElement = lost, SearchRoot = this }) : null)
                ?? (isFile ? AddFiles.GetVisualDescendants().OfType<Button>().FirstOrDefault()
                    : this.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row => row is { IsSelected: true, IsEffectivelyVisible: true })
                        ?? (IInputElement?)this.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button is { Name: "AddItem" or "AddSecondItem", IsEffectivelyVisible: true }));
            next?.Focus(NavigationMethod.Tab);
        }
    }
}
