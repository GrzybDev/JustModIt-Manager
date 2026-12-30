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

    // On a row, Delete takes it off; its button keeps its own keys.
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Source: ListBoxItem { DataContext: StepItemRow row }, Key: Key.Delete } || DataContext is not CustomStepViewModel page)
        {
            return;
        }

        page.RemoveItemCommand.Execute(row);
        e.Handled = true;
    }
}
