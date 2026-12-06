# 0.6.x — 反编译 / mock 协议服务端（实验性）

[English](README.md) | **简体中文**

不启动真实游戏客户端，直接加载反编译得到的游戏程序集，通过反射与 mock 构造一个无 GUI 的原生无头服务器，并用 `Lidgren.Network` 直接实现星露谷的多人消息层。

> [!WARNING]
> 0.6.x 处于实验阶段，**不建议用于生产环境**。它依赖游戏内部实现，游戏更新后极易失效，并且缺少完整的游戏逻辑（农业、季节、NPC、任务、节日等）。

## 原理

- 通过 `HeadlessContentManager` mock 掉 `Texture2D` / `SpriteFont` 等图形资源
- 用 `FormatterServices.GetUninitializedObject` 绕过构造函数与 XNA 图形上下文检查
- 通过反射注入 `Game1` 静态字段、`Multiplayer`、`NullSDKHelper` 等
- 直接基于 `Lidgren.Network` 实现星露谷的信息层协议（握手、传送、广播等）
- 服务端本身没有 GUI，可以在 1 核 / 512 MB 级别的机器上运行

## 快速开始

按本页的构建与发布章节生成对应平台的压缩包并解压，直接运行可执行文件即可——自带 .NET 运行时，目标机器无需安装：

| 平台 | 压缩包 |
| :--- | :--- |
| Windows x64 | `ValleyRain-win-x64.zip` |
| Linux x64 | `ValleyRain-linux-x64.zip` |

- 首次启动会在可执行文件旁生成 `config.json`，可按需修改；游戏资源目录可用 `VALLEY_CONTENT_PATH` 指定。
- 默认监听 `24642/udp`，可用 `--port` 覆盖。
- 控制台输入 `help` 查看指令，`stop`（别名 `shutdown`、`quit`）会保存所有 farmhand、断开客户端并优雅退出。
- 在真实终端中启动会默认进入全屏仪表盘：顶部状态栏（在线人数 / 日期 / 运行时长 / TPS / 内存）、左侧玩家列表、右侧滚动日志、底部命令输入行。`--no-tui` 或 `config.json` 的 `"Console": { "Tui": false }` 可切回纯滚动日志，`--tui` 可强制启用。

仪表盘快捷键：

| 按键 | 作用 |
| :--- | :--- |
| `Enter` / `Tab` / `↑↓` | 执行命令 / 补全命令名 / 命令历史 |
| `F6` | 切换焦点：输入行 → 玩家 → 日志 |
| `F1` | 帮助浮层（列出全部快捷键） |
| `↑↓` / `PgUp` `PgDn` / `Home` `End` | 日志滚动、翻页、跳到首尾（焦点在日志时） |
| `f` | 日志级别过滤循环：INFO → WARN → ERROR → DEBUG |
| 鼠标 | 点击面板切换焦点、点击玩家行选中、滚轮翻动日志 |
| `Ctrl+C` | 保存并退出服务端 |

## 构建

> [!NOTE]
> 普通用户不需要下载 `Content.zip`：请直接到 [服务端发行版](https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/releases?q=v0.) 下载最新压缩包，发布包已内置 `Content`。`Content.zip` 仅面向需要从源码构建的开发者。

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。本仓库不附带游戏资源，请从 `content-*` 标签的 Release 下载与游戏版本匹配的 `Content.zip`（当前为 `1.6.15`）：

```sh
mkdir -p src/ValleyRain/Content
curl -L -o content.zip https://github.com/Server-Core-Mananger/ValleyRain-Server-Core/releases/download/content-G1.6.15/Content.zip
unzip -q content.zip -d src/ValleyRain/Content
rm content.zip
```

服务端发行版统一使用 `v*` 标签，资源包使用 `content-*` 标签；发布资源包时建议标记为预发布，避免出现在 Latest 与服务端发行版导航中。

发布独立运行版本（自带 .NET 运行时，目标机器无需安装）：

```sh
# Windows x64
dotnet publish src/ValleyRain/ValleyRain.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64

# Linux x64
dotnet publish src/ValleyRain/ValleyRain.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64
```

