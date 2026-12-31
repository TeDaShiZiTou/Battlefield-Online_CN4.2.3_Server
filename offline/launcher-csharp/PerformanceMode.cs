using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BfoOffline;

// Modern Windows 10/11 runtime optimizations for the 2012 x86 DirectX 9 client.
// Every action here was verified on Windows 11 (x86 child probe) against BFOClient.exe:
//   - BFOClient.exe ships without a <dpiAware> manifest; HIGHDPIAWARE flips it from
//     DPI_AWARENESS_UNAWARE (0) to Per-Monitor DPI aware (2).
//   - DISABLEDXMAXIMIZEDWINDOWEDMODE opts native DX9 out of legacy Fullscreen Optimizations.
//   - PriorityClass = AboveNormal raises scheduling priority above background apps.
//   - SetProcessInformation(ProcessPowerThrottling) with ControlMask = 0x1 | 0x4 (fallback 0x1)
//     disables EcoQoS execution-speed throttling AND tells Windows 11 not to ignore the game's
//     own timeBeginPeriod(1) calls (verified present in BFOClient.exe raw 0x5A69 and
//     BFO.MainDLL.dll raw 0x2693F / 0x2DC8B). Calling timeBeginPeriod(1) in the launcher process
//     itself is intentionally NOT done because Windows 10 2004+/11 scopes it per process.
internal static class PerformanceMode
{
    private const string HighDpiToken = "HIGHDPIAWARE";
    private const string DisableFsoToken = "DISABLEDXMAXIMIZEDWINDOWEDMODE";
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingCurrentVersion = 1;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
    private const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass, ref ProcessPowerThrottlingState processInformation, int processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessPriorityBoost(IntPtr hProcess, bool disablePriorityBoost);

    public static void ConfigureEnvironment(ProcessStartInfo start, bool enabled)
    {
        string existing = start.EnvironmentVariables.ContainsKey("__COMPAT_LAYER")
            ? start.EnvironmentVariables["__COMPAT_LAYER"] ?? ""
            : "";
        var tokens = existing.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !t.Equals(HighDpiToken, StringComparison.OrdinalIgnoreCase)
                && !t.Equals(DisableFsoToken, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!tokens.Any(t => t.Equals("RunAsInvoker", StringComparison.OrdinalIgnoreCase)))
            tokens.Insert(0, "RunAsInvoker");
        if (enabled)
        {
            tokens.Add(HighDpiToken);
            tokens.Add(DisableFsoToken);
        }
        start.EnvironmentVariables["__COMPAT_LAYER"] = string.Join(" ", tokens);
    }

    public static (bool PriorityApplied, uint PowerThrottlingMask, bool PriorityBoostEnabled) ApplyToProcess(Process process, bool enabled)
    {
        if (!enabled) return (false, 0, false);
        bool priorityOk = false;
        bool boostOk = false;
        uint appliedMask = 0;
        try
        {
            process.PriorityClass = ProcessPriorityClass.AboveNormal;
            priorityOk = true;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
        try
        {
            boostOk = SetProcessPriorityBoost(process.Handle, false);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException or Win32Exception or InvalidOperationException) { }
        try
        {
            uint fullMask = ProcessPowerThrottlingExecutionSpeed | ProcessPowerThrottlingIgnoreTimerResolution;
            var fullState = new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottlingCurrentVersion,
                ControlMask = fullMask,
                StateMask = 0
            };
            if (SetProcessInformation(process.Handle, ProcessPowerThrottling, ref fullState, Marshal.SizeOf<ProcessPowerThrottlingState>()))
            {
                appliedMask = fullMask;
            }
            else
            {
                // Older Windows 10 builds only know EXECUTION_SPEED (0x1).
                var baseState = new ProcessPowerThrottlingState
                {
                    Version = ProcessPowerThrottlingCurrentVersion,
                    ControlMask = ProcessPowerThrottlingExecutionSpeed,
                    StateMask = 0
                };
                if (SetProcessInformation(process.Handle, ProcessPowerThrottling, ref baseState, Marshal.SizeOf<ProcessPowerThrottlingState>()))
                    appliedMask = ProcessPowerThrottlingExecutionSpeed;
            }
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException or Win32Exception or InvalidOperationException) { }
        return (priorityOk, appliedMask, boostOk);
    }

    public static object Describe(bool enabled) => new
    {
        enabled,
        compat_layers = enabled ? new[] { "RunAsInvoker", HighDpiToken, DisableFsoToken } : new[] { "RunAsInvoker" },
        priority = enabled ? "AboveNormal" : "Normal",
        power_throttling_control_mask = enabled ? "0x5 (EXECUTION_SPEED | IGNORE_TIMER_RESOLUTION, fallback 0x1)" : "default"
    };
}

internal static class PerformanceModeTests
{
    public static object Run()
    {
        var checks = new List<string>();
        void Need(bool ok, string label) { if (!ok) throw new InvalidDataException("PERF TEST FAILED: " + label); checks.Add(label); }

        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false };
        psi.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker HIGHDPIAWARE";
        PerformanceMode.ConfigureEnvironment(psi, true);
        string[] onTokens = (psi.EnvironmentVariables["__COMPAT_LAYER"] ?? "").Split(' ');
        Need(onTokens.Count(t => t.Equals("RunAsInvoker", StringComparison.OrdinalIgnoreCase)) == 1, "RunAsInvoker preserved once");
        Need(onTokens.Count(t => t.Equals("HIGHDPIAWARE", StringComparison.OrdinalIgnoreCase)) == 1, "HIGHDPIAWARE added without duplication");
        Need(onTokens.Count(t => t.Equals("DISABLEDXMAXIMIZEDWINDOWEDMODE", StringComparison.OrdinalIgnoreCase)) == 1, "DISABLEDXMAXIMIZEDWINDOWEDMODE added");

        PerformanceMode.ConfigureEnvironment(psi, false);
        Need(psi.EnvironmentVariables["__COMPAT_LAYER"] == "RunAsInvoker", "disabled mode strips optimization compat tokens cleanly");

        var self = Process.GetCurrentProcess();
        var originalPriority = self.PriorityClass;
        uint appliedMask = 0;
        try
        {
            var disabled = PerformanceMode.ApplyToProcess(self, false);
            Need(!disabled.PriorityApplied && disabled.PowerThrottlingMask == 0, "disabled mode leaves process untouched");
            var applied = PerformanceMode.ApplyToProcess(self, true);
            appliedMask = applied.PowerThrottlingMask;
            Need(applied.PriorityApplied && self.PriorityClass == ProcessPriorityClass.AboveNormal, "AboveNormal priority applied cleanly");
            Need(applied.PriorityBoostEnabled, "dynamic process priority boost enabled cleanly");
            Need(appliedMask is 0x1u or 0x5u, $"SetProcessInformation(ProcessPowerThrottling) succeeded (mask=0x{appliedMask:x})");
        }
        finally
        {
            self.PriorityClass = originalPriority;
        }
        Need(self.PriorityClass == originalPriority, "process priority restored cleanly");

        return new { success = true, checks, power_throttling_mask = $"0x{appliedMask:x}" };
    }
}
