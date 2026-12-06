#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Serialization;
using System.Threading;
using ValleyRain.Cli;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;

namespace ValleyClient
{
    /// <summary>
    /// Headless automation client entry point.
    ///
    /// Usage:
    ///   ValleyClient [--server 127.0.0.1[:24642]] [--content &lt;path&gt;] [--item (O)388]
    ///               [--chunks 4] [--timeout 20] [--no-spawn] [--server-spawn] [--keep-alive &lt;seconds&gt;]
    ///               [--slot &lt;index&gt;] [--name &lt;name&gt;] [--wait &lt;seconds&gt;] [--open-chest] [--chat &lt;line&gt;]...
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            ClientArgs options;
            try
            {
                options = new ClientArgs(args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ValleyClient 参数错误：" + ex.Message);
                Console.Error.WriteLine(
                    "用法：ValleyClient [--server host:port] [--content 路径] [--slot 序号] [--name 名字] " +
                    "[--wait 秒] [--open-chest] [--chat 文本] [--chunks 数量] [--timeout 秒] " +
                    "[--sleep 秒] [--keep-alive 秒] [--no-spawn] [--server-spawn]");
                return 2;
            }

            Log.Info("Client", $"ValleyClient starting (server={options.Server}, content='{options.ContentPath ?? "<auto>"}').");

            try
            {
                ClientBootstrap.Initialize(options.ContentPath);
            }
            catch (Exception ex)
            {
                Log.Fatal("Client", "Client bootstrap failed", ex);
                return 2;
            }

            var client = new HeadlessClient(options.Server);

            // Stop Client.receiveAvailableFarmhands from auto-joining: the placeholder world has to
            // exist (and the farmhand instance must be installed) before PlayerIntroduction is sent.
            Game1.activeClickableMenu = (FarmhandMenu)FormatterServices.GetUninitializedObject(typeof(FarmhandMenu));

            Log.Info("Client", "Connecting to server...");
            client.connect();

            if (!WaitFor(client, () => client.AvailableFarmhands != null, TimeSpan.FromSeconds(30)))
            {
                Log.Error("Client", $"Failed to receive the farmhand list: timedOut={client.TimedOut} " +
                                    $"handshake={client.HasHandshaked} message='{client.ConnectionMessage}'.");
                return 3;
            }

            Game1.activeClickableMenu = null;

            var farmhands = client.AvailableFarmhands!;
            if (farmhands.Count == 0)
            {
                Log.Error("Client", "Server reported no available farmhands (all slots taken?).");
                return 3;
            }

            Farmer farmhand;
            if (options.Slot >= 0 && options.Slot < farmhands.Count)
            {
                farmhand = farmhands[options.Slot];
            }
            else
            {
                farmhand = farmhands.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.Name)) ?? farmhands[0];
            }
            if (!string.IsNullOrWhiteSpace(options.Name))
            {
                Log.Info("Client", $"Renaming farmhand '{farmhand.Name}' to '{options.Name}'.");
                farmhand.Name = options.Name!;
            }
            Log.Info("Client", $"Farmhand list: {string.Join(", ", farmhands.Select(f => $"{f.Name}#{f.UniqueMultiplayerID}"))}. " +
                               $"Joining as '{farmhand.Name}' ({farmhand.UniqueMultiplayerID})" +
                               (options.Slot >= 0 ? $" [slot {options.Slot}]" : "") + ".");

            ClientBootstrap.UseFarmhand(farmhand);
            client.sendPlayerIntroduction();
            Game1.gameMode = 6;

            if (!WaitFor(client, () => client.ReadyToPlay, TimeSpan.FromSeconds(30)))
            {
                Log.Error("Client", $"ServerIntroduction never completed: timedOut={client.TimedOut} " +
                                    $"message='{client.ConnectionMessage}'.");
                return 4;
            }

            // Normalize both sides onto the Farm: the placeholder world always has it, and the server
            // then reports the farmhand inside the same location whose deltas we consume.
            string savedLocation = ClientBootstrap.GetFarmhandLocationName() ?? "<unknown>";
            var tile = Game1.player.TilePoint;
            Log.Info("Client", $"Saved farmhand location was '{savedLocation}'; warping to Farm at ({tile.X},{tile.Y}).");
            client.WarpTo("Farm", tile);
            RunIdle(client, TimeSpan.FromSeconds(1));

            if (options.WaitSeconds > 0)
            {
                Log.Info("Client", $"--wait: idling {options.WaitSeconds}s before sending chats.");
                RunIdle(client, TimeSpan.FromSeconds(options.WaitSeconds));
            }

            foreach (string chatLine in options.Chats)
            {
                Log.Info("Client", $"Sending chat: {chatLine}");
                client.SendChat(chatLine);
                RunIdle(client, TimeSpan.FromSeconds(1));
            }

            if (options.Chats.Count > 0)
                RunIdle(client, TimeSpan.FromSeconds(1));

            if (options.OpenChest)
            {
                if (!TryOpenNearestChest())
                {
                    Log.Error("Client", "--open-chest: no chest found within 3 tiles.");
                    return 5;
                }
                RunIdle(client, TimeSpan.FromSeconds(2));
            }

            if (options.SleepSeconds > 0)
            {
                Log.Info("Client", "--sleep: simulating a player going to bed (sleep ready check).");
                Game1.player.timeWentToBed.Value = Game1.timeOfDay;
                Game1.player.isInBed.Value = true;
                Game1.netReady.SetLocalReady("sleep", ready: true);

                RunIdle(client, TimeSpan.FromSeconds(options.SleepSeconds));

                Log.Info("Client", $"--sleep result: day={Game1.dayOfMonth} time={Game1.timeOfDay} " +
                                   $"newDaySync={Game1.newDaySync?.hasInstance()} " +
                                   $"sleepReady={Game1.netReady.GetNumberReady("sleep")}/{Game1.netReady.GetNumberRequired("sleep")} " +
                                   $"isReady={Game1.netReady.IsReady("sleep")}");
                return 0;
            }

            if (options.NoSpawn)
            {
                Log.Info("Client", "--no-spawn: staying connected to observe without spawning debris.");
                RunIdle(client, TimeSpan.FromSeconds(options.KeepAliveSeconds));
                return 0;
            }

            var probe = new DebrisProbe(options.ItemId, options.Chunks, options.TimeoutSeconds, options.SpawnLocally);
            bool passed = probe.Run(client);

            if (options.KeepAliveSeconds > 0)
                RunIdle(client, TimeSpan.FromSeconds(options.KeepAliveSeconds));

            Log.Info("Client", passed ? "RESULT: PASS" : "RESULT: FAIL");
            return passed ? 0 : 1;
        }

        private static bool TryOpenNearestChest()
        {
            GameLocation? location = Game1.currentLocation;
            if (location?.objects == null || Game1.player == null)
                return false;

            Chest? nearest = null;
            int bestDistance = int.MaxValue;
            var playerTile = Game1.player.TilePoint;
            foreach (Chest chest in location.objects.Values.OfType<Chest>())
            {
                if (chest == null)
                    continue;
                int dx = Math.Abs((int)chest.TileLocation.X - playerTile.X);
                int dy = Math.Abs((int)chest.TileLocation.Y - playerTile.Y);
                int distance = dx + dy;
                if (distance <= 3 && distance < bestDistance)
                {
                    nearest = chest;
                    bestDistance = distance;
                }
            }

            if (nearest == null)
                return false;

            Log.Info("Client", $"--open-chest: {nearest.QualifiedItemId} at {location.NameOrUniqueName} " +
                               $"({nearest.TileLocation.X},{nearest.TileLocation.Y})");
            long counterBefore = nearest.openChestEvent.Counter.Value;
            try
            {
                nearest.resetLidFrame();
                nearest.frameCounter.Value = -1;
                nearest.checkForAction(Game1.player);
            }
            catch (Exception ex)
            {
                Log.Warn("Client", $"--open-chest: checkForAction failed ({ex.Message}); firing the lid counter directly.");
            }

            // Ordinary chests animate frameCounter instead of firing openChestEvent; synchronized
            // chests use the event. Whether the server observes either depends on the client's
            // location-delta sync (a real client or a client mod is required to validate).
            if (nearest.synchronized.Value)
            {
                if (nearest.openChestEvent.Counter.Value == counterBefore)
                    nearest.openChestEvent.Fire();
                Log.Info("Client", $"--open-chest: synchronized counter={nearest.openChestEvent.Counter.Value}");
            }
            else if (nearest.frameCounter.Value <= -1)
            {
                nearest.frameCounter.Value = 5;
            }
            return true;
        }

        private static bool WaitFor(HeadlessClient client, Func<bool> condition, TimeSpan timeout)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < timeout)
            {
                if (condition())
                    return true;

                client.Poll();
                Thread.Sleep(10);
            }

            return condition();
        }

        private static void RunIdle(HeadlessClient client, TimeSpan duration)
        {
            var stopwatch = Stopwatch.StartNew();
            long lastLogMs = -2000;

            while (stopwatch.Elapsed < duration)
            {
                var time = new GameTime(stopwatch.Elapsed, TimeSpan.FromMilliseconds(16));
                try
                {
                    client.Tick(time);
                }
                catch (Exception ex)
                {
                    Log.Error("Client", "Client tick failed; continuing", ex);
                }

                if (stopwatch.ElapsedMilliseconds - lastLogMs >= 2000)
                {
                    lastLogMs = stopwatch.ElapsedMilliseconds;
                    Log.Info("Client", $"idle t={stopwatch.ElapsedMilliseconds}ms " +
                                       $"loc={Game1.currentLocation?.NameOrUniqueName ?? "<none>"} " +
                                       $"pos={Game1.player?.Position} debris={Game1.currentLocation?.debris.Count}");
                }

                Thread.Sleep(16);
            }
        }

        private sealed class ClientArgs
        {
            public string Server { get; private set; } = "127.0.0.1";
            public string? ContentPath { get; private set; }
            public string ItemId { get; private set; } = "(O)388";
            public int Chunks { get; private set; } = 4;
            public int TimeoutSeconds { get; private set; } = 20;
            public bool NoSpawn { get; private set; }
            public bool SpawnLocally { get; private set; } = true;
            public int KeepAliveSeconds { get; private set; }
            public int SleepSeconds { get; private set; }
            public string? Name { get; private set; }

            /// <summary>Farmhand slot index from the server's list; -1 keeps the automatic choice.</summary>
            public int Slot { get; private set; } = -1;

            /// <summary>Idle time after joining before the first chat line is sent.</summary>
            public int WaitSeconds { get; private set; }

            /// <summary>Open the nearest chest within 3 tiles to exercise server-side container locks.</summary>
            public bool OpenChest { get; private set; }

            public List<string> Chats { get; } = new();

            public ClientArgs(string[] args)
            {
                ContentPath = Environment.GetEnvironmentVariable("VALLEY_CONTENT_PATH");

                for (int i = 0; i < args.Length; i++)
                {
                    switch (args[i])
                    {
                        case "--server" when i + 1 < args.Length:
                            Server = args[++i];
                            break;
                        case "--content" when i + 1 < args.Length:
                            ContentPath = args[++i];
                            break;
                        case "--item" when i + 1 < args.Length:
                            ItemId = args[++i];
                            break;
                        case "--chunks" when i + 1 < args.Length:
                            Chunks = Math.Max(1, int.Parse(args[++i]));
                            break;
                        case "--timeout" when i + 1 < args.Length:
                            TimeoutSeconds = Math.Max(1, int.Parse(args[++i]));
                            break;
                        case "--no-spawn":
                            NoSpawn = true;
                            break;
                        case "--sleep" when i + 1 < args.Length:
                            SleepSeconds = Math.Max(1, int.Parse(args[++i]));
                            break;
                        case "--spawn-client":
                            SpawnLocally = true;
                            break;
                        case "--server-spawn":
                            SpawnLocally = false;
                            break;
                        case "--keep-alive" when i + 1 < args.Length:
                            KeepAliveSeconds = Math.Max(0, int.Parse(args[++i]));
                            break;
                        case "--chat" when i + 1 < args.Length:
                            Chats.Add(args[++i]);
                            break;
                        case "--name" when i + 1 < args.Length:
                            Name = args[++i];
                            break;
                        case "--slot" when i + 1 < args.Length:
                            Slot = int.Parse(args[++i]);
                            break;
                        case "--wait" when i + 1 < args.Length:
                            WaitSeconds = Math.Max(0, int.Parse(args[++i]));
                            break;
                        case "--open-chest":
                            OpenChest = true;
                            break;
                        default:
                            Log.Warn("Client", $"Ignoring unknown argument '{args[i]}'.");
                            break;
                    }
                }
            }
        }
    }
}
