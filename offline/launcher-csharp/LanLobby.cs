using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed record NetworkAdapterChoice(string Label, string Ip, bool IsRadmin);

internal static class LanNetwork
{
    public const int DefaultLobbyPort = 4500;
    public const int DefaultGamePort = 16567;
    public const string ModeOffline = "offline";
    public const string ModeHost = "host";
    public const string ModeJoin = "join";

    public static string NormalizeMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        ModeHost => ModeHost,
        ModeJoin => ModeJoin,
        _ => ModeOffline
    };

    public static bool IsValidPort(int port) => port is >= 1024 and <= 65535;

    public static bool TryParseIPv4(string? text, out IPAddress address)
    {
        address = IPAddress.Loopback;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!IPAddress.TryParse(text!.Trim(), out var parsed)) return false;
        if (parsed.AddressFamily != AddressFamily.InterNetwork) return false;
        address = parsed;
        return true;
    }

    public static uint ToU32HostOrder(IPAddress ip)
    {
        byte[] b = ip.GetAddressBytes();
        if (b.Length != 4) throw new InvalidDataException("仅支持 IPv4 地址。");
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static string ValidateSettings(Features features)
    {
        string mode = NormalizeMode(features.NetworkMode);
        if (mode == ModeOffline) return ModeOffline;
        if (!IsValidPort(features.LanLobbyPort))
            throw new InvalidDataException($"大厅端口必须在 1024–65535 之间（当前 {features.LanLobbyPort}）。");
        if (!IsValidPort(features.LanGamePort))
            throw new InvalidDataException($"对局 UDP 端口必须在 1024–65535 之间（当前 {features.LanGamePort}）。");
        if (mode == ModeJoin)
        {
            if (!TryParseIPv4(features.LanHostIp, out _))
                throw new InvalidDataException("加入联机房间前请填写房主的 Radmin 或局域网 IPv4 地址（例如 26.x.x.x）。");
        }
        else if (!string.IsNullOrWhiteSpace(features.LanHostIp) && !TryParseIPv4(features.LanHostIp, out _))
        {
            throw new InvalidDataException("广播 IP 必须是有效的 IPv4 地址，或留空自动检测。");
        }
        return mode;
    }

    public static List<NetworkAdapterChoice> DetectIPv4Adapters()
    {
        var list = new List<NetworkAdapterChoice>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = nic.GetIPProperties();
                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ip = uni.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    bool isRadmin = nic.Name.IndexOf("Radmin", StringComparison.OrdinalIgnoreCase) >= 0
                        || nic.Description.IndexOf("Radmin", StringComparison.OrdinalIgnoreCase) >= 0
                        || nic.Description.IndexOf("Famatech", StringComparison.OrdinalIgnoreCase) >= 0
                        || ip.StartsWith("26.", StringComparison.Ordinal);
                    string tag = isRadmin ? "Radmin VPN" : nic.Name;
                    list.Add(new($"{tag} — {ip}", ip, isRadmin));
                }
            }
        }
        catch (NetworkInformationException) { }
        return list.OrderByDescending(a => a.IsRadmin).ThenBy(a => a.Ip, StringComparer.Ordinal).ToList();
    }

    public static IPAddress ResolveHostAdvertisedIp(string? configuredIp, IPAddress? socketLocalIp)
    {
        if (TryParseIPv4(configuredIp, out var explicitIp) && !explicitIp.Equals(IPAddress.Any))
            return explicitIp;
        if (socketLocalIp != null && socketLocalIp.AddressFamily == AddressFamily.InterNetwork && !socketLocalIp.Equals(IPAddress.Any))
            return socketLocalIp;
        var adapters = DetectIPv4Adapters();
        if (adapters.Count > 0 && TryParseIPv4(adapters[0].Ip, out var best)) return best;
        return IPAddress.Loopback;
    }

    public static string FirewallCommands(int lobbyPort, int gamePort) =>
        $"netsh advfirewall firewall add rule name=\"BFOL Lobby TCP\" dir=in action=allow protocol=TCP localport={lobbyPort}\r\n" +
        $"netsh advfirewall firewall add rule name=\"BFOL Game UDP\" dir=in action=allow protocol=UDP localport={gamePort}";

    public static byte[]? HashPassword(string? password)
    {
        if (string.IsNullOrEmpty(password)) return null;
        return Platform.Sha256(Encoding.UTF8.GetBytes(password));
    }

    public static bool VerifyPassword(byte[]? expectedHash, string? supplied)
    {
        if (expectedHash == null || expectedHash.Length == 0) return true;
        if (string.IsNullOrEmpty(supplied)) return false;
        byte[] actual = Platform.Sha256(Encoding.UTF8.GetBytes(supplied));
        if (actual.Length != expectedHash.Length) return false;
        int diff = 0;
        for (int i = 0; i < actual.Length; i++) diff |= actual[i] ^ expectedHash[i];
        return diff == 0;
    }
}

