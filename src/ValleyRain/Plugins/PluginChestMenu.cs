using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Objects;

namespace ValleyRain
{
    /// <summary>One selectable entry of a chest menu.</summary>
    public sealed class ChestMenuOption
    {
        /// <summary>Caller-defined key returned in <see cref="ChestMenuResult.Option"/>.</summary>
        public string Key { get; init; } = "";

        /// <summary>Human readable label; shown in chat and available to the callback.</summary>
        public string Label { get; init; } = "";

        /// <summary>Item id placed in the chest as the selectable token (e.g. <c>(O)388</c>).</summary>
        public string ItemId { get; init; } = "";

        public int Count { get; init; } = 1;
        public int Quality { get; init; }
    }

    /// <summary>Optional layout controls for a chest menu.</summary>
    public sealed class ChestMenuLayout
    {
        /// <summary>
        /// Allow several options at once. Taken tokens stay in the backpack (they are the reward);
        /// the menu only finishes when the player runs <c>/menu confirm</c>.
        /// </summary>
        public bool MultiSelect { get; init; }

        /// <summary>Options per page. 0 puts every option on a single page.</summary>
        public int PageSize { get; init; }
    }

    /// <summary>Outcome of a chest menu.</summary>
    public sealed class ChestMenuResult
    {
        public string Player { get; init; } = "";
        public string MenuId { get; init; } = "";

        /// <summary>First (or only) selected option; null when nothing was selected.</summary>
        public ChestMenuOption? Option { get; init; }

        /// <summary>Every selected option in display order (single select returns at most one).</summary>
        public IReadOnlyList<ChestMenuOption> Options { get; init; } = Array.Empty<ChestMenuOption>();

        /// <summary>True when a multi-select menu was submitted with <c>/menu confirm</c>.</summary>
        public bool Confirmed { get; init; }

        /// <summary>True when the player took nothing before the timeout.</summary>
        public bool TimedOut { get; init; }

        /// <summary>True when the menu was cancelled (plugin reload, player left, replaced).</summary>
        public bool Cancelled { get; init; }

        public string? Error { get; init; }
    }

    /// <summary>
    /// Chest-based selection menus for vanilla clients. The host places a temporary chest next to
    /// the player whose slots are the options; taking a token item is the selection. The option item
    /// itself is the reward (it stays in the player's inventory), so no server-side inventory edits
    /// are needed and nothing can be duplicated.
    ///
    /// The vanilla chest UI has no buttons, so navigation and confirmation are driven from chat:
    /// <c>/menu next</c>, <c>/menu prev</c>, <c>/menu confirm</c>, <c>/menu cancel</c> and
    /// <c>/menu status</c>. Multi-select keeps every taken token and putting one back into the
    /// chest removes it from the selection.
    /// </summary>
    public interface IChestMenuService
    {
        /// <summary>
        /// Places the menu chest next to <paramref name="player"/>. Returns null when the menu was
        /// created, otherwise a readable error (unknown player, occupied tiles, no permission).
        /// Only one menu per player: an existing one is cancelled and replaced.
        /// </summary>
        string? Show(
            string player,
            string title,
            IReadOnlyList<ChestMenuOption> options,
            Action<ChestMenuResult> onSelected,
            int timeoutSeconds = 60);

        /// <summary>
        /// Same as <see cref="Show"/> with optional paging and multi-select. Paging and confirmation
        /// use the <c>/menu</c> chat command; taking an option token selects it.
        /// </summary>
        string? ShowPaged(
            string player,
            string title,
            IReadOnlyList<ChestMenuOption> options,
            Action<ChestMenuResult> onSelected,
            ChestMenuLayout layout,
            int timeoutSeconds = 60);

        /// <summary>Cancels the player's menu; the callback receives a cancelled result.</summary>
        bool Cancel(string player);

        /// <summary>Players that currently have an open chest menu.</summary>
        IReadOnlyList<string> ActivePlayers { get; }
    }

    /// <summary>Registry of live chest menus; ticked from the simulation loop.</summary>
    internal static class PluginChestMenus
    {
        internal const string MenuKey = "ValleyRain.ChestMenu";
        internal const string OptionKey = "ValleyRain.ChestMenu.Option";

        internal sealed class Session
        {
            public string PluginName = "";
            public string MenuId = "";
            public long PlayerId;
            public string PlayerName = "";
            public string LocationName = "";
            public int TileX;
            public int TileY;
            public string Title = "";

