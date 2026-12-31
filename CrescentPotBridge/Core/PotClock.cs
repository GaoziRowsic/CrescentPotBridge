using System.Text.Json;

namespace CrescentPotBridge.Core;

public readonly record struct PotStart(uint FateId,long Epoch);
public readonly record struct IslandSpawn(IslandIdentity Island,PotStart Start);
public readonly record struct CrowdRow(uint Territory,int Zone,string? Instance,string? Type,uint EventId,long Spawn,int Sources);
public sealed record CrowdSample(PotStart? Start,string Detail)
{
    public static readonly CrowdSample Missing = new(null,"未取得众包记录");
    public static CrowdSample Filter(IEnumerable<CrowdRow> rows,IslandIdentity island,uint instance,long now)
    {
        var valid=rows.Where(r=>r.Zone>0 && r.Zone==island.Id && r.Territory==island.Territory &&
            r.Type=="FATE" && r.Sources>=0 &&
            (instance==0 && string.IsNullOrEmpty(r.Instance) || r.Instance==instance.ToString(System.Globalization.CultureInfo.InvariantCulture)) &&
            PotClock.Valid(island,new(r.EventId,r.Spawn),now)).OrderByDescending(r=>r.Spawn).ToArray();
        if(valid.Length==0)return new(null,"本岛暂无有效的众包罐子时间");
        var latest=valid[0];
        if(valid.Any(r=>r.EventId!=latest.EventId && latest.Spawn-r.Spawn<60))
            return new(null,"众包两侧刷新时间冲突，跳过");
        return new(new(latest.EventId,latest.Spawn),$"岛 {island.Id}，FATE {latest.EventId}，刷新 {latest.Spawn}，来源数 {latest.Sources}");
    }
}

// Only a game-reported Running FATE may populate this store. A prediction, a
// completed chest or a remote observation must never become a local observation.
public sealed class PotClock
{
    private const int Period=1800;
    private readonly Dictionary<IslandIdentity,PotStart> starts=[];
    private readonly string? file;
    private readonly Action<string>? report;
    public PotClock(string? file=null,long now=0,Action<string>? report=null)
    {
        this.file=file;this.report=report;
        if(file==null || !File.Exists(file))return;
        try
        {
            if(new FileInfo(file).Length>65536)throw new InvalidDataException();
            foreach(var row in JsonSerializer.Deserialize<IslandSpawn[]>(File.ReadAllText(file))??[])
                Remember(row.Island,row.Start,now,false);
        }
        catch(Exception e){report?.Invoke("忽略无效的本地计时文件，"+e.GetType().Name);}
    }
    public static bool Valid(IslandIdentity island,PotStart start,long now) =>
        island.Id>0 && AutomationEngine.IsIsland(island.Territory) &&
        (island.Territory==AutomationEngine.Island ? PotZones.South : PotZones.North).IsPot(start.FateId) &&
        start.Epoch>0 && start.Epoch<=now && now-start.Epoch<Period;
    public bool Observe(IslandIdentity island,PotStart start,long now)=>Remember(island,start,now,true);
    private bool Remember(IslandIdentity island,PotStart start,long now,bool save)
    {
        if(!Valid(island,start,now) || starts.TryGetValue(island,out var old) && old.Epoch>=start.Epoch && old.Epoch<=now)
            return false;
        foreach(var key in starts.Where(x=>!Valid(x.Key,x.Value,now)).Select(x=>x.Key).ToArray())starts.Remove(key);
        starts[island]=start;
        if(starts.Count>128)starts.Remove(starts.MinBy(x=>x.Value.Epoch).Key);
        if(save && file!=null)
        {
            try
            {
                var temp=file+".tmp";
                File.WriteAllText(temp,JsonSerializer.Serialize(starts.Select(x=>new IslandSpawn(x.Key,x.Value))));
                File.Move(temp,file,true);
            }
            catch(Exception e){report?.Invoke("写入计时文件失败，保留内存记录，"+e.GetType().Name);}
        }
        return true;
    }
    public PotPrediction? Local(IslandIdentity island,long now) =>
        starts.TryGetValue(island,out var start)?Predict(island,start,now,"助手实测缓存"):null;
    public static PotPrediction? Predict(IslandIdentity island,PotStart start,long now,string source)
    {
        if(!Valid(island,start,now))return null;
        var zone=island.Territory==AutomationEngine.Island?PotZones.South:PotZones.North;
        return new(start.FateId==zone.NorthFate?PotSide.South:PotSide.North,false,
            start.Epoch+Period,$"{source}（岛 {island.Id}，上次 FATE {start.FateId}）");
    }
}

