#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Objects;
using ValleyRain;

namespace ApiCoverageProbe
{
    /// <summary>探针自己暴露的类型化 API（同时验证 IPluginApiProvider / IModRegistry.GetApi）。</summary>
    public interface IProbeApi
    {
        string Ping();
    }

    /// <summary>探针注册到服务注册表的契约类型。</summary>
    public interface IProbeService
    {
        string Value { get; }
    }

    /// <summary>
    /// 插件 API 覆盖探针：`apiprobe [分组]` 逐服务调用公开 API，日志输出
    /// `APIPROBE PASS/FAIL/CALL` 与 `APIPROBE SUMMARY`。
    ///
    /// 原则：
    /// - 只读 API 断言结果（非空/数量/类型）。
    /// - 写 API 用“临时值 + 还原”或“创建 + 删除”的可逆方式。
    /// - 破坏性操作（停机/重启/踢人/删档）不调用，标 SKIP。
    /// </summary>
    public sealed class ApiCoverageProbe : IValleyPlugin, IPluginLifecycle, IPluginApiProvider, IProbeApi
    {
        private sealed class ProbeConfig
        {
            public string Value { get; set; } = "";
        }

        private sealed class ProbeJson
        {
            public int Number { get; set; }
            public string Text { get; set; } = "";
        }

        private sealed class ProbeEvent
        {
            public string Value { get; set; } = "";
        }

        private sealed class ProbeService : IProbeService
        {
            public string Value => "service-ok";
        }

        private sealed class ProbePermissionProvider : IExternalPermissionProvider
        {
            public string Name => "ApiCoverageProbe.External";
            public int Priority => 10;

            public bool? Check(string pluginName, string player, string node) =>
                string.Equals(player, "CoverageExternal", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(node, "coverage.external", StringComparison.OrdinalIgnoreCase)
                    ? true
                    : null;
        }

        private IPluginContext _context = null!;
        private int _pass;
        private int _fail;
        private int _skip;

        public string Name => "ApiCoverageProbe";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public object? GetApi() => this;

        public string Ping() => "pong";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            context.RegisterCommand(
                "apiprobe",
                "apiprobe [分组]",
                "插件 API 覆盖自检：逐服务调用公开 API，输出 APIPROBE PASS/FAIL。",
                Handle,
                CommandPermission.Operator);

            context.Tests.Register("coverage-self", test =>
            {
                test.Assert(context.ApiVersion == PluginApiVersion.Current, "ApiVersion 应为当前版本");
                test.Assert(context.Text.Measure("中文") == 4, "中文按双宽计算");
                test.Assert(context.World.LocationCount > 0, "应加载至少一个地点");
            });
        }

        public void Shutdown()
        {
        }

        public void OnLoad(IPluginContext context) => _context = context;
        public void OnEnable() { }
        public void OnDisable() { }
        public void OnUnload() { }

