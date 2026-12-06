namespace BfoOffline;

internal sealed record BotPlayer(int Id, int Team, bool IsAi);
internal sealed record BotControlPoint(int Id, string Name, int Team);
internal sealed record BotSpawnPoint(string Name, int? ControlPoint, int ParentTeam = 0);
internal sealed record BotAddition(string Ticket, int Team, string Spawn);
internal sealed record BotPending(string Ticket, int Team, int? EngineId);

// Managed POLICY, not an injected engine controller. Until an authoritative
// main-thread native bridge is implemented, production must NOT claim this
// planner has created AI players. All snapshots must come from live engine APIs.
internal sealed class BotPlanner
{
    private string round = "";
    private readonly List<BotPending> pending = new();
    internal BotPending[] Pending => pending.ToArray();
    internal static readonly string[] Modes = ["gpm_cq", "gpm_cq1", "gpm_tdm", "gpm_esc", "gpm_ab", "gpm_ttd", "gpm_tnk", "gpm_sql", "gpm_nmt"];
    internal static Dictionary<int,string[]> ResolveSpawns(IEnumerable<BotSpawnPoint> points,
        IEnumerable<BotControlPoint> controlPoints, IReadOnlyDictionary<string,string> links)
    {
        var cps = controlPoints.ToArray(); var selected = new List<(int Team, string Name)>();
        foreach (var point in points)
        {
            int team;
            if (point.ControlPoint.HasValue)
            {
                var owners = cps.Where(cp => cp.Id == point.ControlPoint.Value).ToArray();
                if (owners.Length != 1) continue; team = owners[0].Team;
            }
            else if (links.TryGetValue(point.Name, out string name))
            {
                var owners = cps.Where(cp => cp.Name == name).ToArray();
                if (owners.Length != 1) continue; team = owners[0].Team;
            }
            else team = point.ParentTeam;
            if (team is 1 or 2) selected.Add((team, point.Name));
        }
        return new() { [1] = selected.Where(p => p.Team == 1).Select(p => p.Name).Distinct().Order().ToArray(),
            [2] = selected.Where(p => p.Team == 2).Select(p => p.Name).Distinct().Order().ToArray() };
    }
    internal BotAddition[] Plan(string generation, bool enabled, bool ordinaryRoom, string mode, int capacity,
        IEnumerable<BotPlayer> players, IEnumerable<BotSpawnPoint> spawns, IEnumerable<BotControlPoint> controls,
        IReadOnlyDictionary<string,string> links)
    {
        if (generation != round) { round = generation; pending.Clear(); }
        if (!enabled || !ordinaryRoom || generation == "" || !Modes.Contains(mode)) { pending.Clear(); return []; }
        if (capacity < 1 || capacity > 100) throw new InvalidDataException("map BOT capacity must be 1..100 total participants");
        var roster = players.ToArray();
        if (roster.Select(p => p.Id).Distinct().Count() != roster.Length) throw new InvalidDataException("duplicate live player IDs");
        var humans = roster.Where(p => !p.IsAi).ToArray();
        if (humans.Length != 1 || roster.Any(p => p.Team is not (1 or 2))) return [];
        pending.RemoveAll(p => p.EngineId.HasValue && roster.Any(live => live.Id == p.EngineId.Value));
        if (capacity == 1 || roster.Length + pending.Count >= capacity) return [];
        var points = ResolveSpawns(spawns, controls, links); var result = new List<BotAddition>();
        for (int team = 1; team <= 2; team++)
        {
            int target = team == 1 ? capacity / 2 : capacity - capacity / 2;
            int occupied = roster.Count(p => p.Team == team) + pending.Count(p => p.Team == team);
            if (occupied >= target || points[team].Length == 0 || roster.Length + pending.Count >= capacity) continue;
            string ticket = Guid.NewGuid().ToString("N"), spawn = points[team][occupied % points[team].Length];
            // Reserve BEFORE native dispatch. No timer expiry silently releases
            // a slot while the engine event may still be queued for execution.
            pending.Add(new(ticket, team, null)); result.Add(new(ticket, team, spawn));
        }
        return result.ToArray();
    }
    internal void Acknowledge(string generation, string ticket, int engineId)
    {
        if (generation != round) return; // Delayed replies from a previous map.
        int index = pending.FindIndex(p => p.Ticket == ticket);
        if (index < 0) throw new InvalidDataException("unknown BOT reservation");
        if (engineId < 0) { pending.RemoveAt(index); return; }
        if (pending[index].EngineId.HasValue)
        {
            if (pending[index].EngineId == engineId) return;
            throw new InvalidDataException("BOT acknowledgement changed its player ID");
        }
        if (pending.Any(p => p.EngineId == engineId)) throw new InvalidDataException("duplicate BOT engine ID");
        pending[index] = pending[index] with { EngineId = engineId };
    }
}
