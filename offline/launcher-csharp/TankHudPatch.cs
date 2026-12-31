using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace BfoOffline;

// Optional reversible patch for tank driver aiming crosshairs in Tank Battle
// (`gpm_ttd`, `tank_tdm2.vfs`) and standard M1A2 inside `objects/vehicles.vfs`.
//
// Default launcher behavior enforces STRICT NATIVE ORIGINAL `vehicles.vfs`
// (`Features.cs` restores this patch if found installed; `--install-tank-hud`
// and `--restore-tank-hud` remain available for manual toggling).
//
// Verified native facts (clean `bin/mods/bfo/objects/vehicles.vfs` + `menu.vfs`
// + `BFO.MainDLL.dll`):
//   - No separate 3P tank crosshair asset exists in Battlefield Online 4.2.3.
//   - `menu.vfs` `hud/hudsetup/generalhudsettings.con` gates all `VehicleHuds`
//     (`T90Hud` GuiIndex 7, `M1A2Hud` GuiIndex 14, `Type98Hud` GuiIndex 37)
//     behind `VehicleIconShow`.
//   - Conquest `land/rutnk_t90/rutnk_t90.tweak` sets `vehicleHud.addShowOnCamMode 10`
//     and `defaultCVM 10`, showing `T90Hud` in both 3P (CVM 10) and 1P (CVM 2).
//   - Original Tank Battle tweaks (`rutnk_t90_tanktdm`, `rutnk_t90_tanktdm_ace`,
//     `ustnk_m1a2_tanktdm`, `ustnk_m1a2_tanktdm_ace`) and `ustnk_m1a2.tweak`
//     omit `vehicleHud.addShowOnCamMode 10`, so 3P (CVM 10) shows no crosshair
//     and 1P (CVM 2, press `C`) shows `T90Hud` / `M1A2Hud`.
//   - `ObjectTemplate.CVMDefault` in the two non-ACE `tank_tdm` tweaks is a
//     save-only typo (`Camera::save` RVA `0x56b852`); the loaded property is
//     `ObjectTemplate.defaultCVM` (RVA `0x2edbf2`).
//   - Streaming in-place EAFS patching keeps peak heap `< 2 MB` on the 246 MB archive.
internal static class TankHudPatch
{
    internal sealed record TweakSpec(string EntryName, bool ReplaceCvmDefault, bool InsertDefaultCvmAfter3PHud);

    internal static readonly TweakSpec[] Targets =
    [
        new("land/rutnk_t90_tanktdm/rutnk_t90_tanktdm.tweak", ReplaceCvmDefault: true, InsertDefaultCvmAfter3PHud: false),
        new("land/rutnk_t90_tanktdm_ace/rutnk_t90_tanktdm_ace.tweak", ReplaceCvmDefault: false, InsertDefaultCvmAfter3PHud: true),
        new("land/ustnk_m1a2_tanktdm/ustnk_m1a2_tanktdm.tweak", ReplaceCvmDefault: true, InsertDefaultCvmAfter3PHud: false),
        new("land/ustnk_m1a2_tanktdm_ace/ustnk_m1a2_tanktdm_ace.tweak", ReplaceCvmDefault: false, InsertDefaultCvmAfter3PHud: true),
        new("land/ustnk_m1a2/ustnk_m1a2.tweak", ReplaceCvmDefault: false, InsertDefaultCvmAfter3PHud: false),
    ];

    private const string ShowCam2 = "ObjectTemplate.vehicleHud.showOnCamMode 2\r\n";
    private const string AddCam10 = "ObjectTemplate.vehicleHud.addShowOnCamMode 10\r\n";
    private const string CvmDefault1 = "ObjectTemplate.CVMDefault 1\r\n";
    private const string DefaultCvm10 = "ObjectTemplate.defaultCVM 10\r\n";
    private const string Cvm3PHud1 = "ObjectTemplate.CVM3PHud 1\r\n";

