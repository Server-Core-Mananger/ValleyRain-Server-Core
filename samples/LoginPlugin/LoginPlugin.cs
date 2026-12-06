#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using ValleyRain;

namespace LoginPlugin
{
    /// <summary>插件配置：plugins/LoginPlugin/config.json。</summary>
    public sealed class LoginSettings
    {
        public bool Enabled { get; set; } = true;
        public int MinPasswordLength { get; set; } = 4;
        public int MaxPasswordLength { get; set; } = 64;

        /// <summary>未登录允许停留的秒数；0 = 不限制。这是唯一可靠的限制手段（客户端对自己的角色位置有权威）。</summary>
        public int LoginTimeoutSeconds { get; set; } = 90;
        public bool KickOnTimeout { get; set; } = true;

        /// <summary>
        /// 未登录时把玩家拉回进服位置。注意：星露谷客户端对自己的角色位置有最终权威，
        /// 服务端改坐标和发 WarpFarmer 都会被客户端忽略，真实客户端上基本拉不住；
        /// 想强制限制请用 <see cref="KickOnMove"/>。
        /// </summary>
        public bool FreezeUntilLogin { get; set; } = false;

        /// <summary>未登录时离开进服位置超过 <see cref="KickOnMoveTiles"/> 格就直接踢出（强制手段）。</summary>
        public bool KickOnMove { get; set; } = true;

        /// <summary>触发踢出的位移格数。</summary>
        public float KickOnMoveTiles { get; set; } = 2f;

        /// <summary>连续输错多少次密码后踢出；0 = 不限制。</summary>
        public int MaxLoginAttempts { get; set; } = 5;

        /// <summary>冻结期间重复提示的间隔（秒）。</summary>
        public int FreezePromptIntervalSeconds { get; set; } = 8;

        /// <summary>登录成功后是否向全服播报。</summary>
        public bool AnnounceLogin { get; set; } = false;

        // 提示语故意不写斜杠：部分客户端会把以 / 开头的聊天行吞掉，导致玩家“输入命令没反应”。
        public string RegisterPrompt { get; set; } = "请先注册：reg <密码> <确认密码>";
        public string LoginPrompt { get; set; } = "请先登录：login <密码>";
    }

    internal sealed class AccountRecord
    {
        public string Name { get; set; } = "";
        public string Salt { get; set; } = "";
        public string Hash { get; set; } = "";
        public int Iterations { get; set; } = 120000;
        public string CreatedAt { get; set; } = "";
    }

    /// <summary>
    /// 登录插件：玩家进服后必须先 /register 或 /login，否则聊天和大部分命令都会被拦截。
    ///
    /// 密码使用 PBKDF2-SHA256（每账号随机盐）保存到 plugins/LoginPlugin/data/accounts.json，
    /// 不保存明文。账号以 UniqueMultiplayerID 为主键，重进服务器仍然有效。
    /// </summary>
    public sealed class LoginPlugin : IValleyPlugin
    {
        private const int SaltSize = 16;
        private const int KeySize = 32;
        private const int DefaultIterations = 120000;

        private static readonly HashSet<string> AllowedBeforeLogin = new(StringComparer.OrdinalIgnoreCase)
        {
            "login", "register", "help", "motd"
        };

        private readonly Dictionary<long, AccountRecord> _accounts = new();
        private readonly HashSet<long> _authenticated = new();
        private readonly Dictionary<long, DateTime> _pendingSince = new();
        private readonly Dictionary<long, Anchor> _anchors = new();
        private readonly Dictionary<long, DateTime> _lastPromptAt = new();
        private readonly Dictionary<long, int> _failedAttempts = new();
        private readonly Dictionary<long, DateTime> _kickDue = new();

        /// <summary>发出踢出提示后等多久真正断开，留时间让玩家看到原因。</summary>
        private static readonly TimeSpan KickNoticeDelay = TimeSpan.FromSeconds(2);

        /// <summary>未登录玩家被钉住的位置（进服时记录，登录后丢弃）。</summary>
        private readonly struct Anchor
        {
            public Anchor(string location, float x, float y)
            {
                Location = location;
                X = x;
                Y = y;
            }

            public string Location { get; }
            public float X { get; }
            public float Y { get; }
        }

        private IPluginContext _context = null!;
        private LoginSettings _settings = null!;
        private string _accountsPath = "";

