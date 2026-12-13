#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Monsters;

namespace ValleyRain
{
    /// <summary>One live monster in a location.</summary>
    public sealed class MonsterInfo
    {
        public string Name { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Location { get; init; } = "";
        public int TileX { get; init; }
        public int TileY { get; init; }
        public int Health { get; init; }
        public int MaxHealth { get; init; }
        public int DamageToFarmer { get; init; }
        public bool IsMineMonster { get; init; }
        public bool IsElite { get; init; }
        public int ExperienceGained { get; init; }
    }

    /// <summary>Inspect, damage, remove and spawn monsters on the server.</summary>
    public interface IMonsterService
    {
        IReadOnlyList<MonsterInfo> All(string? locationName = null);
        MonsterInfo? Get(string locationName, int tileX, int tileY);
        int Count(string? locationName = null);

        /// <summary>Available monster type names for <see cref="Spawn"/>.</summary>
        IReadOnlyList<string> Types { get; }

        /// <summary>Applies damage and returns the remaining health, or -1 when not found.</summary>
        int Damage(string locationName, int tileX, int tileY, int amount, string? player = null);

        bool Kill(string locationName, int tileX, int tileY);
        bool Remove(string locationName, int tileX, int tileY);

        /// <summary>Spawns a monster by type name. Returns null on success.</summary>
        string? Spawn(string locationName, int tileX, int tileY, string monsterType);
    }

    internal sealed class PluginMonsterService : IMonsterService
    {
        private static readonly Lazy<Type[]> MonsterTypes = new(() =>
        {
            try
            {
                return typeof(Monster).Assembly.GetTypes()
                    .Where(type => !type.IsAbstract && typeof(Monster).IsAssignableFrom(type))
                    .OrderBy(type => type.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types
                    .Where(type => type != null && !type.IsAbstract && typeof(Monster).IsAssignableFrom(type))
                    .Select(type => type!)
                    .OrderBy(type => type.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        });

        private readonly PluginAccess _access;

        public PluginMonsterService(PluginAccess access)
        {
            _access = access;
        }

        public IReadOnlyList<MonsterInfo> All(string? locationName = null)
        {
            var result = new List<MonsterInfo>();
            IEnumerable<GameLocation> locations;
            if (string.IsNullOrWhiteSpace(locationName))
            {
                locations = Game1.locations;
            }
            else
            {
                GameLocation? single = Game1.getLocationFromName(locationName!);
                locations = single == null ? Array.Empty<GameLocation>() : new[] { single };
            }

            foreach (GameLocation location in locations)
            {
                foreach (NPC character in location.characters)
                {
                    if (character is Monster monster)
                        result.Add(Describe(location, monster));
                }
            }

            return result;
        }

        public MonsterInfo? Get(string locationName, int tileX, int tileY) =>
            Find(locationName, tileX, tileY) is { } pair ? Describe(pair.Location, pair.Monster) : null;

        public int Count(string? locationName = null) => All(locationName).Count;

        public IReadOnlyList<string> Types =>
            MonsterTypes.Value.Select(type => type.Name).ToArray();

        public int Damage(string locationName, int tileX, int tileY, int amount, string? player = null)
        {
            if (!_access.Has(PluginPermissions.World))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
                return -1;
            }

            (GameLocation Location, Monster Monster)? pair = Find(locationName, tileX, tileY);
            if (pair == null)
                return -1;

            Farmer? farmer = string.IsNullOrWhiteSpace(player) ? null : PluginPlayers.ResolveByName(player!);
            try
            {
                pair.Value.Monster.takeDamage(Math.Max(0, amount), 0, 0, false, 0, farmer!);
                return pair.Value.Monster.Health;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"攻击怪物失败：{ex.Message}");
                return -1;
            }
        }

        public bool Kill(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
                return false;
            }

            (GameLocation Location, Monster Monster)? pair = Find(locationName, tileX, tileY);
            if (pair == null)
                return false;

            try
            {
                // 用当前血量作为伤害：超大数值会让部分怪物的血量溢出成负数而不触发死亡流程。
                Monster monster = pair.Value.Monster;
                int health = Math.Max(1, monster.Health);
                monster.takeDamage(health, 0, 0, false, 0, (Farmer?)null!);

                // 死亡清理由战斗代码负责，这里保证 Kill 之后怪物确实从地点里消失。
                pair.Value.Location.characters.Remove(monster);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"击杀怪物失败：{ex.Message}");
                return false;
            }
        }

