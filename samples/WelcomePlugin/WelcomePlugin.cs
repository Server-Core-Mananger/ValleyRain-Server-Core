#pragma warning disable SYSLIB0050

using System;
using ValleyRain;

namespace WelcomePlugin
{
    /// <summary>
    /// 插件配置：首次运行会自动生成 plugins/WelcomePlugin/config.json。
    /// 支持占位符 {player} {farm} {online} {max}。
    /// </summary>
    public sealed class WelcomeSettings
    {
        public bool Enabled { get; set; } = true;

        /// <summary>加入时私聊给玩家的欢迎语。</summary>
        public string WelcomeMessage { get; set; } = "欢迎 {player} 来到 {farm}！当前在线 {online}/{max}";

        /// <summary>向全服播报的加入提示；留空则不播报。</summary>
        public string Announcement { get; set; } = "【提示】{player} 加入了服务器，大家欢迎！";

        public bool AnnounceToAll { get; set; } = true;

        /// <summary>加入时私聊给玩家的服务器公告；留空则不发送。</summary>
        public string Motd { get; set; } = "输入 /help 查看服务器命令；输入 /motd 可随时查看公告。";

        public bool SendMotd { get; set; } = true;
    }

    /// <summary>
    /// 示例插件：玩家加入时发送欢迎消息与公告。
    ///
    /// 注意：玩家刚进入服务器时可能还没有名字（Farmer.Name 为空），
    /// 因此这里一律用 PlayerId（UniqueMultiplayerID）发送私聊，
    /// 名字只用于显示，为空时回退成「新玩家」。
    /// </summary>
    public sealed class WelcomePlugin : IValleyPlugin
    {
        private IPluginContext _context = null!;
        private WelcomeSettings _settings = null!;

        public string Name => "WelcomePlugin";
        public string Version => "1.0.1";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            _settings = context.GetConfig<WelcomeSettings>();

            // 插件卸载/热重载时会自动取消订阅，不会重复发送。
            context.Events.PlayerJoined += OnPlayerJoined;

            context.Logger.Info("WelcomePlugin 已启用：玩家加入时将发送欢迎语与公告。");
        }

        private void OnPlayerJoined(PlayerEventArgs args)
        {
            if (!_settings.Enabled)
                return;

            string displayName = string.IsNullOrWhiteSpace(args.PlayerName)
                ? "新玩家"
                : args.PlayerName;

            bool delivered = true;
            if (!string.IsNullOrWhiteSpace(_settings.WelcomeMessage))
                delivered &= SendPrivate(args.PlayerId, Format(_settings.WelcomeMessage, displayName));

            if (_settings.SendMotd && !string.IsNullOrWhiteSpace(_settings.Motd))
                delivered &= SendPrivate(args.PlayerId, Format(_settings.Motd, displayName));

            if (_settings.AnnounceToAll && !string.IsNullOrWhiteSpace(_settings.Announcement))
                _context.BroadcastChat(Format(_settings.Announcement, displayName));

            if (delivered)
                _context.Logger.Info($"已向 {displayName}（{args.PlayerId}）发送欢迎消息。");
            else
                _context.Logger.Warn($"欢迎消息未能全部送达 {displayName}（{args.PlayerId}），详见上方错误。");
        }

        private bool SendPrivate(long playerId, string text)
        {
            // 按 ID 发送，避免玩家还没有名字时找不到人。
            string? error = _context.Game.Message(playerId, text);
            if (error != null)
            {
                _context.Logger.Warn($"发送欢迎消息失败：{error}");
                return false;
            }
            return true;
        }

        private string Format(string template, string playerName) => template
            .Replace("{player}", playerName)
            .Replace("{farm}", _context.Server.FarmName)
            .Replace("{online}", _context.Server.PlayerCount.ToString())
            .Replace("{max}", _context.Server.MaxPlayers.ToString());

        public void Shutdown()
        {
            _context?.Logger.Info("WelcomePlugin 已卸载。");
        }
    }
}
