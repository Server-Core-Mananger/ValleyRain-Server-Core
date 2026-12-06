# ValleyRain 全量功能回归测试与代码审计 · BUG 汇总

> 审计日期：2026-12-06  
> 审计对象：`ValleyRain.slnx`（服务端 + 无头客户端 + 6 个示例插件）  
> 审计方式：全仓静态审查 + 15 组运行时回归脚本 + 27 项游戏内容检查 + 构建验证  
> 文档性质：第一轮记录问题；第二轮已按用户确认修复并复测（见 4.1、6.1）。

---

## 文档更新记录

- **2026-12-06 第一轮**：全仓静态审计 + 12 组运行时回归，记录 38 个问题。
- **2026-12-06 第二轮**：修复 36 项；`BUG-006` 部分修复；`BUG-035` 复核为误报；新增 27 项游戏内容检查与跨重启内容恢复验证；清理全部测试残留。

## 0. 结论摘要

- 构建：`dotnet build ValleyRain.slnx -c Release` 与 6 个示例插件均为 **0 警告 / 0 错误**。
- 功能主线（启动、世界加载、联机握手、聊天/命令、插件安装/启停/重载/配置/权限、规则、存档）整体可用。
- 插件平台自检：`CapabilityProbe` 核心 **20/20 PASS**，集成 **10/10 PASS**（启动与热重载各一轮）。
- 但审计确认 **38 个问题**，其中：
  - **P0（7）**：提权、任意路径删除、存档被覆盖、插件双实例、过夜断线、主循环异常不存档、示例登录插件保护失效。
  - **P1（9）**：命令权限绕过、TUI 鼠标错位、配置被回写、非法日期/时间、调度器并发、主线程下载卡顿、stdin 被关闭、ALC 泄漏、更新不校验哈希。
  - **P2（14）**：控制台 `who`、示例自检副作用、损坏数据清空、重名、权限节点、事件退订、自动重载、客户端参数、收获品质、欢迎日志、空值设置、登录冻结绕过、在线人数口径。
  - **低危（8）**：终端缓冲区、TUI 状态/转义序列、设置重启标记、客户端 farmers 同步、Debris 探针、客户端 tick 隔离。
- 最需要优先处理的是 **BUG-002（OP 冒名）**、**BUG-003（任意路径删除）**、**BUG-007（读档失败覆盖原档）** 与 **BUG-004（插件更新双实例）**，这四项都可造成权限或数据层面的实际损失。
- **第二轮已修复 36 项**（见 4.1），`BUG-006` 因 headless 客户端无法完成 `NewDaySync` 屏障只能部分修复；`BUG-035` 经复核为误报。
- **游戏内容审计**：新增 `ContentProbe`，27 项数据/运行时检查全部 PASS，跨重启内容恢复 PASS；未发现新的内容层 BUG（见 6.1）。

---

## 1. 审计环境与方法

### 1.1 环境

| 项 | 值 |
|---|---|
| 操作系统 | Windows（PowerShell 5.1） |
| 运行时 | .NET 8 |
| 游戏程序集 | Stardew Valley 1.6.15 反编译程序集 |
| 网络 | Lidgren UDP，本地回环 |
| 测试根目录 | `C:\Users\mmm\AppData\Local\Temp\vr-audit`（临时、隔离） |
| 破坏性测试 | 全部在临时存档根执行，未触碰用户真实存档 |

### 1.2 方法

1. **静态审查**：按模块逐文件审查；另用 4 个并行子代理独立扫描，主审逐条复核。
2. **误报剔除**：子代理报告中无法在代码/运行中证实的结论一律剔除（见第 7 节）。
3. **运行时回归**：12 组 PowerShell 场景脚本，覆盖控制台、联机、插件、存档、限流、过夜、损坏数据等。
4. **证据留存**：每组场景输出服务端与客户端日志到临时根；本文引用关键行号。
5. **去重**：同一根因只保留一个 BUG-ID；表现不同但根因相同的条目合并说明。

### 1.3 严重度定义

| 级别 | 定义 |
|---|---|
| P0 | 提权、数据丢失/覆盖、主流程崩溃、可远程触发的破坏 |
| P1 | 明确功能错误、安全校验绕过、明显体验缺陷，但有条件或局部影响 |
| P2 | 一致性、边界条件、资源泄漏、低概率错误 |
| 低危 | 代码卫生、测试工具/文档缺口、需人工交互确认的问题 |

---

## 2. 模块覆盖矩阵

| # | 模块 | 覆盖方式 | 结果 | 关联 BUG |
|---|---|---|---|---|
| 1 | 启动、配置加载、命令行参数 | 静态 + 多轮启动 | 通过（有边界问题） | 001/007/014/033/034 |
| 2 | 世界创建、加载、自动保存 | 静态 + 重启加载 | **失败** | 001/007/010/011 |
| 3 | 存档列表、切换、删除 | 静态 + 删除穿越测试 | **失败** | 003/010 |
| 4 | Lidgren 传输、握手、注册、断线 | 三客户端联机 | 通过（冒名除外） | 002/006 |
| 5 | 模拟循环、时钟、过夜 | 过夜实测 | **失败** | 001/006/011 |
| 6 | 命令注册、解析、帮助、权限 | 控制台全命令 | 部分通过 | 008/017/028 |
| 7 | OP 与权限节点 | 冒名与授权测试 | **失败** | 002/021/022 |
| 8 | 插件发现、加载、禁用、删除 | 安装/启停/删除 | 通过（有泄漏） | 004/015 |
| 9 | 插件热重载、自动重载、更新 | 更新 + 放入新包 | **部分失败** | 004/016/024 |
| 10 | 插件命令、配置、调度、事件 | AuditPlugin + CapabilityProbe | 部分通过 | 008/012/023 |
| 11 | 插件存储、消息、服务、资源 | CapabilityProbe | 通过 | 018（示例副作用） |
| 12 | 保护 API（claims / container locks） | 三客户端 + 损坏数据 | 部分通过 | 019/020/021 |
| 13 | Farm / World / Player / Game / NPC API | CapabilityProbe + 示例 | 通过 | 026 |
| 14 | 规则引擎 | 规则样例 + 热重载 | 通过 | 030 |
| 15 | 示例插件 | 逐个启用验证 | Login 部分失败 | 005/018/027/029 |
| 16 | TUI 仪表盘 | 静态为主 | 部分通过（需人工） | 009/014/031/032/038 |
| 17 | ValleyClient 无头客户端 | 多场景联机 | 部分通过 | 025/034/035/036 |
| 18 | 兼容性与异常输入 | ApiVersion/依赖/坏 ZIP/坏 JSON | 通过（坏 JSON 见 019） | 019 |

---

## 3. 运行时回归场景结果

| 脚本 | 目的 | 结果 | 关键证据 | 关联 BUG |
|---|---|---|---|---|
| audit1 | 控制台全命令回归 | 基本通过 | `audit1-console.log` | 008/017/028 |
| audit2 | 三客户端联机、圈地、权限、持久化 | 通过 | `audit2-clients-server.log`、`audit2-client-*.log` | 030 |
| audit3 | OP 名字冒名 | **失败** | `audit3-opspoof.log:187,199` | 002 |
| audit4 | 本地 HTTP 插件更新 | **失败** | `audit4-update.log:198,205,219-230` | 004 |
| audit5 | 单客户端过夜 | **失败** | `audit5-overnight.log:191-213` | 006 |
| audit6 | `saves delete` 路径穿越 | **失败** | `audit6-delete.log:111-112` | 003 |
| audit7 | 插件命令/聊天限流 | 通过（限流生效） | `audit7-ratelimit.log` | 030 |
| audit8 | claims/accounts 持久化 | 首次脚本受禁用配置干扰，无效 | — | — |
| audit8b | 重新启用 LoginPlugin 后复测 | 登录门禁通过，冻结/踢人未生效 | `audit8b-login.log:201-245` | 005/029 |
| audit9 | 运行中放入新 `.vsp` 自动重载 | **失败** | `audit9-autoreload.log:164` | 024 |
| audit10 | 非法季节存档加载 | **失败** | `audit10-badseason.log:40,182-185` | 007/011 |
| audit11 | DebrisProbe | **失败（工具缺口）** | `audit11-debris-server.log:203` | 035 |
| audit12 | 损坏 claims / permissions | **失败** | `audit12-corrupt.log:99` | 019 |

> 说明：audit8 首轮因前序场景把 `LoginPlugin` 写入 `Plugins.Disabled` 导致未加载，结果作废；audit8b 已重新启用后复测，本文只采信 audit8b。

---

## 4. BUG 索引

> 状态列格式：**第二轮修复状态（第一轮审计结论）**。

