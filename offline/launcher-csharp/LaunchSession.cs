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

    public static string[] Arguments(string root) => Arguments(root, "127.0.0.1", LanNetwork.DefaultLobbyPort);

    public static string[] Arguments(string root, string serverIp, int serverPort)
    {
        var args = NormalArguments.ToList();
        int ipFlag = args.IndexOf("--ip");
        if (ipFlag < 0 || ipFlag + 1 >= args.Count) throw new InvalidDataException("缺少服务器地址参数");
        args[ipFlag + 1] = $"{serverIp}:{serverPort.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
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
        string mode = LanNetwork.ValidateSettings(features);
        string mutexName = mode == LanNetwork.ModeJoin ? @"Local\BFOOfflineLauncherJoin" : @"Local\BFOOfflineLauncher4500";
        using var mutex = new Mutex(false, mutexName, out bool created);
        if (!created) throw new IOException(mode == LanNetwork.ModeJoin ? "已有联机加入会话正在运行。" : "已有单机/建房启动会话正在运行。");
        // Validate OS/runtime/native prerequisites before binding either local
        // service or patching any game file. Missing platform support must not
        // be misreported as a map-load crash.
        LaunchPreflight.Validate(root);
        string runtime = Path.Combine(root, "runtime"), client = Path.Combine(runtime, "BFOClient.exe");
        foreach (var file in new[] { client, Path.Combine(runtime, "BFO.MainDLL.dll"), Path.Combine(root, "Data", "ui.vfs") })
            if (!File.Exists(file)) throw new FileNotFoundException("缺少单机运行文件，请保留完整游戏目录。", file);
        stop.ThrowIfCancellationRequested();
        status("正在检查运行库与启动选项……");
        LobbyServer? service = null;
        if (mode != LanNetwork.ModeJoin)
        {
            // Bind first so an occupied port does not cause patch/settings changes.
            service = new LobbyServer(root, features);
            service.Start();
        }
        Process? process = null;
        try
        {
            NativeFeatures.Apply(root, features); stop.ThrowIfCancellationRequested();
            VulkanMode.Apply(root, features.EnableVulkan); stop.ThrowIfCancellationRequested();
            string targetIp = mode switch
            {
                LanNetwork.ModeJoin => features.LanHostIp.Trim(),
                _ => "127.0.0.1"
            };
            int targetPort = mode == LanNetwork.ModeOffline ? LanNetwork.DefaultLobbyPort : features.LanLobbyPort;
            var start = new ProcessStartInfo(client) { WorkingDirectory = runtime, UseShellExecute = false };
            Platform.SetArguments(start, Arguments(root, targetIp, targetPort));
            start.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";
            PerformanceMode.ConfigureEnvironment(start, features.EnablePerformanceMode);
            VulkanMode.ConfigureEnvironment(start, root, features.EnableVulkan);
            string modeLabel = mode switch
            {
                LanNetwork.ModeHost => $"房主联机已监听 0.0.0.0:{targetPort}",
                LanNetwork.ModeJoin => $"正在连接房主 {targetIp}:{targetPort}",
                _ => "本地 C# 服务已就绪"
            };
            status(features.EnableVulkan ? $"{modeLabel}（Vulkan / DXVK），正在启动游戏……" : $"{modeLabel}，正在启动游戏……");
            process = Process.Start(start) ?? throw new IOException("无法创建游戏进程。");
            var perfResult = PerformanceMode.ApplyToProcess(process, features.EnablePerformanceMode);
            string log = Path.Combine(root, "evidence", "launcher-client.log");
            await TryAppendDiagnostic(log, $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} pid={process.Id} started mode={mode} target={targetIp}:{targetPort} perf={(features.EnablePerformanceMode ? 1 : 0)} prio={(perfResult.PriorityApplied ? 1 : 0)} throttle_mask=0x{perfResult.PowerThrottlingMask:x} implementation=C#\n");
            status($"游戏运行中（PID {process.Id}），画面设置保持不变。");
            var exit = Platform.WaitForExit(process);
            var cancelled = Task.Delay(Timeout.Infinite, stop);
            Task first = service != null
                ? await Task.WhenAny(exit, cancelled, service.Completion)
                : await Task.WhenAny(exit, cancelled);
            if (first == cancelled) stop.ThrowIfCancellationRequested();
            if (service != null && first == service.Completion)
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
            if (service != null) await service.DisposeAsync();
        }
    }
}
