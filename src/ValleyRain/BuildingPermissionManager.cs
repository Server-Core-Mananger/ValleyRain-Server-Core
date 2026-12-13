#pragma warning disable SYSLIB0050

using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.TokenizableStrings;

namespace ValleyRain
{
    /// <summary>
    /// Owns <see cref="FarmerTeam.farmhandsCanMoveBuildings"/> on the dedicated host, keeps the
    /// in-game chat cheat flag off, and provides authoritative demolition for the operator console
    /// (<c>demolish</c>) because vanilla only demolishes from a client-side menu.
    /// </summary>
    internal static class BuildingPermissionManager
    {
        public static bool TryParsePermission(string? raw, out FarmerTeam.RemoteBuildingPermissions mode)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "on":
                case "all":
                case "true":
                case "2":
                    mode = FarmerTeam.RemoteBuildingPermissions.On;
                    return true;

                case "owned":
                case "ownedbuildings":
                case "own":
                case "1":
                    mode = FarmerTeam.RemoteBuildingPermissions.OwnedBuildings;
                    return true;

                case "off":
                case "none":
                case "false":
                case "0":
                    mode = FarmerTeam.RemoteBuildingPermissions.Off;
                    return true;

                default:
                    mode = FarmerTeam.RemoteBuildingPermissions.On;
                    return false;
            }
        }

        public static string FormatPermission(FarmerTeam.RemoteBuildingPermissions mode) => mode switch
        {
            FarmerTeam.RemoteBuildingPermissions.On => "On（所有农工都可移动建筑）",
            FarmerTeam.RemoteBuildingPermissions.OwnedBuildings => "OwnedBuildings（仅自己的建筑）",
            _ => "Off（禁止移动建筑）"
        };

        /// <summary>Applies <c>World.BuildingPermission</c> once the world and host team exist.</summary>
        public static void ApplyConfiguredPermission()
        {
            if (Game1.player?.team == null)
                return;

            if (!TryParsePermission(ServerConfig.Current.World.BuildingPermission, out FarmerTeam.RemoteBuildingPermissions mode))
                mode = FarmerTeam.RemoteBuildingPermissions.On;

            Game1.player.team.farmhandsCanMoveBuildings.Value = mode;
            // Developer/cheat commands in the client chat box stay disabled for farmhands.
            GameInternals.SetAllowChatCheats(Game1.player.team, false);
        }

        public static void SetPermission(FarmerTeam.RemoteBuildingPermissions mode)
        {
            if (Game1.player?.team == null)
                return;

            Game1.player.team.farmhandsCanMoveBuildings.Value = mode;
            ServerConfig.Current.World.BuildingPermission = mode switch
            {
                FarmerTeam.RemoteBuildingPermissions.On => "On",
                FarmerTeam.RemoteBuildingPermissions.OwnedBuildings => "OwnedBuildings",
                _ => "Off"
            };
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
        }

        public static bool TryDemolishBuildingAuthoritatively(
            GameLocation location,
            Building building,
            bool allowCustomizedCabin,
            out string demolishedSummary,
            out string? errorReason)
        {
            demolishedSummary = DescribeBuilding(building);
            errorReason = null;

            if (Game1.player.team.demolishLock.IsLocked())
            {
                errorReason = "另一个拆除操作正在进行。";
                return false;
            }

            if (!IsSafeToDemolish(location, building, allowCustomizedCabin, out errorReason))
                return false;

            try
            {
                building.BeforeDemolish();
                if (!location.destroyStructure(building))
                {
                    errorReason = "无法从地图上移除该建筑。";
                    return false;
                }

                Game1.netWorldState.Value.UpdateUnderConstruction();
                WorldManager.EnsureUnclaimedSlotsForEmptyCabins();
                Game1.netWorldState.Value.UpdateFromGame1();
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return true;
            }
            catch (Exception ex)
            {
                errorReason = ex.Message;
                return false;
            }
        }

        public static bool TrySelectBuilding(
            GameLocation location,
            string selector,
            out Building? match,
            out string error)
        {
            match = null;
            error = "";
            var list = location.buildings.ToList();
            if (list.Count == 0)
            {
                error = $"'{location.NameOrUniqueName}' 上没有任何建筑。";
                return false;
            }

            string clean = selector.Trim().TrimStart('#');

            // 1. 1-based index (#1, 1, 2...)
            if (int.TryParse(clean, out int index))
            {
                if (index < 1 || index > list.Count)
                {
                    error = $"建筑序号超出范围（1..{list.Count}），可用 demolish list 查看。";
                    return false;
                }
                match = list[index - 1];
                return true;
            }

            // 2. Tile coordinate "x,y"
            int comma = clean.IndexOf(',');
            if (comma > 0 &&
                int.TryParse(clean[..comma].Trim(), out int tileX) &&
                int.TryParse(clean[(comma + 1)..].Trim(), out int tileY))
            {
                match = location.getBuildingAt(new Vector2(tileX, tileY))
                    ?? list.FirstOrDefault(b => b.tileX.Value == tileX && b.tileY.Value == tileY);
                if (match == null)
                {
                    error = $"坐标 ({tileX},{tileY}) 上没有建筑。";
                    return false;
                }
                return true;
            }

            // 3. Building type / localized display name (only if unambiguous)
            var nameHits = list.Where(b =>
                string.Equals(b.buildingType.Value, clean, StringComparison.OrdinalIgnoreCase) ||
                GetBuildingDisplayName(b).Contains(clean, StringComparison.OrdinalIgnoreCase)).ToList();

            if (nameHits.Count == 1)
            {
                match = nameHits[0];
                return true;
            }

            error = nameHits.Count > 1
                ? $"有 {nameHits.Count} 个建筑匹配 '{clean}'，请改用 #序号 或 x,y。"
                : $"没有建筑匹配 '{clean}'（可用 demolish list 查看）。";
            return false;
        }

        public static string DescribeBuilding(Building building) =>
            $"{GetBuildingDisplayName(building)} [{building.buildingType.Value}] @({building.tileX.Value},{building.tileY.Value})";

        public static string GetBuildingDisplayName(Building building)
        {
            try
            {
                string? rawName = building.GetData()?.Name;
                if (!string.IsNullOrWhiteSpace(rawName))
                {
                    string parsed = TokenParser.ParseText(rawName);
                    if (!string.IsNullOrWhiteSpace(parsed))
                        return parsed;
                }
            }
            catch { }
            return building.buildingType.Value ?? "Building";
        }

        private static bool IsSafeToDemolish(
            GameLocation location,
            Building building,
            bool allowCustomizedCabin,
            out string? reason)
        {
            reason = null;
            string type = building.buildingType.Value ?? "";

            if ((type.Equals("Farmhouse", StringComparison.OrdinalIgnoreCase) && building.HasIndoorsName("FarmHouse")) ||
                building.GetIndoors()?.NameOrUniqueName == "FarmHouse")
            {
                reason = "主农舍不能拆除。";
                return false;
            }

            if (type.Equals("Greenhouse", StringComparison.OrdinalIgnoreCase) || building is GreenhouseBuilding)
            {
                reason = "温室不能拆除。";
                return false;
            }

            if (building is ShippingBin && location.buildings.Count(b => b is ShippingBin) <= 1)
            {
                reason = "不能拆除农场最后一个出货箱。";
                return false;
            }

            if (building is PetBowl && location.buildings.Count(b => b is PetBowl) <= 1)
            {
                reason = "不能拆除农场最后一个宠物碗。";
                return false;
            }

            GameLocation? interior = building.GetIndoors();
            if (interior != null && interior.farmers.Any())
            {
                reason = "有玩家正在该建筑内。";
                return false;
            }

            if (interior is AnimalHouse animalHouse && animalHouse.animalsThatLiveHere.Count > 0)
            {
                reason = $"该建筑内还有 {animalHouse.animalsThatLiveHere.Count} 只动物。";
                return false;
            }

            if (interior is Cabin cabin)
            {
                if (cabin.owner != null && Game1.otherFarmers.ContainsKey(cabin.OwnerId))
                {
                    reason = $"小屋主人 '{cabin.owner.Name}' 在线，不能拆除。";
                    return false;
                }

                if (!allowCustomizedCabin && cabin.HasOwner && cabin.owner != null && cabin.owner.isCustomized.Value)
                {
                    reason = $"小屋属于已定制的角色 '{cabin.owner.Name}'，如确认拆除请加 --force。";
                    return false;
                }
            }

            return true;
        }
    }
}
