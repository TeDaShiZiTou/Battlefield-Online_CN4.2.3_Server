using System.Buffers.Binary;
using System.Text;

namespace BfoOffline;

internal static class Wire
{
    public const int MaxPayload = 256 * 1024;
    public static byte[] U32(uint n) => BitConverter.GetBytes(n);
    public static byte[] U32(int n) => U32(unchecked((uint)n));
    public static byte[] U64(ulong n) => BitConverter.GetBytes(n);
    public static byte[] U16(int n) => BitConverter.GetBytes(checked((ushort)n));
    public static byte[] Bytes(params byte[] values) => values;
    public static byte[] Zero(int count) => new byte[count];
    public static byte[] Join(params byte[][] arrays) => arrays.SelectMany(a => a).ToArray();
    public static byte[] Wide(string value)
    {
        var data = Encoding.Unicode.GetBytes(value);
        return Join(U32(data.Length), data);
    }
    public static byte[] Vector(IEnumerable<byte[]> items)
    {
        var rows = items.ToArray();
        return Join(U32(rows.Length), Join(rows));
    }
    public static uint Id(string name)
    {
        uint a = 0, b = 0;
        foreach (byte c in Encoding.ASCII.GetBytes(name)) { a = (a + c) % 253; b = (b + a) % 253; }
        return a | b << 16;
    }
    public static byte[] Crypt(byte[] data, bool decrypt = false)
    {
        if (data.Length % 8 != 0) throw new InvalidDataException("unaligned XTEA input");
        uint[] key = [928053778, 581880385, unchecked((uint)-290537809), unchecked((uint)-1157710658)];
        var result = new byte[data.Length];
        unchecked
        {
            for (int pos = 0; pos < data.Length; pos += 8)
            {
                uint a = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos)), b = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
                uint sum = decrypt ? 0x9E3779B9u * 32 : 0;
                for (int i = 0; i < 32; i++)
                {
                    if (decrypt)
                    {
                        b -= (sum + key[(sum >> 11) & 3]) ^ (a + ((a << 4) ^ (a >> 5)));
                        sum -= 0x9E3779B9u;
                        a -= (sum + key[sum & 3]) ^ (b + ((b << 4) ^ (b >> 5)));
                    }
                    else
                    {
                        a += (sum + key[sum & 3]) ^ (b + ((b << 4) ^ (b >> 5)));
                        sum += 0x9E3779B9u;
                        b += (sum + key[(sum >> 11) & 3]) ^ (a + ((a << 4) ^ (a >> 5)));
                    }
                }
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pos), a);
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pos + 4), b);
            }
        }
        return result;
    }
    public static byte[] Encode(string name, byte[] payload, uint sequence)
    {
        if (payload.Length > MaxPayload) throw new InvalidDataException("oversized packet");
        int padded = (payload.Length + 7) & ~7;
        return Join(U32(padded), Crypt(Join(U32(payload.Length), U32(322), U32(Id(name)), U32(sequence), payload, Zero(padded - payload.Length))));
    }
    public static Packet Decode(byte[] frame)
    {
        if (frame.Length < 20) throw new InvalidDataException("short frame");
        uint padded = BitConverter.ToUInt32(frame, 0);
        if (padded > MaxPayload || padded % 8 != 0 || frame.Length != padded + 20) throw new InvalidDataException("invalid frame length");
        byte[] plain = Crypt(Platform.Slice(frame, 4, frame.Length - 4), true);
        uint size = BitConverter.ToUInt32(plain, 0), version = BitConverter.ToUInt32(plain, 4);
        if (size > padded || padded - size > 7 || version != 322) throw new InvalidDataException("invalid decrypted header");
        return new Packet(BitConverter.ToUInt32(plain, 8), BitConverter.ToUInt32(plain, 12), Platform.Slice(plain, 16, (int)size));
    }
}

internal record Packet(uint Kind, uint Sequence, byte[] Payload);

internal sealed class Reader(byte[] data)
{
    public int Pos { get; private set; }
    public int Remaining => data.Length - Pos;
    public byte[] Take(int length)
    {
        if (length < 0 || length > Remaining) throw new InvalidDataException("truncated field");
        var value = Platform.Slice(data, Pos, length); Pos += length; return value;
    }
    public uint UInt() => BitConverter.ToUInt32(Take(4), 0);
    public ushort UShort() => BitConverter.ToUInt16(Take(2), 0);
    public byte Byte() => Take(1)[0];
    public string Wide()
    {
        uint size = UInt();
        if (size > 8192 || size % 2 != 0) throw new InvalidDataException("invalid UTF-16 length");
        return new UnicodeEncoding(false, false, true).GetString(Take((int)size));
    }
    public void Tail() { if (Remaining != 0 && Remaining != 4) throw new InvalidDataException("invalid transport tail"); }
}
