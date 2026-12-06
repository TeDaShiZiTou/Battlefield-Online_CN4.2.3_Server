using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using static BfoOffline.Wire;

namespace BfoOffline;

// The native coupon belongs to an enchant-window session, not a permanent
// character balance. Closing that window discards unused attempts by design.
internal sealed class EnchantSession
{
    public uint Remaining;
}

internal sealed partial class Inventory
{
    private JsonDocument? enchantPolicy;
    private JsonElement EnchantPolicy
    {
        get
        {
            if (enchantPolicy != null) return enchantPolicy.RootElement;
            var policy = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "config", "enchant-policy423.json")));
            if (policy.RootElement.GetProperty("version").GetInt32() != 1) throw new InvalidDataException("unsupported enchant policy");
            string source = Path.Combine(Directory.GetParent(root)!.FullName, "Data", "script.vfs");
            if (Atomic.Hash(File.ReadAllBytes(source)) != policy.RootElement.GetProperty("source_sha256").GetString()) throw new InvalidDataException("enchant policy belongs to another script version");
            enchantPolicy = policy; return policy.RootElement;
        }
    }
    public int EnchantableCount => EnchantPolicy.GetProperty("weapons").GetArrayLength();
    public int CouponCount => EnchantPolicy.GetProperty("coupons").EnumerateObject().Count();
    private static void SaveItem(Database db, uint profile, OwnedItem item) =>
        db.Query("INSERT OR REPLACE INTO local_item_state VALUES(?,?,?,?,?)", profile, item.serial, item.count, JsonSerializer.Serialize(item.enchant), item.grade);

    public (byte[] Body, Loadout State, byte Status) UseCoupon(uint profile, byte[] payload, EnchantSession session)
    {
        var r = new Reader(payload); uint serial = r.UInt(), quantity = r.UInt(); r.Tail();
        byte status = 1; OwnedItem? used = null; Loadout? state = null; uint added = 0;
        using var db = new Database(DbPath);
        db.Transaction(() => {
            Schema(db); state = ReadState(db, profile);
            used = state.items.SingleOrDefault(i => i.serial == serial);
            if (used == null || quantity != 1 || !EnchantPolicy.GetProperty("coupons").TryGetProperty(used.code.ToString(CultureInfo.InvariantCulture), out var attempts)) return;
            added = attempts.GetUInt32();
            if (added == 0 || session.Remaining > uint.MaxValue - added) { added = 0; return; }
            used.count--; SaveItem(db, profile, used); status = 0;
        });
        session.Remaining += added;
        // The first field is character ID (always 1 locally), NOT account ID.
        // 0x57DBD8: u32,u8,u32,inveninfo,u16,u8,u32. Success here is zero.
        byte[] item = used == null ? Zero(61) : InvenItem(used);
        state!.items.RemoveAll(i => i.count == 0);
        return (Join(U32(1), Bytes(status), U32(5), item, U16(0), Bytes(0), U32(session.Remaining)), state, status);
    }

    internal static bool MatchesEvaluation(string condition, double evaluation)
    {
        // Only the shipped conjunction/comparison grammar; never eval code.
        foreach (string clause in condition.Split(new[] { "&&" }, StringSplitOptions.None))
        {
            var m = Regex.Match(clause, @"^\s*eval\s*(>=|<=|>|<|==)\s*(-?\d+(?:\.\d+)?)\s*$", RegexOptions.CultureInvariant);
            if (!m.Success) throw new InvalidDataException("unsupported enchant condition");
            double n = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            bool ok = m.Groups[1].Value switch { ">=" => evaluation >= n, "<=" => evaluation <= n, ">" => evaluation > n, "<" => evaluation < n, _ => evaluation == n };
            if (!ok) return false;
        }
        return true;
    }
    private static int RandomBelow(int limit)
    {
        if (limit <= 0) throw new InvalidDataException("empty enchant deck");
        using var rng = RandomNumberGenerator.Create(); var bytes = new byte[4]; uint n;
        uint cutoff = uint.MaxValue - uint.MaxValue % (uint)limit;
        do { rng.GetBytes(bytes); n = BitConverter.ToUInt32(bytes, 0); } while (n >= cutoff);
        return (int)(n % (uint)limit);
    }
    public (byte[] Body, Loadout State, byte Status) Enchant(uint profile, byte[] payload, EnchantSession session, Func<int, int>? choose = null)
    {
        var r = new Reader(payload); uint serial = r.UInt(), payment = r.UInt(); r.Tail();
        byte status = 3; OwnedItem? item = null; Loadout? state = null; bool spent = false;
        using var db = new Database(DbPath);
        db.Transaction(() => {
            Schema(db); state = ReadState(db, profile); item = state.items.SingleOrDefault(i => i.serial == serial);
            if (item == null || Catalogue[item.code].Type != 0) return;
            var rules = EnchantPolicy.GetProperty("weapons").EnumerateArray().Where(w => w.GetProperty("code").GetUInt32() == item.code).ToArray();
            if (rules.Length != 1) return;
            // AVM1 0x43787/0x43794: BP=1, coupon=2.
            if (payment == 1)
            {
                WalletSchema(db, profile);
            }
            else if (payment != 2 || session.Remaining == 0) return;
            var conditions = rules[0].GetProperty("conditions").EnumerateArray().Select(c => c.GetString()!).ToArray();
            for (int attempt = 0; attempt < 2048; attempt++)
            {
                var cards = new List<uint>(); double evaluation = 0;
                foreach (var deck in rules[0].GetProperty("slots").EnumerateArray())
                {
                    var entries = deck.EnumerateArray().ToArray(); int total = entries.Sum(c => c.GetProperty("weight").GetInt32());
                    int roll = (choose ?? RandomBelow)(total);
                    if (roll < 0 || roll >= total) throw new InvalidDataException("invalid enchant draw");
                    foreach (var card in entries)
                    {
                        roll -= card.GetProperty("weight").GetInt32(); if (roll >= 0) continue;
                        cards.Add(card.GetProperty("id").GetUInt32()); evaluation += card.GetProperty("evaluation").GetDouble(); break;
                    }
                }
                // Reject invalid combinations before charging; the shipped
                // valid_cond also caps ordinary rolls on some weapon models.
                if (!MatchesEvaluation(conditions[0], evaluation)) continue;
                byte grade = 0;
                for (int g = 1; g < conditions.Length; g++) if (MatchesEvaluation(conditions[g], evaluation)) grade = (byte)g;
                item.enchant = cards.ToArray(); item.grade = grade; SaveItem(db, profile, item);
                spent = true; status = 1; break; // success is ONE
            }
        });
        if (spent && payment == 2) session.Remaining--;
        // ShopStage::OnEnchantItem (0x4E9E4B) writes field +0x68 directly into
        // UserInfo::SetGameMoney on status == 1 (for both BP and coupon rolls).
        return (Join(Bytes(status), item == null ? Zero(61) : InvenItem(item), U32(Wallet(profile).Bp), U32(session.Remaining)), state!, status);
    }
}
