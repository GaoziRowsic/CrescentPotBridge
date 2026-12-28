using System.Numerics;

namespace CrescentPotBridge.Core;

public static class CampReturnPrompt
{
    public static bool OwnsDialog(uint dialogId,uint reviveDialogId) => dialogId!=0 && dialogId==reviveDialogId;
    public static string ChooseText(string node,string value,bool reviveOwned=false) => Matches(node,reviveOwned) ? node : Matches(value,reviveOwned) ? value : node;
    public static bool Matches(string text,bool reviveOwned=false) =>
        text.Length is >0 and <600 && (
        text.Contains("返回",StringComparison.Ordinal) &&
        (text.Contains("返回点") || text.Contains("复活点") || text.Contains("据点") || text.Contains("营地")) ||
        reviveOwned && (text.StartsWith("即将回到“蜃景幻界新月岛 北征之章”的开始地点。",StringComparison.Ordinal) ||
                        text.StartsWith("即将回到“蜃景幻界新月岛 南征之章”的开始地点。",StringComparison.Ordinal))) &&
        !text.Contains("接受") && !text.Contains("复活术") && !text.Contains("离开副本") &&
        !text.Contains("设置") && !text.Contains("更改") && !text.Contains("任务失败");
}
public sealed partial class AutomationEngine
{
    public int RecoveryCount { get; private set; }
    public int DeathsRecovered { get; private set; }
    public int ReviveRequestsIssued { get; private set; }
    private int currentDeathRequests;
    public string RecoveryDetail { get; private set; } = "尚无自动恢复记录。";
    private double islandArrivalAt,potTeleportLastRequest=-100,potTeleportReadySince=-1;
    private int potTeleportAttempts;
    private bool campIpcTried;
    private bool DispatchCrystal(string name,ref bool attempted)
    {
        if(!attempted && game.Territory==NorthIsland && !game.Mounted &&
           NorthRoute.At(game.Position,NorthRoute.Camp,4.5f,4))
        {
            var place=name switch {"沉没圣堂前"=>5572u,"浮游遗迹"=>5573u,"腐坏的街道前"=>5574u,_=>0u};
            if(place!=0)
            {
                attempted=true;
                if(host.TryCampCrystal(place))
                {
                    host.Notify($"北岛营地由 Lifestream 受理{name}，等待实际落点。");
                    return true;
                }
                if(host.TravelBusy || host.NavigationBusy)return false;
            }
        }
        return host.SendCommand("/pdr ptp "+name);
    }
    private bool recoveringExit;
    private uint suppressedApproachFate;
    private string recoveryReason="";
    private double recoveryNoticeAt;
    private double residualNavigationStopAt=-100;
    private void StopResidualNavigation(double now)
    {
        if(now<residualNavigationStopAt || !host.NavigationBusy || !host.CheckCombatOwnership(out _))return;
        // An unrelated Navex plan can also make NavigationBusy true; StopNavigation(Navex) only stops our own plan.
        if(navigator==Navigator.Vnavmesh && !host.VnavBusy)return;
        residualNavigationStopAt=now+5;
        ownsNavigation=false;
        if (host.StopNavigation(navigator))
            host.Notify($"已请求{navigator}清理本轮残留导航，等待实际停止后继续。");
    }
    private Phase phaseBeforeDeath;
    private double deathAt,reviveNextAttempt;
    private bool IsApproachState => State == Phase.WaitingFate || (State is Phase.Moving or Phase.Teleporting) && afterMovement==Phase.WaitingFate;
    private bool CanRecoverFault() =>
        CanRecoverEntryFault() ||
        Active && options.AutoRecoverNoTreasure && game.LoggedIn && game.CharacterId==character && !game.Dead &&
        game.Territory==TargetIsland && !game.HasTreasureStatus &&
        (State is Phase.Teleporting or Phase.Moving or Phase.WaitingFate or Phase.Fighting or Phase.Settling or
            Phase.BocchiTreasure or Phase.Probe or Phase.AwaitingHint or Phase.SearchingCandidates or Phase.TreasureBlocked or Phase.Opening or Phase.AfterOpening ||
            (State is Phase.PreparingExit or Phase.Leaving) && (recoveringExit || adaptiveExit));

