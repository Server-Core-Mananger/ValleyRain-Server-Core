#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;

namespace ValleyRain
{
    /// <summary>One NPC/villager as seen by a plugin.</summary>
    public sealed class NpcInfo
    {
        public string Name { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Location { get; init; } = "";
        public bool IsVillager { get; init; }
        public bool CanSocialize { get; init; }
        public bool CanReceiveGifts { get; init; }
        public bool IsBirthday { get; init; }
        public string BirthdaySeason { get; init; } = "";
        public int BirthdayDay { get; init; }
        public int Age { get; init; }
    }

    /// <summary>NPC lookups, schedules and gift preferences.</summary>
    public interface INpcService
    {
        /// <summary>Every currently loaded NPC, ordered by name.</summary>
        IReadOnlyList<NpcInfo> All { get; }

        IReadOnlyList<string> Names { get; }
        bool Exists(string name);
        NpcInfo? Find(string name);

        string? GetLocation(string name);

        /// <summary>Schedule entries as <c>HHMM: Location (x,y)</c>.</summary>
        IReadOnlyList<string> GetSchedule(string name);

        /// <summary>
        /// Moves an NPC to a location/tile. NPC spawns and positions travel as location deltas, so
        /// vanilla clients see the NPC appear at the new place. Requires <c>world</c>.
        /// </summary>
        string? Teleport(string name, string locationName, int tileX, int tileY);

        /// <summary>
        /// Gift taste of an item for an NPC: <c>love</c>, <c>like</c>, <c>neutral</c>,
        /// <c>dislike</c>, <c>hate</c> or <c>unknown</c>.
        /// </summary>
        string GetGiftTaste(string npcName, string itemId);

        /// <summary>Friendship points of a player toward an NPC (0 when unknown).</summary>
        int GetFriendship(string player, string npcName);

        /// <summary>
        /// Sets friendship points (clamped to 0-2500) for a player. Requires <c>players</c>;
        /// returns null on success, otherwise the error message.
        /// </summary>
        string? SetFriendship(string player, string npcName, int points);

        // ---------------------------------------------------------------- dialogue (read-only)

        /// <summary>
        /// Snapshot of the NPC's dialogue table (key → line). Read-only: dialogue and schedules
        /// are client-side data, so server writes cannot reach vanilla clients.
        /// </summary>
        IReadOnlyDictionary<string, string> GetDialogue(string name);

        string? GetDialogueLine(string name, string key);
    }

    internal sealed class PluginNpcService : INpcService
    {
        private readonly PluginAccess _access;

        public PluginNpcService(PluginAccess access)
        {
            _access = access;
        }

        public int GetFriendship(string player, string npcName)
        {
            Farmer? farmer = FindFarmer(player);
            if (farmer?.friendshipData == null || string.IsNullOrWhiteSpace(npcName))
                return 0;

            return farmer.friendshipData.TryGetValue(npcName.Trim(), out Friendship? friendship) && friendship != null
                ? friendship.Points
                : 0;
        }

        public string? SetFriendship(string player, string npcName, int points)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = FindFarmer(player);
            if (farmer?.friendshipData == null)
                return $"找不到玩家 '{player}'。";

            string npc = (npcName ?? "").Trim();
            if (npc.Length == 0 || Game1.characterData == null || !Game1.characterData.ContainsKey(npc))
                return $"未知 NPC '{npcName}'。";

