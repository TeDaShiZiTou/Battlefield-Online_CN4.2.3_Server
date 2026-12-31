using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace BfoOffline;

// Fixes full-set (DFS / slot 8) costume assembly in BFO.MainDLL.dll
// (Soldier::applyCostume at VA 0x104D88E0, RVA 0x4D88E0; LobbyPreview::applyCostume
// at VA 0x1005E390, RVA 0x05E390) and DFS slot indexing in BFOClient.exe
// (GetSlotIndex at VA 0x004F439E, RVA 0x0F439E).
//
// Root causes confirmed against BFO.MainDLL.dll, BFOClient.exe, and costumes.vfs:
//   1. BFOClient.exe 0x4F43F6 (GetSlotIndex): DRESS category2 0x6B (107 = DFS)
//      falls through and returns -1 (0xFFFFFFFF), so EquipDressSlot (0x510B68)
//      silently drops "装上" via unsigned `8 <= 0xFFFFFFFF`. FullsetEquipPatch
//      redirects 0x4F43F6..0x4F43FC to .oflocal+0x400 (RVA 0x7D0400) so 0x6A -> 6
//      and 0x6B -> 7.
//   2. BFO.MainDLL.dll 0x4D8BC1 (Soldier::applyCostume): loops slots 2..8 without
//      clearing male gear when a full-set mesh (cok_aa_*) occupies slot 8. V1 stub
//      at .offull+0x000 assigns slot 8 as 1P arms/uniform, attaches only slot 8,
//      mirrors team bit, and jumps to epilogue (0x4D8E4A).
//   3. BFO.MainDLL.dll 0x05E39D (LobbyPreview::applyCostume): unpatched V1 left
//      warehouse/shop/lobby preview rendering slot 8 with geom=0 (1P arms) on top
//      of male gear. V2 stub at .offull+0x200 hooks the exact 5-byte prologue
//      segment 0x05E39D..0x05E3A1 (preserving loop target 0x05E3A2 for
//      0x05E452), clears slots 0..8, loads slot 8 with geom=1 (3P full body),
//      reloads slot 0 (pose weapon mesh), and jumps to 0x05E50E for team coloring
//      and weapon attachment.
internal static class FullsetCostumePatch
{
    internal const string SectionName = ".offull";
    internal const int HookRva = 0x4D8BC1;
    internal const int HookLength = 8;
    internal const int GetSlotRva = 0x0E96E0;
    internal const int ApplySlotRva = 0x4D6080;
    internal const int ApplyFirstPersonRva = 0x83F930;
    internal const int ResumeNormalRva = 0x4D8BDC;
    internal const int EpilogueRva = 0x4D8E4A;
    internal const int StringAssignIatRva = 0xAB86A8; // MSVCP90 basic_string::operator=(const basic_string&)
    internal const int V1Reserve = 0x200;

    internal const int PreviewHookRva = 0x05E39D;
    internal const int PreviewHookLength = 5;
    internal const int PreviewLoopBodyRva = 0x05E3A2;   // Target of 0x05E452 jl; must stay untouched.
    internal const int PreviewTeamLoopRva = 0x05E50E;
    internal const int SplitNameFlagsRva = 0x05DE40;    // cdecl(const std::string*, std::string*, int*, int*)
    internal const int CreateCostumeMeshRva = 0x05DF40; // thiscall(edi, const std::string*) ret 4
    internal const int StringCtorIatRva = 0xAB8588;     // MSVCP90 basic_string::basic_string()
    internal const int StringDtorIatRva = 0xAB85B4;     // MSVCP90 basic_string::~basic_string()
    internal const int PreviewStubOffset = 0x200;
    internal const int Reserve = 0x400;

