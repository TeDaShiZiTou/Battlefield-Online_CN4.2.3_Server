namespace BfoOffline;

// Second end-of-round crash guard: the result-board row getter.
//
// After the five common assignments were removed (RoundEndPatch) the client
// survived long enough to paint the victory board and then died a few seconds
// later:
//
//   0.535A4642  msvcr90 memcpy                EXCEPTION_ACCESS_VIOLATION
//   0.52BE99    element copy ctor             (wstring/vector fields of a row)
//   0.52C783    getter: element[index] -> 0x52BE59
//   0.52D344    result board fill-in          (0x52D2A7)
//
// The getter at 0x52C749 walks a container whose layout is
//
//     +0x00  u8             "has data"
//     +0x0C  begin
//     +0x10  end            entries are 0x150 bytes each
//
// and hands begin + index * 0x150 - 0xF0 to the copy constructor without ever
// checking that begin/end describe real memory. Offline the container reports
// "has data" while its begin/end are uninitialised, so the copy constructor
// reads a wild pointer. The same pattern bit the common block: the payload
// cannot make the source sane, only a check at the reader can.
//
// The getter is redirected to a helper that reproduces the shipped logic and
// adds the guards the original lacks: a null begin, an end at or below begin,
// fewer than one whole entry, or more than 64 entries all answer "no row".
// Callers already handle a negative answer - 0x52D346 jumps to the cleanup
// exit at 0x52E122 - so the board simply skips that row instead of faulting.
internal static class EorBoardPatch
{
    internal const uint ImageBase = 0x400000;

    // bool __thiscall result_row(container* ecx, u8 index, row* out)
    internal const int Site = 0x12C749;
    internal const int SiteLength = 6;      // push ebp / mov ebp,esp / cmp byte [ecx],0
    internal const int StubRva = 0x7D0600;  // free .oflocal window above the costume helper
    internal const int StubReserve = 0x100;
    private const uint CopyCtor = 0x12BE59;

    private static readonly byte[] Factory = Platform.FromHex("558bec803900");

