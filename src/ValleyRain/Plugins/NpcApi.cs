#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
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
        /// Gift taste of an item for an NPC: <c>love</c>, <c>like</c>, <c>neutral</c>,
        /// <c>dislike</c>, <c>hate</c> or <c>unknown</c>.
        /// </summary>
        string GetGiftTaste(string npcName, string itemId);
    }

    internal sealed class PluginNpcService : INpcService
    {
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
