using System.Diagnostics;

namespace BfoOffline;

internal sealed record ClientUiCleanupPlan(
    string Path,
    byte[] Before,
    byte[] After,
    bool AlreadyInstalled,
    bool InstalledAfter);

// Verified against offline/runtime/BFOClient.exe (PE32/x86, ImageBase 0x00400000,
// TimeDateStamp 0x502E27D2, IMAGE_FILE_RELOCS_STRIPPED):
//
// 1. In-game loading debug overlay ("map id : %d, mode id : %d, level : %d, max_count : %d"):
//    - VA 0x0053455B (RVA 0x13455B, 35 bytes) calls GetUiManager (0x00408E73) and invokes
//      vtable+0x98 (0x00408ECC, PrintDebugA) with format string VA 0x0079ACF8.
//    - VA 0x0053457E..0x00534587 reloads eax = [esi+2Ch] and ecx = [0x0083CEA4].
//    - VA 0x00534588 (RVA 0x134588, 3 bytes) executes `add esp, 18h` for the 6 cdecl args.
//    - No jumps target 0x0053455B..0x0053458A, no EH state changes across this span, and
//      0x00534578 is the sole call to vtable+0x98 in BFOClient.exe.
//    - Patching 0x13455B to `jmp short +0x21` (landing on 0x0053457E) + 33 NOPs and
//      0x134588 to 3 NOPs removes the debug overlay call cleanly with zero net stack delta.
//
// 2. Main window title suffix ("战地风云Online - BFO (vkr.4.2.3..., pid: ...)"):
//    - BFO.MainDLL.dll creates the window with title "BFO (v..., pid: ...)".
//    - BFOClient.exe VA 0x00405FFA (called once from 0x00407B77) reads that title via
//      GetWindowTextW, resolves localization key "fe_com_tit_cod_gme" ("战地风云Online"),
//      formats via 0x00599203 (MSVCR90!vswprintf_s) using UTF-16LE format VA 0x00781C3C
//      (RVA 0x381C3C, L"%s - %s\0"), and calls SetWindowTextW.
//    - VA 0x00781C3C has only one reference in the entire image (VA 0x00406059).
//    - Changing L"%s - %s\0" to L"%s\0..." causes vswprintf_s to emit only the first %s
//      ("战地风云Online") while keeping the stack cleanup and EH frame untouched.
internal static class ClientUiCleanupPatch
{
    internal const uint ExpectedImageBase = 0x00400000;
    internal const int MapInfoCallRva = 0x13455B;
    internal const int MapInfoStackCleanupRva = 0x134588;
    internal const int WindowTitleFormatRva = 0x381C3C;

    internal static readonly byte[] MapInfoCallOriginal = Platform.FromHex(
        "e81349edff0fb656348b08520fb6562c53520fb656295268f8ac790050ff9198000000");

    internal static readonly byte[] MapInfoCallPatched = Wire.Join(
        new byte[] { 0xEB, 0x21 },
        Enumerable.Repeat((byte)0x90, 33).ToArray());

    internal static readonly byte[] MapInfoStackOriginal = Platform.FromHex("83c418");
    internal static readonly byte[] MapInfoStackPatched = Platform.FromHex("909090");

    internal static readonly byte[] WindowTitleFormatOriginal = Platform.FromHex(
        "2500730020002d002000250073000000"); // L"%s - %s\0"

    internal static readonly byte[] WindowTitleFormatPatched = Platform.FromHex(
        "25007300000000000000000000000000"); // L"%s\0\0\0\0\0\0"

    internal static readonly Patch[] Patches =
    [
        new(MapInfoCallRva, MapInfoCallOriginal, MapInfoCallPatched),
        new(MapInfoStackCleanupRva, MapInfoStackOriginal, MapInfoStackPatched),
        new(WindowTitleFormatRva, WindowTitleFormatOriginal, WindowTitleFormatPatched),
    ];

    internal static byte[] Patch(byte[] before, bool enabled = true)
    {
        var pe = new PeImage(before);
        int nt = checked((int)pe.Read32(0x3C));
        if (pe.Read32(nt + 24 + 28) != ExpectedImageBase)
            throw new InvalidDataException("unsupported BFOClient image base");
        return NativeFeatures.PatchImage(before, Patches, enabled);
    }

    internal static bool IsInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        foreach (var patch in Patches)
        {
            int offset = pe.Offset(patch.Rva, patch.New.Length);
            if (!image.AsSpan(offset, patch.New.Length).SequenceEqual(patch.New)) return false;
        }
        return true;
    }

    internal static ClientUiCleanupPlan Prepare(string path, bool enabled = true)
    {
        string full = Path.GetFullPath(path);
        for (FileSystemInfo? item = new FileInfo(full); item != null; item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("BFOClient 必须位于单机版私有目录：" + full);
        byte[] before = File.ReadAllBytes(full);
        byte[] after = Patch(before, enabled);
        return new(full, before, after, IsInstalled(before), IsInstalled(after));
    }

    internal static object Install(string root, bool enabled = true)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var p in Process.GetProcessesByName(name)) { using (p) { throw new IOException("请先正常退出游戏，再更新客户端界面补丁。"); } }
        var plan = Prepare(Path.Combine(root, "runtime", "BFOClient.exe"), enabled);
        string? backup = null;
        if (!plan.Before.SequenceEqual(plan.After))
        {
            backup = Path.Combine(root, "evidence", "client-ui-cleanup423", "before",
                "BFOClient.exe." + Atomic.Hash(plan.Before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, plan.Before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(plan.Before))
                throw new IOException("BFOClient 原始备份校验失败。");
            Atomic.Write(plan.Path, plan.After);
            if (!File.ReadAllBytes(plan.Path).SequenceEqual(plan.After))
                throw new IOException("BFOClient 界面补丁写入后复验失败。");
        }
        var applied = Prepare(plan.Path, enabled);
        var pe = new PeImage(applied.Before);
        return new
        {
            success = true,
            path = plan.Path,
            changed = !plan.Before.SequenceEqual(plan.After),
            installed = applied.AlreadyInstalled,
            backup,
            before_sha256 = Atomic.Hash(plan.Before),
            after_sha256 = Atomic.Hash(applied.Before),
            checksum_valid = pe.Read32(pe.ChecksumOffset) == pe.Checksum(applied.Before),
            game_started = false,
            service_started = false,
            live_acceptance_pending = true,
        };
    }

    internal static object Describe(ClientUiCleanupPlan plan)
    {
        var pe = new PeImage(plan.After);
        return new
        {
            path = plan.Path,
            before_sha256 = Atomic.Hash(plan.Before),
            after_sha256 = Atomic.Hash(plan.After),
            already_installed = plan.AlreadyInstalled,
            installed = plan.InstalledAfter,
            file_changed = !plan.Before.SequenceEqual(plan.After),
            checksum_valid = pe.Read32(pe.ChecksumOffset) == pe.Checksum(plan.After),
            patches = Patches.Select(x => new { rva = $"0x{x.Rva:x}", length = x.New.Length }).ToArray(),
        };
    }
}