| ID | 级别 | 标题 | 状态 |
|---|---|---|---|
| BUG-001 | P0 | 模拟 tick 异常直接退出，跳过存档与优雅关闭 | 已修复（原：静态确认） |
| BUG-002 | P0 | OP 按名字匹配 + 客户端自报名字，可冒名提权 | 已修复（原：已复现） |
| BUG-003 | P0 | `saves delete` 未校验路径，可删除任意目录 | 已修复（原：已复现） |
| BUG-004 | P0 | `plugins update` 不卸载旧实例，产生双实例 | 已修复（原：已复现） |
| BUG-005 | P0 | LoginPlugin 缺少 players/commands 能力，冻结与踢人静默失效 | 已修复（原：静态确认 + 运行时观察） |
| BUG-006 | P0 | 过夜期间不处理网络包，客户端 30 秒超时断线 | 部分修复（原：已复现） |
| BUG-007 | P0 | 存档加载失败后静默建新世界并覆盖原档 | 已修复（原：已复现） |
| BUG-008 | P1 | 插件命令守卫未分词，引号包裹可绕过特权检查 | 已修复（原：已复现） |
| BUG-009 | P1 | TUI 鼠标 Y 坐标 1-based 当 0-based 用，选中错位 | 已修复（原：静态确认） |
| BUG-010 | P1 | `saves use` 设置被下一次自动保存回写 | 已修复（原：静态确认） |
| BUG-011 | P1 | `setdate 9 1`、`settime 1275` 可写入非法状态 | 已修复（原：已复现） |
| BUG-012 | P1 | PluginScheduler 三个集合无锁，可并发破坏 | 已修复（原：静态确认） |
| BUG-013 | P1 | 仓库 search / 按名安装同步下载，阻塞模拟线程 | 已修复（原：静态确认） |
| BUG-014 | P1 | TUI CONIN$ 失败回退标准输入后，Stop 会关闭进程 stdin | 已修复（原：静态确认） |
| BUG-015 | P1 | 插件包部分加载失败时不卸载 ALC | 已修复（原：静态确认） |
| BUG-016 | P1 | `plugins update` 下载不校验 sha256 | 已修复（原：静态确认） |
| BUG-017 | P2 | 控制台 `who` 无参数报“找不到在线玩家 '自己'” | 已修复（原：已复现） |
| BUG-018 | P2 | CapabilityProbe 消息退订泄漏、移动玩家后不还原 | 已修复（原：静态确认） |
| BUG-019 | P2 | 损坏 claims/permissions 会被空模型覆盖 | 已修复（原：已复现） |
| BUG-020 | P2 | Claim `Rename` 不检查重名 | 已修复（原：静态确认） |
| BUG-021 | P2 | `/lockaccess` 挂 `protection.admin`，所有者无法授权成员 | 已修复（原：静态确认） |
| BUG-022 | P2 | `plugins perm grant` 对无 players 能力的插件失败 | 已修复（原：静态确认） |
| BUG-023 | P2 | 旧式事件 `-=` 为空实现，退订无效 | 已修复（原：静态确认） |
| BUG-024 | P2 | 自动重载无法加载运行中新放入的 `.vsp` | 已修复（原：已复现） |
| BUG-025 | P2 | ValleyClient 非法数字参数在 try 外抛异常 | 已修复（原：静态确认） |
| BUG-026 | P2 | FarmApi 收获品质缺少金肥料银星保底 | 已修复（原：静态确认） |
| BUG-027 | P2 | WelcomePlugin 发送失败仍记录成功 | 已修复（原：静态确认） |
| BUG-028 | P2 | 无法通过 TUI/控制台把 Motd 等设置为空 | 已修复（原：已复现） |
| BUG-029 | P2 | LoginPlugin 换图即重置锚点，`KickOnMove` 可绕过 | 已修复（原：静态确认） |
| BUG-030 | P2 | RulesEngine 在线人数含 host，与其他模块口径不一致 | 已修复（原：已复现） |
| BUG-031 | 低危 | 切换 TUI/CLI 时终端输入缓冲区不清理 | 已修复（原：静态确认） |
| BUG-032 | 低危 | F1 帮助层不清理页面临时状态 | 已修复（原：静态确认） |
| BUG-033 | 低危 | `Plugins.AutoReload` 标注“需重启”但实际立即生效 | 已修复（原：静态确认） |
| BUG-034 | 低危 | 设置先应用后持久化，保存失败时运行态与磁盘不一致 | 已修复（原：静态确认） |
| BUG-035 | 低危 | ClientBootstrap 未把本地 farmer 加入 `location.farmers` | 误报（已撤销） |
| BUG-036 | 低危 | DebrisProbe 依赖服务端不存在的 `!debris` 处理器 | 已修复（原：已复现） |
| BUG-037 | 低危 | HeadlessClient 网络段无异常隔离 | 已修复（原：静态确认） |
| BUG-038 | 低危 | TUI 宽字符宽度近似、非 SGR 转义序列可穿透 | 已修复（原：静态确认） |

---

## 4.1 修复状态（2026-12-06 第二轮）

> 本轮已按用户要求修复并复测。除 BUG-006 外，其余条目均已落地；BUG-035 经复核为误报。

| ID | 状态 | 修复要点 |
|---|---|---|
| BUG-001 | 已修复 | `RunUntilShutdown` 隔离 tick 异常；`Program.Main` 致命异常时执行紧急存档/优雅关闭 |
| BUG-002 | 已修复 | OP 改为 ID 优先；空槽位允许建角色但不绑定名字；已有名字槽位校验名字；`IsOpName` 解析在线 ID |
| BUG-003 | 已修复 | `saves delete` 只接受存档列表内的 FolderName，并做 `GetFullPath` 前缀校验 |
| BUG-004 | 已修复 | `LoadInstalled` 先 `UnloadPackage`，再替换/加载 |
| BUG-005 | 已修复 | LoginPlugin 声明 `players/commands/commands.admin`；检查 Teleport/RunCommand 返回值 |
| BUG-006 | 部分修复 | 客户端 tick 驱动 `newDaySync.processMessages()`；headless 客户端仍不能完成屏障，真实客户端待验证（见下） |
| BUG-007 | 已修复 | 读档失败抛 `StartupException`，不再静默建新世界覆盖原档 |
| BUG-008 | 已修复 | 命令守卫改用 `ServerCommandRegistry.Tokenize` |
| BUG-009 | 已修复 | TUI 鼠标坐标统一转为 0-based |
| BUG-010 | 已修复 | 运行中 `saves use` 直接拒绝，避免被自动保存回写 |
| BUG-011 | 已修复 | 季节 `Enum.IsDefined`；新增 HHMM 时间校验（分钟 < 60） |
| BUG-012 | 已修复 | 调度器三个集合统一加锁，动作在锁外执行 |
| BUG-013 | 已修复 | 仓库 search/resolve 移入后台线程，结果回主线程输出 |
| BUG-014 | 已修复 | 仅关闭自己创建的 `CONIN$` 句柄 |
| BUG-015 | 已修复 | 加载失败且无插件对象时 `runtime.Release()` |
| BUG-016 | 已修复 | 清单新增 `updateSha256`，更新下载时校验 |
| BUG-017 | 已修复 | 控制台 `who` 无参数输出用法与在线列表 |
| BUG-018 | 已修复 | 使用固定 handler 退订；集成测试结束恢复玩家位置 |
| BUG-019 | 已修复 | 损坏 claims/permissions 重命名为 `.corrupt-时间戳` 后再建空模型 |
| BUG-020 | 已修复 | `Rename` 检查同地点重名 |
| BUG-021 | 已修复 | `/lockaccess` 改挂 `protection.lock`，所有权由 ContainerLocks 校验 |
| BUG-022 | 已修复 | Grant/Revoke 不再要求插件声明 `players` |
| BUG-023 | 已修复 | 旧式事件 `remove` 按 handler 查找并退订 |
| BUG-024 | 已修复 | `Reload` 找不到 discovered 条目时按新包加载 |
| BUG-025 | 已修复 | ValleyClient 参数解析异常捕获并输出用法 |
| BUG-026 | 已修复 | 金肥料 `boost >= 3` 补银星保底 |
| BUG-027 | 已修复 | WelcomePlugin 按实际发送结果记录成功/失败 |
| BUG-028 | 已修复 | TUI 空值发送 `config set Key ""`；控制台可用显式空引号 |
| BUG-029 | 已修复 | 未登录换图直接踢出或拉回原地图，不再重置锚点 |
| BUG-030 | 已修复 | RulesEngine 在线人数不再包含 host |
| BUG-031 | 已修复 | 新增 `Terminal.ResetPrompt()`，F6 切换时清空输入 |
| BUG-032 | 已修复 | F1 打开帮助前清理删除确认等临时状态 |
| BUG-033 | 已修复 | `Plugins.AutoReload` 改为即时生效，不再标“需重启” |
| BUG-034 | 已修复 | 设置先写盘成功，再应用运行时副作用 |
| BUG-035 | 误报 | `GameLocation.farmers` 是过滤视图，没有 Add API；赋值 `currentLocation` 已是同步步骤 |
| BUG-036 | 已修复 | DebrisProbe 默认客户端本地生成；`--server-spawn` 才走聊天请求 |
| BUG-037 | 已修复 | HeadlessClient 的 `UpdateEarly/UpdateLate` 与 idle tick 加异常隔离 |
| BUG-038 | 已修复 | TUI 只放行 SGR 颜色序列；补充 emoji/组合字符宽度 |

