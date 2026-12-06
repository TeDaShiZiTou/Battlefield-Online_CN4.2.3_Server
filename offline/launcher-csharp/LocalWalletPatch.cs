using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace BfoOffline;

internal static class LocalWalletPatch
{
    internal const int Hook = 0x65DB1, Epilogue = 0x65ECB, ShellIat = 0x380964;
    private static readonly byte[] Original = Platform.FromHex("8a80f9000000");
    private static readonly byte[] Marker = Encoding.ASCII.GetBytes("BFOL_LOCAL_WALLET_V1\0");
    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);
    internal static byte[] Stub(int rva)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        void Emit(string hex) => writer.Write(Platform.FromHex(hex));
        // Existing __EH_prolog3 has executed. Preserve all registers/flags,
        // derive module base without absolute relocations, stdcall ShellExecuteW,
        // and use the ORIGINAL __EH_epilog3 / ret 4. No networking on game thread.
        Emit("9c60e8000000005b81eb"); writer.Write(rva + 7);
        Emit("6a056a006a008d83"); writer.Write(rva + 0x100); Emit("508d83"); writer.Write(rva + 0xE0);
        Emit("506a00ff93"); writer.Write(ShellIat); Emit("619de9"); writer.Write(Epilogue - (rva + checked((int)stream.Position) + 4));
        if (stream.Length >= 0x80) throw new InvalidDataException("wallet stub allocation");
        stream.SetLength(0x200); stream.Position = 0x80; writer.Write(Marker);
        stream.Position = 0xE0; writer.Write(Encoding.Unicode.GetBytes("open\0"));
        stream.Position = 0x100; writer.Write(Encoding.Unicode.GetBytes(LocalWalletServer.Address + "\0"));
        return stream.ToArray();
    }
    private static byte[] Jump(int rva) => Wire.Join(new byte[] { 0xE9 }, Wire.U32(unchecked((uint)(rva - Hook - 5))), new byte[] { 0x90 });
    internal static byte[] Patch(byte[] before)
    {
        var pe = new PeImage(before);
        int nt = checked((int)pe.Read32(60)), optional = nt + 24, count = pe.Read16(nt + 6), table = optional + pe.Read16(nt + 20);
        if (pe.Read32(optional + 28) != 0x400000 || pe.RelocationIntersects(Hook, Hook + 6)) throw new InvalidDataException("unsupported wallet client layout");
        if (!before.AsSpan(pe.Offset(0x65DA0), 12).SequenceEqual(Platform.FromHex("6a28b857957500e85c722e00")) ||
            !before.AsSpan(pe.Offset(0x65EC5), 15).SequenceEqual(Platform.FromHex("ff1564097800e810722e00c204006a")))
            throw new InvalidDataException("unknown native recharge handler; refusing overwrite");
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 40;
            if (Encoding.ASCII.GetString(before, entry, 8).TrimEnd('\0') != ".oflocal") continue;
            int existing = checked((int)pe.Read32(entry + 12)); byte[] expected = Stub(existing);
            if (!before.AsSpan(pe.Offset(existing), expected.Length).SequenceEqual(expected) ||
                !before.AsSpan(pe.Offset(Hook), 6).SequenceEqual(Jump(existing))) throw new InvalidDataException("unknown local wallet patch revision");
            return (byte[])before.Clone();
        }
        if (!before.AsSpan(pe.Offset(Hook), 6).SequenceEqual(Original)) throw new InvalidDataException("native recharge hook was modified");
        int header = table + count * 40;
        if (header + 40 > pe.Read32(optional + 60) || before.Skip(header).Take(40).Any(b => b != 0)) throw new InvalidDataException("no free PE section header");
        int fileAlignment = checked((int)pe.Read32(optional + 36)), sectionAlignment = checked((int)pe.Read32(optional + 32));
        if (fileAlignment != 0x200 || sectionAlignment != 0x1000) throw new InvalidDataException("unsupported PE alignment");
        int last = table + (count - 1) * 40;
        int rva = Align(checked((int)(pe.Read32(last + 12) + Math.Max(pe.Read32(last + 8), pe.Read32(last + 16)))), sectionAlignment);
        if (rva < pe.Read32(optional + 56)) throw new InvalidDataException("overlapping native section");
        int raw = Align(before.Length, fileAlignment); var after = new byte[checked(raw + 0x1000)]; before.CopyTo(after, 0);
        Stub(rva).CopyTo(after, raw); Encoding.ASCII.GetBytes(".oflocal").CopyTo(after, header);
        void W32(int at, int value) => BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(at, 4), unchecked((uint)value));
        W32(header + 8, 0x1000); W32(header + 12, rva); W32(header + 16, 0x1000); W32(header + 20, raw); W32(header + 36, 0x60000020);
        BinaryPrimitives.WriteUInt16LittleEndian(after.AsSpan(nt + 6, 2), checked((ushort)(count + 1)));
        W32(optional + 4, checked((int)pe.Read32(optional + 4) + 0x1000)); W32(optional + 56, rva + 0x1000);
        Jump(rva).CopyTo(after, pe.Offset(Hook)); W32(pe.ChecksumOffset, unchecked((int)pe.Checksum(after)));
        return after;
    }
    internal static object Install(string root)
    {
        // Maintenance only. Never kill a game or silently update an in-use image.
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先正常退出游戏，再更新充值入口。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("充值补丁仅允许独立的私有运行目录。");
        byte[] before = File.ReadAllBytes(path), after = Patch(before);
        string backup = Path.Combine(root, "evidence", "local-wallet423-before", "BFOClient." + Atomic.Hash(before) + ".exe");
        if (!before.SequenceEqual(after))
        {
            if (File.Exists(backup) && !File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("充值入口备份冲突。");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            if (!File.ReadAllBytes(path).SequenceEqual(before)) throw new IOException("客户端在准备更新时发生变化。");
            try { Atomic.Write(path, after); if (!File.ReadAllBytes(path).SequenceEqual(after)) throw new IOException("充值入口写入验证失败。"); }
            catch { if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(after)) Atomic.Write(path, before); throw; }
        }
        return new { success = true, implementation = "C#", path, backup, address = LocalWalletServer.Address,
            before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), game_started = false, live_acceptance_pending = true };
    }
}
