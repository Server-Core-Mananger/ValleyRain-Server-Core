#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Objects;
using ValleyRain;

namespace CapabilityProbe
{
    public sealed class ProbeConfig
    {
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// 运行会修改世界的保护链路集成测试（放置箱子、创建临时区域、移动主机）。
        /// 默认关闭；只在测试世界开启。
        /// </summary>
        public bool Integration { get; set; } = false;

        /// <summary>保留集成测试放置的箱子和锁定，供真实客户端开箱验证；测试后手动清理。</summary>
        public bool KeepArtifacts { get; set; } = false;
    }

    /// <summary>
    /// 启动约 3 秒后对文档中的核心 API 做一次只读/可回滚自检，日志中以 PROBE PASS/FAIL 输出。
    /// 配置 <c>Integration: true</c> 时，再运行保护链路集成测试（箱子锁 + 禁区传送）。
    /// </summary>
    public sealed class CapabilityProbe : IValleyPlugin, IPluginLifecycle
    {
        private IPluginContext _context = null!;
        private ProbeConfig _settings = new();
        private int _pass;
        private int _fail;
        private int _integrationPass;
        private int _integrationFail;
        private IDisposable? _integrationSubscription;
        private string? _originalLocation;
        private float _originalX;
        private float _originalY;

        public string Name => "CapabilityProbe";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            _settings = context.GetConfig<ProbeConfig>();
            context.PermissionService.Register("probe.use", "能力自检命令", false);
            context.Commands.Create("probe")
                .Description("立即运行插件能力自检。")
                .Usage("probe")
                .Permission("probe.use")
                .Executor(_ => RunSelfTest())
                .Register();

            context.Logger.Info("能力自检将在世界稳定后运行（约 3 秒）。");
            context.Scheduler.ScheduleOnce(TimeSpan.FromSeconds(3), RunSelfTest);

            if (_settings.Integration)
            {
                context.Logger.Info("保护链路集成测试已启用，将在 5 秒后运行（会临时修改世界）。");
                context.Scheduler.ScheduleOnce(TimeSpan.FromSeconds(5), RunIntegrationTests);
            }
        }

        public void OnLoad(IPluginContext context) => _context = context;
        public void OnEnable() => _context.Logger.Info("CapabilityProbe 已启用。");
        public void OnDisable() => _context.Logger.Info("CapabilityProbe 已停用。");
        public void OnUnload()
        {
            _integrationSubscription?.Dispose();
            _integrationSubscription = null;
        }
        public void Shutdown() => _context.Logger.Info("CapabilityProbe 已卸载。");

