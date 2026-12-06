using System.Runtime.InteropServices;

namespace BfoOffline;

// Executes ONLY isolated, reviewed instruction fragments in a disposable x86
// test process. Does not load a game DLL, call DllMain, attach or start a game.
internal static partial class NativeFragmentTests
{
    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint allocation, uint protection);
    [DllImport("kernel32", SetLastError = true)] private static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protection, out uint old);
    [DllImport("kernel32")] private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);
    [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private static extern int swprintf_s(char[] buffer, UIntPtr sizeOfBuffer, string format, string arg1, string arg2);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint Triple(IntPtr output, uint player, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint MapInfoFragment(IntPtr room, IntPtr outRegs);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] private delegate int Getter(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint Login(IntPtr info, uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint NoArgs();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate double Speed(IntPtr actor, int stance, float speed);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint Recon(uint player, double radius);
    private sealed class Slab : IDisposable
    {
        internal readonly IntPtr Address = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x10000), 0x3000, 4);
        internal Slab() { if (Address == IntPtr.Zero) throw new IOException("VirtualAlloc test fragment failed"); }
        internal IntPtr At(int offset) => IntPtr.Add(Address, offset);
        internal void Put(int offset, byte[] bytes) => Marshal.Copy(bytes, 0, At(offset), bytes.Length);
        internal void W(int offset, int value) => Marshal.WriteInt32(At(offset), value);
        internal int R(int offset) => Marshal.ReadInt32(At(offset));
        internal void Execute() { if (!VirtualProtect(Address, new UIntPtr(0x4000), 0x20, out _)) throw new IOException("VirtualProtect test fragment failed"); }
        internal T Function<T>(int offset) => (T)(object)Marshal.GetDelegateForFunctionPointer(At(offset), typeof(T));
        public void Dispose() => VirtualFree(Address, UIntPtr.Zero, 0x8000);
    }
    // The development tree keeps the untouched engine next to the launcher in
    // <root>/bin; a shipped package only carries the patched copy under
    // offline/runtime. Both expose the same unpatched leaves the fragments sign.
    private static byte[] EngineImage(string root)
    {
        string clean = Path.Combine(Directory.GetParent(root)!.FullName, "bin", "BFO.MainDLL.dll");
        if (File.Exists(clean)) return File.ReadAllBytes(clean);
        string shipped = Path.Combine(root, "runtime", "BFO.MainDLL.dll");
        if (!File.Exists(shipped)) throw new FileNotFoundException("未能找到引擎镜像", clean);
        return File.ReadAllBytes(shipped);
    }
    internal static object Run(string root)
    {
        if (IntPtr.Size != 4) throw new InvalidOperationException("Native fragments require an x86 test build; the production launcher remains x64.");
        var passed = new List<string>();
        string progress = Path.Combine(root, "evidence", "ammo-alt-onboarding423", "native-fragment-progress.txt");
        // Only the development tree has an evidence directory. Writing one into
        // a staged release package would ship build artefacts, so keep quiet
        // when the launcher runs from a distributed copy.
        bool tracking = Directory.Exists(Path.Combine(root, "evidence"));
        if (tracking) { Directory.CreateDirectory(Path.GetDirectoryName(progress)!); Atomic.Write(progress, System.Text.Encoding.UTF8.GetBytes("isolated x86 fragment test start\n")); }
        void Check(bool result, string name)
        {
            if (!result) throw new InvalidDataException("native fragment failed: " + name);
            passed.Add(name);
            if (tracking) File.AppendAllText(progress, name + "\n");
        }
        byte[] Hex(string s) => Platform.FromHex(s.Replace(" ", ""));
        ClothingTests(Check, root);
        EnchantTests(Check, root);
        using (var m = new Slab())
        {
            // Execute the shipped first-free-slot scan and pickupKit index
            // calculation. No game objects, DLL loading or engine callbacks.
            byte[] engine = EngineImage(root);
            var pe = new PeImage(engine);
            byte[] scan = engine.Skip(pe.Offset(0x4DC5D2)).Take(0x31).ToArray();
            Check(scan.SequenceEqual(Hex("8b878c0100008b8f9001000083c00455bd010000003bc174188bd08d4900391a0f84c400000083c0044583c2043bc175ed")), "native spawn slot allocator signature");
            // Redirect only the native success branch into the fixture result.
            BitConverter.GetBytes(0x1080 - (0x1000 + 0x20 + 6)).CopyTo(scan, 0x22);
            m.Put(0x1000, scan); m.Put(0x1031, Hex("b8ffffffff5dc3")); m.Put(0x1080, Hex("8bc55dc3"));
            m.Put(0x2000, Wire.Join(Hex("53578bf931dbe8"), BitConverter.GetBytes(0x1000 - 0x200B), Hex("5f5bc3")));
            byte[] select = engine.Skip(pe.Offset(0x4DCD30)).Take(0x17).ToArray();
            Check(select.SequenceEqual(Hex("8b8e240300002b8e200300008d430399c1f902f7f98bea")), "native spawn starts with slot 3");
            m.Put(0x2100, Wire.Join(Hex("5355568bf131db"), select, Hex("8b86200300008b04a85e5d5bc3")));
            m.W(0x618C, m.At(0x7000).ToInt32()); m.W(0x6190, m.At(0x7020).ToInt32());
            m.W(0x6320, m.At(0x7000).ToInt32()); m.W(0x6324, m.At(0x7020).ToInt32());
            byte[] client = SpawnWeaponPatch.Patch(File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe")));
            var cp = new PeImage(client); byte[] fixedOrder = client.Skip(cp.Offset(SpawnWeaponPatch.HelperRva + SpawnWeaponPatch.OrderOffset)).Take(6).ToArray();
            m.Execute(); var allocate = m.Function<Getter>(0x2000); var selected = m.Function<Getter>(0x2100);
            foreach (int primary in new[] { 100010, 100730, 100570, 100800 })
            foreach (byte[] order in new[] { SpawnWeaponPatch.PreviousOrder, fixedOrder })
            {
                for (int i = 0; i < 8; i++) m.W(0x7000 + 4 * i, 0);
                int[] savedKit = { 300080, 200340, primary, 400010, 500020, 500030 };
                foreach (byte slot in order)
                {
                    int index = allocate(m.At(0x6000)); Check(index > 0 && index < 8, "native addItem finds a free slot");
                    m.W(0x7000 + 4 * index, savedKit[slot]);
                }
                Check(selected(m.At(0x6000)) == (order == fixedOrder ? primary : savedKit[0]),
                    (order == fixedOrder ? "spawn selects owned primary " : "legacy order reproduces knife " ) + primary);
                if (order == fixedOrder)
                    Check(m.R(0x7004) == savedKit[0] && m.R(0x7008) == savedKit[1] && m.R(0x7010) == savedKit[3], "knife, pistol and grenade retain their native slots");
            }
            for (int i = 1; i < 8; i++) m.W(0x7000 + 4 * i, i);
            Check(allocate(m.At(0x6000)) == -1, "full native item vector cannot overrun");
        }
        using (var m = new Slab())
        {
            // Exact unmodified leaf from the clean engine, no relocations/calls.
            var engine = EngineImage(root);
            var pe = new PeImage(engine); byte[] code = engine.Skip(pe.Offset(0x560F00)).Take(0x3A).ToArray();
            Check(code.SequenceEqual(Hex("8b515033c039423475258b510c2b5108c1fa0283fa0176218b51088b490c83c2043bd17414030283c2043bd175f7c38b410c2b4108c1f80248c3")), "clean reserve getter signature");
            m.Put(0x1000, code); m.W(0x6050, m.At(0x7000).ToInt32()); m.W(0x6008, m.At(0x7100).ToInt32());
            m.Execute(); var reserve = m.Function<Getter>(0x1000);
            foreach (var test in new[] { (new[] { 30, 30, 30, 15 }, 0, 75), (new[] { 30, 30, 30, 15 }, 1, 3), (new[] { 12 }, 0, 0), (new[] { 12 }, 1, 0), (new[] { 12, 0 }, 0, 0), (new[] { 12, 25, 9 }, 0, 34) })
            {
                Marshal.Copy(test.Item1, 0, m.At(0x7100), test.Item1.Length); m.W(0x600C, m.At(0x7100 + test.Item1.Length * 4).ToInt32()); m.W(0x7034, test.Item2);
                Check(reserve(m.At(0x6000)) == test.Item3, "authoritative reserve " + test.Item2 + ":" + string.Join(",", test.Item1));
            }
        }
        foreach (uint status in new[] { 0xAABBCC01u, 0xAABBCC00u })
        using (var m = new Slab())
        {
            byte[] source = Enumerable.Range(0, 0x1E8).Select(i => (byte)(i * 17 + 3)).ToArray(); m.Put(0x5000, source);
            m.Put(0x1000, AmmoHudPatch.Adapter(0x1000, 7, 0x2000));
            // Writer fixture has the same stdcall RET 12 contract as the engine.
            m.Put(0x2000, Wire.Join(Hex("56 57 8b 7c 24 0c be"), BitConverter.GetBytes(m.At(0x5000).ToInt32()), Hex("b9 7a000000 f3a5 5f5e b8"), BitConverter.GetBytes(status), Hex("c20c00")));
            // Verify callee-saved registers and exact RET 12 stack balance on
            // every call, including native failure and negative sentinels.
            using (var s = new MemoryStream())
            using (var w = new BinaryWriter(s))
            {
                void E(string h) => w.Write(Hex(h)); var branches = new List<int>();
                E("55 8bec 53 56 57 bb11223344 be22334455 bf33445566 ff7510 ff750c ff7508 b8"); w.Write(m.At(0x1000).ToInt32()); E("ffd0 8bd0");
                foreach (string cmp in new[] { "81fb11223344", "81fe22334455", "81ff33445566", "8d4df4 3be1" })
                { E(cmp); E("75"); branches.Add((int)s.Position); E("00"); }
                E("8bc2 eb05"); int bad = (int)s.Position; E("b8ffffffff 8d65f4 5f5e5b5d c20c00");
                foreach (int b in branches) { s.Position = b; w.Write(checked((byte)(bad - b - 1))); }
                m.Put(0x3000, s.ToArray());
            }
            m.Execute(); var adapter = m.Function<Triple>(0x3000);
            foreach (int n in new[] { 90, 75, 30, 0, -1, int.MaxValue })
            {
                byte[] input = (byte[])source.Clone();
                BitConverter.GetBytes(n).CopyTo(input, 0x44);
                BitConverter.GetBytes(0x11110000 + n).CopyTo(input, 0x2C);
                BitConverter.GetBytes(0x22220000 + n).CopyTo(input, 0x30);
                BitConverter.GetBytes(0x33330000 + n).CopyTo(input, 0x64);
                BitConverter.GetBytes(0x44440000 + n).CopyTo(input, 0x68);
                BitConverter.GetBytes(0x45450000 + n).CopyTo(input, 0x4C);
                BitConverter.GetBytes(0x56560000 + n).CopyTo(input, 0x48);
                BitConverter.GetBytes(-n).CopyTo(input, 0x7C);
                BitConverter.GetBytes(0x66660000 + n).CopyTo(input, 0x80);
                BitConverter.GetBytes(0x77770000 + n).CopyTo(input, 0x84);
                m.Put(0x5000, input);
                byte[] guarded = Enumerable.Repeat((byte)0xCD, 0x1E0 + 32).ToArray(); m.Put(0x6000, guarded);
                uint got = adapter(m.At(0x6010), 42, 0); byte[] actual = new byte[guarded.Length]; Marshal.Copy(m.At(0x6000), actual, 0, actual.Length);
                Check(got == status, "adapter preserves EAX " + status + "/" + n);
                Check(actual.Take(16).Concat(actual.Skip(16 + 0x1E0)).All(b => b == 0xCD), "480-byte bounds " + status + "/" + n);
                if ((status & 255) == 0) Check(actual.All(b => b == 0xCD), "writer failure does not mutate output " + n);
                else
                {
                    Marshal.Copy(m.At(0x5000), source, 0, source.Length);
                    byte[] compacted = source.Take(0x60).Concat(source.Skip(0x64).Take(0x34))
                        .Concat(source.Skip(0x9C).Take(0x14C)).ToArray();
                    BitConverter.GetBytes((float)BitConverter.ToInt32(source, 0x44)).CopyTo(compacted, 0x44);
                    BitConverter.GetBytes((float)BitConverter.ToInt32(source, 0x7C)).CopyTo(compacted, 0x78);
                    Check(actual.Skip(16).Take(0x1E0).SequenceEqual(compacted), "488-byte writer records compact to the 480-byte client layout " + n);
                    Check(BitConverter.ToInt32(actual, 16 + 0x2C) == 0x11110000 + n &&
                        BitConverter.ToInt32(actual, 16 + 0x30) == 0x22220000 + n &&
                        BitConverter.ToInt32(actual, 16 + 0x60) == 0x33330000 + n &&
                        BitConverter.ToInt32(actual, 16 + 0x64) == 0x44440000 + n,
                        "both weapon rows preserve their boundary and item keys " + n);
                    Check(BitConverter.ToInt32(actual, 16 + 0x48) == 0x56560000 + n &&
                        BitConverter.ToInt32(actual, 16 + 0x7C) == 0x66660000 + n &&
                        BitConverter.ToInt32(actual, 16 + 0x80) == 0x77770000 + n,
                        "row-tail fields remain aligned after both reserve counters " + n);
                    Check(BitConverter.ToSingle(actual, 16 + 0x44) == (float)n &&
                        BitConverter.ToSingle(actual, 16 + 0x78) == (float)-n,
                        "both int reserve counters are converted to HUD float values " + n);
                }
            }
        }
        using (var m = new Slab())
        {
            m.Put(0x1000, AltEffectsPatch.SprintStub(0x1000, 0x2100, 0x2200, 0x3300));
            m.Put(0x2000, Wire.Join(Hex("dd05"), BitConverter.GetBytes(m.At(0x8200).ToInt32()), Hex("c3")));
            m.Put(0x2100, Wire.Join(Hex("b8"), BitConverter.GetBytes(m.At(0x8300).ToInt32()), Hex("c3")));
            // Query fixture additionally checks the correct player ID/type.
            m.Put(0x2200, Wire.Join(Hex("31c0 837c24042a 750c 837c240801 7505 a0"), BitConverter.GetBytes(m.At(0x8000).ToInt32()), Hex("c20800")));
            m.Put(0x2300, Hex("8b4104c3")); m.W(0x605C, m.At(0x2300).ToInt32()); m.W(0x7000, m.At(0x6000).ToInt32()); m.W(0x7004, 42);
            byte[] setup = Wire.Join(Hex("55 56 83ec48 8b742454 8b6c2458 8b4c245c 894c2444 8bce b8"), BitConverter.GetBytes(m.At(0x2000).ToInt32()), Hex("e9"));
            m.Put(0x3000, Wire.Join(setup, BitConverter.GetBytes(0x1000 - (0x3000 + setup.Length + 4))));
            m.Put(0x3300, Hex("83c448 5e5d c20c00"));
            m.Put(0x8200, BitConverter.GetBytes(2.0)); m.Execute(); var speed = m.Function<Speed>(0x3000);
            foreach (int active in new[] { 0, 1 })
            foreach (int stance in Enumerable.Range(0, 8))
            foreach (float input in new[] { 0f, 2f, 3.5f })
            {
                m.W(0x8000, active); double expected = input * 2.0 * (active == 1 && stance is 3 or 4 ? 1.25 : 1.0);
                double actual = speed(m.At(0x7000), stance, input);
                Check(Math.Abs(actual - expected) < 0.000001, "native speed actor timer=" + active + " stance=" + stance + " input=" + input);
            }
            m.W(0x8000, 1); Check(speed(m.At(0x7000), 4, 2) == 5, "sprint boost applies once, no accumulation");
            m.W(0x8000, 0); Check(speed(m.At(0x7000), 4, 2) == 4, "expired item restores original computed speed");
            m.W(0x8000, 1); m.W(0x7004, 99); Check(speed(m.At(0x7000), 4, 2) == 4, "another actor never borrows player item effect");
        }
        using (var m = new Slab())
        {
            // Execute the original recon routine against tiny virtual-interface
            // fixtures, observing its actual spot event, not its success reply.
            var image = File.ReadAllBytes(Path.Combine(root, "runtime", "BFO.MainDLL.dll")); var pe = new PeImage(image);
            const int native = 0xCFAC0, relocated = 0x1000;
            byte[] code = image.Skip(pe.Offset(native)).Take(0x257).ToArray();
            Check(code.Take(6).SequenceEqual(Hex("8b0dfc21ca10")), "original recon routine identity");
            BitConverter.GetBytes(m.At(0x6400).ToInt32()).CopyTo(code, 2);
            BitConverter.GetBytes(m.At(0x6400).ToInt32()).CopyTo(code, 0xCFB35 - native + 2);
            void Redirect(int call, int target)
            {
                int at = call - native; if (code[at] != 0xE8) throw new InvalidDataException("unknown recon helper call");
                BitConverter.GetBytes(target - (relocated + at + 5)).CopyTo(code, at + 1);
            }
            Redirect(0xCFC52, 0x2400); Redirect(0xCFC5A, 0x2410); Redirect(0xCFCB1, 0x2400); Redirect(0xCFCB7, 0x2410); Redirect(0xCFCE0, 0x2420);
            m.Put(relocated, code);
            m.Put(0x2000, Hex("8b4104c20400")); // manager.find(player)
            m.Put(0x2010, Hex("8b4108c3")); // manager.list()
            m.Put(0x2020, Hex("8b4104c3")); // player.body()
            m.Put(0x2030, Hex("8b4108c3")); // player.team()
            m.Put(0x2040, Hex("8a410cc3")); // player.alive()
            m.Put(0x2050, Hex("8b4110c3")); // player.context()
            m.Put(0x2060, Hex("8b4114c3")); // player.id()
            m.Put(0x2070, Hex("8d4110c3")); // body.position()
            m.Put(0x2080, Hex("b001c3")); // vehicle branch, no component lookup
            m.Put(0x2400, Hex("8b442404c3")); m.Put(0x2410, Hex("31c0c3")); // no renderer object in this fixture
            m.Put(0x2420, Wire.Join(Hex("b8"), BitConverter.GetBytes(m.At(0x5F00).ToInt32()), Hex("c3")));
            m.Put(0x2440, Wire.Join(Hex("b8"), BitConverter.GetBytes(m.At(0x6500).ToInt32()), Hex("ff00 8b542408 8b0a 894804 8b4a04 894808 8b4c2404 89480c c20800")));
            void Ptr(int location, int target) => m.W(location, m.At(target).ToInt32());
            Ptr(0x4028, 0x2000); Ptr(0x406C, 0x2010);
            Ptr(0x414C, 0x2020); Ptr(0x4100 + 268, 0x2030); Ptr(0x4170, 0x2040); Ptr(0x4100 + 1224, 0x2050); Ptr(0x415C, 0x2060);
            Ptr(0x4268, 0x2070); Ptr(0x4264, 0x2080); Ptr(0x430C, 0x2440);
            Ptr(0x6400, 0x5000); Ptr(0x5000, 0x4000); Ptr(0x5004, 0x5200); Ptr(0x5008, 0x5D00);
            Ptr(0x5200, 0x4100); Ptr(0x5204, 0x5600); m.W(0x5208, 1); m.W(0x520C, 1); Ptr(0x5210, 0x5A00); m.W(0x5214, 42);
            Ptr(0x5400, 0x4100); Ptr(0x5404, 0x5800); m.W(0x5408, 2); m.W(0x540C, 1); Ptr(0x5410, 0x5B00); m.W(0x5414, 43);
            Ptr(0x5600, 0x4200); Ptr(0x5800, 0x4200); Ptr(0x5F00, 0x4300);
            Ptr(0x5D04, 0x5C00); Ptr(0x5C00, 0x5E00); Ptr(0x5E00, 0x5C00); Ptr(0x5E08, 0x5400);
            m.Execute(); var recon = m.Function<Recon>(relocated);
            foreach (var c in new[] { (19.9f, 2, 1, 1), (20f, 2, 1, 0), (20.1f, 2, 1, 0), (5f, 1, 1, 0), (5f, 2, 0, 0), (0f, 2, 1, 1) })
            {
                m.Put(0x5810, BitConverter.GetBytes(c.Item1)); m.W(0x5408, c.Item2); m.W(0x540C, c.Item3); m.W(0x6500, 0);
                recon(42, 20.0); Check(m.R(0x6500) == c.Item4, "original recon event: distance=" + c.Item1 + " team=" + c.Item2 + " alive=" + c.Item3);
                if (c.Item4 != 0) Check(m.R(0x650C) == 25 && m.R(0x6504) == m.At(0x5A00).ToInt32() && m.R(0x6508) == m.At(0x5B00).ToInt32(), "native spot event carries actual source and enemy contexts");
            }
            Ptr(0x5C00, 0x5C00); m.W(0x6500, 0); recon(42, 20.0); Check(m.R(0x6500) == 0, "empty enemy list cannot fabricate recon effects");
        }
        using (var m = new Slab())
        {
            m.Put(0x1000, OnboardingPatch.LoginStub(0x1000, 0x8000, 0x3000));
            m.Put(0x2000, OnboardingPatch.GateStub(0x2000, 0x8000, 0x3100));
            m.Put(0x3000, new byte[] { 0xC3 });
            m.Put(0x3100, Wire.Join(Hex("ff05"), BitConverter.GetBytes(m.At(0x8100).ToInt32()), Hex("c3")));
            m.Put(0x3200, Wire.Join(Hex("8b4c2404 8b442408 e8"), BitConverter.GetBytes(0x1000 - 0x320D), Hex("c20800")));
            m.Execute(); var login = m.Function<Login>(0x3200); var gate = m.Function<NoArgs>(0x2000);
            foreach (uint value in new uint[] { 0, 0x80, 0x81, 1, 0x7F, 0xFF })
            {
                int before = m.R(0x8100); login(m.At(0x6000), value);
                Check(Marshal.ReadByte(m.At(0x6168)) == (value & 0x7F), "native login low bits preserved " + value);
                Check(Marshal.ReadByte(m.At(0x8000)) == (value >> 7), "first-account signal " + value);
                gate(); gate(); Check(m.R(0x8100) == before + (value >> 7), "prompt gate exactly once " + value);
            }
        }
        using (var m = new Slab())
        {
            // Execute the real patched BFOClient.exe loading-parameter fragment
            // (RVA 0x134550..0x13458A) and verify both register preservation and
            // exact stack balance when skipping vtable+0x98 ("map id : ...").
            byte[] client = ClientUiCleanupPatch.Patch(File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe")), true);
            var cp = new PeImage(client);
            byte[] frag = client.Skip(cp.Offset(0x134550)).Take(0x3B).ToArray();
            Check(frag.Take(11).SequenceEqual(Hex("0fb65e2f807e2d000f45df")), "loading fragment prologue signature");
            Check(frag.Skip(0x0B).Take(35).SequenceEqual(ClientUiCleanupPatch.MapInfoCallPatched), "loading fragment skips map-id print");
            Check(frag.Skip(0x2E).Take(6).SequenceEqual(Hex("0fb6462c8b0d")), "loading fragment reloads eax and ecx");
            Check(frag.Skip(0x38).Take(3).SequenceEqual(ClientUiCleanupPatch.MapInfoStackPatched), "loading fragment clears cdecl add esp,18h");
            BitConverter.GetBytes(m.At(0x6100).ToInt32()).CopyTo(frag, 0x34);
            m.Put(0x1000, Wire.Join(frag, new byte[] { 0xC3 }));
            m.Put(0x2000, Wire.Join(
                Hex("53 56 57 55 8b742414 31ff 89e5 e8"),
                BitConverter.GetBytes(0x1000 - 0x2011),
                Hex("29e5 8b7c2418 8907 895f04 894f08 896f0c 31c0 5d 5f 5e 5b c20800")));
            const int ExpectedMgr = 0x13572468;
            m.W(0x6100, ExpectedMgr);
            m.Execute();
            var runMapInfo = m.Function<MapInfoFragment>(0x2000);
            foreach (var c in new[] { (mapId: (byte)15, modeId: (byte)0, flag: (byte)0, level: (byte)0, maxCount: (byte)16, expectedLevel: 0),
                                      (mapId: (byte)12, modeId: (byte)3, flag: (byte)0, level: (byte)2, maxCount: (byte)32, expectedLevel: 2),
                                      (mapId: (byte)12, modeId: (byte)5, flag: (byte)1, level: (byte)2, maxCount: (byte)64, expectedLevel: 0) })
            {
                m.Put(0x6000, new byte[0x40]);
                Marshal.WriteByte(m.At(0x6029), c.mapId);
                Marshal.WriteByte(m.At(0x602C), c.modeId);
                Marshal.WriteByte(m.At(0x602D), c.flag);
                Marshal.WriteByte(m.At(0x602F), c.level);
                Marshal.WriteByte(m.At(0x6034), c.maxCount);
                m.Put(0x6200, new byte[16]);
                runMapInfo(m.At(0x6000), m.At(0x6200));
                Check(m.R(0x6200) == c.modeId && m.R(0x6204) == c.expectedLevel && m.R(0x6208) == ExpectedMgr && m.R(0x620C) == 0,
                    $"map-info skip preserves eax={c.modeId} ebx={c.expectedLevel} ecx and esp delta=0");
            }

            // Verify real UTF-16LE window-title format string from BFOClient.exe RVA 0x381C3C
            // against native Windows swprintf_s with both original and patched format strings.
            string ReadWideZ(byte[] img, int rva, int maxBytes)
            {
                byte[] raw = img.Skip(new PeImage(img).Offset(rva, maxBytes)).Take(maxBytes).ToArray();
                string s = System.Text.Encoding.Unicode.GetString(raw);
                int nul = s.IndexOf('\0');
                return nul >= 0 ? s.Substring(0, nul) : s;
            }
            byte[] restored = ClientUiCleanupPatch.Patch(client, false);
            string origFmt = ReadWideZ(restored, ClientUiCleanupPatch.WindowTitleFormatRva, 16);
            string patchedFmt = ReadWideZ(client, ClientUiCleanupPatch.WindowTitleFormatRva, 16);
            Check(origFmt == "%s - %s" && patchedFmt == "%s", "window title format string patched from '%s - %s' to '%s'");
            var buf = new char[256];
            int origLen = swprintf_s(buf, new UIntPtr((uint)buf.Length), origFmt, "战地风云Online", "BFO (vkr.4.2.3.265056.20121129.013508.Final, pid: 3140)");
            Check(origLen > 0 && new string(buf, 0, origLen) == "战地风云Online - BFO (vkr.4.2.3.265056.20121129.013508.Final, pid: 3140)",
                "original title format reproduces full BFO suffix");
            Array.Clear(buf, 0, buf.Length);
            int cleanLen = swprintf_s(buf, new UIntPtr((uint)buf.Length), patchedFmt, "战地风云Online", "BFO (vkr.4.2.3.265056.20121129.013508.Final, pid: 3140)");
            Check(cleanLen == "战地风云Online".Length && new string(buf, 0, cleanLen) == "战地风云Online",
                "patched title format outputs exact '战地风云Online' with unused suffix arg ignored");
        }
        return new { success = true, tests = passed, count = passed.Count, execution = "x86 machine instructions / isolated fixtures", game_started = false, game_dll_loaded = false, live_acceptance_pending = true };
    }
}
