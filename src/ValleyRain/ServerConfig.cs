#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace ValleyRain
{
    /// <summary>
    /// Layered, file-backed configuration for the headless dedicated server.
    /// Values are read from <c>config.json</c> beside the executable by <see cref="ConfigLoader"/>.
    /// </summary>
    public sealed class ServerConfig
    {
        public static ServerConfig Current { get; internal set; } = new ServerConfig();

        public NetworkSection Network { get; set; } = new NetworkSection();
        public WorldSection World { get; set; } = new WorldSection();
        public SimulationSection Simulation { get; set; } = new SimulationSection();
        public PathsSection Paths { get; set; } = new PathsSection();
        public LoggingSection Logging { get; set; } = new LoggingSection();
        public HostSection Host { get; set; } = new HostSection();
        public PluginSection Plugins { get; set; } = new PluginSection();
        public ConsoleSection Console { get; set; } = new ConsoleSection();
        public BackupSection Backup { get; set; } = new BackupSection();

        /// <summary>Automatic world backups (zip snapshots under the saves directory).</summary>
        public sealed class BackupSection
        {
            /// <summary>Enables scheduled/save-triggered backups.</summary>
            public bool Enabled { get; set; } = false;

            /// <summary>Back up once before the world starts loading.</summary>
            public bool OnStartup { get; set; } = true;

            /// <summary>Minutes between automatic backups; 0 disables the timer.</summary>
            public int IntervalMinutes { get; set; } = 0;

            /// <summary>How many snapshots to keep per world; older ones are deleted.</summary>
            public int Keep { get; set; } = 7;

            /// <summary>Destination folder; relative paths are resolved against the saves directory.</summary>
            public string Directory { get; set; } = "backups";
        }

        /// <summary>Operator console / dashboard behaviour.</summary>
        public sealed class ConsoleSection
        {
            /// <summary>
            /// Full-screen dashboard on startup when standard input and output are a real
            /// terminal. Set to false (or pass <c>--no-tui</c>) for plain scrolling logs.
            /// </summary>
            public bool Tui { get; set; } = true;
        }

        public sealed class LoggingSection
        {
            /// <summary>
            /// Lowest severity written to the console: Trace, Debug, Info, Warn, Error, Fatal or Off.
            /// <c>--log-level</c>, <c>--verbose</c>, <c>--quiet</c> and <c>VALLEY_LOG_LEVEL</c> take precedence.
            /// </summary>
            public string MinimumLevel { get; set; } = "Info";
        }

        public sealed class NetworkSection
        {
            public int Port { get; set; } = 24642;
            public int MaxConnections { get; set; } = 16;
            public float ConnectionTimeoutSeconds { get; set; } = 30f;
            public float PingIntervalSeconds { get; set; } = 5f;
            public int MaximumTransmissionUnit { get; set; } = 1200;
        }

        public sealed class WorldSection
        {
            public int FarmType { get; set; } = 0;
            public string FarmName { get; set; } = "HeadlessFarm";
            public string HostName { get; set; } = "Host";
            public ulong Seed { get; set; } = 0;
            public int StartingCabins { get; set; } = 4;
            public bool CabinsSeparate { get; set; } = false;
            public int MaxFarmhands { get; set; } = 4;
            public int StarterParsnipSeeds { get; set; } = 15;
        }

        public sealed class SimulationSection
        {
            public int MillisecondsPerTenMinutes { get; set; } = 7000;
        }

        /// <summary>
        /// Behaviour of the virtual host farmer (the "bot owner") that stands in for
        /// an absent player and votes on overnight transitions.
        /// </summary>
        public sealed class HostSection
        {
            /// <summary>
            /// <c>players</c>: the host only adds its vote once every online farmhand is in bed.
            /// <c>always</c>: at <see cref="SleepTime"/> the host puts everyone to bed and ends the day.
            /// <c>off</c>: the host never votes; sleeping requires every player plus the host.
            /// </summary>
            public string AutoSleep { get; set; } = "players";

            /// <summary>In-game time (HHMM, 600-2600) used by <c>AutoSleep: always</c>.</summary>
            public int SleepTime { get; set; } = 2400;

            /// <summary>Sent privately to a player right after they join. Supports {player} {farm} {online} {max}.</summary>
            public string WelcomeMessage { get; set; } = "欢迎 {player} 来到 {farm}！";

            /// <summary>Message of the day; empty disables it. Sent on join and by <c>/motd</c>.</summary>
            public string Motd { get; set; } = "";

            /// <summary>Broadcast "X joined / left" chat lines.</summary>
            public bool AnnounceJoinLeave { get; set; } = true;
        }

        public sealed class PluginSection
        {
            /// <summary>Set to false to ignore everything under the plugins directory.</summary>
            public bool Enabled { get; set; } = true;

            /// <summary>Plugin root folder; relative paths resolve beside the executable.</summary>
            public string Directory { get; set; } = "plugins";

            /// <summary>
            /// Folder names under <see cref="Directory"/> that must not be loaded.
            /// A <c>.disabled</c> marker file inside a plugin folder has the same effect.
            /// </summary>
            public List<string> Disabled { get; set; } = new();

            public bool IsDisabled(string folderName)
            {
                if (string.IsNullOrWhiteSpace(folderName))
                    return false;

                return Disabled.Any(name => string.Equals(name?.Trim(), folderName, StringComparison.OrdinalIgnoreCase));
            }

            public string ResolvePluginsRoot()
            {
                string dir = string.IsNullOrWhiteSpace(Directory) ? "plugins" : Directory.Trim();
                return Path.IsPathRooted(dir)
                    ? Path.GetFullPath(dir)
                    : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dir));
            }
        }

        public sealed class PathsSection
        {
            /// <summary>
            /// Directory holding the game Content assets. Empty auto-detects;
            /// <c>VALLEY_CONTENT_PATH</c> takes precedence.
            /// </summary>
            public string ContentPath { get; set; } = "";

            /// <summary>
            /// Directory holding native Stardew Valley save folders (<c>&lt;FarmName&gt;_&lt;GameId&gt;</c>).
            /// Relative paths resolve beside the server executable. Overridable via <c>VALLEY_SAVES_PATH</c>.
            /// </summary>
            public string SavesDirectory { get; set; } = "saves";

            /// <summary>
            /// Legacy property alias kept so existing <c>config.json</c> files deserialize cleanly.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? SaveDirectory { get; set; }

            /// <summary>
            /// Save folder name under <see cref="SavesDirectory"/> to load on startup,
            /// <c>new</c> for a fresh world, or empty for the newest save.
            /// </summary>
            public string WorldSave { get; set; } = "";

            /// <summary>
            /// Whether to ask which world to load when running with an interactive console.
            /// </summary>
            public bool AskForWorldOnStartup { get; set; } = true;

            public string ResolveSavesRoot()
            {
                string dir = string.IsNullOrWhiteSpace(SavesDirectory) ? "saves" : SavesDirectory.Trim();
                if (Path.IsPathRooted(dir))
                {
                    // A config copied from another machine can point at a drive that does not
                    // exist here; fall back to the server folder instead of failing at startup.
                    string? root = Path.GetPathRoot(dir);
                    if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
                    {
                        Log.Warn("Paths", $"SavesDirectory 所在位置 {root} 不存在，已回退到服务端目录下的 saves。");
                        return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "saves"));
                    }

                    return Path.GetFullPath(dir);
                }

                return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dir));
            }
        }
    }
}
