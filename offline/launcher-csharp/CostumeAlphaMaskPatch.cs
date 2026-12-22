using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace BfoOffline;

// Shared minimal EAFS v8 archive helpers (TEA key {1,2,4,8}, zlib flag 0x1000, TEA flag 0x100).
internal static class EafsArchive
{
    private static readonly uint[] TeaKey = [1u, 2u, 4u, 8u];

    internal readonly record struct Entry(
        string Name,
        int DirRecordOffset,
        uint Flags,
        uint DataOffset,
        uint UncompSize,
        uint CompSize);

    internal static void TeaDecrypt(byte[] buffer, int offset, int length)
    {
        for (int b = 0; b < length / 8; b++)
        {
            int p = offset + b * 8;
            uint v0 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(p, 4));
            uint v1 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(p + 4, 4));
            uint sum = 0xC6EF3720u;
            for (int r = 0; r < 32; r++)
            {
                v1 -= ((v0 << 4) + TeaKey[2]) ^ (v0 + sum) ^ ((v0 >> 5) + TeaKey[3]);
                v0 -= ((v1 << 4) + TeaKey[0]) ^ (v1 + sum) ^ ((v1 >> 5) + TeaKey[1]);
                sum += 0x61C88647u;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(p, 4), v0);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(p + 4, 4), v1);
        }
    }

    internal static void TeaEncrypt(byte[] buffer, int offset, int length)
    {
        for (int b = 0; b < length / 8; b++)
        {
            int p = offset + b * 8;
            uint v0 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(p, 4));
            uint v1 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(p + 4, 4));
            uint sum = 0u;
            for (int r = 0; r < 32; r++)
            {
                sum += 0x9E3779B9u;
                v0 += ((v1 << 4) + TeaKey[0]) ^ (v1 + sum) ^ ((v1 >> 5) + TeaKey[1]);
                v1 += ((v0 << 4) + TeaKey[2]) ^ (v0 + sum) ^ ((v0 >> 5) + TeaKey[3]);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(p, 4), v0);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(p + 4, 4), v1);
        }
    }

    internal static (uint Count, uint DirOffset, List<Entry> Entries) ReadDirectory(byte[] archive)
    {
        if (archive.Length < 0x1C || Encoding.ASCII.GetString(archive, 0, 4) != "EAFS")
            throw new InvalidDataException("invalid EAFS header");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(8, 4));
        if (version != 8)
            throw new InvalidDataException($"unsupported EAFS version: {version}");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(12, 4));
        uint dirOffset = BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(16, 4));
        if (dirOffset < 0x1C || dirOffset >= archive.Length)
            throw new InvalidDataException("invalid EAFS directory offset");

        var entries = new List<Entry>(checked((int)count));
        int pos = checked((int)dirOffset);
        for (uint i = 0; i < count; i++)
        {
            if (pos + 0x24 > archive.Length) throw new InvalidDataException("truncated EAFS directory record");
            int recOff = pos;
            byte[] rec = new byte[0x24];
            Buffer.BlockCopy(archive, pos, rec, 0, 0x24);
            TeaDecrypt(rec, 0, rec.Length);
            pos += 0x24;
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(0, 4));
            uint dataOff = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(4, 4));
            uint uncomp = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8, 4));
            uint comp = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(12, 4));
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(32, 4));
            if (nameLen > 1024 || pos + nameLen > archive.Length)
                throw new InvalidDataException("invalid EAFS entry name length");
            byte[] nameBuf = new byte[nameLen];
            Buffer.BlockCopy(archive, pos, nameBuf, 0, (int)nameLen);
            TeaDecrypt(nameBuf, 0, nameBuf.Length);
            pos += (int)nameLen;
            string name = Encoding.ASCII.GetString(nameBuf).TrimEnd('\0').Replace('\\', '/').ToLowerInvariant();
            entries.Add(new Entry(name, recOff, flags, dataOff, uncomp, comp));
        }
        return (count, dirOffset, entries);
    }

    internal static byte[] Extract(byte[] archive, Entry entry)
    {
        uint rawLen = (entry.Flags & 0x1000) != 0 ? entry.CompSize : entry.UncompSize;
        if (rawLen == 0) return [];
        if ((ulong)entry.DataOffset + rawLen > (ulong)archive.Length)
            throw new InvalidDataException($"EAFS entry out of bounds: {entry.Name}");
        byte[] raw = new byte[rawLen];
        Buffer.BlockCopy(archive, (int)entry.DataOffset, raw, 0, (int)rawLen);
        if ((entry.Flags & 0x100) != 0) TeaDecrypt(raw, 0, raw.Length);
        if ((entry.Flags & 0x1000) != 0)
        {
            using var ms = new MemoryStream(raw, 2, raw.Length - 2, false);
            using var ds = new DeflateStream(ms, CompressionMode.Decompress);
            using var output = new MemoryStream();
            ds.CopyTo(output);
            if (output.Length != entry.UncompSize)
                throw new InvalidDataException($"EAFS size mismatch for {entry.Name}: {output.Length} != {entry.UncompSize}");
            return output.ToArray();
        }
        return raw;
    }

    internal static byte[] CompressZlibLevel9(byte[] raw)
    {
        var deflater = new Deflater(9, false);
        deflater.SetInput(raw);
        deflater.Finish();
        using var output = new MemoryStream();
        byte[] buffer = new byte[16384];
        while (!deflater.IsFinished)
        {
            int n = deflater.Deflate(buffer);
            if (n <= 0) throw new InvalidDataException("zlib compressor stalled");
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }

    internal static void UpdateRecord(byte[] archive, Entry entry, uint newOffset, uint newUncomp, uint newComp, uint? newFlags = null)
    {
        byte[] rec = new byte[0x24];
        Buffer.BlockCopy(archive, entry.DirRecordOffset, rec, 0, 0x24);
        TeaDecrypt(rec, 0, 0x24);
        if (newFlags.HasValue) BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(0, 4), newFlags.Value);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(4, 4), newOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(8, 4), newUncomp);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(12, 4), newComp);
        TeaEncrypt(rec, 0, 0x24);
        Buffer.BlockCopy(rec, 0, archive, entry.DirRecordOffset, 0x24);
    }

    // Rebuilds an EAFS v8 archive with additional or replaced entries cleanly.
    // Preserves every untouched entry's exact raw payload bytes and directory metadata (including FILETIME).
    internal static byte[] RebuildWithReplacements(byte[] before, Dictionary<string, byte[]> replacements, Dictionary<string, byte[]> additions)
    {
        var (_, dirOffset, entries) = ReadDirectory(before);
        var byName = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in replacements) byName[kv.Key.Replace('\\', '/').ToLowerInvariant()] = kv.Value;

        var rawPayloads = new List<(byte[] Rec, byte[] NameBuf, byte[] Payload)>(entries.Count + additions.Count);
        foreach (var e in entries)
        {
            byte[] rec = new byte[0x24];
            Buffer.BlockCopy(before, e.DirRecordOffset, rec, 0, 0x24);
            TeaDecrypt(rec, 0, 0x24);
            uint nlen = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(32, 4));
            byte[] nbuf = new byte[nlen];
            Buffer.BlockCopy(before, e.DirRecordOffset + 0x24, nbuf, 0, (int)nlen);

            if (byName.TryGetValue(e.Name, out byte[]? newUncomp))
            {
                byte[] packed = CompressZlibLevel9(newUncomp);
                BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(0, 4), 0x1000u);
                BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(8, 4), checked((uint)newUncomp.Length));
                BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(12, 4), checked((uint)packed.Length));
                rawPayloads.Add((rec, nbuf, packed));
            }
            else
            {
                uint rawLen = (e.Flags & 0x1000) != 0 ? e.CompSize : e.UncompSize;
                byte[] payload = new byte[rawLen];
                Buffer.BlockCopy(before, (int)e.DataOffset, payload, 0, (int)rawLen);
                rawPayloads.Add((rec, nbuf, payload));
            }
        }

        var existingNames = new HashSet<string>(entries.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var kv in additions)
        {
            string norm = kv.Key.Replace('\\', '/').ToLowerInvariant();
            if (existingNames.Contains(norm)) continue;
            byte[] uncomp = kv.Value;
            byte[] packed = CompressZlibLevel9(uncomp);
            byte[] rec = new byte[0x24];
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(0, 4), 0x1000u);
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(8, 4), checked((uint)uncomp.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(12, 4), checked((uint)packed.Length));
            // Match EAFS typical null-terminated ASCII path length stored in directory.
            byte[] nbuf = Encoding.ASCII.GetBytes(norm);
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(32, 4), checked((uint)nbuf.Length));
            TeaEncrypt(nbuf, 0, nbuf.Length);
            rawPayloads.Add((rec, nbuf, packed));
            existingNames.Add(norm);
        }

        long dataCursor = 0x1C;
        foreach (var item in rawPayloads) dataCursor += item.Payload.Length;
        long dirSize = 0;
        foreach (var item in rawPayloads) dirSize += 0x24 + item.NameBuf.Length;

        byte[] output = new byte[checked(dataCursor + dirSize)];
        Buffer.BlockCopy(before, 0, output, 0, 0x1C);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), checked((uint)rawPayloads.Count));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16, 4), checked((uint)dataCursor));

        int writeData = 0x1C;
        int writeDir = checked((int)dataCursor);
        foreach (var (rec, nbuf, payload) in rawPayloads)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(4, 4), checked((uint)writeData));
            Buffer.BlockCopy(payload, 0, output, writeData, payload.Length);
            writeData += payload.Length;

            byte[] encRec = (byte[])rec.Clone();
            TeaEncrypt(encRec, 0, 0x24);
            Buffer.BlockCopy(encRec, 0, output, writeDir, 0x24);
            writeDir += 0x24;
            Buffer.BlockCopy(nbuf, 0, output, writeDir, nbuf.Length);
            writeDir += nbuf.Length;
        }
        return output;
    }
}

