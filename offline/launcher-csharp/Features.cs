using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BfoOffline;

internal static class Atomic
{
    public static void Write(string path, byte[] data)
    {
        string destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(data, 0, data.Length); file.Flush(true); }
            Platform.ReplaceFile(temp, destination);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"原子写入失败：{destination}。{error.Message}", error);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { /* Preserve the primary write/replace failure. */ }
            catch (UnauthorizedAccessException) { /* Preserve the primary write/replace failure. */ }
        }
    }
    public static void Json(string path, object value) => Write(path, JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions { WriteIndented = true }));
    public static string Hash(byte[] data) => Platform.ToHex(Platform.Sha256(data)).ToLowerInvariant();
}
internal sealed record Features
{
    [JsonPropertyName("version")] public int Version { get; init; } = 1;
    [JsonPropertyName("disable_vsync")] public bool DisableVsync { get; init; }
    [JsonPropertyName("disable_mouse_smoothing")] public bool DisableMouseSmoothing { get; init; }
    [JsonPropertyName("enable_performance_mode")] public bool EnablePerformanceMode { get; init; }
    [JsonPropertyName("show_gpu_hud")] public bool ShowGpuHud { get; init; } = true;
    [JsonPropertyName("network_mode")] public string NetworkMode { get; init; } = LanNetwork.ModeOffline;
    [JsonPropertyName("lan_host_ip")] public string LanHostIp { get; init; } = "";
    [JsonPropertyName("lan_lobby_port")] public int LanLobbyPort { get; init; } = LanNetwork.DefaultLobbyPort;
    [JsonPropertyName("lan_game_port")] public int LanGamePort { get; init; } = LanNetwork.DefaultGamePort;
    public static Features Load(string root)
    {
        string path = Path.Combine(root, "launcher-settings.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<Features>(File.ReadAllText(path)) ?? throw new InvalidDataException("启动器选项必须为 JSON 对象。") : new();
    }
    public void Save(string root) => Atomic.Json(Path.Combine(root, "launcher-settings.json"), this);
}
internal sealed record Patch(int Rva, byte[] Old, byte[] New);
internal sealed record PatchPlan(string Path, byte[] Before, byte[] After, Patch[] Patches, bool Enabled);

internal sealed class PeImage
{
    private readonly byte[] data;
    private readonly int optional, sections, count;
    public int ChecksumOffset => optional + 64;
    public int CoffCharacteristicsOffset => optional - 2;
    public ushort Machine => Read16(optional - 20);
    public ushort Characteristics => Read16(CoffCharacteristicsOffset);
    public PeImage(byte[] data)
    {
        this.data = data;
        if (data.Length < 64 || Read16(0) != 0x5A4D) throw new InvalidDataException("invalid PE DOS header");
        int nt = checked((int)Read32(0x3C));
        if (Read32(nt) != 0x4550 || Read16(nt + 4) != 0x14C) throw new InvalidDataException("unexpected runtime machine type");
        count = Read16(nt + 6); optional = nt + 24;
        if (Read16(optional) != 0x10B || Read16(nt + 20) < 144) throw new InvalidDataException("unexpected PE optional header");
        sections = optional + Read16(nt + 20);
        if (sections + (long)count * 40 > data.Length) throw new InvalidDataException("truncated section table");
    }
    public ushort Read16(int p) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2));
    public uint Read32(int p) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4));
    public int Offset(int rva, int length = 1)
    {
        if (rva < 0 || length < 0) throw new InvalidDataException("negative RVA");
        if ((long)rva + length <= Read32(optional + 60)) return rva;
        for (int i = 0; i < count; i++)
        {
            int s = sections + i * 40; long start = Read32(s + 12), rawSize = Read32(s + 16);
            long displacement = rva - start;
            if (displacement < 0 || displacement + length > rawSize) continue;
            long file = Read32(s + 20) + displacement;
            if (file + length > data.Length) break;
            return checked((int)file);
        }
        throw new InvalidDataException($"unmapped RVA 0x{rva:x}");
    }
    public bool RelocationIntersects(int start, int end)
    {
        int dir = optional + 96 + 5 * 8;
        uint size = Read32(dir + 4); if (size == 0) return false;
        int cursor = Offset(checked((int)Read32(dir)), checked((int)size)), limit = checked(cursor + (int)size);
        while (cursor < limit)
        {
            if (cursor + 8 > limit) throw new InvalidDataException("truncated relocation block");
            uint page = Read32(cursor), block = Read32(cursor + 4);
            if (page == 0 && block == 0) break;
            if (block < 8 || block % 2 != 0 || cursor + (long)block > limit) throw new InvalidDataException("invalid relocation block");
            if (page < end && page + 0x1000L + 8 > start)
                for (int p = cursor + 8; p < cursor + block; p += 2)
                {
                    ushort entry = Read16(p); int kind = entry >> 12; long address = page + (entry & 0xFFF);
                    int width = kind == 3 ? 4 : 8;
                    if (kind != 0 && address < end && address + width > start) return true;
                }
            cursor += (int)block;
        }
        return false;
    }
    public uint Checksum(byte[] image)
    {
        ulong sum = 0;
        for (int i = 0; i < image.Length; i += 2)
        {
            if (i >= ChecksumOffset && i < ChecksumOffset + 4) continue;
            sum += (uint)(image[i] | (i + 1 < image.Length ? image[i + 1] << 8 : 0));
            sum = (sum & 0xFFFF) + (sum >> 16);
        }
        sum = (sum & 0xFFFF) + (sum >> 16);
        return checked((uint)((sum & 0xFFFF) + (uint)image.Length));
    }
}
internal static class NativeFeatures
{
    // Compare only immutable buffers. Never let worker threads write archives,
    // touch the backup directory or reorder the transaction below.
    internal static bool[] ChangedFiles(byte[][] before, byte[][] after, bool parallel)
    {
        if (before.Length != after.Length) throw new ArgumentException("Mismatched update lists");
        bool[] changed = new bool[before.Length];
        void Compare(int i) => changed[i] = !ReferenceEquals(before[i], after[i]) &&
            !before[i].AsSpan().SequenceEqual(after[i]);
        if (parallel && Environment.ProcessorCount >= 4 && before.Length > 1)
            Parallel.For(0, before.Length, new ParallelOptions { MaxDegreeOfParallelism = 3 }, Compare);
        else
            for (int i = 0; i < before.Length; i++) Compare(i);
        return changed;
    }