        private void RunSelfTest()
        {
            _pass = 0;
            _fail = 0;
            _context.Logger.Info("===== PROBE START =====");

            Farmer? host = Game1.player;
            IPlayer? player = host == null
                ? null
                : _context.Players.Find(host.UniqueMultiplayerID);

            Check("context.ApiVersion", () =>
            {
                if (_context.ApiVersion != PluginApiVersion.Current)
                    throw new Exception($"expected {PluginApiVersion.Current}, got {_context.ApiVersion}");
            });

            Check("lifecycle/manager", () =>
            {
                if (!_context.LoadedPlugins.Contains(Name))
                    throw new Exception("plugin not in LoadedPlugins");
                _ = _context.Metrics.EventCount;
                _ = _context.Server.IsClockRunning;
                _ = _context.Server.Calendar;
            });

            Check("players/service", () =>
            {
                if (_context.Players.Count == 0)
                    throw new Exception("no online players");
                _ = _context.Players.OnlineNames;
                _ = _context.Players.Operators;
            });

            Check("players/deep-state", () =>
            {
                if (player == null)
                    throw new Exception("host player not resolved");
                _ = player.Name;
                _ = player.LocationName;
                _ = player.Stats.GiftsGiven;
                _ = player.Stats.All.Count;
                _ = player.Buffs.Count;
                _ = player.Equipment.Count;
                _ = player.Professions.Count;
                _ = player.SkillExperience("farming");
                _ = player.MailReceived.Count;
                _ = player.Mailbox.Count;
                _ = player.InventoryItems.Count;
                _ = player.IsInBed;
                _ = player.HasPassedOut;
            });

            Check("world/service", () =>
            {
                if (_context.World.LocationNames.Count == 0)
                    throw new Exception("no locations");
                if (_context.World.Farm == null)
                    throw new Exception("no farm");
                _ = _context.World.TimeOfDay;
                _ = _context.World.Weather;
                _ = _context.World.DebrisCount("Farm");
                _ = _context.World.Locations.Count;
            });

            Check("items/service", () =>
            {
                IItemInfo? info = _context.Items.Describe("(O)388");
                if (info == null)
                    throw new Exception("wood not found");
                IReadOnlyList<IItemInfo> matches = _context.Items.Search("388", 5);
                if (matches.Count == 0)
                    throw new Exception("search returned no items");
            });

            Check("farm/service", () =>
            {
                _ = _context.Farm.Crops("Farm");
                _ = _context.Farm.Trees("Farm");
                _ = _context.Farm.Animals();
                _ = _context.Farm.Machines("Farm");
                _ = _context.Farm.Buildings();
            });

            Check("npc/service", () =>
            {
                IReadOnlyList<string> names = _context.Npcs.Names;
                if (names.Count == 0)
                    throw new Exception("no NPC names");
                NpcInfo? npc = names
                    .Select(_context.Npcs.Find)
                    .FirstOrDefault(value => value != null);
                if (npc == null)
                    throw new Exception("no loaded NPC could be resolved");
                _ = _context.Npcs.GetGiftTaste(npc.Name, "(O)388");
            });

            Check("quest/service", () =>
            {
                if (player == null)
                    throw new Exception("host player not resolved");
                _ = _context.Quests.ForPlayer(player.Id);
                _ = _context.Quests.AllOnline;
            });

            Check("recipe/service", () =>
            {
                if (_context.Recipes.All().Count == 0)
                    throw new Exception("no recipes");
                if (player != null)
                    _ = _context.Recipes.Known(player.Name);
            });

            Check("claims/service", () =>
            {
                if (player == null)
                    throw new Exception("host player not resolved");
                string name = "probe-" + Guid.NewGuid().ToString("N")[..8];
                string? error = _context.Claims.Create(
                    name, player.Name, player.LocationName,
                    (int)player.TileX, (int)player.TileY, 2, 2,
                    ClaimFlags.All, out Guid id);
                if (error != null)
                    throw new Exception(error);
                if (_context.Claims.GetAt(player.LocationName, (int)player.TileX, (int)player.TileY) == null)
                    throw new Exception("claim not found at tile");
                if (!_context.Claims.CanBuild(player.Name, player.LocationName, (int)player.TileX, (int)player.TileY))
                    throw new Exception("owner cannot build in own claim");
                string? deleteError = _context.Claims.Delete(id, player.Name);
                if (deleteError != null)
                    throw new Exception(deleteError);
            });

            Check("container-lock/service", () =>
            {
                if (player == null)
                    throw new Exception("host player not resolved");
                _ = _context.ContainerLocks.FindChestsNear(
                    player.LocationName, (int)player.TileX, (int)player.TileY, 10);
                _ = _context.ContainerLocks.All;
            });

            Check("storage", () =>
            {
                _context.Storage.Set("probe", "ok");
                if (_context.Storage.Get("probe") != "\"ok\"")
                    throw new Exception("unexpected storage value");
                if (!_context.Storage.Flush())
                    throw new Exception("flush failed");
                _context.Storage.Remove("probe");
            });

            Check("resources/localization", () =>
            {
                if (_context.Resources.ReadText("Resources/probe.txt") == null)
                    throw new Exception("embedded resource not found");
                if (_context.Localization.Get("probe.ok") != "OK")
                    throw new Exception("localization key not found");
                if (_context.Resources.List().Count == 0)
                    throw new Exception("no embedded resources listed");
            });

            Check("services/messaging", () =>
            {
                if (!_context.Services.Register("probe.service", "value"))
                    throw new Exception("service registration failed");
                if (_context.Services.Get<string>("probe.service") != "value")
                    throw new Exception("service lookup failed");
                _context.Services.Remove("probe.service");

                bool received = false;
                Action<PluginMessage> handler = _ => received = true;
                _context.Messaging.Subscribe("probe.channel", handler);
                try
                {
                    _context.Messaging.Publish("probe.channel", "ping");
                    if (!received)
                        throw new Exception("message not delivered");
                }
                finally
                {
                    _context.Messaging.Unsubscribe("probe.channel", handler);
                }
            });

            Check("permissions", () =>
            {
                if (!_context.PermissionService.Register("probe.permission", "test", false))
                    throw new Exception("permission register failed");
                if (player == null)
                    return;
                _context.PermissionService.Grant(player.Name, "probe.permission");
                if (!_context.PermissionService.Has(player.Name, "probe.permission"))
                    throw new Exception("granted permission not visible");
                _context.PermissionService.Revoke(player.Name, "probe.permission");
            });

            Check("scheduler", () =>
            {
                Guid id = _context.Scheduler.ScheduleOnce(TimeSpan.FromMilliseconds(100), () => { });
                if (id == Guid.Empty)
                    throw new Exception("schedule returned empty id");
                _context.Scheduler.RunOnMainThread(() => { });
                Task<int> task = _context.Scheduler.RunAsync(() => 1);
                if (task == null)
                    throw new Exception("async task is null");
            });

            Check("commands", () =>
            {
                if (!_context.Commands.Exists("help"))
                    throw new Exception("help command not found");
                _ = _context.Commands.Execute("help");
            });

            Check("events/subscribe", () =>
            {
                using IDisposable subscription = _context.Events.Subscribe<ChatMessageEventArgs>(_ => { });
                if (subscription == null)
                    throw new Exception("subscription is null");
            });

            Check("plugin-result", () =>
            {
                if (!PluginResult.Ok().Success)
                    throw new Exception("PluginResult.Ok failed");
                if (PluginResult.Fail("x").Success)
                    throw new Exception("PluginResult.Fail succeeded");
            });

            _context.Logger.Info($"===== PROBE SUMMARY pass={_pass} fail={_fail} =====");
        }