// Punches DXT1 1-bit alpha cutouts (alpha=0) strictly inside the hair-card
// UV rectangles of textures/fem_lina_head_c.dds and textures/fem_sasa_head_c.dds
// inside runtime/mods/bfo/objects/costumes.vfs, and rebuilds all 9 mip levels
// with alpha-weighted RGB box filtering so black borders never return at distance.
//
// Why: brown_head_c.dds, purple_head_c.dds, and red_head_c.dds already carry DXT1
// punch-through alpha=0 masks (fixed by AlphaFunc=GREATER + AlphaRef=127 in
// rashadersm.fx), whereas fem_lina_head_c.dds and fem_sasa_head_c.dds were shipped
// with a0=0 and dark RGB (~8,8,8) hair-card borders. Face, eyes, pupils, lashes,
// lips, and eyeball/teeth UV regions stay bit-exact untouched.
internal static class CostumeAlphaMaskPatch
{
    internal readonly record struct Rect(int X0, int Y0, int X1, int Y1);
    internal readonly record struct HeadMaskSpec(string EntryName, int ExpectedSize, int Width, int Height, int MipCount, Rect[] HairRects);

    private const int DarkThreshold = 28;

    internal static readonly HeadMaskSpec[] Specs =
    [
        new("textures/fem_lina_head_c.dds", 43832, 256, 256, 9,
        [
            new(196, 0, 256, 174),
            new(142, 166, 256, 256),
            new(44, 178, 142, 256),
        ]),
        new("textures/fem_sasa_head_c.dds", 43832, 256, 256, 9,
        [
            new(196, 0, 256, 178),
            new(196, 176, 256, 256),
            new(44, 168, 198, 256),
        ]),
    ];

