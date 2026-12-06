using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static Dictionary<string, string> ProgressionTests(string root, string temp, Action<string, Action> test)
    {
        var samples = new Dictionary<string, string>();
        var inv = new Inventory(root, Path.Combine(temp, "progression.sqlite3"));
        string A = new('a', 32), B = new('b', 32), C = new('c', 32);
        var p = inv.ProfileFor("progress");
        test("Progression preserves original 1..51 and extends exactly to rank55 without placeholder jumps", () => {
            Require(p.Level == 1 && p.Experience == 0, "new player progression");
            Require(inv.LevelAt(999) == 1 && inv.LevelAt(1000) == 2 && inv.LevelAt(2299) == 2 && inv.LevelAt(2300) == 3, "threshold boundaries");
            Require(inv.LevelAt(Inventory.LegacyMaxExperience) == 51 && inv.MaxExperience == 17687680, "legacy boundary / new cap");
            Require(inv.LevelAt(inv.MaxExperience) == 55 && inv.LevelAt(uint.MaxValue) == 55, "sentinel jump");
            uint threshold = Inventory.LegacyMaxExperience;
            for (int i = 0; i < Inventory.HighRankIncrements.Length; i++) {
                threshold += Inventory.HighRankIncrements[i];
                Require(inv.LevelAt(threshold-1) == 51+i && inv.LevelAt(threshold) == 52+i, "high rank boundary");
            }
        });
        test("Legacy progression migrates only policy; XP, rewards, equipment and wallet survive", () => {
            var q = inv.ProfileFor("legacy-rank55");
            inv.AccrueExperience(q.Id, A, 1000);
            string equipment = System.Text.Json.JsonSerializer.Serialize(inv.StateFor(q.Id));
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_progression SET policy=? WHERE profile_id=?", Inventory.LegacyProgressionPolicy, q.Id);
            var restart = new Inventory(root, inv.DbPath).ProfileFor("legacy-rank55");
            Require(restart.Experience == 1000 && restart.Level == 2 && restart.GameMoney == 119514, "legacy progress reset");
            Require(System.Text.Json.JsonSerializer.Serialize(restart.State) == equipment && inv.Progression(q.Id).Paid == 5000, "equipment or receipts changed");
            using var check = new Database(inv.DbPath);
            Require(check.Query("SELECT policy FROM local_progression WHERE profile_id=?", q.Id).Single()[0] == Inventory.ProgressionPolicy, "migration not committed");
        });
        test("All four high ranks earn, persist and settle once without invented rewards", () => {
            var q = inv.ProfileFor("high-rank55"); uint total = Inventory.LegacyMaxExperience;
            using (var db = new Database(inv.DbPath)) {
                db.Query("UPDATE local_progression SET policy=?,experience=? WHERE profile_id=?", Inventory.LegacyProgressionPolicy, total, q.Id);
            }
            int sequence = 0;
            for (int i = 0; i < Inventory.HighRankIncrements.Length; i++) {
                uint left = Inventory.HighRankIncrements[i];
                while (left > 0) {
                    uint seconds = Math.Min(left, Inventory.MaxRoundExperience); string round = (++sequence).ToString("x32");
                    var state = inv.AccrueExperience(q.Id, round, seconds); total += seconds; left -= seconds;
                    Require(state.Experience == total && inv.AccrueExperience(q.Id, round, seconds) == state, "duplicate/lost high rank XP");
                }
                Require(new Inventory(root, inv.DbPath).ProfileFor("high-rank55").Level == 52+i, "high rank lost on restart");
            }
            Require(inv.Progression(q.Id).Paid == 0 && inv.Progression(q.Id).Money == 114514, "invented high-rank reward");
            samples["rank55_record"] = Convert.ToBase64String(LobbyWire.Record(inv.ProfileFor("high-rank55")));
        });
        test("XP checkpoints preserve partial intervals, grant at boundary and persist on restart", () => {
            Require(inv.AccrueExperience(p.Id, A, 999).Experience == 999 && inv.Progression(p.Id).Level == 1, "early upgrade");
            var e = inv.AccrueExperience(p.Id, A, 1000);
            Require(e.Experience == 1000 && e.Level == 2 && e.Money == 119514 && e.Paid == 5000, "level2 real credit");
            Require(inv.AccrueExperience(p.Id, A, 1000) == e && inv.AccrueExperience(p.Id, A, 0) == e, "replayed XP/reward");
            Require(new Inventory(root, inv.DbPath).ProfileFor("progress").Experience == 1000, "restart XP loss");
        });
        test("One round crosses multiple levels, retains unresolved original item IDs and leaves equipment alone", () => {
            var q = inv.ProfileFor("multiple"); string equipment = System.Text.Json.JsonSerializer.Serialize(q.State);
            var e = inv.AccrueExperience(q.Id, A, 10800);
            Require(e.Experience == 10800 && e.Level == 6 && e.Money == 134514 && e.Paid == 20000, "multi-level cash");
            using var db = new Database(inv.DbPath);
            Require(db.Query("SELECT COUNT(*) FROM local_progression_rewards WHERE profile_id=?", q.Id)[0][0] == "5", "lost milestone receipts");
            Require(db.Query("SELECT original_item_ids,items_pending FROM local_progression_rewards WHERE profile_id=? AND reward_key='level:2'", q.Id).Single().SequenceEqual(new[] { "[101512]", "1" }), "guessed/lost original item reward");
            Require(System.Text.Json.JsonSerializer.Serialize(inv.StateFor(q.Id)) == equipment, "level reward replaced equipment");
            Require(inv.AccrueExperience(q.Id, A, ulong.MaxValue) == e, "round EXP cap");
        });
        test("Step rewards accumulate across rounds exactly once and remain separate from payroll", () => {
            var q = inv.ProfileFor("steps");
            inv.AccrueExperience(q.Id, A, 10800); inv.AccrueExperience(q.Id, B, 10800);
            var e = inv.AccrueExperience(q.Id, C, 1812);
            Require(e.Experience == 23412 && e.Level == 9 && e.Paid == 40000 && e.Money == 154514, "step threshold credit");
            Require(inv.AccrueExperience(q.Id, C, 1812) == e && inv.Economy(q.Id).Paid == 0, "step duplicated/monthly salary conflated");
        });
        test("Simultaneous XP settlement cannot duplicate levels or wallet rewards", () => {
            var q = inv.ProfileFor("parallel-xp");
            Task.WaitAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => new Inventory(root, inv.DbPath).AccrueExperience(q.Id, A, 2300))).ToArray());
            var e = inv.Progression(q.Id); Require(e.Experience == 2300 && e.Level == 3 && e.Money == 124514 && e.Paid == 10000, "concurrent XP/reward");
        });
        test("XP award failure rolls back experience, round receipt, reward ledger and wallet together", () => {
            var q = inv.ProfileFor("rollback-xp");
            using (var db = new Database(inv.DbPath)) db.Query($"CREATE TRIGGER fail_xp_reward BEFORE INSERT ON local_progression_rewards WHEN NEW.profile_id={q.Id} AND NEW.reward_key='level:3' BEGIN SELECT RAISE(ABORT,'injected test failure'); END");
            bool failed = false; try { inv.AccrueExperience(q.Id, A, 2300); } catch (IOException) { failed = true; }
            Require(failed && inv.Progression(q.Id).Experience == 0 && inv.Progression(q.Id).Money == 114514, "partial transaction committed");
            using (var db = new Database(inv.DbPath))
            {
                Require(db.Query("SELECT COUNT(*) FROM local_progression_rounds WHERE profile_id=?", q.Id)[0][0] == "0", "round receipt survived failure");
                Require(db.Query("SELECT COUNT(*) FROM local_progression_rewards WHERE profile_id=?", q.Id)[0][0] == "0", "partial reward survived failure");
                db.Query("DROP TRIGGER fail_xp_reward");
            }
            Require(inv.AccrueExperience(q.Id, A, 2300).Paid == 10000, "retry lost reward");
        });
        test("Overflow defers BP without losing XP or paying the same reward twice", () => {
            var q = inv.ProfileFor("overflow-xp");
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_wallet SET game_money=? WHERE profile_id=?", uint.MaxValue - 5, q.Id);
            var e = inv.AccrueExperience(q.Id, A, 1000);
            Require(e.Experience == 1000 && e.Paid == 5 && e.Owed == 4995 && e.Money == uint.MaxValue, "overflow wrapped/discarded");
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_wallet SET game_money=0 WHERE profile_id=?", q.Id);
            e = inv.AccrueExperience(q.Id, A, 1000);
            Require(e.Paid == 5000 && e.Owed == 0 && e.Money == 4995 && inv.AccrueExperience(q.Id, A, 1000) == e, "deferred reward retry duplicated");
        });
        test("Verified level cap saturates, rejects invalid identity and isolates accounts", () => {
            var q = inv.ProfileFor("cap-xp");
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_progression SET experience=? WHERE profile_id=?", inv.MaxExperience - 1, q.Id);
            var e = inv.AccrueExperience(q.Id, A, ulong.MaxValue);
            Require(e.Experience == inv.MaxExperience && e.Level == 55 && inv.AccrueExperience(q.Id, B, 10800).Experience == e.Experience, "cap crossed");
            bool failed = false; try { inv.AccrueExperience(q.Id, "bad-round", 1); } catch (InvalidDataException) { failed = true; }
            Require(failed && inv.ProfileFor("progress").Experience == 1000, "invalid/cross-account mutation");
        });
        test("Unknown saved progression policy fails closed instead of silently resetting XP", () => {
            var q = inv.ProfileFor("future-policy");
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_progression SET policy='future' WHERE profile_id=?", q.Id);
            bool failed = false; try { inv.ProfileFor("future-policy"); } catch (InvalidDataException) { failed = true; }
            Require(failed, "unrecognized policy overwritten");
        });
        test("Loaded gameplay XP works in training and self-created rooms; loading/menu/disconnect time never earns", () => {
            for (byte mode = 0; mode < 2; mode++)
            {
                string account = "flow-xp-" + mode; var q = inv.ProfileFor(account);
                ulong now = 100;
                var lobby = new LobbySession(inv, [], _ => { }, clock: () => now);
                byte[] Handle(string name, byte[] body) => lobby.Handle(new Packet(Id(name), 1, body));
                Handle("packet_login", Wide(account)); now += 50000; lobby.Pulse();
                Require(inv.Progression(q.Id).Experience == 0, "menu XP");
                Handle("packet_req_create_room", Join(Wide("成长测试"), Bytes(2, 1, mode, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0)));
                Handle("packet_gs_req_startgame", []); Handle("packet_gs_res_start_countdown", []);
                now += 50000; lobby.Pulse(); Require(inv.Progression(q.Id).Experience == 0, "loading XP");
                Handle("packet_req_user_loadcomplete", []); now += 999; lobby.Pulse();
                Require(inv.Progression(q.Id).Experience == 999 && inv.Progression(q.Id).Level == 1, "loaded interval");
                Handle("packet_req_user_loadcomplete", []); now++;
                var frames = Frames(Handle("packet_req_finish_one_round", []));
                Require(inv.Progression(q.Id).Experience == 1000 && inv.Progression(q.Id).Level == 2, "round boundary");
                var record = frames.Single(f => f.Kind == Id("packet_res_charrecord")).Payload;
                Require(record.Length == 624 && BitConverter.ToUInt32(record, 4) == 2 && BitConverter.ToUInt32(record, 8) == 1000, "native update payload");
                if (mode == 0)
                {
                    byte[] request = TrainingRequest(q.Id); request[14] = 2; request[15] = 6;
                    Array.Copy(U32(uint.MaxValue), 0, request, 2, 4); // duration is NOT earned EXP
                    byte[] result = Frames(Handle("packet_req_pve_end_of_round", request))[0].Payload;
                    Require(result.SequenceEqual(Frames(Handle("packet_req_pve_end_of_round", request))[0].Payload), "settlement replay changed");
                    samples["progression_pve"] = Convert.ToBase64String(result);
                    samples["progression_record"] = Convert.ToBase64String(record);
                }
                now += 50000; lobby.Pulse(); lobby.Close(); lobby.Close();
                var restart = new Inventory(root, inv.DbPath).ProfileFor(account);
                Require(restart.Experience == 1000 && restart.Level == 2, "finish/offline/restart XP");
                samples["progression_login"] = Convert.ToBase64String(LobbyWire.Login(restart, inv, 1792331000));
            }
        });
        test("Disconnect checkpoints the last few seconds without inventing a result or replaying on reconnect", () => {
            ulong now = 0; var q = inv.ProfileFor("partial-xp"); var lobby = new LobbySession(inv, [], _ => { }, clock: () => now);
            void Handle(string name, byte[] body) => lobby.Handle(new Packet(Id(name), 1, body));
            Handle("packet_login", Wide(q.Account));
            Handle("packet_req_create_room", Join(Wide("断线测试"), Bytes(2, 1, 1, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0)));
            Handle("packet_gs_req_startgame", []); Handle("packet_gs_res_start_countdown", []); Handle("packet_req_user_loadcomplete", []);
            now = 3; lobby.Close(); Require(inv.Progression(q.Id).Experience == 3, "last interval lost");
            now = 99999; lobby.Close(); Require(inv.ProfileFor(q.Account).Experience == 3, "closed session kept earning");
        });
        return samples;
    }
}
