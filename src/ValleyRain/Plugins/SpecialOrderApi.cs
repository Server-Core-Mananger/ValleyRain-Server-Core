#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.SpecialOrders;

namespace ValleyRain
{
    /// <summary>Snapshot of one special order.</summary>
    public sealed class SpecialOrderInfo
    {
        public string Key { get; init; } = "";
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public string Requester { get; init; } = "";
        public string State { get; init; } = "";
        public int DaysLeft { get; init; }
        public int MoneyReward { get; init; }
        public IReadOnlyList<string> Objectives { get; init; } = Array.Empty<string>();
    }

    /// <summary>Read and start/complete Community Center style special orders.</summary>
    public interface ISpecialOrderService
    {
        IReadOnlyList<SpecialOrderInfo> Active { get; }
        IReadOnlyList<SpecialOrderInfo> Available { get; }
        IReadOnlyList<string> CompletedKeys { get; }

        SpecialOrderInfo? Get(string key);

        /// <summary>Starts a special order by id. Returns null on success.</summary>
        string? Start(string orderId);

        /// <summary>Fills every objective and runs the completion check.</summary>
        bool ForceComplete(string key);
    }

    internal sealed class PluginSpecialOrderService : ISpecialOrderService
    {
        private readonly PluginAccess _access;

        public PluginSpecialOrderService(PluginAccess access)
        {
            _access = access;
        }

        public IReadOnlyList<SpecialOrderInfo> Active =>
            Game1.player?.team?.specialOrders?
                .Where(order => order != null)
                .Select((order, index) => Describe(order, index))
                .ToArray() ?? Array.Empty<SpecialOrderInfo>();

        public IReadOnlyList<SpecialOrderInfo> Available =>
            Game1.player?.team?.availableSpecialOrders?
                .Where(order => order != null)
                .Select((order, index) => Describe(order, index))
                .ToArray() ?? Array.Empty<SpecialOrderInfo>();

        public IReadOnlyList<string> CompletedKeys =>
            Game1.player?.team?.completedSpecialOrders?.ToArray() ?? Array.Empty<string>();

        public SpecialOrderInfo? Get(string key)
        {
            SpecialOrder? order = Find(key);
            return order == null ? null : Describe(order, 0);
        }

        public string? Start(string orderId)
        {
            if (!_access.Has(PluginPermissions.World))
                return _access.Denied(PluginPermissions.World);

            string id = (orderId ?? "").Trim();
            if (id.Length == 0)
                return "订单 id 不能为空。";

            var team = Game1.player?.team;
            if (team == null)
                return "玩家队伍尚未初始化。";
            if (team.SpecialOrderActive(id))
                return $"订单 '{id}' 已经在进行中。";

            try
            {
                team.AddSpecialOrder(id, null, forceRepeatable: false);
                return team.SpecialOrderActive(id) ? null : $"订单 '{id}' 未能启动（可能不满足条件或已重复）。";
            }
            catch (Exception ex)
            {
                return $"启动订单失败：{ex.Message}";
            }
        }

        public bool ForceComplete(string key)
        {
            if (!_access.Has(PluginPermissions.World))
            {
                Log.Warn("Plugins", _access.Denied(PluginPermissions.World));
                return false;
            }

            SpecialOrder? order = Find(key);
            if (order == null)
                return false;

            try
            {
                foreach (var objective in order.objectives)
                    objective?.SetCount(objective.GetMaxCount());
                order.CheckCompletion();
                return order.questState.Value == SpecialOrderStatus.Complete;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"完成订单 '{key}' 失败：{ex.Message}");
                return false;
            }
        }

        private static SpecialOrder? Find(string key) =>
            Game1.player?.team?.specialOrders?
                .FirstOrDefault(order => order != null &&
                    string.Equals(order.questKey.Value, key, StringComparison.OrdinalIgnoreCase));

        private static SpecialOrderInfo Describe(SpecialOrder order, int index) => new()
        {
            Key = order.questKey.Value ?? "",
            Index = index,
            Name = order.GetName() ?? "",
            Description = order.GetDescription() ?? "",
            Requester = order.requester.Value ?? "",
            State = order.questState.Value.ToString(),
            DaysLeft = order.GetDaysLeft(),
            MoneyReward = order.GetMoneyReward(),
            Objectives = order.GetObjectiveDescriptions()?.ToArray() ?? Array.Empty<string>()
        };
    }
}