internal sealed class RoomMember
{
    public uint ProfileId { get; init; }
    public uint Level { get; set; } = 1;
    public string Nickname { get; set; } = "";
    public byte Army { get; set; } = 1;
    public bool Ready { get; set; }
    public ushort BackendId { get; set; } = 1;
    public string Ip { get; set; } = "127.0.0.1";
    public ushort UdpPort { get; set; } = LanNetwork.DefaultGamePort;
    public LobbySession? Session { get; init; }
}

internal sealed class LobbyHub
{
    private readonly object sync = new();
    private readonly Inventory inv;
    private readonly Dictionary<uint, LobbySession> online = [];
    private readonly Dictionary<ushort, Room> rooms = [];
    private readonly Dictionary<uint, ushort> userRooms = [];
    private readonly Dictionary<uint, uint> userChannels = [];
    private ushort nextRoomId = 1;

    public object DbLock => sync;
    public Inventory Inventory => inv;
    public int LobbyPort { get; internal set; }
    public int GamePort { get; }
    public string? AdvertiseHostIp { get; }
    public bool IsLanHost { get; }

    public LobbyHub(Inventory inventory, bool isLanHost, int lobbyPort, int gamePort, string? advertiseHostIp = null)
    {
        inv = inventory;
        IsLanHost = isLanHost;
        LobbyPort = lobbyPort;
        GamePort = gamePort;
        AdvertiseHostIp = string.IsNullOrWhiteSpace(advertiseHostIp) ? null : advertiseHostIp!.Trim();
    }

    public IPAddress ServerAddressFor(IPAddress? localEndPointIp, IPAddress? remoteEndPointIp)
    {
        // Loopback clients (Host itself) connect directly over 127.0.0.1; remote peers
        // receive the configured Radmin/LAN IP or the interface they dialed into.
        if (remoteEndPointIp != null && IPAddress.IsLoopback(remoteEndPointIp))
            return IPAddress.Loopback;
        return LanNetwork.ResolveHostAdvertisedIp(AdvertiseHostIp, localEndPointIp);
    }

    public bool TryRegisterLogin(uint profileId, LobbySession session)
    {
        lock (sync)
        {
            if (online.TryGetValue(profileId, out var existing) && !ReferenceEquals(existing, session))
                return false;
            online[profileId] = session;
            return true;
        }
    }

    public void SetChannel(uint profileId, uint channelId)
    {
        lock (sync) userChannels[profileId] = channelId;
    }

    public uint GetChannel(uint profileId)
    {
        lock (sync) return userChannels.TryGetValue(profileId, out uint c) ? c : 1u;
    }

    public (uint Id, string Nickname, uint Level)[] ChannelUsers(uint channelId)
    {
        lock (sync)
        {
            var result = new List<(uint, string, uint)>();
            foreach (var kv in online)
            {
                if (userChannels.TryGetValue(kv.Key, out uint c) && c == channelId && kv.Value.TryIdentity(out var id, out var nick, out var level))
                    result.Add((id, nick, level));
            }
            return result.ToArray();
        }
    }

