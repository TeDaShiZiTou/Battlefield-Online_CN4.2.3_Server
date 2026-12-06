using System.Diagnostics;

namespace BfoOffline;

internal static class GameLaunch
{
    internal static async Task<bool> TryAppendDiagnostic(string path, string text)
    {
        // Diagnostics are optional. In particular, an unavailable log must not
        // throw after Process.Start and enter the owned-client cleanup path.
        try { await Platform.AppendText(path, text); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
    public static readonly string[] NormalArguments = ["--bedllname", "BFO.MainDLL.dll", "--countrycode", "cn", "--usepack", "1", "--ip", "127.0.0.1:4500", "--lang", "zh_cn", "--beoption", "+setLanguage Chinese_Simplified"];
    private static readonly int[] SupportedFrameLimits = [60, 100, 120, 144, 165, 240];

    public static string[] Arguments(string root)
    {
        var args = NormalArguments.ToList();
        int beOption = args.IndexOf("--beoption");
        if (beOption < 0 || beOption + 1 >= args.Count) throw new InvalidDataException("缺少游戏引擎启动选项");
        args[beOption + 1] += " +game.lockFps " + ReadFrameLimit(root).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return args.ToArray();
    }

    private static int ReadFrameLimit(string root)
    {
        string path = Path.Combine(root, "config", "video-extra.ini");
        if (!File.Exists(path)) return 120;
        bool display = false;
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
            {
                display = line.Substring(1, line.Length - 2).Trim().Equals("Display", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!display || line.StartsWith(";", StringComparison.Ordinal) || line.StartsWith("#", StringComparison.Ordinal)) continue;
            int separator = line.IndexOf('=');
            if (separator < 0 || !line.Substring(0, separator).Trim().Equals("FrameLimit", StringComparison.OrdinalIgnoreCase)) continue;
            return int.TryParse(line.Substring(separator + 1).Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int fps) && SupportedFrameLimits.Contains(fps) ? fps : 120;
        }
        return 120;
    }

    public static async Task<int> Run(string root, Features features, Action<string> status, CancellationToken stop)
    {
        using var mutex = new Mutex(false, @"Local\BFOOfflineLauncher4500", out bool created);
        if (!created) throw new IOException("已有单机启动会话正在运行。");
        // Validate OS/runtime/native prerequisites before binding either local
        // service or patching any game file. Missing platform support must not
        // be misreported as a map-load crash.
        LaunchPreflight.Validate(root);
        string runtime = Path.Combine(root, "runtime"), client = Path.Combine(runtime, "BFOClient.exe");
        foreach (var file in new[] { client, Path.Combine(runtime, "BFO.MainDLL.dll"), Path.Combine(root, "Data", "ui.vfs") })
            if (!File.Exists(file)) throw new FileNotFoundException("缺少单机运行文件，请保留完整游戏目录。", file);
        stop.ThrowIfCancellationRequested();
        status("正在检查运行库与启动选项……");
        // Bind first so an occupied port does not cause patch/settings changes.
        await using var service = new LobbyServer(root);
        service.Start();
        Process? process = null;
        try
        {
            NativeFeatures.Apply(root, features); stop.ThrowIfCancellationRequested();
            stop.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(client) { WorkingDirectory = runtime, UseShellExecute = false };
            Platform.SetArguments(start, Arguments(root));
            start.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";
            status("本地 C# 服务已就绪，正在启动游戏……");
            process = Process.Start(start) ?? throw new IOException("无法创建游戏进程。");
            string log = Path.Combine(root, "evidence", "launcher-client.log");
            await TryAppendDiagnostic(log, $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} pid={process.Id} started implementation=C#\n");
            status($"游戏运行中（PID {process.Id}），画面设置保持不变。 ");
            var exit = Platform.WaitForExit(process);
            var cancelled = Task.Delay(Timeout.Infinite, stop);
            Task first = await Task.WhenAny(exit, cancelled, service.Completion);
            if (first == cancelled) stop.ThrowIfCancellationRequested();
            if (first == service.Completion)
            {
                await service.Completion;
                throw new IOException("本地服务意外停止，请查看日志。");
            }
            await exit;
            int code = process.ExitCode;
            await TryAppendDiagnostic(log, $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} pid={process.Id} exit={code}\n");
            status(code == 0 ? "游戏已正常退出。" : $"游戏异常退出（0x{unchecked((uint)code):X8}），请查看日志。");
            return code;
        }
        finally
        {
            if (process != null)
            {
                if (!process.HasExited) { Platform.KillOwnedProcess(process); await Platform.WaitForExit(process); }
                process.Dispose();
            }
        }
    }
}