        public string Name => "LoginPlugin";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            _settings = context.GetConfig<LoginSettings>();
            _accountsPath = Path.Combine(context.DataDirectory, "accounts.json");
            Directory.CreateDirectory(context.DataDirectory);
            LoadAccounts();

            context.RegisterCommand("register", "register <密码> <确认密码>", "注册账号", Register);
            context.RegisterCommand("login", "login <密码>", "登录账号", Login);
            context.RegisterCommand("logout", "logout", "退出登录", Logout);
            context.RegisterCommand("resetpassword", "resetpassword <玩家>", "重置玩家密码（管理员）",
                ResetPassword, CommandPermission.Operator);

            context.Events.PlayerJoined += OnPlayerJoined;
            context.Events.PlayerLeft += OnPlayerLeft;
            context.Events.ChatMessage += OnChatMessage;
            context.Events.CommandExecuting += OnCommandExecuting;

            // 每 5 秒检查一次未登录超时。
            context.Game.Schedule(TimeSpan.FromSeconds(5), CheckTimeouts);

            // 未登录时把玩家钉在进服位置，每 100 毫秒校正一次。
            context.Game.Schedule(TimeSpan.FromMilliseconds(100), EnforceFreeze);

            context.Logger.Info($"登录系统已启用，已加载 {_accounts.Count} 个账号。");
        }

        // ------------------------------------------------------------ 事件

        private void OnPlayerJoined(PlayerEventArgs args)
        {
            if (!_settings.Enabled)
                return;

            _authenticated.Remove(args.PlayerId);
            _pendingSince[args.PlayerId] = DateTime.UtcNow;
            _anchors.Remove(args.PlayerId);
            _lastPromptAt[args.PlayerId] = DateTime.UtcNow;

            Send(args.PlayerId, _accounts.ContainsKey(args.PlayerId)
                ? _settings.LoginPrompt
                : _settings.RegisterPrompt);
        }

        private void OnPlayerLeft(PlayerEventArgs args)
        {
            _authenticated.Remove(args.PlayerId);
            _pendingSince.Remove(args.PlayerId);
            _anchors.Remove(args.PlayerId);
            _lastPromptAt.Remove(args.PlayerId);
            _failedAttempts.Remove(args.PlayerId);
            _kickDue.Remove(args.PlayerId);
        }

        private void OnChatMessage(ChatMessageEventArgs args)
        {
            if (!_settings.Enabled || _authenticated.Contains(args.PlayerId))
                return;

            args.Cancel = true;
            SendPrompt(args.PlayerId);
        }

        private void OnCommandExecuting(CommandEventArgs args)
        {
            if (!_settings.Enabled || _authenticated.Contains(args.PlayerId))
                return;
            if (AllowedBeforeLogin.Contains(args.Command))
                return;

            args.Cancel = true;
            args.CancelMessage = _accounts.ContainsKey(args.PlayerId)
                ? _settings.LoginPrompt
                : _settings.RegisterPrompt;
        }

