#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Mods;

namespace ValleyRain
{
    /// <summary>
    /// SMAPI-style <c>modData</c> access for players, locations, map objects, buildings and
    /// inventory items. Values are saved by the game and survive reloads.
    /// </summary>
    public interface IModDataService
    {
        string? Get(IPlayer player, string key);
        bool Set(IPlayer player, string key, string? value);
        bool Remove(IPlayer player, string key);
        IReadOnlyDictionary<string, string> All(IPlayer player);

        string? Get(ILocation location, string key);
        bool Set(ILocation location, string key, string? value);
        bool Remove(ILocation location, string key);
        IReadOnlyDictionary<string, string> All(ILocation location);

        string? GetObject(ILocation location, int tileX, int tileY, string key);
        bool SetObject(ILocation location, int tileX, int tileY, string key, string? value);
        bool RemoveObject(ILocation location, int tileX, int tileY, string key);
        IReadOnlyDictionary<string, string> AllObject(ILocation location, int tileX, int tileY);

        string? GetBuilding(ILocation location, int tileX, int tileY, string key);
        bool SetBuilding(ILocation location, int tileX, int tileY, string key, string? value);
        bool RemoveBuilding(ILocation location, int tileX, int tileY, string key);
        IReadOnlyDictionary<string, string> AllBuilding(ILocation location, int tileX, int tileY);

        string? GetItem(IPlayer player, int slot, string key);
        bool SetItem(IPlayer player, int slot, string key, string? value);
        bool RemoveItem(IPlayer player, int slot, string key);
        IReadOnlyDictionary<string, string> AllItem(IPlayer player, int slot);
    }

    internal sealed class PluginModDataService : IModDataService
    {
        private readonly PluginAccess _access;

        public PluginModDataService(PluginAccess access)
        {
            _access = access;
        }

        // ---------------------------------------------------------------- players

        public string? Get(IPlayer player, string key) =>
            Read(PlayerData(player), key);

        public bool Set(IPlayer player, string key, string? value) =>
            Write(PlayerData(player), key, value, PluginPermissions.Players);

        public bool Remove(IPlayer player, string key) =>
            Write(PlayerData(player), key, null, PluginPermissions.Players);

        public IReadOnlyDictionary<string, string> All(IPlayer player) =>
            Snapshot(PlayerData(player));

        // ---------------------------------------------------------------- locations

        public string? Get(ILocation location, string key) =>
            Read(LocationData(location), key);

        public bool Set(ILocation location, string key, string? value) =>
            Write(LocationData(location), key, value, PluginPermissions.World);

        public bool Remove(ILocation location, string key) =>
            Write(LocationData(location), key, null, PluginPermissions.World);

        public IReadOnlyDictionary<string, string> All(ILocation location) =>
            Snapshot(LocationData(location));

        // ---------------------------------------------------------------- map objects

        public string? GetObject(ILocation location, int tileX, int tileY, string key) =>
            Read(ObjectData(location, tileX, tileY), key);

        public bool SetObject(ILocation location, int tileX, int tileY, string key, string? value) =>
            Write(ObjectData(location, tileX, tileY), key, value, PluginPermissions.World);

        public bool RemoveObject(ILocation location, int tileX, int tileY, string key) =>
            Write(ObjectData(location, tileX, tileY), key, null, PluginPermissions.World);

        public IReadOnlyDictionary<string, string> AllObject(ILocation location, int tileX, int tileY) =>
            Snapshot(ObjectData(location, tileX, tileY));

        // ---------------------------------------------------------------- buildings

        public string? GetBuilding(ILocation location, int tileX, int tileY, string key) =>
            Read(BuildingData(location, tileX, tileY), key);

        public bool SetBuilding(ILocation location, int tileX, int tileY, string key, string? value) =>
            Write(BuildingData(location, tileX, tileY), key, value, PluginPermissions.World);

        public bool RemoveBuilding(ILocation location, int tileX, int tileY, string key) =>
            Write(BuildingData(location, tileX, tileY), key, null, PluginPermissions.World);

        public IReadOnlyDictionary<string, string> AllBuilding(ILocation location, int tileX, int tileY) =>
            Snapshot(BuildingData(location, tileX, tileY));

        // ---------------------------------------------------------------- inventory items

        public string? GetItem(IPlayer player, int slot, string key) =>
            Read(ItemData(player, slot), key);

        public bool SetItem(IPlayer player, int slot, string key, string? value) =>
            Write(ItemData(player, slot), key, value, PluginPermissions.Players);

        public bool RemoveItem(IPlayer player, int slot, string key) =>
            Write(ItemData(player, slot), key, null, PluginPermissions.Players);

        public IReadOnlyDictionary<string, string> AllItem(IPlayer player, int slot) =>
            Snapshot(ItemData(player, slot));

        // ---------------------------------------------------------------- resolution

        private static ModDataDictionary? PlayerData(IPlayer? player)
        {
            Farmer? farmer = player == null ? null : PluginPlayers.Resolve(player.Id);
            return farmer?.modData;
        }

        private static ModDataDictionary? LocationData(ILocation? location)
        {
            GameLocation? resolved = ResolveLocation(location);
            return resolved?.modData;
        }

        private static ModDataDictionary? ObjectData(ILocation? location, int tileX, int tileY)
        {
            GameLocation? resolved = ResolveLocation(location);
            if (resolved == null)
                return null;
            return resolved.objects.TryGetValue(new Vector2(tileX, tileY), out StardewValley.Object? obj)
                ? obj?.modData
                : null;
        }

        private static ModDataDictionary? BuildingData(ILocation? location, int tileX, int tileY)
        {
            GameLocation? resolved = ResolveLocation(location);
            if (resolved == null)
                return null;
            return resolved.buildings
                .FirstOrDefault(building => building != null &&
                                            building.tileX.Value == tileX &&
                                            building.tileY.Value == tileY)
                ?.modData;
        }

        private static ModDataDictionary? ItemData(IPlayer? player, int slot)
        {
            Farmer? farmer = player == null ? null : PluginPlayers.Resolve(player.Id);
            if (farmer?.Items == null || slot < 0 || slot >= farmer.Items.Count)
                return null;
            return farmer.Items[slot]?.modData;
        }

        private static GameLocation? ResolveLocation(ILocation? location)
        {
            if (location is PluginLocation pluginLocation)
                return pluginLocation.Location;
            return string.IsNullOrWhiteSpace(location?.Name)
                ? null
                : Game1.getLocationFromName(location!.Name);
        }

        // ---------------------------------------------------------------- helpers

        private static string? Read(ModDataDictionary? data, string key)
        {
            if (data == null || string.IsNullOrWhiteSpace(key))
                return null;
            return data.TryGetValue(key, out string? value) ? value : null;
        }

        private bool Write(ModDataDictionary? data, string key, string? value, string permission)
        {
            if (!_access.Has(permission))
            {
                Log.Warn("Plugins", _access.Denied(permission));
                return false;
            }
            if (data == null || string.IsNullOrWhiteSpace(key))
                return false;

            try
            {
                if (value == null)
                    data.Remove(key);
                else
                    data[key] = value;
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"写入 modData '{key}' 失败：{ex.Message}");
                return false;
            }
        }

        private static IReadOnlyDictionary<string, string> Snapshot(ModDataDictionary? data)
        {
            if (data == null)
                return new Dictionary<string, string>();
            var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in data.Pairs)
                copy[pair.Key] = pair.Value;
            return copy;
        }
    }
}