        public bool Remove(string locationName, int tileX, int tileY)
        {
            if (!_access.Has(PluginPermissions.World))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
                return false;
            }

            (GameLocation Location, Monster Monster)? pair = Find(locationName, tileX, tileY);
            if (pair == null)
                return false;
            pair.Value.Location.characters.Remove(pair.Value.Monster);
            return true;
        }

        public string? Spawn(string locationName, int tileX, int tileY, string monsterType)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            GameLocation? location = Game1.getLocationFromName(locationName ?? "");
            if (location == null)
                return $"找不到地点 '{locationName}'。";

            Type? type = MonsterTypes.Value.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, monsterType, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.FullName, monsterType, StringComparison.OrdinalIgnoreCase));
            if (type == null)
                return $"未知怪物类型 '{monsterType}'。可用：{string.Join(", ", Types.Take(20))}...";

            Monster? monster = Create(type, new Vector2(tileX, tileY), location);
            if (monster == null)
                return $"无法创建怪物 '{monsterType}'（缺少 Vector2 构造函数）。";

            try
            {
                location.characters.Add(monster);
                monster.currentLocation = location;
                try { monster.InitializeForLocation(location); } catch { }
                // 某些怪物构造函数/初始化会随机化位置，这里强制回到调用方给的坐标。
                monster.Position = new Vector2(tileX * 64f, tileY * 64f);
                return null;
            }
            catch (Exception ex)
            {
                return $"生成怪物失败：{ex.Message}";
            }
        }

        private static Monster? Create(Type type, Vector2 tile, GameLocation location)
        {
            Vector2 pixel = new(tile.X * 64f, tile.Y * 64f);
            foreach (ConstructorInfo constructor in type.GetConstructors())
            {
                ParameterInfo[] parameters = constructor.GetParameters();
                try
                {
                    if (parameters.Length == 1 && parameters[0].ParameterType == typeof(Vector2))
                        return constructor.Invoke(new object[] { pixel }) as Monster;
                    if (parameters.Length == 2 &&
                        parameters[0].ParameterType == typeof(Vector2) &&
                        parameters[1].ParameterType == typeof(string))
                    {
                        return constructor.Invoke(new object[] { pixel, type.Name }) as Monster;
                    }
                }
                catch
                {
                    // Try the next constructor.
                }
            }
            return null;
        }

        private static (GameLocation Location, Monster Monster)? Find(string locationName, int tileX, int tileY)
        {
            GameLocation? location = Game1.getLocationFromName(locationName ?? "");
            if (location == null)
                return null;
            foreach (NPC character in location.characters)
            {
                if (character is not Monster monster)
                    continue;
                if ((int)(monster.Position.X / 64f) == tileX && (int)(monster.Position.Y / 64f) == tileY)
                    return (location, monster);
            }
            return null;
        }

        private static MonsterInfo Describe(GameLocation location, Monster monster) => new()
        {
            Name = monster.Name ?? "",
            DisplayName = string.IsNullOrWhiteSpace(monster.displayName) ? (monster.Name ?? "") : monster.displayName,
            Location = location.NameOrUniqueName,
            TileX = (int)(monster.Position.X / 64f),
            TileY = (int)(monster.Position.Y / 64f),
            Health = monster.Health,
            MaxHealth = monster.MaxHealth,
            DamageToFarmer = monster.DamageToFarmer,
            IsMineMonster = monster.mineMonster.Value,
            IsElite = monster.isHardModeMonster.Value,
            ExperienceGained = monster.ExperienceGained
        };
    }
}
