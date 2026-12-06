using System.Buffers.Binary;

namespace BfoOffline;

internal sealed record ClientMemoryPlan(string Path, byte[] Before, byte[] After, ushort CharacteristicsBefore, ushort CharacteristicsAfter);

// BFOClient.exe is PE32/x86 and the shipped file is not large-address-aware.
// On x64 Windows this leaves the 32-bit process with a 2 GiB user VA ceiling.
// Enabling IMAGE_FILE_LARGE_ADDRESS_AWARE raises that ceiling to 4 GiB without
// changing code or data sections. Keep the original as a hash-addressed backup.
internal static class LargeAddressAwarePatch
{
    private const ushort LargeAddressAware = 0x0020;

    public static byte[] PatchImage(byte[] before)
    {
        var pe = new PeImage(before);
        if (pe.Machine != 0x014C || pe.Read16(pe.ChecksumOffset - 64) != 0x010B)
            throw new InvalidDataException("BFOClient must be a 32-bit PE32 executable.");
        ushort flags = pe.Characteristics;
        if ((flags & 0x0002) == 0 || (flags & 0x2000) != 0)
            throw new InvalidDataException("BFOClient PE flags do not describe an executable image.");
        if ((flags & LargeAddressAware) != 0) return (byte[])before.Clone();

        byte[] after = (byte[])before.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(after.AsSpan(pe.CoffCharacteristicsOffset), (ushort)(flags | LargeAddressAware));
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(pe.ChecksumOffset), pe.Checksum(after));
        return after;
    }

    public static ClientMemoryPlan Prepare(string path)
    {
        string full = Path.GetFullPath(path);
        for (FileSystemInfo? item = new FileInfo(full); item != null; item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("BFOClient 必须位于单机版私有目录：" + full);
        byte[] before = File.ReadAllBytes(full);
        var pe = new PeImage(before);
        ushort oldFlags = pe.Characteristics;
        byte[] after = PatchImage(before);
        ushort newFlags = new PeImage(after).Characteristics;
        return new(full, before, after, oldFlags, newFlags);
    }

    public static object Install(string root)
    {
        var plan = Prepare(Path.Combine(root, "runtime", "BFOClient.exe"));
        string? backup = null;
        if (!plan.Before.SequenceEqual(plan.After))
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "BFOClient.exe." + Atomic.Hash(plan.Before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, plan.Before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(plan.Before)) throw new IOException("BFOClient 原始备份校验失败。");
            Atomic.Write(plan.Path, plan.After);
        }

        var applied = Prepare(plan.Path);
        if (!applied.Before.SequenceEqual(applied.After))
        {
            if (backup != null) Atomic.Write(plan.Path, plan.Before);
            throw new IOException("BFOClient 大地址感知标记写入后复验失败。");
        }
        return new { success = true, changed = !plan.Before.SequenceEqual(plan.After), backup, original_sha256 = Atomic.Hash(plan.Before), installed_sha256 = Atomic.Hash(applied.Before), large_address_aware = (applied.CharacteristicsBefore & LargeAddressAware) != 0, characteristics = $"0x{applied.CharacteristicsBefore:x4}", checksum_valid = new PeImage(applied.Before).Read32(new PeImage(applied.Before).ChecksumOffset) == new PeImage(applied.Before).Checksum(applied.Before), game_started = false, service_started = false, save_modified = false, display_settings_modified = false };
    }

    public static object Describe(ClientMemoryPlan plan) => new
    {
        path = plan.Path,
        before_sha256 = Atomic.Hash(plan.Before),
        after_sha256 = Atomic.Hash(plan.After),
        already_enabled = (plan.CharacteristicsBefore & LargeAddressAware) != 0,
        large_address_aware = (plan.CharacteristicsAfter & LargeAddressAware) != 0,
        characteristics_before = $"0x{plan.CharacteristicsBefore:x4}",
        characteristics_after = $"0x{plan.CharacteristicsAfter:x4}",
        file_changed = !plan.Before.SequenceEqual(plan.After),
        checksum_valid = new PeImage(plan.After).Read32(new PeImage(plan.After).ChecksumOffset) == new PeImage(plan.After).Checksum(plan.After)
    };
}
