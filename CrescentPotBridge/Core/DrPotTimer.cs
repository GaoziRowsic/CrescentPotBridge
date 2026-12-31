using System.Reflection;
using System.Text.RegularExpressions;

namespace CrescentPotBridge.Core;

public sealed record DrTimerSample(PotPrediction? Prediction,string Detail,bool DisplayOnly=false)
{
    public bool RejectNotice {get;init;}
    public long? DisplayEpoch {get;init;}
    public static DrTimerSample Blocked(string reason)=>new(null,reason){RejectNotice=true};
    public DrTimerSample WithStatus(string status)=>this with {Detail=Detail+"，"+status};
    public static DrTimerSample Missing(string reason)=>new(null,reason);
}

public static class DrPotTimer
{
    public const string EntryTitle="DailyRoutines-AutoNotifyOccultCrescentEvents-MagicPot";
    public const string ModuleId="m_b5d22f1b";
    const BindingFlags Instance=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static readonly Regex Duration=new(@"(?<![0-9:：\-])(?:(?<m>[0-9]{1,2})[:：](?<s>[0-5][0-9])(?![0-9:：])|(?:(?<m>[0-9]{1,2})\s*(?:分钟?|m)\s*)?(?<s>[0-9]{1,4})\s*(?:秒|s))",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(30));
    static readonly Regex Id=new(@"(?:副本|岛屿?|ZoneServer)\s*ID\s*[:：#]?\s*([0-9]+)",RegexOptions.IgnoreCase);

    // Use durations from the DR bar only. A wall-clock time in the tooltip is not a countdown.
    public static DrTimerSample Display(IslandIdentity island,long now,string? text,string? tooltip)
    {
        if(island.Id==0 || !AutomationEngine.IsIsland(island.Territory) || string.IsNullOrWhiteSpace(text)
            || text.Length>160 || tooltip?.Length>512)return DrTimerSample.Missing("信息栏未就绪");
        foreach(Match m in Id.Matches(text+" "+tooltip))
            if(!uint.TryParse(m.Groups[1].Value,out var id) || id!=island.Id)
                return DrTimerSample.Blocked("信息栏副本不符");
        if(text.Contains("将在") || text.Contains("刷新时刻") || text.Contains("上次") || text.Contains("上回"))
            return DrTimerSample.Missing("非当前倒计时");
        var matches=Duration.Matches(text);
        if(matches.Count!=1)return DrTimerSample.Missing("未识别倒计时");
        var value=matches[0];
        var seconds=int.Parse(value.Groups["s"].Value);
        if(value.Groups["m"].Success)
        {
            if(seconds>=60)return DrTimerSample.Missing("秒数无效");
            seconds+=60*int.Parse(value.Groups["m"].Value);
        }
        if(seconds is <=0 or >1800)return DrTimerSample.Missing("倒计时越界");

        var sides=Markers(text);
        foreach(var line in (tooltip??"").Split('\n'))
        {
            var next=Regex.Match(line,@"下次|下一|预计|将在|即将|下回|Next\b",RegexOptions.IgnoreCase);
            if(!next.Success && Regex.IsMatch(line,@"上次|上回|上一|上轮|已刷新|Last\b|Previous\b",RegexOptions.IgnoreCase))continue;
            if(!next.Success && !line.Contains("魔法罐") && !line.Contains("撒娇罐")
                && !Regex.IsMatch(line,@"^\s*[（(【\[]\s*[上下]\s*[）)】\]]\s*$"))continue;
            var label=next.Success?line[next.Index..]:line;
            sides|=Markers(Regex.Split(label,@"上次|上回|上一|上轮|已刷新|Last\b|Previous\b",RegexOptions.IgnoreCase)[0]);
        }
        if(sides==3)return DrTimerSample.Blocked("方向冲突");
        if(sides==0)
        {
            var clock=DateTimeOffset.FromUnixTimeSeconds(now+seconds).ToLocalTime();
            return DrTimerSample.Missing($"方向未明确 {clock:HH:mm:ss}") with {DisplayEpoch=now+seconds};
        }
        return new(new(sides==1?PotSide.North:PotSide.South,false,now+seconds,"DR"),"信息栏",true);
    }

