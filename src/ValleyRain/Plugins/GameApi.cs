#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;

namespace ValleyRain
{
    internal sealed class PlayerInfo : IPlayerInfo
    {
        public string Name { get; init; } = "";
        public long Id { get; init; }
        public string Location { get; init; } = "";
        public float TileX { get; init; }
        public float TileY { get; init; }
        public int Money { get; init; }
    }

    /// <summary>Captures command output so plugins can run commands and read the reply.</summary>
    internal sealed class StringCommandOutput : ICommandOutput
    {
        private readonly List<string> _lines = new();

        public void Write(string message) => _lines.Add(message);
        public void WriteError(string message) => _lines.Add("ERROR: " + message);
        public override string ToString() => string.Join("\n", _lines);
    }

    /// <summary>Flat game-state facade handed to plugins through <see cref="IPluginContext.Game"/>.</summary>
    internal sealed class PluginGameApi : IGameApi
    {
        private readonly PluginAccess _access;
        private readonly PluginPlayerService _players;
        private readonly PluginWorldService _world;
        private readonly ISchedulerService _scheduler;

        public PluginGameApi(
            PluginAccess access,
            PluginPlayerService players,
            PluginWorldService world,
            ISchedulerService scheduler)
        {
            _access = access;
            _players = players;
            _world = world;
            _scheduler = scheduler;
        }

        public IReadOnlyList<IPlayerInfo> OnlinePlayers =>
            _players.Online.Select(player => new PlayerInfo
            {
                Name = player.Name,
                Id = player.Id,
                Location = player.LocationName,
                TileX = player.TileX,
                TileY = player.TileY,
                Money = player.Money
            }).ToArray();

        public int Money
        {
            get => Game1.player?.team?.money.Value ?? 0;
            set
            {
                if (!_access.Has(PluginPermissions.Players) || Game1.player?.team == null)
                    return;
                Game1.player.team.money.Value = Math.Max(0, value);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public string WorldFolder => SaveManager.ActiveWorldFolder;

        public string Calendar => _world is null
            ? ""
            : $"Y{Game1.year} {Game1.currentSeason} {Game1.dayOfMonth}, " +
              $"{Game1.timeOfDay / 100:00}:{Game1.timeOfDay % 100:00}";

        // ---------------------------------------------------------------- items

        public string? GiveItem(string player, string itemId, int count = 1) =>
            GiveItem(player, itemId, count, 0);

        public string? GiveItem(string player, string itemId, int count, int quality)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            return WithPlayer(_players.Find(player), $"找不到在线玩家 '{player}'。",
                target => target.GiveItem(itemId, count, quality));
        }

        public string? GiveItem(long playerId, string itemId, int count = 1) =>
            GiveItem(playerId, itemId, count, 0);

        public string? GiveItem(long playerId, string itemId, int count, int quality)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            return WithPlayer(_players.Find(playerId), $"找不到在线玩家（ID {playerId}）。",
                target => target.GiveItem(itemId, count, quality));
        }

        public int GetItemCount(string player, string itemId) =>
            _players.Find(player)?.CountItem(itemId) ?? 0;

        public int GetItemCount(long playerId, string itemId) =>
            _players.Find(playerId)?.CountItem(itemId) ?? 0;

        public int RemoveItem(string player, string itemId, int count = 1) =>
            _players.Find(player)?.RemoveItem(itemId, count) ?? 0;

        public int RemoveItem(long playerId, string itemId, int count = 1) =>
            _players.Find(playerId)?.RemoveItem(itemId, count) ?? 0;

        // ---------------------------------------------------------------- movement

        public string? Teleport(string player, float tileX, float tileY) =>
            WithPlayer(_players.Find(player), $"找不到在线玩家 '{player}'。",
                target => target.Teleport(tileX, tileY));

        public string? Teleport(long playerId, float tileX, float tileY) =>
            WithPlayer(_players.Find(playerId), $"找不到在线玩家（ID {playerId}）。",
                target => target.Teleport(tileX, tileY));

        public string? TeleportTo(string player, string locationName, float tileX, float tileY) =>
            WithPlayer(_players.Find(player), $"找不到在线玩家 '{player}'。",
                target => target.TeleportTo(locationName, tileX, tileY));

