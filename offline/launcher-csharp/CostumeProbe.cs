using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BfoOffline;

/// <summary>
/// Reads the live costume state out of a running BFOClient instead of guessing
/// it from disassembly.
///
/// The in-game uniform path is a single global:
///   0x41430F  eax = [esi+0xF28]  -> 1 => table at esi+0x104, 2 => esi+0x7E8
///   0x414426  same field, second branch
///   0x4140C9  SetAppearanceByCategory writes [esi+0xF28]
/// esi is the appearance singleton held in the global at 0x831700, so there is
/// exactly one "current team" for the whole client. Probing it while a round is
/// running tells us definitively whether the team ever changes.
/// </summary>
internal static class CostumeProbe
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessVmRead = 0x0010;

    private const uint AppearanceSlot = 0x831700;   // holds the singleton pointer
    private const uint TeamFieldOffset = 0xF28;     // last team handed to SetAppearanceByCategory
    private const uint ClassFieldOffset = 0xF2C;
    private const uint CustomFlagOffset = 0x70;     // non-zero skips the team-table branch
    private const uint TableTeam1 = 0x104;
    private const uint TableTeam2 = 0x7E8;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr handle, IntPtr address,
        byte[] buffer, int size, out int read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public int Size;
        public int Usage;
        public int ProcessId;
        public IntPtr HeapList;
        public IntPtr ModuleId;
        public int Threads;
        public int ParentProcessId;
        public int Priority;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    private static int FindClient()
    {
        IntPtr snap = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;
        try
        {
            var entry = new ProcessEntry32 { Size = Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32FirstW(snap, ref entry)) return 0;
            do
            {
                if (string.Equals(entry.File, "BFOClient.exe", StringComparison.OrdinalIgnoreCase))
                    return entry.ProcessId;
            } while (Process32NextW(snap, ref entry));
            return 0;
        }
        finally { CloseHandle(snap); }
    }

    private static uint Read32(IntPtr handle, uint address)
    {
        byte[] buffer = new byte[4];
        if (!ReadProcessMemory(handle, (IntPtr)address, buffer, 4, out int got) || got != 4) return 0xFFFFFFFF;
        return BitConverter.ToUInt32(buffer, 0);
    }

    private static uint Read8(IntPtr handle, uint address)
    {
        byte[] buffer = new byte[1];
        if (!ReadProcessMemory(handle, (IntPtr)address, buffer, 1, out int got) || got != 1) return 0xFFFFFFFF;
        return buffer[0];
    }

    /// <summary>
    /// Reads the first bytes of both costume tables. Each of the 7 classes is
    /// 0xFC bytes and holds 9 slot names of 0x1C bytes, so dumping the head of
    /// each table shows which uniform family actually landed in it.
    /// </summary>
    private static string TableSample(IntPtr handle, uint table)
    {
        byte[] buffer = new byte[0x1C * 3];
        if (!ReadProcessMemory(handle, (IntPtr)table, buffer, buffer.Length, out _)) return "unreadable";
        var parts = new List<string>();
        for (int slot = 0; slot < 3; slot++)
        {
            uint pointer = BitConverter.ToUInt32(buffer, slot * 0x1C);
            parts.Add("0x" + pointer.ToString("x"));
        }
        return string.Join(",", parts);
    }

    // Confirmed holder for I_CBFOUserInfo is 0x83CE9C (field +0xD4 = nArmyTeam).
    private static readonly uint[] UserInfoCandidates = { 0x83CE9C, 0x83DF68, 0x83CEC8, 0x83CEA4, 0x83DF6C, 0x83DF70 };

    private static Dictionary<string, string> ArmyCandidates(IntPtr handle)
    {
        var found = new Dictionary<string, string>();
        foreach (uint slot in UserInfoCandidates)
        {
            uint pointer = Read32(handle, slot);
            if (pointer == 0 || pointer == 0xFFFFFFFF || pointer < 0x10000) continue;
            uint at = Read32(handle, pointer + 0xD4);
            found["slot_0x" + slot.ToString("x") + "_ptr_0x" + pointer.ToString("x")] =
                "nArmyTeam(+0xD4)=" + at.ToString();
        }
        return found;
    }

    // Globals consumed by the custom spawn descriptor (0x7CE000) and by the
    // dress overlay inside SetAppearanceByCategory (0x4140C9 -> 0x55E914):
    //   [0x83CEA0] I_CBFOUserInfo*  (word +0x24 = local player id, +0xC = class)
    //   [0x83CE9C] loadout container; kit entries at +0x54C..+0x550, stride
    //              0x110, each entry: +0x28 key, +0xD4 row base, +0xD8 row end,
    //              row = key*0x44, six item ids at +0x28..+0x40.
    // When these rows are empty the spawn helper bails to default equipment and
    // the dress overlay paints nothing (transparent preview character).
    private static object LoadoutState(IntPtr handle, uint klass)
    {
        uint user = Read32(handle, 0x83CEA0);
        uint container = Read32(handle, 0x83CE9C);
        if (user == 0xFFFFFFFF || container == 0xFFFFFFFF)
            return new { error = "globals unreadable" };
        var result = new Dictionary<string, object>();
        if (user != 0 && user >= 0x10000)
        {
            result["user_ptr"] = "0x" + user.ToString("x");
            result["user_id(+0x24)"] = (Read32(handle, user + 0x24) & 0xFFFF).ToString();
            result["user_class(+0xC)"] = Read32(handle, user + 0xC).ToString();
        }
        else result["user_ptr"] = "null";
        if (container == 0 || container < 0x10000) { result["container_ptr"] = "null"; return result; }
        result["container_ptr"] = "0x" + container.ToString("x");
        uint begin = Read32(handle, container + 0x54C), end = Read32(handle, container + 0x550);
        if (begin == 0xFFFFFFFF || end == 0xFFFFFFFF || end < begin || end - begin > 0x110 * 32)
        {
            result["kit_entries"] = "unreadable";
            return result;
        }
        int entries = 0;
        var keys = new List<string>();
        for (uint entry = begin; entry + 0x110 <= end && entries < 16; entry += 0x110, entries++)
        {
            uint key = Read32(handle, entry + 0x28);
            keys.Add(key.ToString());
            if (key != klass) continue;
            uint rowBase = Read32(handle, entry + 0xD4), rowEnd = Read32(handle, entry + 0xD8);
            if (rowBase == 0 || rowBase == 0xFFFFFFFF || rowEnd < rowBase || rowEnd - rowBase < 7 * 0x44)
            {
                result["kit_rows"] = "missing (base=0x" + rowBase.ToString("x") + " end=0x" + rowEnd.ToString("x") + ")";
                continue;
            }
            for (uint kitType = 0; kitType < 7; kitType++)
            {
                var items = new List<string>();
                for (uint slot = 0; slot < 6; slot++)
                    items.Add(Read32(handle, rowBase + kitType * 0x44 + 0x28 + slot * 4).ToString());
                result["kit_row_type" + kitType] = string.Join(",", items);
            }
        }
        result["kit_entry_keys"] = string.Join(",", keys);
        return result;
    }

    internal static object Run()
    {
        int pid = FindClient();
        if (pid == 0) return new { error = "BFOClient.exe is not running; start a round first" };

        IntPtr handle = OpenProcess(ProcessVmRead | ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            return new { error = "cannot open BFOClient: " + new Win32Exception(Marshal.GetLastWin32Error()).Message };
        try
        {
            uint singleton = Read32(handle, AppearanceSlot);
            if (singleton == 0xFFFFFFFF || singleton == 0)
                return new { pid, error = "appearance singleton pointer is not readable" };

            uint team = Read32(handle, singleton + TeamFieldOffset);
            uint klass = Read32(handle, singleton + ClassFieldOffset);
            uint custom = Read32(handle, singleton + CustomFlagOffset);
            return new
            {
                pid,
                singleton = "0x" + singleton.ToString("x"),
                team,
                @class = klass,
                custom_flag = custom,
                note = team == 1 ? "team 1 -> +0x104 (联邦/绿)"
                     : team == 2 ? "team 2 -> +0x7E8 (龙帝国/沙漠)"
                     : "team is neither 1 nor 2 - the branch at 0x41430F is skipped",
                table_team1_head = TableSample(handle, singleton + TableTeam1),
                table_team2_head = TableSample(handle, singleton + TableTeam2),
                army_candidates = ArmyCandidates(handle),
                army_slot = Read8(handle, ClientArmyChannel.ImageBase + ClientArmyChannel.SlotRva),
                army_slot_note = "byte the launcher writes for this round; 0 = stub falls back to engine properties",
                loadout = LoadoutState(handle, klass)
            };
        }
        finally { CloseHandle(handle); }
    }
}
