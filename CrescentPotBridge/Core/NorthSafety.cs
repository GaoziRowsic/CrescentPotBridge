using System.Globalization;
using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    public bool WaitingGearRestore { get; private set; }
    public string GearRestoreDetail { get; private set; } = "";
    public bool RuntimeNinjaDisabled { get; private set; }

    private const double GearRestoreDegradeSeconds = 15.0;
    private const int GearRestoreFastAttemptLimit = 5;

    private IReadOnlyList<AggroZone>? rawZones;
    private bool hidden,hideFailed,escaping;
    private bool switchedToNinjaByAssistant,postReviveGearWait,gearInvalidTargetLogged,gearBackoffNotified,gearRestoreDegraded,gearExitUsedThisSwap;
    private bool openingDangerRetreatRequested,openingRetreating;
    private int restoreSet,restoreJob,originalSetBeforeNinja,originalJobBeforeNinja;
    private int obsJob,obsSet,obsSetJob;
    private int hideAttempts,gearAttempts,gearRestoreFastAttempts,escapeAttempt,readyRetries;
    private int escapeDangerRejects,escapeBatchFailures;
    private double jobNext,restoreSince=-1,gearRestoreWaitSince=-1,gearStableSince=-1,obsStableSince=-1,manualSwitchSince=-1,clearSince=-1,escapeAt,escapeProgressAt;
    private double lastGearLogAt=double.NegativeInfinity;
    private string lastGearLogKey="";
    private Vector3? escapeGoal;
    private Vector3 escapeProgressPos;
    private readonly List<Vector3> failedEscapeGoals=[];

    private bool OpeningNeedsSafety =>
        NorthRun && (State == Phase.Opening || State == Phase.Moving && afterMovement == Phase.Opening);

    private bool ShouldYieldToSafeExit() =>
        gearRestoreDegraded &&
        (State == Phase.AbandoningTreasure ||
         State == Phase.PreparingExit ||
         State == Phase.Leaving ||
         State == Phase.Recovering && game.Territory == TargetIsland && !game.HasTreasureStatus && !entryRecoveryActive);

    private void OnArrivedVillageWithPendingGearRestore()
    {
        if (!switchedToNinjaByAssistant || restoreSet == 0) return;
        // Grant one fresh Village restore cycle in case the game only blocked swapping inside duty.
        // Preserve gearExitUsedThisSwap so Village never loops back into an island exit cycle.
        gearRestoreFastAttempts = 0;
        jobNext = 0;
        restoreSince = -1;
        gearRestoreWaitSince = -1;
        gearRestoreDegraded = false;
        postReviveGearWait = true;
        gearStableSince = obsStableSince = manualSwitchSince = -1;
        obsJob = obsSet = obsSetJob = 0;
        gearInvalidTargetLogged = gearBackoffNotified = false;
    }

    private void ResetHide()
    {
        hidden=hideFailed=false;readyRetries=hideAttempts=gearAttempts=0;jobNext=0;
        clearSince=restoreSince=gearRestoreWaitSince=gearStableSince=obsStableSince=manualSwitchSince=-1;
        obsJob=obsSet=obsSetJob=0;
        gearRestoreFastAttempts=0;
        postReviveGearWait=gearInvalidTargetLogged=gearBackoffNotified=gearRestoreDegraded=false;
    }

    private void ClearGearRestoreOwnership()
    {
        switchedToNinjaByAssistant=false;
        restoreSet=restoreJob=originalSetBeforeNinja=originalJobBeforeNinja=0;
        restoreSince=gearRestoreWaitSince=gearStableSince=obsStableSince=manualSwitchSince=-1;
        obsJob=obsSet=obsSetJob=0;
        gearRestoreFastAttempts=0;
        postReviveGearWait=gearInvalidTargetLogged=gearBackoffNotified=gearRestoreDegraded=gearExitUsedThisSwap=false;
        WaitingGearRestore=false;
        GearRestoreDetail="";
        gearAttempts=hideAttempts=0;
    }

    private void LogGearDiagnostic(double now, JobState job, int targetJob, bool canSwap, string wearReq, string result)
    {
        var key = $"{job.Job}/{job.Set}|{restoreJob}/{restoreSet}|{targetJob}|{switchedToNinjaByAssistant}|{canSwap}|{wearReq}|{result}";
        if (key == lastGearLogKey && now - lastGearLogAt < 15) return;
        lastGearLogKey = key;
        lastGearLogAt = now;
        var elapsed = restoreSince < 0 ? 0 : Math.Max(0, now - restoreSince);
        host.LogGear(string.Create(CultureInfo.InvariantCulture,
            $"curJob={job.Job}; curSet={job.Set}; origJob={originalJobBeforeNinja}; origSet={originalSetBeforeNinja}; targetSet={restoreSet}; targetJob={targetJob}; byAssistant={switchedToNinjaByAssistant}; elapsed={elapsed:F1}s; attempts={gearRestoreFastAttempts}; canSwap={canSwap}; wearReq={wearReq}; result={result}"));
    }

    private void CleanupNorth()
    {
        escaping=false;leg=NorthLeg.None;escapeGoal=null;openingDangerRetreatRequested=openingRetreating=false;
        failedEscapeGoals.Clear();escapeDangerRejects=escapeBatchFailures=0;
        if(switchedToNinjaByAssistant && restoreSet!=0 && game.LoggedIn && game.CharacterId==character)
        {
            var job=host.ReadJob();
            var curSetJob=job.Set>0 ? host.GearJob(job.Set) : 0;
            var desync=job.Job>0 && job.Set>0 && curSetJob>0 && curSetJob!=job.Job;
            var canRestoreNow=game.Ready && !game.Dead && !game.InCombat && !game.Zoning && !game.Casting && host.CanSwapGear;
            var villageAttemptsExhausted=game.Territory==Village && gearRestoreFastAttempts>=GearRestoreFastAttemptLimit;
            if(!villageAttemptsExhausted && !desync && job.Job==30 && (job.Set==N.NinjaSet || job.Set==0))
            {
                var targetJob=host.GearJob(restoreSet);
                var ok=canRestoreNow && targetJob==restoreJob && host.Wear(restoreSet);
                LogGearDiagnostic(0,job,targetJob,canRestoreNow,ok?"accepted":"skipped",ok?"停止时已请求恢复原套装":"停止时无法恢复原套装");
                if(!ok)host.Notify($"停止时无法恢复套装 {restoreSet}，请检查当前职业。",true);
            }
        }
        ClearGearRestoreOwnership();
        ResetHide();
    }

    private bool RestoreGear(double now)
    {
        if(!switchedToNinjaByAssistant || restoreSet==0)
        {
            WaitingGearRestore=false;
            GearRestoreDetail="";
            return false;
        }
        StopOwnNavigation();hidden=false;scanAt=0;
        var job=host.ReadJob();
        var currentSetJob=job.Set>0 ? host.GearJob(job.Set) : 0;
        var targetJob=host.GearJob(restoreSet);
        var canSwap=game.Ready && !game.Dead && !game.Zoning && !game.InCombat && !game.Casting && !host.Jumping && host.CanSwapGear;

        // Unified wait clock starts when restoration is required while alive and not zoning.
        // Reading fluctuations reset only short-term stability windows, never this budget.
        if(gearRestoreWaitSince<0 && !game.Dead && !game.Zoning)gearRestoreWaitSince=now;
        if(gearRestoreWaitSince>=0 && !game.Dead && !game.Zoning && now-gearRestoreWaitSince>=GearRestoreDegradeSeconds && !gearRestoreDegraded)
        {
            gearRestoreDegraded=true;
            WaitingGearRestore=true;
            GearRestoreDetail=$"等待恢复战斗套装 {restoreSet} 已超过 {GearRestoreDegradeSeconds:0} 秒仍未确认稳定或完成切换（原职业 {restoreJob}，当前职业 {job.Job}，当前套装 {job.Set}，套装职业 {currentSetJob}），已暂停自动战斗并允许安全退岛恢复。";
            Detail=GearRestoreDetail;
            LogGearDiagnostic(now,job,targetJob,canSwap,"timeout","职业套装恢复等待超时，降级允许安全退出");
            if(!gearBackoffNotified)
            {
                gearBackoffNotified=true;
                host.Notify(GearRestoreDetail,true);
            }
        }

        // Track triple stability (job, set, GearJob(set)); any change resets stability window.
        if(job.Job!=obsJob || job.Set!=obsSet || currentSetJob!=obsSetJob)
        {
            obsJob=job.Job;
            obsSet=job.Set;
            obsSetJob=currentSetJob;
            obsStableSince=now;
            manualSwitchSince=-1;
            if(postReviveGearWait)gearStableSince=-1;
        }

        var jobSetDesync=job.Job>0 && job.Set>0 && currentSetJob>0 && currentSetJob!=job.Job;
        var setJobUnverified=job.Set>0 && currentSetJob==0;

        // 1. Post-revive stability gate MUST run before any restored or manual-switch verdict.
        if(postReviveGearWait)
        {
            if(!canSwap || job.Job==0 || jobSetDesync || setJobUnverified)
            {
                gearStableSince=-1;
                WaitingGearRestore=true;
                GearRestoreDetail="等待恢复战斗套装：复活后等待角色、职业与套装状态同步稳定。";
                LogGearDiagnostic(now,job,targetJob,canSwap,"wait","复活后状态尚未同步或暂不可读");
                return !ShouldYieldToSafeExit();
            }
            if(gearStableSince<0)gearStableSince=now;
            if(now-gearStableSince<1.0 || now-obsStableSince<1.0)
            {
                WaitingGearRestore=true;
                GearRestoreDetail="等待恢复战斗套装：复活后等待职业与套装数据稳定。";
                LogGearDiagnostic(now,job,targetJob,canSwap,"wait","复活后稳定观察中");
                return !ShouldYieldToSafeExit();
            }
            postReviveGearWait=false;
            gearStableSince=-1;
        }

        // 2. Desynced job/set combination (e.g. ninja job + combat set, or combat job + ninja set):
        // never confirm restoration and never treat a transient mismatch as manual takeover.
        if(jobSetDesync)
        {
            manualSwitchSince=-1;
            WaitingGearRestore=true;
            GearRestoreDetail=$"等待恢复战斗套装：职业({job.Job})与当前套装({job.Set}，对应职业{currentSetJob})暂未同步，等待数据稳定。";
            LogGearDiagnostic(now,job,targetJob,canSwap,"wait","职业与套装编号不同步，忽略瞬态读数");
            return !ShouldYieldToSafeExit();
        }

        // 3. Strict restoration confirmation: requires matching real job AND verified matching gearset (not ninja set).
        if(job.Job==restoreJob && job.Set>0 && currentSetJob==restoreJob && job.Set!=N.NinjaSet)
        {
            LogGearDiagnostic(now,job,targetJob,canSwap,"none","已确认恢复战斗套装");
            host.Notify($"已确认恢复套装 {job.Set}（职业 {job.Job}）。");
            ClearGearRestoreOwnership();
            return false;
        }

        // 4. Manual user switch to another job or another valid ninja set: require continuous 1s stability.
        var manualOtherJob=job.Job>0 && job.Job!=30 && job.Job!=restoreJob && (job.Set==0 || currentSetJob==job.Job);
        var manualOtherNinjaSet=job.Job==30 && job.Set>0 && job.Set!=N.NinjaSet && currentSetJob==30;
        if(manualOtherJob || manualOtherNinjaSet)
        {
            if(manualSwitchSince<0)manualSwitchSince=now;
            if(now-manualSwitchSince<1.0)
            {
                WaitingGearRestore=true;
                GearRestoreDetail="等待确认职业与套装变化是否稳定。";
                LogGearDiagnostic(now,job,targetJob,canSwap,"wait","检测到职业或套装变化，稳定确认中");
                return true;
            }
            var prevSet=restoreSet;
            LogGearDiagnostic(now,job,targetJob,canSwap,"none","已确认手动切换其他职业/套装，停止并保留手动选择");
            ClearGearRestoreOwnership();
            Stop(now,$"检测到手动切换其他职业或套装（原待恢复套装 {prevSet}），已停止并保留手动选择。");
            return true;
        }
        manualSwitchSince=-1;

        // 5. Transiently unreadable state or unsafe conditions: wait without stopping or consuming retry budget.
        if(!canSwap || job.Job==0)
        {
            WaitingGearRestore=true;
            GearRestoreDetail="等待恢复战斗套装：等待角色存活、脱战、读图结束且职业数据可读。";
            LogGearDiagnostic(now,job,targetJob,canSwap,"wait","暂不满足切装条件或职业数据未就绪");
            return !ShouldYieldToSafeExit();
        }

        if(restoreSince<0)restoreSince=now;

        // 6. Validate target gearset with a brief transient grace period for post-zoning loading.
        if(targetJob==0 || targetJob!=restoreJob)
        {
            WaitingGearRestore=true;
            if(now-restoreSince<6 && !gearRestoreDegraded)
            {
                GearRestoreDetail="等待恢复战斗套装：目标套装信息暂未就绪，等待重新读取。";
                LogGearDiagnostic(now,job,targetJob,canSwap,"wait","目标套装信息暂不可读或尚未同步");
                return !ShouldYieldToSafeExit();
            }
            gearRestoreDegraded=true;
            GearRestoreDetail=$"等待恢复战斗套装：目标套装 {restoreSet} 无效或职业不符（目标职业={targetJob}，原职业={restoreJob}），已暂停自动战斗与危险操作，请手动切回原职业后自动继续。";
            Detail=GearRestoreDetail;
            LogGearDiagnostic(now,job,targetJob,canSwap,"blocked","目标套装无效或与原职业不符，停止重复派发");
            if(!gearInvalidTargetLogged)
            {
                gearInvalidTargetLogged=true;
                host.Notify(GearRestoreDetail,true);
            }
            return !ShouldYieldToSafeExit();
        }
        gearInvalidTargetLogged=false;

        if(game.Territory==Village && gearRestoreFastAttempts>=GearRestoreFastAttemptLimit && now>=jobNext)
        {
            WaitingGearRestore=true;
            GearRestoreDetail=$"幻境村已用完 {GearRestoreFastAttemptLimit} 次套装恢复尝试，等待手动切回原职业（建议套装 {restoreSet}），确认后自动继续。";
            if(Detail!=GearRestoreDetail)host.Notify(GearRestoreDetail,true);
            Detail=GearRestoreDetail;
            LogGearDiagnostic(now,job,targetJob,canSwap,"blocked","幻境村恢复次数已用完，等待手动修正");
            return true;
        }

        if(now<jobNext)
        {
            if(gearRestoreFastAttempts>=GearRestoreFastAttemptLimit)
            {
                gearRestoreDegraded=true;
                WaitingGearRestore=true;
            }
            return !ShouldYieldToSafeExit();
        }

        if(game.Mounted)
        {
            host.Dismount();
            jobNext=now+2;
            LogGearDiagnostic(now,job,targetJob,canSwap,"dismount","下坐骑准备恢复战斗套装");
            return !ShouldYieldToSafeExit();
        }

        var accepted=host.Wear(restoreSet);
        gearRestoreFastAttempts++;
        if(gearRestoreFastAttempts<GearRestoreFastAttemptLimit || game.Territory==Village)
        {
            jobNext=now+3;
        }
        else
        {
            gearRestoreDegraded=true;
            jobNext=now+15;
            WaitingGearRestore=true;
            GearRestoreDetail=$"等待恢复战斗套装 {restoreSet}（已重试 {gearRestoreFastAttempts} 次仍未确认切回职业 {restoreJob}），已暂停自动战斗并进入低频重试，也可手动切回原职业后自动继续。";
            Detail=GearRestoreDetail;
            if(!gearBackoffNotified)
            {
                gearBackoffNotified=true;
                host.Notify(GearRestoreDetail,true);
            }
        }
        LogGearDiagnostic(now,job,targetJob,canSwap,accepted?"accepted":"rejected",
            accepted?"已发送切装请求，等待真实职业确认":"切装请求被游戏拒绝，等待退避重试");
        return !ShouldYieldToSafeExit();
    }

    private bool HandleNorthSafety(double now)
    {
        var northDynamic=options.UsesNavex && currentIsland==EntryIsland.North && game.Territory==NorthIsland && dynamicSearch!=null;
        var hunting=northDynamic &&
            (State is Phase.Probe or Phase.AwaitingHint or Phase.TreasureBlocked or Phase.SearchingCandidates or Phase.Opening ||
             State==Phase.Moving && afterMovement==Phase.Opening);
        var activeHunting=hunting && (game.HasTreasureStatus || OpeningNeedsSafety);
        if(!activeHunting)
        {
            if(escaping){StopOwnNavigation();escaping=false;escapeGoal=null;failedEscapeGoals.Clear();escapeDangerRejects=escapeBatchFailures=0;}
            openingDangerRetreatRequested=openingRetreating=false;
            if(State==Phase.Opening && hunting){hidden=false;scanAt=0;return false;} // collect interaction evidence first
            if(hidden){hidden=false;scanAt=0;}
            return RestoreGear(now);
        }
        var canNinja=NorthRun && Avoiding && N.UseNinja && !RuntimeNinjaDisabled;
        if(!N.Escape && !canNinja)return false;
        if(switchedToNinjaByAssistant && restoreSet!=0 && now>=jobNext && host.ReadJob() is {Job:>0,Set:>0} current &&
            current.Set!=N.NinjaSet && current.Set!=restoreSet)
        {
            var curSetJob=host.GearJob(current.Set);
            if(!(curSetJob>0 && curSetJob!=current.Job))
            {
                LogGearDiagnostic(now,current,host.GearJob(restoreSet),host.CanSwapGear,"none","续罐期间检测到外部切换套装");
                ClearGearRestoreOwnership();
                Stop(now,"续罐期间检测到外部切换套装，已停止并保留手动选择。");return true;
            }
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
        // Allow combat escape immediately even during recent chest interaction; only hold undisturbed non-combat settlement.
        if(State==Phase.Opening && treasureId!=0 && now-dynamicInteractionAt<=12 && !game.InCombat && !escaping)return false;
        if(N.Escape && (game.InCombat || escaping))return EscapeDanger(now);
        if(game.InCombat || NorthRun && leg is NorthLeg.Camp or NorthLeg.CampProbe or NorthLeg.Crystal or NorthLeg.Landing)return false;
        if(!Scan(now))return false;
        if(N.Escape && !zones!.Any(z=>z.Contains(game.Position)) &&
            (breadcrumbs.Count==0 || Vector3.Distance(game.Position,breadcrumbs[^1])>=6))
        {
            breadcrumbs.Add(game.Position);
            if(breadcrumbs.Count>32)breadcrumbs.RemoveAt(0);
        }
        if(OpeningNeedsSafety && State==Phase.Opening && Avoiding && N.Escape &&
            openingDangerRetreatRequested)
        {
            TryLatchOpeningConfirmation(now);
            if(!HasConfirmedOpening() && (treasureId==0 || now-dynamicInteractionAt>12))
            {
                openingDangerRetreatRequested=false;
                if(!ClearAt(game.Position,now))
                {
                    if(FindSafePullbackPoint(game.Position) is {} safeSpot)
                    {
                        var cooldown=Math.Max(3.0,Math.Min(options.DangerWaitSeconds,6.0));
                        openingRetreating=true;
                        AvoidNotice(now,"宝箱周围无安全落脚点且当前位置危险，先退避至安全位置后再重新评估。");
                        BeginMove(safeSpot,Phase.Opening,now,"宝箱周围无安全落脚点，撤离至安全位置后再重新评估。");
                        planAt=now;
                        if(!GuardedMove(now,safeSpot,opening:false,precise:true))
                        {
                            ResetSafeRoute();
                            openingRetreating=false;
                            Change(Phase.Opening,now,"撤离路线暂受阻，短暂等待后重试。");
                            planAt=now+cooldown;
                        }
                        return true;
                    }
                    AvoidNotice(now,"宝箱周围无安全落脚点，暂时未找到安全撤离方向，稍后重试。");
                }
            }
        }
        if(!canNinja || State==Phase.AwaitingHint || !game.HasTreasureStatus)return false;
        if(hideFailed || restoreSince>=0 || WaitingGearRestore)return RestoreGear(now);
        var job=host.ReadJob();
        var near=rawZones!.Any(z=>!z.HideUnsafe && Math.Abs(z.Center.Y-game.Position.Y)<=8 &&
            Vector3.Distance(z.Center,game.Position)<=(hidden || switchedToNinjaByAssistant && restoreSet!=0?N.ClearRange:N.HideRange));
        if(!near)
        {
            if(!hidden && (!switchedToNinjaByAssistant || restoreSet==0))return false;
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
        if(now<jobNext)return true;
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
            if(original is <1 or >100 || host.GearJob(original)!=job.Job || ++gearAttempts>3 ||
                switchedToNinjaByAssistant && restoreSet!=0 && job.Job!=restoreJob)return DisableHide();
            if(host.Wear(N.NinjaSet))
            {
                switchedToNinjaByAssistant=true;
                originalSetBeforeNinja=job.Set;
                originalJobBeforeNinja=job.Job;
                restoreSet=original;
                restoreJob=job.Job;
                restoreSince=gearRestoreWaitSince=gearStableSince=obsStableSince=manualSwitchSince=-1;
                obsJob=obsSet=obsSetJob=0;
                gearRestoreFastAttempts=0;
                gearInvalidTargetLogged=gearBackoffNotified=gearRestoreDegraded=gearExitUsedThisSwap=false;
                LogGearDiagnostic(now,job,job.Job,true,"accepted",$"已请求切换忍者套装 {N.NinjaSet}，记录原职业 {job.Job}/套装 {original}");
                host.Notify($"已请求忍者套装 {N.NinjaSet}，记录原套装 {original}（职业 {job.Job}），等待职业确认。");
            }
            return true;
        }
        // Native Ninja (not switched by assistant): never record another job to restore.
        if(switchedToNinjaByAssistant && restoreSet!=0 && job.Set!=N.NinjaSet || ++hideAttempts>3)return DisableHide();
        host.UseHide();return true;
    }

    private Vector3? FindSafePullbackPoint(Vector3 origin)
    {
        var nearest=zones!.OrderBy(z=>Vector3.DistanceSquared(z.Center,origin)).FirstOrDefault();
        var away=zones!.Count>0 ? origin-nearest.Center : breadcrumbs.Count>1 ? breadcrumbs[^2]-origin : Vector3.UnitZ;
        var angle=MathF.Atan2(away.Z,away.X);
        var back=breadcrumbs.AsEnumerable().Reverse().Where(q=>Vector3.Distance(q,origin) is >=12 and <=55 &&
            Math.Abs(q.Y-origin.Y)<8 && !zones!.Any(z=>z.Contains(q))).Take(3).ToArray();
        float[] radii=[24f,32f,44f];
        var totalSlots=back.Length+8*radii.Length;
        for(var i=0;i<totalSlots;i++)
        {
            Vector3 sample;
            if(i<back.Length)sample=back[i];
            else
            {
                var offset=i-back.Length;
                var radius=radii[offset/8];
                var turn=offset%8;
                var a=angle+(turn%2==0?1:-1)*((turn+1)/2)*MathF.PI/4;
                sample=origin+new Vector3(MathF.Cos(a),0,MathF.Sin(a))*radius;
            }
            if(ProjectSafeGround(sample) is not {} p || Vector3.Distance(p,sample)>6 ||
                Vector3.Distance(origin,p)<6 || zones!.Any(z=>z.Contains(p)))continue;
            return p;
        }
        return null;
    }

    private bool DisableHide(string? reason=null)
    {
        hideFailed=true;
        host.Notify(reason ?? "未确认安全切装或隐遁，本次续罐改为常规避怪。");
        return true;
    }

    private bool EscapeDanger(double now)
    {
        if(!escaping)
        {
            StopOwnNavigation();ResetMountWait();escaping=true;hidden=false;scanAt=0;
            openingRetreating=false;
            escapeAttempt=0;escapeDangerRejects=0;escapeBatchFailures=0;
            escapeGoal=null;failedEscapeGoals.Clear();clearSince=-1;
            escapeAt=planAt=escapeProgressAt=now;escapeProgressPos=game.Position;
            if(State==Phase.AwaitingHint){ProbeId++;NorthProbe(now,"进战中断本次提示，脱战后重新探测。");}
            host.Notify(NorthRun
                ? "北岛续罐进入战斗，保留候选，尝试沿安全路线脱战。"
                : "北岛首箱进入战斗，保留候选，尝试沿安全路线脱战。");
        }
        // Latch confirmed opening evidence during combat so long fights (>15s) cannot lose it.
        if(OpeningNeedsSafety)TryLatchOpeningConfirmation(now);
        if(!game.InCombat)
        {
            if(OpeningNeedsSafety && HasConfirmedOpening())
            {
                escaping=false;escapeGoal=null;failedEscapeGoals.Clear();
                escapeDangerRejects=escapeBatchFailures=0;
                clearSince=-1;openingDangerRetreatRequested=false;
                CompleteDynamicOpening(now,rewardConfirmed:true);
                return true;
            }
            StopOwnNavigation();
            if(clearSince<0)clearSince=now;
            if(now-clearSince<2)return true;
            escaping=false;escapeGoal=null;failedEscapeGoals.Clear();
            escapeDangerRejects=escapeBatchFailures=0;
            clearSince=-1;scanAt=planAt=now;stateAt=now;
            if(OpeningNeedsSafety)
            {
                TryLatchOpeningConfirmation(now);
                if(HasConfirmedOpening())
                {
                    openingDangerRetreatRequested=false;
                    CompleteDynamicOpening(now,rewardConfirmed:true);
                    return true;
                }
                var cooldown=Math.Max(3.0,Math.Min(options.DangerWaitSeconds,6.0));
                openingDangerRetreatRequested=false;
                if(Vector3.Distance(game.Position,openingOrigin)>3.5f)
                {
                    BeginMove(openingOrigin,Phase.Opening,now,"脱战并稳定后重新评估宝箱周围安全，条件允许时返回交互。");
                    planAt=now+cooldown;
                }
                else
                {
                    Change(Phase.Opening,now,"脱战并稳定，短暂等待后重新评估宝箱周围安全。");
                    planAt=now+cooldown;
                }
                return true;
            }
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
        var navReady=host.NavigationReady(Navigator.Navex) || DualNav && host.NavigationReady(Navigator.Vnavmesh);
        if(now<escapeAt || host.NavigationBusy)return true;
        if(!navReady)
        {
            escapeBatchFailures++;
            escapeAt=now+Math.Min(10,2*escapeBatchFailures);
            AvoidNotice(now,"Navex 与备用 vnavmesh 均未就绪，保留候选并退避等待导航恢复。");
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
