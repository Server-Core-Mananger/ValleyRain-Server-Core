#pragma warning disable SYSLIB0050

using System;
using System.IO;
using System.Text.Json;

namespace ValleyRain
{
    public static class ConfigLoader
    {
        public const string FileName = "config.json";

        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        public static string ConfigPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);

        /// <summary>
        /// Values as they exist in config.json, before environment variables and command line
        /// overrides are applied. They are written back on save unless the operator edited the
        /// key at runtime, so starting once with <c>VALLEY_CONTENT_PATH</c>, <c>--port</c> or
        /// <c>--saves-dir</c> never locks the file to this machine's paths or to a one-off port.
        /// </summary>
        private sealed class FileBaseline
        {
            public int Port { get; init; } = 24642;
            public string ContentPath { get; init; } = "";
            public string SavesDirectory { get; init; } = "saves";
            public string WorldSave { get; init; } = "";
        }

        private static FileBaseline baseline = new();
        private static readonly System.Collections.Generic.HashSet<string> editedKeys =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Marks a key as explicitly changed at runtime so <see cref="Save"/> persists it.</summary>
        public static void MarkEdited(string key) => editedKeys.Add(key);

        public static ServerConfig Load(string[] args)
        {
            ServerConfig config = LoadOrCreate(ConfigPath);
            baseline = new FileBaseline
            {
                Port = config.Network?.Port ?? 24642,
                ContentPath = config.Paths?.ContentPath ?? "",
                SavesDirectory = config.Paths?.SavesDirectory ?? "saves",
                WorldSave = config.Paths?.WorldSave ?? ""
            };
            ApplyEnvironmentOverrides(config);
            ApplyCommandLineOverrides(config, args);
            Normalize(config);
            Validate(config);
            ServerConfig.Current = config;
            Log.ConfigureFromConfig(config.Logging.MinimumLevel);
            LogEffectiveConfig(config);
            return config;
        }