        private void EnforceFreeze()
        {
            if (!_settings.Enabled)
                return;

            // 到期执行延迟踢出：提示先到，2 秒后再断开。
            foreach (var due in _kickDue.ToArray())
            {
                if (due.Value > DateTime.UtcNow)
                    continue;

                _kickDue.Remove(due.Key);
                string kickResult = _context.Game.RunCommand($"kick {due.Key}");
                if (kickResult.Contains("ERROR", StringComparison.OrdinalIgnoreCase))
                    _context.Logger.Warn($"踢出玩家 {due.Key} 失败：{kickResult}");
            }

            foreach (IPlayer player in _context.Players.Online)
            {
                // The host farmer is the server's own player, not a connecting client.
                if (player.IsHost)
                    continue;

                if (_authenticated.Contains(player.Id))
                {
                    _anchors.Remove(player.Id);
                    continue;
                }

                if (!_anchors.TryGetValue(player.Id, out Anchor anchor))
                {
                    // First tick after joining: pin them here.
                    _anchors[player.Id] = new Anchor(player.LocationName, player.TileX, player.TileY);
                    _context.Logger.Debug($"[冻结] 记录锚点 {player.Name} @ {player.LocationName} ({player.TileX:F1},{player.TileY:F1})");
                    continue;
                }

                if (!string.Equals(anchor.Location, player.LocationName, StringComparison.OrdinalIgnoreCase))
                {
                    // Walking through a door/map warp must not silently re-anchor the player
                    // (that would make KickOnMove trivial to bypass).
                    if (_settings.KickOnMove)
                    {
                        _context.Logger.Info($"{Describe(player.Name, player.Id)} 未登录就换了地图 " +
                            $"({anchor.Location} -> {player.LocationName})，已踢出。");
                        Send(player.Id, "未登录不能离开原地，已断开连接。请重新进入后立即用 reg <密码> <确认密码> 注册。");
                        _kickDue[player.Id] = DateTime.UtcNow + KickNoticeDelay;
                        _anchors.Remove(player.Id);
                        _lastPromptAt.Remove(player.Id);
                        _pendingSince.Remove(player.Id);
                        _failedAttempts.Remove(player.Id);
                        continue;
                    }

                    string? mapTeleportError = _context.Game.TeleportTo(
                        player.Id, anchor.Location, anchor.X, anchor.Y);
                    if (mapTeleportError != null)
                        _context.Logger.Warn($"[冻结] 换图后拉回 {player.Name} 失败：{mapTeleportError}");
                    SendFreezePrompt(player.Id);
                    continue;
                }

                float dx = Math.Abs(player.TileX - anchor.X);
                float dy = Math.Abs(player.TileY - anchor.Y);
                if (dx < 0.6f && dy < 0.6f)
                    continue;

                // 客户端对自己的角色位置有权威，服务端拉不回来；越过阈值就直接踢，
                // 这条限制完全由服务端掌握，客户端绕不过去。
                if (_settings.KickOnMove && (dx > _settings.KickOnMoveTiles || dy > _settings.KickOnMoveTiles))
                {
                    _context.Logger.Info($"{Describe(player.Name, player.Id)} 未登录就离开进服位置 {Math.Max(dx, dy):F1} 格，已踢出。");
                    Send(player.Id, "未登录不能离开原地，已断开连接。请重新进入后立即用 reg <密码> <确认密码> 注册。");
                    _kickDue[player.Id] = DateTime.UtcNow + KickNoticeDelay;
                    _anchors.Remove(player.Id);
                    _lastPromptAt.Remove(player.Id);
                    _pendingSince.Remove(player.Id);
                    _failedAttempts.Remove(player.Id);
                    continue;
                }

                if (!_settings.FreezeUntilLogin)
                {
                    SendFreezePrompt(player.Id);
                    continue;
                }

                _context.Logger.Debug($"[冻结] {player.Name} 离开锚点 ({player.TileX:F1},{player.TileY:F1}) -> ({anchor.X:F1},{anchor.Y:F1})");
                string? teleportError = _context.Game.Teleport(player.Id, anchor.X, anchor.Y);
                if (teleportError != null)
                    _context.Logger.Warn($"[冻结] 拉回 {player.Name} 失败：{teleportError}");
                SendFreezePrompt(player.Id);
            }
        }

        private void SendFreezePrompt(long playerId)
        {
            int interval = Math.Max(2, _settings.FreezePromptIntervalSeconds);
            if (_lastPromptAt.TryGetValue(playerId, out DateTime last) &&
                (DateTime.UtcNow - last).TotalSeconds < interval)
                return;

            _lastPromptAt[playerId] = DateTime.UtcNow;
            SendPrompt(playerId);
        }

        private void CheckTimeouts()
        {
            if (!_settings.Enabled || _settings.LoginTimeoutSeconds <= 0)
                return;

            DateTime cutoff = DateTime.UtcNow.AddSeconds(-_settings.LoginTimeoutSeconds);
            foreach (var pair in _pendingSince.ToArray())
            {
                if (_authenticated.Contains(pair.Key) || pair.Value > cutoff)
                    continue;

                _pendingSince.Remove(pair.Key);
                if (_settings.KickOnTimeout)
                {
                    Send(pair.Key, $"登录超时（{_settings.LoginTimeoutSeconds} 秒），已断开连接。");
                    _kickDue[pair.Key] = DateTime.UtcNow + KickNoticeDelay;
                    _anchors.Remove(pair.Key);
                    _lastPromptAt.Remove(pair.Key);
                    _failedAttempts.Remove(pair.Key);
                }
            }
        }

        // ------------------------------------------------------------ 命令

