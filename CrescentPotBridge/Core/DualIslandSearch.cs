namespace CrescentPotBridge.Core;

public sealed record IslandTimerRecord(IslandIdentity Island, long ExpectedSpawn, long ObservedAt)
{
    public bool IsValidAt(long now) => ObservedAt <= now && now - ObservedAt <= 1800 && ExpectedSpawn > now;
}

/// <summary>Run-local evidence, keyed by physical island. Only the latest visit of each region is selectable:
/// DR entry cannot request an older instance ID. Expired predictions are never advanced by a guessed period.</summary>
public sealed class DualIslandSearch
{
    private readonly Dictionary<IslandIdentity,IslandTimerRecord> records = [];
    private readonly Dictionary<uint,IslandIdentity> latest = [];
    private readonly Dictionary<uint,int> retries = [];
    private readonly HashSet<uint> exhausted = [];
    private double transferStarted = -1;
    // Snapshot before returning. Observe() replaces the region's latest record on each arrival.
    public IslandTimerRecord? ComparisonTarget { get; private set; }
    public int ComparisonAttempts { get; private set; }
    public void BeginComparison(IslandTimerRecord target) => ComparisonTarget = target;
    public void CancelComparisonRetry()=>ComparisonAttempts=Math.Max(0,ComparisonAttempts-1);
    public void CancelRetry(uint territory)=>retries[territory]=Math.Max(0,RetryCount(territory)-1);
    public void CountComparisonRetry() => ComparisonAttempts++;
    public int TransferSeconds { get; private set; } = 60;
    public int RetryCount(uint territory) => retries.GetValueOrDefault(territory);
    public void CountRetry(uint territory) => retries[territory] = RetryCount(territory)+1;
    public bool Exhausted(uint territory) => exhausted.Contains(territory);
    public void Exhaust(uint territory) => exhausted.Add(territory);
    public void Reset()
    {
        records.Clear(); latest.Clear(); TransferSeconds = 60; transferStarted = -1; BeginSearch();
    }
    public void BeginSearch()
    {
        retries.Clear(); exhausted.Clear();
        ComparisonTarget = null; ComparisonAttempts = 0;
    }
    public void BeginTransfer(double now) => transferStarted = now;
    public void Arrived(double now)
    {
        if (transferStarted < 0) return;
        // Include the ten-second settling period and the second timer sample.
        TransferSeconds = Math.Clamp((int)Math.Ceiling(now-transferStarted)+12,20,600);
        transferStarted = -1;
    }
    public void Observe(IslandIdentity island,long expected,long unixNow)
    {
        if (island.Id == 0 || !AutomationEngine.IsIsland(island.Territory) || expected <= unixNow) return;
        records[island] = new(island,expected,unixNow);
        latest[island.Territory] = island;
        if (records.Count > 256)
        {
            var oldest = records.Values.OrderBy(x=>x.ObservedAt).First().Island;
            records.Remove(oldest);
            if (latest.GetValueOrDefault(oldest.Territory) == oldest)
                latest.Remove(oldest.Territory);
        }
    }
    public void ForgetLatest(uint territory) => latest.Remove(territory);
    public IslandTimerRecord? Latest(uint territory,long unixNow)
    {
        if (!latest.TryGetValue(territory,out var key) || !records.TryGetValue(key,out var value) ||
            !value.IsValidAt(unixNow)) return null;
        return value;
    }
    public IslandTimerRecord? EarlierOther(uint currentTerritory,long currentExpected,long unixNow)
    {
        var other = Latest(currentTerritory == AutomationEngine.Island ? AutomationEngine.NorthIsland : AutomationEngine.Island,unixNow);
        // Do not leave for an old prediction that will expire before arrival and timer confirmation.
        return other != null && other.ExpectedSpawn > unixNow+TransferSeconds && other.ExpectedSpawn < currentExpected ? other : null;
    }
    public string Detail(long unixNow,int limit,int extraLimit)
    {
        string Area(uint territory,string name)
        {
            var record = Latest(territory,unixNow);
            return $"{name}：重试{RetryCount(territory)}/{limit}次，" + (record == null ? "暂无有效ID计时" :
                $"最近岛ID {record.Island.Id}，预计还等{record.ExpectedSpawn-unixNow}秒（{DateTimeOffset.FromUnixTimeSeconds(record.ExpectedSpawn).ToLocalTime():HH:mm:ss}刷新）");
        }
        return Area(AutomationEngine.NorthIsland,"北岛") + "；" + Area(AutomationEngine.Island,"南岛") +
            $"；比较返回后额外重试{ComparisonAttempts}/{extraLimit}次。切换并确认计时预留约{TransferSeconds}秒。离岛记录仅供比较，返回后重新核对实际ID及计时。";
    }
}