        public string? TeleportTo(long playerId, string locationName, float tileX, float tileY) =>
            WithPlayer(_players.Find(playerId), $"找不到在线玩家（ID {playerId}）。",
                target => target.TeleportTo(locationName, tileX, tileY));

        // ---------------------------------------------------------------- chat

        public string? Message(string player, string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return _access.Denied(PluginPermissions.Chat);

            return WithPlayer(_players.Find(player), $"找不到在线玩家 '{player}'。",
                target => target.Message(text));
        }

        public string? Message(long playerId, string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return _access.Denied(PluginPermissions.Chat);

            return WithPlayer(_players.Find(playerId), $"找不到在线玩家（ID {playerId}）。",
                target => target.Message(text));
        }

        public void Broadcast(string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.Chat));
                return;
            }
            if (!PluginRateLimiter.Allow(_access.PluginName, "chat", ServerConfig.Current.Plugins.ChatsPerMinute))
            {
                Log.Warn("Plugins", $"插件 '{_access.PluginName}' 聊天频率超限，已丢弃广播。");
                return;
            }
            ServerChat.Broadcast(text);
        }

        // ---------------------------------------------------------------- moderation

        public string? Kick(string player, string reason = "")
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            return _players.Kick(player, reason);
        }

        public string? Kick(long playerId, string reason = "")
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            return WithPlayer(_players.Find(playerId), $"找不到在线玩家（ID {playerId}）。",
                target => target.Kick(reason));
        }

        /// <summary>
        /// Runs an action that returns null on success. A null target yields the supplied
        /// "missing player" message instead of being confused with the action's success value.
        /// </summary>
        private static string? WithPlayer(IPlayer? target, string missing, Func<IPlayer, string?> action) =>
            target == null ? missing : action(target);

        public bool IsOnline(string player) => _players.IsOnline(player);

        public bool IsOnline(long playerId) => _players.Find(playerId) != null;

        public IPlayerInfo? GetPlayer(string player) => ToInfo(_players.Find(player));

        public IPlayerInfo? GetPlayer(long playerId) => ToInfo(_players.Find(playerId));

        private static IPlayerInfo? ToInfo(IPlayer? found)
        {
            if (found == null)
                return null;

            return new PlayerInfo
            {
                Name = found.Name,
                Id = found.Id,
                Location = found.LocationName,
                TileX = found.TileX,
                TileY = found.TileY,
                Money = found.Money
            };
        }

        // ---------------------------------------------------------------- commands

        public string RunCommand(string commandLine)
        {
            string? denied = PluginCommandGuard.Check(commandLine, _access);
            if (denied != null)
                return denied;
            if (!PluginRateLimiter.Allow(_access.PluginName, "command", ServerConfig.Current.Plugins.CommandsPerMinute))
                return "ERROR: 插件命令调用频率超限。";

            string line = (commandLine ?? "").Trim().TrimStart('/');
            if (line.Length == 0)
                return "";

            Log.Info("PluginAudit", $"'{_access.PluginName}' RunCommand: {line}");
            var output = new StringCommandOutput();
            Program.ExecuteCommand(line, CommandSource.Console, "Plugin:" + _access.PluginName, 0, output);
            return output.ToString();
        }

        // ---------------------------------------------------------------- scheduling

        public Guid Schedule(TimeSpan interval, Action action) =>
            _scheduler.Schedule(interval, action);

        public Guid ScheduleOnce(TimeSpan delay, Action action) =>
            _scheduler.ScheduleOnce(delay, action);

        public Guid ScheduleDaily(Action action) =>
            _scheduler.ScheduleDaily(action);

        public bool CancelSchedule(Guid id) => _scheduler.Cancel(id);

        // ---------------------------------------------------------------- world

        public bool Save()
        {
            if (!_access.Has(PluginPermissions.World))
                return false;
            return SaveManager.WriteWorldSave();
        }

        public int TimeOfDay
        {
            get => _world.TimeOfDay;
            set => _world.TimeOfDay = value;
        }

        public int Year => _world.Year;

        public string Season
        {
            get => _world.Season;
            set => _world.Season = value;
        }

        public int DayOfMonth
        {
            get => _world.DayOfMonth;
            set => _world.DayOfMonth = value;
        }

        public string Weather
        {
            get => _world.Weather;
            set => _world.Weather = value;
        }
    }
}