        /// <summary>
        /// 保护链路集成测试：真实放置箱子并触发开箱事件，验证 ProtectionPlugin 取消与推离；
        /// 再创建 DenyEntry 区域并把主机传送进去，验证 PlayerMoved 传送回原位。
        /// 只在测试世界开启（<see cref="ProbeConfig.Integration"/>）。
        /// </summary>
        private void RunIntegrationTests()
        {
            _integrationPass = 0;
            _integrationFail = 0;

            if (!_context.LoadedPlugins.Contains("ProtectionPlugin"))
            {
                _context.Logger.Info("PROBE INTEGRATION SKIP ProtectionPlugin is not loaded.");
                return;
            }

            _context.Logger.Info("===== PROBE INTEGRATION START =====");

            Farmer? host = Game1.player;
            IPlayer? player = host == null ? null : _context.Players.Find(host.UniqueMultiplayerID);
            ILocation? farm = _context.World.Get("Farm");

            if (player != null)
            {
                _originalLocation = player.LocationName;
                _originalX = player.TileX;
                _originalY = player.TileY;
            }

            bool ready = false;
            CheckIntegration("integration/setup", () =>
            {
                if (player == null)
                    throw new Exception("主机玩家未解析");
                if (farm == null)
                    throw new Exception("找不到 Farm");
                ready = true;
            });

            if (!ready)
            {
                SummarizeIntegration();
                return;
            }

            int chestX = -1;
            int chestY = -1;
            CheckIntegration("integration/chest-place", () =>
            {
                (int dx, int dy)[] offsets =
                {
                    (2, 0), (0, 2), (-2, 0), (0, -2),
                    (3, 0), (0, 3), (2, 2), (-2, -2)
                };
                int baseX = (int)player!.TileX;
                int baseY = (int)player.TileY;
                foreach ((int dx, int dy) in offsets)
                {
                    int x = baseX + dx;
                    int y = baseY + dy;
                    if (farm!.HasObjectAt(x, y))
                        continue;
                    string? error = farm.PlaceObject("(BC)130", x, y);
                    if (error != null)
                        continue;

                    // (BC)130 is created as a plain Object; replace it with a real Chest so the
                    // container watcher (openChestEvent) can observe open attempts.
                    GameLocation? map = Game1.getLocationFromName("Farm");
                    if (map == null)
                        throw new Exception("Farm 不可用");
                    var tile = new Vector2(x, y);
                    if (!map.objects.TryGetValue(tile, out StardewValley.Object? placed) || placed is not Chest)
                    {
                        map.objects.Remove(tile);
                        map.objects.Add(tile, new Chest(true, tile) { Location = map });
                    }

                    chestX = x;
                    chestY = y;
                    _context.Logger.Info($"PROBE CHEST Farm ({chestX},{chestY})");
                    return;
                }
                throw new Exception("玩家附近没有可放置箱子的空位");
            });

            if (chestX < 0)
            {
                SummarizeIntegration();
                return;
            }

            CheckIntegration("integration/chest-lock", () =>
            {
                string? error = _context.ContainerLocks.Lock("OtherOwner", "Farm", chestX, chestY);
                if (error != null)
                    throw new Exception(error);
                if (!_context.ContainerLocks.IsLocked("Farm", chestX, chestY))
                    throw new Exception("刚锁定的箱子不可见");
                if (_context.ContainerLocks.CanAccess(player!.Name, "Farm", chestX, chestY))
                    throw new Exception("非成员不应有访问权限");
            });

            ContainerOpenAttemptEventArgs? observed = null;
            _integrationSubscription = _context.Events.Subscribe<ContainerOpenAttemptEventArgs>(
                args => observed = args, EventPriority.Monitor, ignoreCancelled: false);

            CheckIntegration("integration/chest-trigger", () =>
            {
                string? moveError = player!.TeleportTo("Farm", chestX + 1, chestY);
                if (moveError != null)
                    throw new Exception(moveError);

                GameLocation? map = Game1.getLocationFromName("Farm");
                if (map == null)
                    throw new Exception("Farm 不可用");
                if (!map.objects.TryGetValue(new Vector2(chestX, chestY), out StardewValley.Object? placed) ||
                    placed is not Chest)
                {
                    throw new Exception("放置的箱子不是 Chest");
                }
            });

            // Let the container watcher record this chest once before changing its counter;
            // otherwise the first snapshot would swallow the increment as the baseline.
            _context.Scheduler.ScheduleOnce(TimeSpan.FromSeconds(1.5), () =>
            {
                CheckIntegration("integration/chest-open", () =>
                {
                    GameLocation? map = Game1.getLocationFromName("Farm");
                    if (map == null)
                        throw new Exception("Farm 不可用");
                    if (!map.objects.TryGetValue(new Vector2(chestX, chestY), out StardewValley.Object? placed) ||
                        placed is not Chest chest)
                    {
                        throw new Exception("放置的箱子不是 Chest");
                    }
                    chest.openChestEvent.Counter.Value += 1;
                });

                _context.Scheduler.ScheduleOnce(TimeSpan.FromSeconds(2.5), () =>
                {
                    CheckIntegration("integration/chest-deny", () =>
                    {
                        if (observed == null)
                            throw new Exception("ContainerOpenAttempt 未触发");
                        if (!observed.Cancel)
                            throw new Exception("开箱没有被取消");
                        if (string.IsNullOrWhiteSpace(observed.CancelMessage))
                            throw new Exception("取消提示为空");
                    });

                    CheckIntegration("integration/chest-push", () =>
                    {
                        IPlayer? current = _context.Players.Find(player!.Id);
                        if (current == null)
                            throw new Exception("玩家在拦截后消失");
                        if ((int)current.TileX == chestX + 1 && (int)current.TileY == chestY)
                            throw new Exception("玩家没有被推离锁定的箱子");
                    });

                    if (_settings.KeepArtifacts)
                    {
                        _context.Logger.Info($"PROBE INTEGRATION kept locked chest at Farm ({chestX},{chestY}) for a real-client test.");
                    }
                    else
                    {
                        _context.ContainerLocks.Unlock("OtherOwner", "Farm", chestX, chestY);
                        farm!.RemoveObject(chestX, chestY);
                    }

                    RunClaimIntegration(player!);
                });
            });
        }

