using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed record PotZone(uint Territory, uint NorthFate, uint SouthFate, Vector3 NorthCenter, Vector3 SouthCenter,
    string NorthAetheryte, string SouthAetheryte)
{
    public bool IsPot(uint id) => id == NorthFate || id == SouthFate;
    public uint FateId(PotSide side) => side == PotSide.North ? NorthFate : SouthFate;
    public Vector3 Center(PotSide side) => side == PotSide.North ? NorthCenter : SouthCenter;
    public string Aetheryte(PotSide side) => side == PotSide.North ? NorthAetheryte : SouthAetheryte;
    public PotSide SideForFate(uint id) => id == NorthFate ? PotSide.North : id == SouthFate ? PotSide.South :
        throw new ArgumentOutOfRangeException(nameof(id), "FATE不属于当前岛。");
}

public static class PotZones
{
    // Northern centers agree in installed Bocchi 3.6.2 and Eureka Linker 1.7.4.
    // Crystal names come from the game PlaceName sheet; positions from DR/OmenTools.
    public static readonly PotZone South = new(1252, 1976, 1977, Routes.Center(PotSide.North), Routes.Center(PotSide.South), "古树湿原", "石塔水沼");
    public static readonly PotZone North = new(1346, 2072, 2073, new(233, 7.729229f, -470), new(-505.2822f, 53.14409f, 244.041f), "沉没圣堂前", "浮游遗迹");
    public static PotZone For(EntryIsland island) => island switch
    { EntryIsland.South => South, EntryIsland.North => North, _ => throw new ArgumentOutOfRangeException(nameof(island)) };
    public static bool IsAnyPot(uint id) => South.IsPot(id) || North.IsPot(id);
    public static readonly IReadOnlyDictionary<string, Vector3> Aetherytes = new Dictionary<string, Vector3>(Routes.Aetherytes)
    {
        ["腐坏的街道前"] = new(-387.197f,39.274f,-437.605f),
        ["沉没圣堂前"] = new(358.2f, 45.1f, -557.3f),
        ["浮游遗迹"] = new(-549.2f, 67.2f, 597.2f)
    };
}
