using System.Buffers.Binary;
using System.Diagnostics;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;

namespace BfoOffline;

// Adds female combat & radio voice audio for all 5 female full-set characters
// (`cok_aa_fem_*`), leaving male soldiers 100% on original audio.
//
// Fixes & features (V3):
//   1. Fixes the S_Death hook offset bug from V1 (`Soldier* = esi - 0x190`).
//   2. Hooks `S_Injury` (RVA 0x4BDA64, 2D local hit grunt) and `S_Injury3d`
//      (RVA 0x4BDABC, 3D hit grunt) by recovering victim `Soldier*` from
//      `[esp+0x1B8]` through the exact native chain (0x83DE10 -> 0x32D8F0 ->
//      vtbl[0x50]) and swapping to `S_Injury_Fem` / `S_Injury3d_Fem`.
//   3. Hooks `VoiceMessages::playRadioMessage` call site (RVA 0xD8667) in
//      addition to `VoiceMessages::playSoldierVO` (RVA 0x399393) so radio-only
//      and Q-menu callouts also play female voiceover instead of male .ogg.
//   4. Synthesizes 5 missing unique stems (93 WAVs total in `sound/vo_fem/`)
//      plus 4 `gamesounds.con` aliases and normalizes `_sl_`/`_c_` role tags to
//      `_tm_` inside a shared `.offem` helper, covering all 220 `player_*` and
//      `auto_moodgp_*` stems across grunt, squad leader, and commander roles.
//   5. Expands `.offem` to 0xC00 bytes (`BFOL_FEMVOICE_V3`, `BFOL_FEMALE_SOUNDS_V3`).
internal static class FemaleVoicePatch
{
    internal const string SectionName = ".offem";
    internal const int DeathHookRva = 0x4D5FD2;
    internal const int DeathHookLength = 5;
    internal const int DeathResumeRva = 0x4D5FDE;

    internal const int VoHookRva = 0x399393;
    internal const int VoHookLength = 6;
    internal const int VoResumeFallbackRva = 0x399399;
    internal const int VoResumeSkipRva = 0x399437;
    internal const int VoResumePlayedRva = 0x39949E;

    internal const int RadioHookRva = 0xD8667;
    internal const int RadioHookLength = 5;
    internal const int RadioResumeRva = 0xD866C;
    internal const int RadioPlayTargetRva = 0x398C70;
    internal const int LookupSpeechRva = 0x398BA0;

    // Weapon::reload (0x1F9D70) gates AUTO_MOODGP_reloading on two conditions:
    //   1. RVA 0x1F9DFB: `cmp eax, 1; jne 0x1F9E7A` (83 F8 01 75 7A) checks
    //      DefaultAmmoComp::getAmmoType() (vtbl[0xE4] -> [m_template+0x08]),
    //      skipping all 48 itemIndex 2/3 firearms whose ammoType defaults to 0
    //      (e.g. rurif_ak47*, rulmg_pkm*, chlmg_type95*, gbrif_l96a1*,
    //      uspis_92fs*, uspis_dsrteagle*, shotguns). Changing `jne` (75) to
    //      `ja` (77) allows ammoType 0 or 1 while still skipping >=2 (e.g. 15).
    //   2. RVA 0x1F9E57: passes playLocal=0 (6A 00) to RadioMessageManager::
    //      sendRadioMessage (0x338DD0). Patching to playLocal=1 (6A 01) lets the
    //      local soldier hear their own reload callout; 0x338E8A still clears
    //      playLocal for non-local players.
    internal const int ReloadAmmoTypeRva = 0x1F9DFB;
    internal const int ReloadAmmoTypeLength = 5;
    internal const int ReloadLocalVoRva = 0x1F9E57;
    internal const int ReloadLocalVoLength = 2;

    internal const int InjuryHookRva = 0x4BDA64;
    internal const int InjuryHookLength = 5;
    internal const int InjuryResumeRva = 0x4BDA69;

    internal const int Injury3dHookRva = 0x4BDABC;
    internal const int Injury3dHookLength = 5;
    internal const int Injury3dResumeRva = 0x4BDAC1;

    internal const int VictimResolve1Rva = 0x83DE10;
    internal const int VictimResolve2Rva = 0x32D8F0;

    internal const int SoundManagerGlobalRva = 0xC93D78;
    internal const int StringCtorCStrIatRva = 0xAB86F8;    // MSVCP90 basic_string::basic_string(const char*)
    internal const int StringAssignCStrIatRva = 0xAB85E0;  // MSVCP90 basic_string::operator=(const char*)
    internal const int StringDtorIatRva = 0xAB85B4;        // MSVCP90 basic_string::~basic_string()

    internal const int V1Reserve = 0x200;
    internal const int V2Reserve = 0x600;
    internal const int Reserve = 0xC00;
    internal const int DeathStubOffset = 0x100;
    internal const int VoHelperOffset = 0x1A0;
    internal const int VoStubOffset = 0x440;
    internal const int RadioStubOffset = 0x6A0;
    internal const int InjuryStubOffset = 0x860;
    internal const int Injury3dStubOffset = 0x940;
    internal const int FemDeathStrOffset = 0xA20;
    internal const int FemInjuryStrOffset = 0xA40;
    internal const int FemInjury3dStrOffset = 0xA60;
    internal const int MarkerOffset = 0xA80;

    // Legacy V2 layout constants retained strictly for safe upgrade/restore.
    private const int V2VoStubOffset = 0x1A0;

    internal static readonly byte[] OriginalDeathHook = Platform.FromHex("8b118b522c");
    internal static readonly byte[] OriginalVoHook = Platform.FromHex("8b8d80260000");
    internal static readonly byte[] OriginalRadioHook = Platform.FromHex("e804062c00");
    internal static readonly byte[] OriginalReloadAmmoType = Platform.FromHex("83f801757a");
    internal static readonly byte[] PatchedReloadAmmoType = Platform.FromHex("83f801777a");
    internal static readonly byte[] OriginalReloadLocalVo = Platform.FromHex("6a00");
    internal static readonly byte[] PatchedReloadLocalVo = Platform.FromHex("6a01");
    internal static readonly byte[] OriginalInjuryHook = Platform.FromHex("8d54246452");
    internal static readonly byte[] OriginalInjury3dHook = Platform.FromHex("8d44244850");
    private static readonly byte[] FemDeathName = Encoding.ASCII.GetBytes("S_Death_Fem\0");
    private static readonly byte[] FemInjuryName = Encoding.ASCII.GetBytes("S_Injury_Fem\0");
    private static readonly byte[] FemInjury3dName = Encoding.ASCII.GetBytes("S_Injury3d_Fem\0");
    private static readonly byte[] Marker = Encoding.ASCII.GetBytes("BFOL_FEMVOICE_V3\0");
    private const string GamesoundsMarkerV1 = "rem === BFOL_FEMALE_SOUNDS_V1 ===";
    private const string GamesoundsMarkerV2 = "rem === BFOL_FEMALE_SOUNDS_V2 ===";
    private const string GamesoundsMarkerV3 = "rem === BFOL_FEMALE_SOUNDS_V3 ===";

    internal readonly record struct WavSpec(string SourceArchive, string SourceEntry, string DestEntry);
    internal readonly record struct VoCue(string Stem, string Phrase, bool RadioFilter, int Rate);

