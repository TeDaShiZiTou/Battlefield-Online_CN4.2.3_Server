namespace BfoOffline;

internal static partial class SelfTests
{
    private static void StabilityPreflightTests(string temp, Action<string, Action> test)
    {
        string path = Path.Combine(temp, "preflight-fixture.bin");
        byte[] Image()
        {
            byte[] bytes = new byte[1024];
            void Put(int offset, ushort value) => BitConverter.GetBytes(value).CopyTo(bytes, offset);
            Put(0, 0x5A4D); bytes[60] = 128;
            Put(128, 0x4550); Put(132, 0x14C); Put(134, 1); Put(148, 224); Put(152, 0x10B);
            BitConverter.GetBytes(512u).CopyTo(bytes, 392);
            BitConverter.GetBytes(512u).CopyTo(bytes, 396);
            return bytes;
        }
        void RejectNative(byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            bool rejected = false;
            try { LaunchPreflight.ValidateNativeImage(path); }
            catch (InvalidDataException e) { rejected = e.Message.Contains(path); }
            Require(rejected, "invalid native image accepted or diagnostic missing path");
        }
        test("Preflight accepts bounded x86 PE without loading native code", () => {
            File.WriteAllBytes(path, Image()); LaunchPreflight.ValidateNativeImage(path);
        });
        test("Preflight rejects missing MZ and truncated DOS headers", () => {
            RejectNative(new byte[0]); RejectNative(new byte[63]); RejectNative(new byte[1024]);
        });
        test("Preflight rejects x64 DLL and invalid PE magic", () => {
            var bytes = Image(); bytes[132] = 0x64; bytes[133] = 0x86; RejectNative(bytes);
            bytes = Image(); bytes[128] = 0; RejectNative(bytes);
            bytes = Image(); bytes[152] = 0x0B; bytes[153] = 2; RejectNative(bytes);
        });
        test("Preflight rejects out-of-bounds PE offsets and section table", () => {
            var bytes = Image(); BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes, 60); RejectNative(bytes);
            bytes = Image(); bytes[134] = 0; RejectNative(bytes);
            bytes = Image(); bytes[134] = 97; RejectNative(bytes);
            bytes = Image(); bytes[148] = 0xFF; bytes[149] = 0xFF; RejectNative(bytes);
        });
        test("Preflight detects partially extracted native sections", () => {
            RejectNative(Image().Take(900).ToArray());
            var bytes = Image(); BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes, 396); RejectNative(bytes);
        });
        byte[] Cache() => new byte[] { 0x3B, 0xF2, 13, 10, 0, 0, 0, 0, 0, 0, 0, 1, 42 };
        void RejectCache(byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            bool rejected = false;
            try { LaunchPreflight.ValidateBytecode(path); }
            catch (InvalidDataException e) { rejected = e.Message.Contains(path); }
            Require(rejected, "invalid bytecode accepted");
        }
        test("Preflight accepts native Python 2.3 framing independently of extraction timestamp", () => {
            File.WriteAllBytes(path, Cache()); File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1));
            LaunchPreflight.ValidateBytecode(path);
        });
        test("Preflight rejects wrong Python version, truncation and size overflow", () => {
            RejectCache(new byte[0]); RejectCache(Cache().Take(12).ToArray());
            var bytes = Cache(); bytes[0] = 0; RejectCache(bytes);
            bytes = Cache(); bytes[8] = 0xFF; RejectCache(bytes);
            RejectCache(Cache().Concat(new byte[1]).ToArray());
        });
        test("Optional diagnostic write failure does not throw into game cleanup", () => {
            string blocker = Path.Combine(temp, "log-parent-is-file"); File.WriteAllText(blocker, "fixture");
            Require(!GameLaunch.TryAppendDiagnostic(Path.Combine(blocker, "log.txt"), "test").GetAwaiter().GetResult(), "failed diagnostic escaped");
            string log = Path.Combine(temp, "diagnostic.log");
            Require(GameLaunch.TryAppendDiagnostic(log, "ok").GetAwaiter().GetResult(), "valid diagnostic failed");
            Require(File.ReadAllText(log) == "ok", "diagnostic roundtrip");
        });
    }
}
