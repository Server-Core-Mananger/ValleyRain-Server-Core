#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lidgren.Network;
using Microsoft.Xna.Framework;
using Netcode;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Minigames;
using StardewValley.Network;
using StardewValley.Network.Dedicated;
using StardewValley.Objects;
using StardewValley.SaveSerialization;
using ValleyRain.Smapi;

namespace ValleyRain
{
    /// <summary>
    /// Dedicated-server <see cref="IGameServer"/> implementation and Lidgren transport session manager.
    ///
    /// Design invariants:
    /// <list type="bullet">
    /// <item>Single-owner thread execution: pumped by the main simulation loop during the day,
    /// and exclusively by <see cref="OvernightCoordinator"/> during overnight <c>NewDaySync</c>.</item>
    /// <item>Strict lobby vs. active-peer separation: raw Lidgren connections on <c>FarmhandMenu</c>
    /// never receive gameplay broadcasts before completing <c>PlayerIntroduction</c> (Message 2).</item>
    /// <item>Authenticated sender verification: gameplay packets from a connection are processed
    /// only when that connection is bound to <c>message.FarmerID</c>.</item>
    /// </list>
    /// </summary>
    public sealed class HeadlessGameServer : IGameServer
    {
        private readonly NetServer _netServer;
        private readonly Dictionary<long, NetConnection> _peersByFarmer = new();
        private readonly Dictionary<NetConnection, long> _farmersByPeer = new();
        private readonly HashSet<NetConnection> _waitingForAvailabilityLobby = new();
        private readonly Dictionary<NetConnection, long> _peerLastPacketMs = new();
        private readonly Dictionary<NetConnection, long> _lobbySinceMs = new();
        private readonly Dictionary<long, long> _sessionStartedMs = new();

        /// <summary>Farmhands whose join was announced, so the nameless pre-character-creation
        /// introduction is not reported twice when the customized name arrives later.</summary>
        private readonly HashSet<long> _announcedJoins = new();

        private long _packetsSent;
        private long _packetsReceived;
        private long _bytesSent;
        private long _bytesReceived;
        private long _sampleMs;
        private long _sampleSent;
        private long _sampleReceived;

        /// <summary>Cumulative Lidgren packets/messages sent to clients.</summary>
        public long PacketsSent => _packetsSent;

        /// <summary>Cumulative inbound Lidgren messages received.</summary>
        public long PacketsReceived => _packetsReceived;

        /// <summary>Approximate bytes sent to clients.</summary>
        public long BytesSent => _bytesSent;

        /// <summary>Approximate bytes received from clients.</summary>
        public long BytesReceived => _bytesReceived;

        /// <summary>Most recent outbound bandwidth sample in KB/s.</summary>
        public double LastSentKBps { get; private set; }

        /// <summary>Most recent inbound bandwidth sample in KB/s.</summary>
        public double LastReceivedKBps { get; private set; }

        public HeadlessGameServer(NetServer netServer)
        {
            _netServer = netServer;
        }

        public int ActivePeerCount => _peersByFarmer.Count;
        public IReadOnlyDictionary<long, NetConnection> ActivePeers => _peersByFarmer;

        public int connectionsCount => _netServer.ConnectionsCount;
        public BandwidthLogger? BandwidthLogger => null;
        public bool LogBandwidth { get => false; set { } }

        public string getInviteCode() => "";
        public string getUserName(long farmerId) =>
            _peersByFarmer.TryGetValue(farmerId, out NetConnection? conn) && conn.RemoteEndPoint != null
                ? conn.RemoteEndPoint.Address.ToString()
                : "Player";

        public void setPrivacy(ServerPrivacy privacy)
        {
            if (Game1.netWorldState?.Value != null)
                Game1.netWorldState.Value.ServerPrivacy = privacy;
        }

        public bool canAcceptIPConnections() => true;
        public bool canOfferInvite() => false;
        public void offerInvite() { }
        public bool connected() => _netServer.Status == NetPeerStatus.Running;
        public void startServer() { }
        public void initializeHost() { }
        public void updateLobbyData() { }
        public bool isUserBanned(string userID) => Game1.bannedUsers.ContainsKey(userID);
        public void onConnect(string connectionID) { }
        public void onDisconnect(string connectionID) { }
        public bool IsLocalMultiplayerInitiatedServer() => false;

        public float getPingToClient(long peer) =>
            _peersByFarmer.TryGetValue(peer, out NetConnection? conn)
                ? conn.AverageRoundtripTime / 2f * 1000f
                : -1f;

        /// <summary>How long the player has been connected in this session, or null when offline.</summary>
        public TimeSpan? GetSessionDuration(long farmerId) =>
            _sessionStartedMs.TryGetValue(farmerId, out long startedMs)
                ? TimeSpan.FromMilliseconds(Environment.TickCount64 - startedMs)
                : null;

        public bool isGameAvailable()
        {
            bool inIntro = Game1.currentMinigame is Intro || Game1.Date.DayOfMonth == 0;
            bool isWedding = Game1.CurrentEvent != null && Game1.CurrentEvent.isWedding;
            bool isSleeping = (Game1.newDaySync != null && Game1.newDaySync.hasInstance() && !Game1.newDaySync.hasFinished())
                              || OvernightCoordinator.IsActive;
            bool isDemolishing = Game1.player?.team?.demolishLock?.IsLocked() ?? false;
            return !Game1.isFestival()
                && !isWedding
                && !inIntro
                && !isSleeping
                && !isDemolishing
                && Game1.weddingsToday.Count == 0
                && Game1.gameMode != 6;
        }

        public bool whenGameAvailable(Action action, Func<bool>? customAvailabilityCheck = null)
        {
            Func<bool> check = customAvailabilityCheck ?? isGameAvailable;
            if (check())
            {
                action();
                return true;
            }
            return false;
        }

