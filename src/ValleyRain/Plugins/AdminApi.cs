#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;

namespace ValleyRain
{
    /// <summary>
    /// Operator-grade actions that have no client-side equivalent on a dedicated host: achievement
    /// unlocks, HUD notifications (vanilla protocol 21), save inspection, building demolition and
    /// festival inspection. Mutations require the matching manifest capability.
    /// </summary>
    public interface IAdminService
    {
        /// <summary>Unlocks one achievement for a player (online or saved). Requires <c>players</c>.</summary>
        bool UnlockAchievement(string player, int achievementId);

        /// <summary>Unlocks every achievement for a player. Requires <c>players</c>.</summary>
        bool UnlockAllAchievements(string player);

        /// <summary>Shows a HUD toast on one online client. Requires <c>chat</c>.</summary>
        bool SendHud(string player, string message);

        /// <summary>Shows a HUD toast on every connected client. Requires <c>chat</c>.</summary>
        bool SendHudAll(string message);

        /// <summary>Read-only save health report lines (same output as <c>savecheck</c>).</summary>
        IReadOnlyList<string> InspectSave();

        /// <summary>Backup archive names for the active world.</summary>
        IReadOnlyList<string> Backups { get; }

        /// <summary>Creates a backup archive. Requires <c>world</c>.</summary>
        bool BackupNow(string label = "插件");

        /// <summary>Farm building descriptions, e.g. <c>Cabin [Cabin] @(35,22)</c>.</summary>
        IReadOnlyList<string> Buildings();

        /// <summary>
        /// Demolishes a building chosen by <c>#index</c>, <c>x,y</c> or name. Requires <c>world</c>.
        /// Returns null on success, otherwise the reason it was refused.
        /// </summary>
        string? DemolishBuilding(string selector, bool force = false);

        /// <summary>Current farmhand building-move permission (<c>On</c>/<c>OwnedBuildings</c>/<c>Off</c>).</summary>
        string BuildingPermission { get; set; }

        bool IsFestivalDay { get; }

        string? TodaysFestivalName { get; }

        int FestivalStartTime { get; }

        int FestivalEndTime { get; }

        /// <summary>Force-finishes a story event a client is stuck in. Requires <c>world</c>.</summary>
        bool ForceEndEvent();
    }

    internal sealed class PluginAdminService : IAdminService
    {
        private readonly PluginAccess _access;

        public PluginAdminService(PluginAccess access)
        {
            _access = access;
        }

        public bool UnlockAchievement(string player, int achievementId)
        {
            if (!_access.Has(PluginPermissions.Players))
                return false;

            Farmer? farmer = FindFarmer(player);
            if (farmer == null)
                return false;

            ServerAdminActions.UnlockAchievement(farmer, achievementId.ToString());
            return true;
        }

        public bool UnlockAllAchievements(string player)
        {
            if (!_access.Has(PluginPermissions.Players))
                return false;

            Farmer? farmer = FindFarmer(player);
            if (farmer == null)
                return false;

            ServerAdminActions.UnlockAchievement(farmer, "all");
            return true;
        }

        public bool SendHud(string player, string message)
        {
            if (!_access.Has(PluginPermissions.Chat) || string.IsNullOrWhiteSpace(message))
                return false;

            HeadlessGameServer? server = Program.ActiveServer;
            Farmer? farmer = FindFarmer(player);
            if (server == null || farmer == null)
                return false;

            if (!server.ActivePeers.ContainsKey(farmer.UniqueMultiplayerID))
                return false;

            ServerChat.SendHud(server, farmer.UniqueMultiplayerID, message);
            return true;
        }

        public bool SendHudAll(string message)
        {
            if (!_access.Has(PluginPermissions.Chat) || string.IsNullOrWhiteSpace(message))
                return false;

            HeadlessGameServer? server = Program.ActiveServer;
            if (server == null)
                return false;

            foreach (long peerId in server.ActivePeers.Keys.ToList())
                ServerChat.SendHud(server, peerId, message);

            return server.ActivePeerCount > 0;
        }

        public IReadOnlyList<string> InspectSave() => SaveHealthCheck.Format(SaveHealthCheck.Inspect());

        public IReadOnlyList<string> Backups =>
            BackupManager.ListBackups().Select(entry => entry.FileName).ToArray();

        public bool BackupNow(string label = "插件")
        {
            if (!_access.Has(PluginPermissions.World))
                return false;

            return BackupManager.BackupNow(string.IsNullOrWhiteSpace(label) ? "插件" : label);
        }

        public IReadOnlyList<string> Buildings()
        {
            Farm? farm = Game1.getFarm();
            if (farm == null)
                return Array.Empty<string>();

            return farm.buildings
                .Select(building => BuildingPermissionManager.DescribeBuilding(building))
                .ToArray();
        }

        public string? DemolishBuilding(string selector, bool force = false)
        {
            if (!_access.Has(PluginPermissions.World))
                return "缺少 world 权限。";

            Farm? farm = Game1.getFarm();
            if (farm == null)
                return "农场尚未加载。";

            if (!BuildingPermissionManager.TrySelectBuilding(farm, selector ?? "", out Building? target, out string error) ||
                target == null)
                return error;

            return BuildingPermissionManager.TryDemolishBuildingAuthoritatively(
                farm,
                target,
                allowCustomizedCabin: force,
                out _,
                out string? demolishError)
                ? null
                : $"无法拆除：{demolishError}";
        }

        public string BuildingPermission
        {
            get => Game1.player?.team == null
                ? "Off"
                : FormatPermission(Game1.player.team.farmhandsCanMoveBuildings.Value);
            set
            {
                if (!_access.Has(PluginPermissions.World))
                    return;

                if (!BuildingPermissionManager.TryParsePermission(value, out FarmerTeam.RemoteBuildingPermissions mode))
                    return;

                BuildingPermissionManager.SetPermission(mode);
            }
        }

        public bool IsFestivalDay => HeadlessEventCoordinator.IsFestivalDay;

        public string? TodaysFestivalName => HeadlessEventCoordinator.TodaysFestivalName;

        public int FestivalStartTime => HeadlessEventCoordinator.FestivalStartTime;

        public int FestivalEndTime => HeadlessEventCoordinator.FestivalEndTime;

        public bool ForceEndEvent()
        {
            if (!_access.Has(PluginPermissions.World))
                return false;

            return HeadlessEventCoordinator.ForceEndCurrentEvent(out _);
        }

        private static string FormatPermission(FarmerTeam.RemoteBuildingPermissions mode) => mode switch
        {
            FarmerTeam.RemoteBuildingPermissions.On => "On",
            FarmerTeam.RemoteBuildingPermissions.OwnedBuildings => "OwnedBuildings",
            _ => "Off"
        };

        /// <summary>Finds an online farmhand first, then a saved slot (so offline players work too).</summary>
        private static Farmer? FindFarmer(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                if (farmer != null && string.Equals(farmer.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return farmer;
            }

            if (long.TryParse(name.Trim(), out long id))
                return Game1.getOnlineFarmers().FirstOrDefault(f => f.UniqueMultiplayerID == id);

            foreach (var reference in Game1.netWorldState.Value.farmhandData.FieldDict.Values)
            {
                Farmer? candidate = reference.Value;
                if (candidate != null && string.Equals(candidate.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }

            return null;
        }
    }
}
