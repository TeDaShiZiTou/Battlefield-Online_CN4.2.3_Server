using System.Globalization;
using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed record ActiveItemRule(uint Code, int Slot, uint EngineType, uint Value, HashSet<string> Modes);
internal sealed record ActiveUseResult(byte[] Body, Loadout State, byte Status, uint Code, int Slot, uint Value, uint Remaining, bool Replayed);

internal sealed partial class Inventory
{
    private Dictionary<uint, ActiveItemRule>? activeItemRules;
    internal Dictionary<uint, ActiveItemRule> ActiveItemRules
    {
        get
        {
            if (activeItemRules != null) return activeItemRules;
            var enable = TableAt(0x651FF, "use_item_enable").ToDictionary(r => uint.Parse(r["item_code"]));
            uint[] types = [1, 2, 3, 5, 4]; // Native 0x509CAA: PV4=recon, not vehicle.
            var result = new Dictionary<uint, ActiveItemRule>();
            foreach (var row in TableAt(0x651FF, "use_item_script").Where(r => r["func"] == "3"))
            {
                uint code = uint.Parse(row["item_code"]);
                var item = Catalogue[code]; int slot = item.Category2 - 200;
                if (item.Type != 2 || slot < 0 || slot >= types.Length || !enable.TryGetValue(code, out var modes))
                    throw new InvalidDataException("invalid shipped active item rule");
                result.Add(code, new(code, slot, types[slot], uint.Parse(row["val"]),
                    new HashSet<string>(modes.Where(p => p.Key.StartsWith("gpm_", StringComparison.Ordinal) && p.Value == "1").Select(p => p.Key), StringComparer.Ordinal)));
            }
            return activeItemRules = result;
        }
    }
    internal string? ActiveMode(byte id) => TableAt(0x46B58, "mode_info").SingleOrDefault(r => r["id"] == id.ToString(CultureInfo.InvariantCulture))?.GetValueOrDefault("mode", "");

    // Resolve even an exhausted serial, so retransmitting the last use cannot
    // accidentally fall through to the enchant-coupon handler (function 5).
    internal bool IsActiveUse(uint profile, byte[] payload)
    {
        var r = new Reader(payload); uint serial = r.UInt(); r.UInt(); r.Tail();
        using var db = new Database(DbPath);
        var rows = db.Query("SELECT item_code FROM local_inventory WHERE profile_id=? AND serial=?", profile, serial);
        return rows.Count == 1 && ActiveItemRules.ContainsKey(uint.Parse(rows[0][0]));
    }

    public ActiveUseResult UseActiveItem(uint profile, byte[] payload, string? mode, string round, uint requestSequence)
    {
        var r = new Reader(payload); uint serial = r.UInt(), quantity = r.UInt(); r.Tail();
        byte status = 1; Loadout? state = null; OwnedItem? used = null; ActiveItemRule? rule = null;
        byte[]? reply = null; uint code = 0, remaining = 0; bool replayed = false;
        using var db = new Database(DbPath);
        db.Transaction(() => {
            Schema(db); state = ReadState(db, profile);
            used = state.items.SingleOrDefault(i => i.serial == serial);
            code = used?.code ?? 0;
            if (used != null) { remaining = used.count; ActiveItemRules.TryGetValue(code, out rule); }
            if (mode == null || round == "" || quantity != 1) return;
            db.Query("CREATE TABLE IF NOT EXISTS local_active_item_uses (profile_id INTEGER NOT NULL, round_id TEXT NOT NULL, request_sequence INTEGER NOT NULL, serial INTEGER NOT NULL, item_code INTEGER NOT NULL, remaining INTEGER NOT NULL, response TEXT NOT NULL, PRIMARY KEY(profile_id,round_id,request_sequence))");
            var prior = db.Query("SELECT serial,item_code,remaining,response FROM local_active_item_uses WHERE profile_id=? AND round_id=? AND request_sequence=?", profile, round, requestSequence);
            if (prior.Count != 0)
            {
                if (uint.Parse(prior[0][0]) != serial) return;
                code = uint.Parse(prior[0][1]); rule = ActiveItemRules[code];
                remaining = uint.Parse(prior[0][2]); reply = Platform.FromHex(prior[0][3]); status = 0; replayed = true; return;
            }
            if (used == null || rule == null || !rule.Modes.Contains(mode)) return;
            var passive = new Reader(Platform.FromHex(state.passive));
            passive.UInt(); passive.Byte(); uint count = passive.UInt();
            if (count > 6 || rule.Slot >= count) return;
            for (int i = 0; i < rule.Slot; i++) passive.UInt();
            if (passive.UInt() != serial || used.count == 0) return;
            used.count--; SaveItem(db, profile, used); remaining = used.count; status = 0;
            if (used.count == 0)
            {
                state.passive = Platform.ToHex(ScrubPassive(Platform.FromHex(state.passive), s => s != serial)).ToLowerInvariant();
                db.Query("UPDATE local_loadouts SET state=? WHERE profile_id=?", StateJson(state), profile);
            }
            // 0x57DBD8 / map consumer 0x482BC5: function 3 updates inventory.
            // Actual sprint/heal/recon is executed by the engine BEFORE this
            // successful-use notification. Do not apply an effect a second time.
            reply = ActiveItemReply(status, used);
            db.Query("INSERT INTO local_active_item_uses VALUES(?,?,?,?,?,?,?)", profile, round, requestSequence, serial, code, remaining, Platform.ToHex(reply));
        });
        state!.items.RemoveAll(i => i.count == 0);
        return new(reply ?? ActiveItemReply(status, used), state, status, code, rule?.Slot ?? -1, rule?.Value ?? 0, remaining, replayed);
    }
    private byte[] ActiveItemReply(byte status, OwnedItem? used) =>
        Join(U32(1), Bytes(status), U32(3), used == null ? Zero(61) : InvenItem(used), U16(0), Bytes(0), U32(0));
}
