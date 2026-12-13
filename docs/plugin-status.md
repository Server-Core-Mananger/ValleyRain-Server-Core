# ValleyRain 插件系统能力与状态

> 本文件取代原 `plugin-vs-paper.md`。ValleyRain 不提供 Bukkit/Paper 兼容层：不加载 `.jar`、不实现 Bukkit API，世界模型也不同，迁移只能重写入口与业务层。本文只记录 ValleyRain 自身能力、完成状态与已知边界；接口细节见 [plugin-api.md](plugin-api.md)。

状态标签：✅ 已完成 · 🚧 部分完成 · ❌ 未实现 · ⛔ 平台受限（服务端无法解决）

## 1. 总览

| 能力域 | 状态 | 摘要 |
| :--- | :--- | :--- |
| 生命周期与热重载 | ✅ | `.vsp` 包、可回收 ALC、事务式重载、级联/拓扑批量重载、失败回滚 |
| 事件系统 | ✅ | 34 个内置事件、6 档优先级、可取消、过滤、一次性、异步通道 |
| 命令 | 🚧 | 注册/别名/权限/作用域/冷却齐全；WebUI 补全可用，游戏内无补全 UI |
| 配置 | ✅ | JSON 读写、原子写、缺键回填，保留原有注释与排版 |
| 依赖与版本 | ✅ | 版本约束、拓扑加载、传递链提示、多依赖方区间求交冲突提示 |
| 权限 | ✅ | 四态默认、层级/通配、组/继承、临时授权、外部提供者、OP |
| 安全与隔离 | ✅ | SHA-256 信任、RSA 签名、错误熔断、CPU/分配软配额、限流 |
| 游戏 API | ✅ | 40+ 服务，覆盖玩家、世界、农场、NPC、任务、配方、商店等 |
| 测试与诊断 | ✅ | 宿主内自检、`plugins doctor/profile`、API/集成冒烟、ValleyClient |
| 交互与呈现 | 🚧 | 箱子菜单、文本排版助手；颜色/富文本/通用 GUI 受平台限制 |
| 工具链 | ✅ | 脚手架、本地调试、打包、签名、Schema、示例、文档 |
| WebUI | ✅ | 插件管理/依赖图/性能/服务/市场详情与仓库更新（市场无评分） |

## 2. 已完成能力清单

### 2.1 生命周期与包模型

- ✅ `.vsp`（ZIP + `plugin.json`），支持单包多入口（bundle）。
- ✅ 每个插件包独立、可回收的 `AssemblyLoadContext`，卸载后探测泄漏。
- ✅ 事务式热重载：新包预检通过才切换，失败保留旧版。
- ✅ 按依赖拓扑批量重载；更新被依赖包时可级联重载依赖方。
- ✅ 开发目录模式 + DLL 变化监视，本地调试无需反复打包。
- ✅ 包监视自动重载、加载失败回滚、加载耗时统计。

### 2.2 事件系统

- ✅ 34 个服务端事件，卸载时自动退订。
- ✅ 6 档优先级（Lowest…Monitor）、`ICancellableEvent`、`ignoreCancelled`。
- ✅ `SubscribeOnce`、带过滤器的 `Subscribe(..., filter)`、过滤器异常隔离。
- ✅ `SubscribeAsync` / `PublishAsync`：异步订阅只在异步发布时执行。
- ✅ 单监听器异常隔离与错误计数，不污染主循环。

### 2.3 命令

- ✅ 与内置命令同一套注册表：名称、别名、用法、作用域、权限、冷却。
- ✅ 控制台与游戏内 `/命令` 共用权限检查。
- ✅ WebUI 命令目录 `/api/commands` + 控制台 datalist 补全。
- 🚧 游戏内 Tab 补全：原版客户端没有补全 UI，只能依赖 WebUI。

### 2.4 配置

