using System.Numerics;

namespace CrescentPotBridge.Core;

public enum CurrencyWallet { SouthSilver, SouthGold, NorthSilver, NorthGold }
public enum CurrencyQuantityMode { PerBatch, TargetOwned }
public sealed class CurrencyItemRule
{
    public bool Enabled {get;set;}
    public CurrencyQuantityMode Mode {get;set;}
    public int Quantity {get;set;}=1;
    public int Priority {get;set;}
}
public sealed class CurrencyWalletRule
{
    public bool Enabled {get;set;}=true;
    public int Threshold {get;set;}=9000;
    public int Reserve {get;set;}
    public Dictionary<string,CurrencyItemRule> Items {get;set;}=[];
}
public sealed class CurrencyPurchaseSettings
{
    public bool Enabled {get;set;}
    public Dictionary<CurrencyWallet,CurrencyWalletRule> Wallets {get;set;}=[];
    public CurrencyWalletRule For(CurrencyWallet wallet)
    {
        Wallets??=[];
        if(!Wallets.TryGetValue(wallet,out var rule) || rule==null)Wallets[wallet]=rule=new();
        rule.Items??=[];
        return rule;
    }
    public CurrencyPurchaseSettings Copy()=>new()
    {
        Enabled=Enabled,
        Wallets=(Wallets??[]).Where(p=>Enum.IsDefined(p.Key) && p.Value!=null).ToDictionary(p=>p.Key,p=>new CurrencyWalletRule
        {
            Enabled=p.Value.Enabled,Threshold=Math.Clamp(p.Value.Threshold,1,9999),Reserve=Math.Clamp(p.Value.Reserve,0,9999),
            Items=(p.Value.Items??[]).Where(i=>i.Value!=null).ToDictionary(i=>i.Key,i=>new CurrencyItemRule
            {Enabled=i.Value.Enabled,Mode=i.Value.Mode,Quantity=Math.Clamp(i.Value.Quantity,0,9999),Priority=Math.Clamp(i.Value.Priority,0,999)})
        })
    };
}
public sealed record CurrencyProfile(CurrencyWallet Wallet,EntryIsland Island,uint Territory,uint ItemId,string Name,uint[] Shops)
{
    // Game data IDs cross-checked against OCNFarmer 2.8.2.0. Goods/prices are read from the installed game sheets.
    public static readonly CurrencyProfile[] All=
    [
        new(CurrencyWallet.SouthSilver,EntryIsland.South,1252,45043,"十二城邦银币",[1770927,1770928,1770929,1770946]),
        new(CurrencyWallet.SouthGold,EntryIsland.South,1252,45044,"十二城邦金币",[1770930,1770931,1770947]),
        new(CurrencyWallet.NorthSilver,EntryIsland.North,1346,51975,"十二城邦白银币",[1771027,1771028]),
        new(CurrencyWallet.NorthGold,EntryIsland.North,1346,51976,"十二城邦白金币",[1771029])
    ];
    public static CurrencyProfile Get(CurrencyWallet wallet)=>All.Single(p=>p.Wallet==wallet);
    public static Vector3 Camp(EntryIsland island)=>island==EntryIsland.North?new(882,258.5f,882):new(834,73,-696);
}
public sealed record CurrencyGood(CurrencyWallet Wallet,uint ShopId,int RowIndex,uint ItemId,string Name,int Cost,
    int ReceiveCount,int StackSize,bool HighQuality,bool Unique)
{
    public string Key=>$"{ShopId}/{RowIndex}/{ItemId}/{(HighQuality?1:0)}";
    public bool Valid=>Enum.IsDefined(Wallet) && CurrencyProfile.Get(Wallet).Shops.Contains(ShopId) &&
        RowIndex>=0 && ItemId>0 && Name.Length>0 && Cost>0 && ReceiveCount>0 && StackSize>0 && ReceiveCount<=StackSize;
}
public sealed record PurchaseStack(uint ItemId,bool HighQuality,int Count);
public sealed record PurchaseInventory(bool Available,IReadOnlyDictionary<CurrencyWallet,int> Balances,
    IReadOnlyList<PurchaseStack> Stacks,int EmptySlots,string Detail="")
{
    // Bag stacks measure capacity; held counts additionally cover equipped gear
    // and the armoury, where the game can place purchased equipment automatically.
    public IReadOnlyDictionary<(uint ItemId,bool HighQuality),int>? HeldCounts {get;init;}
    public static readonly PurchaseInventory Missing=new(false,new Dictionary<CurrencyWallet,int>(),[],0,"背包尚未加载");
    public int Balance(CurrencyWallet wallet)=>Balances.GetValueOrDefault(wallet,-1);
    public int Owned(CurrencyGood good)=>HeldCounts!=null && HeldCounts.TryGetValue((good.ItemId,good.HighQuality),out var held)?Math.Max(0,held):
        (int)Math.Min(int.MaxValue,Stacks.Where(s=>s.ItemId==good.ItemId && s.HighQuality==good.HighQuality).Sum(s=>(long)Math.Max(0,s.Count)));
}
public sealed record CurrencyOrder(CurrencyGood Good,int Trades,int Reserve,int TargetOwned);