        private void RunClaimIntegration(IPlayer player)
        {
            int claimX = (int)player.TileX + 6;
            int claimY = (int)player.TileY + 6;
            string name = "probe-entry-" + Guid.NewGuid().ToString("N")[..8];
            Guid id = Guid.Empty;
            bool created = false;

            CheckIntegration("integration/claim-create", () =>
            {
                string? error = _context.Claims.Create(
                    name, "OtherOwner", "Farm", claimX, claimY, 3, 3, ClaimFlags.DenyEntry, out id);
                if (error != null)
                    throw new Exception(error);
                created = true;
            });

            if (!created)
            {
                SummarizeIntegration();
                return;
            }

            CheckIntegration("integration/claim-block", () =>
            {
                if (_context.Claims.CanEnter(player.Name, "Farm", claimX + 1, claimY + 1))
                    throw new Exception("DenyEntry 未阻止进入");
                string? error = player.TeleportTo("Farm", claimX + 1, claimY + 1);
                if (error != null)
                    throw new Exception(error);
            });

            _context.Scheduler.ScheduleOnce(TimeSpan.FromSeconds(2.5), () =>
            {
                CheckIntegration("integration/claim-teleport-back", () =>
                {
                    IPlayer? current = _context.Players.Find(player.Id);
                    if (current == null)
                        throw new Exception("玩家消失");
                    if ((int)current.TileX == claimX + 1 && (int)current.TileY == claimY + 1)
                        throw new Exception("玩家仍停留在禁区");
                });

                _context.Claims.Delete(id, "OtherOwner");
                SummarizeIntegration();
            });
        }

