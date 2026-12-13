#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Monsters;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace ValleyRain
{
    /// <summary>Entity kind names used by <see cref="IEntityService"/>.</summary>
    public static class EntityKinds
    {
        public const string Player = "player";
        public const string Npc = "npc";
        public const string Monster = "monster";
        public const string Animal = "animal";
    }

    /// <summary>One live game entity (farmer, NPC, monster or farm animal).</summary>
    public sealed class EntityInfo
    {
        /// <summary>Stable-ish id: <c>player:&lt;id&gt;</c>, <c>npc:&lt;name&gt;</c>, <c>monster:&lt;location&gt;:&lt;x&gt;,&lt;y&gt;</c> or <c>animal:&lt;id&gt;</c>.</summary>
        public string Id { get; init; } = "";

        public string Kind { get; init; } = "";
        public string Name { get; init; } = "";
        public string Location { get; init; } = "";
        public float TileX { get; init; }
        public float TileY { get; init; }

        public int Health { get; init; }
        public int MaxHealth { get; init; }
        public bool IsAlive { get; init; }
        public bool IsOnline { get; init; }
    }

    /// <summary>Unified read-only view over farmers, NPCs, monsters and animals.</summary>
    public interface IEntityService
    {
        IReadOnlyList<EntityInfo> All { get; }
        IReadOnlyList<EntityInfo> In(string locationName);
        IReadOnlyList<EntityInfo> OfKind(string kind);
        EntityInfo? Find(string id);
        int Count { get; }
    }

    /// <summary>One item inside a container.</summary>
    public sealed class ContainerItemInfo
    {
        public int Slot { get; init; }
        public string ItemId { get; init; } = "";
        public string QualifiedId { get; init; } = "";
        public string Name { get; init; } = "";
        public int Stack { get; init; }
        public int Quality { get; init; }
    }

    /// <summary>One chest/container in a location.</summary>
    public sealed class ContainerInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string Kind { get; init; } = "chest";
        public int SlotCount { get; init; }
        public int ItemCount { get; init; }
        public IReadOnlyList<ContainerItemInfo> Items { get; init; } = Array.Empty<ContainerItemInfo>();
    }

    /// <summary>Read/write access to chest contents. Writes require <c>world</c>.</summary>
    public interface IContainerService
    {
        IReadOnlyList<ContainerInfo> All(string? locationName = null);
        ContainerInfo? Get(string locationName, int tileX, int tileY);
        IReadOnlyList<ContainerItemInfo> Items(string locationName, int tileX, int tileY);

        string? SetItem(string locationName, int tileX, int tileY, int slot,
            string itemId, int count = 1, int quality = 0);
        string? ClearItem(string locationName, int tileX, int tileY, int slot);
        string? AddItem(string locationName, int tileX, int tileY,
            string itemId, int count = 1, int quality = 0);
        int RemoveItem(string locationName, int tileX, int tileY, string itemId, int count = 1);

        /// <summary>Creates an empty chest on an empty tile. Requires <c>world</c>.</summary>
        string? CreateChest(string locationName, int tileX, int tileY);
    }

    /// <summary>Server-side network view and player-directed messaging.</summary>
    public interface INetworkService
    {
        IReadOnlyList<ServerPeerInfo> Peers { get; }
        double SentKBps { get; }
        double ReceivedKBps { get; }

        bool IsOnline(string nameOrId);
        float GetPing(string nameOrId);
        string? Send(string player, string text);
        int Broadcast(string text);
        string? Kick(string player, string reason = "");
    }

    /// <summary>Multiple JSON configuration files under <c>plugins/&lt;name&gt;/config/</c>.</summary>
    public interface IConfigService
    {
        IReadOnlyList<string> Names { get; }
        bool Exists(string name);
        T Load<T>(string name, T defaults) where T : class;
        bool Save<T>(string name, T value) where T : class;
        bool Delete(string name);
    }

    /// <summary>Arguments passed to <see cref="IPluginHooks.OnTick"/> handlers.</summary>
    public sealed class TickEventArgs
    {
        public long Tick { get; init; }
        public long ElapsedMilliseconds { get; init; }
    }

    /// <summary>Low-level hooks: simulation ticks, raw packet observation and custom events.</summary>
    public interface IPluginHooks
    {
        /// <summary>
        /// Runs on the simulation thread every <paramref name="intervalTicks"/> simulation ticks.
        /// Keep handlers short; heavy work should be moved to <see cref="ISchedulerService"/>.
        /// </summary>
        IDisposable OnTick(Action<TickEventArgs> handler, int intervalTicks = 1,
            EventPriority priority = EventPriority.Normal);

        /// <summary>Observes incoming multiplayer packets. Read-only; cannot cancel protocol packets.</summary>
        IDisposable OnPacketReceived(Action<PacketReceivedEventArgs> handler,
            EventPriority priority = EventPriority.Normal, bool ignoreCancelled = false);

        /// <summary>Publishes a custom event to every subscriber in the process.</summary>
        void Publish<T>(T args) where T : class;
    }

    /// <summary>API capability and version negotiation for this plugin.</summary>
    public interface ICompatibilityService
    {
        int ApiVersion { get; }
        int MinimumSupported { get; }
        bool IsDeprecated { get; }
        IReadOnlyList<string> Features { get; }
        bool Supports(string feature);

        /// <summary>Throws when the running host does not provide <paramref name="feature"/>.</summary>
        void Require(string feature);
    }

    /// <summary>Advanced API layer for large plugins; basic services remain on <see cref="IPluginContext"/>.</summary>
    public interface IAdvancedPluginApi
    {
        IEntityService Entities { get; }
        IContainerService Containers { get; }
        INetworkService Network { get; }
        IConfigService Config { get; }
        IPluginHooks Hooks { get; }
    }

    // ------------------------------------------------------------------ implementations

    internal sealed class PluginAdvancedApi : IAdvancedPluginApi, IDisposable
    {
        public PluginAdvancedApi(
            string pluginName,
            PluginAccess access,
            PluginManifest manifest,
            string pluginDirectory,
            IPlayerService players,
            PluginEvents events)
        {
            Entities = new PluginEntityService();
            Containers = new PluginContainerService(access);
            Network = new PluginNetworkService(access, players);
            Config = new PluginConfigService(pluginDirectory);
            Hooks = new PluginHookService(pluginName, events);
            Compatibility = new PluginCompatibilityService(manifest);
        }

        public IEntityService Entities { get; }
        public IContainerService Containers { get; }
        public INetworkService Network { get; }
        public IConfigService Config { get; }
        public PluginHookService Hooks { get; }
        public PluginCompatibilityService Compatibility { get; }

        IPluginHooks IAdvancedPluginApi.Hooks => Hooks;

        public void Dispose() => Hooks.Dispose();
    }

    internal sealed class PluginEntityService : IEntityService
    {
        public IReadOnlyList<EntityInfo> All
        {
            get
            {
                var entities = new List<EntityInfo>();
                CollectFarmers(entities);
                CollectCharacters(entities);
                CollectAnimals(entities);
                return entities
                    .OrderBy(entity => entity.Kind, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entity => entity.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public IReadOnlyList<EntityInfo> In(string locationName)
        {
            string query = (locationName ?? "").Trim();
            return string.IsNullOrEmpty(query)
                ? Array.Empty<EntityInfo>()
                : All.Where(entity =>
                    string.Equals(entity.Location, query, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        public IReadOnlyList<EntityInfo> OfKind(string kind) =>
            string.IsNullOrWhiteSpace(kind)
                ? Array.Empty<EntityInfo>()
                : All.Where(entity => string.Equals(entity.Kind, kind, StringComparison.OrdinalIgnoreCase)).ToArray();

        public EntityInfo? Find(string id) =>
            string.IsNullOrWhiteSpace(id)
                ? null
                : All.FirstOrDefault(entity =>
                    string.Equals(entity.Id, id, StringComparison.OrdinalIgnoreCase));

        public int Count => All.Count;

        private static void CollectFarmers(List<EntityInfo> entities)
        {
            try
            {
                foreach (Farmer farmer in Game1.getAllFarmers())
                {
                    if (farmer == null)
                        continue;

                    bool online = farmer.IsMainPlayer
                        ? Game1.player != null
                        : Game1.otherFarmers?.ContainsKey(farmer.UniqueMultiplayerID) == true;

                    entities.Add(new EntityInfo
                    {
                        Id = "player:" + farmer.UniqueMultiplayerID,
                        Kind = EntityKinds.Player,
                        Name = farmer.Name,
                        Location = farmer.currentLocation?.NameOrUniqueName ?? "",
                        TileX = farmer.Position.X / 64f,
                        TileY = farmer.Position.Y / 64f,
                        Health = farmer.health,
                        MaxHealth = farmer.maxHealth,
                        IsAlive = farmer.health > 0,
                        IsOnline = online
                    });
                }
            }
            catch
            {
                // Saves without loaded farmhands simply have no player entities.
            }
        }

        private static void CollectCharacters(List<EntityInfo> entities)
        {
            foreach (GameLocation location in Game1.locations)
            {
                if (location?.characters == null)
                    continue;

                foreach (NPC character in location.characters)
                {
                    if (character == null)
                        continue;

                    if (character is Monster monster)
                    {
                        int tileX = (int)(monster.Position.X / 64f);
                        int tileY = (int)(monster.Position.Y / 64f);
                        entities.Add(new EntityInfo
                        {
                            Id = $"monster:{location.NameOrUniqueName}:{tileX},{tileY}",
                            Kind = EntityKinds.Monster,
                            Name = monster.Name,
                            Location = location.NameOrUniqueName,
                            TileX = monster.Position.X / 64f,
                            TileY = monster.Position.Y / 64f,
                            Health = monster.Health,
                            MaxHealth = monster.MaxHealth,
                            IsAlive = monster.Health > 0
                        });
                        continue;
                    }

                    entities.Add(new EntityInfo
                    {
                        Id = "npc:" + character.Name,
                        Kind = EntityKinds.Npc,
                        Name = character.Name,
                        Location = location.NameOrUniqueName,
                        TileX = character.Position.X / 64f,
                        TileY = character.Position.Y / 64f,
                        IsAlive = true
                    });
                }
            }
        }

        private static void CollectAnimals(List<EntityInfo> entities)
        {
            foreach (GameLocation location in AnimalLocations())
            {
                if (location?.animals == null)
                    continue;

                foreach (FarmAnimal animal in location.animals.Values)
                {
                    if (animal == null)
                        continue;

                    entities.Add(new EntityInfo
                    {
                        Id = "animal:" + animal.myID.Value,
                        Kind = EntityKinds.Animal,
                        Name = animal.displayName ?? animal.Name ?? "",
                        Location = location.NameOrUniqueName,
                        TileX = animal.Position.X / 64f,
                        TileY = animal.Position.Y / 64f,
                        Health = animal.health.Value,
                        MaxHealth = animal.health.Value,
                        IsAlive = true
                    });
                }
            }
        }

        private static IEnumerable<GameLocation> AnimalLocations()
        {
            var seen = new HashSet<GameLocation>();
            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;
                if (seen.Add(location))
                    yield return location;

                foreach (Building building in location.buildings)
                {
                    GameLocation? indoors = null;
                    try { indoors = building?.GetIndoors(); }
                    catch { }
                    if (indoors != null && seen.Add(indoors))
                        yield return indoors;
                }
            }
        }
    }

    internal sealed class PluginContainerService : IContainerService
    {
        private readonly PluginAccess _access;

        public PluginContainerService(PluginAccess access)
        {
            _access = access;
        }

        public IReadOnlyList<ContainerInfo> All(string? locationName = null)
        {
            var containers = new List<ContainerInfo>();
            foreach (GameLocation location in Game1.locations)
            {
                if (location?.objects == null)
                    continue;
                if (!string.IsNullOrWhiteSpace(locationName) &&
                    !string.Equals(location.NameOrUniqueName, locationName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(location.Name, locationName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (Chest chest in location.objects.Values.OfType<Chest>())
                {
                    if (chest != null)
                        containers.Add(Describe(location, chest));
                }
            }
            return containers;
        }

        public ContainerInfo? Get(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            Chest? chest = FindChest(location, tileX, tileY);
            return location == null || chest == null ? null : Describe(location, chest);
        }

        public IReadOnlyList<ContainerItemInfo> Items(string locationName, int tileX, int tileY) =>
            Get(locationName, tileX, tileY)?.Items ?? Array.Empty<ContainerItemInfo>();

        public string? SetItem(string locationName, int tileX, int tileY, int slot,
            string itemId, int count = 1, int quality = 0)
        {
            if (!HasWritePermission())
                return _access.Denied(PluginPermissions.World);

            Chest? chest = FindChest(Game1.getLocationFromName(locationName), tileX, tileY);
            if (chest == null)
                return $"({tileX},{tileY}) 没有箱子。";
            if (!EnsureCapacity(chest, slot))
                return $"槽位 {slot} 超出范围。";

            if (count <= 0 || string.IsNullOrWhiteSpace(itemId))
            {
                chest.Items[slot] = null;
                Sync();
                return null;
            }

            Item? item = ItemRegistry.Create(PluginGameActions.NormalizeItemId(itemId), count, quality, true);
            if (item == null)
                return $"未知物品 ID：{itemId}。";

            chest.Items[slot] = item;
            Sync();
            return null;
        }

        public string? ClearItem(string locationName, int tileX, int tileY, int slot) =>
            SetItem(locationName, tileX, tileY, slot, "", 0);

        public string? AddItem(string locationName, int tileX, int tileY,
            string itemId, int count = 1, int quality = 0)
        {
            if (!HasWritePermission())
                return _access.Denied(PluginPermissions.World);
            if (count <= 0)
                return "数量必须大于 0。";

            Chest? chest = FindChest(Game1.getLocationFromName(locationName), tileX, tileY);
            if (chest == null)
                return $"({tileX},{tileY}) 没有箱子。";

            EnsureCapacity(chest, 35);
            int slot = -1;
            for (int i = 0; i < chest.Items.Count; i++)
            {
                if (chest.Items[i] == null)
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
                return "箱子已满。";

            Item? item = ItemRegistry.Create(PluginGameActions.NormalizeItemId(itemId), count, quality, true);
            if (item == null)
                return $"未知物品 ID：{itemId}。";

            chest.Items[slot] = item;
            Sync();
            return null;
        }

        public int RemoveItem(string locationName, int tileX, int tileY, string itemId, int count = 1)
        {            if (!HasWritePermission() || count <= 0)
                return 0;

            Chest? chest = FindChest(Game1.getLocationFromName(locationName), tileX, tileY);
            if (chest == null)
                return 0;

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            int removed = 0;
            for (int i = 0; i < chest.Items.Count && removed < count; i++)
            {
                Item? item = chest.Items[i];
                if (item == null ||
                    !string.Equals(item.QualifiedItemId, qualified, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int take = Math.Min(item.Stack, count - removed);
                removed += take;
                if (take >= item.Stack)
                    chest.Items[i] = null;
                else
                    item.Stack -= take;
            }

            if (removed > 0)
                Sync();
            return removed;
        }

        public string? CreateChest(string locationName, int tileX, int tileY)
        {
            if (!HasWritePermission())
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            var tile = new Vector2(tileX, tileY);
            if (!location.isTileOnMap(tile))
                return $"坐标 ({tileX},{tileY}) 不在地图 '{locationName}' 范围内。";
            if (location.objects.ContainsKey(tile))
                return $"({tileX},{tileY}) 已经有对象了。";

            try
            {
                var chest = new Chest(false, tile);
                EnsureCapacity(chest, 35);
                location.objects.Add(tile, chest);
                Sync();
                return null;
            }
            catch (Exception ex)
            {
                return $"创建箱子失败：{ex.Message}";
            }
        }

        private bool HasWritePermission() => _access.Has(PluginPermissions.World);

        private static bool EnsureCapacity(Chest chest, int slot)
        {
            if (slot < 0)
                return false;
            try
            {
                while (chest.Items.Count <= slot)
                    chest.Items.Add(null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Chest? FindChest(GameLocation? location, int tileX, int tileY)
        {
            if (location?.objects == null)
                return null;
            return location.objects.TryGetValue(new Vector2(tileX, tileY), out SObject? obj) &&
                   obj is Chest chest
                ? chest
                : null;
        }

        private static ContainerInfo Describe(GameLocation location, Chest chest)
        {
            var items = new List<ContainerItemInfo>();
            for (int slot = 0; slot < chest.Items.Count; slot++)
            {
                Item? item = chest.Items[slot];
                if (item == null)
                    continue;
                items.Add(new ContainerItemInfo
                {
                    Slot = slot,
                    ItemId = item.ItemId,
                    QualifiedId = item.QualifiedItemId,
                    Name = item.DisplayName,
                    Stack = item.Stack,
                    Quality = item.Quality
                });
            }

            return new ContainerInfo
            {
                Location = location.NameOrUniqueName,
                TileX = (int)chest.TileLocation.X,
                TileY = (int)chest.TileLocation.Y,
                Kind = "chest",
                SlotCount = chest.Items.Count,
                ItemCount = items.Sum(item => item.Stack),
                Items = items
            };
        }

        private static void Sync()
        {
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
        }
    }

    internal sealed class PluginNetworkService : INetworkService
    {
        private readonly PluginAccess _access;
        private readonly IPlayerService _players;

        public PluginNetworkService(PluginAccess access, IPlayerService players)
        {
            _access = access;
            _players = players;
        }

        public IReadOnlyList<ServerPeerInfo> Peers => new ServerInfoSnapshot().Peers;
        public double SentKBps => Program.ActiveServer?.LastSentKBps ?? 0;
        public double ReceivedKBps => Program.ActiveServer?.LastReceivedKBps ?? 0;

        public bool IsOnline(string nameOrId) => _players.IsOnline(nameOrId);
        public float GetPing(string nameOrId) => _players.Find(nameOrId)?.Ping ?? -1f;

        public string? Send(string player, string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return _access.Denied(PluginPermissions.Chat);

            IPlayer? target = _players.Find(player);
            return target == null ? $"找不到在线玩家 '{player}'。" : target.Message(text);
        }

        public int Broadcast(string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return 0;
            if (!PluginRateLimiter.Allow(_access.PluginName, "chat", ServerConfig.Current.Plugins.ChatsPerMinute))
                return 0;

            ServerChat.Broadcast(text);
            return _players.Online.Count;
        }

        public string? Kick(string player, string reason = "")
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            return _players.Kick(player, reason);
        }
    }

    internal sealed class PluginConfigService : IConfigService
    {
        // Plugin-owned config types must not go through System.Text.Json reflection caches:
        // those caches are process-wide and pin the plugin's AssemblyLoadContext after reload.
        private readonly PluginJsonSerializer _json = new();

        private readonly string _directory;

        public PluginConfigService(string pluginDirectory)
        {
            _directory = Path.Combine(pluginDirectory, "config");
        }

        public IReadOnlyList<string> Names
        {
            get
            {
                try
                {
                    return Directory.Exists(_directory)
                        ? Directory.GetFiles(_directory, "*.json")
                            .Select(path => Path.GetFileNameWithoutExtension(path) ?? "")
                            .Where(name => !string.IsNullOrWhiteSpace(name))
                            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                            .ToArray()
                        : Array.Empty<string>();
                }
                catch
                {
                    return Array.Empty<string>();
                }
            }
        }

        public bool Exists(string name) => File.Exists(Resolve(name));

        public T Load<T>(string name, T defaults) where T : class
        {
            string path = Resolve(name);
            try
            {
                if (!File.Exists(path))
                {
                    Save(name, defaults);
                    return defaults;
                }

                return _json.Deserialize<T>(File.ReadAllText(path)) ?? defaults;
            }
            catch
            {
                return defaults;
            }
        }

        public bool Save<T>(string name, T value) where T : class
        {
            string path = Resolve(name);
            try
            {
                Directory.CreateDirectory(_directory);
                string temp = path + ".tmp";
                File.WriteAllText(temp, _json.Serialize(value));
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool Delete(string name)
        {
            try
            {
                string path = Resolve(name);
                if (!File.Exists(path))
                    return false;
                File.Delete(path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private string Resolve(string name)
        {
            string safe = (name ?? "").Trim();
            if (safe.Length == 0)
                safe = "config";
            if (safe.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                safe = safe[..^5];
            foreach (char invalid in Path.GetInvalidFileNameChars())
                safe = safe.Replace(invalid, '_');
            if (safe is "." or "..")
                safe = "config";

            string full = Path.GetFullPath(Path.Combine(_directory, safe + ".json"));
            string root = Path.GetFullPath(_directory);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? full
                : Path.Combine(root, "config.json");
        }
    }

    internal sealed class PluginHookService : IPluginHooks, IDisposable
    {
        private readonly string _plugin;
        private readonly PluginEvents _events;
        private readonly List<IDisposable> _subscriptions = new();

        public PluginHookService(string plugin, PluginEvents events)
        {
            _plugin = plugin;
            _events = events;
        }

        public IDisposable OnTick(Action<TickEventArgs> handler, int intervalTicks = 1,
            EventPriority priority = EventPriority.Normal) =>
            PluginTickBus.Subscribe(_plugin, handler, intervalTicks, priority);

        public IDisposable OnPacketReceived(Action<PacketReceivedEventArgs> handler,
            EventPriority priority = EventPriority.Normal, bool ignoreCancelled = false)
        {
            IDisposable subscription = _events.Subscribe(handler, priority, ignoreCancelled);
            _subscriptions.Add(subscription);
            return subscription;
        }

        public void Publish<T>(T args) where T : class
        {
            if (args != null)
                PluginEventBus.Dispatch(args);
        }

        public void Dispose()
        {
            PluginTickBus.ClearOwner(_plugin);
            foreach (IDisposable subscription in _subscriptions)
            {
                try { subscription.Dispose(); }
                catch { }
            }
            _subscriptions.Clear();
        }
    }

    internal static class PluginTickBus
    {
        private sealed class Subscription : IDisposable
        {
            public string Owner = "";
            public Action<TickEventArgs> Handler = null!;
            public int Interval = 1;
            public EventPriority Priority;
            public long Counter;
            public bool Disposed;

            public void Dispose()
            {
                lock (Sync)
                {
                    Disposed = true;
                    Subscriptions.Remove(this);
                }
            }
        }

        private static readonly object Sync = new();
        private static readonly List<Subscription> Subscriptions = new();
        private static long _tick;

        public static IDisposable Subscribe(string owner, Action<TickEventArgs> handler,
            int intervalTicks, EventPriority priority)
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            var subscription = new Subscription
            {
                Owner = owner,
                Handler = handler,
                Interval = Math.Max(1, intervalTicks),
                Priority = priority
            };

            lock (Sync)
                Subscriptions.Add(subscription);
            return subscription;
        }

        public static void Tick(long nowMs)
        {
            Subscription[] targets;
            long tick;
            lock (Sync)
            {
                if (Subscriptions.Count == 0)
                    return;
                tick = ++_tick;
                targets = Subscriptions
                    .Where(subscription => !subscription.Disposed)
                    .OrderBy(subscription => subscription.Priority)
                    .ToArray();
            }

            var args = new TickEventArgs { Tick = tick, ElapsedMilliseconds = nowMs };
            foreach (Subscription subscription in targets)
            {
                subscription.Counter++;
                if (subscription.Interval > 1 && subscription.Counter % subscription.Interval != 0)
                    continue;

                PluginMetrics.RecordEvent(subscription.Owner);
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                long allocStart = GC.GetAllocatedBytesForCurrentThread();
                bool failed = false;
                try
                {
                    subscription.Handler(args);
                }
                catch (Exception ex)
                {
                    failed = true;
                    PluginMetrics.RecordEventError(subscription.Owner, ex);
                    Log.Error("Plugins", $"'{subscription.Owner}' tick handler threw an exception", ex);
                }
                finally
                {
                    double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - allocStart;
                    PluginMetrics.RecordEventDuration(subscription.Owner, elapsed);
                    PluginProfiler.Record(subscription.Owner, PluginActivityKind.Event, "Tick", elapsed, failed, allocated);
                }
            }
        }

        public static void ClearOwner(string owner)
        {
            lock (Sync)
            {
                for (int i = Subscriptions.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(Subscriptions[i].Owner, owner, StringComparison.OrdinalIgnoreCase))
                    {
                        Subscriptions[i].Disposed = true;
                        Subscriptions.RemoveAt(i);
                    }
                }
            }
        }

        public static int Count
        {
            get
            {
                lock (Sync)
                    return Subscriptions.Count;
            }
        }
    }

    internal sealed class PluginCompatibilityService : ICompatibilityService
    {
        private static readonly string[] AllFeatures =
        {
            "world-state", "entities", "containers", "network", "config",
            "hooks.tick", "hooks.packet", "events.publish", "events.once",
            "moddata", "savedata", "services", "web-panels", "data-patches"
        };

        private readonly PluginManifest _manifest;

        public PluginCompatibilityService(PluginManifest manifest)
        {
            _manifest = manifest;
        }

        public int ApiVersion => PluginApiVersion.Current;
        public int MinimumSupported => PluginApiVersion.MinSupported;
        public bool IsDeprecated => PluginApiVersion.IsDeprecated(_manifest.ApiVersion);
        public IReadOnlyList<string> Features => AllFeatures;

        public bool Supports(string feature) =>
            !string.IsNullOrWhiteSpace(feature) &&
            AllFeatures.Any(value => string.Equals(value, feature, StringComparison.OrdinalIgnoreCase));

        public void Require(string feature)
        {
            if (!Supports(feature))
                throw new NotSupportedException($"当前服务端不支持插件 API 特性 '{feature}'。");
        }
    }
}
