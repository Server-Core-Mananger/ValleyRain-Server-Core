#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;

namespace ValleyRain
{
    /// <summary>One ingredient of a crafting/cooking recipe.</summary>
    public sealed class RecipeIngredientInfo
    {
        public string ItemId { get; init; } = "";
        public string QualifiedId { get; init; } = "";
        public string Name { get; init; } = "";
        public int Count { get; init; }

        /// <summary>True when the ingredient is a category id (e.g. <c>-5</c>) instead of an item.</summary>
        public bool IsCategory { get; init; }
    }

    /// <summary>One crafting or cooking recipe.</summary>
    public sealed class RecipeInfo
    {
        public string Name { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Description { get; init; } = "";
        public bool IsCooking { get; init; }

        public string OutputItemId { get; init; } = "";
        public string OutputQualifiedId { get; init; } = "";
        public string OutputName { get; init; } = "";
        public int OutputCount { get; init; }

        public IReadOnlyList<RecipeIngredientInfo> Ingredients { get; init; } = Array.Empty<RecipeIngredientInfo>();
        public int TimesCrafted { get; init; }
    }

    /// <summary>Crafting/cooking recipe discovery, inspection and learning.</summary>
    public interface IRecipeService
    {
        /// <summary>Every recipe known to the game data.</summary>
        IReadOnlyList<RecipeInfo> All(bool includeCooking = true, bool includeCrafting = true);

        /// <summary>Recipes known by one player.</summary>
        IReadOnlyList<RecipeInfo> Known(string player, bool includeCooking = true, bool includeCrafting = true);

        RecipeInfo? Get(string name, bool cooking);

        bool Knows(string player, string name, bool cooking);

        /// <summary>Learns a recipe for a player. Requires <c>players</c>.</summary>
        string? Learn(string player, string name, bool cooking);

        /// <summary>Forgets a recipe for a player. Requires <c>players</c>.</summary>
        string? Forget(string player, string name, bool cooking);
    }

    internal sealed class PluginRecipeService : IRecipeService
    {
        private readonly PluginAccess _access;
        private readonly PluginPlayerService _players;
        private static readonly object CacheSync = new();
        private static List<RecipeInfo>? _all;

        public PluginRecipeService(PluginAccess access, PluginPlayerService players)
        {
            _access = access;
            _players = players;
        }

        public IReadOnlyList<RecipeInfo> All(bool includeCooking = true, bool includeCrafting = true)
        {
            List<RecipeInfo> all = AllRecipes();
            return all
                .Where(recipe => (recipe.IsCooking && includeCooking) || (!recipe.IsCooking && includeCrafting))
                .ToArray();
        }

        public IReadOnlyList<RecipeInfo> Known(string player, bool includeCooking = true, bool includeCrafting = true)
        {
            Farmer? farmer = Resolve(player);
            if (farmer == null)
                return Array.Empty<RecipeInfo>();

            var entries = new List<RecipeInfo>();
            if (includeCrafting)
            {
                foreach (string name in farmer.craftingRecipes.Keys)
                {
                    int times = farmer.craftingRecipes.TryGetValue(name, out int crafted) ? crafted : 0;
                    RecipeInfo? recipe = Build(name, cooking: false, times);
                    if (recipe != null)
                        entries.Add(recipe);
                }
            }
            if (includeCooking)
            {
                foreach (string name in farmer.cookingRecipes.Keys)
                {
                    int times = farmer.cookingRecipes.TryGetValue(name, out int crafted) ? crafted : 0;
                    RecipeInfo? recipe = Build(name, cooking: true, times);
                    if (recipe != null)
                        entries.Add(recipe);
                }
            }
            return entries
                .OrderBy(recipe => recipe.IsCooking)
                .ThenBy(recipe => recipe.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public RecipeInfo? Get(string name, bool cooking) =>
            string.IsNullOrWhiteSpace(name) ? null : Build(name.Trim(), cooking, 0);

        public bool Knows(string player, string name, bool cooking)
        {
            Farmer? farmer = Resolve(player);
            if (farmer == null || string.IsNullOrWhiteSpace(name))
                return false;
            return cooking
                ? farmer.cookingRecipes.ContainsKey(name.Trim())
                : farmer.craftingRecipes.ContainsKey(name.Trim());
        }

        public string? Learn(string player, string name, bool cooking)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (string.IsNullOrWhiteSpace(name))
                return "需要配方名。";

            Farmer? farmer = Resolve(player);
            if (farmer == null)
                return $"找不到在线玩家 '{player}'。";
            if (!RecipeExists(name.Trim(), cooking))
                return $"未知{(cooking ? "烹饪" : "制作")}配方：{name}。";

            bool added = cooking
                ? farmer.cookingRecipes.TryAdd(name.Trim(), 0)
                : farmer.craftingRecipes.TryAdd(name.Trim(), 0);
            return added ? null : $"玩家已经学会配方 '{name}'。";
        }

        public string? Forget(string player, string name, bool cooking)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (string.IsNullOrWhiteSpace(name))
                return "需要配方名。";

            Farmer? farmer = Resolve(player);
            if (farmer == null)
                return $"找不到在线玩家 '{player}'。";

            bool removed = cooking
                ? farmer.cookingRecipes.Remove(name.Trim())
                : farmer.craftingRecipes.Remove(name.Trim());
            return removed ? null : $"玩家没有配方 '{name}'。";
        }

