using System.Net;
using System.Net.Sockets;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static class LanLobbyTests
{
    private sealed class TestClient : IAsyncDisposable
    {
        private readonly TcpClient tcp = new();
        private NetworkStream stream = null!;
        private uint seq = 1;
        public async Task ConnectAsync(int port)
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            tcp.NoDelay = true;
            stream = tcp.GetStream();
        }
        public async Task SendAsync(string name, byte[] payload)
        {
            byte[] frame = Encode(name, payload, seq++);
            await stream.WriteAsync(frame, 0, frame.Length);
        }
        public async Task<Packet> ReadPacketAsync(int timeoutMs = 5000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var prefix = new byte[4];
            await Platform.ReadExactly(stream, prefix, 0, 4, cts.Token);
            uint len = BitConverter.ToUInt32(prefix, 0);
            if (len > MaxPayload || len % 8 != 0) throw new InvalidDataException($"bad frame len {len}");
            var frame = new byte[len + 20];
            prefix.CopyTo(frame, 0);
            await Platform.ReadExactly(stream, frame, 4, frame.Length - 4, cts.Token);
            return Decode(frame);
        }
        public async Task<Packet> ReadUntilAsync(string packetName, List<Packet>? seen = null)
        {
            uint target = Id(packetName);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                var pkt = await ReadPacketAsync(5000);
                seen?.Add(pkt);
                if (pkt.Kind == target) return pkt;
            }
            throw new TimeoutException($"did not receive {packetName}");
        }
        public ValueTask DisposeAsync()
        {
            tcp.Dispose();
            return default;
        }
    }

    private static (uint Owner, List<(uint Id, uint BackendId, uint Level, string Nick, byte Army, byte Ready, byte IsOwner, uint Ip, ushort Port)> Peers) ParsePeers(byte[] payload)
    {
        var r = new Reader(payload);
        uint count = r.UInt();
        var list = new List<(uint, uint, uint, string, byte, byte, byte, uint, ushort)>();
        for (uint i = 0; i < count; i++)
        {
            uint pid = r.UInt();
            uint bid = r.UInt();
            uint lvl = r.UInt();
            _ = r.UInt();
            string nick = r.Wide();
            _ = r.Wide();
            byte army = r.Byte();
            _ = r.Wide();
            _ = r.UInt(); _ = r.UInt(); _ = r.UInt();
            byte ready = r.Byte();
            byte isOwner = r.Byte();
            uint ipCount = r.UInt();
            if (ipCount != 1) throw new InvalidDataException($"unexpected peer endpoint count {ipCount}");
            uint ip = r.UInt();
            ushort port = r.UShort();
            list.Add((pid, bid, lvl, nick, army, ready, isOwner, ip, port));
        }
        uint owner = r.UInt();
        if (r.Remaining != 0) throw new InvalidDataException($"trailing peerinfo bytes: {r.Remaining}");
        return (owner, list);
    }

    private static List<(uint Id, uint Level, string Nick)> ParseUsers(byte[] payload)
    {
        var r = new Reader(payload);
        uint count = r.UInt();
        var users = new List<(uint, uint, string)>();
        for (uint i = 0; i < count; i++)
        {
            uint id = r.UInt();
            _ = r.UInt();
            uint lvl = r.UInt();
            string nick = r.Wide();
            _ = r.Byte();
            _ = r.Take(8);
            byte tail = r.Byte();
            if (tail != 0) throw new InvalidDataException("unexpected LobbyUser tail byte");
            users.Add((id, lvl, nick));
        }
        _ = r.UShort(); _ = r.UShort();
        if (r.Remaining != 0) throw new InvalidDataException($"trailing LobbyUser list bytes: {r.Remaining}");
        return users;
    }

    private static List<(ushort Id, uint Owner, string Title, byte Members, byte IsPrivate)> ParseRoomList(byte[] payload)
    {
        var r = new Reader(payload);
        uint count = r.UInt();
        var rooms = new List<(ushort, uint, string, byte, byte)>();
        for (uint i = 0; i < count; i++)
        {
            ushort id = r.UShort();
            uint owner = r.UInt();
            string title = r.Wide();
            byte[] fields = r.Take(15);
            _ = r.UShort(); _ = r.UShort();
            _ = r.Byte();
            byte isPrivate = r.Byte();
            _ = r.Wide();
            _ = r.Take(2);
            _ = r.UInt();
            _ = r.Byte();
            _ = r.UInt();
            rooms.Add((id, owner, title, fields[13], isPrivate));
        }
        if (r.Remaining != 0) throw new InvalidDataException($"trailing room list bytes: {r.Remaining}");
        return rooms;
    }

    public static object Run(string root) => RunAsync(root).GetAwaiter().GetResult();

    private static async Task<object> RunAsync(string root)
    {
        var checks = new List<string>();
        string stage = "init";
        void Need(bool ok, string name) { if (!ok) throw new InvalidDataException("LAN TEST FAILED: " + name); checks.Add(name); }

        // 1. Pure helpers & validation
        Need(LanNetwork.ToU32HostOrder(IPAddress.Parse("127.0.0.1")) == 0x7F000001u, "loopback IPv4 host-order uint");
        Need(LanNetwork.ToU32HostOrder(IPAddress.Parse("26.10.20.30")) == 0x1A0A141Eu, "Radmin IPv4 host-order uint");
        Need(LanNetwork.NormalizeMode("HOST") == LanNetwork.ModeHost && LanNetwork.NormalizeMode("weird") == LanNetwork.ModeOffline, "mode normalization");
        Need(!LanNetwork.IsValidPort(80) && LanNetwork.IsValidPort(4500) && LanNetwork.IsValidPort(16567), "port range validation");
        Need(LanNetwork.FirewallCommands(4500, 16567).Contains("TCP localport=4500") && LanNetwork.FirewallCommands(4500, 16567).Contains("UDP localport=16567"), "firewall command generation");

        bool rejectedMissingJoinIp = false;
        try { LanNetwork.ValidateSettings(new Features { NetworkMode = LanNetwork.ModeJoin, LanHostIp = "" }); }
        catch (InvalidDataException) { rejectedMissingJoinIp = true; }
        Need(rejectedMissingJoinIp, "join mode rejects blank host IP");

        var args = GameLaunch.Arguments(root, "26.10.20.30", 4510);
        int ipIdx = Array.IndexOf(args, "--ip");
        Need(ipIdx >= 0 && args[ipIdx + 1] == "26.10.20.30:4510", "launch args substitute remote --ip");
        Need(Array.IndexOf(args, "--beoption") >= 0, "launch args retain --beoption");

        byte[] pwHash = LanNetwork.HashPassword("bfol-lan")!;
        Need(LanNetwork.VerifyPassword(pwHash, "bfol-lan") && !LanNetwork.VerifyPassword(pwHash, "wrong") && !LanNetwork.VerifyPassword(pwHash, ""), "room password hash verify");
        Need(LanNetwork.VerifyPassword(null, ""), "empty room password allows empty join");

        // 2. Wire layout checks matching BFOClient.exe disassembly
        byte[] sampleUsers = LobbyWire.LobbyUsers([(10, "Alpha", 5), (20, "Bravo", 12)]);
        var parsedUsers = ParseUsers(sampleUsers);
        Need(parsedUsers.Count == 2 && parsedUsers[1] == (20u, 12u, "Bravo"), "LobbyUser 0x4B71D7 binary layout");

        // 3. Multi-client TCP LobbyHub integration test in isolated temp root
        string temp = Path.Combine(Path.GetTempPath(), "bfo-lan-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(temp, "Data"));
        Directory.CreateDirectory(Path.Combine(temp, "config"));
        Directory.CreateDirectory(Path.Combine(temp, "save"));
        Directory.CreateDirectory(Path.Combine(temp, "evidence"));
        File.Copy(Path.Combine(root, "Data", "script.vfs"), Path.Combine(temp, "Data", "script.vfs"));
        foreach (string cfg in Directory.GetFiles(Path.Combine(root, "config")))
            File.Copy(cfg, Path.Combine(temp, "config", Path.GetFileName(cfg)));

        var hostFeatures = new Features
        {
            NetworkMode = LanNetwork.ModeHost,
            LanHostIp = "127.0.0.1",
            LanLobbyPort = LanNetwork.DefaultLobbyPort,
            LanGamePort = 16568
        };

        try
        {
            await using var server = new LobbyServer(temp, hostFeatures, portOverride: 0);
            server.Start();
            int port = server.BoundPort;
            Need(port > 0, "LAN LobbyServer bound ephemeral TCP port");

            await using var host = new TestClient();
            await using var joiner = new TestClient();
            await host.ConnectAsync(port);
            await joiner.ConnectAsync(port);

            // Login both accounts simultaneously
            stage = "login_host";
            await host.SendAsync("packet_login", Wide("lan_host_acc"));
            var hostLogin = await host.ReadUntilAsync("packet_login_result");
            Need(hostLogin.Payload[0] == 1, "host new profile prompts nickname");
            await host.SendAsync("packet_req_register_user", Wide("HostOne"));
            var hostReg = await host.ReadUntilAsync("packet_res_register_user");
            uint hostId = BitConverter.ToUInt32(hostReg.Payload, Wide("HostOne").Length);
            await host.ReadUntilAsync("packet_res_pmangcash");

            stage = "login_joiner";
            await joiner.SendAsync("packet_login", Wide("lan_join_acc"));
            await joiner.ReadUntilAsync("packet_login_result");
            await joiner.SendAsync("packet_req_register_user", Wide("JoinTwo"));
            var joinReg = await joiner.ReadUntilAsync("packet_res_register_user");
            uint joinId = BitConverter.ToUInt32(joinReg.Payload, Wide("JoinTwo").Length);
            await joiner.ReadUntilAsync("packet_res_pmangcash");
            Need(hostId != 0 && joinId != 0 && hostId != joinId, "distinct multi-client profile IDs");

            // Duplicate login must fail without dropping Host
            stage = "dup_login";
            await using (var dup = new TestClient())
            {
                await dup.ConnectAsync(port);
                await dup.SendAsync("packet_login", Wide("lan_host_acc"));
                bool disconnected = false;
                try { _ = await dup.ReadPacketAsync(2000); }
                catch (Exception e) when (e is IOException or EndOfStreamException) { disconnected = true; }
                Need(disconnected, "duplicate active account login rejected");
            }

            // Server list returns dynamic host IP and bound port
            stage = "server_list";
            await joiner.SendAsync("packet_req_server_list", U32(0));
            var srvPkt = await joiner.ReadUntilAsync("packet_res_server_list");
            var sr = new Reader(srvPkt.Payload);
            uint srvCount = sr.UInt();
            _ = sr.Wide();
            uint srvIp = sr.UInt();
            ushort srvPort = sr.UShort();
            Need(srvCount == LobbyWire.Groups.Length && srvIp == 0x7F000001u && srvPort == port, "server list advertises dynamic lobby endpoint");

            // Enter channel 1 and list users
            stage = "channel_users";
            await host.SendAsync("packet_req_connect_server", U32(1));
            await host.ReadUntilAsync("packet_res_connect_server");
            await joiner.SendAsync("packet_req_connect_server", U32(1));
            await joiner.ReadUntilAsync("packet_res_connect_server");

            await joiner.SendAsync("packet_lobby_req_user_list", U32(1));
            var ulPkt = await joiner.ReadUntilAsync("packet_lobby_res_user_list");
            var onlineUsers = ParseUsers(ulPkt.Payload);
            Need(onlineUsers.Count == 2 && onlineUsers.Any(u => u.Nick == "HostOne") && onlineUsers.Any(u => u.Nick == "JoinTwo"), "channel user list includes both clients");

            // Host creates passworded PvP room (settings[2] = 1 for PvP, settings[5] = 8 max players)
            stage = "create_room";
            byte[] roomSettings = new byte[10];
            roomSettings[0] = 15; roomSettings[1] = 0; roomSettings[2] = 1; roomSettings[5] = 8;
            byte[] createPayload = Join(Wide("RadminTest"), roomSettings, Wide("pw123"), U16(300), U16(1200), Bytes(0, 0));
            await host.SendAsync("packet_req_create_room", createPayload);
            var hostRoomInfo = await host.ReadUntilAsync("packet_gs_res_room_info");
            ushort roomId = BitConverter.ToUInt16(hostRoomInfo.Payload, 0);
            await host.ReadUntilAsync("packet_res_activate_start_button");

            // Joiner sees room in room list with count=1 and password flag=1
            stage = "room_list";
            await joiner.SendAsync("packet_req_room_list", U32(1));
            var rlPkt = await joiner.ReadUntilAsync("packet_res_room_list");
            var rooms = ParseRoomList(rlPkt.Payload);
            Need(rooms.Count == 1 && rooms[0].Id == roomId && rooms[0].Members == 1 && rooms[0].IsPrivate == 1, "room list exposes passworded room");

            // Wrong password -> status 2
            stage = "join_bad_pw";
            await joiner.SendAsync("packet_req_join_room", Join(U32(roomId), Wide("badpw")));
            var badJoin = await joiner.ReadUntilAsync("packet_res_join_room");
            Need(badJoin.Payload.SequenceEqual(new byte[] { 2, 0 }), "wrong password returns status 2");

            // Right password -> status 0 + peerinfo broadcast to both
            stage = "join_ok";
            await joiner.SendAsync("packet_req_join_room", Join(U32(roomId), Wide("pw123")));
            var okJoin = await joiner.ReadUntilAsync("packet_res_join_room");
            Need(okJoin.Payload.SequenceEqual(new byte[] { 0, 0 }), "right password returns status 0");
            var joinPeersPkt = await joiner.ReadUntilAsync("packet_gs_peerinfo_list");
            var joinPeers = ParsePeers(joinPeersPkt.Payload);
            Need(joinPeers.Owner == hostId && joinPeers.Peers.Count == 2 && joinPeers.Peers.Any(p => p.Id == hostId && p.Port == 16568), "joiner receives 2-peer list with configured UDP port");

            var hostPeersPkt = await host.ReadUntilAsync("packet_gs_peerinfo_list");
            Need(ParsePeers(hostPeersPkt.Payload).Peers.Count == 2, "host receives pushed 2-peer list");

            // Chat broadcast
            stage = "chat";
            await joiner.SendAsync("packet_gs_relay_chatmsg", Join(Wide("JoinTwo"), Wide("hello lan"), Bytes(0, 0), U16(0), U32(joinId)));
            await joiner.ReadUntilAsync("packet_gs_relay_chatmsg");
            var hostChat = await host.ReadUntilAsync("packet_gs_relay_chatmsg");
            var cr = new Reader(hostChat.Payload);
            string sender = cr.Wide(), msg = cr.Wide();
            Need(sender == "JoinTwo" && msg == "hello lan", "room chat broadcasts to host");

            // Joiner changes army and readies
            stage = "army_ready";
            await joiner.SendAsync("packet_req_set_army", Bytes(2));
            await joiner.ReadUntilAsync("packet_res_set_army");
            await joiner.ReadUntilAsync("packet_gs_peerinfo_list");
            var hostArmy = await host.ReadUntilAsync("packet_res_set_army");
            Need(hostArmy.Payload[0] == 0 && BitConverter.ToUInt32(hostArmy.Payload, 1) == joinId && hostArmy.Payload[5] == 2, "joiner team switch broadcasts to host");

            await joiner.SendAsync("packet_gs_req_ready_tostart", Join(U32(joinId), Bytes(1)));
            await joiner.ReadUntilAsync("packet_gs_res_ready_tostart");
            var hostReady = await host.ReadUntilAsync("packet_gs_res_ready_tostart");
            Need(BitConverter.ToUInt32(hostReady.Payload, 0) == joinId && hostReady.Payload[4] == 1, "joiner ready toggle broadcasts to host");

            // Owner starts match -> both get countdown, then backendId 1 / 2 + startgame
            stage = "start_game";
            await host.SendAsync("packet_gs_req_startgame", []);
            await host.ReadUntilAsync("packet_gs_req_start_countdown");
            await joiner.ReadUntilAsync("packet_gs_req_start_countdown");

            await host.SendAsync("packet_gs_res_start_countdown", []);
            var hostBid = await host.ReadUntilAsync("packet_res_backendid");
            var hostStart = await host.ReadUntilAsync("packet_gs_res_startgame");
            Need(BitConverter.ToUInt16(hostBid.Payload, 0) == 1 && BitConverter.ToUInt32(hostStart.Payload, 0) == hostId && hostStart.Payload[5] == 1, "host receives backendId=1 and startgame");

            var joinBid = await joiner.ReadUntilAsync("packet_res_backendid");
            var joinStart = await joiner.ReadUntilAsync("packet_gs_res_startgame");
            Need(BitConverter.ToUInt16(joinBid.Payload, 0) == 2 && BitConverter.ToUInt32(joinStart.Payload, 0) == hostId && joinStart.Payload[5] == 1, "joiner receives backendId=2 and startgame pointing to host");

            // Joiner disconnects -> host receives user_leave and 1-peer list
            stage = "disconnect";
            await joiner.DisposeAsync();
            var hostLeave = await host.ReadUntilAsync("packet_gs_user_leave");
            Need(BitConverter.ToUInt32(hostLeave.Payload, 0) == joinId, "host receives user_leave on disconnect");
            var hostAfterPeers = await host.ReadUntilAsync("packet_gs_peerinfo_list");
            Need(ParsePeers(hostAfterPeers.Payload).Peers.Count == 1, "host peer list shrinks back to 1 after disconnect");

            return new { success = true, checks, bound_port = port, game_started = false, external_network = false };
        }
        catch (Exception ex)
        {
            string logPath = Path.Combine(temp, "evidence", "local-lobby-csharp-events.jsonl");
            string tail = File.Exists(logPath) ? string.Join(" | ", File.ReadAllLines(logPath).Skip(Math.Max(0, File.ReadAllLines(logPath).Length - 8))) : "(no log)";
            throw new InvalidDataException($"LAN TEST FAILED at stage={stage}, passed={checks.Count}: {ex.Message} || log={tail}", ex);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }
}
