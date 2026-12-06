#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using ValleyRain;

namespace ProtectionPlugin
{
    /// <summary>
    /// 示例保护插件：演示 Paper 风格命令构建器、监听器优先级、容器锁与矩形圈地。
    /// 服务器侧为尽力执行：未授权开箱会收到提示并被推离，禁区可配置自动传送回原位。
    /// </summary>
    public sealed class ProtectionPlugin : IValleyPlugin, IPluginLifecycle
    {
        private IPluginContext _context = null!;
        private readonly Dictionary<long, long> _lastEntryWarn = new();

        public string Name => "ProtectionPlugin";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            context.PermissionService.Register("protection.lock", "锁定/解锁附近箱子", false);
            context.PermissionService.Register("protection.claim", "创建与管理自己的区域", false);
            context.PermissionService.Register("protection.admin", "管理任意区域与箱子成员", false);

            RegisterCommands(context);
            RegisterListeners(context);
        }

        public void OnLoad(IPluginContext context) => _context = context;
        public void OnEnable() => _context.Logger.Info("ProtectionPlugin 已启用。");
        public void OnDisable() => _context.Logger.Info("ProtectionPlugin 已停用。");
        public void OnUnload() => _lastEntryWarn.Clear();
        public void Shutdown() => _context.Logger.Info("ProtectionPlugin 已卸载。");

        private void RegisterCommands(IPluginContext context)
        {
            context.Commands.Create("lock")
                .Description("锁定附近的一个箱子。")
                .Usage("lock")
                .Permission("protection.lock")
                .Cooldown(TimeSpan.FromSeconds(2))
                .Executor(LockChest)
                .Register();

            context.Commands.Create("unlock")
                .Description("解锁附近的一个箱子。")
                .Usage("unlock")
                .Permission("protection.lock")
                .Cooldown(TimeSpan.FromSeconds(2))
                .Executor(UnlockChest)
                .Register();

            context.Commands.Create("lockaccess")
                .Description("管理附近箱子的访问成员。")
                .Usage("lockaccess <add|remove> <player>")
                .Permission("protection.lock")
                .Executor(LockAccess)
                .Register();

            context.Commands.Create("claim")
                .Description("创建/删除/管理矩形区域。")
                .Usage("claim <create|delete|add|remove|flag|list|info|here> ...")
                .Permission("protection.claim")
                .Executor(Claim)
                .Register();
        }

        private void RegisterListeners(IPluginContext context)
        {
            context.Events.Subscribe<ContainerOpenAttemptEventArgs>(
                OnContainerOpen, EventPriority.Highest, ignoreCancelled: false);
            context.Events.Subscribe<PlayerMovedEventArgs>(
                OnPlayerMoved, EventPriority.Normal, ignoreCancelled: false);
        }

        private void OnContainerOpen(ContainerOpenAttemptEventArgs args)
        {
            if (!_context.ContainerLocks.IsLocked(args.Location, args.TileX, args.TileY))
                return;
            if (_context.ContainerLocks.CanAccess(args.PlayerName, args.Location, args.TileX, args.TileY))
                return;

            args.Cancel = true;
            args.CancelMessage = "这个箱子已被锁定，你不在访问名单中。";
        }

        private void OnPlayerMoved(PlayerMovedEventArgs args)
        {
            if (string.IsNullOrWhiteSpace(args.FromLocation))
                return;
            if (_context.Claims.CanEnter(args.PlayerName, args.ToLocation, args.ToTileX, args.ToTileY))
                return;

            IPlayer? player = _context.Players.Find(args.PlayerId);
            if (player == null)
                return;

            long now = Environment.TickCount64;
            if (_lastEntryWarn.TryGetValue(args.PlayerId, out long last) && now - last < 1500)
                return;
            _lastEntryWarn[args.PlayerId] = now;

            player.TeleportTo(args.FromLocation, args.FromTileX, args.FromTileY);
            player.Message("这片区域受保护，你不能进入。");
        }

        private void LockChest(PluginCommandContext ctx)
        {
            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }

            ContainerRef? chest = _context.ContainerLocks
                .FindChestsNear(player.LocationName, (int)player.TileX, (int)player.TileY, 3)
                .FirstOrDefault(candidate => !_context.ContainerLocks.IsLocked(
                    candidate.Location, candidate.TileX, candidate.TileY));
            if (chest == null)
            {
                ctx.ReplyError("附近没有可锁定的箱子。");
                return;
            }

