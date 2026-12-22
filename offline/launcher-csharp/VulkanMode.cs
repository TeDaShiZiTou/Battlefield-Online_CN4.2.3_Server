using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BfoOffline;

internal sealed record VulkanState
{
    [JsonPropertyName("staged_sha256")] public string? StagedSha256 { get; init; }
    [JsonPropertyName("generated_conf")] public bool GeneratedConf { get; init; }
}

internal static class VulkanMode
{
    private const string DefaultConfigText =
        "d3d9.deferSurfaceCreation = True\n" +
        "d3d9.maxFrameLatency = 1\n";

    internal static string DxvkDir(string root) => Path.Combine(root, "runtime", "dxvk");
    internal static string SourceDll(string root) => Path.Combine(DxvkDir(root), "d3d9.dll");
    internal static string UserConfig(string root) => Path.Combine(DxvkDir(root), "dxvk.conf");
    internal static string RuntimeDll(string root) => Path.Combine(root, "runtime", "d3d9.dll");
    internal static string CacheDir(string root) => Path.Combine(root, "runtime", "caches", "dxvk");
    internal static string LogDir(string root) => Path.Combine(root, "evidence", "dxvk");
    internal static string GeneratedConfig(string root) => Path.Combine(CacheDir(root), "dxvk.conf");
    internal static string StatePath(string root) => Path.Combine(root, "evidence", "launcher-vulkan-state.json");

    internal static string SystemVulkanLoader()
    {
        string sysDir = Environment.GetFolderPath(
            Environment.Is64BitOperatingSystem ? Environment.SpecialFolder.SystemX86 : Environment.SpecialFolder.System);
        return Path.Combine(sysDir, "vulkan-1.dll");
    }

    private static void RejectReparse(string path)
    {
        string full = Path.GetFullPath(path);
        for (FileSystemInfo? item = new FileInfo(full); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("DXVK 路径不得包含符号链接或目录联接：" + full);
    }

    private static string FileHash(string path) => Atomic.Hash(File.ReadAllBytes(path));

    private static VulkanState LoadState(string root)
    {
        string path = StatePath(root);
        if (!File.Exists(path)) return new();
        return JsonSerializer.Deserialize<VulkanState>(File.ReadAllText(path)) ?? new();
    }

    private static void SaveState(string root, VulkanState state) => Atomic.Json(StatePath(root), state);

    internal static string ActiveConfigPath(string root)
    {
        string user = UserConfig(root);
        return File.Exists(user) ? Path.GetFullPath(user) : Path.GetFullPath(GeneratedConfig(root));
    }

    private static bool ExportsFunction(byte[] data, string name)
    {
        var pe = new PeImage(data);
        int nt = checked((int)pe.Read32(0x3C));
        int opt = nt + 24;
        uint expRva = pe.Read32(opt + 96);
        uint expSize = pe.Read32(opt + 96 + 4);
        if (expRva == 0 || expSize < 40) return false;
        int expOff = pe.Offset(checked((int)expRva), 40);
        uint numNames = pe.Read32(expOff + 24);
        uint namesRva = pe.Read32(expOff + 32);
        if (numNames == 0 || numNames > 4096 || namesRva == 0) return false;
        int namesOff = pe.Offset(checked((int)namesRva), checked((int)(numNames * 4)));
        byte[] target = Encoding.ASCII.GetBytes(name);
        for (int i = 0; i < numNames; i++)
        {
            uint entryRva = pe.Read32(namesOff + i * 4);
            int entryOff = pe.Offset(checked((int)entryRva), target.Length + 1);
            if (data.AsSpan(entryOff, target.Length).SequenceEqual(target) && data[entryOff + target.Length] == 0)
                return true;
        }
        return false;
    }

    private static bool ContainsAsciiIgnoreCase(byte[] data, string needle)
    {
        byte[] pat = Encoding.ASCII.GetBytes(needle);
        for (int i = 0; i <= data.Length - pat.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < pat.Length; j++)
            {
                byte a = data[i + j], b = pat[j];
                if (a >= 'A' && a <= 'Z') a = (byte)(a + 32);
                if (b >= 'A' && b <= 'Z') b = (byte)(b + 32);
                if (a != b) { ok = false; break; }
            }
            if (ok) return true;
        }
        return false;
    }