### BUG-006 【部分修复】 剩余说明

本轮在客户端补上了 `newDaySync.processMessages()`，但 headless 客户端仍无法完成
`NewDaySync` 屏障。实测服务端会一直等到客户端断开才结束过夜（`Coroutine finished after 0 step(s)`），
因此“45 秒空等”在 headless 回归环境里仍会出现。真实 Stardew 客户端会正常回应屏障，
但本轮没有真实客户端环境，**该项只能标为部分修复，需用真实客户端复测**。

---

## 5. BUG 详情

> 以下详情保留第一轮审计时的现象、证据与建议；第二轮修复状态、改动要点与复测结果以 **4.1** 和上方索引表为准。`BUG-006` 仅部分修复，`BUG-035` 已确认为误报。

### BUG-001 【已修复】 模拟 tick 异常直接退出，跳过存档与优雅关闭

- **级别**：P0 ｜ **状态**：静态确认 ｜ **模块**：运行时 / 模拟循环
- **位置**：`src/ValleyRain/SimulationLoop.cs:61-92`、`src/ValleyRain/Program.cs:24-44`、`src/ValleyRain/Program.Shutdown.cs:15-31`
- **现象**：`RunUntilShutdown` 的 `while` 循环没有 `try/catch`，`StepSimulationTick` 内任意未捕获异常（插件调度任务、location 更新、过夜协程、netcode）都会让循环直接退出。`Main` 捕获后只打印 fatal 并 `return 1`，不会执行 `PerformGracefulShutdown`，因此不会写盘。`ProcessExit` 钩子只调用 `RequestGracefulShutdown`，取消一个已经没人等待的 token，同样不会补写存档。
- **期望**：单 tick 异常应被隔离并记录；若连续失败或确属致命错误，应先尝试保存再退出。
- **复现/证据**：代码路径确认。本次未做注入式崩溃（避免污染真实存档），但 `Program.Run` 中 `RunUntilShutdown` 与 `PerformGracefulShutdown` 是顺序调用，异常会跳过后者。
- **修复建议**：在 `RunUntilShutdown` 内包住 `StepSimulationTick`，记录异常并继续，连续 N 次失败再请求关闭；`Main` 的 `catch` 中调用 `PerformGracefulShutdown(ActiveServer)` 或至少 `SaveManager.WriteWorldSave()`，并用 `try/finally` 保证只执行一次。

---

### BUG-002 【已修复】 OP 按名字匹配 + 客户端自报名字，可冒名提权

- **级别**：P0 ｜ **状态**：已复现 ｜ **模块**：OP / 联机认证
- **位置**：`src/ValleyRain/Commands/OpStore.cs:55-67`、`OpStore.cs:108-121`、`src/ValleyRain/HeadlessGameServer.cs:463-585`、`HeadlessGameServer.cs:590`
- **现象**：`OpStore.IsOp(name, id)` 只要名字命中就返回 true；`HandlePlayerIntroduction` 只校验客户端自报的 farmhand ID 存在于 `farmhandData`，**不校验 `Farmer.Name` 与存档中该 ID 的名字是否一致**；加入成功后 `OpStore.BindId(farmer.Name, farmerId)` 会把 OP 名字绑定到攻击者的 ID。攻击者用一个合法农舍槽位、把名字改成 `Alice`，即可获得 Alice 的 OP 权限。
- **期望**：OP 判定以唯一 ID 为准；名字只用于展示。名字与 ID 不一致时应拒绝加入或清除名字绑定。
- **复现/证据**：audit3。控制台 `op Alice` 后，客户端 `--name Alice --slot ...` 成功执行 `/op Bob` 与 `/money 999999`：
  - `audit3-opspoof.log:187` `<Alice> /op Bob (command)`
  - `audit3-opspoof.log:199` `<Alice> /money 999999 (command)`
- **修复建议**：
  1. `IsOp` 仅在 `farmerId != 0` 时按 ID 匹配；名字匹配只用于“尚未绑定 ID”的预授权，且必须与存档 `farmhandData[id].Name` 一致。
  2. 加入时校验 `joiningFarmer.Name == Game1.netWorldState.Value.farmhandData[id].Name`，不一致直接拒绝。
  3. 移除或收紧 `BindId`，只在名字与存档一致时绑定。

---

### BUG-003 【已修复】 `saves delete` 未校验路径，可删除任意目录

- **级别**：P0 ｜ **状态**：已复现 ｜ **模块**：存档命令
- **位置**：`src/ValleyRain/Program.Commands.cs:524-557`
- **现象**：`string directory = Path.Combine(ServerConfig.Current.Paths.ResolveSavesRoot(), name);` 后直接 `Directory.Delete(directory, recursive: true)`，没有校验 `name` 是否来自存档列表。`Path.Combine` 遇到绝对路径会丢弃根路径；`..` 会向上穿越。只要加 `confirm`，就能删除存档根之外的目录。
- **期望**：只允许删除 `SaveSelection.ListSaves()` 返回的真实世界文件夹。
- **复现/证据**：audit6：
  - `audit6-delete.log:111` `已删除世界 '..'。`
  - `audit6-delete.log:112` `已删除世界 'C:\Users\mmm\AppData\Local\Temp\vr-audit\delete-sentinel'。`
- **修复建议**：先按 `FolderName` 精确匹配 `ListSaves()`；再用 `Path.GetFullPath` 规范化，校验结果位于 `savesRoot + Path.DirectorySeparatorChar` 之下，且不等于 `savesRoot`；拒绝绝对路径、分隔符、`.`、`..` 和空名。

---

### BUG-004 【已修复】 `plugins update` 不卸载旧实例，产生双实例

- **级别**：P0 ｜ **状态**：已复现 ｜ **模块**：插件更新 / 生命周期
- **位置**：`src/ValleyRain/Program.Commands.cs:1159-1195`、`src/ValleyRain/Plugins/PluginHost.cs:874-893`（`LoadInstalled`）、`PluginHost.cs:826-853`（`Reload` 才卸载）
- **现象**：更新流程是 `ReplacePackage` → `LoadInstalled`。`LoadInstalled` 只 `RemoveAll` 记录并重新 `LoadRecord`，**没有调用 `UnloadPackage`**。旧 ALC 与旧插件实例仍在 `_loaded` 中，`plugins stats` 同时显示 v1.0.0 与 v1.1.0；直到下一次 `plugins reload`，两个实例才各自收到 `OnDisable/OnUnload`。
- **期望**：替换包后应先卸载旧包，再加载新包；失败回滚时也应先卸载新实例。
- **复现/证据**：audit4：
  - `audit4-update.log:198` `AuditPlugin v1.0.0：加载 1ms ...`
  - `audit4-update.log:205` `AuditPlugin v1.1.0：加载 1ms ...`
  - `audit4-update.log:219-224` 连续两次 `OnDisable/Shutdown/OnUnload`
- **修复建议**：`LoadInstalled` 开头调用 `UnloadPackage(stem)`；或让 `plugins update` 走 `Reload`。回滚路径同样先卸载新实例再 `LoadInstalled`，避免回滚后仍残留失败实例。

---

### BUG-005 【已修复】 LoginPlugin 缺少 players/commands 能力，冻结与踢人静默失效

- **级别**：P0 ｜ **状态**：静态确认 + 运行时观察 ｜ **模块**：示例插件 / 登录门禁
- **位置**：`samples/LoginPlugin/plugin.json:9`（`Permissions` 只有 `chat`）、`samples/LoginPlugin/LoginPlugin.cs:200`（`RunCommand("kick ...")`）、`LoginPlugin.cs:250`（`Game.Teleport`）
- **现象**：登录门禁本身有效（未登录聊天/命令会被取消），但：
  - `Game.Teleport` 需要 `players` 能力，插件未声明 → 返回错误，代码未检查返回值，冻结静默失败。
  - `Game.RunCommand("kick ...")` 需要 `commands.admin`，插件未声明 → 返回错误，代码未检查返回值，延迟踢人静默失败。
  - 结果是“未登录不能动/会被踢”的承诺在示例插件里不成立。
- **期望**：示例插件应声明实际需要的能力；调用失败应记录日志并回退到可用的踢人/传送路径。
- **复现/证据**：audit8b 中能看到 `[冻结] 记录锚点`（`audit8b-login.log:201,219,223`），但没有成功传送/踢出的行为日志；代码中两处返回值均被忽略。
- **修复建议**：`plugin.json` 增加 `players`、`commands`、`commands.admin`；检查 `Teleport`/`RunCommand` 返回值并 `Logger.Warn`；若平台提供直接踢人 API，优先使用。

