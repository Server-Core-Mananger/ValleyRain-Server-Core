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

            IPlayer? target = _players.Find(player);
            return target?.GiveItem(itemId, count, quality) ?? $"找不到在线玩家 '{player}'。";
        }

        public string? GiveItem(long playerId, string itemId, int count = 1) =>
            GiveItem(playerId, itemId, count, 0);

        public string? GiveItem(long playerId, string itemId, int count, int quality)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            IPlayer? target = _players.Find(playerId);
            return target?.GiveItem(itemId, count, quality) ?? $"找不到在线玩家（ID {playerId}）。";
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
            _players.Find(player)?.Teleport(tileX, tileY) ?? $"找不到在线玩家 '{player}'。";

        public string? Teleport(long playerId, float tileX, float tileY) =>
            _players.Find(playerId)?.Teleport(tileX, tileY) ?? $"找不到在线玩家（ID {playerId}）。";

        public string? TeleportTo(string player, string locationName, float tileX, float tileY) =>
            _players.Find(player)?.TeleportTo(locationName, tileX, tileY) ?? $"找不到在线玩家 '{player}'。";

        public string? TeleportTo(long playerId, string locationName, float tileX, float tileY) =>
            _players.Find(playerId)?.TeleportTo(locationName, tileX, tileY) ?? $"找不到在线玩家（ID {playerId}）。";

        // ---------------------------------------------------------------- chat

        public string? Message(string player, string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return _access.Denied(PluginPermissions.Chat);

            IPlayer? target = _players.Find(player);
            return target?.Message(text) ?? $"找不到在线玩家 '{player}'。";
        }

        public string? Message(long playerId, string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
                return _access.Denied(PluginPermissions.Chat);

            return _players.Find(playerId)?.Message(text) ?? $"找不到在线玩家（ID {playerId}）。";
        }

        public void Broadcast(string text)
        {
            if (!_access.Has(PluginPermissions.Chat))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.Chat));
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
            return _players.Find(playerId)?.Kick(reason) ?? $"找不到在线玩家（ID {playerId}）。";
        }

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

            string line = (commandLine ?? "").Trim().TrimStart('/');
            if (line.Length == 0)
                return "";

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
