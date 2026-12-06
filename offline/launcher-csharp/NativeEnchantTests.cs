using System.Runtime.InteropServices;
using System.Text;

namespace BfoOffline;

internal static partial class NativeFragmentTests
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint SpawnWeaponCall(uint thisPtr, uint backendId, IntPtr outDesc);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] private delegate byte AddWeaponCallback(IntPtr self, IntPtr backendName, IntPtr enchantMap);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] private delegate uint GetKitCallback(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)] private delegate IntPtr NativeMapFind(IntPtr mapPtr, out IntPtr outIter, ref int key);

    private static void EnchantTests(Action<bool, string> check, string root)
    {
        // 1. Deterministic table parsing & CN override verification from script.vfs + enchant-policy423.json.
        var cards = WeaponEnchantPatch.LoadEnchantCards(root);
        check(cards.Length == 1650, "enchant card table loads all 1650 unique cards from script.vfs");
        check(cards.Zip(cards.Skip(1), (a, b) => a.CardId < b.CardId).All(x => x), "enchant card table is strictly sorted by card ID");
        var byId = cards.ToDictionary(c => c.CardId);
        check(byId[21164061] is { Key0: 7, Val0: 90f, Key1: -1 } && byId[21164062] is { Key0: 7, Val0: 95f, Key1: -1 },
            "CN enchant cards 21164061/21164062 supersede legacy values (90/95)");
        check(byId[20207041] is { Key0: 5, Val0: 0.980f, Key1: 6, Val1: 0.974f }, "mobility card maps both speedFactor(5) and sprintDissipation(6)");
        check(byId[21170056] is { Key0: 13, Val0: 0.3f, Key1: 14, Val1: 0.05f }, "bot_damage card maps dmgbonus_ai(13) and dmgbonus_ai_boss(14)");
        check(byId[21072061] is { Key0: 109, Val0: 0.634f, Key1: -1 }, "material card 77/0.634 maps to key 32+77=109");

        // 2. Binary PE patch integrity on BFOClient.exe: install, idempotency, compatibility, restore, reject unknown.
        byte[] before = File.ReadAllBytes(Path.Combine(root, "runtime", "BFOClient.exe"));
        byte[] installed = WeaponEnchantPatch.Patch(before, cards, true);
        check(WeaponEnchantPatch.IsInstalled(installed, cards), "weapon enchant patch installs into expanded .oflocal tail");
        check(WeaponEnchantPatch.Patch(installed, cards, true).SequenceEqual(installed), "weapon enchant install is idempotent");
        check(LocalWalletPatch.Patch(installed).SequenceEqual(installed), "weapon enchant install preserves local wallet");
        check(OnboardingPatch.Patch(installed).SequenceEqual(installed), "weapon enchant install preserves onboarding gate");
        check(SpawnWeaponPatch.Patch(installed).SequenceEqual(installed), "weapon enchant install preserves .ofload spawn descriptor");
        check(ClothingPatch.Patch(installed, ClothingPatch.IsInstalled(before)).SequenceEqual(installed), "weapon enchant install preserves clothing patch");

        byte[] restored = WeaponEnchantPatch.Patch(installed, cards, false);
        check(!WeaponEnchantPatch.IsInstalled(restored, cards), "weapon enchant patch restores cleanly");
        check(WeaponEnchantPatch.Patch(restored, cards, false).SequenceEqual(restored), "weapon enchant restore is idempotent");
        check(WeaponEnchantPatch.Patch(restored, cards, true).SequenceEqual(installed), "weapon enchant re-install reproduces identical image");

        byte[] broken = (byte[])before.Clone();
        broken[new PeImage(before).Offset(WeaponEnchantPatch.VtableSlotRva)] ^= 0x10;
        bool rejected = false;
        try { WeaponEnchantPatch.Patch(broken, cards, true); } catch (InvalidDataException) { rejected = true; }
        check(rejected, "unknown GameStage::vtable[6] target is never overwritten");

        // 3. Live x86 CPU execution of WeaponEnchantPatch.BuildHelper + REAL BFO.MainDLL.dll 0x10166A60 map::find.
        byte[] engine = EngineImage(root);
        var enginePe = new PeImage(engine);
        byte[] nativeFindCode = engine.Skip(enginePe.Offset(0x166A60)).Take(0x62).ToArray();
        check(nativeFindCode.Take(10).SequenceEqual(Platform.FromHex("518b51048b4204807815")),
            "BFO.MainDLL.dll std::map<int,float>::find (0x10166A60) signature");

        // Allocate a dedicated 96 KB Slab (0x0000..0x3FFF RX code, 0x4000..0x17FFF RW data for 33 KB card table + fixtures).
        IntPtr slab = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x18000), 0x3000, 4);
        if (slab == IntPtr.Zero) throw new IOException("VirtualAlloc enchant test slab failed");
        try
        {
            IntPtr At(int off) => IntPtr.Add(slab, off);
            uint Va(int off) => unchecked((uint)At(off).ToInt32());
            void Put(int off, byte[] bytes) => Marshal.Copy(bytes, 0, At(off), bytes.Length);
            void W(int off, int val) => Marshal.WriteInt32(At(off), val);
            int R(int off) => Marshal.ReadInt32(At(off));

            // Put full encoded 1650-card table at 0x8000 (33,000 B -> ends at 0x100E8)
            byte[] tableBytes = WeaponEnchantPatch.EncodeTable(cards);
            Put(0x8000, tableBytes);

            // Put REAL BFO.MainDLL.dll 0x10166A60 find function at 0x2800
            Put(0x2800, nativeFindCode);

            // Build native weapon-enchant helper at 0x1000
            byte[] helper = WeaponEnchantPatch.BuildHelper(
                helperVa: Va(0x1000),
                tableVa: Va(0x8000),
                tableCount: (uint)cards.Length,
                roomDataVa: Va(0x4000),
                userInfoVa: Va(0x4004),
                findItemVa: Va(0x2000),
                slotOrderVa: Va(0x4040),
                fallbackHandlerVa: Va(0x2100));
            check(helper.Length <= WeaponEnchantPatch.TableOffsetInExtension,
                "weapon enchant helper fits within 0x800 reserve (" + helper.Length + " bytes)");
            Put(0x1000, helper);

            // Fixture FindItemInfo(uint32 code) (__stdcall, ret 4) at 0x2000
            // Table at 0x4100: (u32 code, u32 itemInfoPtr), 0-terminated.
            {
                var c = new List<byte>();
                void E(params byte[] b) => c.AddRange(b);
                E(0x8B, 0x44, 0x24, 0x04);                          // mov eax,[esp+4]
                E(0xBA); E(BitConverter.GetBytes(Va(0x4100)));      // mov edx,table
                E(0x8B, 0x0A);                                      // mov ecx,[edx]
                E(0x85, 0xC9);                                      // test ecx,ecx
                E(0x74, 0x0F);                                      // jz not_found
                E(0x39, 0xC1);                                      // cmp ecx,eax
                E(0x74, 0x05);                                      // je found
                E(0x83, 0xC2, 0x08);                                // add edx,8
                E(0xEB, 0xF1);                                      // jmp loop
                E(0x8B, 0x42, 0x04);                                // mov eax,[edx+4]
                E(0xC2, 0x04, 0x00);                                // ret 4
                E(0x31, 0xC0);                                      // xor eax,eax
                E(0xC2, 0x04, 0x00);                                // ret 4
                Put(0x2000, c.ToArray());
            }

            // Fixture fallbackHandler(backendId, outDesc) (__thiscall, ret 8) at 0x2100
            // Records call count, ecx (origThis), arg1 (backendId), arg2 (outDesc) at 0x4020..0x402C, returns 0x5A.
            {
                var c = new List<byte>();
                void E(params byte[] b) => c.AddRange(b);
                E(0xFF, 0x05); E(BitConverter.GetBytes(Va(0x4020))); // inc [fallbackCalls]
                E(0x89, 0x0D); E(BitConverter.GetBytes(Va(0x4024))); // mov [fallbackEcx],ecx
                E(0x8B, 0x44, 0x24, 0x04);                           // mov eax,[esp+4]
                E(0xA3); E(BitConverter.GetBytes(Va(0x4028)));       // mov [fallbackArg1],eax
                E(0x8B, 0x44, 0x24, 0x08);                           // mov eax,[esp+8]
                E(0xA3); E(BitConverter.GetBytes(Va(0x402C)));       // mov [fallbackArg2],eax
                E(0xB8, 0x5A, 0x00, 0x00, 0x00);                     // mov eax,0x5A
                E(0xC2, 0x08, 0x00);                                 // ret 8
                Put(0x2100, c.ToArray());
            }

            // Callee-saved register + RET 8 stack-balance wrapper at 0x3000:
            // uint __stdcall Call(uint thisPtr [ebp+8], uint backendId [ebp+12], IntPtr outDesc [ebp+16])
            {
                using var s = new MemoryStream();
                using var w = new BinaryWriter(s);
                void E(string h) => w.Write(Platform.FromHex(h.Replace(" ", "")));
                var badBranches = new List<int>();
                E("55 8bec 53 56 57 bb11223344 be22334455 bf33445566");
                E("ff7510 ff750c 8b4d08 b8"); w.Write(At(0x1000).ToInt32()); E("ffd0 8bd0");
                foreach (string cmp in new[] { "81fb11223344", "81fe22334455", "81ff33445566", "8d4df4 3be1" })
                { E(cmp); E("75"); badBranches.Add((int)s.Position); E("00"); }
                E("8bc2 eb05"); int bad = (int)s.Position; E("b8ffffffff 8d65f4 5f5e5b5d c20c00");
                foreach (int b in badBranches) { s.Position = b; w.Write(checked((byte)(bad - b - 1))); }
                Put(0x3000, s.ToArray());
            }

            if (!VirtualProtect(slab, new UIntPtr(0x4000), 0x20, out _))
                throw new IOException("VirtualProtect enchant test slab failed");

            var nativeFind = (NativeMapFind)Marshal.GetDelegateForFunctionPointer(At(0x2800), typeof(NativeMapFind));
            var callHelper = (SpawnWeaponCall)Marshal.GetDelegateForFunctionPointer(At(0x3000), typeof(SpawnWeaponCall));

            // Managed outDesc->vtable callbacks inspecting the LIVE stack std::map<int, float>
            var emitted = new List<(string Name, Dictionary<int, float>? Enchants, bool TreeValid)>();
            uint activeKitId = 2;

            AddWeaponCallback addWeapon = (self, namePtr, mapPtr) =>
            {
                string name = Marshal.PtrToStringAnsi(namePtr) ?? "<null>";
                if (mapPtr == IntPtr.Zero)
                {
                    emitted.Add((name, null, true));
                    return 1;
                }
                IntPtr head = Marshal.ReadIntPtr(mapPtr, 4);
                int size = Marshal.ReadInt32(mapPtr, 8);
                bool ok = head != IntPtr.Zero && size > 0 && size <= 32
                    && Marshal.ReadByte(head, 0x14) == 1 && Marshal.ReadByte(head, 0x15) == 1;
                var dict = new Dictionary<int, float>();
                IntPtr cur = Marshal.ReadIntPtr(head, 4); // root = head->_Parent
                int prevKey = int.MinValue;
                int visited = 0;
                // Walk tree & validate RB-tree head/parent/left/right/isnil links matching 0x1003FB10
                IntPtr expectedParent = head;
                while (ok && cur != IntPtr.Zero && Marshal.ReadByte(cur, 0x15) == 0 && visited <= 32)
                {
                    visited++;
                    if (Marshal.ReadByte(cur, 0x14) != 1) ok = false;
                    if (Marshal.ReadIntPtr(cur, 0) != head) ok = false;
                    if (Marshal.ReadIntPtr(cur, 4) != expectedParent) ok = false;
                    int k = Marshal.ReadInt32(cur, 0x0C);
                    float v = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(cur, 0x10)), 0);
                    if (visited > 1 && k <= prevKey) ok = false;
                    prevKey = k;
                    dict[k] = v;
                    expectedParent = cur;
                    cur = Marshal.ReadIntPtr(cur, 8);
                }
                if (visited != size || Marshal.ReadIntPtr(head, 0) != Marshal.ReadIntPtr(head, 4) || Marshal.ReadIntPtr(head, 8) != expectedParent)
                    ok = false;

                // Execute REAL BFO.MainDLL.dll 0x10166A60 std::map<int, float>::find on every key + absent keys!
                foreach (var kv in dict)
                {
                    int qk = kv.Key;
                    nativeFind(mapPtr, out IntPtr iter, ref qk);
                    if (iter == head) ok = false;
                    else
                    {
                        int foundKey = Marshal.ReadInt32(iter, 0x0C);
                        float foundVal = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(iter, 0x10)), 0);
                        if (foundKey != kv.Key || foundVal != kv.Value) ok = false;
                    }
                }
                foreach (int missing in new[] { -1, 4, 999 })
                {
                    int qk = missing;
                    nativeFind(mapPtr, out IntPtr iter, ref qk);
                    if (iter != head) ok = false;
                }

                emitted.Add((name, dict, ok));
                return 1;
            };
            GetKitCallback getKit = _ => activeKitId;

            // Populate outDesc (0x4500) + vtable (0x4510)
            W(0x4500, (int)Va(0x4510));
            W(0x4510, Marshal.GetFunctionPointerForDelegate(addWeapon).ToInt32());
            W(0x4514, Marshal.GetFunctionPointerForDelegate(getKit).ToInt32());

            // Populate RoomData (0x4600: backendId = 1 at +0x24) & UserInfo (0x4700: charId = 1 at +0x0C, charinfo vec at +0x54C..+0x550)
            W(0x4000, (int)Va(0x4600));
            Marshal.WriteInt16(At(0x4624), 1);
            W(0x4004, (int)Va(0x4700));
            W(0x470C, 1);
            W(0x4700 + 0x54C, (int)Va(0x4E00));
            W(0x4700 + 0x550, (int)Va(0x4E00 + 0x110));

            // Slot order at 0x4040: [0, 1, 2, 3, 4, 5] (primary in slot 3!)
            Put(0x4040, new byte[] { 0, 1, 2, 3, 4, 5 });

            // Populate charinfo at 0x4E00 (size 0x110):
            //   +0x28 = charId (1)
            //   +0x74..+0x78 = invenVec (5 items * 0x58 = 0x1B8 bytes at 0x5000..0x51B8)
            //   +0xD4..+0xD8 = kitsVec (7 kits * 0x44 = 0x1DC bytes at 0x5400..0x55DC)
            W(0x4E28, 1);
            W(0x4E74, (int)Va(0x5000)); W(0x4E78, (int)Va(0x5000 + 5 * 0x58));
            W(0x4ED4, (int)Va(0x5400)); W(0x4ED8, (int)Va(0x5400 + 7 * 0x44));

            // Populate ItemInfo fixtures at 0x5800 (stride 0xA0 each) + lookup table at 0x4100
            void WriteItemInfo(int tableIdx, int infoOff, uint code, string backendName)
            {
                W(0x4100 + tableIdx * 8, unchecked((int)code));
                W(0x4100 + tableIdx * 8 + 4, (int)Va(infoOff));
                W(infoOff + 0x04, 1); // valid flag
                byte[] wide = Encoding.Unicode.GetBytes(backendName + "\0");
                if (backendName.Length < 8)
                {
                    Put(infoOff + 0x74, wide);
                    W(infoOff + 0x84, backendName.Length);
                    W(infoOff + 0x88, 7);
                }
                else
                {
                    int strOff = infoOff + 0x90;
                    Put(strOff, wide);
                    W(infoOff + 0x74, (int)Va(strOff));
                    W(infoOff + 0x84, backendName.Length);
                    W(infoOff + 0x88, 31);
                }
            }
            WriteItemInfo(0, 0x5800, 300080, "us_knife");
            WriteItemInfo(1, 0x5900, 200340, "us_pis_m9");
            WriteItemInfo(2, 0x5A00, 100240, "us_rif_m16a2");
            WriteItemInfo(3, 0x5B00, 400010, "us_hg_m67");
            WriteItemInfo(4, 0x5C00, 500020, "us_medkit");

            // Populate InvenItems at 0x5000 (stride 0x58) + enchant_ids vectors at 0x6000..
            void WriteInvenItem(int idx, uint serial, uint code, uint[] enchants, int vecOff)
            {
                int o = 0x5000 + idx * 0x58;
                W(o + 0x0C, unchecked((int)serial));
                W(o + 0x10, unchecked((int)code));
                if (enchants.Length > 0)
                {
                    for (int k = 0; k < enchants.Length; k++) W(vecOff + k * 4, unchecked((int)enchants[k]));
                    W(o + 0x48, (int)Va(vecOff));
                    W(o + 0x4C, (int)Va(vecOff + enchants.Length * 4));
                }
            }
            WriteInvenItem(0, 101, 300080, [], 0);
            WriteInvenItem(1, 102, 200340, [20207011], 0x6000);
            // Primary weapon with 6 real cards intentionally unsorted by key + 1 unknown ID (safely skipped):
            //   21072061 (material 77 -> key 109 = 0.634)
            //   20207011 (damage -> key 0 = 34)
            //   20207041 (mobility -> key 5 = 0.980, key 6 = 0.974)
            //   21170056 (bot_damage -> key 13 = 0.3, key 14 = 0.05)
            //   21005021 (accuracy -> key 1 = -0.2)
            //   21164061 (magsize CN -> key 7 = 90)
            //   99999999 (unknown card -> skipped)
            WriteInvenItem(2, 103, 100240, [21072061, 20207011, 20207041, 21170056, 21005021, 21164061, 99999999], 0x6040);
            WriteInvenItem(3, 104, 400010, [], 0);
            WriteInvenItem(4, 105, 500020, [], 0);

            // Kit class 2 at 0x5400 + 2 * 0x44: slots = [101, 102, 103, 0, 104, 105]
            int kit2 = 0x5400 + 2 * 0x44;
            W(kit2 + 0x28 + 0, 101);
            W(kit2 + 0x28 + 4, 102);
            W(kit2 + 0x28 + 8, 103);
            W(kit2 + 0x28 + 12, 0);
            W(kit2 + 0x28 + 16, 104);
            W(kit2 + 0x28 + 20, 105);

            // Execute for kit 2 (and kit 9 = 2 + 7 to verify 7..13 normalization!)
            foreach (uint kitArg in new uint[] { 2, 9 })
            {
                activeKitId = kitArg;
                emitted.Clear();
                uint ret = callHelper(0xCAFEBABEu, 1, At(0x4500));
                check((ret & 0xFF) == 1 && ret != 0xFFFFFFFFu, "enchant helper succeeds and preserves callee-saved regs/stack for kit " + kitArg);
                check(emitted.Count == 7, "enchant helper emits 6 kit slots + parachutelauncher for kit " + kitArg);
                check(emitted[0].Name == "us_knife" && emitted[0].Enchants == null, "unenchanted knife receives null enchant map");
                check(emitted[1].Name == "us_pis_m9" && emitted[1].TreeValid && emitted[1].Enchants is { Count: 1 } e1
                    && e1[0] == 34f,
                    "single-card enchanted pistol passes verified damage=34 map to BFO.MainDLL::find");
                check(emitted[2].Name == "us_rif_m16a2" && emitted[2].TreeValid && emitted[2].Enchants is { Count: 8 } e2
                    && e2[0] == 34f
                    && Math.Abs(e2[1] - (-0.2f)) < 1e-6f
                    && Math.Abs(e2[5] - 0.980f) < 1e-6f
                    && Math.Abs(e2[6] - 0.974f) < 1e-6f
                    && e2[7] == 90f
                    && Math.Abs(e2[13] - 0.3f) < 1e-6f
                    && Math.Abs(e2[14] - 0.05f) < 1e-6f
                    && Math.Abs(e2[109] - 0.634f) < 1e-6f,
                    "multi-card enchanted primary passes all 8 sorted keys (incl. 2-param mobility/bot_damage + material 109 + CN magsize 90) verified by real BFO.MainDLL 0x10166A60");
                check(emitted[3].Name == "" && emitted[3].Enchants == null, "empty slot emits empty string and null map");
                check(emitted[4].Name == "us_hg_m67" && emitted[4].Enchants == null, "unenchanted grenade emits null map");
                check(emitted[5].Name == "us_medkit" && emitted[5].Enchants == null, "unenchanted gadget emits null map");
                check(emitted[6].Name == "parachutelauncher" && emitted[6].Enchants == null, "parachutelauncher emits null map");
            }

            // Verify fallback tail-jump for remote backendId (backendId=2 != local 1) restores origThis & stack
            W(0x4020, 0); W(0x4024, 0); W(0x4028, 0); W(0x402C, 0);
            uint fbRet = callHelper(0x13579BDFu, 2, At(0x4500));
            check(fbRet == 0x5A && R(0x4020) == 1 && unchecked((uint)R(0x4024)) == 0x13579BDFu
                && R(0x4028) == 2 && R(0x402C) == (int)Va(0x4500),
                "non-local backendId cleanly tail-jumps to fallback preserving this/args/registers/stack");

            GC.KeepAlive(addWeapon);
            GC.KeepAlive(getKit);
        }
        finally
        {
            VirtualFree(slab, UIntPtr.Zero, 0x8000);
        }
    }
}
