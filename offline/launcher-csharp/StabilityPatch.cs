using System.Buffers.Binary;
using System.Diagnostics;

namespace BfoOffline;

// Verified native crash fixes in BFO.MainDLL.dll discovered during runtime audit:
//   1. VoiceMessages_playSoldierVO (RVA 0x399202):
//      When team - 1 > 1 (invalid team), shipped code stores -1 in [esp+0x14] and
//      still falls through to 0x399284 `mov ecx, [ebp + eax*8 + 0x269C]`, causing
//      an out-of-bounds read at [ebp + 0x2694]. Redirect `ja 0x39920a` (77 06) to
//      `ja 0x3991db` (77 D7) to return -1 cleanly.
//   2. VoiceMessages distance scan (RVA 0x398F66):
//      When a voice entry pointer [edi] is null, shipped code jumps to 0x398F66
//      (`xor ecx, ecx`) and immediately executes `mov edx, [ecx]` (null deref AV).
//      Replace `xor ecx, ecx` (33 C9) with `jmp 0x398FB4` (EB 4C) to skip the null
//      slot and continue the 2-entry loop cleanly.
internal static class StabilityPatch
{
    internal static readonly Patch[] MainDllFixes =
    [
        new(0x399202, Platform.FromHex("7706"), Platform.FromHex("77d7")),
        new(0x398F66, Platform.FromHex("33c9"), Platform.FromHex("eb4c")),
    ];

    internal static bool IsInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        foreach (var p in MainDllFixes)
        {
            if (!image.AsSpan(pe.Offset(p.Rva, p.New.Length), p.New.Length).SequenceEqual(p.New))
                return false;
        }
        return true;
    }

    internal static byte[] Patch(byte[] before, bool install = true) =>
        NativeFeatures.PatchImage(before, MainDllFixes, install);

    internal static object Describe(byte[] image) => new
    {
        installed = IsInstalled(image),
        patches = MainDllFixes.Select(p => new
        {
            rva = $"0x{p.Rva:x}",
            applied = image.AsSpan(new PeImage(image).Offset(p.Rva, p.New.Length), p.New.Length).SequenceEqual(p.New),
        }).ToArray(),
    };

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新稳定性修复补丁。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFO.MainDLL.dll"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("运行库必须位于单机版私有目录：" + path);
        byte[] before = File.ReadAllBytes(path), after = Patch(before, install);
        bool changed = !before.SequenceEqual(after);
        string? backup = null;
        if (changed)
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "BFO.MainDLL.dll." + Atomic.Hash(before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("BFO.MainDLL.dll 备份校验失败。");
            Atomic.Write(path, after);
        }
        return new { success = true, path, changed, installed = IsInstalled(after), backup, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after) };
    }
}
