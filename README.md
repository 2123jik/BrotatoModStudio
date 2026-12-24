# BrotatoModCli (`bmod`)

通用 Steam 创意工坊 Mod 命令行工具（CLI），主要适配 **土豆兄弟 (Brotato)**，也兼容环世界、僵尸毁灭工程、群星等单机重打包游戏。支持从 Steam 创意工坊下载安装 Mod，或安装本地 zip/文件夹；支持 Goldberg `gbe_fork` 模拟器的 `steam_settings/mods.json` 与本地工坊目录双写入。

## 功能

| 指令 | 说明 |
|------|------|
| `init <游戏目录\|exe>` | 绑定要操作的游戏，自动检测 AppID、模拟器类型与工坊路径 |
| `info [--game <路径>]` | 检测游戏的 AppID、模拟器类型、工坊目录等信息 |
| `install <工坊ID\|URL\|本地zip\|本地文件夹>` | 安装 Mod（支持 `--id`、`--appid`、`--game`） |
| `list [--game <路径>]` | 列出当前游戏已安装的 Mod |
| `remove <ModID\|名称>` | 卸载 Mod（支持 `--game`） |
| `fix-compat <ModID\|all>` | 刷入兼容版本号（仅土豆兄弟，支持 `--game-ver`、`--ml-ver`） |
| `run [--game <路径>]` | 启动游戏 |

## 编译

```bash
dotnet build -c Release
```

输出程序集名为 `bmod`（`BrotatoModCli.csproj` 中 `AssemblyName=bmod`）。建议将发布输出目录加入系统 `PATH`，或直接使用 `dotnet run -- bmod ...`。

## 快速开始

```bash
# 1. 绑定游戏（以土豆兄弟为例）
bmod init "C:\Program Files (x86)\Steam\steamapps\common\Brotato"

# 2. 查看检测信息
bmod info

# 3. 安装工坊 Mod（通过工坊 ID）
bmod install 123456789

# 4. 安装本地 zip / 文件夹
bmod install "C:\Downloads\SomeMod.zip"
bmod install "C:\Downloads\SomeModFolder"

# 5. 列出已安装 Mod
bmod list

# 6. 卸载 Mod
bmod remove 123456789

# 7. 启动游戏
bmod run
```

## 配置

首次 `init` 后，配置会保存到：

```
%APPDATA%\BrotatoModCli\config.json
```

内容示例：

```json
{
  "GameRootPath": "C:\\...\\Brotato",
  "SteamCmdPath": null
}
```

如需指定 SteamCMD 路径，可在 `init` 时传第二个参数，或直接编辑上述配置文件。

## 土豆兄弟兼容性补丁 (`fix-compat`)

土豆兄弟的 Mod 通常包含 `manifest.json`，其中声明了兼容的游戏版本与模加载器版本。若游戏更新后 Mod 显示不兼容，可用：

```bash
# 刷单个 Mod
bmod fix-compat 123456789 --game-ver 1.2.0.7 --ml-ver 1.5.0

# 刷全部已安装 Mod
bmod fix-compat all --game-ver 1.2.0.7
```

该命令会修改 zip 内 `manifest.json` 的 `extra.godot.compatible_game_version` 与 `compatible_mod_loader_version`，并同步到模拟器 `mods` 目录。

## 依赖与环境

- .NET 8 运行时
- SteamCMD（未安装时会自动下载到 `%LOCALAPPDATA%\BrotatoModCli\steamcmd`）
- 网络：访问 Steam Web API 与创意工坊下载

## 注意事项

- 本工具用于单机离线游戏的 Mod 管理，请遵守 Steam 订户协议与游戏版权规定，仅用于个人学习与备份目的。
- `install` 对本地文件夹会原样复制；对 zip 会尝试标准化为土豆兄弟的 `mods-unpacked/<Namespace-Name>/manifest.json` 结构。
- 部分创意工坊物品禁止匿名下载，若 SteamCMD 失败，请尝试手动下载 zip 后用 `install <本地zip>` 安装。

## 许可

本项目为个人工具，未附带特定开源协议。