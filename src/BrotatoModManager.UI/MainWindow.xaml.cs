using BrotatoModManager.UI.Models;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.ViewModels;

namespace BrotatoModManager.UI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private LayoutState _layout;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        _layout = LayoutState.Load();
        Width = Math.Clamp(_layout.WindowWidth, 960, 3840);
        Height = Math.Clamp(_layout.WindowHeight, 580, 2160);
        if (_layout.IsMaximized) WindowState = WindowState.Maximized;

        _vm = new MainViewModel();
        DataContext = _vm;

        Loaded += (_, _) => NavCol.Width = new GridLength(Math.Clamp(_layout.NavWidth, 106, 220));
        SourceInitialized += (_, _) =>
        {
            DarkWindowHelper.Apply(this);
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int val = 2;
                DwmSetWindowAttribute(hwnd, 33, ref val, sizeof(int));
            }
            catch { }
        };
    }

    public string ToastViewLogsLabel => Loc.Instance.T("查看日志", "View Logs");

    private void Toast_MouseEnter(object sender, MouseEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ToastMessage t) t.IsHovered = true;
    }

    private void Toast_MouseLeave(object sender, MouseEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ToastMessage t) t.IsHovered = false;
    }

    private void Splitter_DragCompleted(object sender, DragCompletedEventArgs e) => SaveCurrentLayout();

    private void SaveCurrentLayout()
    {
        _layout.NavWidth = NavCol.ActualWidth > 0 ? NavCol.ActualWidth : _layout.NavWidth;
        _layout.IsMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { _layout.WindowWidth = Width; _layout.WindowHeight = Height; }
        _layout.Save();
    }

        private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _vm.Dispose();
        SaveCurrentLayout();
        if (Application.Current is not null)
        {
            foreach (Window w in Application.Current.Windows.OfType<Window>().ToList())
            {
                if (w != this)
                    try { w.Close(); } catch { }
            }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _vm.ActivePage = AppPage.Mods;
            Dispatcher.BeginInvoke(() => ModsPageView.FocusSearch());
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            _vm.RefreshAllCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Keyboard.FocusedElement is not System.Windows.Controls.TextBox && _vm.ActivePage == AppPage.Mods)
        {
            if (_vm.DeleteSelectedModsCommand.CanExecute(null))
                _vm.DeleteSelectedModsCommand.Execute(null);
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            RootFrame.Margin = new Thickness(7);
            MaxIcon.Data = Geometry.Parse("M2.5,0.5 H9.5 V7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z");
        }
        else
        {
            RootFrame.Margin = new Thickness(0);
            MaxIcon.Data = Geometry.Parse("M0.5,0.5 H9.5 V9.5 H0.5 Z");
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            _vm.IsDragOver = true;
            e.Handled = true;
        }
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e) => _vm.IsDragOver = false;

    private void Window_Drop(object sender, DragEventArgs e)
    {
        _vm.IsDragOver = false;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _vm.HandleDroppedPaths(files);
            e.Handled = true;
        }
    }
}