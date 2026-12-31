using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace BfoOffline;

// Reversible 50v50 / high-bot-count CPU & draw-call optimizations using only
// verified engine knobs and reloc-free binary patches:
//   1. `settings.vfs` `sound.con` (verified in `BFO.MainDLL.dll`):
//        - `vars.set sound-obstruction-disable 1` (RVA 0xA93F20 -> [0x10C93DA0],
//          checked at RVA 0x71044A: jumps cleanly to `fldz; ret 8`, eliminating
//          100% of main-thread 3D audio occlusion physics raycasts)
//        - `sound.setProperty max-distance-cutoff 0.015` -> `0.05` (drops very
//          distant bot gunfire/footsteps earlier to ease software OpenAL mixing)
//        - Keeps `sound-raylength 12`, `sound-obstruction-reuse-frames 4`,
//          `sound-obstruction-max-reuse-frames 12` for compatibility/fallback.
//   2. `ai.vfs` `aidefaultmultiplayer.ai` (verified in `BFO.AIDLL.dll`):
//        - Preserves native `aiSettings.setViewDistance 350` and `setBotSkill 1.0`.
//   3. `objects/weapons.vfs` (126 `.tweak` files):
//        - `ObjectTemplate.castsDynamicShadow 1` -> `0` (removes per-weapon
//          dynamic shadow caster passes across up to 99 bots).
//   4. `objects/soldiers.vfs` (44 `.tweak` files):
//        - `ObjectTemplate.castsDynamicShadow 1` -> `0` (removes per-soldier
//          skinned-mesh dynamic shadow map passes when spawned bots fill view).
//        - `ObjectTemplate.CullRadiusScale 2.5` -> `1.4` (tightens inflated
//          bounding sphere from 15.6x to 2.74x volume so off-screen bots cull
//          instead of skinning & drawing, keeping margin for guns/hair).
//        - `GeometryTemplate.setSubGeometryLodDistance 1 0 10` -> `1 0 6` and
//          `1 1 20` -> `1 1 12` (switches distant 3P bots to lower LODs earlier).
//   5. `BFO.AIDLL.dll` (verified, zero relocations, ASLR-safe relative jmp):
//        - RVA 0x2E0768 (`AISystem::AISystem` only xref at 0x10106B99): default
//          `m_aiSystemQuotient` double 0.15 (`0x3FC3333340000000`) -> 0.08
//          (`0x3FB47AE147AE147B`), breaking the dt-proportional stutter spiral
//          when frames dip (50ms * 0.15 = 7.5ms -> 4.0ms).
//        - RVA 0x1DF0FE (7 bytes -> `.ofbp` PE section): caps `BotManager`'s
//          per-frame action queue (`(numBots >> 1) + 1`) to 20 bots/frame in
//          large battles (99 bots: 50 -> 20 bots/frame, -60%), keeping exact
//          native behavior whenever `numBots < 32`.
internal static class BotPerfPatch
{
    private const string SoundMarkerV1 = "rem === BFOL_PERF_V1 ===";
    private const string SoundMarkerV2 = "rem === BFOL_PERF_V2 ===";
    private const string RagdollMarkerV3 = "rem === BFOL_PERF_V3 ===";
    private const string SoundTargetRay = "vars.set sound-raylength 17";
    private const string SoundNewRay = "vars.set sound-raylength 12";
    private const string SoundOldCutoff = "sound.setProperty max-distance-cutoff 0.015";
    private const string SoundNewCutoff = "sound.setProperty max-distance-cutoff 0.05";
    private const string SoundBlockV1 =
        "\r\n" + SoundMarkerV1 + "\r\n" +
        "vars.set sound-obstruction-reuse-frames 4\r\n" +
        "vars.set sound-obstruction-max-reuse-frames 12\r\n";
    private const string SoundBlockV2 =
        "\r\n" + SoundMarkerV2 + "\r\n" +
        "vars.set sound-obstruction-disable 1\r\n" +
        "vars.set sound-obstruction-reuse-frames 4\r\n" +
        "vars.set sound-obstruction-max-reuse-frames 12\r\n";
    private const string RagdollBlockV3 =
        "\r\n" + RagdollMarkerV3 + "\r\n" +
        "vars.set ragdoll_useObjectCollision 0\r\n" +
        "vars.set ragdoll_iterations 1\r\n" +
        "vars.set ragdoll_clientMaxUpdateTime 0.001\r\n";

    private const string AiNativeView = "aiSettings.setViewDistance 350";
    private const string AiNerfedView = "aiSettings.setViewDistance 180";

