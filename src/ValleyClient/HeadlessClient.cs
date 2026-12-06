#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using ValleyRain;
using ValleyRain.Cli;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Network;

namespace ValleyClient
{
    /// <summary>
    /// Real-protocol (Lidgren) headless client. Inbound/outbound packet handling is vanilla
    /// <see cref="Client"/> logic; only <see cref="Client.setUpGame"/> is replaced, because the
    /// retail version touches music, menus, character customization and UI that don't exist headless.
    /// </summary>
    internal sealed class HeadlessClient : LidgrenClient
    {
        private readonly HashSet<string> _loggedTickErrors = new();

        public HeadlessClient(string address)
            : base(address)
        {
        }

        public bool ReadyToPlay => readyToPlay;
        public bool TimedOut => timedOut;
        public bool HasHandshaked => hasHandshaked;
        public string? ConnectionMessage => connectionMessage;
        public List<Farmer>? AvailableFarmhands => availableFarmhands;

        /// <summary>
        /// Headless replacement for the retail <c>Client.setUpGame</c>: everything that makes the
        /// joined world playable, minus audio/menus/character customization.
        /// </summary>
        protected override void setUpGame()
        {
            Game1.flushLocationLookup();
            Game1.gameMode = 3;
            Game1.multiplayerMode = 1;
            Game1.client = this;
            readyToPlay = true;

            Game1.currentLocation ??= Game1.getLocationFromName("Farm") ?? Game1.getFarm();
            if (Game1.currentLocation != null)
            {
                Safe("currentLocation.updateSeasonalTileSheets", () => Game1.currentLocation.updateSeasonalTileSheets());
                Safe("currentLocation.resetForPlayerEntry", () => Game1.currentLocation.resetForPlayerEntry());
            }

            if (Game1.player != null)
            {
                Safe("player.sleptInTemporaryBed", () => Game1.player.sleptInTemporaryBed.Value = false);
                if (Game1.currentLocation != null && Game1.player.currentLocation != Game1.currentLocation)
                    Safe("player.currentLocation", () => Game1.player.currentLocation = Game1.currentLocation);
                Safe("player.forceCanMove", () => Game1.player.forceCanMove());
                Safe("player.viewingLocation", () => Game1.player.viewingLocation.Value = null);
            }

            Log.Info("Client", $"Joined world: farmer={Game1.player?.Name}({Game1.player?.UniqueMultiplayerID}) " +
                               $"location={Game1.currentLocation?.NameOrUniqueName ?? "<none>"} " +
                               $"locations={Game1.locations.Count} host={Game1.serverHost?.Value?.Name ?? "<none>"} " +
                               $"date=Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} {Game1.timeOfDay}");
        }

        /// <summary>Runs one client simulation tick, mirroring <c>Game1.Update</c>'s multiplayer path.</summary>
        public void Tick(GameTime time)
        {
            Game1.ticks++;
            Game1.currentGameTime = time;

            Multiplayer mp = GameInternals.Multiplayer;
            Safe("multiplayer.UpdateEarly", () => mp.UpdateEarly());

            // Vanilla Game1.Update drives nightly NewDaySync barriers here. Without this the
            // server waits for the client's acknowledgements and times out after 45 seconds.
            if (Game1.newDaySync != null && Game1.newDaySync.hasInstance() && !Game1.newDaySync.hasFinished())
                Safe("newDaySync.processMessages", () => Game1.newDaySync.processMessages());

            if (Game1.currentLocation != null)
            {
                // Game1.Update() clears this once per frame; without it GameLocation.UpdateWhenCurrentLocation
                // returns immediately and debris/temporary sprites/terrain features never tick.
                Safe("currentLocation.wasUpdated", () => Game1.currentLocation!.wasUpdated = false);
                Safe("currentLocation.UpdateWhenCurrentLocation",
                    () => Game1.currentLocation!.UpdateWhenCurrentLocation(time));
            }

            Safe("multiplayer.UpdateLate", () => mp.UpdateLate());
        }

        public void SendChat(string text)
        {
            GameInternals.Multiplayer.sendChatMessage(
                LocalizedContentManager.LanguageCode.en, text, Multiplayer.AllPlayers);
        }

        /// <summary>Drains inbound packets without advancing the world (used while joining).</summary>
        public void Poll() => receiveMessages();

        /// <summary>
        /// Warps the farmhand to a location that exists on both sides (used to normalize the state
        /// after joining). Replicates vanilla <c>Game1.notifyServerOfWarp</c> (Message 5) without the
        /// retail fade/viewport machinery, which needs a real <c>Game1.Update</c>.
        /// </summary>
        public bool WarpTo(string locationName, Point tile)
        {
            GameLocation? target = Game1.getLocationFromName(locationName) ?? Game1.getFarm();
            if (target == null)
                return false;

            if (Game1.currentLocation != target)
            {
                Game1.currentLocation = target;
                Safe("target.updateSeasonalTileSheets", () => target.updateSeasonalTileSheets());
            }

            Safe("target.resetForPlayerEntry", () => target.resetForPlayerEntry());
            Game1.player.currentLocation = target;

            int spriteHeight = Game1.player.Sprite?.getHeight() ?? 32;
            Game1.player.Position = new Vector2(tile.X * 64f, tile.Y * 64f - (spriteHeight - 32) + 16f);

            // flags: 8 = facing up, 0x20 = facing down, 0x10 = right, 0x40 = left (no needsLocationInfo).
            byte flags = 0x20;
            sendMessage(5, (short)tile.X, (short)tile.Y, target.NameOrUniqueName, flags);

            Log.Info("Client", $"Warped to '{target.NameOrUniqueName}' at tile ({tile.X},{tile.Y}) " +
                               $"position={Game1.player.Position} (Message 5 sent).");
            return true;
        }

        private void Safe(string label, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                if (_loggedTickErrors.Add(label + "|" + ex.Message))
                    Log.Warn("Client", $"{label} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
