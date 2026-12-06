using System.Diagnostics;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BfoOffline;

// Portable APIs shared by the inbox .NET Framework 4.8 build and the retained
// .NET build. No game configuration or native client behavior is changed here.
internal static class Platform
{
#if NETFRAMEWORK
    public const string TargetFramework = ".NET Framework 4.8";
    public const bool SelfContained = false;
#else
    public const string TargetFramework = ".NET 10";
    public const bool SelfContained = true;
#endif
    public static IEnumerable<string> UnicodeScalars(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char first = text[i];
            if (char.IsHighSurrogate(first) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            { yield return text.Substring(i++, 2); }
            else yield return char.IsSurrogate(first) ? "\uFFFD" : first.ToString();
        }
    }
    public static byte[] Sha256(byte[] bytes) { using var hash = SHA256.Create(); return hash.ComputeHash(bytes); }
    public static byte[] Sha256(Stream input) { using var hash = SHA256.Create(); return hash.ComputeHash(input); }
    public static string ToHex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
    public static byte[] FromHex(string text)
    {
        if (text.Length % 2 != 0) throw new FormatException("Odd hexadecimal length");
        var bytes = new byte[text.Length / 2];
        int Nibble(char c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10
            : c is >= 'A' and <= 'F' ? c - 'A' + 10 : throw new FormatException("Invalid hexadecimal character");
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)((Nibble(text[i * 2]) << 4) | Nibble(text[i * 2 + 1]));
        return bytes;
    }
    public static T[] Slice<T>(T[] array, int start, int length)
    {
        var result = new T[length]; Array.Copy(array, start, result, 0, length); return result;
    }
    public static void ReplaceFile(string temporary, string destination)
    {
        string source = Path.GetFullPath(temporary), target = Path.GetFullPath(destination);
        if (!File.Exists(target)) { File.Move(source, target); return; }

        // ReplaceFileW preserves the replaced file's metadata, but Windows can
        // return ERROR_UNABLE_TO_REMOVE_REPLACED (1175) on some filesystems or
        // when a filter driver races the replace. A same-directory rename with
        // MOVEFILE_REPLACE_EXISTING is still an atomic replacement and avoids
        // the unsafe delete-then-move fallback.
        if (ReplaceFileNative(target, source, null, 0, IntPtr.Zero, IntPtr.Zero)) return;
        int replaceError = Marshal.GetLastWin32Error();
        if (replaceError == 1175)
        {
            if (MoveFileExNative(source, target, MoveFileReplaceExisting | MoveFileWriteThrough)) return;
            int moveError = Marshal.GetLastWin32Error();
            throw new IOException($"无法原子替换文件：{target}。ReplaceFileW 错误 {replaceError}：{new Win32Exception(replaceError).Message}；MoveFileExW 错误 {moveError}：{new Win32Exception(moveError).Message}", new Win32Exception(moveError));
        }
        throw new IOException($"无法原子替换文件：{target}。Win32 错误 {replaceError}：{new Win32Exception(replaceError).Message}", new Win32Exception(replaceError));
    }
    private const uint MoveFileReplaceExisting = 0x1, MoveFileWriteThrough = 0x8;
    [DllImport("kernel32.dll", EntryPoint = "ReplaceFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReplaceFileNative(string replaced, string replacement, string? backup,
        uint flags, IntPtr exclude, IntPtr reserved);
    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExNative(string existing, string replacement, uint flags);
    public static async Task AppendText(string path, string text)
    {
        using var writer = new StreamWriter(path, true, new UTF8Encoding(false));
        await writer.WriteAsync(text);
    }
    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    public static long TickCount64 => unchecked((long)GetTickCount64());
    public static async Task WaitForExit(Process process)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Exited(object? sender, EventArgs args) => completion.TrySetResult(true);
        process.Exited += Exited;
        try
        {
            process.EnableRaisingEvents = true;
            if (process.HasExited) return;
            await completion.Task;
        }
        finally { process.Exited -= Exited; }
    }
    public static void KillOwnedProcess(Process process)
    {
#if NETFRAMEWORK
        process.Kill();
#else
        process.Kill(true);
#endif
    }
    public static void SetArguments(ProcessStartInfo start, string[] arguments)
    {
#if NETFRAMEWORK
        start.Arguments = string.Join(" ", arguments.Select(QuoteArgument));
#else
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
#endif
    }
    // Quote only when necessary. BFO's legacy parser reads option names from
    // the raw command line and does not recognize quoted names such as
    // "--bedllname" (it silently falls back to BFO.MainDLL.Release.dll).
    // Keep CommandLineToArgvW escaping for values that actually need quoting.
    public static string QuoteArgument(string value)
    {
        if (value.Length > 0 && !value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        var result = new StringBuilder("\""); int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c); slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
    public static async Task<TcpClient> Accept(TcpListener listener, CancellationToken token)
    {
        using var registration = token.Register(listener.Stop);
        try { return await listener.AcceptTcpClientAsync(); }
        catch (Exception error) when (token.IsCancellationRequested && error is SocketException or ObjectDisposedException)
        { throw new OperationCanceledException("Local listener stopped", error, token); }
    }
    public static async Task ReadExactly(Stream stream, byte[] bytes, int offset, int count, CancellationToken token)
    {
        while (count > 0)
        {
            int read = await stream.ReadAsync(bytes, offset, count, token);
            if (read == 0) throw new EndOfStreamException("Truncated local packet");
            offset += read; count -= read;
        }
    }
    public static string Utf8(IntPtr pointer, int? size = null)
    {
        if (pointer == IntPtr.Zero) return "";
        int length = size ?? 0;
        if (!size.HasValue) while (Marshal.ReadByte(pointer, length) != 0) length++;
        var bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }
}
