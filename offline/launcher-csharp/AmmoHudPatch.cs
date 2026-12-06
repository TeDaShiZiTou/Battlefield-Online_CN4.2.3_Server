using System.Buffers.Binary;
using System.Text;

namespace BfoOffline;

// The 4.2.3 writer returns 488 bytes with two 56-byte weapon records beginning
// at 0x2C; the CN client consumes 52-byte rows. Drop each row's trailing DWORD.
// Reserve-magazine counters are integers in the writer and floats in the HUD.
internal static class AmmoHudPatch
{
    internal const int SlotRva = 0xABE2E0, WriterRva = 0x2EC60;
    internal static byte[] Adapter(int rva, int revision = 7, int writerRva = WriterRva)
    {
        using var s = new MemoryStream(); using var w = new BinaryWriter(s);
        void E(string hex) => w.Write(Platform.FromHex(hex.Replace(" ", "")));
        E("55 8b ec 53 56 57 81 ec e8 01 00 00 8b 5d 08 8b f4 8b fc 31 c0 b9 7a 00 00 00 f3 ab ff 75 10 ff 75 0c 56 e8");
        w.Write(writerRva - (rva + checked((int)s.Position) + 4));
        E("84 c0 74 00"); int skip = checked((int)s.Position) - 1, start = checked((int)s.Position);
        if (revision == 3 || revision == 2 || revision == 4)
        {
            // Compact each 56-byte engine record to the 52-byte client stride.
            E("50 8b fb b9 11 00 00 00 f3 a5 83 c6 04 b9 0d 00 00 00 f3 a5 83 c6 04 b9 5a 00 00 00 f3 a5");
            if (revision == 3)
            {
                foreach (var pair in new[] { (0x48, 0x3C), (0x80, 0x70) })
                {
                    if (pair.Item1 < 128) { E("8b 54 24"); w.Write((byte)pair.Item1); }
                    else { E("8b 94 24"); w.Write(pair.Item1); }
                    E("42 89 53"); w.Write((byte)pair.Item2);
                }
            }
        }
        else if (revision == 5) E("50 8b fb b9 78 00 00 00 f3 a5");
        else if (revision == 6)
        {
            E("50 8b fb b9 12 00 00 00 f3 a5 83 c6 04 b9 0d 00 00 00 f3 a5 83 c6 04 b9 59 00 00 00 f3 a5");
            E("8b 43 44 f3 0f 2a c0 f3 0f 11 43 44 8b 43 78 f3 0f 2a c0 f3 0f 11 43 78");
        }
        else if (revision == 7)
        {
            // Preserve the 44-byte header, compact each 56-byte row to 52
            // bytes by dropping only its final padding DWORD at 0x60/0x9C.
            E("50 8b fb b9 18 00 00 00 f3 a5 83 c6 04 b9 0d 00 00 00 f3 a5 83 c6 04 b9 53 00 00 00 f3 a5");
            E("8b 43 44 f3 0f 2a c0 f3 0f 11 43 44 8b 43 78 f3 0f 2a c0 f3 0f 11 43 78");
        }
        else throw new InvalidDataException("unsupported ammo adapter revision");
        E("58"); long end = s.Position; s.Position = skip; w.Write(checked((byte)(end - start))); s.Position = end;
        E("8d 65 f4 5f 5e 5b 5d c2 0c 00"); return s.ToArray();
    }
    internal static byte[] Patch(byte[] before)
    {
        var pe = new PeImage(before); int nt = checked((int)pe.Read32(60)), optional = nt + 24;
        if (pe.Read32(optional + 28) != 0x10000000) throw new InvalidDataException("unsupported player-info engine base");
        int table = optional + pe.Read16(nt + 20);
        var headers = Enumerable.Range(0, pe.Read16(nt + 6)).Select(i => table + 40 * i)
            .Where(h => Encoding.ASCII.GetString(before, h, 8).TrimEnd('\0') == ".offinfo").ToArray();
        if (headers.Length != 1) throw new InvalidDataException("expected existing private player-info adapter");
        int header = headers.Single(), rva = checked((int)pe.Read32(header + 12));
        if (pe.Read32(pe.Offset(SlotRva, 4)) != 0x10000000u + rva) throw new InvalidDataException("player-info vtable changed");
        byte[] next = Adapter(rva, 7);
        var previous = new[] { Adapter(rva, 2), Adapter(rva, 3), Adapter(rva, 4), Adapter(rva, 5), Adapter(rva, 6) };
        int oldLength = previous.Append(next).Max(x => x.Length), at = pe.Offset(rva, Math.Max(next.Length, oldLength));
        if (pe.Read32(header + 8) == next.Length && before.AsSpan(at, next.Length).SequenceEqual(next)) return (byte[])before.Clone();
        bool knownPrevious = previous.Any(old => pe.Read32(header + 8) == old.Length && before.AsSpan(at, old.Length).SequenceEqual(old));
        if (!knownPrevious || next.Length > pe.Read32(header + 16) ||
            pe.RelocationIntersects(rva, rva + Math.Max(next.Length, oldLength)))
            throw new InvalidDataException("unknown player-info adapter; refusing overwrite");
        byte[] after = (byte[])before.Clone(); next.CopyTo(after, at);
        if (oldLength > next.Length) Array.Clear(after, at + next.Length, oldLength - next.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(header + 8, 4), (uint)next.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(pe.ChecksumOffset, 4), pe.Checksum(after)); return after;
    }
}
