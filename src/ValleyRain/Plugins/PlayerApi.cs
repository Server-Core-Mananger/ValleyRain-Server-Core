#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.Objects;

namespace ValleyRain
{
    /// <summary>Permission set granted to one plugin instance.</summary>
    internal sealed class PluginAccess
    {
        private static readonly object DenialSync = new();
        private static readonly Dictionary<string, long> DenialCooldownMs = new(StringComparer.Ordinal);
        private static long _lastPruneMs;

        public PluginAccess(string pluginName, IEnumerable<string>? declared)
        {
            PluginName = pluginName;
            Granted = PluginPermissions.Parse(declared);
        }

        public string PluginName { get; }
        public HashSet<string> Granted { get; }

        public bool Has(string permission)
        {
            if (PluginPermissions.Grants(Granted, permission))
                return true;

            ReportDenial(permission);
            return false;
        }

        public string Denied(string permission) =>
            $"插件 '{PluginName}' 缺少权限 '{permission}'（请在 plugin.json 的 permissions 中声明）。";

        /// <summary>
        /// Records a denied capability once per plugin/permission per minute so a chatty plugin
        /// cannot flood the log while operators still see what it tried to do.
        /// </summary>
        private void ReportDenial(string permission)
        {
            string key = PluginName + "|" + permission;
            long nowMs = Environment.TickCount64;

            lock (DenialSync)
            {
                if (DenialCooldownMs.TryGetValue(key, out long lastMs) && nowMs - lastMs < 60_000)
                    return;

                DenialCooldownMs[key] = nowMs;
                if (nowMs - _lastPruneMs >= 600_000)
                {
                    _lastPruneMs = nowMs;
                    foreach (string stale in DenialCooldownMs.Where(pair => nowMs - pair.Value >= 600_000)
                                 .Select(pair => pair.Key).ToArray())
                    {
                        DenialCooldownMs.Remove(stale);
                    }
                }
            }

            Log.Warn("Plugins", Denied(permission));
            AuditLog.Write($"plugin:{PluginName}", "permission-denied", permission);
        }
    }

    /// <summary>One backpack slot as seen by a plugin.</summary>
    public sealed class InventoryItemInfo
    {
        /// <summary>Zero-based slot index in the farmer's backpack.</summary>
        public int Slot { get; init; }

        /// <summary>Item id without the qualifier, e.g. <c>388</c>.</summary>
        public string ItemId { get; init; } = "";

        /// <summary>Qualified item id, e.g. <c>(O)388</c>.</summary>
        public string QualifiedId { get; init; } = "";

        public string Name { get; init; } = "";
        public int Stack { get; init; }

        /// <summary>0-4 (0 = normal quality).</summary>
        public int Quality { get; init; }
    }

    /// <summary>One active buff on a player.</summary>
    public sealed class BuffInfo
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public string Source { get; init; } = "";
        public int MillisecondsRemaining { get; init; }
        public int TotalMilliseconds { get; init; }

