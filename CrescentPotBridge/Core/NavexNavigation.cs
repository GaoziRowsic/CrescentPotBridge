using System.Numerics;

namespace CrescentPotBridge.Core;

public enum Navigator { Navex, Vnavmesh }

// Navex 0.9.5.0 Move.To returns a plan ID immediately, before pathfinding finishes.
// Move.Stop is global. Never stop a replacement plan, even during timeout recovery.
public sealed class NavexNavigation(Func<bool> groundReady, Func<long> session, Func<ulong> current,
    Func<Vector3,int,float,ulong> move, Action stop, Func<Vector3,Vector3,Vector3?> nearest)
{
    private const int Ground = 1;
    private ulong owned;
    private long epoch;
    public bool Ready => groundReady();
    public bool Busy
    {
        get
        {
            var active = current();
            if (active != owned) owned = 0;
            return active != 0;
        }
    }
    public ulong Start(Vector3 destination)
    {
        if (!Routes.Finite(destination) || !Ready || Busy) return 0;
        epoch = session();
        owned = move(destination, Ground, 0.5f);
        return owned;
    }
    public bool StopOwned()
    {
        if (owned == 0) return false;
        if (session() != epoch || current() != owned)
        {
            owned = 0;
            return false;
        }
        stop();
        // Keep the ID until idle is observed so a delayed stop can be retried.
        if (current() != owned) owned = 0;
        return true;
    }
    public Vector3? Nearest(Vector3 sample) => Ready && Routes.Finite(sample)
        ? nearest(sample, new Vector3(3,4,3)) : null;
}
