using System.Globalization;
using System.Text.RegularExpressions;

namespace CrescentPotBridge.Core;

public readonly record struct IslandIdentity(uint Territory, uint Id);

public static class DrIslandId
{
    public const string EntryTitle = "DailyRoutines-AutoDisplayZoneServerID";
    private static readonly Regex Number = new(@"[:：]\s*([0-9]{1,10})\s*$", RegexOptions.CultureInvariant);
    // Only call for DR's exact, existing server-bar entry, never arbitrary UI/chat text.
    public static uint Parse(string? text)
    {
        if (text == null || text.Length > 100) return 0;
        var match = Number.Match(text);
        return match.Success && uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var id) ? id : 0;
    }
}

/// <summary>Counts confirmed physical visits within a search, independently of the finite retry allowance.</summary>
public sealed class IslandVisits
{
    private readonly Dictionary<IslandIdentity,int> visits = [];
    private IslandIdentity? candidate, confirmedThisVisit, previous;
    private double candidateAt, arrivalAt;
    private bool left; private string confirmedComparison = "";
    public IslandIdentity? Current { get; private set; }
    public int Returns => Current is {} key && visits.TryGetValue(key,out var count) ? Math.Max(0,count-1) : 0;
    public bool? SameAsPrevious => Current is {} key && previous is {} old ? key == old : null;
    public string Comparison { get; private set; } = "等待DR副本ID。";
    public string Detail => Current is {} key ?
        $"当前岛ID {key.Id}（{(key.Territory == 1346 ? "北岛" : "南岛")}）；本岛已重进{Returns}次；{Comparison}" :
        "当前岛ID待确认；本岛重进次数未知；" + Comparison;

    public void Reset(double now)
    {
        visits.Clear(); Current = candidate = confirmedThisVisit = previous = null;
        arrivalAt = candidateAt = now; left = false; Comparison = "等待DR副本ID。";
    }
    public void BeginArrival(double now)
    {
        if (!left) previous = Current;
        Current = candidate = confirmedThisVisit = null;
        arrivalAt = candidateAt = now; left = false; Comparison = "正在等待本次进岛的稳定ID读数。";
    }
    public void Leave()
    {
        previous = Current;
        Current = candidate = confirmedThisVisit = null; left = true;
        Comparison = "已离岛，等待下一次进岛确认。";
    }
    public void BeginSearch()
    {
        visits.Clear();
        if (confirmedThisVisit is {} key)
        {
            visits[key] = 1; confirmedComparison = "新一轮找岛，本岛重进次数已清零。";
            if (Current != null) Comparison = confirmedComparison;
        }
    }
    public bool Observe(uint territory,uint id,double now)
    {
        if (left) return false;
        if (!AutomationEngine.IsIsland(territory) || id == 0)
        {
            Current = candidate = null;
            Comparison = "DR尚未提供有效副本ID，不据此判定换岛。";
            return false;
        }
        var key = new IslandIdentity(territory,id);
        if (candidate != key) { candidate = key; candidateAt = now; Current = null; }
        if (now - arrivalAt < 10 || now - candidateAt < 2)
        { Comparison = "正在等待本次进岛的稳定ID读数。"; return false; }
        if (confirmedThisVisit is {} confirmed)
        {
            if (confirmed != key)
            {
                Current = null;
                Comparison = "本次进岛后ID读数发生变化，暂不判断同岛或新岛，也不重置重试次数。";
            }
            else { Current = key; Comparison = confirmedComparison; }
            return false;
        }
        var seen = visits.TryGetValue(key,out var count);
        visits[key] = count+1; confirmedThisVisit = Current = key;
        Comparison = previous is {} old ? old == key ? "本次重进回到了同一岛。" :
            seen ? "本次进入了此前访问过的另一岛。" : "本次进入了不同的岛。" :
            seen ? "本次进入了此前访问过的岛，上一岛ID未知。" : "首次确认本岛ID。";
        confirmedComparison = Comparison;
        return true;
    }
}