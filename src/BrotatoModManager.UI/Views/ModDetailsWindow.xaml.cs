using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;

namespace BrotatoModManager.UI.Views;

public partial class ModDetailsWindow : Window
{
    private readonly InstalledModRow _mod;
    private readonly Action? _onOpenHomepage;
    private readonly Action? _onOpenLocation;
    private readonly Action<ToastKind, string>? _onNotify;
    private readonly bool _en;
    private readonly string _cleanId;
    private bool _isTranslating;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public ModDetailsWindow(
        InstalledModRow mod,
        Action? onOpenHomepage = null,
        Action? onOpenLocation = null,
        Action<ToastKind, string>? onNotify = null)
    {
        InitializeComponent();
        _mod = mod;
        _onOpenHomepage = onOpenHomepage;
        _onOpenLocation = onOpenLocation;
        _onNotify = onNotify;
        _en = Loc.Instance.IsEnglish;
        _cleanId = CleanInternalId(_mod.ModId);

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
        Populate();
    }

    private static string CleanInternalId(string id)
    {
        if (id.StartsWith("__loose__:", StringComparison.Ordinal)) return id["__loose__:".Length..];
        if (id.StartsWith("__ue4ss__:", StringComparison.Ordinal)) return id["__ue4ss__:".Length..];
        return id;
    }

    private string ResolveIdLabel()
    {
        if (_mod.IsWorkshopId) return _en ? "Workshop ID" : "工坊 ID";
        if (_mod.SourceLabel.Equals("Thunderstore", StringComparison.OrdinalIgnoreCase)) return _en ? "Package" : "包标识";
        return _en ? "Identifier" : "Mod 标识";
    }

    private void Populate()
    {
        Title = $"{_mod.Title} - Workshop Studio";

        TxtTitle.Text = _mod.Title;
        TxtAuthor.Text = _en ? $"by {_mod.Author}" : $"作者：{_mod.Author}";

        TxtStatus.Text = _mod.IsEnabled ? (_en ? "Enabled" : "已启用") : (_en ? "Disabled" : "已禁用");
        if (!_mod.IsEnabled)
        {
            PillStatus.Background = (Brush)FindResource("BgElevatedBrush");
            TxtStatus.Foreground = (Brush)FindResource("TextMutedBrush");
        }

        TxtVersion.Text = _mod.ManifestVersion is "-" or "" ? "N/A" : $"v{_mod.ManifestVersion.TrimStart('v', 'V')}";
        TxtSource.Text = _mod.SourceLabel;

        var compat = _mod.GameCompatSummary;
        if (!string.IsNullOrWhiteSpace(compat) && compat != "-")
        {
            TxtCompatBadge.Text = compat;
            PillCompat.Visibility = Visibility.Visible;
        }

        if (_mod.HasUpdate)
        {
            PillUpdate.Visibility = Visibility.Visible;
            TxtUpdate.Text = _en ? "Update Available" : "有可用更新";
        }

        if (_mod.Thumbnail is not null)
        {
            ImgCover.Source = _mod.Thumbnail;
            FallbackIcon.Visibility = Visibility.Collapsed;
        }

        if (_mod.HasTags)
        {
            TagsList.ItemsSource = _mod.Tags;
            TagsList.Visibility = Visibility.Visible;
        }

        if (_mod.Subscriptions > 0)
        {
            TxtSubsCount.Text = _mod.Subscriptions >= 10000
                ? $"{_mod.Subscriptions / 10000.0:F1}w"
                : $"{_mod.Subscriptions:N0}";
            LblSubs.Text = _en ? "Subscriptions" : "订阅数";
            SubsCard.Visibility = Visibility.Visible;
        }

        // Universal metadata strip
        LblModId.Text = ResolveIdLabel();
        BtnCopyIdInline.Content = _cleanId;
        BtnCopyIdInline.ToolTip = _en ? $"Click to copy: {_cleanId}" : $"点击复制：{_cleanId}";

        LblEntryFile.Text = _en ? "Primary File" : "主文件 / 入口";
        var entry = _mod.PrimaryFilename;
        TxtEntryFile.Text = entry;
        TxtEntryFile.ToolTip = entry;

        LblSize.Text = _en ? "Size / Files" : "大小 / 文件数";
        string sizeStr = FormatSize(_mod.SizeBytes);
        TxtSizeFiles.Text = _mod.FileCount > 0
            ? (_en ? $"{sizeStr} · {_mod.FileCount} files" : $"{sizeStr} · {_mod.FileCount} 个文件")
            : sizeStr;

        LblUpdated.Text = _en ? "Last Updated" : "最近更新";
        TxtUpdated.Text = _mod.TimeUpdatedText;

        // Warnings / dependencies
        if (_mod.HasMissingDependencies)
        {
            BannerMissingDeps.Visibility = Visibility.Visible;
            TxtMissingDeps.Text = _mod.MissingDepsWarning;
        }
        if (_mod.HasSyncIssue)
        {
            BannerSyncIssue.Visibility = Visibility.Visible;
            TxtSyncIssue.Text = (_en ? "Sync issue: " : "同步异常：") + _mod.SyncIssueTooltip;
        }
        var deps = _mod.DependenciesSummary;
        if (!string.IsNullOrWhiteSpace(deps) && deps != "无" && deps != "None")
        {
            BannerDepsInfo.Visibility = Visibility.Visible;
            TxtDepsInfo.Text = (_en ? "Dependencies: " : "前置依赖：") + deps;
        }

        LblDescTitle.Text = _en ? "Description" : "详细介绍";
        BtnCopyBody.Content = _en ? "Copy Text" : "复制正文";
        RefreshDescriptionView();

        BtnHomepage.Content = Loc.Instance.BtnViewHomepage;
        BtnHomepage.IsEnabled = _onOpenHomepage is not null && _mod.WebUrl is not null;
        BtnHomepage.ToolTip = _mod.WebUrl;

        BtnOpenLocation.Content = _en ? "Open Location" : "打开所在位置";
        BtnOpenLocation.IsEnabled = _onOpenLocation is not null && !string.IsNullOrWhiteSpace(_mod.Info.WsDir);
        BtnOpenLocation.ToolTip = _mod.Info.WsDir;

        BtnCopyIdBottom.Content = _en ? $"Copy {ResolveIdLabel()}" : $"复制{ResolveIdLabel()}";
        BtnClose.Content = Loc.Instance.BtnClose;
    }

