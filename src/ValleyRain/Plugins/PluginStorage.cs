#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// Small persistent key/value store owned by a plugin. Values are kept as JSON so a
    /// plugin can round-trip strings, numbers, booleans and simple objects without the host
    /// having to know their types. Backing file: <c>plugins/&lt;plugin&gt;/data/storage.json</c>.
    /// </summary>
    public interface IPluginStorage
    {
        /// <summary>Raw JSON text of a value, or null when the key does not exist.</summary>
        string? Get(string key);

        /// <summary>Deserializes a value; returns default when missing or unreadable.</summary>
        T? GetJson<T>(string key);

        /// <summary>Stores a string value.</summary>
        void Set(string key, string value);

        /// <summary>Stores any JSON-serializable value.</summary>
        void SetJson<T>(string key, T value);

        /// <summary>Removes a key. Returns true when it existed.</summary>
        bool Remove(string key);

        bool Contains(string key);

        /// <summary>Removes every key. Returns true when at least one entry was removed.</summary>
        bool Clear();

        IReadOnlyList<string> Keys { get; }
        int Count { get; }

        /// <summary>Writes pending changes to disk. Returns false on I/O errors.</summary>
        bool Flush();
    }

    internal sealed class PluginStorage : IPluginStorage
    {
        private readonly object _sync = new();
        private readonly string _path;
        private readonly string _pluginName;
        private Dictionary<string, JsonElement>? _values;
        private bool _dirty;

        // Plugin-owned values use the host mapper so System.Text.Json's process-wide
        // reflection caches cannot pin the plugin's AssemblyLoadContext across reloads.
        private readonly PluginJsonSerializer _json = new();

        public PluginStorage(string dataDirectory, string pluginName)
        {
            _path = Path.Combine(dataDirectory, "storage.json");
            _pluginName = pluginName;
        }

        private Dictionary<string, JsonElement> Values
        {
            get
            {
                if (_values != null)
                    return _values;

                _values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                try
                {
                    if (File.Exists(_path))
                    {
                        string json = File.ReadAllText(_path);
                        Dictionary<string, JsonElement>? loaded = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                        if (loaded != null)
                        {
                            foreach (var pair in loaded)
                                _values[pair.Key] = pair.Value;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"Plugin '{_pluginName}': could not read {_path}: {ex.Message}");
                }
                return _values;
            }
        }

        public string? Get(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return null;

            lock (_sync)
            {
                return Values.TryGetValue(key, out JsonElement element) ? element.GetRawText() : null;
            }
        }

        public T? GetJson<T>(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return default;

            lock (_sync)
            {
                if (!Values.TryGetValue(key, out JsonElement element))
                    return default;

                try
                {
                    return _json.Deserialize<T>(element.GetRawText());
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"Plugin '{_pluginName}': storage key '{key}' is not valid {typeof(T).Name}: {ex.Message}");
                    return default;
                }
            }
        }

        public void Set(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            lock (_sync)
            {
                Values[key] = JsonSerializer.SerializeToElement(value ?? "");
                _dirty = true;
            }
        }

        public void SetJson<T>(string key, T value)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            lock (_sync)
            {
                using JsonDocument document = JsonDocument.Parse(_json.Serialize(value, indented: false));
                Values[key] = document.RootElement.Clone();
                _dirty = true;
            }
        }

        public bool Remove(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return false;

            lock (_sync)
            {
                bool removed = Values.Remove(key);
                if (removed)
                    _dirty = true;
                return removed;
            }
        }

        public bool Contains(string key)
        {
            lock (_sync)
            {
                return Values.ContainsKey(key);
            }
        }

        public bool Clear()
        {
            lock (_sync)
            {
                if (Values.Count == 0)
                    return false;
                Values.Clear();
                _dirty = true;
                return true;
            }
        }

        public IReadOnlyList<string> Keys
        {
            get
            {
                lock (_sync)
                {
                    return Values.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
                }
            }
        }

        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return Values.Count;
                }
            }
        }

        public bool Flush()
        {
            lock (_sync)
            {
                if (!_dirty)
                    return true;

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
                    string json = JsonSerializer.Serialize(Values, new JsonSerializerOptions { WriteIndented = true });
                    string temp = _path + ".tmp";
                    File.WriteAllText(temp, json);
                    File.Move(temp, _path, overwrite: true);
                    _dirty = false;
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"Plugin '{_pluginName}': could not write {_path}: {ex.Message}");
                    return false;
                }
            }
        }
    }
}
