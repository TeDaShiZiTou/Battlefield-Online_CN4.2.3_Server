using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace BfoOffline;

// Promotes the first player added to an empty squad via SquadManager::addToSquad
// (BFO.MainDLL.dll RVA 0x0EE1E0) to Squad Leader when Squad::leader is unset (-1).
//
// Why this is required for Q-menu tactical orders ("跟随" / AIRMFollowMe):
//   - `host.pmgr_addToSquad(team, squadId, playerId)` calls 0x100EE1E0, which creates
//     the squad with `[squad+0x04] = -1` and appends `playerId` to `members`, without
//     calling SquadManager::setSquadLeader (0x100EE260).
//   - `BFO.MainDLL.dll` exposes no `pmgr_setSquadLeader` binding to Python.
//   - `BFO.AIDLL.dll` checks `squadLeaderIndex` (logs "No squad leader assigned" at
//     0x100F2D0F when < 0) when distributing squad orders such as AIRMFollowMe (0x0C).
//
// Hook site at RVA 0x0EE24C (8 bytes, relocation-free):
//   55             push ebp             ; playerId
//   8B CE          mov  ecx, esi        ; SquadManager*
//   E8 6C FA FF FF call 0x100EDCC0      ; refreshHud(playerId)
// On entry: ebx = team, edi = squadId, ebp = playerId, esi = SquadManager*.
// Resumes at RVA 0x0EE254 (`pop edi; pop esi; pop ebp; mov al, 1; pop ebx; ret 0x10`).
// Existing squads with a valid leader (`>= 0`) are left completely untouched.
internal static class SquadAutoLeaderPatch
{
    internal const string SectionName = ".ofsq";
    internal const int HookRva = 0x0EE24C;
    internal const int HookLength = 8;
    internal const int ResumeRva = 0x0EE254;
    internal const int GetSquadLeaderRva = 0x0ED630; // thiscall(team, squadId) ret 8
    internal const int SetSquadLeaderRva = 0x0EE260; // thiscall(team, squadId, playerId) ret 0x0C
    internal const int RefreshHudRva = 0x0EDCC0;     // thiscall(playerId) ret 4
    internal const int Reserve = 0x200;
    internal const int MarkerOffset = 0x180;

