#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace ValleyRain
{
    /// <summary>Plugin API version negotiated through <c>plugin.json</c>.</summary>
    public static class PluginApiVersion
    {
        /// <summary>Current API generation. Plugins declaring a newer version are rejected.</summary>
        public const int Current = 6;

        /// <summary>Oldest API generation still accepted for backwards compatibility.</summary>
        public const int MinSupported = 1;

        public static bool IsCompatible(int apiVersion) =>
            apiVersion <= 0 || (apiVersion >= MinSupported && apiVersion <= Current);

        /// <summary>True for an accepted but outdated API generation; the host logs a warning.</summary>
        public static bool IsDeprecated(int apiVersion) =>
            apiVersion > 0 && apiVersion >= MinSupported && apiVersion < Current;
    }

    /// <summary>
    /// Contract every ValleyRain plugin implements. Plugins are loaded from
    /// <c>plugins/&lt;name&gt;.vsp</c> and initialized once the server is ready
    /// to accept players.
    /// </summary>
    public interface IValleyPlugin
    {
        string Name { get; }
        string Version { get; }
        string Author { get; }

        /// <summary>Called once on the simulation thread after the world is loaded.</summary>
        void Initialize(IPluginContext context);

        /// <summary>Called on unload / shutdown, after the world has been saved.</summary>
        void Shutdown();
    }

    /// <summary>
    /// Optional lifecycle hooks. Plugins may additionally implement this interface to receive
    /// load/enable/disable/unload callbacks around <see cref="IValleyPlugin.Initialize"/> and
    /// <see cref="IValleyPlugin.Shutdown"/>.
    /// </summary>
    public interface IPluginLifecycle
    {
        /// <summary>Called once after the context is created, before Initialize().</summary>
        void OnLoad(IPluginContext context);

        /// <summary>Called after Initialize() and whenever the plugin is re-enabled.</summary>
        void OnEnable();

        /// <summary>Called before Shutdown() when the plugin is disabled or unloaded.</summary>
        void OnDisable();

        /// <summary>Called after Shutdown(), before the load context is released.</summary>
        void OnUnload();
    }

    /// <summary>Services granted to a plugin by the host.</summary>
    public interface IPluginContext
    {
        string PluginName { get; }
        int ApiVersion { get; }
        string PluginDirectory { get; }

        /// <summary>Writable directory for plugin data (<c>plugins/&lt;name&gt;/data</c>).</summary>
        string DataDirectory { get; }

        /// <summary>Manifest read from <c>plugin.json</c> (empty defaults when absent).</summary>
        PluginManifest Manifest { get; }

        IPluginLogger Logger { get; }

        /// <summary>Read-only live server state.</summary>
        IServerInfo Server { get; }

        /// <summary>Plugin-scoped events; automatically unsubscribed when the plugin unloads.</summary>
        IPluginEvents Events { get; }

        /// <summary>Player lookups and actions (Paper-like <c>Player</c> objects).</summary>
        IPlayerService Players { get; }

        /// <summary>Locations, objects, time and weather.</summary>
        IWorldService World { get; }

        /// <summary>Item metadata lookups.</summary>
        IItemService Items { get; }

        /// <summary>Crops, trees, animals, machines, buildings and mail.</summary>
        IFarmService Farm { get; }

        /// <summary>NPC lookups, schedules and gift preferences.</summary>
        INpcService Npcs { get; }

        /// <summary>Quest log queries and mutations.</summary>
        IQuestService Quests { get; }

        /// <summary>Crafting/cooking recipes.</summary>
        IRecipeService Recipes { get; }

        /// <summary>Museum donations and donation suitability.</summary>
        IMuseumService Museum { get; }

        /// <summary>Community Center bundle definitions and completion state.</summary>
        IBundleService Bundles { get; }

        /// <summary>Live monsters, damage/kill and spawning.</summary>
        IMonsterService Monsters { get; }

        /// <summary>Special orders (Qi board / Community Center board).</summary>
        ISpecialOrderService SpecialOrders { get; }

        /// <summary>Read-only shop definitions.</summary>
        IShopService Shops { get; }

        /// <summary>Server-wide save flags: mine progress, golden walnuts, island/raccoon state.</summary>
        IWorldStateService WorldState { get; }

        /// <summary>Save/backup, broadcast, kick-all and restart/stop.</summary>
        IServerControl Control { get; }

        /// <summary>
        /// Operator-grade actions without a client UI: achievements, HUD notifications, save health,
        /// authoritative building demolition and festival inspection.
        /// </summary>
        IAdminService Admin { get; }

        /// <summary>SMAPI-style registry of loaded plugins and their exposed APIs.</summary>
        IModRegistry ModRegistry { get; }

        /// <summary>Read-only game data catalogs (items, crops, NPCs, shops...).</summary>
        IGameDataService Data { get; }

        /// <summary>SMAPI-style <c>modData</c> access for players, locations, objects and items.</summary>
        IModDataService ModData { get; }

        /// <summary>Per-world plugin JSON data.</summary>
        IPluginSaveData SaveData { get; }

        /// <summary>Convenience facade grouping Mods/Data/ModData/SaveData and core services.</summary>
        IPluginHelper Helper { get; }

        /// <summary>Advanced layer: entities, containers, network, multi-file config and low-level hooks.</summary>
        IAdvancedPluginApi Advanced { get; }

        /// <summary>API version and capability negotiation for this plugin.</summary>
        ICompatibilityService Compatibility { get; }

        /// <summary>Cross-plugin service registry (entries are removed when the plugin unloads).</summary>
        IPluginServiceRegistry Services { get; }

        /// <summary>Runtime counters for this plugin.</summary>
        IPluginMetrics Metrics { get; }

        /// <summary>Plugin-scoped timers and main-thread/async helpers.</summary>
        ISchedulerService Scheduler { get; }

        /// <summary>In-host self-tests, runnable with <c>plugins selftest</c>.</summary>
        IPluginTestService Tests { get; }

        /// <summary>Permission nodes and per-player grants for this plugin.</summary>
        IPermissionService PermissionService { get; }

        /// <summary>Rectangular claims and access checks.</summary>
        IClaimService Claims { get; }

        /// <summary>Chest/container locks and access checks.</summary>
        IContainerLockService ContainerLocks { get; }

        /// <summary>
        /// Chest-based selection menus for vanilla clients: the host places a temporary chest
        /// whose slots are the options, and taking a token item resolves the choice.
        /// </summary>
        IChestMenuService Menus { get; }

        /// <summary>Chat text layout helpers (display-width wrapping, tones, headers, lists).</summary>
        IPluginTextService Text { get; }

        /// <summary>Embedded assembly resources and plugin data files.</summary>
        IResourceService Resources { get; }

        /// <summary>JSON localization bundles from <c>lang/&lt;locale&gt;.json</c>.</summary>
        ILocalizationService Localization { get; }

        /// <summary>Register, unregister and run server commands.</summary>
        ICommandService Commands { get; }

        /// <summary>Publish/subscribe messages between plugins.</summary>
        IPluginMessaging Messaging { get; }

        /// <summary>Small persistent key/value store.</summary>
        IPluginStorage Storage { get; }

        /// <summary>Flat convenience facade over the services above (legacy + scripting style).</summary>
        IGameApi Game { get; }

        /// <summary>Names of every plugin currently loaded.</summary>
        IReadOnlyList<string> LoadedPlugins { get; }

        /// <summary>Capabilities granted by this plugin's manifest.</summary>
        IReadOnlyList<string> Permissions { get; }

        bool HasPermission(string permission);

        /// <summary>Registers a command usable from the console and in-game chat.</summary>
        void RegisterCommand(
            string name,
            string usage,
            string description,
            Action<PluginCommandContext> handler,
            CommandPermission permission = CommandPermission.Player,
            params string[] aliases);

        /// <summary>Broadcasts a chat line to every connected player.</summary>
        void BroadcastChat(string message);

        /// <summary>
        /// Reads <c>plugins/&lt;name&gt;/&lt;fileName&gt;</c>, creating it with default values
        /// the first time. JSON with comments and trailing commas is accepted.
        /// </summary>
        T GetConfig<T>(string fileName = "config.json") where T : new();

        /// <summary>Writes the plugin configuration back to disk.</summary>
        bool SaveConfig<T>(T config, string fileName = "config.json");
    }

    public interface IPluginLogger
    {
        void Debug(string message);
        void Info(string message);
        void Warn(string message);
        void Error(string message, Exception? exception = null);
    }

    /// <summary>One live multiplayer connection as seen by a plugin.</summary>
    public sealed class ServerPeerInfo
    {
        public long FarmerId { get; init; }
        public string Name { get; init; } = "";

        /// <summary>Remote IP address, when the transport exposes it.</summary>
        public string Address { get; init; } = "";

        /// <summary>Round-trip ping in milliseconds; -1 when unavailable.</summary>
        public float PingMilliseconds { get; init; }
    }

    /// <summary>Read-only view of live server state for plugins.</summary>
    public interface IServerInfo
    {
        int PlayerCount { get; }
        int MaxPlayers { get; }
        string FarmName { get; }
        string WorldFolder { get; }
        string Calendar { get; }
        IReadOnlyList<string> OnlinePlayers { get; }

        /// <summary>Every authenticated multiplayer connection with address and ping.</summary>
        IReadOnlyList<ServerPeerInfo> Peers { get; }

        /// <summary>Most recent outbound bandwidth sample in KB/s.</summary>
        double SentKBps { get; }

        /// <summary>Most recent inbound bandwidth sample in KB/s.</summary>
        double ReceivedKBps { get; }

        string Version { get; }
        string Uptime { get; }

        /// <summary>True while the world clock advances (players online, no festival, not paused).</summary>
        bool IsClockRunning { get; }

        /// <summary>Inverse of <see cref="IsClockRunning"/>.</summary>
        bool IsPaused { get; }

        bool IsFestivalDay { get; }
        string? FestivalName { get; }
        IReadOnlyList<string> LoadedPlugins { get; }
    }

    /// <summary>One connected farmhand.</summary>
    public interface IPlayerInfo
    {
        string Name { get; }
        long Id { get; }
        string Location { get; }
        float TileX { get; }
        float TileY { get; }
        int Money { get; }
    }

    /// <summary>Plugin-scoped scheduler; jobs are cancelled automatically on unload.</summary>
    public interface ISchedulerService
    {
        Guid Schedule(TimeSpan interval, Action action);
        Guid ScheduleDaily(Action action);

        /// <summary>Runs once after <paramref name="delay"/>.</summary>
        Guid ScheduleOnce(TimeSpan delay, Action action);

        bool Cancel(Guid id);

        /// <summary>Cancels every job owned by this plugin.</summary>
        void CancelAll();

        /// <summary>Queues an action on the authoritative simulation thread.</summary>
        void RunOnMainThread(Action action);

        /// <summary>
        /// Runs work on the thread pool. The action must not touch game state; use
        /// <see cref="RunOnMainThread"/> for game mutations.
        /// </summary>
        Task RunAsync(Action action);

        Task<T> RunAsync<T>(Func<T> action);

        int Count { get; }
    }

    /// <summary>Fluent command registration (Paper-style command builder).</summary>
    public interface ICommandBuilder
    {
        ICommandBuilder Description(string description);
        ICommandBuilder Usage(string usage);
        ICommandBuilder Permission(string permissionNode);
        ICommandBuilder Aliases(params string[] aliases);
        ICommandBuilder Cooldown(TimeSpan cooldown);
        ICommandBuilder Executor(Action<PluginCommandContext> handler);
        bool Register();
    }

    /// <summary>Plugin-scoped command registration and execution.</summary>
    public interface ICommandService
    {
        /// <summary>Creates a fluent command builder; call <see cref="ICommandBuilder.Register"/> to publish it.</summary>
        ICommandBuilder Create(string name);

        void Register(
            string name,
            string usage,
            string description,
            Action<PluginCommandContext> handler,
            CommandPermission permission = CommandPermission.Player,
            params string[] aliases);

        /// <summary>
        /// Registers a command. Returns false (and logs a warning) when the name or an alias
        /// is already taken by another command.
        /// </summary>
        bool TryRegister(
            string name,
            string usage,
            string description,
            Action<PluginCommandContext> handler,
            CommandPermission permission = CommandPermission.Player,
            params string[] aliases);

        bool Unregister(string name);

        /// <summary>True when a command or alias with this name is already registered.</summary>
        bool Exists(string name);

        /// <summary>Runs a server command and returns its captured output.</summary>
        string Execute(string commandLine);

        IReadOnlyList<string> Names { get; }
    }

    /// <summary>Flat, string-based game facade. Every mutating call is permission checked.</summary>
    public interface IGameApi
    {
        IReadOnlyList<IPlayerInfo> OnlinePlayers { get; }
        int Money { get; set; }
        string WorldFolder { get; }
        string Calendar { get; }

        /// <summary>Gives an item. Returns null on success, otherwise an error message.</summary>
        string? GiveItem(string player, string itemId, int count = 1);

        /// <summary>Gives an item with an explicit quality (0-4).</summary>
        string? GiveItem(string player, string itemId, int count, int quality);

        /// <summary>Gives an item by farmhand id (use this when the player has no name yet).</summary>
        string? GiveItem(long playerId, string itemId, int count = 1);

        string? GiveItem(long playerId, string itemId, int count, int quality);

        /// <summary>Counts an item in a player's backpack.</summary>
        int GetItemCount(string player, string itemId);

        /// <summary>Counts an item by farmhand id.</summary>
        int GetItemCount(long playerId, string itemId);

        /// <summary>Removes up to <paramref name="count"/> items; returns how many were removed.</summary>
        int RemoveItem(string player, string itemId, int count = 1);

        /// <summary>Removes items by farmhand id.</summary>
        int RemoveItem(long playerId, string itemId, int count = 1);

        /// <summary>Teleports a player to tile coordinates. Returns null on success.</summary>
        string? Teleport(string player, float tileX, float tileY);

        string? Teleport(long playerId, float tileX, float tileY);

        /// <summary>Warps a player to another location. Returns null on success.</summary>
        string? TeleportTo(string player, string locationName, float tileX, float tileY);

        /// <summary>Warps a player by farmhand id. Returns null on success.</summary>
        string? TeleportTo(long playerId, string locationName, float tileX, float tileY);

        /// <summary>Sends a private chat line. Returns null on success.</summary>
        string? Message(string player, string text);

        /// <summary>
        /// Sends a private chat line by farmhand id. Prefer this in PlayerJoined handlers:
        /// farmhands can join before their display name has been assigned.
        /// </summary>
        string? Message(long playerId, string text);

        void Broadcast(string text);

        /// <summary>Kicks a player from the server. Returns null on success.</summary>
        string? Kick(string player, string reason = "");

        /// <summary>Kicks a player by farmhand id. Returns null on success.</summary>
        string? Kick(long playerId, string reason = "");

        bool IsOnline(string player);
        bool IsOnline(long playerId);

        IPlayerInfo? GetPlayer(string player);
        IPlayerInfo? GetPlayer(long playerId);

        /// <summary>Runs a server command and returns its captured output.</summary>
        string RunCommand(string commandLine);

        /// <summary>Runs an action every interval on the simulation thread.</summary>
        Guid Schedule(TimeSpan interval, Action action);

        /// <summary>Runs an action once after the delay.</summary>
        Guid ScheduleOnce(TimeSpan delay, Action action);

        /// <summary>Runs an action whenever the server rolls into a new day.</summary>
        Guid ScheduleDaily(Action action);

        bool CancelSchedule(Guid id);

        // ---------------------------------------------------------------- world

        bool Save();

        int TimeOfDay { get; set; }
        int Year { get; }
        string Season { get; set; }
        int DayOfMonth { get; set; }
        string Weather { get; set; }
    }

    /// <summary>Events a plugin can subscribe to; unsubscribed automatically on unload.</summary>
    public interface IPluginEvents
    {
        /// <summary>
        /// Registers a priority-aware listener. Listeners run by <see cref="EventPriority"/>;
        /// <paramref name="ignoreCancelled"/> skips events already cancelled by an earlier listener.
        /// Dispose the returned token (or unload the plugin) to unsubscribe.
        /// </summary>
        IDisposable Subscribe<T>(Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false);

        /// <summary>
        /// Registers a listener that only runs when <paramref name="filter"/> returns true.
        /// Filter exceptions are logged and treated as "skip this listener".
        /// </summary>
        IDisposable Subscribe<T>(Action<T> handler,
            Func<T, bool> filter,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false);

        /// <summary>Registers a listener that is removed after its first invocation.</summary>
        IDisposable SubscribeOnce<T>(Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false);

        /// <summary>One-shot listener with a filter.</summary>
        IDisposable SubscribeOnce<T>(Action<T> handler,
            Func<T, bool> filter,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false);

        /// <summary>Publishes a custom event to every subscriber in the process.</summary>
        void Publish<T>(T args) where T : class;

        /// <summary>
        /// Registers a listener that only runs through <see cref="PublishAsync{T}"/> on the
        /// thread pool. Use it for I/O and slow work; do not touch game state directly.
        /// </summary>
        IDisposable SubscribeAsync<T>(Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false,
            Func<T, bool>? filter = null);

        /// <summary>Dispatches a custom event to async listeners only, on the thread pool.</summary>
        Task PublishAsync<T>(T args) where T : class;

        event Action<ServerStartedEventArgs>? ServerStarted;

        /// <summary>Raised after the world is loaded and all plugins finished Initialize().</summary>
        event Action<SaveLoadedEventArgs>? SaveLoaded;

        event Action<ServerStoppingEventArgs>? ServerStopping;

        /// <summary>Raised after a farmhand is approved but before it joins; set Cancel to reject.</summary>
        event Action<PlayerJoiningEventArgs>? PlayerJoining;

        event Action<PlayerEventArgs>? PlayerJoined;
        event Action<PlayerEventArgs>? PlayerLeft;
        event Action<ChatMessageEventArgs>? ChatMessage;

        /// <summary>Raised once the night rollover finished and the new day started.</summary>
        event Action<DayStartedEventArgs>? DayStarted;

        /// <summary>Raised right before the server rolls the night over.</summary>
        event Action<DayEndingEventArgs>? DayEnding;

        /// <summary>Raised before the world is written to disk.</summary>
        event Action<SavingEventArgs>? Saving;

        /// <summary>Raised after a world save finished.</summary>
        event Action<SavedEventArgs>? Saved;

        event Action<TimeChangedEventArgs>? TimeChanged;
        event Action<CommandEventArgs>? CommandExecuting;
        event Action<CommandEventArgs>? CommandExecuted;
        event Action<FestivalEventArgs>? FestivalStarted;

        /// <summary>Raised when a farmhand walks onto a different map.</summary>
        event Action<PlayerLocationChangedEventArgs>? PlayerLocationChanged;

        /// <summary>Raised after the server teleports a farmhand.</summary>
        event Action<PlayerWarpedEventArgs>? PlayerWarped;

        /// <summary>Raised when the shared team wallet changes.</summary>
        event Action<MoneyChangedEventArgs>? MoneyChanged;

        /// <summary>Raised when a player's health, stamina or exhaustion flag changes.</summary>
        event Action<PlayerHealthChangedEventArgs>? PlayerHealthChanged;

        /// <summary>Raised when a player's backpack stacks change (pickups, consumption, plugin edits...).</summary>
        event Action<PlayerInventoryChangedEventArgs>? PlayerInventoryChanged;

        event Action<PlayerSkillLevelChangedEventArgs>? PlayerSkillLevelChanged;
        event Action<BuffsChangedEventArgs>? BuffsChanged;
        event Action<QuestCompletedEventArgs>? QuestCompleted;
        event Action<MachineReadyEventArgs>? MachineReady;
        event Action<BuildingCompletedEventArgs>? BuildingCompleted;
        event Action<PlayerPassedOutEventArgs>? PlayerPassedOut;
        event Action<FestivalEndedEventArgs>? FestivalEnded;

        event Action<PluginLoadedEventArgs>? PluginLoaded;
        event Action<PluginEnabledEventArgs>? PluginEnabled;
        event Action<PluginDisabledEventArgs>? PluginDisabled;
        event Action<PluginUnloadedEventArgs>? PluginUnloaded;
        event Action<PlayerMovedEventArgs>? PlayerMoved;
        event Action<ContainerOpenAttemptEventArgs>? ContainerOpenAttempt;

        /// <summary>Low-level observation of incoming multiplayer packets (read-only).</summary>
        event Action<PacketReceivedEventArgs>? PacketReceived;
    }

    /// <summary>Context handed to a plugin-registered command.</summary>
    public sealed class PluginCommandContext
    {
        private readonly CommandContext _inner;

        internal PluginCommandContext(CommandContext inner)
        {
            _inner = inner;
        }

        public string SenderName => _inner.SenderName;
        public long SenderId => _inner.SenderId;
        public bool IsOperator => _inner.IsOperator;
        public bool IsConsole => _inner.IsConsole;
        public string[] Arguments => _inner.Arguments;
        public string ArgumentsText => _inner.ArgumentsText;
        public IServerInfo Server => new ServerInfoSnapshot();

        public void Reply(string message) => _inner.Output.Write(message);
        public void ReplyError(string message) => _inner.Output.WriteError(message);
    }

    internal sealed class PluginLogger : IPluginLogger
    {
        private readonly string _category;

        public PluginLogger(string pluginName)
        {
            _category = "Plugin:" + pluginName;
        }

        public void Debug(string message) => Log.Debug(_category, message);
        public void Info(string message) => Log.Info(_category, message);
        public void Warn(string message) => Log.Warn(_category, message);
        public void Error(string message, Exception? exception = null) => Log.Error(_category, message, exception);
    }

    /// <summary>
    /// Plugin-scoped event subscriptions. Each handler is recorded so unloading a
    /// plugin removes exactly the delegates it added, which makes hot reload safe.
    /// </summary>
    internal sealed class PluginEvents : IPluginEvents, IDisposable
    {
        private readonly List<Action> _cleanup = new();
        private readonly Dictionary<(object? Target, System.Reflection.MethodInfo Method), Action> _legacyDetach = new();
        private readonly string _plugin;

        public PluginEvents(string pluginName)
        {
            _plugin = pluginName;
        }

        /// <summary>Registers a priority-aware listener through the plugin event bus.</summary>
        public IDisposable Subscribe<T>(Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false)
        {
            IDisposable subscription = PluginEventBus.Subscribe(_plugin, handler, priority, ignoreCancelled);
            _cleanup.Add(subscription.Dispose);
            return subscription;
        }

        public IDisposable Subscribe<T>(Action<T> handler,
            Func<T, bool> filter,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false)
        {
            IDisposable subscription = PluginEventBus.Subscribe(
                _plugin, handler, priority, ignoreCancelled, once: false, filter);
            _cleanup.Add(subscription.Dispose);
            return subscription;
        }

        public IDisposable SubscribeOnce<T>(Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false)
        {
            IDisposable subscription = PluginEventBus.Subscribe(_plugin, handler, priority, ignoreCancelled, once: true);
            _cleanup.Add(subscription.Dispose);
            return subscription;
        }

        public IDisposable SubscribeOnce<T>(Action<T> handler,
            Func<T, bool> filter,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false)
        {
            IDisposable subscription = PluginEventBus.Subscribe(
                _plugin, handler, priority, ignoreCancelled, once: true, filter);
            _cleanup.Add(subscription.Dispose);
            return subscription;
        }

        public void Publish<T>(T args) where T : class
        {
            if (args != null)
                PluginEventBus.Dispatch(args);
        }

        public IDisposable SubscribeAsync<T>(Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false,
            Func<T, bool>? filter = null)
        {
            IDisposable subscription = PluginEventBus.Subscribe(
                _plugin, handler, priority, ignoreCancelled, once: false, filter, async: true);
            _cleanup.Add(subscription.Dispose);
            return subscription;
        }

        public Task PublishAsync<T>(T args) where T : class =>
            args == null ? Task.CompletedTask : PluginEventBus.DispatchAsync(args);

        /// <summary>Wraps a handler so metrics and exception isolation are per-plugin.</summary>
        private void Subscribe<T>(Action<Action<T>> attach, Action<Action<T>> detach, Action<T>? handler)
        {
            if (handler == null)
                return;

            Action<T> wrapped = args =>
            {
                PluginMetrics.RecordEvent(_plugin);
                long start = Stopwatch.GetTimestamp();
                long allocStart = GC.GetAllocatedBytesForCurrentThread();
                bool failed = false;
                try
                {
                    handler(args);
                }
                catch (Exception ex)
                {
                    failed = true;
                    PluginMetrics.RecordEventError(_plugin, ex);
                    Log.Error("Plugins", $"'{_plugin}' handler for {typeof(T).Name} threw an exception", ex);
                }
                finally
                {
                    double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - allocStart;
                    PluginMetrics.RecordEventDuration(_plugin, elapsed);
                    PluginProfiler.Record(_plugin, PluginActivityKind.Event, typeof(T).Name, elapsed, failed, allocated);
                }
            };

            attach(wrapped);
            _cleanup.Add(() => detach(wrapped));
            if (handler != null)
                _legacyDetach[(handler.Target, handler.Method)] = () => detach(wrapped);
        }

        /// <summary>Detaches a handler added through the legacy <c>event</c> syntax.</summary>
        private void Unsubscribe(Delegate? handler)
        {
            if (handler == null)
                return;
            if (_legacyDetach.Remove((handler.Target, handler.Method), out Action? detach))
                detach();
        }

        public event Action<ServerStartedEventArgs>? ServerStarted
        {
            add => Subscribe<ServerStartedEventArgs>(
                handler => ServerEvents.ServerStarted += handler,
                handler => ServerEvents.ServerStarted -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<SaveLoadedEventArgs>? SaveLoaded
        {
            add => Subscribe<SaveLoadedEventArgs>(
                handler => ServerEvents.SaveLoaded += handler,
                handler => ServerEvents.SaveLoaded -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<ServerStoppingEventArgs>? ServerStopping
        {
            add => Subscribe<ServerStoppingEventArgs>(
                handler => ServerEvents.ServerStopping += handler,
                handler => ServerEvents.ServerStopping -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerJoiningEventArgs>? PlayerJoining
        {
            add => Subscribe<PlayerJoiningEventArgs>(
                handler => ServerEvents.PlayerJoining += handler,
                handler => ServerEvents.PlayerJoining -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerEventArgs>? PlayerJoined
        {
            add => Subscribe<PlayerEventArgs>(
                handler => ServerEvents.PlayerJoined += handler,
                handler => ServerEvents.PlayerJoined -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerEventArgs>? PlayerLeft
        {
            add => Subscribe<PlayerEventArgs>(
                handler => ServerEvents.PlayerLeft += handler,
                handler => ServerEvents.PlayerLeft -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<ChatMessageEventArgs>? ChatMessage
        {
            add => Subscribe<ChatMessageEventArgs>(
                handler => ServerEvents.ChatMessage += handler,
                handler => ServerEvents.ChatMessage -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<DayStartedEventArgs>? DayStarted
        {
            add => Subscribe<DayStartedEventArgs>(
                handler => ServerEvents.DayStarted += handler,
                handler => ServerEvents.DayStarted -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<DayEndingEventArgs>? DayEnding
        {
            add => Subscribe<DayEndingEventArgs>(
                handler => ServerEvents.DayEnding += handler,
                handler => ServerEvents.DayEnding -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<SavingEventArgs>? Saving
        {
            add => Subscribe<SavingEventArgs>(
                handler => ServerEvents.Saving += handler,
                handler => ServerEvents.Saving -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<SavedEventArgs>? Saved
        {
            add => Subscribe<SavedEventArgs>(
                handler => ServerEvents.Saved += handler,
                handler => ServerEvents.Saved -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<TimeChangedEventArgs>? TimeChanged
        {
            add => Subscribe<TimeChangedEventArgs>(
                handler => ServerEvents.TimeChanged += handler,
                handler => ServerEvents.TimeChanged -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<CommandEventArgs>? CommandExecuting
        {
            add => Subscribe<CommandEventArgs>(
                handler => ServerEvents.CommandExecuting += handler,
                handler => ServerEvents.CommandExecuting -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<CommandEventArgs>? CommandExecuted
        {
            add => Subscribe<CommandEventArgs>(
                handler => ServerEvents.CommandExecuted += handler,
                handler => ServerEvents.CommandExecuted -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<FestivalEventArgs>? FestivalStarted
        {
            add => Subscribe<FestivalEventArgs>(
                handler => ServerEvents.FestivalStarted += handler,
                handler => ServerEvents.FestivalStarted -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerLocationChangedEventArgs>? PlayerLocationChanged
        {
            add => Subscribe<PlayerLocationChangedEventArgs>(
                handler => ServerEvents.PlayerLocationChanged += handler,
                handler => ServerEvents.PlayerLocationChanged -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerWarpedEventArgs>? PlayerWarped
        {
            add => Subscribe<PlayerWarpedEventArgs>(
                handler => ServerEvents.PlayerWarped += handler,
                handler => ServerEvents.PlayerWarped -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<MoneyChangedEventArgs>? MoneyChanged
        {
            add => Subscribe<MoneyChangedEventArgs>(
                handler => ServerEvents.MoneyChanged += handler,
                handler => ServerEvents.MoneyChanged -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerHealthChangedEventArgs>? PlayerHealthChanged
        {
            add => Subscribe<PlayerHealthChangedEventArgs>(
                handler => ServerEvents.PlayerHealthChanged += handler,
                handler => ServerEvents.PlayerHealthChanged -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerInventoryChangedEventArgs>? PlayerInventoryChanged
        {
            add => Subscribe<PlayerInventoryChangedEventArgs>(
                handler => ServerEvents.PlayerInventoryChanged += handler,
                handler => ServerEvents.PlayerInventoryChanged -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerSkillLevelChangedEventArgs>? PlayerSkillLevelChanged
        {
            add => Subscribe<PlayerSkillLevelChangedEventArgs>(
                handler => ServerEvents.PlayerSkillLevelChanged += handler,
                handler => ServerEvents.PlayerSkillLevelChanged -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<BuffsChangedEventArgs>? BuffsChanged
        {
            add => Subscribe<BuffsChangedEventArgs>(
                handler => ServerEvents.BuffsChanged += handler,
                handler => ServerEvents.BuffsChanged -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<QuestCompletedEventArgs>? QuestCompleted
        {
            add => Subscribe<QuestCompletedEventArgs>(
                handler => ServerEvents.QuestCompleted += handler,
                handler => ServerEvents.QuestCompleted -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<MachineReadyEventArgs>? MachineReady
        {
            add => Subscribe<MachineReadyEventArgs>(
                handler => ServerEvents.MachineReady += handler,
                handler => ServerEvents.MachineReady -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<BuildingCompletedEventArgs>? BuildingCompleted
        {
            add => Subscribe<BuildingCompletedEventArgs>(
                handler => ServerEvents.BuildingCompleted += handler,
                handler => ServerEvents.BuildingCompleted -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerPassedOutEventArgs>? PlayerPassedOut
        {
            add => Subscribe<PlayerPassedOutEventArgs>(
                handler => ServerEvents.PlayerPassedOut += handler,
                handler => ServerEvents.PlayerPassedOut -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<FestivalEndedEventArgs>? FestivalEnded
        {
            add => Subscribe<FestivalEndedEventArgs>(
                handler => ServerEvents.FestivalEnded += handler,
                handler => ServerEvents.FestivalEnded -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PluginLoadedEventArgs>? PluginLoaded
        {
            add => Subscribe<PluginLoadedEventArgs>(
                handler => ServerEvents.PluginLoaded += handler,
                handler => ServerEvents.PluginLoaded -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PluginEnabledEventArgs>? PluginEnabled
        {
            add => Subscribe<PluginEnabledEventArgs>(
                handler => ServerEvents.PluginEnabled += handler,
                handler => ServerEvents.PluginEnabled -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PluginDisabledEventArgs>? PluginDisabled
        {
            add => Subscribe<PluginDisabledEventArgs>(
                handler => ServerEvents.PluginDisabled += handler,
                handler => ServerEvents.PluginDisabled -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PluginUnloadedEventArgs>? PluginUnloaded
        {
            add => Subscribe<PluginUnloadedEventArgs>(
                handler => ServerEvents.PluginUnloaded += handler,
                handler => ServerEvents.PluginUnloaded -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PlayerMovedEventArgs>? PlayerMoved
        {
            add => Subscribe<PlayerMovedEventArgs>(
                handler => ServerEvents.PlayerMoved += handler,
                handler => ServerEvents.PlayerMoved -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<ContainerOpenAttemptEventArgs>? ContainerOpenAttempt
        {
            add => Subscribe<ContainerOpenAttemptEventArgs>(
                handler => ServerEvents.ContainerOpenAttempt += handler,
                handler => ServerEvents.ContainerOpenAttempt -= handler, value);
            remove => Unsubscribe(value);
        }

        public event Action<PacketReceivedEventArgs>? PacketReceived
        {
            add => Subscribe<PacketReceivedEventArgs>(
                handler => ServerEvents.PacketReceived += handler,
                handler => ServerEvents.PacketReceived -= handler, value);
            remove => Unsubscribe(value);
        }

        public void Dispose()
        {
            foreach (Action remove in _cleanup)
            {
                try { remove(); } catch { }
            }
            _cleanup.Clear();
            _legacyDetach.Clear();
        }
    }

    /// <summary>Snapshot accessor over the live game state.</summary>
    internal sealed class ServerInfoSnapshot : IServerInfo
    {
        public int PlayerCount => Program.ActiveServer?.ActivePeerCount ?? 0;
        public int MaxPlayers => ServerConfig.Current.World.MaxFarmhands;
        public string FarmName => ServerConfig.Current.World.FarmName;
        public string WorldFolder => SaveManager.ActiveWorldFolder;

        public string Calendar =>
            $"Y{StardewValley.Game1.year} {StardewValley.Game1.currentSeason} {StardewValley.Game1.dayOfMonth}, " +
            $"{StardewValley.Game1.timeOfDay / 100:00}:{StardewValley.Game1.timeOfDay % 100:00}";

        public IReadOnlyList<string> OnlinePlayers
        {
            get
            {
                var names = new List<string>();
                if (StardewValley.Game1.otherFarmers != null)
                {
                    foreach (StardewValley.Farmer farmer in StardewValley.Game1.otherFarmers.Values)
                    {
                        if (farmer != null)
                            names.Add(farmer.Name);
                    }
                }
                return names;
            }
        }

        public string Version => Banner.Version;

        public IReadOnlyList<ServerPeerInfo> Peers
        {
            get
            {
                var peers = new List<ServerPeerInfo>();
                HeadlessGameServer? server = Program.ActiveServer;
                if (server == null)
                    return peers;

                foreach (var pair in server.ActivePeers)
                {
                    string name = "";
                    try
                    {
                        if (StardewValley.Game1.otherFarmers != null &&
                            StardewValley.Game1.otherFarmers.TryGetValue(pair.Key, out StardewValley.Farmer? farmer) &&
                            farmer != null)
                        {
                            name = farmer.Name;
                        }
                    }
                    catch
                    {
                        // A disconnecting farmer may disappear between the peer and farmer lookups.
                    }

                    peers.Add(new ServerPeerInfo
                    {
                        FarmerId = pair.Key,
                        Name = name,
                        Address = pair.Value.RemoteEndPoint?.Address?.ToString() ?? "",
                        PingMilliseconds = server.getPingToClient(pair.Key)
                    });
                }
                return peers;
            }
        }

        public double SentKBps => Program.ActiveServer?.LastSentKBps ?? 0;
        public double ReceivedKBps => Program.ActiveServer?.LastReceivedKBps ?? 0;

        public string Uptime
        {
            get
            {
                TimeSpan uptime = DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime;
                return uptime.ToString(@"d\d\ hh\h\ mm\m");
            }
        }

        public bool IsClockRunning
        {
            get
            {
                try
                {
                    return PlayerCount > 0
                           && !StardewValley.Game1.isFestival()
                           && !(StardewValley.Game1.netWorldState?.Value?.IsPaused ?? false);
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool IsPaused => !IsClockRunning;
        public bool IsFestivalDay => HeadlessEventCoordinator.IsFestivalDay;
        public string? FestivalName => HeadlessEventCoordinator.TodaysFestivalName;

        public IReadOnlyList<string> LoadedPlugins =>
            PluginHost.Loaded.Select(plugin => plugin.Name).ToArray();
    }
}
