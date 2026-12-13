# ValleyRain 插件开发规范（API v6）

> 面向 `.vsp` 服务端插件开发者。完整接口参考见 [plugin-api.md](plugin-api.md)，浏览器版见 [wiki/plugins.html](wiki/plugins.html)。

## 1. 工程与打包

- 目标框架：`net8.0`，引用 `ValleyRain.csproj`（`Private=false`，运行期由宿主提供）。
- 入口：实现 `IValleyPlugin`；可选实现 `IPluginLifecycle`。
- 清单：`plugin.json`，建议声明 `ApiVersion: 6`、`Permissions`、`MinimumServerVersion`。
- 打包：

```powershell
dotnet build .\MyPlugin -c Release
.\tools\pack-plugin.ps1 -PluginDirectory .\MyPlugin -OutputPath .\plugins\MyPlugin.vsp
```

`pack-plugin.ps1` 会校验清单、权限拼写并输出 SHA-256，可用于仓库索引的 `sha256` 字段。
编辑器校验可使用 [plugin.schema.json](plugin.schema.json)。

## 2. 生命周期

```csharp
public sealed class MyPlugin : IValleyPlugin, IPluginLifecycle
{
    public string Name => "MyPlugin";
    public string Version => "1.0.0";
    public string Author => "you";

    public void OnLoad(IPluginContext context) { }   // 上下文创建后
    public void Initialize(IPluginContext context) { } // 世界就绪，注册命令/事件
    public void OnEnable() { }                        // 启用 / 重新启用
    public void OnDisable() { }                       // 停用 / 卸载前
    public void Shutdown() { }                        // 保存、退订、清理
    public void OnUnload() { }                        // 释放 ALC 前
}
```

宿主广播 `PluginLoaded`、`PluginEnabled`、`PluginDisabled`、`PluginUnloaded`，其他插件可观察。

## 3. 线程模型

- `Initialize`、事件、命令、`Schedule`、`RunOnMainThread` 都在模拟线程执行，可直接操作 `Game1`/`Farmer`。
- `RunAsync` 在线程池执行，**禁止**直接读写游戏状态；完成后用 `RunOnMainThread` 回到模拟线程。
- 不要在 `Initialize` 中阻塞等待网络；下载/更新交给 `plugins install/update`。

## 4. 事件与监听器

```csharp
context.Events.Subscribe<ChatMessageEventArgs>(
    args => { if (args.Message.Contains("bad")) args.Cancel = true; },
    EventPriority.Highest,
    ignoreCancelled: false);
```

- 优先级：`Lowest` → `Low` → `Normal` → `High` → `Highest` → `Monitor`。
- `Monitor` 最后执行；`ignoreCancelled` 跳过已取消事件。
- 返回的 `IDisposable` 可主动退订；卸载时自动清理。
- 普通 C# 事件（`context.Events.ChatMessage += ...`）仍可用，但无优先级。

## 5. 命令与权限

```csharp
context.PermissionService.Register("myplugin.use", "使用示例命令", false);

context.Commands.Create("mycommand")
    .Description("示例命令")
    .Usage("mycommand <text>")
    .Permission("myplugin.use")
    .Cooldown(TimeSpan.FromSeconds(2))
    .Aliases("mc")
    .Executor(ctx => ctx.Reply("hello"))
    .Register();
```

- OP 与控制台放行；其他玩家需要显式 `Grant` 或节点默认值。
- `Register()` 返回 `false` 表示名字/别名冲突。
- 插件通过 API 执行服务器命令会写入 `PluginAudit`，并受 `Plugins.CommandsPerMinute` 限制。

## 6. 配置、存储、资源与本地化

- 配置：`context.GetConfig<T>()` / `SaveConfig<T>()`，默认 `config.json`，原子写。
- 存储：`context.Storage`，落盘 `data/storage.json`，支持 `Get/Set/GetJson/SetJson/Remove/Contains/Clear/Flush`。
- 资源：`context.Resources` 读取程序集内嵌资源与插件目录数据文件；写入有路径穿越保护。
- 本地化：`lang/en.json`、`lang/zh.json`，`context.Localization.Get("key", "fallback {0}", value)`。
- 大对象持久化建议放 `DataDirectory`，不要把数据写入游戏 `Content`。

## 7. 调度

```csharp
context.Scheduler.Schedule(TimeSpan.FromMinutes(5), () => { /* 模拟线程 */ });
context.Scheduler.ScheduleOnce(TimeSpan.FromSeconds(30), () => { });
context.Scheduler.ScheduleDaily(() => { });
context.Scheduler.RunOnMainThread(() => { /* 下一 tick */ });
await context.Scheduler.RunAsync(() => File.ReadAllText(path));
```

异步任务异常被隔离并计入 `TaskErrors`；不要用异步任务直接改游戏状态。

## 8. 圈地与锁箱

```csharp
context.Claims.Create("home", owner, location, x, y, 16, 16, ClaimFlags.All, out Guid id);
bool canBuild = context.Claims.CanBuild(player, location, x, y);

context.ContainerLocks.Lock(owner, location, tileX, tileY);
bool canOpen = context.ContainerLocks.CanAccess(player, location, tileX, tileY);
```

- 监听 `ContainerOpenAttempt` 可取消未授权开箱；宿主会提示并把玩家推离。
- 监听 `PlayerMoved` 可对 `DenyEntry` 区域把玩家传送回上一格。
- 服务器侧是**尽力执行**：原版客户端开箱 UI 无法被服务端完全阻止；需要即时/严格拦截时搭配客户端 Mod。
- 示例：[`samples/ProtectionPlugin`](../samples/ProtectionPlugin/ProtectionPlugin.cs)。

## 9. 错误处理与版本

- 旧 API：`null` 成功、字符串错误。
- 新 API 可选 `PluginResult` / `PluginResult<T>` + `PluginErrorCode`。
- `PluginApiVersion.Current = 6`；`plugin.json.ApiVersion` 高于当前值会被拒绝。
- 破坏性升级提升 `Current` 并提供迁移说明；新增能力优先追加接口。

## 10. 上线检查清单

- [ ] `dotnet build -c Release` 通过，`plugin.json` 有 `ApiVersion`、`Permissions`。
- [ ] 命令名/别名不与内置或其他插件冲突。
- [ ] 事件监听有明确优先级与退订路径。
- [ ] 异步任务不触碰游戏状态；写文件使用原子替换。
- [ ] 卸载/停用时取消任务、释放监听器、Flush 存储。
- [ ] 使用 `plugins doctor` 检查加载、命令、任务与错误。
- [ ] 使用 `plugins perm grant|revoke <玩家> <节点>` 验证普通玩家的权限路径，不只依赖 OP。
- [ ] 领地/锁箱确认读写的是共享存储 `plugins/.shared/`，且卸载后数据仍在。
- [ ] 可运行 `samples/CapabilityProbe` 做核心 API 启动自检，确认 `PROBE SUMMARY` 无 FAIL；保护相关改动再开启 `Integration` 跑集成测试。
- [ ] 更新 `docs/plugin-api.md`、`docs/wiki/plugins.html` 与 schema（新增 API 时）。
