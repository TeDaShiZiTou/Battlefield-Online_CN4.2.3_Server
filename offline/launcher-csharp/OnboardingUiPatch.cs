using System.IO.Compression;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace BfoOffline;

internal static class OnboardingUiPatch
{
    internal const int Offset = 0x1AE3B016, Allocation = 53501, RawSize = 167246;
    internal const int DialogStart = 0x24FF, DialogEnd = 0x2579;
    internal const long ArchiveLength = 479007297;

    private static readonly byte[] NativeDialog = Platform.FromHex("960B0008850701000000040108214E960200088652870100021796070004020708000000671287010003179602000500870100041796020008871C960400086604039D0200110096020008881C96020008664E9902000C0096020008891C96020008664E4F96020008871C960400086708891C96020008674E4F");
    private static readonly byte[] ForcedDialog = Platform.FromHex("961E0000446C6753656C6563745475746F7269616C5F4368696E610007010000009602000401960F0000636D6453686F774469616C6F67005217960100033E00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000");

    internal static byte[] Resource(byte[] packed)
    {
        if (packed.Length != Allocation) throw new InvalidDataException("unknown onboarding UI stream allocation");
        using var input = new MemoryStream(packed, false);
        using var zip = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(); zip.CopyTo(output);
        byte[] raw = output.ToArray();
        if (raw.Length != RawSize || !raw.AsSpan(0, 4).SequenceEqual(Platform.FromHex("47465808")))
            throw new InvalidDataException("unknown onboarding UI movie");
        return raw;
    }

    internal static byte[] PatchMovie(byte[] before)
    {
        if (before.Length != RawSize || !before.AsSpan(0, 4).SequenceEqual(Platform.FromHex("47465808")))
            throw new InvalidDataException("unknown onboarding UI movie");
        var current = before.AsSpan(DialogStart, DialogEnd - DialogStart);
        if (current.SequenceEqual(NativeDialog)) return (byte[])before.Clone();
        if (!current.SequenceEqual(ForcedDialog.AsSpan(0, current.Length))) throw new InvalidDataException("unknown SelectDefaultGroup action");
        byte[] after = (byte[])before.Clone();
        NativeDialog.CopyTo(after, DialogStart);
        return after;
    }

    internal static byte[] PatchStream(byte[] before)
    {
        byte[] raw = Resource(before), changed = PatchMovie(raw);
        if (raw.SequenceEqual(changed)) return (byte[])before.Clone();
        using var output = new MemoryStream(); var zip = new Deflater(9, false);
        zip.SetInput(changed); zip.Finish(); var buffer = new byte[8192];
        while (!zip.IsFinished)
        {
            int n = zip.Deflate(buffer);
            if (n <= 0) throw new InvalidDataException("onboarding UI compression stalled");
            output.Write(buffer, 0, n);
        }
        if (output.Length > Allocation) throw new InvalidDataException("onboarding UI stream exceeds original allocation");
        byte[] result = new byte[Allocation]; output.ToArray().CopyTo(result, 0);
        if (!Resource(result).SequenceEqual(changed)) throw new InvalidDataException("onboarding UI compression verification failed");
        return result;
    }

    internal static byte[] ReadStream(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length != ArchiveLength) throw new InvalidDataException("unknown private UI archive");
        file.Position = Offset; var packed = new byte[Allocation]; int at = 0;
        while (at < packed.Length)
        {
            int n = file.Read(packed, at, packed.Length - at);
            if (n == 0) throw new EndOfStreamException();
            at += n;
        }
        _ = Resource(packed);
        return packed;
    }

    internal static object Install(string root)
    {
        string path = Path.GetFullPath(Path.Combine(root, "Data", "ui.vfs"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("仅更新私有 UI 资源目录。");

        byte[] before = ReadStream(path), after = PatchStream(before);
        string backup = Path.Combine(root, "evidence", "onboarding-ui423", "before", "ui.vfs." + Atomic.Hash(before) + ".segment.bak");
        if (!before.SequenceEqual(after))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            if (!File.ReadAllBytes(backup).SequenceEqual(before) || !ReadStream(path).SequenceEqual(before))
                throw new IOException("UI 更新前资源校验失败。");

            string staged = path + ".onboarding-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(path, staged);
                using (var file = new FileStream(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    file.Position = Offset; file.Write(after, 0, after.Length); file.Flush(true);
                }
                if (!ReadStream(staged).SequenceEqual(after)) throw new IOException("UI 暂存文件校验失败。");
                File.Replace(staged, path, null);
                if (!ReadStream(path).SequenceEqual(after)) throw new IOException("UI 更新后资源校验失败。");
            }
            catch
            {
                if (File.Exists(staged)) File.Delete(staged);
                if (ReadStream(path).SequenceEqual(after)) RestoreSegment(path, before);
                throw;
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }
        return new { success = true, path, backup = File.Exists(backup) ? backup : null,
            changed = !before.SequenceEqual(after), before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), game_started = false };
    }

    private static void RestoreSegment(string path, byte[] original)
    {
        string staged = path + ".restore-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(path, staged);
            using (var file = new FileStream(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            { file.Position = Offset; file.Write(original, 0, original.Length); file.Flush(true); }
            File.Replace(staged, path, null);
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }
}
