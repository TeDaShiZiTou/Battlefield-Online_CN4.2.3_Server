using System.Text;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static void BotPlannerTests(Action<string,Action> test)
    {
        var empty = new Dictionary<string,string>();
        BotSpawnPoint[] spawns = [new("side1", 1), new("side2", 101)];
        BotControlPoint[] controls = [new(1, "cp1", 1), new(101, "cp2", 2)];
        test("C# BOT planner balances map totals 2 3 16 32 64 100 counting the sole human", () => {
            foreach (string mode in new[] { "gpm_tdm", "gpm_nmt", "gpm_cq1" })
            foreach (int capacity in new[] { 2, 3, 16, 32, 64, 100 })
            foreach (int humanTeam in new[] { 1, 2 })
            {
                var planner = new BotPlanner(); var roster = new List<BotPlayer> { new(1, humanTeam, false) }; int next = 2;
                for (int tick = 0; tick < 300; tick++)
                {
                    var plan = planner.Plan("round", true, true, mode, capacity, roster, spawns, controls, empty);
                    if (plan.Length == 0) break;
                    Require(plan.GroupBy(p => p.Team).All(g => g.Count() == 1), "too many native requests per side/tick");
                    foreach (var add in plan) { int id = next++; planner.Acknowledge("round", add.Ticket, id); roster.Add(new(id, add.Team, true)); }
                    Require(roster.Count <= capacity, "overfilled room");
                }
                Require(roster.Count == capacity && roster.Count(p => p.Team == 1) == capacity / 2 && roster.Count(p => p.Team == 2) == capacity - capacity / 2, "unbalanced total");
            }
        });
        test("every supported mode and total population 2..100 fills exactly once for either human team", () => {
            foreach (string mode in BotPlanner.Modes)
            foreach (int capacity in Enumerable.Range(2, 99))
            foreach (int humanTeam in new[] { 1, 2 })
            {
                string generation = $"{mode}-{capacity}-{humanTeam}";
                var planner = new BotPlanner(); var roster = new List<BotPlayer> { new(1, humanTeam, false) }; int next = 2;
                for (int tick = 0; tick < 150; tick++)
                {
                    var plan = planner.Plan(generation, true, true, mode, capacity, roster, spawns, controls, empty);
                    if (plan.Length == 0) break;
                    Require(plan.GroupBy(p => p.Team).All(g => g.Count() == 1), "too many native requests per side/tick");
                    foreach (var add in plan)
                    {
                        planner.Acknowledge(generation, add.Ticket, next);
                        roster.Add(new(next++, add.Team, true));
                    }
                    Require(roster.Count <= capacity, $"population overrun at {mode}/{capacity}");
                }
                int teamOne = capacity / 2, teamTwo = capacity - teamOne;
                Require(roster.Count == capacity && roster.Count(p => p.Team == 1) == teamOne && roster.Count(p => p.Team == 2) == teamTwo,
                    $"population/team split failed at {mode}/{capacity}/human-team-{humanTeam}");
                Require(planner.Plan(generation, true, true, mode, capacity, roster, spawns, controls, empty).Length == 0,
                    $"full population emitted extra BOTs at {mode}/{capacity}");
            }
        });
        test("100-player map fills exactly 50 vs 50 including the single human", () => {
            var planner = new BotPlanner(); var roster = new List<BotPlayer> { new(1, 1, false) }; int next = 2;
            for (int tick = 0; tick < 300; tick++)
            {
                var plan = planner.Plan("fifty-v-fifty", true, true, "gpm_tdm", 100, roster, spawns, controls, empty);
                if (plan.Length == 0) break;
                foreach (var add in plan) { int id = next++; planner.Acknowledge("fifty-v-fifty", add.Ticket, id); roster.Add(new(id, add.Team, true)); }
            }
            Require(roster.Count == 100 && roster.Count(p => p.Team == 1) == 50 && roster.Count(p => p.Team == 2) == 50,
                "map population must total 100 with 50 players on each side");
            bool rejected = false;
            try { new BotPlanner().Plan("over-limit", true, true, "gpm_tdm", 101, [new(1, 1, false)], spawns, controls, empty); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected, "map population above 100 was accepted");
        });
        test("C# BOT policy reserves native requests before asynchronous acknowledgement and never times out into duplicates", () => {
            var planner = new BotPlanner(); BotPlayer[] roster = [new(1, 1, false)];
            int added = 0;
            for (int tick = 0; tick < 500; tick++) added += planner.Plan("slow", true, true, "gpm_tdm", 16, roster, spawns, controls, empty).Length;
            Require(added == 15 && planner.Pending.Length == 15, "pending overfill");
            foreach (var item in planner.Pending) planner.Acknowledge("slow", item.Ticket, -1);
            Require(planner.Plan("slow", true, true, "gpm_tdm", 16, roster, spawns, controls, empty).Length == 2, "explicit rejection did not release slots");
        });
        test("C# BOT policy preserves human slot and does not act in training disabled unknown or multiplayer sessions", () => {
            foreach (var flags in new[] { (true, false, "gpm_tdm"), (false, true, "gpm_nmt"), (true, true, "training") })
                Require(new BotPlanner().Plan("x", flags.Item1, flags.Item2, flags.Item3, 16, [new(1, 1, false)], spawns, controls, empty).Length == 0, "training/disabled action");
            foreach (BotPlayer[] roster in new BotPlayer[][] { [], [new(1, 1, true)], [new(1, 0, false)], [new(1, 1, false), new(2, 2, false)] })
                Require(new BotPlanner().Plan("x", true, true, "gpm_tdm", 16, roster, spawns, controls, empty).Length == 0, "non-sole-human action");
            Require(new BotPlanner().Plan("x", true, true, "gpm_tdm", 1, [new(1, 1, false)], spawns, controls, empty).Length == 0, "one slot action");
        });
        test("C# BOT spawn resolver follows explicit controlPointId and LIVE ownership rather than names or cached teams", () => {
            var links = new Dictionary<string,string> { ["tdm_usa_named_but_captured"] = "cp1" };
            BotSpawnPoint[] points = [new("root_rus", 1), new("root_usa", 101), new("tdm_usa_named_but_captured", null), new("neutral", 5, 1)];
            BotControlPoint[] live = [new(1, "cp1", 1), new(101, "cp2", 2), new(5, "neutral", 0)];
            var original = BotPlanner.ResolveSpawns(points, live, links);
            Require(original[1].Contains("root_rus") && original[1].Contains("tdm_usa_named_but_captured") && original[2].Contains("root_usa") && !original.Values.SelectMany(v => v).Contains("neutral"), "root spawn links");
            var changed = BotPlanner.ResolveSpawns(points, live.Select(p => p.Id == 1 ? p with { Team = 2 } : p), links);
            Require(changed[1].Length == 0 && changed[2].Length == 3, "cached spawn ownership");
            Require(BotPlanner.ResolveSpawns(points, [], links).Values.All(v => v.Length == 0), "guessed missing CP ownership");
        });
        test("C# BOT policy holds slots with missing team spawns and starts using them after live spawn registration", () => {
            var planner = new BotPlanner(); BotPlayer[] roster = [new(1, 1, false)];
            var first = planner.Plan("x", true, true, "gpm_nmt", 16, roster, [spawns[0]], controls, empty);
            Require(first.Length == 1 && first[0].Team == 1, "invented enemy spawn");
            var second = planner.Plan("x", true, true, "gpm_nmt", 16, roster, spawns, controls, empty);
            Require(second.Any(p => p.Team == 2) && second.All(p => spawns.Any(s => s.Name == p.Spawn)), "live spawn update ignored");
        });
        test("C# BOT policy resets reservations across maps ignores old replies and releases only materialized engine IDs", () => {
            var planner = new BotPlanner(); BotPlayer[] roster = [new(1, 1, false)];
            var first = planner.Plan("one", true, true, "gpm_tdm", 4, roster, spawns, controls, empty);
            planner.Acknowledge("one", first[0].Ticket, 7); planner.Acknowledge("one", first[0].Ticket, 7);
            planner.Plan("one", true, true, "gpm_tdm", 4, roster.Concat([new BotPlayer(7, first[0].Team, true)]), spawns, controls, empty);
            Require(!planner.Pending.Any(p => p.EngineId == 7), "visible engine ID still reserved");
            var next = planner.Plan("two", true, true, "gpm_nmt", 4, roster, spawns, controls, empty);
            planner.Acknowledge("one", first[1].Ticket, 8); Require(planner.Pending.Length == next.Length && planner.Pending.All(p => p.EngineId == null), "stale round reply");
        });
        test("C# BOT map parser derives root spawn associations from original commands and rejects ambiguous mappings", () => {
            string script = "ObjectTemplate.create ControlPoint cp1\r\nObjectTemplate.controlPointId 1\r\nObjectTemplate.create SpawnPoint root\r\nObjectTemplate.setControlPointId 1\r\n";
            Require(BotMapAudit.Parse([script])["root"] == "cp1", "map parser link");
            Require(!BotMapAudit.Parse([script, script.Replace("ControlPoint cp1", "ControlPoint cp2")]).ContainsKey("root"), "ambiguous CP name");
        });
        test("map BOT config caps selected total population at 100 and disables training/waiting", () => {
            foreach (byte size in Enumerable.Range(0, 256).Select(value => (byte)value))
            {
                var room = new Room { State = "starting" }; room.Settings[2] = 1; room.Settings[5] = size;
                Require(LobbySession.BotConfiguration(room).Contains("enabled=1\ncapacity=" + Math.Min(Math.Max((int)size, 1), 100) + "\n"), "selected map total population");
                room.Settings[2] = 0; Require(LobbySession.BotConfiguration(room).StartsWith("enabled=0\n"), "training bots enabled");
                room.Settings[2] = 1; room.State = "waiting"; Require(LobbySession.BotConfiguration(room).StartsWith("enabled=0\n"), "waiting bots enabled");
            }
        });
    }
    internal static object VerifyBots(string root)
    {
        var tests = new List<string>(); BotPlannerTests((name, action) => { action(); tests.Add(name); });
        var audit = BotMapAudit.Read(root);
        Require(audit.Links.Count == 16 && audit.Links.Values.Sum(v => v.Count) == 1081, "map coverage");
        Require(audit.Links["bt_tdm_03"]["cpname_bt_tdm_rusbase_1"] == "cpname_bt_tdm_rusbase", "real TDM spawn link");
        Require(audit.Links["bnmt_01"]["spname_mnt_mi_01_01"] == "cpname_mnt_mi_01", "real NMT spawn link");
        string pythonRoot = Path.Combine(root, "runtime", "python", "bf2");
        string module = Path.Combine(pythonRoot, "offline_bots.py"), init = Path.Combine(pythonRoot, "__init__.py");
        string links = Path.Combine(pythonRoot, "offline_spawn_links.py");
        string source = Path.Combine(root, "tools", "offline_bots.py"), old = File.ReadAllText(module);
        string playerManagerPath = Path.Combine(pythonRoot, "PlayerManager.py");
        string playerManager = File.ReadAllText(playerManagerPath);
        bool oldGenerator = System.Text.RegularExpressions.Regex.IsMatch(old, @"dict\(line\.strip\(\)\.split\([^\r\n]*\bfor line in file if");
        bool sourceSynchronized = File.Exists(source) && Atomic.Hash(File.ReadAllBytes(source)) == Atomic.Hash(File.ReadAllBytes(module));
        bool rootSpawnResolution = File.Exists(links) && old.Contains("import bf2.offline_spawn_links") && old.Contains("getTemplateProperty('controlPointId')");
        bool engineBridge = File.ReadAllText(Path.Combine(pythonRoot, "GameLogic.py")).Contains("host.ai_addBot");
        bool noPendingExpiry = old.Contains("if ident not in indices]") && !old.Contains("now - stamp < 15");
        bool liveRosterIteration = playerManager.Contains("indices = list(host.pmgr_getPlayers())") && !playerManager.Contains("if index > 63: index = 255");
        Require(!oldGenerator, "embedded Python 2.3 controller must not use generator expressions");
        Require(sourceSynchronized, "deployed BOT controller matches reviewed source");
        Require(rootSpawnResolution, "TDM/NMT root spawns resolve through live control-point links");
        Require(engineBridge, "original engine Python API exposes addBot");
        Require(noPendingExpiry, "embedded BOT reservations never expire into duplicate native requests during slow loading");
        Require(liveRosterIteration, "player iteration follows authoritative engine IDs rather than guessed capacity bounds");
        Require(File.ReadAllText(init).Contains("import bf2.offline_bots"), "BOT controller is registered by the engine entrypoint");
        string aiPath = Path.Combine(root, "runtime", "mods", "bfo", "ai.vfs");
        byte[] archive = File.ReadAllBytes(aiPath);
        var (_, _, entries) = EafsArchive.ReadDirectory(archive);
        var defaults = entries.Single(e => e.Name.Equals("aidefaultmultiplayer.ai", StringComparison.OrdinalIgnoreCase));
        string ai = Encoding.ASCII.GetString(EafsArchive.Extract(archive, defaults));
        Require(ai.Contains("aiSettings.setAutoSpawnBots 0"), "multiplayer automatic spawn disabled (by entry name)");
        return new { success = true, scope = "static-runtime-validation; no game launch", implementation = "C# checks + embedded Python 2.3 adapter", count = tests.Count, tests,
            maps = audit.Sources, map_count = audit.Sources.Length, spawn_links = audit.Sources.Sum(s => s.Links),
            embedded_controller = new { path = module, sha256 = Atomic.Hash(File.ReadAllBytes(module)), python23_compatible = !oldGenerator,
                source_synchronized = sourceSynchronized, root_spawn_resolution = rootSpawnResolution, add_bot_api_present = engineBridge,
                pending_requests_do_not_expire = noPendingExpiry,
                player_iteration_uses_live_native_ids = liveRosterIteration,
                registered = File.ReadAllText(init).Contains("import bf2.offline_bots"), auto_spawn_disabled = ai.Contains("aiSettings.setAutoSpawnBots 0") },
            runtime_bot_fill_verified = false, game_started = false, production_files_modified = false,
            remaining = "Static checks confirm the embedded BOT adapter and TDM/NMT live-spawn mapping; in-game spawning still requires manual gameplay verification." };
    }
}
