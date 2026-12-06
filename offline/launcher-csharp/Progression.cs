using System.Globalization;
using System.Text.Json;

namespace BfoOffline;

internal sealed record ProgressionState(uint Experience, byte Level, uint Money, long Paid, long Owed);
internal sealed record RoundProgress(uint Experience, byte InitialLevel, byte Level, uint Money, ushort Attendance);
internal sealed record ProgressionReward(string Key, uint Threshold, uint Money, uint[] OriginalItems);

internal sealed partial class Inventory
{
    // Explicit standalone policy, NOT a claim to reconstruct the unavailable
    // original server's score/death/boost formula. 1 EXP per loaded second;
    // the original generic playtime/EXP ceiling is 10800 per round.
    internal const string LegacyProgressionPolicy = "loaded-seconds-v1/shared-exp/cash-3e0bc";
    internal const string ProgressionPolicy = "loaded-seconds-v1/rank55-v1/cash-3e0bc";
    internal const uint LegacyMaxExperience = 17617680;
    internal static readonly uint[] HighRankIncrements = [10000, 15000, 20000, 25000];
    internal const uint MaxRoundExperience = 10800;
    private (byte Level, uint Exp)[]? levels;
    private ProgressionReward[]? progressionRewards;
    private void LoadProgressionRules()
    {
        if (levels != null) return;
        var cn = TableAt(0x3E0BC, "exp_level");
        var other = TableAt(0x3DB5C, "exp_level");
        var valid = new List<(byte Level, uint Exp)>();
        var rewards = new List<ProgressionReward>();
        // Both shipped variants agree on the real ladder; 52..100 are equal
        // 100000000 placeholders. Never let a Last(exp<=xp) jump to level100.
        for (int i = 0; i < 51; i++)
        {
            uint exp = uint.Parse(cn[i]["exp"], CultureInfo.InvariantCulture);
            if (cn[i]["level"] != (i + 1).ToString(CultureInfo.InvariantCulture) ||
                cn[i]["exp"] != other[i]["exp"] || (i == 0 ? exp != 0 : exp <= valid[i - 1].Exp))
                throw new InvalidDataException("unrecognized progression ladder");
            valid.Add(((byte)(i + 1), exp));
            uint Number(string key) => uint.TryParse(cn[i].GetValueOrDefault(key, ""), out uint n) ? n : 0;
            if (i > 0 && cn[i].GetValueOrDefault("bonus", "") == "1")
                rewards.Add(new("level:" + (i + 1), exp, Number("bonus_money"),
                    Enumerable.Range(0, 9).Select(j => Number("bonus_item" + j)).Where(n => n != 0).ToArray()));
            for (int j = 0; j < 4; j++)
            {
                string raw = cn[i].GetValueOrDefault("step_bonus" + j, "");
                if (raw == "") continue;
                string[] pair = raw.Split('=');
                if (pair.Length != 2 || !uint.TryParse(pair[0], out uint threshold) || !uint.TryParse(pair[1], out uint money) ||
                    threshold <= exp || i == 50 || threshold >= uint.Parse(cn[i + 1]["exp"]))
                    throw new InvalidDataException("invalid progression step bonus");
                rewards.Add(new("step:" + (i + 1) + ":" + j, threshold, money, []));
            }
        }
        // Unpatched script.vfs keeps 100000000 sentinels on ranks 52..100;
        // offline/Data/script.vfs carries the verified Rank-55 thresholds on
        // ranks 52..55 and keeps 100000000 sentinels on ranks 56..100.
        bool factorySentinels = cn.Skip(51).All(r => r["exp"].Trim() == "100000000");
        uint expected = LegacyMaxExperience;
        bool rank55Sentinels = cn.Count >= 55 && cn.Skip(55).All(r => r["exp"].Trim() == "100000000") &&
            HighRankIncrements.Select((inc, idx) => (inc, idx)).All(x => {
                expected = checked(expected + x.inc);
                return cn[51 + x.idx]["exp"].Trim() == expected.ToString(CultureInfo.InvariantCulture);
            });
        if (!factorySentinels && !rank55Sentinels) throw new InvalidDataException("progression sentinel changed");
        // User-approved standalone extension, not reconstructed original-server
        // thresholds. Preserve every previously earned level and reward receipt.
        if (valid.Last().Exp != LegacyMaxExperience) throw new InvalidDataException("legacy cap changed");
        foreach (uint increment in HighRankIncrements)
            valid.Add(((byte)(valid.Count + 1), checked(valid.Last().Exp + increment)));
        progressionRewards = rewards.OrderBy(r => r.Threshold).ToArray();
        levels = valid.ToArray();
    }
    internal uint MaxExperience { get { LoadProgressionRules(); return levels![levels.Length - 1].Exp; } }
    internal byte LevelAt(uint experience)
    {
        LoadProgressionRules(); return levels!.Last(r => r.Exp <= experience).Level;
    }
    private static void ProgressionSchema(Database db, uint id)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_progression (profile_id INTEGER PRIMARY KEY, experience INTEGER NOT NULL DEFAULT 0 CHECK(experience>=0 AND experience<=4294967295), paid INTEGER NOT NULL DEFAULT 0 CHECK(paid>=0), owed INTEGER NOT NULL DEFAULT 0 CHECK(owed>=0), policy TEXT NOT NULL)");
        db.Query("CREATE TABLE IF NOT EXISTS local_progression_rounds (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, seconds INTEGER NOT NULL DEFAULT 0 CHECK(seconds>=0 AND seconds<=10800), experience INTEGER NOT NULL DEFAULT 0 CHECK(experience>=0 AND experience<=10800), initial_level INTEGER NOT NULL, credited INTEGER NOT NULL DEFAULT 0 CHECK(credited>=0), PRIMARY KEY(profile_id,round_id))");
        // Original reward IDs belong to the server's unavailable shop IDs, NOT
        // the current catalogue's item_code. Preserve them as pending, never
        // round digits/map unrelated weapons/auto-equip a guessed replacement.
        db.Query("CREATE TABLE IF NOT EXISTS local_progression_rewards (profile_id INTEGER NOT NULL, reward_key TEXT NOT NULL, threshold INTEGER NOT NULL, money INTEGER NOT NULL, original_item_ids TEXT NOT NULL, items_pending INTEGER NOT NULL CHECK(items_pending IN (0,1)), PRIMARY KEY(profile_id,reward_key))");
        db.Query("INSERT OR IGNORE INTO local_progression(profile_id,policy) VALUES(?,?)", id, ProgressionPolicy);
        var saved = db.Query("SELECT policy,experience FROM local_progression WHERE profile_id=?", id).Single();
        if (saved[0] == LegacyProgressionPolicy && uint.Parse(saved[1]) <= LegacyMaxExperience)
            db.Query("UPDATE local_progression SET policy=? WHERE profile_id=? AND policy=?", ProgressionPolicy, id, LegacyProgressionPolicy);
        else if (saved[0] != ProgressionPolicy)
            throw new InvalidDataException("unsupported saved progression policy");
    }
    private ProgressionState ReadProgression(Database db, uint id)
    {
        var row = db.Query("SELECT p.experience,w.game_money,p.paid,p.owed FROM local_progression p JOIN local_wallet w ON w.profile_id=p.profile_id WHERE p.profile_id=?", id).Single();
        uint experience = uint.Parse(row[0]);
        if (experience > MaxExperience) throw new InvalidDataException("saved experience exceeds verified level ladder");
        return new(experience, LevelAt(experience), uint.Parse(row[1]), long.Parse(row[2]), long.Parse(row[3]));
    }
    internal static void SetProgression(Profile player, ProgressionState state)
    { player.Experience = state.Experience; player.Level = state.Level; player.GameMoney = state.Money; }
    public ProgressionState Progression(uint id)
    {
        using var db = new Database(DbPath); ProgressionState? result = null;
        db.Transaction(() => { ProgressionSchema(db, id); result = ReadProgression(db, id); }); return result!;
    }
    public ProgressionState AccrueExperience(uint id, string round, ulong observedSeconds)
    {
        if (round.Length != 32 || round.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("invalid progression round identity");
        uint seconds = (uint)Math.Min(observedSeconds, MaxRoundExperience);
        _ = Boosters;
        LoadProgressionRules(); using var db = new Database(DbPath); ProgressionState? result = null;
        db.Transaction(() => {
            ProgressionSchema(db, id); var previous = ReadProgression(db, id);
            var boost = ActiveBooster(db, id);
            db.Query("INSERT OR IGNORE INTO local_progression_rounds(profile_id,round_id,initial_level) VALUES(?,?,?)", id, round, previous.Level);
            var old = db.Query("SELECT seconds,experience FROM local_progression_rounds WHERE profile_id=? AND round_id=?", id, round).Single();
            uint oldSeconds = uint.Parse(old[0]), oldExp = uint.Parse(old[1]);
            uint prevTarget = (uint)Math.Min((ulong)oldSeconds * (100UL + boost.ExpPercent) / 100UL, MaxRoundExperience);
            uint nextTarget = (uint)Math.Min((ulong)seconds * (100UL + boost.ExpPercent) / 100UL, MaxRoundExperience);
            uint delta = nextTarget > prevTarget ? Math.Min(nextTarget - prevTarget, MaxRoundExperience - oldExp) : 0;
            uint gained = Math.Min(delta, MaxExperience - previous.Experience);
            uint total = previous.Experience + gained;
            long owed = previous.Owed;
            foreach (var reward in progressionRewards!.Where(r => r.Threshold > previous.Experience && r.Threshold <= total))
            {
                db.Query("INSERT OR IGNORE INTO local_progression_rewards VALUES(?,?,?,?,?,?)", id, reward.Key, reward.Threshold, reward.Money, JsonSerializer.Serialize(reward.OriginalItems), reward.OriginalItems.Length == 0 ? 0 : 1);
                if (db.Query("SELECT changes()").Single()[0] == "1") owed = checked(owed + reward.Money);
            }
            long credit = Math.Min(owed, (long)uint.MaxValue - previous.Money);
            db.Query("UPDATE local_wallet SET game_money=game_money+? WHERE profile_id=?", credit, id);
            db.Query("UPDATE local_progression SET experience=?,paid=paid+?,owed=? WHERE profile_id=?", total, credit, owed - credit, id);
            db.Query("UPDATE local_progression_rounds SET seconds=MAX(seconds,?),experience=experience+?,credited=credited+? WHERE profile_id=? AND round_id=?", seconds, gained, credit, id, round);
            result = ReadProgression(db, id);
        });
        return result!;
    }
    public RoundProgress ProgressForRound(uint id, string round)
    {
        using var db = new Database(DbPath);
        var state = ReadProgression(db, id);
        var rows = db.Query("SELECT experience,initial_level,credited FROM local_progression_rounds WHERE profile_id=? AND round_id=?", id, round);
        var attendance = db.Query("SELECT half_points FROM local_payroll_rounds WHERE profile_id=? AND round_id=?", id, round);
        return new(rows.Count == 0 ? 0 : uint.Parse(rows[0][0]), rows.Count == 0 ? state.Level : byte.Parse(rows[0][1]), state.Level,
            rows.Count == 0 ? 0 : uint.Parse(rows[0][2]), attendance.Count == 0 ? (ushort)0 : (ushort)(uint.Parse(attendance[0][0]) / 2));
    }
}
