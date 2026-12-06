#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Serialization;
using System.Threading;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

namespace ValleyRain
{
    /// <summary>
    /// Coordinates multiplayer sleep agreement (<c>ReadySynchronizer</c> "sleep") and executes
    /// the overnight <c>_newDayAfterFade</c> rollover synchronously on the main simulation thread.
    ///
    /// Because <see cref="HeadlessGameServer.receiveMessages"/> and <see cref="HeadlessGameServer.sendMessages"/>
    /// pump Lidgren directly, <c>NewDaySynchronizer.processMessages()</c> keeps network traffic flowing
    /// inside every barrier wait with zero background threads and zero concurrent state access.
    /// </summary>
    internal static class OvernightCoordinator
    {
        private static bool _hostVotedSleep;
        private static long _lastAutoSleepAttemptMs;

        public static bool IsActive { get; private set; }

        public static void Reset()
        {
            _hostVotedSleep = false;
            IsActive = false;
        }

        /// <summary>
        /// Evaluates the "sleep" ready check on each tick. When enabled, all connected
        /// farmhands are in bed and the automated host adds its vote, the day is rolled
        /// over synchronously. <c>Host.AutoSleep = always</c> ends the day at
        /// <c>Host.SleepTime</c> even if nobody went to bed.
        /// </summary>
        public static void EvaluateSleepAndMaybeRollDay(HeadlessGameServer gameServer)
        {
            if (IsActive || Game1.netReady == null || Game1.dedicatedServer == null)
                return;

            string mode = ServerConfig.Current.Host.AutoSleep;

            if (gameServer.ActivePeerCount == 0)
            {
                if (_hostVotedSleep)
                {
                    Game1.netReady.SetLocalReady("sleep", ready: false);
                    _hostVotedSleep = false;
                }
                return;
            }

            if (mode == "off")
            {
                if (_hostVotedSleep)
                {
                    Game1.netReady.SetLocalReady("sleep", ready: false);
                    _hostVotedSleep = false;
                }
                return;
            }

            if (mode == "always" && !Game1.isFestival() &&
                Game1.timeOfDay >= ServerConfig.Current.Host.SleepTime)
            {
                // Avoid retry storms if a rollover fails and in-game time stays late.
                if (Environment.TickCount64 - _lastAutoSleepAttemptMs >= 60_000)
                {
                    _lastAutoSleepAttemptMs = Environment.TickCount64;
                    ForceSleep(gameServer, $"Host.AutoSleep=always, {ServerConfig.Current.Host.SleepTime:0000}");
                }
                return;
            }

            int ready = Game1.netReady.GetNumberReady("sleep");
            int required = Game1.netReady.GetNumberRequired("sleep");

            if (_hostVotedSleep)
            {
                // If a player stepped out of bed and cancelled before lock, withdraw host vote too.
                if (ready < required)
                {
                    Game1.netReady.SetLocalReady("sleep", ready: false);
                    _hostVotedSleep = false;
                    Log.Info("Overnight", $"Farmhand cancelled sleep ({ready}/{required}); host standing by.");
                    return;
                }

                if (!Game1.netReady.IsReady("sleep"))
                    return;

                _hostVotedSleep = false;
                RunOvernightRollover(gameServer);
                return;            }

            bool allFarmhandsReady = ready > 0 && required > 1 && ready >= required - 1;
            if (!allFarmhandsReady || Game1.netReady.IsReady("sleep"))
                return;

            Farmer host = Game1.player;
            host.isInBed.Value = true;
            host.timeWentToBed.Value = Game1.timeOfDay;
            host.Halt();

            Game1.netReady.SetLocalReady("sleep", ready: true);
            _hostVotedSleep = true;
            Log.Info("Overnight", $"All farmhands ready ({ready}/{required - 1}); host voted sleep.");
        }

        /// <summary>
        /// Immediately ends the current day, regardless of whether players went to bed.
        /// Used by <c>/sleep</c> and <c>Host.AutoSleep = always</c>.
        /// </summary>
        public static bool ForceSleep(HeadlessGameServer gameServer, string reason)
        {
            if (IsActive || Game1.dedicatedServer == null)
                return false;

            if (Game1.otherFarmers == null || Game1.otherFarmers.Count == 0)
            {
                Log.Info("Overnight", $"Ignoring forced sleep ({reason}): no players online.");
                return false;
            }

            Log.Info("Overnight", $"Forcing night at {Game1.timeOfDay} ({reason})...");

            Game1.player.isInBed.Value = true;
            Game1.player.timeWentToBed.Value = Game1.timeOfDay;
            Game1.player.Halt();

            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                if (farmer == null)
                    continue;

                farmer.isInBed.Value = true;
                farmer.timeWentToBed.Value = Game1.timeOfDay;
                farmer.Halt();
            }

            _hostVotedSleep = false;
            try
            {
                // Mirror the normal path: the host must also be flagged ready before the
                // NewDay barriers can complete.
                Game1.netReady?.SetLocalReady("sleep", ready: true);
            }
            catch (Exception ex)
            {
                Log.Warn("Overnight", $"Could not mark the host ready for sleep: {ex.Message}");
            }

            RunOvernightRollover(gameServer, forced: true);
            return true;
        }

