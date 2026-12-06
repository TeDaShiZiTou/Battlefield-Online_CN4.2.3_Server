using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace BfoOffline;

// Native weapon-enchantment resolver for GameStage::vtable[6] (0x78C178 -> 0x478D7A).
//
// Verified against BFOClient.exe (ImageBase 0x400000, IMAGE_FILE_RELOCS_STRIPPED),
// BFO.MainDLL.dll, offline/config/enchant-policy423.json, and Data/script.vfs:
//
//   BFO.MainDLL.dll 0x1002F72F calls GameStage::vtable[6](backendId, outDesc*) to
//   register each weapon in the local player's active kit via outDesc->vtable[0]
//   (0x10063A40): bool __thiscall AddWeapon(const char* backendName, const std::map<int, float>* enchants).
//
//   The existing offline .ofload helper (0xBCE000, hooked at 0x478D7A) passes
//   `push 0` for arg 2 at 0xBCE1C3, discarding every weapon enchantment card rolled
//   and saved in BFOClient.exe's InvenItem+0x44 (std::vector<uint32> enchant_ids:
//   _Myfirst at +0x48, _Mylast at +0x4C, verified at 0x455137 / 0x453F1F / 0x453F61).
//   As a result, all 35 EnchantManager::getEnchantValue (0x10165EB0) runtime hooks
//   in BFO.MainDLL.dll receive an empty map.
//
//   When arg 2 is non-null, 0x10063AFE -> 0x10042D90 -> 0x1003FB10 -> 0x1003D920
//   deep-copies the MSVC9 std::map<int, float> into BFO.MainDLL.dll's own heap,
//   reading only:
//     - map+0x04 (_Myhead), map+0x08 (_Mysize)
//     - node+0x00 (_Left), +0x04 (_Parent), +0x08 (_Right),
//       +0x0C (int32 key), +0x10 (float value), +0x14 (u8 _Color), +0x15 (u8 _Isnil)
//   and never frees arg 2. Building the sorted RB-tree on the stack requires zero
//   heap allocations and zero cross-CRT assumptions.
//
//   PE placement:
//     - Because BFOClient.exe's 12 section headers fill SizeOfHeaders (0x400) exactly,
//       we expand the trailing .oflocal section (VA 0x7D0000) from 0x1000 to 0xA000
//       bytes, placing our helper + sorted 20-byte enchant card table at .oflocal+0x1000
//       (RVA 0x7D1000, VA 0xBD1000, 0x9000 bytes).
//     - All existing .oflocal residents (+0x000..+0xFFF) and .ofload (0xBCE000) remain
//       bit-for-bit untouched. The helper reads the 6-byte weapon slot order dynamically
//       from .ofload+0x205 (0xBCE205), preserving SpawnWeaponPatch's slot-order control.
//     - Only the single 4-byte vtable slot at RVA 0x38C178 (VA 0x78C178) is redirected
//       from 0x478D7A to 0xBD1000; uninstall restores 0x478D7A and truncates .oflocal
//       back to 0x1000 bytes byte-for-byte.
internal static class WeaponEnchantPatch
{
    internal const uint ImageBase = 0x400000;
    internal const int VtableSlotRva = 0x38C178;            // VA 0x78C178 = GameStage::vtable[6]
    internal const uint OriginalHandlerVa = 0x478D7A;       // shipped GameStage::vtable[6]
    internal const int BaseLocalSize = 0x1000;              // .oflocal size before enchant extension
    internal const int ExtensionOffset = 0x1000;            // .oflocal+0x1000 -> RVA 0x7D1000
    internal const int ExtensionSize = 0x9000;              // 36,864 B (code <= 0x800 + table <= 0x8800)
    internal const int ExpandedLocalSize = BaseLocalSize + ExtensionSize;
    internal const int TableOffsetInExtension = 0x800;      // 2,048 B reserved for native x86 helper

    internal const uint RoomDataGlobalVa = 0x83CEA0;        // [RoomData+0x24] u16 localBackendId
    internal const uint UserInfoGlobalVa = 0x83CE9C;        // +0x0C charId, +0x54C charinfo vec
    internal const uint FindItemInfoVa = 0x4385EB;          // __stdcall ItemInfo*(uint32 itemCode)
    internal const uint SlotOrderArrayVa = 0xBCE205;        // .ofload+0x205 (6-byte slot order)

    internal readonly record struct CardRecord(uint CardId, int Key0, float Val0, int Key1, float Val1);

    private static readonly Dictionary<string, int> SingleKeyMap = new(StringComparer.Ordinal)
    {
        ["damage"] = 0,
        ["accuracy"] = 1,
        ["reload"] = 2,
        ["rapidity"] = 3,
        ["recoil"] = 4,
        ["magsize"] = 7,
        ["magcount"] = 8,
        ["spread"] = 9,
        ["shellcount"] = 10,
        ["zoomfactor"] = 11,
        ["double_zoom"] = 12,
        ["overheat"] = 15,
        ["cooldown"] = 16,
        ["overheat_penalty"] = 17,
        ["eff_distance"] = 18,
        ["max_distance"] = 19,
        ["three_round_mode"] = 20,
    };

    private static string ReadZlibUnicode(string path, long offset)
    {
        using var fs = File.OpenRead(path);
        if (offset < 0 || offset + 2 >= fs.Length) throw new InvalidDataException("enchant script stream offset out of range");
        fs.Position = offset;
        fs.ReadByte(); fs.ReadByte();
        using var ds = new DeflateStream(fs, CompressionMode.Decompress);
        using var sr = new StreamReader(ds, Encoding.Unicode, true);
        return sr.ReadToEnd();
    }

