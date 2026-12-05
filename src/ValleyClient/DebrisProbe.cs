#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using ValleyRain.Cli;
using Microsoft.Xna.Framework;
using StardewValley;

namespace ValleyClient
{
    /// <summary>
    /// End-to-end check for the reported defect "Debris (wood/stone drops) never magnets toward
    /// the player and can't be picked up".
    ///
    /// The magnet movement + <c>collect()</c> only run on the client that owns the farmer
    /// (<c>Debris.updateChunks</c>: <c>if (player.Value.IsLocalPlayer)</c>), while the server is the
    /// one that assigns <c>Debris.player</c>. So the probe drives both halves and reports which
    /// half broke when the pickup never happens.
    /// </summary>
    internal sealed class DebrisProbe
    {
        private readonly string _itemId;
        private readonly int _chunks;
        private readonly TimeSpan _timeout;
        private readonly bool _spawnLocally;

        private Debris? _probe;

        private int _chunkPositionChanges;
        private Vector2 _lastChunkPosition = new(-1f, -1f);

        public DebrisProbe(string itemId, int chunks, int timeoutSeconds, bool spawnLocally = false)
        {
            _itemId = itemId;
            _chunks = chunks;
            _timeout = TimeSpan.FromSeconds(timeoutSeconds);
            _spawnLocally = spawnLocally;
        }

        public bool Run(HeadlessClient client)
        {
            int baseline = CountItem(_itemId);
            Log.Info("Probe", $"Location={Game1.currentLocation?.NameOrUniqueName} " +
                              $"player={Game1.player.Name}({Game1.player.UniqueMultiplayerID}) " +
                              $"position={Game1.player.Position} standing={Game1.player.StandingPixel} " +
                              $"magnetRadius={SafeMagnetRadius()} inventory[{_itemId}]={baseline} " +
                              $"farmers=[{DescribeFarmers()}]");

            if (_spawnLocally)
            {
                SpawnLocally();
                Log.Info("Probe", $"Created {_chunks}x {_itemId} debris locally on the client " +
                                  $"(same code path as a chopped tree). Watching whether the server adopts it.");
            }
            else
            {
                client.SendChat($"!debris {_itemId} {_chunks}");
                Log.Info("Probe", $"Requested {_chunks}x {_itemId} debris from the server (chat '!debris').");
            }

            var stopwatch = Stopwatch.StartNew();
            long lastLogMs = -1000;
            bool sawDebris = false;
            bool sawTarget = false;
            int maxChunks = 0;
            int firstChunkCount = 0;
            int peakInventory = baseline;

            while (stopwatch.Elapsed < _timeout)
            {
                var time = new GameTime(stopwatch.Elapsed, TimeSpan.FromMilliseconds(16));
                client.Tick(time);

                Debris? probe = FindProbeDebris();
                int debrisCount = Game1.currentLocation?.debris.Count ?? 0;
                if (probe != null && probe.Chunks.Count > 0)
                {
                    Vector2 chunkPosition = probe.Chunks[0].position.Value;
                    if (chunkPosition != _lastChunkPosition)
                    {
                        _chunkPositionChanges++;
                        _lastChunkPosition = chunkPosition;
                    }
                }
                if (probe != null)
                {
                    if (!sawDebris)
                    {
                        sawDebris = true;
                        firstChunkCount = probe.Chunks.Count;
                        maxChunks = firstChunkCount;
                    }
                    maxChunks = Math.Max(maxChunks, probe.Chunks.Count);
                    if (probe.player.Value != null)
                        sawTarget = true;
                }

                int inventory = CountItem(_itemId);
                peakInventory = Math.Max(peakInventory, inventory);

                if (stopwatch.ElapsedMilliseconds - lastLogMs >= 500)
                {
                    lastLogMs = stopwatch.ElapsedMilliseconds;
                    Log.Info("Probe", $"t={stopwatch.ElapsedMilliseconds}ms debris={debrisCount} " +
                                      $"inv[{_itemId}]={inventory} chunkMoves={_chunkPositionChanges} " +
                                      $"accept={Game1.player.couldInventoryAcceptThisItem(_itemId, 1, 0)} " +
                                      $"slots={Game1.player.Items.Count} :: {DescribeDebris()}");
                }

                if (sawDebris && debrisCount == 0 && inventory >= baseline + _chunks)
                {
                    Log.Info("Probe", $"PASS: {_chunks}x {_itemId} picked up in {stopwatch.ElapsedMilliseconds}ms " +
                                      $"(inventory {baseline} -> {inventory}).");
                    return true;
                }

                client.Poll();
                Thread.Sleep(16);
            }

            ReportFailure(sawDebris, sawTarget, firstChunkCount, maxChunks, baseline, peakInventory);
            return false;
        }

