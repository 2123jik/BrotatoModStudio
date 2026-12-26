using BrotatoModManager.UI.Views;
using System.IO;
using System.Windows;

namespace BrotatoModManager.UI;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            ReportCrash(args.Exception);
            args.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ReportCrash(ex);
        };
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "FF0D1017");
        base.OnStartup(e);
    }

    private static void ReportCrash(Exception ex)
    {
        try
        {
            // 安装到 Program Files 等只读目录时，优先写入用户可写目录
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WorkshopStudio");
            Directory.CreateDirectory(logDir);
            var logPath = Path.Combine(logDir, "crash.log");
            File.WriteAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{ex}\n");
            Console.Error.WriteLine(ex.ToString());
            if (Current?.Dispatcher.CheckAccess() == true)
            {
                new CrashReportWindow(ex, logPath).ShowDialog();
            }
            else
            {
                MessageBox.Show($"程序运行发生异常：\n\n{ex.Message}\n\n详情: {ex.InnerException?.Message}",
                    "Workshop Studio 错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch { }
    }
}