    internal static readonly byte[] OriginalHook = Platform.FromHex("8b178b8248020000");
    internal static readonly byte[] OriginalPreviewHook = Platform.FromHex("8be833f653");
    internal const int MarkerOffset = 0x180;
    internal const int V2MarkerOffset = 0x3F0;
    private static readonly byte[] Marker = Encoding.ASCII.GetBytes("BFOL_FULLSET_V1\0");
    private static readonly byte[] V2Marker = Encoding.ASCII.GetBytes("BFOL_FULLSET_V2\0");

    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);

    internal static byte[] BuildStub(int stubRva)
    {
        var code = new List<byte>(320);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var relFixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] bytes) => code.AddRange(bytes);
        void U32(uint value) => code.AddRange(BitConverter.GetBytes(value));
        void Rel32Cond(byte op2, string target) { E(0x0F, op2); relFixups.Add((code.Count, target, 4)); U32(0); }
        void Rel8(byte op, string target) { E(op); relFixups.Add((code.Count, target, 1)); E(0); }

        // Entry state at 0x4D8BC1:
        //   esi = Soldier*, edi = Player*, ebx = kitId (0..6), ebp = 0
        //   [esp+0x14] = CostumeData* slot, [esp+0x2C] = std::string uniformName
        // Save ebp (0) so ebp holds runtime moduleBase (position-independent).
        // With push ebp: esp_stub = esp_orig - 4 =>
        //   CostumeData* = [esp+0x18], uniformName = [esp+0x30].
        E(0x55);                                     // push ebp
        E(0xE8, 0x00, 0x00, 0x00, 0x00);             // call $+5
        int afterCallOffset = code.Count;
        E(0x5D);                                     // pop ebp
        E(0x81, 0xED); U32(checked((uint)(stubRva + afterCallOffset))); // sub ebp, stubRva+afterCallOffset

        // Original 0x4D8BC1..0x4D8BD3: costumeData = player->GetCostumeData()
        E(0x8B, 0x17);                               // mov edx, [edi]
        E(0x8B, 0x82, 0x48, 0x02, 0x00, 0x00);       // mov eax, [edx+0x248]
        E(0x8B, 0xCF);                               // mov ecx, edi
        E(0xFF, 0xD0);                               // call eax
        E(0x89, 0x44, 0x24, 0x18);                   // mov [esp+0x18], eax
        E(0x85, 0xC0);                               // test eax, eax
        Rel32Cond(0x84, "normal_zero");              // jz normal_zero

        // Query slot 8 (dress_fullset / DFS).
        // GetSlot (0x100E96E0, stdcall ret 0x0C) is (kitId [<7], slot [<9], bool useDefault):
        // 0x100E96E7 reads arg1 into ebx, 0x100E96EF arg2 into ebp, 0x100E9792 tests arg3 byte.
        // The shipped uniform lookup at 0x104D8BCD pushes (0, 1, kitId) = slot 1, no default;
        // the slot loop at 0x104D8C3C pushes (1, slot, kitId). useDefault = 0 returns the raw
        // per-kit entry so an empty DFS slot never resolves to a team default.
        E(0x6A, 0x00);                               // push 0 (useDefault = false)
        E(0x6A, 0x08);                               // push 8 (slot = DFS)
        E(0x53);                                     // push ebx (kitId)
        E(0x8B, 0xC8);                               // mov ecx, eax (costumeData)
        E(0x8D, 0x85); U32(GetSlotRva);              // lea eax, [ebp+GetSlotRva]
        E(0xFF, 0xD0);                               // call eax (ret 0x0C)
        E(0x85, 0xC0);                               // test eax, eax
        Rel32Cond(0x84, "normal_lookup");            // jz normal_lookup

        // Fetch template name std::string* via [eax+0x68]->vtable[0x18]().
        E(0x50);                                     // push eax (save Template*)
        E(0x8B, 0x50, 0x68);                         // mov edx, [eax+0x68]
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);       // cmp edx, 0x10000
        Rel32Cond(0x82, "pop_normal_lookup");        // jb pop_normal_lookup
        E(0x8D, 0x48, 0x68);                         // lea ecx, [eax+0x68]
        E(0x8B, 0x42, 0x18);                         // mov eax, [edx+0x18]
        E(0xFF, 0xD0);                               // call eax
        E(0x85, 0xC0);                               // test eax, eax
        Rel32Cond(0x84, "pop_normal_lookup");        // jz pop_normal_lookup

        // Validate MSVC9 std::string: _Mysize (+0x14) >= 7, _Ptr (+0x04) if _Myres (+0x18) >= 16.
        E(0x83, 0x78, 0x14, 0x07);                   // cmp dword ptr [eax+0x14], 7
        Rel32Cond(0x82, "pop_normal_lookup");        // jb pop_normal_lookup
        E(0x8D, 0x48, 0x04);                         // lea ecx, [eax+0x04]
        E(0x83, 0x78, 0x18, 0x10);                   // cmp dword ptr [eax+0x18], 0x10
        Rel8(0x72, "str_ready");                     // jb str_ready
        E(0x8B, 0x48, 0x04);                         // mov ecx, [eax+0x04]
        E(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00);       // cmp ecx, 0x10000
        Rel32Cond(0x82, "pop_normal_lookup");        // jb pop_normal_lookup

        // Match case-insensitive prefix "cok_aa_" without turning '_' (0x5F) into 0x7F.
        Mark("str_ready");
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0x81, 0xCA, 0x20, 0x20, 0x20, 0x00);       // or edx, 0x00202020
        E(0x81, 0xFA, 0x63, 0x6F, 0x6B, 0x5F);       // cmp edx, "cok_"
        Rel32Cond(0x85, "pop_normal_lookup");        // jne pop_normal_lookup
        E(0x8B, 0x51, 0x04);                         // mov edx, [ecx+4]
        E(0x81, 0xE2, 0xFF, 0xFF, 0xFF, 0x00);       // and edx, 0x00FFFFFF
        E(0x81, 0xCA, 0x20, 0x20, 0x00, 0x00);       // or edx, 0x00002020
        E(0x81, 0xFA, 0x61, 0x61, 0x5F, 0x00);       // cmp edx, "aa_\0"
        Rel32Cond(0x85, "pop_normal_lookup");        // jne pop_normal_lookup

        // Full-set match! Stack top is Template*, eax is const std::string*.
        // 1. Copy template name into uniformName ([esp+0x34] with Template* pushed).
        E(0x50);                                     // push eax (&nameStr)
        E(0x8D, 0x4C, 0x24, 0x38);                   // lea ecx, [esp+0x38] (uniformName)
        E(0xFF, 0x95); U32(StringAssignIatRva);      // call [ebp+StringAssignIatRva] (stdcall ret 4)

        // 2. Attach ONLY slot 8 (sets [esi+0x358]=1, preventing fallback male face at 0x4D8D94).
        E(0x58);                                     // pop eax (Template*)
        E(0x50);                                     // push eax
        E(0x6A, 0x08);                               // push 8
        E(0x8B, 0xCE);                               // mov ecx, esi (soldier)
        E(0x8D, 0x85); U32(ApplySlotRva);            // lea eax, [ebp+ApplySlotRva]
        E(0xFF, 0xD0);                               // call eax (stdcall ret 8)

        // 2b. Mirror slot 8 body instance into [esi+0x354] so death/transition paths
        //     0x4D531D (vtable[0x128](dt)), 0x4E13A9 (vtable[0x54](0,2)), and
        //     0x4E1783 (vtable[0x54](2,0)) update full-set bodies identically to slot 2.
        //     Cleanup at 0x4D623B zeroes [esi+0x354] before deleting [esi+0x338][0..8].
        E(0x8B, 0x86, 0x38, 0x03, 0x00, 0x00);       // mov eax, [esi+0x338]
        E(0x85, 0xC0);                               // test eax, eax
        Rel8(0x74, "fs_skip_354");                   // jz fs_skip_354
        E(0x8B, 0x40, 0x20);                         // mov eax, [eax+0x20] (slot 8)
        E(0x89, 0x86, 0x54, 0x03, 0x00, 0x00);       // mov [esi+0x354], eax
        Mark("fs_skip_354");

        // 3. Apply 1P arms using full-set name (cdecl, caller cleans 8 bytes).
        E(0x8D, 0x54, 0x24, 0x30);                   // lea edx, [esp+0x30] (uniformName)
        E(0x52);                                     // push edx
        E(0x56);                                     // push esi (soldier)
        E(0x8D, 0x85); U32(ApplyFirstPersonRva);     // lea eax, [ebp+ApplyFirstPersonRva]
        E(0xFF, 0xD0);                               // call eax
        E(0x83, 0xC4, 0x08);                         // add esp, 8

        // 4. Mirror team bit to [esi+0x4C] (matches RVA 0x4D8D5D..0x4D8D92).
        E(0x8B, 0x86, 0x90, 0x01, 0x00, 0x00);       // mov eax, [esi+0x190]
        E(0x8B, 0x90, 0xB4, 0x00, 0x00, 0x00);       // mov edx, [eax+0xB4]
        E(0x8D, 0x8E, 0x90, 0x01, 0x00, 0x00);       // lea ecx, [esi+0x190]
        E(0xFF, 0xD2);                               // call edx
        E(0x8B, 0x4E, 0x4C);                         // mov ecx, [esi+0x4C]
        E(0x83, 0xF8, 0x01);                         // cmp eax, 1
        E(0x0F, 0x94, 0xC0);                         // sete al
        E(0x85, 0xC9);                               // test ecx, ecx
        Rel8(0x74, "fs_done");                       // jz fs_done
        E(0x0F, 0xB6, 0xC0);                         // movzx eax, al
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0x8B, 0x92, 0xC0, 0x00, 0x00, 0x00);       // mov edx, [edx+0xC0]
        E(0x50);                                     // push eax
        E(0xFF, 0xD2);                               // call edx

        Mark("fs_done");
        E(0x8D, 0x85); U32(EpilogueRva);             // lea eax, [ebp+EpilogueRva]
        E(0x5D);                                     // pop ebp (restores 0)
        E(0xFF, 0xE0);                               // jmp eax

        Mark("pop_normal_lookup");
        E(0x58);                                     // pop eax (discard slot 8 Template*)

        Mark("normal_lookup");
        E(0x8B, 0x4C, 0x24, 0x18);                   // mov ecx, [esp+0x18] (costumeData)
        E(0x6A, 0x00);                               // push 0
        E(0x6A, 0x01);                               // push 1
        E(0x53);                                     // push ebx (kitId)
        E(0x8D, 0x85); U32(GetSlotRva);              // lea eax, [ebp+GetSlotRva]
        E(0xFF, 0xD0);                               // call eax (ret 0x0C)

        Mark("normal_zero");
        E(0x8D, 0x95); U32(ResumeNormalRva);         // lea edx, [ebp+ResumeNormalRva]
        E(0x5D);                                     // pop ebp (restores 0, preserves eax)
        E(0xFF, 0xE2);                               // jmp edx

        byte[] raw = code.ToArray();
        if (raw.Length >= MarkerOffset) throw new InvalidDataException($"fullset stub overflow: {raw.Length}");
        foreach (var (pos, target, width) in relFixups)
        {
            int delta = labels[target] - (pos + width);
            if (width == 1)
            {
                if (delta < -128 || delta > 127) throw new InvalidDataException($"short branch overflow to {target}: {delta}");
                raw[pos] = unchecked((byte)(sbyte)delta);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(pos, 4), delta);
            }
        }

        byte[] section = new byte[V1Reserve];
        raw.CopyTo(section, 0);
        Marker.CopyTo(section, MarkerOffset);
        return section;
    }

    internal static byte[] BuildPreviewStub(int previewStubRva)
    {
        var code = new List<byte>(384);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var relFixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] bytes) => code.AddRange(bytes);
        void U32(uint value) => code.AddRange(BitConverter.GetBytes(value));
        void Rel32Cond(byte op2, string target) { E(0x0F, op2); relFixups.Add((code.Count, target, 4)); U32(0); }
        void Rel8(byte op, string target) { E(op); relFixups.Add((code.Count, target, 1)); E(0); }

        // Entry state at RVA 0x05E39D (replacing exact 5 bytes 8B E8 33 F6 53):
        //   eax = appIface*, edi = LobbyPreview*, esp = esp_orig.
        //   0x05E3A2 (target of 0x05E452 jl) remains untouched.
        // Save ebx so ebx holds runtime moduleBase (position-independent).
        // With push ebx: esp_loop = esp_orig - 4 =>
        //   geom = [esp+0x10], lod = [esp+0x14], std::string = [esp+0x18].
        E(0x53);                                     // push ebx
        E(0x8B, 0xE8);                               // mov ebp, eax (appIface*)
        E(0xE8, 0x00, 0x00, 0x00, 0x00);             // call $+5
        int afterCallOffset = code.Count;
        E(0x5B);                                     // pop ebx
        E(0x81, 0xEB); U32(checked((uint)(previewStubRva + afterCallOffset))); // sub ebx, previewStubRva+afterCallOffset

        E(0x81, 0xFD, 0x00, 0x00, 0x01, 0x00);       // cmp ebp, 0x10000
        Rel32Cond(0x82, "fallback_normal");          // jb fallback_normal

        // Query slot 8 (dress_fullset / DFS) -> returns const std::string*.
        E(0x8B, 0x55, 0x00);                         // mov edx, [ebp]
        E(0x8B, 0x42, 0x10);                         // mov eax, [edx+0x10]
        E(0x6A, 0x08);                               // push 8
        E(0x6A, 0x00);                               // push 0
        E(0x6A, 0x00);                               // push 0
        E(0x8B, 0xCD);                               // mov ecx, ebp
        E(0xFF, 0xD0);                               // call eax (stdcall ret 0x0C)
        E(0x3D, 0x00, 0x00, 0x01, 0x00);             // cmp eax, 0x10000
        Rel32Cond(0x82, "fallback_normal");          // jb fallback_normal

        // Validate MSVC9 std::string: _Mysize (+0x14) >= 7, _Ptr (+0x04) if _Myres (+0x18) >= 16.
        E(0x83, 0x78, 0x14, 0x07);                   // cmp dword ptr [eax+0x14], 7
        Rel32Cond(0x82, "fallback_normal");          // jb fallback_normal
        E(0x8D, 0x48, 0x04);                         // lea ecx, [eax+0x04]
        E(0x83, 0x78, 0x18, 0x10);                   // cmp dword ptr [eax+0x18], 0x10
        Rel8(0x72, "str_ready");                     // jb str_ready
        E(0x8B, 0x48, 0x04);                         // mov ecx, [eax+0x04]
        E(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00);       // cmp ecx, 0x10000
        Rel32Cond(0x82, "fallback_normal");          // jb fallback_normal

        // Match case-insensitive prefix "cok_aa_" without mutating '_' (0x5F).
        Mark("str_ready");
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0x81, 0xCA, 0x20, 0x20, 0x20, 0x00);       // or edx, 0x00202020
        E(0x81, 0xFA, 0x63, 0x6F, 0x6B, 0x5F);       // cmp edx, "cok_"
        Rel32Cond(0x85, "fallback_normal");          // jne fallback_normal
        E(0x8B, 0x51, 0x04);                         // mov edx, [ecx+4]
        E(0x81, 0xE2, 0xFF, 0xFF, 0xFF, 0x00);       // and edx, 0x00FFFFFF
        E(0x81, 0xCA, 0x20, 0x20, 0x00, 0x00);       // or edx, 0x00002020
        E(0x81, 0xFA, 0x61, 0x61, 0x5F, 0x00);       // cmp edx, "aa_\0"
        Rel32Cond(0x85, "fallback_normal");          // jne fallback_normal

        // Save slot 8 std::string* in esi (callee-saved, free scratch register here).
        E(0x8B, 0xF0);                               // mov esi, eax
        E(0x8B, 0x47, 0x18);                         // mov eax, [edi+0x18]
        E(0x3D, 0x00, 0x00, 0x01, 0x00);             // cmp eax, 0x10000
        Rel32Cond(0x82, "fallback_normal");          // jb fallback_normal

        // Clear all 9 preview mesh slots so no male gear remains.
        E(0x33, 0xC9);                               // xor ecx, ecx
        Mark("clear_loop");
        E(0xC7, 0x04, 0x88, 0x00, 0x00, 0x00, 0x00); // mov dword ptr [eax+ecx*4], 0
        E(0x41);                                     // inc ecx
        E(0x83, 0xF9, 0x09);                         // cmp ecx, 9
        Rel8(0x72, "clear_loop");                    // jb clear_loop

        // Parse and load slot 8 mesh with forced geom = 1 (3P full-body).
        E(0x8D, 0x4C, 0x24, 0x18);                   // lea ecx, [esp+0x18]
        E(0xFF, 0x93); U32(StringCtorIatRva);        // call [ebx+StringCtorIatRva]
        E(0xC7, 0x44, 0x24, 0x10, 0x01, 0x00, 0x00, 0x00); // mov dword ptr [esp+0x10], 1
        E(0xC7, 0x44, 0x24, 0x14, 0x00, 0x00, 0x00, 0x00); // mov dword ptr [esp+0x14], 0
        E(0x8D, 0x4C, 0x24, 0x14); E(0x51);          // lea ecx, [esp+0x14]; push ecx (&lod)
        E(0x8D, 0x54, 0x24, 0x14); E(0x52);          // lea edx, [esp+0x14]; push edx (&geom)
        E(0x8D, 0x44, 0x24, 0x20); E(0x50);          // lea eax, [esp+0x20]; push eax (&outName)
        E(0x56);                                     // push esi (slot8Str)
        E(0x8D, 0x83); U32(SplitNameFlagsRva);       // lea eax, [ebx+SplitNameFlagsRva]
        E(0xFF, 0xD0);                               // call eax
        E(0x83, 0xC4, 0x10);                         // add esp, 0x10

        E(0x8D, 0x4C, 0x24, 0x18); E(0x51);          // lea ecx, [esp+0x18]; push ecx
        E(0x8B, 0xCF);                               // mov ecx, edi
        E(0x8D, 0x83); U32(CreateCostumeMeshRva);    // lea eax, [ebx+CreateCostumeMeshRva]
        E(0xFF, 0xD0);                               // call eax (ret 4)
        E(0x85, 0xC0);                               // test eax, eax
        Rel32Cond(0x84, "fail_destroy_slot8");       // jz fail_destroy_slot8

        E(0x8B, 0x57, 0x18);                         // mov edx, [edi+0x18]
        E(0x89, 0x42, 0x20);                         // mov [edx+0x20], eax (slot 8)
        E(0x8B, 0xC8);                               // mov ecx, eax
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0x6A, 0x01);                               // push 1 (3P full body geometry)
        E(0xFF, 0x52, 0x74);                         // call [edx+0x74]
        E(0x8B, 0x47, 0x18);                         // mov eax, [edi+0x18]
        E(0x8B, 0x48, 0x20);                         // mov ecx, [eax+0x20]
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0xFF, 0x74, 0x24, 0x14);                   // push dword ptr [esp+0x14] (lod)
        E(0xFF, 0x92, 0x80, 0x00, 0x00, 0x00);       // call [edx+0x80]

        E(0x8D, 0x4C, 0x24, 0x18);                   // lea ecx, [esp+0x18]
        E(0xFF, 0x93); U32(StringDtorIatRva);        // call [ebx+StringDtorIatRva]

        // Reload slot 0 (preview weapon mesh) into [edi+0x18][0].
        E(0x8B, 0x55, 0x00);                         // mov edx, [ebp]
        E(0x8B, 0x42, 0x10);                         // mov eax, [edx+0x10]
        E(0x6A, 0x00);                               // push 0
        E(0x6A, 0x00);                               // push 0
        E(0x6A, 0x00);                               // push 0
        E(0x8B, 0xCD);                               // mov ecx, ebp
        E(0xFF, 0xD0);                               // call eax (stdcall ret 0x0C)
        E(0x3D, 0x00, 0x00, 0x01, 0x00);             // cmp eax, 0x10000
        Rel32Cond(0x82, "done_pop");                 // jb done_pop
        E(0x83, 0x78, 0x14, 0x00);                   // cmp dword ptr [eax+0x14], 0
        Rel32Cond(0x84, "done_pop");                 // je done_pop

        E(0x8B, 0xF0);                               // mov esi, eax
        E(0x8D, 0x4C, 0x24, 0x18);                   // lea ecx, [esp+0x18]
        E(0xFF, 0x93); U32(StringCtorIatRva);        // call [ebx+StringCtorIatRva]
        E(0xC7, 0x44, 0x24, 0x10, 0x00, 0x00, 0x00, 0x00); // mov dword ptr [esp+0x10], 0
        E(0xC7, 0x44, 0x24, 0x14, 0x00, 0x00, 0x00, 0x00); // mov dword ptr [esp+0x14], 0
        E(0x8D, 0x4C, 0x24, 0x14); E(0x51);          // lea ecx, [esp+0x14]; push ecx (&lod)
        E(0x8D, 0x54, 0x24, 0x14); E(0x52);          // lea edx, [esp+0x14]; push edx (&geom)
        E(0x8D, 0x44, 0x24, 0x20); E(0x50);          // lea eax, [esp+0x20]; push eax (&outName)
        E(0x56);                                     // push esi (slot0Str)
        E(0x8D, 0x83); U32(SplitNameFlagsRva);       // lea eax, [ebx+SplitNameFlagsRva]
        E(0xFF, 0xD0);                               // call eax
        E(0x83, 0xC4, 0x10);                         // add esp, 0x10

        E(0x8D, 0x4C, 0x24, 0x18); E(0x51);          // lea ecx, [esp+0x18]; push ecx
        E(0x8B, 0xCF);                               // mov ecx, edi
        E(0x8D, 0x83); U32(CreateCostumeMeshRva);    // lea eax, [ebx+CreateCostumeMeshRva]
        E(0xFF, 0xD0);                               // call eax (ret 4)
        E(0x85, 0xC0);                               // test eax, eax
        Rel8(0x74, "destroy_slot0");                 // jz destroy_slot0

        E(0x8B, 0x57, 0x18);                         // mov edx, [edi+0x18]
        E(0x89, 0x02);                               // mov [edx], eax (slot 0)
        E(0x8B, 0xC8);                               // mov ecx, eax
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0xFF, 0x74, 0x24, 0x10);                   // push dword ptr [esp+0x10] (geom0)
        E(0xFF, 0x52, 0x74);                         // call [edx+0x74]
        E(0x8B, 0x47, 0x18);                         // mov eax, [edi+0x18]
        E(0x8B, 0x08);                               // mov ecx, [eax]
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0xFF, 0x74, 0x24, 0x14);                   // push dword ptr [esp+0x14] (lod0)
        E(0xFF, 0x92, 0x80, 0x00, 0x00, 0x00);       // call [edx+0x80]

        Mark("destroy_slot0");
        E(0x8D, 0x4C, 0x24, 0x18);                   // lea ecx, [esp+0x18]
        E(0xFF, 0x93); U32(StringDtorIatRva);        // call [ebx+StringDtorIatRva]

        Mark("done_pop");
        E(0x8D, 0x83); U32(PreviewTeamLoopRva);      // lea eax, [ebx+PreviewTeamLoopRva]
        E(0x5B);                                     // pop ebx (esp == esp_orig)
        E(0xFF, 0xE0);                               // jmp eax

        Mark("fail_destroy_slot8");
        E(0x8D, 0x4C, 0x24, 0x18);                   // lea ecx, [esp+0x18]
        E(0xFF, 0x93); U32(StringDtorIatRva);        // call [ebx+StringDtorIatRva]

        Mark("fallback_normal");
        E(0x8D, 0x83); U32(PreviewLoopBodyRva);      // lea eax, [ebx+PreviewLoopBodyRva]
        E(0x33, 0xF6);                               // xor esi, esi (ebx stays pushed!)
        E(0xFF, 0xE0);                               // jmp eax

        byte[] raw = code.ToArray();
        int maxCode = V2MarkerOffset - PreviewStubOffset;
        if (raw.Length >= maxCode) throw new InvalidDataException($"fullset preview stub overflow: {raw.Length} >= {maxCode}");
        foreach (var (pos, target, width) in relFixups)
        {
            int delta = labels[target] - (pos + width);
            if (width == 1)
            {
                if (delta < -128 || delta > 127) throw new InvalidDataException($"preview short branch overflow to {target}: {delta}");
                raw[pos] = unchecked((byte)(sbyte)delta);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(pos, 4), delta);
            }
        }

        byte[] block = new byte[Reserve - PreviewStubOffset];
        raw.CopyTo(block, 0);
        V2Marker.CopyTo(block, V2MarkerOffset - PreviewStubOffset);
        return block;
    }

    internal static byte[] BuildFullSection(int sectionRva)
    {
        byte[] section = new byte[Reserve];
        BuildStub(sectionRva).CopyTo(section, 0);
        BuildPreviewStub(sectionRva + PreviewStubOffset).CopyTo(section, PreviewStubOffset);
        return section;
    }

    private static byte[] JumpTo(int targetRva) =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(targetRva - HookRva - 5)), new byte[] { 0x90, 0x90, 0x90 });

    private static byte[] JumpToPreview(int targetRva) =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(targetRva - PreviewHookRva - 5)));

    internal static int FindSection(byte[] image, out int sectionHeaderOffset, out int rva)
    {
        var pe = new PeImage(image);
        int nt = checked((int)pe.Read32(0x3C)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 40;
            if (Encoding.ASCII.GetString(image, entry, 8).TrimEnd('\0') == SectionName)
            {
                sectionHeaderOffset = entry;
                rva = checked((int)pe.Read32(entry + 12));
                return i;
            }
        }
        sectionHeaderOffset = -1;
        rva = -1;
        return -1;
    }

    internal static bool IsInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        if (FindSection(image, out int header, out int rva) < 0) return false;
        if (pe.Read32(header + 16) < Reserve) return false;
        byte[] expected = BuildFullSection(rva);
        return image.AsSpan(pe.Offset(HookRva, HookLength), HookLength).SequenceEqual(JumpTo(rva))
            && image.AsSpan(pe.Offset(PreviewHookRva, PreviewHookLength), PreviewHookLength).SequenceEqual(JumpToPreview(rva + PreviewStubOffset))
            && image.AsSpan(pe.Offset(rva, Reserve), Reserve).SequenceEqual(expected);
    }

    internal static byte[] Patch(byte[] before, bool install = true)
    {
        var pe = new PeImage(before);
        if (pe.RelocationIntersects(HookRva, HookRva + HookLength))
            throw new InvalidDataException("fullset hook intersects relocation table");
        if (pe.RelocationIntersects(PreviewHookRva, PreviewHookRva + PreviewHookLength))
            throw new InvalidDataException("fullset preview hook intersects relocation table");
        int existingIndex = FindSection(before, out int existingHeader, out int existingRva);
        byte[] hookNow = before.AsSpan(pe.Offset(HookRva, HookLength), HookLength).ToArray();
        byte[] previewNow = before.AsSpan(pe.Offset(PreviewHookRva, PreviewHookLength), PreviewHookLength).ToArray();

        if (!install)
        {
            if (existingIndex < 0 && hookNow.SequenceEqual(OriginalHook) && previewNow.SequenceEqual(OriginalPreviewHook))
                return (byte[])before.Clone();
            if (existingIndex < 0)
                throw new InvalidDataException("unknown fullset hook state; refusing restore");
            bool hookOk = hookNow.SequenceEqual(JumpTo(existingRva)) || hookNow.SequenceEqual(OriginalHook);
            bool previewOk = previewNow.SequenceEqual(JumpToPreview(existingRva + PreviewStubOffset)) || previewNow.SequenceEqual(OriginalPreviewHook);
            if (!hookOk || !previewOk)
                throw new InvalidDataException("unknown fullset hook state; refusing restore");
            byte[] restored = (byte[])before.Clone();
            OriginalHook.CopyTo(restored, pe.Offset(HookRva, HookLength));
            OriginalPreviewHook.CopyTo(restored, pe.Offset(PreviewHookRva, PreviewHookLength));
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(pe.ChecksumOffset), pe.Checksum(restored));
            return restored;
        }

        if (!hookNow.SequenceEqual(OriginalHook) && !(existingIndex >= 0 && hookNow.SequenceEqual(JumpTo(existingRva))))
            throw new InvalidDataException("unexpected bytes at Soldier::applyCostume hook 0x4D8BC1");
        if (!previewNow.SequenceEqual(OriginalPreviewHook) && !(existingIndex >= 0 && previewNow.SequenceEqual(JumpToPreview(existingRva + PreviewStubOffset))))
            throw new InvalidDataException("unexpected bytes at LobbyPreview::applyCostume hook 0x05E39D");

        int nt = checked((int)pe.Read32(0x3C)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        int fileAlignment = checked((int)pe.Read32(opt + 36)), sectionAlignment = checked((int)pe.Read32(opt + 32));
        if (fileAlignment != 0x200 || sectionAlignment != 0x1000)
            throw new InvalidDataException("unsupported PE alignment in BFO.MainDLL.dll");

        if (existingIndex >= 0)
        {
            int oldVs = checked((int)pe.Read32(existingHeader + 8));
            int oldRs = checked((int)pe.Read32(existingHeader + 16));
            int oldRaw = checked((int)pe.Read32(existingHeader + 20));
            byte[] expected = BuildFullSection(existingRva);

            if (oldRs >= Reserve)
            {
                byte[] have = before.AsSpan(pe.Offset(existingRva, Reserve), Reserve).ToArray();
                if (hookNow.SequenceEqual(JumpTo(existingRva))
                    && previewNow.SequenceEqual(JumpToPreview(existingRva + PreviewStubOffset))
                    && have.SequenceEqual(expected))
                    return (byte[])before.Clone();
                byte[] updated = (byte[])before.Clone();
                JumpTo(existingRva).CopyTo(updated, pe.Offset(HookRva, HookLength));
                JumpToPreview(existingRva + PreviewStubOffset).CopyTo(updated, pe.Offset(PreviewHookRva, PreviewHookLength));
                expected.CopyTo(updated, pe.Offset(existingRva, Reserve));
                BinaryPrimitives.WriteUInt32LittleEndian(updated.AsSpan(pe.ChecksumOffset), pe.Checksum(updated));
                return updated;
            }

            // Upgrade trailing V1 .offull (0x200) -> V2 (0x400) in place without moving its RVA.
            if (oldRs != V1Reserve || existingIndex != count - 1 || oldRaw + oldRs != before.Length || oldVs > Reserve)
                throw new InvalidDataException("unsupported existing .offull layout for V2 upgrade");
            int grow = Reserve - oldRs;
            byte[] upgraded = new byte[checked(before.Length + grow)];
            before.CopyTo(upgraded, 0);
            expected.CopyTo(upgraded, oldRaw);
            void Wu(int at, int value) => BinaryPrimitives.WriteUInt32LittleEndian(upgraded.AsSpan(at, 4), unchecked((uint)value));
            Wu(existingHeader + 8, Reserve);
            Wu(existingHeader + 16, Reserve);
            Wu(opt + 4, checked((int)pe.Read32(opt + 4) + grow));
            Wu(opt + 56, Align(existingRva + Reserve, sectionAlignment));
            JumpTo(existingRva).CopyTo(upgraded, pe.Offset(HookRva, HookLength));
            JumpToPreview(existingRva + PreviewStubOffset).CopyTo(upgraded, pe.Offset(PreviewHookRva, PreviewHookLength));
            Wu(pe.ChecksumOffset, unchecked((int)pe.Checksum(upgraded)));
            return upgraded;
        }

        int header = table + count * 40;
        if (header + 40 > pe.Read32(opt + 60) || before.Skip(header).Take(40).Any(b => b != 0))
            throw new InvalidDataException("no free PE section header in BFO.MainDLL.dll");

        int last = table + (count - 1) * 40;
        int newRva = Align(checked((int)(pe.Read32(last + 12) + Math.Max(pe.Read32(last + 8), pe.Read32(last + 16)))), sectionAlignment);
        int newRaw = Align(before.Length, fileAlignment);
        byte[] after = new byte[checked(newRaw + Reserve)];
        before.CopyTo(after, 0);
        BuildFullSection(newRva).CopyTo(after, newRaw);

        Encoding.ASCII.GetBytes(SectionName).CopyTo(after, header);
        void W32(int at, int value) => BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(at, 4), unchecked((uint)value));
        W32(header + 8, Reserve);
        W32(header + 12, newRva);
        W32(header + 16, Reserve);
        W32(header + 20, newRaw);
        W32(header + 36, 0x60000020);
        BinaryPrimitives.WriteUInt16LittleEndian(after.AsSpan(nt + 6, 2), checked((ushort)(count + 1)));
        W32(opt + 4, checked((int)pe.Read32(opt + 4) + Reserve));
        W32(opt + 56, Align(newRva + Reserve, sectionAlignment));
        JumpTo(newRva).CopyTo(after, pe.Offset(HookRva, HookLength));
        JumpToPreview(newRva + PreviewStubOffset).CopyTo(after, pe.Offset(PreviewHookRva, PreviewHookLength));
        W32(pe.ChecksumOffset, unchecked((int)pe.Checksum(after)));
        return after;
    }

    internal static object Describe(byte[] image) => new
    {
        hook_rva = $"0x{HookRva:x}",
        preview_hook_rva = $"0x{PreviewHookRva:x}",
        installed = IsInstalled(image),
        prefix_guard = "cok_aa_"
    };

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新全套服装补丁。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFO.MainDLL.dll"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("运行库必须位于单机版私有目录：" + path);
        byte[] before = File.ReadAllBytes(path), after = Patch(before, install);
        bool changed = !before.SequenceEqual(after);
        string? backup = null;
        if (changed)
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "BFO.MainDLL.dll." + Atomic.Hash(before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("BFO.MainDLL.dll 备份校验失败。");
            Atomic.Write(path, after);
        }
        return new { success = true, path, changed, installed = IsInstalled(after), backup, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after) };
    }
}

