#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ValleyRain.Cli.Tui;
using StardewValley;

namespace ValleyRain
{
    internal enum SettingKind
    {
        Text,
        Integer,
        Unsigned,
        Decimal,
        Toggle,
        Choice,
        ReadOnly
    }

    /// <summary>One editable entry of <c>config.json</c>.</summary>
    internal sealed class ServerSetting
    {
        public string Key { get; init; } = "";
        public string Group { get; init; } = "";
        public string Label { get; init; } = "";
        public SettingKind Kind { get; init; }

        /// <summary>True when the value is only read while the server starts.</summary>
        public bool NeedsRestart { get; init; }

        public double Minimum { get; init; } = double.MinValue;
        public double Maximum { get; init; } = double.MaxValue;

        /// <summary>Canonical values for <see cref="SettingKind.Choice"/>.</summary>
        public string[] Choices { get; init; } = Array.Empty<string>();

        /// <summary>False for values where an empty string is meaningful (MOTD, content path...).</summary>
        public bool Required { get; init; }

        public string Hint { get; init; } = "";

        public Func<string> Read { get; init; } = () => "";
        public Action<string> Write { get; init; } = _ => { };
    }

    /// <summary>Immutable view of one setting for the dashboard.</summary>
    internal sealed class SettingSnapshot
    {
        public string Key { get; init; } = "";
        public string Group { get; init; } = "";
        public string Label { get; init; } = "";
        public string Value { get; init; } = "";
        public bool NeedsRestart { get; init; }
        public bool Required { get; init; }
        public SettingKind Kind { get; init; }
        public string[] Choices { get; init; } = Array.Empty<string>();
        public string Hint { get; init; } = "";
    }

    /// <summary>
    /// Registry of the runtime-editable <c>config.json</c> keys.
    ///
    /// Every entry knows how to read and write <see cref="ServerConfig.Current"/> and whether the
    /// value takes effect immediately (the simulation reads it each tick) or only after a restart
    /// (transport, world identity, paths, plugin discovery). <see cref="Set"/> validates the input,
    /// applies the value, triggers the few side effects that are hot, and persists the file.
    /// </summary>
    internal static class ServerSettings
    {
        public const string GroupNetwork = "网络";
        public const string GroupWorld = "世界与主机";
        public const string GroupRuntime = "日志与模拟";
        public const string GroupPlugins = "插件配置";
        public const string GroupBackup = "备份";

        private static readonly List<ServerSetting> settings = Build();

        public static IReadOnlyList<ServerSetting> All => settings;

        public static ServerSetting? Find(string key) =>
            settings.FirstOrDefault(setting => string.Equals(setting.Key, key, StringComparison.OrdinalIgnoreCase));

        public static string ReadValue(string key) => Find(key)?.Read() ?? "";

        public static List<SettingSnapshot> Snapshot() => settings.Select(setting => new SettingSnapshot
        {
            Key = setting.Key,
            Group = setting.Group,
            Label = setting.Label,
            Value = setting.Read(),
            NeedsRestart = setting.NeedsRestart,
            Required = setting.Required,
            Kind = setting.Kind,
            Choices = setting.Choices,
            Hint = setting.Hint
        }).ToList();

        /// <summary>
        /// Validates and applies one value. Returns an operator-facing error, or null on success.
        /// </summary>
        /// <param name="needsRestart">True when the new value only takes effect after a restart.</param>
        public static string? Set(string key, string raw, out bool needsRestart)
        {
            needsRestart = false;

            ServerSetting? setting = Find(key);
            if (setting == null)
                return $"未知设置项 '{key}'。输入 config 查看全部设置项。";

            string? error = Normalize(setting, raw, out string value);
            if (error != null)
                return error;

            setting.Write(value);
            ApplySideEffects(setting, value);

            // Only runtime edits are persisted; startup overrides stay runtime-only.
            ConfigLoader.MarkEdited(setting.Key);

            needsRestart = setting.NeedsRestart;

            // Interface mode has asymmetric costs: dropping the dashboard is instant, starting
            // it requires the game loop to own the console again.
            if (setting.Key == "Console.Tui")
            {
                if (string.Equals(value, "CLI", StringComparison.OrdinalIgnoreCase))
                {
                    if (TuiApp.IsActive)
                        TuiApp.RequestExitToConsole();
                }
                else if (!TuiApp.IsActive)
                {
                    // The command reader owns the console right now: stop it, then let the
                    // simulation loop start the dashboard on its next tick.
                    ConsoleCommandReader.Stop();
                    ConsoleCommandReader.RequestTuiStart();
                    Log.Info("TUI", "正在切换到 TUI 模式…");
                }
            }

            if (!ConfigLoader.Save())
                return $"已应用 {setting.Key}，但写入 config.json 失败（详见日志）。";

            return null;
        }

