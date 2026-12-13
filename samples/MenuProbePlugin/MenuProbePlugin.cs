using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.Quests;
using System.Threading;
using ValleyRain;

namespace MenuProbePlugin;

/// <summary>
/// 菜单通道探针。
///
/// 目标：在原版客户端（不装任何客户端 mod）上验证「服务端写入后能否变成游戏内界面」的
/// 四条候选通道：任务日志（自定义文本）、邮箱（信件 id）、容器（箱子内容）、NPC 对话。
/// 结果由 ValleyClient 的 <c>--dump-state</c> 打印，命令：
/// <code>
/// menuprobe quest [玩家]      // 写入自定义 Quest（标题/描述/目标文本）
/// menuprobe mail [玩家]       // 往邮箱塞一个自定义信件 id
/// menuprobe chest [玩家]      // 在玩家旁边放一个装了 3 件物品的箱子并 Resync
/// menuprobe dialogue [玩家]   // 给附近 NPC 设置一段临时对话
/// menuprobe dump [玩家]       // 打印服务端看到的玩家状态
/// </code>
/// </summary>
public sealed class MenuProbePlugin : IValleyPlugin
{
    private IPluginContext _context = null!;
    private int _counter;

    public string Name => "MenuProbePlugin";
    public string Version => "1.0.0";
    public string Author => "ValleyRain";

    public void Initialize(IPluginContext context)
    {
        _context = context;
        context.RegisterCommand(
            "menuprobe",
            "menuprobe <quest|mail|chest|dialogue|dump> [玩家]",
            "菜单通道探针：验证服务端写入的任务/邮箱/容器/对话能否到达原版客户端。",
            Handle,
            CommandPermission.Operator);

        context.RegisterCommand(
            "chestmenu",
            "chestmenu [玩家] | chestmenu status | chestmenu pages [玩家] | chestmenu multi [玩家]",
            "箱子选择菜单示例：拿取即选择；pages 分页、multi 多选+确认。",
            HandleChestMenu,
            CommandPermission.Operator);

        context.RegisterCommand(
            "permprobe",
            "permprobe",
            "权限模型自检：三态默认、子节点继承、通配符与 * 授权。",
            HandlePermProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "eventprobe",
            "eventprobe",
            "事件系统自检：监听过滤、一次性监听与过滤器异常隔离。",
            HandleEventProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "configprobe",
            "configprobe",
            "配置自检：缺失键回填默认值并写回。",
            HandleConfigProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "syncprobe",
            "syncprobe [玩家]",
            "同步能力探针：服务端改金钱/时间、发物品、改体力/生命，验证原版客户端是否可见。",
            HandleSyncProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "npcprobe",
            "npcprobe [玩家]",
            "NPC 同步探针：把玩家传送到 Town 并移动一名 NPC，验证原版客户端是否看到位置变化。",
            HandleNpcProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "monsterprobe",
            "monsterprobe [玩家] [怪物类型]",
            "怪物同步探针：在玩家旁边生成一只怪物并冻结，验证原版客户端是否看到。",
            HandleMonsterProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "orderprobe",
            "orderprobe [订单id]",
            "特殊订单同步探针：启动一个特殊订单，验证原版客户端是否收到。",
            HandleOrderProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "shopprobe",
            "shopprobe [商店id]",
            "商店同步探针：打印服务端生成的商店库存（默认 SeedShop），与原版客户端 --open-shop 对比。",
            HandleShopProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "animalprobe",
            "animalprobe [动物类型]",
            "动物同步探针：在农场建鸡舍并放入一只动物，验证原版客户端是否看到。",
            HandleAnimalProbe,
            CommandPermission.Operator);

        context.RegisterCommand(
            "quotaprobe",
            "quotaprobe",
            "资源配额自检：忙等并分配内存，用来验证 CPU/分配量告警与熔断。",
            HandleQuotaProbe,
            CommandPermission.Operator);

        context.Tests.Register("permission-attach", test =>
        {
            using var handle = context.PermissionService.Attach("SelfTestPlayer", "selftest.node", TimeSpan.FromSeconds(30));
            test.Assert(context.PermissionService.Has("SelfTestPlayer", "selftest.node"), "临时授权应立即生效");
            handle.Dispose();
            test.Assert(!context.PermissionService.Has("SelfTestPlayer", "selftest.node"), "Dispose 后应失效");
        });

        context.Tests.Register("event-filter", test =>
        {
            int hits = 0;
            using (context.Events.Subscribe<ProbePing>(_ => hits++, args => args.Value == "ok"))
            {
                context.Events.Publish(new ProbePing { Value = "no" });
                context.Events.Publish(new ProbePing { Value = "ok" });
            }
            test.AssertEqual(1, hits, "过滤后命中次数");
        });

        context.Tests.Register("text-wrap", test =>
        {
            IReadOnlyList<string> lines = context.Text.Wrap(
                "这是一段用于验证换行的中文文本，夹杂 English words 和数字 1234567890。", 10, 6);
            test.Assert(lines.Count > 0, "应产生至少一行");
            foreach (string line in lines)
                test.Assert(context.Text.Measure(line) <= 12, $"行宽 {context.Text.Measure(line)} 应 <= 12");
            test.AssertEqual(4, context.Text.Measure("中文"), "中文按双宽计算");
        });

        context.Tests.Register("text-layout", test =>
        {
            IReadOnlyList<string> header = context.Text.Header("标题", "副标题", 20);
            test.Assert(header.Count == 2 && header[0].Contains("标题"), "标题与副标题");

            IReadOnlyList<string> bullets = context.Text.Bullets(new[] { "木材 x20", "石头 x20" }, 12, 5);
            test.AssertEqual(2, bullets.Count, "列表行数");
            foreach (string line in bullets)
                test.Assert(context.Text.Measure(line) <= 14, "列表行宽");

            IReadOnlyList<string> keyValues = context.Text.KeyValues(
                new[]
                {
                    new KeyValuePair<string, string>("金币", "12345"),
                    new KeyValuePair<string, string>("在线", "3 人")
                }, 16);
            test.AssertEqual(2, keyValues.Count, "键值行数");
            test.Assert(context.Text.Tone(PluginTextTone.Error, "坏了").StartsWith("✗"), "错误前缀");
        });

        context.Tests.Register("intentional-failure", test =>
        {
            test.Info("这个用例故意失败，用来验证失败会被记录");
            test.Assert(false, "演示失败");
        });
    }

