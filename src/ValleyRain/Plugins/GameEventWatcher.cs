#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;

namespace ValleyRain
{
    /// <summary>
    /// Polls vanilla state that has no server-side callback and raises the matching
    /// <see cref="ServerEvents"/> hooks: item pickup, building placed/demolished, player death,
    /// mine level changes and friendship changes. Runs on the simulation thread only.
    /// </summary>
    internal static class GameEventWatcher
    {
        private const long ScanIntervalMs = 300;

        private static long _lastScanMs;
        private static bool _buildingBaselineReady;

        private static readonly Dictionary<long, Dictionary<string, int>> Inventory = new();
        private static readonly Dictionary<long, float> Health = new();
        private static readonly Dictionary<long, int> MineLevels = new();
        private static readonly Dictionary<string, int> Friendship = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> Buildings = new(StringComparer.Ordinal);

        /// <summary>Called once per simulation tick; throttled internally.</summary>
        public static void Tick(long nowMs)
        {
            if (nowMs - _lastScanMs < ScanIntervalMs)
                return;
            _lastScanMs = nowMs;

            try { WatchPlayers(); }
            catch (Exception ex) { Log.Warn("Events", $"玩家事件轮询失败：{ex.Message}"); }

            try { WatchBuildings(); }
            catch (Exception ex) { Log.Warn("Events", $"建筑事件轮询失败：{ex.Message}"); }

            try { WatchFriendship(); }
            catch (Exception ex) { Log.Warn("Events", $"好感事件轮询失败：{ex.Message}"); }
        }

        private static void WatchPlayers()
        {
            var online = new HashSet<long>();

            foreach (var pair in Game1.otherFarmers)
            {
                Farmer? farmer = pair.Value;
                if (farmer == null || pair.Key == Game1.player.UniqueMultiplayerID)
                    continue;

                online.Add(pair.Key);
                WatchInventory(farmer);
                WatchHealth(farmer);
                WatchMineLevel(farmer);
            }

            foreach (long stale in Inventory.Keys.Where(id => !online.Contains(id)).ToArray())
                Inventory.Remove(stale);
            foreach (long stale in Health.Keys.Where(id => !online.Contains(id)).ToArray())
                Health.Remove(stale);
            foreach (long stale in MineLevels.Keys.Where(id => !online.Contains(id)).ToArray())
                MineLevels.Remove(stale);
        }

        private static void WatchInventory(Farmer farmer)
        {
            var snapshot = new Dictionary<string, int>(StringComparer.Ordinal);
            try
            {
                foreach (Item? item in farmer.Items)
                {
                    if (item == null)
                        continue;
                    string id = item.QualifiedItemId;
                    snapshot[id] = (snapshot.TryGetValue(id, out int current) ? current : 0) + item.Stack;
                }
            }
            catch
            {
                return;
            }

            long farmerId = farmer.UniqueMultiplayerID;
            if (!Inventory.TryGetValue(farmerId, out Dictionary<string, int>? previous))
            {
                Inventory[farmerId] = snapshot;
                return;
            }

            foreach (var pair in snapshot)
            {
                int before = previous.TryGetValue(pair.Key, out int oldCount) ? oldCount : 0;
                int gained = pair.Value - before;
                if (gained <= 0)
                    continue;

                Item? sample = farmer.Items.FirstOrDefault(item =>
                    item != null && string.Equals(item.QualifiedItemId, pair.Key, StringComparison.OrdinalIgnoreCase));

                ServerEvents.RaiseItemPickedUp(new ItemPickedUpEventArgs
                {
                    PlayerName = farmer.Name,
                    PlayerId = farmerId,
                    QualifiedItemId = pair.Key,
                    ItemName = sample?.DisplayName ?? pair.Key,
                    Count = gained,
                    Location = farmer.currentLocation?.NameOrUniqueName ?? ""
                });
            }

            Inventory[farmerId] = snapshot;
        }

        private static void WatchHealth(Farmer farmer)
        {
            long farmerId = farmer.UniqueMultiplayerID;
            float health = farmer.health;

            if (!Health.TryGetValue(farmerId, out float previous))
            {
                Health[farmerId] = health;
                return;
            }

            if (previous > 0 && health <= 0)
            {
                ServerEvents.RaisePlayerDied(new PlayerDiedEventArgs
                {
                    PlayerName = farmer.Name,
                    PlayerId = farmerId,
                    Location = farmer.currentLocation?.NameOrUniqueName ?? ""
                });
            }

            Health[farmerId] = health;
        }

