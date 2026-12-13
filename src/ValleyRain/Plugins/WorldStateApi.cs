#pragma warning disable SYSLIB0050

using System;
using System.Linq;
using StardewValley;
using StardewValley.Network;

namespace ValleyRain
{
    /// <summary>
    /// Server-wide world state that is not tied to a single location: mine progress, golden
    /// walnuts, island/raccoon progress and similar save flags.
    /// </summary>
    public interface IWorldStateService
    {
        int GoldenWalnuts { get; set; }
        int GoldenWalnutsFound { get; set; }
        int LowestMineLevel { get; set; }
        int LowestMineLevelForOrder { get; set; }
        int LostBooksFound { get; set; }
        int TimesFedRaccoons { get; set; }
        int PerfectionWaivers { get; set; }

        /// <summary>How many buried golden nuts have been dug up.</summary>
        int BuriedNutsFound { get; }

        /// <summary>Location/tile keys of every buried golden nut already found.</summary>
        System.Collections.Generic.IReadOnlyList<string> FoundBuriedNuts { get; }

        bool IsGoblinRemoved { get; set; }
        bool IsSubmarineLocked { get; set; }
        bool ParrotPlatformsUnlocked { get; set; }
        bool GoldenCoconutCracked { get; set; }

        /// <summary>Number of mini shipping bins received from the island.</summary>
        int MiniShippingBinsObtained { get; set; }
    }

    internal sealed class PluginWorldStateService : IWorldStateService
    {
        private readonly PluginAccess _access;

        public PluginWorldStateService(PluginAccess access)
        {
            _access = access;
        }

        private static NetWorldState? State
        {
            get
            {
                try { return Game1.netWorldState?.Value; }
                catch { return null; }
            }
        }

        public int GoldenWalnuts
        {
            get => State?.GoldenWalnuts ?? 0;
            set => Set(value, state => state.GoldenWalnuts = value);
        }

        public int GoldenWalnutsFound
        {
            get => State?.GoldenWalnutsFound ?? 0;
            set => Set(value, state => state.GoldenWalnutsFound = value);
        }

        public int LowestMineLevel
        {
            get => State?.LowestMineLevel ?? 0;
            set => Set(value, state => state.LowestMineLevel = value);
        }

        public int LowestMineLevelForOrder
        {
            get => State?.LowestMineLevelForOrder ?? 0;
            set => Set(value, state => state.LowestMineLevelForOrder = value);
        }

        public int LostBooksFound
        {
            get => State?.LostBooksFound ?? 0;
            set => Set(value, state => state.LostBooksFound = value);
        }

        public int TimesFedRaccoons
        {
            get => State?.TimesFedRaccoons ?? 0;
            set => Set(value, state => state.TimesFedRaccoons = value);
        }

        public int PerfectionWaivers
        {
            get => State?.PerfectionWaivers ?? 0;
            set => Set(value, state => state.PerfectionWaivers = value);
        }

        public int BuriedNutsFound => State?.FoundBuriedNuts?.Count ?? 0;

        public System.Collections.Generic.IReadOnlyList<string> FoundBuriedNuts
        {
            get
            {
                NetWorldState? state = State;
                if (state?.FoundBuriedNuts == null)
                    return Array.Empty<string>();
                try { return state.FoundBuriedNuts.ToArray(); }
                catch { return Array.Empty<string>(); }
            }
        }

        public bool IsGoblinRemoved
        {
            get => State?.IsGoblinRemoved ?? false;
            set => Set(value, state => state.IsGoblinRemoved = value);
        }

        public bool IsSubmarineLocked
        {
            get => State?.IsSubmarineLocked ?? false;
            set => Set(value, state => state.IsSubmarineLocked = value);
        }

        public bool ParrotPlatformsUnlocked
        {
            get => State?.ParrotPlatformsUnlocked ?? false;
            set => Set(value, state => state.ParrotPlatformsUnlocked = value);
        }

        public bool GoldenCoconutCracked
        {
            get => State?.GoldenCoconutCracked ?? false;
            set => Set(value, state => state.GoldenCoconutCracked = value);
        }

        public int MiniShippingBinsObtained
        {
            get => State?.MiniShippingBinsObtained ?? 0;
            set => Set(value, state => state.MiniShippingBinsObtained = value);
        }

        private void Set<T>(T value, Action<NetWorldState> apply)
        {
            if (!HasWritePermission())
                return;

            NetWorldState? state = State;
            if (state == null)
                return;

            try
            {
                apply(state);
                state.UpdateFromGame1();
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"写入世界状态失败：{ex.Message}");
            }
        }

        private bool HasWritePermission()
        {
            if (_access.Has(PluginPermissions.World))
                return true;
            Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
            return false;
        }
    }
}