        /// <summary>Mirrors what <c>Tree.performToolAction</c> / <c>Game1.createItemDebris</c> do on a client.</summary>
        private void SpawnLocally()
        {
            var origin = new Vector2(Game1.player.Position.X + 32f, Game1.player.Position.Y + 32f);
            var target = Utility.PointToVector2(Game1.player.StandingPixel);
            var debris = new Debris(_itemId, _chunks, origin, target);
            debris.DroppedByPlayerID.Value = Game1.player.UniqueMultiplayerID;
            Game1.currentLocation.debris.Add(debris);
        }

        private void ReportFailure(bool sawDebris, bool sawTarget, int firstChunkCount, int maxChunks,
                                   int baseline, int peakInventory)
        {
            string state = $"debris={(sawDebris ? "yes" : "no")} target={(sawTarget ? "yes" : "no")} " +
                           $"chunks={firstChunkCount}->{maxChunks} inventory={baseline}->{peakInventory}";

            if (!sawDebris)
            {
                Log.Error("Probe", $"FAIL (no debris received) :: {state}. The server never spawned or " +
                                   $"never synced the drop (check VALLEY_DEBUG_DEBRIS=1 and the server log).");
                return;
            }

            if (!sawTarget)
            {
                Log.Error("Probe", $"FAIL (server never assigned Debris.player) :: {state}. " +
                                   $"Server-side magnet targeting failed: check location.farmers, the farmhand " +
                                   $"StandingPixel/magnet radius, and ReconcileDebrisStateAndTargets clearing the lock. " +
                                   (_spawnLocally
                                       ? "The drop was created on the CLIENT and never adopted by the server."
                                       : "The drop was created on the server side."));
                return;
            }

            if (maxChunks >= firstChunkCount)
            {
                Log.Error("Probe", $"FAIL (client magnet branch inactive) :: {state}. Debris.player is synced but " +
                                   $"chunks never moved: check player.Value.IsLocalPlayer, chunksMoveTowardPlayer, " +
                                   $"and Game1.currentLocation.farmers on the client.");
                return;
            }

            Log.Error("Probe", $"FAIL (chunks consumed but inventory unchanged) :: {state}. " +
                               $"Client-side collect()/addItemToInventoryBool path failed.");
        }

        private Debris? FindProbeDebris()
        {
            // Always follow the newest drop: older debris from previous runs may still be on the ground.
            _probe = Game1.currentLocation?.debris.LastOrDefault(d =>
                d != null && (d.itemId.Value == _itemId || d.debrisType.Value == Debris.DebrisType.OBJECT));
            return _probe;
        }

        private string DescribeDebris()
        {
            var location = Game1.currentLocation;
            if (location == null || location.debris.Count == 0)
                return "<none>";

            return string.Join(" | ", location.debris.Select(d =>
            {
                if (d == null)
                    return "null";

                Farmer? target = null;
                try { target = d.player.Value; } catch { }

                return $"{d.debrisType.Value}/{d.itemId.Value}/ch={d.Chunks.Count}" +
                       $"/mv={(d.chunksMoveTowardPlayer ? 1 : 0)}" +
                       $"/p={(target == null ? "none" : target.UniqueMultiplayerID.ToString())}" +
                       $"/local={(target != null && target.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID ? 1 : 0)}" +
                       $"/tp={(target == null ? "-" : target.Position.ToString())}" +
                       $"/same={(target != null && ReferenceEquals(target, Game1.player) ? 1 : 0)}" +
                       $"/c0={(d.Chunks.Count > 0 ? d.Chunks[0].position.Value.ToString() : "-")}" +
                       $"/v={(d.Chunks.Count > 0 ? $"{d.Chunks[0].xVelocity.Value:F1},{d.Chunks[0].yVelocity.Value:F1}" : "-")}" +
                       $"/ilp={(target != null && target.IsLocalPlayer ? 1 : 0)}" +
                       $"/d={DescribeDistance(d)}";
            }));
        }

        private string DescribeDistance(Debris debris)
        {
            if (debris.Chunks.Count == 0)
                return "-";

            Vector2 avg = Vector2.Zero;
            foreach (Chunk chunk in debris.Chunks)
                avg += chunk.position.Value;
            avg /= debris.Chunks.Count;
            return (avg - Game1.player.Position).Length().ToString("F0");
        }

        private string DescribeFarmers()
        {
            var location = Game1.currentLocation;
            if (location == null)
                return "";

            return string.Join(",", location.farmers.Select(f =>
                $"{f.Name}({f.UniqueMultiplayerID})@({f.TilePoint.X},{f.TilePoint.Y})"));
        }

        private int SafeMagnetRadius()
        {
            try { return Game1.player.GetAppliedMagneticRadius(); }
            catch { return -1; }
        }

        private int CountItem(string itemId)
        {
            int total = 0;
            foreach (Item? item in Game1.player.Items)
            {
                if (item?.QualifiedItemId == itemId)
                    total += item.Stack;
            }
            return total;
        }
    }
}
