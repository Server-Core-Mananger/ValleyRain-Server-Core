#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.TerrainFeatures;

namespace ValleyRain
{
    /// <summary>One map/location exposed to plugins.</summary>
    public interface ILocation
    {
        string Name { get; }
        string DisplayName { get; }
        bool IsOutdoors { get; }
        bool IsFarm { get; }
        bool IsGreenhouse { get; }

        int FarmerCount { get; }
        int ObjectCount { get; }
        int AnimalCount { get; }
        int BuildingCount { get; }

        /// <summary>Number of loose debris chunks (chopped wood, stones, dropped items...).</summary>
        int DebrisCount { get; }

        IReadOnlyList<string> Farmers { get; }
        IReadOnlyList<string> Characters { get; }
        IReadOnlyList<string> Animals { get; }
        IReadOnlyList<string> Buildings { get; }
        IReadOnlyList<string> Warps { get; }

        string Weather { get; }
        bool IsRaining { get; }
        bool IsSnowing { get; }

        string? GetObjectAt(int tileX, int tileY);
        bool HasObjectAt(int tileX, int tileY);

        /// <summary>Places an item as a map object. Returns null on success.</summary>
        string? PlaceObject(string itemId, int tileX, int tileY, int count = 1, int quality = 0);

        bool RemoveObject(int tileX, int tileY);

        /// <summary>Removes every object of an item id in this location; returns how many were removed.</summary>
        int RemoveObjects(string itemId);
    }

    /// <summary>World, time and weather operations for plugins.</summary>
    public interface IWorldService
    {
        IReadOnlyList<string> LocationNames { get; }
        int LocationCount { get; }

        /// <summary>Live handles to every loaded location, in game order.</summary>
        IReadOnlyList<ILocation> Locations { get; }

        bool Exists(string locationName);
        ILocation? Get(string locationName);
        ILocation Farm { get; }

        /// <summary>Number of loose debris chunks in a location.</summary>
        int DebrisCount(string locationName);

        /// <summary>One-line descriptions of every debris chunk in a location.</summary>
        IReadOnlyList<string> Debris(string locationName);

        /// <summary>Removes every debris chunk in a location; returns the number removed. Requires <c>world</c>.</summary>
        int ClearDebris(string locationName);

        /// <summary>Every placed object/machine/furniture in a location.</summary>
        IReadOnlyList<ObjectInfo> Objects(string locationName);
        ObjectInfo? GetObject(string locationName, int tileX, int tileY);

        /// <summary>Every terrain feature (tilled soil, trees, weeds, stones, ...) in a location.</summary>
        IReadOnlyList<TerrainInfo> Terrain(string locationName);
        TerrainInfo? GetTerrain(string locationName, int tileX, int tileY);

        /// <summary>Warps a player to a location tile. Returns null on success.</summary>
        string? Warp(string player, string locationName, int tileX, int tileY);

        /// <summary>Drops an item on the ground. Returns null on success.</summary>
        string? DropItem(string locationName, int tileX, int tileY, string itemId, int count = 1, int quality = 0);

        void Resync();
        bool Save();
        bool Backup();

        int TimeOfDay { get; set; }
        int Year { get; }
        string Season { get; set; }
        int DayOfMonth { get; set; }
        bool IsTimePaused { get; set; }
        bool IsFestivalDay { get; }
        string? FestivalName { get; }

        /// <summary>Sets season + day (+ optional time, 600-2500). Returns null on success.</summary>
        string? SetDate(string season, int dayOfMonth, int timeOfDay = 600);

        string Weather { get; set; }
        string WeatherForTomorrow { get; set; }
        bool IsRaining { get; }
        bool IsSnowing { get; }
        bool IsLightning { get; }
        bool IsDebrisWeather { get; }

        IReadOnlyList<string> NpcNames { get; }
        string? GetNpcLocation(string npcName);

        /// <summary>Read-only schedule entries as <c>HHMM: Location (x,y)</c>.</summary>
        IReadOnlyList<string> GetNpcSchedule(string npcName);
    }

