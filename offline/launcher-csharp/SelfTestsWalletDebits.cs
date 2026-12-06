using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static void WalletDebitTests(string root, string temp, Action<string,Action> test)
    {
        var inv = new Inventory(root, Path.Combine(temp, "wallet-debits.sqlite3"));
        LocalCredit Debit(string currency, uint amount) => new(currency, amount, Guid.NewGuid().ToString("N"), "SUBTRACT");
        void Reject(Action action)
        { bool rejected = false; try { action(); } catch (Exception e) when (e is InvalidDataException or IOException) { rejected = true; } Require(rejected, "invalid debit accepted"); }
        uint Balance(WalletBalance wallet, string currency) => currency == "BP" ? wallet.Bp : currency == "CP" ? wallet.Cp : wallet.Tokens;
        test("Local deductions subtract each of BP CP tokens exactly and survive reconnect", () => {
            var player = inv.ProfileFor("debit-all"); var before = inv.Wallet(player.Id);
            foreach (string currency in new[] { "BP", "CP", "TOKENS" }) Require(!inv.Credit(player.Id, Debit(currency, 123)).Replayed, "new debit replay");
            var expected = new WalletBalance(before.Bp - 123, before.Cp - 123, before.Tokens - 123);
            Require(inv.Wallet(player.Id) == expected, "wrong debit balance");
            var relogin = new Inventory(root, inv.DbPath).ProfileFor(player.Account);
            Require(new WalletBalance(relogin.GameMoney, relogin.Cash, relogin.Tokens) == expected, "deduction lost on relogin");
            Require(inv.Wallet(inv.ProfileFor("debit-other").Id) == new WalletBalance(114514, 191980, 1314), "other profile changed");
        });
        test("Insufficient deductions leave all balances and receipt count unchanged for each currency", () => {
            var player = inv.ProfileFor("debit-insufficient"); var before = inv.Wallet(player.Id);
            inv.Credit(player.Id, Debit("BP", 1)); before = inv.Wallet(player.Id);
            using var db = new Database(inv.DbPath); string count = db.Query("SELECT COUNT(*) FROM local_wallet_credits")[0][0];
            foreach (string currency in new[] { "BP", "CP", "TOKENS" }) Reject(() => inv.Credit(player.Id, Debit(currency, Balance(before, currency) + 1)));
            Reject(() => inv.Credit(player.Id, Debit("BP", 0))); Reject(() => inv.Credit(player.Id, Debit("BP", 1) with { Operation = "unknown" }));
            Require(inv.Wallet(player.Id) == before && db.Query("SELECT COUNT(*) FROM local_wallet_credits")[0][0] == count, "failed debit changed wallet/receipt");
        });
        test("Deducting the exact balance reaches zero without unsigned underflow or negative wallets", () => {
            var player = inv.ProfileFor("debit-zero");
            foreach (string currency in new[] { "BP", "CP", "TOKENS" }) inv.Credit(player.Id, Debit(currency, Balance(inv.Wallet(player.Id), currency)));
            Require(inv.Wallet(player.Id) == new WalletBalance(0, 0, 0), "exact debit did not reach zero");
            foreach (string currency in new[] { "BP", "CP", "TOKENS" }) Reject(() => inv.Credit(player.Id, Debit(currency, 1)));
            Require(inv.Wallet(player.Id) == new WalletBalance(0, 0, 0), "underflow wrapped wallet");
        });
        test("Concurrent retries deduct once and the same receipt cannot switch operation amount or currency", () => {
            var player = inv.ProfileFor("debit-duplicate"); var before = inv.Wallet(player.Id); var request = Debit("CP", 100);
            var results = new CreditResult[2]; Parallel.For(0, 2, i => results[i] = new Inventory(root, inv.DbPath).Credit(player.Id, request));
            Require(results.Count(r => r.Replayed) == 1 && inv.Wallet(player.Id).Cp == before.Cp - 100, "debit duplicate");
            Reject(() => inv.Credit(player.Id, request with { Operation = "ADD" })); Reject(() => inv.Credit(player.Id, request with { Amount = 101 })); Reject(() => inv.Credit(player.Id, request with { Currency = "BP" }));
            Require(inv.Credit(player.Id, request).Replayed && inv.Wallet(player.Id).Cp == before.Cp - 100, "changed receipt debited again");
            var credit = new LocalCredit("BP", 1, Guid.NewGuid().ToString("N")); inv.Credit(player.Id, credit);
            Reject(() => inv.Credit(player.Id, credit with { Operation = "SUBTRACT" }));
        });
        test("Concurrent distinct deductions serialize against the authoritative balance and never overdraw", () => {
            var player = inv.ProfileFor("debit-race"); var success = new bool[2];
            Parallel.For(0, 2, i => { try { new Inventory(root, inv.DbPath).Credit(player.Id, Debit("BP", 100000)); success[i] = true; } catch (InvalidDataException) { } });
            Require(success.Count(value => value) == 1 && inv.Wallet(player.Id).Bp == 14514, "racing debits overdrew wallet");
        });
        test("Debit receipt write failure rolls back the full subtraction and leaves the receipt reusable", () => {
            var player = inv.ProfileFor("debit-rollback"); var before = inv.Wallet(player.Id); var request = Debit("TOKENS", 100);
            using var db = new Database(inv.DbPath);
            db.Query("CREATE TRIGGER debit_failure BEFORE INSERT ON local_wallet_credits WHEN NEW.operation='SUBTRACT' BEGIN SELECT RAISE(ABORT,'debit fixture'); END");
            Reject(() => inv.Credit(player.Id, request)); Require(inv.Wallet(player.Id) == before, "partial debit persisted");
            db.Query("DROP TRIGGER debit_failure"); Require(!inv.Credit(player.Id, request).Replayed && inv.Wallet(player.Id).Tokens == before.Tokens - 100, "rollback receipt consumed");
        });
        test("Legacy add-only receipt migration labels old rows ADD without reapplying or resetting money", () => {
            var legacy = new Inventory(root, Path.Combine(temp, "wallet-old-credit-schema.sqlite3")); var player = legacy.ProfileFor("legacy-credit");
            string receipt = Guid.NewGuid().ToString("N");
            using var db = new Database(legacy.DbPath);
            db.Query("CREATE TABLE local_wallet_credits (profile_id INTEGER NOT NULL, receipt TEXT NOT NULL, currency TEXT NOT NULL, amount INTEGER NOT NULL, created INTEGER NOT NULL, PRIMARY KEY(profile_id,receipt))");
            db.Query("INSERT INTO local_wallet_credits VALUES(?,?,'BP',50,1)", player.Id, receipt);
            db.Query("UPDATE local_wallet SET game_money=114564 WHERE profile_id=?", player.Id);
            var old = new LocalCredit("BP", 50, receipt); Require(legacy.Credit(player.Id, old).Replayed && legacy.Wallet(player.Id).Bp == 114564, "migration reapplied credit");
            Reject(() => legacy.Credit(player.Id, old with { Operation = "SUBTRACT" }));
            legacy.Credit(player.Id, Debit("BP", 25)); Require(legacy.Wallet(player.Id).Bp == 114539, "migrated debit failed");
            Require(db.Query("SELECT operation FROM local_wallet_credits WHERE receipt=?", receipt).Single()[0] == "ADD", "old receipt operation");
            Require(db.Query("PRAGMA table_info(local_wallet_credits)").Count(r => r[1] == "operation") == 1, "duplicate migration column");
        });
        test("Deduction queued through the session refreshes native packets and retry forms preserve subtraction", () => {
            var player = inv.ProfileFor("debit-session"); var session = new LobbySession(inv, new(), _ => { }); session.Handle(new(Id("packet_login"), 1, Wide(player.Account)));
            var request = Debit("CP", 321); var before = inv.Wallet(player.Id);
            var pending = session.QueueCredit(session.LocalWalletIdentity!.Session, request); Require(!pending.IsCompleted && inv.Wallet(player.Id) == before, "debit executed on wrong thread");
            byte[] packets = session.Pulse(); Require(pending.IsCompleted && pending.Result.Balance.Cp == before.Cp - 321, "queued debit");
            var kinds = new List<uint>(); for (int at = 0; at < packets.Length;) { int size = (int)BitConverter.ToUInt32(packets, at) + 20; kinds.Add(Decode(Platform.Slice(packets, at, size)).Kind); at += size; }
            Require(kinds.Contains(Id("packet_res_pmangcash")) && kinds.Contains(Id("packet_res_update_myinfo")), "native debit refresh via update_myinfo");
            string page = LocalWalletServer.Page(session.LocalWalletIdentity, "重试", request);
            Require(page.Contains("value='SUBTRACT' selected") && page.Contains("value='CP' selected") && page.Contains("value='321'") && page.Contains(request.Receipt), "debit retry reset to ADD");
            session.Close();
        });
    }
}
