using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    private bool Dynamic => options.Controller == TreasureController.Dynamic;
    private CandidateSearch? dynamicSearch;
    private Vector3 dynamicProbeOrigin, dynamicProgressPosition;
    private double dynamicStageAt, dynamicLastUse = -100, dynamicMoveAt, dynamicProgressAt, treasureNoBuffAt = -1;
    private double dynamicOwnershipAt;
    private int dynamicNavAttempts;
    private readonly HashSet<Vector3> blockedApproaches = [];
    private double blockedNoticeAt;
    private double recoveryNextAt, recoveryMoveAt;
    private int recoveryAttempt;
    private bool recoveryMoving;
    private Vector3 recoveryWaypoint;
    private bool dynamicContinuation, dynamicSecondChance;
    private double dynamicInteractionAt=-100, dynamicFirstInteractionAt=-100, dynamicRewardAt=-100;
    private ulong dynamicRewardObject;
    private ulong confirmedOpeningObject;
    private long confirmedOpeningRun;
    private ulong dynamicInteractedObject;
    private ulong dynamicSecondChanceObject;
    private bool dynamicHadBuffBeforeInteraction;
    private bool dynamicBuffLostAfterInteraction;
    private readonly HashSet<ulong> dynamicOpenedObjects = [];
    public string TreasureDetail { get; private set; } = "尚未开始助手自主寻宝。";
    public int CandidateCount => dynamicSearch?.Count ?? 0;
    public int CandidateExclusions => dynamicSearch?.ExcludedCount ?? 0;

    private void ClearConfirmedOpening()
    {
        confirmedOpeningObject = 0;
        confirmedOpeningRun = 0;
    }

    private void ClearOpeningInteractionEvidence()
    {
        dynamicInteractedObject = 0;
        dynamicSecondChanceObject = 0;
        dynamicHadBuffBeforeInteraction = false;
        dynamicBuffLostAfterInteraction = false;
    }

    private bool BuffLostSinceInteraction()
    {
        if (dynamicInteractedObject == 0 || dynamicInteractedObject != treasureId || !dynamicHadBuffBeforeInteraction)
            return false;
        if (!game.HasTreasureStatus)
            dynamicBuffLostAfterInteraction = true;
        return dynamicBuffLostAfterInteraction;
    }

    private bool HasConfirmedOpening() =>
        confirmedOpeningObject != 0 && confirmedOpeningObject == treasureId &&
        confirmedOpeningRun == RunId && actualCoffer && !dynamicOpenedObjects.Contains(confirmedOpeningObject);

    private bool HasOpeningInteraction =>
        treasureId != 0 && dynamicInteractedObject == treasureId && actualCoffer;

    private bool IsInteractedCofferOpen(PotTreasureObject? obj) =>
        HasOpeningInteraction && obj is {ActualCoffer:true, Opened:true} && obj.Id == treasureId;

    private bool HasCorroboratedOpeningReward(double now) =>
        HasOpeningInteraction && dynamicRewardObject == treasureId && now - dynamicRewardAt <= 15 &&
        (BuffLostSinceInteraction() || dynamicSecondChanceObject == treasureId);

    // Distinct from the 15s fresh-receipt verification window: once a valid reward AND a real
    // state transition are observed for the active North Reroll chest, latch the confirmation
    // so long combat (>15s) or object unloading during escape cannot lose it.
    private void TryLatchOpeningConfirmation(double now)
    {
        if (!NorthRun || confirmedOpeningObject != 0) return;
        if (!HasCorroboratedOpeningReward(now)) return;
        confirmedOpeningObject = treasureId;
        confirmedOpeningRun = RunId;
    }

    private void BeginDynamicSearch(double now,bool continuation)
    {
        StopOwnNavigation();
        navigator=options.TreasureNavigation;
        blockedApproaches.Clear();recoveryAttempt=0;recoveryMoving=false;
        dynamicSearch = new(); dynamicSearch.Start(TargetIsland,continuation ? PotSide.Reroll : Side);
        if(!continuation) { dynamicOpenedObjects.Clear();dynamicLastUse=-100;dynamicSecondChance=false;ClearConfirmedOpening();ClearOpeningInteractionEvidence(); }
        dynamicContinuation=continuation;reroll=continuation;treasureNoBuffAt=-1;
        dynamicStageAt=now;dynamicOwnershipAt=now;
        dynamicNavAttempts=carrotAttempts=0;dynamicProbeOrigin=game.Position;
        TreasureDetail=$"{(currentIsland==EntryIsland.North?"北岛":"南岛")}·{(continuation?"续罐":Routes.SideName(Side)+"首箱")}：加载{dynamicSearch.Count}个候选点。";
        TreasureDetail+=$" 寻宝导航使用 {navigator}。";
        deferred.Clear();scanAt=planAt=avoidNoticeAt=now;zones=null;
        if(!continuation){breadcrumbs.Clear();escaping=false;escapeGoal=null;failedEscapeGoals.Clear();}
        if(Avoiding || options.UsesNavex && currentIsland==EntryIsland.North && N.Escape)
        {
            host.LoadAggroSamples();
            if(Avoiding)
                TreasureDetail+=$" {(continuation?"北岛续罐":"北岛首箱")}避怪开启，额外安全距离{options.AggroMargin:F1}米，受阻点{options.DangerWaitSeconds}秒后重试。";
        }
        host.Notify(TreasureDetail);nextAction=now+1;
        if(!SouthRun)Change(Phase.Probe,now,"Bocchi已停止并收尾，助手从当前位置使用道具，等待本次方向及距离。");
        southLeg=SouthLeg.None;
        if(NorthRun)BeginNorth(now);
        else leg=NorthLeg.None;
        if(SouthRun)BeginSouth(now);
    }
    private bool DynamicReady(double now,bool checkStatus=true,bool moving=false)
    {
        if(now>=dynamicOwnershipAt)
        {
            dynamicOwnershipAt=now+1;
            if(!host.CheckCombatOwnership(out var error))
            { Fault(now,"自主寻宝期间Bocchi自动运行被外部开启，已停止助手导航并留岛：" + error);return false; }
        }
        // North Island treasure routes can run through hostile areas. Keep mounted
        // movement and its timeouts active until combat clears or the mount is lost.
        var canRideThroughCombat=moving && currentIsland==EntryIsland.North && game.Mounted;
        if(game.Casting || game.InCombat && !canRideThroughCombat)
        {
            StopOwnNavigation();
            return false;
        }
        if(!checkStatus)return true;
        if(game.HasTreasureStatus) { treasureNoBuffAt=-1;return true; }
        StopOwnNavigation();
        if(treasureNoBuffAt<0)treasureNoBuffAt=now;
        if(now-treasureNoBuffAt<10 || dynamicSecondChance && now-treasureNoBuffAt<30)return false;
        if(dynamicContinuation && openedThisRound>0)
            FinishRound(now,"已确认开箱，开箱后的财宝状态连续10秒结束，没有开始新的寻宝。");
        else Fault(now,"未确认本次开箱前财宝状态已结束，已停止并留岛供检查。");
        return false;
    }
    private void TickDynamicProbe(double now)
    {
        if(!DynamicReady(now) || now<nextAction)return;
        if(SouthRun && (host.TravelBusy || !game.Mounted && !host.SouthReady))return;
        if(NorthRun && !host.NorthReady && !game.Mounted && (N.ReturnToCamp || N.UseNinja))return;
        if(Avoiding && !ClearAt(game.Position,now))
        {
            if(dynamicSearch?.Target is {} point && CandidateSearch.Near(game.Position,point))
                BeginDynamicMove(now);
            else AvoidNotice(now,"当前位置接近怪物，暂缓下坐骑和使用道具。");
            return;
        }
        if(game.Mounted) { host.Dismount();nextAction=now+2;return; }
        if(host.NavigationBusy) { StopOwnNavigation();nextAction=now+1;return; }
        if(now-dynamicLastUse<6)return;
        ProbeId++;probeAt=now;dynamicProbeOrigin=game.Position;
        var reservedProbe=ProbeId;
        var countedPoint=dynamicSearch!.MarkProbe(dynamicProbeOrigin);
        carrotAttempts++;
        // Reserve the waiting state before the native call. An immediate hint must
        // not arrive while the engine still looks as though no request is pending.
        Change(Phase.AwaitingHint,now,"准备请求圣灵药，已记录本次使用位置，等待新的方向与距离提示确认。");
        if(!host.UseTreasureItem())
        {
            // An actual reply wins over an inconsistent host dispatch result.
            if(State!=Phase.AwaitingHint || ProbeId!=reservedProbe)return;
            dynamicSearch.UndoUnsentProbe(countedPoint);
            if(carrotAttempts>=4)Fault(now,"自主寻宝道具接口连续4次不可用，未发出请求，已停止并留岛。");
            else { nextAction=now+2;Change(Phase.Probe,now,"圣灵药请求接口暂不可用，等待后有限重试。"); }
            return;
        }
        dynamicLastUse=now;
        if(State!=Phase.AwaitingHint || ProbeId!=reservedProbe)return;
        TreasureDetail=$"候选{dynamicSearch.Count}个，已排除{dynamicSearch.ExcludedCount}个；当前点探测{dynamicSearch.TargetProbes}/3次；本次请求已发出，等待游戏提示确认。";
        host.Notify(TreasureDetail);
    }
    private void TickDynamicHintWait(double now)
    {
        if(!DynamicReady(now) || now-probeAt<=8)return;
        if(carrotAttempts>=4){Fault(now,"自主寻宝连续4次未收到对应的新提示，已停止并留岛。");return;}
        nextAction=Math.Max(now+1,dynamicLastUse+6);
        Change(Phase.Probe,now,"本次道具未返回提示，有限重试，不重建候选点。");
    }
    private void HandleDynamicHint(TreasureHint hint,long run,long probe,double observedAt,double now)
    {
        if(!Active || run!=RunId || game.Territory!=TargetIsland || game.Zoning || observedAt<stateAt-.01 || now-observedAt>8)return;
        if(hint.Kind==HintKind.Reward)
        {
            var acceptState = State==Phase.Opening || NorthRun && State==Phase.Moving && afterMovement==Phase.Opening;
            if(acceptState && HasOpeningInteraction && observedAt>=dynamicFirstInteractionAt && observedAt-dynamicInteractionAt<=12)
            {
                dynamicRewardAt=observedAt;dynamicRewardObject=treasureId;
                TryLatchOpeningConfirmation(now);
                host.Notify("已收到本次宝箱交互后的本人奖励，继续核对宝箱及财宝状态。");
            }
            return;
        }
        if(hint.Kind==HintKind.Expired)
        {
            if(dynamicSearch!=null && (State is Phase.SearchingCandidates or Phase.Probe or Phase.AwaitingHint or Phase.Opening))
                Fault(now,"游戏提示已发现的财宝超时消失，已停止并留岛，未计为成功开箱。");
            return;
        }
        if(hint.Kind==HintKind.SecondChance)
        {
            if((State is Phase.Opening or Phase.AfterOpening) || dynamicContinuation && (State is Phase.Probe or Phase.AwaitingHint))
            {
                dynamicSecondChance=true;
                if(State==Phase.Opening && HasOpeningInteraction && observedAt>=dynamicFirstInteractionAt)
                    dynamicSecondChanceObject=treasureId;
                TryLatchOpeningConfirmation(now);
                host.Notify("收到本轮第二次机会事件，续罐搜索将使用当前副本的20个续罐点。");
            }
            return;
        }
        if(State!=Phase.AwaitingHint || probe!=ProbeId || observedAt<probeAt || dynamicSearch==null)return;
        // A moved character does not change the origin of this item's hint.
        carrotAttempts=0;
        if(hint.Kind==HintKind.Found) { dynamicContinuation=false;dynamicSecondChance=false;BeginOpening(now);return; }
        if(hint.Distance==DistanceBand.Unknown)
        { Fault(now,"没有解析到本次提示的距离分段，已停止供检查，未猜测候选路线。");return; }
        dynamicContinuation=false;dynamicSecondChance=false;
        if(NorthRun && CampHint(now,hint))return;
        var applied=dynamicSearch.Apply(dynamicProbeOrigin,hint);
        var distanceText=hint.Distance switch {DistanceBand.Close=>"很近",DistanceBand.Near=>"不远",DistanceBand.Far=>"稍远",DistanceBand.VeryFar=>"很远",_=>"未知"};
        TreasureDetail=$"{Routes.DirectionName(hint.Direction)} / {distanceText}：剩{dynamicSearch.Count}个候选，排除{dynamicSearch.ExcludedCount}个，当前点累计探测{dynamicSearch.TargetProbes}/3次。";
        host.Notify(TreasureDetail);
        if(SouthRun && applied && SouthHint(now,hint))return;
        if(NorthRun && Refine(now,hint))return;
        if(NorthRun && N.RefinementSteps>0 && ((!applied && dynamicSearch.Contradictions>=2) || dynamicSearch.TargetProbes>=3))
        {
            if(dynamicSearch.Target is {} difficult)
            {
                blockedApproaches.Add(difficult);
                deferred[difficult]=now+options.DangerWaitSeconds;
            }
            BeginDynamicMove(now);return;
        }
        if(!applied)
        {
            if(dynamicSearch.Contradictions>=2)
            { Fault(now,"连续两次方向/距离提示与剩余点位矛盾，已保留位置并停止；未恢复全部点位形成循环。");return; }
            nextAction=Math.Max(now+1,dynamicLastUse+6);Change(Phase.Probe,now,"提示与候选不符，在同一位置复核一次。");return;
        }
        if(dynamicSearch.TargetProbes>=3)
        {
            dynamicSearch.ExcludeTarget();
            host.Notify("当前候选点已探测3次仍未发现宝箱，永久排除本次搜索中的该点。");
        }
        BeginDynamicMove(now);
    }
    private void BeginDynamicMove(double now)
    {
        leg=NorthLeg.None;
        if(Avoiding)
        {
            Scan(now);
            blockedApproaches.RemoveWhere(p=>deferred.GetValueOrDefault(p)<=now);
        }
        var target=dynamicSearch!.Select(game.Position,blockedApproaches,Avoiding ? Risk : null);
        if(target==null){HoldTreasure(now,"候选暂无可用接近路线，保留剩余候选及寻宝状态");return;}
        StopOwnNavigation();
        destination=target.Value;dynamicNavAttempts=0;dynamicMoveAt=dynamicProgressAt=now;dynamicProgressPosition=game.Position;
        movementRetryAt=now;nextAction=now;ResetMountWait();
        Change(Phase.SearchingCandidates,now,$"前往{(Avoiding?"避怪优先":"最近")}候选{destination}；剩{dynamicSearch.Count}点，本次排除不会被重复提示清零。");
    }
    private void TickDynamicMove(double now)
    {
        if(SouthRun && southLeg!=SouthLeg.None){TickSouthLeg(now);return;}
        if(NorthRun && leg!=NorthLeg.None){TickNorthLeg(now);return;}
        if(!DynamicReady(now,moving:true))return;
        if(CandidateSearch.Near(game.Position,destination) && (!Avoiding || ClearAt(game.Position,now)))
        {
            if(game.InCombat)
            {
                SkipDynamicTarget(now,"已接近候选但仍在战斗，保留候选并继续移动脱战");
                return;
            }
            StopOwnNavigation();nextAction=Math.Max(now+1,dynamicLastUse+6);
            Change(Phase.Probe,now,"已核对候选点平面距离及高度，到位后使用道具。");return;
        }
        if(now-dynamicMoveAt>Math.Min(options.NavigationSeconds,90))
        { SkipDynamicTarget(now,"导航超过单点上限");return; }
        if(PlannedTreasure)
        {
            if(!GuardedMove(now,destination))SkipDynamicTarget(now,Avoiding?"未找到安全路线":"本次未取得可用路线");
            return;
        }
        if(Vector3.Distance(game.Position,dynamicProgressPosition)>1)
        { dynamicProgressPosition=game.Position;dynamicProgressAt=now; }
        if(host.NavigationBusy && now-dynamicProgressAt<12)return;
        if(host.NavigationBusy)
        {
            if(!ownsNavigation)return;
            StopOwnNavigation();movementRetryAt=now+1;
        }
        if(now<movementRetryAt)return;
        if(!host.NavigationReady(navigator))
        {
            TreasureDetail=$"等待 {navigator} 地面网格就绪，保留{dynamicSearch!.Count}个候选。";
            movementRetryAt=now+1;
            return;
        }
        if(dynamicNavAttempts>=3){SkipDynamicTarget(now,"三次导航后仍未实际到位");return;}
        if(!game.InCombat && !PrepareMovementMount(now,Vector3.Distance(game.Position,destination)))return;
        var approach = destination + (dynamicNavAttempts switch { 1 => new Vector3(2,0,0), 2 => new Vector3(-2,0,0), _ => Vector3.Zero });
        dynamicNavAttempts++;movementRetryAt=now+10;dynamicProgressAt=now;
        TreasureDetail=$"{navigator} 接近候选尝试{dynamicNavAttempts}/3：{approach}，实际到位后才用药。";
        host.Notify(TreasureDetail);
        ownsNavigation=host.Navigate(approach,navigator);
        if(!ownsNavigation)host.Notify($"候选点导航请求未接受（{dynamicNavAttempts}/3），等待后重试。");
    }
    private void SkipDynamicTarget(double now,string reason)
    {
        StopOwnNavigation();blockedApproaches.Add(destination);
        if(Avoiding)deferred[destination]=now+options.DangerWaitSeconds;
        host.Notify(reason+"，仅标记接近受阻，保留有效候选；尝试其他尚未受阻的候选。");
        BeginDynamicMove(now);
    }
    private void HoldTreasure(double now,string reason)
    {
        StopOwnNavigation();blockedNoticeAt=now+60;recoveryMoving=false;recoveryNextAt=now+15;
        if(Avoiding)
        {
            recoveryNextAt=now+options.DangerWaitSeconds;
            foreach(var p in blockedApproaches)recoveryNextAt=Math.Min(recoveryNextAt,deferred.GetValueOrDefault(p,recoveryNextAt));
            TreasureDetail=reason+$"，约{Math.Ceiling(recoveryNextAt-now)}秒后重新检查安全路线。";
            Change(Phase.TreasureBlocked,now,TreasureDetail);return;
        }
        TreasureDetail=reason+"；自动查询附近导航网格并尝试中转接近，失败后退避重试；保留寻宝状态。";
        Change(Phase.TreasureBlocked,now,TreasureDetail);
    }
    private void TickTreasureBlocked(double now)
    {
        if(!DynamicReady(now,moving:true))return;
        if(Avoiding)
        {
            if(now>=recoveryNextAt){if(NorthRun)dynamicStageAt=now;BeginDynamicMove(now);}
            return;
        }
        var near=dynamicSearch?.Candidates.FirstOrDefault(p=>CandidateSearch.Near(game.Position,p));
        if(!game.InCombat && near is {} point && dynamicSearch!.Candidates.Contains(point) && CandidateSearch.Near(game.Position,point))
        {
            blockedApproaches.Remove(point);dynamicSearch.Select(game.Position);dynamicStageAt=now;
            nextAction=now+1;Change(Phase.Probe,now,"已实际接近保留候选，继续用药验证。");return;
        }
        TickAutomaticApproach(now);
        if(now>=blockedNoticeAt){blockedNoticeAt=now+60;host.Notify(TreasureDetail);}
    }
    private void TickAutomaticApproach(double now)
    {
        if(recoveryMoving)
        {
            if(CandidateSearch.Near(game.Position,recoveryWaypoint))
            {
                StopOwnNavigation();recoveryMoving=false;blockedApproaches.Clear();dynamicStageAt=now;
                host.Notify("已实际抵达自动中转点，从新位置重新接近保留候选。");BeginDynamicMove(now);return;
            }
            if(DualNav)
            {
                if(now-recoveryMoveAt<60 && GuardedMove(now,recoveryWaypoint))return;
                StopOwnNavigation();recoveryMoving=false;recoveryNextAt=now+15;return;
            }
            if(now-recoveryMoveAt<60 && now-dynamicProgressAt<12)
            {
                if(Vector3.Distance(game.Position,dynamicProgressPosition)>1){dynamicProgressPosition=game.Position;dynamicProgressAt=now;}
                if(host.NavigationBusy)return;
                if(now-recoveryMoveAt<10)return;
            }
            StopOwnNavigation();recoveryMoving=false;recoveryNextAt=now+15;return;
        }
        // Stop any remaining owned movement before querying the next waypoint.
        if(host.NavigationBusy){StopResidualNavigation(now);return;}
        if(now<recoveryNextAt || host.TravelBusy || !host.NavigationReady(navigator) && !DualNav)return;
        var target=dynamicSearch!.Select(game.Position);
        if(target==null){recoveryNextAt=now+120;return;}
        if(!game.InCombat && !PrepareMovementMount(now,Vector3.Distance(game.Position,target.Value)))return;
        var attempt=recoveryAttempt++;
        recoveryNextAt=now+(attempt>=24 ? 120 : 15);
        if(DualNav && attempt%3==2)
        {
            blockedApproaches.Clear();dynamicStageAt=now;BeginDynamicMove(now);return;
        }
        var index=DualNav?attempt-attempt/3:attempt;
        var waypoint=host.FindTreasureApproach(target.Value,index%24,DualNav && !host.NavigationReady(navigator)?Navigator.Vnavmesh:navigator);
        if(waypoint is not {} point || !Routes.Finite(point) || Math.Abs(point.Y-target.Value.Y)>4 ||
            Vector3.Distance(point,target.Value)>40 || Vector3.Distance(point,game.Position)<4)return;
        recoveryWaypoint=point;recoveryMoveAt=dynamicProgressAt=now;dynamicProgressPosition=game.Position;
        if(DualNav)recoveryMoving=GuardedMove(now,point);
        else recoveryMoving=ownsNavigation=host.Navigate(point,navigator);
        if (!recoveryMoving) { host.Notify($"{navigator}未接受中转点导航，保留候选并稍后重试。"); return; }
        TreasureDetail=$"自动恢复接近第{attempt+1}次：中转点{point}，候选仍保留{dynamicSearch.Count}个；实际到位后重新接近宝箱。";
        host.Notify(TreasureDetail);
    }
    private void CompleteDynamicOpening(double now,bool rewardConfirmed)
    {
        StopOwnNavigation();
        if(treasureId!=0)dynamicOpenedObjects.Add(treasureId);
        ClearConfirmedOpening();
        ClearOpeningInteractionEvidence();
        dynamicRewardObject=0;dynamicRewardAt=-100;
        CoffersOpened++;openedThisRound++;
        dynamicContinuation=true;treasureNoBuffAt=-1;nextAction=now+3;
        openingDangerRetreatRequested=openingRetreating=false;
        Change(Phase.AfterOpening,now,rewardConfirmed ? "已确认本次罐子宝箱交互后的本人奖励及状态变化，等待是否续罐。" : "已确认交互过的实际宝箱处于已开启状态，等待是否出现续罐。");
    }
    private void TickDynamicOpening(double now)
    {
        if(!DynamicReady(now,false) || now<nextAction)return;
        TryLatchOpeningConfirmation(now);
        if(HasConfirmedOpening())
        {
            CompleteDynamicOpening(now,rewardConfirmed:true);
            return;
        }
        if(Vector3.Distance(game.Position,openingOrigin)>14)
        { Fault(now,"角色离开发现宝箱的位置，已停止，未把对象消失当成开箱。");return; }
        var obj=host.ReadPotTreasure(openingOrigin,treasureId);
        if(obj!=null && dynamicOpenedObjects.Contains(obj.Id))obj=null;
        var rewardConfirmed=HasCorroboratedOpeningReward(now);
        if(IsInteractedCofferOpen(obj) || rewardConfirmed)
        {
            CompleteDynamicOpening(now,rewardConfirmed);
            return;
        }
        if(PlannedTreasure && (obj==null || obj.Opened))ResetSafeRoute();
        // A lookup can miss the original target or return a neighboring opened chest.
        // Keep the original interaction so a later read can still verify it.
        if(obj==null || obj.Opened) { nextAction=now+1;return; }
        if(Vector3.Distance(obj.Position,game.Position)>3 || Avoiding && !ClearAt(game.Position,now))
        {
            if(PlannedTreasure)
            {
                if(!GuardedMove(now,obj.Position,true))
                {
                    ResetSafeRoute();
                    if(NorthRun && Avoiding && N.Escape && !ClearAt(game.Position,now))
                    {
                        openingDangerRetreatRequested=true;
                        planAt=now+Math.Max(3.0,Math.Min(options.DangerWaitSeconds,6.0));
                    }
                    else
                    {
                        planAt=now+options.DangerWaitSeconds;
                    }
                }
                return;
            }
            if(!host.NavigationBusy && now>=movementRetryAt && host.NavigationReady(navigator))
            {
                if(openAttempts>=30){Fault(now,"发现宝箱后仍无法接近交互，已停止并留岛。");return;}
                openAttempts++;movementRetryAt=now+3;
                ownsNavigation=host.Navigate(obj.Position,navigator);
            }
            return;
        }
        StopOwnNavigation();
        if(host.NavigationBusy) { nextAction=now+1;return; }
        if(game.Mounted) { host.Dismount();nextAction=now+2;return; }
        if(!obj.Targetable){nextAction=now+1;return;}
        if(openAttempts>=30){Fault(now,"宝箱交互30次仍未确认开启，已停止并留岛。");return;}
        var previousId=treasureId;var previousCoffer=actualCoffer;
        var previousInteraction=dynamicInteractionAt;var previousFirst=dynamicFirstInteractionAt;
        var previousInteractedObject=dynamicInteractedObject;
        var previousSecondChanceObject=dynamicSecondChanceObject;
        var previousHadBuff=dynamicHadBuffBeforeInteraction;
        var previousBuffLost=dynamicBuffLostAfterInteraction;
        treasureId=obj.Id;actualCoffer=obj.ActualCoffer;dynamicInteractionAt=now;
        if(previousId!=obj.Id || dynamicFirstInteractionAt<0)dynamicFirstInteractionAt=now;
        // Record the pre-interaction buff baseline only on the first valid interaction with this chest;
        // repeated interactions must never overwrite an earlier valid baseline or latched loss.
        if(dynamicInteractedObject!=obj.Id)
        {
            dynamicInteractedObject=obj.Id;
            dynamicSecondChanceObject=0;
            dynamicHadBuffBeforeInteraction=game.HasTreasureStatus;
            dynamicBuffLostAfterInteraction=false;
        }
        if(!host.InteractPotTreasure(obj.Id))
        {
            treasureId=previousId;actualCoffer=previousCoffer;
            dynamicInteractionAt=previousInteraction;dynamicFirstInteractionAt=previousFirst;
            dynamicInteractedObject=previousInteractedObject;
            dynamicSecondChanceObject=previousSecondChanceObject;
            dynamicHadBuffBeforeInteraction=previousHadBuff;
            dynamicBuffLostAfterInteraction=previousBuffLost;
        }
        else if(previousInteractedObject!=obj.Id)
        {
            dynamicRewardObject=0;
            dynamicRewardAt=-100;
        }
        openAttempts++;nextAction=now+2;
    }
    private void TickDynamicAfterOpening(double now)
    {
        if(!DynamicReady(now,false) || now<nextAction)return;
        if(!game.HasTreasureStatus)
        {
            if(treasureNoBuffAt<0)treasureNoBuffAt=now;
            if(now-treasureNoBuffAt<10 || now-stateAt<12 || dynamicSecondChance && now-stateAt<30)return;
            FinishRound(now,"助手已确认开箱且财宝状态连续10秒结束，本轮首箱及续罐完成。");return;
        }
        treasureNoBuffAt=-1;
        if(now-stateAt<6)return;
        if((options.UsesNavex && currentIsland==EntryIsland.North && N.ReturnToCamp || currentIsland==EntryIsland.South && options.SouthReturnToCamp) && !dynamicSecondChance && now-stateAt<15)return;
        if(openedThisRound>=20){Fault(now,"同轮开箱达到20次保护上限，已停止并留岛检查。");return;}
        BeginDynamicSearch(now,true);
    }
}
