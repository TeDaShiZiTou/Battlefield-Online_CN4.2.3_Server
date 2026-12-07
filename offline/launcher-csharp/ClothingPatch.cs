namespace BfoOffline;

// Native per-army, per-class costume resolver at GameStage::vtable[5] (0x478CB1).
//
// Verified against BFOClient.exe (ImageBase 0x400000, IMAGE_FILE_RELOCS_STRIPPED),
// BFO.MainDLL.dll, and full-live.dmp:
//
//   BFO.MainDLL.dll has four callers of GameStage::vtable[5](backendId, kitId, CostumeDesc*):
//     - 0x1005E390 -> 0x100ADB00 (invoked synchronously from BFOClient.exe 0x00413EF6
//       for EVERY lobby/waiting-room/shop/warehouse 3D preview refresh): passes
//       backendId = 0, kitId = 0, and a static CostumeDesc* (0x10C2029C).
//     - 0x1036DF59 (GameServer::createLocalPlayer -> 0x1036DF10): runs for the local
//       listen-server host in both local PvP and Training, looping kitId = 0..6 and
//       passing backendId = 0 (Player::getBackendId() at [player+0x52C] is 0 on the
//       listen-server local player, and patch_training_callback.py also emits push 0).
//     - 0x1036EF64 (GameServer::activateClientLoadCompleteEvt -> 0x1036EC60): runs for
//       remote UDP connections with non-zero backendId; skipped for the local host.
//     - 0x1062AEDC (non-AI player sync loop -> 0x1062AE60): passes player->getBackendId(),
//       which is also 0 for the local listen-server host.
//
//   The shipped 28-byte callback at 0x478CB1 ignores backendId and kitId and
//   unconditionally dumps the single lobby preview buffer ([0x831700]+0x08) via
//   0x413F11 into all 7 classes. Whenever the lobby preview held a different
//   team or class than the PvP room's army (UserInfo+0xD4), the player spawned
//   with the stale preview's body geometry (including identical 1P arms/sleeves
//   across both factions via Soldier::applyCostume at 0x104D88E0 -> 0x104D8D58)
//   and lost per-class warehouse cosmetics.
//
//   Because lobby/waiting-room/shop/warehouse 3D previews ALSO hit 0x478CB1 with
//   (backendId=0, kitId=0) via 0x413EF6 -> 0x1005E390 -> 0x100ADB00, and because
//   RoomData->localBackendId and UserInfo->nArmyTeam stay non-zero after the first
//   match, we MUST gate on BFOClient.exe's StageManager ([0x8316EC]) current stage
//   name std::string at +0x6C (updated at 0x41EFF6 BEFORE both OnExit and OnEnter).
//   Checking:
//     kitId < 7 && StageManager->m_strCurrentStage == "Game"
//     && localBackendId != 0 && (backendId == 0 || backendId == localBackendId)
//     && (nArmyTeam == 1 || nArmyTeam == 2)
//   resolves the local player inside an active match ("Game" stage) from the active
//   army and saved per-class wardrobe, while keeping ALL UI 3D previews (Lobby,
//   WaitingRoom, PvEWaitingRoom, Shop, Inventory, InfoCenter, GashaShop), remote
//   peers, unset nArmyTeam, and out-of-range kits on the shipped 0x413F11 path.
//
// For the PvP local human, the helper in .oflocal+0x900 (RVA 0x7D0900, 0x700 B):
//   1. Reads UserInfo->nArmyTeam ([0x83CE9C]+0xD4): 1 = MEC (+0x104), 2 = US (+0x7E8).
//   2. Loads the 9 MSVC9 std::string defaults from [0x831700] + table + kitId * 0xFC.
//   3. Walks UserInfo->charinfo (+0x54C..+0x550, stride 0x110, match [entry+0x28]==charId)
//      and its dress row for kitId (+0x84..+0x88, stride 0x40, [row+0x38]==kitId).
//   4. Applies native sniper slot exclusions (0x413DEF: kitId == 4, j in {0,4,5} -> "").
//   5. Resolves each non-zero dress serial through inven (+0x74..+0x78, stride 0x58,
//      serial at +0x0C, itemCode at +0x10) and native ItemInfo lookup 0x4385EB(itemCode)
//      (std::wstring backend_id at +0x70), skipping "_default" (0x414193) so team
//      defaults (mck_bd_lite / usk_bd_lite, including 1P sleeves) remain intact.
//   6. Emits all 9 slots via CostumeDesc->vtable[0](slot, c_str) identically to 0x413F11.
internal static class ClothingPatch
{
    internal const uint ImageBase = 0x400000;
    internal const int Hook = 0x78CB1;
    internal const int HelperOffsetInSection = 0x900;
    internal const int HelperReserve = 0x700;

