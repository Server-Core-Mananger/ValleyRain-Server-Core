#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using ValleyRain;
using ValleyRain.Cli;
using Netcode;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Network;

namespace ValleyClient
{
    /// <summary>
    /// Prepares the GUI-less <see cref="Game1"/> environment for a multiplayer <b>client</b>.
    ///
    /// The heavy lifting (content manager, audio/input/display stubs, LZ4, data catalogs,
    /// <see cref="Multiplayer"/>, world state and other-farmer roots) is shared with the
    /// dedicated server through <see cref="HeadlessRuntime"/>. On top of that this class
    /// builds a throw-away local world, which vanilla clients also have before joining:
    /// the server's <c>LocationIntroduction</c> packets replace those locations by name,
    /// and <c>Client.setUpGame()</c> requires a valid <c>Game1.currentLocation</c>.
    /// </summary>
    internal static class ClientBootstrap
    {
        /// <summary>Unique multiplayer id of the temporary local player used while building the placeholder world.</summary>
        private const long PlaceholderFarmerId = 999999999999L;

        /// <summary><c>Character.currentLocationRef</c> is protected; read it through reflection.</summary>
        private static readonly FieldInfo? CurrentLocationRefField =
            typeof(Character).GetField("currentLocationRef",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        /// <summary>Name of the location the joined farmhand is saved in (server-authoritative).</summary>
        public static string? GetFarmhandLocationName() =>
            CurrentLocationRefField?.GetValue(Game1.player) is NetString reference ? reference.Value : null;

        public static void Initialize(string? contentPath)
        {
            if (!string.IsNullOrWhiteSpace(contentPath))
                ServerConfig.Current.Paths.ContentPath = Path.GetFullPath(contentPath);

            Log.MinimumLevel = LogLevel.Info;
            Log.Info("Client", "Bootstrapping headless Game1 client environment...");

            // Assembly resolver, native LZ4, protocol version, Game1 static stubs, data catalogs,
            // Multiplayer instance, NetWorldState and otherFarmers were all initialized here.
            HeadlessRuntime.Initialize();

            Game1.gameMode = 6;            // loadingGameMode-ish: still connecting
            // IMPORTANT: keep multiplayerMode at 0 (single-player) until Client.setUpGame() runs.
            // With multiplayerMode == 1 and Game1.serverHost still null, Game1.MasterPlayer returns
            // serverHost.Value and NREs while the LocationIntroduction packets are being read
            // (FarmHouse.owner -> Game1.MasterPlayer).
            Game1.ticks = 0;
            Game1.uniqueIDForThisGame = 123456789UL;
            Game1.whichFarm = 0;
            Game1.season = Season.Spring;
            Game1.dayOfMonth = 1;
            Game1.year = 1;
            Game1.timeOfDay = 600;
            Game1.random = new Random(123456789);
            Game1.recentMultiplayerRandom = new Random(123456789);

            BuildPlaceholderWorld();

            Log.Info("Client", $"Placeholder world ready: {Game1.locations.Count} location(s), " +
                               $"current={Game1.currentLocation?.NameOrUniqueName ?? "<none>"}, " +
                               $"local farmer={Game1.player?.Name}({Game1.player?.UniqueMultiplayerID}).");
        }

        /// <summary>
        /// Creates the local Farm + every map from <c>Data/Locations</c> without buildings/cabins.
        /// The authoritative versions arrive from the server and replace these by name.
        /// </summary>
        private static void BuildPlaceholderWorld()
        {
            // Cabin/Building construction needs Game1.player.team, so create a throw-away farmer first.
            var localPlayer = new Farmer(new FarmerSprite(null), Microsoft.Xna.Framework.Vector2.Zero, 2,
                "ClientProbe", Farmer.initialTools(), isMale: true)
            {
                UniqueMultiplayerID = PlaceholderFarmerId,
                teamRoot = new NetRoot<FarmerTeam>(new FarmerTeam())
            };
            localPlayer.farmName.Value = "HeadlessFarm";
            localPlayer.isCustomized.Value = true;
            localPlayer.stats.DaysPlayed = 1;
            localPlayer.Sprite ??= new FarmerSprite(null);
            GameInternals.SetLocalPlayer(localPlayer);

            Game1.locations.Clear();
            var farm = new Farm("Maps\\" + Farm.getMapNameFromTypeInt(Game1.whichFarm), "Farm");
            Game1.locations.Add(farm);

            Game1.AddLocations();
            Game1.flushLocationLookup();

            // AddLocations() leaves currentLocation on the first generated map; the client must start
            // on the Farm so the server's Farm introduction can repoint currentLocation/player.
            Game1.currentLocation = farm;
            localPlayer.currentLocation = farm;
        }

        /// <summary>Swaps the placeholder farmer for the farmhand assigned by the server.</summary>
        public static void UseFarmhand(Farmer farmhand)
        {
            farmhand.Sprite ??= new FarmerSprite(null);
            GameInternals.SetLocalPlayer(farmhand);

            // Keep GameLocation.farmers in sync: Debris.updateChunks bails out when the current
            // location has no farmers, which is the precondition for client-side magnet movement.
            farmhand.currentLocation = Game1.currentLocation;
            // GameLocation.farmers is a filtered view over farmers' currentLocation, not a
            // mutable list: assigning currentLocation above is the actual sync step.
        }
    }
}
