#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using StardewValley;
using StardewValley.Objects;

namespace ValleyRain
{
    /// <summary>
    /// Preserves a data file that failed to parse instead of silently replacing it with an
    /// empty model on the next save.
    /// </summary>
    internal static class CorruptFileGuard
    {
        public static void Quarantine(string path, Exception error)
        {
            string quarantine = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            try
            {
                if (File.Exists(path))
                {
                    File.Move(path, quarantine);
                    Log.Warn("Plugins", $"Could not read {path}: {error.Message}; original preserved as {quarantine}.");
                    return;
                }
            }
            catch (Exception moveError)
            {
                Log.Warn("Plugins", $"Could not read {path}: {error.Message}; quarantine failed: {moveError.Message}.");
                return;
            }

            Log.Warn("Plugins", $"Could not read {path}: {error.Message}");
        }
    }

    /// <summary>Protection flags for a claimed region.</summary>
    [Flags]
    public enum ClaimFlags
    {
        None = 0,
        Build = 1,
        Break = 2,
        Interact = 4,
        Container = 8,
        Crop = 16,
        Animal = 32,
        DenyEntry = 64,
        All = Build | Break | Interact | Container | Crop | Animal
    }

    /// <summary>One rectangular claimed region inside a location.</summary>
    public sealed class ClaimInfo
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public string OwnerName { get; init; } = "";
        public long OwnerId { get; init; }
        public string Location { get; init; } = "";
        public int X { get; init; }
        public int Y { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public ClaimFlags Flags { get; init; }
        public IReadOnlyCollection<string> Members { get; init; } = Array.Empty<string>();

        public bool Contains(int tileX, int tileY) =>
            tileX >= X && tileX < X + Width && tileY >= Y && tileY < Y + Height;

        public bool IsMember(string player) =>
            !string.IsNullOrWhiteSpace(player) &&
            (string.Equals(player, OwnerName, StringComparison.OrdinalIgnoreCase) ||
             Members.Any(member => string.Equals(member, player, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Rectangular claims with owner/member access and build/interact flags.</summary>
    public interface IClaimService
    {
        IReadOnlyList<ClaimInfo> All { get; }
        IReadOnlyList<ClaimInfo> InLocation(string location);
        ClaimInfo? Get(Guid id);
        ClaimInfo? GetAt(string location, int tileX, int tileY);
        IReadOnlyList<ClaimInfo> GetAllAt(string location, int tileX, int tileY);

        string? Create(
            string name,
            string owner,
            string location,
            int x,
            int y,
            int width,
            int height,
            ClaimFlags flags,
            out Guid id);

        string? Delete(Guid id, string actor);
        string? Rename(Guid id, string actor, string name);
        string? AddMember(Guid id, string actor, string player);
        string? RemoveMember(Guid id, string actor, string player);
        string? SetFlags(Guid id, string actor, ClaimFlags flags);

        bool CanEnter(string player, string location, int tileX, int tileY);
        bool CanBuild(string player, string location, int tileX, int tileY);
        bool CanBreak(string player, string location, int tileX, int tileY);
        bool CanInteract(string player, string location, int tileX, int tileY);
        bool CanOpenContainer(string player, string location, int tileX, int tileY);
        bool CanPlant(string player, string location, int tileX, int tileY);
        bool CanInteractWithAnimals(string player, string location, int tileX, int tileY);
    }

    internal sealed class PluginClaimService : IClaimService
    {
        private sealed class ClaimFile
        {
            public List<ClaimDto> Claims { get; set; } = new();
        }

        private sealed class ClaimDto
        {
            public Guid Id { get; set; }
            public string Name { get; set; } = "";
            public string OwnerName { get; set; } = "";
            public long OwnerId { get; set; }
            public string Location { get; set; } = "";
            public int X { get; set; }
            public int Y { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
            public ClaimFlags Flags { get; set; }
            public List<string> Members { get; set; } = new();
        }

        private readonly PluginAccess _access;
        private static readonly object _sync = new();
        private static ClaimFile? _model;
        private static string _path = "";

        public PluginClaimService(PluginAccess access)
        {
            _access = access;
        }

        /// <summary>
        /// Claims are physical world protection data, so every plugin shares one store
        /// (<c>plugins/.shared/claims.json</c>) instead of keeping a private copy that other
        /// protection plugins could not see.
        /// </summary>
        public static void ConfigureSharedStore(string dataDirectory)
        {
            string path = Path.Combine(dataDirectory, "claims.json");
            lock (_sync)
            {
                if (string.Equals(_path, path, StringComparison.OrdinalIgnoreCase))
                    return;
                _path = path;
                _model = null;
            }
        }

        public IReadOnlyList<ClaimInfo> All => Snapshot();

        public IReadOnlyList<ClaimInfo> InLocation(string location) =>
            Snapshot()
                .Where(claim => string.Equals(claim.Location, location, StringComparison.OrdinalIgnoreCase))
                .ToArray();

        public ClaimInfo? Get(Guid id) =>
            Snapshot().FirstOrDefault(claim => claim.Id == id);

        public ClaimInfo? GetAt(string location, int tileX, int tileY) =>
            GetAllAt(location, tileX, tileY).FirstOrDefault();

        public IReadOnlyList<ClaimInfo> GetAllAt(string location, int tileX, int tileY) =>
            Snapshot()
                .Where(claim =>
                    string.Equals(claim.Location, location, StringComparison.OrdinalIgnoreCase) &&
                    claim.Contains(tileX, tileY))
                .ToArray();

        public string? Create(
            string name,
            string owner,
            string location,
            int x,
            int y,
            int width,
            int height,
            ClaimFlags flags,
            out Guid id)
        {
            id = Guid.Empty;
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(owner) ||
                string.IsNullOrWhiteSpace(location))
            {
                return "需要名称、所有者和地点。";
            }
            if (width <= 0 || height <= 0 || width > 200 || height > 200)
                return "区域宽高需在 1-200 之间。";
            if (Game1.getLocationFromName(location) == null)
                return $"找不到地点 '{location}'。";

            lock (_sync)
            {
                if (Model.Claims.Any(claim => string.Equals(claim.Name, name, StringComparison.OrdinalIgnoreCase)))
                    return $"区域名 '{name}' 已存在。";

                id = Guid.NewGuid();
                Model.Claims.Add(new ClaimDto
                {
                    Id = id,
                    Name = name.Trim(),
                    OwnerName = owner.Trim(),
                    OwnerId = 0,
                    Location = location.Trim(),
                    X = x,
                    Y = y,
                    Width = width,
                    Height = height,
                    Flags = flags,
                    Members = new List<string>()
                });
                SaveLocked();
            }
            return null;
        }

        public string? Delete(Guid id, string actor)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            lock (_sync)
            {
                ClaimDto? claim = Model.Claims.FirstOrDefault(value => value.Id == id);
                if (claim == null)
                    return "找不到区域。";
                if (!CanManage(claim, actor))
                    return "只有区域所有者或管理员可以删除。";
                Model.Claims.Remove(claim);
                SaveLocked();
            }
            return null;
        }

        public string? Rename(Guid id, string actor, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "需要新名称。";

            lock (_sync)
            {
                ClaimDto? claim = Model.Claims.FirstOrDefault(value => value.Id == id);
                if (claim == null)
                    return "找不到区域。";
                if (!CanManage(claim, actor))
                    return "只有区域所有者或管理员可以修改。";

                string trimmed = name.Trim();
                if (Model.Claims.Any(other =>
                        other.Id != id &&
                        string.Equals(other.Location, claim.Location, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(other.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    return "同一地点已有同名区域。";
                }

                claim.Name = trimmed;
                SaveLocked();
            }
            return null;
        }

        public string? AddMember(Guid id, string actor, string player)
        {
            if (string.IsNullOrWhiteSpace(player))
                return "需要玩家名。";

            lock (_sync)
            {
                ClaimDto? claim = Model.Claims.FirstOrDefault(value => value.Id == id);
                if (claim == null)
                    return "找不到区域。";
                if (!CanManage(claim, actor))
                    return "只有区域所有者或管理员可以添加成员。";
                if (claim.Members.Any(member =>
                        string.Equals(member, player, StringComparison.OrdinalIgnoreCase)))
                {
                    return null;
                }
                claim.Members.Add(player.Trim());
                SaveLocked();
            }
            return null;
        }

        public string? RemoveMember(Guid id, string actor, string player)
        {
            lock (_sync)
            {
                ClaimDto? claim = Model.Claims.FirstOrDefault(value => value.Id == id);
                if (claim == null)
                    return "找不到区域。";
                if (!CanManage(claim, actor))
                    return "只有区域所有者或管理员可以移除成员。";
                claim.Members.RemoveAll(member =>
                    string.Equals(member, player, StringComparison.OrdinalIgnoreCase));
                SaveLocked();
            }
            return null;
        }

        public string? SetFlags(Guid id, string actor, ClaimFlags flags)
        {
            lock (_sync)
            {
                ClaimDto? claim = Model.Claims.FirstOrDefault(value => value.Id == id);
                if (claim == null)
                    return "找不到区域。";
                if (!CanManage(claim, actor))
                    return "只有区域所有者或管理员可以修改标志。";
                claim.Flags = flags;
                SaveLocked();
            }
            return null;
        }

        public bool CanEnter(string player, string location, int tileX, int tileY) =>
            Check(player, location, tileX, tileY, ClaimFlags.None, denyEntry: true);

        public bool CanBuild(string player, string location, int tileX, int tileY) =>
            Check(player, location, tileX, tileY, ClaimFlags.Build);

        public bool CanBreak(string player, string location, int tileX, int tileY) =>
            Check(player, location, tileX, tileY, ClaimFlags.Break);

        public bool CanInteract(string player, string location, int tileX, int tileY) =>
            Check(player, location, tileX, tileY, ClaimFlags.Interact);

        public bool CanOpenContainer(string player, string location, int tileX, int tileY) =>
            Check(player, location, tileX, tileY, ClaimFlags.Container);

        public bool CanPlant(string player, string location, int tileX, int tileY) =>
            Check(player, location, tileX, tileY, ClaimFlags.Crop);

        public bool CanInteractWithAnimals(string player, string location, int tileX, int tileY) =>
            Check(player, location, tileX, tileY, ClaimFlags.Animal);

        private bool Check(string player, string location, int tileX, int tileY, ClaimFlags flag, bool denyEntry = false)
        {
            if (string.IsNullOrWhiteSpace(player) || OpStore.IsOpName(player))
                return true;

            foreach (ClaimInfo claim in GetAllAt(location, tileX, tileY))
            {
                if (claim.IsMember(player))
                    continue;
                if (denyEntry && claim.Flags.HasFlag(ClaimFlags.DenyEntry))
                    return false;
                if (!denyEntry && claim.Flags.HasFlag(flag))
                    return false;
            }
            return true;
        }

        private static bool CanManage(ClaimDto claim, string actor) =>
            OpStore.IsOpName(actor ?? "") ||
            string.Equals(claim.OwnerName, actor, StringComparison.OrdinalIgnoreCase);

        private ClaimFile Model
        {
            get
            {
                if (_model != null)
                    return _model;

                _model = new ClaimFile();
                try
                {
                    if (File.Exists(_path))
                    {
                        ClaimFile? loaded = JsonSerializer.Deserialize<ClaimFile>(
                            File.ReadAllText(_path),
                            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (loaded != null)
                            _model = loaded;
                    }
                }
                catch (Exception ex)
                {
                    CorruptFileGuard.Quarantine(_path, ex);
                }
                return _model;
            }
        }

        private IReadOnlyList<ClaimInfo> Snapshot()
        {
            lock (_sync)
            {
                return Model.Claims
                    .Select(claim => new ClaimInfo
                    {
                        Id = claim.Id,
                        Name = claim.Name,
                        OwnerName = claim.OwnerName,
                        OwnerId = claim.OwnerId,
                        Location = claim.Location,
                        X = claim.X,
                        Y = claim.Y,
                        Width = claim.Width,
                        Height = claim.Height,
                        Flags = claim.Flags,
                        Members = claim.Members.ToArray()
                    })
                    .OrderBy(claim => claim.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        private void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
                string temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Model, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not write {_path}: {ex.Message}");
            }
        }
    }

    /// <summary>One locked container tile.</summary>
    public sealed class ContainerLockInfo
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string OwnerName { get; init; } = "";
        public long OwnerId { get; init; }
        public bool AllowAll { get; init; }
        public IReadOnlyCollection<string> Members { get; init; } = Array.Empty<string>();

        public bool IsMember(string player) =>
            !string.IsNullOrWhiteSpace(player) &&
            (string.Equals(player, OwnerName, StringComparison.OrdinalIgnoreCase) ||
             Members.Any(member => string.Equals(member, player, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>A chest found near a tile.</summary>
    public sealed class ContainerRef
    {
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public string ItemId { get; init; } = "";
        public string ItemName { get; init; } = "";
    }

    /// <summary>Chest locks with owner/member access and best-effort server enforcement.</summary>
    public interface IContainerLockService
    {
        IReadOnlyList<ContainerLockInfo> All { get; }
        ContainerLockInfo? Get(string location, int tileX, int tileY);
        bool IsLocked(string location, int tileX, int tileY);
        bool CanAccess(string player, string location, int tileX, int tileY);
        IReadOnlyList<ContainerRef> FindChestsNear(string location, int tileX, int tileY, int radius = 2);

        string? Lock(string actor, string location, int tileX, int tileY, bool allowAll = false);
        string? Unlock(string actor, string location, int tileX, int tileY);
        string? AddMember(string actor, string location, int tileX, int tileY, string player);
        string? RemoveMember(string actor, string location, int tileX, int tileY, string player);
        string? SetAllowAll(string actor, string location, int tileX, int tileY, bool allowAll);
    }

    internal sealed class PluginContainerLockService : IContainerLockService
    {
        private sealed class LockFile
        {
            public List<LockDto> Locks { get; set; } = new();
        }

        private sealed class LockDto
        {
            public string Location { get; set; } = "";
            public int TileX { get; set; }
            public int TileY { get; set; }
            public string OwnerName { get; set; } = "";
            public long OwnerId { get; set; }
            public bool AllowAll { get; set; }
            public List<string> Members { get; set; } = new();
        }

        private readonly PluginAccess _access;
        private static readonly object _sync = new();
        private static LockFile? _model;
        private static string _path = "";

        public PluginContainerLockService(PluginAccess access)
        {
            _access = access;
        }

        /// <summary>Container locks use the same shared protection store as claims.</summary>
        public static void ConfigureSharedStore(string dataDirectory)
        {
            string path = Path.Combine(dataDirectory, "container-locks.json");
            lock (_sync)
            {
                if (string.Equals(_path, path, StringComparison.OrdinalIgnoreCase))
                    return;
                _path = path;
                _model = null;
            }
        }

        public IReadOnlyList<ContainerLockInfo> All => Snapshot();

        public ContainerLockInfo? Get(string location, int tileX, int tileY) =>
            Snapshot().FirstOrDefault(lockInfo =>
                string.Equals(lockInfo.Location, location, StringComparison.OrdinalIgnoreCase) &&
                lockInfo.TileX == tileX && lockInfo.TileY == tileY);

        public bool IsLocked(string location, int tileX, int tileY) =>
            Get(location, tileX, tileY) != null;

        public bool CanAccess(string player, string location, int tileX, int tileY)
        {
            if (string.IsNullOrWhiteSpace(player) || OpStore.IsOpName(player))
                return true;
            ContainerLockInfo? lockInfo = Get(location, tileX, tileY);
            return lockInfo == null || lockInfo.AllowAll || lockInfo.IsMember(player);
        }

        public IReadOnlyList<ContainerRef> FindChestsNear(string location, int tileX, int tileY, int radius = 2)
        {
            GameLocation? map = Game1.getLocationFromName(location);
            if (map?.objects == null)
                return Array.Empty<ContainerRef>();

            var results = new List<ContainerRef>();
            foreach (Chest chest in map.objects.Values.OfType<Chest>())
            {
                if (chest == null)
                    continue;
                int x = (int)chest.TileLocation.X;
                int y = (int)chest.TileLocation.Y;
                if (Math.Abs(x - tileX) <= radius && Math.Abs(y - tileY) <= radius)
                {
                    results.Add(new ContainerRef
                    {
                        Location = location,
                        TileX = x,
                        TileY = y,
                        ItemId = chest.QualifiedItemId,
                        ItemName = chest.DisplayName
                    });
                }
            }
            return results;
        }

        public string? Lock(string actor, string location, int tileX, int tileY, bool allowAll = false)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);
            if (string.IsNullOrWhiteSpace(actor))
                return "需要所有者。";
            if (Get(location, tileX, tileY) != null)
                return "该容器已经被锁定。";

            lock (_sync)
            {
                Model.Locks.Add(new LockDto
                {
                    Location = location,
                    TileX = tileX,
                    TileY = tileY,
                    OwnerName = actor.Trim(),
                    OwnerId = 0,
                    AllowAll = allowAll,
                    Members = new List<string>()
                });
                SaveLocked();
            }
            return null;
        }

        public string? Unlock(string actor, string location, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            lock (_sync)
            {
                LockDto? lockInfo = Model.Locks.FirstOrDefault(value =>
                    string.Equals(value.Location, location, StringComparison.OrdinalIgnoreCase) &&
                    value.TileX == tileX && value.TileY == tileY);
                if (lockInfo == null)
                    return "该容器没有锁定。";
                if (!CanManage(lockInfo, actor))
                    return "只有所有者或管理员可以解锁。";
                Model.Locks.Remove(lockInfo);
                SaveLocked();
            }
            return null;
        }

        public string? AddMember(string actor, string location, int tileX, int tileY, string player)
        {
            if (string.IsNullOrWhiteSpace(player))
                return "需要玩家名。";

            lock (_sync)
            {
                LockDto? lockInfo = FindLocked(location, tileX, tileY);
                if (lockInfo == null)
                    return "该容器没有锁定。";
                if (!CanManage(lockInfo, actor))
                    return "只有所有者或管理员可以添加成员。";
                if (!lockInfo.Members.Any(value =>
                        string.Equals(value, player, StringComparison.OrdinalIgnoreCase)))
                {
                    lockInfo.Members.Add(player.Trim());
                    SaveLocked();
                }
            }
            return null;
        }

        public string? RemoveMember(string actor, string location, int tileX, int tileY, string player)
        {
            lock (_sync)
            {
                LockDto? lockInfo = FindLocked(location, tileX, tileY);
                if (lockInfo == null)
                    return "该容器没有锁定。";
                if (!CanManage(lockInfo, actor))
                    return "只有所有者或管理员可以移除成员。";
                lockInfo.Members.RemoveAll(value =>
                    string.Equals(value, player, StringComparison.OrdinalIgnoreCase));
                SaveLocked();
            }
            return null;
        }

        public string? SetAllowAll(string actor, string location, int tileX, int tileY, bool allowAll)
        {
            lock (_sync)
            {
                LockDto? lockInfo = FindLocked(location, tileX, tileY);
                if (lockInfo == null)
                    return "该容器没有锁定。";
                if (!CanManage(lockInfo, actor))
                    return "只有所有者或管理员可以修改。";
                lockInfo.AllowAll = allowAll;
                SaveLocked();
            }
            return null;
        }

        private LockDto? FindLocked(string location, int tileX, int tileY) =>
            Model.Locks.FirstOrDefault(value =>
                string.Equals(value.Location, location, StringComparison.OrdinalIgnoreCase) &&
                value.TileX == tileX && value.TileY == tileY);

        private static bool CanManage(LockDto lockInfo, string actor) =>
            OpStore.IsOpName(actor ?? "") ||
            string.Equals(lockInfo.OwnerName, actor, StringComparison.OrdinalIgnoreCase);

        private LockFile Model
        {
            get
            {
                if (_model != null)
                    return _model;

                _model = new LockFile();
                try
                {
                    if (File.Exists(_path))
                    {
                        LockFile? loaded = JsonSerializer.Deserialize<LockFile>(
                            File.ReadAllText(_path),
                            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (loaded != null)
                            _model = loaded;
                    }
                }
                catch (Exception ex)
                {
                    CorruptFileGuard.Quarantine(_path, ex);
                }
                return _model;
            }
        }

        private IReadOnlyList<ContainerLockInfo> Snapshot()
        {
            lock (_sync)
            {
                return Model.Locks
                    .Select(lockInfo => new ContainerLockInfo
                    {
                        Location = lockInfo.Location,
                        TileX = lockInfo.TileX,
                        TileY = lockInfo.TileY,
                        OwnerName = lockInfo.OwnerName,
                        OwnerId = lockInfo.OwnerId,
                        AllowAll = lockInfo.AllowAll,
                        Members = lockInfo.Members.ToArray()
                    })
                    .OrderBy(lockInfo => lockInfo.Location, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(lockInfo => lockInfo.TileX)
                    .ThenBy(lockInfo => lockInfo.TileY)
                    .ToArray();
            }
        }

        private void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");
                string temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Model, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not write {_path}: {ex.Message}");
            }
        }
    }
}