            int value = Math.Clamp(points, 0, 2500);
            if (farmer.friendshipData.TryGetValue(npc, out Friendship? existing) && existing != null)
                existing.Points = value;
            else
                farmer.friendshipData[npc] = new Friendship(value);

            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        /// <summary>Finds an online farmhand first, then a saved slot.</summary>
        private static Farmer? FindFarmer(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                if (farmer != null && string.Equals(farmer.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return farmer;
            }

            foreach (var reference in Game1.netWorldState.Value.farmhandData.FieldDict.Values)
            {
                Farmer? candidate = reference.Value;
                if (candidate != null && string.Equals(candidate.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }

            return null;
        }
        public IReadOnlyList<NpcInfo> All =>
            Names.Select(Find)
                .Where(npc => npc != null)
                .Select(npc => npc!)
                .OrderBy(npc => npc.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        public IReadOnlyList<string> Names
        {
            get
            {
                try
                {
                    return Game1.characterData.Keys
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
                catch
                {
                    return Array.Empty<string>();
                }
            }
        }

        public bool Exists(string name) => Find(name) != null;

        public NpcInfo? Find(string name)
        {
            NPC? npc = Resolve(name);
            if (npc == null)
                return null;

            return new NpcInfo
            {
                Name = npc.Name,
                DisplayName = npc.displayName ?? npc.Name,
                Location = npc.currentLocation?.NameOrUniqueName ?? "",
                IsVillager = npc.IsVillager,
                CanSocialize = npc.CanSocialize,
                CanReceiveGifts = SafeCanReceiveGifts(npc),
                IsBirthday = SafeIsBirthday(npc),
                BirthdaySeason = npc.Birthday_Season ?? "",
                BirthdayDay = npc.Birthday_Day,
                Age = npc.Age
            };
        }

        public string? GetLocation(string name) => Resolve(name)?.currentLocation?.NameOrUniqueName;

        public IReadOnlyList<string> GetSchedule(string name)
        {
            NPC? npc = Resolve(name);
            if (npc?.Schedule == null)
                return Array.Empty<string>();

            return npc.Schedule
                .OrderBy(pair => pair.Key)
                .Select(pair =>
                    $"{pair.Key:0000}: {pair.Value.targetLocationName} ({pair.Value.targetTile.X},{pair.Value.targetTile.Y})")
                .ToArray();
        }

        public string? Teleport(string name, string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            NPC? npc = Resolve(name);
            if (npc == null)
                return $"找不到 NPC '{name}'。";

            GameLocation? target = Game1.getLocationFromName(locationName);
            if (target == null)
                return $"找不到地点 '{locationName}'。";
            if (tileX < 0 || tileY < 0 || !target.isTileOnMap(new Vector2(tileX, tileY)))
                return $"坐标 ({tileX},{tileY}) 不在 {locationName} 的范围内。";

            try
            {
                npc.Halt();
                if (npc.currentLocation != null && !ReferenceEquals(npc.currentLocation, target))
                    npc.currentLocation.characters.Remove(npc);
                if (!target.characters.Contains(npc))
                    target.characters.Add(npc);

                npc.currentLocation = target;
                npc.Position = new Vector2(tileX * 64f, tileY * 64f);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("npc-teleport");
                return null;
            }
            catch (Exception ex)
            {
                return $"移动 NPC 失败：{ex.Message}";
            }
        }

        public string GetGiftTaste(string npcName, string itemId)
        {
            NPC? npc = Resolve(npcName);
            if (npc == null)
                return "unknown";

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            Item? item = ItemRegistry.Create(qualified, 1, 0, true);
            if (item == null)
                return "unknown";

            try
            {
                int taste = npc.getGiftTasteForThisItem(item);
                if (taste == NPC.gift_taste_love || taste == NPC.gift_taste_stardroptea)
                    return "love";
                if (taste == NPC.gift_taste_like)
                    return "like";
                if (taste == NPC.gift_taste_neutral)
                    return "neutral";
                if (taste == NPC.gift_taste_dislike)
                    return "dislike";
                if (taste == NPC.gift_taste_hate)
                    return "hate";
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not resolve gift taste of '{itemId}' for '{npcName}': {ex.Message}");
            }
            return "unknown";
        }

        // ---------------------------------------------------------------- dialogue

        public IReadOnlyDictionary<string, string> GetDialogue(string name)
        {
            NPC? npc = Resolve(name);
            if (npc?.Dialogue == null)
                return new Dictionary<string, string>();

            try
            {
                return new Dictionary<string, string>(npc.Dialogue, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new Dictionary<string, string>();
            }
        }

        public string? GetDialogueLine(string name, string key)
        {
            NPC? npc = Resolve(name);
            if (npc?.Dialogue == null || string.IsNullOrWhiteSpace(key))
                return null;

            return npc.Dialogue.TryGetValue(key.Trim(), out string? line) ? line : null;
        }

        private static NPC? Resolve(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            try
            {
                NPC? exact = Game1.getCharacterFromName(name, mustBeVillager: false, includeEventActors: false);
                if (exact != null)
                    return exact;

                string? match = Game1.characterData.Keys.FirstOrDefault(key =>
                    string.Equals(key, name, StringComparison.OrdinalIgnoreCase));
                return match == null
                    ? null
                    : Game1.getCharacterFromName(match, mustBeVillager: false, includeEventActors: false);
            }
            catch
            {
                return null;
            }
        }

        private static bool SafeCanReceiveGifts(NPC npc)
        {
            try { return npc.CanReceiveGifts(); }
            catch { return false; }
        }

        private static bool SafeIsBirthday(NPC npc)
        {
            try { return npc.isBirthday(); }
            catch { return false; }
        }
    }
}
