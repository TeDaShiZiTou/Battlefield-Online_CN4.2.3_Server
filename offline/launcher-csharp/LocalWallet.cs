using System.Globalization;

namespace BfoOffline;

// Keep the legacy internal name/default for old credit receipts and callers.
internal sealed record LocalCredit(string Currency, uint Amount, string Receipt, string Operation = "ADD");
internal sealed record CreditResult(WalletBalance Balance, bool Replayed);

internal sealed partial class Inventory
{
    internal static void ValidateCredit(LocalCredit request)
    {
        if (request.Currency is not ("BP" or "CP" or "TOKENS") || request.Operation is not ("ADD" or "SUBTRACT") || request.Amount == 0 ||
            !Guid.TryParseExact(request.Receipt, "N", out _))
            throw new InvalidDataException("请选择增加或扣除、货币，并输入大于零的整数金额。");
    }
    private static void WalletReceiptSchema(Database db)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_wallet_credits (profile_id INTEGER NOT NULL, receipt TEXT NOT NULL, currency TEXT NOT NULL, amount INTEGER NOT NULL, created INTEGER NOT NULL, operation TEXT NOT NULL DEFAULT 'ADD' CHECK(operation IN ('ADD','SUBTRACT')), PRIMARY KEY(profile_id,receipt))");
        // Previous releases stored credits only. Label those historical rows
        // ADD; never delete receipts, reapply balances or rewrite old amounts.
        if (!db.Query("PRAGMA table_info(local_wallet_credits)").Any(row => row[1] == "operation"))
            db.Query("ALTER TABLE local_wallet_credits ADD COLUMN operation TEXT NOT NULL DEFAULT 'ADD' CHECK(operation IN ('ADD','SUBTRACT'))");
    }
    // Explicit player-requested adjustment only. Never called on login, rename,
    // launch or migration. Share the same BEGIN IMMEDIATE as purchases/payroll.
    internal CreditResult Credit(uint profile, LocalCredit request)
    {
        ValidateCredit(request);
        using var db = new Database(DbPath); CreditResult? result = null;
        db.Transaction(() => {
            if (db.Query("SELECT 1 FROM profiles WHERE id=?", profile).Count != 1)
                throw new InvalidDataException("角色不存在，请重新登录。");
            WalletSchema(db, profile);
            WalletReceiptSchema(db);
            var before = ReadWallet(db, profile);
            var prior = db.Query("SELECT currency,amount,operation FROM local_wallet_credits WHERE profile_id=? AND receipt=?", profile, request.Receipt);
            if (prior.Count != 0)
            {
                if (prior[0][0] != request.Currency || uint.Parse(prior[0][1], CultureInfo.InvariantCulture) != request.Amount || prior[0][2] != request.Operation)
                    throw new InvalidDataException("重复请求的操作、金额或货币不一致，请重新打开货币管理页面。");
                result = new(before, true); return;
            }
            ulong current = request.Currency == "BP" ? before.Bp : request.Currency == "CP" ? before.Cp : before.Tokens;
            bool subtract = request.Operation == "SUBTRACT";
            if (subtract && current < request.Amount) throw new InvalidDataException("余额不足，不能扣除超过当前余额的金额。");
            if (!subtract && current + request.Amount > uint.MaxValue) throw new InvalidDataException("增加后余额超过上限，请减小金额。");
            uint value = (uint)(subtract ? current - request.Amount : current + request.Amount);
            if (request.Currency == "BP") db.Query("UPDATE local_wallet SET game_money=? WHERE profile_id=?", value, profile);
            else if (request.Currency == "CP") db.Query("UPDATE local_premium_wallet SET cash=? WHERE profile_id=?", value, profile);
            else db.Query("UPDATE local_premium_wallet SET tokens=? WHERE profile_id=?", value, profile);
            db.Query("INSERT INTO local_wallet_credits(profile_id,receipt,currency,amount,created,operation) VALUES(?,?,?,?,?,?)", profile, request.Receipt, request.Currency, request.Amount, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), request.Operation);
            result = new(ReadWallet(db, profile), false);
        });
        return result!;
    }
}

internal sealed class WalletCommand
{
    internal readonly string Session;
    internal readonly LocalCredit Credit;
    internal readonly TaskCompletionSource<CreditResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal WalletCommand(string session, LocalCredit credit) { Session = session; Credit = credit; }
}
internal sealed record WalletIdentity(string Session, string Name);

internal sealed partial class LobbySession
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<WalletCommand> walletCommands = new();
    private WalletIdentity? walletIdentity;
    private bool walletClosed;
    private readonly object walletGate = new();
    internal WalletIdentity? LocalWalletIdentity { get { lock (walletGate) return walletIdentity; } }
    private void OpenLocalWallet()
    {
        lock (walletGate) { walletClosed = false; walletIdentity = new(Guid.NewGuid().ToString("N"), Player.Nickname); }
    }
    internal Task<CreditResult> QueueCredit(string session, LocalCredit credit)
    {
        Inventory.ValidateCredit(credit);
        lock (walletGate)
        {
            if (walletClosed || walletIdentity == null || walletIdentity.Session != session)
                throw new InvalidDataException("登录状态已变化，请重新打开游戏内充值入口。");
            if (walletCommands.Count >= 8) throw new InvalidDataException("请求正在处理，请稍后重试。");
            var command = new WalletCommand(session, credit); walletCommands.Enqueue(command); return command.Completion.Task;
        }
    }
    private void CloseLocalWallet()
    {
        lock (walletGate)
        {
            walletClosed = true; walletIdentity = null;
            while (walletCommands.TryDequeue(out var item)) item.Completion.TrySetException(new InvalidDataException("游戏会话已结束，本次未处理的货币调整已取消。"));
        }
    }
    // Called ONLY by the existing socket-session loop. Web threads never mutate
    // Player, output, sequence, attendance or native packet queues directly.
    private void DrainLocalWallet()
    {
        while (walletCommands.TryDequeue(out var item))
        {
            try
            {
                if (LocalWalletIdentity?.Session != item.Session || profile == null || Player.NeedsNickname)
                    throw new InvalidDataException("请先完成角色创建并重新打开充值入口。");
                Checkpoint();
                var result = inv.Credit(Player.Id, item.Credit); RefreshEconomy(); economyDirty = true;
                Send("packet_res_pmangcash", Inventory.CashPayload(Player.Cash));
                log(new { @event = item.Credit.Operation == "SUBTRACT" ? "local_wallet_debit" : "local_wallet_credit", profile_id = Player.Id, currency = item.Credit.Currency,
                    operation = item.Credit.Operation, amount = item.Credit.Amount, receipt = item.Credit.Receipt, replayed = result.Replayed });
                item.Completion.TrySetResult(result);
            }
            catch (Exception e) { item.Completion.TrySetException(e); }
        }
    }
}
