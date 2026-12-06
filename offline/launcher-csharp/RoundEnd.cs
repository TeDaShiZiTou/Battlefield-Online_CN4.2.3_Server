using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed class TrainingResult
{
    public byte Winner, Army, Class;
    public uint Account, Character, Duration;
    public ushort[] Counters = [];
    public byte[] Addon = [], Record = [], CanonicalRequest = [];
    private static void Rows(Reader r, int bytes)
    {
        uint count = r.UInt();
        if (count > 4096 || count > r.Remaining / bytes) throw new InvalidDataException("invalid round statistic vector");
        r.Take(checked((int)count * bytes));
    }
    public static TrainingResult Parse(byte[] body, uint account)
    {
        // 0x506325 -> 0x508945; charrecord_base2 is 121 DWORDs on the
        // wire, not the 488-byte C++ object (which includes its vtable).
        var r = new Reader(body);
        var result = new TrainingResult { Winner = r.Byte() }; r.Byte(); result.Duration = r.UInt();
        result.ReadPlayer(r, account);
        result.Addon = r.Take(24); // all six original PVE score components
        result.CanonicalRequest = Platform.Slice(body, 0, r.Pos); r.Tail();
        return result;
    }
    internal void ReadPlayer(Reader r, uint account)
    {
        var result = this;
        result.Account = r.UInt(); result.Character = r.UInt(); result.Army = r.Byte(); result.Class = r.Byte();
        if (result.Account != account || result.Character != 1 || result.Army > 2 || result.Class > 6)
            throw new InvalidDataException("round character mismatch");
        result.Record = r.Take(121 * 4);
        Rows(r, 40); // charrecord_weapon: ten DWORDs
        Rows(r, 36); // charrecord_vehicle: nine DWORDs
        result.Counters = Enumerable.Range(0, 11).Select(_ => r.UShort()).ToArray();
        Rows(r, 2); Rows(r, 9); // weapon/item IDs; quest_result u8,u32,u32
        r.Take(6); Rows(r, 2); r.UShort(); // player_playtime_info
        Rows(r, 12); Rows(r, 8); // achievements; per-weapon map
    }
    internal byte[] ResultItem(Profile player, RoundProgress? progress = null)
    {
        // Native 0x52CB4C + 0x52BF81: level/level_up precede nickname;
        // army/class live AFTER clan strings. Client statistic words are not
        // authoritative earned EXP, wallet credits or attendance rewards.
        return Join(U32(Account), U32(Character), Bytes(player.Level, (byte)(progress != null && progress.Level > progress.InitialLevel ? 1 : 0)), Wide(player.Nickname), U32(0), Wide(""), Wide(""),
            Bytes(Army, Class, 0), Join(Counters.Skip(1).Take(4).Select(c => U16(c)).ToArray()), U16((int)(progress?.Experience ?? 0)), U16(0),
            U32(progress?.Money ?? 0), U16(progress?.Attendance ?? 0), U16(0), Zero(12), U16(0));
    }
    public byte[] Payload(Profile player, RoundProgress? progress = null)
    {
        byte[] item = ResultItem(player, progress);
        // No historical/global leaderboard is claimed by an offline round.
        byte[] noPreviousRank = Join(Zero(12), U16(0), Wide(""), Wide(""), Bytes(0), Wide(""), Bytes(0), Zero(20));
        // pve_eor_data = common(winner,results,ranks) + private(rank,result,
        // addon,rewards). This is the original GameStage's registered packet,
        // NOT the unrelated short ACK or a forced stage-switch message.
        return Join(Bytes(Winner), Vector(new[] { item }), U32(0), noPreviousRank, item, Addon, U32(0));
    }
}

