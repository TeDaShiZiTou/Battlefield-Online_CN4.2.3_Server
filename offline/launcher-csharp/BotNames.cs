using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace BfoOffline;

// Resource-only C# editor: no Python process, injected rename hook or engine
// replacement. Preserve all 100 native keys and indexed UTF-16 byte lengths.
internal static class BotNames
{
    internal const int Offset = 0x4606B, RawSize = 3120414, Allocation = 646591;
    internal static readonly string[] Requested = ("麻花疼 雷军 马云善 王健林 许家印 许三多 李嘉诚 周杰伦 姜狗子 胡汉三 李云龙 和尚 茄子 西吉头 冯子浩 嘉豪 笔电男大 苟罕见 " +
        "云天明 汪淼 罗辑 史强 丁仪 程心 叶文洁 伊文思 申玉飞 常伟思 张雪 德比斯 维斯塔潘").Split(' ');
    internal static readonly string[] Pool = Requested.Concat((
        "突击队长 战地老兵 前线先锋 钢铁战士 和平精英 " +
        "战地小明 前线小军 老兵建国 赵志强 陈大勇 刘海洋 周卫国 吴天明 徐志远 孙向东 " +
        "马志成 胡建军 郭长安 何向阳 高大山 林海峰 罗小兵 郑文强 梁志华 谢东风 " +
        "宋青山 唐文龙 许长江 韩天宇 冯子龙 邓建华 曹小虎 彭大海 曾志远 萧天明 " +
        "田卫东 董国强 袁小龙 潘长风 于海涛 蒋志明 蔡文杰 余建平 杜明远 叶飞扬 " +
        "程一鸣 苏小勇 魏志刚 吕东升 丁海龙 任长青 沈小峰 姚志鹏 卢天成 姜云飞 " +
        "崔大力 钟晓东 谭文浩 陆志诚 汪小川 范明亮 金小山 石长胜 廖文武 贾志新 " +
        "夏明辉 韦小宝 付长林 方志勇").Split(' ')).ToArray();
    private static readonly Regex Rows = new(@"(?m)^BOTNAME_([0-9]+)\t[^\r\n]*", RegexOptions.CultureInvariant);
    private static readonly Encoding Utf16 = new UnicodeEncoding(false, false, true);
    internal static byte[] Resource(byte[] archive)
    {
        if (archive.Length < Offset + Allocation) throw new InvalidDataException("truncated BOT archive");
        using var input = new MemoryStream(archive, Offset, Allocation, false);
        using var zip = new ZLibStream(input, CompressionMode.Decompress);
        var raw = new byte[RawSize + 1]; int count = 0, read;
        while (count < raw.Length && (read = zip.Read(raw, count, raw.Length - count)) != 0) count += read;
        if (count != RawSize) throw new InvalidDataException("unexpected BOT resource size");
        return Platform.Slice(raw, 0, count);
    }
    internal static string[] Names(byte[] raw)
    {
        var result = new string[100];
        foreach (Match match in Rows.Matches(Utf16.GetString(raw)))
        {
            int slot = int.Parse(match.Groups[1].Value); string[] fields = match.Value.Split('\t');
            if (slot < 1 || slot > 100 || result[slot - 1] != null || fields.Length != 10 || !fields[6].StartsWith("(BOT)", StringComparison.Ordinal))
                throw new InvalidDataException("unexpected BOT localization row");
            result[slot - 1] = fields[6].Substring(5);
        }
        if (result.Any(s => s == null)) throw new InvalidDataException("missing ordinary BOT keys");
        return result;
    }
    internal static byte[] PatchResource(byte[] raw)
    {
        _ = Names(raw);
        if (Pool.Length != 100 || Pool.Distinct().Count() != 100 || Pool.Sum(s => s.Length) != 300)
            throw new InvalidDataException("BOT name pool allocation mismatch");
        var chinese = Encoding.GetEncoding("gb2312", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        foreach (string name in Pool)
            if (chinese.GetString(chinese.GetBytes(name)) != name || name.Normalize(NormalizationForm.FormKC) != name)
                throw new InvalidDataException("unrenderable BOT name");
        string text = Utf16.GetString(raw);
        if (text.Split('\n')[0].Split('\t')[6] != "Chinese_Simplified") throw new InvalidDataException("unexpected localization columns");
        byte[] after = Utf16.GetBytes(Rows.Replace(text, match => {
            string[] fields = match.Value.Split('\t'); fields[6] = "(BOT)" + Pool[int.Parse(match.Groups[1].Value) - 1];
            return string.Join("\t", fields);
        }));
        if (after.Length != raw.Length) throw new InvalidDataException("indexed BOT resource length changed");
        return after;
    }
    internal static uint Adler(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (byte n in data) { a = (a + n) % 65521; b = (b + a) % 65521; }
        return (b << 16) | a;
    }
    internal static byte[] PatchArchive(byte[] before)
    {
        byte[] raw = Resource(before), changed = PatchResource(raw);
        if (raw.SequenceEqual(changed)) return (byte[])before.Clone();
        // Framework's built-in Optimal is level 6 and does not fit this
        // archive's original allocation. Use managed C# level-9 RFC1950.
        using var packed = new MemoryStream();
        var zip = new Deflater(9, false); zip.SetInput(changed); zip.Finish();
        var buffer = new byte[65536];
        while (!zip.IsFinished)
        {
            int n = zip.Deflate(buffer);
            if (n <= 0) throw new InvalidDataException("BOT compressor made no progress");
            packed.Write(buffer, 0, n);
        }
        if (packed.Length > Allocation) throw new InvalidDataException("BOT compressed stream exceeds allocation");
        byte[] result = (byte[])before.Clone(); Array.Clear(result, Offset, Allocation);
        packed.ToArray().CopyTo(result, Offset);
        if (!Resource(result).SequenceEqual(changed)) throw new InvalidDataException("BOT archive roundtrip failed");
        return result;
    }
    internal static object Update(string root)
    {
        string game = Directory.GetParent(root)!.FullName;
        string target = Path.Combine(root, "runtime", "mods", "bfo", "localization.vfs");
        // File-only maintenance: never close or start any game process.
        foreach (string name in new[] { "BFOClient", "BFOClient_r", "Patcher", "GameLauncher" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                {
                    if (process.Id == Process.GetCurrentProcess().Id) continue;
                    string path = process.MainModule!.FileName;
                    if (path.Equals(Path.Combine(game, "GameLauncher.exe"), StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.Combine(root, "runtime") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("游戏或启动器仍在运行；文件尚未修改。");
                }
        for (FileSystemInfo? info = new FileInfo(target); info != null; info = info is FileInfo f ? f.Directory : ((DirectoryInfo)info).Parent)
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("BOT archive must be a private regular file");
        byte[] before = File.ReadAllBytes(target), after = PatchArchive(before);
        string backup = Path.Combine(root, "evidence", "bot-names-20261019-before.vfs");
        if (!before.SequenceEqual(after))
        {
            if (Atomic.Hash(before) != "b902457f53dc640aa51e619afd60045b0ae434e59d1375dd8958ff9556f489ee")
                throw new InvalidDataException("unknown previous localization edit; refusing overwrite");
            if (File.Exists(backup) && !File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("BOT backup collision");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            try
            {
                if (!File.ReadAllBytes(target).SequenceEqual(before)) throw new IOException("BOT archive changed during preparation");
                Atomic.Write(target, after);
                if (!Names(Resource(File.ReadAllBytes(target))).SequenceEqual(Pool)) throw new IOException("BOT installed verification failed");
            }
            catch { if (File.Exists(target) && File.ReadAllBytes(target).SequenceEqual(after)) Atomic.Write(target, before); throw; }
        }
        var result = new { success = true, implementation = "C#", archive = target, backup, slots = Pool.Length, requested_names = Requested,
            names = Pool, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after), bytes = after.Length,
            game_started = false, production_save_modified = false, live_acceptance_pending = true };
        Atomic.Json(Path.Combine(root, "evidence", "bot-names-20261019-release.json"), result);
        return result;
    }
}