            /// <summary>Every option of the menu, across all pages, keyed by option key.</summary>
            public Dictionary<string, ChestMenuOption> Options = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>Option keys in display order.</summary>
            public List<string> Order = new();

            public Chest? Chest;
            public bool MultiSelect;
            public int PageSize;
            public int Page = 1;
            public int PageCount = 1;
            public int LastSelectionCount;
            public Action<ChestMenuResult>? Callback;
            public DateTime ExpiresAtUtc;
        }

        private static readonly List<Session> _sessions = new();
        private static readonly object _sync = new();
        private static int _counter;

        public static void Add(Session session)
        {
            lock (_sync)
            {
                _sessions.Add(session);
            }
        }

        /// <summary>Cancels every session of a plugin (pause/disable/reload/shutdown).</summary>
        public static void CancelPlugin(string pluginName, string reason)
        {
            List<Session> cancelled;
            lock (_sync)
            {
                cancelled = _sessions.Where(session =>
                    string.Equals(session.PluginName, pluginName, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (Session session in cancelled)
                    _sessions.Remove(session);
            }

            foreach (Session session in cancelled)
            {
                CleanupChest(session);
                Finish(session, new ChestMenuResult
                {
                    Player = session.PlayerName,
                    MenuId = session.MenuId,
                    Cancelled = true,
                    Error = reason
                });
            }
        }

        public static bool Cancel(string pluginName, string player)
        {
            Session? session = null;
            lock (_sync)
            {
                session = _sessions.FirstOrDefault(item =>
                    string.Equals(item.PluginName, pluginName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(item.PlayerName, player, StringComparison.OrdinalIgnoreCase));
                if (session != null)
                    _sessions.Remove(session);
            }

            if (session == null)
                return false;

            CleanupChest(session);
            Finish(session, new ChestMenuResult
            {
                Player = session.PlayerName,
                MenuId = session.MenuId,
                Cancelled = true,
                Error = "菜单已取消"
            });
            return true;
        }

        public static IReadOnlyList<string> ActivePlayers(string pluginName)
        {
            lock (_sync)
            {
                return _sessions
                    .Where(session => string.Equals(session.PluginName, pluginName, StringComparison.OrdinalIgnoreCase))
                    .Select(session => session.PlayerName)
                    .ToArray();
            }
        }

        /// <summary>
        /// Handles <c>/menu &lt;action&gt;</c> for the sender. Returns a chat reply, or null when the
        /// action already replied (page changes announce themselves). Runs on the main thread.
        /// </summary>
        internal static string? HandleChatAction(string senderName, long senderId, string action)
        {
            Session? session = null;
            lock (_sync)
            {
                session = _sessions.FirstOrDefault(item =>
                    (senderId != 0 && item.PlayerId == senderId) ||
                    string.Equals(item.PlayerName, senderName, StringComparison.OrdinalIgnoreCase));
            }

            if (session == null)
                return "当前没有打开的箱子菜单。";

            Farmer? farmer = PluginPlayers.Resolve(session.PlayerId);
            if (farmer == null || !IsOnline(farmer))
                return "你已不在线。";

            string verb = (action ?? "").Trim().ToLowerInvariant();
            switch (verb)
            {
                case "next":
                case "prev":
                    if (session.PageCount <= 1)
                        return "该菜单只有一页。";
                    ChangePage(session, farmer, verb == "next" ? 1 : -1);
                    return null;

                case "confirm":
                    List<ChestMenuOption> selected = CollectSelection(session, farmer);
                    if (selected.Count == 0)
                        return "还没有选择任何物品。";
                    Remove(session);
                    CleanupChest(session);
                    Finish(session, new ChestMenuResult
                    {
                        Player = session.PlayerName,
                        MenuId = session.MenuId,
                        Option = selected[0],
                        Options = selected,
                        Confirmed = true
                    });
                    return $"已提交选择（{selected.Count} 项）。";

                case "cancel":
                    Remove(session);
                    CleanupChest(session);
                    Finish(session, new ChestMenuResult
                    {
                        Player = session.PlayerName,
                        MenuId = session.MenuId,
                        Cancelled = true,
                        Error = "玩家取消了菜单"
                    });
                    return "已取消菜单。";

                case "status":
                    int count = CollectSelection(session, farmer).Count;
                    return session.PageCount > 1
                        ? $"第 {session.Page}/{session.PageCount} 页，已选择 {count} 项。"
                        : $"已选择 {count} 项。";

                default:
                    return "用法：/menu <next|prev|confirm|cancel|status>";
            }
        }

        /// <summary>Runs on the simulation thread: resolves selections, timeouts and disconnects.</summary>
        internal static void Tick()
        {
            Session[] snapshot;
            lock (_sync)
            {
                if (_sessions.Count == 0)
                    return;
                snapshot = _sessions.ToArray();
            }

            foreach (Session session in snapshot)
            {
                try
                {
                    ProcessSession(session);
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"Chest menu '{session.MenuId}' failed: {ex.Message}");
                    Remove(session);
                    CleanupChest(session);
                    Finish(session, new ChestMenuResult
                    {
                        Player = session.PlayerName,
                        MenuId = session.MenuId,
                        Cancelled = true,
                        Error = ex.Message
                    });
                }
            }
        }

        private static void ProcessSession(Session session)
        {
            Farmer? farmer = PluginPlayers.Resolve(session.PlayerId);
            if (farmer == null || !IsOnline(farmer))
            {
                Remove(session);
                CleanupChest(session);
                Finish(session, new ChestMenuResult
                {
                    Player = session.PlayerName,
                    MenuId = session.MenuId,
                    Cancelled = true,
                    Error = "玩家已离线"
                });
                return;
            }

            if (!session.MultiSelect)
            {
                if (TryResolveSelection(session, farmer, out ChestMenuOption? option))
                {
                    Remove(session);
                    CleanupChest(session);
                    Finish(session, new ChestMenuResult
                    {
                        Player = session.PlayerName,
                        MenuId = session.MenuId,
                        Option = option,
                        Options = option == null ? Array.Empty<ChestMenuOption>() : new[] { option }
                    });
                    return;
                }
            }
            else
            {
                ReportSelection(session, farmer);
            }

            if (DateTime.UtcNow >= session.ExpiresAtUtc)
            {
                Remove(session);
                CleanupChest(session);
                List<ChestMenuOption> selected = CollectSelection(session, farmer);
                Finish(session, new ChestMenuResult
                {
                    Player = session.PlayerName,
                    MenuId = session.MenuId,
                    Option = selected.Count > 0 ? selected[0] : null,
                    Options = selected,
                    TimedOut = true
                });
            }
        }

        private static void Remove(Session session)
        {
            lock (_sync)
            {
                _sessions.Remove(session);
            }
        }

        internal static string NextId(string pluginName) =>
            $"{pluginName}#{++_counter}";

        private static bool IsOnline(Farmer farmer) =>
            (Game1.player != null && farmer.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID) ||
            Game1.otherFarmers.ContainsKey(farmer.UniqueMultiplayerID);

        /// <summary>Option keys currently held in the backpack (tokens taken from the chest).</summary>
        private static HashSet<string> CollectHeldKeys(Session session, Farmer farmer)
        {
            var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Item item in farmer.Items)
            {
                if (item == null || !item.modData.TryGetValue(MenuKey, out string? menuId))
                    continue;
                if (!string.Equals(menuId, session.MenuId, StringComparison.Ordinal))
                    continue;
                if (!item.modData.TryGetValue(OptionKey, out string? key))
                    continue;
                if (session.Options.ContainsKey(key))
                    held.Add(key);
            }

            return held;
        }

        private static List<ChestMenuOption> CollectSelection(Session session, Farmer farmer)
        {
            HashSet<string> held = CollectHeldKeys(session, farmer);
            return session.Order
                .Where(held.Contains)
                .Select(key => session.Options[key])
                .ToList();
        }

        private static void ReportSelection(Session session, Farmer farmer)
        {
            List<ChestMenuOption> selected = CollectSelection(session, farmer);
            if (selected.Count == session.LastSelectionCount)
                return;

            session.LastSelectionCount = selected.Count;
            string labels = selected.Count == 0
                ? "（无）"
                : string.Join("、", selected.Select(option => option.Label));
            ServerChat.SendTo(farmer.UniqueMultiplayerID,
                $"[菜单] 已选择 {selected.Count} 项：{labels}（输入 /menu confirm 提交）");
        }

        private static void ChangePage(Session session, Farmer farmer, int delta)
        {
            if (session.PageCount <= 1)
                return;

            session.Page = ((session.Page - 1 + delta) % session.PageCount + session.PageCount)
                           % session.PageCount + 1;
            RenderPage(session, farmer);
            ServerChat.SendTo(farmer.UniqueMultiplayerID,
                $"[菜单] 第 {session.Page}/{session.PageCount} 页。");
            Log.Info("Plugins",
                $"Chest menu '{session.MenuId}' page {session.Page}/{session.PageCount} for {session.PlayerName}.");
        }

        internal static void RenderPage(Session session, Farmer farmer)
        {
            Chest? chest = session.Chest;
            if (chest == null)
                return;

            // Options the player already took stay selected; do not put a second copy in the chest.
            HashSet<string> held = session.MultiSelect
                ? CollectHeldKeys(session, farmer)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            chest.Items.Clear();

            int pageSize = session.PageSize <= 0 ? session.Order.Count : session.PageSize;
            int start = (session.Page - 1) * pageSize;
            foreach (string key in session.Order.Skip(start).Take(pageSize))
            {
                if (held.Contains(key))
                    continue;
                chest.Items.Add(CreateOptionItem(session, session.Options[key], key));
            }

            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("chestmenu");
        }

        private static Item CreateOptionItem(Session session, ChestMenuOption option, string key)
        {
            Item? item = ItemRegistry.Create(
                PluginGameActions.NormalizeItemId(option.ItemId),
                Math.Clamp(option.Count, 1, 999),
                Math.Clamp(option.Quality, 0, 4),
                true);
            if (item == null)
                throw new InvalidOperationException($"无法创建选项物品 '{option.ItemId}'。");

            item.modData[MenuKey] = session.MenuId;
            item.modData[OptionKey] = key;
            return item;
        }

        private static bool TryResolveSelection(Session session, Farmer farmer, out ChestMenuOption? option)
        {
            option = null;
            foreach (Item item in farmer.Items.ToArray())
            {
                if (item == null || !item.modData.TryGetValue(MenuKey, out string? menuId))
                    continue;
                if (!string.Equals(menuId, session.MenuId, StringComparison.Ordinal))
                    continue;
                if (!item.modData.TryGetValue(OptionKey, out string? key) ||
                    !session.Options.TryGetValue(key, out ChestMenuOption? match))
                    continue;

                option = match;
                return true;
            }

            return false;
        }

        internal static void CleanupChest(Session session)
        {
            try
            {
                GameLocation? location = Game1.getLocationFromName(session.LocationName);
                if (location == null)
                    return;

                var tile = new Microsoft.Xna.Framework.Vector2(session.TileX, session.TileY);
                if (location.objects.TryGetValue(tile, out StardewValley.Object? obj) &&
                    obj is Chest chest &&
                    chest.modData.TryGetValue(MenuKey, out string? menuId) &&
                    string.Equals(menuId, session.MenuId, StringComparison.Ordinal))
                {
                    location.objects.Remove(tile);
                    Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("chestmenu");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Chest menu cleanup failed: {ex.Message}");
            }
        }

        private static void Finish(Session session, ChestMenuResult result)
        {
            try
            {
                session.Callback?.Invoke(result);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Chest menu callback '{session.MenuId}' threw: {ex.Message}");
            }
        }
    }

    internal sealed class PluginChestMenuService : IChestMenuService, IDisposable
    {
        private readonly string _pluginName;
        private readonly PluginAccess _access;

        public PluginChestMenuService(string pluginName, PluginAccess access)
        {
            _pluginName = pluginName;
            _access = access;
        }

        public IReadOnlyList<string> ActivePlayers => PluginChestMenus.ActivePlayers(_pluginName);

        public string? Show(
            string player,
            string title,
            IReadOnlyList<ChestMenuOption> options,
            Action<ChestMenuResult> onSelected,
            int timeoutSeconds = 60) =>
            ShowCore(player, title, options, onSelected, multiSelect: false, pageSize: 0, timeoutSeconds);

        public string? ShowPaged(
            string player,
            string title,
            IReadOnlyList<ChestMenuOption> options,
            Action<ChestMenuResult> onSelected,
            ChestMenuLayout layout,
            int timeoutSeconds = 60) =>
            ShowCore(player, title, options, onSelected,
                layout?.MultiSelect ?? false, layout?.PageSize ?? 0, timeoutSeconds);

        private string? ShowCore(
            string player,
            string title,
            IReadOnlyList<ChestMenuOption> options,
            Action<ChestMenuResult> onSelected,
            bool multiSelect,
            int pageSize,
            int timeoutSeconds)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (options == null || options.Count == 0)
                return "菜单至少需要一个选项。";

            bool paged = pageSize > 0;
            if (!multiSelect && !paged && options.Count > 24)
                return "选项过多（最多 24 个）；需要更多选项时使用 ShowPaged 分页。";
            if (multiSelect || paged)
            {
                if (options.Count > 100)
                    return "选项过多（最多 100 个）。";
            }

            int effectivePageSize = options.Count;
            if (paged)
                effectivePageSize = Math.Clamp(pageSize, 1, 36);

            Farmer? farmer = ResolveFarmer(player);
            if (farmer == null)
                return $"找不到在线玩家 '{player}'。";

            GameLocation? location = farmer.currentLocation ?? Game1.currentLocation;
            if (location == null)
                return "玩家当前不在任何地点。";

            (int X, int Y)? tile = FindFreeTile(location, farmer);
            if (tile == null)
                return "玩家身旁没有空位放置菜单箱子。";

            var session = new PluginChestMenus.Session
            {
                PluginName = _pluginName,
                MenuId = PluginChestMenus.NextId(_pluginName),
                PlayerId = farmer.UniqueMultiplayerID,
                PlayerName = farmer.Name,
                LocationName = location.NameOrUniqueName,
                TileX = tile.Value.X,
                TileY = tile.Value.Y,
                Title = title ?? "",
                MultiSelect = multiSelect,
                PageSize = paged ? effectivePageSize : 0,
                PageCount = paged ? (options.Count + effectivePageSize - 1) / effectivePageSize : 1,
                Callback = onSelected,
                ExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 5, 600))
            };

