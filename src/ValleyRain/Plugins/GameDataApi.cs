#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using StardewValley;
using StardewValley.GameData.BigCraftables;
using StardewValley.GameData.Buildings;
using StardewValley.GameData.Characters;
using StardewValley.GameData.Crops;
using StardewValley.GameData.FarmAnimals;
using StardewValley.GameData.FloorsAndPaths;
using StardewValley.GameData.FruitTrees;
using StardewValley.GameData.GiantCrops;
using StardewValley.GameData.Locations;
using StardewValley.GameData.LocationContexts;
using StardewValley.GameData.Objects;
using StardewValley.GameData.Pants;
using StardewValley.GameData.Pets;
using StardewValley.GameData.Shirts;
using StardewValley.GameData.Shops;
using StardewValley.GameData.SpecialOrders;
using StardewValley.GameData.Tools;
using StardewValley.GameData.Weapons;

namespace ValleyRain
{
    /// <summary>
    /// Read-only view of every game data catalog loaded by the server. Useful for tools,
    /// validation and WebUI panels. Writing is only possible during the startup patch stage.
    /// </summary>
    public interface IGameDataService
    {
        IReadOnlyDictionary<string, ObjectData> Objects { get; }
        IReadOnlyDictionary<string, BigCraftableData> BigCraftables { get; }
        IReadOnlyDictionary<string, WeaponData> Weapons { get; }
        IReadOnlyDictionary<string, ToolData> Tools { get; }
        IReadOnlyDictionary<string, PantsData> Pants { get; }
        IReadOnlyDictionary<string, ShirtData> Shirts { get; }
        IReadOnlyDictionary<string, LocationData> Locations { get; }
        IReadOnlyDictionary<string, LocationContextData> LocationContexts { get; }
        IReadOnlyDictionary<string, BuildingData> Buildings { get; }
        IReadOnlyDictionary<string, CharacterData> Characters { get; }
        IReadOnlyDictionary<string, CropData> Crops { get; }
        IReadOnlyDictionary<string, FruitTreeData> FruitTrees { get; }
        IReadOnlyDictionary<string, FarmAnimalData> FarmAnimals { get; }
        IReadOnlyDictionary<string, PetData> Pets { get; }
        IReadOnlyDictionary<string, FloorPathData> FloorsAndPaths { get; }
        IReadOnlyDictionary<string, string> NpcGiftTastes { get; }
        IReadOnlyDictionary<string, string> CraftingRecipes { get; }
        IReadOnlyDictionary<string, string> CookingRecipes { get; }
        IReadOnlyDictionary<int, string> Achievements { get; }
        IReadOnlyDictionary<string, ShopData> Shops { get; }
        IReadOnlyDictionary<string, SpecialOrderData> SpecialOrders { get; }
        IReadOnlyDictionary<string, GiantCropData> GiantCrops { get; }
    }

    /// <summary>
    /// Mutable data catalogs available only while the server is applying startup patches
    /// (before the world is created). Requires the <c>content</c> permission.
    /// </summary>
    public interface IGameDataApi : IGameDataService
    {
        new IDictionary<string, ObjectData> Objects { get; }
        new IDictionary<string, BigCraftableData> BigCraftables { get; }
        new IDictionary<string, WeaponData> Weapons { get; }
        new IDictionary<string, ToolData> Tools { get; }
        new IDictionary<string, PantsData> Pants { get; }
        new IDictionary<string, ShirtData> Shirts { get; }
        new IDictionary<string, LocationData> Locations { get; }
        new IDictionary<string, LocationContextData> LocationContexts { get; }
        new IDictionary<string, BuildingData> Buildings { get; }
        new IDictionary<string, CharacterData> Characters { get; }
        new IDictionary<string, CropData> Crops { get; }
        new IDictionary<string, FruitTreeData> FruitTrees { get; }
        new IDictionary<string, FarmAnimalData> FarmAnimals { get; }
        new IDictionary<string, PetData> Pets { get; }
        new IDictionary<string, FloorPathData> FloorsAndPaths { get; }
        new IDictionary<string, string> NpcGiftTastes { get; }
        new IDictionary<string, string> CraftingRecipes { get; }
        new IDictionary<string, string> CookingRecipes { get; }
        new IDictionary<int, string> Achievements { get; }
        new IDictionary<string, ShopData> Shops { get; }
        new IDictionary<string, SpecialOrderData> SpecialOrders { get; }
        new IDictionary<string, GiantCropData> GiantCrops { get; }
    }