        /// <summary>
        /// Drains all inbound Lidgren packets on the current owner thread (main loop during daytime,
        /// or overnight worker thread inside <c>NewDaySynchronizer.processMessages()</c>).
        /// </summary>
        public void receiveMessages()
        {
            NetIncomingMessage? inc;
            while ((inc = _netServer.ReadMessage()) != null)
            {
                _packetsReceived++;
                _bytesReceived += inc.LengthBytes;

                // Track liveness per connection so silent/crashed clients can be cleaned up even
                // when Lidgren's own timeout has not fired yet.
                if (inc.SenderConnection != null)
                    _peerLastPacketMs[inc.SenderConnection] = Environment.TickCount64;
                try
                {
                    switch (inc.MessageType)
                    {
                        case NetIncomingMessageType.DiscoveryRequest:
                            HandleDiscoveryRequest(inc);
                            break;

                        case NetIncomingMessageType.ConnectionApproval:
                            HandleConnectionApproval(inc);
                            break;

                        case NetIncomingMessageType.StatusChanged:
                            HandleStatusChanged(inc);
                            break;

                        case NetIncomingMessageType.Data:
                            HandleDataPacket(inc);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Net", $"Error handling {inc.MessageType} from {inc.SenderEndPoint}", ex);
                }
                finally
                {
                    _netServer.Recycle(inc);
                }
            }

            // Flush any lobby connections that connected while the server was mid-sleep once morning arrives.
            if (_waitingForAvailabilityLobby.Count > 0 && isGameAvailable())
            {
                var readyConnections = _waitingForAvailabilityLobby.ToList();
                _waitingForAvailabilityLobby.Clear();
                foreach (NetConnection conn in readyConnections)
                {
                    _lobbySinceMs.Remove(conn);
                    if (conn.Status == NetConnectionStatus.Connected && !_farmersByPeer.ContainsKey(conn))
                        SendAvailableFarmhandsToConnection(conn);
                }
            }

            EnforceConnectionTimeouts();
        }

        /// <summary>
        /// Closes connections that never finished joining and reclaims sessions whose client went
        /// silent (crashed network stack, suspended laptop, dropped Wi-Fi) instead of holding the
        /// farmhand slot until Lidgren's own timeout fires.
        /// </summary>
        private void EnforceConnectionTimeouts()
        {
            if (ServerConfig.Current?.Simulation == null)
                return;

            long nowMs = Environment.TickCount64;
            int joinTimeoutMs = ServerConfig.Current.Simulation.JoinTimeoutSeconds * 1000;
            int silenceTimeoutMs = ServerConfig.Current.Simulation.PeerSilenceTimeoutSeconds * 1000;

            if (joinTimeoutMs > 0 && _waitingForAvailabilityLobby.Count > 0)
            {
                foreach (NetConnection conn in _waitingForAvailabilityLobby.ToList())
                {
                    if (!_lobbySinceMs.TryGetValue(conn, out long since))
                    {
                        _lobbySinceMs[conn] = nowMs;
                        continue;
                    }

                    if (nowMs - since < joinTimeoutMs)
                        continue;

                    Log.Warn("Net", $"Closing lobby connection from {conn.RemoteEndPoint?.Address}: no join within {joinTimeoutMs / 1000}s.");
                    _waitingForAvailabilityLobby.Remove(conn);
                    _lobbySinceMs.Remove(conn);
                    try { conn.Disconnect("join timeout"); } catch { }
                }
            }

            if (silenceTimeoutMs <= 0)
                return;

            foreach (var kvp in _peersByFarmer.ToList())
            {
                NetConnection conn = kvp.Value;
                if (conn.Status != NetConnectionStatus.Connected)
                    continue;

                if (!_peerLastPacketMs.TryGetValue(conn, out long lastMs))
                {
                    _peerLastPacketMs[conn] = nowMs;
                    continue;
                }

                if (nowMs - lastMs < silenceTimeoutMs)
                    continue;

                Game1.otherFarmers.TryGetValue(kvp.Key, out Farmer? silentFarmer);
                Log.Warn("Net",
                    $"Player '{silentFarmer?.Name ?? kvp.Key.ToString()}' ({kvp.Key}) sent no packets for {silenceTimeoutMs / 1000}s; disconnecting.");
                _peerLastPacketMs.Remove(conn);
                try { conn.Disconnect("client timeout"); } catch { }
            }
        }

        /// <summary>
        /// Flushes outbound queued messages on <see cref="Game1.otherFarmers"/> and <see cref="Game1.player"/>.
        /// Called automatically by <c>Multiplayer.UpdateLate()</c>.
        /// </summary>
        public void sendMessages()
        {
            var perConnection = new Dictionary<NetConnection, List<OutgoingMessage>>();

            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                if (farmer.messageQueue.Count == 0)
                    continue;

                if (_peersByFarmer.TryGetValue(farmer.UniqueMultiplayerID, out NetConnection? conn) &&
                    conn.Status == NetConnectionStatus.Connected)
                {
                    AddQueued(perConnection, conn, farmer.messageQueue);
                }
                farmer.messageQueue.Clear();
            }

            if (Game1.player != null && Game1.player.messageQueue.Count > 0)
            {
                foreach (var kvp in _peersByFarmer)
                {
                    if (kvp.Value.Status == NetConnectionStatus.Connected)
                        AddQueued(perConnection, kvp.Value, Game1.player.messageQueue);
                }
                Game1.player.messageQueue.Clear();
            }

            foreach (var kvp in perConnection)
                SendBatched(kvp.Key, kvp.Value);
        }

        private static void AddQueued(
            Dictionary<NetConnection, List<OutgoingMessage>> map,
            NetConnection conn,
            IEnumerable<OutgoingMessage> messages)
        {
            if (!map.TryGetValue(conn, out List<OutgoingMessage>? list))
            {
                list = new List<OutgoingMessage>();
                map[conn] = list;
            }
            list.AddRange(messages);
        }

        /// <summary>
        /// Packs several protocol messages into one Lidgren datagram. Stardew's receive loop reads
        /// multiple messages per packet, so this is wire-compatible and lowers per-packet overhead.
        /// Large messages still fragment at the transport layer when they exceed the batch size.
        /// </summary>
        private void SendBatched(NetConnection conn, List<OutgoingMessage> messages)
        {
            if (messages.Count == 0)
                return;

            int maxBatchBytes = Math.Max(600, ServerConfig.Current.Network.MaximumTransmissionUnit - 200);
            NetOutgoingMessage? batch = null;

            foreach (OutgoingMessage message in messages)
            {
                batch ??= _netServer.CreateMessage();
                MockLidgrenMessageUtils.WriteMessage(message, batch);

                if (batch.LengthBytes >= maxBatchBytes)
                {
                    _packetsSent++;
                    _bytesSent += batch.LengthBytes;
                    _netServer.SendMessage(batch, conn, NetDeliveryMethod.ReliableOrdered);
                    batch = null;
                }
            }

            if (batch != null)
            {
                _packetsSent++;
                _bytesSent += batch.LengthBytes;
                _netServer.SendMessage(batch, conn, NetDeliveryMethod.ReliableOrdered);
            }
        }

        /// <summary>Samples bytes/second and logs a warning above <c>Network.BandwidthWarnKBps</c>.</summary>
        public void SampleBandwidth(long nowMs)
        {
            if (_sampleMs == 0)
            {
                _sampleMs = nowMs;
                _sampleSent = _bytesSent;
                _sampleReceived = _bytesReceived;
                return;
            }

            long deltaMs = nowMs - _sampleMs;
            if (deltaMs <= 0)
                return;

            double sentKbps = (_bytesSent - _sampleSent) * 1000.0 / deltaMs / 1024.0;
            double receivedKbps = (_bytesReceived - _sampleReceived) * 1000.0 / deltaMs / 1024.0;
            _sampleMs = nowMs;
            _sampleSent = _bytesSent;
            _sampleReceived = _bytesReceived;
            LastSentKBps = sentKbps;
            LastReceivedKBps = receivedKbps;

            int warn = ServerConfig.Current.Network.BandwidthWarnKBps;
            if (warn > 0 && sentKbps + receivedKbps >= warn)
            {
                Log.Warn("Net",
                    $"带宽告警：发送 {sentKbps:F1} KB/s，接收 {receivedKbps:F1} KB/s（阈值 {warn} KB/s，在线 {ActivePeerCount}）。");
            }
        }