    internal static readonly VoCue[] RadioCues =
    [
        // Automatic combat callouts (frequently heard in normal matches without pressing Q)
        new("auto_moodgp_tm_ammohere", "Ammo here!", false, 1),
        new("auto_moodgp_tm_ammohere_alt", "Dropping ammo!", false, 2),
        new("auto_moodgp_tm_friendlyfire", "Watch your fire!", false, 2),
        new("auto_moodgp_tm_friendlyfire_alt", "Hold fire, friendly!", false, 2),
        new("auto_moodgp_tm_goodtogo", "Good to go.", false, 1),
        new("auto_moodgp_tm_goodtogo_alt", "All set, moving.", false, 1),
        new("auto_moodgp_tm_gotlock", "Target locked.", true, 1),
        new("auto_moodgp_tm_gotlock_alt", "Got lock!", true, 2),
        new("auto_moodgp_tm_healhere", "Medkit down!", false, 1),
        new("auto_moodgp_tm_healhere_alt", "Patch up here!", false, 2),
        new("auto_moodgp_tm_incominggrenade", "Grenade!", false, 2),
        new("auto_moodgp_tm_incominggrenade_alt", "Watch out, grenade!", false, 2),
        new("auto_moodgp_tm_mandownscream", "Man down!", true, 2),
        new("auto_moodgp_tm_mandownscream_alt", "Soldier down!", true, 2),
        new("auto_moodgp_tm_missilefired", "Missile fired!", true, 2),
        new("auto_moodgp_tm_missilefired_alt", "Fox one, missile away!", true, 2),
        new("auto_moodgp_tm_outofammo", "Out of ammo!", false, 1),
        new("auto_moodgp_tm_outofammo_alt", "I'm dry!", false, 2),
        new("auto_moodgp_tm_outofmedic", "Out of medkits!", false, 1),
        new("auto_moodgp_tm_outofmedic_alt", "No more supplies!", false, 1),
        new("auto_moodgp_tm_recharging", "Recharging.", false, 1),
        new("auto_moodgp_tm_recharging_alt", "Stand by, recharging.", false, 1),
        new("auto_moodgp_tm_reloading", "Reloading!", false, 1),
        new("auto_moodgp_tm_reloading_alt", "Covering, reloading!", false, 2),
        new("auto_moodgp_tm_throwingflashbang", "Flash out!", false, 2),
        new("auto_moodgp_tm_throwingflashbang_alt", "Throwing flashbang!", false, 2),
        new("auto_moodgp_tm_throwingfraggrenade", "Frag out!", false, 2),
        new("auto_moodgp_tm_throwingfraggrenade_alt", "Throwing grenade!", false, 2),
        new("auto_moodgp_tm_throwingsmokegrenade", "Smoke out!", false, 1),
        new("auto_moodgp_tm_throwingsmokegrenade_alt", "Popping smoke!", false, 2),
        new("auto_moodgp_tm_usingshockpaddles", "Clear!", false, 2),

        // Player-triggered radio messages
        new("player_confirm_tm_negative", "Negative.", true, 1),
        new("player_confirm_tm_negative_alt", "No way, negative.", true, 1),
        new("player_confirm_tm_rogerthat", "Roger that.", true, 1),
        new("player_confirm_tm_rogerthat_alt", "Copy, roger.", true, 1),
        new("player_confirm_tm_sorry", "Sorry about that.", true, 1),
        new("player_confirm_tm_sorry_alt", "My bad, sorry.", true, 1),
        new("player_confirm_tm_thankyou", "Thank you!", true, 1),
        new("player_confirm_tm_thankyou_alt", "Thanks!", true, 2),
        new("player_request_sl_requestadv", "Requesting advance orders.", true, 1),
        new("player_request_sl_requestadv_alt", "Ready to move up.", true, 1),
        new("player_request_sl_requestsupplies", "Requesting supply drop!", true, 1),
        new("player_request_sl_requestsupplies_alt", "Need supplies on my position.", true, 1),
        new("player_request_tm_getin", "Get in!", true, 2),
        new("player_request_tm_getin_alt", "Hop in, let's roll!", true, 2),
        new("player_request_tm_requestammo", "Need ammo!", true, 2),
        new("player_request_tm_requestammo_alt", "Requesting ammunition!", true, 1),
        new("player_request_tm_requestartillery", "Requesting artillery!", true, 1),
        new("player_request_tm_requestmedic", "Need a medic!", true, 2),
        new("player_request_tm_requestmedic_alt", "Medic, over here!", true, 2),
        new("player_request_tm_requestorders", "Requesting orders.", true, 1),
        new("player_request_tm_requestorders_alt", "What are our orders?", true, 1),
        new("player_request_tm_requestpickup", "Need a pickup!", true, 1),
        new("player_request_tm_requestpickup_alt", "Requesting transport!", true, 1),
        new("player_request_tm_requestreinforcements", "Need reinforcements!", true, 2),
        new("player_request_tm_requestreinforcements_alt", "Send backup!", true, 2),
        new("player_request_tm_requestrepairs", "Need repairs!", true, 2),
        new("player_request_tm_requestrepairs_alt", "Requesting repair!", true, 1),
        new("player_request_tm_requestuav", "Requesting UAV!", true, 1),
        new("player_spotted_tm_destroyedbridge", "Bridge is down!", true, 1),
        new("player_spotted_tm_enemyaaspotted", "Enemy anti air spotted!", true, 1),
        new("player_spotted_tm_enemyaaspotted_alt", "Hostile AA in sight!", true, 2),
        new("player_spotted_tm_enemyapcspotted", "Enemy APC spotted!", true, 1),
        new("player_spotted_tm_enemyapcspotted_alt", "Hostile armor spotted!", true, 2),
        new("player_spotted_tm_enemyboatspotted", "Enemy boat spotted!", true, 1),
        new("player_spotted_tm_enemycarspotted", "Enemy vehicle spotted!", true, 1),
        new("player_spotted_tm_enemycarspotted_alt", "Hostile transport ahead!", true, 2),
        new("player_spotted_tm_enemyforcesspotted", "Enemy forces spotted!", true, 1),
        new("player_spotted_tm_enemyforcesspotted_alt", "Hostiles in the area!", true, 2),
        new("player_spotted_tm_enemyhelicopterspotted", "Enemy chopper spotted!", true, 1),
        new("player_spotted_tm_enemyhelicopterspotted_alt", "Hostile helicopter!", true, 2),
        new("player_spotted_tm_enemyinfantryspotted", "Enemy infantry spotted!", true, 1),
        new("player_spotted_tm_enemyinfantryspotted_alt", "Hostile soldier spotted!", true, 2),
        new("player_spotted_tm_enemyjetspotted", "Enemy jet spotted!", true, 1),
        new("player_spotted_tm_enemyjetspotted_alt", "Hostile aircraft!", true, 2),
        new("player_spotted_tm_enemyminespotted", "Enemy mines spotted!", true, 1),
        new("player_spotted_tm_enemyminespotted_alt", "Watch out, mines!", true, 2),
        new("player_spotted_tm_enemysniperspotted", "Enemy sniper spotted!", true, 2),
        new("player_spotted_tm_enemysniperspotted_alt", "Sniper! Get down!", true, 2),
        new("player_spotted_tm_enemytankspotted", "Enemy tank spotted!", true, 2),
        new("player_spotted_tm_enemytankspotted_alt", "Hostile armor, tank ahead!", true, 2),
        new("player_spotted_tm_enemywbspotted", "Enemy boat ahead!", true, 1),
        new("player_tactics_tm_bailout", "Bail out!", true, 2),
        new("player_tactics_tm_bailout_alt", "Get out now!", true, 2),
        new("player_tactics_tm_cantgothere", "Negative, can't go there.", true, 1),
        new("player_tactics_tm_followme", "Follow me!", true, 2),
        new("player_tactics_tm_gogogo", "Go, go, go!", true, 2),
        new("player_tactics_tm_gogogo_alt", "Move out!", true, 2),
        // V3: remaining unique stems lacking a _tm_ counterpart in V2
        new("auto_moodgp_leavingcombatarea", "Leaving the combat area!", false, 2),
        new("auto_moodgp_leavingcombatarea_alt", "Turn back, out of bounds!", false, 2),
        new("player_request_tm_requestartillery_alt", "Fire mission, need artillery!", true, 2),
        new("player_request_tm_requestuav_alt", "Need UAV sweep!", true, 2),
        new("player_spotted_tm_enemyboatspotted_alt", "Hostile boat ahead!", true, 2),
    ];

    // Normalized `_tm_` aliases pointing to already-existing `player_request_sl_*` WAVs.
    internal static readonly (string AliasStem, string TargetStem)[] SoundAliases =
    [
        ("player_request_tm_requestadv", "player_request_sl_requestadv"),
        ("player_request_tm_requestadv_alt", "player_request_sl_requestadv_alt"),
        ("player_request_tm_requestsupplies", "player_request_sl_requestsupplies"),
        ("player_request_tm_requestsupplies_alt", "player_request_sl_requestsupplies_alt"),
    ];

    private static int ClampInt(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);
    private static double ClampDouble(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    private static int Align(int value, int alignment) => checked((value + alignment - 1) / alignment * alignment);

    internal static WavSpec[] BuildSpecs()
    {
        var list = new List<WavSpec>(24);
        for (int i = 1; i <= 15; i++)
            list.Add(new("common.vfs", $"sound/die/die_{i:D2}.wav", $"sound/die_fem/die_{i:D2}.wav"));
        for (int i = 1; i <= 5; i++)
            list.Add(new("common.vfs", $"sound/die/ouch_{i:D2}.wav", $"sound/die_fem/ouch_{i:D2}.wav"));
        for (int i = 1; i <= 4; i++)
            list.Add(new("soldiers.vfs", $"common/sound/cough/cough_{i:D2}.wav", $"sound/die_fem/cough_{i:D2}.wav"));
        return list.ToArray();
    }

    private static void PatchFixups(List<byte> code, Dictionary<string, int> labels, List<(int pos, string target, int width)> relFixups, int maxLen, string tag)
    {
        if (code.Count > maxLen)
            throw new InvalidDataException($"{tag} stub overflow: {code.Count} > {maxLen}");
        foreach (var (pos, target, width) in relFixups)
        {
            int delta = labels[target] - (pos + width);
            if (width == 1)
            {
                if (delta < -128 || delta > 127)
                    throw new InvalidDataException($"{tag} short branch overflow: {target}={delta}");
                code[pos] = unchecked((byte)(sbyte)delta);
            }
            else
            {
                var bytes = BitConverter.GetBytes(delta);
                for (int i = 0; i < 4; i++) code[pos + i] = bytes[i];
            }
        }
    }

    // Shared position-independent helper at .offem+0x000.
    // Input: eax = Soldier*. Output: al = 1 if slot-8 template name starts with
    // case-insensitive "cok_aa_fem_", else 0. Preserves ebx, ebp, esi, edi.
    internal static byte[] BuildIsFemaleHelper()
    {
        var code = new List<byte>(220);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Rel8(byte op, string target) { E(op); fixups.Add((code.Count, target, 1)); E(0); }
        void Rel32Cond(byte op2, string target) { E(0x0F, op2); fixups.Add((code.Count, target, 4)); U32(0); }

        E(0x3D, 0x00, 0x00, 0x01, 0x00);       // cmp eax, 0x10000
        Rel32Cond(0x82, "ret_false");
        E(0x8B, 0x80, 0x38, 0x03, 0x00, 0x00); // mov eax, [eax+0x338]
        E(0x3D, 0x00, 0x00, 0x01, 0x00);       // cmp eax, 0x10000
        Rel32Cond(0x82, "ret_false");
        E(0x8B, 0x40, 0x20);                   // mov eax, [eax+0x20] (slot 8 Object*)
        E(0x3D, 0x00, 0x00, 0x01, 0x00);       // cmp eax, 0x10000
        Rel32Cond(0x82, "ret_false");
        E(0x8B, 0x40, 0x2C);                   // mov eax, [eax+0x2C] (Template*)
        E(0x3D, 0x00, 0x00, 0x01, 0x00);       // cmp eax, 0x10000
        Rel32Cond(0x82, "ret_false");
        E(0x8B, 0x50, 0x68);                   // mov edx, [eax+0x68] (NameComponent vtbl)
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00); // cmp edx, 0x10000
        Rel32Cond(0x82, "ret_false");
        E(0x8D, 0x48, 0x68);                   // lea ecx, [eax+0x68]
        E(0x8B, 0x42, 0x18);                   // mov eax, [edx+0x18]
        E(0x3D, 0x00, 0x00, 0x01, 0x00);       // cmp eax, 0x10000
        Rel32Cond(0x82, "ret_false");
        E(0xFF, 0xD0);                         // call eax (const std::string*)
        E(0x3D, 0x00, 0x00, 0x01, 0x00);       // cmp eax, 0x10000
        Rel32Cond(0x82, "ret_false");

        E(0x83, 0x78, 0x14, 0x0B);             // cmp dword ptr [eax+0x14], 11 ("cok_aa_fem_")
        Rel32Cond(0x82, "ret_false");
        E(0x8D, 0x48, 0x04);                   // lea ecx, [eax+0x04] (SSO)
        E(0x83, 0x78, 0x18, 0x10);             // cmp dword ptr [eax+0x18], 0x10 (_Myres)
        Rel8(0x72, "str_ok");
        E(0x8B, 0x48, 0x04);                   // mov ecx, [eax+0x04] (heap)
        E(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00); // cmp ecx, 0x10000
        Rel32Cond(0x82, "ret_false");

        Mark("str_ok");
        E(0x8B, 0x11);                         // mov edx, [ecx]
        E(0x81, 0xCA, 0x20, 0x20, 0x20, 0x00); // or edx, 0x00202020
        E(0x81, 0xFA, 0x63, 0x6F, 0x6B, 0x5F); // cmp edx, "cok_"
        Rel8(0x75, "ret_false");
        E(0x8B, 0x51, 0x04);                   // mov edx, [ecx+4]
        E(0x81, 0xCA, 0x20, 0x20, 0x00, 0x20); // or edx, 0x20002020
        E(0x81, 0xFA, 0x61, 0x61, 0x5F, 0x66); // cmp edx, "aa_f"
        Rel8(0x75, "ret_false");
        E(0x8B, 0x51, 0x08);                   // mov edx, [ecx+8]
        E(0x81, 0xE2, 0xFF, 0xFF, 0xFF, 0x00); // and edx, 0x00FFFFFF
        E(0x81, 0xCA, 0x20, 0x20, 0x00, 0x00); // or edx, 0x00002020
        E(0x81, 0xFA, 0x65, 0x6D, 0x5F, 0x00); // cmp edx, "em_\0"
        Rel8(0x75, "ret_false");
        E(0xB0, 0x01);                         // mov al, 1
        E(0xC3);                               // ret

        Mark("ret_false");
        E(0x32, 0xC0);                         // xor al, al
        E(0xC3);                               // ret

        PatchFixups(code, labels, fixups, DeathStubOffset, "IsFemaleSoldier");
        return code.ToArray();
    }

