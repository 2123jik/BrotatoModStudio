using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;

namespace BrotatoModManager.UI.Views;

public partial class ModDetailsWindow : Window
{
    private readonly ModDetailModel _model;
    private readonly Action? _onOpenHomepage;
    private readonly Action? _onOpenLocation;
    private readonly Action<ToastKind, string>? _onNotify;
    private readonly bool _en;
    private bool _isTranslating;

    public ModDetailsWindow(
        InstalledModRow mod,
        Action? onOpenHomepage = null,
        Action? onOpenLocation = null,
        Action<ToastKind, string>? onNotify = null)
        : this(ModDetailModel.FromInstalled(mod), onOpenHomepage, onOpenLocation, onNotify) { }

    public ModDetailsWindow(
        ModDetailModel model,
        Action? onOpenHomepage = null,
        Action? onOpenLocation = null,
        Action<ToastKind, string>? onNotify = null)
    {
        InitializeComponent();
        _model = model;
        _onOpenHomepage = onOpenHomepage;
        _onOpenLocation = onOpenLocation;
        _onNotify = onNotify;
        _en = Loc.Instance.IsEnglish;

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
        Populate();
    }

    private void Populate()
    {
        Title = $"{_model.Title} - Workshop Studio";

        TxtTitle.Text = _model.Title;
        TxtAuthor.Text = _en ? $"by {_model.Author}" : $"作者：{_model.Author}";

        TxtStatus.Text = _model.StatusText;
        if (!_model.IsStatusPositive)
        {
            PillStatus.Background = (Brush)FindResource("BgElevatedBrush");
            TxtStatus.Foreground = (Brush)FindResource("TextMutedBrush");
        }

        TxtVersion.Text = _model.VersionText;
        TxtSource.Text = _model.SourceLabel;

        if (!string.IsNullOrWhiteSpace(_model.CompatBadge))
        {
            TxtCompatBadge.Text = _model.CompatBadge;
            PillCompat.Visibility = Visibility.Visible;
        }

        if (_model.HasUpdate)
        {
            PillUpdate.Visibility = Visibility.Visible;
            TxtUpdate.Text = _en ? "Update Available" : "有可用更新";
        }

        if (_model.Thumbnail is not null)
        {
            ImgCover.Source = _model.Thumbnail;
            FallbackIcon.Visibility = Visibility.Collapsed;
        }

        if (_model.Tags.Count > 0)
        {
            TagsList.ItemsSource = _model.Tags;
            TagsList.Visibility = Visibility.Visible;
        }

        if (_model.Subscriptions > 0)
        {
            TxtSubsCount.Text = _model.Subscriptions >= 10000
                ? $"{_model.Subscriptions / 10000.0:F1}w"
                : $"{_model.Subscriptions:N0}";
            LblSubs.Text = _en ? "Subscriptions" : "订阅数";
            SubsCard.Visibility = Visibility.Visible;
        }

        LblModId.Text = _model.IdLabel;
        BtnCopyIdInline.Content = _model.CleanId;
        BtnCopyIdInline.ToolTip = _en ? $"Click to copy: {_model.CleanId}" : $"点击复制：{_model.CleanId}";

        LblEntryFile.Text = _en ? "Primary File" : "主文件 / 入口";
        TxtEntryFile.Text = _model.PrimaryFilename;
        TxtEntryFile.ToolTip = _model.PrimaryFilename;

        LblSize.Text = _en ? "Size / Files" : "大小 / 文件数";
        string sizeStr = FormatSize(_model.SizeBytes);
        TxtSizeFiles.Text = _model.FileCount > 0
            ? (_en ? $"{sizeStr} · {_model.FileCount} files" : $"{sizeStr} · {_model.FileCount} 个文件")
            : sizeStr;

        LblUpdated.Text = _en ? "Last Updated" : "最近更新";
        TxtUpdated.Text = _model.LastUpdatedText;

        if (!string.IsNullOrWhiteSpace(_model.MissingDepsWarning))
        {
            BannerMissingDeps.Visibility = Visibility.Visible;
            TxtMissingDeps.Text = _model.MissingDepsWarning;
        }
        if (!string.IsNullOrWhiteSpace(_model.SyncIssueWarning))
        {
            BannerSyncIssue.Visibility = Visibility.Visible;
            TxtSyncIssue.Text = _model.SyncIssueWarning;
        }
        if (!string.IsNullOrWhiteSpace(_model.DependenciesText))
        {
            BannerDepsInfo.Visibility = Visibility.Visible;
            TxtDepsInfo.Text = (_en ? "Dependencies: " : "前置依赖：") + _model.DependenciesText;
        }

        LblDescTitle.Text = _en ? "Description" : "详细介绍";
        BtnRetranslate.Content = Loc.Instance.BtnRetranslate;
        BtnCopyBody.Content = _en ? "Copy Text" : "复制正文";
        RefreshDescriptionView();

        BtnHomepage.Content = Loc.Instance.BtnViewHomepage;
        BtnHomepage.IsEnabled = _onOpenHomepage is not null && _model.WebUrl is not null;
        BtnHomepage.ToolTip = _model.WebUrl;

        BtnOpenLocation.Content = _en ? "Open Location" : "打开所在位置";
        BtnOpenLocation.IsEnabled = _onOpenLocation is not null && !string.IsNullOrWhiteSpace(_model.LocalLocationPath);
        BtnOpenLocation.ToolTip = _model.LocalLocationPath;

        BtnCopyIdBottom.Content = _en ? $"Copy {_model.IdLabel}" : $"复制{_model.IdLabel}";
        BtnClose.Content = Loc.Instance.BtnClose;
    }

