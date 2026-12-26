using System.Windows;
using System.Windows.Input;
using BrotatoModManager.UI.Infrastructure;

namespace BrotatoModManager.UI.Views;

public partial class DarkInputDialog : Window
{
    private DarkInputDialog(string title, string prompt, string initialValue, string? initialNotes)
    {
        InitializeComponent();
        Title = title;
        TxtPrompt.Text = prompt;
        InputBox.Text = initialValue;
        BtnOk.Content = Loc.Instance.T("确定", "OK");
        BtnCancel.Content = Loc.Instance.T("取消", "Cancel");

        if (initialNotes is not null)
        {
            NotesBox.Visibility = Visibility.Visible;
            NotesBox.Tag = Loc.Instance.T("备注（可选）...", "Notes (optional)...");
            NotesBox.Text = initialNotes;
        }

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
        Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
    }

    public static (bool Ok, string Value, string Notes) Show(
        Window? owner,
        string title,
        string prompt,
        string initialValue = "",
        string? initialNotes = null)
    {
        var dlg = new DarkInputDialog(title, prompt, initialValue, initialNotes);
        if (owner is { IsLoaded: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        bool ok = dlg.ShowDialog() == true;
        return (ok, dlg.InputBox.Text.Trim(), dlg.NotesBox.Text.Trim());
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text)) return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
        else if (e.Key == Key.Enter) { Ok_Click(sender, e); e.Handled = true; }
    }
}