`csproj` 会把 `deps/` 下的原生依赖一并复制到输出目录，因此发布产物不依赖本机的游戏安装路径。CI 中相同的流程见 [`.github/workflows/build-server.yml`](../../.github/workflows/build-server.yml)。

## 源码结构

代码位于 [`src/ValleyRain`](../../src/ValleyRain) 与无头自动化测试客户端 [`src/ValleyClient`](../../src/ValleyClient)：

| 文件 / 目录 | 作用 |
| :--- | :--- |
| `Program.cs` | 精简启动入口：配置加载、环境初始化、世界选择、服务启动与退出钩子 |
| `HeadlessRuntime.cs` | 集中反射桥接（`GameInternals`）与无 GUI `Game1` 宿主环境（音频 / 输入 / 渐隐 / LZ4 原生库）初始化 |
| `WorldManager.cs` | 权威世界构建（按原版顺序初始化全地图、农舍与预分配 4 座农工小屋及初始家具礼盒）与掉落物测试 |
| `SaveManager.cs` | 单轨原子化星露谷标准 XML 存档读写（直接保存至服务端本地 `saves/`，不污染 `%APPDATA%`） |
| `SaveSelection.cs` | 启动时从 `Paths.SavesDirectory` 枚举或交互选择世界存档 |
| `HeadlessGameServer.cs` | 基于认证会话注册表的 `GameServer` 实现（大厅隔离、防槽位并发抢占、标准握手序、聊天、跨图传送、`FarmerTeam` 同步） |
| `SimulationLoop.cs` | 确定性单线程 60Hz 主模拟循环（含 `FarmerTeam.Update()` 互斥锁仲裁与无头宿主瞬时完成传送请求） |
| `OvernightCoordinator.cs` | 单线程无锁隔夜结算（`NewDaySynchronizer` 屏障内直接驱动网络泵，零后台线程竞态） |
| `Protocol.cs` | 多人协议消息类型常量与网络包诊断描述 |
| `ServerConfig.cs`、`ConfigLoader.cs` | 分层配置模型与 `config.json` / CLI / 环境变量解析 |
| `Program.Commands.cs`、`ConsoleCommandReader.cs`、`ServerCommand.cs` | 控制台指令框架与内置命令（`help`、`status`、`saves`、`save`、`world`、`resync`、`stop`） |
| `Cli/`、`Cli/Tui/` | 彩色日志与布局辅助、全屏仪表盘（备用屏差分渲染、VT 输入解析、鼠标点击/滚轮、日志环形缓冲） |
| `Program.Shutdown.cs` | 优雅停服与自动存档流程 |
| `HeadlessContentManager.cs`、`HeadlessDisplayDevice.cs` | 无 GUI 纹理 / 字体资源 Mock 与 `xTile` 显示设备实现 |
| `MockLidgrenMessageUtils.cs` | 网络消息构造辅助 |
| `../ValleyClient/` | 真实协议栈无头自动化客户端：连接 / 加入 / 聊天 / 睡觉 / 掉落物同步探测 |
| `deps/` | 游戏核心程序集与原生压缩依赖（`Stardew Valley.dll`、`MonoGame.Framework.dll`、`Lidgren.Network.dll`、`xTile.dll`、`liblwjgl_lz4` 等） |
| `Content/` | 游戏数据资源，**不在版本库中**，从 `content-*` Release 下载或通过环境变量指定 |

## 配置项

`config.json` 的缺省值即当前的内置默认行为，只填写需要改动的字段也可以。完整默认值见 [`ServerConfig.cs`](../../src/ValleyRain/ServerConfig.cs)：