---

### BUG-006 【部分修复】 过夜期间不处理网络包，客户端 30 秒超时断线

- **级别**：P0 ｜ **状态**：已复现 ｜ **模块**：过夜协调 / 网络
- **位置**：`src/ValleyRain/OvernightCoordinator.cs:187-273`
- **现象**：过夜协程在模拟线程上同步执行 `while (coroutine.MoveNext())`，随后 `PollStageUntilReady` 用 `Thread.Sleep(16)` 轮询。整个过程中没有调用 `gameServer.receiveMessages()` / `Multiplayer.UpdateEarly()`，客户端上行包积压。实测 20:15:58 开始过夜，20:16:54 客户端报 `Connection timed out`，57 秒后才完成。
- **期望**：过夜阶段也应周期性处理网络包，至少避免触发 Lidgren 超时。
- **复现/证据**：audit5：
  - `audit5-overnight.log:191` `All farmhands ready (1/1); host voted sleep.`
  - `audit5-overnight.log:194` `Starting day rollover ...`
  - `audit5-overnight.log:197` `Player 'Owner' ... disconnected (Connection timed out). Active=0.`
  - `audit5-overnight.log:200` `Coroutine finished after 0 step(s).`
- **修复建议**：在协程每步和 `PollStageUntilReady` 循环内调用 `gameServer.receiveMessages()`；必要时只做轻量 `UpdateEarly/Late`，避免完整 tick 重入；或把过夜拆成主循环状态机，每 tick 推进一小段。

---

### BUG-007 【已修复】 存档加载失败后静默建新世界并覆盖原档

- **级别**：P0 ｜ **状态**：已复现 ｜ **模块**：世界加载 / 存档
- **位置**：`src/ValleyRain/WorldManager.cs:121-135`、`src/ValleyRain/SaveManager.cs:319`（`LoadWorldSave` 失败返回 false）
- **现象**：选中的世界 `LoadWorldSave` 返回 false 时，代码进入 `else` 分支创建新世界，并把 `SaveManager.ActiveWorldFolder` 设为当前文件夹。随后自动保存/关服保存会写回同一路径，原档被新世界覆盖。
- **期望**：加载失败应中止启动，或把原档重命名为 `.corrupt-时间戳` 后再新建；绝不能静默覆盖。
- **复现/证据**：audit10。先用 `setdate 9 1` 写入非法季节，重启后：
  - `audit10-badseason.log:40` `Failed to load save ... Can't parse value '9' as a season name.`
  - `audit10-badseason.log:182-185` 服务器继续运行并把世界保存到同一文件夹。
- **修复建议**：`WorldManager.InitializeWorld` 在 `LoadWorldSave` 失败时抛 `StartupException` 或进入“只读/隔离”模式；至少把原档复制/重命名为备份后再创建新世界，并在日志中显著提示。

---

### BUG-008 【已修复】 插件命令守卫未分词，引号包裹可绕过特权检查

- **级别**：P1 ｜ **状态**：已复现 ｜ **模块**：插件权限 / 命令
- **位置**：`src/ValleyRain/Plugins/PluginPermissions.cs:114-136`、`src/ValleyRain/ServerCommand.cs:125-170`
- **现象**：`PluginCommandGuard.Check` 手工取第一个空白前的原始 token，没有使用 `ServerCommand.Tokenize`。执行 `"plugins" stats` 时，`head` 是带引号的 `"plugins"`，`CommandRegistry.Find` 查不到，于是被判为非特权命令；只要插件有 `commands`，就能执行本应需要 `commands.admin` 的 `plugins stats`。
- **期望**：命令名解析应与真实执行路径一致（引号、BOM、零宽字符都要先规范化）。
- **复现/证据**：audit1，AuditPlugin 的 `auditguard` 执行 `"plugins" stats` 成功：
  - `audit1-console.log:604` `PluginAudit 'AuditPlugin' Execute: "plugins" stats`
  - `audit1-console.log:605` `AUDITGUARD RESULT: 插件运行统计：`
- **修复建议**：改用 `ServerCommand.Tokenize(commandLine)`，取第一个 token 做 `Find`；或明确拒绝命令名本身被引号包裹的输入。

---

### BUG-009 【已修复】 TUI 鼠标 Y 坐标 1-based 当 0-based 用，选中错位

- **级别**：P1 ｜ **状态**：静态确认 ｜ **模块**：TUI
- **位置**：`src/ValleyRain/Cli/Tui/TuiInput.cs:41-45`、`src/ValleyRain/Cli/Tui/TuiApp.cs:2022`、`TuiApp.cs:2044`、`TuiApp.cs:2050-2059`
- **现象**：`TuiInputEvent.MouseY` 注释明确是 **1-based terminal row**，但 `TuiApp` 用它直接和 0-based 的 `inputRow = screen.Height - 2` 比较，并用 `index = ev.MouseY - 3` 计算玩家下标。结果是点击输入行/玩家列表整体偏移一行，可能选中错误玩家（甚至触发踢人/操作）。
- **期望**：鼠标坐标统一为 0-based 再参与布局计算。
- **复现/证据**：静态确认；需交互式 TUI 人工点击验证。
- **修复建议**：在 `HandleMouse` 开头 `int row = ev.MouseY - 1;`，后续全部改用 `row`；或在 `TuiInput` 输出时统一转 0-based。

---

### BUG-010 【已修复】 `saves use` 设置被下一次自动保存回写

- **级别**：P1 ｜ **状态**：静态确认 ｜ **模块**：存档切换
- **位置**：`src/ValleyRain/Program.Commands.cs:500-521`、`src/ValleyRain/SaveManager.cs:87`、`SaveManager.cs:260-268`
- **现象**：`saves use` 只修改 `Paths.WorldSave` 并提示“重启后生效”。但运行中的 `WriteWorldSave` 会用当前 `ActiveWorldFolder` 保存，并在 260-268 行把 `Paths.WorldSave` 改回当前世界、标记编辑并写盘。用户的选择在下一次自动保存时被覆盖，重启后仍回到旧世界。
- **期望**：运行中切换世界应明确禁止，或先完成当前世界保存并真正切换；保存流程不应改写用户显式选择。
- **复现/证据**：静态确认；`WriteWorldSave` 的回写逻辑与 `saves use` 的提示矛盾。
- **修复建议**：`saves use` 在服务器运行中返回“先 stop 再切换”；或引入“下次启动世界”独立配置键，避免与当前运行世界共用 `Paths.WorldSave`。

---

### BUG-011 【已修复】 `setdate 9 1`、`settime 1275` 可写入非法状态

- **级别**：P1 ｜ **状态**：已复现 ｜ **模块**：命令 / 日期时间
- **位置**：`src/ValleyRain/Program.Commands.cs:568-605`、`Program.Commands.cs:607-617`
- **现象**：
  - `Enum.TryParse<Season>("9", ...)` 会接受数字字符串并返回 true，即使 9 不是合法季节；`ApplyDate` 直接写 `Game1.season = 9`，保存后存档季节为 `9`。
  - `settime` 只校验 600-2500，不校验分钟位；`1275` 会被接受并显示为 `12:75`。
- **期望**：季节必须是 Spring/Summer/Fall/Winter（或 0-3 且 `Enum.IsDefined`）；时间必须 `HHMM` 且分钟 < 60、小时在合理范围。
- **复现/证据**：audit10；存档中写入 `Y1 9 1`，并已确认 `settime 1275` 会写入 `12:75`。
- **修复建议**：使用 `Enum.TryParse` 后追加 `Enum.IsDefined(season)`；新增 `TryParseGameTime`，校验 `time % 100 < 60` 且 `time / 100` 在 6-26（或按游戏规则）。`setdate` 可选时间参数复用同一校验。

---

### BUG-012 【已修复】 PluginScheduler 三个集合无锁，可并发破坏

- **级别**：P1 ｜ **状态**：静态确认 ｜ **模块**：插件调度
- **位置**：`src/ValleyRain/Plugins/PluginScheduler.cs:34-92`、`PluginScheduler.cs:122-156`
- **现象**：`_jobs`（Dictionary）、`_queue`（PriorityQueue）、`_daily`（List）没有锁。`Tick()` 在模拟线程读写，而插件可以从自己的线程/异步回调调用 `Schedule`、`ScheduleOnce`、`Cancel`，造成集合并发修改、任务丢失或异常。
- **期望**：调度器的注册与执行线程安全，或明确限定只能在主线程调用。
- **复现/证据**：静态确认；当前示例未触发，但 API 未限制调用线程。
- **修复建议**：给三个集合加统一 `lock`；或 `Schedule*` 通过 `Program.RunOnMainThread` 排队到模拟线程执行。

---

### BUG-013 【已修复】 仓库 search / 按名安装同步下载，阻塞模拟线程

