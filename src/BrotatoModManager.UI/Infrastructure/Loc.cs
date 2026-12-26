namespace BrotatoModManager.UI.Infrastructure;

public sealed class Loc : ObservableObject
{
    public static Loc Instance { get; } = new();
    private bool _en;
    private Loc() => _en = UiSettings.Load().IsEnglish;

    public bool IsEnglish => _en;
    public void RefreshFromSettings(UiSettings settings) { _en = settings.IsEnglish; OnPropertyChanged(string.Empty); }
    public string T(string zh, string en) => _en ? en : zh;

    public string NavLogs => T("日志", "Logs");
    public string NavInstances => T("实例", "Instances");
    public string NavMods => T("Mod", "Mods");
    public string NavSettings => T("设置", "Settings");

    public string BtnBindDir => T("绑定游戏", "Bind Game");
    public string LangBadge => T("中 / EN", "EN / 中");
    public string BtnLaunch => T("启动", "Launch");
    public string BtnKill => T("结束进程", "Kill");
    public string BtnClose => T("关闭", "Close");

    public string ColName => T("名称", "Name");
    public string ColVersion => T("版本", "Version");
    public string ColModified => T("最近修改", "Last Modified");
    public string ColSource => T("托管来源", "Provider");
    public string ColSize => T("大小", "Size");
    public string ColPublished => T("发布时间", "Published");
    public string ColUpdated => T("更新时间", "Updated");

    public string BtnDownloadMod => T("下载 Mod", "Download Mods");
    public string BtnCheckUpdates => T("检查更新", "Check Updates");
    public string BtnFixCompat => T("修补兼容", "Patch Compat");
    public string BtnAddFiles => T("添加文件", "Add File");
    public string BtnDelete => T("删除", "Delete");
    public string BtnEnable => T("启用", "Enable");
    public string BtnDisable => T("禁用", "Disable");
    public string BtnViewHomepage => T("查看主页", "View Homepage");
    public string BtnExportList => T("导出列表", "Export List");
    public string BtnWsFolder => T("Mod 目录", "Mods Folder");
    public string BtnEmuFolder => T("配置 / 日志目录", "Config / Logs");

    public string SearchHint => T("搜索...", "Search...");
    public string FilterAll => T("全部", "All");
    public string FilterEnabled => T("已启用", "Enabled");
    public string FilterDisabled => T("已禁用", "Disabled");
    public string FilterIssues => T("异常", "Issues");

    public string LabelBy => T(" by ", " by ");
    public string BtnTranslate => T("翻译", "Translate");
    public string BtnOriginal => T("原文", "Original");
    public string BtnFullDesc => T("完整介绍", "Full Info");
    public string TipClickCopy => T("点击复制", "Click to copy");

    public string DlWindowTitle => T("下载 Mod - Workshop Studio", "Download Mods - Workshop Studio");
    public string DlTabWorkshop => T("网页浏览", "Web Browser");
    public string DlTabBatch => T("链接 / 批量导入", "URL / Batch");
    public string DlTabCache => T("本地缓存", "Local Cache");
    public string DlInstallSelected => T("安装选中项", "Install Selected");
    public string DlInstallPage => T("安装此页 Mod", "Install This Mod");
    public string DlBadgeInstalled => T("[已安装]", "[Installed]");
    public string DlPasteHint => T("每行一个：工坊链接、数字 ID 或本地 .zip / .pak / .tmod / 文件夹路径...", "One per line: Workshop URL, ID, or local .zip / .pak / .tmod / folder...");

    public string BtnAutoFix => T("一键修复", "Auto Fix");
    public string AlertNeedFix => T("检测到目录未同步或游戏崩溃禁用锁，点击右侧自动修复", "Sync issue or crash lock detected");

    public string TitleSettings => T("语言、路径与安全策略", "Language, Paths & Policies");
    public string BtnSaveSettings => T("保存设置", "Save");
    public string LabelUiLanguage => T("界面与工坊语言", "Language");
    public string LabelSteamCmdPath => T("SteamCMD 路径", "SteamCMD Path");
    public string PlaceholderSteamCmd => T("留空使用 AppData 内置路径...", "Leave empty for AppData default...");
    public string BtnBrowse => T("浏览...", "Browse...");
    public string LabelDefaultCompat => T("默认兼容版本号", "Default Game Ver");
    public string LabelBlockedExts => T("拦截扩展名列表", "Blocked Extensions");
    public string CheckSafetyScan => T("安装前安全扫描拦截可疑后缀", "Scan & block risky files before install");
    public string CheckHideWebHeader => T("网页内隐藏 Steam 顶栏", "Hide Steam header in browser");
    public string CheckForceRunning => T("运行中强制允许文件操作", "Force file ops while game running");
    public string CheckKeepLogs => T("启动保留旧 godot.log", "Keep old godot.log on launch");
    public string SectionMaintenance => T("故障维护（通常无需操作）", "Maintenance (Rarely Needed)");
    public string BtnRunQuickFix => T("检查并修复目录同步", "Verify & Repair Sync");
    public string BtnRestoreBackup => T("还原上次 mods.json", "Restore mods.json");
    public string BtnMigrateLegacy => T("迁入禁用列表", "Migrate Old Trash");
    public string BtnCleanLegacy => T("清空旧回收站", "Clear Old Trash");

