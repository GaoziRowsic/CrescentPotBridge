using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;

namespace CrescentPotBridge.Core;

public enum EntryObservation
{
    None,
    WaitingForZone,
    Zoning,
    StabilizingArrival,
    Arrived,
    BouncedBack,
    CoordinateAnomaly,
    DrTimedOut,
    TimedOut
}

public static class VillageCoordinates
{
    // Observed normal Phantom Village (1278) entrance anchor in live logs.
    public static readonly Vector3 Anchor = new(-74.3f, 5f, -15.5f);
    public const float MaxNormalFlatDistance = 350f;
    public const float MinNormalY = -50f;
    public const float MaxNormalY = 120f;

    public static bool IsAnomalous(Vector3 pos)
    {
        if (!Routes.Finite(pos)) return true;
        if (NorthRoute.At(pos, NorthRoute.Camp, 80f, 30f)) return true;
        if (NorthRoute.At(pos, Routes.Aetherytes[SouthRoute.Camp], 80f, 30f)) return true;
        var flat = Vector2.Distance(new(pos.X, pos.Z), new(Anchor.X, Anchor.Z));
        return flat > MaxNormalFlatDistance || pos.Y is < MinNormalY or > MaxNormalY;
    }

    public static string Describe(Vector3 pos)
    {
        if (!Routes.Finite(pos)) return "坐标非有限数值";
        if (NorthRoute.At(pos, NorthRoute.Camp, 80f, 30f))
            return $"幻境村(1278)持续保留北岛营地附近坐标 {pos}";
        if (NorthRoute.At(pos, Routes.Aetherytes[SouthRoute.Camp], 80f, 30f))
            return $"幻境村(1278)持续保留南岛营地附近坐标 {pos}";
        return $"幻境村(1278)坐标超出正常范围 {pos}（正常参考锚点 {Anchor}）";
    }
}

/// <summary>Read-only reflection reader for DailyRoutines FieldEntryCommand TaskHelper state.
/// Never invokes mutating methods or retains references across ticks.</summary>
public static class DrTaskReader
{
    public const string TaskHelperTypeName = "OmenTools.Threading.TaskHelper.TaskHelper";

    public static DrTaskObservation ReadFromAssembly(Assembly? drAssembly)
    {
        if (drAssembly == null) return new(DrTaskState.Unknown, "DailyRoutines 未加载");
        try
        {
            var managerType = drAssembly.GetType("DailyRoutines.Manager.ModuleManager", false);
            if (managerType == null) return new(DrTaskState.Unknown, "DR 缺少 ModuleManager 类型");
            var instanceMethod = managerType.GetMethod("Instance",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy,
                Type.EmptyTypes);
            if (instanceMethod == null) return new(DrTaskState.Unknown, "DR ModuleManager 缺少静态 Instance()");
            var manager = instanceMethod.Invoke(null, null);
            if (manager == null) return new(DrTaskState.Unknown, "DR ModuleManager 尚未就绪");
            var getModule = managerType.GetMethod("GetModuleByName",
                BindingFlags.Public | BindingFlags.Instance,
                [typeof(string)]);
            if (getModule == null) return new(DrTaskState.Unknown, "DR ModuleManager 缺少 GetModuleByName");
            var module = getModule.Invoke(manager, ["FieldEntryCommand"]);
            if (module == null) return new(DrTaskState.Unknown, "DR 未找到 FieldEntryCommand 模块实例");
            return ReadModule(module);
        }
        catch (Exception ex)
        {
            return new(DrTaskState.Unknown, "读取 DR 任务状态异常：" + ex.GetBaseException().GetType().Name);
        }
    }

