#pragma warning disable SYSLIB0050

using System;

namespace ValleyRain
{
    /// <summary>
    /// Entry point for in-game '/' commands. Commands are executed on the authoritative
    /// simulation thread inside message handling, so handlers may touch game state directly.
    /// </summary>
    internal static class GameChatCommands
    {
        /// <summary>
        /// 允许省略斜杠的命令（登录/帮助这一类新手最需要的）。
        /// 有些键盘布局或中文输入法会吞掉行首的 '/'，玩家打出来的整行根本没被客户端发出去；
        /// 允许直接写命令名可以让这些人照样完成登录。
        /// </summary>
        private static readonly System.Collections.Generic.HashSet<string> BareCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "register", "login", "logout", "resetpassword", "help", "motd"
        };

        /// <summary>常用缩写，解析时直接展开成完整命令名（插件收到的是完整名）。</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string> CommandAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["reg"] = "register",
            ["signup"] = "register"
        };

        /// <summary>把命令行的第一个词换成完整命令名，参数原样保留。</summary>
        private static string ApplyAlias(string line)
        {
            int space = line.IndexOf(' ');
            string head = space < 0 ? line : line[..space];
            if (!CommandAliases.TryGetValue(head, out string? canonical))
                return line;
            return space < 0 ? canonical : canonical + line[space..];
        }

        /// <summary>把聊天原文解析成「命令 + 参数」；不是命令时返回 false。</summary>
        private static bool TryGetCommandLine(string chatText, out string line)
        {
            line = Normalize(chatText).Trim();
            if (line.Length == 0)
                return false;

            // 带斜杠的一律当命令；没斜杠的只认已知命令名，避免把普通聊天当成命令。
            bool slashed = line[0] == '/';
            if (slashed)
                line = line[1..].Trim();
            // 输入法常把 '/' 打成这些符号，去掉后若是已知命令，同样按命令执行。
            else if (line[0] == '\\' || line[0] == '、' || line[0] == '。' || line[0] == '|' || line[0] == '·')
                line = line[1..].Trim();

            if (line.Length == 0)
                return false;

            line = ApplyAlias(line);
            return slashed || BareCommands.Contains(line.Split(' ')[0]);
        }

        public static bool IsCommand(string chatText) => TryGetCommandLine(chatText, out _);

        public static void Execute(HeadlessGameServer server, long farmerId, string senderName, string chatText)
        {
            var output = new ChatCommandOutput(farmerId);
            if (!TryGetCommandLine(chatText, out string line))
                return;
            string command = line.Split(' ')[0];
            string arguments = line.Length > command.Length ? line[(command.Length + 1)..].Trim() : "";

            // Let plugins block commands (e.g. a login plugin that requires /login first).
            var commandEvent = new CommandEventArgs
            {
                PlayerName = senderName,
                PlayerId = farmerId,
                Command = command,
                ArgumentsText = arguments,
                RawLine = line
            };
            ServerEvents.RaiseCommandExecuting(commandEvent);
            if (commandEvent.Cancel)
            {
                if (!string.IsNullOrWhiteSpace(commandEvent.CancelMessage))
                    output.Write(commandEvent.CancelMessage);
                Log.Info("Chat", $"<{senderName}> /{MaskSecrets(line)} (cancelled by a plugin)");
                return;
            }

            try
            {
                Program.ExecuteCommand(
                    line,
                    CommandSource.InGame,
                    senderName,
                    farmerId,
                    output);
                commandEvent.Succeeded = true;
                ServerEvents.RaiseCommandExecuted(commandEvent);
            }
            catch (Exception ex)
            {
                Log.Error("Commands", $"In-game command '{MaskSecrets(chatText)}' failed", ex);
                output.WriteError("命令执行出错，请查看服务端日志。");
                commandEvent.Succeeded = false;
                ServerEvents.RaiseCommandExecuted(commandEvent);
            }
        }

        /// <summary>密码类命令写日志时只保留命令名，避免明文密码落到日志文件里。</summary>
        internal static string MaskSecrets(string line)
        {
            int space = line.IndexOf(' ');
            string head = (space < 0 ? line : line[..space]).TrimStart('/').Trim();
            if (space < 0)
                return head;
            return head.Equals("register", StringComparison.OrdinalIgnoreCase) ||
                   head.Equals("login", StringComparison.OrdinalIgnoreCase)
                ? head + " ******"
                : line;
        }

        /// <summary>
        /// 中文输入法经常把 "/" 和空格打成全角（／、　），命令就会识别失败、被当成普通聊天吞掉。
        /// 这里把全角 ASCII 归一化成半角，并去掉零宽字符，用哪种输入法都能执行命令。
        /// </summary>
        private static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";

            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\u3000')                      // 全角空格
                    sb.Append(' ');
                else if (c >= '\uFF01' && c <= '\uFF5E') // 全角 ASCII（／、（）等）
                    sb.Append((char)(c - 0xFEE0));
                else if (c == '\u200B' || c == '\uFEFF') // 零宽空格 / BOM
                    continue;
                else
                    sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
