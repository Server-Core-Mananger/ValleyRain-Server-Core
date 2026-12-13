#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using ValleyRain.Cli.Tui;
using ValleyRain.Smapi;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;

namespace ValleyRain
{
    /// <summary>
    /// Authoritative 60Hz dedicated-server simulation tick loop.
    /// Pauses world time when zero active farmhands are online, advances ten-minute intervals
    /// when inhabited, updates all locations, arbitrates <see cref="FarmerTeam"/> locks/events,
    /// completes headless host warps requested by <c>DedicatedServer</c>, and flushes Netcode deltas.
    /// </summary>
    internal static class SimulationLoop
    {
        private const long MsPerTick = 16;

        private static long _clockAccumulatorMs;
        private static long _totalSimulationMs;
        private static bool _discardNextElapsed;
        private static int _lastLoggedTimeOfDay = 600;
        private static long _lastSnapshotMs;
        private static long _lastTuiCaptureMs;
        private static readonly Dictionary<string, string> _loggedLocationErrors = new();
        private static readonly Dictionary<string, string> _loggedTenMinErrors = new();
        private static readonly Dictionary<long, string> _loggedFarmerErrors = new();
        private static readonly Dictionary<long, long> _locationMismatchSinceMs = new();
        private const long LocationMismatchGraceMs = 1500;
        private static readonly ConditionalWeakTable<Debris, DebrisLockTracker> _debrisLocks = new();
        private static readonly ConditionalWeakTable<Debris, object> _initializedMovingYDebris = new();
        private static readonly Dictionary<long, string> _lastPlayerLocations = new();
        private static int _lastTeamMoney = -1;
        private static int _consecutiveTickFailures;
        private static long _lastAutoSaveMs = -1;
        private static int _lastFarmBuildingCount = -1;

        /// <summary>When true the world clock is frozen even while players are online.</summary>
        public static bool TimePaused { get; set; }

        private static long _tickCount;
        private static double _lastTickMs;
        private static double _tickMsTotal;
        private static long _slowTickCount;
        private static double _slowTickMaxMs;
        private static long _lastDiagSummaryMs;
        private static int _budgetStrikes;
        private static bool _degraded;
        private static long _lastNetSampleMs;

        /// <summary>Completed simulation ticks since start (for metrics).</summary>
        public static long TickCount => _tickCount;

        /// <summary>Wall-clock duration of the most recent tick in milliseconds.</summary>
        public static double LastTickMs => _lastTickMs;

        /// <summary>Mean tick duration since start in milliseconds.</summary>
        public static double AverageTickMs => _tickCount == 0 ? 0 : _tickMsTotal / _tickCount;

        /// <summary>Number of ticks that exceeded <c>Diagnostics.SlowTickMs</c>.</summary>
        public static long SlowTickCount => _slowTickCount;

        private sealed class DebrisLockTracker
        {
            public long TargetFarmerId;
            public int LastChunkCount;
            public long LockedSinceMs;
        }

        public static void NotifyFirstPlayerJoined()
        {
            _discardNextElapsed = true;
            Log.Info("Clock", $"Resumed at {Game1.timeOfDay} (first player joined).");
        }

        public static void NotifyLastPlayerLeft()
        {
            _clockAccumulatorMs = 0;
            Log.Info("Clock", $"Paused at {Game1.timeOfDay} (no active players online).");
        }

        /// <summary>
        /// Drops the pending clock accumulator after a jump performed outside the loop
        /// (post-festival skip, overnight rollover), so time never double-advances.
        /// </summary>
        public static void ResetClockAccumulator()
        {
            _clockAccumulatorMs = 0;
            _lastLoggedTimeOfDay = Game1.timeOfDay;
        }

