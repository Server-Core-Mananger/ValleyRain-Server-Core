#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>One operator entry in <c>ops.json</c>.</summary>
    public sealed class OpEntry
    {
        public string Name { get; set; } = "";
        public long UniqueMultiplayerID { get; set; }
    }

    internal sealed class OpFileModel
    {
        public List<OpEntry> Ops { get; set; } = new();
    }

    /// <summary>
    /// Persistent operator list stored in <c>ops.json</c> beside the server executable.
    /// Entries match a farmhand by <see cref="OpEntry.UniqueMultiplayerID"/> when known,
    /// and by case-insensitive name otherwise, so an operator can be granted before
    /// they ever connect.
    /// </summary>
    public static class OpStore
    {
        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

        private static OpFileModel _model = new();
        private static bool _loaded;
        private static DateTime _lastWriteUtc = DateTime.MinValue;

        public static string FilePath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ops.json");

        public static IReadOnlyList<OpEntry> Entries
        {
            get
            {
                EnsureLoaded();
                return _model.Ops;
            }
        }

        public static bool IsOp(string name, long farmerId)
        {
            EnsureLoaded();
            foreach (OpEntry entry in _model.Ops)
            {
                if (farmerId != 0 && entry.UniqueMultiplayerID == farmerId)
                    return true;
                if (!string.IsNullOrWhiteSpace(name) &&
                    string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Adds an operator. Returns false when the entry already exists.</summary>
        public static bool Add(string name, long farmerId)
        {
            EnsureLoaded();
            name = (name ?? "").Trim();
            if (name.Length == 0 && farmerId == 0)
                return false;

            bool exists = _model.Ops.Any(e =>
                (farmerId != 0 && e.UniqueMultiplayerID == farmerId) ||
                (name.Length > 0 && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)));
            if (exists)
                return false;

            _model.Ops.Add(new OpEntry { Name = name, UniqueMultiplayerID = farmerId });
            Save();
            return true;
        }

        /// <summary>Removes an operator by numeric id or by name.</summary>
        public static bool Remove(string identifier)
        {
            EnsureLoaded();
            identifier = (identifier ?? "").Trim();
            if (identifier.Length == 0)
                return false;

            int removed = long.TryParse(identifier, out long id)
                ? _model.Ops.RemoveAll(e => e.UniqueMultiplayerID == id)
                : _model.Ops.RemoveAll(e => string.Equals(e.Name, identifier, StringComparison.OrdinalIgnoreCase));

            if (removed == 0)
                return false;

            Save();
            return true;
        }

        /// <summary>Re-points a name-only entry at the farmhand's real id once they connect.</summary>
        public static void BindId(string name, long farmerId)
        {
            if (string.IsNullOrWhiteSpace(name) || farmerId == 0)
                return;

            EnsureLoaded();
            OpEntry? entry = _model.Ops.FirstOrDefault(e =>
                string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) && e.UniqueMultiplayerID == 0);
            if (entry == null)
                return;

            entry.UniqueMultiplayerID = farmerId;
            Save();
        }

        private static void EnsureLoaded()
        {
            if (_loaded)
            {
                RefreshIfFileChanged();
                return;
            }
            _loaded = true;
            _lastWriteUtc = ReadWriteTime();

            try
            {
                if (!File.Exists(FilePath))
                {
                    Save();
                    return;
                }

                OpFileModel? loaded = JsonSerializer.Deserialize<OpFileModel>(File.ReadAllText(FilePath), ReadOptions);
                _model = loaded ?? new OpFileModel();
                _model.Ops ??= new List<OpEntry>();
            }
            catch (Exception ex)
            {
                Log.Warn("Ops", $"Could not read {FilePath}: {ex.Message}. Starting with an empty operator list.");
                _model = new OpFileModel();
            }
        }

        /// <summary>
        /// Picks up manual edits to <c>ops.json</c> without restarting the server, so an
        /// operator can be added while players are online.
        /// </summary>
        private static void RefreshIfFileChanged()
        {
            DateTime writeTime = ReadWriteTime();
            if (writeTime == _lastWriteUtc)
                return;

            _lastWriteUtc = writeTime;
            try
            {
                if (!File.Exists(FilePath))
                {
                    _model = new OpFileModel();
                    return;
                }

                OpFileModel? loaded = JsonSerializer.Deserialize<OpFileModel>(File.ReadAllText(FilePath), ReadOptions);
                if (loaded != null)
                {
                    _model = loaded;
                    _model.Ops ??= new List<OpEntry>();
                    Log.Info("Ops", "ops.json changed on disk; operator list reloaded.");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Ops", $"Could not reload {FilePath}: {ex.Message}");
            }
        }

        private static DateTime ReadWriteTime()
        {
            try
            {
                return File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static void Save()
        {
            try
            {
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_model, WriteOptions));
                _lastWriteUtc = ReadWriteTime();
            }
            catch (Exception ex)
            {
                Log.Warn("Ops", $"Could not write {FilePath}: {ex.Message}");
            }
        }
    }
}