- **级别**：P1 ｜ **状态**：静态确认 ｜ **模块**：插件仓库 / 命令
- **位置**：`src/ValleyRain/Program.Commands.cs:1024-1035`、`Program.Commands.cs:1777`、`src/ValleyRain/Plugins/PluginRepository.cs:174-224`
- **现象**：`plugins search` 与 `plugins install <仓库名>` 在命令处理线程（模拟线程）上同步执行 HTTP 请求。网络慢或仓库不可达时，整个模拟循环停摆，所有客户端延迟升高甚至超时。
- **期望**：网络操作放到后台线程，完成后通过 `RunOnMainThread` 回主线程输出结果（`plugins update` 已是这种模式）。
- **复现/证据**：静态确认。
- **修复建议**：把 `PluginRepository.Search/Resolve/Download` 包进 `Task.Run`，结果用 `Program.RunOnMainThread` 写回；命令先返回“正在查询…”。

---

### BUG-014 【已修复】 TUI CONIN$ 失败回退标准输入后，Stop 会关闭进程 stdin

- **级别**：P1 ｜ **状态**：静态确认 ｜ **模块**：TUI / 终端
- **位置**：`src/ValleyRain/Cli/Tui/TuiInput.cs:263-274`、`TuiInput.cs:97-107`
- **现象**：Windows 下优先打开私有 `CONIN$`；失败时回退 `GetStdHandle(StdInputHandle)` 并赋给 `readHandle`。`Stop()` 对 `readHandle` 无条件 `CloseHandle`，于是把继承来的标准输入句柄关掉，之后的 CLI 读取/子进程 stdin 都会失效。
- **期望**：只关闭自己创建的 `CONIN$` 句柄；回退句柄不能关闭。
- **复现/证据**：静态确认。
- **修复建议**：记录 `ownsReadHandle` 标志，仅当句柄来自 `CreateFileW` 时才 `CloseHandle`；回退路径只停止线程，不关闭句柄。

---

### BUG-015 【已修复】 插件包部分加载失败时不卸载 ALC

- **级别**：P1 ｜ **状态**：静态确认 ｜ **模块**：插件加载
- **位置**：`src/ValleyRain/Plugins/PluginHost.cs:488-503`
- **现象**：`PluginPackage.LoadAll` 返回 error 时，`LoadRecord` 只设置 `Failed/Failure` 并 `return`，没有释放可能已创建的 `PackageLoadContext`/`PluginPackageRuntime`，也没有清理已加载程序集。反复安装损坏包会累积不可回收的 ALC。
- **期望**：失败路径应释放 runtime/ALC，并保证 `_loaded` 中没有半加载实例。
- **复现/证据**：静态确认；坏 ZIP/ApiVersion 不兼容场景可重复触发。
- **修复建议**：在 error 分支调用 `runtime?.Dispose()`（若存在）并 `UnloadPackage(record.Stem)`；确保 `LoadAll` 在异常时回滚自己创建的上下文。

---

### BUG-016 【已修复】 `plugins update` 下载不校验 sha256

- **级别**：P1 ｜ **状态**：静态确认 ｜ **模块**：插件更新
- **位置**：`src/ValleyRain/Program.Commands.cs:1138-1145`
- **现象**：更新流程只调用 `PluginInstaller.Download(target.UpdateUrl!, out temp)`，没有校验哈希；而 `plugins install` 路径支持 `expectedSha256`。被篡改的更新包会被直接替换并加载。
- **期望**：更新与安装使用同等完整性校验。
- **复现/证据**：静态确认；AuditPlugin 的 `plugin.json` 可声明 updateUrl，但未见 sha 字段被读取。
- **修复建议**：在清单/仓库条目中增加 `sha256` 并在更新时校验；失败则删除临时文件并保留旧包。

---

### BUG-017 【已修复】 控制台 `who` 无参数报“找不到在线玩家 '自己'”

- **级别**：P2 ｜ **状态**：已复现 ｜ **模块**：控制台命令
- **位置**：`src/ValleyRain/Program.Commands.cs:427-445`
- **现象**：控制台执行 `who` 时 `context.SenderId` 为 0，`TryFindFarmerById(0)` 失败，最终输出“找不到在线玩家 '自己'”。聊天中执行同样命令则正常。
- **期望**：控制台无参数时输出服务器概览/提示用法，或解析为 host；不要把它当玩家查询。
- **复现/证据**：`audit1-console.log:227` `找不到在线玩家 '自己'。`；紧接着带参数 `who Owner` 能正常输出（`:228` 之后）。
- **修复建议**：`SenderId == 0` 且无参数时，列出在线玩家或提示 `who <player>`。

---

### BUG-018 【已修复】 CapabilityProbe 消息退订泄漏、移动玩家后不还原

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：示例插件 / 自检
- **位置**：`samples/CapabilityProbe/CapabilityProbe.cs:248-253`、`CapabilityProbe.cs:404-406`、`CapabilityProbe.cs:473-503`
- **现象**：
  - `Messaging.Subscribe("probe.channel", _ => received = true)` 与 `Unsubscribe("probe.channel", _ => { })` 使用两个不同的 lambda，退订无效，订阅永久泄漏；每次热重载都会多一份处理器。
  - 集成测试把玩家传送到箱子/圈地旁，结束后没有恢复原位置，可能把 Owner 留在测试点。
- **期望**：自检不应改变世界状态或留下订阅。
- **复现/证据**：静态确认；`services/messaging` 仍显示 PASS，因为只检查了“收到消息”，没有检查退订。
- **修复建议**：保存 `IDisposable subscription` 并 `Dispose()`；测试前记录 `Position/currentLocation`，`finally` 中恢复。

---

### BUG-019 【已修复】 损坏 claims/permissions 会被空模型覆盖

- **级别**：P2 ｜ **状态**：已复现 ｜ **模块**：保护 API / 持久化
- **位置**：`src/ValleyRain/Plugins/ProtectionApi.cs:340-360`（Claims 加载）、对应的 permissions 加载逻辑
- **现象**：JSON 解析失败时只记录 `Warn`，然后返回空模型；后续任何 `SaveLocked()` 都会把空模型写回原文件。`claims.json` 变成 `{"Claims":[]}`，`permissions.json` 的 `Grants` 变成 `{}`，原有保护数据丢失。
- **期望**：损坏文件应被隔离/备份，且在确认可写回之前不要覆盖。
- **复现/证据**：audit12：
  - `audit12-corrupt.log:99` permissions 解析失败告警
  - 脚本随后检查到 `claims.json` 为 `{"Claims":[]}`、permissions grants 为空（测试结束已从备份还原）
- **修复建议**：解析失败时把原文件重命名为 `.corrupt-<时间戳>`；加载空模型但设置 `ReadOnly` 标志，禁止保存覆盖；每次正常保存前保留 `.bak`。

---

### BUG-020 【已修复】 Claim `Rename` 不检查重名

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：保护 API
- **位置**：`src/ValleyRain/Plugins/ProtectionApi.cs:223-240`
- **现象**：`Rename` 只校验空名和权限，未检查同世界内是否已有同名区域，可产生两个同名 claim，后续按名查找/命令操作产生歧义。
- **期望**：区域名在同一世界内唯一（或明确允许重名并提供 ID 操作）。
- **复现/证据**：静态确认。
- **修复建议**：在 `lock` 内检查 `Model.Claims.Any(c => c.Id != id && c.Name.Equals(name, OrdinalIgnoreCase))`，冲突时返回错误。

---

### BUG-021 【已修复】 `/lockaccess` 挂 `protection.admin`，所有者无法授权成员

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：示例保护插件
- **位置**：`samples/ProtectionPlugin/ProtectionPlugin.cs:58-63`
- **现象**：`lockaccess` 声明 `Permission("protection.admin")`，但 API 的 `CanManage` 语义是“所有者或管理员”。普通玩家锁了箱子后，无法用该命令添加访问成员，只能找管理员。
- **期望**：所有者应能管理自己锁的箱子。
- **复现/证据**：静态确认。
- **修复建议**：把命令权限改为 `protection.lock`（或新增 `protection.lock.access`），在处理器内部按 `ContainerLocks` 的所有者判断授权。

---

### BUG-022 【已修复】 `plugins perm grant` 对无 players 能力的插件失败

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：插件权限
- **位置**：`src/ValleyRain/Plugins/PermissionApi.cs:152-159`、`PermissionApi.cs:176-179`、`src/ValleyRain/Program.Commands.cs:1685-1711`
- **现象**：控制台 `plugins perm grant <玩家> <节点>` 遍历插件并调用 `IPermissionService.Grant`；`Grant/Revoke` 内部要求插件拥有 `players` 能力。对于只声明 `chat` 之类能力的插件，授权总是失败，命令报“部分插件未更新”。
- **期望**：控制台授权是对插件权限数据的服务端管理操作，不应要求插件声明 `players`。
- **复现/证据**：静态确认；权限检查路径明确。
- **修复建议**：为控制台提供内部授权入口（绕过 `_access`），或把 `Grant/Revoke` 的能力检查移到插件调用侧而非控制台路径。

