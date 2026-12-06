using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace BfoOffline;

// Original dialog 104 and its GameOption reader/writer, with the online updater
// entrypoint replaced. Extracted only when explicitly opening video settings.
internal static class PatcherVideoOptions
{
    internal const string Sha256 = "d54c3097cdaefb51972c3b4841c7a16987f6e8006bc3fc09f586987bca876aad";
    internal static string EnsureExtracted(string root)
    {
        string directory = Path.Combine(root, "runtime");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "BFOVideoOptions.exe");
        static bool Valid(string file)
        {
            if (!File.Exists(file)) return false;
            using var input = File.OpenRead(file);
            return Platform.ToHex(Platform.Sha256(input)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
        }
        if (Valid(target)) return target;
#if NETFRAMEWORK
        using var packed = typeof(PatcherVideoOptions).Assembly.GetManifestResourceStream("Patcher.VideoOptions.bin.gz")
            ?? throw new InvalidDataException("缺少原版画面设置资源");
        using var resource = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionMode.Decompress);
#else
        using var resource = typeof(PatcherVideoOptions).Assembly.GetManifestResourceStream("Patcher.VideoOptions.bin")
            ?? throw new InvalidDataException("缺少原版画面设置资源");
#endif
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temporary)) resource.CopyTo(output);
            if (!Valid(temporary)) throw new InvalidDataException("画面设置资源校验失败");
            Platform.ReplaceFile(temporary, target);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return target;
    }

    internal static ProcessStartInfo StartInfo(string executable)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        info.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";
        return info;
    }

    public static async Task<int> Run(string root, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        string executable = EnsureExtracted(root);
        foreach (string dll in new[] { "msvcr90.dll", "msvcp90.dll", "Microsoft.VC90.CRT.manifest" })
            if (!File.Exists(Path.Combine(Path.GetDirectoryName(executable)!, dll)))
                throw new FileNotFoundException("画面设置缺少运行库：" + dll);
        using var process = Process.Start(StartInfo(executable)) ?? throw new IOException("无法打开画面设置");
        var cancelling = new Stopwatch();
        try
        {
            while (!process.HasExited)
            {
                if (stop.IsCancellationRequested)
                {
                    if (!cancelling.IsRunning) cancelling.Start();
                    // Initialization takes several seconds. Keep trying instead
                    // of assuming that MainWindowHandle is immediately available.
                    process.Refresh();
                    nint hwnd = process.MainWindowHandle;
                    if (hwnd != 0) PostMessageW(hwnd, 0x10, 0, 0); // WM_CLOSE = Cancel, not Apply.
                    if (cancelling.Elapsed > TimeSpan.FromSeconds(30)) process.Kill();
                }
                await Task.Delay(100);
            }
            return process.ExitCode;
        }
        finally
        {
            // Only this owned settings helper, never a game/foreign process.
            if (!process.HasExited) { process.Kill(); await Platform.WaitForExit(process); }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hwnd, uint message, nuint wParam, nint lParam);
}