        private void Register(PluginCommandContext ctx)
        {
            if (!_settings.Enabled)
            {
                ctx.Reply("登录系统已关闭。");
                return;
            }
            if (_authenticated.Contains(ctx.SenderId))
            {
                ctx.Reply("你已经登录，无需重复注册。");
                return;
            }
            if (ctx.Arguments.Length != 2)
            {
                ctx.ReplyError("用法：reg <密码> <确认密码>（写成 /register 也可以）");
                return;
            }
            if (_accounts.ContainsKey(ctx.SenderId))
            {
                ctx.ReplyError("该角色已经注册，请使用 login <密码>。");
                return;
            }

            string password = ctx.Arguments[0];
            if (!ValidatePassword(password, ctx))
                return;
            if (password != ctx.Arguments[1])
            {
                ctx.ReplyError("两次输入的密码不一致。");
                return;
            }

            AccountRecord account = CreateAccount(ctx.SenderName, password);
            _accounts[ctx.SenderId] = account;
            _authenticated.Add(ctx.SenderId);
            _pendingSince.Remove(ctx.SenderId);
            _anchors.Remove(ctx.SenderId);
            _lastPromptAt.Remove(ctx.SenderId);
            _failedAttempts.Remove(ctx.SenderId);
            _kickDue.Remove(ctx.SenderId);
            SaveAccounts();

            ctx.Reply("注册成功，已自动登录。");
            if (_settings.AnnounceLogin && !string.IsNullOrWhiteSpace(ctx.SenderName))
                _context.BroadcastChat($"【提示】{ctx.SenderName} 已登录服务器。");
            _context.Logger.Info($"{Describe(ctx.SenderName, ctx.SenderId)} 注册并登录成功。");
        }

        private void Login(PluginCommandContext ctx)
        {
            if (!_settings.Enabled)
            {
                ctx.Reply("登录系统已关闭。");
                return;
            }
            if (_authenticated.Contains(ctx.SenderId))
            {
                ctx.Reply("你已经登录。");
                return;
            }
            if (ctx.Arguments.Length != 1)
            {
                ctx.ReplyError("用法：login <密码>");
                return;
            }
            if (!_accounts.TryGetValue(ctx.SenderId, out AccountRecord? account))
            {
                ctx.ReplyError("你还没有注册，请使用 reg <密码> <确认密码>。");
                return;
            }

            if (!VerifyPassword(account, ctx.Arguments[0]))
            {
                int failures = (_failedAttempts.TryGetValue(ctx.SenderId, out int had) ? had : 0) + 1;
                _failedAttempts[ctx.SenderId] = failures;
                _context.Logger.Warn($"{Describe(ctx.SenderName, ctx.SenderId)} 登录失败：密码错误（第 {failures} 次）。");

                if (_settings.MaxLoginAttempts > 0 && failures >= _settings.MaxLoginAttempts)
                {
                    _failedAttempts.Remove(ctx.SenderId);
                    ctx.ReplyError($"密码错误次数过多（{failures} 次），已断开连接。");
                    _kickDue[ctx.SenderId] = DateTime.UtcNow + KickNoticeDelay;
                    return;
                }

                ctx.ReplyError("密码错误。");
                return;
            }

            _authenticated.Add(ctx.SenderId);
            _pendingSince.Remove(ctx.SenderId);
            _anchors.Remove(ctx.SenderId);
            _lastPromptAt.Remove(ctx.SenderId);
            _failedAttempts.Remove(ctx.SenderId);
            _kickDue.Remove(ctx.SenderId);

            if (!string.IsNullOrWhiteSpace(ctx.SenderName) &&
                !string.Equals(account.Name, ctx.SenderName, StringComparison.Ordinal))
            {
                account.Name = ctx.SenderName;
                SaveAccounts();
            }

            ctx.Reply("登录成功，欢迎回来！");
            if (_settings.AnnounceLogin && !string.IsNullOrWhiteSpace(ctx.SenderName))
                _context.BroadcastChat($"【提示】{ctx.SenderName} 已登录服务器。");
            _context.Logger.Info($"{Describe(ctx.SenderName, ctx.SenderId)} 登录成功。");
        }

        private void Logout(PluginCommandContext ctx)
        {
            _authenticated.Remove(ctx.SenderId);
            _pendingSince[ctx.SenderId] = DateTime.UtcNow;
            _anchors.Remove(ctx.SenderId);
            _lastPromptAt.Remove(ctx.SenderId);
            ctx.Reply("已退出登录，请使用 login <密码> 重新登录。");
        }

