using System.Numerics;

namespace CrescentPotBridge.Core;

public static class SouthRoute
{
    public const string Camp = "调查队营地", Cave = "水晶洞窟";
    public static bool CampDialog(string text) =>
        string.Concat(text.Where(c => !char.IsWhiteSpace(c))) is
            "确定要回到“蜃景幻界新月岛南征之章”的开始地点吗？" or "确定要回到“新月岛南部”的开始地点吗？";
    public static string? Crystal(Direction direction) => direction switch
    {
        Direction.NorthWest => "放浪神圣域遗迹",
        Direction.South or Direction.SouthWest => "石塔水沼",
        _ => null
    };
}

public sealed partial class AutomationEngine
{
    private enum SouthLeg { None, Return, Cave, CaveProbe, Region, Settling }
    private SouthLeg southLeg;
    private string southCrystal = "";
    private double southStart, southNext, southPrompt, southProgressAt, southApproachAt;
    private int southAttempts, southWalks, southReapproaches, southWalksAtReapproach;
    private uint southLastHandledCrystalSeq;
    private bool southNeedReapproach;
    private Vector3 southProgress;
    private bool southSettlingMove;
    private string southSettlingNote = "";
    private double southSettlingStableSince = -1, southSettlingNoticeAt;
    private bool SouthRun => Dynamic && reroll && currentIsland == EntryIsland.South && options.SouthReturnToCamp;

    private void BeginSouth(double now) => SouthTravel(now, SouthLeg.Return, SouthRoute.Camp);

    private void SouthTravel(double now, SouthLeg stage, string crystal)
    {
        StopOwnNavigation();
        southLeg = stage;
        southCrystal = crystal;
        southAttempts = southWalks = southReapproaches = southWalksAtReapproach = 0;
        southLastHandledCrystalSeq = host.ReadIslandCrystalState().Sequence;
        crystalRequestTarget = null;
        southNeedReapproach = false;
        southStart = southApproachAt = southProgressAt = now;
        southNext = now + 1;
        southPrompt = 0;
        southProgress = game.Position;
        southSettlingMove = false;
        southSettlingNote = "";
        southSettlingStableSince = -1;
        TreasureDetail = $"南岛续罐前往{crystal}，核实位置后继续。";
        Change(Phase.SearchingCandidates, now, TreasureDetail);
    }

    private void SouthProbe(double now, bool cave, string message)
    {
        southLeg = cave ? SouthLeg.CaveProbe : SouthLeg.None;
        southSettlingStableSince = -1;
        nextAction = Math.Max(now + 1, dynamicLastUse + 6);
        carrotAttempts = 0;
        TreasureDetail = message;
        Change(Phase.Probe, now, message);
    }

    private void EnterSouthSettling(double now, bool fallbackToMove, string fallbackNote, TravelObservation travel, double elapsedSeconds)
    {
        var targetName = southCrystal.Length > 0 ? southCrystal : "未知水晶";
        var diag = CrystalForLeg(southCrystal).Detail;
        var stateText = DescribeTravelState(travel);
        var suffix = diag.Length > 0 ? $"（{diag}）" : "";
        host.Notify($"[南岛续罐收尾] 目标={targetName}，已等待{elapsedSeconds:F1}秒，旅行状态={stateText}{suffix}；进入收尾，等待空闲且角色稳定后恢复，不调用全局取消。");
        ClearIslandCrystalWait($"南岛续罐前往{targetName}超时");
        StopOwnNavigation();
        southLeg = SouthLeg.Settling;
        southSettlingMove = fallbackToMove;
        southSettlingNote = fallbackNote + suffix;
        southSettlingStableSince = -1;
        southSettlingNoticeAt = now + 15;
        TreasureDetail = $"南岛续罐收尾中（目标{targetName}，等待旅行空闲且角色稳定）。";
        Change(Phase.SearchingCandidates, now, TreasureDetail);
    }

    private void TickSouthSettling(double now, TravelObservation travel)
    {
        if (!travel.IsIdle || game.Zoning || !game.Ready || game.InCombat || game.Casting || host.NavigationBusy)
        {
            southSettlingStableSince = -1;
            if (now >= southSettlingNoticeAt)
            {
                southSettlingNoticeAt = now + 15;
                var reason = !travel.IsIdle
                    ? $"旅行状态={DescribeTravelState(travel)}"
                    : game.Zoning || !game.Ready
                        ? "角色读图或加载尚未稳定"
                        : game.InCombat || game.Casting
                            ? "战斗或施法尚未结束"
                            : "导航仍在忙碌";
                TreasureDetail = $"南岛续罐收尾等待中：{reason}；不重复取消、传送或启动导航。";
                host.Notify(TreasureDetail);
            }
            return;
        }
        if (southSettlingStableSince < 0) southSettlingStableSince = now;
        if (now - southSettlingStableSince < 2) return;
        southSettlingStableSince = -1;
        var note = southSettlingNote;
        var resumeMove = southSettlingMove;
        southSettlingNote = "";
        southSettlingMove = false;
        if (resumeMove)
        {
            southLeg = SouthLeg.None;
            host.Notify(note);
            BeginDynamicMove(now);
        }
        else
        {
            SouthProbe(now, false, note);
        }
    }

