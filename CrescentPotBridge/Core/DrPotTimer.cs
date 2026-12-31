using System.Reflection;
using System.Text.RegularExpressions;

namespace CrescentPotBridge.Core;

public sealed record DrTimerSample(PotPrediction? Prediction,string Detail,bool DisplayOnly=false)
{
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

    // Parse only DR's own live countdown. Never use the tooltip's wall-clock times as durations.
    public static DrTimerSample Display(IslandIdentity island,long now,string? text,string? tooltip)
    {
        if(island.Id==0 || !AutomationEngine.IsIsland(island.Territory) || string.IsNullOrWhiteSpace(text)
            || text.Length>160 || tooltip?.Length>512)return DrTimerSample.Missing("信息栏未就绪");
        var label=text+" "+tooltip;
        foreach(Match m in Id.Matches(label))
            if(!uint.TryParse(m.Groups[1].Value,out var id) || id!=island.Id)
                return DrTimerSample.Missing("信息栏副本不符");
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
        var side=ParseSide(text);
        if(text.Contains("上次") || text.Contains("上回") || side==null && text.Contains('北') && text.Contains('南'))
            return DrTimerSample.Missing("方向冲突");
        if(side==null && tooltip!=null)
        {
            var lines=tooltip.Split('\n').Where(l=>l.Contains("下次")||l.Contains("下一")||l.Contains("预计")).ToArray();
            if(lines.Length==1)side=ParseSide(lines[0]);
        }
        return side==null?DrTimerSample.Missing("方向未明确"):
            new(new(side.Value,false,now+seconds,"DR"),"信息栏",true);
    }

    static PotSide? ParseSide(string text)
    {
        var north=Regex.IsMatch(text,@"北(?!岛|征)|上(?:方|半|侧|罐|部)|↑|(?:^|\s)上(?=\s|$)|\b(?:Upper|North)\b",RegexOptions.IgnoreCase);
        var south=Regex.IsMatch(text,@"南(?!岛|征)|下(?:方|半|侧|罐|部)|↓|(?:^|\s)下(?=\s|$)|\b(?:Lower|South)\b",RegexOptions.IgnoreCase);
        return north==south?null:north?PotSide.North:PotSide.South;
    }

    public static object? FindModule(Assembly assembly)
    {
        var manager=assembly.GetType("DailyRoutines.Manager.ModuleManager");
        var get=manager?.GetMethod("InstanceNullable",BindingFlags.Static|BindingFlags.Public|BindingFlags.FlattenHierarchy,Type.EmptyTypes);
        if(get?.Invoke(null,null) is not {} owner)return null;
        object? module=null;
        try{module=manager!.GetMethod("GetModuleByName",[typeof(string)])?.Invoke(owner,[ModuleId]);}
        catch(TargetInvocationException){ /* Some versions index by the legacy name only. */ }
        if(module==null && manager!.GetProperty("Modules")?.GetValue(owner) is System.Collections.IEnumerable modules)
            module=modules.Cast<object>().FirstOrDefault(m=>Property(m,"ModuleIdentifier") as string==ModuleId);
        return module;
    }
    static object? Property(object o,string name)=>o.GetType().GetProperty(name,Instance)?.GetValue(o);
    static FieldInfo? Member(Type type,string name)=>type.GetField($"<{name}>k__BackingField",Instance);
    static object? Value(object o,string name)=>Member(o.GetType(),name)?.GetValue(o);

    // Only read the immutable scoped snapshot, never enumerate the mutable DR cache or invoke its predictor.
    public static DrTimerSample Read(object module,IslandIdentity island,long now,DrTimerSample display)
    {
        if(Property(module,"ModuleIdentifier") as string!=ModuleId || Property(module,"IsEnabled") is not true ||
            Property(module,"IsInitialized") is not true || Property(module,"IsDisposed") is true)
            return DrTimerSample.Missing("模块未就绪");
        var fields=module.GetType().GetFields(Instance);
        var config=fields.SingleOrDefault(f=>f.FieldType.GetField("IsEnabledMagicPotTimer",Instance)?.FieldType==typeof(bool));
        if(config?.GetValue(module) is {} cfg && cfg.GetType().GetField("IsEnabledMagicPotTimer",Instance)?.GetValue(cfg) is false)
            return DrTimerSample.Missing("未开启魔法罐计时");
        var field=fields.SingleOrDefault(f=>Member(f.FieldType,"ZoneServerID")!=null &&
            Member(f.FieldType,"TerritoryID")!=null && Member(f.FieldType,"ServerClockOffsetSeconds")!=null &&
            Member(f.FieldType,"Record")!=null);
        if(field?.GetValue(module) is not {} scope)return display;
        if(island.Id==0 || !AutomationEngine.IsIsland(island.Territory) ||
            Value(scope,"ZoneServerID") is not uint zone || zone!=island.Id ||
            Value(scope,"TerritoryID") is not uint territory || territory!=island.Territory)
            return DrTimerSample.Missing("等待同岛快照");
        if(Value(scope,"Record") is not {} row)return display;
        if(Value(row,"TerritoryID") is not uint area || area!=territory ||
            Value(row,"LastSpawnedAtUnix") is not long last || Value(row,"IsLocal") is not bool local ||
            Value(row,"LastSide")?.ToString() is not string side || side is not ("Upper" or "Lower"))
            return DrTimerSample.Missing("记录格式或区域不符");
        if(!ReferenceEquals(scope,field.GetValue(module)))return DrTimerSample.Missing("快照更新中");
        long offset=Value(scope,"ServerClockOffsetSeconds") is long skew && !local?skew:0;
        if(offset is < -120 or >120 || last<=0 || last>now+offset || last<=now+offset-1800)
            return DrTimerSample.Missing("时钟异常或记录过期");
        var next=side=="Upper"?PotSide.South:PotSide.North;
        var expected=last+1800-offset;
        if(display.Prediction is {} d && d.ExpectedSpawn is long end)
        {
            if(Math.Abs(end-expected)>15 || d.Side!=next)
                return DrTimerSample.Missing("信息栏与快照冲突");
            return new(new(next,false,expected,"DR"),"信息栏与快照一致");
        }
        return new(new(next,false,expected,"DR"),local?"同岛本地记录":"同岛同步记录");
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
