#pragma warning disable SYSLIB0050

namespace ValleyRain
{
    /// <summary>
    /// Convenience facade mirroring SMAPI's <c>Helper</c>: the most common services in one
    /// object, useful for AI-generated plugins and small scripts.
    /// </summary>
    public interface IPluginHelper
    {
        IModRegistry Mods { get; }
        IGameDataService Data { get; }
        IModDataService ModData { get; }
        IPluginSaveData SaveData { get; }
        IWorldService World { get; }
        IPlayerService Players { get; }
        IMonsterService Monsters { get; }
        ISpecialOrderService SpecialOrders { get; }
        IShopService Shops { get; }
        IPluginEvents Events { get; }
        ICommandService Commands { get; }
        ILocalizationService Translation { get; }
        IPluginLogger Log { get; }
    }

    internal sealed class PluginHelper : IPluginHelper
    {
        public PluginHelper(
            IModRegistry mods,
            IGameDataService data,
            IModDataService modData,
            IPluginSaveData saveData,
            IWorldService world,
            IPlayerService players,
            IMonsterService monsters,
            ISpecialOrderService specialOrders,
            IShopService shops,
            IPluginEvents events,
            ICommandService commands,
            ILocalizationService translation,
            IPluginLogger log)
        {
            Mods = mods;
            Data = data;
            ModData = modData;
            SaveData = saveData;
            World = world;
            Players = players;
            Monsters = monsters;
            SpecialOrders = specialOrders;
            Shops = shops;
            Events = events;
            Commands = commands;
            Translation = translation;
            Log = log;
        }

        public IModRegistry Mods { get; }
        public IGameDataService Data { get; }
        public IModDataService ModData { get; }
        public IPluginSaveData SaveData { get; }
        public IWorldService World { get; }
        public IPlayerService Players { get; }
        public IMonsterService Monsters { get; }
        public ISpecialOrderService SpecialOrders { get; }
        public IShopService Shops { get; }
        public IPluginEvents Events { get; }
        public ICommandService Commands { get; }
        public ILocalizationService Translation { get; }
        public IPluginLogger Log { get; }
    }
}