        private void ResetPassword(PluginCommandContext ctx)
        {
            if (ctx.Arguments.Length != 1)
            {
                ctx.ReplyError("用法：/resetpassword <玩家名>");
                return;
            }

            string target = ctx.Arguments[0];
            KeyValuePair<long, AccountRecord> match = _accounts
                .FirstOrDefault(pair => string.Equals(pair.Value.Name, target, StringComparison.OrdinalIgnoreCase));
            if (match.Value == null)
            {
                ctx.ReplyError($"找不到已注册的玩家 '{target}'。");
                return;
            }

            _accounts.Remove(match.Key);
            _authenticated.Remove(match.Key);
            _pendingSince[match.Key] = DateTime.UtcNow;
            _anchors.Remove(match.Key);
            SaveAccounts();

            IPlayerInfo? online = _context.Game.OnlinePlayers
                .FirstOrDefault(player => player.Id == match.Key);
            if (online != null)
                Send(match.Key, "你的密码已被管理员重置，请重新使用 reg <密码> <确认密码>。");

            ctx.Reply($"已重置 {target} 的密码。");
            _context.Logger.Info($"{ctx.SenderName} 重置了 {target}（{match.Key}）的密码。");
        }

        // ------------------------------------------------------------ 工具

        private bool ValidatePassword(string password, PluginCommandContext ctx)
        {
            if (password.Length < _settings.MinPasswordLength)
            {
                ctx.ReplyError($"密码至少需要 {_settings.MinPasswordLength} 位。");
                return false;
            }
            if (password.Length > _settings.MaxPasswordLength)
            {
                ctx.ReplyError($"密码最多 {_settings.MaxPasswordLength} 位。");
                return false;
            }
            return true;
        }

        private void SendPrompt(long playerId)
        {
            Send(playerId, _accounts.ContainsKey(playerId)
                ? _settings.LoginPrompt
                : _settings.RegisterPrompt);
        }

        private void Send(long playerId, string message)
        {
            string? error = _context.Game.Message(playerId, message);
            if (error != null)
                _context.Logger.Warn($"发送消息失败：{error}");
        }

        private static string Describe(string name, long id) =>
            string.IsNullOrWhiteSpace(name) ? $"玩家#{id}" : $"{name}（{id}）";

        private static AccountRecord CreateAccount(string name, string password)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            using var kdf = new Rfc2898DeriveBytes(password, salt, DefaultIterations, HashAlgorithmName.SHA256);
            return new AccountRecord
            {
                Name = name ?? "",
                Salt = Convert.ToBase64String(salt),
                Hash = Convert.ToBase64String(kdf.GetBytes(KeySize)),
                Iterations = DefaultIterations,
                CreatedAt = DateTime.UtcNow.ToString("o")
            };
        }

        private static bool VerifyPassword(AccountRecord account, string password)
        {
            try
            {
                byte[] salt = Convert.FromBase64String(account.Salt);
                byte[] expected = Convert.FromBase64String(account.Hash);
                using var kdf = new Rfc2898DeriveBytes(password, salt, account.Iterations, HashAlgorithmName.SHA256);
                byte[] actual = kdf.GetBytes(expected.Length);
                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            catch
            {
                return false;
            }
        }

        private void LoadAccounts()
        {
            try
            {
                if (!File.Exists(_accountsPath))
                    return;

                Dictionary<long, AccountRecord>? loaded =
                    JsonSerializer.Deserialize<Dictionary<long, AccountRecord>>(File.ReadAllText(_accountsPath));
                if (loaded == null)
                    return;

                _accounts.Clear();
                foreach (var pair in loaded)
                {
                    if (pair.Value != null && !string.IsNullOrWhiteSpace(pair.Value.Hash))
                        _accounts[pair.Key] = pair.Value;
                }
            }
            catch (Exception ex)
            {
                _context.Logger.Error($"读取账号文件失败：{ex.Message}", ex);
            }
        }

        private void SaveAccounts()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_accountsPath)!);
                File.WriteAllText(_accountsPath, JsonSerializer.Serialize(_accounts,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                _context.Logger.Error($"保存账号文件失败：{ex.Message}", ex);
            }
        }

        public void Shutdown()
        {
            _context?.Logger.Info("LoginPlugin 已卸载。");
        }
    }
}
