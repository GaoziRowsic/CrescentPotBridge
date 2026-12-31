using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace CrescentPotBridge.Core;

public enum PotSide { North, South, Reroll }
public enum Direction { North, NorthEast, East, SouthEast, South, SouthWest, West, NorthWest }
public enum Phase { Idle, PreparingStartup, TravelingToCity, TravelingToVillage, Entering, Choosing, Teleporting, Moving, WaitingFate, Fighting, Settling, Probe, AwaitingHint, RouteStep, ManualDanger, Opening, AfterOpening, PreparingExit, Leaving, ReentryDelay, Completed, Faulted, BocchiTreasure, SettlingRound, EvaluatingWait, SearchingCandidates, Recovering, Reviving, TreasureBlocked, ReturningFromIsland, AbandoningTreasure, CurrencyPurchase, AwaitingSecondChance }
public enum DangerPolicy { Manual, Abandon }
public enum SelectionMode { Linker, North, South }
public enum EntryIsland { South, North }
public enum TreasureController { Bocchi, Assistant, Dynamic }
// Retain the persisted numeric IDs so old settings cannot select the wrong cycle.
public enum CompletionAction { SingleWorldCycle = 3, SingleWorldDualIsland = 5 }
public enum HintKind { Direction, Found, SecondChance, Expired, Reward, IslandReward }
public enum DistanceBand { Unknown, Close, Near, Far, VeryFar }
public sealed record TreasureHint(HintKind Kind, Direction Direction = Direction.North, DistanceBand Distance = DistanceBand.Unknown);
public sealed record PotTreasureObject(ulong Id, Vector3 Position, uint BaseId, bool IsEventObject, bool Opened, bool Targetable)
{
    public static bool Allowed(bool eventObject,uint baseId) => eventObject && baseId is 2014741 or 2014742 or 2014743;
    public bool ActualCoffer => Id!=0 && Allowed(IsEventObject,BaseId);

    public static bool Nearby(Vector3 origin,Vector3 point) =>
        Vector2.DistanceSquared(new(origin.X,origin.Z),new(point.X,point.Z))<=144 && Math.Abs(origin.Y-point.Y)<=6;

    // Once a request is accepted, do not silently switch to a different coffer.
    public static PotTreasureObject? Select(IEnumerable<PotTreasureObject> objects,Vector3 origin,
        ulong preferredId,IReadOnlySet<ulong>? excluded=null) =>
        objects.Where(o=>o.ActualCoffer && Nearby(origin,o.Position) && excluded?.Contains(o.Id)!=true &&
            (preferredId!=0 ? o.Id==preferredId : !o.Opened && o.Targetable))
            .MinBy(o=>Vector3.DistanceSquared(o.Position,origin));
}
public sealed record TimerObservation(uint FateId, long SpawnTime, long LastSeenAlive, bool Alive);
public sealed record LinkerSnapshot(bool Available, string InstanceKey, TimerObservation[] Timers, string Detail);
public sealed record PotPrediction(PotSide Side, bool Alive, long? ExpectedSpawn, string Source);
public sealed record GameSnapshot(bool LoggedIn, bool Ready, uint Territory, ulong CharacterId, bool Dead, bool InCombat,
    bool Casting, bool Zoning, bool Mounted, Vector3 Position, bool HasTreasureStatus, uint[] ActiveFates,
    bool InDuty = false, bool NearCityAetheryte = false, uint ZoneServerId = 0, PotStart? NativeStart = null);
