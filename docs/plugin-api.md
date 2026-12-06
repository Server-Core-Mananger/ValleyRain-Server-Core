# ValleyRain 插件系统：功能与 API 参考

> 适用版本：ValleyRain v0.6.14-alpha（插件 API v3）
> 相关源码：`src/ValleyRain/Plugins/`、`tools/pack-plugin.ps1`、`samples/`

插件（Plugin）是 ValleyRain 自有格式的**服务端扩展**：编译成 .NET 程序集，打包为 `.vsp`，放进 `plugins/` 即可加载。它与 SMAPI Mod 是两套平行体系——插件只跑在服务端进程内，不参与客户端。

API 设计参考 Paper/Bukkit 的分层方式：`IPluginContext` 下按领域拆成 `Players` / `World` / `Items` / `Farm` / `Scheduler` / `Commands` / `Messaging` / `Storage` / `Services`，同时保留一个扁平字符串风格的 `Game` 门面，方便脚本式写法。

---

## 1. 功能总览

| 能力 | 说明 |
| :--- | :--- |
| 包格式 `.vsp` | ZIP 容器，内含 `plugin.json` + 插件 DLL（可附私有依赖 DLL） |
| 多插件包 | 一个 `.vsp` 可在 `plugins` 数组里声明多个插件，共享一个加载上下文，可分别启停 |
| 隔离加载 | 每个包加载进独立、可回收的 `AssemblyLoadContext`；引用计数归零才卸载 |
| 热重载 | `plugins reload <名字\|all>` 重新读取磁盘上的 `.vsp`，无需重启服务端 |
| 依赖解析 | `Dependencies` 支持 `Name>=1.2.0`，按包拓扑排序加载 |
| 版本门槛 | `MinimumServerVersion` 低于当前服务端版本时拒绝加载 |
| 权限系统 | `permissions` 声明 `chat/players/world/commands/commands.admin/*`，运行时校验 |
| 在线安装/更新 | `plugins install <URL>`、`plugins update`、`plugins check-updates`（基于 `updateUrl`） |
| 命令注册 | 插件命令与内置命令同一套权限/作用域/别名机制 |
| 事件 | 17 个服务端事件，卸载自动退订 |
| 定时任务 | 间隔 / 一次性 / 每日任务，卸载自动取消 |
| 插件通信 | `Messaging` 发布订阅（同步派发、异常隔离） |
| 键值存储 | `Storage` 持久化到 `data/storage.json`，原子写入 |
| 独立配置 | `GetConfig<T>/SaveConfig<T>` 读写 `config.json`；`plugins config` 可在控制台/TUI 改 |
| 游戏 API | 玩家、物品、地点、对象、时间、天气、存档、事件、命令等 |
| 农场 API | 作物（种/浇/收/移除）、树木、动物、机器、建筑、邮件 |
| 跨插件服务 | `Services` 字符串键注册表，卸载自动清理，支持热重载 |
| 运行统计 | 加载耗时、事件/命令/任务次数与异常、最后错误；`plugins stats` 与 TUI 展示 |
| 规则引擎 | `rules/*.json` 条件 + 动作，无需编译插件即可扩展服务端行为 |
| 插件仓库 | `plugins/repositories.json` 索引，`plugins search` / `plugins install <名字>` |
| 故障隔离 | 初始化/事件/任务抛异常只影响该插件 |

---

## 2. 目录与包结构

```
ValleyRain/
  plugins/
    ExamplePlugin.vsp          # 单插件包
    ExamplePlugin/             # 同名数据目录（自动创建）
      config.json              # 插件配置
      data/storage.json        # IPluginStorage 数据
    BundleSample.vsp           # 多插件包
    BundleSample/
      BundleGreeter/           # 每个子插件独立目录
      BundleClock/
```

`.vsp` 内部结构：

```
ExamplePlugin.vsp
  plugin.json                  # 清单（可选，但强烈建议）
  ExamplePlugin.dll            # 入口程序集
  SomeLibrary.dll              # 私有依赖（可选，同包内自动解析）
```

加载器会跳过宿主程序集（`ValleyRain`、`Stardew Valley`、`StardewValley.GameData`、`MonoGame.Framework`、`xTile`、`Lidgren.Network`），其余 DLL 读入内存后加载。

---

## 3. `plugin.json` 清单

所有字段可选；缺省时回退到 `IValleyPlugin` 的属性值或包文件名。

| 字段 | 类型 | 默认 | 说明 |
| :--- | :--- | :--- | :--- |
| `Name` | string | 包文件名 | 插件名 / 包名，唯一标识 |
| `Version` | string | `1.0.0` | 供依赖方与更新检查比较 |
| `Author` | string | 空 | 作者 |
| `Description` | string | 空 | 说明 |
| `EntryType` | string? | 自动发现 | 单插件包内多个实现时指定完整类型名 |
| `MinimumServerVersion` | string? | 无 | 如 `0.6.14` |
| `Dependencies` | string[] | `[]` | `Name` 或 `Name>=1.2.0` |
| `Permissions` | string[] | `[]` | 能力声明；空 = 兼容模式（全部允许 + 启动警告） |
| `UpdateUrl` | string? | 无 | `plugins update` 下载地址，仅 http/https |
| `Plugins` | object[] | `[]` | 多插件包声明，见下 |