- ✅ `GetConfig<T>` / `SaveConfig<T>`，JSON 原子写入。
- ✅ 缺失键按默认值递归回填并写回（`PluginConfigMerger`）。
- ✅ 回填是文本插入：保留 `//`、`/* */` 注释、缩进、键顺序与尾随逗号。
- ✅ `plugins config <插件> get|set|unset` 与 WebUI 配置编辑。
- 🚧 `SaveConfig<T>` 仍是完整重写（插件主动保存时的预期行为）。

### 2.5 依赖与版本

- ✅ 版本约束：`*`、`^`、`~`、`=`、`>=`、`<`、区间与逗号组合。
- ✅ 加载/重载按包拓扑排序；循环依赖与软依赖循环分别处理。
- ✅ 失败提示区分：未安装 / 提供方被禁用 / 提供方加载失败 / 版本不满足，并带原始声明。
- ✅ 传递链提示：`A → B → C（未安装）`，不再只报“B 加载失败”。
- ✅ 多依赖方版本仲裁：对同一插件的约束求交，报告“约束无交集/不在共同区间”。
- ✅ `plugins deps [名字]`、`plugins doctor`、WebUI「插件依赖」面板展示解析结果。
- ✅ 同名插件由多个包提供时自动选择提供方（先满足版本约束，其次版本更高，再按包名排序），落选入口标记为已忽略，同包其他入口照常加载。

### 2.6 权限

- ✅ 四态默认：默认拒绝 / 默认允许 / 仅 OP / 非 OP 允许。
- ✅ 节点层级（`.`）与通配（`*`、`parent.*`）；父节点精确授权不覆盖子节点。
- ✅ 权限组、组继承、玩家分组；`plugins perm group ...` 管理。
- ✅ 临时授权（懒过期 `Attach`）与 `Temporary(player)` 会话。
- ✅ 外部权限提供者：全局注册、优先级、防递归。
- ✅ OP 放行、权限审计日志、WebUI 权限编辑。

### 2.7 安全与资源

- ✅ 包 SHA-256 信任白名单。
- ✅ RSA/SHA-256 包签名（`<包>.vsp.sig`），可强制所有包签名。
- ✅ 错误熔断：窗口内错误超限自动卸载，配置中的启用状态保留。
- ✅ 每插件资源软配额：CPU `ms/s` + 回调分配 `MB/min`，超限告警，可选连续超限熔断。
- ✅ 插件命令/聊天每分钟限流。
- ✅ 权限能力边界：未声明的能力在 API 层直接拒绝。
- ⛔ 进程级沙箱：.NET 已移除 SecurityManager，只能依赖 ALC + 权限 + 签名。

### 2.8 游戏 API

- ✅ 40+ 服务与宿主设施，按领域拆分：玩家、物品、地点、世界、农场、NPC、任务、配方、世界状态、怪物、商店、特殊订单、存档数据、modData、注册表、聊天、服务注册表等。
- ✅ 扁平门面 `IGameApi` 兼容旧写法。
- ✅ 共享契约 `.shared` + 类型化服务，供跨插件调用。
- 详细成员表见 [plugin-api.md](plugin-api.md)。

### 2.9 测试与诊断

- ✅ 宿主内自检基座：`context.Tests.Register`、`plugins selftest [插件]`。
- ✅ `plugins doctor`：加载状态、依赖、自检、卸载泄漏、契约、配额、慢调用。
- ✅ `plugins profile`：按活动耗时排行、慢调用告警、调用栈样本、基线对比。
- ✅ `tools/api-smoke.ps1`、`tools/smoke-test.ps1` 与 `ValleyClient` 端到端验证。
- ✅ `samples/ApiCoverageProbe`：`apiprobe [分组]` 逐服务覆盖 60 个接口的公开成员，输出 `APIPROBE PASS/FAIL`；当前 87 项通过、0 失败、3 项跳过（停机/重启/踢人等破坏性操作、找不到内置 buff id）。

### 2.10 交互与呈现