public static class CurrencyPurchasePlan
{
    private sealed class Capacity(PurchaseInventory bag)
    {
        private int empty=Math.Max(0,bag.EmptySlots);
        private readonly Dictionary<(uint,bool),long> space=[];
        public long Remaining(CurrencyGood good)
        {
            var key=(good.ItemId,good.HighQuality);
            if(!space.TryGetValue(key,out var slots))space[key]=slots=bag.Stacks.Where(s=>s.ItemId==good.ItemId && s.HighQuality==good.HighQuality)
                .Sum(s=>(long)Math.Max(0,good.StackSize-s.Count));
            return slots+(long)empty*good.StackSize;
        }
        public void Take(CurrencyGood good,long count)
        {
            var key=(good.ItemId,good.HighQuality);_=Remaining(good);
            var existing=space[key];
            if(count<=existing){space[key]=existing-count;return;}
            count-=existing;
            var needed=(int)((count+good.StackSize-1)/good.StackSize);
            empty-=needed;space[key]=(long)needed*good.StackSize-count;
        }
    }
    public static int Limit(CurrencyGood good,int requested,int balance,int reserve,int owned,int target,long capacity)
    {
        if(!good.Valid || balance<0 || reserve<0 || requested<=0 || capacity<0)return 0;
        long n=Math.Min(requested,Math.Max(0L,(long)balance-reserve)/good.Cost);
        n=Math.Min(n,capacity/good.ReceiveCount);
        if(good.Unique)n=Math.Min(n,owned==0?1L/good.ReceiveCount:0);
        if(target>=0)n=Math.Min(n,Math.Max(0L,(long)target-owned)/good.ReceiveCount);
        return (int)Math.Clamp(n,0,9999);
    }
    public static IReadOnlyList<CurrencyOrder> Build(EntryIsland island,CurrencyPurchaseSettings settings,
        IReadOnlyList<CurrencyGood> goods,PurchaseInventory inventory,ISet<CurrencyWallet>? excluded=null)
    {
        if(!settings.Enabled || !inventory.Available)return [];
        var capacity=new Capacity(inventory);var orders=new List<CurrencyOrder>();
        var budgets=CurrencyProfile.All.ToDictionary(p=>p.Wallet,p=>inventory.Balance(p.Wallet));
        var reservedOwned=new Dictionary<(uint,bool),int>();
        var eligible=goods.Where(g=>g.Valid && CurrencyProfile.Get(g.Wallet).Island==island && !(excluded?.Contains(g.Wallet)??false))
            .Where(g=>settings.Wallets.TryGetValue(g.Wallet,out var w) && w.Enabled && inventory.Balance(g.Wallet)>=w.Threshold &&
                w.Items.TryGetValue(g.Key,out var i) && i.Enabled && i.Quantity>0 && Enum.IsDefined(i.Mode))
            .OrderByDescending(g=>settings.Wallets[g.Wallet].Items[g.Key].Priority).ThenBy(g=>g.Wallet).ThenBy(g=>g.Key,StringComparer.Ordinal);
        foreach(var g in eligible)
        {
            if(g.Unique && (inventory.Stacks.Any(s=>s.ItemId==g.ItemId && s.Count>0) ||
                inventory.HeldCounts?.Any(p=>p.Key.ItemId==g.ItemId && p.Value>0)==true ||
                reservedOwned.Any(p=>p.Key.Item1==g.ItemId && p.Value>0)))continue;
            var wallet=settings.Wallets[g.Wallet];var rule=wallet.Items[g.Key];
            var key=(g.ItemId,g.HighQuality);var owned=inventory.Owned(g)+reservedOwned.GetValueOrDefault(key);
            int target=rule.Mode==CurrencyQuantityMode.TargetOwned?Math.Clamp(rule.Quantity,0,9999):-1;
            int count=Limit(g,Math.Clamp(rule.Quantity,0,9999),budgets[g.Wallet],wallet.Reserve,owned,target,capacity.Remaining(g));
            if(count<=0)continue;
            orders.Add(new(g,count,wallet.Reserve,target));
            budgets[g.Wallet]-=count*g.Cost;capacity.Take(g,(long)count*g.ReceiveCount);
            reservedOwned[key]=reservedOwned.GetValueOrDefault(key)+count*g.ReceiveCount;
        }
        return orders;
    }
    public static bool Receipt(CurrencyOrder order,int trades,int coinsBefore,int itemsBefore,PurchaseInventory after)=>
        after.Available && trades>0 && after.Balance(order.Good.Wallet)>=0 &&
        (long)after.Balance(order.Good.Wallet)<=coinsBefore-(long)order.Good.Cost*trades &&
        (long)after.Owned(order.Good)>=itemsBefore+(long)order.Good.ReceiveCount*trades;
}

public sealed record CurrencyShopObservation(bool Ready,bool Pending,bool ForeignDialog,string Detail,bool Failed=false);
public interface ICurrencyPurchaseHost
{
    bool CurrencyCleanupReady=>true;
    bool CurrencyTaskPending=>false;
    string CurrencyBackendDetail=>"";
    PurchaseInventory ReadPurchaseInventory()=>PurchaseInventory.Missing;
    IReadOnlyList<CurrencyGood> ReadPurchaseCatalog()=>[];
    bool RequestCurrencyReturn(EntryIsland island,out string detail){detail="亚返回接口未就绪";return false;}
    bool ConfirmCurrencyReturn(EntryIsland island)=>false;
    bool BeginCurrencyShop(CurrencyGood good,out string detail){detail="兑换接口未就绪";return false;}
    CurrencyShopObservation ReadCurrencyShop(CurrencyGood good)=>new(false,false,false,"兑换接口未就绪");
    bool SubmitCurrencyPurchase(CurrencyGood good,int trades,out string detail){detail="兑换接口未就绪";return false;}
    void DriveCurrencyConfirmation(CurrencyGood good,int trades){}
    void CurrencyReceiptVerified(){}
    void EndCurrencyShop(){}
}
