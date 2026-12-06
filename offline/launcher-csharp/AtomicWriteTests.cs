namespace BfoOffline;

internal static class AtomicWriteTests
{
    public static object Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bfo-atomic-write-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string existing = Path.Combine(directory, "existing.cfg");
            byte[] first = System.Text.Encoding.UTF8.GetBytes("first\n");
            byte[] second = System.Text.Encoding.UTF8.GetBytes("second\n");
            Atomic.Write(existing, first);
            if (!File.ReadAllBytes(existing).SequenceEqual(first)) throw new InvalidDataException("new-file write mismatch");
            Atomic.Write(existing, second);
            if (!File.ReadAllBytes(existing).SequenceEqual(second)) throw new InvalidDataException("existing-file atomic replacement mismatch");

            string fresh = Path.Combine(directory, "fresh.cfg");
            Atomic.Write(fresh, second);
            if (!File.ReadAllBytes(fresh).SequenceEqual(second)) throw new InvalidDataException("new destination move mismatch");
            if (Directory.GetFiles(directory, "*.tmp").Length != 0) throw new IOException("temporary write artifact was not cleaned");
            return new
            {
                success = true,
                implementation = "ReplaceFileW with MoveFileExW fallback for Win32 1175",
                tests = new[] { "create", "replace-existing", "create-second-file", "temporary-cleanup" },
                game_started = false,
                service_started = false,
                production_files_modified = false
            };
        }
        finally
        {
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
