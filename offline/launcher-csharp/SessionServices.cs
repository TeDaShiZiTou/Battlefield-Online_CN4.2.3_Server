using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed partial class LobbySession
{
    private readonly Func<ulong> playClock;
    private ulong loadedAt, lastCheckpoint;
    private bool loaded;
    private bool economyDirty;
    private bool progressionDirty;
    private void RefreshEconomy()
    {
        Inventory.SetWallet(Player, inv.Wallet(Player.Id));
        Inventory.SetEconomy(Player, inv.Economy(Player.Id));
        Inventory.SetProgression(Player, inv.Progression(Player.Id));
        var titles = inv.Titles(Player.Id);
        Player.Title1 = titles.Title1; Player.Title2 = titles.Title2;
    }
    private void Checkpoint()
    {
        if (!loaded || profile == null || roundId == "") return;
        ulong now = playClock();
        // Do not rebase on a backwards clock; later recovery must not count
        // the same interval twice. Production uses monotonic TickCount64.
        if (now < loadedAt) return;
        var previous = Player.GameMoney;
        var state = inv.AccruePlaytime(Player.Id, roundId, now - loadedAt);
        var progression = inv.AccrueExperience(Player.Id, roundId, now - loadedAt);
        progressionDirty |= Player.Experience != progression.Experience || Player.Level != progression.Level;
        economyDirty |= Player.Attendance != state.Attendance || Player.Condition != state.Condition || Player.GameMoney != progression.Money;
        Inventory.SetEconomy(Player, state); Inventory.SetProgression(Player, progression); lastCheckpoint = now;
        log(new { @event = "attendance_checkpoint", profile_id = Player.Id, round_id = roundId,
            attendance = state.Attendance, total_half_points = state.TotalHalfPoints, salary_paid = state.Paid,
            pending_salary = state.Owed, wallet = progression.Money, credited = (long)progression.Money - previous,
            experience = progression.Experience, level = progression.Level, upgrade_paid = progression.Paid, upgrade_owed = progression.Owed });
    }
    public byte[] Pulse()
    {
        output = [];
        DrainLocalWallet();
        if (loaded && playClock() >= lastCheckpoint && playClock() - lastCheckpoint >= 30) Checkpoint();
        if (cardBoard != null && cardBoard.Selected == -1 && cardsDue != 0 && playClock() >= cardsDue)
        {
            ResolveCards(-1, "timeout", true); PublishEconomy();
        }
        PublishEconomy();
        return Join(output.ToArray());
    }
    public void Close()
    {
        CloseLocalWallet();
        Checkpoint();
        loaded = false;
        LeaveCards();
        if (hub != null && hub.IsLanHost && profile != null)
        {
            hub.Unregister(profile.Id, this, out var left);
            pendingBroadcasts.AddRange(left);
        }
    }
    private void StopPlaytime() { Checkpoint(); loaded = false; }
    private void PublishEconomy()
    {
        if (loaded || profile == null) return;
        if (economyDirty)
        {
            // CommonPacketManager::OnUpdateMyInfo (0x4AF45A) handles update_myinfo in
            // every lobby stage and refreshes BP/tokens/attendance/record; res_charinfo
            // has no live consumer in BFOClient.exe.
            Send("packet_res_update_myinfo", LobbyWire.MyInfo(Player, inv));
            ConditionPacket(); economyDirty = false;
        }
        if (progressionDirty)
        {
            // 0x588732 initializes a charrecord at packet+12; 0x58691E
            // dispatches its virtual reader. NOT a vector or an account ID.
            Send("packet_res_charrecord", LobbyWire.Record(Player, inv.CharacterRecord(Player.Id))); progressionDirty = false;
        }
    }
    // The final word is native nDurability, NOT the auto-recovery checkbox.
    private void ConditionPacket() => Send("packet_player_condition", Join(U32(Player.Id), U16(Player.Condition), U16(0)));
    private bool ServiceRequest(Packet request)
    {
        var p = request.Payload;
        bool Is(string name) => request.Kind == Id(name);
        if (Is("packet_req_switch_to_channel"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); StopPlaytime();
            LeaveCards();
            if (hub != null && hub.IsLanHost) pendingBroadcasts.AddRange(hub.LeaveRoom(Player.Id));
            room = null; active = "channel"; roundId = ""; roundResult = null; enchantSession.Remaining = 0;
            handoffs.Remove(Player.Id); ResetBots();
            // Reader 0x575BC6: u8. Enter-service dispatch 0x492BD5 maps 2
            // to ModeSelection, not lobby (1) or an invented channel number.
            Send("packet_res_switch_to_channel", Bytes(0)); Enter(2);
            log(new { @event = "local_channel_entered", profile_id = Player.Id });
        }
        else if (Is("packet_gs_req_kick_candidates"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // 0x5871BD: paired vectors<u16 backend ID, u16 remaining votes>.
            // Engine bots are not network peers; there are no other humans.
            Send("packet_gs_set_kick_candidates", Join(U32(0), U32(0)));
            log(new { @event = "local_kick_candidates", remote_humans = 0 });
        }
        else if (Is("packet_gs_req_kick_vote"))
        {
            _ = Player; var r = new Reader(p); ushort target = r.UShort(); byte vote = r.Byte(); r.Tail();
            if (vote > 1) throw new InvalidDataException("invalid kick vote boolean");
            // 0x47C1BE -> 0x4DE2D3: bool TRUE cancels/clears the vote;
            // false would START a phantom vote against a non-existent peer.
            Send("packet_gs_res_kick_vote", Join(U16(target), Bytes(1)));
            log(new { @event = "local_kick_rejected", target, reason = "no_remote_human" });
        }
        else if (Is("packet_req_auto_recover_condition"))
        {
            LobbyWire.Size(p, 1, 5); if (p[0] > 1) throw new InvalidDataException("invalid auto-recover boolean");
            Inventory.SetEconomy(Player, inv.SetAutoRecover(Player.Id, p[0] != 0));
            // Native 0x453738 sends a one-way setting, not a pending dialog.
            log(new { @event = "auto_recover_saved", enabled = Player.AutoRecover });
        }
        else if (Is("packet_req_check_recover_condition"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); Checkpoint(); RefreshEconomy();
            Send("packet_res_check_recover_condition", Join(Bytes(0), U32(12000 - Player.Condition), U32(12000)));
        }
        else if (Is("packet_req_recover_condition"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4); Checkpoint();
            var recovered = inv.Recover(Player.Id); Inventory.SetEconomy(Player, recovered.State);
            // Native 0x5776CE: status, condition, durability, actual wallet.
            Send("packet_res_recover_condition", Join(Bytes(recovered.Status), U16(Player.Condition), Bytes(0), U32(Player.GameMoney)));
            log(new { @event = "condition_recovered", status = recovered.Status, condition = Player.Condition, wallet = Player.GameMoney });
        }
        else if (Is("packet_req_user_loadcomplete"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            if (CurrentRoom.State is not ("starting" or "finishing" or "finished") || roundId == "") throw new InvalidDataException("load complete outside active round");
            if (!loaded && CurrentRoom.State == "starting") { loaded = true; loadedAt = lastCheckpoint = playClock(); }
            // 0x534C2C: one-way completion of async stage load. No ACK type.
            log(new { @event = "local_user_loadcomplete", round_id = roundId, room_id = CurrentRoom.Id });
        }
        else if (Is("packet_update_superpeer_score"))
        {
            _ = Player; var r = new Reader(p); uint clientCode = r.UInt(), score = r.UInt(), metric2 = r.UInt();
            float metric3 = BitConverter.ToSingle(r.Take(4), 0); r.Tail();
            if (float.IsNaN(metric3) || float.IsInfinity(metric3)) throw new InvalidDataException("invalid superpeer metric");
            log(new { @event = "local_host_metrics", clientCode, score, metric2, metric3, local_only = true });
        }
        else if (Is("packet_report_debug_info"))
        {
            _ = Player; var r = new Reader(p); uint code = r.UInt(); r.Tail();
            // Shipped reader 0x47039A is ONE DWORD, not arbitrary log text.
            log(new { @event = "local_client_debug", code, local_only = true });
        }
        else if (Is("packet_req_room_list"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            // Native 0x58888C -> 0x588031 reads a single Vector<RoomListItem>.
            if (hub != null && hub.IsLanHost)
            {
                uint channel = hub.GetChannel(Player.Id);
                var list = hub.RoomsInChannel(channel);
                Send("packet_res_room_list", LobbyWire.RoomList(list));
                log(new { @event = "local_room_list_sent", channel, count = list.Length });
            }
            else
            {
                Send("packet_res_room_list", U32(0));
                log(new { @event = "local_room_list_sent", count = 0 });
            }
        }
        else if (Is("packet_req_refresh"))
        {
            LobbyWire.Size(p, 1, 5); byte flags = p[0];
            Checkpoint(); Player.State = inv.StateFor(Player.Id); RefreshEconomy();
            // Native 0x58D109 reads: u8 flags, u32 gameMoney, Vector<InvenItem>, Vector<...>.
            Send("packet_res_refresh", Join(Bytes((byte)(flags & 3)), U32(Player.GameMoney), Vector(Player.State.items.Select(inv.InvenItem)), U32(0)));
            log(new { @event = "local_refresh_sent", flags, bp = Player.GameMoney, owned_count = Player.State.items.Count });
        }
        else if (Is("packet_lobby_req_user_list"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            // Native 0x58885D reads: Vector<LobbyUser>, u16, u16.
            if (hub != null && hub.IsLanHost)
            {
                uint channel = hub.GetChannel(Player.Id);
                var users = hub.ChannelUsers(channel);
                Send("packet_lobby_res_user_list", LobbyWire.LobbyUsers(users));
                log(new { @event = "local_user_list_sent", channel, count = users.Length });
            }
            else
            {
                Send("packet_lobby_res_user_list", Join(U32(0), U16(0), U16(0)));
                log(new { @event = "local_user_list_sent", count = 0 });
            }
        }
        else if (Is("packet_req_switch_to_infocenter"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Native 0x492CDF maps service 8 to InfoCenterStage.
            Send("packet_res_switch_to_infocenter", Bytes(0)); Enter(8); active = "infocenter";
            log(new { @event = "local_infocenter_entered", profile_id = Player.Id });
        }
        else if (Is("packet_req_mail_list"))
        {
            _ = Player; var r = new Reader(p); uint gsn = r.UInt(), charId = r.UInt(); byte mailType = r.Byte(); r.Tail();
            // Native 0x588B53 reads: u32 gsn, u32 charId, u8 mailType, Vector<Mail>, u8 status.
            Send("packet_res_mail_list", Join(U32(gsn), U32(charId), Bytes(mailType), U32(0), Bytes(0)));
            log(new { @event = "local_mail_list_sent", mail_type = mailType });
        }
        else if (Is("packet_req_friend_list"))
        {
            _ = Player; var r = new Reader(p); uint gsn = r.UInt(), charId = r.UInt(); r.Tail();
            // Native 0x588ADB reads: u32 gsn, u32 charId, Vector<Friend>, u8 status.
            Send("packet_res_friend_list", Join(U32(gsn), U32(charId), U32(0), Bytes(0)));
            log(new { @event = "local_friend_list_sent" });
        }
        else if (Is("packet_req_clanmatch_open"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Native 0x575BC6 reads a single boolean byte (0 = closed).
            Send("packet_res_clanmatch_open", Bytes(0));
            log(new { @event = "local_clanmatch_open_sent", open = false });
        }
        else return false;
        return true;
    }
}