// Fixes BFOClient.exe GetSlotIndex (VA 0x004F439E, RVA 0x0F439E) so DRESS
// category2 0x6B (107 = DFS full-set costume) maps to slot 7 instead of -1.
internal static class FullsetEquipPatch
{
    internal const uint ImageBase = 0x400000;
    internal const int HookRva = 0x0F43F6;     // VA 0x4F43F6: dec ecx; jne 0x4F4441; push 6; jmp 0x4F4438
    internal const int HookLength = 7;
    internal const int StubRva = 0x7D0400;     // Unused .oflocal+0x400..+0x4FF window
    internal const int StubReserve = 0x100;
    internal const uint ReturnSlotVa = 0x4F4438; // pop eax; pop ebp; ret
    internal const uint ReturnFailVa = 0x4F4441; // pop ebp; ret (eax == -1 from 0x4F43A4)

    internal static readonly byte[] OriginalHook = Platform.FromHex("4975486a06eb3b");

    internal static byte[] BuildStub(int stubRva = StubRva)
    {
        uint baseVa = ImageBase + (uint)stubRva;
        var code = new List<byte>(32);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var shortFixups = new List<(int pos, string target)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void JmpAbs(uint targetVa)
        {
            uint nextVa = unchecked(baseVa + (uint)code.Count + 5);
            E(0xE9); E(BitConverter.GetBytes(unchecked(targetVa - nextVa)));
        }

        // On entry at 0x4F43F6: ecx = (cat2 - 0x64) - 5 => 1 for DLE (0x6A), 2 for DFS (0x6B).
        E(0x49);                                     // dec ecx (0 for DLE, 1 for DFS)
        E(0x75); shortFixups.Add((code.Count, "check_dfs")); E(0x00);
        E(0x6A, 0x06);                               // push 6 (DLE)
        JmpAbs(ReturnSlotVa);

        Mark("check_dfs");
        E(0x49);                                     // dec ecx (0 for DFS)
        E(0x75); shortFixups.Add((code.Count, "fail")); E(0x00);
        E(0x6A, 0x07);                               // push 7 (DFS full-set)
        JmpAbs(ReturnSlotVa);

        Mark("fail");
        JmpAbs(ReturnFailVa);

        byte[] raw = code.ToArray();
        if (raw.Length > StubReserve) throw new InvalidDataException($"fullset equip stub overflow: {raw.Length}");
        foreach (var (pos, target) in shortFixups)
        {
            int delta = labels[target] - (pos + 1);
            if (delta < -128 || delta > 127) throw new InvalidDataException($"fullset equip branch overflow: {delta}");
            raw[pos] = unchecked((byte)(sbyte)delta);
        }
        return raw;
    }