    /// <summary>Context passed to <see cref="IPluginDataPatcher"/> before the world is created.</summary>
    public interface IPluginDataPatchContext
    {
        string PluginName { get; }
        string PluginDirectory { get; }
        PluginManifest Manifest { get; }
        IPluginLogger Logger { get; }
        IGameDataApi Data { get; }
    }

    /// <summary>
    /// Optional startup hook. Runs after the game data catalogs load and before the world is
    /// created, so adding or editing entries affects NPCs, crops, items and buildings from day one.
    /// Requires the <c>content</c> permission.
    /// </summary>
    public interface IPluginDataPatcher
    {
        void PatchData(IPluginDataPatchContext context);
    }

    internal sealed class PluginDataPatchContext : IPluginDataPatchContext
    {
        public PluginDataPatchContext(LoadedPlugin plugin, IGameDataApi data)
        {
            PluginName = plugin.Name;
            PluginDirectory = plugin.FolderPath;
            Manifest = plugin.Manifest;
            Logger = new PluginLogger(plugin.Name);
            Data = data;
        }

        public string PluginName { get; }
        public string PluginDirectory { get; }
        public PluginManifest Manifest { get; }
        public IPluginLogger Logger { get; }
        public IGameDataApi Data { get; }
    }

    internal sealed class GameDataApi : IGameDataApi
    {
        private static Dictionary<string, ShopData>? _shops;
        private static Dictionary<string, SpecialOrderData>? _specialOrders;
        private static Dictionary<string, GiantCropData>? _giantCrops;

        private static Dictionary<string, ShopData> ShopsData =>
            _shops ??= DataLoader.Shops(Game1.content);

        private static Dictionary<string, SpecialOrderData> SpecialOrdersData =>
            _specialOrders ??= DataLoader.SpecialOrders(Game1.content);

        private static Dictionary<string, GiantCropData> GiantCropsData =>
            _giantCrops ??= DataLoader.GiantCrops(Game1.content);

        public IDictionary<string, ObjectData> Objects => Game1.objectData;
        public IDictionary<string, BigCraftableData> BigCraftables => Game1.bigCraftableData;
        public IDictionary<string, WeaponData> Weapons => Game1.weaponData;
        public IDictionary<string, ToolData> Tools => Game1.toolData;
        public IDictionary<string, PantsData> Pants => Game1.pantsData;
        public IDictionary<string, ShirtData> Shirts => Game1.shirtData;
        public IDictionary<string, LocationData> Locations => Game1.locationData;
        public IDictionary<string, LocationContextData> LocationContexts => Game1.locationContextData;
        public IDictionary<string, BuildingData> Buildings => Game1.buildingData;
        public IDictionary<string, CharacterData> Characters => Game1.characterData;
        public IDictionary<string, CropData> Crops => Game1.cropData;
        public IDictionary<string, FruitTreeData> FruitTrees => Game1.fruitTreeData;
        public IDictionary<string, FarmAnimalData> FarmAnimals => Game1.farmAnimalData;
        public IDictionary<string, PetData> Pets => Game1.petData;
        public IDictionary<string, FloorPathData> FloorsAndPaths => Game1.floorPathData;
        public IDictionary<string, string> NpcGiftTastes => Game1.NPCGiftTastes;
        public IDictionary<string, string> CraftingRecipes => CraftingRecipe.craftingRecipes;
        public IDictionary<string, string> CookingRecipes => CraftingRecipe.cookingRecipes;
        public IDictionary<int, string> Achievements => Game1.achievements;
        public IDictionary<string, ShopData> Shops => ShopsData;
        public IDictionary<string, SpecialOrderData> SpecialOrders => SpecialOrdersData;
        public IDictionary<string, GiantCropData> GiantCrops => GiantCropsData;