`plugins` 数组元素：

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `EntryType` | string | 必填，`IValleyPlugin` 的完整类型名 |
| `Name` | string? | 子插件名；缺省取类型短名 |
| `Version` / `Author` / `Description` | string? | 覆盖包级值 |
| `Permissions` | string[] | 覆盖包级权限；空则继承 |
| `Enabled` | bool | 默认 `true`；`false` 时随包发布但不启动 |

示例（单插件）：

```json
{
  "Name": "ExamplePlugin",
  "Version": "1.2.0",
  "Author": "ValleyRain",
  "Description": "插件系统示例。",
  "MinimumServerVersion": "0.6.14",
  "Permissions": [ "chat", "players", "world" ],
  "UpdateUrl": "https://example.com/ExamplePlugin.vsp"
}
```

示例（多插件包）：

```json
{
  "Name": "BundleSample",
  "Version": "1.0.0",
  "Permissions": [ "chat" ],
  "Plugins": [
    { "EntryType": "BundleSample.GreeterPlugin", "Name": "BundleGreeter" },
    { "EntryType": "BundleSample.ClockPlugin", "Name": "BundleClock", "Permissions": [ "chat", "world" ] }
  ]
}
```

---

## 4. 最小可运行插件

```csharp
using System;
using ValleyRain;

public sealed class MySettings
{
    public string Greeting { get; set; } = "欢迎 {player}！";
}

public sealed class MyPlugin : IValleyPlugin
{
    private IPluginContext _context = null!;
    private MySettings _settings = null!;

    public string Name => "MyPlugin";
    public string Version => "1.0.0";
    public string Author => "you";

    public void Initialize(IPluginContext context)
    {
        _context = context;
        _settings = context.GetConfig<MySettings>();

        context.RegisterCommand("ping", "ping", "返回 pong。",
            ctx => ctx.Reply($"pong（在线 {ctx.Server.PlayerCount} 人）"));

        context.Events.PlayerJoined += args =>
        {
            IPlayer? player = context.Players.Find(args.PlayerId);
            player?.Message(_settings.Greeting.Replace("{player}", player.Name));
        };
    }

    public void Shutdown() => _context.Storage.Flush();
}
```

编译（引用 `ValleyRain.dll`，`net8.0`）→ 打包：

```powershell
dotnet build .\MyPlugin -c Release
.\tools\pack-plugin.ps1 -PluginDirectory .\MyPlugin -OutputPath .\plugins\MyPlugin.vsp
```

---

## 5. API 参考

### 5.1 `IValleyPlugin`

```csharp
public interface IValleyPlugin
{
    string Name { get; }
    string Version { get; }
    string Author { get; }

    void Initialize(IPluginContext context);  // 模拟线程，世界加载完成、开服前调用一次
    void Shutdown();                          // 卸载/关服时调用（关服场景世界已保存）
}
```

### 5.2 `IPluginContext`

| 成员 | 类型 | 说明 |
| :--- | :--- | :--- |
| `PluginName` | `string` | 插件名 |
| `PluginDirectory` | `string` | 插件数据根目录（单插件包 `plugins/<包>/`，多插件包 `plugins/<包>/<插件>/`） |
| `DataDirectory` | `string` | `PluginDirectory/data/`，已自动创建 |
| `Manifest` | `PluginManifest` | 解析并应用覆盖后的清单 |
| `Logger` | `IPluginLogger` | 分类日志 `Plugin:<名字>` |
| `Server` | `IServerInfo` | 只读实时状态 |
| `Events` | `IPluginEvents` | 事件，卸载自动退订 |
| `Players` | `IPlayerService` | 玩家查询与操作 |
| `World` | `IWorldService` | 地点、对象、时间、天气、存档 |
| `Items` | `IItemService` | 物品元数据 |
| `Farm` | `IFarmService` | 作物、树木、动物、机器、建筑、邮件 |
| `Services` | `IPluginServiceRegistry` | 跨插件服务注册表（卸载自动清理） |
| `Metrics` | `IPluginMetrics` | 本插件运行计数 |
| `Scheduler` | `ISchedulerService` | 插件作用域定时任务 |
| `Commands` | `ICommandService` | 注册/注销/执行命令 |
| `Messaging` | `IPluginMessaging` | 插件间消息 |
| `Storage` | `IPluginStorage` | 键值持久化 |
| `Game` | `IGameApi` | 扁平字符串门面（旧写法兼容） |
| `LoadedPlugins` | `IReadOnlyList<string>` | 当前已加载插件名 |
| `Permissions` | `IReadOnlyList<string>` | 实际授予的权限 |
| `HasPermission(string)` | `bool` | 查询权限 |
| `RegisterCommand(...)` | 方法 | 等价于 `Commands.Register` |
| `BroadcastChat(string)` | 方法 | 全员广播（需要 `chat`） |
| `GetConfig<T>` / `SaveConfig<T>` | 方法 | 读写 `config.json` |

