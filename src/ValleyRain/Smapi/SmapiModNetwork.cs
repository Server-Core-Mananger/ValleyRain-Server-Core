#pragma warning disable SYSLIB0050

using System;
using System.Linq;
using Newtonsoft.Json;
using StardewModdingAPI;
using StardewModdingAPI.Framework;
using StardewModdingAPI.Framework.Events;
using StardewModdingAPI.Framework.Networking;
using StardewModdingAPI.Toolkit.Serialization;
using StardewValley;
using StardewValley.Network;
using SmapiLogLevel = StardewModdingAPI.LogLevel;

namespace ValleyRain.Smapi
{
    /// <summary>
    /// Bridges SMAPI's mod-message channel (message types 254/255) through the dedicated server's
    /// Lidgren transport: server-side mods can message clients running the same mod, and clients can
    /// message server-side mods. Vanilla clients never see these packets.
    /// </summary>
    internal static class SmapiModNetwork
    {
        private static SMultiplayer? _multiplayer;
        private static EventManager? _events;
        private static ModRegistry? _registry;
        private static JsonHelper? _json;
        private static IMonitor? _monitor;
        private static bool _logTraffic;

        /// <summary>Whether the mod-message bridge is ready.</summary>
        internal static bool IsActive => _multiplayer != null && _events != null && _json != null;

        internal static void Initialize(SMultiplayer multiplayer, EventManager events, ModRegistry registry, JsonHelper json, IMonitor monitor, bool logTraffic)
        {
            _multiplayer = multiplayer;
            _events = events;
            _registry = registry;
            _json = json;
            _monitor = monitor;
            _logTraffic = logTraffic;
        }

        internal static void Reset()
        {
            _multiplayer?.Peers.Clear();
            _multiplayer = null;
            _events = null;
            _registry = null;
            _json = null;
            _monitor = null;
            _logTraffic = false;
        }

        /// <summary>
        /// Track a joining farmhand as a vanilla peer by default (no SMAPI context yet). A later
        /// ModContext (255) upgrades the peer to a SMAPI peer with its mod list.
        /// </summary>
        internal static IMultiplayerPeer RegisterPeer(long playerId)
        {
            if (_multiplayer == null)
                return CreateDetachedPeer(playerId);

            if (_multiplayer.Peers.TryGetValue(playerId, out MultiplayerPeer? existing))
                return existing;

            var peer = new MultiplayerPeer(
                playerId: playerId,
                screenId: null,
                model: null,
                sendMessage: message => SendTo(playerId, message),
                isHost: false);

            _multiplayer.Peers[playerId] = peer;
            return peer;
        }

        /// <summary>Remove a peer and return it, or hand back an unregistered stand-in for unknown players.</summary>
        internal static IMultiplayerPeer TakePeer(long playerId)
        {
            if (_multiplayer != null && _multiplayer.Peers.TryGetValue(playerId, out MultiplayerPeer? existing))
            {
                _multiplayer.Peers.Remove(playerId);
                return existing;
            }

            return CreateDetachedPeer(playerId);
        }

        private static MultiplayerPeer CreateDetachedPeer(long playerId)
        {
            return new MultiplayerPeer(
                playerId: playerId,
                screenId: null,
                model: null,
                sendMessage: _ => { },
                isHost: false);
        }

        /// <summary>Handle an inbound SMAPI mod message (254): deliver locally and forward to other SMAPI peers.</summary>
        internal static void HandleIncomingMessage(long senderId, string json)
        {
            if (!IsActive)
                return;

            if (_logTraffic)
                _monitor!.Log($"收到 mod 消息（来自玩家 {senderId}）：{json}", SmapiLogLevel.Debug);

            ModMessageModel? model;
            try
            {
                model = _json!.Deserialize<ModMessageModel>(json);
            }
            catch (Exception ex)
            {
                _monitor!.Log($"来自玩家 {senderId} 的 mod 消息无法解析：{ex.Message}", SmapiLogLevel.Warn);
                return;
            }

            if (model == null)
                return;

            bool sendToSelf = model.ToPlayerIds == null || model.ToPlayerIds.Contains(Game1.player.UniqueMultiplayerID);
            bool anyLocalMod = model.ToModIds == null || model.ToModIds.Any(id => _registry?.Get(id) != null);
            if (sendToSelf && anyLocalMod)
            {
                try
                {
                    _events!.ModMessageReceived.Raise(new StardewModdingAPI.Events.ModMessageReceivedEventArgs(model, _json!));
                }
                catch (Exception ex)
                {
                    _monitor!.Log($"派发 ModMessageReceived 失败：{ex.Message}", SmapiLogLevel.Warn);
                }
            }

            // Host forwarding, mirroring SMAPI's SMultiplayer.ReceiveModMessage.
            foreach (MultiplayerPeer peer in _multiplayer!.Peers.Values)
            {
                if (!peer.HasSmapi || peer.PlayerID == senderId || peer.PlayerID == Game1.player.UniqueMultiplayerID)
                    continue;
                if (model.ToPlayerIds != null && !model.ToPlayerIds.Contains(peer.PlayerID))
                    continue;
                if (model.ToModIds != null &&
                    peer.Mods.All(mod => mod.ID == null || !model.ToModIds.Contains(mod.ID, StringComparer.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var forwarded = new ModMessageModel(model) { ToPlayerIds = new[] { peer.PlayerID } };
                peer.SendMessage(new OutgoingMessage(
                    MessageIds.SmapiModMessage,
                    peer.PlayerID,
                    _json!.Serialize(forwarded, Formatting.None)));
            }
        }

        /// <summary>Handle an inbound SMAPI context handshake (255) and record the client's mod list.</summary>
        internal static void HandleIncomingContext(long senderId, string json)
        {
            if (!IsActive)
                return;

            RemoteContextModel? model;
            try
            {
                model = _json!.Deserialize<RemoteContextModel>(json);
            }
            catch (Exception ex)
            {
                _monitor!.Log($"来自玩家 {senderId} 的 SMAPI 上下文无法解析：{ex.Message}", SmapiLogLevel.Debug);
                return;
            }

            // Vanilla clients send no context (or one without an API version).
            if (model?.ApiVersion == null)
                return;

            var peer = new MultiplayerPeer(
                playerId: senderId,
                screenId: null,
                model: model,
                sendMessage: message => SendTo(senderId, message),
                isHost: false);

            _multiplayer!.Peers[senderId] = peer;
            _monitor!.Log($"玩家 {senderId} 报告 SMAPI {model.ApiVersion}，已加载 {model.Mods.Length} 个 mod。", SmapiLogLevel.Info);

            try
            {
                _events!.PeerContextReceived.Raise(new StardewModdingAPI.Events.PeerContextReceivedEventArgs(peer));
            }
            catch (Exception ex)
            {
                _monitor.Log($"派发 PeerContextReceived 失败：{ex.Message}", SmapiLogLevel.Warn);
            }
        }

        private static void SendTo(long playerId, OutgoingMessage message)
        {
            try
            {
                Game1.server?.sendMessage(playerId, message);
            }
            catch (Exception ex)
            {
                _monitor?.Log($"向玩家 {playerId} 发送 mod 消息失败：{ex.Message}", SmapiLogLevel.Debug);
            }
        }
    }
}