---

### BUG-023 【已修复】 旧式事件 `-=` 为空实现，退订无效

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：插件 API / 事件
- **位置**：`src/ValleyRain/Plugins/PluginApi.cs:537-543` 及后续同类属性
- **现象**：旧式 `event Action<T> Xxx { add => Subscribe(...); remove { } }` 的 `remove` 为空。插件使用 `Xxx -= handler` 时不会真正退订，处理器会一直保留到插件卸载。
- **期望**：`-=` 应与 `+=` 对称。
- **复现/证据**：静态确认。
- **修复建议**：在 `remove` 中调用 `PluginEventBus.Unsubscribe(_plugin, handler, ...)`；或让 `add` 返回的 `IDisposable` 成为唯一推荐用法，并在文档中标注旧式事件不可退订。

---

### BUG-024 【已修复】 自动重载无法加载运行中新放入的 `.vsp`

- **级别**：P2 ｜ **状态**：已复现 ｜ **模块**：插件自动重载
- **位置**：`src/ValleyRain/Plugins/PluginPackageWatcher.cs:147-157`、`PluginHost.cs:826-830`
- **现象**：文件监视器发现新 `.vsp` 后调用 `PluginHost.Reload(stem)`，但 `Reload` 依赖 `FindDiscovered(name)`；运行中新放入的包不在启动时构建的 `_discovered` 列表里，于是失败“找不到插件”。
- **期望**：新包应被当作“安装 + 加载”处理，而不是“重载已有插件”。
- **复现/证据**：audit9：
  - `audit9-autoreload.log:160` `Auto-reload watching ...`
  - `audit9-autoreload.log:164` `Auto-reload of 'AuditPlugin' failed: 找不到插件 'AuditPlugin'。`
- **修复建议**：`Reload` 找不到时回退到 `CreateRecord/AddRecord/LoadRecord`（并刷新 `_discovered`）；或监视器直接调用新的 `LoadNewPackage(path)`。

---

### BUG-025 【已修复】 ValleyClient 非法数字参数在 try 外抛异常

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：无头客户端
- **位置**：`src/ValleyClient/Program.cs:30`、`src/ValleyClient/Program.cs:299-326`
- **现象**：`new ClientArgs(args)` 在 `try` 之前构造；构造函数里大量 `int.Parse(args[++i])`。传入 `--slot abc`、`--timeout x` 等非法值会直接抛 `FormatException`，进程以未处理异常退出，而不是给出用法提示。
- **期望**：参数解析失败应输出清晰错误并返回非零码。
- **复现/证据**：静态确认。
- **修复建议**：改用 `int.TryParse`，失败时 `Log.Error` 并 `return 2`；或把 `ClientArgs` 构造放进 `try`。

---

### BUG-026 【已修复】 FarmApi 收获品质缺少金肥料银星保底

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：Farm API
- **位置**：`src/ValleyRain/Plugins/FarmApi.cs:361-370`
- **现象**：品质公式与原版大体一致，但缺少 `fertilizerQualityBoostLevel >= 3` 时的银星保底逻辑。使用金肥料时，插件收获的品质可能低于原版。
- **期望**：与原版 `Crop.harvest` 的品质判定一致。
- **复现/证据**：静态对比确认；审计代理最初提出的“再生作物无限刷”与“概率放大”均已证伪（见第 7 节）。
- **修复建议**：按原版逻辑在 `boost >= 3` 时补 `quality = Math.Max(quality, 2)`（以 1.6.15 反编译结果为准）。

---

### BUG-027 【已修复】 WelcomePlugin 发送失败仍记录成功

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：示例插件
- **位置**：`samples/WelcomePlugin/WelcomePlugin.cs:57-76`、`WelcomePlugin.cs:78-84`
- **现象**：`SendPrivate` 内部在 `Game.Message` 返回错误时会 `Warn`，但 `OnPlayerJoined` 最后无条件 `Logger.Info("已向 ... 发送欢迎消息。")`，日志与事实不符，排障时容易误判。
- **期望**：只有所有发送成功时才记录成功。
- **复现/证据**：静态确认。
- **修复建议**：让 `SendPrivate` 返回 `bool`，汇总后按结果记录成功/失败。

---

### BUG-028 【已修复】 无法通过 TUI/控制台把 Motd 等设置为空

- **级别**：P2 ｜ **状态**：已复现 ｜ **模块**：TUI / 配置命令
- **位置**：`src/ValleyRain/Cli/Tui/TuiApp.cs:1966-1980`、`src/ValleyRain/Program.Commands.cs:1439-1445`
- **现象**：
  - TUI 设置页把空值拼成 `config set <Key>`（无第三个参数），控制台解析报“用法：config set <键> <值>”，无法清空 `Host.Motd` 等非必填项。
  - 控制台直接执行 `config set Host.Motd` 同样报用法；没有表达空字符串的语法。
- **期望**：支持显式空值（例如 `config set Host.Motd ""`）。
- **复现/证据**：`audit1-console.log` 中 `config set Host.Motd` 报用法；TUI 代码路径确认。
- **修复建议**：`SubmitCommand` 对空值发送 `config set <Key> ""`；`config set` 接受第三个 token 为空字符串（`ServerCommand.Tokenize` 已保留引号空参数）。

---

### BUG-029 【已修复】 LoginPlugin 换图即重置锚点，`KickOnMove` 可绕过

- **级别**：P2 ｜ **状态**：静态确认 ｜ **模块**：示例插件 / 登录门禁
- **位置**：`samples/LoginPlugin/LoginPlugin.cs:215-222`、`LoginPlugin.cs:231`
- **现象**：未登录玩家只要切换地图（走门/传送），代码就把当前位置记为新的锚点并 `continue`，不会判定为“离开进服位置”。因此 `KickOnMove` 对“先走到门口换图”的玩家失效。
- **期望**：未登录状态下的换图应视为逃逸，踢出或传送回初始点。
- **复现/证据**：静态确认；与 BUG-005 的传送能力缺失叠加。
- **修复建议**：记录首次加入位置，换图时比较的是“首次位置”而不是“上一帧位置”；换图即踢或回拉。

---

### BUG-030 【已修复】 RulesEngine 在线人数含 host，与其他模块口径不一致

- **级别**：P2 ｜ **状态**：已复现 ｜ **模块**：规则引擎 / 聊天
- **位置**：`src/ValleyRain/Plugins/RulesEngine.cs:377-386`
- **现象**：`OnlineCount()` 从 1 开始（把不可见的 host 算进去），而 WelcomePlugin / ServerInfo 使用 `Server.PlayerCount`（只算真实 farmhand）。同一时刻规则说“在线 2 人”，欢迎语说“当前在线 1/4”。
- **期望**：所有对外展示的在线人数口径一致（建议都不含 host）。
- **复现/证据**：`audit7-ratelimit.log:216` 规则欢迎语“在线 2 人”，`:222` Welcome 显示“当前在线 1/4”；audit2 中同样出现 3 人 vs 2/4。
- **修复建议**：`OnlineCount()` 改为 `Game1.otherFarmers.Count`（或复用 `PlayerCount`），并统一文档说明。

---

### BUG-031 【已修复】 切换 TUI/CLI 时终端输入缓冲区不清理

- **级别**：低危 ｜ **状态**：静态确认 ｜ **模块**：终端
- **位置**：`src/ValleyRain/ConsoleCommandReader.cs:181-189`、`src/ValleyRain/Cli/Terminal.cs:162-175`
- **现象**：CLI 交互模式下按 F6 切到 TUI 时直接 `Terminal.HidePrompt()` 返回，没有清空 `promptBuffer`；之后再次切回 CLI，`ShowPrompt` 会把之前未提交的半截命令重新画出来。
- **期望**：模式切换时清空输入缓冲。
- **复现/证据**：静态确认。
- **修复建议**：提供 `Terminal.ResetPrompt()`（清空 buffer + 重绘），在 F6 两个方向切换时调用。

---

### BUG-032 【已修复】 F1 帮助层不清理页面临时状态

- **级别**：低危 ｜ **状态**：静态确认 ｜ **模块**：TUI
- **位置**：`src/ValleyRain/Cli/Tui/TuiApp.cs:1084-1088`、`TuiApp.cs:1393-1415`
- **现象**：F2/F3/F5 走 `TogglePage` 会清理编辑框、搜索、删除确认等状态；F1 直接切换 `overlay = Help`，不清理。若在“删除确认”或“编辑中”按 F1，再按 F1 返回，页面仍处于待确认/编辑状态，容易误操作。
- **期望**：帮助层应作为纯覆盖层，不改变也不保留页面的临时状态；或在打开帮助时取消待确认。
- **复现/证据**：静态确认；需人工交互确认。
- **修复建议**：F1 分支复用 `TogglePage(Overlay.Help)`，或在打开帮助时清空 `pendingConfirm/pluginDeleteConfirm/savesDeleteConfirm`。