    public static DrTaskObservation ReadModule(object module, string? helperTypeName = null)
    {
        try
        {
            var expectedHelper = helperTypeName ?? TaskHelperTypeName;
            var type = module.GetType();
            if (ReadBoolProp(type, module, "IsDisposed") == true)
                return new(DrTaskState.Unknown, "DR FieldEntryCommand 已释放");
            if (ReadBoolProp(type, module, "IsEnabled") == false)
                return new(DrTaskState.Unknown, "DR FieldEntryCommand 未启用");

            var helpers = new List<object>();
            void AddHelper(object? candidate)
            {
                if (candidate == null) return;
                if (candidate.GetType().FullName != expectedHelper) return;
                if (!helpers.Any(h => ReferenceEquals(h, candidate))) helpers.Add(candidate);
            }

            for (var cur = type; cur != null; cur = cur.BaseType)
            {
                var prop = cur.GetProperty("TaskHelper", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (prop != null && prop.GetIndexParameters().Length == 0)
                    AddHelper(prop.GetValue(module));
            }
            const BindingFlags fieldFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var cur = type; cur != null; cur = cur.BaseType)
            {
                foreach (var field in cur.GetFields(fieldFlags))
                {
                    if (field.FieldType.IsPrimitive || field.FieldType == typeof(string)) continue;
                    var val = field.IsStatic ? field.GetValue(null) : field.GetValue(module);
                    AddHelper(val);
                }
            }

            var liveCount = 0;
            foreach (var helper in helpers)
            {
                var ht = helper.GetType();
                if (ReadBoolProp(ht, helper, "IsDisposed") == true) continue;
                var isBusy = ReadBoolProp(ht, helper, "IsBusy");
                var count = ReadIntProp(ht, helper, "CurrentTasksCount");
                if (isBusy == null || count == null)
                    return new(DrTaskState.Unknown, "DR TaskHelper 缺少 IsBusy 或 CurrentTasksCount 属性");
                liveCount++;
                if (isBusy.Value || count.Value > 0)
                {
                    var name = ReadStringProp(ht, helper, "CurrentTaskName") ?? "";
                    var label = string.IsNullOrWhiteSpace(name) ? "未命名任务" : name;
                    return new(DrTaskState.Busy, $"DR FieldEntryCommand 运行中（队列={count.Value}，任务={label}）");
                }
            }

            if (liveCount == 0)
                return new(DrTaskState.Unknown, "DR FieldEntryCommand 未持有可读的活动 TaskHelper 实例");
            return new(DrTaskState.Idle, $"DR FieldEntryCommand TaskHelper 空闲（已核对 {liveCount} 个实例）");
        }
        catch (Exception ex)
        {
            return new(DrTaskState.Unknown, "读取 DR 模块 TaskHelper 异常：" + ex.GetBaseException().GetType().Name);
        }
    }

    private static PropertyInfo? FindProp(Type type, string name)
    {
        for (var cur = type; cur != null; cur = cur.BaseType)
        {
            var p = cur.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (p != null && p.GetIndexParameters().Length == 0) return p;
        }
        return null;
    }

    private static bool? ReadBoolProp(Type type, object target, string name) =>
        FindProp(type, name)?.GetValue(target) is bool b ? b : null;

    private static int? ReadIntProp(Type type, object target, string name) =>
        FindProp(type, name)?.GetValue(target) is int i ? i : null;

    private static string? ReadStringProp(Type type, object target, string name) =>
        FindProp(type, name)?.GetValue(target) as string;
}

/// <summary>Read-only tail watcher for DailyRoutines entry task abort/timeout lines matching the current target island.</summary>
public sealed class DrEntryLog(string path)
{
    private readonly StringBuilder pending = new();
    private long position;
    private DateTime creation;
    private DateTimeOffset armedAt;
    private uint expectedTerritory;
    private volatile bool armed;
    private bool discardLine;
    public bool IsArmed => armed;
    public bool Aborted { get; private set; }
    public string Detail { get; private set; } = "";

    public void Arm(DateTimeOffset now, uint targetTerritory)
    {
        armed = false; pending.Clear(); discardLine = false; Aborted = false; Detail = "";
        expectedTerritory = targetTerritory;
        try
        {
            using var stream = Open();
            position = stream.Length;
            creation = File.GetCreationTimeUtc(path);
            armedAt = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
            armed = true;
        }
        catch (Exception ex)
        {
            Detail = "无法读取DR任务日志：" + ex.GetType().Name;
        }
    }

