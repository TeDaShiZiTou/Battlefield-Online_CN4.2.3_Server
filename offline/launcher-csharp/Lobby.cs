using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed class Room
{
    public ushort Id = 1;
    public uint ChannelId = 1;
    public uint Owner;
    public string Title = "";
    public byte[] Settings = new byte[10];
    public int[] Extra = new int[4];
    public string State = "waiting";
    public bool Ready;
    public bool HasPassword;
    public byte[]? PasswordHash;
    public byte Army, FirstClass;
    public List<RoomMember> Members { get; } = [];
}

internal static class LobbyWire
{
    public static readonly (int Id, string Key, string Title)[] Groups = [(1, "Newbie_channel", "新手区"), (2, "Melee_channel", "自由区"), (3, "Battlefield_channel", "战场区"), (4, "Team_channel", "团队竞技区"), (5, "Fortification_channel", "攻坚区"), (6, "clanfield", "军团战")];
    public static byte[] Character(Profile profile, Inventory inv)
    {
        var s = profile.State;
        // charinfo+44 -> UserInfo+244 -> nMoney (0x5607BD / 0x4A98D8).
        // charinfo_base+0x38/+0x3C store equipped title IDs (0x46F845 / 0x4E0D06).
        return Join(Wide(profile.Nickname), U32(0), U32(1), U32(profile.GameMoney), U32(profile.Tokens), U32(0), U32(0), U32(profile.Title1), U32(profile.Title2), U16(profile.Attendance), U16(0), Wide(""), U32(0), Zero(5), Bytes((byte)(profile.AutoRecover ? 1 : 0)),
            Vector(s.items.Select(inv.InvenItem)),
            Vector(Inventory.ClientDresses(s.dresses).Select(Inventory.DressWire)),
            Inventory.ClientPassive(s),
            Vector(Inventory.ClientKits(s.kits).Select(Inventory.KitWire)), Zero(12));
    }
    public static byte[] Record(Profile? p = null, byte[]? nativeRecord = null)
    {
        nativeRecord ??= Zero(121 * 4);
        if (nativeRecord.Length != 121 * 4) throw new InvalidDataException("invalid native character record length");
        return Join(U32(1), U32(p?.Level ?? 1), U32(p?.Experience ?? 0), Zero(10 * 4), U16(p?.Condition ?? 12000), Bytes(0), Zero(11 * 4), nativeRecord, Zero(5 * 4), Zero(13), Zero(2 * 4));
    }
    // CommonPacketManager consumes this at 0x4AF45A in every lobby stage.
    // Reader 0x58AB1B expects ONE charinfo followed by ONE charrecord, with
    // neither a vector count nor a profile ID preceding the two objects.
    public static byte[] MyInfo(Profile p, Inventory inv) => Join(Character(p, inv), Record(p, inv.CharacterRecord(p.Id)));
    public static byte[] Login(Profile p, Inventory inv, ulong? serverTime = null, bool showTutorial = false)
    {
        byte[] info = Join(U32(p.Id), Wide(p.Account), Wide("N"), Wide(p.Id.ToString()), Bytes(0), U32(1), U32(0), Wide(""), Wide(""), Wide(inv.GameOptions(p.Id)), U32(0), Bytes(0));
        byte[] clan = Join(U32(0), Wide(""), Wide(""), Wide(""));
        // Private client consumes bit 7 before the native byte is stored. Native
        // status, nickname creation and all original low-bit semantics stay intact.
        return Join(Bytes((byte)(p.NeedsNickname ? 1 : 0), (byte)(showTutorial ? 0x80 : 0)), Wide(p.Account), info, U32(1), Character(p, inv), U32(1), Record(p, inv.CharacterRecord(p.Id)), U64(serverTime ?? (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds()), U32(0), Bytes(0), U32(0), Bytes(0), clan, Bytes(0), U32(0), U64(0), U32(0));
    }
    // Directory-server field is the original lobby/server listing capacity,
    // not a map's participant count. Map capacity (including BOTs) comes from
    // room.Settings[5] and is handled independently by BotConfiguration.
    public const uint LobbyServerCapacity = 64;
    public static byte[] Servers(IPAddress? ip = null, int port = LanNetwork.DefaultLobbyPort)
    {
        uint addr = LanNetwork.ToU32HostOrder(ip ?? IPAddress.Loopback);
        string tag = ip == null || IPAddress.IsLoopback(ip) ? "本地离线大厅 · " : "局域网联机大厅 · ";
        return Vector(Groups.Select(g => Join(Wide("测试服务器"), U32(addr), U16(port), Wide(g.Key), U32(0), U32(g.Id), U32(0), U32(LobbyServerCapacity), Wide(""), Zero(12), Wide(tag + g.Title), U32(0))));
    }
    public static Room Create(byte[] payload, uint owner) => Create(payload, owner, out _);
    public static Room Create(byte[] payload, uint owner, out string password)
    {
        var r = new Reader(payload);
        var room = new Room { Owner = owner, Title = r.Wide(), Settings = r.Take(10) };
        password = r.Wide(); // Only hashed by LobbyHub; never logged or stored in plaintext.
        room.Extra = [r.UShort(), r.UShort(), r.Byte(), r.Byte()]; r.Tail(); return room;
    }
    public static byte[] RoomInfo(Room room)
    {
        var s = room.Settings; var e = room.Extra;
        byte[] fields = new byte[15];
        int memberCount = Math.Min(Math.Max(1, room.Members.Count), 255);
        byte isPrivate = room.HasPassword ? (byte)1 : s[8];
        fields[1] = s[0]; fields[4] = s[1]; fields[5] = s[2]; fields[6] = s[3]; fields[7] = s[4]; fields[12] = s[5]; fields[13] = (byte)memberCount; fields[14] = s[6];
        return Join(U16(room.Id), U32(room.Owner), Wide(room.Title), fields, U16(e[0]), U16(e[1]), Bytes(s[9], isPrivate), Wide(""), Bytes((byte)e[2], 0), U32(0), Bytes((byte)e[3]), U32(0));
    }
    public static byte[] RoomList(IEnumerable<Room> rooms) => Vector(rooms.Select(RoomInfo));
    // Native 0x4B71D7 (LobbyUser): u32 gsn, u32 0, u32 level, Wide nickname, u8 status, u64 0, u8 0.
    // Native 0x58885D (packet_lobby_res_user_list): Vector<LobbyUser>, u16, u16.
    public static byte[] LobbyUsers(IEnumerable<(uint Id, string Nickname, uint Level)> users) =>
        Join(Vector(users.Select(u => Join(U32(u.Id), U32(0), U32(u.Level), Wide(u.Nickname), Bytes(0), U64(0), Bytes(0)))), U16(0), U16(0));
    // Native 0x58E7B2: Vector<peerinfo>, u32 owner.
    // Native 0x587DE5 (peerinfo): u32 profileId, u32 backendId, u32 level, u32 0,
    //   Wide nickname, Wide "", u8 army, Wide "", u32 0, u32 0, u32 0,
    //   u8 ready, u8 isOwner, Vector<(u32 ipHostOrder, u16 udpPort)>.
    public static byte[] Peers(Room room, string? hostIp = null, int gamePort = LanNetwork.DefaultGamePort)
    {
        if (room.Members.Count == 0) return Join(U32(0), U32(room.Owner));
        return Join(Vector(room.Members.Select(m =>
        {
            string rawIp = m.ProfileId == room.Owner && !string.IsNullOrWhiteSpace(hostIp) ? hostIp! : m.Ip;
            IPAddress ip = LanNetwork.TryParseIPv4(rawIp, out var parsed) ? parsed : IPAddress.Loopback;
            ushort port = m.UdpPort != 0 ? m.UdpPort : (ushort)gamePort;
            byte isOwner = (byte)(m.ProfileId == room.Owner ? 1 : 0);
            byte ready = (byte)(m.Ready || isOwner != 0 ? 1 : 0);
            return Join(U32(m.ProfileId), U32(m.BackendId), U32(m.Level), U32(0),
                Wide(m.Nickname), Wide(""), Bytes(m.Army), Wide(""),
                U32(0), U32(0), U32(0), Bytes(ready, isOwner),
                Vector([Join(U32(LanNetwork.ToU32HostOrder(ip)), U16(port))]));
        })), U32(room.Owner));
    }
    public static byte[] Change(Room room, byte[] payload)
    {
        var r = new Reader(payload); string title = r.Wide(); byte[] f = r.Take(9);
        int playTime = r.UShort(), tickets = r.UShort(); byte priv = r.Byte(); r.Wide(); r.Byte(); r.Tail();
        byte[] body = Platform.Slice(payload, 0, r.Pos); body[Wide(title).Length + 6] = 1;
        var s = (byte[])room.Settings.Clone();
        s[0] = f[3]; s[1] = f[4]; s[2] = f[0]; s[3] = f[1]; s[4] = f[2]; s[5] = f[5]; s[6] = f[7]; s[8] = priv; s[9] = f[8];
        room.Title = title; room.Settings = s; room.Extra = [tickets, playTime, room.Extra[2], room.Extra[3]]; room.State = "waiting";
        return Join(Bytes(0), body);
    }
    public static void WaitRequest(byte[] payload)
    {
        if (payload.Length is not (9 or 13) || payload[0] > 1) throw new InvalidDataException("invalid wait-stage request");
    }
    public static void Size(byte[] payload, params int[] sizes) { if (!sizes.Contains(payload.Length)) throw new InvalidDataException("invalid request size"); }
}

internal sealed partial class LobbySession
{
    private readonly Inventory inv;
    private readonly Dictionary<uint, (long Expiry, uint Server)> handoffs;
    private readonly Action<string> botConfig;
    private readonly Action<object> log;
    private readonly Func<ulong> serverTime;
    private readonly LobbyHub? hub;
    private readonly Func<byte[], CancellationToken, Task>? push;
    private readonly IPAddress? localIp;
    private readonly IPAddress? remoteIp;
    private readonly object seqLock = new();
    private uint sequence = 1;
    private Profile? profile;
    private Room? room;
    private string active = "lobby";
    private List<byte[]> output = [];
    private List<(LobbySession Session, byte[] Frame)> pendingBroadcasts = [];
    private readonly EnchantSession enchantSession = new();
    private string roundId = "";
    private byte[]? roundResult;
    private bool roundFinishPending;
    private int roundFinishLateAcksRemaining;
    private long roundFinishGraceUntilMs;
    internal const int MaxLateRoundFinishAcks = 4;
    internal const long LateRoundFinishGraceMs = 15_000;
    private void ClearRoundFinishAllowance()
    {
        roundFinishPending = false;
        roundFinishLateAcksRemaining = 0;
        roundFinishGraceUntilMs = 0;
    }
    public LobbySession(Inventory inventory, Dictionary<uint, (long, uint)> handoffs, Action<string> botConfig, Action<object>? log = null, Func<ulong>? clock = null,
        LobbyHub? hub = null, Func<byte[], CancellationToken, Task>? push = null, IPAddress? localIp = null, IPAddress? remoteIp = null)
    {
        inv = inventory; this.handoffs = handoffs; this.botConfig = botConfig; this.log = log ?? (_ => { });
        serverTime = clock ?? (() => (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        playClock = clock ?? (() => (ulong)(Platform.TickCount64 / 1000));
        this.hub = hub; this.push = push; this.localIp = localIp; this.remoteIp = remoteIp;
    }
    private uint NextSequence() { lock (seqLock) return sequence++; }
    internal bool TryIdentity(out uint id, out string nickname, out uint level)
    {
        var p = Volatile.Read(ref profile);
        if (p == null) { id = 0; nickname = ""; level = 0; return false; }
        id = p.Id; nickname = p.Nickname; level = p.Level; return true;
    }
    internal IPAddress AdvertisedHostIp() => hub != null ? hub.ServerAddressFor(localIp, remoteIp) : IPAddress.Loopback;
    internal byte[] BuildPush(string name, byte[] payload) => Encode(name, payload, NextSequence());
    internal Task PushAsync(byte[] frame, CancellationToken stop) => push != null ? push(frame, stop) : Task.CompletedTask;
    internal List<(LobbySession Session, byte[] Frame)> DrainBroadcasts()
    {
        var drained = pendingBroadcasts;
        pendingBroadcasts = [];
        return drained;
    }
    internal void MarkGameStarting(string sharedRoundId)
    {
        StopPlaytime();
        LeaveCards();
        active = "game";
        roundId = sharedRoundId;
        roundResult = null;
        ClearRoundFinishAllowance();
        roundFinishPending = true;
    }
    private bool IsLocalLoopback => remoteIp == null || IPAddress.IsLoopback(remoteIp);
    private Profile Player => profile ?? throw new InvalidDataException("request before local login");
    // pendingKind names the request in the "no room" error; without it a broken
    // handler somewhere in the chain is impossible to locate.
    private uint pendingKind;
    internal bool LoggedIn => profile != null;
    internal byte[] TakeOutput() { var bytes = Join(output.ToArray()); output = []; return bytes; }
    internal object DiagnosticContext() => new
    {
        pending_kind = "0x" + pendingKind.ToString("x"),
        active,
        map_id = room == null ? (byte?)null : room.Settings[0],
        mode = room == null ? (byte?)null : room.Settings[1],
        room_state = room?.State,
    };
    private Room CurrentRoom => room ?? throw new InvalidDataException("request outside room (kind 0x" + pendingKind.ToString("x") + ")");
    private void Send(string name, byte[] payload) => output.Add(Encode(name, payload, NextSequence()));
    private void Enter(int service) => Send("packet_enter_service", Join(U32(Player.Id), U32(service)));
    private void SendWarehouseInventory()
    {
        Player.State = inv.StateFor(Player.Id);
        RefreshEconomy();
        Send("packet_res_update_myinfo", LobbyWire.MyInfo(Player, inv));
        log(new { @event = "character_inventory_refreshed", reason = "warehouse_entry", packet = "packet_res_update_myinfo", profile_id = Player.Id, owned_count = Player.State.items.Count });
    }
    private void PushUpdatedProfile(string reason)
    {
        Player.State = inv.StateFor(Player.Id);
        RefreshEconomy();
        economyDirty = false; progressionDirty = false;
        Send("packet_res_update_myinfo", LobbyWire.MyInfo(Player, inv));
        ConditionPacket();
        log(new { @event = "local_profile_pushed", reason, profile_id = Player.Id, level = Player.Level, experience = Player.Experience, bp = Player.GameMoney });
    }
    private void ResetBots()
    {
        if (hub == null || !hub.IsLanHost || IsLocalLoopback)
            botConfig(BotConfiguration(null));
    }
    internal static byte ResolveFirstWeaponClass(Profile profile, Inventory inventory, byte requested, byte army)
    {
        bool HasCompatiblePrimary(Equipment kit)
        {
            if (kit.@class > 6 || kit.slots.Count <= 2 || kit.slots[2] == 0) return false;
            var owned = profile.State.items.SingleOrDefault(i => i.serial == kit.slots[2]);
            if (owned == null || !inventory.Catalogue.TryGetValue(owned.code, out var item)) return false;
            return item.Type == 0 && item.Category1 == 3 && (item.ClassFlag & (1u << (int)kit.@class)) != 0
                && (army == 0 || item.Number("army") == 0 || item.Number("army") == army);
        }

        var current = profile.State.kits.SingleOrDefault(k => k.@class == requested);
        if (current != null && HasCompatiblePrimary(current)) return requested;
        var fallback = profile.State.kits.Where(HasCompatiblePrimary).OrderBy(k => k.@class).FirstOrDefault();
        return fallback == null ? requested : checked((byte)fallback.@class);
    }

    public static string BotConfiguration(Room? room)
    {
        bool enabled = room != null && room.State == "starting" && room.Settings[2] != 0;
        // Map total population is capped at 100 (human + BOTs); independent of server-list metadata.
        int capacity = room == null ? 16 : Math.Min(Math.Max((int)room.Settings[5], 1), 100);
        string config = $"enabled={(enabled ? 1 : 0)}\ncapacity={capacity}\nround={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000000 + (Platform.TickCount64 % 1000000)}\n";
        // Publish the plan with the round in the same atomic config write.
        if (room == null) BotClassPlans.Prime();
        return enabled && capacity >= 64 ? config + BotClassPlans.Consume() : config;
    }
    private void PeersAndStart()
    {
        if (CurrentRoom.Settings[2] == 0)
        {
            // All 11 Training maps (break_through, gulf_of_oman, strike_at_karkand,
            // zatar_wetlands) assign the human trainee to Team 2 (US): start
            // ControlPoints/SpawnPoints use ObjectTemplate.team 2, kits use us_tut_*,
            // and BFO.MainDLL.dll 0x10366762 defaults unset backendId=1 to (1&1)+1 = 2.
            // Explicitly set Team 2 here so a prior Team 1 (MEC) PvP match cannot
            // strand the trainee on Team 1 with zero active spawn points.
            CurrentRoom.Army = 2;
            Send("packet_res_set_army", Join(Bytes(0), U32(Player.Id), Bytes(2, 0)));
            log(new { @event = "local_training_army_assigned", army = 2, room_id = CurrentRoom.Id });
            return;
        }
        // Native 0x4976DE includes the local row using UserInfo+212. Team 0
        // is omitted by WaitingRoomInfo.ResetTeamArray, leaving the host
        // invisible until a manual team switch. Set the real local army
        // BEFORE publishing the roster, preserving an explicit team choice.
        // Client army numbering matches engine teams: 1 = 联邦 (MEC),
        // 2 = 龙帝国 (US).
        if (CurrentRoom.Army is not (1 or 2)) CurrentRoom.Army = 1;
        byte selfArmy = hub != null ? hub.MemberArmy(CurrentRoom, Player.Id, CurrentRoom.Army) : CurrentRoom.Army;
        Send("packet_res_set_army", Join(Bytes(0), U32(Player.Id), Bytes(selfArmy, 0)));
        log(new { @event = "local_army_assigned", army = selfArmy, room_id = CurrentRoom.Id });
        byte[] peers = hub != null ? hub.SnapshotPeers(CurrentRoom, AdvertisedHostIp().ToString()) : LobbyWire.Peers(CurrentRoom);
        Send("packet_gs_peerinfo_list", peers);
        if (CurrentRoom.Owner == Player.Id) Send("packet_res_activate_start_button", Bytes(1));
    }
    public byte[] Handle(Packet request)
    {
        output = [];
        pendingBroadcasts = [];
        DrainLocalWallet();
        pendingKind = request.Kind;
        var p = request.Payload;
        bool Is(string name) => request.Kind == Id(name);
        log(new { @event = "request", kind = $"0x{request.Kind:x}", size = p.Length, sequence = request.Sequence });
        if (Is("packet_login"))
        {
            CloseLocalWallet();
            StopPlaytime();
            LeaveCards();
            enchantSession.Remaining = 0; roundId = ""; roundResult = null; ClearRoundFinishAllowance(); room = null; active = "lobby";
            if (hub != null && hub.IsLanHost && profile != null)
            {
                hub.Unregister(profile.Id, this, out var left);
                pendingBroadcasts.AddRange(left);
            }
            string account = new Reader(p).Wide();
            var nextProfile = inv.ProfileFor(account, promptForNew: true);
            if (hub != null && hub.IsLanHost && !hub.TryRegisterLogin(nextProfile.Id, this))
            {
                log(new { @event = "duplicate_login_rejected", profile_id = nextProfile.Id });
                throw new InvalidDataException("该账号已在线，请每位玩家使用不同账号登录。");
            }
            profile = nextProfile;
            if (!profile.NeedsNickname && IsLocalLoopback) OpenLocalWallet();
            inv.RecoverCards(profile.Id); RefreshEconomy();
            economyDirty = false; progressionDirty = false;
            Send("packet_res_iteminfo", inv.CataloguePayload(false)); Send("packet_login_result", LobbyWire.Login(profile, inv, serverTime(), inv.ClaimTutorialPrompt(profile)));
            Send("packet_res_pmangcash", Inventory.CashPayload(profile.Cash));
            string digest = Platform.ToHex(Platform.Sha256(System.Text.Encoding.UTF8.GetBytes(account))).ToLowerInvariant().Substring(0, 16);
            log(new { @event = "login_result_sent", profile_id = profile.Id, account_digest = digest });
            if (handoffs.Remove(profile.Id, out var handoff) && handoff.Expiry > Platform.TickCount64) Enter(1);
        }
        else if (CardRequest(request) || ServiceRequest(request) || ModalRequest(request)) { }
        else if (Is("packet_req_check_nickname"))
        {
            var r = new Reader(p); string name = r.Wide(); r.Tail();
            Send("packet_res_check_nickname", Join(Wide(name), Bytes(inv.NicknameStatus(Player.Id, name))));
        }
        else if (Is("packet_req_register_user"))
        {
            var r = new Reader(p); string name = r.Wide(); r.Tail();
            byte status = Player.NeedsNickname ? inv.NicknameStatus(Player.Id, name) : (byte)103;
            if (status == 0) profile = inv.SetNickname(Player.Account, name);
            Send("packet_res_register_user", Join(Wide(name), U32(Player.Id), Bytes(status)));
            if (status == 0)
            {
                if (IsLocalLoopback) OpenLocalWallet();
                Send("packet_res_iteminfo", inv.CataloguePayload(false));
                Send("packet_login_result", LobbyWire.Login(Player, inv, serverTime(), inv.ClaimTutorialPrompt(Player)));
                Send("packet_res_pmangcash", Inventory.CashPayload(Player.Cash));
                log(new { @event = "local_character_created", profile_id = Player.Id });
            }
        }
        else if (Is("packet_req_server_list"))
        {
            LobbyWire.Size(p, 4);
            var advertised = hub != null ? hub.ServerAddressFor(localIp, remoteIp) : IPAddress.Loopback;
            int port = hub?.LobbyPort ?? LanNetwork.DefaultLobbyPort;
            Send("packet_res_server_list", LobbyWire.Servers(advertised, port));
        }
        else if (Is("packet_req_quick_join"))
        {
            _ = Player; LobbyWire.Size(p, 5, 9);
            if (hub != null && hub.IsLanHost)
            {
                var (status, joined, notify) = hub.JoinRoom(0, null, this, Player, remoteIp ?? IPAddress.Loopback);
                pendingBroadcasts.AddRange(notify);
                Send("packet_res_join_room", Bytes(status, 0));
                if (status == 0 && joined != null)
                {
                    StopPlaytime(); LeaveCards(); ClearRoundFinishAllowance(); room = joined; active = "room";
                    Send("packet_gs_res_room_info", LobbyWire.RoomInfo(joined));
                    PeersAndStart();
                    log(new { @event = "lan_quick_join_ok", room_id = joined.Id, profile_id = Player.Id });
                }
                else log(new { @event = "quick_join_no_room", status });
            }
            else
            {
                // Native 0x574779 reads exactly two bytes. Status 6 reaches the
                // original "没有待机房 / 可以直接建立新房间" dialog at 0x536D4B.
                // A local single-player session has no remote rooms to join.
                Send("packet_res_join_room", Bytes(6, 0));
                log(new { @event = "quick_join_no_room", status = 6 });
            }
        }
        else if (Is("packet_req_join_room"))
        {
            // Native 0x57562F: u32 roomId, Wide password, optional 4B tail.
            var r = new Reader(p); uint targetRoom = r.UInt(); string password = r.Wide(); r.Tail();
            if (hub != null && hub.IsLanHost)
            {
                var (status, joined, notify) = hub.JoinRoom(targetRoom, password, this, Player, remoteIp ?? IPAddress.Loopback);
                pendingBroadcasts.AddRange(notify);
                Send("packet_res_join_room", Bytes(status, 0));
                if (status == 0 && joined != null)
                {
                    StopPlaytime(); LeaveCards(); ClearRoundFinishAllowance(); room = joined; active = "room";
                    Send("packet_gs_res_room_info", LobbyWire.RoomInfo(joined));
                    PeersAndStart();
                    log(new { @event = "lan_room_joined", room_id = joined.Id, profile_id = Player.Id });
                }
                else log(new { @event = "lan_room_join_rejected", room_id = targetRoom, status, profile_id = Player.Id });
            }
            else
            {
                Send("packet_res_join_room", Bytes(6, 0));
                log(new { @event = "join_room_offline_rejected", room_id = targetRoom });
            }
        }
        else if (Is("packet_req_connect_server"))
        {
            LobbyWire.Size(p, 4, 8); uint selected = BitConverter.ToUInt32(p, 0);
            if (!LobbyWire.Groups.Any(g => g.Id == selected)) throw new InvalidDataException("unknown local server ID");
            hub?.SetChannel(Player.Id, selected);
            handoffs[Player.Id] = (Platform.TickCount64 + 30000, selected); Send("packet_res_connect_server", U32(0));
        }
        else if (Is("packet_req_switch_to_lobby"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); StopPlaytime(); LeaveCards();
            bool fromMatch = active == "game" || roundResult != null;
            if (hub != null && hub.IsLanHost) pendingBroadcasts.AddRange(hub.LeaveRoom(Player.Id));
            Send("packet_res_switch_to_lobby", Bytes(0)); Enter(1);
            if (fromMatch) PushUpdatedProfile("switch_to_lobby");
            room = null; roundId = ""; roundResult = null; ClearRoundFinishAllowance(); active = "lobby"; enchantSession.Remaining = 0; ResetBots();
        }
        else if (Is("packet_req_wait_stage"))
        {
            _ = Player; LobbyWire.WaitRequest(p); StopPlaytime();
            LeaveCards();
            if (room == null)
            {
                Send("packet_res_wait_stage", U32(0)); Enter(1); active = "lobby"; enchantSession.Remaining = 0; ResetBots();
                log(new { @event = "wait_stage_in_lobby" });
            }
            else if (active is "shop" or "inven" or "infocenter" or "gashashop")
            {
                // SubStageBase::OnEnterService (0x50FB11) returns to saved stage on 1 or 4,
                // while WaitingRoom::OnEnterService (0x48BAA7) keeps the room on 4 and exits on 1.
                Send("packet_res_wait_stage", U32(0)); Enter(4);
                active = "room"; enchantSession.Remaining = 0; ResetBots();
                PeersAndStart();
                log(new { @event = "return_from_substage_sent", destination = active });
            }
            else
            {
                bool fromMatch = active == "game" || CurrentRoom.State is "finished" or "finishing" or "starting";
                if (fromMatch || roundFinishPending)
                {
                    // Tank Battle (gpm_ttd, mode 27) emits finish_one_round (0xd0048) twice
                    // both on manual exit and on round end (~100ms to ~5s apart) after wait_stage.
                    roundFinishPending = false;
                    roundFinishLateAcksRemaining = MaxLateRoundFinishAcks;
                    roundFinishGraceUntilMs = Platform.TickCount64 + LateRoundFinishGraceMs;
                }
                CurrentRoom.State = "waiting"; roundResult = null; active = "room"; ResetBots();
                Send("packet_res_wait_stage", U32(0));
                if (fromMatch) PushUpdatedProfile("wait_stage");
                PeersAndStart();
                log(new { @event = "return_to_waiting_room_sent", room_id = CurrentRoom.Id });
            }
        }
        else if (Is("packet_req_switch_to_shop") || Is("packet_req_switch_to_inven"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); string dest = Is("packet_req_switch_to_shop") ? "shop" : "inven";
            Inventory.SetWallet(Player, inv.Wallet(Player.Id));
            Send("packet_res_pmangcash", Inventory.CashPayload(Player.Cash));
            Send("packet_res_iteminfo", inv.CataloguePayload());
            // res_charinfo/res_inveninfo have readers but no live UI consumer.
            // The common update_myinfo handler calls 0x5607BD, replacing owned
            // items and rebuilding their lookup before the warehouse opens.
            if (dest == "inven") SendWarehouseInventory();
            Send("packet_res_switch_to_" + dest, Bytes(0)); Enter(dest == "shop" ? 5 : 7); active = dest;
        }
        else if (Is("packet_req_inveninfo"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); Player.State = inv.StateFor(Player.Id);
            Send("packet_res_inveninfo", Vector(Player.State.items.Select(inv.InvenItem)));
        }
        else if (Is("packet_req_charinfo"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); Checkpoint(); RefreshEconomy(); Player.State = inv.StateFor(Player.Id);
            Send("packet_res_charinfo", Join(U32(1), LobbyWire.Character(Player, inv)));
        }
        else if (Is("packet_req_gift_item_count"))
        {
            LobbyWire.Size(p, 8, 12);
            if (BitConverter.ToUInt32(p, 0) != Player.Id || BitConverter.ToUInt32(p, 4) != 1) throw new InvalidDataException("gift profile mismatch");
            Send("packet_res_gift_item_count", Join(U32(Player.Id), U32(1), U32(0)));
        }
        else if (Is("packet_req_buy_item") || Is("packet_req_buy_cash_item"))
        {
            bool cash = Is("packet_req_buy_cash_item");
            var purchase = cash ? inv.BuyCash(Player.Id, p) : inv.Buy(Player.Id, p); Player.State = purchase.State;
            Inventory.SetWallet(Player, inv.Wallet(Player.Id));
            Send(cash ? "packet_res_buy_cash_item" : "packet_res_buy_item", purchase.Body);
            // Keep only the native purchase ACK while its Equip dialog is
            // active: replacing charinfo here would erase the 128-byte pending
            // shop rows used by 0x4C2B4C. Publish the committed owned inventory
            // through update_myinfo when the player enters the warehouse.
            uint code = p.Length >= 8 ? BitConverter.ToUInt32(p, 4) : 0;
            log(new { @event = "local_item_purchase", status = purchase.Status, currency = cash ? "CP" : "BP", code,
                owned_count = Player.State.items.Count, granted = Player.State.items.Where(i => i.code == code).Select(i => new { i.serial, i.code }).ToArray(),
                bp = Player.GameMoney, cp = Player.Cash, tokens = Player.Tokens });
        }
        else if (Is("packet_req_open_gift_item"))
        {
            var opened = inv.OpenItem(Player.Id, p); Player.State = opened.State;
            Inventory.SetWallet(Player, inv.Wallet(Player.Id));
            Send("packet_res_open_gift_item", opened.Body);
            log(new { @event = "local_item_open", status = opened.Status, bp = Player.GameMoney, cp = Player.Cash, tokens = Player.Tokens });
        }
        else if (Is("packet_req_use_invenitem"))
        {
            if (inv.IsActiveUse(Player.Id, p))
            {
                string? mode = active == "game" && room != null && room.State == "starting" && room.Settings[2] != 0
                    ? inv.ActiveMode(room.Settings[1]) : null;
                var result = inv.UseActiveItem(Player.Id, p, mode, roundId, request.Sequence); Player.State = result.State;
                Send("packet_res_use_invenitem", result.Body);
                log(new { @event = "local_active_item_used", status = result.Status, code = result.Code,
                    slot = result.Slot + 1, parameter = result.Value, remaining = result.Remaining, mode, replayed = result.Replayed });
            }
            else
            {
                var result = inv.UseCoupon(Player.Id, p, enchantSession); Player.State = result.State;
                Send("packet_res_use_invenitem", result.Body);
                log(new { @event = "local_coupon_used", status = result.Status, remaining = enchantSession.Remaining });
            }
        }
        else if (Is("packet_req_enchant_item"))
        {
            var result = inv.Enchant(Player.Id, p, enchantSession); Player.State = result.State;
            if (result.Status == 1) Inventory.SetWallet(Player, inv.Wallet(Player.Id));
            Send("packet_res_enchant_item", result.Body);
            log(new { @event = "local_weapon_enchanted", status = result.Status, remaining = enchantSession.Remaining });
        }
        else if (Is("packet_req_remove_free_enchant_session"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); enchantSession.Remaining = 0;
            log(new { @event = "local_enchant_session_closed" });
        }
        else if (Is("packet_req_finish_one_round"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            bool inActiveRound = room != null && room.State is "starting" or "finishing" or "finished";
            bool inLateGrace = roundFinishLateAcksRemaining > 0 && Platform.TickCount64 <= roundFinishGraceUntilMs;
            if (!inActiveRound && !roundFinishPending && !inLateGrace) throw new InvalidDataException("round finish outside game");
            StopPlaytime();
            if (inActiveRound)
            {
                roundFinishPending = false;
                Send("packet_res_finish_one_round", []);
                if (CurrentRoom.State == "starting") CurrentRoom.State = "finishing";
                log(new { @event = "round_finish_ack_sent" });
            }
            else
            {
                if (roundFinishPending) roundFinishPending = false;
                else if (roundFinishLateAcksRemaining > 0) roundFinishLateAcksRemaining--;
                Send("packet_res_finish_one_round", []);
                // Tank Battle (mode 27) can emit duplicate finish_one_round packets after
                // wait_stage has already returned the room to "waiting". ACK within the
                // bounded grace window without reverting room.State or dropping TCP.
                log(new { @event = "round_finish_late_ack_sent", remaining = roundFinishLateAcksRemaining, context = DiagnosticContext() });
            }
        }
        else if (Is("packet_req_pve_end_of_round"))
        {
            if (CurrentRoom.Settings[2] != 0 || CurrentRoom.State is not ("finishing" or "starting" or "finished") || roundId == "")
                throw new InvalidDataException("training result outside active round");
            var result = TrainingResult.Parse(p, Player.Id);
            StopPlaytime();
            if (roundResult == null)
            {
                inv.StoreTrainingResult(Player.Id, roundId, CurrentRoom, result);
                roundResult = result.Payload(Player, inv.ProgressForRound(Player.Id, roundId)); CurrentRoom.State = "finished"; ResetBots();
            }
            Send("packet_pve_eor_data", roundResult);
            log(new { @event = "training_result_sent", room_id = CurrentRoom.Id, map_id = CurrentRoom.Settings[0], size = roundResult.Length });
        }
        else if (Is("packet_req_end_of_round"))
        {
            if (CurrentRoom.Settings[2] == 0 || CurrentRoom.State is not ("finishing" or "starting" or "finished") || roundId == "")
                throw new InvalidDataException("match result outside active round");
            var result = MatchResult.Parse(p, Player.Id);
            StopPlaytime();
            if (roundResult == null)
            {
                var settled = inv.CompleteMatch(Player.Id, roundId, CurrentRoom, result,
                    result.Payload(Player, inv.ProgressForRound(Player.Id, roundId)));
                roundResult = settled.Payload; CurrentRoom.State = "finished"; ResetBots();
                CardsPrepared(settled);
            }
            Send("packet_pvp_eor_data", roundResult);
            log(new { @event = "match_result_sent", room_id = CurrentRoom.Id, map_id = CurrentRoom.Settings[0],
                mode = CurrentRoom.Settings[1], size = roundResult.Length, cards = cardBoard != null });
        }
        else if (new[] { "kitinfo", "dressinfo", "passiveinfo" }.Any(n => Is("packet_req_update_" + n)))
        {
            string name = new[] { "kitinfo", "dressinfo", "passiveinfo" }.First(n => Is("packet_req_update_" + n));
            byte[] body; int status = 0;
            try { var result = inv.Update(Player.Id, name, p); body = result.Body; Player.State = result.State; }
            catch (InvalidDataException e)
            {
                status = 1;
                body = Join(name == "passiveinfo" ? Inventory.BlankPassive() : U32(0), Bytes(1));
                log(new { @event = "loadout_rejected", kind = name, reason = e.Message });
            }
            Send("packet_res_update_" + name, body);
            log(new { @event = "local_equipment_update", kind = name, status, bp = inv.Wallet(Player.Id).Bp, owned_count = Player.State.items.Count });
        }
        else if (Is("packet_req_set_army"))
        {
            // The client does send this (three times on the first room join), but
            // only while the room is still selectable. Never throw here: a
            // rejection used to leave the host on the default army with no trace,
            // so record the requested value and the state instead.
            LobbyWire.Size(p, 1, 5);
            byte requested = p[0];
            bool canChange = hub != null && hub.IsLanHost
                ? hub.IsMember(CurrentRoom, Player.Id)
                : CurrentRoom.Owner == Player.Id;
            bool accepted = canChange && requested is 1 or 2 &&
                CurrentRoom.State is "waiting" or "starting";
            if (accepted)
            {
                if (CurrentRoom.Owner == Player.Id) CurrentRoom.Army = requested;
                hub?.UpdateMemberArmy(CurrentRoom, Player.Id, requested);
                byte[] armyPayload = Join(Bytes(0), U32(Player.Id), Bytes(requested, 0));
                Send("packet_res_set_army", armyPayload);
                if (hub != null && hub.IsLanHost)
                {
                    pendingBroadcasts.AddRange(hub.BroadcastToRoom(CurrentRoom, Player.Id, "packet_res_set_army", armyPayload));
                    pendingBroadcasts.AddRange(hub.BroadcastPeers(CurrentRoom, Player.Id));
                    Send("packet_gs_peerinfo_list", hub.SnapshotPeers(CurrentRoom, AdvertisedHostIp().ToString()));
                }
            }
            log(new { @event = "local_army_request", requested, accepted, state = CurrentRoom.State, owner = CurrentRoom.Owner == Player.Id });
        }
        else if (Is("packet_req_first_weaponset"))
        {
            LobbyWire.Size(p, 5, 9);
            uint reqPlayer = BitConverter.ToUInt32(p, 0);
            bool allowed = hub != null && hub.IsLanHost
                ? reqPlayer == Player.Id && hub.IsMember(CurrentRoom, Player.Id)
                : CurrentRoom.Owner == Player.Id && reqPlayer == Player.Id;
            if (!allowed || p[4] > 6) throw new InvalidDataException("invalid weaponset");
            byte army = hub != null ? hub.MemberArmy(CurrentRoom, Player.Id, CurrentRoom.Army) : CurrentRoom.Army;
            byte requested = p[4], selected = ResolveFirstWeaponClass(Player, inv, requested, army);
            if (CurrentRoom.Owner == Player.Id) CurrentRoom.FirstClass = selected;
            Send("packet_res_first_weaponset", Join(U32(1), U32(Player.Id), Bytes(selected)));
            var kit = Player.State.kits.SingleOrDefault(k => k.@class == selected);
            var primary = kit == null || kit.slots.Count <= 2 ? null : Player.State.items.SingleOrDefault(i => i.serial == kit.slots[2]);
            string? weaponName = primary != null && inv.Catalogue.TryGetValue(primary.code, out var weapon) ? weapon["name"] : null;
            log(new { @event = "first_weaponset_selected", requested_class = requested, selected_class = selected, fallback = requested != selected,
                primary_serial = primary?.serial, primary_code = primary?.code, primary_name = weaponName, primary_slot = kit?.slots.ElementAtOrDefault(2) });
        }
        else if (Is("packet_req_create_room"))
        {
            var created = LobbyWire.Create(p, Player.Id, out string password); StopPlaytime(); LeaveCards(); ClearRoundFinishAllowance(); room = created; active = "room";
            if (hub != null && hub.IsLanHost)
                hub.CreateRoom(created, hub.GetChannel(Player.Id), this, Player, password, localIp ?? IPAddress.Loopback);
            Send("packet_res_create_room", Bytes(0)); Send("packet_gs_res_room_info", LobbyWire.RoomInfo(room)); PeersAndStart();
            log(new { @event = "local_room_created", room_id = room.Id, map_id = room.Settings[0], mode = room.Settings[1], capacity = room.Settings[5], has_password = room.HasPassword });
        }
        else if (Is("packet_gs_req_ready_tostart"))
        {
            if (CurrentRoom.State != "waiting") throw new InvalidDataException("ready outside waiting room");
            LobbyWire.Size(p, 5, 9); uint player = BitConverter.ToUInt32(p, 0);
            bool allowed = hub != null && hub.IsLanHost
                ? player == Player.Id && hub.IsMember(CurrentRoom, Player.Id)
                : player == Player.Id && player == CurrentRoom.Owner;
            if (!allowed || p[4] > 1) throw new InvalidDataException("invalid ready");
            bool ready = p[4] != 0;
            if (CurrentRoom.Owner == Player.Id) CurrentRoom.Ready = ready;
            hub?.UpdateMemberReady(CurrentRoom, Player.Id, ready);
            byte[] readyPayload = Join(U32(player), Bytes(p[4], 0));
            Send("packet_gs_res_ready_tostart", readyPayload);
            if (hub != null && hub.IsLanHost)
            {
                pendingBroadcasts.AddRange(hub.BroadcastToRoom(CurrentRoom, Player.Id, "packet_gs_res_ready_tostart", readyPayload));
                pendingBroadcasts.AddRange(hub.BroadcastPeers(CurrentRoom, Player.Id));
            }
        }
        else if (Is("packet_gs_req_startgame"))
        {
            _ = Player;
            if (hub != null && hub.IsLanHost && CurrentRoom.Owner != Player.Id)
            {
                log(new { @event = "non_owner_start_ignored", profile_id = Player.Id, room_id = CurrentRoom.Id });
            }
            else
            {
                CurrentRoom.State = "countdown"; active = "game";
                byte[] cd = Bytes(1);
                Send("packet_gs_req_start_countdown", cd);
                if (hub != null && hub.IsLanHost)
                    pendingBroadcasts.AddRange(hub.BroadcastToRoom(CurrentRoom, Player.Id, "packet_gs_req_start_countdown", cd));
            }
        }
        else if (Is("packet_gs_req_change_roominfo"))
        {
            if (hub != null && hub.IsLanHost && CurrentRoom.Owner != Player.Id)
            {
                log(new { @event = "non_owner_room_change_ignored", profile_id = Player.Id, room_id = CurrentRoom.Id });
            }
            else
            {
                byte[] changed = LobbyWire.Change(CurrentRoom, p);
                Send("packet_gs_res_change_roominfo", changed);
                if (CurrentRoom.Settings[2] != 0) Send("packet_res_activate_start_button", Bytes(1));
                if (hub != null && hub.IsLanHost)
                    pendingBroadcasts.AddRange(hub.BroadcastToRoom(CurrentRoom, Player.Id, "packet_gs_res_change_roominfo", changed));
            }
        }
        else if (Is("packet_gs_req_server_ready"))
        {
            if (CurrentRoom.State != "starting") throw new InvalidDataException("server ready before local game start");
            LobbyWire.Size(p, 0, 4); Send("packet_gs_res_server_ready", []);
        }
        else if (Is("packet_gs_res_start_countdown"))
        {
            if (hub != null && hub.IsLanHost && CurrentRoom.Owner != Player.Id)
            {
                // Owner's countdown completion drives backendId assignment and game start.
                log(new { @event = "joiner_countdown_ack_ignored", profile_id = Player.Id, room_id = CurrentRoom.Id });
            }
            else
            {
                if (CurrentRoom.State != "countdown") throw new InvalidDataException("unexpected countdown acknowledgement");
                StopPlaytime(); RefreshEconomy();
                LeaveCards();
                if (Player.AutoRecover && Player.Condition < 12000)
                {
                    var restored = inv.Recover(Player.Id); Inventory.SetEconomy(Player, restored.State); ConditionPacket();
                    log(new { @event = "automatic_condition_recovery", status = restored.Status, condition = Player.Condition });
                }
                CurrentRoom.State = "starting";
                if (hub == null || !hub.IsLanHost || IsLocalLoopback) botConfig(BotConfiguration(CurrentRoom));
                roundId = Guid.NewGuid().ToString("N"); roundResult = null; roundFinishPending = true;
                if (hub != null && hub.IsLanHost)
                {
                    pendingBroadcasts.AddRange(hub.BroadcastStartGame(CurrentRoom, Player.Id, roundId));
                    Send("packet_gs_peerinfo_list", hub.SnapshotPeers(CurrentRoom, AdvertisedHostIp().ToString()));
                }
                // Native 0x497161..0x497199: u32 superpeer_id (+0), u8 dedicated (+4),
                // u8 nCurRound (+5 -> [0x83cea0]+0x2C -> Flash RoomInfo.nCurRound), u8 result (+6).
                // Sending nCurRound=0 caused Flash EOR getters (0x531FDA / 0x52C749) to
                // underflow index (round - 1) and fault 5 seconds into the result screen.
                Send("packet_res_backendid", U16(1)); Send("packet_gs_res_startgame", Join(U32(Player.Id), Bytes(0, 1, 0)));
                log(new { @event = "local_game_start_sent", host = Player.Id, backend_id = 1, round = 1, members = CurrentRoom.Members.Count });
            }
        }
        else if (Is("packet_req_clan_list"))
        {
            _ = Player;
            // Native 0x4B7823 / 0x588C8C: u32 gsn, u8 listType, u32 page, u32 pageSize.
            var r = new Reader(p); uint gsn = r.UInt(); byte listType = r.Byte(); uint page = r.UInt(); r.UInt(); r.Tail();
            Send("packet_res_clan_list", Join(U32(gsn), Bytes(listType), U32(page), U32(0), U32(0)));
            log(new { @event = "local_clan_list_sent", list_type = listType, page });
        }
        else if (Is("packet_gs_relay_chatmsg"))
        {
            // Native 0x4AE368 / 0x4AE3BC: Wide sender, Wide msg, u8 type, u8 subType, u16 extra, u32 gsn.
            var r = new Reader(p); _ = r.Wide(); string msg = r.Wide(); byte chatType = r.Byte(), subType = r.Byte(); ushort extra = r.UShort(); uint gsn = r.UInt(); r.Tail();
            byte[] chatPayload = Join(Wide(Player.Nickname), Wide(msg), Bytes(chatType, subType), U16(extra), U32(gsn));
            Send("packet_gs_relay_chatmsg", chatPayload);
            if (hub != null && hub.IsLanHost && room != null)
                pendingBroadcasts.AddRange(hub.BroadcastToRoom(room, Player.Id, "packet_gs_relay_chatmsg", chatPayload));
            log(new { @event = "local_chat_relayed", chat_type = chatType, length = msg.Length });
        }
        else if (Is("packet_req_set_game_option")) Send("packet_res_set_game_option", inv.SaveGameOptions(Player.Id, p));
        else if (Is("packet_req_pmangcash")) {
            LobbyWire.Size(p, 0, 4); Inventory.SetWallet(Player, inv.Wallet(Player.Id));
            Send("packet_res_pmangcash", Inventory.CashPayload(Player.Cash));
        }
        else log(new { @event = "unimplemented_request", kind = $"0x{request.Kind:x}" });
        PublishEconomy();
        return Join(output.ToArray());
    }
}

internal sealed class LobbyServer : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly Inventory inventory;
    private readonly string evidence;
    private readonly Dictionary<uint, (long, uint)> handoffs = [];
    private readonly object logLock = new();
    private readonly bool isLanHost;
    private readonly int listenPort;
    private readonly LobbyHub? hub;
    private readonly ConcurrentDictionary<Guid, Task> clientTasks = new();
    private StreamWriter? log;
    private LobbySession? currentSession;
    private LocalWalletServer? walletServer;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public LobbyServer(string root, Features? features = null, int? portOverride = null)
    {
        inventory = new(root);
        evidence = Path.Combine(root, "evidence");
        isLanHost = features != null && LanNetwork.NormalizeMode(features.NetworkMode) == LanNetwork.ModeHost;
        listenPort = portOverride ?? (isLanHost ? features!.LanLobbyPort : LanNetwork.DefaultLobbyPort);
        int gamePort = isLanHost ? features!.LanGamePort : LanNetwork.DefaultGamePort;
        listener = new(isLanHost ? IPAddress.Any : IPAddress.Loopback, listenPort);
        hub = isLanHost ? new LobbyHub(inventory, true, listenPort, gamePort, features!.LanHostIp) : null;
    }
    internal int BoundPort => ((IPEndPoint)listener.LocalEndpoint).Port;
    private void Record(object value)
    {
        lock (logLock)
        {
            try { log?.WriteLine(JsonSerializer.Serialize(new { time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, detail = value })); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }
    private void Bots(string value) => BotConfigWriter.Write(Path.Combine(evidence, "local-room-bots.cfg"), value, Record);
    public void Start()
    {
        listener.ExclusiveAddressUse = true;
        listener.Start(isLanHost ? 16 : 2); // Bind first: never reuse or terminate an unrelated listener.
        try
        {
            Directory.CreateDirectory(evidence);
            log = new StreamWriter(Path.Combine(evidence, "local-lobby-csharp-events.jsonl"), true, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            walletServer = new LocalWalletServer(() => System.Threading.Volatile.Read(ref currentSession));
            walletServer.Start();
            BotConfigWriter.Write(Path.Combine(evidence, "local-room-bots.cfg"), LobbySession.BotConfiguration(null), Record, required: true);
            if (hub != null) hub.LobbyPort = BoundPort;
            string bindAddr = (isLanHost ? "0.0.0.0:" : "127.0.0.1:") + BoundPort;
            Record(new { @event = "listening", address = bindAddr, lan_host = isLanHost, implementation = "C#" });
            Completion = Run();
        }
        catch { listener.Stop(); if (walletServer != null) walletServer.DisposeAsync().AsTask().GetAwaiter().GetResult(); log?.Dispose(); throw; }
    }
    private async Task HandleClientAsync(TcpClient client)
    {
        using var owned = client;
        owned.NoDelay = true;
        using var closeOnStop = stop.Token.Register(owned.Close);
        IPAddress? localIp = (owned.Client.LocalEndPoint as IPEndPoint)?.Address;
        IPAddress? remoteIp = (owned.Client.RemoteEndPoint as IPEndPoint)?.Address;
        bool isLoopback = remoteIp == null || IPAddress.IsLoopback(remoteIp);
        using var stream = owned.GetStream();
        using var sendLock = new SemaphoreSlim(1, 1);
        async Task WriteFrameAsync(byte[] data, CancellationToken ct)
        {
            if (data.Length == 0) return;
            await sendLock.WaitAsync(ct);
            try { await stream.WriteAsync(data, 0, data.Length, ct); }
            finally { sendLock.Release(); }
        }
        var session = new LobbySession(inventory, handoffs, Bots, Record, hub: hub, push: WriteFrameAsync, localIp: localIp, remoteIp: remoteIp);
        if (isLoopback) System.Threading.Volatile.Write(ref currentSession, session);
        Record(new { @event = "connected", remote = remoteIp?.ToString(), lan_host = isLanHost });
        // One failed request or timer must not drop a logged-in player: keep the
        // replies already built, record the fault and carry on. Login failures
        // and broken framing still close the connection.
        string lastFault = "";
        byte[] Guarded(Func<byte[]> work)
        {
            try { return work(); }
            catch (Exception e) when (session.LoggedIn)
            {
                if (lastFault != (lastFault = e.ToString()))
                    Record(new { @event = "request_error", error = lastFault, context = session.DiagnosticContext() });
                return session.TakeOutput();
            }
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var prefix = new byte[4]; var readTask = stream.ReadAsync(prefix, 0, 1, stop.Token);
                // Keep exactly one pending socket read. Checkpoint on
                // this same session loop, never from a racing timer.
                while (!readTask.IsCompleted)
                {
                    await Task.WhenAny(readTask, Task.Delay(1000, stop.Token));
                    stop.Token.ThrowIfCancellationRequested();
                    if (!readTask.IsCompleted)
                    {
                        byte[] timed = Guarded(session.Pulse);
                        if (timed.Length != 0) await WriteFrameAsync(timed, stop.Token);
                    }
                }
                int read = await readTask;
                if (read == 0) break;
                await Platform.ReadExactly(stream, prefix, 1, prefix.Length - 1, stop.Token);
                uint length = BitConverter.ToUInt32(prefix, 0);
                if (length > MaxPayload || length % 8 != 0) throw new InvalidDataException("invalid frame prefix");
                var frame = new byte[length + 20]; prefix.CopyTo(frame, 0);
                await Platform.ReadExactly(stream, frame, 4, frame.Length - 4, stop.Token);
                var packet = Decode(frame);
                byte[] response = Guarded(() => session.Handle(packet));
                var broadcasts = session.DrainBroadcasts();
                if (response.Length != 0) await WriteFrameAsync(response, stop.Token);
                if (broadcasts.Count != 0) await LobbyHub.FlushAsync(broadcasts, stop.Token);
            }
        }
        catch (Exception e)
        {
            // Catch everything: an escaped exception here would end the accept loop.
            if (!stop.IsCancellationRequested)
                Record(new { @event = "connection_error", error = e.Message, remote = remoteIp?.ToString(), context = session.DiagnosticContext() });
        }
        finally
        {
            if (isLoopback && ReferenceEquals(System.Threading.Volatile.Read(ref currentSession), session))
                System.Threading.Volatile.Write(ref currentSession, null);
            try
            {
                session.Close();
                var leaveFrames = session.DrainBroadcasts();
                if (leaveFrames.Count != 0 && !stop.IsCancellationRequested)
                    await LobbyHub.FlushAsync(leaveFrames, stop.Token);
            }
            catch (Exception e) { Record(new { @event = "attendance_flush_error", error = e.Message }); }
            if (!isLanHost || isLoopback) Bots(LobbySession.BotConfiguration(null));
            Record(new { @event = "disconnected", remote = remoteIp?.ToString() });
        }
    }
    private async Task Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await Platform.Accept(listener, stop.Token);
                if (!isLanHost)
                {
                    await HandleClientAsync(client);
                }
                else
                {
                    Guid connId = Guid.NewGuid();
                    Task task = Task.Run(async () =>
                    {
                        try { await HandleClientAsync(client); }
                        finally { clientTasks.TryRemove(connId, out _); }
                    });
                    clientTasks[connId] = task;
                }
            }
        }
        catch (Exception error) when (stop.IsCancellationRequested
            && error is OperationCanceledException or ObjectDisposedException or SocketException or IOException) { }
        finally { listener.Stop(); }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); listener.Stop();
        try
        {
            await Completion;
            var pending = clientTasks.Values.ToArray();
            if (pending.Length > 0) await Task.WhenAll(pending);
        }
        finally { if (walletServer != null) await walletServer.DisposeAsync(); log?.Dispose(); stop.Dispose(); }
    }
}

// One immutable pack per large match. Prepare during lobby time on the local
// server pool; never queue work per spawn or wait for a worker in the game.
internal static class BotClassPlans
{
    private static Task<string>? ready;
    internal static void Prime()
    {
        if (System.Threading.Volatile.Read(ref ready) == null)
            System.Threading.Interlocked.CompareExchange(ref ready, BuildAsync(), null);
    }

