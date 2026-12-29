using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed record AvoidancePreview(Vector3 Origin,IReadOnlyList<Vector3> Path,IReadOnlyList<AggroZone> Zones);

public sealed partial class AutomationEngine
{
    public AvoidancePreview? AvoidanceView {get; private set;}
    private bool Avoiding => options.NeedsSafePlans && currentIsland==EntryIsland.North;
    private bool ScanningAggro => Avoiding || options.UsesNavex && currentIsland==EntryIsland.North && N.Escape && (escaping || game.InCombat);
    private IReadOnlyList<AggroZone>? zones;
    private double scanAt, inspectAt, planAt, planStarted, progressAt, avoidNoticeAt;
    private ulong planId;
    private long planEpoch;
    private bool executing, bypassLeg;
    private Vector3 legEnd, progressPosition;
    private int legs;
    private readonly Queue<Vector3> detours = new();
    private readonly Dictionary<Vector3,double> deferred = new();

    private bool Scan(double now)
    {
        if (now>=scanAt)
        {
            scanAt=now+.25;
            rawZones=ScanningAggro?host.ScanAggro(options.AggroMargin):[];
            zones=hidden && rawZones!=null ? rawZones.Select(z=>z.HideUnsafe?z:z with {Radius=Math.Max(4,z.Radius-options.AggroMargin-10)}).ToArray() : rawZones;
        }
        return zones!=null;
    }

    private bool ClearAt(Vector3 p,double now) => Scan(now) && !zones!.Any(z=>z.Contains(p));
    private int Risk(Vector3 point) => zones==null ? 0 : zones.Any(z=>z.Contains(point)) ? 2 :
        zones.Any(z=>z.Intersects(game.Position,point,true)) ? 1 : 0;

    private AggroZone? RouteObstacle(Vector3 from, IReadOnlyList<Vector3> path, Vector3 end)
    {
        if (zones is not { Count: > 0 } || path.Count == 0) return null;
        if (escaping)
        {
            if (path[^1] == end) return AggroZone.EscapeBlocker(from, path, zones);
            var combined = new Vector3[path.Count + 1];
            for (var i = 0; i < path.Count; i++) combined[i] = path[i];
            combined[path.Count] = end;
            return AggroZone.EscapeBlocker(from, combined, zones);
        }
        return AggroZone.Blocker(from, path, zones) ?? AggroZone.Blocker(path[^1], [end], zones);
    }

    private void AvoidNotice(double now,string message)
    {
        var prefix = Avoiding ? (reroll ? "北岛续罐避怪 · " : "北岛首箱避怪 · ") : "自主寻宝 · ";
        TreasureDetail = prefix + message;
        if(now<avoidNoticeAt)return;
        avoidNoticeAt=now+5;
        host.Notify(TreasureDetail);
    }

    private void ReleaseLeg()
    {
        AvoidanceView=null;
        if(planId==0)return;
        var owned=planId;
        planId=0;executing=false;
        try { if(host.PlanEpoch==planEpoch)host.ReleaseGroundPlan(owned); }
        catch(Exception ex){host.Notify($"无法确认释放 Navex 避怪计划 {owned}，请检查导航状态。{ex.Message}",true);}
    }

    private void ResetSafeRoute()
    {
        ReleaseLeg();
        StopBackup();
        detours.Clear(); legs=0;inspectAt=0;
    }

    private Vector3? ProjectSafeGround(Vector3 sample)
    {
        if (!Routes.Finite(sample)) return null;
        if (host.NavigationReady(Navigator.Navex))
        {
            try
            {
                if (host.ProjectGround(sample) is {} p && Routes.Finite(p)) return p;
            }
            catch { }
        }
        if (DualNav && host.NavigationReady(Navigator.Vnavmesh))
        {
            try
            {
                if (host.ProjectBackupGround(sample) is {} bp && Routes.Finite(bp)) return bp;
            }
            catch { }
        }
        return null;
    }

    private Vector3? SafeEndpoint(Vector3 target)
    {
        if(!zones!.Any(z=>z.Contains(target)))return target;
        // Keep the original candidate for hint filtering and probe accounting.
        Vector3? best=null;float distance=float.MaxValue;
        for(int i=0;i<8;i++)
        {
            float angle=i*MathF.PI/4;
            var sample=target+2.4f*new Vector3(MathF.Cos(angle),0,MathF.Sin(angle));
            if(ProjectSafeGround(sample) is not {} p ||
                Vector3.Distance(target,p)>2.5f || zones!.Any(z=>z.Contains(p)))continue;
            var d=Vector3.DistanceSquared(game.Position,p);
            if(d<distance){best=p;distance=d;}
        }
        return best;
    }

    private void QueueDetours(AggroZone obstacle,Vector3 target)
    {
        var delta=target-game.Position;delta.Y=0;
        if(delta.LengthSquared()<1)return;
        var forward=Vector3.Normalize(delta);
        var side=new Vector3(-forward.Z,0,forward.X);
        if(Vector3.Dot(side,game.Position-obstacle.Center)<0)side=-side;
        var width=obstacle.Radius+5;
        // Try either side, then wider approaches. Every leg gets a fresh Navex plan.
        foreach(var offset in new[]{0f, .65f})
        foreach(var sign in new[]{1,-1})
            detours.Enqueue(obstacle.Center+width*(side*sign*(1+offset/2)-forward*offset));
    }

    // One asynchronous ground plan at a time. Never use Move.To as a fallback.
    // false means this approach is temporarily blocked, not that the point is wrong.
    private bool GuardedMove(double now,Vector3 target,bool opening=false,bool precise=false)
    {
        if(!SafeReadTravelState().IsIdle)return true;
        if(now<inspectAt)return true;
        inspectAt=now+.25;
        if(!Scan(now))
        {
            ResetSafeRoute();AvoidNotice(now,"怪物列表暂不可用，等待重新检查。");return true;
        }
        if(BackupActive)return TickBackup(now,target,opening);
        return AdvanceNavex(now,target,opening,precise);
    }