        public static void RunUntilShutdown(HeadlessGameServer gameServer, CancellationToken shutdownToken)
        {
            var stopwatch = Stopwatch.StartNew();
            long lastTickMs = stopwatch.ElapsedMilliseconds;
            _lastLoggedTimeOfDay = Game1.timeOfDay;
            _lastPlayerLocations.Clear();
            _lastTeamMoney = Game1.player?.team?.money.Value ?? 0;
            _lastDiagSummaryMs = 0;
            Log.Info("Clock", "Paused: waiting for players to join.");

            while (!shutdownToken.IsCancellationRequested)
            {
                // Execute queued operator console commands on the authoritative simulation thread.
                Program.PumpConsoleCommands();

                long nowMs = stopwatch.ElapsedMilliseconds;

                // Scheduled world snapshots (only meaningful once the world is loaded).
                try { BackupManager.Tick(gameServer.ActivePeerCount, nowMs); } catch { }
                try { MaintenanceScheduler.Tick(); } catch (Exception ex) { Log.Warn("Maintenance", $"定时维护检查失败：{ex.Message}"); }
                try { MetricsHistory.Tick(nowMs); } catch { }
                try { MaybeAutoSave(nowMs); } catch (Exception ex) { Log.Warn("Save", $"自动存档失败：{ex.Message}"); }

                if (nowMs - lastTickMs >= MsPerTick)
                {
                    long elapsedMs = nowMs - lastTickMs;
                    lastTickMs = nowMs;
                    long tickStart = Stopwatch.GetTimestamp();
                    try
                    {
                        StepSimulationTick(gameServer, elapsedMs, nowMs);
                        _consecutiveTickFailures = 0;
                        double tickMs = (Stopwatch.GetTimestamp() - tickStart) * 1000.0 / Stopwatch.Frequency;
                        RecordTickTiming(tickMs, nowMs);
                    }
                    catch (Exception ex)
                    {
                        _consecutiveTickFailures++;
                        Log.Error("Simulation", $"Simulation tick failed ({_consecutiveTickFailures} consecutive)", ex);
                        if (_consecutiveTickFailures >= 5)
                        {
                            Log.Fatal("Simulation", "Too many consecutive simulation failures; shutting down to avoid an inconsistent world.");
                            Program.RequestGracefulShutdown("repeated simulation tick failures");
                        }
                        else
                        {
                            Thread.Sleep(50);
                        }
                    }
                }
                else
                {
                    // Drain incoming packets promptly even between 16ms ticks for low handshake latency.
                    gameServer.receiveMessages();
                    Thread.Sleep(1);
                }
            }
        }

        /// <summary>Periodic autosave while players are online; the commit itself is asynchronous.</summary>
        private static void MaybeAutoSave(long nowMs)
        {
            int minutes = ServerConfig.Current.Simulation.AutosaveMinutes;
            if (minutes <= 0)
            {
                _lastAutoSaveMs = nowMs;
                return;
            }

            if (_lastAutoSaveMs < 0)
            {
                _lastAutoSaveMs = nowMs;
                return;
            }

            if (nowMs - _lastAutoSaveMs < minutes * 60_000L)
                return;

            // No players means the clock is paused and the world cannot change.
            if ((Program.ActiveServer?.ActivePeerCount ?? 0) <= 0)
            {
                _lastAutoSaveMs = nowMs;
                return;
            }

            _lastAutoSaveMs = nowMs;
            if (SaveManager.WriteWorldSaveAsync())
                Log.Info("Save", $"自动存档已暂存（每 {minutes} 分钟），后台写入中。");
            else
                Log.Warn("Save", "自动存档失败，详见日志。");
        }

