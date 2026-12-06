#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Objects;
using StardewValley.Quests;
using SObject = StardewValley.Object;

namespace ValleyRain
{
    /// <summary>
    /// Low-frequency state watcher that turns vanilla state transitions into plugin events.
    /// Runs on the simulation thread once per second; never mutates game state.
    /// </summary>
    internal static class PluginGameWatcher
    {
        private const long IntervalMs = 1000;
        private const long ContainerIntervalMs = 100;
        private const int LevelCount = 6;

        private sealed class PlayerSnapshot
        {
            public int Health;
            public int Stamina;
            public bool Exhausted;
            public bool PassedOut;
            public string Location = "";
            public int TileX;
            public int TileY;
            public int[] Levels = new int[LevelCount];
            public HashSet<string> Buffs = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, int> Inventory = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, (bool Completed, string Title, int Money)> Quests = new(StringComparer.Ordinal);
        }

        private static readonly Dictionary<long, PlayerSnapshot> Players = new();
        private static HashSet<string> _readyMachines = new(StringComparer.Ordinal);
        private static Dictionary<string, bool> _buildings = new(StringComparer.Ordinal);
        private static Dictionary<string, (long Counter, int Frame, string Location, int X, int Y)> _chestCounters =
            new(StringComparer.Ordinal);
        private static string? _festivalName;
        private static long _lastTickMs;
        private static long _lastContainerTickMs;
        private static bool _initialized;
        private static bool _containersInitialized;
        private static long _lastErrorLogMs;

        public static void Reset()
        {
            Players.Clear();
            _readyMachines = new HashSet<string>(StringComparer.Ordinal);
            _buildings = new Dictionary<string, bool>(StringComparer.Ordinal);
            _chestCounters = new Dictionary<string, (long, int, string, int, int)>(StringComparer.Ordinal);
            _festivalName = null;
            _lastTickMs = 0;
            _lastContainerTickMs = 0;
            _initialized = false;
            _containersInitialized = false;
        }

        /// <summary>Called from the simulation loop; players/machines once per second, chests every 100 ms.</summary>
        public static void Tick(long nowMs)
        {
            bool fullTick = _lastTickMs == 0 || nowMs - _lastTickMs >= IntervalMs;
            bool containerTick = _lastContainerTickMs == 0 ||
                                 nowMs - _lastContainerTickMs >= ContainerIntervalMs;
            if (!fullTick && !containerTick)
                return;

            try
            {
                // Chest lid animations are short-lived, so poll containers more often than the
                // rest of the watcher; otherwise a real client's open can be missed entirely.
                if (containerTick)
                {
                    WatchContainers(!_containersInitialized);
                    _containersInitialized = true;
                    _lastContainerTickMs = nowMs;
                }

                if (fullTick)
                {
                    _lastTickMs = nowMs;
                    WatchPlayers(!_initialized);
                    WatchMachines(!_initialized);
                    WatchBuildings(!_initialized);
                    WatchFestival(!_initialized);
                    _initialized = true;
                }
            }
            catch (Exception ex)
            {
                if (nowMs - _lastErrorLogMs >= 60_000)
                {
                    _lastErrorLogMs = nowMs;
                    Log.Warn("Plugins", $"Game event watcher failed: {ex.Message}");
                }
            }
        }

        private static void WatchPlayers(bool initial)
        {
            var farmers = new List<Farmer>();
            try
            {
                if (Game1.player != null)
                    farmers.Add(Game1.player);
                if (Game1.otherFarmers != null)
                {
                    foreach (Farmer farmer in Game1.otherFarmers.Values)
                    {
                        if (farmer != null)
                            farmers.Add(farmer);
                    }
                }
            }
            catch
            {
                return;
            }

            foreach (Farmer farmer in farmers)
            {
                try
                {
                    WatchPlayer(farmer, initial);
                }
                catch (Exception ex)
                {
                    Log.Debug("Plugins", $"Could not inspect player '{farmer?.Name}': {ex.Message}");
                }
            }

            // Drop disconnected players so their snapshots do not leak.
            var online = new HashSet<long>(farmers.Select(farmer => farmer.UniqueMultiplayerID));
            foreach (long id in Players.Keys.Where(id => !online.Contains(id)).ToArray())
                Players.Remove(id);
        }

