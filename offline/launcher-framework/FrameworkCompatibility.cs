using System.IO.Compression;
using System.Runtime.InteropServices;

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}

namespace BfoOffline
{
    internal static class ApplicationConfiguration
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        public static void Initialize()
        {
            // Match the existing PerMonitorV2 UI without changing user settings.
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
    }
    internal static class FrameworkExtensions
    {
        public static TValue GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> values, TKey key, TValue fallback)
            => values.TryGetValue(key, out var value) ? value : fallback;
        public static bool Remove<TKey, TValue>(this Dictionary<TKey, TValue> values, TKey key, out TValue value)
        {
            if (!values.TryGetValue(key, out value)) return false;
            return values.Remove(key);
        }
        public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> entry, out TKey key, out TValue value)
        { key = entry.Key; value = entry.Value; }
        public static IEnumerable<T> Order<T>(this IEnumerable<T> values) => values.OrderBy(value => value);
    }
    // Only the decompression constructor is used for shipped script.vfs tables.
    // .NET Framework DeflateStream consumes raw deflate; consume the RFC1950
    // header first. The same shipped-table and byte-level fixtures test this.
    internal sealed class ZLibStream : DeflateStream
    {
        private static Stream Header(Stream stream, CompressionMode mode)
        {
            if (mode != CompressionMode.Decompress) throw new NotSupportedException();
            int cmf = stream.ReadByte(), flags = stream.ReadByte();
            if (cmf < 0 || flags < 0 || (cmf & 15) != 8 || (cmf >> 4) > 7 || ((cmf << 8) + flags) % 31 != 0 || (flags & 32) != 0)
                throw new InvalidDataException("Invalid zlib header");
            return stream;
        }
        public ZLibStream(Stream stream, CompressionMode mode) : base(Header(stream, mode), mode) { }
        public ZLibStream(Stream stream, CompressionMode mode, bool leaveOpen) : base(Header(stream, mode), mode, leaveOpen) { }
    }
}