- ✅ 箱子选择菜单：单选、分页、多选、`/menu confirm|cancel|next|prev|status`。
- ✅ `context.Text` 排版助手：中文双宽换行、语义前缀、标题、列表、键值对齐。
- 🚧 富文本：原版聊天不解析颜色/字号，只能做到排版与符号前缀。
- ⛔ 通用游戏内 GUI：没有客户端 Mod 就无法创建任意按钮/窗口。

### 2.11 工具链与 WebUI

- ✅ `tools/new-plugin.ps1`：生成 csproj / `plugin.json` / 入口类。
- ✅ `tools/run-plugin.ps1`：构建到开发目录并临时开启 DevelopmentMode。
- ✅ `tools/pack-plugin.ps1`（含 SHA-256）、`tools/sign-plugin.ps1`（含建密钥）。
- ✅ `plugin.schema.json`、API 文档、开发指南、样例插件。
- ✅ WebUI：插件列表/配置/权限/日志/上传、依赖图、性能剖析、服务面板。
- ✅ WebUI 插件市场：搜索、详情（作者/权限/依赖/标签/主页/SHA-256）、安装状态、一键安装。
- ✅ 仓库更新通道：`plugins upgrade` 按仓库索引比较版本并更新，失败自动回滚。
- 🚧 评分需要中心服务，未实现；更新是全量包替换，不做增量更新。

## 3. 差距清单（16 项）

| # | 能力 | 状态 | 说明 |
| :--- | :--- | :--- | :--- |
| 1 | 权限四态/层级/通配 | ✅ | `PermissionDefault` + 层级解析 + `*` 规则 |
| 2 | 权限组/继承 | ✅ | 组模型、继承、玩家分组、CLI/WebUI |
| 3 | 临时权限 | ✅ | `Attach(player, node, ttl)`，懒过期 |
| 4 | 异步事件阶段 | ✅ | `PublishAsync` / `SubscribeAsync` |
| 5 | 事件过滤 | ✅ | `Subscribe(..., filter)`，异常隔离 |
| 6 | 测试基座 | ✅ | 宿主内自检 `IPluginTestService`（非独立 Mock 容器） |
| 7 | 通用 GUI | 🚧 | 箱子菜单已控件化；通用 GUI 需客户端 Mod |
| 8 | 富文本/提示 | ⛔ | 原版聊天无颜色/字号；提供 `context.Text` 排版 |
| 9 | 发布者签名 | ✅ | RSA/SHA-256 `.vsp.sig` + 强制签名开关 |
| 10 | 脚手架 | ✅ | 新建、运行、打包、签名脚本 |
| 11 | 配置回填/注释 | ✅ | 缺键回填 + 注释/缩进/尾随逗号保留 |
| 12 | 传递依赖 | ✅ | 拓扑加载 + 依赖链提示 |
| 13 | 版本仲裁 | ✅ | 区间求交 + 冲突提示；同名多提供方自动选择（约束优先 → 版本 → 包名） |
| 14 | Tab 补全 | 🚧 | WebUI 控制台补全；游戏内原版无补全 UI |
| 15 | 插件市场 | ✅ | 搜索/详情/安装/仓库更新；评分需中心服务，未做 |
| 16 | 资源配额 | ✅ | CPU/分配软配额 + 告警 + 可选熔断 |

## 4. 平台限制

以下限制来自星露谷原版客户端或 .NET 运行时，服务端无法绕过：

- ⛔ 聊天不支持颜色、字号、富文本语法；只能换行、符号前缀与排版。
- ⛔ 无客户端 Mod 时无法创建任意 GUI；箱子菜单 + `/menu` 是等效交互。
- ⛔ 原版没有命令补全 UI；补全只能做在 WebUI。
- ⛔ 服务端无法可靠删除远端玩家背包中的物品；菜单控件因此不放在背包里。
- ⛔ .NET 没有进程内安全沙箱；隔离依赖 ALC、权限声明与包签名。

### 4.1 原版客户端同步边界（实测）

服务端插件只能驱动客户端会接收的同步数据。以下结果由真实客户端逻辑（`ValleyClient` + 专用探针）端到端验证：