    internal static void Validate(string root, bool enabled, Func<string>? vulkanLoaderProbe = null, bool requireDxvkSignature = true)
    {
        if (!enabled) return;
        string loader = (vulkanLoaderProbe ?? SystemVulkanLoader)();
        if (!File.Exists(loader))
            throw new FileNotFoundException(
                "未检测到 32 位 Vulkan 运行库（vulkan-1.dll），请更新显卡驱动后再启用 Vulkan (DXVK)。", loader);

        string source = SourceDll(root);
        if (!File.Exists(source))
            throw new FileNotFoundException(
                "启用 Vulkan (DXVK) 需要官方 32 位 DXVK 的 d3d9.dll。请从 doitsujin/dxvk 发布包提取 x32\\d3d9.dll 并放到：" + source,
                source);

        RejectReparse(source);
        RejectReparse(RuntimeDll(root));
        try
        {
            LaunchPreflight.ValidateNativeImage(source);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException(
                "DXVK 文件损坏或不是 32 位（x86）版本，请确认放入的是发布包中的 x32\\d3d9.dll：" + source, ex);
        }
        byte[] dllBytes = File.ReadAllBytes(source);
        if (!ExportsFunction(dllBytes, "Direct3DCreate9"))
            throw new InvalidDataException(
                "dxvk\\d3d9.dll 未导出 Direct3DCreate9，可能放错了文件（例如 d3d11.dll 或 dxgi.dll）：" + source);
        if (requireDxvkSignature && !ContainsAsciiIgnoreCase(dllBytes, "DXVK"))
            throw new InvalidDataException(
                "dxvk\\d3d9.dll 不含 DXVK 标识，可能误放了系统原版 d3d9.dll。请确认放入的是官方 doitsujin/dxvk 的 x32\\d3d9.dll：" + source);
    }

    internal static void Apply(string root, bool enabled, Func<string>? vulkanLoaderProbe = null)
    {
        string target = RuntimeDll(root);
        var state = LoadState(root);

        if (!enabled)
        {
            if (File.Exists(target))
            {
                RejectReparse(target);
                string currentHash = FileHash(target);
                if (!string.IsNullOrEmpty(state.StagedSha256)
                    && string.Equals(currentHash, state.StagedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(target);
                    SaveState(root, state with { StagedSha256 = null });
                }
            }
            else if (state.StagedSha256 != null)
            {
                SaveState(root, state with { StagedSha256 = null });
            }
            return;
        }

        Validate(root, true, vulkanLoaderProbe);
        string source = SourceDll(root);
        string sourceHash = FileHash(source);

        if (File.Exists(target))
        {
            string currentHash = FileHash(target);
            bool matchesSource = string.Equals(currentHash, sourceHash, StringComparison.OrdinalIgnoreCase);
            bool matchesOwned = !string.IsNullOrEmpty(state.StagedSha256)
                && string.Equals(currentHash, state.StagedSha256, StringComparison.OrdinalIgnoreCase);
            if (!matchesSource && !matchesOwned)
                throw new IOException(
                    "检测到 runtime\\d3d9.dll 并非启动器托管的 DXVK 文件，已拒绝覆盖。请先移走或备份现有 d3d9.dll 后再启用 Vulkan。");
            if (!matchesSource) Atomic.Write(target, File.ReadAllBytes(source));
        }
        else
        {
            Atomic.Write(target, File.ReadAllBytes(source));
        }

        string cacheDir = CacheDir(root);
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(LogDir(root));
        bool generatedConf = state.GeneratedConf;
        if (!File.Exists(UserConfig(root)))
        {
            string generated = GeneratedConfig(root);
            if (!File.Exists(generated) || state.GeneratedConf)
            {
                byte[] expected = Encoding.ASCII.GetBytes(DefaultConfigText);
                if (!File.Exists(generated) || !File.ReadAllBytes(generated).SequenceEqual(expected))
                    Atomic.Write(generated, expected);
                generatedConf = true;
            }
        }
        SaveState(root, new VulkanState { StagedSha256 = sourceHash, GeneratedConf = generatedConf });
    }

    internal static void ConfigureEnvironment(ProcessStartInfo start, string root, bool enabled)
    {
        if (enabled)
        {
            string logDir = Path.GetFullPath(LogDir(root));
            Directory.CreateDirectory(logDir);
            start.EnvironmentVariables["DXVK_CONFIG_FILE"] = ActiveConfigPath(root);
            start.EnvironmentVariables["DXVK_STATE_CACHE_PATH"] = Path.GetFullPath(CacheDir(root));
            start.EnvironmentVariables["DXVK_LOG_PATH"] = logDir;
            start.EnvironmentVariables["DXVK_LOG_LEVEL"] = "info";
        }
        else
        {
            start.EnvironmentVariables.Remove("DXVK_CONFIG_FILE");
            start.EnvironmentVariables.Remove("DXVK_STATE_CACHE_PATH");
            start.EnvironmentVariables.Remove("DXVK_LOG_PATH");
            start.EnvironmentVariables.Remove("DXVK_LOG_LEVEL");
        }
    }

    internal static object Describe(string root, bool enabled)
    {
        string loader = SystemVulkanLoader();
        string source = SourceDll(root);
        string target = RuntimeDll(root);
        var state = LoadState(root);
        bool staged = File.Exists(target) && !string.IsNullOrEmpty(state.StagedSha256)
            && string.Equals(FileHash(target), state.StagedSha256, StringComparison.OrdinalIgnoreCase);
        return new
        {
            enabled,
            vulkan_loader_present = File.Exists(loader),
            vulkan_loader_path = loader,
            dxvk_dll_present = File.Exists(source),
            dxvk_dll_path = source,
            runtime_dll_present = File.Exists(target),
            runtime_dll_staged_by_launcher = staged,
            config_path = ActiveConfigPath(root),
            state_cache_path = Path.GetFullPath(CacheDir(root)),
            log_path = Path.GetFullPath(LogDir(root)),
            client_log_exists = File.Exists(Path.Combine(LogDir(root), "BFOClient_d3d9.log")),
        };
    }
}

internal static class VulkanModeTests
{
    private static byte[] BuildMinimalPe(ushort machine, ushort optMagic, string? exportName = null, string? marker = null)
    {
        byte[] data = new byte[0x600];
        data[0] = 0x4D; data[1] = 0x5A; // MZ
        BitConverter.GetBytes((uint)0x80).CopyTo(data, 60);
        BitConverter.GetBytes((uint)0x4550).CopyTo(data, 0x80); // PE\0\0
        BitConverter.GetBytes(machine).CopyTo(data, 0x84);
        BitConverter.GetBytes((ushort)1).CopyTo(data, 0x86); // sections
        BitConverter.GetBytes((ushort)0xE0).CopyTo(data, 0x94); // optional header size
        BitConverter.GetBytes(optMagic).CopyTo(data, 0x98);
        // One section at 0x98 + 0xE0 = 0x178: VA 0x1000, rawSize 0x400, rawPtr 0x200
        BitConverter.GetBytes((uint)0x400).CopyTo(data, 0x180); // VirtualSize
        BitConverter.GetBytes((uint)0x1000).CopyTo(data, 0x184); // VirtualAddress
        BitConverter.GetBytes((uint)0x400).CopyTo(data, 0x188); // SizeOfRawData
        BitConverter.GetBytes((uint)0x200).CopyTo(data, 0x18C); // PointerToRawData
        if (exportName != null && optMagic == 0x10B)
        {
            // Export directory at RVA 0x1000 (file 0x200), size 0x100
            BitConverter.GetBytes((uint)0x1000).CopyTo(data, 0x98 + 96);
            BitConverter.GetBytes((uint)0x100).CopyTo(data, 0x98 + 100);
            BitConverter.GetBytes((uint)1).CopyTo(data, 0x200 + 24); // NumberOfNames
            BitConverter.GetBytes((uint)0x1040).CopyTo(data, 0x200 + 32); // AddressOfNames
            BitConverter.GetBytes((uint)0x1050).CopyTo(data, 0x240); // Name RVA
            byte[] nameBytes = Encoding.ASCII.GetBytes(exportName);
            nameBytes.CopyTo(data, 0x250);
        }
        if (marker != null)
        {
            Encoding.ASCII.GetBytes(marker).CopyTo(data, 0x300);
        }
        return data;
    }

