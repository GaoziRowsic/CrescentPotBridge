using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    private enum NorthPotLeg { Return, Approach, Crystal }
    private NorthPotLeg northPotLeg;
    private double northPotLegAt, northPotNext, northPotPromptUntil, northPotProgressAt, potCrystalDeadline;
    private int northPotReturns, northPotWalks, potCrystalReapproaches, potWalksAtReapproach;
    private uint potLastHandledCrystalSeq;
    private bool potNeedReapproach;
    private IslandCrystal? potApproachCrystal;
    private Vector3 northPotProgress;

    private NorthPotLeg routeTpLeg;
    private double routeTpLegAt, routeTpNext, routeTpPromptUntil, routeTpProgressAt, routeTpCrystalDeadline;
    private int routeTpReturns, routeTpWalks, routeTpAttempts, routeTpReapproaches, routeTpWalksAtReapproach;
    private uint routeTpLastHandledCrystalSeq;
    private bool routeTpNeedReapproach;
    private IslandCrystal? routeTpApproachCrystal;
    private Vector3 routeTpProgress;

    private TravelObservation SafeReadTravelState()
    {
        try
        {
            return host.ReadTravelState();
        }
        catch (Exception ex)
        {
            return new(TravelState.Unknown, "读取旅行状态异常:" + ex.GetType().Name);
        }
    }

    private static string DescribeTravelState(TravelObservation obs)
    {
        var label = obs.State switch
        {
            TravelState.Idle => "空闲",
            TravelState.Busy => "忙碌",
            _ => "未知"
        };
        return obs.Detail.Length > 0 ? $"{label}({obs.Detail})" : label;
    }

    private void ClearIslandCrystalWait(string reason = "初始化") => host.CancelIslandCrystal(reason);

    private static Vector3 ComputeCrystalApproachTarget(Vector3 playerPos, IslandCrystal fallbackCrystal, CrystalProbe probe, int reapproachStage)
    {
        var anchor = probe.Found ? probe.ObjectPosition : fallbackCrystal.CrystalPosition;
        var hitbox = probe.Found ? probe.HitboxRadius : 0f;
        var standoff = reapproachStage == 0 ? CrystalProximity.PrimaryApproachStandoff : CrystalProximity.CloserApproachStandoff;
        return IslandCrystals.ApproachPoint(playerPos, anchor, standoff, hitbox, reapproachStage);
    }

    private static string FormatCrystalProbeLog(CrystalProbe probe, IslandCrystal fallback)
    {
        if (!probe.Found)
            return $"对象未加载，参考={fallback.CrystalPosition}";
        return $"source={probe.SourceId}(base={probe.BaseId}), obj={probe.ObjectPosition}, ref={probe.ReferencePosition}, d2={probe.Distance2D:F2}m, d3={probe.Distance3D:F2}m, dY={probe.HeightDiff:F2}m, 允许={probe.AllowedDistance:F2}m, hitbox={probe.HitboxRadius:F2}m";
    }

    private bool TryDispatchIslandCrystal(string name, out string provider, out string diagnostic)
    {
        provider = "原生魔路";
        if (!IslandCrystals.TryFindTarget(game.Territory, name, out var target))
        {
            diagnostic = $"目标水晶 {name} 与当前区域 {game.Territory} 不匹配，已拒绝跨岛派发";
            return false;
        }
        var before = SafeReadTravelState();
        if (!before.IsIdle)
        {
            diagnostic = before.IsUnknown
                ? $"旅行状态未知({before.Detail})，未发起岛内水晶传送"
                : "旅行任务忙碌中，未追加岛内水晶传送";
            return false;
        }
        if (host.NavigationBusy)
        {
            diagnostic = "导航任务忙碌中，未追加岛内水晶传送";
            return false;
        }
        if (game.Mounted)
        {
            diagnostic = "角色仍在骑乘中，未发起岛内水晶传送";
            return false;
        }
        var probe = host.ProbeIslandCrystal(game.Territory, game.Position);
        if (!probe.Found)
        {
            diagnostic = "附近未加载本岛可交互的魔路水晶";
            return false;
        }
        if (!probe.CanInteract)
        {
            diagnostic = $"尚未进入魔路允许交互距离（{probe.Detail}）";
            return false;
        }
        crystalRequestSeq = host.ReadIslandCrystalState().Sequence;
        crystalRequestTarget = name;
        var sent = host.TryIslandCrystal(target.AetheryteId, out diagnostic);
        host.Trace("CRYSTAL-REQ", $"目标={name}({target.AetheryteId})，起始序号={crystalRequestSeq}，受理={sent}，{diagnostic}");
        return sent;
    }

    private void ResetNorthPotTravel(double now)
    {
        northPotLeg = NorthPotLeg.Return;
        northPotLegAt = northPotNext = northPotProgressAt = now;
        northPotPromptUntil = 0;
        northPotReturns = northPotWalks = potCrystalReapproaches = potWalksAtReapproach = 0;
        potCrystalDeadline = 0;
        potNeedReapproach = false;
        potLastHandledCrystalSeq = host.ReadIslandCrystalState().Sequence;
        crystalRequestTarget = null;
        potApproachCrystal = null;
        northPotProgress = game.Position;
    }

    private void ResetRouteTeleport(double now)
    {
        routeTpLeg = NorthPotLeg.Return;
        routeTpLegAt = routeTpNext = routeTpProgressAt = now;
        routeTpPromptUntil = 0;
        routeTpReturns = routeTpWalks = routeTpAttempts = routeTpReapproaches = routeTpWalksAtReapproach = 0;
        routeTpCrystalDeadline = 0;
        routeTpNeedReapproach = false;
        routeTpLastHandledCrystalSeq = host.ReadIslandCrystalState().Sequence;
        crystalRequestTarget = null;
        routeTpApproachCrystal = null;
        routeTpProgress = game.Position;
    }

    private void NorthPotStep(NorthPotLeg step, double now, string detail)
    {
        northPotLeg = step;
        northPotLegAt = now;
        northPotNext = now + 1;
        northPotPromptUntil = 0;
        northPotProgressAt = now;
        northPotProgress = game.Position;
        Detail = detail;
        host.Notify(detail);
    }

    private void FailNorthPotTravel(double now, string reason)
    {
        StopOwnNavigation();
        ClearIslandCrystalWait(reason);
        forcedVisitRecovery = true;
        var islandLabel = currentIsland == EntryIsland.North ? "北岛" : "南岛";
        Fault(now, $"{islandLabel}营地传送失败，{reason}；等待空闲后恢复重进。");
    }

    private void TickNorthPotTravel(double now) => TickCampPotTravel(now);

    private void TickCampPotTravel(double now)
    {
        var islandLabel = currentIsland == EntryIsland.North ? "北岛" : "南岛";
        var travel = SafeReadTravelState();
        // Neither a pending return confirmation nor a crystal request may interrupt treasure.
        if (game.HasTreasureStatus || game.InCombat || game.Casting)
        {
            StopOwnNavigation();
            potTeleportReadySince = -1;
            if (game.HasTreasureStatus)
            {
                northPotPromptUntil = 0;
                ClearIslandCrystalWait("检测到指引财宝");
            }
            Detail = game.HasTreasureStatus
                ? "检测到指引财宝，暂停亚返回及水晶传送，保留当前寻宝。"
                : $"等待战斗或施法结束后继续{islandLabel}营地传送。";
            return;
        }
        if (!IslandCrystals.TryFindTarget(TargetIsland, teleport, out var target))
        {
            FailNorthPotTravel(now, $"目标水晶{teleport}与当前区域{TargetIsland}不匹配");
            return;
        }
        if (IslandCrystals.AtLanding(game.Position, target, 35f) ||
            WithinPotArea(Side))
        {
            StopOwnNavigation();
            if (travel.IsIdle)
            {
                ClearIslandCrystalWait("已核对目标水晶或罐子落点");
                Change(Phase.WaitingFate, now, $"已核对{islandLabel}目标水晶或罐子附近落点，继续前往任务。");
                return;
            }
            // Fall through so leg timeouts still run if travel remains Busy/Unknown after arrival.
        }
        if (!host.CheckCombatOwnership(out _) || waitingBattleStop && !host.BattleStopConfirmed) return;
        if (now - islandArrivalAt < 6) return;
        var camp = IslandCrystals.CampFor(TargetIsland);

        switch (northPotLeg)
        {
            case NorthPotLeg.Return:
                if (now - northPotLegAt >= 40)
                {
                    FailNorthPotTravel(now, $"未确认亚返回抵达营地或等待旅行空闲超时（{DescribeTravelState(travel)}）");
                    return;
                }
                if (!travel.IsIdle) return;
                // On South Island, prefer any nearby discovered shard before returning to camp.
                if (currentIsland == EntryIsland.South)
                {
                    var southProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                    if (southProbe.CanInteract)
                    {
                        NorthPotStep(NorthPotLeg.Crystal, now, $"当前已位于{islandLabel}可用魔路允许交互距离内，准备直接传送至{teleport}（{FormatCrystalProbeLog(southProbe, camp)}）。");
                        return;
                    }
                    if (southProbe.Found)
                    {
                        potApproachCrystal = IslandCrystals.FindById(TargetIsland, southProbe.SourceId) ?? camp;
                        NorthPotStep(NorthPotLeg.Approach, now, $"附近已发现{islandLabel}魔路但尚未进入交互范围，先靠近后再传送（{FormatCrystalProbeLog(southProbe, potApproachCrystal)}）。");
                        return;
                    }
                }
                if (IslandCrystals.InCampArea(TargetIsland, game.Position, 48, 10))
                {
                    var campProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                    potApproachCrystal = camp;
                    NorthPotStep(
                        campProbe.CanInteract ? NorthPotLeg.Crystal : NorthPotLeg.Approach,
                        now,
                        $"已确认位于{islandLabel}营地，靠近营地主水晶后再传送（{FormatCrystalProbeLog(campProbe, camp)}）。");
                    return;
                }
                if (now < northPotPromptUntil)
                {
                    if (host.ConfirmIslandTravelReturn(currentIsland)) northPotPromptUntil = 0;
                    return;
                }
                if (now < northPotNext || host.NavigationBusy) return;
                if (!host.CanIslandTeleport(out var retBlocked))
                {
                    potTeleportReadySince = -1;
                    Detail = $"等待{islandLabel}亚返回条件：" + retBlocked;
                    return;
                }
                if (potTeleportReadySince < 0) potTeleportReadySince = now;
                if (now - potTeleportReadySince < 2) return;
                if (game.Mounted) { host.Dismount(); northPotNext = now + 2; return; }
                var readyForReturn = currentIsland == EntryIsland.North ? host.NorthReady : host.SouthReady;
                if (!readyForReturn || northPotReturns >= 2) return;
                northPotReturns++;
                northPotNext = now + 16;
                var retSent = host.RequestIslandTravelReturn(currentIsland, out var reason);
                if (retSent) northPotPromptUntil = now + 7;
                Detail = $"{islandLabel}赶路亚返回 {northPotReturns}/2，受理={retSent}；{reason}。";
                host.Notify(Detail);
                return;

            case NorthPotLeg.Approach:
                if (potCrystalDeadline > 0 && now >= potCrystalDeadline || now - northPotLegAt >= 45)
                {
                    FailNorthPotTravel(now, "未能实际接近营地主水晶进入允许交互范围");
                    return;
                }
                var approachAnchor = potApproachCrystal ?? camp;
                var approachProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                if (potNeedReapproach && northPotWalks > potWalksAtReapproach && !host.NavigationBusy && approachProbe.CanInteract)
                    potNeedReapproach = false;
                if (approachProbe.CanInteract && !potNeedReapproach)
                {
                    if (ownsNavigation && host.NavigationBusy)
                    {
                        host.Notify($"已进入魔路允许交互距离，停止本助手导航（{FormatCrystalProbeLog(approachProbe, approachAnchor)}）。");
                        StopOwnNavigation();
                    }
                    if (host.NavigationBusy || !travel.IsIdle) return;
                    // Re-verify after stopping navigation in case inertia/drift moved us out of range.
                    var verifiedProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                    if (!verifiedProbe.CanInteract)
                    {
                        host.Notify($"停止导航后位置超出允许交互距离，继续靠近（{FormatCrystalProbeLog(verifiedProbe, approachAnchor)}）。");
                        northPotNext = Math.Min(northPotNext, now + 0.5);
                        return;
                    }
                    if (now < northPotNext) return;
                    if (game.Mounted) { host.Dismount(); northPotNext = now + 2; return; }
                    NorthPotStep(NorthPotLeg.Crystal, now, $"已进入{approachAnchor.Name}允许交互范围，准备交互并传送至{teleport}（{FormatCrystalProbeLog(verifiedProbe, approachAnchor)}）。");
                    return;
                }
                if (Vector3.Distance(game.Position, northPotProgress) > 1)
                {
                    northPotProgress = game.Position;
                    northPotProgressAt = now;
                }
                if (host.NavigationBusy)
                {
                    if (ownsNavigation && now - northPotProgressAt >= 12)
                    { StopOwnNavigation(); northPotNext = now + 1; }
                    return;
                }
                if(ownsNavigation && now-northPotProgressAt<3)return;
                if (!travel.IsIdle || now < northPotNext) return;
                if (game.Mounted) { host.Dismount(); northPotNext = now + 2; return; }
                if (!host.NavigationReady()) return;
                if (northPotWalks >= 3 + potCrystalReapproaches)
                {
                    FailNorthPotTravel(now, "多次导航后仍未到主水晶允许交互范围");
                    return;
                }
                var approach = ComputeCrystalApproachTarget(game.Position, approachAnchor, approachProbe, potCrystalReapproaches);
                northPotWalks++;
                northPotNext = now + 10;
                northPotProgressAt = now;
                northPotProgress = game.Position;
                ownsNavigation = host.Navigate(approach);
                Detail = $"{islandLabel}魔路接近 {northPotWalks}/{3 + potCrystalReapproaches}（补近{potCrystalReapproaches}/2），目标={approach}，受理={ownsNavigation}（{FormatCrystalProbeLog(approachProbe, approachAnchor)}）。";
                host.Notify(Detail);
                return;

            case NorthPotLeg.Crystal:
                if (potCrystalDeadline <= 0) potCrystalDeadline = now + 50;
                if (now >= potCrystalDeadline)
                {
                    var diagTimeout = CrystalForLeg(teleport).Detail;
                    FailNorthPotTravel(now, $"水晶传送至{teleport}后仍未实际抵达" + (diagTimeout.Length > 0 ? $"（{diagTimeout}）" : ""));
                    return;
                }
                var potCrystalState = CrystalForLeg(teleport);
                if (potCrystalState.Active) return;
                if (potTeleportAttempts > 0 && potCrystalState.Sequence != 0 && potCrystalState.Sequence != potLastHandledCrystalSeq)
                {
                    potLastHandledCrystalSeq = potCrystalState.Sequence;
                    if (potCrystalState.LastFailure == CrystalFailureKind.DestinationBlocked)
                    {
                        FailNorthPotTravel(now, $"目标水晶{teleport}不可用（{potCrystalState.Detail}）");
                        return;
                    }
                    if (!potCrystalState.Submitted &&
                        potCrystalState.LastFailure is CrystalFailureKind.TooFar or CrystalFailureKind.MenuTimeout &&
                        potTeleportAttempts < 3 && potCrystalReapproaches < 2)
                    {
                        potCrystalReapproaches++;
                        potNeedReapproach = true;
                        potWalksAtReapproach = northPotWalks;
                        potApproachCrystal ??= camp;
                        NorthPotStep(NorthPotLeg.Approach, now,
                            $"魔路第{potTeleportAttempts}次交互未打开有效菜单（{potCrystalState.LastFailure}），重新靠近至更近落点（补近{potCrystalReapproaches}/2）。");
                        northPotNext = now + 0.5;
                        return;
                    }
                }
                if (potCrystalState.Submitted) return;
                if (host.NavigationBusy || !travel.IsIdle || now < northPotNext) return;
                var crystalProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                if (!crystalProbe.CanInteract)
                {
                    var nearCamp = IslandCrystals.InCampArea(TargetIsland, game.Position, 55, 12);
                    potApproachCrystal = crystalProbe.Found
                        ? IslandCrystals.FindById(TargetIsland, crystalProbe.SourceId) ?? camp
                        : camp;
                    NorthPotStep(
                        nearCamp || crystalProbe.Found ? NorthPotLeg.Approach : NorthPotLeg.Return,
                        now,
                        $"角色尚未抵达目标且不在魔路允许交互范围内，重新接近后核实（{FormatCrystalProbeLog(crystalProbe, potApproachCrystal)}）。");
                    northPotNext = now + 0.5;
                    return;
                }
                if (game.Mounted) { host.Dismount(); northPotNext = now + 2; return; }
                if (!host.CanIslandTeleport(out var blocked))
                {
                    potTeleportReadySince = -1;
                    Detail = $"等待{islandLabel}水晶传送条件，" + blocked;
                    return;
                }
                if (potTeleportReadySince < 0) potTeleportReadySince = now;
                if (now - potTeleportReadySince < 2) return;
                if (potTeleportAttempts >= 3)
                {
                    var diagMax = CrystalForLeg(teleport).Detail;
                    FailNorthPotTravel(now, $"三次水晶请求后仍未抵达{teleport}" + (diagMax.Length > 0 ? $"（{diagMax}）" : ""));
                    return;
                }
                potTeleportAttempts++;
                potTeleportLastRequest = now;
                potTeleportNext();
                var accepted = TryDispatchIslandCrystal(teleport, out var provider, out var diag);
                Detail = $"{islandLabel}水晶传送 {potTeleportAttempts}/3，目标{teleport}，{provider}受理={accepted}，等待实际落点" +
                         (diag.Length > 0 ? $"；{diag}" : "。");
                host.Notify(Detail);
                return;
        }

        void potTeleportNext() => northPotNext = now + 15;
    }

    private void TickRouteTeleport(double now)
    {
        var travel = SafeReadTravelState();
        if (game.InCombat || game.Casting) return;
        if (!IslandCrystals.TryFindTarget(TargetIsland, teleport, out var target))
        {
            ClearIslandCrystalWait("路线目标水晶与当前区域不匹配");
            Fault(now, $"路线目标水晶 {teleport} 与当前区域 {TargetIsland} 不匹配。");
            return;
        }
        if (IslandCrystals.AtLanding(game.Position, target, 35f))
        {
            StopOwnNavigation();
            if (travel.IsIdle)
            {
                ClearIslandCrystalWait("已确认路线水晶落点");
                Change(afterMovement, now, "已通过实际坐标确认传送抵达。");
                return;
            }
            // Fall through so leg timeouts still run if travel remains Busy/Unknown after arrival.
        }
        var camp = IslandCrystals.CampFor(TargetIsland);
        switch (routeTpLeg)
        {
            case NorthPotLeg.Return:
                if (now - routeTpLegAt >= 40)
                {
                    ClearIslandCrystalWait($"路线传送前往{teleport}前返营超时");
                    Fault(now, $"路线传送前往{teleport}前未确认返回营地或等待旅行空闲超时（{DescribeTravelState(travel)}）。");
                    return;
                }
                if (!travel.IsIdle) return;
                var routeReturnProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                if (routeReturnProbe.CanInteract)
                {
                    routeTpLeg = NorthPotLeg.Crystal;
                    routeTpLegAt = now;
                    routeTpNext = now;
                    return;
                }
                if (routeReturnProbe.Found)
                {
                    routeTpApproachCrystal = IslandCrystals.FindById(TargetIsland, routeReturnProbe.SourceId) ?? camp;
                    routeTpLeg = NorthPotLeg.Approach;
                    routeTpLegAt = now;
                    routeTpNext = now;
                    routeTpProgressAt = now;
                    routeTpProgress = game.Position;
                    return;
                }
                if (IslandCrystals.InCampArea(TargetIsland, game.Position, 48, 10))
                {
                    routeTpApproachCrystal = camp;
                    routeTpLeg = NorthPotLeg.Approach;
                    routeTpLegAt = now;
                    routeTpNext = now;
                    routeTpProgressAt = now;
                    routeTpProgress = game.Position;
                    return;
                }
                if (now < routeTpPromptUntil)
                {
                    var confirmed = game.HasTreasureStatus
                        ? host.ConfirmCamp()
                        : host.ConfirmIslandTravelReturn(currentIsland);
                    if (confirmed) routeTpPromptUntil = 0;
                    return;
                }
                if (now < routeTpNext || host.NavigationBusy) return;
                if (game.Mounted) { host.Dismount(); routeTpNext = now + 2; return; }
                var ready = currentIsland == EntryIsland.North ? host.NorthReady : host.SouthReady;
                if (!ready || routeTpReturns >= 2) return;
                routeTpReturns++;
                routeTpNext = now + 16;
                // Must use RequestCamp/ConfirmCamp while holding Buff 1531; RequestCurrencyReturn rejects treasure status.
                bool retOk;
                string retReason;
                if (game.HasTreasureStatus)
                {
                    retOk = host.RequestCamp();
                    retReason = retOk ? "已请求寻宝返营" : "寻宝返营请求未接受";
                }
                else
                {
                    retOk = host.RequestIslandTravelReturn(currentIsland, out retReason);
                }
                if (retOk) routeTpPromptUntil = now + 7;
                host.Notify($"路线传送返回营地 {routeTpReturns}/2，受理={retOk}；{retReason}。");
                return;

            case NorthPotLeg.Approach:
                if (routeTpCrystalDeadline > 0 && now >= routeTpCrystalDeadline || now - routeTpLegAt >= 45)
                {
                    ClearIslandCrystalWait("路线传送前接近主水晶超时");
                    Fault(now, "路线传送前未能实际接近营地主水晶进入允许交互范围。");
                    return;
                }
                var routeAnchor = routeTpApproachCrystal ?? camp;
                var routeApproachProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                if (routeTpNeedReapproach && routeTpWalks > routeTpWalksAtReapproach && !host.NavigationBusy && routeApproachProbe.CanInteract)
                    routeTpNeedReapproach = false;
                if (routeApproachProbe.CanInteract && !routeTpNeedReapproach)
                {
                    if (ownsNavigation && host.NavigationBusy)
                    {
                        host.Notify($"路线传送已进入魔路允许交互距离，停止本助手导航（{FormatCrystalProbeLog(routeApproachProbe, routeAnchor)}）。");
                        StopOwnNavigation();
                    }
                    if (host.NavigationBusy || !travel.IsIdle) return;
                    var verifiedRouteProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                    if (!verifiedRouteProbe.CanInteract)
                    {
                        host.Notify($"路线传送停止导航后超出允许交互距离，继续靠近（{FormatCrystalProbeLog(verifiedRouteProbe, routeAnchor)}）。");
                        routeTpNext = Math.Min(routeTpNext, now + 0.5);
                        return;
                    }
                    if (game.Mounted) { host.Dismount(); routeTpNext = now + 2; return; }
                    routeTpLeg = NorthPotLeg.Crystal;
                    routeTpLegAt = now;
                    routeTpNext = now;
                    return;
                }
                if (Vector3.Distance(game.Position, routeTpProgress) > 1)
                {
                    routeTpProgress = game.Position;
                    routeTpProgressAt = now;
                }
                if (host.NavigationBusy)
                {
                    if (ownsNavigation && now - routeTpProgressAt >= 12)
                    { StopOwnNavigation(); routeTpNext = now + 1; }
                    return;
                }
                if(ownsNavigation && now-routeTpProgressAt<3)return;
                if (!travel.IsIdle || now < routeTpNext) return;
                if (game.Mounted) { host.Dismount(); routeTpNext = now + 2; return; }
                if (!host.NavigationReady()) return;
                if (routeTpWalks >= 3 + routeTpReapproaches)
                {
                    ClearIslandCrystalWait("路线传送前多次接近主水晶失败");
                    Fault(now, "路线传送前多次导航仍未抵达营地主水晶允许交互范围。");
                    return;
                }
                var approach = ComputeCrystalApproachTarget(game.Position, routeAnchor, routeApproachProbe, routeTpReapproaches);
                routeTpWalks++;
                routeTpNext = now + 10;
                routeTpProgressAt = now;
                routeTpProgress = game.Position;
                ownsNavigation = host.Navigate(approach);
                host.Notify($"路线传送接近{routeAnchor.Name} {routeTpWalks}/{3 + routeTpReapproaches}（补近{routeTpReapproaches}/2），目标={approach}，受理={ownsNavigation}（{FormatCrystalProbeLog(routeApproachProbe, routeAnchor)}）。");
                return;

            case NorthPotLeg.Crystal:
                if (routeTpCrystalDeadline <= 0) routeTpCrystalDeadline = now + 50;
                if (now >= routeTpCrystalDeadline)
                {
                    var diagTimeout = CrystalForLeg(teleport).Detail;
                    ClearIslandCrystalWait($"路线水晶传送至{teleport}超时");
                    Fault(now, $"路线水晶传送至{teleport}超时未抵达" + (diagTimeout.Length > 0 ? $"（{diagTimeout}）" : "。"));
                    return;
                }
                var routeCrystalState = CrystalForLeg(teleport);
                if (routeCrystalState.Active) return;
                if (routeTpAttempts > 0 && routeCrystalState.Sequence != 0 && routeCrystalState.Sequence != routeTpLastHandledCrystalSeq)
                {
                    routeTpLastHandledCrystalSeq = routeCrystalState.Sequence;
                    if (routeCrystalState.LastFailure == CrystalFailureKind.DestinationBlocked)
                    {
                        ClearIslandCrystalWait($"路线目标水晶{teleport}不可用");
                        Fault(now, $"路线水晶传送至{teleport}失败：{routeCrystalState.Detail}");
                        return;
                    }
                    if (!routeCrystalState.Submitted &&
                        routeCrystalState.LastFailure is CrystalFailureKind.TooFar or CrystalFailureKind.MenuTimeout &&
                        routeTpAttempts < 3 && routeTpReapproaches < 2)
                    {
                        routeTpReapproaches++;
                        routeTpNeedReapproach = true;
                        routeTpWalksAtReapproach = routeTpWalks;
                        routeTpApproachCrystal ??= camp;
                        routeTpLeg = NorthPotLeg.Approach;
                        routeTpLegAt = now;
                        routeTpNext = now + 0.5;
                        host.Notify($"路线魔路第{routeTpAttempts}次交互未打开有效菜单（{routeCrystalState.LastFailure}），重新靠近（补近{routeTpReapproaches}/2）。");
                        return;
                    }
                }
                if (routeCrystalState.Submitted) return;
                if (host.NavigationBusy || !travel.IsIdle || now < routeTpNext) return;
                var routeCrystalProbe = host.ProbeIslandCrystal(TargetIsland, game.Position);
                if (!routeCrystalProbe.CanInteract)
                {
                    var nearCamp = IslandCrystals.InCampArea(TargetIsland, game.Position, 55, 12);
                    routeTpApproachCrystal = routeCrystalProbe.Found
                        ? IslandCrystals.FindById(TargetIsland, routeCrystalProbe.SourceId) ?? camp
                        : camp;
                    routeTpLeg = nearCamp || routeCrystalProbe.Found
                        ? NorthPotLeg.Approach
                        : NorthPotLeg.Return;
                    routeTpLegAt = now;
                    routeTpNext = now + 0.5;
                    return;
                }
                if (game.Mounted) { host.Dismount(); routeTpNext = now + 2; return; }
                if (routeTpAttempts >= 3)
                {
                    var diagMax = CrystalForLeg(teleport).Detail;
                    ClearIslandCrystalWait($"路线水晶传送至{teleport}三次请求未抵达");
                    Fault(now, $"路线水晶传送至{teleport}三次请求后仍未抵达" + (diagMax.Length > 0 ? $"（{diagMax}）" : "。"));
                    return;
                }
                routeTpAttempts++;
                routeTpNext = now + 15;
                var sent = TryDispatchIslandCrystal(teleport, out var provider, out var diag);
                host.Notify($"路线水晶传送 {routeTpAttempts}/3，目标{teleport}，{provider}受理={sent}，等待实际落点" +
                            (diag.Length > 0 ? $"；{diag}" : "。"));
                return;
        }
    }
}
