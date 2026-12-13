using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using StardewValley;
using ValleyRain.Smapi;

namespace ValleyRain.Cli.Tui
{
    /// <summary>
    /// Thread-safe bridge between the simulation thread and the TUI render thread:
    /// a rolling log buffer plus an immutable player/status snapshot.
    /// Game objects are never touched by the render thread.
    /// </summary>
    internal static class TuiData
    {
        private const int MaxLogEntries = 2000;

        public sealed class PlayerRow
        {
            public PlayerRow(string name, bool isHost, string location, int money, int pingMs, long id)
            {
                Name = name;
                IsHost = isHost;
                Location = location;
                Money = money;
                PingMs = pingMs;
                Id = id;
            }

            public string Name { get; }
            public bool IsHost { get; }
            public string Location { get; }
            public int Money { get; }

            /// <summary>Round-trip time in milliseconds; -1 when unknown (the host).</summary>
            public int PingMs { get; }

            public long Id { get; }
        }

        public sealed class Snapshot
        {
            public IReadOnlyList<PlayerRow> Players { get; init; } = Array.Empty<PlayerRow>();
            public IReadOnlyList<SettingSnapshot> Settings { get; init; } = Array.Empty<SettingSnapshot>();
            public IReadOnlyList<PluginRow> Plugins { get; init; } = Array.Empty<PluginRow>();
            public IReadOnlyList<ModRow> Mods { get; init; } = Array.Empty<ModRow>();
            public int Online { get; init; }
            public int MaxFarmhands { get; init; }
            public string Calendar { get; init; } = "";
            public bool ClockRunning { get; init; }
            public double Tps { get; init; }
            public bool WorldReady { get; init; }
        }

        /// <summary>One installed plugin, as shown on the dashboard's plugin page.</summary>
        public sealed class PluginRow
        {
            public string Name { get; init; } = "";
            public string Version { get; init; } = "";
            public string Folder { get; init; } = "";
            public string PackageName { get; init; } = "";
            public string SourcePath { get; init; } = "";
            public string DataPath { get; init; } = "";
            public string Description { get; init; } = "";
            public string Author { get; init; } = "";
            public string Error { get; init; } = "";
            public string Commands { get; init; } = "";
            public string Dependencies { get; init; } = "";
            public string Permissions { get; init; } = "";
            public string UpdateUrl { get; init; } = "";
            public int TaskCount { get; init; }
            public bool IsBundle { get; init; }
            public PluginStatus Status { get; init; }
            public bool LoadingEnabled { get; init; }
        }

        /// <summary>One installed SMAPI mod, as shown on the dashboard's mod page.</summary>
        public sealed class ModRow
        {
            public string Id { get; init; } = "";
            public string Name { get; init; } = "";
            public string Version { get; init; } = "";
            public string Author { get; init; } = "";
            public string Description { get; init; } = "";
            public string Folder { get; init; } = "";
            public string DirectoryPath { get; init; } = "";
            public string Error { get; init; } = "";
            public string Commands { get; init; } = "";
            public string Dependencies { get; init; } = "";
            public string Unmet { get; init; } = "";
            public string ConfigPath { get; init; } = "";
            public bool HasConfig { get; init; }
            public bool Loaded { get; init; }
            public bool Disabled { get; init; }
            public string Status => Loaded ? "Loaded" : Disabled ? "Disabled" : "Failed";
        }

        /// <summary>One top-level key of a plugin's <c>config.json</c>.</summary>
        public sealed class ConfigEntry
        {
            public string Key { get; init; } = "";
            public string Value { get; init; } = "";
        }

        private static readonly object logSync = new();
        private static readonly List<LogEntryEventArgs> logs = new(MaxLogEntries + 16);
        private static Snapshot snapshot = new();
        private static long lastTicks;
        private static long lastTpsMs;

        public static Snapshot Current => Volatile.Read(ref snapshot);

        public static void AppendLog(LogEntryEventArgs entry)
        {
            lock (logSync)
            {
                logs.Add(entry);
                if (logs.Count > MaxLogEntries)
                    logs.RemoveRange(0, logs.Count - MaxLogEntries);
            }
        }

        /// <summary>Lines emitted through <see cref="Terminal"/> by non-log callers.</summary>
        public static void AppendConsole(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            AppendLog(new LogEntryEventArgs(LogLevel.Info, "Output", DateTime.Now, text));
        }