| 配置段 | 关键项 | 默认值 |
| :--- | :--- | :--- |
| `Network` | `Port` / `MaxConnections` / `ConnectionTimeoutSeconds` | `24642` / `16` / `30` |
| `World` | `FarmType` / `FarmName` / `HostName` / `StartingCabins` / `MaxFarmhands` | `0` / `HeadlessFarm` / `Host` / `4` / `4` |
| `Simulation` | `MillisecondsPerTenMinutes`：真实毫秒数与游戏内 10 分钟的换算 | `7000` |
| `Simulation` | `AsyncSave`：异步落盘；`AutosaveMinutes`：有玩家时的自动存档间隔（0 关闭） | `false` / `0` |
| `Paths` | `ContentPath`：游戏资源目录（留空自动探测）；`SavesDirectory`：服务端世界存档根目录；`WorldSave`：启动加载的存档文件夹名（或 `new`）；`NextWorldSave`：下次启动一次性载入的世界（启动后清空） | 留空 / `saves` / 留空 / 留空 |
| `Logging` | `MinimumLevel` / `File` / `Directory` / `KeepDays`：控制台级别、按天写文件、日志目录与保留天数 | `Info` / `true` / `logs` / `7` |
| `Console` | `Tui`：交互终端下启用全屏仪表盘；`false` 等价于 `--no-tui` | `true` |
| `Plugins` | `RequireExplicitPermissions` / `AutoReload` / `CommandsPerMinute` / `ChatsPerMinute` | `false` / `false` / `0` / `0` |

命令行与环境变量：

- `--port <1024-65535>`：覆盖监听端口，非法值会被忽略并保留配置值。
- `--save <folder|new>`：指定启动加载的存档目录名，或传入 `new` 创建新世界。
- `--saves-dir <path>` / `VALLEY_SAVES_PATH`：覆盖服务端世界存档根目录（默认 `./saves`）。
- `VALLEY_CONTENT_PATH`：指定 `Content` 资源目录，优先级高于配置文件。
- `VALLEY_GAME_PATH`：指定本机星露谷安装目录，用于加载原生依赖与资源探测兜底。
- `VALLEY_REMOTE_TOKEN` / `VALLEY_FRP_TOKEN` / `VALLEY_SAKURA_ACCESS_KEY`：通过环境变量提供远程令牌、frp 令牌与樱花访问密钥，**不会写回 config.json**。
- `--tui` / `--no-tui`：强制启用 / 关闭全屏仪表盘；默认由 `Console.Tui` 决定，且仅在真实交互终端生效。
- `--watchdog`：守护模式，异常退出后自动重启；`--watchdog-restart-delay`（初始等待秒数）、`--watchdog-max-delay`（最大退避秒数）、`--watchdog-max-restarts`（最多重启次数，0 为不限）。

## WebUI 与 HTTP 接口

服务端内置原生 SPA 控制台，默认只监听回环地址：

```text
web on 24643          # 启用 WebUI（默认 127.0.0.1:24643）
web token <令牌>       # 设置访问令牌，远程访问必须设置
web off               # 停止 WebUI
```

- 页面：概览、控制台、日志、插件、服务器管理（玩家 / 访问控制 / 世界 / 备份 / 游戏配置）、设置（樱花 FRP / 网络与远程 / 诊断与更新 / 界面与日志 / 插件系统 / 访问与备份）。
- 日志：实时缓冲、按级别/分类过滤、历史日志文件查看与下载；日志按天写入 `logs/server-YYYYMMDD.log`。
- 存档：列出、删除、设为下次启动；备份恢复后会自动排队为下次启动世界。
- 备份：创建（先保存再压缩）、校验、恢复与下载，压缩/解压不再占用模拟主线程。
- 樱花 FRP：账号流量、节点列表、隧道列表、创建 UDP/TCP 隧道，并一键选用隧道。
- 更新：设置页可手动检查 GitHub/Gitee 新版本（需配置 `Update.Enabled` 与 `Update.Repository`）。

HTTP 端点在 `/api/*` 下，使用 `X-Auth-Token` 或 `?token=` 鉴权；设置令牌后 `/health` 与 `/metrics` 也需要令牌。若需公网访问，建议只暴露反向代理的 HTTPS 入口，并保持 `Remote.BindAddress` 为 `127.0.0.1`。

## 自动化无头客户端

仓库内置 [`src/ValleyClient`](../../src/ValleyClient)，复用服务端的无 GUI 初始化与内容管理器，可作为真实协议栈的联调客户端：

```sh
# 连接本机服务端并触发掉落物同步探测
dotnet run --project src/ValleyClient/ValleyClient.csproj -- --server 127.0.0.1

# 常用参数
#   --server <host[:port]>   --content <path>   --item (O)388
#   --chunks 4               --timeout 20       --no-spawn
#   --chat <文本>            --sleep <秒>       --keep-alive <秒>
#   --name <名称>            --spawn-client
```