    internal const uint RoomDataGlobalVa = 0x83CEA0;      // [RoomData+0x24] u16 localBackendId
    internal const uint UserInfoGlobalVa = 0x83CE9C;      // +0x0C charId, +0xD4 nArmyTeam, +0x54C charinfo vec
    internal const uint AppearanceGlobalVa = 0x831700;    // +0x104 MEC defaults, +0x7E8 US defaults
    internal const uint StageManagerGlobalVa = 0x8316EC;  // +0x6C std::string m_strCurrentStage (updated at 0x41EFF6)
    internal const uint FindItemInfoVa = 0x4385EB;        // __stdcall ItemInfo*(uint32 itemCode)
    internal const uint PreviewFillVa = 0x413F11;         // __thiscall bool(CostumeDesc*)

    // Shipped 7-byte prologue at 0x478CB1: push ebp; mov ebp,esp; cmp dword ptr [ebp+10h],0
    internal static readonly byte[] Original = Platform.FromHex("558bec837d1000");

    internal static byte[] BuildHelper(
        uint helperVa,
        uint roomDataVa = RoomDataGlobalVa,
        uint userInfoVa = UserInfoGlobalVa,
        uint appearVa = AppearanceGlobalVa,
        uint findItemVa = FindItemInfoVa,
        uint previewFillVa = PreviewFillVa,
        uint stageMgrVa = StageManagerGlobalVa)
    {
        var code = new List<byte>(512);
        var labels = new Dictionary<string, int>();
        var relFixups = new List<(int pos, string target)>();
        var absFixups = new List<(int pos, string target)>();

        void Mark(string name) => labels[name] = code.Count;
        void Emit(params byte[] bytes) => code.AddRange(bytes);
        void EmitU32(uint value) => code.AddRange(BitConverter.GetBytes(value));
        void Jmp(string target) { Emit(0xE9); relFixups.Add((code.Count, target)); EmitU32(0); }
        void Jcc(byte op2, string target) { Emit(0x0F, op2); relFixups.Add((code.Count, target)); EmitU32(0); }
        void CallAbs(uint targetVa)
        {
            uint nextVa = unchecked(helperVa + (uint)code.Count + 5);
            Emit(0xE8);
            EmitU32(unchecked(targetVa - nextVa));
        }
        void EmitLabelVa(string target) { absFixups.Add((code.Count, target)); EmitU32(0); }

        // Prologue & fixed stack frame:
        //   [ebp-0x24 .. ebp-0x04]  const char* ptrs[9]
        //   [ebp-0x28]              invBegin
        //   [ebp-0x2C]              invEnd
        //   [ebp-0x30]              slotsBegin
        //   [ebp-0x34]              slotsCount
        //   [ebp-0x38]              j (0..7)
        //   [ebp-0x3C]              emitFailures
        //   [ebp-0x23C .. ebp-0x3D] char narrowBufs[8][64]
        Emit(0x55, 0x8B, 0xEC);                                 // push ebp; mov ebp,esp
        Emit(0x81, 0xEC, 0x3C, 0x02, 0x00, 0x00);               // sub esp,0x23C
        Emit(0x53, 0x56, 0x57);                                 // push ebx; push esi; push edi

        Emit(0x8B, 0x45, 0x10);                                 // mov eax,[ebp+0x10] (outDesc)
        Emit(0x85, 0xC0);                                       // test eax,eax
        Jcc(0x85, "check_local");                               // jnz check_local
        Emit(0x32, 0xC0);                                       // xor al,al
        Jmp("epilogue");

        Mark("check_local");
        Emit(0x83, 0x7D, 0x0C, 0x07);                           // cmp dword ptr [ebp+0x0C],7 (kitId)
        Jcc(0x83, "fallback_preview");                          // jae fallback_preview

        // Gate strictly on StageManager->m_strCurrentStage ([0x8316EC]+0x6C) == "Game".
        // Updated at 0x41EFF6 before OnExit/OnEnter, so Lobby/WaitingRoom/Shop/Inventory
        // 3D previews (which call 0x413EF6 -> 0x1005E390 -> 0x100ADB00 -> 0x478CB1(0,0))
        // always fall through to the preview buffer (0x413F11).
        Emit(0xA1); EmitU32(stageMgrVa);                        // mov eax,[stageMgrVa]
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "fallback_preview");                          // jb fallback_preview
        Emit(0x83, 0xB8, 0x80, 0x00, 0x00, 0x00, 0x04);         // cmp dword ptr [eax+0x80],4 (_Mysize)
        Jcc(0x85, "fallback_preview");                          // jne fallback_preview
        Emit(0x83, 0xB8, 0x84, 0x00, 0x00, 0x00, 0x10);         // cmp dword ptr [eax+0x84],0x10 (_Myres)
        Jcc(0x82, "stage_inline");                              // jb stage_inline
        Emit(0x8B, 0x50, 0x70);                                 // mov edx,[eax+0x70] (heap _Ptr)
        Emit(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);               // cmp edx,0x10000
        Jcc(0x82, "fallback_preview");                          // jb fallback_preview
        Jmp("stage_cmp");

