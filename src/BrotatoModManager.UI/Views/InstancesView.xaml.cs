using System.Windows.Controls;
using System.Windows.Input;
using BrotatoModManager.UI.Models;
using BrotatoModManager.UI.ViewModels;

namespace BrotatoModManager.UI.Views;

public partial class InstancesView : UserControl
{
    public InstancesView() => InitializeComponent();

    private void InstancesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (InstancesList.SelectedItem is not InstanceCardRow row) return;
        if (row.IsActive)
            vm.ActivePage = Infrastructure.AppPage.Mods;
        else
            _ = vm.SwitchToInstanceAsync(row, launchAfter: false);
    }
}