using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace BfoOffline;

// Fixes case-sensitive `"alpha_test"` detection inside BFO.RendDX9.dll
// (`SkinnedMeshTemplate::load`, RVA 0x26604A..0x26607E).
//
// Root cause (measured in BFO.RendDX9.dll + costumes.vfs):
//   - `0x10265A49..0x10265AB4` reads raw technique strings from `.skinnedmesh`
//     without lowercasing them.
//   - `0x1026604C` executes case-sensitive `std::string::find("alpha_test", 0)`.
//   - Working sniper meshes (`mck_aa_sniper`, `usk_aa_sniper`) carry
//     `"ghillie_tangent_alpha_testAlpha_Test"` (contains lowercase `"alpha_test"`).
//   - All 5 female character meshes (`cok_aa_fem_brown`, `cok_aa_fem_purple`,
//     `cok_aa_fem_red`, `cok_aa_fem_junko`, `cok_aa_fem_tifa`) carry only
//     `"Alpha_Test"` (uppercase 'A' and 'T').
//   - Because `find()` returns `npos`, `mat+0x1BF` stays 0, so `0x10263C8B` never
//     sets `mat+0x54` (`AlphaTest = 1`), `mat+0x104` (`AlphaTestRef = 127`), or
//     `mat+0xFC` (`CullMode = 1`, `D3DCULL_NONE`). Consequently every `a=0`
//     hair-card pixel renders solid opaque black in both DX9 and DXVK.
//
// Fix: adds a position-independent `.ofat` PE section and hooks RVA 0x266066
// (9 bytes, zero relocations) to perform a pure ASCII case-insensitive scan for
// `"alpha_test"` whenever the original lowercase `find()` returns `npos`.
internal static class SkinnedMeshAlphaTestPatch
{
    internal const string SectionName = ".ofat";
    internal const int HookRva = 0x266066;
    internal const int HookLength = 9;
    internal const int ResumeRva = 0x26607E;
    internal const int Reserve = 0x200;
    internal const int MarkerOffset = 0x180;

