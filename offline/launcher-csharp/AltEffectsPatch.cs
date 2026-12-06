using System.Buffers.Binary;
using System.Text;

namespace BfoOffline;

internal static class AltEffectsPatch
{
    internal const int Hook = 0x4DD68F;
    // Local balance policy: the native item script supplies duration (5/10 s),
    // but no speed factor. Apply 1.25 only to run/sprint, never to templates,
    // vehicles, crouching or other players without their own active type 1.
    internal static byte[] SprintStub(int rva, int manager = 0xD0A10, int query = 0xD0870, int continuation = Hook + 6)
    {
        using var s = new MemoryStream(); using var w = new BinaryWriter(s);
        void E(string hex) => w.Write(Platform.FromHex(hex.Replace(" ", "")));
        void Call(int target) { E("e8"); w.Write(target - (rva + checked((int)s.Position) + 4)); }
        int Branch(byte opcode) { w.Write(opcode); int p = (int)s.Position; E("00"); return p; }
        void To(int branch, int label) { long p = s.Position; s.Position = branch; w.Write(checked((byte)(label - branch - 1))); s.Position = p; }
        // Replay the overwritten native factor call and final speed product.
        E("ff d0 d8 4c 24 44 9c 60 83 ec 08 dd 1c 24 83 fd 03"); int run = Branch(0x74);
        E("83 fd 04"); int inactiveStance = Branch(0x75); int check = (int)s.Position; To(run, check);
        E("8b ce 8b 06 ff 50 5c 6a 01 50"); Call(manager); E("8b c8 85 c9"); int noManager = Branch(0x74);
        Call(query); E("3c01"); int inactive = Branch(0x75);
        E("dd0424 680000a03f d80c24 83c404 dd1c24"); int doneJump = Branch(0xEB);
        int missing = (int)s.Position; E("83c408"); int done = (int)s.Position;
        To(noManager, missing); To(inactiveStance, done); To(inactive, done); To(doneJump, done);
        E("dd0424 83c408 61 9d e9"); w.Write(continuation - (rva + checked((int)s.Position) + 4)); return s.ToArray();
    }
    internal static byte[] Patch(byte[] before)
    {
        var pe = new PeImage(before); int nt = checked((int)pe.Read32(60)), opt = nt + 24, count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        if (pe.Read32(opt + 28) != 0x10000000) throw new InvalidDataException("unsupported sprint engine");
        byte[] Jump(int rva) => Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(rva - Hook - 5), new byte[] { 0x90 });
        foreach (int h in Enumerable.Range(0, count).Select(i => table + i * 40))
        {
            if (Encoding.ASCII.GetString(before, h, 8).TrimEnd('\0') != ".offalt") continue;
            int rva = checked((int)pe.Read32(h + 12)); byte[] expected = SprintStub(rva);
            if (!before.AsSpan(pe.Offset(Hook), 6).SequenceEqual(Jump(rva)) || pe.Read32(h + 8) != expected.Length ||
                !before.AsSpan(pe.Offset(rva), expected.Length).SequenceEqual(expected)) throw new InvalidDataException("unknown active-effects patch");
            return (byte[])before.Clone();
        }
        if (!before.AsSpan(pe.Offset(Hook), 6).SequenceEqual(Platform.FromHex("ffd0d84c2444")) || pe.RelocationIntersects(Hook, Hook + 6))
            throw new InvalidDataException("unknown movement implementation; refusing overwrite");
        int header = table + count * 40;
        if (header + 40 > pe.Read32(opt + 60) || before.Skip(header).Take(40).Any(b => b != 0)) throw new InvalidDataException("no free active-effects section header");
        int Align(int v, int a) => checked((v + a - 1) / a * a);
        int fileAlignment = checked((int)pe.Read32(opt + 36)), sectionAlignment = checked((int)pe.Read32(opt + 32));
        int last = table + (count - 1) * 40, section = Align(checked((int)(pe.Read32(last + 12) + Math.Max(pe.Read32(last + 8), pe.Read32(last + 16)))), sectionAlignment);
        byte[] code = SprintStub(section); int raw = Align(before.Length, fileAlignment), size = Align(code.Length, fileAlignment);
        byte[] after = new byte[raw + size]; before.CopyTo(after, 0); code.CopyTo(after, raw); Encoding.ASCII.GetBytes(".offalt").CopyTo(after, header);
        void W32(int p, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(p, 4), value);
        W32(header + 8, (uint)code.Length); W32(header + 12, (uint)section); W32(header + 16, (uint)size); W32(header + 20, (uint)raw); W32(header + 36, 0x60000020);
        BinaryPrimitives.WriteUInt16LittleEndian(after.AsSpan(nt + 6, 2), checked((ushort)(count + 1)));
        W32(opt + 4, checked(pe.Read32(opt + 4) + (uint)size)); W32(opt + 56, (uint)Align(section + code.Length, sectionAlignment));
        Jump(section).CopyTo(after, pe.Offset(Hook)); W32(pe.ChecksumOffset, pe.Checksum(after)); return after;
    }
}
