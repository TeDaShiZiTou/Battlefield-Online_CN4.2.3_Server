namespace BfoOffline;

// The shipped crash handler asks MiniDumpWriteDump for a normal (small) dump,
// which stores registers and stack only. Every round-end fault so far died on
// a corrupted std::wstring inside game_result_item, and the owning heap page is
// simply not part of a small dump, so the corruption could not be traced.
//
// The same handler already contains the full-memory branch (it selects
// MiniDumpWithFullMemory when the global dump level at 0x850D10 is not 0/1),
// so making the default branch use that value needs no new code: one immediate
// in the mov that stores the dump type is switched from 1 to 2.
//
// The patch changes nothing at run time. It only decides how much memory the
// engine saves when it is already crashing.
internal static class CrashDumpPatch
{
    internal const int Site = 0x1A499F;
    internal static readonly byte[] Normal = Platform.FromHex("c785c0a5ffff01000000");
    internal static readonly byte[] Full = Platform.FromHex("c785c0a5ffff02000000");

    internal static byte[] Patch(byte[] before, bool full = true) =>
        NativeFeatures.PatchImage(before, [new(Site, Normal, Full)], full);

    internal static object Install(string root, bool full = true)
    {
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        byte[] before = File.ReadAllBytes(path), after = Patch(before, full);
        bool changed = !before.AsSpan().SequenceEqual(after);
        if (changed)
        {
            string backup = Path.Combine(root, "evidence", "roundend-crash-20261023", "before",
                "BFOClient.exe." + Atomic.Hash(before) + ".bak");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) File.WriteAllBytes(backup, before);
            Atomic.Write(path, after);
        }
        return new
        {
            success = true,
            path,
            changed,
            full_dump = full,
            before_sha256 = Platform.ToHex(Platform.Sha256(before)),
            after_sha256 = Platform.ToHex(Platform.Sha256(after))
        };
    }
}
