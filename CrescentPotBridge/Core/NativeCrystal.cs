namespace CrescentPotBridge.Core;

public readonly record struct CrystalEntry(uint Territory, uint Id, bool Locked = false, bool Unusable = false);

public readonly record struct CrystalWindow(ushort Addon, nint Address, nint Data, uint AgentAddon)
{
    public bool Valid => Addon != 0 && Address != 0 && Data != 0 && AgentAddon == Addon;
}

public enum CrystalDecision { Wait, Submit, Close, Release }

public enum CrystalFailureKind { None, TooFar, MenuTimeout, DestinationBlocked, ExternalTakeover, SubmittedPending, StateChanged }

public readonly record struct CrystalAttemptState(bool Active, bool Submitted, CrystalFailureKind LastFailure, string Detail, uint Sequence = 0);

// One interaction, one source object, at most one selection. Store identity values only.
// The caller re-reads the live addon and agent on every framework tick.
public sealed class NativeCrystal
{
    public ulong Character { get; }
    public ulong SourceObject { get; }
    public uint SourceId { get; }
    public IslandCrystal Destination { get; }
    public double Started { get; }
    public double? SubmittedAt { get; private set; }
    public bool WindowObserved => firstAddress != 0;
    public CrystalFailureKind FailureKind { get; private set; } = CrystalFailureKind.None;
    private CrystalWindow? owned;
    private nint firstAddress;
    private ushort firstId;
    private bool lostWindow;
    public bool TreasureAtStart { get; }
    public string Detail { get; private set; } = "等待魔路菜单";

    public NativeCrystal(ulong character, ulong sourceObject, uint sourceId, IslandCrystal destination, double now, bool treasureAtStart = false)
    {
        Character = character;
        SourceObject = sourceObject;
        SourceId = sourceId;
        Destination = destination;
        Started = now;
        TreasureAtStart = treasureAtStart;
    }

    public bool Matches(ulong character, uint territory, ulong selectedObject) =>
        Character != 0 && Character == character && Destination.Territory == territory &&
        SourceObject != 0 && SourceObject == selectedObject;

    // Track visibility before the agent finishes loading. A hidden/reopened addon may
    // reuse the exact same native address and ID. Never reacquire it for this request.
    public bool ObserveWindow(nint address, ushort id)
    {
        if (lostWindow) return false;
        if (firstAddress != 0 && (address != firstAddress || firstId != 0 && id != firstId))
        {
            lostWindow = true;
            return false;
        }
        if (address != 0) { firstAddress = address; firstId = id; }
        return true;
    }

    public CrystalDecision Inspect(CrystalWindow window, ReadOnlySpan<CrystalEntry> entries,
        int current, double now, bool cancel, out byte index)
    {
        index = 0;
        if (!window.Valid || !ObserveWindow(window.Address, window.Addon) || owned.HasValue && owned.Value != window)
            return Release("窗口或代理已变化");
        if ((uint)current >= (uint)entries.Length || entries[current].Territory != Destination.Territory ||
            entries[current].Id != SourceId)
            return Release("菜单来源与交互水晶不符");

        if (owned == null && now - Started >= 6) return Release("菜单首次核验时已超时");
        if (cancel && owned == null) return Release("未确认窗口归属");
        owned = window;
        if (cancel)
        {
            FailureKind = CrystalFailureKind.StateChanged;
            return CrystalDecision.Close;
        }
        if (SubmittedAt is {} sent)
        {
            FailureKind = CrystalFailureKind.SubmittedPending;
            if (now - sent < 8) return CrystalDecision.Wait;
            Detail = "提交后菜单仍未关闭";
            return CrystalDecision.Close;
        }
        if (now - Started >= 6)
        {
            FailureKind = CrystalFailureKind.MenuTimeout;
            Detail = "魔路列表加载超时";
            return CrystalDecision.Close;
        }

        int match = -1;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Id != Destination.AetheryteId || entry.Territory != Destination.Territory) continue;
            if (i == current || match >= 0 || i > byte.MaxValue)
                return Release("目标重复或与来源相同");
            match = i;
        }
        if (match < 0)
        {
            Detail = "等待目标出现在魔路列表";
            return CrystalDecision.Wait;
        }
        if (entries[match].Locked || entries[match].Unusable)
        {
            FailureKind = CrystalFailureKind.DestinationBlocked;
            Detail = entries[match].Locked ? "目标水晶尚未解锁" : "目标水晶当前不可用";
            return CrystalDecision.Close;
        }

        // TeleportToAetheryte takes an entry index, not AetheryteId.
        index = (byte)match;
        SubmittedAt = now;
        FailureKind = CrystalFailureKind.SubmittedPending;
        Detail = $"已选择菜单第{match + 1}项，等待实际落点";
        return CrystalDecision.Submit;
    }

    public static bool IsCrystalTooFarError(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains("咏唱", StringComparison.Ordinal) || text.Contains("技能", StringComparison.Ordinal) ||
            text.Contains("cast", StringComparison.OrdinalIgnoreCase) || text.Contains("spell", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("ability", StringComparison.OrdinalIgnoreCase))
            return false;
        return text.Contains("距离太远", StringComparison.Ordinal) ||
               text.Contains("too far", StringComparison.OrdinalIgnoreCase);
    }

    public bool TryAcceptTooFarError(string text, double now, bool targetStillMatches, bool inCombat, bool casting)
    {
        if (SubmittedAt != null || WindowObserved || now - Started > 2.5 ||
            !targetStillMatches || inCombat || casting || !IsCrystalTooFarError(text))
            return false;
        FailureKind = CrystalFailureKind.TooFar;
        Detail = "游戏提示距离太远，提前结束等待并重新靠近";
        return true;
    }

    private CrystalDecision Release(string reason)
    {
        FailureKind = CrystalFailureKind.ExternalTakeover;
        Detail = reason;
        return CrystalDecision.Release;
    }
}
