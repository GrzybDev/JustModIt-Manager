using Avalonia.Controls;

namespace JustModIt.Manager.Ui.Pages.Creator;

/// <summary>Starts the store's check of the game's files, which puts the originals back; absent for a store without a link to it.</summary>
internal sealed partial class StoreCheckButton : UserControl
{
    /// <summary>Creates the button's view.</summary>
    public StoreCheckButton() => InitializeComponent();
}