        private static void RunOvernightRollover(HeadlessGameServer gameServer, bool forced = false)
        {
            ServerEvents.RaiseDayEnding(new DayEndingEventArgs
            {
                Year = Game1.year,
                Season = Game1.currentSeason,
                DayOfMonth = Game1.dayOfMonth,
                Forced = forced
            });

            Log.Info("Overnight", $"Starting day rollover from Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} ({Game1.timeOfDay})...");
            IsActive = true;
            uint daysPlayedBefore = Game1.stats.DaysPlayed;

            try
            {
                PinOnlineFarmhandSleepSpots();
                PrepareEndOfNightMenuPlaceholder();
                GameInternals.SetHasDedicatedHost(Game1.player.team, true);

                Log.Debug("Overnight", "Calling Game1.NewDay(0)...");
                Game1.NewDay(0f);
                Log.Debug("Overnight", $"Game1.NewDay returned (newDaySync instance={Game1.newDaySync?.hasInstance()}, " +
                    $"started={Game1.newDaySync?.hasStarted()}); entering _newDayAfterFade coroutine.");

                IEnumerator<int> coroutine = GameInternals.StartOvernightCoroutine();
                int steps = 0;
                while (coroutine.MoveNext())
                {
                    steps++;
                    if (steps <= 3 || steps % 300 == 0)
                    {
                        Log.Debug("Overnight", $"Coroutine step {steps}: instance={Game1.newDaySync?.hasInstance()} " +
                            $"started={Game1.newDaySync?.hasStarted()} readyForSave={Game1.newDaySync?.readyForSave()} " +
                            $"saved={Game1.newDaySync?.hasSaved()} finished={Game1.newDaySync?.hasFinished()} " +
                            $"farmers={Game1.otherFarmers.Count}");
                    }
                }
                Log.Debug("Overnight", $"Coroutine finished after {steps} step(s).");

                // Re-send canonical AlwaysActive roots so any overnight building upgrades / crops / shipping
                // resets are guaranteed identical across all connected clients.
                gameServer.ResyncAlwaysActiveLocationsToAllPeers("overnight");

                if (Game1.newDaySync != null && Game1.newDaySync.hasInstance())
                {
                    if (!Game1.newDaySync.hasSaved())
                    {
                        PollStageUntilReady(gameServer, () => Game1.newDaySync.readyForSave(), "ready_for_save", timeoutMs: 45000);
                        SaveManager.WriteWorldSave();
                        Game1.newDaySync.flagSaved();
                    }

                    if (!Game1.newDaySync.hasFinished())
                    {
                        PollStageUntilReady(gameServer, () => Game1.newDaySync.readyForFinish(), "wakeup", timeoutMs: 45000);
                        Game1.newDaySync.finish();
                    }

                    Game1.newDaySync.destroy();
                }

                Game1.showingEndOfNightStuff = false;
                Game1.activeClickableMenu = null;
                Game1.player.isInBed.Value = false;

                if (Game1.stats.DaysPlayed != daysPlayedBefore)
                {
                    Game1.timeOfDay = 600;
                    HeadlessEventCoordinator.SyncForCurrentDay();
                    Game1.netWorldState.Value.UpdateFromGame1();
                    // Flush final morning state (including FarmerTeam money from Shipping Bin!) to all peers.
                    GameInternals.Multiplayer.UpdateLate(forceSync: true);
                    ServerEvents.RaiseDayStarted(new DayStartedEventArgs
                    {
                        Year = Game1.year,
                        Season = Game1.currentSeason,
                        DayOfMonth = Game1.dayOfMonth
                    });
                }

                WorldManager.LogWorldSnapshot("morning", force: true);
                Log.Info("Overnight", $"Rollover complete -> Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} 06:00 (Money={Game1.player.team.money.Value}g).");
            }
            catch (Exception ex)
            {
                Log.Error("Overnight", $"Rollover failed", ex);
            }
            finally
            {
                Game1.newDay = false;
                IsActive = false;
            }
        }


        private static void PollStageUntilReady(HeadlessGameServer gameServer, Func<bool> poll, string stageName, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (poll())
                    return;

                // If all players disconnected mid-save/wakeup, unblock immediately.
                if (Game1.otherFarmers.Count == 0)
                    return;

                Thread.Sleep(16);
            }

            Log.Warn("Overnight", $"Timed out after {timeoutMs}ms waiting for '{stageName}'; proceeding.");
        }

        private static void PinOnlineFarmhandSleepSpots()
        {
            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                string? locName = farmer.currentLocation?.NameOrUniqueName;
                if (string.IsNullOrEmpty(locName))
                    continue;

                farmer.lastSleepLocation.Value = locName;
                farmer.lastSleepPoint.Value = new Point(
                    (int)(farmer.Position.X / 64f),
                    (int)(farmer.Position.Y / 64f));
            }
        }

        private static void PrepareEndOfNightMenuPlaceholder()
        {
            Game1.endOfNightMenus ??= new Stack<IClickableMenu>();
            Game1.endOfNightMenus.Clear();
            var placeholder = (SaveGameMenu)FormatterServices.GetUninitializedObject(typeof(SaveGameMenu));
            Game1.endOfNightMenus.Push(placeholder);
        }
    }
}