    // S_Death hook at RVA 0x4D5FD2 -> .offem+DeathStubOffset.
    // On entry: ecx = SoundManager*, esi = Soldier + 0x190, [esp+4] = std::string("S_Death").
    internal static byte[] BuildDeathStub(int sectionRva)
    {
        int stubRva = sectionRva + DeathStubOffset;
        var code = new List<byte>(128);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Rel8(byte op, string target) { E(op); fixups.Add((code.Count, target, 1)); E(0); }

        E(0x55);                                     // push ebp (esp = orig - 4)
        E(0x53);                                     // push ebx (esp = orig - 8)
        E(0x51);                                     // push ecx (esp = orig - 0x0C, &str = esp + 0x10)
        E(0xE8, 0x00, 0x00, 0x00, 0x00);             // call $+5
        int afterCall = code.Count;
        E(0x5D);                                     // pop ebp
        E(0x81, 0xED); U32(checked((uint)(stubRva + afterCall))); // sub ebp, stubRva+afterCall (ebp = moduleBase)

        // RVA 0x4D5F63 executed `add esi, 0x190`, so Soldier* = esi - 0x190 ([esi+0x1A8] == [Soldier+0x338]).
        E(0x81, 0xFE, 0x90, 0x01, 0x01, 0x00);       // cmp esi, 0x10190
        Rel8(0x72, "done");
        E(0x8D, 0x86, 0x70, 0xFE, 0xFF, 0xFF);       // lea eax, [esi - 0x190]
        E(0x8D, 0x95); U32(checked((uint)sectionRva)); // lea edx, [ebp + sectionRva] (IsFemaleSoldier)
        E(0xFF, 0xD2);                               // call edx
        E(0x84, 0xC0);                               // test al, al
        Rel8(0x74, "done");

        E(0x8D, 0x85); U32(checked((uint)(sectionRva + FemDeathStrOffset))); // lea eax, [ebp + "S_Death_Fem"]
        E(0x50);                                     // push eax (esp = orig - 0x10)
        E(0x8D, 0x4C, 0x24, 0x14);                   // lea ecx, [esp+0x14] (&str = orig + 4)
        E(0xFF, 0x95); U32(StringAssignCStrIatRva);  // call [ebp + operator=(const char*)] (ret 4)

        Mark("done");
        E(0x59);                                     // pop ecx (SoundManager*)
        E(0x8B, 0x11);                               // mov edx, [ecx]
        E(0x8B, 0x52, 0x2C);                         // mov edx, [edx+0x2C]
        E(0x8D, 0x44, 0x24, 0x0C);                   // lea eax, [esp+0x0C] (&str = orig + 4)
        E(0x50);                                     // push eax
        E(0xFF, 0xD2);                               // call edx (ret 4)
        E(0x8D, 0x85); U32(DeathResumeRva);          // lea eax, [ebp + 0x4D5FDE]
        E(0x5B);                                     // pop ebx
        E(0x5D);                                     // pop ebp
        E(0xFF, 0xE0);                               // jmp eax

        PatchFixups(code, labels, fixups, VoHelperOffset - DeathStubOffset, "S_Death_Fem");
        return code.ToArray();
    }