### 5.3 `IPluginLogger`

```csharp
void Debug(string message);
void Info(string message);
void Warn(string message);
void Error(string message, Exception? exception = null);
```

### 5.4 `IServerInfo`

| 成员 | 说明 |
| :--- | :--- |
| `PlayerCount` / `MaxPlayers` | 已认证联机玩家数（不含虚拟主机）/ 上限 |
| `FarmName` / `WorldFolder` | 农场名 / 存档目录名 |
| `Calendar` | `Y1 spring 3, 09:00` 形式 |
| `OnlinePlayers` | 在线玩家名列表（`IPlayerService.OnlineNames` 会额外包含虚拟主机） |
| `Version` | 服务端版本 |
| `Uptime` | 进程运行时长 |
| `IsClockRunning` | 世界时钟是否在推进（有人在线、非节日、未显式暂停） |
| `IsPaused` | `IsClockRunning` 的反面；无人在线时通常为 `true` |
| `IsFestivalDay` / `FestivalName` | 今天是否节日 / 节日名 |
| `LoadedPlugins` | 已加载插件名 |

### 5.5 `IPlayerService` 与 `IPlayer`

```csharp
public interface IPlayerService
{
    IReadOnlyList<IPlayer> Online { get; }
    IReadOnlyList<string> OnlineNames { get; }
    int Count { get; }
    IPlayer? Find(string nameOrId);
    IPlayer? Find(long id);
    bool IsOnline(string nameOrId);
    bool IsOperator(string nameOrId);
    IReadOnlyList<string> Operators { get; }
    string? Kick(string nameOrId, string reason = "");
}
```

`IPlayer` 每次访问都会重新解析对应 `Farmer`，所以可以安全地长期持有：

| 成员 | 权限 | 说明 |
| :--- | :--- | :--- |
| `Name` / `Id` / `IsOnline` / `IsHost` / `IsOperator` | - | 基本信息 |
| `LocationName` / `TileX` / `TileY` | - | 位置 |
| `Money { get; set; }` | `players` | 个人金币 |
| `Stamina { get; set; }` / `MaxStamina` / `Level` | `players`（写） | 体力与等级 |
| `Health { get; set; }` / `MaxHealth` / `IsExhausted` | `players`（写） | 生命、生命上限、是否力竭 |
| `Heal()` | `players` | 恢复体力与生命并清除力竭 |
| `SkillLevel("farming"/"mining"/"foraging"/"fishing"/"combat"/"luck")` | - | 技能等级 |
| `Inventory` | - | `(O)388 x5 (木材)` 形式快照 |
| `InventoryItems` | - | 结构化背包快照：`Slot/ItemId/QualifiedId/Name/Stack/Quality` |
| `Message(text)` | `chat` | 私聊 |
| `Kick(reason)` | `players` | 踢出 |
| `Teleport(x, y)` | `players` | 同地图传送 |
| `TeleportTo(location, x, y)` | `players` | 跨地图传送 |
| `GiveItem(itemId, count, quality)` | `players` | 发放物品（背包满掉在脚下） |
| `CountItem` / `RemoveItem` | 读 / `players` | 背包物品统计与扣除 |
| `GetFriendshipPoints` / `GetFriendshipHearts` | - | 好感度 |
| `SetFriendshipPoints` / `AddFriendshipPoints` | `players` | 修改好感度 |

### 5.6 `IWorldService` 与 `ILocation`

| 成员 | 权限 | 说明 |
| :--- | :--- | :--- |
| `LocationNames` / `LocationCount` / `Exists` / `Get` / `Farm` | - | 地点查询 |
| `Locations` | - | 所有已加载地点的 `ILocation` 快照列表 |
| `DebrisCount(location)` / `Debris(location)` | - | 掉落物数量 / 一行描述列表 |
| `ClearDebris(location)` | `world` | 清空指定地点的掉落物，返回清除数量并重新同步 |
| `Warp(player, location, x, y)` | `players` | 传送玩家（等价 `IPlayer.TeleportTo`） |
| `DropItem(location, x, y, itemId, count, quality)` | `world` | 在地上生成物品 |
| `Resync()` | - | 向所有客户端重发地图 |
| `Save()` / `Backup()` | `world` | 立即存档 / 备份 |
| `TimeOfDay { get; set; }` | `world`（写） | 600-2600 |
| `Year` / `Season { get; set; }` / `DayOfMonth { get; set; }` | `world`（写） | 日期 |
| `IsTimePaused { get; set; }` | `world`（写） | 暂停时间流逝 |
| `IsFestivalDay` / `FestivalName` | - | 节日 |
| `SetDate(season, day, time)` | `world` | 一次性改日期与时间 |
| `Weather { get; set; }` / `WeatherForTomorrow { get; set; }` | `world`（写） | `sunny/rain/storm/snow/wind/greenrain`（支持中文别名） |
| `IsRaining` / `IsSnowing` / `IsLightning` / `IsDebrisWeather` | - | 当前天气标志 |
| `NpcNames` / `GetNpcLocation` / `GetNpcSchedule` | - | NPC 查询（位置与日程只读） |