        private void CheckIntegration(string name, Action action)
        {
            try
            {
                action();
                _integrationPass++;
                _context.Logger.Info($"PROBE INTEGRATION PASS {name}");
            }
            catch (Exception ex)
            {
                _integrationFail++;
                _context.Logger.Warn($"PROBE INTEGRATION FAIL {name}: {ex.Message}");
            }
        }

        private void SummarizeIntegration()
        {
            _integrationSubscription?.Dispose();
            _integrationSubscription = null;
            RestorePlayerPosition();
            _context.Logger.Info($"===== PROBE INTEGRATION SUMMARY pass={_integrationPass} fail={_integrationFail} =====");
        }

        private void RestorePlayerPosition()
        {
            if (_originalLocation == null || Game1.player == null)
                return;

            IPlayer? current = _context.Players.Find(Game1.player.UniqueMultiplayerID);
            string? error = current?.TeleportTo(_originalLocation, _originalX, _originalY);
            if (error != null)
                _context.Logger.Warn($"PROBE INTEGRATION could not restore player position: {error}");
            _originalLocation = null;
        }

        private void Check(string name, Action action)
        {
            try
            {
                action();
                _pass++;
                _context.Logger.Info($"PROBE PASS {name}");
            }
            catch (Exception ex)
            {
                _fail++;
                _context.Logger.Warn($"PROBE FAIL {name}: {ex.Message}");
            }
        }
    }
}
