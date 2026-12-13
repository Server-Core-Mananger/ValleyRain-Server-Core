#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;

namespace ValleyRain
{
    /// <summary>Read-only snapshot of the server configuration relevant to plugins.</summary>
    public sealed class ServerConfigView
    {
        public int Port { get; init; }
        public int MaxConnections { get; init; }
        public int MaxFarmhands { get; init; }
        public int StartingCabins { get; init; }
        public int MillisecondsPerTenMinutes { get; init; }
        public int BackupKeep { get; init; }
        public string FarmName { get; init; } = "";
        public string HostName { get; init; } = "";
        public string SavesDirectory { get; init; } = "";
        public string WorldSave { get; init; } = "";
        public string PluginDirectory { get; init; } = "";
        public string LogLevel { get; init; } = "";
        public bool RemoteEnabled { get; init; }
        public bool BackupsEnabled { get; init; }
        public string RemoteBindAddress { get; init; } = "";
        public int RemotePort { get; init; }
    }

    /// <summary>
    /// Operational control for plugins: save/backup, broadcast, kick-all and graceful
    /// restart/stop. Every mutating call is permission checked.
    /// </summary>
    public interface IServerControl
    {
        /// <summary>Live configuration snapshot (read-only).</summary>
        ServerConfigView Config { get; }

        /// <summary>Backup file names currently under the configured backup directory.</summary>
        IReadOnlyList<string> Backups { get; }

        /// <summary>Saves the world. Requires <c>world</c>.</summary>
        bool Save();

        /// <summary>Creates a zip snapshot using the server's backup manager. Requires <c>world</c>.</summary>
        bool Backup(string label = "插件");

        /// <summary>Broadcasts a chat line. Requires <c>chat</c>.</summary>
        void Broadcast(string message);

        /// <summary>Kicks every connected farmhand. Requires <c>players</c>; returns how many were kicked.</summary>
        int KickAll(string reason = "");

        /// <summary>Requests a graceful restart (save, then relaunch). Requires <c>commands.admin</c>.</summary>
        bool Restart(string reason = "插件");

        /// <summary>Requests a graceful shutdown. Requires <c>commands.admin</c>.</summary>
        bool Stop(string reason = "插件");
    }

    internal sealed class PluginServerControl : IServerControl
    {
        private readonly PluginAccess _access;
        private readonly IWorldService _world;
        private readonly IPlayerService _players;

        public PluginServerControl(PluginAccess access, IWorldService world, IPlayerService players)
        {
            _access = access;
            _world = world;
            _players = players;
        }

        public ServerConfigView Config
        {
            get
            {
                ServerConfig config = ServerConfig.Current;
                return new ServerConfigView
                {
                    Port = config.Network.Port,
                    MaxConnections = config.Network.MaxConnections,
                    MaxFarmhands = config.World.MaxFarmhands,
                    StartingCabins = config.World.StartingCabins,
                    MillisecondsPerTenMinutes = config.Simulation.MillisecondsPerTenMinutes,
                    BackupKeep = config.Backup.Keep,
                    FarmName = config.World.FarmName,
                    HostName = config.World.HostName,
                    SavesDirectory = config.Paths.ResolveSavesRoot(),
                    WorldSave = SaveManager.ActiveWorldFolder ?? config.Paths.WorldSave,
                    PluginDirectory = PluginHost.RootDirectory,
                    LogLevel = config.Logging.MinimumLevel,
                    RemoteEnabled = config.Remote.Enabled,
                    BackupsEnabled = config.Backup.Enabled,
                    RemoteBindAddress = config.Remote.BindAddress,
                    RemotePort = config.Remote.Port
                };
            }
        }

        public IReadOnlyList<string> Backups =>
            BackupManager.ListBackups().Select(entry => entry.FileName).ToArray();

        public bool Save()
        {
            if (!_access.Has(PluginPermissions.World))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
                return false;
            }
            return _world.Save();
        }

