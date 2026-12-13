#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Quests;

namespace ValleyRain
{
    /// <summary>One quest in a player's quest log.</summary>
    public sealed class QuestInfo
    {
        public string PlayerName { get; init; } = "";
        public long PlayerId { get; init; }

        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public bool Completed { get; init; }
        public bool Accepted { get; init; }
        public bool Daily { get; init; }
        public bool Hidden { get; init; }
        public bool Timed { get; init; }
        public int DaysLeft { get; init; }
        public int MoneyReward { get; init; }
        public string RewardDescription { get; init; } = "";
        public int QuestType { get; init; }
        public IReadOnlyList<string> Objectives { get; init; } = Array.Empty<string>();
    }

    /// <summary>Quest log queries and mutations for online players.</summary>
    public interface IQuestService
    {
        IReadOnlyList<QuestInfo> ForPlayer(string player);
        IReadOnlyList<QuestInfo> ForPlayer(long playerId);

        /// <summary>Quests of every online farmhand (including the virtual host).</summary>
        IReadOnlyList<QuestInfo> AllOnline { get; }

        QuestInfo? Find(string player, string questId);
        bool Has(string player, string questId);

        /// <summary>
        /// Adds a quest by its data id. Requires <c>players</c>. Quest logs are owned by the
        /// client, so changes are only visible for the host player; remote vanilla clients keep
        /// their own log.
        /// </summary>
        string? Add(string player, string questId);

        /// <summary>Marks a quest complete (host-visible only). Requires <c>players</c>.</summary>
        string? Complete(string player, string questId);

        /// <summary>Removes a quest from the log (host-visible only). Requires <c>players</c>.</summary>
        string? Remove(string player, string questId);
    }

    internal sealed class PluginQuestService : IQuestService
    {
        private readonly PluginAccess _access;
        private readonly PluginPlayerService _players;

        public PluginQuestService(PluginAccess access, PluginPlayerService players)
        {
            _access = access;
            _players = players;
        }

        public IReadOnlyList<QuestInfo> ForPlayer(string player) =>
            Map(_players.Find(player));

        public IReadOnlyList<QuestInfo> ForPlayer(long playerId) =>
            Map(_players.Find(playerId));

        public IReadOnlyList<QuestInfo> AllOnline
        {
            get
            {
                var entries = new List<QuestInfo>();
                foreach (IPlayer player in _players.Online)
                    entries.AddRange(Map(_players.Find(player.Id)));
                return entries;
            }
        }

        public QuestInfo? Find(string player, string questId)
        {
            if (string.IsNullOrWhiteSpace(questId))
                return null;
            return Map(_players.Find(player))
                .FirstOrDefault(quest => string.Equals(quest.Id, questId, StringComparison.OrdinalIgnoreCase));
        }

        public bool Has(string player, string questId)
        {
            if (string.IsNullOrWhiteSpace(questId))
                return false;
            Farmer? farmer = Resolve(player);
            return farmer?.hasQuest(questId) ?? false;
        }

        public string? Add(string player, string questId)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (string.IsNullOrWhiteSpace(questId))
                return "需要任务 id。";

            Farmer? farmer = Resolve(player);
            if (farmer == null)
                return $"找不到在线玩家 '{player}'。";
            if (farmer.hasQuest(questId))
                return $"任务 '{questId}' 已经在日志中。";

            try
            {
                farmer.addQuest(questId.Trim());
                return farmer.hasQuest(questId.Trim()) ? null : $"未知任务 id：{questId}。";
            }
            catch (Exception ex)
            {
                return $"添加任务失败：{ex.Message}";
            }
        }

        public string? Complete(string player, string questId)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (string.IsNullOrWhiteSpace(questId))
                return "需要任务 id。";

            Farmer? farmer = Resolve(player);
            if (farmer == null)
                return $"找不到在线玩家 '{player}'。";
            if (!farmer.hasQuest(questId))
                return $"任务 '{questId}' 不在日志中。";

            try
            {
                farmer.completeQuest(questId.Trim());
                return null;
            }
            catch (Exception ex)
            {
                return $"完成任务失败：{ex.Message}";
            }
        }

        public string? Remove(string player, string questId)
        {
            if (!_access.Has(PluginPermissions.Players))
                return _access.Denied(PluginPermissions.Players);
            if (string.IsNullOrWhiteSpace(questId))
                return "需要任务 id。";

            Farmer? farmer = Resolve(player);
            if (farmer == null)
                return $"找不到在线玩家 '{player}'。";
            if (!farmer.hasQuest(questId))
                return $"任务 '{questId}' 不在日志中。";

            farmer.removeQuest(questId.Trim());
            return null;
        }

        private Farmer? Resolve(string player) => _players.Find(player) is { } target
            ? PluginPlayers.Resolve(target.Id)
            : null;

        private static IReadOnlyList<QuestInfo> Map(IPlayer? player)
        {
            if (player == null)
                return Array.Empty<QuestInfo>();

            Farmer? farmer = PluginPlayers.Resolve(player.Id);
            if (farmer?.questLog == null)
                return Array.Empty<QuestInfo>();

            var entries = new List<QuestInfo>();
            foreach (Quest quest in farmer.questLog)
            {
                if (quest == null)
                    continue;
                try
                {
                    entries.Add(new QuestInfo
                    {
                        PlayerName = farmer.Name,
                        PlayerId = farmer.UniqueMultiplayerID,
                        Id = quest.id.Value ?? "",
                        Title = quest.GetName() ?? "",
                        Description = quest.GetDescription() ?? "",
                        Completed = quest.completed.Value,
                        Accepted = quest.accepted.Value,
                        Daily = quest.dailyQuest.Value,
                        Hidden = quest.IsHidden(),
                        Timed = quest.IsTimedQuest(),
                        DaysLeft = quest.GetDaysLeft(),
                        MoneyReward = quest.GetMoneyReward(),
                        RewardDescription = quest.rewardDescription.Value ?? "",
                        QuestType = quest.questType.Value,
                        Objectives = quest.GetObjectiveDescriptions()?.ToArray() ?? Array.Empty<string>()
                    });
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"Could not read quest '{quest.id.Value}' of '{farmer.Name}': {ex.Message}");
                }
            }
            return entries;
        }
    }
}
