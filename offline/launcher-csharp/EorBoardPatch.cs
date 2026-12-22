namespace BfoOffline;

internal sealed record EorBoardGuardPlan(
    string Path,
    byte[] Before,
    byte[] After,
    bool AlreadyInstalled,
    bool InstalledAfter);

// Second end-of-round crash guard: bounds-only guards for both EOR row getters.
//
// 1. result_row at RVA 0x12C749 (VA 0x52C749, stub RVA 0x7D0600):
//    bool __thiscall result_row(container* ecx, u8 index, row* out)
//    Copies [begin + index * 0x150 - 0xF0] via 0x52BE59 (private block).
//
// 2. common_row at RVA 0x131FDA (VA 0x531FDA, stub RVA 0x7D0700):
//    bool __thiscall common_row(container* ecx, u8 index, common* out)
//    Copies [begin + index * 0x150 - 0x14C] via 0x531A9C (common block).
//
// Neither shipped getter validates index == 0 (heap underflow!), null begin,
// end <= begin, absurd container span, null out pointer, or non-user row
// pointer. Unlike RoundEndPatch's 5 NOPs (which wipe game_result_item at
// 0x131AC4), these guards preserve all valid EOR data populated by
// RoundEnd.MatchResult.Payload and return false only for invalid lookups.
internal static class EorBoardPatch
{
    internal const uint ImageBase = 0x400000;
    internal const int SiteLength = 6;      // push ebp / mov ebp,esp / cmp byte [ecx],0
    internal const int StubReserve = 0x100;
    private const int EntryStride = 0x150;
    private const int MaxEntries = 100;     // Matches offline_bots.MAX_MAP_PLAYERS
    private const int MaxSpanBytes = EntryStride * MaxEntries;

    // bool __thiscall result_row(container* ecx, u8 index, row* out)
    internal const int Site = 0x12C749;
    internal const int StubRva = 0x7D0600;
    private const uint CopyCtor = 0x12BE59;
    private const int ResultBias = -0xF0;

    // bool __thiscall common_row(container* ecx, u8 index, common* out)
    internal const int CommonSite = 0x131FDA;
    internal const int CommonStubRva = 0x7D0700;
    private const uint CommonCopyCtor = 0x131A9C;
    private const int CommonBias = -0x14C;

    private static readonly byte[] Factory = Platform.FromHex("558bec803900");

    private readonly record struct GetterSpec(string Name, int Site, int StubRva, int Bias, uint CopyCtor);

    private static readonly GetterSpec[] Getters =
    [
        new("result_row", Site, StubRva, ResultBias, CopyCtor),
        new("common_row", CommonSite, CommonStubRva, CommonBias, CommonCopyCtor),
    ];

    internal static byte[] BuildStub(int stubRva, int elementBias, uint copyCtorRva)
    {
        var c = new List<byte>();
        var toFail = new List<int>();
        void Emit(params byte[] b) => c.AddRange(b);
        void Fail(byte opcode) { toFail.Add(c.Count); Emit(opcode, 0x00); }
        void Rel32(uint target)
        {
            uint from = ImageBase + (uint)stubRva + (uint)(c.Count - 1);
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
        Emit(0x3D); Emit(BitConverter.GetBytes(EntryStride));  // cmp eax,0x150
        Fail(0x72);                              // jb fail
        Emit(0x3D); Emit(BitConverter.GetBytes(MaxSpanBytes)); // cmp eax,0x8340 (100 entries)
        Fail(0x77);                              // ja fail
        Emit(0x99);                              // cdq
        Emit(0xBF); Emit(BitConverter.GetBytes(EntryStride));  // mov edi,0x150
        Emit(0xF7, 0xFF);                        // idiv edi            -> entry count
        Emit(0x0F, 0xB6, 0x75, 0x08);            // movzx esi,byte [ebp+8]
        Emit(0x85, 0xF6);                        // test esi,esi        reject index 0 underflow
        Fail(0x74);                              // je fail
        Emit(0x39, 0xF0);                        // cmp eax,esi
        Fail(0x72);                              // jb fail
        Emit(0x8B, 0x41, 0x0C);                  // mov eax,[ecx+0xC]
        Emit(0x69, 0xF6); Emit(BitConverter.GetBytes(EntryStride)); // imul esi,esi,0x150
        Emit(0x8B, 0x4D, 0x0C);                  // mov ecx,[ebp+0xC]   out row
        Emit(0x85, 0xC9);                        // test ecx,ecx
        Fail(0x74);                              // je fail
        Emit(0x8D, 0x84, 0x06); Emit(BitConverter.GetBytes(elementBias)); // lea eax,[esi+eax+bias]
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);      // cmp eax,0x10000
        Fail(0x72);                              // jb fail
        Emit(0x3D, 0x00, 0x00, 0x00, 0x7F);      // cmp eax,0x7F000000
        Fail(0x73);                              // jae fail
        Emit(0x50);                              // push eax
        Emit(0xE8); Rel32(copyCtorRva);          // call copy ctor
        Emit(0xB0, 0x01);                        // mov al,1
        Emit(0xEB, 0x02);                        // jmp done
        int fail = c.Count;                      // fail:
        Emit(0x32, 0xC0);                        // xor al,al
        Emit(0x5F);                              // done: pop edi
        Emit(0x5E);                              // pop esi
        Emit(0x5D);                              // pop ebp
        Emit(0xC2, 0x08, 0x00);                  // ret 8
        foreach (int at in toFail) c[at + 1] = checked((byte)(fail - (at + 2)));
        if (c.Count > StubReserve) throw new InvalidOperationException("EOR stub exceeds reserved cave");
        return c.ToArray();
    }

