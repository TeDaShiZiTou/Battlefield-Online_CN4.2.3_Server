using static BfoOffline.Wire;

namespace BfoOffline;

internal sealed record ShopOffer(byte SaleType, uint Price, uint Tokens = 0, uint Reward = 0);
internal sealed record WalletBalance(uint Bp, uint Cp, uint Tokens);

internal sealed partial class Inventory
{
    // User-approved free OFFLINE shop policy. No original server price table
    // survives in script.vfs; these values must never be described as originals.
    public const string ShopPolicy = "offline-free-v1";
    public static readonly uint[] HotItems = [100040, 100020, 200010, 620010, 620020];
    public static byte ShopShowType(uint code) => (byte)(HotItems.Contains(code) ? 3 : 2);
    public static string? ShopExclusion(ItemRow row)
    {
        if (row.Code is >= 950010 and <= 950100 && row.Category2 == 300) return "currency-only BP reward";
        // Both army SKUs of this icon display EMPTY in the shipped UI.
        // Retain their definitions so existing inventory remains readable.
        if (row.Number("image_id") == 101500 || row.Number("image_id") == 0 ||
            row["name"].IndexOf("EMPTY", StringComparison.OrdinalIgnoreCase) >= 0) return "empty product image";
        return null;
    }
    public static bool IsShopListed(ItemRow row) => ShopExclusion(row) == null;
    public IEnumerable<ItemRow> ShopProducts => Catalogue.Values.Where(IsShopListed);
    public ShopOffer Offer(ItemRow row)
    {
        // Preserve each product's native currency route, but make its price
        // and token cost zero. BP-reward products still grant their listed
        // offline reward; packages remain free as before.
        if (Packages.ContainsKey(row.Code)) return new(1, 0);
        if (row.Code is 600220 or 610220 or 600230 or 610230) return new(2, 0, 0, 500);
        if (row.Code is 830020 or 830030 or 830040 or 830050 or 830060) return new(1, 0);
        // Cosmetics are derived from the shipped names/templates, not guessed
        // weapon stats or SKU-number ranges (many ranges are mere duplicates).
        string label = row["name"] + " " + row["backend_id"];
        string[] cosmetic = ["黄金", "迷彩", "可爱", "圣诞", "粉红", "_gold", "_camo", "_bear", "_smart"];
        if (cosmetic.Any(s => label.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) return new(2, 0);
        return new(1, 0);
    }
    private static void PremiumSchema(Database db, uint profile, bool isNew = false)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_premium_wallet (profile_id INTEGER PRIMARY KEY, cash INTEGER NOT NULL CHECK(cash>=0 AND cash<=4294967295), tokens INTEGER NOT NULL CHECK(tokens>=0 AND tokens<=4294967295))");
        db.Query("INSERT OR IGNORE INTO local_premium_wallet VALUES(?,?,?)", profile, isNew ? 191980u : 0u, isNew ? 1314u : 0u);
    }
    private static void WalletSchema(Database db, uint profile)
    {
        db.Query("CREATE TABLE IF NOT EXISTS local_wallet (profile_id INTEGER PRIMARY KEY, game_money INTEGER NOT NULL CHECK(game_money>=0 AND game_money<=4294967295))");
        db.Query("INSERT OR IGNORE INTO local_wallet VALUES(?,0)", profile);
        PremiumSchema(db, profile);
    }
    private static WalletBalance ReadWallet(Database db, uint profile)
    {
        var row = db.Query("SELECT w.game_money,p.cash,p.tokens FROM local_wallet w JOIN local_premium_wallet p ON p.profile_id=w.profile_id WHERE w.profile_id=?", profile);
        if (row.Count != 1) throw new InvalidDataException("missing wallet");
        return new(uint.Parse(row[0][0]), uint.Parse(row[0][1]), uint.Parse(row[0][2]));
    }
    public WalletBalance Wallet(uint profile)
    {
        using var db = new Database(DbPath); WalletBalance? result = null;
        db.Transaction(() => { WalletSchema(db, profile); result = ReadWallet(db, profile); });
        return result!;
    }
    public static void SetWallet(Profile profile, WalletBalance balance)
    { profile.GameMoney = balance.Bp; profile.Cash = balance.Cp; profile.Tokens = balance.Tokens; }
    public static byte[] CashPayload(uint cash) => Join(U32(0), U32(0), U32(cash));
    private static bool CanPay(WalletBalance balance, ShopOffer offer, out byte status)
    {
        // Original error branches: 2=insufficient BP/CP; 3=insufficient tokens.
        status = (byte)((offer.SaleType == 1 ? balance.Bp : balance.Cp) < offer.Price ? 2 : balance.Tokens < offer.Tokens ? 3 : 0);
        return status == 0;
    }
    private static void Pay(Database db, uint profile, ShopOffer offer)
    {
        var wallet = ReadWallet(db, profile);
        if (!CanPay(wallet, offer, out _)) throw new InvalidDataException("insufficient wallet");
        long money = (long)wallet.Bp - (offer.SaleType == 1 ? offer.Price : 0) + offer.Reward;
        // The shop must remain purchasable even when a BP-reward SKU is used
        // at the wallet ceiling; saturate only the bonus, never the product.
        money = Math.Min(money, uint.MaxValue);
        db.Query("UPDATE local_wallet SET game_money=? WHERE profile_id=?", money, profile);
        db.Query("UPDATE local_premium_wallet SET cash=?,tokens=? WHERE profile_id=?", wallet.Cp - (offer.SaleType == 2 ? offer.Price : 0), wallet.Tokens - offer.Tokens, profile);
    }
}
