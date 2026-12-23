using System.Numerics;
using CrescentPotBridge.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    private Dictionary<uint,float> aggroRanges = [];

    public void LoadAggroSamples()
    {
        aggroRanges.Clear();
        try
        {
            using var document = ReadBocchiConfig();
            aggroRanges = AggroZone.ParseSamples(document.RootElement);
        }
        catch (Exception ex) { Log.Warning(ex,"北岛续罐无法加载怪物样本，使用默认距离。"); }
        WriteLog("AVOID",$"已加载 {aggroRanges.Count} 种怪物的距离样本。");
    }

    // Framework thread only. Copy values here, never retain game object pointers.
    public unsafe IReadOnlyList<AggroZone>? ScanAggro(float margin)
    {
        var player=Objects.LocalPlayer;
        if (player==null || !player.IsValid() || player.Address==0) return null;
        var origin=player.Position;
        var level=((BattleChara*)player.Address)->ForayInfo.Level;
        var zones=new List<AggroZone>();
        foreach (var obj in Objects)
        {
            if (obj is not IBattleNpc npc || npc.Address==0 || !npc.IsValid() || npc.IsDead ||
                !npc.IsTargetable) continue;
            var center=npc.Position;
            if (!Routes.Finite(center) || Vector3.DistanceSquared(origin,center)>120*120) continue;
            var mob=(BattleChara*)npc.Address;
            if ((npc.StatusFlags & StatusFlags.Hostile)==0 && mob->GetNamePlateColorType() is not (4 or 5 or 6 or 7 or 9 or 10 or 11)) continue;
            if (mob->FateId!=0 || !AggroZone.Relevant(level,mob->ForayInfo.Level)) continue;
            var hitbox=npc.HitboxRadius;
            if (!float.IsFinite(hitbox)) return null;
            zones.Add(new(center,aggroRanges.GetValueOrDefault(npc.NameId,10f)+Math.Max(0,hitbox)+margin,npc.BaseId==17900));
        }
        return zones;
    }

    private static bool HasSafePlans() =>
        Pi.GetIpcSubscriber<Vector3,Vector3,int,float,ulong>("Navex.Plan.Create").HasFunction &&
        Pi.GetIpcSubscriber<ulong,(int,int,int,int,int,Vector3?,List<Vector3>)>("Navex.Plan.GetInfo").HasFunction &&
        Pi.GetIpcSubscriber<ulong,bool>("Navex.Move.Execute").HasFunction &&
        Pi.GetIpcSubscriber<ulong,object>("Navex.Plan.Release").HasAction;

    public Task<List<Vector3>>? FindVnavPath(Vector3 from,Vector3 to,CancellationToken token)
    {
        if(!Pi.GetIpcSubscriber<List<Vector3>>("vnavmesh.Path.ListWaypoints").HasFunction ||
           !Pi.GetIpcSubscriber<List<Vector3>,bool,object>("vnavmesh.Path.MoveTo").HasAction)return null;
        var find=Pi.GetIpcSubscriber<Vector3,Vector3,bool,CancellationToken,Task<List<Vector3>>>("vnavmesh.Nav.PathfindCancelable");
        return find.HasFunction?find.InvokeFunc(from,to,false,token):null;
    }
    public bool FollowVnavPath(List<Vector3> path)
    {
        if(NavigationBusy)return false;
        Pi.GetIpcSubscriber<List<Vector3>,bool,object>("vnavmesh.Path.MoveTo").InvokeAction(path,false);
        return true;
    }
    public List<Vector3>? VnavWaypoints()=>Pi.GetIpcSubscriber<List<Vector3>>("vnavmesh.Path.ListWaypoints").InvokeFunc()?.ToList();
    public long PlanEpoch=>Pi.GetIpcSubscriber<long>("Navex.Nav.SessionEpoch").InvokeFunc();
    public ulong ActivePlan=>Pi.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID").InvokeFunc();
    public ulong PlanGround(Vector3 from,Vector3 to) =>
        Pi.GetIpcSubscriber<Vector3,Vector3,int,float,ulong>("Navex.Plan.Create").InvokeFunc(from,to,1,.5f);
    public GroundPlan ReadGroundPlan(ulong id)
    {
        var info=Pi.GetIpcSubscriber<ulong,(int,int,int,int,int,Vector3?,List<Vector3>)>("Navex.Plan.GetInfo").InvokeFunc(id);
        return new(info.Item1,info.Item7,info.Item2);
    }
    public bool ExecuteGroundPlan(ulong id)
    {
        var ok=Pi.GetIpcSubscriber<ulong,bool>("Navex.Move.Execute").InvokeFunc(id);
        WriteLog("AVOID",$"Navex 计划 {id}，执行受理={ok}。");
        return ok;
    }
    private void DrawAvoidanceRoute()
    {
        var view=engine.AvoidanceView;
        if(view==null)return;
        var draw=ImGui.GetBackgroundDrawList();
        void Segment(Vector3 a,Vector3 b,uint color)
        {
            if(GameGui.WorldToScreen(a,out var start) && GameGui.WorldToScreen(b,out var end))
                draw.AddLine(start,end,color,2f);
        }
        var from=view.Origin;
        foreach(var p in view.Path.Take(64))
        {
            if(Vector3.DistanceSquared(from,view.Origin)>120*120)break;
            Segment(from,p,0xCC6FEF50);from=p;
        }
        foreach(var zone in view.Zones.Where(z=>Vector3.DistanceSquared(z.Center,view.Origin)<60*60).Take(16))
        {
            var last=zone.Center+Vector3.UnitX*zone.Radius;
            for(int i=1;i<=24;i++)
            {
                float angle=i*MathF.PI/12;
                var point=zone.Center+new Vector3(MathF.Cos(angle),0,MathF.Sin(angle))*zone.Radius;
                Segment(last,point,0xAA4360FF);last=point;
            }
        }
    }
    public void ReleaseGroundPlan(ulong id)=>Pi.GetIpcSubscriber<ulong,object>("Navex.Plan.Release").InvokeAction(id);
    public Vector3? ProjectGround(Vector3 sample)
    {
        try { return navex.Nearest(sample); }
        catch(Exception ex) { WriteLog("AVOID","Navex 地面投影异常："+ex.GetType().Name); return null; }
    }
    public Vector3? ProjectBackupGround(Vector3 sample)
    {
        if(!Routes.Finite(sample))return null;
        try
        {
            if(!NavigationReady(Navigator.Vnavmesh))return null;
            var query=Pi.GetIpcSubscriber<Vector3,float,float,Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
            return query.HasFunction ? query.InvokeFunc(sample,3f,4f) : null;
        }
        catch(Exception ex) { WriteLog("AVOID","vnavmesh 备用地面投影异常："+ex.GetType().Name); return null; }
    }
}
