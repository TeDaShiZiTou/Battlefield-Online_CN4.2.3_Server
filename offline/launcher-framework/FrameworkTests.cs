using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace BfoOffline;

internal static class FrameworkTests
{
    [DllImport("shell32.dll", SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr value);
    public static object Run(string root)
    {
        var tests = new List<string>();
        void Require(bool condition, string text)
        {
            if (!condition) throw new InvalidDataException("TEST FAILED: " + text);
            tests.Add(text);
        }
        string target = typeof(FrameworkEntry).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName;
        Require(target == ".NETFramework,Version=v4.8", "compiled against .NET Framework 4.8, not .NET 10");
        Require(typeof(object).Assembly.GetName().Name == "mscorlib", "Windows inbox CLR4/Framework base library");
        var parsed = JsonSerializer.Deserialize<Features>("{\"version\":1,\"disable_vsync\":true,\"disable_mouse_smoothing\":false}")!;
        Require(parsed.DisableVsync && !parsed.DisableMouseSmoothing, "embedded JSON dependency works");
        var inv = new Inventory(root);
        Require(inv.Catalogue.Count == 625 && inv.Packages.Count == 25, "Framework deflate reader preserves all 625 items and 25 packages");
        string[] arguments = ["", "plain", "space path", "狮子头", "quote\"inside", "trailing\\", "space trailing\\", "\\\"both"];
        IntPtr argv = CommandLineToArgvW("test.exe " + string.Join(" ", arguments.Select(Platform.QuoteArgument)), out int count);
        if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            Require(count == arguments.Length + 1 && Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))).SequenceEqual(arguments), "eight Windows argv cases preserve quotes, Unicode and trailing slashes");
        }
        finally { LocalFree(argv); }
        string videoRoot = Path.Combine(Path.GetTempPath(), "bfo-framework-video-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(videoRoot, "config"));
        File.WriteAllText(Path.Combine(videoRoot, "config", "video-extra.ini"), "[Display]\r\nFrameLimit=165\r\n");
        var gameStart = new ProcessStartInfo();
        Platform.SetArguments(gameStart, GameLaunch.Arguments(videoRoot));
        const string expectedGameCommand = "--bedllname BFO.MainDLL.dll --countrycode cn --usepack 1 --ip 127.0.0.1:4500 --lang zh_cn --beoption \"+setLanguage Chinese_Simplified +game.lockFps 165\"";
        Require(gameStart.Arguments == expectedGameCommand, "legacy game parser receives quoted multiword engine value without display overrides");
        Require(Platform.QuoteArgument("--bedllname") == "--bedllname" && Platform.QuoteArgument("BFO.MainDLL.dll") == "BFO.MainDLL.dll", "engine option and DLL name must not be quoted");
        Require(Platform.UnicodeScalars("狮子\U0001F981头").Count() == 4 && string.Concat(Platform.UnicodeScalars("狮子\U0001F981头").Take(3)) == "狮子\U0001F981", "Unicode character count and nickname truncation do not split surrogates");
        using (var bytes = new MemoryStream([1, 2, 3, 4]))
        {
            var result = new byte[5]; Platform.ReadExactly(bytes, result, 1, 4, CancellationToken.None).GetAwaiter().GetResult();
            Require(result.SequenceEqual(new byte[] { 0, 1, 2, 3, 4 }), "Framework exact stream reads preserve frame offsets");
            bool rejected = false;
            try { Platform.ReadExactly(bytes, result, 0, 1, CancellationToken.None).GetAwaiter().GetResult(); } catch (EndOfStreamException) { rejected = true; }
            Require(rejected, "truncated stream rejected without opening listener");
        }
        var embedded = new List<object>();
        foreach (string resource in typeof(FrameworkEntry).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("Dependency.", StringComparison.Ordinal)))
        {
            string name = resource.Substring("Dependency.".Length); name = name.Substring(0, name.Length - 4);
            var assembly = Assembly.Load(name);
            // .NET 4.8 supplies the ValueTuple forwarding facade itself.
            bool inboxFacade = name == "System.ValueTuple" && (assembly.Location.StartsWith(RuntimeEnvironment.GetRuntimeDirectory(), StringComparison.OrdinalIgnoreCase)
                || (assembly.GlobalAssemblyCache && assembly.Location.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.Net", "assembly"), StringComparison.OrdinalIgnoreCase)));
            Require(assembly.Location == "" || inboxFacade, "dependency is embedded or a Windows Framework facade: " + name);
            embedded.Add(new { name, version = assembly.GetName().Version!.ToString(), loaded_from_embedded_resource = assembly.Location == "", windows_framework_facade = inboxFacade });
        }
        string[] modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(m => m.ModuleName.ToLowerInvariant()).ToArray();
        Require(modules.Contains("clr.dll") && !modules.Any(n => n is "coreclr.dll" or "hostfxr.dll" or "hostpolicy.dll"), "only Windows CLR4 loaded; no .NET 10 host or runtime");
        return new { success = true, target_framework = target, clr = Environment.Version.ToString(), tests, game_command_line = gameStart.Arguments, embedded_dependencies = embedded, game_started = false, service_started = false };
    }
}
