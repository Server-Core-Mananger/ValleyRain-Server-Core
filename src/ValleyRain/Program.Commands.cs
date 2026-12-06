#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using StardewValley;

namespace ValleyRain
{
    partial class Program
    {
        internal static readonly ServerCommandRegistry CommandRegistry = new ServerCommandRegistry();

        /// <summary>The live server instance, used by the shared command dispatcher.</summary>
        internal static HeadlessGameServer? ActiveServer { get; set; }

        private static readonly System.Collections.Concurrent.ConcurrentQueue<Action> MainThreadTasks = new();

        /// <summary>Queues work (e.g. a finished download) to run on the simulation thread.</summary>
        internal static void RunOnMainThread(Action action)
        {
            MainThreadTasks.Enqueue(action);
            Log.Debug("Main", $"Queued main-thread task ({MainThreadTasks.Count} pending).");
        }

        internal static void DrainMainThreadTasks(int max = 8)
        {
            for (int i = 0; i < max && MainThreadTasks.TryDequeue(out Action? action); i++)
            {
                Log.Debug("Main", "Running queued main-thread task.");
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log.Error("Main", "Queued main-thread task failed", ex);
                }
            }
        }

        private static void RegisterBuiltInCommands()
        {
            // ---------------------------------------------------------------- player commands
            CommandRegistry.Register(new ServerCommand(
                name: "help",
                usage: "help [command]",
                description: "列出可用命令，或查看单条命令用法。",
                handler: HelpCommand,
                aliases: new[] { "?" }));

            CommandRegistry.Register(new ServerCommand(
                name: "list",
                usage: "list",
                description: "列出当前在线玩家。",
                handler: ListCommand,
                aliases: new[] { "players", "online" }));

            CommandRegistry.Register(new ServerCommand(
                name: "who",
                usage: "who [player]",
                description: "查看自己或指定玩家的位置、金钱与延迟。",
                handler: WhoCommand));

            CommandRegistry.Register(new ServerCommand(
                name: "time",
                usage: "time",
                description: "显示当前游戏内日期与时间。",
                handler: ctx => ctx.Output.Write(Calendar()),
                aliases: new[] { "date", "day" }));

            CommandRegistry.Register(new ServerCommand(
                name: "motd",
                usage: "motd",
                description: "显示服务器公告。",
                handler: ctx => ctx.Output.Write(string.IsNullOrWhiteSpace(ServerConfig.Current.Host.Motd)
                    ? "服务器暂未设置公告。"
                    : ServerChat.FormatPlaceholders(ServerConfig.Current.Host.Motd, null, ctx.Server))));

            CommandRegistry.Register(new ServerCommand(
                name: "version",
                usage: "version",
                description: "显示服务端版本与协议版本。",
                handler: ctx => ctx.Output.Write($"ValleyRain v{Banner.Version}（协议 {HeadlessRuntime.ProtocolVersion}）")));

            CommandRegistry.Register(new ServerCommand(
                name: "update",
                usage: "update",
                description: "检查是否有新版本（仅提示，不会自动下载或替换）。",
                handler: UpdateCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "sleep",
                usage: "sleep",
                description: "立即结束今天并进入第二天（需 OP）。",
                handler: SleepCommand,
                permission: CommandPermission.Operator));

            // ---------------------------------------------------------------- status / admin
            CommandRegistry.Register(new ServerCommand(
                name: "status",
                usage: "status",
                description: "显示世界、日期、金钱与在线玩家详情。",
                handler: StatusCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "save",
                usage: "save",
                description: "立即保存世界。",
                handler: SaveCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "saves",
                usage: "saves [use <名字> | delete <名字> confirm]",
                description: "列出存档目录中的世界，或设为启动世界、删除世界。",
                handler: SavesCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "backup",
                usage: "backup [now|list|verify <文件名>|restore <文件名>]",
                description: "备份当前世界、列出/校验备份，或把备份恢复到新的世界目录。",
                handler: BackupCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "frp",
                usage: "frp [status|start|stop|restart|sakura <访问密钥> <隧道ID>|config [save]|download [--force]|doctor]",
                description: "樱花FRP：直连模式、查看状态、启停本地 frpc、生成配置模板、下载 frpc 与自检。",
                handler: FrpCommand,
                permission: CommandPermission.Operator,
                aliases: new[] { "sakura" }));

            CommandRegistry.Register(new ServerCommand(
                name: "world",
                usage: "world",
                description: "把农场/小屋的对象统计输出到控制台。",
                handler: ctx =>
                {
                    WorldManager.LogWorldSnapshot("command", force: true);
                    ctx.Output.Write("世界统计已输出到服务端控制台。");
                },
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "resync",
                usage: "resync",
                description: "向所有在线玩家重新同步 AlwaysActive 地图。",
                handler: ctx =>
                {
                    ctx.Server.ResyncAlwaysActiveLocationsToAllPeers("command");
                    ctx.Output.Write("已重新同步地图数据。");
                },
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "setdate",
                usage: "setdate <spring|summer|fall|winter> <1-28> [600-2500]",
                description: "修改世界季节、日期与时间。",
                handler: SetDateCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "settime",
                usage: "settime <600-2500>",
                description: "修改当前时间（例如 900 表示 09:00）。",
                handler: SetTimeCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "say",
                usage: "say <message>",
                description: "以服务器身份向所有玩家广播消息。",
                handler: SayCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "kick",
                usage: "kick <player>",
                description: "把玩家踢出服务器。",
                handler: KickCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "ban",
                usage: "ban <player>",
                description: "封禁玩家 IP 并将其踢出。",
                handler: BanCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "unban",
                usage: "unban <ip|player>",
                description: "解除封禁。",
                handler: UnbanCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "banlist",
                usage: "banlist",
                description: "列出已封禁的 IP。",
                handler: BanListCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "whitelist",
                usage: "whitelist [list|add <名字|ID>|remove <名字|ID>|on|off]",
                description: "查看或维护加入白名单；开启后只有名单内的玩家能加入。",
                handler: WhitelistCommand,
                permission: CommandPermission.Operator,
                aliases: new[] { "wl" }));

            CommandRegistry.Register(new ServerCommand(
                name: "mute",
                usage: "mute <player> | mute list",
                description: "禁言玩家（其聊天会被丢弃），或列出已禁言名单。",
                handler: MuteCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "unmute",
                usage: "unmute <player>",
                description: "解除玩家禁言。",
                handler: UnmuteCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "op",
                usage: "op <player>",
                description: "给予玩家管理员权限（写入 ops.json）。",
                handler: OpCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "deop",
                usage: "deop <player|id>",
                description: "移除玩家管理员权限。",
                handler: DeopCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "ops",
                usage: "ops",
                description: "列出所有管理员。",
                handler: OpsCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "give",
                usage: "give <player> <itemId> [count]",
                description: "给玩家物品，例如 give 111 (O)388 5。",
                handler: GiveCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "heal",
                usage: "heal [player]",
                description: "恢复自己或指定玩家的体力与生命。",
                handler: HealCommand));

            CommandRegistry.Register(new ServerCommand(
                name: "tp",
                usage: "tp <player> <x> <y> | tp <player> <targetPlayer>",
                description: "把玩家传送到指定地砖坐标或另一名玩家身边。",
                handler: TeleportCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "money",
                usage: "money [amount]",
                description: "查看或设置团队金币。",
                handler: MoneyCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "plugins",
                usage: "plugins [list|install <包路径|URL|名字>|update <名字|all>|check-updates|reload <名字|all>|enable/disable <名字>|config <名字>|info <名字>|stats|perm [list|check <玩家>|grant <玩家> <节点>|revoke <玩家> <节点>]|doctor|search [关键词]|repo ...|delete <名字> confirm]",
                description: "查看 / 在线安装 / 更新 / 热重载 / 启用 / 禁用 / 配置 / 统计 / 搜索 / 删除插件。",
                handler: PluginsCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "rules",
                usage: "rules [list|reload|run <名字>]",
                description: "查看 / 重载 / 手动执行 rules/*.json 里的服务器规则。",
                handler: RulesCommand,
                permission: CommandPermission.Operator));

            CommandRegistry.Register(new ServerCommand(
                name: "config",
                usage: "config [list | get <键> | set <键> <值>]",
                description: "查看或修改服务器设置（热生效，或标记重启后生效）。",
                handler: ConfigCommand,
                permission: CommandPermission.Operator,
                aliases: new[] { "settings" }));

            CommandRegistry.Register(new ServerCommand(
                name: "web",
                usage: "web [status|on [port]|off|token <令牌>]",
                description: "查看、启停 WebUI（HTTP 控制台），或设置访问令牌。",
                handler: WebCommand,
                permission: CommandPermission.Operator,
                aliases: new[] { "webui" }));

            CommandRegistry.Register(new ServerCommand(
                name: "loglevel",
                usage: "loglevel [level]",
                description: "查看或设置控制台日志级别（trace/debug/info/warn/error）。",
                handler: SetLogLevelCommand,
                permission: CommandPermission.Console,
                scope: CommandScope.ConsoleOnly,
                aliases: new[] { "log" }));

            CommandRegistry.Register(new ServerCommand(
                name: "stop",
                usage: "stop",
                description: "保存世界、断开玩家并关闭服务器。",
                handler: ctx =>
                {
                    ctx.Output.Write("正在保存并关闭服务器...");
                    RequestGracefulShutdown($"the stop command ({ctx.SenderName})");
                },
                permission: CommandPermission.Operator,
                aliases: new[] { "shutdown", "quit" }));
        }

        // ------------------------------------------------------------------ dispatch

        /// <summary>
        /// Runs one command line from either the console or in-game chat. All command
        /// execution funnels through here so permission checks stay in one place.
        /// </summary>
        internal static void ExecuteCommand(
            string line,
            CommandSource source,
            string senderName,
            long senderId,
            ICommandOutput output)
        {
            string[] tokens = ServerCommandRegistry.Tokenize(line);
            if (tokens.Length == 0)
                return;

            string name = tokens[0].TrimStart('/');
            ServerCommand? command = CommandRegistry.Find(name);
            if (command == null)
            {
                output.WriteError($"未知命令 '{name}'。输入 {(source == CommandSource.InGame ? "/" : "")}help 查看可用命令。");
                return;
            }

            if (!command.IsAvailableIn(source))
            {
                output.WriteError(source == CommandSource.InGame
                    ? "该命令只能在服务端控制台使用。"
                    : "该命令只能在游戏内使用。");
                return;
            }

            CommandPermission permission = source == CommandSource.Console
                ? CommandPermission.Console
                : ResolvePermission(senderName, senderId);

            if (permission < command.Permission)
            {
                output.WriteError("权限不足：该命令需要管理员（OP）权限。");
                return;
            }

            HeadlessGameServer? server = ActiveServer;
            if (server == null)
            {
                output.WriteError("服务器尚未就绪，暂时无法执行命令。");
                return;
            }

            string[] arguments = tokens.Length > 1 ? tokens[1..] : Array.Empty<string>();
            var context = new CommandContext(
                command.Name, arguments, line, source, permission, senderName, senderId, output, server);

            try
            {
                command.Handler(context);
            }
            catch (Exception ex)
            {
                Log.Error("Commands", $"'{command.Name}' failed", ex);
                output.WriteError($"命令 '{command.Name}' 执行失败，详情见服务端日志。");
            }
        }

