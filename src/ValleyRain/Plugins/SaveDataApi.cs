#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ValleyRain
{
    /// <summary>
    /// Per-world plugin data, similar to SMAPI's save data API. Files live under
    /// <c>saves/&lt;world&gt;/plugin-data/&lt;plugin&gt;/&lt;key&gt;.json</c> and therefore move
    /// with the save folder when it is copied or renamed.
    /// </summary>
    public interface IPluginSaveData
    {
        /// <summary>False when no world folder is active yet.</summary>
        bool IsAvailable { get; }

        IReadOnlyList<string> Keys { get; }

        T? Read<T>(string key);
        bool Write<T>(string key, T value);
        bool Delete(string key);
    }

    internal sealed class PluginSaveData : IPluginSaveData
    {
        private static readonly Regex KeyPattern = new("^[A-Za-z0-9_.-]+$", RegexOptions.Compiled);

        // Plugin-owned types are read/written through the host mapper instead of
        // System.Text.Json, whose process-wide reflection caches pin the plugin ALC.
        private readonly PluginJsonSerializer _json = new();

        private readonly PluginAccess _access;
        private readonly string _pluginName;

        public PluginSaveData(PluginAccess access, string pluginName)
        {
            _access = access;
            _pluginName = pluginName;
        }

        private string Root => ResolveRoot(_pluginName);

        public bool IsAvailable => Root.Length > 0;

        public IReadOnlyList<string> Keys
        {
            get
            {
                string root = Root;
                if (root.Length == 0 || !Directory.Exists(root))
                    return Array.Empty<string>();
                try
                {
                    return Directory.EnumerateFiles(root, "*.json", SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFileNameWithoutExtension)
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .Select(name => name!)
                        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
                catch
                {
                    return Array.Empty<string>();
                }
            }
        }

        public T? Read<T>(string key)
        {
            string? path = ResolveFile(key);
            if (path == null || !File.Exists(path))
                return default;
            try
            {
                return _json.Deserialize<T>(File.ReadAllText(path)) ?? default;
            }
            catch (Exception ex)
            {
                CorruptFileGuard.Quarantine(path, ex);
                return default;
            }
        }

        public bool Write<T>(string key, T value)
        {
            if (!_access.Has(PluginPermissions.World))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
                return false;
            }

            string? path = ResolveFile(key);
            if (path == null)
                return false;

            try
            {
                Directory.CreateDirectory(Root);
                string temp = path + ".tmp";
                File.WriteAllText(temp, _json.Serialize(value));
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"写入存档数据 '{key}' 失败：{ex.Message}");
                return false;
            }
        }

        public bool Delete(string key)
        {
            if (!_access.Has(PluginPermissions.World))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
                return false;
            }

            string? path = ResolveFile(key);
            if (path == null || !File.Exists(path))
                return false;
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"删除存档数据 '{key}' 失败：{ex.Message}");
                return false;
            }
        }

        private string? ResolveFile(string key)
        {
            string value = (key ?? "").Trim();
            if (value.Length == 0 || !KeyPattern.IsMatch(value) || !IsAvailable)
                return null;
            return Path.Combine(Root, value + ".json");
        }

        private static string ResolveRoot(string pluginName)
        {
            string world = SaveManager.ActiveWorldFolder ?? "";
            if (string.IsNullOrWhiteSpace(world))
                return "";
            string safePlugin = new string(pluginName.Where(ch =>
                char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.').ToArray());
            if (safePlugin.Length == 0)
                safePlugin = "plugin";
            return Path.Combine(
                ServerConfig.Current.Paths.ResolveSavesRoot(),
                world,
                "plugin-data",
                safePlugin);
        }
    }
}
