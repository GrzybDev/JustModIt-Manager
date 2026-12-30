using Avalonia.Controls;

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
    }
}
