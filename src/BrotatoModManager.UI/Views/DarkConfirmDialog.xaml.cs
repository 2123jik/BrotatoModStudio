using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;

namespace BrotatoModManager.UI.Views;

public partial class DarkConfirmDialog : Window
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private DarkConfirmDialog(string title, string message, string confirmText, string cancelText, bool isDanger)
    {
        InitializeComponent();
        Title = title;
        TxtTitle.Text = title;
        TxtMessage.Text = message;
        BtnConfirm.Content = confirmText;
        BtnCancel.Content = cancelText;

        if (isDanger)
        {
            BtnConfirm.Style = (Style)FindResource("DangerButton");
        }
        else
        {
            IconBadge.Background = (Brush)FindResource("AccentPillBrush");
            IconGlyph.Foreground = (Brush)FindResource("AccentBrush");
            IconGlyph.Text = "?";
            BtnConfirm.Style = (Style)FindResource("PrimaryButton");
        }

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
    }

    public static bool Show(Window? owner, string title, string message, string confirmText, string cancelText, bool isDanger = true)
    {
        var dlg = new DarkConfirmDialog(title, message, confirmText, cancelText, isDanger);
        if (owner is { IsLoaded: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dlg.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
        else if (e.Key == Key.Enter) { DialogResult = true; e.Handled = true; }
    }
}