`ILocation`：`Name/DisplayName/IsOutdoors/IsFarm/IsGreenhouse`、`FarmerCount/ObjectCount/AnimalCount/BuildingCount/DebrisCount`、`Farmers/Characters/Animals/Buildings/Warps`、`Weather/IsRaining/IsSnowing`、`GetObjectAt/HasObjectAt`、`PlaceObject(itemId,x,y,count,quality)`（`world`）、`RemoveObject(x,y)`（`world`）、`RemoveObjects(itemId)`（`world`）。

### 5.7 `IItemService`

```csharp
bool Exists(string itemId);
IItemInfo? Describe(string itemId);   // Id/QualifiedId/Name/Category/CategoryName/MaxStack/IsPlaceable
```

物品 ID 规则：`388` 自动补成 `(O)388`；`(F)xxx`、`(BC)xxx` 等原样使用。

### 5.7.1 `IFarmService`（农场 / 动物 / 建筑 / 邮件）

```csharp
// 作物
IReadOnlyList<CropInfo> Crops(string locationName);
CropInfo? GetCrop(string locationName, int x, int y);
string? Plant(string locationName, int x, int y, string seedId);      // world
string? Water(string locationName, int x, int y, bool watered = true); // world
HarvestResult Harvest(string locationName, int x, int y, string? player = null); // world（指定玩家时还需 players）
string? RemoveCrop(string locationName, int x, int y);                // world

// 树木
IReadOnlyList<TreeInfo> Trees(string locationName);
TreeInfo? GetTree(string locationName, int x, int y);
string? SetTreeGrowth(string locationName, int x, int y, int stage);  // world，0-5
string? ShakeTree(string locationName, int x, int y);                 // world
string? ChopTree(string locationName, int x, int y);                  // world，连树桩一起清除

// 动物
IReadOnlyList<AnimalInfo> Animals(string? locationName = null);
AnimalInfo? GetAnimal(long animalId);
string? PetAnimal(long animalId, string? player = null);              // players
string? FeedAnimal(long animalId, int fullness = 255);                // world
string? SetAnimalFriendship(long animalId, int points);               // world，0-1000

// 机器（熔炉、桶、罐头瓶……）
IReadOnlyList<MachineInfo> Machines(string locationName);
MachineInfo? GetMachine(string locationName, int x, int y);
string? SetMachineOutput(string locationName, int x, int y, string itemId,
                         int count = 1, int quality = 0, int minutesUntilReady = 0); // world
string? ClearMachine(string locationName, int x, int y);              // world

// 建筑
IReadOnlyList<BuildingInfo> Buildings(string? locationName = null);
BuildingInfo? GetBuilding(string locationName, int x, int y);
string? Build(string buildingType, int x, int y, string? locationName = null, bool instant = true); // world
string? RepairBuilding(string locationName, int x, int y);            // world
string? DemolishBuilding(string locationName, int x, int y);          // world

// 邮件
string? SendMail(string mailId, string? player = null, bool tomorrow = false); // players，空玩家 = 所有在线
bool HasMail(string mailId, string? player = null);
IReadOnlyList<string> GetMail(string? player = null);
```

返回 `null`/`Success` 表示成功，否则返回中文错误串。`HarvestResult` 含 `ItemId/ItemName/Count/Quality/Regrows`，未指定玩家时产物掉在地上；指定玩家时进入该玩家背包，满包部分掉在脚下。`Build` 的类型使用建筑数据 ID（`Coop`、`Barn`、`Shed` 等），建筑按 `instant` 立即完工或保留施工天数。

### 5.7.2 `Services` 与 `Metrics`

```csharp
// IPluginServiceRegistry —— 字符串键的跨插件服务表
bool Register(string name, object service);   // 名字被别的插件占用时返回 false
object? Get(string name);
T? Get<T>(string name) where T : class;
bool TryGet<T>(string name, out T? service) where T : class;
bool Remove(string name);
IReadOnlyList<string> Names { get; }
```

插件卸载/热重载时，它注册的服务会被自动移除，其他插件不会拿到已卸载程序集里的对象。建议约定带前缀的服务名，例如 `example.greeting`。

`IPluginMetrics`（`context.Metrics`）：`LoadMilliseconds`、`LoadedAt`、`EventCount/EventErrors`、`CommandCount/CommandErrors`、`TaskRuns/TaskErrors`、`LastError/LastErrorAt`。事件、命令、定时任务的异常在计入统计后仍按原有隔离策略记日志。