    public void Shutdown()
    {
    }

    private void Handle(PluginCommandContext ctx)
    {
        string action = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim().ToLowerInvariant() : "";
        string target = ctx.Arguments.Length > 1 ? ctx.Arguments[1].Trim() : "";
        List<Farmer> farmers = ResolveTargets(target, out string? error);
        if (error != null)
        {
            ctx.ReplyError(error);
            return;
        }

        switch (action)
        {
            case "quest":
                ctx.Reply(Wrap(farmers, AddQuest));
                break;
            case "mail":
                ctx.Reply(Wrap(farmers, AddMail));
                break;
            case "chest":
                ctx.Reply(Wrap(farmers, AddChest));
                break;
            case "dialogue":
                ctx.Reply(Wrap(farmers, SetDialogue));
                break;
            case "dump":
                Dump(ctx, farmers);
                break;
            default:
                ctx.Reply("用法：menuprobe <quest|mail|chest|dialogue|dump> [玩家]");
                break;
        }
    }

    private sealed class ProbePermissionProvider : IExternalPermissionProvider
    {
        public string Name => "MenuProbePlugin.External";
        public int Priority => 10;

        public bool? Check(string pluginName, string player, string node) =>
            string.Equals(player, "ExternalTester", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(node, "probe.external", StringComparison.OrdinalIgnoreCase)
                ? true
                : null;
    }

    private sealed class ProbePing
    {
        public string Value { get; init; } = "";
    }

    private sealed class ProbeConfig
    {
        public int Number { get; set; } = 7;
        public string Text { get; set; } = "default";
        public ProbeNested Nested { get; set; } = new();
    }

    private sealed class ProbeNested
    {
        public bool Flag { get; set; } = true;
    }

    private void HandleConfigProbe(PluginCommandContext ctx)
    {
        const string fileName = "config.backfill.json";
        string path = Path.Combine(_context.PluginDirectory, fileName);
        Directory.CreateDirectory(_context.PluginDirectory);
        File.WriteAllText(path, "{\n  // 保留这条注释\n  \"Number\": 42,\n}");

        ProbeConfig config = _context.GetConfig<ProbeConfig>(fileName);
        string text = File.ReadAllText(path);

        bool valuesOk = config.Number == 42 && config.Text == "default" && config.Nested.Flag;
        bool persisted = text.Contains("\"Text\"") && text.Contains("\"Flag\"");
        bool commentsKept = text.Contains("// 保留这条注释");
        ctx.Reply($"CONFIGPROBE {(valuesOk ? "PASS" : "FAIL")} values");
        ctx.Reply($"CONFIGPROBE {(persisted ? "PASS" : "FAIL")} persisted");
        ctx.Reply($"CONFIGPROBE {(commentsKept ? "PASS" : "FAIL")} comments");
        ctx.Reply($"CONFIGPROBE SUMMARY pass={(valuesOk ? 1 : 0) + (persisted ? 1 : 0) + (commentsKept ? 1 : 0)} " +
                  $"fail={(valuesOk ? 0 : 1) + (persisted ? 0 : 1) + (commentsKept ? 0 : 1)}");
    }