        public bool Backup(string label = "插件")
        {
            // PluginAccess.Has already logs a rate-limited denial + audit entry.
            if (!_access.Has(PluginPermissions.World))
                return false;

            return BackupManager.BackupNow(string.IsNullOrWhiteSpace(label) ? "插件" : label);
        }

        public void Broadcast(string message)
        {
            if (!_access.Has(PluginPermissions.Chat))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.Chat));
                return;
            }
            if (!PluginRateLimiter.Allow(_access.PluginName, "chat", ServerConfig.Current.Plugins.ChatsPerMinute))
            {
                Log.Warn("Plugins", "插件聊天频率超限，已丢弃广播。");
                return;
            }
            ServerChat.Broadcast(message ?? "");
        }

        public int KickAll(string reason = "")
        {
            if (!_access.Has(PluginPermissions.Players))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.Players));
                return 0;
            }

            int kicked = 0;
            foreach (IPlayer player in _players.Online.ToArray())
            {
                if (player.Kick(reason ?? "") == null)
                    kicked++;
            }
            return kicked;
        }

        public bool Restart(string reason = "插件")
        {
            if (!_access.Has(PluginPermissions.CommandsAdmin))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.CommandsAdmin));
                return false;
            }
            Program.RequestRestart(reason ?? "插件");
            return true;
        }

        public bool Stop(string reason = "插件")
        {
            if (!_access.Has(PluginPermissions.CommandsAdmin))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.CommandsAdmin));
                return false;
            }
            Program.RequestGracefulShutdown(reason ?? "插件");
            return true;
        }
    }

    /// <summary>One artifact displayed in the museum.</summary>
    public sealed class MuseumDonationInfo
    {
        public string ItemId { get; init; } = "";
        public string Name { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
    }

    /// <summary>Read-only view of the museum donation collection.</summary>
    public interface IMuseumService
    {
        /// <summary>Every donated artifact with its museum tile.</summary>
        IReadOnlyList<MuseumDonationInfo> Donations { get; }

        /// <summary>Total artifact slots the museum tracks.</summary>
        int TotalArtifacts { get; }

        int DonatedCount { get; }

        bool HasDonated(string itemId);

        /// <summary>True when the item is a valid, not-yet-donated museum artifact.</summary>
        bool IsSuitableForDonation(string itemId);

        /// <summary>Returns the next free donation tile, if the museum still has room.</summary>
        bool TryGetFreeSpot(out int tileX, out int tileY);
    }

    internal sealed class PluginMuseumService : IMuseumService
    {
        private static LibraryMuseum? Museum =>
            Game1.getLocationFromName("ArchaeologyHouse") as LibraryMuseum;

        public IReadOnlyList<MuseumDonationInfo> Donations
        {
            get
            {
                LibraryMuseum? museum = Museum;
                if (museum?.museumPieces == null)
                    return Array.Empty<MuseumDonationInfo>();

                var donations = new List<MuseumDonationInfo>();
                foreach (KeyValuePair<Vector2, string> pair in museum.museumPieces.Pairs)
                {
                    donations.Add(new MuseumDonationInfo
                    {
                        ItemId = pair.Value,
                        Name = ResolveItemName(pair.Value),
                        TileX = (int)pair.Key.X,
                        TileY = (int)pair.Key.Y
                    });
                }
                return donations
                    .OrderBy(donation => donation.ItemId, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public int TotalArtifacts => LibraryMuseum.totalArtifacts;

        public int DonatedCount => Museum?.museumPieces?.Length ?? 0;

        public bool HasDonated(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId))
                return false;
            try
            {
                return LibraryMuseum.HasDonatedArtifact(itemId);
            }
            catch
            {
                return false;
            }
        }

        public bool IsSuitableForDonation(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId))
                return false;
            try
            {
                return LibraryMuseum.IsItemSuitableForDonation(itemId, true);
            }
            catch
            {
                return false;
            }
        }

        public bool TryGetFreeSpot(out int tileX, out int tileY)
        {
            tileX = 0;
            tileY = 0;
            LibraryMuseum? museum = Museum;
            if (museum == null)
                return false;
            try
            {
                Vector2 spot = museum.getFreeDonationSpot();
                if (spot.X < 0 || spot.Y < 0)
                    return false;
                tileX = (int)spot.X;
                tileY = (int)spot.Y;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ResolveItemName(string itemId)
        {
            try
            {
                string qualified = PluginGameActions.NormalizeItemId(itemId);
                return ItemRegistry.Create(qualified, 1, 0, true).DisplayName;
            }
            catch
            {
                return itemId;
            }
        }
    }

    /// <summary>One Community Center bundle with its current slot completion.</summary>
    public sealed class BundleInfo
    {
        public string Key { get; init; } = "";
        public string Area { get; init; } = "";
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Ingredients { get; init; } = "";
        public string Reward { get; init; } = "";
        public bool Complete { get; init; }
        public IReadOnlyList<bool> Slots { get; init; } = Array.Empty<bool>();
    }

    /// <summary>Read-only view of the Community Center / Joja bundle data.</summary>
    public interface IBundleService
    {
        IReadOnlyList<BundleInfo> All { get; }
        IReadOnlyList<BundleInfo> ForArea(string area);
        BundleInfo? Get(string key);

        bool IsComplete(string key);
        int CompletedCount { get; }
        int TotalCount { get; }
        bool AreAllAreasComplete { get; }
    }

    internal sealed class PluginBundleService : IBundleService
    {
        public IReadOnlyList<BundleInfo> All
        {
            get
            {
                CommunityCenter? center = Game1.getLocationFromName("CommunityCenter") as CommunityCenter;
                Dictionary<string, string>? data = Game1.netWorldState?.Value?.BundleData;
                if (data == null)
                    return Array.Empty<BundleInfo>();

                var bundles = new List<BundleInfo>();
                foreach (KeyValuePair<string, string> pair in data)
                {
                    string key = pair.Key ?? "";
                    string[] parts = (pair.Value ?? "").Split('/');
                    string area = "";
                    int index = -1;
                    int slash = key.LastIndexOf('/');
                    if (slash > 0)
                    {
                        area = key[..slash];
                        int.TryParse(key[(slash + 1)..], out index);
                    }
                    else
                    {
                        area = key;
                    }

                    bool[] slots = Array.Empty<bool>();
                    if (center != null && index >= 0)
                    {
                        try
                        {
                            if (center.bundles.TryGetValue(index, out bool[]? values) && values != null)
                                slots = values;
                        }
                        catch
                        {
                            // Completion data is optional; keep the definition when it is missing.
                        }
                    }

                    bundles.Add(new BundleInfo
                    {
                        Key = key,
                        Area = area,
                        Index = index,
                        Name = parts.Length > 0 ? parts[0] : key,
                        DisplayName = parts.Length > 1 ? parts[^1] : (parts.Length > 0 ? parts[0] : key),
                        Ingredients = parts.Length > 1 ? parts[1] : "",
                        Reward = parts.Length > 5 ? parts[5] : "",
                        Complete = slots.Length > 0 && slots.All(value => value),
                        Slots = slots
                    });
                }

                return bundles
                    .OrderBy(bundle => bundle.Index)
                    .ThenBy(bundle => bundle.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        public IReadOnlyList<BundleInfo> ForArea(string area) =>
            All.Where(bundle => string.Equals(bundle.Area, area ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();

        public BundleInfo? Get(string key) =>
            All.FirstOrDefault(bundle => string.Equals(bundle.Key, key ?? "", StringComparison.OrdinalIgnoreCase));

        public bool IsComplete(string key) => Get(key)?.Complete ?? false;

        public int CompletedCount => All.Count(bundle => bundle.Complete);

        public int TotalCount => All.Count;

        public bool AreAllAreasComplete =>
            Game1.getLocationFromName("CommunityCenter") is CommunityCenter center &&
            center.areAllAreasComplete();
    }
}