### 5.8 `ISchedulerService`
```csharp
Guid Schedule(TimeSpan interval, Action action);  // 间隔任务
Guid ScheduleOnce(TimeSpan delay, Action action); // 一次性
Guid ScheduleDaily(Action action);                // 每个新的一天
bool Cancel(Guid id);
void CancelAll();                                 // 取消本插件的全部任务
int Count { get; }
```

所有任务在模拟线程执行；插件卸载时自动取消。

### 5.9 `ICommandService`

```csharp
void Register(string name, string usage, string description,
              Action<PluginCommandContext> handler,
              CommandPermission permission = CommandPermission.Player,
              params string[] aliases);
bool TryRegister(...);                // 同名/别名冲突时返回 false，不注册
bool Unregister(string name);
bool Exists(string name);             // 命令或别名是否已被占用（含内置命令）
string Execute(string commandLine);   // 需要 commands；特权命令需要 commands.admin
IReadOnlyList<string> Names { get; }
```

`Execute` 与 `Game.RunCommand` 的权限按**命令注册表**动态判定：目标命令为 `Operator` / `Console` 层级，或作用域为 `ConsoleOnly` 时，需要 `commands.admin`；其余命令只需 `commands`。因此 `give`、`tp`、`say`、`world`、`ops` 等 OP 命令不会因为没写进白名单而被绕过。

| 命令权限 | 含义 |
| :--- | :--- |
| `Player` | 所有玩家（控制台也可执行） |
| `Operator` | 需要 OP；控制台天然满足 |
| `Console` | 仅控制台 |

`PluginCommandContext`：`SenderName`、`SenderId`、`IsOperator`、`IsConsole`、`Arguments`、`ArgumentsText`、`Server`、`Reply`、`ReplyError`。

### 5.10 `IGameApi`（扁平门面）

| 成员 | 权限 | 说明 |
| :--- | :--- | :--- |
| `OnlinePlayers` | - | `IPlayerInfo` 快照 |
| `Money { get; set; }` | `players`（写） | 团队金币 |
| `WorldFolder` / `Calendar` | - | 存档目录 / 游戏时间 |
| `GiveItem(player/playerId, itemId, count[, quality])` | `players` | 发放物品 |
| `GetItemCount(player/playerId, itemId)` / `RemoveItem(player/playerId, itemId, count)` | 读 / `players` | 物品统计与扣除（均支持名字或联机 ID） |
| `Teleport(player/playerId, x, y)` | `players` | 传送 |
| `TeleportTo(player/playerId, location, x, y)` | `players` | 跨地图传送 |
| `Message(player/playerId, text)` | `chat` | 私聊 |
| `Broadcast(text)` | `chat` | 全员广播 |
| `Kick(player/playerId, reason)` | `players` | 踢人 |
| `IsOnline(name/id)` / `GetPlayer(name/id)` | - | 查询（名字或联机 ID） |
| `RunCommand(line)` | `commands`（+`commands.admin`） | 执行命令并捕获输出 |
| `Schedule` / `ScheduleOnce` / `ScheduleDaily` / `CancelSchedule` | - | 定时任务 |
| `Save()` | `world` | 立即存档 |
| `TimeOfDay` / `Season` / `DayOfMonth` / `Weather` | `world`（写） | 世界状态 |
| `Year` | - | 年份 |

### 5.11 `IPluginEvents`

| 事件 | 参数 | 触发时机 |
| :--- | :--- | :--- |
| `ServerStarted` | `Port`、`WorldFolder` | 世界就绪、开始接受连接 |
| `ServerStopping` | `Reason` | 优雅关服、保存世界之前 |
| `PlayerJoining` | `PlayerName`、`PlayerId`、`Cancel`、`CancelMessage` | 玩家通过校验、进入世界前；可拒绝 |
| `PlayerJoined` | `PlayerName`、`PlayerId` | 玩家加入 |
| `PlayerLeft` | `PlayerName`、`PlayerId` | 玩家断开 |
| `ChatMessage` | `PlayerName`、`PlayerId`、`Message`、`Cancel` | 玩家聊天；可拦截 |
| `DayStarted` | `Year`、`Season`、`DayOfMonth` | 过夜结算完成 |
| `DayEnding` | `Year`、`Season`、`DayOfMonth`、`Forced` | 开始过夜结算前 |
| `Saving` | `SavePath` | 世界写盘前 |
| `Saved` | `SavePath`、`Success` | 世界写盘后 |
| `TimeChanged` | `TimeOfDay`、`Year`、`Season`、`DayOfMonth` | 游戏内时间每 10 分钟 |
| `CommandExecuting` | `PlayerName`、`PlayerId`、`Command`、`ArgumentsText`、`RawLine`、`Cancel`、`CancelMessage` | 游戏内命令执行前；可拦截 |
| `CommandExecuted` | 同上 + `Succeeded` | 游戏内命令执行后 |
| `FestivalStarted` | `FestivalName`、`Location`、`StartTime` | 节日主活动开始 |
| `PlayerLocationChanged` | `PlayerName`、`PlayerId`、`FromLocation`、`ToLocation`、`TileX`、`TileY` | 玩家走到另一张地图 |
| `PlayerWarped` | `PlayerName`、`PlayerId`、`FromLocation`、`ToLocation`、`TileX`、`TileY` | 服务端传送玩家后 |
| `MoneyChanged` | `OldMoney`、`NewMoney`、`Delta` | 团队钱包变化 |

