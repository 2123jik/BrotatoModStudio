using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;
using BrotatoModManager.UI.ViewModels;

namespace BrotatoModManager.UI.Views;

public partial class ModsView : UserControl
{
    public ModsView() => InitializeComponent();

    private void InstanceSwitchBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || DataContext is not MainViewModel vm) return;
        if (e.AddedItems.Count == 1 && e.AddedItems[0] is InstanceCardRow row && !row.IsActive && !vm.IsBusy)
            _ = vm.SwitchToInstanceAsync(row, launchAfter: false);
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.LibrarySearchText = "";
        SearchBox.Focus();
    }

    private void ModsGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox or CheckBox) return;
        if (DataContext is not MainViewModel vm || vm.SelectedMods.Count == 0) return;

        if (e.Key == Key.Space)
        {
            vm.ToggleSelectedModsEnabled();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (vm.ShowFullDescriptionCommand.CanExecute(null))
                vm.ShowFullDescriptionCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ModsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.UpdateSelection(ModsGrid.SelectedItems.Cast<InstalledModRow>().ToList());
    }

    private void ModsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (FindAncestor<DataGridColumnHeader>(src) is not null) return;
        if (FindAncestor<CheckBox>(src) is not null) return;
        if (FindAncestor<ScrollBar>(src) is not null) return;
        var row = FindAncestor<DataGridRow>(src);
        if (row?.Item is not InstalledModRow clicked) return;

        if (DataContext is not MainViewModel vm) return;
        vm.UpdateSelection(new List<InstalledModRow> { clicked });
        if (clicked.WebUrl is not null && vm.OpenModHomepageCommand.CanExecute(null))
            vm.OpenModHomepageCommand.Execute(null);
        else
            vm.OpenModFolderCommand.Execute(clicked.Info.WsDir);
    }

    private void ModsGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not MainViewModel vm) return;
        var path = e.Column.SortMemberPath;
        if (string.IsNullOrWhiteSpace(path)) return;

        var nextDir = e.Column.SortDirection == ListSortDirection.Ascending
            ? ListSortDirection.Descending
            : ListSortDirection.Ascending;

        foreach (var col in ModsGrid.Columns) col.SortDirection = null;
        e.Column.SortDirection = nextDir;

        vm.SortBy(path, nextDir);
    }

    private void ModsGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        var row = FindAncestor<DataGridRow>(src);
        if (row is null) return;

        if (!row.IsSelected)
        {
            ModsGrid.UnselectAll();
            row.IsSelected = true;
            ModsGrid.CurrentItem = row.Item;
            row.Focus();
        }

        if (DataContext is MainViewModel vm)
            vm.UpdateSelection(ModsGrid.SelectedItems.Cast<InstalledModRow>().ToList());
    }

    private void ModsGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        var row = FindAncestor<DataGridRow>(src);
        if (row is null || FindAncestor<DataGridColumnHeader>(src) is not null || DataContext is not MainViewModel vm)
        {
            e.Handled = true;
            return;
        }

        var selected = ModsGrid.SelectedItems.Cast<InstalledModRow>().ToList();
        if (selected.Count == 0 && row.Item is InstalledModRow single)
            selected.Add(single);
        vm.UpdateSelection(selected);

        var menu = ModsGrid.ContextMenu;
        if (menu is null) return;
        menu.Items.Clear();

        bool en = Loc.Instance.IsEnglish;
        int n = selected.Count;
        string suffix = n > 1 ? $" ({n})" : "";
        bool anyDisabled = selected.Any(m => !m.IsEnabled);
        bool anyEnabled = selected.Any(m => m.IsEnabled);
        bool isSingle = n == 1;
        var first = selected[0];
        bool isGoldberg = vm.CurrentSession?.BackendKind == GameBackendKind.GoldbergWorkshop;
        bool anyWorkshop = selected.Any(m => m.IsWorkshopId);

        menu.Items.Add(MakeItem(
            (en ? "Enable" : "启用") + suffix,
            vm.EnableSelectedModsCommand,
            isEnabled: anyDisabled));

        menu.Items.Add(MakeItem(
            (en ? "Disable" : "禁用") + suffix,
            vm.DisableSelectedModsCommand,
            isEnabled: anyEnabled));

        menu.Items.Add(new Separator());

        if (isSingle)
        {
            menu.Items.Add(MakeItem(
                en ? "View Details" : "查看详情",
                vm.ShowFullDescriptionCommand,
                isEnabled: true));

            menu.Items.Add(MakeItem(
                Loc.Instance.BtnViewHomepage,
                vm.OpenModHomepageCommand,
                isEnabled: first.WebUrl is not null));

            menu.Items.Add(MakeItem(
                en ? "Open Location" : "打开所在位置",
                vm.OpenModFolderCommand,
                commandParam: first.Info.WsDir,
                isEnabled: !string.IsNullOrWhiteSpace(first.Info.WsDir)));

            if (isGoldberg && !string.IsNullOrWhiteSpace(first.Info.EmuDir) && Directory.Exists(first.Info.EmuDir))
            {
                menu.Items.Add(MakeItem(
                    en ? "Open Emu Folder (steam_settings)" : "打开模拟器目录 (emu)",
                    vm.OpenModFolderCommand,
                    commandParam: first.Info.EmuDir));
            }

            if (first.HasRealDescription)
            {
                menu.Items.Add(MakeItem(
                    first.TranslateButtonText,
                    vm.TranslateSelectedModCommand));
                if (first.HasTranslatedDescription)
                    menu.Items.Add(MakeItem(
                        Loc.Instance.BtnRetranslate,
                        vm.RetranslateSelectedModCommand));
            }

            menu.Items.Add(new Separator());

            menu.Items.Add(MakeItem(
                en ? "Copy Mod ID" : "复制 Mod ID",
                vm.CopyTextCommand,
                commandParam: first.ModId));

            menu.Items.Add(MakeItem(
                en ? "Copy Name" : "复制名称",
                vm.CopyTextCommand,
                commandParam: first.Title));
        }
        else
        {
            var ids = string.Join(Environment.NewLine, selected.Select(m => m.ModId));
            menu.Items.Add(MakeItem(
                en ? $"Copy IDs ({n})" : $"复制选中 ID ({n})",
                vm.CopyTextCommand,
                commandParam: ids));
        }

        if (anyWorkshop || (isGoldberg && anyEnabled))
        {
            menu.Items.Add(new Separator());
            if (anyWorkshop)
                menu.Items.Add(MakeItem(Loc.Instance.BtnCheckUpdates, vm.CheckUpdatesCommand));
            if (isGoldberg && anyEnabled)
                menu.Items.Add(MakeItem(Loc.Instance.BtnFixCompat + suffix, vm.FixCompatSelectedCommand));
        }

        menu.Items.Add(new Separator());

        var deleteItem = MakeItem(Loc.Instance.BtnDelete + suffix, vm.DeleteSelectedModsCommand);
        deleteItem.Style = (Style)FindResource("DangerMenuItem");
        menu.Items.Add(deleteItem);
    }

    private static MenuItem MakeItem(string header, ICommand command, object? commandParam = null, bool isEnabled = true)
    {
        return new MenuItem
        {
            Header = header,
            Command = command,
            CommandParameter = commandParam,
            IsEnabled = isEnabled
        };
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}