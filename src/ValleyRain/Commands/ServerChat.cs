#pragma warning disable SYSLIB0050

using System;
using StardewValley;

namespace ValleyRain
{
    /// <summary>
    /// Sends server-authored chat lines. The host farmer is the sender, so clients
    /// render the message under the host's name (the "bot owner" identity).
    /// </summary>
    internal static class ServerChat
    {
        private const int MaxMessageLength = 480;

        public static void SendTo(long recipientId, string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            try
            {
                Multiplayer mp = GameInternals.Multiplayer;
                foreach (string line in message.Replace("\r", "").Split('\n'))
                {
                    string trimmed = line.TrimEnd();
                    if (trimmed.Length == 0)
                        continue;
                    if (trimmed.Length > MaxMessageLength)
                        trimmed = trimmed[..MaxMessageLength];
                    Log.Debug("Chat", $"[-> {(recipientId == Multiplayer.AllPlayers ? "all" : recipientId.ToString())}] {trimmed}");
                    mp.sendChatMessage(PickLanguage(trimmed), trimmed, recipientId);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Chat", $"Could not send chat message: {ex.Message}");
            }
        }

        /// <summary>
        /// Chat lines are drawn by the receiving client with the font of the message's
        /// language tag (<c>ChatMessage.draw</c> -&gt; <c>ChatBox.messageFont(language)</c>).
        /// The headless server reports <c>LanguageCode.en</c>, whose font has no CJK glyphs,
        /// so any line containing Chinese must be tagged <c>zh</c> or it renders as garbage.
        /// </summary>
        private static LocalizedContentManager.LanguageCode PickLanguage(string text)
        {
            foreach (char c in text)
            {
                if (c >= '\u2E80')
                    return LocalizedContentManager.LanguageCode.zh;
            }
            return LocalizedContentManager.CurrentLanguageCode;
        }

        public static void Broadcast(string message) => SendTo(Multiplayer.AllPlayers, message);

        /// <summary>Expands <c>{player}</c>, <c>{farm}</c>, <c>{online}</c> and <c>{max}</c>.</summary>
        public static string FormatPlaceholders(string template, Farmer? player, HeadlessGameServer? server = null)
        {
            if (string.IsNullOrEmpty(template))
                return "";

            int online = server?.ActivePeerCount ?? Game1.otherFarmers?.Count ?? 0;
            string playerName = string.IsNullOrWhiteSpace(player?.Name) ? "新玩家" : player.Name;
            return template
                .Replace("{player}", playerName, StringComparison.OrdinalIgnoreCase)
                .Replace("{farm}", ServerConfig.Current.World.FarmName, StringComparison.OrdinalIgnoreCase)
                .Replace("{online}", online.ToString(), StringComparison.OrdinalIgnoreCase)
                .Replace("{max}", ServerConfig.Current.World.MaxFarmhands.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Routes a player's in-game command output back to that player's chat.</summary>
    internal sealed class ChatCommandOutput : ICommandOutput
    {
        private readonly long _farmerId;

        public ChatCommandOutput(long farmerId)
        {
            _farmerId = farmerId;
        }

        public void Write(string message) => ServerChat.SendTo(_farmerId, message);

        public void WriteError(string message) => ServerChat.SendTo(_farmerId, "✗ " + message);
    }
}