    public void Disarm() => armed = false;

    private FileStream Open() => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public (bool Aborted, string Detail) Poll()
    {
        if (!armed || Aborted) return (Aborted, Detail);
        try
        {
            using var stream = Open();
            var currentCreation = File.GetCreationTimeUtc(path);
            if (currentCreation != creation || stream.Length < position)
            {
                position = 0; creation = currentCreation; pending.Clear(); discardLine = false;
            }
            stream.Position = position;
            var bytes = new byte[(int)Math.Min(262144, stream.Length - position)];
            var count = stream.Read(bytes);
            position += count;
            // Decode UTF-8 line by line so Chinese DR abort messages match accurately.
            var text = Encoding.UTF8.GetString(bytes, 0, count);
            foreach (var ch in text)
            {
                if (ch == '\n')
                {
                    if (!discardLine) ObserveLine(pending.ToString().TrimEnd('\r'));
                    pending.Clear(); discardLine = false;
                }
                else if (!discardLine)
                {
                    if (pending.Length >= 4096) { pending.Clear(); discardLine = true; }
                    else pending.Append(ch);
                }
            }
        }
        catch { }
        return (Aborted, Detail);
    }

    private void ObserveLine(string line)
    {
        if (line.StartsWith('\uFEFF')) line = line[1..];
        if (line.Length < 45 || expectedTerritory == 0 ||
            !DateTimeOffset.TryParseExact(line.AsSpan(0, 30), "yyyy-MM-dd HH:mm:ss.fff zzz",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            time < armedAt) return;
        if (!line.Contains("[DailyRoutines]", StringComparison.Ordinal)) return;
        // Require BOTH the abort marker and the exact current target territory wait task,
        // so unrelated DR modules (market, crafting, etc.) or prior-island aborts cannot false-trigger.
        var targetTagSpaced = $"等待进入目标区域: {expectedTerritory}";
        var targetTagCompact = $"等待进入目标区域:{expectedTerritory}";
        if (line.Contains("放弃了所有任务", StringComparison.Ordinal) &&
            (line.Contains(targetTagSpaced, StringComparison.Ordinal) ||
             line.Contains(targetTagCompact, StringComparison.Ordinal)))
        {
            Aborted = true;
            var body = line.Length > 200 ? line[..200] : line;
            Detail = body;
        }
    }
}

public sealed partial class AutomationEngine
{
    public const double EntryArrivalStableSeconds = 2.0;
    public const double EntryBounceStableSeconds = 3.0;
    public const double CoordinateAnomalyStableSeconds = 5.0;
    public const double DrIdleConfirmSeconds = 2.0;
    public const double DrUnknownQuietSeconds = 90.0;
    public const double DrUnknownStationarySeconds = 10.0;
    public const int EntryRecoveryBatchSize = 3;

    public EntryObservation EntryStatus { get; private set; } = EntryObservation.None;
    public string EntryDetail { get; private set; } = "尚未进入新月岛。";
    public int EntryRecoveryAttempts { get; private set; }
    public DrTaskObservation LastDrTask { get; private set; } = new(DrTaskState.Unknown, "尚未检查 DR 任务状态");

    private double entrySentAt = -100;
    private bool entrySawZoning, entrySawTarget, entrySawBounceBack;
    private double entryTargetStableSince = -1, entryBounceBackSince = -1, entryDrAbortSince = -1;
    private double villageMismatchSince = -1;
    private double drIdleSince = -1, drUnknownQuietSince = -1, drAbortSettleSince = -1;
    private Vector3 drUnknownLastPos;
    private bool entryRecoveryActive, recoveringTravel;
    private bool drEntryPending;
    private double lastCoordLogAt = -100;