    // 1 = north, 2 = south, 3 = ambiguous. A region name alone is never a pot direction.
    static int Markers(string text)
    {
        var north=Regex.IsMatch(text,@"北(?!岛|征|部调查队)|上(?:方|半|侧|罐|部)|↑|(?:^|\s)上(?=\s|$)|[（(【\[]\s*上\s*[）)】\]]|\b(?:Upper|North)\b",RegexOptions.IgnoreCase);
        var south=Regex.IsMatch(text,@"南(?!岛|征|部调查队)|下(?:方|半|侧|罐|部)|↓|(?:^|\s)下(?=\s|$)|[（(【\[]\s*下\s*[）)】\]]|\b(?:Lower|South)\b",RegexOptions.IgnoreCase);
        return (north?1:0)|(south?2:0);
    }

    public static object? FindModule(Assembly assembly)
    {
        var manager=assembly.GetType("DailyRoutines.Manager.ModuleManager");
        if(manager==null)return null;
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.FlattenHierarchy;
        foreach(var method in new[]{"InstanceNullable","Instance"})
        {
            try
            {
                if(manager.GetMethod(method,flags,Type.EmptyTypes)?.Invoke(null,null) is {} owner)
                    return FindInManager(owner);
            }
            catch(TargetInvocationException) when(method=="InstanceNullable"){ }
        }
        return null;
    }

    internal static object? FindInManager(object owner)
    {
        var manager=owner.GetType();
        try
        {
            if(manager.GetMethod("GetModuleByName",[typeof(string)])?.Invoke(owner,[ModuleId]) is {} direct &&
               IsTimer(direct))return direct;
        }
        catch(TargetInvocationException){ /* Some builds index only by name. */ }
        if(Property(owner,"Modules") is System.Collections.IEnumerable modules)
            foreach(var item in modules)
                if(item!=null && IsTimer(item))return item;
        return null;
    }
    static bool IsTimer(object module)=>string.Equals(Property(module,"ModuleIdentifier") as string,ModuleId,StringComparison.OrdinalIgnoreCase);
    static object? Property(object o,string name)=>o.GetType().GetProperty(name,Instance)?.GetValue(o);
    static FieldInfo? Member(Type type,string name)=>type.GetField($"<{name}>k__BackingField",Instance);
    static object? Value(object o,string name)=>Member(o.GetType(),name)?.GetValue(o);
    static bool IsRow(Type t)=>Member(t,"TerritoryID")?.FieldType==typeof(uint) &&
        Member(t,"LastSpawnedAtUnix")?.FieldType==typeof(long) && Member(t,"LastSide")?.FieldType.IsEnum==true &&
        Member(t,"IsLocal")?.FieldType==typeof(bool);

    // DR 2.3.4.2 also keeps a zone-keyed record table. Never enumerate it, block the
    // framework thread, or use a cached entry belonging to a different zone.
    static object? CachedRow(object module,FieldInfo[] fields,uint id,out string detail)
    {
        detail="无同岛缓存";
        var table=fields.SingleOrDefault(f=>f.FieldType.IsGenericType &&
            f.FieldType.GetGenericTypeDefinition()==typeof(Dictionary<,>) &&
            f.FieldType.GenericTypeArguments[0]==typeof(uint) && IsRow(f.FieldType.GenericTypeArguments[1]));
        var gate=fields.SingleOrDefault(f=>f.FieldType==typeof(System.Threading.Lock));
        if(table?.GetValue(module) is not System.Collections.IDictionary rows ||
            gate?.GetValue(module) is not System.Threading.Lock sync)return null;
        if(!sync.TryEnter()){detail="缓存繁忙";return null;}
        try{return rows[id];}
        finally{sync.Exit();}
    }