        private static void WatchPlayer(Farmer farmer, bool initial)
        {
            long id = farmer.UniqueMultiplayerID;
            string locationName = farmer.currentLocation?.NameOrUniqueName ?? "";
            int tileX = (int)(farmer.Position.X / 64f);
            int tileY = (int)(farmer.Position.Y / 64f);
            int[] levels =
            {
                farmer.FarmingLevel,
                farmer.MiningLevel,
                farmer.ForagingLevel,
                farmer.FishingLevel,
                farmer.CombatLevel,
                farmer.LuckLevel
            };
            HashSet<string> buffs = SnapshotBuffs(farmer);
            Dictionary<string, int> inventory = SnapshotInventory(farmer);
            Dictionary<string, (bool Completed, string Title, int Money)> quests = SnapshotQuests(farmer);

            if (!Players.TryGetValue(id, out PlayerSnapshot? previous))
            {
                Players[id] = new PlayerSnapshot
                {
                    Health = farmer.health,
                    Stamina = (int)farmer.stamina,
                    Exhausted = farmer.exhausted.Value,
                    PassedOut = farmer.passedOut,
                    Location = locationName,
                    TileX = tileX,
                    TileY = tileY,
                    Levels = levels,
                    Buffs = buffs,
                    Inventory = inventory,
                    Quests = quests
                };
                return;
            }

            if (!initial &&
                (previous.Health != farmer.health ||
                 previous.Stamina != (int)farmer.stamina ||
                 previous.Exhausted != farmer.exhausted.Value))
            {
                ServerEvents.RaisePlayerHealthChanged(new PlayerHealthChangedEventArgs
                {
                    PlayerName = farmer.Name,
                    PlayerId = id,
                    OldHealth = previous.Health,
                    NewHealth = farmer.health,
                    OldStamina = previous.Stamina,
                    NewStamina = (int)farmer.stamina,
                    OldExhausted = previous.Exhausted,
                    NewExhausted = farmer.exhausted.Value
                });
            }

            if (!initial &&
                (!string.Equals(previous.Location, locationName, StringComparison.OrdinalIgnoreCase) ||
                 previous.TileX != tileX ||
                 previous.TileY != tileY))
            {
                ServerEvents.RaisePlayerMoved(new PlayerMovedEventArgs
                {
                    PlayerName = farmer.Name,
                    PlayerId = id,
                    FromLocation = previous.Location,
                    ToLocation = locationName,
                    FromTileX = previous.TileX,
                    FromTileY = previous.TileY,
                    ToTileX = tileX,
                    ToTileY = tileY
                });
            }

            if (!initial && !previous.PassedOut && farmer.passedOut)
            {
                ServerEvents.RaisePlayerPassedOut(new PlayerPassedOutEventArgs
                {
                    PlayerName = farmer.Name,
                    PlayerId = id,
                    Location = farmer.currentLocation?.NameOrUniqueName ?? "",
                    TileX = (int)(farmer.Position.X / 64f),
                    TileY = (int)(farmer.Position.Y / 64f)
                });
            }

            if (!initial)
            {
                for (int i = 0; i < LevelCount; i++)
                {
                    if (previous.Levels[i] == levels[i])
                        continue;
                    ServerEvents.RaisePlayerSkillLevelChanged(new PlayerSkillLevelChangedEventArgs
                    {
                        PlayerName = farmer.Name,
                        PlayerId = id,
                        Skill = SkillName(i),
                        OldLevel = previous.Levels[i],
                        NewLevel = levels[i]
                    });
                }

                var addedBuffs = buffs.Where(buff => !previous.Buffs.Contains(buff)).ToArray();
                var removedBuffs = previous.Buffs.Where(buff => !buffs.Contains(buff)).ToArray();
                if (addedBuffs.Length > 0 || removedBuffs.Length > 0)
                {
                    ServerEvents.RaiseBuffsChanged(new BuffsChangedEventArgs
                    {
                        PlayerName = farmer.Name,
                        PlayerId = id,
                        Added = addedBuffs,
                        Removed = removedBuffs
                    });
                }

                RaiseInventoryChanges(farmer, previous.Inventory, inventory);
                RaiseQuestCompletions(farmer, previous.Quests, quests);
            }

            previous.Health = farmer.health;
            previous.Stamina = (int)farmer.stamina;
            previous.Exhausted = farmer.exhausted.Value;
            previous.PassedOut = farmer.passedOut;
            previous.Location = locationName;
            previous.TileX = tileX;
            previous.TileY = tileY;
            previous.Levels = levels;
            previous.Buffs = buffs;
            previous.Inventory = inventory;
            previous.Quests = quests;
        }