public sealed record RunOptions(int MaxRounds = 0, DangerPolicy Danger = DangerPolicy.Manual,
    SelectionMode Selection = SelectionMode.Linker, bool UseBossMod = true,
    bool UseOccs = false, bool DisableAeTargetSelector = false, bool UseMount = true,
    double NavigationSeconds = 240, double ManualWaitSeconds = 1800,
    double PrepositionSeconds = 300, double ReentrySeconds = 15, EntryIsland EntryIsland = EntryIsland.South,
    TreasureController Controller = TreasureController.Bocchi, CompletionAction AfterPot = CompletionAction.SingleWorldCycle,
    double LongWaitSeconds = 600, int ReentryRetries = 2, int ComparisonRetries = 2, bool AutoRecoverNoTreasure = false, bool AutoRevive = false,
    double TreasureRoundSeconds = 0, Navigator TreasureNavigation = Navigator.Navex,
    bool AvoidNorthReroll = true, float AggroMargin = 4, float ReplanSeconds = 1.5f, int DangerWaitSeconds = 30,
    NorthOptions? Northern = null, bool SouthReturnToCamp = true, bool NavigationFallback = true, CurrencyPurchaseSettings? Purchases = null)
{
    public NorthOptions North => Northern ?? NorthOptions.Default;
    public bool NeedsSafePlans => UsesNavex && AvoidNorthReroll && (EntryIsland == EntryIsland.North || AfterPot == CompletionAction.SingleWorldDualIsland);
    public bool UsesNavex => Controller == TreasureController.Dynamic && TreasureNavigation == Navigator.Navex;
}

public sealed class Point
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public bool Probe { get; set; } = true;
    public Vector3 Position => new(X, Y, Z);
}
public sealed class RouteStep
{
    public string Teleport { get; set; } = "";
    public Point? Point { get; set; }
}
public sealed class TreasureRoute
{
    public string Name { get; set; } = "";
    public RouteStep[] Steps { get; set; } = [];
    public Point[] DangerPoints { get; set; } = [];
    public Point? DangerApproach { get; set; }
}
public static class Routes
{
    public static string DirectionName(Direction direction) => direction switch
    {
        Direction.North => "正北", Direction.NorthEast => "东北", Direction.East => "正东", Direction.SouthEast => "东南",
        Direction.South => "正南", Direction.SouthWest => "西南", Direction.West => "正西", Direction.NorthWest => "西北", _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };
    public static string SideName(PotSide side) => side switch { PotSide.North => "北罐", PotSide.South => "南罐", _ => "续罐" };
    public static TreasureRoute? Find(PotSide side, Direction direction) => All.GetValueOrDefault($"{SideName(side)}-{DirectionName(direction)}");
    public static Vector3 Center(PotSide side) => side == PotSide.North ? new(200, 111.7266f, -215) : new(-481, 75, 528);
    public static uint FateId(PotSide side) => side == PotSide.North ? 1976u : 1977u;
    public static PotSide SideForFate(uint id) => id == 1976 ? PotSide.North : PotSide.South;
    public static readonly IReadOnlyDictionary<string, Vector3> Aetherytes = new Dictionary<string, Vector3>
    {
        ["水晶洞窟"] = new(-354.6388f, 99.993385f, -120.4032f), ["石塔水沼"] = new(-384.55502f, 97.29398f, 277.75458f),
        ["古树湿原"] = new(302.4757f, 102.99427f, 305.8504f), ["放浪神圣域遗迹"] = new(-170.1402f, 6.5f, -608.8823f), ["调查队营地"] = new(834.46564f, 73, -695.5838f)
    };
    public static readonly IReadOnlyDictionary<string, TreasureRoute> All = Load();
    private static IReadOnlyDictionary<string, TreasureRoute> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CrescentPotBridge.Data.routes.json")
            ?? throw new InvalidOperationException("内置路线缺失。");
        var rows = JsonSerializer.Deserialize<TreasureRoute[]>(stream) ?? throw new InvalidOperationException("路线读取失败。");
        foreach (var route in rows)
        {
            if (route.Steps.Any(s => s.Point == null && !Aetherytes.ContainsKey(s.Teleport)) ||
                route.Steps.Where(s => s.Point != null).Any(s => !Finite(s.Point!.Position)) || route.DangerPoints.Any(p => !Finite(p.Position)))
                throw new InvalidOperationException($"路线数据无效：{route.Name}");
        }
        return rows.ToDictionary(r => r.Name);
    }
    public static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
}