    private void ResetEntrySession()
    {
        EntryStatus = EntryObservation.None;
        EntryDetail = "尚未进入新月岛。";
        EntryRecoveryAttempts = 0;
        LastDrTask = new(DrTaskState.Unknown, "尚未检查 DR 任务状态");
        entrySentAt = -100;
        entrySawZoning = entrySawTarget = entrySawBounceBack = false;
        entryTargetStableSince = entryBounceBackSince = entryDrAbortSince = villageMismatchSince = -1;
        drIdleSince = drUnknownQuietSince = drAbortSettleSince = -1;
        drUnknownLastPos = Vector3.Zero;
        entryRecoveryActive = recoveringTravel = drEntryPending = false;
        lastCoordLogAt = -100;
    }

    private void ResetEntryAttemptTracking(double now)
    {
        entrySentAt = now;
        drEntryPending = true;
        entrySawZoning = entrySawTarget = entrySawBounceBack = false;
        entryTargetStableSince = entryBounceBackSince = entryDrAbortSince = villageMismatchSince = -1;
        drIdleSince = drUnknownQuietSince = drAbortSettleSince = -1;
        drUnknownLastPos = game.Position;
        EntryStatus = EntryObservation.WaitingForZone;
        EntryDetail = $"已派发进岛请求（目标区域 {TargetIsland}），等待读图与稳定加载。";
    }

    private void ClearEntryRecoveryOnArrival()
    {
        EntryStatus = EntryObservation.Arrived;
        EntryDetail = $"已稳定进入目标区域 {TargetIsland}，位置={game.Position}。";
        EntryRecoveryAttempts = 0;
        entryRecoveryActive = false;
        recoveringTravel = false;
        drEntryPending = false;
        entryTargetStableSince = entryBounceBackSince = entryDrAbortSince = villageMismatchSince = -1;
        drIdleSince = drUnknownQuietSince = drAbortSettleSince = -1;
    }

    private DrTaskObservation SafeReadDrTask()
    {
        try { return LastDrTask = host.ReadDrEntryTask(); }
        catch (Exception ex)
        {
            return LastDrTask = new(DrTaskState.Unknown, "DR 任务状态接口异常：" + ex.GetBaseException().GetType().Name);
        }
    }

    /// <summary>
    /// Tri-state DR task gate:
    /// - Busy: ALWAYS wait (even past 35s/90s), never launch parallel travel or /pdrfe.
    /// - Idle: allow after brief stability confirmation (or immediate with matching abort log).
    /// - Unknown: never mask as Idle. Allow on matching current-request abort log (after 2s settle),
    ///   or after a conservative 90s + 10s stationary quiet window with explicit warning (avoiding infinite deadlock).
    /// </summary>
    private bool CheckDrEntryClear(double now, out string blockReason)
    {
        var obs = SafeReadDrTask();
        if (obs.State == DrTaskState.Busy)
        {
            drIdleSince = drUnknownQuietSince = drAbortSettleSince = -1;
            blockReason = $"DR 进岛任务仍在运行（{obs.Detail}），等待其结束，避免旧任务与新任务并行。";
            return false;
        }
        if (obs.State == DrTaskState.Idle)
        {
            drUnknownQuietSince = drAbortSettleSince = -1;
            if (!drEntryPending) { blockReason = ""; return true; }
            if (host.DrEntryAborted) { drEntryPending = false; blockReason = ""; return true; }
            if (drIdleSince < 0) drIdleSince = now;
            if (now - drIdleSince < DrIdleConfirmSeconds)
            {
                blockReason = $"DR 进岛任务已报告空闲（{obs.Detail}），持续核验 {now - drIdleSince:F1}/{DrIdleConfirmSeconds:F1} 秒。";
                return false;
            }
            drEntryPending = false;
            blockReason = "";
            return true;
        }

        // DrTaskState.Unknown: never silently treat as confirmed Idle.
        drIdleSince = -1;
        if (!drEntryPending) { blockReason = ""; return true; }
        if (host.DrEntryAborted)
        {
            drUnknownQuietSince = -1;
            if (drAbortSettleSince < 0) drAbortSettleSince = now;
            if (now - drAbortSettleSince < DrIdleConfirmSeconds)
            {
                blockReason = $"DR 实时状态未知（{obs.Detail}），已捕获目标区 {TargetIsland} 放弃日志，静默确认中。";
                return false;
            }
            drEntryPending = false;
            blockReason = "";
            return true;
        }
        drAbortSettleSince = -1;

        var activeMotion = game.Zoning || !game.Ready || host.NavigationBusy || host.TravelBusy ||
            Vector3.Distance(game.Position, drUnknownLastPos) > 1f;
        if (activeMotion || drUnknownQuietSince < 0)
        {
            drUnknownQuietSince = now;
            drUnknownLastPos = game.Position;
        }

        var sinceSent = now - entrySentAt;
        var quietElapsed = now - drUnknownQuietSince;
        if (sinceSent < DrUnknownQuietSeconds || quietElapsed < DrUnknownStationarySeconds)
        {
            var remain = Math.Max(Math.Max(0, DrUnknownQuietSeconds - sinceSent), Math.Max(0, DrUnknownStationarySeconds - quietElapsed));
            blockReason = $"DR 任务状态未知（{obs.Detail}），且未收到目标区 {TargetIsland} 放弃日志；保守退避观察中（剩余约{remain:0}秒），不将短等待视为任务已结束。";
            return false;
        }

        drEntryPending = false;
        drUnknownQuietSince = -1;
        blockReason = "";
        host.Notify($"[保守恢复] DR 任务状态无法确认（{obs.Detail}）且未收到目标区 {TargetIsland} 放弃日志，已在连续静默 {sinceSent:0} 秒后执行保守重试；若再次失败将继续延长退避。", true);
        return true;
    }