        public static LogEntryEventArgs[] LogsSnapshot()
        {
            lock (logSync)
            {
                return logs.ToArray();
            }
        }

        /// <summary>Called on the simulation thread only.</summary>
        public static void Capture(HeadlessGameServer server, long nowMs)
        {
            var players = new List<PlayerRow>();
            int maxFarmhands = ServerConfig.Current.World.MaxFarmhands;

            try
            {
                Farmer? host = Game1.player;
                if (host != null)
                {
                    players.Add(new PlayerRow(
                        string.IsNullOrWhiteSpace(host.Name) ? "Host" : host.Name!,
                        isHost: true,
                        LocationOf(host),
                        SafeMoney(host),
                        pingMs: -1,
                        host.UniqueMultiplayerID));
                }
            }
            catch
            {
                // World still initializing.
            }

            try
            {
                if (Game1.otherFarmers != null)
                {
                    foreach (KeyValuePair<long, Farmer> pair in Game1.otherFarmers)
                    {
                        Farmer? farmer = pair.Value;
                        if (farmer == null)
                            continue;

                        float ping = -1f;
                        try { ping = server.getPingToClient(pair.Key); }
                        catch { }

                        players.Add(new PlayerRow(
                            string.IsNullOrWhiteSpace(farmer.Name) ? $"Player {pair.Key}" : farmer.Name!,
                            isHost: false,
                            LocationOf(farmer),
                            SafeMoney(farmer),
                            ping < 0 ? -1 : (int)Math.Round(ping),
                            pair.Key));
                    }
                }
            }
            catch
            {
                // Collection changed while snapshotting; keep what we have.
            }

            long ticks = 0;
            try { ticks = Game1.ticks; } catch { }

            double tps = 0;
            if (lastTpsMs != 0 && nowMs > lastTpsMs)
            {
                long delta = ticks - lastTicks;
                tps = delta / ((nowMs - lastTpsMs) / 1000.0);
            }
            lastTicks = ticks;
            lastTpsMs = nowMs;

            Volatile.Write(ref snapshot, new Snapshot
            {
                Players = players,
                Settings = CaptureSettings(),
                Plugins = CapturePlugins(),
                Mods = CaptureMods(),
                Online = SafeOnline(server),
                MaxFarmhands = maxFarmhands,
                Calendar = CalendarText(),
                ClockRunning = SafeClockRunning(server),
                Tps = tps,
                WorldReady = true
            });
        }

        private static IReadOnlyList<SettingSnapshot> CaptureSettings()
        {
            try
            {
                return ServerSettings.Snapshot();
            }
            catch
            {
                return Array.Empty<SettingSnapshot>();
            }
        }

        private static IReadOnlyList<PluginRow> CapturePlugins()
        {
            try
            {
                var rows = new List<PluginRow>(PluginHost.Discovered.Count);
                foreach (DiscoveredPlugin plugin in PluginHost.Discovered)
                {
                    LoadedPlugin? loaded = PluginHost.FindLoaded(plugin.Name);
                    PluginManifest manifest = plugin.Manifest ?? loaded?.Manifest ?? new PluginManifest { Name = plugin.Name };

                    rows.Add(new PluginRow
                    {
                        Name = plugin.Name,
                        Version = plugin.Version,
                        Folder = plugin.DirectoryName,
                        PackageName = plugin.PackageName,
                        SourcePath = plugin.SourcePath,
                        DataPath = plugin.DataPath,
                        Description = manifest.Description ?? "",
                        Author = manifest.Author ?? "",
                        Error = plugin.Error ?? "",
                        Commands = loaded == null
                            ? ""
                            : string.Join(", ", loaded.Commands.Select(command => "/" + command.Name)),
                        Dependencies = string.Join(", ", manifest.Dependencies),
                        Permissions = string.Join(", ", plugin.Permissions),
                        UpdateUrl = plugin.UpdateUrl ?? "",
                        TaskCount = loaded == null ? 0 : PluginScheduler.CountFor(loaded.Name),
                        IsBundle = plugin.IsBundle,
                        Status = plugin.Status,
                        LoadingEnabled = PluginHost.LoadingEnabled
                    });
                }

                return rows;
            }
            catch
            {
                return Array.Empty<PluginRow>();
            }
        }