    // Shared helper at .offem+VoHelperOffset.
    // Input: eax = VoiceMessages*, ebx = speechId, edi = moduleBase.
    // Output: al = 1 if VF_<normalized_stem> was played via SoundManager->vtbl[0x2C], else 0.
    // Normalizes `_sl_` / `_c_` role tags to `_tm_` inside `auto_moodgp_*` and `player_<cat>_*`
    // so all 220 stems across grunt/squadleader/commander map to the 93 WAVs + 4 aliases.
    // Preserves ebx, ebp, esi, edi.
    internal static byte[] BuildVoHelper(int sectionRva)
    {
        int stubRva = sectionRva + VoHelperOffset;
        var code = new List<byte>(360);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Rel8(byte op, string target) { E(op); fixups.Add((code.Count, target, 1)); E(0); }
        void Rel32Cond(byte op2, string target) { E(0x0F, op2); fixups.Add((code.Count, target, 4)); U32(0); }

        // Stack after `sub esp, 0xC0`:
        //   [esp+0x00 .. 0x4F] = rawStem[80]
        //   [esp+0x50 .. 0x9F] = vfName[80]
        //   [esp+0xA0 .. 0xBB] = MSVC9 std::string (28 bytes)
        E(0x55);                         // push ebp
        E(0x53);                         // push ebx
        E(0x56);                         // push esi
        E(0x57);                         // push edi
        E(0x81, 0xEC, 0xC0, 0x00, 0x00, 0x00); // sub esp, 0xC0

        // Try vector [eax+0x2680] (stride 0x20), fallback to [eax+0x2690] if empty or out of range.
        E(0x8B, 0xE8);                   // mov ebp, eax (VoiceMessages*)
        E(0x8B, 0x8D, 0x80, 0x26, 0x00, 0x00); // mov ecx, [ebp+0x2680]
        E(0x8B, 0x95, 0x84, 0x26, 0x00, 0x00); // mov edx, [ebp+0x2684]
        E(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00); // cmp ecx, 0x10000
        Rel8(0x72, "try_vec2");
        E(0x3B, 0xD1);                   // cmp edx, ecx
        Rel8(0x72, "try_vec2");
        E(0x2B, 0xD1);                   // sub edx, ecx
        E(0xC1, 0xEA, 0x05);             // shr edx, 5
        E(0x3B, 0xDA);                   // cmp ebx, edx
        Rel8(0x73, "try_vec2");
        E(0x8B, 0xC3);                   // mov eax, ebx
        E(0xC1, 0xE0, 0x05);             // shl eax, 5
        E(0x8D, 0x14, 0x01);             // lea edx, [ecx + eax]
        E(0x83, 0x7A, 0x14, 0x00);       // cmp dword ptr [edx+0x14], 0
        Rel8(0x75, "have_str");

        Mark("try_vec2");
        E(0x8B, 0x8D, 0x90, 0x26, 0x00, 0x00); // mov ecx, [ebp+0x2690]
        E(0x8B, 0x95, 0x94, 0x26, 0x00, 0x00); // mov edx, [ebp+0x2694]
        E(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00); // cmp ecx, 0x10000
        Rel32Cond(0x82, "ret_zero");
        E(0x3B, 0xD1);                   // cmp edx, ecx
        Rel32Cond(0x82, "ret_zero");
        E(0x2B, 0xD1);                   // sub edx, ecx
        E(0xC1, 0xEA, 0x05);             // shr edx, 5
        E(0x3B, 0xDA);                   // cmp ebx, edx
        Rel32Cond(0x83, "ret_zero");
        E(0x8B, 0xC3);                   // mov eax, ebx
        E(0xC1, 0xE0, 0x05);             // shl eax, 5
        E(0x8D, 0x14, 0x01);             // lea edx, [ecx + eax]
        E(0x83, 0x7A, 0x14, 0x00);       // cmp dword ptr [edx+0x14], 0
        Rel32Cond(0x84, "ret_zero");

        Mark("have_str");
        E(0x8B, 0x4A, 0x14);             // mov ecx, [edx+0x14] (len)
        E(0x81, 0xF9, 0x04, 0x01, 0x00, 0x00); // cmp ecx, 260
        Rel32Cond(0x87, "ret_zero");
        E(0x8D, 0x42, 0x04);             // lea eax, [edx+0x04] (SSO)
        E(0x83, 0x7A, 0x18, 0x10);       // cmp dword ptr [edx+0x18], 0x10
        Rel8(0x72, "src_ok");
        E(0x8B, 0x42, 0x04);             // mov eax, [edx+0x04] (heap)
        E(0x3D, 0x00, 0x00, 0x01, 0x00); // cmp eax, 0x10000
        Rel32Cond(0x82, "ret_zero");

        Mark("src_ok");
        // Extract lowercased basename stem (without extension) into rawStem ([esp]).
        E(0x8D, 0x34, 0x08);             // lea esi, [eax + ecx] (end)
        E(0x8B, 0xD6);                   // mov edx, esi
        Mark("scan_slash");
        E(0x3B, 0xD0);                   // cmp edx, eax
        Rel8(0x76, "slash_done");
        E(0x4A);                         // dec edx
        E(0x80, 0x3A, 0x2F);             // cmp byte ptr [edx], '/'
        Rel8(0x74, "after_slash");
        E(0x80, 0x3A, 0x5C);             // cmp byte ptr [edx], '\\'
        Rel8(0x75, "scan_slash");
        Mark("after_slash");
        E(0x42);                         // inc edx
        Mark("slash_done");
        E(0x8B, 0xDC);                   // mov ebx, esp (write rawStem; ebx saved)
        E(0xB9, 0x48, 0x00, 0x00, 0x00); // mov ecx, 72 (max stem chars)
        Mark("copy_raw");
        E(0x3B, 0xD6);                   // cmp edx, esi
        Rel8(0x73, "raw_done");
        E(0x8A, 0x02);                   // mov al, [edx]
        E(0x3C, 0x2E);                   // cmp al, '.'
        Rel8(0x74, "raw_done");
        E(0x84, 0xC0);                   // test al, al
        Rel8(0x74, "raw_done");
        E(0x3C, 0x41);                   // cmp al, 'A'
        Rel8(0x72, "raw_lc");
        E(0x3C, 0x5A);                   // cmp al, 'Z'
        Rel8(0x77, "raw_lc");
        E(0x0C, 0x20);                   // or al, 0x20
        Mark("raw_lc");
        E(0x88, 0x03);                   // mov [ebx], al
        E(0x42);                         // inc edx
        E(0x43);                         // inc ebx
        E(0x49);                         // dec ecx
        Rel8(0x75, "copy_raw");
        Mark("raw_done");
        E(0xC6, 0x03, 0x00);             // mov byte ptr [ebx], 0

        // Write "VF_" prefix into vfName ([esp+0x50]).
        E(0x8B, 0xF4);                   // mov esi, esp (rawStem cursor)
        E(0x8D, 0x5C, 0x24, 0x50);       // lea ebx, [esp+0x50] (vfName cursor)
        E(0xC6, 0x03, 0x56);             // 'V'
        E(0xC6, 0x43, 0x01, 0x46);       // 'F'
        E(0xC6, 0x43, 0x02, 0x5F);       // '_'
        E(0x83, 0xC3, 0x03);             // ebx = vfName + 3

        // Check prefix: "player_" or "auto_moodgp_".
        E(0x8B, 0x06);                   // mov eax, [esi]
        E(0x3D, 0x70, 0x6C, 0x61, 0x79); // cmp eax, "play"
        Rel8(0x75, "chk_auto");
        E(0x8B, 0x46, 0x04);             // mov eax, [esi+4]
        E(0x25, 0xFF, 0xFF, 0xFF, 0x00);
        E(0x3D, 0x65, 0x72, 0x5F, 0x00); // cmp eax, "er_\0"
        Rel32Cond(0x85, "ret_zero");

        // Copy "player_" (7 bytes), then category chars up to & including next '_'.
        E(0xB9, 0x07, 0x00, 0x00, 0x00); // ecx = 7
        Mark("cp_play");
        E(0x8A, 0x06); E(0x88, 0x03); E(0x46); E(0x43); E(0x49); Rel8(0x75, "cp_play");
        E(0xB9, 0x10, 0x00, 0x00, 0x00); // max 16 chars for category
        Mark("cp_cat");
        E(0x8A, 0x06);
        E(0x84, 0xC0); Rel32Cond(0x84, "ret_zero");
        E(0x88, 0x03); E(0x46); E(0x43);
        E(0x3C, 0x5F);                   // '_'
        Rel8(0x74, "norm_role");
        E(0x49); Rel8(0x75, "cp_cat");
        E(0xEB, 0x00); fixups.Add((code.Count - 1, "copy_rest", 1)); // jump copy_rest

        Mark("chk_auto");
        E(0x3D, 0x61, 0x75, 0x74, 0x6F); // "auto"
        Rel32Cond(0x85, "ret_zero");
        E(0x8B, 0x46, 0x04);
        E(0x3D, 0x5F, 0x6D, 0x6F, 0x6F); // "_moo"
        Rel32Cond(0x85, "ret_zero");
        E(0x8B, 0x46, 0x08);
        E(0x3D, 0x64, 0x67, 0x70, 0x5F); // "dgp_"
        Rel32Cond(0x85, "ret_zero");
        E(0xB9, 0x0C, 0x00, 0x00, 0x00); // ecx = 12 ("auto_moodgp_")
        Mark("cp_auto");
        E(0x8A, 0x06); E(0x88, 0x03); E(0x46); E(0x43); E(0x49); Rel8(0x75, "cp_auto");

        Mark("norm_role");
        // Normalize role tag right at [esi]: "sl_" -> "tm_", "c_" -> "tm_".
        E(0x8B, 0x06);                   // mov eax, [esi]
        E(0x25, 0xFF, 0xFF, 0xFF, 0x00);
        E(0x3D, 0x73, 0x6C, 0x5F, 0x00); // "sl_\0"
        Rel8(0x75, "chk_c");
        E(0x83, 0xC6, 0x03);             // skip "sl_"
        Rel8(0xEB, "emit_tm");
        Mark("chk_c");
        E(0x66, 0x3D, 0x63, 0x5F);       // "c_"
        Rel8(0x75, "copy_rest");
        E(0x83, 0xC6, 0x02);             // skip "c_"
        Mark("emit_tm");
        E(0xC6, 0x03, 0x74);             // 't'
        E(0xC6, 0x43, 0x01, 0x6D);       // 'm'
        E(0xC6, 0x43, 0x02, 0x5F);       // '_'
        E(0x83, 0xC3, 0x03);

        Mark("copy_rest");
        E(0x8D, 0x94, 0x24, 0x9C, 0x00, 0x00, 0x00); // lea edx, [esp+0x9C] (disp32; hard cap 76 bytes incl. NUL)
        Mark("cp_tail");
        E(0x3B, 0xDA);                   // cmp ebx, edx
        Rel8(0x73, "tail_done");
        E(0x8A, 0x06);
        E(0x84, 0xC0);
        Rel8(0x74, "tail_done");
        E(0x88, 0x03); E(0x46); E(0x43);
        Rel8(0xEB, "cp_tail");
        Mark("tail_done");
        E(0xC6, 0x03, 0x00);

        // Verify SoundManager pointer & vtable[0x2C].
        E(0x8B, 0x8F); U32(SoundManagerGlobalRva);
        E(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00);
        Rel8(0x72, "ret_zero");
        E(0x8B, 0x11);
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);
        Rel8(0x72, "ret_zero");
        E(0x8B, 0x52, 0x2C);
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);
        Rel8(0x72, "ret_zero");

        // Construct std::string(vfName) at [esp+0xA0], call SoundManager->vtbl[0x2C](&str), destroy.
        E(0x8D, 0x44, 0x24, 0x50);
        E(0x50);
        E(0x8D, 0x8C, 0x24, 0xA4, 0x00, 0x00, 0x00);
        E(0xFF, 0x97); U32(StringCtorCStrIatRva);

        E(0x8B, 0x8F); U32(SoundManagerGlobalRva);
        E(0x8B, 0x11);
        E(0x8B, 0x52, 0x2C);
        E(0x8D, 0x84, 0x24, 0xA0, 0x00, 0x00, 0x00);
        E(0x50);
        E(0xFF, 0xD2);

        E(0x8D, 0x8C, 0x24, 0xA0, 0x00, 0x00, 0x00);
        E(0xFF, 0x97); U32(StringDtorIatRva);

        E(0xB0, 0x01);                   // mov al, 1
        Rel8(0xEB, "epilog");

        Mark("ret_zero");
        E(0x32, 0xC0);                   // xor al, al
        Mark("epilog");
        E(0x81, 0xC4, 0xC0, 0x00, 0x00, 0x00);
        E(0x5F); E(0x5E); E(0x5B); E(0x5D);
        E(0xC3);

        PatchFixups(code, labels, fixups, VoStubOffset - VoHelperOffset, "FemVoHelper");
        return code.ToArray();
    }

    // VoiceMessages::playSoldierVO hook at RVA 0x399393 -> .offem+VoStubOffset.
    // On entry: ebp = VoiceMessages*, esi = Soldier*, ebx = speechId,
    //           [esp+0x13C] = listenerTeam, [esp+0x148] = listenerPos*.
    internal static byte[] BuildVoStub(int sectionRva)
    {
        int stubRva = sectionRva + VoStubOffset;
        var code = new List<byte>(256);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Rel32Cond(byte op2, string target) { E(0x0F, op2); fixups.Add((code.Count, target, 4)); U32(0); }
        void Rel8(byte op, string target) { E(op); fixups.Add((code.Count, target, 1)); E(0); }

        E(0x57);                         // push edi (orig - 4)
        E(0x53);                         // push ebx (orig - 8)
        E(0x55);                         // push ebp (orig - 12)
        E(0x83, 0xEC, 0x08);             // sub esp, 8 (orig - 0x14; [esp+0]=flags, [esp+0x150]=team, [esp+0x15C]=pos*)

        E(0xE8, 0x00, 0x00, 0x00, 0x00);
        int afterCall = code.Count;
        E(0x5F);                         // pop edi
        E(0x81, 0xEF); U32(checked((uint)(stubRva + afterCall))); // edi = moduleBase

        E(0x8B, 0xC6);                   // mov eax, esi (Soldier*)
        E(0x8D, 0x97); U32(checked((uint)sectionRva)); // IsFemaleSoldier
        E(0xFF, 0xD2);
        E(0x84, 0xC0);
        Rel32Cond(0x84, "fallback");

        // Bounds-check speechId (ebx) inside [ebp+0x2680] to read flags ([edx+0x1C]).
        E(0x8B, 0x8D, 0x80, 0x26, 0x00, 0x00);
        E(0x8B, 0x95, 0x84, 0x26, 0x00, 0x00);
        E(0x81, 0xF9, 0x00, 0x00, 0x01, 0x00);
        Rel32Cond(0x82, "fallback");
        E(0x3B, 0xD1);
        Rel32Cond(0x82, "fallback");
        E(0x2B, 0xD1);
        E(0xC1, 0xEA, 0x05);
        E(0x3B, 0xDA);
        Rel32Cond(0x83, "fallback");
        E(0x8B, 0xC3);
        E(0xC1, 0xE0, 0x05);
        E(0x8B, 0x4C, 0x01, 0x1C);
        E(0x89, 0x0C, 0x24);             // [esp] = flags

        // Team filter if (flags & 1) == 0.
        E(0xF6, 0xC1, 0x01);
        Rel8(0x75, "team_ok");
        E(0x8B, 0x96, 0x90, 0x01, 0x00, 0x00);
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);
        Rel32Cond(0x82, "fallback");
        E(0x8B, 0x82, 0xB4, 0x00, 0x00, 0x00);
        E(0x8D, 0x8E, 0x90, 0x01, 0x00, 0x00);
        E(0xFF, 0xD0);
        E(0x3B, 0x84, 0x24, 0x50, 0x01, 0x00, 0x00); // [esp + 0x13C + 0x14]
        Rel32Cond(0x85, "skip");

        Mark("team_ok");
        // Distance filter if (flags & 2) == 0.
        E(0xF6, 0x04, 0x24, 0x02);
        Rel8(0x75, "dist_ok");
        E(0x8B, 0x84, 0x24, 0x5C, 0x01, 0x00, 0x00); // [esp + 0x148 + 0x14]
        E(0x3D, 0x00, 0x00, 0x01, 0x00);
        Rel32Cond(0x82, "fallback");
        E(0x8B, 0x16);
        E(0x8B, 0x42, 0x68);
        E(0x8B, 0xCE);
        E(0xFF, 0xD0);
        E(0x3D, 0x00, 0x00, 0x01, 0x00);
        Rel32Cond(0x82, "fallback");
        E(0x8B, 0x8C, 0x24, 0x5C, 0x01, 0x00, 0x00);
        E(0xF3, 0x0F, 0x10, 0x00);
        E(0xF3, 0x0F, 0x5C, 0x01);
        E(0xF3, 0x0F, 0x10, 0x50, 0x08);
        E(0xF3, 0x0F, 0x5C, 0x51, 0x08);
        E(0xF3, 0x0F, 0x10, 0x48, 0x04);
        E(0xF3, 0x0F, 0x5C, 0x49, 0x04);
        E(0x0F, 0x28, 0xD8); E(0xF3, 0x0F, 0x59, 0xD8);
        E(0x0F, 0x28, 0xC2); E(0xF3, 0x0F, 0x59, 0xC2); E(0xF3, 0x0F, 0x58, 0xD8);
        E(0x0F, 0x28, 0xC1); E(0xF3, 0x0F, 0x59, 0xC1); E(0xF3, 0x0F, 0x58, 0xD8);
        E(0xF3, 0x0F, 0x51, 0xC3);
        E(0x0F, 0x2F, 0x85, 0xB4, 0x26, 0x00, 0x00);
        Rel8(0x77, "skip");

        Mark("dist_ok");
        E(0x8B, 0xC5);                   // eax = VoiceMessages*
        E(0x8D, 0x97); U32(checked((uint)(sectionRva + VoHelperOffset)));
        E(0xFF, 0xD2);                   // call BuildVoHelper(eax, ebx, edi)
        E(0x84, 0xC0);
        Rel8(0x74, "fallback");

        E(0x8B, 0x04, 0x24);             // flags
        E(0x89, 0x44, 0x24, 0x0C);       // saved ebx = flags
        E(0x83, 0xC4, 0x08);
        E(0x5D); E(0x5B);
        E(0x8D, 0x87); U32(VoResumePlayedRva);
        E(0x5F);
        E(0xFF, 0xE0);

        Mark("fallback");
        E(0x83, 0xC4, 0x08);
        E(0x5D); E(0x5B);
        E(0x8B, 0x8D, 0x80, 0x26, 0x00, 0x00);
        E(0x8D, 0x87); U32(VoResumeFallbackRva);
        E(0x5F);
        E(0xFF, 0xE0);

        Mark("skip");
        E(0x83, 0xC4, 0x08);
        E(0x5D); E(0x5B);
        E(0x8D, 0x87); U32(VoResumeSkipRva);
        E(0x5F);
        E(0xFF, 0xE0);

        PatchFixups(code, labels, fixups, RadioStubOffset - VoStubOffset, "VoiceMessages_Fem");
        return code.ToArray();
    }

    // VoiceMessages::playRadioMessage call site hook at RVA 0xD8667 -> .offem+RadioStubOffset.
    // On entry: ebp = ecx = VoiceMessages*, edi = speaker Player* (may be null),
    //           [esp+0x00]=team, [esp+0x04]=msgId, [esp+0x08]=voiceType, [esp+0x0C]=speechId.
    internal static byte[] BuildRadioStub(int sectionRva)
    {
        int stubRva = sectionRva + RadioStubOffset;
        var code = new List<byte>(220);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Rel8(byte op, string target) { E(op); fixups.Add((code.Count, target, 1)); E(0); }

        E(0x55); E(0x53); E(0x56); E(0x57); // +0x10 bytes on stack
        E(0xE8, 0x00, 0x00, 0x00, 0x00);
        int afterCall = code.Count;
        E(0x5E);                         // pop esi
        E(0x81, 0xEE); U32(checked((uint)(stubRva + afterCall))); // esi = moduleBase

        // Guard speaker Player* (edi) and fetch Soldier* via vtbl[0x4C].
        E(0x81, 0xFF, 0x00, 0x00, 0x01, 0x00);
        Rel8(0x72, "fallback");
        E(0x8B, 0x17);
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00);
        Rel8(0x72, "fallback");
        E(0x8B, 0x42, 0x4C);
        E(0x3D, 0x00, 0x00, 0x01, 0x00);
        Rel8(0x72, "fallback");
        E(0x8B, 0xCF);
        E(0xFF, 0xD0);                   // eax = Soldier*
        E(0x8D, 0x96); U32(checked((uint)sectionRva)); // IsFemaleSoldier
        E(0xFF, 0xD2);
        E(0x84, 0xC0);
        Rel8(0x74, "fallback");

        // Verify team (1 or 2).
        E(0x8B, 0x44, 0x24, 0x10);
        E(0x48);
        E(0x83, 0xF8, 0x01);
        Rel8(0x77, "fallback");

        // Resolve speechIdx via VoiceMessages::lookupSpeech(ecx=ebp, msgId, voiceType).
        E(0x8B, 0x44, 0x24, 0x18);
        E(0x50);
        E(0x8B, 0x44, 0x24, 0x18);       // [esp+0x14+4]
        E(0x50);
        E(0x8B, 0xCD);
        E(0x8D, 0x96); U32(LookupSpeechRva);
        E(0xFF, 0xD2);                   // ret 8
        E(0x85, 0xC0);
        Rel8(0x7C, "fallback");

        E(0x8B, 0xD8);                   // ebx = speechIdx
        E(0x8B, 0xC5);                   // eax = VoiceMessages*
        E(0x8B, 0xFE);                   // edi = moduleBase
        E(0x8D, 0x96); U32(checked((uint)(sectionRva + VoHelperOffset)));
        E(0xFF, 0xD2);                   // call BuildVoHelper(eax, ebx, edi)
        E(0x84, 0xC0);
        Rel8(0x74, "fallback");

        // Played female radio cue: return eax = speechIdx, clean 0x10 stack args, resume 0xD866C.
        E(0x8D, 0x8E); U32(RadioResumeRva);
        E(0x8B, 0xC3);                   // eax = speechIdx
        E(0x5F); E(0x5E); E(0x5B); E(0x5D);
        E(0x83, 0xC4, 0x10);
        E(0xFF, 0xE1);                   // jmp ecx

        Mark("fallback");
        E(0x8D, 0x86); U32(RadioPlayTargetRva); // eax = playRadioMessage
        E(0x8D, 0x96); U32(RadioResumeRva);     // edx = 0xD866C (hook replaced `call`, so push return addr)
        E(0x8B, 0xCD);                          // ecx = ebp (VoiceMessages*; IsFemaleSoldier clobbers ecx)
        E(0x5F); E(0x5E); E(0x5B); E(0x5D);
        E(0x52);                                // push return addr 0xD866C
        E(0xFF, 0xE0);                          // jmp playRadioMessage (ret 0x10 -> 0xD866C)

        PatchFixups(code, labels, fixups, InjuryStubOffset - RadioStubOffset, "Radio_Fem");
        return code.ToArray();
    }

    // S_Injury (RVA 0x4BDA64) / S_Injury3d (RVA 0x4BDABC) hooks.
    // On entry: ecx = SoundManager*, eax (2D) or edx (3D) = SoundManager::vtbl[0x58],
    //           [esp+strOff] = std::string("S_Injury"/"S_Injury3d"), [esp+0x1B8] = victimRef.
    internal static byte[] BuildInjuryStub(int sectionRva, bool is3d)
    {
        int stubOffset = is3d ? Injury3dStubOffset : InjuryStubOffset;
        int stubRva = sectionRva + stubOffset;
        int strStackOff = is3d ? 0x48 : 0x64;
        int strRva = sectionRva + (is3d ? FemInjury3dStrOffset : FemInjuryStrOffset);
        int resumeRva = is3d ? Injury3dResumeRva + 2 : InjuryResumeRva + 2; // after `call eax/edx`

        var code = new List<byte>(180);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixups = new List<(int pos, string target, int width)>();

        void Mark(string name) => labels[name] = code.Count;
        void E(params byte[] b) => code.AddRange(b);
        void U32(uint v) => code.AddRange(BitConverter.GetBytes(v));
        void Rel8(byte op, string target) { E(op); fixups.Add((code.Count, target, 1)); E(0); }

        E(0x55); E(0x53); E(0x56); E(0x57); // +0x10
        E(0x51);                            // push ecx (SoundManager*, +0x14)
        E(is3d ? (byte)0x52 : (byte)0x50);  // push edx/eax (vtbl[0x58], +0x18)

        E(0xE8, 0x00, 0x00, 0x00, 0x00);
        int afterCall = code.Count;
        E(0x5D);
        E(0x81, 0xED); U32(checked((uint)(stubRva + afterCall))); // ebp = moduleBase

        // Recover victim Soldier* via exact native chain from [esp+0x1B8+0x18].
        E(0x8B, 0x84, 0x24); U32(0x1B8u + 0x18u);
        E(0x3D, 0x00, 0x00, 0x01, 0x00); Rel8(0x72, "done");
        E(0x50);
        E(0x8D, 0x95); U32(VictimResolve1Rva);
        E(0xFF, 0xD2);
        E(0x83, 0xC4, 0x04);
        E(0x3D, 0x00, 0x00, 0x01, 0x00); Rel8(0x72, "done");
        E(0x50);
        E(0x8D, 0x95); U32(VictimResolve2Rva);
        E(0xFF, 0xD2);
        E(0x83, 0xC4, 0x04);
        E(0x3D, 0x00, 0x00, 0x01, 0x00); Rel8(0x72, "done");
        E(0x8B, 0x10);
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00); Rel8(0x72, "done");
        E(0x8B, 0x52, 0x50);
        E(0x81, 0xFA, 0x00, 0x00, 0x01, 0x00); Rel8(0x72, "done");
        E(0x8B, 0xC8);
        E(0xFF, 0xD2);                   // eax = victim Soldier*

        E(0x8D, 0x95); U32(checked((uint)sectionRva)); // IsFemaleSoldier
        E(0xFF, 0xD2);
        E(0x84, 0xC0); Rel8(0x74, "done");

        E(0x8D, 0x85); U32(checked((uint)strRva));
        E(0x50);                         // push femName (+0x1C)
        E(0x8D, 0x8C, 0x24); U32(checked((uint)(strStackOff + 0x1C))); // disp32 (0x64+0x1C=0x80 overflows signed disp8)
        E(0xFF, 0x95); U32(StringAssignCStrIatRva); // ret 4

        Mark("done");
        E(is3d ? (byte)0x5A : (byte)0x58);  // pop edx/eax (vtbl[0x58])
        E(0x59);                            // pop ecx (SoundManager*)
        E(0x8D, 0x5C, 0x24, checked((byte)(strStackOff + 0x10))); // ebx = &str
        E(0x53);                            // push &str
        E(0xFF, is3d ? (byte)0xD2 : (byte)0xD0); // call edx/eax (ret 4, eax = Sound*)
        E(0x8D, 0x95); U32(checked((uint)resumeRva));
        E(0x5F); E(0x5E); E(0x5B); E(0x5D);
        E(0xFF, 0xE2);                      // jmp edx (preserves eax = Sound*)

        int maxLen = is3d ? (FemDeathStrOffset - Injury3dStubOffset) : (Injury3dStubOffset - InjuryStubOffset);
        PatchFixups(code, labels, fixups, maxLen, is3d ? "S_Injury3d_Fem" : "S_Injury_Fem");
        return code.ToArray();
    }

    internal static byte[] BuildFullSection(int sectionRva)
    {
        byte[] section = new byte[Reserve];
        BuildIsFemaleHelper().CopyTo(section, 0);
        BuildDeathStub(sectionRva).CopyTo(section, DeathStubOffset);
        BuildVoHelper(sectionRva).CopyTo(section, VoHelperOffset);
        BuildVoStub(sectionRva).CopyTo(section, VoStubOffset);
        BuildRadioStub(sectionRva).CopyTo(section, RadioStubOffset);
        BuildInjuryStub(sectionRva, false).CopyTo(section, InjuryStubOffset);
        BuildInjuryStub(sectionRva, true).CopyTo(section, Injury3dStubOffset);
        FemDeathName.CopyTo(section, FemDeathStrOffset);
        FemInjuryName.CopyTo(section, FemInjuryStrOffset);
        FemInjury3dName.CopyTo(section, FemInjury3dStrOffset);
        Marker.CopyTo(section, MarkerOffset);
        return section;
    }

    private static byte[] Jump5(int fromRva, int targetRva) =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(targetRva - fromRva - 5)));

    private static byte[] JumpToDeath(int targetRva) => Jump5(DeathHookRva, targetRva);
    private static byte[] JumpToRadio(int targetRva) => Jump5(RadioHookRva, targetRva);
    private static byte[] JumpToInjury(int targetRva) => Jump5(InjuryHookRva, targetRva);
    private static byte[] JumpToInjury3d(int targetRva) => Jump5(Injury3dHookRva, targetRva);

    private static byte[] JumpToVo(int targetRva) =>
        Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(unchecked(targetRva - VoHookRva - 5)), new byte[] { 0x90 });

    internal static int FindSection(byte[] image, out int headerOffset, out int rva)
    {
        var pe = new PeImage(image);
        int nt = checked((int)pe.Read32(0x3C)), opt = nt + 24;
        int count = pe.Read16(nt + 6), table = opt + pe.Read16(nt + 20);
        for (int i = 0; i < count; i++)
        {
            int entry = table + i * 40;
            if (Encoding.ASCII.GetString(image, entry, 8).TrimEnd('\0') == SectionName)
            {
                headerOffset = entry;
                rva = checked((int)pe.Read32(entry + 12));
                return i;
            }
        }
        headerOffset = -1;
        rva = -1;
        return -1;
    }

    internal static bool IsReloadAmmoTypeInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        return image.AsSpan(pe.Offset(ReloadAmmoTypeRva, ReloadAmmoTypeLength), ReloadAmmoTypeLength).SequenceEqual(PatchedReloadAmmoType);
    }

    internal static bool IsReloadLocalVoInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        return image.AsSpan(pe.Offset(ReloadLocalVoRva, ReloadLocalVoLength), ReloadLocalVoLength).SequenceEqual(PatchedReloadLocalVo);
    }

    internal static bool IsHookInstalled(byte[] image)
    {
        var pe = new PeImage(image);
        if (FindSection(image, out int header, out int rva) < 0) return false;
        if (pe.Read32(header + 16) < Reserve) return false;
        byte[] expected = BuildFullSection(rva);
        return image.AsSpan(pe.Offset(DeathHookRva, DeathHookLength), DeathHookLength).SequenceEqual(JumpToDeath(rva + DeathStubOffset))
            && image.AsSpan(pe.Offset(VoHookRva, VoHookLength), VoHookLength).SequenceEqual(JumpToVo(rva + VoStubOffset))
            && image.AsSpan(pe.Offset(RadioHookRva, RadioHookLength), RadioHookLength).SequenceEqual(JumpToRadio(rva + RadioStubOffset))
            && image.AsSpan(pe.Offset(ReloadAmmoTypeRva, ReloadAmmoTypeLength), ReloadAmmoTypeLength).SequenceEqual(PatchedReloadAmmoType)
            && image.AsSpan(pe.Offset(ReloadLocalVoRva, ReloadLocalVoLength), ReloadLocalVoLength).SequenceEqual(PatchedReloadLocalVo)
            && image.AsSpan(pe.Offset(InjuryHookRva, InjuryHookLength), InjuryHookLength).SequenceEqual(JumpToInjury(rva + InjuryStubOffset))
            && image.AsSpan(pe.Offset(Injury3dHookRva, Injury3dHookLength), Injury3dHookLength).SequenceEqual(JumpToInjury3d(rva + Injury3dStubOffset))
            && image.AsSpan(pe.Offset(rva, Reserve), Reserve).SequenceEqual(expected);
    }

    internal static byte[] PatchMainDll(byte[] before, bool install = true)
    {
        var pe = new PeImage(before);
        if (pe.RelocationIntersects(DeathHookRva, DeathHookRva + DeathHookLength))
            throw new InvalidDataException("female death sound hook intersects relocation table");
        if (pe.RelocationIntersects(VoHookRva, VoHookRva + VoHookLength))
            throw new InvalidDataException("female voice message hook intersects relocation table");
        if (pe.RelocationIntersects(RadioHookRva, RadioHookRva + RadioHookLength))
            throw new InvalidDataException("female radio message hook intersects relocation table");
        if (pe.RelocationIntersects(ReloadAmmoTypeRva, ReloadAmmoTypeRva + ReloadAmmoTypeLength))
            throw new InvalidDataException("reload ammoType voice patch intersects relocation table");
        if (pe.RelocationIntersects(ReloadLocalVoRva, ReloadLocalVoRva + ReloadLocalVoLength))
            throw new InvalidDataException("reload local voice patch intersects relocation table");
        if (pe.RelocationIntersects(InjuryHookRva, InjuryHookRva + InjuryHookLength))
            throw new InvalidDataException("female injury hook intersects relocation table");
        if (pe.RelocationIntersects(Injury3dHookRva, Injury3dHookRva + Injury3dHookLength))
            throw new InvalidDataException("female injury3d hook intersects relocation table");

        int existingIndex = FindSection(before, out int existingHeader, out int existingRva);
        byte[] deathNow = before.AsSpan(pe.Offset(DeathHookRva, DeathHookLength), DeathHookLength).ToArray();
        byte[] voNow = before.AsSpan(pe.Offset(VoHookRva, VoHookLength), VoHookLength).ToArray();
        byte[] radioNow = before.AsSpan(pe.Offset(RadioHookRva, RadioHookLength), RadioHookLength).ToArray();
        byte[] reloadAmmoNow = before.AsSpan(pe.Offset(ReloadAmmoTypeRva, ReloadAmmoTypeLength), ReloadAmmoTypeLength).ToArray();
        byte[] reloadNow = before.AsSpan(pe.Offset(ReloadLocalVoRva, ReloadLocalVoLength), ReloadLocalVoLength).ToArray();
        byte[] injNow = before.AsSpan(pe.Offset(InjuryHookRva, InjuryHookLength), InjuryHookLength).ToArray();
        byte[] inj3dNow = before.AsSpan(pe.Offset(Injury3dHookRva, Injury3dHookLength), Injury3dHookLength).ToArray();

        if (!install)
        {
            if (existingIndex < 0 && deathNow.SequenceEqual(OriginalDeathHook) && voNow.SequenceEqual(OriginalVoHook)
                && radioNow.SequenceEqual(OriginalRadioHook) && reloadAmmoNow.SequenceEqual(OriginalReloadAmmoType)
                && reloadNow.SequenceEqual(OriginalReloadLocalVo)
                && injNow.SequenceEqual(OriginalInjuryHook) && inj3dNow.SequenceEqual(OriginalInjury3dHook))
                return (byte[])before.Clone();
            if (existingIndex < 0)
                throw new InvalidDataException("unknown female voice hook state; refusing restore");
            bool deathOk = deathNow.SequenceEqual(OriginalDeathHook)
                || deathNow.SequenceEqual(JumpToDeath(existingRva))
                || deathNow.SequenceEqual(JumpToDeath(existingRva + DeathStubOffset));
            bool voOk = voNow.SequenceEqual(OriginalVoHook)
                || voNow.SequenceEqual(JumpToVo(existingRva + V2VoStubOffset))
                || voNow.SequenceEqual(JumpToVo(existingRva + VoStubOffset));
            bool radioOk = radioNow.SequenceEqual(OriginalRadioHook) || radioNow.SequenceEqual(JumpToRadio(existingRva + RadioStubOffset));
            bool reloadAmmoOk = reloadAmmoNow.SequenceEqual(OriginalReloadAmmoType) || reloadAmmoNow.SequenceEqual(PatchedReloadAmmoType);
            bool reloadOk = reloadNow.SequenceEqual(OriginalReloadLocalVo) || reloadNow.SequenceEqual(PatchedReloadLocalVo);
            bool injOk = injNow.SequenceEqual(OriginalInjuryHook) || injNow.SequenceEqual(JumpToInjury(existingRva + InjuryStubOffset));
            bool inj3dOk = inj3dNow.SequenceEqual(OriginalInjury3dHook) || inj3dNow.SequenceEqual(JumpToInjury3d(existingRva + Injury3dStubOffset));
            if (!deathOk || !voOk || !radioOk || !reloadAmmoOk || !reloadOk || !injOk || !inj3dOk)
                throw new InvalidDataException("unknown female voice hook state; refusing restore");
            byte[] restored = (byte[])before.Clone();
            OriginalDeathHook.CopyTo(restored, pe.Offset(DeathHookRva, DeathHookLength));
            OriginalVoHook.CopyTo(restored, pe.Offset(VoHookRva, VoHookLength));
            OriginalRadioHook.CopyTo(restored, pe.Offset(RadioHookRva, RadioHookLength));
            OriginalReloadAmmoType.CopyTo(restored, pe.Offset(ReloadAmmoTypeRva, ReloadAmmoTypeLength));
            OriginalReloadLocalVo.CopyTo(restored, pe.Offset(ReloadLocalVoRva, ReloadLocalVoLength));
            OriginalInjuryHook.CopyTo(restored, pe.Offset(InjuryHookRva, InjuryHookLength));
            OriginalInjury3dHook.CopyTo(restored, pe.Offset(Injury3dHookRva, Injury3dHookLength));
            BinaryPrimitives.WriteUInt32LittleEndian(restored.AsSpan(pe.ChecksumOffset), pe.Checksum(restored));
            return restored;
        }

        bool deathAccept = deathNow.SequenceEqual(OriginalDeathHook)
            || (existingIndex >= 0 && (deathNow.SequenceEqual(JumpToDeath(existingRva)) || deathNow.SequenceEqual(JumpToDeath(existingRva + DeathStubOffset))));
        bool voAccept = voNow.SequenceEqual(OriginalVoHook)
            || (existingIndex >= 0 && (voNow.SequenceEqual(JumpToVo(existingRva + V2VoStubOffset)) || voNow.SequenceEqual(JumpToVo(existingRva + VoStubOffset))));
        bool radioAccept = radioNow.SequenceEqual(OriginalRadioHook)
            || (existingIndex >= 0 && radioNow.SequenceEqual(JumpToRadio(existingRva + RadioStubOffset)));
        bool reloadAmmoAccept = reloadAmmoNow.SequenceEqual(OriginalReloadAmmoType) || reloadAmmoNow.SequenceEqual(PatchedReloadAmmoType);
        bool reloadAccept = reloadNow.SequenceEqual(OriginalReloadLocalVo) || reloadNow.SequenceEqual(PatchedReloadLocalVo);
        bool injAccept = injNow.SequenceEqual(OriginalInjuryHook)
            || (existingIndex >= 0 && injNow.SequenceEqual(JumpToInjury(existingRva + InjuryStubOffset)));
        bool inj3dAccept = inj3dNow.SequenceEqual(OriginalInjury3dHook)
            || (existingIndex >= 0 && inj3dNow.SequenceEqual(JumpToInjury3d(existingRva + Injury3dStubOffset)));
        if (!deathAccept) throw new InvalidDataException("unexpected bytes at S_Death dispatch hook 0x4D5FD2");
        if (!voAccept) throw new InvalidDataException("unexpected bytes at VoiceMessages hook 0x399393");
        if (!radioAccept) throw new InvalidDataException("unexpected bytes at playRadioMessage hook 0xD8667");
        if (!reloadAmmoAccept) throw new InvalidDataException("unexpected bytes at reload ammoType VO patch 0x1F9DFB");
        if (!reloadAccept) throw new InvalidDataException("unexpected bytes at reload local VO patch 0x1F9E57");
        if (!injAccept) throw new InvalidDataException("unexpected bytes at S_Injury hook 0x4BDA64");
        if (!inj3dAccept) throw new InvalidDataException("unexpected bytes at S_Injury3d hook 0x4BDABC");

        void WriteHooks(byte[] img, int secRva)
        {
            JumpToDeath(secRva + DeathStubOffset).CopyTo(img, pe.Offset(DeathHookRva, DeathHookLength));
            JumpToVo(secRva + VoStubOffset).CopyTo(img, pe.Offset(VoHookRva, VoHookLength));
            JumpToRadio(secRva + RadioStubOffset).CopyTo(img, pe.Offset(RadioHookRva, RadioHookLength));
            PatchedReloadAmmoType.CopyTo(img, pe.Offset(ReloadAmmoTypeRva, ReloadAmmoTypeLength));
            PatchedReloadLocalVo.CopyTo(img, pe.Offset(ReloadLocalVoRva, ReloadLocalVoLength));
            JumpToInjury(secRva + InjuryStubOffset).CopyTo(img, pe.Offset(InjuryHookRva, InjuryHookLength));
            JumpToInjury3d(secRva + Injury3dStubOffset).CopyTo(img, pe.Offset(Injury3dHookRva, Injury3dHookLength));
        }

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
                if (deathNow.SequenceEqual(JumpToDeath(existingRva + DeathStubOffset))
                    && voNow.SequenceEqual(JumpToVo(existingRva + VoStubOffset))
                    && radioNow.SequenceEqual(JumpToRadio(existingRva + RadioStubOffset))
                    && reloadAmmoNow.SequenceEqual(PatchedReloadAmmoType)
                    && reloadNow.SequenceEqual(PatchedReloadLocalVo)
                    && injNow.SequenceEqual(JumpToInjury(existingRva + InjuryStubOffset))
                    && inj3dNow.SequenceEqual(JumpToInjury3d(existingRva + Injury3dStubOffset))
                    && before.AsSpan(pe.Offset(existingRva, Reserve), Reserve).SequenceEqual(expected))
                    return (byte[])before.Clone();
                byte[] updated = (byte[])before.Clone();
                WriteHooks(updated, existingRva);
                expected.CopyTo(updated, pe.Offset(existingRva, Reserve));
                BinaryPrimitives.WriteUInt32LittleEndian(updated.AsSpan(pe.ChecksumOffset), pe.Checksum(updated));
                return updated;
            }

            // Upgrade trailing V1 (0x200) or V2 (0x600) .offem -> V3 (0xC00) in place without moving its RVA.
            if ((oldRs != V1Reserve && oldRs != V2Reserve) || existingIndex != count - 1 || oldRaw + oldRs != before.Length || oldVs > Reserve)
                throw new InvalidDataException($"unsupported existing .offem layout for V3 upgrade (oldRs=0x{oldRs:x})");
            int grow = Reserve - oldRs;
            byte[] upgraded = new byte[checked(before.Length + grow)];
            before.CopyTo(upgraded, 0);
            expected.CopyTo(upgraded, oldRaw);
            void Wu(int at, int value) => BinaryPrimitives.WriteUInt32LittleEndian(upgraded.AsSpan(at, 4), unchecked((uint)value));
            Wu(existingHeader + 8, Reserve);
            Wu(existingHeader + 16, Reserve);
            Wu(opt + 4, checked((int)pe.Read32(opt + 4) + grow));
            Wu(opt + 56, Align(existingRva + Reserve, sectionAlignment));
            WriteHooks(upgraded, existingRva);
            Wu(pe.ChecksumOffset, unchecked((int)pe.Checksum(upgraded)));
            return upgraded;
        }

        int header = table + count * 40;
        if (header + 40 > pe.Read32(opt + 60) || before.Skip(header).Take(40).Any(b => b != 0))
            throw new InvalidDataException("no free PE section header in BFO.MainDLL.dll for .offem");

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
        WriteHooks(after, newRva);
        W32(pe.ChecksumOffset, unchecked((int)pe.Checksum(after)));
        return after;
    }

    // Pure C# duration-preserving WSOLA pitch shift + subtle vocal-brightness shelf.
    internal static byte[] PitchShiftWavToFemale(byte[] wav, double semitones = 4.8)
    {
        if (wav.Length < 44 || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
            throw new InvalidDataException("unsupported WAV header");

        int pos = 12, sampleRate = 0, channels = 0, bitsPerSample = 0, dataOff = -1, dataLen = 0;
        while (pos + 8 <= wav.Length)
        {
            string id = Encoding.ASCII.GetString(wav, pos, 4);
            int size = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 4, 4));
            if (size < 0 || pos + 8 + size > wav.Length) break;
            if (id == "fmt " && size >= 16)
            {
                ushort fmt = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(pos + 8, 2));
                if (fmt != 1) throw new InvalidDataException($"only PCM WAV supported (fmt={fmt})");
                channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(pos + 10, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(pos + 12, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(pos + 22, 2));
            }
            else if (id == "data")
            {
                dataOff = pos + 8;
                dataLen = size;
                break;
            }
            pos += 8 + size + (size & 1);
        }
        if (channels != 1 || bitsPerSample != 16 || sampleRate < 8000 || dataOff < 0 || dataLen < 2)
            throw new InvalidDataException($"unexpected WAV format: ch={channels} bps={bitsPerSample} sr={sampleRate}");

        int n = dataLen / 2;
        double[] src = new double[n];
        for (int i = 0; i < n; i++)
            src[i] = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(dataOff + i * 2, 2)) / 32768.0;

        double pitch = Math.Pow(2.0, semitones / 12.0);
        int stretchedLen = Math.Max(n, (int)Math.Round(n * pitch));
        double[] stretched = WsolaStretch(src, stretchedLen, sampleRate);

        double[] dst = new double[n];
        for (int i = 0; i < n; i++)
        {
            double sPos = i * pitch;
            int idx = (int)sPos;
            double frac = sPos - idx;
            double s0 = idx < stretched.Length ? stretched[idx] : 0.0;
            double s1 = idx + 1 < stretched.Length ? stretched[idx + 1] : s0;
            dst[i] = s0 + (s1 - s0) * frac;
        }

        double alpha = Math.Exp(-2.0 * Math.PI * 160.0 / sampleRate);
        double lp = 0.0, peak = 0.0;
        for (int i = 0; i < n; i++)
        {
            lp = alpha * lp + (1.0 - alpha) * dst[i];
            double hp = dst[i] - lp;
            dst[i] = hp * 0.85 + dst[i] * 0.15;
            double a = Math.Abs(dst[i]);
            if (a > peak) peak = a;
        }
        double gain = peak > 0.001 ? Math.Min(1.8, 0.90 / peak) : 1.0;

        return EncodePcm16MonoWav(dst, sampleRate, gain);
    }

    private static byte[] EncodePcm16MonoWav(double[] samples, int sampleRate, double gain)
    {
        int n = samples.Length;
        byte[] outWav = new byte[44 + n * 2];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(outWav, 0);
        BinaryPrimitives.WriteInt32LittleEndian(outWav.AsSpan(4, 4), 36 + n * 2);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(outWav, 8);
        BinaryPrimitives.WriteInt32LittleEndian(outWav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(outWav.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(outWav.AsSpan(22, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(outWav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(outWav.AsSpan(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(outWav.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(outWav.AsSpan(34, 2), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(outWav, 36);
        BinaryPrimitives.WriteInt32LittleEndian(outWav.AsSpan(40, 4), n * 2);
        for (int i = 0; i < n; i++)
        {
            double v = ClampDouble(samples[i] * gain, -1.0, 1.0);
            BinaryPrimitives.WriteInt16LittleEndian(outWav.AsSpan(44 + i * 2, 2), (short)Math.Round(v * 32767.0));
        }
        return outWav;
    }

    private static double[] WsolaStretch(double[] src, int outLen, int sampleRate)
    {
        int n = src.Length;
        int win = Math.Max(256, Math.Min(n, (int)(sampleRate * 0.032) & ~1));
        int hopOut = Math.Max(64, win / 2);
        int tol = Math.Max(32, hopOut / 2);
        double[] hann = new double[win];
        for (int i = 0; i < win; i++) hann[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (win - 1)));

        double[] acc = new double[outLen + win];
        double[] norm = new double[outLen + win];
        double tempo = (double)n / outLen;
        int srcPos = 0;

        for (int outPos = 0; outPos < outLen; outPos += hopOut)
        {
            int ideal = (int)Math.Round(outPos * tempo);
            int bestPos = ClampInt(ideal, 0, Math.Max(0, n - win));
            if (outPos > 0 && srcPos + hopOut + win <= n)
            {
                int refStart = srcPos + hopOut;
                int searchStart = Math.Max(0, ideal - tol);
                int searchEnd = Math.Min(Math.Max(0, n - win), ideal + tol);
                double bestCorr = double.NegativeInfinity;
                for (int cand = searchStart; cand <= searchEnd; cand += 2)
                {
                    double corr = 0.0;
                    for (int k = 0; k < hopOut; k += 2)
                        corr += src[refStart + k] * src[cand + k];
                    if (corr > bestCorr) { bestCorr = corr; bestPos = cand; }
                }
            }
            for (int k = 0; k < win && outPos + k < acc.Length && bestPos + k < n; k++)
            {
                double w = hann[k];
                acc[outPos + k] += src[bestPos + k] * w;
                norm[outPos + k] += w;
            }
            srcPos = bestPos;
        }
        double[] output = new double[outLen];
        for (int i = 0; i < outLen; i++)
            output[i] = norm[i] > 1e-6 ? acc[i] / norm[i] : 0.0;
        return output;
    }

    // Synthesizes a 22050 Hz 16-bit mono PCM WAV via Windows SAPI female voice,
    // trims leading/trailing silence, and applies gentle military radio bandpass
    // filtering (300 Hz HP / 3200 Hz LP + light soft-clip) when radioFilter=true.
    private static byte[] SynthesizeFemaleRadioWav(SpeechSynthesizer synth, VoCue cue)
    {
        const int sampleRate = 22050;
        synth.Rate = cue.Rate;
        synth.Volume = 100;
        using var ms = new MemoryStream();
        synth.SetOutputToWaveStream(ms);
        synth.Speak(cue.Phrase);
        byte[] raw = ms.ToArray();
        if (raw.Length < 44)
            throw new InvalidDataException($"SAPI produced empty WAV for {cue.Stem}");
        int dataOff = 44, dataLen = raw.Length - 44;
        // Locate data chunk properly in case of extra metadata chunks.
        int p = 12;
        while (p + 8 <= raw.Length)
        {
            string id = Encoding.ASCII.GetString(raw, p, 4);
            int sz = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p + 4, 4));
            if (sz < 0 || p + 8 + sz > raw.Length) break;
            if (id == "data") { dataOff = p + 8; dataLen = sz; break; }
            p += 8 + sz + (sz & 1);
        }

        int n = dataLen / 2;
        double[] s = new double[n];
        for (int i = 0; i < n; i++)
            s[i] = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(dataOff + i * 2, 2)) / 32768.0;

        // Trim silence beyond 0.008 amplitude (keep ~25ms pad on each side).
        int pad = sampleRate / 40;
        int first = 0; while (first < n && Math.Abs(s[first]) < 0.008) first++;
        int last = n - 1; while (last > first && Math.Abs(s[last]) < 0.008) last--;
        first = Math.Max(0, first - pad);
        last = Math.Min(n - 1, last + pad);
        int trimmedLen = Math.Max(1, last - first + 1);
        double[] dst = new double[trimmedLen];
        Array.Copy(s, first, dst, 0, trimmedLen);

        if (cue.RadioFilter)
        {
            double aHp = Math.Exp(-2.0 * Math.PI * 300.0 / sampleRate);
            double aLp = Math.Exp(-2.0 * Math.PI * 3200.0 / sampleRate);
            double hpLp = 0.0, lp = 0.0;
            for (int i = 0; i < dst.Length; i++)
            {
                hpLp = aHp * hpLp + (1.0 - aHp) * dst[i];
                double hp = dst[i] - hpLp;
                lp = aLp * lp + (1.0 - aLp) * hp;
                dst[i] = Math.Tanh(lp * 1.45);
            }
        }

        double peak = 0.0;
        for (int i = 0; i < dst.Length; i++) { double a = Math.Abs(dst[i]); if (a > peak) peak = a; }
        double gain = peak > 0.001 ? Math.Min(2.4, 0.90 / peak) : 1.0;
        return EncodePcm16MonoWav(dst, sampleRate, gain);
    }

    internal static string AppendGamesoundsEntries(string gamesounds)
    {
        if (gamesounds.Contains(GamesoundsMarkerV3, StringComparison.Ordinal)) return gamesounds;
        var sb = new StringBuilder(gamesounds);
        if (!gamesounds.Contains(GamesoundsMarkerV1, StringComparison.Ordinal))
        {
            var dieFiles = string.Join(",", Enumerable.Range(1, 15).Select(i => $"common/sound/die_fem/die_{i:D2}.wav"));
            var ouchFiles = string.Join(",", Enumerable.Range(1, 5).Select(i => $"common/sound/die_fem/ouch_{i:D2}.wav"));
            var coughFiles = string.Join(",", Enumerable.Range(1, 4).Select(i => $"common/sound/die_fem/cough_{i:D2}.wav"));
            if (!gamesounds.EndsWith("\n")) sb.Append("\r\n");
            sb.Append("\r\n").Append(GamesoundsMarkerV1).Append("\r\n");
            sb.Append("Sound.addSound S_Death_Fem\r\n");
            sb.Append($"ObjectTemplate.soundFilename \"{dieFiles}\"\r\n");
            sb.Append("ObjectTemplate.loopCount 1\r\nObjectTemplate.stopType 1\r\nObjectTemplate.is3dSound 0\r\nObjectTemplate.volume 1\r\n\r\n");
            sb.Append("Sound.addSound S_Injury_Fem\r\n");
            sb.Append($"ObjectTemplate.soundFilename \"{ouchFiles}\"\r\n");
            sb.Append("ObjectTemplate.loopCount 1\r\nObjectTemplate.stopType 1\r\nObjectTemplate.is3dSound 0\r\nObjectTemplate.volume 1\r\nObjectTemplate.reverbLevel 1\r\n\r\n");
            sb.Append("Sound.addSound S_Injury3d_Fem\r\n");
            sb.Append("ObjectTemplate.soundFilename common/sound/die_fem/ouch_03.wav\r\n");
            sb.Append("ObjectTemplate.stopType 1\r\nObjectTemplate.loopCount 1\r\nObjectTemplate.is3dSound 1\r\nObjectTemplate.volume 1\r\nObjectTemplate.pan 0.5\r\nObjectTemplate.reverbLevel 1\r\nObjectTemplate.minDistance 90.0\r\nObjectTemplate.halfVolumeDistance 100\r\nObjectTemplate.soundRadius 1\r\n\r\n");
            sb.Append("Sound.addSound S_Revive_Fem\r\n");
            sb.Append($"ObjectTemplate.soundFilename \"{coughFiles}\"\r\n");
            sb.Append("ObjectTemplate.loopCount 1\r\nObjectTemplate.stopType 1\r\nObjectTemplate.is3dSound 1\r\nObjectTemplate.volume 1\r\n");
        }
        if (!gamesounds.Contains(GamesoundsMarkerV2, StringComparison.Ordinal))
        {
            sb.Append("\r\n").Append(GamesoundsMarkerV2).Append("\r\n");
            foreach (var cue in RadioCues.Take(88))
            {
                sb.Append($"Sound.addSound VF_{cue.Stem}\r\n");
                sb.Append($"ObjectTemplate.soundFilename common/sound/vo_fem/{cue.Stem}.wav\r\n");
                sb.Append("ObjectTemplate.loopCount 1\r\nObjectTemplate.stopType 1\r\nObjectTemplate.is3dSound 0\r\nObjectTemplate.volume 1\r\n\r\n");
            }
        }
        sb.Append("\r\n").Append(GamesoundsMarkerV3).Append("\r\n");
        foreach (var cue in RadioCues.Skip(88))
        {
            sb.Append($"Sound.addSound VF_{cue.Stem}\r\n");
            sb.Append($"ObjectTemplate.soundFilename common/sound/vo_fem/{cue.Stem}.wav\r\n");
            sb.Append("ObjectTemplate.loopCount 1\r\nObjectTemplate.stopType 1\r\nObjectTemplate.is3dSound 0\r\nObjectTemplate.volume 1\r\n\r\n");
        }
        foreach (var (aliasStem, targetStem) in SoundAliases)
        {
            sb.Append($"Sound.addSound VF_{aliasStem}\r\n");
            sb.Append($"ObjectTemplate.soundFilename common/sound/vo_fem/{targetStem}.wav\r\n");
            sb.Append("ObjectTemplate.loopCount 1\r\nObjectTemplate.stopType 1\r\nObjectTemplate.is3dSound 0\r\nObjectTemplate.volume 1\r\n\r\n");
        }
        return sb.ToString();
    }

    internal static bool IsAssetsInstalled(byte[] commonVfs)
    {
        var (_, _, entries) = EafsArchive.ReadDirectory(commonVfs);
        var set = new HashSet<string>(entries.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var spec in BuildSpecs())
            if (!set.Contains(spec.DestEntry)) return false;
        foreach (var cue in RadioCues)
            if (!set.Contains($"sound/vo_fem/{cue.Stem}.wav")) return false;
        var gs = entries.FirstOrDefault(e => e.Name == "sound/gamesounds.con");
        if (string.IsNullOrEmpty(gs.Name)) return false;
        return Encoding.ASCII.GetString(EafsArchive.Extract(commonVfs, gs)).Contains(GamesoundsMarkerV3, StringComparison.Ordinal);
    }

    internal static byte[] PatchCommonVfs(byte[] commonBefore, byte[] soldiersVfs)
    {
        if (IsAssetsInstalled(commonBefore)) return (byte[])commonBefore.Clone();
        var (_, _, comEntries) = EafsArchive.ReadDirectory(commonBefore);
        var (_, _, solEntries) = EafsArchive.ReadDirectory(soldiersVfs);
        var comMap = comEntries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var solMap = solEntries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

        var additions = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in BuildSpecs())
        {
            if (comMap.ContainsKey(spec.DestEntry)) continue;
            byte[] srcWav;
            if (spec.SourceArchive == "common.vfs")
            {
                if (!comMap.TryGetValue(spec.SourceEntry, out var e))
                    throw new InvalidDataException($"missing source wav in common.vfs: {spec.SourceEntry}");
                srcWav = EafsArchive.Extract(commonBefore, e);
            }
            else
            {
                if (!solMap.TryGetValue(spec.SourceEntry, out var e))
                    throw new InvalidDataException($"missing source wav in soldiers.vfs: {spec.SourceEntry}");
                srcWav = EafsArchive.Extract(soldiersVfs, e);
            }
            additions[spec.DestEntry] = PitchShiftWavToFemale(srcWav, 4.8);
        }

        // Synthesize missing radio VO WAVs using installed Windows SAPI female English voice.
        var missingCues = RadioCues.Where(c => !comMap.ContainsKey($"sound/vo_fem/{c.Stem}.wav")).ToArray();
        if (missingCues.Length > 0)
        {
            using var synth = new SpeechSynthesizer();
            var voices = synth.GetInstalledVoices().Where(v => v.Enabled).ToArray();
            var femVoice = voices.FirstOrDefault(v => v.VoiceInfo.Gender == VoiceGender.Female && v.VoiceInfo.Culture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                ?? voices.FirstOrDefault(v => v.VoiceInfo.Gender == VoiceGender.Female);
            if (femVoice == null)
                throw new InvalidDataException("系统未安装可用的英文女声 SAPI 语音包，无法生成女角无线电语音。");
            synth.SelectVoice(femVoice.VoiceInfo.Name);
            foreach (var cue in missingCues)
                additions[$"sound/vo_fem/{cue.Stem}.wav"] = SynthesizeFemaleRadioWav(synth, cue);
        }

        if (!comMap.TryGetValue("sound/gamesounds.con", out var gsEntry))
            throw new InvalidDataException("missing sound/gamesounds.con in common.vfs");
        string gsText = Encoding.ASCII.GetString(EafsArchive.Extract(commonBefore, gsEntry));
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["sound/gamesounds.con"] = Encoding.ASCII.GetBytes(AppendGamesoundsEntries(gsText)),
        };
        return EafsArchive.RebuildWithReplacements(commonBefore, replacements, additions);
    }

    internal static object Describe(byte[] mainDll, byte[] commonVfs) => new
    {
        version = 3,
        death_hook_rva = $"0x{DeathHookRva:x}",
        injury_hook_rva = $"0x{InjuryHookRva:x}",
        injury3d_hook_rva = $"0x{Injury3dHookRva:x}",
        vo_hook_rva = $"0x{VoHookRva:x}",
        radio_hook_rva = $"0x{RadioHookRva:x}",
        reload_ammo_type_rva = $"0x{ReloadAmmoTypeRva:x}",
        reload_ammo_type_installed = IsReloadAmmoTypeInstalled(mainDll),
        reload_local_vo_rva = $"0x{ReloadLocalVoRva:x}",
        reload_local_vo_installed = IsReloadLocalVoInstalled(mainDll),
        hook_installed = IsHookInstalled(mainDll),
        assets_installed = IsAssetsInstalled(commonVfs),
        die_wav_count = 24,
        radio_vo_wav_count = RadioCues.Length,
        radio_vo_alias_count = SoundAliases.Length,
        scope = "S_Death + S_Injury + S_Injury3d + VoiceMessages::playSoldierVO + playRadioMessage hooked; Weapon::reload ammoType 0|1 (0x1F9DFB) + playLocal=1 (0x1F9E57); _sl_/_c_ normalized to _tm_ covering all 220 player_*/auto_moodgp_* cues",
    };

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新女角语音补丁。"); } }
        string mainPath = Path.GetFullPath(Path.Combine(root, "runtime", "BFO.MainDLL.dll"));
        string commonPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "common.vfs"));
        string soldiersPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "objects", "soldiers.vfs"));
        foreach (string p in new[] { mainPath, commonPath, soldiersPath })
            for (FileSystemInfo? item = new FileInfo(p); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("运行库/资源必须位于单机版私有目录：" + p);

        byte[] mainBefore = File.ReadAllBytes(mainPath), mainAfter = PatchMainDll(mainBefore, install);
        byte[] commonBefore = File.ReadAllBytes(commonPath);
        byte[] commonAfter = install ? PatchCommonVfs(commonBefore, File.ReadAllBytes(soldiersPath)) : commonBefore;

        bool mainChanged = !mainBefore.SequenceEqual(mainAfter);
        bool commonChanged = !commonBefore.SequenceEqual(commonAfter);
        string? mainBackup = null, commonBackup = null;
        if (commonChanged)
        {
            commonBackup = Path.Combine(root, "evidence", "launcher-feature-backups", "common.vfs." + Atomic.Hash(commonBefore) + ".bak");
            if (!File.Exists(commonBackup)) Atomic.Write(commonBackup, commonBefore);
            else if (!File.ReadAllBytes(commonBackup).SequenceEqual(commonBefore)) throw new IOException("common.vfs 备份校验失败。");
            Atomic.Write(commonPath, commonAfter);
        }
        if (mainChanged)
        {
            mainBackup = Path.Combine(root, "evidence", "launcher-feature-backups", "BFO.MainDLL.dll." + Atomic.Hash(mainBefore) + ".bak");
            if (!File.Exists(mainBackup)) Atomic.Write(mainBackup, mainBefore);
            else if (!File.ReadAllBytes(mainBackup).SequenceEqual(mainBefore)) throw new IOException("BFO.MainDLL.dll 备份校验失败。");
            Atomic.Write(mainPath, mainAfter);
        }
        return new
        {
            success = true,
            main_changed = mainChanged,
            common_changed = commonChanged,
            main_backup = mainBackup,
            common_backup = commonBackup,
            status = Describe(mainAfter, commonAfter),
        };
    }
}