    private static double EntryBackoffSeconds(int attempt) => attempt switch
    {
        <= 1 => 15,
        2 => 30,
        3 => 45,
        4 => 120,
        5 => 180,
        6 => 240,
        _ => 300
    };

    private bool CanRecoverEntryFault() =>
        Active && options.AutoRecoverNoTreasure && game.LoggedIn && game.CharacterId == character &&
        !game.Dead && !game.HasTreasureStatus &&
        (State == Phase.Entering && game.Territory == Village ||
         State == Phase.ReentryDelay && game.Territory == Village ||
         State == Phase.PreparingStartup && game.Territory == Village && VillageCoordinates.IsAnomalous(game.Position) ||
         State == Phase.Recovering && entryRecoveryActive && game.Territory is Village or City ||
         recoveringTravel && State is Phase.TravelingToCity or Phase.TravelingToVillage &&
         game.Territory is Village or City);

    private void CancelOwnedTravel()
    {
        ClearIslandCrystalWait("结束当前阶段或停止");
        if (!ownsTravel) return;
        ownsTravel = false;
        host.CancelTravel();
    }

    /// <summary>
    /// Observe territory/zoning transitions during Phase.Entering BEFORE Tick's zoning early-returns,
    /// so brief 1278 -> 1346 -> 1278 flickers during loading are captured accurately.
    /// </summary>
    private void ObserveEnteringTransition(GameSnapshot snapshot, double now)
    {
        if (State != Phase.Entering) return;
        if (snapshot.Zoning || !snapshot.Ready)
        {
            entrySawZoning = true;
            entryTargetStableSince = -1;
            entryBounceBackSince = -1;
            villageMismatchSince = -1;
            if (snapshot.Territory == TargetIsland)
            {
                entrySawTarget = true;
                EntryStatus = EntryObservation.Zoning;
                EntryDetail = $"读图中：已观察到目标区域 {TargetIsland}，角色尚未加载稳定。";
            }
            else if (snapshot.Territory == Village && entrySawTarget)
            {
                entrySawBounceBack = true;
                EntryStatus = EntryObservation.Zoning;
                EntryDetail = $"读图中：区域由 {TargetIsland} 回退至幻境村(1278)，等待读图结束后核实位置与DR状态。";
            }
            return;
        }
        if (snapshot.Territory == TargetIsland)
        {
            entrySawTarget = true;
            entryBounceBackSince = -1;
            villageMismatchSince = -1;
            if (!Routes.Finite(snapshot.Position))
            {
                entryTargetStableSince = -1;
                EntryStatus = EntryObservation.CoordinateAnomaly;
                EntryDetail = $"目标区域 {TargetIsland} 坐标无效，继续等待稳定。";
                return;
            }
            if (entryTargetStableSince < 0) entryTargetStableSince = now;
            EntryStatus = EntryObservation.StabilizingArrival;
            EntryDetail = $"目标区域 {TargetIsland} 已加载，稳定观察 {now - entryTargetStableSince:F1}/{EntryArrivalStableSeconds:F1} 秒。";
        }
        else if (snapshot.Territory == Village)
        {
            entryTargetStableSince = -1;
            if (entrySawTarget) entrySawBounceBack = true;
        }
    }

