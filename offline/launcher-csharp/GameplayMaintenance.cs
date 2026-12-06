using System.Diagnostics;

namespace BfoOffline;

internal static class GameplayMaintenance
{
    internal static object InstallWeaponEnchants(string root, bool install = true)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var p in Process.GetProcessesByName(name)) { using (p) { throw new IOException("请先正常退出游戏，再更新武器附魔。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo f ? f.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("仅更新私有运行目录。");
        var cards = WeaponEnchantPatch.LoadEnchantCards(root);
        byte[] before = File.ReadAllBytes(path), after = WeaponEnchantPatch.Patch(before, cards, install);
        string backup = Path.Combine(root, "evidence", "weapon-enchants423", "before", "BFOClient.exe." + Atomic.Hash(before) + ".bak");
        if (!File.Exists(backup)) Atomic.Write(backup, before);
        if (!File.ReadAllBytes(backup).SequenceEqual(before) || !File.ReadAllBytes(path).SequenceEqual(before)) throw new IOException("武器附魔更新前校验失败。");
        if (!before.SequenceEqual(after)) Atomic.Write(path, after);
        if (!File.ReadAllBytes(path).SequenceEqual(after)) throw new IOException("武器附魔更新后校验失败。");
        return new { success = true, game_started = false, installed = WeaponEnchantPatch.IsInstalled(after, cards), card_count = cards.Length,
            changed = !before.SequenceEqual(after), path, backup, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), live_acceptance_pending = true };
    }

    internal static object InstallClothing(string root, bool install = true)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var p in Process.GetProcessesByName(name)) { using (p) { throw new IOException("请先正常退出游戏，再更新服装。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo f ? f.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("仅更新私有运行目录。");
        byte[] before = File.ReadAllBytes(path), after = ClothingPatch.Patch(before, install);
        string backup = Path.Combine(root, "evidence", "bots-round-clothes-20261023", "before", "BFOClient.exe." + Atomic.Hash(before) + ".bak");
        if (!File.Exists(backup)) Atomic.Write(backup, before);
        if (!File.ReadAllBytes(backup).SequenceEqual(before) || !File.ReadAllBytes(path).SequenceEqual(before)) throw new IOException("服装更新前校验失败。");
        if (!before.SequenceEqual(after)) Atomic.Write(path, after);
        if (!File.ReadAllBytes(path).SequenceEqual(after)) throw new IOException("服装更新后校验失败。");
        return new { success = true, game_started = false, installed = ClothingPatch.IsInstalled(after), changed = !before.SequenceEqual(after), path, backup,
            before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), live_acceptance_pending = true };
    }

    internal static object InstallSpawnWeapon(string root)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var p in Process.GetProcessesByName(name)) { using (p) { throw new IOException("请先正常退出游戏，再更新出生武器。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo f ? f.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("仅更新私有运行目录。");
        byte[] before = File.ReadAllBytes(path), after = SpawnWeaponPatch.Patch(before);
        string backup = Path.Combine(root, "evidence", "spawn-primary423", "before", "BFOClient.exe." + Atomic.Hash(before) + ".bak");
        if (!File.Exists(backup)) Atomic.Write(backup, before);
        if (!File.ReadAllBytes(backup).SequenceEqual(before) || !File.ReadAllBytes(path).SequenceEqual(before))
            throw new IOException("出生武器更新前校验失败。");
        if (!before.SequenceEqual(after))
        {
            Atomic.Write(path, after);
            if (!File.ReadAllBytes(path).SequenceEqual(after)) throw new IOException("出生武器更新后校验失败。");
        }
        return new { success = true, game_started = false, changed = !before.SequenceEqual(after), path,
            before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), backup,
            default_weapon = "equipped primary", live_acceptance_pending = true };
    }

    internal static object InstallAmmoHud(string root)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var p in Process.GetProcessesByName(name)) { using (p) { throw new IOException("请先正常退出游戏，再更新弹药 HUD。"); } }

        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFO.MainDLL.dll"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo f ? f.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("仅更新私有运行目录。");

        byte[] before = File.ReadAllBytes(path), after = AmmoHudPatch.Patch(before);
        string backup = Path.Combine(root, "evidence", "ammo-alt-onboarding423", "before", "BFO.MainDLL.dll." + Atomic.Hash(before) + ".bak");
        if (!File.Exists(backup)) Atomic.Write(backup, before);
        if (!File.ReadAllBytes(backup).SequenceEqual(before) || !File.ReadAllBytes(path).SequenceEqual(before))
            throw new IOException("弹药 HUD 更新前校验失败。");
        if (!before.SequenceEqual(after))
        {
            Atomic.Write(path, after);
            if (!File.ReadAllBytes(path).SequenceEqual(after))
                throw new IOException("弹药 HUD 更新后校验失败。");
        }
        return new { success = true, game_started = false, changed = !before.SequenceEqual(after), path,
            before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), backup };
    }

    internal static object Install(string root)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var p in Process.GetProcessesByName(name)) { using (p) { throw new IOException("请先正常退出游戏，再更新游戏逻辑。"); } }
        var plans = new[] { ("BFO.MainDLL.dll", (Func<byte[], byte[]>)(bytes => AltEffectsPatch.Patch(AmmoHudPatch.Patch(bytes)))), ("BFOClient.exe", (Func<byte[], byte[]>)(bytes => SpawnWeaponPatch.Patch(OnboardingPatch.Patch(bytes)))) }
            .Select(x => { string path = Path.GetFullPath(Path.Combine(root, "runtime", x.Item1));
                for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo f ? f.Directory : ((DirectoryInfo)item).Parent)
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("仅更新私有运行目录。");
                var before = File.ReadAllBytes(path); return (path, before, after: x.Item2(before)); }).ToArray();
        var applied = new List<(string path, byte[] before, byte[] after)>();
        try
        {
            foreach (var p in plans)
            {
                if (p.before.SequenceEqual(p.after)) continue;
                string backup = Path.Combine(root, "evidence", "ammo-alt-onboarding423", "before", Path.GetFileName(p.path) + "." + Atomic.Hash(p.before) + ".bak");
                if (!File.Exists(backup)) Atomic.Write(backup, p.before);
                if (!File.ReadAllBytes(backup).SequenceEqual(p.before) || !File.ReadAllBytes(p.path).SequenceEqual(p.before)) throw new IOException("更新前文件校验失败。");
                applied.Add(p); Atomic.Write(p.path, p.after);
                if (!File.ReadAllBytes(p.path).SequenceEqual(p.after)) throw new IOException("更新后文件校验失败。");
            }
        }
        catch { foreach (var p in applied.AsEnumerable().Reverse()) if (File.Exists(p.path) && File.ReadAllBytes(p.path).SequenceEqual(p.after)) Atomic.Write(p.path, p.before); throw; }
        object ui = OnboardingUiPatch.Install(root);
        return new { success = true, game_started = false, implementation = "C# / .NET Framework 4.8", live_acceptance_pending = true, ui,
            files = plans.Select(p => new { p.path, before_sha256 = Atomic.Hash(p.before), after_sha256 = Atomic.Hash(p.after), changed = !p.before.SequenceEqual(p.after) }).ToArray() };
    }
}
