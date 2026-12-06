using System.Buffers.Binary;

namespace BfoOffline;

internal static class LargeAddressAwarePatchTests
{
    private static byte[] Pe32(ushort characteristics = 0x0102)
    {
        // Minimal, isolated PE32 fixture: DOS header + PE/COFF + 0xE0 optional header.
        var image = new byte[0x400];
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0), 0x5A4D);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x3C), 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x80), 0x00004550);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x84), 0x014C);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x86), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x94), 0x00E0);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x96), characteristics);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x98), 0x010B);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0xD4), 0x200); // SizeOfHeaders
        return image;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException("TEST FAILED: LAA " + message);
    }

    public static object Run()
    {
        const ushort LargeAddressAware = 0x0020;
        byte[] original = Pe32();
        byte[] patched = LargeAddressAwarePatch.PatchImage(original);
        var patchedPe = new PeImage(patched);
        Require((patchedPe.Characteristics & LargeAddressAware) != 0, "flag was not set");
        Require((patchedPe.Characteristics & 0x0102) == 0x0102, "unrelated COFF flags changed");
        Require(patchedPe.Read32(patchedPe.ChecksumOffset) == patchedPe.Checksum(patched), "checksum invalid");
        Require(LargeAddressAwarePatch.PatchImage(patched).SequenceEqual(patched), "not idempotent");
        Require(new PeImage(original).Characteristics == 0x0102, "source fixture changed in memory");

        bool rejectedDll = false;
        try { LargeAddressAwarePatch.PatchImage(Pe32(0x2102)); }
        catch (InvalidDataException) { rejectedDll = true; }
        Require(rejectedDll, "accepted a DLL instead of an executable");

        string temp = Path.Combine(Path.GetTempPath(), "bfo-laa-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string runtime = Path.Combine(temp, "runtime");
            Directory.CreateDirectory(runtime);
            File.WriteAllBytes(Path.Combine(runtime, "BFOClient.exe"), original);
            var first = LargeAddressAwarePatch.Install(temp);
            var installed = File.ReadAllBytes(Path.Combine(runtime, "BFOClient.exe"));
            var firstJson = System.Text.Json.JsonSerializer.Serialize(first);
            Require(firstJson.IndexOf("\"changed\":true", StringComparison.Ordinal) >= 0, "fixture install did not report change");
            Require((new PeImage(installed).Characteristics & LargeAddressAware) != 0, "fixture install did not persist the flag");
            string[] backups = Directory.GetFiles(Path.Combine(temp, "evidence", "launcher-feature-backups"), "BFOClient.exe.*.bak");
            Require(backups.Length == 1 && File.ReadAllBytes(backups[0]).SequenceEqual(original), "original backup mismatch");
            var secondJson = System.Text.Json.JsonSerializer.Serialize(LargeAddressAwarePatch.Install(temp));
            Require(secondJson.IndexOf("\"changed\":false", StringComparison.Ordinal) >= 0, "fixture install was not idempotent");
            Require(Directory.GetFiles(Path.Combine(temp, "evidence", "launcher-feature-backups")).Length == 1, "duplicate backup created");
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return new
        {
            success = true,
            scope = "synthetic PE32 fixture only; production game not started or changed",
            checks = new[] { "32-bit executable validation", "LARGE_ADDRESS_AWARE bit only", "PE checksum", "idempotence", "DLL rejection", "atomic installer and hash backup", "repeat-install idempotence" },
            game_started = false,
            production_files_modified = false
        };
    }
}