        private static void RecordTickTiming(double tickMs, long nowMs)
        {
            _tickCount++;
            _lastTickMs = tickMs;
            _tickMsTotal += tickMs;

            ServerConfig.DiagnosticsSection diagnostics = ServerConfig.Current.Diagnostics;
            int slowMs = diagnostics.SlowTickMs;
            if (slowMs > 0 && tickMs >= slowMs)
            {
                _slowTickCount++;
                if (tickMs > _slowTickMaxMs)
                    _slowTickMaxMs = tickMs;
                Log.Warn("Diagnostics",
                    $"慢 tick：{tickMs:F1} ms（阈值 {slowMs} ms，玩家 {Game1.server?.connectionsCount ?? 0}）。");
            }

            TickProfiler.ReportSlowTick(tickMs, nowMs, slowMs);

            int budgetMs = diagnostics.TickBudgetMs;
            if (budgetMs > 0)
            {
                if (tickMs > budgetMs)
                    _budgetStrikes = Math.Min(_budgetStrikes + 1, 1000);
                else
                    _budgetStrikes = Math.Max(0, _budgetStrikes - 1);

                bool shouldDegrade = diagnostics.DegradeUnderLoad && _budgetStrikes >= 3;
                if (shouldDegrade != _degraded)
                {
                    _degraded = shouldDegrade;
                    if (shouldDegrade)
                        Log.Warn("Diagnostics",
                            $"tick 连续超出预算 {budgetMs} ms，进入降载模式（降低快照/TUI 频率，隔帧更新空闲地图）。");
                    else
                        Log.Info("Diagnostics", "tick 已回到预算内，退出降载模式。");
                }
            }
            else
            {
                _degraded = false;
            }

            int summarySeconds = diagnostics.SummarySeconds;
            if (summarySeconds > 0 && nowMs - _lastDiagSummaryMs >= summarySeconds * 1000L)
            {
                _lastDiagSummaryMs = nowMs;
                double average = _tickCount == 0 ? 0 : _tickMsTotal / _tickCount;
                Log.Info("Diagnostics",
                    $"tick 统计：共 {_tickCount}，平均 {average:F2} ms，最近 {_lastTickMs:F2} ms，" +
                    $"慢 tick {_slowTickCount}（最大 {_slowTickMaxMs:F1} ms）。");
            }
        }