        private static CommandPermission ResolvePermission(string senderName, long senderId) =>
            OpStore.IsOp(senderName, senderId) ? CommandPermission.Operator : CommandPermission.Player;

        /// <summary>Drains console lines on the simulation thread.</summary>
        internal static void PumpConsoleCommands()
        {
            if (ConsoleCommandReader.TryTakeTuiStartRequest() &&
                !Cli.Tui.TuiApp.TryStart(new[] { "--tui" }, ServerConfig.Current))
            {
                // The dashboard could not start (console lost, redirect...). Keep the operator
                // able to type commands instead of leaving them without an input front-end.
                ConsoleCommandReader.Start(CommandRegistry.AllNames);
            }

            ConsoleCommandReader.Drain(line =>
            {
                if (string.IsNullOrWhiteSpace(line))
                    return;

                ExecuteCommand(
                    line.Trim(),
                    CommandSource.Console,
                    "Console",
                    0,
                    new ConsoleCommandOutput());
            });
        }

        // ------------------------------------------------------------------ player commands

        private static void HelpCommand(CommandContext context)
        {
            if (context.Arguments.Length > 0)
            {
                ServerCommand? target = CommandRegistry.Find(context.Arguments[0].TrimStart('/'));
                if (target == null)
                {
                    context.Output.WriteError($"没有名为 '{context.Arguments[0]}' 的命令。");
                    return;
                }

                string prefix = context.Source == CommandSource.InGame ? "/" : "";
                context.Output.Write($"用法：{prefix}{target.Usage}");
                context.Output.Write($"说明：{target.Description}");
                if (target.Aliases.Count > 0)
                    context.Output.Write($"别名：{string.Join(", ", target.Aliases)}");
                context.Output.Write($"权限：{(target.Permission == CommandPermission.Operator ? "OP" : "所有玩家")}");
                return;
            }

            CommandRegistry.PrintHelp(context.Output, context.Permission, context.Source);
        }

        private static void ListCommand(CommandContext context)
        {
            var rows = new List<string>();
            foreach (var kvp in context.Server.ActivePeers)
            {
                Game1.otherFarmers.TryGetValue(kvp.Key, out Farmer? farmer);
                rows.Add($"{farmer?.Name ?? "?"}@{farmer?.currentLocation?.NameOrUniqueName ?? "?"}");
            }

            string list = rows.Count == 0 ? "无人在线" : string.Join("，", rows);
            context.Output.Write($"在线 {context.Server.ActivePeerCount}/{ServerConfig.Current.World.MaxFarmhands}：{list}");
        }