    /// <summary>One placed map object.</summary>
    public sealed class ObjectInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string ItemId { get; init; } = "";
        public string QualifiedId { get; init; } = "";
        public string Name { get; init; } = "";
        public int Stack { get; init; }
        public int Quality { get; init; }
        public bool BigCraftable { get; init; }
        public int MinutesUntilReady { get; init; }
        public bool Ready { get; init; }
    }

    /// <summary>One terrain feature such as tilled soil, tree, weed or stone.</summary>
    public sealed class TerrainInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string Type { get; init; } = "";
        public string Detail { get; init; } = "";
        public bool Ready { get; init; }
        public bool Watered { get; init; }
    }

    /// <summary>Item metadata and spawning.</summary>
    public interface IItemInfo
    {
        string Id { get; }
        string QualifiedId { get; }
        string Name { get; }
        string Description { get; }
        int Category { get; }
        string CategoryName { get; }
        int MaxStack { get; }
        int Price { get; }
        bool IsPlaceable { get; }
    }

    public interface IItemService
    {
        bool Exists(string itemId);

        /// <summary>Creates a throw-away instance to read name/category/stack limits.</summary>
        IItemInfo? Describe(string itemId);

        /// <summary>
        /// Searches every registered item type (objects, big craftables, weapons, tools,
        /// hats, shirts, pants, boots, furniture...) by id or display name.
        /// </summary>
        IReadOnlyList<IItemInfo> Search(string? query, int limit = 50);
    }

    internal sealed class PluginItemInfo : IItemInfo
    {
        public string Id { get; init; } = "";
        public string QualifiedId { get; init; } = "";
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public int Category { get; init; }
        public string CategoryName { get; init; } = "";
        public int MaxStack { get; init; }
        public int Price { get; init; }
        public bool IsPlaceable { get; init; }
    }

    internal sealed class PluginItemService : IItemService
    {
        private static readonly string[] TypeIdentifiers =
        {
            "(O)", "(BC)", "(W)", "(T)", "(H)", "(S)", "(P)", "(B)", "(F)", "(TR)", "(FL)", "(WP)", "(M)"
        };

        private static readonly object CacheSync = new();
        private static string[]? _allIds;

        public bool Exists(string itemId)
        {
            try
            {
                string qualified = ItemRegistry.QualifyItemId((itemId ?? "").Trim());
                return qualified.Length > 0 && ItemRegistry.Exists(qualified);
            }
            catch
            {
                return false;
            }
        }

        public IItemInfo? Describe(string itemId)
        {
            try
            {
                string qualified = ItemRegistry.QualifyItemId((itemId ?? "").Trim());
                if (qualified.Length == 0 || !ItemRegistry.Exists(qualified))
                    return null;

                var data = ItemRegistry.GetData(qualified);
                if (data == null)
                    return null;

                int maxStack = 999;
                int price = 0;
                string categoryName = "";
                try
                {
                    Item? sample = ItemRegistry.Create(qualified, 1, 0, true);
                    if (sample != null)
                    {
                        maxStack = sample.maximumStackSize();
                        price = sample.salePrice(false);
                        categoryName = sample.getCategoryName();
                    }
                }
                catch
                {
                    // Metadata is still usable when a headless instance cannot build the item.
                }

                return new PluginItemInfo
                {
                    Id = data.ItemId,
                    QualifiedId = data.QualifiedItemId,
                    Name = data.DisplayName ?? "",
                    Description = data.Description ?? "",
                    Category = data.Category,
                    CategoryName = categoryName,
                    MaxStack = maxStack,
                    Price = price,
                    IsPlaceable = data.ItemType?.Identifier == "(O)" || data.ItemType?.Identifier == "(BC)"
                };
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not describe item '{itemId}': {ex.Message}");
                return null;
            }
        }

        public IReadOnlyList<IItemInfo> Search(string? query, int limit = 50)
        {
            string needle = (query ?? "").Trim();
            int max = Math.Clamp(limit, 1, 200);
            var results = new List<IItemInfo>();

            foreach (string qualified in AllIds())
            {
                try
                {
                    if (!ItemRegistry.Exists(qualified))
                        continue;

                    var data = ItemRegistry.GetData(qualified);
                    if (data == null)
                        continue;
                    if (needle.Length > 0 &&
                        !data.QualifiedItemId.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                        !data.ItemId.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                        !(data.DisplayName ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    int maxStack = 999;
                    int price = 0;
                    string categoryName = "";
                    try
                    {
                        Item sample = ItemRegistry.Create(data.QualifiedItemId, 1, 0, false);
                        maxStack = sample.maximumStackSize();
                        price = sample.salePrice(false);
                        categoryName = sample.getCategoryName();
                    }
                    catch
                    {
                        // Some item types cannot be instantiated in every context.
                    }

                    results.Add(new PluginItemInfo
                    {
                        Id = data.ItemId,
                        QualifiedId = data.QualifiedItemId,
                        Name = data.DisplayName ?? "",
                        Description = data.Description ?? "",
                        Category = data.Category,
                        CategoryName = categoryName,
                        MaxStack = maxStack,
                        Price = price,
                        IsPlaceable = data.ItemType?.Identifier == "(O)" || data.ItemType?.Identifier == "(BC)"
                    });
                }
                catch
                {
                    // Skip individual malformed entries instead of failing the whole search.
                }

                if (results.Count >= max)
                    break;
            }

            return results
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static IReadOnlyList<string> AllIds()
        {
            lock (CacheSync)
            {
                if (_allIds != null)
                    return _allIds;

                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string identifier in TypeIdentifiers)
                {
                    try
                    {
                        var definition = ItemRegistry.GetTypeDefinition(identifier);
                        if (definition == null)
                            continue;
                        foreach (string raw in definition.GetAllIds())
                        {
                            if (string.IsNullOrWhiteSpace(raw))
                                continue;
                            ids.Add(raw.StartsWith("(", StringComparison.Ordinal) ? raw : identifier + raw);
                        }
                    }
                    catch
                    {
                        // Some item types are unavailable before content finishes loading.
                    }
                }
                _allIds = ids.ToArray();
                return _allIds;
            }
        }
    }

    internal sealed class PluginWorldService : IWorldService
    {
        private readonly PluginAccess _access;

        public PluginWorldService(PluginAccess access)
        {
            _access = access;
        }

        public IReadOnlyList<string> LocationNames =>
            Game1.locations.Where(location => location != null)
                .Select(location => location.NameOrUniqueName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        public int LocationCount => Game1.locations.Count;

        public IReadOnlyList<ILocation> Locations =>
            Game1.locations.Where(location => location != null)
                .Select(location => (ILocation)new PluginLocation(location, _access))
                .ToArray();

        public bool Exists(string locationName) => Get(locationName) != null;

        public int DebrisCount(string locationName) =>
            Game1.getLocationFromName(locationName)?.debris.Count ?? 0;

        public IReadOnlyList<string> Debris(string locationName)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null || location.debris.Count == 0)
                return Array.Empty<string>();

            var entries = new List<string>();
            foreach (Debris debris in location.debris)
            {
                if (debris == null)
                    continue;
                entries.Add($"{debris.debrisType.Value}/{debris.itemId.Value} x{Math.Max(1, debris.Chunks.Count)}");
            }
            return entries;
        }

        public int ClearDebris(string locationName)
        {
            if (!_access.Has(PluginPermissions.World))
                return 0;

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return 0;

            int removed = location.debris.Count;
            location.debris.Clear();
            if (removed > 0)
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return removed;
        }

        public IReadOnlyList<ObjectInfo> Objects(string locationName)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return Array.Empty<ObjectInfo>();

            var objects = new List<ObjectInfo>();
            foreach (KeyValuePair<Vector2, StardewValley.Object> pair in location.objects.Pairs)
            {
                if (pair.Value != null)
                    objects.Add(DescribeObject(location, pair.Key, pair.Value));
            }
            return objects
                .OrderBy(item => item.TileY)
                .ThenBy(item => item.TileX)
                .ToArray();
        }

        public ObjectInfo? GetObject(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return null;
            return location.objects.TryGetValue(new Vector2(tileX, tileY), out StardewValley.Object? obj) && obj != null
                ? DescribeObject(location, new Vector2(tileX, tileY), obj)
                : null;
        }

        public IReadOnlyList<TerrainInfo> Terrain(string locationName)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return Array.Empty<TerrainInfo>();

            var features = new List<TerrainInfo>();
            foreach (KeyValuePair<Vector2, TerrainFeature> pair in location.terrainFeatures.Pairs)
            {
                if (pair.Value != null)
                    features.Add(DescribeTerrain(location, pair.Key, pair.Value));
            }
            return features
                .OrderBy(item => item.TileY)
                .ThenBy(item => item.TileX)
                .ToArray();
        }

        public TerrainInfo? GetTerrain(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return null;
            return location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY)) is { } feature
                ? DescribeTerrain(location, new Vector2(tileX, tileY), feature)
                : null;
        }

        private static ObjectInfo DescribeObject(GameLocation location, Vector2 tile, StardewValley.Object obj) => new()
        {
            Location = location.NameOrUniqueName,
            TileX = (int)tile.X,
            TileY = (int)tile.Y,
            ItemId = obj.ItemId,
            QualifiedId = obj.QualifiedItemId,
            Name = obj.DisplayName,
            Stack = obj.Stack,
            Quality = obj.Quality,
            BigCraftable = obj.bigCraftable.Value,
            MinutesUntilReady = obj.minutesUntilReady.Value,
            Ready = obj.readyForHarvest.Value
        };

        private static TerrainInfo DescribeTerrain(GameLocation location, Vector2 tile, TerrainFeature feature)
        {
            TerrainInfo Base(string type, string detail = "", bool ready = false, bool watered = false) => new()
            {
                Location = location.NameOrUniqueName,
                TileX = (int)tile.X,
                TileY = (int)tile.Y,
                Type = type,
                Detail = detail,
                Ready = ready,
                Watered = watered
            };

            return feature switch
            {
                HoeDirt dirt => Base(
                    "HoeDirt",
                    dirt.crop == null ? "" : dirt.crop.indexOfHarvest.Value ?? "",
                    dirt.readyForHarvest(),
                    dirt.state.Value == HoeDirt.watered),
                FruitTree fruitTree => Base(
                    "FruitTree",
                    fruitTree.GetDisplayName() ?? "",
                    fruitTree.fruit.Count > 0),
                Tree tree => Base(
                    "Tree",
                    tree.treeType.Value ?? "",
                    tree.growthStage.Value >= 5),
                Grass grass => Base(
                    "Grass",
                    grass.numberOfWeeds.Value.ToString(),
                    false),
                _ => Base(feature.GetType().Name)
            };
        }

        public ILocation? Get(string locationName)
        {
            if (string.IsNullOrWhiteSpace(locationName))
                return null;
            GameLocation? location = Game1.getLocationFromName(locationName);
            return location == null ? null : new PluginLocation(location, _access);
        }

        public ILocation Farm => new PluginLocation(Game1.getFarm(), _access);

        public string? Warp(string player, string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            IPlayer? target = new PluginPlayerService(_access).Find(player);
            return target == null
                ? $"找不到在线玩家 '{player}'。"
                : target.TeleportTo(locationName, tileX, tileY);
        }

        public string? DropItem(string locationName, int tileX, int tileY, string itemId, int count = 1, int quality = 0)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (count < 1 || count > 999)
                return "数量需在 1-999 之间。";

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            Item? item = ItemRegistry.Create(qualified, count, quality, true);
            if (item == null)
                return $"未知物品 ID：{itemId}。";

            Game1.createItemDebris(item, new Vector2(tileX * 64f, tileY * 64f), -1, location);
            return null;
        }

        public void Resync() => Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");

        public bool Save()
        {
            if (!_access.Has(PluginPermissions.World))
                return false;
            return SaveManager.WriteWorldSave();
        }

        public bool Backup()
        {
            if (!_access.Has(PluginPermissions.World))
                return false;
            return BackupManager.BackupNow("插件");
        }

        public int TimeOfDay
        {
            get => Game1.timeOfDay;
            set
            {
                if (!_access.Has(PluginPermissions.World))
                    return;
                Game1.timeOfDay = Math.Clamp(value, 600, 2600);
                Game1.netWorldState.Value.UpdateFromGame1();
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public int Year => Game1.year;

        public string Season
        {
            get => Game1.currentSeason;
            set => SetDate(value, Game1.dayOfMonth, Game1.timeOfDay);
        }

        public int DayOfMonth
        {
            get => Game1.dayOfMonth;
            set => SetDate(Game1.currentSeason, value, Game1.timeOfDay);
        }

        public bool IsTimePaused
        {
            get => Game1.netWorldState.Value.IsTimePaused;
            set
            {
                if (!_access.Has(PluginPermissions.World))
                    return;
                Game1.netWorldState.Value.IsTimePaused = value;
                Game1.netWorldState.Value.UpdateFromGame1();
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public bool IsFestivalDay => HeadlessEventCoordinator.IsFestivalDay;
        public string? FestivalName => HeadlessEventCoordinator.TodaysFestivalName;

        public string? SetDate(string season, int dayOfMonth, int timeOfDay = 600)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (!Enum.TryParse(season, ignoreCase: true, out Season parsed))
                return $"未知季节 '{season}'（spring/summer/fall/winter）。";
            if (dayOfMonth < 1 || dayOfMonth > 28)
                return "日期需在 1-28 之间。";
            if (timeOfDay < 600 || timeOfDay > 2500)
                return "时间需在 600-2500 之间。";

            Program.ApplyDate(parsed, dayOfMonth, timeOfDay);
            return null;
        }

        public string Weather
        {
            get
            {
                if (Game1.isRaining)
                    return Game1.weather_rain;
                if (Game1.isSnowing)
                    return Game1.weather_snow;
                if (Game1.isLightning)
                    return Game1.weather_lightning;
                if (Game1.isDebrisWeather)
                    return Game1.weather_debris;
                return Game1.weather_sunny;
            }
            set
            {
                if (!_access.Has(PluginPermissions.World))
                    return;

                string weather = NormalizeWeather(value);
                Game1.weatherForTomorrow = weather;
                Game1.netWorldState.Value.WeatherForTomorrow = weather;
                Game1.isRaining = weather == Game1.weather_rain || weather == Game1.weather_green_rain;
                Game1.isSnowing = weather == Game1.weather_snow;
                Game1.isLightning = weather == Game1.weather_lightning;
                Game1.isDebrisWeather = weather == Game1.weather_debris;

                foreach (GameLocation location in Game1.locations)
                {
                    if (location == null)
                        continue;
                    try
                    {
                        location.GetWeather().Weather = weather;
                    }
                    catch
                    {
                        // Some interior locations have no weather entry.
                    }
                }

                Game1.netWorldState.Value.UpdateFromGame1();
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public string WeatherForTomorrow
        {
            get => Game1.netWorldState.Value.WeatherForTomorrow;
            set
            {
                if (!_access.Has(PluginPermissions.World))
                    return;
                Game1.netWorldState.Value.WeatherForTomorrow = NormalizeWeather(value);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
        }

        public bool IsRaining => Game1.isRaining;
        public bool IsSnowing => Game1.isSnowing;
        public bool IsLightning => Game1.isLightning;
        public bool IsDebrisWeather => Game1.isDebrisWeather;

        public IReadOnlyList<string> NpcNames =>
            Game1.locations.Where(location => location != null)
                .SelectMany(location => location.characters)
                .Where(npc => npc != null && !string.IsNullOrWhiteSpace(npc.Name))
                .Select(npc => npc.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        public string? GetNpcLocation(string npcName)
        {
            if (string.IsNullOrWhiteSpace(npcName))
                return null;

            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;
                foreach (NPC npc in location.characters)
                {
                    if (npc != null && string.Equals(npc.Name, npcName, StringComparison.OrdinalIgnoreCase))
                        return location.NameOrUniqueName;
                }
            }
            return null;
        }

        public IReadOnlyList<string> GetNpcSchedule(string npcName)
        {
            if (string.IsNullOrWhiteSpace(npcName))
                return Array.Empty<string>();

            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;
                foreach (NPC npc in location.characters)
                {
                    if (npc == null || !string.Equals(npc.Name, npcName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (npc.Schedule == null)
                        return Array.Empty<string>();

                    return npc.Schedule
                        .OrderBy(pair => pair.Key)
                        .Select(pair =>
                            $"{pair.Key:0000}: {pair.Value.targetLocationName} ({pair.Value.targetTile.X},{pair.Value.targetTile.Y})")
                        .ToArray();
                }
            }
            return Array.Empty<string>();
        }

        internal static string NormalizeWeather(string? value)
        {
            string weather = (value ?? "").Trim();
            if (weather.Length == 0)
                return Game1.weather_sunny;

            foreach (string known in new[]
                     {
                         Game1.weather_sunny, Game1.weather_rain, Game1.weather_lightning,
                         Game1.weather_snow, Game1.weather_debris, Game1.weather_green_rain
                     })
            {
                if (string.Equals(known, weather, StringComparison.OrdinalIgnoreCase))
                    return known;
            }

            // Friendly aliases.
            return weather.ToLowerInvariant() switch
            {
                "sun" or "clear" or "晴" or "晴天" => Game1.weather_sunny,
                "rain" or "雨" or "下雨" => Game1.weather_rain,
                "storm" or "thunder" or "雷雨" => Game1.weather_lightning,
                "snow" or "雪" or "下雪" => Game1.weather_snow,
                "wind" or "windy" or "风" or "大风" => Game1.weather_debris,
                "greenrain" or "green_rain" or "绿雨" => Game1.weather_green_rain,
                _ => Game1.weather_sunny
            };
        }
    }

    internal sealed class PluginLocation : ILocation
    {
        private readonly GameLocation _location;
        private readonly PluginAccess _access;

        public PluginLocation(GameLocation location, PluginAccess access)
        {
            _location = location;
            _access = access;
        }

        internal GameLocation Location => _location;

        public string Name => _location.NameOrUniqueName;
        public string DisplayName => string.IsNullOrWhiteSpace(_location.DisplayName) ? _location.Name : _location.DisplayName;
        public bool IsOutdoors => _location.IsOutdoors;
        public bool IsFarm => _location.IsFarm;
        public bool IsGreenhouse => _location.IsGreenhouse;

        public int FarmerCount => _location.farmers.Count;
        public int ObjectCount => _location.objects.Count();
        public int AnimalCount => _location.animals.Count();
        public int BuildingCount => _location.buildings.Count;
        public int DebrisCount => _location.debris.Count;

        public IReadOnlyList<string> Farmers =>
            _location.farmers.Where(farmer => farmer != null).Select(farmer => farmer.Name).ToArray();

        public IReadOnlyList<string> Characters =>
            _location.characters.Where(npc => npc != null).Select(npc => npc.Name).ToArray();

        public IReadOnlyList<string> Animals =>
            _location.animals.Values.Where(animal => animal != null).Select(animal => animal.displayName).ToArray();

        public IReadOnlyList<string> Buildings =>
            _location.buildings.Where(building => building != null)
                .Select(building => $"{building.buildingType.Value}@{building.tileX.Value},{building.tileY.Value}")
                .ToArray();

        public IReadOnlyList<string> Warps =>
            _location.warps.Select(warp => $"({warp.X},{warp.Y}) -> {warp.TargetName}@{warp.TargetX},{warp.TargetY}").ToArray();

        public string Weather
        {
            get
            {
                try
                {
                    return _location.GetWeather()?.Weather ?? Game1.weather_sunny;
                }
                catch
                {
                    return Game1.weather_sunny;
                }
            }
        }

        public bool IsRaining => string.Equals(Weather, Game1.weather_rain, StringComparison.OrdinalIgnoreCase);
        public bool IsSnowing => string.Equals(Weather, Game1.weather_snow, StringComparison.OrdinalIgnoreCase);

        public string? GetObjectAt(int tileX, int tileY)
        {
            StardewValley.Object? obj = _location.objects.TryGetValue(new Vector2(tileX, tileY), out StardewValley.Object? value)
                ? value
                : null;
            return obj == null ? null : PluginGameActions.Describe(obj) + (obj.bigCraftable.Value ? " [家具]" : "");
        }

        public bool HasObjectAt(int tileX, int tileY) =>
            _location.objects.ContainsKey(new Vector2(tileX, tileY));

        public string? PlaceObject(string itemId, int tileX, int tileY, int count = 1, int quality = 0)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (count < 1 || count > 999)
                return "数量需在 1-999 之间。";

            var tile = new Vector2(tileX, tileY);
            if (!_location.isTileOnMap(tile))
                return $"坐标 ({tileX},{tileY}) 不在地图 '{Name}' 范围内。";
            if (_location.objects.ContainsKey(tile))
                return $"({tileX},{tileY}) 已经有对象了。";

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            Item? item = ItemRegistry.Create(qualified, count, quality, true);
            if (item is not StardewValley.Object obj)
                return $"物品 '{itemId}' 不是可放置的地图对象。";

            obj.TileLocation = tile;
            _location.objects.Add(tile, obj);
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return null;
        }

        public bool RemoveObject(int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return false;
            return _location.objects.Remove(new Vector2(tileX, tileY));
        }

        public int RemoveObjects(string itemId)
        {
            if (!_access.Has(PluginPermissions.World))
                return 0;

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            int removed = 0;
            foreach (StardewValley.Object obj in _location.objects.Values.ToArray())
            {
                if (obj != null &&
                    string.Equals(obj.QualifiedItemId, qualified, StringComparison.OrdinalIgnoreCase))
                {
                    _location.objects.Remove(obj.TileLocation);
                    removed++;
                }
            }
            return removed;
        }
    }
}