    private void RefreshDescriptionView()
    {
        bool hasDesc = _mod.HasRealDescription;
        TxtDescription.Text = hasDesc
            ? _mod.DisplayDescription
            : (_en ? "No description available for this mod." : "该 Mod 暂无详细介绍。");
        TxtDescription.Foreground = (Brush)FindResource(hasDesc ? "TextPrimaryBrush" : "TextMutedBrush");

        BtnTranslate.IsEnabled = hasDesc && !_isTranslating;
        BtnTranslate.Content = _mod.ShowTranslated && !string.IsNullOrWhiteSpace(_mod.TranslatedDescription)
            ? (_en ? "Show Original" : "显示原文")
            : (_en ? "Translate" : "翻译");
        BtnCopyBody.IsEnabled = hasDesc;

        if (_mod.ShowTranslated && !string.IsNullOrWhiteSpace(_mod.TranslatedDescription))
        {
            PillLangState.Visibility = Visibility.Visible;
            TxtLangState.Text = _en ? "Translated" : "已翻译";
        }
        else
        {
            PillLangState.Visibility = Visibility.Collapsed;
        }
    }

    private async void Translate_Click(object sender, RoutedEventArgs e)
    {
        if (_isTranslating || !_mod.HasRealDescription) return;

        if (!string.IsNullOrWhiteSpace(_mod.TranslatedDescription))
        {
            _mod.ShowTranslated = !_mod.ShowTranslated;
            TxtDescStatus.Text = "";
            RefreshDescriptionView();
            return;
        }

        _isTranslating = true;
        BtnTranslate.IsEnabled = false;
        TxtDescStatus.Foreground = (Brush)FindResource("AccentBrush");
        TxtDescStatus.Text = _en ? "Translating..." : "正在翻译...";
        try
        {
            _mod.TranslatedDescription = await TextTranslatorService.TranslateAsync(
                _mod.OriginalDescription,
                UiSettings.Load().TranslateTargetCode);
            _mod.ShowTranslated = true;
            TxtDescStatus.Text = "";
        }
        catch (Exception ex)
        {
            TxtDescStatus.Foreground = (Brush)FindResource("WarningTextBrush");
            TxtDescStatus.Text = _en ? $"Failed: {ex.Message}" : $"翻译失败：{ex.Message}";
        }
        finally
        {
            _isTranslating = false;
            RefreshDescriptionView();
        }
    }

    private void CopyId_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_cleanId);
            BtnCopyIdInline.Content = _en ? $"{_cleanId} (Copied)" : $"{_cleanId} ✓";
            _onNotify?.Invoke(ToastKind.Info, _en ? $"Copied: {_cleanId}" : $"已复制：{_cleanId}");
        }
        catch { }
    }

    private void CopyBody_Click(object sender, RoutedEventArgs e)
    {
        if (!_mod.HasRealDescription) return;
        try
        {
            Clipboard.SetText(_mod.DisplayDescription);
            TxtDescStatus.Foreground = (Brush)FindResource("SuccessBrush");
            TxtDescStatus.Text = _en ? "Copied ✓" : "已复制 ✓";
        }
        catch { }
    }

    private void Homepage_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _onOpenHomepage?.Invoke();
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e) => _onOpenLocation?.Invoke();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB" };
        double size = bytes;
        int idx = 0;
        while (size >= 1024 && idx < units.Length - 1) { size /= 1024; idx++; }
        return $"{size:F2} {units[idx]}";
    }
}