---

### BUG-033 【已修复】 `Plugins.AutoReload` 标注“需重启”但实际立即生效

- **级别**：低危 ｜ **状态**：静态确认 ｜ **模块**：设置
- **位置**：`src/ValleyRain/Commands/ServerSettings.cs:302-307`、`ServerSettings.cs:460`、`Program.Commands.cs:1456-1459`
- **现象**：设置项声明 `needsRestart: true`，命令提示“重启服务器后生效”；但 `ApplySideEffects` 会立即调用 `PluginPackageWatcher.Start/Stop`。实际是立即生效，提示具有误导性。
- **期望**：要么立即生效并去掉“需重启”，要么不在运行时应用。
- **复现/证据**：静态确认。
- **修复建议**：把该设置的 `needsRestart` 改为 false，并在提示中说明“已立即生效”。

---

### BUG-034 【已修复】 设置先应用后持久化，保存失败时运行态与磁盘不一致

- **级别**：低危 ｜ **状态**：静态确认 ｜ **模块**：设置
- **位置**：`src/ValleyRain/Commands/ServerSettings.cs:106-146`
- **现象**：`Set` 先 `setting.Write(value)` 和 `ApplySideEffects`，最后才 `ConfigLoader.Save()`；若保存失败只记录，不返回错误。命令仍可能显示“已保存/已设置”，但重启后丢失。
- **期望**：保存失败应回滚运行态或明确报错。
- **复现/证据**：静态确认。
- **修复建议**：先校验并尝试保存，成功后再应用副作用；或保存失败时回滚旧值并返回错误。

---

### BUG-035 【误报】 ClientBootstrap 未把本地 farmer 加入 `location.farmers`

- **级别**：低危 ｜ **状态**：静态确认 ｜ **模块**：无头客户端
- **位置**：`src/ValleyClient/ClientBootstrap.cs:106-115`
- **现象**：注释说“Keep `GameLocation.farmers` in sync”，但代码只设置 `farmhand.currentLocation = Game1.currentLocation`，没有把 farmer 加入 `Game1.currentLocation.farmers`。原版 `Debris.updateChunks` 在 `location.farmers` 为空时会提前返回，客户端磁吸/拾取可能因此不执行。
- **期望**：本地 farmer 应加入当前 location 的 farmers 列表，并在换图时同步移除/添加。
- **复现/证据**：静态确认；与 DebrisProbe 的失败现象一致。
- **修复建议**：在 `UseFarmhand` 和换图路径中维护 `currentLocation.farmers`；参考服务端 `HeadlessGameServer` 对 farmers 的维护方式。

---

### BUG-036 【已修复】 DebrisProbe 依赖服务端不存在的 `!debris` 处理器

- **级别**：低危 ｜ **状态**：已复现 ｜ **模块**：无头客户端 / 测试工具
- **位置**：`src/ValleyClient/DebrisProbe.cs:55-61`；服务端全仓无 `!debris` 聊天处理器
- **现象**：默认 `DebrisProbe` 通过聊天发送 `!debris <item> <chunks>` 请求服务端生成掉落物，但服务端没有注册该处理器。客户端永远收不到 debris，探针报“no debris received”，无法验证磁吸链路。
- **期望**：要么服务端提供调试命令，要么探针默认在客户端本地生成（`--no-spawn` 之外的本地模式）。
- **复现/证据**：audit11：
  - `audit11-debris-server.log:203` `<Debris> !debris (O)388 2 (cancelled by a plugin)`（当时未登录，被 LoginPlugin 取消；服务端也没有该命令）
  - 全仓搜索无 `!debris` 处理器。
- **修复建议**：增加一个仅调试模式可用的 `!debris` 服务端处理器，或让 DebrisProbe 默认走本地生成 + 观察服务端赋值路径，并在文档中写明前置条件。

---

### BUG-037 【已修复】 HeadlessClient 网络段无异常隔离

- **级别**：低危 ｜ **状态**：静态确认 ｜ **模块**：无头客户端
- **位置**：`src/ValleyClient/HeadlessClient.cs:68-86`、`src/ValleyClient/Program.cs:235-255`
- **现象**：`Tick` 只对 `currentLocation.UpdateWhenCurrentLocation` 做了 `Safe` 包装；`mp.UpdateEarly()`、`mp.UpdateLate()`、`Game1.currentLocation.wasUpdated` 等没有隔离。`RunIdle` 调用 `client.Tick` 也没有 try/catch。netcode 偶发异常会直接终止客户端进程。
- **期望**：客户端 tick 也应隔离异常，至少记录后继续/优雅退出。
- **复现/证据**：静态确认。
- **修复建议**：把 `UpdateEarly/UpdateLate` 包进 `Safe`；`RunIdle` 外层加 try/catch 并记录。

---

### BUG-038 【已修复】 TUI 宽字符宽度近似、非 SGR 转义序列可穿透

- **级别**：低危 ｜ **状态**：静态确认 ｜ **模块**：TUI / 终端安全
- **位置**：`src/ValleyRain/Cli/Style.cs:63-76`、`src/ValleyRain/Cli/Tui/TuiText.cs:13-33`、`TuiText.cs:39-86`
- **现象**：
  - `Style.CharWidth` 只覆盖常见 CJK 区间，组合字符、emoji、部分 Hangul jamo 等宽度不准，可能导致行错位。
  - `TuiText.Sanitize` 保留 `\u001b`，`Truncate` 只识别 SGR（`ESC[...m`）；玩家名/聊天内容中的 `ESC[2J`、OSC 等会原样写入终端，可能清屏、移动光标或注入终端控制序列。
- **期望**：终端输出应只允许 SGR 颜色序列，其他控制序列一律剥离；宽度计算使用更完整的 wcwidth。
- **复现/证据**：静态确认；需交互式 TUI 验证。
- **修复建议**：`Sanitize` 对 `ESC` 做白名单解析，仅保留 `ESC[...m`，其余丢弃；宽度表补充 emoji/组合字符处理。

---

## 6. 已确认通过的关键路径

以下路径在多轮回归中表现正常，记录在此以避免后续重复排查：

- **构建**：服务端、ValleyClient、6 个示例插件全部 0 警告 / 0 错误。
- **启动**：配置加载、世界选择、Content 加载、UDP 绑定、插件发现与启动。
- **联机**：握手、farmhand 列表、注册、错误密码、正常登录、退出、断线清理。
- **聊天与命令**：`help/list/who/time/status/say/money/tp/setdate/settime/kick/ban/op/deop/save/stop` 等基本路径；聊天限流确实丢弃并告警。
- **插件管理**：安装、删除、启用/禁用、重载、配置读写、权限列表/授权/撤销、doctor、stats。
- **插件平台**：`CapabilityProbe` 核心 20 项、集成 10 项全部 PASS；事件、命令、配置、调度、存储、消息、服务、资源、保护 API 均可调用。
- **保护 API**：圈地创建、成员管理、DenyEntry 拦截、容器锁、跨客户端持久化。
- **规则引擎**：规则加载、事件触发、动作执行、热重载。
- **兼容性**：`ApiVersion 99`、`MinimumServerVersion 99`、缺依赖、坏 ZIP 均被拒绝并移除安装包，服务端继续运行。
- **存档**：正常保存、重启加载、备份（在测试配置下）。

---

## 6.1 游戏内容审计（第二轮新增）

用户补充要求“也要测试游戏内容”。本轮新增 `ContentProbe` 测试插件，对 1.6.15 内容数据与运行时系统做了 27 项检查，并做了一次跨重启存档恢复验证。

### 6.1.1 数据完整性（15 项，全部 PASS）

| 检查 | 覆盖内容 |
|---|---|
| items/objects | `Game1.objectData` 全部对象均可由 `ItemRegistry.Create("(O)…")` 创建 |
| items/big-craftables | 全部大件物品可创建 |
| items/weapons | 全部武器可创建 |
| items/tools | 全部工具可创建 |
| data/crops | `DaysInPhase`、`RegrowDays`、`HarvestItemId` 有效 |
| data/locations-fish | 每个地点的鱼群 `ItemId` / `RandomItemId` 可解析 |
| data/locations-forage | 觅食表引用有效 |
| data/locations-artifacts | 远古斑点表引用有效 |
| data/characters | 角色显示名、生日、生日季节有效 |
| data/farm-animals | 动物显示名、House、成长/产出天数有效 |
| data/machines | 机器数据与额外消耗物品引用有效 |
| data/shops | 商店商品、交易物、随机商品引用有效 |
| data/festivals | 8 个固定节日日期全部正确，非节日不误判 |
| data/recipe-factory | 所有制作/烹饪配方都能 `createItem()` 生成有效产物 |
| data/locations-loaded | Farm/FarmHouse/Town/SeedShop/Beach/Forest/Mountain/BusStop/Backwoods/Railroad 均存在 |