    internal static string PatchTweakText(string text, TweakSpec spec, bool install)
    {
        string result = text;
        if (install)
        {
            if (!result.Contains(ShowCam2 + AddCam10, StringComparison.Ordinal))
            {
                int idx = result.IndexOf(ShowCam2, StringComparison.Ordinal);
                if (idx < 0)
                    throw new InvalidDataException($"missing vehicleHud.showOnCamMode 2 in {spec.EntryName}");
                result = result.Insert(idx + ShowCam2.Length, AddCam10);
            }
            if (spec.ReplaceCvmDefault && !result.Contains(Cvm3PHud1 + DefaultCvm10, StringComparison.Ordinal))
            {
                int idx = result.IndexOf(Cvm3PHud1 + CvmDefault1, StringComparison.Ordinal);
                if (idx < 0)
                    throw new InvalidDataException($"missing CVM3PHud/CVMDefault block in {spec.EntryName}");
                result = result.Remove(idx + Cvm3PHud1.Length, CvmDefault1.Length).Insert(idx + Cvm3PHud1.Length, DefaultCvm10);
            }
            if (spec.InsertDefaultCvmAfter3PHud && !result.Contains(Cvm3PHud1 + DefaultCvm10, StringComparison.Ordinal))
            {
                int idx = result.IndexOf(Cvm3PHud1, StringComparison.Ordinal);
                if (idx < 0)
                    throw new InvalidDataException($"missing CVM3PHud 1 in {spec.EntryName}");
                result = result.Insert(idx + Cvm3PHud1.Length, DefaultCvm10);
            }
        }
        else
        {
            if (result.Contains(ShowCam2 + AddCam10, StringComparison.Ordinal))
                result = result.Replace(ShowCam2 + AddCam10, ShowCam2);
            if (spec.ReplaceCvmDefault && result.Contains(Cvm3PHud1 + DefaultCvm10, StringComparison.Ordinal))
                result = result.Replace(Cvm3PHud1 + DefaultCvm10, Cvm3PHud1 + CvmDefault1);
            if (spec.InsertDefaultCvmAfter3PHud && result.Contains(Cvm3PHud1 + DefaultCvm10, StringComparison.Ordinal))
                result = result.Replace(Cvm3PHud1 + DefaultCvm10, Cvm3PHud1);
        }
        return result;
    }