        Mark("stage_inline");
        Emit(0x8D, 0x50, 0x70);                                 // lea edx,[eax+0x70] (inline _Buf)

        Mark("stage_cmp");
        Emit(0x81, 0x3A, 0x47, 0x61, 0x6D, 0x65);               // cmp dword ptr [edx],"Game"
        Jcc(0x85, "fallback_preview");                          // jne fallback_preview

        Emit(0x8B, 0x15); EmitU32(roomDataVa);                  // mov edx,[roomDataVa]
        Emit(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);               // cmp edx,0x10000
        Jcc(0x82, "fallback_preview");                          // jb fallback_preview
        Emit(0x0F, 0xB7, 0x4A, 0x24);                           // movzx ecx,word ptr [edx+0x24]
        Emit(0x85, 0xC9);                                       // test ecx,ecx
        Jcc(0x84, "fallback_preview");                          // jz fallback_preview

        Emit(0x8B, 0x45, 0x08);                                 // mov eax,[ebp+0x08] (backendId)
        Emit(0x85, 0xC0);                                       // test eax,eax
        Jcc(0x84, "check_army");                                // jz check_army (listen-server local host)
        Emit(0x39, 0xC1);                                       // cmp ecx,eax
        Jcc(0x85, "fallback_preview");                          // jne fallback_preview

        Mark("check_army");

        Emit(0x8B, 0x1D); EmitU32(userInfoVa);                  // mov ebx,[userInfoVa]
        Emit(0x81, 0xFB, 0x00, 0x00, 0x01, 0x00);               // cmp ebx,0x10000
        Jcc(0x82, "fallback_preview");                          // jb fallback_preview
        Emit(0x8B, 0x83, 0xD4, 0x00, 0x00, 0x00);               // mov eax,[ebx+0xD4] (nArmyTeam)
        Emit(0x83, 0xF8, 0x01);                                 // cmp eax,1
        Jcc(0x84, "team1");                                     // je team1
        Emit(0x83, 0xF8, 0x02);                                 // cmp eax,2
        Jcc(0x85, "fallback_preview");                          // jne fallback_preview
        Emit(0xBA, 0xE8, 0x07, 0x00, 0x00);                     // mov edx,0x7E8 (Team 2 US)
        Jmp("have_table");

        Mark("team1");
        Emit(0xBA, 0x04, 0x01, 0x00, 0x00);                     // mov edx,0x104 (Team 1 MEC)

