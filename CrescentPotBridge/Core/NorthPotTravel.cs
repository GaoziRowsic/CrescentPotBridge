using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    private enum NorthPotLeg { Return, Approach, Crystal }
    private NorthPotLeg northPotLeg;
    private double northPotLegAt, northPotNext, northPotPromptUntil, northPotProgressAt;
    private int northPotReturns, northPotWalks;
    private Vector3 northPotProgress;

    private NorthPotLeg routeTpLeg;
    private double routeTpLegAt, routeTpNext, routeTpPromptUntil, routeTpProgressAt;
    private int routeTpReturns, routeTpWalks, routeTpAttempts;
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
        if (!host.NearIslandCrystal(game.Territory, game.Position))
        {
            diagnostic = "不在当前岛可用魔路交互范围内";
            return false;
        }
        return host.TryIslandCrystal(target.AetheryteId, out diagnostic);
    }

    private void ResetNorthPotTravel(double now)
    {
        northPotLeg = NorthPotLeg.Return;
        northPotLegAt = northPotNext = northPotProgressAt = now;
        northPotPromptUntil = 0;
        northPotReturns = northPotWalks = 0;
        northPotProgress = game.Position;
    }

    private void ResetRouteTeleport(double now)
    {
        routeTpLeg = NorthPotLeg.Return;
        routeTpLegAt = routeTpNext = routeTpProgressAt = now;
        routeTpPromptUntil = 0;
        routeTpReturns = routeTpWalks = routeTpAttempts = 0;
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
            Vector3.Distance(game.Position, Zone.Center(Side)) <= 8)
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
                // On South Island, prefer any nearby interactable shard before returning to camp.
                if (currentIsland == EntryIsland.South && host.NearIslandCrystal(TargetIsland, game.Position))
                {
                    NorthPotStep(NorthPotLeg.Crystal, now, $"当前已位于{islandLabel}可用魔路旁，准备直接传送至{teleport}。");
                    return;
                }
                if (IslandCrystals.InCampArea(TargetIsland, game.Position, 48, 10))
                {
                    NorthPotStep(
                        host.NearIslandCrystal(TargetIsland, game.Position) ? NorthPotLeg.Crystal : NorthPotLeg.Approach,
                        now,
                        $"已确认位于{islandLabel}营地，靠近营地主水晶后再传送。");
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
                if (now - northPotLegAt >= 45)
                {
                    FailNorthPotTravel(now, "未能实际接近营地主水晶");
                    return;
                }
                if (host.NearIslandCrystal(TargetIsland, game.Position))
                {
                    StopOwnNavigation();
                    if (host.NavigationBusy || !travel.IsIdle) return;
                    if (now < northPotNext) return;
                    if (game.Mounted) { host.Dismount(); northPotNext = now + 2; return; }
                    NorthPotStep(NorthPotLeg.Crystal, now, $"已接近{islandLabel}营地主水晶，准备交互并传送至{teleport}。");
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
                if (!travel.IsIdle || now < northPotNext) return;
                if (game.Mounted) { host.Dismount(); northPotNext = now + 2; return; }
                if (!host.NavigationReady(Navigator.Vnavmesh)) return;
                if (northPotWalks >= 3)
                {
                    FailNorthPotTravel(now, "三次导航后仍未到主水晶交互范围");
                    return;
                }
                var approach = IslandCrystals.ApproachPoint(game.Position, camp, 3.4f);
                navigator = Navigator.Vnavmesh;
                northPotWalks++;
                northPotNext = now + 10;
                northPotProgressAt = now;
                northPotProgress = game.Position;
                ownsNavigation = host.Navigate(approach, navigator);
                Detail = $"{islandLabel}营地主水晶接近 {northPotWalks}/3，受理={ownsNavigation}，实际进入交互范围后再传送。";
                host.Notify(Detail);
                return;

            case NorthPotLeg.Crystal:
                if (now - northPotLegAt >= 50)
                {
                    var diagTimeout = host.ReadIslandCrystalDiagnostic();
                    FailNorthPotTravel(now, $"水晶传送至{teleport}后仍未实际抵达" + (diagTimeout.Length > 0 ? $"（{diagTimeout}）" : ""));
                    return;
                }
                if (host.NavigationBusy || !travel.IsIdle || now < northPotNext) return;
                if (!host.NearIslandCrystal(TargetIsland, game.Position))
                {
                    NorthPotStep(
                        IslandCrystals.InCampArea(TargetIsland, game.Position, 55, 12) ? NorthPotLeg.Approach : NorthPotLeg.Return,
                        now,
                        "角色尚未传送抵达目标且离开了魔路交互范围，重新接近后核实。");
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
                    var diagMax = host.ReadIslandCrystalDiagnostic();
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
                if (host.NearIslandCrystal(TargetIsland, game.Position))
                {
                    routeTpLeg = NorthPotLeg.Crystal;
                    routeTpLegAt = now;
                    routeTpNext = now;
                    return;
                }
                if (IslandCrystals.InCampArea(TargetIsland, game.Position, 48, 10))
                {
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
                if (now - routeTpLegAt >= 45)
                {
                    ClearIslandCrystalWait("路线传送前接近主水晶超时");
                    Fault(now, "路线传送前未能实际接近营地主水晶。");
                    return;
                }
                if (host.NearIslandCrystal(TargetIsland, game.Position))
                {
                    StopOwnNavigation();
                    if (host.NavigationBusy || !travel.IsIdle) return;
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
                if (!travel.IsIdle || now < routeTpNext) return;
                if (game.Mounted) { host.Dismount(); routeTpNext = now + 2; return; }
                if (!host.NavigationReady(Navigator.Vnavmesh)) return;
                if (routeTpWalks >= 3)
                {
                    ClearIslandCrystalWait("路线传送前三次接近主水晶失败");
                    Fault(now, "路线传送前三次导航仍未抵达营地主水晶交互范围。");
                    return;
                }
                var approach = IslandCrystals.ApproachPoint(game.Position, camp, 3.4f);
                navigator = Navigator.Vnavmesh;
                routeTpWalks++;
                routeTpNext = now + 10;
                routeTpProgressAt = now;
                routeTpProgress = game.Position;
                ownsNavigation = host.Navigate(approach, navigator);
                host.Notify($"路线传送接近营地主水晶 {routeTpWalks}/3，受理={ownsNavigation}。");
                return;

            case NorthPotLeg.Crystal:
                if (now - routeTpLegAt >= 50)
                {
                    var diagTimeout = host.ReadIslandCrystalDiagnostic();
                    ClearIslandCrystalWait($"路线水晶传送至{teleport}超时");
                    Fault(now, $"路线水晶传送至{teleport}超时未抵达" + (diagTimeout.Length > 0 ? $"（{diagTimeout}）" : "。"));
                    return;
                }
                if (host.NavigationBusy || !travel.IsIdle || now < routeTpNext) return;
                if (!host.NearIslandCrystal(TargetIsland, game.Position))
                {
                    routeTpLeg = IslandCrystals.InCampArea(TargetIsland, game.Position, 55, 12)
                        ? NorthPotLeg.Approach
                        : NorthPotLeg.Return;
                    routeTpLegAt = now;
                    routeTpNext = now;
                    return;
                }
                if (game.Mounted) { host.Dismount(); routeTpNext = now + 2; return; }
                if (routeTpAttempts >= 3)
                {
                    var diagMax = host.ReadIslandCrystalDiagnostic();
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
