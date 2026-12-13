#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.GameData.Shops;

namespace ValleyRain
{
    /// <summary>One stock entry in a shop definition.</summary>
    public sealed class ShopItemInfo
    {
        public string ItemId { get; init; } = "";
        public string TradeItemId { get; init; } = "";
        public int TradeItemAmount { get; init; }
        public int Price { get; init; }
        public int AvailableStock { get; init; }
        public string Condition { get; init; } = "";
    }

    /// <summary>One shop from <c>Data/Shops</c>.</summary>
    public sealed class ShopInfo
    {
        public string Key { get; init; } = "";
        public int Currency { get; init; }
        public IReadOnlyList<string> Owners { get; init; } = Array.Empty<string>();
        public IReadOnlyList<ShopItemInfo> Items { get; init; } = Array.Empty<ShopItemInfo>();
    }

    /// <summary>Read-only access to shop definitions. Use <c>content</c> patches to edit them.</summary>
    public interface IShopService
    {
        IReadOnlyList<ShopInfo> All { get; }
        ShopInfo? Get(string key);
        int Count { get; }
    }

    internal sealed class PluginShopService : IShopService
    {
        private static Dictionary<string, ShopData>? _cache;

        private static Dictionary<string, ShopData> Data =>
            _cache ??= DataLoader.Shops(Game1.content);

        public IReadOnlyList<ShopInfo> All =>
            Data.Select(pair => Describe(pair.Key, pair.Value))
                .OrderBy(shop => shop.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        public ShopInfo? Get(string key) =>
            Data.TryGetValue(key ?? "", out ShopData? shop) ? Describe(key!, shop) : null;

        public int Count => Data.Count;

        private static ShopInfo Describe(string key, ShopData shop)
        {
            var items = new List<ShopItemInfo>();
            foreach (ShopItemData item in shop.Items ?? new List<ShopItemData>())
            {
                if (item == null)
                    continue;
                items.Add(new ShopItemInfo
                {
                    ItemId = item.ItemId ?? "",
                    TradeItemId = item.TradeItemId ?? "",
                    TradeItemAmount = item.TradeItemAmount,
                    Price = item.Price,
                    AvailableStock = item.AvailableStock,
                    Condition = item.Condition ?? ""
                });
            }

            return new ShopInfo
            {
                Key = key,
                Currency = shop.Currency,
                Owners = (shop.Owners ?? new List<ShopOwnerData>())
                    .Where(owner => owner != null)
                    .Select(owner => owner.Name ?? owner.Id ?? "")
                    .ToArray(),
                Items = items
            };
        }
    }
}
