using System.Numerics;

namespace CrescentPotBridge.Core;

/// <summary>
/// Unified island aethernet crystal registry with separate physical crystal coordinates
/// (for interaction/approach) and landing coordinates (for arrival confirmation).
/// Menu IDs, event object base IDs and the menu's runtime indices are distinct.
/// </summary>
public sealed record IslandCrystal(
    uint Territory,
    string Name,
    uint AetheryteId,
    uint ObjectId,
    Vector3 CrystalPosition,
    Vector3 LandingPosition,
    bool IsCamp = false);

public static class IslandCrystals
{
    public static readonly IslandCrystal SouthCamp = new(
        AutomationEngine.Island, "调查队营地", 4927, 2014664,
        new(830.7f, 73f, -696f), Routes.Aetherytes["调查队营地"], IsCamp: true);

    public static readonly IslandCrystal NorthCamp = new(
        AutomationEngine.NorthIsland, "北部调查队营地", 5571, 2015429,
        NorthRoute.Camp, NorthRoute.Camp, IsCamp: true);

    public static readonly IReadOnlyList<IslandCrystal> All =
    [
        SouthCamp,
        new(AutomationEngine.Island, "放浪神圣域遗迹", 4928, 2014665,
            new(-173f, 6.5f, -611.1f), Routes.Aetherytes["放浪神圣域遗迹"]),
        new(AutomationEngine.Island, "水晶洞窟", 4929, 2014666,
            new(-358.1f, 99.993385f, -121f), Routes.Aetherytes["水晶洞窟"]),
        new(AutomationEngine.Island, "古树湿原", 4930, 2014667,
            new(306.9f, 102.99427f, 305.7f), Routes.Aetherytes["古树湿原"]),
        new(AutomationEngine.Island, "石塔水沼", 4947, 2014744,
            new(-384.1f, 97.29398f, 281.4f), Routes.Aetherytes["石塔水沼"]),

        NorthCamp,
        new(AutomationEngine.NorthIsland, "沉没圣堂前", 5572, 2015430,
            new(357.7f, 45.1f, -554.3f), PotZones.Aetherytes["沉没圣堂前"]),
        new(AutomationEngine.NorthIsland, "浮游遗迹", 5573, 2015431,
            new(-547.2f, 67.2f, 594.4f), PotZones.Aetherytes["浮游遗迹"]),
        new(AutomationEngine.NorthIsland, "腐坏的街道前", 5574, 2015432,
            new(-388.6f, 39.274f, -440.5f), PotZones.Aetherytes["腐坏的街道前"]),
        // These two shards are also valid origins. Existing pot routes do not detour through them.
        new(AutomationEngine.NorthIsland, "妖火渔村", 5575, 2015433,
            new(-15.7f, 2.1f, -44.5f), new(-15.7f, 2.1f, -44.5f)),
        new(AutomationEngine.NorthIsland, "卡纳克城塞", 5576, 2015434,
            new(454f, 70f, 530.6f), new(454f, 70f, 530.6f)),
    ];

    public static IslandCrystal CampFor(uint territory) => territory switch
    {
        AutomationEngine.Island => SouthCamp,
        AutomationEngine.NorthIsland => NorthCamp,
        _ => throw new ArgumentOutOfRangeException(nameof(territory), $"未知新月岛区域：{territory}")
    };

    public static bool TryFindTarget(uint territory, string name, out IslandCrystal crystal)
    {
        foreach (var c in All)
        {
            if (!c.IsCamp && c.Territory == territory && c.Name == name)
            {
                crystal = c;
                return true;
            }
        }
        crystal = default!;
        return false;
    }

    public static bool TryFindByAetheryteId(uint territory, uint aetheryteId, out IslandCrystal crystal)
    {
        foreach (var c in All)
        {
            if (!c.IsCamp && c.Territory == territory && c.AetheryteId == aetheryteId)
            {
                crystal = c;
                return true;
            }
        }
        crystal = default!;
        return false;
    }

    public static uint SourceId(uint territory, uint objectId) =>
        All.FirstOrDefault(c => c.Territory == territory && c.ObjectId == objectId)?.AetheryteId ?? 0;

    public static IslandCrystal? FindNearbyInteractable(uint territory, Vector3 pos, float radius = 4.5f, float height = 4f)
    {
        IslandCrystal? best = null;
        var bestDistSq = float.PositiveInfinity;
        foreach (var c in All)
        {
            if (c.Territory != territory) continue;
            if (!NorthRoute.At(pos, c.CrystalPosition, radius, height)) continue;
            var d = Vector2.DistanceSquared(new(pos.X, pos.Z), new(c.CrystalPosition.X, c.CrystalPosition.Z));
            if (d < bestDistSq)
            {
                bestDistSq = d;
                best = c;
            }
        }
        return best;
    }

    public static Vector3 ApproachPoint(Vector3 playerPos, IslandCrystal crystal, float standoff = 3.4f)
    {
        var outward = playerPos - crystal.CrystalPosition;
        outward.Y = 0;
        var dir = outward.LengthSquared() > 1 ? Vector3.Normalize(outward) : Vector3.UnitX;
        return crystal.CrystalPosition + dir * standoff;
    }

    public static bool AtLanding(Vector3 pos, IslandCrystal target, float radius = 35f, float height = 16f) =>
        (MathF.Abs(pos.Y - target.LandingPosition.Y) <= height && Vector2.Distance(new(pos.X, pos.Z), new(target.LandingPosition.X, target.LandingPosition.Z)) <= radius) ||
        (MathF.Abs(pos.Y - target.CrystalPosition.Y) <= height && Vector2.Distance(new(pos.X, pos.Z), new(target.CrystalPosition.X, target.CrystalPosition.Z)) <= radius);

    public static bool AtCrystalLanding(Vector3 pos, IslandCrystal target, float radius = 32f, float height = 12f) =>
        NorthRoute.At(pos, target.LandingPosition, radius, height) ||
        NorthRoute.At(pos, target.CrystalPosition, radius, height);

    public static bool InCampArea(uint territory, Vector3 pos, float radius = 48f, float height = 10f)
    {
        if (!AutomationEngine.IsIsland(territory)) return false;
        var camp = CampFor(territory);
        return NorthRoute.At(pos, camp.LandingPosition, radius, height) ||
               NorthRoute.At(pos, camp.CrystalPosition, radius, height);
    }
}
