using System.Numerics;

namespace CrescentPotBridge.Core;

/// <summary>All methods run on the game framework thread. No Lua, blocking waits, or XML execution.</summary>
public sealed partial class AutomationEngine(IAutomationHost host,PotClock? potClock=null)
{
    public const uint Island = 1252;
    public const uint NorthIsland = 1346;
    public const uint Village = 1278;
    public const uint City = 1185;
    public const uint CityAetheryte = 216;
    public const uint VillageAetheryte = 239;
    public Phase State { get; private set; } = Phase.Idle;
    public bool Active => State is not (Phase.Idle or Phase.Completed or Phase.Faulted);
    public PotSide Side { get; private set; } = PotSide.South;
    public string Detail { get; private set; } = "尚未启动。";
    public string PredictionDetail { get; private set; } = "尚未确认本岛下一罐。";
    public long RunId { get; private set; }
    public long ProbeId { get; private set; }
    public int RoundsCompleted { get; private set; }
    public int CoffersOpened { get; private set; }
    public int FateFailures { get; private set; }
    public int BocchiFarmsCompleted { get; private set; }
    public string BocchiDetail { get; private set; } = "尚未交接Bocchi寻宝。";
    public string RouteName => route?.Name ?? "";
    public int RouteProgress => routeIndex;
    public int RouteCount => route?.Steps.Length ?? 0;
    public TreasureRoute? CurrentRoute => route;
    private RunOptions options = new();
    public static bool IsIsland(uint territory) => territory is Island or NorthIsland;
    private EntryIsland currentIsland;
    public EntryIsland RunningIsland => currentIsland;
    private uint TargetIsland => currentIsland == EntryIsland.North ? NorthIsland : Island;
    private PotZone Zone => PotZones.For(currentIsland);
    private bool DualIsland => options.AfterPot == CompletionAction.SingleWorldDualIsland;
    private readonly DualIslandSearch dualSearch = new();
    private EntryIsland? pendingIsland;
    private bool comparisonArrival;
    public string DualIslandDetail => DualIsland ? dualSearch.Detail(currentUnix,options.ReentryRetries,options.ComparisonRetries) : "";
    public string CycleDetail { get; private set; } = "尚未评估下一罐等待。";
    public int ReentriesAttempted { get; private set; }
    private readonly IslandVisits islandVisits = new();
    public string IslandDetail => game.LoggedIn && game.Territory == TargetIsland ? islandVisits.Detail : "当前不在所选岛，未统计本岛重进次数。";
    public uint CurrentIslandId => game.LoggedIn && game.Territory == TargetIsland ? islandVisits.Current?.Id ?? 0 : 0;
    public int CurrentIslandReentries => CurrentIslandId != 0 ? islandVisits.Returns : 0;
    private bool adaptiveEvaluation, adaptiveExit;
    private long baselineSpawn;
    private string? timerSample;
    private double evaluationAt;
    private bool timerWaitReported;
    private uint approachFate;
    private double approachMissingAt = -1;
    private uint completedFate;
    private long completedAtUnix, currentUnix;
    private GameSnapshot game = new(false, false, 0, 0, false, false, false, false, false, Vector3.Zero, false, []);
    private double stateAt, nextAction, movementStarted, movementRetryAt, probeAt, noFateAt = -1, nextPrediction;
    private double choosingAt;
    private ulong character;
    private Vector3 destination, openingOrigin;
    private Phase afterMovement;
    private Navigator navigator = Navigator.Vnavmesh;
    public bool UsesNavex => Active && options.UsesNavex;
    private string teleport = "";
    private bool ownsNavigation, ownsBocchi, ownsBossMod, ownsOccs, battleStarted, currentPointProbe, reroll, dangerTravel, actualCoffer;
    private int movementRetries, carrotAttempts, openAttempts, openedThisRound;
    private ulong treasureId;
    private TreasureRoute? route;
    private int routeIndex;
    private string? linkerInstance;
    private bool exitRequested, waitingBattleStop, startupStopConfirmation, ownsTravel;
    public bool ExitRequested => exitRequested;
    private uint startupTerritory;
    private double stableSince = -1;
    private string roundReason = "";

    public bool Start(GameSnapshot snapshot, RunOptions runOptions, double now)
    {
        if (Active) return false;
        if (!snapshot.LoggedIn || !snapshot.Ready || snapshot.Dead || snapshot.InCombat || snapshot.Casting || snapshot.Zoning)
            return Reject("请在角色存活、空闲且读图结束后启动。");
        if (runOptions.NeedsSafePlans && (!float.IsFinite(runOptions.AggroMargin) || runOptions.AggroMargin is <0 or >12 ||
            !float.IsFinite(runOptions.ReplanSeconds) || runOptions.ReplanSeconds is <.5f or >5 || runOptions.DangerWaitSeconds is <5 or >120))
            return Reject("请检查北岛续罐避怪距离、重新规划及重试间隔。");
        if (!Enum.IsDefined(runOptions.TreasureNavigation)) return Reject("请选择有效的自主寻宝导航插件。");
        var dualMode = runOptions.AfterPot == CompletionAction.SingleWorldDualIsland;
        var runtimeNinjaDisabled = false;
        string? ninjaStartupNotice = null;
        if(runOptions.UsesNavex && (dualMode || runOptions.EntryIsland==EntryIsland.North))
        {
            var north=runOptions.North;
            if(north.RefinementSteps is <0 or >12)return Reject("北岛续罐补探步数应为0～12。");
            if(runOptions.NeedsSafePlans && north.UseNinja)
            {
                var curJob=host.ReadJob();
                if(north.HideRange is <15 or >60 || north.ClearRange<=north.HideRange || north.ClearRange>90)
                {
                    runtimeNinjaDisabled=true;
                    ninjaStartupNotice="忍者隐遁距离设置无效，本次运行临时禁用自动切忍者，继续使用常规避怪。";
                }
                else if(north.NinjaSet is <1 or >100)
                {
                    runtimeNinjaDisabled=true;
                    ninjaStartupNotice="忍者套装编号无效（需为 1～100），本次运行临时禁用自动切忍者，继续使用常规避怪。";
                }
                else if(north.CombatSet is <0 or >100)
                {
                    runtimeNinjaDisabled=true;
                    ninjaStartupNotice="恢复套装编号无效（需为 0～100），本次运行临时禁用自动切忍者，继续使用常规避怪。";
                }
                else if(curJob.Job>0)
                {
                    var ninjaJob=host.GearJob(north.NinjaSet);
                    if(ninjaJob!=30)
                    {
                        runtimeNinjaDisabled=true;
                        ninjaStartupNotice=$"忍者套装 {north.NinjaSet} 无效或对应职业不是忍者（当前读取职业={ninjaJob}），本次运行临时禁用自动切忍者，继续使用常规避怪。";
                    }
                    else if(north.CombatSet==0)
                    {
                        ninjaStartupNotice="未指定恢复套装，将自动记录切换忍者前的套装。建议手动指定常用战斗套装，以提高死亡复活后的恢复可靠性。";
                    }
                    else
                    {
                        var combatJob=host.GearJob(north.CombatSet);
                        if(combatJob==0)
                        {
                            runtimeNinjaDisabled=true;
                            ninjaStartupNotice=$"指定的恢复套装 {north.CombatSet} 不存在，本次运行临时禁用自动切忍者，继续使用常规避怪。";
                        }
                        else if(curJob.Job!=30 && combatJob!=curJob.Job)
                        {
                            runtimeNinjaDisabled=true;
                            ninjaStartupNotice=$"指定的恢复套装 {north.CombatSet}（职业 {combatJob}）与当前职业（{curJob.Job}）不一致，本次运行临时禁用自动切忍者，继续使用常规避怪。";
                        }
                    }
                }
                else if(north.CombatSet==0)
                {
                    ninjaStartupNotice="未指定恢复套装，将自动记录切换忍者前的套装。建议手动指定常用战斗套装，以提高死亡复活后的恢复可靠性。";
                }
            }
        }
        var initialIsland = dualMode && IsIsland(snapshot.Territory) ? snapshot.Territory == NorthIsland ? EntryIsland.North : EntryIsland.South : runOptions.EntryIsland;
        var target = initialIsland == EntryIsland.North ? NorthIsland : Island;
        if ((snapshot.InDuty || IsIsland(snapshot.Territory)) && snapshot.Territory != target)
            return Reject("当前副本与所选进岛区域不一致，请先退出副本，再按所选南岛/北岛启动。");
        if (!Enum.IsDefined(runOptions.AfterPot) || !Enum.IsDefined(runOptions.Controller) || !Enum.IsDefined(runOptions.EntryIsland) || !Enum.IsDefined(runOptions.Danger) || !Enum.IsDefined(runOptions.Selection) || runOptions.MaxRounds is < 0 or > 9999 || !double.IsFinite(runOptions.NavigationSeconds) || runOptions.NavigationSeconds is < 20 or > 600 ||
            runOptions.ComparisonRetries is < 0 or > 100 ||
            !double.IsFinite(runOptions.PrepositionSeconds) || runOptions.PrepositionSeconds is < 0 or > 1800 ||
            !double.IsFinite(runOptions.ManualWaitSeconds) || runOptions.ManualWaitSeconds is < 60 or > 7200 ||
            !double.IsFinite(runOptions.ReentrySeconds) || runOptions.ReentrySeconds is < 5 or > 300 ||
            !double.IsFinite(runOptions.LongWaitSeconds) || runOptions.LongWaitSeconds is < 0 or > 7200 || runOptions.ReentryRetries is < 0 or > 100 ||
            !double.IsFinite(runOptions.TreasureRoundSeconds) || runOptions.TreasureRoundSeconds is < 0 or > 7200)
            return Reject("配置中的时间或轮数不在允许范围。");
        if ((runOptions.EntryIsland == EntryIsland.North || dualMode) && runOptions.Controller == TreasureController.Assistant)
            return Reject("北岛及南北岛轮换请选择Bocchi或助手自主寻宝；助手旧路线只适用于南岛。");
        if (dualMode && runOptions.Selection != SelectionMode.Linker) return Reject("南北岛轮换请选择“自动计时 + 实际FATE”，自动选择预计最先刷新的罐子。");
        if(host.CurrencyTaskPending)return Reject("上次原生商店仍在收尾，请等待窗口和交互结束后启动。");
        if (!host.CheckDependencies(runOptions, true,
            !IsIsland(snapshot.Territory) && snapshot.Territory != Village, out var error)) return Reject(error);
        // Existing treasure status does not reveal whether it is the first pot or a reroll.
        // Do not move it to a guessed origin and consume its direction there.
        if (snapshot.HasTreasureStatus) return Reject("角色已有“指引财宝”。请先完成当前寻宝，再启动新一轮。");
        options = runOptions; currentIsland = initialIsland;
        navigator = Navigator.Vnavmesh;
        treasureRoundAt=-1;TreasureRoundsAbandoned=0;forcedVisitRecovery=false;failureRetryAt=0;
        pendingIsland = null; comparisonArrival = false; dualSearch.Reset(); dynamicSearch = null;
        RecoveryCount=DeathsRecovered=ReviveRequestsIssued=0;suppressedApproachFate=0;recoveringExit=false;
        ResetEntrySession();
        ResetCurrencySession();
        ClearGearRestoreOwnership();
        ResetHide();
        ClearConfirmedOpening();
        ClearOpeningInteractionEvidence();
        RuntimeNinjaDisabled = runtimeNinjaDisabled;
        openingDangerRetreatRequested = false;
        openingRetreating = false;
        if(ninjaStartupNotice!=null)host.Notify(ninjaStartupNotice);
        character = snapshot.CharacterId;
        game = snapshot;
        RunId++; ProbeId++;
        RoundsCompleted = CoffersOpened = FateFailures = openedThisRound = 0;
        BocchiFarmsCompleted = 0; BocchiDetail = "尚未交接Bocchi寻宝。";
        route = null; routeIndex = 0; reroll = dangerTravel = false; exitRequested = waitingBattleStop = false;
        linkerInstance = null;
        completedFate = 0; completedAtUnix = currentUnix = 0;
        adaptiveEvaluation = adaptiveExit = false;
        ReentriesAttempted = 0; baselineSpawn = 0;
        ResetTimingVisit();islandVisits.Reset(now); CycleDetail = "首次进岛后评估下一罐等待时间。";
        startupTerritory = snapshot.Territory;
        stableSince = -1;
        Change(Phase.PreparingStartup,now,"准备接管：停止Bocchi刷怪和自动运行，等待收尾。");
        if (!host.PrepareStartup(out startupStopConfirmation,out error)) { Fault(now,error); return false; }
        return Active;
    }

