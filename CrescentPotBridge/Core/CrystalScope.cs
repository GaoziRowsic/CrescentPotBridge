namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    // A completed native menu leaves its last result in the host until the next request.
    // Only one travel leg runs at a time. Attribute results to a dispatch, even on a same-target retry.
    private uint crystalRequestSeq;
    private string? crystalRequestTarget;

    private CrystalAttemptState CrystalForLeg(string target)
    {
        var state = host.ReadIslandCrystalState();
        if (target == crystalRequestTarget && (state.Active || state.Sequence != crystalRequestSeq))
            return state;
        // Never interfere with a menu still owned by the previous leg.
        return new(state.Active, false, CrystalFailureKind.None, "", state.Sequence);
    }
}