    private static byte[] BuildStub()
    {
        var c = new List<byte>();
        var toFail = new List<int>();
        void Emit(params byte[] b) => c.AddRange(b);
        void Fail(byte opcode) { toFail.Add(c.Count); Emit(opcode, 0x00); }
        void Rel32(uint target)
        {
            // The E8 opcode has already been emitted, so the call starts one
            // byte back from the current length.
            uint from = ImageBase + StubRva + (uint)(c.Count - 1);
            Emit(BitConverter.GetBytes(unchecked(ImageBase + target - (from + 5))));
        }

        Emit(0x55);                              // push ebp
        Emit(0x8B, 0xEC);                        // mov ebp,esp
        Emit(0x56);                              // push esi
        Emit(0x57);                              // push edi
        Emit(0x80, 0x39, 0x00);                  // cmp byte ptr [ecx],0
        Fail(0x74);                              // je fail
        Emit(0x8B, 0x41, 0x0C);                  // mov eax,[ecx+0xC]   begin
        Emit(0x85, 0xC0);                        // test eax,eax
        Fail(0x74);                              // je fail
        Emit(0x8B, 0x51, 0x10);                  // mov edx,[ecx+0x10]  end
        Emit(0x39, 0xC2);                        // cmp edx,eax
        Fail(0x76);                              // jbe fail
        Emit(0x8B, 0xC2);                        // mov eax,edx
        Emit(0x2B, 0x41, 0x0C);                  // sub eax,[ecx+0xC]   byte count
        Emit(0x3D, 0x50, 0x01, 0x00, 0x00);      // cmp eax,0x150
        Fail(0x72);                              // jb fail
        Emit(0x3D, 0x00, 0x60, 0x00, 0x00);      // cmp eax,0x6000      (64 entries max)
        Fail(0x77);                              // ja fail
        Emit(0x99);                              // cdq
        Emit(0xBF, 0x50, 0x01, 0x00, 0x00);      // mov edi,0x150
        Emit(0xF7, 0xFF);                        // idiv edi            -> entry count
        Emit(0x0F, 0xB6, 0x75, 0x08);            // movzx esi,byte [ebp+8]
        Emit(0x39, 0xF0);                        // cmp eax,esi
        Fail(0x72);                              // jb fail
        Emit(0x8B, 0x41, 0x0C);                  // mov eax,[ecx+0xC]
        Emit(0x69, 0xF6, 0x50, 0x01, 0x00, 0x00);// imul esi,esi,0x150
        Emit(0x8B, 0x4D, 0x0C);                  // mov ecx,[ebp+0xC]   out row
        Emit(0x8D, 0x84, 0x06, 0x10, 0xFF, 0xFF, 0xFF); // lea eax,[esi+eax-0xF0]
        // Range check on the row itself. The container can advertise sane
        // begin/end and still hand out a wild pointer: the win at 14:02 died
        // inside msvcp90 reading 0x0000003d, i.e. an element pointer of ~0x25.
        // A real row lives in the module heap, far above the first 64K and
        // below the shared user/kernel boundary, so anything outside is junk.
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);      // cmp eax,0x10000
        Fail(0x72);                              // jb fail
        Emit(0x3D, 0x00, 0x00, 0x00, 0x7F);      // cmp eax,0x7F000000
        Fail(0x73);                              // jae fail
        Emit(0x50);                              // push eax
        Emit(0xE8); Rel32(CopyCtor);             // call 0x52BE59
        Emit(0xB0, 0x01);                        // mov al,1
        Emit(0xEB, 0x02);                        // jmp done
        int fail = c.Count;                      // fail:
        Emit(0x32, 0xC0);                        // xor al,al
        Emit(0x5F);                              // done: pop edi
        Emit(0x5E);                              // pop esi
        Emit(0x5D);                              // pop ebp
        Emit(0xC2, 0x08, 0x00);                  // ret 8
        // toFail holds the opcode index; the displacement sits right behind it
        // and is relative to the next instruction, i.e. at + 2.
        foreach (int at in toFail) c[at + 1] = checked((byte)(fail - (at + 2)));
        return c.ToArray();
    }

    private static byte[] JumpToStub() => Wire.Join(new byte[] { 0xE9 },
        BitConverter.GetBytes(unchecked(ImageBase + (uint)StubRva - (ImageBase + (uint)Site + 5))),
        new byte[] { 0x90 });

    internal static byte[] Patch(byte[] before, bool guard)
    {
        var pe = new PeImage(before);
        int nt = checked((int)pe.Read32(60)), opt = nt + 24;
        if (pe.Read32(opt + 28) != ImageBase) throw new InvalidDataException("unsupported result board client");
        int site = pe.Offset(Site, SiteLength), stub = pe.Offset(StubRva, StubReserve);
        byte[] have = before.AsSpan(site, SiteLength).ToArray();
        byte[] stubHave = before.AsSpan(stub, StubReserve).ToArray();
        byte[] jump = JumpToStub();
        bool redirected = have.SequenceEqual(jump);
        byte[] stubWant = BuildStub();
        bool stubPresent = stubHave.AsSpan(0, stubWant.Length).SequenceEqual(stubWant)
            && stubHave.Skip(stubWant.Length).All(b => b == 0);

        var patches = new List<Patch>();
        if (guard)
        {
            if (redirected && stubPresent) return before;
            if (!redirected && !have.SequenceEqual(Factory))
                throw new InvalidDataException("unknown result board getter at 0x" + Site.ToString("x"));
            if (!redirected) patches.Add(new Patch(Site, have, jump));
            patches.Add(new Patch(StubRva, stubHave, Wire.Join(stubWant, new byte[StubReserve - stubWant.Length])));
        }
        else
        {
            if (!redirected && stubHave.All(b => b == 0)) return before;
            patches.Add(new Patch(Site, have, Factory));
            patches.Add(new Patch(StubRva, stubHave, new byte[StubReserve]));
        }
        return NativeFeatures.PatchImage(before, patches.ToArray(), true);
    }

    internal static bool IsGuarded(byte[] image)
    {
        var pe = new PeImage(image);
        byte[] have = image.AsSpan(pe.Offset(Site, SiteLength), SiteLength).ToArray();
        return have.SequenceEqual(JumpToStub());
    }
}