    public Room[] RoomsInChannel(uint channelId)
    {
        lock (sync)
            return rooms.Values.Where(r => r.ChannelId == channelId).OrderBy(r => r.Id).ToArray();
    }

    public void CreateRoom(Room room, uint channelId, LobbySession ownerSession, Profile owner, string? password, IPAddress peerIp)
    {
        lock (sync)
        {
            LeaveRoomLocked(owner.Id, out _);
            ushort id = nextRoomId++;
            if (nextRoomId == 0) nextRoomId = 1;
            room.Id = id;
            room.ChannelId = channelId;
            room.Owner = owner.Id;
            room.PasswordHash = LanNetwork.HashPassword(password);
            room.HasPassword = room.PasswordHash != null;
            room.Members.Clear();
            byte army = room.Settings[2] == 0 ? (byte)2 : (room.Army is 1 or 2 ? room.Army : (byte)1);
            room.Army = army;
            room.Members.Add(new RoomMember
            {
                ProfileId = owner.Id,
                Level = owner.Level,
                Nickname = owner.Nickname,
                Army = army,
                Ready = true,
                BackendId = 1,
                Ip = LanNetwork.ResolveHostAdvertisedIp(AdvertiseHostIp, peerIp).ToString(),
                UdpPort = (ushort)GamePort,
                Session = ownerSession
            });
            rooms[id] = room;
            userRooms[owner.Id] = id;
        }
    }

    public (byte Status, Room? Room, List<(LobbySession Session, byte[] Frame)> Notifications) JoinRoom(
        uint roomId, string? password, LobbySession joinerSession, Profile joiner, IPAddress remoteIp)
    {
        var notify = new List<(LobbySession, byte[])>();
        lock (sync)
        {
            Room? room;
            if (roomId == 0)
            {
                uint ch = userChannels.TryGetValue(joiner.Id, out uint c) ? c : 1u;
                room = rooms.Values.FirstOrDefault(r => r.ChannelId == ch && r.State == "waiting" && r.Settings[2] != 0 && r.Members.Count < Math.Max(1, (int)r.Settings[5]));
            }
            else rooms.TryGetValue((ushort)Math.Min(roomId, ushort.MaxValue), out room);

            if (room == null) return (6, null, notify);
            if (room.State != "waiting" || room.Settings[2] == 0) return (6, null, notify);
            int maxPlayers = Math.Min(Math.Max((int)room.Settings[5], 1), 100);
            if (room.Members.Count >= maxPlayers && room.Members.All(m => m.ProfileId != joiner.Id)) return (6, null, notify);
            if (!LanNetwork.VerifyPassword(room.PasswordHash, password)) return (2, null, notify);

            LeaveRoomLocked(joiner.Id, out var leftNotify);
            notify.AddRange(leftNotify);

            var existing = room.Members.FirstOrDefault(m => m.ProfileId == joiner.Id);
            if (existing == null)
            {
                int team1 = room.Members.Count(m => m.Army == 1);
                int team2 = room.Members.Count(m => m.Army == 2);
                byte army = team1 <= team2 ? (byte)1 : (byte)2;
                ushort backend = NextBackendId(room);
                room.Members.Add(new RoomMember
                {
                    ProfileId = joiner.Id,
                    Level = joiner.Level,
                    Nickname = joiner.Nickname,
                    Army = army,
                    Ready = false,
                    BackendId = backend,
                    Ip = remoteIp.AddressFamily == AddressFamily.InterNetwork ? remoteIp.ToString() : "127.0.0.1",
                    UdpPort = (ushort)GamePort,
                    Session = joinerSession
                });
            }
            userRooms[joiner.Id] = room.Id;
            byte[] peerPayload = LobbyWire.Peers(room, AdvertiseHostIp, GamePort);
            foreach (var m in room.Members)
            {
                if (m.Session != null && !ReferenceEquals(m.Session, joinerSession))
                {
                    byte[] peersForMember = LobbyWire.Peers(room, m.Session.AdvertisedHostIp().ToString(), GamePort);
                    notify.Add((m.Session, m.Session.BuildPush("packet_gs_peerinfo_list", peersForMember)));
                }
            }
            return (0, room, notify);
        }
    }

