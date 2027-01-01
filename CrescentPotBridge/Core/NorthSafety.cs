using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    public bool NinjaDisabledForRun { get; private set; }
    public bool WaitingForGearRestore => restoreSet != 0 && restoreSince >= 0;
    private IReadOnlyList<AggroZone>? rawZones;
    private bool hidden,hideFailed,escaping;
    private double hideNoticeAt, hidePauseAt=-1;
    private int cooldownReadFailures;

    private float? ReadHideCooldown()
    {
        try { return host.HideCooldownSeconds() is float seconds && float.IsFinite(seconds) && seconds>=0 ? seconds : null; }
        catch { return null; }
    }

    // Local route budgets exclude waiting for Hide. The round deadline always keeps ticking.
    private void EndHidePause(double now)
    {
        if(hidePauseAt<0)return;
        var paused=now-hidePauseAt;
        if(State==Phase.SearchingCandidates)
        {
            if(leg!=NorthLeg.None)legStart+=paused;
            else dynamicMoveAt+=paused;
        }
        hidePauseAt=-1;
    }
    private int restoreSet,restoreJob,hideAttempts,gearAttempts,escapeAttempt,readyRetries;
    private int restoreRequests;
    private bool waitForReviveGear, restoreWarningShown;
    private (int Job, int Set, int SetJob)? gearSample;
    private double gearSampleSince;
    private int escapeDangerRejects,escapeBatchFailures;
    private double jobNext,restoreSince=-1,clearSince=-1,escapeAt,escapeProgressAt;
    private Vector3? escapeGoal;
    private Vector3 escapeProgressPos;
    private readonly List<Vector3> failedEscapeGoals=[];

    private void ResetHide()
    {
        cooldownReadFailures=0;hideNoticeAt=0;hidePauseAt=-1;
        hidden=hideFailed=false;readyRetries=hideAttempts=gearAttempts=0;
        clearSince=-1;
        if(restoreSet==0)ResetGearRetry();
    }

    private void ResetGearRetry(bool afterDeath=false)
    {
        restoreSince=-1;
        jobNext=0;
        restoreRequests=0;
        gearSample=null;
        restoreWarningShown=false;
        waitForReviveGear=afterDeath && restoreSet!=0;
    }
    private void CleanupNorth()
    {
        escaping=false;leg=NorthLeg.None;escapeGoal=null;
        failedEscapeGoals.Clear();escapeDangerRejects=escapeBatchFailures=0;
        if(restoreSet!=0 && game.LoggedIn && game.CharacterId==character)
        {
            var job=host.ReadJob();
            if(job.Job==30 && job.Set==N.NinjaSet && (!game.Ready || game.Dead || game.InCombat || game.Casting || game.Zoning ||
                host.GearJob(job.Set)!=job.Job || host.GearJob(restoreSet)!=restoreJob || !host.Wear(restoreSet)))
                host.Notify($"停止时无法恢复套装 {restoreSet}，请检查当前职业。",true);
        }
        restoreSet=restoreJob=0;ResetHide();
    }
    private bool RestoreGear(double now)
    {
        if(restoreSet==0)return false;
        StopOwnNavigation();hidden=false;scanAt=0;
        if(restoreSince<0)restoreSince=now;
        if(!game.Ready || game.Dead || game.Zoning || game.Casting || game.InCombat || host.Jumping)
        {
            gearSample=null;
            return true;
        }
        var job=host.ReadJob();
        var setJob=job.Set>0 ? host.GearJob(job.Set) : 0;
        var sample=(job.Job,job.Set,setJob);
        if(gearSample!=sample)
        {
            gearSample=sample;
            gearSampleSince=now;
        }
        if(job.Job==0 || job.Set>0 && setJob!=job.Job || waitForReviveGear && now-gearSampleSince<1)
        {
            if(now-restoreSince>=15) ReportPendingGear("职业或套装读数尚未稳定");
            return true;
        }
        waitForReviveGear=false;

        if(job.Job==restoreJob && job.Set>0 && setJob==restoreJob)
        {
            stateAt+=now-Math.Max(restoreSince,stateAt);
            if(State!=Phase.Reviving)dynamicStageAt+=now-Math.Max(restoreSince,dynamicStageAt);
            host.Notify($"已确认恢复套装 {job.Set}。");
            restoreSet=restoreJob=0;
            ResetGearRetry();gearAttempts=hideAttempts=0;
            return false;
        }
        if(job.Job!=30 || job.Set>0 && job.Set!=N.NinjaSet)
        {
            if(job.Job==restoreJob || now-gearSampleSince<1)return true;
            restoreSet=restoreJob=0;
            ResetGearRetry();
            Stop(now,"检测到手动切换职业或套装，已保留手动选择。");
            return true;
        }
        if(host.GearJob(restoreSet)!=restoreJob)
        {
            if(now-restoreSince>=6)ReportPendingGear("恢复套装暂不可读或与原职业不一致");
            return true;
        }
        if(now<jobNext)return true;
        if(game.Mounted)
        {
            jobNext=now+2;
            host.Dismount();
            return true;
        }
        restoreRequests++;
        jobNext=now+(restoreRequests<5 ? 3 : 15);
        host.Wear(restoreSet);
        if(restoreRequests>=5)ReportPendingGear("多次切装后仍未确认恢复");
        return true;
    }

    private void ReportPendingGear(string reason)
    {
        if(restoreWarningShown)return;
        restoreWarningShown=true;
        host.Notify($"等待恢复套装 {restoreSet}。{reason}，恢复条件满足时继续尝试。");
    }

    private bool HandleNorthSafety(double now)
    {
        var northDynamic=options.UsesDynamicTreasure && currentIsland==EntryIsland.North && game.Territory==NorthIsland && dynamicSearch!=null;
        var hunting=northDynamic &&
            (State is Phase.Probe or Phase.AwaitingHint or Phase.TreasureBlocked or Phase.SearchingCandidates or Phase.Opening ||
             State==Phase.Moving && afterMovement==Phase.Opening);
        if(hidePauseAt>=0 && (!hunting || !game.HasTreasureStatus || game.InCombat || game.Dead))EndHidePause(now);
        if(!hunting || !game.HasTreasureStatus)
        {
            if(escaping){StopOwnNavigation();escaping=false;escapeGoal=null;failedEscapeGoals.Clear();escapeDangerRejects=escapeBatchFailures=0;}
            if(State==Phase.Opening && hunting){hidden=false;scanAt=0;return false;} // collect interaction evidence first
            if(hidden){hidden=false;scanAt=0;}
            return RestoreGear(now);
        }
        var canNinja=NorthRun && Avoiding && N.UseNinja && !NinjaDisabledForRun;
        if(!N.Escape && !canNinja)return false;
        if(restoreSet!=0 && !WaitingForGearRestore && now>=jobNext && host.ReadJob() is {Job:>0, Set:>0} current &&
            current.Set!=N.NinjaSet && current.Set!=restoreSet && host.GearJob(current.Set)==current.Job)
        {
            restoreSet=restoreJob=0;
            Stop(now,"续罐期间检测到外部切换套装，已停止并保留手动选择。");return true;
        }
        if(hidden && (game.InCombat || host.ReadJob() is not {Job:30,Hidden:true}))
        {StopOwnNavigation();hidden=false;scanAt=0;}
        if(now>=dynamicOwnershipAt)
        {
            dynamicOwnershipAt=now+1;
            if(!host.CheckCombatOwnership(out var err))
            {Fault(now,(NorthRun?"续罐":"北岛首箱")+"期间外部战斗自动运行已开启。"+err);return true;}
        }
        if(game.Casting){if(escaping)StopOwnNavigation();return false;}
        if(host.Jumping && leg is not (NorthLeg.Wind or NorthLeg.Landing))return true;
        if(State==Phase.Opening && treasureId!=0 && now-dynamicInteractionAt<=12)return false;
        if(N.Escape && (game.InCombat || escaping))return EscapeDanger(now);
        if(game.InCombat || NorthRun && leg is NorthLeg.Camp or NorthLeg.CampProbe or NorthLeg.Crystal or NorthLeg.Landing)return false;
        if(!Scan(now))return false;
        if(N.Escape && !zones!.Any(z=>z.Contains(game.Position)) &&
            (breadcrumbs.Count==0 || Vector3.Distance(game.Position,breadcrumbs[^1])>=6))
        {
            breadcrumbs.Add(game.Position);
            if(breadcrumbs.Count>32)breadcrumbs.RemoveAt(0);
        }
        if(WaitingForGearRestore)return RestoreGear(now);
        // Do not wait for a new cast when the coffer can already be opened without moving.
        if(canNinja && State==Phase.Opening && !hidden && ClearAt(game.Position,now) &&
           host.ReadPotTreasure(openingOrigin,treasureId,dynamicOpenedObjects) is {ActualCoffer:true,Targetable:true} box &&
           Vector3.Distance(box.Position,game.Position)<=3)
        {EndHidePause(now);return false;}
        if(!canNinja || (State==Phase.AwaitingHint && !retryOnFoot))return false;
        if(hideFailed){EndHidePause(now);return RestoreGear(now);}
        var job=host.ReadJob();
        var near=rawZones!.Any(z=>!z.HideUnsafe && Math.Abs(z.Center.Y-game.Position.Y)<=8 &&
            Vector3.Distance(z.Center,game.Position)<=(hidden || restoreSet!=0?N.ClearRange:N.HideRange));
        if(!near || job.Hidden){EndHidePause(now);cooldownReadFailures=0;}
        if(!near)
        {
            if(!hidden && restoreSet==0)return false;
            if(hidden && !job.Hidden){StopOwnNavigation();hidden=false;scanAt=0;}
            if(clearSince<0)clearSince=now;
            if(now-clearSince<2 && job.Hidden)return false;
            hidden=false;scanAt=0;hideAttempts=0;
            return RestoreGear(now);
        }
        clearSince=-1;
        if(job is {Job:30,Hidden:true})
        {
            if(!hidden){StopOwnNavigation();ResetMountWait();hidden=true;scanAt=0;hideAttempts=0;host.Notify("已确认隐遁，步行通过危险区。");}
            return false;
        }
        StopOwnNavigation();ResetMountWait();hidden=false;scanAt=0;
        if(now<jobNext || host.NavigationBusy || !SafeReadTravelState().IsIdle)return true;
        jobNext=now+2;
        if(game.Mounted)
        {
            if(++readyRetries>=4)return DisableHide();
            host.Dismount();return true;
        }
        if(!host.NorthReady || job.Job==0)
        {
            if(++readyRetries>=4)return DisableHide();
            return true;
        }
        readyRetries=0;
        if(host.GearJob(N.NinjaSet)!=30)return DisableHide();
        if(job.Job!=30)
        {
            var original=N.CombatSet==0?job.Set:N.CombatSet;
            if(N.CombatSet!=0 && host.GearJob(original)!=job.Job)
            {
                NinjaDisabledForRun=true;
                host.Notify($"恢复套装 {original} 与当前职业不一致，本次运行临时禁用自动切忍者。");
                return false;
            }
            if(original<=0 || host.GearJob(original)!=job.Job || ++gearAttempts>3 ||
                restoreSet!=0 && job.Job!=restoreJob)return DisableHide();
            if(host.Wear(N.NinjaSet))
            {
                restoreSet=original;restoreJob=job.Job;
                host.Notify($"已请求忍者套装 {N.NinjaSet}，记录原套装 {original}，等待职业确认。");
            }
            return true;
        }
        if(restoreSet!=0 && job.Set!=N.NinjaSet)return DisableHide();
        var remaining=ReadHideCooldown();
        if(remaining is null)
        {
            host.Trace("HIDE","冷却读数不可用，暂缓施放。");
            if(++cooldownReadFailures>=4){EndHidePause(now);return DisableHide();}
            return true;
        }
        cooldownReadFailures=0;
        if(remaining>0)
        {
            if(hidePauseAt<0)hidePauseAt=now;
            jobNext=now+Math.Clamp(remaining.Value,.15,1);
            if(now>=hideNoticeAt)
            {
                hideNoticeAt=now+4;
                TreasureDetail=$"下一段需隐遁，冷却剩余 {remaining:F1} 秒，保留候选和探测结果。";
                host.Trace("HIDE",TreasureDetail);
            }
            return true;
        }
        EndHidePause(now);
        if(hideAttempts>=3)return DisableHide();
        hideAttempts++;
        var accepted=host.UseHide();
        host.Trace("HIDE",$"请求隐遁 {hideAttempts}/3，受理={accepted}，等待实际状态。");
        return true;
    }
    private bool DisableHide()
    {
        hideFailed=true;host.Notify("未确认安全切装或隐遁，本次续罐改为常规避怪。");return true;
    }
    private bool EscapeDanger(double now)
    {
        if(!escaping)
        {
            StopOwnNavigation();ResetMountWait();escaping=true;hidden=false;scanAt=0;
            escapeAttempt=0;escapeDangerRejects=0;escapeBatchFailures=0;
            escapeGoal=null;failedEscapeGoals.Clear();clearSince=-1;
            escapeAt=planAt=escapeProgressAt=now;escapeProgressPos=game.Position;
            if(State==Phase.AwaitingHint){ProbeId++;NorthProbe(now,"进战中断本次提示，脱战后重新探测。");}
            host.Notify(NorthRun
                ? "北岛续罐进入战斗，保留候选，尝试沿安全路线脱战。"
                : "北岛首箱进入战斗，保留候选，尝试沿安全路线脱战。");
        }
        if(!game.InCombat)
        {
            StopOwnNavigation();
            if(clearSince<0)clearSince=now;
            if(now-clearSince<2)return true;
            escaping=false;escapeGoal=null;failedEscapeGoals.Clear();
            escapeDangerRejects=escapeBatchFailures=0;
            clearSince=-1;scanAt=planAt=now;stateAt=now;
            if(State==Phase.Opening && Vector3.Distance(game.Position,openingOrigin)>10)
                BeginMove(openingOrigin,Phase.Opening,now,"脱战后返回已发现宝箱。");
            else if(State is Phase.SearchingCandidates or Phase.TreasureBlocked && leg==NorthLeg.None)BeginDynamicMove(now);
            else if(State==Phase.Probe && leg==NorthLeg.CampProbe)leg=NorthLeg.None;
            return true;
        }
        clearSince=-1;
        if(!Scan(now)){ResetSafeRoute();return true;}
        if(escapeGoal is {} goal)
        {
            if(Vector3.Distance(game.Position,escapeProgressPos)>2.5f)
            {
                escapeProgressPos=game.Position;
                escapeProgressAt=now;
            }
            var arrived=NorthRoute.At(game.Position,goal,3,4);
            var stalled=now-escapeProgressAt>=4;
            var timedOut=now-escapeAt>=10;
            if(!arrived && !stalled && !timedOut && escapeDangerRejects<2 && GuardedMove(now,goal,precise:true))return true;
            if(!arrived)
            {
                failedEscapeGoals.Add(goal);
                if(failedEscapeGoals.Count>16)failedEscapeGoals.RemoveAt(0);
                AvoidNotice(now,stalled
                    ? "脱战移动无进展，更换方向尝试替代路线。"
                    : "脱战路线受阻，更换方向尝试替代路线。");
            }
            ResetSafeRoute();escapeGoal=null;escapeDangerRejects=0;escapeAt=now+.5;planAt=now;
        }
        var navReady=host.NavigationReady();
        if(now<escapeAt || host.NavigationBusy)return true;
        if(!navReady)
        {
            escapeBatchFailures++;
            escapeAt=now+Math.Min(10,2*escapeBatchFailures);
            AvoidNotice(now,"Navex 地面网格未就绪，保留候选并退避等待导航恢复。");
            return true;
        }
        var origin=game.Position;
        var nearest=zones!.OrderBy(z=>Vector3.DistanceSquared(z.Center,origin)).FirstOrDefault();
        var away=zones!.Count>0 ? origin-nearest.Center : breadcrumbs.Count>1 ? breadcrumbs[^2]-origin : Vector3.UnitZ;
        var angle=MathF.Atan2(away.Z,away.X);
        var back=breadcrumbs.AsEnumerable().Reverse().Where(q=>Vector3.Distance(q,origin) is >=20 and <=55 &&
            Math.Abs(q.Y-origin.Y)<8 && !zones!.Any(z=>z.Contains(q)) &&
            !failedEscapeGoals.Any(f=>Vector3.Distance(f,q)<10)).Take(3).ToArray();
        float[] radii=[32f,44f,24f];
        var totalSlots=back.Length+8*radii.Length;
        for(var i=0;i<totalSlots;i++)
        {
            var index=escapeAttempt++%totalSlots;
            Vector3 sample;
            if(index<back.Length)sample=back[index];
            else
            {
                var offset=index-back.Length;
                var radius=radii[offset/8];
                var turn=offset%8;
                var a=angle+(turn%2==0?1:-1)*((turn+1)/2)*MathF.PI/4;
                sample=origin+new Vector3(MathF.Cos(a),0,MathF.Sin(a))*radius;
            }
            if(ProjectSafeGround(sample) is not {} p || Vector3.Distance(p,sample)>6 ||
                Vector3.Distance(origin,p)<8 || zones!.Any(z=>z.Contains(p)) ||
                failedEscapeGoals.Any(f=>Vector3.Distance(f,p)<10))continue;
            escapeGoal=p;escapeAt=planAt=escapeProgressAt=now;escapeProgressPos=origin;
            escapeDangerRejects=0;escapeBatchFailures=0;
            return true;
        }
        failedEscapeGoals.Clear();
        escapeBatchFailures++;
        escapeAt=now+Math.Min(6,2*escapeBatchFailures);
        AvoidNotice(now,"周围脱战方向均暂受阻，短暂等待后重新选择替代路线。");
        return true;
    }
}