    internal static CardRecord[] LoadEnchantCards(string root)
    {
        string policyPath = Path.Combine(root, "config", "enchant-policy423.json");
        using var policyDoc = JsonDocument.Parse(File.ReadAllText(policyPath));
        var policy = policyDoc.RootElement;
        if (policy.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("unsupported enchant policy version");

        string expectedHash = policy.GetProperty("source_sha256").GetString() ?? "";
        string rootScript = Path.Combine(Directory.GetParent(root)!.FullName, "Data", "script.vfs");
        string offlineScript = Path.Combine(root, "Data", "script.vfs");
        string scriptPath;
        if (File.Exists(rootScript))
        {
            if (Atomic.Hash(File.ReadAllBytes(rootScript)) != expectedHash)
                throw new InvalidDataException("enchant policy belongs to another script.vfs version");
            scriptPath = rootScript;
        }
        else if (File.Exists(offlineScript))
        {
            scriptPath = offlineScript;
        }
        else
        {
            throw new FileNotFoundException("未能找到附魔脚本 script.vfs", offlineScript);
        }

        var cards = new Dictionary<uint, CardRecord>();
        foreach (var srcElem in policy.GetProperty("sources").EnumerateArray())
        {
            string rawOff = srcElem.GetString() ?? throw new InvalidDataException("invalid enchant source offset");
            long off = rawOff.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToInt64(rawOff.Substring(2), 16)
                : long.Parse(rawOff, CultureInfo.InvariantCulture);
            string text = ReadZlibUnicode(scriptPath, off);
            bool inCard = false;
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("!", StringComparison.Ordinal))
                {
                    inCard = line == "!enchant_card";
                    continue;
                }
                if (!inCard || !line.StartsWith("#", StringComparison.Ordinal)) continue;
                string[] cols = line.Split('\t');
                if (cols.Length < 4) continue;
                uint id = uint.Parse(cols[0].Substring(1), CultureInfo.InvariantCulture);
                string type = cols[2].Trim();
                string paramText = cols[3].Trim();
                string[] parts = paramText.Split('/');

                CardRecord record;
                if (SingleKeyMap.TryGetValue(type, out int key))
                {
                    if (parts.Length != 1) throw new InvalidDataException($"unexpected param count for {type} card {id}: {paramText}");
                    float val = float.Parse(parts[0], CultureInfo.InvariantCulture);
                    if (float.IsNaN(val) || float.IsInfinity(val)) throw new InvalidDataException($"non-finite enchant value on card {id}");
                    record = new(id, key, val, -1, 0f);
                }
                else if (type == "mobility")
                {
                    if (parts.Length != 2) throw new InvalidDataException($"unexpected mobility params on card {id}: {paramText}");
                    float v0 = float.Parse(parts[0], CultureInfo.InvariantCulture);
                    float v1 = float.Parse(parts[1], CultureInfo.InvariantCulture);
                    if (float.IsNaN(v0) || float.IsInfinity(v0) || float.IsNaN(v1) || float.IsInfinity(v1))
                        throw new InvalidDataException($"non-finite mobility enchant value on card {id}");
                    record = new(id, 5, v0, 6, v1);
                }
                else if (type == "bot_damage")
                {
                    if (parts.Length != 2) throw new InvalidDataException($"unexpected bot_damage params on card {id}: {paramText}");
                    float v0 = float.Parse(parts[0], CultureInfo.InvariantCulture);
                    float v1 = float.Parse(parts[1], CultureInfo.InvariantCulture);
                    if (float.IsNaN(v0) || float.IsInfinity(v0) || float.IsNaN(v1) || float.IsInfinity(v1))
                        throw new InvalidDataException($"non-finite bot_damage enchant value on card {id}");
                    record = new(id, 13, v0, 14, v1);
                }
                else if (type == "material")
                {
                    if (parts.Length != 2) throw new InvalidDataException($"unexpected material params on card {id}: {paramText}");
                    int matId = int.Parse(parts[0], CultureInfo.InvariantCulture);
                    float coef = float.Parse(parts[1], CultureInfo.InvariantCulture);
                    if (matId < 0 || matId > 10000 || float.IsNaN(coef) || float.IsInfinity(coef))
                        throw new InvalidDataException($"invalid material enchant on card {id}: {paramText}");
                    record = new(id, 32 + matId, coef, -1, 0f);
                }
                else
                {
                    throw new InvalidDataException($"unsupported enchant_card type '{type}' on card {id}");
                }
                // Later stream wins, matching BFOClient.exe's script.vfs load order
                // (e.g. CN 0x991b2 supersedes earlier 0x9879d for cards 21164061/21164062).
                cards[id] = record;
            }
        }

        // Verify every card referenced by enchant-policy423.json is resolved.
        foreach (var weapon in policy.GetProperty("weapons").EnumerateArray())
            foreach (var slot in weapon.GetProperty("slots").EnumerateArray())
                foreach (var entry in slot.EnumerateArray())
                {
                    uint cid = entry.GetProperty("id").GetUInt32();
                    if (!cards.ContainsKey(cid))
                        throw new InvalidDataException($"enchant policy card {cid} missing from script.vfs");
                }

