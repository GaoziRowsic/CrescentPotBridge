using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    private enum CurrencyLeg { Return, Approach, Open, Submit, Receipt, BetweenOrders, Closing }
    private CurrencyLeg currencyLeg;
    private readonly Queue<CurrencyOrder> currencyQueue=[];
    private CurrencyOrder? currencyCurrent;
    private readonly Dictionary<CurrencyWallet,int> currencyHandled=[];
    private double currencyNextAttempt,currencyLegAt,currencyStartedAt,currencyNextAction,currencyReturnPrompt,currencyProgressAt;
    private Vector3 currencyProgress;
    private int currencyReturnRequests,currencyWalks,currencyTrades,currencyCoinsBefore,currencyItemsBefore;
    private int currencyBatchCompletedTrades;
    private bool currencyShopOwned,currencySucceeded,currencyPreempt,currencyBatchPreempted,currencyBatchHadSkip;
    private string currencyCloseReason="",currencySkipReason="";
    public int PurchasesCompleted {get;private set;}
    public string PurchaseDetail {get;private set;}="自动购买未开启。";

    private void ResetCurrencySession()
    {
        CancelCurrencyPurchase();currencyHandled.Clear();currencyNextAttempt=0;PurchasesCompleted=0;
        PurchaseDetail=options.Purchases is {Enabled:true}?"等待当前岛货币达到购买条件。":"自动购买未开启。";
    }
    private bool TryBeginCurrencyPurchase(double now,long unix,PotPrediction? prediction)
    {
        if(options.Purchases is not {Enabled:true} settings || now<currencyNextAttempt || exitRequested ||
           game.Territory!=TargetIsland || game.HasTreasureStatus || game.InCombat || game.Casting ||
           game.ActiveFates.Any(Zone.IsPot) || host.NavigationBusy || host.TravelBusy || !host.CurrencyCleanupReady ||
           waitingBattleStop && !host.BattleStopConfirmed || !host.CheckCombatOwnership(out _))return false;
        if(prediction?.ExpectedSpawn is {} expected && expected-unix<=Math.Max(180,options.PrepositionSeconds+60))
        {PurchaseDetail="下一罐临近，延后购物，优先赶路参战。";return false;}
        currencyNextAttempt=now+15;
        try
        {
            var bag=host.ReadPurchaseInventory();
            if(!bag.Available){PurchaseDetail=bag.Detail;return false;}
            var excluded=currencyHandled.Where(p=>bag.Balance(p.Key)==p.Value).Select(p=>p.Key).ToHashSet();
            var plan=CurrencyPurchasePlan.Build(currentIsland,settings,host.ReadPurchaseCatalog(),bag,excluded);
            if(plan.Count==0){PurchaseDetail="尚无可执行购买，检查阈值、商品目标、保留余额及背包空间。";return false;}
            StopOwnNavigation();StopBattle();currencyQueue.Clear();
            foreach(var order in plan)currencyQueue.Enqueue(order);
            currencyCurrent=currencyQueue.Dequeue();currencyStartedAt=currencyLegAt=now;
            currencyReturnRequests=currencyWalks=0;currencyReturnPrompt=0;currencyNextAction=now+1;
            currencyBatchCompletedTrades=0;
            currencyShopOwned=false;currencySucceeded=false;currencyPreempt=false;
            currencyBatchPreempted=false;currencyBatchHadSkip=false;
            currencyCloseReason="";currencySkipReason="";
            currencyLeg=CurrencyLeg.Return;currencyProgress=game.Position;currencyProgressAt=now;
            PurchaseDetail=$"{(currentIsland==EntryIsland.North?"北岛":"南岛")}货币达到条件，排队{plan.Count}种商品，先亚返回营地兑换区域。";
            Change(Phase.CurrencyPurchase,now,PurchaseDetail);return true;
        }
        catch(Exception ex){PurchaseDetail="本次购买计划暂不可用，"+ex.GetType().Name;host.Notify(PurchaseDetail,true);return false;}
    }
    private void CurrencyStep(CurrencyLeg next,double now,string detail)
    {currencyLeg=next;currencyLegAt=now;currencyNextAction=now+.5;PurchaseDetail=Detail=detail;host.Notify(detail);}
    private void CloseCurrencyPurchase(double now,string reason,bool success=false)
    {
        StopOwnNavigation();currencyQueue.Clear();currencySucceeded=success;
        currencyCloseReason=reason;
        PurchaseDetail=reason;
        if(currencyShopOwned)
        {
            try{host.EndCurrencyShop();}catch(Exception ex){host.Notify("购买会话收尾异常，"+ex.GetType().Name,true);}
            currencyShopOwned=false;
        }
        CurrencyStep(CurrencyLeg.Closing,now,reason+" 等待兑换窗口收尾，再读取实际FATE及计时。");
    }
    private string FormatCurrencyClosureSummary(int cooldownSeconds)
    {
        if(currencyBatchPreempted)
        {
            return currencyBatchCompletedTrades>0
                ? $"因罐子FATE、寻宝或结束请求优先提前结束购物（本次已完成{currencyBatchCompletedTrades}笔兑换），收尾完成，已恢复主流程。"
                : "因罐子FATE、寻宝或结束请求优先提前结束购物，收尾完成，已恢复主流程。";
        }
        if(currencySucceeded && currencyBatchCompletedTrades>0 && !currencyBatchHadSkip)
            return $"本批购买已完成，已恢复主流程（本次核验{currencyBatchCompletedTrades}笔兑换）。";
        if(currencyBatchCompletedTrades>0)
        {
            var remainReason=!string.IsNullOrWhiteSpace(currencyCloseReason)?currencyCloseReason:
                !string.IsNullOrWhiteSpace(currencySkipReason)?currencySkipReason:"其余商品未完成。";
            return $"本批部分商品购买成功（已完成{currencyBatchCompletedTrades}笔兑换），其余商品未完成：{remainReason} 已收尾并恢复主流程（进入{cooldownSeconds}秒重试冷却）。";
        }
        var failReason=!string.IsNullOrWhiteSpace(currencyCloseReason)?currencyCloseReason:
            !string.IsNullOrWhiteSpace(currencySkipReason)?currencySkipReason:"本次购买未完成。";
        if(currencySucceeded && currencyBatchHadSkip)
            return $"本次购买未执行：{failReason} 已收尾并恢复主流程，进入{cooldownSeconds}秒重试冷却。";
        return $"本次购买失败：{failReason} 已收尾并恢复主流程，进入{cooldownSeconds}秒重试冷却。";
    }
    private void CancelCurrencyPurchase()
    {
        if(currencyShopOwned)
        {
            currencyShopOwned=false;
            try{host.EndCurrencyShop();}catch(Exception ex){host.Notify("关闭助手兑换会话失败，"+ex.GetType().Name,true);}
        }
        currencyCurrent=null;currencyQueue.Clear();currencyReturnPrompt=0;
    }
    private void TickCurrencyPurchase(double now)
    {
        if(currencyLeg==CurrencyLeg.Closing)
        {
            if(!WaitCurrencyCleanup(now))return;
            var cooldown=currencySucceeded?60:300;
            currencyNextAttempt=now+cooldown;
            PurchaseDetail=FormatCurrencyClosureSummary(cooldown);
            CancelCurrencyPurchase();
            BeginWaitEvaluation(now);return;
        }
        if(currencyCurrent is not {} order){CloseCurrencyPurchase(now,"购买队列已清空。");return;}
        // An in-flight transaction gets a short receipt window before yielding.
        // Never submit another item after an actual FATE or treasure state appears.
        if(game.HasTreasureStatus || game.ActiveFates.Any(Zone.IsPot) || exitRequested)currencyPreempt=true;
        if(currencyPreempt && currencyLeg!=CurrencyLeg.Receipt)
        {currencyBatchPreempted=true;CloseCurrencyPurchase(now,"当前寻宝、实际FATE或结束请求优先，已暂停剩余购买。");return;}
        if(now-currencyStartedAt>180 && currencyLeg!=CurrencyLeg.Receipt)
        {CloseCurrencyPurchase(now,"购买流程达到180秒上限，本次跳过并稍后重试。");return;}
        if(game.InCombat || game.Casting)
        {
            StopOwnNavigation();
            if(now-currencyStartedAt>180)CloseCurrencyPurchase(now,"购物期间战斗或施法持续过长，结束本次购物。");
            return;
        }
        if(!host.CheckCombatOwnership(out _) || waitingBattleStop && !host.BattleStopConfirmed)
        {CloseCurrencyPurchase(now,"外部战斗自动运行接管，结束本次购买。");return;}
        var camp=CurrencyProfile.Camp(currentIsland);
        switch(currencyLeg)
        {
            case CurrencyLeg.Return:
                if(NorthRoute.At(game.Position,camp,48,10))
                {CurrencyStep(CurrencyLeg.Approach,now,"已确认营地落点，前往本岛钱币兑换区域。");return;}
                if(now-currencyLegAt>=40){CloseCurrencyPurchase(now,"未确认亚返回抵达营地，本次跳过购买。");return;}
                if(now<currencyReturnPrompt){if(host.ConfirmCurrencyReturn(currentIsland))currencyReturnPrompt=0;return;}
                if(now<currencyNextAction || host.NavigationBusy || host.TravelBusy)return;
                if(game.Mounted){host.Dismount();currencyNextAction=now+2;return;}
                if(currencyReturnRequests>=2)return;
                currencyReturnRequests++;currencyNextAction=now+16;
                var sent=host.RequestCurrencyReturn(currentIsland,out var why);
                if(sent)currencyReturnPrompt=now+7;
                PurchaseDetail=$"购物亚返回 {currencyReturnRequests}/2，受理={sent}，{why}。";host.Notify(PurchaseDetail);return;
            case CurrencyLeg.Approach:
                if(NorthRoute.At(game.Position,camp,10,6))
                {
                    StopOwnNavigation();if(host.NavigationBusy || host.TravelBusy || now<currencyNextAction)return;
                    if(game.Mounted){host.Dismount();currencyNextAction=now+2;return;}
                    CurrencyStep(CurrencyLeg.Open,now,$"已到兑换区域，准备打开{CurrencyProfile.Get(order.Good.Wallet).Name}商店。");return;
                }
                if(now-currencyLegAt>45){CloseCurrencyPurchase(now,"未能接近钱币兑换区域，本次跳过。");return;}
                if(Vector3.Distance(game.Position,currencyProgress)>1){currencyProgress=game.Position;currencyProgressAt=now;}
                if(host.NavigationBusy)
                {
                    if(ownsNavigation && now-currencyProgressAt>12){StopOwnNavigation();currencyNextAction=now+1;}
                    return;
                }
                if(ownsNavigation && now-currencyProgressAt<3)return;
                if(host.TravelBusy || now<currencyNextAction || !host.NavigationReady())return;
                if(currencyWalks>=3){CloseCurrencyPurchase(now,"三次导航后仍未抵达兑换区，本次跳过。");return;}
                currencyWalks++;currencyNextAction=now+10;
                currencyProgress=game.Position;currencyProgressAt=now;ownsNavigation=host.Navigate(camp);return;
            case CurrencyLeg.Open:
                if(host.NavigationBusy || host.TravelBusy || now<currencyNextAction)return;
                if(!host.BeginCurrencyShop(order.Good,out var openDetail))
                {CloseCurrencyPurchase(now,"兑换商店未能启动，"+openDetail);return;}
                currencyShopOwned=true;
                CurrencyStep(CurrencyLeg.Submit,now,$"等待{order.Good.Name}所在兑换商店实际就绪。");return;
            case CurrencyLeg.Submit:
                if(now<currencyNextAction)return;
                var shop=host.ReadCurrencyShop(order.Good);
                if(shop.Failed){CloseCurrencyPurchase(now,"原生商店准备失败，"+shop.Detail);return;}
                if(shop.ForeignDialog){CloseCurrencyPurchase(now,"检测到不属于本次购买的窗口，结束本次购买。 "+shop.Detail);return;}
                if(!shop.Ready)
                {
                    if(now-currencyLegAt>=20)CloseCurrencyPurchase(now,"原生商店或商品识别超时，"+shop.Detail);
                    return;
                }
                var bag=host.ReadPurchaseInventory();
                var enabled=options.Purchases?.Wallets.GetValueOrDefault(order.Good.Wallet);
                if(!bag.Available || enabled==null){CloseCurrencyPurchase(now,"背包或购买配置不可用。");return;}
                var currentPlan=CurrencyPurchasePlan.Build(currentIsland,new CurrencyPurchaseSettings
                {
                    Enabled=true,Wallets=new(){[order.Good.Wallet]=new CurrencyWalletRule
                    {
                        Enabled=true,Threshold=1,Reserve=order.Reserve,
                        Items=new(){[order.Good.Key]=new CurrencyItemRule{Enabled=true,Mode=order.TargetOwned>=0?CurrencyQuantityMode.TargetOwned:CurrencyQuantityMode.PerBatch,
                            Quantity=order.TargetOwned>=0?order.TargetOwned:order.Trades}}
                    }}
                },[order.Good],bag);
                currencyTrades=currentPlan.Count==0?0:Math.Min(Math.Min(currentPlan[0].Trades,order.Trades),Math.Min(99,order.Good.StackSize/order.Good.ReceiveCount));
                if(currencyTrades<=0)
                {
                    currencyBatchHadSkip=true;
                    currencySkipReason="余额、持有目标或背包空间变化，跳过当前商品。";
                    NextCurrencyOrder(now,currencySkipReason);return;
                }
                currencyCoinsBefore=bag.Balance(order.Good.Wallet);currencyItemsBefore=bag.Owned(order.Good);
                if(!host.SubmitCurrencyPurchase(order.Good,currencyTrades,out var submitDetail))
                {CloseCurrencyPurchase(now,"购买请求未确认提交，"+submitDetail);return;}
                CurrencyStep(CurrencyLeg.Receipt,now,$"已请求兑换{order.Good.Name} {currencyTrades}次，等待钱币及商品实际变化。");return;
            case CurrencyLeg.Receipt:
                var after=host.ReadPurchaseInventory();
                if(CurrencyPurchasePlan.Receipt(order,currencyTrades,currencyCoinsBefore,currencyItemsBefore,after))
                {
                    host.CurrencyReceiptVerified();
                    PurchasesCompleted++;
                    currencyBatchCompletedTrades++;
                    host.Notify($"购买已核验，{order.Good.Name}增加{(long)currencyTrades*order.Good.ReceiveCount}，花费{(long)currencyTrades*order.Good.Cost}{CurrencyProfile.Get(order.Good.Wallet).Name}。");
                    currencyHandled[order.Good.Wallet]=after.Balance(order.Good.Wallet);
                    if(currencyPreempt){currencyBatchPreempted=true;CloseCurrencyPurchase(now,"当前交易已结算，优先处理实际FATE或寻宝。",true);return;}
                    if(order.Trades>currencyTrades)
                    {
                        currencyCurrent=order with {Trades=order.Trades-currencyTrades};
                        CurrencyStep(CurrencyLeg.Submit,now,"当前批次已核验，重新核对余额及空间后继续剩余数量。");return;
                    }
                    NextCurrencyOrder(now,"当前商品已完成。");return;
                }
                var transaction=host.ReadCurrencyShop(order.Good);
                if(transaction.Failed || transaction.ForeignDialog || now-currencyLegAt>=15)
                {
                    if(after.Available)currencyHandled[order.Good.Wallet]=after.Balance(order.Good.Wallet);
                    CloseCurrencyPurchase(now,"购买结果未确认，本次不重发该交易，等待余额变化后再评估。 "+transaction.Detail);return;
                }
                host.DriveCurrencyConfirmation(order.Good,currencyTrades);return;
            case CurrencyLeg.BetweenOrders:
                if(WaitCurrencyCleanup(now))CurrencyStep(CurrencyLeg.Open,now,"已确认上一笔请求、窗口及交互收尾，处理下一种商品。");
                return;
        }
    }
    private void NextCurrencyOrder(double now,string detail)
    {
        if(currencyShopOwned){host.EndCurrencyShop();currencyShopOwned=false;}
        if(currencyQueue.Count==0)
        {
            var reason=currencyBatchHadSkip && !string.IsNullOrWhiteSpace(currencySkipReason)?currencySkipReason:detail+" 本批购买结束。";
            CloseCurrencyPurchase(now,reason,true);return;
        }
        currencyCurrent=currencyQueue.Dequeue();
        CurrencyStep(CurrencyLeg.BetweenOrders,now,detail+" 等待窗口关闭后处理下一种商品。");
        currencyNextAction=now+2;
    }
    private bool WaitCurrencyCleanup(double now)
    {
        if(now-currencyLegAt<2 || game.Casting || host.TravelBusy)return false;
        if(host.CurrencyCleanupReady)return true;
        if(now>=currencyNextAction)
        {
            currencyNextAction=now+15;
            PurchaseDetail="购买收尾尚未确认，暂不重新购买、导航或传送："+host.CurrencyBackendDetail;
            host.Notify(PurchaseDetail,now-currencyLegAt>=30);
        }
        return false;
    }
}