            string? error = _context.ContainerLocks.Lock(
                ctx.SenderName, chest.Location, chest.TileX, chest.TileY);
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已锁定 {chest.Location} ({chest.TileX},{chest.TileY}) 的 {chest.ItemName}。用 /lockaccess add <玩家> 授权。");
        }

        private void UnlockChest(PluginCommandContext ctx)
        {
            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }

            ContainerLockInfo? locked = _context.ContainerLocks
                .FindChestsNear(player.LocationName, (int)player.TileX, (int)player.TileY, 3)
                .Select(chest => _context.ContainerLocks.Get(chest.Location, chest.TileX, chest.TileY))
                .FirstOrDefault(lockInfo => lockInfo != null);
            if (locked == null)
            {
                ctx.ReplyError("附近没有已锁定的箱子。");
                return;
            }

            string? error = _context.ContainerLocks.Unlock(
                ctx.SenderName, locked.Location, locked.TileX, locked.TileY);
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已解锁 {locked.Location} ({locked.TileX},{locked.TileY})。");
        }

        private void LockAccess(PluginCommandContext ctx)
        {
            if (ctx.Arguments.Length < 2)
            {
                ctx.ReplyError("用法：/lockaccess <add|remove> <player>");
                return;
            }

            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }

            ContainerLockInfo? locked = _context.ContainerLocks
                .FindChestsNear(player.LocationName, (int)player.TileX, (int)player.TileY, 3)
                .Select(chest => _context.ContainerLocks.Get(chest.Location, chest.TileX, chest.TileY))
                .FirstOrDefault(lockInfo => lockInfo != null);
            if (locked == null)
            {
                ctx.ReplyError("附近没有已锁定的箱子。");
                return;
            }

            string action = ctx.Arguments[0].ToLowerInvariant();
            string target = ctx.Arguments[1];
            string? error = action switch
            {
                "add" => _context.ContainerLocks.AddMember(
                    ctx.SenderName, locked.Location, locked.TileX, locked.TileY, target),
                "remove" => _context.ContainerLocks.RemoveMember(
                    ctx.SenderName, locked.Location, locked.TileX, locked.TileY, target),
                _ => "用法：/lockaccess <add|remove> <player>"
            };

            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已更新 {target} 对箱子 ({locked.TileX},{locked.TileY}) 的访问权限。");
        }

        private void Claim(PluginCommandContext ctx)
        {
            if (ctx.Arguments.Length == 0)
            {
                ctx.Reply("用法：/claim <create|delete|add|remove|flag|list|info|here> ...");
                return;
            }

            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }

            string action = ctx.Arguments[0].ToLowerInvariant();
            switch (action)
            {
                case "create":
                    CreateClaim(ctx, player);
                    break;
                case "delete":
                    DeleteClaim(ctx);
                    break;
                case "add":
                case "remove":
                    ModifyMember(ctx, action);
                    break;
                case "flag":
                    SetFlag(ctx);
                    break;
                case "list":
                    ListClaims(ctx, player);
                    break;
                case "info":
                    ShowClaim(ctx, player);
                    break;
                case "here":
                    ClaimAtPlayer(ctx, player);
                    break;
                default:
                    ctx.ReplyError("用法：/claim <create|delete|add|remove|flag|list|info|here> ...");
                    break;
            }
        }

        private void CreateClaim(PluginCommandContext ctx, IPlayer player)
        {
            if (ctx.Arguments.Length < 4 ||
                !int.TryParse(ctx.Arguments[2], out int width) ||
                !int.TryParse(ctx.Arguments[3], out int height))
            {
                ctx.ReplyError("用法：/claim create <名字> <宽> <高>");
                return;
            }

            int x = (int)player.TileX - width / 2;
            int y = (int)player.TileY - height / 2;
            string? error = _context.Claims.Create(
                ctx.Arguments[1],
                ctx.SenderName,
                player.LocationName,
                x, y, width, height,
                ClaimFlags.All,
                out Guid id);

            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已创建区域 '{ctx.Arguments[1]}'（{id}）：{player.LocationName} ({x},{y}) {width}x{height}。");
        }

        private void DeleteClaim(PluginCommandContext ctx)
        {
            if (ctx.Arguments.Length < 2)
            {
                ctx.ReplyError("用法：/claim delete <名字>");
                return;
            }

            ClaimInfo? claim = FindClaim(ctx.Arguments[1]);
            if (claim == null)
            {
                ctx.ReplyError("找不到区域。");
                return;
            }

            string? error = _context.Claims.Delete(claim.Id, ctx.SenderName);
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已删除区域 '{claim.Name}'。");
        }

        private void ModifyMember(PluginCommandContext ctx, string action)
        {
            if (ctx.Arguments.Length < 3)
            {
                ctx.ReplyError($"用法：/claim {action} <区域名> <玩家>");
                return;
            }

            ClaimInfo? claim = FindClaim(ctx.Arguments[1]);
            if (claim == null)
            {
                ctx.ReplyError("找不到区域。");
                return;
            }

            string? error = action == "add"
                ? _context.Claims.AddMember(claim.Id, ctx.SenderName, ctx.Arguments[2])
                : _context.Claims.RemoveMember(claim.Id, ctx.SenderName, ctx.Arguments[2]);
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已更新区域 '{claim.Name}' 的成员。");
        }

        private void SetFlag(PluginCommandContext ctx)
        {
            if (ctx.Arguments.Length < 4)
            {
                ctx.ReplyError("用法：/claim flag <区域名> <build|break|interact|container|crop|animal|denyentry|all> <on|off>");
                return;
            }

            ClaimInfo? claim = FindClaim(ctx.Arguments[1]);
            if (claim == null)
            {
                ctx.ReplyError("找不到区域。");
                return;
            }

            ClaimFlags? flag = ParseFlag(ctx.Arguments[2]);
            if (flag == null)
            {
                ctx.ReplyError("未知标志。可用：build、break、interact、container、crop、animal、denyentry、all。");
                return;
            }

            bool enabled = string.Equals(ctx.Arguments[3], "on", StringComparison.OrdinalIgnoreCase);
            ClaimFlags flags = claim.Flags;
            flags = enabled ? flags | flag.Value : flags & ~flag.Value;
            string? error = _context.Claims.SetFlags(claim.Id, ctx.SenderName, flags);
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"区域 '{claim.Name}' 的标志：{flags}");
        }

        private void ListClaims(PluginCommandContext ctx, IPlayer player)
        {
            IReadOnlyList<ClaimInfo> claims = _context.Claims.InLocation(player.LocationName);
            ctx.Reply($"{player.LocationName} 的区域：{claims.Count}");
            foreach (ClaimInfo claim in claims)
                ctx.Reply($"  {claim.Name}｜{claim.OwnerName}｜({claim.X},{claim.Y}) {claim.Width}x{claim.Height}｜{claim.Flags}");
        }

        private void ShowClaim(PluginCommandContext ctx, IPlayer player)
        {
            if (ctx.Arguments.Length < 2)
            {
                ctx.ReplyError("用法：/claim info <名字>");
                return;
            }

            ClaimInfo? claim = FindClaim(ctx.Arguments[1]);
            if (claim == null)
            {
                ctx.ReplyError("找不到区域。");
                return;
            }

            ctx.Reply($"{claim.Name}｜所有者 {claim.OwnerName}｜{claim.Location} ({claim.X},{claim.Y}) {claim.Width}x{claim.Height}");
            ctx.Reply($"标志：{claim.Flags}｜成员：{(claim.Members.Count == 0 ? "无" : string.Join(", ", claim.Members))}");
        }

        private void ClaimAtPlayer(PluginCommandContext ctx, IPlayer player)
        {
            IReadOnlyList<ClaimInfo> claims = _context.Claims.GetAllAt(
                player.LocationName, (int)player.TileX, (int)player.TileY);
            if (claims.Count == 0)
            {
                ctx.Reply("你当前不在任何区域中。");
                return;
            }

            foreach (ClaimInfo claim in claims)
                ctx.Reply($"{claim.Name}｜所有者 {claim.OwnerName}｜标志 {claim.Flags}");
        }

        private ClaimInfo? FindClaim(string name) =>
            _context.Claims.All.FirstOrDefault(claim =>
                string.Equals(claim.Name, name, StringComparison.OrdinalIgnoreCase));

        private static ClaimFlags? ParseFlag(string value) => value.ToLowerInvariant() switch
        {
            "build" => ClaimFlags.Build,
            "break" => ClaimFlags.Break,
            "interact" => ClaimFlags.Interact,
            "container" => ClaimFlags.Container,
            "crop" => ClaimFlags.Crop,
            "animal" => ClaimFlags.Animal,
            "denyentry" or "deny-entry" => ClaimFlags.DenyEntry,
            "all" => ClaimFlags.All,
            _ => null
        };
    }
}
