using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BfoOffline;

internal sealed record BotMapEvidence(string Map, string Sha256, int Scripts, int Links);
internal sealed record BotMapResult(Dictionary<string,Dictionary<string,string>> Links, BotMapEvidence[] Sources);

internal static class BotMapAudit
{
    internal static Dictionary<string,string> Parse(IEnumerable<string> scripts)
    {
        var spawns = new Dictionary<string,HashSet<int>>(StringComparer.Ordinal);
        var controls = new Dictionary<int,HashSet<string>>();
        foreach (string script in scripts)
        {
            foreach (string block in Regex.Split(script, @"(?im)^ObjectTemplate\.create\s+").Skip(1))
            {
                string[] first = block.Split('\r', '\n')[0].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (first.Length != 2) continue;
                bool spawn = first[0].Equals("SpawnPoint", StringComparison.OrdinalIgnoreCase);
                if (!spawn && !first[0].Equals("ControlPoint", StringComparison.OrdinalIgnoreCase)) continue;
                string expression = spawn ? @"(?im)^ObjectTemplate\.setControlPointId\s+(-?\d+)\s*$" : @"(?im)^ObjectTemplate\.controlPointId\s+(-?\d+)\s*$";
                var ids = Regex.Matches(block, expression);
                if (ids.Count != 1 || !int.TryParse(ids[0].Groups[1].Value, out int id) || id < 0) continue;
                if (spawn)
                {
                    if (!spawns.TryGetValue(first[1], out var values)) spawns.Add(first[1], values = new()); values.Add(id);
                }
                else
                {
                    if (!controls.TryGetValue(id, out var names)) controls.Add(id, names = new(StringComparer.Ordinal)); names.Add(first[1]);
                }
            }
        }
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var spawn in spawns)
            if (spawn.Value.Count == 1 && controls.TryGetValue(spawn.Value.Single(), out var names) && names.Count == 1) result.Add(spawn.Key, names.Single());
        return result;
    }
    internal static BotMapResult Read(string root)
    {
        // Prior offset inventory only supplies locations. Every input archive
        // AND decompressed script is authenticated against current served maps.
        string audit = Path.Combine(root, "evidence", "active-bots423-validation", "spawn-link-sources.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(audit));
        var maps = new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal); var sources = new List<BotMapEvidence>();
        foreach (var map in doc.RootElement.EnumerateObject())
        {
            if (Path.GetFileName(map.Name) != map.Name || !map.Name.EndsWith(".vfs", StringComparison.Ordinal)) throw new InvalidDataException("invalid map inventory path");
            string path = Path.Combine(root, "runtime", "mods", "bfo", "levels", map.Name);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string digest = Platform.ToHex(Platform.Sha256(file)).ToLowerInvariant();
            if (digest != map.Value.GetProperty("sha256").GetString()) throw new InvalidDataException("map archive changed: " + map.Name);
            var scripts = new List<string>();
            foreach (var stream in map.Value.GetProperty("scripts").EnumerateArray())
            {
                long offset = long.Parse(stream.GetProperty("offset").GetString()!.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (offset < 0 || offset >= file.Length) throw new InvalidDataException("invalid map script offset");
                file.Position = offset;
                using var zip = new ZLibStream(file, CompressionMode.Decompress, true);
                using var data = new MemoryStream(); byte[] buffer = new byte[8192]; int count;
                while ((count = zip.Read(buffer, 0, buffer.Length)) != 0)
                { if (data.Length + count > 1024 * 1024) throw new InvalidDataException("map script over analysis bound"); data.Write(buffer, 0, count); }
                byte[] bytes = data.ToArray();
                if (Atomic.Hash(bytes) != stream.GetProperty("sha256").GetString()) throw new InvalidDataException("map script changed: " + map.Name);
                scripts.Add(Encoding.ASCII.GetString(bytes));
            }
            var links = Parse(scripts); if (links.Count != map.Value.GetProperty("links").GetInt32()) throw new InvalidDataException("map link coverage changed: " + map.Name);
            string name = Path.GetFileNameWithoutExtension(map.Name).ToLowerInvariant(); maps.Add(name, links); sources.Add(new(name, digest, scripts.Count, links.Count));
        }
        return new(maps, sources.ToArray());
    }
}
