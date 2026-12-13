#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

            if (_logTraffic)
            {
                _monitor!.Log(
                    $"mod 消息分发：type={model.Type} from={model.FromModId} sendToSelf={sendToSelf} anyLocalMod={anyLocalMod} " +
                    $"listeners={_events!.ModMessageReceived.HasListeners} names=[{DescribeModMessageListeners()}] " +
                    $"host={Game1.player.UniqueMultiplayerID} isMainPlayer={Context.IsMainPlayer} screen={Context.ScreenId} " +
                    $"em={_events!.GetHashCode()}",
                    SmapiLogLevel.Debug);
            }

            if (sendToSelf && anyLocalMod)
            {
                try
                {
                    if (_logTraffic)
                        _monitor!.Log("准备派发 ModMessageReceived…", SmapiLogLevel.Debug);

                    _events!.ModMessageReceived.Raise(new StardewModdingAPI.Events.ModMessageReceivedEventArgs(model, _json!));

                    if (_logTraffic)
                        _monitor!.Log("ModMessageReceived 派发完成。", SmapiLogLevel.Debug);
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

            RemoteContextModel? model = ReadContext(senderId, json);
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

            // Reply with our own context, otherwise the client marks the host as vanilla and disables
            // every mod that requires the host to have it installed (e.g. Tractor Mod).
            peer.SendMessage(BuildHostContext());
            SyncOtherPeers(peer);

            try
            {
                _events!.PeerContextReceived.Raise(new StardewModdingAPI.Events.PeerContextReceivedEventArgs(peer));
            }
            catch (Exception ex)
            {
                _monitor.Log($"派发 PeerContextReceived 失败：{ex.Message}", SmapiLogLevel.Warn);
            }
        }

        /// <summary>
        /// Handle the SMAPI context handshake of a lobby connection: SMAPI clients send it as soon as the
        /// socket connects, before <c>PlayerIntroduction</c>, so the generic packet filter would drop it.
        /// </summary>
        internal static void HandleLobbyContext(long farmerId, string json, Action<OutgoingMessage> sendToPeer)
        {
            if (!IsActive)
                return;

            RemoteContextModel? model = ReadContext(farmerId, json);
            if (model?.ApiVersion == null)
                return;

            var peer = new MultiplayerPeer(
                playerId: farmerId,
                screenId: null,
                model: model,
                sendMessage: sendToPeer,
                isHost: false);

            _multiplayer!.Peers[farmerId] = peer;
            _monitor!.Log($"玩家 {farmerId} 报告 SMAPI {model.ApiVersion}，已加载 {model.Mods.Length} 个 mod（连接阶段）。", SmapiLogLevel.Info);

            peer.SendMessage(BuildHostContext());
            SyncOtherPeers(peer);

            try
            {
                _events!.PeerContextReceived.Raise(new StardewModdingAPI.Events.PeerContextReceivedEventArgs(peer));
            }
            catch (Exception ex)
            {
                _monitor.Log($"派发 PeerContextReceived 失败：{ex.Message}", SmapiLogLevel.Warn);
            }
        }

        /// <summary>List the mods subscribed to <c>ModMessageReceived</c> (diagnostics for headless delivery).</summary>
        private static string DescribeModMessageListeners()
        {
            try
            {
                object managed = _events!.ModMessageReceived;
                FieldInfo? handlersField = managed.GetType().GetField("Handlers", BindingFlags.Instance | BindingFlags.NonPublic);
                if (handlersField?.GetValue(managed) is not System.Collections.IEnumerable handlers)
                    return "n/a";

                var names = new List<string>();
                foreach (object? item in handlers)
                {
                    Type itemType = item!.GetType();
                    object? mod = itemType.GetProperty("SourceMod")?.GetValue(item);
                    Delegate? callback = itemType.GetProperty("Handler")?.GetValue(item) as Delegate;

                    string modName = "mod?";
                    if (mod != null)
                    {
                        object? manifest = mod.GetType().GetProperty("Manifest")?.GetValue(mod);
                        modName = manifest?.GetType().GetProperty("Name")?.GetValue(manifest)?.ToString()
                                  ?? mod.ToString()
                                  ?? "mod?";
                    }
                    string method = callback?.Method.DeclaringType?.Name + "." + callback?.Method.Name;

                    names.Add($"{modName}:{method}");
                }

                return string.Join("|", names);
            }
            catch (Exception ex)
            {
                return "err:" + ex.Message;
            }
        }

        /// <summary>Reply to a new peer with every other peer's context, and introduce the new peer to them.</summary>
        private static void SyncOtherPeers(MultiplayerPeer newPeer)
        {
            foreach (MultiplayerPeer other in _multiplayer!.Peers.Values.ToArray())
            {
                if (other.PlayerID == newPeer.PlayerID)
                    continue;

                newPeer.SendMessage(BuildPeerContext(other));

                if (!other.HasSmapi)
                    continue;

                try
                {
                    other.SendMessage(BuildPeerContext(newPeer));
                }
                catch (Exception ex)
                {
                    _monitor?.Log($"向玩家 {other.PlayerID} 转发上下文失败：{ex.Message}", SmapiLogLevel.Debug);
                }
            }
        }

        private static RemoteContextModel? ReadContext(long senderId, string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                return _json!.Deserialize<RemoteContextModel>(json);
            }
            catch (Exception ex)
            {
                _monitor!.Log($"来自玩家 {senderId} 的 SMAPI 上下文无法解析：{ex.Message}", SmapiLogLevel.Debug);
                return null;
            }
        }

        /// <summary>Build the dedicated server's own SMAPI context message.</summary>
        private static OutgoingMessage BuildHostContext()
        {
            var model = new RemoteContextModel(
                isHost: true,
                platform: Constants.TargetPlatform,
                gameVersion: Constants.GameVersion,
                apiVersion: Constants.ApiVersion,
                mods: _registry!.GetAll()
                    .Select(mod => new RemoteContextModModel(mod.Manifest.UniqueID, mod.Manifest.Name, mod.Manifest.Version))
                    .ToArray());

            return new OutgoingMessage(MessageIds.SmapiModContext, Game1.player.UniqueMultiplayerID,
                _json!.Serialize(model, Formatting.None));
        }

        /// <summary>Build another player's SMAPI context message.</summary>
        private static OutgoingMessage BuildPeerContext(MultiplayerPeer peer)
        {
            if (!peer.HasSmapi || peer.ApiVersion == null || peer.GameVersion == null)
                return new OutgoingMessage(MessageIds.SmapiModContext, peer.PlayerID, "{}");

            var model = new RemoteContextModel(
                isHost: peer.IsHost,
                platform: peer.Platform ?? Constants.TargetPlatform,
                gameVersion: peer.GameVersion,
                apiVersion: peer.ApiVersion,
                mods: peer.Mods
                    .Select(mod => new RemoteContextModModel(mod.ID, mod.Name, mod.Version))
                    .ToArray());

            return new OutgoingMessage(MessageIds.SmapiModContext, peer.PlayerID,
                _json!.Serialize(model, Formatting.None));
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

