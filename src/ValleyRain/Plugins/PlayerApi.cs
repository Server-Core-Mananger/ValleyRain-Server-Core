#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Inventories;

namespace ValleyRain
{
    /// <summary>Permission set granted to one plugin instance.</summary>
    internal sealed class PluginAccess
    {
        public PluginAccess(string pluginName, IEnumerable<string>? declared)
        {
            PluginName = pluginName;
            Granted = PluginPermissions.Parse(declared);
        }

        public string PluginName { get; }
        public HashSet<string> Granted { get; }

        public bool Has(string permission) => PluginPermissions.Grants(Granted, permission);

        public string Denied(string permission) =>
            $"插件 '{PluginName}' 缺少权限 '{permission}'（请在 plugin.json 的 permissions 中声明）。";
    }

    /// <summary>A single farmhand as seen by a plugin.</summary>
    public interface IPlayer
    {
        string Name { get; }
        long Id { get; }
        bool IsOnline { get; }
        bool IsHost { get; }
        bool IsOperator { get; }

        string LocationName { get; }
        float TileX { get; }
        float TileY { get; }

        int Money { get; set; }
        int Stamina { get; set; }
        int MaxStamina { get; }
        int Level { get; }

        /// <summary>farming / mining / foraging / fishing / combat / luck (0 when unknown).</summary>
        int SkillLevel(string skill);

        /// <summary>Snapshots the backpack as <c>(O)388 x5</c> style entries.</summary>
        IReadOnlyList<string> Inventory { get; }

        string? Message(string text);
        string? Kick(string reason = "");
        string? Teleport(float tileX, float tileY);
        string? TeleportTo(string locationName, float tileX, float tileY);

        string? GiveItem(string itemId, int count = 1, int quality = 0);
        int CountItem(string itemId);
        int RemoveItem(string itemId, int count = 1);

        int GetFriendshipPoints(string npcName);
        int GetFriendshipHearts(string npcName);
        string? SetFriendshipPoints(string npcName, int points);
        string? AddFriendshipPoints(string npcName, int delta);
    }

    /// <summary>Player lookups and server-wide player actions.</summary>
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

