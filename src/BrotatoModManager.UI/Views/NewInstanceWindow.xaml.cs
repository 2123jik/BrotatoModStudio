using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BrotatoModCli;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;

namespace BrotatoModManager.UI.Views;

public partial class NewInstanceWindow : Window
{
    private sealed record CloneChoice(InstanceCardRow Row)
    {
        public override string ToString() => $"{Row.Name} ({Row.ModCount} mods)";
    }

    private sealed record RecentColChoice(WorkshopCollectionSummary Summary)
    {
        public override string ToString() => Summary.ModCount > 0
            ? $"{Summary.Title} ({Summary.ModCount} mods · {Summary.CollectionId})"
            : $"{Summary.Title} (ID: {Summary.CollectionId})";
    }

    private readonly IReadOnlyList<InstanceCardRow> _existingInstances;
    private readonly int _currentEnabledCount;
    private WorkshopCollectionDetails? _resolvedCollection;
    private bool _userEditedName;

    public string ResultName { get; private set; } = "";
    public string ResultNotes { get; private set; } = "";
    public string? ResultCollectionId { get; private set; }
    public string? ResultCoverUrl { get; private set; }
    public List<string> ResultModIds { get; private set; } = new();
    public bool ResultCloneFromCurrent { get; private set; }
    public bool ResultAutoInstallMissing { get; private set; }

