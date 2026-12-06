using Microsoft.Win32;

namespace BfoOffline;

/// <summary>
/// Fail early with a useful, local diagnostic instead of allowing a missing
/// framework/native dependency to surface as a lobby or map-load failure.
/// This checks prerequisites only; it does not modify the game or user state.
/// </summary>
internal static class LaunchPreflight
{
    private const int Net48Release = 528040;

    // Read headers only: never LoadLibrary a client module just to inspect it.
    // A wrong-architecture or partially extracted DLL must fail before launch.
    internal static void ValidateNativeImage(string path)
    {
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        void Invalid() => throw new InvalidDataException("运行文件损坏或不是 x86 版本，请重新解压完整包：" + path);
        if (file.Length < 64 || reader.ReadUInt16() != 0x5A4D) Invalid();
        file.Position = 60;
        uint pe = reader.ReadUInt32();
        if (pe < 64 || (long)pe + 24 > file.Length) Invalid();
        file.Position = pe;
        if (reader.ReadUInt32() != 0x4550 || reader.ReadUInt16() != 0x14C) Invalid();
        ushort sections = reader.ReadUInt16();
        file.Position = pe + 20;
        ushort optionalSize = reader.ReadUInt16();
        long sectionTable = (long)pe + 24 + optionalSize;
        if (sections == 0 || sections > 96 || optionalSize < 96 || sectionTable + sections * 40 > file.Length) Invalid();
        file.Position = pe + 24;
        if (reader.ReadUInt16() != 0x10B) Invalid();
        for (int i = 0; i < sections; i++)
        {
            file.Position = sectionTable + i * 40 + 16;
            uint size = reader.ReadUInt32(), offset = reader.ReadUInt32();
            if (size != 0 && (offset < sectionTable + sections * 40 || (long)offset + size > file.Length)) Invalid();
        }
    }

    internal static void ValidateBytecode(string path)
    {
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        if (file.Length < 13 || reader.ReadUInt32() != 0x0A0DF23B)
            throw new InvalidDataException("缺少或损坏的 Python 2.3 脚本缓存，请重新解压完整包：" + path);
        reader.ReadUInt32(); // Source timestamp, not extraction timestamp.
        long size = ((long)reader.ReadByte() << 24) | ((long)reader.ReadByte() << 16)
            | ((long)reader.ReadByte() << 8) | reader.ReadByte();
        if (size != file.Length - 12)
            throw new InvalidDataException("脚本缓存未完整解压，请重新解压完整包：" + path);
    }

    internal static string? Check(bool is64BitOperatingSystem, int netFrameworkRelease,
        bool hasLocalSqlite, IEnumerable<string> requiredFiles)
    {
        if (netFrameworkRelease < Net48Release)
            return "需要安装 .NET Framework 4.8。Windows 7 需先安装 SP1 和系统更新；请使用随包安装程序后重试。";
        if (!hasLocalSqlite)
            return "缺少随包的本地 SQLite 文件 e_sqlite3.dll。请重新解压完整游戏包，不要单独移动启动器。";
        string? missing = requiredFiles.FirstOrDefault(path => !File.Exists(path));
        return missing == null ? null : "运行文件缺失：" + missing;
    }

    internal static void Validate(string root)
    {
        int release = 0;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full");
            release = Convert.ToInt32(key?.GetValue("Release", 0) ?? 0,
                System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        string runtime = Path.Combine(root, "runtime");
        string data = Path.Combine(root, "Data");
        var nativeNames = new[]
        {
            "BFOClient.exe", "BFO.MainDLL.dll", "BFO.EmbeddedPython.dll",
            "BFO.AIDLL.dll", "BFO.RendDX9.dll", "BFO.Memory.dll", "BFO.SoundEngine.dll",
            "BFO.TextureAtlasBuilder.dll", "BF2OpenAL.dll", "d3dx9_29.dll",
            "BaseCat.Network.dll", "BaseCat.System.dll", "LogCat.Base.dll", "LogCat.Basic.dll",
            "LogCat.BFO.dll", "LogCat.Core.dll", "msvcr71.dll", "msvcp71.dll",
            "msvcr90.dll", "msvcp90.dll", "msvcm90.dll", "atl90.dll",
        };
        var required = nativeNames.Select(name => Path.Combine(runtime, name)).Concat(new[]
        {
            Path.Combine(runtime, "pylib-2.3.4.zip"),
            Path.Combine(runtime, "Microsoft.VC90.CRT.manifest"),
            Path.Combine(data, "ui.vfs"),
            Path.Combine(data, "script.vfs"),
            Path.Combine(data, "sound.vfs"),
            Path.Combine(runtime, "python", "bf2", "__init__.pyc"),
            Path.Combine(runtime, "python", "bf2", "offline_bots.pyc"),
            Path.Combine(runtime, "python", "bf2", "offline_spawn_links.pyc"),
        }).ToArray();
        string launcherSqlite = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "e_sqlite3.dll");
        string? error = Check(Environment.Is64BitOperatingSystem, release,
            File.Exists(launcherSqlite), required);
        if (error != null) throw new InvalidOperationException(error);
        ValidateNativeImage(launcherSqlite);
        foreach (string name in nativeNames) ValidateNativeImage(Path.Combine(runtime, name));
        // Do not compare extraction mtimes: ZIP/FAT can round timestamps. The
        // packaging gate separately recompiles and compares the actual bytes.
        string python = Path.Combine(runtime, "python");
        foreach (string source in Directory.EnumerateFiles(python, "*.py", SearchOption.AllDirectories))
            if (!File.Exists(source + "c")) throw new FileNotFoundException("缺少脚本缓存，请重新解压完整包。", source + "c");
        foreach (string cache in Directory.EnumerateFiles(python, "*.pyc", SearchOption.AllDirectories))
            ValidateBytecode(cache);
    }
}