        private static void StepSimulationTick(HeadlessGameServer gameServer, long elapsedMs, long nowMs)
        {
            Game1.ticks++;
            TickProfiler.Begin();
            TickProfiler.Start("net.early");
            _totalSimulationMs += elapsedMs;
            var simTime = new GameTime(
                TimeSpan.FromMilliseconds(_totalSimulationMs),
                TimeSpan.FromMilliseconds(elapsedMs));
            Game1.currentGameTime = simTime;

            Multiplayer mp = GameInternals.Multiplayer;

            // 1. Receive packets, tick all NetRoots, and prune disconnected farmers (running root.Disconnect(id)!).
            mp.UpdateEarly();
            TickProfiler.Stop();
            TickProfiler.Start("farmers");

            // 1.5. CRITICAL: Advance remote farmers (enables NetPosition dead-reckoning extrapolation when clients
            //      walk in straight lines, updates currentLocationRef, MagneticRadius buffs/rings, and tool NetEvents!).
            UpdateOnlineFarmers(simTime, nowMs);
            TrackPlayerEvents();
            TickProfiler.Stop();
            TickProfiler.Start("clock");

            // 2. Advance world clock ONLY while at least one authenticated farmhand is online,
            //    the operator has not paused time manually, no festival/wedding/overnight transition
            //    is active, and world time is not already capped at 02:00.
            if (ShouldAdvanceClock(gameServer))
            {
                if (_discardNextElapsed)
                {
                    _discardNextElapsed = false;
                }
                else
                {
                    AdvanceGameClock(elapsedMs);
                }
            }

            if (Game1.timeOfDay != _lastLoggedTimeOfDay)
            {
                Log.Debug("Clock", $"Time advanced: {_lastLoggedTimeOfDay} -> {Game1.timeOfDay}");
                _lastLoggedTimeOfDay = Game1.timeOfDay;
                ServerEvents.RaiseTimeChanged(new TimeChangedEventArgs
                {
                    TimeOfDay = Game1.timeOfDay,
                    Year = Game1.year,
                    Season = Game1.currentSeason,
                    DayOfMonth = Game1.dayOfMonth
                });
            }

            Game1.netWorldState.Value.UpdateFromGame1();
            TickProfiler.Stop();
            TickProfiler.Start("locations");

            // 3. Update locations (assigns debris magnetic targets on master game, updates machines/NPCs/monsters).
            UpdateAllLocations(simTime, nowMs, _degraded);
            TickProfiler.Stop();
            TickProfiler.Start("team");

            // 4. Update FarmerTeam (CRITICAL: arbitrates buildLock, demolishLock, globalInventoryMutexes,
            //    ordersBoardMutex, chestHit, and polls building/horse/nut/mail NetEvents, plus netReady.Update()!).
            GameInternals.SetHasDedicatedHost(Game1.player.team, true);
            Game1.player.team.Update();

            // 4.5. If a farmhand built or demolished a building on Farm (for example a new Cabin at
            //      Robin's shop), register an unclaimed farmhand slot right away so a new player can
            //      join without restarting the server.
            Farm? farm = Game1.getFarm();
            if (farm != null && farm.buildings.Count != _lastFarmBuildingCount)
            {
                _lastFarmBuildingCount = farm.buildings.Count;
                WorldManager.EnsureUnclaimedSlotsForEmptyCabins(farm);
                Game1.netWorldState.Value.UpdateFromGame1();
            }
            TickProfiler.Stop();
            TickProfiler.Start("events");

            // 5. Coordinate headless festivals (festivalStart / MainEvent / JudgeGrange / festivalEnd)
            //    and host-precondition story events (DedicatedServer warp events, BroadcastEvent, eventOver).
            HeadlessEventCoordinator.Tick(gameServer, simTime);

            // 6. Check if all online farmhands are ready to sleep and run synchronous overnight rollover if locked.
            OvernightCoordinator.EvaluateSleepAndMaybeRollDay(gameServer);
            TickProfiler.Stop();
            TickProfiler.Start("network");

            // 7. Broadcast dirty Farmer, FarmerTeam (Message 13!), GameLocation (Message 6),
            //    and NetWorldState (Message 12) deltas, and flush outbound queues.
            mp.UpdateLate();

            // 6.5. Run plugin interval jobs (they are already gated to the simulation thread).
            Program.DrainMainThreadTasks();
            PluginScheduler.Tick();
            PluginChestMenus.Tick();
            PluginGameWatcher.Tick(nowMs);
            GameEventWatcher.Tick(nowMs);
            PluginTickBus.Tick(nowMs);
            SmapiModHost.Tick(nowMs);
            SmapiModMarket.Tick(nowMs);
            AccessControl.Tick(gameServer, nowMs);

            // 6.6. Publish an immutable player/status snapshot for the dashboard.
            long tuiInterval = _degraded ? 1000 : 250;
            if (TuiApp.IsActive && nowMs - _lastTuiCaptureMs >= tuiInterval)
            {
                _lastTuiCaptureMs = nowMs;
                TuiData.Capture(gameServer, nowMs);
            }

            long snapshotInterval = _degraded ? 15000 : 5000;
            if (nowMs - _lastSnapshotMs >= snapshotInterval)
            {
                _lastSnapshotMs = nowMs;
                WorldManager.LogWorldSnapshot("tick");
            }

            if (nowMs - _lastNetSampleMs >= 5000)
            {
                _lastNetSampleMs = nowMs;
                gameServer.SampleBandwidth(nowMs);
            }

            TickProfiler.Stop();
        }

