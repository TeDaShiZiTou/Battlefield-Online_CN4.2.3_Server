using System.Runtime.InteropServices;
using System.Text;

namespace BfoOffline;

internal static partial class NativeFragmentTests
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint Outfit(uint backend, uint kit, IntPtr descriptor);

    private static void ClothingTests(Action<bool, string> check, string root)
    {
        // 1. Binary patch integrity on BFOClient.exe: install, idempotency, restore, reject unknown.
        byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
        byte[] installed = ClothingPatch.Patch(before, true);
        var pe = new PeImage(installed);
        check(ClothingPatch.IsInstalled(installed), "clothing patch installs native appearance redirect");
        check(ClothingPatch.Patch(installed, true).SequenceEqual(installed), "clothing install is idempotent");
        check(installed.Length == before.Length, "clothing install keeps the image size");
        check(LocalWalletPatch.Patch(installed).SequenceEqual(installed), "clothing install preserves local wallet");
        check(OnboardingPatch.Patch(installed).SequenceEqual(installed), "clothing install preserves onboarding gate");
        check(SpawnWeaponPatch.Patch(installed).SequenceEqual(installed), "clothing install preserves spawn weapon");

        byte[] restored = ClothingPatch.Patch(installed, false);
        check(!ClothingPatch.IsInstalled(restored) && restored.AsSpan(pe.Offset(ClothingPatch.Hook), 7).SequenceEqual(ClothingPatch.Original),
            "clothing patch restores shipped preview forwarder cleanly");
        check(ClothingPatch.Patch(restored, false).SequenceEqual(restored), "clothing restore is idempotent");
        check(ClothingPatch.Patch(restored, true).SequenceEqual(installed), "clothing re-install reproduces identical image");

        byte[] broken = (byte[])before.Clone();
        broken[new PeImage(before).Offset(ClothingPatch.Hook + 2)] ^= 0x40;
        bool rejected = false;
        try { ClothingPatch.Patch(broken, true); } catch (InvalidDataException) { rejected = true; }
        check(rejected, "unknown appearance hook is never overwritten");

        // 2. Live x86 CPU execution of ClothingPatch.BuildHelper in an isolated Slab.
        using var m = new Slab();
        uint Va(int off) => unchecked((uint)m.At(off).ToInt32());

        byte[] helper = ClothingPatch.BuildHelper(
            helperVa: Va(0x1000),
            roomDataVa: Va(0x4000),
            userInfoVa: Va(0x4004),
            appearVa: Va(0x4008),
            findItemVa: Va(0x2000),
            previewFillVa: Va(0x2100),
            stageMgrVa: Va(0x400C));
        check(helper.Length <= ClothingPatch.HelperReserve, "clothing helper fits within .oflocal reserve (" + helper.Length + " bytes)");
        m.Put(0x1000, helper);

        // Fixture: findItemVa(uint32 itemCode) (__stdcall, ret 4)
        // Table at 0x4100: pairs of (u32 code, u32 itemInfoPtr), 0-terminated.
        {
            var c = new List<byte>();
            void E(params byte[] b) => c.AddRange(b);
            E(0x8B, 0x44, 0x24, 0x04);                          // mov eax,[esp+4]
            E(0xBA); E(BitConverter.GetBytes(Va(0x4100)));      // mov edx,table
            // loop (offset 9):
            E(0x8B, 0x0A);                                      // mov ecx,[edx]
            E(0x85, 0xC9);                                      // test ecx,ecx
            E(0x74, 0x0F);                                      // jz not_found (+15 -> offset 30)
            E(0x39, 0xC1);                                      // cmp ecx,eax
            E(0x74, 0x05);                                      // je found (+5 -> offset 24)
            E(0x83, 0xC2, 0x08);                                // add edx,8
            E(0xEB, 0xF1);                                      // jmp loop (-15 -> offset 9)
            // found (offset 24):
            E(0x8B, 0x42, 0x04);                                // mov eax,[edx+4]
            E(0xC2, 0x04, 0x00);                                // ret 4
            // not_found (offset 30):
            E(0xB8); E(BitConverter.GetBytes(Va(0x4200)));      // mov eax,emptyItemInfo
            E(0xC2, 0x04, 0x00);                                // ret 4
            m.Put(0x2000, c.ToArray());
        }

        // Fixture: previewFillVa(CostumeDesc* outDesc) (__thiscall, ecx=appear, ret 4)
        {
            var c = new List<byte>();
            void E(params byte[] b) => c.AddRange(b);
            E(0xFF, 0x05); E(BitConverter.GetBytes(Va(0x4020))); // inc dword ptr [previewCalls]
            E(0x89, 0x0D); E(BitConverter.GetBytes(Va(0x4024))); // mov [previewEcx],ecx
            E(0x8B, 0x44, 0x24, 0x04);                           // mov eax,[esp+4]
            E(0xA3); E(BitConverter.GetBytes(Va(0x4028)));       // mov [previewOutDesc],eax
            E(0xB8, 0x01, 0x00, 0x00, 0x00);                     // mov eax,1
            E(0xC2, 0x04, 0x00);                                 // ret 4
            m.Put(0x2100, c.ToArray());
        }

        // Fixture: outDesc->vtable[0](uint32 slot, const char* c_str) (__thiscall, ret 8)
        // Copies live c_str into 0x4400 + slot*64 while helper stack frame is active.
        {
            var c = new List<byte>();
            var labels = new Dictionary<string, int>();
            var fixups = new List<(int pos, string target)>();
            void Mark(string n) => labels[n] = c.Count;
            void E(params byte[] b) => c.AddRange(b);
            void Jcc(byte op2, string t) { E(0x0F, op2); fixups.Add((c.Count, t)); E(0, 0, 0, 0); }
            void Jmp(string t) { E(0xE9); fixups.Add((c.Count, t)); E(0, 0, 0, 0); }

            E(0x56, 0x57);                                       // push esi; push edi
            E(0x8B, 0x44, 0x24, 0x0C);                           // mov eax,[esp+0xC] (slot)
            E(0x8B, 0x74, 0x24, 0x10);                           // mov esi,[esp+0x10] (c_str)
            E(0xFF, 0x05); E(BitConverter.GetBytes(Va(0x4340))); // inc [callCount]
            E(0x83, 0xF8, 0x09);                                 // cmp eax,9
            Jcc(0x83, "fail");                                   // jae fail
            E(0x89, 0xC7, 0xC1, 0xE7, 0x06);                     // mov edi,eax; shl edi,6
            E(0x81, 0xC7); E(BitConverter.GetBytes(Va(0x4400))); // add edi,capturedStrings
            E(0xB9, 0x3F, 0x00, 0x00, 0x00);                     // mov ecx,63
            Mark("copy");
            E(0x8A, 0x16, 0x88, 0x17);                           // mov dl,[esi]; mov [edi],dl
            E(0x84, 0xD2);                                       // test dl,dl
            Jcc(0x84, "copied");                                 // jz copied
            E(0x46, 0x47, 0x49);                                 // inc esi; inc edi; dec ecx
            Jcc(0x85, "copy");                                   // jnz copy
            E(0xC6, 0x07, 0x00);                                 // mov byte ptr [edi],0
            Mark("copied");
            E(0x3B, 0x05); E(BitConverter.GetBytes(Va(0x4344))); // cmp eax,[failSlot]
            Jcc(0x84, "fail");                                   // je fail
            E(0xB8, 0x01, 0x00, 0x00, 0x00);                     // mov eax,1
            Jmp("done");
            Mark("fail");
            E(0x31, 0xC0);                                       // xor eax,eax
            Mark("done");
            E(0x5F, 0x5E, 0xC2, 0x08, 0x00);                     // pop edi; pop esi; ret 8
            byte[] stub = c.ToArray();
            foreach (var (pos, target) in fixups)
                BitConverter.GetBytes(labels[target] - (pos + 4)).CopyTo(stub, pos);
            m.Put(0x2200, stub);
        }

        // Callee-saved register (ebx/esi/edi) and exact ret 0x0C stack-balance wrapper at 0x3000.
        {
            using var s = new MemoryStream();
            using var w = new BinaryWriter(s);
            void H(string hex) => w.Write(Platform.FromHex(hex.Replace(" ", "")));
            var branches = new List<int>();
            H("55 8bec 53 56 57 bb11223344 be22334455 bf33445566 b988776655 ff7510 ff750c ff7508 b8");
            w.Write(m.At(0x1000).ToInt32());
            H("ffd0 0fb6d0"); // movzx edx,al
            foreach (string cmp in new[] { "81fb11223344", "81fe22334455", "81ff33445566", "8d4df4 3be1" })
            { H(cmp); H("75"); branches.Add((int)s.Position); H("00"); }
            H("8bc2 eb05");
            int bad = (int)s.Position;
            H("b8ffffffff 8d65f4 5f5e5b5d c20c00");
            foreach (int b in branches) { s.Position = b; w.Write(checked((byte)(bad - b - 1))); }
            m.Put(0x3000, s.ToArray());
        }

        // Populate fixture globals and structures in RW data window (0x4000..0xFFFF).
        m.W(0x4000, m.At(0x4800).ToInt32()); // RoomData*
        m.W(0x4004, m.At(0x5000).ToInt32()); // UserInfo*
        m.W(0x4008, m.At(0x6000).ToInt32()); // BFOCharAppearanceManager*
        m.W(0x400C, m.At(0x4900).ToInt32()); // StageManager*
        m.W(0x4300, m.At(0x2200).ToInt32()); // outDesc vtable[0]
        m.W(0x4310, m.At(0x4300).ToInt32()); // outDesc->vtable

        int heapCursor = 0x7000;
        void WriteMsvc9String(int at, string value)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(value);
            m.W(at + 0x14, ascii.Length);
            if (ascii.Length < 16)
            {
                m.Put(at + 0x04, ascii);
                Marshal.WriteByte(m.At(at + 0x04 + ascii.Length), 0);
                m.W(at + 0x18, 15);
            }
            else
            {
                int dst = heapCursor;
                heapCursor += ((ascii.Length + 1 + 15) & ~15);
                m.Put(dst, ascii);
                Marshal.WriteByte(m.At(dst + ascii.Length), 0);
                m.W(at + 0x04, m.At(dst).ToInt32());
                m.W(at + 0x18, Math.Max(31, ascii.Length));
            }
        }
        void WriteMsvc9WString(int at, string value)
        {
            byte[] wide = Encoding.Unicode.GetBytes(value);
            m.W(at + 0x14, value.Length);
            if (value.Length < 8)
            {
                m.Put(at + 0x04, wide);
                Marshal.WriteInt16(m.At(at + 0x04 + wide.Length), 0);
                m.W(at + 0x18, 7);
            }
            else
            {
                int dst = heapCursor;
                heapCursor += ((wide.Length + 2 + 15) & ~15);
                m.Put(dst, wide);
                Marshal.WriteInt16(m.At(dst + wide.Length), 0);
                m.W(at + 0x04, m.At(dst).ToInt32());
                m.W(at + 0x18, Math.Max(15, value.Length));
            }
        }

        // Fill Team 1 (MEC, +0x104) and Team 2 (US, +0x7E8) default tables for all 7 classes.
        // Include both inline (<16) and heap-allocated (>=16) std::string defaults.
        for (int kit = 0; kit < 7; kit++)
        {
            int mec = 0x6000 + 0x104 + kit * 0xFC;
            int usa = 0x6000 + 0x7E8 + kit * 0xFC;
            string[] mecSlots =
            [
                "chri_ftype85", "mck_bd_lite", "mck_fc_basic",
                kit == 1 ? "mck_hd_beret_long_heap" : "mck_hd_c" + kit,
                "mck_gl_c" + kit, "mck_mk_c" + kit, "mck_bp_c" + kit, "", ""
            ];
            string[] usaSlots =
            [
                "chri_ftype85", "usk_bd_lite", "usk_fc_basic",
                kit == 1 ? "usk_hd_helmet_long_heap" : "usk_hd_c" + kit,
                "usk_gl_c" + kit, "usk_mk_c" + kit, "usk_bp_c" + kit, "", ""
            ];
            for (int s = 0; s < 9; s++)
            {
                WriteMsvc9String(mec + s * 0x1C, mecSlots[s]);
                WriteMsvc9String(usa + s * 0x1C, usaSlots[s]);
            }
        }

        // ItemInfo fixtures at 0x8000 (stride 0x100) + findItemTable at 0x4100.
        var items = new (uint code, string backendId, bool valid)[]
        {
            (610010, "com_hd_digicamo", true),    // heap wstring (15 chars >= 8)
            (610020, "com_bd_tiger", true),       // heap wstring (12 chars >= 8)
            (620010, "_default", true),           // exact 8-char "_default" (must be skipped!)
            (610030, "hd_s", true),               // inline wstring (4 chars < 8)
            (610040, "bad_\u4E2D", true),         // non-ASCII UTF-16 (must be rejected safely)
            (610050, "invalid_row", false),       // [item+4] == 0 (invalid item)
        };
        for (int i = 0; i < items.Length; i++)
        {
            int itemOff = 0x8000 + i * 0x100;
            m.W(itemOff + 0x04, items[i].valid ? 1 : 0);
            WriteMsvc9WString(itemOff + 0x70, items[i].backendId);
            m.W(0x4100 + i * 8, unchecked((int)items[i].code));
            m.W(0x4100 + i * 8 + 4, m.At(itemOff).ToInt32());
        }

        // Inventory entries at 0x5900 (stride 0x58): serials 101..106 -> items[0..5].
        for (int i = 0; i < items.Length; i++)
        {
            int invOff = 0x5900 + i * 0x58;
            m.W(invOff + 0x0C, 101 + i);
            m.W(invOff + 0x10, unchecked((int)items[i].code));
        }

        // Dress rows at 0x5C00 (7 classes * stride 0x40), slots at 0x5E00 (7 * 8 dwords).
        // Class 1 (Medic): j=0 (Head/slot 3) = DIGICAMO (101), j=2 (Body/slot 1) = _default (103) -> keeps team uniform!
        // Class 2 (Engineer): j=2 (Body/slot 1) = tiger (102), j=0 (Head/slot 3) = inline hd_s (104)
        // Class 3 (AT): j=0 = non-ASCII (105), j=1 = invalid ItemInfo (106), j=2 = missing serial (999) -> all keep defaults!
        // Class 4 (Sniper): j=0 = DIGICAMO (101), j=2 = tiger (102), j=4 = 104, j=5 = 104 -> slots 3,5,6 forced ""!
        for (int kit = 0; kit < 7; kit++)
        {
            int dOff = 0x5C00 + kit * 0x40;
            int sOff = 0x5E00 + kit * 32;
            m.W(dOff + 0x10, m.At(sOff).ToInt32());
            m.W(dOff + 0x14, m.At(sOff + 32).ToInt32());
            m.W(dOff + 0x38, kit);
            for (int j = 0; j < 8; j++) m.W(sOff + j * 4, 0);
            if (kit == 1) { m.W(sOff + 0 * 4, 101); m.W(sOff + 2 * 4, 103); }
            else if (kit == 2) { m.W(sOff + 0 * 4, 104); m.W(sOff + 2 * 4, 102); }
            else if (kit == 3) { m.W(sOff + 0 * 4, 105); m.W(sOff + 1 * 4, 106); m.W(sOff + 2 * 4, 999); }
            else if (kit == 4) { m.W(sOff + 0 * 4, 101); m.W(sOff + 2 * 4, 102); m.W(sOff + 4 * 4, 104); m.W(sOff + 5 * 4, 104); }
        }

        // charinfo[0] has unrelated charId=99; charinfo[1] matches local charId=7.
        m.W(0x5600 + 0x28, 99);
        int myChar = 0x5600 + 0x110;
        m.W(myChar + 0x28, 7);
        m.W(myChar + 0x74, m.At(0x5900).ToInt32());
        m.W(myChar + 0x78, m.At(0x5900 + items.Length * 0x58).ToInt32());
        m.W(myChar + 0x84, m.At(0x5C00).ToInt32());
        m.W(myChar + 0x88, m.At(0x5C00 + 7 * 0x40).ToInt32());

        // UserInfo at 0x5000: charId=7, charinfo vector [0x5600..0x5820).
        m.W(0x5000 + 0x0C, 7);
        m.W(0x5000 + 0x54C, m.At(0x5600).ToInt32());
        m.W(0x5000 + 0x550, m.At(0x5600 + 2 * 0x110).ToInt32());

        // RoomData at 0x4800: localBackendId (u16 at +0x24) = 1.
        Marshal.WriteInt16(m.At(0x4800 + 0x24), 1);

        // StageManager at 0x4900: default active stage = "Game" (inline std::string at +0x6C).
        void SetStage(string name, bool forceHeap = false)
        {
            if (!forceHeap)
            {
                WriteMsvc9String(0x4900 + 0x6C, name);
                return;
            }
            byte[] ascii = Encoding.ASCII.GetBytes(name);
            int dst = heapCursor;
            heapCursor += ((ascii.Length + 1 + 15) & ~15);
            m.Put(dst, ascii);
            Marshal.WriteByte(m.At(dst + ascii.Length), 0);
            m.W(0x4900 + 0x6C + 0x04, m.At(dst).ToInt32());
            m.W(0x4900 + 0x6C + 0x14, ascii.Length);
            m.W(0x4900 + 0x6C + 0x18, 31);
        }
        SetStage("Game");

        m.Execute();
        var outfit = m.Function<Outfit>(0x3000);

        string[] Capture(uint backend, uint kit, int army, out uint ret, int failSlot = -1, bool nullDesc = false)
        {
            m.W(0x5000 + 0xD4, army);
            m.W(0x4020, 0);
            m.W(0x4340, 0);
            m.W(0x4344, failSlot);
            for (int i = 0; i < 9 * 64; i++) Marshal.WriteByte(m.At(0x4400 + i), 0xCC);
            ret = outfit(backend, kit, nullDesc ? IntPtr.Zero : m.At(0x4310));
            var result = new string[9];
            for (int s = 0; s < 9; s++)
            {
                byte[] buf = new byte[64];
                Marshal.Copy(m.At(0x4400 + s * 64), buf, 0, 64);
                int nul = Array.IndexOf(buf, (byte)0);
                result[s] = nul < 0 ? "<unterminated>" : Encoding.ASCII.GetString(buf, 0, nul);
            }
            return result;
        }

        // Team 1 (联邦 MEC) Medic (kit 1): DIGICAMO helmet + _default uniform keeps mck_bd_lite!
        string[] mecMedic = Capture(1, 1, 1, out uint r);
        check(r == 1 && m.R(0x4020) == 0 && m.R(0x4340) == 9, "MEC Medic resolves locally with all 9 slots and intact registers/stack");
        check(mecMedic[0] == "chri_ftype85" && mecMedic[1] == "mck_bd_lite" && mecMedic[2] == "mck_fc_basic" && mecMedic[3] == "com_hd_digicamo",
            "MEC Medic keeps green mck_bd_lite default when uniform is _default and applies DIGICAMO helmet");

        // Team 2 (龙帝国 US) Medic (kit 1): SAME saved wardrobe switches cleanly to usk_bd_lite + usk_fc_basic!
        string[] usaMedic = Capture(1, 1, 2, out r);
        check(r == 1 && usaMedic[1] == "usk_bd_lite" && usaMedic[2] == "usk_fc_basic" && usaMedic[3] == "com_hd_digicamo",
            "US Medic switches cleanly to desert usk_bd_lite default while preserving DIGICAMO helmet");

        // Engineer (kit 2): per-class tiger uniform + inline short wstring helmet override both teams!
        string[] mecEng = Capture(1, 2, 1, out r);
        check(r == 1 && mecEng[1] == "com_bd_tiger" && mecEng[2] == "mck_fc_basic" && mecEng[3] == "hd_s",
            "MEC Engineer applies its own tiger uniform and inline-wstring head without leaking Medic helmet");

        // AT (kit 3): non-ASCII wstring, invalid ItemInfo, and missing serial all fail safely back to team defaults.
        string[] usaAt = Capture(1, 3, 2, out r);
        check(r == 1 && usaAt[1] == "usk_bd_lite" && usaAt[2] == "usk_fc_basic" && usaAt[3] == "usk_hd_c3",
            "invalid/non-ASCII/missing dress entries fail safely to US AT defaults");

        // Sniper (kit 4): native sniper exclusion clears slots 3, 5, 6 to "" while keeping body override!
        string[] mecSniper = Capture(1, 4, 1, out r);
        check(r == 1 && mecSniper[1] == "com_bd_tiger" && mecSniper[3] == "" && mecSniper[5] == "" && mecSniper[6] == "" && mecSniper[4] == "mck_gl_c4",
            "Sniper applies native 0x413DEF exclusion on slots 3, 5, 6");

        // Class 0 (empty dress row): uses pure team defaults, including heap-allocated std::string on class 1 if unoverridden.
        string[] mecClass0 = Capture(1, 0, 1, out r);
        string[] usaClass0 = Capture(1, 0, 2, out r);
        check(r == 1 && mecClass0[1] == "mck_bd_lite" && mecClass0[3] == "mck_hd_c0" && usaClass0[1] == "usk_bd_lite" && usaClass0[3] == "usk_hd_c0",
            "unmodified class resolves exact MEC vs US defaults");

        // Listen-server local host path (backendId == 0, BFO.MainDLL.dll 0x1036DF59 / 0x1062AEDC):
        // MUST resolve per-army defaults (mck_bd_lite vs usk_bd_lite, driving 1P arms/sleeves) and per-class wardrobe!
        string[] hostMecMedic = Capture(0, 1, 1, out r);
        check(r == 1 && m.R(0x4020) == 0 && m.R(0x4340) == 9
            && hostMecMedic[1] == "mck_bd_lite" && hostMecMedic[2] == "mck_fc_basic" && hostMecMedic[3] == "com_hd_digicamo",
            "listen-server backendId=0 MEC Medic resolves green mck_bd_lite + DIGICAMO helmet (no preview fallback)");
        string[] hostUsaMedic = Capture(0, 1, 2, out r);
        check(r == 1 && m.R(0x4020) == 0 && m.R(0x4340) == 9
            && hostUsaMedic[1] == "usk_bd_lite" && hostUsaMedic[2] == "usk_fc_basic" && hostUsaMedic[3] == "com_hd_digicamo",
            "listen-server backendId=0 US Medic switches to desert usk_bd_lite + DIGICAMO helmet");
        string[] hostMecEng = Capture(0, 2, 1, out r);
        check(r == 1 && m.R(0x4020) == 0 && hostMecEng[1] == "com_bd_tiger" && hostMecEng[3] == "hd_s",
            "listen-server backendId=0 Engineer applies per-class custom uniform and inline head");

        // Verify heap std::string default works directly (clear class 1 head slot -> exposes mck_hd_beret_long_heap / usk_hd_helmet_long_heap).
        m.W(0x5E00 + 1 * 32, 0);
        string[] mecHeapDef = Capture(1, 1, 1, out r);
        string[] usaHeapDef = Capture(1, 1, 2, out r);
        check(r == 1 && mecHeapDef[3] == "mck_hd_beret_long_heap" && usaHeapDef[3] == "usk_hd_helmet_long_heap",
            "heap-allocated MSVC9 std::string defaults (_Myres >= 16) resolve verbatim");

        // Unset nArmyTeam (0), unset localBackendId (0), mismatched remote backendId (2), and out-of-range kitId (7) fall through to 0x413F11!
        Capture(0, 1, 0, out r);
        check(r == 1 && m.R(0x4020) == 1 && m.R(0x4024) == m.At(0x6000).ToInt32() && m.R(0x4028) == m.At(0x4310).ToInt32(),
            "backendId=0 with unset nArmyTeam=0 (initial Training) falls through to shipped 0x413F11");
        Capture(2, 1, 1, out r);
        check(r == 1 && m.R(0x4020) == 1, "non-local backendId falls through to shipped 0x413F11");
        Capture(1, 1, 0, out r);
        check(r == 1 && m.R(0x4020) == 1, "unset nArmyTeam=0 falls through to shipped 0x413F11");
        Capture(1, 7, 1, out r);
        check(r == 1 && m.R(0x4020) == 1, "out-of-range kitId=7 falls through to shipped 0x413F11");
        Marshal.WriteInt16(m.At(0x4800 + 0x24), 0);
        Capture(0, 1, 1, out r);
        check(r == 1 && m.R(0x4020) == 1, "backendId=0 before packet_res_backendid (localBackendId=0) falls through to shipped 0x413F11");
        Marshal.WriteInt16(m.At(0x4800 + 0x24), 1);

        // Null outDesc returns 0 immediately without calling preview or vtable.
        Capture(1, 1, 1, out r, nullDesc: true);
        check(r == 0 && m.R(0x4020) == 0 && m.R(0x4340) == 0, "null CostumeDesc returns false safely");

        // Single slot failure in outDesc->vtable[0] still emits all 9 slots and returns 0 (matches 0x413F11).
        Capture(1, 1, 1, out r, failSlot: 4);
        check(r == 0 && m.R(0x4340) == 9, "partial slot failure returns false after visiting all 9 slots");

        // StageManager gate: non-"Game" UI stages MUST fall through to shipped 0x413F11 preview
        // even when localBackendId=1 and nArmyTeam=1/2 (exact post-match 0x413EF6 -> 0x1005E390 -> 0x100ADB00 path!).
        foreach (string uiStage in new[] { "Lobby", "WaitingRoom", "PvEWaitingRoom", "Shop", "Inventory", "InfoCenter", "GashaShop", "ClanWaitingRoom", "Game2", "" })
        {
            SetStage(uiStage);
            Capture(0, 0, 1, out r);
            check(r == 1 && m.R(0x4020) == 1 && m.R(0x4340) == 0,
                "post-match UI preview in stage '" + uiStage + "' (MEC) falls through to 0x413F11 instead of hijacking");
            Capture(0, 0, 2, out r);
            check(r == 1 && m.R(0x4020) == 1 && m.R(0x4340) == 0,
                "post-match UI preview in stage '" + uiStage + "' (US) falls through to 0x413F11 instead of hijacking");
        }
        // Heap-allocated "Game" string (_Myres >= 16, e.g. after transitioning from a >=16-char stage name) still resolves in-game!
        SetStage("Game", forceHeap: true);
        string[] heapGameUsa = Capture(0, 2, 2, out r);
        check(r == 1 && m.R(0x4020) == 0 && heapGameUsa[1] == "com_bd_tiger" && heapGameUsa[3] == "hd_s",
            "heap-allocated StageManager 'Game' string still resolves per-class in-game wardrobe");
        // Null StageManager pointer fails safely to 0x413F11 preview.
        m.W(0x400C, 0);
        Capture(0, 1, 1, out r);
        check(r == 1 && m.R(0x4020) == 1 && m.R(0x4340) == 0, "null StageManager pointer falls through safely to 0x413F11");
        m.W(0x400C, m.At(0x4900).ToInt32());
        SetStage("Game");
    }
}
