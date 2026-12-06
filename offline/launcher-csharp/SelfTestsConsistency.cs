using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed record ConsistencyReport(bool success, int count, int failed, object[] tests)
{
    public bool game_started => false;
    public bool service_started => false;
    public bool production_save_modified => false;
}

internal static partial class SelfTests
{
    public static ConsistencyReport Consistency(string root)
    {
        var results = new List<object>(); int failed = 0;
        var temp = Path.Combine(Path.GetTempPath(), "bfo-consistency-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            ConsistencyTests(root, temp, (name, action) => {
                try { action(); results.Add(new { name, success = true }); }
                catch (Exception e) { failed++; results.Add(new { name, success = false, error = e.ToString() }); }
            });
            return new(failed == 0, results.Count, failed, results.ToArray());
        }
        finally { Directory.Delete(temp, true); }
    }

    private static void ConsistencyTests(string root, string temp, Action<string, Action> test)
    {
        test("Game naming preserves exact account identity, even when a trimmed sibling exists", () => {
            var inv = new Inventory(root, Path.Combine(temp, "exact-name.sqlite3"));
            var exact = inv.ProfileFor(" padded-account ", promptForNew: true);
            var sibling = inv.ProfileFor("padded-account");
            uint serial = inv.Buy(exact.Id, Join(U32(1), U32(100040))).State.items.Single(i => i.code == 100040).serial;
            var before = inv.ProfileFor(exact.Account); string equipment = JsonSerializer.Serialize(before.State);
            var session = new LobbySession(inv, [], _ => { });
            session.Handle(new Packet(Id("packet_login"), 1, Wide(exact.Account)));
            var replies = Frames(session.Handle(new Packet(Id("packet_req_register_user"), 2, Wide("原账号角色"))));
            var ack = new Reader(replies.Single(p => p.Kind == Id("packet_res_register_user")).Payload);
            Require(ack.Wide() == "原账号角色" && ack.UInt() == exact.Id && ack.Byte() == 0, "registration switched accounts");
            var after = inv.ProfileFor(exact.Account); var other = inv.ProfileFor(sibling.Account);
            Require(after.Id == exact.Id && after.Account == exact.Account && after.Nickname == "原账号角色" && !after.NeedsNickname, "original character still pending");
            Require(other.Id == sibling.Id && other.Nickname == sibling.Nickname, "trimmed sibling renamed");
            Require(after.GameMoney == before.GameMoney && after.Cash == before.Cash && after.Tokens == before.Tokens && JsonSerializer.Serialize(after.State) == equipment && after.State.items.Any(i => i.serial == serial), "rename changed wallet/equipment");
            using var db = new Database(inv.DbPath);
            Require(db.Query("SELECT COUNT(*) FROM profiles").Single()[0] == "2", "extra account created");
            session.Close();
        });
        test("A padded new account is named without creating an unsolicited trimmed account or second grant", () => {
            var inv = new Inventory(root, Path.Combine(temp, "single-padded-name.sqlite3"));
            var p = inv.ProfileFor(" 新玩家 ", promptForNew: true);
            var named = inv.SetNickname(p.Account, "完整角色");
            Require(named.Id == p.Id && named.Account == p.Account && !named.NeedsNickname, "account identity changed");
            using var db = new Database(inv.DbPath);
            Require(db.Query("SELECT COUNT(*) FROM profiles").Single()[0] == "1" && db.Query("SELECT COUNT(*) FROM local_wallet").Single()[0] == "1", "rename auto-registered another account");
            Require(named.GameMoney == 114514 && named.Cash == 191980 && named.Tokens == 1314, "new account grants changed");
        });
        test("Rejected duplicate nickname preserves the pending character and both wallets", () => {
            var inv = new Inventory(root, Path.Combine(temp, "duplicate-name.sqlite3"));
            var a = inv.SetNickname("nickname-a", "唯一角色"); var b = inv.ProfileFor("nickname-b", promptForNew: true);
            var session = new LobbySession(inv, [], _ => { }); session.Handle(new Packet(Id("packet_login"), 1, Wide(b.Account)));
            var reply = Decode(session.Handle(new Packet(Id("packet_req_register_user"), 2, Wide(a.Nickname))));
            var r = new Reader(reply.Payload); r.Wide(); Require(r.UInt() == b.Id && r.Byte() == 105, "duplicate nickname status");
            var after = inv.ProfileFor(b.Account);
            Require(after.NeedsNickname && after.Nickname == b.Nickname && after.GameMoney == b.GameMoney && inv.ProfileFor(a.Account).Nickname == a.Nickname, "failed registration partially committed");
            session.Close();
        });
        test("Concurrent nickname claims yield one owner, with no cleared pending state on the loser", () => {
            var inv = new Inventory(root, Path.Combine(temp, "parallel-name.sqlite3"));
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var a = inv.ProfileFor("parallel-a-" + attempt, promptForNew: true);
                var b = inv.ProfileFor("parallel-b-" + attempt, promptForNew: true);
                string name = "并发角色" + attempt; int successes = 0;
                using var ready = new CountdownEvent(2); using var start = new ManualResetEventSlim();
                Task Claim(Profile p) => Task.Run(() => { ready.Signal(); start.Wait();
                    try { new Inventory(root, inv.DbPath).SetNickname(p.Account, name); Interlocked.Increment(ref successes); }
                    catch (InvalidDataException) { }
                });
                Task first = Claim(a), second = Claim(b); ready.Wait(); start.Set(); Task.WaitAll(first, second);
                using var db = new Database(inv.DbPath);
                Require(successes == 1 && db.Query("SELECT COUNT(*) FROM profiles WHERE nickname=?", name).Single()[0] == "1", "duplicate nickname committed concurrently");
                Require(new[] { inv.ProfileFor(a.Account), inv.ProfileFor(b.Account) }.Count(p => p.NeedsNickname) == 1, "loser lost character creation state");
            }
        });
        test("Nickname storage failure rolls back the character name and pending state together", () => {
            var inv = new Inventory(root, Path.Combine(temp, "name-rollback.sqlite3")); var p = inv.ProfileFor("name-rollback", true);
            using (var db = new Database(inv.DbPath)) db.Query("CREATE TRIGGER fail_naming BEFORE INSERT ON local_character_setup BEGIN SELECT RAISE(ABORT,'injected naming failure'); END");
            bool failed = false; try { inv.SetNickname(p.Account, "不应保存"); } catch (IOException) { failed = true; }
            var after = inv.ProfileFor(p.Account);
            Require(failed && after.Nickname == p.Nickname && after.NeedsNickname && after.GameMoney == p.GameMoney, "partial naming transaction");
        });
        test("Reactivating a previously opened package publishes CURRENT enchant cards and grade", () => {
            var inv = new Inventory(root, Path.Combine(temp, "package-current.sqlite3")); var p = inv.ProfileFor("package-current");
            var bought = inv.Buy(p.Id, Join(U32(1), U32(920020)));
            Require(bought.Status == 0, "package purchase"); var weapon = bought.State.items.Single(i => i.code == 100190);
            uint source;
            using (var db = new Database(inv.DbPath)) source = uint.Parse(db.Query("SELECT source_serial FROM local_package_receipts WHERE profile_id=? AND item_code=920020", p.Id).Single()[0]);
            var coupon = inv.Buy(p.Id, Join(U32(1), U32(830020))).State.items.Single(i => i.code == 830020);
            var enchantSession = new EnchantSession(); inv.UseCoupon(p.Id, Join(U32(coupon.serial), U32(1)), enchantSession);
            Require(inv.Enchant(p.Id, Join(U32(weapon.serial), U32(2)), enchantSession, n => n - 1).Status == 1, "package weapon enchant");
            var current = inv.StateFor(p.Id).items.Single(i => i.serial == weapon.serial);
            Require(current.enchant.Length == 5 && current.grade == 5, "enchant fixture");
            string before = JsonSerializer.Serialize(inv.StateFor(p.Id)); var wallet = inv.Wallet(p.Id);
            var opened = new Inventory(root, inv.DbPath).OpenItem(p.Id, U32(source));
            byte[] expected = Join(U32(p.Id), U32(source), U32(0), U32(wallet.Bp), Bytes(0), Vector(new[] { inv.InvenItem(current) }));
            Require(opened.Status == 0 && opened.Body.SequenceEqual(expected), "package receipt rolled back the client enchant view");
            Require(JsonSerializer.Serialize(inv.StateFor(p.Id)) == before && inv.Wallet(p.Id) == wallet, "replay changed authoritative state");
            Require(opened.Body.SequenceEqual(inv.OpenItem(p.Id, Join(U32(source), Zero(4))).Body), "stable replay changed");
        });
        test("Package activation does not resurrect a reward absent from current inventory", () => {
            var inv = new Inventory(root, Path.Combine(temp, "package-missing.sqlite3")); var p = inv.ProfileFor("package-missing");
            var bought = inv.Buy(p.Id, Join(U32(1), U32(920020))); var weapon = bought.State.items.Single(i => i.code == 100190);
            uint source;
            using (var db = new Database(inv.DbPath)) {
                source = uint.Parse(db.Query("SELECT source_serial FROM local_package_receipts WHERE profile_id=?", p.Id).Single()[0]);
                // Simulate a historical depleted/removed reward without changing
                // any shipped package policy or the real player's inventory.
                db.Query("INSERT OR REPLACE INTO local_item_state VALUES(?,?,0,'[]',0)", p.Id, weapon.serial);
            }
            var opened = inv.OpenItem(p.Id, U32(source));
            Require(opened.Status == 0 && BitConverter.ToUInt32(opened.Body, 17) == 0 && !opened.State.items.Any(i => i.serial == weapon.serial), "old receipt published phantom stock");
            var other = inv.ProfileFor("package-other"); Require(inv.OpenItem(other.Id, U32(source)).Status != 0, "cross-account receipt");
        });
    }
}