        public static bool Save()
        {
            ServerConfig config = ServerConfig.Current;

            // Runtime overrides (environment / one-off command line flags) must not reach the file.
            string contentPath = config.Paths.ContentPath;
            string savesDirectory = config.Paths.SavesDirectory;
            int port = config.Network.Port;

            if (!editedKeys.Contains("Paths.ContentPath"))
                config.Paths.ContentPath = baseline.ContentPath;
            if (!editedKeys.Contains("Paths.SavesDirectory"))
                config.Paths.SavesDirectory = baseline.SavesDirectory;
            if (!editedKeys.Contains("Network.Port"))
                config.Network.Port = baseline.Port;
            if (!editedKeys.Contains("Paths.WorldSave"))
                config.Paths.WorldSave = baseline.WorldSave;

            try
            {
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, WriteOptions));
                baseline = new FileBaseline
                {
                    Port = config.Network.Port,
                    ContentPath = config.Paths.ContentPath,
                    SavesDirectory = config.Paths.SavesDirectory,
                    WorldSave = config.Paths.WorldSave
                };
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Config", $"Could not write {ConfigPath}: {ex.Message}");
                return false;
            }
            finally
            {
                config.Paths.ContentPath = contentPath;
                config.Paths.SavesDirectory = savesDirectory;
                config.Network.Port = port;
            }
        }

        private static ServerConfig LoadOrCreate(string path)
        {
            if (!File.Exists(path))
            {
                var defaults = new ServerConfig();
                try
                {
                    File.WriteAllText(path, JsonSerializer.Serialize(defaults, WriteOptions));
                    Log.Info("Config", $"Wrote default configuration to {path}");
                }
                catch (Exception ex)
                {
                    Log.Warn("Config", $"Could not write default configuration to {path}: {ex.Message}");
                }
                return defaults;
            }

            try
            {
                string json = File.ReadAllText(path);
                ServerConfig? loaded = JsonSerializer.Deserialize<ServerConfig>(json, ReadOptions);
                if (loaded == null)
                {
                    Log.Warn("Config", $"{path} contained no configuration object; using defaults.");
                    return new ServerConfig();
                }
                Log.Info("Config", $"Loaded configuration from {path}");
                return loaded;
            }
            catch (Exception ex)
            {
                Log.Error("Config", $"Failed to read {path}: {ex.Message}");
                Log.Warn("Config", "Using built-in defaults; fix the file and restart to apply it.");
                return new ServerConfig();
            }
        }

        private static void ApplyEnvironmentOverrides(ServerConfig config)
        {
            string? contentPath = Environment.GetEnvironmentVariable("VALLEY_CONTENT_PATH");
            if (!string.IsNullOrWhiteSpace(contentPath))
                config.Paths.ContentPath = contentPath!;

            string? savesPath = Environment.GetEnvironmentVariable("VALLEY_SAVES_PATH");
            if (!string.IsNullOrWhiteSpace(savesPath))
                config.Paths.SavesDirectory = savesPath!;
        }

        private static void ApplyCommandLineOverrides(ServerConfig config, string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    if (int.TryParse(args[i + 1], out int port) && port is >= 1024 and <= 65535)
                        config.Network.Port = port;
                    else
                        Log.Warn("Config", $"Ignoring invalid --port '{args[i + 1]}'; keeping {config.Network.Port}.");
                }
                else if (string.Equals(args[i], "--saves-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    config.Paths.SavesDirectory = args[i + 1];
                }
            }
        }

        private static void Normalize(ServerConfig config)
        {
            config.Network ??= new ServerConfig.NetworkSection();
            config.World ??= new ServerConfig.WorldSection();
            config.Simulation ??= new ServerConfig.SimulationSection();
            config.Paths ??= new ServerConfig.PathsSection();
            config.Logging ??= new ServerConfig.LoggingSection();
            config.Host ??= new ServerConfig.HostSection();
            config.Plugins ??= new ServerConfig.PluginSection();

            config.World.FarmName = config.World.FarmName?.Trim() ?? "";
            config.World.HostName = config.World.HostName?.Trim() ?? "";
            config.Paths.ContentPath = config.Paths.ContentPath?.Trim() ?? "";
            config.Paths.SavesDirectory = config.Paths.SavesDirectory?.Trim() ?? "";
            config.Paths.SaveDirectory = null; // drop obsolete field on save

            config.Host.AutoSleep = (config.Host.AutoSleep ?? "players").Trim().ToLowerInvariant();
            config.Host.WelcomeMessage = config.Host.WelcomeMessage?.Trim() ?? "";
            config.Host.Motd = config.Host.Motd?.Trim() ?? "";
            config.Plugins.Directory = config.Plugins.Directory?.Trim() ?? "plugins";
            config.Plugins.Disabled = (config.Plugins.Disabled ?? new System.Collections.Generic.List<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void Validate(ServerConfig config)
        {
            ServerConfig.NetworkSection network = config.Network;
            network.Port = RequireRange("Network.Port", network.Port, 1024, 65535, 24642);
            network.MaxConnections = RequireRange("Network.MaxConnections", network.MaxConnections, 1, 1024, 16);
            network.ConnectionTimeoutSeconds = RequireRange("Network.ConnectionTimeoutSeconds", network.ConnectionTimeoutSeconds, 1f, 600f, 30f);
            network.PingIntervalSeconds = RequireRange("Network.PingIntervalSeconds", network.PingIntervalSeconds, 0.5f, 600f, 5f);
            network.MaximumTransmissionUnit = RequireRange("Network.MaximumTransmissionUnit", network.MaximumTransmissionUnit, 512, 65535, 1200);

            ServerConfig.WorldSection world = config.World;
            world.FarmType = RequireRange("World.FarmType", world.FarmType, 0, 6, 0);
            world.FarmName = RequireText("World.FarmName", world.FarmName, "HeadlessFarm");
            world.HostName = RequireText("World.HostName", world.HostName, "Host");
            world.StartingCabins = RequireRange("World.StartingCabins", world.StartingCabins, 0, 32, 4);
            world.MaxFarmhands = RequireRange("World.MaxFarmhands", world.MaxFarmhands, 1, 32, 4);
            world.StarterParsnipSeeds = RequireRange("World.StarterParsnipSeeds", world.StarterParsnipSeeds, 0, 999, 15);

            config.Simulation.MillisecondsPerTenMinutes = RequireRange(
                "Simulation.MillisecondsPerTenMinutes", config.Simulation.MillisecondsPerTenMinutes, 100, 3600000, 7000);

            config.Paths.SavesDirectory = RequireText("Paths.SavesDirectory", config.Paths.SavesDirectory, "saves");

            config.Host.SleepTime = RequireRange("Host.SleepTime", config.Host.SleepTime, 600, 2600, 2400);
            if (config.Host.AutoSleep is not ("off" or "players" or "always"))
            {
                Log.Warn("Config", $"Host.AutoSleep = \"{config.Host.AutoSleep}\" is invalid (off/players/always); using \"players\".");
                config.Host.AutoSleep = "players";
            }

            config.Plugins.Directory = RequireText("Plugins.Directory", config.Plugins.Directory, "plugins");
        }

        private static int RequireRange(string key, int value, int min, int max, int fallback)
        {
            if (value < min || value > max)
            {
                Log.Warn("Config", $"{key} = {value} is outside [{min}, {max}]; using {fallback}.");
                return fallback;
            }
            return value;
        }

        private static float RequireRange(string key, float value, float min, float max, float fallback)
        {
            if (float.IsNaN(value) || value < min || value > max)
            {
                Log.Warn("Config", $"{key} = {value} is outside [{min}, {max}]; using {fallback}.");
                return fallback;
            }
            return value;
        }

        private static string RequireText(string key, string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Log.Warn("Config", $"{key} is empty; using \"{fallback}\".");
                return fallback;
            }
            return value;
        }

        private static void LogEffectiveConfig(ServerConfig config)
        {
            ServerConfig.NetworkSection network = config.Network;
            ServerConfig.WorldSection world = config.World;
            string contentPath = string.IsNullOrWhiteSpace(config.Paths.ContentPath) ? "(auto)" : config.Paths.ContentPath;

            Log.Info("Config", "Effective configuration:");
            Log.Info("Config", $"  Network     Port={network.Port} MaxConnections={network.MaxConnections} " +
                              $"Timeout={network.ConnectionTimeoutSeconds}s Ping={network.PingIntervalSeconds}s MTU={network.MaximumTransmissionUnit}");
            Log.Info("Config", $"  World       FarmType={world.FarmType} FarmName={world.FarmName} HostName={world.HostName} " +
                              $"Seed={world.Seed} StartingCabins={world.StartingCabins} MaxFarmhands={world.MaxFarmhands}");
            Log.Info("Config", $"  Simulation  MillisecondsPerTenMinutes={config.Simulation.MillisecondsPerTenMinutes}");
            Log.Info("Config", $"  Paths       ContentPath={contentPath} SavesDirectory={config.Paths.ResolveSavesRoot()}");
            Log.Info("Config", $"  Host        AutoSleep={config.Host.AutoSleep} SleepTime={config.Host.SleepTime} " +
                              $"AnnounceJoinLeave={config.Host.AnnounceJoinLeave} Motd={(!string.IsNullOrEmpty(config.Host.Motd) ? "set" : "empty")}");
            Log.Info("Config", $"  Plugins     Enabled={config.Plugins.Enabled} Directory={config.Plugins.ResolvePluginsRoot()} " +
                              $"Disabled={(config.Plugins.Disabled.Count > 0 ? string.Join(",", config.Plugins.Disabled) : "none")}");
            Log.Info("Config", $"  Logging     MinimumLevel={Log.MinimumLevel}{(Log.LevelLockedByOverride ? " (override)" : "")}");
        }
    }
}
