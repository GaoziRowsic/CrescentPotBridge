using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace CrescentPotBridge.Core;

public sealed class PotPointRow
{
    public uint Territory { get; set; }
    public PotSide Side { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public Vector3 Position => new(X,Y,Z);
}
public static class PotPoints
{
    // Snapshot of installed Eureka Linker 1.7.4.0. World XYZ: Y is height.
    public static readonly IReadOnlyList<PotPointRow> All = Load();
    private static IReadOnlyList<PotPointRow> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CrescentPotBridge.Data.pot-points.json")
            ?? throw new InvalidOperationException("缺少南北岛罐子点位表。");
        var rows = JsonSerializer.Deserialize<PotPointRow[]>(stream) ?? [];
        if (rows.Length != 160 || rows.Any(p=>!Routes.Finite(p.Position))) throw new InvalidOperationException("罐子点位表校验失败。");
        foreach(var zone in new uint[]{1252,1346})
        foreach(var side in Enum.GetValues<PotSide>())
            if(rows.Count(p=>p.Territory==zone && p.Side==side)!=(side==PotSide.Reroll?20:30))
                throw new InvalidOperationException("罐子点位分组缺失。");
        return rows;
    }
    public static Vector3[] For(uint territory,PotSide side) =>
        All.Where(p=>p.Territory==territory && p.Side==side).Select(p=>p.Position).Distinct().ToArray();
}
public sealed class CandidateSearch
{
    private List<Vector3> candidates = [];
    private readonly HashSet<Vector3> excluded = [];
    private readonly Dictionary<Vector3,int> probes = [];
    public int Count => candidates.Count;
    public int ExcludedCount => excluded.Count;
    public int Contradictions { get; private set; }
    public Vector3? Target { get; private set; }
    public int TargetProbes => Target is {} p ? probes.GetValueOrDefault(p) : 0;
    public IReadOnlyList<Vector3> Candidates => candidates;
    public void Start(uint territory,PotSide side)
    {
        candidates=PotPoints.For(territory,side).ToList();
        excluded.Clear();probes.Clear();Target=null;Contradictions=0;
    }
    public Vector3? Select(Vector3 position, ISet<Vector3>? blocked = null, Func<Vector3,int>? risk = null)
    {
        Target=candidates.Where(p=>!excluded.Contains(p) && !(blocked?.Contains(p) ?? false)).OrderBy(p=>risk?.Invoke(p) ?? 0).ThenBy(p=>Vector3.DistanceSquared(p,position)).Select(p=>(Vector3?)p).FirstOrDefault();
        return Target;
    }
    public void RestrictTo(Direction region)
    {
        candidates.RemoveAll(p=>NorthRoute.Sector(p)!=region);
        Target=null;Contradictions=0;
    }
    public void ExcludeTarget()
    {
        if(Target is {} p) { excluded.Add(p);candidates.Remove(p); }
        Target=null;
    }
    public Vector3? MarkProbe(Vector3 origin)
    {
        if(Target is {} p && Near(origin,p)) { probes[p]=probes.GetValueOrDefault(p)+1; return p; }
        return null;
    }
    public void UndoUnsentProbe(Vector3? point)
    {
        if(point is {} p && probes.TryGetValue(p,out var count))probes[p]=Math.Max(0,count-1);
    }
    public bool Apply(Vector3 origin,TreasureHint hint)
    {
        if(hint.Kind!=HintKind.Direction || hint.Distance==DistanceBand.Unknown || !Routes.Finite(origin)) return false;
        var result=candidates.Where(p=>!excluded.Contains(p) && Matches(p,origin,hint)).ToList();
        if(result.Count==0) { Contradictions++;return false; }
        candidates=result;Contradictions=0;
        // Do not reset probes or exclusions, even if the hint has the same candidate count.
        if(Target is {} target && !candidates.Contains(target))Target=null;
        return true;
    }
    public static bool Near(Vector3 position,Vector3 target) =>
        Vector2.Distance(new(position.X,position.Z),new(target.X,target.Z))<=3 && Math.Abs(position.Y-target.Y)<=4;
    public static bool Matches(Vector3 point,Vector3 origin,TreasureHint hint)
    {
        var dx=point.X-origin.X;var dz=point.Z-origin.Z;
        var distance=Math.Sqrt(dx*dx+dz*dz);
        var (min,max)=hint.Distance switch
        {
            DistanceBand.Close=>(0d,24d),DistanceBand.Near=>(24d,100d),
            DistanceBand.Far=>(100d,200d),DistanceBand.VeryFar=>(200d,double.PositiveInfinity),
            _=>(double.NaN,double.NaN)
        };
        if(distance<min-1 || distance>max+1 || double.IsNaN(min))return false;
        // North is -Z; game-rendered compass direction avoids guessing raw numeric parameters.
        var angle=Math.Atan2(dx,-dz)*180/Math.PI;
        var difference=Math.Abs(Math.IEEERemainder(angle-(int)hint.Direction*45,360));
        return distance<.1 || difference<=22.5+.01;
    }
}
