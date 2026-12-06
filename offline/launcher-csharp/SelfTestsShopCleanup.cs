using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static HashSet<uint> ShopInventoryCodes(byte[] payload)
    {
        var r = new Reader(payload); uint count = r.UInt();
        if (count > 4096) throw new InvalidDataException("unexpected inventory vector size");
        var codes = new HashSet<uint>();
        for (uint i = 0; i < count; i++)
        {
            r.UInt(); r.UInt(); r.UInt(); codes.Add(r.UInt()); r.Take(1); r.Take(24); r.UInt(); r.Take(2); r.Take(8); r.Take(1);
            uint enchant = r.UInt(); if (enchant > 32) throw new InvalidDataException("unexpected enchant vector size");
            r.Take(checked((int)enchant * 4)); r.Take(1);
        }
        if (r.Remaining != 0) throw new InvalidDataException("inventory vector has trailing data");
        return codes;
    }
    internal static object ShopAudit(string root)
    {
        var inv = new Inventory(root);
        var source = inv.TableAt(0x5668E, "item_info");
        return new {
            success = true, original_rows = source.Count, definitions = inv.Catalogue.Count,
            listed = inv.ShopProducts.Count(),
            currencies = inv.ShopProducts.GroupBy(r => inv.Offer(r).SaleType == 2 ? "CP" : inv.Offer(r).Tokens > 0 ? "TOKENS" : "BP").ToDictionary(g => g.Key, g => g.Count()),
            excluded = inv.Catalogue.Values.Where(r => !Inventory.IsShopListed(r)).Select(r => new { code = r.Code, name = r["name"], reason = Inventory.ShopExclusion(r) }).ToArray(),
            missing_definitions = source.Where(r => !inv.Catalogue.ContainsKey(uint.Parse(r["item_code"]))).Select(r => new { code = r["item_code"], name = r["name"] }).ToArray(),
            stinger = inv.ShopProducts.Where(r => r["backend_id"] == "sam_fim_92").Select(r => new { code = r.Code, name = r["name"] }).ToArray(),
            weapon_rows = inv.Catalogue.Values.Where(r => r.Code is 100730 or 100010).Select(r => new { code = r.Code, name = r["name"], backend_id = r["backend_id"], fields = r.Fields }).ToArray(),
            wallet = LocalWalletServer.Address, game_started = false, production_save_modified = false
        };
    }
    private static List<Packet> ShopPackets(byte[] frames)
    {
        var result = new List<Packet>(); int at = 0;
        while (at < frames.Length) { int size = checked((int)BitConverter.ToUInt32(frames, at) + 20); result.Add(Decode(Platform.Slice(frames, at, size))); at += size; }
        return result;
    }
    private static HashSet<uint> ShopCharacterInventoryCodes(Packet packet, Profile profile, Inventory inv)
    {
        Require(packet.Kind == Id("packet_res_update_myinfo"), "expected the common handler's update_myinfo packet, not an unconsumed charinfo vector");
        var r = new Reader(packet.Payload);
        Require(r.Wide() == profile.Nickname, "warehouse character identity (no leading vector count)");
        r.UInt(); Require(r.UInt() == 1, "warehouse character ID must not be the account ID");
        Require(r.UInt() == inv.Wallet(profile.Id).Bp && r.UInt() == inv.Wallet(profile.Id).Tokens, "warehouse refresh wallet");
        r.Take(16); r.UShort(); r.UShort(); r.Wide(); r.UInt(); r.Take(6);
        // The owned-inventory vector is embedded in the character snapshot,
        // followed by dresses, passive slots and kits. Keep that native tail.
        uint count = r.UInt(); Require(count <= 4096, "warehouse item count");
        var codes = new HashSet<uint>();
        for (uint i = 0; i < count; i++)
        {
            r.Take(12); codes.Add(r.UInt()); r.Take(1 + 24 + 4 + 2 + 8 + 1);
            uint enchant = r.UInt(); Require(enchant <= 32, "warehouse enchant vector");
            r.Take(checked((int)enchant * 4) + 1);
        }
        Require(r.Remaining > 12, "warehouse loadout tail missing");
        Require(packet.Payload.SequenceEqual(LobbyWire.MyInfo(inv.ProfileFor(profile.Account), inv)), "warehouse update must contain the complete saved character AND record");
        return codes;
    }
    private static void ShopCleanupTests(string root, string temp, Action<string,Action> test, Dictionary<string, string> samples)
    {
        var inv = new Inventory(root, Path.Combine(temp, "shop-cleanup.sqlite3"));
        test("Original catalogue coverage; EMPTY and currency SKUs are delisted without removing definitions", () => {
            var original = inv.TableAt(0x5668E, "item_info").Select(r => uint.Parse(r["item_code"])).Order().ToArray();
            Require(original.SequenceEqual(inv.Catalogue.Keys.Order()), "missing original definition");
            Require(inv.Catalogue.Count == 625 && inv.ShopProducts.Count() == 613, "listing coverage");
            Require(new uint[] { 200320, 210320 }.All(c => !Inventory.IsShopListed(inv.Catalogue[c])), "EMPTY still listed");
            Require(inv.Catalogue.Values.Count(r => r.Code is >= 950010 and <= 950100) == 10 && !inv.ShopProducts.Any(r => r.Code is >= 950010 and <= 950100), "BP cash products");
            Require(new uint[] { 200330, 210330, 200340, 210340, 500360, 510360, 500380, 500490, 510490 }.All(c => inv.ShopProducts.Any(r => r.Code == c)), "valid gold or Stinger delisted");
        });
        test("Native shop visibility uses sale_status and buy_loc; owned EMPTY items remain readable", () => {
            foreach (var row in inv.Catalogue.Values) {
                var r = new Reader(inv.CatalogueItem(row)); r.UInt(); r.UInt(); r.Wide(); r.Byte(); r.UInt(); r.Take(32); r.Byte(); r.UShort(); r.UShort(); r.Wide();
                r.Byte(); byte status = r.Byte(); r.Byte(); uint price = r.UInt(), tokens = r.UInt(); r.Take(3); r.UInt(); r.Byte(); byte buy = r.Byte(), show = r.Byte();
                bool listed = Inventory.IsShopListed(row);
                Require(status == (listed ? 3 : 0) && buy == (listed ? 1 : 0) && show == buy, "native visibility " + row.Code);
                Require(price == 0 && tokens == 0, "native shop still advertises a cost " + row.Code);
            }
            var p = inv.ProfileFor("shop-legacy-hidden");
            using (var db = new Database(inv.DbPath)) {
                db.Query("INSERT INTO local_inventory VALUES(?,?,?)", p.Id, 800001, 200320);
                db.Query("INSERT INTO local_inventory VALUES(?,?,?)", p.Id, 800002, 950010);
            }
            var saved = new Inventory(root, inv.DbPath).ProfileFor(p.Account);
            Require(saved.State.items.Any(i => i.code == 200320) && saved.State.items.Any(i => i.code == 950010), "legacy inventory removed");
        });
        test("CP purchase sends only the native ACK and commits inventory without changing currency", () => {
            var p = inv.ProfileFor("gold-sidearm-request"); var logs = new List<object>();
            var session = new LobbySession(inv, new(), logs.Add); session.Handle(new(Id("packet_login"), 1, Wide(p.Account)));
            byte[] request = Join(U32(1), U32(200330), U32(0), Zero(4));
            var frames = ShopPackets(session.Handle(Decode(Encode("packet_req_buy_cash_item", request, 37))));
            Require(frames.Count == 1 && frames[0].Kind == Id("packet_res_buy_cash_item"), "CP purchase must not erase the pending Equip dialog with an unsolicited snapshot");
            Require(inv.StateFor(p.Id).items.Any(i => i.code == 200330), "CP purchase absent from committed inventory");
            var r = new Reader(frames[0].Payload);
            Require(r.UInt() == 1 && r.Byte() == 0 && r.UInt() == 191980 && r.UInt() == 200330 && r.UInt() == 0 && r.Wide() == "" && r.UInt() == 1, "native CP response fields");
            Require(r.UInt() != 0 && r.UInt() == 1 && r.UInt() == 0 && r.UInt() == 200330, "missing purchased sidearm");
            Require(inv.Wallet(p.Id) == new WalletBalance(114514, 191980, 1314), "free CP purchase changed wallet");
            var reloaded = new Inventory(root, inv.DbPath);
            Require(reloaded.Wallet(p.Id) == new WalletBalance(114514, 191980, 1314), "free CP purchase wallet changed after reload");
            var duplicate = ShopPackets(session.Handle(new(Id("packet_req_buy_cash_item"), 38, request)));
            Require(duplicate.Count == 1 && duplicate[0].Kind == Id("packet_res_buy_cash_item") && duplicate[0].Payload[4] == 4 && inv.Wallet(p.Id).Cp == 191980, "duplicate free purchase handling");
        });
        test("BP purchase sends only the native ACK and retains the authoritative balance", () => {
            var p = inv.ProfileFor("bp-sidearm-request");
            var session = new LobbySession(inv, new(), _ => { }); session.Handle(new(Id("packet_login"), 1, Wide(p.Account)));
            byte[] request = Join(U32(1), U32(100040));
            uint expectedBp = 114514 - inv.Offer(inv.Catalogue[100040]).Price;
            var frames = ShopPackets(session.Handle(Decode(Encode("packet_req_buy_item", request, 39))));
            Require(frames.Count == 1 && frames[0].Kind == Id("packet_res_buy_item"), "BP purchase must retain its native pending-item activation flow");
            Require(inv.StateFor(p.Id).items.Any(i => i.code == 100040), "BP purchase absent from committed inventory");
            var r = new Reader(frames[0].Payload);
            uint character = r.UInt(); byte status = r.Byte(); uint bp = r.UInt(), tokens = r.UInt(), code = r.UInt();
            Require(character == 1 && status == 0 && bp == expectedBp && tokens == 1314 && code == 100040, $"native BP response fields: character={character}, status={status}, BP={bp}/{expectedBp}, tokens={tokens}, code={code}");
            Require(inv.Wallet(p.Id) == new WalletBalance(expectedBp, 191980, 1314), "free BP purchase changed wallet");
            uint serial = inv.StateFor(p.Id).items.Single(i => i.code == 100040).serial;
            var activation = ShopPackets(session.Handle(new(Id("packet_req_open_gift_item"), 40, Join(U32(serial), Zero(4)))));
            Require(activation.Count == 1 && activation[0].Kind == Id("packet_res_open_gift_item"), "activation should emit only native open_gift_item ACK");
            var ar = new Reader(activation[0].Payload);
            Require(ar.UInt() == p.Id && ar.UInt() == serial && ar.UInt() == 0 && ar.UInt() == expectedBp && ar.Byte() == 0, "open_gift_item DWORD[3] did not carry authoritative BP");
            Require(inv.Wallet(p.Id) == new WalletBalance(expectedBp, 191980, 1314), "activation changed persisted wallet");
            var reloaded = new Inventory(root, inv.DbPath);
            Require(reloaded.Wallet(p.Id) == new WalletBalance(expectedBp, 191980, 1314), "free BP purchase wallet changed after reload");
            var duplicate = ShopPackets(session.Handle(new(Id("packet_req_buy_item"), 41, request)));
            Require(duplicate.Count == 1 && duplicate[0].Kind == Id("packet_res_buy_item") && duplicate[0].Payload[4] == 4 && inv.Wallet(p.Id).Bp == expectedBp, "duplicate BP debit");
        });
        test("Fresh account consecutive BP/equip/CP purchases persist and never zero the BP wallet", () => {
            const string account = "mixed-shop-sequence";
            var session = new LobbySession(inv, new(), _ => { });
            uint sequence = 41;
            var login = ShopPackets(session.Handle(new(Id("packet_login"), sequence++, Wide(account))));
            Require(login.Any(f => f.Kind == Id("packet_login_result")), "fresh account login response");
            var registration = ShopPackets(session.Handle(new(Id("packet_req_register_user"), sequence++, Wide("新号连续购买"))));
            var registrationReply = registration.Single(f => f.Kind == Id("packet_res_register_user"));
            var nr = new Reader(registrationReply.Payload); Require(nr.Wide() == "新号连续购买", "fresh character name");
            uint profileId = nr.UInt(); Require(profileId != 0 && nr.Byte() == 0, "fresh character registration");
            var p = inv.ProfileFor(account);
            Require(inv.Wallet(p.Id) == new WalletBalance(114514, 191980, 1314), "fresh-account initial wallet");
            uint[] expected = [100040, 100730, 200330];
            foreach (uint code in expected.Take(2))
            {
                var frames = ShopPackets(session.Handle(new(Id("packet_req_buy_item"), sequence++, Join(U32(1), U32(code)))));
                Require(frames.Count == 1 && frames[0].Kind == Id("packet_res_buy_item"), "BP purchase must emit only its native ACK " + code);
                var reply = frames.Single(f => f.Kind == Id("packet_res_buy_item"));
                var r = new Reader(reply.Payload);
                Require(r.UInt() == 1 && r.Byte() == 0, "BP response status " + code);
                uint bp = r.UInt(); r.UInt(); Require(r.UInt() == code, "BP response product " + code);
                Require(r.UInt() == 1, "BP response purchase vector " + code);
                uint serial = r.UInt(); Require(serial != 0 && r.UInt() == 1 && r.UInt() == 0 && r.UInt() == code, "BP response row " + code);
                Require(inv.StateFor(p.Id).items.Any(i => i.serial == serial && i.code == code), "BP DB grant " + code);
                var storage = ShopPackets(session.Handle(new(Id("packet_req_inveninfo"), sequence++, []))).Single(f => f.Kind == Id("packet_res_inveninfo"));
                Require(ShopInventoryCodes(storage.Payload).Contains(code) && bp == inv.Wallet(p.Id).Bp, "BP inventory refresh or balance " + code);
            }

            // An equip acknowledgement is not an economy update. Verify that
            // routing this operation cannot debit or publish a zero wallet.
            var state = inv.StateFor(p.Id); var kit = state.kits[0];
            kit.slots[2] = state.items.Single(i => i.code == 100040).serial;
            uint bpBeforeEquip = inv.Wallet(p.Id).Bp;
            var equip = ShopPackets(session.Handle(new(Id("packet_req_update_kitinfo"), sequence++, Vector([Inventory.KitWire(kit)]))));
            Require(equip.Any(f => f.Kind == Id("packet_res_update_kitinfo")) && inv.Wallet(p.Id).Bp == bpBeforeEquip, "equip changed BP or lacked ACK");

            var cashFrames = ShopPackets(session.Handle(new(Id("packet_req_buy_cash_item"), sequence++, Join(U32(1), U32(200330), U32(0), Zero(4)))));
            Require(cashFrames.Count == 1 && cashFrames[0].Kind == Id("packet_res_buy_cash_item"), "CP purchase must emit only its native ACK");
            var cashReply = cashFrames.Single(f => f.Kind == Id("packet_res_buy_cash_item"));
            var cr = new Reader(cashReply.Payload);
            Require(cr.UInt() == 1 && cr.Byte() == 0, "CP response status"); uint cp = cr.UInt();
            Require(cr.UInt() == 200330 && cr.UInt() == 0 && cr.Wide() == "" && cr.UInt() == 1, "CP native response fields");
            uint cpSerial = cr.UInt(); Require(cpSerial != 0 && cr.UInt() == 1 && cr.UInt() == 0 && cr.UInt() == 200330, "CP response row");
            var finalWallet = inv.Wallet(p.Id);
            Require(finalWallet.Bp == bpBeforeEquip && finalWallet.Cp == cp && cp == 191980, "mixed free purchase changed wallet");
            Require(inv.StateFor(p.Id).items.Any(i => i.serial == cpSerial && i.code == 200330), "CP DB grant");
            var finalStorage = ShopPackets(session.Handle(new(Id("packet_req_inveninfo"), sequence++, []))).Single(f => f.Kind == Id("packet_res_inveninfo"));
            var foundCodes = ShopInventoryCodes(finalStorage.Payload);
            Require(expected.All(foundCodes.Contains), "mixed purchases missing from storage");
            var restarted = new Inventory(root, inv.DbPath);
            Require(expected.All(code => restarted.StateFor(p.Id).items.Any(i => i.code == code)) && restarted.Wallet(p.Id).Bp == bpBeforeEquip, "mixed purchases/wallet did not survive reload");
        });
        test("Warehouse entry rebuilds owned inventory before stage entry without equip or inventory requests", () => {
            foreach (bool fresh in new[] { false, true })
            {
                string account = fresh ? "warehouse-fresh-no-equip" : "warehouse-existing-no-equip";
                var p = inv.ProfileFor(account); var initial = inv.StateFor(p.Id);
                if (!fresh) Require(inv.Buy(p.Id, Join(U32(1), U32(100690))).Status == 0, "old account inventory fixture");
                var session = new LobbySession(inv, new(), _ => { }); uint sequence = 100;
                session.Handle(new(Id("packet_login"), sequence++, Wide(account)));
                session.Handle(new(Id("packet_req_switch_to_shop"), sequence++, Zero(4)));
                var wallet = inv.Wallet(p.Id);
                foreach (var purchase in new[] { ("packet_req_buy_item", 100040u), ("packet_req_buy_item", 100730u), ("packet_req_buy_cash_item", 200330u) })
                {
                    var payload = Join(U32(1), U32(purchase.Item2), Zero(purchase.Item1.EndsWith("cash_item") ? 8 : 4));
                    var frames = ShopPackets(session.Handle(new(Id(purchase.Item1), sequence++, payload)));
                    Require(frames[0].Payload[4] == 0, "unequipped purchase failed");
                }
                // Replay the observed native request order, including transport
                // tails. No open_gift_item, update_kitinfo, req_charinfo or
                // req_inveninfo is needed to populate the warehouse.
                for (int entry = 0; entry < 2; entry++)
                {
                    var frames = ShopPackets(session.Handle(new(Id("packet_req_switch_to_inven"), sequence++, Zero(4))));
                    int refresh = frames.FindIndex(f => f.Kind == Id("packet_res_update_myinfo"));
                    int ack = frames.FindIndex(f => f.Kind == Id("packet_res_switch_to_inven"));
                    int enter = frames.FindIndex(f => f.Kind == Id("packet_enter_service"));
                    Require(refresh >= 0 && refresh < ack && ack < enter, "warehouse opens before authoritative cache rebuild");
                    var codes = ShopCharacterInventoryCodes(frames[refresh], p, inv);
                    Require(!frames.Any(f => f.Kind == Id("packet_res_charinfo") || f.Kind == Id("packet_res_inveninfo")), "warehouse still relies on an unconsumed packet");
                    samples["warehouse_myinfo_" + (fresh ? "fresh" : "existing")] = Convert.ToBase64String(frames[refresh].Payload);
                    Require(new uint[] { 100040, 100730, 200330 }.All(codes.Contains), "unactivated purchase absent at warehouse entry");
                    Require(frames[enter].Payload.SequenceEqual(Join(U32(p.Id), U32(7))), "warehouse service changed");
                    var state = inv.StateFor(p.Id);
                    Require(JsonSerializer.Serialize(state.kits) == JsonSerializer.Serialize(initial.kits)
                        && JsonSerializer.Serialize(state.dresses) == JsonSerializer.Serialize(initial.dresses)
                        && state.passive == initial.passive && inv.Wallet(p.Id) == wallet, "cache refresh changed equipment or money");
                    session.Handle(new(Id("packet_req_gift_item_count"), sequence++, Join(U32(p.Id), U32(1), Zero(4))));
                    session.Handle(new(Id("packet_req_pmangcash"), sequence++, Zero(4)));
                    session.Handle(new(Id("packet_req_switch_to_lobby"), sequence++, Zero(4)));
                }
            }
        });
        test("Warehouse entry reloads an inventory change made since the session was opened", () => {
            var p = inv.ProfileFor("warehouse-authoritative-entry");
            var session = new LobbySession(inv, new(), _ => { }); session.Handle(new(Id("packet_login"), 1, Wide(p.Account)));
            var latest = new Inventory(root, inv.DbPath);
            Require(latest.Buy(p.Id, Join(U32(1), U32(100040))).Status == 0, "external committed inventory fixture");
            var frames = ShopPackets(session.Handle(new(Id("packet_req_switch_to_inven"), 2, [])));
            Require(ShopCharacterInventoryCodes(frames.Single(f => f.Kind == Id("packet_res_update_myinfo")), p, inv).Contains(100040), "entry published stale session inventory");
        });
        test("Hidden products and malformed native strings never grant; zero CP remains sufficient", () => {
            var p = inv.ProfileFor("cash-rejects");
            string state = JsonSerializer.Serialize(inv.StateFor(p.Id)); var wallet = inv.Wallet(p.Id);
            foreach (uint code in new uint[] { 200320, 210320, 950010, 950100, 999999 }) {
                Require(inv.Buy(p.Id, Join(U32(1), U32(code))).Status == 1, "hidden BP purchase " + code);
                Require(inv.BuyCash(p.Id, Join(U32(1), U32(code), U32(0))).Status == 1, "hidden CP purchase " + code);
            }
            foreach (byte[] payload in new[] { Join(U32(1), U32(200330)), Join(U32(1), U32(200330), U32(9000)), Join(U32(1), U32(200330), U32(2), Bytes(1)), Join(U32(1), U32(200330), U32(0), Zero(5)) }) {
                bool rejected = false; try { inv.BuyCash(p.Id, payload); } catch (InvalidDataException) { rejected = true; }
                Require(rejected, "malformed cash payload accepted");
            }
            Require(inv.BuyCash(p.Id, Join(U32(1), U32(100040), U32(0))).Status == 1, "wrong sale type accepted");
            Require(inv.Wallet(p.Id) == wallet && JsonSerializer.Serialize(inv.StateFor(p.Id)) == state, "rejected purchase changed save");
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_premium_wallet SET cash=0 WHERE profile_id=?", p.Id);
            var free = inv.BuyCash(p.Id, Join(U32(1), U32(200330), U32(0)));
            Require(free.Status == 0 && free.State.items.Any(i => i.code == 200330) && inv.Wallet(p.Id).Cp == 0, "zero-CP purchase should be free");
        });
        test("Every listed CP product completes purchase and activation through the actual lobby dispatch", () => {
            var p = inv.ProfileFor("all-cash-requests"); FundShopFixture(inv, p.Id);
            var session = new LobbySession(inv, new(), _ => { }); session.Handle(new(Id("packet_login"), 1, Wide(p.Account)));
            int count = 0; uint sequence = 2;
            foreach (var row in inv.ShopProducts.Where(r => inv.Offer(r).SaleType == 2)) {
                var before = inv.Wallet(p.Id); var offer = inv.Offer(row);
                var frames = ShopPackets(session.Handle(new(Id("packet_req_buy_cash_item"), sequence++, Join(U32(1), U32(row.Code), U32(0), Zero(4)))));
                Require(frames.Count == 1 && frames[0].Kind == Id("packet_res_buy_cash_item"), "CP product must preserve native pending activation " + row.Code);
                var reply = frames.Single(f => f.Kind == Id("packet_res_buy_cash_item"));
                Require(reply.Payload[4] == 0 && inv.Wallet(p.Id) == new WalletBalance(before.Bp + offer.Reward, before.Cp - offer.Price, before.Tokens), "cash product failure " + row.Code);
                var owned = inv.StateFor(p.Id).items.Single(i => i.code == row.Code);
                var opened = ShopPackets(session.Handle(new(Id("packet_req_open_gift_item"), sequence++, Join(U32(owned.serial), Zero(4)))));
                Require(opened.Any(f => f.Kind == Id("packet_res_open_gift_item") && f.Payload[16] == 0), "cash activation failure " + row.Code);
                count++;
            }
            Require(count == 31, "CP catalogue request coverage");
        });
        test("Recharge UI enables its existing native callback independently of CP exchange and preserves other actions", () => {
            byte[] packed = new byte[ShopUiPatch.Allocation];
            using (var f = File.OpenRead(Path.Combine(root, "Data", "ui.vfs"))) { f.Position = ShopUiPatch.Offset; int at = 0; while (at < packed.Length) { int n = f.Read(packed, at, packed.Length - at); if (n == 0) throw new EndOfStreamException(); at += n; } }
            byte[] before = ShopUiPatch.Resource(packed), after = ShopUiPatch.PatchMovie(before);
            Require(before.Take(ShopUiPatch.EnableAt).SequenceEqual(after.Take(ShopUiPatch.EnableAt)) && before.Skip(ShopUiPatch.EnableAt + 17).SequenceEqual(after.Skip(ShopUiPatch.EnableAt + 17)), "unrelated UI changed");
            Require(after.AsSpan(ShopUiPatch.EnableAt, 5).SequenceEqual(Platform.FromHex("9602000501")) && after[ShopUiPatch.EnableAt + 5] == 0x99 && BitConverter.ToInt16(after, ShopUiPatch.EnableAt + 8) == 7, "enable predicate jump");
            Require(ShopUiPatch.PatchMovie(after).SequenceEqual(after), "movie patch non-idempotent");
            var corrupt = (byte[])after.Clone(); corrupt[ShopUiPatch.EnableAt] = 0;
            bool refused = false; try { ShopUiPatch.PatchMovie(corrupt); } catch (InvalidDataException) { refused = true; }
            Require(refused, "unknown movie overwritten");
            byte[] stream = ShopUiPatch.PatchStream(packed);
            Require(ShopUiPatch.Resource(stream).SequenceEqual(after) && ShopUiPatch.PatchStream(stream).SequenceEqual(stream), "stream allocation/idempotence");
            byte[] client = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
            Require(LocalWalletPatch.Patch(client).SequenceEqual(client), "native wallet callback missing or changed");
        });
    }
}