    private bool Reject(string text) { host.Notify(text, true); return false; }

    public void Stop(double now, string reason = "已停止。")
    {
        RunId++; ProbeId++;
        Cleanup();
        Change(Phase.Idle, now, reason);
    }
    public void Fault(double now, string reason)
    {
        if (CanRecoverFault()) { BeginRecovery(now,reason); return; }
        RunId++; ProbeId++;
        Cleanup();
        Change(Phase.Faulted, now, reason, true);
    }
    public void RequestExit() { if (Active) exitRequested = true; }

    public void Tick(GameSnapshot snapshot, double now, long unixNow)
    {
        game = snapshot;
        currentUnix = unixNow;
        if (!Active) return;
        if (!snapshot.LoggedIn || snapshot.CharacterId != character) { Fault(now, "角色已退出或切换，任务已停止。"); return; }
        ObserveEnteringTransition(snapshot, now);
        if(snapshot.Ready && !snapshot.Zoning && snapshot.Territory==TargetIsland)
        {
            if(State is not (Phase.PreparingStartup or Phase.Entering) &&
                islandVisits.Observe(snapshot.Territory,snapshot.ZoneServerId,now))host.Notify(islandVisits.Detail);
            ObservePot(now,unixNow);
        }
        else if(snapshot.Territory==Village && (pendingStart!=null || crowdIsland!=null))ResetTimingVisit();
        if((planId!=0 || BackupActive) && (snapshot.Zoning || !snapshot.Ready || snapshot.Territory!=TargetIsland))ResetSafeRoute();
        // Territory can be zero or already the destination before loading finishes.
        // Wait for an actual loaded region before treating an unplanned exit as final.
        if(snapshot.Zoning && snapshot.Territory!=TargetIsland ||
            !IsIsland(snapshot.Territory) && snapshot.Territory!=Village && !snapshot.Ready)
        {stableSince=-1;return;}
        if (State == Phase.ReturningFromIsland)
        {
            if(snapshot.Ready && !snapshot.Zoning && !snapshot.Dead && RestoreGear(now))return;
            TickUnplannedReturn(now); return;
        }
        if (State == Phase.Reviving) { TickReviving(now); return; }
        if (options.AutoRecoverNoTreasure && snapshot.Territory==Village && !snapshot.Zoning &&
            State is not (Phase.PreparingStartup or Phase.TravelingToCity or Phase.TravelingToVillage or Phase.Entering or Phase.Leaving or Phase.ReentryDelay or Phase.Recovering))
        {
            CancelCurrencyPurchase();StopOwnNavigation();StopBattle();stableSince=-1;RunId++;ProbeId++;
            Change(Phase.ReturningFromIsland,now,"检测到非助手计划的离岛，等待实际状态稳定后恢复；不计寻宝完成。");return;
        }
        if (snapshot.Dead)
        {
            CancelCurrencyPurchase();
            if (options.AutoRevive && snapshot.Territory == TargetIsland) { BeginReviving(now); return; }
            Fault(now, "角色已死亡，已停止导航和本插件启动的战斗，请复活后重新启动。"); return;
        }
        if(State!=Phase.CurrencyPurchase && host.CurrencyTaskPending)
        {
            StopOwnNavigation();
            Detail="等待上次原生商店及交互收尾，暂不派发移动、旅行或战斗。";
            return;
        }
        if (DualIsland && snapshot.Territory == TargetIsland && snapshot.ActiveFates.Any(Zone.IsPot))
            dualSearch.ForgetLatest(TargetIsland);
        var startupState = State is Phase.PreparingStartup or Phase.TravelingToCity or Phase.TravelingToVillage;
        var travelState = (State is Phase.Entering or Phase.Leaving or Phase.ReentryDelay) ||
            State==Phase.Recovering && (snapshot.Territory==Village || entryRecoveryActive && snapshot.Territory==City);
        if (!startupState && !travelState && snapshot.Territory != TargetIsland) { Fault(now, "已离开当前岛，任务已停止。"); return; }
        if (travelState && snapshot.Territory != TargetIsland && snapshot.Territory != Village &&
            !(State==Phase.Recovering && entryRecoveryActive && snapshot.Territory==City) && !snapshot.Zoning)
        { Fault(now, "进退岛期间进入了非所选区域，已停止。"); return; }
        if (startupState && snapshot.InDuty && snapshot.Territory != TargetIsland)
        { Fault(now,"准备或旅行期间进入了其他副本，已停止。"); return; }
        if (State == Phase.PreparingStartup && snapshot.Territory != startupTerritory && !snapshot.Zoning)
        { Fault(now,"接管期间区域意外变化，请在角色稳定后重新启动。"); return; }
        if (State == Phase.TravelingToCity && snapshot.Territory != startupTerritory && snapshot.Territory is not (City or Village) && !snapshot.Zoning ||
            State == Phase.TravelingToVillage && snapshot.Territory is not (City or Village) && !snapshot.Zoning)
        { Fault(now,"前往幻境村期间进入了非预期区域，已停止。"); return; }
        if (suppressedApproachFate!=0 && !snapshot.ActiveFates.Contains(suppressedApproachFate)) suppressedApproachFate=0;
        if (snapshot.Ready && !snapshot.Zoning && !battleStarted && IsApproachState && CheckMissedApproach(now)) return;
        // A stalled reroll or north combat escape must still honour the user's round deadline before a phase timeout.
        var northEscapeScope = options.UsesNavex && currentIsland==EntryIsland.North && escaping && (snapshot.HasTreasureStatus || OpeningNeedsSafety);
        if((NorthRun || northEscapeScope || WaitingGearRestore) && snapshot.Ready && !snapshot.Zoning && CheckTreasureRoundTimeout(now))return;
        if (!northEscapeScope && !WaitingGearRestore && now - stateAt > StateTimeout())
        {
            Fault(now,
                $"{Label(State)}超时，已停止，未将命令派发视为成功。");
            return;
        }
        if (snapshot.Zoning || !snapshot.Ready) { stableSince = -1; return; }
        if(!(NorthRun || northEscapeScope || WaitingGearRestore) && CheckTreasureRoundTimeout(now))return;
        if(HandleNorthSafety(now))return;
        if(State==Phase.CurrencyPurchase)
        {
            try{TickCurrencyPurchase(now);}
            catch(Exception ex){CloseCurrencyPurchase(now,"本次兑换异常，"+ex.GetType().Name+"，已停止购买并保留主循环。");}
            return;
        }
        
        if (exitRequested && startupState)
        { Stop(now,"已取消启动准备/前往幻境村，不追加进岛请求。"); return; }
        var finishingDelegatedTreasure = snapshot.HasTreasureStatus || State is Phase.Fighting or Phase.BocchiTreasure ||
            Dynamic && (State is Phase.Settling or Phase.Probe or Phase.AwaitingHint or Phase.SearchingCandidates or Phase.TreasureBlocked or Phase.Opening or Phase.AfterOpening);
        if (exitRequested && !finishingDelegatedTreasure && !snapshot.InCombat && !snapshot.Casting && State is not (Phase.PreparingExit or Phase.Leaving or Phase.ReentryDelay or Phase.Entering or Phase.AbandoningTreasure))
        {
            if (adaptiveEvaluation)
            {
                adaptiveExit = true; pendingIsland = null; nextAction = now + 4;
                Change(Phase.PreparingExit,now,"本轮已完成，按手动请求退岛。");
            }
            else FinishRound(now, "手动请求结束本轮。");
            return;
        }

        

        if (Dynamic && dynamicSearch != null && (State is Phase.SearchingCandidates or Phase.Probe or Phase.AwaitingHint or Phase.Opening or Phase.AfterOpening) &&
            now-dynamicStageAt > options.ManualWaitSeconds)
        { HoldTreasure(now,"本次宝箱搜索超过等待上限，等待恢复或人工接近"); return; }
        switch (State)
        {
            case Phase.TreasureBlocked:
                TickTreasureBlocked(now);
                break;
            case Phase.Recovering:
                TickRecovery(now);
                break;
            case Phase.SearchingCandidates:
                TickDynamicMove(now);
                break;
            case Phase.EvaluatingWait:
                TickEvaluateWait(now, unixNow);
                break;
            case Phase.PreparingStartup:
                TickPreparingStartup(now);
                break;
            case Phase.TravelingToCity:
                if (snapshot.Territory == Village)
                {
                    if (recoveringTravel && VillageCoordinates.IsAnomalous(snapshot.Position)) break;
                    if (TravelSettled(now,true)) { ownsTravel=false; recoveringTravel=false; BeginEntry(now); }
                    break;
                }
                if (!TravelSettled(now,snapshot.Territory == City && snapshot.NearCityAetheryte)) break;
                if (!host.BeginVillageTravel(out var villageError))
                {
                    if (recoveringTravel && CanRecoverEntryFault())
                        BeginEntryRecovery(now, EntryObservation.CoordinateAnomaly, "图莱尤拉都市传送失败：" + villageError);
                    else Fault(now,villageError);
                    break;
                }
                ownsTravel=true;
                Change(Phase.TravelingToVillage,now,"已确认抵达图莱尤拉水晶附近，等待通过都市传送网到达幻境村。");
                break;
            case Phase.TravelingToVillage:
                if (snapshot.Territory == Village && CheckStableVillageCoordinateAnomaly(now))
                {
                    if (CanRecoverEntryFault())
                        BeginEntryRecovery(now, EntryObservation.CoordinateAnomaly, "返回幻境村后仍检测到" + VillageCoordinates.Describe(snapshot.Position));
                    else Fault(now, "返回幻境村后坐标异常：" + VillageCoordinates.Describe(snapshot.Position));
                    break;
                }
                if (!TravelSettled(now,snapshot.Territory == Village && !VillageCoordinates.IsAnomalous(snapshot.Position))) break;
                ownsTravel=false;
                recoveringTravel=false;
                BeginEntry(now);
                break;
            case Phase.Entering:
                TickEntering(now);
                break;
            case Phase.Choosing:
                ChooseTarget(now, unixNow);
                break;
            case Phase.AbandoningTreasure:
                TickAbandonTreasure(now);
                break;
            case Phase.Teleporting:
                if (afterMovement == Phase.WaitingFate) { TickPotTeleport(now); break; }
                if (snapshot.InCombat || snapshot.Casting) break;
                if (now - stateAt >= 1 && (Vector3.Distance(snapshot.Position, PotZones.Aetherytes[teleport]) <= 35 ||
                    afterMovement == Phase.WaitingFate && Vector3.Distance(snapshot.Position, Zone.Center(Side)) <= 8))
                    Change(afterMovement, now, "已通过实际坐标确认传送抵达。");
                break;
            case Phase.Moving:
                TickMovement(now);
                break;
            case Phase.WaitingFate:
                TickWaitingFate(now);
                break;
            case Phase.Fighting:
                TickFighting(now);
                break;
            case Phase.BocchiTreasure:
                TickBocchiTreasure(now);
                break;
            case Phase.Settling:
                if (snapshot.InCombat || snapshot.Casting || now - stateAt < 4) break;
                if (waitingBattleStop && !host.BattleStopConfirmed) break;
                waitingBattleStop = false;
                if (!snapshot.HasTreasureStatus)
                {
                    if (now - stateAt < 12) break;
                    FateFailures++;
                    FinishRound(now, "FATE结束后未取得“指引财宝”，结束本轮。");
                    break;
                }
                StopBattle();
                route = null; reroll = false;
                if (Dynamic) { BeginDynamicSearch(now,false); break; }
                BeginMove(Zone.Center(Side), Phase.Probe, now, "返回罐子中心读取首次方向。");
                break;
            case Phase.Probe:
                TickProbe(now);
                break;
            case Phase.AwaitingHint:
                if (Dynamic) { TickDynamicHintWait(now); break; }
                if (now - probeAt > 6)
                {
                    if (carrotAttempts >= 4) Fault(now, "寻宝道具使用后没有收到新方向或发现财宝事件，请检查道具、状态及插件。");
                    else { nextAction = now + 1; Change(Phase.Probe, now, "没有收到提示，等待道具可用后重试。"); }
                }
                break;
            case Phase.RouteStep:
                TickRoute(now);
                break;
            case Phase.ManualDanger:
                if (!snapshot.HasTreasureStatus && now - stateAt > 5) FinishRound(now, "危险区寻宝状态已结束。");
                break;
            case Phase.Opening:
                TickOpening(now);
                break;
            case Phase.AfterOpening:
                TickAfterOpening(now);
                break;
            case Phase.SettlingRound:
                if (snapshot.InCombat || snapshot.Casting || snapshot.HasTreasureStatus || host.NavigationBusy || now < nextAction) break;
                if (waitingBattleStop && !host.BattleStopConfirmed) break;
                waitingBattleStop = false;
                RoundsCompleted++;
                islandVisits.BeginSearch();
                if (options.MaxRounds > 0 && RoundsCompleted >= options.MaxRounds)
                { Cleanup(); Change(Phase.Completed, now, $"已完成{RoundsCompleted}次罐子流程，达到上限，留在岛内。"); break; }
                ResetIsland(sameIsland: true);
                BeginAdaptiveSearch(now);
                break;
            case Phase.PreparingExit:
                if (snapshot.InCombat || snapshot.Casting || snapshot.HasTreasureStatus || host.NavigationBusy)
                { nextAction = now + 10; break; }
                if (now < nextAction) break;
                if (adaptiveExit && !recoveringExit && !exitRequested && !switchedToNinjaByAssistant && snapshot.ActiveFates.Any(Zone.IsPot))
                { adaptiveExit = false; AcceptIsland(now,"实际罐子FATE已出现，取消换岛，立即准备参战。"); break; }
                if (!host.CheckCombatOwnership(out _)) break;
                if (waitingBattleStop && !host.BattleStopConfirmed) break;
                waitingBattleStop = false;
                if (snapshot.Mounted) { host.Dismount(); nextAction = now + 2; break; }
                if (DualIsland && pendingIsland != null) dualSearch.BeginTransfer(now);
                if (!host.SendCommand("/pdr leaveduty")) { Fault(now, "DR退岛命令不可用。"); break; }
                Change(Phase.Leaving, now, "等待实际离岛。");
                break;
            case Phase.Leaving:
                if (snapshot.Territory == Village)
                {
                    islandVisits.Leave();
                    recoveringExit = false;
                    OnArrivedVillageWithPendingGearRestore();
                    if (adaptiveExit)
                    {
                        adaptiveExit = false;
                        if (exitRequested) { Cleanup(); Change(Phase.Completed,now,"已按请求退岛。"); break; }
                        if (pendingIsland is {} nextIsland)
                        {
                            currentIsland = nextIsland; pendingIsland = null;
                            ReentriesAttempted = dualSearch.RetryCount(TargetIsland); baselineSpawn = 0;
                        }
                        Change(Phase.ReentryDelay,now,$"等待重新进{(currentIsland == EntryIsland.North ? "北岛" : "南岛")}；本次尝试不计作完成一轮寻宝。");
                        break;
                    }
                    RoundsCompleted++;
                    islandVisits.BeginSearch();
                    host.Notify($"第{RoundsCompleted}轮结束，Bocchi报告完成{BocchiFarmsCompleted}轮寻宝；助手直接确认开箱{CoffersOpened}个。{roundReason}");
                    host.RestoreMarkers();
                    Cleanup();
                    Change(Phase.Completed, now, "设定流程已完成。");
                }
                break;
            case Phase.ReentryDelay:
                if (exitRequested) { Cleanup(); Change(Phase.Completed,now,"已取消再次进岛，留在幻境村。"); break; }
                if (IsIsland(snapshot.Territory)) { Fault(now, "重新进岛前检测到外部插件已进岛，请重新启动。"); break; }
                if (snapshot.Territory == Village && CheckStableVillageCoordinateAnomaly(now))
                {
                    if (CanRecoverEntryFault())
                        BeginEntryRecovery(now, EntryObservation.CoordinateAnomaly, VillageCoordinates.Describe(snapshot.Position));
                    else Fault(now, "重新进岛前检测到" + VillageCoordinates.Describe(snapshot.Position));
                    break;
                }
                if (now - stateAt >= options.ReentrySeconds) BeginEntry(now);
                break;
        }
    }

