namespace BfoOffline;

// In-game appearance team source.
//
// SetAppearanceByCategory (0x4140C9) stores the team and class on the soldier
// object and then calls 0x413FA0, which reads the costume table for that team
// (+0x104 for team 1, +0x7E8 for team 2). The tables themselves are correct.
//
// 0x4FA64 is the property-change handler that feeds the appearance singleton:
//
//     team  = getProperty(obj, [0x820C7C] "keyTeam")
//     class = getProperty(obj, [0x820C18] "keyIndex")
//     SetAppearanceByCategory([0x831700], team, class, -1, -1, -1)
//
// On this offline build keyTeam does not follow the room selection, so revision
// 1 pointed the lookup one slot over at [0x820C80] "keyArmyType". That fixed the
// round itself but the same handler also fires in the lobby, where keyArmyType
// is not a valid team and the preview character lost its costume (transparent).
//
// Revision 2 keeps keyArmyType but validates it first. The function body at
// 0x4FA64 is redirected to a helper in .oflocal. Take care with the layout of
// that private section - it is shared:
//
//     +0x000  LocalWalletPatch stub (0x200 bytes)
//     +0x200  OnboardingPatch login stub
//     +0x300  OnboardingPatch gate stub
//     +0x500  this helper (0x100 bytes)
//     +0x800  OnboardingPatch state byte (must stay zero on disk)
//     +0x900  ClothingPatch scratch (0x700 bytes)
//
// Every team source the client itself can offer turned out to be a constant on
// this build, which is why swapping property names only ever produced "both
// sides green" (keyTeam = 1) or "both sides desert" (keyArmyType = 2). The
// lobby preview is drawn by a different path and does differ per side, so the
// truth never reaches this handler.
//
// The launcher owns the room and therefore knows the army, so it writes it into
// the tail of this window (see ClientArmyChannel) and the helper reads that
// byte first. Priority order:
//
//   0. the byte the launcher published for this round
//   1. the object itself at +0xF28
//   2. keyArmyType when it is a valid team (1 or 2)
//   3. the shipped keyTeam lookup
//
// The byte is zero in a clean process, so without the launcher - and in the
// lobby - the shipped behaviour is reproduced exactly.
internal static class CostumeArmyPatch
{
    internal const int Site = 0x4FA64;            // function start
    internal const int FunctionLength = 0x40;     // through ret 4 + padding
    internal const int StubRva = 0x7D0500;        // free .oflocal window
    internal const int StubReserve = 0x100;
    // The launcher writes the room's army here at run time (see
    // ClientArmyChannel). It sits in the unused tail of this window, so it ships
    // as zero and the client falls back to the engine properties.
    internal const int ArmySlotRva = StubRva + 0xF0;
    // Revision 2 first landed here, which is the onboarding state byte. Any
    // image still carrying it must be scrubbed back to zero.
    internal const int LegacyStubRva = 0x7D0800;
    internal const int LegacyStubReserve = 0x100;
    private const uint ImageBase = 0x400000;
    private const uint GetProperty = 0x557713;    // VA
    private const uint SetAppearance = 0x4140C9;  // VA
    private const uint KeyTeam = 0x820C7C;        // VA of the name pointer
    private const uint KeyArmyType = 0x820C80;
    private const uint KeyIndex = 0x820C18;
    private const uint Singleton = 0x831700;
    private const uint FieldTeam = 0xF28;    // object's own team field (0x414426)

    // push dword ptr [0x820C7C] / [0x820C80]
    internal static readonly byte[] ShippedPush = Platform.FromHex("ff357c0c8200");
    internal static readonly byte[] ArmyPush = Platform.FromHex("ff35800c8200");

    // Shipped function bytes (from evidence/faction-family-20261024/before,
    // sha256 a748f651...): push ebp frame, null guard, keyTeam lookup, keyIndex
    // lookup, SetAppearanceByCategory, epilogue, ret 4, 1 byte padding.
    private static readonly byte[] Factory = Platform.FromHex(
        "558bec837d080074338b4d0856ff357c0c8200e8977c1000ff35180c8200" +
        "8b4d088bf0e8877c10008b0d001783006aff6aff6aff5056e82a46fcff5e5dc20400");

    private static byte[] Variant(byte[] push)
    {
        var copy = (byte[])Factory.Clone();
        push.CopyTo(copy, 0x0D);
        return copy;
    }