    public NewInstanceWindow(IReadOnlyList<InstanceCardRow> existingInstances, int currentEnabledCount, bool allowSteamCollections = true)
    {
        InitializeComponent();
        _existingInstances = existingInstances;
        _currentEnabledCount = currentEnabledCount;

        bool en = Loc.Instance.IsEnglish;
        Title = en ? "New Instance" : "新建实例";
        LblName.Text = en ? "Name" : "名称";
        LblNotes.Text = en ? "Notes" : "备注";
        NotesBox.Tag = en ? "Optional..." : "可选...";

        RbFromCurrent.Content = en ? "From Active Mods" : "基于当前已启用 Mod";
        RbBlank.Content = en ? "Blank (Vanilla)" : "空白实例 (纯净原版)";
        RbClone.Content = en ? "Clone Existing" : "复制已有实例";
        RbCollection.Content = en ? "Steam Collection" : "从 Steam 合集导入";
        if (!allowSteamCollections) RbCollection.Visibility = Visibility.Collapsed;

        TxtCurrentTitle.Text = en ? $"Snapshot Current Active Mods ({currentEnabledCount})" : $"基于当前已启用的 {currentEnabledCount} 个 Mod 创建";
        TxtCurrentDesc.Text = en
            ? "Saves your currently enabled mod setup into a new independent instance so you can switch back anytime."
            : "把当前已勾选启用的这组 Mod 保存为一个独立整合包实例，后续可随时与其他流派一键切换。";

        TxtBlankTitle.Text = en ? "Blank Vanilla Instance (0 Mods)" : "空白纯净原版实例（0 个 Mod）";
        TxtBlankDesc.Text = en
            ? "Switching to this instance disables all mods temporarily without deleting anything from disk."
            : "切换到该实例时会自动临时禁用所有 Mod，方便体验纯净原版或从零搭配新整合包（不会删除文件）。";

        LblPickClone.Text = en ? "Select an instance to duplicate:" : "选择要复制的现有实例：";
        ColInputBox.Tag = en ? "Paste Steam Collection URL or ID..." : "粘贴 Steam 合集链接或数字 ID...";
        BtnResolveCol.Content = en ? "Resolve" : "解析合集";
        ChkAutoDownloadMissing.Content = en ? "Automatically install missing mods from this collection" : "创建后自动下载安装本地缺失的工坊 Mod";

        BtnCreate.Content = en ? "OK" : "创建";
        BtnCancel.Content = en ? "Cancel" : "取消";
        TxtBottomHint.Text = en ? "Switch instances anytime without duplicating game files." : "共享游戏本体目录，极速隔离切换整合包。";

        CloneListBox.ItemsSource = _existingInstances.Select(r => new CloneChoice(r)).ToList();
        if (_existingInstances.Count > 0) CloneListBox.SelectedIndex = 0;

        var recents = RecentCollectionsCacheService.LoadAll();
        RecentColListBox.ItemsSource = recents.Select(s => new RecentColChoice(s)).ToList();

        NameBox.Text = en ? $"Modpack {_existingInstances.Count + 1}" : $"整合包 {_existingInstances.Count + 1}";
        NameBox.TextChanged += (_, _) => { if (NameBox.IsKeyboardFocusWithin) _userEditedName = true; };

        SourceInitialized += (_, _) => DarkWindowHelper.Apply(this);
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void Source_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelCurrent is null) return;
        PanelCurrent.Visibility = RbFromCurrent.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelBlank.Visibility = RbBlank.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelClone.Visibility = RbClone.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSteamCollection.Visibility = RbCollection.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CloneListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CloneListBox.SelectedItem is CloneChoice c && !_userEditedName)
            NameBox.Text = $"{c.Row.Name} (Copy)";
    }

    private void RecentColListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecentColListBox.SelectedItem is RecentColChoice c)
        {
            ColInputBox.Text = c.Summary.CollectionId;
            _ = ResolveCollectionAsync(c.Summary.CollectionId);
        }
    }

    private void ColInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ResolveCol_Click(sender, e);
            e.Handled = true;
        }
    }

    private void ResolveCol_Click(object sender, RoutedEventArgs e)
    {
        var raw = ColInputBox.Text.Trim().Trim('"');
        if (!WorkshopDownloader.TryExtractWorkshopId(raw, out var colId))
        {
            TxtColPreviewStatus.Text = Loc.Instance.T("请输入有效的 Steam 合集链接或数字 ID。", "Please enter a valid Steam Collection URL or numeric ID.");
            return;
        }
        _ = ResolveCollectionAsync(colId);
    }

    private async Task ResolveCollectionAsync(string colId)
    {
        BtnResolveCol.IsEnabled = false;
        _resolvedCollection = null;
        TxtColPreviewStatus.Text = Loc.Instance.T($"正在解析合集 {colId}...", $"Resolving collection {colId}...");
        try
        {
            var col = await SteamCollectionService.FetchCollectionAsync(colId, WorkshopMetaCacheService.UpsertRange);
            if (col is null)
            {
                TxtColPreviewStatus.Text = Loc.Instance.T($"ID {colId} 不是有效合集。", $"ID {colId} is not a valid collection.");
                return;
            }

            _resolvedCollection = col;
            if (!_userEditedName) NameBox.Text = col.Title;
            TxtColPreviewStatus.Text = Loc.Instance.T(
                $"已解析：{col.Title}（包含 {col.ChildModIds.Count} 个 Mod）",
                $"Resolved: {col.Title} ({col.ChildModIds.Count} mods)");

            RecentCollectionsCacheService.Upsert(new WorkshopCollectionSummary(
                col.CollectionId, col.Title, null, col.PreviewUrl, col.Description,
                col.Subscriptions, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), col.ChildModIds.Count));
        }
        catch (Exception ex)
        {
            TxtColPreviewStatus.Text = ex.Message;
        }
        finally
        {
            BtnResolveCol.IsEnabled = true;
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            NameBox.Focus();
            return;
        }

        ResultName = name;
        ResultNotes = NotesBox.Text.Trim();

        if (RbFromCurrent.IsChecked == true)
        {
            ResultCloneFromCurrent = true;
            DialogResult = true;
            return;
        }

        if (RbBlank.IsChecked == true)
        {
            ResultModIds = new List<string>();
            DialogResult = true;
            return;
        }

        if (RbClone.IsChecked == true)
        {
            if (CloneListBox.SelectedItem is CloneChoice c)
            {
                ResultModIds = c.Row.Profile.EnabledModIds.ToList();
                ResultCollectionId = c.Row.SourceCollectionId;
                ResultCoverUrl = c.Row.Profile.CoverUrl;
                DialogResult = true;
            }
            return;
        }

        if (RbCollection.IsChecked == true)
        {
            if (_resolvedCollection is null && WorkshopDownloader.TryExtractWorkshopId(ColInputBox.Text.Trim().Trim('"'), out var colId))
                await ResolveCollectionAsync(colId);

            if (_resolvedCollection is null)
            {
                TxtColPreviewStatus.Text = Loc.Instance.T("请先解析一个有效的 Steam 合集。", "Please resolve a valid Steam Collection first.");
                return;
            }

            ResultCollectionId = _resolvedCollection.CollectionId;
            ResultCoverUrl = _resolvedCollection.PreviewUrl;
            ResultModIds = _resolvedCollection.ChildModIds.ToList();
            ResultAutoInstallMissing = ChkAutoDownloadMissing.IsChecked == true;
            DialogResult = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}