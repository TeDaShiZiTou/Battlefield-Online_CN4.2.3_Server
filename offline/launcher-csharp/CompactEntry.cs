// Windows inbox .NET Framework entrypoint. Build separately with Framework csc;
// this file is excluded from the .NET 10 engine project.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("GameLauncher")]
[assembly: AssemblyProduct("Battlefield Online Offline Launcher")]
[assembly: AssemblyCopyright("特大狮子头制作 免费使用 禁止倒卖")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

internal static class CompactEntry
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool headless = Array.Exists(args, a => a == "--check" || a == "--self-test" ||
            a == "--verify-fixtures" || a == "--ui-test" || a == "--entry-self-test");
        try
        {
            if (Array.IndexOf(args, "--entry-self-test") >= 0) return Test(args);
            string engine = FindEngine();
            string directory = Path.GetDirectoryName(engine);
            foreach (string required in new[] { "GameLauncher.dll", "GameLauncher.runtimeconfig.json", "hostfxr.dll", "coreclr.dll" })
                if (!File.Exists(Path.Combine(directory, required)))
                    throw new FileNotFoundException("启动器运行文件不完整，请保留 LauncherRuntime 整个目录。", required);
            var info = new ProcessStartInfo(engine) {
                Arguments = JoinArguments(args), WorkingDirectory = directory,
                UseShellExecute = false, CreateNoWindow = true
            };
            using (var child = Process.Start(info))
            {
                if (child == null) throw new IOException("无法启动本地启动器界面。");
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        catch (Exception error)
        {
            if (headless) Console.Error.WriteLine(error.Message);
            else MessageBox.Show(error.Message, "GameLauncher", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
    }

    private static string FindEngine()
    {
        for (var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "LauncherRuntime", "GameLauncher.exe");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("未找到同级 LauncherRuntime，请保留完整游戏目录。无需安装 Python 或额外 .NET。");
    }

    private static string Quote(string argument)
    {
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in argument)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') result.Append('\\', slashes * 2 + 1);
            else result.Append('\\', slashes);
            slashes = 0; result.Append(c);
        }
        result.Append('\\', slashes * 2); result.Append('"');
        return result.ToString();
    }

    private static string JoinArguments(string[] args)
    {
        var quoted = Array.ConvertAll(args, Quote);
        return string.Join(" ", quoted);
    }

    private static int Test(string[] args)
    {
        string[] values = { "", "--report", @"F:\Battlefield Online\offline\evidence\中文 空格.json",
            "quoted \"value\"", @"trailing path\", @"\\server\share\", "a\\\"b", "普通参数" };
        int count;
        IntPtr memory = CommandLineToArgvW("entry.exe " + JoinArguments(values), out count);
        if (memory == IntPtr.Zero) throw new IOException("参数引用测试失败。");
        try
        {
            if (count != values.Length + 1) throw new IOException("参数数量不一致。");
            for (int i = 0; i < values.Length; i++)
                if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(memory, (i + 1) * IntPtr.Size)) != values[i])
                    throw new IOException("参数内容不一致：" + i);
        }
        finally { LocalFree(memory); }
        string json = "{\"success\":true,\"argument_roundtrips\":" + values.Length +
            ",\"implementation\":\"C# .NET Framework entry + local self-contained engine\",\"game_started\":false,\"service_started\":false}";
        int report = Array.IndexOf(args, "--report");
        if (report >= 0 && report + 1 < args.Length) File.WriteAllText(args[report + 1], json, new UTF8Encoding(false));
        return 0;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