        private static bool ShouldAdvanceClock(HeadlessGameServer gameServer)
        {
            if (TimePaused || gameServer.ActivePeerCount <= 0)
                return false;

            // Overnight rollover and festivals drive the clock themselves (festival scripts jump to
            // 22:00/24:00, the rollover resets to 06:00), so the tick loop must stay out of the way.
            if (OvernightCoordinator.IsActive || Game1.isFestival())
                return false;

            return !(Game1.CurrentEvent?.isWedding ?? false);
        }

        private static void AdvanceGameClock(long elapsedMs)
        {
            // 02:00 is the vanilla hard stop; never accumulate past it or time would overflow the day.
            if (Game1.timeOfDay >= 2600)
            {
                _clockAccumulatorMs = 0;
                return;
            }

            long msPerTenMinutes = ServerConfig.Current.Simulation.MillisecondsPerTenMinutes;
            _clockAccumulatorMs += elapsedMs;

            while (_clockAccumulatorMs >= msPerTenMinutes && Game1.timeOfDay < 2600)
            {
                _clockAccumulatorMs -= msPerTenMinutes;

                int minutes = Game1.timeOfDay % 100 + 10;
                int hours = Game1.timeOfDay / 100;
                if (minutes >= 60)
                {
                    hours++;
                    minutes -= 60;
                }
                Game1.timeOfDay = Math.Min(hours * 100 + minutes, 2600);
                if (Game1.timeOfDay >= 2600)
                    _clockAccumulatorMs = 0;

                RunTenMinuteWorldUpdate();
            }
        }

        private static void RunTenMinuteWorldUpdate()
        {
            // Storms only produce lightning when the tick loop performs the vanilla update; without
            // this the server never damages crops/objects and clients see a silent thunderstorm.
            if (Game1.isLightning && Game1.timeOfDay < 2400)
            {
                try
                {
                    Utility.performLightningUpdate(Game1.timeOfDay);
                }
                catch (Exception ex)
                {
                    if (!_loggedTenMinErrors.TryGetValue("Lightning", out string? previous) || previous != ex.Message)
                    {
                        _loggedTenMinErrors["Lightning"] = ex.Message;
                        Log.Warn("Clock", $"performLightningUpdate({Game1.timeOfDay}) failed: {ex.Message}");
                    }
                }
            }

            foreach (GameLocation? location in Game1.locations)
            {
                if (location == null)
                    continue;

                try
                {
                    location.performTenMinuteUpdate(Game1.timeOfDay);
                    location.timeUpdate(10);
                }
                catch (Exception ex)
                {
                    string key = location.NameOrUniqueName;
                    if (!_loggedTenMinErrors.TryGetValue(key, out string? prev) || prev != ex.Message)
                    {
                        _loggedTenMinErrors[key] = ex.Message;
                        Log.Warn("Clock", $"{key}: {ex.Message}");
                    }
                }
            }

            try { MineShaft.UpdateMines10Minutes(Game1.timeOfDay); } catch { }
            try { VolcanoDungeon.UpdateLevels10Minutes(Game1.timeOfDay); } catch { }
        }

