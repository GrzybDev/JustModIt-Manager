using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>The results of a custom step, such as films, each with how it stands.</summary>
public sealed partial class StepItemList : UserControl
{
    /// <summary>Creates the view.</summary>
    public StepItemList()
    {
        InitializeComponent();
        ItemList.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    // On a row, Delete takes it off and Enter does what its link does, else picks its file; a row's button keeps its own keys.
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Source: ListBoxItem { DataContext: StepItemRow row }, Key: Key.Delete or Key.Enter } || DataContext is not CustomStepViewModel { CanEdit: true } page)
        {
            return;
        }

        ICommand command = e.Key == Key.Delete ? page.RemoveItemCommand : row.HasAction ? row.SolveCommand : row.ChangeCommand;
        command.Execute(row);
        e.Handled = true;
    }
}