    internal static Dictionary<string, EafsArchive.Entry> ReadTargetEntries(FileStream fs)
    {
        fs.Position = 0;
        byte[] hdr = new byte[0x1C];
        if (fs.Read(hdr, 0, hdr.Length) != hdr.Length || Encoding.ASCII.GetString(hdr, 0, 4) != "EAFS")
            throw new InvalidDataException("invalid vehicles.vfs EAFS header");
        if (BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8, 4)) != 8)
            throw new InvalidDataException("unsupported vehicles.vfs EAFS version");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(12, 4));
        uint dirOffset = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(16, 4));
        if (dirOffset < 0x1C || dirOffset >= fs.Length)
            throw new InvalidDataException("invalid vehicles.vfs directory offset");

        var wanted = new HashSet<string>(Targets.Select(t => t.EntryName), StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, EafsArchive.Entry>(StringComparer.OrdinalIgnoreCase);
        fs.Position = dirOffset;
        byte[] rec = new byte[0x24];
        for (uint i = 0; i < count; i++)
        {
            long recOff = fs.Position;
            if (fs.Read(rec, 0, 0x24) != 0x24) throw new InvalidDataException("truncated vehicles.vfs record");
            EafsArchive.TeaDecrypt(rec, 0, 0x24);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(0, 4));
            uint dataOff = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(4, 4));
            uint uncomp = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8, 4));
            uint comp = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(12, 4));
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(32, 4));
            if (nameLen > 1024 || fs.Position + nameLen > fs.Length)
                throw new InvalidDataException("invalid vehicles.vfs entry name length");
            byte[] nameBuf = new byte[nameLen];
            if (fs.Read(nameBuf, 0, (int)nameLen) != (int)nameLen)
                throw new InvalidDataException("truncated vehicles.vfs entry name");
            EafsArchive.TeaDecrypt(nameBuf, 0, nameBuf.Length);
            string name = Encoding.ASCII.GetString(nameBuf).TrimEnd('\0').Replace('\\', '/').ToLowerInvariant();
            if (wanted.Contains(name))
                found[name] = new EafsArchive.Entry(name, checked((int)recOff), flags, dataOff, uncomp, comp);
        }
        return found;
    }

    internal static byte[] ExtractEntry(FileStream fs, EafsArchive.Entry entry)
    {
        uint rawLen = (entry.Flags & 0x1000) != 0 ? entry.CompSize : entry.UncompSize;
        if ((ulong)entry.DataOffset + rawLen > (ulong)fs.Length)
            throw new InvalidDataException($"vehicles.vfs entry out of bounds: {entry.Name}");
        fs.Position = entry.DataOffset;
        byte[] raw = new byte[rawLen];
        if (fs.Read(raw, 0, raw.Length) != raw.Length)
            throw new InvalidDataException($"short read on vehicles.vfs entry: {entry.Name}");
        if ((entry.Flags & 0x100) != 0) EafsArchive.TeaDecrypt(raw, 0, raw.Length);
        if ((entry.Flags & 0x1000) != 0)
        {
            using var ms = new MemoryStream(raw, 2, raw.Length - 2, false);
            using var ds = new DeflateStream(ms, CompressionMode.Decompress);
            using var output = new MemoryStream();
            ds.CopyTo(output);
            if (output.Length != entry.UncompSize)
                throw new InvalidDataException($"vehicles.vfs size mismatch for {entry.Name}: {output.Length} != {entry.UncompSize}");
            return output.ToArray();
        }
        return raw;
    }

    // Computes slot-safe in-place patches without duplicating the 246 MB archive in memory.
    private static List<(EafsArchive.Entry Entry, byte[] Packed, uint NewUncomp, byte[] RawExpected)> ComputeSlotUpdates(FileStream fs, bool install)
    {
        var entries = ReadTargetEntries(fs);
        var updates = new List<(EafsArchive.Entry, byte[], uint, byte[])>();
        foreach (var spec in Targets)
        {
            if (!entries.TryGetValue(spec.EntryName, out var entry))
                throw new InvalidDataException($"missing tank tweak in vehicles.vfs: {spec.EntryName}");
            if ((entry.Flags & 0x1000) == 0 || (entry.Flags & 0x100) != 0)
                throw new InvalidDataException($"unexpected EAFS flags 0x{entry.Flags:x} for {spec.EntryName}");
            string before = Encoding.ASCII.GetString(ExtractEntry(fs, entry));
            string after = PatchTweakText(before, spec, install);
            if (string.Equals(before, after, StringComparison.Ordinal)) continue;

            byte[] rawAfter = Encoding.ASCII.GetBytes(after);
            byte[] packed = EafsArchive.CompressZlibLevel9(rawAfter);
            if (packed.Length > entry.CompSize)
                throw new InvalidDataException($"recompressed {spec.EntryName} exceeds in-place slot: {packed.Length} > {entry.CompSize}");
            updates.Add((entry, packed, checked((uint)rawAfter.Length), rawAfter));
        }
        return updates;
    }

    internal static (bool Installed, bool AnyInstalled, string[] Missing) CheckState(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var entries = ReadTargetEntries(fs);
        var missing = new List<string>();
        bool anyInstalled = false;
        foreach (var spec in Targets)
        {
            if (!entries.TryGetValue(spec.EntryName, out var entry)) { missing.Add(spec.EntryName); continue; }
            string text = Encoding.ASCII.GetString(ExtractEntry(fs, entry));
            bool hasAddCam10 = text.Contains(ShowCam2 + AddCam10, StringComparison.Ordinal);
            bool needsDefaultCvm = spec.ReplaceCvmDefault || spec.InsertDefaultCvmAfter3PHud;
            bool hasDefaultCvm10 = needsDefaultCvm && text.Contains(Cvm3PHud1 + DefaultCvm10, StringComparison.Ordinal);
            if (hasAddCam10 || hasDefaultCvm10) anyInstalled = true;
            if (!hasAddCam10 || (needsDefaultCvm && !hasDefaultCvm10))
                missing.Add(spec.EntryName);
        }
        return (missing.Count == 0, anyInstalled, missing.ToArray());
    }

    internal static (bool Installed, string[] Missing) CheckFile(string path)
    {
        var (installed, _, missing) = CheckState(path);
        return (installed, missing);
    }

    private static string HashFileHex(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Platform.ToHex(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    internal static object DescribeFile(string path)
    {
        var (installed, anyInstalled, missing) = CheckState(path);
        return new
        {
            installed,
            any_installed = anyInstalled,
            native_original = !anyInstalled,
            missing,
            targets = Targets.Select(t => t.EntryName).ToArray(),
            scope = "strict native tank_tdm/ustnk_m1a2 behavior enforced (3P CVM 10 has no VehicleHuds crosshair; press C for 1P CVM 2 T90Hud/M1A2Hud); optional --install-tank-hud / --restore-tank-hud CLI retained",
        };
    }

    // Dry-run helper verifying all 5 tweaks roundtrip cleanly and fit in their original EAFS slots.
    internal static List<string> VerifySlotRoundtrip(string path)
    {
        var notes = new List<string>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var entries = ReadTargetEntries(fs);
        foreach (var spec in Targets)
        {
            if (!entries.TryGetValue(spec.EntryName, out var entry))
                throw new InvalidDataException($"missing {spec.EntryName}");
            string orig = Encoding.ASCII.GetString(ExtractEntry(fs, entry));
            string patched = PatchTweakText(orig, spec, true);
            if (!string.Equals(PatchTweakText(patched, spec, true), patched, StringComparison.Ordinal))
                throw new InvalidDataException($"TankHudPatch not idempotent for {spec.EntryName}");
            byte[] rawPatched = Encoding.ASCII.GetBytes(patched);
            byte[] packed = EafsArchive.CompressZlibLevel9(rawPatched);
            byte[] roundtripped;
            using (var ms = new MemoryStream(packed, 2, packed.Length - 2, false))
            using (var ds = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionMode.Decompress))
            using (var outMs = new MemoryStream())
            {
                ds.CopyTo(outMs);
                roundtripped = outMs.ToArray();
            }
            if (!roundtripped.SequenceEqual(rawPatched))
                throw new InvalidDataException($"zlib roundtrip failed for {spec.EntryName}");
            string restored = PatchTweakText(patched, spec, false);
            if (!restored.Contains(ShowCam2, StringComparison.Ordinal) || restored.Contains(ShowCam2 + AddCam10, StringComparison.Ordinal))
                throw new InvalidDataException($"restore failed for {spec.EntryName}");
            if (spec.ReplaceCvmDefault && !restored.Contains(Cvm3PHud1 + CvmDefault1, StringComparison.Ordinal))
                throw new InvalidDataException($"CVMDefault restore failed for {spec.EntryName}");
            if ((spec.ReplaceCvmDefault || spec.InsertDefaultCvmAfter3PHud) && restored.Contains(Cvm3PHud1 + DefaultCvm10, StringComparison.Ordinal))
                throw new InvalidDataException($"defaultCVM restore failed for {spec.EntryName}");
            string fitTag = packed.Length <= entry.CompSize ? "in-place" : "rebuild-required";
            notes.Add($"{spec.EntryName}: packed={packed.Length}/{entry.CompSize}B ({fitTag})");
        }
        return notes;
    }

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新坦克准星 HUD 补丁。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "objects", "vehicles.vfs"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("载具资源必须位于单机版私有目录：" + path);

        List<(EafsArchive.Entry Entry, byte[] Packed, uint NewUncomp, byte[] RawExpected)> updates;
        using (var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            updates = ComputeSlotUpdates(probe, install);

        bool changed = updates.Count > 0;
        string? backup = null;
        string beforeHash = changed ? HashFileHex(path) : "";
        if (changed)
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "vehicles.vfs." + beforeHash + ".bak");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) File.Copy(path, backup, overwrite: false);
            else if (!string.Equals(HashFileHex(backup), beforeHash, StringComparison.Ordinal))
                throw new IOException("vehicles.vfs 备份校验失败。");

            // Write to a sibling temp file, patch in-place, verify roundtrip, then atomically replace.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(path, temp, overwrite: true);
                using (var fs = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    foreach (var (entry, packed, newUncomp, rawExpected) in updates)
                    {
                        byte[] pad = new byte[entry.CompSize];
                        packed.CopyTo(pad, 0);
                        fs.Position = entry.DataOffset;
                        fs.Write(pad, 0, pad.Length);

                        byte[] rec = new byte[0x24];
                        fs.Position = entry.DirRecordOffset;
                        if (fs.Read(rec, 0, 0x24) != 0x24) throw new IOException("short read on vehicles.vfs dir record");
                        EafsArchive.TeaDecrypt(rec, 0, 0x24);
                        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(8, 4), newUncomp);
                        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(12, 4), checked((uint)packed.Length));
                        EafsArchive.TeaEncrypt(rec, 0, 0x24);
                        fs.Position = entry.DirRecordOffset;
                        fs.Write(rec, 0, 0x24);

                        var verifyEntry = entry with { UncompSize = newUncomp, CompSize = checked((uint)packed.Length) };
                        if (!ExtractEntry(fs, verifyEntry).SequenceEqual(rawExpected))
                            throw new InvalidDataException($"vehicles.vfs roundtrip failed for {entry.Name}");
                    }
                    fs.Flush(true);
                }
                Platform.ReplaceFile(temp, path);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return new
        {
            success = true,
            path,
            changed,
            updated_entries = updates.Select(u => u.Entry.Name).ToArray(),
            status = DescribeFile(path),
            backup,
            before_sha256 = changed ? beforeHash : null,
            after_sha256 = changed ? HashFileHex(path) : null,
        };
    }
}
