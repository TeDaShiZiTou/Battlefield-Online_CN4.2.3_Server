using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace BfoOffline;

// Upgrades both BoneArray skinned-mesh HLSL effect streams inside
// runtime/mods/bfo/shaders.vfs from `compile vs_1_1` to `compile vs_2_0`,
// and fixes alpha-test cutout rendering in `rashadersm.fx`.
//
// Why:
//   1. mBoneArray[52] occupies c0..c155 (followed by mWorldViewProj at c156..c159
//      and mWorld at c160..c162). Under `vs_1_1` (96-constant spec), the three
//      female full-set meshes with 44-bone rigs (cok_aa_fem_brown, cok_aa_fem_purple,
//      cok_aa_fem_red) exceed the register ceiling. `vs_2_0` preserves identical
//      register assignments, compiles cleanly with d3dx9_29.dll, and unlocks 256
//      vertex constants on both DX9 and DXVK.
//   2. `rashadersm.fx` (runtime shader for SkinnedMesh via RaShaderSM.mfx) sets
//      `AlphaTestEnable = (AlphaTest);` and `AlphaRef = (AlphaTestRef);` WITHOUT
//      `AlphaFunc = GREATER;`, while `rashadersmcommon.fx` initializes
//      `int AlphaTestRef = 0;`. Without `AlphaFunc = GREATER;` and `AlphaRef = 127;`,
//      alpha-tested female hair cards render opaque black rectangular borders across
//      the face. Stale cached `rashadersm*.cfx` files under `runtime/caches/shaders`
//      are cleared whenever `shaders.vfs` is updated so D3D9/DXVK recompiles them.
//
// All streams keep their EXACT uncompressed byte lengths and recompress with
// SharpZipLib level-9 RFC1950 inside their original EAFS allocations.
internal static class SkinnedMeshShaderPatch
{
    internal readonly record struct StreamSpec(string Name, int Offset, int Allocation, int RawSize, int Vs11Count);

    internal static readonly StreamSpec[] Streams =
    [
        new("SkinnedMesh.fx", 0x1DD43, 0x1F938 - 0x1DD43, 65297, 40),
        new("SkinnedMesh_MRT.fx", 0x2004C, 0x20BC0 - 0x2004C, 23135, 12),
    ];

    internal static readonly StreamSpec RaShaderSm = new("rashadersm.fx", 0x16B0F, 3912, 13786, 0);
    private const string RaSmShippedRef = "\t\tAlphaRef\t\t\t= (AlphaTestRef);\r\n";
    private const string RaSmV1Ref = "\t\tAlphaRef=127;AlphaFunc=GREATER;\r\n";
    private const string RaSmV2Ref = "\t\tAlphaRef=127;AlphaFunc=GREATER;CullMode=(CullMode);\r\n";
    // Length deltas vs shipped: V1 = +3 bytes (80 -> 77), V2 = +23 bytes (80 -> 57).
    private const string RaSmDeadShipped = "//tl: please leave this debug stuff in until we got a mail reply from microsoft.";
    private static readonly string RaSmDeadV1 = "//" + new string(' ', 75);
    private static readonly string RaSmDeadV2 = "//" + new string(' ', 55);

    // Expose CullMode in rashadersm.mfx InstanceParametersBase[] so per-material
    // CullMode=1 (D3DCULL_NONE) set by BFO.RendDX9.dll when mat+0x1BF==1 actually
    // reaches the HLSL pass for alpha-tested single-sided hair cards.
    // Exact byte replacement inside dead comment lines 60-61 (42 -> 42 bytes).
    internal static readonly StreamSpec RaShaderSmMfx = new("rashadersm.mfx", 0x17A57, 1229, 3954, 0);
    private const string RaSmMfxOld = "//\t\"AlphaBlendEnable\",\r\n//\t\"DepthWrite\",\r\n";
    private static readonly string RaSmMfxNew = "\t\"CullMode\",\r\n//" + new string(' ', 24) + "\r\n";