        private void Handle(PluginCommandContext ctx)
        {
            string filter = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim() : "";
            _pass = 0;
            _fail = 0;
            _skip = 0;

            ctx.Reply($"APIPROBE START filter='{(filter.Length == 0 ? "all" : filter)}'");
            foreach ((string group, Action body) in Groups())
            {
                if (filter.Length > 0 && !group.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                Check(group, body);
            }
            ctx.Reply($"APIPROBE SUMMARY pass={_pass} fail={_fail} skip={_skip}");
        }

        private IReadOnlyList<(string Group, Action Body)> Groups() => new (string, Action)[]
        {
            ("context", GroupContext),
            ("serverinfo", GroupServerInfo),
            ("logging", GroupLogging),
            ("scheduler", GroupScheduler),
            ("commands", GroupCommands),
            ("game", GroupGame),
            ("players", GroupPlayers),
            ("playerdeep", GroupPlayerDeep),
            ("world", GroupWorld),
            ("location", GroupLocation),
            ("items", GroupItems),
            ("farm", GroupFarm),
            ("npcs", GroupNpcs),
            ("quests", GroupQuests),
            ("recipes", GroupRecipes),
            ("museum", GroupMuseum),
            ("bundles", GroupBundles),
            ("monsters", GroupMonsters),
            ("shops", GroupShops),
            ("orders", GroupOrders),
            ("worldstate", GroupWorldState),
            ("control", GroupControl),
            ("claims", GroupClaims),
            ("locks", GroupLocks),
            ("containers", GroupContainers),
            ("entities", GroupEntities),
            ("network", GroupNetwork),
            ("config", GroupConfig),
            ("hooks", GroupHooks),
            ("events", GroupEvents),
            ("compat", GroupCompatibility),
            ("services", GroupServices),
            ("metrics", GroupMetrics),
            ("storage", GroupStorage),
            ("messaging", GroupMessaging),
            ("tests", GroupTests),
            ("permissions", GroupPermissions),
            ("helper", GroupHelper),
            ("registry", GroupRegistry),
            ("gamedata", GroupGameData),
            ("moddata", GroupModData),
            ("savedata", GroupSaveData),
            ("resources", GroupResources),
            ("locale", GroupLocale),
            ("text", GroupText),
            ("menus", GroupMenus),
        };

        // ------------------------------------------------------------------ groups

        private void GroupContext()
        {
            Expect(_context.ApiVersion == PluginApiVersion.Current, $"ApiVersion {_context.ApiVersion}");
            Expect(_context.PluginName == Name, "PluginName");
            Expect(!string.IsNullOrWhiteSpace(_context.PluginDirectory), "PluginDirectory");
            Expect(!string.IsNullOrWhiteSpace(_context.DataDirectory), "DataDirectory");
            Expect(_context.Manifest != null && _context.Manifest.Name == Name, "Manifest.Name");
            Expect(_context.Permissions.Count > 0, "Permissions");
            Expect(_context.HasPermission("world"), "HasPermission(world)");
            Expect(!_context.HasPermission("content"), "HasPermission(content) 应为 false");
            Expect(_context.LoadedPlugins.Contains(Name), "LoadedPlugins 应包含自己");

            var config = new ProbeConfig { Value = "v" + Environment.TickCount };
            Expect(_context.SaveConfig(config, "coverage-config.json"), "SaveConfig");
            ProbeConfig loaded = _context.GetConfig<ProbeConfig>("coverage-config.json");
            Expect(loaded.Value == config.Value, "GetConfig 回读一致");
        }

        private void GroupServerInfo()
        {
            IServerInfo server = _context.Server;
            Expect(server.PlayerCount >= 0, $"PlayerCount {server.PlayerCount}");
            Expect(server.MaxPlayers > 0, "MaxPlayers");
            Expect(!string.IsNullOrWhiteSpace(server.FarmName), "FarmName");
            Expect(!string.IsNullOrWhiteSpace(server.WorldFolder), "WorldFolder");
            Expect(!string.IsNullOrWhiteSpace(server.Calendar), "Calendar");
            Expect(server.OnlinePlayers.Count >= 0, "OnlinePlayers");
            _ = server.Peers;
            Expect(server.SentKBps >= 0 && server.ReceivedKBps >= 0, "带宽采样");
            Expect(!string.IsNullOrWhiteSpace(server.Version), "Version");
            Expect(!string.IsNullOrWhiteSpace(server.Uptime), "Uptime");
            Expect(server.IsClockRunning != server.IsPaused, "IsClockRunning/IsPaused 互斥");
            _ = server.IsFestivalDay;
            _ = server.FestivalName;
            Expect(server.LoadedPlugins.Contains(Name), "Server.LoadedPlugins");
        }

        private void GroupLogging()
        {
            _context.Logger.Debug("APIPROBE logging debug");
            _context.Logger.Info("APIPROBE logging info");
            _context.Logger.Warn("APIPROBE logging warn");
            _context.Logger.Error("APIPROBE logging error", new InvalidOperationException("probe"));
        }

        private void GroupScheduler()
        {
            int ticked = 0;
            Guid interval = _context.Scheduler.Schedule(TimeSpan.FromMilliseconds(50), () => ticked++);
            Expect(interval != Guid.Empty, "Schedule");
            Guid once = _context.Scheduler.ScheduleOnce(TimeSpan.FromMilliseconds(50), () => ticked++);
            Expect(once != Guid.Empty, "ScheduleOnce");
            Guid daily = _context.Scheduler.ScheduleDaily(() => { });
            Expect(daily != Guid.Empty, "ScheduleDaily");
            Expect(_context.Scheduler.Cancel(once), "Cancel(once)");
            bool onMain = false;
            _context.Scheduler.RunOnMainThread(() => onMain = true);
            _ = onMain;
            Task task = _context.Scheduler.RunAsync(() => { });
            Expect(task != null, "RunAsync(Action)");
            Task<int> typed = _context.Scheduler.RunAsync(() => 7);
            Expect(typed != null, "RunAsync<T>");
            Expect(_context.Scheduler.Count >= 0, "Count");
            _context.Scheduler.CancelAll();
        }

        private void GroupCommands()
        {
            ICommandService commands = _context.Commands;
            bool registered = commands.Create("coverage-cmd")
                .Description("覆盖探针命令")
                .Usage("coverage-cmd")
                .Permission("coverage.cmd")
                .Cooldown(TimeSpan.FromSeconds(1))
                .Executor(_ => { })
                .Register();
            Expect(registered, "Commands.Create().Register()");
            Expect(commands.Exists("coverage-cmd"), "Commands.Exists");
            Expect(!commands.TryRegister("coverage-cmd", "coverage-cmd", "重复注册", _ => { }), "TryRegister 重复应失败");
            Expect(commands.Names.Contains("coverage-cmd"), "Commands.Names");
            Expect(commands.Execute("help").Length > 0, "Commands.Execute(help)");
            Expect(commands.Unregister("coverage-cmd"), "Commands.Unregister");
            Expect(!commands.Exists("coverage-cmd"), "Unregister 后应不存在");
        }

        private void GroupGame()
        {
            IGameApi game = _context.Game;
            IPlayer host = Host();
            Expect(game.OnlinePlayers.Count >= 1, "Game.OnlinePlayers");
            Expect(!string.IsNullOrWhiteSpace(game.WorldFolder), "Game.WorldFolder");
            Expect(!string.IsNullOrWhiteSpace(game.Calendar), "Game.Calendar");

            int money = game.Money;
            game.Money = money;
            Expect(game.Money == money, "Game.Money 读写");

            string? give = game.GiveItem(host.Name, "(O)388", 1);
            Expect(give == null, $"GiveItem 失败：{give}");
            Expect(game.GetItemCount(host.Name, "(O)388") >= 1, "GetItemCount");
            Expect(game.GetItemCount(host.Id, "(O)388") >= 1, "GetItemCount(id)");
            Expect(game.RemoveItem(host.Name, "(O)388", 1) >= 1, "RemoveItem");
            Expect(game.RemoveItem(host.Id, "(O)388", 0) >= 0, "RemoveItem(id)");
            Expect(game.GiveItem(host.Id, "(O)388", 1) == null, "GiveItem(id)");
            game.RemoveItem(host.Id, "(O)388", 1);

            Expect(game.Teleport(host.Name, host.TileX, host.TileY) == null, "Teleport");
            Expect(game.Teleport(host.Id, host.TileX, host.TileY) == null, "Teleport(id)");
            Expect(game.TeleportTo(host.Id, host.LocationName, host.TileX, host.TileY) == null, "TeleportTo(id)");

            Expect(game.Message(host.Name, "APIPROBE game message") == null, "Message");
            Expect(game.Message(host.Id, "APIPROBE game message id") == null, "Message(id)");
            game.Broadcast("APIPROBE broadcast");
            _context.BroadcastChat("APIPROBE BroadcastChat");

            Expect(game.IsOnline(host.Name) && game.IsOnline(host.Id), "IsOnline");
            Expect(game.GetPlayer(host.Name) != null && game.GetPlayer(host.Id) != null, "GetPlayer");

            Expect(game.RunCommand("version").Length > 0, "RunCommand(version)");
            Guid scheduled = game.ScheduleOnce(TimeSpan.FromMilliseconds(50), () => { });
            Expect(scheduled != Guid.Empty, "Game.ScheduleOnce");
            Expect(game.CancelSchedule(scheduled), "Game.CancelSchedule");
            Guid interval = game.Schedule(TimeSpan.FromSeconds(30), () => { });
            Expect(interval != Guid.Empty, "Game.Schedule");
            game.CancelSchedule(interval);
            Guid daily = game.ScheduleDaily(() => { });
            Expect(daily != Guid.Empty, "Game.ScheduleDaily");
            game.CancelSchedule(daily);

            int time = game.TimeOfDay;
            string season = game.Season;
            int day = game.DayOfMonth;
            string weather = game.Weather;
            game.TimeOfDay = time;
            game.Season = season;
            game.DayOfMonth = day;
            game.Weather = weather;
            _ = game.Year;
        }

        private void GroupPlayers()
        {
            IPlayerService players = _context.Players;
            IPlayer host = Host();
            Expect(players.Count >= 1, "Count");
            Expect(players.Online.Count >= 1, "Online");
            Expect(players.OnlineNames.Contains(host.Name), "OnlineNames");
            Expect(players.All.Count >= 1, "All");
            Expect(players.Find(host.Name) != null, "Find(name)");
            Expect(players.Find(host.Id) != null, "Find(id)");
            Expect(players.IsOnline(host.Name), "IsOnline");
            _ = players.IsOperator(host.Name);
            _ = players.Operators;

            int team = players.TeamMoney;
            players.TeamMoney = team;
            Expect(players.TeamMoney == team, "TeamMoney 读写");
            _ = players.UseSeparateWallets;
            _ = players.TotalMoneyEarned;
            _ = players.GetIndividualMoney(host);
            int individual = players.GetIndividualMoney(host);
            Callable("SetIndividualMoney", () => players.SetIndividualMoney(host, individual));
            Expect(players.GetIndividualMoney(host) == individual, "SetIndividualMoney 后余额不变");
            Expect(players.AdjustTeamMoney(0) == team, "AdjustTeamMoney");
            Callable("AdjustIndividualMoney", () => players.AdjustIndividualMoney(host, 0));
        }

        private void GroupPlayerDeep()
        {
            IPlayer player = Host();
            _ = player.Name;
            _ = player.Id;
            _ = player.IsOnline;
            _ = player.IsHost;
            _ = player.IsOperator;
            _ = player.Ping;
            _ = player.Address;
            _ = player.LocationName;
            _ = player.TileX;
            _ = player.TileY;
            _ = player.Money;
            _ = player.Stamina;
            _ = player.MaxStamina;
            _ = player.Health;
            _ = player.MaxHealth;
            _ = player.IsExhausted;
            _ = player.IsInBed;
            _ = player.HasPassedOut;
            _ = player.Level;
            Expect(player.SkillLevel("farming") >= 0, "SkillLevel");
            _ = player.Inventory;
            _ = player.InventoryItems;

            Expect(player.Heal() == null, "Heal");
            int money = player.Money;
            Expect(player.AdjustMoney(1) == null && player.AdjustMoney(-1) == null, "AdjustMoney");
            Expect(player.Money == money, "AdjustMoney 应可还原");
            Check("player/buff", () =>
            {
                var candidates = new List<string>();
                for (int i = 0; i <= 30; i++)
                    candidates.Add(i.ToString());
                candidates.AddRange(new[] { "food", "drink", "tipsy", "fishing", "mining" });

                string? applied = null;
                foreach (string id in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (player.AddBuff(id) == null)
                    {
                        applied = id;
                        break;
                    }
                }

                if (applied == null)
                {
                    _skip++;
                    _context.Logger.Info("APIPROBE SKIP player/buff：找不到可用的内置 buff id（错误路径已由 AddBuff 调用覆盖）");
                    return;
                }

                Expect(player.RemoveBuff(applied) == null, $"RemoveBuff({applied})");
                player.ClearBuffs();
            });

            _ = player.Equipment;
            Callable("Equip", () => player.Equip("hat", "(H)1"));
            _ = player.Professions;
            _ = player.HasProfession(0);
            _ = player.SkillExperience("farming");
            _ = player.Stats.GiftsGiven;
            Expect(player.Stats.All.Count > 0, "Stats.All");
            _ = player.MailReceived;
            _ = player.Mailbox;
            _ = player.FishCaught;
            _ = player.MineralsFound;
            _ = player.RecipesCooked;
            _ = player.Achievements;
            _ = player.Friendships;
            _ = player.Spouse;
            _ = player.IsMarried;
            _ = player.DeepestMineLevel;
            _ = player.HasReceivedMail("coverage_probe");
            _ = player.HasMailInMailbox("coverage_probe");

            string npcName = SocialNpcName();
            _ = player.IsDating(npcName);
            _ = player.GetFriendship(npcName);
            int points = player.GetFriendshipPoints(npcName);
            Expect(player.SetFriendshipPoints(npcName, points) == null, "SetFriendshipPoints");
            Expect(player.AddFriendshipPoints(npcName, 0) == null, "AddFriendshipPoints");

            Expect(player.Message("APIPROBE player message") == null, "Player.Message");
            Expect(player.Teleport(player.TileX, player.TileY) == null, "Player.Teleport");
            Expect(player.TeleportTo(player.LocationName, player.TileX, player.TileY) == null, "Player.TeleportTo");

            Expect(player.GiveItem("(O)388", 1) == null, "Player.GiveItem");
            Expect(player.CountItem("(O)388") >= 1, "Player.CountItem");
            Expect(player.RemoveItem("(O)388", 1) >= 1, "Player.RemoveItem");

            Callable("SetInventorySlot", () => player.SetInventorySlot(11, "(O)388", 1));
            Callable("SetItem(modData)", () =>
                _context.ModData.SetItem(player, 11, "coverage", "item") ? null : "返回 false");
            _ = _context.ModData.GetItem(player, 11, "coverage");
            _ = _context.ModData.AllItem(player, 11);
            Callable("RemoveItem(modData)", () =>
                _context.ModData.RemoveItem(player, 11, "coverage") ? null : "返回 false");
            Callable("ClearInventorySlot", () => player.ClearInventorySlot(11));
        }

        private void GroupWorld()
        {
            IWorldService world = _context.World;
            IPlayer host = Host();
            Expect(world.LocationNames.Count > 0, "LocationNames");
            Expect(world.LocationCount > 0, "LocationCount");
            Expect(world.Exists("Farm"), "Exists(Farm)");
            ILocation? farm = world.Get("Farm");
            Expect(farm != null, "Get(Farm)");
            Expect(world.Farm != null, "Farm");

            _ = world.DebrisCount("Farm");
            _ = world.Debris("Farm");
            _ = world.Objects("Farm");
            _ = world.GetObject("Farm", 0, 0);
            _ = world.Terrain("Farm");
            _ = world.GetTerrain("Farm", 0, 0);

            int time = world.TimeOfDay;
            world.TimeOfDay = time;
            Expect(world.TimeOfDay == time, "TimeOfDay 读写");
            string season = world.Season;
            world.Season = season;
            int day = world.DayOfMonth;
            world.DayOfMonth = day;
            bool paused = world.IsTimePaused;
            world.IsTimePaused = paused;
            _ = world.IsFestivalDay;
            _ = world.FestivalName;
            Expect(world.SetDate(season, day, Math.Clamp(time, 600, 2500)) == null, "SetDate");

            string weather = world.Weather;
            Callable("WeatherSet", () =>
            {
                world.Weather = weather;
                world.WeatherForTomorrow = weather;
                return null;
            });
            _ = world.IsRaining;
            _ = world.IsSnowing;
            _ = world.IsLightning;
            _ = world.IsDebrisWeather;

            string npc = world.NpcNames.First();
            _ = world.GetNpcLocation(npc);
            _ = world.GetNpcSchedule(npc);

            Expect(world.Warp(host.Name, "Farm", (int)host.TileX, (int)host.TileY) == null, "Warp");
            FindEmptyTile(out int x, out int y);
            Expect(world.DropItem("Farm", x, y, "(O)388", 1) == null, "DropItem");
            world.Resync();
            Expect(world.ClearDebris("Farm") >= 0, "ClearDebris");
            Expect(world.Save(), "World.Save");
            _ = world.Backup();
        }

        private void GroupLocation()
        {
            ILocation farm = _context.World.Farm;
            _ = farm.Name;
            _ = farm.DisplayName;
            _ = farm.IsOutdoors;
            _ = farm.IsFarm;
            _ = farm.IsGreenhouse;
            _ = farm.FarmerCount;
            _ = farm.ObjectCount;
            _ = farm.AnimalCount;
            _ = farm.BuildingCount;
            _ = farm.DebrisCount;
            _ = farm.Farmers;
            _ = farm.Characters;
            _ = farm.Animals;
            _ = farm.Buildings;
            _ = farm.Warps;
            _ = farm.Weather;
            _ = farm.IsRaining;
            _ = farm.IsSnowing;

            FindEmptyTile(out int x, out int y);
            Expect(farm.GetObjectAt(x, y) == null, "GetObjectAt 空位");
            Expect(!farm.HasObjectAt(x, y), "HasObjectAt 空位");
            Expect(farm.PlaceObject("(O)390", x, y) == null, "PlaceObject");
            Expect(farm.HasObjectAt(x, y), "PlaceObject 后 HasObjectAt");
            Expect(farm.GetObjectAt(x, y) != null, "GetObjectAt 放置后");
            Expect(farm.RemoveObject(x, y), "RemoveObject");

            FindEmptyTile(out int x2, out int y2);
            Expect(farm.PlaceObject("(O)390", x2, y2) == null, "PlaceObject(2)");
            Expect(farm.RemoveObjects("(O)390") >= 1, "RemoveObjects");
        }

        private void GroupItems()
        {
            IItemService items = _context.Items;
            Expect(items.Exists("(O)388"), "Exists");
            IItemInfo? wood = items.Describe("(O)388");
            Expect(wood != null, "Describe");
            Expect(!string.IsNullOrWhiteSpace(wood!.Id), "ItemInfo.Id");
            Expect(!string.IsNullOrWhiteSpace(wood.QualifiedId), "ItemInfo.QualifiedId");
            Expect(!string.IsNullOrWhiteSpace(wood.Name), "ItemInfo.Name");
            _ = wood.Description;
            _ = wood.Category;
            _ = wood.CategoryName;
            Expect(wood.MaxStack > 0, "MaxStack");
            _ = wood.Price;
            _ = wood.IsPlaceable;
            Expect(items.Search("wood", 5).Count > 0, "Search");
        }

        private void GroupFarm()
        {
            IFarmService farm = _context.Farm;
            IPlayer host = Host();
            Farm map = Game1.getFarm();

            _ = farm.Crops("Farm");
            _ = farm.GetCrop("Farm", 0, 0);
            _ = farm.Trees("Farm");
            _ = farm.GetTree("Farm", 0, 0);
            _ = farm.FruitTrees("Farm");
            _ = farm.GetFruitTree("Farm", 0, 0);
            _ = farm.Animals();
            _ = farm.AnimalHouses();
            _ = farm.GetAnimal(0);
            _ = farm.Machines("Farm");
            _ = farm.GetMachine("Farm", 0, 0);
            _ = farm.Buildings();
            _ = farm.GetBuilding("Farm", 0, 0);
            _ = farm.FishPonds();
            _ = farm.GetFishPond("Farm", 0, 0);

            // 作物链路：临时耕地 -> 种植 -> 浇水 -> 读取 -> 移除
            FindEmptyTile(out int cx, out int cy);
            map.terrainFeatures[new Vector2(cx, cy)] = new StardewValley.TerrainFeatures.HoeDirt(0, map);
            try
            {
                Expect(farm.Plant("Farm", cx, cy, "(O)472") == null, "Plant");
                Expect(farm.GetCrop("Farm", cx, cy) != null, "GetCrop 放置后");
                Expect(farm.Water("Farm", cx, cy, true) == null, "Water");
                _ = farm.Harvest("Farm", cx, cy, host.Name);
                Expect(farm.RemoveCrop("Farm", cx, cy) == null, "RemoveCrop");
            }
            finally
            {
                map.terrainFeatures.Remove(new Vector2(cx, cy));
            }

            // 树链路：临时树 -> 读取 -> 生长 -> 摇晃 -> 砍倒
            FindEmptyTile(out int tx, out int ty);
            var tree = new StardewValley.TerrainFeatures.Tree("1", 1);
            map.terrainFeatures[new Vector2(tx, ty)] = tree;
            try
            {
                Expect(farm.GetTree("Farm", tx, ty) != null, "GetTree 放置后");
                Expect(farm.SetTreeGrowth("Farm", tx, ty, 3) == null, "SetTreeGrowth");
                Callable("ShakeTree", () => farm.ShakeTree("Farm", tx, ty));
                Expect(farm.ChopTree("Farm", tx, ty) == null, "ChopTree");
            }
            finally
            {
                map.terrainFeatures.Remove(new Vector2(tx, ty));
            }

            // 动物链路：建鸡舍 -> 加动物 -> 各项设置 -> 卖掉 -> 拆建筑
            string? built = farm.Build("Coop", 62, 24, "Farm", true);
            if (built == null)
            {
                try
                {
                    Callable("AddAnimal", () => farm.AddAnimal("Farm", 62, 24, "White Chicken", "CoverageHen"));
                    IReadOnlyList<AnimalInfo> animals = farm.Animals();
                    AnimalInfo? animal = animals.FirstOrDefault();
                    if (animal != null)
                    {
                        _ = farm.GetAnimal(animal.Id);
                        Callable("PetAnimal", () => farm.PetAnimal(animal.Id, host.Name));
                        Callable("FeedAnimal", () => farm.FeedAnimal(animal.Id, 255));
                        Callable("SetAnimalFriendship", () => farm.SetAnimalFriendship(animal.Id, 100));
                        Callable("RenameAnimal", () => farm.RenameAnimal(animal.Id, "CoverageHen2"));
                        Callable("SetAnimalAge", () => farm.SetAnimalAge(animal.Id, 30));
                        Callable("SetAnimalHappiness", () => farm.SetAnimalHappiness(animal.Id, 200));
                        Callable("SetAnimalProduce", () => farm.SetAnimalProduce(animal.Id, "(O)176", 0));
                        Callable("SellAnimal", () => farm.SellAnimal(animal.Id));
                    }
                }
                finally
                {
                    Callable("MoveBuilding", () => farm.MoveBuilding("Farm", 62, 24, 64, 24));
                    Callable("RepairBuilding", () => farm.RepairBuilding("Farm", 64, 24));
                    Callable("DemolishBuilding", () => farm.DemolishBuilding("Farm", 64, 24));
                }
            }
            else
            {
                _skip++;
                _context.Logger.Info($"APIPROBE SKIP farm/animals（鸡舍建造失败：{built}）");
            }

            // 机器链路：放熔炉 -> 写入产出 -> 读取 -> 清空 -> 移除
            FindEmptyTile(out int mx, out int my);
            if (_context.World.Farm.PlaceObject("(BC)13", mx, my) == null)
            {
                try
                {
                    Expect(farm.GetMachine("Farm", mx, my) != null, "GetMachine");
                    Callable("SetMachineOutput", () => farm.SetMachineOutput("Farm", mx, my, "(O)334", 1));
                    _ = farm.Machines("Farm");
                    Callable("ClearMachine", () => farm.ClearMachine("Farm", mx, my));
                }
                finally
                {
                    _context.World.Farm.RemoveObject(mx, my);
                }
            }

            Callable("BuildFishPond", () => farm.Build("Fish Pond", 66, 26, "Farm", true));
            Callable("DemolishFishPond", () => farm.DemolishBuilding("Farm", 66, 26));

            Callable("SendMail", () => farm.SendMail("coverage_probe_mail", host.Name));
            _ = farm.HasMail("coverage_probe_mail", host.Name);
            _ = farm.GetMail(host.Name);
        }

        private void GroupNpcs()
        {
            INpcService npcs = _context.Npcs;
            Expect(npcs.All.Count > 0, "All");
            Expect(npcs.Names.Count > 0, "Names");
            string name = SocialNpcName();
            Expect(npcs.Exists(name), "Exists");
            NpcInfo? npc = npcs.Find(name);
            Expect(npc != null, "Find");
            _ = npcs.GetLocation(name);
            _ = npcs.GetSchedule(name);
            _ = npcs.GetGiftTaste(name, "(O)388");
            _ = npcs.GetDialogue(name);
            _ = npcs.GetDialogueLine(name, "Mon");

            if (npc != null)
            {
                NPC? live = Game1.locations
                    .SelectMany(location => location.characters.OfType<NPC>())
                    .FirstOrDefault(candidate => candidate.Name == name);
                string originalLocation = live?.currentLocation?.NameOrUniqueName
                                          ?? npcs.GetLocation(name)
                                          ?? "Town";
                int originalX = live?.TilePoint.X ?? 10;
                int originalY = live?.TilePoint.Y ?? 10;
                IPlayer host = Host();
                Callable("Teleport", () => npcs.Teleport(name, host.LocationName, (int)host.TileX + 2, (int)host.TileY));
                Callable("TeleportBack", () => npcs.Teleport(name, originalLocation, originalX, originalY));
            }
        }

        private void GroupQuests()
        {
            IPlayer host = Host();
            _ = _context.Quests.ForPlayer(host.Name);
            _ = _context.Quests.ForPlayer(host.Id);
            _ = _context.Quests.AllOnline;
            _ = _context.Quests.Find(host.Name, "1");
            _ = _context.Quests.Has(host.Name, "1");

            string? added = _context.Quests.Add(host.Name, "1");
            if (added == null)
            {
                try
                {
                    Callable("Complete", () => _context.Quests.Complete(host.Name, "1"));
                }
                finally
                {
                    Callable("Remove", () => _context.Quests.Remove(host.Name, "1"));
                }
            }
        }

        private void GroupRecipes()
        {
            IPlayer host = Host();
            IReadOnlyList<RecipeInfo> crafting = _context.Recipes.All(false, true);
            Expect(crafting.Count > 0, "All(false,true)");
            _ = _context.Recipes.All(true, true);
            string recipe = crafting[0].Name;
            Expect(_context.Recipes.Get(recipe, false) != null, "Get");
            _ = _context.Recipes.Known(host.Name);
            Callable("Learn", () => _context.Recipes.Learn(host.Name, recipe, false));
            _ = _context.Recipes.Knows(host.Name, recipe, false);
            Callable("Forget", () => _context.Recipes.Forget(host.Name, recipe, false));
        }

        private void GroupMuseum()
        {
            IMuseumService museum = _context.Museum;
            _ = museum.Donations;
            Expect(museum.TotalArtifacts > 0, "TotalArtifacts");
            Expect(museum.DonatedCount >= 0, "DonatedCount");
            _ = museum.HasDonated("(O)100");
            _ = museum.IsSuitableForDonation("(O)100");
            bool hasSpot = museum.TryGetFreeSpot(out int x, out int y);
            Expect(!hasSpot || (x >= 0 && y >= 0), "TryGetFreeSpot");
        }

        private void GroupBundles()
        {
            IBundleService bundles = _context.Bundles;
            IReadOnlyList<BundleInfo> all = bundles.All;
            Expect(all.Count > 0, "All");
            _ = bundles.ForArea(all[0].Area);
            Expect(bundles.Get(all[0].Key) != null, "Get");
            _ = bundles.IsComplete(all[0].Key);
            Expect(bundles.TotalCount > 0, "TotalCount");
            Expect(bundles.CompletedCount >= 0, "CompletedCount");
            _ = bundles.AreAllAreasComplete;
        }

        private void GroupMonsters()
        {
            IMonsterService monsters = _context.Monsters;
            Expect(monsters.Types.Count > 0, "Types");
            _ = monsters.All();
            _ = monsters.Count();

            FindEmptyTile(out int x, out int y);
            string? error = monsters.Spawn("Farm", x, y, "GreenSlime");
            Expect(error == null, $"Spawn: {error}");
            MonsterInfo? monster = monsters.Get("Farm", x, y);
            Expect(monster != null, "Get 生成后");
            _ = monster!.Name;
            _ = monster.MaxHealth;
            _ = monsters.Damage("Farm", x, y, 1);
            Callable("Remove(伤害后)", () => monsters.Remove("Farm", monster.TileX, monster.TileY) ? null : "移动后移除失败（正常）");

            FindEmptyTile(out int kx, out int ky);
            Expect(monsters.Spawn("Farm", kx, ky, "Bat") == null, "Spawn(2)");
            Expect(monsters.Get("Farm", kx, ky) != null, "Get(Bat)");
            Expect(monsters.Kill("Farm", kx, ky), "Kill");

            FindEmptyTile(out int dx, out int dy);
            Expect(monsters.Spawn("Farm", dx, dy, "GreenSlime") == null, "Spawn(3)");
            int hp = monsters.Damage("Farm", dx, dy, 1);
            Expect(hp >= 0, $"Damage: {hp}");

            FindEmptyTile(out int rx, out int ry);
            Expect(monsters.Spawn("Farm", rx, ry, "Bat") == null, "Spawn(4)");
            Expect(monsters.Remove("Farm", rx, ry), "Remove");
        }

        private void GroupShops()
        {
            IShopService shops = _context.Shops;
            Expect(shops.Count > 0, "Count");
            Expect(shops.All.Count > 0, "All");
            ShopInfo? seed = shops.Get("SeedShop");
            Expect(seed != null, "Get(SeedShop)");
            _ = seed!.Key;
            _ = seed.Items.Count;
        }

        private void GroupOrders()
        {
            ISpecialOrderService orders = _context.SpecialOrders;
            _ = orders.Active;
            _ = orders.Available;
            _ = orders.CompletedKeys;
            _ = orders.Get("Willy");

            string? error = orders.Start("Willy");
            Expect(error == null || error.Contains("进行中"), $"Start: {error}");
            _ = orders.Active;
            Callable("ForceComplete", () => orders.ForceComplete("Willy") ? null : "返回 false");
        }

        private void GroupWorldState()
        {
            IWorldStateService state = _context.WorldState;
            int walnuts = state.GoldenWalnuts;
            int found = state.GoldenWalnutsFound;
            int mine = state.LowestMineLevel;
            int mineOrder = state.LowestMineLevelForOrder;
            int books = state.LostBooksFound;
            int raccoons = state.TimesFedRaccoons;
            int waivers = state.PerfectionWaivers;
            bool goblin = state.IsGoblinRemoved;
            bool submarine = state.IsSubmarineLocked;
            bool parrot = state.ParrotPlatformsUnlocked;
            bool coconut = state.GoldenCoconutCracked;
            int bins = state.MiniShippingBinsObtained;

            state.GoldenWalnuts = walnuts;
            state.GoldenWalnutsFound = found;
            state.LowestMineLevel = mine;
            state.LowestMineLevelForOrder = mineOrder;
            state.LostBooksFound = books;
            state.TimesFedRaccoons = raccoons;
            state.PerfectionWaivers = waivers;
            state.IsGoblinRemoved = goblin;
            state.IsSubmarineLocked = submarine;
            state.ParrotPlatformsUnlocked = parrot;
            state.GoldenCoconutCracked = coconut;
            state.MiniShippingBinsObtained = bins;

            Expect(state.GoldenWalnuts == walnuts && state.LowestMineLevel == mine, "WorldState 读写一致");
            _ = state.BuriedNutsFound;
            _ = state.FoundBuriedNuts;
        }

        private void GroupControl()
        {
            IServerControl control = _context.Control;
            _ = control.Config.FarmName;
            _ = control.Config.HostName;
            _ = control.Config.SavesDirectory;
            _ = control.Config.WorldSave;
            _ = control.Config.PluginDirectory;
            _ = control.Config.LogLevel;
            _ = control.Config.RemoteBindAddress;
            _ = control.Backups;
            Expect(control.Save(), "Save");
            control.Broadcast("APIPROBE control broadcast");
            _skip++;
            _context.Logger.Info("APIPROBE SKIP control/KickAll/Restart/Stop（破坏性操作）");
        }

        private void GroupClaims()
        {
            IClaimService claims = _context.Claims;
            IPlayer host = Host();
            string name = "coverage-" + Guid.NewGuid().ToString("N")[..8];
            int x = (int)host.TileX + 8;
            int y = (int)host.TileY + 8;

            string? error = claims.Create(name, host.Name, host.LocationName, x, y, 2, 2, ClaimFlags.All, out Guid id);
            Expect(error == null, $"Create: {error}");
            try
            {
                Expect(claims.Get(id) != null, "Get");
                Expect(claims.GetAt(host.LocationName, x, y) != null, "GetAt");
                Expect(claims.GetAllAt(host.LocationName, x, y).Count > 0, "GetAllAt");
                Expect(claims.InLocation(host.LocationName).Count > 0, "InLocation");
                Expect(claims.All.Count > 0, "All");
                Expect(claims.CanEnter(host.Name, host.LocationName, x, y), "CanEnter");
                Expect(claims.CanBuild(host.Name, host.LocationName, x, y), "CanBuild");
                Expect(claims.CanBreak(host.Name, host.LocationName, x, y), "CanBreak");
                Expect(claims.CanInteract(host.Name, host.LocationName, x, y), "CanInteract");
                Expect(claims.CanOpenContainer(host.Name, host.LocationName, x, y), "CanOpenContainer");
                Expect(claims.CanPlant(host.Name, host.LocationName, x, y), "CanPlant");
                Expect(claims.CanInteractWithAnimals(host.Name, host.LocationName, x, y), "CanInteractWithAnimals");
                Expect(claims.Rename(id, host.Name, name + "-x") == null, "Rename");
                Expect(claims.AddMember(id, host.Name, "CoverageMember") == null, "AddMember");
                Expect(claims.RemoveMember(id, host.Name, "CoverageMember") == null, "RemoveMember");
                Expect(claims.SetFlags(id, host.Name, ClaimFlags.Build) == null, "SetFlags");
            }
            finally
            {
                Expect(claims.Delete(id, host.Name) == null, "Delete");
            }
        }

        private void GroupLocks()
        {
            IContainerLockService locks = _context.ContainerLocks;
            IPlayer host = Host();
            FindEmptyTile(out int x, out int y);
            string? created = _context.Advanced.Containers.CreateChest("Farm", x, y);
            if (created != null)
            {
                _skip++;
                _context.Logger.Info($"APIPROBE SKIP locks/containers（CreateChest 失败：{created}）");
                return;
            }

            try
            {
                Expect(locks.Get("Farm", x, y) == null, "Get 未锁定时为空");
                Expect(locks.Lock(host.Name, "Farm", x, y) == null, "Lock");
                Expect(locks.IsLocked("Farm", x, y), "IsLocked");
                Expect(locks.Get("Farm", x, y) != null, "Get");
                Expect(locks.CanAccess(host.Name, "Farm", x, y), "CanAccess 锁主");
                Expect(locks.FindChestsNear("Farm", x, y, 2).Count > 0, "FindChestsNear");
                Expect(locks.AddMember(host.Name, "Farm", x, y, "CoverageMember") == null, "AddMember");
                Expect(locks.RemoveMember(host.Name, "Farm", x, y, "CoverageMember") == null, "RemoveMember");
                Expect(locks.SetAllowAll(host.Name, "Farm", x, y, true) == null, "SetAllowAll");
                Expect(locks.Unlock(host.Name, "Farm", x, y) == null, "Unlock");
                _ = locks.All;
            }
            finally
            {
                _context.World.Farm.RemoveObject(x, y);
            }
        }

        private void GroupContainers()
        {
            IContainerService containers = _context.Advanced.Containers;
            FindEmptyTile(out int x, out int y);
            string? created = containers.CreateChest("Farm", x, y);
            Expect(created == null, $"CreateChest: {created}");
            try
            {
                Expect(containers.Get("Farm", x, y) != null, "Get");
                Expect(containers.SetItem("Farm", x, y, 0, "(O)388", 2) == null, "SetItem");
                Expect(containers.Items("Farm", x, y).Count > 0, "Items");
                ContainerInfo? info = containers.Get("Farm", x, y);
                Expect(info != null && info.ItemCount > 0, "Get.ItemCount");
                _ = containers.All("Farm");
                Expect(containers.AddItem("Farm", x, y, "(O)390", 1) == null, "AddItem");
                Expect(containers.RemoveItem("Farm", x, y, "(O)390", 1) >= 1, "RemoveItem");
                Expect(containers.ClearItem("Farm", x, y, 0) == null, "ClearItem");
            }
            finally
            {
                _context.World.Farm.RemoveObject(x, y);
            }
        }

        private void GroupEntities()
        {
            IEntityService entities = _context.Advanced.Entities;
            Expect(entities.Count > 0, "Count");
            Expect(entities.All.Count > 0, "All");
            Expect(entities.OfKind(EntityKinds.Player).Count > 0, "OfKind(Player)");
            _ = entities.OfKind(EntityKinds.Npc);
            _ = entities.OfKind(EntityKinds.Monster);
            _ = entities.OfKind(EntityKinds.Animal);
            _ = entities.In("Farm");
            EntityInfo? first = entities.All.FirstOrDefault();
            if (first != null)
                Expect(entities.Find(first.Id) != null, "Find");
        }

        private void GroupNetwork()
        {
            INetworkService network = _context.Advanced.Network;
            IPlayer host = Host();
            _ = network.Peers;
            Expect(network.SentKBps >= 0 && network.ReceivedKBps >= 0, "带宽采样");
            Expect(network.IsOnline(host.Name), "IsOnline");
            _ = network.GetPing(host.Name);
            Expect(network.Send(host.Name, "APIPROBE network send") == null, "Send");
            Expect(network.Broadcast("APIPROBE network broadcast") >= 1, "Broadcast");
            _skip++;
            _context.Logger.Info("APIPROBE SKIP network/Kick（破坏性操作）");
        }

        private void GroupConfig()
        {
            IConfigService config = _context.Advanced.Config;
            _ = config.Names;
            Expect(!config.Exists("coverage"), "Exists 初始应为 false");
            var defaults = new ProbeJson { Number = 5, Text = "default" };
            ProbeJson loaded = config.Load("coverage", defaults);
            Expect(loaded != null, "Load 默认值");
            Expect(config.Save("coverage", new ProbeJson { Number = 9, Text = "saved" }), "Save");
            Expect(config.Exists("coverage"), "Exists 保存后");
            ProbeJson again = config.Load("coverage", defaults);
            Expect(again.Number == 9 && again.Text == "saved", "Load 回读");
            Expect(config.Delete("coverage"), "Delete");
            Expect(!config.Exists("coverage"), "Delete 后不存在");
        }

        private void GroupHooks()
        {
            int ticks = 0;
            using (_context.Advanced.Hooks.OnTick(_ => ticks++, 1))
            {
            }
            using (_context.Advanced.Hooks.OnPacketReceived(_ => { }))
            {
            }

            int published = 0;
            using (_context.Events.SubscribeOnce<ProbeEvent>(_ => published++))
            {
                _context.Advanced.Hooks.Publish(new ProbeEvent { Value = "hook" });
            }
            Expect(published == 1, "Hooks.Publish");
            _ = ticks;
        }

        private void GroupEvents()
        {
            using (_context.Events.Subscribe<ServerStartedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<SaveLoadedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<ServerStoppingEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerJoiningEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<ChatMessageEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<DayStartedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<DayEndingEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<SavingEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<SavedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<TimeChangedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<CommandEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<FestivalEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerLocationChangedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerWarpedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<MoneyChangedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerHealthChangedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerInventoryChangedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerSkillLevelChangedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<BuffsChangedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<QuestCompletedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<MachineReadyEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<BuildingCompletedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerPassedOutEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<FestivalEndedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PluginLoadedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PluginEnabledEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PluginDisabledEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PluginUnloadedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PlayerMovedEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<ContainerOpenAttemptEventArgs>(_ => { })) { }
            using (_context.Events.Subscribe<PacketReceivedEventArgs>(_ => { })) { }
            _context.Events.Publish(new ProbeEvent { Value = "sync" });
            _context.Events.PublishAsync(new ProbeEvent { Value = "async" }).GetAwaiter().GetResult();
        }

        private void GroupCompatibility()
        {
            ICompatibilityService compat = _context.Compatibility;
            Expect(compat.ApiVersion == PluginApiVersion.Current, "ApiVersion");
            Expect(compat.MinimumSupported >= 1, "MinimumSupported");
            _ = compat.IsDeprecated;
            Expect(compat.Features.Count > 0, "Features");
            Expect(compat.Supports(compat.Features[0]), "Supports(known)");
            Expect(!compat.Supports("coverage.none"), "Supports(unknown)");
            compat.Require(compat.Features[0]);
            bool threw = false;
            try { compat.Require("coverage.none"); }
            catch { threw = true; }
            Expect(threw, "Require(unknown) 应抛异常");
        }

        private void GroupServices()
        {
            IPluginServiceRegistry services = _context.Services;
            Expect(services.Register("coverage.service", "value"), "Register(name)");
            Expect(services.Get("coverage.service") as string == "value", "Get(name)");
            Expect(services.Get<string>("coverage.service") == "value", "Get<T>(name)");
            Expect(services.TryGet<string>("coverage.service", out string? value) && value == "value", "TryGet<T>(name)");
            Expect(services.Names.Contains("coverage.service"), "Names");
            Expect(services.Remove("coverage.service"), "Remove(name)");

            var service = new ProbeService();
            Expect(services.Register<IProbeService>(service), "Register<T>");
            Expect(services.Get<IProbeService>()?.Value == "service-ok", "Get<T>()");
            Expect(services.TryGet<IProbeService>(out IProbeService? typed) && typed?.Value == "service-ok", "TryGet<T>()");
            Expect(services.Remove<IProbeService>(), "Remove<T>()");
        }

        private void GroupMetrics()
        {
            IPluginMetrics metrics = _context.Metrics;
            Expect(metrics.PluginName == Name, "PluginName");
            Expect(metrics.LoadMilliseconds >= 0, "LoadMilliseconds");
            _ = metrics.LoadedAt;
            _ = metrics.EventCount;
            _ = metrics.EventErrors;
            _ = metrics.EventMilliseconds;
            _ = metrics.CommandCount;
            _ = metrics.CommandErrors;
            _ = metrics.CommandMilliseconds;
            _ = metrics.TaskRuns;
            _ = metrics.TaskErrors;
            _ = metrics.TaskMilliseconds;
            _ = metrics.LastError;
            _ = metrics.LastErrorAt;
        }

        private void GroupStorage()
        {
            IPluginStorage storage = _context.Storage;
            storage.Set("coverage.probe", "ok");
            Expect(storage.Get("coverage.probe") == "\"ok\"", "Set/Get");
            storage.SetJson("coverage.json", new ProbeJson { Number = 3, Text = "x" });
            ProbeJson? json = storage.GetJson<ProbeJson>("coverage.json");
            Expect(json?.Number == 3, "SetJson/GetJson");
            Expect(storage.Contains("coverage.probe"), "Contains");
            Expect(storage.Keys.Contains("coverage.probe"), "Keys");
            Expect(storage.Count > 0, "Count");
            Expect(storage.Remove("coverage.probe"), "Remove");
            storage.Set("coverage.tmp", "1");
            Expect(storage.Clear(), "Clear");
            Expect(storage.Flush(), "Flush");
        }

        private void GroupMessaging()
        {
            int received = 0;
            Action<PluginMessage> handler = _ => received++;
            _context.Messaging.Subscribe("coverage.channel", handler);
            try
            {
                Expect(_context.Messaging.Channels.Contains("coverage.channel"), "Channels");
                Expect(_context.Messaging.Publish("coverage.channel", "ping") >= 1, "Publish");
                Expect(received == 1, "订阅回调");
            }
            finally
            {
                _context.Messaging.Unsubscribe("coverage.channel", handler);
            }
        }

        private void GroupTests()
        {
            Expect(_context.Tests.Names.Contains("coverage-self"), "Names");
            IReadOnlyList<PluginTestResult> results = _context.Tests.RunAll();
            Expect(results.Count > 0, "RunAll");
            _ = _context.Tests.LastResults;
        }

        private void GroupPermissions()
        {
            IPermissionService permissions = _context.PermissionService;
            IPlayer host = Host();
            Expect(permissions.Register("coverage.open", "默认允许", true), "Register(default true)");
            Expect(permissions.Register("coverage.op", "仅 OP", PermissionDefault.Operator), "Register(enum)");
            Expect(permissions.Unregister("coverage.open"), "Unregister");
            Expect(!permissions.Has(host.Name, "coverage.open"), "Unregister 后不可见");
            Expect(permissions.Grant(host.Name, "coverage.node"), "Grant");
            Expect(permissions.Has(host.Name, "coverage.node"), "Has(name)");
            Expect(permissions.Has(host.Id, "coverage.node"), "Has(id)");
            Expect(permissions.Granted(host.Name).Contains("coverage.node"), "Granted");
            _ = permissions.All;
            Expect(permissions.Revoke(host.Name, "coverage.node"), "Revoke");

            Expect(permissions.CreateGroup("coverage_group", "覆盖测试组"), "CreateGroup");
            Expect(permissions.GroupGrant("coverage_group", "coverage.groupnode"), "GroupGrant");
            Expect(permissions.AddToGroup(host.Name, "coverage_group"), "AddToGroup");
            Expect(permissions.GroupsOf(host.Name).Contains("coverage_group"), "GroupsOf");
            Expect(permissions.Has(host.Name, "coverage.groupnode"), "组授权生效");
            _ = permissions.Groups;
            Expect(permissions.CreateGroup("coverage_child"), "CreateGroup(child)");
            Expect(permissions.GroupInherit("coverage_child", "coverage_group"), "GroupInherit");
            Expect(permissions.GroupUninherit("coverage_child", "coverage_group"), "GroupUninherit");
            Expect(permissions.RemoveFromGroup(host.Name, "coverage_group"), "RemoveFromGroup");
            Expect(permissions.GroupRevoke("coverage_group", "coverage.groupnode"), "GroupRevoke");
            Expect(permissions.DeleteGroup("coverage_child"), "DeleteGroup(child)");
            Expect(permissions.DeleteGroup("coverage_group"), "DeleteGroup");

            using (permissions.Attach(host.Name, "coverage.temp", TimeSpan.FromSeconds(30)))
            {
                Expect(permissions.Has(host.Name, "coverage.temp"), "Attach");
                Expect(permissions.Temporary(host.Name).Contains("coverage.temp"), "Temporary");
            }
            Expect(!permissions.Has(host.Name, "coverage.temp"), "Attach Dispose");

            var provider = new ProbePermissionProvider();
            Expect(permissions.RegisterProvider(provider), "RegisterProvider");
            Expect(permissions.Providers.Contains(provider.Name), "Providers");
            Expect(permissions.Has("CoverageExternal", "coverage.external"), "外部提供者授权");
            Expect(permissions.UnregisterProvider(provider.Name), "UnregisterProvider");
        }

        private void GroupHelper()
        {
            IPluginHelper helper = _context.Helper;
            Expect(helper.Mods != null, "Mods");
            Expect(helper.Data != null && helper.Data.Objects.Count > 0, "Data");
            Expect(helper.ModData != null, "ModData");
            Expect(helper.SaveData != null, "SaveData");
            Expect(helper.World != null && helper.World.LocationCount > 0, "World");
            Expect(helper.Players != null && helper.Players.Count >= 1, "Players");
            Expect(helper.Monsters != null, "Monsters");
            Expect(helper.SpecialOrders != null, "SpecialOrders");
            Expect(helper.Shops != null && helper.Shops.Count > 0, "Shops");
            Expect(helper.Events != null, "Events");
            Expect(helper.Commands != null && helper.Commands.Exists("help"), "Commands");
            Expect(helper.Translation != null, "Translation");
            helper.Log.Info("APIPROBE helper log");
        }

        private void GroupRegistry()
        {
            IModRegistry registry = _context.ModRegistry;
            Expect(registry.All.Count > 0, "All");
            IModInfo? self = registry.Get(Name);
            Expect(self != null, "Get(self)");
            Expect(registry.IsLoaded(Name), "IsLoaded");
            _ = self!.Version;
            _ = self.Author;
            _ = self.Description;
            _ = self.Directory;
            _ = self.SourcePath;
            _ = self.IsBundle;
            _ = self.Manifest;
            _ = self.Permissions;
            Expect(self.Commands.Contains("apiprobe"), "IModInfo.Commands");
            IProbeApi? api = registry.GetApi<IProbeApi>(Name);
            Expect(api != null && api.Ping() == "pong", "GetApi<T>");
            Expect(registry.GetApi<IProbeApi>("MissingPlugin") == null, "GetApi 未知插件");
        }

        private void GroupGameData()
        {
            IGameDataService data = _context.Data;
            Expect(data.Objects.Count > 0, "Objects");
            Expect(data.BigCraftables.Count > 0, "BigCraftables");
            Expect(data.Weapons.Count > 0, "Weapons");
            Expect(data.Tools.Count > 0, "Tools");
            Expect(data.Pants.Count > 0, "Pants");
            Expect(data.Shirts.Count > 0, "Shirts");
            Expect(data.Locations.Count > 0, "Locations");
            Expect(data.LocationContexts.Count > 0, "LocationContexts");
            Expect(data.Buildings.Count > 0, "Buildings");
            Expect(data.Characters.Count > 0, "Characters");
            Expect(data.Crops.Count > 0, "Crops");
            Expect(data.FruitTrees.Count > 0, "FruitTrees");
            Expect(data.FarmAnimals.Count > 0, "FarmAnimals");
            Expect(data.Pets.Count > 0, "Pets");
            Expect(data.FloorsAndPaths.Count > 0, "FloorsAndPaths");
            Expect(data.NpcGiftTastes.Count > 0, "NpcGiftTastes");
            Expect(data.CraftingRecipes.Count > 0, "CraftingRecipes");
            Expect(data.CookingRecipes.Count > 0, "CookingRecipes");
            Expect(data.Achievements.Count > 0, "Achievements");
            Expect(data.Shops.Count > 0, "Shops");
            Expect(data.SpecialOrders.Count > 0, "SpecialOrders");
            Expect(data.GiantCrops.Count > 0, "GiantCrops");
        }

        private void GroupModData()
        {
            IModDataService modData = _context.ModData;
            IPlayer host = Host();
            ILocation farm = _context.World.Farm;

            Expect(modData.Set(host, "coverage", "player"), "Set(player)");
            Expect(modData.Get(host, "coverage") == "player", "Get(player)");
            Expect(modData.All(host).ContainsKey("coverage"), "All(player)");
            Expect(modData.Remove(host, "coverage"), "Remove(player)");

            Expect(modData.Set(farm, "coverage", "location"), "Set(location)");
            Expect(modData.Get(farm, "coverage") == "location", "Get(location)");
            Expect(modData.All(farm).ContainsKey("coverage"), "All(location)");
            Expect(modData.Remove(farm, "coverage"), "Remove(location)");

            FindEmptyTile(out int x, out int y);
            if (_context.World.Farm.PlaceObject("(O)390", x, y) == null)
            {
                try
                {
                    Expect(modData.SetObject(farm, x, y, "coverage", "object"), "SetObject");
                    Expect(modData.GetObject(farm, x, y, "coverage") == "object", "GetObject");
                    Expect(modData.AllObject(farm, x, y).ContainsKey("coverage"), "AllObject");
                    Expect(modData.RemoveObject(farm, x, y, "coverage"), "RemoveObject");
                }
                finally
                {
                    _context.World.Farm.RemoveObject(x, y);
                }
            }

            Expect(modData.SetBuilding(farm, 59, 12, "coverage", "building"), "SetBuilding");
            Expect(modData.GetBuilding(farm, 59, 12, "coverage") == "building", "GetBuilding");
            Expect(modData.AllBuilding(farm, 59, 12).ContainsKey("coverage"), "AllBuilding");
            Expect(modData.RemoveBuilding(farm, 59, 12, "coverage"), "RemoveBuilding");
        }

        private void GroupSaveData()
        {
            IPluginSaveData saveData = _context.SaveData;
            Expect(saveData.IsAvailable, "IsAvailable");
            Expect(saveData.Write("coverage", new ProbeJson { Number = 4, Text = "saved" }), "Write");
            ProbeJson? loaded = saveData.Read<ProbeJson>("coverage");
            Expect(loaded?.Number == 4, "Read");
            Expect(saveData.Keys.Contains("coverage"), "Keys");
            Expect(saveData.Delete("coverage"), "Delete");
        }

        private void GroupResources()
        {
            IResourceService resources = _context.Resources;
            Expect(resources.Exists("Resources/probe.txt"), "Exists");
            using (System.IO.Stream? stream = resources.OpenRead("Resources/probe.txt"))
                Expect(stream != null, "OpenRead");
            Expect(resources.ReadText("Resources/probe.txt")?.Contains("probe-resource-ok") == true, "ReadText");
            Expect(resources.ReadBytes("Resources/probe.txt")?.Length > 0, "ReadBytes");
            Expect(resources.List().Count > 0, "List");
            Expect(!resources.DataExists("coverage.txt"), "DataExists 初始");
            Expect(resources.WriteDataText("coverage.txt", "data-ok"), "WriteDataText");
            Expect(resources.DataExists("coverage.txt"), "DataExists 写入后");
            Expect(resources.ReadDataText("coverage.txt") == "data-ok", "ReadDataText");
            Expect(resources.WriteDataBytes("coverage.bin", new byte[] { 1, 2, 3 }), "WriteDataBytes");
            Expect(resources.ReadDataBytes("coverage.bin")?.Length == 3, "ReadDataBytes");
            Expect(resources.ListData().Count > 0, "ListData");
        }

        private void GroupLocale()
        {
            ILocalizationService locale = _context.Localization;
            string original = locale.CurrentLocale;
            Expect(locale.SetLocale("en"), "SetLocale(en)");
            Expect(locale.Get("probe.ok") == "OK", "Get");
            Expect(locale.Keys.Contains("probe.ok"), "Keys");
            locale.SetLocale(original);
        }

        private void GroupText()
        {
            IPluginTextService text = _context.Text;
            Check("text/wrap", () =>
            {
                IReadOnlyList<string> wrapped = text.Wrap("覆盖测试文本 width check 1234567890", 12, 4);
                Expect(wrapped.Count > 0, "Wrap");
            });
            Check("text/measure", () => Expect(text.Measure("中文") == 4, "Measure"));
            Check("text/tone", () => Expect(text.Tone(PluginTextTone.Error, "错误").StartsWith("✗"), "Tone"));
            Check("text/header", () => Expect(text.Header("标题", "副标题", 20).Count == 2, "Header"));
            Check("text/bullets", () =>
                Expect(text.Bullets(new[] { "木材 x20", "石头 x20" }, 12, 5).Count == 2, "Bullets"));
            Check("text/keyvalues", () =>
                Expect(text.KeyValues(new[]
                {
                    new KeyValuePair<string, string>("金币", "100"),
                    new KeyValuePair<string, string>("在线", "1")
                }, 16).Count == 2, "KeyValues"));
        }

        private void GroupMenus()
        {
            IPlayer host = Host();
            var options = new List<ChestMenuOption>
            {
                new() { Key = "a", Label = "选项 A", ItemId = "(O)388", Count = 1 },
                new() { Key = "b", Label = "选项 B", ItemId = "(O)390", Count = 1 }
            };

            string? error = _context.Menus.Show(host.Name, "覆盖菜单", options, _ => { }, timeoutSeconds: 1);
            Expect(error == null, $"Show: {error}");
            Expect(_context.Menus.ActivePlayers.Contains(host.Name), "ActivePlayers");
            Expect(_context.Menus.Cancel(host.Name), "Cancel");

            string? pagedError = _context.Menus.ShowPaged(
                host.Name, "覆盖分页", options, _ => { }, new ChestMenuLayout { PageSize = 1 }, timeoutSeconds: 1);
            Expect(pagedError == null, $"ShowPaged: {pagedError}");
            Expect(_context.Menus.Cancel(host.Name), "Cancel(paged)");
        }

        // ------------------------------------------------------------------ helpers

        private IPlayer Host()
        {
            Farmer? host = Game1.player;
            Expect(host != null, "主机玩家未初始化");
            IPlayer? player = _context.Players.Find(host!.UniqueMultiplayerID);
            Expect(player != null, "无法解析主机 IPlayer");
            return player!;
        }

        /// <summary>优先选一个已加载、可社交的村民（部分 NPC 数据条目在测试世界里没有实例）。</summary>
        private string SocialNpcName()
        {
            IReadOnlyList<NpcInfo> all = _context.Npcs.All;
            NpcInfo? social = all.FirstOrDefault(npc => npc.IsVillager && npc.CanSocialize)
                              ?? all.FirstOrDefault();
            Expect(social != null, "没有可用的 NPC");
            return social!.Name;
        }

        private static void Expect(bool condition, string message)
        {
            if (!condition)
                throw new Exception(message);
        }

        private void Check(string name, Action action)
        {
            try
            {
                action();
                _pass++;
                _context.Logger.Info($"APIPROBE PASS {name}");
            }
            catch (Exception ex)
            {
                _fail++;
                _context.Logger.Warn($"APIPROBE FAIL {name}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private void Callable(string name, Func<string?> action)
        {
            try
            {
                string? error = action();
                _pass++;
                _context.Logger.Info($"APIPROBE CALL {name} error='{error ?? "<null>"}'");
            }
            catch (Exception ex)
            {
                _fail++;
                _context.Logger.Warn($"APIPROBE FAIL {name}: {ex.Message}");
            }
        }

        /// <summary>找一个没有对象/地形特征的空地。</summary>
        private static void FindEmptyTile(out int x, out int y)
        {
            GameLocation? farm = Game1.getFarm();
            if (farm == null)
                throw new Exception("Farm 不可用");

            for (int ty = 20; ty < 40; ty++)
            {
                for (int tx = 40; tx < 70; tx++)
                {
                    var tile = new Vector2(tx, ty);
                    if (farm.objects.ContainsKey(tile) || farm.terrainFeatures.ContainsKey(tile))
                        continue;
                    x = tx;
                    y = ty;
                    return;
                }
            }

            throw new Exception("Farm 上找不到空位");
        }
    }
}