        private static void WatchMineLevel(Farmer farmer)
        {
            long farmerId = farmer.UniqueMultiplayerID;
            int level = ResolveMineLevel(farmer.currentLocation);

            if (!MineLevels.TryGetValue(farmerId, out int previous))
            {
                MineLevels[farmerId] = level;
                return;
            }

            if (level != previous && level > 0)
            {
                ServerEvents.RaiseMineLevelChanged(new MineLevelChangedEventArgs
                {
                    PlayerName = farmer.Name,
                    PlayerId = farmerId,
                    PreviousLevel = previous,
                    CurrentLevel = level
                });
            }

            MineLevels[farmerId] = level;
        }

        /// <summary>
        /// Resolves the mine level for any mine location: real <see cref="MineShaft"/> instances,
        /// the <c>Mine</c> template and <c>UndergroundMine&lt;n&gt;</c> map names. 0 = not in a mine.
        /// </summary>
        private static int ResolveMineLevel(GameLocation? location)
        {
            if (location == null)
                return 0;

            if (location is MineShaft shaft)
                return Math.Max(1, shaft.mineLevel);

            string name = location.NameOrUniqueName ?? "";
            const string prefix = "UndergroundMine";
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name[prefix.Length..], out int parsed) && parsed > 0)
            {
                return parsed;
            }

            return name.Equals("Mine", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }

        private static void WatchBuildings()
        {
            var current = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (GameLocation location in Game1.locations)
            {
                if (location?.buildings == null)
                    continue;

                foreach (Building building in location.buildings)
                {
                    if (building == null)
                        continue;

                    current[BuildingKey(building)] = location.NameOrUniqueName;
                }
            }

            if (!_buildingBaselineReady)
            {
                foreach (var pair in current)
                    Buildings[pair.Key] = pair.Value;
                _buildingBaselineReady = true;
                return;
            }

            foreach (var pair in current)
            {
                if (Buildings.ContainsKey(pair.Key))
                    continue;

                string[] parts = pair.Key.Split('|');
                ServerEvents.RaiseBuildingPlaced(new BuildingPlacedEventArgs
                {
                    Location = pair.Value,
                    BuildingType = parts[0],
                    TileX = int.TryParse(parts[1], out int x) ? x : 0,
                    TileY = int.TryParse(parts[2], out int y) ? y : 0
                });
            }

            foreach (var pair in Buildings)
            {
                if (current.ContainsKey(pair.Key))
                    continue;

                string[] parts = pair.Key.Split('|');
                ServerEvents.RaiseBuildingDemolished(new BuildingDemolishedEventArgs
                {
                    Location = pair.Value,
                    BuildingType = parts[0],
                    TileX = int.TryParse(parts[1], out int x) ? x : 0,
                    TileY = int.TryParse(parts[2], out int y) ? y : 0
                });
            }

            Buildings.Clear();
            foreach (var pair in current)
                Buildings[pair.Key] = pair.Value;
        }

        private static string BuildingKey(Building building) =>
            $"{building.buildingType.Value}|{building.tileX.Value}|{building.tileY.Value}";

        private static void WatchFriendship()
        {
            foreach (var pair in Game1.otherFarmers)
            {
                Farmer? farmer = pair.Value;
                if (farmer?.friendshipData == null)
                    continue;

                foreach (var entry in farmer.friendshipData.FieldDict)
                {
                    string npcName = entry.Key;
                    if (string.IsNullOrWhiteSpace(npcName))
                        continue;

                    int points = entry.Value?.Value?.Points ?? 0;
                    string key = farmer.UniqueMultiplayerID + "|" + npcName;
                    int previous = Friendship.TryGetValue(key, out int known) ? known : 0;
                    Friendship[key] = points;

                    // A brand-new entry with points already set (e.g. a plugin grant) counts as 0 -> N.
                    if (points == previous)
                        continue;
                    ServerEvents.RaiseFriendshipChanged(new FriendshipChangedEventArgs
                    {
                        PlayerName = farmer.Name,
                        PlayerId = farmer.UniqueMultiplayerID,
                        NpcName = npcName,
                        PreviousPoints = previous,
                        CurrentPoints = points
                    });
                }
            }
        }
    }
}
