namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    private double treasureRoundAt=-1;
    private bool forcedVisitRecovery;
    private double failureRetryAt;
    public int TreasureRoundsAbandoned { get; private set; }
    private bool CheckTreasureRoundTimeout(double now)
    {
        if(options.TreasureRoundSeconds<=0 || treasureRoundAt<0 || now-treasureRoundAt<options.TreasureRoundSeconds ||
            State is not (Phase.Settling or Phase.BocchiTreasure or Phase.Probe or Phase.AwaitingHint or Phase.SearchingCandidates or
                Phase.TreasureBlocked or Phase.Opening or Phase.AfterOpening or Phase.AwaitingSecondChance or Phase.RouteStep or Phase.ManualDanger or Phase.Moving or Phase.Teleporting))return false;
        var previous=State;
        StopOwnNavigation();CancelOwnedTravel();StopBattle();RunId++;ProbeId++;
        recoveryMoving=false;dynamicSearch=null;blockedApproaches.Clear();route=null;southLeg=SouthLeg.None;
        TreasureRoundsAbandoned++;treasureRoundAt=-1;
        host.Notify($"整轮寻宝达到{options.TreasureRoundSeconds:0}秒上限，放弃第{TreasureRoundsAbandoned}轮；阶段={previous}，位置={game.Position}，仍有财宝状态={game.HasTreasureStatus}；不计成功。",true);
        residualNavigationStopAt=now;stableSince=-1;nextAction=now;
        Change(Phase.AbandoningTreasure,now,"按超时设置放弃剩余首箱及续罐，等待脱战、施法和导航收尾后退岛继续。");
        return true;
    }
    private void TickAbandonTreasure(double now)
    {
        if(now<nextAction)return;
        var travel = SafeReadTravelState();
        if (!travel.IsIdle)
        {
            stableSince = -1;
            Detail = $"本轮已超时，等待旅行空闲后退岛。当前{DescribeTravelState(travel)}";
            if (now >= recoveryNoticeAt)
            {
                host.Notify(Detail);
                recoveryNoticeAt = now + 30;
            }
            return;
        }
        StopResidualNavigation(now);
        if(game.InCombat || game.Casting || host.NavigationBusy ||
            !host.CheckCombatOwnership(out _) || waitingBattleStop && !host.BattleStopConfirmed)
        {stableSince=-1;return;}
        if(stableSince<0)stableSince=now;
        if(now-stableSince<3)return;
        if(game.Mounted){host.Dismount();stableSince=-1;return;}
        // Explicit user-configured exception to the treasure-status exit guard.
        QueueFailedVisit(now,"整轮寻宝超时放弃");
        if(!host.SendCommand("/pdr leaveduty"))
        {nextAction=now+10;Change(Phase.AbandoningTreasure,now,"退岛命令暂不可用，等待后重试。");return;}
        Change(Phase.Leaving,now,"已请求放弃本轮并退岛，等待实际到达幻境村后继续下一轮。");
    }
    private void QueueFailedVisit(double now,string reason)
    {
        adaptiveExit=recoveringExit=true;pendingIsland=null;
        treasureRoundAt=-1;forcedVisitRecovery=false;
        if(DualIsland)pendingIsland=currentIsland==EntryIsland.North?EntryIsland.South:EntryIsland.North;
        host.Notify(reason+"；故障恢复独立于普通找岛额度，按当前模式继续下一轮，不计成功、不重置找岛额度。");
    }
}
