# Copilot Code Review Instructions

请始终使用**简体中文**撰写审查评论。

## 项目背景
这是一个 .NET 8 解决方案：
- `WorkshopStudio.Core`：纯 `net8.0` 跨平台核心库（多游戏 Mod 后端：`Goldberg` / `SMAPI` / `tModLoader` / `BepInEx` / `Unreal ~mods`）。
- `BrotatoModCli` (`bmod`)：CLI 入口。
- `BrotatoModManager.UI` (`WorkshopStudio`)：WPF 桌面端（`net8.0-windows` + WebView2）。

## 重点审查维度
1. **编码与跨平台**：所有文本读写必须显式使用 UTF-8（无 BOM）；`WorkshopStudio.Core` 内避免硬编码 Windows 路径分隔符 `\`。
2. **数据安全与幂等性**：检查 `mods.json` / 实例 JSON / 缓存读写是否存在覆盖时间戳（如 `time_updated`）、类型强转崩溃（如 `GetValue<long>()`）或重复 key 导致 `ToDictionary` 抛异常的问题。
3. **WPF 线程与异步**：检查 `async void` / `Dispatcher.BeginInvoke` / `CancellationToken` 是否可能产生未观察异常、UI 线程阻塞或跨线程访问集合。
4. **正则与 URL 解析**：Steam 工坊 URL 必须兼容参数顺序变化（使用 `[?&]id=` 而非 `\?id=`）；BBCode 清洗不要误删普通方括号文本。
5. **多后端一致性**：改动 `GetInstalledMods` / `SetModEnabled` / `DeleteMod` 时，检查所有后端处理器是否保持一致（例如启用目录与 `_bmod_disabled` 的去重）。