    private bool CheckStableVillageCoordinateAnomaly(double now)
    {
        if (!game.LoggedIn || !game.Ready || game.Zoning || game.Territory != Village)
        {
            villageMismatchSince = -1;
            return false;
        }
        if (!VillageCoordinates.IsAnomalous(game.Position))
        {
            villageMismatchSince = -1;
            return false;
        }
        if (villageMismatchSince < 0)
        {
            villageMismatchSince = now;
            if (now - lastCoordLogAt >= 15)
            {
                lastCoordLogAt = now;
                host.Notify($"[诊断] 观察到{VillageCoordinates.Describe(game.Position)}，持续观察{CoordinateAnomalyStableSeconds:0}秒以排除读图瞬间波动。");
            }
        }
        return now - villageMismatchSince >= CoordinateAnomalyStableSeconds;
    }

    private void TickEntering(double now)
    {
        if (game.Territory == TargetIsland)
        {
            if (entryTargetStableSince < 0) entryTargetStableSince = now;
            if (now - entryTargetStableSince >= EntryArrivalStableSeconds)
            {
                ClearEntryRecoveryOnArrival();
                OnIslandArrival(now);
            }
            return;
        }
        if (game.Territory != Village) return;

        // 1. Check sustained coordinate anomaly in Phantom Village.
        if (CheckStableVillageCoordinateAnomaly(now))
        {
            EntryStatus = EntryObservation.CoordinateAnomaly;
            var reason = $"{VillageCoordinates.Describe(game.Position)}（曾见目标区={entrySawTarget}，曾见回退={entrySawBounceBack}）";
            EntryDetail = reason;
            if (CanRecoverEntryFault())
                BeginEntryRecovery(now, EntryObservation.CoordinateAnomaly, reason);
            else
                Fault(now, $"进入新月岛异常：{reason}，已停止。");
            return;
        }

        // 2. Check brief entry followed by bounce-back to Phantom Village.
        if (entrySawTarget)
        {
            if (entryBounceBackSince < 0) entryBounceBackSince = now;
            EntryStatus = EntryObservation.BouncedBack;
            EntryDetail = $"检测到短暂进入目标区域 {TargetIsland} 后回退至幻境村(1278)，稳定观察 {now - entryBounceBackSince:F1}/{EntryBounceStableSeconds:F1} 秒，位置={game.Position}。";
            if (now - entryBounceBackSince >= EntryBounceStableSeconds)
            {
                var anom = VillageCoordinates.IsAnomalous(game.Position);
                var kind = anom ? EntryObservation.CoordinateAnomaly : EntryObservation.BouncedBack;
                var reason = anom
                    ? $"短暂进入区域 {TargetIsland} 后回退至幻境村(1278)，且{VillageCoordinates.Describe(game.Position)}"
                    : $"短暂进入区域 {TargetIsland} 后回退至幻境村(1278)，当前位置={game.Position}";
                if (CanRecoverEntryFault())
                    BeginEntryRecovery(now, kind, reason);
                else
                    Fault(now, $"进入新月岛异常：{reason}，已停止。");
            }
            return;
        }

        // 3. Check explicit DailyRoutines entry task abort/timeout matching THIS target island.
        if (host.DrEntryAborted && now - entrySentAt >= 5)
        {
            if (entryDrAbortSince < 0) entryDrAbortSince = now;
            EntryStatus = EntryObservation.DrTimedOut;
            EntryDetail = $"DR 进岛任务已超时放弃（{host.DrEntryDetail}），等待稳定并核实DR空闲后自动恢复。";
            if (now - entryDrAbortSince >= 2)
            {
                var reason = $"DR 目标区 {TargetIsland} 进岛任务超时放弃，当前仍在幻境村(1278)";
                if (CanRecoverEntryFault())
                    BeginEntryRecovery(now, EntryObservation.DrTimedOut, reason);
                else
                    Fault(now, reason + "，已停止。");
            }
            return;
        }
        entryDrAbortSince = -1;
    }