    public List<(LobbySession Session, byte[] Frame)> LeaveRoom(uint profileId)
    {
        lock (sync)
        {
            LeaveRoomLocked(profileId, out var notify);
            return notify;
        }
    }

    private void LeaveRoomLocked(uint profileId, out List<(LobbySession Session, byte[] Frame)> notify)
    {
        notify = [];
        if (!userRooms.TryGetValue(profileId, out ushort roomId)) return;
        userRooms.Remove(profileId);
        if (!rooms.TryGetValue(roomId, out var room)) return;
        room.Members.RemoveAll(m => m.ProfileId == profileId);
        if (room.Members.Count == 0)
        {
            rooms.Remove(roomId);
            return;
        }
        if (room.Owner == profileId)
        {
            room.Owner = room.Members[0].ProfileId;
            room.Members[0].Ready = true;
            room.Members[0].BackendId = 1;
        }
        byte[] leavePayload = Join(U32(profileId), U32(0));
        foreach (var m in room.Members)
        {
            if (m.Session == null) continue;
            byte[] peerPayload = LobbyWire.Peers(room, m.Session.AdvertisedHostIp().ToString(), GamePort);
            notify.Add((m.Session, m.Session.BuildPush("packet_gs_user_leave", leavePayload)));
            notify.Add((m.Session, m.Session.BuildPush("packet_gs_peerinfo_list", peerPayload)));
        }
    }

    public void Unregister(uint profileId, LobbySession session, out List<(LobbySession Session, byte[] Frame)> notify)
    {
        lock (sync)
        {
            LeaveRoomLocked(profileId, out notify);
            if (online.TryGetValue(profileId, out var current) && ReferenceEquals(current, session))
            {
                online.Remove(profileId);
                userChannels.Remove(profileId);
            }
        }
    }

    public List<(LobbySession Session, byte[] Frame)> BroadcastPeers(Room room, uint excludeProfileId)
    {
        var notify = new List<(LobbySession, byte[])>();
        lock (sync)
        {
            foreach (var m in room.Members)
            {
                if (m.ProfileId == excludeProfileId || m.Session == null) continue;
                byte[] peers = LobbyWire.Peers(room, m.Session.AdvertisedHostIp().ToString(), GamePort);
                notify.Add((m.Session, m.Session.BuildPush("packet_gs_peerinfo_list", peers)));
            }
        }
        return notify;
    }

    public List<(LobbySession Session, byte[] Frame)> BroadcastToRoom(Room room, uint excludeProfileId, string packetName, byte[] payload)
    {
        var notify = new List<(LobbySession, byte[])>();
        lock (sync)
        {
            foreach (var m in room.Members)
            {
                if (m.ProfileId == excludeProfileId || m.Session == null) continue;
                notify.Add((m.Session, m.Session.BuildPush(packetName, payload)));
            }
        }
        return notify;
    }