    private static byte[] Hex(string s) => Platform.FromHex(s.Replace(" ", ""));
    private static byte[] Relative(byte[] opcode, int address, int destination) => Wire.Join(opcode, BitConverter.GetBytes(destination - address - opcode.Length - 4));
    public static readonly Patch[] Vsync = [new(0x94141, Hex("0fb696cc000000"), Hex("31d29090909090")), new(0x97830, Hex("8a442404"), Hex("31c09090")), new(0x93EF0, Hex("8a81cc000000"), Hex("31c090909090"))];
    private const int MouseBranch = 0x829A19, MouseCave = 0x5C144, MouseContinue = 0x829A1F, MouseWait = 0x829BB4;
    private static byte[] MouseStub() => Wire.Join(Relative(Hex("0f82"), MouseCave, MouseContinue), Hex("f74108fbffffff"), Relative(Hex("0f84"), MouseCave + 13, MouseContinue), Relative(Hex("e9"), MouseCave + 19, MouseWait));
    public static readonly Patch[] Mouse = [new(MouseBranch, Relative(Hex("0f83"), MouseBranch, MouseWait), Wire.Join(Relative(Hex("e9"), MouseBranch, MouseCave), Hex("90"))), new(MouseCave, Enumerable.Repeat((byte)0xCC, MouseStub().Length).ToArray(), MouseStub())];
    public static byte[] PatchImage(byte[] before, Patch[] patches, bool enabled)
    {
        var pe = new PeImage(before); byte[] after = (byte[])before.Clone(); bool changed = false;
        foreach (var patch in patches)
        {
            if (patch.Old.Length != patch.New.Length) throw new InvalidDataException("patch allocation mismatch");
            int offset = pe.Offset(patch.Rva, patch.Old.Length); var current = before.AsSpan(offset, patch.Old.Length);
            if (!current.SequenceEqual(patch.Old) && !current.SequenceEqual(patch.New)) throw new InvalidDataException($"未知运行库改动，停止覆盖：RVA 0x{patch.Rva:x}");
            if (pe.RelocationIntersects(patch.Rva, patch.Rva + patch.Old.Length)) throw new InvalidDataException("feature intersects relocation");
            byte[] desired = enabled ? patch.New : patch.Old;
            if (!current.SequenceEqual(desired)) { desired.CopyTo(after, offset); changed = true; }
        }
        if (changed) BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(pe.ChecksumOffset), pe.Checksum(after));
        return after;
    }
    public static List<PatchPlan> Prepare(string root, Features features)
    {
        var plans = new List<PatchPlan>();
        foreach (var (name, patches, enabled) in new[] { ("BFO.RendDX9.dll", Vsync, features.DisableVsync), ("BFO.MainDLL.dll", Mouse, features.DisableMouseSmoothing) })
        {
            string path = Path.GetFullPath(Path.Combine(root, "runtime", name));
            for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("运行库必须位于单机版私有目录：" + path);
            byte[] before = File.ReadAllBytes(path); plans.Add(new(path, before, PatchImage(before, patches, enabled), patches, enabled));
        }
        return plans;
    }
    public static object Describe(List<PatchPlan> plans) => plans.Select(p => new { path = p.Path, before_sha256 = Atomic.Hash(p.Before), after_sha256 = Atomic.Hash(p.After), matches_saved_settings = p.Before.SequenceEqual(p.After), enabled = p.Enabled, patches = p.Patches.Select(x => new { rva = $"0x{x.Rva:x}", bytes = Platform.ToHex(p.Enabled ? x.New : x.Old).ToLowerInvariant() }) }).ToArray();
    public static void Apply(string root, Features features)
    {
        var plans = Prepare(root, features);
        var rendPlanIdx = plans.FindIndex(p => Path.GetFileName(p.Path).Equals("BFO.RendDX9.dll", StringComparison.OrdinalIgnoreCase));
        byte[] rendAfter = rendPlanIdx >= 0 ? SkinnedMeshAlphaTestPatch.Patch(plans[rendPlanIdx].After, true) : [];
        if (rendPlanIdx >= 0) plans[rendPlanIdx] = plans[rendPlanIdx] with { After = rendAfter };
        var mainPlanIdx = plans.FindIndex(p => Path.GetFileName(p.Path).Equals("BFO.MainDLL.dll", StringComparison.OrdinalIgnoreCase));
        byte[] mainAfter = mainPlanIdx >= 0 ? FullsetCostumePatch.Patch(plans[mainPlanIdx].After, true) : [];
        if (mainPlanIdx >= 0) mainAfter = StabilityPatch.Patch(mainAfter, true);
        if (mainPlanIdx >= 0) mainAfter = FemaleVoicePatch.PatchMainDll(mainAfter, true);
        if (mainPlanIdx >= 0) mainAfter = SquadAutoLeaderPatch.Patch(mainAfter, true);
        if (mainPlanIdx >= 0) plans[mainPlanIdx] = plans[mainPlanIdx] with { After = mainAfter };
        string clientPath = Path.Combine(root, "runtime", "BFOClient.exe");
        var clientMemory = LargeAddressAwarePatch.Prepare(clientPath);
        byte[] clientUiAfter = ClientUiCleanupPatch.Patch(clientMemory.After, true);
        var clientUi = new ClientUiCleanupPlan(clientMemory.Path, clientMemory.Before, clientUiAfter, ClientUiCleanupPatch.IsInstalled(clientMemory.Before), ClientUiCleanupPatch.IsInstalled(clientUiAfter));
        byte[] clientAfter = EorBoardPatch.Patch(clientUiAfter, true);
        var eorGuard = new EorBoardGuardPlan(clientMemory.Path, clientUiAfter, clientAfter, EorBoardPatch.IsInstalled(clientUiAfter), EorBoardPatch.IsInstalled(clientAfter));
        byte[] clientEquipAfter = FullsetEquipPatch.Patch(clientAfter, true);
        string shaderPath = Path.Combine(root, "runtime", "mods", "bfo", "shaders.vfs");
        byte[] shaderBefore = File.ReadAllBytes(shaderPath);
        byte[] shaderAfter = SkinnedMeshShaderPatch.Patch(shaderBefore, true);
        string costumesPath = Path.Combine(root, "runtime", "mods", "bfo", "objects", "costumes.vfs");
        byte[] costumesBefore = File.ReadAllBytes(costumesPath);
        byte[] costumesAfter = CostumeAlphaMaskPatch.Patch(costumesBefore);
        string vehiclesPath = Path.Combine(root, "runtime", "mods", "bfo", "objects", "vehicles.vfs");
        string commonPath = Path.Combine(root, "runtime", "mods", "bfo", "common.vfs");
        string soldiersPath = Path.Combine(root, "runtime", "mods", "bfo", "objects", "soldiers.vfs");
        string settingsPath = Path.Combine(root, "runtime", "mods", "bfo", "settings.vfs");
        string aiPath = Path.Combine(root, "runtime", "mods", "bfo", "ai.vfs");
        string bootPath = Path.Combine(root, "runtime", "mods", "bfo", "bootstrapper.vfs");
        string aiDllPath = Path.Combine(root, "runtime", "BFO.AIDLL.dll");
        string weaponsPath = Path.Combine(root, "runtime", "mods", "bfo", "objects", "weapons.vfs");
        byte[] commonBefore = File.ReadAllBytes(commonPath);
        byte[] commonAfter = FemaleVoicePatch.IsAssetsInstalled(commonBefore) ? commonBefore : FemaleVoicePatch.PatchCommonVfs(commonBefore, File.ReadAllBytes(soldiersPath));
        byte[] settingsBefore = File.ReadAllBytes(settingsPath);
        byte[] settingsAfter = BotPerfPatch.PatchSettingsVfs(settingsBefore, true);
        byte[] aiBefore = File.ReadAllBytes(aiPath);
        byte[] aiAfter = BotPerfPatch.PatchAiVfs(aiBefore, true);
        byte[] bootBefore = File.ReadAllBytes(bootPath);
        byte[] bootAfter = BotPerfPatch.PatchBootstrapperVfs(bootBefore, true);
        byte[] aiDllBefore = File.ReadAllBytes(aiDllPath);
        byte[] aiDllAfter = BotPerfPatch.PatchAiDll(aiDllBefore, true);
        var weaponsPre = BotPerfPatch.FastCheckWeapons(weaponsPath);
        var vehiclesPre = BotPerfPatch.FastCheckVehicles(vehiclesPath);
        var soldiersPre = BotPerfPatch.FastCheckSoldiers(soldiersPath);
        byte[]? weaponsBefore = null, weaponsAfter = null;
        if (!weaponsPre.Installed)
        {
            weaponsBefore = File.ReadAllBytes(weaponsPath);
            weaponsAfter = BotPerfPatch.PatchWeaponsVfs(weaponsBefore, true, out _);
        }
        byte[]? vehiclesBefore = null, vehiclesAfter = null;
        if (!vehiclesPre.Installed)
        {
            vehiclesBefore = File.ReadAllBytes(vehiclesPath);
            vehiclesAfter = BotPerfPatch.PatchVehiclesVfs(vehiclesBefore, true, out _);
        }
        byte[]? soldiersBefore = null, soldiersAfter = null;
        if (!soldiersPre.Installed)
        {
            soldiersBefore = File.ReadAllBytes(soldiersPath);
            soldiersAfter = BotPerfPatch.PatchSoldiersVfs(soldiersBefore, true, out _);
        }
        var updateList = plans.Select(p => (p.Path, p.Before, p.After))
            .Append((clientMemory.Path, clientMemory.Before, After: clientEquipAfter))
            .Append((Path: shaderPath, Before: shaderBefore, After: shaderAfter))
            .Append((Path: costumesPath, Before: costumesBefore, After: costumesAfter))
            .Append((Path: commonPath, Before: commonBefore, After: commonAfter))
            .Append((Path: settingsPath, Before: settingsBefore, After: settingsAfter))
            .Append((Path: aiPath, Before: aiBefore, After: aiAfter))
            .Append((Path: bootPath, Before: bootBefore, After: bootAfter))
            .Append((Path: aiDllPath, Before: aiDllBefore, After: aiDllAfter)).ToList();
        if (weaponsBefore != null && weaponsAfter != null)
            updateList.Add((Path: weaponsPath, Before: weaponsBefore, After: weaponsAfter));
        if (vehiclesBefore != null && vehiclesAfter != null)
            updateList.Add((Path: vehiclesPath, Before: vehiclesBefore, After: vehiclesAfter));
        if (soldiersBefore != null && soldiersAfter != null)
            updateList.Add((Path: soldiersPath, Before: soldiersBefore, After: soldiersAfter));
        var updates = updateList.ToArray();
        var applied = new List<(string Path, byte[] Before)>();
        try
        {
            bool[] changed = ChangedFiles(updates.Select(u => u.Before).ToArray(),
                updates.Select(u => u.After).ToArray(), features.EnablePerformanceMode);
            bool shaderChanged = false;
            for (int i = 0; i < updates.Length; i++)
            {
                if (!changed[i]) continue;
                var update = updates[i];
                if (update.Path == shaderPath) shaderChanged = true;
                string backup = Path.Combine(root, "evidence", "launcher-feature-backups", Path.GetFileName(update.Path) + "." + Atomic.Hash(update.Before) + ".bak");
                if (!File.Exists(backup)) Atomic.Write(backup, update.Before);
                else if (!File.ReadAllBytes(backup).SequenceEqual(update.Before)) throw new IOException("运行库备份校验失败。");
                Atomic.Write(update.Path, update.After); applied.Add((update.Path, update.Before));
            }
            if (TankHudPatch.CheckState(vehiclesPath).AnyInstalled) TankHudPatch.Install(root, false);
            int clearedShaderCache = SkinnedMeshShaderPatch.ClearStaleShaderCache(root, shaderPath, force: shaderChanged);
            object? smAlphaTestDesc = rendPlanIdx >= 0 ? SkinnedMeshAlphaTestPatch.Describe(rendAfter) : null;
            object? fullsetDesc = mainPlanIdx >= 0 ? FullsetCostumePatch.Describe(mainAfter) : null;
            object? stabilityDesc = mainPlanIdx >= 0 ? StabilityPatch.Describe(mainAfter) : null;
            object? femVoiceDesc = mainPlanIdx >= 0 ? FemaleVoicePatch.Describe(mainAfter, commonAfter) : null;
            object? squadLeaderDesc = mainPlanIdx >= 0 ? SquadAutoLeaderPatch.Describe(mainAfter) : null;
            object botPerfDesc = BotPerfPatch.Describe(settingsAfter, aiAfter, aiDllAfter, BotPerfPatch.FastCheckWeapons(weaponsPath), BotPerfPatch.FastCheckSoldiers(soldiersPath), bootAfter, BotPerfPatch.FastCheckVehicles(vehiclesPath));
            Atomic.Json(Path.Combine(root, "evidence", "launcher-features-applied.json"), new { settings = features, runtime_verified = false, implementation = "C#", files = Describe(plans), sm_alpha_test_fix = smAlphaTestDesc, fullset_costume_fix = fullsetDesc, fullset_equip_fix = FullsetEquipPatch.Describe(clientEquipAfter), skinned_mesh_shader_fix = SkinnedMeshShaderPatch.Describe(shaderAfter), cleared_shader_cache = clearedShaderCache, costume_alpha_mask_fix = CostumeAlphaMaskPatch.Describe(costumesAfter), tank_hud_fix = TankHudPatch.DescribeFile(vehiclesPath), stability_fix = stabilityDesc, female_voice_fix = femVoiceDesc, squad_auto_leader_fix = squadLeaderDesc, bot_perf_fix = botPerfDesc, client_memory = LargeAddressAwarePatch.Describe(clientMemory), client_ui_cleanup = ClientUiCleanupPatch.Describe(clientUi), eor_board_guard = EorBoardPatch.Describe(eorGuard) });
        }
        catch (Exception error)
        {
            var failed = new List<string>();
            foreach (var update in applied.AsEnumerable().Reverse())
                try { Atomic.Write(update.Path, update.Before); } catch (Exception rollback) { failed.Add(rollback.Message); }
            throw new IOException("无法更新运行库，请确认游戏已退出：" + error.Message + (failed.Count == 0 ? "；本次写入已回退。" : "；回退失败：" + string.Join("；", failed)), error);
        }
    }
}
