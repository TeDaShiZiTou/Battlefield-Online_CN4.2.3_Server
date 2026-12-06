namespace BfoOffline;

// End-of-round crash guard.
//
// 0x531A9C is pvp_eor_data::common's copy constructor:
//
//     +0x04  u32            score
//     +0x08  u8             winner
//     +0x09  u8             round
//     +0x0C  vector         playing-state history, 12-byte entries
//                           (vtable + four u16: time and both ticket counts)
//     +0x1C  vector         game_result_item rows
//     +0x2C, +0x3C, +0x4C   optional ranking / medal vectors
//
// Both leading vectors are serialized empty by RoundEnd.MatchResult.Payload -
// they carry no information the scoreboard needs - yet the client still assigns
// them from a source container that is garbage offline:
//
//   0.52852B  mov dx,[ecx+4]        EXCEPTION_ACCESS_VIOLATION, ecx=0x84000000
//   0.528F84  12-byte element loop
//   0.5294EA  copy-ctor wrapper
//   0.5302CA  element copy helper
//   0.52A675  vector::operator=  (source begin/end are garbage)
//   0.531AC4  call site of that assign for +0x0C
//
// An empty payload cannot make the source sane, so the assignment itself is
// removed: the two call sequences are replaced by nops and the destination
// vectors keep the empty state their default constructor left them in. Score,
// winner, round and the player's own result row travel through other fields and
// are untouched, so nothing visible is lost - only the ticket-history curve.
//
// Both sites are restored byte for byte by --restore-eor-guard.
internal static class RoundEndPatch
{
    // lea eax,[edi+0xC]; push eax; lea ecx,[esi+0xC]; call 0x52A5A9
    internal const int SiteStateHistory = 0x131AB8;
    // lea eax,[edi+0x1C]; push eax; lea ecx,[esi+0x1C]; call 0x53165E
    internal const int SiteResultItems = 0x131AC4;
    // lea eax,[edi+0x2C]; push eax; lea ecx,[esi+0x2C]; call 0x52A6E6
    internal const int SiteRanking = 0x131AD0;
    // lea eax,[edi+0x3C]; push eax; lea ecx,[esi+0x3C]; call 0x52D079
    internal const int SiteMedals = 0x131ADC;
    // add edi,0x4C; push edi; lea ecx,[esi+0x4C]; call 0x52A7D6
    internal const int SiteExtra = 0x131AE8;
    internal const int SiteLength = 12;

    private static readonly byte[] FactoryStateHistory = Platform.FromHex("8d470c508d4e0ce8e58affff");
    private static readonly byte[] FactoryResultItems = Platform.FromHex("8d471c508d4e1ce88efbffff");
    private static readonly byte[] FactoryRanking = Platform.FromHex("8d472c508d4e2ce80a8cffff");
    private static readonly byte[] FactoryMedals = Platform.FromHex("8d473c508d4e3ce891b5ffff");
    private static readonly byte[] FactoryExtra = Platform.FromHex("83c74c578d4e4ce8e28cffff");

    // Every list in common is empty in our payload, and each one is assigned
    // from a source that is garbage offline, so all five go. Removing the first
    // two moved the crash to +0x2C (msvcp90 wstring copy, STATUS_BREAKPOINT at
    // 0x5A4BF3), which is why the rest went with it.
    private static readonly (int site, byte[] factory)[] Sites =
    {
        (SiteStateHistory, FactoryStateHistory),
        (SiteResultItems, FactoryResultItems),
        (SiteRanking, FactoryRanking),
        (SiteMedals, FactoryMedals),
        (SiteExtra, FactoryExtra)
    };

    private static byte[] Nops() => Enumerable.Repeat((byte)0x90, SiteLength).ToArray();

    private static bool IsPatched(byte[] image, PeImage pe, int site, byte[] factory)
    {
        byte[] have = image.AsSpan(pe.Offset(site, SiteLength), SiteLength).ToArray();
        return have.SequenceEqual(factory) ? false
            : have.All(b => b == 0x90) ? true
            : throw new InvalidDataException("unknown end-of-round bytes at 0x" + site.ToString("x"));
    }

    internal static byte[] Patch(byte[] before, bool guard)
    {
        var pe = new PeImage(before);
        int imageBase = checked((int)pe.Read32(checked((int)pe.Read32(60)) + 24 + 28));
        if (imageBase != 0x400000) throw new InvalidDataException("unsupported client image base");

        var patches = new List<Patch>();
        foreach (var (site, factory) in Sites)
        {
            bool patched = IsPatched(before, pe, site, factory);
            if (patched == guard) continue;
            int offset = pe.Offset(site, SiteLength);
            byte[] have = before.AsSpan(offset, SiteLength).ToArray();
            patches.Add(new Patch(site, have, guard ? Nops() : factory));
        }
        byte[] core = patches.Count == 0 ? before : NativeFeatures.PatchImage(before, patches.ToArray(), true);
        // The board getter is the second half of the same crash: once the copy
        // constructor stops faulting the client reaches the row lookup, which
        // dereferences an uninitialised container of its own.
        return EorBoardPatch.Patch(core, guard);
    }

    internal static object Install(string root, bool guard)
    {
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        byte[] before = File.ReadAllBytes(path), after = Patch(before, guard);
        bool changed = !before.AsSpan().SequenceEqual(after);
        if (changed)
        {
            string backup = Path.Combine(root, "evidence", "faction-family-20261024", "before",
                "BFOClient.exe." + Atomic.Hash(before) + ".bak");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) File.WriteAllBytes(backup, before);
            Atomic.Write(path, after);
        }
        var pe2 = new PeImage(after);
        return new
        {
            success = true,
            path,
            changed,
            eor_guard = IsPatched(after, pe2, SiteStateHistory, FactoryStateHistory),
            eor_board_guard = EorBoardPatch.IsGuarded(after),
            before_sha256 = Platform.ToHex(Platform.Sha256(before)),
            after_sha256 = Platform.ToHex(Platform.Sha256(after))
        };
    }
}
