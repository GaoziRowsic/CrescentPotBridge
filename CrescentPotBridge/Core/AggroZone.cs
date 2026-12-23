using System.Numerics;
using System.Text.Json;

namespace CrescentPotBridge.Core;

public interface ISafeNavigation
{
    Task<List<Vector3>>? FindVnavPath(Vector3 from,Vector3 to,CancellationToken token);
    bool FollowVnavPath(List<Vector3> path);
    List<Vector3>? VnavWaypoints();
    void LoadAggroSamples();
    IReadOnlyList<AggroZone>? ScanAggro(float margin);
    long PlanEpoch { get; }
    ulong ActivePlan { get; }
    ulong PlanGround(Vector3 from, Vector3 to);
    GroundPlan ReadGroundPlan(ulong id);
    bool ExecuteGroundPlan(ulong id);
    void ReleaseGroundPlan(ulong id);
    Vector3? ProjectGround(Vector3 sample);
    Vector3? ProjectBackupGround(Vector3 sample) => null;
}

public readonly record struct GroundPlan(int State, IReadOnlyList<Vector3>? Path, int PathStatus=1);

public readonly record struct AggroZone(Vector3 Center, float Radius, bool HideUnsafe=false)
{
    public static bool Relevant(int playerLevel,int mobLevel) =>
        playerLevel <= 0 || mobLevel <= 0 || mobLevel >= playerLevel;

    public static Dictionary<uint,float> ParseSamples(JsonElement root)
    {
        var ranges = new Dictionary<uint,float>();
        if (!root.TryGetProperty("AggroRangeConfig",out var config) ||
            !config.TryGetProperty("Calibrations",out var records) || records.ValueKind!=JsonValueKind.Object)
            return ranges;
        foreach (var row in records.EnumerateObject())
        {
            if (!uint.TryParse(row.Name,out var key) || row.Value.ValueKind!=JsonValueKind.Object ||
                !row.Value.TryGetProperty("EdgeRangeSamples",out var samples) || samples.ValueKind!=JsonValueKind.Array) continue;
            var sorted = samples.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.Number)
                .Select(v=>v.GetSingle()).Where(x=>float.IsFinite(x) && x>0 && x<=40).Order().ToArray();
            if (sorted.Length!=0)
                ranges[key]=Math.Clamp(sorted[(int)Math.Ceiling(.75*(sorted.Length-1))]+.5f,10,20.5f);
        }
        return ranges;
    }

    private static Vector2 Flat(Vector3 p)=>new(p.X,p.Z);
    public bool Contains(Vector3 p) => Math.Abs(p.Y-Center.Y)<=6 &&
        Vector2.DistanceSquared(Flat(p),Flat(Center))<=Radius*Radius;

    // Clip to the monster's floor before testing the whole segment in XZ.
    public bool Intersects(Vector3 a, Vector3 b, bool escaping=false)
    {
        float lo=0, hi=1, dy=b.Y-a.Y;
        if (Math.Abs(dy)<.0001f)
        {
            if (Math.Abs(a.Y-Center.Y)>6) return false;
        }
        else
        {
            float x=(Center.Y-6-a.Y)/dy, y=(Center.Y+6-a.Y)/dy;
            lo=Math.Max(lo,Math.Min(x,y)); hi=Math.Min(hi,Math.Max(x,y));
            if (lo>hi) return false;
        }
        var p=Flat(a-Center); var d=Flat(b-a);
        var dot=Vector2.Dot(p,d);
        if (escaping && Contains(a) && dot>=0 && d.LengthSquared()>0) return false;
        var t=d.LengthSquared()>0 ? Math.Clamp(-dot/d.LengthSquared(),lo,hi) : lo;
        return (p+d*t).LengthSquared()<=Radius*Radius;
    }

    public static AggroZone? Blocker(Vector3 from,IReadOnlyList<Vector3> path,IReadOnlyList<AggroZone> zones)
    {
        foreach (var end in path)
        {
            if (end==from) continue;
            foreach (var zone in zones)
                if (zone.Intersects(from,end,true)) return zone;
            from=end;
        }
        foreach (var zone in zones) if (zone.Contains(from)) return zone;
        return null;
    }

    /// <summary>
    /// Danger check for combat escape routes:
    /// - Endpoint must be outside every aggro zone.
    /// - Zones not containing <paramref name="from"/> are strictly avoided (never pull new adds).
    /// - Zones already containing <paramref name="from"/> (chasing mob) allow exiting along curved terrain paths,
    ///   checking full floor-clipped segment closest distance and cumulative deepening relative to <paramref name="from"/>,
    ///   while rejecting paths that cut through the mob center, creep inward over multiple short steps, or re-enter after exiting.
    /// </summary>
    public static AggroZone? EscapeBlocker(Vector3 from, IReadOnlyList<Vector3> path, IReadOnlyList<AggroZone> zones)
    {
        if (zones.Count == 0 || path.Count == 0) return null;
        var finalPoint = path[^1];
        foreach (var zone in zones)
            if (zone.Contains(finalPoint)) return zone;

        foreach (var zone in zones)
        {
            var startedInside = zone.Contains(from);
            var exited = !startedInside;
            var dOrigin = startedInside ? Vector2.Distance(Flat(from), Flat(zone.Center)) : 0f;
            var allowedDip = Math.Min(2f, dOrigin * 0.4f);
            var a = from;
            foreach (var b in path)
            {
                if (b == a) continue;
                if (exited)
                {
                    if (zone.Intersects(a, b, false)) return zone;
                }
                else
                {
                    if (TryClipFloor(a, b, zone.Center.Y, out var lo, out var hi))
                    {
                        var p = Flat(a - zone.Center);
                        var d = Flat(b - a);
                        var lenSq = d.LengthSquared();
                        var t = lenSq > 0 ? Math.Clamp(-Vector2.Dot(p, d) / lenSq, lo, hi) : lo;
                        var minDist = (p + d * t).Length();
                        var dStart = Vector2.Distance(Flat(a), Flat(zone.Center));
                        if (dOrigin - minDist > allowedDip || dStart - minDist > allowedDip)
                            return zone;
                    }
                    if (!zone.Contains(b)) exited = true;
                }
                a = b;
            }
        }
        return null;
    }

    private static bool TryClipFloor(Vector3 a, Vector3 b, float centerY, out float lo, out float hi)
    {
        lo = 0; hi = 1;
        var dy = b.Y - a.Y;
        if (Math.Abs(dy) < .0001f)
            return Math.Abs(a.Y - centerY) <= 6;
        float x = (centerY - 6 - a.Y) / dy, y = (centerY + 6 - a.Y) / dy;
        lo = Math.Max(lo, Math.Min(x, y));
        hi = Math.Min(hi, Math.Max(x, y));
        return lo <= hi;
    }
}