public sealed partial class AutomationEngine
{
    private readonly PotClock clock=potClock??new();
    private PotStart? pendingStart;
    private uint pendingId;
    private IslandIdentity? crowdIsland;
    private CrowdSample crowd=CrowdSample.Missing;
    private double crowdNext;
    private PotStart? unconfirmedCrowd;
    private readonly DrTimerFilter drFilter=new();
    private DrTimerSample drTimer=DrTimerSample.Missing("等待岛 ID");
    private string? lastTimerReport;
    private (uint Id,PotSide Side,long Epoch,bool LinkOnly,string Key)? plannedExit;
    private bool StillValidExit(TimerDecision decision,string? key,long unix)
    {
        if(plannedExit is not {} plan || plan.Id!=game.ZoneServerId || decision.Conflict ||
            decision.Prediction is not {ExpectedSpawn:long eta} p || p.Side!=plan.Side || key==null ||
            eta-unix<=options.LongWaitSeconds || Math.Abs(eta-plan.Epoch)>TimerDecision.AgreementSeconds)return false;
        return !plan.LinkOnly || !decision.SoleLinker || plan.Key==key;
    }
    private (uint Area,uint Id,PotPrediction Value,string Key,string? Linker)? due;
    public string CrowdDetail=>crowd.Detail;
    public string ClockDetail {get;private set;}="等待本岛实测记录。";
    public string LocalTimer {get;private set;}="等待实测";
    public string CrowdTimer {get;private set;}="等待众包";
    public string LinkerTimer {get;private set;}="等待同步";
    public string DrTimer {get;private set;}="等待岛 ID";
    public string TimerSummary {get;private set;}="等待计时";
    public string TimerReason {get;private set;}="";
    private void ResetTimingVisit(bool preserveObservation=false)
    {
        if(!preserveObservation){pendingStart=null;pendingId=0;}
        unconfirmedCrowd=null;crowdIsland=null;crowdNext=0;crowd=CrowdSample.Missing;
        drFilter.Reset();drTimer=DrTimerSample.Missing("等待岛 ID");
        plannedExit=null;due=null;timerSample=lastTimerReport=null;
        LocalTimer=CrowdTimer=DrTimer=LinkerTimer=TimerSummary="等待计时";TimerReason="";
        ClockDetail="等待本岛实测记录。";PredictionDetail="尚未确认本岛下一罐。";
    }
    private void ObservePot(double now,long unix)
    {
        if(game.Territory!=TargetIsland || game.Zoning || !game.Ready ||
            State is Phase.Leaving or Phase.ReturningFromIsland)return;
        var id=game.ZoneServerId;
        if(pendingId!=0 && id!=0 && pendingId!=id)pendingStart=null;
        if(game.NativeStart is {} start && game.ActiveFates.Contains(start.FateId) && Zone.IsPot(start.FateId) &&
            start.Epoch>0 && start.Epoch<=unix && unix-start.Epoch<1200 && (pendingStart==null || pendingStart.Value.Epoch<start.Epoch))
        {
            pendingStart=start;pendingId=id;
        }
        // DR settles after arrival. Keep an early observation only for this visit.
        if(islandVisits.Current is not {} island || island.Id!=id || island.Territory!=game.Territory)
        {
            ClockDetail="等待 DR 确认本岛 ID。";drFilter.Reset();drTimer=DrTimerSample.Missing("等待岛 ID");unconfirmedCrowd=null;crowdIsland=null;crowd=CrowdSample.Missing;
            return;
        }
        if(pendingStart is {} observed)
        {
            pendingStart=null;
            if(clock.Observe(island,observed,unix))
                host.Notify($"助手实测已保存，区域 {island.Territory}，岛 {island.Id}，FATE {observed.FateId}，开始 {observed.Epoch}。");
        }
        if(crowdIsland!=island || now>=crowdNext)
        {
            if(crowdIsland!=island)unconfirmedCrowd=null;
            crowdIsland=island;
            CrowdSample sample;
            try{sample=host.ReadCrowd(island,unix);}
            catch(Exception e){sample=new(null,"众包读取失败，"+e.GetType().Name);}
            // A second tick looking at a cached row is not an independent read.
            var pending=sample.Start!=null && sample.Start!=unconfirmedCrowd;
            try{drTimer=drFilter.Observe(island,unix,host.ReadDrTimer(island,unix));}
            catch(Exception e){drFilter.Reset();drTimer=DrTimerSample.Missing("DR 不可读 "+e.GetType().Name);}
            unconfirmedCrowd=sample.Start;
            crowd=pending?new(null,"等待复读确认，"+sample.Detail):sample;
            crowdNext=now+2;
        }
        var local=clock.Local(island,unix);
        ClockDetail=local==null?"本岛暂无有效实测记录。":
            $"{local.Source}，预计{Routes.SideName(local.Side)} {DateTimeOffset.FromUnixTimeSeconds(local.ExpectedSpawn!.Value).ToLocalTime():HH:mm:ss} 刷新。";
    }


