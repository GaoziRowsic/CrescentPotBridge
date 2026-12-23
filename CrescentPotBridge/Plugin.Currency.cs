using System.Numerics;
using CrescentPotBridge.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.IoC;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using SheetItem = Lumina.Excel.Sheets.Item;
using SpecialShop = Lumina.Excel.Sheets.SpecialShop;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    [PluginService] internal static IDataManager GameData {get;private set;}=null!;
    private IReadOnlyList<CurrencyGood> purchaseCatalog=[];
    private PurchaseInventory purchaseDisplay=PurchaseInventory.Missing;
    private double nextCurrencyRead;
    private string purchaseCatalogDetail="等待读取游戏商店数据。";

    public IReadOnlyList<CurrencyGood> ReadPurchaseCatalog()
    {
        if(purchaseCatalog.Count!=0)return purchaseCatalog;
        var goods=new List<CurrencyGood>();
        try
        {
            var shops=GameData.GetExcelSheet<SpecialShop>();
            var items=GameData.GetExcelSheet<SheetItem>();
            foreach(var profile in CurrencyProfile.All)
            foreach(var shopId in profile.Shops)
            {
                if(shops.GetRowOrDefault(shopId) is not {} shop)continue;
                for(var row=0;row<shop.Item.Count;row++)
                {
                    var entry=shop.Item[row];
                    var costs=entry.ItemCosts.Where(c=>c.CurrencyCost>0).ToArray();
                    var rewards=entry.ReceiveItems.Where(r=>r.Item.RowId!=0 && r.ReceiveCount>0).ToArray();
                    // Mixed currencies, collectability and multiple rewards require a different receipt contract.
                    if(costs.Length!=1 || rewards.Length!=1 || costs[0].ItemCost.RowId!=profile.ItemId ||
                       costs[0].CollectabilityCost!=0 || costs[0].CostType!=0 || costs[0].CurrencyCost>int.MaxValue)continue;
                    var reward=rewards[0];
                    if(reward.ReceiveCount>int.MaxValue || items.GetRowOrDefault(reward.Item.RowId) is not {} item || item.StackSize>int.MaxValue)continue;
                    var good=new CurrencyGood(profile.Wallet,shopId,row,item.RowId,item.Name.ExtractText(),(int)costs[0].CurrencyCost,
                        (int)reward.ReceiveCount,(int)item.StackSize,reward.ReceiveHq,item.IsUnique);
                    if(good.Valid)goods.Add(good);
                }
            }
            purchaseCatalog=goods.ToArray();
            purchaseCatalogDetail=$"已从本机游戏数据读取{goods.Count}项单币种兑换商品，价格与数量以实际商店再次核对。";
        }
        catch(Exception ex){purchaseCatalogDetail="商品目录读取失败，"+ex.GetType().Name;}
        return purchaseCatalog;
    }

    public unsafe PurchaseInventory ReadPurchaseInventory()
    {
        if(!Client.IsLoggedIn || !Player.IsLoaded || Objects.LocalPlayer==null ||
           Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return PurchaseInventory.Missing;
        var manager=InventoryManager.Instance();
        if(manager==null)return PurchaseInventory.Missing;
        var stacks=new List<PurchaseStack>();var empty=0;
        foreach(var type in new[]{InventoryType.Inventory1,InventoryType.Inventory2,InventoryType.Inventory3,InventoryType.Inventory4})
        {
            var container=manager->GetInventoryContainer(type);
            if(container==null || !container->IsLoaded || container->Size is <1 or >140)return PurchaseInventory.Missing;
            for(var slot=0;slot<container->Size;slot++)
            {
                var item=container->GetInventorySlot(slot);
                if(item==null)return PurchaseInventory.Missing;
                if(item->IsEmpty()){empty++;continue;}
                stacks.Add(new(item->GetBaseItemId(),item->IsHighQuality(),(int)Math.Min(int.MaxValue,item->GetQuantity())));
            }
        }
        var balances=CurrencyProfile.All.ToDictionary(p=>p.Wallet,p=>manager->GetInventoryItemCount(p.ItemId,false,false,false));
        var held=ReadPurchaseCatalog().SelectMany(g=>g.Unique?new[]{(g.ItemId,HighQuality:false),(g.ItemId,HighQuality:true)}:new[]{(g.ItemId,g.HighQuality)}).Distinct()
            .ToDictionary(k=>k,k=>manager->GetInventoryItemCount(k.ItemId,k.HighQuality,true,true));
        return new(true,balances,stacks,empty,$"已读取四种钱币，普通背包空格{empty}。") {HeldCounts=held};
    }
    private void RefreshCurrencyDisplay(double now)
    {
        if(now<nextCurrencyRead)return;
        nextCurrencyRead=now+2;
        try{purchaseDisplay=ReadPurchaseInventory();_=ReadPurchaseCatalog();}
        catch(Exception ex){purchaseDisplay=PurchaseInventory.Missing with {Detail="货币读取异常，"+ex.GetType().Name};}
    }
}