        Mark("have_table");
        Emit(0x8B, 0x35); EmitU32(appearVa);                    // mov esi,[appearVa]
        Emit(0x81, 0xFE, 0x00, 0x00, 0x01, 0x00);               // cmp esi,0x10000
        Jcc(0x82, "fallback_preview");                          // jb fallback_preview
        Emit(0x01, 0xD6);                                       // add esi,edx
        Emit(0x69, 0x45, 0x0C, 0xFC, 0x00, 0x00, 0x00);         // imul eax,[ebp+0x0C],0xFC
        Emit(0x01, 0xC6);                                       // add esi,eax

        // Step A: Load 9 MSVC9 std::string defaults from (army, kitId) table.
        Emit(0x31, 0xC9);                                       // xor ecx,ecx
        Mark("loop_def");
        Emit(0x83, 0x7E, 0x18, 0x10);                           // cmp dword ptr [esi+0x18],0x10 (_Myres)
        Jcc(0x82, "def_inline");                                // jb def_inline
        Emit(0x8B, 0x46, 0x04);                                 // mov eax,[esi+0x04] (heap _Ptr)
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x83, "def_store");                                 // jae def_store
        Emit(0xB8); EmitLabelVa("empty_str");                   // mov eax,empty_str
        Jmp("def_store");

        Mark("def_inline");
        Emit(0x8D, 0x46, 0x04);                                 // lea eax,[esi+0x04] (inline _Buf)

        Mark("def_store");
        Emit(0x89, 0x44, 0x8D, 0xDC);                           // mov [ebp+ecx*4-0x24],eax
        Emit(0x83, 0xC6, 0x1C);                                 // add esi,0x1C
        Emit(0x41);                                             // inc ecx
        Emit(0x83, 0xF9, 0x09);                                 // cmp ecx,9
        Jcc(0x82, "loop_def");                                  // jb loop_def

        // Step B: Locate charinfo entry matching UserInfo->charId (+0x0C).
        Emit(0x8B, 0x53, 0x0C);                                 // mov edx,[ebx+0x0C] (charId)
        Emit(0x8B, 0xB3, 0x4C, 0x05, 0x00, 0x00);               // mov esi,[ebx+0x54C] (begin)
        Emit(0x8B, 0xBB, 0x50, 0x05, 0x00, 0x00);               // mov edi,[ebx+0x550] (end)
        Emit(0x81, 0xFE, 0x00, 0x00, 0x01, 0x00);               // cmp esi,0x10000
        Jcc(0x82, "emit_slots");
        Emit(0x39, 0xF7);                                       // cmp edi,esi
        Jcc(0x82, "emit_slots");
        Emit(0x89, 0xF8, 0x29, 0xF0);                           // mov eax,edi; sub eax,esi
        Emit(0x3D, 0x00, 0x22, 0x00, 0x00);                     // cmp eax,0x2200 (32*0x110)
        Jcc(0x87, "emit_slots");                                // ja emit_slots

        Mark("loop_char");
        Emit(0x8D, 0x86, 0x10, 0x01, 0x00, 0x00);               // lea eax,[esi+0x110]
        Emit(0x39, 0xF8);                                       // cmp eax,edi
        Jcc(0x87, "emit_slots");                                // ja emit_slots
        Emit(0x39, 0x56, 0x28);                                 // cmp [esi+0x28],edx
        Jcc(0x84, "found_char");                                // je found_char
        Emit(0x89, 0xC6);                                       // mov esi,eax
        Jmp("loop_char");

        // Step C: Save inventory vector bounds and find dress row for kitId.
        Mark("found_char");
        Emit(0x83, 0x65, 0xD8, 0x00);                           // and dword ptr [ebp-0x28],0 (invBegin)
        Emit(0x83, 0x65, 0xD4, 0x00);                           // and dword ptr [ebp-0x2C],0 (invEnd)
        Emit(0x8B, 0x46, 0x74);                                 // mov eax,[esi+0x74] (inven.begin)
        Emit(0x8B, 0x4E, 0x78);                                 // mov ecx,[esi+0x78] (inven.end)
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "skip_inv_save");
        Emit(0x39, 0xC1);                                       // cmp ecx,eax
        Jcc(0x82, "skip_inv_save");
        Emit(0x89, 0xCA, 0x29, 0xC2);                           // mov edx,ecx; sub edx,eax
        Emit(0x81, 0xFA, 0x00, 0xC0, 0x02, 0x00);               // cmp edx,0x2C000 (2048*0x58)
        Jcc(0x87, "skip_inv_save");
        Emit(0x89, 0x45, 0xD8);                                 // mov [ebp-0x28],eax
        Emit(0x89, 0x4D, 0xD4);                                 // mov [ebp-0x2C],ecx

        Mark("skip_inv_save");
        Emit(0x8B, 0x86, 0x84, 0x00, 0x00, 0x00);               // mov eax,[esi+0x84] (dress.begin)
        Emit(0x8B, 0xBE, 0x88, 0x00, 0x00, 0x00);               // mov edi,[esi+0x88] (dress.end)
        Emit(0x89, 0xC6);                                       // mov esi,eax
        Emit(0x81, 0xFE, 0x00, 0x00, 0x01, 0x00);               // cmp esi,0x10000
        Jcc(0x82, "emit_slots");
        Emit(0x39, 0xF7);                                       // cmp edi,esi
        Jcc(0x82, "emit_slots");
        Emit(0x89, 0xF8, 0x29, 0xF0);                           // mov eax,edi; sub eax,esi
        Emit(0x3D, 0x00, 0x08, 0x00, 0x00);                     // cmp eax,0x800 (32*0x40)
        Jcc(0x87, "emit_slots");
        Emit(0x8B, 0x55, 0x0C);                                 // mov edx,[ebp+0x0C] (kitId)

        Mark("loop_dress");
        Emit(0x8D, 0x46, 0x40);                                 // lea eax,[esi+0x40]
        Emit(0x39, 0xF8);                                       // cmp eax,edi
        Jcc(0x87, "emit_slots");
        Emit(0x39, 0x56, 0x38);                                 // cmp [esi+0x38],edx
        Jcc(0x84, "found_dress");
        Emit(0x89, 0xC6);                                       // mov esi,eax
        Jmp("loop_dress");

        // Step D: Overlay dress slots j = 0..min(count, 8)-1.
        Mark("found_dress");
        Emit(0x8B, 0x46, 0x10);                                 // mov eax,[esi+0x10] (slots.begin)
        Emit(0x8B, 0x56, 0x14);                                 // mov edx,[esi+0x14] (slots.end)
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "emit_slots");
        Emit(0x39, 0xC2);                                       // cmp edx,eax
        Jcc(0x86, "emit_slots");                                // jbe emit_slots
        Emit(0x29, 0xC2);                                       // sub edx,eax
        Emit(0x83, 0xFA, 0x40);                                 // cmp edx,0x40 (max 16 dwords)
        Jcc(0x87, "emit_slots");
        Emit(0xC1, 0xEA, 0x02);                                 // shr edx,2 (count)
        Emit(0x83, 0xFA, 0x08);                                 // cmp edx,8
        Jcc(0x86, "count_ok");                                  // jbe count_ok
        Emit(0xBA, 0x08, 0x00, 0x00, 0x00);                     // mov edx,8

        Mark("count_ok");
        Emit(0x89, 0x45, 0xD0);                                 // mov [ebp-0x30],eax (slotsBegin)
        Emit(0x89, 0x55, 0xCC);                                 // mov [ebp-0x34],edx (slotsCount)
        Emit(0x83, 0x65, 0xC8, 0x00);                           // and dword ptr [ebp-0x38],0 (j = 0)

        Mark("loop_j");
        Emit(0x8B, 0x45, 0xC8);                                 // mov eax,[ebp-0x38] (j)
        Emit(0x3B, 0x45, 0xCC);                                 // cmp eax,[ebp-0x34]
        Jcc(0x83, "emit_slots");                                // jae emit_slots
        Emit(0x0F, 0xB6, 0x98); EmitLabelVa("slot_map");        // movzx ebx,byte ptr [eax+slot_map]

        // Native sniper exclusion (0x413DEF): kitId == 4 && j in {0, 4, 5} -> ""
        Emit(0x83, 0x7D, 0x0C, 0x04);                           // cmp dword ptr [ebp+0x0C],4
        Jcc(0x85, "not_sniper_excl");
        Emit(0x85, 0xC0);                                       // test eax,eax (j == 0)
        Jcc(0x84, "do_sniper_excl");
        Emit(0x83, 0xF8, 0x04);                                 // cmp eax,4
        Jcc(0x84, "do_sniper_excl");
        Emit(0x83, 0xF8, 0x05);                                 // cmp eax,5
        Jcc(0x85, "not_sniper_excl");

        Mark("do_sniper_excl");
        Emit(0xC7, 0x44, 0x9D, 0xDC); EmitLabelVa("empty_str"); // mov dword ptr [ebp+ebx*4-0x24],empty_str
        Jmp("next_j");

        Mark("not_sniper_excl");
        Emit(0x8B, 0x4D, 0xD0);                                 // mov ecx,[ebp-0x30] (slotsBegin)
        Emit(0x8B, 0x14, 0x81);                                 // mov edx,[ecx+eax*4] (serial)
        Emit(0x85, 0xD2);                                       // test edx,edx
        Jcc(0x84, "next_j");                                    // jz next_j

        // Resolve serial -> itemCode from charinfo->inven vector (stride 0x58).
        Emit(0x8B, 0x75, 0xD8);                                 // mov esi,[ebp-0x28] (invBegin)
        Emit(0x8B, 0x7D, 0xD4);                                 // mov edi,[ebp-0x2C] (invEnd)
        Emit(0x85, 0xF6);                                       // test esi,esi
        Jcc(0x84, "next_j");

        Mark("loop_inv");
        Emit(0x8D, 0x46, 0x58);                                 // lea eax,[esi+0x58]
        Emit(0x39, 0xF8);                                       // cmp eax,edi
        Jcc(0x87, "next_j");                                    // ja next_j
        Emit(0x39, 0x56, 0x0C);                                 // cmp [esi+0x0C],edx
        Jcc(0x84, "found_inv");
        Emit(0x89, 0xC6);                                       // mov esi,eax
        Jmp("loop_inv");

        Mark("found_inv");
        Emit(0x8B, 0x46, 0x10);                                 // mov eax,[esi+0x10] (itemCode)
        Emit(0x85, 0xC0);                                       // test eax,eax
        Jcc(0x84, "next_j");
        Emit(0x50);                                             // push eax
        CallAbs(findItemVa);                                    // call 0x4385EB (ret 4)
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "next_j");
        Emit(0x83, 0x78, 0x04, 0x00);                           // cmp dword ptr [eax+0x04],0
        Jcc(0x84, "next_j");

        // Narrow std::wstring backend_id at [eax+0x70] into narrowBufs[j].
        Emit(0x8B, 0x88, 0x84, 0x00, 0x00, 0x00);               // mov ecx,[eax+0x84] (_Mysize)
        Emit(0x85, 0xC9);                                       // test ecx,ecx
        Jcc(0x84, "next_j");
        Emit(0x83, 0xF9, 0x3F);                                 // cmp ecx,63
        Jcc(0x87, "next_j");
        Emit(0x83, 0xB8, 0x88, 0x00, 0x00, 0x00, 0x08);         // cmp dword ptr [eax+0x88],8 (_Myres)
        Jcc(0x82, "wide_inline");
        Emit(0x8B, 0x70, 0x74);                                 // mov esi,[eax+0x74] (heap wchar_t*)
        Emit(0x81, 0xFE, 0x00, 0x00, 0x01, 0x00);               // cmp esi,0x10000
        Jcc(0x82, "next_j");
        Jmp("wide_ready");

        Mark("wide_inline");
        Emit(0x8D, 0x70, 0x74);                                 // lea esi,[eax+0x74]

        Mark("wide_ready");
        Emit(0x8B, 0x45, 0xC8);                                 // mov eax,[ebp-0x38] (j)
        Emit(0xC1, 0xE0, 0x06);                                 // shl eax,6 (j * 64)
        Emit(0x8D, 0xBC, 0x05, 0xC4, 0xFD, 0xFF, 0xFF);         // lea edi,[ebp+eax-0x23C]
        Emit(0x31, 0xD2);                                       // xor edx,edx

        Mark("loop_narrow");
        Emit(0x0F, 0xB7, 0x04, 0x56);                           // movzx eax,word ptr [esi+edx*2]
        Emit(0x85, 0xC0);                                       // test eax,eax
        Jcc(0x84, "next_j");
        Emit(0x83, 0xF8, 0x7F);                                 // cmp eax,0x7F
        Jcc(0x87, "next_j");
        Emit(0x88, 0x04, 0x17);                                 // mov [edi+edx],al
        Emit(0x42);                                             // inc edx
        Emit(0x39, 0xCA);                                       // cmp edx,ecx
        Jcc(0x82, "loop_narrow");
        Emit(0xC6, 0x04, 0x0F, 0x00);                           // mov byte ptr [edi+ecx],0

        // Native "_default" skip (0x414193 + 0x78318C).
        Emit(0x83, 0xF9, 0x08);                                 // cmp ecx,8
        Jcc(0x85, "apply_override");
        Emit(0x81, 0x3F, 0x5F, 0x64, 0x65, 0x66);               // cmp dword ptr [edi],"_def"
        Jcc(0x85, "apply_override");
        Emit(0x81, 0x7F, 0x04, 0x61, 0x75, 0x6C, 0x74);         // cmp dword ptr [edi+4],"ault"
        Jcc(0x84, "next_j");

        Mark("apply_override");
        Emit(0x89, 0x7C, 0x9D, 0xDC);                           // mov [ebp+ebx*4-0x24],edi

        Mark("next_j");
        Emit(0xFF, 0x45, 0xC8);                                 // inc dword ptr [ebp-0x38]
        Jmp("loop_j");

        // Step E: Emit all 9 costume slots via outDesc->vtable[0](slot, c_str).
        Mark("emit_slots");
        Emit(0x8B, 0x5D, 0x10);                                 // mov ebx,[ebp+0x10] (outDesc)
        Emit(0x83, 0x65, 0xC4, 0x00);                           // and dword ptr [ebp-0x3C],0 (failures)
        Emit(0x31, 0xF6);                                       // xor esi,esi (slot = 0)

        Mark("loop_emit");
        Emit(0xFF, 0x45, 0xC4);                                 // inc dword ptr [ebp-0x3C]
        Emit(0x8B, 0x3B);                                       // mov edi,[ebx] (vtable)
        Emit(0xFF, 0x74, 0xB5, 0xDC);                           // push dword ptr [ebp+esi*4-0x24]
        Emit(0x56);                                             // push esi
        Emit(0x8B, 0xCB);                                       // mov ecx,ebx
        Emit(0xFF, 0x17);                                       // call dword ptr [edi]
        Emit(0x84, 0xC0);                                       // test al,al
        Jcc(0x84, "emit_next");
        Emit(0xFF, 0x4D, 0xC4);                                 // dec dword ptr [ebp-0x3C]

        Mark("emit_next");
        Emit(0x46);                                             // inc esi
        Emit(0x83, 0xFE, 0x09);                                 // cmp esi,9
        Jcc(0x82, "loop_emit");
        Emit(0x31, 0xC0);                                       // xor eax,eax
        Emit(0x39, 0x45, 0xC4);                                 // cmp [ebp-0x3C],eax
        Emit(0x0F, 0x94, 0xC0);                                 // sete al
        Jmp("epilogue");

        // Fallback for non-PvP / preview / training / invalid army: shipped 0x413F11.
        Mark("fallback_preview");
        Emit(0x8B, 0x0D); EmitU32(appearVa);                    // mov ecx,[appearVa]
        Emit(0x85, 0xC9);                                       // test ecx,ecx
        Jcc(0x84, "fail_ret");
        Emit(0xFF, 0x75, 0x10);                                 // push dword ptr [ebp+0x10]
        CallAbs(previewFillVa);                                 // call 0x413F11 (ret 4)
        Jmp("epilogue");

        Mark("fail_ret");
        Emit(0x32, 0xC0);                                       // xor al,al

        Mark("epilogue");
        Emit(0x5F, 0x5E, 0x5B);                                 // pop edi; pop esi; pop ebx
        Emit(0x8B, 0xE5, 0x5D, 0xC2, 0x0C, 0x00);               // mov esp,ebp; pop ebp; ret 0x0C

        // Embedded read-only tables (native dress index 0..7 -> CostumeDesc slot 1..8 from 0x413D19).
        Mark("slot_map");
        Emit(3, 2, 1, 4, 5, 6, 7, 8);
        Mark("empty_str");
        Emit(0x00);

        byte[] bytes = code.ToArray();
        if (bytes.Length > HelperReserve)
            throw new InvalidDataException("clothing helper exceeds .oflocal reserve: " + bytes.Length);
        foreach (var (pos, target) in relFixups)
        {
            int rel = labels[target] - (pos + 4);
            BitConverter.GetBytes(rel).CopyTo(bytes, pos);
        }
        foreach (var (pos, target) in absFixups)
        {
            uint va = unchecked(helperVa + (uint)labels[target]);
            BitConverter.GetBytes(va).CopyTo(bytes, pos);
        }
        return bytes;
    }

    internal static byte[] Patch(byte[] before, bool install = true)
    {
        LocalWalletPatch.Patch(before);
        var pe = new PeImage(before); int nt = checked((int)pe.Read32(60)), opt = nt + 24;
        if (pe.Read32(opt + 28) != ImageBase) throw new InvalidDataException("unsupported clothing client");
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        int h = Enumerable.Range(0, count).Select(i => table + i * 40)
            .Single(i => System.Text.Encoding.ASCII.GetString(before, i, 8).TrimEnd('\0') == ".oflocal");
        int rva = checked((int)pe.Read32(h + 12) + HelperOffsetInSection);
        if (pe.Read32(h + 8) < 0x1000 || pe.Read32(h + 16) < 0x1000 || pe.Read32(h + 8) != pe.Read32(h + 16) || pe.RelocationIntersects(Hook, Hook + 7))
            throw new InvalidDataException("unknown native appearance callback");

        byte[] jump = Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(rva - Hook - 5), new byte[] { 0x90, 0x90 });
        byte[] hook = before.AsSpan(pe.Offset(Hook, 7), 7).ToArray();
        bool shipped = hook.SequenceEqual(Original), installed = hook.SequenceEqual(jump);
        if (!shipped && !installed) throw new InvalidDataException("unknown native appearance callback");

        byte[] existing = before.AsSpan(pe.Offset(rva, HelperReserve), HelperReserve).ToArray();
        bool clean = !existing.Any(b => b != 0);

        if (!install)
        {
            if (clean && shipped) return before;
            var restore = new List<Patch>();
            if (!shipped) restore.Add(new(Hook, jump, Original));
            if (!clean) restore.Add(new(rva, existing, new byte[HelperReserve]));
            return NativeFeatures.PatchImage(before, restore.ToArray(), true);
        }

        if (shipped && !clean)
            throw new InvalidDataException("unexpected non-zero bytes in clothing helper window");

        byte[] helper = BuildHelper(ImageBase + (uint)rva);
        byte[] padded = Wire.Join(helper, new byte[HelperReserve - helper.Length]);
        if (installed && existing.SequenceEqual(padded)) return before;

        var patches = new List<Patch>();
        if (!installed) patches.Add(new(Hook, Original, jump));
        if (!existing.SequenceEqual(padded)) patches.Add(new(rva, existing, padded));
        return NativeFeatures.PatchImage(before, patches.ToArray(), true);
    }

    internal static bool IsInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        int nt = checked((int)pe.Read32(60)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        int h = Enumerable.Range(0, count).Select(i => table + i * 40)
            .Single(i => System.Text.Encoding.ASCII.GetString(image, i, 8).TrimEnd('\0') == ".oflocal");
        int rva = checked((int)pe.Read32(h + 12) + HelperOffsetInSection);
        byte[] jump = Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(rva - Hook - 5), new byte[] { 0x90, 0x90 });
        if (!image.AsSpan(pe.Offset(Hook, 7), 7).SequenceEqual(jump)) return false;
        byte[] helper = BuildHelper(ImageBase + (uint)rva);
        byte[] padded = Wire.Join(helper, new byte[HelperReserve - helper.Length]);
        return image.AsSpan(pe.Offset(rva, HelperReserve), HelperReserve).SequenceEqual(padded);
    }
}
