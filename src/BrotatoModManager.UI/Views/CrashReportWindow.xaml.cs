using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BrotatoModManager.UI.Infrastructure;

namespace BrotatoModManager.UI.Views;

public partial class CrashReportWindow : Window
{
    private readonly string _logPath;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public CrashReportWindow(Exception ex, string logPath)
    {
        InitializeComponent();
        _logPath = logPath;
        bool en = Loc.Instance.IsEnglish;

        Title = en ? "Workshop Studio Error" : "Workshop Studio 错误";
        TxtHeading.Text = en ? "An unexpected error occurred" : "程序运行遇到异常";
        TxtSummary.Text = ex.Message;
        TxtDetails.Text = ex.ToString();
        BtnCopy.Content = en ? "Copy Details" : "复制报错详情";
        BtnOpenLog.Content = en ? "Open crash.log" : "打开 crash.log";
        BtnOpenLog.IsEnabled = File.Exists(_logPath);

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(TxtDetails.Text);
            BtnCopy.Content = Loc.Instance.IsEnglish ? "Copied ✓" : "已复制 ✓";
        }
        catch { }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_logPath)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_logPath}\"") { UseShellExecute = true }); }
        catch { }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}