        /// <summary>Human readable list used by the <c>config</c> command.</summary>
        public static IEnumerable<string> DescribeAll()
        {
            static string Fit(string value, int width) =>
                value.Length <= width ? value : value[..(width - 1)] + "…";

            string? group = null;
            foreach (ServerSetting setting in settings)
            {
                if (setting.Group != group)
                {
                    group = setting.Group;
                    yield return $"[{group}]";
                }

                string restart = setting.NeedsRestart ? "（需重启）" : "";
                yield return $"  {setting.Key,-36} {Fit(setting.Read(), 24),-24}{restart}";
            }
        }

        // ---------------------------------------------------------------- validation

        private static string? Normalize(ServerSetting setting, string raw, out string value)
        {
            value = (raw ?? "").Trim();

            switch (setting.Kind)
            {
                case SettingKind.Text:
                    if (setting.Required && value.Length == 0)
                        return $"{setting.Key} 不能为空。";
                    if (value.Length > 0 && IsPathKey(setting.Key) && !PathRootExists(value))
                        return $"{setting.Key} 所在的磁盘或位置不存在：{value}";
                    return null;

                case SettingKind.Integer:
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                        return $"{setting.Key} 需要整数（当前输入 '{value}'）。";
                    if (number < setting.Minimum || number > setting.Maximum)
                        return $"{setting.Key} 必须在 {setting.Minimum:0} - {setting.Maximum:0} 之间。";
                    value = number.ToString(CultureInfo.InvariantCulture);
                    return null;
                }

                case SettingKind.Unsigned:
                {
                    if (!ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong number))
                        return $"{setting.Key} 需要非负整数（当前输入 '{value}'）。";
                    value = number.ToString(CultureInfo.InvariantCulture);
                    return null;
                }

