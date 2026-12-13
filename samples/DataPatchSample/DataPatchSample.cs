using StardewValley.GameData.Objects;
using StardewValley.GameData.Shops;
using ValleyRain;

namespace DataPatchSample;

/// <summary>Demonstrates the startup data patch hook and the read-only data services.</summary>
public sealed class DataPatchSamplePlugin : IValleyPlugin, IPluginDataPatcher
{
    private static int _patchedWoodPrice;
    private static long _tickCount;
    private static int _customEventCount;

    private sealed class ProbeEvent
    {
        public string Value { get; set; } = "";
    }

    private sealed class ProbeConfig
    {
        public string Value { get; set; } = "";
        public int Number { get; set; }
    }

    private sealed class ProbeRecord
    {
        public string When { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public string Name => "DataPatchSample";
    public string Version => "1.0.0";
    public string Author => "ValleyRain";

    public void PatchData(IPluginDataPatchContext context)
    {
        if (context.Data.Objects.TryGetValue("388", out var wood) && wood != null)
        {
            wood.Price = 777;
            wood.Category = 12345;
            _patchedWoodPrice = wood.Price;

            // 索引器赋值 = 新增条目（不是只改已有条目）。
            context.Data.Objects["ValleyRainProbeItem"] = new ObjectData
            {
                Name = "ValleyRainProbeItem",
                DisplayName = "ValleyRain 探测物品",
                Description = "由启动期数据补丁新增的测试物品。",
                Type = wood.Type,
                Category = -999,
                Price = 10,
                Texture = wood.Texture,
                SpriteIndex = wood.SpriteIndex
            };
        }

        context.Data.Shops["DataPatchSampleShop"] = new ShopData
        {
            Currency = 0,
            Owners = new List<ShopOwnerData>(),
            Items = new List<ShopItemData>(),
            CustomFields = new Dictionary<string, string>
            {
                ["Source"] = "DataPatchSample"
            }
        };

        context.Logger.Info(
            $"数据补丁已应用：Objects={context.Data.Objects.Count}，Shops={context.Data.Shops.Count}，Wood.Price={_patchedWoodPrice}。");
    }

    public void Initialize(IPluginContext context)
    {
        context.Events.SaveLoaded += args =>
            context.Logger.Info($"SaveLoaded 事件：{args.WorldFolder} / {args.FarmName}");

        context.Advanced.Hooks.OnTick(_ => _tickCount++, 1, EventPriority.Low);
        context.Events.SubscribeOnce<ProbeEvent>(_ => _customEventCount++);

        context.RegisterCommand(
            "datapatch",
            "datapatch",
            "显示启动期数据补丁的结果。",
            ctx =>
            {
                int price = context.Items.Describe("388")?.Price ?? -1;
                string name = context.Items.Describe("388")?.Name ?? "";
                int itemCategory = context.Items.Describe("388")?.Category ?? -1;
                int dataPrice = context.Data.Objects.TryGetValue("388", out var wood) ? wood.Price : -1;
                int dataCategory = context.Data.Objects.TryGetValue("388", out var wood2) ? wood2.Category : -1;
                ShopInfo? shop = context.Shops.Get("DataPatchSampleShop");
                ctx.Reply(
                    $"Wood item='{name}' price={price} dataPrice={dataPrice} category={itemCategory} dataCategory={dataCategory}；" +
                    $"shop={(shop != null ? "已注册" : "缺失")}；" +
                    $"对象={context.Data.Objects.Count}，商店={context.Shops.Count}，NPC={context.Data.Characters.Count}，作物={context.Data.Crops.Count}");
            },
            CommandPermission.Player);

        context.RegisterCommand(
            "v5probe",
            "v5probe [monster]",
            "自检 v5 新服务：ModData / SaveData / Monsters / Shops / SpecialOrders / ModRegistry。",
            ctx =>
            {
                if (ctx.ArgumentsText.Contains("fault", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("DataPatchSample fault probe");

                var lines = new List<string>
                {
                    $"Mods={context.ModRegistry.All.Count}",
                    $"Data: objects={context.Data.Objects.Count}, characters={context.Data.Characters.Count}, crops={context.Data.Crops.Count}",
                    $"Shops={context.Shops.Count}, Monsters={context.Monsters.Count()}, ActiveOrders={context.SpecialOrders.Active.Count}",
                    $"NewItem={(context.Items.Describe("ValleyRainProbeItem") != null ? "PASS" : "FAIL")}",
                    $"MonsterTypes={context.Monsters.Types.Count}",
                    $"World: objects={context.World.Objects("Farm").Count}, terrain={context.World.Terrain("Farm").Count}",
                    $"Farm: fruitTrees={context.Farm.FruitTrees("Farm").Count}, animals={context.Farm.Animals().Count}, " +
                    $"buildings={context.Farm.Buildings().Count}, animalHouses={context.Farm.AnimalHouses().Count}",
                    $"Players: all={context.Players.All.Count}, online={context.Players.Online.Count}, " +
                    $"peers={context.Server.Peers.Count}, netOut={context.Server.SentKBps:F1}, netIn={context.Server.ReceivedKBps:F1}KB/s"
                };

                IEntityService entities = context.Advanced.Entities;
                lines.Add($"Entities: total={entities.Count}, players={entities.OfKind(EntityKinds.Player).Count}, " +
                          $"npcs={entities.OfKind(EntityKinds.Npc).Count}, monsters={entities.OfKind(EntityKinds.Monster).Count}, " +
                          $"animals={entities.OfKind(EntityKinds.Animal).Count}");
                lines.Add($"Compat: api={context.Compatibility.ApiVersion} " +
                          $"containers={context.Compatibility.Supports("containers")} " +
                          $"hooks={context.Compatibility.Supports("hooks.tick")}");

                ILocation farm = context.World.Farm;
                int chestX = 30;
                int chestY = 10;
                for (int y = 0; y < 30; y++)
                {
                    bool found = false;
                    for (int x = 0; x < 60; x++)
                    {
                        if (!farm.HasObjectAt(x, y))
                        {
                            chestX = x;
                            chestY = y;
                            found = true;
                            break;
                        }
                    }
                    if (found)
                        break;
                }

                string? placeError = context.Advanced.Containers.CreateChest("Farm", chestX, chestY);
                string? containerSetError = placeError == null
                    ? context.Advanced.Containers.SetItem("Farm", chestX, chestY, 0, "388", 5)
                    : null;
                bool containerOk =
                    placeError == null &&
                    containerSetError == null &&
                    context.Advanced.Containers.Items("Farm", chestX, chestY)
                        .Any(item => item.Slot == 0 && item.ItemId == "388" && item.Stack == 5);
                int containerRemoved = placeError == null
                    ? context.Advanced.Containers.RemoveItem("Farm", chestX, chestY, "388", 2)
                    : 0;
                containerOk &= containerRemoved == 2;
                if (placeError == null)
                    farm.RemoveObject(chestX, chestY);
                lines.Add($"Containers: place={(placeError == null ? "PASS" : "FAIL")} " +
                          $"rw={(containerOk ? "PASS" : "FAIL")} at=({chestX},{chestY}) removed={containerRemoved} {placeError} {containerSetError}");

                var probeConfig = new ProbeConfig { Value = "ok", Number = 7 };
                bool configSaved = context.Advanced.Config.Save("probe", probeConfig);
                ProbeConfig loadedConfig = context.Advanced.Config.Load("probe", new ProbeConfig());
                bool configOk = configSaved &&
                                loadedConfig.Value == "ok" &&
                                loadedConfig.Number == 7;
                context.Advanced.Config.Delete("probe");
                lines.Add($"Config: {(configOk ? "PASS" : "FAIL")}");

                _customEventCount = 0;
                context.Advanced.Hooks.Publish(new ProbeEvent { Value = "publish" });
                lines.Add($"Hooks: ticks={_tickCount} publishOnce={(_customEventCount == 1 ? "PASS" : "FAIL")}");

                IPlayer? player = context.Players.Find("Host") ?? context.Players.All.FirstOrDefault();
                bool modDataOk = false;
                if (player != null)
                {
                    modDataOk = context.ModData.Set(player, "DataPatchSample:probe", "ok") &&
                                context.ModData.Get(player, "DataPatchSample:probe") == "ok";
                }
                lines.Add($"ModData={(modDataOk ? "PASS" : "FAIL")} " +
                          $"spouse={player?.Spouse ?? ""} married={player?.IsMarried} mineDepth={player?.DeepestMineLevel}");

                IWorldStateService worldState = context.WorldState;
                int originalWaivers = worldState.PerfectionWaivers;
                worldState.PerfectionWaivers = originalWaivers + 1;
                bool worldStateWrite = worldState.PerfectionWaivers == originalWaivers + 1;
                worldState.PerfectionWaivers = originalWaivers;
                lines.Add($"WorldState: walnuts={worldState.GoldenWalnuts}/{worldState.GoldenWalnutsFound} " +
                          $"mine={worldState.LowestMineLevel} lostBooks={worldState.LostBooksFound} " +
                          $"raccoons={worldState.TimesFedRaccoons} buriedNuts={worldState.BuriedNutsFound} " +
                          $"parrot={worldState.ParrotPlatformsUnlocked} coconut={worldState.GoldenCoconutCracked} " +
                          $"write={(worldStateWrite ? "PASS" : "FAIL")}");

                int teamBefore = context.Players.TeamMoney;
                context.Players.AdjustTeamMoney(1);
                bool teamAdjust = context.Players.TeamMoney == teamBefore + 1;
                context.Players.AdjustTeamMoney(-1);

                bool individualAdjust = true;
                if (player != null && context.Players.UseSeparateWallets)
                {
                    int moneyBefore = context.Players.GetIndividualMoney(player);
                    individualAdjust =
                        string.IsNullOrEmpty(context.Players.AdjustIndividualMoney(player, 1)) &&
                        context.Players.GetIndividualMoney(player) == moneyBefore + 1;
                    context.Players.AdjustIndividualMoney(player, -1);
                }

                lines.Add($"Wallet: team={context.Players.TeamMoney} totalEarned={context.Players.TotalMoneyEarned} " +
                          $"separate={context.Players.UseSeparateWallets} " +
                          $"hostIndividual={(player != null ? context.Players.GetIndividualMoney(player) : 0)} " +
                          $"adjust={(teamAdjust && individualAdjust ? "PASS" : "FAIL")}");

                if (player != null)
                {
                    var usedSlots = new HashSet<int>(player.InventoryItems.Select(item => item.Slot));
                    int freeSlot = -1;
                    for (int i = 0; i < 36; i++)
                    {
                        if (!usedSlots.Contains(i))
                        {
                            freeSlot = i;
                            break;
                        }
                    }

                    if (freeSlot >= 0)
                    {
                        string? slotError = player.SetInventorySlot(freeSlot, "388", 2);
                        bool slotOk = player.InventoryItems.Any(item =>
                            item.Slot == freeSlot && item.ItemId == "388" && item.Stack == 2);
                        player.ClearInventorySlot(freeSlot);
                        bool slotCleared = !player.InventoryItems.Any(item => item.Slot == freeSlot);
                        lines.Add($"InventorySlot={(string.IsNullOrEmpty(slotError) && slotOk && slotCleared ? "PASS" : "FAIL")} " +
                                  $"slot={freeSlot} {slotError}");
                    }

                    lines.Add($"PlayerNet: ping={player.Ping:F0}ms " +
                              $"address={(string.IsNullOrEmpty(player.Address) ? "-" : player.Address)}");
                }

                AnimalHouseInfo? house = context.Farm.AnimalHouses()
                    .FirstOrDefault(candidate => candidate.AnimalCount < candidate.Capacity);
                bool temporaryHouse = false;
                if (house == null)
                {
                    // 测试世界没有动物舍时临时建一座，验证完立刻拆除。
                    string? buildError = context.Farm.Build("Coop", 5, 5, "Farm", true);
                    house = context.Farm.AnimalHouses()
                        .FirstOrDefault(candidate => candidate.AnimalCount < candidate.Capacity);
                    temporaryHouse = house != null;
                    if (!string.IsNullOrEmpty(buildError))
                        lines.Add($"AddAnimal coop: {buildError}");
                }

                if (house != null)
                {
                    int animalBefore = house.AnimalCount;
                    string? animalError = context.Farm.AddAnimal(
                        house.Location, house.TileX, house.TileY, "White Chicken", "__ValleyRainProbe");
                    AnimalInfo? addedAnimal = context.Farm.Animals()
                        .FirstOrDefault(animal => animal.Name == "__ValleyRainProbe");
                    bool animalAdded = addedAnimal != null;
                    AnimalHouseInfo? houseAfter = context.Farm.AnimalHouses()
                        .FirstOrDefault(candidate => candidate.Location == house.Location &&
                                                     candidate.TileX == house.TileX &&
                                                     candidate.TileY == house.TileY);
                    context.Logger.Info($"AddAnimal debug: house={house.BuildingType}@{house.Location}({house.TileX},{house.TileY}) " +
                                        $"before={animalBefore} after={houseAfter?.AnimalCount} found={animalAdded} err={animalError}");
                    if (addedAnimal != null)
                        context.Farm.SellAnimal(addedAnimal.Id);
                    lines.Add($"AddAnimal={(string.IsNullOrEmpty(animalError) && animalAdded ? "PASS" : "FAIL")} " +
                              $"{house.BuildingType} {animalBefore}->{houseAfter?.AnimalCount ?? animalBefore} {animalError}");
                    if (temporaryHouse)
                        lines.Add($"TemporaryCoop={(context.Farm.DemolishBuilding(house.Location, house.TileX, house.TileY) == null ? "cleaned" : "cleanup FAILED")}");
                }

                lines.Add($"FishPonds={context.Farm.FishPonds().Count}");

                string? npcName = context.Npcs.Names.FirstOrDefault(name => context.Npcs.Find(name) != null);
                if (!string.IsNullOrEmpty(npcName))
                {
                    // Dialogue is read-only: server-side writes are not visible to vanilla clients.
                    int dialogueKeys = context.Npcs.GetDialogue(npcName).Count;
                    lines.Add($"NpcDialogue: {npcName} keys={dialogueKeys} read=PASS");
                }

                bool saveOk = context.SaveData.Write("probe", new ProbeRecord
                {
                    When = DateTime.Now.ToString("O"),
                    Note = "v5probe"
                });
                ProbeRecord? record = context.SaveData.Read<ProbeRecord>("probe");
                lines.Add($"SaveData={(saveOk && record?.Note == "v5probe" ? "PASS" : "FAIL")} keys={string.Join(",", context.SaveData.Keys)}");

                if (ctx.ArgumentsText.Contains("monster", StringComparison.OrdinalIgnoreCase))
                {
                    int before = context.Monsters.Count("Farm");
                    string? error = context.Monsters.Spawn("Farm", 5, 5, "GreenSlime");
                    int after = context.Monsters.Count("Farm");
                    MonsterInfo? spawned = context.Monsters.Get("Farm", 5, 5);
                    bool removed = spawned != null && context.Monsters.Remove("Farm", 5, 5);
                    lines.Add($"Spawn slime={(string.IsNullOrEmpty(error) && after > before ? "PASS" : "FAIL")} " +
                              $"({before}->{after}, removed={removed}) {error}");
                }

                ctx.Reply(string.Join("；", lines));
            },
            CommandPermission.Player);
    }

    public void Shutdown()
    {
    }
}