    private static byte[] JumpToStub()
    {
        uint stubVa = ImageBase + (uint)StubRva, siteVa = ImageBase + (uint)Site;
        return Wire.Join(new byte[] { 0xE9 },
            BitConverter.GetBytes(unchecked((int)(stubVa - (siteVa + 5)))));
    }

    // team = getProperty(obj, keyArmyType); if team is not 1/2 re-ask keyTeam.
    // class = getProperty(obj, keyIndex);
    // SetAppearanceByCategory([0x831700], team, class, -1, -1, -1).
    internal static byte[] BuildStub()
    {
        uint stubVa = ImageBase + (uint)StubRva;
        var c = new List<byte>();
        void Emit(params byte[] bytes) => c.AddRange(bytes);
        void Call(uint target)
        {
            int pos = c.Count; Emit(0xE8);
            Emit(BitConverter.GetBytes(unchecked((int)(target - (stubVa + (uint)pos + 5)))));
        }
        // Keep obj in esi for every property lookup. A first revision recomputed
        // it from [esp+..] after another push and handed getProperty the return
        // address instead, which crashed inside its std::string work (minidump
        // frame BFOClient.exe+0x7d053e -> 0x157727 -> msvcp90). team goes to
        // ebx so esi never has to be reloaded.
        // Team source, in priority order:
        //   1. the object itself at +0xF28 - the same field the soldier costume
        //      assembly (0x414426) reads, i.e. the team the engine spawned it
        //      with. Bots get the right uniform from exactly this field.
        //   2. keyArmyType when it is a valid team (1 or 2)
        //   3. the shipped keyTeam lookup
        // The shipped build only ever used keyTeam, which is pinned to 1, so
        // the round always rendered the team-1 table for humans.
        Emit(0x53);                          // push ebx
        Emit(0x56);                          // push esi
        Emit(0x8B, 0x74, 0x24, 0x0C);        // mov esi,[esp+0xC] (obj)
        Emit(0x85, 0xF6);                    // test esi,esi
        int jeEnd = c.Count; Emit(0x74, 0x00);
        // 0. the army the launcher published for this round
        Emit(0xA1); Emit(BitConverter.GetBytes(ImageBase + (uint)ArmySlotRva));  // mov eax,[slot]
        Emit(0x83, 0xF8, 0x01);              // cmp eax,1
        int jeSlot1 = c.Count; Emit(0x74, 0x00);
        Emit(0x83, 0xF8, 0x02);              // cmp eax,2
        int jeSlot2 = c.Count; Emit(0x74, 0x00);
        Emit(0x8B, 0x86); Emit(BitConverter.GetBytes(FieldTeam));   // mov eax,[esi+0xF28]
        Emit(0x83, 0xF8, 0x01);              // cmp eax,1
        int jeHave1 = c.Count; Emit(0x74, 0x00);
        Emit(0x83, 0xF8, 0x02);              // cmp eax,2
        int jeHave2 = c.Count; Emit(0x74, 0x00);
        Emit(0xFF, 0x35); Emit(BitConverter.GetBytes(KeyArmyType));
        Emit(0x8B, 0xCE);                    // mov ecx,esi
        Call(GetProperty);
        Emit(0x83, 0xF8, 0x01);              // cmp eax,1
        int jeArmy1 = c.Count; Emit(0x74, 0x00);
        Emit(0x83, 0xF8, 0x02);              // cmp eax,2
        int jeArmy2 = c.Count; Emit(0x74, 0x00);
        Emit(0xFF, 0x35); Emit(BitConverter.GetBytes(KeyTeam));
        Emit(0x8B, 0xCE);                    // mov ecx,esi
        Call(GetProperty);
        int have = c.Count;                  // mov ebx,eax (team)
        Emit(0x8B, 0xD8);
        Emit(0xFF, 0x35); Emit(BitConverter.GetBytes(KeyIndex));
        Emit(0x8B, 0xCE);                    // mov ecx,esi (obj, untouched)
        Call(GetProperty);
        Emit(0x8B, 0x0D); Emit(BitConverter.GetBytes(Singleton));
        Emit(0x6A, 0xFF, 0x6A, 0xFF, 0x6A, 0xFF);
        Emit(0x50, 0x53);                    // push eax (class), push ebx (team)
        Call(SetAppearance);
        int end = c.Count;                   // pop esi; pop ebx; ret 4
        Emit(0x5E, 0x5B, 0xC2, 0x04, 0x00);
        c[jeEnd + 1] = checked((byte)(end - (jeEnd + 2)));
        c[jeSlot1 + 1] = checked((byte)(have - (jeSlot1 + 2)));
        c[jeSlot2 + 1] = checked((byte)(have - (jeSlot2 + 2)));
        c[jeHave1 + 1] = checked((byte)(have - (jeHave1 + 2)));
        c[jeHave2 + 1] = checked((byte)(have - (jeHave2 + 2)));
        c[jeArmy1 + 1] = checked((byte)(have - (jeArmy1 + 2)));
        c[jeArmy2 + 1] = checked((byte)(have - (jeArmy2 + 2)));
        return c.ToArray();
    }

