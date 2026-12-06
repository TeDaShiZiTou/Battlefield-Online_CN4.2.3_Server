using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed partial class LobbySession
{
    // Verified wire sub-objects disassembled from offline/runtime/BFOClient.exe.
    private static readonly byte[] EmptyClanId = Join(U32(0), Wide(""), Wide(""), Wide("")); // 0x46F956
    private static readonly byte[] EmptyClanSeasonRecord = Zero(74); // 0x4705E5: u32,u32,Zero(16)*3,u16,u32*4
    private static readonly byte[] EmptyRankEntry = Join(U32(0), U32(0), Bytes(0), Wide("")); // 0x49D95F
    private static readonly byte[] EmptyClanInfo = Join( // 0x4A300B
        EmptyClanId, U32(0),
        U32(0), U32(0), Wide(""), Wide(""), Bytes(0), U64(0), Bytes(0, 0, 0), Wide(""), Wide(""), // 0x49DA28
        U32(0), Wide(""), Wide(""), U32(0), Zero(16), // 0x49DB54
        Zero(16), // 0x46F992
        U32(0), U64(0), U32(0), U32(0), U32(0), U16(0), U16(0), U16(0), U16(0), Wide(""), U16(0),
        EmptyRankEntry, EmptyRankEntry, U16(0), U32(0));
    private static readonly byte[] EmptySeasonResult = Join( // 0x4D5E9E
        U32(0), EmptyClanId, EmptyClanId, EmptyRankEntry, EmptyClanId, U16(0), U16(0), U16(0));
    private static readonly byte[] EmptyFriendInfo = Join( // 0x4CB006
        U32(0), U32(0), Bytes(0, 0), U32(0), U32(0), U32(0), U32(0), Wide(""), Wide(""), Wide(""), Wide(""), Bytes(0));
    private static readonly byte[] EmptyFavoriteInfo = Join( // 0x4A450B
        U32(0), U32(0), Wide(""), U16(0), EmptyClanId);
    private static readonly byte[] EmptyClanMember = Join( // 0x4B71D7
        U32(0), U32(0), U32(0), Wide(""), Bytes(0), U64(0), Bytes(0));

    private static byte[] CharProfileSummary(Profile p) => Join( // 0x46F845 -> InfoCenter 0x4DC85C
        Wide(p.Nickname), U32(p.Id), U32(1), U32(p.GameMoney), U32(p.Tokens),
        U32(0), U32(0), U32(p.Title1), U32(p.Title2), U16(p.Attendance), U16(0),
        Wide(""), U32(0), Bytes(0, 0, 0), U16(0), Bytes((byte)(p.AutoRecover ? 1 : 0)));

    private static uint PeekU32(byte[] data, int offset) =>
        data.Length >= offset + 4 ? BitConverter.ToUInt32(data, offset) : 0;

    private bool ModalRequest(Packet request)
    {
        var p = request.Payload;
        bool Is(string name) => request.Kind == Id(name);

        // --- GashaShop (service 6) ---
        if (Is("packet_req_switch_to_gashashop"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            Inventory.SetWallet(Player, inv.Wallet(Player.Id));
            Send("packet_res_pmangcash", Inventory.CashPayload(Player.Cash));
            // Native 0x492CE7 / 0x48BB65 / 0x50FBA8 map service 6 to GashaShopStage.
            Send("packet_res_switch_to_gashashop", Bytes(0)); Enter(6); active = "gashashop";
            log(new { @event = "local_gashashop_entered", profile_id = Player.Id });
        }
        else if (Is("packet_req_gashashop_info"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Reader 0x589075: u32 status, Vector<DeckInfo>, u32 coupons (written to UserInfo+0x100).
            Send("packet_res_gashashop_info", Join(U32(0), U32(0), U32(0)));
            log(new { @event = "local_gashashop_info_sent" });
        }
        else if (Is("packet_req_pick_deck"))
        {
            _ = Player; LobbyWire.Size(p, 8, 12);
            // Reader 0x588A65 / consumer 0x460F70: status 0=ok, non-zero=error (no coupon/item mutation).
            Send("packet_res_pick_deck", Join(U32(1), U32(0), U32(0), U32(0), Wide("")));
            log(new { @event = "local_gashashop_pick_rejected" });
        }

        // --- InfoCenter & Profile ---
        else if (Is("packet_req_change_title"))
        {
            _ = Player; var r = new Reader(p); uint title1 = r.UInt(), title2 = r.UInt(); r.Tail();
            inv.SaveTitles(Player.Id, title1, title2);
            Player.Title1 = title1; Player.Title2 = title2;
            // Reader 0x57896A / consumer 0x4E0CCC: non-zero byte succeeds and updates charinfo_base+0x38/+0x3C.
            Send("packet_res_change_title", Join(Bytes(1), U32(title1), U32(title2)));
            log(new { @event = "local_title_changed", title1, title2 });
        }
        else if (Is("packet_req_char_record"))
        {
            _ = Player; var r = new Reader(p); _ = r.UInt(); _ = r.UInt(); r.Tail();
            Checkpoint(); RefreshEconomy();
            // Reader 0x475BD0: CharProfileSummary (0x46F845), CharRecord (0x476867), ClanId (0x46F956).
            Send("packet_res_char_record", Join(CharProfileSummary(Player), LobbyWire.Record(Player, inv.CharacterRecord(Player.Id)), EmptyClanId));
            log(new { @event = "local_char_record_sent", profile_id = Player.Id });
        }
        else if (Is("packet_req_other_claninfo"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            // Reader 0x586267: u8 status (1=not found), ClanInfo (0x4A300B), ClanSeasonRecord (0x4705E5).
            Send("packet_res_other_claninfo", Join(Bytes(1), EmptyClanInfo, EmptyClanSeasonRecord));
            log(new { @event = "local_other_claninfo_empty" });
        }
        else if (Is("packet_req_season_record"))
        {
            _ = Player; LobbyWire.Size(p, 8, 12);
            // Reader 0x588CF6: u8 status (1=unavailable), Vector, Vector.
            Send("packet_res_season_record", Join(Bytes(1), U32(0), U32(0)));
            log(new { @event = "local_season_record_empty" });
        }
        else if (Is("packet_req_season_result"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            // Reader 0x57CE4E: u8 status (1=unavailable), SeasonResult (0x4D5E9E).
            Send("packet_res_season_result", Join(Bytes(1), EmptySeasonResult));
            log(new { @event = "local_season_result_empty" });
        }
        else if (Is("packet_req_clan_season_record"))
        {
            _ = Player; LobbyWire.Size(p, 8, 12);
            // Reader 0x57CE4E: u8 status (1=unavailable), ClanSeasonRecord (0x4705E5).
            Send("packet_res_clan_season_record", Join(Bytes(1), EmptyClanSeasonRecord));
            log(new { @event = "local_clan_season_record_empty" });
        }
        else if (Is("packet_req_clanmatch_map_records"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            // Reader 0x588CD3: u8 status (1=unavailable), Vector.
            Send("packet_res_clanmatch_map_records", Join(Bytes(1), U32(0)));
            log(new { @event = "local_clanmatch_map_records_empty" });
        }
        else if (Is("packet_req_set_representative_medal"))
        {
            _ = Player; LobbyWire.Size(p, 8, 12);
            log(new { @event = "local_representative_medal_ignored", local_only = true });
        }
        else if (Is("packet_req_read_achievement"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            log(new { @event = "local_achievement_read_ignored", local_only = true });
        }
        else if (Is("packet_req_wait_update_player_repo"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Reader 0x58C9B9: u32 profileId, Vector, Vector, Vector.
            Send("packet_res_update_player_repo", Join(U32(Player.Id), U32(0), U32(0), U32(0)));
            log(new { @event = "local_player_repo_sent" });
        }

        // --- Shop / Redeem / Coupon / Billing / Web / Wealth Card ---
        else if (Is("packet_req_repurchase_item"))
        {
            _ = Player; var r = new Reader(p); uint charId = r.UInt(); _ = r.UInt(); uint code = r.UInt(); r.Tail();
            RefreshEconomy();
            // Reader 0x57D87C: status 0=ok, 1=err. Keep BP/tokens authoritative.
            Send("packet_res_repurchase_item", Join(U32(charId), Bytes(1), U32(Player.GameMoney), U32(Player.Tokens), Zero(61), U32(code)));
            log(new { @event = "local_repurchase_item_rejected", code });
        }
        else if (Is("packet_req_repurchase_cash_item"))
        {
            _ = Player; var r = new Reader(p); uint charId = r.UInt(); _ = r.UInt(); uint code = r.UInt();
            uint len = r.UInt(); if (len > 8192) throw new InvalidDataException("invalid repurchase string");
            r.Take(checked((int)len)); r.Tail();
            RefreshEconomy();
            // Reader 0x57D986: status 0=ok, 1=err. Keep CP/BP authoritative.
            Send("packet_res_repurchase_cash_item", Join(U32(charId), Bytes(1), U32(Player.Cash), U32(Player.GameMoney), U32(code), Wide(""), Zero(61), U32(0)));
            log(new { @event = "local_repurchase_cash_item_rejected", code });
        }
        else if (Is("packet_req_check_redeem"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x588D8F: u32 gsn, u32 charId, u8 status (1=unavailable), u8 flag, Vector.
            Send("packet_res_check_redeem", Join(U32(gsn), U32(charId), Bytes(1, 0), U32(0)));
            log(new { @event = "local_check_redeem_rejected" });
        }
        else if (Is("packet_req_use_redeem"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x588DD6: u32 gsn, u32 charId, u32 unused, u8 status (1=unavailable), Vector, Vector.
            Send("packet_res_use_redeem", Join(U32(gsn), U32(charId), U32(0), Bytes(1), U32(0), U32(0)));
            log(new { @event = "local_use_redeem_rejected" });
        }
        else if (Is("packet_req_discount_coupon"))
        {
            _ = Player; var r = new Reader(p); uint gsn = r.UInt(); _ = r.UInt(); r.Tail();
            // Reader 0x588904: u32 gsn, u8 status (1=unavailable), u32, Vector.
            Send("packet_res_discount_coupon", Join(U32(gsn), Bytes(1), U32(0), U32(0)));
            log(new { @event = "local_discount_coupon_empty" });
        }
        else if (Is("packet_req_cyou_point_to_cp"))
        {
            _ = Player; RefreshEconomy();
            // Reader 0x578B3F: u8 status (1=err), u32, u32 cash, u32.
            Send("packet_res_cyou_point_to_cp", Join(Bytes(1), U32(0), U32(Player.Cash), U32(0)));
            log(new { @event = "local_cyou_point_to_cp_rejected" });
        }
        else if (Is("packet_req_gift_cash_item"))
        {
            _ = Player;
            // Reader 0x485793: u32 status (1=err), u32, u32, u32.
            Send("packet_res_gift_cash_item", Join(U32(1), U32(0), U32(0), U32(0)));
            log(new { @event = "local_gift_cash_item_rejected" });
        }
        else if (Is("packet_req_simple_user_dbinfo_by_nick"))
        {
            _ = Player; var r = new Reader(p); _ = r.Wide(); r.Tail();
            // Reader 0x57CE4E + 0x463A61: u8 status (1=not found), Wide, u32, u32, u8.
            Send("packet_res_simple_user_dbinfo_by_nick", Join(Bytes(1), Wide(""), U32(0), U32(0), Bytes(0)));
            log(new { @event = "local_user_lookup_not_found" });
        }
        else if (Is("packet_req_web_redirect"))
        {
            _ = Player; uint gsn = PeekU32(p, 0);
            // Reader 0x5781BE: u32 gsn, u8 status (1=err), Ansi(""), Ansi(""), Ansi("").
            Send("packet_res_web_redirect", Join(U32(gsn), Bytes(1), U32(0), U32(0), U32(0)));
            log(new { @event = "local_web_redirect_rejected" });
        }
        else if (Is("packet_req_recv_wealth_card_reward"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            // Reader 0x588E28: u8 status (1=err), u32, Vector.
            Send("packet_res_recv_wealth_card_reward", Join(Bytes(1), U32(0), U32(0)));
            log(new { @event = "local_wealth_card_reward_rejected" });
        }

        // --- Mail & Friends ---
        else if (Is("packet_req_send_mail"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x587005: u32 gsn, u32 charId, Vec, Vec, Vec, u8, u8 status (1=err).
            Send("packet_res_send_mail", Join(U32(gsn), U32(charId), U32(0), U32(0), U32(0), Bytes(0, 1)));
            log(new { @event = "local_send_mail_rejected" });
        }
        else if (Is("packet_req_del_mail"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4); byte mailType = p.Length > 8 ? p[8] : (byte)0;
            // Reader 0x587085: u32 gsn, u32 charId, u8 mailType, Vec, u8, u8 status (1=err).
            Send("packet_res_del_mail", Join(U32(gsn), U32(charId), Bytes(mailType), U32(0), Bytes(0, 1)));
            log(new { @event = "local_del_mail_rejected" });
        }
        else if (Is("packet_req_move_mail"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            byte fromType = p.Length > 8 ? p[8] : (byte)0, toType = p.Length > 9 ? p[9] : (byte)0;
            // Reader 0x5870D7: u32 gsn, u32 charId, u8 fromType, u8 toType, Vec, u8 status (1=err).
            Send("packet_res_move_mail", Join(U32(gsn), U32(charId), Bytes(fromType, toType), U32(0), Bytes(1)));
            log(new { @event = "local_move_mail_rejected" });
        }
        else if (Is("packet_req_add_friend"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x5762AE: u32 gsn, u32 charId, FriendInfo (0x4CB006), u8 status (1=err).
            Send("packet_res_add_friend", Join(U32(gsn), U32(charId), EmptyFriendInfo, Bytes(1)));
            log(new { @event = "local_add_friend_rejected" });
        }
        else if (Is("packet_req_add_favorite"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x576800: u32 gsn, u32 charId, FavoriteInfo (0x4A450B), u8 status (1=err).
            Send("packet_res_add_favorite", Join(U32(gsn), U32(charId), EmptyFavoriteInfo, Bytes(1)));
            log(new { @event = "local_add_favorite_rejected" });
        }
        else if (Is("packet_req_del_friend"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x5763B2: u32 gsn, u32 charId, u32, FriendInfo (0x4CB006), u8, u8 status (1=err).
            Send("packet_res_del_friend", Join(U32(gsn), U32(charId), U32(0), EmptyFriendInfo, Bytes(0, 1)));
            log(new { @event = "local_del_friend_rejected" });
        }
        else if (Is("packet_req_del_favorite"))
        {
            _ = Player; var r = new Reader(p); uint gsn = r.UInt(), charId = r.UInt(), target = r.UInt(); r.Tail();
            // Reader 0x577E24: u32 gsn, u32 charId, u32 target, u8 status (1=err).
            Send("packet_res_del_favorite", Join(U32(gsn), U32(charId), U32(target), Bytes(1)));
            log(new { @event = "local_del_favorite_rejected" });
        }
        else if (Is("packet_req_block_friend"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x586FA8: u32 gsn, u32 charId, Vec, Vec, Vec, Vec, u8 status (1=err).
            Send("packet_res_block_friend", Join(U32(gsn), U32(charId), U32(0), U32(0), U32(0), U32(0), Bytes(1)));
            log(new { @event = "local_block_friend_rejected" });
        }
        else if (Is("packet_req_unblock_friend"))
        {
            _ = Player; uint gsn = PeekU32(p, 0), charId = PeekU32(p, 4);
            // Reader 0x576562: u32 gsn, u32 charId, u32, u32, Wide(""), u8, u8 status (1=err).
            Send("packet_res_unblock_friend", Join(U32(gsn), U32(charId), U32(0), U32(0), Wide(""), Bytes(0, 1)));
            log(new { @event = "local_unblock_friend_rejected" });
        }
        else if (Is("packet_req_check_nickname_list"))
        {
            _ = Player; uint gsn = PeekU32(p, 0);
            // Reader 0x587062: u32 gsn, Vec<Wide>.
            Send("packet_res_check_nickname_list", Join(U32(gsn), U32(0)));
            log(new { @event = "local_check_nickname_list_empty" });
        }

        // --- Clan & Login-Wait ---
        else if (Is("packet_req_search_clan_by_name"))
        {
            _ = Player; var r = new Reader(p); uint gsn = r.UInt(); _ = r.UInt(); string name = r.Wide();
            // Reader 0x588C5D: u32 gsn, Wide name, Vec<ClanSearchItem>.
            Send("packet_res_search_clan_by_name", Join(U32(gsn), Wide(name), U32(0)));
            log(new { @event = "local_search_clan_empty" });
        }
        else if (Is("packet_req_create_clan"))
        {
            _ = Player; RefreshEconomy();
            // Reader 0x585F76 / consumer 0x4C1758: status 0=ok, 1=err (skips clan/BP mutation).
            Send("packet_res_create_clan", Join(Bytes(1), U32(Player.Id), U32(1), EmptyClanMember, EmptyClanInfo, U32(Player.GameMoney)));
            log(new { @event = "local_create_clan_rejected" });
        }
        else if (Is("packet_req_quit_clan"))
        {
            _ = Player; var r = new Reader(p); uint gsn = r.UInt(); _ = r.UInt(); uint clanId = r.UInt(); r.Tail();
            // Reader 0x577D90: u8 status (1=err), u32 gsn, u32 clanId, u64.
            Send("packet_res_quit_clan", Join(Bytes(1), U32(gsn), U32(clanId), U64(0)));
            log(new { @event = "local_quit_clan_rejected" });
        }
        else if (Is("packet_req_accept_clan_initiation"))
        {
            _ = Player; LobbyWire.Size(p, 20, 24);
            // Reader 0x577F1C: u8 status (1=err), u32.
            Send("packet_res_accept_clan_initiation", Join(Bytes(1), U32(0)));
            log(new { @event = "local_accept_clan_initiation_rejected" });
        }
        else if (Is("packet_req_reject_clan_initiation"))
        {
            _ = Player;
            // Reader 0x577CD8: u8 status (1=err), u32, u32, Wide, u32, Wide, Wide.
            Send("packet_res_reject_clan_initiation", Join(Bytes(1), U32(0), U32(0), Wide(""), U32(0), Wide(""), Wide("")));
            log(new { @event = "local_reject_clan_initiation_rejected" });
        }
        else if (Is("packet_req_apply_clan_initiation") || Is("packet_req_cancel_clan_initiation"))
        {
            _ = Player; var r = new Reader(p); uint gsn = r.UInt(); _ = r.UInt(); _ = r.UInt(); r.Tail();
            // Reader 0x588BFF: u8 status (1=err), u32 gsn, Vec.
            Send("packet_user_clan_initiation", Join(Bytes(1), U32(gsn), U32(0)));
            log(new { @event = "local_clan_initiation_rejected" });
        }
        else if (Is("packet_req_create_clan_room"))
        {
            _ = Player;
            // Reader 0x575BC6: u8 status (1=err).
            Send("packet_res_create_clan_room", Bytes(1));
            log(new { @event = "local_create_clan_room_rejected" });
        }
        else if (Is("packet_gs_req_register_clanmatch"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Reader 0x577F1C: u8 status (1=err), u32.
            Send("packet_gs_res_register_clanmatch", Join(Bytes(1), U32(0)));
            log(new { @event = "local_register_clanmatch_rejected" });
        }
        else if (Is("packet_gs_req_unregister_clanmatch"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Reader 0x575BC6: u8 status (1=err).
            Send("packet_gs_res_unregister_clanmatch", Bytes(1));
            log(new { @event = "local_unregister_clanmatch_rejected" });
        }
        else if (Is("packet_req_cancel_login_waiting"))
        {
            LobbyWire.Size(p, 0, 4);
            // Reader 0x575BC6: u8 status (0=cancelled).
            Send("packet_res_cancel_login_waiting", Bytes(0));
            log(new { @event = "local_cancel_login_waiting_ack" });
        }

        // --- Gameplay & Lobby Status Housekeeping ---
        else if (Is("packet_gs_req_update_afs_data"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Reader 0x5784D4 -> 0x45C495 (22 bytes) + u8 flag (1 byte) -> consumer 0x4AF53C / 0x45C4F2.
            // enabled=0 clears pending-request latch [esi+0x2C] and disables anti-fatigue popups/penalties.
            Send("packet_gs_update_afs_data", Join(Bytes(0), U32(0), U32(0), U32(0), U32(0x3F800000u), Bytes(0), U32(0xFFFFFFFFu), Bytes(0)));
            log(new { @event = "local_afs_disabled_sent" });
        }
        else if (Is("packet_gs_req_teamkill"))
        {
            _ = Player; LobbyWire.Size(p, 4, 8);
            uint reported = BitConverter.ToUInt32(p, 0);
            // Reader 0x577838 -> consumer 0x47DDB2: mode 1 warns, mode 2 kicks from room, mode 0 is silent.
            Send("packet_gs_res_teamkill", Join(U32(Player.Id), Wide(Player.Nickname), U32(0), U32(0), Bytes(0)));
            log(new { @event = "local_teamkill_acknowledged", reported });
        }
        else if (Is("packet_req_matching_cnt"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Reader 0x57DEF5 -> 0x48ECC0: u32 count followed by count*u32; consumer 0x4867C2 updates Flash count.
            Send("packet_res_matching_cnt", U32(0));
            log(new { @event = "local_matching_cnt_sent", count = 0 });
        }
        else if (Is("packet_req_servercu"))
        {
            _ = Player; LobbyWire.Size(p, 0, 4);
            // Reader 0x47039A (vtable 0x7A11D8): u32 concurrent users.
            Send("packet_res_servercu", U32(1));
            log(new { @event = "local_servercu_sent", count = 1 });
        }
        else if (Is("packet_req_log_event_walkingdead"))
        {
            _ = Player;
            // Telemetry-only packet (serializer 0x57DC79); no response packet exists in BFOClient.exe.
            log(new { @event = "local_walkingdead_event_logged", size = p.Length });
        }
        else return false;
        return true;
    }
}
