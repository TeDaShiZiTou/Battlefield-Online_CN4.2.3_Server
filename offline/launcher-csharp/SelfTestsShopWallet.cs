using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    // Explicit isolation-only funding for exhaustive equipment tests. Never
    // called by account creation, launch, login or any production request.
    private static void FundShopFixture(Inventory inv, uint id)
    {
        _ = inv.Wallet(id);
        using var db = new Database(inv.DbPath);
        db.Query("UPDATE local_wallet SET game_money=1000000 WHERE profile_id=?", id);
        db.Query("UPDATE local_premium_wallet SET cash=1000000,tokens=1000000 WHERE profile_id=?", id);
    }
    private static Dictionary<string,string> ShopWalletTests(string root, string temp, Action<string,Action> test)
    {
        var samples = new Dictionary<string,string>();
        void Sample(string k, byte[] v) => samples[k] = Convert.ToBase64String(v);
        var store = new Inventory(root, Path.Combine(temp,"shop-wallet.sqlite3"));
        var player = store.ProfileFor("budget-shop",true);
        test("New profile seeds BP CP tokens once; rename reconnect and legacy preserve balances", () => {
            Require(store.Wallet(player.Id) == new WalletBalance(114514,191980,1314),"three grants");
            Sample("shop_character",LobbyWire.Character(player,store));
            Sample("shop_cash",Inventory.CashPayload(player.Cash));
            using var db = new Database(store.DbPath);
            db.Query("UPDATE local_premium_wallet SET cash=17,tokens=19 WHERE profile_id=?",player.Id);
            var repeat = store.SetNickname(player.Account,"商城测试员");
            Require(repeat.Cash==17 && repeat.Tokens==19,"rename refilled premium");
            repeat = new Inventory(root,store.DbPath).ProfileFor(player.Account,true);
            Require(repeat.Cash==17 && repeat.Tokens==19 && repeat.GameMoney==114514,"reconnect refill");
            db.Query("INSERT INTO profiles(account,nickname,created) VALUES('legacy-shop','legacy-shop',0)");
            var old=store.ProfileFor("legacy-shop");
            Require(store.Wallet(old.Id)==new WalletBalance(0,0,0),"unsolicited legacy seed");
        });
        test("Free offers cover all listed products, free coupon denominations, hot flags and BP reward products", () => {
            Require(store.Catalogue.Count==625 && store.Packages.Count==25,"coverage");
            Require(Inventory.HotItems.All(c=>store.Catalogue.ContainsKey(c) && Inventory.ShopShowType(c)==3),"hot flags");
            Require(store.Catalogue.Keys.Count(c=>Inventory.ShopShowType(c)==3)==5,"hot list");
            foreach (var row in store.Catalogue.Values) {
                var offer=store.Offer(row);
                Require(offer.SaleType is 1 or 2,"unknown currency");
                if (Inventory.IsShopListed(row)) Require(offer.Price==0 && offer.Tokens==0,"listed item is not free: "+row.Code);
            }
            foreach(uint c in new uint[]{830020,830030,830040,830050,830060})
                Require(store.Offer(store.Catalogue[c]).Price==0 && store.Offer(store.Catalogue[c]).Tokens==0,"coupon not free "+c);
            foreach(uint c in new uint[]{500360,510360,500380,500490,510490})
                Require(store.Catalogue[c]["backend_id"]=="sam_fim_92","missing Stinger");
            foreach(uint c in new uint[]{600220,610220,600230,610230}) Require(store.Offer(store.Catalogue[c]).Reward==500,"BP reward");
            Sample("shop_hot",store.CatalogueItem(store.Catalogue[100040]));
            Sample("shop_coupon_offer",store.CatalogueItem(store.Catalogue[830060]));
        });
        test("Free BP CP token product purchases keep exact wallet and native response balances", () => {
            FundShopFixture(store,player.Id);
            foreach(uint c in new uint[]{100040,500520,830060,600220}) {
                var before=store.Wallet(player.Id);var offer=store.Offer(store.Catalogue[c]);
                var buy=store.Buy(player.Id,Join(U32(1),U32(c)));
                Require(buy.Status==0,"buy status");
                var after=store.Wallet(player.Id);
                Require(after==new WalletBalance(before.Bp-(offer.SaleType==1?offer.Price:0)+offer.Reward,before.Cp-(offer.SaleType==2?offer.Price:0),before.Tokens-offer.Tokens),"wallet debit");
                var r=new Reader(buy.Body);r.UInt();Require(r.Byte()==0 && r.UInt()==after.Bp && r.UInt()==after.Tokens,"native updated balances");
                Require(store.Buy(player.Id,Join(U32(1),U32(c))).Status==4 && store.Wallet(player.Id)==after,"duplicate debit/reward");
                if(c==100040) Sample("shop_buy_bp",buy.Body);
            }
        });
        test("Zero-wallet purchases succeed without debit; invalid item and reward overflow stay safe", () => {
            var p=store.ProfileFor("shop-poor");using var db=new Database(store.DbPath);
            db.Query("UPDATE local_wallet SET game_money=0 WHERE profile_id=?",p.Id);
            db.Query("UPDATE local_premium_wallet SET cash=0,tokens=0 WHERE profile_id=?",p.Id);
            foreach(uint code in new uint[]{100040,500520,830060}) {
                var result=store.Buy(p.Id,Join(U32(1),U32(code)));
                Require(result.Status==0 && result.State.items.Any(i=>i.code==code),"zero-wallet free purchase "+code);
                Require(store.Wallet(p.Id)==new WalletBalance(0,0,0),"free purchase debited wallet "+code);
            }
            string before=JsonSerializer.Serialize(store.StateFor(p.Id));
            Require(store.Buy(p.Id,Join(U32(1),U32(999999))).Status==1,"invalid SKU accepted");
            Require(JsonSerializer.Serialize(store.StateFor(p.Id))==before && store.Wallet(p.Id)==new WalletBalance(0,0,0),"invalid purchase changed state");
            db.Query("UPDATE local_wallet SET game_money=4294967295 WHERE profile_id=?",p.Id);
            db.Query("UPDATE local_premium_wallet SET cash=0 WHERE profile_id=?",p.Id);
            var reward=store.Buy(p.Id,Join(U32(1),U32(600220)));
            Require(reward.Status==0 && reward.State.items.Any(i=>i.code==600220) && store.Wallet(p.Id)==new WalletBalance(uint.MaxValue,0,0),"free purchase at wallet ceiling failed");
            Require(store.Buy(p.Id,Join(U32(1),U32(920010))).Status==0,"free package rejected");
        });
        test("Purchase transaction rolls back both payment and grant on storage failure", () => {
            var p=store.ProfileFor("shop-rollback");var before=store.Wallet(p.Id);string state=JsonSerializer.Serialize(p.State);
            using var db=new Database(store.DbPath);
            db.Query("CREATE TRIGGER shop_failure BEFORE INSERT ON local_inventory WHEN NEW.item_code=100040 BEGIN SELECT RAISE(ABORT,'shop fixture'); END");
            bool failed=false;try{store.Buy(p.Id,Join(U32(1),U32(100040)));}catch(IOException){failed=true;}
            Require(failed && store.Wallet(p.Id)==before && JsonSerializer.Serialize(store.StateFor(p.Id))==state,"partial purchase commit");
            db.Query("DROP TRIGGER shop_failure");
        });
        test("Every listed product can be purchased; delisted definitions remain compatible", () => {
            var p=store.ProfileFor("shop-all-products");FundShopFixture(store,p.Id);
            foreach(var row in store.ShopProducts) {
                var result=store.Buy(p.Id,Join(U32(1),U32(row.Code)));
                Require(result.Status is 0 or 4,"unavailable product "+row.Code);
                if(!store.Packages.ContainsKey(row.Code)) Require(result.State.items.Any(i=>i.code==row.Code),"purchase missing inventory");
            }
            Require(new Inventory(root,store.DbPath).ProfileFor(p.Account).State.items.Count==588,"catalogue reconnect coverage");
        });
        test("Concurrent duplicate purchases charge exactly once", () => {
            var p=store.ProfileFor("shop-concurrent");var before=store.Wallet(p.Id);var offer=store.Offer(store.Catalogue[100040]);
            var statuses=new int[2];Parallel.For(0,2,i=>statuses[i]=new Inventory(root,store.DbPath).Buy(p.Id,Join(U32(1),U32(100040))).Status);
            Require(statuses.Order().SequenceEqual(new[]{0,4}),"concurrent result");
            Require(store.Wallet(p.Id)==before with { Bp=before.Bp-offer.Price },"concurrent double charge");
        });
        return samples;
    }
}