    private static byte[] JumpToStub(int site, int stubRva) => Wire.Join(new byte[] { 0xE9 },
        BitConverter.GetBytes(unchecked(ImageBase + (uint)stubRva - (ImageBase + (uint)site + 5))),
        new byte[] { 0x90 });

    internal static byte[] Patch(byte[] before, bool guard)
    {
        var pe = new PeImage(before);
        int nt = checked((int)pe.Read32(60)), opt = nt + 24;
        if (pe.Read32(opt + 28) != ImageBase) throw new InvalidDataException("unsupported result board client");

        var patches = new List<Patch>();
        foreach (var g in Getters)
        {
            int site = pe.Offset(g.Site, SiteLength), stub = pe.Offset(g.StubRva, StubReserve);
            byte[] have = before.AsSpan(site, SiteLength).ToArray();
            byte[] stubHave = before.AsSpan(stub, StubReserve).ToArray();
            byte[] jump = JumpToStub(g.Site, g.StubRva);
            bool redirected = have.SequenceEqual(jump);
            byte[] stubWant = BuildStub(g.StubRva, g.Bias, g.CopyCtor);
            bool stubPresent = stubHave.AsSpan(0, stubWant.Length).SequenceEqual(stubWant)
                && stubHave.Skip(stubWant.Length).All(b => b == 0);

            if (guard)
            {
                if (redirected && stubPresent) continue;
                if (!redirected && !have.SequenceEqual(Factory))
                    throw new InvalidDataException("unknown result board getter " + g.Name + " at 0x" + g.Site.ToString("x"));
                if (!redirected) patches.Add(new Patch(g.Site, have, jump));
                if (!stubPresent) patches.Add(new Patch(g.StubRva, stubHave, Wire.Join(stubWant, new byte[StubReserve - stubWant.Length])));
            }
            else
            {
                if (!redirected && stubHave.All(b => b == 0)) continue;
                if (!redirected && !have.SequenceEqual(Factory))
                    throw new InvalidDataException("unknown result board getter " + g.Name + " at 0x" + g.Site.ToString("x"));
                if (redirected) patches.Add(new Patch(g.Site, have, Factory));
                if (!stubHave.All(b => b == 0)) patches.Add(new Patch(g.StubRva, stubHave, new byte[StubReserve]));
            }
        }
        return patches.Count == 0 ? before : NativeFeatures.PatchImage(before, patches.ToArray(), true);
    }