    public string TitleTerminalLog => T("终端输出", "Terminal");
    public string CtxCopyLine => T("复制选中行", "Copy Line");
    public string CtxCopyAllLogs => T("复制全部", "Copy All");
    public string CtxClearLogs => T("清空日志", "Clear");
    public string BtnOpenGameDir => T("打开游戏目录", "Game Folder");
    public string StatusReady => T("就绪", "Ready");
    public string StatusRunning => T("运行中", "Running");
    public string StatusStopped => T("未运行", "Stopped");
    public string StatusUnbound => T("未绑定", "Unbound");
    public string HintDragDrop => T("松开鼠标安装 Mod (.zip / .pak / .tmod / 文件夹)", "Drop .zip / .pak / .tmod / folder to install");
    public string MetaCompat => T(" · 兼容: ", " · Compat: ");
    public string MetaDeps => T(" · 依赖: ", " · Deps: ");
    public string DlOpenExternal => T("浏览器打开", "Open in Browser");
    public string DlReload => T("刷新", "Reload");
    public string DlRateLimitTitle => T("Steam 网页端触发限流（请求过多 / 429）", "Steam Web Rate Limited (429)");
    public string DlRateLimitDesc => T("常见于共享代理节点或未登录高频访问；下方已通过官方 API 获取该 Mod 详情，且仍可直接点击右下角安装。", "Common on shared proxies or unauthenticated traffic. Official API metadata is shown below, and you can still install directly.");
    public string DlRetryWeb => T("重试加载网页", "Retry");
    public string DlOpenSteamClient => T("用 Steam 客户端打开", "Open in Steam");

    public string DlTabCollections => T("Steam 合集", "Collections");
    public string DlColSearchHint => T("搜索合集关键词，或粘贴 Steam 合集链接 / ID...", "Search collections, or paste Steam Collection URL / ID...");
    public string DlColLoad => T("查找 / 解析", "Load");
    public string DlColBrowseWeb => T("逛合集广场", "Browse All");
    public string DlColOpenPage => T("打开此合集网页", "Open Page");
    public string DlColSortTrend => T("热门合集", "Trending");
    public string DlColSortSubs => T("最多订阅", "Most Subscribed");
    public string DlColSortRecent => T("最新发布", "Most Recent");
    public string DlColSortRated => T("最高评分", "Top Rated");
    public string DlColSelectNew => T("仅选未安装", "Uninstalled Only");
    public string DlColSelectAll => T("全选", "Select All");
    public string DlColSelectNone => T("清空", "Clear");
    public string DlColEmptyTitle => T("选择或解析一个 Steam 合集", "Select or Load a Steam Collection");
    public string DlColEmptyHint => T("从左侧选择合集，或在上方直接输入 Steam 合集链接 / ID（类似 MC 整合包一键勾选批量安装）", "Pick a collection on the left, or paste a Steam Collection URL / ID above to batch install.");
    public string DlColOpenCollection => T("打开合集安装", "Open Collection");
    public string DlColInstallChecked => T("安装选中 Mod", "Install Selected");
    public string DlBtnMyCollections => T("我的合集", "My Collections");
    public string DlBtnCreateCollection => T("+ 新建合集", "+ New Collection");
    public string DlBtnUploadLocal => T("↑ 上传本地 Mod", "↑ Upload Local");
    public string DlBtnSteamLogin => T("登录 Steam", "Steam Login");

    public string InstTitle => T("本地实例 / 整合包", "Instances / Modpacks");
    public string InstBtnNew => T("+ 新建实例", "+ Add Instance");
    public string InstBtnSwitch => T("切换为此实例", "Activate");
    public string InstBtnSwitchLaunch => T("切换并启动", "Activate & Launch");
    public string InstBtnManageMods => T("编辑 Mod", "Edit Mods");
    public string InstBtnInstallMissing => T("补全缺失工坊 Mod", "Install Missing");
    public string InstBtnDuplicate => T("复制", "Copy");
    public string InstBtnRename => T("重命名", "Rename");
    public string InstBtnExport => T("导出", "Export");
    public string InstBtnImport => T("导入", "Import");
    public string InstBadgeActive => T("当前使用", "ACTIVE");
    public string DlColActionsMenu => T("我的合集 ▾", "My Collections ▾");

    public string SectionTranslation => T("AI 翻译（可选 · OpenAI 兼容，失败自动回退免费机翻）", "AI Translation (Optional · OpenAI-compatible, falls back to free MT)");
    public string LabelAiBaseUrl => T("Base URL", "Base URL");
    public string LabelAiApiKey => T("API Key", "API Key");
    public string LabelAiModel => T("模型名", "Model");
    public string BtnTestAiTranslate => T("测试连接", "Test");
    public string PlaceholderAiUrl => T("例如 https://ai-gateway.kilo.ai/api/v1（留空用免费机翻）", "e.g. https://ai-gateway.kilo.ai/api/v1 (empty = free MT)");
    public string PlaceholderAiKey => T("仅存本地（本地 Ollama 可留空）", "Stored locally (optional for local Ollama)");
    public string PlaceholderAiModel => T("例如 google/gemma-4-26b-a4b-it:free", "e.g. google/gemma-4-26b-a4b-it:free");
    public string BtnRetranslate => T("重译", "Retranslate");
}