    internal const int ExpectedArchiveLength = 216360;

    private static byte[] Decompress(byte[] archive, StreamSpec spec)
    {
        if (archive.Length != ExpectedArchiveLength || spec.Offset < 0 || spec.Offset + spec.Allocation > archive.Length)
            throw new InvalidDataException($"unexpected shaders.vfs layout for {spec.Name}");
        using var input = new MemoryStream(archive, spec.Offset, spec.Allocation, false);
        using var zip = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zip.CopyTo(output);
        if (output.Length != spec.RawSize)
            throw new InvalidDataException($"unexpected uncompressed size for {spec.Name}: {output.Length}");
        return output.ToArray();
    }

    private static byte[] CompressLevel9(byte[] raw)
    {
        var zip = new Deflater(9, false);
        zip.SetInput(raw);
        zip.Finish();
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        while (!zip.IsFinished)
        {
            int n = zip.Deflate(buffer);
            if (n <= 0) throw new InvalidDataException("shader compressor stalled");
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }

    internal static bool VerifyStreamCounts(byte[] archive, bool expectedVs11)
    {
        if (archive.Length != ExpectedArchiveLength) return false;
        foreach (var spec in Streams)
        {
            string text = Encoding.ASCII.GetString(Decompress(archive, spec));
            int v11 = Regex.Matches(text, "compile vs_1_1").Count;
            int v20 = Regex.Matches(text, "compile vs_2_0").Count;
            if (expectedVs11)
            {
                if (v11 != spec.Vs11Count || v20 != 0) return false;
            }
            else
            {
                if (v11 != 0 || v20 != spec.Vs11Count) return false;
            }
        }
        return true;
    }

    internal static bool VerifyRaShaderSm(byte[] archive, bool expectedPatched)
    {
        if (archive.Length != ExpectedArchiveLength) return false;
        string text = Encoding.ASCII.GetString(Decompress(archive, RaShaderSm));
        string mfx = Encoding.ASCII.GetString(Decompress(archive, RaShaderSmMfx));
        if (expectedPatched)
            return text.Contains(RaSmV2Ref, StringComparison.Ordinal)
                && !text.Contains(RaSmShippedRef, StringComparison.Ordinal)
                && text.Contains(RaSmDeadV2, StringComparison.Ordinal)
                && mfx.Contains(RaSmMfxNew, StringComparison.Ordinal)
                && !mfx.Contains(RaSmMfxOld, StringComparison.Ordinal);
        return text.Contains(RaSmShippedRef, StringComparison.Ordinal)
            && !text.Contains(RaSmV2Ref, StringComparison.Ordinal)
            && !text.Contains(RaSmV1Ref, StringComparison.Ordinal)
            && text.Contains(RaSmDeadShipped, StringComparison.Ordinal)
            && mfx.Contains(RaSmMfxOld, StringComparison.Ordinal)
            && !mfx.Contains(RaSmMfxNew, StringComparison.Ordinal);
    }

    internal static bool IsInstalled(byte[] archive) =>
        VerifyStreamCounts(archive, expectedVs11: false) && VerifyRaShaderSm(archive, expectedPatched: true);

    internal static byte[] Patch(byte[] before, bool install = true)
    {
        if (before.Length != ExpectedArchiveLength)
            throw new InvalidDataException($"unexpected shaders.vfs length: {before.Length}");

        string from = install ? "compile vs_1_1" : "compile vs_2_0";
        string to = install ? "compile vs_2_0" : "compile vs_1_1";

        byte[] after = (byte[])before.Clone();
        bool changed = false;
        foreach (var spec in Streams)
        {
            byte[] raw = Decompress(before, spec);
            string text = Encoding.ASCII.GetString(raw);
            int haveFrom = Regex.Matches(text, from).Count;
            int haveTo = Regex.Matches(text, to).Count;
            if (haveFrom == 0 && haveTo == spec.Vs11Count) continue;
            if (haveFrom != spec.Vs11Count || haveTo != 0)
                throw new InvalidDataException($"unexpected shader target counts in {spec.Name}: {from}={haveFrom}, {to}={haveTo}");

            string replaced = text.Replace(from, to);
            byte[] rawAfter = Encoding.ASCII.GetBytes(replaced);
            if (rawAfter.Length != spec.RawSize)
                throw new InvalidDataException($"shader length changed for {spec.Name}");

            byte[] packed = CompressLevel9(rawAfter);
            if (packed.Length > spec.Allocation)
                throw new InvalidDataException($"compressed {spec.Name} exceeds EAFS slot: {packed.Length} > {spec.Allocation}");

            Array.Clear(after, spec.Offset, spec.Allocation);
            packed.CopyTo(after, spec.Offset);
            if (!Decompress(after, spec).SequenceEqual(rawAfter))
                throw new InvalidDataException($"shader roundtrip failed for {spec.Name}");
            changed = true;
        }

        // Patch or restore AlphaRef + AlphaFunc + CullMode in rashadersm.fx
        byte[] rsmRaw = Decompress(before, RaShaderSm);
        string rsmText = Encoding.ASCII.GetString(rsmRaw);
        string rsmTargetText;
        if (install)
        {
            if (rsmText.Contains(RaSmV2Ref, StringComparison.Ordinal) && rsmText.Contains(RaSmDeadV2, StringComparison.Ordinal))
                rsmTargetText = rsmText;
            else if (rsmText.Contains(RaSmV1Ref, StringComparison.Ordinal) && rsmText.Contains(RaSmDeadV1, StringComparison.Ordinal))
                rsmTargetText = rsmText.Replace(RaSmV1Ref, RaSmV2Ref).Replace(RaSmDeadV1, RaSmDeadV2);
            else if (rsmText.Contains(RaSmShippedRef, StringComparison.Ordinal) && rsmText.Contains(RaSmDeadShipped, StringComparison.Ordinal))
                rsmTargetText = rsmText.Replace(RaSmShippedRef, RaSmV2Ref).Replace(RaSmDeadShipped, RaSmDeadV2);
            else
                throw new InvalidDataException("unexpected rashadersm.fx alpha-test state");
        }
        else
        {
            if (rsmText.Contains(RaSmShippedRef, StringComparison.Ordinal) && rsmText.Contains(RaSmDeadShipped, StringComparison.Ordinal))
                rsmTargetText = rsmText;
            else if (rsmText.Contains(RaSmV2Ref, StringComparison.Ordinal) && rsmText.Contains(RaSmDeadV2, StringComparison.Ordinal))
                rsmTargetText = rsmText.Replace(RaSmV2Ref, RaSmShippedRef).Replace(RaSmDeadV2, RaSmDeadShipped);
            else if (rsmText.Contains(RaSmV1Ref, StringComparison.Ordinal) && rsmText.Contains(RaSmDeadV1, StringComparison.Ordinal))
                rsmTargetText = rsmText.Replace(RaSmV1Ref, RaSmShippedRef).Replace(RaSmDeadV1, RaSmDeadShipped);
            else
                throw new InvalidDataException("unexpected rashadersm.fx alpha-test state");
        }
        if (rsmTargetText != rsmText)
        {
            byte[] rsmAfter = Encoding.ASCII.GetBytes(rsmTargetText);
            if (rsmAfter.Length != RaShaderSm.RawSize)
                throw new InvalidDataException($"rashadersm.fx length changed: {rsmAfter.Length} != {RaShaderSm.RawSize}");
            byte[] packed = CompressLevel9(rsmAfter);
            if (packed.Length > RaShaderSm.Allocation)
                throw new InvalidDataException($"compressed rashadersm.fx exceeds EAFS slot: {packed.Length} > {RaShaderSm.Allocation}");
            Array.Clear(after, RaShaderSm.Offset, RaShaderSm.Allocation);
            packed.CopyTo(after, RaShaderSm.Offset);
            if (!Decompress(after, RaShaderSm).SequenceEqual(rsmAfter))
                throw new InvalidDataException("rashadersm.fx roundtrip failed");
            changed = true;
        }

        // Patch or restore CullMode instance parameter in rashadersm.mfx
        byte[] mfxRaw = Decompress(before, RaShaderSmMfx);
        string mfxText = Encoding.ASCII.GetString(mfxRaw);
        string mfxFrom = install ? RaSmMfxOld : RaSmMfxNew;
        string mfxTo = install ? RaSmMfxNew : RaSmMfxOld;
        if (!(mfxText.Contains(mfxTo, StringComparison.Ordinal) && !mfxText.Contains(mfxFrom, StringComparison.Ordinal)))
        {
            if (!mfxText.Contains(mfxFrom, StringComparison.Ordinal))
                throw new InvalidDataException("unexpected rashadersm.mfx CullMode state");
            byte[] mfxAfter = Encoding.ASCII.GetBytes(mfxText.Replace(mfxFrom, mfxTo));
            if (mfxAfter.Length != RaShaderSmMfx.RawSize)
                throw new InvalidDataException($"rashadersm.mfx length changed: {mfxAfter.Length} != {RaShaderSmMfx.RawSize}");
            byte[] packed = CompressLevel9(mfxAfter);
            if (packed.Length > RaShaderSmMfx.Allocation)
                throw new InvalidDataException($"compressed rashadersm.mfx exceeds EAFS slot: {packed.Length} > {RaShaderSmMfx.Allocation}");
            Array.Clear(after, RaShaderSmMfx.Offset, RaShaderSmMfx.Allocation);
            packed.CopyTo(after, RaShaderSmMfx.Offset);
            if (!Decompress(after, RaShaderSmMfx).SequenceEqual(mfxAfter))
                throw new InvalidDataException("rashadersm.mfx roundtrip failed");
            changed = true;
        }

        return changed ? after : (byte[])before.Clone();
    }

    internal static int ClearStaleShaderCache(string root, string shaderVfsPath, bool force = false)
    {
        string cacheRoot = Path.Combine(root, "runtime", "caches", "shaders");
        if (!Directory.Exists(cacheRoot)) return 0;
        DateTime vfsTime = File.Exists(shaderVfsPath) ? File.GetLastWriteTimeUtc(shaderVfsPath) : DateTime.UtcNow;
        int removed = 0;
        foreach (string cfx in Directory.EnumerateFiles(cacheRoot, "rashadersm*.cfx", SearchOption.AllDirectories))
        {
            if (force || File.GetLastWriteTimeUtc(cfx) < vfsTime)
            {
                try { File.Delete(cfx); removed++; }
                catch (IOException) { /* Best-effort cache invalidation while game is closed. */ }
            }
        }
        return removed;
    }

    internal static object Describe(byte[] archive) => new
    {
        installed = IsInstalled(archive),
        rashadersm_alpha_test_fix = VerifyRaShaderSm(archive, expectedPatched: true),
        streams = Streams.Select(s => new { name = s.Name, offset = $"0x{s.Offset:x}", allocation = s.Allocation, vs_targets = s.Vs11Count }).ToArray(),
    };

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新蒙皮着色器补丁。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "shaders.vfs"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("着色器资源必须位于单机版私有目录：" + path);
        byte[] before = File.ReadAllBytes(path), after = Patch(before, install);
        bool changed = !before.SequenceEqual(after);
        string? backup = null;
        if (changed)
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "shaders.vfs." + Atomic.Hash(before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("shaders.vfs 备份校验失败。");
            Atomic.Write(path, after);
        }
        int clearedCache = ClearStaleShaderCache(root, path, force: changed);
        return new { success = true, path, changed, cleared_cache_files = clearedCache, installed = IsInstalled(after), backup, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after) };
    }
}