        /// <summary>Localized remaining-time text, e.g. <c>1h 20m</c>.</summary>
        public string TimeLeft { get; init; } = "";
    }

    /// <summary>One equipped item slot.</summary>
    public sealed class EquipmentInfo
    {
        public string Slot { get; init; } = "";
        public string ItemId { get; init; } = "";
        public string QualifiedId { get; init; } = "";
        public string Name { get; init; } = "";
    }

    /// <summary>One item id with a count, used for fish/mineral/recipe collections.</summary>
    public sealed class ItemCountInfo
    {
        public string ItemId { get; init; } = "";
        public string Name { get; init; } = "";
        public int Count { get; init; }

        /// <summary>Largest recorded size for fish entries; 0 for other collections.</summary>
        public int LargestSize { get; init; }
    }

    /// <summary>One NPC friendship as seen by a plugin.</summary>
    public sealed class FriendshipInfo
    {
        public string NpcName { get; init; } = "";
        public int Points { get; init; }
        public int Hearts { get; init; }
        public int GiftsThisWeek { get; init; }
        public int GiftsToday { get; init; }
        public bool TalkedToToday { get; init; }
        public string Status { get; init; } = "";
        public bool IsRoommate { get; init; }
    }

    /// <summary>Snapshot of the vanilla player statistics counters.</summary>
    public sealed class PlayerStatsInfo
    {
        public uint GiftsGiven { get; init; }
        public uint ItemsCrafted { get; init; }
        public uint ItemsCooked { get; init; }
        public uint ItemsShipped { get; init; }
        public uint ItemsForaged { get; init; }
        public uint MonstersKilled { get; init; }
        public uint QuestsCompleted { get; init; }
        public uint IndividualMoneyEarned { get; init; }

        /// <summary>All raw <c>stats</c> keys and values (includes monster-specific counters).</summary>
        public IReadOnlyDictionary<string, uint> All { get; init; } = new Dictionary<string, uint>();
    }

    /// <summary>A single farmhand as seen by a plugin.</summary>
    public interface IPlayer
    {
        string Name { get; }
        long Id { get; }
        bool IsOnline { get; }
        bool IsHost { get; }
        bool IsOperator { get; }

        /// <summary>Round-trip ping in milliseconds; -1 when offline or unknown.</summary>
        float Ping { get; }

        /// <summary>Remote IP address of the connection, empty when offline or unavailable.</summary>
        string Address { get; }

        string LocationName { get; }
        float TileX { get; }
        float TileY { get; }

        int Money { get; set; }
        int Stamina { get; set; }
        int MaxStamina { get; }
        int Health { get; set; }
        int MaxHealth { get; }
        bool IsExhausted { get; }
        bool IsInBed { get; }
        bool HasPassedOut { get; }
        int Level { get; }

        /// <summary>farming / mining / foraging / fishing / combat / luck (0 when unknown).</summary>
        int SkillLevel(string skill);

        /// <summary>Snapshots the backpack as <c>(O)388 x5</c> style entries.</summary>
        IReadOnlyList<string> Inventory { get; }

        /// <summary>Structured backpack snapshot, including empty-slot indices and quality.</summary>
        IReadOnlyList<InventoryItemInfo> InventoryItems { get; }

        /// <summary>Restores stamina and health and clears exhaustion. Requires <c>players</c>.</summary>
        string? Heal();

        /// <summary>Adds (or removes) personal money and returns null on success. Requires <c>players</c>.</summary>
        string? AdjustMoney(int delta);

        // ---------------------------------------------------------------- deep state

        IReadOnlyList<BuffInfo> Buffs { get; }
        string? AddBuff(string buffId);
        string? RemoveBuff(string buffId);
        string? ClearBuffs();

        IReadOnlyList<EquipmentInfo> Equipment { get; }
        string? Equip(string slot, string itemId);

        IReadOnlyList<int> Professions { get; }
        bool HasProfession(int professionId);
        int SkillExperience(string skill);

        PlayerStatsInfo Stats { get; }

        IReadOnlyList<string> MailReceived { get; }
        IReadOnlyList<string> Mailbox { get; }

        /// <summary>Every fish this farmhand has caught, with count and largest size.</summary>
        IReadOnlyList<ItemCountInfo> FishCaught { get; }

        /// <summary>Minerals donated/collected as recorded by the vanilla collections tab.</summary>
        IReadOnlyList<ItemCountInfo> MineralsFound { get; }

        /// <summary>Cooking recipes this farmhand has cooked at least once.</summary>
        IReadOnlyList<ItemCountInfo> RecipesCooked { get; }

        /// <summary>Vanilla achievement ids unlocked by this farmhand.</summary>
        IReadOnlyList<int> Achievements { get; }

        /// <summary>All NPC friendships with points, hearts and gift counters.</summary>
        IReadOnlyList<FriendshipInfo> Friendships { get; }

        /// <summary>Spouse or roommate name; empty when unmarried.</summary>
        string? Spouse { get; }
        bool IsMarried { get; }
        bool IsDating(string npcName);
        int DeepestMineLevel { get; }
        FriendshipInfo? GetFriendship(string npcName);
        bool HasReceivedMail(string mailId);
        bool HasMailInMailbox(string mailId);

        string? Message(string text);
        string? Kick(string reason = "");
        string? Teleport(float tileX, float tileY);
        string? TeleportTo(string locationName, float tileX, float tileY);

        /// <summary>
        /// Gives items. The host's inventory is written directly; for remote farmhands the item is
        /// dropped at their feet instead, because a vanilla client owns its inventory and ignores
        /// server-side inserts. Requires <c>players</c>.
        /// </summary>
        string? GiveItem(string itemId, int count = 1, int quality = 0);

        /// <summary>Counts items in the server-side copy of the backpack.</summary>
        int CountItem(string itemId);

        /// <summary>
        /// Removes items from the server-side copy. A remote client owns its inventory and may
        /// overwrite the change, so this is only reliable for the host. Requires <c>players</c>.
        /// </summary>
        int RemoveItem(string itemId, int count = 1);

        /// <summary>
        /// Writes an item into one backpack slot (<paramref name="count"/> 0 clears it). Only the
        /// server-side copy is changed; remote clients own their inventory. Requires <c>players</c>.
        /// </summary>
        string? SetInventorySlot(int slot, string itemId, int count = 1, int quality = 0);

        /// <summary>Clears one backpack slot on the server-side copy. Requires <c>players</c>.</summary>
        string? ClearInventorySlot(int slot);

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

        /// <summary>Every farmhand in the save, including offline ones.</summary>
        IReadOnlyList<IPlayer> All { get; }

        int Count { get; }

        IPlayer? Find(string nameOrId);
        IPlayer? Find(long id);
        bool IsOnline(string nameOrId);
        bool IsOperator(string nameOrId);
        IReadOnlyList<string> Operators { get; }

        /// <summary>Kicks every player matching <paramref name="nameOrId"/>.</summary>
        string? Kick(string nameOrId, string reason = "");

        // ---------------------------------------------------------------- team wallet

        /// <summary>Shared team money (the only wallet when separate wallets are disabled).</summary>
        int TeamMoney { get; set; }

        /// <summary>True when every farmhand has an individual wallet.</summary>
        bool UseSeparateWallets { get; }

        /// <summary>Lifetime money earned by the team, as tracked by the save.</summary>
        long TotalMoneyEarned { get; }

        /// <summary>Individual wallet of a farmhand; the team wallet in shared mode.</summary>
        int GetIndividualMoney(IPlayer player);

        /// <summary>Sets a farmhand's individual wallet. Requires <c>players</c>.</summary>
        string? SetIndividualMoney(IPlayer player, int amount);

        /// <summary>Adds (or removes) team money; returns the new balance. Requires <c>players</c>.</summary>
        int AdjustTeamMoney(int delta);

        /// <summary>Adds (or removes) a farmhand's wallet. Requires <c>players</c>.</summary>
        string? AdjustIndividualMoney(IPlayer player, int delta);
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

        public IReadOnlyList<IPlayer> All
        {
            get
            {
                var players = new List<IPlayer>();
                foreach (Farmer farmer in Game1.getAllFarmers())
                {
                    if (farmer != null)
                    {
                        players.Add(new PluginPlayer(this, _access, farmer.UniqueMultiplayerID,
                            farmer.Name, farmer.IsMainPlayer));
                    }
                }
                return players;
            }
        }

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
            if (Game1.otherFarmers == null)
                return null;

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

        public bool IsOnline(string nameOrId) => Find(nameOrId)?.IsOnline == true;

        public bool IsOperator(string nameOrId)
        {
            IPlayer? player = Find(nameOrId);
            if (player != null)
                return OpStore.IsOp(player.Name, player.Id);
            return OpStore.IsOpName(nameOrId ?? "");
        }

        public IReadOnlyList<string> Operators =>
            OpStore.Entries.Select(entry => entry.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();

        public string? Kick(string nameOrId, string reason = "")
        {
            IPlayer? player = Find(nameOrId);
            return player == null ? $"找不到在线玩家 '{nameOrId}'。" : player.Kick(reason);
        }

        // ---------------------------------------------------------------- team wallet

        private static FarmerTeam? Team()
        {
            try { return Game1.player?.team; }
            catch { return null; }
        }

        public int TeamMoney
        {
            get
            {
                FarmerTeam? team = Team();
                return team == null ? 0 : team.money.Value;
            }
            set
            {
                if (!_access.Has(PluginPermissions.Players))
                {
                    Log.Warn("Plugins", _access.Denied(PluginPermissions.Players));
                    return;
                }

                FarmerTeam? team = Team();
                if (team == null)
                    return;

                team.money.Value = Math.Max(0, value);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public bool UseSeparateWallets => Team()?.useSeparateWallets.Value ?? false;

        public long TotalMoneyEarned
        {
            get
            {
                FarmerTeam? team = Team();
                if (team == null)
                    return 0;
                try { return team.totalMoneyEarned.Value; }
                catch { return 0; }
            }
        }

        public int GetIndividualMoney(IPlayer player)
        {
            FarmerTeam? team = Team();
            Farmer? farmer = ResolveFarmer(player);
            return team == null || farmer == null ? 0 : team.GetIndividualMoney(farmer);
        }

        public string? SetIndividualMoney(IPlayer player, int amount)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            FarmerTeam? team = Team();
            Farmer? farmer = ResolveFarmer(player);
            if (team == null || farmer == null)
                return $"找不到玩家 '{player?.Name}'。";
            if (!team.useSeparateWallets.Value)
                return "当前存档使用共享钱包，请改用 TeamMoney / AdjustTeamMoney。";

            team.SetIndividualMoney(farmer, Math.Max(0, amount));
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        private static Farmer? ResolveFarmer(IPlayer? player)
        {
            if (player == null)
                return null;

            Farmer? farmer = PluginPlayers.Resolve(player.Id);
            return farmer ?? PluginPlayers.ResolveByName(player.Name);
        }

        public int AdjustTeamMoney(int delta)
        {
            FarmerTeam? team = Team();
            if (team == null)
                return 0;

            if (!_access.Has(PluginPermissions.Players))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.Players));
                return team.money.Value;
            }

            team.money.Value = Math.Max(0, team.money.Value + delta);
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return team.money.Value;
        }

        public string? AdjustIndividualMoney(IPlayer player, int delta)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            FarmerTeam? team = Team();
            Farmer? farmer = ResolveFarmer(player);
            if (team == null || farmer == null)
                return $"找不到玩家 '{player?.Name}'。";
            if (!team.useSeparateWallets.Value)
                return "当前存档使用共享钱包，请改用 TeamMoney / AdjustTeamMoney。";

            team.SetIndividualMoney(farmer, Math.Max(0, team.GetIndividualMoney(farmer) + delta));
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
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
        public bool IsOnline
        {
            get
            {
                if (IsHost)
                    return PluginPlayerService.SafeHost() != null;
                return Game1.otherFarmers != null && Game1.otherFarmers.ContainsKey(_id);
            }
        }
        public bool IsOperator => OpStore.IsOp(Name, _id);

        public float Ping
        {
            get
            {
                try { return Program.ActiveServer?.getPingToClient(_id) ?? -1f; }
                catch { return -1f; }
            }
        }

        public string Address
        {
            get
            {
                try
                {
                    HeadlessGameServer? server = Program.ActiveServer;
                    if (server != null &&
                        server.ActivePeers.TryGetValue(_id, out var connection) &&
                        connection.RemoteEndPoint != null)
                    {
                        return connection.RemoteEndPoint.Address.ToString();
                    }
                }
                catch
                {
                    // The connection may disappear between the lookup and the address read.
                }
                return "";
            }
        }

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
                return farmer == null || Game1.player?.team == null
                    ? 0
                    : Game1.player.team.GetIndividualMoney(farmer);
            }
            set
            {
                if (!_access.Has(PluginPermissions.Players))
                    return;

                Farmer? farmer = Resolve();
                FarmerTeam? team = Game1.player?.team;
                if (farmer == null || team == null)
                    return;

                if (team.useSeparateWallets.Value)
                    team.SetIndividualMoney(farmer, Math.Max(0, value));
                else
                    team.money.Value = Math.Max(0, value);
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

        public int Health
        {
            get => Resolve()?.health ?? 0;
            set
            {
                if (!_access.Has(PluginPermissions.Players))
                    return;

                Farmer? farmer = Resolve();
                if (farmer == null)
                    return;
                farmer.health = Math.Clamp(value, 0, farmer.maxHealth);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public int MaxHealth => Resolve()?.maxHealth ?? 0;

        public bool IsExhausted => Resolve()?.exhausted.Value ?? false;

        public string? Heal()
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            if (farmer == null)
                return $"找不到在线玩家 '{Name}'。";

            farmer.stamina = farmer.MaxStamina;
            farmer.health = farmer.maxHealth;
            farmer.exhausted.Value = false;
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        public string? AdjustMoney(int delta)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            FarmerTeam? team = Game1.player?.team;
            if (farmer == null || team == null)
                return $"找不到在线玩家 '{Name}'。";

            if (team.useSeparateWallets.Value)
                team.SetIndividualMoney(farmer, Math.Max(0, team.GetIndividualMoney(farmer) + delta));
            else
                team.money.Value = Math.Max(0, team.money.Value + delta);
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        public bool IsInBed => Resolve()?.isInBed.Value ?? false;
        public bool HasPassedOut => Resolve()?.passedOut ?? false;

        public IReadOnlyList<BuffInfo> Buffs
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.buffs?.AppliedBuffs == null)
                    return Array.Empty<BuffInfo>();

                var entries = new List<BuffInfo>();
                foreach (Buff buff in farmer.buffs.AppliedBuffs.Values)
                {
                    if (buff == null)
                        continue;
                    entries.Add(new BuffInfo
                    {
                        Id = buff.id ?? "",
                        Name = buff.displayName ?? "",
                        Description = buff.description ?? "",
                        Source = buff.displaySource ?? "",
                        MillisecondsRemaining = buff.millisecondsDuration,
                        TotalMilliseconds = buff.totalMillisecondsDuration,
                        TimeLeft = buff.getTimeLeft() ?? ""
                    });
                }
                return entries;
            }
        }

        public string? AddBuff(string buffId)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            if (farmer == null)
                return $"找不到在线玩家 '{Name}'。";
            if (string.IsNullOrWhiteSpace(buffId))
                return "需要 buff id。";

            try
            {
                farmer.applyBuff(buffId.Trim());
                if (!farmer.hasBuff(buffId.Trim()))
                    return $"未知 buff id：{buffId}。";
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return null;
            }
            catch (Exception ex)
            {
                return $"添加 buff 失败：{ex.Message}";
            }
        }

        public string? RemoveBuff(string buffId)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            if (farmer == null)
                return $"找不到在线玩家 '{Name}'。";
            if (string.IsNullOrWhiteSpace(buffId))
                return "需要 buff id。";

            try
            {
                string id = buffId.Trim();
                if (!farmer.hasBuff(id))
                    return $"玩家当前没有 buff '{id}'。";

                farmer.buffs.Remove(id);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return null;
            }
            catch (Exception ex)
            {
                return $"移除 buff 失败：{ex.Message}";
            }
        }

        public string? ClearBuffs()
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            if (farmer == null)
                return $"找不到在线玩家 '{Name}'。";

            farmer.ClearBuffs();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        public IReadOnlyList<EquipmentInfo> Equipment
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer == null)
                    return Array.Empty<EquipmentInfo>();

                var entries = new List<EquipmentInfo>();
                AddEquipment(entries, "hat", farmer.hat.Value);
                AddEquipment(entries, "shirt", farmer.shirtItem.Value);
                AddEquipment(entries, "pants", farmer.pantsItem.Value);
                AddEquipment(entries, "boots", farmer.boots.Value);
                AddEquipment(entries, "ring1", farmer.leftRing.Value);
                AddEquipment(entries, "ring2", farmer.rightRing.Value);
                for (int i = 0; i < farmer.trinketItems.Count; i++)
                    AddEquipment(entries, $"trinket{i + 1}", farmer.trinketItems[i]);
                return entries;
            }
        }

        private static void AddEquipment(List<EquipmentInfo> entries, string slot, Item? item)
        {
            if (item == null)
                return;
            entries.Add(new EquipmentInfo
            {
                Slot = slot,
                ItemId = item.ItemId,
                QualifiedId = item.QualifiedItemId,
                Name = item.DisplayName
            });
        }

        public string? Equip(string slot, string itemId)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            if (farmer == null)
                return $"找不到在线玩家 '{Name}'。";

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            Item? item = ItemRegistry.Create(qualified, 1, 0, true);
            if (item == null)
                return $"未知物品 ID：{itemId}。";

            switch ((slot ?? "").Trim().ToLowerInvariant())
            {
                case "hat":
                    if (item is not Hat hat)
                        return $"'{itemId}' 不是帽子。";
                    farmer.hat.Value = hat;
                    break;
                case "shirt":
                    if (item is not Clothing shirt)
                        return $"'{itemId}' 不是上衣。";
                    farmer.shirtItem.Value = shirt;
                    break;
                case "pants":
                    if (item is not Clothing pants)
                        return $"'{itemId}' 不是裤子。";
                    farmer.pantsItem.Value = pants;
                    break;
                case "boots":
                    if (item is not Boots boots)
                        return $"'{itemId}' 不是靴子。";
                    farmer.boots.Value = boots;
                    break;
                case "ring1" or "leftring":
                    if (item is not Ring leftRing)
                        return $"'{itemId}' 不是戒指。";
                    farmer.leftRing.Value = leftRing;
                    break;
                case "ring2" or "rightring":
                    if (item is not Ring rightRing)
                        return $"'{itemId}' 不是戒指。";
                    farmer.rightRing.Value = rightRing;
                    break;
                default:
                    return "槽位需为 hat / shirt / pants / boots / ring1 / ring2。";
            }

            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        public IReadOnlyList<int> Professions
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.professions == null)
                    return Array.Empty<int>();
                return farmer.professions.ToArray();
            }
        }

        public bool HasProfession(int professionId) => Resolve()?.professions?.Contains(professionId) ?? false;

        public int SkillExperience(string skill)
        {
            Farmer? farmer = Resolve();
            if (farmer?.experiencePoints == null)
                return 0;

            int index = (skill ?? "").Trim().ToLowerInvariant() switch
            {
                "farming" or "耕种" => 0,
                "mining" or "采矿" => 1,
                "foraging" or "觅食" => 2,
                "fishing" or "钓鱼" => 3,
                "combat" or "战斗" => 4,
                "luck" or "幸运" => 5,
                _ => -1
            };
            return index < 0 || index >= farmer.experiencePoints.Length ? 0 : farmer.experiencePoints[index];
        }

        public PlayerStatsInfo Stats
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.stats == null)
                    return new PlayerStatsInfo();

                var all = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var pair in farmer.stats.Values)
                        all[pair.Key] = pair.Value;
                }
                catch
                {
                    // Older saves may not expose every counter; keep the typed fields below.
                }

                return new PlayerStatsInfo
                {
                    GiftsGiven = farmer.stats.GiftsGiven,
                    ItemsCrafted = farmer.stats.ItemsCrafted,
                    ItemsCooked = farmer.stats.ItemsCooked,
                    ItemsShipped = farmer.stats.ItemsShipped,
                    ItemsForaged = farmer.stats.ItemsForaged,
                    MonstersKilled = farmer.stats.MonstersKilled,
                    QuestsCompleted = farmer.stats.QuestsCompleted,
                    IndividualMoneyEarned = farmer.stats.IndividualMoneyEarned,
                    All = all
                };
            }
        }

        public IReadOnlyList<string> MailReceived
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.mailReceived == null)
                    return Array.Empty<string>();
                return farmer.mailReceived.ToArray();
            }
        }

        public IReadOnlyList<string> Mailbox
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.mailbox == null)
                    return Array.Empty<string>();
                return farmer.mailbox.ToArray();
            }
        }

        public IReadOnlyList<ItemCountInfo> FishCaught
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.fishCaught == null)
                    return Array.Empty<ItemCountInfo>();

                var entries = new List<ItemCountInfo>();
                foreach (KeyValuePair<string, int[]> pair in farmer.fishCaught.Pairs)
                {
                    int count = pair.Value != null && pair.Value.Length > 0 ? pair.Value[0] : 0;
                    int largest = pair.Value != null && pair.Value.Length > 1 ? pair.Value[1] : 0;
                    entries.Add(new ItemCountInfo
                    {
                        ItemId = pair.Key,
                        Name = ResolveItemName(pair.Key),
                        Count = count,
                        LargestSize = largest
                    });
                }
                return entries
                    .OrderByDescending(entry => entry.Count)
                    .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public IReadOnlyList<ItemCountInfo> MineralsFound => CollectionSnapshot(
            Resolve()?.mineralsFound);

        public IReadOnlyList<ItemCountInfo> RecipesCooked => CollectionSnapshot(
            Resolve()?.recipesCooked);

        private static IReadOnlyList<ItemCountInfo> CollectionSnapshot(
            StardewValley.Network.NetStringDictionary<int, Netcode.NetInt>? source)
        {
            if (source == null)
                return Array.Empty<ItemCountInfo>();

            var entries = new List<ItemCountInfo>();
            foreach (KeyValuePair<string, int> pair in source.Pairs)
            {
                entries.Add(new ItemCountInfo
                {
                    ItemId = pair.Key,
                    Name = ResolveItemName(pair.Key),
                    Count = pair.Value
                });
            }
            return entries
                .OrderByDescending(entry => entry.Count)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static string ResolveItemName(string itemId)
        {
            try
            {
                string qualified = PluginGameActions.NormalizeItemId(itemId);
                return ItemRegistry.Create(qualified, 1, 0, true).DisplayName;
            }
            catch
            {
                return itemId;
            }
        }

        public IReadOnlyList<int> Achievements
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.achievements == null)
                    return Array.Empty<int>();
                return farmer.achievements.OrderBy(value => value).ToArray();
            }
        }

        public IReadOnlyList<FriendshipInfo> Friendships
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.friendshipData == null)
                    return Array.Empty<FriendshipInfo>();

                var entries = new List<FriendshipInfo>();
                foreach (KeyValuePair<string, Friendship> pair in farmer.friendshipData.Pairs)
                {
                    Friendship friendship = pair.Value;
                    if (friendship == null)
                        continue;
                    entries.Add(DescribeFriendship(pair.Key, friendship));
                }
                return entries
                    .OrderByDescending(entry => entry.Points)
                    .ThenBy(entry => entry.NpcName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public string? Spouse => Resolve()?.spouse;
        public bool IsMarried => Resolve()?.isMarriedOrRoommates() ?? false;

        public bool IsDating(string npcName)
        {
            Farmer? farmer = Resolve();
            if (farmer?.friendshipData == null || string.IsNullOrWhiteSpace(npcName))
                return false;
            return farmer.friendshipData.TryGetValue(npcName, out Friendship? friendship) &&
                   friendship != null && friendship.IsDating();
        }

        public int DeepestMineLevel => Resolve()?.deepestMineLevel ?? 0;

        public FriendshipInfo? GetFriendship(string npcName)
        {
            Farmer? farmer = Resolve();
            if (farmer?.friendshipData == null || string.IsNullOrWhiteSpace(npcName))
                return null;
            return farmer.friendshipData.TryGetValue(npcName, out Friendship? friendship) && friendship != null
                ? DescribeFriendship(npcName, friendship)
                : null;
        }

        public bool HasReceivedMail(string mailId) =>
            !string.IsNullOrWhiteSpace(mailId) && (Resolve()?.mailReceived?.Contains(mailId) ?? false);

        public bool HasMailInMailbox(string mailId) =>
            !string.IsNullOrWhiteSpace(mailId) && (Resolve()?.mailbox?.Contains(mailId) ?? false);

        private static FriendshipInfo DescribeFriendship(string npcName, Friendship friendship) => new()
        {
            NpcName = npcName,
            Points = friendship.Points,
            Hearts = Math.Max(0, friendship.Points) / 250,
            GiftsThisWeek = friendship.GiftsThisWeek,
            GiftsToday = friendship.GiftsToday,
            TalkedToToday = friendship.TalkedToToday,
            Status = friendship.Status.ToString(),
            IsRoommate = friendship.IsRoommate()
        };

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

        public IReadOnlyList<InventoryItemInfo> InventoryItems
        {
            get
            {
                Farmer? farmer = Resolve();
                if (farmer?.Items == null)
                    return Array.Empty<InventoryItemInfo>();

                var entries = new List<InventoryItemInfo>();
                for (int slot = 0; slot < farmer.Items.Count; slot++)
                {
                    Item? item = farmer.Items[slot];
                    if (item == null)
                        continue;

                    entries.Add(new InventoryItemInfo
                    {
                        Slot = slot,
                        ItemId = item.ItemId,
                        QualifiedId = item.QualifiedItemId,
                        Name = item.DisplayName,
                        Stack = item.Stack,
                        Quality = item.Quality
                    });
                }
                return entries;
            }
        }

        public string? Message(string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return _access.Denied(PluginPermissions.Chat);
            if (!PluginRateLimiter.Allow(_access.PluginName, "chat", ServerConfig.Current.Plugins.ChatsPerMinute))
                return "插件聊天频率超限。";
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

        public string? SetInventorySlot(int slot, string itemId, int count = 1, int quality = 0)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            Farmer? farmer = Resolve();
            if (farmer?.Items == null)
                return $"找不到在线玩家 '{Name}'。";
            if (slot < 0 || slot >= farmer.Items.Count)
                return $"槽位 {slot} 超出范围（0-{farmer.Items.Count - 1}）。";

            if (count <= 0 || string.IsNullOrWhiteSpace(itemId))
            {
                farmer.Items[slot] = null;
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return null;
            }

            Item? item = ItemRegistry.Create(PluginGameActions.NormalizeItemId(itemId), count, quality, true);
            if (item == null)
                return $"未知物品 ID：{itemId}。";

            farmer.Items[slot] = item;
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        public string? ClearInventorySlot(int slot) => SetInventorySlot(slot, "", 0);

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

            Farmer? online = Program.TryFindFarmerById(id, out _, out Farmer? farmer) ? farmer : null;
            if (online != null)
                return online;

            // IPlayerService.All includes offline farmhands; resolve them from the save too.
            foreach (Farmer candidate in Game1.getAllFarmers())
            {
                if (candidate != null && candidate.UniqueMultiplayerID == id)
                    return candidate;
            }
            return null;
        }

        public static Farmer? ResolveByName(string nameOrId)
        {
            string value = (nameOrId ?? "").Trim();
            if (value.Length == 0)
                return null;

            if (long.TryParse(value, out long id))
            {
                Farmer? byId = Resolve(id);
                if (byId != null)
                    return byId;
            }

            foreach (Farmer farmer in Game1.getAllFarmers())
            {
                if (farmer != null && string.Equals(farmer.Name, value, StringComparison.OrdinalIgnoreCase))
                    return farmer;
            }
            return null;
        }
    }
}