            foreach (ChestMenuOption option in options)
            {
                if (string.IsNullOrWhiteSpace(option.ItemId))
                    return "选项缺少 ItemId。";

                string key = string.IsNullOrWhiteSpace(option.Key) ? option.ItemId : option.Key;
                if (session.Options.ContainsKey(key))
                    return $"选项 key 重复：{key}";

                session.Options[key] = option;
                session.Order.Add(key);
            }

            var chest = new Chest(false, "(BC)130");
            chest.TileLocation = new Microsoft.Xna.Framework.Vector2(session.TileX, session.TileY);
            chest.modData[PluginChestMenus.MenuKey] = session.MenuId;
            session.Chest = chest;

            try
            {
                PluginChestMenus.RenderPage(session, farmer);
            }
            catch (Exception ex)
            {
                return ex.Message;
            }

            // Replacing an existing menu for this player keeps semantics predictable.
            PluginChestMenus.Cancel(_pluginName, farmer.Name);

            location.objects[chest.TileLocation] = chest;
            PluginChestMenus.Add(session);
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("chestmenu");

            if (!string.IsNullOrWhiteSpace(session.Title))
            {
                string hint = DescribeHint(session);
                ServerChat.SendTo(farmer.UniqueMultiplayerID,
                    $"[菜单] {session.Title}：{hint}（{session.ExpiresAtUtc.ToLocalTime():HH:mm:ss} 前有效）。");
            }