    private static byte[] JumpToStub() =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(StubRva - HookRva - 5)), new byte[] { 0x90, 0x90 });

    internal static bool IsInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        byte[] stubWant = BuildStub(StubRva);
        byte[] stubHave = image.AsSpan(pe.Offset(StubRva, StubReserve), StubReserve).ToArray();
        return image.AsSpan(pe.Offset(HookRva, HookLength), HookLength).SequenceEqual(JumpToStub())
            && stubHave.AsSpan(0, stubWant.Length).SequenceEqual(stubWant)
            && stubHave.Skip(stubWant.Length).All(b => b == 0);
    }

    internal static byte[] Patch(byte[] before, bool install = true)
    {
        var pe = new PeImage(before);
        int nt = checked((int)pe.Read32(0x3C));
        if (pe.Read32(nt + 24 + 28) != ImageBase)
            throw new InvalidDataException("unsupported fullset equip client base");
        if (pe.RelocationIntersects(HookRva, HookRva + HookLength))
            throw new InvalidDataException("fullset equip hook intersects relocation");

        byte[] hookHave = before.AsSpan(pe.Offset(HookRva, HookLength), HookLength).ToArray();
        byte[] stubHave = before.AsSpan(pe.Offset(StubRva, StubReserve), StubReserve).ToArray();
        byte[] jump = JumpToStub();
        byte[] stubWant = BuildStub(StubRva);
        byte[] padded = Wire.Join(stubWant, new byte[StubReserve - stubWant.Length]);
        bool hooked = hookHave.SequenceEqual(jump);
        bool shipped = hookHave.SequenceEqual(OriginalHook);
        bool stubClean = stubHave.All(b => b == 0);

        if (!install)
        {
            if (shipped && stubClean) return before;
            if (!hooked && !shipped) throw new InvalidDataException("unknown GetSlotIndex bytes at 0x0F43F6");
            var restore = new List<Patch>();
            if (hooked) restore.Add(new(HookRva, hookHave, OriginalHook));
            if (!stubClean) restore.Add(new(StubRva, stubHave, new byte[StubReserve]));
            return NativeFeatures.PatchImage(before, restore.ToArray(), true);
        }

        if (!shipped && !hooked)
            throw new InvalidDataException("unknown GetSlotIndex bytes at 0x0F43F6");
        if (shipped && !stubClean)
            throw new InvalidDataException("unexpected non-zero bytes in .oflocal+0x400 window");
        if (hooked && stubHave.SequenceEqual(padded)) return before;

        var patches = new List<Patch>();
        if (!hooked) patches.Add(new(HookRva, hookHave, jump));
        if (!stubHave.SequenceEqual(padded)) patches.Add(new(StubRva, stubHave, padded));
        return NativeFeatures.PatchImage(before, patches.ToArray(), true);
    }

    internal static object Describe(byte[] image) => new
    {
        hook_rva = $"0x{HookRva:x}",
        stub_rva = $"0x{StubRva:x}",
        installed = IsInstalled(image),
    };

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新全套服装装备槽位补丁。"); } }
        string path = Path.GetFullPath(Path.Combine(root, "runtime", "BFOClient.exe"));
        for (FileSystemInfo? item = new FileInfo(path); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("客户端必须位于单机版私有目录：" + path);
        byte[] before = File.ReadAllBytes(path), after = Patch(before, install);
        bool changed = !before.SequenceEqual(after);
        string? backup = null;
        if (changed)
        {
            backup = Path.Combine(root, "evidence", "launcher-feature-backups", "BFOClient.exe." + Atomic.Hash(before) + ".bak");
            if (!File.Exists(backup)) Atomic.Write(backup, before);
            else if (!File.ReadAllBytes(backup).SequenceEqual(before)) throw new IOException("BFOClient.exe 备份校验失败。");
            Atomic.Write(path, after);
        }
        return new { success = true, path, changed, installed = IsInstalled(after), backup, before_sha256 = Atomic.Hash(before), after_sha256 = Atomic.Hash(after) };
    }
}