| 能力 | 状态 | 说明 |
| :--- | :--- | :--- |
| 金币、时间、天气 | ✅ | 服务端修改后客户端立即可见（实测 `money=1500`、`raining=True`） |
| 地点对象、箱子内容 | ✅ | location delta 同步；箱子菜单即基于此 |
| 掉落物 / 发放物品 | ✅ | 远端玩家由 `GiveItem` 掉在脚下，客户端自动拾取 |
| 聊天、传送 | ✅ | 通过聊天与 warp 消息送达 |
| 玩家任务日志 | ⛔ | 服务端写入不会到达客户端（任务日志由客户端拥有） |
| 邮箱 | ⛔ | 同上；自定义信件内容还依赖客户端 `Data/mail` |
| 背包直接增删 | ⛔ | 远端背包由客户端拥有；`RemoveItem` 只改服务端副本 |
| 体力 / 生命 / 技能 | ⛔ | 客户端权威，服务端写入会被覆盖 |
| NPC 生成 / 位置 | ✅ | `INpcService.Teleport` 跨地点移动 NPC，原版客户端可见（实测 Evelyn → Farm (12,9)） |
| 怪物生成 / 位置 | ✅ | `IMonsterService.Spawn` 在玩家旁生成怪物并冻结，原版客户端可见（实测 Green Slime → Farm (12,9)） |
| 特殊订单 | ✅ | `ISpecialOrderService.Start` 后客户端队伍订单列表可见（实测 `Willy:Juicy Bugs Wanted!:InProgress`） |
| 商店价格/库存补丁 | ⛔ | 原版客户端用本地 `Data/Shops` 生成库存：服务端把皮埃尔防风草种子改成 999，客户端打开商店仍是 20（App 与 `ShopMenu` 均如此） |
| 农场动物（数据/位置） | ✅ | 服务端写入地点 `animals` 集合后客户端可见（实测 `FarmChicken` 出现在农场 (12,11)） |
| 运行时新增建筑 | 🚧 | 直接 `Farm.buildings.Add` + Resync 不会立即到达客户端（实测客户端建筑列表仍是原样）；原版建造需走客户端建造流程 |
| NPC 对话 | ⛔ | 不提供写入 API；对话表只读查询，服务端写入不会同步到原版客户端 |
| NPC 日程 | 🚧 | 只提供只读查询；日程由客户端自行生成，不提供写入/同步 |
| 音效 / 音乐 | ⛔ | 需要客户端播放 |
| 客户端 GUI / 富文本 / 补全 | ⛔ | 需要客户端 Mod |

结论：服务端插件的定位是**服务端世界与规则**（对象、容器、掉落、时间、金币、传送、聊天、NPC/怪物/动物、特殊订单），而不是客户端 UI 或玩家私有状态。

## 5. 证据索引

| 内容 | 位置 |
| :--- | :--- |
| 插件宿主、加载与热重载 | `src/ValleyRain/Plugins/PluginHost.cs` |
| 包解析与清单 | `src/ValleyRain/Plugins/PluginPackage.cs`、`PluginManifest.cs` |
| 依赖解析/仲裁 | `src/ValleyRain/Plugins/PluginDependencyGraph.cs` |
| 权限与组 | `src/ValleyRain/Plugins/PermissionApi.cs` |
| 事件与测试基座 | `src/ValleyRain/Plugins/PluginEventBus.cs`、`PluginTesting.cs` |
| 箱子菜单与文本排版 | `src/ValleyRain/Plugins/PluginChestMenu.cs`、`PluginText.cs` |
| 剖析与配额 | `src/ValleyRain/Plugins/PluginProfiler.cs` |
| WebUI 与 API | `src/ValleyRain/RemoteApi.Web.cs`、`src/ValleyRain/webui/` |
| 工具链 | `tools/new-plugin.ps1`、`run-plugin.ps1`、`pack-plugin.ps1`、`sign-plugin.ps1` |
| 样例 | `samples/`（Example、MenuProbe、CapabilityProbe、BundleSample 等） |