    internal static string Consume()
    {
        var previous = System.Threading.Interlocked.Exchange(ref ready, BuildAsync());
        return previous?.Status == TaskStatus.RanToCompletion ? previous.Result : "";
    }

    // Separate team jobs share no random state. Publish both or neither;
    // Consume must not block the client even when the pool is saturated.
    private static async Task<string> BuildAsync()
    {
        var teams = await Task.WhenAll(Task.Run(BuildDeck), Task.Run(BuildDeck)).ConfigureAwait(false);
        return $"deck1={teams[0]}\ndeck2={teams[1]}\n";
    }

    private static string BuildDeck()
    {
        var random = new Random(Guid.NewGuid().GetHashCode());
        var cards = new char[52];
        for (int start = 0; start < cards.Length; start += 4)
        {
            for (int i = 0; i < 4; i++) cards[start + i] = (char)('0' + i);
            for (int i = 3; i > 0; i--)
            {
                int j = start + random.Next(i + 1);
                (cards[start + i], cards[j]) = (cards[j], cards[start + i]);
            }
        }
        return new string(cards);
    }
}

internal static class BotConfigWriter
{
    public static bool Write(string path, string value, Action<object> log, bool required = false)
    {
        try
        {
            Atomic.Write(path, System.Text.Encoding.ASCII.GetBytes(value));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { log(new { @event = "bot_config_write_failed", path = Path.GetFullPath(path), requested_enabled = value.IndexOf("enabled=1\n", StringComparison.Ordinal) >= 0, error = error.ToString() }); }
            catch { /* Logging must not take down the local match service. */ }
            if (required) throw new IOException("无法初始化 BOT 配置；游戏尚未启动：" + error.Message, error);
            return false;
        }
    }
}