    private void HandleSyncProbe(PluginCommandContext ctx)
    {
        string target = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim() : "";
        List<Farmer> farmers = ResolveTargets(target, out string? error);
        if (error != null)
        {
            ctx.ReplyError(error);
            return;
        }

        _context.Game.Money += 1000;
        _context.Game.TimeOfDay = 1230;
        _context.Game.Weather = "rain";

        foreach (Farmer farmer in farmers)
        {
            _context.Game.GiveItem(farmer.Name, "(O)388", 5);
            farmer.Stamina = 42;
            farmer.health = 42;

            Item? drop = ItemRegistry.Create("(O)390", 5, 0, true);
            if (drop != null && farmer.currentLocation != null)
                Game1.createItemDebris(drop, farmer.Position, -1, farmer.currentLocation);
        }

        ctx.Reply($"SYNCPROBE applied to {string.Join(", ", farmers.Select(farmer => farmer.Name))}");
    }

    private void HandleNpcProbe(PluginCommandContext ctx)
    {
        string target = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim() : "";
        List<Farmer> farmers = ResolveTargets(target, out string? error);
        if (error != null)
        {
            ctx.ReplyError(error);
            return;
        }

        foreach (Farmer farmer in farmers)
        {
            GameLocation? location = farmer.currentLocation ?? Game1.currentLocation;
            if (location == null)
            {
                ctx.Reply($"{farmer.Name}: 玩家不在任何地点。");
                continue;
            }

            NPC? npc = location.characters.OfType<NPC>().FirstOrDefault();
            string source = location.NameOrUniqueName;
            if (npc == null)
            {
                // No villager in this location yet: move the first loaded one here so the client
                // can receive it through the location resync.
                foreach (GameLocation candidate in Game1.locations)
                {
                    NPC? found = candidate.characters.OfType<NPC>().FirstOrDefault();
                    if (found == null)
                        continue;

                    candidate.characters.Remove(found);
                    location.characters.Add(found);
                    found.currentLocation = location;
                    npc = found;
                    source = candidate.NameOrUniqueName;
                    break;
                }
            }

            if (npc == null)
            {
                ctx.Reply($"{farmer.Name}: 没有任何已加载的 NPC。");
                continue;
            }

            int oldX = npc.TilePoint.X;
            int oldY = npc.TilePoint.Y;
            int newX = farmer.TilePoint.X + 2;
            int newY = farmer.TilePoint.Y;

            // Direct move keeps this probe compatible with both the current API surface and
            // older server builds; the public INpcService.Teleport wraps the same steps.
            npc.Halt();
            if (npc.currentLocation != null && !ReferenceEquals(npc.currentLocation, location))
                npc.currentLocation.characters.Remove(npc);
            if (!location.characters.Contains(npc))
                location.characters.Add(npc);
            npc.currentLocation = location;
            npc.Position = new Microsoft.Xna.Framework.Vector2(newX * 64f, newY * 64f);
            npc.ignoreScheduleToday = true;
            npc.Speed = 0;
            _context.World.Resync();

            ctx.Reply($"{farmer.Name}: NPCPROBE {npc.Name} from={source} ({oldX},{oldY}) -> ({newX},{newY})");
        }
    }