        private Farmer? Resolve(string player) => _players.Find(player) is { } target
            ? PluginPlayers.Resolve(target.Id)
            : null;

        private static List<RecipeInfo> AllRecipes()
        {
            lock (CacheSync)
            {
                if (_all != null)
                    return _all;

                var entries = new List<RecipeInfo>();
                foreach (string name in CraftingRecipe.craftingRecipes.Keys)
                {
                    RecipeInfo? recipe = Build(name, cooking: false, times: 0);
                    if (recipe != null)
                        entries.Add(recipe);
                }
                foreach (string name in CraftingRecipe.cookingRecipes.Keys)
                {
                    RecipeInfo? recipe = Build(name, cooking: true, times: 0);
                    if (recipe != null)
                        entries.Add(recipe);
                }
                _all = entries
                    .OrderBy(recipe => recipe.IsCooking)
                    .ThenBy(recipe => recipe.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return _all;
            }
        }

        private static bool RecipeExists(string name, bool cooking) =>
            cooking ? CraftingRecipe.cookingRecipes.ContainsKey(name) : CraftingRecipe.craftingRecipes.ContainsKey(name);

        private static RecipeInfo? Build(string name, bool cooking, int times)
        {
            if (string.IsNullOrWhiteSpace(name) || !RecipeExists(name, cooking))
                return null;

            try
            {
                var recipe = new CraftingRecipe(name, cooking);
                string outputId = recipe.itemToProduce?.FirstOrDefault() ?? "";
                string outputQualified = string.IsNullOrWhiteSpace(outputId)
                    ? ""
                    : ItemRegistry.QualifyItemId(outputId);
                string outputName = "";
                if (outputQualified.Length > 0 && ItemRegistry.Exists(outputQualified))
                    outputName = ItemRegistry.GetData(outputQualified)?.DisplayName ?? "";

                var ingredients = new List<RecipeIngredientInfo>();
                if (recipe.recipeList != null)
                {
                    foreach (var pair in recipe.recipeList)
                        ingredients.Add(DescribeIngredient(pair.Key, pair.Value));
                }

                return new RecipeInfo
                {
                    Name = recipe.name ?? name,
                    DisplayName = recipe.DisplayName ?? recipe.name ?? name,
                    Description = recipe.description ?? "",
                    IsCooking = cooking,
                    OutputItemId = outputId,
                    OutputQualifiedId = outputQualified,
                    OutputName = outputName,
                    OutputCount = Math.Max(1, recipe.numberProducedPerCraft),
                    Ingredients = ingredients,
                    TimesCrafted = times
                };
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not read {(cooking ? "cooking" : "crafting")} recipe '{name}': {ex.Message}");
                return null;
            }
        }

        private static RecipeIngredientInfo DescribeIngredient(string rawId, int count)
        {
            string raw = (rawId ?? "").Trim();
            string qualified = raw.Length == 0 ? "" : ItemRegistry.QualifyItemId(raw);
            bool isCategory = raw.StartsWith("-", StringComparison.Ordinal) ||
                              qualified.Length == 0 ||
                              !ItemRegistry.Exists(qualified);

            string name = isCategory
                ? $"类别 {raw}"
                : ItemRegistry.GetData(qualified)?.DisplayName ?? raw;

            return new RecipeIngredientInfo
            {
                ItemId = raw,
                QualifiedId = qualified,
                Name = name,
                Count = Math.Max(1, count),
                IsCategory = isCategory
            };
        }
    }
}