        private static void RaiseInventoryChanges(
            Farmer farmer,
            Dictionary<string, int> before,
            Dictionary<string, int> after)
        {
            var changes = new List<InventoryStackChange>();
            foreach (var pair in after)
            {
                before.TryGetValue(pair.Key, out int oldStack);
                int delta = pair.Value - oldStack;
                if (delta == 0)
                    continue;

                Item? sample = FindInventoryItem(farmer, pair.Key);
                changes.Add(new InventoryStackChange
                {
                    ItemId = sample?.ItemId ?? pair.Key,
                    QualifiedId = sample?.QualifiedItemId ?? pair.Key,
                    Name = sample?.DisplayName ?? pair.Key,
                    Delta = delta
                });
            }
            foreach (var pair in before)
            {
                if (after.ContainsKey(pair.Key))
                    continue;
                changes.Add(new InventoryStackChange
                {
                    ItemId = pair.Key,
                    QualifiedId = pair.Key,
                    Name = pair.Key,
                    Delta = -pair.Value
                });
            }

            if (changes.Count == 0)
                return;

            ServerEvents.RaisePlayerInventoryChanged(new PlayerInventoryChangedEventArgs
            {
                PlayerName = farmer.Name,
                PlayerId = farmer.UniqueMultiplayerID,
                Changes = changes
            });
        }

        private static void RaiseQuestCompletions(
            Farmer farmer,
            Dictionary<string, (bool Completed, string Title, int Money)> before,
            Dictionary<string, (bool Completed, string Title, int Money)> after)
        {
            foreach (var pair in after)
            {
                if (!pair.Value.Completed)
                    continue;
                if (before.TryGetValue(pair.Key, out var old) && old.Completed)
                    continue;

                ServerEvents.RaiseQuestCompleted(new QuestCompletedEventArgs
                {
                    PlayerName = farmer.Name,
                    PlayerId = farmer.UniqueMultiplayerID,
                    QuestId = pair.Key,
                    Title = pair.Value.Title,
                    MoneyReward = pair.Value.Money
                });
            }
        }