每个处理函数都有异常隔离：单个插件抛异常只记日志，不影响其他插件与服务端。

### 5.12 `IPluginMessaging`

```csharp
int Publish(string channel, object? payload = null);   // 返回送达的订阅者数量
void Subscribe(string channel, Action<PluginMessage> handler);
void Unsubscribe(string channel, Action<PluginMessage> handler);
IReadOnlyList<string> Channels { get; }
```

`PluginMessage`：`Channel`、`SenderPlugin`、`Payload`、`PayloadText`。同步派发，订阅者异常被隔离；插件卸载时自动退订。负载建议用字符串/基础类型/简单 DTO，避免跨程序集类型耦合。

### 5.13 `IPluginStorage`

```csharp
string? Get(string key);
T? GetJson<T>(string key);
void Set(string key, string value);
void SetJson<T>(string key, T value);
bool Remove(string key);
bool Contains(string key);
bool Clear();
IReadOnlyList<string> Keys { get; }
int Count { get; }
bool Flush();
```

落地文件 `data/storage.json`（先写临时文件再替换）；卸载与关服时自动 `Flush`。

### 5.14 配置 API

- 路径：`PluginDirectory/<fileName>`，默认 `config.json`
- 读取：`JsonSerializer`，`PropertyNameCaseInsensitive = true`，允许 `//` 注释与尾逗号
- 文件缺失或反序列化失败 → 返回默认实例（失败记警告），缺失时自动写入
- `SaveConfig<T>` 先写 `config.json.tmp` 再原子替换，避免半截文件
- 控制台/TUI 修改：`plugins config <名字> set <键> <值>`（值按 JSON 解析，失败当字符串）

### 5.15 本版新增与行为校准

| 能力 | 说明 |
| :--- | :--- |
| `IPlayer.Health` / `MaxHealth` / `IsExhausted` / `Heal()` | 补齐生命状态与一键恢复（`players`） |
| `IPlayer.InventoryItems` | 结构化背包快照，含槽位、限定 ID、名称、数量与品质 |
| `IWorldService.Locations` | 一次性获取所有地点的只读句柄列表 |
| `IWorldService.DebrisCount/Debris/ClearDebris`、`ILocation.DebrisCount` | 观察与清理掉落物，清理会重新同步地图（`world`） |
| `IServerInfo.IsClockRunning` | 真实反映时钟是否推进；`IsPaused` 为其反面，无人在线时不再恒为 `false` |
| `IGameApi` 名字 / 联机 ID 双重重载 | `GetItemCount`、`RemoveItem`、`TeleportTo`、`Kick`、`IsOnline`、`GetPlayer` 均支持 ID |
| `ISchedulerService.CancelAll()` | 一次取消本插件的全部定时任务 |
| `ICommandService.TryRegister` / `Exists` | 注册前可检测名字/别名冲突；`Register` 冲突时记录警告 |
| `IPluginStorage.Clear()` | 清空键值存储（保留文件，下一次 `Flush` 落盘） |
| 命令权限动态判定 | `RunCommand` / `Execute` 按注册表层级判定，OP/仅控制台命令必须 `commands.admin` |
| 调度统计统一 | `Game.Schedule*` 与 `Scheduler.Schedule*` 都计入 `TaskRuns/TaskErrors` |
| 配置原子写 | `SaveConfig<T>` 使用临时文件替换，避免写入中断留下半截 JSON |

行为说明：

- `IPlayerService.Online` / `OnlineNames` 会包含虚拟主机（host farmer），`IServerInfo.PlayerCount` 只统计已认证的联机 farmhand；按人数做逻辑时建议明确选择其中一个。
- `IPlayer.Money`、`Stamina`、`Health` 的 setter 在缺少 `players` 权限时静默忽略（保持属性语法的兼容性）；需要错误反馈时使用返回 `string?` 的方法。
- `ICommandService.Register` 与 `TryRegister` 都拒绝与已有命令或别名冲突的注册；插件卸载时只移除自己注册成功的命令。

---

## 6. 权限模型

`plugin.json` 的 `permissions` 支持：

