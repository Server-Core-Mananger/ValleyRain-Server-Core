#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Quests;
using StardewValley.TerrainFeatures;

namespace ValleyRain
{
    /// <summary>
    /// Server-side operations that have no client-facing UI on a dedicated host: weather, mail,
    /// quests, achievements, farm animals and crop cleanup. Every mutation is flushed through
    /// <c>Multiplayer.UpdateLate(forceSync: true)</c> so vanilla clients see it immediately.
    /// </summary>
    internal static class ServerAdminActions
    {
        public static string DisplayWeather(string weatherId) => weatherId switch
        {
            Game1.weather_rain => "下雨",
            Game1.weather_lightning => "雷雨",
            Game1.weather_snow => "下雪",
            Game1.weather_debris => "大风",
            Game1.weather_green_rain => "绿雨",
            _ => "晴天"
        };

        public static string SetWeather(string rawWeather, bool tomorrow)
        {
            string weather = PluginWorldService.NormalizeWeather(rawWeather);

            if (tomorrow)
            {
                Game1.weatherForTomorrow = weather;
                Game1.netWorldState.Value.WeatherForTomorrow = weather;
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return $"明天的天气已设为{DisplayWeather(weather)}。";
            }

            Game1.isRaining = weather == Game1.weather_rain || weather == Game1.weather_green_rain;
            Game1.isSnowing = weather == Game1.weather_snow;
            Game1.isLightning = weather == Game1.weather_lightning;
            Game1.isDebrisWeather = weather == Game1.weather_debris;

            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;
                try { location.GetWeather().Weather = weather; }
                catch { }
            }

            Game1.netWorldState.Value.UpdateFromGame1();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return $"今天的天气已改为{DisplayWeather(weather)}（客户端会立即看到）。";
        }

        public static string SendMail(Farmer farmer, string mailId)
        {
            string id = (mailId ?? "").Trim();
            if (id.Length == 0)
                return "邮件 ID 不能为空。";

            farmer.mailForTomorrow.Add(id);
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return $"已把邮件 '{id}' 排入 {farmer.Name} 明天的邮箱。";
        }

        public static string AddQuest(Farmer farmer, string questId)
        {
            string id = (questId ?? "").Trim();
            if (id.Length == 0)
                return "任务 ID 不能为空。";

            farmer.addQuest(id);
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return $"已给 {farmer.Name} 添加任务 '{id}'。";
        }

        public static string RemoveQuest(Farmer farmer, string questId)
        {
            string id = (questId ?? "").Trim();
            if (id.Length == 0)
                return "任务 ID 不能为空。";

            farmer.removeQuest(id);
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return $"已从 {farmer.Name} 的任务列表移除 '{id}'。";
        }

        public static IReadOnlyList<string> ListQuests(Farmer farmer)
        {
            var lines = new List<string>();
            foreach (Quest quest in farmer.questLog)
            {
                if (quest == null)
                    continue;
                lines.Add($"  {quest.id.Value}（{quest.GetType().Name}）");
            }
            return lines;
        }

        public static string UnlockAchievement(Farmer farmer, string rawId)
        {
            if (string.Equals(rawId, "all", StringComparison.OrdinalIgnoreCase))
            {
                int added = 0;
                foreach (int key in Game1.achievements.Keys)
                {
                    if (farmer.achievements.Add(key))
                        added++;
                }
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return $"已为 {farmer.Name} 解锁全部成就（新增 {added} 项）。";
            }

            if (!int.TryParse(rawId, out int achievementId) || !Game1.achievements.ContainsKey(achievementId))
                return $"未知成就 ID '{rawId}'。";

            bool isNew = farmer.achievements.Add(achievementId);
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return isNew
                ? $"已为 {farmer.Name} 解锁成就 {achievementId}。"
                : $"{farmer.Name} 早已解锁成就 {achievementId}。";
        }

        public static IReadOnlyList<string> ListAnimals()
        {
            var lines = new List<string>();
            Farm? farm = Game1.getFarm();
            if (farm == null)
                return lines;

            int index = 1;
            foreach (Building building in farm.buildings)
            {
                if (building.GetIndoors() is not AnimalHouse house)
                    continue;

                foreach (long animalId in house.animalsThatLiveHere)
                {
                    farm.animals.TryGetValue(animalId, out FarmAnimal? animal);
                    string name = animal?.Name ?? animalId.ToString();
                    string type = animal?.type.Value ?? "?";
                    lines.Add($"  #{index++} {name}（{type}）@ {house.NameOrUniqueName}");
                }
            }
            return lines;
        }

        public static string RemoveAnimal(int index)
        {
            Farm? farm = Game1.getFarm();
            if (farm == null)
                return "农场尚未加载。";

            var animals = new List<(AnimalHouse House, long Id, string Name)>();
            foreach (Building building in farm.buildings)
            {
                if (building.GetIndoors() is not AnimalHouse house)
                    continue;

                foreach (long animalId in house.animalsThatLiveHere)
                {
                    farm.animals.TryGetValue(animalId, out FarmAnimal? animal);
                    animals.Add((house, animalId, animal?.Name ?? animalId.ToString()));
                }
            }

            if (index < 1 || index > animals.Count)
                return $"动物序号超出范围（1..{animals.Count}），可用 animal list 查看。";

            var target = animals[index - 1];
            target.House.animalsThatLiveHere.Remove(target.Id);
            farm.animals.Remove(target.Id);
            Game1.netWorldState.Value.UpdateFromGame1();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            return $"已移除动物 '{target.Name}'（{target.Id}）。";
        }

        public static int ClearCrops(string? locationName)
        {
            int removed = 0;
            foreach (GameLocation location in Game1.locations)
            {
                if (location == null)
                    continue;

                if (!string.IsNullOrWhiteSpace(locationName) &&
                    !string.Equals(location.NameOrUniqueName, locationName.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (HoeDirt dirt in location.terrainFeatures.Values.OfType<HoeDirt>())
                {
                    if (dirt.crop == null)
                        continue;

                    dirt.crop = null;
                    dirt.state.Value = 0;
                    removed++;
                }
            }

            if (removed > 0)
                GameInternals.Multiplayer.UpdateLate(forceSync: true);

            return removed;
        }
    }
}