    private void BeginEntryRecovery(double now, EntryObservation kind, string reason)
    {
        StopOwnNavigation();
        CancelOwnedTravel();
        StopBattle();
        RunId++; ProbeId++;
        RecoveryCount++;
        EntryRecoveryAttempts++;
        entryRecoveryActive = true;
        recoveringTravel = false;
        recoveryMoving = false;
        EntryStatus = kind;
        var backoff = EntryBackoffSeconds(EntryRecoveryAttempts);
        var batchNote = EntryRecoveryAttempts > EntryRecoveryBatchSize
            ? $"（已超单批上限{EntryRecoveryBatchSize}次，延长间隔至{backoff:0}秒继续观察并重试，不永久停止）"
            : $"（第{EntryRecoveryAttempts}/{EntryRecoveryBatchSize}次，退避{backoff:0}秒）";
        recoveryReason = reason;
        EntryDetail = $"进岛恢复{batchNote}：{reason}";
        RecoveryDetail = $"已记录进岛问题：{reason}{batchNote}；等待DR旧任务结束、空闲且无财宝状态后自动恢复。";
        host.Notify(RecoveryDetail, true);
        adaptiveEvaluation = true;
        adaptiveExit = false;
        recoveringExit = false;
        stableSince = -1;
        recoveryNoticeAt = now + 30;
        nextAction = now + backoff;
        Change(Phase.Recovering, now, $"进岛异常自动恢复{batchNote}：先停止助手拥有任务并核实DR任务结束，有财宝状态时不进退岛。");
    }

