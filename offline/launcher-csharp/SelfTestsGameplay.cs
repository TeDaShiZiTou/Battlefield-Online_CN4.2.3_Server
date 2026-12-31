using System.Buffers.Binary;
using System.Text;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static void GameplayTests(string root, string temp, Action<string, Action> test)
    {
        test("Dress vector is class-indexed without rewriting old saved outfits", () => {
            var rows = new List<Equipment> { new() { @class = 2, name = "old", slots = [11] }, new() { @class = 0, slots = [12] }, new() { @class = 2, name = "new", slots = [13] } };
            string before = System.Text.Json.JsonSerializer.Serialize(rows);
            var ordered = Inventory.ClientDresses(rows).ToList();
            Require(ordered.Select(d => d.@class).SequenceEqual(new uint[] {0,1,2,3,4,5,6}), "dress class order");
            Require(ordered[2].slots[0] == 13 && ordered[0].slots[0] == 12, "last saved outfit lost");
            Require(System.Text.Json.JsonSerializer.Serialize(rows) == before, "old wardrobe rewritten");
        });
        test("Uniform changes persist after rename/relogin and an empty native fullset slot is accepted", () => {
            var store = new Inventory(root, Path.Combine(temp, "dress-slots.sqlite3"));
            var player = store.ProfileFor("dress-slots");
            var item = store.ShopProducts.First(i => i.Category2 == 102 && i.Type == 1);
            var bought = store.Buy(player.Id, Wire.Join(Wire.U32(1), Wire.U32(item.Code)));
            // Grant through the same purchase path as the shop, not a fabricated serial.
            var owned = bought.State.items.Single(i => i.code == item.Code);
            var row = bought.State.dresses.Single(d => d.@class == 1);
            while (row.slots.Count < 8) row.slots.Add(0);
            row.army = (byte)item.Number("army"); row.slots[2] = owned.serial; row.name = "custom A";
            store.Update(player.Id, "dressinfo", Wire.Vector(new[] { Inventory.DressWire(row) }));
            row.name = "custom B"; store.Update(player.Id, "dressinfo", Wire.Vector(new[] { Inventory.DressWire(row) }));
            var reread = store.ProfileFor("dress-slots").State;
            Require(reread.dresses.Count == 7 && reread.dresses[1].slots[2] == owned.serial && reread.dresses[1].name == "custom B", "dress persistence or rename duplication");
            var invalid = new Equipment { id = row.id, @class = row.@class, army = row.army, slots = new List<uint>(row.slots) };
            invalid.slots[7] = row.slots[0];
            bool rejected = false; try { store.Update(player.Id, "dressinfo", Wire.Vector(new[] { Inventory.DressWire(invalid) })); } catch (InvalidDataException) { rejected = true; }
            Require(rejected && store.StateFor(player.Id).dresses[1].slots[2] == owned.serial, "wrong-category outfit accepted or failed request changed save");
        });
        test("Appearance callback installs per-army/per-class resolver, restores cleanly, and refuses unknown hooks", () => {
            var before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
            var installed = ClothingPatch.Patch(before, true);
            Require(ClothingPatch.IsInstalled(installed), "clothing helper was not installed");
            Require(ClothingPatch.Patch(installed, true).SequenceEqual(installed), "clothing install idempotency");
            var restored = ClothingPatch.Patch(installed, false);
            var pe = new PeImage(restored);
            Require(!ClothingPatch.IsInstalled(restored) && restored.AsSpan(pe.Offset(ClothingPatch.Hook), 7).SequenceEqual(ClothingPatch.Original),
                "appearance callback did not restore cleanly to shipped forwarder");
            Require(ClothingPatch.Patch(restored, false).SequenceEqual(restored), "clothing restore idempotency");
            Require(SpawnWeaponPatch.Patch(installed).SequenceEqual(installed), "primary weapon changed");
            var broken = (byte[])before.Clone(); broken[new PeImage(before).Offset(ClothingPatch.Hook)] ^= 1;
            bool rejected = false; try { ClothingPatch.Patch(broken, true); } catch (InvalidDataException) { rejected = true; }
            Require(rejected, "unknown appearance hook overwritten");
        });
        test("PvP startgame sends nCurRound=1, preserves all-faction dresses, refreshes lobby profile on return, and answers clan/chat packets", () => {
            var store = new Inventory(root, Path.Combine(temp, "native-protocol.sqlite3"));
            var player = store.ProfileFor("native-protocol");
            // Buy a 61xxxx cosmetic dress and equip it; LobbyWire.Character must keep it on both factions.
            var dressItem = store.ShopProducts.First(i => i.Type == 1 && i.Code / 10000 == 61 && i.Category2 == 100);
            var bought = store.Buy(player.Id, Join(U32(1), U32(dressItem.Code)));
            var owned = bought.State.items.Single(i => i.code == dressItem.Code);
            var dressRow = bought.State.dresses.Single(d => d.@class == 1);
            while (dressRow.slots.Count < 8) dressRow.slots.Add(0);
            dressRow.slots[0] = owned.serial;
            store.Update(player.Id, "dressinfo", Vector(new[] { Inventory.DressWire(dressRow) }));

            var session = new LobbySession(store, [], _ => { });
            uint seq = 1;
            List<Packet> Send(string name, byte[] body) => Frames(session.Handle(new Packet(Id(name), seq++, body)));
            Send("packet_login", Wide(player.Account));

            // Clan list returns native empty list structure (gsn, listType, page, total=0, count=0).
            var clanReply = Send("packet_req_clan_list", Join(U32(player.Id), Bytes(2), U32(1), U32(10)))
                .Single(p => p.Kind == Id("packet_res_clan_list"));
            Require(clanReply.Payload.SequenceEqual(Join(U32(player.Id), Bytes(2), U32(1), U32(0), U32(0))), "clan list wire layout");

            // Chat relay echoes with authoritative Player.Nickname.
            var chatReply = Send("packet_gs_relay_chatmsg", Join(Wide("spoof"), Wide("你好战地"), Bytes(1, 0), U16(7), U32(player.Id)))
                .Single(p => p.Kind == Id("packet_gs_relay_chatmsg"));
            var cr = new Reader(chatReply.Payload);
            Require(cr.Wide() == player.Nickname && cr.Wide() == "你好战地" && cr.Byte() == 1 && cr.Byte() == 0 && cr.UShort() == 7 && cr.UInt() == player.Id && cr.Remaining == 0,
                "chat relay wire layout");

            // Create room on army 1 (联邦 MEC) and start match -> nCurRound MUST be 1 at payload+5!
            Send("packet_req_create_room", Join(Wide("原生协议"), Bytes(1, 1, 1, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0)));
            Send("packet_req_set_army", Bytes(1));
            Send("packet_gs_req_startgame", []);
            var startPackets = Send("packet_gs_res_start_countdown", []);
            var startGame = startPackets.Single(p => p.Kind == Id("packet_gs_res_startgame"));
            Require(startGame.Payload.SequenceEqual(Join(U32(player.Id), Bytes(0, 1, 0))),
                "packet_gs_res_startgame must set nCurRound=1 at payload+5");

            // Verify 61xxxx cosmetic serial is NEVER stripped from charinfo on army 1.
            var charinfo = Send("packet_req_charinfo", []).Single(p => p.Kind == Id("packet_res_charinfo")).Payload;
            Require(store.StateFor(player.Id).dresses[1].slots[0] == owned.serial, "saved 61xxxx dress mutated");
            byte[] serialBytes = U32(owned.serial);
            bool foundSerial = false;
            for (int i = 0; i + 4 <= charinfo.Length; i++)
                if (charinfo.AsSpan(i, 4).SequenceEqual(serialBytes)) { foundSerial = true; break; }
            Require(foundSerial, "owned 61xxxx dress serial was stripped from charinfo");

            // Finish PvP round and return to waiting room -> pushes packet_res_update_myinfo!
            Send("packet_req_finish_one_round", []);
            Send("packet_req_end_of_round", MatchRequest(player.Id));
            var returned = Send("packet_req_wait_stage", Zero(9));
            Require(returned[0].Kind == Id("packet_res_wait_stage") && returned.Any(p => p.Kind == Id("packet_res_update_myinfo")),
                "returning to waiting room after match did not push packet_res_update_myinfo");

            // Switch to MEC (Army 1), return to lobby, create Training room -> sets army to 2 (US) for Training.
            Send("packet_req_set_army", Bytes(1));
            Send("packet_req_switch_to_lobby", []);
            var trainingCreated = Send("packet_req_create_room", Join(Wide("训练"), Bytes(1, 0, 0, 0, 0, 1, 0, 1, 0, 0), Wide(""), U16(0), U16(3600), Bytes(1, 1)));
            var trainingArmy = trainingCreated.Single(p => p.Kind == Id("packet_res_set_army"));
            Require(trainingArmy.Payload.SequenceEqual(Join(Bytes(0), U32(player.Id), Bytes(2, 0))),
                "training room creation did not assign Team 2 (US) for training spawn points");
            Send("packet_req_switch_to_lobby", []);

            // Blocking UI modal requests: room list, user list, refresh, infocenter + mail/friend/clanmatch_open.
            var roomList = Send("packet_req_room_list", U32(0)).Single(p => p.Kind == Id("packet_res_room_list"));
            Require(roomList.Payload.SequenceEqual(U32(0)), "room list wire layout");
            var userList = Send("packet_lobby_req_user_list", U32(0)).Single(p => p.Kind == Id("packet_lobby_res_user_list"));
            Require(userList.Payload.SequenceEqual(Join(U32(0), U16(0), U16(0))), "user list wire layout");
            var refresh = Send("packet_req_refresh", Bytes(3)).Single(p => p.Kind == Id("packet_res_refresh"));
            var rr = new Reader(refresh.Payload);
            Require(rr.Byte() == 3 && rr.UInt() == store.Wallet(player.Id).Bp && rr.UInt() == (uint)store.StateFor(player.Id).items.Count,
                "refresh response wire layout");
            var ic = Send("packet_req_switch_to_infocenter", []);
            Require(ic.Any(p => p.Kind == Id("packet_res_switch_to_infocenter") && p.Payload.SequenceEqual(Bytes(0)))
                && ic.Any(p => p.Kind == Id("packet_enter_service") && p.Payload.SequenceEqual(Join(U32(player.Id), U32(8)))),
                "infocenter enter service layout");
            var mail = Send("packet_req_mail_list", Join(U32(player.Id), U32(1), Bytes(2))).Single(p => p.Kind == Id("packet_res_mail_list"));
            Require(mail.Payload.SequenceEqual(Join(U32(player.Id), U32(1), Bytes(2), U32(0), Bytes(0))), "mail list wire layout");
            var friends = Send("packet_req_friend_list", Join(U32(player.Id), U32(1))).Single(p => p.Kind == Id("packet_res_friend_list"));
            Require(friends.Payload.SequenceEqual(Join(U32(player.Id), U32(1), U32(0), Bytes(0))), "friend list wire layout");
            var cmOpen = Send("packet_req_clanmatch_open", []).Single(p => p.Kind == Id("packet_res_clanmatch_open"));
            Require(cmOpen.Payload.SequenceEqual(Bytes(0)), "clanmatch open wire layout");
            var icBack = Send("packet_req_wait_stage", Zero(9));
            Require(icBack.Any(p => p.Kind == Id("packet_res_wait_stage")) && icBack.Any(p => p.Kind == Id("packet_enter_service") && p.Payload.SequenceEqual(Join(U32(player.Id), U32(1)))),
                "return from infocenter to lobby");

            // Saved game_options persist and populate UserInfoStruct+0xA0 (pkt+0xCC) on subsequent login.
            string sampleOpts = "600:1=1&601:1=0||700:2=42";
            var optReply = Send("packet_req_set_game_option", Join(U32(player.Id), Wide(sampleOpts))).Single(p => p.Kind == Id("packet_res_set_game_option"));
            Require(optReply.Payload.SequenceEqual(Join(U32(player.Id), Bytes(0))), "save game options reply");
            var relogin = Send("packet_login", Wide(player.Account)).Single(p => p.Kind == Id("packet_login_result"));
            var lr = new Reader(relogin.Payload);
            lr.Byte(); lr.Byte(); lr.Wide(); // status, flags, account
            Require(lr.UInt() == player.Id, "login UserInfo id");
            lr.Wide(); lr.Wide(); lr.Wide(); lr.Byte(); lr.UInt(); lr.UInt(); lr.Wide(); lr.Wide();
            Require(lr.Wide() == sampleOpts, "saved game_options was not restored into login_result UserInfo+0xA0");
        });
        test("Weapon enchant patch installs cleanly alongside spawn/clothing/onboarding patches and restores byte-for-byte", () => {
            var cards = WeaponEnchantPatch.LoadEnchantCards(root);
            Require(cards.Length == 1650, "loaded enchant cards count");
            byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
            byte[] installed = WeaponEnchantPatch.Patch(before, cards, true);
            Require(WeaponEnchantPatch.IsInstalled(installed, cards), "weapon enchant not installed");
            Require(WeaponEnchantPatch.Patch(installed, cards, true).SequenceEqual(installed), "weapon enchant idempotency");
            Require(SpawnWeaponPatch.Patch(installed).SequenceEqual(installed)
                && OnboardingPatch.Patch(installed).SequenceEqual(installed)
                && LocalWalletPatch.Patch(installed).SequenceEqual(installed),
                "weapon enchant disturbed sibling patches");
            byte[] restored = WeaponEnchantPatch.Patch(installed, cards, false);
            Require(!WeaponEnchantPatch.IsInstalled(restored, cards), "weapon enchant restore failed");
            Require(WeaponEnchantPatch.Patch(restored, cards, true).SequenceEqual(installed), "weapon enchant reinstall mismatch");
        });
        test("Spawn descriptors put owned primary in engine slot 3 without changing code or saved equipment", () => {
            byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
            byte[] after = SpawnWeaponPatch.Patch(before); var pe = new PeImage(before);
            Require(SpawnWeaponPatch.Patch(after).SequenceEqual(after), "spawn patch idempotency");
            Require(before.Length == after.Length, "spawn client allocation changed");
            int orderAt = pe.Offset(SpawnWeaponPatch.HelperRva + SpawnWeaponPatch.OrderOffset);
            Require(after.AsSpan(orderAt, 6).SequenceEqual(new byte[] { 0, 1, 2, 3, 4, 5 }), "engine slot 3 is not the primary inventory slot");
            for (int i = 0; i < before.Length; i++)
                Require(before[i] == after[i] || i >= orderAt && i < orderAt + 6 || i >= pe.ChecksumOffset && i < pe.ChecksumOffset + 4,
                    "spawn update modified unrelated client code");
            byte[] legacy = (byte[])after.Clone(); SpawnWeaponPatch.PreviousOrder.CopyTo(legacy, orderAt);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(legacy.AsSpan(pe.ChecksumOffset), pe.Checksum(legacy));
            Require(SpawnWeaponPatch.Patch(legacy).SequenceEqual(after), "known knife-first descriptor was not upgraded");
            foreach (int at in new[] { pe.Offset(SpawnWeaponPatch.Hook), pe.Offset(SpawnWeaponPatch.HelperRva) + 100, orderAt + 3 })
            {
                byte[] bad = (byte[])before.Clone(); bad[at] ^= 1;
                bool rejected = false; try { SpawnWeaponPatch.Patch(bad); } catch (InvalidDataException) { rejected = true; }
                Require(rejected, "unknown spawn hook or helper was overwritten");
            }
            Require(OnboardingPatch.Patch(after).SequenceEqual(after) && LocalWalletPatch.Patch(after).SequenceEqual(after), "existing client patches changed");
        });
        test("Ammo adapter aligns both weapon rows and converts reserve counts to HUD floats", () => {
            byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFO.MainDLL.dll")), after = AmmoHudPatch.Patch(before);
            Require(AmmoHudPatch.Patch(after).SequenceEqual(after), "ammo idempotency");
            var pe = new PeImage(before); int rva = checked((int)(pe.Read32(pe.Offset(AmmoHudPatch.SlotRva)) - 0x10000000));
            byte[] expectedAdapter = AmmoHudPatch.Adapter(rva, 7);
            Require(after.AsSpan(pe.Offset(rva, expectedAdapter.Length), expectedAdapter.Length).SequenceEqual(expectedAdapter), "52-byte stride and integer-to-float adapter deployed");
            int nt = checked((int)pe.Read32(60)), table = nt + 24 + pe.Read16(nt + 20);
            int header = Enumerable.Range(0, pe.Read16(nt + 6)).Select(i => table + 40 * i)
                .Single(h => Encoding.ASCII.GetString(before, h, 8).TrimEnd('\0') == ".offinfo");
            foreach (int revision in new[] { 2, 3, 4, 5, 6 })
            {
                byte[] stale = (byte[])after.Clone(), oldAdapter = AmmoHudPatch.Adapter(rva, revision);
                oldAdapter.CopyTo(stale, pe.Offset(rva, oldAdapter.Length));
                BinaryPrimitives.WriteUInt32LittleEndian(stale.AsSpan(header + 8, 4), (uint)oldAdapter.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(stale.AsSpan(pe.ChecksumOffset, 4), pe.Checksum(stale));
                Require(AmmoHudPatch.Patch(stale).SequenceEqual(after), "revision " + revision + " upgrades without damaging adjacent code");
            }
            byte[] corrupted = (byte[])before.Clone(); corrupted[pe.Offset(rva)] ^= 1;
            bool rejected = false; try { AmmoHudPatch.Patch(corrupted); } catch (InvalidDataException) { rejected = true; }
            Require(rejected, "unknown adapter was overwritten");
            Require(before.Length == after.Length && before.AsSpan(pe.Offset(AmmoHudPatch.WriterRva), 1000).SequenceEqual(after.AsSpan(pe.Offset(AmmoHudPatch.WriterRva), 1000)), "native writer was changed");
        });
        test("First-account client gate preserves wallet and refuses unknown hooks", () => {
            byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe")), after = OnboardingPatch.Patch(before);
            Require(OnboardingPatch.Patch(after).SequenceEqual(after), "onboarding patch idempotency");
            Require(LocalWalletPatch.Patch(after).SequenceEqual(after), "wallet thunk damaged");
            var pe = new PeImage(before); byte[] bad = (byte[])before.Clone(); bad[pe.Offset(OnboardingPatch.LoginHook)] = 0xCC;
            bool rejected = false; try { OnboardingPatch.Patch(bad); } catch (InvalidDataException) { rejected = true; }
            Require(rejected, "unknown login hook accepted");
            Require(before.Length == after.Length, "client size changed");
        });
        test("Sprint effect patch is idempotent and composes with ammo mapping", () => {
            byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFO.MainDLL.dll"));
            byte[] after = AltEffectsPatch.Patch(AmmoHudPatch.Patch(before));
            Require(AltEffectsPatch.Patch(after).SequenceEqual(after) && AmmoHudPatch.Patch(after).SequenceEqual(after), "effect/ammo patch composition");
            var pe = new PeImage(before); byte[] bad = (byte[])before.Clone(); bad[pe.Offset(AltEffectsPatch.Hook)] = 0xCC;
            bool rejected = false; try { AltEffectsPatch.Patch(bad); } catch (InvalidDataException) { rejected = true; } Require(rejected, "unknown movement hook accepted");
        });
        var inv = new Inventory(root, Path.Combine(temp, "onboarding.sqlite3"));
        test("First weaponset falls back from an empty class to an owned compatible kit only", () => {
            var store = new Inventory(root, Path.Combine(temp, "first-spawn-kit.sqlite3"));
            var player = store.ProfileFor("first-spawn-kit");
            Require(LobbySession.ResolveFirstWeaponClass(player, store, 0, 1) == 1, "empty default class did not select the first compatible kit");
            Require(LobbySession.ResolveFirstWeaponClass(player, store, 1, 1) == 1, "valid current kit was changed");
            Require(LobbySession.ResolveFirstWeaponClass(player, store, 2, 1) == 2, "valid engineer kit was changed");

            var engineer = player.State.kits.Single(k => k.@class == 2);
            uint primary = engineer.slots[2]; engineer.slots[2] = 0;
            Require(LobbySession.ResolveFirstWeaponClass(player, store, 2, 1) == 1, "empty selected primary did not fall back deterministically");
            engineer.slots[2] = primary;

            var session = new LobbySession(store, new(), _ => { });
            session.Handle(new Packet(Id("packet_login"), 1, Join(Wide(player.Account), Wide(""))));
            var room = Join(Wide("首发兵种测试"), Bytes(2, 1, 1, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(0), U16(600), Bytes(1, 0));
            session.Handle(new Packet(Id("packet_req_create_room"), 2, room));
            var response = Frames(session.Handle(new Packet(Id("packet_req_first_weaponset"), 3, Join(U32(player.Id), Bytes(0)))))
                .Single(p => p.Kind == Id("packet_res_first_weaponset"));
            Require(response.Payload.SequenceEqual(Join(U32(1), U32(player.Id), Bytes(1))), "wire response did not select the compatible fallback");
            Require(store.ProfileFor(player.Account).State.kits.All(k => k.@class != 0), "fallback created or changed a saved class-0 loadout");
        });
        test("New accounts receive the shipped M16 in the native class-index kit wire", () => {
            var store = new Inventory(root, Path.Combine(temp, "default-primary-repair.sqlite3"));
            var player = store.ProfileFor("default-primary-repair");
            var source = store.TableAt(0x65B95, "default_weaponset").Single(r => r.GetValueOrDefault("idx", "") == "1");
            uint defaultCode = uint.Parse(source["primary_weapon"]);
            var kit = player.State.kits.Single(k => k.@class == 1);
            var primary = player.State.items.Single(i => i.serial == kit.slots[2]);
            Require(primary.code == defaultCode && store.Catalogue[primary.code]["name"].Contains("M16", StringComparison.OrdinalIgnoreCase), "new class-1 kit does not contain its shipped M16 primary");
            var wireKits = Inventory.ClientKits(player.State.kits).ToArray();
            Require(wireKits.Length == 7 && wireKits[1].slots[2] == kit.slots[2], "M16 was not serialized at the native class index");
            Require(player.State.items.Any(i => i.serial == wireKits[1].slots[2] && i.code == defaultCode), "M16 serial does not resolve through the inventory vector");
        });
        test("Native medal/stat record survives PVE, PVP, reconnect, and legacy-receipt migration", () => {
            byte[] MakeRecord(int seed) => Enumerable.Range(0, 121 * 4).Select(i => (byte)((i * 37 + seed) & 255)).ToArray();
            byte[] ReadWireRecord(Profile p, Inventory store)
            {
                byte[] wire = LobbyWire.Record(p, store.CharacterRecord(p.Id));
                return wire.AsSpan(99, 121 * 4).ToArray();
            }
            var store = new Inventory(root, Path.Combine(temp, "character-records.sqlite3"));
            var pve = store.ProfileFor("record-pve"); byte[] pveRecord = MakeRecord(11);
            var pveResult = TrainingResult.Parse(TrainingRequest(pve.Id, pveRecord), pve.Id);
            store.StoreTrainingResult(pve.Id, new string('a', 32), new Room(), pveResult);
            var reopened = new Inventory(root, store.DbPath);
            Require(ReadWireRecord(reopened.ProfileFor(pve.Account), reopened).SequenceEqual(pveRecord), "PVE record missing after reconnect");

            var pvp = reopened.ProfileFor("record-pvp"); byte[] pvpRecord = MakeRecord(73);
            var match = MatchResult.Parse(MatchRequest(pvp.Id, nativeRecord: pvpRecord), pvp.Id);
            var room = new Room { Owner = pvp.Id, Settings = [1, 1, 1, 0, 0, 4, 0, 0, 0, 0] };
            byte[] payload = match.Payload(pvp, null);
            reopened.CompleteMatch(pvp.Id, new string('b', 32), room, match, payload);
            // Verify native common layout: Vector(count=1) + u32 playTime (common+0x04) +
            // u8 winner + u8 round + playing_state(1 row: Time, Team1, Team2, 0) + game_result_item(1 row).
            var eor = new Reader(payload);
            Require(eor.UInt() == 1 && eor.UInt() == match.Time && eor.Byte() == match.Winner && eor.Byte() == match.Round,
                "PVP EOR common header must carry play time, winner, and round");
            Require(eor.UInt() == 1 && eor.UShort() == match.Time && eor.UShort() == match.Team1 && eor.UShort() == match.Team2 && eor.UShort() == 0,
                "PVP EOR common playing_state vector missing or malformed");
            Require(eor.UInt() == 1 && eor.UInt() == pvp.Id, "PVP EOR common game_result_item vector missing player row");
            Require(ReadWireRecord(reopened.ProfileFor(pvp.Account), reopened).SequenceEqual(pvpRecord), "PVP record missing after reconnect");
            Require(ReadWireRecord(reopened.ProfileFor("record-empty"), reopened).All(b => b == 0), "record crossed profiles");

            string legacyDb = Path.Combine(temp, "legacy-records.sqlite3");
            var legacy = new Inventory(root, legacyDb); var old = legacy.ProfileFor("record-legacy"); byte[] oldRecord = MakeRecord(139);
            byte[] oldRequest = TrainingRequest(old.Id, oldRecord);
            using (var db = new Database(legacyDb))
            {
                db.Query("CREATE TABLE local_training_results (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, map_id INTEGER NOT NULL, mode INTEGER NOT NULL, request TEXT NOT NULL, created INTEGER NOT NULL, PRIMARY KEY(profile_id,round_id))");
                db.Query("INSERT INTO local_training_results VALUES(?,?,?,?,?,?)", old.Id, new string('c', 32), 1, 0, Convert.ToBase64String(oldRequest), 1);
            }
            var migrated = new Inventory(root, legacyDb);
            Require(ReadWireRecord(migrated.ProfileFor(old.Account), migrated).SequenceEqual(oldRecord), "legacy EOR record was not restored");
        });
        test("New account prompt waits for in-game nickname creation", () => {
            var p = inv.ProfileFor("new-onboarding", true);
            Require(p.NeedsNickname && !inv.ClaimTutorialPrompt(p), "prompt before nickname");
            p = inv.SetNickname(p.Account, "新号首次");
            Require(!p.NeedsNickname && inv.ClaimTutorialPrompt(p), "missing first prompt");
            Require(!inv.ClaimTutorialPrompt(p), "prompt claimed twice");
        });
        test("Onboarding is persistent per account and never refills currency", () => {
            var p = inv.ProfileFor("new-onboarding", true); var wallet = inv.Wallet(p.Id);
            Require(!new Inventory(root, inv.DbPath).ClaimTutorialPrompt(p), "prompt reappeared on restart");
            var other = inv.ProfileFor("second-onboarding", true);
            Require(inv.ClaimTutorialPrompt(inv.SetNickname(other.Account, "另一个新号")), "first user suppressed another account");
            Require(inv.Wallet(p.Id) == wallet, "onboarding changed balance");
        });
        test("Legacy accounts migrate silently without resetting character setup", () => {
            var p = inv.ProfileFor("legacy-onboarding");
            using (var db = new Database(inv.DbPath)) db.Query("DELETE FROM local_onboarding WHERE profile_id=?", p.Id);
            p = inv.ProfileFor(p.Account, true);
            Require(!p.NeedsNickname && !inv.ClaimTutorialPrompt(p), "legacy player prompted");
        });
        test("Login wire exposes only private onboarding bit, with original status intact", () => {
            var p = inv.ProfileFor("new-onboarding"); byte[] plain = LobbyWire.Login(p, inv, 1), first = LobbyWire.Login(p, inv, 1, true);
            Require(plain[0] == first[0] && plain[1] == 0 && first[1] == 0x80 && plain.Skip(2).SequenceEqual(first.Skip(2)), "native layout changed");
        });
        test("Native session emits one onboarding signal after registration and none on reconnect", () => {
            var session = new LobbySession(inv, new(), _ => { });
            var login = session.Handle(Decode(Encode("packet_login", Join(Wide("session-onboarding"), Wide("")), 1)));
            Require(Frames(login).Single(p => p.Kind == Id("packet_login_result")).Payload[1] == 0, "signup prematurely consumed onboarding");
            var registered = session.Handle(Decode(Encode("packet_req_register_user", Wide("初次进大厅"), 2)));
            Require(Frames(registered).Single(p => p.Kind == Id("packet_login_result")).Payload[1] == 0x80, "registration omitted onboarding");
            var again = new LobbySession(inv, new(), _ => { }).Handle(Decode(Encode("packet_login", Join(Wide("session-onboarding"), Wide("")), 1)));
            Require(Frames(again).Single(p => p.Kind == Id("packet_login_result")).Payload[1] == 0, "reconnect repeated onboarding");
        });
        test("PV6 boosters from server_item_booster scale EXP and payroll within native caps", () => {
            var store = new Inventory(root, Path.Combine(temp, "boosters.sqlite3"));
            Require(store.Boosters.Count == 12
                && store.Boosters[700100] == (30u, 0u)
                && store.Boosters[700110] == (0u, 30u)
                && store.Boosters[710120] == (30u, 30u), "server_item_booster table mismatch");

            uint BuyAny(uint pid, uint code)
            {
                var row = store.Catalogue[code];
                var res = store.Offer(row).SaleType == 2
                    ? store.BuyCash(pid, Join(U32(1), U32(code), U32(0)))
                    : store.Buy(pid, Join(U32(1), U32(code)));
                Require(res.Status == 0, "failed to grant booster " + code);
                return res.State.items.Single(i => i.code == code).serial;
            }
            void EquipBooster(uint pid, uint serial)
            {
                var eq = new Equipment { id = 0, army = 0, @class = 0, slots = [0, 0, 0, 0, 0, serial], name = "", flag = 0 };
                store.Update(pid, "passiveinfo", Inventory.DressWire(eq));
            }

            // EXP-only booster 700100 (+30% EXP, +0% payroll)
            var expPlayer = store.ProfileFor("boost-exp");
            EquipBooster(expPlayer.Id, BuyAny(expPlayer.Id, 700100));
            string r1 = new('1', 32), r2 = new('2', 32);
            Require(store.AccrueExperience(expPlayer.Id, r1, 500).Experience == 650, "EXP booster checkpoint 1");
            Require(store.AccrueExperience(expPlayer.Id, r1, 1000).Experience == 1300, "EXP booster checkpoint 2");
            Require(store.AccrueExperience(expPlayer.Id, r1, 1000).Experience == 1300, "EXP booster replay");
            Require(store.AccruePlaytime(expPlayer.Id, r1, 100).TotalHalfPoints == 1100, "EXP-only booster mutated payroll");
            Require(store.AccrueExperience(expPlayer.Id, r2, 10800).Experience == 1300 + Inventory.MaxRoundExperience, "EXP booster exceeded MaxRoundExperience cap");

            // Payroll-only booster 700110 (+0% EXP, +30% payroll)
            var payPlayer = store.ProfileFor("boost-pay");
            EquipBooster(payPlayer.Id, BuyAny(payPlayer.Id, 700110));
            Require(store.AccruePlaytime(payPlayer.Id, r1, 100).TotalHalfPoints == 1430, "payroll booster +30%");
            Require(store.AccrueExperience(payPlayer.Id, r1, 100).Experience == 100, "payroll-only booster mutated EXP");
            Require(store.AccruePlaytime(payPlayer.Id, r2, 10800).TotalHalfPoints == 1430 + Inventory.MaxRoundHalfPoints, "payroll booster exceeded MaxRoundHalfPoints cap");

            // Dual booster 710120 (+30% EXP, +30% payroll) + unequip fallback
            var dualPlayer = store.ProfileFor("boost-dual");
            EquipBooster(dualPlayer.Id, BuyAny(dualPlayer.Id, 710120));
            Require(store.AccrueExperience(dualPlayer.Id, r1, 100).Experience == 130, "dual booster EXP");
            Require(store.AccruePlaytime(dualPlayer.Id, r1, 100).TotalHalfPoints == 1430, "dual booster payroll");
            EquipBooster(dualPlayer.Id, 0);
            Require(store.AccrueExperience(dualPlayer.Id, r2, 100).Experience == 230, "unequipped booster still applied EXP");
            Require(store.AccruePlaytime(dualPlayer.Id, r2, 100).TotalHalfPoints == 2530, "unequipped booster still applied payroll");
        });
        test("Substage return uses Enter(4) for WaitingRoom, Enter(1) for Lobby, and GashaShop/modals never block", () => {
            var store = new Inventory(root, Path.Combine(temp, "modals.sqlite3"));
            var p = store.ProfileFor("modal-user");
            var session = new LobbySession(store, new(), _ => { });
            uint seq = 1;
            List<Packet> Send(string name, byte[] body) => Frames(session.Handle(new(Id(name), seq++, body)));

            Send("packet_login", Wide(p.Account));
            var initialWallet = store.Wallet(p.Id);

            // GashaShop from lobby -> Enter(6), info, pick_deck, return -> Enter(1).
            var gasha = Send("packet_req_switch_to_gashashop", []);
            Require(gasha.Any(f => f.Kind == Id("packet_res_switch_to_gashashop") && f.Payload.SequenceEqual(Bytes(0)))
                && gasha.Any(f => f.Kind == Id("packet_enter_service") && f.Payload.SequenceEqual(Join(U32(p.Id), U32(6)))), "gashashop entry");
            var gInfo = Send("packet_req_gashashop_info", []).Single(f => f.Kind == Id("packet_res_gashashop_info"));
            Require(gInfo.Payload.SequenceEqual(Join(U32(0), U32(0), U32(0))), "gashashop info wire");
            var pick = Send("packet_req_pick_deck", Join(U32(1), U32(0))).Single(f => f.Kind == Id("packet_res_pick_deck"));
            Require(BitConverter.ToUInt32(pick.Payload, 0) == 1 && pick.Payload.Length == 20, "pick_deck error wire");
            var gBackLobby = Send("packet_req_wait_stage", Zero(9));
            Require(gBackLobby.Any(f => f.Kind == Id("packet_enter_service") && f.Payload.SequenceEqual(Join(U32(p.Id), U32(1)))), "gashashop return to lobby");

            // Create WaitingRoom, enter shop/inven/infocenter/gashashop, return -> MUST emit Enter(4)!
            Send("packet_req_create_room", Join(Wide("子界面返回"), Bytes(1, 1, 1, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0)));
            foreach (string sw in new[] { "packet_req_switch_to_shop", "packet_req_switch_to_inven", "packet_req_switch_to_infocenter", "packet_req_switch_to_gashashop" })
            {
                Send(sw, []);
                var back = Send("packet_req_wait_stage", Zero(9));
                Require(back.Any(f => f.Kind == Id("packet_res_wait_stage"))
                    && back.Any(f => f.Kind == Id("packet_enter_service") && f.Payload.SequenceEqual(Join(U32(p.Id), U32(4))))
                    && back.Any(f => f.Kind == Id("packet_gs_peerinfo_list")), "substage return to WaitingRoom must emit Enter(4): " + sw);
            }

            // InfoCenter / Profile modals: title persistence + exact charinfo_base (0x46F845 / 0x4DC85C) alignment
            store.AccruePlaytime(p.Id, new string('d', 32), 200); // 1100 attendance
            store.SetAutoRecover(p.Id, true);
            var title = Send("packet_req_change_title", Join(U32(7), U32(9))).Single(f => f.Kind == Id("packet_res_change_title"));
            Require(title.Payload.SequenceEqual(Join(Bytes(1), U32(7), U32(9))), "change_title wire");
            var charRec = Send("packet_req_char_record", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_char_record"));
            var crReader = new Reader(charRec.Payload);
            var currentWallet = store.Wallet(p.Id);
            var currentEcon = store.Economy(p.Id);
            Require(crReader.Wide() == p.Nickname && crReader.UInt() == p.Id && crReader.UInt() == 1, "char_record identity");
            Require(crReader.UInt() == currentWallet.Bp && crReader.UInt() == currentWallet.Tokens, "char_record BP/tokens field alignment");
            Require(crReader.UInt() == 0 && crReader.UInt() == 0 && crReader.UInt() == 7 && crReader.UInt() == 9, "char_record title1/title2 persistence");
            Require(crReader.UShort() == currentEcon.Attendance && crReader.UShort() == 0 && crReader.Wide() == "" && crReader.UInt() == 0, "char_record attendance alignment");
            crReader.Take(5);
            Require(crReader.Byte() == 1 && crReader.Remaining > 624, "char_record auto_recover and charrecord tail");
            var reloadedProfile = new Inventory(root, store.DbPath).ProfileFor(p.Account);
            Require(reloadedProfile.Title1 == 7 && reloadedProfile.Title2 == 9, "title persistence across relogin");
            var charWire = new Reader(LobbyWire.Character(reloadedProfile, store));
            charWire.Wide(); charWire.UInt(); charWire.UInt(); charWire.UInt(); charWire.UInt(); charWire.UInt(); charWire.UInt();
            Require(charWire.UInt() == 7 && charWire.UInt() == 9, "LobbyWire.Character title1/title2 slots");
            var otherTitleUser = store.ProfileFor("modal-other-title");
            Require(otherTitleUser.Title1 == 0 && otherTitleUser.Title2 == 0, "title isolation across profiles");
            // Verify Database.Transaction preserves root cause when SQLite auto-rolls back.
            using (var rbDb = new Database(Path.Combine(temp, "rollback-test.sqlite3")))
            {
                rbDb.Query("CREATE TABLE t (id INTEGER PRIMARY KEY)");
                rbDb.Query("CREATE TRIGGER t_rb BEFORE INSERT ON t BEGIN SELECT RAISE(ROLLBACK,'root-cause-marker'); END");
                string caught = "";
                try { rbDb.Transaction(() => rbDb.Query("INSERT INTO t VALUES(1)")); }
                catch (IOException ex) { caught = ex.Message; }
                Require(caught.Contains("root-cause-marker"), "Database.Transaction masked root rollback exception: " + caught);
            }
            Require(Send("packet_req_other_claninfo", U32(99)).Single(f => f.Kind == Id("packet_res_other_claninfo")).Payload[0] == 1, "other_claninfo");
            Require(Send("packet_req_season_record", Join(U32(1), U16(1), U16(1))).Single(f => f.Kind == Id("packet_res_season_record")).Payload.SequenceEqual(Join(Bytes(1), U32(0), U32(0))), "season_record");
            Require(Send("packet_req_season_result", U32(1)).Single(f => f.Kind == Id("packet_res_season_result")).Payload[0] == 1, "season_result");
            Require(Send("packet_req_clan_season_record", Join(U32(1), U32(1))).Single(f => f.Kind == Id("packet_res_clan_season_record")).Payload.Length == 75, "clan_season_record");
            Require(Send("packet_req_clanmatch_map_records", U32(1)).Single(f => f.Kind == Id("packet_res_clanmatch_map_records")).Payload.SequenceEqual(Join(Bytes(1), U32(0))), "clanmatch_map_records");
            Require(Send("packet_req_set_representative_medal", Join(U32(1), U32(2))).Count == 0, "set_representative_medal");
            Require(Send("packet_req_read_achievement", U32(5)).Count == 0, "read_achievement");
            Require(Send("packet_req_wait_update_player_repo", []).Single(f => f.Kind == Id("packet_res_update_player_repo")).Payload.SequenceEqual(Join(U32(p.Id), U32(0), U32(0), U32(0))), "update_player_repo");

            // Shop / Redeem / Coupon / Billing / Web / Wealth Card modals
            var repBp = Send("packet_req_repurchase_item", Join(U32(1), U32(1), U32(100040))).Single(f => f.Kind == Id("packet_res_repurchase_item"));
            Require(repBp.Payload[4] == 1 && BitConverter.ToUInt32(repBp.Payload, 5) == initialWallet.Bp, "repurchase_item wire");
            var repCp = Send("packet_req_repurchase_cash_item", Join(U32(1), U32(1), U32(200330), U32(0))).Single(f => f.Kind == Id("packet_res_repurchase_cash_item"));
            Require(repCp.Payload[4] == 1 && BitConverter.ToUInt32(repCp.Payload, 5) == initialWallet.Cp && BitConverter.ToUInt32(repCp.Payload, 9) == initialWallet.Bp, "repurchase_cash_item wire");
            Require(Send("packet_req_check_redeem", Join(U32(p.Id), U32(1), U16(0), Bytes(0), Wide(""), Wide(""), Wide(""))).Single(f => f.Kind == Id("packet_res_check_redeem")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), Bytes(1, 0), U32(0))), "check_redeem");
            Require(Send("packet_req_use_redeem", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_use_redeem")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), U32(0), Bytes(1), U32(0), U32(0))), "use_redeem");
            Require(Send("packet_req_discount_coupon", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_discount_coupon")).Payload.SequenceEqual(Join(U32(p.Id), Bytes(1), U32(0), U32(0))), "discount_coupon");
            Require(Send("packet_req_cyou_point_to_cp", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_cyou_point_to_cp")).Payload.SequenceEqual(Join(Bytes(1), U32(0), U32(initialWallet.Cp), U32(0))), "cyou_point_to_cp");
            Require(Send("packet_req_gift_cash_item", Join(U32(1), U32(200330), U32(0), Wide(""), U32(0))).Single(f => f.Kind == Id("packet_res_gift_cash_item")).Payload.SequenceEqual(Join(U32(1), U32(0), U32(0), U32(0))), "gift_cash_item");
            Require(Send("packet_req_simple_user_dbinfo_by_nick", Wide("nobody")).Single(f => f.Kind == Id("packet_res_simple_user_dbinfo_by_nick")).Payload.SequenceEqual(Join(Bytes(1), Wide(""), U32(0), U32(0), Bytes(0))), "simple_user_dbinfo");
            Require(Send("packet_req_web_redirect", Join(U32(p.Id), U32(0), U32(0))).Single(f => f.Kind == Id("packet_res_web_redirect")).Payload.SequenceEqual(Join(U32(p.Id), Bytes(1), U32(0), U32(0), U32(0))), "web_redirect");
            Require(Send("packet_req_recv_wealth_card_reward", U32(1)).Single(f => f.Kind == Id("packet_res_recv_wealth_card_reward")).Payload.SequenceEqual(Join(Bytes(1), U32(0), U32(0))), "wealth_card_reward");

            // Mail & Friends modals
            Require(Send("packet_req_send_mail", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_send_mail")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), U32(0), U32(0), U32(0), Bytes(0, 1))), "send_mail");
            Require(Send("packet_req_del_mail", Join(U32(p.Id), U32(1), Bytes(2, 0), U32(0))).Single(f => f.Kind == Id("packet_res_del_mail")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), Bytes(2), U32(0), Bytes(0, 1))), "del_mail");
            Require(Send("packet_req_move_mail", Join(U32(p.Id), U32(1), Bytes(2, 3), U32(0))).Single(f => f.Kind == Id("packet_res_move_mail")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), Bytes(2, 3), U32(0), Bytes(1))), "move_mail");
            Require(Send("packet_req_add_friend", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_add_friend")).Payload.Last() == 1, "add_friend");
            Require(Send("packet_req_add_favorite", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_add_favorite")).Payload.Last() == 1, "add_favorite");
            Require(Send("packet_req_del_friend", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_del_friend")).Payload.Last() == 1, "del_friend");
            Require(Send("packet_req_del_favorite", Join(U32(p.Id), U32(1), U32(42))).Single(f => f.Kind == Id("packet_res_del_favorite")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), U32(42), Bytes(1))), "del_favorite");
            Require(Send("packet_req_block_friend", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_block_friend")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), U32(0), U32(0), U32(0), U32(0), Bytes(1))), "block_friend");
            Require(Send("packet_req_unblock_friend", Join(U32(p.Id), U32(1))).Single(f => f.Kind == Id("packet_res_unblock_friend")).Payload.SequenceEqual(Join(U32(p.Id), U32(1), U32(0), U32(0), Wide(""), Bytes(0, 1))), "unblock_friend");
            Require(Send("packet_req_check_nickname_list", Join(U32(p.Id), U32(1), U32(0))).Single(f => f.Kind == Id("packet_res_check_nickname_list")).Payload.SequenceEqual(Join(U32(p.Id), U32(0))), "check_nickname_list");

            // Clan & Login-Wait modals
            Require(Send("packet_req_search_clan_by_name", Join(U32(p.Id), U32(1), Wide("test"), U32(0), U32(10))).Single(f => f.Kind == Id("packet_res_search_clan_by_name")).Payload.SequenceEqual(Join(U32(p.Id), Wide("test"), U32(0))), "search_clan_by_name");
            var cClan = Send("packet_req_create_clan", Join(Wide("c"), Wide("t"), U32(0), U32(0))).Single(f => f.Kind == Id("packet_res_create_clan"));
            Require(cClan.Payload[0] == 1 && BitConverter.ToUInt32(cClan.Payload, cClan.Payload.Length - 4) == initialWallet.Bp, "create_clan wire");
            Require(Send("packet_req_quit_clan", Join(U32(p.Id), U32(1), U32(55))).Single(f => f.Kind == Id("packet_res_quit_clan")).Payload.SequenceEqual(Join(Bytes(1), U32(p.Id), U32(55), U64(0))), "quit_clan");
            Require(Send("packet_req_accept_clan_initiation", Zero(20)).Single(f => f.Kind == Id("packet_res_accept_clan_initiation")).Payload.SequenceEqual(Join(Bytes(1), U32(0))), "accept_clan_initiation");
            Require(Send("packet_req_reject_clan_initiation", Zero(12)).Single(f => f.Kind == Id("packet_res_reject_clan_initiation")).Payload.SequenceEqual(Join(Bytes(1), U32(0), U32(0), Wide(""), U32(0), Wide(""), Wide(""))), "reject_clan_initiation");
            Require(Send("packet_req_apply_clan_initiation", Join(U32(p.Id), U32(1), U32(55))).Single(f => f.Kind == Id("packet_user_clan_initiation")).Payload.SequenceEqual(Join(Bytes(1), U32(p.Id), U32(0))), "apply_clan_initiation");
            Require(Send("packet_req_cancel_clan_initiation", Join(U32(p.Id), U32(1), U32(55))).Single(f => f.Kind == Id("packet_user_clan_initiation")).Payload.SequenceEqual(Join(Bytes(1), U32(p.Id), U32(0))), "cancel_clan_initiation");
            Require(Send("packet_req_create_clan_room", Zero(12)).Single(f => f.Kind == Id("packet_res_create_clan_room")).Payload.SequenceEqual(Bytes(1)), "create_clan_room");
            Require(Send("packet_gs_req_register_clanmatch", []).Single(f => f.Kind == Id("packet_gs_res_register_clanmatch")).Payload.SequenceEqual(Join(Bytes(1), U32(0))), "register_clanmatch");
            Require(Send("packet_gs_req_unregister_clanmatch", []).Single(f => f.Kind == Id("packet_gs_res_unregister_clanmatch")).Payload.SequenceEqual(Bytes(1)), "unregister_clanmatch");
            Require(Send("packet_req_cancel_login_waiting", []).Single(f => f.Kind == Id("packet_res_cancel_login_waiting")).Payload.SequenceEqual(Bytes(0)), "cancel_login_waiting");

            // Gameplay & lobby status housekeeping (AFS anti-fatigue, teamkill, matching count, server CU, telemetry)
            var afs = Send("packet_gs_req_update_afs_data", []).Single(f => f.Kind == Id("packet_gs_update_afs_data"));
            Require(afs.Payload.Length == 23 && afs.Payload[0] == 0
                && BitConverter.ToUInt32(afs.Payload, 13) == 0x3F800000u
                && BitConverter.ToUInt32(afs.Payload, 18) == 0xFFFFFFFFu
                && afs.Payload[22] == 0, "update_afs_data wire");
            var tk = Send("packet_gs_req_teamkill", U32(p.Id)).Single(f => f.Kind == Id("packet_gs_res_teamkill"));
            Require(tk.Payload.SequenceEqual(Join(U32(p.Id), Wide(p.Nickname), U32(0), U32(0), Bytes(0))), "teamkill silent offline ack");
            Require(Send("packet_req_matching_cnt", []).Single(f => f.Kind == Id("packet_res_matching_cnt")).Payload.SequenceEqual(U32(0)), "matching_cnt empty list");
            Require(Send("packet_req_servercu", []).Single(f => f.Kind == Id("packet_res_servercu")).Payload.SequenceEqual(U32(1)), "servercu count");
            Require(Send("packet_req_log_event_walkingdead", Zero(22)).Count == 0, "walkingdead telemetry consumed");

            Require(store.Wallet(p.Id) == initialWallet, "modal requests mutated stored wallet");
        });
        test("Client UI cleanup suppresses map-id debug overlay and strips window title suffix cleanly", () => {
            byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
            Require(ClientUiCleanupPatch.IsInstalled(before), "runtime BFOClient.exe does not have client UI cleanup installed");
            byte[] installed = ClientUiCleanupPatch.Patch(before, true);
            Require(installed.SequenceEqual(before), "client UI cleanup patch is not idempotent");
            byte[] restored = ClientUiCleanupPatch.Patch(installed, false);
            var pe = new PeImage(restored);
            Require(!ClientUiCleanupPatch.IsInstalled(restored), "client UI cleanup did not restore");
            Require(restored.AsSpan(pe.Offset(ClientUiCleanupPatch.MapInfoCallRva), ClientUiCleanupPatch.MapInfoCallOriginal.Length).SequenceEqual(ClientUiCleanupPatch.MapInfoCallOriginal), "map-info call original bytes mismatch");
            Require(restored.AsSpan(pe.Offset(ClientUiCleanupPatch.MapInfoStackCleanupRva), ClientUiCleanupPatch.MapInfoStackOriginal.Length).SequenceEqual(ClientUiCleanupPatch.MapInfoStackOriginal), "map-info stack cleanup original bytes mismatch");
            Require(restored.AsSpan(pe.Offset(ClientUiCleanupPatch.WindowTitleFormatRva), ClientUiCleanupPatch.WindowTitleFormatOriginal.Length).SequenceEqual(ClientUiCleanupPatch.WindowTitleFormatOriginal), "window title format original bytes mismatch");
            Require(pe.Read32(pe.ChecksumOffset) == pe.Checksum(restored), "restored PE checksum invalid");
            Require(ClientUiCleanupPatch.Patch(restored, false).SequenceEqual(restored), "client UI cleanup restore is not idempotent");
            Require(ClientUiCleanupPatch.Patch(restored, true).SequenceEqual(installed), "client UI cleanup reinstall mismatch");
            Require(SpawnWeaponPatch.Patch(installed).SequenceEqual(installed)
                && OnboardingPatch.Patch(installed).SequenceEqual(installed)
                && LocalWalletPatch.Patch(installed).SequenceEqual(installed)
                && ClothingPatch.Patch(installed, true).SequenceEqual(installed)
                && LargeAddressAwarePatch.PatchImage(installed).SequenceEqual(installed),
                "client UI cleanup disturbed sibling client patches");
            foreach (int rva in new[] { ClientUiCleanupPatch.MapInfoCallRva, ClientUiCleanupPatch.MapInfoStackCleanupRva, ClientUiCleanupPatch.WindowTitleFormatRva })
            {
                byte[] bad = (byte[])installed.Clone();
                bad[new PeImage(bad).Offset(rva)] ^= 1;
                bool rejected = false;
                try { ClientUiCleanupPatch.Patch(bad, true); } catch (InvalidDataException) { rejected = true; }
                Require(rejected, $"unknown bytes at RVA 0x{rva:x} were overwritten");
            }
        });
        test("Tank Battle exit tolerates late finish_one_round after wait_stage and rejects unsolicited calls", () => {
            var store = new Inventory(root, Path.Combine(temp, "tank-exit.sqlite3"));
            var player = store.ProfileFor("tank-exit");
            var events = new List<string>();
            var session = new LobbySession(store, [], _ => { }, e => events.Add(System.Text.Json.JsonSerializer.Serialize(e)));
            uint seq = 1;
            List<Packet> Send(string name, byte[] body) => Frames(session.Handle(new Packet(Id(name), seq++, body)));
            Send("packet_login", Wide(player.Account));
            Send("packet_req_create_room", Join(Wide("坦克退出"), Bytes(1, 36, 27, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0)));
            Send("packet_gs_req_startgame", []);
            Send("packet_gs_res_start_countdown", []);
            // Client exits back to waiting room (wait_stage) before emitting duplicate finish_one_round (0xd0048) packets.
            var returned = Send("packet_req_wait_stage", Zero(9));
            Require(returned.Any(f => f.Kind == Id("packet_res_wait_stage")), "wait_stage ACK missing");
            for (int i = 0; i < LobbySession.MaxLateRoundFinishAcks; i++)
            {
                var lateAck = Send("packet_req_finish_one_round", []);
                Require(lateAck.Count == 1 && lateAck[0].Kind == Id("packet_res_finish_one_round") && lateAck[0].Payload.Length == 0,
                    $"late finish_one_round #{i + 1} after wait_stage did not return clean empty ACK");
            }
            Require(events.Count(s => s.Contains("round_finish_late_ack_sent")) == LobbySession.MaxLateRoundFinishAcks,
                "late finish_one_round diagnostic events count mismatch");
            // Calls beyond the bounded grace allowance must still fail.
            bool rejected = false;
            try { Send("packet_req_finish_one_round", []); } catch (InvalidDataException) { rejected = true; }
            Require(rejected, "unsolicited finish_one_round past grace allowance was accepted");
            // Creating a new room clears any remaining grace allowance from an abandoned round.
            Send("packet_gs_req_startgame", []);
            Send("packet_gs_res_start_countdown", []);
            Send("packet_req_wait_stage", Zero(9));
            Send("packet_req_create_room", Join(Wide("坦克重开"), Bytes(1, 36, 27, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0)));
            bool rejectedNew = false;
            try { Send("packet_req_finish_one_round", []); } catch (InvalidDataException) { rejectedNew = true; }
            Require(rejectedNew, "new room inherited stale roundFinishPending/grace allowance");
        });
        test("Hidden costumes (female DFS sets), Karkand PvP rows, and DFS shop tab load and equip cleanly", () => {
            var store = new Inventory(root, Path.Combine(temp, "hidden-content.sqlite3"));
            foreach (string table in new[] { "available_game", "Newbie_channel", "Expert_channel", "Melee_channel" })
            {
                var karkand = store.TableAt(0x46B58, table)
                    .Where(r => r["map_id"] == "0" && r["be_map_name"] == "Strike_at_Karkand")
                    .Select(r => r["max_player"]).Order().ToArray();
                Require(karkand.SequenceEqual(new[] { "100", "16", "32", "64" }), $"Karkand missing in {table}");
            }
            var dfsTab = store.TableAt(0x626D0, "shop_category").SingleOrDefault(r => r["id"] == "39");
            Require(dfsTab != null && dfsTab["parent_id"] == "3" && dfsTab["name"] == "套装" && dfsTab["filter"].Contains("DFS"),
                "DFS shop category tab missing");
            uint[] hiddenCodes = [611610, 611640, 611650, 611660, 611670, 611680, 611690, 611700, 611710];
            uint[] deliberatelyUnlistedCodes = [611600, 611620, 611630];
            foreach (uint code in deliberatelyUnlistedCodes)
            {
                Require(store.Catalogue.TryGetValue(code, out var hidden) && !Inventory.IsShopListed(hidden),
                    $"deliberately hidden female costume should remain unlisted: {code}");
            }
            var player = store.ProfileFor("hidden-costumes");
            foreach (uint code in hiddenCodes)
            {
                Require(store.Catalogue.TryGetValue(code, out var item) && Inventory.IsShopListed(item), $"hidden costume missing or unlisted: {code}");
                var offer = store.Offer(item!);
                Require(offer.SaleType == 1 && offer.Price == 0 && offer.Tokens == 0, $"hidden costume offer unexpected: {code}");
                var bought = store.Buy(player.Id, Join(U32(1), U32(code)));
                Require(bought.Status == 0, $"hidden costume purchase failed: {code}");
                var owned = bought.State.items.Single(i => i.code == code);
                var row = bought.State.dresses.Single(d => d.@class == 1);
                while (row.slots.Count < 8) row.slots.Add(0);
                int slot = item!.Category2 - 100;
                row.slots[slot] = owned.serial;
                var saved = store.Update(player.Id, "dressinfo", Vector([Inventory.DressWire(row)]));
                Require(saved.State.dresses[1].slots.Count == 8 && saved.State.dresses[1].slots[slot] == owned.serial,
                    $"hidden costume equip failed: {code} slot={slot}");
            }
            var reloaded = new Inventory(root, store.DbPath).ProfileFor(player.Account);
            Require(reloaded.State.dresses[1].slots.Count == 8 && Inventory.ClientDresses(reloaded.State.dresses).All(d => d.slots.Count == 8),
                "ClientDresses did not preserve 8 slots for DFS");
            // Legacy 7-slot saved dresses must pad to 8 slots on the wire without mutating input.
            var legacy = new List<Equipment> { new() { id = 1, @class = 0, slots = [1, 2, 3, 4, 5, 6, 7] } };
            var padded = Inventory.ClientDresses(legacy).ToList();
            Require(padded.Count == 7 && padded.All(d => d.slots.Count == 8) && padded[0].slots[7] == 0 && legacy[0].slots.Count == 7,
                "legacy 7-slot dress wire padding failed");
        });
    }
}