    private void HandleMonsterProbe(PluginCommandContext ctx)
    {
        string target = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim() : "";
        string type = ctx.Arguments.Length > 1 && !string.IsNullOrWhiteSpace(ctx.Arguments[1])
            ? ctx.Arguments[1].Trim()
            : "GreenSlime";

        List<Farmer> farmers = ResolveTargets(target, out string? error);
        if (error != null)
        {
            ctx.ReplyError(error);
            return;
        }

        foreach (Farmer farmer in farmers)
        {
            GameLocation? location = farmer.currentLocation ?? Game1.currentLocation;
            if (location == null)
            {
                ctx.Reply($"{farmer.Name}: 玩家不在任何地点。");
                continue;
            }

            int x = farmer.TilePoint.X + 2;
            int y = farmer.TilePoint.Y;
            string? spawnError = _context.Monsters.Spawn(location.NameOrUniqueName, x, y, type);
            if (spawnError != null)
            {
                ctx.Reply($"{farmer.Name}: MONSTERPROBE FAIL {spawnError}");
                continue;
            }

            NPC? spawned = location.characters
                .OfType<NPC>()
                .FirstOrDefault(npc => npc.IsMonster && npc.TilePoint.X == x && npc.TilePoint.Y == y);
            if (spawned != null)
            {
                spawned.Halt();
                spawned.Speed = 0;
            }

            _context.World.Resync();
            ctx.Reply($"{farmer.Name}: MONSTERPROBE {type} at {location.NameOrUniqueName} ({x},{y}) " +
                      $"frozen={(spawned != null)} count={_context.Monsters.Count(location.NameOrUniqueName)}");
        }
    }

    private void HandleOrderProbe(PluginCommandContext ctx)
    {
        string id = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim() : "";
        if (id.Length == 0)
            id = _context.SpecialOrders.Available.FirstOrDefault()?.Key ?? "";
        if (id.Length == 0)
            id = _context.Data.SpecialOrders.Keys.FirstOrDefault() ?? "";
        if (id.Length == 0)
        {
            ctx.Reply("ORDERPROBE FAIL 没有可用的特殊订单 id。");
            return;
        }

        string? error = _context.SpecialOrders.Start(id);
        if (error != null)
        {
            ctx.Reply($"ORDERPROBE FAIL {id}: {error}");
            return;
        }

        IReadOnlyList<SpecialOrderInfo> active = _context.SpecialOrders.Active;
        ctx.Reply($"ORDERPROBE started {id} active={active.Count} " +
                  $"keys={string.Join(", ", active.Select(order => order.Key))}");
    }