            return null;
        }

        private static string DescribeHint(PluginChestMenus.Session session)
        {
            var parts = new List<string>
            {
                session.MultiSelect ? "拿取物品即选中（物品归你，放回箱子可取消）" : "从身旁的箱子中拿取一项"
            };

            if (session.MultiSelect)
                parts.Add("输入 /menu confirm 提交");
            if (session.PageCount > 1)
                parts.Add($"第 1/{session.PageCount} 页，输入 /menu next 或 /menu prev 翻页");
            if (session.PageCount > 1 || session.MultiSelect)
                parts.Add("/menu cancel 取消");

            return string.Join("；", parts);
        }

        public bool Cancel(string player) => PluginChestMenus.Cancel(_pluginName, player);

        public void Dispose() => PluginChestMenus.CancelPlugin(_pluginName, "插件已卸载");

        private static Farmer? ResolveFarmer(string player)
        {
            if (string.IsNullOrWhiteSpace(player))
                return null;

            return Game1.getAllFarmers().FirstOrDefault(farmer =>
                farmer != null &&
                (string.Equals(farmer.Name, player, StringComparison.OrdinalIgnoreCase) ||
                 farmer.UniqueMultiplayerID.ToString() == player));
        }

        private static (int X, int Y)? FindFreeTile(GameLocation location, Farmer farmer)
        {
            int px = (int)farmer.TilePoint.X;
            int py = (int)farmer.TilePoint.Y;
            (int X, int Y)[] candidates =
            {
                (px + 1, py), (px - 1, py), (px, py + 1), (px, py - 1),
                (px + 1, py + 1), (px - 1, py - 1)
            };

            foreach ((int x, int y) in candidates)
            {
                var tile = new Microsoft.Xna.Framework.Vector2(x, y);
                if (!location.isTileOnMap(tile) || location.objects.ContainsKey(tile))
                    continue;
                return (x, y);
            }

            return null;
        }
    }
}
