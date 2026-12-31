using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed class Equipment
{
    public uint id { get; set; }
    public string name { get; set; } = "";
    public byte army { get; set; }
    public uint @class { get; set; }
    public List<uint> slots { get; set; } = [];
    public byte flag { get; set; }
}
internal sealed class OwnedItem
{
    public uint serial { get; set; }
    public uint code { get; set; }
    public uint count { get; set; } = 1;
    public uint[] enchant { get; set; } = [];
    public byte grade { get; set; }
}
internal sealed class Loadout
{
    public List<Equipment> kits { get; set; } = [];
    public List<Equipment> dresses { get; set; } = [];
    public string passive { get; set; } = Platform.ToHex(Inventory.BlankPassive()).ToLowerInvariant();
    public List<OwnedItem> items { get; set; } = [];
}
internal sealed record ItemRow(Dictionary<string, string> Fields, uint Code, byte Type, ushort Category1, ushort Category2, uint ClassFlag)
{
    public string this[string key] => Fields[key];
    public uint Number(string key) => uint.Parse(Fields[key]);
}
internal sealed record Profile(uint Id, string Account, string Nickname)
{
    public uint GameMoney { get; set; }
    public uint Cash { get; set; }
    public uint Tokens { get; set; }
    public Loadout State { get; set; } = new();
    public bool NeedsNickname { get; set; }
    public ushort Attendance { get; set; }
    public ushort Condition { get; set; } = 12000;
    public bool AutoRecover { get; set; }
    public byte Level { get; set; } = 1;
    public uint Experience { get; set; }
    public uint Title1 { get; set; }
    public uint Title2 { get; set; }
}