                case SettingKind.Decimal:
                {
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
                        !double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out number))
                        return $"{setting.Key} 需要数字（当前输入 '{value}'）。";
                    if (double.IsNaN(number) || number < setting.Minimum || number > setting.Maximum)
                        return $"{setting.Key} 必须在 {setting.Minimum:0.###} - {setting.Maximum:0.###} 之间。";
                    value = number.ToString("0.###", CultureInfo.InvariantCulture);
                    return null;
                }

                case SettingKind.Toggle:
                {
                    switch (value.ToLowerInvariant())
                    {
                        case "true": case "on": case "yes": case "1": case "开": case "开启":
                            value = "true";
                            return null;
                        case "false": case "off": case "no": case "0": case "关": case "关闭":
                            value = "false";
                            return null;
                        default:
                            return $"{setting.Key} 需要 开/关（true/false）。";
                    }
                }

                case SettingKind.Choice:
                {
                    string input = value;
                    if (setting.Key == "Console.Tui")
                    {
                        switch (input.ToLowerInvariant())
                        {
                            case "true": case "on": case "1": case "开": input = "TUI"; break;
                            case "false": case "off": case "0": case "关": input = "CLI"; break;
                        }
                    }

                    string? match = setting.Choices.FirstOrDefault(choice =>
                        string.Equals(choice, input, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                        return $"{setting.Key} 只能是：{string.Join(" / ", setting.Choices)}。";
                    value = match;
                    return null;
                }

                case SettingKind.ReadOnly:
                    return $"{setting.Key} 是只读项：{setting.Hint}";
            }

            return null;
        }

        // ---------------------------------------------------------------- hot side effects

        private static bool IsPathKey(string key) => key is
            "Paths.ContentPath" or "Paths.SavesDirectory" or "Plugins.Directory";

        private static bool PathRootExists(string path)
        {
            try
            {
                string? root = Path.GetPathRoot(path);
                return string.IsNullOrEmpty(root) || Directory.Exists(root);
            }
            catch
            {
                return true;
            }
        }

        private static void ApplySideEffects(ServerSetting setting, string value)
        {
            switch (setting.Key)
            {
                case "Logging.MinimumLevel":
                    if (Log.TryParseLevel(value, out LogLevel level))
                        Log.MinimumLevel = level;
                    break;

                case "World.MaxFarmhands":
                    // Join checks re-read the setting, but the transport's slot count and the
                    // advertised world limit are snapshots taken at startup: grow them here so
                    // raising the limit does not silently reject extra players at the socket layer.
                    try
                    {
                        int farmhands = int.Parse(value, CultureInfo.InvariantCulture);
                        int slots = Math.Max(8, farmhands * 2);
                        GameInternals.Multiplayer.playerLimit = slots;
                        if (Game1.netWorldState?.Value != null)
                            Game1.netWorldState.Value.CurrentPlayerLimit = Math.Max(slots, farmhands);
                    }
                    catch
                    {
                        // World not initialised yet; the startup path sets the same values.
                    }
                    break;
            }
        }

        // ---------------------------------------------------------------- definitions

        private static List<ServerSetting> Build()
        {
            var list = new List<ServerSetting>();

            void Add(
                string key,
                string group,
                string label,
                SettingKind kind,
                bool needsRestart,
                Func<ServerConfig, string> read,
                Action<ServerConfig, string> write,
                double min = double.MinValue,
                double max = double.MaxValue,
                bool required = true,
                string hint = "",
                params string[] choices)
            {
                list.Add(new ServerSetting
                {
                    Key = key,
                    Group = group,
                    Label = label,
                    Kind = kind,
                    NeedsRestart = needsRestart,
                    Minimum = min,
                    Maximum = max,
                    Required = required,
                    Hint = hint,
                    Choices = choices,
                    Read = () => read(ServerConfig.Current),
                    Write = value => write(ServerConfig.Current, value)
                });
            }

            int Int(string text) => int.Parse(text, CultureInfo.InvariantCulture);
            ulong Ulong(string text) => ulong.Parse(text, CultureInfo.InvariantCulture);
            double Double(string text) => double.Parse(text, CultureInfo.InvariantCulture);
            bool Bool(string text) => string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);

            // ------------------------------------------------------------ 网络
            Add("Network.Port", GroupNetwork, "端口", SettingKind.Integer, needsRestart: true,
                c => c.Network.Port.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.Network.Port = Int(v), 1024, 65535,
                hint: "客户端连接使用的 UDP 端口");
            Add("Network.MaxConnections", GroupNetwork, "最大连接数", SettingKind.Integer, needsRestart: true,
                c => c.Network.MaxConnections.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.Network.MaxConnections = Int(v), 1, 1024);
            Add("Network.ConnectionTimeoutSeconds", GroupNetwork, "连接超时（秒）", SettingKind.Decimal, needsRestart: true,
                c => c.Network.ConnectionTimeoutSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                (c, v) => c.Network.ConnectionTimeoutSeconds = (float)Double(v), 1, 600);
            Add("Network.PingIntervalSeconds", GroupNetwork, "Ping 间隔（秒）", SettingKind.Decimal, needsRestart: true,
                c => c.Network.PingIntervalSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                (c, v) => c.Network.PingIntervalSeconds = (float)Double(v), 0.5, 600);
            Add("Network.MaximumTransmissionUnit", GroupNetwork, "MTU", SettingKind.Integer, needsRestart: true,
                c => c.Network.MaximumTransmissionUnit.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.Network.MaximumTransmissionUnit = Int(v), 512, 65535);

            // ------------------------------------------------------------ 世界与主机
            Add("World.FarmName", GroupWorld, "农场名", SettingKind.Text, needsRestart: true,
                c => c.World.FarmName, (c, v) => c.World.FarmName = v,
                hint: "仅新建世界时使用");
            Add("World.HostName", GroupWorld, "房主名", SettingKind.Text, needsRestart: true,
                c => c.World.HostName, (c, v) => c.World.HostName = v);
            Add("World.FarmType", GroupWorld, "农场类型", SettingKind.Integer, needsRestart: true,
                c => c.World.FarmType.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.World.FarmType = Int(v), 0, 6);
            Add("World.Seed", GroupWorld, "随机种子", SettingKind.Unsigned, needsRestart: true,
                c => c.World.Seed.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.World.Seed = Ulong(v), hint: "0 表示随机；仅新建世界时使用");
            Add("World.StartingCabins", GroupWorld, "初始小屋数", SettingKind.Integer, needsRestart: true,
                c => c.World.StartingCabins.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.World.StartingCabins = Int(v), 0, 32);
            Add("World.CabinsSeparate", GroupWorld, "小屋独立存档", SettingKind.Toggle, needsRestart: true,
                c => c.World.CabinsSeparate ? "true" : "false",
                (c, v) => c.World.CabinsSeparate = Bool(v),
                hint: "每个小屋使用独立存档；仅新建世界时生效");
            Add("World.MaxFarmhands", GroupWorld, "最大玩家数", SettingKind.Integer, needsRestart: false,
                c => c.World.MaxFarmhands.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.World.MaxFarmhands = Int(v), 1, 32,
                hint: "立即生效；新玩家加入时按此判断");
            Add("World.StarterParsnipSeeds", GroupWorld, "初始防风草种子", SettingKind.Integer, needsRestart: true,
                c => c.World.StarterParsnipSeeds.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.World.StarterParsnipSeeds = Int(v), 0, 999);

            Add("Host.AutoSleep", GroupWorld, "房主自动睡觉", SettingKind.Choice, needsRestart: false,
                c => c.Host.AutoSleep, (c, v) => c.Host.AutoSleep = v,
                hint: "off 从不 / players 等玩家睡 / always 到点强制",
                choices: new[] { "off", "players", "always" });
            Add("Host.SleepTime", GroupWorld, "强制睡觉时间", SettingKind.Integer, needsRestart: false,
                c => c.Host.SleepTime.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.Host.SleepTime = Int(v), 600, 2600,
                hint: "游戏内时间 HHMM，AutoSleep=always 时使用");
            Add("Host.WelcomeMessage", GroupWorld, "欢迎语", SettingKind.Text, needsRestart: false,
                c => c.Host.WelcomeMessage, (c, v) => c.Host.WelcomeMessage = v, required: false,
                hint: "支持 {player} {farm} {online} {max}；留空关闭");
            Add("Host.Motd", GroupWorld, "公告 MOTD", SettingKind.Text, needsRestart: false,
                c => c.Host.Motd, (c, v) => c.Host.Motd = v, required: false,
                hint: "加入时发送，/motd 可查看；留空关闭");
            Add("Host.AnnounceJoinLeave", GroupWorld, "播报加入/离开", SettingKind.Toggle, needsRestart: false,
                c => c.Host.AnnounceJoinLeave ? "true" : "false",
                (c, v) => c.Host.AnnounceJoinLeave = Bool(v));

            Add("Paths.ContentPath", GroupWorld, "游戏 Content 路径", SettingKind.Text, needsRestart: true,
                c => c.Paths.ContentPath, (c, v) => c.Paths.ContentPath = v, required: false,
                hint: "留空自动探测；VALLEY_CONTENT_PATH 优先");
            Add("Paths.SavesDirectory", GroupWorld, "存档目录", SettingKind.Text, needsRestart: true,
                c => c.Paths.SavesDirectory, (c, v) => c.Paths.SavesDirectory = v);
            Add("Paths.WorldSave", GroupWorld, "启动世界", SettingKind.Text, needsRestart: true,
                c => c.Paths.WorldSave, (c, v) => c.Paths.WorldSave = v, required: false,
                hint: "存档文件夹名、new（新世界）或留空（最新）");
            Add("Paths.AskForWorldOnStartup", GroupWorld, "启动时询问世界", SettingKind.Toggle, needsRestart: true,
                c => c.Paths.AskForWorldOnStartup ? "true" : "false",
                (c, v) => c.Paths.AskForWorldOnStartup = Bool(v),
                hint: "开 = 交互式终端启动时列出存档让操作员选择");

            // ------------------------------------------------------------ 日志与模拟
            Add("Logging.MinimumLevel", GroupRuntime, "日志级别", SettingKind.Choice, needsRestart: false,
                c => c.Logging.MinimumLevel, (c, v) => c.Logging.MinimumLevel = v,
                hint: "命令行 --log-level/--verbose 的优先级更高",
                choices: new[] { "trace", "debug", "info", "warn", "error", "fatal", "off" });
            Add("Simulation.MillisecondsPerTenMinutes", GroupRuntime, "每 10 分钟耗时（毫秒）", SettingKind.Integer, needsRestart: false,
                c => c.Simulation.MillisecondsPerTenMinutes.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.Simulation.MillisecondsPerTenMinutes = Int(v), 100, 3600000,
                hint: "越小时间流逝越快，7000 为默认节奏");
            Add("Console.Tui", GroupRuntime, "界面模式", SettingKind.Choice, needsRestart: false,
                c => c.Console.Tui ? "TUI" : "CLI",
                (c, v) => c.Console.Tui = string.Equals(v, "TUI", StringComparison.OrdinalIgnoreCase),
                hint: "TUI 模式 = 全屏面板；CLI 模式 = 传统命令行（按 F6 可直接切换）",
                choices: new[] { "TUI", "CLI" });

            // ------------------------------------------------------------ 插件配置
            Add("Plugins.Enabled", GroupPlugins, "启用插件系统", SettingKind.Toggle, needsRestart: true,
                c => c.Plugins.Enabled ? "true" : "false",
                (c, v) => c.Plugins.Enabled = Bool(v));
            Add("Plugins.Directory", GroupPlugins, "插件目录", SettingKind.Text, needsRestart: true,
                c => c.Plugins.Directory, (c, v) => c.Plugins.Directory = v,
                hint: "单个插件的启用/禁用请到插件页面操作");
            Add("Plugins.Disabled", GroupPlugins, "已禁用插件", SettingKind.ReadOnly, needsRestart: false,
                c => c.Plugins.Disabled.Count == 0 ? "（无）" : string.Join(", ", c.Plugins.Disabled),
                (c, v) => { },
                hint: "在插件页（F2）启用/禁用，或 plugins enable/disable <名字>");

            Add("Backup.Enabled", GroupBackup, "自动备份", SettingKind.Toggle, needsRestart: false,
                c => c.Backup.Enabled ? "true" : "false",
                (c, v) => c.Backup.Enabled = Bool(v),
                hint: "开关；定时备份只在无人在线时执行，避免截到写了一半的存档");
            Add("Backup.OnStartup", GroupBackup, "启动时备份", SettingKind.Toggle, needsRestart: false,
                c => c.Backup.OnStartup ? "true" : "false",
                (c, v) => c.Backup.OnStartup = Bool(v),
                hint: "世界加载完成后立即备份一次");
            Add("Backup.IntervalMinutes", GroupBackup, "定时间隔（分钟）", SettingKind.Integer, needsRestart: false,
                c => c.Backup.IntervalMinutes.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.Backup.IntervalMinutes = Int(v), 0, 1440,
                hint: "0 = 关闭定时备份；其余为两次备份的间隔");
            Add("Backup.Keep", GroupBackup, "保留份数", SettingKind.Integer, needsRestart: false,
                c => c.Backup.Keep.ToString(CultureInfo.InvariantCulture),
                (c, v) => c.Backup.Keep = Int(v), 1, 100,
                hint: "每个世界最多保留的 zip 数量，超出后删除最旧的");
            Add("Backup.Directory", GroupBackup, "备份目录", SettingKind.Text, needsRestart: false,
                c => c.Backup.Directory, (c, v) => c.Backup.Directory = v,
                hint: "相对路径按存档目录解析，也可填绝对路径");

            return list;
        }
    }
}