        /// <summary>Kicks every player matching <paramref name="nameOrId"/>.</summary>
        string? Kick(string nameOrId, string reason = "");
    }

    internal sealed class PluginPlayerService : IPlayerService
    {
        private readonly PluginAccess _access;

        public PluginPlayerService(PluginAccess access)
        {
            _access = access;
        }

        public IReadOnlyList<IPlayer> Online
        {
            get
            {
                var players = new List<IPlayer>();
                Farmer? host = SafeHost();
                if (host != null)
                    players.Add(new PluginPlayer(this, _access, host.UniqueMultiplayerID, host.Name, isHost: true));

                if (Game1.otherFarmers != null)
                {
                    foreach (Farmer farmer in Game1.otherFarmers.Values)
                    {
                        if (farmer != null)
                            players.Add(new PluginPlayer(this, _access, farmer.UniqueMultiplayerID, farmer.Name, isHost: false));
                    }
                }
                return players;
            }
        }

        public IReadOnlyList<string> OnlineNames => Online.Select(player => player.Name).ToArray();

        public int Count => Online.Count;

        public IPlayer? Find(string nameOrId)
        {
            string query = (nameOrId ?? "").Trim();
            if (query.Length == 0)
                return null;

            if (long.TryParse(query, out long id) && Find(id) is { } byId)
                return byId;

            Farmer? host = SafeHost();
            if (host != null && string.Equals(host.Name, query, StringComparison.OrdinalIgnoreCase))
                return new PluginPlayer(this, _access, host.UniqueMultiplayerID, host.Name, isHost: true);

            if (Program.ActiveServer == null)
                return null;

            if (Program.TryFindOnlineFarmer(Program.ActiveServer, query, 0, out long foundId, out Farmer? farmer) &&
                farmer != null)
            {
                return new PluginPlayer(this, _access, foundId, farmer.Name, farmer.IsMainPlayer);
            }

            // Fall back to a case-insensitive prefix scan over every online farmer.
            Farmer? match = null;
            long matchId = 0;
            foreach (var pair in Game1.otherFarmers)
            {
                if (pair.Value != null &&
                    pair.Value.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                {
                    if (match != null)
                        return null;
                    match = pair.Value;
                    matchId = pair.Key;
                }
            }
            return match == null ? null : new PluginPlayer(this, _access, matchId, match.Name, false);
        }

        public IPlayer? Find(long id)
        {
            if (id == 0)
                return null;

            Farmer? host = SafeHost();
            if (host != null && host.UniqueMultiplayerID == id)
                return new PluginPlayer(this, _access, id, host.Name, isHost: true);

            if (Program.TryFindFarmerById(id, out _, out Farmer? farmer) && farmer != null)
                return new PluginPlayer(this, _access, id, farmer.Name, farmer.IsMainPlayer);

            return null;
        }

        public bool IsOnline(string nameOrId) => Find(nameOrId) != null;

        public bool IsOperator(string nameOrId)
        {
            IPlayer? player = Find(nameOrId);
            if (player != null)
                return OpStore.IsOp(player.Name, player.Id);
            return OpStore.IsOp(nameOrId ?? "", 0);
        }

        public IReadOnlyList<string> Operators =>
            OpStore.Entries.Select(entry => entry.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();

        public string? Kick(string nameOrId, string reason = "")
        {
            IPlayer? player = Find(nameOrId);
            return player?.Kick(reason) ?? $"找不到在线玩家 '{nameOrId}'。";
        }

        internal static Farmer? SafeHost()
        {
            try
            {
                return Game1.player;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Live handle to one farmhand; every member re-resolves the farmer.</summary>
    internal sealed class PluginPlayer : IPlayer
    {
        private readonly PluginAccess _access;
        private readonly long _id;

        public PluginPlayer(PluginPlayerService service, PluginAccess access, long id, string name, bool isHost)
        {
            _access = access;
            _id = id;
            Name = name;
            IsHost = isHost;
        }

        public string Name { get; }
        public long Id => _id;
        public bool IsHost { get; }
        public bool IsOnline => Resolve() != null;
        public bool IsOperator => OpStore.IsOp(Name, _id);

        private Farmer? Resolve() => PluginPlayers.Resolve(_id);

        public string LocationName
        {
            get
            {
                Farmer? farmer = Resolve();
                return farmer?.currentLocation?.Name ?? "";
            }
        }

        public float TileX => Resolve()?.Position.X / 64f ?? 0f;
        public float TileY => Resolve()?.Position.Y / 64f ?? 0f;

        public int Money
        {
            get
            {
                Farmer? farmer = Resolve();
                return farmer == null ? 0 : Game1.player.team.GetIndividualMoney(farmer);
            }
            set
            {
                if (!_access.Has(PluginPermissions.Players))
                    return;

                Farmer? farmer = Resolve();
                if (farmer == null)
                    return;
                Game1.player.team.SetIndividualMoney(farmer, Math.Max(0, value));
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public int Stamina
        {
            get => (int)(Resolve()?.stamina ?? 0);
            set
            {
                if (!_access.Has(PluginPermissions.Players))
                    return;

                Farmer? farmer = Resolve();
                if (farmer == null)
                    return;
                farmer.stamina = Math.Clamp(value, 0, farmer.MaxStamina);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public int MaxStamina => Resolve()?.MaxStamina ?? 0;
        public int Level => Resolve()?.Level ?? 0;

        public int SkillLevel(string skill)
        {
            Farmer? farmer = Resolve();
            if (farmer == null)
                return 0;

            return (skill ?? "").Trim().ToLowerInvariant() switch
            {
                "farming" or "耕种" => farmer.FarmingLevel,
                "mining" or "采矿" => farmer.MiningLevel,
                "foraging" or "觅食" => farmer.ForagingLevel,
                "fishing" or "钓鱼" => farmer.FishingLevel,
                "combat" or "战斗" => farmer.CombatLevel,
                "luck" or "幸运" => farmer.LuckLevel,
                _ => 0
            };
        }

        public IReadOnlyList<string> Inventory
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.Items == null)
                    return Array.Empty<string>();

                var entries = new List<string>();
                foreach (Item item in farmer.Items)
                {
                    if (item != null)
                        entries.Add($"{item.QualifiedItemId} x{item.Stack} ({item.DisplayName})");
                }
                return entries;
            }
        }

        public string? Message(string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return _access.Denied(PluginPermissions.Chat);
            return Resolve() == null ? $"找不到在线玩家 '{Name}'。" : PluginGameActions.Message(_id, text);
        }

        public string? Kick(string reason = "")
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (Resolve() == null)
                return $"找不到在线玩家 '{Name}'。";

            if (!string.IsNullOrWhiteSpace(reason))
                PluginGameActions.Message(_id, reason);

            return PluginGameActions.Kick(_id);
        }

        public string? Teleport(float tileX, float tileY)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            return farmer == null ? $"找不到在线玩家 '{Name}'。" : PluginGameActions.Teleport(farmer, tileX, tileY);
        }

        public string? TeleportTo(string locationName, float tileX, float tileY)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            return farmer == null
                ? $"找不到在线玩家 '{Name}'。"
                : PluginGameActions.TeleportTo(farmer, locationName, tileX, tileY);
        }

        public string? GiveItem(string itemId, int count = 1, int quality = 0)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            return farmer == null
                ? $"找不到在线玩家 '{Name}'。"
                : PluginGameActions.GiveItem(farmer, itemId, count, quality);
        }

        public int CountItem(string itemId)
        {
            Farmer? farmer = Resolve();
            return farmer == null ? 0 : PluginGameActions.CountItem(farmer, itemId);
        }

        public int RemoveItem(string itemId, int count = 1)
        {
            if (!_access.Has(PluginPermissions.Players))
                return 0;

            Farmer? farmer = Resolve();
            return farmer == null ? 0 : PluginGameActions.RemoveItem(farmer, itemId, count);
        }

        public int GetFriendshipPoints(string npcName)
        {
            Farmer? farmer = Resolve();
            if (farmer?.friendshipData == null || string.IsNullOrWhiteSpace(npcName))
                return 0;
            return farmer.friendshipData.TryGetValue(npcName, out Friendship? friendship) && friendship != null
                ? friendship.Points
                : 0;
        }

        public int GetFriendshipHearts(string npcName) =>
            Resolve()?.getFriendshipLevelForNPC(npcName ?? "") ?? 0;

        public string? SetFriendshipPoints(string npcName, int points)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            int current = GetFriendshipPoints(npcName);
            return AddFriendshipPoints(npcName, Math.Max(0, points) - current);
        }

        public string? AddFriendshipPoints(string npcName, int delta)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            if (farmer == null)
                return $"找不到在线玩家 '{Name}'。";

            NPC? npc = Game1.getCharacterFromName(npcName ?? "", true, false);
            if (npc == null)
                return $"找不到 NPC '{npcName}'。";

            farmer.changeFriendship(delta, npc);
            return null;
        }
    }

    /// <summary>Shared implementations behind <see cref="IPlayer"/>, <see cref="IGameApi"/> and the world API.</summary>
    internal static class PluginPlayers
    {
        public static Farmer? Resolve(long id)
        {
            if (id == 0)
                return null;

            Farmer? host = PluginPlayerService.SafeHost();
            if (host != null && host.UniqueMultiplayerID == id)
                return host;

            return Program.TryFindFarmerById(id, out _, out Farmer? farmer) ? farmer : null;
        }
    }
}