        /// <summary>
        /// Raises <see cref="ServerEvents.PlayerLocationChanged"/> when a farmhand walks onto a
        /// different map, and <see cref="ServerEvents.MoneyChanged"/> when the shared wallet
        /// changes. Both events are cheap and only fire on actual changes.
        /// </summary>
        private static void TrackPlayerEvents()
        {
            try
            {
                var seen = new HashSet<long>();
                if (Game1.otherFarmers != null)
                {
                    foreach (KeyValuePair<long, Farmer> pair in Game1.otherFarmers)
                    {
                        Farmer? farmer = pair.Value;
                        if (farmer == null)
                            continue;

                        long id = farmer.UniqueMultiplayerID;
                        seen.Add(id);
                        string location = farmer.currentLocation?.NameOrUniqueName ?? "";
                        if (location.Length == 0)
                            continue;

                        if (!_lastPlayerLocations.TryGetValue(id, out string? previous))
                        {
                            _lastPlayerLocations[id] = location;
                            continue;
                        }

                        if (string.Equals(previous, location, StringComparison.Ordinal))
                            continue;

                        _lastPlayerLocations[id] = location;
                        Vector2 tile = farmer.Tile;
                        ServerEvents.RaisePlayerLocationChanged(new PlayerLocationChangedEventArgs
                        {
                            PlayerName = farmer.Name,
                            PlayerId = id,
                            FromLocation = previous,
                            ToLocation = location,
                            TileX = (int)tile.X,
                            TileY = (int)tile.Y
                        });
                    }
                }

                foreach (long id in _lastPlayerLocations.Keys.Where(id => !seen.Contains(id)).ToArray())
                    _lastPlayerLocations.Remove(id);

                int money = Game1.player?.team?.money.Value ?? 0;
                if (_lastTeamMoney >= 0 && money != _lastTeamMoney)
                {
                    ServerEvents.RaiseMoneyChanged(new MoneyChangedEventArgs
                    {
                        OldMoney = _lastTeamMoney,
                        NewMoney = money
                    });
                }
                _lastTeamMoney = money;
            }
            catch (Exception ex)
            {
                Log.Debug("Plugins", $"Player event tracking skipped: {ex.Message}");
            }
        }

