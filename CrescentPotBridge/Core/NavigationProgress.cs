using System.Numerics;

namespace CrescentPotBridge.Core;

// An idle IPC sample alone does not prove that the character has stopped.
// Keep the anchor fixed through small oscillations. A real bypass may increase distance.
internal sealed class NavigationProgress
{
    private Vector3 anchor;
    public double LastProgress { get; private set; }
    public float Displacement { get; private set; }
    public void Reset(Vector3 position, double now)
    {
        anchor=position;
        LastProgress=now;
        Displacement=0;
    }
    public bool Observe(Vector3 position, double now)
    {
        var displacement=Vector3.Distance(anchor,position);
        if(!float.IsFinite(displacement) || displacement<2) return false;
        Displacement=displacement;
        anchor=position;
        LastProgress=now;
        return true;
    }
}

public sealed partial class AutomationEngine
{
    private readonly NavigationProgress movementProgress = new(), legProgress = new();
    private Vector3? movementVia;
    private bool wasMoving;
    private int routeFailures;

    private Vector3? SideStep(Vector3 target,int attempt)
    {
        var delta=target-game.Position;
        delta.Y=0;
        if(delta.LengthSquared()<9 || !Routes.Finite(delta))return null;
        var forward=Vector3.Normalize(delta);
        var side=new Vector3(-forward.Z,0,forward.X);
        foreach(var sign in new[]{1,-1})
        {
            var sample=game.Position + forward*Math.Min(3,delta.Length()*.4f) +
                side*(sign*(attempt%2==1 ? 1 : -1)*(4+attempt));
            if(ProjectSafeGround(sample) is {} p && Vector3.Distance(p,sample)<=4 &&
                MathF.Abs(p.Y-game.Position.Y)<=4 && Vector3.Distance(p,game.Position)>=3)
                return p;
        }
        return null;
    }

    private bool ReplanTreasure(double now,string reason)
    {
        ReleaseLeg();
        routeFailures++;
        planAt=now+Math.Max(.5,options.ReplanSeconds);
        host.Trace("NAVEX",$"{reason}，目标={legEnd}，距离={Vector3.Distance(game.Position,legEnd):F1}，位移={legProgress.Displacement:F1}，失败={routeFailures}/3，中转={bypassLeg}");
        if(escaping || legs>=8 || routeFailures>=3)return false;
        if(detours.Count==0 && SideStep(legEnd,routeFailures) is {} step)
            detours.Enqueue(step);
        AvoidNotice(now,$"{reason}，保留候选，重新核验路线或中转点。");
        return true;
    }

    private bool WithinPotArea(PotSide side)
    {
        if(game.Territory!=Zone.Territory || !Routes.Finite(game.Position))return false;
        uint id=Zone.FateId(side);
        if(game.ActiveFates.Contains(id) && id!=suppressedApproachFate &&
            game.PotAreas?.FirstOrDefault(a=>a.Id==id) is {} area && area.Valid)
            return area.Contains(game.Position);
        return Vector3.Distance(game.Position,Zone.Center(side))<=8;
    }

    private Vector3 PotGoal(PotSide side)
    {
        uint id=Zone.FateId(side);
        return game.ActiveFates.Contains(id) && game.PotAreas?.FirstOrDefault(a=>a.Id==id) is {} area && area.Valid
            ? area.Center : Zone.Center(side);
    }
}

public readonly record struct PotArea(uint Id,Vector3 Center,float Radius)
{
    public bool Valid => Routes.Finite(Center) && Center!=Vector3.Zero && Radius is >0 and <500;
    // Allow a small margin for position sampling at the edge, reject stacked terrain.
    public bool Contains(Vector3 point) => Valid && MathF.Abs(point.Y-Center.Y)<=6 &&
        Vector2.Distance(new(point.X,point.Z),new(Center.X,Center.Z))<=Math.Max(Radius*.8f,Radius-2);
}
