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

public static class CrystalProximity
{
    // Strictly separate discovering a loaded crystal object from allowing interaction.
    public const float DiscoveryRadius = 12f;
    public const float BaseInteractRadius = 3.0f;
    public const float MaxInteractHeight = 3.0f;
    public const float PrimaryApproachStandoff = 2.0f;
    public const float CloserApproachStandoff = 1.5f;
    public const float MinSurfaceClearance = 0.6f;

    public static float AllowedInteractDistance(float hitboxRadius)
    {
        var h = float.IsFinite(hitboxRadius) && hitboxRadius > 0f ? hitboxRadius : 0f;
        return h > 1.0f ? MathF.Min(h + 1.5f, 3.5f) : BaseInteractRadius;
    }

    public static float EffectiveApproachStandoff(float requestedStandoff, float hitboxRadius)
    {
        var h = float.IsFinite(hitboxRadius) && hitboxRadius > 0f ? hitboxRadius : 0f;
        var minClear = h + MinSurfaceClearance;
        var maxSafe = MathF.Max(minClear, AllowedInteractDistance(h) - 0.35f);
        return Math.Clamp(MathF.Max(requestedStandoff, minClear), minClear, maxSafe);
    }

    public static bool CanInteract(
        Vector3 playerPos,
        Vector3 crystalPos,
        float hitboxRadius,
        out float dist3D,
        out float dist2D,
        out float heightDiff,
        out float allowed)
    {
        allowed = AllowedInteractDistance(hitboxRadius);
        if (!Routes.Finite(playerPos) || !Routes.Finite(crystalPos))
        {
            dist3D = dist2D = heightDiff = float.PositiveInfinity;
            return false;
        }
        dist3D = Vector3.Distance(playerPos, crystalPos);
        dist2D = Vector2.Distance(new(playerPos.X, playerPos.Z), new(crystalPos.X, crystalPos.Z));
        heightDiff = MathF.Abs(playerPos.Y - crystalPos.Y);
        return dist3D <= allowed && heightDiff <= MaxInteractHeight;
    }

    public static bool CanMaintainMenu(Vector3 playerPos, Vector3 crystalPos, float hitboxRadius)
    {
        if (!Routes.Finite(playerPos) || !Routes.Finite(crystalPos)) return false;
        var allowed = AllowedInteractDistance(hitboxRadius) + 0.6f;
        var dist3D = Vector3.Distance(playerPos, crystalPos);
        var heightDiff = MathF.Abs(playerPos.Y - crystalPos.Y);
        return dist3D <= allowed && heightDiff <= MaxInteractHeight + 0.5f;
    }
}

public readonly record struct CrystalProbe(
    bool Found,
    bool CanInteract,
    uint SourceId,
    uint BaseId,
    ulong ObjectId,
    Vector3 ObjectPosition,
    Vector3 ReferencePosition,
    float HitboxRadius,
    float Distance3D,
    float Distance2D,
    float HeightDiff,
    float AllowedDistance,
    string Detail = "")
{
    public static readonly CrystalProbe Missing = new(
        false, false, 0, 0, 0, Vector3.Zero, Vector3.Zero, 0f,
        float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity,
        CrystalProximity.BaseInteractRadius, "附近未加载本岛可交互魔路水晶");

    public static CrystalProbe FromLiveObject(
        uint territory,
        Vector3 playerPos,
        uint sourceId,
        uint baseId,
        ulong objectId,
        Vector3 objPos,
        float hitboxRadius)
    {
        var refPos = IslandCrystals.ReferencePosition(territory, sourceId, objPos);
        var can = CrystalProximity.CanInteract(playerPos, objPos, hitboxRadius, out var d3, out var d2, out var dy, out var allowed);
        var detail = can
            ? $"d3={d3:F2}m<=允许{allowed:F2}m, d2={d2:F2}m, dY={dy:F2}m"
            : $"超出交互距离 d3={d3:F2}m>允许{allowed:F2}m 或高差={dy:F2}m>{CrystalProximity.MaxInteractHeight:F2}m (d2={d2:F2}m)";
        return new(true, can, sourceId, baseId, objectId, objPos, refPos, hitboxRadius, d3, d2, dy, allowed, detail);
    }
}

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

    public static Vector3 ReferencePosition(uint territory, uint aetheryteId, Vector3 fallback) =>
        All.FirstOrDefault(c => c.Territory == territory && c.AetheryteId == aetheryteId)?.CrystalPosition ?? fallback;

    public static IslandCrystal? FindById(uint territory, uint aetheryteId) =>
        All.FirstOrDefault(c => c.Territory == territory && c.AetheryteId == aetheryteId);

    public static IslandCrystal? FindNearbyInteractable(
        uint territory,
        Vector3 pos,
        float radius = CrystalProximity.BaseInteractRadius,
        float height = CrystalProximity.MaxInteractHeight)
    {
        IslandCrystal? best = null;
        var bestDistSq = float.PositiveInfinity;
        foreach (var c in All)
        {
            if (c.Territory != territory) continue;
            var dist3D = Vector3.Distance(pos, c.CrystalPosition);
            if (dist3D > radius || MathF.Abs(pos.Y - c.CrystalPosition.Y) > height) continue;
            var d = Vector3.DistanceSquared(pos, c.CrystalPosition);
            if (d < bestDistSq)
            {
                bestDistSq = d;
                best = c;
            }
        }
        return best;
    }

    public static Vector3 ApproachPoint(
        Vector3 playerPos,
        Vector3 crystalPos,
        float standoff = CrystalProximity.PrimaryApproachStandoff,
        float hitboxRadius = 0f,
        int angleAttempt = 0)
    {
        var effectiveStandoff = CrystalProximity.EffectiveApproachStandoff(standoff, hitboxRadius);
        var outward = playerPos - crystalPos;
        outward.Y = 0;
        var baseDir = outward.LengthSquared() > 0.01f ? Vector3.Normalize(outward) : Vector3.UnitX;
        var angleDeg = (angleAttempt % 5) switch
        {
            1 => 45f,
            2 => -45f,
            3 => 90f,
            4 => -90f,
            _ => 0f
        };
        Vector3 dir;
        if (angleDeg == 0f)
        {
            dir = baseDir;
        }
        else
        {
            var rad = angleDeg * MathF.PI / 180f;
            var cos = MathF.Cos(rad);
            var sin = MathF.Sin(rad);
            dir = new(baseDir.X * cos - baseDir.Z * sin, 0f, baseDir.X * sin + baseDir.Z * cos);
        }
        var targetY = MathF.Abs(playerPos.Y - crystalPos.Y) <= CrystalProximity.MaxInteractHeight
            ? playerPos.Y
            : crystalPos.Y;
        return new(crystalPos.X + dir.X * effectiveStandoff, targetY, crystalPos.Z + dir.Z * effectiveStandoff);
    }

    public static Vector3 ApproachPoint(Vector3 playerPos, IslandCrystal crystal, float standoff = CrystalProximity.PrimaryApproachStandoff) =>
        ApproachPoint(playerPos, crystal.CrystalPosition, standoff, 0f, 0);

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