    internal static bool IsArmy(byte[] image)
    {
        var pe = new PeImage(image);
        byte[] have = image.AsSpan(pe.Offset(Site, FunctionLength), FunctionLength).ToArray();
        return have[0] == 0xE9;
    }

    internal static byte[] Patch(byte[] before, bool useArmy)
    {
        var pe = new PeImage(before);
        int nt = checked((int)pe.Read32(60)), opt = nt + 24;
        if (pe.Read32(opt + 28) != ImageBase)
            throw new InvalidDataException("unsupported costume client");
        int site = pe.Offset(Site, FunctionLength), stub = pe.Offset(StubRva, StubReserve);
        byte[] have = before.AsSpan(site, FunctionLength).ToArray();
        byte[] stubHave = before.AsSpan(stub, StubReserve).ToArray();
        bool redirected = have[0] == 0xE9 &&
            have.Skip(5).All(b => b == 0x90) &&
            BitConverter.ToInt32(have, 1) == unchecked((int)(ImageBase + (uint)StubRva - (ImageBase + (uint)Site + 5)));
        byte[] stubWant = BuildStub();
        bool stubPresent = stubHave.AsSpan(0, stubWant.Length).SequenceEqual(stubWant)
            && stubHave.Skip(stubWant.Length).All(b => b == 0);

        var patches = new List<Patch>();
        byte[] legacyHave = before.AsSpan(pe.Offset(LegacyStubRva, LegacyStubReserve), LegacyStubReserve).ToArray();
        if (legacyHave.Any(b => b != 0))
            patches.Add(new Patch(LegacyStubRva, legacyHave, new byte[LegacyStubReserve]));

        if (useArmy)
        {
            if (redirected && stubPresent && patches.Count == 0) return before;
            if (redirected)
            {
                // A redirect from an older revision is already in place but the
                // helper body changed: refresh it in place, keep the redirect.
                if (!stubPresent)
                    patches.Add(new Patch(StubRva, stubHave, Wire.Join(stubWant, new byte[StubReserve - stubWant.Length])));
                return NativeFeatures.PatchImage(before, patches.ToArray(), true);
            }
            byte[] factory = Variant(ShippedPush), army = Variant(ArmyPush);
            if (!have.SequenceEqual(factory) && !have.SequenceEqual(army))
                throw new InvalidDataException("unknown appearance handler at 0x" + Site.ToString("x"));
            patches.Add(new Patch(Site, have, Wire.Join(JumpToStub(), new byte[FunctionLength - 5].Select(_ => (byte)0x90).ToArray())));
            patches.Add(new Patch(StubRva, stubHave, Wire.Join(stubWant, new byte[StubReserve - stubWant.Length])));
        }
        else
        {
            if (!redirected && have.SequenceEqual(Factory) && !stubHave.Any(b => b != 0) && patches.Count == 0) return before;
            patches.Add(new Patch(Site, have, Factory));
            patches.Add(new Patch(StubRva, stubHave, new byte[StubReserve]));
        }
        return NativeFeatures.PatchImage(before, patches.ToArray(), true);
    }

    internal static object Install(string root, bool useArmy)
    {
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        byte[] before = File.ReadAllBytes(path), after = Patch(before, useArmy);
        bool changed = !before.AsSpan().SequenceEqual(after);
        if (changed)
        {
            string backup = Path.Combine(root, "evidence", "faction-family-20261024", "before",
                "BFOClient.exe." + Atomic.Hash(before) + ".bak");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) File.WriteAllBytes(backup, before);
            Atomic.Write(path, after);
        }
        return new
        {
            success = true,
            path,
            changed,
            appearance_uses_army = IsArmy(after),
            before_sha256 = Platform.ToHex(Platform.Sha256(before)),
            after_sha256 = Platform.ToHex(Platform.Sha256(after))
        };
    }
}