| 权限 | 覆盖的操作 |
| :--- | :--- |
| `chat` | `Message`、`Broadcast`、`BroadcastChat` |
| `players` | 踢人、传送、金币/体力、物品增删、好感度 |
| `world` | 地点对象增删、掉物品、改时间/日期/天气、存档/备份 |
| `commands` | `RunCommand` / `Commands.Execute` 执行普通命令 |
| `commands.admin` | 执行 `stop/plugins/config/kick/ban/op/save/backup/sleep/setdate/settime/money/...` 等特权命令（自动包含 `commands`） |
| `*` | 全部 |

- 未声明权限：兼容模式，全部允许，但启动时写一条警告。
- 权限不足的调用不会抛异常：返回 `"插件 'X' 缺少权限 'Y'..."` 错误串，或写日志后忽略（`Broadcast` / 只读属性赋值）。
- 只读查询（玩家列表、位置、物品名、地点信息、天气、日期）不受限，方便 UI/统计类插件。

---

## 7. 管理命令 `plugins`

需要 OP，控制台与游戏内均可用：

| 子命令 | 作用 |
| :--- | :--- |
| `plugins` / `list` | 列出所有包与插件：已启用 / 已禁用 / 失败，含原因 |
| `install <路径\|URL\|名字>` | 安装本地 `.vsp`/`.zip`、从 http(s) 下载，或按仓库索引里的插件名安装 |
| `update <名字\|all>` | 按各插件 `updateUrl` 下载新版本，比较版本后替换并重载；失败保留原包 |
| `check-updates [名字\|all]` | 只检查不安装，报告旧版本 → 新版本 |
| `reload <名字\|all>` | 热重载整个包（多插件包会一起重载） |
| `enable/disable <名字>` | 即时启停；包名 = 整包，子插件名 = 单个 |
| `config <名字> [list\|get\|set\|unset]` | 查看/修改插件 `config.json` 顶层键；写入后自动热重载（`--no-reload` 可关闭） |
| `info <名字>` | 清单、包名、权限、更新地址、数据目录、命令、任务数、运行统计、失败原因 |
| `stats [名字]` | 加载耗时、事件/命令/任务次数与异常、最后错误 |
| `search [关键词]` | 查询所有已配置仓库索引 |
| `repo [list\|add <名字> <URL>\|remove <名字>]` | 管理 `plugins/repositories.json` |
| `delete <名字> confirm` | 删除插件包；数据目录保留 |

> 在线安装/更新在后台下载，完成后会回到模拟线程安装并重载；`Plugins.Disabled` 会自动持久化。

### 7.1 插件仓库索引

`plugins/repositories.json`：

```json
{
  "repositories": [
    { "name": "official", "url": "https://example.com/plugins/index.json" }
  ]
}
```

索引文件可以是数组或 `{ "plugins": [...] }`，每个条目：

```json
{
  "name": "ExamplePlugin",
  "version": "1.3.0",
  "author": "ValleyRain",
  "description": "插件系统示例",
  "url": "https://example.com/plugins/ExamplePlugin-1.3.0.vsp",
  "permissions": [ "chat", "players", "world" ]
}
```

`plugins search` 会拉取索引并缓存 5 分钟；`plugins install ExamplePlugin` 自动按版本号选最新的 `.vsp` 下载。

### 7.2 规则引擎 `rules`

服务端启动时读取 `<服务端目录>/rules/*.json`，也可以通过 `rules reload` 重载。单个文件可以是单条规则、规则数组，或 `{ "rules": [...] }`：

```json
{
  "name": "welcome-rain",
  "event": "PlayerJoined",
  "once": false,
  "conditions": {
    "weather": "rain",
    "time": "600-1800",
    "permission": "player"
  },
  "actions": [
    { "type": "message", "text": "雨天好，{player}！现在 {time}，在线 {online} 人。" },
    { "type": "log", "text": "{player} 在雨天加入了 {farm}。" }
  ]
}
```

| 事件 | 说明 |
| :--- | :--- |
| `ServerStarted` / `ServerStopping` | 开服 / 关服 |
| `PlayerJoining` / `PlayerJoined` / `PlayerLeft` | 加入前 / 加入 / 离开 |
| `ChatMessage` / `CommandExecuting` / `CommandExecuted` | 聊天与命令；`message` 条件可匹配内容 |
| `DayStarted` / `DayEnding` / `TimeChanged` | 日期与时间 |
| `Saving` / `Saved` | 存档前后 |
| `FestivalStarted` | 节日开始 |
| `PlayerLocationChanged` / `PlayerWarped` | 换地图 / 传送 |
| `MoneyChanged` | 团队钱包变化 |

条件（全部可选，全部满足才执行）：`player`（支持 `*` 通配）、`permission`（`operator`/`player`/`*`）、`location`、`from-location`、`weather`、`season`、`day`、`year`、`time`、`online`、`money`、`festival`、`chance`（0-1 或百分比）、`message`。数字条件支持 `>=2`、`<1800`、`600-1200`、`1,3,5`。