        private static IReadOnlyList<ModRow> CaptureMods()
        {
            try
            {
                IReadOnlyList<SmapiModInfo> mods = SmapiModManager.Snapshot();
                var rows = new List<ModRow>(mods.Count);
                foreach (SmapiModInfo mod in mods)
                {
                    SmapiModDependencyInfo[] unmet = mod.Dependencies
                        .Where(dependency => !dependency.Satisfied)
                        .ToArray();

                    rows.Add(new ModRow
                    {
                        Id = mod.Id,
                        Name = mod.Name,
                        Version = mod.Version,
                        Author = mod.Author,
                        Description = mod.Description,
                        Folder = mod.Folder,
                        DirectoryPath = mod.DirectoryPath,
                        Error = mod.Error,
                        Commands = string.Join(", ", mod.Commands),
                        Dependencies = string.Join(", ", mod.Dependencies.Select(dependency =>
                            dependency.Spec + (dependency.Satisfied ? "" : "（未满足）"))),
                        Unmet = string.Join("；", unmet.Select(dependency => $"{dependency.Spec}：{dependency.Problem}")),
                        ConfigPath = mod.ConfigPath,
                        HasConfig = mod.HasConfig,
                        Loaded = mod.Loaded,
                        Disabled = mod.Disabled
                    });
                }

                return rows;
            }
            catch
            {
                return Array.Empty<ModRow>();
            }
        }

        /// <summary>Reads the top-level keys of a plugin's <c>config.json</c> for the TUI editor.</summary>
        public static IReadOnlyList<ConfigEntry> ReadPluginConfig(string dataPath)
        {
            var entries = new List<ConfigEntry>();
            try
            {
                string path = Path.Combine(dataPath, "config.json");
                if (!File.Exists(path))
                    return entries;

                JsonNode? node = JsonNode.Parse(File.ReadAllText(path), nodeOptions: null,
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (node is JsonObject obj)
                {
                    foreach (var pair in obj)
                        entries.Add(new ConfigEntry { Key = pair.Key, Value = pair.Value?.ToJsonString() ?? "null" });
                }
            }
            catch
            {
                // A malformed config is reported by the plugin's own reload.
            }
            return entries;
        }

        /// <summary>Recent log lines emitted under <c>Plugin:&lt;name&gt;</c>.</summary>
        public static string[] ReadPluginLogs(string pluginName, int max = 400) =>
            ReadCategoryLogs("Plugin:" + pluginName, max);

        /// <summary>Recent log lines emitted under <c>SMAPI:&lt;id&gt;</c>.</summary>
        public static string[] ReadModLogs(string modId, int max = 400) =>
            ReadCategoryLogs("SMAPI:" + modId, max);

        private static string[] ReadCategoryLogs(string category, int max)
        {
            var lines = new List<string>();
            foreach (LogEntryEventArgs entry in LogsSnapshot())
            {
                if (!string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (string line in entry.Text.Replace("\r", "").Split('\n'))
                    lines.Add($"{entry.Timestamp:HH:mm:ss} {line}");
            }

            if (lines.Count > max)
                lines.RemoveRange(0, lines.Count - max);
            return lines.ToArray();
        }

        private static int SafeOnline(HeadlessGameServer server)
        {
            try { return server.ActivePeerCount; }
            catch { return 0; }
        }

        private static bool SafeClockRunning(HeadlessGameServer server)
        {
            try
            {
                return SafeOnline(server) > 0 && !Game1.isFestival();
            }
            catch
            {
                return false;
            }
        }

        private static int SafeMoney(Farmer farmer)
        {
            try { return farmer.Money; }
            catch { return 0; }
        }

        private static string LocationOf(Farmer farmer)
        {
            try
            {
                return farmer.currentLocation?.Name ?? "?";
            }
            catch
            {
                return "?";
            }
        }

        private static string CalendarText()
        {
            try
            {
                return $"{SeasonName(Game1.currentSeason)} {Game1.dayOfMonth} 日 · Y{Game1.year} · {Game1.timeOfDay:0000}";
            }
            catch
            {
                return "";
            }
        }

        private static string SeasonName(string season) => season switch
        {
            "spring" => "春",
            "summer" => "夏",
            "fall" => "秋",
            "winter" => "冬",
            _ => season ?? ""
        };
    }
}
