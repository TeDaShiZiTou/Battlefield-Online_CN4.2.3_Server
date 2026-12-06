namespace BfoOffline;

// Per-team costume table selection.
//
// The soldier object carries two costume tables, each seven classes by nine
// slots (stride 0xFC per class, 0x1C per slot):
//
//     +0x104    team 1 table
//     +0x7E8    team 2 table
//
// 0x413C8D(team, class, slot, name) writes them; the nine slot names are
// exactly the columns of default_dressset_templatename in Data/script.vfs:
// dress_head, dress_face, dress_uniform, dress_torso_front, dress_torso_back,
// dress_waist, dress_legs, dress_fullset, dress_poseweapon. That table holds
// two sets of seven classes, tagged by army:
//
//     USA (idx 0-6)   usk_hd_helmet / usk_fc_basic / usk_bd_lite ...   -> 龙帝国
//     RUS (idx 7-13)  mck_hd_beret  / mck_fc_basic / mck_bd_lite ...   -> 联邦
//
// Every reader in the shipped binary agrees on the same convention, so the
// tables are not mixed up by the engine:
//
//     0x413C8D   writer         team 2 -> +0x7E8, team 1 -> +0x104
//     0x413FA0   preview read   takes the team as an argument
//     0x41430F   in-game read   reads [esi+0xF28]
//     0x414426   in-game read   reads [esi+0xF28]
//
// What is wrong is which army ends up in which table: team 1 is 联邦
// (getTeamName(1) == "MEC") but is dressed from the USA set, so 联邦 wears the
// 龙帝国 desert outfit. The lobby preview takes the army as an argument and is
// already right, which is why it disagreed with the map.
//
// So only the two in-game readers are inverted - both of them, because they
// live in the same function and either one can win depending on map state.
// The preview reader is restored to its shipped bytes and left alone.
internal static class CostumeTeamPatch
{
    private readonly record struct Site(int Rva, byte[] Shipped, byte[] Swapped, byte[]? Legacy)
    {
        internal int Length => Shipped.Length;
    }

    // In-game: the 7-class loop at 0x41430F picks the table with a pair of
    // lea instructions, swapped by exchanging their immediates so no register
    // or frame state changes.
    private const int LoopTeam2 = 0x14319;   // lea edi, [esi+0x7E8]
    private const int LoopTeam1 = 0x14326;   // lea edi, [esi+0x104]
    // In-game: the per-class application right after the loop.
    private const int SoldierTeam = 0x14426; // cmp dword ptr [esi+0xF28], 1

    // Preview: takes the team as an argument, shipped bytes are correct.
    private const int PreviewTeam2 = 0x13FA3; // cmp dword ptr [ebp+8], 2
    private const int PreviewTeam1 = 0x13FB6; // cmp dword ptr [ebp+8], 1

    private static readonly Site[] InGame =
    {
        new(LoopTeam2, Hex("8dbee8070000"), Hex("8dbe04010000"), null),
        new(LoopTeam1, Hex("8dbe04010000"), Hex("8dbee8070000"), null),
        new(SoldierTeam, Hex("83be280f000001"), Hex("83be280f000002"), null)
    };

    // Preview: takes the team as an argument, shipped bytes are correct. The
    // Legacy column is the inverted form an earlier revision of this patch
    // wrote; it is recognised so the installer can put it back.
    private static readonly Site[] Preview =
    {
        new(PreviewTeam2, Hex("837d0802"), Hex("837d0802"), Hex("837d0801")),
        new(PreviewTeam1, Hex("837d0801"), Hex("837d0801"), Hex("837d0802"))
    };

    private static byte[] Hex(string s) => Platform.FromHex(s);

    internal static bool IsSwapped(byte[] image)
    {
        var pe = new PeImage(image);
        foreach (Site site in InGame)
            if (!image.AsSpan(pe.Offset(site.Rva, site.Length), site.Length).SequenceEqual(site.Swapped))
                return false;
        return true;
    }

    internal static bool IsShipped(byte[] image)
    {
        var pe = new PeImage(image);
        foreach (Site site in InGame)
            if (!image.AsSpan(pe.Offset(site.Rva, site.Length), site.Length).SequenceEqual(site.Shipped))
                return false;
        foreach (Site site in Preview)
            if (!image.AsSpan(pe.Offset(site.Rva, site.Length), site.Length).SequenceEqual(site.Shipped))
                return false;
        return true;
    }

    internal static byte[] Patch(byte[] before, bool swap, bool includePreview = false)
    {
        var pe = new PeImage(before);
        int nt = checked((int)pe.Read32(60)), opt = nt + 24;
        if (pe.Read32(opt + 28) != 0x400000)
            throw new InvalidDataException("unsupported costume client");

        var patches = new List<Patch>();
        // The preview reader always goes back to its shipped bytes; an earlier
        // revision inverted it too and that is what flipped the lobby mannequin.
        foreach (Site site in Preview.Concat(InGame))
        {
            byte[] target = swap ? site.Swapped : site.Shipped;
            // The preview reader takes the team as an argument and shipped is
            // already right, so it only changes when explicitly asked - then it
            // goes to the inverted form recorded as Legacy.
            if (site.Legacy is not null) target = includePreview && swap ? site.Legacy! : site.Shipped;
            byte[] have = before.AsSpan(pe.Offset(site.Rva, site.Length), site.Length).ToArray();
            if (!have.SequenceEqual(site.Shipped) && !have.SequenceEqual(site.Swapped) &&
                (site.Legacy is null || !have.SequenceEqual(site.Legacy)))
                throw new InvalidDataException("unknown costume table selector at 0x" + site.Rva.ToString("x"));
            if (!have.SequenceEqual(target))
                patches.Add(new(site.Rva, have, target));
        }
        return patches.Count == 0 ? before : NativeFeatures.PatchImage(before, patches.ToArray(), true);
    }

    internal static object Install(string root, bool swap, bool includePreview = false)
    {
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        byte[] before = File.ReadAllBytes(path), after = Patch(before, swap, includePreview);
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
            costume_tables_swapped = IsSwapped(after),
            preview_restored = IsShipped(after) || PreviewRestored(after),
            before_sha256 = Platform.ToHex(Platform.Sha256(before)),
            after_sha256 = Platform.ToHex(Platform.Sha256(after))
        };
    }

    private static bool PreviewRestored(byte[] image)
    {
        var pe = new PeImage(image);
        foreach (Site site in Preview)
            if (!image.AsSpan(pe.Offset(site.Rva, site.Length), site.Length).SequenceEqual(site.Shipped))
                return false;
        return true;
    }
}
