using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using StardewModdingAPI;
using StardewModdingAPI.Framework;
using SmapiLogLevel = StardewModdingAPI.LogLevel;

namespace ValleyRain.Smapi
{
    /// <summary>
    /// Bridges SMAPI's <see cref="ICommandHelper"/> onto the server command registry, so mod
    /// commands behave like built-ins on the console and as <c>/name</c> in game chat.
    ///
    /// Commands default to OP: a client-side mod's commands should not be handed to every
    /// farmhand by accident.
    /// </summary>
    internal sealed class SmapiCommandHelper : ICommandHelper
    {
        private static readonly Regex ValidName = new("^[a-zA-Z0-9_]+$", RegexOptions.Compiled);

        private readonly IModMetadata _mod;
        private readonly string _modName;
        private readonly IMonitor _monitor;
        private readonly List<ServerCommand> _commands = new();

        public SmapiCommandHelper(IModMetadata mod, IMonitor monitor)
        {
            _mod = mod;
            _modName = string.IsNullOrWhiteSpace(mod.Manifest.UniqueID) ? mod.DisplayName : mod.Manifest.UniqueID.Trim();
            _monitor = monitor;
            ModID = _modName;
        }

        /// <inheritdoc />
        public string ModID { get; }

        /// <summary>Commands registered on behalf of this mod, for unload and <c>mods info</c>.</summary>
        public IReadOnlyList<ServerCommand> Commands => _commands;

        /// <inheritdoc />
        public ICommandHelper Add(string name, string documentation, Action<string, string[]> callback)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentNullException(nameof(name));
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));
            if (!ValidName.IsMatch(name))
                throw new FormatException("命令名只能包含字母、数字和下划线。");
            if (Program.CommandRegistry.Find(name) != null)
                throw new ArgumentException($"命令 '{name}' 已被占用。", nameof(name));

            string documentationText = string.IsNullOrWhiteSpace(documentation)
                ? $"由 SMAPI mod {_modName} 注册的命令。"
                : documentation.Trim();

            var command = new ServerCommand(
                name: name,
                usage: name,
                description: documentationText,
                handler: ctx => Invoke(name, callback, ctx),
                permission: CommandPermission.Operator,
                scope: CommandScope.All);

            Program.CommandRegistry.Register(command);
            _commands.Add(command);
            _monitor.Log($"{_modName} 注册了命令 '{name}'。", SmapiLogLevel.Trace);
            return this;
        }

        /// <summary>Remove every command this mod registered (used on shutdown).</summary>
        public void UnregisterAll()
        {
            foreach (ServerCommand command in _commands)
                Program.CommandRegistry.Unregister(command);

            _commands.Clear();
        }

        private void Invoke(string name, Action<string, string[]> callback, CommandContext ctx)
        {
            try
            {
                callback(name, ctx.Arguments);
            }
            catch (Exception ex)
            {
                // A mod command must never bubble into the server loop: report and keep going.
                Log.Error("SMAPI", $"{_modName} 的命令 '{name}' 抛出异常", ex);
                ctx.Output.WriteError($"命令执行失败：{ex.Message}");
            }
        }
    }
}