        private static void WhoCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0 && context.SenderId == 0)
            {
                string[] online = Game1.otherFarmers.Values
                    .Where(candidate => candidate != null)
                    .Select(candidate => candidate.Name)
                    .ToArray();
                context.Output.Write("控制台无法定位“自己”。用法：who <玩家名>" +
                    (online.Length == 0 ? "（当前没有在线玩家）" : "；在线：" + string.Join(", ", online)));
                return;
            }

            bool resolved = context.Arguments.Length > 0
                ? TryFindOnlineFarmer(context.Server, context.Arguments[0], context.SenderId, out long id, out Farmer? farmer)
                : TryFindFarmerById(context.SenderId, out id, out farmer);

            if (!resolved || farmer == null)
            {
                string target = context.Arguments.Length > 0 ? context.Arguments[0] : "自己";
                context.Output.WriteError($"找不到在线玩家 '{target}'。");
                return;
            }

            string location = farmer.currentLocation?.NameOrUniqueName ?? "?";
            string tile = $"{(int)(farmer.Position.X / 64f)},{(int)(farmer.Position.Y / 64f)}";
            int money = Game1.player.team.GetIndividualMoney(farmer);
            float ping = context.Server.getPingToClient(id);
            context.Output.Write($"{farmer.Name}｜位置 {location} ({tile})｜金钱 {money:N0}g｜体力 {farmer.stamina:0}/{farmer.MaxStamina}｜延迟 {ping:0}ms｜ID {id}");
        }

        private static void StatusCommand(CommandContext context)
        {
            context.Output.Write($"世界：{SaveManager.ActiveWorldFolder}");
            context.Output.Write($"日期：{Calendar()}");
            if (HeadlessEventCoordinator.IsFestivalDay)
            {
                context.Output.Write($"节日：{HeadlessEventCoordinator.TodaysFestivalName}" +
                    $"（{HeadlessEventCoordinator.FestivalStartTime:0000}-{HeadlessEventCoordinator.FestivalEndTime:0000}）");
            }
            context.Output.Write($"金币：{Game1.player?.team?.money.Value ?? 0:N0}g");
            context.Output.Write($"玩家：{context.Server.ActivePeerCount}/{ServerConfig.Current.World.MaxFarmhands}");

            foreach (var kvp in context.Server.ActivePeers)
            {
                Game1.otherFarmers.TryGetValue(kvp.Key, out Farmer? farmer);
                context.Output.Write($"  {farmer?.Name ?? "?"} @ {farmer?.currentLocation?.NameOrUniqueName ?? "?"} " +
                    $"({(int)((farmer?.Position.X ?? 0) / 64f)},{(int)((farmer?.Position.Y ?? 0) / 64f)}) " +
                    $"{kvp.Value.RemoteEndPoint} id={kvp.Key}");
            }
        }

        private static void SleepCommand(CommandContext context)
        {
            if (Game1.isFestival())
            {
                context.Output.WriteError("节日期间无法跳过夜晚。");
                return;
            }

            OvernightCoordinator.ForceSleep(context.Server, $"命令（{context.SenderName}）");
            context.Output.Write("已请求进入下一天，请稍候…");
        }

        // ------------------------------------------------------------------ world / server

        private static void SaveCommand(CommandContext context)
        {
            bool asyncSave = ServerConfig.Current.Simulation.AsyncSave;
            Log.Info("Commands", $"Saving world (requested by {context.SenderName})...");
            bool saved = asyncSave ? SaveManager.WriteWorldSaveAsync() : SaveManager.WriteWorldSave();
            if (saved)
            {
                context.Output.Write(asyncSave
                    ? $"已生成存档快照，正在后台写入：{SaveManager.CurrentSaveFilePath}"
                    : $"保存完成：{SaveManager.CurrentSaveFilePath}");
            }
            else
            {
                context.Output.WriteError("保存失败，详情见服务端日志。");
            }
        }

        private static void SavesCommand(CommandContext context)
        {
            List<SaveSelection.SaveInfo> saves = SaveSelection.ListSaves();
            string action = context.Arguments.Length > 0 ? context.Arguments[0].ToLowerInvariant() : "";

            if (action == "use")
            {
                if (context.Arguments.Length < 2)
                {
                    context.Output.WriteError("用法：saves use <世界名>");
                    return;
                }

                string name = context.Arguments[1];
                SaveSelection.SaveInfo? match = saves.FirstOrDefault(save =>
                    save.FolderName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    context.Output.WriteError($"找不到世界 '{name}'。");
                    return;
                }

                // A running server keeps writing Paths.WorldSave on every save, so queue the
                // switch for the next start instead of losing it to the next autosave.
                if (!string.IsNullOrWhiteSpace(SaveManager.ActiveWorldFolder))
                {
                    ServerConfig.Current.Paths.NextWorldSave = match.FolderName;
                    ConfigLoader.MarkEdited("Paths.NextWorldSave");
                    ConfigLoader.Save();
                    context.Output.Write($"已排队：下次启动将载入 '{match.FolderName}'（当前世界不受影响）。");
                    return;
                }

                ServerConfig.Current.Paths.WorldSave = match.FolderName;
                ConfigLoader.MarkEdited("Paths.WorldSave");
                ConfigLoader.Save();
                context.Output.Write($"启动世界已设为 '{match.FolderName}'，重启服务器后生效。");
                return;
            }

            if (action == "delete")
            {
                if (context.Arguments.Length < 3 ||
                    !string.Equals(context.Arguments[2], "confirm", StringComparison.OrdinalIgnoreCase))
                {
                    context.Output.WriteError($"删除会永久移除存档，确认请执行：saves delete {context.Arguments.ElementAtOrDefault(1) ?? "<世界名>"} confirm");
                    return;
                }

                string name = context.Arguments[1];
                if (string.Equals(name, SaveManager.ActiveWorldFolder, StringComparison.OrdinalIgnoreCase))
                {
                    context.Output.WriteError($"'{name}' 是当前正在运行的世界，不能删除。");
                    return;
                }

                // Only allow deleting a world that is actually present in the saves list.
                // Without this an absolute path or '..' would let a console command delete an
                // arbitrary directory on the machine.
                SaveSelection.SaveInfo? save = saves.FirstOrDefault(candidate =>
                    string.Equals(candidate.FolderName, name, StringComparison.OrdinalIgnoreCase));
                if (save == null)
                {
                    context.Output.WriteError($"找不到世界 '{name}'。");
                    return;
                }

                string root = Path.GetFullPath(ServerConfig.Current.Paths.ResolveSavesRoot());
                string directory = Path.GetFullPath(Path.Combine(root, save.FolderName));
                string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                    + Path.DirectorySeparatorChar;
                if (!directory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    context.Output.WriteError($"世界路径无效：{save.FolderName}。");
                    return;
                }

                try
                {
                    Directory.Delete(directory, recursive: true);
                    context.Output.Write($"已删除世界 '{name}'。");
                }
                catch (Exception ex)
                {
                    context.Output.WriteError($"删除失败：{ex.Message}");
                }
                return;
            }

            context.Output.Write($"存档目录：{ServerConfig.Current.Paths.ResolveSavesRoot()}（{saves.Count} 个世界）");
            foreach (SaveSelection.SaveInfo save in saves)
            {
                bool active = string.Equals(save.FolderName, SaveManager.ActiveWorldFolder, StringComparison.OrdinalIgnoreCase);
                context.Output.Write($"{save.FolderName}  {save.FarmName} - {save.HostName}  {save.Calendar}" +
                    (active ? "  [当前]" : ""));
            }
        }

        private static void SetDateCommand(CommandContext context)
        {
            if (context.Arguments.Length < 2 ||
                !Enum.TryParse(context.Arguments[0], ignoreCase: true, out Season season) ||
                !Enum.IsDefined(season) ||
                !int.TryParse(context.Arguments[1], out int day) ||
                day < 1 || day > 28)
            {
                context.Output.WriteError("用法：setdate <spring|summer|fall|winter> <1-28> [600-2500]");
                return;
            }

            int time = Game1.timeOfDay;
            if (context.Arguments.Length >= 3 && !TryParseTimeOfDay(context.Arguments[2], out time))
            {
                context.Output.WriteError("时间需为 600-2500 之间的 HHMM（例如 900 表示 09:00，分钟需小于 60）。");
                return;
            }

            ApplyDate(season, day, time);
            context.Output.Write($"日期已修改为 {Calendar()}" +
                (HeadlessEventCoordinator.IsFestivalDay ? $"（节日：{HeadlessEventCoordinator.TodaysFestivalName}）" : ""));
        }

        private static void SetTimeCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0 || !TryParseTimeOfDay(context.Arguments[0], out int time))
            {
                context.Output.WriteError("用法：settime <600-2500>（HHMM，分钟需小于 60）");
                return;
            }

            Game1.timeOfDay = time;
            Game1.netWorldState.Value.UpdateFromGame1();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            context.Output.Write($"时间已设置为 {time / 100:00}:{time % 100:00}。");
        }

        private static bool TryParseTimeOfDay(string? text, out int time)
        {
            time = 0;
            if (!int.TryParse(text, out int value))
                return false;
            if (value < 600 || value > 2500)
                return false;
            if (value % 100 >= 60)
                return false;
            time = value;
            return true;
        }

        internal static void ApplyDate(Season season, int day, int time)
        {
            Game1.season = season;
            Game1.dayOfMonth = day;
            Game1.timeOfDay = time;
            HeadlessEventCoordinator.SyncForCurrentDay();
            Game1.netWorldState.Value.UpdateFromGame1();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            Log.Info("Commands", $"Date updated -> {Calendar()}" +
                (HeadlessEventCoordinator.IsFestivalDay ? $" [Festival: {HeadlessEventCoordinator.TodaysFestivalName}]" : ""));
        }

        private static void SayCommand(CommandContext context)
        {
            string message = context.ArgumentsText;
            if (string.IsNullOrWhiteSpace(message))
            {
                context.Output.WriteError("用法：say <message>");
                return;
            }

            ServerChat.Broadcast(message);
            Log.Info("Chat", $"[Server] {message}");
            context.Output.Write("已广播。");
        }

        // ------------------------------------------------------------------ moderation

        private static void KickCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0 || !TryFindOnlineFarmer(context.Server, context.Arguments[0], context.SenderId, out long id, out Farmer? farmer))
            {
                context.Output.WriteError("用法：kick <player>");
                return;
            }

            context.Server.kick(id);
            context.Output.Write($"已踢出 {farmer?.Name}（{id}）。");
            Log.Info("Moderation", $"{context.SenderName} kicked {farmer?.Name} ({id}).");
        }

        private static void BanCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0 || !TryFindOnlineFarmer(context.Server, context.Arguments[0], context.SenderId, out long id, out Farmer? farmer))
            {
                context.Output.WriteError("用法：ban <player>");
                return;
            }

            string ip = context.Server.ban(id);
            if (string.IsNullOrEmpty(ip))
            {
                context.Output.WriteError("封禁失败：无法获取该玩家的 IP。");
                return;
            }

            context.Output.Write($"已封禁 {farmer?.Name}（{id}），IP：{ip}。");
            Log.Info("Moderation", $"{context.SenderName} banned {farmer?.Name} ({id}) from {ip}.");
        }

        private static void UnbanCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0)
            {
                context.Output.WriteError("用法：unban <ip|player>");
                return;
            }

            string key = context.Arguments[0];
            string? match = Game1.bannedUsers.Keys.FirstOrDefault(k =>
                string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            match ??= Game1.bannedUsers.FirstOrDefault(kvp =>
                string.Equals(kvp.Value, key, StringComparison.OrdinalIgnoreCase)).Key;

            if (match == null)
            {
                context.Output.WriteError($"未找到封禁记录 '{key}'。");
                return;
            }

            Game1.bannedUsers.Remove(match);
            context.Output.Write($"已解除封禁：{match}。");
        }

        private static void BanListCommand(CommandContext context)
        {
            if (Game1.bannedUsers.Count == 0)
            {
                context.Output.Write("当前没有被封禁的玩家。");
                return;
            }

            context.Output.Write($"已封禁 {Game1.bannedUsers.Count} 个 IP：");
            foreach (var kvp in Game1.bannedUsers)
                context.Output.Write($"  {kvp.Key}（{kvp.Value}）");
        }

        private static void WebCommand(CommandContext context)
        {
            ServerConfig.RemoteSection remote = ServerConfig.Current.Remote;
            string sub = context.Arguments.Length == 0 ? "status" : context.Arguments[0].ToLowerInvariant();

            switch (sub)
            {
                case "status":
                    context.Output.Write($"WebUI：{(remote.Enabled ? "已启用" : "未启用")}｜" +
                        $"地址 http://{remote.BindAddress}:{remote.Port}/｜" +
                        $"令牌{(string.IsNullOrWhiteSpace(remote.Token) ? "未设置（仅本机可访问，/command 对远程禁用）" : "已设置")}");
                    return;

                case "on":
                case "start":
                    if (context.Arguments.Length > 1)
                    {
                        if (int.TryParse(context.Arguments[1], out int port) && port is >= 1024 and <= 65535)
                            remote.Port = port;
                        else
                        {
                            context.Output.WriteError($"端口无效：{context.Arguments[1]}（需 1024-65535）");
                            return;
                        }
                    }
                    remote.Enabled = true;
                    ConfigLoader.Save();
                    RemoteApi.Stop();
                    RemoteApi.Start();
                    context.Output.Write($"WebUI 已启动：http://{remote.BindAddress}:{remote.Port}/");
                    if (string.IsNullOrWhiteSpace(remote.Token))
                        context.Output.WriteError("未设置 Remote.Token：仅本机可访问；如需远程访问请先 web token <令牌>。");
                    return;

                case "off":
                case "stop":
                    remote.Enabled = false;
                    ConfigLoader.Save();
                    RemoteApi.Stop();
                    context.Output.Write("WebUI 已停止。");
                    return;

                case "token":
                    if (context.Arguments.Length < 2)
                    {
                        context.Output.WriteError("用法：web token <令牌>");
                        return;
                    }
                    remote.Token = context.Arguments[1];
                    ConfigLoader.MarkEdited("Remote.Token");
                    ConfigLoader.Save();
                    context.Output.Write("WebUI 令牌已更新（已运行的接口立即使用新令牌）。");
                    return;

                default:
                    context.Output.WriteError("用法：web [status|on [port]|off|token <令牌>]");
                    return;
            }
        }

        private static void FrpCommand(CommandContext context)
        {
            string sub = context.Arguments.Length == 0 ? "status" : context.Arguments[0].ToLowerInvariant();

            switch (sub)
            {
                case "status":
                case "":
                    FrpManager.RefreshState();
                    foreach (string line in FrpManager.StatusText(context.Server).Split('\n'))
                        context.Output.Write(line.TrimEnd());
                    return;

                case "start":
                    if (FrpManager.Start(out string startMessage))
                        context.Output.Write(startMessage);
                    else
                        context.Output.WriteError(startMessage);
                    return;

                case "stop":
                    if (FrpManager.Stop(out string stopMessage))
                        context.Output.Write(stopMessage);
                    else
                        context.Output.WriteError(stopMessage);
                    return;

                case "restart":
                    if (FrpManager.Restart(out string restartMessage))
                        context.Output.Write(restartMessage);
                    else
                        context.Output.WriteError(restartMessage);
                    return;

                case "sakura":
                case "direct":
                    if (context.Arguments.Length < 3)
                    {
                        context.Output.WriteError("用法：frp sakura <访问密钥> <隧道ID>");
                        return;
                    }
                    if (!int.TryParse(context.Arguments[2], out int sakuraTunnel) || sakuraTunnel <= 0)
                    {
                        context.Output.WriteError("隧道 ID 必须是正整数。");
                        return;
                    }
                    ServerConfig.FrpSection sakuraConfig = ServerConfig.Current.Frp;
                    sakuraConfig.SakuraAccessKey = context.Arguments[1].Trim();
                    sakuraConfig.SakuraTunnelId = sakuraTunnel;
                    sakuraConfig.Enabled = true;
                    ConfigLoader.MarkEdited("Frp.SakuraAccessKey");
                    ConfigLoader.Save();
                    context.Output.Write($"已保存樱花直连设置（隧道 {sakuraTunnel}），可运行 frp start 启动。");
                    return;

                case "config":
                case "template":
                    string template = FrpManager.BuildTemplate();
                    bool save = context.Arguments.Length > 1 &&
                                context.Arguments[1].Equals("save", StringComparison.OrdinalIgnoreCase);
                    if (!save)
                    {
                        context.Output.Write("以下是 frpc 配置模板（frp config save 可写入配置文件）：");
                        foreach (string line in template.Split('\n'))
                            context.Output.Write("  " + line.TrimEnd());
                        return;
                    }

                    string path = FrpManager.ResolveConfigPath();
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                        if (File.Exists(path))
                        {
                            context.Output.WriteError($"配置文件已存在，未覆盖：{path}");
                            return;
                        }
                        File.WriteAllText(path, template);
                        context.Output.Write($"已生成模板：{path}。请按樱花面板填入节点地址/Token 后再运行 frp start。");
                    }
                    catch (Exception ex)
                    {
                        context.Output.WriteError($"写入模板失败：{ex.Message}");
                    }
                    return;

                case "download":
                    bool force = context.Arguments.Length > 1 &&
                                 context.Arguments[1].Equals("--force", StringComparison.OrdinalIgnoreCase);
                    ICommandOutput downloadOutput = context.Output;
                    downloadOutput.Write("正在从樱花 FRP 官方源下载 frpc…");
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string? path = FrpDownloader.Download(force, out string downloadMessage);
                        Program.RunOnMainThread(() =>
                        {
                            if (path != null)
                                downloadOutput.Write(downloadMessage);
                            else
                            {
                                downloadOutput.WriteError(downloadMessage);
                            }
                        });
                    });
                    return;

                case "doctor":
                case "check":
                    FrpManager.RefreshState();
                    foreach (string line in FrpManager.DoctorText(context.Server).Split('\n'))
                        context.Output.Write(line.TrimEnd());
                    return;

                default:
                    context.Output.WriteError("用法：frp [status|start|stop|restart|config [save]|download [--force]|doctor]");
                    return;
            }
        }

        private static void UpdateCommand(CommandContext context)
        {
            ServerConfig.UpdateSection config = ServerConfig.Current.Update;
            if (string.IsNullOrWhiteSpace(config.Repository))
            {
                context.Output.WriteError("未配置 Update.Repository（owner/repo），无法检查更新。请在 config.json 的 Update 段设置后重试。");
                return;
            }

            ICommandOutput output = context.Output;
            output.Write("正在检查更新...");
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                UpdateChecker.UpdateResult result = UpdateChecker.Check();
                Program.RunOnMainThread(() =>
                {
                    if (result.Error != null)
                    {
                        output.WriteError($"更新检查失败：{result.Error}");
                        return;
                    }

                    if (result.UpdateAvailable)
                    {
                        output.Write($"发现新版本 {result.LatestVersion}（当前 {result.CurrentVersion}，来源 {result.Source}）。");
                        if (!string.IsNullOrWhiteSpace(result.Url))
                            output.Write($"下载地址：{result.Url}");
                        output.Write("仅为提示：请手动下载替换，服务器不会自动更新。");
                    }
                    else
                    {
                        output.Write($"已是最新版本 {result.CurrentVersion}。");
                    }
                });
            });
        }

        private static void BackupCommand(CommandContext context)
        {
            string sub = context.Arguments.Length == 0 ? "now" : context.Arguments[0].ToLowerInvariant();

            switch (sub)
            {
                case "now":
                case "":
                {
                    ICommandOutput backupOutput = context.Output;
                    string root = BackupManager.ResolveBackupRoot();
                    backupOutput.Write("正在保存世界并在后台压缩备份...");
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        bool ok = false;
                        string message;
                        try
                        {
                            bool saved = RemoteApi.RunOnMainThread(() => SaveManager.WriteWorldSave(), 120000);
                            ok = saved && BackupManager.BackupNow("手动");
                            message = ok ? $"备份完成：{root}" : "备份失败，详情见服务端日志。";
                        }
                        catch (Exception ex)
                        {
                            message = $"备份失败：{ex.Message}";
                        }

                        Program.RunOnMainThread(() =>
                        {
                            if (ok) backupOutput.Write(message);
                            else backupOutput.WriteError(message);
                        });
                    });
                    return;
                }

                case "list":
                case "ls":
                    IReadOnlyList<BackupEntry> backups = BackupManager.ListBackups();
                    if (backups.Count == 0)
                    {
                        context.Output.Write("没有找到备份文件。");
                        return;
                    }
                    context.Output.Write($"备份文件（{backups.Count}）：{BackupManager.ResolveBackupRoot()}");
                    foreach (BackupEntry entry in backups)
                        context.Output.Write($"  {entry.FileName}（{entry.SizeBytes / 1024.0 / 1024.0:F1} MB，{entry.ModifiedLocal:yyyy-MM-dd HH:mm:ss}）");
                    return;

                case "verify":
                case "check":
                    if (context.Arguments.Length < 2)
                    {
                        context.Output.WriteError("用法：backup verify <文件名>");
                        return;
                    }
                    if (BackupManager.Verify(context.Arguments[1], out string verifyMessage))
                        context.Output.Write(verifyMessage);
                    else
                        context.Output.WriteError(verifyMessage);
                    return;

                case "restore":
                    if (context.Arguments.Length < 2)
                    {
                        context.Output.WriteError("用法：backup restore <文件名>");
                        return;
                    }
                    if (context.Server.ActivePeerCount > 0)
                    {
                        context.Output.WriteError("有玩家在线时不能恢复备份；请先让玩家离开。");
                        return;
                    }
                    string? restored = BackupManager.RestoreToNewWorld(context.Arguments[1], out string restoreMessage);
                    if (restored == null)
                    {
                        context.Output.WriteError(restoreMessage);
                        return;
                    }
                    string restoredFolder = Path.GetFileName(restored);
                    ServerConfig.Current.Paths.NextWorldSave = restoredFolder;
                    ConfigLoader.MarkEdited("Paths.NextWorldSave");
                    ConfigLoader.Save();
                    context.Output.Write($"已恢复到新世界目录：{restoredFolder}");
                    context.Output.Write("已排队为下次启动世界：重启服务器后自动载入。");
                    return;

                default:
                    context.Output.WriteError("用法：backup [now|list|verify <文件名>|restore <文件名>]");
                    return;
            }
        }

        private static void WhitelistCommand(CommandContext context)
        {
            ServerConfig.AccessSection access = ServerConfig.Current.Access;
            string sub = context.Arguments.Length == 0 ? "list" : context.Arguments[0].ToLowerInvariant();

            switch (sub)
            {
                case "list":
                case "":
                    context.Output.Write($"白名单：{(access.WhitelistEnabled ? "已开启" : "已关闭")}，共 {access.Whitelist.Count} 项。");
                    if (access.Whitelist.Count == 0)
                        context.Output.Write("  （空）用法：whitelist add <名字|ID>");
                    else
                        foreach (string entry in access.Whitelist)
                            context.Output.Write("  " + entry);
                    return;

                case "on":
                case "enable":
                    access.WhitelistEnabled = true;
                    ConfigLoader.Save();
                    context.Output.Write("白名单已开启：只有名单内的玩家可以加入。");
                    if (access.Whitelist.Count == 0)
                        context.Output.WriteError("注意：白名单为空，所有玩家都会被拒绝；请先 whitelist add <名字>。");
                    return;

                case "off":
                case "disable":
                    access.WhitelistEnabled = false;
                    ConfigLoader.Save();
                    context.Output.Write("白名单已关闭：所有玩家都可以加入。");
                    return;

                case "add":
                    if (context.Arguments.Length < 2)
                    {
                        context.Output.WriteError("用法：whitelist add <名字|ID>");
                        return;
                    }
                    string addName = context.Arguments[1];
                    if (TryFindOnlineFarmer(context.Server, addName, context.SenderId, out _, out Farmer? addFarmer) && addFarmer != null)
                        addName = addFarmer.Name;
                    if (access.Whitelist.Any(value => value.Equals(addName, StringComparison.OrdinalIgnoreCase)))
                    {
                        context.Output.Write($"{addName} 已经在白名单中。");
                        return;
                    }
                    access.Whitelist.Add(addName);
                    ConfigLoader.Save();
                    context.Output.Write($"已加入白名单：{addName}。");
                    return;

                case "remove":
                case "del":
                case "delete":
                    if (context.Arguments.Length < 2)
                    {
                        context.Output.WriteError("用法：whitelist remove <名字|ID>");
                        return;
                    }
                    string removeName = context.Arguments[1];
                    if (TryFindOnlineFarmer(context.Server, removeName, context.SenderId, out _, out Farmer? removeFarmer) && removeFarmer != null)
                        removeName = removeFarmer.Name;
                    if (access.Whitelist.RemoveAll(value => value.Equals(removeName, StringComparison.OrdinalIgnoreCase)) > 0)
                    {
                        ConfigLoader.Save();
                        context.Output.Write($"已从白名单移除：{removeName}。");
                    }
                    else
                    {
                        context.Output.WriteError($"{removeName} 不在白名单中。");
                    }
                    return;

                default:
                    context.Output.WriteError("用法：whitelist [list|add <名字|ID>|remove <名字|ID>|on|off]");
                    return;
            }
        }

        private static void MuteCommand(CommandContext context)
        {
            if (context.Arguments.Length == 1 &&
                (context.Arguments[0].Equals("list", StringComparison.OrdinalIgnoreCase) ||
                 context.Arguments[0].Equals("ls", StringComparison.OrdinalIgnoreCase)))
            {
                IReadOnlyList<string> muted = AccessControl.MutedEntries;
                if (muted.Count == 0)
                {
                    context.Output.Write("当前没有被禁言的玩家。");
                    return;
                }
                context.Output.Write($"已禁言 {muted.Count} 项：");
                foreach (string entry in muted)
                    context.Output.Write("  " + entry);
                return;
            }

            if (context.Arguments.Length == 0)
            {
                context.Output.WriteError("用法：mute <player> | mute list");
                return;
            }

            string target = context.Arguments[0];
            if (TryFindOnlineFarmer(context.Server, target, context.SenderId, out _, out Farmer? mutedFarmer) && mutedFarmer != null)
                target = mutedFarmer.Name;

            if (AccessControl.Mute(target))
            {
                context.Output.Write($"已禁言：{target}。");
                Log.Info("Access", $"{context.SenderName} muted {target}.");
            }
            else
            {
                context.Output.Write($"{target} 已经在禁言名单中。");
            }
        }

        private static void UnmuteCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0)
            {
                context.Output.WriteError("用法：unmute <player>");
                return;
            }

            string target = context.Arguments[0];
            if (TryFindOnlineFarmer(context.Server, target, context.SenderId, out _, out Farmer? mutedFarmer) && mutedFarmer != null)
                target = mutedFarmer.Name;

            if (AccessControl.Unmute(target))
            {
                context.Output.Write($"已解除禁言：{target}。");
                Log.Info("Access", $"{context.SenderName} unmuted {target}.");
            }
            else
            {
                context.Output.WriteError($"{target} 不在禁言名单中。");
            }
        }

        private static void OpCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0)
            {
                context.Output.WriteError("用法：op <player>");
                return;
            }

            string name = context.Arguments[0];
            long id = 0;
            if (TryFindOnlineFarmer(context.Server, name, context.SenderId, out long found, out Farmer? farmer) && farmer != null)
            {
                id = found;
                name = farmer.Name;
            }

            if (OpStore.Add(name, id))
            {
                context.Output.Write($"已将 {name}{(id != 0 ? $"（{id}）" : "")} 设为管理员。");
                Log.Info("Ops", $"{context.SenderName} granted operator to {name} ({id}).");
            }
            else
            {
                context.Output.Write($"{name} 已经是管理员了。");
            }
        }

        private static void DeopCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0)
            {
                context.Output.WriteError("用法：deop <player|id>");
                return;
            }

            string identifier = context.Arguments[0];
            if (TryFindOnlineFarmer(context.Server, identifier, context.SenderId, out long id, out Farmer? farmer) && farmer != null)
                identifier = id.ToString();

            if (OpStore.Remove(identifier))
            {
                context.Output.Write($"已移除管理员：{context.Arguments[0]}。");
                Log.Info("Ops", $"{context.SenderName} revoked operator from {context.Arguments[0]}.");
            }
            else
            {
                context.Output.WriteError($"'{context.Arguments[0]}' 不在管理员列表中。");
            }
        }

        private static void OpsCommand(CommandContext context)
        {
            if (OpStore.Entries.Count == 0)
            {
                context.Output.Write("当前没有管理员。在控制台执行 op <玩家名> 添加。");
                return;
            }

            context.Output.Write($"管理员（{OpStore.Entries.Count}）：");
            foreach (OpEntry entry in OpStore.Entries)
                context.Output.Write($"  {entry.Name}{(entry.UniqueMultiplayerID != 0 ? $" ({entry.UniqueMultiplayerID})" : "（待绑定 ID）")}");
        }

        // ------------------------------------------------------------------ player utilities

        private static void GiveCommand(CommandContext context)
        {
            if (context.Arguments.Length < 2)
            {
                context.Output.WriteError("用法：give <player> <itemId> [count]，例如 give 111 (O)388 5");
                return;
            }

            if (!TryFindOnlineFarmer(context.Server, context.Arguments[0], context.SenderId, out long id, out Farmer? farmer) || farmer == null)
            {
                context.Output.WriteError($"找不到在线玩家 '{context.Arguments[0]}'。");
                return;
            }

            string itemId = NormalizeItemId(context.Arguments[1]);
            int count = 1;
            if (context.Arguments.Length >= 3 &&
                (!int.TryParse(context.Arguments[2], out count) || count < 1 || count > 999))
            {
                context.Output.WriteError("数量需在 1-999 之间。");
                return;
            }

            Item? item = ItemRegistry.Create(itemId, count, 0, true);
            if (item == null)
            {
                context.Output.WriteError($"未知物品 ID：{itemId}。");
                return;
            }

            Item? leftover = farmer.addItemToInventory(item);
            if (leftover != null && leftover.Stack > 0)
            {
                Game1.createItemDebris(leftover, farmer.Position, -1, farmer.currentLocation);
                context.Output.Write($"{farmer.Name} 背包已满，{leftover.DisplayName} 掉落在脚下。");
            }
            else
            {
                context.Output.Write($"已给予 {farmer.Name} {count}x {item.DisplayName}。");
            }
            Log.Info("Commands", $"{context.SenderName} gave {count}x {itemId} to {farmer.Name} ({id}).");
        }

        private static void HealCommand(CommandContext context)
        {
            bool targetingSelf = context.Arguments.Length == 0 ||
                string.Equals(context.Arguments[0], context.SenderName, StringComparison.OrdinalIgnoreCase) ||
                context.Arguments[0] is "me" or "self";

            if (!targetingSelf && !context.IsOperator)
            {
                context.Output.WriteError("只有 OP 可以治疗其他玩家。");
                return;
            }

            bool resolved = targetingSelf
                ? TryFindFarmerById(context.SenderId, out _, out Farmer? farmer)
                : TryFindOnlineFarmer(context.Server, context.Arguments[0], context.SenderId, out _, out farmer);

            if (!resolved || farmer == null)
            {
                string target = context.Arguments.Length > 0 ? context.Arguments[0] : "自己";
                context.Output.WriteError($"找不到在线玩家 '{target}'。");
                return;
            }

            farmer.stamina = farmer.MaxStamina;
            farmer.health = farmer.maxHealth;
            farmer.exhausted.Value = false;
            context.Output.Write($"已恢复 {farmer.Name} 的体力与生命。");
        }

        private static void TeleportCommand(CommandContext context)
        {
            if (context.Arguments.Length < 2)
            {
                context.Output.WriteError("用法：tp <player> <x> <y>，或 tp <player> <targetPlayer>");
                return;
            }

            if (!TryFindOnlineFarmer(context.Server, context.Arguments[0], context.SenderId, out _, out Farmer? farmer) || farmer == null)
            {
                context.Output.WriteError($"找不到在线玩家 '{context.Arguments[0]}'。");
                return;
            }

            if (context.Arguments.Length >= 3 &&
                int.TryParse(context.Arguments[1], out int tileX) &&
                int.TryParse(context.Arguments[2], out int tileY))
            {
                farmer.Position = new Vector2(tileX * 64f, tileY * 64f);
                farmer.Halt();
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                context.Output.Write($"已把 {farmer.Name} 传送到 ({tileX},{tileY})。");
                return;
            }

            if (!TryFindOnlineFarmer(context.Server, context.Arguments[1], context.SenderId, out _, out Farmer? targetFarmer) || targetFarmer == null)
            {
                context.Output.WriteError("坐标无效，且找不到目标玩家。");
                return;
            }

            farmer.currentLocation = targetFarmer.currentLocation;
            farmer.Position = targetFarmer.Position;
            farmer.Halt();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            context.Output.Write($"已把 {farmer.Name} 传送到 {targetFarmer.Name} 身边。");
        }

        private static void MoneyCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0)
            {
                context.Output.Write($"当前团队金币：{Game1.player?.team?.money.Value ?? 0:N0}g");
                return;
            }

            if (!int.TryParse(context.Arguments[0], out int amount) || amount < 0)
            {
                context.Output.WriteError("用法：money [amount]（非负整数）");
                return;
            }

            Game1.player.team.money.Value = amount;
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            context.Output.Write($"团队金币已设置为 {amount:N0}g。");
        }

        private static void PluginsCommand(CommandContext context)
        {
            string sub = context.Arguments.Length > 0 ? context.Arguments[0].ToLowerInvariant() : "";
            string? name = context.Arguments.Length > 1 ? context.Arguments[1] : null;

            switch (sub)
            {
                case "":
                case "list":
                    ListPlugins(context);
                    return;

                case "reload":
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        context.Output.WriteError("用法：plugins reload <插件名|all>");
                        return;
                    }
                    if (string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Output.Write(PluginHost.ReloadAll(ServerConfig.Current));
                        return;
                    }
                    string? reloadError = PluginHost.Reload(ServerConfig.Current, name);
                    if (reloadError == null)
                        context.Output.Write($"已重载插件 '{name}'。");
                    else
                        context.Output.WriteError(reloadError);
                    return;

                case "enable":
                case "disable":
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        context.Output.WriteError($"用法：plugins {sub} <插件名>");
                        return;
                    }
                    bool enable = sub == "enable";
                    string? switchError = PluginHost.SetEnabled(ServerConfig.Current, name, enable);
                    if (switchError == null)
                        context.Output.Write($"已{(enable ? "启用" : "禁用")}插件 '{name}'（已写入 config.json）。");
                    else
                        context.Output.WriteError(switchError);
                    return;

                case "install":
                    InstallPlugin(context, name);
                    return;

                case "stats":
                    PluginStats(context, name);
                    return;

                case "doctor":
                case "diagnostics":
                    PluginDoctor(context);
                    return;

                case "search":
                case "find":
                    PluginSearch(context, name);
                    return;

                case "repo":
                case "repositories":
                    PluginRepositoryCommand(context, name);
                    return;

                case "update":
                    UpdatePlugins(context, name);
                    return;

                case "check-updates":
                case "check":
                    CheckPluginUpdates(context, name);
                    return;

                case "config":
                    PluginConfigCommand(context, name);
                    return;

                case "info":
                    ShowPluginInfo(context, name);
                    return;

                case "perm":
                case "permission":
                case "permissions":
                    PluginPermissionsCommand(context, name);
                    return;

                case "delete":
                case "remove":
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        context.Output.WriteError("用法：plugins delete <插件名> confirm");
                        return;
                    }
                    if (context.Arguments.Length < 3 ||
                        !string.Equals(context.Arguments[2], "confirm", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Output.WriteError($"删除会永久移除插件包，数据目录保留。确认请执行：plugins delete {name} confirm");
                        return;
                    }
                    string? deleteError = PluginHost.Delete(ServerConfig.Current, name);
                    if (deleteError == null)
                        context.Output.Write($"已删除插件包 '{name}'（plugins 数据目录已保留）。");
                    else
                        context.Output.WriteError(deleteError);
                    return;

                default:
                    context.Output.WriteError("用法：plugins [list | install <包路径|URL|名字> | update <名字|all> | check-updates | reload <名字|all> | enable/disable <名字> | config <名字> [get|set|unset] | info <名字> | stats [名字] | doctor | search [关键词] | repo list|add|remove | delete <名字> confirm]");
                    return;
            }
        }

        /// <summary>Installs a local package, downloads one from an http(s) URL, or resolves a repository name.</summary>
        private static void InstallPlugin(CommandContext context, string? source, string? expectedSha256 = null)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                context.Output.WriteError("用法：plugins install <插件包路径|URL|仓库插件名>（.vsp 或 .zip，路径含空格请加引号）");
                return;
            }

            if (!PluginInstaller.IsUrl(source) && !File.Exists(source))
            {
                // Repository indexes are remote: resolve them off the simulation thread so a slow
                // or unreachable index cannot freeze every connected player.
                context.Output.Write($"正在仓库中查找 {source}…");
                ICommandOutput repoOutput = context.Output;
                string query = source;
                Task.Run(() =>
                {
                    string? resolveError = PluginRepository.Resolve(query, out PluginRepositoryEntry? entry);
                    Program.RunOnMainThread(() =>
                    {
                        if (resolveError != null)
                        {
                            repoOutput.WriteError(resolveError);
                            return;
                        }

                        repoOutput.Write($"从仓库 {entry!.Repository} 安装 {entry.Name} v{entry.Version}…");
                        InstallPlugin(context, entry.Url, entry.Sha256);
                    });
                });
                return;
            }

            if (!PluginInstaller.IsUrl(source))
            {
                string? installError = PluginHost.Install(ServerConfig.Current, source, overwrite: false, out string? stem);
                if (installError != null)
                {
                    context.Output.WriteError(installError);
                    return;
                }

                string? loadError = PluginHost.LoadInstalled(ServerConfig.Current, stem!);
                if (loadError != null)
                {
                    PluginHost.Delete(ServerConfig.Current, stem!);
                    context.Output.WriteError($"{loadError}（已移除安装失败的包）");
                    return;
                }
                context.Output.Write($"插件包 '{stem}' 已安装并加载。");
                return;
            }

            context.Output.Write($"正在下载 {source} …（下载在后台进行，完成后会在此输出结果）");
            Log.Info("Plugins", $"Downloading plugin package from {source}...");
            ICommandOutput output = context.Output;
            string url = source;
            Task.Run(() =>
            {
                try
                {
                    string? error = PluginInstaller.Download(url, out string? temp, expectedSha256);
                    Log.Info("Plugins", error == null
                        ? "Plugin package downloaded; installing on the simulation thread."
                        : $"Plugin download failed: {error}");
                    Program.RunOnMainThread(() =>
                    {
                        if (error != null)
                        {
                            output.WriteError(error);
                            return;
                        }

                        string? installError = PluginHost.Install(ServerConfig.Current, temp!, overwrite: false, out string? stem);
                        PluginInstaller.TryDelete(temp!);
                        if (installError != null)
                        {
                            output.WriteError(installError);
                            return;
                        }

                        string? loadError = PluginHost.LoadInstalled(ServerConfig.Current, stem!);
                        if (loadError != null)
                        {
                            PluginHost.Delete(ServerConfig.Current, stem!);
                            output.WriteError($"{loadError}（已移除安装失败的包）");
                            return;
                        }
                        output.Write($"插件包 '{stem}' 已下载、安装并加载。");
                    });
                }
                catch (Exception ex)
                {
                    Log.Error("Plugins", $"Installing from '{url}' failed", ex);
                    output.WriteError($"安装失败：{ex.Message}");
                }
            });
        }

        /// <summary>Downloads every package that declares <c>updateUrl</c> and replaces newer ones.</summary>
        private static void UpdatePlugins(CommandContext context, string? name)
        {
            var targets = PluginHost.Discovered
                .Where(plugin => !string.IsNullOrWhiteSpace(plugin.UpdateUrl))
                .Where(plugin => string.IsNullOrWhiteSpace(name) ||
                                 string.Equals(name, "all", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(plugin.PackageName, name, StringComparison.OrdinalIgnoreCase))
                .GroupBy(plugin => plugin.PackageName, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray();

            if (targets.Length == 0)
            {
                context.Output.Write("没有可更新的插件（需要在 plugin.json 中声明 updateUrl）。");
                return;
            }

            context.Output.Write($"正在检查 {targets.Length} 个插件的更新…");
            var snapshot = targets.Select(plugin => new
            {
                Name = plugin.PackageName,
                plugin.PackageName,
                plugin.Version,
                plugin.UpdateUrl,
                plugin.UpdateSha256
            }).ToArray();

            ICommandOutput output = context.Output;
            Task.Run(() =>
            {
                var lines = new List<string>();
                var pending = new List<(string Stem, string Temp, string Version)>();

                foreach (var target in snapshot)
                {
                    string? error = PluginInstaller.Download(target.UpdateUrl!, out string? temp, target.UpdateSha256);
                    if (error != null)
                    {
                        lines.Add($"{target.Name}: {error}");
                        continue;
                    }

                    PluginManifest info = PluginInstaller.ReadInfo(temp!);
                    if (PluginVersion.Compare(info.Version, target.Version) <= 0)
                    {
                        PluginInstaller.TryDelete(temp!);
                        lines.Add($"{target.Name}: 已是最新版本 v{target.Version}");
                        continue;
                    }

                    pending.Add((target.PackageName, temp!, info.Version));
                    lines.Add($"{target.Name}: v{target.Version} -> v{info.Version}");
                }

                Program.RunOnMainThread(() =>
                {
                    foreach ((string stem, string temp, string version) in pending)
                    {
                        string? replaceError = PluginHost.ReplacePackage(ServerConfig.Current, stem, temp, out string? backup);
                        PluginInstaller.TryDelete(temp);
                        if (replaceError != null)
                        {
                            lines.Add($"{stem}: {replaceError}");
                            continue;
                        }

                        string? loadError = PluginHost.LoadInstalled(ServerConfig.Current, stem);
                        if (loadError == null)
                        {
                            if (backup != null)
                                PluginInstaller.TryDelete(backup);
                            continue;
                        }

                        if (PluginHost.RestorePackage(stem, backup))
                        {
                            string? rollbackError = PluginHost.LoadInstalled(ServerConfig.Current, stem);
                            lines.Add(rollbackError == null
                                ? $"{stem}: v{version} 加载失败，已回滚到旧版本。"
                                : $"{stem}: v{version} 加载失败，回滚后旧版本仍加载失败：{rollbackError}");
                        }
                        else
                        {
                            lines.Add($"{stem}: 已下载 v{version} 但加载失败：{loadError}");
                        }
                    }

                    foreach (string line in lines)
                        output.Write(line);
                    output.Write(pending.Count == 0 ? "没有需要更新的插件。" : $"更新完成：{pending.Count} 个包已替换并重载。");
                });
            });
        }

        private static void CheckPluginUpdates(CommandContext context, string? name)
        {
            var targets = PluginHost.Discovered
                .Where(plugin => !string.IsNullOrWhiteSpace(plugin.UpdateUrl))
                .Where(plugin => string.IsNullOrWhiteSpace(name) ||
                                 string.Equals(name, "all", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(plugin.PackageName, name, StringComparison.OrdinalIgnoreCase))
                .GroupBy(plugin => plugin.PackageName, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray();

            if (targets.Length == 0)
            {
                context.Output.Write("没有声明 updateUrl 的插件。");
                return;
            }

            context.Output.Write($"正在检查 {targets.Length} 个插件的更新…");
            var snapshot = targets.Select(plugin => new
            {
                Name = plugin.PackageName,
                plugin.Version,
                plugin.UpdateUrl
            }).ToArray();

            ICommandOutput output = context.Output;
            Task.Run(() =>
            {
                var lines = new List<string>();
                foreach (var target in snapshot)
                {
                    string? error = PluginInstaller.Download(target.UpdateUrl!, out string? temp);
                    if (error != null)
                    {
                        lines.Add($"{target.Name}: 检查失败 - {error}");
                        continue;
                    }

                    PluginManifest info = PluginInstaller.ReadInfo(temp!);
                    PluginInstaller.TryDelete(temp!);
                    lines.Add(PluginVersion.Compare(info.Version, target.Version) > 0
                        ? $"{target.Name}: 有更新 v{target.Version} -> v{info.Version}"
                        : $"{target.Name}: 已是最新（v{target.Version}）");
                }

                Program.RunOnMainThread(() =>
                {
                    foreach (string line in lines)
                        output.Write(line);
                });
            });
        }

        /// <summary>Reads and edits the top-level keys of a plugin's <c>config.json</c>.</summary>
        private static void PluginConfigCommand(CommandContext context, string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                context.Output.WriteError("用法：plugins config <插件名> [list | get <键> | set <键> <值> | unset <键>]");
                return;
            }

            DiscoveredPlugin? entry = PluginHost.FindDiscovered(name);
            if (entry == null)
            {
                context.Output.WriteError($"找不到插件 '{name}'。");
                return;
            }

            string path = Path.Combine(entry.DataPath, "config.json");
            string action = context.Arguments.Length > 2 ? context.Arguments[2].ToLowerInvariant() : "list";

            if (action is "list" or "get")
            {
                if (!File.Exists(path))
                {
                    context.Output.Write($"插件 '{entry.Name}' 尚未生成配置文件（{path}）。先让它初始化一次，或直接使用 plugins config {entry.Name} set <键> <值>。");
                    return;
                }

                try
                {
                    JsonObject root = ParseJsonObject(File.ReadAllText(path));
                    if (action == "get")
                    {
                        if (context.Arguments.Length < 4)
                        {
                            context.Output.WriteError("用法：plugins config <插件名> get <键>");
                            return;
                        }

                        JsonNode? node = root[context.Arguments[3]];
                        context.Output.Write(node == null
                            ? $"配置项 '{context.Arguments[3]}' 不存在。"
                            : $"{context.Arguments[3]} = {node.ToJsonString()}");
                        return;
                    }

                    if (root.Count == 0)
                    {
                        context.Output.Write($"配置文件为空：{path}");
                        return;
                    }

                    context.Output.Write($"插件 '{entry.Name}' 配置（{path}）：");
                    foreach (var pair in root)
                        context.Output.Write($"  {pair.Key} = {pair.Value?.ToJsonString() ?? "null"}");
                    context.Output.Write($"修改：plugins config {entry.Name} set <键> <值>；删除：unset <键>；改完执行 plugins reload {entry.Name} 生效。");
                    return;
                }
                catch (Exception ex)
                {
                    context.Output.WriteError($"读取配置失败：{ex.Message}");
                    return;
                }
            }

            if (action is not ("set" or "unset"))
            {
                context.Output.WriteError("用法：plugins config <插件名> [list | get <键> | set <键> <值> | unset <键>]");
                return;
            }

            if (context.Arguments.Length < 4)
            {
                context.Output.WriteError($"用法：plugins config {entry.Name} {action} <键>" +
                    (action == "set" ? " <值>" : ""));
                return;
            }

            try
            {
                JsonObject root = File.Exists(path) ? ParseJsonObject(File.ReadAllText(path)) : new JsonObject();
                string key = context.Arguments[3];

                if (action == "unset")
                {
                    if (!root.Remove(key))
                    {
                        context.Output.Write($"配置项 '{key}' 不存在。");
                        return;
                    }
                }
                else
                {
                    string[] valueTokens = context.Arguments
                        .Skip(4)
                        .Where(token => !token.StartsWith("--", StringComparison.Ordinal))
                        .ToArray();
                    if (valueTokens.Length == 0)
                    {
                        context.Output.WriteError($"用法：plugins config {entry.Name} set <键> <值> [--no-reload]");
                        return;
                    }

                    string raw = string.Join(' ', valueTokens);
                    root[key] = ParseJsonValue(raw);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

                bool noReload = context.Arguments.Any(token =>
                    string.Equals(token, "--no-reload", StringComparison.OrdinalIgnoreCase));
                if (noReload)
                {
                    context.Output.Write($"已写入 {path}；未自动重载，执行 plugins reload {entry.Name} 生效。");
                    return;
                }

                string? reloadError = PluginHost.Reload(ServerConfig.Current, entry.Name);
                context.Output.Write(reloadError == null
                    ? $"已写入 {path}，并已热重载插件 '{entry.Name}'。"
                    : $"已写入 {path}，但热重载失败：{reloadError}");
            }
            catch (Exception ex)
            {
                context.Output.WriteError($"修改配置失败：{ex.Message}");
            }
        }

        private static JsonObject ParseJsonObject(string json)
        {
            var documentOptions = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };
            JsonNode? node = JsonNode.Parse(json, nodeOptions: null, documentOptions);
            return node as JsonObject ?? new JsonObject();
        }

        /// <summary>Accepts JSON literals (numbers, true/false, quoted strings, objects) or a plain string.</summary>
        private static JsonNode? ParseJsonValue(string raw)
        {
            try
            {
                return JsonNode.Parse(raw);
            }
            catch
            {
                return JsonValue.Create(raw);
            }
        }

        private static void ConfigCommand(CommandContext context)
        {
            string sub = context.Arguments.Length > 0 ? context.Arguments[0].ToLowerInvariant() : "list";

            if (sub is "" or "list")
            {
                context.Output.Write("服务器设置（修改：config set <键> <值>）：");
                foreach (string line in ServerSettings.DescribeAll())
                    context.Output.Write(line);
                context.Output.Write("提示：标注「需重启」的项写入 config.json，下次启动生效。");
                return;
            }

            if (sub == "get")
            {
                if (context.Arguments.Length < 2)
                {
                    context.Output.WriteError("用法：config get <键>");
                    return;
                }

                ServerSetting? setting = ServerSettings.Find(context.Arguments[1]);
                if (setting == null)
                {
                    context.Output.WriteError($"未知设置项 '{context.Arguments[1]}'。");
                    return;
                }

                string restart = setting.NeedsRestart ? "（需重启）" : "";
                string hint = string.IsNullOrWhiteSpace(setting.Hint) ? "" : $"｜{setting.Hint}";
                context.Output.Write($"{setting.Key} = {setting.Read()}{restart}｜{setting.Label}{hint}");
                return;
            }

            if (sub == "set")
            {
                if (context.Arguments.Length < 3)
                {
                    context.Output.WriteError("用法：config set <键> <值>");
                    return;
                }

                string key = context.Arguments[1];
                string value = string.Join(' ', context.Arguments.Skip(2));
                string? error = ServerSettings.Set(key, value, out bool needsRestart);
                if (error != null)
                {
                    context.Output.WriteError(error);
                    return;
                }

                string persisted = ServerSettings.ReadValue(key);
                context.Output.Write(needsRestart
                    ? $"{key} 已保存为 '{persisted}'，重启服务器后生效。"
                    : $"{key} 已设置为 '{persisted}'，已立即生效。");
                return;
            }

            context.Output.WriteError("用法：config [list | get <键> | set <键> <值>]");
        }

        private static void ListPlugins(CommandContext context)
        {
            if (!PluginHost.LoadingEnabled)
            {
                context.Output.Write("插件加载已在 config.json 中关闭（Plugins.Enabled = false）。");
                return;
            }

            IReadOnlyList<DiscoveredPlugin> all = PluginHost.Discovered;
            if (all.Count == 0)
            {
                context.Output.Write($"没有发现插件。把 .vsp 插件包放到 {PluginHost.RootDirectory} 后执行 plugins reload all。");
                return;
            }

            int enabled = all.Count(p => p.Status == PluginStatus.Loaded);
            int disabled = all.Count(p => p.Status == PluginStatus.Disabled);
            int failed = all.Count(p => p.Status == PluginStatus.Failed);
            int packages = all.Select(p => p.PackageName).Distinct(StringComparer.OrdinalIgnoreCase).Count();

            context.Output.Write($"插件目录：{PluginHost.RootDirectory}");
            context.Output.Write($"共 {packages} 个包 / {all.Count} 个插件：已启用 {enabled}，已禁用 {disabled}，加载失败 {failed}");

            foreach (DiscoveredPlugin plugin in all)
            {
                string label = plugin.Status switch
                {
                    PluginStatus.Loaded => "[已启用]",
                    PluginStatus.Disabled => "[已禁用]",
                    _ => "[失败]  "
                };
                string version = string.IsNullOrWhiteSpace(plugin.Version) ? "" : $" v{plugin.Version}";
                string bundle = plugin.IsBundle ? "｜多插件包 " + plugin.PackageName : "";
                string detail = plugin.Status == PluginStatus.Loaded ? "" : $" - {plugin.Error}";
                context.Output.Write($"  {label} {plugin.Name}{version}{bundle}{detail}");
            }

            context.Output.Write("提示：plugins install <路径|URL> 安装；plugins update <名字|all> 更新；plugins check-updates 检查更新；" +
                "plugins config <名字> 查看配置；plugins info <名字> 查看详情；plugins perm 管理玩家权限节点；plugins delete <名字> confirm 删除插件包。");
        }

        private static void ShowPluginInfo(CommandContext context, string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                context.Output.WriteError("用法：plugins info <插件名>");
                return;
            }

            DiscoveredPlugin? entry = PluginHost.FindDiscovered(name);
            if (entry == null)
            {
                context.Output.WriteError($"找不到插件 '{name}'。");
                return;
            }

            LoadedPlugin? loaded = PluginHost.FindLoaded(name);
            PluginManifest manifest = entry.Manifest ?? loaded?.Manifest ?? new PluginManifest { Name = entry.Name };

            context.Output.Write($"{entry.Name} v{entry.Version}｜{entry.Status}" +
                (entry.IsBundle ? $"｜多插件包 {entry.PackageName}" : ""));
            if (!string.IsNullOrWhiteSpace(manifest.Author))
                context.Output.Write($"作者：{manifest.Author}");
            if (!string.IsNullOrWhiteSpace(manifest.Description))
                context.Output.Write($"说明：{manifest.Description}");
            context.Output.Write(string.IsNullOrWhiteSpace(entry.SourcePath)
                ? $"目录：{Path.Combine(PluginHost.RootDirectory, entry.PackageName)}"
                : $"插件包：{entry.SourcePath}");
            context.Output.Write($"数据目录：{entry.DataPath}");
            context.Output.Write(entry.Permissions.Count == 0
                ? "权限：未声明（兼容模式授予全部权限）"
                : $"权限：{string.Join(", ", entry.Permissions)}");
            if (!string.IsNullOrWhiteSpace(entry.UpdateUrl))
                context.Output.Write($"更新地址：{entry.UpdateUrl}");
            if (!string.IsNullOrWhiteSpace(manifest.MinimumServerVersion))
                context.Output.Write($"最低服务端版本：{manifest.MinimumServerVersion}");
            context.Output.Write(manifest.Dependencies.Count == 0
                ? "依赖：无"
                : $"依赖：{string.Join(", ", manifest.Dependencies)}");
            if (!string.IsNullOrWhiteSpace(entry.Error))
                context.Output.Write($"状态说明：{entry.Error}");

            if (loaded != null)
            {
                context.Output.Write($"注册命令：{(loaded.Commands.Count == 0 ? "无" : string.Join(", ", loaded.Commands.Select(c => "/" + c.Name)))}");
                context.Output.Write($"定时任务：{PluginScheduler.CountFor(loaded.Name)} 个");
                IPluginMetrics metrics = PluginMetrics.SnapshotOrEmpty(loaded.Name);
                context.Output.Write($"运行统计：{PluginMetrics.Describe(metrics)}");
                if (!string.IsNullOrWhiteSpace(metrics.LastError))
                    context.Output.Write($"最后错误（{metrics.LastErrorAt:HH:mm:ss}）：{metrics.LastError}");
            }
        }

        /// <summary>Shows runtime counters collected per plugin.</summary>
        private static void PluginStats(CommandContext context, string? name)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                LoadedPlugin? loaded = PluginHost.FindLoaded(name);
                if (loaded == null)
                {
                    context.Output.WriteError($"插件 '{name}' 未加载。");
                    return;
                }

                IPluginMetrics metrics = PluginMetrics.SnapshotOrEmpty(loaded.Name);
                context.Output.Write($"{loaded.Name} v{loaded.Version}：{PluginMetrics.Describe(metrics)}");
                if (!string.IsNullOrWhiteSpace(metrics.LastError))
                    context.Output.Write($"最后错误（{metrics.LastErrorAt:HH:mm:ss}）：{metrics.LastError}");
                return;
            }

            IReadOnlyList<LoadedPlugin> loadedPlugins = PluginHost.Loaded;
            if (loadedPlugins.Count == 0)
            {
                context.Output.Write("没有已加载的插件。");
                return;
            }

            context.Output.Write("插件运行统计：");
            foreach (LoadedPlugin plugin in loadedPlugins)
            {
                IPluginMetrics metrics = PluginMetrics.SnapshotOrEmpty(plugin.Name);
                context.Output.Write($"  {plugin.Name} v{plugin.Version}：{PluginMetrics.Describe(metrics)}");
                if (!string.IsNullOrWhiteSpace(metrics.LastError))
                    context.Output.Write($"    最后错误（{metrics.LastErrorAt:HH:mm:ss}）：{metrics.LastError}");
            }
        }

        /// <summary>
        /// Lists plugin-declared permission nodes and edits per-player grants. Each node is owned
        /// by the plugin that registered it, so grants are written to that plugin's data folder.
        /// </summary>
        private static void PluginPermissionsCommand(CommandContext context, string? action)
        {
            string verb = (action ?? "").Trim().ToLowerInvariant();
            string[] args = context.Arguments.Length > 2
                ? context.Arguments.Skip(2).ToArray()
                : Array.Empty<string>();

            if (verb.Length == 0 || verb == "list")
            {
                var rows = new List<string>();
                foreach (LoadedPlugin plugin in PluginHost.Loaded)
                {
                    IPermissionService? permissions = plugin.Context?.PermissionService;
                    if (permissions == null)
                        continue;

                    foreach (PluginPermissionInfo info in permissions.All)
                    {
                        string description = string.IsNullOrWhiteSpace(info.Description)
                            ? ""
                            : $" - {info.Description}";
                        rows.Add($"  {info.Node}｜{(info.DefaultValue ? "默认允许" : "默认拒绝")}｜{plugin.Name}{description}");
                    }
                }

                if (rows.Count == 0)
                {
                    context.Output.Write("没有插件声明权限节点。");
                    return;
                }

                context.Output.Write($"插件权限节点（{rows.Count}）：");
                foreach (string row in rows)
                    context.Output.Write(row);
                context.Output.Write("用法：plugins perm grant|revoke <玩家> <节点>；plugins perm check <玩家>");
                return;
            }

            if (verb == "check")
            {
                string player = args.Length > 0 ? args[0] : "";
                if (player.Length == 0)
                {
                    context.Output.WriteError("用法：plugins perm check <玩家>");
                    return;
                }

                var rows = new List<string>();
                foreach (LoadedPlugin plugin in PluginHost.Loaded)
                {
                    IPermissionService? permissions = plugin.Context?.PermissionService;
                    if (permissions == null)
                        continue;

                    foreach (string grantedNode in permissions.Granted(player))
                        rows.Add($"  {grantedNode}｜{plugin.Name}");
                }

                if (rows.Count == 0)
                {
                    context.Output.Write($"{player} 没有被单独授权的插件权限节点。");
                    return;
                }

                context.Output.Write($"{player} 的插件权限：");
                foreach (string row in rows)
                    context.Output.Write(row);
                return;
            }

            if (verb != "grant" && verb != "revoke")
            {
                context.Output.WriteError("用法：plugins perm [list|check <玩家>|grant <玩家> <节点>|revoke <玩家> <节点>]");
                return;
            }

            if (args.Length < 2)
            {
                context.Output.WriteError($"用法：plugins perm {verb} <玩家> <节点>");
                return;
            }

            string target = args[0];
            string node = args[1];
            int matched = 0;
            var failures = new List<string>();
            foreach (LoadedPlugin plugin in PluginHost.Loaded)
            {
                IPermissionService? permissions = plugin.Context?.PermissionService;
                if (permissions == null)
                    continue;
                if (!permissions.All.Any(info => string.Equals(info.Node, node, StringComparison.OrdinalIgnoreCase)))
                    continue;

                matched++;
                bool changed = verb == "grant"
                    ? permissions.Grant(target, node)
                    : permissions.Revoke(target, node);
                if (!changed)
                    failures.Add(plugin.Name);
            }

            if (matched == 0)
            {
                context.Output.WriteError($"没有插件注册权限节点 '{node}'。用 plugins perm 查看可用节点。");
                return;
            }

            if (failures.Count > 0)
            {
                string hint = verb == "revoke" ? "（可能本来就没有该授权）" : "";
                context.Output.WriteError($"部分插件未更新{hint}：{string.Join(", ", failures)}");
                return;
            }

            context.Output.Write(verb == "grant"
                ? $"已授予 {target} 权限节点 '{node}'。"
                : $"已撤销 {target} 的权限节点 '{node}'。");
        }

        /// <summary>Prints a consolidated health report for the plugin subsystem.</summary>
        private static void PluginDoctor(CommandContext context)
        {
            ServerConfig.PluginSection config = ServerConfig.Current.Plugins;
            IReadOnlyList<LoadedPlugin> loaded = PluginHost.Loaded;
            IReadOnlyList<DiscoveredPlugin> discovered = PluginHost.Discovered;

            context.Output.Write("插件系统诊断：");
            context.Output.Write($"  目录：{PluginHost.RootDirectory}");
            context.Output.Write($"  启用：{config.Enabled} · 自动重载：{config.AutoReload} · 强制显式权限：{config.RequireExplicitPermissions}");
            context.Output.Write($"  已发现 {discovered.Count} 个条目，已加载 {loaded.Count} 个插件，失败 {discovered.Count(p => p.Status == PluginStatus.Failed)} 个。");
            context.Output.Write($"  插件包/加载上下文：{loaded.Select(p => p.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase).Count()} · " +
                                 $"事件订阅：{PluginBus.SubscriptionCount} · 定时任务：{loaded.Sum(p => PluginScheduler.CountFor(p.Name))}");

            foreach (LoadedPlugin plugin in loaded)
            {
                IPluginMetrics metrics = PluginMetrics.SnapshotOrEmpty(plugin.Name);
                int tasks = PluginScheduler.CountFor(plugin.Name);
                string storagePath = Path.Combine(plugin.DataPath, "data", "storage.json");
                long storageBytes = 0;
                try { storageBytes = File.Exists(storagePath) ? new FileInfo(storagePath).Length : 0; } catch { }

                context.Output.Write($"  [OK] {plugin.Name} v{plugin.Version} · 命令 {plugin.Commands.Count} · 任务 {tasks} · " +
                                     $"存储 {storageBytes} B · {PluginMetrics.Describe(metrics)}");
                if (!string.IsNullOrWhiteSpace(metrics.LastError))
                    context.Output.Write($"       最后错误（{metrics.LastErrorAt:HH:mm:ss}）：{metrics.LastError}");
            }

            foreach (DiscoveredPlugin plugin in discovered.Where(p => p.Status != PluginStatus.Loaded))
                context.Output.Write($"  [{plugin.Status}] {plugin.Name} v{plugin.Version}：{plugin.Error ?? "未加载"}");

            var duplicates = loaded
                .SelectMany(plugin => plugin.Commands.Select(command => new { Plugin = plugin.Name, Command = command.Name }))
                .GroupBy(entry => entry.Command, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .ToArray();
            if (duplicates.Length > 0)
            {
                foreach (var group in duplicates)
                    context.Output.Write($"  冲突命令 '{group.Key}'：{string.Join(", ", group.Select(entry => entry.Plugin))}");
            }
            else
            {
                context.Output.Write("  命令注册：无重复");
            }
        }

        /// <summary>Searches every configured repository index.</summary>
        private static void PluginSearch(CommandContext context, string? keyword)
        {
            IReadOnlyList<PluginRepositorySource> sources = PluginRepository.LoadSources();
            if (sources.Count == 0)
            {
                context.Output.Write($"没有配置插件仓库。添加：plugins repo add <名字> <索引 URL>\n索引文件：{PluginRepository.ConfigPath}");
                return;
            }

            context.Output.Write($"正在查询 {sources.Count} 个仓库…");
            ICommandOutput output = context.Output;
            string query = keyword ?? "";
            Task.Run(() =>
            {
                IReadOnlyList<PluginRepositoryEntry> matches = PluginRepository.Search(query, out IReadOnlyList<string> errors);
                Program.RunOnMainThread(() =>
                {
                    foreach (string error in errors)
                        output.WriteError($"仓库：{error}");

                    if (matches.Count == 0)
                    {
                        output.Write(string.IsNullOrWhiteSpace(query)
                            ? "仓库中没有插件。"
                            : $"仓库中没有匹配 '{query}' 的插件。");
                        return;
                    }

                    output.Write($"找到 {matches.Count} 个插件（安装：plugins install <名字>）：");
                    foreach (PluginRepositoryEntry entry in matches)
                    {
                        string version = string.IsNullOrWhiteSpace(entry.Version) ? "" : $" v{entry.Version}";
                        string author = string.IsNullOrWhiteSpace(entry.Author) ? "" : $"｜{entry.Author}";
                        output.Write($"  {entry.Name}{version}｜{entry.Repository}{author}");
                        if (!string.IsNullOrWhiteSpace(entry.Description))
                            output.Write($"    {entry.Description}");
                        if (entry.Permissions.Count > 0)
                            output.Write($"    权限：{string.Join(", ", entry.Permissions)}");
                    }
                });
            });
        }

        private static void PluginRepositoryCommand(CommandContext context, string? action)
        {
            string sub = (action ?? "").Trim().ToLowerInvariant();
            if (sub is "" or "list")
            {
                context.Output.Write($"插件仓库（{PluginRepository.ConfigPath}）：");
                foreach (string line in PluginRepository.DescribeSources())
                    context.Output.Write(line);
                context.Output.Write("添加：plugins repo add <名字> <索引 URL>；删除：plugins repo remove <名字>；搜索：plugins search [关键词]。");
                return;
            }

            if (sub == "add")
            {
                if (context.Arguments.Length < 4)
                {
                    context.Output.WriteError("用法：plugins repo add <名字> <索引 URL>");
                    return;
                }

                string? error = PluginRepository.Add(context.Arguments[2], context.Arguments[3]);
                if (error != null)
                    context.Output.WriteError(error);
                else
                    context.Output.Write($"已添加仓库 '{context.Arguments[2]}'。执行 plugins search 查看可用插件。");
                return;
            }

            if (sub is "remove" or "rm" or "delete")
            {
                if (context.Arguments.Length < 3)
                {
                    context.Output.WriteError("用法：plugins repo remove <名字>");
                    return;
                }

                string? error = PluginRepository.Remove(context.Arguments[2]);
                if (error != null)
                    context.Output.WriteError(error);
                else
                    context.Output.Write($"已删除仓库 '{context.Arguments[2]}'。");
                return;
            }

            context.Output.WriteError("用法：plugins repo [list | add <名字> <URL> | remove <名字>]");
        }

        private static void RulesCommand(CommandContext context)
        {
            string sub = context.Arguments.Length > 0 ? context.Arguments[0].ToLowerInvariant() : "";
            switch (sub)
            {
                case "":
                case "list":
                    context.Output.Write($"规则目录：{RulesEngine.DirectoryPath}｜已加载 {RulesEngine.Count} 条" +
                        (RulesEngine.LoadErrors > 0 ? $"｜错误 {RulesEngine.LoadErrors}" : ""));
                    foreach (string line in RulesEngine.Describe())
                        context.Output.Write(line);
                    context.Output.Write("提示：rules reload 重新读取；rules run <名字> 手动执行（条件仍然生效）。");
                    return;

                case "reload":
                    context.Output.Write(RulesEngine.Reload());
                    return;

                case "run":
                    if (context.Arguments.Length < 2)
                    {
                        context.Output.WriteError("用法：rules run <规则名>");
                        return;
                    }
                    context.Output.Write(RulesEngine.Run(context.Arguments[1]));
                    return;

                default:
                    context.Output.WriteError("用法：rules [list | reload | run <名字>]");
                    return;
            }
        }

        private static void SetLogLevelCommand(CommandContext context)
        {
            if (context.Arguments.Length == 0)
            {
                context.Output.Write($"当前日志级别：{Log.MinimumLevel.ToString().ToLowerInvariant()}");
                return;
            }

            if (!Log.TryParseLevel(context.Arguments[0], out LogLevel level))
            {
                context.Output.WriteError($"未知日志级别 '{context.Arguments[0]}'。可用：trace, debug, info, warn, error, fatal, off。");
                return;
            }

            Log.MinimumLevel = level;
            context.Output.Write($"日志级别已设置为 {level.ToString().ToLowerInvariant()}。");
        }

        // ------------------------------------------------------------------ helpers

        private static string Calendar() =>
            $"Y{Game1.year} {Capitalize(Game1.currentSeason)} {Game1.dayOfMonth}, {Game1.timeOfDay / 100:00}:{Game1.timeOfDay % 100:00}";

        private static string Capitalize(string? s) =>
            string.IsNullOrEmpty(s) ? "?" : char.ToUpperInvariant(s[0]) + s[1..];

        private static string NormalizeItemId(string raw)
        {
            raw = (raw ?? "").Trim();
            if (raw.Length == 0 || raw[0] == '(')
                return raw;
            return "(O)" + raw;
        }

        /// <summary>Resolves an online farmer by farmhand id only.</summary>
        internal static bool TryFindFarmerById(long farmerId, out long id, out Farmer? farmer)
        {
            id = farmerId;
            farmer = null;
            if (farmerId == 0)
                return false;

            Game1.otherFarmers.TryGetValue(farmerId, out farmer);
            return farmer != null;
        }

        /// <summary>
        /// Resolves an online farmer by exact name, unique name prefix, or numeric id.
        /// Also accepts "me"/"self" for the invoking player.
        /// </summary>
        internal static bool TryFindOnlineFarmer(
            HeadlessGameServer server,
            string identifier,
            long senderId,
            out long id,
            out Farmer? farmer)
        {
            id = 0;
            farmer = null;
            identifier = (identifier ?? "").Trim();

            if (identifier.Length == 0)
                return false;

            if (identifier is "me" or "self")
            {
                id = senderId;
                Game1.otherFarmers.TryGetValue(id, out farmer);
                return farmer != null;
            }

            if (long.TryParse(identifier, out long parsed))
                id = parsed;
            else
            {
                List<KeyValuePair<long, Farmer>> matches = Game1.otherFarmers
                    .Where(kvp => kvp.Value != null &&
                        string.Equals(kvp.Value.Name, identifier, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matches.Count == 0)
                {
                    matches = Game1.otherFarmers
                        .Where(kvp => kvp.Value != null &&
                            kvp.Value.Name.StartsWith(identifier, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }

                if (matches.Count == 1)
                {
                    id = matches[0].Key;
                    farmer = matches[0].Value;
                }
            }

            if (id != 0 && farmer == null)
                Game1.otherFarmers.TryGetValue(id, out farmer);

            return id != 0 && farmer != null && server.ActivePeers.ContainsKey(id);
        }
    }
}
