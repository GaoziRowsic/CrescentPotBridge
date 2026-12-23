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
    private bool awaitFirstRead;
    private bool AwaitingCrowd(double now)
    {
        if(!awaitFirstRead || now>=crowdNext || crowdIsland?.Id!=game.ZoneServerId)return false;
        PredictionDetail="等待复核本岛 Bocchi 众包数据。";
        return true;
    }
    public string CrowdDetail=>crowd.Detail;
    public string ClockDetail {get;private set;}="等待本岛实测记录。";
    private void ResetTimingVisit()
    {
        pendingStart=null;pendingId=0;
        awaitFirstRead=false;unconfirmedCrowd=null;crowdIsland=null;crowdNext=0;crowd=CrowdSample.Missing;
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
            ClockDetail="等待 DR 确认本岛 ID。";awaitFirstRead=false;unconfirmedCrowd=null;crowdIsland=null;crowd=CrowdSample.Missing;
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
            awaitFirstRead=pending && unconfirmedCrowd==null;
            unconfirmedCrowd=sample.Start;
            crowd=pending?new(null,"等待复读确认，"+sample.Detail):sample;
            crowdNext=now+(pending?2:5);
        }
        var local=clock.Local(island,unix);
        ClockDetail=local==null?"本岛暂无有效实测记录。":
            $"{local.Source}，预计{Routes.SideName(local.Side)} {DateTimeOffset.FromUnixTimeSeconds(local.ExpectedSpawn!.Value).ToLocalTime():HH:mm:ss} 刷新。";
    }

    // Treat all forecasts as preparation only. Combat still requires a native running FATE.
    private PotPrediction? PreferredPrediction(long unix,out string? key)
    {
        key=null;
        if(islandVisits.Current is not {} island || island.Territory!=game.Territory || island.Id!=game.ZoneServerId)
            return null;
        var local=clock.Local(island,unix);
        var remote=crowdIsland==island && crowd.Start is {} start?PotClock.Predict(island,start,unix,"Bocchi 众包"):null;
        var result=local??remote;
        if(result==null || completedFate!=0 && result.ExpectedSpawn<=completedAtUnix)return null;
        key=$"{(local!=null?"local":"crowd")}/{island.Territory}/{island.Id}/{result.Side}/{result.ExpectedSpawn}";
        return result;
    }
}
