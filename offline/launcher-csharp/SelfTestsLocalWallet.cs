using System.Net;
using System.Text;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static void LocalWalletTests(string root, string temp, Action<string,Action> test)
    {
        var inv = new Inventory(root, Path.Combine(temp, "local-credit.sqlite3")); var player = inv.ProfileFor("local-credit");
        LocalCredit Credit(string currency, uint amount) => new(currency, amount, Guid.NewGuid().ToString("N"));
        void Rejected(Action action)
        { bool rejected = false; try { action(); } catch (Exception e) when (e is InvalidDataException or IOException) { rejected = true; } Require(rejected, "credit was not rejected"); }
        test("Local credit adds each of three currencies exactly and persists across relogin", () => {
            var before = inv.Wallet(player.Id);
            foreach (string currency in new[] { "BP", "CP", "TOKENS" }) Require(!inv.Credit(player.Id, Credit(currency, 123)).Replayed, "new credit replay");
            var actual = inv.Wallet(player.Id); Require(actual == new WalletBalance(before.Bp + 123, before.Cp + 123, before.Tokens + 123), "credit amount");
            var next = new Inventory(root, inv.DbPath).ProfileFor(player.Account); Require(new WalletBalance(next.GameMoney, next.Cash, next.Tokens) == actual, "relogin refill/loss");
        });
        test("Local credit receipt retries and simultaneous duplicates never double credit", () => {
            var before = inv.Wallet(player.Id); var request = Credit("BP", 100);
            var results = new CreditResult[2]; Parallel.For(0, 2, i => results[i] = new Inventory(root, inv.DbPath).Credit(player.Id, request));
            Require(results.Count(r => r.Replayed) == 1 && inv.Wallet(player.Id).Bp == before.Bp + 100, "duplicate credit");
            Rejected(() => inv.Credit(player.Id, request with { Amount = 101 }));
            Rejected(() => inv.Credit(player.Id, request with { Currency = "CP" }));
            Require(inv.Credit(player.Id, request).Replayed && inv.Wallet(player.Id).Bp == before.Bp + 100, "retry changed wallet");
        });
        test("Local credit rejects zero unknown currency bad receipts missing profiles and overflow", () => {
            var before = inv.Wallet(player.Id);
            Rejected(() => inv.Credit(player.Id, Credit("BP", 0)));
            Rejected(() => inv.Credit(player.Id, Credit("cash", 1)));
            Rejected(() => inv.Credit(player.Id, new("BP", 1, "arbitrary")));
            Rejected(() => inv.Credit(uint.MaxValue, Credit("BP", 1)));
            foreach (string currency in new[] { "BP", "CP", "TOKENS" }) Rejected(() => inv.Credit(player.Id, Credit(currency, uint.MaxValue)));
            Require(inv.Wallet(player.Id) == before, "invalid credit mutated wallet");
        });
        test("Credit receipt insert failure rolls back the wallet mutation", () => {
            var before = inv.Wallet(player.Id); var request = Credit("CP", 91);
            using var db = new Database(inv.DbPath);
            db.Query("CREATE TRIGGER credit_failure BEFORE INSERT ON local_wallet_credits BEGIN SELECT RAISE(ABORT,'credit fixture'); END");
            Rejected(() => inv.Credit(player.Id, request)); Require(inv.Wallet(player.Id) == before, "partial credit");
            db.Query("DROP TRIGGER credit_failure"); Require(!inv.Credit(player.Id, request).Replayed && inv.Wallet(player.Id).Cp == before.Cp + 91, "failed credit receipt persisted");
        });
        test("Local credit reaches uint32 wallet boundary exactly and receipts replay the current authoritative balance", () => {
            var boundary = inv.ProfileFor("credit-boundary");
            using var db = new Database(inv.DbPath);
            db.Query("UPDATE local_wallet SET game_money=0 WHERE profile_id=?", boundary.Id);
            var request = Credit("BP", uint.MaxValue);
            Require(inv.Credit(boundary.Id, request).Balance.Bp == uint.MaxValue, "exact uint boundary");
            Rejected(() => inv.Credit(boundary.Id, Credit("BP", 1)));
            db.Query("UPDATE local_wallet SET game_money=42 WHERE profile_id=?", boundary.Id);
            Require(inv.Credit(boundary.Id, request).Replayed && inv.Credit(boundary.Id, request).Balance.Bp == 42, "receipt overwrote later spending");
        });
        test("Gameplay additions and deductions survive later payroll XP checkpoints and safely defer character refresh", () => {
            ulong now = 0;
            var changed = inv.ProfileFor("credit-during-map"); var control = inv.ProfileFor("credit-map-control");
            var sessions = new[] { new LobbySession(inv, new(), _ => { }, clock: () => now), new LobbySession(inv, new(), _ => { }, clock: () => now) };
            void Handle(LobbySession lobby, string name, byte[] data) => lobby.Handle(new(Id(name), 1, data));
            for (int i = 0; i < 2; i++)
            {
                var lobby = sessions[i]; Handle(lobby, "packet_login", Wide(i == 0 ? changed.Account : control.Account));
                Handle(lobby, "packet_req_create_room", Join(Wide("加款测试"), Bytes(2, 1, 1, 0, 0, 16, 0, 0, 0, 1), Wide(""), U16(200), U16(600), Bytes(1, 0)));
                Handle(lobby, "packet_gs_req_startgame", []); Handle(lobby, "packet_gs_res_start_countdown", []); Handle(lobby, "packet_req_user_loadcomplete", []);
            }
            now = 30;
            foreach (string currency in new[] { "BP", "CP", "TOKENS" })
            {
                var pending = sessions[0].QueueCredit(sessions[0].LocalWalletIdentity!.Session, Credit(currency, 5000));
                byte[] response = sessions[0].Pulse(); Require(pending.IsCompleted && Decode(response).Kind == Id("packet_res_pmangcash"), "unsafe in-map character refresh");
                var debit = sessions[0].QueueCredit(sessions[0].LocalWalletIdentity!.Session, Credit(currency, 4000) with { Operation = "SUBTRACT" });
                response = sessions[0].Pulse(); Require(debit.IsCompleted && Decode(response).Kind == Id("packet_res_pmangcash"), "unsafe in-map debit refresh");
            }
            sessions[1].Pulse(); now = 2000;
            for (int i = 0; i < 2; i++) { sessions[i].Pulse(); Handle(sessions[i], "packet_req_finish_one_round", []); sessions[i].Close(); }
            var actual = inv.Wallet(changed.Id); var baseline = inv.Wallet(control.Id);
            Require(actual == new WalletBalance(baseline.Bp + 1000, baseline.Cp + 1000, baseline.Tokens + 1000), "later checkpoint overwrote adjustment");
            Require(inv.Progression(changed.Id).Experience == inv.Progression(control.Id).Experience && inv.Economy(changed.Id).Attendance == inv.Economy(control.Id).Attendance, "credit changed progression");
        });
        var session = new LobbySession(inv, new(), _ => { });
        session.Handle(new(Id("packet_login"), 1, Wide(player.Account)));
        test("Local wallet queue executes on session pulse and emits native cash and character packets", () => {
            var identity = session.LocalWalletIdentity!; Require(identity != null, "missing login identity"); var before = inv.Wallet(player.Id);
            var pending = session.QueueCredit(identity!.Session, Credit("TOKENS", 71)); Require(!pending.IsCompleted, "web thread mutated wallet");
            byte[] packets = session.Pulse(); Require(pending.IsCompleted && pending.Result.Balance.Tokens == before.Tokens + 71, "pulse credit");
            var kinds = new List<uint>(); int at = 0;
            while (at < packets.Length) { int size = (int)BitConverter.ToUInt32(packets, at) + 20; kinds.Add(Decode(Platform.Slice(packets, at, size)).Kind); at += size; }
            Require(kinds.Contains(Id("packet_res_pmangcash")) && kinds.Contains(Id("packet_res_update_myinfo")), "missing native wallet refresh via update_myinfo");
            Rejected(() => session.QueueCredit("stale", Credit("BP", 1)));
        });
        test("Local wallet HTML and HTTP form reject cross origin duplicate fields and expired sessions", () => {
            var server = new LocalWalletServer(() => session);
            var identity = session.LocalWalletIdentity!;
            var headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "127.0.0.1:4501", ["Origin"] = LocalWalletServer.Origin, ["Content-Type"] = "application/x-www-form-urlencoded" };
            string form = "session=" + identity.Session + "&receipt=" + Guid.NewGuid().ToString("N") + "&operation=ADD&currency=CP&amount=123";
            var request = new LocalWalletServer.Request("POST", "/wallet", headers, form);
            var response = server.Respond(request);
            Require(!response.IsCompleted, "HTTP credit not queued"); session.Pulse(); Require(response.GetAwaiter().GetResult().Status == 200, "HTTP credit failed");
            var before = inv.Wallet(player.Id); var repeat = server.Respond(request); session.Pulse();
            Require(repeat.GetAwaiter().GetResult().Body.Contains("未重复执行") && inv.Wallet(player.Id) == before, "HTTP repeat credit");
            headers["Origin"] = "https://example.invalid"; Require(server.Respond(request).Result.Status == 403, "CSRF");
            headers["Origin"] = LocalWalletServer.Origin; headers["Host"] = "localhost:4501"; Require(server.Respond(request).Result.Status == 403, "Host rebinding");
            headers["Host"] = "127.0.0.1:4501"; headers["Sec-Fetch-Site"] = "cross-site"; Require(server.Respond(request).Result.Status == 403, "cross site");
            headers.Remove("Sec-Fetch-Site"); Require(server.Respond(request with { Body = form.Replace(identity.Session, "expired") }).Result.Status == 409, "expired capability");
            Rejected(() => LocalWalletServer.Form(form + "&amount=1"));
            Require(LocalWalletServer.Page(identity with { Name = "<script>bad</script>" }).Contains("&lt;script&gt;"), "HTML escaping");
            Require(inv.Wallet(player.Id) == before, "rejected HTTP request credited");
        });
        test("Local HTTP parser bounds payload rejects duplicate lengths chunking and malformed requests", () => {
            string Header(string extra) => "POST /wallet HTTP/1.1\r\nHost: 127.0.0.1:4501\r\n" + extra + "\r\n";
            LocalWalletServer.Request Parse(string text) { using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text)); return LocalWalletServer.Read(stream).GetAwaiter().GetResult(); }
            Require(Parse(Header("Content-Length: 3\r\n") + "a=b").Body == "a=b", "HTTP body");
            Rejected(() => Parse(Header("Content-Length: 1\r\ncontent-length: 2\r\n") + "xx"));
            Rejected(() => Parse(Header("Transfer-Encoding: chunked\r\n")));
            Rejected(() => Parse(Header("Content-Length: 1025\r\n")));
            Rejected(() => Parse(Header("Content-Length: -1\r\n")));
            Rejected(() => Parse(Header("Content-Length: 3\r\n") + "x"));
        });
        test("Closed game sessions cancel pending local credits without touching the save", () => {
            var before = inv.Wallet(player.Id); var pending = session.QueueCredit(session.LocalWalletIdentity!.Session, Credit("BP", 19));
            session.Close(); Require(pending.IsFaulted && session.LocalWalletIdentity == null && inv.Wallet(player.Id) == before, "logout credit leakage");
            Rejected(() => session.QueueCredit("closed", Credit("BP", 19)));
        });
        test("Native recharge patch is relocatable idempotent and preserves all pre-existing code sections", () => {
            var before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe")); var after = LocalWalletPatch.Patch(before); var pe = new PeImage(before);
            Require(LocalWalletPatch.Patch(after).SequenceEqual(after), "patch not idempotent");
            if (!before.SequenceEqual(after))
            {
                int hook = pe.Offset(LocalWalletPatch.Hook), checksum = pe.ChecksumOffset;
                // The only existing-code changes are SIX hook bytes. Original
                // resource data and all older custom-kit/training patches survive.
                for (int i = (int)pe.Read32((int)pe.Read32(60) + 24 + 60); i < before.Length; i++)
                    Require(i >= hook && i < hook + 6 || before[i] == after[i], "unrelated client byte changed");
                Require(after.Length - before.Length <= 8192, "native patch unexpectedly large");
            }
            var corrupt = (byte[])before.Clone(); corrupt[pe.Offset(0x65DA0)] ^= 1;
            Rejected(() => LocalWalletPatch.Patch(corrupt));
        });
    }
}