    private void BeginRecovery(double now,string reason)
    {
        if(CanRecoverEntryFault())
        {
            var kind = EntryStatus is EntryObservation.CoordinateAnomaly or EntryObservation.BouncedBack or EntryObservation.DrTimedOut
                ? EntryStatus : EntryObservation.TimedOut;
            BeginEntryRecovery(now, kind, reason);
            return;
        }
        StopOwnNavigation();CancelOwnedTravel();StopBattle();RunId++;ProbeId++;RecoveryCount++;
        ClearConfirmedOpening();
        ClearOpeningInteractionEvidence();
        recoveryMoving=false;
        residualNavigationStopAt=now;
        recoveryReason=reason;RecoveryDetail=$"已记录问题：{reason}；没有寻宝状态，等待空闲后恢复，插件保持运行。";
        host.Notify(RecoveryDetail,true);
        adaptiveEvaluation=true;adaptiveExit=false;pendingIsland=null;recoveringExit=false;
        stableSince=-1;recoveryNoticeAt=now+30;nextAction=now+Math.Min(30,3*RecoveryCount);
        Change(Phase.Recovering,now,"等待读图、施法、导航及Bocchi收尾结束；有财宝状态时绝不退岛。");
    }
    private void TickRecovery(double now)
    {
        if(entryRecoveryActive) { TickEntryRecovery(now); return; }
        if(!game.HasTreasureStatus && !game.Zoning)StopResidualNavigation(now);
        if(game.HasTreasureStatus || game.InCombat || game.Casting || host.NavigationBusy || host.TravelBusy ||
            !host.CheckCombatOwnership(out _) || waitingBattleStop && !host.BattleStopConfirmed ||
            game.Territory==TargetIsland && !host.CanIslandTeleport(out _))
        {
            stableSince=-1;
            if(now>=recoveryNoticeAt)
            {
                host.Notify("自动恢复仍在等待：当前寻宝、战斗、导航或其他任务未结束；没有追加进退岛。");
                recoveryNoticeAt=now+30;
            }
            return;
        }
        if(stableSince<0)stableSince=now;
        if(now-stableSince<3 || now<nextAction)return;
        waitingBattleStop=false;battleStarted=false;
        if(game.Territory==Village)
        {
            if(exitRequested){Cleanup();Change(Phase.Completed,now,"按请求结束恢复并留在幻境村。");return;}
            adaptiveEvaluation=true;islandVisits.Leave();Change(Phase.ReentryDelay,now,"已在幻境村，继续恢复进岛。");return;
        }
        if(switchedToNinjaByAssistant && restoreSet!=0 && gearRestoreDegraded && !gearExitUsedThisSwap &&
            game.Territory==TargetIsland && !game.HasTreasureStatus)
        {
            gearExitUsedThisSwap=true;
            adaptiveExit=recoveringExit=true;nextAction=now+4;
            Change(Phase.PreparingExit,now,"职业套装持续无法恢复，执行一次独立故障退岛并返回幻境村尝试恢复；不消耗普通找岛重试额度。");
            return;
        }
        if(forcedVisitRecovery && ReentriesAttempted>=options.ReentryRetries)
        {
            if(now<failureRetryAt){Detail=$"等待故障恢复冷却，剩余{failureRetryAt-now:0}秒；普通找岛额度不影响本次恢复。";return;}
            failureRetryAt=now+180;
            QueueFailedVisit(now,recoveryReason);nextAction=now+4;
            Change(Phase.PreparingExit,now,"连续岛内传送失败，结束本次访问并恢复；故障退岛至少间隔180秒。");return;
        }
        if(ReentriesAttempted<options.ReentryRetries)
        {
            forcedVisitRecovery=false;
            ReentriesAttempted++;if(DualIsland)dualSearch.CountRetry(TargetIsland);
            adaptiveExit=recoveringExit=true;nextAction=now+4;
            Change(Phase.PreparingExit,now,$"恢复问题“{recoveryReason}”：无财宝状态，准备退岛重进（{ReentriesAttempted}/{options.ReentryRetries}）；不计完成轮数。");
            return;
        }
        if(DualIsland)
        {
            dualSearch.Exhaust(TargetIsland);
            var other=currentIsland==EntryIsland.North?EntryIsland.South:EntryIsland.North;
            if(!dualSearch.Exhausted(PotZones.For(other).Territory))
            {
                recoveringExit=true;QueueIslandSwitch(other,now,"当前区域恢复重进次数已用尽，按南北岛轮换继续尝试另一边，插件保持运行。");return;
            }
        }
        // Do not repeatedly chase the same still-listed FATE after exhausting the
        // finite recovery allowance. Its next fresh appearance is eligible again.
        suppressedApproachFate=game.ActiveFates.FirstOrDefault(Zone.IsPot);
        completedFate=suppressedApproachFate;completedAtUnix=currentUnix;
        RecoveryDetail="恢复重进额度已用尽，继续留岛观察下一罐；不重置预算、不反复追赶本次失败事件，插件保持运行。";
        AcceptIsland(now,RecoveryDetail);
    }
    private void TickPotTeleport(double now)
    {
        if(currentIsland==EntryIsland.North) { TickNorthPotTravel(now);return; }
        if(game.InCombat || game.Casting || game.HasTreasureStatus) { potTeleportReadySince=-1;return; }
        if(Vector3.Distance(game.Position,PotZones.Aetherytes[teleport])<=35 || Vector3.Distance(game.Position,Zone.Center(Side))<=8)
        { Change(Phase.WaitingFate,now,"已通过实际坐标确认传送抵达。");return; }
        if(host.NavigationBusy || host.TravelBusy || !host.CheckCombatOwnership(out _))
        { potTeleportReadySince=-1;return; }
        if(!host.CanIslandTeleport(out var reason))
        { potTeleportReadySince=-1;Detail="等待岛内传送条件："+reason;return; }
        if(potTeleportReadySince<0)potTeleportReadySince=now;
        if(now-islandArrivalAt<6 || now-potTeleportReadySince<2 || now-potTeleportLastRequest<15)return;
        if(potTeleportAttempts>=3)
        { forcedVisitRecovery=true;Fault(now,"岛内传送3次请求后仍未实际抵达，等待恢复重进。");return; }
        potTeleportAttempts++;potTeleportLastRequest=now;
        var sent=DispatchCrystal(teleport,ref campIpcTried);
        host.Notify($"岛内传送请求{potTeleportAttempts}/3：{teleport}，派发={sent}；至少15秒后才考虑重试，实际位置确认前不视为完成。");
    }
    private void TickUnplannedReturn(double now)
    {
        if(game.Zoning || !game.Ready){stableSince=-1;return;}
        if(!game.HasTreasureStatus)StopResidualNavigation(now);
        if(game.Territory!=Village)
        { Fault(now,"离岛恢复期间区域变化，请确认位置。");return; }
        if(game.Dead || !game.Ready || game.Zoning || game.HasTreasureStatus || game.InCombat || game.Casting || host.NavigationBusy || !host.CheckCombatOwnership(out _) || waitingBattleStop && !host.BattleStopConfirmed)
        { stableSince=-1;return; }
        if(stableSince<0)stableSince=now;
        if(now-stableSince<10)return;
        if(exitRequested){Stop(now,"已按退出请求留在幻境村。");return;}
        dynamicSearch=null;blockedApproaches.Clear();waitingBattleStop=false;treasureRoundAt=-1;
        islandVisits.Leave();adaptiveEvaluation=true;
        if(VillageCoordinates.IsAnomalous(game.Position))
        {
            BeginEntryRecovery(now, EntryObservation.CoordinateAnomaly, VillageCoordinates.Describe(game.Position));
            return;
        }
        Change(Phase.ReentryDelay,now,"已确认离岛且没有寻宝状态，按现有重试预算继续进岛。");
    }
    private void BeginReviving(double now)
    {
        escaping=false;hidden=false;breadcrumbs.Clear();scanAt=0;
        escapeGoal=null;failedEscapeGoals.Clear();escapeDangerRejects=escapeBatchFailures=0;
        openingDangerRetreatRequested=false;
        clearSince=-1;hideAttempts=0;readyRetries=0;
        ClearConfirmedOpening();
        ClearOpeningInteractionEvidence();
        // Preserve switchedToNinjaByAssistant / restoreSet / restoreJob / original* across death,
        // and reset timer & retry budget so death/revive time never consumes gear-restore retries.
        restoreSince=gearRestoreWaitSince=-1;gearRestoreFastAttempts=0;jobNext=0;gearStableSince=obsStableSince=manualSwitchSince=-1;
        obsJob=obsSet=obsSetJob=0;
        gearInvalidTargetLogged=gearBackoffNotified=gearRestoreDegraded=false;
        postReviveGearWait=switchedToNinjaByAssistant && restoreSet!=0;
        phaseBeforeDeath=State;deathAt=now;reviveNextAttempt=now+5;currentDeathRequests=0;
        StopOwnNavigation();StopBattle();RunId++;ProbeId++;
        RecoveryDetail="角色死亡，已停止本助手导航和战斗；等待返回营地，复活前不退岛。";
        Change(Phase.Reviving,now,RecoveryDetail);
    }
    private void TickReviving(double now)
    {
        if(!game.LoggedIn || game.CharacterId!=character)
        { Fault(now,"死亡恢复期间角色已退出或切换。");return; }
        if(game.Territory!=TargetIsland && game.Territory!=Village && !game.Zoning)
        { Fault(now,"死亡后返回到了非预期区域，请确认角色位置。");return; }
        if(game.Dead)
        {
            stableSince=-1;
            if(game.Zoning || now<reviveNextAttempt)return;
            var invoked=host.TryReturnAfterDeath(out var reason);
            if(invoked){currentDeathRequests++;ReviveRequestsIssued++;}
            reviveNextAttempt=now+(now-deathAt>=120 ? 30 : 10);
            if(now-deathAt>=120 && !invoked)reason="死亡恢复已超过2分钟，需检查返回窗口；"+reason;
            host.Notify($"死亡返回营地：{reason}；请求={invoked}，仍等待实际存活及读图结束。");
            return;
        }
        if(!game.Ready || game.Zoning || game.InCombat || game.Casting || host.NavigationBusy ||
            waitingBattleStop && !host.BattleStopConfirmed || !host.CheckCombatOwnership(out _))
        { stableSince=-1;return; }
        if(stableSince<0)stableSince=now;
        if(now-stableSince<5)return;
        waitingBattleStop=false;DeathsRecovered++;
        RecoveryDetail=$"已观察到复活并稳定，实际区域{game.Territory}，财宝状态={game.HasTreasureStatus}；本次返回/确认请求{currentDeathRequests}次；" +
            (currentDeathRequests==0 ? "本插件未发出返回/确认，应按手动或其他来源复活记录。" : "调用请求不代表自动复活已成功，存活来源需结合实际操作核对。");
        host.Notify(RecoveryDetail);
        if(game.Territory==Village)
        {
            if(game.HasTreasureStatus)
            { Change(Phase.Recovering,now,"复活后仍有财宝状态，等待当前寻宝结束，未追加进岛。");return; }
            if(exitRequested){Cleanup();Change(Phase.Completed,now,"已复活并按请求留在幻境村。");return;}
            adaptiveEvaluation=true;islandVisits.Leave();Change(Phase.ReentryDelay,now,"复活后已在幻境村，等待重新进入所选岛。");return;
        }
        islandArrivalAt=now;ResetMountWait();
        if(phaseBeforeDeath==Phase.AbandoningTreasure)
        {nextAction=now;Change(Phase.AbandoningTreasure,now,"超时放弃后已复活，继续等待安全退岛，不重新开始本轮寻宝。");return;}
        if(Dynamic && dynamicSearch!=null)
        {
            var paused=now-deathAt;dynamicStageAt+=paused;
            if(dynamicRewardObject!=0)dynamicRewardAt+=paused;
        }
        if(game.HasTreasureStatus)
        {
            if(phaseBeforeDeath==Phase.AfterOpening && openedThisRound>0)
            { nextAction=now+3;treasureNoBuffAt=-1;Change(Phase.AfterOpening,now,"复活后继续核对已开箱后的续罐状态。");return; }
            if(Dynamic)
            {
                if(dynamicSearch==null) { BeginDynamicSearch(now,false);return; }
                dynamicOwnershipAt=now;treasureNoBuffAt=-1;carrotAttempts=0;
                if(phaseBeforeDeath==Phase.Opening || phaseBeforeDeath==Phase.Moving && afterMovement==Phase.Opening)
                { BeginMove(openingOrigin,Phase.Opening,now,"复活后返回已发现宝箱位置，继续确认交互结果。");return; }
                if(SouthRun){BeginSouth(now);return;}
                if(NorthRun && N.ReturnToCamp)
                {SetLeg(NorthLeg.Camp,now,"复活后保留续罐候选，在营地重新定位。");return;}
                leg=NorthLeg.None;nextAction=now+1;
                Change(Phase.Probe,now,"复活后保留首箱/续罐剩余候选，从实际位置重新用药筛选；不退岛。");return;
            }
            if(options.Controller==TreasureController.Assistant)
            {
                nextAction=now+1;
                if(phaseBeforeDeath==Phase.Opening)BeginMove(openingOrigin,Phase.Opening,now,"复活后返回旧路线发现点。");
                else if(phaseBeforeDeath==Phase.Moving)BeginMove(destination,afterMovement,now,"复活后继续未完成的旧路线移动。");
                else Change(Phase.Probe,now,"复活后从实际位置继续旧路线探测。");
                return;
            }
            // Bocchi cannot reliably attach a new farm to an already-finished FATE.
            // Keep running and protect the existing treasure rather than guessing.
            adaptiveEvaluation=true;recoveryReason="死亡后仍有Bocchi寻宝状态，等待完成";recoveryNoticeAt=now+30;
            Change(Phase.Recovering,now,"复活后仍持有财宝状态，请完成当前寻宝；助手保持运行且不会退岛。");return;
        }
        if(phaseBeforeDeath==Phase.AfterOpening && openedThisRound>0)
        { nextAction=now+3;treasureNoBuffAt=-1;Change(Phase.AfterOpening,now,"复活后核对已确认开箱的结算状态。");return; }
        if(options.AutoRecoverNoTreasure)BeginRecovery(now,"死亡复活后已没有财宝状态");
        else { ResetIsland(sameIsland:true);Choose(now); }
    }
}
