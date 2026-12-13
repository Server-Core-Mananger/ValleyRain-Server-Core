#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using StardewValley;

namespace ValleyRain
{
    /// <summary>Bukkit-style default for a permission node that has no explicit grant.</summary>
    public enum PermissionDefault
    {
        /// <summary>Everyone is denied unless granted.</summary>
        False = 0,

        /// <summary>Everyone is allowed unless the node is explicitly revoked.</summary>
        True = 1,

        /// <summary>Only operators are allowed by default.</summary>
        Operator = 2,

        /// <summary>Everyone except operators is allowed by default.</summary>
        NotOperator = 3
    }

    /// <summary>One permission node declared by a plugin.</summary>
    public sealed class PluginPermissionInfo
    {
        public string Node { get; init; } = "";
        public string Description { get; init; } = "";

        /// <summary>Tri-state (or quad-state) default; see <see cref="PermissionDefault"/>.</summary>
        public PermissionDefault Default { get; init; } = PermissionDefault.False;

        /// <summary>True only for <see cref="PermissionDefault.True"/>; kept for older callers.</summary>
        public bool DefaultValue => Default == PermissionDefault.True;
    }

    /// <summary>One permission group: a named set of nodes, optionally inheriting other groups.</summary>
    public sealed class PluginPermissionGroupInfo
    {
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public IReadOnlyList<string> Nodes { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Parents { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Players { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Per-plugin permission registry and player grants. Operators always pass; console
    /// callers are handled by the command layer. Mutations require the <c>players</c> capability.
    ///
    /// Nodes are dot separated (<c>shop.buy</c>). Grants accept <c>*</c> (everything) and
    /// <c>parent.*</c> (the whole subtree); unregistered nodes inherit the closest registered
    /// ancestor default, so declaring <c>shop</c> gives <c>shop.buy</c> a fallback.
    /// Groups hold nodes and can inherit other groups (cycles are ignored while resolving).
    /// </summary>
    public interface IPermissionService
    {
        bool Register(string node, string description = "", bool defaultValue = false);

        /// <summary>Registers a node with a Bukkit-style default (False/True/Operator/NotOperator).</summary>
        bool Register(string node, string description, PermissionDefault defaultValue);

        bool Unregister(string node);
        bool Has(string player, string node);
        bool Has(long playerId, string node);
        bool Grant(string player, string node);
        bool Revoke(string player, string node);
        IReadOnlyList<string> Granted(string player);
        IReadOnlyList<PluginPermissionInfo> All { get; }

        // ---------------------------------------------------------------- groups

        IReadOnlyList<PluginPermissionGroupInfo> Groups { get; }
        bool CreateGroup(string group, string description = "");
        bool DeleteGroup(string group);
        bool GroupGrant(string group, string node);
        bool GroupRevoke(string group, string node);
        bool GroupInherit(string group, string parent);
        bool GroupUninherit(string group, string parent);
        bool AddToGroup(string player, string group);
        bool RemoveFromGroup(string player, string group);
        IReadOnlyList<string> GroupsOf(string player);

        // ---------------------------------------------------------------- temporary attachments

        /// <summary>
        /// Grants <paramref name="node"/> for a limited time (Bukkit <c>PermissionAttachment</c>
        /// equivalent). Dispose the handle to revoke early; expiry is checked lazily on lookup.
        /// </summary>
        IDisposable Attach(string player, string node, TimeSpan duration);

        /// <summary>Nodes currently active through attachments (expired ones are pruned).</summary>
        IReadOnlyList<string> Temporary(string player);

        // ---------------------------------------------------------------- external providers

        /// <summary>Registers a global permission source consulted before built-in data.</summary>
        bool RegisterProvider(IExternalPermissionProvider provider);

        bool UnregisterProvider(string name);

        IReadOnlyList<string> Providers { get; }
    }

    /// <summary>
    /// Optional external permission source (e.g. a permission-manager plugin). Providers are
    /// consulted before the built-in grants/defaults; return <c>null</c> to abstain.
    /// </summary>
    public interface IExternalPermissionProvider
    {
        string Name { get; }

        /// <summary>Higher values are asked first.</summary>
        int Priority { get; }

        /// <summary>Decides one lookup. Return null to fall through to the next source.</summary>
        bool? Check(string pluginName, string player, string node);
    }

    /// <summary>Global registry of external providers shared by every plugin's permission service.</summary>
    internal static class PluginPermissionProviders
    {
        [ThreadStatic] private static bool _resolving;

        private static readonly List<IExternalPermissionProvider> _providers = new();
        private static readonly object _sync = new();

        public static bool Register(IExternalPermissionProvider provider)
        {
            if (provider == null || string.IsNullOrWhiteSpace(provider.Name))
                return false;
            lock (_sync)
            {
                _providers.RemoveAll(item => string.Equals(item.Name, provider.Name, StringComparison.OrdinalIgnoreCase));
                _providers.Add(provider);
            }
            return true;
        }

        public static bool Unregister(string name)
        {
            lock (_sync)
            {
                return _providers.RemoveAll(item =>
                    string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
            }
        }

        public static IReadOnlyList<string> Names
        {
            get
            {
                lock (_sync)
                {
                    return _providers.Select(item => item.Name).ToArray();
                }
            }
        }

        public static bool? Resolve(string pluginName, string player, string node)
        {
            if (_resolving)
                return null;

            IExternalPermissionProvider[] snapshot;
            lock (_sync)
            {
                snapshot = _providers.OrderByDescending(item => item.Priority).ToArray();
            }
            if (snapshot.Length == 0)
                return null;

            _resolving = true;
            try
            {
                foreach (IExternalPermissionProvider provider in snapshot)
                {
                    try
                    {
                        bool? result = provider.Check(pluginName, player, node);
                        if (result.HasValue)
                            return result;
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Plugins", $"Permission provider '{provider.Name}' failed：{ex.Message}");
                    }
                }
            }
            finally
            {
                _resolving = false;
            }

            return null;
        }
    }

    internal sealed class PluginPermissionService : IPermissionService, IDisposable
    {
        private readonly List<string> _ownedProviders = new();
        private sealed class GroupEntry
        {
            public string Description { get; set; } = "";
            public List<string> Nodes { get; set; } = new();
            public List<string> Parents { get; set; } = new();
            public List<string> Players { get; set; } = new();
        }

        private sealed class PermissionFile
        {
            public Dictionary<string, string> Registered { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, List<string>> Grants { get; set; } = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>Keeps the old <c>true/false</c> JSON readable through the converter.</summary>
            public Dictionary<string, PermissionDefault> Defaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, GroupEntry> Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class Attachment : IDisposable
        {
            public string Player = "";
            public string Node = "";
            public DateTime ExpiresAtUtc;
            public bool Disposed;

            public void Dispose() => Disposed = true;
        }

        private readonly List<Attachment> _attachments = new();

        /// <summary>Reads both legacy booleans and the current enum names.</summary>
        private sealed class PermissionDefaultConverter : JsonConverter<PermissionDefault>
        {
            public override PermissionDefault Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.True)
                    return PermissionDefault.True;
                if (reader.TokenType == JsonTokenType.False)
                    return PermissionDefault.False;

                if (reader.TokenType == JsonTokenType.String &&
                    TryParse(reader.GetString(), out PermissionDefault parsed))
                {
                    return parsed;
                }

                return PermissionDefault.False;
            }

            public override void Write(Utf8JsonWriter writer, PermissionDefault value, JsonSerializerOptions options) =>
                writer.WriteStringValue(value.ToString());
        }

        private static bool TryParse(string? text, out PermissionDefault value)
        {
            string normalized = (text ?? "").Trim();
            if (normalized.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                value = PermissionDefault.True;
                return true;
            }
            if (normalized.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                value = PermissionDefault.False;
                return true;
            }
            if (normalized.Equals("op", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("operator", StringComparison.OrdinalIgnoreCase))
            {
                value = PermissionDefault.Operator;
                return true;
            }
            if (normalized.Equals("notop", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("not_op", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("notoperator", StringComparison.OrdinalIgnoreCase))
            {
                value = PermissionDefault.NotOperator;
                return true;
            }

            return Enum.TryParse(normalized, ignoreCase: true, out value);
        }

        private static readonly Regex NodePattern = new("^[A-Za-z0-9_.*-]+$", RegexOptions.Compiled);
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Converters = { new PermissionDefaultConverter() }
        };
        private readonly PluginAccess _access;
        private readonly string _filePath;
        private readonly object _sync = new();
        private PermissionFile? _model;

        public PluginPermissionService(PluginAccess access, string dataDirectory, string pluginName)
        {
            _access = access;
            _filePath = Path.Combine(dataDirectory, "permissions.json");
        }

        private PermissionFile Model
        {
            get
            {
                lock (_sync)
                {
                    if (_model != null)
                        return _model;

                    _model = new PermissionFile();
                    try
                    {
                        if (File.Exists(_filePath))
                        {
                            PermissionFile? loaded = JsonSerializer.Deserialize<PermissionFile>(
                                File.ReadAllText(_filePath),
                                SerializerOptions);
                            if (loaded != null)
                            {
                                _model.Registered = loaded.Registered ?? new(StringComparer.OrdinalIgnoreCase);
                                _model.Defaults = loaded.Defaults ?? new(StringComparer.OrdinalIgnoreCase);
                                _model.Grants = loaded.Grants ?? new(StringComparer.OrdinalIgnoreCase);
                                _model.Groups = loaded.Groups ?? new(StringComparer.OrdinalIgnoreCase);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        CorruptFileGuard.Quarantine(_filePath, ex);
                    }
                    return _model;
                }
            }
        }

        public bool Register(string node, string description = "", bool defaultValue = false) =>
            Register(node, description, defaultValue ? PermissionDefault.True : PermissionDefault.False);

        public bool Register(string node, string description, PermissionDefault defaultValue)
        {
            string value = (node ?? "").Trim();
            if (!NodePattern.IsMatch(value))
                return false;

            lock (_sync)
            {
                Model.Registered[value] = description ?? "";
                Model.Defaults[value] = defaultValue;
                SaveLocked();
            }
            return true;
        }

        public bool Unregister(string node)
        {
            string value = (node ?? "").Trim();
            lock (_sync)
            {
                bool removed = Model.Registered.Remove(value);
                Model.Defaults.Remove(value);
                Model.Grants.Remove(value);
                if (removed)
                    SaveLocked();
                return removed;
            }
        }

        public bool Has(string player, string node)
        {
            string name = (player ?? "").Trim();
            string permission = (node ?? "").Trim();
            if (name.Length == 0 || permission.Length == 0)
                return false;
            if (OpStore.IsOpName(name))
                return true;

            bool? external = PluginPermissionProviders.Resolve(_access.PluginName, name, permission);
            if (external.HasValue)
                return external.Value;

            lock (_sync)
            {
                PermissionFile model = Model;
                HashSet<string> nodes = EffectiveNodes(model, name);
                return IsGranted(nodes, permission) || ResolveDefault(model, name, permission);
            }
        }

        /// <summary>Explicit grants plus every node from the player's groups (recursive parents).</summary>
        private HashSet<string> EffectiveNodes(PermissionFile model, string player)
        {
            var nodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, List<string>> pair in model.Grants)
            {
                if (pair.Value.Any(value => string.Equals(value, player, StringComparison.OrdinalIgnoreCase)))
                    nodes.Add(pair.Key);
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, GroupEntry> pair in model.Groups)
            {
                if (pair.Value.Players.Any(value => string.Equals(value, player, StringComparison.OrdinalIgnoreCase)))
                    CollectGroupNodes(model, pair.Key, nodes, visited);
            }

            DateTime now = DateTime.UtcNow;
            _attachments.RemoveAll(attachment => attachment.Disposed || attachment.ExpiresAtUtc <= now);
            foreach (Attachment attachment in _attachments)
            {
                if (string.Equals(attachment.Player, player, StringComparison.OrdinalIgnoreCase))
                    nodes.Add(attachment.Node);
            }

            return nodes;
        }

        private static void CollectGroupNodes(
            PermissionFile model,
            string group,
            HashSet<string> nodes,
            HashSet<string> visited)
        {
            if (!visited.Add(group) || !model.Groups.TryGetValue(group, out GroupEntry? entry))
                return;

            foreach (string node in entry.Nodes)
                nodes.Add(node);
            foreach (string parent in entry.Parents)
                CollectGroupNodes(model, parent, nodes, visited);
        }

        /// <summary>Exact grant, <c>*</c>, or any <c>parent.*</c> covering the node.</summary>
        private static bool IsGranted(HashSet<string> nodes, string node)
        {
            if (nodes.Contains("*") || nodes.Contains(node))
                return true;

            // A parent grant does not imply children (Bukkit semantics); only parent.* does.
            string current = node;
            while (true)
            {
                int dot = current.LastIndexOf('.');
                if (dot <= 0)
                    break;
                current = current[..dot];
                if (nodes.Contains(current + ".*"))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Unregistered nodes inherit the closest registered ancestor default, so declaring
        /// <c>shop</c> also documents <c>shop.buy</c>.
        /// </summary>
        private static bool ResolveDefault(PermissionFile model, string player, string node)
        {
            string current = node;
            while (true)
            {
                if (model.Defaults.TryGetValue(current, out PermissionDefault mode))
                {
                    return mode switch
                    {
                        PermissionDefault.True => true,
                        PermissionDefault.Operator => OpStore.IsOpName(player),
                        PermissionDefault.NotOperator => !OpStore.IsOpName(player),
                        _ => false
                    };
                }

                int dot = current.LastIndexOf('.');
                if (dot <= 0)
                    break;
                current = current[..dot];
            }

            return false;
        }

        public bool Has(long playerId, string node)
        {
            if (playerId == 0)
                return false;
            if (OpStore.IsOp("", playerId))
                return true;
            Farmer? farmer = PluginPlayers.Resolve(playerId);
            return farmer != null && Has(farmer.Name, node);
        }

        public bool Grant(string player, string node)
        {
            if (!CanManageGrants())
                return false;

            bool changed = GrantCore(player, node);
            if (changed)
                Log.Info("PluginAudit", $"'{_access.PluginName}' Grant {player} -> {node}");
            return changed;
        }

        /// <summary>Server/WebUI-driven grant; bypasses the plugin's <c>players</c> capability.</summary>
        internal bool GrantFromServer(string player, string node) => GrantCore(player, node);

        private bool GrantCore(string player, string node)
        {
            // Granting a node only edits this plugin's own permission data; it does not read
            // player state, so it must also work from the operator console for chat-only plugins.
            string name = (player ?? "").Trim();
            string permission = (node ?? "").Trim();
            if (name.Length == 0 || permission.Length == 0)
                return false;

            lock (_sync)
            {
                if (!Model.Grants.TryGetValue(permission, out List<string>? players))
                {
                    players = new List<string>();
                    Model.Grants[permission] = players;
                }
                if (players.Any(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase)))
                    return true;
                players.Add(name);
                SaveLocked();
            }
            return true;
        }

        public bool Revoke(string player, string node)
        {
            if (!CanManageGrants())
                return false;

            bool changed = RevokeCore(player, node);
            if (changed)
                Log.Info("PluginAudit", $"'{_access.PluginName}' Revoke {player} -> {node}");
            return changed;
        }

        /// <summary>Server/WebUI-driven revoke; bypasses the plugin's <c>players</c> capability.</summary>
        internal bool RevokeFromServer(string player, string node) => RevokeCore(player, node);

        private bool RevokeCore(string player, string node)
        {
            string name = (player ?? "").Trim();
            string permission = (node ?? "").Trim();
            if (name.Length == 0 || permission.Length == 0)
                return false;

            lock (_sync)
            {
                if (!Model.Grants.TryGetValue(permission, out List<string>? players))
                    return false;
                int removed = players.RemoveAll(value =>
                    string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                    SaveLocked();
                return removed > 0;
            }
        }

        private bool CanManageGrants()
        {
            if (_access.Has(PluginPermissions.Players) || _access.Has("*"))
                return true;
            Log.Warn("Plugins", _access.Denied(PluginPermissions.Players));
            return false;
        }

        public IReadOnlyList<string> Granted(string player)
        {
            string name = (player ?? "").Trim();
            if (name.Length == 0)
                return Array.Empty<string>();

            lock (_sync)
            {
                return Model.Grants
                    .Where(pair => pair.Value.Any(value =>
                        string.Equals(value, name, StringComparison.OrdinalIgnoreCase)))
                    .Select(pair => pair.Key)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public IReadOnlyList<PluginPermissionGroupInfo> Groups
        {
            get
            {
                lock (_sync)
                {
                    return Model.Groups
                        .Select(pair => new PluginPermissionGroupInfo
                        {
                            Name = pair.Key,
                            Description = pair.Value.Description,
                            Nodes = pair.Value.Nodes.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray(),
                            Parents = pair.Value.Parents.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray(),
                            Players = pair.Value.Players.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray()
                        })
                        .OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
            }
        }

        public bool CreateGroup(string group, string description = "")
        {
            if (!CanManageGrants())
                return false;

            string name = (group ?? "").Trim();
            if (!NodePattern.IsMatch(name))
                return false;

            lock (_sync)
            {
                if (Model.Groups.ContainsKey(name))
                    return false;
                Model.Groups[name] = new GroupEntry { Description = description ?? "" };
                SaveLocked();
            }

            Log.Info("PluginAudit", $"'{_access.PluginName}' CreateGroup {name}");
            return true;
        }

        public bool DeleteGroup(string group)
        {
            if (!CanManageGrants())
                return false;

            string name = (group ?? "").Trim();
            bool removed;
            lock (_sync)
            {
                removed = Model.Groups.Remove(name);
                if (removed)
                {
                    foreach (GroupEntry entry in Model.Groups.Values)
                        entry.Parents.RemoveAll(parent => string.Equals(parent, name, StringComparison.OrdinalIgnoreCase));
                    SaveLocked();
                }
            }

            if (removed)
                Log.Info("PluginAudit", $"'{_access.PluginName}' DeleteGroup {name}");
            return removed;
        }

        public bool GroupGrant(string group, string node) => MutateGroupNode(group, node, add: true);

        public bool GroupRevoke(string group, string node) => MutateGroupNode(group, node, add: false);

        private bool MutateGroupNode(string group, string node, bool add)
        {
            if (!CanManageGrants())
                return false;

            string name = (group ?? "").Trim();
            string value = (node ?? "").Trim();
            if (name.Length == 0 || value.Length == 0 || !NodePattern.IsMatch(value))
                return false;

            bool changed;
            lock (_sync)
            {
                if (!Model.Groups.TryGetValue(name, out GroupEntry? entry))
                    return false;

                if (add)
                {
                    changed = !entry.Nodes.Contains(value, StringComparer.OrdinalIgnoreCase);
                    if (changed)
                        entry.Nodes.Add(value);
                }
                else
                {
                    changed = entry.Nodes.RemoveAll(item =>
                        string.Equals(item, value, StringComparison.OrdinalIgnoreCase)) > 0;
                }

                if (changed)
                    SaveLocked();
            }

            if (changed)
                Log.Info("PluginAudit", $"'{_access.PluginName}' Group{(add ? "Grant" : "Revoke")} {name} -> {value}");
            return changed;
        }

        public bool GroupInherit(string group, string parent) => MutateGroupParent(group, parent, add: true);

        public bool GroupUninherit(string group, string parent) => MutateGroupParent(group, parent, add: false);

        private bool MutateGroupParent(string group, string parent, bool add)
        {
            if (!CanManageGrants())
                return false;

            string name = (group ?? "").Trim();
            string value = (parent ?? "").Trim();
            if (name.Length == 0 || value.Length == 0 ||
                string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bool changed;
            lock (_sync)
            {
                if (!Model.Groups.TryGetValue(name, out GroupEntry? entry) ||
                    !Model.Groups.ContainsKey(value))
                {
                    return false;
                }

                if (add)
                {
                    changed = !entry.Parents.Contains(value, StringComparer.OrdinalIgnoreCase);
                    if (changed)
                        entry.Parents.Add(value);
                }
                else
                {
                    changed = entry.Parents.RemoveAll(item =>
                        string.Equals(item, value, StringComparison.OrdinalIgnoreCase)) > 0;
                }

                if (changed)
                    SaveLocked();
            }

            if (changed)
                Log.Info("PluginAudit", $"'{_access.PluginName}' GroupInherit {name} -> {value} ({(add ? "add" : "remove")})");
            return changed;
        }

        public bool AddToGroup(string player, string group) => MutateGroupPlayer(player, group, add: true);

        public bool RemoveFromGroup(string player, string group) => MutateGroupPlayer(player, group, add: false);

        private bool MutateGroupPlayer(string player, string group, bool add)
        {
            if (!CanManageGrants())
                return false;

            string name = (player ?? "").Trim();
            string value = (group ?? "").Trim();
            if (name.Length == 0 || value.Length == 0)
                return false;

            bool changed;
            lock (_sync)
            {
                if (!Model.Groups.TryGetValue(value, out GroupEntry? entry))
                    return false;

                if (add)
                {
                    changed = !entry.Players.Contains(name, StringComparer.OrdinalIgnoreCase);
                    if (changed)
                        entry.Players.Add(name);
                }
                else
                {
                    changed = entry.Players.RemoveAll(item =>
                        string.Equals(item, name, StringComparison.OrdinalIgnoreCase)) > 0;
                }

                if (changed)
                    SaveLocked();
            }

            if (changed)
                Log.Info("PluginAudit", $"'{_access.PluginName}' Group{(add ? "Add" : "Remove")} {name} -> {value}");
            return changed;
        }

        public IReadOnlyList<string> GroupsOf(string player)
        {
            string name = (player ?? "").Trim();
            if (name.Length == 0)
                return Array.Empty<string>();

            lock (_sync)
            {
                return Model.Groups
                    .Where(pair => pair.Value.Players.Any(value =>
                        string.Equals(value, name, StringComparison.OrdinalIgnoreCase)))
                    .Select(pair => pair.Key)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public IDisposable Attach(string player, string node, TimeSpan duration)
        {
            string name = (player ?? "").Trim();
            string value = (node ?? "").Trim();
            if (name.Length == 0 || value.Length == 0 || !NodePattern.IsMatch(value))
                return new Attachment { Disposed = true };

            TimeSpan lifetime = duration <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : duration;
            var attachment = new Attachment
            {
                Player = name,
                Node = value,
                ExpiresAtUtc = DateTime.UtcNow.Add(lifetime)
            };

            lock (_sync)
            {
                DateTime now = DateTime.UtcNow;
                _attachments.RemoveAll(item => item.Disposed || item.ExpiresAtUtc <= now);
                _attachments.Add(attachment);
            }

            Log.Info("PluginAudit",
                $"'{_access.PluginName}' Attach {name} -> {value}（{lifetime.TotalSeconds:0}s）");
            return attachment;
        }

        public IReadOnlyList<string> Temporary(string player)
        {
            string name = (player ?? "").Trim();
            if (name.Length == 0)
                return Array.Empty<string>();

            lock (_sync)
            {
                DateTime now = DateTime.UtcNow;
                _attachments.RemoveAll(attachment => attachment.Disposed || attachment.ExpiresAtUtc <= now);
                return _attachments
                    .Where(attachment => string.Equals(attachment.Player, name, StringComparison.OrdinalIgnoreCase))
                    .Select(attachment => attachment.Node)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public IReadOnlyList<string> Providers => PluginPermissionProviders.Names;

        public bool RegisterProvider(IExternalPermissionProvider provider)
        {
            if (provider == null || !PluginPermissionProviders.Register(provider))
                return false;

            lock (_sync)
            {
                _ownedProviders.RemoveAll(name =>
                    string.Equals(name, provider.Name, StringComparison.OrdinalIgnoreCase));
                _ownedProviders.Add(provider.Name);
            }

            Log.Info("PluginAudit", $"'{_access.PluginName}' RegisterProvider {provider.Name}");
            return true;
        }

        public bool UnregisterProvider(string name)
        {
            bool removed = PluginPermissionProviders.Unregister(name);
            lock (_sync)
            {
                _ownedProviders.RemoveAll(value =>
                    string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
            }

            if (removed)
                Log.Info("PluginAudit", $"'{_access.PluginName}' UnregisterProvider {name}");
            return removed;
        }

        public void Dispose()
        {
            string[] owned;
            lock (_sync)
            {
                owned = _ownedProviders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                _ownedProviders.Clear();
                _attachments.Clear();
            }

            foreach (string name in owned)
                PluginPermissionProviders.Unregister(name);
        }

        public IReadOnlyList<PluginPermissionInfo> All
        {
            get
            {
                lock (_sync)
                {
                    return Model.Registered
                        .Select(pair => new PluginPermissionInfo
                        {
                            Node = pair.Key,
                            Description = pair.Value,
                            Default = Model.Defaults.TryGetValue(pair.Key, out PermissionDefault value)
                                ? value
                                : PermissionDefault.False
                        })
                        .OrderBy(info => info.Node, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
            }
        }

        /// <summary>Read-only copy of every node grant, used by the WebUI permission editor.</summary>
        internal IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>> SnapshotGrants()
        {
            lock (_sync)
            {
                return Model.Grants
                    .Select(pair => new KeyValuePair<string, IReadOnlyList<string>>(
                        pair.Key,
                        pair.Value.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray()))
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        private void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? ".");
                string temp = _filePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Model, SerializerOptions));
                File.Move(temp, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not write {_filePath}: {ex.Message}");
            }
        }
    }
}