internal sealed class MatchResult
{
    public byte Winner, Round, Flag1, Flag2;
    public ushort Team1, Team2, Time;
    public uint Score;
    public TrainingResult Player = new();
    public byte[] CanonicalRequest = [];
    public static MatchResult Parse(byte[] body, uint account)
    {
        // Original packet_req_end_of_round::read 0x5061A8, followed by
        // end_of_round_info::read 0x508945 (same player record as PVE).
        var r = new Reader(body);
        var result = new MatchResult { Winner = r.Byte(), Round = r.Byte(), Flag1 = r.Byte(), Flag2 = r.Byte(),
            Team1 = r.UShort(), Team2 = r.UShort(), Score = r.UInt(), Time = r.UShort() };
        result.Player.ReadPlayer(r, account);
        result.CanonicalRequest = Platform.Slice(body, 0, r.Pos); r.Tail();
        if (result.Winner > 2) throw new InvalidDataException("invalid match winner");
        return result;
    }
    public byte[] Payload(Profile profile, RoundProgress? progress)
    {
        byte[] item = Player.ResultItem(profile, progress);
        // 0x531A79: pvp_eor_data = common + private. 0x5337F5 common:
        // u32 playTimeSec (consumed by GetEndOfRoundPlayTime at 0x532ED5),
        // u8 winner, u8 round, playing_state vector (0x5288C9: 4*u16 = time,
        // team1 tickets, team2 tickets, reserved), game_result_item vector
        // (0x533530 -> GetEndOfRoundRankInfo 0x532151), and three optional
        // ranking/medal vectors. Never serialize C++ padding.
        // With packet_gs_res_startgame setting nCurRound=1 (0x497191), Flash
        // queries round index 1 cleanly against this 1-element vector.
        byte[] statePoint = Join(U16(Time), U16(Team1), U16(Team2), U16(0));
        byte[] common = Join(U32(Time), Bytes(Winner, Round),
            Vector(new[] { statePoint }),
            Vector(new[] { item }),
            U32(0), U32(0), U32(0));
        // 0x52CF1F: four DWORDs, three bytes, three optional vectors, then
        // game_result_item. No fabricated global rankings or mission counts.
        byte[] personal = Join(Zero(16), Zero(3), U32(0), U32(0), U32(0), item);
        return Vector(new[] { Join(common, personal) });
    }
}

internal sealed partial class Inventory
{
    private const int CharacterRecordSize = 121 * 4;

    private static void CharacterRecordSchema(Database db)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_character_records (profile_id INTEGER PRIMARY KEY, record TEXT NOT NULL CHECK(length(record)=648))");
        db.Query("CREATE TABLE IF NOT EXISTS local_training_results (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, map_id INTEGER NOT NULL, mode INTEGER NOT NULL, request TEXT NOT NULL, created INTEGER NOT NULL, PRIMARY KEY(profile_id,round_id))");
        db.Query("CREATE TABLE IF NOT EXISTS local_match_results (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, map_id INTEGER NOT NULL, mode INTEGER NOT NULL, request TEXT NOT NULL, payload TEXT NOT NULL, created INTEGER NOT NULL, PRIMARY KEY(profile_id,round_id))");
    }

    private static void StoreCharacterRecord(Database db, uint profile, byte[] record)
    {
        if (record.Length != CharacterRecordSize) throw new InvalidDataException("invalid native character record length");
        db.Query("INSERT OR REPLACE INTO local_character_records VALUES(?,?)", profile, Convert.ToBase64String(record));
    }

    public byte[] CharacterRecord(uint profile)
    {
        using var db = new Database(DbPath); byte[]? result = null;
        db.Transaction(() => {
            CharacterRecordSchema(db);
            var saved = db.Query("SELECT record FROM local_character_records WHERE profile_id=?", profile);
            if (saved.Count != 0)
            {
                result = Convert.FromBase64String(saved.Single()[0]);
                if (result.Length != CharacterRecordSize) throw new InvalidDataException("invalid saved native character record");
                return;
            }

            // Migrate the last record from previous builds, which retained EOR
            // requests but always sent zeros in the next login's charrecord.
            var requests = db.Query("SELECT kind,request,created FROM (" +
                "SELECT 'pvp' AS kind,request,created FROM local_match_results WHERE profile_id=? UNION ALL " +
                "SELECT 'pve' AS kind,request,created FROM local_training_results WHERE profile_id=?) " +
                "ORDER BY created DESC,kind DESC", profile, profile);
            foreach (var row in requests)
            {
                try
                {
                    byte[] request = Convert.FromBase64String(row[1]);
                    result = row[0] == "pvp" ? MatchResult.Parse(request, profile).Player.Record : TrainingResult.Parse(request, profile).Record;
                    StoreCharacterRecord(db, profile, result);
                    break;
                }
                catch (Exception e) when (e is InvalidDataException or FormatException or ArgumentException)
                {
                    result = null;
                }
            }
            result ??= new byte[CharacterRecordSize];
        });
        return result!;
    }

    public void StoreTrainingResult(uint profile, string round, Room room, TrainingResult result)
    {
        using var db = new Database(DbPath);
        db.Transaction(() => {
            CharacterRecordSchema(db);
            db.Query("CREATE TABLE IF NOT EXISTS local_training_results (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, map_id INTEGER NOT NULL, mode INTEGER NOT NULL, request TEXT NOT NULL, created INTEGER NOT NULL, PRIMARY KEY(profile_id,round_id))");
            db.Query("INSERT OR IGNORE INTO local_training_results VALUES(?,?,?,?,?,?)", profile, round, room.Settings[0], room.Settings[1], Convert.ToBase64String(result.CanonicalRequest), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            StoreCharacterRecord(db, profile, result.Record);
        });
    }
}
