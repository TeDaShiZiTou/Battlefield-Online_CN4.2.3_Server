using System.Net;
using System.Text;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    internal static object LocalWalletHttp(string root)
    {
        // Real HTTP transport with an isolated SQLite profile and a synthetic
        // session loop. NOT evidence that the game button has been clicked.
        string temp = Path.Combine(Path.GetTempPath(), "bfo-wallet-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var inv = new Inventory(root, Path.Combine(temp, "wallet.sqlite3")); var player = inv.ProfileFor("http-isolated");
            var session = new LobbySession(inv, new(), _ => { }); session.Handle(new(Id("packet_login"), 1, Wide(player.Account)));
            var identity = session.LocalWalletIdentity!; var before = inv.Wallet(player.Id);
            var stop = new CancellationTokenSource(); var server = new LocalWalletServer(() => session); Task pump = Task.CompletedTask;
            var cases = new List<string>();
            (int Status, string Body) Request(string method, string body = "", string origin = LocalWalletServer.Origin)
            {
                var request = (HttpWebRequest)WebRequest.Create(LocalWalletServer.Address); request.Method = method;
                request.Proxy = null; request.Timeout = 12000; request.KeepAlive = false;
                if (method == "POST")
                {
                    request.ContentType = "application/x-www-form-urlencoded"; request.Headers["Origin"] = origin;
                    byte[] data = Encoding.UTF8.GetBytes(body); request.ContentLength = data.Length;
                    using var stream = request.GetRequestStream(); stream.Write(data, 0, data.Length);
                }
                HttpWebResponse response;
                try { response = (HttpWebResponse)request.GetResponse(); }
                catch (WebException error) when (error.Response is HttpWebResponse) { response = (HttpWebResponse)error.Response; }
                using (response)
                using (var text = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    Require(response.Headers["Cache-Control"] == "no-store" && response.Headers["X-Frame-Options"] == "DENY", "HTTP response protections");
                    return ((int)response.StatusCode, text.ReadToEnd());
                }
            }
            try
            {
                server.Start();
                pump = Task.Run(async () => { while (!stop.IsCancellationRequested) { session.Pulse(); await Task.Delay(10); } });
                var page = Request("GET"); Require(page.Status == 200 && page.Body.Contains("BP 游戏币") && page.Body.Contains("CP 点券") && page.Body.Contains("代币") && page.Body.Contains("value='SUBTRACT'") && page.Body.Contains("增加货币") && page.Body.Contains("扣除货币"), "real GET"); cases.Add("Loopback GET exposes three currencies and ADD/SUBTRACT without mutating save");
                string receipt = Guid.NewGuid().ToString("N");
                string Form(string currency, uint amount, string id, string operation = "ADD") => "session=" + identity.Session + "&receipt=" + id + "&operation=" + operation + "&currency=" + currency + "&amount=" + amount;
                string bp = Form("BP", 321, receipt);
                Require(Request("POST", bp).Status == 200 && inv.Wallet(player.Id).Bp == before.Bp + 321, "real BP credit");
                Require(Request("POST", bp).Body.Contains("未重复执行") && inv.Wallet(player.Id).Bp == before.Bp + 321, "real repeat"); cases.Add("Real POST BP credit and retry receipt are exact and idempotent");
                Require(Request("POST", Form("CP", 654, Guid.NewGuid().ToString("N"))).Status == 200, "real CP");
                Require(Request("POST", Form("TOKENS", 987, Guid.NewGuid().ToString("N"))).Status == 200, "real tokens");
                var expected = new WalletBalance(before.Bp + 321, before.Cp + 654, before.Tokens + 987); Require(inv.Wallet(player.Id) == expected, "real three balances"); cases.Add("CP and token POSTs persist exact increases");
                foreach (var item in new[] { ("BP", 21u), ("CP", 54u), ("TOKENS", 87u) })
                {
                    string debit = Form(item.Item1, item.Item2, Guid.NewGuid().ToString("N"), "SUBTRACT");
                    var response = Request("POST", debit); Require(response.Status == 200 && response.Body.Contains("扣除成功"), "real deduction");
                    var once = inv.Wallet(player.Id); Require(Request("POST", debit).Body.Contains("未重复执行") && inv.Wallet(player.Id) == once, "real double deduction");
                }
                expected = new(before.Bp + 300, before.Cp + 600, before.Tokens + 900); Require(inv.Wallet(player.Id) == expected, "real debit balances"); cases.Add("Real SUBTRACT POSTs for all currencies persist exact deductions and retries never double deduct");
                var insufficient = Request("POST", Form("TOKENS", uint.MaxValue, Guid.NewGuid().ToString("N"), "SUBTRACT"));
                Require(insufficient.Status == 400 && insufficient.Body.Contains("余额不足") && insufficient.Body.Contains("value='SUBTRACT' selected") && insufficient.Body.Contains("value='TOKENS' selected"), "real insufficient deduction/retry form");
                Require(Request("POST", bp.Replace("operation=ADD", "operation=SUBTRACT")).Status == 400 && inv.Wallet(player.Id) == expected, "real receipt changed direction"); cases.Add("Insufficient deductions preserve balances and retry selections; receipt direction changes are rejected");
                Require(Request("POST", Form("BP", 1, Guid.NewGuid().ToString("N"), "invalid")).Status == 400, "invalid operation");
                Require(Request("POST", bp.Replace("&operation=ADD", "")).Status == 400 && inv.Wallet(player.Id) == expected, "missing operation"); cases.Add("Unknown or missing adjustment operation cannot mutate money");
                Require(Request("POST", bp, "https://example.invalid").Status == 403, "real CSRF");
                Require(Request("POST", bp.Replace("amount=321", "amount=-1")).Status == 400, "real invalid amount");
                Require(inv.Wallet(player.Id) == expected, "real rejected mutation"); cases.Add("Cross-origin and invalid POSTs cannot change the wallet");
                stop.Cancel(); pump.GetAwaiter().GetResult(); session.Close();
                Require(Request("GET").Body.Contains("请先登录游戏"), "disconnected page"); cases.Add("Disconnected session does not expose an active credit form");
                var persisted = new Inventory(root, inv.DbPath).ProfileFor(player.Account); Require(new WalletBalance(persisted.GameMoney, persisted.Cash, persisted.Tokens) == expected, "real persistence");
                return new { success = true, count = cases.Count, tests = cases, implementation = "C#", loopback_http_tested = true,
                    native_game_click_tested = false, game_started = false, isolated_test_service_started = true, test_service_stopped = true, production_save_modified = false };
            }
            finally
            {
                stop.Cancel(); pump.GetAwaiter().GetResult(); session.Close(); server.DisposeAsync().AsTask().GetAwaiter().GetResult(); stop.Dispose();
            }
        }
        finally { Directory.Delete(temp, true); }
    }
}
