using System.Buffers.Binary;
using System.Text;

namespace BfoOffline;

internal static class OnboardingPatch
{
    internal const int LoginHook = 0xAC4C7, PromptCall = 0xA5D56;
    internal static byte[] LoginStub(int rva, int stateRva, int returnRva = LoginHook + 6)
    {
        using var s = new MemoryStream(); using var w = new BinaryWriter(s);
        void E(string hex) => w.Write(Platform.FromHex(hex));
        // ECX=UserInfo, AL=native login byte. Save flags and all scratch state.
        E("9c5052e8000000005a81ea"); w.Write(rva + 8);
        E("c0e8078882"); w.Write(stateRva); E("5a58247f8881680100009de9");
        w.Write(returnRva - (rva + checked((int)s.Position) + 4)); return s.ToArray();
    }
    internal static byte[] GateStub(int rva, int stateRva, int promptRva = 0xA51F2)
    {
        using var s = new MemoryStream(); using var w = new BinaryWriter(s);
        void E(string hex) => w.Write(Platform.FromHex(hex));
        E("9c50e8000000005881e8"); w.Write(rva + 7);
        E("80b8"); w.Write(stateRva); E("00740ec680"); w.Write(stateRva);
        E("00589de9"); w.Write(promptRva - (rva + checked((int)s.Position) + 4));
        E("589dc3"); return s.ToArray();
    }
    internal static byte[] Patch(byte[] before)
    {
        // Validate the existing wallet area first; never replace its thunk.
        LocalWalletPatch.Patch(before);
        var pe = new PeImage(before); int nt = checked((int)pe.Read32(60)), optional = nt + 24, table = optional + pe.Read16(nt + 20);
        int h = Enumerable.Range(0, pe.Read16(nt + 6)).Select(i => table + 40 * i)
            .Single(i => Encoding.ASCII.GetString(before, i, 8).TrimEnd('\0') == ".oflocal");
        int rva = checked((int)pe.Read32(h + 12));
        if (pe.Read32(h + 8) < 0x1000 || pe.Read32(h + 16) < 0x1000 || pe.Read32(h + 8) != pe.Read32(h + 16) || pe.Read32(h + 36) is not (0x60000020u or 0xE0000020u))
            throw new InvalidDataException("unsupported private client allocation");
        byte[] Jump(int source, int target, int length) => Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(target - source - 5), Enumerable.Repeat((byte)0x90, length - 5).ToArray());
        byte[] Call(int source, int target) => Wire.Join(new byte[] { 0xE8 }, BitConverter.GetBytes(target - source - 5));
        var patches = new[] {
            new Patch(LoginHook, Platform.FromHex("888168010000"), Jump(LoginHook, rva + 0x200, 6)),
            new Patch(PromptCall, Call(PromptCall, 0xA51F2), Call(PromptCall, rva + 0x300)),
            // The backend now decides onboarding, not unrelated local guide data.
            new Patch(0xA5D52, Platform.FromHex("7507"), Platform.FromHex("9090")),
            // Only a pending new account reaches this function. Do not let the
            // original ten-entry, shared character-ID registry cache hide it.
            new Patch(0xA531A, Platform.FromHex("0f85d0000000"), Platform.FromHex("909090909090")),
            new Patch(rva + 0x200, new byte[LoginStub(rva + 0x200, rva + 0x800).Length], LoginStub(rva + 0x200, rva + 0x800)),
            new Patch(rva + 0x300, new byte[GateStub(rva + 0x300, rva + 0x800).Length], GateStub(rva + 0x300, rva + 0x800))
        };
        if (before[pe.Offset(rva + 0x800)] != 0) throw new InvalidDataException("unknown onboarding state allocation");
        byte[] after = NativeFeatures.PatchImage(before, patches, true);
        // The private section also contains a one-byte process-lifetime latch.
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(h + 36, 4), 0xE0000020u);
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(pe.ChecksumOffset, 4), pe.Checksum(after)); return after;
    }
}
