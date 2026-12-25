using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.ViewModels;

namespace BrotatoModManager.UI.Views;

public partial class LogsView : UserControl
{
    private static readonly Regex TimestampRegex = new(@"^(\[\d{2}:\d{2}:\d{2}\]\s*)(.*)$", RegexOptions.Compiled);

    private static readonly Brush TimeBrush = Freeze("#64748B");
    private static readonly Brush NormalBrush = Freeze("#CBD5E1");
    private static readonly Brush ErrorBrush = Freeze("#FCA5A5");
    private static readonly Brush WarnBrush = Freeze("#FCD34D");
    private static readonly Brush SuccessBrush = Freeze("#34D399");
    private static readonly Brush InfoBrush = Freeze("#7DD3FC");

    private ObservableCollection<string>? _boundLogs;
    private string _filter = "";
    private int _shownCount;

    public LogsView()
    {
        InitializeComponent();
        ApplyLocalizedLabels();
        Loc.Instance.PropertyChanged += (_, _) => ApplyLocalizedLabels();
        DataContextChanged += LogsView_DataContextChanged;
        Loaded += (_, _) => AttachLogs();
        Unloaded += (_, _) => DetachLogs();
    }

    private void ApplyLocalizedLabels()
    {
        bool en = Loc.Instance.IsEnglish;
        FilterBox.Tag = en ? "Filter logs..." : "筛选日志...";
        ChkAutoScroll.Content = en ? "Auto-scroll" : "自动滚动";
        MiCopySelection.Header = en ? "Copy Selection" : "复制选中";
        MiSelectAll.Header = en ? "Select All" : "全选";
    }

    private void LogsView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachLogs();
        AttachLogs();
    }

    private void AttachLogs()
    {
        if (DataContext is not MainViewModel vm) return;
        if (ReferenceEquals(_boundLogs, vm.ConsoleLogs)) return;
        DetachLogs();
        _boundLogs = vm.ConsoleLogs;
        _boundLogs.CollectionChanged += ConsoleLogs_CollectionChanged;
        RebuildDocument();
    }

    private void DetachLogs()
    {
        if (_boundLogs is null) return;
        _boundLogs.CollectionChanged -= ConsoleLogs_CollectionChanged;
        _boundLogs = null;
    }

    private void ConsoleLogs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_boundLogs is null) return;

        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
        {
            bool appended = false;
            foreach (var item in e.NewItems)
            {
                if (item is string line && MatchesFilter(line))
                {
                    AppendParagraph(line);
                    _shownCount++;
                    appended = true;
                }
            }
            UpdateLineCount();
            if (appended && ChkAutoScroll.IsChecked == true)
                LogEditor.ScrollToEnd();
        }
        else if (e.Action == NotifyCollectionChangedAction.Remove &&
                 e.OldStartingIndex == 0 &&
                 e.OldItems?.Count == 1 &&
                 string.IsNullOrEmpty(_filter) &&
                 LogEditor.Document.Blocks.FirstBlock is { } first)
        {
            LogEditor.Document.Blocks.Remove(first);
            _shownCount = Math.Max(0, _shownCount - 1);
            UpdateLineCount();
        }
        else
        {
            RebuildDocument();
        }
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _filter = FilterBox.Text.Trim();
        BtnClearFilter.Visibility = string.IsNullOrEmpty(FilterBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        RebuildDocument();
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    {
        FilterBox.Text = "";
        FilterBox.Focus();
    }

    private bool MatchesFilter(string line)
        => string.IsNullOrEmpty(_filter) || line.Contains(_filter, StringComparison.OrdinalIgnoreCase);

    private void RebuildDocument()
    {
        LogEditor.Document.Blocks.Clear();
        _shownCount = 0;
        if (_boundLogs is null) { UpdateLineCount(); return; }

        foreach (var line in _boundLogs)
        {
            if (!MatchesFilter(line)) continue;
            AppendParagraph(line);
            _shownCount++;
        }

        UpdateLineCount();
        if (ChkAutoScroll.IsChecked == true)
            LogEditor.ScrollToEnd();
    }

    private void AppendParagraph(string line)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 2.5), LineHeight = 17 };
        var m = TimestampRegex.Match(line);
        if (m.Success)
        {
            p.Inlines.Add(new Run(m.Groups[1].Value) { Foreground = TimeBrush });
            var body = m.Groups[2].Value;
            p.Inlines.Add(new Run(body) { Foreground = ClassifyBrush(body) });
        }
        else
        {
            p.Inlines.Add(new Run(line) { Foreground = ClassifyBrush(line) });
        }
        LogEditor.Document.Blocks.Add(p);
    }

    private static Brush ClassifyBrush(string text)
    {
        if (text.Contains("[Error]", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("[错误]") ||
            text.Contains("[失败]") ||
            text.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Exception", StringComparison.OrdinalIgnoreCase))
            return ErrorBrush;

        if (text.Contains("[警告]") ||
            text.Contains("[安全警告]") ||
            text.Contains("[Warning]", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("WARN"))
            return WarnBrush;

        if (text.Contains("[成功]") ||
            text.Contains("[已启用]") ||
            text.Contains("[已修复]") ||
            text.Contains("Loaded:") ||
            text.Contains("Installed") ||
            text.Contains('\u2713'))
            return SuccessBrush;

        if (text.StartsWith("[SteamCMD]", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("[UE", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("[SMAPI]", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("[tModLoader]", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("[Thunderstore]", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("[INFO]", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("[提示]") ||
            text.StartsWith("[已禁用]") ||
            text.StartsWith("[已删除]") ||
            text.StartsWith("[跳过]"))
            return InfoBrush;

        return NormalBrush;
    }

    private void UpdateLineCount()
    {
        int total = _boundLogs?.Count ?? 0;
        TxtLineCount.Text = string.IsNullOrEmpty(_filter) ? $"{total}" : $"{_shownCount}/{total}";
    }

    private void LogEditor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        MiCopySelection.IsEnabled = !LogEditor.Selection.IsEmpty;
    }

    private void CopySelection_Click(object sender, RoutedEventArgs e)
    {
        try { LogEditor.Copy(); } catch { }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        LogEditor.Focus();
        LogEditor.SelectAll();
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.CopyAllLogsCommand.CanExecute(null))
            vm.CopyAllLogsCommand.Execute(null);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.ClearConsoleCommand.CanExecute(null))
            vm.ClearConsoleCommand.Execute(null);
    }

    private static Brush Freeze(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }
}