public enum DrTaskState { Unknown, Idle, Busy }
public readonly record struct DrTaskObservation(DrTaskState State, string Detail);
public enum TravelState { Idle, Busy, Unknown }
public readonly record struct TravelObservation(
    TravelState State,
    string Detail = "")
{
    public bool IsIdle => State == TravelState.Idle;
    public bool IsBusy => State == TravelState.Busy;
    public bool IsUnknown => State == TravelState.Unknown;
}

public interface IAutomationHost : ISafeNavigation, INorthActions, ICurrencyPurchaseHost
{
    bool CheckDependencies(RunOptions options, bool entry, bool needsCityTravel, out string error);
    bool PrepareStartup(out bool waitForBocchiStop, out string error);
    bool TravelBusy { get; }
    TravelObservation ReadTravelState() => new(TravelBusy ? TravelState.Busy : TravelState.Idle);
    DrTaskObservation ReadDrEntryTask() => new(DrTaskState.Unknown, "未接入 DR 任务状态检查");
    bool DrEntryAborted => false;
    string DrEntryDetail => "";
    bool BeginCityTravel(out string error);
    bool BeginVillageTravel(out string error);
    bool CanIslandTeleport(out string reason);
    bool TryReturnAfterDeath(out string reason);
    void CancelTravel();
    bool SendCommand(string command);
    bool NavigationReady(Navigator navigator);
    bool NavigationBusy { get; }
    bool VnavBusy { get; }
    bool Navigate(Vector3 point, Navigator navigator);
    Vector3? FindTreasureApproach(Vector3 target,int attempt, Navigator navigator);
    bool StopNavigation(Navigator navigator);
    bool TryMount();
    void Dismount();
    // True means the native request was invoked, not that the item succeeded.
    // The engine must wait for the corresponding new hint before advancing.
    bool UseTreasureItem();
    bool TryInteractTreasure(out ulong targetId, out bool actualCoffer);
    bool TreasureStillPresent(ulong targetId);
    PotTreasureObject? ReadPotTreasure(Vector3 origin, ulong preferredId, IReadOnlySet<ulong> excluded);
    bool InteractPotTreasure(ulong id, uint baseId);
    bool HasPotLootEvidence(ulong id);
    bool CheckCombatOwnership(out string error);
    bool BeginBocchiObservation(uint fateId, out string error);
    BocchiFarmSnapshot ReadBocchiObservation();
    bool BattleStopConfirmed { get; }
    LinkerSnapshot ReadLinker();
    DrTimerSample ReadDrTimer(IslandIdentity island,long unix)=>DrTimerSample.Missing("未提供 DR 计时");
    void LogTimer(string message) { }
    CrowdSample ReadCrowd(IslandIdentity island,long unix)=>CrowdSample.Missing;
    CrystalProbe ProbeIslandCrystal(uint territory, Vector3 position) => CrystalProbe.Missing;
    CrystalAttemptState ReadIslandCrystalState() => new(false, false, CrystalFailureKind.None, ReadIslandCrystalDiagnostic());
    bool NearIslandCrystal(uint territory, Vector3 position);
    bool TryIslandCrystal(uint aetheryteId, out string diagnostic);
    void CancelIslandCrystal(string reason);
    string ReadIslandCrystalDiagnostic()=>"";
    bool RequestNorthTravelReturn(out string reason) { reason="北岛亚返回接口未接入"; return false; }
    bool ConfirmNorthTravelReturn()=>false;
    bool RequestIslandTravelReturn(EntryIsland island,out string reason)
    {
        if(island==EntryIsland.North)return RequestNorthTravelReturn(out reason);
        reason="南岛亚返回接口未接入";return false;
    }
    bool ConfirmIslandTravelReturn(EntryIsland island)=>island==EntryIsland.North && ConfirmNorthTravelReturn();
    int CountOtherPlayers(Vector3 origin, float radius);
    void ShowDanger(IReadOnlyList<Point> points);
    void RestoreMarkers();
    void Notify(string text, bool error = false);
}