        private static HashSet<string> SnapshotBuffs(Farmer farmer)
        {
            var buffs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (farmer.buffs?.AppliedBuffIds != null)
                {
                    foreach (string id in farmer.buffs.AppliedBuffIds)
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                            buffs.Add(id);
                    }
                }
            }
            catch
            {
                // Buffs may not be initialized yet.
            }
            return buffs;
        }

        private static Dictionary<string, int> SnapshotInventory(Farmer farmer)
        {
            var inventory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (farmer.Items == null)
                    return inventory;
                foreach (Item item in farmer.Items)
                {
                    if (item == null)
                        continue;
                    string key = item.QualifiedItemId;
                    inventory[key] = inventory.TryGetValue(key, out int count)
                        ? count + item.Stack
                        : item.Stack;
                }
            }
            catch
            {
                // Inventory may be temporarily unavailable during join/leave.
            }
            return inventory;
        }

        private static Dictionary<string, (bool Completed, string Title, int Money)> SnapshotQuests(Farmer farmer)
        {
            var quests = new Dictionary<string, (bool Completed, string Title, int Money)>(StringComparer.Ordinal);
            try
            {
                if (farmer.questLog == null)
                    return quests;
                foreach (Quest quest in farmer.questLog)
                {
                    if (quest?.id?.Value == null)
                        continue;
                    string id = quest.id.Value;
                    if (id.Length == 0)
                        continue;
                    string title = "";
                    int money = 0;
                    try
                    {
                        title = quest.GetName() ?? "";
                        money = quest.GetMoneyReward();
                    }
                    catch
                    {
                        // Data may not be loaded for a quest in an old save.
                    }
                    quests[id] = (quest.completed.Value, title, money);
                }
            }
            catch
            {
                // Quest log may not be ready yet.
            }
            return quests;
        }

        private static Item? FindInventoryItem(Farmer farmer, string qualifiedId)
        {
            try
            {
                return farmer.Items?.FirstOrDefault(item =>
                    item != null && string.Equals(item.QualifiedItemId, qualifiedId, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return null;
            }
        }

        private static void WatchContainers(bool initial)
        {
            var current = new Dictionary<string, (long Counter, int Frame, string Location, int X, int Y)>(StringComparer.Ordinal);
            foreach (GameLocation location in Game1.locations)
            {
                if (location?.objects == null)
                    continue;

                foreach (Chest chest in location.objects.Values.OfType<Chest>())
                {
                    if (chest == null)
                        continue;

                    int tileX = (int)chest.TileLocation.X;
                    int tileY = (int)chest.TileLocation.Y;
                    string key = $"{location.NameOrUniqueName}|{tileX},{tileY}";
                    long counter = chest.openChestEvent?.Counter?.Value ?? 0;
                    int frame = chest.frameCounter?.Value ?? -1;
                    current[key] = (counter, frame, location.NameOrUniqueName, tileX, tileY);

                    if (initial)
                        continue;
                    if (!_chestCounters.TryGetValue(key, out var previous))
                        continue;

                    // Synchronized chests (e.g. volcano shared chest) increment openChestEvent;
                    // ordinary chests only animate frameCounter from -1 to 5 on the client and
                    // sync that NetInt through the location delta. Watch both signals.
                    bool eventRaised = counter > previous.Counter;
                    bool lidOpened = frame > 0 && previous.Frame <= -1;
                    if (counter != previous.Counter)
                        Log.Debug("Plugins", $"Chest {key} counter {previous.Counter} -> {counter}");
                    if (frame != previous.Frame)
                        Log.Debug("Plugins", $"Chest {key} frame {previous.Frame} -> {frame}");
                    if (!eventRaised && !lidOpened)
                        continue;

                    Farmer? player = FindNearestFarmer(location, tileX, tileY, 3);
                    if (player == null)
                        continue;

                    var args = new ContainerOpenAttemptEventArgs
                    {
                        PlayerName = player.Name,
                        PlayerId = player.UniqueMultiplayerID,
                        Location = location.NameOrUniqueName,
                        TileX = tileX,
                        TileY = tileY
                    };
                    ServerEvents.RaiseContainerOpenAttempt(args);
                    if (args.Cancel)
                        EnforceContainerDenied(player, location, args);
                }
            }
            _chestCounters = current;
        }

        private static Farmer? FindNearestFarmer(GameLocation location, int tileX, int tileY, int radius)
        {
            Farmer? best = null;
            int bestDistance = int.MaxValue;
            foreach (Farmer farmer in location.farmers)
            {
                if (farmer == null)
                    continue;
                int x = (int)(farmer.Position.X / 64f);
                int y = (int)(farmer.Position.Y / 64f);
                int distance = Math.Abs(x - tileX) + Math.Abs(y - tileY);
                if (distance <= radius && distance < bestDistance)
                {
                    best = farmer;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private static void EnforceContainerDenied(
            Farmer player,
            GameLocation location,
            ContainerOpenAttemptEventArgs args)
        {
            string message = string.IsNullOrWhiteSpace(args.CancelMessage)
                ? "这个容器已被锁定。"
                : args.CancelMessage!;
            ServerChat.SendTo(player.UniqueMultiplayerID, message);

            int x = (int)(player.Position.X / 64f);
            int y = (int)(player.Position.Y / 64f);
            (int dx, int dy)[] offsets =
            {
                (0, -2), (0, 2), (-2, 0), (2, 0), (0, -1), (0, 1), (-1, 0), (1, 0)
            };
            foreach ((int dx, int dy) in offsets)
            {
                var tile = new Vector2(x + dx, y + dy);
                if (location.isTileOnMap(tile))
                {
                    PluginGameActions.Teleport(player, tile.X, tile.Y);
                    return;
                }
            }
        }

        private static void WatchMachines(bool initial)
        {
            var ready = new HashSet<string>(StringComparer.Ordinal);
            foreach (GameLocation location in Game1.locations)
            {
                if (location?.objects == null)
                    continue;

                foreach (SObject obj in location.objects.Values)
                {
                    if (obj == null || !obj.bigCraftable.Value || !obj.readyForHarvest.Value)
                        continue;

                    Vector2 tile = obj.TileLocation;
                    string key = $"{location.NameOrUniqueName}|{(int)tile.X},{(int)tile.Y}";
                    ready.Add(key);

                    if (initial || _readyMachines.Contains(key))
                        continue;

                    Item? held = obj.heldObject.Value;
                    ServerEvents.RaiseMachineReady(new MachineReadyEventArgs
                    {
                        Location = location.NameOrUniqueName,
                        TileX = (int)tile.X,
                        TileY = (int)tile.Y,
                        ItemId = held?.QualifiedItemId ?? obj.QualifiedItemId,
                        ItemName = held?.DisplayName ?? obj.DisplayName
                    });
                }
            }
            _readyMachines = ready;
        }

        private static void WatchBuildings(bool initial)
        {
            var buildings = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (GameLocation location in Game1.locations)
            {
                if (location?.buildings == null)
                    continue;

                foreach (Building building in location.buildings)
                {
                    if (building == null)
                        continue;

                    string type = building.buildingType.Value ?? "";
                    int tileX = building.tileX.Value;
                    int tileY = building.tileY.Value;
                    string key = $"{location.NameOrUniqueName}|{type}|{tileX},{tileY}";
                    bool underConstruction = building.isUnderConstruction(false);
                    buildings[key] = underConstruction;

                    if (initial || underConstruction)
                        continue;

                    bool completed = !_buildings.TryGetValue(key, out bool wasUnderConstruction) || wasUnderConstruction;
                    if (!completed)
                        continue;

                    ServerEvents.RaiseBuildingCompleted(new BuildingCompletedEventArgs
                    {
                        Location = location.NameOrUniqueName,
                        BuildingType = type,
                        TileX = tileX,
                        TileY = tileY
                    });
                }
            }
            _buildings = buildings;
        }

        private static void WatchFestival(bool initial)
        {
            string? current = HeadlessEventCoordinator.IsFestivalDay
                ? HeadlessEventCoordinator.TodaysFestivalName
                : null;

            if (!initial &&
                !string.IsNullOrWhiteSpace(_festivalName) &&
                !string.Equals(_festivalName, current, StringComparison.OrdinalIgnoreCase))
            {
                ServerEvents.RaiseFestivalEnded(new FestivalEndedEventArgs
                {
                    FestivalName = _festivalName ?? ""
                });
            }
            _festivalName = current;
        }

        private static string SkillName(int index) => index switch
        {
            0 => "farming",
            1 => "mining",
            2 => "foraging",
            3 => "fishing",
            4 => "combat",
            5 => "luck",
            _ => "unknown"
        };
    }
}