    internal static readonly byte[] OriginalHookBytes = Platform.FromHex("74168b94249c000000");
    private static readonly byte[] Marker = Encoding.ASCII.GetBytes("BFOL_SM_ALPHATEST_V2\0");

    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);

    internal static byte[] BuildStub(int stubRva)
    {
        var code = new List<byte>(160);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var relFixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Rel8(byte op, string target) { E(op); relFixups.Add((code.Count, target, 1)); E(0); }

        // Entry from RVA 0x266066: ZF=0 means lowercase find("alpha_test") already matched.
        // At RVA 0x26604A..0x266058, `push 0; push "alpha_test"; lea ecx, [esp+0x108]` puts
        // the MSVC9 std::string at caller-level [esp+0x100] (std::string::find pops 8 bytes).
        // After pushing esi and edi (+8 bytes), the std::string sits at [esp+0x108].
        Rel8(0x75, "matched");                                   // jnz matched
        E(0x56);                                                 // push esi
        E(0x57);                                                 // push edi
        E(0x8D, 0x8C, 0x24, 0x08, 0x01, 0x00, 0x00);             // lea ecx, [esp+0x108] (&std::string at orig esp+0x100)
        E(0x8B, 0x79, 0x14);                                     // mov edi, [ecx+0x14] (_Mysize)
        E(0x83, 0xFF, 0x0A);                                     // cmp edi, 10
        Rel8(0x72, "no_match_pop");                              // jb no_match_pop
        E(0x81, 0xFF, 0x00, 0x04, 0x00, 0x00);                   // cmp edi, 0x400 (sanity cap for technique names)
        Rel8(0x77, "no_match_pop");                              // ja no_match_pop
        E(0x3B, 0x79, 0x18);                                     // cmp edi, [ecx+0x18] (_Mysize <= _Myres)
        Rel8(0x77, "no_match_pop");                              // ja no_match_pop
        E(0x8D, 0x71, 0x04);                                     // lea esi, [ecx+0x04] (SSO inline buf)
        E(0x83, 0x79, 0x18, 0x10);                               // cmp dword ptr [ecx+0x18], 0x10 (_Myres)
        Rel8(0x72, "ptr_ready");                                 // jb ptr_ready
        E(0x8B, 0x71, 0x04);                                     // mov esi, [ecx+0x04] (heap ptr)
        E(0x81, 0xFE, 0x00, 0x00, 0x01, 0x00);                   // cmp esi, 0x10000
        Rel8(0x72, "no_match_pop");                              // jb no_match_pop
        E(0x81, 0xFE, 0x00, 0x00, 0xF0, 0xFF);                   // cmp esi, 0xFFF00000
        Rel8(0x73, "no_match_pop");                              // jae no_match_pop

        Mark("ptr_ready");
        E(0x83, 0xEF, 0x09);                                     // sub edi, 9 (window count = _Mysize - 10 + 1)

        Mark("scan_loop");
        E(0x8B, 0x06);                                           // mov eax, [esi]
        E(0x0D, 0x20, 0x20, 0x20, 0x20);                         // or eax, 0x20202020
        E(0x3D, 0x61, 0x6C, 0x70, 0x68);                         // cmp eax, "alph"
        Rel8(0x75, "next_char");
        E(0x8B, 0x46, 0x04);                                     // mov eax, [esi+4]
        E(0x0D, 0x20, 0x00, 0x20, 0x20);                         // or eax, 0x20200020 (preserve '_' at byte 5)
        E(0x3D, 0x61, 0x5F, 0x74, 0x65);                         // cmp eax, "a_te"
        Rel8(0x75, "next_char");
        E(0x0F, 0xB7, 0x46, 0x08);                               // movzx eax, word ptr [esi+8]
        E(0x0D, 0x20, 0x20, 0x00, 0x00);                         // or eax, 0x00002020
        E(0x3D, 0x73, 0x74, 0x00, 0x00);                         // cmp eax, "st"
        Rel8(0x74, "matched_pop");

        Mark("next_char");
        E(0x46);                                                 // inc esi
        E(0x4F);                                                 // dec edi
        Rel8(0x75, "scan_loop");

        Mark("no_match_pop");
        E(0x5F);                                                 // pop edi
        E(0x5E);                                                 // pop esi
        Rel8(0xEB, "resume");                                    // jmp resume

        Mark("matched_pop");
        E(0x5F);                                                 // pop edi
        E(0x5E);                                                 // pop esi

        Mark("matched");
        E(0x8B, 0x94, 0x24, 0x9C, 0x00, 0x00, 0x00);             // mov edx, [esp+0x9C]
        E(0xC6, 0x84, 0x24, 0xF7, 0x02, 0x00, 0x00, 0x01);       // mov byte ptr [esp+0x2F7], 1
        E(0xC6, 0x82, 0x81, 0x00, 0x00, 0x00, 0x01);             // mov byte ptr [edx+0x81], 1

        Mark("resume");
        E(0xE8, 0x00, 0x00, 0x00, 0x00);                         // call $+5
        int afterCall = code.Count;
        E(0x58);                                                 // pop eax
        E(0x05); U32(unchecked((uint)(ResumeRva - (stubRva + afterCall)))); // add eax, ResumeRva - (stubRva + afterCall)
        E(0xFF, 0xE0);                                           // jmp eax

        byte[] raw = code.ToArray();
        if (raw.Length >= MarkerOffset)
            throw new InvalidDataException($"alpha-test stub overflow: {raw.Length}");
        foreach (var (pos, target, width) in relFixups)
        {
            int delta = labels[target] - (pos + width);
            if (width != 1 || delta < -128 || delta > 127)
                throw new InvalidDataException($"alpha-test branch overflow: {target}={delta}");
            raw[pos] = unchecked((byte)(sbyte)delta);
        }

        byte[] section = new byte[Reserve];
        raw.CopyTo(section, 0);
        Marker.CopyTo(section, MarkerOffset);
        return section;
    }

    private static byte[] HookJump(int targetRva) =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(targetRva - HookRva - 5)), new byte[] { 0x90, 0x90, 0x90, 0x90 });

    internal static int FindSection(byte[] image, out int headerOffset, out int rva)
    {
        var pe = new PeImage(image);
        int nt = checked((int)pe.Read32(0x3C)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 40;
            if (Encoding.ASCII.GetString(image, entry, 8).TrimEnd('\0') == SectionName)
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

    internal static bool IsInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        if (FindSection(image, out int header, out int rva) < 0) return false;
        if (pe.Read32(header + 16) < Reserve) return false;
        return image.AsSpan(pe.Offset(HookRva, HookLength), HookLength).SequenceEqual(HookJump(rva))
            && image.AsSpan(pe.Offset(rva, Reserve), Reserve).SequenceEqual(BuildStub(rva));
    }

    internal static byte[] Patch(byte[] before, bool install = true)
    {
        var pe = new PeImage(before);
        if (pe.RelocationIntersects(HookRva, HookRva + HookLength))
            throw new InvalidDataException("SkinnedMesh alpha_test hook intersects relocation table");
        int existingIndex = FindSection(before, out int existingHeader, out int existingRva);
        byte[] hookNow = before.AsSpan(pe.Offset(HookRva, HookLength), HookLength).ToArray();

        if (!install)
        {
            if (existingIndex < 0 && hookNow.SequenceEqual(OriginalHookBytes))
                return (byte[])before.Clone();
            if (existingIndex < 0 || (!hookNow.SequenceEqual(HookJump(existingRva)) && !hookNow.SequenceEqual(OriginalHookBytes)))
                throw new InvalidDataException("unknown SkinnedMesh alpha_test hook state; refusing restore");
            byte[] restored = (byte[])before.Clone();
            OriginalHookBytes.CopyTo(restored, pe.Offset(HookRva, HookLength));
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(pe.ChecksumOffset), pe.Checksum(restored));
            return restored;
        }

        if (!hookNow.SequenceEqual(OriginalHookBytes) && !(existingIndex >= 0 && hookNow.SequenceEqual(HookJump(existingRva))))
            throw new InvalidDataException("unexpected bytes at SkinnedMesh alpha_test hook 0x266066");

        int nt = checked((int)pe.Read32(0x3C)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        int fileAlignment = checked((int)pe.Read32(opt + 36)), sectionAlignment = checked((int)pe.Read32(opt + 32));
        if (fileAlignment != 0x200 || sectionAlignment != 0x1000)
            throw new InvalidDataException("unsupported PE alignment in BFO.RendDX9.dll");

        if (existingIndex >= 0)
        {
            if (pe.Read32(existingHeader + 16) < Reserve)
                throw new InvalidDataException("unexpected .ofat section size");
            byte[] expected = BuildStub(existingRva);
            if (hookNow.SequenceEqual(HookJump(existingRva))
                && before.AsSpan(pe.Offset(existingRva, Reserve), Reserve).SequenceEqual(expected))
                return (byte[])before.Clone();
            byte[] updated = (byte[])before.Clone();
            HookJump(existingRva).CopyTo(updated, pe.Offset(HookRva, HookLength));
            expected.CopyTo(updated, pe.Offset(existingRva, Reserve));
            BinaryPrimitives.WriteUInt32LittleEndian(updated.AsSpan(pe.ChecksumOffset), pe.Checksum(updated));
            return updated;
        }

        int header = table + count * 40;
        if (header + 40 > pe.Read32(opt + 60) || before.Skip(header).Take(40).Any(b => b != 0))
            throw new InvalidDataException("no free PE section header in BFO.RendDX9.dll for .ofat");

        int last = table + (count - 1) * 40;
        int newRva = Align(checked((int)(pe.Read32(last + 12) + Math.Max(pe.Read32(last + 8), pe.Read32(last + 16)))), sectionAlignment);
        int newRaw = Align(before.Length, fileAlignment);
        byte[] after = new byte[checked(newRaw + Reserve)];
        before.CopyTo(after, 0);
        BuildStub(newRva).CopyTo(after, newRaw);

        Encoding.ASCII.GetBytes(SectionName).CopyTo(after, header);
        void W32(int at, int value) => BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(at, 4), unchecked((uint)value));
        W32(header + 8, Reserve);
        W32(header + 12, newRva);
        W32(header + 16, Reserve);
        W32(header + 20, newRaw);
        W32(header + 36, 0x60000020);
        BinaryPrimitives.WriteUInt16LittleEndian(after.AsSpan(nt + 6, 2), checked((ushort)(count + 1)));
        W32(opt + 4, checked((int)pe.Read32(opt + 4) + Reserve));
        W32(opt + 56, Align(newRva + Reserve, sectionAlignment));
        HookJump(newRva).CopyTo(after, pe.Offset(HookRva, HookLength));
        W32(pe.ChecksumOffset, unchecked((int)pe.Checksum(after)));
        return after;
    }

    internal static object Describe(byte[] image) => new
    {
        hook_rva = $"0x{HookRva:x}",
        installed = IsInstalled(image),
        scope = "case-insensitive alpha_test detection in SkinnedMeshTemplate::load (fixes all 5 female Alpha_Test meshes)",
    };

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新渲染库透明测试补丁。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFO.RendDX9.dll"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("运行库必须位于单机版私有目录：" + path);
        byte[] before = File.ReadAllBytes(path), after = Patch(before, install);
        bool changed = !before.SequenceEqual(after);
        string? backup = null;
        if (changed)
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "BFO.RendDX9.dll." + Atomic.Hash(before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("BFO.RendDX9.dll 备份校验失败。");
            Atomic.Write(path, after);
        }
        return new { success = true, path, changed, status = Describe(after), backup, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after) };
    }
}
