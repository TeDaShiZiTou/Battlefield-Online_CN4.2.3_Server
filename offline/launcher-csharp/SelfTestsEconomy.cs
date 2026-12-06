using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static List<Packet> Frames(byte[] data)
    {
        var list = new List<Packet>(); int at = 0;
        while (at < data.Length) { int n = checked(20 + (int)BitConverter.ToUInt32(data, at)); list.Add(Decode(Platform.Slice(data, at, n))); at += n; }
        return list;
    }
    private static Dictionary<string, string> EconomyAndServices(string root, string temp, Action<string, Action> test)
    {
        var samples = new Dictionary<string, string>();
        var store = new Inventory(root, Path.Combine(temp, "economy.sqlite3"));
        var p = store.ProfileFor("attendance");
        string A = new('a', 32), B = new('b', 32), C = new('c', 32);
        test("Payroll policy matches shipped work constants and native base salary", () => {
            var rules = store.TableAt(0x60443, "server_constants").ToDictionary(r => r["id"], r => r["val"]);
            Require(rules["work_value"] == "5.5" && int.Parse(rules["work_salary"]) == Inventory.PayrollThreshold && int.Parse(rules["work_salary_amount"]) == Inventory.PayrollAmount && int.Parse(rules["work_max_value"]) * 2 == Inventory.MaxRoundHalfPoints, "payroll policy drift");
            Require(p.Attendance == 0 && p.Condition == 12000 && !p.AutoRecover && store.Economy(p.Id).Paid == 0, "fresh economy");
        });
        test("Fractional attendance survives checkpoints, payouts, replay and restart", () => {
            Require(store.AccruePlaytime(p.Id, A, 1).Attendance == 5, "half point lost");
            Require(store.AccruePlaytime(p.Id, A, 2).Attendance == 11, "increment rounded separately");
            Require(store.AccruePlaytime(p.Id, A, 1818).Attendance == 9999, "early payout");
            var paid = store.AccruePlaytime(p.Id, A, 1819);
            Require(paid.Money == 124514 && paid.Paid == 10000 && paid.Attendance == 4 && paid.TotalHalfPoints == 20009, "salary not credited");
            Require(store.AccruePlaytime(p.Id, A, 1819) == paid && store.AccruePlaytime(p.Id, A, 100) == paid, "replayed interval paid");
            Require(new Inventory(root, store.DbPath).Economy(p.Id) == paid, "restart lost progress");
        });
        test("Per-round cap, repeated settlement and per-player isolation", () => {
            var q = store.ProfileFor("cap");
            var state = store.AccruePlaytime(q.Id, A, ulong.MaxValue);
            Require(state.TotalHalfPoints == 24000 && state.Attendance == 2000 && state.Money == 124514, "round cap");
            Require(store.AccruePlaytime(q.Id, A, ulong.MaxValue) == state, "cap replay");
            state = store.AccruePlaytime(q.Id, B, ulong.MaxValue);
            Require(state.TotalHalfPoints == 48000 && state.Attendance == 4000 && state.Paid == 20000, "cross-round accumulation");
            Require(store.ProfileFor("attendance").GameMoney == 124514, "cross-player wallet");
            bool bad = false; try { store.AccruePlaytime(q.Id, "bad", 1819); } catch (InvalidDataException) { bad = true; }
            Require(bad && store.Economy(q.Id) == state, "invalid round mutated state");
        });
        test("Wallet overflow defers salary without wrapping or losing earned BP", () => {
            var q = store.ProfileFor("full-wallet");
            using (var db = new Database(store.DbPath)) db.Query("UPDATE local_wallet SET game_money=? WHERE profile_id=?", uint.MaxValue - 5, q.Id);
            var e = store.AccruePlaytime(q.Id, A, 1819);
            Require(e.Money == uint.MaxValue && e.Paid == 5 && e.Owed == 9995, "wallet overflow");
            using (var db = new Database(store.DbPath)) db.Query("UPDATE local_wallet SET game_money=0 WHERE profile_id=?", q.Id);
            e = store.AccruePlaytime(q.Id, A, 1819);
            Require(e.Money == 9995 && e.Owed == 0 && e.Paid == 10000 && store.AccruePlaytime(q.Id, A, 1819) == e, "deferred credit duplication");
        });
        test("Simultaneous settlement of the same round is transactional", () => {
            var q = store.ProfileFor("concurrent");
            Task.WaitAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => new Inventory(root, store.DbPath).AccruePlaytime(q.Id, C, 1819))).ToArray());
            var e = store.Economy(q.Id); Require(e.Money == 124514 && e.Paid == 10000 && e.TotalHalfPoints == 20009, "concurrent duplicate payment");
        });
        test("Condition debit, recovery, auto setting and insufficient funds persist", () => {
            var q = store.ProfileFor("recover");
            store.AccruePlaytime(q.Id, A, 60); var e = store.SetAutoRecover(q.Id, true);
            Require(e.Condition == 11940 && e.AutoRecover, "condition not accumulated");
            var recovered = store.Recover(q.Id);
            Require(recovered.Status == 0 && recovered.State.Condition == 12000 && recovered.State.Money == 114454 && store.Recover(q.Id).State == recovered.State, "recovery double debit");
            store.AccruePlaytime(q.Id, B, 120);
            using (var db = new Database(store.DbPath)) db.Query("UPDATE local_wallet SET game_money=1 WHERE profile_id=?", q.Id);
            var before = store.Economy(q.Id); recovered = store.Recover(q.Id);
            Require(recovered.Status == 2 && recovered.State == before && store.ProfileFor("recover").AutoRecover, "insufficient funds recovery");
        });
        ulong now = 1000; var logs = new List<object>(); var bots = new List<string>();
        var handoffs = new Dictionary<uint, (long, uint)>();
        var lobby = new LobbySession(store, handoffs, bots.Add, logs.Add, () => now);
        byte[] Handle(string n, byte[] b) => lobby.Handle(new Packet(Id(n), 1, b));
        byte[] Create() => Join(Wide("流程测试"), Bytes(2, 1, 1, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0));
        void Start() { Handle("packet_req_create_room", Create()); Handle("packet_gs_req_startgame", []); Handle("packet_gs_res_start_countdown", []); }
        void Reject(Action action) { bool bad = false; try { action(); } catch (InvalidDataException) { bad = true; } Require(bad, "malformed request accepted"); }
        test("Attendance starts at load completion, excludes menu time and duplicate load", () => {
            Handle("packet_login", Wide("live-clock")); now += 20000; lobby.Pulse();
            Require(store.ProfileFor("live-clock").Attendance == 0, "idle attendance"); Start();
            now += 20000; lobby.Pulse(); Require(store.ProfileFor("live-clock").Attendance == 0, "loading attendance");
            Require(Handle("packet_req_user_loadcomplete", Zero(4)).Length == 0, "invented load ACK");
            now += 1818; lobby.Pulse();
            Require(store.ProfileFor("live-clock").Attendance == 9999, "play timer");
            Handle("packet_req_user_loadcomplete", []); now++; lobby.Pulse();
            var frames = Frames(Handle("packet_req_charinfo", []));
            Require(store.ProfileFor("live-clock").GameMoney == 129514 && store.Progression(store.ProfileFor("live-clock").Id).Paid == 5000, "service salary plus separately receipted level2 bonus");
            samples["attendance_character"] = Convert.ToBase64String(frames.Single(f => f.Kind == Id("packet_res_charinfo")).Payload);
            now -= 100; lobby.Pulse(); now += 100;
            Require(store.ProfileFor("live-clock").GameMoney == 129514, "clock rollback salary");
        });
        test("Finish publishes real attendance, condition and wallet without double paying", () => {
            var frames = Frames(Handle("packet_req_finish_one_round", []));
            Require(frames[0].Kind == Id("packet_res_finish_one_round") && frames[0].Payload.Length == 0, "finish ACK changed");
            Require(frames.Any(f => f.Kind == Id("packet_player_condition")), "condition refresh absent");
            samples["player_condition"] = Convert.ToBase64String(frames.Single(f => f.Kind == Id("packet_player_condition")).Payload);
            now += 5000; lobby.Pulse(); lobby.Close(); lobby.Close();
            var q = store.ProfileFor("live-clock"); Require(q.GameMoney == 129514 && q.Attendance == 4, "finish/close duplicate");
        });
        test("Channel transition uses ModeSelection and clears room and bot state", () => {
            var frames = Frames(Handle("packet_req_switch_to_channel", []));
            Require(frames.Count == 2 && frames[0].Kind == Id("packet_res_switch_to_channel") && frames[0].Payload.SequenceEqual(Bytes(0)), "channel ACK");
            Require(frames[1].Kind == Id("packet_enter_service") && BitConverter.ToUInt32(frames[1].Payload, 4) == 2 && bots.Last().StartsWith("enabled=0"), "wrong channel stage");
            samples["channel_result"] = Convert.ToBase64String(frames[0].Payload);
            Reject(() => Handle("packet_gs_req_server_ready", []));
            Require(Frames(Handle("packet_req_server_list", Zero(4)))[0].Kind == Id("packet_res_server_list"), "channel list blocked");
            Require(Decode(Handle("packet_req_connect_server", U32(3))).Payload.SequenceEqual(Zero(4)), "channel reconnect rejected");
            var newChannel = new LobbySession(store, handoffs, _ => { }, clock: () => now);
            var login = Frames(newChannel.Handle(new Packet(Id("packet_login"), 1, Wide("live-clock"))));
            Require(login.Last().Kind == Id("packet_enter_service") && BitConverter.ToUInt32(login.Last().Payload, 4) == 1 && handoffs.Count == 0, "return-channel-select-login loop");
            newChannel.Close();
        });
        test("Kick candidates contain no fake humans; impossible vote explicitly rejects", () => {
            var candidates = Decode(Handle("packet_gs_req_kick_candidates", []));
            Require(candidates.Kind == Id("packet_gs_set_kick_candidates") && candidates.Payload.SequenceEqual(Zero(8)), "fake candidates");
            var vote = Decode(Handle("packet_gs_req_kick_vote", Join(U16(1), Bytes(1))));
            Require(vote.Kind == Id("packet_gs_res_kick_vote") && vote.Payload.SequenceEqual(Join(U16(1), Bytes(1))), "phantom kick vote started");
            samples["kick_candidates"] = Convert.ToBase64String(candidates.Payload); samples["kick_vote"] = Convert.ToBase64String(vote.Payload);
            Reject(() => Handle("packet_gs_req_kick_vote", Join(U16(1), Bytes(2))));
        });
        test("Recovery requests use actual wallet and original native wire layouts", () => {
            Require(Handle("packet_req_auto_recover_condition", Bytes(1)).Length == 0, "auto setting invented ACK");
            var check = Decode(Handle("packet_req_check_recover_condition", []));
            Require(check.Payload.Length == 9 && BitConverter.ToUInt32(check.Payload, 1) == 1819 && BitConverter.ToUInt32(check.Payload, 5) == 12000, "recovery quote");
            samples["recover_check"] = Convert.ToBase64String(check.Payload);
            var restored = Decode(Handle("packet_req_recover_condition", []));
            Require(restored.Payload.SequenceEqual(Join(Bytes(0), U16(12000), Bytes(0), U32(127695))), "real recovery debit");
            samples["recover_result"] = Convert.ToBase64String(restored.Payload);
            samples["condition_record"] = Convert.ToBase64String(LobbyWire.Record(store.ProfileFor("live-clock")));
            samples["auto_character"] = Convert.ToBase64String(LobbyWire.Character(store.ProfileFor("live-clock"), store));
            Require(Decode(Handle("packet_req_recover_condition", [])).Payload.SequenceEqual(restored.Payload), "recovery retry");
            Reject(() => Handle("packet_req_auto_recover_condition", Bytes(2)));
        });
        test("Automatic recovery applies on next start, with no unsolicited manual dialog", () => {
            Start(); Handle("packet_req_user_loadcomplete", []); now += 60; lobby.Close();
            Handle("packet_req_switch_to_channel", []); var before = store.ProfileFor("live-clock");
            Require(before.Condition == 11940 && before.AutoRecover, "auto setup");
            Start(); var after = store.ProfileFor("live-clock");
            Require(after.Condition == 12000 && after.GameMoney == before.GameMoney - 60, "auto effect absent");
        });
        test("Host metrics and debug are validated local telemetry, not fake backend ACKs", () => {
            int before = logs.Count;
            Require(Handle("packet_update_superpeer_score", Join(U32(2846), U32(2000), U32(1), BitConverter.GetBytes(0.5f))).Length == 0, "host ACK");
            Require(Handle("packet_report_debug_info", U32(300)).Length == 0 && logs.Count >= before + 4, "debug telemetry");
            Reject(() => Handle("packet_update_superpeer_score", Join(Zero(12), BitConverter.GetBytes(float.NaN))));
            Reject(() => Handle("packet_report_debug_info", Zero(3)));
            Reject(() => Handle("packet_req_user_loadcomplete", Zero(5)));
            var unauthenticated = new LobbySession(store, [], _ => { });
            Reject(() => unauthenticated.Handle(new Packet(Id("packet_report_debug_info"), 1, U32(1))));
        });
        test("Disconnect persists last partial interval and reconnect never earns offline pay", () => {
            Handle("packet_req_user_loadcomplete", []); now += 3; lobby.Close();
            var before = store.ProfileFor("live-clock"); now += 99999;
            var reconnect = new LobbySession(store, [], _ => { }, clock: () => now);
            reconnect.Handle(new Packet(Id("packet_login"), 1, Wide("live-clock"))); reconnect.Pulse(); reconnect.Close();
            Require(store.Economy(before.Id).Money == before.GameMoney && store.ProfileFor("live-clock").Attendance == before.Attendance, "offline credit");
        });
        return samples;
    }
}