    private bool AdvanceNavex(double now,Vector3 target,bool opening,bool precise)
    {
        if(planId!=0)
        {
            if(host.PlanEpoch!=planEpoch || executing && host.ActivePlan!=planId)
            {
                if(DualNav && executing && host.PlanEpoch==planEpoch && host.ActivePlan==0)
                {
                    int state;
                    try{state=host.ReadGroundPlan(planId).State;}
                    catch{state=0;}
                    if(state is 8 or 9)return TryBackup(now,"Navex 行进失败");
                }
                ReleaseLeg();detours.Clear();planAt=now+options.ReplanSeconds;
                return true;
            }
            if(executing)
            {
                if(Vector3.Distance(game.Position,progressPosition)>1)
                {progressPosition=game.Position;progressAt=now;}
                if(now-progressAt>(escaping ? 5 : 12))return TryBackup(now,"Navex 移动停滞");
                if(Vector3.Distance(game.Position,legEnd)<1)
                {ReleaseLeg();detours.Clear();return true;}
            }
            GroundPlan info;
            try{info=host.ReadGroundPlan(planId);}
            catch(Exception ex) when (DualNav)
            {return TryBackup(now,"Navex 路线读取失败 "+ex.GetType().Name);}
            if(!executing && info.State==1 && now-planStarted<6)return true;
            var path=info.Path;
            if(info.State!=(executing?3:2) || DualNav && info.PathStatus is not (1 or 2) || path==null || path.Count==0 ||
                path.Any(p=>!Routes.Finite(p) || opening && Vector3.Distance(p,openingOrigin)>13) ||
                Vector3.Distance(path[^1],legEnd)>3)
            {
                if(info.State is 4 or 6 or 7){ReleaseLeg();return false;}
                return TryBackup(now,"Navex 没有完整地面路线");
            }
            var obstacle=RouteObstacle(game.Position,path,legEnd);
            if(obstacle is {} danger)
            {
                bool wasExecuting=executing;
                ReleaseLeg();
                if(escaping)
                {
                    escapeDangerRejects++;
                    if(wasExecuting)planAt=now+Math.Min(options.ReplanSeconds,0.75);
                    if(escapeDangerRejects<2 && legs<4 && (!bypassLeg || wasExecuting))
                    {detours.Clear();QueueDetours(danger,target);}
                    else detours.Clear();
                    AvoidNotice(now,$"脱战路线进入危险范围（约{danger.Radius:F1}米），已取消该段，尝试绕行或换向。");
                    return detours.Count>0;
                }
                if(wasExecuting)planAt=now+options.ReplanSeconds;
                if(!opening && legs<8 && (!bypassLeg || wasExecuting))
                {detours.Clear();QueueDetours(danger,target);}
                AvoidNotice(now,$"路线进入危险范围（约{danger.Radius:F1}米），已取消该段，尝试绕行或换点。");
                return detours.Count>0;
            }
            if(!executing)
            {
                if(!SafeReadTravelState().IsIdle)return true;
                if(host.VnavBusy || host.ActivePlan!=0 || host.PlanEpoch!=planEpoch)
                {ReleaseLeg();return true;}
                bool accepted;
                try{accepted=host.ExecuteGroundPlan(planId);}
                catch(Exception ex) when (DualNav)
                {return TryBackup(now,"Navex 执行异常 "+ex.GetType().Name);}
                if(!accepted)return TryBackup(now,"Navex 未接受路线");
                executing=true;progressAt=now;progressPosition=game.Position;
                TreasureDetail=Avoiding?$"{(reroll?"北岛续罐避怪":"北岛首箱避怪")} · 已核对{path.Count}段路线，附近{zones!.Count}个风险区域，前往{legEnd}。":$"Navex 已确认地面路线，前往{legEnd}。";
                detours.Clear();
            }
            if(Avoiding)AvoidanceView=new(game.Position,path,zones!);
            return true;
        }
        if(now<planAt || host.NavigationBusy || !DualNav && !host.NavigationReady(Navigator.Navex))return true;
        if(!opening && !escaping && !hidden && leg!=NorthLeg.Local && !game.InCombat && !PrepareMovementMount(now,Vector3.Distance(game.Position,target)))return true;
        planAt=now+options.ReplanSeconds;
        if(legs>=8)return false;
        Vector3? goal=null;
        bypassLeg=detours.Count>0;
        if(bypassLeg)
        {
            while(detours.TryDequeue(out var sample))
            {
                if(ProjectSafeGround(sample) is not {} p || Vector3.Distance(sample,p)>6 ||
                    Vector3.Distance(game.Position,p)<3 || zones!.Any(z=>z.Contains(p)))continue;
                goal=p;break;
            }
        }
        else goal=precise ? target : SafeEndpoint(target);
        if(goal is not {} point || opening && Vector3.Distance(point,openingOrigin)>13)
        {AvoidNotice(now,"目标周围没有安全落脚点，等待怪物移开或尝试其他候选。");return false;}
        legEnd=point;planEpoch=host.PlanEpoch;planStarted=now;legs++;
        if(!host.NavigationReady(Navigator.Navex))return TryBackup(now,"Navex 网格未就绪");
        try{planId=host.PlanGround(game.Position,point);}
        catch(Exception ex) when (DualNav)
        {return TryBackup(now,"Navex 规划失败 "+ex.GetType().Name);}
        return planId!=0 || TryBackup(now,"Navex 未创建路线");
    }
}