    internal static bool IsInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        foreach (var g in Getters)
        {
            byte[] have = image.AsSpan(pe.Offset(g.Site, SiteLength), SiteLength).ToArray();
            byte[] stubHave = image.AsSpan(pe.Offset(g.StubRva, StubReserve), StubReserve).ToArray();
            byte[] stubWant = BuildStub(g.StubRva, g.Bias, g.CopyCtor);
            if (!have.SequenceEqual(JumpToStub(g.Site, g.StubRva))) return false;
            if (!stubHave.AsSpan(0, stubWant.Length).SequenceEqual(stubWant)) return false;
            if (!stubHave.Skip(stubWant.Length).All(b => b == 0)) return false;
        }
        return true;
    }

    internal static bool IsGuarded(byte[] image) => IsInstalled(image);

    internal static EorBoardGuardPlan Prepare(string path, bool enabled = true)
    {
        string full = Path.GetFullPath(path);
        for (FileSystemInfo? item = new FileInfo(full); item != null; item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("BFOClient 必须位于单机版私有目录：" + full);
        byte[] before = File.ReadAllBytes(full);
        byte[] after = Patch(before, enabled);
        return new(full, before, after, IsInstalled(before), IsInstalled(after));
    }

    internal static object Install(string root, bool enabled = true)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { using (p) { throw new IOException("请先正常退出游戏，再更新结算界面边界保护。"); } }
        var plan = Prepare(Path.Combine(root, "runtime", "BFOClient.exe"), enabled);
        string? backup = null;
        if (!plan.Before.SequenceEqual(plan.After))
        {
            backup = Path.Combine(root, "evidence", "eor-guards423", "before",
                "BFOClient.exe." + Atomic.Hash(plan.Before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, plan.Before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(plan.Before))
                throw new IOException("BFOClient 原始备份校验失败。");
            Atomic.Write(plan.Path, plan.After);
            if (!File.ReadAllBytes(plan.Path).SequenceEqual(plan.After))
                throw new IOException("BFOClient 结算边界保护复验失败。");
        }
        var applied = Prepare(plan.Path, enabled);
        var pe = new PeImage(applied.Before);
        return new
        {
            success = true,
            path = plan.Path,
            changed = !plan.Before.SequenceEqual(plan.After),
            installed = applied.AlreadyInstalled,
            backup,
            before_sha256 = Atomic.Hash(plan.Before),
            after_sha256 = Atomic.Hash(applied.Before),
            checksum_valid = pe.Read32(pe.ChecksumOffset) == pe.Checksum(applied.Before),
            sites = Getters.Select(g => new { g.Name, site = $"0x{g.Site:x}", stub = $"0x{g.StubRva:x}" }).ToArray(),
        };
    }

    internal static object Describe(EorBoardGuardPlan plan)
    {
        var pe = new PeImage(plan.After);
        return new
        {
            path = plan.Path,
            before_sha256 = Atomic.Hash(plan.Before),
            after_sha256 = Atomic.Hash(plan.After),
            already_installed = plan.AlreadyInstalled,
            installed = plan.InstalledAfter,
            file_changed = !plan.Before.SequenceEqual(plan.After),
            checksum_valid = pe.Read32(pe.ChecksumOffset) == pe.Checksum(plan.After),
            sites = Getters.Select(g => new { g.Name, site = $"0x{g.Site:x}", stub = $"0x{g.StubRva:x}" }).ToArray(),
        };
    }
}

internal static class EorBoardPatchTests
{
    internal static object Run(string root)
    {
        var tests = new List<string>();
        void Require(bool ok, string label) { if (!ok) throw new InvalidDataException("TEST FAILED: " + label); tests.Add(label); }
        byte[] source = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
        byte[] guarded = EorBoardPatch.Patch(source, true);
        var pe = new PeImage(guarded);
        Require(EorBoardPatch.IsInstalled(guarded), "both EOR getter guards installed");
        Require(pe.Read32(pe.ChecksumOffset) == pe.Checksum(guarded), "checksum valid after install");
        Require(EorBoardPatch.Patch(guarded, true).SequenceEqual(guarded), "install idempotent");
        // Verify index==0 reject bytes (85 F6 74) appear in both stubs.
        foreach (int stubRva in new[] { EorBoardPatch.StubRva, EorBoardPatch.CommonStubRva })
        {
            byte[] stub = guarded.AsSpan(pe.Offset(stubRva, EorBoardPatch.StubReserve), EorBoardPatch.StubReserve).ToArray();
            int idx = -1;
            for (int i = 0; i < stub.Length - 2; i++) if (stub[i] == 0x85 && stub[i + 1] == 0xF6 && stub[i + 2] == 0x74) { idx = i; break; }
            Require(idx > 0, $"index==0 underflow guard present at stub 0x{stubRva:x}");
        }
        // Verify RoundEndPatch NOP site 0x131AC4 was NOT wiped.
        byte[] itemAssign = guarded.AsSpan(pe.Offset(RoundEndPatch.SiteResultItems, RoundEndPatch.SiteLength), RoundEndPatch.SiteLength).ToArray();
        Require(!itemAssign.All(b => b == 0x90), "0x131AC4 game_result_item assignment preserved");
        byte[] restored = EorBoardPatch.Patch(guarded, false);
        var peR = new PeImage(restored);
        Require(!EorBoardPatch.IsInstalled(restored), "guards restore cleanly");
        Require(peR.Read32(peR.ChecksumOffset) == peR.Checksum(restored), "checksum valid after restore");
        Require(EorBoardPatch.Patch(restored, false).SequenceEqual(restored), "restore idempotent");
        Require(EorBoardPatch.Patch(restored, true).SequenceEqual(guarded), "reinstall roundtrip exact");
        byte[] bad = (byte[])restored.Clone();
        bad[peR.Offset(EorBoardPatch.CommonSite)] ^= 0xFF;
        bool rejected = false;
        try { EorBoardPatch.Patch(bad, true); } catch (InvalidDataException) { rejected = true; }
        Require(rejected, "unknown common_row bytes rejected");
        return new { success = true, tests };
    }
}
