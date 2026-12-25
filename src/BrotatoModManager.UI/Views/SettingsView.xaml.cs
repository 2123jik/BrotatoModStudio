using System.Windows;
using System.Windows.Controls;
using BrotatoModManager.UI.ViewModels;

namespace BrotatoModManager.UI.Views;

public partial class SettingsView : UserControl
{
    private bool _syncingKey;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncKeyFromVm();
        DataContextChanged += (_, _) => SyncKeyFromVm();
    }

    private void SyncKeyFromVm()
    {
        if (DataContext is not MainViewModel vm) return;
        _syncingKey = true;
        try
        {
            if (AiKeyBox.Password != vm.AiTranslateApiKey)
                AiKeyBox.Password = vm.AiTranslateApiKey;
            AiKeyPlaceholder.Visibility = string.IsNullOrEmpty(AiKeyBox.Password) ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _syncingKey = false; }
    }

    private void AiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        AiKeyPlaceholder.Visibility = string.IsNullOrEmpty(AiKeyBox.Password) ? Visibility.Visible : Visibility.Collapsed;
        if (_syncingKey || DataContext is not MainViewModel vm) return;
        vm.AiTranslateApiKey = AiKeyBox.Password;
    }
}