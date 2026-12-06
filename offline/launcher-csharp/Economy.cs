using static BfoOffline.Wire;

namespace BfoOffline;

// Offline policy uses the CN client's 10,000-point payroll meter and the
// shipped server_constants (0x60443): work_value=5.5, work_max_value=12000.
// Count ONLY service-observed, loaded gameplay; never login/offline time or a
// client-supplied duration. Half-points preserve fractional progress exactly.
internal sealed record EconomyState(ushort Attendance, ushort Condition, bool AutoRecover, uint Money, long TotalHalfPoints, long Paid, long Owed);

internal sealed partial class Inventory
{
    internal const int PayrollThreshold = 10000, PayrollAmount = 10000, MaxRoundHalfPoints = 24000;
    private static void EconomySchema(Database db, uint id)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_economy (profile_id INTEGER PRIMARY KEY, progress_half INTEGER NOT NULL DEFAULT 0 CHECK(progress_half>=0 AND progress_half<20000), total_half INTEGER NOT NULL DEFAULT 0, paid INTEGER NOT NULL DEFAULT 0, owed INTEGER NOT NULL DEFAULT 0 CHECK(owed>=0), condition INTEGER NOT NULL DEFAULT 12000 CHECK(condition>=0 AND condition<=12000), auto_recover INTEGER NOT NULL DEFAULT 0 CHECK(auto_recover IN (0,1)))");
        db.Query("CREATE TABLE IF NOT EXISTS local_payroll_rounds (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, seconds INTEGER NOT NULL DEFAULT 0, half_points INTEGER NOT NULL DEFAULT 0, credited INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(profile_id,round_id))");
        db.Query("INSERT OR IGNORE INTO local_economy(profile_id) VALUES(?)", id);
    }
    private static EconomyState ReadEconomy(Database db, uint id)
    {
        var row = db.Query("SELECT e.progress_half,e.condition,e.auto_recover,w.game_money,e.total_half,e.paid,e.owed FROM local_economy e JOIN local_wallet w ON w.profile_id=e.profile_id WHERE e.profile_id=?", id).Single();
        return new((ushort)(int.Parse(row[0]) / 2), ushort.Parse(row[1]), row[2] == "1", uint.Parse(row[3]), long.Parse(row[4]), long.Parse(row[5]), long.Parse(row[6]));
    }
    internal static void SetEconomy(Profile player, EconomyState state)
    {
        player.GameMoney = state.Money; player.Attendance = state.Attendance;
        player.Condition = state.Condition; player.AutoRecover = state.AutoRecover;
    }
    public EconomyState Economy(uint id)
    {
        using var db = new Database(DbPath); EconomyState? state = null;
        db.Transaction(() => { EconomySchema(db, id); state = ReadEconomy(db, id); });
        return state!;
    }
    public EconomyState AccruePlaytime(uint id, string round, ulong observedSeconds)
    {
        if (round.Length != 32 || round.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("invalid payroll round identity");
        // Cap BEFORE any arithmetic/conversion, including malicious test input.
        long seconds = (long)Math.Min(observedSeconds, 10800UL);
        _ = Boosters;
        using var db = new Database(DbPath); EconomyState? result = null;
        db.Transaction(() => {
            EconomySchema(db, id);
            var boost = ActiveBooster(db, id);
            long half = Math.Min(checked(seconds * 11 * (100 + boost.PayrollPercent) / 100), MaxRoundHalfPoints);
            db.Query("INSERT OR IGNORE INTO local_payroll_rounds(profile_id,round_id) VALUES(?,?)", id, round);
            var previous = db.Query("SELECT seconds,half_points FROM local_payroll_rounds WHERE profile_id=? AND round_id=?", id, round).Single();
            long oldSeconds = long.Parse(previous[0]), oldHalf = long.Parse(previous[1]);
            long delta = Math.Max(0, half - oldHalf);
            var e = db.Query("SELECT progress_half,total_half,owed,condition,auto_recover FROM local_economy WHERE profile_id=?", id).Single();
            long progress = checked(long.Parse(e[0]) + delta), total = checked(long.Parse(e[1]) + delta);
            long owed = checked(long.Parse(e[2]) + progress / (PayrollThreshold * 2) * PayrollAmount);
            progress %= PayrollThreshold * 2;
            uint money = uint.Parse(db.Query("SELECT game_money FROM local_wallet WHERE profile_id=?", id).Single()[0]);
            // Never wrap a uint wallet or silently discard an earned salary.
            long credit = Math.Min(owed, (long)uint.MaxValue - money);
            ushort condition = (ushort)Math.Max(0, long.Parse(e[3]) - Math.Max(0, seconds - oldSeconds));
            db.Query("UPDATE local_wallet SET game_money=game_money+? WHERE profile_id=?", credit, id);
            db.Query("UPDATE local_economy SET progress_half=?,total_half=?,paid=paid+?,owed=?,condition=? WHERE profile_id=?", progress, total, credit, owed - credit, condition, id);
            db.Query("UPDATE local_payroll_rounds SET seconds=MAX(seconds,?),half_points=MAX(half_points,?),credited=credited+? WHERE profile_id=? AND round_id=?", seconds, half, credit, id, round);
            result = ReadEconomy(db, id);
        });
        return result!;
    }
    public EconomyState SetAutoRecover(uint id, bool enabled)
    {
        using var db = new Database(DbPath); EconomyState? result = null;
        db.Transaction(() => { EconomySchema(db, id); db.Query("UPDATE local_economy SET auto_recover=? WHERE profile_id=?", enabled ? 1 : 0, id); result = ReadEconomy(db, id); });
        return result!;
    }
    // Explicit offline rule: one BP restores one point to the native maximum
    // 12000. Repeat recovery at full condition is a no-op, not a second debit.
    public (byte Status, EconomyState State) Recover(uint id)
    {
        using var db = new Database(DbPath); EconomyState? state = null; byte status = 0;
        db.Transaction(() => {
            EconomySchema(db, id); state = ReadEconomy(db, id);
            uint cost = (uint)(12000 - state.Condition);
            if (state.Money < cost) { status = 2; return; }
            db.Query("UPDATE local_wallet SET game_money=game_money-? WHERE profile_id=?", cost, id);
            db.Query("UPDATE local_economy SET condition=12000 WHERE profile_id=?", id);
            state = ReadEconomy(db, id);
        });
        return (status, state!);
    }
}