    private static string TimeLabel(PotPrediction? p,string fallback)=>p?.ExpectedSpawn is long time
        ? $"{Routes.SideName(p.Side)} {DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime():HH:mm:ss}" : fallback;

    // Evaluate all available sources on the same tick. No source can hold up its peers.
    private TimerDecision ReadTimers(long unix,out string? key)
    {
        var completed=completedFate==0?0:completedAtUnix;
        PotPrediction? local=null,remote=null,dr=null;
        if(islandVisits.Current is {} island && island.Territory==game.Territory && island.Id==game.ZoneServerId)
        {
            local=clock.Local(island,unix);
            if(crowdIsland==island)
            {
                if(crowd.Start is {} start)remote=PotClock.Predict(island,start,unix,"Bocchi 众包");
                dr=drTimer.Prediction;
            }
        }
        LinkerSnapshot linker;
        try{linker=host.ReadLinker();}
        catch(Exception e){linker=new(false,"",[],"不可读 "+e.GetType().Name);}
        // Alive without a game FATE is never a signal to start combat.
        var history=linker with {Timers=linker.Timers.Select(t=>t with {Alive=false}).ToArray()};
        var link=PotPredictor.Select(history,unix,currentIsland);
        var result=TimerDecision.Select(unix,completed,local,remote,link,dr);
        var p=result.Prediction;
        string Show(PotPrediction? item,string reason)=>TimerDecision.Valid(item,unix,completed)
            ? TimeLabel(item,"") : item==null?reason:"过期或无效";
        LocalTimer=Show(local,CurrentIslandId==0?"等待岛 ID":"暂无实测");
        CrowdTimer=Show(remote,crowd.Detail);
        LinkerTimer=Show(link,linker.Available?"暂无刷新记录":"未连接");
        DrTimer=Show(dr,drTimer.Detail);
        // A two-second poll may cross the exact deadline for a configured lead of zero.
        // Only an already-confirmed prediction can bridge that single tick; never use it to leave.
        if(State==Phase.Choosing && options.PrepositionSeconds==0 && p==null && !result.Conflict &&
           due is {} last && last.Area==game.Territory && last.Id==game.ZoneServerId && timerSample==last.Key &&
           last.Value.ExpectedSpawn is long eta && eta>completed && unix>=eta && unix-eta<=2 &&
           (last.Linker==null || linker.Available && linker.InstanceKey==last.Linker))
        {
            key=last.Key;
            return new(last.Value,false,"已到预计刷新时刻");
        }
        TimerSummary=p==null?result.Reason:$"{TimeLabel(p,"")} · {p.Source}";
        TimerReason=result.Reason;
        // A corroborating source can appear while the exit is pending. Keep the key
        // independent of display labels. Only a sole Linker reading needs its fingerprint.
        key=p==null?null:$"{game.Territory}/{game.ZoneServerId}/{p.Side}/{p.ExpectedSpawn}/"+
            (result.SoleLinker?"link/"+linker.InstanceKey:"");
        due=p!=null && key!=null && key==timerSample
            ? (game.Territory,game.ZoneServerId,p,key,result.SoleLinker?linker.InstanceKey:null)
            : null;
        var drReport=DrTimer==drTimer.Detail?DrTimer:$"{DrTimer}（{drTimer.Detail}）";
        var report=$"岛 {game.Territory}/{game.ZoneServerId}，实测 {LocalTimer}，Bocchi {CrowdTimer}，Linker {LinkerTimer}，DR {drReport}，采用 {TimerSummary}，{result.Reason}";
        if(report!=lastTimerReport){host.LogTimer(report);lastTimerReport=report;}
        return result;
    }
}