        public void sendMessage(long peerId, OutgoingMessage message)
        {
            if (_peersByFarmer.TryGetValue(peerId, out NetConnection? conn) &&
                conn.Status == NetConnectionStatus.Connected)
            {
                SendRaw(conn, message);
            }
        }

        public void sendMessage(long peerId, byte messageType, Farmer sourceFarmer, params object[] data) =>
            sendMessage(peerId, new OutgoingMessage(messageType, sourceFarmer, data));

        public void stopServer()
        {
            try
            {
                _netServer.Shutdown("Server is shutting down");
                _netServer.FlushSendQueue();
            }
            catch (Exception ex)
            {
                Log.Warn("Net", $"Error stopping Lidgren server: {ex.Message}");
            }
            finally
            {
                _peersByFarmer.Clear();
                _farmersByPeer.Clear();
                _waitingForAvailabilityLobby.Clear();
            }
        }

        public void kick(long disconnectee)
        {
            if (_peersByFarmer.TryGetValue(disconnectee, out NetConnection? conn))
            {
                sendMessage(disconnectee, new OutgoingMessage(MessageIds.ForceKick, Game1.player));
                conn.Disconnect(Multiplayer.kicked);
                _netServer.FlushSendQueue();
                HandlePeerDisconnected(conn, "kicked");
            }
        }

        public string ban(long farmerId)
        {
            if (_peersByFarmer.TryGetValue(farmerId, out NetConnection? conn) && conn.RemoteEndPoint != null)
            {
                string ip = conn.RemoteEndPoint.Address.ToString();
                if (!Game1.bannedUsers.ContainsKey(ip))
                    Game1.bannedUsers.Add(ip, getUserName(farmerId));
                kick(farmerId);
                return ip;
            }
            return "";
        }

        public void playerDisconnected(long disconnectee)
        {
            if (_peersByFarmer.TryGetValue(disconnectee, out NetConnection? conn))
                HandlePeerDisconnected(conn, "playerDisconnected");
        }

        public void sendServerIntroduction(long peer)
        {
            Multiplayer mp = GameInternals.Multiplayer;
            byte[] hostBytes = WriteRootFullBytes(Game1.serverHost, peer);
            byte[] teamBytes = WriteRootFullBytes(Game1.player.teamRoot, peer);
            byte[] worldBytes = WriteRootFullBytes(Game1.netWorldState, peer);

            sendMessage(peer, new OutgoingMessage(
                MessageIds.ServerIntroduction,
                Game1.serverHost.Value,
                hostBytes,
                teamBytes,
                worldBytes));

            foreach (KeyValuePair<long, NetRoot<Farmer>> kvp in Game1.otherFarmers.Roots)
            {
                long otherId = kvp.Key;
                if (otherId != Game1.player.UniqueMultiplayerID && otherId != peer && _peersByFarmer.ContainsKey(otherId))
                {
                    byte[] otherBytes = WriteRootFullBytes(kvp.Value, peer);
                    sendMessage(peer, new OutgoingMessage(
                        MessageIds.PlayerIntroduction,
                        kvp.Value.Value,
                        getUserName(otherId),
                        otherBytes));
                }
            }
        }

        public void checkFarmhandRequest(
            string userId,
            string connectionId,
            NetFarmerRoot farmer,
            Action<OutgoingMessage> sendMessage,
            Action approve)
        {
            // Handled directly via HandlePlayerIntroduction with NetConnection context.
        }

        public void sendAvailableFarmhands(
            string userId,
            string connectionId,
            Action<OutgoingMessage> sendMessage)
        {
            sendMessage(BuildAvailableFarmhandsMessage());
        }

        public void processIncomingMessage(IncomingMessage message) =>
            ProcessAuthenticatedClientMessage(message);

        // ------------------------------------------------------------------
        // Lidgren Transport & Handshake Implementation
        // ------------------------------------------------------------------

        private void HandleDiscoveryRequest(NetIncomingMessage inc)
        {
            string senderIp = inc.SenderEndPoint?.Address?.ToString() ?? "";
            if (isUserBanned(senderIp))
                return;

            NetOutgoingMessage response = _netServer.CreateMessage();
            response.Write(HeadlessRuntime.ProtocolVersion);
            response.Write("ValleyRain");
            _netServer.SendDiscoveryResponse(response, inc.SenderEndPoint);
        }

        private void HandleConnectionApproval(NetIncomingMessage inc)
        {
            string senderIp = inc.SenderEndPoint?.Address?.ToString() ?? "";
            if (isUserBanned(senderIp))
            {
                inc.SenderConnection.Deny("Banned");
                return;
            }
            inc.SenderConnection.Approve();
        }

        private void HandleStatusChanged(NetIncomingMessage inc)
        {
            var status = (NetConnectionStatus)inc.ReadByte();
            string reason = inc.ReadString();
            NetConnection? conn = inc.SenderConnection;
            if (conn == null)
                return;

            if (status == NetConnectionStatus.Connected)
            {
                Log.Info("Net", $"Connection established from {inc.SenderEndPoint}.");
                _peerLastPacketMs[conn] = Environment.TickCount64;
                SendAvailableFarmhandsToConnection(conn);
            }
            else if (status is NetConnectionStatus.Disconnecting or NetConnectionStatus.Disconnected)
            {
                _waitingForAvailabilityLobby.Remove(conn);
                _lobbySinceMs.Remove(conn);
                _peerLastPacketMs.Remove(conn);
                HandlePeerDisconnected(conn, reason);
            }
        }

        private void SendAvailableFarmhandsToConnection(NetConnection conn)
        {
            if (!isGameAvailable())
            {
                SendRaw(conn, new OutgoingMessage(MessageIds.ConnectionMessage, Game1.player, "Strings\\UI:Client_WaitForHostAvailability"));
                _waitingForAvailabilityLobby.Add(conn);
                _lobbySinceMs.TryAdd(conn, Environment.TickCount64);
                return;
            }

            OutgoingMessage msg = BuildAvailableFarmhandsMessage();
            SendRaw(conn, msg);
        }

        private OutgoingMessage BuildAvailableFarmhandsMessage()
        {
            WorldManager.EnsureUnclaimedSlotsForEmptyCabins();

            int maxFarmhands = ServerConfig.Current.World.MaxFarmhands;
            var availableRefs = new List<NetRef<Farmer>>();

            if (_peersByFarmer.Count < maxFarmhands)
            {
                foreach (NetRef<Farmer> farmhandRef in Game1.netWorldState.Value.farmhandData.FieldDict.Values)
                {
                    Farmer? fh = farmhandRef.Value;
                    if (fh == null || fh.UniqueMultiplayerID == 0 || fh.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID)
                        continue;

                    long id = fh.UniqueMultiplayerID;
                    bool alreadyOnline = _peersByFarmer.TryGetValue(id, out NetConnection? activeConn)
                                         && activeConn.Status == NetConnectionStatus.Connected;
                    if (alreadyOnline)
                        continue;

                    if (!IsFarmhandSelectable(fh))
                        continue;

                    availableRefs.Add(farmhandRef);
                    if (availableRefs.Count >= maxFarmhands)
                        break;
                }
            }

            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Game1.year);
                writer.Write(Game1.seasonIndex);
                writer.Write(Game1.dayOfMonth);
                writer.Write((byte)availableRefs.Count);