internal static class FullsetCostumePatchTests
{
    public static object Run(string root)
    {
        var checks = new List<string>();
        void Need(bool ok, string label) { if (!ok) throw new InvalidDataException("FULLSET TEST FAILED: " + label); checks.Add(label); }

        string path = Path.Combine(root, "runtime", "BFO.MainDLL.dll");
        byte[] orig = File.ReadAllBytes(path);
        byte[] patched = FullsetCostumePatch.Patch(orig, true);
        Need(FullsetCostumePatch.IsInstalled(patched), "V2 fullset patch installs/upgrades cleanly and reports installed");
        byte[] idempotent = FullsetCostumePatch.Patch(patched, true);
        Need(patched.SequenceEqual(idempotent), "V2 fullset patch is idempotent");

        // Verify PE checksum matches
        var pe = new PeImage(patched);
        Need(pe.Read32(pe.ChecksumOffset) == pe.Checksum(patched), "PE checksum updated cleanly");

        // Verify stub length, markers, and position-independence (no relocation hitting either hook or .offull)
        Need(FullsetCostumePatch.FindSection(patched, out int secHeader, out int stubRva) >= 0, "dedicated .offull section present");
        Need(pe.Read32(secHeader + 16) >= FullsetCostumePatch.Reserve, ".offull expanded to 0x400 bytes");
        Need(!pe.RelocationIntersects(FullsetCostumePatch.HookRva, FullsetCostumePatch.HookRva + FullsetCostumePatch.HookLength), "soldier hook avoids relocations");
        Need(!pe.RelocationIntersects(FullsetCostumePatch.PreviewHookRva, FullsetCostumePatch.PreviewHookRva + FullsetCostumePatch.PreviewHookLength), "preview hook avoids relocations");
        Need(!pe.RelocationIntersects(stubRva, stubRva + FullsetCostumePatch.Reserve), "both stubs avoid relocations");
        byte[] stub = patched.AsSpan(pe.Offset(stubRva, FullsetCostumePatch.Reserve), FullsetCostumePatch.Reserve).ToArray();
        Need(Encoding.ASCII.GetString(stub, FullsetCostumePatch.MarkerOffset, 15) == "BFOL_FULLSET_V1", "V1 marker preserved");
        Need(Encoding.ASCII.GetString(stub, FullsetCostumePatch.V2MarkerOffset, 15) == "BFOL_FULLSET_V2", "V2 marker present");
        // GetSlot(kitId, slot, useDefault): the DFS query must push useDefault=0, slot=8, kitId.
        int slotQuery = stub.AsSpan(0, FullsetCostumePatch.MarkerOffset).IndexOf(Platform.FromHex("6a006a08538bc8"));
        Need(slotQuery > 0 && stub.AsSpan(0, FullsetCostumePatch.MarkerOffset).IndexOf(Platform.FromHex("6a086a01538bc8")) < 0,
            "soldier stub queries GetSlot(kitId, 8, 0) in native argument order");
        // Verify [esi+0x354] mirror (mov eax,[eax+0x20]; mov [esi+0x354],eax) and [eax+0x68] null guard.
        Need(stub.AsSpan(0, FullsetCostumePatch.MarkerOffset).IndexOf(Platform.FromHex("8b4020898654030000")) > 0,
            "soldier stub mirrors slot 8 instance into [esi+0x354] for death/transition updates");
        Need(stub.AsSpan(0, FullsetCostumePatch.MarkerOffset).IndexOf(Platform.FromHex("8b506881fa00000100")) > 0,
            "soldier stub guards [Template+0x68] pointer before vtable call");

