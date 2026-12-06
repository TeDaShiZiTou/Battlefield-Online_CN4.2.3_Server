using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BfoOffline;

// Tiny loopback-only HTTP endpoint; no HTTP.sys URL ACL, framework web host,
// external assets, outbound requests, payment provider or extra runtime.
internal sealed class LocalWalletServer : IAsyncDisposable
{
    internal const int Port = 4501;
    internal const string Origin = "http://127.0.0.1:4501";
    internal const string Address = Origin + "/wallet";
    private readonly TcpListener listener = new(IPAddress.Loopback, Port);
    private readonly CancellationTokenSource stop = new();
    private readonly Func<LobbySession?> current;
    private Task worker = Task.CompletedTask;
    internal LocalWalletServer(Func<LobbySession?> current) { this.current = current; }
    internal void Start()
    {
        listener.ExclusiveAddressUse = true; listener.Start(4); worker = Run();
    }
    private async Task Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await Platform.Accept(listener, stop.Token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                deadline.CancelAfter(12000);
                using var close = deadline.Token.Register(client.Close);
                try { await Serve(client.GetStream()); }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
            }
        }
        catch (Exception e) when (stop.IsCancellationRequested && e is SocketException or ObjectDisposedException or OperationCanceledException) { }
    }
    internal sealed record Request(string Method, string Path, Dictionary<string,string> Headers, string Body);
    internal static async Task<Request> Read(Stream stream)
    {
        var header = new List<byte>(); var one = new byte[1];
        while (header.Count < 8192)
        {
            if (await stream.ReadAsync(one, 0, 1) != 1) throw new InvalidDataException("Incomplete HTTP request");
            header.Add(one[0]);
            if (header.Count >= 4 && header.Skip(header.Count - 4).SequenceEqual(new byte[] { 13, 10, 13, 10 })) break;
        }
        if (header.Count >= 8192 || header.Any(b => b > 126 || b < 32 && b is not (13 or 10 or 9)))
            throw new InvalidDataException("Invalid HTTP headers");
        string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
        string[] first = lines[0].Split(' ');
        if (first.Length != 3 || first[2] != "HTTP/1.1") throw new InvalidDataException("Invalid HTTP version");
        var fields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1).Where(s => s.Length != 0))
        {
            int colon = line.IndexOf(':');
            if (colon < 1 || char.IsWhiteSpace(line[0])) throw new InvalidDataException("Invalid HTTP header");
            string name = line.Substring(0, colon);
            if (name.Any(c => !(char.IsLetterOrDigit(c) || c == '-')) || fields.ContainsKey(name))
                throw new InvalidDataException("Duplicate or invalid HTTP header");
            fields.Add(name, line.Substring(colon + 1).Trim());
        }
        if (fields.ContainsKey("Transfer-Encoding")) throw new InvalidDataException("HTTP transfer encoding is not supported");
        int count = 0;
        if (fields.TryGetValue("Content-Length", out string size) &&
            (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 0 || count > 1024))
            throw new InvalidDataException("HTTP body too large");
        byte[] body = new byte[count]; int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(body, offset, count - offset);
            if (read == 0) throw new InvalidDataException("Incomplete HTTP body"); offset += read;
        }
        return new(first[0], first[1], fields, new UTF8Encoding(false, true).GetString(body));
    }
    internal static Dictionary<string,string> Form(string body)
    {
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (string field in body.Split('&'))
        {
            int split = field.IndexOf('='); if (split < 1) throw new InvalidDataException("无效表单。");
            string key = WebUtility.UrlDecode(field.Substring(0, split)), value = WebUtility.UrlDecode(field.Substring(split + 1));
            if (result.ContainsKey(key)) throw new InvalidDataException("重复的表单字段。"); result.Add(key, value);
        }
        if (result.Count != 5 || new[] { "session", "receipt", "operation", "currency", "amount" }.Any(k => !result.ContainsKey(k)))
            throw new InvalidDataException("缺少货币调整参数，请重新打开充值入口。");
        return result;
    }
    private static string Html(string value) => WebUtility.HtmlEncode(value);
    internal static string Page(WalletIdentity? identity, string message = "", LocalCredit? retry = null)
    {
        var values = retry ?? new LocalCredit("BP", 10000, Guid.NewGuid().ToString("N"));
        string Selected(string actual, string expected) => actual == expected ? " selected" : "";
        string form = identity == null ? "<p>请先登录游戏并完成角色创建，再从游戏内充值按钮打开本页。</p>" :
            "<p>当前角色：<strong>" + Html(identity.Name) + "</strong></p><form method='post' action='/wallet'>" +
            "<input type='hidden' name='session' value='" + Html(identity.Session) + "'>" +
            "<input type='hidden' name='receipt' value='" + Html(values.Receipt) + "'>" +
            "<label>操作<select name='operation'><option value='ADD'" + Selected(values.Operation, "ADD") + ">增加货币</option><option value='SUBTRACT'" + Selected(values.Operation, "SUBTRACT") + ">扣除货币</option></select></label>" +
            "<label>货币<select name='currency'><option value='BP'" + Selected(values.Currency, "BP") + ">BP 游戏币</option><option value='CP'" + Selected(values.Currency, "CP") + ">CP 点券</option><option value='TOKENS'" + Selected(values.Currency, "TOKENS") + ">代币</option></select></label>" +
            "<label>金额<input name='amount' type='number' min='1' max='4294967295' step='1' value='" + values.Amount.ToString(CultureInfo.InvariantCulture) + "' required></label>" +
            "<button type='submit'>确认执行</button></form>";
        return "<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>" +
            "<title>BFOL 本地货币管理</title><style>body{background:#141c25;color:#e4edf5;font:16px 'Microsoft YaHei',sans-serif;margin:50px auto;padding:24px;max-width:520px}h1{font-size:26px}label{display:block;margin:24px 0}select,input,button{box-sizing:border-box;width:100%;padding:13px;margin-top:8px;border:0;border-radius:5px;font:inherit}button{background:#278e43;color:white;cursor:pointer}.message{white-space:pre-line;line-height:1.8;background:#263646;padding:16px}</style>" +
            "<h1>BFOL 本地货币管理</h1><p>可自主增加或扣除 BP、CP、代币。仅修改本机单机存档，不涉及真实支付。</p>" +
            (message == "" ? "" : "<p class='message'>" + Html(message) + "</p>") + form + "</html>";
    }
    internal async Task<(int Status, string Body)> Respond(Request request)
    {
        string Header(string key) => request.Headers.TryGetValue(key, out string value) ? value : "";
        if (Header("Host") != "127.0.0.1:4501" || Header("Sec-Fetch-Site") == "cross-site") return (403, Page(null, "仅允许本机入口。"));
        if (request.Path != "/wallet") return (404, Page(null, "页面不存在。"));
        var session = current(); var identity = session?.LocalWalletIdentity;
        if (request.Method == "GET") return request.Body == "" ? (200, Page(identity)) : (400, Page(null, "无效请求。"));
        if (request.Method != "POST") return (405, Page(null, "不支持的请求方法。"));
        if (Header("Origin") != Origin || Header("Content-Type") != "application/x-www-form-urlencoded")
            return (403, Page(null, "请从游戏内打开本地充值页面后提交。"));
        if (identity == null || session == null) return (409, Page(null, "游戏未登录或连接已经结束。"));
        LocalCredit? adjustment = null;
        try
        {
            var fields = Form(request.Body);
            if (fields["session"] != identity.Session) return (409, Page(null, "页面已过期，请重新打开充值入口。"));
            if (!uint.TryParse(fields["amount"], NumberStyles.None, CultureInfo.InvariantCulture, out uint amount) || amount == 0)
                throw new InvalidDataException("金额必须为 1–4294967295 之间的整数。");
            adjustment = new(fields["currency"], amount, fields["receipt"], fields["operation"]);
            var pending = session.QueueCredit(identity.Session, adjustment);
            if (await Task.WhenAny(pending, Task.Delay(9000)) != pending)
                return (202, Page(identity, "请求仍在处理。请保留本页重试，同一单号不会重复执行。", adjustment));
            var result = await pending;
            string message = (result.Replayed ? "此单已处理，未重复执行。" : adjustment.Operation == "SUBTRACT" ? "扣除成功，已保存。" : "增加成功，已保存。") + "\nBP：" + result.Balance.Bp + "　CP：" + result.Balance.Cp + "　代币：" + result.Balance.Tokens + "\n回到游戏即可使用；若正在地图内，BP 和代币显示会在返回大厅时刷新。";
            return (200, Page(identity, message));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException)
        { return (400, Page(identity, e is InvalidDataException ? e.Message : "保存失败，请使用同一单号重试。", adjustment)); }
    }
    private async Task Serve(Stream stream)
    {
        (int Status, string Body) result;
        try { result = await Respond(await Read(stream)); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException) { result = (400, Page(null, "请求格式不正确。")); }
        byte[] body = Encoding.UTF8.GetBytes(result.Body);
        string reason = result.Status == 200 ? "OK" : result.Status == 202 ? "Accepted" : "Request Rejected";
        byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 {result.Status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\nX-Frame-Options: DENY\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'\r\n\r\n");
        await stream.WriteAsync(header, 0, header.Length); await stream.WriteAsync(body, 0, body.Length);
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); listener.Stop(); try { await worker; } finally { stop.Dispose(); }
    }
}