        private static void UpdateOnlineFarmers(GameTime simTime, long nowMs)
        {
            if (Game1.otherFarmers == null)
                return;

            foreach (KeyValuePair<long, Farmer> kvp in Game1.otherFarmers)
            {
                Farmer? farmer = kvp.Value;
                if (farmer == null || kvp.Key == Game1.player.UniqueMultiplayerID)
                    continue;

                try
                {
                    farmer.Sprite ??= new FarmerSprite(null);
                    farmer.currentLocation ??= Game1.getLocationFromName(farmer.homeLocation.Value) ?? Game1.getFarm();
                    farmer.UpdateIfOtherPlayer(simTime);
                    RepairFarmerLocation(farmer, kvp.Key, nowMs);
                }
                catch (Exception ex)
                {
                    if (!_loggedFarmerErrors.TryGetValue(kvp.Key, out string? prev) || prev != ex.Message)
                    {
                        _loggedFarmerErrors[kvp.Key] = ex.Message;
                        Log.Warn("FarmerUpdate", $"Farmer {kvp.Key} ({farmer.Name}): {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Repairs a stale <see cref="Farmer.currentLocation"/>.
        ///
        /// <c>Character.currentLocation</c> is a <c>NetLocationRef</c> (a synced net field), so the
        /// value is written by the owning client. A warp notification can be lost or a delta can be
        /// rejected by netcode conflict resolution, leaving the server convinced the farmer is still
        /// on the previous map while the reported tile is already on a different one (seen as
        /// "who" listing a cabin while the farmer walks the farm). That breaks debris magnet
        /// targeting, monster aggro and sleep tracking, so heal it by matching the tile.
        ///
        /// A mismatch must persist for <see cref="LocationMismatchGraceMs"/> so the short window
        /// between a client's fade-out position update and its warp packet is not misread.
        /// </summary>
        private static void RepairFarmerLocation(Farmer farmer, long farmerId, long nowMs)
        {
            GameLocation? current = farmer.currentLocation;
            Vector2 tile = farmer.Tile;

            if (current != null && IsTileOnMap(current, tile))
            {
                _locationMismatchSinceMs.Remove(farmerId);
                return;
            }

            if (!_locationMismatchSinceMs.TryGetValue(farmerId, out long since))
            {
                if (_locationMismatchSinceMs.Count > 128)
                    _locationMismatchSinceMs.Clear();
                _locationMismatchSinceMs[farmerId] = nowMs;
                return;
            }

            if (nowMs - since < LocationMismatchGraceMs)
                return;

            _locationMismatchSinceMs.Remove(farmerId);

            GameLocation? match = FindLocationForTile(tile, current);
            if (match == null)
                return;

            string previous = current?.NameOrUniqueName ?? "<none>";
            farmer.currentLocation = match;
            Log.Warn("Location", $"Corrected map for '{farmer.Name}': {previous} -> {match.NameOrUniqueName} (tile {tile.X:0},{tile.Y:0}).");
        }

        private static bool IsTileOnMap(GameLocation location, Vector2 tile)
        {
            try
            {
                return location.isTileOnMap(tile);
            }
            catch
            {
                // Unknown map state: never move a farmer on a guess.
                return true;
            }
        }

        /// <summary>
        /// Picks the location a farmer must be in for <paramref name="tile"/> to exist there.
        /// Farm is preferred when leaving a building interior (cabins, farmhouse, sheds), which is
        /// exactly the case where the stale value usually points at the interior.
        /// </summary>
        private static GameLocation? FindLocationForTile(Vector2 tile, GameLocation? current)
        {
            var matches = new List<GameLocation>();
            GameLocation? farm = null;

            try
            {
                farm = Game1.getFarm();
            }
            catch
            {
            }

            try
            {
                Utility.ForEachLocation(location =>
                {
                    if (location != null && location != farm && IsTileOnMap(location, tile))
                        matches.Add(location);
                    return true;
                }, includeInteriors: true, includeGenerated: true);
            }
            catch
            {
            }

            bool currentIsInterior = false;
            try { currentIsInterior = current?.isStructure.Value ?? false; } catch { }

            bool farmMatches = farm != null && IsTileOnMap(farm!, tile);

            if (farmMatches && (currentIsInterior || matches.Count == 0))
                return farm;

            if (matches.Count == 1)
                return matches[0];

            // Ambiguous (a large map bounds-checked several locations): keep the current value.
            return null;
        }

        private static void UpdateAllLocations(GameTime simTime, long nowMs, bool degraded)
        {
            Utility.ForEachLocation(location =>
            {
                if (location == null)
                    return true;

                try
                {
                    bool hasFarmers = location.farmers.Any();
                    if (hasFarmers)
                    {
                        if (location.debris.Count > 0)
                            ReconcileDebrisStateAndTargets(location, nowMs);
                        location.UpdateWhenCurrentLocation(simTime);
                    }

                    // Under load, update farmer-less maps on alternating ticks only.
                    if (!degraded || hasFarmers || (Game1.ticks & 1) == 0)
                        location.updateEvenIfFarmerIsntHere(simTime);
                }
                catch (Exception ex)
                {
                    string key = location.NameOrUniqueName;
                    if (!_loggedLocationErrors.TryGetValue(key, out string? prev) || prev != ex.Message)
                    {
                        _loggedLocationErrors[key] = ex.Message;
                        Log.Warn("Location", $"{key}: {ex.Message}");
                    }
                }
                return true;
            }, includeInteriors: true, includeGenerated: true);
        }

        /// <summary>
        /// Reconciles headless-server <see cref="Debris"/> physics &amp; magnet locks:
        /// 1. Restores <c>Debris.movingFinalYLevel = true</c> when <c>netChunkFinalYTarget &lt; netChunkFinalYLevel</c>
        ///    (compensating for an upstream Stardew 1.6 omission where <c>movingFinalYLevel</c> is not a NetField,
        ///    which otherwise drops downward-broken stone/wood ~96px lower on the server than on the client!).
        /// 2. Marks <c>Chunk.bounces = 3</c> once a client chunk has settled so server gravity doesn't re-accelerate it.
        /// 3. Releases stale out-of-range or stuck <c>Debris.player</c> locks so nearby clients always receive a dirty
        ///    <c>NetFarmerRef</c> assignment.
        /// </summary>
        private static void ReconcileDebrisStateAndTargets(GameLocation location, long nowMs)
        {
            foreach (Debris d in location.debris)
            {
                if (d == null || d.Chunks.Count == 0)
                    continue;

                // Fix A: Restore non-Netcode movingFinalYLevel when client broke stone/tree from above (FacingDirection=2).
                if (!_initializedMovingYDebris.TryGetValue(d, out _))
                {
                    _initializedMovingYDebris.Add(d, new object());
                    if (!d.movingFinalYLevel && d.chunkFinalYTarget > 0 && d.chunkFinalYLevel > d.chunkFinalYTarget)
                    {
                        d.movingFinalYLevel = true;
                    }
                }

                // Fix B: Prevent server from re-applying -0.4f gravity to chunks that already settled on the client.
                int maxBounces = d.floppingFish.Value ? 65 : 2;
                foreach (Chunk chunk in d.Chunks)
                {
                    if (chunk != null &&
                        chunk.bounces <= maxBounces &&
                        chunk.hasPassedRestingLineOnce.Value &&
                        Math.Abs(chunk.xVelocity.Value) < 0.01f &&
                        Math.Abs(chunk.yVelocity.Value) < 0.01f)
                    {
                        chunk.bounces = maxBounces + 1;
                    }
                }

                if (!d.chunksMoveTowardPlayer || d.isEssentialItem())
                    continue;

                Debris.DebrisType dtype = d.debrisType.Value;
                if (dtype != Debris.DebrisType.OBJECT &&
                    dtype != Debris.DebrisType.RESOURCE &&
                    dtype != Debris.DebrisType.ARCHAEOLOGY &&
                    !(dtype == Debris.DebrisType.CHUNKS && d.chunkType.Value == 8))
                {
                    continue;
                }

                Farmer? target = d.player.Value;
                if (target == null)
                {
                    continue;
                }

                // Fix C: Never let the invisible headless host claim or lock player drops, and immediately
                // release locks if the target farmer left the location or disconnected.
                // Note: Do NOT clear `d.player.Value` immediately when `!IsFarmerInDebrisRange(d, target)`,
                // because in vanilla Stardew (`Debris.cs:678`) a sprinting/mounted player can step past 128px
                // while chunks are actively chasing them at speed 8!
                if (target == Game1.player ||
                    target.currentLocation != location ||
                    !Game1.otherFarmers.ContainsKey(target.UniqueMultiplayerID))
                {
                    d.player.Value = null;
                    continue;
                }

                // Fix D: Recover from lost `NetFarmerRef` packets or abandoned out-of-range locks if a lock
                // makes zero chunk collection progress for >= 1500ms.
                DebrisLockTracker tracker = _debrisLocks.GetOrCreateValue(d);
                int chunkCount = d.Chunks.Count;
                long releaseThresholdMs = IsFarmerInDebrisRange(d, target) ? 1800 : 800;
                if (tracker.TargetFarmerId != target.UniqueMultiplayerID || tracker.LastChunkCount != chunkCount)
                {
                    tracker.TargetFarmerId = target.UniqueMultiplayerID;
                    tracker.LastChunkCount = chunkCount;
                    tracker.LockedSinceMs = nowMs;
                }
                else if (nowMs - tracker.LockedSinceMs >= releaseThresholdMs)
                {
                    d.player.Value = null;
                    tracker.LockedSinceMs = nowMs;
                }
            }
        }

        private static bool IsFarmerInDebrisRange(Debris debris, Farmer farmer)
        {
            Vector2 total = Vector2.Zero;
            int count = debris.Chunks.Count;
            if (count == 0)
                return false;

            foreach (Chunk chunk in debris.Chunks)
                total += chunk.position.Value;

            Vector2 avg = total / count;
            int radius = farmer.GetAppliedMagneticRadius();
            Point playerPixel = farmer.StandingPixel;
            return Math.Abs(avg.X + 32f - playerPixel.X) <= radius &&
                   Math.Abs(avg.Y + 32f - playerPixel.Y) <= radius;
        }
    }
}
