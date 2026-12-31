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

    public static string[] Arguments(string root, string serverIp, int serverPort, bool showHud = false)
    {
        var args = NormalArguments.ToList();
        int ipFlag = args.IndexOf("--ip");
        if (ipFlag < 0 || ipFlag + 1 >= args.Count) throw new InvalidDataException("缺少服务器地址参数");
        args[ipFlag + 1] = $"{serverIp}:{serverPort.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        int beOption = args.IndexOf("--beoption");
        if (beOption < 0 || beOption + 1 >= args.Count) throw new InvalidDataException("缺少游戏引擎启动选项");
        args[beOption + 1] += " +game.lockFps " + ReadFrameLimit(root).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (showHud && !File.Exists(NativeHudInjector.DllPath(root))) args[beOption + 1] += " +renderer.drawFps 1";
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
            string targetIp = mode switch
            {
                LanNetwork.ModeJoin => features.LanHostIp.Trim(),
                _ => "127.0.0.1"
            };
            int targetPort = mode == LanNetwork.ModeOffline ? LanNetwork.DefaultLobbyPort : features.LanLobbyPort;
            var start = new ProcessStartInfo(client) { WorkingDirectory = runtime, UseShellExecute = false };
            Platform.SetArguments(start, Arguments(root, targetIp, targetPort, features.ShowGpuHud));
            start.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";
            if (features.ShowGpuHud)
                start.EnvironmentVariables["BFOL_HUD_LOG"] = Path.Combine(root, "evidence", "bfol-hud.log");
            PerformanceMode.ConfigureEnvironment(start, features.EnablePerformanceMode);
            string modeLabel = mode switch
            {
                LanNetwork.ModeHost => $"房主联机已监听 0.0.0.0:{targetPort}",
                LanNetwork.ModeJoin => $"正在连接房主 {targetIp}:{targetPort}",
                _ => "本地 C# 服务已就绪"
            };
            status($"{modeLabel}，正在启动游戏……");
            process = Process.Start(start) ?? throw new IOException("无法创建游戏进程。");
            var perfResult = PerformanceMode.ApplyToProcess(process, features.EnablePerformanceMode);
            var hudInject = features.ShowGpuHud
                ? NativeHudInjector.Inject(process, NativeHudInjector.DllPath(root))
                : (Injected: false, Error: "disabled");
            string log = Path.Combine(root, "evidence", "launcher-client.log");
            await TryAppendDiagnostic(log, $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} pid={process.Id} started mode={mode} target={targetIp}:{targetPort} perf={(features.EnablePerformanceMode ? 1 : 0)} prio={(perfResult.PriorityApplied ? 1 : 0)} boost={(perfResult.PriorityBoostEnabled ? 1 : 0)} throttle_mask=0x{perfResult.PowerThrottlingMask:x} hud_d3d9={(hudInject.Injected ? 1 : 0)} hud_err={hudInject.Error} implementation=C#\n");
            status(hudInject.Injected
                ? $"游戏运行中（PID {process.Id}），按 Insert 切换帧率与负载面板。"
                : $"游戏运行中（PID {process.Id}），画面设置保持不变。");
            using var loadHud = features.ShowGpuHud
                ? NativeLoadHud.Start(process.Id, status, showOverlayWindow: !hudInject.Injected)
                : null;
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

internal static class NativeHudInjector
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesWritten);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetModuleHandleA(string lpModuleName);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, UIntPtr dwStackSize, IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out uint lpThreadId);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeThread(IntPtr hThread, out uint lpExitCode);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static string DllPath(string root) => Path.GetFullPath(Path.Combine(root, "runtime", "bfol_hud.dll"));

    internal static (bool Injected, string Error) Inject(Process process, string dllPath)
    {
        try
        {
            if (!File.Exists(dllPath)) return (false, "missing_dll");
            string fullPath = Path.GetFullPath(dllPath);
            byte[] pathBytes = System.Text.Encoding.Unicode.GetBytes(fullPath + "\0");
            IntPtr hProc = process.Handle;
            IntPtr k32 = GetModuleHandleA("kernel32.dll");
            IntPtr loadLib = k32 != IntPtr.Zero ? GetProcAddress(k32, "LoadLibraryW") : IntPtr.Zero;
            if (loadLib == IntPtr.Zero) return (false, "no_LoadLibraryW");
            IntPtr remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, (UIntPtr)pathBytes.Length, 0x3000u, 0x04u);
            if (remoteMem == IntPtr.Zero) return (false, "VirtualAllocEx_" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            try
            {
                if (!WriteProcessMemory(hProc, remoteMem, pathBytes, (UIntPtr)pathBytes.Length, out var written) || written.ToUInt64() != (ulong)pathBytes.Length)
                    return (false, "WriteProcessMemory_" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                IntPtr thread = CreateRemoteThread(hProc, IntPtr.Zero, UIntPtr.Zero, loadLib, remoteMem, 0, out _);
                if (thread == IntPtr.Zero) return (false, "CreateRemoteThread_" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                try
                {
                    uint wait = WaitForSingleObject(thread, 5000);
                    if (wait != 0) return (false, "wait_" + wait);
                    if (!GetExitCodeThread(thread, out uint modBase) || modBase == 0) return (false, "LoadLibraryW_null");
                    return (true, "ok");
                }
                finally { CloseHandle(thread); }
            }
            finally { VirtualFreeEx(hProc, remoteMem, UIntPtr.Zero, 0x8000u); }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return (false, error.GetType().Name);
        }
    }
}

// Native DX9 renders the FPS text and D3D9 overlay (bfol_hud.dll).
// Fallback WinForms window activates only when bfol_hud.dll fails to inject.
internal sealed class NativeLoadHud : Form
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x80000; return p; }
    }
    private NativeLoadHud()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(216, 29); BackColor = Color.FromArgb(17,23,27);
        ForeColor = Color.FromArgb(203,245,222); Opacity = .87; DoubleBuffered = true;
    }
    private string reading = "";
    protected override void OnPaint(PaintEventArgs e) => TextRenderer.DrawText(e.Graphics, reading,
        SystemFonts.MessageBoxFont, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    private void Follow(int pid)
    {
        var win = GetForegroundWindow();
        GetWindowThreadProcessId(win, out var owner);
        if (owner != pid || !GetWindowRect(win, out var rect) || rect.Right - rect.Left < 260 || reading.Length == 0)
        { if (Visible) Hide(); return; }
        Location = new Point(rect.Right - Width - 14, rect.Top + 50);
        if (!Visible) Show();
    }
    internal static IDisposable? Start(int pid, Action<string> status, bool showOverlayWindow = true)
    {
        var stop = new CancellationTokenSource();
        try
        {
            var token = stop.Token;
            var thread = new Thread(() =>
            {
                try
                {
                    using var client = Process.GetProcessById(pid);
                    using var form = showOverlayWindow ? new NativeLoadHud() : null;
                    using var timer = new System.Windows.Forms.Timer { Interval = 200 };
                    using var loop = new ApplicationContext();
                    var meter = new LoadMeter(client);
                    var watch = Stopwatch.StartNew();
                    timer.Tick += (_, _) => {
                        try
                        {
                            if (token.IsCancellationRequested || client.HasExited) { loop.ExitThread(); return; }
                            if (watch.ElapsedMilliseconds >= 1000)
                            {
                                string sample = meter.Sample();
                                if (form != null) { form.reading = sample; form.Invalidate(); }
                                status(sample); watch.Restart();
                            }
                            form?.Follow(pid);
                        }
                        catch (Exception) { loop.ExitThread(); }
                    };
                    timer.Start(); Application.Run(loop);
                }
                catch (Exception) { /* Optional metrics must not terminate a game session. */ }
            }) { IsBackground = true, Name = "BFOL load display", Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
            return new Session(stop);
        }
        catch (Exception) { stop.Dispose(); return null; }
    }
    private sealed class Session(CancellationTokenSource stop) : IDisposable
    {
        public void Dispose() { stop.Cancel(); stop.Dispose(); }
    }
    internal sealed class LoadMeter
    {
        private readonly Process game;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private double cpu;
        private readonly string prefix;
        private readonly Dictionary<string,CounterSample> previous = new(StringComparer.OrdinalIgnoreCase);
        private int retry;
        public LoadMeter(Process process)
        {
            game = process; prefix = "pid_" + game.Id + "_";
            cpu = game.TotalProcessorTime.TotalMilliseconds;
        }
        internal static bool Match(string instance, string prefix) =>
            instance.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            instance.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) >= 0;
        private string Gpu()
        {
            if (retry > 0) { retry--; return "--"; }
            try
            {
                var data = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Utilization Percentage"];
                float peak = -1;
                var next = new Dictionary<string,CounterSample>(StringComparer.OrdinalIgnoreCase);
                foreach (InstanceData value in data.Values)
                {
                    var name = value.InstanceName;
                    if (!Match(name, prefix)) continue;
                    if (previous.TryGetValue(name, out var last))
                        peak = Math.Max(peak, CounterSample.Calculate(last, value.Sample));
                    next[name] = value.Sample;
                }
                previous.Clear();
                foreach (var item in next) previous[item.Key] = item.Value;
                return peak >= 0 ? Math.Min(100, peak).ToString("0") + "%" : "--";
            }
            catch (Exception) { previous.Clear(); retry = 14; return "--"; }
        }
        internal string Sample()
        {
            game.Refresh();
            double now = game.TotalProcessorTime.TotalMilliseconds;
            double pct = (now - cpu) * 100 / Math.Max(1, timer.Elapsed.TotalMilliseconds) / Environment.ProcessorCount;
            cpu = now; timer.Restart();
            return $"CPU {Math.Max(0, Math.Min(100, pct)):0.0}%    GPU 3D {Gpu()}";
        }
    }
}
