using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BfoOffline;

/// <summary>
/// Hands the room's faction to the running client without going through any of
/// the engine's own object properties.
///
/// Every property the appearance handler at 0x4FA64 can reach is a constant on
/// this build: keyTeam is pinned to 1, keyArmyType to 2, and reading the object
/// itself at +0xF28 yields another constant. Swapping which name is asked for
/// therefore only ever produced "both sides green" or "both sides desert".
///
/// The launcher knows the truth - it owns the room - so it writes the chosen
/// army straight into the free tail of the .oflocal window that already belongs
/// to CostumeArmyPatch (0x7D0500 + 0xF0). The appearance stub reads that byte
/// first and only falls back to the engine properties when it is still zero.
/// The byte lives in the client's memory only: it never touches the exe, so a
/// fresh start is exactly the shipped behaviour again.
/// </summary>
internal static class ClientArmyChannel
{
    internal const uint StubRva = CostumeArmyPatch.StubRva;
    internal const uint SlotRva = CostumeArmyPatch.ArmySlotRva;
    internal const uint ImageBase = 0x400000;

    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessVmWrite = 0x0020;
    private const uint ProcessVmOperation = 0x0008;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Access = ProcessVmRead | ProcessVmWrite | ProcessVmOperation | ProcessQueryLimitedInformation;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr handle, IntPtr address,
        byte[] buffer, int size, out int written);

    /// <summary>
    /// Publishes the army to every running client. Best effort by design: a
    /// missing or protected game process must never break the lobby, and the
    /// client falls back to the engine properties when the byte stays zero.
    /// </summary>
    internal static object Publish(byte army)
    {
        var result = new { success = false, army, pid = 0, address = "0x" + (ImageBase + SlotRva).ToString("x"), error = (string?)null };
        if (army is not (1 or 2))
            return new { success = false, army, pid = 0, address = result.address, error = "army out of range" };

        byte[] payload = { army };
        int published = 0, lastPid = 0; string? failure = null;
        foreach (var process in Process.GetProcessesByName("BFOClient"))
        {
            using (process)
            {
                try
                {
                    if (process.HasExited) continue;
                    lastPid = process.Id;
                    IntPtr handle = OpenProcess(Access, false, process.Id);
                    if (handle == IntPtr.Zero)
                    {
                        failure = "OpenProcess failed: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                        continue;
                    }
                    try
                    {
                        if (!WriteProcessMemory(handle, (IntPtr)(ImageBase + SlotRva), payload, 1, out int written) || written != 1)
                            failure = "WriteProcessMemory failed: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                        else published++;
                    }
                    finally { CloseHandle(handle); }
                }
                catch (Exception ex) { failure = ex.Message; }
            }
        }
        if (published == 0) return new { success = false, army, pid = lastPid, address = result.address, error = failure ?? "no BFOClient process" };
        return new { success = true, army, pid = lastPid, address = result.address, error = failure };
    }
}
