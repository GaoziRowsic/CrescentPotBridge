using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    private bool DualNav=>options.UsesNavex && options.NavigationFallback;
    private bool PlannedTreasure=>Avoiding || DualNav;
    private Task<List<Vector3>>? backupTask;
    private CancellationTokenSource? backupCancel;
    private Vector3[]? approvedRoute;
    private bool BackupActive=>backupTask!=null || approvedRoute!=null;

    // vnavmesh exposes the remaining waypoints but no plan ID. Never cancel a
    // different route, even when another client takes over during a search.
    private bool Ours(List<Vector3>? remaining)=>remaining is {Count:>0} &&
        approvedRoute is {} route && remaining.Count<=route.Length &&
        route.AsSpan(route.Length-remaining.Count).SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(remaining));

    private void StopBackup()
    {
        if(!BackupActive && backupCancel==null)return;
        AvoidanceView=null;
        try
        {
            backupCancel?.Cancel();
            if(approvedRoute!=null && host.VnavBusy && Ours(host.VnavWaypoints()))
                host.StopNavigation(Navigator.Vnavmesh);
        }
        catch(Exception ex){host.Notify("无法确认备用导航状态，"+ex.GetType().Name,true);}
        finally
        {
            backupCancel?.Dispose();backupCancel=null;backupTask=null;approvedRoute=null;
        }
    }

    private bool TryBackup(double now,string reason)
    {
        ReleaseLeg();
        if(DualNav)
        {
            try
            {
                if(!host.NavigationBusy && host.NavigationReady(Navigator.Vnavmesh))
                {
                    backupCancel=new();
                    backupTask=host.FindVnavPath(game.Position,legEnd,backupCancel.Token);
                    if(backupTask!=null)
                    {
                        // Observe late errors without dispatching movement from a worker.
                        _=backupTask.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
                        planStarted=now;progressPosition=game.Position;
                        host.Notify($"{reason}，改用 vnavmesh 核验至 {legEnd} 的地面路线。");
                        return true;
                    }
                }
            }
            catch(Exception ex){reason+="，备用规划接口异常 "+ex.GetType().Name;}
            StopBackup();
        }
        AvoidNotice(now,reason+"，暂缓该路线，保留候选。");
        return detours.Count>0;
    }

    private bool TickBackup(double now,Vector3 target,bool opening)
    {
        try
        {
            if(AdvanceBackup(now,target,opening))return true;
        }
        catch(Exception ex){AvoidNotice(now,"备用导航不可用，"+ex.GetType().Name);}
        StopBackup();
        AvoidNotice(now,"备用路线未通过校验或已中断，保留候选。");
        return detours.Count>0;
    }

    private bool AdvanceBackup(double now,Vector3 target,bool opening)
    {
        List<Vector3>? path;
        if(backupTask is {} task)
        {
            if(now-planStarted>6 || host.NavigationBusy || Vector3.Distance(game.Position,progressPosition)>2)return false;
            if(!task.IsCompleted)return true;
            if(!task.IsCompletedSuccessfully)return false;
            path=task.Result?.ToList();
        }
        else
        {
            path=host.VnavWaypoints();
            if(!Ours(path) || !host.VnavBusy || host.ActivePlan!=0)return false;
            if(Vector3.Distance(game.Position,progressPosition)>1)
            {progressPosition=game.Position;progressAt=now;}
            if(now-progressAt>(escaping ? 5 : 12))return false;
        }
        if(path is not {Count:>0} || path.Any(p=>!Routes.Finite(p) || opening && Vector3.Distance(p,openingOrigin)>13) ||
           Vector3.Distance(path[^1],legEnd)>3)return false;
        if(RouteObstacle(game.Position,path,legEnd) is {} danger)
        {
            if(escaping)
            {
                escapeDangerRejects++;
                if(escapeDangerRejects<2 && legs<4 && !bypassLeg)
                {detours.Clear();QueueDetours(danger,target);}
                else detours.Clear();
            }
            else if(!opening && legs<8 && !bypassLeg)
            {
                detours.Clear();QueueDetours(danger,target);
            }
            AvoidNotice(now,$"vnavmesh 备用路线进入危险范围（约{danger.Radius:F1}米），已取消该段，尝试绕行或换向。");
            return false;
        }
        if(backupTask!=null)
        {
            if(!SafeReadTravelState().IsIdle)return true;
            backupTask=null;backupCancel?.Dispose();backupCancel=null;
            approvedRoute=path.ToArray();
            if(!host.FollowVnavPath(path)){approvedRoute=null;return false;}
            progressPosition=game.Position;progressAt=now;detours.Clear();
            TreasureDetail=Avoiding?$"{(reroll?"北岛续罐避怪":"北岛首箱避怪")} · vnavmesh 备用路线已核验（{path.Count}段，附近{zones!.Count}个风险区域），前往 {legEnd}。":$"vnavmesh 备用路线已核验，前往 {legEnd}。";
        }
        if(Avoiding)AvoidanceView=new(game.Position,path,zones!);
        return true;
    }
}