    public List<(LobbySession Session, byte[] Frame)> BroadcastStartGame(Room room, uint excludeProfileId, string roundId)
    {
        var notify = new List<(LobbySession, byte[])>();
        lock (sync)
        {
            ushort nextId = 2;
            foreach (var m in room.Members)
            {
                m.BackendId = m.ProfileId == room.Owner ? (ushort)1 : nextId++;
            }
            foreach (var m in room.Members)
            {
                if (m.ProfileId == excludeProfileId || m.Session == null) continue;
                m.Session.MarkGameStarting(roundId);
                var hostIp = m.Session.AdvertisedHostIp();
                byte[] peersForClient = LobbyWire.Peers(room, hostIp.ToString(), GamePort);
                notify.Add((m.Session, m.Session.BuildPush("packet_gs_peerinfo_list", peersForClient)));
                notify.Add((m.Session, m.Session.BuildPush("packet_res_backendid", U16(m.BackendId))));
                notify.Add((m.Session, m.Session.BuildPush("packet_gs_res_startgame", Join(U32(room.Owner), Bytes(0, 1, 0)))));
            }
        }
        return notify;
    }

    public byte[] SnapshotPeers(Room room, string? hostIpForViewer)
    {
        lock (sync) return LobbyWire.Peers(room, hostIpForViewer ?? AdvertiseHostIp, GamePort);
    }

    public ushort MemberBackendId(Room room, uint profileId)
    {
        lock (sync) return room.Members.FirstOrDefault(m => m.ProfileId == profileId)?.BackendId ?? (ushort)1;
    }

    public void UpdateMemberArmy(Room room, uint profileId, byte army)
    {
        lock (sync)
        {
            var m = room.Members.FirstOrDefault(x => x.ProfileId == profileId);
            if (m != null) m.Army = army;
        }
    }

    public byte MemberArmy(Room room, uint profileId, byte fallback = 1)
    {
        lock (sync) return room.Members.FirstOrDefault(x => x.ProfileId == profileId)?.Army ?? fallback;
    }

    public void UpdateMemberReady(Room room, uint profileId, bool ready)
    {
        lock (sync)
        {
            var m = room.Members.FirstOrDefault(x => x.ProfileId == profileId);
            if (m != null) m.Ready = ready;
        }
    }

    public bool IsMember(Room room, uint profileId)
    {
        lock (sync) return room.Members.Any(x => x.ProfileId == profileId);
    }

    private static ushort NextBackendId(Room room)
    {
        var used = new HashSet<ushort>(room.Members.Select(m => m.BackendId));
        ushort id = 2;
        while (used.Contains(id) && id < 200) id++;
        return id;
    }

    public static async Task FlushAsync(List<(LobbySession Session, byte[] Frame)> frames, CancellationToken stop)
    {
        foreach (var (session, frame) in frames)
        {
            try { await session.PushAsync(frame, stop); }
            catch (Exception error) when (error is IOException or ObjectDisposedException or SocketException or OperationCanceledException) { }
        }
    }
}

