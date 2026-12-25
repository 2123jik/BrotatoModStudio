# Workshop Studio (`bmod`) — 学习版创意工坊 Mod 启动器

专为 **Goldberg (`gbe_fork` / ColdClientLoader) 学习版封装游戏** 打造的桌面 Mod 管理器（针对 **《Brotato / 土豆兄弟》** 做了深度兼容与安全保护）。

你不需要懂任何模拟器配置文件，也不用手动找文件夹，只需要知道**“游戏放哪”**和**“怎么拖进去”**就够了。

---

## 一、先看这一条：学习版游戏放在哪个文件夹最方便？

很多 Mod 不生效、存档丢失、软件报没权限，**80% 是游戏放错地方了**。

### ✅ 最推荐的位置
放到**非 C 盘的纯英文短路径根目录**，例如：
* `D:\Games\Brotato`
* `E:\Game\Brotato.v1.2.0.7`

### ❌ 尽量避开的 3 个坑位
1. **别放 `C:\Program Files` 或 `C:\Program Files (x86)`**：Windows 对这两个目录有严格写入保护，工具改写配置或解压 Mod 很容易没权限。
2. **别放 `桌面 (Desktop)`、`下载` 或 `OneDrive` 同步文件夹**：一方面路径常带中文用户名，另一方面网盘实时同步会锁定文件，导致启动或打补丁失败。
3. **别套娃解压**：解压后确认文件夹里直接就能看到游戏程序和 `steam_settings`（不要出现 `D:\Downloads\Brotato\Brotato\Brotato.exe` 套好几层、或者还在压缩包预览里直接运行）。

> 💡 **顺便科普**：像《Brotato》的游戏本体和存档是分开的（存档在 `C:\Users\你的用户名\AppData\Roaming\Brotato`），所以游戏文件夹大胆放 `D:\Games\Brotato` 就行，以后游戏更新覆盖本体也不会丢存档。

---

## 二、30 秒看懂：学习版到底怎么读取 Mod？

很多人习惯性以为“把 `.zip` 丢进某个 `mods` 文件夹就能玩”，结果进游戏啥也没有。原因在于 **Goldberg 学习版模拟 Steam 创意工坊需要同时对齐 4 件事**：

```text
启动必须走加载器（ColdClientLoader / 启动器）
   ├── 读取配置：steam_settings\mods.json         （告诉游戏有哪些 Mod、文件名和大小）
   ├── 挂载内容：steam_settings\mods\<ModID>\     （模拟器实际映射出来的工坊目录）
   ├── 同步副本：steamapps\workshop\content\<AppID>\<ModID>\
   └── 包内规范：压缩包里必须符合游戏加载器规范（例如 Brotato 要求 mods-unpacked/<作者-名称>/manifest.json）