    private void TickPreparingStartup(double now)
    {
        if (game.InCombat || game.Casting || host.NavigationBusy ||
            startupStopConfirmation && !host.BattleStopConfirmed || !host.CheckCombatOwnership(out _))
        { stableSince=-1; return; }
        if (stableSince < 0) stableSince=now;
        if (now - stateAt < 4 || now - stableSince < 3) return;
        if (game.Territory == TargetIsland) { OnIslandArrival(now); return; }
        if (game.Territory == Village) { BeginEntry(now); return; }
        if (!host.BeginCityTravel(out var error)) { Fault(now,error); return; }
        ownsTravel=true;
        Change(Phase.TravelingToCity,now,"Lifestream请求传送到图莱尤拉主水晶；需确认实际区域、水晶距离及旅行空闲。");
    }
    private bool TravelSettled(double now,bool arrived)
    {
        if (!arrived || game.InCombat || game.Casting || game.Zoning || host.TravelBusy)
        { stableSince=-1; return false; }
        if (stableSince < 0) stableSince=now;
        return now-stateAt >= 2 && now-stableSince >= 2;
    }

    private void Choose(double now)
    {
        choosingAt = now; nextPrediction = now;
        Change(Phase.Choosing, now, "读取实际FATE、同岛实测、Bocchi众包及Linker计时。");
    }
    private void ChooseTarget(double now, long unixNow)
    {
        var live = game.ActiveFates.FirstOrDefault(id => Zone.IsPot(id) && id != suppressedApproachFate);
        if (live != 0) { PredictionDetail=$"实际 FATE {live} 已出现。";TravelToPot(Zone.SideForFate(live), now); return; }
        if (options.Selection != SelectionMode.Linker)
        { TravelToPot(options.Selection == SelectionMode.North ? PotSide.North : PotSide.South, now); return; }
        if (now < nextPrediction) return;
        nextPrediction = now + 2;
        var prediction=PreferredPrediction(unixNow,out var preferredKey);
        if(prediction==null && AwaitingCrowd(now))return;
        var linker=prediction==null?host.ReadLinker():null;
        if(linker is {Available:true})
        {
            // Linker's key is LastFateHash from CurrentTracker/UpcomingTracker. It can
            // change as tracker data syncs; it is not an immutable physical instance ID.
            var changed = linkerInstance != null && linker.InstanceKey != linkerInstance;
            linkerInstance = linker.InstanceKey;
            if (changed)
            {
                PredictionDetail = "Eureka Linker跟踪记录已更新，等待下一次读数稳定后重新计算。";
                host.Notify(PredictionDetail);
                return;
            }
        }
        if(linker!=null)
        {
            timerSample=null;
            prediction=PotPredictor.Select(linker,unixNow,currentIsland,completedFate);
        }
        if(preferredKey!=null && preferredKey!=timerSample)
        {
            timerSample=preferredKey;PredictionDetail=$"正在核对{prediction!.Source}。";return;
        }
        PredictionDetail = prediction == null ? linker?.Detail + "；暂无有效刷新记录。" :
            $"{prediction.Source}：{Routes.SideName(prediction.Side)}；预计等待{Math.Max(0, (prediction.ExpectedSpawn ?? unixNow) - unixNow)}秒；提前{options.PrepositionSeconds:0}秒出发，距离出发{Math.Max(0, (prediction.ExpectedSpawn ?? unixNow) - unixNow - options.PrepositionSeconds):0}秒。";
        if (prediction != null)
        {
            if (completedFate != 0 && !prediction.Alive && prediction.ExpectedSpawn <= completedAtUnix)
            { PredictionDetail += " 等待更新本轮刷新记录，避免重复追赶已结束的罐子。"; return; }
            if (prediction.Alive || prediction.ExpectedSpawn <= unixNow + options.PrepositionSeconds)
            {
                host.Notify($"{prediction.Source}，准备前往{Routes.SideName(prediction.Side)}：预计{Math.Max(0, (prediction.ExpectedSpawn ?? unixNow) - unixNow)}秒后刷新，提前出发阈值{options.PrepositionSeconds:0}秒；实际FATE出现后才启动Bocchi战斗。");
                TravelToPot(prediction.Side, now);
            }
            return;
        }
        if (completedFate != 0) { PredictionDetail += " 已完成本轮，等待新计时或实际FATE，不猜测重新启动旧罐子。"; return; }
        if (now - choosingAt < 10) return;
        // No usable record: loaded players can only be a fallback heuristic.
        var north = host.CountOtherPlayers(Zone.Center(PotSide.North), 80);
        var south = host.CountOtherPlayers(Zone.Center(PotSide.South), 80);
        PredictionDetail += $" 已加载对象范围内人数：北{north}/南{south}，仅作候补选择。";
        TravelToPot(north > south ? PotSide.North : PotSide.South, now);
    }
    private void TravelToPot(PotSide side, double now)
    {
        StopBattle(); StopOwnNavigation();
        navigator = Navigator.Vnavmesh;
        treasureRoundAt=-1; Side = side; battleStarted = false; noFateAt = -1;
        approachFate = game.ActiveFates.FirstOrDefault(id => id == Zone.FateId(side)); approachMissingAt = -1;
        route = null; routeIndex = 0;
        if (Vector3.Distance(game.Position, Zone.Center(side)) <= 8)
        { Change(Phase.WaitingFate, now, "已在所选罐子中心附近，直接等待实际FATE。"); return; }
        BeginTeleport(Zone.Aetheryte(side), Phase.WaitingFate, now);
        // WaitingFate ensures actual movement to center before enabling any battle automation.
    }
    private bool CheckMissedApproach(double now)
    {
        var live = game.ActiveFates.FirstOrDefault(id => Zone.IsPot(id) && id != suppressedApproachFate);
        if (live != 0)
        {
            approachFate = live; approachMissingAt = -1;
            return false;
        }
        // A prediction that has not spawned is not a missed event.
        if (approachFate == 0) return false;
        if (approachMissingAt < 0) approachMissingAt = now;
        if (now - approachMissingAt < 3 || game.InCombat || game.Casting || game.HasTreasureStatus ||
            !host.CheckCombatOwnership(out _)) return false;
        if (State == Phase.Teleporting && (potTeleportAttempts>0 && now-potTeleportLastRequest<8 || !host.CanIslandTeleport(out _))) return false;
        var missed = approachFate;
        approachFate = 0; approachMissingAt = -1;
        StopOwnNavigation();
        // Suppress the departed FATE's stale Linker Alive flag without claiming a reward.
        completedFate = missed; completedAtUnix = currentUnix;
        host.Notify($"途中罐子FATE {missed}已持续消失，尚未交接战斗且没有财宝状态；取消旧导航，重新读取下一罐计时，不计完成轮次。");
        // A missed FATE must not reset any search allowance.
        adaptiveEvaluation = true; adaptiveExit = false; baselineSpawn = 0;
        BeginWaitEvaluation(now);
        return true;
    }
    private void TickWaitingFate(double now)
    {
        if (game.InCombat || game.Casting) return;
        var live = game.ActiveFates.FirstOrDefault(id => Zone.IsPot(id) && id != suppressedApproachFate);
        if (live != 0 && Zone.SideForFate(live) != Side) { TravelToPot(Zone.SideForFate(live), now); return; }
        if (Vector3.Distance(game.Position, Zone.Center(Side)) > 8)
        { BeginMove(Zone.Center(Side), Phase.WaitingFate, now, $"前往{Routes.SideName(Side)}中心。"); return; }
        if (game.Mounted) { if (now >= nextAction) { host.Dismount(); nextAction = now + 2; } return; }
        if (live == 0) return;
        if (host.NavigationBusy) return;
        // Settings may have changed since Start while we were waiting for the spawn.
        if (!host.CheckDependencies(options, false, false, out var dependencyError)) { Fault(now, dependencyError); return; }
        if (!host.CheckCombatOwnership(out var error)) { Fault(now, error); return; }
        if (options.Controller == TreasureController.Bocchi && !host.BeginBocchiObservation(Zone.FateId(Side), out error))
        { Fault(now, error); return; }
        if (options.UseOccs)
        {
            ownsOccs = true;
            if (!host.SendCommand("/occs on")) { Fault(now, "启动现有循环/occs失败。"); return; }
        }
        if (options.DisableAeTargetSelector && !host.SendCommand("/aeTargetSelector off"))
        { Fault(now, "关闭AE自动选目标失败。"); return; }
        if (options.UseBossMod)
        {
            ownsBossMod = true;
            if (!host.SendCommand("/bmrai on")) { Fault(now, "启动BMR AI失败。"); return; }
        }
        ownsBocchi = true;
        if (!host.SendCommand("/bocchiillegal on")) { Fault(now, "启动Bocchi罐子战斗失败。"); return; }
        battleStarted = true; noFateAt = -1;
        nextAction = now;
        Change(Phase.Fighting, now, options.Controller == TreasureController.Bocchi ?
            "已交给Bocchi：连续完成战斗、宝箱和触发后的续罐；FATE结束时保持Bocchi运行。" :
            "交给Bocchi和现有战斗插件；监听实际FATE结束。");
    }
    private void TickFighting(double now)
    {
        if (game.ActiveFates.Contains(Zone.FateId(Side)))
        {
            noFateAt = -1;
            return;
        }
        if (!battleStarted) { Fault(now, "战斗状态异常。"); return; }
        if (noFateAt < 0) { noFateAt = now;treasureRoundAt=now; }
        if (now - noFateAt < 3 || game.InCombat || game.Casting) return;
        if (options.Controller == TreasureController.Bocchi)
        {
            Change(Phase.BocchiTreasure, now, "罐子FATE已结束，保持Bocchi运行，等待首次宝箱及可能的续罐全部完成。");
            return;
        }
        // Cancel the battle controller once; do not start navigation while it can still move us.
        StopBattle();
        Change(Phase.Settling, now, "FATE已消失，等待战后状态结算及外部任务收尾。");
    }
    private void TickBocchiTreasure(double now)
    {
        var result = host.ReadBocchiObservation();
        BocchiDetail = result.Detail + (result.UnreachablePads > 0 ? $"；Bocchi/vnav已报告{result.UnreachablePads}次候选点不可达：{result.LastUnreachable}" : "");
        if (result.Error.Length > 0) { Fault(now, result.Error); return; }
        if (result.Finished && !result.Success)
        { Fault(now, "Bocchi寻宝未正常完成：" + result.Detail + "。已停止并留在岛内供检查。"); return; }
        if (!result.Started && now - stateAt > 60)
        { Fault(now, "FATE结束60秒后仍未观察到本轮Bocchi寻宝开始。请检查指引财宝、Bocchi运行及INFO日志；已停止并留在岛内。"); return; }
        if (!result.Started || !result.Finished || !result.Success || game.HasTreasureStatus || game.InCombat || game.Casting || game.ActiveFates.Contains(Zone.FateId(Side)))
        { stableSince = -1; return; }
        // A transient status loss during a reroll or reward transition must not trigger exit.
        if (stableSince < 0) stableSince = now;
        if (now - stableSince < 10) return;
        BocchiFarmsCompleted++;
        FinishRound(now, "本轮Bocchi报告开箱完成，指引财宝连续10秒结束。");
    }
    private void TickProbe(double now)
    {
        if (Dynamic) { TickDynamicProbe(now); return; }
        if (!game.HasTreasureStatus) { FinishRound(now, "“指引财宝”已结束。"); return; }
        if (game.InCombat || game.Casting || now < nextAction) return;
        if (game.Mounted) { host.Dismount(); nextAction = now + 1.5; return; }
        if (host.NavigationBusy) { StopOwnNavigation(); nextAction = now + .5; return; }
        ProbeId++; probeAt = now;
        var reservedProbe = ProbeId;
        Change(Phase.AwaitingHint, now, "已记录本次探测，等待任务道具的原生提示确认。");
        if (!host.UseTreasureItem())
        {
            if (State != Phase.AwaitingHint || ProbeId != reservedProbe) return;
            carrotAttempts++; nextAction = now + 2;
            if (carrotAttempts >= 4) Fault(now, "任务道具接口连续不可用，请检查任务道具2003296。");
            else Change(Phase.Probe, now, "任务道具接口不可用，等待后有限重试。");
            return;
        }
        if (State == Phase.AwaitingHint && ProbeId == reservedProbe) carrotAttempts++;
    }
    public void HandleHint(TreasureHint hint, long run, long probe, double observedAt, double now)
    {
        if (Dynamic) { HandleDynamicHint(hint,run,probe,observedAt,now); return; }
        if (hint.Kind is HintKind.SecondChance or HintKind.Expired or HintKind.Reward) return;
        if (!Active || run != RunId || game.Territory != Island || game.Zoning || observedAt < stateAt - .01) return;
        if (hint.Kind == HintKind.Found && State == Phase.ManualDanger)
        { BeginOpening(now); return; }
        if (State != Phase.AwaitingHint || probe != ProbeId || observedAt < probeAt || now - observedAt > 8) return;
        carrotAttempts = 0;
        if (hint.Kind == HintKind.Found) { BeginOpening(now); return; }
        if (route != null)
        {
            // During a known route, directions change as we move. They must not restart the route.
            nextAction = now + 1;
            Change(Phase.RouteStep, now, "本候选点未发现财宝，继续下一点。");
            return;
        }
        route = Routes.Find(reroll ? PotSide.Reroll : Side, hint.Direction);
        if (route == null) { Fault(now, $"缺少{Routes.SideName(reroll ? PotSide.Reroll : Side)}-{Routes.DirectionName(hint.Direction)}路线，未猜测其他路线。"); return; }
        routeIndex = 0; nextAction = now;
        Change(Phase.RouteStep, now, $"方向已确认，开始{route.Name}。");
    }
    private void TickRoute(double now)
    {
        if (!game.HasTreasureStatus) { FinishRound(now, "寻宝状态已结束。"); return; }
        if (game.InCombat || game.Casting || now < nextAction) return;
        if (route == null) { Fault(now, "路线数据为空。"); return; }
        if (routeIndex >= route.Steps.Length)
        {
            if (route.DangerPoints.Length == 0) { Fault(now, "所有已知候选点均未发现财宝，已停止供检查。"); return; }
            if (options.Danger == DangerPolicy.Abandon) { FinishRound(now, "已按设置放弃危险区宝箱。", forceExit: true); return; }
            host.ShowDanger(route.DangerPoints);
            if (route.DangerApproach != null && !dangerTravel)
            { dangerTravel = true; BeginMove(route.DangerApproach.Position, Phase.ManualDanger, now, "前往危险区等候点，之后由你手动寻宝。"); }
            else Change(Phase.ManualDanger, now, $"危险点{route.DangerPoints.Length}个：本地场标与坐标列表已显示，等待手动寻宝。");
            return;
        }
        var step = route.Steps[routeIndex++];
        if (!string.IsNullOrEmpty(step.Teleport)) { BeginTeleport(step.Teleport, Phase.RouteStep, now); return; }
        if (step.Point == null) { Fault(now, "路线步骤缺少坐标。"); return; }
        currentPointProbe = step.Point.Probe;
        carrotAttempts = 0;
        BeginMove(step.Point.Position, currentPointProbe ? Phase.Probe : Phase.RouteStep, now,
            $"{route.Name}：步骤{routeIndex}/{route.Steps.Length}{(currentPointProbe ? "，到位后检测" : "，绕路点")}。");
    }
    private void BeginOpening(double now)
    {
        StopBattle(); StopOwnNavigation(); host.RestoreMarkers();
        treasureId = 0; actualCoffer = false; openAttempts = 0; nextAction = now + 1;
        openingDangerRetreatRequested = false;
        openingRetreating = false;
        ClearConfirmedOpening();
        ClearOpeningInteractionEvidence();
        openingOrigin = Dynamic ? dynamicProbeOrigin : game.Position;
        if(Dynamic){dynamicInteractionAt=dynamicFirstInteractionAt=dynamicRewardAt=-100;dynamicRewardObject=0;}
        Change(Phase.Opening, now, "已发现财宝，识别附近可交互宝箱。");
    }
    private void TickOpening(double now)
    {
        if (Dynamic) { TickDynamicOpening(now); return; }
        if (Vector3.Distance(game.Position,openingOrigin) > 12)
        { Fault(now,"开箱过程中角色离开发现点，未将远离导致的对象消失计为开箱完成。"); return; }
        if (game.InCombat || game.Casting || now < nextAction) return;
        if (game.Mounted) { host.Dismount(); nextAction = now + 1.5; return; }
        if (treasureId != 0 && !host.TreasureStillPresent(treasureId))
        {
            if (!actualCoffer) { treasureId = 0; nextAction = now + 1; return; }
            CoffersOpened++; openedThisRound++;
            nextAction = now + 3;
            Change(Phase.AfterOpening, now, "已确认被交互宝箱消失或处于已开启状态，检查是否续罐。");
            return;
        }
        if (openAttempts >= 30) { Fault(now, "开箱未得到完成确认，停止以避免无限交互。"); return; }
        if (host.TryInteractTreasure(out var id, out var coffer)) { treasureId = id; actualCoffer = coffer; }
        openAttempts++; nextAction = now + 2;
    }
    private void TickAfterOpening(double now)
    {
        if (Dynamic) { TickDynamicAfterOpening(now); return; }
        if (game.InCombat || game.Casting || now < nextAction) return;
        if (!game.HasTreasureStatus)
        {
            if (now - stateAt < 6) return;
            FinishRound(now, "寻宝完成，无续罐状态。"); return;
        }
        if (openedThisRound >= 5) { Fault(now, "同轮续罐次数异常，已停止检查。"); return; }
        reroll = true; route = null; routeIndex = 0; dangerTravel = false; carrotAttempts = 0;
        BeginTeleport("水晶洞窟", Phase.Probe, now);
    }
    private void BeginTeleport(string name, Phase after, double now)
    {
        if (!PotZones.Aetherytes.ContainsKey(name)) { Fault(now, "未知传送点：" + name); return; }
        StopOwnNavigation();
        if (game.InCombat || game.Casting) { Fault(now, "角色忙碌时未执行传送。"); return; }
        if (after == Phase.WaitingFate)
        {
            teleport=name;afterMovement=after;campIpcTried=false;potTeleportAttempts=0;potTeleportLastRequest=-100;potTeleportReadySince=-1;
            ResetNorthPotTravel(now);
            Change(Phase.Teleporting,now,$"准备传送到{name}，先等待进岛加载及动作状态稳定；命令派发后仍核对实际坐标。");return;
        }
        if (!host.SendCommand("/pdr ptp " + name)) { Fault(now, "DR传送命令派发失败。"); return; }
        teleport = name; afterMovement = after;
        Change(Phase.Teleporting, now, $"等待传送到{name}，需实际位置确认。");
    }
    private void BeginMove(Vector3 point, Phase after, double now, string detail)
    {
        if (!Routes.Finite(point)) { Fault(now, "无效导航坐标。"); return; }
        navigator = Dynamic && after == Phase.Opening ? options.TreasureNavigation : Navigator.Vnavmesh;
        destination = point; afterMovement = after;
        movementStarted = now; movementRetryAt = now; movementRetries = 0;ResetMountWait();
        Change(Phase.Moving, now, detail);
        if (after==Phase.Opening && PlannedTreasure) return;
        StartMovement(now);
    }
    private void StartMovement(double now)
    {
        if (host.NavigationBusy || !host.NavigationReady(navigator)) { movementRetryAt = now + 1; return; }
        if (game.InCombat || game.Casting) return;
        if (!PrepareMovementMount(now,Vector3.Distance(game.Position,destination))) { movementRetryAt=now+.2;return; }
        ownsNavigation = host.Navigate(destination,navigator);
        if (!ownsNavigation) { Fault(now, $"{navigator}寻路请求失败。"); return; }
        movementRetries++; movementRetryAt = now + 3;
    }
    private void TickMovement(double now)
    {
        if (afterMovement==Phase.Opening && PlannedTreasure)
        {
            TryLatchOpeningConfirmation(now);
            if(HasConfirmedOpening())
            {
                openingRetreating=false;
                CompleteDynamicOpening(now,rewardConfirmed:true);
                return;
            }
            if(!DynamicReady(now,false,true))return;
            if(openingRetreating)
            {
                if(Vector3.Distance(game.Position,destination)<=3.5f && ClearAt(game.Position,now))
                {
                    var cooldown=Math.Max(3.0,Math.Min(options.DangerWaitSeconds,6.0));
                    StopOwnNavigation();
                    openingRetreating=false;
                    destination=openingOrigin;
                    movementStarted=now;
                    planAt=now+cooldown;
                    TreasureDetail="已退避至安全位置，等待短暂冷却后重新评估宝箱周围安全。";
                    return;
                }
                if(now-movementStarted>Math.Min(options.NavigationSeconds,45) || !GuardedMove(now,destination,opening:false,precise:true))
                {
                    var cooldown=Math.Max(3.0,Math.Min(options.DangerWaitSeconds,6.0));
                    ResetSafeRoute();
                    openingRetreating=false;
                    Change(Phase.Opening,now,"安全退避结束，短暂等待后重新评估宝箱周围安全。");
                    planAt=now+cooldown;
                }
                return;
            }
            if(Vector3.Distance(game.Position,destination)<=3.5f && ClearAt(game.Position,now))
            {StopOwnNavigation();nextAction=now+.5;Change(Phase.Opening,now,"已安全返回宝箱附近。");return;}
            if(now-movementStarted>options.NavigationSeconds){Fault(now,"复活后返回宝箱超时。");return;}
            if(!GuardedMove(now,destination)){ResetSafeRoute();planAt=now+Math.Max(3.0,Math.Min(options.DangerWaitSeconds,6.0));}
            return;
        }
        // Actual game FATE takes priority over a predicted side only while travelling to that pot.
        if (afterMovement == Phase.WaitingFate)
        {
            var live = game.ActiveFates.FirstOrDefault(id => Zone.IsPot(id) && id != suppressedApproachFate);
            if (live != 0 && Zone.SideForFate(live) != Side && !game.InCombat && !game.Casting)
            { TravelToPot(Zone.SideForFate(live), now); return; }
        }
        if (game.InCombat || game.Casting) return;
        var distance = Vector3.Distance(game.Position, destination);
        if (distance <= 3.5f)
        {
            StopOwnNavigation(); nextAction = now + .5;
            Change(afterMovement, now, $"已实际到位，距目标{distance:F1}米。");
            return;
        }
        if (now - movementStarted > options.NavigationSeconds) { Fault(now, "导航累计超时，未跳过未抵达的点。"); return; }
        if (now < movementRetryAt || host.NavigationBusy) return;
        if (movementRetries >= 3) { Fault(now, "导航停止但位置未到，3次请求后停止。"); return; }
        StartMovement(now);
    }
    private void FinishRound(double now, string reason, bool forceExit = false)
    {
        StopBattle(); StopOwnNavigation(); host.RestoreMarkers();
        roundReason = reason; nextAction = now + 4;
        completedFate = Zone.FateId(Side); completedAtUnix = currentUnix;
        var leave = forceExit || exitRequested;
        Change(leave ? Phase.PreparingExit : Phase.SettlingRound, now,
            reason + (leave ? " 等待空闲后退岛。" : " 等待Bocchi收尾后读取下一罐计时，决定留岛或换岛。"));
    }
    private void BeginAdaptiveSearch(double now)
    {
        adaptiveEvaluation = true; adaptiveExit = false;
        ReentriesAttempted = 0; baselineSpawn = 0;
        if (DualIsland) { dualSearch.BeginSearch(); pendingIsland = null; comparisonArrival = false; }
        islandVisits.BeginSearch();
        if (RoundsCompleted > 0) host.Notify("本轮寻宝与Bocchi收尾已完成，已重置找岛重试次数及各岛重进计数。");
        BeginWaitEvaluation(now);
    }
    private void BeginWaitEvaluation(double now)
    {
        PredictionDetail="正在评估本岛计时。";timerSample = null; timerWaitReported = false; nextPrediction = now + 10; evaluationAt = now;
        CycleDetail = RoundsCompleted == 0 ? "首次启动找岛：确认下一罐等待时间。" : "本轮寻宝结束：重新评估下一罐等待时间。";
        Change(Phase.EvaluatingWait,now,"等待实测缓存、众包或 Linker 计时稳定，实际 FATE 和当前寻宝优先。");
    }
    private void AcceptIsland(double now,string reason)
    {
        CycleDetail = reason;
        pendingIsland = null; comparisonArrival = false;
        host.Notify(reason);
        adaptiveEvaluation = adaptiveExit = false;
        Choose(now);
    }
    private void ContinueTimerObservation(double now)
    {
        // Missing or changing data postpones this decision; it must not accept the
        // island and discard the adaptive search before Linker's cache catches up.
        CycleDetail += " 留岛持续观察，计时稳定后自动评估，无需重启。";
        if (now - evaluationAt < 60 || timerWaitReported) return;
        timerWaitReported = true;
        Detail = CycleDetail;
        host.Notify(Detail);
    }
    private void TickEvaluateWait(double now,long unixNow)
    {
        if (game.HasTreasureStatus || game.InCombat || game.Casting || host.NavigationBusy || !host.CheckCombatOwnership(out _))
        { evaluationAt = now; timerSample = null; nextPrediction = now + 10; return; }
        if (game.ActiveFates.Any(id => Zone.IsPot(id) && id != suppressedApproachFate)) { AcceptIsland(now,"实际罐子FATE已出现，留岛参战。"); return; }
        if (now < nextPrediction) return;
        nextPrediction = now + 2;
        var prediction=PreferredPrediction(unixNow,out var sample);
        if(prediction==null && AwaitingCrowd(now)){timerSample=null;return;}
        if(prediction==null)
        {
            var linker=host.ReadLinker();
            // An Alive flag without a native FATE is not evidence of zero waiting time.
            var timers=linker with {Timers=linker.Timers.Select(t=>t with {Alive=false}).ToArray()};
            prediction=PotPredictor.Select(timers,unixNow,currentIsland);
            sample=$"linker/{TargetIsland}/{CurrentIslandId}/{linker.InstanceKey}/{prediction?.Side}/{prediction?.ExpectedSpawn}";
        }
        if(TryBeginCurrencyPurchase(now,unixNow,prediction))return;
        var expected = prediction?.ExpectedSpawn ?? 0;
        if (prediction==null || expected <= unixNow || completedFate != 0 && expected <= completedAtUnix)
        {
            timerSample = null;
            if (DualIsland) dualSearch.ForgetLatest(TargetIsland);
            CycleDetail = PredictionDetail = "实测、众包和 Linker 均无有效计时，暂不退岛。";
            ContinueTimerObservation(now);
            return;
        }
        PredictionDetail=$"{prediction.Source}，预计{Routes.SideName(prediction.Side)} {DateTimeOffset.FromUnixTimeSeconds(expected).ToLocalTime():HH:mm:ss} 刷新。";
        if (sample != timerSample)
        {
            timerSample = sample;
            CycleDetail = "正在确认计时读数稳定。";
            ContinueTimerObservation(now);
            return;
        }
        if (DualIsland)
        {
            if (islandVisits.Current is {} identity) dualSearch.Observe(identity,expected,unixNow);
            else
            {
                dualSearch.ForgetLatest(TargetIsland);
                // The ID can arrive later than Linker's timer. Give it the same bounded observation window.
                if (now-evaluationAt < 60)
                { CycleDetail = "计时已稳定，等待DR确认当前岛ID后记录南北岛计时。"; return; }
            }
        }
        var wait = expected - unixNow;
        var islandCount = CurrentIslandId != 0 ? $"当前岛ID {CurrentIslandId}，本岛已重进{CurrentIslandReentries}次" : "当前岛ID未知，本岛重进次数待确认";
        CycleDetail = $"{prediction.Source}，预计等待{wait}秒，长等待阈值{options.LongWaitSeconds:0}秒；{islandCount}；本轮找岛重试{ReentriesAttempted}/{options.ReentryRetries}次。";
        host.Notify(CycleDetail);
        if (DualIsland && dualSearch.ComparisonTarget is {} target)
        {
            if (comparisonArrival && TryComparisonRetry(target, expected, unixNow, now)) return;
            AcceptIsland(now,$"比较返回后留在当前岛，不再往返。额外重试{dualSearch.ComparisonAttempts}/{options.ComparisonRetries}次。");
            return;
        }
        if (wait <= options.LongWaitSeconds) { AcceptIsland(now,"等待时间未超过阈值，留岛等下一罐。"); return; }
        if (baselineSpawn != 0 && expected < baselineSpawn)
        { AcceptIsland(now,$"刷新时刻比重进前提前{baselineSpawn-expected}秒，接受当前岛，继续等待下一罐。"); return; }
        var hasComparison = baselineSpawn != 0;
        if (!hasComparison) baselineSpawn = expected;
        if (ReentriesAttempted < options.ReentryRetries)
        {
            ReentriesAttempted++;
            if (DualIsland) dualSearch.CountRetry(TargetIsland);
            CycleDetail += hasComparison ? " 刷新时刻没有提前，准备退岛重进。" : " 等待超过阈值，准备退岛重进。";
            adaptiveExit = true; pendingIsland = null; nextAction = now + 4;
            Change(Phase.PreparingExit,now,CycleDetail);
            return;
        }
        if (DualIsland)
        {
            dualSearch.Exhaust(TargetIsland);
            var other = currentIsland == EntryIsland.North ? EntryIsland.South : EntryIsland.North;
            var otherTerritory = other == EntryIsland.North ? NorthIsland : Island;
            if (!dualSearch.Exhausted(otherTerritory))
            {
                QueueIslandSwitch(other,now,$"当前{(currentIsland == EntryIsland.North ? "北岛" : "南岛")}重试已达上限，改去{(other == EntryIsland.North ? "北岛" : "南岛")}，该区域有独立的{options.ReentryRetries}次重试额度。");
                return;
            }
            var earlier = CurrentIslandId == 0 ? null : dualSearch.EarlierOther(TargetIsland,expected,unixNow);
            if (earlier != null)
            {
                dualSearch.BeginComparison(earlier); comparisonArrival = true;
                QueueIslandSwitch(other,now,$"南北岛重试均已用尽；另一边最近岛ID {earlier.Island.Id}的预计刷新早{expected-earlier.ExpectedSpawn}秒，距刷新{earlier.ExpectedSpawn-unixNow}秒，切换及确认计时预留{dualSearch.TransferSeconds}秒。尝试返回该区域一次，到达后核对实际ID和计时。");
                return;
            }
            AcceptIsland(now,"南北岛重试均已用尽；另一边没有有效且来得及抵达的更早记录，留在当前岛继续运行，完成全部寻宝后再评估。");
            return;
        }
        AcceptIsland(now,"本轮重试次数已用尽，继续留岛等待下一罐；插件保持运行，完成下一轮寻宝后重新评估。");
    }
    private bool TryComparisonRetry(IslandTimerRecord target,long expected,long unixNow,double now)
    {
        // Only a confirmed mismatch on the return leg can spend this separate allowance.
        if (islandVisits.Current is not {} actual || actual.Territory != target.Island.Territory ||
            actual == target.Island || !target.IsValidAt(unixNow) || expected <= target.ExpectedSpawn ||
            expected - unixNow <= options.LongWaitSeconds || dualSearch.ComparisonAttempts >= options.ComparisonRetries)
            return false;

        dualSearch.CountComparisonRetry();
        adaptiveExit = true;
        pendingIsland = null;
        nextAction = now + 4;
        CycleDetail = $"比较返回原岛ID {target.Island.Id}，实际进入ID {actual.Id}，预计刷新晚{expected-target.ExpectedSpawn}秒。" +
            $"在当前区域额外重试{dualSearch.ComparisonAttempts}/{options.ComparisonRetries}次。";
        Change(Phase.PreparingExit,now,CycleDetail);
        return true;
    }
    private void QueueIslandSwitch(EntryIsland target,double now,string reason)
    {
        pendingIsland = target; adaptiveExit = true; nextAction = now+4;
        CycleDetail = reason;
        host.Notify(dualSearch.Detail(currentUnix,options.ReentryRetries,options.ComparisonRetries));
        Change(Phase.PreparingExit,now,reason);
    }
    private void BeginEntry(double now)
    {
        if (game.Territory != Village) { Fault(now,"尚未实际抵达幻境村，未发送DR进岛请求。"); return; }
        if (game.HasTreasureStatus || game.InCombat || game.Casting || host.NavigationBusy) return;
        if (!CheckDrEntryClear(now, out var drBlock))
        {
            EntryDetail = drBlock;
            Detail = drBlock;
            return;
        }
        if (VillageCoordinates.IsAnomalous(game.Position))
        {
            if (CheckStableVillageCoordinateAnomaly(now))
            {
                if (CanRecoverEntryFault())
                    BeginEntryRecovery(now, EntryObservation.CoordinateAnomaly, VillageCoordinates.Describe(game.Position));
                else Fault(now, "幻境村坐标异常，未发送DR进岛请求：" + VillageCoordinates.Describe(game.Position));
            }
            return;
        }
        var north = currentIsland == EntryIsland.North;
        if (!host.SendCommand(north ? "/pdrfe ocn" : "/pdrfe ocs"))
        {
            if (CanRecoverEntryFault())
                BeginEntryRecovery(now, EntryObservation.TimedOut, "DR进岛命令派发失败");
            else Fault(now, "DR进岛命令派发失败。");
            return;
        }
        entryRecoveryActive = false;
        recoveringTravel = false;
        ResetEntryAttemptTracking(now);
        Change(Phase.Entering, now, $"DR请求进入新月岛{(north ? "北部（北征之章）" : "南部（南征之章）")}，等待实际区域变化与稳定加载。");
    }
    private void OnIslandArrival(double now)
    {
        ClearEntryRecoveryOnArrival();
        forcedVisitRecovery=false;treasureRoundAt=-1;
        islandArrivalAt=now;
        islandVisits.BeginArrival(now);
        if (DualIsland) dualSearch.Arrived(now);
        ResetIsland();
        if (adaptiveEvaluation) BeginWaitEvaluation(now);
        else BeginAdaptiveSearch(now);
    }
    private void ResetIsland(bool sameIsland = false)
    {
        RunId++; ProbeId++;
        route = null; routeIndex = 0; openedThisRound = 0; reroll = dangerTravel = false;
        linkerInstance = null; approachFate = 0; approachMissingAt = -1; carrotAttempts = 0; BocchiDetail = "等待本轮Bocchi寻宝交接。";
        if (!sameIsland) { completedFate = 0; completedAtUnix = 0; }
    }
    private void StopOwnNavigation()
    {
        ResetSafeRoute();
        if (!ownsNavigation) return;
        ownsNavigation = false; host.StopNavigation(navigator);
    }
    private void StopBattle()
    {
        // Clear flags first so a failing command cannot cause repeated cleanup loops.
        var bocchi = ownsBocchi; var boss = ownsBossMod; var occs = ownsOccs;
        ownsBocchi = ownsBossMod = ownsOccs = false;
        if (bocchi) { waitingBattleStop = true; host.SendCommand("/bocchiillegal off"); }
        if (boss) host.SendCommand("/bmrai off");
        if (occs) host.SendCommand("/occs off");
    }
    private void Cleanup()
    {
        CancelCurrencyPurchase();
        CancelOwnedTravel();
        StopOwnNavigation(); StopBattle(); host.RestoreMarkers(); route = null;
        ClearOpeningInteractionEvidence();
        entryRecoveryActive = recoveringTravel = false;
        CleanupNorth();
    }
    private void Change(Phase state, double now, string detail, bool error = false)
    {
        State = state; stateAt = now; Detail = detail; stableSince=-1;
        host.Notify($"[{Label(state)}] {detail}", error);
    }
    private double StateTimeout() => State switch
    {
        Phase.CurrencyPurchase => double.PositiveInfinity,
        Phase.Teleporting when currentIsland==EntryIsland.North && afterMovement==Phase.WaitingFate && game.HasTreasureStatus => double.PositiveInfinity,
        Phase.Choosing or Phase.WaitingFate => double.PositiveInfinity,
        Phase.EvaluatingWait or Phase.SearchingCandidates or Phase.TreasureBlocked or Phase.ReturningFromIsland or Phase.Recovering or Phase.Reviving or Phase.AbandoningTreasure => double.PositiveInfinity,
        Phase.Fighting => 1800, Phase.BocchiTreasure => options.ManualWaitSeconds, Phase.Moving => options.NavigationSeconds,
        Phase.ManualDanger => options.ManualWaitSeconds, Phase.Teleporting => afterMovement == Phase.WaitingFate ? 180 : 60,
        Phase.Entering or Phase.Leaving => 120, Phase.ReentryDelay => options.ReentrySeconds + 60,
        Phase.PreparingStartup => 90, Phase.TravelingToCity or Phase.TravelingToVillage => 180,
        Phase.PreparingExit when recoveringExit => double.PositiveInfinity, Phase.PreparingExit or Phase.SettlingRound => 120, Phase.Opening => 90, _ => 120
    };
    public static string Label(Phase state) => state switch
    {
        Phase.CurrencyPurchase=>"营地钱币兑换",
        Phase.Idle => "未运行", Phase.PreparingStartup => "停止旧任务并接管", Phase.TravelingToCity => "前往图莱尤拉", Phase.TravelingToVillage => "传送到幻境村",
        Phase.Entering => "进入新月岛", Phase.Choosing => "读取罐子计时", Phase.Teleporting => "传送中",
        Phase.Moving => "移动中", Phase.WaitingFate => "等待罐子FATE", Phase.Fighting => "罐子战斗", Phase.Settling => "战后结算",
        Phase.BocchiTreasure => "Bocchi寻宝与续罐",
        Phase.Probe => "使用任务道具", Phase.AwaitingHint => "等待财宝提示", Phase.RouteStep => "遍历候选点", Phase.ManualDanger => "危险区手动寻宝",
        Phase.Opening => "开启宝箱", Phase.AfterOpening => "检查续罐", Phase.PreparingExit => "准备退岛", Phase.Leaving => "退岛中", Phase.AbandoningTreasure => "寻宝超时放弃并退岛",
        Phase.SettlingRound => "等待本轮收尾",
        Phase.EvaluatingWait => "评估下一罐等待",
        Phase.TreasureBlocked => "保留寻宝并等待接近", Phase.ReturningFromIsland => "等待离岛后恢复", Phase.Recovering => "记录问题并自动恢复", Phase.Reviving => "死亡返回营地", Phase.SearchingCandidates => "助手导航候选点", Phase.ReentryDelay => "等待再次进岛", Phase.Completed => "已完成", Phase.Faulted => "已停止并报错", _ => state.ToString()
    };
}