        // Verify preview loop target 0x05E3A2 remains untouched (8B 47 18)
        Need(patched.AsSpan(pe.Offset(FullsetCostumePatch.PreviewLoopBodyRva, 3), 3).SequenceEqual(Platform.FromHex("8b4718")), "preview loop target 0x05E3A2 untouched");

        // Verify prefix comparison constants match "cok_aa_" and reject "usk_aa_" / "mck_aa_"
        bool Matches(string s)
        {
            if (s.Length < 7) return false;
            byte[] b = Encoding.ASCII.GetBytes(s);
            uint d0 = (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24)) | 0x00202020u;
            uint d1 = ((uint)(b[4] | (b[5] << 8) | (b[6] << 16)) & 0x00FFFFFFu) | 0x00002020u;
            return d0 == 0x5F6B6F63u && d1 == 0x005F6161u;
        }
        foreach (string yes in new[] { "cok_aa_fem_red", "cok_aa_fem_brown", "cok_aa_fem_purple", "cok_aa_fem_junko", "cok_aa_fem_tifa", "COK_AA_MAN_SAFARI", "cok_aa_merc_medic" })
            Need(Matches(yes), "prefix matches " + yes);
        foreach (string no in new[] { "usk_aa_sniper", "mck_aa_sniper", "cok_bd_scientist", "cok_fc_spetzskull", "cok_aa", "cok\x7Faa_" })
            Need(!Matches(no), "prefix rejects " + no);

        // Verify restore returns both hook sites to shipped bytes
        byte[] restored = FullsetCostumePatch.Patch(patched, false);
        var rpe = new PeImage(restored);
        Need(!FullsetCostumePatch.IsInstalled(restored), "restore clears installed flag");
        Need(restored.AsSpan(rpe.Offset(FullsetCostumePatch.HookRva, FullsetCostumePatch.HookLength), FullsetCostumePatch.HookLength)
            .SequenceEqual(FullsetCostumePatch.OriginalHook), "restore puts original 8 soldier hook bytes back");
        Need(restored.AsSpan(rpe.Offset(FullsetCostumePatch.PreviewHookRva, FullsetCostumePatch.PreviewHookLength), FullsetCostumePatch.PreviewHookLength)
            .SequenceEqual(FullsetCostumePatch.OriginalPreviewHook), "restore puts original 5 preview hook bytes back");

        // Verify FullsetEquipPatch on BFOClient.exe
        string clientPath = Path.Combine(root, "runtime", "BFOClient.exe");
        byte[] clientOrig = File.ReadAllBytes(clientPath);
        byte[] clientPatched = FullsetEquipPatch.Patch(clientOrig, true);
        var cpe = new PeImage(clientPatched);
        Need(FullsetEquipPatch.IsInstalled(clientPatched), "FullsetEquipPatch installs cleanly");
        Need(FullsetEquipPatch.Patch(clientPatched, true).SequenceEqual(clientPatched), "FullsetEquipPatch is idempotent");
        Need(cpe.Read32(cpe.ChecksumOffset) == cpe.Checksum(clientPatched), "BFOClient checksum valid after FullsetEquipPatch");
        byte[] clientRestored = FullsetEquipPatch.Patch(clientPatched, false);
        Need(!FullsetEquipPatch.IsInstalled(clientRestored), "FullsetEquipPatch restores cleanly");
        Need(clientRestored.AsSpan(new PeImage(clientRestored).Offset(FullsetEquipPatch.HookRva, FullsetEquipPatch.HookLength), FullsetEquipPatch.HookLength)
            .SequenceEqual(FullsetEquipPatch.OriginalHook), "GetSlotIndex original 7 bytes restored");
        Need(FullsetEquipPatch.Patch(clientRestored, true).SequenceEqual(clientPatched), "FullsetEquipPatch roundtrip exact");

        // Verify SkinnedMeshAlphaTestPatch on BFO.RendDX9.dll (case-insensitive alpha_test + Vsync compatibility)
        string rendPath = Path.Combine(root, "runtime", "BFO.RendDX9.dll");
        byte[] rendOrig = File.ReadAllBytes(rendPath);
        byte[] rendPatched = SkinnedMeshAlphaTestPatch.Patch(rendOrig, true);
        var rdxPe = new PeImage(rendPatched);
        Need(SkinnedMeshAlphaTestPatch.IsInstalled(rendPatched), "SkinnedMeshAlphaTestPatch installs cleanly");
        Need(SkinnedMeshAlphaTestPatch.Patch(rendPatched, true).SequenceEqual(rendPatched), "SkinnedMeshAlphaTestPatch is idempotent");
        Need(rdxPe.Read32(rdxPe.ChecksumOffset) == rdxPe.Checksum(rendPatched), "BFO.RendDX9.dll checksum valid after .ofat");
        Need(SkinnedMeshAlphaTestPatch.FindSection(rendPatched, out _, out int ofatRva) >= 0 && !rdxPe.RelocationIntersects(ofatRva, ofatRva + SkinnedMeshAlphaTestPatch.Reserve), ".ofat avoids relocations");
        Need(!rdxPe.RelocationIntersects(SkinnedMeshAlphaTestPatch.HookRva, SkinnedMeshAlphaTestPatch.HookRva + SkinnedMeshAlphaTestPatch.HookLength), "alpha_test hook avoids relocations");
        byte[] ofatSec = rendPatched.AsSpan(rdxPe.Offset(ofatRva, SkinnedMeshAlphaTestPatch.Reserve), SkinnedMeshAlphaTestPatch.Reserve).ToArray();
        Need(ofatSec.AsSpan(0, SkinnedMeshAlphaTestPatch.MarkerOffset).IndexOf(Platform.FromHex("8d8c2408010000")) >= 0, ".ofat reads std::string at [esp+0x108] (orig [esp+0x100])");
        Need(ofatSec.AsSpan(0, SkinnedMeshAlphaTestPatch.MarkerOffset).IndexOf(Platform.FromHex("8d8c2410010000")) < 0, ".ofat no longer reads stale [esp+0x110]");
        Need(Encoding.ASCII.GetString(ofatSec, SkinnedMeshAlphaTestPatch.MarkerOffset, 20) == "BFOL_SM_ALPHATEST_V2", "BFOL_SM_ALPHATEST_V2 marker present");
        byte[] rendWithVsync = NativeFeatures.PatchImage(rendPatched, NativeFeatures.Vsync, true);
        Need(SkinnedMeshAlphaTestPatch.IsInstalled(rendWithVsync), "SkinnedMeshAlphaTestPatch compatible with Vsync patch");
        byte[] rendRestored = SkinnedMeshAlphaTestPatch.Patch(rendPatched, false);
        Need(!SkinnedMeshAlphaTestPatch.IsInstalled(rendRestored), "SkinnedMeshAlphaTestPatch restores cleanly");
        Need(rendRestored.AsSpan(new PeImage(rendRestored).Offset(SkinnedMeshAlphaTestPatch.HookRva, SkinnedMeshAlphaTestPatch.HookLength), SkinnedMeshAlphaTestPatch.HookLength)
            .SequenceEqual(SkinnedMeshAlphaTestPatch.OriginalHookBytes), "alpha_test original 9 bytes restored");

        // Verify SkinnedMeshShaderPatch on shaders.vfs (vs_2_0 + rashadersm.fx AlphaRef/AlphaFunc/CullMode + rashadersm.mfx CullMode)
        string shaderPath = Path.Combine(root, "runtime", "mods", "bfo", "shaders.vfs");
        byte[] shaderOrig = File.ReadAllBytes(shaderPath);
        byte[] shaderPatched = SkinnedMeshShaderPatch.Patch(shaderOrig, true);
        Need(SkinnedMeshShaderPatch.IsInstalled(shaderPatched), "SkinnedMeshShaderPatch V2 installs cleanly");
        Need(SkinnedMeshShaderPatch.VerifyRaShaderSm(shaderPatched, expectedPatched: true), "rashadersm.fx sets AlphaRef=127, AlphaFunc=GREATER, CullMode=(CullMode) and mfx exposes CullMode");
        Need(SkinnedMeshShaderPatch.Patch(shaderPatched, true).SequenceEqual(shaderPatched), "SkinnedMeshShaderPatch V2 is idempotent");
        byte[] shaderRestored = SkinnedMeshShaderPatch.Patch(shaderPatched, false);
        Need(!SkinnedMeshShaderPatch.IsInstalled(shaderRestored), "SkinnedMeshShaderPatch V2 restores cleanly");
        Need(SkinnedMeshShaderPatch.VerifyStreamCounts(shaderRestored, expectedVs11: true), "restored shaders contain original vs_1_1 counts");
        Need(SkinnedMeshShaderPatch.VerifyRaShaderSm(shaderRestored, expectedPatched: false), "restored rashadersm.fx and .mfx match original");

        // Verify TankHudPatch slot budgets and roundtrip on vehicles.vfs (streaming, <2 MB RAM)
        string vehPath = Path.Combine(root, "runtime", "mods", "bfo", "objects", "vehicles.vfs");
        var tankSlotNotes = TankHudPatch.VerifySlotRoundtrip(vehPath);
        Need(tankSlotNotes.Count == TankHudPatch.Targets.Length, "TankHudPatch verified all 5 tweak slots fit in-place");

