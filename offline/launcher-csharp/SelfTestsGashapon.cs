using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    internal static byte[] MatchRequest(uint profile, byte winner = 1, byte army = 1, byte[]? nativeRecord = null)
    {
        byte[] training = TrainingRequest(profile, nativeRecord);
        byte[] record = Platform.Slice(training, 6, training.Length - 6 - 24); record[8] = army;
        return Join(Bytes(winner, 0, 1, 1), U16(676), U16(0), U32(123), U16(884), record);
    }
    private static List<Packet> CardPackets(byte[] data)
    {
        var result = new List<Packet>(); int at = 0;
        while (at < data.Length)
        {
            int size = checked((int)BitConverter.ToUInt32(data, at) + 20);
            result.Add(Decode(Platform.Slice(data, at, size))); at += size;
        }
        return result;
    }
    private static Dictionary<string, string> GashaponTests(string root, string temp, Action<string, Action> test)
    {
        var samples = new Dictionary<string, string>();
        var inv = new Inventory(root, Path.Combine(temp, "gashapon.sqlite3"));
        var player = inv.ProfileFor("cards");
        Room RoomFor(uint id, byte mode = 15) => new() { Owner = id, State = "finished", Settings = Bytes(1, mode, 1, 0, 0, 4, 0, 0, 0, 0) };
        MatchSettlement Prepare(Profile p, string round, byte winner = 1, byte mode = 15, Func<int, int>? choose = null)
        {
            var r = MatchResult.Parse(MatchRequest(p.Id, winner), p.Id);
            return inv.CompleteMatch(p.Id, round, RoomFor(p.Id, mode), r, r.Payload(p, null), choose ?? (_ => 0));
        }
        string A = new string('0', 27) + "ca001", B = new string('0', 27) + "ca002";
        test("PVP EOR uses the native header and shared complete player-record schema", () => {
            byte[] request = MatchRequest(player.Id); var result = MatchResult.Parse(Join(request, Zero(4)), player.Id);
            Require(result.Team1 == 676 && result.Time == 884 && result.Player.Counters[1] == 11 && result.CanonicalRequest.SequenceEqual(request), "PVP schema");
            samples["card_match_request"] = Convert.ToBase64String(request);
            samples["card_match_result"] = Convert.ToBase64String(result.Payload(player, null));
            foreach (var bad in new[] { request.Take(12).ToArray(), request.Take(request.Length - 1).ToArray(), Join(request, Zero(5)), MatchRequest(player.Id + 1) })
            { bool failed = false; try { MatchResult.Parse(bad, player.Id); } catch (InvalidDataException) { failed = true; } Require(failed, "invalid/cross-account PVP record accepted"); }
        });
        test("Original MI2 BP decks render five faces and disable only the centre A card", () => {
            var b = Prepare(player, A).Board!;
            Require(b.Cards.Count == 5 && b.Grade == 3 && b.Cards.Count(c => c.Enabled) == 4 && !b.Cards[2].Enabled, "native A layout");
            Require(b.Cards.All(c => c.Amount == 10 && c.Row == 0) && b.Cards[2].Type == 2, "unconfirmed/non-BP reward");
            samples["card_disabled"] = Convert.ToBase64String(b.Disabled());
            samples["card_gamerank"] = Convert.ToBase64String(Bytes(b.Grade));
            Require(Prepare(player, A, choose: _ => throw new Exception("duplicate rerolled")).Board!.Disabled().SequenceEqual(b.Disabled()), "prepared round changed");
        });
        test("Click commits BP and a durable receipt without modifying weapons or loadouts", () => {
            string equipment = JsonSerializer.Serialize(inv.StateFor(player.Id)); uint initial = inv.Economy(player.Id).Money;
            var claim = inv.ClaimCard(player.Id, A, 0);
            Require(claim.Status == 0 && claim.Board!.Selected == 0 && claim.Added == 10 && claim.Money == initial + 10, "missing BP");
            samples["card_opened"] = Convert.ToBase64String(claim.Board!.Opened());
            samples["card_ack"] = Convert.ToBase64String(Bytes(claim.Status));
            Require(JsonSerializer.Serialize(inv.StateFor(player.Id)) == equipment, "card replaced equipped weapon");
            for (int index = 0; index < 5; index++)
            {
                var retry = new Inventory(root, inv.DbPath).ClaimCard(player.Id, A, index);
                Require(retry.Added == 0 && retry.Board!.Selected == 0 && retry.Money == claim.Money && retry.Board.Opened().SequenceEqual(claim.Board.Opened()), "replay awarded again");
            }
        });
        test("Invalid, disabled, unearned and cross-account cards never award BP", () => {
            Prepare(player, B); uint initial = inv.Economy(player.Id).Money;
            foreach (int index in new[] {-2,-1,2,5,255}) Require(inv.ClaimCard(player.Id, B, index).Status != 0, "illegal card accepted");
            var other = inv.ProfileFor("cards-other");
            Require(inv.ClaimCard(other.Id, B, 0).Status != 0 && inv.ClaimCard(player.Id, new string('f',32), 0).Status != 0, "unearned/cross-account claim");
            Require(inv.Economy(player.Id).Money == initial && inv.Economy(other.Id).Money == 114514, "bad claim changed wallet");
        });
        test("FAIL layout keeps one eligible real lose-table BP and four display-only cards", () => {
            var p = inv.ProfileFor("cards-fail"); var b = Prepare(p, A, winner: 2).Board!;
            Require(b.Grade == 6 && b.Cards.Count(c => c.Enabled) == 1 && b.Cards[2].Type == 3 && b.Cards[2].Row == 1, "wrong lose pool");
            Require(inv.ClaimCard(p.Id,A,0).Status != 0 && inv.ClaimCard(p.Id,A,2).Money == 114524, "FAIL awards" );
            samples["card_fail_disabled"] = Convert.ToBase64String(b.Disabled());
        });
        test("Training and unrelated modes do not invent MI2 cards", () => {
            var p = inv.ProfileFor("cards-tdm");
            foreach (byte mode in new byte[] {0,3,4,6,22,23,26,28})
                Require(Prepare(p, Guid.NewGuid().ToString("N"), mode: mode).Board == null, "unsupported mode received cards");
            var result = MatchResult.Parse(MatchRequest(p.Id), p.Id); var room = RoomFor(p.Id); room.Settings[2] = 0;
            bool failed = false;
            try { inv.CompleteMatch(p.Id, A, room, result, result.Payload(p,null)); } catch (InvalidDataException) { failed = true; }
            Require(failed, "PVE accepted as PVP");
        });
        test("Weighted BP draw retains original nonzero table indices at the upper boundary", () => {
            var p = inv.ProfileFor("cards-upper-weight"); var b = Prepare(p,A,choose: n => n-1).Board!;
            Require(b.Cards.Where(c => c.Enabled).All(c => c.Row == 3 && c.Amount == 40), "upper win boundary lost native ID");
            Require(inv.ClaimCard(p.Id,A,4).Added == 40, "upper BP reward not credited");
            b = Prepare(p,B,winner: 2,choose: n => n-1).Board!;
            Require(b.Cards[2].Row == 3 && b.Cards[2].Amount == 30, "upper lose boundary lost native ID");
        });
        test("Parallel card clicks can select and credit only one reward", () => {
            var p = inv.ProfileFor("cards-parallel"); Prepare(p,A);
            var claims = new CardClaim[4]; int[] choices = [0,1,3,4];
            Task.WaitAll(choices.Select((c,i) => Task.Run(() => claims[i] = new Inventory(root,inv.DbPath).ClaimCard(p.Id,A,c))).ToArray());
            Require(claims.All(c => c.Status == 0) && claims.Select(c => c.Board!.Selected).Distinct().Count() == 1 && claims.Sum(c => c.Added) == 10 && inv.Economy(p.Id).Money == 114524, "concurrent duplicate award");
        });
        test("Reward and selection roll back together if receipt persistence fails", () => {
            var p = inv.ProfileFor("cards-rollback"); Prepare(p,A);
            using (var db = new Database(inv.DbPath)) db.Query($"CREATE TRIGGER fail_card BEFORE UPDATE ON local_gashapon_rounds WHEN NEW.profile_id={p.Id} BEGIN SELECT RAISE(ABORT,'injected card persistence failure'); END");
            bool failed = false; try { inv.ClaimCard(p.Id,A,0); } catch (IOException) { failed = true; }
            Require(failed && inv.Economy(p.Id).Money == 114514, "partial reward committed");
            using (var db = new Database(inv.DbPath)) { Require(db.Query("SELECT selected FROM local_gashapon_rounds WHERE profile_id=?",p.Id).Single()[0] == "-1", "selection survived rollback"); db.Query("DROP TRIGGER fail_card"); }
            Require(inv.ClaimCard(p.Id,A,1).Added == 10, "retry lost prize");
        });
        test("Wallet saturation retains the uncredited BP instead of wrapping or losing it", () => {
            var p = inv.ProfileFor("cards-overflow"); Prepare(p,A);
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_wallet SET game_money=? WHERE profile_id=?",uint.MaxValue-3,p.Id);
            var claim = inv.ClaimCard(p.Id,A,0);
            Require(claim.Money == uint.MaxValue && claim.Added == 3 && claim.Board!.Owed == 7, "overflow/lost BP");
            using (var db = new Database(inv.DbPath)) db.Query("UPDATE local_wallet SET game_money=0 WHERE profile_id=?",p.Id);
            claim = inv.ClaimCard(p.Id,A,4);
            Require(claim.Added == 7 && claim.Board!.Owed == 0 && claim.Board.Credited == 10 && claim.Board.Selected == 0 && inv.ClaimCard(p.Id,A,1).Added == 0, "deferred/replay award");
        });
        test("Reconnect resolves a persisted unfinished draw once, scoped to its account", () => {
            var p = inv.ProfileFor("cards-reconnect"); Prepare(p,A);
            var other = inv.ProfileFor("cards-reconnect-other"); Prepare(other,A);
            var restarted = new Inventory(root,inv.DbPath); restarted.RecoverCards(p.Id); restarted.RecoverCards(p.Id);
            Require(restarted.Economy(p.Id).Money == 114524 && restarted.Economy(other.Id).Money == 114514, "reconnect duplicate/isolation");
        });
        ulong clock = 1000; var lobby = new LobbySession(inv, [], _ => { }, clock: () => clock); uint sequence = 1;
        List<Packet> Handle(string n, byte[] b) => CardPackets(lobby.Handle(new Packet(Id(n),sequence++,b)));
        var live = inv.ProfileFor("cards-lobby");
        void Start()
        {
            Handle("packet_req_create_room", Join(Wide("攻坚战"),Bytes(1,15,1,0,0,4,0,0,0,0),Wide(""),U16(0),U16(1200),Bytes(1,0)));
            Handle("packet_gs_req_startgame",[]); Handle("packet_gs_res_start_countdown",[]);
        }
        test("Full native lobby chain sends grade and disabled cards BEFORE the combined match EOR and keeps EOR open for card draw", () => {
            Handle("packet_login",Wide("cards-lobby"));
            Require(Handle("pakcet_gs_req_gashapon_click_card",Bytes(0)).Single().Payload[0] != 0, "unearned click");
            Start(); Handle("packet_req_finish_one_round",Zero(4));
            uint beforeMatch = inv.Economy(live.Id).Money;
            var packets = Handle("packet_req_end_of_round",MatchRequest(live.Id));
            var kinds = packets.Select(p => p.Kind).ToList();
            int atEor = kinds.IndexOf(Id("packet_pvp_eor_data"));
            Require(atEor >= 2 && kinds[0] == Id("packet_gs_notify_gamerank") && kinds[1] == Id("packet_gs_notify_disabled_card"), "EOR/grade/card order");
            Require(Handle("packet_req_end_of_round",MatchRequest(live.Id)).Single().Payload.SequenceEqual(packets[atEor].Payload), "duplicate EOR changed");
            // Native EOR stays open with no forced kickback; card clicks work live.
            clock += 10;
            Require(lobby.Pulse().Length == 0 && inv.Economy(live.Id).Money == beforeMatch, "unexpected forced kickback or premature draw");
            var rejected = Handle("pakcet_gs_req_gashapon_click_card",Join(Bytes(2),Zero(4)));
            Require(rejected.Single().Payload[0] == 1, "disabled centre card accepted");
            var clicked = Handle("pakcet_gs_req_gashapon_click_card",Bytes(0));
            Require(clicked.Any(p => p.Kind == Id("packet_gs_res_gashapon_click_card") && p.Payload[0] == 0) &&
                clicked.Any(p => p.Kind == Id("packet_gs_notify_gashapon_open_card")), "live EOR card click failed");
            uint money = inv.Economy(live.Id).Money;
            Require(money > beforeMatch, "clicked card did not credit BP");
            Handle("pakcet_gs_req_gashapon_click_card",Bytes(4));
            Require(inv.Economy(live.Id).Money == money && Handle("packet_req_wait_stage",Zero(9))[0].Kind == Id("packet_res_wait_stage"), "return or replay failed");
        });
        test("A second round auto-settles an unclaimed draw after the native 45-second timeout and never repeats it", () => {
            Start(); uint money = inv.Economy(live.Id).Money;
            Handle("packet_req_end_of_round",MatchRequest(live.Id));
            clock += 44;
            Require(lobby.Pulse().Length == 0 && inv.Economy(live.Id).Money == money, "card timeout fired before 45 seconds");
            clock += 2;
            var timed = CardPackets(lobby.Pulse());
            Require(timed.Any(p => p.Kind == Id("packet_gs_notify_gashapon_open_card")) && inv.Economy(live.Id).Money > money, "45s timeout did not auto-award draw");
            uint after = inv.Economy(live.Id).Money; clock += 200;
            Require(lobby.Pulse().Length == 0 && inv.Economy(live.Id).Money == after, "timeout repeated");
            Handle("packet_req_wait_stage",Zero(9));
        });
        test("Leaving or disconnecting after EOR cannot discard or duplicate the earned draw", () => {
            Start(); uint before = inv.Economy(live.Id).Money;
            Handle("packet_req_end_of_round",MatchRequest(live.Id));
            Handle("packet_req_switch_to_lobby",[]);
            uint money = inv.Economy(live.Id).Money;
            Require(money > before, "switch_to_lobby discarded draw");
            Handle("packet_req_switch_to_lobby",[]);
            Require(inv.Economy(live.Id).Money == money, "repeated leave duplicated draw");
            Start(); before = inv.Economy(live.Id).Money;
            Handle("packet_req_end_of_round",MatchRequest(live.Id));
            lobby.Close(); uint closed = inv.Economy(live.Id).Money; lobby.Close();
            Require(closed > before && inv.Economy(live.Id).Money == closed, "disconnect lost/duplicated draw");
        });
        test("Failed deck generation leaves no partial result receipt or card board", () => {
            var p = inv.ProfileFor("cards-prepare-rollback"); bool failed = false;
            try { Prepare(p,A,choose: _ => -1); } catch (InvalidDataException) { failed = true; }
            using var db = new Database(inv.DbPath);
            Require(failed && db.Query("SELECT COUNT(*) FROM local_match_results WHERE profile_id=?",p.Id).Single()[0] == "0" && db.Query("SELECT COUNT(*) FROM local_gashapon_rounds WHERE profile_id=?",p.Id).Single()[0] == "0", "partial board preparation");
        });
        return samples;
    }
}
