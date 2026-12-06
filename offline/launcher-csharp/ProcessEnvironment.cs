using System.Collections;

namespace BfoOffline;

// .NET Framework builds ProcessStartInfo.EnvironmentVariables by copying
// Environment.GetEnvironmentVariables() into a case-insensitive StringDictionary.
// When the parent process exports both "HTTPS_PROXY" and "https_proxy" (proxy
// clients, IDE sandboxes and CI shells all do this) that copy throws
// ArgumentException("An item with the same key has already been added") before a
// single child process is created, and the launcher reports a start failure.
// Windows itself treats the two spellings as one variable, so collapsing them to
// a single entry is lossless for the game and keeps the launcher usable no matter
// what environment it is started from.
internal static class ProcessEnvironment
{
    // Collapses names that differ only by case and returns how many copies were
    // dropped. Idempotent: a second call returns 0.
    internal static int CollapseDuplicateNames()
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            string name = (string)entry.Key;
            if (!groups.TryGetValue(name, out var names))
            {
                groups[name] = names = new List<string>();
                values[name] = (string?)entry.Value;
            }
            names.Add(name);
        }

        int collapsed = 0;
        foreach (var group in groups)
        {
            if (group.Value.Count < 2) continue;
            string keep = group.Value[0];
            string? value = values[group.Key];
            // Delete every spelling first: the Win32 delete is case-insensitive and
            // may drop the entry we want to keep, so the survivor is re-added after.
            foreach (string name in group.Value) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable(keep, value);
            collapsed += group.Value.Count - 1;
        }
        return collapsed;
    }

    internal static bool HasDuplicateNames()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (!seen.Add((string)entry.Key)) return true;
        return false;
    }
}