internal sealed class LanSettingsDialog : Form
{
    private readonly RadioButton modeOffline = new() { Name = "ModeOffline", Text = "单机模式（仅本机 127.0.0.1，不开放外部连接）", AutoSize = true };
    private readonly RadioButton modeHost = new() { Name = "ModeHost", Text = "作为房主建房（Radmin VPN / 局域网）", AutoSize = true };
    private readonly RadioButton modeJoin = new() { Name = "ModeJoin", Text = "加入好友房间（Radmin VPN / 局域网）", AutoSize = true };
    private readonly ComboBox adapters = new() { Name = "AdapterCombo", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox hostIp = new() { Name = "LanHostIp" };
    private readonly NumericUpDown lobbyPort = new() { Name = "LanLobbyPort", Minimum = 1024, Maximum = 65535, Value = LanNetwork.DefaultLobbyPort };
    private readonly NumericUpDown gamePort = new() { Name = "LanGamePort", Minimum = 1024, Maximum = 65535, Value = LanNetwork.DefaultGamePort };
    private readonly Button copyIp = new() { Name = "CopyIpButton", Text = "复制 IP" };
    private readonly Button copyFirewall = new() { Name = "CopyFirewallButton", Text = "复制防火墙命令" };
    private readonly Label ipHint = new() { AutoSize = true };
    private readonly List<NetworkAdapterChoice> detected;

    public string SelectedMode => modeHost.Checked ? LanNetwork.ModeHost : modeJoin.Checked ? LanNetwork.ModeJoin : LanNetwork.ModeOffline;
    public string SelectedHostIp => hostIp.Text.Trim();
    public int SelectedLobbyPort => (int)lobbyPort.Value;
    public int SelectedGamePort => (int)gamePort.Value;

    public LanSettingsDialog(Features current)
    {
        Text = "局域网 / Radmin 联机设置";
        Font = new Font("Microsoft YaHei UI", 9f);
        BackColor = Color.FromArgb(24, 29, 34);
        ForeColor = Color.FromArgb(230, 234, 238);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(490, 392);

        detected = LanNetwork.DetectIPv4Adapters();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 9 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var modeBox = new GroupBox { Text = "运行模式", ForeColor = ForeColor, Dock = DockStyle.Top, Height = 96, Padding = new Padding(10) };
        modeOffline.Location = new Point(12, 20);
        modeHost.Location = new Point(12, 44);
        modeJoin.Location = new Point(12, 68);
        modeBox.Controls.AddRange([modeOffline, modeHost, modeJoin]);
        layout.Controls.Add(modeBox);

        var netBox = new GroupBox { Text = "地址与端口", ForeColor = ForeColor, Dock = DockStyle.Top, Height = 138, Padding = new Padding(10) };
        var adapterLabel = new Label { Text = "本机网卡", Location = new Point(12, 26), AutoSize = true };
        adapters.Location = new Point(88, 22); adapters.Width = 352;
        if (detected.Count == 0) adapters.Items.Add("未检测到外部 IPv4 网卡（请先连接 Radmin VPN）");
        else foreach (var a in detected) adapters.Items.Add(a.Label);
        adapters.SelectedIndex = 0;

        var ipLabel = new Label { Text = "房主 IP", Location = new Point(12, 60), AutoSize = true };
        hostIp.Location = new Point(88, 56); hostIp.Width = 260;
        copyIp.Location = new Point(358, 55); copyIp.Width = 82; copyIp.Height = 25; StyleBtn(copyIp);

        var tcpLabel = new Label { Text = "大厅 TCP", Location = new Point(12, 96), AutoSize = true };
        lobbyPort.Location = new Point(88, 92); lobbyPort.Width = 90;
        var udpLabel = new Label { Text = "对局 UDP", Location = new Point(206, 96), AutoSize = true };
        gamePort.Location = new Point(278, 92); gamePort.Width = 90;
        netBox.Controls.AddRange([adapterLabel, adapters, ipLabel, hostIp, copyIp, tcpLabel, lobbyPort, udpLabel, gamePort]);
        layout.Controls.Add(netBox);

        ipHint.ForeColor = Color.FromArgb(165, 196, 219);
        ipHint.MaximumSize = new Size(450, 0);
        ipHint.Margin = new Padding(4, 8, 4, 4);
        ipHint.Text = "使用说明：双方先加入同一个 Radmin VPN 网络。房主选择“作为房主建房”，把上方 26.x.x.x 发给好友；好友选择“加入好友房间”填入房主 IP 并各自登录不同账号。";
        layout.Controls.Add(ipHint);

        var firewallRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 4, 0, 0) };
        copyFirewall.Width = 136; copyFirewall.Height = 28; StyleBtn(copyFirewall);
        var fwNote = new Label { Text = $"房主需放行 TCP {LanNetwork.DefaultLobbyPort} 与 UDP {LanNetwork.DefaultGamePort}", AutoSize = true, Padding = new Padding(8, 6, 0, 0), ForeColor = Color.FromArgb(215, 185, 118) };
        firewallRow.Controls.AddRange([copyFirewall, fwNote]);
        layout.Controls.Add(firewallRow);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Name = "LanSaveButton", Text = "保存", Width = 92, Height = 30, DialogResult = DialogResult.OK };
        var cancel = new Button { Name = "LanCancelButton", Text = "取消", Width = 92, Height = 30, DialogResult = DialogResult.Cancel };
        StyleBtn(ok); ok.BackColor = Color.FromArgb(33, 136, 56); ok.FlatAppearance.BorderSize = 0;
        StyleBtn(cancel);
        buttons.Controls.AddRange([ok, cancel]);
        layout.Controls.Add(buttons);

        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;

        string mode = LanNetwork.NormalizeMode(current.NetworkMode);
        modeOffline.Checked = mode == LanNetwork.ModeOffline;
        modeHost.Checked = mode == LanNetwork.ModeHost;
        modeJoin.Checked = mode == LanNetwork.ModeJoin;
        hostIp.Text = current.LanHostIp;
        lobbyPort.Value = LanNetwork.IsValidPort(current.LanLobbyPort) ? current.LanLobbyPort : LanNetwork.DefaultLobbyPort;
        gamePort.Value = LanNetwork.IsValidPort(current.LanGamePort) ? current.LanGamePort : LanNetwork.DefaultGamePort;
        if (string.IsNullOrWhiteSpace(hostIp.Text) && mode == LanNetwork.ModeHost && detected.Count > 0)
            hostIp.Text = detected[0].Ip;

        void RefreshState()
        {
            bool isHost = modeHost.Checked, isJoin = modeJoin.Checked;
            adapters.Enabled = isHost && detected.Count > 0;
            hostIp.Enabled = isHost || isJoin;
            lobbyPort.Enabled = isHost || isJoin;
            gamePort.Enabled = isHost || isJoin;
            copyIp.Enabled = isHost || isJoin;
            copyFirewall.Enabled = isHost;
            if (isHost && string.IsNullOrWhiteSpace(hostIp.Text) && detected.Count > 0)
                hostIp.Text = detected[0].Ip;
            ipLabel.Text = isJoin ? "房主 IP" : "广播 IP";
            fwNote.Text = $"房主需放行 TCP {lobbyPort.Value} 与 UDP {gamePort.Value}";
        }
        modeOffline.CheckedChanged += (_, _) => RefreshState();
        modeHost.CheckedChanged += (_, _) => RefreshState();
        modeJoin.CheckedChanged += (_, _) => RefreshState();
        lobbyPort.ValueChanged += (_, _) => RefreshState();
        gamePort.ValueChanged += (_, _) => RefreshState();
        adapters.SelectedIndexChanged += (_, _) =>
        {
            if (modeHost.Checked && adapters.SelectedIndex >= 0 && adapters.SelectedIndex < detected.Count)
                hostIp.Text = detected[adapters.SelectedIndex].Ip;
        };
        copyIp.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(hostIp.Text)) try { Clipboard.SetText(hostIp.Text.Trim()); } catch { } };
        copyFirewall.Click += (_, _) => { try { Clipboard.SetText(LanNetwork.FirewallCommands((int)lobbyPort.Value, (int)gamePort.Value)); MessageBox.Show(this, "已复制管理员 PowerShell/CMD 防火墙放行命令。", Text); } catch { } };
        ok.Click += (_, e) =>
        {
            try
            {
                LanNetwork.ValidateSettings(new Features
                {
                    NetworkMode = SelectedMode,
                    LanHostIp = SelectedHostIp,
                    LanLobbyPort = SelectedLobbyPort,
                    LanGamePort = SelectedGamePort
                });
            }
            catch (InvalidDataException ex)
            {
                DialogResult = DialogResult.None;
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        RefreshState();
    }

    private static void StyleBtn(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.UseVisualStyleBackColor = false;
        b.BackColor = Color.FromArgb(42, 50, 58);
        b.ForeColor = Color.FromArgb(230, 234, 238);
        b.FlatAppearance.BorderColor = Color.FromArgb(72, 84, 96);
        b.Cursor = Cursors.Hand;
    }
}
