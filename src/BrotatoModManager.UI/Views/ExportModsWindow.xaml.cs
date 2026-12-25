using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using BrotatoModManager.UI.Infrastructure;
using BrotatoModManager.UI.Models;
using Microsoft.Win32;

namespace BrotatoModManager.UI.Views;

public partial class ExportModsWindow : Window
{
    private readonly List<InstalledModRow> _all;
    private readonly List<InstalledModRow> _filtered;
    private readonly List<InstalledModRow> _selected;
    private readonly string _appId;
    private readonly bool _en;

    public string? ResultMessage { get; private set; }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public ExportModsWindow(
        List<InstalledModRow> all,
        List<InstalledModRow> filtered,
        List<InstalledModRow> selected,
        string appId)
    {
        InitializeComponent();
        _all = all;
        _filtered = filtered;
        _selected = selected;
        _appId = appId;
        _en = Loc.Instance.IsEnglish;

        SourceInitialized += (_, _) =>
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            }
            catch { }
        };

        Title = _en ? "Export Mod List" : "导出 Mod 列表";
        LblScope.Text = _en ? "Scope" : "导出范围";
        LblFormat.Text = _en ? "Format" : "导出格式";

        int enabledCount = _all.Count(m => m.IsEnabled);
        RbEnabled.Content = _en ? $"Enabled ({enabledCount})" : $"仅已启用 ({enabledCount})";
        RbAll.Content = _en ? $"All ({_all.Count})" : $"全部已安装 ({_all.Count})";
        RbSelected.Content = _en ? $"Selected ({_selected.Count})" : $"当前选中 ({_selected.Count})";
        RbFiltered.Content = _en ? $"Filtered ({_filtered.Count})" : $"当前筛选 ({_filtered.Count})";

        RbSelected.IsEnabled = _selected.Count > 0;
        RbFiltered.IsEnabled = _filtered.Count > 0;

        RbTxt.Content = _en ? "Checklist (.txt)" : "清单文本 (.txt)";
        RbMd.Content = _en ? "Markdown (.md)" : "Markdown 表格 (.md)";
        RbIds.Content = _en ? "URLs / IDs (.txt)" : "纯链接 / ID (.txt)";
        RbJson.Content = "JSON (.json)";

        BtnCopy.Content = _en ? "Copy" : "复制";
        BtnSave.Content = _en ? "Save File..." : "保存文件...";
        BtnCancel.Content = _en ? "Cancel" : "取消";

        UpdateSummary();
    }

    private List<InstalledModRow> GetTargetRows()
    {
        if (RbEnabled.IsChecked == true) return _all.Where(m => m.IsEnabled).ToList();
        if (RbSelected.IsChecked == true) return _selected;
        if (RbFiltered.IsChecked == true) return _filtered;
        return _all;
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (TxtSummary is not null) UpdateSummary();
    }

    private void UpdateSummary()
    {
        var count = GetTargetRows().Count;
        TxtSummary.Text = _en ? $"Will export {count} mod(s)" : $"将导出 {count} 个 Mod";
        BtnCopy.IsEnabled = count > 0;
        BtnSave.IsEnabled = count > 0;
    }

    private (string Content, string Ext, string Filter) BuildExport()
    {
        var rows = GetTargetRows();

        if (RbJson.IsChecked == true)
        {
            var payload = rows.Select(m => new
            {
                modId = m.ModId,
                title = m.Title,
                author = m.Author,
                version = m.ManifestVersion,
                enabled = m.IsEnabled,
                source = m.SourceLabel,
                url = m.WebUrl
            });
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            return (json, ".json", "JSON (*.json)|*.json");
        }

        if (RbIds.IsChecked == true)
        {
            var lines = rows.Select(m => !string.IsNullOrWhiteSpace(m.WebUrl) ? m.WebUrl : m.ModId);
            return (string.Join(Environment.NewLine, lines), ".txt", "Text (*.txt)|*.txt");
        }

        if (RbMd.IsChecked == true)
        {
            var sb = new StringBuilder();
            sb.AppendLine("| Status | Name | Version | Source | ID / Link |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (var m in rows)
            {
                var status = m.IsEnabled ? "ON" : "OFF";
                var name = m.Title.Replace("|", "\\|");
                var ver = m.ManifestVersion.Replace("|", "\\|");
                var idCell = !string.IsNullOrWhiteSpace(m.WebUrl) ? $"[{m.ModId}]({m.WebUrl})" : m.ModId;
                sb.AppendLine($"| {status} | {name} | {ver} | {m.SourceLabel} | {idCell} |");
            }
            return (sb.ToString(), ".md", "Markdown (*.md)|*.md");
        }

        {
            var sb = new StringBuilder();
            foreach (var m in rows)
                sb.AppendLine($"[{(m.IsEnabled ? "x" : " ")}] {m.Title} ({m.ManifestVersion}) - {m.SourceLabel}: {m.ModId}");
            return (sb.ToString(), ".txt", "Text (*.txt)|*.txt");
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var (content, _, _) = BuildExport();
        try
        {
            Clipboard.SetText(content);
            var n = GetTargetRows().Count;
            ResultMessage = _en ? $"Copied {n} mod(s) to clipboard" : $"已复制 {n} 个 Mod 到剪贴板";
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var (content, ext, filter) = BuildExport();
        var dlg = new SaveFileDialog
        {
            FileName = $"mods_{_appId}{ext}",
            Filter = filter + "|All (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        File.WriteAllText(dlg.FileName, content, new UTF8Encoding(false));
        ResultMessage = Path.GetFileName(dlg.FileName);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}