    private void RefreshDescriptionView()
    {
        bool hasDesc = _model.HasDescription;
        TxtDescription.Text = hasDesc
            ? _model.ActiveDescription
            : (_en ? "No description available for this mod." : "该 Mod 暂无详细介绍。");
        TxtDescription.Foreground = (Brush)FindResource(hasDesc ? "TextPrimaryBrush" : "TextMutedBrush");

        BtnTranslate.IsEnabled = hasDesc && !_isTranslating;
        BtnTranslate.Content = _model.ShowTranslated && !string.IsNullOrWhiteSpace(_model.TranslatedDescription)
            ? (_en ? "Show Original" : "显示原文")
            : (_en ? "Translate" : "翻译");
        bool hasTrans = !string.IsNullOrWhiteSpace(_model.TranslatedDescription);
        BtnRetranslate.Visibility = hasDesc && hasTrans ? Visibility.Visible : Visibility.Collapsed;
        BtnRetranslate.IsEnabled = hasDesc && hasTrans && !_isTranslating;
        BtnCopyBody.IsEnabled = hasDesc;

        if (_model.ShowTranslated && !string.IsNullOrWhiteSpace(_model.TranslatedDescription))
        {
            PillLangState.Visibility = Visibility.Visible;
            TxtLangState.Text = _en ? "Translated" : "已翻译";
        }
        else
        {
            PillLangState.Visibility = Visibility.Collapsed;
        }
    }

    private async void Translate_Click(object sender, RoutedEventArgs e) => await RunTranslateAsync(forceRefresh: false);
    private async void Retranslate_Click(object sender, RoutedEventArgs e) => await RunTranslateAsync(forceRefresh: true);

    private async Task RunTranslateAsync(bool forceRefresh)
    {
        if (_isTranslating || !_model.HasDescription) return;

        if (!forceRefresh && !string.IsNullOrWhiteSpace(_model.TranslatedDescription))
        {
            _model.ShowTranslated = !_model.ShowTranslated;
            _model.SyncTranslationToBacking();
            TxtDescStatus.Text = "";
            RefreshDescriptionView();
            return;
        }

        _isTranslating = true;
        BtnTranslate.IsEnabled = false;
        BtnRetranslate.IsEnabled = false;
        TxtDescStatus.Foreground = (Brush)FindResource("AccentBrush");
        TxtDescStatus.Text = _en ? "Translating..." : "正在翻译...";
        try
        {
            _model.TranslatedDescription = await TextTranslatorService.TranslateAsync(
                _model.OriginalDescription,
                UiSettings.Load().TranslateTargetCode,
                forceRefresh: forceRefresh);
            _model.ShowTranslated = true;
            _model.SyncTranslationToBacking();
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
            Clipboard.SetText(_model.CleanId);
            BtnCopyIdInline.Content = _en ? $"{_model.CleanId} (Copied)" : $"{_model.CleanId} ✓";
            _onNotify?.Invoke(ToastKind.Info, _en ? $"Copied: {_model.CleanId}" : $"已复制：{_model.CleanId}");
        }
        catch { }
    }

    private void CopyBody_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.HasDescription) return;
        try
        {
            Clipboard.SetText(_model.ActiveDescription);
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