    private void HandleShopProbe(PluginCommandContext ctx)
    {
        string shopId = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim() : "";
        if (shopId.Length == 0)
            shopId = "SeedShop";

        try
        {
            var stock = StardewValley.Internal.ShopBuilder.GetShopStock(shopId);
            ctx.Reply($"SHOPPROBE stock {shopId} count={stock.Count} " +
                      string.Join(", ", stock.Take(8)
                          .Select(entry => $"{entry.Key.QualifiedItemId}={entry.Value.Price}")));
        }
        catch (Exception ex)
        {
            ctx.Reply($"SHOPPROBE stock {shopId} FAIL {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void HandleAnimalProbe(PluginCommandContext ctx)
    {
        string type = ctx.Arguments.Length > 0 && !string.IsNullOrWhiteSpace(ctx.Arguments[0])
            ? ctx.Arguments[0].Trim()
            : "White Chicken";

        Farm farm = Game1.getFarm();
        StardewValley.Buildings.Building? coop = null;
        foreach (StardewValley.Buildings.Building building in farm.buildings)
        {
            try
            {
                if (building?.GetIndoors() is AnimalHouse)
                {
                    coop = building;
                    break;
                }
            }
            catch
            {
                // Ignore buildings without a loaded interior.
            }
        }

        if (coop == null)
        {
            for (int offset = 0; offset < 6 && coop == null; offset++)
            {
                var candidate = new StardewValley.Buildings.Building(
                    "Coop", new Microsoft.Xna.Framework.Vector2(24 + offset * 7, 14));
                farm.buildings.Add(candidate);
                try { candidate.load(); } catch { }
                if (candidate.GetIndoors() is AnimalHouse)
                {
                    coop = candidate;
                    ctx.Reply($"ANIMALPROBE built Coop at ({candidate.tileX.Value},{candidate.tileY.Value})");
                }
                else
                {
                    farm.buildings.Remove(candidate);
                }
            }
        }

        if (coop?.GetIndoors() is not AnimalHouse house)
        {
            ctx.Reply("ANIMALPROBE FAIL 无法创建或找不到鸡舍。");
            return;
        }

        string? error = _context.Farm.AddAnimal(
            farm.NameOrUniqueName, coop.tileX.Value, coop.tileY.Value, type, "ProbeChicken");

        // 同一 net 集合（location.animals）在普通地点上的同步：把一只鸡直接放到农场，
        // 客户端站在农场就能 dump 到；动物舍内部需要客户端进入该地点才会收到。
        var farmAnimal = new FarmAnimal(type, DateTime.UtcNow.Ticks, Game1.player?.UniqueMultiplayerID ?? 0L)
        {
            Name = "FarmChicken"
        };
        farmAnimal.currentLocation = farm;
        farmAnimal.Position = new Microsoft.Xna.Framework.Vector2(12 * 64f, 9 * 64f);
        farm.animals[farmAnimal.myID.Value] = farmAnimal;

        _context.World.Resync();
        ctx.Reply(error == null
            ? $"ANIMALPROBE added {type} interior={house.NameOrUniqueName} " +
              $"animals={house.animals.Count()} list={string.Join(", ", house.animals.Values.Select(a => a.Name))}"
            : $"ANIMALPROBE FAIL {error}");
        ctx.Reply($"ANIMALPROBE farm animals={farm.animals.Count()} " +
                  $"list={string.Join(", ", farm.animals.Values.Select(a => $"{a.Name}@{a.TilePoint.X},{a.TilePoint.Y}"))}");
    }

    private void HandleQuotaProbe(PluginCommandContext ctx)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var chunks = new List<byte[]>();
        while (watch.ElapsedMilliseconds < 150)
        {
            chunks.Add(new byte[256 * 1024]);
            if (chunks.Count > 40)
                chunks.Clear();
        }

        long bytes = chunks.Sum(chunk => (long)chunk.Length);
        ctx.Reply($"QUOTAPROBE burned={watch.ElapsedMilliseconds}ms allocated={bytes / 1024 / 1024}MB chunks={chunks.Count}");
        GC.KeepAlive(chunks);
    }

    private void HandleEventProbe(PluginCommandContext ctx)
    {
        int filtered = 0;
        using (_context.Events.Subscribe<ProbePing>(_ => filtered++, args => args.Value == "allow"))
        {
            _context.Events.Publish(new ProbePing { Value = "deny" });
            _context.Events.Publish(new ProbePing { Value = "allow" });
        }

        int onceHits = 0;
        using (_context.Events.SubscribeOnce<ProbePing>(_ => onceHits++, args => args.Value == "second"))
        {
            _context.Events.Publish(new ProbePing { Value = "first" });
            _context.Events.Publish(new ProbePing { Value = "second" });
            _context.Events.Publish(new ProbePing { Value = "third" });
        }

        int safeHits = 0;
        using (_context.Events.Subscribe<ProbePing>(
                   _ => safeHits++,
                   _ => throw new InvalidOperationException("probe filter")))
        {
            _context.Events.Publish(new ProbePing { Value = "boom" });
        }

        int commandThread = Environment.CurrentManagedThreadId;
        int asyncHits = 0;
        int asyncThread = 0;
        int syncOnlyHits = 0;
        using (_context.Events.SubscribeAsync<ProbePing>(_ =>
               {
                   asyncHits++;
                   asyncThread = Environment.CurrentManagedThreadId;
               }))
        using (_context.Events.Subscribe<ProbePing>(_ => syncOnlyHits++))
        {
            _context.Events.PublishAsync(new ProbePing { Value = "async" }).GetAwaiter().GetResult();
            _context.Events.Publish(new ProbePing { Value = "sync" });
        }

        var results = new List<(string Name, bool Ok, string Detail)>
        {
            ("filter-match", filtered == 1, $"hits={filtered}"),
            ("once-filter", onceHits == 1, $"once={onceHits}"),
            ("filter-exception", safeHits == 0, $"hits={safeHits}"),
            ("async-dispatch", asyncHits == 1 && asyncThread != commandThread, $"hits={asyncHits} thread={asyncThread}/{commandThread}"),
            ("async-isolation", syncOnlyHits == 1, $"sync={syncOnlyHits}")
        };

        foreach ((string name, bool ok, string detail) in results)
            ctx.Reply($"EVENTPROBE {(ok ? "PASS" : "FAIL")} {name} [{detail}]");

        ctx.Reply($"EVENTPROBE SUMMARY pass={results.Count(result => result.Ok)} fail={results.Count(result => !result.Ok)}");
    }

    private void HandlePermProbe(PluginCommandContext ctx)
    {
        IPermissionService permissions = _context.PermissionService;
        permissions.Register("probe.open", "默认允许", PermissionDefault.True);
        permissions.Register("probe.root", "仅 OP", PermissionDefault.Operator);
        permissions.Register("probe.deny", "默认拒绝", PermissionDefault.False);
        permissions.Register("probe.nonop", "非 OP 允许", PermissionDefault.NotOperator);

        const string tester = "ProbeTester";
        const string wildcard = "WildcardTester";
        const string root = "RootTester";
        const string groupTester = "GroupTester";
        const string childTester = "ChildTester";

        permissions.Grant(tester, "probe.deny");
        permissions.Grant(wildcard, "probe.*");
        permissions.Grant(root, "*");
        permissions.CreateGroup("probe_group", "probe group");
        permissions.GroupGrant("probe_group", "probe.groupnode");
        permissions.AddToGroup(groupTester, "probe_group");
        permissions.CreateGroup("probe_child", "inherits probe_group");
        permissions.GroupInherit("probe_child", "probe_group");
        permissions.AddToGroup(childTester, "probe_child");

        IDisposable tempHandle = permissions.Attach(tester, "probe.temp", TimeSpan.FromSeconds(30));
        bool tempActive = permissions.Has(tester, "probe.temp");
        tempHandle.Dispose();
        bool tempRevoked = !permissions.Has(tester, "probe.temp");

        IDisposable expiring = permissions.Attach(tester, "probe.temp2", TimeSpan.FromSeconds(1));
        Thread.Sleep(1300);
        bool tempExpired = !permissions.Has(tester, "probe.temp2");
        expiring.Dispose();

        var provider = new ProbePermissionProvider();
        bool providerRegistered = permissions.RegisterProvider(provider);
        bool externalAllowed = permissions.Has("ExternalTester", "probe.external");
        permissions.UnregisterProvider(provider.Name);
        bool externalRemoved = !permissions.Has("ExternalTester", "probe.external");

        var results = new List<(string Name, bool Ok, string Detail)>
        {
            ("default-true", permissions.Has(tester, "probe.open"), "probe.open"),
            ("default-op-denied", !permissions.Has(tester, "probe.root"), "probe.root"),
            ("default-false", !permissions.Has(tester, "probe.deny.child"), "probe.deny.child"),
            ("default-notop", permissions.Has(tester, "probe.nonop"), "probe.nonop"),
            ("child-inherits-parent", permissions.Has(tester, "probe.open.child"), "probe.open.child"),
            ("explicit-grant", permissions.Has(tester, "probe.deny"), "probe.deny"),
            ("wildcard-subtree", permissions.Has(wildcard, "probe.deny"), "probe.deny"),
            ("wildcard-root", permissions.Has(root, "unknown.node"), "unknown.node"),
            ("unregistered-denied", !permissions.Has(tester, "other.node"), "other.node"),
            ("revoke", permissions.Revoke(tester, "probe.deny") && !permissions.Has(tester, "probe.deny"), "revoke"),
            ("group-grant", permissions.Has(groupTester, "probe.groupnode"), "probe.groupnode"),
            ("group-inherit", permissions.Has(childTester, "probe.groupnode"), "probe_child -> probe_group"),
            ("group-list", permissions.GroupsOf(childTester).Contains("probe_child"), "GroupsOf"),
            ("group-remove", permissions.RemoveFromGroup(childTester, "probe_child") &&
                             !permissions.Has(childTester, "probe.groupnode"), "RemoveFromGroup"),
            ("group-revoke", permissions.GroupRevoke("probe_group", "probe.groupnode") &&
                             !permissions.Has(groupTester, "probe.groupnode"), "GroupRevoke"),
            ("temp-active", tempActive, "Attach"),
            ("temp-dispose", tempRevoked, "Dispose"),
            ("temp-expired", tempExpired, "expiry"),
            ("external-provider", providerRegistered && externalAllowed, "RegisterProvider"),
            ("external-unregister", externalRemoved, "UnregisterProvider")
        };

        foreach ((string name, bool ok, string detail) in results)
        {
            ctx.Reply($"PERMPROBE {(ok ? "PASS" : "FAIL")} {name} [{detail}]");
        }

        ctx.Reply($"PERMPROBE SUMMARY pass={results.Count(result => result.Ok)} fail={results.Count(result => !result.Ok)}");
    }

    private void HandleChestMenu(PluginCommandContext ctx)
    {
        string argument = ctx.Arguments.Length > 0 ? ctx.Arguments[0].Trim() : "";
        if (string.Equals(argument, "status", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<string> active = _context.Menus.ActivePlayers;
            ctx.Reply($"active={active.Count}" + (active.Count == 0 ? "" : $"（{string.Join(", ", active)}）"));
            return;
        }

        bool paged = string.Equals(argument, "pages", StringComparison.OrdinalIgnoreCase);
        bool multi = string.Equals(argument, "multi", StringComparison.OrdinalIgnoreCase);
        string target = paged || multi
            ? (ctx.Arguments.Length > 1 ? ctx.Arguments[1].Trim() : "")
            : argument;

        List<Farmer> farmers = ResolveTargets(target, out string? error);
        if (error != null)
        {
            ctx.ReplyError(error);
            return;
        }
        if (farmers.Count == 0)
        {
            ctx.ReplyError("没有在线玩家。");
            return;
        }

        foreach (Farmer farmer in farmers)
        {
            List<ChestMenuOption> options = paged || multi
                ? new List<ChestMenuOption>
                {
                    new() { Key = "wood", Label = "木材 x20", ItemId = "(O)388", Count = 20 },
                    new() { Key = "stone", Label = "石头 x20", ItemId = "(O)390", Count = 20 },
                    new() { Key = "fiber", Label = "纤维 x20", ItemId = "(O)771", Count = 20 },
                    new() { Key = "coal", Label = "煤炭 x10", ItemId = "(O)382", Count = 10 },
                    new() { Key = "sap", Label = "树液 x10", ItemId = "(O)92", Count = 10 },
                    new() { Key = "clay", Label = "黏土 x10", ItemId = "(O)330", Count = 10 }
                }
                : new List<ChestMenuOption>
                {
                    new() { Key = "wood", Label = "木材 x20", ItemId = "(O)388", Count = 20 },
                    new() { Key = "stone", Label = "石头 x20", ItemId = "(O)390", Count = 20 },
                    new() { Key = "fiber", Label = "纤维 x20", ItemId = "(O)771", Count = 20 }
                };

            string? showError;
            if (paged)
            {
                showError = _context.Menus.ShowPaged(
                    farmer.Name,
                    "分页奖励",
                    options,
                    OnChestSelected,
                    new ChestMenuLayout { PageSize = 2 },
                    timeoutSeconds: 90);
            }
            else if (multi)
            {
                showError = _context.Menus.ShowPaged(
                    farmer.Name,
                    "多选奖励",
                    options,
                    OnChestSelected,
                    new ChestMenuLayout { MultiSelect = true, PageSize = 2 },
                    timeoutSeconds: 90);
            }
            else
            {
                showError = _context.Menus.Show(farmer.Name, "每日奖励", options, OnChestSelected);
            }

            ctx.Reply(showError == null
                ? $"{farmer.Name}: 已放置箱子菜单（{(paged ? "分页" : multi ? "多选" : "单选")}）。"
                : $"{farmer.Name}: {showError}");
        }
    }

    private void OnChestSelected(ChestMenuResult result)
    {
        if (result.Options.Count > 0)
        {
            string keys = string.Join("、", result.Options.Select(option => option.Key));
            string suffix = result.Confirmed ? "，已确认" : result.TimedOut ? "，已超时" : "";
            _context.Logger.Info($"奖励菜单：{result.Player} 选择了 {keys}（{result.Options.Count} 项）{suffix}。");
        }
        else if (result.TimedOut)
        {
            _context.Logger.Info($"奖励菜单：{result.Player} 超时未选择。");
        }
        else
        {
            _context.Logger.Info($"奖励菜单：{result.Player} 取消（{result.Error ?? "未知原因"}）。");
        }

        IPlayer? player = _context.Players.Find(result.Player);
        if (player == null)
            return;

        if (result.Options.Count > 0)
        {
            string labels = string.Join("、", result.Options.Select(option => option.Label));
            player.Message(result.TimedOut ? $"奖励菜单已超时，你已选：{labels}" : $"你选择了：{labels}");
        }
        else if (result.TimedOut)
        {
            player.Message("奖励菜单已超时，下次再用 chestmenu 领取。");
        }
    }

    private static string Wrap(List<Farmer> farmers, Func<Farmer, string> action)
    {
        var lines = new List<string>();
        foreach (Farmer farmer in farmers)
        {
            try
            {
                lines.Add(action(farmer));
            }
            catch (Exception ex)
            {
                lines.Add($"{farmer.Name}: 失败 {ex.GetType().Name}: {ex.Message}");
            }
        }

        return lines.Count == 0 ? "没有在线玩家。" : string.Join("\n", lines);
    }

    private string AddQuest(Farmer farmer)
    {
        _counter++;
        var quest = new Quest
        {
            questTitle = "菜单探针任务",
            questDescription = "这段文字由 ValleyRain 插件在服务端写入。若客户端任务日志能看到，说明任务通道可用。",
            currentObjective = "检查任务日志是否出现这段文本"
        };
        quest.id.Value = $"menuprobe_{_counter}";
        quest.questType.Value = 1;
        quest.accepted.Value = true;
        quest.showNew.Value = true;
        quest.canBeCancelled.Value = true;

        farmer.questLog.Add(quest);
        return $"{farmer.Name}: 已写入任务 {quest.id.Value}（共 {farmer.questLog.Count} 条）";
    }

    private static string AddMail(Farmer farmer)
    {
        string id = "menuprobe_custom_letter";
        if (!farmer.mailbox.Contains(id))
            farmer.mailbox.Add(id);
        return $"{farmer.Name}: 邮箱现有 {string.Join(", ", farmer.mailbox)}";
    }

    private string AddChest(Farmer farmer)
    {
        GameLocation? location = farmer.currentLocation ?? Game1.currentLocation;
        if (location == null)
            return $"{farmer.Name}: 没有当前地点";

        if (ItemRegistry.Create("(BC)130") is not Chest chest)
            return $"{farmer.Name}: 无法创建箱子对象";

        int px = (int)farmer.TilePoint.X;
        int py = (int)farmer.TilePoint.Y;
        (int X, int Y)[] candidates = { (px + 1, py), (px, py + 1), (px - 1, py), (px, py - 1) };
        (int X, int Y) tile = candidates.FirstOrDefault(c => !location.objects.ContainsKey(new Microsoft.Xna.Framework.Vector2(c.X, c.Y)));
        if (location.objects.ContainsKey(new Microsoft.Xna.Framework.Vector2(tile.X, tile.Y)))
            return $"{farmer.Name}: 旁边没有空位";

        chest.TileLocation = new Microsoft.Xna.Framework.Vector2(tile.X, tile.Y);
        chest.Items.Add(ItemRegistry.Create("(O)388", 5));
        chest.Items.Add(ItemRegistry.Create("(O)390", 5));
        chest.Items.Add(ItemRegistry.Create("(O)392", 5));
        location.objects[chest.TileLocation] = chest;
        _context.World.Resync();
        return $"{farmer.Name}: 已在 {location.NameOrUniqueName} ({tile.X},{tile.Y}) 放置箱子，内含 3 组物品";
    }

    private static string SetDialogue(Farmer farmer)
    {
        GameLocation? location = farmer.currentLocation;
        NPC? npc = location?.characters.OfType<NPC>().FirstOrDefault();
        if (npc == null)
            return $"{farmer.Name}: 当前地点没有 NPC";

        npc.CurrentDialogue.Clear();
        npc.CurrentDialogue.Push(new Dialogue(npc, "menuprobe", "服务端对话探针：如果你看到这句话，说明对话通道可用。"));
        return $"{farmer.Name}: 已给 {npc.Name} 设置临时对话";
    }

    private static void Dump(PluginCommandContext ctx, List<Farmer> farmers)
    {
        if (farmers.Count == 0)
        {
            ctx.Reply("没有在线玩家。");
            return;
        }

        foreach (Farmer farmer in farmers)
        {
            ctx.Reply($"[{farmer.Name}] 任务 {farmer.questLog.Count} 条：");
            foreach (Quest quest in farmer.questLog)
            {
                ctx.Reply($"  id={quest.id.Value} type={quest.questType.Value} " +
                          $"title='{quest.questTitle}' desc='{quest.questDescription}' obj='{quest.currentObjective}'");
            }

            ctx.Reply($"[{farmer.Name}] 邮箱：{string.Join(", ", farmer.mailbox)}");

            GameLocation? location = farmer.currentLocation;
            if (location != null)
            {
                foreach (Chest chest in location.objects.Values.OfType<Chest>().Take(4))
                {
                    string items = string.Join(", ", chest.Items.Select(item => $"{item?.QualifiedItemId}x{item?.Stack}"));
                    ctx.Reply($"  chest {location.NameOrUniqueName} ({chest.TileLocation.X},{chest.TileLocation.Y})：{items}");
                }
            }
        }
    }

    private static List<Farmer> ResolveTargets(string target, out string? error)
    {
        error = null;
        List<Farmer> all = Game1.getAllFarmers().ToList();
        if (string.IsNullOrWhiteSpace(target))
            return all;

        Farmer? match = all.FirstOrDefault(farmer =>
            string.Equals(farmer.Name, target, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            error = $"找不到在线玩家 '{target}'。在线：{string.Join(", ", all.Select(f => f.Name))}";
            return new List<Farmer>();
        }

        return new List<Farmer> { match };
    }
}