    private static void Rgb565(ushort c, out int r, out int g, out int b)
    {
        r = ((c >> 11) & 31) * 255 / 31;
        g = ((c >> 5) & 63) * 255 / 63;
        b = (c & 31) * 255 / 31;
    }

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

    private static ushort Pack565(int r, int g, int b)
    {
        int r5 = Clamp((r * 31 + 127) / 255, 0, 31);
        int g6 = Clamp((g * 63 + 127) / 255, 0, 63);
        int b5 = Clamp((b * 31 + 127) / 255, 0, 31);
        return (ushort)((r5 << 11) | (g6 << 5) | b5);
    }

    internal static byte[] DecodeDxt1Mip(byte[] dds, int dataOffset, int w, int h)
    {
        byte[] rgba = new byte[w * h * 4];
        int bx = Math.Max(1, (w + 3) / 4), by = Math.Max(1, (h + 3) / 4);
        int p = dataOffset;
        Span<int> r = stackalloc int[4], g = stackalloc int[4], b = stackalloc int[4], a = stackalloc int[4];
        for (int y = 0; y < by; y++)
        {
            for (int x = 0; x < bx; x++)
            {
                ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(dds.AsSpan(p, 2));
                ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(dds.AsSpan(p + 2, 2));
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(p + 4, 4));
                p += 8;
                Rgb565(c0, out r[0], out g[0], out b[0]);
                Rgb565(c1, out r[1], out g[1], out b[1]);
                a[0] = a[1] = a[2] = 255;
                if (c0 > c1)
                {
                    r[2] = (2 * r[0] + r[1]) / 3; g[2] = (2 * g[0] + g[1]) / 3; b[2] = (2 * b[0] + b[1]) / 3;
                    r[3] = (r[0] + 2 * r[1]) / 3; g[3] = (g[0] + 2 * g[1]) / 3; b[3] = (b[0] + 2 * b[1]) / 3;
                    a[3] = 255;
                }
                else
                {
                    r[2] = (r[0] + r[1]) / 2; g[2] = (g[0] + g[1]) / 2; b[2] = (b[0] + b[1]) / 2;
                    r[3] = g[3] = b[3] = 0;
                    a[3] = 0;
                }
                for (int py = 0; py < 4; py++)
                {
                    int yy = y * 4 + py;
                    if (yy >= h) continue;
                    for (int px = 0; px < 4; px++)
                    {
                        int xx = x * 4 + px;
                        if (xx >= w) continue;
                        int idx = (int)((bits >> (2 * (py * 4 + px))) & 3);
                        int o = (yy * w + xx) * 4;
                        rgba[o] = (byte)r[idx];
                        rgba[o + 1] = (byte)g[idx];
                        rgba[o + 2] = (byte)b[idx];
                        rgba[o + 3] = (byte)a[idx];
                    }
                }
            }
        }
        return rgba;
    }

    private static void EncodeDxt1Block(byte[] rgba, int w, int h, int bx, int by, byte[] dst, int dstOff)
    {
        Span<int> rs = stackalloc int[16], gs = stackalloc int[16], bs = stackalloc int[16];
        Span<bool> trans = stackalloc bool[16];
        int opqCount = 0;
        for (int py = 0; py < 4; py++)
        {
            for (int px = 0; px < 4; px++)
            {
                int xx = Math.Min(w - 1, bx * 4 + px), yy = Math.Min(h - 1, by * 4 + py);
                int i = py * 4 + px, o = (yy * w + xx) * 4;
                rs[i] = rgba[o]; gs[i] = rgba[o + 1]; bs[i] = rgba[o + 2];
                trans[i] = rgba[o + 3] < 128;
                if (!trans[i]) opqCount++;
            }
        }
        if (opqCount == 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(dstOff, 4), 0u);
            BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(dstOff + 4, 4), 0xFFFFFFFFu);
            return;
        }
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        for (int i = 0; i < 16; i++)
        {
            if (trans[i]) continue;
            if (rs[i] < minR) minR = rs[i]; if (rs[i] > maxR) maxR = rs[i];
            if (gs[i] < minG) minG = gs[i]; if (gs[i] > maxG) maxG = gs[i];
            if (bs[i] < minB) minB = bs[i]; if (bs[i] > maxB) maxB = bs[i];
        }
        int dr = maxR - minR, dg = maxG - minG, db = maxB - minB;
        int e0 = 0, e1 = 0, bestMin = int.MaxValue, bestMax = int.MinValue;
        for (int i = 0; i < 16; i++)
        {
            if (trans[i]) continue;
            int val = (dg >= dr && dg >= db) ? gs[i] : (dr >= db ? rs[i] : bs[i]);
            if (val < bestMin) { bestMin = val; e0 = i; }
            if (val > bestMax) { bestMax = val; e1 = i; }
        }
        ushort c0 = Pack565(rs[e1], gs[e1], bs[e1]);
        ushort c1 = Pack565(rs[e0], gs[e0], bs[e0]);
        if (opqCount < 16)
        {
            if (c0 > c1) (c0, c1) = (c1, c0);
        }
        else
        {
            if (c0 < c1) (c0, c1) = (c1, c0);
        }
        Span<int> pr = stackalloc int[4], pg = stackalloc int[4], pb = stackalloc int[4];
        Rgb565(c0, out pr[0], out pg[0], out pb[0]);
        Rgb565(c1, out pr[1], out pg[1], out pb[1]);
        int nCols = (c0 > c1) ? 4 : 3;
        if (c0 > c1)
        {
            pr[2] = (2 * pr[0] + pr[1]) / 3; pg[2] = (2 * pg[0] + pg[1]) / 3; pb[2] = (2 * pb[0] + pb[1]) / 3;
            pr[3] = (pr[0] + 2 * pr[1]) / 3; pg[3] = (pg[0] + 2 * pg[1]) / 3; pb[3] = (pb[0] + 2 * pb[1]) / 3;
        }
        else
        {
            pr[2] = (pr[0] + pr[1]) / 2; pg[2] = (pg[0] + pg[1]) / 2; pb[2] = (pb[0] + pb[1]) / 2;
        }
        uint bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int bestIdx = 3;
            if (!trans[i])
            {
                int bestErr = int.MaxValue;
                for (int k = 0; k < nCols; k++)
                {
                    int er = rs[i] - pr[k], eg = gs[i] - pg[k], eb = bs[i] - pb[k];
                    int err = er * er * 2 + eg * eg * 4 + eb * eb;
                    if (err < bestErr) { bestErr = err; bestIdx = k; }
                }
            }
            bits |= ((uint)bestIdx) << (i * 2);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(dstOff, 2), c0);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(dstOff + 2, 2), c1);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(dstOff + 4, 4), bits);
    }

    private static bool InAnyRect(int x, int y, Rect[] rects)
    {
        foreach (var r in rects)
            if (x >= r.X0 && x < r.X1 && y >= r.Y0 && y < r.Y1) return true;
        return false;
    }

    internal static (int Alpha0InRects, int Alpha0OutsideRects, int DarkOpaqueInRects) InspectStats(byte[] dds, HeadMaskSpec spec)
    {
        int h = BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(12, 4));
        int w = BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(16, 4));
        int mips = BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(28, 4));
        if (dds.Length != spec.ExpectedSize || w != spec.Width || h != spec.Height || mips != spec.MipCount
            || Encoding.ASCII.GetString(dds, 84, 4) != "DXT1")
            throw new InvalidDataException($"unexpected DDS layout for {spec.EntryName}");

        byte[] rgba = DecodeDxt1Mip(dds, 128, w, h);
        int a0In = 0, a0Out = 0, darkOpqIn = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                bool inside = InAnyRect(x, y, spec.HairRects);
                if (rgba[o + 3] < 128)
                {
                    if (inside) a0In++;
                    else a0Out++;
                }
                else if (inside && rgba[o] <= DarkThreshold && rgba[o + 1] <= DarkThreshold && rgba[o + 2] <= DarkThreshold)
                {
                    darkOpqIn++;
                }
            }
        }
        return (a0In, a0Out, darkOpqIn);
    }

    internal static byte[] PatchDds(byte[] origDds, HeadMaskSpec spec, out int punched)
    {
        byte[] outDds = (byte[])origDds.Clone();
        byte[] rgba = DecodeDxt1Mip(origDds, 128, spec.Width, spec.Height);
        int bw = spec.Width / 4, bh = spec.Height / 4;
        bool[] touched = new bool[bw * bh];
        punched = 0;
        for (int y = 0; y < spec.Height; y++)
        {
            for (int x = 0; x < spec.Width; x++)
            {
                if (!InAnyRect(x, y, spec.HairRects)) continue;
                int o = (y * spec.Width + x) * 4;
                if (rgba[o + 3] >= 128 && rgba[o] <= DarkThreshold && rgba[o + 1] <= DarkThreshold && rgba[o + 2] <= DarkThreshold)
                {
                    rgba[o] = rgba[o + 1] = rgba[o + 2] = rgba[o + 3] = 0;
                    touched[(y / 4) * bw + (x / 4)] = true;
                    punched++;
                }
            }
        }
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
                if (touched[by * bw + bx])
                    EncodeDxt1Block(rgba, spec.Width, spec.Height, bx, by, outDds, 128 + (by * bw + bx) * 8);

        // Rebuild mips 1..8 with alpha-weighted box filtering so black background never bleeds in.
        byte[] prev = DecodeDxt1Mip(outDds, 128, spec.Width, spec.Height);
        int pw = spec.Width, ph = spec.Height;
        int mipOff = 128 + Math.Max(1, pw / 4) * Math.Max(1, ph / 4) * 8;
        for (int m = 1; m < spec.MipCount; m++)
        {
            int nw = Math.Max(1, pw / 2), nh = Math.Max(1, ph / 2);
            byte[] next = new byte[nw * nh * 4];
            for (int ny = 0; ny < nh; ny++)
            {
                for (int nx = 0; nx < nw; nx++)
                {
                    int sr = 0, sg = 0, sb = 0, opq = 0, tot = 0;
                    for (int dy = 0; dy < 2; dy++)
                    {
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int sx = Math.Min(pw - 1, nx * 2 + dx), sy = Math.Min(ph - 1, ny * 2 + dy);
                            int o = (sy * pw + sx) * 4;
                            tot++;
                            if (prev[o + 3] >= 128) { sr += prev[o]; sg += prev[o + 1]; sb += prev[o + 2]; opq++; }
                        }
                    }
                    int no = (ny * nw + nx) * 4;
                    if (opq * 2 >= tot)
                    {
                        next[no] = (byte)(sr / opq);
                        next[no + 1] = (byte)(sg / opq);
                        next[no + 2] = (byte)(sb / opq);
                        next[no + 3] = 255;
                    }
                }
            }
            int nbx = Math.Max(1, (nw + 3) / 4), nby = Math.Max(1, (nh + 3) / 4);
            for (int by = 0; by < nby; by++)
                for (int bx = 0; bx < nbx; bx++)
                    EncodeDxt1Block(next, nw, nh, bx, by, outDds, mipOff + (by * nbx + bx) * 8);
            mipOff += nbx * nby * 8;
            prev = next; pw = nw; ph = nh;
        }
        return outDds;
    }

    internal static bool IsInstalled(byte[] archive)
    {
        var (_, _, entries) = EafsArchive.ReadDirectory(archive);
        foreach (var spec in Specs)
        {
            var entry = entries.FirstOrDefault(e => e.Name == spec.EntryName);
            if (string.IsNullOrEmpty(entry.Name)) return false;
            byte[] dds = EafsArchive.Extract(archive, entry);
            var (a0In, a0Out, darkOpqIn) = InspectStats(dds, spec);
            if (a0In == 0 || darkOpqIn != 0) return false;
            // Outside pixels may remain opaque (never punched outside the hair-card rects).
            _ = a0Out;
        }
        return true;
    }

    internal static byte[] Patch(byte[] before)
    {
        var (_, _, entries) = EafsArchive.ReadDirectory(before);
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        bool inPlaceAll = true;
        var inPlaceWork = new List<(EafsArchive.Entry Entry, byte[] Packed)>();

        foreach (var spec in Specs)
        {
            var entry = entries.FirstOrDefault(e => e.Name == spec.EntryName);
            if (string.IsNullOrEmpty(entry.Name))
                throw new InvalidDataException($"missing texture in costumes.vfs: {spec.EntryName}");
            byte[] dds = EafsArchive.Extract(before, entry);
            var (a0In, _, darkOpqIn) = InspectStats(dds, spec);
            if (a0In > 0 && darkOpqIn == 0) continue;

            byte[] patchedDds = PatchDds(dds, spec, out int punched);
            if (punched == 0) continue;
            byte[] packed = EafsArchive.CompressZlibLevel9(patchedDds);
            replacements[spec.EntryName] = patchedDds;
            if ((entry.Flags & 0x1000) == 0 || (entry.Flags & 0x100) != 0 || packed.Length > entry.CompSize)
                inPlaceAll = false;
            else
                inPlaceWork.Add((entry, packed));
        }

        if (replacements.Count == 0) return (byte[])before.Clone();
        if (!inPlaceAll)
            return EafsArchive.RebuildWithReplacements(before, replacements, new Dictionary<string, byte[]>());

        byte[] after = (byte[])before.Clone();
        foreach (var (entry, packed) in inPlaceWork)
        {
            Array.Clear(after, (int)entry.DataOffset, (int)entry.CompSize);
            packed.CopyTo(after, (int)entry.DataOffset);
            EafsArchive.UpdateRecord(after, entry, entry.DataOffset, entry.UncompSize, checked((uint)packed.Length));
        }
        return after;
    }

    internal static object Describe(byte[] archive)
    {
        var (_, _, entries) = EafsArchive.ReadDirectory(archive);
        var items = new List<object>();
        bool allInstalled = true;
        foreach (var spec in Specs)
        {
            var entry = entries.FirstOrDefault(e => e.Name == spec.EntryName);
            if (string.IsNullOrEmpty(entry.Name)) { allInstalled = false; continue; }
            byte[] dds = EafsArchive.Extract(archive, entry);
            var (a0In, a0Out, darkOpqIn) = InspectStats(dds, spec);
            bool ok = a0In > 0 && darkOpqIn == 0;
            if (!ok) allInstalled = false;
            items.Add(new { name = spec.EntryName, a0_in_rects = a0In, a0_outside_rects = a0Out, dark_opaque_in_rects = darkOpqIn, comp_size = entry.CompSize, installed = ok });
        }
        return new { installed = allInstalled, threshold = DarkThreshold, textures = items };
    }

    internal static object Install(string root)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新女角头部透明通道补丁。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "objects", "costumes.vfs"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("角色资源必须位于单机版私有目录：" + path);
        byte[] before = File.ReadAllBytes(path), after = Patch(before);
        bool changed = !before.SequenceEqual(after);
        string? backup = null;
        if (changed)
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "costumes.vfs." + Atomic.Hash(before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("costumes.vfs 备份校验失败。");
            Atomic.Write(path, after);
        }
        return new { success = true, path, changed, status = Describe(after), backup, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after) };
    }
}