    internal static readonly byte[] OriginalHook = Platform.FromHex("558bcee86cfaffff");
    private static readonly byte[] Marker = Encoding.ASCII.GetBytes("BFOL_SQUAD_LEADER_V1\0");

    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);

    internal static byte[] BuildSection(int sectionRva)
    {
        var code = new List<byte>(160);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var rel8 = new List<(int pos, string target)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void J8(byte op, string target) { E(op); rel8.Add((code.Count, target)); E(0); }

        E(0xE8, 0x00, 0x00, 0x00, 0x00);         // call $+5
        int afterCall = code.Count;
        E(0x58);                                 // pop eax
        E(0x2D); U32(checked((uint)(sectionRva + afterCall))); // sub eax, sectionRva+afterCall (moduleBase)
        E(0x50);                                 // push eax ([esp] = moduleBase)

        // Guard SquadManager*, team in {1, 2}, squadId in [1, 255], playerId >= 0.
        E(0x81, 0xFE, 0x00, 0x00, 0x01, 0x00);   // cmp esi, 0x10000
        J8(0x72, "do_refresh");                  // jb do_refresh
        E(0x8D, 0x43, 0xFF);                     // lea eax, [ebx - 1]
        E(0x83, 0xF8, 0x01);                     // cmp eax, 1
        J8(0x77, "do_refresh");                  // ja do_refresh
        E(0x83, 0xFF, 0x01);                     // cmp edi, 1
        J8(0x7C, "do_refresh");                  // jl do_refresh
        E(0x81, 0xFF, 0xFF, 0x00, 0x00, 0x00);   // cmp edi, 0xFF
        J8(0x7F, "do_refresh");                  // jg do_refresh
        E(0x85, 0xED);                           // test ebp, ebp
        J8(0x78, "do_refresh");                  // js do_refresh

        // Skip promotion if squad already has a leader (getSquadLeader >= 0).
        E(0x8B, 0x04, 0x24);                     // mov eax, [esp] (moduleBase)
        E(0x57);                                 // push edi (squadId)
        E(0x53);                                 // push ebx (team)
        E(0x8B, 0xCE);                           // mov ecx, esi (SquadManager*)
        E(0x8D, 0x90); U32(GetSquadLeaderRva);   // lea edx, [eax + GetSquadLeaderRva]
        E(0xFF, 0xD2);                           // call edx (ret 8)
        E(0x85, 0xC0);                           // test eax, eax
        J8(0x79, "do_refresh");                  // jns do_refresh

        // Promote playerId (ebp) to leader; setSquadLeader also calls refreshHud(ebp).
        E(0x8B, 0x04, 0x24);                     // mov eax, [esp] (moduleBase)
        E(0x55);                                 // push ebp (playerId)
        E(0x57);                                 // push edi (squadId)
        E(0x53);                                 // push ebx (team)
        E(0x8B, 0xCE);                           // mov ecx, esi (SquadManager*)
        E(0x8D, 0x90); U32(SetSquadLeaderRva);   // lea edx, [eax + SetSquadLeaderRva]
        E(0xFF, 0xD2);                           // call edx (ret 0x0C)
        E(0x58);                                 // pop eax (moduleBase)
        E(0x8D, 0x90); U32(ResumeRva);           // lea edx, [eax + ResumeRva]
        E(0xFF, 0xE2);                           // jmp edx

        Mark("do_refresh");
        E(0x8B, 0x04, 0x24);                     // mov eax, [esp] (moduleBase)
        E(0x55);                                 // push ebp (playerId)
        E(0x8B, 0xCE);                           // mov ecx, esi (SquadManager*)
        E(0x8D, 0x90); U32(RefreshHudRva);       // lea edx, [eax + RefreshHudRva]
        E(0xFF, 0xD2);                           // call edx (ret 4)
        E(0x58);                                 // pop eax (moduleBase)
        E(0x8D, 0x90); U32(ResumeRva);           // lea edx, [eax + ResumeRva]
        E(0xFF, 0xE2);                           // jmp edx

        if (code.Count >= MarkerOffset)
            throw new InvalidDataException($"squad auto-leader stub overflow: {code.Count} >= {MarkerOffset}");
        foreach (var (pos, target) in rel8)
        {
            int delta = labels[target] - (pos + 1);
            if (delta < -128 || delta > 127)
                throw new InvalidDataException($"squad auto-leader short branch overflow: {target}={delta}");
            code[pos] = unchecked((byte)(sbyte)delta);
        }

        byte[] section = new byte[Reserve];
        code.CopyTo(section, 0);
        Marker.CopyTo(section, MarkerOffset);
        return section;
    }

    private static byte[] JumpTo(int targetRva) =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(targetRva - HookRva - 5)), new byte[] { 0x90, 0x90, 0x90 });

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
        return image.AsSpan(pe.Offset(HookRva, HookLength), HookLength).SequenceEqual(JumpTo(rva))
            && image.AsSpan(pe.Offset(rva, Reserve), Reserve).SequenceEqual(BuildSection(rva));
    }

    internal static byte[] Patch(byte[] before, bool install = true)
    {
        var pe = new PeImage(before);
        if (pe.RelocationIntersects(HookRva, HookRva + HookLength))
            throw new InvalidDataException("squad auto-leader hook intersects relocation table");
        int existingIndex = FindSection(before, out int existingHeader, out int existingRva);
        byte[] hookNow = before.AsSpan(pe.Offset(HookRva, HookLength), HookLength).ToArray();

        if (!install)
        {
            if (existingIndex < 0 && hookNow.SequenceEqual(OriginalHook))
                return (byte[])before.Clone();
            if (existingIndex < 0 || (!hookNow.SequenceEqual(OriginalHook) && !hookNow.SequenceEqual(JumpTo(existingRva))))
                throw new InvalidDataException("unknown squad auto-leader hook state; refusing restore");
            byte[] restored = (byte[])before.Clone();
            OriginalHook.CopyTo(restored, pe.Offset(HookRva, HookLength));
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(pe.ChecksumOffset), pe.Checksum(restored));
            return restored;
        }

        if (!hookNow.SequenceEqual(OriginalHook) && !(existingIndex >= 0 && hookNow.SequenceEqual(JumpTo(existingRva))))
            throw new InvalidDataException("unexpected bytes at SquadManager::addToSquad hook 0x0EE24C");

        int nt = checked((int)pe.Read32(0x3C)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        int fileAlignment = checked((int)pe.Read32(opt + 36)), sectionAlignment = checked((int)pe.Read32(opt + 32));
        if (fileAlignment != 0x200 || sectionAlignment != 0x1000)
            throw new InvalidDataException("unsupported PE alignment in BFO.MainDLL.dll");

        if (existingIndex >= 0)
        {
            if (pe.Read32(existingHeader + 16) < Reserve)
                throw new InvalidDataException("existing .ofsq section is smaller than required");
            byte[] expected = BuildSection(existingRva);
            if (hookNow.SequenceEqual(JumpTo(existingRva))
                && before.AsSpan(pe.Offset(existingRva, Reserve), Reserve).SequenceEqual(expected))
                return (byte[])before.Clone();
            byte[] updated = (byte[])before.Clone();
            JumpTo(existingRva).CopyTo(updated, pe.Offset(HookRva, HookLength));
            expected.CopyTo(updated, pe.Offset(existingRva, Reserve));
            BinaryPrimitives.WriteUInt32LittleEndian(updated.AsSpan(pe.ChecksumOffset), pe.Checksum(updated));
            return updated;
        }

        int header = table + count * 40;
        if (header + 40 > pe.Read32(opt + 60) || before.Skip(header).Take(40).Any(b => b != 0))
            throw new InvalidDataException("no free PE section header in BFO.MainDLL.dll for .ofsq");

        int last = table + (count - 1) * 40;
        int newRva = Align(checked((int)(pe.Read32(last + 12) + Math.Max(pe.Read32(last + 8), pe.Read32(last + 16)))), sectionAlignment);
        int newRaw = Align(before.Length, fileAlignment);
        byte[] after = new byte[checked(newRaw + Reserve)];
        before.CopyTo(after, 0);
        BuildSection(newRva).CopyTo(after, newRaw);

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
        JumpTo(newRva).CopyTo(after, pe.Offset(HookRva, HookLength));
        W32(pe.ChecksumOffset, unchecked((int)pe.Checksum(after)));
        return after;
    }

    internal static object Describe(byte[] mainDll) => new
    {
        hook_rva = $"0x{HookRva:x}",
        installed = IsInstalled(mainDll),
        section = SectionName,
        max_squad_members = 8,
    };

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新小队队长自动分配补丁。"); } }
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
        return new
        {
            success = true,
            changed,
            backup,
            status = Describe(after),
        };
    }
}
