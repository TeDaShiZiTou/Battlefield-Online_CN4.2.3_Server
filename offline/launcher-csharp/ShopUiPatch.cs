using System.Diagnostics;
using System.IO.Compression;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace BfoOffline;

internal static class ShopUiPatch
{
    internal const int Offset = 0x1AE603E1, Allocation = 98524, RawSize = 315573, EnableAt = 0x4AB7F;
    private static readonly byte[] Before = Platform.FromHex("960d000600000000000000000402084352");
    private static readonly byte[] After = Wire.Join(Platform.FromHex("96020005019902000700"), new byte[7]);
    internal static byte[] Resource(byte[] packed)
    {
        using var input = new MemoryStream(packed, false);
        using var zip = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(); zip.CopyTo(output);
        if (output.Length != RawSize) throw new InvalidDataException("unknown shop movie size");
        return output.ToArray();
    }
    internal static byte[] PatchMovie(byte[] before)
    {
        if (before.Length != RawSize || !before.AsSpan(0, 4).SequenceEqual(new byte[] { 0x47, 0x46, 0x58, 9 }))
            throw new InvalidDataException("unknown shop movie");
        if (before.AsSpan(EnableAt, Before.Length).SequenceEqual(After)) return (byte[])before.Clone();
        if (!before.AsSpan(EnableAt, Before.Length).SequenceEqual(Before)) throw new InvalidDataException("unknown recharge enable action");
        // MyInfoPanel.InitButton already binds cmdChargeCash for China. Its
        // final IsAbleCPConversion() used to disable BOTH unrelated buttons.
        // Replace only the recharge predicate with true; retain exchange logic,
        // onRelease, captions and layout. Jump skips fixed-allocation padding.
        byte[] after = (byte[])before.Clone(); After.CopyTo(after, EnableAt); return after;
    }
    internal static byte[] PatchStream(byte[] before)
    {
        if (before.Length != Allocation) throw new InvalidDataException("unknown shop stream allocation");
        byte[] raw = Resource(before), changed = PatchMovie(raw);
        if (raw.SequenceEqual(changed)) return (byte[])before.Clone();
        using var output = new MemoryStream(); var zip = new Deflater(9, false);
        zip.SetInput(changed); zip.Finish(); var buffer = new byte[8192];
        while (!zip.IsFinished) { int n = zip.Deflate(buffer); if (n <= 0) throw new InvalidDataException("shop compression stalled"); output.Write(buffer, 0, n); }
        if (output.Length > Allocation) throw new InvalidDataException("shop stream exceeds original allocation");
        byte[] result = new byte[Allocation]; output.ToArray().CopyTo(result, 0);
        if (!Resource(result).SequenceEqual(changed)) throw new InvalidDataException("shop compression verification");
        return result;
    }
    internal static object Install(string root)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先正常退出游戏，再更新商城充值入口。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "Data", "ui.vfs"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("商城更新仅允许私有资源目录。");
        byte[] before;
        using (var file = File.OpenRead(path)) {
            if (file.Length != 479007297) throw new InvalidDataException("unknown private UI archive");
            file.Position = Offset; before = new byte[Allocation]; int at = 0;
            while (at < before.Length) { int n = file.Read(before, at, before.Length - at); if (n == 0) throw new EndOfStreamException(); at += n; }
        }
        byte[] after = PatchStream(before);
        string backup = Path.Combine(root, "evidence", "shop-purchase-cleanup423", "before", "ui." + Atomic.Hash(before) + ".vfs");
        if (!before.SequenceEqual(after)) {
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (File.Exists(backup)) throw new IOException("商城资源备份已存在，请检查更新记录。");
            string staged = path + ".shop-" + Guid.NewGuid().ToString("N");
            try {
                File.Copy(path, staged);
                using (var file = new FileStream(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                    file.Position = Offset; byte[] verify = new byte[Allocation];
                    int read = 0; while (read < verify.Length) { int n = file.Read(verify, read, verify.Length - read); if (n == 0) throw new EndOfStreamException(); read += n; }
                    if (!verify.SequenceEqual(before)) throw new IOException("商城资源在更新时发生变化。");
                    file.Position = Offset; file.Write(after, 0, after.Length); file.Flush(true);
                }
                File.Replace(staged, path, backup);
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }
        return new { success = true, path, backup, changed = !before.SequenceEqual(after), before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), game_started = false, live_acceptance_pending = true };
    }
}
