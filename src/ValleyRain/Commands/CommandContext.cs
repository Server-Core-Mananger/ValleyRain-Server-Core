#pragma warning disable SYSLIB0050

using System;

namespace ValleyRain
{
    /// <summary>Where a command line came from.</summary>
    public enum CommandSource
    {
        /// <summary>The server's own console / standard input.</summary>
        Console,

        /// <summary>In-game chat beginning with '/'.</summary>
        InGame
    }

    /// <summary>
    /// Command permission tiers. A command declares the minimum tier required;
    /// the console always runs at <see cref="Console"/> so an operator can never
    /// lock themselves out of their own server.
    /// </summary>
    public enum CommandPermission
    {
        /// <summary>Any connected farmhand.</summary>
        Player = 0,

        /// <summary>A farmhand listed in <c>ops.json</c>.</summary>
        Operator = 1,

        /// <summary>The local server console.</summary>
        Console = 2
    }

    /// <summary>Which entry points expose a command.</summary>
    public enum CommandScope
    {
        All,
        ConsoleOnly,
        InGameOnly
    }

    /// <summary>
    /// Destination for command output. The console and in-game chat provide
    /// implementations; a future TUI only needs to add another one.
    /// </summary>
    public interface ICommandOutput
    {
        void Write(string message);
        void WriteError(string message);
    }

    /// <summary>Writes command output to the server console.</summary>
    public sealed class ConsoleCommandOutput : ICommandOutput
    {
        public void Write(string message) => Terminal.WriteLine("  " + message);

        public void WriteError(string message) => Terminal.WriteLine("  " + Style.Paint(message, Style.Yellow));
    }

    /// <summary>
    /// Everything a command handler needs: who invoked it, with which arguments,
    /// under which permission tier, and where the reply should go.
    /// </summary>
    public sealed class CommandContext
    {
        public CommandContext(
            string commandName,
            string[] arguments,
            string rawText,
            CommandSource source,
            CommandPermission permission,
            string senderName,
            long senderId,
            ICommandOutput output,
            HeadlessGameServer server)
        {
            CommandName = commandName;
            Arguments = arguments ?? Array.Empty<string>();
            RawText = rawText ?? "";
            Source = source;
            Permission = permission;
            SenderName = string.IsNullOrWhiteSpace(senderName)
                ? (source == CommandSource.Console ? "Console" : "玩家")
                : senderName;
            SenderId = senderId;
            Output = output;
            Server = server;
        }

        public string CommandName { get; }
        public string[] Arguments { get; }
        public string RawText { get; }
        public CommandSource Source { get; }
        public CommandPermission Permission { get; }
        public string SenderName { get; }
        public long SenderId { get; }
        public ICommandOutput Output { get; }
        public HeadlessGameServer Server { get; }

        public bool IsOperator => Permission >= CommandPermission.Operator;
        public bool IsConsole => Source == CommandSource.Console;

        /// <summary>Text after the command name, preserving the operator's spacing.</summary>
        public string ArgumentsText
        {
            get
            {
                if (Arguments.Length == 0)
                    return "";

                int index = RawText.IndexOf(CommandName, StringComparison.OrdinalIgnoreCase);
                string tail = index >= 0 ? RawText[(index + CommandName.Length)..] : string.Join(' ', Arguments);
                return tail.Trim();
            }
        }
    }
}
