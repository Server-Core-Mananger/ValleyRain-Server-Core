using System;
using ValleyRain;

namespace EventProbe
{
    /// <summary>
    /// Subscribes to the newly added event hooks and triggers them from a command so the whole
    /// detection pipeline (GameEventWatcher → ServerEvents → PluginEventBus) is regression-tested.
    /// </summary>
    public sealed class EventProbe : IValleyPlugin
    {
        private IPluginContext _context = null!;

        public string Name => "EventProbe";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;

            context.Events.Subscribe<FriendshipChangedEventArgs>(args =>
                context.Logger.Info($"EVTPROBE FriendshipChanged {args.NpcName} {args.PreviousPoints}->{args.CurrentPoints}"));
            context.Events.Subscribe<ItemPickedUpEventArgs>(args =>
                context.Logger.Info($"EVTPROBE ItemPickedUp {args.QualifiedItemId} x{args.Count}"));
            context.Events.Subscribe<BuildingPlacedEventArgs>(args =>
                context.Logger.Info($"EVTPROBE BuildingPlaced {args.BuildingType} @{args.TileX},{args.TileY}"));
            context.Events.Subscribe<BuildingDemolishedEventArgs>(args =>
                context.Logger.Info($"EVTPROBE BuildingDemolished {args.BuildingType} @{args.TileX},{args.TileY}"));
            context.Events.Subscribe<PlayerDiedEventArgs>(args =>
                context.Logger.Info($"EVTPROBE PlayerDied {args.PlayerName}"));
            context.Events.Subscribe<MineLevelChangedEventArgs>(args =>
                context.Logger.Info($"EVTPROBE MineLevelChanged {args.PreviousLevel}->{args.CurrentLevel}"));

            context.RegisterCommand(
                "eventprobe",
                "eventprobe <player>",
                "触发新事件钩子自检（好感/背包/拆除）。",
                Run,
                CommandPermission.Operator);
        }

        public void Shutdown()
        {
        }

        private void Run(PluginCommandContext ctx)
        {
            string player = ctx.ArgumentsText.Trim();
            if (player.Length == 0)
            {
                ctx.ReplyError("用法：eventprobe <player>");
                return;
            }

            string? friendshipError = _context.Npcs.SetFriendship(player, "Abigail", 250);
            ctx.Reply(friendshipError == null ? "EVTPROBE set friendship ok" : $"EVTPROBE friendship error: {friendshipError}");

            string? giveError = _context.Game.GiveItem(player, "(O)388", 3);
            ctx.Reply(giveError == null ? "EVTPROBE give ok" : $"EVTPROBE give error: {giveError}");

            string? demolishError = _context.Admin.DemolishBuilding("#6");
            ctx.Reply(demolishError == null ? "EVTPROBE demolish ok" : $"EVTPROBE demolish error: {demolishError}");

            string? buildError = _context.Farm.Build("Coop", 45, 25, "Farm", instant: true);
            ctx.Reply(buildError == null ? "EVTPROBE build ok" : $"EVTPROBE build error: {buildError}");

            string? warpError = _context.World.Warp(player, "Mine", 10, 10);
            ctx.Reply(warpError == null
                ? $"EVTPROBE warp ok location={_context.Players.Find(player)?.LocationName}"
                : $"EVTPROBE warp error: {warpError}");

            IPlayer? target = _context.Players.Find(player);
            if (target != null)
            {
                target.Health = 0;
                ctx.Reply("EVTPROBE health0 ok");
            }

            ctx.Reply("EVTPROBE DONE");
        }
    }
}
