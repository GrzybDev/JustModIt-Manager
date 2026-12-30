using Avalonia.Controls;
using Avalonia.Input;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>A custom step's arguments as a text, with buttons that insert the variables of its files at the caret.</summary>
public sealed partial class ArgumentsBox : UserControl
{
    /// <summary>Creates the view.</summary>
    public ArgumentsBox()
    {
        InitializeComponent();
        Variables.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { DataContext: StepFileRow file })
            {
                Box.SelectedText = file.Name;
                Box.Focus();
            }
        });
        Box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control } && DataContext is CustomStepViewModel step)
            {
                step.MakeCommand.Execute(null);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }
}
