using System.Text.RegularExpressions;

namespace CrescentPotBridge.Core;

// Keep only the parsed forecast. Nothing from player chat is stored or logged.
public sealed class DrPotNotice
{
    static readonly Regex Notice=new(
        @"\A\s*(?:[\[【]\s*(?:DR|Daily\s*Routines|日随|自动通知新月岛区域事件)\s*[\]】]\s*)?当前副本区将在\s*(?<h>[01]?[0-9]|2[0-3])[:：](?<m>[0-5][0-9])\s*刷新魔法罐\s*(?:（\s*(?<side>[上下])\s*）|\(\s*(?<side>[上下])\s*\))\s*[。！.!]?\s*\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(40));
    private sealed record Entry(IslandIdentity Island,long Received,PotPrediction Forecast);
    private Entry? current;
    private readonly DrTimerFilter displayFilter=new();
    public void Clear()
    {
        current=null;
        displayFilter.Reset();
    }

    // Dalamud GeneralChatType defaults to Debug on this client. Reject named senders
    // and player channels even if the text of the notification is quoted verbatim.
    public static PotPrediction? Parse(ushort channel,string sender,string text,DateTimeOffset now)
    {
        if(channel is not (1 or 2 or 3 or 56 or 57) || text.Length>110 ||
           sender.Trim() is not ("" or "DR" or "DailyRoutines" or "Daily Routines"))return null;
        var m=Notice.Match(text);
        if(!m.Success)return null;
        var target=new DateTimeOffset(now.Year,now.Month,now.Day,int.Parse(m.Groups["h"].Value),
            int.Parse(m.Groups["m"].Value),0,now.Offset);
        if(target<=now)target=target.AddDays(1);
        if(target-now>TimeSpan.FromMinutes(30))return null;
        return new(m.Groups["side"].Value=="上"?PotSide.North:PotSide.South,false,
            target.ToUnixTimeSeconds(),"DR");
    }

    public PotPrediction? Receive(IslandIdentity island,ushort channel,string sender,string text,DateTimeOffset now)
    {
        if(!AutomationEngine.IsIsland(island.Territory))return null;
        var forecast=Parse(channel,sender,text,now);
        if(forecast!=null)current=new(island,now.ToUnixTimeSeconds(),forecast);
        return forecast;
    }

    public void Observe(uint territory,uint zone,bool activeFate)
    {
        if(current is not {} entry)return;
        if(activeFate || territory!=entry.Island.Territory ||
           zone!=0 && entry.Island.Id!=0 && entry.Island.Id!=zone)Clear();
    }

    // Called only once the engine has established a stable island identity.
    public DrTimerSample Combine(IslandIdentity island,long now,DrTimerSample sample)
    {
        if(island.Id==0 || !AutomationEngine.IsIsland(island.Territory))return DrTimerSample.Missing("等待岛 ID");
        Observe(island.Territory,island.Id,false);
        if(current is not {} entry)return sample;
        if(now<entry.Received || entry.Island.Id==0 && now-entry.Received>45 ||
            !TimerDecision.Valid(entry.Forecast,now,0))
        { Clear();return sample; }
        if(entry.Island.Id==0)current=entry with {Island=island};
        if(sample.RejectNotice)return sample;
        if(sample.DisplayOnly)
        {
            if(sample.Prediction?.Side!=entry.Forecast.Side)return DrTimerSample.Missing("DR 通知与信息栏方向冲突");
            var stable=displayFilter.Observe(island,now,sample);
            if(stable.Prediction==null)
                return new(entry.Forecast,"聊天通知（分钟精度），"+stable.Detail);
            // Already verified by two independent polls. Do not make the engine wait again.
            sample=stable with {DisplayOnly=false};
        }
        else displayFilter.Reset();
        if(sample.Prediction is {ExpectedSpawn:long exact} precise)
        {
            if(precise.Side!=entry.Forecast.Side ||
               Math.Abs(exact-entry.Forecast.ExpectedSpawn!.Value)>TimerDecision.AgreementSeconds)
                return DrTimerSample.Missing("DR 通知与读数冲突，"+sample.Detail);
            // Preserve the seconds in the live timer. The notice only shows HH:mm.
            return sample.WithStatus("通知一致");
        }
        if(sample.DisplayEpoch is long epoch && Math.Abs(epoch-entry.Forecast.ExpectedSpawn!.Value)>TimerDecision.AgreementSeconds)
            return DrTimerSample.Missing("DR 通知与倒计时冲突");
        return new(entry.Forecast,"聊天通知（分钟精度），"+sample.Detail);
    }
}