        IReadOnlyDictionary<string, ObjectData> IGameDataService.Objects => ReadOnly(Game1.objectData);
        IReadOnlyDictionary<string, BigCraftableData> IGameDataService.BigCraftables => ReadOnly(Game1.bigCraftableData);
        IReadOnlyDictionary<string, WeaponData> IGameDataService.Weapons => ReadOnly(Game1.weaponData);
        IReadOnlyDictionary<string, ToolData> IGameDataService.Tools => ReadOnly(Game1.toolData);
        IReadOnlyDictionary<string, PantsData> IGameDataService.Pants => ReadOnly(Game1.pantsData);
        IReadOnlyDictionary<string, ShirtData> IGameDataService.Shirts => ReadOnly(Game1.shirtData);
        IReadOnlyDictionary<string, LocationData> IGameDataService.Locations => ReadOnly(Game1.locationData);
        IReadOnlyDictionary<string, LocationContextData> IGameDataService.LocationContexts => ReadOnly(Game1.locationContextData);
        IReadOnlyDictionary<string, BuildingData> IGameDataService.Buildings => ReadOnly(Game1.buildingData);
        IReadOnlyDictionary<string, CharacterData> IGameDataService.Characters => ReadOnly(Game1.characterData);
        IReadOnlyDictionary<string, CropData> IGameDataService.Crops => ReadOnly(Game1.cropData);
        IReadOnlyDictionary<string, FruitTreeData> IGameDataService.FruitTrees => ReadOnly(Game1.fruitTreeData);
        IReadOnlyDictionary<string, FarmAnimalData> IGameDataService.FarmAnimals => ReadOnly(Game1.farmAnimalData);
        IReadOnlyDictionary<string, PetData> IGameDataService.Pets => ReadOnly(Game1.petData);
        IReadOnlyDictionary<string, FloorPathData> IGameDataService.FloorsAndPaths => ReadOnly(Game1.floorPathData);
        IReadOnlyDictionary<string, string> IGameDataService.NpcGiftTastes => ReadOnly(Game1.NPCGiftTastes);
        IReadOnlyDictionary<string, string> IGameDataService.CraftingRecipes => ReadOnly(CraftingRecipe.craftingRecipes);
        IReadOnlyDictionary<string, string> IGameDataService.CookingRecipes => ReadOnly(CraftingRecipe.cookingRecipes);
        IReadOnlyDictionary<int, string> IGameDataService.Achievements => ReadOnly(Game1.achievements);
        IReadOnlyDictionary<string, ShopData> IGameDataService.Shops => ReadOnly(ShopsData);
        IReadOnlyDictionary<string, SpecialOrderData> IGameDataService.SpecialOrders => ReadOnly(SpecialOrdersData);
        IReadOnlyDictionary<string, GiantCropData> IGameDataService.GiantCrops => ReadOnly(GiantCropsData);

        private static IReadOnlyDictionary<TKey, TValue> ReadOnly<TKey, TValue>(
            IDictionary<TKey, TValue> source) where TKey : notnull =>
            new ReadOnlyDictionary<TKey, TValue>(source);
    }

    internal static class PluginDataPatcher
    {
        public static void ApplyAll()
        {
            IGameDataApi? data = null;
            int patched = 0;
            foreach (LoadedPlugin plugin in PluginHost.Loaded.ToArray())
            {
                if (plugin.Instance is not IPluginDataPatcher patcher)
                    continue;

                if (plugin.Access != null && !plugin.Access.Has(PluginPermissions.Content))
                {
                    Log.Warn("Plugins",
                        $"插件 '{plugin.Name}' 实现了 IPluginDataPatcher，但未声明 '{PluginPermissions.Content}' 权限，已跳过数据补丁。");
                    continue;
                }

                data ??= new GameDataApi();
                try
                {
                    patcher.PatchData(new PluginDataPatchContext(plugin, data));
                    patched++;
                    Log.Info("Plugins", $"插件 '{plugin.Name}' 已应用启动期数据补丁。");
                }
                catch (Exception ex)
                {
                    Log.Error("Plugins", $"插件 '{plugin.Name}' 应用数据补丁失败", ex);
                }
            }

            if (patched > 0)
            {
                // Item metadata is parsed lazily; drop the cache so edits to Objects/BigCraftables
                // etc. are visible to ItemRegistry.Create/GetData immediately.
                try { ItemRegistry.ResetCache(); }
                catch (Exception ex) { Log.Warn("Plugins", $"刷新物品数据缓存失败：{ex.Message}"); }
                Log.Info("Plugins", $"启动期数据补丁完成：{patched} 个插件。");
            }
        }
    }
}
