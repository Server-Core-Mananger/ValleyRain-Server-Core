#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace ValleyRain
{
    /// <summary>One planted crop.</summary>
    public sealed class CropInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }

        /// <summary>Seed item id the crop was planted from (forage crops report their forage id).</summary>
        public string SeedId { get; init; } = "";

        /// <summary>Harvest item id, e.g. <c>(O)24</c> for a parsnip.</summary>
        public string HarvestItemId { get; init; } = "";
        public string HarvestItemName { get; init; } = "";

        public int Phase { get; init; }
        public int MaxPhase { get; init; }
        public int DayOfPhase { get; init; }
        public bool FullyGrown { get; init; }
        public bool Dead { get; init; }
        public bool Watered { get; init; }
        public bool NeedsWatering { get; init; }
        public bool ReadyForHarvest { get; init; }

        /// <summary>Fertilizer item id, empty when none.</summary>
        public string Fertilizer { get; init; } = "";
    }

    /// <summary>One tree (or stump) on a map.</summary>
    public sealed class TreeInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string TreeType { get; init; } = "";

        /// <summary>0 = seed, 1-4 = growing, 5 = fully grown.</summary>
        public int GrowthStage { get; init; }
        public float Health { get; init; }
        public bool Stump { get; init; }
        public bool Tapped { get; init; }
        public bool HasMoss { get; init; }
        public bool HasSeed { get; init; }
        public bool Fertilized { get; init; }
    }

    /// <summary>One fruit tree.</summary>
    public sealed class FruitTreeInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string DisplayName { get; init; } = "";
        public int GrowthStage { get; init; }
        public bool Stump { get; init; }
        public bool Mature { get; init; }
        public IReadOnlyList<ItemCountInfo> Fruits { get; init; } = Array.Empty<ItemCountInfo>();
    }

    /// <summary>One farm animal.</summary>
    public sealed class AnimalInfo
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public string Type { get; init; } = "";
        public string DisplayType { get; init; } = "";
        public string Location { get; init; } = "";
        public string HomeBuilding { get; init; } = "";
        public int Friendship { get; init; }
        public int Happiness { get; init; }
        public int Fullness { get; init; }
        public int Age { get; init; }
        public int DaysOwned { get; init; }
        public bool WasPet { get; init; }
        public bool IsAdult { get; init; }
        public string ProduceId { get; init; } = "";
        public int ProduceQuality { get; init; }
    }

    /// <summary>One animal house (coop/barn) and its population.</summary>
    public sealed class AnimalHouseInfo
    {
        public string Location { get; init; } = "";
        public string BuildingType { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public int AnimalCount { get; init; }
        public int Capacity { get; init; }
    }

    /// <summary>One placeable machine (furnace, keg, preserves jar, ...).</summary>
    public sealed class MachineInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string ItemId { get; init; } = "";
        public string ItemName { get; init; } = "";
        public string HeldItemId { get; init; } = "";
        public string HeldItemName { get; init; } = "";
        public int HeldCount { get; init; }
        public int HeldQuality { get; init; }
        public int MinutesUntilReady { get; init; }
        public bool Ready { get; init; }
    }

    /// <summary>One constructed building.</summary>
    public sealed class BuildingInfo
    {
        public string Location { get; init; } = "";
        public string Type { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public bool UnderConstruction { get; init; }
        public int DaysOfConstructionLeft { get; init; }
        public int DaysUntilUpgrade { get; init; }
        public string UpgradeName { get; init; } = "";
        public int Occupants { get; init; }
        public int MaxOccupants { get; init; }
        public string Indoors { get; init; } = "";
        public bool HasIndoors { get; init; }
    }

    /// <summary>A fish pond as seen by a plugin.</summary>
    public sealed class FishPondInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }

        /// <summary>Fish id stocked in the pond, e.g. <c>148</c>.</summary>
        public string FishId { get; init; } = "";

        public string FishName { get; init; } = "";
        public int FishCount { get; init; }
    }

    /// <summary>Outcome of <see cref="IFarmService.Harvest"/>.</summary>
    public sealed class HarvestResult
    {
        public string? Error { get; init; }
        public bool Success => Error == null;
        public string ItemId { get; init; } = "";
        public string ItemName { get; init; } = "";
        public int Count { get; init; }

        /// <summary>0-4 (0 = normal).</summary>
        public int Quality { get; init; }

        /// <summary>True when the crop was left in the ground to regrow.</summary>
        public bool Regrows { get; init; }
    }

    /// <summary>
    /// Crops, trees, animals, machines, buildings and mail. Reads are always allowed;
    /// mutating calls require <c>world</c>, player-targeted calls require <c>players</c>.
    /// </summary>
    public interface IFarmService
    {
        // ---------------------------------------------------------------- crops
        IReadOnlyList<CropInfo> Crops(string locationName);
        CropInfo? GetCrop(string locationName, int tileX, int tileY);

        /// <summary>Plants a seed on tilled soil. Returns null on success.</summary>
        string? Plant(string locationName, int tileX, int tileY, string seedId);

        /// <summary>Waters (or dries) a tilled tile. Returns null on success.</summary>
        string? Water(string locationName, int tileX, int tileY, bool watered = true);

        /// <summary>
        /// Harvests a ready crop into <paramref name="player"/>'s inventory, or drops it on
        /// the ground when no player is given.
        /// </summary>
        HarvestResult Harvest(string locationName, int tileX, int tileY, string? player = null);

        /// <summary>Removes the crop without harvesting. Returns null on success.</summary>
        string? RemoveCrop(string locationName, int tileX, int tileY);

        // ---------------------------------------------------------------- trees
        IReadOnlyList<TreeInfo> Trees(string locationName);
        TreeInfo? GetTree(string locationName, int tileX, int tileY);
        string? SetTreeGrowth(string locationName, int tileX, int tileY, int stage);
        string? ShakeTree(string locationName, int tileX, int tileY);

        /// <summary>Chops a tree down (and removes the stump). Returns null on success.</summary>
        string? ChopTree(string locationName, int tileX, int tileY);

        // ---------------------------------------------------------------- fruit trees
        IReadOnlyList<FruitTreeInfo> FruitTrees(string locationName);
        FruitTreeInfo? GetFruitTree(string locationName, int tileX, int tileY);

        /// <summary>Harvests every fruit on the tree into a player's inventory or the ground.</summary>
        HarvestResult HarvestFruitTree(string locationName, int tileX, int tileY, string? player = null);

        /// <summary>Shakes a fruit tree (may drop fruit when mature).</summary>
        string? ShakeFruitTree(string locationName, int tileX, int tileY);

        // ---------------------------------------------------------------- animals
        IReadOnlyList<AnimalInfo> Animals(string? locationName = null);
        AnimalInfo? GetAnimal(long animalId);
        string? PetAnimal(long animalId, string? player = null);
        string? FeedAnimal(long animalId, int fullness = 255);
        string? SetAnimalFriendship(long animalId, int points);
        string? RenameAnimal(long animalId, string name);
        string? SellAnimal(long animalId);
        string? SetAnimalAge(long animalId, int age);
        string? SetAnimalHappiness(long animalId, int happiness);
        string? SetAnimalProduce(long animalId, string itemId, int quality = 0);

        /// <summary>Animal houses (coops/barns) with current population and capacity.</summary>
        IReadOnlyList<AnimalHouseInfo> AnimalHouses(string? locationName = null);

        /// <summary>
        /// Adds a newborn animal to a coop/barn. <paramref name="animalType"/> is a
        /// <c>Data/FarmAnimals</c> key such as <c>White Chicken</c> or <c>Cow</c>.
        /// Returns null on success.
        /// </summary>
        string? AddAnimal(string buildingLocation, int tileX, int tileY, string animalType, string? name = null);

        // ---------------------------------------------------------------- machines
        IReadOnlyList<MachineInfo> Machines(string locationName);
        MachineInfo? GetMachine(string locationName, int tileX, int tileY);

        /// <summary>Fills a machine with an output item. Returns null on success.</summary>
        string? SetMachineOutput(
            string locationName,
            int tileX,
            int tileY,
            string itemId,
            int count = 1,
            int quality = 0,
            int minutesUntilReady = 0);

        string? ClearMachine(string locationName, int tileX, int tileY);

        // ---------------------------------------------------------------- buildings
        IReadOnlyList<BuildingInfo> Buildings(string? locationName = null);
        BuildingInfo? GetBuilding(string locationName, int tileX, int tileY);

        /// <summary>Builds a structure by its data id (e.g. <c>Coop</c>, <c>Barn</c>, <c>Shed</c>).</summary>
        string? Build(string buildingType, int tileX, int tileY, string? locationName = null, bool instant = true);

        /// <summary>Instantly finishes construction / upgrades. Returns null on success.</summary>
        string? RepairBuilding(string locationName, int tileX, int tileY);

        /// <summary>Moves a building to a new tile. Returns null on success.</summary>
        string? MoveBuilding(string locationName, int tileX, int tileY, int newTileX, int newTileY);

        string? DemolishBuilding(string locationName, int tileX, int tileY);

        // ---------------------------------------------------------------- fish ponds
        /// <summary>Every fish pond on the farm (or in one location).</summary>
        IReadOnlyList<FishPondInfo> FishPonds(string? locationName = null);
        FishPondInfo? GetFishPond(string locationName, int tileX, int tileY);

        // ---------------------------------------------------------------- mail
        /// <summary>
        /// Marks a mail flag as received (or queued for tomorrow). With no player every
        /// online farmhand is updated. Returns null on success.
        ///
        /// Mailboxes are client-owned: changes only show up for the host player; remote vanilla
        /// clients keep their own mailbox and also read letter text from their local Data/mail.
        /// </summary>
        string? SendMail(string mailId, string? player = null, bool tomorrow = false);

        bool HasMail(string mailId, string? player = null);
        IReadOnlyList<string> GetMail(string? player = null);
    }

    internal sealed class PluginFarmService : IFarmService
    {
        private readonly PluginAccess _access;

        public PluginFarmService(PluginAccess access)
        {
            _access = access;
        }

        // ---------------------------------------------------------------- crops

        public IReadOnlyList<CropInfo> Crops(string locationName)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return Array.Empty<CropInfo>();

            var crops = new List<CropInfo>();
            foreach (KeyValuePair<Vector2, TerrainFeature> pair in location.terrainFeatures.Pairs)
            {
                if (pair.Value is HoeDirt dirt && dirt.crop != null)
                    crops.Add(Describe(location, pair.Key, dirt));
            }
            return crops;
        }

        public CropInfo? GetCrop(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return null;
            HoeDirt? dirt = GetDirt(location, tileX, tileY);
            return dirt?.crop == null ? null : Describe(location, new Vector2(tileX, tileY), dirt!);
        }

        public string? Plant(string locationName, int tileX, int tileY, string seedId)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            HoeDirt? dirt = GetDirt(location, tileX, tileY);
            if (dirt == null)
                return $"({tileX},{tileY}) 不是耕地（需要先用锄头翻地）。";
            if (dirt.crop != null)
                return $"({tileX},{tileY}) 已经种了作物。";

            string qualified = PluginGameActions.NormalizeItemId(seedId);
            string cropId = qualified.StartsWith("(O)", StringComparison.OrdinalIgnoreCase)
                ? qualified[3..]
                : qualified;
            if (cropId.StartsWith("(", StringComparison.Ordinal))
                return $"'{seedId}' 不是可种植的种子。";

            try
            {
                var crop = new Crop(cropId, tileX, tileY, location);
                if (crop.GetData() == null)
                    return $"未知种子 ID：{seedId}。";

                dirt.crop = crop;
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not plant '{seedId}' at {locationName} ({tileX},{tileY}): {ex.Message}");
                return $"种植失败：{ex.Message}";
            }
        }

        public string? Water(string locationName, int tileX, int tileY, bool watered = true)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            HoeDirt? dirt = GetDirt(location, tileX, tileY);
            if (dirt == null)
                return $"({tileX},{tileY}) 不是耕地。";

            dirt.state.Value = watered ? HoeDirt.watered : HoeDirt.dry;
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return null;
        }

        public HarvestResult Harvest(string locationName, int tileX, int tileY, string? player = null)
        {
            if (!_access.Has(PluginPermissions.World))
                return new HarvestResult { Error = _access.Denied(PluginPermissions.World) };

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return new HarvestResult { Error = $"找不到地点 '{locationName}'。" };

            HoeDirt? dirt = GetDirt(location, tileX, tileY);
            if (dirt?.crop == null)
                return new HarvestResult { Error = $"({tileX},{tileY}) 没有作物。" };
            if (!dirt.readyForHarvest())
                return new HarvestResult { Error = "作物尚未成熟。" };

            Farmer? farmer = null;
            if (!string.IsNullOrWhiteSpace(player))
            {
                if (!_access.Has(PluginPermissions.Players))
                    return new HarvestResult { Error = _access.Denied(PluginPermissions.Players) };
                farmer = FindFarmer(player!);
                if (farmer == null)
                    return new HarvestResult { Error = $"找不到在线玩家 '{player}'。" };
            }

            Crop crop = dirt.crop;
            var random = Utility.CreateRandom(tileX * 7.0, tileY * 11.0, Game1.stats.DaysPlayed, Game1.uniqueIDForThisGame);

            string itemId = crop.indexOfHarvest.Value;
            if (string.IsNullOrWhiteSpace(itemId))
            {
                dirt.destroyCrop(showAnimation: false);
                return new HarvestResult();
            }

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            string itemName = qualified;
            try { itemName = ItemRegistry.Create(qualified, 1, 0, true).DisplayName; } catch { }

            int count = 1;
            int quality = 0;
            try
            {
                var data = crop.GetData();
                if (data != null)
                {
                    int min = Math.Max(1, data.HarvestMinStack);
                    int max = Math.Max(min, data.HarvestMaxStack);
                    if (min > 1 || max > 1)
                        count = random.Next(min, max + 1);
                    if (data.ExtraHarvestChance > 0)
                    {
                        while (random.NextDouble() < Math.Min(0.9, data.ExtraHarvestChance))
                            count++;
                    }
                }

                int farming = farmer?.FarmingLevel ?? Game1.player?.FarmingLevel ?? 0;
                int boost = dirt.GetFertilizerQualityBoostLevel();
                double chance = 0.2 * (farming / 10.0) + 0.2 * boost * ((farming + 2.0) / 12.0) + 0.01;
                double doubleChance = Math.Min(0.75, chance * 2.0);
                if (boost >= 3 && random.NextDouble() < chance / 2.0)
                    quality = 4;
                else if (random.NextDouble() < chance)
                    quality = 2;
                else if (random.NextDouble() < doubleChance)
                    quality = 1;

                // Deluxe fertilizer guarantees at least silver quality in vanilla.
                if (boost >= 3 && quality < 2)
                    quality = 2;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Harvest data lookup failed at {locationName} ({tileX},{tileY}): {ex.Message}");
            }

            bool regrows = crop.RegrowsAfterHarvest();
            int regrowDays = 0;
            try { regrowDays = crop.GetData()?.RegrowDays ?? 0; } catch { }

            for (int i = 0; i < count; i++)
            {
                Item item;
                try
                {
                    item = crop.programColored.Value
                        ? new ColoredObject(qualified, 1, crop.tintColor.Value) { Quality = quality }
                        : ItemRegistry.Create(qualified, 1, quality, true);
                }
                catch
                {
                    item = ItemRegistry.Create(qualified, 1, quality, true);
                }
                GiveOrDrop(item, farmer, location, tileX, tileY);
            }

            if (regrows && regrowDays > 0)
            {
                crop.fullyGrown.Value = true;
                crop.dayOfCurrentPhase.Value = regrowDays;
            }
            else
            {
                dirt.destroyCrop(showAnimation: false);
            }

            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return new HarvestResult
            {
                ItemId = qualified,
                ItemName = itemName,
                Count = count,
                Quality = quality,
                Regrows = regrows
            };
        }

        public string? RemoveCrop(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            HoeDirt? dirt = GetDirt(location, tileX, tileY);
            if (dirt?.crop == null)
                return $"({tileX},{tileY}) 没有作物。";

            dirt.destroyCrop(showAnimation: false);
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return null;
        }

        // ---------------------------------------------------------------- trees

        public IReadOnlyList<TreeInfo> Trees(string locationName)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return Array.Empty<TreeInfo>();

            return location.terrainFeatures.Pairs
                .Where(pair => pair.Value is Tree)
                .Select(pair => Describe(location, pair.Key, (Tree)pair.Value))
                .ToArray();
        }

        public TreeInfo? GetTree(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return null;
            return location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY)) is Tree tree
                ? Describe(location, new Vector2(tileX, tileY), tree)
                : null;
        }

        public string? SetTreeGrowth(string locationName, int tileX, int tileY, int stage)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";
            if (location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY)) is not Tree tree)
                return $"({tileX},{tileY}) 没有树。";

            tree.growthStage.Value = Math.Clamp(stage, 0, 5);
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return null;
        }

        public string? ShakeTree(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";
            if (location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY)) is not Tree tree)
                return $"({tileX},{tileY}) 没有树。";

            try
            {
                tree.shake(new Vector2(tileX, tileY), doEvenIfStillShaking: true);
                return null;
            }
            catch (Exception ex)
            {
                return $"摇晃树木失败：{ex.Message}";
            }
        }

        public string? ChopTree(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            var tile = new Vector2(tileX, tileY);
            if (location.terrainFeatures.GetValueOrDefault(tile) is not Tree tree)
                return $"({tileX},{tileY}) 没有树。";

            try
            {
                for (int i = 0; i < 3; i++)
                {
                    if (location.terrainFeatures.GetValueOrDefault(tile) is not Tree current)
                        break;
                    current.health.Value = 1f;
                    location.performToolAction(new Axe(), tileX, tileY);
                }

                if (location.terrainFeatures.GetValueOrDefault(tile) is Tree)
                    location.terrainFeatures.Remove(tile);

                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not chop tree at {locationName} ({tileX},{tileY}): {ex.Message}");
                return $"砍树失败：{ex.Message}";
            }
        }

        // ---------------------------------------------------------------- fruit trees

        public IReadOnlyList<FruitTreeInfo> FruitTrees(string locationName)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return Array.Empty<FruitTreeInfo>();

            var trees = new List<FruitTreeInfo>();
            foreach (KeyValuePair<Vector2, TerrainFeature> pair in location.terrainFeatures.Pairs)
            {
                if (pair.Value is FruitTree tree)
                    trees.Add(Describe(location, pair.Key, tree));
            }
            return trees;
        }

        public FruitTreeInfo? GetFruitTree(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return null;
            TerrainFeature? feature = location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY));
            return feature is FruitTree tree ? Describe(location, new Vector2(tileX, tileY), tree) : null;
        }

        public HarvestResult HarvestFruitTree(string locationName, int tileX, int tileY, string? player = null)
        {
            if (!_access.Has(PluginPermissions.World))
                return new HarvestResult { Error = _access.Denied(PluginPermissions.World) };

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return new HarvestResult { Error = $"找不到地点 '{locationName}'。" };

            if (location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY)) is not FruitTree tree)
                return new HarvestResult { Error = $"({tileX},{tileY}) 没有果树。" };
            if (tree.stump.Value)
                return new HarvestResult { Error = "这是一棵树桩。" };
            if (tree.fruit.Count == 0)
                return new HarvestResult { Error = "果树上没有可收获的果实。" };

            Farmer? farmer = null;
            if (!string.IsNullOrWhiteSpace(player))
            {
                if (!_access.Has(PluginPermissions.Players))
                    return new HarvestResult { Error = _access.Denied(PluginPermissions.Players) };
                farmer = FindFarmer(player!);
                if (farmer == null)
                    return new HarvestResult { Error = $"找不到在线玩家 '{player}'。" };
            }

            Item[] fruits = tree.fruit.ToArray();
            int total = 0;
            string firstId = "";
            string firstName = "";
            foreach (Item fruit in fruits)
            {
                if (fruit == null)
                    continue;
                if (firstId.Length == 0)
                {
                    firstId = fruit.QualifiedItemId;
                    firstName = fruit.DisplayName;
                }
                total += fruit.Stack;
                GiveOrDrop(fruit, farmer, location, tileX, tileY);
            }
            tree.fruit.Clear();
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");

            return new HarvestResult
            {
                ItemId = firstId,
                ItemName = firstName,
                Count = total
            };
        }

        public string? ShakeFruitTree(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";
            if (location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY)) is not FruitTree tree)
                return $"({tileX},{tileY}) 没有果树。";

            try
            {
                tree.shake(new Vector2(tileX, tileY), doEvenIfStillShaking: true);
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                return $"摇树失败：{ex.Message}";
            }
        }

        // ---------------------------------------------------------------- animals

        public IReadOnlyList<AnimalInfo> Animals(string? locationName = null)
        {
            var animals = new List<AnimalInfo>();
            foreach (GameLocation location in AnimalLocations())
            {
                if (location == null)
                    continue;
                if (!string.IsNullOrWhiteSpace(locationName) &&
                    !string.Equals(location.NameOrUniqueName, locationName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(location.Name, locationName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (FarmAnimal animal in location.animals.Values)
                {
                    if (animal != null)
                        animals.Add(Describe(animal, location));
                }
            }
            return animals;
        }

        public AnimalInfo? GetAnimal(long animalId)
        {
            foreach (GameLocation location in AnimalLocations())
            {
                if (location != null && location.animals.TryGetValue(animalId, out FarmAnimal? animal) && animal != null)
                    return Describe(animal, location);
            }
            return null;
        }

        public string? PetAnimal(long animalId, string? player = null)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);

            FarmAnimal? animal = FindAnimal(animalId, out _);
            if (animal == null)
                return $"找不到动物 #{animalId}。";

            Farmer? farmer = string.IsNullOrWhiteSpace(player)
                ? Game1.player
                : FindFarmer(player!);
            if (farmer == null)
                return $"找不到在线玩家 '{player}'。";

            try
            {
                animal.pet(farmer, is_auto_pet: true);
                return null;
            }
            catch (Exception ex)
            {
                return $"抚摸动物失败：{ex.Message}";
            }
        }

        public string? FeedAnimal(long animalId, int fullness = 255)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            FarmAnimal? animal = FindAnimal(animalId, out _);
            if (animal == null)
                return $"找不到动物 #{animalId}。";

            animal.fullness.Value = Math.Clamp(fullness, 0, 255);
            return null;
        }

        public string? SetAnimalFriendship(long animalId, int points)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            FarmAnimal? animal = FindAnimal(animalId, out _);
            if (animal == null)
                return $"找不到动物 #{animalId}。";

            animal.friendshipTowardFarmer.Value = Math.Clamp(points, 0, 1000);
            return null;
        }

        public string? RenameAnimal(long animalId, string name)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            string value = (name ?? "").Trim();
            if (value.Length == 0)
                return "动物名不能为空。";

            FarmAnimal? animal = FindAnimal(animalId, out _);
            if (animal == null)
                return $"找不到动物 #{animalId}。";

            animal.Name = value;
            return null;
        }

        public string? SellAnimal(long animalId)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            FarmAnimal? animal = FindAnimal(animalId, out GameLocation? location);
            if (animal == null || location == null)
                return $"找不到动物 #{animalId}。";

            try
            {
                location.animals.Remove(animalId);
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                return $"移除动物失败：{ex.Message}";
            }
        }

        public string? SetAnimalAge(long animalId, int age)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            FarmAnimal? animal = FindAnimal(animalId, out _);
            if (animal == null)
                return $"找不到动物 #{animalId}。";

            animal.age.Value = Math.Max(0, age);
            return null;
        }

        public string? SetAnimalHappiness(long animalId, int happiness)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            FarmAnimal? animal = FindAnimal(animalId, out _);
            if (animal == null)
                return $"找不到动物 #{animalId}。";

            animal.happiness.Value = Math.Clamp(happiness, 0, 255);
            return null;
        }

        public string? SetAnimalProduce(long animalId, string itemId, int quality = 0)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            FarmAnimal? animal = FindAnimal(animalId, out _);
            if (animal == null)
                return $"找不到动物 #{animalId}。";

            animal.currentProduce.Value = PluginGameActions.NormalizeItemId(itemId ?? "");
            animal.produceQuality.Value = Math.Clamp(quality, 0, 4);
            return null;
        }

        public IReadOnlyList<AnimalHouseInfo> AnimalHouses(string? locationName = null)
        {
            var houses = new List<AnimalHouseInfo>();
            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;
                if (!string.IsNullOrWhiteSpace(locationName) &&
                    !string.Equals(location.NameOrUniqueName, locationName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(location.Name, locationName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (Building building in location.buildings)
                {
                    AnimalHouse? house = null;
                    try { house = building?.GetIndoors() as AnimalHouse; }
                    catch { }
                    if (house == null)
                        continue;

                    houses.Add(new AnimalHouseInfo
                    {
                        Location = location.NameOrUniqueName,
                        BuildingType = building!.buildingType.Value ?? "",
                        TileX = building.tileX.Value,
                        TileY = building.tileY.Value,
                        AnimalCount = house.animals.Count(),
                        Capacity = house.animalLimit.Value
                    });
                }
            }
            return houses;
        }

        public string? AddAnimal(string buildingLocation, int tileX, int tileY, string animalType, string? name = null)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (string.IsNullOrWhiteSpace(animalType))
                return "需要动物类型（如 White Chicken、Cow）。";

            GameLocation? location = Game1.getLocationFromName(buildingLocation);
            if (location == null)
                return $"找不到地点 '{buildingLocation}'。";

            Building? building = location.getBuildingAt(new Vector2(tileX, tileY));
            if (building == null)
                return $"({tileX},{tileY}) 没有建筑。";

            AnimalHouse? house = null;
            try { house = building.GetIndoors() as AnimalHouse; }
            catch { }
            if (house == null)
                return "该建筑不是动物舍（需要已建成的鸡舍/畜棚）。";

            string type = animalType.Trim();
            if (!Game1.farmAnimalData.ContainsKey(type))
                return $"未知动物类型 '{animalType}'。";
            if (house.animals.Count() >= house.animalLimit.Value)
                return "动物舍已满。";

            try
            {
                long id = GameInternals.Multiplayer.getNewID();
                var animal = new FarmAnimal(type, id, Game1.player?.UniqueMultiplayerID ?? 0L);
                if (!string.IsNullOrWhiteSpace(name))
                    animal.Name = name.Trim();

                house.adoptAnimal(animal);
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not add animal '{animalType}' to {buildingLocation} ({tileX},{tileY}): {ex.Message}");
                return $"添加动物失败：{ex.Message}";
            }
        }

        // ---------------------------------------------------------------- machines

        public IReadOnlyList<MachineInfo> Machines(string locationName)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return Array.Empty<MachineInfo>();

            var machines = new List<MachineInfo>();
            foreach (KeyValuePair<Vector2, SObject> pair in location.objects.Pairs)
            {
                if (pair.Value is SObject obj && IsMachine(obj))
                    machines.Add(Describe(location, pair.Key, obj));
            }
            return machines;
        }

        public MachineInfo? GetMachine(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return null;
            SObject? obj = GetObject(location, tileX, tileY);
            return obj == null || !IsMachine(obj) ? null : Describe(location, new Vector2(tileX, tileY), obj);
        }

        public string? SetMachineOutput(
            string locationName,
            int tileX,
            int tileY,
            string itemId,
            int count = 1,
            int quality = 0,
            int minutesUntilReady = 0)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (count < 1 || count > 999)
                return "数量需在 1-999 之间。";
            if (quality < 0 || quality > 4)
                return "品质需在 0-4 之间。";

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            SObject? machine = GetObject(location, tileX, tileY);
            if (machine == null)
                return $"({tileX},{tileY}) 没有对象。";
            if (!IsMachine(machine))
                return $"{machine.DisplayName} 不是机器。";

            string qualified = PluginGameActions.NormalizeItemId(itemId);
            Item item = ItemRegistry.Create(qualified, count, quality, true);
            if (item is not SObject output)
                return $"物品 '{itemId}' 不能作为机器产出。";

            machine.heldObject.Value = output;
            machine.minutesUntilReady.Value = Math.Max(0, minutesUntilReady);
            machine.readyForHarvest.Value = minutesUntilReady <= 0;
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return null;
        }

        public string? ClearMachine(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            SObject? machine = GetObject(location, tileX, tileY);
            if (machine == null || !IsMachine(machine))
                return $"({tileX},{tileY}) 没有机器。";

            machine.heldObject.Value = null;
            machine.minutesUntilReady.Value = 0;
            machine.readyForHarvest.Value = false;
            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
            return null;
        }

        // ---------------------------------------------------------------- buildings

        public IReadOnlyList<BuildingInfo> Buildings(string? locationName = null)
        {
            var buildings = new List<BuildingInfo>();
            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;
                if (!string.IsNullOrWhiteSpace(locationName) &&
                    !string.Equals(location.NameOrUniqueName, locationName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(location.Name, locationName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (Building building in location.buildings)
                {
                    if (building != null)
                        buildings.Add(Describe(location, building));
                }
            }
            return buildings;
        }

        public BuildingInfo? GetBuilding(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return null;
            Building? building = location.getBuildingAt(new Vector2(tileX, tileY));
            return building == null ? null : Describe(location, building);
        }

        public string? Build(string buildingType, int tileX, int tileY, string? locationName = null, bool instant = true)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (string.IsNullOrWhiteSpace(buildingType))
                return "需要建筑类型（如 Coop、Barn、Shed）。";

            GameLocation? location = string.IsNullOrWhiteSpace(locationName)
                ? Game1.getFarm()
                : Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            var tile = new Vector2(tileX, tileY);
            if (location.getBuildingAt(tile) != null)
                return $"({tileX},{tileY}) 已经有建筑了。";

            try
            {
                Building? building = Building.CreateInstanceFromId(buildingType, tile);
                if (building == null)
                    return $"未知建筑类型 '{buildingType}'。";

                building.LoadFromBuildingData(building.GetData(), forUpgrade: false, forConstruction: true);
                if (instant)
                    building.FinishConstruction();
                building.load();
                location.buildings.Add(building);
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not build '{buildingType}' at {location.NameOrUniqueName} ({tileX},{tileY}): {ex.Message}");
                return $"建造失败：{ex.Message}";
            }
        }

        public string? RepairBuilding(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            Building? building = location.getBuildingAt(new Vector2(tileX, tileY));
            if (building == null)
                return $"({tileX},{tileY}) 没有建筑。";

            try
            {
                building.FinishConstruction();
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                return $"维修失败：{ex.Message}";
            }
        }

        public string? MoveBuilding(string locationName, int tileX, int tileY, int newTileX, int newTileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            Building? building = location.getBuildingAt(new Vector2(tileX, tileY));
            if (building == null)
                return $"({tileX},{tileY}) 没有建筑。";

            try
            {
                building.OnStartMove();
                building.tileX.Value = newTileX;
                building.tileY.Value = newTileY;
                building.OnEndMove();
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                return $"移动建筑失败：{ex.Message}";
            }
        }

        public string? DemolishBuilding(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName);
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            Building? building = location.getBuildingAt(new Vector2(tileX, tileY));
            if (building == null)
                return $"({tileX},{tileY}) 没有建筑。";

            try
            {
                building.BeforeDemolish();
                building.performActionOnDemolition(location);
                location.buildings.Remove(building);
                Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("plugin");
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not demolish building at {locationName} ({tileX},{tileY}): {ex.Message}");
                return $"拆除失败：{ex.Message}";
            }
        }

        // ---------------------------------------------------------------- fish ponds

        public IReadOnlyList<FishPondInfo> FishPonds(string? locationName = null)
        {
            var ponds = new List<FishPondInfo>();
            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;
                if (!string.IsNullOrWhiteSpace(locationName) &&
                    !string.Equals(location.NameOrUniqueName, locationName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(location.Name, locationName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (Building building in location.buildings)
                {
                    if (building is FishPond pond)
                        ponds.Add(Describe(location, pond));
                }
            }
            return ponds;
        }

        public FishPondInfo? GetFishPond(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName);
            return location?.getBuildingAt(new Vector2(tileX, tileY)) is FishPond pond
                ? Describe(location, pond)
                : null;
        }

        private static FishPondInfo Describe(GameLocation location, FishPond pond)
        {
            string fishId = "";
            int fishCount = 0;
            try
            {
                fishId = pond.fishType.Value ?? "";
                fishCount = pond.FishCount;
            }
            catch
            {
                // Older or partially loaded ponds may not expose their fish state yet.
            }

            return new FishPondInfo
            {
                Location = location.NameOrUniqueName,
                TileX = pond.tileX.Value,
                TileY = pond.tileY.Value,
                FishId = fishId,
                FishName = string.IsNullOrWhiteSpace(fishId) ? "" : ResolveItemName(fishId),
                FishCount = fishCount
            };
        }

        // ---------------------------------------------------------------- mail

        private static string ResolveItemName(string itemId)
        {
            try
            {
                string qualified = PluginGameActions.NormalizeItemId(itemId);
                return ItemRegistry.Create(qualified, 1, 0, true).DisplayName;
            }
            catch
            {
                return itemId;
            }
        }

        public string? SendMail(string mailId, string? player = null, bool tomorrow = false)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (string.IsNullOrWhiteSpace(mailId))
                return "需要邮件 ID。";

            List<Farmer> targets = ResolveFarmers(player);
            if (targets.Count == 0)
                return string.IsNullOrWhiteSpace(player)
                    ? "当前没有在线玩家。"
                    : $"找不到在线玩家 '{player}'。";

            foreach (Farmer farmer in targets)
            {
                if (tomorrow)
                    farmer.mailForTomorrow.Add(mailId);
                else
                    farmer.mailReceived.Add(mailId);
            }

            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return null;
        }

        public bool HasMail(string mailId, string? player = null)
        {
            Farmer? farmer = string.IsNullOrWhiteSpace(player) ? Game1.player : FindFarmer(player!);
            return farmer != null && farmer.mailReceived.Contains(mailId);
        }

        public IReadOnlyList<string> GetMail(string? player = null)
        {
            Farmer? farmer = string.IsNullOrWhiteSpace(player) ? Game1.player : FindFarmer(player!);
            return farmer == null ? Array.Empty<string>() : farmer.mailReceived.ToArray();
        }

        // ---------------------------------------------------------------- helpers

        private static HoeDirt? GetDirt(GameLocation location, int tileX, int tileY) =>
            location.terrainFeatures.GetValueOrDefault(new Vector2(tileX, tileY)) as HoeDirt;

        private static SObject? GetObject(GameLocation location, int tileX, int tileY) =>
            location.objects.TryGetValue(new Vector2(tileX, tileY), out SObject? value) ? value : null;

        private static bool IsMachine(SObject obj)
        {
            try
            {
                return obj.GetMachineData() != null;
            }
            catch
            {
                return false;
            }
        }

        private CropInfo Describe(GameLocation location, Vector2 tile, HoeDirt dirt)
        {
            Crop crop = dirt.crop!;
            string harvestId = "";
            string harvestName = "";
            try
            {
                harvestId = PluginGameActions.NormalizeItemId(crop.indexOfHarvest.Value);
                if (harvestId.Length > 0)
                    harvestName = ItemRegistry.Create(harvestId, 1, 0, true).DisplayName;
            }
            catch
            {
            }

            return new CropInfo
            {
                Location = location.NameOrUniqueName,
                TileX = (int)tile.X,
                TileY = (int)tile.Y,
                SeedId = crop.isWildSeedCrop() ? crop.whichForageCrop.Value : crop.netSeedIndex.Value,
                HarvestItemId = harvestId,
                HarvestItemName = harvestName,
                Phase = crop.currentPhase.Value,
                MaxPhase = Math.Max(0, crop.phaseDays.Count - 1),
                DayOfPhase = crop.dayOfCurrentPhase.Value,
                FullyGrown = crop.fullyGrown.Value,
                Dead = crop.dead.Value,
                Watered = dirt.isWatered(),
                NeedsWatering = dirt.needsWatering(),
                ReadyForHarvest = dirt.readyForHarvest(),
                Fertilizer = dirt.fertilizer.Value ?? ""
            };
        }

        private static FruitTreeInfo Describe(GameLocation location, Vector2 tile, FruitTree tree)
        {
            var fruits = new Dictionary<string, (string Name, int Count)>(StringComparer.OrdinalIgnoreCase);
            foreach (Item item in tree.fruit)
            {
                if (item == null)
                    continue;
                string id = item.QualifiedItemId;
                fruits.TryGetValue(id, out var entry);
                fruits[id] = (item.DisplayName, entry.Count + item.Stack);
            }

            return new FruitTreeInfo
            {
                Location = location.NameOrUniqueName,
                TileX = (int)tile.X,
                TileY = (int)tile.Y,
                DisplayName = tree.GetDisplayName() ?? "",
                GrowthStage = tree.growthStage.Value,
                Stump = tree.stump.Value,
                Mature = FruitTree.GrowthStageToDaysUntilMature(tree.growthStage.Value) == 0,
                Fruits = fruits.Select(pair => new ItemCountInfo
                {
                    ItemId = pair.Key,
                    Name = pair.Value.Name,
                    Count = pair.Value.Count
                }).ToArray()
            };
        }

        private static TreeInfo Describe(GameLocation location, Vector2 tile, Tree tree) => new()
        {
            Location = location.NameOrUniqueName,
            TileX = (int)tile.X,
            TileY = (int)tile.Y,
            TreeType = tree.treeType.Value ?? "",
            GrowthStage = tree.growthStage.Value,
            Health = tree.health.Value,
            Stump = tree.stump.Value,
            Tapped = tree.tapped.Value,
            HasMoss = tree.hasMoss.Value,
            HasSeed = tree.hasSeed.Value,
            Fertilized = tree.fertilized.Value
        };

        private static AnimalInfo Describe(FarmAnimal animal, GameLocation location) => new()
        {
            Id = animal.myID.Value,
            Name = animal.displayName ?? animal.Name ?? "",
            Type = animal.type.Value ?? "",
            DisplayType = animal.displayType ?? "",
            Location = location.NameOrUniqueName,
            HomeBuilding = animal.buildingTypeILiveIn.Value ?? "",
            Friendship = animal.friendshipTowardFarmer.Value,
            Happiness = animal.happiness.Value,
            Fullness = animal.fullness.Value,
            Age = animal.age.Value,
            DaysOwned = animal.daysOwned.Value,
            WasPet = animal.wasPet.Value,
            IsAdult = animal.isAdult(),
            ProduceId = animal.currentProduce.Value ?? "",
            ProduceQuality = animal.produceQuality.Value
        };

        private static MachineInfo Describe(GameLocation location, Vector2 tile, SObject obj)
        {
            SObject? held = null;
            try { held = obj.heldObject.Value; } catch { }

            return new MachineInfo
            {
                Location = location.NameOrUniqueName,
                TileX = (int)tile.X,
                TileY = (int)tile.Y,
                ItemId = obj.QualifiedItemId,
                ItemName = obj.DisplayName,
                HeldItemId = held?.QualifiedItemId ?? "",
                HeldItemName = held?.DisplayName ?? "",
                HeldCount = held?.Stack ?? 0,
                HeldQuality = held?.Quality ?? 0,
                MinutesUntilReady = obj.minutesUntilReady.Value,
                Ready = obj.readyForHarvest.Value
            };
        }

        private static BuildingInfo Describe(GameLocation location, Building building)
        {
            GameLocation? indoors = null;
            try { indoors = building.GetIndoors(); } catch { }

            return new BuildingInfo
            {
                Location = location.NameOrUniqueName,
                Type = building.buildingType.Value ?? "",
                TileX = building.tileX.Value,
                TileY = building.tileY.Value,
                Width = building.tilesWide.Value,
                Height = building.tilesHigh.Value,
                UnderConstruction = building.daysOfConstructionLeft.Value > 0,
                DaysOfConstructionLeft = building.daysOfConstructionLeft.Value,
                DaysUntilUpgrade = building.daysUntilUpgrade.Value,
                UpgradeName = building.upgradeName.Value ?? "",
                Occupants = building.currentOccupants.Value,
                MaxOccupants = building.maxOccupants.Value,
                Indoors = indoors?.NameOrUniqueName ?? "",
                HasIndoors = indoors != null
            };
        }

        private FarmAnimal? FindAnimal(long animalId, out GameLocation? location)
        {
            foreach (GameLocation candidate in AnimalLocations())
            {
                if (candidate != null &&
                    candidate.animals.TryGetValue(animalId, out FarmAnimal? animal) &&
                    animal != null)
                {
                    location = candidate;
                    return animal;
                }
            }

            location = null;
            return null;
        }

        /// <summary>
        /// Outdoor locations plus every building interior. Coop/barn animals live in the
        /// interior <see cref="GameLocation"/>, which is not always part of <c>Game1.locations</c>.
        /// </summary>
        private static IEnumerable<GameLocation> AnimalLocations()
        {
            var seen = new HashSet<GameLocation>();
            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;

                if (seen.Add(location))
                    yield return location;

                foreach (Building building in location.buildings)
                {
                    GameLocation? indoors = null;
                    try { indoors = building?.GetIndoors(); }
                    catch { }

                    if (indoors != null && seen.Add(indoors))
                        yield return indoors;
                }
            }
        }

        private Farmer? FindFarmer(string nameOrId)
        {
            IPlayer? player = new PluginPlayerService(_access).Find(nameOrId);
            if (player == null)
                return null;
            if (player.Id == Game1.player.UniqueMultiplayerID)
                return Game1.player;
            return Game1.GetPlayer(player.Id);
        }

        private List<Farmer> ResolveFarmers(string? player)
        {
            var farmers = new List<Farmer>();
            if (!string.IsNullOrWhiteSpace(player))
            {
                Farmer? farmer = FindFarmer(player!);
                if (farmer != null)
                    farmers.Add(farmer);
                return farmers;
            }

            if (Game1.player != null)
                farmers.Add(Game1.player);
            long hostId = Game1.player?.UniqueMultiplayerID ?? 0;
            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                if (farmer != null && farmer.UniqueMultiplayerID != hostId)
                    farmers.Add(farmer);
            }
            return farmers;
        }

        private static void GiveOrDrop(Item item, Farmer? farmer, GameLocation location, int tileX, int tileY)
        {
            // Only the host's inventory is server-authoritative. A remote farmhand's inventory is
            // owned by its client, so server-side inserts never reach the vanilla client; drop the
            // item on the ground instead (a location delta the client does receive).
            bool hostOwned = farmer != null &&
                             (Game1.player == null || farmer.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID);
            if (hostOwned)
            {
                Item? leftover = farmer!.addItemToInventory(item);
                if (leftover == null || leftover.Stack <= 0)
                    return;
                item = leftover;
            }

            Game1.createItemDebris(item, new Vector2(tileX * 64f + 32f, tileY * 64f + 32f), -1, location);
        }
    }
}