internal sealed partial class Inventory
{
    public const ulong StartDate = 20000101000000, EndDate = 20371231235959;
    private readonly string root;
    public string DbPath { get; }
    private Dictionary<uint, ItemRow>? catalogue;
    private Dictionary<uint, uint[]>? packages;
    private Dictionary<uint, (uint ExpPercent, uint PayrollPercent)>? boosters;
    internal Dictionary<uint, (uint ExpPercent, uint PayrollPercent)> Boosters
    {
        get
        {
            if (boosters != null) return boosters;
            var result = new Dictionary<uint, (uint ExpPercent, uint PayrollPercent)>();
            foreach (var row in TableAt(0x0609B5, "server_item_booster"))
            {
                uint code = uint.Parse(row["item_code"], System.Globalization.CultureInfo.InvariantCulture);
                uint exp = uint.TryParse(row.GetValueOrDefault("exp", ""), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out uint e) ? e : 0;
                uint payroll = uint.TryParse(row.GetValueOrDefault("payroll", ""), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out uint p) ? p : 0;
                if (exp > 500 || payroll > 500) throw new InvalidDataException("unexpected booster multiplier: " + code);
                result[code] = (exp, payroll);
            }
            return boosters = result;
        }
    }
    internal (uint ExpPercent, uint PayrollPercent) ActiveBooster(Database db, uint profile)
    {
        // Passive slot 5 (0-based, Category2 == 205 = PV6) holds the equipped
        // booster serial. Read-only so economy/EXP checkpoints never mutate loadouts.
        if (db.Query("SELECT 1 FROM sqlite_master WHERE type='table' AND name='local_loadouts'").Count == 0) return (0, 0);
        var rows = db.Query("SELECT state FROM local_loadouts WHERE profile_id=?", profile);
        if (rows.Count == 0) return (0, 0);
        var state = JsonSerializer.Deserialize<Loadout>(rows[0][0]);
        if (state == null || string.IsNullOrEmpty(state.passive)) return (0, 0);
        var r = new Reader(Platform.FromHex(state.passive));
        r.UInt(); r.Byte();
        uint count = r.UInt();
        if (count < 6 || count > 16) return (0, 0);
        uint serial = 0;
        for (int i = 0; i < count; i++) { uint s = r.UInt(); if (i == 5) serial = s; }
        if (serial == 0) return (0, 0);
        if (db.Query("SELECT 1 FROM sqlite_master WHERE type='table' AND name='local_inventory'").Count == 0) return (0, 0);
        var invRow = db.Query("SELECT item_code FROM local_inventory WHERE profile_id=? AND serial=?", profile, serial);
        if (invRow.Count == 0) return (0, 0);
        if (db.Query("SELECT 1 FROM sqlite_master WHERE type='table' AND name='local_item_state'").Count != 0)
        {
            var qtyRow = db.Query("SELECT quantity FROM local_item_state WHERE profile_id=? AND serial=?", profile, serial);
            if (qtyRow.Count > 0 && uint.Parse(qtyRow[0][0]) == 0) return (0, 0);
        }
        uint code = uint.Parse(invRow[0][0]);
        return Boosters.TryGetValue(code, out var boost) ? boost : (0, 0);
    }
    public Dictionary<uint, uint[]> Packages
    {
        get
        {
            if (packages != null) return packages;
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "config", "item-packages.json")));
            if (doc.RootElement.GetProperty("version").GetInt32() != 1) throw new InvalidDataException("unsupported package policy");
            var result = new Dictionary<uint, uint[]>();
            foreach (var p in doc.RootElement.GetProperty("packages").EnumerateArray())
                result.Add(p.GetProperty("code").GetUInt32(), p.GetProperty("rewards").EnumerateArray().Select(x => x.GetUInt32()).ToArray());
            foreach (var (code, rewards) in result)
                if (!Catalogue.ContainsKey(code) || rewards.Length == 0 || rewards.Distinct().Count() != rewards.Length || rewards.Any(c => !Catalogue.ContainsKey(c) || result.ContainsKey(c)))
                    throw new InvalidDataException("invalid package rewards");
            return packages = result;
        }
    }
    public byte PackageType(uint code) => (byte)(Packages.ContainsKey(code) ? 'I' : 'N');
    private string Description(ItemRow r) => !Packages.TryGetValue(r.Code, out var rewards) ? r["desc"] : r["desc"] + "\n单机礼包：购买即自动打开，不可装备礼包本身。内含：" + string.Join("、", rewards.Select(c => Catalogue[c]["name"])) + "（永久；已有道具不重复发放）。";
    public static readonly string[] Slots = ["melee", "sidearm", "primary_weapon", "grenade", "tool1", "tool2"];
    private static readonly string[] Classes = ["assault", "medic", "engineer", "antitank", "sniper", "support", "specops"];
    public Inventory(string root, string? database = null) { this.root = root; DbPath = database ?? Path.Combine(root, "save", "profiles.sqlite3"); }

    // Callers name a table by its offset in the shipped script.vfs. Editing any
    // table moves the ones after it, so look up the current offset by entry name.
    private static readonly Dictionary<long, string> TableFiles = new()
    {
        [0x3DB5C] = "bfo_exp_level.csv", [0x3E0BC] = "bfo_exp_level_china.csv",
        [0x46B58] = "bfo_game_info_taiwan.csv", [0x49803] = "bfo_gashapon_info_china.csv",
        [0x5668E] = "bfo_item_info_china.csv", [0x60443] = "bfo_server_constant.csv",
        [0x609B5] = "bfo_server_constant_china.csv", [0x626D0] = "bfo_shop_category_china.csv",
        [0x651FF] = "bfo_use_item_script_china.csv", [0x65B95] = "bfo_weapon_info_china.csv",
    };
    private static long TableOffset(string scriptPath, long shipped) =>
        TableFiles.TryGetValue(shipped, out var name)
            ? EafsArchive.ReadDirectory(File.ReadAllBytes(scriptPath)).Entries.Single(e => e.Name == name).DataOffset
            : throw new InvalidDataException("unknown script table offset 0x" + shipped.ToString("X"));

    public List<Dictionary<string, string>> TableAt(long offset, string table)
    {
        string privateScript = Path.Combine(root, "Data", "script.vfs");
        string scriptPath = File.Exists(privateScript) ? privateScript : Path.Combine(Directory.GetParent(root)!.FullName, "Data", "script.vfs");
        using var file = File.OpenRead(scriptPath);
        file.Position = TableOffset(scriptPath, offset);
        using var zip = new ZLibStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(zip, Encoding.Unicode, true);
        using var parser = new TextFieldParser(reader) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters("\t");
        bool active = false; string[] columns = [];
        var rows = new List<Dictionary<string, string>>();
        while (!parser.EndOfData)
        {
            string[] row = parser.ReadFields() ?? [];
            if (row.Length == 0) continue;
            string key = row[0].Trim();
            if (key.StartsWith("!", StringComparison.Ordinal)) active = key == "!" + table;
            else if (active && key.StartsWith("$", StringComparison.Ordinal)) columns = row.Select(s => s.Trim().TrimStart('$')).ToArray();
            else if (active && key.StartsWith("#", StringComparison.Ordinal))
            {
                row[0] = key.Substring(1);
                var values = new Dictionary<string, string>();
                // The shipped TSV has repeated unnamed trailing columns; dict(zip)
                // in the old service retained the last value for each header.
                foreach (var pair in columns.Zip(row.Select(s => s.Trim()), (first, second) => (First: first, Second: second))) values[pair.First] = pair.Second;
                rows.Add(values);
            }
        }
        if (rows.Count == 0) throw new InvalidDataException("missing shipped table: " + table);
        return rows;
    }
    public Dictionary<uint, ItemRow> Catalogue
    {
        get
        {
            if (catalogue != null) return catalogue;
            var cat1 = new Dictionary<string, ushort> { ["MEL"] = 1, ["SAR"] = 2, ["PWE"] = 3, ["GRE"] = 4, ["PAT"] = 4, ["TO1"] = 5, ["TO2"] = 6, ["DRE"] = 10, ["PSV"] = 20, ["SPE"] = 30 };
            string[] cat2Names = ["MEL", "PIS", "ASR", "AG1", "AG2", "ARC", "SNR", "LMG", "SMG", "SHG", "GRE", "TO1", "TO2"];
            var cat2 = cat2Names.Select((s, i) => (s, i)).ToDictionary(t => t.s, t => (ushort)t.i);
            string[] dresses = ["DRH", "DFA", "DUN", "DTF", "DTB", "DWA", "DLE", "DFS"];
            for (int i = 0; i < dresses.Length; i++) cat2[dresses[i]] = (ushort)(100 + i);
            for (int i = 1; i <= 6; i++) cat2["PV" + i] = (ushort)(199 + i);
            string[] specials = ["SFU", "SIG", "SEC", "SGT", "SCG"];
            for (int i = 0; i < specials.Length; i++) cat2[specials[i]] = (ushort)(300 + i);
            var rows = new Dictionary<uint, ItemRow>();
            foreach (var r in TableAt(0x5668E, "item_info"))
            {
                if (r["item_type"] is not ("W" or "D" or "P" or "S") || (r["item_type"] is "W" or "D" && r["backend_id"] is "" or "-1")) continue;
                uint code = uint.Parse(r["item_code"]), flags = 0;
                for (int i = 0; i < Classes.Length; i++) if (r["class_flag_" + Classes[i]] == "Y") flags |= 1u << i;
                byte type = r["item_type"] switch { "W" => 0, "D" => 1, "P" => 2, _ => 3 };
                rows[code] = new(r, code, type, cat1[r["item_category1"]], cat2[r["item_category2"]], flags);
            }
            return catalogue = rows;
        }
    }
    public byte[] CatalogueItem(ItemRow r) => Join(U32(r.Code), U32(r.Code), Wide(r["name"]), Bytes((byte)r.Number("army")), U32(r.ClassFlag),
        U64(StartDate), U64(EndDate), U64(StartDate), U64(EndDate), Bytes(r.Type), U16(r.Category1), U16(r.Category2), Wide(Description(r)),
        Bytes(Offer(r).SaleType, (byte)(IsShopListed(r) ? 3 : 0), 1), U32(Offer(r).Price), U32(Offer(r).Tokens), Bytes(0, 1, 1), U32(1), Bytes(ShopShowType(r.Code), (byte)(IsShopListed(r) ? 1 : 0), (byte)(IsShopListed(r) ? 1 : 0)), U32(Offer(r).Reward), U32(r.Number("image_id")), U32(r.Number("sort_id")), Bytes(1, 0), U32(0), Bytes(PackageType(r.Code)));
    public byte[] CataloguePayload(bool refresh = true) => Join(Bytes(1, (byte)(refresh ? 1 : 0)), Vector(Catalogue.Values.Select(CatalogueItem)));
    public byte[] InvenItem(OwnedItem item) => Join(U32(0), U32(1), U32(item.serial), U32(item.code), Bytes(Catalogue[item.code].Type), U64(StartDate), U64(EndDate), U64(StartDate), U32(item.count), Bytes(1, 0), U64(EndDate), Bytes(0), Vector(item.enchant.Select(U32)), Bytes(item.grade));
    public static byte[] PurchasedItem(OwnedItem i) => Join(U32(i.serial), U32(1), U32(0), U32(i.code), U64(StartDate), Bytes(0), U32(0), U32(0), Wide(""), Wide(""), Bytes(0), U32(0), U32(0), U64(EndDate), Zero(2));
    public static byte[] KitWire(Equipment kit) => Join(U32(kit.id), Wide(kit.name), Bytes(kit.army, checked((byte)kit.@class)), Join(kit.slots.Select(U32).ToArray()), Bytes(kit.flag));
    public static IEnumerable<Equipment> ClientKits(List<Equipment> kits)
    {
        // 0x510634 indexes this vector by class (0..6), not by the compact
        // list of four playable classes. Keep saved rows unchanged; fill holes
        // only on the wire, using the original table's empty class entries.
        if (kits.Count is > 0 and <= 7 && kits.All(k => k.@class < 7) && kits.Select(k => k.@class).Distinct().Count() == kits.Count)
            return Enumerable.Range(0, 7).Select(c => kits.SingleOrDefault(k => k.@class == c) ?? new Equipment { id = (uint)c, @class = (uint)c, slots = [0, 0, 0, 0, 0, 0] });
        return kits;
    }
    public static byte[] DressWire(Equipment dress) => Join(U32(dress.id), Bytes(dress.army), Vector(dress.slots.Select(U32)), Wide(dress.name), U32(dress.@class), Bytes(dress.flag));
    public static IEnumerable<Equipment> ClientDresses(List<Equipment> dresses)
    {
        // _arrMyEquippedDressItem is indexed by class at 0x42B24A. Old
        // rename-based replacements could append duplicate classes/out-of-order
        // rows. Select the last saved row without rewriting the player's save,
        // and pad to 8 slots on the wire so slot 7 (DFS full-set) is addressable.
        return Enumerable.Range(0, 7).Select(c =>
        {
            var row = dresses.LastOrDefault(d => d.@class == c);
            if (row == null) return new Equipment { id = (uint)c + 1, @class = (uint)c, slots = [0, 0, 0, 0, 0, 0, 0, 0] };
            if (row.slots.Count >= 8) return row;
            return new Equipment
            {
                id = row.id, name = row.name, army = row.army, @class = row.@class, flag = row.flag,
                slots = row.slots.Concat(Enumerable.Repeat(0u, 8 - row.slots.Count)).ToList()
            };
        });
    }
    // Native 0x510EBD needs preallocated slots: Alt1..5 plus separate PV6 boost.
    public static byte[] BlankPassive() => Join(U32(0), Bytes(0), U32(6), Zero(24), Wide(""), U32(0), Bytes(0));
    public static byte[] NormalizePassive(byte[] body)
    {
        var r = new Reader(body);
        var row = new Equipment { id = r.UInt(), army = r.Byte() };
        uint count = r.UInt(); if (count > 6) throw new InvalidDataException("too many passive slots");
        for (int i = 0; i < count; i++) row.slots.Add(r.UInt());
        row.name = r.Wide(); row.@class = r.UInt(); row.flag = r.Byte();
        if (r.Pos != body.Length) throw new InvalidDataException("invalid passive state tail");
        while (row.slots.Count < 6) row.slots.Add(0);
        return DressWire(row);
    }
    private static byte[] ScrubPassive(byte[] body, Func<uint, bool> keep)
    {
        var r = new Reader(body);
        var row = new Equipment { id = r.UInt(), army = r.Byte() };
        uint count = r.UInt();
        if (count > 16) throw new InvalidDataException("invalid passive slot count");
        for (int i = 0; i < count; i++) { uint serial = r.UInt(); row.slots.Add(serial != 0 && keep(serial) ? serial : 0); }
        row.name = r.Wide(); row.@class = r.UInt(); row.flag = r.Byte();
        if (r.Pos != body.Length) throw new InvalidDataException("invalid passive state tail");
        while (row.slots.Count < 6) row.slots.Add(0);
        return DressWire(row);
    }
    public static byte[] ClientPassive(Loadout state)
    {
        var owned = new HashSet<uint>(state.items.Select(i => i.serial));
        return ScrubPassive(Platform.FromHex(state.passive), owned.Contains);
    }
    private static void Schema(Database db)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_inventory (profile_id INTEGER NOT NULL, serial INTEGER NOT NULL, item_code INTEGER NOT NULL, PRIMARY KEY(profile_id,serial), UNIQUE(profile_id,item_code))");
        db.Query("CREATE TABLE IF NOT EXISTS local_loadouts (profile_id INTEGER PRIMARY KEY, state TEXT NOT NULL)");
        db.Query("CREATE TABLE IF NOT EXISTS local_package_receipts (profile_id INTEGER NOT NULL, source_serial INTEGER NOT NULL, item_code INTEGER NOT NULL, rewards TEXT NOT NULL, PRIMARY KEY(profile_id,source_serial), UNIQUE(profile_id,item_code))");
        db.Query("CREATE TABLE IF NOT EXISTS local_package_loadout_backup (profile_id INTEGER PRIMARY KEY, state TEXT NOT NULL)");
        db.Query("CREATE TABLE IF NOT EXISTS local_item_state (profile_id INTEGER NOT NULL, serial INTEGER NOT NULL, quantity INTEGER NOT NULL, enchant TEXT NOT NULL, grade INTEGER NOT NULL, PRIMARY KEY(profile_id,serial))");
    }
    private static uint NextSerial(Database db, uint profile) => uint.Parse(db.Query("SELECT COALESCE(MAX(serial),0)+1 FROM (SELECT serial FROM local_inventory WHERE profile_id=? UNION ALL SELECT source_serial AS serial FROM local_package_receipts WHERE profile_id=?)", profile, profile)[0][0]);
    private List<OwnedItem> ExpandPackage(Database db, uint profile, OwnedItem source, Loadout state)
    {
        // Keep the source until every reward has a distinct serial. Never reuse a
        // consumed package serial: the native activation request references it.
        var rewards = new List<OwnedItem>();
        foreach (uint code in Packages[source.code])
        {
            var item = state.items.SingleOrDefault(i => i.code == code);
            if (item == null)
            {
                item = new() { serial = NextSerial(db, profile), code = code };
                db.Query("INSERT INTO local_inventory VALUES(?,?,?)", profile, item.serial, item.code); state.items.Add(item);
            }
            rewards.Add(item);
        }
        db.Query("INSERT INTO local_package_receipts VALUES(?,?,?,?)", profile, source.serial, source.code, JsonSerializer.Serialize(rewards));
        db.Query("DELETE FROM local_inventory WHERE profile_id=? AND serial=?", profile, source.serial);
        state.items.Remove(source);
        var equipped = state.kits.Concat(state.dresses).Where(r => r.slots.Contains(source.serial)).ToArray();
        if (equipped.Length > 0)
        {
            db.Query("INSERT OR IGNORE INTO local_package_loadout_backup VALUES(?,?)", profile, StateJson(state));
            foreach (var row in equipped) for (int i = 0; i < row.slots.Count; i++) if (row.slots[i] == source.serial) row.slots[i] = 0;
            db.Query("UPDATE local_loadouts SET state=? WHERE profile_id=?", StateJson(state), profile);
        }
        return rewards;
    }
    private Loadout ReadState(Database db, uint profile)
    {
        var existing = db.Query("SELECT state FROM local_loadouts WHERE profile_id=?", profile);
        Loadout state;
        if (existing.Count == 0)
        {
            var defaults = TableAt(0x65B95, "default_weaponset").Where(r => r.GetValueOrDefault("name", "") != "").ToArray();
            var codes = defaults.SelectMany(r => Slots.Where(s => r.GetValueOrDefault(s, "") != "").Select(s => uint.Parse(r[s])))
                .Concat(new uint[] { 620010, 620020, 620030, 620040, 620050, 620060, 620070 }).Distinct().Order().ToArray();
            if (codes.Any(c => !Catalogue.ContainsKey(c))) throw new InvalidDataException("unavailable default equipment");
            for (int i = 0; i < codes.Length; i++) db.Query("INSERT OR IGNORE INTO local_inventory VALUES(?,?,?)", profile, i + 1, codes[i]);
            var owned = db.Query("SELECT serial,item_code FROM local_inventory WHERE profile_id=?", profile).ToDictionary(r => uint.Parse(r[1]), r => uint.Parse(r[0]));
            state = new Loadout();
            foreach (var r in defaults) state.kits.Add(new Equipment { id = uint.Parse(r["idx"]), name = r["name"], @class = uint.Parse(r["idx"]), slots = Slots.Select(s => r.GetValueOrDefault(s, "") == "" ? 0 : owned[uint.Parse(r[s])]).ToList() });
            string[] dressSlots = ["dress_head", "dress_face", "dress_uniform", "dress_torso_front", "dress_torso_back", "dress_waist", "dress_legs"];
            foreach (var r in TableAt(0x65B95, "default_dressset")) state.dresses.Add(new Equipment { id = uint.Parse(r["idx"]) + 1, @class = uint.Parse(r["idx"]), slots = dressSlots.Select(s => owned[uint.Parse(r[s])]).Append(0u).ToList() });
            db.Query("INSERT INTO local_loadouts VALUES(?,?)", profile, StateJson(state));
        }
        else
        {
            state = JsonSerializer.Deserialize<Loadout>(existing[0][0]) ?? throw new InvalidDataException("invalid local loadout");
            string normalized = Platform.ToHex(NormalizePassive(Platform.FromHex(state.passive))).ToLowerInvariant();
            if (normalized != state.passive)
            {
                db.Query("CREATE TABLE IF NOT EXISTS local_passive_slot_backup (profile_id INTEGER PRIMARY KEY, passive TEXT NOT NULL)");
                db.Query("INSERT OR IGNORE INTO local_passive_slot_backup VALUES(?,?)", profile, state.passive);
                state.passive = normalized;
                db.Query("UPDATE local_loadouts SET state=? WHERE profile_id=?", StateJson(state), profile);
            }
        }
        state.items = db.Query("SELECT serial,item_code FROM local_inventory WHERE profile_id=? ORDER BY serial", profile)
            .Select(r => new OwnedItem { serial = uint.Parse(r[0]), code = uint.Parse(r[1]) }).ToList();
        foreach (var row in db.Query("SELECT serial,quantity,enchant,grade FROM local_item_state WHERE profile_id=?", profile))
        {
            var item = state.items.SingleOrDefault(i => i.serial == uint.Parse(row[0]));
            if (item == null) continue;
            item.count = uint.Parse(row[1]); item.enchant = JsonSerializer.Deserialize<uint[]>(row[2])!; item.grade = byte.Parse(row[3]);
        }
        state.items.RemoveAll(i => i.count == 0);
        foreach (var package in state.items.Where(i => Packages.ContainsKey(i.code)).ToArray()) ExpandPackage(db, profile, package, state);
        state.items.Sort((a, b) => a.serial.CompareTo(b.serial));
        return state;
    }
    private static string StateJson(Loadout state) => JsonSerializer.Serialize(new { state.kits, state.dresses, state.passive });
    public Loadout StateFor(uint profile)
    {
        using var db = new Database(DbPath); Loadout? result = null;
        db.Transaction(() => { Schema(db); result = ReadState(db, profile); });
        return result!;
    }
    public Profile ProfileFor(string account, bool promptForNew = false)
    {
        // Same schema and account IDs as the old service. Passwords are not read.
        if (string.IsNullOrWhiteSpace(account) || Platform.UnicodeScalars(account).Count() > 128) throw new InvalidDataException("invalid account name");
        using var db = new Database(DbPath); Profile? result = null;
        db.Transaction(() => {
            db.Query("CREATE TABLE IF NOT EXISTS profiles (id INTEGER PRIMARY KEY AUTOINCREMENT, account TEXT UNIQUE NOT NULL, nickname TEXT NOT NULL, created INTEGER NOT NULL, equipment TEXT NOT NULL DEFAULT '{}')");
            bool isNew = db.Query("SELECT id FROM profiles WHERE account=?", account).Count == 0;
            string nick = string.Concat(Platform.UnicodeScalars(account).Take(16).Select(r => r.ToString()));
            db.Query("INSERT OR IGNORE INTO profiles(account,nickname,created) VALUES(?,?,?)", account, nick, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var row = db.Query("SELECT id,nickname FROM profiles WHERE account=?", account).Single();
            OnboardingSchema(db);
            db.Query("INSERT OR IGNORE INTO local_onboarding VALUES(?,?)", uint.Parse(row[0]), isNew ? 1 : 0);
            // Grant only inside the account-creation transaction. Reconnects,
            // server handoffs and character renames must never refill a wallet.
            db.Query("CREATE TABLE IF NOT EXISTS local_wallet (profile_id INTEGER PRIMARY KEY, game_money INTEGER NOT NULL CHECK(game_money>=0 AND game_money<=4294967295))");
            db.Query("INSERT OR IGNORE INTO local_wallet VALUES(?,?)", uint.Parse(row[0]), isNew ? 114514u : 0u);
            PremiumSchema(db, uint.Parse(row[0]), isNew);
            uint money = uint.Parse(db.Query("SELECT game_money FROM local_wallet WHERE profile_id=?", uint.Parse(row[0]))[0][0]);
            db.Query("CREATE TABLE IF NOT EXISTS local_character_setup (profile_id INTEGER PRIMARY KEY, pending INTEGER NOT NULL)");
            if (promptForNew && isNew) db.Query("INSERT OR IGNORE INTO local_character_setup VALUES(?,1)", uint.Parse(row[0]));
            var pending = db.Query("SELECT pending FROM local_character_setup WHERE profile_id=?", uint.Parse(row[0]));
            Schema(db);
            result = new(uint.Parse(row[0]), account, row[1]) { GameMoney = money, State = ReadState(db, uint.Parse(row[0])), NeedsNickname = pending.Count > 0 && pending[0][0] == "1" };
            SetWallet(result, ReadWallet(db, result.Id));
            EconomySchema(db, result.Id); SetEconomy(result, ReadEconomy(db, result.Id));
            ProgressionSchema(db, result.Id); SetProgression(result, ReadProgression(db, result.Id));
            var titles = ReadTitles(db, result.Id);
            result.Title1 = titles.Title1; result.Title2 = titles.Title2;
        });
        return result!;
    }
    public Profile SetNickname(string account, string nickname)
    {
        // ProfileFor/login use the exact account string as the SQLite key.
        // Trimming only here would rename (or create and fund) another account.
        nickname = nickname.Trim();
        if (Platform.UnicodeScalars(nickname).Count() is < 1 or > 16 || nickname.Any(char.IsControl))
            throw new InvalidDataException("角色名需要 1–16 个字符，不能包含控制字符。");
        var profile = ProfileFor(account);
        using var db = new Database(DbPath);
        db.Transaction(() => {
            // The availability check must share the write transaction. Two
            // creators must not both pass a check outside BEGIN IMMEDIATE.
            byte status = NicknameStatus(db, profile.Id, nickname);
            if (status != 0) throw new InvalidDataException(status == 105 ? "该角色名已被另一个本地账号使用。" : "角色名格式不正确。");
            db.Query("UPDATE profiles SET nickname=? WHERE id=?", nickname, profile.Id);
            db.Query("INSERT OR REPLACE INTO local_character_setup VALUES(?,0)", profile.Id);
        });
        return ProfileFor(account);
    }
    public byte NicknameStatus(uint profile, string nickname)
    {
        using var db = new Database(DbPath);
        return NicknameStatus(db, profile, nickname);
    }
    private static byte NicknameStatus(Database db, uint profile, string nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname) || nickname.Any(char.IsWhiteSpace)) return 104;
        if (Platform.UnicodeScalars(nickname).Count() > 16) return 100;
        if (nickname.Any(char.IsControl)) return 102;
        return (byte)(db.Query("SELECT id FROM profiles WHERE nickname=? AND id<>? LIMIT 1", nickname, profile).Count == 0 ? 0 : 105);
    }
    public (byte[] Body, Loadout State, int Status) Buy(uint profile, byte[] payload)
    {
        var r = new Reader(payload); uint character = r.UInt(), code = r.UInt(); r.Tail();
        return Purchase(profile, character, code, false);
    }
    public (byte[] Body, Loadout State, int Status) BuyCash(uint profile, byte[] payload)
    {
        // Native writer 0x4E7638: character, product ID, byte string.
        // CP uses response reader 0x588992, separate from the BP layout.
        var r = new Reader(payload); uint character = r.UInt(), code = r.UInt(), length = r.UInt();
        if (length > 8192) throw new InvalidDataException("invalid cash purchase string");
        r.Take(checked((int)length)); r.Tail();
        return Purchase(profile, character, code, true);
    }
    private (byte[] Body, Loadout State, int Status) Purchase(uint profile, uint character, uint code, bool cash)
    {
        using var db = new Database(DbPath); Loadout? state = null; var granted = new List<OwnedItem>(); byte status = 0;
        db.Transaction(() => {
            Schema(db); state = ReadState(db, profile); WalletSchema(db, profile);
            if (character != 1 || !Catalogue.TryGetValue(code, out var product) || !IsShopListed(product) || cash && Offer(product).SaleType != 2) status = 1;
            else if (state.items.Any(i => i.code == code) || db.Query("SELECT 1 FROM local_package_receipts WHERE profile_id=? AND item_code=?", profile, code).Count > 0) status = 4;
            else if (!CanPay(ReadWallet(db, profile), Offer(Catalogue[code]), out status)) { }
            else
            {
                Pay(db, profile, Offer(Catalogue[code]));
                var consumed = db.Query("SELECT i.serial FROM local_inventory i JOIN local_item_state s ON i.profile_id=s.profile_id AND i.serial=s.serial WHERE i.profile_id=? AND i.item_code=? AND s.quantity=0", profile, code);
                uint serial = consumed.Count == 0 ? NextSerial(db, profile) : uint.Parse(consumed[0][0]);
                var item = new OwnedItem { serial = serial, code = code };
                db.Query("INSERT OR IGNORE INTO local_inventory VALUES(?,?,?)", profile, serial, code);
                if (consumed.Count != 0) SaveItem(db, profile, item);
                state.items.Add(item);
                if (Packages.ContainsKey(code)) granted = ExpandPackage(db, profile, item, state);
                else granted.Add(item);
            }
        });
        var balance = Wallet(profile);
        // Consumer 0x4E8761: cash +20, product +24, error text +32,
        // purchased-item vector +64. Native status 0 means success.
        if (cash) return (Join(U32(character), Bytes(status), U32(balance.Cp), U32(code), U32(0), Wide(""), Vector(granted.Select(PurchasedItem))), state!, status);
        // Native purchase consumer 0x4E82FB assigns +20 to BP, +24 to tokens.
        // CP is refreshed by packet_res_pmangcash, not either of these fields.
        return (Join(U32(character), Bytes(status), U32(balance.Bp), U32(balance.Tokens), U32(code), Vector(granted.Select(PurchasedItem))), state!, status);
    }
    public (byte[] Body, Loadout State, int Status) OpenItem(uint profile, byte[] payload)
    {
        // req 0x4C2B4C sends a purchased-item serial, NOT a product/item code.
        var r = new Reader(payload); uint serial = r.UInt(); r.Tail();
        using var db = new Database(DbPath); Loadout? state = null; var granted = new List<OwnedItem>(); byte status = 0;
        db.Transaction(() => {
            Schema(db); state = ReadState(db, profile);
            var item = state.items.SingleOrDefault(i => i.serial == serial);
            if (item != null) granted.Add(item); // ordinary purchase activation is idempotent
            else
            {
                var receipt = db.Query("SELECT rewards FROM local_package_receipts WHERE profile_id=? AND source_serial=?", profile, serial);
                if (receipt.Count == 0) status = 1;
                else
                {
                    // A receipt proves which identities were granted, not
                    // their current quantity/enchant/grade. Replaying its old
                    // snapshot used to overwrite the client's newer item view
                    // and publish depleted rewards as phantom inventory.
                    var rewards = JsonSerializer.Deserialize<List<OwnedItem>>(receipt[0][0])
                        ?? throw new InvalidDataException("invalid package receipt");
                    var current = state.items.ToDictionary(i => i.serial);
                    foreach (var reward in rewards)
                        if (current.TryGetValue(reward.serial, out var owned) && owned.code == reward.code) granted.Add(owned);
                }
            }
        });
        // reader 0x58D0B7: four DWORDs (profile, serial, reserved, newBp), status byte, 88-byte inveninfo vector.
        // Consumer 0x4C315B compares DWORD[3] ([edi+0x18]) to UserInfo.GameMoney and overwrites BP via 0x4AFD03 on mismatch.
        return (Join(U32(profile), U32(serial), U32(0), U32(Wallet(profile).Bp), Bytes(status), Vector(granted.Select(InvenItem))), state!, status);
    }
    public (byte[] Body, Loadout State) Update(uint profile, string kind, byte[] payload)
    {
        var r = new Reader(payload); uint count = kind == "passiveinfo" ? 1 : r.UInt();
        if (count > 32 || kind is not ("kitinfo" or "dressinfo" or "passiveinfo")) throw new InvalidDataException("invalid loadout request");
        var rows = new List<Equipment>();
        for (int i = 0; i < count; i++)
        {
            var row = new Equipment { id = r.UInt() };
            if (kind == "kitinfo")
            {
                row.name = r.Wide(); row.army = r.Byte(); row.@class = r.Byte();
                for (int j = 0; j < 6; j++) row.slots.Add(r.UInt());
            }
            else
            {
                row.army = r.Byte(); uint size = r.UInt();
                if (size > 16) throw new InvalidDataException("too many equipment slots");
                for (int j = 0; j < size; j++) row.slots.Add(r.UInt());
                row.name = r.Wide(); row.@class = r.UInt();
            }
            row.flag = r.Byte(); rows.Add(row);
        }
        byte[] body = Platform.Slice(payload, 0, r.Pos); r.Tail();
        using var db = new Database(DbPath); Loadout? state = null;
        db.Transaction(() => {
            Schema(db); state = ReadState(db, profile);
            var items = state.items.ToDictionary(i => i.serial, i => Catalogue[i.code]);
            if (rows.Select(row => row.id).Distinct().Count() != rows.Count) throw new InvalidDataException("duplicate loadout ID");
            if (kind == "dressinfo" && rows.Select(row => row.@class).Distinct().Count() != rows.Count)
                throw new InvalidDataException("duplicate dress class");
            foreach (var row in rows)
            {
                if (row.army > 2 || row.@class > 6) throw new InvalidDataException("invalid army or class");
                if (kind == "dressinfo" && row.slots.Count > 8) throw new InvalidDataException("too many dress slots");
                for (int i = 0; i < row.slots.Count; i++)
                {
                    uint serial = row.slots[i]; if (serial == 0) continue;
                    if (!items.TryGetValue(serial, out var item))
                    {
                        if (kind == "passiveinfo" && db.Query("SELECT 1 FROM local_item_state WHERE profile_id=? AND serial=? AND quantity=0", profile, serial).Count > 0)
                        {
                            row.slots[i] = 0; continue;
                        }
                        throw new InvalidDataException("unowned equipment");
                    }
                    if (Packages.ContainsKey(item.Code)) throw new InvalidDataException("package must be opened, not equipped");
                    if (kind == "kitinfo")
                    {
                        ushort[][] allowed = [[1], [2], [3], [4, 7], [5], [6]];
                        if (item.Type != 0 || !allowed[i].Contains(item.Category1) || (item.ClassFlag & (1u << (int)row.@class)) == 0) throw new InvalidDataException("weapon incompatible with slot or class");
                    }
                    else if (item.Type != (kind == "dressinfo" ? 1 : 2)) throw new InvalidDataException("incompatible equipment type");
                    else if (kind == "dressinfo" && (i >= 8 || item.Category2 != 100 + i)) throw new InvalidDataException("armor in incompatible slot");
                    else if (kind == "passiveinfo" && (i >= 6 || item.Category2 != 200 + i)) throw new InvalidDataException("passive item in incompatible Alt or boost slot");
                    if (row.army != 0 && item.Number("army") != 0 && item.Number("army") != row.army) throw new InvalidDataException("incompatible army");
                }
            }
            if (kind == "kitinfo") state.kits = rows;
            else if (kind == "dressinfo")
            {
                foreach (var row in rows) { state.dresses.RemoveAll(d => d.@class == row.@class); state.dresses.Add(row); }
                state.dresses = ClientDresses(state.dresses).ToList();
            }
            else
            {
                while (rows[0].slots.Count < 6) rows[0].slots.Add(0);
                body = DressWire(rows[0]);
                state.passive = Platform.ToHex(body).ToLowerInvariant();
            }
            db.Query("UPDATE local_loadouts SET state=? WHERE profile_id=?", StateJson(state), profile);
        });
        return (Join(body, Bytes(0)), state!);
    }
    public string GameOptions(uint profile)
    {
        using var db = new Database(DbPath);
        if (db.Query("SELECT 1 FROM sqlite_master WHERE type='table' AND name='game_options'").Count == 0) return "";
        var rows = db.Query("SELECT options FROM game_options WHERE profile_id=?", profile);
        return rows.Count == 0 ? "" : rows[0][0];
    }
    public byte[] SaveGameOptions(uint profile, byte[] payload)
    {
        var r = new Reader(payload); if (r.UInt() != profile) throw new InvalidDataException("game options profile mismatch");
        string options = r.Wide(); r.Tail();
        using var db = new Database(DbPath);
        db.Query("CREATE TABLE IF NOT EXISTS game_options (profile_id INTEGER PRIMARY KEY, options TEXT NOT NULL)");
        // INSERT OR REPLACE also works on older Windows SQLite builds.
        db.Query("INSERT OR REPLACE INTO game_options VALUES(?,?)", profile, options);
        return Join(U32(profile), Bytes(0));
    }
    private static (uint Title1, uint Title2) ReadTitles(Database db, uint profile)
    {
        if (db.Query("SELECT 1 FROM sqlite_master WHERE type='table' AND name='local_titles'").Count == 0) return (0, 0);
        var rows = db.Query("SELECT title1,title2 FROM local_titles WHERE profile_id=?", profile);
        return rows.Count == 0 ? (0u, 0u) : (uint.Parse(rows[0][0]), uint.Parse(rows[0][1]));
    }
    public (uint Title1, uint Title2) Titles(uint profile)
    {
        using var db = new Database(DbPath);
        return ReadTitles(db, profile);
    }
    public void SaveTitles(uint profile, uint title1, uint title2)
    {
        using var db = new Database(DbPath);
        db.Transaction(() => {
            db.Query("CREATE TABLE IF NOT EXISTS local_titles (profile_id INTEGER PRIMARY KEY, title1 INTEGER NOT NULL DEFAULT 0, title2 INTEGER NOT NULL DEFAULT 0)");
            db.Query("INSERT OR REPLACE INTO local_titles VALUES(?,?,?)", profile, title1, title2);
        });
    }
}
