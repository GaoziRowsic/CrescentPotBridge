using System.Numerics;
using System.Runtime.InteropServices;
using CrescentPotBridge.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Packets.Upstream;
using OmenTools.OmenService;
using OmenTools.OmenService.Abstractions;
using SpecialShop=Lumina.Excel.Sheets.SpecialShop;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    private NativeCurrencyShop? nativeCurrency;
    private bool currencyServicesOwned;
    private string lastNativeCurrencyDetail="";
    private double currencyDisposeDeadline;
    private NativeCurrencyShop NativeCurrency=>nativeCurrency??=new(new NativeCurrencyApi(this));
    private static readonly string[] CurrencyShopWindows=["Shop","ShopExchangeCurrency","ShopExchangeItem"];
    private static readonly string[] CurrencyTransactionWindows=["ShopExchangeCurrencyDialog","ShopExchangeItemDialog","SelectYesno"];
    private unsafe AtkUnitBase* CurrencyAddon(string name)=>GameGui.GetAddonByName<AtkUnitBase>(name,1);
    private unsafe bool CurrencyVisible(string name){var addon=CurrencyAddon(name);return addon!=null && addon->IsVisible;}
    private unsafe bool CurrencyWindowsClear()
    {
        var agent=AgentShop.Instance();
        return (agent==null || !agent->IsAgentActive()) &&
            !CurrencyShopWindows.Concat(CurrencyTransactionWindows).Concat(["SelectString","SelectIconString","Talk"]).Any(CurrencyVisible) &&
            !Conditions[ConditionFlag.OccupiedInEvent];
    }
    private void InitCurrencyServices()
    {
        if(currencyServicesOwned)return;
        // Use our bundled library's own load context. Only enable the event
        // transport service; no unrelated OmenTools automation or network clock.
        try
        {
            DService.Init(Pi,()=>
            {
                var options=new DServiceInitOptions();
                var disable=typeof(DServiceInitOptions).GetMethods().Single(m=>m.Name=="Disable" && m.IsGenericMethodDefinition);
                foreach(var type in typeof(DService).Assembly.GetTypes())
                    if(!type.IsAbstract && !type.ContainsGenericParameters && typeof(OmenServiceBase).IsAssignableFrom(type) && type!=typeof(GamePacketManager))
                        disable.MakeGenericMethod(type).Invoke(options,null);
                return options;
            });
            currencyServicesOwned=true;
        }
        catch{if(DService.IsInitialized)DService.Uninit();throw;}
    }
    public bool CurrencyCleanupReady=>nativeCurrency?.Busy!=true && CurrencyWindowsClear();
    public bool CurrencyTaskPending=>nativeCurrency?.Busy==true;
    public string CurrencyBackendDetail=>nativeCurrency?.Detail??"购买执行：原生兑换商店；按商店事件区分四种钱币。";
    public bool BeginCurrencyShop(CurrencyGood good,out string detail)
    {
        detail="兑换前置条件不满足，等待角色、营地或外部任务就绪。";
        if(!CurrencyCleanupReady || !FreeForAction() || NavigationBusy || TravelBusy || Conditions[ConditionFlag.Mounted] ||
           Client.TerritoryType!=CurrencyProfile.Get(good.Wallet).Territory || Objects.LocalPlayer is not {} player ||
           player.StatusList.Any(s=>s.StatusId==1531) || Vector3.Distance(player.Position,CurrencyProfile.Camp(CurrencyProfile.Get(good.Wallet).Island))>15)
            return false;
        return NativeCurrency.Begin(good,Now,out detail);
    }
    public CurrencyShopObservation ReadCurrencyShop(CurrencyGood good)=>NativeCurrency.Observe(good);
    public bool SubmitCurrencyPurchase(CurrencyGood good,int trades,out string detail)=>NativeCurrency.Submit(good,trades,out detail);
    public void DriveCurrencyConfirmation(CurrencyGood good,int trades)=>nativeCurrency?.Confirm(good,trades);
    public void CurrencyReceiptVerified()=>nativeCurrency?.ReceiptVerified();
    public void EndCurrencyShop()=>nativeCurrency?.Close();
    private void PollCurrencyService(double now)
    {
        if(nativeCurrency==null)return;
        nativeCurrency.Tick(now);
        if(lastNativeCurrencyDetail!=nativeCurrency.Detail)
        {lastNativeCurrencyDetail=nativeCurrency.Detail;WriteLog("SHOP",lastNativeCurrencyDetail);}
    }
    private void DisposeCurrencyServices()
    {
        EndCurrencyShop();PollCurrencyService(Now);
        if(nativeCurrency?.Busy==true)
        {
            currencyDisposeDeadline=Now+20;
            Framework.Update+=FinishDisposedCurrency;
            Log.Warning("卸载时保留短时原生商店收尾，仅清理助手自己的商店事件。");
        }
        else UninitCurrencyServices();
    }
    private void UninitCurrencyServices()
    {
        if(!currencyServicesOwned)return;
        currencyServicesOwned=false;
        try{DService.Uninit();}catch(Exception ex){Log.Warning(ex,"原生兑换服务卸载异常。");}
    }
    private void FinishDisposedCurrency(Dalamud.Plugin.Services.IFramework _)
    {
        try{PollCurrencyService(Now);}catch(Exception ex){Log.Warning(ex,"卸载时原生兑换收尾异常。");}
        if(nativeCurrency?.Busy!=true || Now>=currencyDisposeDeadline)
        {
            Framework.Update-=FinishDisposedCurrency;
            if(nativeCurrency?.Busy==true)Log.Warning("卸载时原生商店收尾未确认："+nativeCurrency.Detail);
            UninitCurrencyServices();
        }
    }

    private sealed class NativeCurrencyApi(Plugin owner):INativeCurrencyApi
    {
        private static unsafe uint CurrentEvent()
        {
            var events=EventFramework.Instance();if(events==null)return 0;
            var first=events->EventState1.EventId.Id;var second=events->EventState2.EventId.Id;
            if(CurrencyProfile.All.Any(p=>p.Shops.Contains(first)))return first;
            if(CurrencyProfile.All.Any(p=>p.Shops.Contains(second)))return second;
            return Conditions[ConditionFlag.OccupiedInEvent]?(first!=0?first:second):0;
        }
        private static bool CatalogMatches(CurrencyGood good)
        {
            if(!good.Valid)return false;
            var shop=GameData.GetExcelSheet<SpecialShop>().GetRowOrDefault(good.ShopId);
            if(shop is not {} sheet || good.RowIndex>=sheet.Item.Count)return false;
            var row=sheet.Item[good.RowIndex];
            var costs=row.ItemCosts.Where(c=>c.CurrencyCost>0).ToArray();
            var rewards=row.ReceiveItems.Where(r=>r.ReceiveCount>0 && r.Item.RowId>0).ToArray();
            return costs.Length==1 && rewards.Length==1 && costs[0].ItemCost.RowId==CurrencyProfile.Get(good.Wallet).ItemId &&
                costs[0].CurrencyCost==good.Cost && costs[0].CostType==0 && costs[0].CollectabilityCost==0 &&
                rewards[0].Item.RowId==good.ItemId && rewards[0].ReceiveHq==good.HighQuality && rewards[0].ReceiveCount==good.ReceiveCount;
        }
        private static unsafe string ReadUtf8(ref Utf8String text)
        {
            var span=text.AsSpan();
            if(span.IsEmpty)return "";
            try{return SeString.Parse(span).TextValue;}
            catch{return text.ToString();}
        }
        private static unsafe string ReadAtkString(AtkValue value)
        {
            var baseType=value.Type & AtkValueType.TypeMask;
            if(baseType is AtkValueType.String or AtkValueType.ConstString)
            {
                if(value.String.Value==null)return "";
                try{return MemoryHelper.ReadSeStringNullTerminated((nint)value.String.Value).TextValue;}
                catch{return value.String.ToString();}
            }
            if(baseType==AtkValueType.WideString && value.WideString!=null)
                return Marshal.PtrToStringUni((nint)value.WideString)??"";
            return "";
        }
        private static unsafe bool TryReadAtkUInt(AtkValue value,out uint result)
        {
            result=0;
            var baseType=value.Type & AtkValueType.TypeMask;
            if(baseType==AtkValueType.Int && value.Int>0){result=(uint)value.Int;return true;}
            if(baseType==AtkValueType.UInt && value.UInt>0){result=value.UInt;return true;}
            if(baseType==AtkValueType.Int64 && value.Int64 is >0 and <=uint.MaxValue){result=(uint)value.Int64;return true;}
            if(baseType==AtkValueType.UInt64 && value.UInt64 is >0 and <=uint.MaxValue){result=(uint)value.UInt64;return true;}
            return false;
        }
        private static unsafe CurrencyConfirmationSnapshot ReadConfirmation(AddonSelectYesno* confirmation,ushort shopWindowId,uint agentDialogAddonId)
        {
            if(confirmation==null || !confirmation->AtkUnitBase.IsVisible)
                return new(){Visible=false};
            var unit=&confirmation->AtkUnitBase;
            var windowId=unit->Id;
            var parentId=unit->ParentId;
            var hostId=unit->HostId;
            var linked=(agentDialogAddonId!=0 && agentDialogAddonId==windowId) ||
                (shopWindowId!=0 && (parentId==shopWindowId || hostId==shopWindowId));
            var ready=unit->IsReady;
            var yesEnabled=confirmation->YesButton!=null && confirmation->YesButton->IsEnabled;
            var nodesLoaded=unit->UldManager.LoadedState==AtkLoadState.Loaded &&
                unit->UldManager.NodeList!=null && unit->UldManager.NodeListCount>0;

            var prompt=confirmation->PromptText!=null?ReadUtf8(ref confirmation->PromptText->NodeText):"";
            if(prompt.Length==0 && unit->AtkValues!=null && unit->AtkValuesCount>=1 && confirmation->StandardTypedAtkValues!=null)
                prompt=ReadAtkString(confirmation->StandardTypedAtkValues->PromptText);

            uint collectibleItemId=0,iconId=0;
            var collectibleItemName="";
            if(confirmation->CollectibleAtkValuesAvailable && unit->AtkValues!=null && unit->AtkValuesCount>=16 && confirmation->CollectibleTypedAtkValues!=null)
            {
                var typed=confirmation->CollectibleTypedAtkValues;
                if(TryReadAtkUInt(typed->ItemId,out var cid))collectibleItemId=cid;
                if(TryReadAtkUInt(typed->IconId,out var iid))iconId=iid;
                collectibleItemName=ReadAtkString(typed->ItemName);
            }

            // Collect type-checked non-button string AtkValues (skip indices 0..3: StandardAtkValues PromptText/Button1-3)
            var atkStrings=new List<string>();
            if(unit->AtkValues!=null && unit->AtkValuesCount>4)
            {
                var limit=Math.Min((int)unit->AtkValuesCount,32);
                for(var i=4;i<limit;i++)
                {
                    var s=ReadAtkString(unit->AtkValues[i]).Trim();
                    if(s.Length>0 && !atkStrings.Contains(s))atkStrings.Add(s);
                }
            }

            // Exclude known button/checkbox/window chrome components so only content/item-box nodes are collected.
            var excludedComponents=new HashSet<nint>();
            void Exclude(void* ptr){if(ptr!=null)excludedComponents.Add((nint)ptr);}
            Exclude(confirmation->YesButton);
            Exclude(confirmation->NoButton);
            Exclude(confirmation->AtkComponentButton238);
            Exclude(confirmation->AtkComponentButton260);
            Exclude(confirmation->AtkComponentButton268);
            Exclude(confirmation->AtkComponentButton270);
            Exclude(confirmation->AtkComponentHoldButton278);
            Exclude(confirmation->AtkComponentHoldButton280);
            Exclude(confirmation->AtkComponentHoldButton288);
            Exclude(confirmation->ConfirmCheckBox);
            if(unit->WindowNode!=null)
            {
                Exclude(unit->WindowNode);
                Exclude(unit->WindowNode->Component);
            }

            var itemTexts=new List<string>();
            var quantityTexts=new List<string>();
            var visited=new HashSet<nint>();
            var promptPtr=(nint)confirmation->PromptText;

            void CollectIcon(AtkComponentIcon* icon)
            {
                if(icon==null)return;
                if(iconId==0 && icon->IconId!=0)iconId=icon->IconId;
                if(icon->QuantityText!=null && icon->QuantityText->AtkResNode.IsVisible())
                {
                    var q=ReadUtf8(ref icon->QuantityText->NodeText).Trim();
                    if(q.Length>0 && !quantityTexts.Contains(q))quantityTexts.Add(q);
                }
            }

            void WalkUld(ref AtkUldManager uld,int depth,bool inIcon)
            {
                if(depth>4 || uld.NodeList==null || uld.NodeListCount==0 || visited.Count>=128)return;
                var count=Math.Min((int)uld.NodeListCount,128);
                for(var i=0;i<count && visited.Count<128;i++)
                {
                    var node=uld.NodeList[i];
                    if(node==null || !visited.Add((nint)node))continue;
                    if((nint)node==promptPtr || excludedComponents.Contains((nint)node))continue;
                    if(!node->IsVisible())continue;

                    var textNode=node->GetAsAtkTextNode();
                    if(textNode!=null)
                    {
                        var text=ReadUtf8(ref textNode->NodeText).Trim();
                        if(text.Length>0)
                        {
                            var target=inIcon?quantityTexts:itemTexts;
                            if(!target.Contains(text))target.Add(text);
                        }
                        continue;
                    }
                    var counterNode=node->GetAsAtkCounterNode();
                    if(counterNode!=null)
                    {
                        var text=ReadUtf8(ref counterNode->NodeText).Trim();
                        if(text.Length>0 && !quantityTexts.Contains(text))quantityTexts.Add(text);
                        continue;
                    }
                    if(node->GetAsAtkComponentButton()!=null || node->GetAsAtkComponentHoldButton()!=null ||
                       node->GetAsAtkComponentCheckBox()!=null || node->GetAsAtkComponentWindow()!=null)continue;

                    var icon=node->GetAsAtkComponentIcon();
                    if(icon!=null)
                    {
                        CollectIcon(icon);
                        WalkUld(ref icon->AtkComponentBase.UldManager,depth+1,true);
                        continue;
                    }
                    var dragDrop=node->GetAsAtkComponentDragDrop();
                    if(dragDrop!=null)
                    {
                        if(dragDrop->AtkComponentIcon!=null)CollectIcon(dragDrop->AtkComponentIcon);
                        WalkUld(ref dragDrop->AtkComponentBase.UldManager,depth+1,true);
                        continue;
                    }
                    var compNode=node->GetAsAtkComponentNode();
                    if(compNode!=null && compNode->Component!=null && !excludedComponents.Contains((nint)compNode->Component))
                        WalkUld(ref compNode->Component->UldManager,depth+1,inIcon);
                }
            }

            if(nodesLoaded)WalkUld(ref unit->UldManager,0,false);

            return new()
            {
                Visible=true,
                Ready=ready,
                YesEnabled=yesEnabled,
                WindowId=windowId,
                ParentId=parentId,
                HostId=hostId,
                LinkedToShop=linked,
                NodesLoaded=nodesLoaded,
                PromptText=prompt,
                ItemTexts=itemTexts.ToArray(),
                QuantityTexts=quantityTexts.ToArray(),
                CollectibleItemId=collectibleItemId,
                CollectibleItemName=collectibleItemName,
                AtkStrings=atkStrings.ToArray(),
                IconId=iconId
            };
        }
        public unsafe NativeShopSnapshot Read(CurrencyGood good)
        {
            var agent=AgentShop.Instance();var player=Objects.LocalPlayer;
            var available=Client.IsLoggedIn && Player.IsLoaded && player!=null &&
                !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51];
            var active=agent!=null && agent->IsAgentActive();
            var sane=active && agent->ItemReceiveCount is >0 and <=500 && agent->ItemReceive!=null;
            var items=sane?agent->ItemReceiveSpan.ToArray().Select(i=>i.ItemId).ToArray():[];
            AtkUnitBase* shopWindow=null;
            foreach(var name in CurrencyShopWindows){var addon=owner.CurrencyAddon(name);if(addon!=null && addon->IsVisible){shopWindow=addon;break;}}
            var shopWindowId=shopWindow==null?(ushort)0:shopWindow->Id;
            var dialogAddonId=agent==null?0u:agent->DialogAddonId;
            var confirmation=GameGui.GetAddonByName<AddonSelectYesno>("SelectYesno",1);
            var confirmSnapshot=ReadConfirmation(confirmation,shopWindowId,dialogAddonId);
            uint[]? rows=null;var pending=false;
            var events=EventFramework.Instance();
            if(events!=null)
            {
                var handler=(SpecialShopEventHandler*)events->GetEventHandlerById(good.ShopId);
                if(handler!=null && handler->GetEventId().Id==good.ShopId)
                {
                    pending=handler->WaitingForTransactionToFinish;
                    if(handler->VisibleItems.Count is >0 and <=500)rows=handler->VisibleItems.ToArray();
                }
            }
            var current=CurrentEvent();
            var sheet=GameData.GetExcelSheet<SpecialShop>().GetRowOrDefault(good.ShopId);
            var variants=sheet is {} original && original.Item.Count(row=>row.ReceiveItems.Any(r=>r.Item.RowId==good.ItemId && r.ReceiveHq==good.HighQuality && r.ReceiveCount>0))>1;
            var quantity=owner.CurrencyVisible("ShopExchangeCurrencyDialog") || owner.CurrencyVisible("ShopExchangeItemDialog");
            var quantityWindow=owner.CurrencyAddon("ShopExchangeCurrencyDialog");
            var quantityReady=quantityWindow!=null && quantityWindow->IsVisible && quantityWindow->IsReady;
            var externalNonShop=owner.CurrencyVisible("SelectString") || owner.CurrencyVisible("SelectIconString") || owner.CurrencyVisible("Talk");
            var free=available && player is {CurrentHp:>0,IsCasting:false} && !Conditions[ConditionFlag.InCombat] &&
                !player.StatusList.Any(s=>s.StatusId==1531) && !owner.NavigationBusy && !owner.TravelBusy &&
                Vector3.Distance(player.Position,CurrencyProfile.Camp(CurrencyProfile.Get(good.Wallet).Island))<=15;
            var detail=$"requested={good.ShopId}, observed={current}, agent={active}, receiver={(agent==null?0:(nint)agent->EventReceiver):X}, shopWin={shopWindowId}, dialogAddon={dialogAddonId}, selected={(agent==null?-1:agent->SelectedItemIndex)}, items={items.Length}, visibleRows={rows?.Length??-1}, occupied={Conditions[ConditionFlag.OccupiedInEvent]}";
            return new()
            {
                Character=Player.ContentId,Territory=Client.TerritoryType,Available=available,CanBuy=free,WindowsClear=owner.CurrencyWindowsClear(),
                CatalogMatches=CatalogMatches(good),AgentActive=active,Receiver=agent==null?0:(nint)agent->EventReceiver,ActiveEvent=current,
                Items=items,VisibleRows=rows,RequireRowMapping=variants,WindowId=shopWindowId,WindowAddress=(nint)shopWindow,
                DialogAddonId=dialogAddonId,SelectedIndex=agent==null?-1:agent->SelectedItemIndex,
                TransactionPending=pending,QuantityDialog=quantity,QuantityReady=quantityReady,
                Confirmation=confirmSnapshot.Visible,ConfirmationReady=confirmSnapshot.Ready && confirmSnapshot.YesEnabled,
                ExternalNonShopDialog=externalNonShop,ConfirmationDialog=confirmSnapshot,Detail=detail
            };
        }
        public unsafe void Start(CurrencyGood good)
        {
            owner.InitCurrencyServices();
            var player=FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
            if(player==null || player->EntityId==0)throw new InvalidOperationException("角色实体尚未加载");
            new EventStartPackt(player->EntityId,good.ShopId,0,0).Send();
            owner.WriteLog("SHOP",$"EventStart event={good.ShopId}, currency={CurrencyProfile.Get(good.Wallet).ItemId}, item={good.ItemId}, row={good.RowIndex}");
        }
        public unsafe void Buy(int index,int trades)
        {
            AgentExtension.SendEvent(AgentId.Shop,1,0,index,trades,0);
        }
        public unsafe void ConfirmQuantity(int trades)
        {
            var dialog=owner.CurrencyAddon("ShopExchangeCurrencyDialog");
            if(dialog==null || !dialog->IsVisible || !dialog->IsReady)throw new InvalidOperationException("数量窗口尚未就绪");
            var args=stackalloc AtkValue[2];args[0]=default;args[0].Type=AtkValueType.Int;
            args[1]=default;args[1].Type=AtkValueType.Int;args[1].Int=trades;
            dialog->FireCallback(2,args);owner.WriteLog("SHOP",$"确认本次兑换数量 {trades}");
        }
        public unsafe void ConfirmPurchase()
        {
            var confirm=GameGui.GetAddonByName<AddonSelectYesno>("SelectYesno",1);
            if(confirm==null || !confirm->AtkUnitBase.IsVisible || !confirm->AtkUnitBase.IsReady || confirm->YesButton==null || !confirm->YesButton->IsEnabled)
                throw new InvalidOperationException("购买确认窗口尚未就绪");
            confirm->AtkUnitBase.FireCallbackInt(0);owner.WriteLog("SHOP","确认本次原生兑换，等待读取钱币与物品变化。");
        }
        public unsafe void Close(CurrencyGood good,NativeShopSnapshot state,bool ownAgent,bool ownWindow,bool ownEvent,bool completeEvent,bool ownConfirmation=false)
        {
            if(!state.Available || state.Territory!=CurrencyProfile.Get(good.Wallet).Territory ||
               state.ActiveEvent!=0 && state.ActiveEvent!=good.ShopId)return;
            foreach(var name in CurrencyTransactionWindows)
            {
                var child=owner.CurrencyAddon(name);if(child==null || !child->IsVisible)continue;
                var linked=ownWindow && (child->ParentId==state.WindowId || child->HostId==state.WindowId) ||
                    (ownAgent && state.DialogAddonId!=0 && child->Id==state.DialogAddonId);
                if(name=="SelectYesno")
                {
                    if(!ownConfirmation)return;
                    if(child->IsReady)child->FireCallbackInt(1);
                }
                else
                {
                    if(!ownAgent && !linked)return;
                    child->Close(true);
                }
            }
            if(ownWindow)
            {
                foreach(var name in CurrencyShopWindows)
                {var addon=owner.CurrencyAddon(name);if(addon!=null && (nint)addon==state.WindowAddress && addon->Id==state.WindowId)addon->Close(true);}
            }
            var agent=AgentShop.Instance();
            if(ownAgent && agent!=null && (nint)agent->EventReceiver==state.Receiver)agent->Hide();
            if(ownEvent)
            {
                var events=EventFramework.Instance();var handler=events==null?null:events->GetEventHandlerById(good.ShopId);
                if(handler!=null && handler->GetEventId().Id==good.ShopId)handler->CancelInteraction();
            }
            if(completeEvent && owner.currencyServicesOwned)
            {new EventCompletePackt(good.ShopId,0,0,0,0).Send();owner.WriteLog("SHOP",$"EventComplete event={good.ShopId}；继续核实窗口与交互实际关闭。");}
        }
    }
}
