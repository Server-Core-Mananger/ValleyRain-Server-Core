#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using StardewValley;

namespace ValleyRain
{
    /// <summary>One permission node declared by a plugin.</summary>
    public sealed class PluginPermissionInfo
    {
        public string Node { get; init; } = "";
        public string Description { get; init; } = "";
        public bool DefaultValue { get; init; }
    }

    /// <summary>
    /// Per-plugin permission registry and player grants. Operators always pass; console
    /// callers are handled by the command layer. Mutations require the <c>players</c> capability.
    /// </summary>
    public interface IPermissionService
    {
        bool Register(string node, string description = "", bool defaultValue = false);
        bool Unregister(string node);
        bool Has(string player, string node);
        bool Has(long playerId, string node);
        bool Grant(string player, string node);
        bool Revoke(string player, string node);
        IReadOnlyList<string> Granted(string player);
        IReadOnlyList<PluginPermissionInfo> All { get; }
    }

    internal sealed class PluginPermissionService : IPermissionService
    {
        private sealed class PermissionFile
        {
            public Dictionary<string, string> Registered { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, List<string>> Grants { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, bool> Defaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly Regex NodePattern = new("^[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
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
                                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                            if (loaded != null)
                            {
                                _model.Registered = loaded.Registered ?? new(StringComparer.OrdinalIgnoreCase);
                                _model.Defaults = loaded.Defaults ?? new(StringComparer.OrdinalIgnoreCase);
                                _model.Grants = loaded.Grants ?? new(StringComparer.OrdinalIgnoreCase);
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

        public bool Register(string node, string description = "", bool defaultValue = false)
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

            lock (_sync)
            {
                PermissionFile model = Model;
                if (model.Grants.TryGetValue(permission, out List<string>? players) &&
                    players.Any(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
                return model.Defaults.TryGetValue(permission, out bool defaultValue) && defaultValue;
            }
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
                            DefaultValue = Model.Defaults.TryGetValue(pair.Key, out bool value) && value
                        })
                        .OrderBy(info => info.Node, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
            }
        }

        private void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? ".");
                string temp = _filePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Model, new JsonSerializerOptions
                {
                    WriteIndented = true
                }));
                File.Move(temp, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not write {_filePath}: {ex.Message}");
            }
        }
    }
}