    private void TickSouthLeg(double now)
    {
        if (game.Casting || game.InCombat) southSettlingStableSince = -1;
        if (!DynamicReady(now)) return;
        var travel = SafeReadTravelState();
        if (southLeg == SouthLeg.Settling)
        {
            TickSouthSettling(now, travel);
            return;
        }

        bool camp = southLeg == SouthLeg.Return;
        IslandCrystals.TryFindTarget(game.Territory, SouthRoute.Cave, out var caveTarget);
        var caveAt = IslandCrystals.AtCrystalLanding(game.Position, caveTarget, 32, 12);

        // 1. Actual territory & landing arrival checks (only advance when travel is confirmed Idle).
        //    If already at target while still Busy/Unknown, fall through so leg timeouts still fire!
        if ((camp || southLeg == SouthLeg.Cave) && caveAt && travel.IsIdle)
        {
            ClearIslandCrystalWait("已确认水晶洞窟落点");
            StopOwnNavigation();
            SouthProbe(now, true, "已到水晶洞窟，使用圣灵药确定南岛续罐区域。");
            return;
        }
        if (camp && IslandCrystals.InCampArea(game.Territory, game.Position, 45, 12) && travel.IsIdle)
        {
            ClearIslandCrystalWait("已确认南岛营地落点");
            SouthTravel(now, SouthLeg.Cave, SouthRoute.Cave);
            return;
        }
        if (!camp && IslandCrystals.TryFindTarget(game.Territory, southCrystal, out var targetCrystal) &&
            IslandCrystals.AtCrystalLanding(game.Position, targetCrystal, 32, 12) && travel.IsIdle)
        {
            ClearIslandCrystalWait($"已确认{southCrystal}落点");
            StopOwnNavigation();
            SouthProbe(now, false, $"已核对{southCrystal}落点，从实际位置复测。");
            return;
        }

        if (camp)
        {
            // 2. Single-leg timeout MUST fire even if travel stays Busy/Unknown (including after arrival).
            if (now - southStart >= 40)
            {
                EnterSouthSettling(now, false, $"未确认抵达{southCrystal}，从实际位置定位。", travel, now - southStart);
                return;
            }
            if (travel.IsIdle && !IslandCrystals.InCampArea(game.Territory, game.Position, 45, 12) && now < southPrompt)
            {
                if (host.ConfirmCamp()) southPrompt = 0;
                return;
            }
            // 3. Dispatch readiness guards.
            if (!travel.IsIdle || host.NavigationBusy || now < southNext) return;
            if (southAttempts >= 2) return;
            if (game.Mounted) { host.Dismount(); southNext = now + 2; return; }
            if (!host.SouthReady) return;
            southAttempts++;
            southNext = now + 16;
            bool sent = host.RequestCamp();
            if (sent) southPrompt = now + 7;
            host.Notify($"南岛续罐 {southCrystal} 请求 {southAttempts}/2，派发={sent}，等待落点。");
            return;
        }

        // Cave (from South camp crystal) or Region (from Cave crystal).
        var fallbackToMove = southLeg == SouthLeg.Region;
        var maxApproachDist = southLeg == SouthLeg.Cave ? 55f : 45f;
        var maxApproachSeconds = southLeg == SouthLeg.Cave ? 35.0 : 30.0;

        // 2. Single-leg timeout MUST fire BEFORE TravelBusy/Unknown guards.
        if (southAttempts > 0 && now - southStart >= 40)
        {
            EnterSouthSettling(now, fallbackToMove,
                fallbackToMove
                    ? "区域传送未抵达，保留已筛选候选，从实际位置导航。"
                    : $"未确认抵达{southCrystal}，从实际位置定位。",
                travel, now - southStart);
            return;
        }
        if (southAttempts == 0 && now - southApproachAt >= maxApproachSeconds)
        {
            EnterSouthSettling(now, fallbackToMove,
                fallbackToMove
                    ? "未能回到水晶洞窟魔路交互范围，保留已筛选候选，从实际位置导航。"
                    : "未能接近南岛营地主水晶，从实际位置定位。",
                travel, now - southApproachAt);
            return;
        }

        // 3. Wait for travel to become idle before approaching crystal or dispatching a new request.
        if (!travel.IsIdle) return;
        var sourceCrystal = southLeg == SouthLeg.Cave ? IslandCrystals.SouthCamp : caveTarget;
        var southCrystalState = CrystalForLeg(southCrystal);
        if (southCrystalState.Active) return;
        if (southAttempts > 0 && southCrystalState.Sequence != 0 && southCrystalState.Sequence != southLastHandledCrystalSeq)
        {
            southLastHandledCrystalSeq = southCrystalState.Sequence;
            if (southCrystalState.LastFailure == CrystalFailureKind.DestinationBlocked)
            {
                EnterSouthSettling(now, fallbackToMove,
                    fallbackToMove
                        ? $"目标水晶{southCrystal}不可用，保留已筛选候选，从实际位置导航。"
                        : $"目标水晶{southCrystal}不可用，从实际位置定位。",
                    travel, now - southStart);
                return;
            }
            if (!southCrystalState.Submitted &&
                southCrystalState.LastFailure is CrystalFailureKind.TooFar or CrystalFailureKind.MenuTimeout &&
                southAttempts < 2 && southReapproaches < 2)
            {
                southReapproaches++;
                southNeedReapproach = true;
                southWalksAtReapproach = southWalks;
                southNext = now + 0.5;
                host.Notify($"南岛续罐第{southAttempts}次交互未打开有效菜单（{southCrystalState.LastFailure}），重新靠近（补近{southReapproaches}/2）。");
            }
        }
        var southProbe = host.ProbeIslandCrystal(game.Territory, game.Position);
        if (southNeedReapproach && southWalks > southWalksAtReapproach && !host.NavigationBusy && southProbe.CanInteract)
            southNeedReapproach = false;

        if (!southProbe.CanInteract || southNeedReapproach)
        {
            if (!NorthRoute.At(game.Position, sourceCrystal.CrystalPosition, maxApproachDist, 12) &&
                !(southLeg == SouthLeg.Cave && IslandCrystals.InCampArea(game.Territory, game.Position, maxApproachDist, 12)))
            {
                EnterSouthSettling(now, fallbackToMove,
                    fallbackToMove
                        ? "已离开水晶洞窟魔路附近，保留已筛选候选，从实际位置导航。"
                        : "已离开南岛营地附近，从实际位置定位。",
                    travel, now - southApproachAt);
                return;
            }
            if (Vector3.Distance(game.Position, southProgress) > 1)
            {
                southProgress = game.Position;
                southProgressAt = now;
            }
            if (host.NavigationBusy)
            {
                if (ownsNavigation && now - southProgressAt >= 12)
                { StopOwnNavigation(); southNext = now + 1; }
                return;
            }
            if(ownsNavigation && now-southProgressAt<3)return;
            if (now < southNext) return;
            if (game.Mounted) { host.Dismount(); southNext = now + 2; return; }
            if (!host.NavigationReady()) return;
            if (southWalks >= 3 + southReapproaches)
            {
                EnterSouthSettling(now, fallbackToMove,
                    fallbackToMove
                        ? "多次接近水晶洞窟魔路失败，保留已筛选候选，从实际位置导航。"
                        : "多次接近南岛营地主水晶失败，从实际位置定位。",
                    travel, now - southApproachAt);
                return;
            }
            var approach = ComputeCrystalApproachTarget(game.Position, sourceCrystal, southProbe, southReapproaches);
            southWalks++;
            southNext = now + 10;
            southProgressAt = now;
            southProgress = game.Position;
            ownsNavigation = host.Navigate(approach);
            host.Notify($"南岛续罐接近{sourceCrystal.Name}魔路 {southWalks}/{3 + southReapproaches}（补近{southReapproaches}/2），目标={approach}，受理={ownsNavigation}（{FormatCrystalProbeLog(southProbe, sourceCrystal)}）。");
            return;
        }

        // Player is inside interactable crystal range; stop owned nav and re-verify before interacting.
        if (ownsNavigation && host.NavigationBusy)
        {
            host.Notify($"南岛续罐已进入魔路允许交互距离，停止本助手导航（{FormatCrystalProbeLog(southProbe, sourceCrystal)}）。");
            StopOwnNavigation();
        }
        if (host.NavigationBusy || now < southNext) return;
        var verifiedSouthProbe = host.ProbeIslandCrystal(game.Territory, game.Position);
        if (!verifiedSouthProbe.CanInteract)
        {
            southNeedReapproach = true;
            southWalksAtReapproach = southWalks;
            southNext = Math.Min(southNext, now + 0.5);
            return;
        }
        if (southCrystalState.Submitted || southAttempts >= 2) return;
        if (game.Mounted) { host.Dismount(); southNext = now + 2; return; }
        if (!host.SouthReady) return;
        if (southAttempts == 0) southStart = now;
        southAttempts++;
        southNext = now + 16;
        var accepted = TryDispatchIslandCrystal(southCrystal, out var provider, out var diag);
        host.Notify($"南岛续罐 {southCrystal} 请求 {southAttempts}/2，{provider}受理={accepted}，等待落点" +
                    (diag.Length > 0 ? $"；{diag}" : "。"));
    }

    private bool SouthHint(double now, TreasureHint hint)
    {
        if (southLeg != SouthLeg.CaveProbe) return false;
        southLeg = SouthLeg.None;
        if (!IslandCrystals.TryFindTarget(Island, SouthRoute.Cave, out var cave) ||
            !IslandCrystals.AtCrystalLanding(dynamicProbeOrigin, cave, 32, 12) ||
            SouthRoute.Crystal(hint.Direction) is not { } crystal) return false;
        SouthTravel(now, SouthLeg.Region, crystal);
        return true;
    }
}