    internal static object Run()
    {
        var passed = new List<string>();
        void Require(bool ok, string label) { if (!ok) throw new InvalidDataException("TEST FAILED: " + label); passed.Add(label); }

        string temp = Path.Combine(Path.GetTempPath(), "bfo-vulkan-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(temp, "runtime"));
        Directory.CreateDirectory(Path.Combine(temp, "evidence"));
        string fakeLoader = Path.Combine(temp, "vulkan-1.dll");
        File.WriteAllBytes(fakeLoader, [1, 2, 3]);
        string missingLoader = Path.Combine(temp, "missing-vulkan-1.dll");

        try
        {
            VulkanMode.Validate(temp, false, () => missingLoader);
            VulkanMode.Apply(temp, false, () => missingLoader);
            Require(!File.Exists(VulkanMode.RuntimeDll(temp)), "disabled mode succeeds without DXVK or loader");

            bool missingLoaderThrown = false;
            try { VulkanMode.Validate(temp, true, () => missingLoader); } catch (FileNotFoundException) { missingLoaderThrown = true; }
            Require(missingLoaderThrown, "missing vulkan-1.dll fails cleanly");

            bool missingDllThrown = false;
            try { VulkanMode.Validate(temp, true, () => fakeLoader); } catch (FileNotFoundException) { missingDllThrown = true; }
            Require(missingDllThrown, "missing dxvk d3d9.dll fails cleanly");

            Directory.CreateDirectory(VulkanMode.DxvkDir(temp));
            File.WriteAllBytes(VulkanMode.SourceDll(temp), BuildMinimalPe(0x8664, 0x20B));
            bool wrongArchThrown = false;
            try { VulkanMode.Validate(temp, true, () => fakeLoader); } catch (InvalidDataException) { wrongArchThrown = true; }
            Require(wrongArchThrown, "x64 d3d9.dll rejected");

            byte[] nonD3d9 = BuildMinimalPe(0x14C, 0x10B, "D3D11CreateDevice", "DXVK");
            File.WriteAllBytes(VulkanMode.SourceDll(temp), nonD3d9);
            bool wrongExportThrown = false;
            try { VulkanMode.Validate(temp, true, () => fakeLoader); } catch (InvalidDataException) { wrongExportThrown = true; }
            Require(wrongExportThrown, "non-d3d9 DLL without Direct3DCreate9 rejected");

            byte[] stockD3d9 = BuildMinimalPe(0x14C, 0x10B, "Direct3DCreate9", null);
            File.WriteAllBytes(VulkanMode.SourceDll(temp), stockD3d9);
            bool nonDxvkThrown = false;
            try { VulkanMode.Validate(temp, true, () => fakeLoader); } catch (InvalidDataException) { nonDxvkThrown = true; }
            Require(nonDxvkThrown, "non-DXVK d3d9.dll rejected");

            byte[] validX86 = BuildMinimalPe(0x14C, 0x10B, "Direct3DCreate9", "DXVK_HUD");
            File.WriteAllBytes(VulkanMode.SourceDll(temp), validX86);
            VulkanMode.Apply(temp, true, () => fakeLoader);
            Require(File.ReadAllBytes(VulkanMode.RuntimeDll(temp)).SequenceEqual(validX86), "valid x86 DXVK d3d9.dll staged");
            Require(File.Exists(VulkanMode.GeneratedConfig(temp)), "default dxvk.conf generated");
            string genConf = File.ReadAllText(VulkanMode.GeneratedConfig(temp));
            Require(genConf.Contains("d3d9.deferSurfaceCreation = True") && genConf.Contains("d3d9.maxFrameLatency = 1"), "default dxvk.conf keys");

            var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false };
            VulkanMode.ConfigureEnvironment(psi, temp, true);
            Require(psi.EnvironmentVariables["DXVK_CONFIG_FILE"] == Path.GetFullPath(VulkanMode.GeneratedConfig(temp)), "DXVK_CONFIG_FILE set");
            Require(psi.EnvironmentVariables["DXVK_STATE_CACHE_PATH"] == Path.GetFullPath(VulkanMode.CacheDir(temp)), "DXVK_STATE_CACHE_PATH set");
            Require(psi.EnvironmentVariables["DXVK_LOG_PATH"] == Path.GetFullPath(VulkanMode.LogDir(temp)), "DXVK_LOG_PATH set");
            Require(psi.EnvironmentVariables["DXVK_LOG_LEVEL"] == "info", "DXVK_LOG_LEVEL set");

            File.WriteAllText(VulkanMode.UserConfig(temp), "dxvk.numCompilerThreads = 2\n");
            VulkanMode.ConfigureEnvironment(psi, temp, true);
            Require(psi.EnvironmentVariables["DXVK_CONFIG_FILE"] == Path.GetFullPath(VulkanMode.UserConfig(temp)), "user dxvk.conf takes precedence");
            Require(File.ReadAllText(VulkanMode.UserConfig(temp)) == "dxvk.numCompilerThreads = 2\n", "user dxvk.conf untouched");

            VulkanMode.ConfigureEnvironment(psi, temp, false);
            Require(!psi.EnvironmentVariables.ContainsKey("DXVK_CONFIG_FILE") && !psi.EnvironmentVariables.ContainsKey("DXVK_STATE_CACHE_PATH") && !psi.EnvironmentVariables.ContainsKey("DXVK_LOG_PATH") && !psi.EnvironmentVariables.ContainsKey("DXVK_LOG_LEVEL"), "env cleaned when disabled");

            VulkanMode.Apply(temp, false, () => fakeLoader);
            Require(!File.Exists(VulkanMode.RuntimeDll(temp)), "disable removes launcher-staged d3d9.dll");

            byte[] foreign = [9, 8, 7, 6];
            File.WriteAllBytes(VulkanMode.RuntimeDll(temp), foreign);
            bool refusedOverwrite = false;
            try { VulkanMode.Apply(temp, true, () => fakeLoader); } catch (IOException) { refusedOverwrite = true; }
            Require(refusedOverwrite && File.ReadAllBytes(VulkanMode.RuntimeDll(temp)).SequenceEqual(foreign), "unknown runtime d3d9.dll protected on enable");
            VulkanMode.Apply(temp, false, () => fakeLoader);
            Require(File.ReadAllBytes(VulkanMode.RuntimeDll(temp)).SequenceEqual(foreign), "unknown runtime d3d9.dll protected on disable");
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
        return new { success = true, tests = passed };
    }
}