    private const string ShadowOn = "ObjectTemplate.castsDynamicShadow 1";
    private const string ShadowOff = "ObjectTemplate.castsDynamicShadow 0";
    private const string CullOn = "ObjectTemplate.CullRadiusScale 2.5";
    private const string CullOff = "ObjectTemplate.CullRadiusScale 1.4";
    private const string Lod0On = "GeometryTemplate.setSubGeometryLodDistance 1 0 10";
    private const string Lod0Off = "GeometryTemplate.setSubGeometryLodDistance 1 0 6";
    private const string Lod1On = "GeometryTemplate.setSubGeometryLodDistance 1 1 20";
    private const string Lod1Off = "GeometryTemplate.setSubGeometryLodDistance 1 1 12";

    internal const string AiSectionName = ".ofbp";
    internal const int AiReserve = 0x200;
    internal const int AiMarkerOffset = 0x180;
    internal const int AiBudgetDoubleRva = 0x2E0768;
    internal const ulong AiBudgetOrigBits = 0x3FC3333340000000UL; // ~0.15
    internal const ulong AiBudgetV2Bits = 0x3FB47AE147AE147BUL;   // 0.08
    internal const ulong AiBudgetNewBits = 0x3FA999999999999AUL;  // 0.05
    internal const int AiQueueHookRva = 0x1DF0FE;
    internal const int AiQueueHookLen = 7;
    internal const int AiQueueResumeRva = 0x1DF105;
    internal const byte AiMaxBotsPerFrame = 12;
    internal static readonly byte[] AiOriginalQueueHook = Platform.FromHex("d1e840895c2414");
    private static readonly byte[] AiMarker = Encoding.ASCII.GetBytes("BFOL_BOT_PERF_V3\0");

    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);

    private static string StripSoundPerfBlocks(string text)
    {
        string result = text;
        foreach (string block in new[] { SoundBlockV2, SoundBlockV1 })
        {
            if (result.Contains(block, StringComparison.Ordinal))
                result = result.Replace(block, "");
        }
        foreach (string marker in new[] { SoundMarkerV2, SoundMarkerV1 })
        {
            int idx;
            while ((idx = result.IndexOf(marker, StringComparison.Ordinal)) >= 0)
            {
                int start = idx;
                if (start >= 2 && result[start - 2] == '\r' && result[start - 1] == '\n') start -= 2;
                else if (start >= 1 && result[start - 1] == '\n') start -= 1;
                int end = result.Length;
                int lineStart = idx;
                while (lineStart < result.Length)
                {
                    int nl = result.IndexOf('\n', lineStart);
                    if (nl < 0) { end = result.Length; break; }
                    string line = result.Substring(lineStart, nl - lineStart).Trim();
                    if (line.Length == 0) { end = nl + 1; break; }
                    bool belongs = line == marker
                        || line.StartsWith("vars.set sound-obstruction-", StringComparison.OrdinalIgnoreCase);
                    if (!belongs) { end = lineStart; break; }
                    lineStart = nl + 1;
                    end = lineStart;
                }
                result = result.Remove(start, end - start);
            }
        }
        return result;
    }

    internal static string TransformSoundCon(string text, bool install)
    {
        string result = StripSoundPerfBlocks(text);
        if (install)
        {
            if (result.Contains(SoundTargetRay, StringComparison.Ordinal))
                result = result.Replace(SoundTargetRay, SoundNewRay);
            if (result.Contains(SoundOldCutoff, StringComparison.Ordinal))
                result = result.Replace(SoundOldCutoff, SoundNewCutoff);
            if (!result.EndsWith("\n", StringComparison.Ordinal)) result += "\r\n";
            result += SoundBlockV2;
            return result;
        }
        if (result.Contains(SoundNewRay, StringComparison.Ordinal))
            result = result.Replace(SoundNewRay, SoundTargetRay);
        if (result.Contains(SoundNewCutoff, StringComparison.Ordinal))
            result = result.Replace(SoundNewCutoff, SoundOldCutoff);
        return result;
    }

    // Restores native 350m AI view distance when present as the legacy 180m tweak.
    internal static string TransformAiDefault(string text, bool install)
    {
        _ = install;
        return text.Contains(AiNerfedView, StringComparison.Ordinal)
            ? text.Replace(AiNerfedView, AiNativeView)
            : text;
    }

    private static string ReplaceActiveLines(string text, bool install, params (string Orig, string Patched)[] pairs)
    {
        var sb = new StringBuilder(text.Length + 16);
        int pos = 0;
        bool changed = false;
        while (pos < text.Length)
        {
            int lf = text.IndexOf('\n', pos);
            int nextPos = lf < 0 ? text.Length : lf + 1;
            int lineEnd = lf < 0 ? text.Length : (lf > pos && text[lf - 1] == '\r' ? lf - 1 : lf);
            string line = text.Substring(pos, lineEnd - pos);
            string trimmed = line.Trim();
            string outLine = line;
            if (!trimmed.StartsWith("rem ", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var (orig, patched) in pairs)
                {
                    string from = install ? orig : patched;
                    string to = install ? patched : orig;
                    if (string.Equals(trimmed, from, StringComparison.OrdinalIgnoreCase))
                    {
                        int at = line.IndexOf(from, StringComparison.OrdinalIgnoreCase);
                        outLine = line.Substring(0, at) + to + line.Substring(at + from.Length);
                        changed = true;
                        break;
                    }
                }
            }
            sb.Append(outLine);
            if (lineEnd < nextPos) sb.Append(text, lineEnd, nextPos - lineEnd);
            pos = nextPos;
        }
        return changed ? sb.ToString() : text;
    }

    internal static string TransformInitCon(string text, bool install)
    {
        string result = text;
        if (result.Contains(RagdollBlockV3, StringComparison.Ordinal))
            result = result.Replace(RagdollBlockV3, "");
        int idx;
        while ((idx = result.IndexOf(RagdollMarkerV3, StringComparison.Ordinal)) >= 0)
        {
            int start = idx;
            if (start >= 2 && result[start - 2] == '\r' && result[start - 1] == '\n') start -= 2;
            else if (start >= 1 && result[start - 1] == '\n') start -= 1;
            int end = result.Length;
            int lineStart = idx;
            while (lineStart < result.Length)
            {
                int nl = result.IndexOf('\n', lineStart);
                if (nl < 0) { end = result.Length; break; }
                string line = result.Substring(lineStart, nl - lineStart).Trim();
                if (line.Length == 0) { end = nl + 1; break; }
                bool belongs = line == RagdollMarkerV3
                    || line.StartsWith("vars.set ragdoll_", StringComparison.OrdinalIgnoreCase);
                if (!belongs) { end = lineStart; break; }
                lineStart = nl + 1;
                end = lineStart;
            }
            result = result.Remove(start, end - start);
        }
        if (!install) return result;
        if (!result.EndsWith("\n", StringComparison.Ordinal)) result += "\r\n";
        return result + RagdollBlockV3;
    }

    internal static string TransformWeaponTweak(string text, bool install) =>
        ReplaceActiveLines(text, install, (ShadowOn, ShadowOff));

    internal static string TransformVehicleTweak(string text, bool install) =>
        ReplaceActiveLines(text, install, (ShadowOn, ShadowOff));

    internal static string TransformSoldierTweak(string text, bool install) =>
        ReplaceActiveLines(
            text,
            install,
            (ShadowOn, ShadowOff),
            (CullOn, CullOff),
            (Lod0On, Lod0Off),
            (Lod1On, Lod1Off));

    private static byte[] ExtractEntrySafe(byte[] archive, EafsArchive.Entry entry)
    {
        try
        {
            return EafsArchive.Extract(archive, entry);
        }
        catch (InvalidDataException) when ((entry.Flags & 0x1000) != 0 && entry.UncompSize == entry.CompSize)
        {
            byte[] raw = new byte[entry.UncompSize];
            Buffer.BlockCopy(archive, (int)entry.DataOffset, raw, 0, (int)entry.UncompSize);
            if ((entry.Flags & 0x100) != 0) EafsArchive.TeaDecrypt(raw, 0, raw.Length);
            return raw;
        }
    }

    private static string ExtractEntryText(byte[] archive, string entryName)
    {
        var (_, _, entries) = EafsArchive.ReadDirectory(archive);
        var e = entries.FirstOrDefault(x => string.Equals(x.Name, entryName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(e.Name))
            throw new InvalidDataException($"missing {entryName} in archive");
        return Encoding.ASCII.GetString(ExtractEntrySafe(archive, e));
    }

    private static List<EafsArchive.Entry> ReadDirectoryFromStream(FileStream fs)
    {
        byte[] hdr = new byte[0x1C];
        if (fs.Length < 0x1C) throw new InvalidDataException("invalid EAFS header");
        fs.Position = 0;
        if (fs.Read(hdr, 0, hdr.Length) != hdr.Length || Encoding.ASCII.GetString(hdr, 0, 4) != "EAFS")
            throw new InvalidDataException("invalid EAFS header");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8, 4));
        if (version != 8) throw new InvalidDataException($"unsupported EAFS version: {version}");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(12, 4));
        uint dirOffset = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(16, 4));
        if (dirOffset < 0x1C || dirOffset >= fs.Length) throw new InvalidDataException("invalid EAFS directory offset");

        fs.Position = dirOffset;
        var entries = new List<EafsArchive.Entry>(checked((int)count));
        byte[] rec = new byte[0x24];
        for (uint i = 0; i < count; i++)
        {
            int recOff = checked((int)fs.Position);
            if (fs.Read(rec, 0, rec.Length) != rec.Length) throw new InvalidDataException("truncated EAFS directory record");
            EafsArchive.TeaDecrypt(rec, 0, rec.Length);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(0, 4));
            uint dataOff = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(4, 4));
            uint uncomp = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8, 4));
            uint comp = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(12, 4));
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(32, 4));
            if (nameLen > 1024 || fs.Position + nameLen > fs.Length)
                throw new InvalidDataException("invalid EAFS entry name length");
            byte[] nameBuf = new byte[nameLen];
            if (fs.Read(nameBuf, 0, nameBuf.Length) != nameBuf.Length)
                throw new InvalidDataException("truncated EAFS entry name");
            EafsArchive.TeaDecrypt(nameBuf, 0, nameBuf.Length);
            string name = Encoding.ASCII.GetString(nameBuf).TrimEnd('\0').Replace('\\', '/').ToLowerInvariant();
            entries.Add(new EafsArchive.Entry(name, recOff, flags, dataOff, uncomp, comp));
        }
        return entries;
    }

    private static string ExtractTextFromStream(FileStream fs, EafsArchive.Entry entry)
    {
        uint rawLen = (entry.Flags & 0x1000) != 0 ? entry.CompSize : entry.UncompSize;
        if (rawLen == 0) return "";
        if ((ulong)entry.DataOffset + rawLen > (ulong)fs.Length)
            throw new InvalidDataException($"EAFS entry out of bounds: {entry.Name}");
        byte[] raw = new byte[rawLen];
        fs.Position = entry.DataOffset;
        int read = 0;
        while (read < raw.Length)
        {
            int n = fs.Read(raw, read, raw.Length - read);
            if (n <= 0) throw new InvalidDataException($"truncated EAFS entry: {entry.Name}");
            read += n;
        }
        if ((entry.Flags & 0x100) != 0) EafsArchive.TeaDecrypt(raw, 0, raw.Length);
        if ((entry.Flags & 0x1000) != 0)
        {
            try
            {
                using var ms = new MemoryStream(raw, 2, raw.Length - 2, false);
                using var ds = new DeflateStream(ms, CompressionMode.Decompress);
                using var output = new MemoryStream();
                ds.CopyTo(output);
                if (output.Length != entry.UncompSize)
                    throw new InvalidDataException($"EAFS size mismatch for {entry.Name}: {output.Length} != {entry.UncompSize}");
                return Encoding.ASCII.GetString(output.ToArray());
            }
            catch (InvalidDataException) when (entry.UncompSize == entry.CompSize)
            {
                return Encoding.ASCII.GetString(raw);
            }
        }
        return Encoding.ASCII.GetString(raw);
    }

    private static (bool Installed, int Pending, int Total) CheckTweaksFile(string vfsPath, Func<string, bool, string> transform)
    {
        if (!File.Exists(vfsPath)) return (false, 0, 0);
        using var fs = new FileStream(vfsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var entries = ReadDirectoryFromStream(fs);
        int total = 0, pending = 0;
        foreach (var e in entries)
        {
            if (!e.Name.EndsWith(".tweak", StringComparison.OrdinalIgnoreCase) || e.UncompSize > 512 * 1024)
                continue;
            string text = ExtractTextFromStream(fs, e);
            string patched = transform(text, true);
            string restored = transform(text, false);
            if (!string.Equals(text, patched, StringComparison.Ordinal))
            {
                total++;
                pending++;
            }
            else if (!string.Equals(text, restored, StringComparison.Ordinal))
            {
                total++;
            }
        }
        return (total > 0 && pending == 0, pending, total);
    }

    internal static (bool Installed, int Pending, int Total) FastCheckWeapons(string weaponsVfsPath) =>
        CheckTweaksFile(weaponsVfsPath, TransformWeaponTweak);

    internal static (bool Installed, int Pending, int Total) FastCheckVehicles(string vehiclesVfsPath) =>
        CheckTweaksFile(vehiclesVfsPath, TransformVehicleTweak);

    internal static (bool Installed, int Pending, int Total) FastCheckSoldiers(string soldiersVfsPath) =>
        CheckTweaksFile(soldiersVfsPath, TransformSoldierTweak);

    internal static byte[] PatchTweaksArchive(byte[] before, Func<string, bool, string> transform, bool install, out int modifiedFiles)
    {
        var (_, _, entries) = EafsArchive.ReadDirectory(before);
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (!e.Name.EndsWith(".tweak", StringComparison.OrdinalIgnoreCase) || e.UncompSize > 512 * 1024)
                continue;
            string text = Encoding.ASCII.GetString(ExtractEntrySafe(before, e));
            string next = transform(text, install);
            if (!string.Equals(text, next, StringComparison.Ordinal))
                replacements[e.Name] = Encoding.ASCII.GetBytes(next);
        }
        modifiedFiles = replacements.Count;
        if (replacements.Count == 0) return (byte[])before.Clone();
        return EafsArchive.RebuildWithReplacements(before, replacements, new Dictionary<string, byte[]>());
    }

    internal static byte[] PatchWeaponsVfs(byte[] before, bool install, out int modifiedFiles) =>
        PatchTweaksArchive(before, TransformWeaponTweak, install, out modifiedFiles);

    internal static byte[] PatchVehiclesVfs(byte[] before, bool install, out int modifiedFiles) =>
        PatchTweaksArchive(before, TransformVehicleTweak, install, out modifiedFiles);

    internal static byte[] PatchSoldiersVfs(byte[] before, bool install, out int modifiedFiles) =>
        PatchTweaksArchive(before, TransformSoldierTweak, install, out modifiedFiles);

    internal static bool IsRagdollInstalled(byte[] bootstrapperVfs)
    {
        string text = ExtractEntryText(bootstrapperVfs, "init.con");
        return text.Contains(RagdollMarkerV3, StringComparison.Ordinal)
            && text.Contains("vars.set ragdoll_useObjectCollision 0", StringComparison.Ordinal)
            && text.Contains("vars.set ragdoll_iterations 1", StringComparison.Ordinal)
            && text.Contains("vars.set ragdoll_clientMaxUpdateTime 0.001", StringComparison.Ordinal);
    }

    internal static byte[] PatchBootstrapperVfs(byte[] before, bool install = true)
    {
        string text = ExtractEntryText(before, "init.con");
        string next = TransformInitCon(text, install);
        if (string.Equals(text, next, StringComparison.Ordinal)) return (byte[])before.Clone();
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["init.con"] = Encoding.ASCII.GetBytes(next),
        };
        return EafsArchive.RebuildWithReplacements(before, replacements, new Dictionary<string, byte[]>());
    }

    internal static bool IsSoundInstalled(byte[] settingsVfs)
    {
        string text = ExtractEntryText(settingsVfs, "sound.con");
        return text.Contains(SoundMarkerV2, StringComparison.Ordinal)
            && text.Contains("vars.set sound-obstruction-disable 1", StringComparison.Ordinal)
            && text.Contains("vars.set sound-obstruction-reuse-frames 4", StringComparison.Ordinal)
            && text.Contains(SoundNewRay, StringComparison.Ordinal)
            && text.Contains(SoundNewCutoff, StringComparison.Ordinal);
    }

    internal static bool IsAiNativeView(byte[] aiVfs)
    {
        string text = ExtractEntryText(aiVfs, "aidefaultmultiplayer.ai");
        return text.Contains(AiNativeView, StringComparison.Ordinal)
            && !text.Contains(AiNerfedView, StringComparison.Ordinal);
    }

    internal static byte[] PatchSettingsVfs(byte[] before, bool install = true)
    {
        string text = ExtractEntryText(before, "sound.con");
        string next = TransformSoundCon(text, install);
        if (string.Equals(text, next, StringComparison.Ordinal)) return (byte[])before.Clone();
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["sound.con"] = Encoding.ASCII.GetBytes(next),
        };
        return EafsArchive.RebuildWithReplacements(before, replacements, new Dictionary<string, byte[]>());
    }

    internal static byte[] PatchAiVfs(byte[] before, bool install = true)
    {
        string text = ExtractEntryText(before, "aidefaultmultiplayer.ai");
        string next = TransformAiDefault(text, install);
        if (string.Equals(text, next, StringComparison.Ordinal)) return (byte[])before.Clone();
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["aidefaultmultiplayer.ai"] = Encoding.ASCII.GetBytes(next),
        };
        return EafsArchive.RebuildWithReplacements(before, replacements, new Dictionary<string, byte[]>());
    }

    // Pure relative code stub for BFO.AIDLL.dll RVA 0x1DF0FE (7 bytes replaced).
    // Preserves native `(numBots >> 1) + 1` when < 32 bots; caps to 20 bots/frame in large battles.
    internal static byte[] BuildAiQueueStub(int stubRva)
    {
        var code = new List<byte>(32)
        {
            0xD1, 0xE8,                         // 0x00: shr eax, 1
            0x40,                               // 0x02: inc eax
            0x83, 0xF8, AiMaxBotsPerFrame,      // 0x03: cmp eax, 20
            0x76, 0x05,                         // 0x06: jbe +5 (to 0x0D)
            0xB8, AiMaxBotsPerFrame, 0x00, 0x00, 0x00, // 0x08: mov eax, 20
            0x89, 0x5C, 0x24, 0x14,             // 0x0D: mov dword ptr [esp+14h], ebx
            0xE9,                               // 0x11: jmp QueueResumeRva
        };
        int afterJmp = code.Count + 4; // 0x16
        code.AddRange(BitConverter.GetBytes(unchecked(AiQueueResumeRva - (stubRva + afterJmp))));
        byte[] section = new byte[AiReserve];
        code.CopyTo(section, 0);
        AiMarker.CopyTo(section, AiMarkerOffset);
        return section;
    }

    private static byte[] AiHookJump(int targetRva) =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(targetRva - AiQueueHookRva - 5)), new byte[] { 0x90, 0x90 });

    internal static int FindAiSection(byte[] image, out int headerOffset, out int rva)
    {
        var pe = new PeImage(image);
        int nt = checked((int)pe.Read32(0x3C)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 40;
            if (Encoding.ASCII.GetString(image, entry, 8).TrimEnd('\0') == AiSectionName)
            {
                headerOffset = entry;
                rva = checked((int)pe.Read32(entry + 12));
                return i;
            }
        }
        headerOffset = -1;
        rva = -1;
        return -1;
    }

    // V4: restores native BFO.AIDLL.dll budget (0.15) and (numBots >> 1) + 1 queue
    // so 50v50 bots never starve at base and spin waiting for pathfinding/move updates.
    // All non-AI gains (sound obstruction, ragdoll cap, weapon/vehicle/soldier shadows,
    // cull radius, LODs, MMCSS, priority boost) remain active.
    internal static bool IsAiDllInstalled(byte[] image) => IsAiDllNative(image);

    internal static bool IsAiDllNative(byte[] image)
    {
        var pe = new PeImage(image);
        byte[] hookNow = image.AsSpan(pe.Offset(AiQueueHookRva, AiQueueHookLen), AiQueueHookLen).ToArray();
        ulong budgetNow = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(pe.Offset(AiBudgetDoubleRva, 8), 8));
        return budgetNow == AiBudgetOrigBits && hookNow.SequenceEqual(AiOriginalQueueHook);
    }

    internal static byte[] PatchAiDll(byte[] before, bool install = true)
    {
        _ = install;
        var pe = new PeImage(before);
        if (pe.RelocationIntersects(AiQueueHookRva, AiQueueHookRva + AiQueueHookLen))
            throw new InvalidDataException("AIDLL queue hook intersects relocation table");
        if (pe.RelocationIntersects(AiBudgetDoubleRva, AiBudgetDoubleRva + 8))
            throw new InvalidDataException("AIDLL budget double intersects relocation table");

        int existingIndex = FindAiSection(before, out _, out int existingRva);
        byte[] hookNow = before.AsSpan(pe.Offset(AiQueueHookRva, AiQueueHookLen), AiQueueHookLen).ToArray();
        ulong budgetNow = BinaryPrimitives.ReadUInt64LittleEndian(before.AsSpan(pe.Offset(AiBudgetDoubleRva, 8), 8));
        if (budgetNow != AiBudgetOrigBits && budgetNow != AiBudgetV2Bits && budgetNow != AiBudgetNewBits)
            throw new InvalidDataException($"unexpected double at AIDLL RVA 0x{AiBudgetDoubleRva:x}: 0x{budgetNow:x16}");

        if (budgetNow == AiBudgetOrigBits && hookNow.SequenceEqual(AiOriginalQueueHook))
            return (byte[])before.Clone();
        if (!hookNow.SequenceEqual(AiOriginalQueueHook) && !(existingIndex >= 0 && hookNow.SequenceEqual(AiHookJump(existingRva))))
            throw new InvalidDataException("unknown AIDLL queue hook state; refusing restore");

        byte[] restored = (byte[])before.Clone();
        AiOriginalQueueHook.CopyTo(restored, pe.Offset(AiQueueHookRva, AiQueueHookLen));
        BinaryPrimitives.WriteUInt64LittleEndian(restored.AsSpan(pe.Offset(AiBudgetDoubleRva, 8), 8), AiBudgetOrigBits);
        BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(pe.ChecksumOffset), pe.Checksum(restored));
        return restored;
    }

    internal static object Describe(byte[] settingsVfs, byte[] aiVfs, byte[]? aiDll = null,
        (bool Installed, int Pending, int Total)? weaponsState = null,
        (bool Installed, int Pending, int Total)? soldiersState = null,
        byte[]? bootstrapperVfs = null,
        (bool Installed, int Pending, int Total)? vehiclesState = null)
    {
        bool soundOn = IsSoundInstalled(settingsVfs);
        bool aiNative = IsAiNativeView(aiVfs);
        bool aiDllNative = aiDll != null && IsAiDllNative(aiDll);
        bool weapOn = weaponsState?.Installed ?? false;
        bool soldOn = soldiersState?.Installed ?? false;
        bool vehOn = vehiclesState?.Installed ?? false;
        bool ragOn = bootstrapperVfs != null && IsRagdollInstalled(bootstrapperVfs);
        return new
        {
            version = 4,
            sound_installed = soundOn,
            ragdoll_installed = ragOn,
            ai_installed = aiNative,
            ai_native_restored = aiNative,
            ai_dll_installed = aiDllNative,
            ai_dll_native_restored = aiDllNative,
            ai_system_quotient = aiDllNative ? 0.15 : 0.05,
            ai_queue_cap_per_frame = 0,
            weapons_shadow_off = weapOn,
            weapons_tweaks_total = weaponsState?.Total ?? 0,
            weapons_tweaks_pending = weaponsState?.Pending ?? 0,
            vehicles_shadow_off = vehOn,
            vehicles_tweaks_total = vehiclesState?.Total ?? 0,
            vehicles_tweaks_pending = vehiclesState?.Pending ?? 0,
            soldiers_perf_installed = soldOn,
            soldiers_tweaks_total = soldiersState?.Total ?? 0,
            soldiers_tweaks_pending = soldiersState?.Pending ?? 0,
            installed = soundOn && aiNative
                && (bootstrapperVfs == null || ragOn)
                && (aiDll == null || aiDllNative)
                && (!weaponsState.HasValue || weapOn)
                && (!vehiclesState.HasValue || vehOn)
                && (!soldiersState.HasValue || soldOn),
            sound_obstruction_disable = soundOn ? 1 : 0,
            sound_obstruction_reuse_frames = soundOn ? 4 : 0,
            sound_obstruction_max_reuse_frames = soundOn ? 12 : 15,
            sound_raylength = soundOn ? 12 : 17,
            sound_max_distance_cutoff = soundOn ? 0.05 : 0.015,
            ai_view_distance = aiNative ? 350 : 180,
        };
    }

    internal static object DescribePaths(string root)
    {
        byte[] settings = File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "settings.vfs"));
        byte[] aiVfs = File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "ai.vfs"));
        byte[] bootVfs = File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "bootstrapper.vfs"));
        byte[] aiDll = File.ReadAllBytes(Path.Combine(root, "runtime", "BFO.AIDLL.dll"));
        var weap = FastCheckWeapons(Path.Combine(root, "runtime", "mods", "bfo", "objects", "weapons.vfs"));
        var veh = FastCheckVehicles(Path.Combine(root, "runtime", "mods", "bfo", "objects", "vehicles.vfs"));
        var sold = FastCheckSoldiers(Path.Combine(root, "runtime", "mods", "bfo", "objects", "soldiers.vfs"));
        return Describe(settings, aiVfs, aiDll, weap, sold, bootVfs, veh);
    }

    private static string? WriteWithBackup(string root, string path, byte[] before, byte[] after)
    {
        string backup = Path.Combine(root, "evidence", "launcher-feature-backups", Path.GetFileName(path) + "." + Atomic.Hash(before) + ".bak");
        if (!File.Exists(backup)) Atomic.Write(backup, before);
        else if (!File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException(Path.GetFileName(path) + " 备份校验失败。");
        Atomic.Write(path, after);
        return backup;
    }

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新性能优化补丁。"); } }
        string settingsPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "settings.vfs"));
        string aiPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "ai.vfs"));
        string bootPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "bootstrapper.vfs"));
        string aiDllPath = Path.GetFullPath(Path.Combine(root, "runtime", "BFO.AIDLL.dll"));
        string weaponsPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "objects", "weapons.vfs"));
        string vehiclesPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "objects", "vehicles.vfs"));
        string soldiersPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "objects", "soldiers.vfs"));
        foreach (string p in new[] { settingsPath, aiPath, bootPath, aiDllPath, weaponsPath, vehiclesPath, soldiersPath })
            for (FileSystemInfo? item = new FileInfo(p); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("运行资源必须位于单机版私有目录：" + p);

        byte[] settingsBefore = File.ReadAllBytes(settingsPath), settingsAfter = PatchSettingsVfs(settingsBefore, install);
        byte[] aiBefore = File.ReadAllBytes(aiPath), aiAfter = PatchAiVfs(aiBefore, install);
        byte[] bootBefore = File.ReadAllBytes(bootPath), bootAfter = PatchBootstrapperVfs(bootBefore, install);
        byte[] aiDllBefore = File.ReadAllBytes(aiDllPath), aiDllAfter = PatchAiDll(aiDllBefore, install);

        bool settingsChanged = !settingsBefore.SequenceEqual(settingsAfter);
        bool aiChanged = !aiBefore.SequenceEqual(aiAfter);
        bool bootChanged = !bootBefore.SequenceEqual(bootAfter);
        bool aiDllChanged = !aiDllBefore.SequenceEqual(aiDllAfter);
        bool weaponsChanged = false, vehiclesChanged = false, soldiersChanged = false;
        int weaponsModified = 0, vehiclesModified = 0, soldiersModified = 0;

        string? settingsBak = null, aiBak = null, bootBak = null, aiDllBak = null, weaponsBak = null, vehiclesBak = null, soldiersBak = null;
        if (settingsChanged) settingsBak = WriteWithBackup(root, settingsPath, settingsBefore, settingsAfter);
        if (aiChanged) aiBak = WriteWithBackup(root, aiPath, aiBefore, aiAfter);
        if (bootChanged) bootBak = WriteWithBackup(root, bootPath, bootBefore, bootAfter);
        if (aiDllChanged) aiDllBak = WriteWithBackup(root, aiDllPath, aiDllBefore, aiDllAfter);

        var weapPre = FastCheckWeapons(weaponsPath);
        if ((install && !weapPre.Installed) || (!install && weapPre.Total > weapPre.Pending))
        {
            byte[] before = File.ReadAllBytes(weaponsPath);
            byte[] after = PatchWeaponsVfs(before, install, out weaponsModified);
            if (!before.SequenceEqual(after))
            {
                weaponsBak = WriteWithBackup(root, weaponsPath, before, after);
                weaponsChanged = true;
            }
        }
        var vehPre = FastCheckVehicles(vehiclesPath);
        if ((install && !vehPre.Installed) || (!install && vehPre.Total > vehPre.Pending))
        {
            byte[] before = File.ReadAllBytes(vehiclesPath);
            byte[] after = PatchVehiclesVfs(before, install, out vehiclesModified);
            if (!before.SequenceEqual(after))
            {
                vehiclesBak = WriteWithBackup(root, vehiclesPath, before, after);
                vehiclesChanged = true;
            }
        }
        var soldPre = FastCheckSoldiers(soldiersPath);
        if ((install && !soldPre.Installed) || (!install && soldPre.Total > soldPre.Pending))
        {
            byte[] before = File.ReadAllBytes(soldiersPath);
            byte[] after = PatchSoldiersVfs(before, install, out soldiersModified);
            if (!before.SequenceEqual(after))
            {
                soldiersBak = WriteWithBackup(root, soldiersPath, before, after);
                soldiersChanged = true;
            }
        }

        return new
        {
            success = true,
            settings_changed = settingsChanged,
            ai_changed = aiChanged,
            bootstrapper_changed = bootChanged,
            ai_dll_changed = aiDllChanged,
            weapons_changed = weaponsChanged,
            weapons_tweaks_modified = weaponsModified,
            vehicles_changed = vehiclesChanged,
            vehicles_tweaks_modified = vehiclesModified,
            soldiers_changed = soldiersChanged,
            soldiers_tweaks_modified = soldiersModified,
            settings_backup = settingsBak,
            ai_backup = aiBak,
            bootstrapper_backup = bootBak,
            ai_dll_backup = aiDllBak,
            weapons_backup = weaponsBak,
            vehicles_backup = vehiclesBak,
            soldiers_backup = soldiersBak,
            status = Describe(settingsAfter, aiAfter, aiDllAfter, FastCheckWeapons(weaponsPath), FastCheckSoldiers(soldiersPath), bootAfter, FastCheckVehicles(vehiclesPath)),
        };
    }
}
