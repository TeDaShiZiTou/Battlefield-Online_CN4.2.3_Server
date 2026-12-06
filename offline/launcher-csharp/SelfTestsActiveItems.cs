using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static Dictionary<string, string> ActiveItemTests(string root, string temp, Action<string, Action> test)
    {
        var samples = new Dictionary<string, string>();
        var inv = new Inventory(root, Path.Combine(temp, "active-items.sqlite3"));
        var player = inv.ProfileFor("active-player");
        uint[] codes = [730010, 730020, 730030, 730040, 730050, 730060];
        foreach (uint code in codes) Require(inv.Buy(player.Id, Join(U32(1), U32(code))).Status == 0, "buy active item");
        uint Serial(uint code) => inv.StateFor(player.Id).items.Single(i => i.code == code).serial;
        void Stock(uint serial, uint quantity)
        {
            using var db = new Database(inv.DbPath);
            db.Query("INSERT OR REPLACE INTO local_item_state VALUES(?,?,?,'[]',0)", player.Id, serial, quantity);
        }
        void Equip(uint code)
        {
            var rule = inv.ActiveItemRules[code]; uint[] slots = [0, 0, 0, 0, 0, 0]; slots[rule.Slot] = Serial(code);
            inv.Update(player.Id, "passiveinfo", Inventory.DressWire(new Equipment { slots = slots.ToList() }));
        }
        uint[] wallet = [player.GameMoney, player.Cash, player.Tokens];
        test("Six active rules derive from original scripts, slots, values and mode whitelist", () => {
            Require(inv.ActiveItemRules.Keys.Order().SequenceEqual(codes), "active rule coverage");
            Require(codes.Select(c => inv.ActiveItemRules[c].Value).SequenceEqual(new uint[] {5, 10, 0, 1, 0, 20}), "effect parameters");
            Require(codes.Select(c => inv.ActiveItemRules[c].EngineType).SequenceEqual(new uint[] {1, 1, 2, 2, 3, 5}), "engine slots");
            Require(inv.ActiveItemRules.Values.All(r => r.Modes.Count == 7 && r.Modes.Contains("gpm_cq1") && r.Modes.Contains("gpm_tdm") && !r.Modes.Contains("gpm_nmt")), "unsupported mode enabled");
            Require(inv.ActiveMode(0) == "gpm_cq1" && inv.ActiveMode(3) == "gpm_tdm" && inv.ActiveMode(28) == "gpm_nmt", "native mode IDs");
        });
        test("Unequipped, training, missing-round and non-unit requests never consume inventory", () => {
            uint serial = Serial(730010); Stock(serial, 3);
            foreach (var pair in new[] { (mode:"gpm_cq1", round:"test", quantity:1u), (mode:"gpm_pve_basic", round:"test", quantity:1u), (mode:"gpm_cq1", round:"", quantity:1u), (mode:"gpm_cq1", round:"test", quantity:2u) })
                Require(inv.UseActiveItem(player.Id, Join(U32(serial), U32(pair.quantity)), pair.mode, pair.round, 1).Status != 0, "invalid active use accepted");
            Equip(730010);
            foreach (string? mode in new string?[] { null, "gpm_nmt", "gpm_ttd", "gpm_pve_basic" })
                Require(inv.UseActiveItem(player.Id, Join(U32(serial), U32(1)), mode, "test", 1).Status != 0, "invalid mode accepted");
            Require(inv.StateFor(player.Id).items.Single(i => i.serial == serial).count == 3, "rejection consumed stock");
        });
        test("All active items return native function 3 and persist the correct remaining quantity", () => {
            uint sequence = 10;
            foreach (uint code in codes)
            {
                Equip(code); uint serial = Serial(code); Stock(serial, 3);
                Require(inv.IsActiveUse(player.Id, Join(U32(serial), U32(1), Zero(4))), "active dispatch");
                var result = inv.UseActiveItem(player.Id, Join(U32(serial), U32(1), Zero(4)), "gpm_cq1", "active-round", ++sequence);
                Require(result.Status == 0 && result.Remaining == 2 && result.Slot == inv.ActiveItemRules[code].Slot, "active result");
                Require(BitConverter.ToUInt32(result.Body, 0) == 1 && BitConverter.ToUInt32(result.Body, 5) == 3 && result.Body[4] == 0 && BitConverter.ToUInt32(result.Body, 50) == 2, "active native wire");
                Require(new Inventory(root, inv.DbPath).StateFor(player.Id).items.Single(i => i.serial == serial).count == 2, "active count lost on reload");
                samples["use_active_" + code] = Convert.ToBase64String(result.Body);
            }
        });
        test("Retransmission replays one receipt, conflicting serial is rejected and exhaustion cannot underflow", () => {
            Equip(730010); uint serial = Serial(730010); Stock(serial, 2);
            byte[] body = Join(U32(serial), U32(1));
            var first = inv.UseActiveItem(player.Id, body, "gpm_tdm", "replay", 50);
            var replay = inv.UseActiveItem(player.Id, Join(body, Zero(4)), "gpm_tdm", "replay", 50);
            Require(first.Status == 0 && replay.Replayed && replay.Body.SequenceEqual(first.Body) && replay.Remaining == 1, "not idempotent");
            Require(inv.UseActiveItem(player.Id, Join(U32(Serial(730020)), U32(1)), "gpm_tdm", "replay", 50).Status != 0, "replayed another serial");
            Require(inv.UseActiveItem(player.Id, body, "gpm_tdm", "replay", 51).Remaining == 0, "second use");
            Require(inv.IsActiveUse(player.Id, body), "exhausted serial became coupon");
            var empty = inv.UseActiveItem(player.Id, body, "gpm_tdm", "replay", 52);
            Require(empty.Status != 0 && !empty.State.items.Any(i => i.serial == serial), "exhausted item reused");
            // Depleting an equipped active item must also scrub its serial from state.passive.
            var passiveAfter = new Reader(Platform.FromHex(empty.State.passive));
            passiveAfter.UInt(); passiveAfter.Byte(); uint pCount = passiveAfter.UInt();
            var pSlots = Enumerable.Range(0, checked((int)pCount)).Select(_ => passiveAfter.UInt()).ToArray();
            Require(!pSlots.Contains(serial), "exhausted active item remained in state.passive");
            var lastReplay = new Inventory(root, inv.DbPath).UseActiveItem(player.Id, body, "gpm_tdm", "replay", 51);
            Require(lastReplay.Status == 0 && lastReplay.Replayed && lastReplay.Remaining == 0, "last use cannot replay after reload");
            // Historical saves containing stale depleted serials must be scrubbed on wire and healed on passiveinfo save,
            // while truly foreign/unowned serials remain rejected.
            uint[] staleSlots = [serial, 0, 0, 0, 0, 0];
            byte[] staleWire = Inventory.DressWire(new Equipment { slots = staleSlots.ToList() });
            var staleState = inv.StateFor(player.Id);
            staleState.passive = Platform.ToHex(staleWire).ToLowerInvariant();
            var wireClean = new Reader(Inventory.ClientPassive(staleState));
            wireClean.UInt(); wireClean.Byte(); uint wc = wireClean.UInt();
            Require(wc == 6 && wireClean.UInt() == 0, "ClientPassive failed to scrub depleted serial");
            var healed = inv.Update(player.Id, "passiveinfo", staleWire);
            var healedReader = new Reader(healed.Body);
            healedReader.UInt(); healedReader.Byte(); Require(healedReader.UInt() == 6 && healedReader.UInt() == 0, "Update(passiveinfo) failed to heal depleted serial");
            bool foreignRejected = false;
            try { inv.Update(player.Id, "passiveinfo", Inventory.DressWire(new Equipment { slots = [999999, 0, 0, 0, 0, 0] })); }
            catch (InvalidDataException) { foreignRejected = true; }
            Require(foreignRejected, "foreign serial was accepted in passiveinfo");
        });
        test("Cross-account serials and passive boosts cannot consume an active item", () => {
            var other = inv.ProfileFor("active-other"); uint serial = Serial(730060);
            Require(inv.UseActiveItem(other.Id, Join(U32(serial), U32(1)), "gpm_cq1", "other-round", 1).Status != 0, "cross-account use");
            Require(!inv.IsActiveUse(other.Id, Join(U32(serial), U32(1))), "cross-account dispatch");
            uint boost = inv.Buy(player.Id, Join(U32(1), U32(700140))).State.items.Single(i => i.code == 700140).serial;
            Require(!inv.IsActiveUse(player.Id, Join(U32(boost), U32(1))), "PV6 treated as Alt5");
        });
        test("Lobby routes active use only during an ordinary game and keeps coupons independent", () => {
            uint serial = Serial(730060); Equip(730060); Stock(serial, 3);
            var logs = new List<object>(); var session = new LobbySession(inv, [], _ => { }, logs.Add);
            byte[] Handle(string n, byte[] b, uint seq) => session.Handle(new Packet(Id(n), seq, b));
            Handle("packet_login", Wide(player.Account), 1);
            byte[] use = Join(U32(serial), U32(1));
            Require(Decode(Handle("packet_req_use_invenitem", use, 2)).Payload[4] != 0, "active use from lobby");
            Handle("packet_req_create_room", Join(Wide("active-test"), Bytes(1, 0, 1, 0, 0, 16, 0, 1, 0, 0), Wide(""), U16(100), U16(900), Bytes(1, 1)), 3);
            Handle("packet_gs_req_startgame", [], 4); Handle("packet_gs_res_start_countdown", [], 5);
            var applied = Decode(Handle("packet_req_use_invenitem", use, 6));
            Require(applied.Kind == Id("packet_res_use_invenitem") && applied.Payload[4] == 0 && BitConverter.ToUInt32(applied.Payload, 5) == 3, "not active route");
            Require(Decode(Handle("packet_req_use_invenitem", use, 6)).Payload.SequenceEqual(applied.Payload), "lobby replay consumed twice");
            uint coupon = inv.Buy(player.Id, Join(U32(1), U32(830060))).State.items.Single(i => i.code == 830060).serial;
            var used = Decode(Handle("packet_req_use_invenitem", Join(U32(coupon), U32(1)), 7)).Payload;
            Require(used[4] == 0 && BitConverter.ToUInt32(used, 5) == 5 && BitConverter.ToUInt32(used, used.Length - 4) == 100, "coupon route regressed");
            Handle("packet_req_finish_one_round", Zero(4), 8);
            Require(Decode(Handle("packet_req_use_invenitem", use, 9)).Payload[4] != 0, "use while finishing");
            Require(logs.Any(x => System.Text.Json.JsonSerializer.Serialize(x).Contains("local_active_item_used")), "missing active evidence");
            var balance = inv.Wallet(player.Id); // Compare use-only effects separately from explicit purchases.
            Require(balance.Bp <= wallet[0] && balance.Cp <= wallet[1] && balance.Tokens <= wallet[2], "active use created currency");
        });
        return samples;
    }
}