        // Verify StabilityPatch + FemaleVoicePatch V3 (incl. 0x1F9DFB ammoType 0|1 + 0x1F9E57 reload local VO) + SquadAutoLeaderPatch on BFO.MainDLL.dll
        byte[] mainWithAll = SquadAutoLeaderPatch.Patch(FemaleVoicePatch.PatchMainDll(StabilityPatch.Patch(patched, true), true), true);
        var mpe = new PeImage(mainWithAll);
        Need(StabilityPatch.IsInstalled(mainWithAll), "StabilityPatch installs cleanly");
        Need(StabilityPatch.Patch(mainWithAll, true).SequenceEqual(mainWithAll), "StabilityPatch is idempotent");
        Need(FemaleVoicePatch.IsHookInstalled(mainWithAll), "FemaleVoicePatch V3 hooks and reload VO patches install cleanly");
        Need(FemaleVoicePatch.IsReloadAmmoTypeInstalled(mainWithAll), "Weapon::reload ammoType 0|1 (0x1F9DFB) installed");
        Need(FemaleVoicePatch.IsReloadLocalVoInstalled(mainWithAll), "Weapon::reload playLocal=1 (0x1F9E57) installed");
        Need(FemaleVoicePatch.PatchMainDll(mainWithAll, true).SequenceEqual(mainWithAll), "FemaleVoicePatch V3 hooks are idempotent");
        Need(SquadAutoLeaderPatch.IsInstalled(mainWithAll), "SquadAutoLeaderPatch installs cleanly");
        Need(SquadAutoLeaderPatch.Patch(mainWithAll, true).SequenceEqual(mainWithAll), "SquadAutoLeaderPatch is idempotent");
        Need(mpe.Read32(mpe.ChecksumOffset) == mpe.Checksum(mainWithAll), "PE checksum valid with fullset + stability + femvoice V3 + squad leader");
        Need(FemaleVoicePatch.FindSection(mainWithAll, out int femHdr, out int femRva) >= 0 && mpe.Read32(femHdr + 16) == FemaleVoicePatch.Reserve && !mpe.RelocationIntersects(femRva, femRva + FemaleVoicePatch.Reserve), ".offem V3 (0xC00) avoids relocations");
        Need(SquadAutoLeaderPatch.FindSection(mainWithAll, out int sqHdr, out int sqRva) >= 0 && mpe.Read32(sqHdr + 16) == SquadAutoLeaderPatch.Reserve && !mpe.RelocationIntersects(sqRva, sqRva + SquadAutoLeaderPatch.Reserve), ".ofsq (0x200) avoids relocations");
        Need(!mpe.RelocationIntersects(SquadAutoLeaderPatch.HookRva, SquadAutoLeaderPatch.HookRva + SquadAutoLeaderPatch.HookLength), "SquadManager::addToSquad hook avoids relocations");
        Need(!mpe.RelocationIntersects(FemaleVoicePatch.DeathHookRva, FemaleVoicePatch.DeathHookRva + FemaleVoicePatch.DeathHookLength), "S_Death hook avoids relocations");
        Need(!mpe.RelocationIntersects(FemaleVoicePatch.InjuryHookRva, FemaleVoicePatch.InjuryHookRva + FemaleVoicePatch.InjuryHookLength), "S_Injury hook avoids relocations");
        Need(!mpe.RelocationIntersects(FemaleVoicePatch.Injury3dHookRva, FemaleVoicePatch.Injury3dHookRva + FemaleVoicePatch.Injury3dHookLength), "S_Injury3d hook avoids relocations");
        Need(!mpe.RelocationIntersects(FemaleVoicePatch.VoHookRva, FemaleVoicePatch.VoHookRva + FemaleVoicePatch.VoHookLength), "VoiceMessages playSoldierVO hook avoids relocations");
        Need(!mpe.RelocationIntersects(FemaleVoicePatch.RadioHookRva, FemaleVoicePatch.RadioHookRva + FemaleVoicePatch.RadioHookLength), "VoiceMessages playRadioMessage hook avoids relocations");
        Need(!mpe.RelocationIntersects(FemaleVoicePatch.ReloadAmmoTypeRva, FemaleVoicePatch.ReloadAmmoTypeRva + FemaleVoicePatch.ReloadAmmoTypeLength), "Weapon::reload ammoType patch avoids relocations");
        Need(!mpe.RelocationIntersects(FemaleVoicePatch.ReloadLocalVoRva, FemaleVoicePatch.ReloadLocalVoRva + FemaleVoicePatch.ReloadLocalVoLength), "Weapon::reload playLocal patch avoids relocations");
        byte[] femSec = mainWithAll.AsSpan(mpe.Offset(femRva, FemaleVoicePatch.Reserve), FemaleVoicePatch.Reserve).ToArray();
        Need(femSec.AsSpan(FemaleVoicePatch.DeathStubOffset, FemaleVoicePatch.VoHelperOffset - FemaleVoicePatch.DeathStubOffset)
            .IndexOf(Platform.FromHex("8d8670feffff")) >= 0, "S_Death stub adjusts esi by -0x190 to recover Soldier*");
        Need(femSec.AsSpan(FemaleVoicePatch.VoHelperOffset, FemaleVoicePatch.VoStubOffset - FemaleVoicePatch.VoHelperOffset)
            .IndexOf(Platform.FromHex("8d94249c000000")) >= 0, "VoHelper uses disp32 for [esp+0x9C] cap");
        Need(femSec.AsSpan(FemaleVoicePatch.InjuryStubOffset, FemaleVoicePatch.Injury3dStubOffset - FemaleVoicePatch.InjuryStubOffset)
            .IndexOf(Platform.FromHex("8d8c2480000000")) >= 0, "S_Injury stub uses disp32 for [esp+0x80]");
        Need(Encoding.ASCII.GetString(femSec, FemaleVoicePatch.MarkerOffset, 16) == "BFOL_FEMVOICE_V3", "BFOL_FEMVOICE_V3 marker present");
        Need(Encoding.ASCII.GetString(femSec, FemaleVoicePatch.FemInjuryStrOffset, 12) == "S_Injury_Fem", "S_Injury_Fem name present");
        Need(Encoding.ASCII.GetString(femSec, FemaleVoicePatch.FemInjury3dStrOffset, 14) == "S_Injury3d_Fem", "S_Injury3d_Fem name present");
        byte[] sqSec = mainWithAll.AsSpan(mpe.Offset(sqRva, SquadAutoLeaderPatch.Reserve), SquadAutoLeaderPatch.Reserve).ToArray();
        Need(Encoding.ASCII.GetString(sqSec, SquadAutoLeaderPatch.MarkerOffset, 20) == "BFOL_SQUAD_LEADER_V1", "BFOL_SQUAD_LEADER_V1 marker present");
        byte[] mainFemRestored = StabilityPatch.Patch(FemaleVoicePatch.PatchMainDll(SquadAutoLeaderPatch.Patch(mainWithAll, false), false), false);
        Need(!StabilityPatch.IsInstalled(mainFemRestored) && !FemaleVoicePatch.IsHookInstalled(mainFemRestored) && !SquadAutoLeaderPatch.IsInstalled(mainFemRestored), "stability, femvoice V3, and squad leader restore cleanly");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(SquadAutoLeaderPatch.HookRva, 8), 8).SequenceEqual(SquadAutoLeaderPatch.OriginalHook), "SquadManager::addToSquad original 8 bytes restored");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(FemaleVoicePatch.ReloadAmmoTypeRva, 5), 5).SequenceEqual(FemaleVoicePatch.OriginalReloadAmmoType), "Weapon::reload ammoType original 5 bytes restored");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(FemaleVoicePatch.ReloadLocalVoRva, 2), 2).SequenceEqual(FemaleVoicePatch.OriginalReloadLocalVo), "Weapon::reload playLocal original 2 bytes restored");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(FemaleVoicePatch.DeathHookRva, 5), 5).SequenceEqual(FemaleVoicePatch.OriginalDeathHook), "S_Death original bytes restored");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(FemaleVoicePatch.InjuryHookRva, 5), 5).SequenceEqual(FemaleVoicePatch.OriginalInjuryHook), "S_Injury original bytes restored");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(FemaleVoicePatch.Injury3dHookRva, 5), 5).SequenceEqual(FemaleVoicePatch.OriginalInjury3dHook), "S_Injury3d original bytes restored");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(FemaleVoicePatch.VoHookRva, 6), 6).SequenceEqual(FemaleVoicePatch.OriginalVoHook), "VoiceMessages playSoldierVO original 6 bytes restored");
        Need(mainFemRestored.AsSpan(new PeImage(mainFemRestored).Offset(FemaleVoicePatch.RadioHookRva, 5), 5).SequenceEqual(FemaleVoicePatch.OriginalRadioHook), "VoiceMessages playRadioMessage original 5 bytes restored");

        // Verify BotPerfPatch V2 (sound.con obstruction disable + cutoff, ai.vfs 350m, tweaks, BFO.AIDLL.dll)
        string settingsPath = Path.Combine(root, "runtime", "mods", "bfo", "settings.vfs");
        string aiPath = Path.Combine(root, "runtime", "mods", "bfo", "ai.vfs");
        string aiDllPath = Path.Combine(root, "runtime", "BFO.AIDLL.dll");
        string weaponsPath = Path.Combine(root, "runtime", "mods", "bfo", "objects", "weapons.vfs");
        string soldiersPath = Path.Combine(root, "runtime", "mods", "bfo", "objects", "soldiers.vfs");
        byte[] settingsOrig = File.ReadAllBytes(settingsPath);
        byte[] aiOrig = File.ReadAllBytes(aiPath);
        byte[] aiDllOrig = File.ReadAllBytes(aiDllPath);
        byte[] settingsPatched = BotPerfPatch.PatchSettingsVfs(settingsOrig, true);
        byte[] aiPatched = BotPerfPatch.PatchAiVfs(aiOrig, true);
        byte[] aiDllPatched = BotPerfPatch.PatchAiDll(aiDllOrig, true);
        byte[] aiDllRestored = BotPerfPatch.PatchAiDll(aiDllPatched, false);
        Need(BotPerfPatch.IsSoundInstalled(settingsPatched), "BotPerfPatch V2 sound.con installs cleanly");
        Need(BotPerfPatch.PatchSettingsVfs(settingsPatched, true).SequenceEqual(settingsPatched), "BotPerfPatch V2 sound.con is idempotent");
        string v1Sample = "vars.set sound-raylength 12\r\nsound.setProperty max-distance-cutoff 0.015\r\nrem === BFOL_PERF_V1 ===\r\nvars.set sound-obstruction-reuse-frames 4\r\nvars.set sound-obstruction-max-reuse-frames 12\r\n";
        string v2FromV1 = BotPerfPatch.TransformSoundCon(v1Sample, true);
        Need(v2FromV1.Contains("rem === BFOL_PERF_V2 ===") && !v2FromV1.Contains("BFOL_PERF_V1") && v2FromV1.Contains("vars.set sound-obstruction-disable 1") && v2FromV1.Contains("sound.setProperty max-distance-cutoff 0.05"), "BotPerfPatch upgrades V1 sound.con cleanly to V2");
        Need(!BotPerfPatch.IsSoundInstalled(BotPerfPatch.PatchSettingsVfs(settingsPatched, false)), "BotPerfPatch V2 sound.con restores cleanly");
        string v2RestoredSample = BotPerfPatch.TransformSoundCon(v2FromV1, false);
        Need(v2RestoredSample.Contains("vars.set sound-raylength 17") && v2RestoredSample.Contains("sound.setProperty max-distance-cutoff 0.015") && !v2RestoredSample.Contains("sound-obstruction-disable"), "BotPerfPatch V2 sound.con restores raylength, cutoff, and removes V2 block");
        Need(BotPerfPatch.IsAiNativeView(aiPatched), "BotPerfPatch aidefaultmultiplayer.ai restores native 350m view distance");
        Need(BotPerfPatch.PatchAiVfs(aiPatched, true).SequenceEqual(aiPatched), "BotPerfPatch aidefaultmultiplayer.ai is idempotent");
        Need(BotPerfPatch.TransformAiDefault("aiSettings.setViewDistance 180", true) == "aiSettings.setViewDistance 350", "BotPerfPatch rewrites legacy 180m view distance back to native 350m");
        Need(BotPerfPatch.TransformAiDefault("aiSettings.setViewDistance 350", false) == "aiSettings.setViewDistance 350", "BotPerfPatch keeps native 350m view distance unchanged on restore");
        string weapSample = "rem ObjectTemplate.castsDynamicShadow 1\r\nObjectTemplate.castsDynamicShadow 1\r\n";
        string weapOn = BotPerfPatch.TransformWeaponTweak(weapSample, true);
        Need(weapOn == "rem ObjectTemplate.castsDynamicShadow 1\r\nObjectTemplate.castsDynamicShadow 0\r\n", "BotPerfPatch weapon tweak disables shadow and preserves comments/CRLF");
        Need(BotPerfPatch.TransformWeaponTweak(weapOn, false) == weapSample, "BotPerfPatch weapon tweak restores exactly");
        string soldSample = "ObjectTemplate.castsDynamicShadow 1\nObjectTemplate.CullRadiusScale 2.5\nGeometryTemplate.setSubGeometryLodDistance 1 0 10\nGeometryTemplate.setSubGeometryLodDistance 1 1 20\n";
        string soldOn = BotPerfPatch.TransformSoldierTweak(soldSample, true);
        Need(soldOn == "ObjectTemplate.castsDynamicShadow 0\nObjectTemplate.CullRadiusScale 1.4\nGeometryTemplate.setSubGeometryLodDistance 1 0 6\nGeometryTemplate.setSubGeometryLodDistance 1 1 12\n", "BotPerfPatch soldier tweak applies shadow/cull/LOD and preserves LF");
        Need(BotPerfPatch.TransformSoldierTweak(soldOn, false) == soldSample, "BotPerfPatch soldier tweak restores exactly");
        Need(BotPerfPatch.IsAiDllNative(aiDllPatched), "BotPerfPatch V4 keeps BFO.AIDLL.dll at native 0.15 budget & queue");
        Need(BotPerfPatch.PatchAiDll(aiDllPatched, true).SequenceEqual(aiDllPatched), "BotPerfPatch V4 AIDLL is idempotent");
        Need(BotPerfPatch.IsAiDllNative(aiDllRestored), "BotPerfPatch V4 AIDLL stays native on restore");
        var aiPeRestored = new PeImage(aiDllRestored);
        Need(aiDllRestored.AsSpan(aiPeRestored.Offset(BotPerfPatch.AiQueueHookRva, BotPerfPatch.AiQueueHookLen), BotPerfPatch.AiQueueHookLen).SequenceEqual(BotPerfPatch.AiOriginalQueueHook), "AIDLL queue hook original bytes restored");
        Need(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(aiDllRestored.AsSpan(aiPeRestored.Offset(BotPerfPatch.AiBudgetDoubleRva, 8), 8)) == BotPerfPatch.AiBudgetOrigBits, "AIDLL budget double restored to 0.15");
        var weapState = BotPerfPatch.FastCheckWeapons(weaponsPath);
        var vehState = BotPerfPatch.FastCheckVehicles(Path.Combine(root, "runtime", "mods", "bfo", "objects", "vehicles.vfs"));
        var soldState = BotPerfPatch.FastCheckSoldiers(soldiersPath);
        byte[] bootOrig = File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "bootstrapper.vfs"));
        byte[] bootPatched = BotPerfPatch.PatchBootstrapperVfs(bootOrig, true);
        Need(BotPerfPatch.IsRagdollInstalled(bootPatched), "BotPerfPatch V3 bootstrapper.vfs init.con installs cleanly");
        Need(BotPerfPatch.PatchBootstrapperVfs(bootPatched, true).SequenceEqual(bootPatched), "BotPerfPatch V3 init.con is idempotent");
        Need(!BotPerfPatch.IsRagdollInstalled(BotPerfPatch.PatchBootstrapperVfs(bootPatched, false)), "BotPerfPatch V3 init.con restores cleanly");
        string vehSample = "rem ObjectTemplate.castsDynamicShadow 1\r\nObjectTemplate.castsDynamicShadow 1\r\n";
        string vehOn = BotPerfPatch.TransformVehicleTweak(vehSample, true);
        Need(vehOn == "rem ObjectTemplate.castsDynamicShadow 1\r\nObjectTemplate.castsDynamicShadow 0\r\n" && BotPerfPatch.TransformVehicleTweak(vehOn, false) == vehSample, "BotPerfPatch V3 vehicle tweak round-trips cleanly");

        return new
        {
            success = true,
            checks,
            stub_rva = $"0x{stubRva:x}",
            preview_stub_rva = $"0x{stubRva + FullsetCostumePatch.PreviewStubOffset:x}",
            installed_on_disk = FullsetCostumePatch.IsInstalled(orig),
            equip_installed_on_disk = FullsetEquipPatch.IsInstalled(clientOrig),
            sm_alphatest_installed_on_disk = SkinnedMeshAlphaTestPatch.IsInstalled(rendOrig),
            shader_installed_on_disk = SkinnedMeshShaderPatch.IsInstalled(shaderOrig),
            tank_hud_installed_on_disk = TankHudPatch.CheckState(vehPath).Installed,
            tank_hud_native_original = !TankHudPatch.CheckState(vehPath).AnyInstalled,
            tank_hud_slot_notes = tankSlotNotes,
            stability_installed_on_disk = StabilityPatch.IsInstalled(orig),
            femvoice_hook_installed_on_disk = FemaleVoicePatch.IsHookInstalled(orig),
            reload_ammo_type_installed_on_disk = FemaleVoicePatch.IsReloadAmmoTypeInstalled(orig),
            reload_local_vo_installed_on_disk = FemaleVoicePatch.IsReloadLocalVoInstalled(orig),
            squad_auto_leader_installed_on_disk = SquadAutoLeaderPatch.IsInstalled(orig),
            bot_perf_sound_installed_on_disk = BotPerfPatch.IsSoundInstalled(settingsOrig),
            bot_perf_ragdoll_installed_on_disk = BotPerfPatch.IsRagdollInstalled(bootOrig),
            bot_perf_ai_native_view_on_disk = BotPerfPatch.IsAiNativeView(aiOrig),
            bot_perf_ai_dll_installed_on_disk = BotPerfPatch.IsAiDllInstalled(aiDllOrig),
            bot_perf_weapons_shadow_off_on_disk = weapState.Installed,
            bot_perf_weapons_pending = weapState.Pending,
            bot_perf_vehicles_shadow_off_on_disk = vehState.Installed,
            bot_perf_vehicles_pending = vehState.Pending,
            bot_perf_soldiers_installed_on_disk = soldState.Installed,
            bot_perf_soldiers_pending = soldState.Pending,
        };
    }
}
