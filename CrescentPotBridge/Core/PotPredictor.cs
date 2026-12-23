namespace CrescentPotBridge.Core;

public static class PotPredictor
{
    // Matches Eureka Linker's occult timer: next side is the least recently seen,
    // next time is the most recent spawn + 1800 seconds. This is an estimate, not a server promise.
    public static PotPrediction? Select(LinkerSnapshot linker, long unixNow, EntryIsland island = EntryIsland.South, uint ignoredAliveFate = 0)
    {
        if (!linker.Available) return null;
        var zone = PotZones.For(island);
        var rows = linker.Timers.Where(x => zone.IsPot(x.FateId)).ToArray();
        var active = rows.Where(x => x.FateId != ignoredAliveFate && x.Alive && x.SpawnTime > 0 && x.SpawnTime <= unixNow + 30 && unixNow - x.SpawnTime <= 1200)
            .OrderByDescending(x => x.SpawnTime).FirstOrDefault();
        if (active != null) return new(zone.SideForFate(active.FateId), true, active.SpawnTime, "Eureka Linker：记录为进行中，等待游戏FATE确认");
        if (rows.Length != 2 || rows.Select(x => x.FateId).Distinct().Count() != 2) return null;
        var latest = rows.OrderByDescending(x => x.SpawnTime).First();
        if (latest.SpawnTime <= 0 || latest.SpawnTime > unixNow + 30 || unixNow - latest.SpawnTime > 7200) return null;
        var next = rows.OrderBy(x => x.LastSeenAlive).First();
        return new(zone.SideForFate(next.FateId), false, latest.SpawnTime + 1800, "Eureka Linker：按上次刷新推算");
    }
}

public static class HintParser
{
    public static TreasureHint? FromText(string text)
    {
        if (text.Contains("发现了财宝！！", StringComparison.Ordinal)) return new(HintKind.Found);
        foreach (var direction in Enum.GetValues<Direction>())
            if (text.Contains($"财宝好像是在{Routes.DirectionName(direction)}方向", StringComparison.Ordinal))
                return new(HintKind.Direction, direction, text.Contains("很近") ? DistanceBand.Close : text.Contains("不远") ? DistanceBand.Near : text.Contains("稍远") ? DistanceBand.Far : text.Contains("很远") ? DistanceBand.VeryFar : DistanceBand.Unknown);
        return null;
    }
}