动作：`message`（私聊，默认当前玩家）、`broadcast`、`give`（`item/count/quality`）、`kick`、`command`、`weather`、`time`、`money`、`save`、`log`、`mail`（`id`，指定玩家则只标记该玩家）。

文本支持占位符：`{player}`、`{playerId}`、`{location}`、`{from}`、`{message}`、`{event}`、`{time}`、`{year}`、`{season}`、`{day}`、`{weather}`、`{online}`、`{money}`、`{farm}`。单条规则/动作异常只记日志，不影响其他规则。

`rules` 命令：`rules list` 查看，`rules reload` 重载，`rules run <名字>` 手动执行（条件仍然生效）。

TUI 插件页（F2）快捷键：`↑↓` 选择、`Enter/e` 启停、`r` 热重载、`l` 查看该插件日志、`c` 查看/修改配置、`i` 安装包、`d` 删除（按两次确认）。

---

## 8. 生命周期与线程模型

```
启动
 ├─ PluginHost.LoadAll(config)        # 主线程：扫描 .vsp、依赖排序、读取清单（尚未 Initialize）
 ├─ HeadlessRuntime.Initialize()      # 世界/内容/数据表
 ├─ WorldManager.InitializeWorld()
 ├─ ...Lidgren 监听...
 └─ PluginHost.StartAll(port)         # 模拟线程：逐个 Initialize(context)，然后 RaiseServerStarted
运行期
 ├─ SimulationLoop.StepSimulationTick # 每 16ms：PluginScheduler.Tick()（间隔/一次性任务）
 ├─ Program.DrainMainThreadTasks()    # 后台下载完成后的安装/重载回到模拟线程执行
 └─ ServerEvents.*                    # 事件在触发点同步派发（模拟线程）
关服
 ├─ ServerStopping                    # 保存世界之前
 ├─ SaveManager.WriteWorldSave()      # Saving -> 写盘 -> Saved
 └─ PluginHost.ShutdownAll()          # Shutdown() → 退订事件/消息 → 取消任务 → 注销命令 → Flush 存储 → 卸载 ALC
```

- **所有回调都在模拟线程**执行，可直接读写 `Game1`、`Farmer`、`Multiplayer` 状态，无需加锁。
- 不要在插件里起长时间阻塞的循环；网络下载请交给 `plugins install/update`（宿主已在后台执行）。
- 热重载顺序：`Shutdown()` → 退订 → 取消任务 → 注销命令 → Flush → 卸载 ALC → 重新读包 → `Initialize()`。

---

## 9. 加载顺序与失败语义

1. 扫描 `plugins/*.vsp`（仅顶层，按文件名排序）
2. 读清单；包名命中 `Plugins.Disabled`、`<包>.vsp.disabled` 标记 → 整包禁用
3. 校验 `MinimumServerVersion`
4. 按包级 + 子插件依赖拓扑排序；缺依赖/版本不足/循环依赖/重名 → 标记失败
5. 加载包；同包 DLL 只加载一次，子插件共享 `AssemblyLoadContext`
6. `Initialize` 抛异常 → 卸载该插件并标记失败

失败只影响该插件/该包，`plugins list` 会显示原因。

---

## 10. 示例与打包

仓库自带示例：

| 示例 | 演示内容 |
| :--- | :--- |
| `samples/ExamplePlugin` | 命令、17 种事件、配置、玩家/世界/农场 API、跨插件服务、运行统计、存储、消息总线、间隔/一次性/每日任务 |
| `samples/WelcomePlugin` | 进服欢迎语与配置 |
| `samples/LoginPlugin` | `/register /login /logout`、PBKDF2-SHA256 加盐账号存储、登录前拦截 |
| `samples/BundleSample` | 一个 `.vsp` 打包两个插件，共享加载上下文、独立数据目录与权限 |
| `samples/rules/example.json` | 规则引擎示例：进服欢迎（条件+占位符）与雨天早晨广播 |

打包与部署：

```powershell
dotnet build .\samples\ExamplePlugin -c Release
.\tools\pack-plugin.ps1 -PluginDirectory .\samples\ExamplePlugin -OutputPath .\plugins\ExamplePlugin.vsp
```

控制台执行 `plugins` 确认状态，`plugins info ExamplePlugin` 查看详情。

---

## 11. 与 SMAPI Mod 的边界

| | ValleyRain 插件（`.vsp`） | SMAPI Mod（`mods/`） |
| :--- | :--- | :--- |
| 运行位置 | 仅服务端进程 | 客户端与服务端各装一份 |
| 客户端 UI | 不支持（HUD/标题需走 Mod） | 支持 |
| API 面 | 服务端玩家/世界/事件/存储/消息 | SMAPI 完整 API |
| 热重载 | 支持 | 计划中 |
| 适用场景 | 登录、管理、经济、公告、自动化、服务端玩法 | 内容扩展、双端一致的玩法逻辑 |

两者可以同时存在；命令命名空间共用，建议插件命令加前缀避免与 Mod 命令冲突。