    private void TickEntryRecovery(double now)
    {
        // If we actually landed cleanly in TargetIsland, verify stability and resume.
        if (game.Territory == TargetIsland && game.Ready && !game.Zoning && !game.Dead)
        {
            if (entryTargetStableSince < 0) entryTargetStableSince = now;
            if (now - entryTargetStableSince >= EntryArrivalStableSeconds)
            {
                ClearEntryRecoveryOnArrival();
                OnIslandArrival(now);
            }
            return;
        }
        entryTargetStableSince = -1;

        if (exitRequested && !game.HasTreasureStatus && !game.InCombat && !game.Casting && !host.TravelBusy)
        {
            entryRecoveryActive = false;
            recoveringTravel = false;
            Cleanup();
            Change(Phase.Completed, now, "按请求结束进岛恢复并留在当前安全区。");
            return;
        }

        // Respect treasure status, combat, casting, external navigation, travel, and Bocchi ownership.
        // Never stop unowned external navigation here.
        if (game.HasTreasureStatus || game.InCombat || game.Casting || game.Zoning || !game.Ready ||
            host.NavigationBusy || host.TravelBusy || !host.CheckCombatOwnership(out _) ||
            waitingBattleStop && !host.BattleStopConfirmed)
        {
            stableSince = -1;
            drIdleSince = -1;
            drUnknownQuietSince = -1;
            if (now >= recoveryNoticeAt)
            {
                var why = game.HasTreasureStatus ? "检测到财宝状态，暂停进岛恢复并保护当前寻宝"
                    : host.NavigationBusy ? "检测到导航忙碌（保留外部/当前导航，不强行取消）"
                    : host.TravelBusy ? "检测到旅行任务仍在执行"
                    : "当前战斗、施法、读图或外部任务未结束";
                host.Notify($"进岛自动恢复等待中：{why}。");
                recoveryNoticeAt = now + 30;
            }
            return;
        }

        // Verify previous DR entry task has finished before starting any new travel or entry.
        if (!CheckDrEntryClear(now, out var drBlock))
        {
            stableSince = -1;
            Detail = drBlock;
            EntryDetail = drBlock;
            if (now >= recoveryNoticeAt)
            {
                host.Notify(drBlock);
                recoveryNoticeAt = now + 30;
            }
            return;
        }

        if (stableSince < 0) stableSince = now;
        if (now - stableSince < 3 || now < nextAction)
        {
            var wait = Math.Max(0, nextAction - now);
            if (wait > 0)
                Detail = $"进岛恢复冷却中，剩余{wait:0}秒后重试（已累计{EntryRecoveryAttempts}次，位置={game.Position}）。";
            return;
        }
        waitingBattleStop = false;
        battleStarted = false;

        // City (1185): complete normal Lifestream leg back to Phantom Village.
        if (game.Territory == City)
        {
            if (game.NearCityAetheryte)
            {
                if (host.BeginVillageTravel(out var villageErr))
                {
                    ownsTravel = true;
                    recoveringTravel = true;
                    Change(Phase.TravelingToVillage, now, "坐标恢复：已在图莱尤拉主水晶附近，等待正常都市传送网回到幻境村并核实落点。");
                    return;
                }
                ScheduleEntryRecoveryRetry(now, "图莱尤拉都市传送至幻境村暂不可用：" + villageErr);
                return;
            }
            if (host.BeginCityTravel(out var cityErr))
            {
                ownsTravel = true;
                recoveringTravel = true;
                Change(Phase.TravelingToCity, now, "坐标恢复：请求正常传送到图莱尤拉主水晶，确认落点后返回幻境村。");
                return;
            }
            ScheduleEntryRecoveryRetry(now, "图莱尤拉传送暂不可用：" + cityErr);
            return;
        }

        // Phantom Village (1278): verify coordinate consistency before retrying DR entry.
        if (game.Territory == Village)
        {
            if (VillageCoordinates.IsAnomalous(game.Position))
            {
                if (host.BeginCityTravel(out var cityErr))
                {
                    ownsTravel = true;
                    recoveringTravel = true;
                    EntryStatus = EntryObservation.CoordinateAnomaly;
                    EntryDetail = $"幻境村坐标异常 {game.Position}，通过正常传送图莱尤拉主水晶后返回幻境村核实落点。";
                    Change(Phase.TravelingToCity, now, EntryDetail);
                    return;
                }
                ScheduleEntryRecoveryRetry(now, $"幻境村坐标仍异常（{game.Position}），可靠传送恢复暂不可用：{cityErr}");
                return;
            }

            // Normal position in Phantom Village, DR idle, no treasure, backoff elapsed -> retry entry!
            adaptiveEvaluation = true;
            islandVisits.Leave();
            EntryDetail = $"幻境村位置正常（{game.Position}），DR任务已结束，恢复进入{(currentIsland == EntryIsland.North ? "北岛" : "南岛")}。";
            BeginEntry(now);
            return;
        }

        ScheduleEntryRecoveryRetry(now, $"当前区域 {game.Territory} 无法直接恢复进岛，等待人工确认或安全返回。");
    }

    private void ScheduleEntryRecoveryRetry(double now, string reason)
    {
        EntryRecoveryAttempts++;
        var backoff = EntryBackoffSeconds(EntryRecoveryAttempts);
        nextAction = now + backoff;
        stableSince = -1;
        recoveryNoticeAt = now + Math.Max(30, backoff);
        EntryDetail = $"{reason}；{backoff:0}秒后继续观察并重试（第{EntryRecoveryAttempts}次）。";
        RecoveryDetail = EntryDetail;
        Detail = EntryDetail;
        host.Notify(EntryDetail, true);
    }
}