        return cards.Values.OrderBy(c => c.CardId).ToArray();
    }

    internal static byte[] EncodeTable(CardRecord[] cards)
    {
        var bytes = new byte[cards.Length * 20];
        for (int i = 0; i < cards.Length; i++)
        {
            int o = i * 20;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(o, 4), cards[i].CardId);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(o + 4, 4), cards[i].Key0);
            BitConverter.GetBytes(cards[i].Val0).CopyTo(bytes, o + 8);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(o + 12, 4), cards[i].Key1);
            BitConverter.GetBytes(cards[i].Val1).CopyTo(bytes, o + 16);
        }
        return bytes;
    }

    internal static byte[] BuildHelper(
        uint helperVa,
        uint tableVa,
        uint tableCount,
        uint roomDataVa = RoomDataGlobalVa,
        uint userInfoVa = UserInfoGlobalVa,
        uint findItemVa = FindItemInfoVa,
        uint slotOrderVa = SlotOrderArrayVa,
        uint fallbackHandlerVa = OriginalHandlerVa)
    {
        var code = new List<byte>(1024);
        var labels = new Dictionary<string, int>();
        var relFixups = new List<(int pos, string target)>();
        var absFixups = new List<(int pos, string target)>();

        void Mark(string name) => labels[name] = code.Count;
        void Emit(params byte[] b) => code.AddRange(b);
        void EmitU32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Jmp(string target) { Emit(0xE9); relFixups.Add((code.Count, target)); EmitU32(0); }
        void Jcc(byte op2, string target) { Emit(0x0F, op2); relFixups.Add((code.Count, target)); EmitU32(0); }
        void CallLocal(string target) { Emit(0xE8); relFixups.Add((code.Count, target)); EmitU32(0); }
        void CallAbs(uint targetVa)
        {
            uint nextVa = unchecked(helperVa + (uint)code.Count + 5);
            Emit(0xE8); EmitU32(unchecked(targetVa - nextVa));
        }
        void JmpAbs(uint targetVa)
        {
            uint nextVa = unchecked(helperVa + (uint)code.Count + 5);
            Emit(0xE9); EmitU32(unchecked(targetVa - nextVa));
        }
        void EmitLabelVa(string target) { absFixups.Add((code.Count, target)); EmitU32(0); }

        // Stack frame layout (sub esp, 0x540 -> 1344 bytes; ebx/esi/edi saved below):
        //   [ebp-0x04]            origThis (ecx)
        //   [ebp-0x08]            kitClass (0..6)
        //   [ebp-0x0C]            kitRow*
        //   [ebp-0x10]            invBegin
        //   [ebp-0x14]            invEnd
        //   [ebp-0x2C..ebp-0x18]  uint32 codes[6]
        //   [ebp-0x44..ebp-0x30]  void* items[6]
        //   [ebp-0x48]            uint32 pairCount (0..32)
        //   [ebp-0x4C]            uint32 cardPtr
        //   [ebp-0x50]            uint32 cardEnd
        //   [ebp-0x54]            const char* namePtr
        //   [ebp-0x58]            uint32 slotIdx (0..5)
        //   [ebp-0x5C]            void* recPtr
        //   [ebp-0xE0..ebp-0x61]  char narrowBuf[128]
        //   [ebp-0x1E0..ebp-0xE1] struct { int32 key; float val; } pairs[32] (256 B)
        //   [ebp-0x1EC..ebp-0x1E1] StdMap { u32 u0; Node* head; u32 size; } (12 B)
        //   [ebp-0x204..ebp-0x1ED] Node head (24 B)
        //   [ebp-0x504..ebp-0x205] Node nodes[32] (768 B)

        // Prologue
        Emit(0x55, 0x8B, 0xEC);                                 // push ebp; mov ebp,esp
        Emit(0x81, 0xEC, 0x40, 0x05, 0x00, 0x00);               // sub esp,0x540
        Emit(0x53, 0x56, 0x57);                                 // push ebx; push esi; push edi
        Emit(0x89, 0x4D, 0xFC);                                 // mov [ebp-4],ecx (origThis)

        // Guard outDesc != null && backendId != 0
        Emit(0x8B, 0x75, 0x0C);                                 // mov esi,[ebp+0x0C] (outDesc)
        Emit(0x81, 0xFE, 0x00, 0x00, 0x01, 0x00);               // cmp esi,0x10000
        Jcc(0x82, "fallback");                                  // jb fallback
        Emit(0x83, 0x7D, 0x08, 0x00);                           // cmp dword ptr [ebp+8],0
        Jcc(0x84, "fallback");                                  // je fallback

        // kitId = outDesc->vtable[1](); map 7..13 -> 0..6
        Emit(0x8B, 0x06);                                       // mov eax,[esi]
        Emit(0x8B, 0xCE);                                       // mov ecx,esi
        Emit(0xFF, 0x50, 0x04);                                 // call [eax+4]
        Emit(0x83, 0xF8, 0x0D);                                 // cmp eax,13
        Jcc(0x87, "fallback");                                  // ja fallback
        Emit(0x83, 0xF8, 0x07);                                 // cmp eax,7
        Jcc(0x82, "kit_norm");                                  // jb kit_norm
        Emit(0x83, 0xE8, 0x07);                                 // sub eax,7
        Mark("kit_norm");
        Emit(0x89, 0x45, 0xF8);                                 // mov [ebp-8],eax (kitClass)

        // Verify local backendId == [RoomData+0x24]
        Emit(0xA1); EmitU32(roomDataVa);                        // mov eax,[RoomDataGlobalVa]
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "fallback");                                  // jb fallback
        Emit(0x0F, 0xB7, 0x48, 0x24);                           // movzx ecx,word ptr [eax+0x24]
        Emit(0x3B, 0x4D, 0x08);                                 // cmp ecx,[ebp+8]
        Jcc(0x85, "fallback");                                  // jne fallback

        // Walk UserInfo->charinfo (+0x54C..+0x550, stride 0x110) matching [entry+0x28] == [UserInfo+0x0C]
        Emit(0xA1); EmitU32(userInfoVa);                        // mov eax,[UserInfoGlobalVa]
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "fallback");                                  // jb fallback
        Emit(0x8B, 0x48, 0x0C);                                 // mov ecx,[eax+0x0C]
        Emit(0x8B, 0xB8, 0x4C, 0x05, 0x00, 0x00);               // mov edi,[eax+0x54C]
        Emit(0x8B, 0x90, 0x50, 0x05, 0x00, 0x00);               // mov edx,[eax+0x550]
        Emit(0x81, 0xFF, 0x00, 0x00, 0x01, 0x00);               // cmp edi,0x10000
        Jcc(0x82, "fallback");
        Mark("char_loop");
        Emit(0x8D, 0x87, 0x10, 0x01, 0x00, 0x00);               // lea eax,[edi+0x110]
        Emit(0x39, 0xD0);                                       // cmp eax,edx
        Jcc(0x87, "fallback");                                  // ja fallback
        Emit(0x39, 0x4F, 0x28);                                 // cmp [edi+0x28],ecx
        Jcc(0x84, "char_found");                                // je char_found
        Emit(0x8B, 0xF8);                                       // mov edi,eax
        Jmp("char_loop");

        Mark("char_found");
        // Resolve kitRow = charinfo->kits[kitClass] (stride 0x44)
        Emit(0x8B, 0x87, 0xD4, 0x00, 0x00, 0x00);               // mov eax,[edi+0xD4]
        Emit(0x8B, 0x8F, 0xD8, 0x00, 0x00, 0x00);               // mov ecx,[edi+0xD8]
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "fallback");
        Emit(0x8B, 0x55, 0xF8);                                 // mov edx,[ebp-8]
        Emit(0x6B, 0xD2, 0x44);                                 // imul edx,edx,0x44
        Emit(0x01, 0xD0);                                       // add eax,edx
        Emit(0x8D, 0x50, 0x44);                                 // lea edx,[eax+0x44]
        Emit(0x39, 0xCA);                                       // cmp edx,ecx
        Jcc(0x87, "fallback");                                  // ja fallback
        Emit(0x89, 0x45, 0xF4);                                 // mov [ebp-0x0C],eax (kitRow)

        // Save invenVec begin (+0x74) / end (+0x78)
        Emit(0x8B, 0x47, 0x74); Emit(0x89, 0x45, 0xF0);         // invBegin -> [ebp-0x10]
        Emit(0x8B, 0x47, 0x78); Emit(0x89, 0x45, 0xEC);         // invEnd   -> [ebp-0x14]

        // Loop 1: resolve all 6 slots using the order array at slotOrderVa (.ofload+0x205)
        Emit(0x31, 0xFF);                                       // xor edi,edi (i = 0)
        Mark("slot_resolve_loop");
        Emit(0x0F, 0xB6, 0x97); EmitU32(slotOrderVa);           // movzx edx,byte ptr [edi + slotOrderVa]
        Emit(0x83, 0xFA, 0x05);                                 // cmp edx,5
        Jcc(0x87, "fallback");                                  // ja fallback
        Emit(0x8B, 0x45, 0xF4);                                 // mov eax,[ebp-0x0C] (kitRow)
        Emit(0x8B, 0x4C, 0x90, 0x28);                           // mov ecx,[eax+edx*4+0x28] (serial)
        Emit(0x31, 0xD2);                                       // xor edx,edx (code = 0)
        Emit(0x31, 0xDB);                                       // xor ebx,ebx (itemPtr = 0)
        Emit(0x85, 0xC9);                                       // test ecx,ecx
        Jcc(0x84, "slot_store");                                // je slot_store
        Emit(0x8B, 0x45, 0xF0);                                 // mov eax,[ebp-0x10] (invBegin)
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "fallback");
        Mark("inv_loop");
        Emit(0x8D, 0x50, 0x58);                                 // lea edx,[eax+0x58]
        Emit(0x3B, 0x55, 0xEC);                                 // cmp edx,[ebp-0x14] (invEnd)
        Jcc(0x87, "fallback");                                  // ja fallback
        Emit(0x39, 0x48, 0x0C);                                 // cmp [eax+0x0C],ecx
        Jcc(0x84, "inv_found");                                 // je inv_found
        Emit(0x8B, 0xC2);                                       // mov eax,edx
        Jmp("inv_loop");

        Mark("inv_found");
        Emit(0x8B, 0x50, 0x10);                                 // mov edx,[eax+0x10] (code)
        Emit(0x8B, 0xD8);                                       // mov ebx,eax (itemPtr)

        Mark("slot_store");
        Emit(0x89, 0x54, 0xBD, 0xD4);                           // mov [ebp+edi*4-0x2C],edx (codes[i])
        Emit(0x89, 0x5C, 0xBD, 0xBC);                           // mov [ebp+edi*4-0x44],ebx (items[i])
        Emit(0x47);                                             // inc edi
        Emit(0x83, 0xFF, 0x06);                                 // cmp edi,6
        Jcc(0x82, "slot_resolve_loop");                         // jb slot_resolve_loop

        // Reject empty kit (all 6 codes == 0)
        Emit(0x8B, 0x45, 0xD4);                                 // mov eax,[ebp-0x2C]
        Emit(0x0B, 0x45, 0xD8);                                 // or eax,[ebp-0x28]
        Emit(0x0B, 0x45, 0xDC);                                 // or eax,[ebp-0x24]
        Emit(0x0B, 0x45, 0xE0);                                 // or eax,[ebp-0x20]
        Emit(0x0B, 0x45, 0xE4);                                 // or eax,[ebp-0x1C]
        Emit(0x0B, 0x45, 0xE8);                                 // or eax,[ebp-0x18]
        Emit(0x85, 0xC0);                                       // test eax,eax
        Jcc(0x84, "fallback");                                  // je fallback

        // Loop 2: emit each of the 6 slots with resolved backend name + stack enchant map
        Emit(0xC7, 0x45, 0xA8, 0x00, 0x00, 0x00, 0x00);         // mov dword ptr [ebp-0x58],0 (slotIdx)
        Mark("emit_loop");
        Emit(0x8B, 0x7D, 0xA8);                                 // mov edi,[ebp-0x58]
        Emit(0x8B, 0x44, 0xBD, 0xD4);                           // mov eax,[ebp+edi*4-0x2C] (code)
        Emit(0x85, 0xC0);                                       // test eax,eax
        Jcc(0x84, "emit_empty");                                // je emit_empty

        Emit(0x50);                                             // push code
        CallAbs(findItemVa);                                    // eax = FindItemInfo(code)
        Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                     // cmp eax,0x10000
        Jcc(0x82, "emit_empty");                                // jb emit_empty
        Emit(0x83, 0x78, 0x04, 0x00);                           // cmp dword ptr [eax+4],0
        Jcc(0x84, "emit_empty");                                // je emit_empty

        // Widen -> narrow ASCII backend_id (+0x70 std::wstring: len +0x84, cap +0x88, buf/ptr +0x74)
        Emit(0x8B, 0x88, 0x84, 0x00, 0x00, 0x00);               // mov ecx,[eax+0x84] (len)
        Emit(0x85, 0xC9); Jcc(0x84, "emit_empty");              // test ecx,ecx; je emit_empty
        Emit(0x83, 0xF9, 0x7F); Jcc(0x87, "emit_empty");        // cmp ecx,0x7F; ja emit_empty
        Emit(0x8D, 0x50, 0x74);                                 // lea edx,[eax+0x74]
        Emit(0x83, 0xB8, 0x88, 0x00, 0x00, 0x00, 0x08);         // cmp dword ptr [eax+0x88],8
        Jcc(0x82, "str_inline");                                // jb str_inline
        Emit(0x8B, 0x12);                                       // mov edx,[edx]
        Emit(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);               // cmp edx,0x10000
        Jcc(0x82, "emit_empty");
        Mark("str_inline");
        Emit(0x31, 0xC0);                                       // xor eax,eax
        Mark("widen_loop");
        Emit(0x66, 0x83, 0x3C, 0x42, 0x00);                     // cmp word ptr [edx+eax*2],0
        Jcc(0x84, "emit_empty");
        Emit(0x66, 0x81, 0x3C, 0x42, 0x7F, 0x00);               // cmp word ptr [edx+eax*2],0x7F
        Jcc(0x87, "emit_empty");
        Emit(0x51);                                             // push ecx
        Emit(0x0F, 0xB7, 0x0C, 0x42);                           // movzx ecx,word ptr [edx+eax*2]
        Emit(0x88, 0x8C, 0x05, 0x20, 0xFF, 0xFF, 0xFF);         // mov [ebp+eax-0xE0],cl
        Emit(0x59);                                             // pop ecx
        Emit(0x40);                                             // inc eax
        Emit(0x39, 0xC8);                                       // cmp eax,ecx
        Jcc(0x82, "widen_loop");                                // jb widen_loop
        Emit(0xC6, 0x84, 0x05, 0x20, 0xFF, 0xFF, 0xFF, 0x00);   // mov byte ptr [ebp+eax-0xE0],0
        Emit(0x8D, 0x85, 0x20, 0xFF, 0xFF, 0xFF);               // lea eax,[ebp-0xE0]
        Emit(0x89, 0x45, 0xAC);                                 // mov [ebp-0x54],eax (namePtr)

        // Build stack std::map<int, float> from items[slotIdx]->enchant_ids (+0x48..+0x4C)
        Emit(0xC7, 0x45, 0xB8, 0x00, 0x00, 0x00, 0x00);         // mov dword ptr [ebp-0x48],0 (pairCount)
        if (tableCount > 0)
        {
            Emit(0x8B, 0x7D, 0xA8);                             // mov edi,[ebp-0x58] (slotIdx)
            Emit(0x8B, 0x44, 0xBD, 0xBC);                       // mov eax,[ebp+edi*4-0x44] (itemPtr)
            Emit(0x3D, 0x00, 0x00, 0x01, 0x00);                 // cmp eax,0x10000
            Jcc(0x82, "no_enchants");                           // jb no_enchants
            Emit(0x8B, 0x48, 0x48);                             // mov ecx,[eax+0x48] (_Myfirst)
            Emit(0x8B, 0x50, 0x4C);                             // mov edx,[eax+0x4C] (_Mylast)
            Emit(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00);           // cmp ecx,0x10000
            Jcc(0x82, "no_enchants");
            Emit(0x39, 0xCA);                                   // cmp edx,ecx
            Jcc(0x86, "no_enchants");                           // jbe no_enchants
            Emit(0x8B, 0xC2);                                   // mov eax,edx
            Emit(0x29, 0xC8);                                   // sub eax,ecx
            Emit(0xA9, 0x03, 0x00, 0x00, 0x00);                 // test eax,3
            Jcc(0x85, "no_enchants");                           // jne no_enchants
            Emit(0x83, 0xF8, 0x40);                             // cmp eax,64 (16 cards * 4 B)
            Jcc(0x86, "cards_bounded");                         // jbe cards_bounded
            Emit(0x8D, 0x51, 0x40);                             // lea edx,[ecx+64]
            Mark("cards_bounded");
            Emit(0x89, 0x4D, 0xB4);                             // mov [ebp-0x4C],ecx (cardPtr)
            Emit(0x89, 0x55, 0xB0);                             // mov [ebp-0x50],edx (cardEnd)

            Mark("card_loop");
            Emit(0x8B, 0x4D, 0xB4);                             // mov ecx,[ebp-0x4C]
            Emit(0x3B, 0x4D, 0xB0);                             // cmp ecx,[ebp-0x50]
            Jcc(0x83, "cards_done");                            // jae cards_done
            Emit(0x8B, 0x01);                                   // mov eax,[ecx] (cardId)
            Emit(0x83, 0xC1, 0x04);                             // add ecx,4
            Emit(0x89, 0x4D, 0xB4);                             // mov [ebp-0x4C],ecx

            // Binary search [tableVa, tableCount, stride=20] for uint32 cardId in eax
            Emit(0x31, 0xDB);                                   // xor ebx,ebx (lo = 0)
            Emit(0xBF); EmitU32(tableCount);                    // mov edi,tableCount (hi)
            Mark("bsearch_loop");
            Emit(0x39, 0xFB);                                   // cmp ebx,edi
            Jcc(0x83, "card_loop");                             // jae card_loop (not found)
            Emit(0x8B, 0xD3);                                   // mov edx,ebx
            Emit(0x01, 0xFA);                                   // add edx,edi
            Emit(0xD1, 0xEA);                                   // shr edx,1 (mid)
            Emit(0x52);                                         // push edx (save mid)
            Emit(0x8D, 0x14, 0x92);                             // lea edx,[edx+edx*4] (mid*5)
            Emit(0xC1, 0xE2, 0x02);                             // shl edx,2 (mid*20)
            Emit(0x81, 0xC2); EmitU32(tableVa);                 // add edx,tableVa
            Emit(0x39, 0x02);                                   // cmp [edx],eax
            Jcc(0x84, "bsearch_found");                         // je bsearch_found
            Jcc(0x82, "bsearch_right");                         // jb bsearch_right ([rec].id < cardId)
            Emit(0x5F);                                         // pop edi (hi = mid)
            Jmp("bsearch_loop");
            Mark("bsearch_right");
            Emit(0x5B);                                         // pop ebx (lo = mid)
            Emit(0x43);                                         // inc ebx (lo = mid + 1)
            Jmp("bsearch_loop");

            Mark("bsearch_found");
            Emit(0x59);                                         // pop ecx (discard saved mid)
            Emit(0x89, 0x55, 0xA4);                             // mov [ebp-0x5C],edx (recPtr)
            // key0 / val0
            Emit(0x8B, 0x42, 0x04);                             // mov eax,[edx+4] (key0)
            Emit(0x85, 0xC0); Jcc(0x88, "check_key1");          // test eax,eax; js check_key1
            Emit(0x8B, 0x4A, 0x08);                             // mov ecx,[edx+8] (val0)
            CallLocal("insert_pair");
            Mark("check_key1");
            Emit(0x8B, 0x55, 0xA4);                             // mov edx,[ebp-0x5C]
            Emit(0x8B, 0x42, 0x0C);                             // mov eax,[edx+0x0C] (key1)
            Emit(0x85, 0xC0); Jcc(0x88, "card_loop");           // test eax,eax; js card_loop
            Emit(0x8B, 0x4A, 0x10);                             // mov ecx,[edx+0x10] (val1)
            CallLocal("insert_pair");
            Jmp("card_loop");

            Mark("cards_done");
            Emit(0x8B, 0x4D, 0xB8);                             // mov ecx,[ebp-0x48] (pairCount)
            Emit(0x85, 0xC9);                                   // test ecx,ecx
            Jcc(0x84, "no_enchants");                           // je no_enchants

            // Insertion-sort pairs[0..pairCount-1] by signed int32 key ascending
            Emit(0x83, 0xF9, 0x01);                             // cmp ecx,1
            Jcc(0x86, "build_tree");                            // jbe build_tree
            Emit(0x8D, 0xBD, 0x20, 0xFE, 0xFF, 0xFF);           // lea edi,[ebp-0x1E0] (&pairs[0])
            Emit(0xBB, 0x01, 0x00, 0x00, 0x00);                 // mov ebx,1 (i = 1)
            Mark("sort_outer");
            Emit(0x8B, 0x04, 0xDF);                             // mov eax,[edi+ebx*8] (key)
            Emit(0xFF, 0x74, 0xDF, 0x04);                       // push dword ptr [edi+ebx*8+4] (val)
            Emit(0x8B, 0xD3); Emit(0x4A);                       // mov edx,ebx; dec edx (j = i - 1)
            Mark("sort_inner");
            Emit(0x85, 0xD2); Jcc(0x88, "sort_place");          // test edx,edx; js sort_place
            Emit(0x39, 0x04, 0xD7);                             // cmp [edi+edx*8],eax
            Jcc(0x8E, "sort_place");                            // jle sort_place (signed!)
            Emit(0x51);                                         // push ecx (save n)
            Emit(0x8B, 0x0C, 0xD7);                             // mov ecx,[edi+edx*8]
            Emit(0x89, 0x4C, 0xD7, 0x08);                       // mov [edi+edx*8+8],ecx
            Emit(0x8B, 0x4C, 0xD7, 0x04);                       // mov ecx,[edi+edx*8+4]
            Emit(0x89, 0x4C, 0xD7, 0x0C);                       // mov [edi+edx*8+12],ecx
            Emit(0x59);                                         // pop ecx (restore n)
            Emit(0x4A);                                         // dec edx
            Jmp("sort_inner");
            Mark("sort_place");
            Emit(0x42);                                         // inc edx (j + 1)
            Emit(0x89, 0x04, 0xD7);                             // mov [edi+edx*8],eax (key)
            Emit(0x58);                                         // pop eax (val)
            Emit(0x89, 0x44, 0xD7, 0x04);                       // mov [edi+edx*8+4],eax
            Emit(0x43);                                         // inc ebx (i++)
            Emit(0x39, 0xCB);                                   // cmp ebx,ecx
            Jcc(0x82, "sort_outer");                            // jb sort_outer

            // Construct MSVC9 std::map<int, float> RB-tree directly on stack
            Mark("build_tree");
            Emit(0x56);                                         // push esi (save outDesc)
            Emit(0x8D, 0xB5, 0x20, 0xFE, 0xFF, 0xFF);           // lea esi,[ebp-0x1E0] (&pairs[0])
            Emit(0x8D, 0xBD, 0xFC, 0xFD, 0xFF, 0xFF);           // lea edi,[ebp-0x204] (&head)
            Emit(0x8D, 0x9D, 0xFC, 0xFA, 0xFF, 0xFF);           // lea ebx,[ebp-0x504] (&nodes[0])
            Emit(0x8B, 0xC3);                                   // mov eax,ebx (curNode)
            Emit(0x31, 0xD2);                                   // xor edx,edx (i = 0)
            Mark("tree_loop");
            Emit(0x89, 0x38);                                   // mov [eax],edi (_Left = &head)
            // _Parent = (i == 0) ? &head : (curNode - 24)
            Emit(0x8B, 0xCF);                                   // mov ecx,edi
            Emit(0x85, 0xD2); Jcc(0x84, "tree_parent_ok");      // test edx,edx; je tree_parent_ok
            Emit(0x8D, 0x48, 0xE8);                             // lea ecx,[eax-24]
            Mark("tree_parent_ok");
            Emit(0x89, 0x48, 0x04);                             // mov [eax+4],ecx (_Parent)
            // _Right = (i + 1 < pairCount) ? (curNode + 24) : &head
            Emit(0x8D, 0x4A, 0x01);                             // lea ecx,[edx+1]
            Emit(0x3B, 0x4D, 0xB8);                             // cmp ecx,[ebp-0x48]
            Jcc(0x82, "tree_has_right");                        // jb tree_has_right
            Emit(0x8B, 0xCF);                                   // mov ecx,edi
            Jmp("tree_right_ok");
            Mark("tree_has_right");
            Emit(0x8D, 0x48, 0x18);                             // lea ecx,[eax+24]
            Mark("tree_right_ok");
            Emit(0x89, 0x48, 0x08);                             // mov [eax+8],ecx (_Right)
            // _Key, _Val, _Color=1, _Isnil=0
            Emit(0x8B, 0x0E); Emit(0x89, 0x48, 0x0C);           // mov ecx,[esi]; mov [eax+0x0C],ecx
            Emit(0x8B, 0x4E, 0x04); Emit(0x89, 0x48, 0x10);     // mov ecx,[esi+4]; mov [eax+0x10],ecx
            Emit(0xC7, 0x40, 0x14, 0x01, 0x00, 0x00, 0x00);     // mov dword ptr [eax+0x14],1
            Emit(0x83, 0xC6, 0x08);                             // add esi,8
            Emit(0x83, 0xC0, 0x18);                             // add eax,24
            Emit(0x42);                                         // inc edx
            Emit(0x3B, 0x55, 0xB8);                             // cmp edx,[ebp-0x48]
            Jcc(0x82, "tree_loop");                             // jb tree_loop
            Emit(0x5E);                                         // pop esi (restore outDesc)

            // Populate head sentinel (&head in edi, &nodes[0] in ebx, &nodes[n] in eax)
            Emit(0x89, 0x1F);                                   // mov [edi],ebx (_Left = min)
            Emit(0x89, 0x5F, 0x04);                             // mov [edi+4],ebx (_Parent = root)
            Emit(0x83, 0xE8, 0x18);                             // sub eax,24 (&nodes[n-1])
            Emit(0x89, 0x47, 0x08);                             // mov [edi+8],eax (_Right = max)
            Emit(0x31, 0xC0);                                   // xor eax,eax
            Emit(0x89, 0x47, 0x0C);                             // mov [edi+0x0C],0
            Emit(0x89, 0x47, 0x10);                             // mov [edi+0x10],0
            Emit(0xC7, 0x47, 0x14, 0x01, 0x01, 0x00, 0x00);     // mov dword ptr [edi+0x14],0x0101 (_Color=1,_Isnil=1)

            // Populate StdMap header at [ebp-0x1EC]
            Emit(0xC7, 0x85, 0x14, 0xFE, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00); // mov dword ptr [ebp-0x1EC],0
            Emit(0x89, 0xBD, 0x18, 0xFE, 0xFF, 0xFF);           // mov [ebp-0x1E8],edi (_Myhead)
            Emit(0x8B, 0x45, 0xB8);                             // mov eax,[ebp-0x48]
            Emit(0x89, 0x85, 0x1C, 0xFE, 0xFF, 0xFF);           // mov [ebp-0x1E4],eax (_Mysize)
            Emit(0x8D, 0x85, 0x14, 0xFE, 0xFF, 0xFF);           // lea eax,[ebp-0x1EC] (mapPtr)
            Jmp("emit_call");
        }

        Mark("no_enchants");
        Emit(0x31, 0xC0);                                       // xor eax,eax (mapPtr = 0)
        Jmp("emit_call");

        Mark("emit_empty");
        Emit(0xB8); EmitLabelVa("str_empty");                   // mov eax,offset str_empty
        Emit(0x89, 0x45, 0xAC);                                 // mov [ebp-0x54],eax
        Emit(0x31, 0xC0);                                       // xor eax,eax (mapPtr = 0)

        Mark("emit_call");
        Emit(0x50);                                             // push mapPtr
        Emit(0xFF, 0x75, 0xAC);                                 // push [ebp-0x54] (namePtr)
        Emit(0x8B, 0x16);                                       // mov edx,[esi]
        Emit(0x8B, 0xCE);                                       // mov ecx,esi
        Emit(0xFF, 0x12);                                       // call [edx] (outDesc->vtable[0])

        Emit(0xFF, 0x45, 0xA8);                                 // inc dword ptr [ebp-0x58]
        Emit(0x83, 0x7D, 0xA8, 0x06);                           // cmp dword ptr [ebp-0x58],6
        Jcc(0x82, "emit_loop");                                 // jb emit_loop

        // Emit parachutelauncher with null enchant map
        Emit(0x6A, 0x00);                                       // push 0
        Emit(0x68); EmitLabelVa("str_parachute");               // push offset str_parachute
        Emit(0x8B, 0x16);                                       // mov edx,[esi]
        Emit(0x8B, 0xCE);                                       // mov ecx,esi
        Emit(0xFF, 0x12);                                       // call [edx]

        Emit(0xB0, 0x01);                                       // mov al,1
        Emit(0x5F, 0x5E, 0x5B);                                 // pop edi; pop esi; pop ebx
        Emit(0x8B, 0xE5, 0x5D);                                 // mov esp,ebp; pop ebp
        Emit(0xC2, 0x08, 0x00);                                 // ret 8

        // Fallback: restore original stack/registers/this and tail-jump to 0x478D7A
        Mark("fallback");
        Emit(0x8B, 0x4D, 0xFC);                                 // mov ecx,[ebp-4] (origThis)
        Emit(0x5F, 0x5E, 0x5B);                                 // pop edi; pop esi; pop ebx
        Emit(0x8B, 0xE5, 0x5D);                                 // mov esp,ebp; pop ebp
        JmpAbs(fallbackHandlerVa);

        // Local subroutine: insert_pair(eax=int32 key, ecx=uint32 valBits)
        // Uses caller's ebp frame; preserves esi and ebp.
        Mark("insert_pair");
        Emit(0x8B, 0x5D, 0xB8);                                 // mov ebx,[ebp-0x48] (pairCount)
        Emit(0x8D, 0xBD, 0x20, 0xFE, 0xFF, 0xFF);               // lea edi,[ebp-0x1E0] (&pairs[0])
        Emit(0x31, 0xD2);                                       // xor edx,edx (k = 0)
        Mark("ins_scan");
        Emit(0x39, 0xDA);                                       // cmp edx,ebx
        Jcc(0x83, "ins_append");                                // jae ins_append
        Emit(0x39, 0x04, 0xD7);                                 // cmp [edi+edx*8],eax
        Jcc(0x84, "ins_replace");                               // je ins_replace
        Emit(0x42);                                             // inc edx
        Jmp("ins_scan");
        Mark("ins_replace");
        Emit(0x89, 0x4C, 0xD7, 0x04);                           // mov [edi+edx*8+4],ecx
        Emit(0xC3);                                             // ret
        Mark("ins_append");
        Emit(0x83, 0xFB, 0x20);                                 // cmp ebx,32
        Jcc(0x83, "ins_ret");                                   // jae ins_ret
        Emit(0x89, 0x04, 0xDF);                                 // mov [edi+ebx*8],eax
        Emit(0x89, 0x4C, 0xDF, 0x04);                           // mov [edi+ebx*8+4],ecx
        Emit(0x43);                                             // inc ebx
        Emit(0x89, 0x5D, 0xB8);                                 // mov [ebp-0x48],ebx
        Mark("ins_ret");
        Emit(0xC3);                                             // ret

        // Read-only ASCII literals
        Mark("str_empty");
        Emit(0x00);
        Mark("str_parachute");
        code.AddRange(Encoding.ASCII.GetBytes("parachutelauncher\0"));

        byte[] bytes = code.ToArray();
        if (bytes.Length > TableOffsetInExtension)
            throw new InvalidDataException($"weapon enchant helper exceeds 0x{TableOffsetInExtension:X} reserve: {bytes.Length}");
        foreach (var (pos, target) in relFixups)
            BitConverter.GetBytes(labels[target] - (pos + 4)).CopyTo(bytes, pos);
        foreach (var (pos, target) in absFixups)
            BitConverter.GetBytes(unchecked(helperVa + (uint)labels[target])).CopyTo(bytes, pos);
        return bytes;
    }

    internal static byte[] BuildExtensionPayload(uint extensionVa, CardRecord[] cards)
    {
        byte[] table = EncodeTable(cards);
        if (TableOffsetInExtension + table.Length > ExtensionSize)
            throw new InvalidDataException($"enchant table exceeds extension reserve ({table.Length} B)");
        byte[] helper = BuildHelper(extensionVa, unchecked(extensionVa + (uint)TableOffsetInExtension), (uint)cards.Length);
        var payload = new byte[ExtensionSize];
        helper.CopyTo(payload, 0);
        table.CopyTo(payload, TableOffsetInExtension);
        return payload;
    }

    private static (int Nt, int Optional, int LocalHeader, int LocalRva, int LocalVSize, int LocalRawSize, int LocalRawOff) Inspect(byte[] image)
    {
        var pe = new PeImage(image);
        int nt = checked((int)pe.Read32(60)), opt = nt + 24;
        if (pe.Read32(opt + 28) != ImageBase) throw new InvalidDataException("unsupported weapon-enchant client base");
        if (pe.Read32(opt + 32) != 0x1000 || pe.Read32(opt + 36) != 0x200) throw new InvalidDataException("unsupported PE alignment");
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        int last = table + (count - 1) * 40;
        if (Encoding.ASCII.GetString(image, last, 8).TrimEnd('\0') != ".oflocal")
            throw new InvalidDataException(".oflocal is not the trailing PE section");
        bool hasOfload = Enumerable.Range(0, count).Select(i => table + i * 40)
            .Any(h => Encoding.ASCII.GetString(image, h, 8).TrimEnd('\0') == ".ofload" && pe.Read32(h + 12) == SpawnWeaponPatch.HelperRva);
        if (!hasOfload) throw new InvalidDataException("missing .ofload spawn descriptor section");
        return (nt, opt, last, checked((int)pe.Read32(last + 12)), checked((int)pe.Read32(last + 8)), checked((int)pe.Read32(last + 16)), checked((int)pe.Read32(last + 20)));
    }

    internal static bool IsInstalled(byte[] image, CardRecord[] cards)
    {
        var pe = new PeImage(image);
        var info = Inspect(image);
        if (info.LocalVSize != ExpandedLocalSize || info.LocalRawSize != ExpandedLocalSize) return false;
        uint extVa = ImageBase + (uint)(info.LocalRva + ExtensionOffset);
        if (pe.Read32(pe.Offset(VtableSlotRva, 4)) != extVa) return false;
        byte[] expected = BuildExtensionPayload(extVa, cards);
        return image.AsSpan(info.LocalRawOff + ExtensionOffset, ExtensionSize).SequenceEqual(expected);
    }

    internal static byte[] Patch(byte[] before, CardRecord[] cards, bool install = true)
    {
        LocalWalletPatch.Patch(before);
        var pe = new PeImage(before);
        var info = Inspect(before);
        if (pe.RelocationIntersects(VtableSlotRva, VtableSlotRva + 4))
            throw new InvalidDataException("vtable slot intersects relocation");
        if (info.LocalVSize != info.LocalRawSize || info.LocalRawOff + info.LocalRawSize != before.Length)
            throw new InvalidDataException("unexpected .oflocal trailing layout");
        if (info.LocalVSize is not (BaseLocalSize or ExpandedLocalSize))
            throw new InvalidDataException($"unexpected .oflocal size 0x{info.LocalVSize:X}");

        int slotOff = pe.Offset(VtableSlotRva, 4);
        uint currentSlot = pe.Read32(slotOff);
        uint extVa = ImageBase + (uint)(info.LocalRva + ExtensionOffset);
        bool shipped = currentSlot == OriginalHandlerVa;
        bool hooked = currentSlot == extVa;
        if (!shipped && !hooked)
            throw new InvalidDataException($"unknown GameStage::vtable[6] target 0x{currentSlot:X8}");

        if (!install)
        {
            if (shipped && info.LocalVSize == BaseLocalSize) return (byte[])before.Clone();
            var restored = new byte[info.LocalRawOff + BaseLocalSize];
            Buffer.BlockCopy(before, 0, restored, 0, restored.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(slotOff, 4), OriginalHandlerVa);
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(info.LocalHeader + 8, 4), BaseLocalSize);
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(info.LocalHeader + 16, 4), BaseLocalSize);
            uint oldSizeOfCode = pe.Read32(info.Optional + 4);
            if (info.LocalVSize == ExpandedLocalSize)
                BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(info.Optional + 4, 4), checked(oldSizeOfCode - ExtensionSize));
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(info.Optional + 56, 4), (uint)(info.LocalRva + BaseLocalSize));
            var rpe = new PeImage(restored);
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(rpe.ChecksumOffset, 4), rpe.Checksum(restored));
            return restored;
        }

        byte[] payload = BuildExtensionPayload(extVa, cards);
        if (hooked && info.LocalVSize == ExpandedLocalSize && before.AsSpan(info.LocalRawOff + ExtensionOffset, ExtensionSize).SequenceEqual(payload))
            return (byte[])before.Clone();

        var after = new byte[info.LocalRawOff + ExpandedLocalSize];
        Buffer.BlockCopy(before, 0, after, 0, info.LocalRawOff + BaseLocalSize);
        payload.CopyTo(after, info.LocalRawOff + ExtensionOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(slotOff, 4), extVa);
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(info.LocalHeader + 8, 4), ExpandedLocalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(info.LocalHeader + 16, 4), ExpandedLocalSize);
        if (info.LocalVSize == BaseLocalSize)
        {
            uint oldSizeOfCode = pe.Read32(info.Optional + 4);
            BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(info.Optional + 4, 4), checked(oldSizeOfCode + ExtensionSize));
        }
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(info.Optional + 56, 4), (uint)(info.LocalRva + ExpandedLocalSize));
        var ape = new PeImage(after);
        BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(ape.ChecksumOffset, 4), ape.Checksum(after));
        return after;
    }
}
