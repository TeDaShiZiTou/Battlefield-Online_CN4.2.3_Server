using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    internal static byte[] TrainingRequest(uint profile, byte[]? nativeRecord = null) => Join(Bytes(1, 0), U32(123), U32(profile), U32(1), Bytes(1, 0), nativeRecord ?? Zero(484),
        U32(1), Zero(40), U32(1), Zero(36), Join(Enumerable.Range(0, 11).Select(i => U16(i + 10)).ToArray()),
        U32(2), U16(5), U16(6), U32(1), Bytes(1), U32(2), U32(3), Zero(6), U32(1), U16(9), U16(12), U32(1), Zero(12), U32(1), Zero(8),
        Join(new uint[] { 7, 2345, 2, 3, 4, 56 }.Select(U32).ToArray()));

    private static Dictionary<string, string> ItemsAndRounds(string root, string temp, Action<string, Action> test)
    {
        var samples = new Dictionary<string, string>();
        var inv = new Inventory(root, Path.Combine(temp, "items-rounds.sqlite3"));
        var player = inv.ProfileFor("coupon-test");
        var coupon = inv.Buy(player.Id, Join(U32(1), U32(830060))).State.items.Single(i => i.code == 830060);
        var weapon = inv.Buy(player.Id, Join(U32(1), U32(100730))).State.items.Single(i => i.code == 100730);
        var session = new EnchantSession();
        test("BP-paid weapon modification is free and failed rolls preserve item and wallet", () => {
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_wallet SET game_money=0 WHERE profile_id=?", player.Id);
            string before = JsonSerializer.Serialize(inv.StateFor(player.Id));
            bool rolledBack = false;
            try { inv.Enchant(player.Id, Join(U32(weapon.serial), U32(1)), session, _ => int.MaxValue); }
            catch (InvalidDataException) { rolledBack = true; }
            Require(rolledBack && inv.Wallet(player.Id).Bp == 0 && JsonSerializer.Serialize(inv.StateFor(player.Id)) == before, "failed roll changed wallet or weapon");
            var exact = inv.Enchant(player.Id, Join(U32(weapon.serial), U32(1)), session, n => n - 1);
            Require(exact.Status == 1 && inv.Wallet(player.Id).Bp == 0 && session.Remaining == 0, "free BP modification failed or changed wallet");
        });
        test("Weapon enchant response carries authoritative BP for both BP and coupon payment without dead charinfo", () => {
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_wallet SET game_money=12345 WHERE profile_id=?", player.Id);
            var lobby = new LobbySession(inv, [], _ => { });
            lobby.Handle(new Packet(Id("packet_login"), 1, Wide(player.Account)));
            var bpFrames = Frames(lobby.Handle(new Packet(Id("packet_req_enchant_item"), 2, Join(U32(weapon.serial), U32(1)))));
            Require(bpFrames.Count == 1 && bpFrames[0].Kind == Id("packet_res_enchant_item") && bpFrames[0].Payload[0] == 1, "missing single BP enchant response");
            Require(BitConverter.ToUInt32(bpFrames[0].Payload, bpFrames[0].Payload.Length - 8) == 12345, "BP enchant field +0x68 zeroed client BP");
            var cpnBuy = inv.Buy(player.Id, Join(U32(1), U32(830020)));
            uint cpnSerial = cpnBuy.State.items.Single(i => i.code == 830020).serial;
            lobby.Handle(new Packet(Id("packet_req_use_invenitem"), 3, Join(U32(cpnSerial), U32(1))));
            var cpnFrames = Frames(lobby.Handle(new Packet(Id("packet_req_enchant_item"), 4, Join(U32(weapon.serial), U32(2)))));
            Require(cpnFrames.Count == 1 && cpnFrames[0].Kind == Id("packet_res_enchant_item") && cpnFrames[0].Payload[0] == 1, "missing single coupon enchant response");
            Require(BitConverter.ToUInt32(cpnFrames[0].Payload, cpnFrames[0].Payload.Length - 8) == 12345, "coupon enchant field +0x68 zeroed client BP");
            Require(inv.Wallet(player.Id).Bp == 12345, "free modification changed stored BP");
        });
        test("100-attempt coupon activates and consumes its inventory serial", () => {
            Require(inv.EnchantableCount == 107 && inv.CouponCount == 5, "incomplete shipped policy");
            var used = inv.UseCoupon(player.Id, Join(U32(coupon.serial), U32(1), Zero(4)), session);
            Require(used.Status == 0 && session.Remaining == 100 && !used.State.items.Any(i => i.code == 830060), "coupon not activated");
            samples["use_coupon"] = Convert.ToBase64String(used.Body);
            Require(inv.UseCoupon(player.Id, Join(U32(coupon.serial), U32(1)), session).Status != 0 && session.Remaining == 100, "coupon reused");
        });
        test("Coupon mode 2 saves six shipped cards and decrements exactly once", () => {
            var enchanted = inv.Enchant(player.Id, Join(U32(weapon.serial), U32(2)), session, n => n - 1);
            Require(enchanted.Status == 1 && session.Remaining == 99, "enchant status or count");
            var item = enchanted.State.items.Single(i => i.serial == weapon.serial);
            Require(item.enchant.Length == 6 && item.grade == 5, "native QBB-95 cards/grade");
            Require(item.enchant.SequenceEqual(new uint[] {21132015,21132026,21132036,21132045,21132055,21132067}), "nonshipped cards");
            samples["enchant"] = Convert.ToBase64String(enchanted.Body);
            samples["enchanted_item"] = Convert.ToBase64String(inv.InvenItem(item));
            var reloaded = new Inventory(root, inv.DbPath).ProfileFor("coupon-test").State.items.Single(i => i.serial == weapon.serial);
            Require(JsonSerializer.Serialize(item) == JsonSerializer.Serialize(reloaded), "enchant lost on restart");
        });
        test("Invalid item/mode/quantity/account never consumes attempts", () => {
            foreach (uint mode in new uint[] {0, 3, uint.MaxValue}) Require(inv.Enchant(player.Id, Join(U32(weapon.serial), U32(mode)), session).Status != 1, "invalid payment accepted");
            Require(inv.Enchant(player.Id, Join(U32(999999), U32(2)), session).Status != 1, "unowned weapon accepted");
            var other = inv.ProfileFor("coupon-other");
            Require(inv.Enchant(other.Id, Join(U32(weapon.serial), U32(2)), session).Status != 1, "cross-account weapon");
            Require(inv.UseCoupon(player.Id, Join(U32(coupon.serial), U32(100)), session).Status != 0 && session.Remaining == 99, "invalid use modified session");
            Require(!other.State.items.Any(i => i.enchant.Length != 0), "cross-account enchant data");
        });
        test("All 100 coupon attempts exhaust without an extra free enchant", () => {
            for (int n = 99; n > 0; n--) Require(inv.Enchant(player.Id, Join(U32(weapon.serial), U32(2)), session, x => x - 1).Status == 1 && session.Remaining == n - 1, "deduction");
            Require(inv.Enchant(player.Id, Join(U32(weapon.serial), U32(2)), session).Status != 1 && session.Remaining == 0, "overspend");
            Require(new EnchantSession().Remaining == 0, "reconnect retains free session");
        });
        test("Five shipped coupon denominations can be repurchased after consumption", () => {
            foreach (var pair in new[] {(830020u,1u),(830030u,5u),(830040u,10u),(830050u,50u),(830060u,100u)})
            {
                var buy = inv.Buy(player.Id, Join(U32(1), U32(pair.Item1)));
                Require(buy.Status == 0, "consumable rebuy"); uint serial = buy.State.items.Single(i => i.code == pair.Item1).serial;
                var s = new EnchantSession(); Require(inv.UseCoupon(player.Id, Join(U32(serial), U32(1)), s).Status == 0 && s.Remaining == pair.Item2, "denomination");
            }
            Require(Inventory.MatchesEvaluation("eval>0 && eval<11.6", 8) && !Inventory.MatchesEvaluation("eval>0 && eval<11.6", 12), "validity range");
        });
        test("Consumed coupon cannot activate twice and closing clears session", () => {
            var buy = inv.Buy(player.Id, Join(U32(1), U32(830060))); uint serial = buy.State.items.Single(i => i.code == 830060).serial;
            var lobby = new LobbySession(inv, [], _ => { });
            lobby.Handle(new Packet(Id("packet_login"), 1, Wide("coupon-test")));
            var use = new Packet(Id("packet_req_use_invenitem"), 2, Join(U32(serial), U32(1)));
            byte[] first = Decode(lobby.Handle(use)).Payload;
            byte[] retry = Decode(lobby.Handle(use)).Payload;
            Require(first[4] == 0 && retry[4] != 0 && BitConverter.ToUInt32(retry,retry.Length-4) == 100, "coupon retry charged again");
            var enchant = new Packet(Id("packet_req_enchant_item"), 3, Join(U32(weapon.serial), U32(2)));
            byte[] result = Decode(lobby.Handle(enchant)).Payload;
            byte[] next = Decode(lobby.Handle(enchant)).Payload;
            Require(BitConverter.ToUInt32(result,result.Length-4) == 99 && BitConverter.ToUInt32(next,next.Length-4) == 98, "successive enchant clicks not counted");
            Require(lobby.Handle(new Packet(Id("packet_req_remove_free_enchant_session"), 4, Zero(4))).Length == 0, "unexpected close response");
            Require(Decode(lobby.Handle(new Packet(Id("packet_req_enchant_item"), 5, enchant.Payload))).Payload[0] != 1, "closed session spend");
        });
        test("Training EOR parser preserves actual counters and complete PVE addon", () => {
            byte[] body = TrainingRequest(player.Id); var result = TrainingResult.Parse(Join(body, Zero(4)), player.Id);
            Require(result.Duration == 123 && result.Counters.SequenceEqual(Enumerable.Range(10, 11).Select(i => (ushort)i)) && BitConverter.ToUInt32(result.Addon, 4) == 2345, "lost actual stats");
            samples["pve_request"] = Convert.ToBase64String(body);
            samples["pve_result"] = Convert.ToBase64String(result.Payload(player));
            foreach (byte[] bad in new[] { Zero(5), body.Take(body.Length - 1).ToArray(), Join(body, Zero(5)) })
            { bool rejected = false; try { TrainingResult.Parse(bad, player.Id); } catch (InvalidDataException) { rejected = true; } Require(rejected, "bad EOR accepted"); }
            bool mismatch = false; try { TrainingResult.Parse(body, player.Id + 1); } catch (InvalidDataException) { mismatch = true; } Require(mismatch, "other account result");
        });
        test("All 11 training rounds ACK, settle, return, and start a second round", () => {
            var keys = TrainingKeys();
            foreach (var k in keys)
            {
                var lobby = new LobbySession(inv, [], _ => { }); uint sequence = 0;
                byte[] Handle(string n, byte[] b) => lobby.Handle(new Packet(Id(n), ++sequence, b));
                Handle("packet_login", Wide("coupon-test"));
                Handle("packet_req_create_room", Join(Wide("训练所"), Bytes((byte)k[1], (byte)k[2], 0, (byte)k[0], (byte)k[3], 1, 0, 1, 0, 0), Wide(""), U16(0), U16(3600), Bytes(1, 1)));
                for (int round = 0; round < 2; round++)
                {
                    Handle("packet_gs_req_startgame", []); Handle("packet_gs_res_start_countdown", []);
                    var ack = Decode(Handle("packet_req_finish_one_round", Zero(4)));
                    Require(ack.Kind == Id("packet_res_finish_one_round") && ack.Payload.Length == 0, "finish ack layout");
                    byte[] request = TrainingRequest(player.Id);
                    var result = Decode(Handle("packet_req_pve_end_of_round", request));
                    Require(result.Kind == Id("packet_pve_eor_data"), "missing native combined result");
                    Require(result.Payload.SequenceEqual(Decode(Handle("packet_req_pve_end_of_round", request)).Payload), "result replay differs");
                    var returned = Frames(Handle("packet_req_wait_stage", Zero(9)));
                    Require(returned[0].Kind == Id("packet_res_wait_stage") && returned.Any(p => p.Kind == Id("packet_res_update_myinfo")), "cannot return after EOR");
                }
            }
            using var db = new Database(inv.DbPath);
            Require(db.Query("SELECT COUNT(*) FROM local_training_results")[0][0] == "22", "duplicate/lost training receipt");
        });
        return samples;
    }
}