    public static DrTimerSample Read(object module,IslandIdentity island,long now,DrTimerSample display)
    {
        if(island.Id==0 || !AutomationEngine.IsIsland(island.Territory))return DrTimerSample.Missing("等待岛 ID");
        if(display.RejectNotice)return display;
        if(!IsTimer(module) || Property(module,"IsEnabled") is not true ||
            Property(module,"IsInitialized") is not true || Property(module,"IsDisposed") is true)
            return DrTimerSample.Blocked("模块未就绪");
        var fields=module.GetType().GetFields(Instance);
        var config=fields.SingleOrDefault(f=>f.FieldType.GetField("IsEnabledMagicPotTimer",Instance)?.FieldType==typeof(bool));
        if(config?.GetValue(module) is {} cfg && cfg.GetType().GetField("IsEnabledMagicPotTimer",Instance)?.GetValue(cfg) is false)
            return DrTimerSample.Blocked("未开启魔法罐计时");
        var field=fields.SingleOrDefault(f=>Member(f.FieldType,"ZoneServerID")!=null &&
            Member(f.FieldType,"TerritoryID")!=null && Member(f.FieldType,"ServerClockOffsetSeconds")!=null &&
            Member(f.FieldType,"Record")!=null);
        var scope=field?.GetValue(module);
        if(scope!=null && (Value(scope,"ZoneServerID") is not uint zone || zone!=island.Id ||
            Value(scope,"TerritoryID") is not uint territory || territory!=island.Territory))
            return DrTimerSample.Blocked("等待同岛快照");

        var row=scope==null?null:Value(scope,"Record");
        var cached=row==null;
        if(row==null)
        {
            var missing=field==null?"无快照字段":scope==null?"快照为空":"快照无记录";
            row=CachedRow(module,fields,island.Id,out var reason);
            if(row==null)return display.WithStatus(missing+"，"+reason);
        }
        if(Value(row,"TerritoryID") is not uint area || area!=island.Territory ||
            Value(row,"LastSpawnedAtUnix") is not long last || Value(row,"IsLocal") is not bool local ||
            Value(row,"LastSide")?.ToString() is not string side || side is not ("Upper" or "Lower"))
            return DrTimerSample.Blocked("记录格式或区域不符");
        if(!ReferenceEquals(scope,field?.GetValue(module)))return DrTimerSample.Blocked("快照更新中");
        long offset=scope!=null && !local && Value(scope,"ServerClockOffsetSeconds") is long skew?skew:0;
        if(offset is < -120 or >120 || last<=0 || last>now+offset || last<=now+offset-1800)
            return display.WithStatus("时钟异常或记录过期");
        var next=side=="Upper"?PotSide.South:PotSide.North;
        var expected=last+1800-offset;
        var origin=cached?"同岛缓存":local?"同岛本地快照":"同岛同步快照";
        if(display.DisplayEpoch is long barTime && Math.Abs(barTime-expected)>TimerDecision.AgreementSeconds)
            return DrTimerSample.Blocked("信息栏与"+origin+"时间冲突");
        if(display.Prediction is {} d && d.ExpectedSpawn is long end)
        {
            if(Math.Abs(end-expected)>TimerDecision.AgreementSeconds || d.Side!=next)
                return DrTimerSample.Blocked("信息栏与"+origin+"冲突");
            return new(new(next,false,expected,"DR"),"信息栏与"+origin+"一致");
        }
        return new(new(next,false,expected,"DR"),origin+"，"+display.Detail);
    }
}

// A frozen MM:SS label is not a new sample. Keep the absolute epoch stable across one-second rounding.
public sealed class DrTimerFilter
{
    private IslandIdentity? island;
    private PotPrediction? prior;
    private long at;

    private readonly Dictionary<IslandIdentity,PotPrediction> displays=new();
    public void Reset(){island=null;prior=null;}
    public DrTimerSample Observe(IslandIdentity key,long now,DrTimerSample sample)
    {
        if(sample.Prediction is not {ExpectedSpawn:long epoch} value)
        { Reset();return sample; }
        foreach(var old in displays.Where(x=>x.Value.ExpectedSpawn<now-3).Select(x=>x.Key).ToArray())displays.Remove(old);
        if(!sample.DisplayOnly){displays[key]=value;Reset();return sample;}
        if(displays.Any(x=>x.Key!=key && x.Value.Side==value.Side &&
            Math.Abs(x.Value.ExpectedSpawn!.Value-epoch)<=1))
        { Reset();return DrTimerSample.Missing("疑似上一岛残留"); }
        if(island!=key || prior?.Side!=value.Side || prior.ExpectedSpawn is not long prev ||
           Math.Abs(prev-epoch)>1 || now-at>8 || now<=at || epoch-now>=prev-at)
        {
            island=key;prior=value;at=now;
            displays[key]=value;
            return DrTimerSample.Missing("信息栏等待复读");
        }
        at=now;
        return sample with {Prediction=prior};
    }
}