                foreach (NetRef<Farmer> farmhandRef in availableRefs)
                {
                    try
                    {
                        farmhandRef.Serializer = SaveSerializer.GetSerializer(typeof(Farmer));
                        farmhandRef.WriteFull(writer);
                    }
                    finally
                    {
                        farmhandRef.Serializer = null;
                    }
                }
            }

            return new OutgoingMessage(MessageIds.AvailableFarmhands, Game1.player, stream.ToArray());
        }

        private static bool IsFarmhandSelectable(Farmer farmhand)
        {
            if (!EnsureValidCabinAssignment(farmhand))
                return false;

            if (Utility.getHomeOfFarmer(farmhand) is Cabin cabin && cabin.isInventoryOpen())
                return false;

            return true;
        }

        private void HandleDataPacket(NetIncomingMessage inc)
        {
            NetConnection? sender = inc.SenderConnection;
            if (sender == null)
                return;

            using var incomingMsg = new IncomingMessage();
            using var stream = new NetBufferReadStream(inc);
            while (inc.LengthBits - inc.Position >= 8)
            {
                MockLidgrenMessageUtils.ReadStreamToMessage(stream, incomingMsg);

                ServerEvents.RaisePacketReceived(new PacketReceivedEventArgs
                {
                    MessageType = incomingMsg.MessageType,
                    FarmerId = incomingMsg.FarmerID,
                    Address = inc.SenderEndPoint?.Address?.ToString() ?? "",
                    PayloadBytes = Math.Max(0, inc.LengthBits / 8)
                });

                // Case A: authenticated connection. SMAPI channel messages are identified by the
                // connection instead of the FarmerID header: a mod message addressed to the host
                // carries the host's FarmerID (99999999), not the sender's.
                if (_farmersByPeer.TryGetValue(sender, out long boundFarmerId))
                {
                    if (incomingMsg.MessageType == MessageIds.SmapiModMessage)
                    {
                        SmapiModNetwork.HandleIncomingMessage(boundFarmerId, incomingMsg.Reader.ReadString());
                        continue;
                    }

                    if (incomingMsg.MessageType == MessageIds.SmapiModContext)
                    {
                        SmapiModNetwork.HandleIncomingContext(boundFarmerId, incomingMsg.Reader.ReadString());
                        continue;
                    }

                    if (boundFarmerId == incomingMsg.FarmerID)
                    {
                        ProcessAuthenticatedClientMessage(incomingMsg);
                        continue;
                    }

                    Log.Warn("Net", $"Dropped mismatched packet type={incomingMsg.MessageType} farmer={incomingMsg.FarmerID} from {inc.SenderEndPoint} (bound {boundFarmerId}).");
                    continue;
                }

                // Case B: Lobby connection requesting farmhand activation via PlayerIntroduction (Message 2)
                if (incomingMsg.MessageType == MessageIds.PlayerIntroduction)
                {
                    HandlePlayerIntroduction(sender, incomingMsg);
                }
                // Case C: SMAPI mod context (255) from a lobby connection. SMAPI clients send it as soon
                // as the socket connects, before PlayerIntroduction, so it must be routed here instead of
                // being dropped as unauthenticated.
                else if (incomingMsg.MessageType == MessageIds.SmapiModContext && SmapiModNetwork.IsActive)
                {
                    SmapiModNetwork.HandleLobbyContext(incomingMsg.FarmerID, incomingMsg.Reader.ReadString(),
                        message => SendRaw(sender, message));
                }
                else
                {
                    // Drop unauthenticated or mismatched-FarmerID packets cleanly.
                    Log.Warn("Net", $"Dropped unauthenticated packet type={incomingMsg.MessageType} farmer={incomingMsg.FarmerID} from {inc.SenderEndPoint}.");
                }
            }
        }

        private void HandlePlayerIntroduction(NetConnection sender, IncomingMessage incomingMsg)
        {
            Multiplayer mp = GameInternals.Multiplayer;
            NetFarmerRoot farmerRoot = mp.readFarmer(incomingMsg.Reader);
            Farmer? joiningFarmer = farmerRoot.Value;

            if (joiningFarmer == null)
            {
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            long id = joiningFarmer.UniqueMultiplayerID;
            if (!isGameAvailable())
            {
                Log.Info("Join", $"Postponing join for {id}: world is currently busy (overnight/event).");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            if (_peersByFarmer.Count >= ServerConfig.Current.World.MaxFarmhands)
            {
                Log.Warn("Join", $"Rejecting join for {id}: server is at MaxFarmhands ({ServerConfig.Current.World.MaxFarmhands}).");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // A client that crashed and reconnects right away would otherwise be rejected as "already
            // claimed" until Lidgren times the dead connection out. Reclaim silent sessions first.
            if (_peersByFarmer.TryGetValue(id, out NetConnection? staleConn) &&
                staleConn.Status == NetConnectionStatus.Connected &&
                IsSessionStale(staleConn))
            {
                Log.Warn("Join", $"Reclaiming stale session of farmhand {id} ({staleConn.RemoteEndPoint?.Address}): " +
                                 $"no packets for {ServerConfig.Current.Simulation.StaleSessionReclaimMilliseconds}ms.");
                HandlePeerDisconnected(staleConn, "stale session reclaimed");
            }

            // Same story for an orphaned farmer left behind by a dropped connection with no live peer.
            if (!_peersByFarmer.ContainsKey(id) && Game1.otherFarmers.ContainsKey(id) && !mp.isDisconnecting(id))
            {
                Log.Warn("Join", $"Clearing orphaned session of farmhand {id} left by a dropped connection.");
                try { mp.playerDisconnected(id); } catch (Exception ex) { Log.Warn("Join", $"playerDisconnected({id}) threw: {ex.Message}"); }
            }

            // CRITICAL: Reject duplicate claims if another client already activated this farmhand!
            bool inUse = (_peersByFarmer.TryGetValue(id, out NetConnection? existing) && existing.Status == NetConnectionStatus.Connected)
                         || (Game1.otherFarmers.ContainsKey(id) && !mp.isDisconnecting(id))
                         || id == Game1.player.UniqueMultiplayerID;
            if (inUse)
            {
                Log.Warn("Join", $"Rejecting join for farmhand {id}: already claimed by another active player. Refreshing slot list.");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            if (!Game1.netWorldState.Value.farmhandData.FieldDict.TryGetValue(id, out NetRef<Farmer>? storedFarmhand) ||
                storedFarmhand.Value == null)
            {
                Log.Warn("Join", $"Rejecting unknown farmhand ID {id} (not in world farmhandData).");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // An unclaimed cabin starts without a name: vanilla clients send PlayerIntroduction with that
            // nameless farmhand as soon as a cabin is picked (FarmhandSlot.Activate), and only submit the
            // customized name in a second PlayerIntroduction. Rejecting the first packet bounces the client
            // straight back to the title screen, so only a slot that already has an identity requires a name.
            bool storedNameWasPresent = !string.IsNullOrWhiteSpace(storedFarmhand.Value.Name);
            if (storedNameWasPresent && string.IsNullOrWhiteSpace(joiningFarmer.Name))
            {
                Log.Warn("Join", $"Rejecting farmhand {id}: the client did not supply a farmer name " +
                                 $"for the existing slot '{storedFarmhand.Value.Name}'.");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // A slot that already has a name is an existing identity, so a mismatched client name must be
            // rejected instead of being trusted.
            if (storedNameWasPresent &&
                !string.Equals(storedFarmhand.Value.Name, joiningFarmer.Name, StringComparison.Ordinal))
            {
                Log.Warn("Join", $"Rejecting farmhand {id}: client name '{joiningFarmer.Name}' does not match " +
                                 $"the saved farmer '{storedFarmhand.Value.Name}'.");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // The client has not created its character yet when the cabin is picked, so a name-based
            // whitelist can only be evaluated once the customized introduction arrives (see
            // ProcessAuthenticatedClientMessage). ID-based entries still work here.
            if (!string.IsNullOrWhiteSpace(joiningFarmer.Name) && !AccessControl.IsWhitelisted(id, joiningFarmer.Name))
            {
                Log.Warn("Join", $"Rejecting farmhand '{joiningFarmer.Name}' ({id}): not on the whitelist.");
                ServerChat.SendTo(id, "你不在服务器白名单中，无法加入。");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            if (!EnsureValidCabinAssignment(joiningFarmer))
            {
                Log.Warn("Join", $"Rejecting farmhand {id}: no available cabin to assign.");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // Plugins may reject the join (whitelist, maintenance, password gate, ...).
            var joiningEvent = new PlayerJoiningEventArgs
            {
                PlayerName = joiningFarmer.Name,
                PlayerId = id,
                Address = sender.RemoteEndPoint?.Address?.ToString() ?? ""
            };
            ServerEvents.RaisePlayerJoining(joiningEvent);
            if (joiningEvent.Cancel)
            {
                Log.Info("Join", $"Join of '{joiningFarmer.Name}' ({id}) rejected by a plugin.");
                if (!string.IsNullOrWhiteSpace(joiningEvent.CancelMessage))
                {
                    try { ServerChat.SendTo(id, joiningEvent.CancelMessage!); }
                    catch (Exception ex) { Log.Warn("Join", $"Could not send rejection message: {ex.Message}"); }
                }
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // Register authenticated session BEFORE sending packets so sendMessage(id, ...) routes properly.
            bool wasServerIdle = _peersByFarmer.Count == 0;
            _peersByFarmer[id] = sender;
            _farmersByPeer[sender] = id;
            _waitingForAvailabilityLobby.Remove(sender);
            _lobbySinceMs.Remove(sender);
            _peerLastPacketMs[sender] = Environment.TickCount64;
            _sessionStartedMs[id] = Environment.TickCount64;
            AccessControl.OnJoin(id);

            Game1.updateCellarAssignments();
            mp.addPlayer(farmerRoot);
            joiningFarmer.currentLocation = Game1.getLocationFromName(joiningFarmer.homeLocation.Value)
                ?? Game1.getFarm();
            farmerRoot.MarkClean();
            joiningFarmer.position.Field.ResetNewestReceivedChangeVersion();

            // 1. Introduce the new player to all existing active players (never lobby connections!).
            mp.broadcastPlayerIntroduction(farmerRoot);

            // 2. Send EVERY AlwaysActive location (Farm, FarmHouse, Greenhouse, IslandWest, etc.) FIRST,
            //    matching vanilla GameServer.checkFarmhandRequest (lines 570-576).
            //    Farm's NetRoot carries all Buildings and their Cabin interiors, so the client can
            //    resolve homeLocation & lastSleepLocation as soon as ServerIntroduction arrives!
            foreach (GameLocation loc in Game1.locations)
            {
                if (mp.isAlwaysActiveLocation(loc))
                    SendLocation(id, loc, forceCurrent: false);
            }

            // 3. If the farmhand disconnected earlier today or last slept in a non-AlwaysActive top-level
            //    location (e.g. a town interior or island location not inside Farm), send that location too.
            if (joiningFarmer.disconnectDay.Value == Game1.MasterPlayer.stats.DaysPlayed &&
                !string.IsNullOrEmpty(joiningFarmer.disconnectLocation.Value))
            {
                GameLocation? discLoc = Game1.getLocationFromName(joiningFarmer.disconnectLocation.Value);
                if (discLoc != null && !mp.isAlwaysActiveLocation(discLoc))
                    SendLocation(id, discLoc, forceCurrent: true);
            }
            else if (!string.IsNullOrEmpty(joiningFarmer.lastSleepLocation.Value))
            {
                GameLocation? sleepLoc = Game1.getLocationFromName(joiningFarmer.lastSleepLocation.Value);
                if (sleepLoc != null && Game1.isLocationAccessible(sleepLoc.Name) && !mp.isAlwaysActiveLocation(sleepLoc))
                    SendLocation(id, sleepLoc, forceCurrent: true);
            }

            // 4. Send ServerIntroduction (Message 1) + existing online players' introductions (Message 2).
            sendServerIntroduction(id);

            if (wasServerIdle)
                SimulationLoop.NotifyFirstPlayerJoined();

            Log.Info("Join", $"Approved farmhand '{joiningFarmer.Name}' ({id}) at home='{joiningFarmer.homeLocation.Value}' (active={_peersByFarmer.Count}).");

            if (!string.IsNullOrWhiteSpace(joiningFarmer.Name))
            {
                _announcedJoins.Add(id);
                OnPlayerJoined(joiningFarmer, id);
            }
            else
            {
                // Defer the welcome/announcement: the name arrives with the second PlayerIntroduction.
                Log.Info("Join", $"Accepted farmhand {id} at an unclaimed cabin; waiting for the client to submit its character name.");
            }
            // Only bind a pre-authorized name-only operator when the slot already carried that
            // exact name. A freshly named slot must never bind a client-supplied name.
            if (storedNameWasPresent)
                OpStore.BindId(joiningFarmer.Name, id);
        }

        /// <summary>
        /// Finish the join bookkeeping that had to wait for the client's character creation: a farmhand
        /// that picked an unclaimed cabin is added with an empty name, then re-introduces itself with the
        /// customized name. Only then the whitelist, welcome message and join broadcast make sense.
        /// </summary>
        private void OnFarmhandIntroduced(long farmerId)
        {
            if (farmerId == 0 || _announcedJoins.Contains(farmerId))
                return;

            if (!Game1.otherFarmers.TryGetValue(farmerId, out Farmer? farmer) ||
                string.IsNullOrWhiteSpace(farmer.Name))
            {
                return;
            }

            if (!AccessControl.IsWhitelisted(farmerId, farmer.Name))
            {
                Log.Warn("Join", $"Kicking farmhand '{farmer.Name}' ({farmerId}): not on the whitelist.");
                ServerChat.SendTo(farmerId, "你不在服务器白名单中，无法加入。");
                kick(farmerId);
                return;
            }

            _announcedJoins.Add(farmerId);
            OnPlayerJoined(farmer, farmerId);
        }

        /// <summary>Announces a join, applies the configured welcome/MOTD, and notifies plugins.</summary>
        private void OnPlayerJoined(Farmer farmer, long farmerId)
        {
            ServerEvents.RaisePlayerJoined(new PlayerEventArgs
            {
                PlayerName = farmer.Name,
                PlayerId = farmerId,
                Address = _peersByFarmer.TryGetValue(farmerId, out NetConnection? conn) &&
                          conn.RemoteEndPoint != null
                    ? conn.RemoteEndPoint.Address.ToString()
                    : ""
            });

            ServerConfig.HostSection host = ServerConfig.Current.Host;
            string welcome = ServerChat.FormatPlaceholders(host.WelcomeMessage, farmer, this);
            if (!string.IsNullOrWhiteSpace(welcome))
                ServerChat.SendTo(farmerId, welcome);

            if (!string.IsNullOrWhiteSpace(host.Motd))
                ServerChat.SendTo(farmerId, "[公告] " + ServerChat.FormatPlaceholders(host.Motd, farmer, this));

            if (host.AnnounceJoinLeave)
            {
                ServerChat.Broadcast($"{farmer.Name} 加入了服务器" +
                    $"（{_peersByFarmer.Count}/{ServerConfig.Current.World.MaxFarmhands}）");
            }
        }

        private void ProcessAuthenticatedClientMessage(IncomingMessage message)
        {
            Multiplayer mp = GameInternals.Multiplayer;
            AccessControl.NotifyActivity(message.FarmerID);

            if (Log.IsEnabled(LogLevel.Debug))
                Log.Debug("Net", $"<- type={message.MessageType} farmer={message.FarmerID} bytes={(message.Data?.Length ?? 0)}");

            switch (message.MessageType)
            {
                case MessageIds.WarpFarmer:
                    HandleClientWarp(message);
                    break;

                case MessageIds.PlayerIntroduction:
                    // Re-introduction update from an already-authenticated player:
                    // GameServer.cs:718 reads the leading userId string before delegating.
                    if (message.Reader.BaseStream.Position < message.Reader.BaseStream.Length)
                    {
                        mp.processIncomingMessage(message);
                    }
                    // A farmhand that picked an unclaimed cabin introduces itself before character
                    // creation; this second introduction carries the customized name.
                    OnFarmhandIntroduced(message.FarmerID);
                    break;

                case MessageIds.ChatMessage:
                    HandleChatMessage(message, mp);
                    break;

                case MessageIds.DedicatedServerSync:
                    HandleDedicatedServerSync(message, mp);
                    break;

                case MessageIds.Disconnecting:
                    if (_peersByFarmer.TryGetValue(message.FarmerID, out NetConnection? conn))
                        HandlePeerDisconnected(conn, "client disconnect packet");
                    return; // HandlePeerDisconnected already broadcasts Message 19 to peers.

                case MessageIds.SmapiModMessage:
                    // SMAPI mod message envelope: deliver to server mods and forward to other SMAPI peers.
                    SmapiModNetwork.HandleIncomingMessage(message.FarmerID, message.Reader.ReadString());
                    return;

                case MessageIds.SmapiModContext:
                    // SMAPI context handshake: records the client's mod list.
                    SmapiModNetwork.HandleIncomingContext(message.FarmerID, message.Reader.ReadString());
                    return;

                default:
                    mp.processIncomingMessage(message);
                    break;
            }

            // Keep host progression flags synced from active farmhands.
            // IMPORTANT: NEVER assign the live `src` Farmer into `netWorldState.farmhandData[id]`!
            // Doing so re-parents `src.NetFields.Root` from `NetFarmerRoot` to `Game1.netWorldState`,
            // stamping `ChangeVersion` with `netWorldState.Clock` ticks and causing `IsPriorityOver`
            // to reject client `FarmerDelta` (Message 0) position/inventory updates!
            Farmer? src = message.SourceFarmer;
            if (src != null && src.UniqueMultiplayerID != 0 && src.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID)
            {
                HeadlessDungeonManager.SyncSkullKeyToHost(src);
            }

            if (mp.isClientBroadcastType(message.MessageType))
            {
                if (message.MessageType == MessageIds.LocationDelta || message.MessageType == MessageIds.LocationSprites)
                {
                    RebroadcastLocationScopedMessage(message, mp);
                }
                else
                {
                    RebroadcastClientMessage(message, Multiplayer.AllPlayers);
                }
            }
        }

        private void HandleClientWarp(IncomingMessage message)
        {
            short x = message.Reader.ReadInt16();
            short y = message.Reader.ReadInt16();
            string name = message.Reader.ReadString();
            byte flags = message.Reader.ReadByte();

            bool isStructure = (flags & 1) != 0;
            bool warpingForForcedRemoteEvent = (flags & 2) != 0;
            bool needsLocationInfo = (flags & 4) != 0;
            int facingDirection = (flags & 0x10) != 0 ? 1
                : (flags & 0x20) != 0 ? 2
                : (flags & 0x40) != 0 ? 3
                : 0;

            Farmer? farmer = message.SourceFarmer;
            if (farmer == null)
                return;

            // Prepare dynamic dungeons (VolcanoDungeon CPU pixel generation & Skull Key sync)
            // before RequireLocation instantiates or resolves the target location.
            HeadlessDungeonManager.EnsureDynamicLocationReady(name, farmer);

            // Update server-side farmer location & position for BOTH needsLocationInfo=true AND false!
            // When warping back to an AlwaysActive location (e.g. Town -> Farm, or Cabin <-> Farm),
            // clients send needsLocationInfo=false; updating currentLocation here keeps server-side
            // location.farmers accurate for debris magnet targeting, monster AI, and sleep tracking!
            GameLocation location = Game1.RequireLocation(name, isStructure);
            if (Game1.IsMasterGame)
                location.hostSetup();

            GameLocation? previousLocation = farmer.currentLocation;
            farmer.currentLocation = location;
            if (previousLocation != location && Log.IsEnabled(LogLevel.Debug))
            {
                Log.Debug("Net", $"{farmer.Name} warped {previousLocation?.NameOrUniqueName ?? "<none>"} -> " +
                                  $"{location.NameOrUniqueName} at ({x},{y}), needsLocationInfo={needsLocationInfo}.");
            }
            int spriteHeight = farmer.Sprite?.getHeight() ?? 32;
            farmer.Position = new Vector2(x * 64f, y * 64f - (spriteHeight - 32) + 16f);
            farmer.faceDirection(facingDirection);
            farmer.NetFields.MarkClean();
            farmer.position.Field.ResetNewestReceivedChangeVersion();
            farmer.position.moving.ResetNewestReceivedChangeVersion();

            if (needsLocationInfo)
            {
                SendLocation(farmer.UniqueMultiplayerID, location, forceCurrent: false);
            }

            // Forward warp to DedicatedServer so host-precondition story events (Community Center,
            // Marnie pet event, Demetrius cave choice, Willy rod, Mines sword) trigger for clients!
            GameInternals.InvokeHandleFarmerWarp(
                Game1.dedicatedServer,
                new DedicatedServer.FarmerWarp(
                    farmer,
                    x,
                    y,
                    name,
                    isStructure,
                    facingDirection,
                    warpingForForcedRemoteEvent));
        }

        private void HandleDedicatedServerSync(IncomingMessage message, Multiplayer mp)
        {
            long startPos = message.Reader.BaseStream.Position;
            string senderName = message.SourceFarmer?.Name ?? message.FarmerID.ToString();
            try
            {
                byte syncKind = message.Reader.ReadByte();
                if (syncKind == 0)
                {
                    string locName = message.Reader.ReadString();
                    _ = message.Reader.ReadByte();
                    string eventId = message.Reader.ReadString();
                    Log.Info("Event", $"Farmhand '{senderName}' completed host event '{eventId}' in '{locName}'.");
                }
                else if (syncKind == 1)
                {
                    string action = message.Reader.ReadString();
                    Log.Info("Event", $"Farmhand '{senderName}' requested host action '{action}'.");
                }
            }
            catch { }
            finally
            {
                message.Reader.BaseStream.Position = startPos;
            }

            mp.processIncomingMessage(message);
        }

        private void HandleChatMessage(IncomingMessage message, Multiplayer mp)
        {
            long startPos = message.Reader.BaseStream.Position;
            long recipient;
            LocalizedContentManager.LanguageCode lang;
            string chatText;
            try
            {
                recipient = message.Reader.ReadInt64();
                lang = message.Reader.ReadEnum<LocalizedContentManager.LanguageCode>();
                chatText = message.Reader.ReadString();
            }
            catch (Exception ex)
            {
                // Malformed / unexpected payload: never drop it silently, otherwise the player
                // just sees "nothing happened" after typing.
                Log.Warn("Chat", $"Could not parse a chat packet from {message.FarmerID}: {ex.Message}; passing it to the vanilla handler.");
                message.Reader.BaseStream.Position = startPos;
                GameInternals.Multiplayer.processIncomingMessage(message);
                return;
            }
            message.Reader.BaseStream.Position = startPos;

            string senderName = message.SourceFarmer?.Name ?? message.FarmerID.ToString();

            // In-game '/' commands are handled by the server and never relayed to other players.
            if (GameChatCommands.IsCommand(chatText))
            {
                Log.Info("Chat", $"<{senderName}> {GameChatCommands.MaskSecrets(chatText)} (command)");
                Farmer? commandSender = message.SourceFarmer;
                if (commandSender == null)
                    Game1.otherFarmers.TryGetValue(message.FarmerID, out commandSender);

                GameChatCommands.Execute(this, message.FarmerID, commandSender?.Name ?? senderName, chatText);
                return;
            }

            if (AccessControl.IsMuted(message.FarmerID, senderName))
            {
                Log.Info("Chat", $"<{senderName}> {chatText} (muted, dropped)");
                ServerChat.SendTo(message.FarmerID, "你已被禁言，无法发送聊天消息。");
                return;
            }

            var chatEvent = new ChatMessageEventArgs
            {
                PlayerName = senderName,
                PlayerId = message.FarmerID,
                Message = chatText
            };
            ServerEvents.RaiseChatMessage(chatEvent);
            if (chatEvent.Cancel)
            {
                Log.Info("Chat", $"<{senderName}> {chatText} (cancelled by a plugin)");
                return;
            }

            if (recipient == Multiplayer.AllPlayers)
            {
                Log.Info("Chat", $"<{senderName}> {chatText}");
                mp.processIncomingMessage(message);
            }
            else
            {
                Log.Info("Chat", $"[Whisper -> {recipient}] <{senderName}> {chatText}");
                if (recipient == Game1.player.UniqueMultiplayerID)
                    mp.processIncomingMessage(message);
            }

            RebroadcastClientMessage(message, recipient);
        }

        private void RebroadcastLocationScopedMessage(IncomingMessage message, Multiplayer mp)
        {
            GameLocation? targetLoc = null;
            try
            {
                if (message.Data is { Length: > 2 })
                {
                    using var ms = new MemoryStream(message.Data, writable: false);
                    using var br = new BinaryReader(ms);
                    bool isStructure = br.ReadByte() != 0;
                    string locName = br.ReadString();
                    targetLoc = Game1.getLocationFromName(locName, isStructure);
                }
            }
            catch { }

            if (targetLoc == null || mp.isAlwaysActiveLocation(targetLoc))
            {
                RebroadcastClientMessage(message, Multiplayer.AllPlayers);
                return;
            }

            var outMsg = new OutgoingMessage(message);
            foreach (Farmer peer in targetLoc.farmers)
            {
                if (peer.UniqueMultiplayerID == message.FarmerID || peer.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID)
                    continue;
                if (_peersByFarmer.TryGetValue(peer.UniqueMultiplayerID, out NetConnection? conn) &&
                    conn.Status == NetConnectionStatus.Connected)
                {
                    SendRaw(conn, outMsg);
                }
            }

            foreach (Building building in targetLoc.buildings)
            {
                GameLocation? indoors = building.GetIndoors();
                if (indoors == null)
                    continue;
                foreach (Farmer peer in indoors.farmers)
                {
                    if (peer.UniqueMultiplayerID == message.FarmerID || peer.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID)
                        continue;
                    if (_peersByFarmer.TryGetValue(peer.UniqueMultiplayerID, out NetConnection? conn) &&
                        conn.Status == NetConnectionStatus.Connected)
                    {
                        SendRaw(conn, outMsg);
                    }
                }
            }
        }

        private void RebroadcastClientMessage(IncomingMessage message, long recipientPeerId)
        {
            var outMsg = new OutgoingMessage(message);
            foreach (var kvp in _peersByFarmer)
            {
                long peerId = kvp.Key;
                NetConnection conn = kvp.Value;
                if (peerId == message.FarmerID || conn.Status != NetConnectionStatus.Connected)
                    continue;

                if (recipientPeerId == Multiplayer.AllPlayers || peerId == recipientPeerId)
                    SendRaw(conn, outMsg);
            }
        }

        /// <summary>
        /// True when the connection has sent nothing for longer than
        /// <c>Simulation.StaleSessionReclaimMilliseconds</c>, which means the client is gone and its
        /// farmhand slot can be handed to a reconnecting client.
        /// </summary>
        private bool IsSessionStale(NetConnection conn)
        {
            int reclaimMs = ServerConfig.Current.Simulation.StaleSessionReclaimMilliseconds;
            if (reclaimMs <= 0 || !_peerLastPacketMs.TryGetValue(conn, out long lastMs))
                return false;

            return Environment.TickCount64 - lastMs >= reclaimMs;
        }

        private void HandlePeerDisconnected(NetConnection conn, string reason)
        {
            _peerLastPacketMs.Remove(conn);
            _lobbySinceMs.Remove(conn);

            if (!_farmersByPeer.TryGetValue(conn, out long farmerId))
                return;

            string address = conn.RemoteEndPoint?.Address?.ToString() ?? "";
            _farmersByPeer.Remove(conn);
            _peersByFarmer.Remove(farmerId);
            _sessionStartedMs.Remove(farmerId);
            _announcedJoins.Remove(farmerId);
            AccessControl.OnLeave(farmerId);

            Game1.otherFarmers.TryGetValue(farmerId, out Farmer? disconnectedFarmer);

            // Delegate to canonical Multiplayer.playerDisconnected(farmerId) so:
            // 1. Mounted horses are cleanly dismounted on the map instead of vanishing;
            // 2. farmer.handleDisconnect() records disconnectDay / disconnectLocation / disconnectPosition;
            // 3. saveFarmhand() snapshots the farmhand into netWorldState.farmhandData;
            // 4. disconnectingFarmers queues root.Disconnect(id) on the next UpdateEarly to release held NetMutexes!
            try
            {
                GameInternals.Multiplayer.playerDisconnected(farmerId);
            }
            catch (Exception ex)
            {
                Log.Warn("Net", $"playerDisconnected({farmerId}) threw: {ex.Message}");
            }

            if (disconnectedFarmer != null)
            {
                var discMsg = new OutgoingMessage(MessageIds.Disconnecting, disconnectedFarmer);
                foreach (var kvp in _peersByFarmer)
                {
                    if (kvp.Key != farmerId && kvp.Value.Status == NetConnectionStatus.Connected)
                        SendRaw(kvp.Value, discMsg);
                }
            }

            Log.Info("Net", $"Player '{disconnectedFarmer?.Name ?? "?"}' ({farmerId}) disconnected ({reason}). Active={_peersByFarmer.Count}.");

            if (disconnectedFarmer != null)
            {
                ServerEvents.RaisePlayerLeft(new PlayerEventArgs
                {
                    PlayerName = disconnectedFarmer.Name,
                    PlayerId = farmerId,
                    Address = address,
                    Reason = reason
                });

                if (ServerConfig.Current.Host.AnnounceJoinLeave)
                {
                    ServerChat.Broadcast($"{disconnectedFarmer.Name} 离开了服务器" +
                        $"（{_peersByFarmer.Count}/{ServerConfig.Current.World.MaxFarmhands}）");
                }
            }

            if (_peersByFarmer.Count == 0)
                SimulationLoop.NotifyLastPlayerLeft();
        }

        public void ResyncAlwaysActiveLocationsToAllPeers(string reason)
        {
            if (_peersByFarmer.Count == 0)
                return;

            Multiplayer mp = GameInternals.Multiplayer;
            foreach (long peerId in _peersByFarmer.Keys.ToList())
            {
                foreach (GameLocation loc in Game1.locations)
                {
                    if (mp.isAlwaysActiveLocation(loc))
                        SendLocation(peerId, loc, forceCurrent: false);
                }
            }
            Log.Info("Resync", $"Re-sent canonical AlwaysActive locations to {_peersByFarmer.Count} peer(s) ({reason}).");
        }

        private void SendLocation(long peerId, GameLocation location, bool forceCurrent)
        {
            Multiplayer mp = GameInternals.Multiplayer;
            // Always resolve the canonical root (for a Cabin inside Farm, location.Root is Farm.Root;
            // callers should pass top-level locations so Farm is sent once cleanly).
            NetRoot<GameLocation>? root = mp.locationRoot(location);
            if (root == null)
                return;

            byte[] bytes = WriteRootFullBytes(root, peerId);
            sendMessage(peerId, MessageIds.LocationIntroduction, Game1.serverHost.Value, forceCurrent, bytes);
        }

        private void SendRaw(NetConnection conn, OutgoingMessage message)
        {
            NetOutgoingMessage lidgrenMsg = _netServer.CreateMessage();
            MockLidgrenMessageUtils.WriteMessage(message, lidgrenMsg);
            _packetsSent++;
            _bytesSent += lidgrenMsg.LengthBytes;
            _netServer.SendMessage(lidgrenMsg, conn, NetDeliveryMethod.ReliableOrdered);
        }

        private static byte[] WriteRootFullBytes<T>(NetRoot<T> root, long peer)
            where T : class, INetObject<INetSerializable>
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            root.CreateConnectionPacket(writer, peer);
            return stream.ToArray();
        }

        /// <summary>
        /// Ensures a farmhand points to a valid <see cref="Cabin"/> that either already belongs to them
        /// or is unclaimed, without adopting a temporary sleeping cabin as their permanent home.
        /// </summary>
        private static bool EnsureValidCabinAssignment(Farmer farmer)
        {
            if (farmer.IsMainPlayer)
                return true;

            string currentHome = farmer.homeLocation.Value ?? "";
            if (!string.IsNullOrEmpty(currentHome) &&
                Game1.getLocationFromName(currentHome) is Cabin existingCabin &&
                (existingCabin.owner == null ||
                 existingCabin.OwnerId == farmer.UniqueMultiplayerID ||
                 existingCabin.owner.isUnclaimedFarmhand))
            {
                if (existingCabin.OwnerId != farmer.UniqueMultiplayerID)
                    existingCabin.AssignFarmhand(farmer);

                EnsureCabinHasBed(existingCabin);
                SanitizeAuxLocations(farmer, existingCabin);
                return true;
            }

            // Fallback: pick first cabin with no claimed owner
            Farm? farm = Game1.getFarm();
            if (farm != null)
            {
                foreach (Building b in farm.buildings)
                {
                    if (b.GetIndoors() is not Cabin candidate)
                        continue;

                    if (!candidate.CanAssignTo(farmer))
                        continue;

                    candidate.AssignFarmhand(farmer);
                    EnsureCabinHasBed(candidate);
                    SanitizeAuxLocations(farmer, candidate);
                    return true;
                }
            }

            return false;
        }

        private static void EnsureCabinHasBed(Cabin cabin)
        {
            if (cabin.GetPlayerBed() == null)
                cabin.furniture.Add(new BedFurniture(BedFurniture.DEFAULT_BED_INDEX, new Vector2(9f, 8f)));
        }

        private static void SanitizeAuxLocations(Farmer farmer, Cabin homeCabin)
        {
            if (string.IsNullOrEmpty(farmer.lastSleepLocation.Value) ||
                Game1.getLocationFromName(farmer.lastSleepLocation.Value) == null)
            {
                farmer.lastSleepLocation.Value = homeCabin.NameOrUniqueName;
                farmer.lastSleepPoint.Value = homeCabin.GetPlayerBedSpot();
            }

            if (!string.IsNullOrEmpty(farmer.disconnectLocation.Value) &&
                Game1.getLocationFromName(farmer.disconnectLocation.Value) == null)
            {
                farmer.disconnectLocation.Value = "";
            }
        }
    }
}