客户端当前提供的是可组合的联调/探测工具，而不是固定编号的回归套件；多客户端场景可由脚本并行启动多个实例组合验证。

## 当前进度

已经跑通的部分包括客户端发现 / 连接 / 握手、farmhand 列表与新建、玩家之间的介绍（`ServerIntroduction` / `PlayerIntroduction` / `LocationIntroduction`）、传送与位置根同步、部分消息的广播转发、昼夜切换的 `NewDaySync` / `NetReady` 同步，以及 farmhand 存档的落盘。

尚未完成的部分：完整的游戏逻辑（农业、季节推进、NPC、任务、节日等）。最新进展以代码为准，欢迎通过仓库的 Issue / PR 参与。

## 已知限制

- 仍依赖 `Content` 资源（从 `content-*` 标签的 Release 获取）。
- 缺少完整的游戏逻辑支撑，很多玩法相关的行为尚不成立。
- 大量依赖反射与 mock 绕过构造函数与图形上下文检查，**游戏版本升级后极易失效**。
- Content 会依次探测服务端目录、用户目录、ProgramData、Steam 库与注册表；自定义安装位置请用 `VALLEY_CONTENT_PATH` / `VALLEY_GAME_PATH` 覆盖。

## 常见问题

**在 Windows Server Core 上能跑吗？**
服务端可以。Server Core 没有桌面图形栈，因此程序会自动关闭全屏仪表盘、退回普通日志（日志里会有一行 `TUI  Server Core detected`），需要时可加 `--tui` 强制打开。注意**游戏客户端本身无法在 Server Core 上运行**，Server Core 只能作为服务端。

**启动报 `Content not found` / `Failed loading asset 'Data\Objects'` 怎么办？**
这是缺少游戏资源，不是程序崩溃。把星露谷安装目录里的 `Content` 文件夹复制到服务端目录（与 `ValleyRain.exe` 同级），或在 `config.json` 里把 `Paths.ContentPath` 填成完整路径，或设置环境变量 `VALLEY_CONTENT_PATH`。发布包的 `ContentPath` 默认留空，会依次探测服务端目录下的 `Content`、当前目录、`%USERPROFILE%\Stardew Valley\Content`、`%ProgramData%\StardewValley\Content` 以及 Steam 常见安装位置；都找不到时会输出一条带修复步骤的中文提示后退出，不再抛出 .NET 堆栈。

**客户端在「加入局域网游戏」里看不到服务器？**
Windows 防火墙默认拦入站 UDP，需要在服务端机器上放行端口（管理员命令行，端口按 `config.json` 的 `Network.Port` 调整）：

```bat
netsh advfirewall firewall add rule name="ValleyRain" dir=in action=allow protocol=UDP localport=24642
```

**为什么 0.6.x 缺少农业、季节、NPC、节日这些内容？**
0.6.x 目前只 mock 了运行服务器所必需的最小游戏状态，完整的游戏逻辑尚未实现。当前进度见上方「当前进度」。

**0.6.x 为什么还需要 `Content` 资源？**
本仓库不包含游戏的贴图与数据资源，需从 `content-*` 标签的 Release 下载对应游戏版本的 `Content.zip`。

**需要 Steam 账号或正版游戏吗？**
构建不需要 Steam 账号或客户端。发布包已内置 `Content`，直接运行即可；从源码构建时按上方步骤从 `content-*` Release 下载资源。

**服务器资源占用高吗？**
即使全量加载地图坐标状态也不会超过 1 GB 内存，实测在 1 核 N150 + 500 MB 内存的环境下可以流畅运行。

**可以加载 SMAPI MOD 吗？**
架构上可以把 `SMAPI` 当作修改入口，但完全拥抱 SMAPI 生态并不现实——好在很多 MOD 属于 `Only Client`，服务端当前不加载 SMAPI MOD。

## 相关文档

- [插件 API](../plugin-api.md)：`.vsp` 插件的生命周期、事件与命令注册
