#pragma warning disable SYSLIB0050

using System;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Inventories;

namespace ValleyRain
{
    /// <summary>
    /// Game-state operations shared by <see cref="PluginGameApi"/>, <see cref="PluginPlayer"/>
    /// and the world API. Keeping them here means the permission checks live in one place and
    /// every entry point behaves identically.
    /// </summary>
    internal static class PluginGameActions
    {
        public static string? Message(long playerId, string text)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            ServerChat.SendTo(playerId, text);
            return null;
        }

        public static string? Kick(long playerId)
        {
            if (Program.ActiveServer == null)
                return "服务器尚未启动。";
            Program.ActiveServer.kick(playerId);
            return null;
        }

        public static string? GiveItem(Farmer farmer, string itemId, int count, int quality = 0)
        {
            if (count < 1 || count > 999)
                return "数量需在 1-999 之间。";
            if (quality < 0 || quality > 4)
                return "品质需在 0-4 之间。";

            string qualifiedId = NormalizeItemId(itemId);
            Item? item = ItemRegistry.Create(qualifiedId, count, quality, true);
            if (item == null)
                return $"未知物品 ID：{itemId}。";

            // Remote farmhand inventories are owned by their clients: writing to the server-side
            // copy never reaches the vanilla client (the client would overwrite it on the next
            // delta). Dropping the item is a location change, which vanilla clients do receive
            // and pick up through the normal debris magnet.
            if (Game1.player != null && farmer.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID)
            {
                Game1.createItemDebris(item, farmer.Position, -1, farmer.currentLocation);
                return null;
            }

            Item? leftover = farmer.addItemToInventory(item);
            if (leftover != null && leftover.Stack > 0)
            {
                Game1.createItemDebris(leftover, farmer.Position, -1, farmer.currentLocation);
                return $"{farmer.Name} 背包已满，多余的 {leftover.DisplayName} 掉在脚下。";
            }
            return null;
        }

        public static int CountItem(Farmer farmer, string itemId)
        {
            if (farmer.Items == null)
                return 0;
            string qualifiedId = NormalizeItemId(itemId);
            try
            {
                return farmer.Items.CountId(qualifiedId);
            }
            catch
            {
                return 0;
            }
        }

        public static int RemoveItem(Farmer farmer, string itemId, int count)
        {
            if (farmer.Items == null || count < 1)
                return 0;

            string qualifiedId = NormalizeItemId(itemId);
            try
            {
                return farmer.Items.ReduceId(qualifiedId, count);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not remove {qualifiedId} from {farmer.Name}: {ex.Message}");
                return 0;
            }
        }

        public static string? Teleport(Farmer farmer, float tileX, float tileY)
        {
            if (tileX < 0 || tileY < 0 || tileX > 1000 || tileY > 1000)
                return "坐标超出范围。";

            string from = farmer.currentLocation?.NameOrUniqueName ?? "";
            farmer.Position = new Vector2(tileX * 64f, tileY * 64f);
            farmer.Halt();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);

            // 客户端对自己的农夫是权威的：只改服务端坐标，下一条位置包就会把它覆盖回去
            // （“未登录冻结”就是这么失效的）。补发原版 WarpFarmer，让客户端自己移动回去。
            //
            // 注意不能直接用 farmer.currentLocation：服务端偶尔会把这个角色的 location
            // 记成小屋/别的地图，而坐标还在农场上，客户端收到“传送到小屋里 (52,16)”这种
            // 非法格子会直接忽略，表现就是“有提示但不冻结”。这里挑真正包含该格子的地图。
            GameLocation? target = farmer.currentLocation;
            if (target == null || !target.isTileOnMap(new Vector2(tileX, tileY)))
            {
                foreach (GameLocation candidate in Game1.locations)
                {
                    if (candidate.farmers.Contains(farmer) && candidate.isTileOnMap(new Vector2(tileX, tileY)))
                    {
                        target = candidate;
                        break;
                    }
                }
            }

            SendWarp(farmer, target?.NameOrUniqueName, tileX, tileY);
            ServerEvents.RaisePlayerWarped(new PlayerWarpedEventArgs
            {
                PlayerName = farmer.Name,
                PlayerId = farmer.UniqueMultiplayerID,
                FromLocation = from,
                ToLocation = target?.NameOrUniqueName ?? "",
                TileX = (int)tileX,
                TileY = (int)tileY
            });
            return null;
        }

        public static string? TeleportTo(Farmer farmer, string locationName, float tileX, float tileY)
        {
            if (string.IsNullOrWhiteSpace(locationName))
                return "需要目标地点名。";
            if (tileX < 0 || tileY < 0 || tileX > 1000 || tileY > 1000)
                return "坐标超出范围。";

            GameLocation? target = Game1.getLocationFromName(locationName);
            if (target == null)
                return $"找不到地点 '{locationName}'。";

            var tile = new Vector2(tileX, tileY);
            if (!target.isTileOnMap(tile))
                return $"坐标 ({tileX},{tileY}) 不在地点 '{locationName}' 的地图范围内。";

            string from = farmer.currentLocation?.NameOrUniqueName ?? "";
            farmer.currentLocation = target;
            farmer.Position = tile * 64f;
            farmer.Halt();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            SendWarp(farmer, target.NameOrUniqueName, tileX, tileY);
            ServerEvents.RaisePlayerWarped(new PlayerWarpedEventArgs
            {
                PlayerName = farmer.Name,
                PlayerId = farmer.UniqueMultiplayerID,
                FromLocation = from,
                ToLocation = target.NameOrUniqueName,
                TileX = (int)tileX,
                TileY = (int)tileY
            });
            return null;
        }

        private static void SendWarp(Farmer farmer, string? location, float tileX, float tileY)
        {
            if (string.IsNullOrEmpty(location))
                return;

            try
            {
                // 以主机身份发出：原版服务端发 WarpFarmer 用的就是主机 farmer 作为来源。
                var warp = new StardewValley.Network.OutgoingMessage(MessageIds.WarpFarmer, Game1.player,
                    (short)tileX, (short)tileY, location, (byte)0);
                Game1.server.sendMessage(farmer.UniqueMultiplayerID, warp);
                Log.Debug("Net", $"Warped farmer {farmer.Name} ({farmer.UniqueMultiplayerID}) to {location} ({tileX},{tileY}).");
            }
            catch (Exception ex)
            {
                Log.Warn("Net", $"Could not send WarpFarmer to {farmer.Name}: {ex.Message}");
            }
        }

        public static string NormalizeItemId(string raw)
        {
            raw = (raw ?? "").Trim();
            return raw.Length == 0 || raw[0] == '(' ? raw : "(O)" + raw;
        }

        public static string Describe(Item item) =>
            $"{item.QualifiedItemId} x{item.Stack} ({item.DisplayName})";
    }
}
