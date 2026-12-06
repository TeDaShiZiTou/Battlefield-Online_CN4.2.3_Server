using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed record CardFace(byte Index, byte Type, uint Row, uint Amount)
{
    public bool Enabled => Type is 1 or 3;
    public byte[] Wire(int selected = -1) => Join(Bytes(Index, Type), U32(Row), Bytes((byte)(Index == selected ? 1 : 0)));
}
internal sealed class CardBoard
{
    public const string PolicyVersion = "cn-mi2-bp-only-v1";
    public string Policy { get; set; } = PolicyVersion;
    public byte Mode { get; set; }
    public byte Grade { get; set; }
    public List<CardFace> Cards { get; set; } = [];
    public int Selected { get; set; } = -1;
    public long Credited { get; set; }
    public long Owed { get; set; }
    public byte[] Disabled() => Vector(Cards.Where(c => !c.Enabled).Select(c => c.Wire()));
    public byte[] Opened() => Vector(Cards.Where(c => c.Enabled).Select(c => c.Wire(Selected)));
}
internal sealed record CardClaim(byte Status, CardBoard? Board, uint Money, long Added);
internal sealed record MatchSettlement(byte[] Payload, CardBoard? Board);

internal sealed partial class Inventory
{
    // The original server's grade formula is not shipped. Explicit offline
    // policy: successful MI2 round = A, other result = FAIL. Only confirmed BP
    // rows participate, with original relative weights. Unknown original
    // product IDs are NOT guessed, aliased or advertised as weapon prizes.
    // Modes 22/23/26 have different mission/lose rules and are not enabled by
    // this MI2 repair. Training and ordinary TDM/CQ never receive fake cards.
    internal static bool SupportsCards(byte mode) => mode == 15;
    private static void CardSchema(Database db)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_match_results (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, map_id INTEGER NOT NULL, mode INTEGER NOT NULL, request TEXT NOT NULL, payload TEXT NOT NULL, created INTEGER NOT NULL, PRIMARY KEY(profile_id,round_id))");
        db.Query("CREATE TABLE IF NOT EXISTS local_gashapon_rounds (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, policy TEXT NOT NULL, board TEXT NOT NULL, selected INTEGER NOT NULL DEFAULT -1 CHECK(selected BETWEEN -1 AND 4), credited INTEGER NOT NULL DEFAULT 0 CHECK(credited>=0), owed INTEGER NOT NULL DEFAULT 0 CHECK(owed>=0), reason TEXT NOT NULL DEFAULT '', created INTEGER NOT NULL, PRIMARY KEY(profile_id,round_id))");
    }
    private CardBoard NewBoard(byte mode, bool won, Func<int, int> choose)
    {
        if (!SupportsCards(mode)) throw new InvalidDataException("unsupported card mode");
        var info = TableAt(0x49803, "gashapon_info").Single(r => r["mode_id"] == mode.ToString());
        byte grade = won ? (byte)3 : (byte)6;
        int enabled = int.Parse(info[won ? "gamerank_a" : "gamerank_fail"]);
        if (enabled != (won ? 4 : 1)) throw new InvalidDataException("changed native card design");
        var board = new CardBoard { Mode = mode, Grade = grade };
        // Native AutoSorting() assumes the middle card is the disabled card
        // for the four-choice A layout. FAIL keeps that same centre as its
        // sole eligible card. The native movie still renders all five cards.
        for (byte index = 0; index < 5; index++)
        {
            bool allowed = won ? index != 2 : index == 2;
            string table = won ? (allowed ? "gashapon_win_table" : "gashapon_fake_win_table")
                : (allowed ? "gashapon_lose_table" : "gashapon_fake_lose_table");
            var rows = TableAt(0x49803, table).Where(r => r["item_id"] == "0" &&
                (won || !allowed ? r["mode_id"] == mode.ToString() : r["lose_id"] == "1"))
                .Where(r => int.Parse(r[won ? "gamerank_a" : "probability"]) > 0).ToArray();
            string weight = won ? "gamerank_a" : "probability";
            int total = rows.Sum(r => int.Parse(r[weight]));
            if (total <= 0) throw new InvalidDataException("empty confirmed BP deck");
            int roll = choose(total);
            if (roll < 0 || roll >= total) throw new InvalidDataException("invalid card draw");
            var picked = rows.Last();
            foreach (var row in rows) { roll -= int.Parse(row[weight]); if (roll < 0) { picked = row; break; } }
            uint amount = uint.Parse(picked["item_count"]);
            if (amount is < 1 or > 50 || picked["file_name"] != "bp") throw new InvalidDataException("non-BP card rejected");
            board.Cards.Add(new(index, won ? (allowed ? (byte)1 : (byte)2) : (allowed ? (byte)3 : (byte)4), uint.Parse(picked["idx"]), amount));
        }
        return board;
    }
    private static void CardRound(string round)
    {
        if (round.Length != 32 || round.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("invalid card round identity");
    }
    private static CardBoard? ReadBoard(Database db, uint profile, string round)
    {
        var rows = db.Query("SELECT board,selected,credited,owed,policy FROM local_gashapon_rounds WHERE profile_id=? AND round_id=?", profile, round);
        if (rows.Count == 0) return null;
        var row = rows.Single();
        var board = JsonSerializer.Deserialize<CardBoard>(row[0]) ?? throw new InvalidDataException("invalid persisted card board");
        board.Selected = int.Parse(row[1]); board.Credited = long.Parse(row[2]); board.Owed = long.Parse(row[3]);
        if (row[4] != CardBoard.PolicyVersion || board.Policy != row[4] || board.Mode != 15 ||
            board.Cards.Count != 5 || !board.Cards.Select(c => (int)c.Index).SequenceEqual(Enumerable.Range(0, 5)) ||
            board.Cards.Any(c => c.Type is < 1 or > 4 || c.Amount is < 1 or > 50) ||
            board.Selected >= 0 && !board.Cards[board.Selected].Enabled)
            throw new InvalidDataException("incompatible persisted card board");
        return board;
    }
    public MatchSettlement CompleteMatch(uint profile, string round, Room room, MatchResult result, byte[] payload, Func<int, int>? choose = null)
    {
        CardRound(round);
        using var db = new Database(DbPath); MatchSettlement? answer = null;
        db.Transaction(() => {
            CharacterRecordSchema(db);
            CardSchema(db);
            if (result.Player.Account != profile || room.Owner != profile || room.Settings[2] == 0)
                throw new InvalidDataException("match result scope mismatch");
            var prior = db.Query("SELECT request,payload FROM local_match_results WHERE profile_id=? AND round_id=?", profile, round);
            if (prior.Count != 0)
            {
                var original = MatchResult.Parse(Convert.FromBase64String(prior.Single()[0]), profile);
                StoreCharacterRecord(db, profile, original.Player.Record);
                answer = new(Convert.FromBase64String(prior.Single()[1]), ReadBoard(db, profile, round)); return;
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            db.Query("INSERT INTO local_match_results VALUES(?,?,?,?,?,?,?)", profile, round, room.Settings[0], room.Settings[1], Convert.ToBase64String(result.CanonicalRequest), Convert.ToBase64String(payload), now);
            StoreCharacterRecord(db, profile, result.Player.Record);
            CardBoard? board = null;
            if (SupportsCards(room.Settings[1]))
            {
                board = NewBoard(room.Settings[1], result.Winner != 0 && result.Winner == result.Player.Army, choose ?? RandomBelow);
                db.Query("INSERT INTO local_gashapon_rounds(profile_id,round_id,policy,board,created) VALUES(?,?,?,?,?)", profile, round, board.Policy, JsonSerializer.Serialize(board), now);
            }
            answer = new(payload, board);
        });
        return answer!;
    }
    public CardClaim ClaimCard(uint profile, string round, int index, string reason = "click", Func<int, int>? choose = null)
    {
        CardRound(round);
        if (index is < -1 or > 4 || index == -1 && reason == "click") return new(1, null, 0, 0);
        using var db = new Database(DbPath); CardClaim? answer = null;
        db.Transaction(() => {
            CardSchema(db);
            var board = ReadBoard(db, profile, round);
            uint money = uint.Parse(db.Query("SELECT game_money FROM local_wallet WHERE profile_id=?", profile).Single()[0]);
            if (board == null) { answer = new(1, null, money, 0); return; }
            if (board.Selected == -1)
            {
                if (index == -1)
                {
                    var eligible = board.Cards.Where(c => c.Enabled).ToArray();
                    int roll = (choose ?? RandomBelow)(eligible.Length);
                    if (roll < 0 || roll >= eligible.Length) throw new InvalidDataException("invalid automatic selection");
                    index = eligible[roll].Index;
                }
                if (!board.Cards[index].Enabled) { answer = new(1, board, money, 0); return; }
                board.Selected = index; board.Owed = board.Cards[index].Amount;
            }
            // Selection, wallet credit and receipt commit together. Replaying
            // ANY index returns the first selection, never a second reward.
            long credit = Math.Min(board.Owed, (long)uint.MaxValue - money);
            db.Query("UPDATE local_wallet SET game_money=game_money+? WHERE profile_id=?", credit, profile);
            db.Query("UPDATE local_gashapon_rounds SET selected=?,credited=credited+?,owed=?,reason=CASE WHEN selected=-1 THEN ? ELSE reason END WHERE profile_id=? AND round_id=?",
                board.Selected, credit, board.Owed - credit, reason, profile, round);
            board.Credited += credit; board.Owed -= credit;
            answer = new(0, board, checked(money + (uint)credit), credit);
        });
        return answer!;
    }
    public void RecoverCards(uint profile)
    {
        List<string[]> rounds;
        using (var db = new Database(DbPath))
        {
            CardSchema(db);
            rounds = db.Query("SELECT round_id FROM local_gashapon_rounds WHERE profile_id=? AND (selected=-1 OR owed>0) ORDER BY created,round_id", profile);
        }
        // A lost connection cannot resume an engine map. Resolve each completed
        // unclaimed round once instead of silently discarding its reward.
        foreach (var row in rounds) ClaimCard(profile, row[0], -1, "reconnect");
    }
}

internal sealed partial class LobbySession
{
    private CardBoard? cardBoard;
    private ulong cardsDue;
    private void CardsPrepared(MatchSettlement result)
    {
        cardBoard = result.Board;
        cardsDue = cardBoard != null && cardBoard.Selected == -1 ? playClock() + 45 : 0;
        if (cardBoard == null) return;
        // Grade and disabled rows MUST precede EOR: the original movie reads
        // its cache during Init/CreateGashapon, not on the following UI frame.
        Send("packet_gs_notify_gamerank", Bytes(cardBoard.Grade));
        Send("packet_gs_notify_disabled_card", cardBoard.Disabled());
    }
    private void ResolveCards(int index, string reason, bool publish)
    {
        if (cardBoard == null || roundId == "" || profile == null) return;
        var claim = inv.ClaimCard(Player.Id, roundId, index, reason);
        if (publish) Send("packet_gs_res_gashapon_click_card", Bytes(claim.Status));
        if (claim.Status != 0) return;
        cardBoard = claim.Board; cardsDue = 0;
        Player.GameMoney = claim.Money; economyDirty |= claim.Added != 0;
        if (publish) Send("packet_gs_notify_gashapon_open_card", cardBoard!.Opened());
        log(new { @event = "local_gashapon_award", profile_id = Player.Id, round_id = roundId, index = cardBoard!.Selected,
            credited = claim.Added, owed = cardBoard.Owed, wallet = claim.Money, reason, policy = cardBoard.Policy });
    }
    private void LeaveCards()
    {
        if (cardBoard != null && cardBoard.Selected == -1) ResolveCards(-1, "leave", false);
        cardBoard = null; cardsDue = 0;
    }
    private bool CardRequest(Packet request)
    {
        // Keep the typo: this is the actual shipped request identifier.
        if (request.Kind != Id("pakcet_gs_req_gashapon_click_card")) return false;
        _ = Player;
        var r = new Reader(request.Payload); int index = r.Byte(); r.Tail();
        if (index > 4 || cardBoard == null || room?.State != "finished" || active != "game")
            Send("packet_gs_res_gashapon_click_card", Bytes(1));
        else ResolveCards(index, "click", true);
        return true;
    }
}
