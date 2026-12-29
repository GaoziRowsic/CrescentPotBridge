using CrescentPotBridge.Core;

static class NativeCrystalTests
{
    public static void Run(Action<string, Action> test, Action<bool, string> check)
    {
        var window = new CrystalWindow(27, 101, 102, 27);
        var cave = IslandCrystals.All.Single(c => c.AetheryteId == 4929);
        NativeCrystal Start() => new(1, 2, 4927, cave, 0);
        CrystalEntry[] entries = [new(1252,4928), new(1252,4927), new(1252,4929)];
        test("no Lifestream and missing busy IPC on an installed plugin are distinct", () =>
        {
            check(LifestreamCheck.WithoutBusyIpc(false).IsIdle, "absent dependency blocked native travel");
            check(LifestreamCheck.WithoutBusyIpc(true).IsUnknown, "unreadable external travel marked idle");
        });
        test("all 11 shards are restricted to their own island and every route can select its target", () =>
        {
            check(IslandCrystals.All.Count == 11, "incomplete table");
            foreach (var shard in IslandCrystals.All)
            {
                var other = shard.Territory == 1252 ? 1346u : 1252u;
                check(IslandCrystals.SourceId(shard.Territory, shard.ObjectId) == shard.AetheryteId &&
                    IslandCrystals.SourceId(other, shard.ObjectId) == 0, "object not scoped to island");
                if (shard.IsCamp) continue;
                var camp = IslandCrystals.CampFor(shard.Territory);
                var job = new NativeCrystal(1, 2, camp.AetheryteId, shard, 0, true);
                check(job.TreasureAtStart && job.Inspect(window,
                    [new(shard.Territory, camp.AetheryteId), new(shard.Territory, shard.AetheryteId)],
                    0, 1, false, out var index) == CrystalDecision.Submit && index == 1, shard.Name);
            }
        });
        test("native crystal ignores a late first menu and closes only verified pending windows", () =>
        {
            check(Start().Inspect(window, entries, 1, 6, false, out _) == CrystalDecision.Release, "late window");
            var job = Start();
            check(job.Inspect(window, entries.AsSpan(0, 2), 1, 1, false, out _) == CrystalDecision.Wait, "setup");
            check(job.Inspect(window, entries, 1, 2, true, out _) == CrystalDecision.Close &&
                job.SubmittedAt == null, "owned cancellation");
        });
        test("native crystal never reacquires an addon after hiding even if its ID and address are reused", () =>
        {
            var job = Start();
            check(job.Inspect(window, entries, 1, 1, false, out _) == CrystalDecision.Submit, "setup");
            check(!job.ObserveWindow(0, 0), "missed hide");
            check(job.Inspect(window, entries, 1, 2, true, out _) == CrystalDecision.Release, "reopened addon closed");
        });
        test("native crystal rejects a window replaced while the list is loading", () =>
        {
            var job = Start();
            check(job.ObserveWindow(0, 0) && job.ObserveWindow(window.Address, 0), "loading");
            check(job.Inspect(window with { Address = 8 }, entries, 1, 1, false, out _) == CrystalDecision.Release,
                "unrelated menu received a selection");
        });
        test("native crystal matches runtime index once", () =>
        {
            var job = Start();
            check(job.Inspect(window, entries, 1, 1, false, out byte index) == CrystalDecision.Submit && index == 2, "wrong index");
            check(job.Inspect(window, entries, 1, 2, false, out _) == CrystalDecision.Wait, "duplicate selection");
            check(job.Inspect(window, entries, 1, 10, false, out _) == CrystalDecision.Close, "stale own window");
        });
        test("native crystal maps all northern shards by object id and accepts index zero", () =>
        {
            for(uint i=0;i<6;i++)check(IslandCrystals.SourceId(1346,2015429+i)==5571+i,"source");
            var west = IslandCrystals.All.Single(c => c.AetheryteId == 5573);
            var job = new NativeCrystal(1, 2, 5571, west, 0);
            check(job.Inspect(window, [new(1346,5573),new(1346,5571)],1,1,false,out var index)==CrystalDecision.Submit && index==0,"north");
        });
        test("native crystal rejects wrong identity and unowned cancellation", () =>
        {
            var job=Start();
            check(job.Matches(1,1252,2) && !job.Matches(2,1252,2) && !job.Matches(1,1346,2) && !job.Matches(1,1252,3),"session");
            check(job.Inspect(window,entries,1,1,true,out _)==CrystalDecision.Release,"foreign close");
        });
        test("native crystal rejects replaced addon, data, or agent", () =>
        {
            foreach(var other in new[]{window with {Address=8},window with {Data=9},window with {AgentAddon=26},window with {Addon=26,AgentAddon=26}})
            {
                var job=Start();
                check(job.Inspect(window,entries.AsSpan(0,2),1,1,false,out _)==CrystalDecision.Wait,"setup");
                check(job.Inspect(other,entries,1,2,true,out _)==CrystalDecision.Release,"replaced window");
            }
        });
        test("native crystal rejects wrong source, wrong territory, ambiguous and absent destinations", () =>
        {
            check(Start().Inspect(window,entries,0,1,false,out _)==CrystalDecision.Release,"wrong source");
            check(Start().Inspect(window,entries,8,1,false,out _)==CrystalDecision.Release,"invalid index");
            check(Start().Inspect(window,[new(1346,4927),new(1252,4929)],0,1,false,out _)==CrystalDecision.Release,"wrong territory");
            check(Start().Inspect(window,[..entries,new(1252,4929)],1,1,false,out _)==CrystalDecision.Release,"duplicate");
            var job=Start();
            check(job.Inspect(window,[new(1252,4927),new(1346,4929)],0,1,false,out _)==CrystalDecision.Wait,"foreign target");
            check(job.Inspect(window,[new(1252,4927)],0,7,false,out _)==CrystalDecision.Close,"missing target");
        });
        test("native crystal will not select locked or unusable destination", () =>
        {
            foreach(var item in new[]{new CrystalEntry(1252,4929,true),new CrystalEntry(1252,4929,false,true)})
            {
                var job = Start();
                check(job.Inspect(window,[new(1252,4927),item],0,1,false,out _)==CrystalDecision.Close && job.SubmittedAt==null,"blocked target");
            }
        });
    }
}