### 6.1.2 运行时内容（12 项，全部 PASS）

| 检查 | 结果 |
|---|---|
| runtime/crop-parsnip | 防风草种植 → 逐日生长 → 成熟 → 收获，物品与移除状态正确 |
| runtime/crop-regrow | 绿豆（春季，RegrowDays=3，phases=[1,1,1,3,4]）首次收获后再生，3 天后再次成熟 |
| runtime/machine-state | 熔炉放置、设置产出、Ready 状态、清空状态正确 |
| runtime/building | 建造鸡舍 → 查询 → 拆除，建筑列表同步正确 |
| runtime/animal-produce | `dayUpdate` 年龄增长；`GetProduceID` 返回有效产物（无干草时不产蛋属正常饥饿行为） |
| runtime/npc-schedule | NPC 当日日程的所有目标地点都能解析 |
| runtime/gift-taste | Abigail 对紫水晶返回 `love` |
| runtime/festival-day | 设置春季 13 日后 `Utility.isFestivalDay()` 为 true，恢复春季 1 日后为 false |
| runtime/quest | 从 `Data/Quests` 取任务 → 添加 → 日志可见 → 移除 |
| runtime/recipe | 学习配方 → `Knows` 为 true → 遗忘 → `Knows` 为 false |
| runtime/mail | 从 `Data/Mail` 取信件 → 发送 → 邮箱中可见 |
| runtime/save | `World.Save()` 成功 |

### 6.1.3 跨重启存档恢复（1 项，PASS）

第一轮在测试世界留下四类标记并保存：

- 成熟防风草 `(O)24`；
- 熔炉及其产出 `(O)334`；
- 新建鸡舍；
- 已发送的邮件。

第二轮用 `--save <同一世界>` 重启，`ContentProbe` 自动读取 `markers.json` 并验证：

```text
CONTENT VERIFY PASS save/load-content
```

`Save` 日志同时显示 `Crops=1`，与标记作物一致。

### 6.1.4 内容审计结论

- **未发现新的游戏内容产品 BUG**。
- 首轮探针报出的 6 个 FAIL 均为探针误报，已修正探针逻辑：
  - `RegrowDays = -1` 是“非再生作物”的合法值，不是 0；
  - `SECRET_NOTE_OR_ITEM`、`RANDOM_ARTIFACT_FOR_DIG_SPOT`、`ITEMS_LOST_ON_DEATH` 等是全大写占位符，由代码动态替换；
  - 水晶arium、木桶等机器的 `OutputRules` 为空是代码驱动产出，属正常；
  - 蓝莓是夏季作物，春季测试会死亡；改用春季绿豆后通过。
- 动物在没有干草/放牧环境时 `fullness` 归零且不产蛋，属于饥饿行为，不是 bug；因此产物表改用 `GetProduceID` 验证。

证据：`audit13-content.log`、`audit14-content-reload.log`；测试插件源码在临时目录 `fixtures/ContentProbe`（审计产物，不倒灌仓库）。

## 7. 误报剔除与去重说明

审计过程中子代理提出过以下结论，经复核**不成立**，未计入 BUG 清单：

1. **“FarmApi 再生作物可无限刷”**：`dayOfCurrentPhase` 被设为 `RegrowDays`，而 `readyForHarvest` 要求 `dayOfCurrentPhase <= 0`，不会立即再次成熟。属于误报。
2. **“FarmApi 收获品质概率被放大”**：品质公式与原版一致，仅缺少金肥料保底（已单独记为 BUG-026），不存在“概率放大”。
3. **“LoginPlugin 冻结完全无效”**：门禁与冻结提示有效，真正的问题是能力声明缺失导致传送/踢人调用失败（BUG-005），以及换图重置锚点（BUG-029）。合并为两条，不重复计数。
4. **“DebrisProbe 失败是网络偶发”**：实际是服务端没有 `!debris` 处理器（BUG-036），不是网络问题。
5. **“RulesEngine 在线人数错误”**：不是算术错误，而是口径不一致（含 host），记为 BUG-030，不与其他欢迎语问题合并。

去重规则：

- 同一根因、不同表现 → 一个 BUG-ID，在“现象”中列全。
- 同一插件的不同缺陷 → 分开记录（如 LoginPlugin 的 BUG-005 与 BUG-029）。
- 测试工具缺陷与产品缺陷分开标注（如 BUG-036 标注为“测试工具”）。

---

## 8. 未覆盖范围与限制

以下内容本次**未能完整覆盖**，不能据此判定“无 BUG”：

1. **真实交互式 TUI 人工操作**：鼠标点击、F1-F6 切换、设置页编辑、删除确认、宽字符终端。BUG-009/031/032/038 均需人工复现。
2. **真实 Stardew Valley 客户端 + 客户端 Mod**：严格锁箱/圈地拦截依赖客户端 Mod 即时阻断，无头客户端只能验证服务端“尽力执行”路径。
3. **Linux / macOS**：仅在 Windows 验证；`liblwjgl_lz4.so` 路径与终端行为未测。
4. **长时间 soak / 并发压力**：未做数小时多客户端压力、内存增长、ALC 反复加载测试。
5. **真实公网 / NAT / 高延迟**：仅在本地回环测试。
6. **真实插件仓库网络**：更新测试使用本地 HTTP 服务。
7. **崩溃注入**：BUG-001 未做实际注入式崩溃（避免污染存档），为静态确认。
8. **恶意插件**：未测试插件主动调用内部 API、反射绕过能力限制等对抗场景。

---

## 9. 修复优先级建议（第二轮已执行）

### 第一批（P0，建议立即修复）

1. BUG-002：OP 判定改为 ID 优先，校验名字与存档一致。
2. BUG-003：`saves delete` 白名单 + 规范化路径校验。
3. BUG-007：读档失败中止启动或隔离原档。
4. BUG-004：更新/安装前强制卸载旧实例。
5. BUG-006：过夜期间泵网络包。
6. BUG-001：主循环异常隔离 + 退出前保存。
7. BUG-005：修正 LoginPlugin 清单与返回值检查。

### 第二批（P1）

1. BUG-008：命令守卫改用 `Tokenize`。
2. BUG-009：统一鼠标坐标。
3. BUG-010/011：修正世界切换与日期时间校验。
4. BUG-012/013：调度器加锁、网络操作异步化。
5. BUG-014/015/016：句柄所有权、ALC 释放、更新哈希校验。

### 第三批（P2 / 低危）

按模块批量处理：保护 API 数据安全（019/020/021）、插件 API 一致性（022/023）、自动重载（024）、示例插件（026/027/029）、TUI/客户端体验（009/031/032/035/037/038）。

---

## 附录 A：证据日志索引（临时目录）

> 路径：`C:\Users\mmm\AppData\Local\Temp\vr-audit`  
> 该目录为审计临时产物，已在第二轮修复后按用户要求清理；关键片段已内联在上文。

| 文件 | 内容 |
|---|---|
| `audit1-console.log` | 控制台全命令回归（含 `who`、`config set`、引号绕过） |
| `audit2-clients-server.log` | 三客户端联机、圈地、权限、持久化 |
| `audit2-client-owner/guest/late.log` | 各客户端视角 |
| `audit3-opspoof.log` | OP 冒名提权 |
| `audit3-client.log` | 冒名客户端输出 |
| `audit4-update.log` | 插件更新双实例 |
| `audit5-overnight.log` | 过夜超时 |
| `audit5-client.log` | 过夜客户端视角 |
| `audit6-delete.log` | 存档删除穿越 |
| `audit7-ratelimit.log` | 命令/聊天限流 |
| `audit8b-login.log` | 登录门禁、冻结/踢人观察 |
| `audit9-autoreload.log` | 新包自动重载失败 |
| `audit10-badseason.log` | 非法季节存档加载与覆盖 |
| `audit11-debris-server.log` / `audit11-debris-client.log` | DebrisProbe |
| `audit12-corrupt.log` | 损坏 claims/permissions |

## 附录 B：审计脚本

| 脚本 | 用途 |
|---|---|
| `run-audit1.ps1` | 控制台命令 |
| `run-audit2.ps1` | 三客户端联机 |
| `run-audit3.ps1` | OP 冒名 |
| `run-audit4.ps1` | 本地 HTTP 更新 |
| `run-audit5.ps1` | 过夜 |
| `run-audit6.ps1` | 删除穿越 |
| `run-audit7.ps1` | 限流 |
| `run-audit8.ps1` / `run-audit8b.ps1` | 持久化 / 登录 |
| `run-audit9.ps1` | 自动重载 |
| `run-audit10.ps1` | 非法季节 |
| `run-audit11.ps1` | DebrisProbe |
| `run-audit12.ps1` | 损坏保护数据 |

---

**报告结束。** 第二轮已按用户确认修复 36 项并复测；`BUG-006` 为部分修复，`BUG-035` 为误报。测试残留已清理。
