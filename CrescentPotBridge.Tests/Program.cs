using System.Numerics;
using System.Text.Json;
using CrescentPotBridge;
using CrescentPotBridge.Core;

var passed = 0;
var failed = 0;
void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
void Test(string name, Action test)
{
    try { test(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.Error.WriteLine($"FAIL {name}: {ex.Message}"); }
}

Test("chat output defaults on for fresh and existing settings", () =>
{
    var existing = JsonSerializer.Deserialize<Configuration>("""{"Version":8,"PrepositionSeconds":180}""")!;
    Check(new Configuration().ShowChatMessages && existing.ShowChatMessages, "unexpected mute");
    Check(existing.Options().PrepositionSeconds == 180, "existing setting changed");
});
Test("chat preference persists without changing automation options", () =>
{
    var settings = new Configuration();
    var options = settings.Options();
    settings.ShowChatMessages = false;
    Check(settings.Options() == options, "muting changed automation");
    var saved = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(settings))!;
    saved.Upgrade();
    Check(!saved.ShowChatMessages, "mute lost on reload");
    saved.ShowChatMessages = true;
    Check(JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(saved))!.ShowChatMessages, "unmute lost");
});

Test("retired travel mode becomes a fixed island with existing search settings", () =>
{
    var config = JsonSerializer.Deserialize<Configuration>("""
        {"Version":6,"AfterPot":4,"EntryIsland":1,"Controller":2,"ReturnWorld":1076,"DestinationWorld":1167,
         "ReentryRetries":4,"LongWaitSeconds":777,"PrepositionSeconds":90,"TreasureRoundSeconds":480}
        """)!;
    Check(config.Upgrade() && config.Version == 8 && !config.Upgrade(), "migration not idempotent");
    var options = config.Options();
    Check(options.AfterPot == CompletionAction.SingleWorldCycle &&
          options.EntryIsland == EntryIsland.North && options.Controller == TreasureController.Dynamic &&
          options.ReentryRetries == 4 && options.LongWaitSeconds == 777 &&
          options.PrepositionSeconds == 90 && options.TreasureRoundSeconds == 480, "settings lost during migration");
    var saved = JsonSerializer.SerializeToElement(config);
    Check(!saved.TryGetProperty("ReturnWorld",out _) && !saved.TryGetProperty("DestinationWorld",out _),
        "obsolete destination persisted");
});
Test("only two cycle modes exist and retired settings upgrade once", () =>
{
    Check(Enum.GetValues<CompletionAction>().Select(x=>(int)x).SequenceEqual(new[]{3,5}),"unexpected cycle mode");
    foreach(var version in new[]{6,7})
    foreach(var mode in new[]{0,1,2,4})
    {
        var config = new Configuration { Version=version, AfterPot=(CompletionAction)mode, EntryIsland=EntryIsland.North,
            ReentryRetries=4, LongWaitSeconds=725, Controller=TreasureController.Dynamic, MaxRounds=7 };
        Check(config.Upgrade() && !config.Upgrade() && config.Version==8 &&
            config.AfterPot==CompletionAction.SingleWorldCycle && config.MaxRounds==(mode==1 ? 1 : 7) &&
            config.EntryIsland==EntryIsland.North && config.ReentryRetries==4 && config.LongWaitSeconds==725 &&
            config.Controller==TreasureController.Dynamic && config.Options().ComparisonRetries==2,"lost old settings");
    }
});
Test("comparison retry setting round trips and rejects invalid limits", () =>
{
    foreach(var retries in new[]{0,2,100})
    {
        var config = new Configuration { ComparisonRetries=retries,AfterPot=CompletionAction.SingleWorldDualIsland };
        var loaded=JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!;
        Check(!loaded.Upgrade() && loaded.Options().ComparisonRetries==retries,"extra limit changed");
    }
    foreach(var retries in new[]{-1,101})
    {
        var r=new Rig();
        Check(!r.Engine.Start(r.Host.Game,Dual() with {ComparisonRetries=retries},0) && r.Host.Commands.Count==0,"invalid limit accepted");
    }
});
Test("version six modes retain their persisted values and treasure controller", () =>
{
    foreach (var mode in new[] {3,5})
    {
        var config = new Configuration { Version=6, AfterPot=(CompletionAction)mode, EntryIsland=EntryIsland.North,
            Controller=TreasureController.Dynamic };
        var before = config.Options();
        Check(config.Upgrade() && config.Options() == before && !config.Upgrade(), "changed existing mode " + mode);
    }
});
Test("pre-version-six loop migrates to the fixed cycle", () =>
{
    var config = JsonSerializer.Deserialize<Configuration>("""{"Version":1,"Loop":true,"PrepositionSeconds":120}""")!;
    Check(config.Upgrade() && config.Version==8 && config.AfterPot==CompletionAction.SingleWorldCycle &&
        config.PrepositionSeconds==300, "earlier migration skipped");
});
Test("route inventory and original multi-segment teleports", () =>
{
    Check(Routes.All.Count == 20,"Expected 20 routes");
    Check(Routes.All.Values.Sum(r => r.Steps.Count(s => s.Point != null)) == 54,"candidate points lost");
    Check(Routes.All.Values.Sum(r => r.DangerPoints.Length) == 36,"danger points lost");
    var sw = Routes.Find(PotSide.North,Direction.SouthWest)!;
    Check(sw.Steps.Length == 6 && sw.Steps[0].Teleport == "水晶洞窟" && sw.Steps[2].Teleport == "石塔水沼","segment teleports changed");
    Check(Routes.Find(PotSide.South,Direction.East)!.Steps.Count(s => s.Point is { Probe:false }) == 1,"detour incorrectly probed");
    Check(Routes.Find(PotSide.Reroll,Direction.South)!.DangerPoints.Length == 7,"south reroll missing");
});
Test("eight direction hints and found text", () =>
{
    foreach (var direction in Enum.GetValues<Direction>())
        Check(HintParser.FromText($"财宝好像是在{Routes.DirectionName(direction)}方向很远的地方！")?.Direction == direction,"direction parse wrong");
    Check(HintParser.FromText("发现了财宝！！")?.Kind == HintKind.Found,"found parse wrong");
    Check(HintParser.FromText("普通聊天：向东走") == null,"unrelated chat parsed");
});
Test("Linker prediction follows latest spawn and next side", () =>
{
    var snapshot = new LinkerSnapshot(true,"island-A",[new(1976,1000,1400,false),new(1977,2800,3000,false)],"test");
    var result = PotPredictor.Select(snapshot,3100)!;
    Check(result.Side == PotSide.North && result.ExpectedSpawn == 4600 && !result.Alive,"wrong next timer");
});
Test("Linker unobserved side can follow a known spawn", () =>
{
    var snapshot = new LinkerSnapshot(true,"A",[new(1976,0,-1,false),new(1977,2800,3000,false)],"");
    Check(PotPredictor.Select(snapshot,3100)?.Side == PotSide.North,"unobserved side rejected");
});
Test("Linker unknown, future, stale, duplicate IDs and old alive flags rejected", () =>
{
    Check(PotPredictor.Select(new(false,"",[],""),5000) == null,"unavailable accepted");
    Check(PotPredictor.Select(new(true,"",[new(1976,0,-1,false),new(1977,0,-1,false)],""),5000) == null,"unknown accepted");
    Check(PotPredictor.Select(new(true,"",[new(1976,9000,9000,false),new(1977,0,-1,false)],""),5000) == null,"future accepted");
    Check(PotPredictor.Select(new(true,"",[new(1976,100,100,true),new(1977,0,-1,false)],""),10000) == null,"stale alive accepted");
    Check(PotPredictor.Select(new(true,"",[new(1976,3000,3000,false),new(1976,2800,2800,false)],""),3100) == null,"duplicate accepted");
});
Test("preconditions produce no game commands", () =>
{
    foreach (var change in new Func<GameSnapshot,GameSnapshot>[] { g=>g with {Dead=true},g=>g with {InCombat=true},g=>g with {Zoning=true},g=>g with {HasTreasureStatus=true},g=>g with {Territory=1,InDuty=true} })
    {
        var rig = new Rig();
        Check(!rig.Engine.Start(change(rig.Host.Game),new(),0),"invalid start allowed");
        Check(rig.Host.Commands.Count == 0,"invalid start sent commands");
    }
});
Test("NaN, infinity and invalid timing rejected", () =>
{
    foreach (var options in new[] { new RunOptions(NavigationSeconds:double.NaN),new RunOptions(PrepositionSeconds:double.PositiveInfinity),new RunOptions(PrepositionSeconds:-1),new RunOptions(PrepositionSeconds:1801),new RunOptions(EntryIsland:(EntryIsland)9),new RunOptions(ReentrySeconds:0),new RunOptions(MaxRounds:-1) })
    {
        var rig = new Rig();
        Check(!rig.Engine.Start(rig.Host.Game,options,0),"invalid options accepted");
    }
});
Test("Bocchi receives battle ownership only at the actual pot", () =>
{
    var rig = new Rig(); rig.Start(); rig.Until(Phase.Fighting); rig.Step();
    Check(rig.Host.Commands.Count(c=>c=="/bocchiillegal on") == 1,"Bocchi not enabled once");
    Check(Vector3.Distance(rig.Host.Game.Position,Routes.Center(PotSide.South)) < 3.5,"battle started far from pot");
    Check(rig.Host.Commands.Contains("/bmrai on"),"BMR not enabled");
});
Test("actual fate overrides a wrong predicted side", () =>
{
    var rig = new Rig();
    rig.Host.Game = rig.Host.Game with { ActiveFates=[] };
    rig.Host.Linker = new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1600,Rig.Unix-1500,false)],"");
    rig.Start(); rig.Until(Phase.Choosing); rig.Step();
    Check(rig.Engine.Side == PotSide.North,"prediction not selected");
    rig.Host.Game = rig.Host.Game with { ActiveFates=[1977] };
    rig.Until(Phase.WaitingFate); rig.Step();
    Check(rig.Engine.Side == PotSide.South,"actual fate did not override");
});
Test("stopped nav without actual arrival retries then faults", () =>
{
    var rig = new Rig(); rig.Start(); rig.Until(Phase.WaitingFate);
    rig.Host.Moves.Clear(); rig.Host.AutoArrive=false; rig.Until(Phase.Moving);
    rig.Until(Phase.Faulted);
    Check(rig.Host.Moves.Count == 3,"movement retries unbounded or missing");
    Check(rig.Host.ItemUses == 0,"used item before arrival");
});
Test("route hints do not recursively restart direction dispatch", () =>
{
    var rig = Rig.ReadyForHint();
    rig.Hint(new(HintKind.Direction,Direction.East));
    Check(rig.Engine.RouteName == "南罐-正东","wrong route");
    rig.Until(Phase.AwaitingHint);
    rig.Hint(new(HintKind.Direction,Direction.West));
    Check(rig.Engine.RouteName == "南罐-正东" && rig.Engine.RouteProgress == 1,"route restarted from new relative hint");
});
Test("old run and old probe cannot trigger a chest interaction", () =>
{
    var rig = Rig.ReadyForHint();
    rig.Engine.HandleHint(new(HintKind.Found),rig.Engine.RunId-1,rig.Engine.ProbeId,rig.Time,rig.Time);
    rig.Engine.HandleHint(new(HintKind.Found),rig.Engine.RunId,rig.Engine.ProbeId-1,rig.Time,rig.Time);
    Check(rig.Engine.State == Phase.AwaitingHint,"stale hint accepted");
    Check(rig.Host.Interactions == 0,"stale hint interacted");
});
Test("found reveal must produce an actual coffer before being counted", () =>
{
    var rig = Rig.ReadyForHint(); rig.Host.InteractionIsCoffer=false;
    rig.Hint(new(HintKind.Found)); rig.Step(2); rig.Step(2);
    Check(rig.Engine.CoffersOpened == 0 && rig.Engine.State == Phase.Opening,"reveal counted as chest");
    rig.Host.InteractionIsCoffer=true; rig.Step(2); rig.Step(2);
    Check(rig.Engine.CoffersOpened == 1 && rig.Engine.State == Phase.AfterOpening,"actual chest not confirmed");
});
Test("moving away from an opening coffer does not count object unload as success", () =>
{
    var rig=Rig.ReadyForHint(); rig.Hint(new(HintKind.Found)); rig.Step(2);
    rig.Host.Game=rig.Host.Game with {Position=rig.Host.Game.Position+new Vector3(30,0,0)};
    rig.Step(2);
    Check(rig.Engine.State==Phase.Faulted && rig.Engine.CoffersOpened==0,"object unload counted as chest opened");
});
Test("single-round end-to-end without XML or SND", () =>
{
    var rig = Rig.ReadyForHint(); rig.Engine.RequestExit();
    rig.Hint(new(HintKind.Direction,Direction.SouthEast));
    rig.Until(Phase.AwaitingHint); rig.Hint(new(HintKind.Found));
    rig.Until(Phase.AfterOpening); rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};
    rig.Until(Phase.Completed);
    Check(rig.Engine.RoundsCompleted == 1 && rig.Engine.CoffersOpened == 1,"round results wrong");
    Check(rig.Host.Commands.Contains("/pdr leaveduty"),"no leave request");
    Check(!rig.Host.Commands.Any(c=>c.StartsWith("/snd") || c.StartsWith("/e ")),"legacy dependencies remain");
    Check(rig.Host.Commands.Count(c=>c=="/bocchiillegal off") == 2,"startup and battle handoff stops missing");
});
Test("reroll returns to crystal and switches to reroll route pool", () =>
{
    var rig = Rig.ReadyForHint(); rig.Hint(new(HintKind.Found)); rig.Until(Phase.AfterOpening);
    rig.Until(Phase.AwaitingHint);
    Check(rig.Host.IslandCrystalTargets.Contains("水晶洞窟") && !rig.Host.Commands.Any(c=>c.StartsWith("/pdr ptp")),"reroll teleport missing");
    rig.Hint(new(HintKind.Direction,Direction.South));
    Check(rig.Engine.RouteName == "续罐-正南","reroll route pool wrong");
});
Test("danger abandon does not navigate to dangerous candidates", () =>
{
    var rig = Rig.ReadyForHint(new(Danger:DangerPolicy.Abandon));
    var moves=rig.Host.Moves.Count;
    rig.Hint(new(HintKind.Direction,Direction.SouthWest)); rig.Step();
    Check(rig.Engine.State == Phase.PreparingExit,"danger not abandoned");
    Check(rig.Host.Moves.Count == moves && rig.Host.ShownDanger == 0,"danger navigation occurred");
});
Test("danger manual only approaches a safe point and accepts manual found event", () =>
{
    var rig = Rig.ReadyForHint();
    rig.Hint(new(HintKind.Direction,Direction.SouthWest)); rig.Until(Phase.ManualDanger);
    Check(rig.Host.ShownDanger == 4,"wrong danger markers");
    Check(rig.Host.Moves.Last() == Routes.Find(PotSide.South,Direction.SouthWest)!.DangerApproach!.Position,"wrong approach");
    rig.Hint(new(HintKind.Found)); Check(rig.Engine.State == Phase.Opening,"manual reveal ignored");
});
Test("no item reply retries are finite", () =>
{
    var rig = Rig.ReadyForHint();
    rig.Until(Phase.Faulted,200);
    Check(rig.Host.ItemUses == 4,"unbounded item attempts");
});
Test("Bocchi stop request alone cannot hand over to treasure navigation", () =>
{
    var rig=new Rig(); rig.Start(); rig.Until(Phase.Fighting);
    rig.Host.StopAck=false;
    rig.Host.Game=rig.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    rig.Until(Phase.Settling);
    var moves=rig.Host.Moves.Count;
    for(var i=0;i<15;i++)rig.Step();
    Check(rig.Engine.State==Phase.Settling && rig.Host.ItemUses==0 && rig.Host.Moves.Count==moves,"request mistaken for stop completion");
    rig.Host.StopAck=true; rig.Until(Phase.AwaitingHint);
});
Test("death and logout clean up only owned operations", () =>
{
    var rig = new Rig(); rig.Start(); rig.Until(Phase.Fighting);
    rig.Host.Game=rig.Host.Game with {Dead=true}; rig.Step();
    Check(rig.Engine.State == Phase.Faulted && rig.Host.Commands.Count(c=>c=="/bmrai off") == 1,"combat cleanup wrong");
    rig.Engine.Stop(rig.Time); Check(rig.Host.Commands.Count(c=>c=="/bmrai off") == 1,"double cleanup");
    var moving = new Rig(); moving.Start(); moving.Until(Phase.Moving); moving.Host.Game=moving.Host.Game with {LoggedIn=false}; moving.Step();
    Check(moving.Engine.State == Phase.Faulted && moving.Host.NavStops > 0,"logout navigation not stopped");
});
Test("loop limit and island state reset", () =>
{
    var rig = Rig.ReadyForHint(new(MaxRounds:2));
    rig.Hint(new(HintKind.Found)); rig.Until(Phase.AfterOpening);
    rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false}; NextTimer(rig,Rig.Unix+1500);rig.Until(Phase.ReentryDelay);
    var old=rig.Engine.RunId;
    rig.Until(Phase.Entering); rig.Step(); rig.Step(2);
    Check(rig.Engine.RunId > old && rig.Engine.RouteName.Length == 0 && rig.Engine.RoundsCompleted == 1,"island state leaked");
    rig.Until(Phase.Fighting); rig.Host.Game=rig.Host.Game with {ActiveFates=[],HasTreasureStatus=true}; rig.Until(Phase.AwaitingHint);
    rig.Hint(new(HintKind.Found)); rig.Until(Phase.AfterOpening); rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};
    rig.Until(Phase.Completed); Check(rig.Engine.RoundsCompleted == 2,"loop limit ignored");
});
Test("farmer module enable flag does not imply active automation", () =>
{
    using var document=System.Text.Json.JsonDocument.Parse("{\"AutomatorConfig\":{\"Enabled\":false},\"MobFarmerConfig\":{\"Enabled\":true}}");
    var flags=BocchiControlFlags.Read(document.RootElement);
    Check(flags.FarmerModuleEnabled && !flags.AutomationEnabled,"module enable flag confused with actual automation");
});
Test("startup takes over active Bocchi and waits for fresh stop completion", () =>
{
    var rig=new Rig();rig.Host.AutoRuntimeEnabled=true;rig.Host.StopAck=false;rig.Start();
    for(var i=0;i<12;i++)rig.Step();
    Check(rig.Engine.State==Phase.PreparingStartup && rig.Host.Moves.Count==0 && rig.Host.Travels.Count==0,"startup did not wait for stop completion");
    rig.Host.StopAck=true;rig.Until(Phase.Choosing);
    Check(rig.Host.Commands.Contains("/bocchimobfarmer off") && rig.Host.Commands.Contains("/bocchiillegal off"),"startup stop requests missing");
});
Test("already stopped Bocchi does not require a nonexistent repeated off message", () =>
{
    var rig=new Rig();rig.Host.StopAck=false;rig.Start();rig.Until(Phase.Choosing);
    Check(rig.Host.Commands.Count(c=>c=="/bocchiillegal off")==1,"duplicate startup requests");
});
Test("world startup follows city crystal then village then DR entry", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=956};rig.Start();
    rig.Until(Phase.Entering);
    Check(rig.Host.Travels.SequenceEqual(new[]{"city","village"}),"world travel order changed");
    Check(rig.Host.Commands.Count(c=>c=="/pdrfe ocs")==1,"entry requested wrong number of times");
    rig.Step(); rig.Step(2); Check(rig.Engine.State==Phase.EvaluatingWait,"island arrival not confirmed");
});
Test("travel idle alone cannot substitute for actual city or village arrival", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=956};rig.Host.AutoTravelArrival=false;rig.Start();
    rig.Until(Phase.TravelingToCity);
    for(var i=0;i<15;i++)rig.Step();
    Check(rig.Engine.State==Phase.TravelingToCity && !rig.Host.Commands.Contains("/pdrfe ocs"),"idle falsely confirmed city");
    rig.Host.Game=rig.Host.Game with {Territory=1185,NearCityAetheryte=true};rig.Host.TravelBusyValue=true;
    for(var i=0;i<5;i++)rig.Step();
    Check(rig.Host.Travels.Count==1,"village travel started while busy");
    rig.Host.TravelBusyValue=false;rig.Until(Phase.TravelingToVillage);
    for(var i=0;i<10;i++)rig.Step();
    Check(!rig.Host.Commands.Contains("/pdrfe ocs"),"DR entry requested before village arrival");
    rig.Host.Game=rig.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};rig.Until(Phase.Entering);
});
Test("city arrival far from a crystal cannot trigger aethernet", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1185};rig.Host.CityCrystalAvailable=false;rig.Start();
    rig.Until(Phase.TravelingToCity);for(var i=0;i<12;i++)rig.Step();
    Check(rig.Host.Travels.SequenceEqual(new[]{"city"}),"aethernet requested away from crystal");
    rig.Host.Game=rig.Host.Game with {NearCityAetheryte=true};rig.Until(Phase.Entering);
});
Test("village startup skips Lifestream completely", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1278};rig.Host.TravelBusyValue=true;rig.Start();rig.Until(Phase.Entering);
    Check(rig.Host.Travels.Count==0 && rig.Host.Commands.Contains("/pdrfe ocs"),"unneeded world travel");
});
Test("island startup skips both Lifestream and DR entry", () =>
{
    var rig=new Rig();rig.Host.TravelBusyValue=true;rig.Start();rig.Until(Phase.Choosing);
    Check(rig.Host.Travels.Count==0 && !rig.Host.Commands.Contains("/pdrfe ocs"),"island restarted entry unnecessarily");
});
Test("stopping owned world travel aborts it once and never appends entry", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=956};rig.Host.AutoTravelArrival=false;rig.Start();rig.Until(Phase.TravelingToCity);
    rig.Engine.Stop(rig.Time);rig.Engine.Stop(rig.Time);
    rig.Host.Game=rig.Host.Game with {Territory=1278};for(var i=0;i<10;i++)rig.Step();
    Check(rig.Host.TravelAborts==1 && !rig.Host.Commands.Contains("/pdrfe ocs"),"stopped travel still entered duty or aborted twice");
});
Test("unexpected zone during village travel faults instead of entering", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=956};rig.Start();rig.Until(Phase.TravelingToVillage);
    rig.Host.Game=rig.Host.Game with {Territory=900};rig.Step();
    Check(rig.Engine.State==Phase.Faulted && rig.Host.TravelAborts==1 && !rig.Host.Commands.Contains("/pdrfe ocs"),"unexpected zone not caught");
});
Test("default lead reaches the pot before FATE without enabling Bocchi", () =>
{
    var rig=new Rig(); rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1530,Rig.Unix-1400,false)],"");
    rig.Start(); rig.Until(Phase.WaitingFate); rig.Step(); rig.Until(Phase.WaitingFate); rig.Step();
    Check(rig.Time<270 && Vector3.Distance(rig.Host.Game.Position,Routes.Center(PotSide.North))<3.5,"did not preposition within the five minute window");
    Check(!rig.Host.Commands.Contains("/bocchiillegal on"),"Bocchi enabled without an actual FATE");
});
Test("preposition waits until the configured departure threshold", () =>
{
    var rig=new Rig(); rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1200,Rig.Unix-1100,false)],"");
    rig.Start(); rig.Until(Phase.Choosing); rig.Step();
    rig.Step(299-rig.Time);
    Check(rig.Engine.State==Phase.Choosing && rig.Host.IslandCrystalCalls==0 && !rig.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")),"departed before the threshold");
    rig.Step(2);
    Check(rig.Engine.State==Phase.Teleporting && rig.Engine.Side==PotSide.North,"did not depart once inside the threshold");
});
Test("Linker tracker hash refresh resamples instead of faulting or using the old side", () =>
{
    var rig=new Rig(); rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1000,Rig.Unix-900,false)],"");
    rig.Start(new(ReentryRetries:0));rig.Until(Phase.Choosing);rig.Step();
    rig.Host.Linker=new(true,"B",[new(1976,Rig.Unix-1600,Rig.Unix-1500,false),new(1977,0,-1,false)],"");
    rig.Step(2);
    Check(rig.Engine.State==Phase.Choosing,"tracker refresh faulted or moved on its first sample");
    rig.Step(2);
    Check(rig.Engine.State==Phase.Teleporting && rig.Engine.Side==PotSide.South,"stable refreshed data was not used");
    Check(!rig.Host.IslandCrystalTargets.Contains("古树湿原") && !rig.Host.Commands.Contains("/pdr ptp 古树湿原"),"used the old north prediction");
});
Test("continuous tracker changes including a missing key cannot dispatch stale travel", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1000,Rig.Unix-900,false)],"");
    rig.Start(new(ReentryRetries:0));rig.Until(Phase.Choosing);rig.Step();
    foreach(var key in new[]{"","B","C"})
    {
        rig.Host.Linker=new(true,key,[new(1976,0,-1,false),new(1977,Rig.Unix-1600,Rig.Unix-1500,false)],"");
        rig.Step(2);Check(rig.Engine.State==Phase.Choosing,"unstable tracking triggered travel or fault");
    }
    rig.Step(2);Check(rig.Engine.State==Phase.Teleporting,"stable final tracker did not resume");
});
Test("actual FATE can override a pending Linker resample immediately", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1000,Rig.Unix-900,false)],"");
    rig.Start(new(ReentryRetries:0));rig.Until(Phase.Choosing);rig.Step();
    rig.Host.Linker=rig.Host.Linker with {InstanceKey="B"};rig.Step(2);
    rig.Host.Game=rig.Host.Game with {ActiveFates=[1977]};rig.Step();
    Check(rig.Engine.State==Phase.Teleporting && rig.Engine.Side==PotSide.South,"native FATE was held behind tracker sampling");
});
Test("Bocchi chest setting changed while waiting blocks battle handoff", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    NextTimer(rig,Rig.Unix+200);rig.Start(new(Selection:SelectionMode.South));rig.Until(Phase.WaitingFate);
    rig.Host.DependencyError="关闭Bocchi自动开罐后宝箱";
    rig.Host.Game=rig.Host.Game with {ActiveFates=[1977]};rig.Until(Phase.Faulted);
    Check(!rig.Host.Commands.Contains("/bocchiillegal on") && !rig.Host.Commands.Contains("/bmrai on"),"started battle despite conflicting changed settings");
    Check(rig.Engine.Detail.Contains("自动开罐后宝箱"),"lost the actionable conflict explanation");
});

Test("village north selection enters north and hands the northern fate to Bocchi", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1278};
    rig.Start(new(EntryIsland:EntryIsland.North));rig.Until(Phase.Fighting);
    Check(rig.Host.Commands.Count(c=>c=="/pdrfe ocn")==1 && !rig.Host.Commands.Contains("/pdrfe ocs"),"selected wrong duty");
    Check(rig.Host.Game.Territory==1346 && rig.Host.ItemUses==0 && rig.Host.ObservedFate==2072,"north arrival used wrong fate or assistant treasure logic");
    Check(rig.Host.IslandCrystalTargets.Contains("沉没圣堂前") && rig.Host.Commands.Contains("/bocchiillegal on"),"north transit or handoff missing");
    Check(Vector3.Distance(rig.Host.Game.Position,PotZones.North.Center(PotSide.North))<3.5 && rig.Engine.RoundsCompleted==0,"wrong north center or completion");
});
Test("world north selection travels through city and village then enters north", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=956};
    rig.Start(new(EntryIsland:EntryIsland.North));rig.Until(Phase.Fighting);
    Check(rig.Host.Travels.SequenceEqual(new[]{"city","village"}) && rig.Host.Commands.Contains("/pdrfe ocn"),"north world entry route incorrect");
});
Test("already in selected north duty never re-enters or runs south routes", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1346,InDuty=true,ActiveFates=[2072],Position=PotZones.North.NorthCenter};
    rig.Start(new(EntryIsland:EntryIsland.North));rig.Until(Phase.Fighting);
    Check(rig.Host.Travels.Count==0 && rig.Host.IslandCrystalCalls==0 && !rig.Host.Commands.Any(c=>c.StartsWith("/pdrfe") || c.StartsWith("/pdr ptp")),"north duty incorrectly restarted travel");
    Check(rig.Host.Moves.Count==0 && rig.Host.ItemUses==0,"south route ran in north duty");
});
Test("selecting the other island while in a duty rejects before takeover", () =>
{
    foreach(var current in new uint[]{1252,1346})
    {
        var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=current,InDuty=true};
        Check(!rig.Engine.Start(rig.Host.Game,new(EntryIsland:current==1252 ? EntryIsland.North : EntryIsland.South),0),"mismatched island accepted");
        Check(rig.Host.Commands.Count==0,"mismatched island issued commands");
    }
});
Test("north entry requires ready actual north territory and faults on wrong duty", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1278};rig.Host.AutoEntryArrival=false;
    rig.Start(new(EntryIsland:EntryIsland.North));rig.Until(Phase.Entering);rig.Step(10);
    Check(rig.Engine.State==Phase.Entering,"command dispatch alone completed north entry");
    rig.Host.Game=rig.Host.Game with {Territory=1346,Ready=false,Zoning=true};rig.Step();
    Check(rig.Engine.State==Phase.Entering,"completed entry before zone load finished");
    rig.Host.Game=rig.Host.Game with {Ready=true,Zoning=false};rig.Step();
    Check(rig.Engine.State==Phase.Entering,"single ready sample bypassed entry stability window");
    rig.Step(2);
    Check(rig.Engine.State==Phase.EvaluatingWait,"ready actual north arrival not confirmed");
    var wrong=new Rig();wrong.Host.Game=wrong.Host.Game with {Territory=1278};wrong.Host.AutoEntryArrival=false;
    wrong.Start(new(EntryIsland:EntryIsland.North));wrong.Until(Phase.Entering);
    wrong.Host.Game=wrong.Host.Game with {Territory=1252};wrong.Step();
    Check(wrong.Engine.State==Phase.Faulted && wrong.Host.Moves.Count==0,"wrong duty arrival continued north entry");
});
Test("manually chosen 75 second lead controls departure instead of the default", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1600,Rig.Unix-1500,false)],"");
    rig.Start(new(PrepositionSeconds:75));rig.Until(Phase.Choosing);rig.Step();rig.Step(124-rig.Time);
    Check(rig.Engine.State==Phase.Choosing,"ignored manual lead in favor of default 300");
    rig.Step(2);Check(rig.Engine.State==Phase.Teleporting,"manual lead did not trigger departure");
});
Test("zero second manual lead waits until the estimated refresh", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-1600,Rig.Unix-1500,false)],"");
    rig.Start(new(PrepositionSeconds:0));rig.Until(Phase.Choosing);rig.Step();rig.Step(199-rig.Time);
    Check(rig.Engine.State==Phase.Choosing,"zero lead departed early");
    rig.Step(2);Check(rig.Engine.State==Phase.Teleporting,"zero lead failed at refresh estimate");
});

Test("Bocchi controller continues through FATE end without assistant treasure operations", () =>
{
    var rig=Rig.ReadyForBocchi();var moves=rig.Host.Moves.Count;
    rig.Hint(new(HintKind.Found));rig.Step(20);
    Check(rig.Engine.State==Phase.BocchiTreasure && rig.Host.Commands.Count(c=>c=="/bocchiillegal off")==1,"stopped Bocchi at FATE end");
    Check(rig.Host.ItemUses==0 && rig.Host.Interactions==0 && rig.Host.Moves.Count==moves,"assistant interfered with delegated search");
    Check(rig.Host.ObservedFate==1977,"armed observation for the wrong fate");
});
Test("first coffer report with active treasure status cannot interrupt a reroll", () =>
{
    var rig=Rig.ReadyForBocchi();rig.Host.Farm=new(true,true,true,Detail:"coffer opened");rig.Step(25);
    rig.Engine.RequestExit();rig.Step();
    Check(rig.Engine.State==Phase.BocchiTreasure && !rig.Host.Commands.Contains("/pdr leaveduty"),"cut off a possible reroll");
});
Test("delegated completion requires ten stable seconds and a fresh stop acknowledgement", () =>
{
    var rig=Rig.ReadyForBocchi();rig.Engine.RequestExit();rig.Host.Farm=new(true,true,true,Detail:"coffer opened");
    rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};rig.Step();rig.Step(5);
    rig.Host.Game=rig.Host.Game with {HasTreasureStatus=true};rig.Step();
    rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};rig.Step();rig.Step(9);
    Check(rig.Engine.State==Phase.BocchiTreasure,"transient buff loss counted as completion");
    rig.Host.StopAck=false;rig.Step();rig.Step(15);
    Check(rig.Engine.State==Phase.PreparingExit && !rig.Host.Commands.Contains("/pdr leaveduty"),"exit ignored stop drain");
    rig.Host.StopAck=true;rig.Until(Phase.Completed);
    Check(rig.Engine.BocchiFarmsCompleted==1 && rig.Engine.CoffersOpened==0 && rig.Host.ItemUses==0,"delegated statistics or ownership wrong");
});
Test("missing completion log times out in the island instead of guessing success", () =>
{
    var rig=Rig.ReadyForBocchi(new(Controller:TreasureController.Bocchi,ManualWaitSeconds:60));
    rig.Host.Farm=new();rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};rig.Until(Phase.Faulted);
    Check(!rig.Host.Commands.Contains("/pdr leaveduty") && rig.Engine.BocchiFarmsCompleted==0,"missing evidence caused automatic exit");
});
Test("Bocchi failure or unreadable completion log stops without automatic exit", () =>
{
    foreach(var result in new[]{new BocchiFarmSnapshot(true,true,false,Detail:"no second-chance pads"),new BocchiFarmSnapshot(Error:"log unavailable")})
    {
        var rig=Rig.ReadyForBocchi();rig.Host.Farm=result;rig.Step();
        Check(rig.Engine.State==Phase.Faulted && !rig.Host.Commands.Contains("/pdr leaveduty"),"failure was treated as a completed coffer");
    }
});
Test("delegated loop clears the previous round completion observation", () =>
{
    var rig=Rig.ReadyForBocchi(new(Controller:TreasureController.Bocchi,MaxRounds:2));
    rig.Host.Farm=new(true,true,true);rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};NextTimer(rig,Rig.Unix+1500);rig.Until(Phase.ReentryDelay);
    rig.Until(Phase.Fighting);rig.Host.Game=rig.Host.Game with {ActiveFates=[],HasTreasureStatus=true};rig.Until(Phase.BocchiTreasure);
    Check(!rig.Host.Farm.Finished && rig.Engine.BocchiFarmsCompleted==1,"previous completion leaked into the next round");
});
Test("already at pot center skips unnecessary DR teleport before delegation", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Position=Routes.Center(PotSide.South)};
    rig.Start(new(Controller:TreasureController.Bocchi));rig.Until(Phase.Fighting);
    Check(rig.Host.IslandCrystalCalls==0 && !rig.Host.Commands.Any(c=>c.StartsWith("/pdr ptp")),"teleported away from the actual event center");
});
Test("Bocchi and legacy settings enforce distinct treasure ownership", () =>
{
    using var on=System.Text.Json.JsonDocument.Parse("{\"AutomatorConfig\":{\"DoFates\":true,\"PreferPotFates\":true,\"FarmPotChests\":true,\"FarmRerollPotChests\":true}}");
    Check(BocchiSettings.Validate(on.RootElement,TreasureController.Bocchi,out _),"delegated settings rejected");
    Check(!BocchiSettings.Validate(on.RootElement,TreasureController.Assistant,out _),"legacy conflict accepted");
    using var off=System.Text.Json.JsonDocument.Parse("{\"AutomatorConfig\":{\"DoFates\":true,\"PreferPotFates\":true,\"FarmPotChests\":false}}");
    Check(!BocchiSettings.Validate(off.RootElement,TreasureController.Bocchi,out _) && BocchiSettings.Validate(off.RootElement,TreasureController.Assistant,out _),"wrong requirements for treasure owner");
});
Test("Bocchi log observer rejects history, other sources, wrong fates and orphan finishes", () =>
{
    using var file=new LogFixture();
    file.Append("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).");file.Append("Coffer farm for pot FATE 1976 finished: coffer opened.");
    var observer=new BocchiFarmLog(file.Path);Check(observer.Arm(1976,LogFixture.Time,out _),"arm failed");
    file.Append("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).",LogFixture.Time.AddSeconds(-10));
    file.Append("Starting the coffer farm for pot FATE 1977 (WaitingForBuff).");
    file.Append("Coffer farm for pot FATE 1976 finished: coffer opened.");
    File.AppendAllText(file.Path,LogFixture.Line("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).").Replace("[BOCCHI]","[OtherPlugin]"));
    Check(!observer.Poll().Started,"accepted stale or unrelated lifecycle");
    file.Append("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).");
    file.Append("Coffer farm for pot FATE 1977 finished: coffer opened.");
    Check(observer.Poll() is {Started:true,Finished:false},"wrong fate completed current run");
    file.Append("Coffer farm for pot FATE 1976 finished: coffer opened.");
    Check(observer.Poll() is {Finished:true,Success:true},"valid lifecycle missed");
});
Test("Bocchi log observer tolerates partial lines and large unrelated diagnostics", () =>
{
    using var file=new LogFixture();var observer=new BocchiFarmLog(file.Path);observer.Arm(1976,LogFixture.Time,out _);
    File.AppendAllText(file.Path,new string('X',6000)+"\n");
    var line=LogFixture.Line("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).");
    File.AppendAllText(file.Path,line[..50]);Check(!observer.Poll().Started,"partial line accepted");
    File.AppendAllText(file.Path,line[50..]);Check(observer.Poll().Started,"partial line not resumed");
    file.Append("Switching to 9 second-chance pads.");Check(observer.Poll().RerollSeen,"second chance observation missing");
});
Test("Bocchi log rotation preserves the active run and file failure is explicit", () =>
{
    using var file=new LogFixture();var observer=new BocchiFarmLog(file.Path);observer.Arm(1976,LogFixture.Time,out _);
    file.Append("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).");observer.Poll();
    File.Move(file.Path,file.Path+".old");File.WriteAllText(file.Path,"");
    file.Append("Coffer farm for pot FATE 1976 finished: coffer opened.");Check(observer.Poll().Success,"rotation lost active run");
    File.Delete(file.Path);Check(observer.Poll().Error.Length==0,"transient rotation gap caused immediate failure");
    observer.Poll();observer.Poll();Check(observer.Poll().Error.Length>0,"persistent missing file was silently accepted");
});

Test("north prediction consumes northern timers without mixing southern records", () =>
{
    var rows=new LinkerSnapshot(true,"A",[new(1976,Rig.Unix-100,Rig.Unix-50,true),new(1977,0,-1,false),
        new(2072,0,-1,false),new(2073,Rig.Unix-1600,Rig.Unix-1500,false)],"");
    var result=PotPredictor.Select(rows,Rig.Unix,EntryIsland.North);
    Check(result is {Side:PotSide.North,Alive:false} && result.ExpectedSpawn==Rig.Unix+200,"mixed island timers");
    Check(PotPredictor.Select(rows with {Timers=rows.Timers[..2]},Rig.Unix,EntryIsland.North)==null,"south-only records became a north prediction");
    Check(PotPredictor.Select(rows with {Timers=rows.Timers[2..]},Rig.Unix,EntryIsland.South)==null,"north-only records became a south prediction");
});
Test("north prepositions before the event and does not enable Bocchi early", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1346,ActiveFates=[],Position=new(881,258,882)};
    rig.Host.Linker=new(true,"A",[new(2072,0,-1,false),new(2073,Rig.Unix-1600,Rig.Unix-1500,false)],"");
    rig.Start(new(EntryIsland:EntryIsland.North));rig.Until(Phase.Moving);rig.Until(Phase.WaitingFate);rig.Step();
    Check(rig.Host.IslandCrystalTargets.Contains("沉没圣堂前") && !rig.Host.Commands.Contains("/bocchiillegal on"),"north preposition triggered early battle or wrong crystal");
    Check(Vector3.Distance(rig.Host.Game.Position,PotZones.North.NorthCenter)<3.5,"arrived at southern coordinates");
    rig.Host.Game=rig.Host.Game with {ActiveFates=[2072]};rig.Until(Phase.Fighting);
    Check(rig.Host.ObservedFate==2072,"wrong north handoff fate");
});
Test("native north fate overrides the opposite predicted side and ignores south events", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1346,ActiveFates=[]};
    rig.Host.Linker=new(true,"A",[new(2072,0,-1,false),new(2073,Rig.Unix-1600,Rig.Unix-1500,false)],"");
    rig.Start(new(EntryIsland:EntryIsland.North));rig.Until(Phase.WaitingFate);
    rig.Host.Game=rig.Host.Game with {ActiveFates=[1976,2073]};rig.Step();rig.Until(Phase.Fighting);
    Check(rig.Engine.Side==PotSide.South && rig.Host.ObservedFate==2073 && rig.Host.IslandCrystalTargets.Contains("浮游遗迹"),"did not reroute to actual northern-island event");
    Check(!rig.Host.IslandCrystalTargets.Contains("石塔水沼") && !rig.Host.Commands.Contains("/pdr ptp 石塔水沼"),"used south island transit");
});
Test("northern legacy routes are rejected before any operation", () =>
{
    var rig=new Rig();rig.Host.Game=rig.Host.Game with {Territory=1346};
    Check(!rig.Engine.Start(rig.Host.Game,new(EntryIsland:EntryIsland.North,Controller:TreasureController.Assistant),0) && rig.Host.Commands.Count==0,"allowed south legacy routes in north");
});
Test("north requires both northern pot flags and accepts them when enabled", () =>
{
    const string root="{\"AutomatorConfig\":{\"DoFates\":true,\"PreferPotFates\":true,\"FarmPotChests\":true,\"FarmRerollPotChests\":true,NORTHFLAGS}}";
    using var off=System.Text.Json.JsonDocument.Parse(root.Replace("NORTHFLAGS","\"DoNorthHornFate2072\":false,\"DoNorthHornFate2073\":true"));
    Check(!BocchiSettings.Validate(off.RootElement,TreasureController.Bocchi,out var error,EntryIsland.North) && error.Contains("2072"),"disabled north pot was accepted");
    using var on=System.Text.Json.JsonDocument.Parse(root.Replace("NORTHFLAGS","\"DoNorthHornFate2072\":true,\"DoNorthHornFate2073\":true"));
    Check(BocchiSettings.Validate(on.RootElement,TreasureController.Bocchi,out _,EntryIsland.North),"enabled north pots rejected");
});
Test("north completion and re-entry stay in the chosen northern duty", () =>
{
    var rig=Rig.ReadyForBocchi(new(EntryIsland:EntryIsland.North,MaxRounds:2));
    rig.Host.Farm=new(true,true,true);rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};NextTimer(rig,Rig.Unix+1500);rig.Until(Phase.ReentryDelay);
    Check(rig.Host.Commands.Contains("/pdr leaveduty") && rig.Engine.BocchiFarmsCompleted==1,"north completion did not exit");
    rig.Until(Phase.Fighting);
    Check(rig.Host.Commands.Count(c=>c=="/pdrfe ocn")==1 && !rig.Host.Commands.Contains("/pdrfe ocs") && rig.Host.ObservedFate==2072,"loop switched to south duty");
    rig.Host.Game=rig.Host.Game with {ActiveFates=[],HasTreasureStatus=true};rig.Until(Phase.BocchiTreasure);
    rig.Host.Farm=new(true,true,true);rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};rig.Until(Phase.Completed);
    Check(rig.Engine.RoundsCompleted==2 && rig.Host.ItemUses==0 && rig.Host.Interactions==0,"north round limit or ownership incorrect");
});
Test("northern log observation accepts only the armed northern pot", () =>
{
    using var file=new LogFixture();var observer=new BocchiFarmLog(file.Path);observer.Arm(2072,LogFixture.Time,out _);
    file.Append("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).");file.Append("Coffer farm for pot FATE 1976 finished: coffer opened.");
    Check(!observer.Poll().Started,"south lifecycle completed a north run");
    file.Append("Starting the coffer farm for pot FATE 2072 (WaitingForBuff).");file.Append("Coffer farm for pot FATE 2072 finished: coffer opened.");
    Check(observer.Poll() is {Started:true,Finished:true,Success:true},"north lifecycle not accepted");
});

Test("fixed cycle with zero retries drains Bocchi then waits in the same island without entering or leaving", () =>
{
    var rig=Rig.ReadyForBocchi(new(ReentryRetries:0));
    rig.Host.Linker=new(true,"A",[new(1976,Rig.Unix-2000,Rig.Unix-1900,false),new(1977,Rig.Unix,Rig.Unix+5,true)],"");
    rig.Host.Farm=new(true,true,true);rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};
    rig.Host.StopAck=false;rig.Until(Phase.SettlingRound);rig.Step(15);
    Check(rig.Engine.State==Phase.SettlingRound && rig.Engine.RoundsCompleted==0,"stay ignored the pending Bocchi stop");
    rig.Host.StopAck=true;rig.Until(Phase.Choosing);rig.Step(3);
    Check(rig.Engine.RoundsCompleted==1 && rig.Engine.Active && rig.Host.Game.Territory==1252,"did not continue in the same island");
    Check(!rig.Host.Commands.Contains("/pdr leaveduty") && !rig.Host.Commands.Any(c=>c.StartsWith("/pdrfe")),"fixed cycle with zero retries left or re-entered");
    Check(rig.Host.Commands.Count(c=>c=="/bocchiillegal on")==1,"stale Linker alive flag restarted the finished pot");
    rig.Step(1500);rig.Until(Phase.WaitingFate);rig.Step();rig.Until(Phase.WaitingFate);
    Check(rig.Engine.Side==PotSide.North,"did not preposition for the next pot in the same island");
    rig.Host.Game=rig.Host.Game with {ActiveFates=[1976]};rig.Until(Phase.Fighting);
    Check(rig.Host.ObservedFate==1976 && rig.Host.Commands.Count(c=>c=="/bocchiillegal on")==2,"second same-island handoff failed");
});
Test("fixed cycle with zero retries waits for fresh timer history instead of replaying an old prediction", () =>
{
    var rig=Rig.ReadyForBocchi(new(ReentryRetries:0));
    rig.Host.Linker=new(true,"A",[new(1976,0,-1,false),new(1977,Rig.Unix-2000,Rig.Unix-1900,false)],"");
    rig.Host.Farm=new(true,true,true);rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};rig.Until(Phase.EvaluatingWait);
    var moves=rig.Host.Moves.Count;rig.Step(15);
    Check(rig.Engine.State==Phase.EvaluatingWait && rig.Host.Moves.Count==moves,"replayed pre-completion history");
    rig.Host.Linker=new(false,"",[],"missing");rig.Step(15);
    Check(rig.Engine.State==Phase.EvaluatingWait,"missing next timer caused a guessed departure");
});
Test("stay round limit stops in the island and explicit exit still leaves", () =>
{
    var limited=Rig.ReadyForBocchi(new(ReentryRetries:0,MaxRounds:1));
    limited.Host.Farm=new(true,true,true);limited.Host.Game=limited.Host.Game with {HasTreasureStatus=false};limited.Until(Phase.Completed);
    Check(limited.Host.Game.Territory==1252 && !limited.Host.Commands.Contains("/pdr leaveduty"),"limit caused an unintended exit");
    var manual=Rig.ReadyForBocchi(new(ReentryRetries:0));manual.Engine.RequestExit();manual.Step(15);
    Check(manual.Engine.State==Phase.BocchiTreasure,"manual exit interrupted active treasure work");
    manual.Host.Farm=new(true,true,true);manual.Host.Game=manual.Host.Game with {HasTreasureStatus=false};manual.Until(Phase.Completed);
    Check(manual.Host.Game.Territory==1278 && manual.Host.Commands.Contains("/pdr leaveduty"),"explicit exit was ignored");
});
Test("north fixed cycle with zero retries preserves the northern zone for the next timer", () =>
{
    var rig=Rig.ReadyForBocchi(new(EntryIsland:EntryIsland.North,ReentryRetries:0));
    rig.Host.Linker=new(true,"A",[new(2072,Rig.Unix-2000,Rig.Unix-1900,false),new(2073,Rig.Unix,Rig.Unix+5,true)],"");
    rig.Host.Farm=new(true,true,true);rig.Host.Game=rig.Host.Game with {HasTreasureStatus=false};rig.Until(Phase.Choosing);rig.Step(3);
    Check(rig.Host.Game.Territory==1346 && !rig.Host.Commands.Contains("/pdr leaveduty") && rig.Engine.RoundsCompleted==1,"north stay left the island");
    rig.Host.Game=rig.Host.Game with {ActiveFates=[2072]};rig.Until(Phase.Fighting);
    Check(rig.Host.ObservedFate==2072,"north stay switched to southern pot tracking");
});
Test("unreachable pad diagnostics survive later hints and successful completion", () =>
{
    using var file=new LogFixture();var observer=new BocchiFarmLog(file.Path);observer.Arm(1976,LogFixture.Time,out _);
    file.Append("Starting the coffer farm for pot FATE 1976 (WaitingForBuff).");
    file.Append("Skipping pad <593, 39.622505, 34>: could not reach the pad.");
    file.Append("Hint North Far: 5 pads remain.");file.Append("Skipping pad <593, 39.622505, 34>: could not reach the pad.");
    file.Append("Coffer farm for pot FATE 1976 finished: coffer opened.");
    var result=observer.Poll();Check(result.Success && result.UnreachablePads==2 && result.LastUnreachable.Contains("593"),"lost route-stall evidence");
});

RunOptions Cycle(CompletionAction mode=CompletionAction.SingleWorldCycle,int retries=2,double threshold=600,EntryIsland island=EntryIsland.South) =>
    new(AfterPot:mode,ReentryRetries:retries,LongWaitSeconds:threshold,PrepositionSeconds:0,EntryIsland:island);
Rig FinishedCycle(RunOptions options)
{
    var r=Rig.ReadyForBocchi(options);
    r.Host.EntryFates=[];
    r.Host.Farm=new(Started:true,Finished:true,Success:true);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Until(Phase.EvaluatingWait);
    return r;
}
void NextTimer(Rig r,long expected,bool alive=false,string key="stable")
{
    var ids=r.Host.Game.Territory==1346 ? new uint[]{2072,2073} : [1976,1977];
    r.Host.Linker=new(true,key,[new(ids[0],expected-2000,expected-1900,false),new(ids[1],expected-1800,expected-1700,alive)],"timer");
}
Test("single cycle stays when remaining wait is below the user threshold",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+200);r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Engine.RoundsCompleted==1 && !r.Host.Commands.Contains("/pdr leaveduty"),"short wait exited or stopped");
});
Test("single cycle exhausts exactly the selected retry count and remains active",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+1500);
    for(var i=1;i<=2;i++)
    {
        r.Until(Phase.PreparingExit);
        Check(r.Engine.ReentriesAttempted==i,"wrong retry budget");
        r.Until(Phase.EvaluatingWait);
    }
    r.Until(Phase.Choosing);r.Step(20);
    Check(r.Engine.Active && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2 && r.Engine.RoundsCompleted==1,"budget stopped plugin or counted reentry as treasure");
});
Test("zero fixed-island retries keeps waiting rather than stopping",()=>
{
    var r=FinishedCycle(Cycle(retries:0));NextTimer(r,Rig.Unix+1500);r.Until(Phase.Choosing);
    Check(r.Engine.Active && !r.Host.Commands.Contains("/pdr leaveduty"),"zero budget exited or stopped");
});
Test("time spent reentering is not mistaken for a better island",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    r.Until(Phase.PreparingExit);
    Check(r.Engine.ReentriesAttempted==2,"elapsed travel time accepted as improvement");
});
Test("earlier absolute spawn accepts the improved island even above threshold",()=>
{
    var r=FinishedCycle(Cycle(threshold:100));NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    NextTimer(r,Rig.Unix+1200);r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Engine.CycleDetail.Contains("提前300秒") && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"actual improvement not accepted");
});
Test("missing Linker data never triggers speculative reentry",()=>
{
    var r=FinishedCycle(Cycle(CompletionAction.SingleWorldCycle));r.Step(65);
    Check(r.Engine.Active && r.Engine.State==Phase.EvaluatingWait && !r.Host.Commands.Contains("/pdr leaveduty"),"missing timer triggered travel");
});
Test("old or incomplete timer data cannot trigger adaptive exit",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix-10);r.Step(65);
    Check(r.Engine.Active && r.Engine.State==Phase.EvaluatingWait && !r.Host.Commands.Contains("/pdr leaveduty"),"expired timer used to exit");
    var s=FinishedCycle(Cycle());s.Host.Linker=new(true,"x",[new(1977,Rig.Unix,0,false)],"one row");s.Step(65);
    Check(s.Engine.State==Phase.EvaluatingWait && !s.Host.Commands.Contains("/pdr leaveduty"),"incomplete timer used to exit");
});
Test("reentry waits for ten seconds then a second stable Linker reading",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+1500);r.Step(9);
    Check(r.Engine.State==Phase.EvaluatingWait,"read island cache immediately");
    r.Step(1);Check(r.Engine.State==Phase.EvaluatingWait,"one sample triggered exit");
    r.Step(2);Check(r.Engine.State==Phase.PreparingExit,"stable valid timer ignored");
});
Test("changing Linker fingerprints do not authorize adaptive exit",()=>
{
    var r=FinishedCycle(Cycle());
    for(var i=0;i<70;i++){NextTimer(r,Rig.Unix+1500,key:i.ToString());r.Step();}
    Check(r.Engine.Active && !r.Host.Commands.Contains("/pdr leaveduty"),"unstable timer triggered travel");
});
Test("stale Linker alive flag does not hide a long wait",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+1500,alive:true);r.Until(Phase.PreparingExit);
    Check(r.Engine.ReentriesAttempted==1,"stale alive flag treated as current FATE");
});
Test("adaptive evaluation gives actual FATE priority over a long wait",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+1500);r.Host.Game=r.Host.Game with {ActiveFates=[1976]};r.Step();
    Check(r.Engine.State==Phase.Choosing && !r.Host.Commands.Contains("/pdr leaveduty"),"actual pot interrupted");
});
Test("a FATE appearing while preparing to leave cancels automatic reentry",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    r.Host.Game=r.Host.Game with {ActiveFates=[1976]};r.Step(5);
    Check(r.Engine.State==Phase.Choosing && !r.Host.Commands.Contains("/pdr leaveduty"),"new FATE abandoned");
});
Test("active first treasure and rerolls cannot enter adaptive evaluation",()=>
{
    var r=Rig.ReadyForBocchi(Cycle(CompletionAction.SingleWorldCycle,retries:0));
    r.Host.Farm=new(Started:true,Finished:true,Success:true);NextTimer(r,Rig.Unix+1500);
    for(var i=0;i<80;i++)r.Step();
    Check(r.Engine.State==Phase.BocchiTreasure && !r.Host.Commands.Contains("/pdr leaveduty"),"active treasure interrupted");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step(5);r.Step(4);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step();
    Check(r.Engine.State==Phase.BocchiTreasure,"transient buff loss ended reroll");
});
Test("late treasure status blocks an already prepared exit and renews quiet time",()=>
{
    var r=FinishedCycle(Cycle());NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step(5);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();
    Check(!r.Host.Commands.Contains("/pdr leaveduty"),"late treasure status did not renew wait");
    r.Step(10);Check(r.Host.Commands.Contains("/pdr leaveduty"),"did not resume after quiet interval");
});
Test("Bocchi stop acknowledgement and navigation idle are required before evaluation",()=>
{
    var r=Rig.ReadyForBocchi(Cycle());
    r.Host.Farm=new(Started:true,Finished:true,Success:true);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Host.StopAck=false;r.Until(Phase.SettlingRound);r.Step(20);
    Check(r.Engine.State==Phase.SettlingRound,"evaluated before Bocchi stopped");
    r.Host.StopAck=true;r.Host.NavBusy=true;r.Step();
    Check(r.Engine.State==Phase.SettlingRound,"evaluated while navigation busy");
    r.Host.NavBusy=false;r.Until(Phase.EvaluatingWait);
});
Test("north fixed-island retries reenter north and retain active loop",()=>
{
    var r=FinishedCycle(Cycle(retries:1,island:EntryIsland.North));NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Host.Commands.Contains("/pdrfe ocn") && !r.Host.Commands.Contains("/pdrfe ocs"),"north cycle entered south or stopped");
});
Test("adaptive retry exhaustion ignores the old wait timeout",()=>
{
    var r=FinishedCycle(Cycle(retries:0));NextTimer(r,Rig.Unix+1500);r.Until(Phase.Choosing);r.Step(121);
    Check(r.Engine.Active,"retry fallback stopped at legacy timeout");
});
Test("manual finish request stays queued while delegated treasure remains active",()=>
{
    var r=Rig.ReadyForBocchi(Cycle());r.Engine.RequestExit();r.Step(30);
    Check(r.Engine.State==Phase.BocchiTreasure && !r.Host.Commands.Contains("/pdr leaveduty"),"manual queued request cut treasure short");
});
Test("invalid adaptive settings and unmigrated legacy value issue no commands",()=>
{
    foreach(var options in new[]{Cycle(retries:-1),Cycle(retries:101),Cycle(threshold:double.NaN),Cycle(threshold:7201),
        Cycle((CompletionAction)4)})
    {
        var r=new Rig();Check(!r.Engine.Start(r.Host.Game,options,0) && r.Host.Commands.Count==0,"invalid cycle configuration accepted");
    }
});
Test("explicit completed-round limit still ends in island before adaptive retries",()=>
{
    var r=Rig.ReadyForBocchi(Cycle() with {MaxRounds=1});
    r.Host.Farm=new(Started:true,Finished:true,Success:true);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Until(Phase.Completed);
    Check(r.Engine.RoundsCompleted==1 && !r.Host.Commands.Contains("/pdr leaveduty"),"round limit did adaptive travel");
});
Test("manual exit during adaptive evaluation does not double count completed treasure",()=>
{
    var r=FinishedCycle(Cycle());r.Engine.RequestExit();r.Until(Phase.Completed);
    Check(r.Engine.RoundsCompleted==1,"manual exit counted same treasure twice");
});
Test("retry allowance resets after the next completed treasure without stopping",()=>
{
    var r=FinishedCycle(Cycle(retries:1));NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.Fighting);
    r.Host.Farm=new(Started:true);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.BocchiTreasure);
    r.Host.Farm=new(Started:true,Finished:true,Success:true);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Until(Phase.EvaluatingWait);
    NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    Check(r.Engine.RoundsCompleted==2 && r.Engine.ReentriesAttempted==1 && r.Engine.Active,"retry allowance did not renew for new treasure");
});
Rig FirstCycle(RunOptions options,uint territory=1278)
{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=territory,ActiveFates=[]};
    r.Host.EntryFates=[];
    r.Start(options);r.Until(Phase.EvaluatingWait);return r;
}
Test("migrated travel settings retry the chosen island and stay there after exhaustion",()=>
{
    foreach (var island in new[]{EntryIsland.North,EntryIsland.South})
    {
        var config = new Configuration { Version=6, AfterPot=(CompletionAction)4, EntryIsland=island, ReentryRetries=1 };
        Check(config.Upgrade(),"legacy configuration skipped");
        var r=FirstCycle(config.Options());
        NextTimer(r,Rig.Unix+1500);
        r.Until(Phase.PreparingExit);
        r.Until(Phase.EvaluatingWait);
        NextTimer(r,Rig.Unix+1500);
        r.Until(Phase.Choosing);
        r.Step(20);
        var entry=island==EntryIsland.North ? "/pdrfe ocn" : "/pdrfe ocs";
        Check(r.Engine.Active && r.Engine.RunningIsland==island && r.Engine.RoundsCompleted==0 &&
            r.Host.Commands.Where(c=>c.StartsWith("/pdrfe ")).SequenceEqual(new[]{entry,entry}) &&
            r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1 && r.Host.Travels.Count==0 &&
            !r.Host.Commands.Any(c=>c.StartsWith("/pdr worldtravel")), "legacy mode left the chosen island route");
    }
});
Test("first village entry evaluates the long wait before fighting any pot",()=>
{
    var r=FirstCycle(Cycle(threshold:1200,retries:4));NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);r.Until(Phase.Leaving);
    Check(r.Engine.RoundsCompleted==0 && r.Engine.ReentriesAttempted==1 && r.Host.Commands.Contains("/pdr leaveduty") &&
        !r.Host.Commands.Contains("/bocchiillegal on") && r.Host.ItemUses==0 && r.Host.Interactions==0,"initial entry skipped threshold or counted treasure");
});
Test("first north entry evaluates its own northern timers",()=>
{
    var r=FirstCycle(Cycle(island:EntryIsland.North));NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    Check(r.Host.Commands.Contains("/pdrfe ocn") && !r.Host.Commands.Contains("/pdrfe ocs") && r.Engine.RoundsCompleted==0,"first north entry skipped timer or wrong island");
});
Test("starting inside an island also applies the first wait assessment",()=>
{
    var r=FirstCycle(Cycle(),territory:1252);NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    Check(!r.Host.Commands.Any(c=>c.StartsWith("/pdrfe ")) && r.Host.Travels.Count==0 && r.Engine.RoundsCompleted==0,"in-island startup bypassed threshold");
});
Test("world startup assesses the wait after city village and entry are verified",()=>
{
    var r=FirstCycle(Cycle(),territory:129);NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    Check(r.Host.Travels.SequenceEqual(new[]{"city","village"}) && r.Host.Commands.Contains("/pdrfe ocs"),"world startup skipped verified travel or assessment");
});
Test("short wait on first entry keeps the current island without a retry",()=>
{
    var r=FirstCycle(Cycle());NextTimer(r,Rig.Unix+200);r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Engine.RoundsCompleted==0 && r.Engine.ReentriesAttempted==0 &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"short first wait left or counted a round");
});
Test("initial long wait retries remain finite across reentries without a completed pot",()=>
{
    var r=FirstCycle(Cycle(retries:2));NextTimer(r,Rig.Unix+1500);
    for(var i=1;i<=2;i++){r.Until(Phase.PreparingExit);Check(r.Engine.ReentriesAttempted==i,"arrival reset initial retry allowance");r.Until(Phase.EvaluatingWait);}
    r.Until(Phase.Choosing);r.Step(20);
    Check(r.Engine.Active && r.Engine.RoundsCompleted==0 && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,"first retry exhaustion stopped or became unbounded");
});
Test("zero first-entry retry budget leaves the plugin running in the island",()=>
{
    var r=FirstCycle(Cycle(retries:0));NextTimer(r,Rig.Unix+1500);r.Until(Phase.Choosing);r.Step(90);
    Check(r.Engine.Active && r.Engine.RoundsCompleted==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"zero initial allowance stopped or exited");
});
Test("an already running actual pot wins over initial long-wait assessment",()=>
{
    var r=FirstCycle(Cycle());NextTimer(r,Rig.Unix+1500);r.Host.Game=r.Host.Game with {ActiveFates=[1976]};r.Until(Phase.Fighting);
    Check(!r.Host.Commands.Contains("/pdr leaveduty") && r.Host.ObservedFate==1976,"first-entry live event ignored");
});
Test("first assessment cannot leave while new treasure status is present",()=>
{
    var r=FirstCycle(Cycle());NextTimer(r,Rig.Unix+1500);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step(65);
    Check(r.Engine.State==Phase.EvaluatingWait && !r.Host.Commands.Contains("/pdr leaveduty"),"late startup treasure interrupted");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step(9);
    Check(r.Engine.State==Phase.EvaluatingWait,"did not renew quiet time after treasure");
    r.Step(1);r.Step(2);Check(r.Engine.State==Phase.PreparingExit,"did not resume assessment after stable timer");
});
Test("missing timers on first entry never authorize automatic exit",()=>
{
    var r=FirstCycle(Cycle(CompletionAction.SingleWorldCycle,retries:0));r.Step(65);r.Step();
    Check(r.Engine.Active && !r.Host.Commands.Contains("/pdr leaveduty"),"initial missing timer caused travel");
});
Test("first assessment still requires time for new-zone cache and stable repeated data",()=>
{
    var r=FirstCycle(Cycle());NextTimer(r,Rig.Unix+1500);r.Step(9);Check(r.Engine.State==Phase.EvaluatingWait,"used cache immediately");
    r.Step(1);Check(r.Engine.State==Phase.EvaluatingWait,"accepted a single first reading");
    r.Step(2);Check(r.Engine.State==Phase.PreparingExit,"stable first reading not assessed");
});
Test("manual cancel during the first assessment exits without a fictitious completed round",()=>
{
    var r=FirstCycle(Cycle());r.Engine.RequestExit();r.Until(Phase.Completed);
    Check(r.Engine.RoundsCompleted==0 && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"cancelled startup counted a treasure");
});
Rig ApproachingPot(EntryIsland island=EntryIsland.South)
{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=island==EntryIsland.North?1346u:1252u,ActiveFates=island==EntryIsland.North?[2072]:[1977]};
    r.Start(Cycle(island:island));r.Until(Phase.WaitingFate);
    r.Host.AutoArrive=false;r.Until(Phase.Moving);r.Host.NavBusy=true;return r;
}
Test("pot completed en route cancels old navigation and reassesses without counting treasure",()=>
{
    var r=ApproachingPot();var stops=r.Host.NavStops;r.Host.Game=r.Host.Game with {ActiveFates=[]};
    r.Step();r.Step(3);
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.Active && r.Host.NavStops==stops+1 &&
        r.Engine.RoundsCompleted==0 && !r.Host.Commands.Contains("/bocchiillegal on") && !r.Host.Commands.Contains("/pdr leaveduty"),"missed pot faulted or kept navigating");
    r.Host.NavBusy=false;NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    Check(r.Engine.RoundsCompleted==0,"missed pot counted as a reward");
});
Test("northern FATE completed en route also returns to northern timer evaluation",()=>
{
    var r=ApproachingPot(EntryIsland.North);r.Host.Game=r.Host.Game with {ActiveFates=[]};r.Step();r.Step(3);
    r.Host.NavBusy=false;NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    Check(r.Engine.Active && r.Engine.RoundsCompleted==0 && r.Host.Notices.Any(n=>n.Contains("2072") && n.Contains("途中")),"north event miss not handled");
});
Test("brief FATE disappearance while travelling does not discard the active target",()=>
{
    var r=ApproachingPot();var stops=r.Host.NavStops;
    r.Host.Game=r.Host.Game with {ActiveFates=[]};r.Step();r.Step();
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Step();r.Step(5);
    Check(r.Engine.State==Phase.Moving && r.Host.NavStops==stops,"brief event-table gap cancelled live event");
});
Test("predicted preposition is never mistaken for an expired actual FATE",()=>
{
    var r=FirstCycle(Cycle() with {PrepositionSeconds=300});NextTimer(r,Rig.Unix+200);r.Until(Phase.WaitingFate);r.Step();r.Until(Phase.WaitingFate);r.Step(30);
    Check(r.Engine.State==Phase.WaitingFate && r.Engine.Active && !r.Host.Commands.Contains("/pdr leaveduty") &&
        !r.Host.Notices.Any(n=>n.Contains("途中罐子FATE")),"unspawned prediction considered missed");
});
Test("FATE appearance then disappearance during preposition is remembered",()=>
{
    var r=FirstCycle(Cycle() with {PrepositionSeconds=300});NextTimer(r,Rig.Unix+200);r.Until(Phase.WaitingFate);r.Host.AutoArrive=false;r.Until(Phase.Moving);r.Host.NavBusy=true;
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Step();
    r.Host.Game=r.Host.Game with {ActiveFates=[]};r.Step();r.Step(3);
    Check(r.Engine.State==Phase.EvaluatingWait,"event observed during approach was forgotten");
});
Test("treasure status blocks missed-event reentry even before combat handoff",()=>
{
    var r=ApproachingPot();var stops=r.Host.NavStops;r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Step();r.Step(20);
    Check(r.Engine.State==Phase.Moving && r.Host.NavStops==stops && !r.Host.Commands.Contains("/pdr leaveduty"),"reward state interrupted as a missed event");
});
Test("combat and casting defer the missed-event reassessment",()=>
{
    foreach(var combat in new[]{true,false})
    {
        var r=ApproachingPot();r.Host.Game=r.Host.Game with {ActiveFates=[],InCombat=combat,Casting=!combat};
        r.Step();r.Step(5);Check(r.Engine.State==Phase.Moving,"busy character abandoned approach");
        r.Host.Game=r.Host.Game with {InCombat=false,Casting=false};r.Step();
        Check(r.Engine.State==Phase.EvaluatingWait,"idle character did not reassess expired event");
    }
});
Test("FATE completed during island teleport is reassessed after confirmed arrival",()=>
{
    var r=new Rig();r.Start(Cycle());r.Until(Phase.Teleporting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],Casting=true};r.Step();r.Step(4);
    Check(r.Engine.State==Phase.Teleporting,"cancelled an in-flight teleport");
    r.Host.Game=r.Host.Game with {Casting=false};r.Step();r.Step();
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.Active,"did not reassess after teleport ended");
});
Test("missed FATE after battle handoff remains under the treasure completion flow",()=>
{
    var r=Rig.ReadyForBocchi(Cycle());r.Step(8);
    Check(r.Engine.State==Phase.BocchiTreasure && !r.Host.Notices.Any(n=>n.Contains("途中罐子FATE")) &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"participated event completion treated as missed");
});
Test("a newly active opposite pot redirects instead of triggering missed-event reentry",()=>
{
    var r=ApproachingPot();r.Host.Game=r.Host.Game with {ActiveFates=[1976]};r.Host.NavBusy=false;r.Step();
    Check(r.Engine.Side==PotSide.North && r.Engine.State==Phase.Teleporting && !r.Host.Notices.Any(n=>n.Contains("途中罐子FATE")),"opposite active pot discarded");
});
Test("a missed event does not reset an exhausted initial retry allowance",()=>
{
    var r=FirstCycle(Cycle(retries:1));NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.WaitingFate);
    r.Host.AutoArrive=false;r.Until(Phase.Moving);r.Host.NavBusy=true;
    r.Host.Game=r.Host.Game with {ActiveFates=[]};r.Step();r.Step(3);Check(r.Engine.State==Phase.EvaluatingWait,"miss not reassessed");
    r.Host.NavBusy=false;NextTimer(r,Rig.Unix+1600);r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Engine.ReentriesAttempted==1 && r.Engine.RoundsCompleted==0 &&
        r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"miss gave unlimited additional retries");
});
Test("an externally running Bocchi blocks missed-event navigation takeover",()=>
{
    var r=ApproachingPot();var stops=r.Host.NavStops;r.Host.Game=r.Host.Game with {ActiveFates=[]};r.Host.AutoRuntimeEnabled=true;
    r.Step();r.Step(10);
    Check(r.Engine.State==Phase.Moving && r.Host.NavStops==stops && !r.Host.Commands.Contains("/pdr leaveduty"),"external Bocchi navigation was interrupted");
    r.Host.AutoRuntimeEnabled=false;r.Step();Check(r.Engine.State==Phase.EvaluatingWait,"did not reassess after external owner stopped");
});
Test("DR island ID parser accepts localized decimal IDs and rejects unknown or malformed values",()=>
{
    Check(DrIslandId.Parse("副本 ID: 123456")==123456 && DrIslandId.Parse("Server ID: 4294967295")==uint.MaxValue &&
        DrIslandId.Parse("副本 ID： 123")==123,"valid localized ID rejected");
    foreach(var value in new string?[]{null,"","副本 ID: 0","123","副本 ID: -1","副本 ID: 4294967296","副本 ID: 12 / 13","副本 ID: 12x",new string('1',101)})
        Check(DrIslandId.Parse(value)==0,"malformed ID accepted");
});
Test("first confirmed island is counted once only after arrival and stable readings",()=>
{
    var v=new IslandVisits();v.Reset(0);v.BeginArrival(0);
    Check(!v.Observe(1346,100,0) && v.Current==null,"read stale ID on entry");
    Check(!v.Observe(1346,100,9),"ignored arrival settling time");
    Check(v.Observe(1346,100,10) && v.Returns==0 && v.SameAsPrevious==null,"first visit counted as reentry");
    for(var t=11;t<40;t++) Check(!v.Observe(1346,100,t) && v.Returns==0,"framework polls inflated entries");
});
void ConfirmVisit(IslandVisits visits,uint id,double now,uint territory=1346)
{
    visits.BeginArrival(now);visits.Observe(territory,id,now);
    Check(visits.Observe(territory,id,now+10),"visit did not confirm");
}
Test("returning to the same island increments the current island count",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);v.Leave();ConfirmVisit(v,100,20);
    Check(v.Returns==1 && v.SameAsPrevious==true && v.Comparison.Contains("同一岛"),"same island not identified");
    v.Leave();ConfirmVisit(v,100,40);Check(v.Returns==2,"second same-island return lost");
});
Test("a different island starts at zero and returning to an earlier island restores its count",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);v.Leave();ConfirmVisit(v,200,20);
    Check(v.Returns==0 && v.SameAsPrevious==false,"new island inherited old count");
    v.Leave();ConfirmVisit(v,100,40);
    Check(v.Returns==1 && v.SameAsPrevious==false && v.Comparison.Contains("此前"),"known earlier island not recognized");
    v.Leave();ConfirmVisit(v,200,60);Check(v.Returns==1,"second island's own count lost");
});
Test("merged pool separates north and south instances with the same ID",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);
    v.Leave();ConfirmVisit(v,100,20);
    Check(v.Returns==1 && v.SameAsPrevious==true,"same instance lost its reentry count");
    v.Leave();ConfirmVisit(v,100,40,territory:1252);
    Check(v.Returns==0 && v.SameAsPrevious==false,"north and south shared an island identity");
});
Test("new treasure search clears per-island returns without counting the current stay again",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);v.Leave();ConfirmVisit(v,100,20);
    v.BeginSearch();Check(v.Returns==0,"completed treasure did not reset same-island count");
    v.Observe(1346,100,35);Check(v.Returns==0,"same stay counted again after reset");
    v.Leave();ConfirmVisit(v,100,40);Check(v.Returns==1,"return after search reset not counted");
});
Test("unknown ID is never counted or claimed to match the old island",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);v.Leave();v.BeginArrival(20);
    v.Observe(1346,0,20);v.Observe(1346,0,50);
    Check(v.Current==null && v.SameAsPrevious==null && v.Detail.Contains("未知"),"unknown ID guessed as old island");
    v.Leave();ConfirmVisit(v,100,60);
    Check(v.Returns==1 && v.SameAsPrevious==null,"unknown stay fabricated an additional entry or comparison");
});
Test("late DR ID refresh must stabilize before counting the new arrival",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);v.Leave();v.BeginArrival(20);
    v.Observe(1346,100,20);v.Observe(1346,200,29);
    Check(!v.Observe(1346,200,30),"accepted only one second of new data");
    Check(v.Observe(1346,200,31) && v.Returns==0 && v.SameAsPrevious==false,"late updated island counted incorrectly");
});
Test("ID changes inside one visit cannot fabricate a new physical entry",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);
    v.Observe(1346,200,20);v.Observe(1346,200,23);
    Check(v.Current==null && v.Detail.Contains("发生变化"),"mid-visit change fabricated entry");
    v.Observe(1346,100,25);v.Observe(1346,100,28);
    Check(v.Current?.Id==100 && v.Returns==0,"restoring stable data increased count");
});
Test("brief unavailable DR data does not create another visit when restored",()=>
{
    var v=new IslandVisits();v.Reset(0);ConfirmVisit(v,100,0);
    v.Observe(1346,0,20);v.Observe(1346,100,21);v.Observe(1346,100,24);
    Check(v.Current?.Id==100 && v.Returns==0,"DR data gap counted as reentry");
});
Test("per-island DR counters and finite retry allowance are displayed separately",()=>
{
    var r=FirstCycle(Cycle(retries:2));r.Host.Game=r.Host.Game with {ZoneServerId=100};NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);
    Check(r.Engine.CurrentIslandId==100 && r.Engine.CurrentIslandReentries==0 && r.Engine.ReentriesAttempted==1,"first island counters wrong");
    r.Until(Phase.EvaluatingWait);r.Until(Phase.PreparingExit);
    Check(r.Engine.CurrentIslandId==100 && r.Engine.CurrentIslandReentries==1 && r.Engine.CycleDetail.Contains("本岛已重进1次") &&
        r.Engine.CycleDetail.Contains("本轮找岛重试1/2次") && !r.Engine.CycleDetail.Contains("本服已重进"),"same-island counter not distinct from budget");
    r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Engine.CurrentIslandReentries==2 && r.Engine.ReentriesAttempted==2,"same-island exhaustion stopped or lost count");
});
Test("new DR island IDs do not reset or expand the retry allowance",()=>
{
    var r=FirstCycle(Cycle(retries:2));r.Host.Game=r.Host.Game with {ZoneServerId=100};NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);r.Host.Game=r.Host.Game with {ZoneServerId=200};
    r.Until(Phase.PreparingExit);
    Check(r.Engine.CurrentIslandId==200 && r.Engine.CurrentIslandReentries==0 && r.Engine.ReentriesAttempted==2,"new island reset total budget");
    r.Until(Phase.EvaluatingWait);r.Host.Game=r.Host.Game with {ZoneServerId=300};r.Until(Phase.Choosing);
    Check(r.Engine.CurrentIslandId==300 && r.Engine.CurrentIslandReentries==0 && r.Engine.ReentriesAttempted==2 &&
        r.Engine.Active && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,"different islands allowed endless reentries");
});
Test("full Bocchi treasure completion and cleanup reset island and search counters",()=>
{
    var r=FirstCycle(Cycle(retries:1));r.Host.Game=r.Host.Game with {ZoneServerId=100};NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    Check(r.Engine.CurrentIslandReentries==1 && r.Engine.ReentriesAttempted==1,"setup did not return to same island");
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.Fighting);
    r.Host.Farm=new(Started:true);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.BocchiTreasure);
    r.Host.Farm=new(Started:true,Finished:true,Success:true);r.Step(15);
    Check(r.Engine.CurrentIslandReentries==1 && r.Engine.ReentriesAttempted==1,"active treasure prematurely reset counters");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Host.StopAck=false;r.Until(Phase.SettlingRound);r.Step(10);
    Check(r.Engine.CurrentIslandReentries==1,"missing stop acknowledgement reset counters");
    r.Host.StopAck=true;r.Until(Phase.EvaluatingWait);
    Check(r.Engine.RoundsCompleted==1 && r.Engine.CurrentIslandReentries==0 && r.Engine.ReentriesAttempted==0,"fully completed treasure did not reset both counters");
});
Test("DR island data cannot authorize travel when Linker has no valid wait estimate",()=>
{
    var r=FirstCycle(Cycle(CompletionAction.SingleWorldCycle,retries:0));r.Host.Game=r.Host.Game with {ZoneServerId=100};
    r.Step(10);r.Step(3);r.Step(50);
    Check(r.Engine.CurrentIslandId==100 && r.Engine.Active && !r.Host.Commands.Contains("/pdr leaveduty"),"ID was misused as a spawn timer");
});
Test("ID refresh during a live treasure never stops Bocchi or initiates reentry",()=>
{
    var r=Rig.ReadyForBocchi(Cycle());r.Host.Game=r.Host.Game with {ZoneServerId=100};r.Step(10);r.Step(3);
    var commands=r.Host.Commands.Count;r.Host.Game=r.Host.Game with {ZoneServerId=200};r.Step(5);r.Step(3);
    Check(r.Engine.State==Phase.BocchiTreasure && r.Host.Commands.Count==commands && !r.Host.Commands.Contains("/pdr leaveduty"),"ID change interrupted live treasure");
});
RunOptions Dual(int retries=0,EntryIsland first=EntryIsland.North,double threshold=100) =>
    Cycle(CompletionAction.SingleWorldDualIsland,retries,threshold,first);
Rig DualFirst(int retries=0,long expectedOffset=1000,int extra=2)
{
    var r=FirstCycle(Dual(retries) with {ComparisonRetries=extra});
    r.Host.Game=r.Host.Game with {ZoneServerId=100};NextTimer(r,Rig.Unix+expectedOffset);return r;
}
Rig DualSouth(int retries=0,long northOffset=1000,long southOffset=1500,int extra=2)
{
    var r=DualFirst(retries,northOffset,extra);
    for(var i=0;i<=retries;i++){r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);}
    Check(r.Engine.RunningIsland==EntryIsland.South,"did not switch from exhausted north to south");
    r.Host.Game=r.Host.Game with {ZoneServerId=200};NextTimer(r,Rig.Unix+southOffset);return r;
}
Test("dual search caches physical islands without conflating north and south",()=>{
    var s=new DualIslandSearch();s.Observe(new(1346,100),2000,1000);
    s.Observe(new(1252,100),2200,1010);
    Check(s.Latest(1346,1100)?.ExpectedSpawn==2000 && s.Latest(1252,1100)?.ExpectedSpawn==2200,
        "identity collision");
});
Test("dual search absolute timestamps account for travel without moving the spawn",()=>{
    var s=new DualIslandSearch();s.Observe(new(1346,100),2000,1000);
    Check(s.Latest(1346,1300)?.ExpectedSpawn-1300==700,"travel time not deducted once");
    Check(s.Latest(1346,1500)?.ExpectedSpawn==2000,"spawn shifted as time passed");
});
Test("dual search selects latest accessible region evidence instead of an older better instance",()=>{
    var s=new DualIslandSearch();s.Observe(new(1346,100),1600,1000);s.Observe(new(1346,200),2100,1100);
    Check(s.EarlierOther(1252,2000,1200)==null && s.Latest(1346,1200)?.Island.Id==200,"ranked an older unselectable island");
});
Test("dual search expired predictions are discarded without guessing another thirty minutes",()=>{
    var s=new DualIslandSearch();s.Observe(new(1346,100),1200,1000);
    Check(s.Latest(1346,1200)==null && s.EarlierOther(1252,3000,1300)==null,"rolled an expired prediction forward");
});
Test("dual search budgets are independent and reset after a complete search",()=>{
    var s=new DualIslandSearch();s.CountRetry(1346);s.CountRetry(1346);s.CountRetry(1252);s.Exhaust(1346);
    Check(s.RetryCount(1346)==2 && s.RetryCount(1252)==1 && s.Exhausted(1346) && !s.Exhausted(1252),"budgets conflated");
    s.BeginComparison(new(new(1346,100),2000,1000));s.CountComparisonRetry();s.BeginSearch();
    Check(s.RetryCount(1346)==0 && s.RetryCount(1252)==0 && !s.Exhausted(1346) && s.ComparisonTarget==null && s.ComparisonAttempts==0,"search reset incomplete");
});
Test("dual search includes measured transfer and timer-settling time before choosing a return",()=>{
    var s=new DualIslandSearch();s.BeginTransfer(10);s.Arrived(70);
    Check(s.TransferSeconds==72,"measured transfer time lost");
    s.Observe(new(1346,100),1100,1000);
    Check(s.EarlierOther(1252,1400,1029)==null,"chose a prediction expiring before arrival");
    Check(s.EarlierOther(1252,1400,1020)!=null,"usable earlier prediction rejected");
});
Test("dual search unknown latest identity invalidates comparison without erasing another region",()=>{
    var s=new DualIslandSearch();s.Observe(new(1346,100),1800,1000);s.Observe(new(1252,200),1900,1000);
    s.ForgetLatest(1346);
    Check(s.Latest(1346,1100)==null && s.Latest(1252,1100)!=null,"unknown ID reused or cleared wrong island");
});
Test("dual search rejects zero identities and clock-regressed observations",()=>{
    var s=new DualIslandSearch();s.Observe(new(1346,0),2000,1000);
    Check(s.Latest(1346,1100)==null,"zero ID cached");
    s.Observe(new(1346,100),2000,1200);
    Check(s.Latest(1346,1100)==null,"future observation trusted");
});
Test("dual mode uses the current island when started inside the opposite preferred region",()=>{
    var r=FirstCycle(Dual(first:EntryIsland.South),territory:1346);r.Host.Game=r.Host.Game with {ZoneServerId=100};
    NextTimer(r,Rig.Unix+50);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.North && !r.Host.Commands.Any(c=>c.StartsWith("/pdrfe ")),"in-island startup rejected or forced another island");
});
Test("dual mode preserves the numeric values of existing cycle settings",()=>{
    Check((int)CompletionAction.SingleWorldCycle==3 && !Enum.IsDefined((CompletionAction)4) &&
        (int)CompletionAction.SingleWorldDualIsland==5,"saved cycle values changed");
});
Test("dual mode cannot start with assistant south-only routes",()=>{
    var r=new Rig();
    Check(!r.Engine.Start(r.Host.Game,Dual() with {Controller=TreasureController.Assistant},0),"south-only route controller allowed");
    Check(r.Host.Commands.Count==0,"invalid dual start sent commands");
});
Test("dual mode zero retries tries both regions and keeps the earlier current island running",()=>{
    var r=DualSouth(northOffset:1500,southOffset:1000);r.Until(Phase.Choosing);r.Step(10);
    Check(r.Engine.Active && r.Engine.RunningIsland==EntryIsland.South && r.Engine.RoundsCompleted==0 &&
        r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1 && r.Host.Travels.Count==0,
        "zero-retry dual mode stopped or repeated regions");
    Check(r.Engine.DualIslandDetail.Contains("100") && r.Engine.DualIslandDetail.Contains("200"),"two ID timer records not displayed");
});
Test("dual mode north and south each receive exactly the configured retry count",()=>{
    var r=DualSouth(retries:1);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2 && r.Engine.ReentriesAttempted==0,"north retry missing or carried into south");
    r.Until(Phase.PreparingExit);Check(r.Engine.ReentriesAttempted==1,"south did not get its own retry");
    r.Until(Phase.EvaluatingWait);r.Until(Phase.PreparingExit);
    r.Until(Phase.EvaluatingWait);NextTimer(r,Rig.Unix+1000);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.North && r.Engine.ReentriesAttempted==1 &&
        r.Host.Commands.Count(c=>c=="/pdr leaveduty")==4 && r.Engine.RoundsCompleted==0 && r.Engine.Active,"comparison return reset budget or counted a pot");
    Check(r.Host.Travels.Count==0,"dual mode left the village route");
});
Rig ComparisonReturn(int extra=2,uint actualId=300,long offset=1700,long target=1000)
{
    var r=DualSouth(northOffset:target,extra:extra);
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    r.Host.Game=r.Host.Game with {ZoneServerId=actualId};
    NextTimer(r,Rig.Unix+offset);
    return r;
}
Test("worse comparison arrivals retry only the selected region with a finite extra budget",()=>{
    var r=ComparisonReturn();
    for(int count=1;count<=2;count++)
    {
        r.Until(Phase.PreparingExit);
        Check(r.Engine.ReentriesAttempted==0 && r.Engine.CycleDetail.Contains($"额外重试{count}/2"),"wrong allowance");
        r.Until(Phase.EvaluatingWait);
        r.Host.Game=r.Host.Game with {ZoneServerId=(uint)(300+count)};
        NextTimer(r,Rig.Unix+1700);
    }
    r.Until(Phase.Choosing);r.Step(45);
    Check(r.Engine.Active && r.Engine.RoundsCompleted==0 && r.Engine.RunningIsland==EntryIsland.North &&
        r.Host.Commands.Count(c=>c=="/pdrfe ocn")==4 && r.Host.Commands.Count(c=>c=="/pdrfe ocs")==1 &&
        r.Host.Commands.Count(c=>c=="/pdr leaveduty")==4,"extra reentries changed region, stopped or exceeded limit");
    r.Host.Game=r.Host.Game with {ActiveFates=[2072]};r.Until(Phase.Fighting);
    r.Host.Farm=new(Started:true);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.BocchiTreasure);
    r.Host.Farm=new(true,true,true);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Until(Phase.EvaluatingWait);
    Check(r.Engine.RoundsCompleted==1 && r.Engine.DualIslandDetail.Contains("额外重试0/2"),"extra allowance not reset after treasure");
});
Test("south return spends only extra attempts after both regular allowances are exhausted",()=>{
    var r=FirstCycle(Dual(retries:1,first:EntryIsland.South) with {ComparisonRetries=1});
    foreach(var (id,offset) in new[]{(10u,1000),(10u,1000),(20u,1500),(20u,1500),(30u,1600)})
    {
        r.Host.Game=r.Host.Game with {ZoneServerId=id};NextTimer(r,Rig.Unix+offset);
        r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    }
    r.Host.Game=r.Host.Game with {ZoneServerId=40};NextTimer(r,Rig.Unix+1700);
    r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Engine.RunningIsland==EntryIsland.South && r.Engine.RoundsCompleted==0 &&
        r.Engine.DualIslandDetail.Contains("北岛：重试1/1") && r.Engine.DualIslandDetail.Contains("南岛：重试1/1") &&
        r.Engine.DualIslandDetail.Contains("额外重试1/1") && r.Host.Commands.Count(c=>c=="/pdrfe ocs")==4 &&
        r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2,"south return changed ordinary counters or exceeded the extra allowance");
});
Test("same original ID, unknown ID, equal or earlier forecast keep the return",()=>{
    foreach(var r in new[]{ComparisonReturn(actualId:100),ComparisonReturn(actualId:0),
        ComparisonReturn(offset:1000),ComparisonReturn(offset:900)})
    {
        r.Until(Phase.Choosing);
        Check(r.Engine.Active && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,"unexpected extra retry");
    }
});
Test("expired comparison data and short remaining waits do not trigger a retry",()=>{
    var expired=ComparisonReturn();expired.Step(1001);expired.Until(Phase.Choosing);
    var shortWait=ComparisonReturn(offset:1050);shortWait.Step(960);shortWait.Until(Phase.Choosing);
    foreach(var r in new[]{expired,shortWait})
        Check(r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,"expired record or short wait caused travel");
});
Test("an improved extra arrival ends retries without switching back",()=>{
    var r=ComparisonReturn(extra:4);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    r.Host.Game=r.Host.Game with {ZoneServerId=400};NextTimer(r,Rig.Unix+900);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.North && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==3,"better arrival discarded");
});
Test("a queued extra attempt respects treasure protection and a live pot cancels departure",()=>{
    var r=ComparisonReturn();r.Until(Phase.PreparingExit);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step(12);
    Check(r.Engine.State==Phase.PreparingExit && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,"treasure interrupted");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false,ActiveFates=[2072]};r.Until(Phase.Fighting);
    Check(r.Host.ObservedFate==2072 && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,"live pot lost to retry");
});
Test("zero extra retries keeps the current instance even on a worse return",()=>{
    var r=DualSouth(extra:0);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    r.Host.Game=r.Host.Game with {ZoneServerId=300};NextTimer(r,Rig.Unix+1700);r.Until(Phase.Choosing);r.Step(20);
    Check(r.Engine.RunningIsland==EntryIsland.North && r.Engine.CurrentIslandId==300 && r.Engine.Active &&
        r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2 && r.Engine.CycleDetail.Contains("不再往返"),"different return instance caused ping-pong");
});
Test("dual mode does not return to an expired prediction",()=>{
    var r=DualSouth(northOffset:150,southOffset:1500);
    r.Step(160);NextTimer(r,Rig.Unix+(long)r.Time+1400);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.South && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"expired north timer used");
});
Test("dual mode includes time needed to switch when the other predicted spawn is imminent",()=>{
    var r=DualSouth(northOffset:200,southOffset:1500);
    NextTimer(r,Rig.Unix+1500);
    r.Step(190-r.Time);r.Until(Phase.Choosing);
    Check(r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1 && r.Engine.RunningIsland==EntryIsland.South,"left for a spawn too close to reach");
});
Test("dual mode missing DR ID has bounded observation and never compares a guessed instance",()=>{
    var r=FirstCycle(Dual());NextTimer(r,Rig.Unix+1000);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    NextTimer(r,Rig.Unix+1500);r.Until(Phase.Choosing);
    Check(r.Engine.Active && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1 && r.Engine.CurrentIslandId==0,"unknown ID caused return or endless wait");
});
Test("dual mode missing Linker never travels based only on a DR ID",()=>{
    var r=FirstCycle(Dual());r.Host.Game=r.Host.Game with {ZoneServerId=100};r.Step(65);r.Step();
    Check(r.Engine.Active && !r.Host.Commands.Contains("/pdr leaveduty"),"DR ID treated as a timer");
});
Test("dual mode active native FATE cancels a queued island switch",()=>{
    var r=DualFirst();r.Until(Phase.PreparingExit);r.Host.Game=r.Host.Game with {ActiveFates=[2072]};r.Step(5);
    Check(r.Engine.State==Phase.Choosing && r.Engine.RunningIsland==EntryIsland.North &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"native north pot abandoned");
    Check(r.Engine.DualIslandDetail.Contains("北岛：重试0/0次，暂无有效ID计时"),"live FATE left an obsolete next-spawn record");
});
Test("dual mode new treasure combat casting navigation and external automation block a queued switch",()=>{
    foreach(var condition in new[]{"treasure","combat","casting","nav","bocchi"})
    {
        var r=DualFirst();r.Until(Phase.PreparingExit);
        r.Host.Game=r.Host.Game with {HasTreasureStatus=condition=="treasure",InCombat=condition=="combat",Casting=condition=="casting"};
        r.Host.NavBusy=condition=="nav";r.Host.AutoRuntimeEnabled=condition=="bocchi";r.Step(15);
        Check(r.Engine.State==Phase.PreparingExit && !r.Host.Commands.Contains("/pdr leaveduty"),condition+" failed to block region switch");
    }
});
Test("dual mode first chest and all rerolls finish before either budget is reset or any region switch",()=>{
    var r=Rig.ReadyForBocchi(Dual(retries:1));r.Host.Game=r.Host.Game with {ZoneServerId=100};r.Host.EntryFates=[];
    r.Host.Farm=new(Started:true,Finished:true,Success:true,RerollSeen:true);r.Step(40);
    Check(r.Engine.State==Phase.BocchiTreasure && r.Engine.RoundsCompleted==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"active reroll interrupted");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step(5);r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step(6);
    Check(r.Engine.State==Phase.BocchiTreasure,"brief status gap ended reroll");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Host.StopAck=false;r.Until(Phase.SettlingRound);r.Step(10);
    Check(r.Engine.RoundsCompleted==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"missing fresh Bocchi stop was ignored");
    r.Host.StopAck=true;r.Until(Phase.EvaluatingWait);
    Check(r.Engine.RoundsCompleted==1 && r.Engine.ReentriesAttempted==0,"completed round did not start fresh dual search");
});
Test("dual mode full treasure completion resets both region retry budgets",()=>{
    var r=DualSouth(retries:1,northOffset:1500,southOffset:1000);
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.Fighting);
    r.Host.Farm=new(Started:true);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.BocchiTreasure);
    r.Host.Farm=new(Started:true,Finished:true,Success:true);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Until(Phase.EvaluatingWait);
    Check(r.Engine.RoundsCompleted==1 && r.Engine.DualIslandDetail.Contains("北岛：重试0/1") &&
        r.Engine.DualIslandDetail.Contains("南岛：重试0/1"),"one region retained old retry budget");
});
Test("dual mode manual finish request cancels a queued region switch after leaving",()=>{
    var r=DualFirst();r.Until(Phase.PreparingExit);r.Engine.RequestExit();r.Until(Phase.Completed);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1 && !r.Host.Commands.Contains("/pdrfe ocs"),"manual exit still entered alternate region");
});
Test("dual mode stop before exit emits no alternate entry",()=>{
    var r=DualFirst();r.Until(Phase.PreparingExit);r.Engine.Stop(r.Time);r.Step(30);
    Check(r.Engine.State==Phase.Idle && !r.Host.Commands.Contains("/pdr leaveduty") && !r.Host.Commands.Contains("/pdrfe ocs"),"stop continued switch");
});
Test("dual mode honors south as the initial preferred region outside the islands",()=>{
    var r=FirstCycle(Dual(first:EntryIsland.South));r.Host.Game=r.Host.Game with {ZoneServerId=100};
    NextTimer(r,Rig.Unix+1000);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    r.Host.Game=r.Host.Game with {ZoneServerId=200};NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    NextTimer(r,Rig.Unix+1000);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.South && r.Host.Commands.Count(c=>c=="/pdrfe ocs")==2 &&
        r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1,"south-first ordering broken");
});
Test("dual mode short first wait does not visit the other region unnecessarily",()=>{
    var r=DualFirst(expectedOffset:80);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.North && !r.Host.Commands.Contains("/pdr leaveduty"),"short first wait still switched");
});
Test("dual mode real earlier spawn after a local retry accepts that region",()=>{
    var r=DualFirst(retries:2);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    r.Host.Game=r.Host.Game with {ZoneServerId=300};NextTimer(r,Rig.Unix+900);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.North && r.Engine.ReentriesAttempted==1 &&
        !r.Host.Commands.Contains("/pdrfe ocs"),"an improved physical island was discarded");
});
Test("dual mode equal absolute timers keep the current region despite elapsed travel time",()=>{
    var r=DualSouth(northOffset:1000,southOffset:1000);r.Until(Phase.Choosing);
    Check(r.Engine.RunningIsland==EntryIsland.South && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"elapsed time or equal time caused a return");
});
Test("dual mode actual pot on comparison return starts northern Bocchi battle directly",()=>{
    var r=DualSouth();r.Until(Phase.PreparingExit);r.Until(Phase.ReentryDelay);
    r.Host.EntryFates=[2072];r.Until(Phase.Fighting);
    Check(r.Host.ObservedFate==2072 && r.Engine.RunningIsland==EntryIsland.North,"return live pot was ignored");
});
Test("dual mode cancellation in village prevents a queued alternate entry",()=>{
    var r=DualFirst();r.Until(Phase.PreparingExit);r.Until(Phase.ReentryDelay);
    r.Engine.RequestExit();r.Until(Phase.Completed);
    Check(r.Host.Game.Territory==1278 && !r.Host.Commands.Contains("/pdrfe ocs"),"cancel in village entered another island");
});
Test("dual mode rejects fixed pot selection which conflicts with earliest refresh comparison",()=>{
    var r=new Rig();
    Check(!r.Engine.Start(r.Host.Game,Dual() with {Selection=SelectionMode.South},0) &&
        r.Host.Commands.Count==0,"manual pot selection bypassed dual timer policy");
});
Test("dual mode new manual run clears prior island records",()=>{
    var r=DualSouth(northOffset:1500,southOffset:1000);r.Until(Phase.Choosing);
    r.Engine.Stop(r.Time);r.Start(Dual(first:EntryIsland.South));r.Until(Phase.EvaluatingWait);
    Check(!r.Engine.DualIslandDetail.Contains("最近岛ID"),"previous run timer evidence was retained");
});RunOptions SelfTreasure(EntryIsland island=EntryIsland.South,CompletionAction completion=CompletionAction.SingleWorldCycle) =>
    new(Controller:TreasureController.Dynamic,EntryIsland:island,AfterPot:completion,PrepositionSeconds:0,LongWaitSeconds:100,ReentryRetries:1,
        Northern:new NorthOptions(ReturnToCamp:false,Escape:false,RefinementSteps:0),SouthReturnToCamp:false);
Rig ReadySelf(EntryIsland island=EntryIsland.South,CompletionAction completion=CompletionAction.SingleWorldCycle)
{
    var r=new Rig();r.Host.Game=r.Host.Game with {Territory=island==EntryIsland.North?1346u:1252u,ActiveFates=island==EntryIsland.North?[2073u]:[1977u]};
    r.Start(SelfTreasure(island,completion));r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Host.EntryFates=[];
    r.Until(Phase.AwaitingHint);return r;
}
TreasureHint HintToward(Vector3 point,Vector3 origin)
{
    var delta=point-origin;var d=Math.Sqrt(delta.X*delta.X+delta.Z*delta.Z);
    if(d<=7 && Math.Abs(delta.Y)<5)return new(HintKind.Found);
    var angle=Math.Atan2(delta.X,-delta.Z)*180/Math.PI;
    var direction=(Direction)(((int)Math.Round(angle/45)+8)%8);
    return new(HintKind.Direction,direction,d<24?DistanceBand.Close:d<100?DistanceBand.Near:d<200?DistanceBand.Far:DistanceBand.VeryFar);
}
void SolveSelf(Rig r,Vector3 truth,int limit=80)
{
    for(var i=0;i<limit;i++)
    {
        r.Until(Phase.AwaitingHint);
        r.Hint(HintToward(truth,r.Host.Game.Position));
        if(r.Engine.State==Phase.Opening)return;
    }
    throw new Exception("dynamic solver did not find target");
}
void SelfOpen(Rig r,bool continuation=false)
{
    if(!continuation)r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Until(Phase.AfterOpening);
}
Test("old navigation settings migrate without losing island or treasure choices",()=>{
    var config=JsonSerializer.Deserialize<Configuration>("""{"Version":8,"Controller":2,"AfterPot":5}""")!;
    Check(config.Options().UsesDynamicTreasure && config.Options().AfterPot==CompletionAction.SingleWorldDualIsland,"old settings ignored");
    var legacy=JsonSerializer.Deserialize<Configuration>("""{"Controller":2,"TreasureNavigation":1,"NavigationFallback":false,"AfterPot":5}""")!;
    Check(legacy.Options()==config.Options() && !JsonSerializer.Serialize(legacy).Contains("TreasureNavigation"),"old preferences leaked");
});
Test("Navex requests use ground mode and return zero on failed plans without taking ownership",()=>{
    var ready=false;var calls=0;var stops=0;var sample=new Vector3(5,6,7);
    var nav=new NavexNavigation(()=>ready,()=>1,()=>0,(p,mode,tol)=>{
        Check(p==sample && mode==1 && tol==0.5f,"incorrect Navex arguments"); calls++;return 0;
    },()=>stops++,(p,box)=>{Check(box==new Vector3(3,4,3),"bad mesh bounds");return p;});
    Check(nav.Start(sample)==0 && calls==0 && nav.Nearest(sample)==null,"queried unloaded mesh");
    ready=true;
    Check(nav.Start(sample)==0 && calls==1 && !nav.StopOwned() && stops==0 && nav.Nearest(sample)==sample,"rejected request or mesh query mishandled");
});
Test("Navex stop checks both the current plan and session and never replaces external movement",()=>{
    ulong active=98;long epoch=5;var stops=0;
    var nav=new NavexNavigation(()=>true,()=>epoch,()=>active,(_,_,_)=>active=37,()=>{stops++;active=0;},(_,_)=>null);
    Check(nav.Busy && nav.Start(Vector3.One)==0 && active==98 && !nav.StopOwned(),"external plan overwritten");
    active=0;Check(nav.Start(Vector3.One)==37 && nav.Busy,"accepted plan ignored");
    active=45;Check(!nav.StopOwned() && active==45,"other plugin's plan stopped");
    active=0;nav.Start(Vector3.One);epoch++;Check(!nav.StopOwned() && stops==0,"recycled ID across zone stopped");
    active=0;nav.Start(Vector3.One);
    Check(nav.StopOwned() && !nav.Busy && !nav.StopOwned() && stops==1,"owned stop missing or duplicated");
});
Test("Navex delayed stop retries only while the same plan is still active",()=>{
    ulong active=0;var stops=0;
    var nav=new NavexNavigation(()=>true,()=>1,()=>active,(_,_,_)=>active=99,()=>stops++,(_,_)=>null);
    nav.Start(Vector3.One);
    Check(nav.StopOwned() && nav.Busy && nav.StopOwned() && stops==2,"delayed stop mistook request for completion");
    active=0;Check(!nav.Busy,"finished plan still busy");active=99;
    Check(!nav.StopOwned() && stops==2,"stale ownership survived idle observation");
});
Test("self treasure waits for Navex ground readiness without issuing vnavmesh moves",()=>{
    var r=ReadySelf();r.Host.NavexReady=false;
    var start=r.Host.Moves.Count;
    Check(start>0,"missing pre-FATE navigation");
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));r.Step(5);
    Check(r.Host.Moves.Count==start && r.Engine.State==Phase.SearchingCandidates,"unready plan or silent fallback");
    r.Host.NavexReady=true;r.Step();r.Step();
    Check(r.Host.Moves.Count==start+1 && r.Host.MoveEngines.Last()=="Navex","Navex not used after readiness");
    r.Engine.Stop(r.Time);Check(r.Host.StopEngines.Last()=="Navex","manual stop sent to wrong navigator");
});
Test("no movement until Navex ready for pre-FATE travel",()=>{
    var r=new Rig();r.Host.NavexReady=false;r.Start(SelfTreasure());
    for(int i=0;i<7;i++)r.Step();
    Check(r.Host.Moves.Count==0,"sent before ready");r.Host.NavexReady=true;r.Until(Phase.Fighting);
    Check(r.Host.Moves.Count>0,"did not resume");
});
Test("Navex handles the last few metres to an actual coffer before interaction",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));var target=r.Host.Game.Position+new Vector3(6,0,0);
    r.Host.PotObject=new(999,target,2014742u, true,false,true);r.Step(2);r.Step();
    Check(r.Host.Moves.Last()==target && r.Host.MoveEngines.Last()=="Navex" && r.Host.DynamicInteractions==0,"skipped coffer approach");
    SelfOpen(r);Check(r.Host.StopEngines.Last()=="Navex" && r.Engine.CoffersOpened==1,"coffer approach did not stop");
});
Test("whole-round timeout cancels Navex before reentry",()=>{
    var r=TimedTreasure();r.Host.AutoArrive=false;
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));r.Step();
    Check(r.Host.MoveEngines.Last()=="Navex","missing Navex move");
    r.Step(61);
    Check(r.Engine.State==Phase.AbandoningTreasure && r.Host.StopEngines.Last()=="Navex","abandonment stopped wrong navigator");
});
Test("self treasure point table contains all six independently verified groups",()=>{
    Check(PotPoints.All.Count==160,"lost Linker points");
    foreach(var zone in new uint[]{1252,1346})
    foreach(var side in Enum.GetValues<PotSide>())
        Check(PotPoints.For(zone,side).Length==(side==PotSide.Reroll?20:30),"wrong group count");
    Check(PotPoints.For(1252,PotSide.South).Any(p=>Vector3.Distance(p,new(69.71f,111.56f,-239.06f))<.1),"manual recovery location absent");
});
Test("self treasure angle filtering handles all eight directions including north wrap",()=>{
    foreach(var direction in Enum.GetValues<Direction>())
    {
        var a=(int)direction*Math.PI/4;
        var point=new Vector3((float)(50*Math.Sin(a)),400,(float)(-50*Math.Cos(a)));
        Check(CandidateSearch.Matches(point,Vector3.Zero,new(HintKind.Direction,direction,DistanceBand.Near)),"direction rejected");
        Check(!CandidateSearch.Matches(point,Vector3.Zero,new(HintKind.Direction,(Direction)(((int)direction+4)%8),DistanceBand.Near)),"opposite retained");
    }
    Check(CandidateSearch.Matches(new(-.01f,0,-50),Vector3.Zero,new(HintKind.Direction,Direction.North,DistanceBand.Near)),"north wrap rejected");
});
Test("self treasure uses horizontal distance while arrival also checks height",()=>{
    Check(CandidateSearch.Matches(new(0,200,-50),Vector3.Zero,new(HintKind.Direction,Direction.North,DistanceBand.Near)),"height incorrectly changed distance band");
    Check(!CandidateSearch.Near(new(0,20,0),Vector3.Zero),"wrong height accepted as arrived");
});
Test("self treasure XML distance bands tolerate boundaries without accepting unknown bands",()=>{
    foreach(var (distance,band) in new[]{(24f,DistanceBand.Close),(24f,DistanceBand.Near),(100f,DistanceBand.Near),(100f,DistanceBand.Far),(200f,DistanceBand.Far),(200f,DistanceBand.VeryFar)})
        Check(CandidateSearch.Matches(new(0,0,-distance),Vector3.Zero,new(HintKind.Direction,Direction.North,band)),"boundary rejected");
    Check(!CandidateSearch.Matches(new(0,0,-50),Vector3.Zero,new(HintKind.Direction,Direction.North)),"unknown distance accepted");
});
Test("self treasure subsequent hints intersect the remaining pool rather than expanding it",()=>{
    var c=new CandidateSearch();c.Start(1252,PotSide.South);var truth=c.Candidates[8];
    var origin=new Vector3(-481,75,528);Check(c.Apply(origin,HintToward(truth,origin)),"first hint failed");
    var before=c.Candidates.ToArray();origin=new(-150,100,-150);Check(c.Apply(origin,HintToward(truth,origin)),"second hint failed");
    Check(c.Count<=before.Length && c.Candidates.All(before.Contains) && c.Candidates.Contains(truth),"pool expanded or truth lost");
});
Test("self treasure repeated identical hints preserve per-point attempts and exclusions",()=>{
    var c=new CandidateSearch();c.Start(1252,PotSide.South);var point=c.Candidates[8];c.Select(point);
    var h=new TreasureHint(HintKind.Direction,Direction.North,DistanceBand.Close);
    for(var i=1;i<=3;i++){c.MarkProbe(point);Check(c.Apply(point,h),"repeat filter failed");Check(c.TargetProbes==i,"repeat reset attempts");}
    c.ExcludeTarget();Check(!c.Candidates.Contains(point) && c.ExcludedCount==1,"failed point resurrected");
});
Test("self treasure contradictory hints preserve the candidate pool for bounded recheck",()=>{
    var c=new CandidateSearch();c.Start(1346,PotSide.Reroll);var before=c.Count;
    var hint=new TreasureHint(HintKind.Direction,Direction.North,DistanceBand.Close);
    Check(!c.Apply(new(10000,0,10000),hint) && c.Count==before && c.Contradictions==1,"first contradiction erased evidence");
    Check(!c.Apply(new(10000,0,10000),hint) && c.Contradictions==2,"contradiction allowance reset");
});
Test("self treasure supports southern and northern battle handoff without Bocchi farm logs",()=>{
    foreach(var island in Enum.GetValues<EntryIsland>())
    {
        var r=ReadySelf(island);
        Check(r.Engine.CandidateCount==30 && r.Host.ObservedFate==0 && r.Host.ItemUses==1,"wrong pool or farm log dependency");
        Check(r.Host.Commands.Count(c=>c=="/bocchiillegal on")==1 && r.Host.Commands.Count(c=>c=="/bocchiillegal off")==2,"battle controller not stopped once after startup");
    }
});
Test("self treasure waits for the fresh Bocchi stop before any probe or search navigation",()=>{
    var r=new Rig();r.Start(SelfTreasure());r.Until(Phase.Fighting);r.Host.StopAck=false;
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.Settling);var moves=r.Host.Moves.Count;r.Step(20);
    Check(r.Host.ItemUses==0 && r.Host.Moves.Count==moves,"search started before stop acknowledgement");
    r.Host.StopAck=true;r.Until(Phase.AwaitingHint);Check(r.Host.ItemUses==1,"did not resume after stop acknowledgement");
});
Test("self treasure solves and confirms a first chest on both islands",()=>{
    foreach(var island in Enum.GetValues<EntryIsland>())
    {
        var r=ReadySelf(island);var truth=PotPoints.For(r.Host.Game.Territory,PotSide.South)[8];
        SolveSelf(r,truth);SelfOpen(r);r.Until(Phase.SettlingRound);r.Until(Phase.EvaluatingWait);
        Check(r.Engine.CoffersOpened==1 && r.Engine.RoundsCompleted==1 && r.Engine.BocchiFarmsCompleted==0 &&
            !r.Host.Commands.Contains("/pdr leaveduty"),"first chest completion or stay decision wrong");
    }
});
Test("self treasure uses frozen item origin even if the player moves before hint delivery",()=>{
    var r=ReadySelf();var origin=r.Host.Game.Position;var truth=PotPoints.For(1252,PotSide.South)[8];
    var hint=HintToward(truth,origin);r.Host.Game=r.Host.Game with {Position=new(900,70,800)};r.Step();r.Hint(hint);
    Check(r.Engine.Active && r.Engine.State==Phase.SearchingCandidates && r.Engine.CandidateCount>0,"hint used moved character origin");
});
Test("self treasure rejects stale run and stale probe hints and cannot open from unrelated replies",()=>{
    var r=ReadySelf();var before=r.Engine.CandidateCount;
    r.Engine.HandleHint(new(HintKind.Found),r.Engine.RunId-1,r.Engine.ProbeId,r.Time,r.Time);
    r.Engine.HandleHint(new(HintKind.Found),r.Engine.RunId,r.Engine.ProbeId-1,r.Time,r.Time);
    Check(r.Engine.State==Phase.AwaitingHint && r.Engine.CandidateCount==before,"stale hint changed search");
});
Test("self treasure unknown distance stops safely rather than guessing a route",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Direction,Direction.North));
    Check(r.Engine.State==Phase.Faulted && r.Host.DynamicInteractions==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"unknown distance proceeded");
});
Test("self treasure missing replies have a finite four-request limit",()=>{
    var r=ReadySelf();r.Until(Phase.Faulted);
    Check(r.Host.ItemUses==4 && r.Host.DynamicInteractions==0,"missing reply retried indefinitely");
});
Test("self treasure two contradictory fresh hints stop without rebuilding the pool",()=>{
    var r=ReadySelf();r.Host.Game=r.Host.Game with {Position=new(10000,75,10000)};r.Step();
    // The first reply still belongs to the old frozen origin; ask for a bounded new probe there.
    r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));r.Until(Phase.AwaitingHint);
    if(r.Engine.Active){r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));}
    if(r.Engine.Active){r.Until(Phase.AwaitingHint);r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));}
    Check(r.Engine.State==Phase.Faulted && !r.Host.Commands.Contains("/pdr leaveduty"),"contradictions caused unbounded rebuild");
});
Test("self treasure repeating one close hint never returns to 1 of 3 forever",()=>{
    var r=ReadySelf();var point=PotPoints.For(1252,PotSide.South)[8];
    r.Host.Game=r.Host.Game with {Position=point};r.Step();
    // Establish an initial valid candidate set, then repeatedly probe the arrived point.
    r.Hint(HintToward(point,new(-481,75,528)));
    for(var i=0;i<8 && r.Engine.Active;i++)
    {
        r.Until(Phase.AwaitingHint);
        r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));
        if(r.Engine.CandidateExclusions>0)break;
    }
    Check(r.Engine.CandidateExclusions>0 || r.Engine.State==Phase.Faulted,"repeated no-progress hint ran indefinitely");
});
Test("self treasure failed navigation preserves candidates and offers manual recovery",()=>{
    var r=ReadySelf();var truth=PotPoints.For(1252,PotSide.South)[8];r.Host.AutoArrive=false;
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.SearchingCandidates);
    r.Until(Phase.TreasureBlocked,1200);
    Check(r.Engine.CandidateExclusions==0 && r.Engine.CandidateCount>0 && r.Host.ItemUses==1,"navigation failure discarded valid candidates");
});
Test("self treasure moving nav without positional progress is also bounded",()=>{
    var r=ReadySelf();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Step();r.Host.NavBusy=true;
    r.Until(Phase.TreasureBlocked,2400);
    Check(r.Engine.CandidateExclusions==0 && r.Engine.CandidateCount>0,"busy stalled navigation discarded candidates");
});
Test("self treasure late combat blocks item use and preserves search",()=>{
    var r=ReadySelf();r.Host.Game=r.Host.Game with {InCombat=true};var used=r.Host.ItemUses;r.Step(7);
    Check(r.Host.ItemUses==used && r.Engine.Active,"combat consumed more items or ended search");
});
Test("self treasure missing found object cannot count as opened or trigger exit",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.MissingPot=true;r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step(20);
    Check(r.Engine.State==Phase.Opening && r.Engine.CoffersOpened==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"missing object counted as success");
});
Test("self treasure an unconfirmed closed chest cannot count as opened",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(15);
    Check(r.Host.DynamicInteractions>0 && r.Engine.CoffersOpened==0 && r.Engine.State==Phase.Opening,"closed object counted as success");
});
Test("self treasure object disappearance after interaction is not success evidence",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(2);r.Host.MissingPot=true;r.Step(20);
    Check(r.Engine.CoffersOpened==0 && r.Engine.State==Phase.Opening,"vanished object counted as opened");
});
Test("self treasure a preopened object which was not interacted with is not this run's success",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.PotObject=new(999,r.Host.Game.Position,2014742u, true,true,false);r.Step(10);
    Check(r.Engine.CoffersOpened==0,"already open unrelated object counted");
});
Test("self treasure reveal interaction alone cannot count as an actual coffer",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.PotObject=new(999,r.Host.Game.Position,2014742u, false,false,true);r.Step(10);
    Check(r.Engine.CoffersOpened==0,"reveal-only interaction counted");
    r.Host.PotObject=new(1000,r.Host.Game.Position,2014742u, true,false,true);r.Until(Phase.AfterOpening);
    Check(r.Engine.CoffersOpened==1,"reveal-to-real-coffer transition failed");
});
Test("self treasure discovery allows approaching a nearby chest before interacting",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));var p=r.Host.Game.Position;
    r.Host.PotObject=new(999,p+new Vector3(6,0,0),2014742u, true,false,true);var moves=r.Host.Moves.Count;r.Until(Phase.AfterOpening);
    Check(r.Host.Moves.Count>moves && r.Engine.CoffersOpened==1,"found chest beyond interaction distance was not approached");
});
Test("self treasure player leaving the found origin never counts object disappearance",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.Game=r.Host.Game with {Position=r.Host.Game.Position+new Vector3(20,0,0)};r.Step(3);
    Check(r.Engine.State==Phase.Faulted && r.Engine.CoffersOpened==0,"left discovery region but succeeded");
});
Test("self treasure post-open brief status loss does not complete the round",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));SelfOpen(r);r.Step(5);r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step(2);
    Check(r.Engine.RoundsCompleted==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"brief loss ended round");
});
Test("self treasure native second chance holds completion while waiting for status transition",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));SelfOpen(r);r.Hint(new(HintKind.SecondChance));r.Step(15);
    Check(r.Engine.State==Phase.AfterOpening && r.Engine.RoundsCompleted==0,"second chance was discarded");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==20 && r.Engine.CoffersOpened==1,"reroll pool not loaded");
});
Test("self treasure two successive rerolls use twenty points on both islands and finish only after last chest",()=>{
    foreach(var island in Enum.GetValues<EntryIsland>())
    {
        var r=ReadySelf(island,CompletionAction.SingleWorldCycle);
        var beforeTreasure=r.Host.Moves.Count;
        SolveSelf(r,PotPoints.For(r.Host.Game.Territory,PotSide.South)[8]);SelfOpen(r,true);
        for(var i=0;i<2;i++)
        {
            r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
            Check(r.Engine.CandidateCount==20 && r.Engine.RoundsCompleted==0,"reroll budget or round reset early");
            r.Host.PotObject=null;
            var beforeReroll=r.Host.Moves.Count;
            SolveSelf(r,PotPoints.For(r.Host.Game.Territory,PotSide.Reroll)[i*3]);
            Check(r.Host.Moves.Count>beforeReroll && r.Host.MoveEngines.Skip(beforeTreasure).All(n=>n=="Navex"),"reroll used the wrong navigator");
            // Give each real coffer a distinct game ID.
            r.Host.PotObject=new((ulong)(200+i),r.Host.Game.Position,2014742u, true,false,true);
            SelfOpen(r,i==0);
            Check(!r.Host.Commands.Contains("/pdr leaveduty"),"left before final continuation complete");
        }
        r.Until(Phase.EvaluatingWait);
        Check(r.Engine.CoffersOpened==3 && r.Engine.RoundsCompleted==1,"all coffers were not confirmed");
    }
});
Test("self treasure manual exit request waits through active search opening and continuation",()=>{
    var r=ReadySelf();r.Engine.RequestExit();r.Step(2);
    Check(!r.Host.Commands.Contains("/pdr leaveduty"),"search interrupted by queued exit");
    r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    Check(!r.Host.Commands.Contains("/pdr leaveduty"),"continuation interrupted");
    r.Host.PotObject=null;r.Hint(new(HintKind.Found));r.Host.PotObject=new(222,r.Host.Game.Position,2014742u, true,false,true);SelfOpen(r);
    r.Until(Phase.Completed);
    Check(r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1 && r.Engine.CoffersOpened==2,"queued exit did not finish correctly");
});
Test("self treasure external Bocchi restart stops own navigation without continuing item use",()=>{
    var r=ReadySelf();r.Host.AutoRuntimeEnabled=true;var n=r.Host.ItemUses;r.Step(2);
    Check(r.Engine.State==Phase.Faulted && r.Host.ItemUses==n && !r.Host.Commands.Contains("/pdr leaveduty"),"external ownership conflict ignored");
});
Test("self treasure stop cancels navigation and stale replies cannot resume",()=>{
    var r=ReadySelf();var truth=PotPoints.For(1252,PotSide.South)[8];r.Host.AutoArrive=false;r.Hint(HintToward(truth,r.Host.Game.Position));r.Step();
    var run=r.Engine.RunId;var probe=r.Engine.ProbeId;r.Engine.Stop(r.Time);
    r.Engine.HandleHint(new(HintKind.Found),run,probe,r.Time,r.Time);r.Step(10);
    Check(r.Engine.State==Phase.Idle && r.Host.DynamicInteractions==0 && r.Host.NavStops>0,"stopped run resumed");
});
Test("self treasure can be selected with dual-island mode without reverting to Bocchi search",()=>{
    var r=FirstCycle(SelfTreasure(EntryIsland.North,CompletionAction.SingleWorldDualIsland));
    r.Host.Game=r.Host.Game with {ZoneServerId=100};NextTimer(r,Rig.Unix+50);r.Until(Phase.Choosing);
    r.Host.Game=r.Host.Game with {ActiveFates=[2073]};r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==30 && r.Host.ObservedFate==0,"dual mode forced Bocchi treasure");
});
Test("self treasure Bocchi settings reject either independent chest executor while permitting battle",()=>{
    string Settings(bool first,bool reroll) => System.Text.Json.JsonSerializer.Serialize(new {AutomatorConfig=new {
        FarmPotChests=first,FarmRerollPotChests=reroll,DoFates=true,PreferPotFates=true,DoNorthHornFate2072=true,DoNorthHornFate2073=true}});
    foreach(var pair in new[]{(true,true),(true,false),(false,true)})
    {
        using var doc=System.Text.Json.JsonDocument.Parse(Settings(pair.Item1,pair.Item2));
        Check(!BocchiSettings.Validate(doc.RootElement,TreasureController.Dynamic,out _),"competing executor allowed");
    }
    using var good=System.Text.Json.JsonDocument.Parse(Settings(false,false));
    Check(BocchiSettings.Validate(good.RootElement,TreasureController.Dynamic,out _,EntryIsland.North),"battle settings rejected");
});
Test("self treasure preserves old controller numeric settings",()=>{
    Check((int)TreasureController.Bocchi==0 && (int)TreasureController.Assistant==1 && (int)TreasureController.Dynamic==2,"saved controllers shifted");
});
Test("self treasure all four primary pot groups can be searched independently",()=>{
    foreach(var island in Enum.GetValues<EntryIsland>())
    foreach(var side in new[]{PotSide.North,PotSide.South})
    {
        var r=new Rig();var zone=PotZones.For(island);
        r.Host.Game=r.Host.Game with {Territory=zone.Territory,ActiveFates=[zone.FateId(side)]};
        r.Start(SelfTreasure(island));r.Until(Phase.Fighting);
        r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.AwaitingHint);
        SolveSelf(r,PotPoints.For(zone.Territory,side)[4]);SelfOpen(r);r.Until(Phase.EvaluatingWait);
        Check(r.Engine.CoffersOpened==1 && r.Engine.RoundsCompleted==1,"primary pot group did not complete");
    }
});
Test("self treasure request spacing respects the native item cooldown",()=>{
    var r=ReadySelf();r.Step(9);Check(r.Engine.State==Phase.Probe,"missing hint did not request recovery");
    var uses=r.Host.ItemUses;r.Step(.1);
    Check(r.Host.ItemUses<=uses+1,"duplicate immediate item calls");
    r.Until(Phase.AwaitingHint);var nextUses=r.Host.ItemUses;r.Step(2);
    Check(r.Host.ItemUses==nextUses,"item retried before reply timeout");
});
Test("self treasure expired coffer waits before stopping without a buff when recovery is off",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(3);
    r.Hint(new(HintKind.Expired));
    Check(r.Engine.State==Phase.AwaitingSecondChance && r.Engine.CoffersOpened==0,"no expiry grace");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();r.Step(15);
    Check(r.Engine.State==Phase.Faulted && r.Engine.CoffersOpened==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"expired chest treated as opened");
});
Test("legacy route mode ignores new second-chance and expiry events",()=>{
    var r=Rig.ReadyForHint();var run=r.Engine.RunId;var probe=r.Engine.ProbeId;
    r.Engine.HandleHint(new(HintKind.SecondChance),run,probe,r.Time,r.Time);
    r.Engine.HandleHint(new(HintKind.Expired),run,probe,r.Time,r.Time);
    Check(r.Engine.State==Phase.AwaitingHint && r.Engine.RouteName=="","new event changed legacy routing");
});
Test("self treasure unexpected buff loss before any chest is not a completed round",()=>{
    var r=ReadySelf();r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();r.Step(11);
    Check(r.Engine.State==Phase.Faulted && r.Engine.RoundsCompleted==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"lost buff was success");
});
Test("self treasure pending manual exit does not bypass missing opening confirmation",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Engine.RequestExit();r.Step(20);
    Check(r.Engine.State==Phase.Opening && !r.Host.Commands.Contains("/pdr leaveduty"),"manual request interrupted unconfirmed chest");
});
Test("self treasure a failed prior hint remains bound to its old probe generation",()=>{
    var r=ReadySelf();var run=r.Engine.RunId;var oldProbe=r.Engine.ProbeId;
    r.Step(9);r.Until(Phase.AwaitingHint);Check(r.Engine.ProbeId>oldProbe,"did not issue a new request");
    r.Engine.HandleHint(new(HintKind.Found),run,oldProbe,r.Time,r.Time);
    Check(r.Engine.State==Phase.AwaitingHint && r.Host.DynamicInteractions==0,"old reply opened a chest");
});
Test("self treasure manual stop during a continuation cannot initiate exit or another probe",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    var count=r.Host.ItemUses;r.Engine.Stop(r.Time);r.Step(30);
    Check(r.Engine.State==Phase.Idle && r.Host.ItemUses==count && !r.Host.Commands.Contains("/pdr leaveduty"),"stopped continuation kept running");
});Test("item dispatch reserves dynamic awaiting state before an immediate native found reply",()=>{
    var r=ReadySelf();r.Host.OnItemRequested=()=>r.Hint(new(HintKind.Found));
    r.Step(9);r.Until(Phase.Opening);
    Check(r.Host.ItemUses==2 && r.Engine.Active && r.Engine.State==Phase.Opening,"immediate reply was ignored or overwritten");
});
Test("item dispatch immediate actual hint wins over an inconsistent false dispatch result",()=>{
    var r=ReadySelf();r.Host.ItemReturnsFalseAfterCall=true;r.Host.OnItemRequested=()=>r.Hint(new(HintKind.Found));
    r.Step(9);r.Until(Phase.Opening);
    Check(r.Engine.Active && r.Host.ItemUses==2,"actual hint was discarded as a dispatch failure");
});
Test("item dispatch accepts the live northern southeast very-far hint and begins candidate navigation",()=>{
    var r=ReadySelf(EntryIsland.North);
    r.Hint(new(HintKind.Direction,Direction.SouthEast,DistanceBand.VeryFar));
    Check(r.Engine.State==Phase.SearchingCandidates && r.Engine.CandidateCount>0 && r.Host.ItemUses==1,"live 20:49 hint did not advance search");
});
Test("item dispatch issued request waits for the reply instead of retrying at two seconds",()=>{
    var r=ReadySelf();r.Step(2);r.Step(2);r.Step(2);
    Check(r.Engine.State==Phase.AwaitingHint && r.Host.ItemUses==1 && r.Engine.Active,"issued item was falsely retried and stopped");
});
Test("item dispatch truly unavailable agent has finite retries and emits no native calls",()=>{
    var r=ReadySelf();r.Host.ItemAgentAvailable=false;r.Step(9);r.Until(Phase.Faulted);
    Check(r.Host.ItemUses==1 && r.Engine.Detail.Contains("接口连续4次不可用") && !r.Host.Commands.Contains("/pdr leaveduty"),"missing agent issued or infinitely retried item");
});
Test("item dispatch an unsent request does not consume the candidate point probe allowance",()=>{
    var c=new CandidateSearch();c.Start(1346,PotSide.South);var p=c.Candidates[0];c.Select(p);
    for(var i=0;i<4;i++){var marked=c.MarkProbe(p);c.UndoUnsentProbe(marked);}
    Check(c.TargetProbes==0,"unsent requests exhausted target");
    c.MarkProbe(p);Check(c.TargetProbes==1,"real request was not counted");
});
Test("item dispatch synchronous direction replies cannot reset or bypass no-progress protection",()=>{
    var r=ReadySelf();var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.Probe);
    r.Host.OnItemRequested=()=>r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));
    r.Until(Phase.TreasureBlocked,2400);
    Check(r.Engine.CandidateExclusions>0 || r.Engine.State==Phase.Faulted,"synchronous hints bypassed cumulative attempt limit");
});
Test("item dispatch legacy route mode also reserves awaiting state before immediate replies",()=>{
    var r=Rig.ReadyForHint();r.Host.OnItemRequested=()=>r.Hint(new(HintKind.Found));
    r.Step(7);r.Until(Phase.Opening);
    Check(r.Engine.State==Phase.Opening && r.Host.ItemUses==2,"legacy immediate hint overwritten");
});Rig RecoveryApproach(int retries=2,CompletionAction mode=CompletionAction.SingleWorldCycle)
{
    var r=FirstCycle(Cycle(mode,retries) with {AutoRecoverNoTreasure=true,AutoRevive=true});
    r.Host.AutoPotTeleportArrival=false;r.Host.Game=r.Host.Game with {ActiveFates=[1977]};
    r.Until(Phase.Teleporting);return r;
}
Rig ReadyResilient(EntryIsland island=EntryIsland.South)
{
    var r=new Rig();var zone=PotZones.For(island);
    r.Host.Game=r.Host.Game with {Territory=zone.Territory,ActiveFates=[zone.SouthFate]};
    r.Start(SelfTreasure(island) with {AutoRecoverNoTreasure=true,AutoRevive=true});
    r.Until(Phase.Fighting);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Host.EntryFates=[];
    r.Until(Phase.AwaitingHint);return r;
}
void ReviveSelf(Rig r,bool keepBuff=true)
{
    r.Host.AutoReviveArrival=true;r.Host.Game=r.Host.Game with {Dead=true,HasTreasureStatus=keepBuff};
    r.Step();r.Until(Phase.Reviving);r.Step(5);r.Step();r.Step(5);
}
Test("pot arrival waits for island readiness before dispatching any teleport request",()=>{
    var r=RecoveryApproach();r.Host.IslandTeleportReady=false;r.Step(30);
    Check(r.Engine.Active && r.Engine.State==Phase.Teleporting && r.Host.IslandCrystalCalls==0 && r.Host.IslandTravelReturns==0,"unready entry dispatched a teleport");
    r.Host.IslandTeleportReady=true;r.Step();r.Step();
    Check(r.Host.IslandCrystalCalls==0 && r.Host.IslandTravelReturns==0,"one readiness sample dispatched");
    r.Step();Check(r.Host.IslandTravelReturns==1 || r.Host.IslandCrystalCalls==1,"stable readiness did not dispatch");
});
Test("pot entry target FATE disappearing before a request returns to timer evaluation",()=>{
    var r=RecoveryApproach();r.Host.IslandTeleportReady=false;r.Host.Game=r.Host.Game with {ActiveFates=[]};
    r.Step();r.Step(3);Check(r.Engine.State==Phase.Teleporting,"unready transition was interrupted");
    r.Host.IslandTeleportReady=true;r.Step();
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.Active && r.Engine.RoundsCompleted==0 &&
        r.Host.IslandCrystalCalls==0 && r.Host.IslandTravelReturns==0,"missing event faulted or was counted as treasure");
});
Test("pot FATE disappearing after a dispatched teleport is recovered after the request grace window",()=>{
    var r=RecoveryApproach();
    for(var i=0;i<25 && r.Host.IslandCrystalCalls==0;i++)r.Step();
    Check(r.Host.IslandCrystalCalls==1,"crystal dispatch did not occur");
    r.Host.Game=r.Host.Game with {ActiveFates=[]};r.Step();r.Step(3);
    Check(r.Engine.State==Phase.Teleporting,"in-flight request grace ignored");
    r.Step(5);Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.Active,"missed FATE in teleport was not recovered");
});
Test("pot cast or zoning cannot be interrupted by missing-event recovery",()=>{
    var r=RecoveryApproach();r.Step(10);
    r.Host.Game=r.Host.Game with {ActiveFates=[],Casting=true};r.Step(12);
    Check(r.Engine.State==Phase.Teleporting && !r.Host.Commands.Contains("/pdr leaveduty"),"casting was interrupted");
    r.Host.Game=r.Host.Game with {Casting=false,Zoning=true};r.Step(5);
    Check(r.Engine.State==Phase.Teleporting,"loading was interrupted");
    r.Host.Game=r.Host.Game with {Zoning=false};r.Step();
    Check(r.Engine.State==Phase.EvaluatingWait,"recovery did not resume after cast and loading");
});
Test("pot teleport retries are spaced and actual second arrival is accepted",()=>{
    var r=RecoveryApproach();
    for(var i=0;i<25 && r.Host.IslandCrystalCalls==0;i++)r.Step();
    var first=r.Host.IslandCrystalCalls;
    Check(first==1,"first request missing");r.Step(10);Check(r.Host.IslandCrystalCalls==1,"request retried too quickly");
    r.Host.AutoPotTeleportArrival=true;r.Until(Phase.WaitingFate);
    Check(r.Host.IslandCrystalCalls==2 && r.Engine.RecoveryCount==0,"second actual arrival was not accepted");
});
Test("three unconfirmed pot teleports record an error and reenter without stopping or counting a reward",()=>{
    var r=RecoveryApproach();r.Host.EntryFates=[];r.Until(Phase.Recovering);
    Check(r.Host.IslandCrystalCalls==3 && r.Engine.Active && r.Engine.RecoveryCount==1,"transport failure was not recorded as recoverable");
    r.Until(Phase.EvaluatingWait);
    Check(r.Engine.ReentriesAttempted==1 && r.Engine.RoundsCompleted==0 && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"recovery reset budget or counted a pot");
});
Test("a new treasure status blocks recovery exit for longer than the old timeout",()=>{
    var r=RecoveryApproach();r.Until(Phase.Recovering);r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step(180);
    Check(r.Engine.Active && r.Engine.State==Phase.Recovering && !r.Host.Commands.Contains("/pdr leaveduty"),"late treasure was interrupted");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Until(Phase.Leaving);
    Check(r.Engine.Active,"recovery stopped after treasure ended");
});
Test("recovery clears residual navigation and resumes after actual stop",()=>{
    var r=RecoveryApproach();r.Until(Phase.Recovering);
    r.Host.NavBusy=true;var stops=r.Host.NavStops;r.Step(20);
    Check(r.Host.NavStops>stops && r.Host.NavStops-stops<=5 && r.Engine.State==Phase.Recovering &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"residual navigation was ignored, spammed or treated as stopped");
    r.Host.NavBusy=false;r.Until(Phase.Leaving);
    Check(r.Engine.RoundsCompleted==0,"failed treasure counted as completed");
});
Test("recovery preserves navigation while treasure status is present",()=>{
    var r=RecoveryApproach();r.Until(Phase.Recovering);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Host.NavBusy=true;var stops=r.Host.NavStops;r.Step(30);
    Check(r.Host.NavStops==stops && r.Engine.State==Phase.Recovering,"active treasure navigation was cancelled");
});
Test("recovery waits for external automation and never cancels its navigation",()=>{
    var r=RecoveryApproach();r.Until(Phase.Recovering);r.Host.AutoRuntimeEnabled=true;r.Host.NavBusy=true;var stops=r.Host.NavStops;r.Step(160);
    Check(r.Engine.Active && r.Engine.State==Phase.Recovering && r.Host.NavStops==stops && !r.Host.Commands.Contains("/pdr leaveduty"),"external work was cancelled");
    r.Host.AutoRuntimeEnabled=false;r.Host.NavBusy=false;r.Until(Phase.Leaving);
});
Test("transport failure recovers independently after ordinary retries are exhausted",()=>{
    var r=RecoveryApproach(retries:0);r.Until(Phase.Recovering);r.Until(Phase.ReentryDelay);
    Check(r.Engine.Active && r.Engine.ReentriesAttempted==0 && r.Host.Commands.Contains("/pdr leaveduty") && r.Engine.RoundsCompleted==0,
        "exhausted allowance blocked transport recovery or changed ordinary budget");
});
Test("dual recovery switches regions when the failed region allowance is exhausted",()=>{
    var r=RecoveryApproach(retries:0,mode:CompletionAction.SingleWorldDualIsland);
    r.Host.EntryFates=[];r.Until(Phase.Recovering);r.Until(Phase.EvaluatingWait);
    Check(r.Engine.Active && r.Engine.RunningIsland==EntryIsland.North && r.Engine.RoundsCompleted==0 && r.Host.Commands.Contains("/pdrfe ocn"),
        "exhausted south recovery did not try north");
});
Test("ordinary recovery quota remains finite while transport faults get a separate recovery",()=>{
    var r=RecoveryApproach(retries:1);r.Until(Phase.Recovering);r.Until(Phase.EvaluatingWait);
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.Recovering);r.Until(Phase.ReentryDelay);
    Check(r.Engine.Active && r.Engine.ReentriesAttempted==1 && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,
        "failed visit reset ordinary budget or blocked fault recovery");
});
Test("recovery stop and user exit request have distinct non-restarting outcomes",()=>{
    var stopped=RecoveryApproach();stopped.Until(Phase.Recovering);stopped.Engine.Stop(stopped.Time);stopped.Step(30);
    Check(stopped.Engine.State==Phase.Idle && !stopped.Host.Commands.Contains("/pdr leaveduty"),"stop continued recovery");
    var exiting=RecoveryApproach();exiting.Until(Phase.Recovering);exiting.Engine.RequestExit();exiting.Until(Phase.Completed);
    Check(exiting.Host.Commands.Count(c=>c.StartsWith("/pdrfe "))==1 && exiting.Engine.RoundsCompleted==0,"requested exit reentered or counted reward");
});
Test("automatic recovery never hides a different-character safety failure",()=>{
    var r=RecoveryApproach();r.Host.Game=r.Host.Game with {CharacterId=999};r.Step();
    Check(r.Engine.State==Phase.Faulted && r.Engine.RecoveryCount==0,"different character was automatically controlled");
});
Test("death camp confirmation excludes resurrection invitations and unrelated confirmations",()=>{
    Check(CampReturnPrompt.Matches("要返回到返回点吗？") && CampReturnPrompt.Matches("是否返回营地？"),"death return prompt rejected");
    foreach(var text in new[]{"是否接受复活术？","是否离开副本返回营地？","是否购买物品？","是否返回？",""})
        Check(!CampReturnPrompt.Matches(text),"unrelated dialog accepted");
});
Test("death during own treasure search returns to camp and resumes the saved candidate pool",()=>{
    foreach(var island in Enum.GetValues<EntryIsland>())
    {
        var r=ReadyResilient(island);var truth=PotPoints.For(r.Host.Game.Territory,PotSide.South)[8];
        r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.AwaitingHint);var count=r.Engine.CandidateCount;
        ReviveSelf(r);r.Until(Phase.AwaitingHint);
        Check(r.Engine.DeathsRecovered==1 && r.Engine.CandidateCount==count && r.Host.ReviveRequests==1 &&
            r.Host.Commands.All(c=>c!="/pdr leaveduty"),"revival reset pool or abandoned treasure");
        SolveSelf(r,truth);SelfOpen(r);r.Until(Phase.EvaluatingWait);
        Check(r.Engine.CoffersOpened==1 && r.Engine.RoundsCompleted==1,"resumed search did not complete");
    }
});
Test("death during a continuation retains the twenty-point pool and already opened coffer count",()=>{
    var r=ReadyResilient(EntryIsland.North);r.Hint(new(HintKind.Found));SelfOpen(r,true);
    r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);Check(r.Engine.CandidateCount==20,"setup missing reroll");
    ReviveSelf(r);r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==20 && r.Engine.CoffersOpened==1 && r.Engine.RoundsCompleted==0 && r.Engine.DeathsRecovered==1,
        "revival converted reroll into a new primary pot or reset success count");
});
Test("death after discovering a chest returns to its known location rather than counting a reward",()=>{
    var r=ReadyResilient(EntryIsland.North);r.Hint(new(HintKind.Found));var original=r.Host.Game.Position;
    r.Host.PotObject=new(555,original,2014742u, true,false,true);ReviveSelf(r);r.Until(Phase.Opening);
    Check(r.Host.MoveEngines.Last()=="Navex" && r.Host.StopEngines.Last()=="Navex","revival used wrong navigator");
    Check(Vector3.Distance(r.Host.Game.Position,original)<4 && r.Engine.CoffersOpened==0,"death counted a chest or abandoned discovery location");
    SelfOpen(r);Check(r.Engine.CoffersOpened==1,"returned discovery could not be opened");
});
Test("death with lost treasure status recovers by reentry without a fictitious completed pot",()=>{
    var r=ReadyResilient();r.Host.AutoReviveArrival=true;r.Host.Game=r.Host.Game with {Dead=true,HasTreasureStatus=false};r.Step();
    r.Step(5);r.Step();r.Step(5);r.Until(Phase.EvaluatingWait);
    Check(r.Engine.Active && r.Engine.DeathsRecovered==1 && r.Engine.CoffersOpened==0 && r.Engine.RoundsCompleted==0 &&
        r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"lost treasure after death was counted or stopped");
});
Test("another player's early resurrection prevents sending a Return request to a living player",()=>{
    var r=ReadyResilient();r.Host.Game=r.Host.Game with {Dead=true};r.Step();r.Step(2);
    r.Host.Game=r.Host.Game with {Dead=false};r.Step();r.Step(5);r.Until(Phase.AwaitingHint);
    Check(r.Host.ReviveRequests==0 && r.Engine.DeathsRecovered==1,"sent Return after external resurrection");
});
Test("death return waits at bounded request intervals and stays active if no revival occurs",()=>{
    var r=ReadyResilient();r.Host.Game=r.Host.Game with {Dead=true};r.Step();r.Step(4);
    Check(r.Host.ReviveRequests==0,"return requested before death settled");
    for(var i=0;i<120;i++)r.Step();
    Check(r.Engine.State==Phase.Reviving && r.Engine.Active && r.Host.ReviveRequests<=13 &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"unconfirmed revival stopped or spammed requests");
});
Test("stopping during death recovery prevents any later return or automatic restart",()=>{
    var r=ReadyResilient();r.Host.Game=r.Host.Game with {Dead=true};r.Step();r.Engine.Stop(r.Time);r.Step(40);
    Check(r.Engine.State==Phase.Idle && r.Host.ReviveRequests==0,"stopped death recovery continued");
});
Test("revival at village reenters only after confirming alive and stable",()=>{
    var r=ReadyResilient();r.Host.Game=r.Host.Game with {Dead=true,HasTreasureStatus=false};r.Step();
    r.Host.Game=r.Host.Game with {Dead=false,Territory=1278,Position=VillageCoordinates.Anchor};r.Step();r.Step(5);r.Until(Phase.EvaluatingWait);
    Check(r.Engine.Active && r.Engine.RoundsCompleted==0 && r.Host.Commands.Contains("/pdrfe ocs"),"village revival did not resume entry");
});
Test("accepted mount waits for actual mounted state before dynamic navigation",()=>{
    var r=ReadySelf();r.Host.MountAccepted=true;var moves=r.Host.Moves.Count;
    var truth=PotPoints.For(1252,PotSide.South)[8];r.Hint(HintToward(truth,r.Host.Game.Position));r.Step();
    Check(r.Host.MountRequests>=1 && r.Host.Moves.Count==moves,"mount and navigation were issued together");
    r.Host.Game=r.Host.Game with {Casting=true};r.Step(2);
    Check(r.Host.Moves.Count==moves,"mount cast interrupted by navigation");
    r.Host.Game=r.Host.Game with {Casting=false,Mounted=true};r.Step();r.Step();
    Check(r.Host.Moves.Count==moves+1,"confirmed mounted state did not start navigation");
});
Test("accepted mount without mounted state has bounded retries and falls back to walking",()=>{
    var r=ReadySelf();r.Host.MountAccepted=true;var requests=r.Host.MountRequests;var moves=r.Host.Moves.Count;
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));
    for(var i=0;i<20 && r.Host.Moves.Count==moves;i++)r.Step();
    Check(r.Host.MountRequests-requests==3 && r.Host.Moves.Count==moves+1 && r.Engine.Active,"mount wait loop was unbounded");
});
Test("disabled mounting emits no mount requests while search remains functional",()=>{
    var r=new Rig();r.Start(SelfTreasure() with {UseMount=false});r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.AwaitingHint);
    r.Host.MountAccepted=true;r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));r.Step();
    Check(r.Host.MountRequests==0 && r.Host.Moves.Count>0,"disabled mount was invoked");
});
Rig MountedProbe(EntryIsland island=EntryIsland.South,bool second=false,double deadline=600)
{
    var r=new Rig();var zone=PotZones.For(island);
    r.Host.Game=r.Host.Game with {Territory=zone.Territory,ActiveFates=[zone.SouthFate]};
    r.Start(SelfTreasure(island) with {TreasureRoundSeconds=deadline});
    r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true,Mounted=!second};
    r.Until(Phase.AwaitingHint);
    if(second)
    {
        r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Host.PotObject=null;
        r.Host.Game=r.Host.Game with {Mounted=true};
        r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    }
    Check(r.Host.Game.Mounted,"dismounted to use the item");
    return r;
}
foreach(var island in new[]{EntryIsland.South,EntryIsland.North})
foreach(var second in new[]{false,true})
foreach(var retryCase in new[]{false,true})
Test($"mounted probing {island} continuation={second} retryCase={retryCase} retains saddle until chest",()=>{
    var r=MountedProbe(island,second);
    var mounts=r.Host.MountRequests;var down=r.Host.Dismounts;
    r.Host.MountAccepted=r.Host.AutoMountArrival=true;
    var invalid=0;if(retryCase)r.Host.PathFor=p=>invalid++==0?[]:[p];
    var truth=PotPoints.For(r.Host.Game.Territory,second?PotSide.Reroll:PotSide.South)[4];
    var uses=r.Host.ItemUses;
    for(int n=0;n<20 && r.Engine.State==Phase.AwaitingHint;n++)
    {
        var at=r.Time;
        r.Hint(HintToward(truth,r.Host.Game.Position));
        if(r.Engine.State==Phase.Opening)break;
        r.Until(Phase.AwaitingHint);
        Check(r.Time-at>=6 && r.Host.Game.Mounted && !r.Host.NavigationBusy,"probe too early, moving or on foot");
    }
    Check(r.Engine.State==Phase.Opening && r.Host.ItemUses>uses && r.Host.Dismounts==down &&
        r.Host.MountRequests==mounts && (!retryCase || invalid>1),"unexpected remount or approach");
    r.Host.PotObject=new(222,r.Host.Game.Position,2014742u,true,false,true);
    r.Host.OnPotInteraction=()=>Check(!r.Host.Game.Mounted,"interacted while mounted");
    SelfOpen(r);
    Check(r.Host.Dismounts==down+1 && r.Engine.CoffersOpened==(second?2:1),"missing verified chest");
});
Test("mounted timeout keeps previous hint valid before and after dismount",()=>{
    foreach(var after in new[]{false,true})
    {
        var r=MountedProbe();var id=r.Engine.ProbeId;
        r.Step(9);Check(r.Engine.PendingMountedRetry(r.Host.Game) && r.Host.Game.Mounted,"missing late reply window");
        if(after)r.Step();
        Check(r.Host.Game.Mounted!=after,"unexpected dismount timing");
        r.Hint(new(HintKind.Found));r.Step(3);
        Check(r.Host.ItemUses==1 && r.Engine.ProbeId==id && !r.Engine.PendingMountedRetry(r.Host.Game),"late found duplicated request");
        SelfOpen(r);Check(r.Engine.CoffersOpened==1,"late discovery lost");
    }
});
Test("mounted timeout cannot exhaust a candidate without confirmed hints",()=>{
    var r=MountedProbe();
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));
    r.Until(Phase.AwaitingHint);
    var candidateCount=r.Engine.CandidateCount;var old=r.Engine.ProbeId;
    r.Step(9);r.Step();r.Step(2);
    Check(!r.Host.Game.Mounted && r.Host.Dismounts==1 && r.Engine.ProbeId==old+1,"no confirmed on-foot fallback");
    r.Engine.HandleHint(new(HintKind.Found),r.Engine.RunId,old,r.Time,r.Time);
    Check(r.Engine.State==Phase.AwaitingHint,"obsolete reply accepted");
    r.Step(9);r.Until(Phase.AwaitingHint);
    r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));
    Check(r.Engine.CandidateExclusions==0 && r.Engine.CandidateCount<=candidateCount &&
        r.Host.Notices.Any(s=>s.Contains("累计探测1/3")),"missing replies counted as failed probes");
});
Test("mounted retry waits for combat, travel and external navigation then stops at four uses",()=>{
    var r=MountedProbe();r.Step(9);
    r.Host.Game=r.Host.Game with {InCombat=true};r.Step(3);
    r.Host.Game=r.Host.Game with {InCombat=false};r.Host.NavBusy=true;r.Step(3);
    Check(r.Host.Game.Mounted && r.Host.ItemUses==1 && r.Host.NavBusy,"unsafe retry");
    r.Host.NavBusy=false;r.Host.TravelBusyValue=true;r.Step(3);
    Check(r.Host.Game.Mounted && r.Host.ItemUses==1,"travel interrupted by fallback");
    r.Host.TravelBusyValue=false;r.Until(Phase.Faulted);
    Check(r.Host.ItemUses==4 && r.Host.Dismounts==1 && r.Engine.CandidateExclusions==0,"unbounded fallback");
});
Test("mounted retry cannot reissue until a real dismount or exhaust the candidate",()=>{
    var r=MountedProbe();r.Host.DismountAccepted=false;r.Until(Phase.Faulted);
    Check(r.Host.Dismounts==3 && r.Host.ItemUses==1 && r.Engine.CandidateExclusions==0,"repeated item without dismount");
});
Test("walking start, one mount, no remount between consecutive probes",()=>{
    var r=ReadySelf();var before=r.Host.MountRequests;
    Check(!r.Host.Game.Mounted && r.Host.ItemUses==1,"started mounted");
    r.Host.MountAccepted=r.Host.AutoMountArrival=true;
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.MountRequests==before+1 && r.Host.Game.Mounted,"failed to retain the first mount");
    r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));r.Until(Phase.AwaitingHint);
    Check(r.Host.MountRequests==before+1 && r.Host.Game.Mounted && r.Host.ItemUses==3,"unnecessary remount");
});
Test("mounted timeout never overrides a stop or extends the round",()=>{
    var r=MountedProbe();r.Step(9);r.Engine.Stop(r.Time);r.Hint(new(HintKind.Found));r.Step(20);
    Check(r.Engine.State==Phase.Idle && r.Host.ItemUses==1 && r.Host.Game.Mounted,"stopped probe resumed");
    var a=MountedProbe(deadline:60);a.Step(9);a.Step();a.Step(2);a.Step(43);
    Check(a.Engine.State==Phase.AbandoningTreasure && a.Engine.CoffersOpened==0,"fallback reset round deadline");
});
Test("mounted timeout near danger does not dismount or retry",()=>{
    var r=MountedProbe(EntryIsland.North);r.Step(9);
    r.Host.Zones=[new(r.Host.Game.Position,15)];r.Step(2);r.Step(2);
    Check(r.Host.Game.Mounted && r.Host.ItemUses==1 && r.Engine.CandidateExclusions==0,"unsafe fallback");
    r.Host.Zones.Clear();r.Step();r.Step(2);
    Check(!r.Host.Game.Mounted && r.Host.ItemUses==2,"safe fallback failed");
});
Test("mounted arrival rechecks height before probing",()=>{
    var r=MountedProbe();r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));
    r.Until(Phase.Probe);r.Host.Game=r.Host.Game with {Position=r.Host.Game.Position+Vector3.UnitY*12};
    r.Step(7);
    Check(r.Engine.State==Phase.SearchingCandidates && r.Host.ItemUses==1 && r.Host.Game.Mounted,"probed wrong floor");
});
Test("mount instant success also waits until the next actual game snapshot",()=>{
    var r=ReadySelf();r.Host.MountAccepted=r.Host.AutoMountArrival=true;var moves=r.Host.Moves.Count;
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[8],r.Host.Game.Position));r.Step();
    Check(r.Host.Moves.Count==moves,"same-frame mount result treated as mounted");
    r.Step();r.Step();Check(r.Host.Moves.Count==moves+1,"next mounted snapshot was ignored");
});
Test("local reward classifier accepts own system receipts but rejects chat and other players",()=>{
    Check(PotReward.IsSelfReward(0x39,0,0,"获得了1,000金币。","本人"),"own currency rejected");
    Check(PotReward.IsSelfReward(0x3E,0,0,"本人获得了魔晶石。","本人"),"own named loot rejected");
    foreach(var channel in new ushort[]{0x0A,0x0E,0x38})
        Check(!PotReward.IsSelfReward(channel,1,0,"获得了1,000金币。","本人"),"chat/echo became a reward");
    Check(!PotReward.IsSelfReward(0x3E,4,0,"他人获得了魔晶石。","本人") &&
        !PotReward.IsSelfReward(0x39,0,0,"他人获得了魔晶石。","本人"),"other player's loot confirmed");
});
Test("event-object coffer with fresh own rewards and lost buff confirms opening without a Treasure flag",()=>{
    var r=ReadySelf(EntryIsland.North);r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;
    r.Host.PotObject=new(1073752458,r.Host.Game.Position,2014742u, true,false,true);r.Step(2);
    Check(r.Host.DynamicInteractions>0 && r.Engine.CoffersOpened==0,"interaction alone was counted");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();
    r.Hint(new(HintKind.Reward));r.Until(Phase.AfterOpening);r.Until(Phase.EvaluatingWait);
    Check(r.Engine.CoffersOpened==1 && r.Engine.RoundsCompleted==1,"EventObj reward sequence did not settle");
});
Test("reward before any interaction does not confirm a chest",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Hint(new(HintKind.Reward));
    r.Host.MissingPot=true;r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step(15);
    Check(r.Engine.CoffersOpened==0 && r.Engine.State==Phase.Opening,"unrelated earlier reward counted");
});
Test("island coin receipt with continuing treasure status requires coffer transition or second chance",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(2);
    r.Hint(new(HintKind.IslandReward));r.Step();
    Check(r.Engine.CoffersOpened==0,"reward without any transition counted immediately");
    r.Host.MissingPot=true;r.Step();r.Until(Phase.AfterOpening);
    Check(r.Engine.CoffersOpened==1,"reward plus disappearance did not confirm EventObj");
    r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==20 && r.Engine.RoundsCompleted==0,"event chest with continuation was abandoned");
});
Test("expired reward evidence cannot turn a later disappearance into a completed coffer",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(2);r.Hint(new(HintKind.Reward));r.Step(17);
    r.Host.MissingPot=true;r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();
    Check(r.Engine.CoffersOpened==0,"stale reward confirmed a later unrelated transition");
});
Test("stale reward from a prior run is rejected even after a valid current interaction",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(2);
    r.Engine.HandleHint(new(HintKind.Reward),r.Engine.RunId-1,r.Engine.ProbeId,r.Time,r.Time);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();
    Check(r.Engine.CoffersOpened==0,"prior-run reward leaked into current coffer");
});Test("death confirmation matches the verified game Addon111 prompt and excludes homepoint changes",()=>{
    Check(CampReturnPrompt.Matches("陷入无法战斗状态。要传送到返回点吗？当前返回点：调查队营地"),"verified Addon111 did not match");
    foreach(var text in new[]{"要将这里设置为返回点吗？","当前返回点为营地。要更改返回点吗？","返回点没有设在本区。任务中返回会导致任务失败。"})
        Check(!CampReturnPrompt.Matches(text),"unrelated homepoint dialog accepted");
});
Test("event reward emitted immediately during interaction is bound to the reserved target",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;
    r.Host.OnPotInteraction=()=>{r.Hint(new(HintKind.Reward));r.Host.Game=r.Host.Game with {HasTreasureStatus=false};};
    r.Until(Phase.AfterOpening);
    Check(r.Engine.CoffersOpened==1,"immediate interaction reward was lost");
});
Test("multiple own reward receipts for one EventObj are counted as one opened coffer",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(2);
    for(var i=0;i<6;i++)r.Hint(new(HintKind.Reward));
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Until(Phase.AfterOpening);r.Until(Phase.EvaluatingWait);
    Check(r.Engine.CoffersOpened==1 && r.Engine.RoundsCompleted==1,"one coffer's multiple rewards were double counted");
});Test("queued reward preceding a repeated interaction is still correlated to the same coffer",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(2);var receivedAt=r.Time+.1;
    r.Step(3);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();
    r.Engine.HandleHint(new(HintKind.Reward),r.Engine.RunId,r.Engine.ProbeId,receivedAt,r.Time);
    r.Until(Phase.AfterOpening);
    Check(r.Engine.CoffersOpened==1,"a later reinteraction discarded an already queued receipt");
});Test("recovery never sends duty exit while the island native load state remains unready",()=>{
    var r=RecoveryApproach();r.Until(Phase.Recovering);r.Host.IslandTeleportReady=false;r.Step(150);
    Check(r.Engine.Active && r.Engine.State==Phase.Recovering && !r.Host.Commands.Contains("/pdr leaveduty"),"exit sent while native load was unready");
    r.Host.IslandTeleportReady=true;r.Until(Phase.Leaving);
});DeathReturnView ReturnView() => new(true,true,false,false,false,false,"",null);
Test("dead return no longer depends on absent or unrecognized AgentRevive states",()=>{
    foreach(var state in new int?[]{null,0,1,2,3,4,99,int.MaxValue})
        Check(DeathReturnPolicy.Decide(ReturnView() with {AgentState=state})==DeathReturnDecision.RequestReturn,
            "dead actor blocked on diagnostic agent state "+state);
});
Test("a ready verified camp-return confirmation takes precedence over native agent state",()=>{
    foreach(var state in new int?[]{null,0,1,2,3,99})
    {
        var view=ReturnView() with {DialogVisible=true,ButtonReady=true,Prompt="陷入无法战斗状态。要传送到返回点吗？当前返回点：调查队营地",AgentState=state};
        Check(DeathReturnPolicy.Decide(view)==DeathReturnDecision.ConfirmReturn,"ready return dialog blocked by agent");
    }
});
Test("dead return waits for the actual confirmation button without resending through that dialog",()=>{
    var view=ReturnView() with {DialogVisible=true,ButtonReady=false,Prompt="要返回到返回点吗？"};
    Check(DeathReturnPolicy.Decide(view)==DeathReturnDecision.Wait,"disabled confirmation was clicked or resent");
    Check(DeathReturnPolicy.Decide(view with {ButtonReady=true})==DeathReturnDecision.ConfirmReturn,"ready button was not confirmed");
});
Test("dead return never clicks a resurrection invitation or an unrelated confirmation",()=>{
    foreach(var prompt in new[]{"是否接受复活术？","要将这里设置为返回点吗？","是否购买物品？","是否离开副本返回营地？",""})
        Check(DeathReturnPolicy.Decide(ReturnView() with {DialogVisible=true,ButtonReady=true,Prompt=prompt,AgentState=2})==DeathReturnDecision.Wait,
            "unrelated visible dialog was bypassed or clicked");
});
Test("dead return primary character and transition conditions always override UI and agent values",()=>{
    var ready=ReturnView() with {DialogVisible=true,ButtonReady=true,Prompt="要返回到返回点吗？",AgentState=2};
    foreach(var view in new[]{ready with {Dead=false},ready with {InIsland=false},ready with {Zoning=true},ready with {Casting=true}})
        Check(DeathReturnPolicy.Decide(view)==DeathReturnDecision.Wait,"primary return guard ignored");
});
Test("dead return UI policy follows request then confirm then living without a second Return",()=>{
    var view=ReturnView() with {AgentState=0};
    Check(DeathReturnPolicy.Decide(view)==DeathReturnDecision.RequestReturn,"first request blocked");
    view=view with {DialogVisible=true,ButtonReady=true,Prompt="陷入无法战斗状态。要传送到返回点吗？",AgentState=null};
    Check(DeathReturnPolicy.Decide(view)==DeathReturnDecision.ConfirmReturn,"confirmation blocked");
    Check(DeathReturnPolicy.Decide(view with {Dead=false,DialogVisible=false})==DeathReturnDecision.Wait,"living actor received Return");
});
Test("manual resurrection after repeated unavailable return calls is recorded as observation with zero requests",()=>{
    var r=ReadyResilient();r.Host.ReviveCallInvoked=false;r.Host.Game=r.Host.Game with {Dead=true,HasTreasureStatus=false};r.Step();
    for(var i=0;i<65;i++)r.Step();
    Check(r.Engine.Active && r.Engine.State==Phase.Reviving && r.Host.ReviveRequests>0 && r.Engine.ReviveRequestsIssued==0,"unavailable attempts were counted as invoked requests");
    r.Host.Game=r.Host.Game with {Dead=false};r.Step();r.Step(5);
    Check(r.Engine.DeathsRecovered==1 && r.Engine.ReviveRequestsIssued==0 &&
        r.Host.Notices.Any(n=>n.Contains("本插件未发出返回/确认")),"manual resurrection was mislabeled automatic");
});
Test("issued return requests are tracked separately from actual resurrection",()=>{
    var r=ReadyResilient();r.Host.Game=r.Host.Game with {Dead=true};r.Step();r.Step(5);
    Check(r.Engine.ReviveRequestsIssued==1 && r.Engine.DeathsRecovered==0 && r.Engine.State==Phase.Reviving,
        "request invocation was treated as actual revival");
    r.Host.Game=r.Host.Game with {Dead=false};r.Step();r.Step(5);
    Check(r.Engine.DeathsRecovered==1 && r.Host.Notices.Any(n=>n.Contains("不代表自动复活已成功")),
        "alive observation claimed unverified automatic success");
});
Test("new manual run resets observed revivals and return invocation counters",()=>{
    var r=ReadyResilient();ReviveSelf(r);r.Until(Phase.AwaitingHint);
    Check(r.Engine.ReviveRequestsIssued==1 && r.Engine.DeathsRecovered==1,"setup did not observe a revival");
    r.Engine.Stop(r.Time);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Start(SelfTreasure() with {AutoRecoverNoTreasure=true,AutoRevive=true});
    Check(r.Engine.ReviveRequestsIssued==0 && r.Engine.DeathsRecovered==0,"prior run counters leaked into next session");
});Test("late Linker data resumes initial long-wait assessment on either island",()=>
{
    foreach(var island in Enum.GetValues<EntryIsland>())
    {
        var r=FirstCycle(Cycle(island:island));r.Step(65);r.Step(120);
        Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.Active && r.Host.Moves.Count==0 &&
            r.Host.IslandCrystalCalls==0 && !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")),"missing timer abandoned assessment or guessed a trip");
        NextTimer(r,Rig.Unix+1500);r.Step(2);
        Check(r.Engine.State==Phase.EvaluatingWait,"one late sample triggered departure");
        r.Step(2);Check(r.Engine.State==Phase.PreparingExit && r.Engine.ReentriesAttempted==1 &&
            r.Engine.RoundsCompleted==0,"late stable timer did not resume the original search");
    }
});
Test("late short wait keeps island and preserves configured preposition time",()=>
{
    var r=FirstCycle(Cycle(threshold:900) with {PrepositionSeconds=300});r.Step(65);
    NextTimer(r,Rig.Unix+(long)r.Time+500);r.Until(Phase.Choosing);r.Step();
    Check(r.Engine.State==Phase.Choosing && r.Engine.ReentriesAttempted==0 && r.Host.Moves.Count==0 &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"short wait started too early or retried");
    r.Step(190);Check(r.Engine.State==Phase.Choosing,"left before the configured lead time");
    r.Step(10);Check(r.Engine.State==Phase.Teleporting,"did not depart when the lead time arrived");
});
Test("late data after completed treasure resumes evaluation without another pot",()=>
{
    var r=FinishedCycle(Cycle());r.Step(65);NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
    Check(r.Engine.RoundsCompleted==1 && r.Engine.ReentriesAttempted==1,"late post-treasure timer required another round or reset counters");
});
Test("late timer on a retry preserves the used allowance and absolute baseline",()=>
{
    var r=FirstCycle(Cycle(retries:2));NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    r.Host.Linker=new(false,"",[],"sync pending");r.Step(65);NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);Check(r.Engine.ReentriesAttempted==2,"late retry data reset the allowance or mistook elapsed time for improvement");
    r.Until(Phase.EvaluatingWait);r.Host.Linker=new(false,"",[],"sync pending");r.Step(65);
    NextTimer(r,Rig.Unix+1500);r.Until(Phase.Choosing);
    for(var i=0;i<10;i++)r.Step(2);
    Check(r.Engine.Active && r.Engine.ReentriesAttempted==2 && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==2,
        "exhausted search was restarted by recovering timers");
});
Test("changing fingerprints can settle after the old sixty-second cutoff",()=>
{
    var r=FirstCycle(Cycle());
    for(var i=0;i<80;i++){NextTimer(r,Rig.Unix+1500,key:i.ToString());r.Step();}
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.ReentriesAttempted==0,"unstable data abandoned evaluation or authorized exit");
    NextTimer(r,Rig.Unix+1500,key:"finally-stable");r.Until(Phase.PreparingExit);
    Check(r.Engine.ReentriesAttempted==1,"late stable fingerprint was not evaluated");
});
Test("expired and incomplete data can recover without manual restart",()=>
{
    foreach(var incomplete in new[]{false,true})
    {
        var r=FirstCycle(Cycle());
        if(incomplete)r.Host.Linker=new(true,"x",[new(1977,Rig.Unix,0,false)],"one row");
        else NextTimer(r,Rig.Unix-10);
        r.Step(65);NextTimer(r,Rig.Unix+1500);r.Until(Phase.PreparingExit);
        Check(r.Engine.ReentriesAttempted==1,"invalid data permanently disabled long-wait assessment");
    }
});
Test("actual FATE takes priority after prolonged missing timers",()=>
{
    var r=FirstCycle(Cycle());r.Step(65);NextTimer(r,Rig.Unix+1500);
    r.Host.Game=r.Host.Game with {ActiveFates=[1976]};r.Until(Phase.Fighting);
    Check(r.Engine.ReentriesAttempted==0 && r.Host.ObservedFate==1976 &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"late timer overrode an actual FATE");
});
Test("late data cannot interrupt treasure casting combat navigation or external ownership",()=>
{
    for(var guard=0;guard<5;guard++)
    {
        var r=FirstCycle(Cycle());r.Step(65);NextTimer(r,Rig.Unix+1500);
        r.Host.Game=r.Host.Game with {HasTreasureStatus=guard==0,Casting=guard==1,InCombat=guard==2};
        r.Host.NavBusy=guard==3;r.Host.AutoRuntimeEnabled=guard==4;r.Step(90);
        Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.ReentriesAttempted==0 &&
            !r.Host.Commands.Contains("/pdr leaveduty"),"late data interrupted protected activity");
        r.Host.Game=r.Host.Game with {HasTreasureStatus=false,Casting=false,InCombat=false};
        r.Host.NavBusy=r.Host.AutoRuntimeEnabled=false;r.Until(Phase.PreparingExit);
    }
});
Test("late data keeps independent south and north budgets in dual mode",()=>
{
    var r=FirstCycle(Dual(first:EntryIsland.South,retries:0));
    r.Host.Game=r.Host.Game with {ZoneServerId=100};r.Step(65);NextTimer(r,Rig.Unix+1500);
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);
    Check(r.Engine.RunningIsland==EntryIsland.North,"late south data did not switch to north after exhaustion");
    r.Host.Game=r.Host.Game with {ZoneServerId=200};r.Host.Linker=new(false,"",[],"sync pending");r.Step(65);
    NextTimer(r,Rig.Unix+1000);r.Until(Phase.Choosing);r.Step(20);
    Check(r.Engine.RunningIsland==EntryIsland.North && r.Engine.Active &&
        r.Host.Commands.Count(c=>c=="/pdr leaveduty")==1,"late north data caused repeated switches");
});
Test("missing timer notice is bounded and manual stop cancels late data handling",()=>
{
    var r=FirstCycle(Cycle());
    for(var i=0;i<180;i++)r.Step();
    Check(r.Host.Notices.Count(n=>n.Contains("计时稳定后自动评估"))==1,"timer absence spammed chat");
    r.Engine.Stop(r.Time);var count=r.Host.Commands.Count;NextTimer(r,Rig.Unix+1500);r.Step(20);
    Check(r.Engine.State==Phase.Idle && r.Host.Commands.Count==count,"late data restarted a stopped run");
});
Test("blocked valid treasure resumes after manual arrival without dropping candidates",()=>{
    var r=ReadySelf();var truth=PotPoints.For(1252,PotSide.South)[8];r.Host.AutoArrive=false;
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.TreasureBlocked,2400);
    var count=r.Engine.CandidateCount;var moves=r.Host.Moves.Count;r.Step(120);
    Check(r.Engine.Active && r.Engine.CandidateCount==count && r.Host.Moves.Count==moves && !r.Host.Commands.Contains("/pdr leaveduty"),"blocked search spammed moves or left");
    r.Host.Game=r.Host.Game with {Position=truth};r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==count && r.Engine.CandidateExclusions==0,"manual arrival lost candidate history");
});
Test("unplanned island return recovers without counting a treasure round",()=>{
    var r=ReadyResilient();r.Host.EntryFates=[];r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor,HasTreasureStatus=false};r.Step();
    Check(r.Engine.State==Phase.ReturningFromIsland,"unexpected village return stopped automation");
    r.Until(Phase.ReentryDelay);Check(r.Engine.RoundsCompleted==0 && r.Engine.CoffersOpened==0,"forced return claimed treasure");
    r.Until(Phase.EvaluatingWait);
});
Test("village recovery protects remaining status and respects explicit exit",()=>{
    var r=ReadyResilient();r.Host.Game=r.Host.Game with {Territory=1278};r.Step();r.Step(120);
    Check(r.Engine.State==Phase.ReturningFromIsland,"treasure status ignored after forced return");
    r.Engine.RequestExit();r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();r.Step(10);
    Check(r.Engine.State==Phase.Idle,"explicit exit caused reentry");
});
Test("blocked treasure cannot execute requested island exit before status ends",()=>{
    var r=ReadyResilient();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.TreasureBlocked,2400);r.Engine.RequestExit();r.Step(120);
    Check(r.Engine.State==Phase.TreasureBlocked && !r.Host.Commands.Contains("/pdr leaveduty"),"blocked treasure was interrupted");
});
Test("stalled candidate uses projected local steps without probing an intermediate",()=>{
    var r=ReadySelf();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));var start=r.Host.Moves.Count;
    var origin=r.Host.Game.Position;var uses=r.Host.ItemUses;for(var i=0;i<38;i++)r.Step();var path=r.Host.Moves.Skip(start).Take(3).ToArray();
    Check(path.Length==3 && path.Distinct().Count()==3 && path.Skip(1).All(p=>p.Y==origin.Y && Vector3.Distance(p,origin)<10) && r.Host.ItemUses==uses,"invalid sidestep or probed en route");
});Test("death return uses raw prompt when displayed node is empty",()=>{
    var text=CampReturnPrompt.ChooseText("","陷入无法战斗状态。要传送到返回点吗？当前返回点：营地");
    Check(DeathReturnPolicy.Decide(new(true,true,false,false,true,true,text,4))==DeathReturnDecision.ConfirmReturn,"raw death prompt rejected");
});
Test("death return fallback never authorizes an unrelated raw prompt",()=>{
    foreach(var text in new[]{"要将这里设置为返回点吗？","接受复活术吗？","要离开副本吗？",""})
        Check(DeathReturnPolicy.Decide(new(true,true,false,false,true,true,CampReturnPrompt.ChooseText("",text),4))==DeathReturnDecision.Wait,"unrelated fallback clicked");
});Test("blocked treasure automatically takes mesh waypoint and resumes probing",()=>{
    var r=ReadySelf();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.TreasureBlocked,2400);
    var count=r.Engine.CandidateCount;r.Host.AutoArrive=true;r.Host.RecoveryOffset=true;
    r.Until(Phase.AwaitingHint,150);
    Check(r.Host.ApproachQueries>0 && r.Engine.CandidateExclusions==0 && r.Engine.CandidateCount==count,"automatic waypoint recovery lost candidates or required manual movement");
    Check(r.Host.QueryEngines.All(n=>n=="Navex") && r.Host.MoveEngines.Last()=="Navex","wrong mesh or waypoint navigator");
});
Test("automatic recovery rejects distant and wrong-floor query results",()=>{
    foreach(var point in new[]{new Vector3(9000,0,9000),new Vector3(float.NaN,0,0)}){
        var r=ReadySelf();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
        r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.TreasureBlocked,2400);
        var moves=r.Host.Moves.Count;r.Host.RecoveryPoint=point;r.Step(20);
        Check(r.Engine.State==Phase.TreasureBlocked && r.Host.Moves.Count==moves && r.Engine.CandidateExclusions==0,"invalid mesh fallback moved character");
    }
});
Test("blocked treasure cancels stale navigation before querying an automatic waypoint",()=>{
    var r=ReadyResilient();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.TreasureBlocked,2400);
    var count=r.Engine.CandidateCount;var stops=r.Host.NavStops;r.Host.NavBusy=true;r.Step(20);
    Check(r.Host.NavStops>stops && r.Host.NavStops-stops<=5 && r.Engine.CandidateCount==count &&
        !r.Host.Commands.Contains("/pdr leaveduty"),"blocked treasure did not clear stale navigation safely");
    r.Host.NavBusy=false;r.Host.RecoveryOffset=true;r.Host.AutoArrive=true;r.Until(Phase.AwaitingHint,150);
});
Test("missing recovery mesh backs off without losing treasure or leaving island",()=>{
    var r=ReadySelf();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.TreasureBlocked,2400);
    for(var i=0;i<600;i++)r.Step();
    Check(r.Host.ApproachQueries>=2 && r.Host.ApproachQueries<30 && r.Engine.Active && r.Engine.CandidateExclusions==0 &&
        !r.Host.Commands.Contains("/pdr leaveduty"),$"mesh recovery spammed or interrupted treasure {r.Host.ApproachQueries} {r.Engine.State}");
});
Test("manual stop cancels automatic recovery attempts",()=>{
    var r=ReadySelf();r.Host.AutoArrive=false;var truth=PotPoints.For(1252,PotSide.South)[8];
    r.Hint(HintToward(truth,r.Host.Game.Position));r.Until(Phase.TreasureBlocked,2400);
    r.Engine.Stop(r.Time);var queries=r.Host.ApproachQueries;r.Host.RecoveryOffset=true;r.Step(300);
    Check(r.Host.ApproachQueries==queries && r.Engine.State==Phase.Idle,"stop failed to cancel recovery");
});string ObservedRevivePrompt()
{
    using var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("death-return-prompt.json")!;
    using var json=System.Text.Json.JsonDocument.Parse(stream);
    return json.RootElement.GetProperty("Node").GetString()!;
}
Test("native north start-point prompt is recognized with revive ownership",()=>{
    var text=ObservedRevivePrompt();
    Check(!CampReturnPrompt.Matches(text),"fixture would not reproduce old missing prompt bug");
    Check(CampReturnPrompt.Matches(text,true) && DeathReturnPolicy.Decide(new(true,true,false,false,true,true,text,4,true))==DeathReturnDecision.ConfirmReturn,"actual native prompt still waits");
});
Test("island start-point prompt requires a nonzero matching revive window ID",()=>{
    var text=ObservedRevivePrompt();
    foreach(var ids in new[]{(131u,131u),(131u,0u),(132u,131u),(0u,0u)}){
        var owned=CampReturnPrompt.OwnsDialog(ids.Item1,ids.Item2);
        var decision=DeathReturnPolicy.Decide(new(true,true,false,false,true,true,text,4,owned));
        Check((decision==DeathReturnDecision.ConfirmReturn)==(ids==(131u,131u)),"wrong window ownership accepted");
    }
});
Test("south start-point variant has the same guarded revival behavior",()=>{
    var text=ObservedRevivePrompt().Replace("北征之章","南征之章");
    Check(DeathReturnPolicy.Decide(new(true,true,false,false,true,true,text,4,true))==DeathReturnDecision.ConfirmReturn,"south prompt rejected");
});
Test("recognized start-point still waits while alive zoning casting or button disabled",()=>{
    var view=new DeathReturnView(true,true,false,false,true,true,ObservedRevivePrompt(),4,true);
    foreach(var blocked in new[]{view with{Dead=false},view with{InIsland=false},view with{Zoning=true},view with{Casting=true},view with{ButtonReady=false}})
        Check(DeathReturnPolicy.Decide(blocked)==DeathReturnDecision.Wait,"primary revival guard ignored");
});
Test("owned but unrelated prompts do not trigger native return",()=>{
    foreach(var text in new[]{"要接受某人的救助吗？","要接受复活术吗？","即将回到其他副本的开始地点。","要离开副本吗？"})
        Check(DeathReturnPolicy.Decide(new(true,true,false,false,true,true,text,4,true))==DeathReturnDecision.Wait,"unrelated dialog was acted on");
});
Test("empty display node falls back to actual owned start-point prompt",()=>{
    var text=CampReturnPrompt.ChooseText("",ObservedRevivePrompt(),true);
    Check(DeathReturnPolicy.Decide(new(true,true,false,false,true,true,text,4,true))==DeathReturnDecision.ConfirmReturn,"actual raw prompt fallback failed");
});
Rig NorthRerollPlan()
{
    var r=ReadySelf(EntryIsland.North);
    Check(r.Host.SamplesLoaded==1 && r.Host.PlansCreated==0 && r.Host.Camps==0 && r.Host.Swaps==0,"first coffer avoidance setup wrong or used reroll features");
    r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    Check(r.Host.SamplesLoaded==2,"no snapshot loaded for reroll");
    r.Host.AutoArrive=false;
    r.Hint(HintToward(PotPoints.For(1346,PotSide.Reroll)[8],r.Host.Game.Position));r.Step();
    Check(r.Host.PlansCreated==1 && r.Host.ActivePlan==0,"planning started movement before inspection");
    return r;
}
Test("avoidance config defaults, scope and persistence",()=>{
    var x=JsonSerializer.Deserialize<Configuration>("""{"Version":8}""")!;
    Check(x.AvoidNorthReroll && x.AggroMargin==4 && x.ReplanSeconds==1.5f && x.DangerWaitSeconds==30,"defaults");
    var n=SelfTreasure(EntryIsland.North);
    Check(n.NeedsSafePlans && !SelfTreasure().NeedsSafePlans &&
        SelfTreasure(EntryIsland.South,CompletionAction.SingleWorldDualIsland).NeedsSafePlans &&
        !(n with{Controller=TreasureController.Assistant}).NeedsSafePlans &&
        !(n with{Controller=TreasureController.Bocchi}).NeedsSafePlans,"scope");
    x.AvoidNorthReroll=false;x.AggroMargin=7;x.ReplanSeconds=3;x.DangerWaitSeconds=8;
    var o=JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(x))!.Options();
    Check(!o.AvoidNorthReroll && o.AggroMargin==7 && o.ReplanSeconds==3 && o.DangerWaitSeconds==8,"settings lost");
});
Test("aggro uses foray levels and conservative sampled distances",()=>{
    Check(AggroZone.Relevant(20,20) && AggroZone.Relevant(20,0) && AggroZone.Relevant(0,1) &&
        AggroZone.Relevant(20,25) && !AggroZone.Relevant(20,19),"level rule");
    using var doc=JsonDocument.Parse("""{"AggroRangeConfig":{"Calibrations":{"$type":"x","1":{"EdgeRangeSamples":[16,11,13,14,10,"bad"]},"2":{"EdgeRangeSamples":[5]}}}}""");
    var a=AggroZone.ParseSamples(doc.RootElement);
    Check(a.Count==2 && a[1]==14.5f && a[2]==10,"sample radius");
});
Test("aggro checks whole line and clips slopes to matching floor",()=>{
    var z=new AggroZone(Vector3.Zero,5);
    Check(z.Intersects(new(-20,0,0),new(20,0,0)) && !z.Intersects(new(-20,8,0),new(20,8,0)) &&
        !z.Intersects(new(-20,0,0),new(20,20,0)) && z.Intersects(new(-20,-12,0),new(20,12,0)),"segment clip");
    Check(AggroZone.Blocker(new(2,0,0),[new(4,0,0),new(8,0,0)],[z])==null &&
        AggroZone.Blocker(new(2,0,0),[new(-8,0,0)],[z])!=null &&
        AggroZone.Blocker(new(2,0,0),[new(4,0,0)],[z])!=null,"unprotected exit");
});
Test("south reroll uses Navex plans without north enemy scans",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    r.Host.Zones.Add(new(r.Host.Game.Position,9999));
    SolveSelf(r,PotPoints.For(1252,PotSide.Reroll)[8]);
    Check(r.Host.SamplesLoaded==0 && r.Host.PlansCreated>0,"south route affected");
});
Test("danger on actual Navex bend rejects plan before execution",()=>{
    var r=NorthRerollPlan();var last=r.Host.Moves.Count;var start=r.Host.Game.Position;
    var bend=start+new Vector3(30,0,10);
    r.Host.Zones.Add(new(bend,8));r.Host.PathFor=end=>[bend,end];r.Step();
    Check(r.Host.ActivePlan==0 && r.Host.Moves.Count==last && r.Host.Released.Contains(1),"unsafe plan ran");
    Check(r.Engine.CandidateExclusions==0,"lost candidate");
});
Test("moving enemy stops current plan then executes a checked detour",()=>{
    var r=NorthRerollPlan();var start=r.Host.Game.Position;var target=r.Host.Planned;
    r.Step();Check(r.Host.ActivePlan==1,"safe route not started");
    var center=Vector3.Lerp(start,target,.5f);
    r.Host.Zones.Add(new(center,6));r.Step();
    Check(r.Host.ActivePlan==0 && r.Host.Released.Contains(1),"did not cancel");
    r.Step(1);Check(r.Host.PlansCreated==1,"ignored cooldown");
    r.Step();r.Step();
    Check(r.Host.ActivePlan==2 && r.Host.Planned!=target &&
        !r.Host.Zones[0].Intersects(start,r.Host.Planned),"no clear detour");
    r.Host.Game=r.Host.Game with {Position=r.Host.Planned};r.Step();r.Host.Zones.Clear();r.Host.AutoArrive=true;
    r.Until(Phase.AwaitingHint);
    Check(CandidateSearch.Near(r.Host.Game.Position,target),"did not resume original target");
});
Test("blocked candidates wait then retry without blind Move.To or exclusion",()=>{
    var r=NorthRerollPlan();var count=r.Engine.CandidateCount;var moves=r.Host.Moves.Count;
    r.Host.Zones.Add(new(r.Host.Planned,5000));r.Until(Phase.TreasureBlocked);
    Check(r.Engine.CandidateCount==count && r.Engine.CandidateExclusions==0 &&
        r.Host.Moves.Count==moves,"guarded candidate probed or discarded");
    r.Step(2);Check(r.Engine.State==Phase.TreasureBlocked,"immediate retry loop");
    r.Host.Zones.Clear();r.Host.AutoArrive=true;r.Until(Phase.AwaitingHint,60);
    Check(r.Host.PlansCreated>1 && r.Engine.CandidateExclusions==0,"retry failed");
});
Test("foreign movement and replacement sessions are never stopped",()=>{
    var r=NorthRerollPlan();r.Host.ActivePlan=91;r.Step();
    Check(r.Host.ActivePlan==91 && !r.Host.Released.Contains(91),"foreign plan replaced");
    var s=NorthRerollPlan();s.Step();s.Host.PlanEpoch++;s.Engine.Stop(s.Time);
    Check(s.Host.Released.Count==0,"released ID from different epoch");
});
Test("cancel pending or executing plans on stop or treasure loss",()=>{
    var r=NorthRerollPlan();r.Engine.Stop(r.Time);
    Check(r.Host.Released.SequenceEqual(new ulong[]{1}),"plan leaked");
    var s=NorthRerollPlan();s.Step();s.Host.Game=s.Host.Game with {HasTreasureStatus=false};s.Step();
    Check(s.Host.ActivePlan==0 && s.Host.Released.Contains(1),"lost buff retained movement");
});
Test("missing path evidence cannot authorize direct movement",()=>{
    var r=NorthRerollPlan();r.Host.PathFor=_=>[];var moves=r.Host.Moves.Count;r.Step();
    Check(r.Host.Moves.Count==moves && r.Host.ActivePlan==0 && r.Host.Released.Contains(1),"empty path allowed");
});
Test("unsafe arrival does not dismount or probe",()=>{
    var r=NorthRerollPlan();r.Step();var used=r.Host.ItemUses;
    r.Host.Game=r.Host.Game with {Mounted=true,Position=r.Host.Planned};r.Host.Zones.Add(new(r.Host.Planned,15));
    r.Step();r.Step();r.Step();
    Check(r.Host.Game.Mounted && r.Host.ItemUses==used && r.Engine.CandidateExclusions==0,"unsafe probe");
});
Test("approach guarded coffer from a safe edge and verify actual interaction",()=>{
    var r=ReadySelf(EntryIsland.North);
    r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    var p=r.Host.Game.Position+Vector3.UnitX*8;
    r.Host.PotObject=new(101,p,2014742u, true,false,true);
    r.Host.Zones.Add(new(p+Vector3.UnitX*9,10));
    r.Hint(new(HintKind.Found));r.Step();
    Check(r.Host.PlansCreated==1 && r.Host.ActivePlan==0 && r.Host.DynamicInteractions==1,"unsafe coffer request");
    Check(!r.Host.Zones[0].Contains(r.Host.Planned) && Vector3.Distance(r.Host.Planned,p)<3,"incorrect approach");
    r.Step();Check(r.Engine.AvoidanceView?.Path.Count==1,"missing preview");
    r.Until(Phase.AfterOpening);
    Check(r.Engine.CoffersOpened==2 && r.Engine.AvoidanceView==null,"opening failed or preview leaked");
});
Test("guarded coffer never gets blind navigation while blocked",()=>{
    var r=ReadySelf(EntryIsland.North);
    r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    var p=r.Host.Game.Position+Vector3.UnitX*7;
    r.Host.PotObject=new(101,p,2014742u, true,false,true);r.Host.Zones.Add(new(p,5));
    var moves=r.Host.Moves.Count;
    r.Hint(new(HintKind.Found));r.Step();r.Step(20);
    Check(r.Host.Moves.Count==moves && r.Host.DynamicInteractions==1 && r.Engine.State==Phase.Opening,"unsafe opening");
    r.Host.Zones.Clear();r.Until(Phase.AfterOpening,40);
    Check(r.Engine.CoffersOpened==2,"coffer did not resume");
});
Test("north reroll opt out still uses standard Navex",()=>{
    var r=new Rig();r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073u]};
    r.Start(SelfTreasure(EntryIsland.North) with {AvoidNorthReroll=false});r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.AwaitingHint);
    r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    r.Host.Zones.Add(new(r.Host.Game.Position,9999));
    SolveSelf(r,PotPoints.For(1346,PotSide.Reroll)[8]);
    Check(r.Host.SamplesLoaded==0 && r.Host.PlansCreated>0 && r.Host.MoveEngines[^1]=="Navex","opt out ignored");
});
Test("navex can finish a blocked-side detour using the opposite side",()=>{
    var r=NorthRerollPlan();var start=r.Host.Game.Position;var target=r.Host.Planned;
    var center=Vector3.Lerp(start,target,.5f);
    r.Host.Zones.Add(new(center,6));r.Step();r.Step();var side=r.Host.Planned;
    r.Host.Zones.Add(new(side,4));r.Step();r.Step();r.Step();
    Check(r.Host.ActivePlan!=0 && r.Host.Planned!=target && r.Host.Planned!=side &&
        Vector3.Dot(r.Host.Planned-center,side-center)<0,"did not try opposite side");
});
Test("mounted north reroll keeps navigation during combat and retains bounded retries",()=>{
    var r=ReadySelf(EntryIsland.North);r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    var point=PotPoints.For(1346,PotSide.Reroll)[8];r.Host.AutoArrive=false;
    r.Hint(HintToward(point,r.Host.Game.Position));r.Step();r.Step();
    Check(r.Host.ActivePlan!=0,"expected checked route before combat");
    var stops=r.Host.NavStops;var probes=r.Host.ItemUses;var candidates=r.Engine.CandidateCount;
    r.Host.NavBusy=true;r.Host.Game=r.Host.Game with {Mounted=true,InCombat=true};r.Step(2);
    Check(r.Host.NavStops==stops && r.Engine.State==Phase.SearchingCandidates,"combat cancelled mounted northern navigation");
    r.Step(90);
    Check(r.Host.NavStops>stops && r.Engine.CandidateCount==candidates && r.Engine.CandidateExclusions==0 && r.Host.ItemUses==probes,
        "mounted combat bypassed movement timeout or used item or discarded treasure");
});
Test("mounted combat at a candidate moves on without using the treasure item",()=>{
    var r=ReadySelf(EntryIsland.North);r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    var point=PotPoints.For(1346,PotSide.Reroll)[8];r.Host.AutoArrive=false;
    r.Hint(HintToward(point,r.Host.Game.Position));r.Step();r.Step();
    Check(r.Host.ActivePlan!=0,"expected checked route before arrival");
    var target=r.Host.Moves[^1];var count=r.Engine.CandidateCount;var probes=r.Host.ItemUses;
    r.Host.Game=r.Host.Game with {Mounted=true,InCombat=true,Position=target};r.Step();
    Check(r.Engine.State is Phase.SearchingCandidates or Phase.TreasureBlocked,"combat arrival transitioned to probing");
    Check(r.Engine.CandidateCount==count && r.Engine.CandidateExclusions==0 && r.Host.ItemUses==probes,"combat arrival dropped valid point or probed");
});
Test("losing mount during combat stops owned treasure navigation",()=>{
    var r=ReadySelf(EntryIsland.North);r.Host.AutoArrive=false;
    r.Hint(HintToward(PotPoints.For(1346,PotSide.South)[8],r.Host.Game.Position));r.Step();r.Step();
    var stops=r.Host.NavStops;var moves=r.Host.Moves.Count;
    r.Host.Game=r.Host.Game with {Mounted=false,InCombat=true};r.Step();r.Step(15);
    Check(r.Host.NavStops==stops+1 && r.Host.Moves.Count==moves,"unmounted combat started or continued a treasure route");
});
Rig TimedTreasure(double limit=60,EntryIsland island=EntryIsland.South)
{
    var r=new Rig();var zone=PotZones.For(island);
    r.Host.Game=r.Host.Game with {Territory=zone.Territory,ActiveFates=[zone.SouthFate]};
    r.Start(SelfTreasure(island) with {TreasureRoundSeconds=limit,AutoRecoverNoTreasure=true,AutoRevive=true});
    r.Until(Phase.Fighting);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);return r;
}
Test("round timeout abandons treasure with buff and reenters without counting success",()=>{
    foreach(var island in new[]{EntryIsland.South,EntryIsland.North}){
        var r=TimedTreasure(island:island);r.Step(61);
        Check(r.Engine.State==Phase.AbandoningTreasure && r.Host.Game.HasTreasureStatus,"timeout failed to override status guard");
        r.Until(Phase.ReentryDelay);Check(r.Engine.TreasureRoundsAbandoned==1 && r.Engine.RoundsCompleted==0 && r.Host.Commands.Contains("/pdr leaveduty"),"abandoned round counted as success");
        r.Until(Phase.Entering);Check(r.Engine.Active,"timeout did not continue entry");
    }
});
Test("round timeout waits for combat casting and real navigation stop",()=>{
    var r=TimedTreasure();r.Step(61);r.Host.Game=r.Host.Game with {InCombat=true,Casting=true};r.Host.NavBusy=true;
    r.Step(40);Check(!r.Host.Commands.Contains("/pdr leaveduty"),"timeout exited during active work");
    r.Host.Game=r.Host.Game with {InCombat=false,Casting=false};r.Step(20);
    Check(!r.Host.Commands.Contains("/pdr leaveduty"),"stop dispatch was considered actual navigation stop");
    r.Host.NavBusy=false;r.Until(Phase.ReentryDelay);
});
Test("reroll does not reset whole round timeout",()=>{
    var r=TimedTreasure(120);r.Hint(new(HintKind.Found));r.Host.Game=r.Host.Game with {InCombat=true};r.Step(65);
    r.Host.Game=r.Host.Game with {InCombat=false};SelfOpen(r,true);r.Until(Phase.AwaitingHint);
    r.Step(55);Check(r.Engine.State==Phase.AbandoningTreasure && r.Engine.CoffersOpened==1,"reroll reset deadline or lost confirmed first box");
});
Test("zero round timeout keeps treasure protected and stop cancels abandonment",()=>{
    var r=TimedTreasure(0);r.Host.Game=r.Host.Game with {InCombat=true};r.Step(650);
    Check(r.Engine.TreasureRoundsAbandoned==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"disabled deadline abandoned treasure");
    var s=TimedTreasure();s.Step(61);s.Engine.Stop(s.Time);s.Step(300);
    Check(s.Engine.State==Phase.Idle && !s.Host.Commands.Contains("/pdr leaveduty"),"manual stop continued timeout exit");
});
Test("unplanned duty expiry waits for zero territory and village loading then reenters",()=>{
    var r=ReadyResilient();r.Host.Game=r.Host.Game with {Territory=0,Ready=false,Zoning=true,HasTreasureStatus=false};r.Step(5);
    Check(r.Engine.Active,"transitional territory caused fault");
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};r.Step(5);Check(r.Engine.Active,"village loading caused fault");
    r.Host.Game=r.Host.Game with {Ready=true,Zoning=false};r.Until(Phase.ReentryDelay);
    Check(r.Engine.RoundsCompleted==0,"duty expiry counted a completed round");r.Until(Phase.Entering);
});
Test("separate transport recovery is cooled down and never protected by exhausted search quota",()=>{
    var r=RecoveryApproach(retries:0);r.Host.EntryFates=[];r.Until(Phase.ReentryDelay);r.Until(Phase.EvaluatingWait);
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.Recovering);
    var n=r.Host.Commands.Count(c=>c=="/pdr leaveduty");r.Step(30);
    Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count(c=>c=="/pdr leaveduty")==n,"transport fault retried too fast");
    r.Until(Phase.ReentryDelay);Check(r.Engine.ReentriesAttempted==0 && r.Engine.RoundsCompleted==0,"separate recovery changed search or success counters");
});
Test("delegated Bocchi treasure obeys deadline and waits for its stop acknowledgement",()=>{
    var r=Rig.ReadyForBocchi(new(Controller:TreasureController.Bocchi,TreasureRoundSeconds:60,AutoRecoverNoTreasure:true));
    r.Host.StopAck=false;r.Step(61);r.Step(20);
    Check(r.Engine.State==Phase.AbandoningTreasure && !r.Host.Commands.Contains("/pdr leaveduty"),"delegated treasure ignored deadline or stop handoff");
    r.Host.StopAck=true;r.Until(Phase.ReentryDelay);
    Check(r.Engine.RoundsCompleted==0,"delegated timeout counted success");
});
Test("dual island timeout switches region even with zero ordinary retry allowance",()=>{
    var r=FirstCycle(Dual(retries:0) with {Controller=TreasureController.Dynamic,TreasureRoundSeconds=60,AutoRecoverNoTreasure=true});
    r.Host.Game=r.Host.Game with {ActiveFates=[2073]};r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};r.Until(Phase.AwaitingHint);r.Step(61);
    r.Until(Phase.ReentryDelay);Check(r.Engine.RunningIsland==EntryIsland.South && r.Engine.RoundsCompleted==0,"timeout did not switch to south");
});
Test("death during timeout abandonment resumes safe exit after revival",()=>{
    var r=TimedTreasure();r.Step(61);r.Host.AutoReviveArrival=true;
    r.Host.Game=r.Host.Game with {Dead=true};r.Step();r.Until(Phase.Reviving);
    r.Until(Phase.AbandoningTreasure);r.Until(Phase.ReentryDelay);
    Check(r.Engine.CoffersOpened==0 && r.Engine.TreasureRoundsAbandoned==1 && r.Engine.RoundsCompleted==0,"revival restarted abandoned treasure");
});
Rig NorthSecond(NorthOptions? opt=null,bool campArrival=true)
{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073]};
    r.Start(SelfTreasure(EntryIsland.North) with {Northern=opt??new(),AutoRevive=true,TreasureRoundSeconds=600});
    r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Camps==0 && r.Host.Swaps==0,"first coffer changed");
    r.Hint(new(HintKind.Found));SelfOpen(r,true);
    r.Host.PotObject=null;r.Host.CampArrival=campArrival;
    r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    return r;
}
Test("camp only accepts local north Return confirmation",()=>{
    Check(NorthRoute.CampDialog("确定要回到“蜃景幻界新月岛 北征之章”的开始地点吗？") &&
        !NorthRoute.CampDialog("确定要回到“新月岛南部”的开始地点吗？") &&
        !NorthRoute.CampDialog("接受救助吗？"),"broad dialog match");
});
var northPool=PotPoints.For(1346,PotSide.Reroll);
foreach(var truth in northPool)
foreach(var retryCase in new[]{false,true})
Test($"north reroll solves original point via camp {truth} retryCase={retryCase}",()=>{
    var r=NorthSecond();var side=NorthRoute.Sector(truth);
    if(retryCase){r.Host.CrystalSubmitted=true;r.Host.CrystalSequence=21;r.Host.IslandCrystalDiagnostic="上次传送";}
    Check(r.Host.Camps==1 && r.Host.Game.Position==NorthRoute.Camp && r.Engine.CandidateCount==20,"missing camp");
    r.Host.Commands.Clear();
    r.Host.IslandCrystalTargets.Clear();
    r.Hint(HintToward(truth,r.Host.Game.Position));
    Check(r.Engine.CandidateCount==northPool.Count(p=>NorthRoute.Sector(p)==side),"wrong region");
    if(side==Direction.West)
    {
        for(var i=0;i<50 && r.Host.Game.Position!=NorthRoute.Current;i++)r.Step();
        Check(r.Host.Game.Position==NorthRoute.Current,"wind route missing");
        r.Host.Jumping=true;r.Step();r.Host.Game=r.Host.Game with {Position=new(-525,160,825)};r.Step(2);
        Check(r.Engine.State==Phase.SearchingCandidates,"probed in air");r.Host.Jumping=false;
    }
    r.Until(Phase.AwaitingHint);
    Check(r.Host.IslandCrystalTargets.Count(t=>t==NorthRoute.Crystal(side))==1 && !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp")),"wrong crystal");
    SolveSelf(r,truth);
    Check(Vector3.Distance(r.Host.Game.Position,truth)<9,"wrong arrival");
    r.Host.PotObject=new(101,r.Host.Game.Position,2014742u, true,false,true);
    SelfOpen(r);Check(r.Engine.CoffersOpened==2 && r.Host.Camps==1,"wrong coffer count");
});
Test("camp failure falls back at actual position after two requests",()=>{
    var r=NorthSecond(campArrival:false);
    Check(r.Host.Camps==2 && r.Host.Game.Position!=NorthRoute.Camp && r.Engine.CandidateCount==20,"camp loop");
});
Test("crystal needs arrival and separates retries",()=>{
    var r=NorthSecond();r.Host.AutoPotTeleportArrival=false;r.Host.Commands.Clear();r.Host.IslandCrystalTargets.Clear();r.Host.IslandCrystalCalls=0;
    r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.VeryFar));
    for(int i=0;i<15;i++)r.Step();
    Check(r.Host.IslandCrystalCalls==1 && !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")) && r.Engine.State==Phase.SearchingCandidates,"fast retries");
    r.Until(Phase.AwaitingHint);
    Check(r.Host.IslandCrystalCalls==2 && !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")) && r.Host.Game.Position==NorthRoute.Camp,"false arrival or unexpected DR fallback");
});
Test("reroll short approach keeps candidates on local contradiction",()=>{
    var r=NorthSecond(new(ReturnToCamp:false));
    var from=r.Host.Game.Position;r.Hint(new(HintKind.Direction,Direction.East,DistanceBand.Close));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Game.Position==from+new Vector3(8,0,0) || Vector3.Distance(from+new Vector3(8,0,0),r.Host.Game.Position)<.01,"short search");
    Check(r.Engine.CandidateCount==20 && r.Engine.CandidateExclusions==0,"pool lost");
});
Test("combat retreat preserves search and resumes",()=>{
    var r=NorthSecond(new(ReturnToCamp:false));var origin=r.Host.Game.Position;
    r.Host.Zones=[new(origin+Vector3.UnitX*6,15)];
    r.Host.Game=r.Host.Game with {InCombat=true};
    for(int i=0;i<5;i++)r.Step();
    Check(r.Host.Game.Position.X<origin.X && r.Engine.CandidateCount==20,"no retreat");
    r.Host.Game=r.Host.Game with {InCombat=false};r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==20 && r.Host.ActivePlan==0,"lost candidates");
});
Test("retreat cannot extend round budget",()=>{
    var r=NorthSecond(new(ReturnToCamp:false));r.Host.Game=r.Host.Game with {InCombat=true};
    r.Step();r.Step();r.Step();r.Step(601);
    Check(r.Engine.State==Phase.AbandoningTreasure && r.Host.ActivePlan==0 && r.Engine.RoundsCompleted==0,"deadline lost");
});
Test("death during west approach keeps narrowed reroll after revival",()=>{
    var r=NorthSecond();r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.VeryFar));
    var count=r.Engine.CandidateCount;r.Host.AutoReviveArrival=true;
    r.Host.Game=r.Host.Game with {Dead=true};r.Step();r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==count && r.Host.ReviveRequests==1 && r.Host.Camps==1,"death lost candidates or duplicated return");
});
Rig NorthNinja(bool success=true)
{
    var r=NorthSecond(new(ReturnToCamp:false,UseNinja:true,NinjaSet:2));
    r.Host.HideSucceeds=success;
    r.Host.Zones=[new(r.Host.Game.Position+Vector3.UnitX*25,14)];
    r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.Close));
    r.Until(Phase.AwaitingHint);return r;
}
Test("north short local movement keeps mount for probe",()=>{
    var r=NorthSecond(new(ReturnToCamp:false));var p=r.Host.Game.Position;
    r.Host.Game=r.Host.Game with {Mounted=true};var down=r.Host.Dismounts;
    r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.Close));r.Until(Phase.AwaitingHint);
    Check(r.Host.Game.Mounted && r.Host.Dismounts==down && Vector3.Distance(p,r.Host.Game.Position) is >0 and <=25,"short probe dismounted");
});
Test("ninja dismount overrides mounted probe and hidden probe remains on foot",()=>{
    var r=NorthSecond(new(ReturnToCamp:false,UseNinja:true,NinjaSet:2));
    r.Host.Game=r.Host.Game with {Mounted=true};var down=r.Host.Dismounts;
    r.Host.Zones=[new(r.Host.Game.Position+Vector3.UnitX*15,12)];
    r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.Close));r.Step();
    Check(!r.Host.Game.Mounted && r.Host.Dismounts==down+1 && r.Host.Swaps==0,"did not dismount before switching");
    r.Until(Phase.AwaitingHint);var mounts=r.Host.MountRequests;
    Check(r.Host.Hides==1 && r.Host.Job.Hidden,"hide not confirmed");
    r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.Close));r.Until(Phase.AwaitingHint);
    Check(r.Host.Hides==1 && r.Host.Job.Hidden && r.Host.MountRequests==mounts,"probe broke stealth");
});
foreach(var retryCase in new[]{false,true})
Test($"north hidden long route does not mount retryCase={retryCase}",()=>{
    var r=NorthSecond(new(ReturnToCamp:false,UseNinja:true,NinjaSet:2,RefinementSteps:0));
    var point=PotPoints.For(1346,PotSide.Reroll)[4];
    var p=r.Host.Game.Position;var requests=r.Host.MountRequests;var moves=r.Host.Moves.Count;
    r.Host.MountAccepted=r.Host.AutoMountArrival=true;
    if(retryCase){r.Host.NavexReady=false;r.Step();r.Host.NavexReady=true;}
    r.Host.Zones=[new(p+Vector3.UnitX*25,12)];
    r.Hint(HintToward(point,p));
    for(int i=0;i<30 && r.Host.Moves.Count==moves;i++)r.Step();
    Check(r.Host.Job.Hidden && r.Host.Hides==1 && r.Host.MountRequests==requests &&
        r.Host.Moves.Count>moves && Vector3.Distance(p,r.Host.Moves[^1])>25 &&
        r.Host.ActivePlan!=0,"hidden long route failed");
});
Test("ninja verifies hide and restores supplied job after coffer",()=>{
    var r=NorthNinja();
    Check(r.Host.Job==new JobState(2,30,true) && r.Host.Hides==1,"hide not confirmed");
    r.Hint(new(HintKind.Found));r.Host.PotObject=new(101,r.Host.Game.Position,2014742u, true,false,true);
    SelfOpen(r);r.Step();r.Step(3);
    Check(r.Host.Job.Job==22 && r.Host.Swaps==2,"lost original");
});
Test("unconfirmed hide falls back to avoidance",()=>{
    var r=NorthNinja(false);
    Check(r.Host.Hides==3 && r.Host.Job.Job==22 && r.Host.Swaps==2,"hide loop or restore missing");
});
Test("switching characters cannot trigger gear restore on another player",()=>{
    var r=NorthNinja();r.Host.Game=r.Host.Game with {CharacterId=456};r.Step();
    Check(r.Host.Swaps==1 && !r.Engine.Active,"wrong player");
});
Test("invalid ninja set rejected only for active north route",()=>{
    var r=new Rig();var opt=new NorthOptions(UseNinja:true,NinjaSet:1);
    Check(!r.Engine.Start(r.Host.Game,SelfTreasure(EntryIsland.North) with {Northern=opt},0),"invalid set accepted");
    r.Start(SelfTreasure() with {Northern=opt});
});
Test("north defaults and custom settings survive JSON",()=>{
    var c=JsonSerializer.Deserialize<Configuration>("""{"Version":8}""")!;
    Check(c.Options().North==new NorthOptions() && !c.Options().North.UseNinja && c.Options().North.ReturnToCamp,"wrong upgrade");
    c.Northern=new(UseNinja:true,NinjaSet:2,RefinementSteps:3,ClearRange:51);
    Check(JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(c))!.Options().North==c.Northern,"lost north settings");
});
Test("west wind missed twice retries via a distinct step then probes the true position",()=>{
    var r=NorthSecond();r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.VeryFar));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Moves.Count(p=>p==NorthRoute.Current)==2 && r.Host.Game.Position==NorthRoute.Current &&
        r.Engine.CandidateCount==6 && r.Host.ActivePlan==0,"wind retried in place or wrong height");
});
Test("unknown camp direction never discards the original point set",()=>{
    var r=NorthSecond();
    for(var i=0;i<2;i++){r.Hint(new(HintKind.Direction,Direction.South,DistanceBand.VeryFar));r.Until(Phase.AwaitingHint);}
    Check(r.Engine.CandidateCount==20 && r.Host.Camps==1,"bad camp filter");
});
Test("ninja manual stop restores gear when idle",()=>{
    var r=NorthNinja();r.Engine.Stop(r.Time);
    Check(!r.Engine.Active && r.Host.Job.Job==22 && r.Host.Swaps==2,"stop missed restore");
});
Test("ninja timer expiry restores before safe exit",()=>{
    var r=NorthNinja();r.Step(601);r.Until(Phase.ReentryDelay);
    Check(r.Host.Job.Job==22 && r.Engine.TreasureRoundsAbandoned==1,"timeout missed restore");
});
Test("ninja lost hide rechecks before next move",()=>{
    var r=NorthNinja();r.Host.Job=r.Host.Job with {Hidden=false};
    r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Job.Hidden && r.Host.Hides==2,"stale hide");
});
Test("ninja restores after leaving danger",()=>{
    var r=NorthNinja();r.Host.Zones.Clear();
    r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Job.Job==22 && r.Host.Swaps==2,"no distance reset");
});
Test("ninja auto capture requires matching original job",()=>{
    var r=NorthSecond(new(ReturnToCamp:false,UseNinja:true,NinjaSet:2));
    r.Host.Job=new(1,23,false);r.Host.Zones=[new(r.Host.Game.Position+Vector3.UnitX*25,14)];
    r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.Close));r.Until(Phase.AwaitingHint);
    Check(r.Host.Swaps==0 && r.Host.Hides==0,"uncertain restore accepted");
});
Test("manual gear selection is not overwritten during reroll",()=>{
    var r=NorthNinja();r.Host.Job=new(3,30,false);r.Step(3);
    Check(!r.Engine.Active && r.Host.Job.Set==3 && r.Host.Swaps==1,"manual job overwritten");
});
Test("local clock persists just one period, scoped by zone and instance",()=>{
    var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
    try
    {
        const long spawn=1797701568;
        var island=new IslandIdentity(1252,3276800);
        var local=new PotClock(path,spawn);
        Check(local.Observe(island,new(1976,spawn),spawn+81),"running FATE start rejected");
        Check(!local.Observe(island,new(1976,spawn),spawn+90) &&
            !local.Observe(island,new(2072,spawn),spawn+90) &&
            !local.Observe(island,new(1976,spawn+100),spawn+90),"duplicate/foreign/future accepted");
        var saved=new PotClock(path,spawn+320);
        Check(saved.Local(island,spawn+320) is {Side:PotSide.South,ExpectedSpawn:1797703368,Alive:false},"did not survive re-entry");
        Check(saved.Local(new(1346,3276800),spawn+320)==null && saved.Local(new(1252,3276801),spawn+320)==null &&
            saved.Local(island,spawn+1800)==null,"stale/reused instance");
        File.WriteAllText(path,"invalid");
        Check(new PotClock(path,spawn+100).Local(island,spawn+100)==null,"bad file");
    }
    finally{File.Delete(path);}
});
Test("same island after re-entry still evaluates native start when Linker zeros both timers",()=>{
    var r=new Rig();r.Host.Game=r.Host.Game with {ZoneServerId=3276800,ActiveFates=[1976],NativeStart=new(1976,Rig.Unix-50)};
    r.Start(Cycle(retries:1,threshold:900));r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],NativeStart=null,HasTreasureStatus=true};r.Host.EntryFates=[];
    r.Host.Farm=new(Started:true);r.Until(Phase.BocchiTreasure);
    r.Host.Farm=new(Started:true,Finished:true,Success:true);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Host.Linker=new(true,"empty",[new(1976,0,-1,false),new(1977,0,-1,false)],"empty");
    r.Until(Phase.PreparingExit);r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    Check(r.Engine.CurrentIslandReentries==1 && r.Engine.PredictionDetail.Contains("助手实测") &&
        r.Engine.PredictionDetail.Contains("南罐"),"cache lost or same side predicted");
});
Test("crowd filters unrelated scopes, non-pot rows and conflicting observations",()=>{
    var k=new IslandIdentity(1346,3735553);
    var good=new CrowdRow(1346,3735553,"","FATE",2073,Rig.Unix-350,2);
    CrowdRow[] bad=[good with{Type="CE"},good with{Zone=0},good with{Territory=1252},good with{Instance="4"},
        good with{EventId=1976},good with{Spawn=Rig.Unix-1800},good with{Spawn=Rig.Unix+10}];
    Check(CrowdSample.Filter(bad,k,0,Rig.Unix).Start==null,"bad row passed");
    Check(CrowdSample.Filter([good,..bad],k,0,Rig.Unix).Start?.FateId==2073,"valid excluded");
    Check(CrowdSample.Filter([good,good with {EventId=2072}],k,0,Rig.Unix).Start==null,"conflict accepted");
});
Test("crowd supplies countdown but cannot start battle without native FATE",()=>{
    var r=FirstCycle(Cycle() with {PrepositionSeconds=300});
    r.Host.Game=r.Host.Game with {ZoneServerId=123};r.Host.Crowd=new(new PotStart(1977,Rig.Unix-1600),"ok");
    NextTimer(r,Rig.Unix+1400);r.Until(Phase.WaitingFate);
    Check(r.Engine.PredictionDetail.Contains("众包") && r.Engine.Side==PotSide.North &&
        !r.Host.Commands.Contains("/bocchiillegal on") && !r.Host.Commands.Contains("/pdr leaveduty"),"crowd not applied safely");
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Step();
    Check(r.Engine.Side==PotSide.South,"prediction overrode actual FATE");
});
Test("no confirmed DR identity means no remote countdown",()=>{
    var r=FirstCycle(Cycle());r.Host.Crowd=new(new PotStart(1977,Rig.Unix-100),"unbound");
    for(int i=0;i<90;i++)r.Step();
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.ReentriesAttempted==0,"remote used before ID");
});
Rig RelocationRig(EntryIsland island=EntryIsland.South,bool second=false,bool arrival=true)
{
    var r=new Rig();
    if(island==EntryIsland.North)r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073]};
    r.Start(SelfTreasure(island) with {SouthReturnToCamp=true,TreasureRoundSeconds=600});
    r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Camps==0,"first box camp");
    r.Host.Commands.Clear();r.Host.MoveEngines.Clear();r.Host.StopEngines.Clear();
    if(second)
    {
        r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Host.PotObject=null;
        r.Host.AutoPotTeleportArrival=arrival;
        r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    }
    return r;
}
Test("old settings enable south relocation without changing round time",()=>{
    var o=JsonSerializer.Deserialize<Configuration>("""{"Version":8,"Controller":2}""")!.Options();
    Check(o.SouthReturnToCamp && o.TreasureRoundSeconds==600,"defaults");
    var custom=JsonSerializer.Deserialize<Configuration>("""{"TreasureRoundSeconds":480,"SouthReturnToCamp":false,"NavigationFallback":false}""")!.Options();
    Check(!custom.SouthReturnToCamp && custom.TreasureRoundSeconds==480,"settings ignored");
    Check(SouthRoute.CampDialog("确定要回到“蜃景幻界新月岛 南征之章”的开始地点吗？") &&
          !SouthRoute.CampDialog("确定要回到“新月岛北部”的开始地点吗？") && !SouthRoute.CampDialog("接受救助吗？"),"unsafe dialog");
});
foreach(var point in PotPoints.For(1252,PotSide.Reroll))
Test($"south second chance via cave resolves {point}",()=>{
    var r=RelocationRig(second:true);
    r.Host.IslandCrystalTargets.Clear();
    Check(r.Host.Camps==1 && r.Host.Game.Position==Routes.Aetherytes[SouthRoute.Cave],"wrong origin");
    var first=HintToward(point,r.Host.Game.Position);
    var expected=SouthRoute.Crystal(first.Direction);
    SolveSelf(r,point);
    Check(r.Host.IslandCrystalTargets.Count==(expected==null?0:1) &&
        (expected==null || r.Host.IslandCrystalTargets.Contains(expected)) &&
        !r.Host.Commands.Any(s=>s.StartsWith("/pdr ptp ")) && r.Host.Camps==1,"route repeated or used DR ptp");
    r.Host.PotObject=new(222,r.Host.Game.Position,2014742u, true,false,true);SelfOpen(r);
    Check(r.Engine.CoffersOpened==2,"did not open");
});
Test("south cave missing landing probes actual camp after bounded requests",()=>{
    var r=RelocationRig(second:true,arrival:false);
    var cave=IslandCrystals.All.Single(c=>c.AetheryteId==4929);
    Check(IslandCrystals.InCampArea(1252,r.Host.Game.Position,10,4) &&
          !IslandCrystals.AtCrystalLanding(r.Host.Game.Position,cave) &&
          r.Host.IslandCrystalTargets.Count(s=>s=="水晶洞窟")==2 &&
          !r.Host.Commands.Any(s=>s.StartsWith("/pdr ptp ")),"false landing");
    SolveSelf(r,PotPoints.For(1252,PotSide.Reroll)[0]);
    Check(r.Host.Camps==1,"returned again");
});
foreach(var island in new[]{EntryIsland.South,EntryIsland.North})
foreach(var second in new[]{false,true})
Test($"Navex replans after wrong endpoint {island} reroll={second}",()=>{
    var r=RelocationRig(island,second);int count=0;
    r.Host.PathFor=p=>++count==1?[p+100*Vector3.UnitX]:[p];
    SolveSelf(r,PotPoints.For(r.Host.Game.Territory,second?PotSide.Reroll:PotSide.South)[4]);
    Check(count>1 && r.Engine.CandidateExclusions==0 && r.Host.ActivePlan==0,"replan or ownership");
});
Test("stalled Navex plan released and alternate checked",()=>{
    var r=RelocationRig();r.Host.AutoArrive=false;
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[3],r.Host.Game.Position));
    r.Step();r.Step();var first=r.Host.Planned;var id=r.Host.ActivePlan;r.Step(13);r.Step(2);r.Step();
    Check(id!=0 && r.Host.Released.Contains(id) && r.Host.ActivePlan!=0 && r.Host.Planned!=first,"no checked alternate");
    r.Host.ActivePlan=888;r.Engine.Stop(r.Time);Check(r.Host.ActivePlan==888,"stopped foreign plan");
});
Test("cancel pending route on manual stop",()=>{
    var r=RelocationRig();r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[3],r.Host.Game.Position));
    r.Step();r.Engine.Stop(r.Time);r.Step(4);
    Check(r.Host.Released.Count==1 && r.Host.MoveEngines.Count==0,"stale movement");
});
Test("Navex rejects wrong endpoint and retains treasure",()=>{
    var r=RelocationRig();r.Host.PathFor=p=>[p+Vector3.UnitY*10];
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[3],r.Host.Game.Position));
    for(int i=0;i<15;i++)r.Step();
    Check(r.Host.PlansCreated>=3 && r.Host.MoveEngines.Count==0 && r.Engine.CandidateExclusions==0,"partial route");
});
Test("north reroll replanning cannot bypass danger zones",()=>{
    var r=RelocationRig(EntryIsland.North,true);var obstacle=r.Host.Game.Position+Vector3.UnitX*20;
    r.Host.Zones=[new(obstacle,10)];r.Host.PathFor=p=>[obstacle,p];
    r.Hint(HintToward(PotPoints.For(1346,PotSide.Reroll)[4],r.Host.Game.Position));
    for(int i=0;i<12;i++)r.Step();
    Check(r.Host.PlansCreated>0 && r.Host.MoveEngines.Count==0,"unsafe path");
});
Test("crowd reflective adapter verifies active module, snapshot and island identity",()=>{
    var m=new CrowdFixture();var id=new IslandIdentity(1346,3276800);
    CrowdSample Read()=>CrowdReader.Read(m,id,Rig.Unix);
    Check(Read().Start==new PotStart(2073,Rig.Unix-1500),"unreadable");
    m.Connected=false;Check(Read().Start==null,"disconnected");m.Connected=true;
    m.WaitingForZoneServerId=true;Check(Read().Start==null,"waiting");m.WaitingForZoneServerId=false;
    m.lastPresenceScope=m.lastPresenceScope with {ZoneServerId=10};Check(Read().Start==null,"wrong scope");
    m.lastPresenceScope=m.lastPresenceScope with {ZoneServerId=id.Id,InstanceId=2};Check(Read().Start==null,"missing instance");
    m.Records[0]=m.Records[0] with {InstanceID="2"};Check(Read().Start!=null,"valid instance");
    m.Records[0]=m.Records[0] with {ZoneServerID=4};Check(Read().Start==null,"foreign row");
});
Test("Navex movement stops on lost treasure status",()=>{
    var r=RelocationRig();r.Host.AutoArrive=false;
    r.Hint(HintToward(PotPoints.For(1252,PotSide.South)[3],r.Host.Game.Position));
    for(int i=0;i<6;i++)r.Step();
    Check(r.Host.ActivePlan!=0 && !r.Host.StopEngines.Any(),"plan not running");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();
    Check(r.Host.ActivePlan==0 && r.Host.StopEngines.Count==1,"plan left running");
});
Test("unstable crowd row cannot cause an early trip",()=>{
    var r=FirstCycle(Cycle() with {PrepositionSeconds=300});
    r.Host.Game=r.Host.Game with {ZoneServerId=123};r.Host.Crowd=new(new PotStart(1977,Rig.Unix-1600),"transient");
    NextTimer(r,Rig.Unix+1400);
    for(int i=0;i<40 && r.Host.CrowdReads==0;i++)r.Step();
    Check(r.Host.CrowdReads==1 && r.Engine.CrowdDetail.Contains("复读"),"did not sample");
    r.Host.Crowd=CrowdSample.Missing;
    for(int i=0;i<6;i++)r.Step();
    Check(r.Host.CrowdReads>=2 && !r.Engine.PredictionDetail.Contains("Bocchi") &&
        r.Engine.State!=Phase.WaitingFate && r.Engine.State!=Phase.Teleporting,"transient crowd used");
});
Test("Navex retries approach to actual treasure object",()=>{
    var r=RelocationRig();int n=0;r.Host.PathFor=p=>++n==1?[]:[p];
    r.Hint(new(HintKind.Found));
    r.Host.PotObject=new(777,r.Host.Game.Position+5*Vector3.UnitX,2014742u, true,false,true);
    SelfOpen(r);
    Check(r.Engine.CoffersOpened==1 && n>1,"opening not retried");
});
Test("south relocation retains whole round limit through second chance",()=>{
    var r=RelocationRig(second:true);
    r.Hint(HintToward(PotPoints.For(1252,PotSide.Reroll)[0],r.Host.Game.Position));
    r.Step(600);
    Check(r.Engine.State==Phase.AbandoningTreasure && r.Engine.TreasureRoundsAbandoned==1 &&
          r.Engine.CoffersOpened==1,"round deadline ignored");
});
Test("south failed regional transfer keeps filtered candidates without restart",()=>{
    var r=RelocationRig(second:true);
    var point=PotPoints.For(1252,PotSide.Reroll).First(p=>HintToward(p,r.Host.Game.Position).Direction==Direction.NorthWest);
    r.Host.AutoPotTeleportArrival=false;
    r.Hint(HintToward(point,r.Host.Game.Position));
    var initial=r.Engine.CandidateCount;
    r.Step(42);
    Check(r.Engine.State==Phase.SearchingCandidates && r.Engine.CandidateCount==initial && initial<20,"lost filter");
    SolveSelf(r,point);
    Check(r.Host.Camps==1,"repeated return");
});
Test("two south continuations use fresh origins and no stale object",()=>{
    var r=RelocationRig(second:true);
    for(int i=0;i<2;i++)
    {
        if(i>0){r.Host.PotObject=null;r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);}
        Check(r.Host.Game.Position==Routes.Aetherytes[SouthRoute.Cave] && r.Engine.CandidateCount==20,"stale search");
        SolveSelf(r,PotPoints.For(1252,PotSide.Reroll)[i]);
        r.Host.PotObject=new((ulong)(777+i),r.Host.Game.Position,2014742u, true,false,true);SelfOpen(r,i==0);
    }
    Check(r.Host.Camps==2 && r.Engine.CoffersOpened==3,"multiple returns");
});
Test("pending plan checks renewed enemy positions before moving",()=>{
    var r=RelocationRig(EntryIsland.North,true);
    r.Hint(HintToward(PotPoints.For(1346,PotSide.Reroll)[4],r.Host.Game.Position));
    r.Step();
    var danger=Vector3.Lerp(r.Host.Game.Position,r.Host.Planned,.5f);
    r.Host.Zones=[new(danger,10)];r.Step();
    Check(r.Host.PlansCreated>0 && r.Host.MoveEngines.Count==0,"used stale scan");
});
foreach(var reason in new[]{"partial","not ready","planning exception"})
Test($"retry handles Navex {reason}",()=>{
    var r=RelocationRig();r.Host.ThrowPlan=reason=="planning exception";
    r.Host.NavexReady=reason!="not ready";r.Host.PlanStatus=reason=="partial"?3:1;
    var truth=PotPoints.For(1252,PotSide.South)[3];r.Hint(HintToward(truth,r.Host.Game.Position));r.Step();r.Step();
    Check(r.Host.MoveEngines.Count==0 && r.Engine.CandidateCount>0,"unsafe fallback");
    r.Host.ThrowPlan=false;r.Host.NavexReady=true;r.Host.PlanStatus=1;r.Until(Phase.AwaitingHint);
});
Test("south region arrival never uses the stale probe during combat or loss of status",()=>{
    var r=RelocationRig(second:true);
    var tpBefore=r.Host.IslandCrystalCalls;
    var point=PotPoints.For(1252,PotSide.Reroll).First(p=>HintToward(p,r.Host.Game.Position).Direction==Direction.NorthWest);
    r.Hint(HintToward(point,r.Host.Game.Position));var uses=r.Host.ItemUses;
    r.Host.Game=r.Host.Game with {InCombat=true};r.Step(3);
    r.Host.Game=r.Host.Game with {InCombat=false,HasTreasureStatus=false};r.Step();
    Check(r.Host.IslandCrystalCalls-tpBefore==0 && !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")) && r.Host.ItemUses==uses,"action without status");
});
Test("local native observation wins over disagreeing remote record",()=>{
    var r=new Rig();r.Host.Game=r.Host.Game with {ZoneServerId=3276800,ActiveFates=[1976],NativeStart=new(1976,Rig.Unix-100)};
    r.Host.Crowd=new(new PotStart(1977,Rig.Unix-1580),"remote");
    r.Start(Cycle(retries:1,threshold:1800));r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],NativeStart=null,HasTreasureStatus=true};r.Host.EntryFates=[];
    r.Host.Farm=new(Started:true);r.Until(Phase.BocchiTreasure);
    r.Host.Farm=new(Started:true,Finished:true,Success:true);r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Until(Phase.EvaluatingWait);r.Until(Phase.Choosing);
    Check(r.Host.CrowdReads>=2 && r.Engine.PredictionDetail.Contains("助手实测") &&
          r.Engine.PredictionDetail.Contains("南罐"),"remote overrode real observation");
});

// --- Regression tests for 0.1.27 log review fixes (Priorities 1-5) ---

RunOptions ResilientNorth(bool escape=true, bool avoid=true, double roundLimit=600) =>
    new(Controller:TreasureController.Dynamic, EntryIsland:EntryIsland.North, AfterPot:CompletionAction.SingleWorldCycle,
        PrepositionSeconds:0, LongWaitSeconds:100, ReentryRetries:2, AutoRecoverNoTreasure:true, AutoRevive:true,
        TreasureRoundSeconds:roundLimit, AvoidNorthReroll:avoid,
        Northern:new NorthOptions(ReturnToCamp:true, UseWind:true, Escape:escape, RefinementSteps:6, UseNinja:false),
        SouthReturnToCamp:false);

Test("entry normal arrival and zoning delay require continuous loaded stability",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    Check(r.Engine.EntryStatus==EntryObservation.WaitingForZone,"initial entry status wrong");
    // Zoning into 1346 with Ready=false for 15 seconds must stay in Entering.
    r.Host.Game=r.Host.Game with {Territory=1346,Ready=false,Zoning=true,Position=NorthRoute.Camp};
    for(var i=0;i<15;i++)r.Step();
    Check(r.Engine.State==Phase.Entering && r.Engine.EntryStatus==EntryObservation.Zoning,"zoning delay confirmed early");
    // Ready for only 1 second must still stabilize, not confirm immediately.
    r.Host.Game=r.Host.Game with {Ready=true,Zoning=false};
    r.Step();
    Check(r.Engine.State==Phase.Entering && r.Engine.EntryStatus==EntryObservation.StabilizingArrival,"arrived without stability window");
    r.Step(2);
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.EntryStatus==EntryObservation.Arrived &&
        r.Engine.EntryRecoveryAttempts==0,"stable arrival did not complete");
});

Test("brief 1346 entry bounce-back to 1278 triggers DR-safe recovery and succeeds on retry",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1,"missing initial entry command");
    // Reproduce 13:31:28 -> 13:31:29 brief 1346 flicker during zoning then back to 1278.
    r.Host.Game=r.Host.Game with {Territory=1346,Ready=false,Zoning=true};r.Step();
    r.Host.Game=r.Host.Game with {Territory=1278,Ready=false,Zoning=true,Position=VillageCoordinates.Anchor};r.Step();
    r.Host.Game=r.Host.Game with {Territory=1278,Ready=true,Zoning=false,Position=VillageCoordinates.Anchor};
    r.Host.DrTaskStatus=DrTaskState.Busy;
    r.Step();r.Step(3);
    Check(r.Engine.State==Phase.Recovering && r.Engine.EntryStatus==EntryObservation.BouncedBack &&
        r.Engine.EntryRecoveryAttempts==1,"bounce-back did not enter entry recovery");
    // While DR task is still active, no new /pdrfe may be dispatched.
    r.Step(60);
    Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1,"dispatched parallel DR entry while busy");
    // Once DR finishes and backoff passes, entry resumes cleanly.
    r.Host.DrTaskStatus=DrTaskState.Idle;r.Host.AutoEntryArrival=true;
    r.Until(Phase.Entering,60);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2,"recovery did not retry /pdrfe ocn");
    r.Step();r.Step(2);
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.EntryRecoveryAttempts==0,"retry arrival did not clear recovery count");
});

Test("village coordinate anomaly ignores brief zoning flicker and recovers sustained north-camp mismatch via Lifestream",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    // Transient 2-second mismatch (e.g. loading frame) must not false-trigger coordinate anomaly.
    r.Host.Game=r.Host.Game with {Territory=1278,Ready=true,Zoning=false,Position=new(882.2f,258.5f,882f)};
    r.Step();r.Step(2);
    Check(r.Engine.State==Phase.Entering,"transient mismatch false-triggered recovery");
    r.Host.Game=r.Host.Game with {Position=VillageCoordinates.Anchor};
    r.Step();
    Check(r.Engine.State==Phase.Entering && r.Engine.EntryRecoveryAttempts==0,"normal coords did not reset mismatch timer");
    // Sustained (>5s) mismatch matching 13:31 incident triggers coordinate recovery via City -> Village.
    r.Host.Game=r.Host.Game with {Position=new(882.2f,258.5f,882f)};
    r.Step();r.Step(5);
    Check(r.Engine.State==Phase.Recovering && r.Engine.EntryStatus==EntryObservation.CoordinateAnomaly,"sustained mismatch not detected");
    r.Host.DrEntryAbortedValue=true;
    r.Host.DrEntryDetailValue="等待进入目标区域: 1346 执行时间过长";
    r.Host.AutoEntryArrival=true;
    r.Until(Phase.TravelingToCity,60);
    r.Until(Phase.TravelingToVillage,60);
    r.Until(Phase.Entering,60);
    Check(r.Host.Travels.SequenceEqual(new[]{"city","village"}),"did not recover coordinates via normal city->village teleport");
    Check(!VillageCoordinates.IsAnomalous(r.Host.VillageLandingPosition) && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2,"entry did not resume after verified landing");
    r.Step();r.Step(2);
    Check(r.Engine.State==Phase.EvaluatingWait,"post-coordinate-recovery arrival failed");
});

Test("coordinate recovery backs off with clear reason when Lifestream is unavailable or landing remains anomalous",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=new(882.2f,258.5f,882f)};
    r.Host.BeginCityTravelSucceeds=false;
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Recovering,30);
    Check(r.Engine.EntryStatus==EntryObservation.CoordinateAnomaly,"startup village mismatch not recovered");
    var travelsBefore=r.Host.Travels.Count;
    for(var i=0;i<25;i++)r.Step();
    // Should attempt once after backoff, not spam every frame, and never send /pdrfe while anomalous.
    Check(r.Engine.State==Phase.Recovering && r.Host.Travels.Count-travelsBefore<=2 &&
        r.Host.Commands.Count(c=>c=="/pdrfe ocn")==0,"spammed city teleport or entered with anomalous coordinates");
    Check(r.Engine.EntryDetail.Contains("暂不可用") || r.Engine.EntryDetail.Contains("重试"),"missing clear backoff reason");
    // Now Lifestream becomes available, but returns with still-anomalous landing once, then normal landing.
    r.Host.BeginCityTravelSucceeds=true;
    r.Host.PreservePositionOnVillage=false;
    r.Host.VillageLandingPosition=new(882.2f,258.5f,882f);
    r.Until(Phase.TravelingToVillage,120);
    r.Step();r.Step(6);
    Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==0,"accepted anomalous village landing");
    r.Host.VillageLandingPosition=VillageCoordinates.Anchor;
    r.Host.AutoEntryArrival=true;
    r.Until(Phase.Entering,200);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1,"did not resume once landing became valid");
});

Test("DrEntryLog parses exact 13:31 DR timeout line and ignores pre-arm history",()=>{
    using var log=new LogFixture();
    var before=DateTimeOffset.Parse("2026-12-21T13:31:20.000+08:00");
    var armedAt=DateTimeOffset.Parse("2026-12-21T13:31:25.784+08:00");
    File.WriteAllText(log.Path,
        $"{before:yyyy-MM-dd HH:mm:ss.fff zzz} [WRN] [DailyRoutines] 放弃了所有任务 (原因: 任务 等待进入目标区域: 1346 执行时间过长)\n");
    var watcher=new DrEntryLog(log.Path);
    watcher.Arm(armedAt,1346);
    Check(!watcher.Poll().Aborted,"pre-arm DR timeout contaminated new entry");
    File.AppendAllText(log.Path,
        "2026-12-21 13:31:56.433 +08:00 [WRN] [DailyRoutines] 放弃了所有任务 (原因: 任务 等待进入目标区域: 1346 执行时间过长)\n");
    var res=watcher.Poll();
    Check(res.Aborted && res.Detail.Contains("等待进入目标区域: 1346"),"failed to parse live DR timeout line");
    // Verify engine reacts to DrEntryAborted during Entering without waiting full 120s timeout.
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    r.Step(10);
    r.Host.DrEntryAbortedValue=true;
    r.Host.DrEntryDetailValue=res.Detail;
    r.Step();r.Step(3);
    Check(r.Engine.State==Phase.Recovering && r.Engine.EntryStatus==EntryObservation.DrTimedOut,"DR timeout did not trigger entry recovery");
});

Test("repeated entry timeouts extend backoff past batch limit without permanently faulting",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    // Simulate 4 consecutive 120s entry timeouts (> EntryRecoveryBatchSize=3).
    for(var attempt=1;attempt<=4;attempt++)
    {
        r.Step(121);
        Check(r.Engine.State==Phase.Recovering && r.Engine.Active && r.Engine.EntryRecoveryAttempts==attempt,
            $"entry timeout {attempt} faulted permanently or lost attempt count");
        if(attempt==4)
        {
            // Past batch limit (3), 4th backoff must be extended (120s), not immediate retry.
            r.Step(60);
            Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==attempt,
                "extended backoff after batch limit retried too early");
        }
        r.Until(Phase.Entering,200);
    }
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==5,"did not continue retrying after extended backoff");
    // Final entry succeeds -> resets attempt counter.
    r.Host.Game=r.Host.Game with {Territory=1346,Position=NorthRoute.Camp};
    r.Step();r.Step(2);
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.EntryRecoveryAttempts==0,"arrival did not reset entry recovery attempts");
});

Test("receiving treasure status during entry recovery pauses recovery without clearing or entering",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    r.Step(121);
    Check(r.Engine.State==Phase.Recovering,"did not enter recovery");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};
    var cmds=r.Host.Commands.Count;var travels=r.Host.Travels.Count;
    for(var i=0;i<120;i++)r.Step();
    Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count==cmds && r.Host.Travels.Count==travels,
        "treasure status was interrupted during entry recovery");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Until(Phase.Entering,60);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2,"did not resume once treasure status ended");
});

Test("external navigation takeover during entry recovery is never stopped",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    r.Step(121);
    Check(r.Engine.State==Phase.Recovering,"did not enter recovery");
    // Simulate foreign Navex plan while waiting in recovery.
    r.Host.NavBusy=true;r.Host.ActivePlan=777;
    var stops=r.Host.NavStops;
    for(var i=0;i<80;i++)r.Step();
    Check(r.Engine.State==Phase.Recovering && r.Host.NavStops==stops && r.Host.ActivePlan==777 &&
        !r.Host.Released.Contains(777) && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1,
        "entry recovery stopped external navigation or entered while external nav was busy");
    r.Host.NavBusy=false;r.Host.ActivePlan=0;
    r.Until(Phase.Entering,60);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2,"did not resume after external nav finished");
});

Test("entry recovery strictly respects user stop, logout, character switch, and does not widen unrelated faults",()=>{
    // 1. User manual stop during recovery
    var stopped=new Rig();
    stopped.Host.Game=stopped.Host.Game with {Territory=1278,Position=new(882.2f,258.5f,882f)};
    stopped.Host.AutoTravelArrival=false;
    stopped.Start(ResilientNorth());
    stopped.Until(Phase.TravelingToCity,60);
    stopped.Engine.Stop(stopped.Time);
    var aborts=stopped.Host.TravelAborts;
    stopped.Step(120);
    Check(stopped.Engine.State==Phase.Idle && aborts==1 && !stopped.Host.Commands.Contains("/pdrfe ocn"),
        "manual stop did not halt entry recovery cleanly");
    // 2. Logout during Entering
    var logout=new Rig();
    logout.Host.Game=logout.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    logout.Host.AutoEntryArrival=false;
    logout.Start(ResilientNorth());logout.Until(Phase.Entering);
    logout.Host.Game=logout.Host.Game with {LoggedIn=false};logout.Step();
    Check(logout.Engine.State==Phase.Faulted && logout.Engine.EntryRecoveryAttempts==0,"logout triggered auto recovery");
    // 3. Character switch during Recovering
    var switched=new Rig();
    switched.Host.Game=switched.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    switched.Host.AutoEntryArrival=false;
    switched.Start(ResilientNorth());switched.Until(Phase.Entering);switched.Step(121);
    Check(switched.Engine.State==Phase.Recovering,"setup failed");
    switched.Host.Game=switched.Host.Game with {CharacterId=99999};switched.Step();
    Check(switched.Engine.State==Phase.Faulted,"character switch did not fault immediately");
    // 4. Unrelated error (unexpected territory 900 during entry) must still Fault
    var wrongZone=new Rig();
    wrongZone.Host.Game=wrongZone.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    wrongZone.Host.AutoEntryArrival=false;
    wrongZone.Start(ResilientNorth());wrongZone.Until(Phase.Entering);
    wrongZone.Host.Game=wrongZone.Host.Game with {Territory=900};wrongZone.Step();
    Check(wrongZone.Engine.State==Phase.Faulted,"unexpected zone was widened into auto-recovery");
});

Test("north first chest uses avoidance and combat escape without reroll camp, wind, or 20-point pool",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073u],Position=PotZones.North.SouthCenter};
    r.Start(ResilientNorth(escape:true,avoid:true));
    r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==30 && r.Host.SamplesLoaded==1 && r.Host.Camps==0 && r.Host.Swaps==0,
        "north first chest should load avoidance without reroll camp/20-point pool");
    var truth=PotPoints.For(1346,PotSide.South)[8];
    r.Host.AutoArrive=false;
    r.Hint(HintToward(truth,r.Host.Game.Position));
    r.Step();
    Check(r.Host.PlansCreated>=1,"north first chest did not use guarded Navex plan");
    // Reproduce 07:36: mounted combat near candidate -> escapes away instead of probing next to mob!
    var beforePos=r.Host.Game.Position;
    var probesBefore=r.Host.ItemUses;
    r.Host.AutoArrive=true;
    r.Host.Zones=[new(beforePos+Vector3.UnitX*5,15.5f)];
    r.Host.Game=r.Host.Game with {Mounted=true,InCombat=true};
    for(var i=0;i<8;i++)r.Step();
    Check(Vector3.Distance(r.Host.Game.Position,beforePos)>10 && r.Host.ItemUses==probesBefore &&
        r.Host.Camps==0 && r.Host.Swaps==0 && r.Engine.CandidateCount<=30 && r.Engine.CandidateExclusions==0,
        "north first chest did not escape combat cleanly or triggered reroll logic");
    // Drop combat -> resumes first chest search and opens coffer.
    r.Host.Game=r.Host.Game with {InCombat=false};
    r.Host.Zones.Clear();
    SolveSelf(r,truth);
    r.Host.PotObject=new(301,r.Host.Game.Position,2014742u, true,false,true);
    SelfOpen(r);
    Check(r.Engine.CoffersOpened==1 && r.Host.Camps==0 && r.Host.Swaps==0,"first chest failed to finish after escape");
});

Test("AggroZone.EscapeBlocker allows exiting chasing mob curve while blocking deeper entry, re-entry, and other mobs",()=>{
    var chaser=new AggroZone(Vector3.Zero,15.5f);
    var other=new AggroZone(new(25,0,25),12f);
    // Player at (5,0,0) inside chaser (15.5m): slight curve around obstacle then exiting to (35,0,10) is ALLOWED.
    Check(AggroZone.EscapeBlocker(new(5,0,0),[new(4.6f,0,4),new(18,0,8),new(35,0,10)],[chaser,other])==null,
        "valid curved exit from chasing mob was wrongly cancelled");
    // Walking >2m deeper into chaser center is REJECTED.
    Check(AggroZone.EscapeBlocker(new(8,0,0),[new(3,0,0),new(-30,0,0)],[chaser])!=null,
        "path walking deeper through chasing mob was allowed");
    // Ending still inside chaser is REJECTED.
    Check(AggroZone.EscapeBlocker(new(5,0,0),[new(10,0,0)],[chaser])!=null,
        "escape ending inside chasing mob zone was allowed");
    // Exiting then re-entering chaser is REJECTED.
    Check(AggroZone.EscapeBlocker(new(5,0,0),[new(20,0,0),new(10,0,0),new(30,0,0)],[chaser])!=null,
        "re-entering chasing mob after exit was allowed");
    // Running into a DIFFERENT mob is strictly REJECTED.
    Check(AggroZone.EscapeBlocker(new(5,0,0),[new(22,0,22),new(40,0,40)],[chaser,other])!=null,
        "escape path into a second mob was allowed");
});

Test("north reroll escape tracks movement progress and rotates to alternate direction instead of repeating blocked route",()=>{
    var r=NorthSecond(new(ReturnToCamp:false,Escape:true));
    var origin=r.Host.Game.Position;
    r.Host.AutoArrive=false;
    // Place chasing mob right next to player (06:35 pattern: 15.6m zone covering player).
    r.Host.Zones=[new(origin+Vector3.UnitX*4,15.6f)];
    r.Host.Game=r.Host.Game with {InCombat=true};
    // First direction stalls with no movement progress -> after 4s EscapeDanger must abandon it and pick a distinct direction!
    var plannedGoals=new List<Vector3>();
    for(var i=0;i<20;i++)
    {
        r.Step();
        if(r.Host.PlansCreated>plannedGoals.Count)plannedGoals.Add(r.Host.Planned);
    }
    var distinct=plannedGoals.Distinct().ToArray();
    Check(distinct.Length>=2 && Vector3.Distance(distinct[0],distinct[1])>=10,
        "stalled escape repeated the same blocked direction instead of rotating");
    // Now allow arrival on the rotated safe direction -> character escapes and combat clears.
    r.Host.AutoArrive=true;
    for(var i=0;i<6;i++)r.Step();
    Check(Vector3.Distance(r.Host.Game.Position,origin)>=10,"did not escape on alternate route");
    r.Host.Game=r.Host.Game with {InCombat=false};
    r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==20,"reroll candidates lost after rotated escape");
});

Test("Navex enforces identical danger checks on north first chest and combat escape",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073u],Position=PotZones.North.SouthCenter};
    r.Start(ResilientNorth(escape:true,avoid:true));
    r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);

    var truth=PotPoints.For(1346,PotSide.South)[8];
    var origin=r.Host.Game.Position;
    var dangerPoint=origin+new Vector3(15,0,0);
    r.Host.Zones=[new(dangerPoint,12f)];
    r.Host.PathFor=to=>[dangerPoint,to];
    r.Hint(HintToward(truth,origin));
    var movesBefore=r.Host.Moves.Count;
    for(var i=0;i<6;i++)r.Step();
    Check(r.Host.PlansCreated>0 && r.Host.Moves.Count==movesBefore,"unsafe path");
    r.Host.Game=r.Host.Game with {InCombat=true};r.Host.PathFor=p=>[p];
    for(var i=0;i<8;i++)r.Step();
    Check(Vector3.Distance(r.Host.Game.Position,origin)>=10,"safe escape failed");
});

Test("combined north avoidance, escape, Navex, death/revive never reset whole-round 600s timeout",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073u],Position=PotZones.North.SouthCenter};
    r.Start(ResilientNorth(escape:true,avoid:true,roundLimit:600));
    r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);
    // Spend 200s in first chest escape + Navex fallback.
    r.Host.NavexReady=false;
    r.Host.Zones=[new(r.Host.Game.Position+Vector3.UnitX*4,15f)];
    r.Host.Game=r.Host.Game with {InCombat=true};
    r.Step(5);r.Step(195);
    r.Host.Game=r.Host.Game with {InCombat=false};r.Host.NavexReady=true;r.Host.Zones.Clear();
    r.Until(Phase.AwaitingHint);
    // Die and auto-revive (takes ~15s) -> must preserve candidates and NOT reset 600s deadline.
    ReviveSelf(r);
    r.Until(Phase.AwaitingHint);
    Check(r.Engine.DeathsRecovered==1 && r.Engine.State==Phase.AwaitingHint,"revive failed during combined north scenario");
    // Open first chest and enter reroll -> spend remaining budget past 600s total.
    r.Hint(new(HintKind.Found));
    r.Host.PotObject=new(404,r.Host.Game.Position,2014742u, true,false,true);
    SelfOpen(r,true);
    r.Hint(new(HintKind.SecondChance));
    r.Until(Phase.AwaitingHint);
    // Advance past total 600s from FATE end (already ~230s elapsed -> +400s exceeds 600s).
    r.Step(400);
    Check(r.Engine.State==Phase.AbandoningTreasure,"combined escape/revive/reroll reset the 600s round deadline");
    r.Until(Phase.ReentryDelay);
    Check(r.Engine.TreasureRoundsAbandoned==1 && r.Engine.RoundsCompleted==0 &&
        r.Host.Commands.Contains("/pdr leaveduty"),"round timeout did not abandon cleanly without counting success");
});

// --- Regression tests for code review fixes (Issues 1-3) ---

Test("EscapeBlocker rejects direct center-crossing segment and multi-step cumulative inward creep while preserving curved exits and height",()=>{
    var chaser=new AggroZone(Vector3.Zero,15f);
    var other=new AggroZone(new(28,0,28),12f);
    // Bug 1 reproduction: (8,0,0) -> (-20,0,0) cuts directly through monster center (0,0,0).
    Check(AggroZone.EscapeBlocker(new(8,0,0),[new(-20,0,0)],[chaser])!=null,
        "direct segment crossing monster center was allowed");
    // Bug 2 reproduction: multi-step short inward creep (each step <=1.5m) reaches 0.5m from center.
    Check(AggroZone.EscapeBlocker(new(8,0,0),
        [new(6.5f,0,0),new(5,0,0),new(3.5f,0,0),new(2,0,0),new(0.5f,0,0),new(-20,0,0)],[chaser])!=null,
        "cumulative multi-step inward creep was allowed");
    // Valid curved exit around obstacle with small dip (<2m) remains allowed.
    Check(AggroZone.EscapeBlocker(new(8,0,0),[new(6.5f,0,6),new(20,0,12)],[chaser,other])==null,
        "valid curved exit from (8,0,0) was wrongly blocked");
    Check(AggroZone.EscapeBlocker(new(5,0,0),[new(4.6f,0,4),new(18,0,8),new(35,0,10)],[chaser,other])==null,
        "valid curved exit from (5,0,0) was wrongly blocked");
    Check(AggroZone.EscapeBlocker(new(0.5f,0,0),[new(20,0,0)],[chaser])==null,
        "straight outward exit when very close to mob was blocked");
    // Height checks: crossing 10m above monster is safe; climbing above then crossing is safe;
    // diagonal slope passing through (0, 3.4, 0) within +-6m floor MUST be rejected.
    Check(AggroZone.EscapeBlocker(new(8,10,0),[new(-20,10,0)],[chaser])==null,
        "high-floor path above monster was wrongly blocked");
    Check(AggroZone.EscapeBlocker(new(8,0,0),[new(8,10,0),new(-20,10,0)],[chaser])==null,
        "climb-then-cross above monster was wrongly blocked");
    Check(AggroZone.EscapeBlocker(new(8,0,0),[new(-20,12,0)],[chaser])!=null,
        "diagonal slope cutting through monster floor was allowed");
    // Reject the center crossing even when a valid endpoint is returned.
    var r=NorthSecond(new(ReturnToCamp:false,Escape:true));
    var origin=r.Host.Game.Position;
    var mobCenter=origin-new Vector3(8,0,0);
    r.Host.Zones=[new(mobCenter,15f)];

    var unsafeTarget=mobCenter-new Vector3(20,0,0);
    r.Host.PathFor=p=>[unsafeTarget,p];
    r.Host.Game=r.Host.Game with {InCombat=true};
    var movesBefore=r.Host.Moves.Count;
    for(var i=0;i<6;i++)r.Step();
    Check(r.Host.PlansCreated>0 && r.Host.Moves.Count==movesBefore,"center crossing");
});

foreach(var missing in new[]{"not ready","projection null","projection exception"})
Test($"Navex escape waits for verified ground then recovers ({missing})",()=>{
    var r=NorthSecond(new(ReturnToCamp:false,Escape:true));var origin=r.Host.Game.Position;
    r.Host.NavexReady=missing!="not ready";r.Host.ThrowProject=missing=="projection exception";r.Host.NavexProjectNull=missing=="projection null";
    r.Host.Game=r.Host.Game with {InCombat=true};r.Host.Zones=[new(origin+Vector3.UnitX*4,15f)];
    var count=r.Host.Moves.Count;
    for(int i=0;i<8;i++)r.Step();
    Check(r.Host.Moves.Count==count && r.Engine.CandidateCount>0,"moved without verified ground");
    r.Host.NavexReady=true;r.Host.ThrowProject=r.Host.NavexProjectNull=false;
    for(int i=0;i<15 && r.Host.Moves.Count==count;i++)r.Step();
    Check(r.Host.Moves.Count>count,"failed to resume");
});
Test("Navex unavailable preserves candidates, round timeout and external navigation",()=>{
    // 1. Both unready -> backoff, preserve candidates, still honor 600s round deadline.
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073u],Position=PotZones.North.SouthCenter};
    r.Start(ResilientNorth(escape:true,avoid:true,roundLimit:600));
    r.Until(Phase.Fighting);
    r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);
    r.Host.NavexReady=false;
    r.Host.Zones=[new(r.Host.Game.Position+Vector3.UnitX*4,15f)];
    r.Host.Game=r.Host.Game with {InCombat=true};
    var movesBefore=r.Host.Moves.Count;
    for(var i=0;i<20;i++)r.Step();
    Check(r.Engine.Active && r.Engine.CandidateCount==30 && r.Host.Moves.Count==movesBefore,"both-unready escape moved or lost candidates");
    r.Step(590);
    Check(r.Engine.State==Phase.AbandoningTreasure,"both-unready escape ignored 600s round deadline");
    // 2. External nav takeover during Navex escape is never stopped; manual Stop immediately halts.
    var r2=NorthSecond(new(ReturnToCamp:false,Escape:true));
    r2.Host.NavexReady=false;
    r2.Host.NavBusy=true;
    var stopsBefore=r2.Host.NavStops;
    r2.Host.Game=r2.Host.Game with {InCombat=true};
    for(var i=0;i<10;i++)r2.Step();
    Check(r2.Host.NavStops==stopsBefore && r2.Host.ActivePlan==0,"escape cancelled or collided with external navigation");
    r2.Engine.Stop(r2.Time);
    r2.Host.NavBusy=false;
    r2.Step(20);
    Check(r2.Engine.State==Phase.Idle && r2.Host.ActivePlan==0,"manual stop did not halt escape");
});

Test("DR task Busy past 35s and 100s still blocks parallel retry until confirmed Idle",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    // Bounce-back to 1278 while DR task stays Busy for 120 seconds (>35s and >90s).
    r.Host.Game=r.Host.Game with {Territory=1346,Ready=false,Zoning=true};r.Step();
    r.Host.Game=r.Host.Game with {Territory=1278,Ready=true,Zoning=false,Position=VillageCoordinates.Anchor};
    r.Host.DrTaskStatus=DrTaskState.Busy;
    r.Host.DrTaskDetail="DR FieldEntryCommand 运行中（队列=2，任务=等待进入目标区域: 1346）";
    r.Step();r.Step(3);
    Check(r.Engine.State==Phase.Recovering,"did not enter recovery");
    for(var i=0;i<120;i++)r.Step();
    Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1 &&
        r.Engine.LastDrTask.State==DrTaskState.Busy,"dispatched parallel /pdrfe while DR was still Busy past 35s/100s");
    // Now DR finishes (Idle) -> requires stability confirm then retries cleanly.
    r.Host.DrTaskStatus=DrTaskState.Idle;
    r.Host.DrTaskDetail="DR FieldEntryCommand TaskHelper 空闲";
    r.Host.AutoEntryArrival=true;
    r.Until(Phase.Entering,20);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2,"did not resume after DR became Idle");
});

Test("DR Unknown or throwing state never treats 35s as idle, waits conservative 90s without abort log, and recovers cleanly",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Host.ThrowDrTaskRead=true;
    r.Start(ResilientNorth());
    r.Until(Phase.Entering);
    // Bounce-back with DR state throwing (-> Unknown) and NO abort log.
    r.Host.Game=r.Host.Game with {Territory=1346,Ready=false,Zoning=true};r.Step();
    r.Host.Game=r.Host.Game with {Territory=1278,Ready=true,Zoning=false,Position=VillageCoordinates.Anchor};
    r.Step();r.Step(3);
    Check(r.Engine.State==Phase.Recovering,"did not enter recovery");
    // Wait 45 seconds (> old 35s quiet timer!): must STILL be waiting conservatively, NOT retrying!
    for(var i=0;i<45;i++)r.Step();
    Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1 &&
        r.Engine.LastDrTask.State==DrTaskState.Unknown && r.Engine.EntryDetail.Contains("未知"),
        "DR Unknown was falsely treated as Idle at 35s");
    // Continue past conservative 90s + 10s stationary window -> performs conservative retry (no infinite deadlock).
    r.Host.AutoEntryArrival=true;
    r.Until(Phase.Entering,80);
    Check(r.Host.Commands.Count(c=>c=="/pdrfe ocn")==2 &&
        r.Host.Notices.Any(n=>n.Contains("保守恢复")),
        "DR Unknown deadlocked infinitely or lacked explicit conservative warning");
});

Test("DrEntryLog ignores unrelated DR modules, wrong-island aborts, and prior-request aborts",()=>{
    using var log=new LogFixture();
    var t0=DateTimeOffset.Parse("2026-12-21T13:31:20.000+08:00");
    var armedAt=DateTimeOffset.Parse("2026-12-21T13:31:25.784+08:00");
    File.WriteAllText(log.Path,
        $"{t0:yyyy-MM-dd HH:mm:ss.fff zzz} [WRN] [DailyRoutines] 放弃了所有任务 (原因: 任务 等待进入目标区域: 1346 执行时间过长)\n");
    var watcher=new DrEntryLog(log.Path);
    watcher.Arm(armedAt,1346);
    // Unrelated DR module abort (market/crafting) must NOT match.
    File.AppendAllText(log.Path,
        "2026-12-21 13:31:35.000 +08:00 [WRN] [DailyRoutines] 放弃了所有任务 (原因: 任务 市场交易板查询 执行时间过长)\n");
    // Wrong-island abort (1252 while waiting for 1346) must NOT match.
    File.AppendAllText(log.Path,
        "2026-12-21 13:31:40.000 +08:00 [WRN] [DailyRoutines] 放弃了所有任务 (原因: 任务 等待进入目标区域: 1252 执行时间过长)\n");
    Check(!watcher.Poll().Aborted,"unrelated DR module or wrong-island abort false-triggered DrEntryLog");
    // Exact current-request 1346 abort MUST match.
    File.AppendAllText(log.Path,
        "2026-12-21 13:31:56.433 +08:00 [WRN] [DailyRoutines] 放弃了所有任务 (原因: 任务 等待进入目标区域: 1346 执行时间过长)\n");
    var res=watcher.Poll();
    Check(res.Aborted && res.Detail.Contains("1346"),"valid current-request abort was not matched");
});

Test("DrTaskReader distinguishes Busy, Idle, null TaskHelper (Unknown), and disabled/disposed module",()=>{
    var helperType=typeof(FakeDrTaskHelper).FullName!;
    var busy=new FakeDrModule(true,false,new FakeDrTaskHelper{IsBusy=true,CurrentTasksCount=2,CurrentTaskName="等待进入目标区域: 1346"});
    var idle=new FakeDrModule(true,false,new FakeDrTaskHelper{IsBusy=false,CurrentTasksCount=0,CurrentTaskName=""});
    var nullHelper=new FakeDrModule(true,false,null);
    var disabled=new FakeDrModule(false,false,new FakeDrTaskHelper{IsBusy=false,CurrentTasksCount=0});
    var disposed=new FakeDrModule(true,true,new FakeDrTaskHelper{IsBusy=false,CurrentTasksCount=0});
    var rBusy=DrTaskReader.ReadModule(busy,helperType);
    var rIdle=DrTaskReader.ReadModule(idle,helperType);
    var rNull=DrTaskReader.ReadModule(nullHelper,helperType);
    var rDis=DrTaskReader.ReadModule(disabled,helperType);
    var rDisp=DrTaskReader.ReadModule(disposed,helperType);
    Check(rBusy.State==DrTaskState.Busy && rBusy.Detail.Contains("1346"),"DrTaskReader missed Busy");
    Check(rIdle.State==DrTaskState.Idle,"DrTaskReader missed Idle");
    Check(rNull.State==DrTaskState.Unknown,"null TaskHelper was masked as Idle");
    Check(rDis.State==DrTaskState.Unknown && rDisp.State==DrTaskState.Unknown,"disabled/disposed module masked as Idle");
});

Test("DR waiting period respects treasure status, external navigation takeover, and user Stop",()=>{
    // 1. Treasure status during DR Unknown wait pauses and never sends /pdrfe or travel.
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};
    r.Host.AutoEntryArrival=false;
    r.Host.DrTaskStatus=DrTaskState.Unknown;
    r.Start(ResilientNorth());r.Until(Phase.Entering);
    r.Host.Game=r.Host.Game with {Territory=1346,Ready=false,Zoning=true};r.Step();
    r.Host.Game=r.Host.Game with {Territory=1278,Ready=true,Zoning=false,Position=VillageCoordinates.Anchor};
    r.Step();r.Step(3);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};
    for(var i=0;i<120;i++)r.Step();
    Check(r.Engine.State==Phase.Recovering && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1 && r.Host.Travels.Count==0,
        "treasure status was interrupted while waiting on DR");
    // 2. External navigation during DR wait is never stopped and resets stationary quietness.
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};
    r.Host.NavBusy=true;
    var stopsBefore=r.Host.NavStops;
    for(var i=0;i<30;i++)r.Step();
    Check(r.Host.NavStops==stopsBefore && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1,
        "DR wait cancelled external navigation or retried during external nav");
    // 3. User Stop halts cleanly with zero further commands.
    r.Engine.Stop(r.Time);
    r.Host.NavBusy=false;
    r.Step(120);
    Check(r.Engine.State==Phase.Idle && r.Host.Commands.Count(c=>c=="/pdrfe ocn")==1,"user stop did not halt DR recovery wait");
});
Rig NorthCampTrip(Vector3 position,uint fate=2072,bool arrival=true,bool crystal=true,bool confirm=false)
{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1346,Position=position,ActiveFates=[fate]};
    r.Host.TravelReturnArrival=arrival;r.Host.CampCrystalAccepted=crystal;
    r.Host.TravelReturnNeedsConfirm=confirm;
    r.Host.TravelReturnLanding=NorthRoute.Camp+new Vector3(23,0,23);
    r.Start(new(Controller:TreasureController.Dynamic,EntryIsland:EntryIsland.North,AutoRecoverNoTreasure:true,
        AutoRevive:true,TreasureRoundSeconds:600));
    r.Until(Phase.Teleporting);return r;
}
foreach(var trip in new[]{(PotZones.North.SouthCenter,2072u),(new Vector3(-86,60.596237f,-737),2073u)})
Test($"north travel returns from former FATE/coffer before using camp crystal {trip.Item2}",()=>{
    var r=NorthCampTrip(trip.Item1,trip.Item2);
    r.Until(Phase.WaitingFate);
    Check(r.Host.NorthTravelReturns==1 && r.Host.CampCrystalCalls==1 &&
        r.Host.Moves.Any(p=>NorthRoute.At(p,NorthRoute.Camp,4.4f,4)) &&
        r.Host.CampTravelEvents.SequenceEqual(new[]{"亚返回","主水晶"}) &&
        !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")) && !r.Host.Game.HasTreasureStatus,
        "did not return, approach and transfer in order without a treasure buff");
});
Test("north camp travel skips return when already in camp and skips crystal when already at destination",()=>{
    var camp=NorthCampTrip(NorthRoute.Camp);camp.Until(Phase.WaitingFate);
    Check(camp.Host.NorthTravelReturns==0 && camp.Host.CampCrystalCalls==1,"unnecessary camp return");
    var target=NorthCampTrip(PotZones.Aetherytes["沉没圣堂前"]);target.Until(Phase.WaitingFate);
    Check(target.Host.NorthTravelReturns==0 && target.Host.CampCrystalCalls==0,"unnecessary destination travel");
});
Test("north camp travel confirms only its own accepted return window",()=>{
    var r=NorthCampTrip(PotZones.North.SouthCenter,confirm:true);r.Until(Phase.WaitingFate);
    Check(r.Host.NorthTravelReturns==1 && r.Host.NorthTravelConfirms==1,"return confirmation ownership");
    var rejected=NorthCampTrip(PotZones.North.SouthCenter,arrival:false);rejected.Host.TravelReturnAccepted=false;
    rejected.Until(Phase.Recovering);
    Check(rejected.Host.NorthTravelReturns==2 && rejected.Host.NorthTravelConfirms==0 && rejected.Host.CampCrystalCalls==0,
        "confirmed a rejected return or used crystal without camp arrival");
});
Test("accepted north return without actual landing has bounded retries then recovers",()=>{
    var r=NorthCampTrip(PotZones.North.SouthCenter,arrival:false);r.Until(Phase.Recovering);
    Check(r.Engine.Active && r.Engine.RecoveryCount==1 && r.Host.NorthTravelReturns==2 &&
        r.Host.CampCrystalCalls==0 && !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")),
        "return dispatch was mistaken for landing");
});
Test("north crystal rejected by native menu never falls back to /pdr ptp and recovers cleanly",()=>{
    var r=NorthCampTrip(PotZones.North.SouthCenter,crystal:false);
    r.Until(Phase.Recovering);
    Check(r.Host.NorthTravelReturns==1 && r.Host.CampCrystalCalls==3 && r.Engine.RecoveryCount==1 &&
        !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")),"rejected native menu crystal fell back to /pdr ptp or failed to recover");
});
Test("north crystal accepted but no arrival retries three times and recovers",()=>{
    var r=NorthCampTrip(NorthRoute.Camp);r.Host.AutoPotTeleportArrival=false;
    r.Until(Phase.Recovering);
    Check(r.Host.CampCrystalCalls==3 && r.Engine.RecoveryCount==1 && r.Engine.CoffersOpened==0 &&
        !r.Host.Commands.Any(c=>c.StartsWith("/pdr ptp ")),"false crystal arrival or endless retry");
});
Test("north travel pauses on treasure status and never starts return during combat",()=>{
    var r=NorthCampTrip(PotZones.North.SouthCenter);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Step(200);
    Check(r.Engine.Active && r.Host.NorthTravelReturns==0 && r.Host.CampCrystalCalls==0,
        "new treasure was interrupted or timed out into a hard stop");
    var combat=NorthCampTrip(PotZones.North.SouthCenter);
    combat.Host.Game=combat.Host.Game with {InCombat=true};combat.Step(3);
    Check(combat.Host.NorthTravelReturns==0 && combat.Host.CampCrystalCalls==0,"returned in combat");
});
Test("north travel releases its approach if FATE disappears without treasure",()=>{
    var r=NorthCampTrip(PotZones.North.SouthCenter,arrival:false);
    for(int i=0;i<12 && r.Host.NorthTravelReturns==0;i++)r.Step();
    Check(r.Host.NorthTravelReturns==1,"return did not start");
    r.Host.Game=r.Host.Game with {ActiveFates=[]};r.Until(Phase.EvaluatingWait);
    for(int i=0;i<5;i++)r.Step();
    Check(r.Host.CampCrystalCalls==0 && r.Engine.CoffersOpened==0,"continued chasing vanished FATE");
});
Test("north camp travel preserves external navigation and respects user stop",()=>{
    var r=NorthCampTrip(PotZones.North.SouthCenter);r.Host.NavBusy=true;
    r.Step(3);r.Engine.Stop(r.Time);r.Step(20);
    Check(r.Host.NorthTravelReturns==0 && r.Host.CampCrystalCalls==0 && r.Host.StopEngines.Count==0 &&
        r.Engine.State==Phase.Idle,"external navigation or manual stop ignored");
});
Test("north camp approach requires actual proximity rather than navigation dispatch",()=>{
    var r=NorthCampTrip(PotZones.North.SouthCenter);r.Host.AutoArrive=false;
    r.Until(Phase.Recovering);
    Check(r.Host.Moves.Count==3 && r.Host.CampCrystalCalls==0 && r.Engine.RecoveryCount==1,
        "navigation dispatch mistaken for crystal interaction range");
});
CurrencyGood BuyGood(CurrencyWallet wallet=CurrencyWallet.SouthSilver,uint item=100,int cost=100,int receive=1,int stack=99,bool unique=false,bool hq=false,int row=0)=>
    new(wallet,CurrencyProfile.Get(wallet).Shops[0],row,item,"商品"+item,cost,receive,stack,hq,unique);
PurchaseInventory BuyBag(int balance=9000,int slots=5,params PurchaseStack[] stacks)=>
    new(true,CurrencyProfile.All.ToDictionary(p=>p.Wallet,_=>balance),stacks,slots);
CurrencyPurchaseSettings BuySettings(params CurrencyGood[] goods)
{
    var s=new CurrencyPurchaseSettings {Enabled=true};
    foreach(var g in goods){var w=s.For(g.Wallet);w.Threshold=1000;w.Items[g.Key]=new(){Enabled=true,Quantity=2};}
    return s;
}
Rig Shopping(EntryIsland island=EntryIsland.South,bool atCamp=true)
{
    var r=new Rig();var g=BuyGood(island==EntryIsland.North?CurrencyWallet.NorthSilver:CurrencyWallet.SouthSilver);
    r.Host.Catalog=[g];r.Host.Bag=BuyBag();
    r.Host.Game=r.Host.Game with {ActiveFates=[],Territory=island==EntryIsland.North?1346u:1252u,
        Position=atCamp?CurrencyProfile.Camp(island):Vector3.Zero};
    r.Start(new(EntryIsland:island,Controller:TreasureController.Bocchi,Purchases:BuySettings(g),AutoRecoverNoTreasure:true,AutoRevive:true,TreasureRoundSeconds:600));
    r.Until(Phase.CurrencyPurchase);return r;
}
Test("currency defaults remain disabled and legacy migration keeps existing run options",()=>
{
    var c=new Configuration();Check(!c.Purchases.Enabled && c.Options().Purchases==null,"default buying enabled");
    Check((int)Phase.AbandoningTreasure==30 && (int)Phase.CurrencyPurchase==31,"phase IDs changed");
    var g=BuyGood();c.Purchases=BuySettings(g);var run=c.Options();c.Purchases.For(g.Wallet).Items[g.Key].Quantity=8;
    Check(run.Purchases!.For(g.Wallet).Items[g.Key].Quantity==2,"live config mutated run snapshot");
    var loaded=JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(c))!;
    Check(loaded.Purchases.Enabled && loaded.Purchases.For(g.Wallet).Items[g.Key].Quantity==8,"buy settings lost");
});
Test("currency profiles keep four wallets and separate north south shops",()=>
{
    Check(CurrencyProfile.All.Select(p=>p.ItemId).SequenceEqual(new uint[]{45043,45044,51975,51976}),"wrong currency IDs");
    Check(CurrencyProfile.All.SelectMany(p=>p.Shops).Distinct().Count()==10,"wrong shop mapping");
});
Test("currency planner needs enabled wallet threshold item and loaded inventory",()=>
{
    var g=BuyGood();var s=BuySettings(g);
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag()).Single().Trades==2,"valid plan missing");
    Check(CurrencyPurchasePlan.Build(EntryIsland.North,s,[g],BuyBag()).Count==0,"south bought in north");
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag(999)).Count==0,"threshold ignored");
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],PurchaseInventory.Missing).Count==0,"unloaded inventory used");
    s.For(g.Wallet).Enabled=false;Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag()).Count==0,"wallet disabled ignored");
    s.For(g.Wallet).Enabled=true;s.Enabled=false;Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag()).Count==0,"master disabled ignored");
});
Test("currency queue honors priority and shares wallet budget including reserve",()=>
{
    var a=BuyGood(item:100,cost:700);var b=BuyGood(item:101,cost:100,row:1);var s=BuySettings(a,b);
    var w=s.For(a.Wallet);w.Reserve=100;w.Items[a.Key].Quantity=2;w.Items[b.Key].Quantity=5;w.Items[b.Key].Priority=10;
    var plan=CurrencyPurchasePlan.Build(EntryIsland.South,s,[a,b],BuyBag(2000));
    Check(plan.Count==2 && plan[0].Good==b && plan[0].Trades==5 && plan[1].Trades==2,"priority or reserve wrong");
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[a,b],BuyBag(1500)).Last().Trades==1,"budget reused");
});
Test("currency target owned mode respects multi-item exchange without overshoot",()=>
{
    var g=BuyGood(receive:3);var s=BuySettings(g);var i=s.For(g.Wallet).Items[g.Key];i.Mode=CurrencyQuantityMode.TargetOwned;i.Quantity=10;
    var p=CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag(9000,0,new PurchaseStack(100,false,4)));
    Check(p.Single().Trades==2 && p[0].TargetOwned==10,"trade units wrong");
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag(9000,0,new PurchaseStack(100,false,10))).Count==0,"target repurchased");
});
Test("currency planner reserves shared bag capacity across currencies and duplicate goods",()=>
{
    var a=BuyGood(stack:10);var b=BuyGood(CurrencyWallet.SouthGold,item:101,stack:10);var s=BuySettings(a,b);
    s.For(a.Wallet).Items[a.Key].Quantity=8;s.For(b.Wallet).Items[b.Key].Quantity=8;
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[a,b],BuyBag(slots:1)).Count==1,"one empty slot allocated twice");
    var same=BuyGood(CurrencyWallet.SouthGold,stack:10);s=BuySettings(a,same);
    s.For(a.Wallet).Items[a.Key].Quantity=7;s.For(same.Wallet).Items[same.Key].Quantity=7;
    var p=CurrencyPurchasePlan.Build(EntryIsland.South,s,[a,same],BuyBag(slots:1));
    Check(p.Sum(x=>x.Trades)==10,"duplicate reward capacity exceeded");
});
Test("currency partial stacks permit buying with no empty slots but HQ uses separate capacity",()=>
{
    var g=BuyGood();var s=BuySettings(g);
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag(9000,0,new PurchaseStack(100,false,98))).Single().Trades==1,"partial stack ignored");
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag(9000,0,new PurchaseStack(100,true,98))).Count==0,"HQ capacity reused for NQ");
});
Test("currency unique items are limited to one across qualities and queued shops",()=>
{
    var g=BuyGood(unique:true,hq:true,stack:1);var s=BuySettings(g);
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag()).Single().Trades==1,"unique quantity exceeds one");
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g],BuyBag(9000,5,new PurchaseStack(100,false,1))).Count==0,"unique other quality ignored");
    var other=BuyGood(CurrencyWallet.SouthGold,unique:true,stack:1);s=BuySettings(g,other);
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,s,[g,other],BuyBag()).Count==1,"unique bought from two wallets");
});
Test("currency receipt requires both coin decrease and reward increase",()=>
{
    var g=BuyGood();var order=new CurrencyOrder(g,2,0,-1);
    Check(!CurrencyPurchasePlan.Receipt(order,2,9000,0,BuyBag(8800)),"coins alone accepted");
    Check(!CurrencyPurchasePlan.Receipt(order,2,9000,0,BuyBag(9000,5,new PurchaseStack(100,false,2))),"items alone accepted");
    Check(!CurrencyPurchasePlan.Receipt(order,2,9000,0,BuyBag(8800,5,new PurchaseStack(100,true,2))),"wrong quality accepted");
    Check(CurrencyPurchasePlan.Receipt(order,2,9000,0,BuyBag(8800,5,new PurchaseStack(100,false,2))),"valid receipt rejected");
});
Test("currency equipped or armoury unique items are not bought again across qualities",()=>
{
    var g=BuyGood(unique:true,stack:1,hq:true);var bag=BuyBag() with {HeldCounts=new Dictionary<(uint,bool),int>{[(100,false)]=1}};
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,BuySettings(g),[g],bag).Count==0,"unique equipped item ignored");
});
Test("currency equipment deposited in armoury can verify receipt without inventing bag capacity",()=>
{
    var g=BuyGood(stack:1);var order=new CurrencyOrder(g,1,0,-1);
    var bag=BuyBag(8900,0) with {HeldCounts=new Dictionary<(uint,bool),int>{[(100,false)]=1}};
    Check(CurrencyPurchasePlan.Receipt(order,1,9000,0,bag),"armoury receipt not recognised");
    Check(CurrencyPurchasePlan.Build(EntryIsland.South,BuySettings(g),[g],bag).Count==0,"armoury free space counted as bag space");
});
Test("currency malformed goods and missing wallet balances never become orders",()=>
{
    foreach(var g in new[]{BuyGood(cost:0),BuyGood(receive:0),BuyGood(stack:0),BuyGood() with {ShopId=1},BuyGood() with {Wallet=(CurrencyWallet)9}})
        Check(CurrencyPurchasePlan.Build(EntryIsland.South,BuySettings(g),[g],BuyBag()).Count==0,"invalid product accepted");
    var good=BuyGood();Check(CurrencyPurchasePlan.Build(EntryIsland.South,BuySettings(good),[good],new(true,new Dictionary<CurrencyWallet,int>(),[],5)).Count==0,"unknown balance accepted");
});
Test("currency purchase returns to south camp, settles, opens shop and verifies receipt",()=>
{
    var r=Shopping(atCamp:false);r.Until(Phase.EvaluatingWait);
    Check(r.Host.CurrencyReturns==1 && r.Host.ShopBegins==1 && r.Host.ShopSubmits==1 && r.Engine.PurchasesCompleted==1,"purchase lifecycle wrong");
    Check(r.Host.ShopEnds==1 && r.Host.Bag.Balance(CurrencyWallet.SouthSilver)==8800,"shop not closed or wrong spending");
    Check(r.Engine.RoundsCompleted==0 && r.Host.Commands.All(c=>c!="/pdr leaveduty"),"shopping counted as treasure or left island");
});
Test("currency purchase uses north wallet and preserves north camp arrival checks",()=>
{
    var r=Shopping(EntryIsland.North,false);r.Until(Phase.EvaluatingWait);
    Check(r.Host.CurrencyReturns==1 && r.Host.LastCurrencyIsland==EntryIsland.North && r.Engine.PurchasesCompleted==1,"north shopping failed");
    Check(r.Host.Bag.Balance(CurrencyWallet.NorthSilver)==8800 && r.Host.Bag.Balance(CurrencyWallet.SouthSilver)==9000,"wrong currency spent");
});
Test("currency at camp skips return and approach is based on actual position",()=>
{
    var r=Shopping();r.Until(Phase.EvaluatingWait);Check(r.Host.CurrencyReturns==0 && r.Host.Moves.Count==0,"unneeded camp travel");
    var bad=Shopping(atCamp:false);bad.Host.CurrencyReturnArrives=false;bad.Until(Phase.EvaluatingWait);
    Check(bad.Host.CurrencyReturns==2 && bad.Host.ShopBegins==0 && bad.Engine.Active,"accepted return mistaken for landing");
});
Test("currency buy respects actual FATE and treasure priority before opening shop",()=>
{
    foreach(var treasure in new[]{false,true})
    {
        var r=Shopping();r.Host.Game=r.Host.Game with {HasTreasureStatus=treasure,ActiveFates=treasure?[]:[1977]};
        r.Until(Phase.EvaluatingWait);Check(r.Host.ShopBegins==0 && r.Host.ShopSubmits==0 && r.Engine.Active,"priority ignored");
    }
});
Test("currency predicted imminent Linker FATE prevents starting shopping",()=>
{
    var r=new Rig();var g=BuyGood();r.Host.Catalog=[g];r.Host.Bag=BuyBag();r.Host.Game=r.Host.Game with {ActiveFates=[]};
    r.Host.Linker=new(true,"known",[new(1976,Rig.Unix-1750,Rig.Unix-1740,false),new(1977,0,-1,false)],"near");
    r.Start(new(Purchases:BuySettings(g)));for(var i=0;i<25;i++)r.Step();
    Check(r.Host.ShopBegins==0 && r.Host.CurrencyReturns==0 && r.Engine.State!=Phase.CurrencyPurchase,"shopping started before checking Linker fallback");
});
Test("currency in-flight transaction settles once then yields to new FATE",()=>
{
    var r=Shopping();while(r.Host.ShopSubmits==0)r.Step();
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.EvaluatingWait);
    Check(r.Engine.PurchasesCompleted==1 && r.Host.ShopSubmits==1 && r.Host.ShopEnds==1,"in-flight transaction repeated or abandoned");
});
Test("currency purchase ambiguous receipt does not repeat submission or claim success",()=>
{
    var r=Shopping();r.Host.ShopAutoReceipt=false;r.Until(Phase.EvaluatingWait);
    Check(r.Host.ShopSubmits==1 && r.Engine.PurchasesCompleted==0 && r.Host.ShopEnds==1,"unconfirmed transaction repeated");
    for(var i=0;i<450;i++)r.Step();Check(r.Host.ShopSubmits==1 && r.Engine.Active,"unchanged wallet retriggered ambiguous trade");
});
Test("currency unavailable shop fails with cooldown and keeps main loop alive",()=>
{
    var r=Shopping();r.Host.ShopReady=false;r.Until(Phase.EvaluatingWait);
    Check(r.Engine.Active && r.Host.ShopSubmits==0 && r.Host.ShopEnds==1,"shop failure stopped loop");
    for(var i=0;i<100;i++)r.Step();Check(r.Host.ShopBegins==1,"shop reopened without cooldown");
});
Test("currency foreign dialog and host exception abort purchase without stopping loop",()=>
{
    foreach(var throws in new[]{false,true})
    {
        var r=Shopping();r.Host.ShopForeignDialog=!throws;r.Host.ShopThrows=throws;r.Until(Phase.EvaluatingWait);
        Check(r.Engine.Active && r.Host.ShopSubmits==0 && r.Host.ShopEnds==1,"bad shop did not yield");
    }
});
Test("currency stop closes only owned shop and prevents additional callbacks",()=>
{
    var r=Shopping();while(r.Host.ShopBegins==0)r.Step();r.Engine.Stop(r.Time);var confirms=r.Host.ShopConfirms;
    for(var i=0;i<20;i++)r.Step();Check(!r.Engine.Active && r.Host.ShopEnds==1 && r.Host.ShopSubmits==0 && r.Host.ShopConfirms==confirms,"stop left live callbacks");
    var before=Shopping();before.Engine.Stop(before.Time);Check(before.Host.ShopEnds==0,"closed non-owned shop");
});
Test("currency requested exit waits for owned shop cleanup before leaving",()=>
{
    var r=Shopping();while(r.Host.ShopBegins==0)r.Step();r.Engine.RequestExit();
    r.Until(Phase.PreparingExit);Check(r.Host.ShopEnds==1 && r.Host.ShopSubmits==0,"exit bypassed shop cleanup");
});
Test("currency death closes shop and leaves existing automatic revive in control",()=>
{
    var r=Shopping();while(r.Host.ShopBegins==0)r.Step();r.Host.Game=r.Host.Game with {Dead=true};r.Step();
    Check(r.Engine.State==Phase.Reviving && r.Host.ShopEnds==1,"death not delegated to revive");
    r.Host.AutoReviveArrival=true;for(var i=0;i<25;i++)r.Step();
    Check(!r.Host.Game.Dead && r.Engine.Active && r.Host.ShopSubmits==0,"revive failed or old shop resumed");
});
Test("currency external navigation and combat automation are not stopped as owned tasks",()=>
{
    var r=Shopping(atCamp:false);r.Host.NavBusy=true;var stops=r.Host.NavStops;
    r.Until(Phase.EvaluatingWait);Check(r.Host.NavStops==stops && r.Host.ShopBegins==0,"stopped external navigation");
    var combat=Shopping();combat.Host.AutoRuntimeEnabled=true;combat.Until(Phase.EvaluatingWait);
    Check(combat.Host.ShopBegins==0 && combat.Host.AutoRuntimeEnabled,"external battle ownership ignored");
});
Test("currency unexpected exit clears native session before automatic return recovery",()=>
{
    var r=Shopping();while(r.Host.ShopBegins==0)r.Step();r.Host.Game=r.Host.Game with {Territory=1278,Position=VillageCoordinates.Anchor};r.Step();
    Check(r.Engine.State==Phase.ReturningFromIsland && r.Host.ShopEnds==1 && r.Host.ShopSubmits==0,"unplanned exit retained shop");
});
Test("currency large batch is split into bounded trades and verified individually",()=>
{
    var r=new Rig();var g=BuyGood(cost:1,stack:999);var s=BuySettings(g);s.For(g.Wallet).Items[g.Key].Quantity=220;
    r.Host.Catalog=[g];r.Host.Bag=BuyBag();r.Host.Game=r.Host.Game with {ActiveFates=[],Position=CurrencyProfile.Camp(EntryIsland.South)};
    r.Start(new(Purchases:s));r.Until(Phase.CurrencyPurchase);r.Until(Phase.EvaluatingWait);
    Check(r.Host.SubmitQuantities.SequenceEqual(new[]{99,99,22}) && r.Engine.PurchasesCompleted==3,"batch splitting or revalidation failed");
    Check(r.Host.Bag.Balance(g.Wallet)==8780 && r.Host.Bag.Owned(g)==220,"wrong total trade units");
});
NativeCurrencyRegression.Run(Test,Check,()=>Shopping());
Test("DR module check lists required modules by cycle mode and entry stage", () =>
{
    var fixedEntry = DrModuleCheck.RequiredModules(new(), true);
    Check(fixedEntry.SequenceEqual(["LeaveDutyCommand", "FieldEntryCommand", "AutoCommenceDuty"]), "fixed entry modules mismatch");
    var fixedHandoff = DrModuleCheck.RequiredModules(new(), false);
    Check(fixedHandoff.SequenceEqual(["LeaveDutyCommand"]), "fixed handoff modules mismatch");
    var dualEntry = DrModuleCheck.RequiredModules(Dual(), true);
    Check(dualEntry.SequenceEqual(["LeaveDutyCommand", "FieldEntryCommand", "AutoCommenceDuty", "AutoDisplayZoneServerID"]), "dual entry modules mismatch");
    var dualHandoff = DrModuleCheck.RequiredModules(Dual(), false);
    Check(dualHandoff.SequenceEqual(["LeaveDutyCommand", "AutoDisplayZoneServerID"]), "dual handoff modules mismatch");
});
Test("DR module probe distinguishes true, false, null, and IPC exception without throwing", () =>
{
    var enabled = DrModuleCheck.Probe("LeaveDutyCommand", _ => true);
    Check(enabled.State == DrModuleState.Enabled && !enabled.IsWarning, "true should be Enabled");
    var disabled = DrModuleCheck.Probe("LeaveDutyCommand", _ => false);
    Check(disabled.State == DrModuleState.Disabled && disabled.IsWarning && disabled.ShortLabel.Contains("false"), "false should be Disabled warning");
    var missing = DrModuleCheck.Probe("LeaveDutyCommand", _ => null);
    Check(missing.State == DrModuleState.Missing && missing.IsWarning && missing.ShortLabel.Contains("null"), "null should be Missing warning");
    var errored = DrModuleCheck.Probe("LeaveDutyCommand", _ => throw new InvalidOperationException("ipc offline"));
    Check(errored.State == DrModuleState.Error && errored.IsWarning && errored.Detail.Contains("InvalidOperationException"), "exception should be Error warning");
});
Test("DR module warning formatter returns empty when all enabled and lists all non-enabled modules", () =>
{
    var allOk = DrModuleCheck.ProbeAll(Dual(), true, _ => true);
    Check(DrModuleCheck.FormatWarnings(allOk) == "", "enabled modules should not warn");
    var mixed = DrModuleCheck.ProbeAll(Dual(), true, m => m switch
    {
        "m_9847479d" or "LeaveDutyCommand" => null,
        "m_b63e4d8c" => false,
        "m_23f455a4" => throw new TimeoutException("busy"),
        _ => true
    });
    var warning = DrModuleCheck.FormatWarnings(mixed);
    Check(warning.Contains("已放行") && warning.Contains("LeaveDutyCommand=未查到(null") &&
          warning.Contains("AutoDisplayZoneServerID=未开启(false)") && warning.Contains("FieldEntryCommand=查询异常(TimeoutException"),
        "warning text missing expected module diagnostics: " + warning);
});
Test("DR command-to-module diagnostic mapping excludes removed ptp and keeps leaveduty and pdrfe", () =>
{
    Check(DrModuleCheck.ModuleForCommand("/pdr ptp 古树湿原") == null, "removed ptp should not map to any DR module");
    Check(DrModuleCheck.ModuleForCommand("/pdr leaveduty") == "LeaveDutyCommand", "leaveduty mapping wrong");
    Check(DrModuleCheck.ModuleForCommand("/pdrfe ocn") == "FieldEntryCommand", "pdrfe mapping wrong");
    Check(DrModuleCheck.ModuleForCommand("/vnav moveto 1 2 3") == null, "unrelated command should map null");
    Check(DrModuleCheck.BaseCommand("/pdr leaveduty") == "/pdr" && DrModuleCheck.BaseCommand("/pdrfe ocn") == "/pdrfe", "base command parse wrong");
});
Test("DR reads new IDs first, falls back only for null and keeps explicit false", () =>
{
    var keys = new List<string>();
    var enabledByLegacy = DrModuleCheck.Probe("FieldEntryCommand", key =>
    {
        keys.Add(key);
        return key == "FieldEntryCommand" ? true : null;
    });
    Check(keys.SequenceEqual(["m_23f455a4", "FieldEntryCommand"]) && enabledByLegacy.State == DrModuleState.Enabled,
        "legacy query did not follow a null result");
    keys.Clear();
    var removed = DrModuleCheck.Probe("OccultCrescentHelper", key =>
    {
        keys.Add(key);
        return null;
    });
    Check(keys.SequenceEqual(["OccultCrescentHelper"]) && removed.State == DrModuleState.Missing,
        "removed OccultCrescentHelper should no longer map to m_2776b38a");
    keys.Clear();
    var disabled = DrModuleCheck.Probe("LeaveDutyCommand", key =>
    {
        keys.Add(key);
        return key == "m_9847479d" ? false : true;
    });
    Check(keys.SequenceEqual(["m_9847479d"]) && disabled.State == DrModuleState.Disabled && disabled.IsWarning,
        "explicit false was overridden by a legacy query");
});
Test("DR query order uses all four active identifiers and warns when both names are unknown", () =>
{
    var keys = new List<string>();
    var results = DrModuleCheck.ProbeAll(Dual(), true, key =>
    {
        keys.Add(key);
        return null;
    });
    Check(keys.SequenceEqual([
        "m_9847479d", "LeaveDutyCommand",
        "m_23f455a4", "FieldEntryCommand", "m_6f178894", "AutoCommenceDuty",
        "m_b63e4d8c", "AutoDisplayZoneServerID"]) && results.All(r => r.State == DrModuleState.Missing && r.IsWarning),
        "module identifiers or unknown result changed");
});
Test("mismatched restore gearset disables automatic ninja for this run", () =>
{
    var r = NorthSecond(new(ReturnToCamp:false, UseNinja:true, NinjaSet:2, CombatSet:4));
    r.Host.Zones=[new(r.Host.Game.Position+Vector3.UnitX*25,14)];
    r.Hint(new(HintKind.Direction,Direction.West,DistanceBand.Close));
    r.Until(Phase.AwaitingHint);
    Check(r.Engine.Active && r.Engine.NinjaDisabledForRun && r.Host.Swaps==0, "mismatch blocked the run or changed jobs");
});
Test("revival waits for consistent job and gearset reads before attempting restoration", () =>
{
    var r=NorthNinja();
    Check(r.Host.Notices.Any(n => n.Contains("建议指定常用战斗套装")), "missing startup recommendation");
    r.Host.Game=r.Host.Game with {Dead=true,HasTreasureStatus=false};
    r.Step();
    r.Step(25);
    r.Host.Game=r.Host.Game with {Dead=false,Position=NorthRoute.Camp};
    r.Host.Job=new(1,30,false);
    for(var i=0;i<10;i++)r.Step();
    Check(r.Engine.State==Phase.Reviving && r.Host.Swaps==1, "out-of-sync read was accepted");
    r.Host.Job=new(2,30,false);
    r.Step();
    Check(r.Host.Swaps==1, "first readable sample triggered a switch");
    for(var i=0;i<3;i++)r.Step();
    Check(r.Engine.Active && r.Host.Job.Job==22 && r.Host.Swaps==2 && r.Engine.DeathsRecovered==1, "restore after revival failed");
});
Test("rejected restore requests back off and retry without stopping the run", () =>
{
    var r=NorthNinja();
    r.Host.Game=r.Host.Game with {Dead=true,HasTreasureStatus=false};
    r.Step();
    r.Host.Game=r.Host.Game with {Dead=false,Position=NorthRoute.Camp};
    r.Host.WearFails=true;
    for(var i=0;i<45;i++)r.Step();
    Check(r.Engine.Active && r.Engine.WaitingForGearRestore && r.Host.Swaps>=6 && r.Host.Swaps<=10,
        "failed swaps stopped the run or kept retrying at full speed");
    r.Host.WearFails=false;
    for(var i=0;i<17;i++)r.Step();
    Check(r.Engine.Active && r.Host.Job.Job==22 && r.Engine.DeathsRecovered==1, "recovery did not resume after a successful retry");
});
Test("island crystal registry enforces strict territory and AetheryteId pairing", () =>
{
    Check(IslandCrystals.TryFindTarget(1252, "放浪神圣域遗迹", out var s1) && s1.AetheryteId == 4928, "4928 mismatch");
    Check(IslandCrystals.TryFindTarget(1252, "水晶洞窟", out var s2) && s2.AetheryteId == 4929, "4929 mismatch");
    Check(IslandCrystals.TryFindTarget(1252, "古树湿原", out var s3) && s3.AetheryteId == 4930, "4930 mismatch");
    Check(IslandCrystals.TryFindTarget(1252, "石塔水沼", out var s4) && s4.AetheryteId == 4947, "4947 mismatch");
    Check(IslandCrystals.TryFindTarget(1346, "沉没圣堂前", out var n1) && n1.AetheryteId == 5572, "5572 mismatch");
    Check(IslandCrystals.TryFindTarget(1346, "浮游遗迹", out var n2) && n2.AetheryteId == 5573, "5573 mismatch");
    Check(IslandCrystals.TryFindTarget(1346, "腐坏的街道前", out var n3) && n3.AetheryteId == 5574, "5574 mismatch");
    // Cross-island rejections
    Check(!IslandCrystals.TryFindTarget(1252, "沉没圣堂前", out _) && !IslandCrystals.TryFindTarget(1346, "水晶洞窟", out _), "cross-island name accepted");
    Check(!IslandCrystals.TryFindByAetheryteId(1252, 5572, out _) && !IslandCrystals.TryFindByAetheryteId(1346, 4929, out _), "cross-island id accepted");
    Check(IslandCrystals.SourceId(1252,2014664)==4927 && IslandCrystals.SourceId(1346,2014664)==0, "south camp source");
    Check(IslandCrystals.SourceId(1346,2015429)==5571 && IslandCrystals.SourceId(1252,2015429)==0, "north camp source");
    // Camp crystal physical position differs from landing reference position
    Check(Vector3.Distance(IslandCrystals.SouthCamp.CrystalPosition, IslandCrystals.SouthCamp.LandingPosition) > 3f, "south camp crystal/landing must stay distinct");
});
Test("south pot travel prefers nearby interactable shard without returning to camp", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition + new Vector3(1, 0, 0), ActiveFates = [1977], Mounted = true };
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    r.Until(Phase.WaitingFate);
    Check(r.Host.IslandTravelReturns == 0 && r.Host.IslandCrystalIds.SequenceEqual([4947u]) &&
          !r.Host.Commands.Any(c => c.StartsWith("/pdr ptp ")),
        $"expected direct native travel from nearby shard: returns={r.Host.IslandTravelReturns} ids={string.Join(',', r.Host.IslandCrystalIds)}");
});
Test("south pot travel from far away returns to camp landing, approaches crystal, dismounts, then uses native travel", () =>
{
    var r = new Rig();
    r.Host.SouthTravelReturnLanding = IslandCrystals.SouthCamp.LandingPosition + new Vector3(20, 0, 0);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = new(0, 100, 0), ActiveFates = [1976] };
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    r.Until(Phase.WaitingFate);
    Check(r.Host.IslandTravelReturns == 1 && r.Host.IslandCrystalIds.SequenceEqual([4930u]) &&
          r.Host.Moves.Any(p => Vector3.Distance(p, IslandCrystals.SouthCamp.CrystalPosition) <= CrystalProximity.BaseInteractRadius) &&
          !r.Host.Commands.Any(c => c.StartsWith("/pdr ptp ")),
        $"south far pot travel failed: returns={r.Host.IslandTravelReturns} ids={string.Join(',', r.Host.IslandCrystalIds)}");
});
Test("south reroll approaches camp crystal when camp landing is far from physical crystal then teleports to cave", () =>
{
    var r = new Rig();
    r.Host.CampArrival = false;
    r.Start(SelfTreasure(EntryIsland.South) with { SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    r.Until(Phase.Fighting);
    r.Host.Game = r.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    r.Until(Phase.AwaitingHint);
    r.Hint(new(HintKind.Found));
    SelfOpen(r, true);
    r.Host.PotObject = null;
    r.Host.IslandCrystalIds.Clear();
    // Simulate landing 20m away from the South camp physical crystal (still inside camp area).
    r.Host.Game = r.Host.Game with { Position = IslandCrystals.SouthCamp.CrystalPosition + new Vector3(20, 0, 0) };
    r.Hint(new(HintKind.SecondChance));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.IslandCrystalIds.SequenceEqual([4929u]) &&
          r.Host.Moves.Any(p => Vector3.Distance(p, IslandCrystals.SouthCamp.CrystalPosition) <= CrystalProximity.BaseInteractRadius) &&
          !r.Host.Commands.Any(c => c.StartsWith("/pdr ptp ")),
        "south reroll did not walk to camp crystal before cave teleport");
});
Test("south reroll walks back to cave crystal when drifted during cave probe then teleports to region", () =>
{
    var r = RelocationRig(second: true);
    r.Host.IslandCrystalIds.Clear();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    // Still inside cave probe landing tolerance (32m), but outside 3m crystal interaction radius.
    var drifted = cave.CrystalPosition + new Vector3(18, 0, 0);
    r.Host.Game = r.Host.Game with { Position = drifted };
    r.Hint(new(HintKind.Direction, Direction.NorthWest, DistanceBand.VeryFar));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.IslandCrystalIds.SequenceEqual([4928u]) &&
          r.Host.Moves.Any(p => Vector3.Distance(p, cave.CrystalPosition) <= CrystalProximity.BaseInteractRadius) &&
          !r.Host.Commands.Any(c => c.StartsWith("/pdr ptp ")),
        $"drifted cave probe did not walk back and teleport to sanctum: ids={string.Join(',', r.Host.IslandCrystalIds)}");
});
Test("south legacy fixed route with buff 1531 uses RequestCamp not RequestCurrencyReturn and preserves route progress", () =>
{
    var r = Rig.ReadyForHint(new(TreasureRoundSeconds: 600));
    var curRetBefore = r.Host.IslandTravelReturns;
    r.Host.IslandCrystalIds.Clear();
    r.Hint(new(HintKind.Found));
    r.Until(Phase.AfterOpening);
    // Place far from any crystal while holding Buff 1531 right before the reroll teleport to 水晶洞窟.
    r.Host.Game = r.Host.Game with { Position = new(0, 100, 0) };
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Camps == 1 && r.Host.IslandTravelReturns == curRetBefore &&
          r.Host.IslandCrystalIds.SequenceEqual([4929u]) &&
          !r.Host.Commands.Any(c => c.StartsWith("/pdr ptp ")),
        $"legacy route buff1531 return/teleport wrong: camps={r.Host.Camps} curRetDelta={r.Host.IslandTravelReturns - curRetBefore} ids={string.Join(',', r.Host.IslandCrystalIds)}");
    // Now trigger multi-segment route 续罐-西南 (Steps[0]=石塔水沼 -> ManualDanger).
    r.Host.IslandCrystalIds.Clear();
    r.Hint(new(HintKind.Direction, Direction.SouthWest));
    r.Until(Phase.ManualDanger);
    Check(r.Engine.RouteName == "续罐-西南" && r.Engine.RouteProgress == 1 &&
          r.Host.IslandCrystalIds.Contains(4947u),
        $"legacy multi-segment route wrong: route={r.Engine.RouteName}:{r.Engine.RouteProgress} ids={string.Join(',', r.Host.IslandCrystalIds)}");
    // Whole-round timeout must NOT reset across camp return & crystal teleport.
    r.Step(605);
    Check(r.Engine.State == Phase.AbandoningTreasure && r.Engine.TreasureRoundsAbandoned == 1,
        "legacy route crystal teleport reset whole-round timeout");
});
Test("south legacy fixed route prefers nearby crystal directly without returning to camp", () =>
{
    var r = Rig.ReadyForHint(new(TreasureRoundSeconds: 600));
    var curRetBefore = r.Host.IslandTravelReturns;
    r.Host.IslandCrystalIds.Clear();
    var tower = IslandCrystals.All.First(c => c.AetheryteId == 4947);
    r.Hint(new(HintKind.Found));
    r.Until(Phase.AfterOpening);
    r.Host.Game = r.Host.Game with { Position = tower.CrystalPosition + new Vector3(1, 0, 0) };
    r.Until(Phase.AwaitingHint);
    Check(r.Host.Camps == 0 && r.Host.IslandTravelReturns == curRetBefore &&
          r.Host.IslandCrystalIds.SequenceEqual([4929u]),
        $"nearby shard was not used directly on legacy route: camps={r.Host.Camps} ids={string.Join(',', r.Host.IslandCrystalIds)}");
});
Test("north reroll second crystal attempt still uses native travel and never falls back to /pdr ptp", () =>
{
    var r = NorthSecond();
    var callsBefore = r.Host.CampCrystalCalls;
    r.Host.AutoPotTeleportArrival = false;
    r.Host.IslandCrystalDiagnostic = "魔路菜单超时";
    r.Hint(new(HintKind.Direction, Direction.North, DistanceBand.VeryFar));
    r.Until(Phase.AwaitingHint);
    Check(r.Host.CampCrystalCalls - callsBefore == 2 && !r.Host.Commands.Any(c => c.StartsWith("/pdr ptp ")),
        $"second attempt did not use native travel: delta={r.Host.CampCrystalCalls - callsBefore} cmds={string.Join(',', r.Host.Commands)}");
    Check(r.Host.Notices.Any(n => n.Contains("魔路菜单超时")), "native diagnostic note was not recorded");
});
Test("external TravelBusy blocks crystal dispatch and user stop never cancels external Lifestream travel", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    r.Host.TravelBusyValue = true;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 0 && r.Host.Moves.Count == 0, "dispatched crystal or nav while external TravelBusy");
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Engine.State == Phase.Idle, "user stop aborted external Lifestream travel");
});
Test("island crystal travel never calls global abort on user stop and blocks navigation until TravelBusy clears", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    r.Host.AutoPotTeleportArrival = false;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && r.Host.IslandCrystalCalls == 0; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 1, "island crystal travel did not start");
    r.Host.TravelBusyValue = true;
    r.Host.Game = r.Host.Game with { Position = IslandCrystals.All.First(c => c.AetheryteId == 4947).LandingPosition };
    r.Step(3);
    Check(r.Engine.State == Phase.Teleporting && r.Host.Moves.Count == 0, "started next navigation while TravelBusy");
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0 && r.Engine.State == Phase.Idle,
        "island crystal stop must not invoke global Lifestream.Abort or cancel cast");
});
Test("Lifestream required only for city travel", () =>
{
    Check(LifestreamCheck.Validate(default, false, out var summary, out _) && summary.Contains("原生"), "island startup");
    Check(!LifestreamCheck.Validate(default, true, out _, out var e1) && e1.Contains("Lifestream"), "missing plugin");
    Check(!LifestreamCheck.Validate(new(true,false,true,true), true, out _, out var e2) && e2.Contains("IsBusy"), "busy IPC");
    Check(!LifestreamCheck.Validate(new(true,true,false,true), true, out _, out var e3) && e3.Contains("Teleport"), "city IPC");
    Check(!LifestreamCheck.Validate(new(true,true,true,false), true, out _, out var e4) && e4.Contains("AethernetTeleportById"), "village IPC");
    Check(LifestreamCheck.Validate(new(true,true,true,true), true, out _, out _), "complete world travel");
    var dr = DrModuleCheck.ProbeAll(Dual(), true, m => m == "OccultCrescentHelper" ? null : true);
    Check(DrModuleCheck.FormatWarnings(dr) == "", "absent OccultCrescentHelper should not trigger DR warning");
});
Test("review south owned request that stays busy must settle after leg timeout without global abort", () =>
{
    var r = RelocationRig(second: true);
    r.Host.AutoPotTeleportArrival = false;
    r.Host.IslandCrystalIds.Clear();
    r.Hint(new(HintKind.Direction, Direction.NorthWest, DistanceBand.VeryFar));
    for (var i = 0; i < 12 && r.Host.IslandCrystalIds.Count == 0; i++) r.Step();
    Check(r.Host.IslandCrystalIds.SequenceEqual([4928u]), "setup did not accept a region crystal request");
    var filteredCount = r.Engine.CandidateCount;
    Check(filteredCount > 0 && filteredCount < 20, $"expected filtered candidates, got {filteredCount}");
    var movesBefore = r.Host.Moves.Count;
    r.Host.TravelBusyValue = true;
    for (var i = 0; i < 55; i++) r.Step();
    Check(r.Host.Notices.Any(n => n.Contains("南岛续罐收尾")), "South crystal leg stayed busy beyond timeout without entering settlement");
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0, $"South crystal timeout must not call global Abort: aborts={r.Host.TravelAborts}");
    Check(r.Host.IslandCrystalIds.Count == 1, "issued a new crystal teleport while still busy");
    Check(r.Host.Moves.Count == movesBefore, "started navigation while Lifestream still busy");
    // Stay busy longer: must stay in settlement with zero Abort.
    r.Step(30);
    Check(r.Host.TravelAborts == 0, "global Abort fired during settlement");
    // Once idle and stable, resume candidate navigation with filtered candidates preserved.
    r.Host.TravelBusyValue = false;
    for (var i = 0; i < 10 && r.Host.Moves.Count == movesBefore; i++) r.Step();
    Check(r.Engine.CandidateCount == filteredCount, "filtered candidates were lost after settlement");
    Check(r.Host.Moves.Count > movesBefore, "did not resume candidate navigation after Lifestream became idle");
    // Whole-round 600s timeout must remain active and not reset.
    r.Step(520);
    Check(r.Engine.State == Phase.AbandoningTreasure && r.Engine.TreasureRoundsAbandoned == 1,
        $"whole-round timeout did not trigger: state={r.Engine.State}, abandoned={r.Engine.TreasureRoundsAbandoned}");
});
Test("south reroll return and cave legs time out while TravelBusy stays true and settle without abort", () =>
{
    // Return leg staying busy past 40s
    var rRet = new Rig();
    rRet.Host.CampArrival = false;
    rRet.Start(SelfTreasure(EntryIsland.South) with { SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    rRet.Until(Phase.Fighting);
    rRet.Host.Game = rRet.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    rRet.Until(Phase.AwaitingHint);
    rRet.Hint(new(HintKind.Found));
    SelfOpen(rRet, true);
    rRet.Host.PotObject = null;
    rRet.Host.Game = rRet.Host.Game with { Position = new(0, 100, 0) };
    rRet.Hint(new(HintKind.SecondChance));
    rRet.Until(Phase.SearchingCandidates);
    var campsBefore = rRet.Host.Camps;
    var movesBeforeRet = rRet.Host.Moves.Count;
    rRet.Host.TravelBusyValue = true;
    for (var i = 0; i < 55; i++) rRet.Step();
    Check(rRet.Host.Camps == campsBefore, "Return leg issued camp request while TravelBusy");
    Check(rRet.Host.Moves.Count == movesBeforeRet, "Return settling started navigation while TravelBusy");
    Check(rRet.Host.TravelAborts == 0, "Return leg called global Abort");
    Check(rRet.Host.Notices.Any(n => n.Contains("南岛续罐收尾")), "Return leg did not enter settlement on timeout");
    rRet.Host.TravelBusyValue = false;
    rRet.Until(Phase.Probe, 20);
    // Cave leg staying busy past 40s after request accepted
    var rCave = new Rig();
    rCave.Host.CampArrival = true;
    rCave.Start(SelfTreasure(EntryIsland.South) with { SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    rCave.Until(Phase.Fighting);
    rCave.Host.Game = rCave.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    rCave.Until(Phase.AwaitingHint);
    rCave.Hint(new(HintKind.Found));
    SelfOpen(rCave, true);
    rCave.Host.PotObject = null;
    rCave.Host.AutoPotTeleportArrival = false;
    rCave.Host.IslandCrystalIds.Clear();
    rCave.Host.Game = rCave.Host.Game with { Position = IslandCrystals.SouthCamp.CrystalPosition };
    rCave.Hint(new(HintKind.SecondChance));
    for (var i = 0; i < 20 && rCave.Host.IslandCrystalIds.Count == 0; i++) rCave.Step();
    Check(rCave.Host.IslandCrystalIds.SequenceEqual([4929u]), "Cave setup did not accept crystal request");
    var caveMovesBefore = rCave.Host.Moves.Count;
    rCave.Host.TravelBusyValue = true;
    for (var i = 0; i < 55; i++) rCave.Step();
    Check(rCave.Host.TravelAborts == 0 && rCave.Host.CastCancels == 0, $"Cave leg must not call global Abort: aborts={rCave.Host.TravelAborts}");
    Check(rCave.Host.Notices.Any(n => n.Contains("南岛续罐收尾")), "Cave leg did not enter settlement on timeout");
    Check(rCave.Host.IslandCrystalIds.Count == 1, "Cave leg issued duplicate teleport while busy");
    Check(rCave.Host.Moves.Count == caveMovesBefore, "Cave leg started nav while busy");
    rCave.Host.TravelBusyValue = false;
    rCave.Until(Phase.Probe, 20);
});
Test("review a new player travel after owned request ends idle must survive user stop", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    r.Host.AutoPotTeleportArrival = false;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && r.Host.IslandCrystalCalls == 0; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 1, "setup did not accept our crystal request");
    r.Host.TravelBusyValue = true;
    r.Step(1);
    r.Host.TravelBusyValue = false;
    r.Step(1); // Our request has ended without a landing.
    r.Host.TravelBusyValue = true; // The player starts a different request.
    r.Step(1);
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0,
        $"Stopping the assistant aborted a later player's request: aborts={r.Host.TravelAborts}, castCancels={r.Host.CastCancels}");
});
Test("island crystal sequence change clears ownership and avoids global abort on stop", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    r.Host.AutoPotTeleportArrival = false;
    r.Host.HasAethernetSequence = true;
    r.Host.AethernetSequence = 5;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && r.Host.IslandCrystalCalls == 0; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 1 && r.Host.AethernetSequence == 6, "setup did not bump sequence");
    r.Host.TravelBusyValue = true;
    r.Step(1);
    // Another request replaces ours (seq advances 6 -> 7) while still busy.
    r.Host.AethernetSequence = 7;
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0,
        $"Stop aborted a replaced sequence request: aborts={r.Host.TravelAborts}");
});
Test("island crystal same sequence with external takeover failed status or casting never aborts", () =>
{
    // Subcase A: Busy -> Idle -> Busy with unchanged sequence (non-aethernet player move/teleport)
    var rA = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    rA.Host.Game = rA.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    rA.Host.AutoPotTeleportArrival = false;
    rA.Host.HasAethernetSequence = true;
    rA.Host.AethernetSequence = 10;
    rA.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && rA.Host.IslandCrystalCalls == 0; i++) rA.Step();
    rA.Host.TravelBusyValue = true;
    rA.Step(1);
    rA.Host.TravelBusyValue = false;
    rA.Step(1);
    rA.Host.TravelBusyValue = true; // Same sequence=11, external non-aethernet Lifestream task
    rA.Step(1);
    rA.Engine.Stop(rA.Time);
    Check(rA.Host.TravelAborts == 0 && rA.Host.CastCancels == 0, "Subcase A aborted external task with same sequence");

    // Subcase B: Lifestream reports Failed (status=3) for our sequence while still busy
    var rB = new Rig();
    rB.Host.Game = rB.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    rB.Host.AutoPotTeleportArrival = false;
    rB.Host.HasAethernetSequence = true;
    rB.Host.AethernetSequence = 20;
    rB.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && rB.Host.IslandCrystalCalls == 0; i++) rB.Step();
    rB.Host.TravelBusyValue = true;
    rB.Host.AethernetStatus = 3; // Failed
    rB.Step(1);
    rB.Engine.Stop(rB.Time);
    Check(rB.Host.TravelAborts == 0 && rB.Host.CastCancels == 0, "Subcase B aborted despite Failed status");

    // Subcase C: Character is casting while TravelBusy with same sequence
    var rC = new Rig();
    rC.Host.Game = rC.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    rC.Host.AutoPotTeleportArrival = false;
    rC.Host.HasAethernetSequence = true;
    rC.Host.AethernetSequence = 30;
    rC.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && rC.Host.IslandCrystalCalls == 0; i++) rC.Step();
    rC.Host.TravelBusyValue = true;
    rC.Step(1);
    rC.Host.Game = rC.Host.Game with { Casting = true };
    rC.Step(1);
    rC.Engine.Stop(rC.Time);
    Check(rC.Host.TravelAborts == 0 && rC.Host.CastCancels == 0, "Subcase C aborted or cancelled cast while player casting");
});
Test("island crystal IPC error or Unknown state blocks movement, skips abort, and resumes when Idle", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    var targetLanding = IslandCrystals.All.First(c => c.AetheryteId == 4947).LandingPosition;
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    r.Host.AutoPotTeleportArrival = false;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && r.Host.IslandCrystalCalls == 0; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 1, "setup did not accept crystal request");
    // IPC starts throwing while player is already at target landing: must NOT start next movement or abort.
    r.Host.ThrowTravelRead = true;
    r.Host.Game = r.Host.Game with { Position = targetLanding };
    r.Step(5);
    Check(r.Host.Moves.Count == 0 && r.Engine.State == Phase.Teleporting,
        $"Unknown travel state allowed movement: moves={r.Host.Moves.Count}, state={r.Engine.State}");
    // When IPC recovers to Idle at target landing, normal progression resumes.
    r.Host.ThrowTravelRead = false;
    r.Host.TravelStateOverride = TravelState.Idle;
    r.Step(2);
    Check(r.Engine.State == Phase.WaitingFate, $"did not advance after Idle restored: state={r.Engine.State}");

    // Stop during Unknown IPC exception must never call global Abort or cancel cast.
    var rStop = new Rig();
    rStop.Host.Game = rStop.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    rStop.Host.AutoPotTeleportArrival = false;
    rStop.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && rStop.Host.IslandCrystalCalls == 0; i++) rStop.Step();
    rStop.Host.TravelBusyValue = true;
    rStop.Step(1);
    rStop.Host.ThrowTravelRead = true;
    rStop.Engine.Stop(rStop.Time);
    Check(rStop.Host.TravelAborts == 0 && rStop.Host.CastCancels == 0,
        $"Stop during Unknown IPC error called Abort: aborts={rStop.Host.TravelAborts}");

    // South settling while Unknown keeps waiting cleanly and still honors 600s round timeout.
    var rSettle = RelocationRig(second: true);
    rSettle.Host.AutoPotTeleportArrival = false;
    rSettle.Host.IslandCrystalIds.Clear();
    rSettle.Hint(new(HintKind.Direction, Direction.NorthWest, DistanceBand.VeryFar));
    for (var i = 0; i < 12 && rSettle.Host.IslandCrystalIds.Count == 0; i++) rSettle.Step();
    var movesBefore = rSettle.Host.Moves.Count;
    rSettle.Host.TravelStateOverride = TravelState.Unknown;
    rSettle.Step(60);
    Check(rSettle.Host.TravelAborts == 0, "South settling aborted while travel state Unknown");
    Check(rSettle.Host.Moves.Count == movesBefore, "South settling moved while travel state Unknown");
    rSettle.Step(550);
    Check(rSettle.Engine.State == Phase.AbandoningTreasure && rSettle.Engine.TreasureRoundsAbandoned == 1,
        $"whole-round 600s timeout blocked by Unknown travel state: state={rSettle.Engine.State}");
});
Test("post-dispatch initial Idle frame followed by Busy still avoids global abort on stop", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.First(c => c.AetheryteId == 4929);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    r.Host.AutoPotTeleportArrival = false;
    r.Host.HasAethernetSequence = true;
    r.Host.AethernetSequence = 40;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    for (var i = 0; i < 20 && r.Host.IslandCrystalCalls == 0; i++) r.Step();
    r.Host.TravelBusyValue = false;
    r.Step(0.5);
    r.Host.TravelBusyValue = true;
    r.Step(0.5);
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0 && r.Engine.State == Phase.Idle,
        $"Island crystal stop must never call global Abort: aborts={r.Host.TravelAborts}, castCancels={r.Host.CastCancels}");
});
Rig ReviewRegionRequest()
{
    var r = RelocationRig(second: true);
    r.Host.HasAethernetSequence = true;
    r.Host.AethernetSequence = 50;
    r.Host.AutoPotTeleportArrival = false;
    r.Host.IslandCrystalIds.Clear();
    r.Hint(new(HintKind.Direction, Direction.NorthWest, DistanceBand.VeryFar));
    for (var i = 0; i < 12 && r.Host.IslandCrystalIds.Count == 0; i++) r.Step();
    Check(r.Host.IslandCrystalIds.SequenceEqual([4928u]) && r.Host.AethernetSequence == 51, "setup failed");
    r.Host.TravelBusyValue = true;
    r.Step();
    return r;
}
Test("audit sequence IPC disappears on stop", () =>
{
    var r = ReviewRegionRequest();
    r.Host.HasAethernetSequence = false;
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0, $"global aborts without sequence={r.Host.TravelAborts}");
});
Test("audit unsampled Idle with manual non-aethernet takeover", () =>
{
    var r = ReviewRegionRequest();
    r.Host.TravelBusyValue = false;
    r.Host.TravelBusyValue = true;
    r.Step();
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0, $"global aborts with unchanged seq={r.Host.TravelAborts}, status={r.Host.AethernetStatus}");
});
Test("audit unknown gap then another busy, no idle sampled", () =>
{
    var r = ReviewRegionRequest();
    r.Host.ThrowTravelRead = true;
    r.Step();
    r.Host.ThrowTravelRead = false;
    r.Step();
    r.Engine.Stop(r.Time);
    Check(r.Host.TravelAborts == 0 && r.Host.CastCancels == 0, $"global aborts after unreadable interval={r.Host.TravelAborts}");
});
Test("audit region reached while still busy beyond deadline", () =>
{
    var r = ReviewRegionRequest();
    var filtered = r.Engine.CandidateCount;
    var movesBefore = r.Host.Moves.Count;
    r.Host.Game = r.Host.Game with { Position = IslandCrystals.All.Single(c => c.AetheryteId == 4928).LandingPosition };
    for (int i = 0; i < 55; i++) r.Step();
    Check(r.Host.Notices.Any(n => n.Contains("南岛续罐收尾")), $"phase={r.Engine.State} detail={r.Engine.TreasureDetail} no settlement");
    Check(r.Host.TravelAborts == 0 && r.Host.Moves.Count == movesBefore, "aborted or moved while still busy");
    r.Host.TravelBusyValue = false;
    for (int i = 0; i < 10 && r.Host.Moves.Count == movesBefore; i++) r.Step();
    Check(r.Engine.CandidateCount == filtered && r.Host.Moves.Count > movesBefore, "did not resume with filtered candidates after Idle");
});
Test("audit missing Lifestream permits island startup without DR fallback", () =>
{
    var accepted = LifestreamCheck.Validate(default, false, out _, out _);
    Check(accepted, "missing Lifestream must permit island startup");
    var r = new Rig();
    r.Host.TravelStateOverride = LifestreamCheck.WithoutBusyIpc(false).State;
    var cave = IslandCrystals.All.Single(c => c.AetheryteId == 4929);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = cave.CrystalPosition, ActiveFates = [1977] };
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, TreasureRoundSeconds: 600));
    r.Until(Phase.WaitingFate);
    Check(r.Host.IslandCrystalIds.SequenceEqual([4947u]), "missing Lifestream blocked native travel");
    Check(!r.Host.Commands.Any(cmd => cmd.StartsWith("/pdr ptp ")), "legacy /pdr ptp must never be dispatched");
    Check(r.Host.TravelAborts == 0, "native travel must never trigger global Abort");
});
Test("arrived while still Busy or Unknown triggers timeout across south return/cave, north crystal, and pot travel", () =>
{
    // South Return arrived at camp while Busy
    var rRet = new Rig();
    rRet.Host.CampArrival = false;
    rRet.Start(SelfTreasure(EntryIsland.South) with { SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    rRet.Until(Phase.Fighting);
    rRet.Host.Game = rRet.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    rRet.Until(Phase.AwaitingHint);
    rRet.Hint(new(HintKind.Found));
    SelfOpen(rRet, true);
    rRet.Host.PotObject = null;
    rRet.Host.Game = rRet.Host.Game with { Position = IslandCrystals.SouthCamp.LandingPosition };
    rRet.Host.TravelBusyValue = true;
    rRet.Hint(new(HintKind.SecondChance));
    for (int i = 0; i < 55; i++) rRet.Step();
    Check(rRet.Host.Notices.Any(n => n.Contains("南岛续罐收尾")) && rRet.Host.TravelAborts == 0, "South Return arrived-while-busy did not settle");
    rRet.Host.TravelBusyValue = false;
    rRet.Until(Phase.Probe, 20);

    // South Cave arrived at cave while Unknown
    var rCave = new Rig();
    rCave.Host.CampArrival = true;
    rCave.Start(SelfTreasure(EntryIsland.South) with { SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    rCave.Until(Phase.Fighting);
    rCave.Host.Game = rCave.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    rCave.Until(Phase.AwaitingHint);
    rCave.Hint(new(HintKind.Found));
    SelfOpen(rCave, true);
    rCave.Host.PotObject = null;
    rCave.Host.AutoPotTeleportArrival = false;
    rCave.Host.IslandCrystalIds.Clear();
    rCave.Host.Game = rCave.Host.Game with { Position = IslandCrystals.SouthCamp.CrystalPosition };
    rCave.Hint(new(HintKind.SecondChance));
    for (int i = 0; i < 20 && rCave.Host.IslandCrystalIds.Count == 0; i++) rCave.Step();
    rCave.Host.Game = rCave.Host.Game with { Position = IslandCrystals.All.Single(c => c.AetheryteId == 4929).LandingPosition };
    rCave.Host.TravelStateOverride = TravelState.Unknown;
    for (int i = 0; i < 55; i++) rCave.Step();
    Check(rCave.Host.Notices.Any(n => n.Contains("南岛续罐收尾")) && rCave.Host.TravelAborts == 0, "South Cave arrived-while-unknown did not settle");
    rCave.Host.TravelStateOverride = TravelState.Idle;
    rCave.Until(Phase.Probe, 20);

    // North reroll Crystal arrived at target while Busy
    var rNorth = NorthSecond();
    rNorth.Host.AutoPotTeleportArrival = false;
    rNorth.Hint(new(HintKind.Direction, Direction.North, DistanceBand.VeryFar));
    for (int i = 0; i < 20 && rNorth.Host.CampCrystalCalls == 0; i++) rNorth.Step();
    rNorth.Host.Game = rNorth.Host.Game with { Position = IslandCrystals.All.Single(c => c.AetheryteId == 5572).LandingPosition };
    rNorth.Host.TravelBusyValue = true;
    for (int i = 0; i < 50; i++) rNorth.Step();
    Check(rNorth.Engine.State == Phase.Probe && rNorth.Host.TravelAborts == 0, $"North crystal arrived-while-busy stuck: {rNorth.Engine.State}");
    var usesWhileBusy = rNorth.Host.ItemUses;
    rNorth.Step(10);
    Check(rNorth.Host.ItemUses == usesWhileBusy, "North probe used item while Lifestream still busy");

    // Pot travel arrived at target while Busy -> 50s timeout -> Recovering without Abort
    var rPot = NorthCampTrip(NorthRoute.Camp);
    rPot.Host.AutoPotTeleportArrival = false;
    for (int i = 0; i < 20 && rPot.Host.CampCrystalCalls == 0; i++) rPot.Step();
    rPot.Host.Game = rPot.Host.Game with { Position = IslandCrystals.All.Single(c => c.AetheryteId == 5572).LandingPosition };
    rPot.Host.TravelBusyValue = true;
    for (int i = 0; i < 65; i++) rPot.Step();
    Check(rPot.Engine.State == Phase.Recovering && rPot.Host.TravelAborts == 0, $"Pot travel arrived-while-busy stuck: {rPot.Engine.State}");
});
Test("death and 600s round timeout during island crystal Busy never abort player Lifestream or cancel cast", () =>
{
    var rDeath = new Rig();
    rDeath.Host.HasAethernetSequence = true;
    rDeath.Host.AethernetSequence = 60;
    rDeath.Start(SelfTreasure(EntryIsland.South) with { AutoRevive = true, SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    rDeath.Until(Phase.Fighting);
    rDeath.Host.Game = rDeath.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    rDeath.Until(Phase.AwaitingHint);
    rDeath.Hint(new(HintKind.Found));
    SelfOpen(rDeath, true);
    rDeath.Host.PotObject = null;
    rDeath.Host.AutoPotTeleportArrival = false;
    rDeath.Host.IslandCrystalIds.Clear();
    rDeath.Host.Game = rDeath.Host.Game with { Position = IslandCrystals.SouthCamp.CrystalPosition };
    rDeath.Hint(new(HintKind.SecondChance));
    for (var i = 0; i < 20 && rDeath.Host.IslandCrystalIds.Count == 0; i++) rDeath.Step();
    rDeath.Host.TravelBusyValue = true;
    rDeath.Host.Game = rDeath.Host.Game with { Dead = true, Casting = true };
    rDeath.Step();
    Check(rDeath.Engine.State == Phase.Reviving && rDeath.Host.TravelAborts == 0 && rDeath.Host.CastCancels == 0,
        $"Death(Reviving) aborted Lifestream or cancelled cast: state={rDeath.Engine.State}, aborts={rDeath.Host.TravelAborts}");

    var rDeathFault = ReviewRegionRequest();
    rDeathFault.Host.Game = rDeathFault.Host.Game with { Dead = true, Casting = true };
    rDeathFault.Step();
    Check(rDeathFault.Engine.State == Phase.Faulted && rDeathFault.Host.TravelAborts == 0 && rDeathFault.Host.CastCancels == 0,
        $"Death(Faulted) aborted Lifestream or cancelled cast: state={rDeathFault.Engine.State}, aborts={rDeathFault.Host.TravelAborts}");

    var rTimeout = ReviewRegionRequest();
    rTimeout.Host.Game = rTimeout.Host.Game with { Casting = true };
    rTimeout.Step(605);
    Check(rTimeout.Engine.State == Phase.AbandoningTreasure && rTimeout.Engine.TreasureRoundsAbandoned == 1 &&
          rTimeout.Host.TravelAborts == 0 && rTimeout.Host.CastCancels == 0,
        $"600s round timeout aborted Lifestream or cancelled cast: state={rTimeout.Engine.State}, aborts={rTimeout.Host.TravelAborts}");
    Check(!rTimeout.Host.Commands.Contains("/pdr leaveduty"), "Left duty while TravelBusy and Casting");
});
Test("audit round timeout must not leave with IsBusy IPC unavailable", () =>
{
    var r = ReviewRegionRequest();
    r.Host.TravelBusyValue = false; // Plugin.TravelBusy returns false when IsBusy throws.
    r.Host.ThrowTravelRead = true;
    r.Step(605);
    Check(r.Engine.State == Phase.AbandoningTreasure, "setup: round timeout missing");
    for(int i=0; i<8; i++) r.Step();
    Check(!r.Host.Commands.Contains("/pdr leaveduty"), $"left duty during Unknown, phase={r.Engine.State}");
    r.Host.ThrowTravelRead = false;
    for(int i=0; i<8; i++) r.Step();
    Check(r.Host.Commands.Contains("/pdr leaveduty"), "no exit after stable Idle");
});
Test("audit travel restart during PreparingExit after north crystal timeout", () =>
{
    var r = NorthCampTrip(NorthRoute.Camp);
    r.Host.AutoPotTeleportArrival = false;
    r.Until(Phase.Recovering);
    r.Until(Phase.PreparingExit);
    r.Host.TravelBusyValue = true;
    for(int i=0; i<8; i++)r.Step();
    Check(!r.Host.Commands.Contains("/pdr leaveduty"), $"left duty while Busy, phase={r.Engine.State}");
    r.Host.TravelBusyValue = false;
    for (int i = 0; i < 8; i++) r.Step();
    Check(r.Host.Commands.Contains("/pdr leaveduty"), "exit did not resume after travel");
});
Test("audit external travel after west landing before wind navigation", () =>
{
    var r = NorthSecond();
    r.Hint(new(HintKind.Direction, Direction.West, DistanceBand.VeryFar));
    for(int i=0; i<25 && !r.Engine.TreasureDetail.Contains("已抵达浮游遗迹"); i++)r.Step();
    Check(r.Engine.TreasureDetail.Contains("已抵达浮游遗迹"), $"setup failed {r.Engine.TreasureDetail}");
    var moves = r.Host.Moves.Count;
    r.Host.TravelBusyValue = true;
    for(int i=0;i<10;i++)r.Step();
    Check(r.Host.Moves.Count==moves, $"dispatched {r.Host.Moves.Count-moves} moves while Busy");
    r.Host.TravelBusyValue = false;
    for (int i = 0; i < 8 && r.Host.Moves.Count == moves; i++) r.Step();
    Check(r.Host.Moves.Count > moves, "wind approach failed to resume");
});
Test("audit external travel during coffer approach", () =>
{
    var r = ReadySelf();
    r.Hint(new(HintKind.Found));
    r.Host.PotObject = new(102, r.Host.Game.Position + Vector3.UnitX * 6, 2014742u, true, false, true);
    Check(r.Engine.State == Phase.Opening, "setup: no opening");
    var moves = r.Host.Moves.Count;
    r.Host.TravelBusyValue = true;
    for(int i=0;i<10;i++)r.Step();
    Check(r.Host.Moves.Count==moves, $"dispatched {r.Host.Moves.Count-moves} coffer moves while Busy");
    r.Host.TravelBusyValue = false;
    for (int i = 0; i < 8 && r.Host.Moves.Count == moves; i++) r.Step();
    Check(r.Host.Moves.Count > moves, "coffer approach failed to resume");
});
Test("audit south settling must wait two stable seconds after zoning", () =>
{
    var r = ReviewRegionRequest();
    for(int i=0;i<55;i++)r.Step();
    Check(r.Host.Notices.Any(n=>n.Contains("南岛续罐收尾")), "setup failed");
    r.Host.TravelBusyValue=false;
    r.Step();
    r.Host.Game=r.Host.Game with {Zoning=true, Ready=false};
    r.Step(4);
    r.Host.Game=r.Host.Game with {Zoning=false, Ready=true};
    r.Step(0.1);
    Check(r.Engine.Detail.Contains("收尾"), $"left settling on first ready tick: {r.Engine.Detail}");
    r.Step(2.2);
    Check(!r.Engine.Detail.Contains("收尾"), "did not resume after two stable seconds");
});
NativeCrystalTests.Run(Test, Check);
Test("live incident 5.89m north camp position does not stop nav early and advances inside 3m", () =>
{
    var incident = new Vector3(884.0673f, 258.5f, 884.1343f);
    var r = new Rig();
    r.Host.Game = r.Host.Game with { Territory = 1346, Position = incident, ActiveFates = [2072] };
    r.Host.AutoArrive = false;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 15 && r.Host.Moves.Count == 0; i++) r.Step();
    Check(r.Host.Moves.Count == 1, "did not start navigation toward north camp crystal");
    var probeAtIncident = r.Host.ProbeIslandCrystal(1346, incident);
    Check(probeAtIncident.Found && !probeAtIncident.CanInteract && probeAtIncident.Distance3D > 5.8f,
        $"incident position must be discovered but rejected for interaction: {probeAtIncident.Detail}");
    var stopsBefore = r.Host.NavStops;
    r.Step(3);
    Check(r.Host.NavStops == stopsBefore && r.Host.IslandCrystalCalls == 0, "stopped nav or interacted prematurely at 5.89m");
    var target = r.Host.Moves[^1];
    Check(Vector3.Distance(target, IslandCrystals.NorthCamp.CrystalPosition) <= 2.6f, $"approach target too far: {target}");
    r.Host.NavBusy = false;
    r.Host.Game = r.Host.Game with { Position = target };
    r.Until(Phase.WaitingFate, 30);
    Check(r.Host.IslandCrystalIds.SequenceEqual([5572u]), "did not teleport to 5572 after reaching allowed range");
});
Test("crystal discovered at 5.5m without entering 3m keeps approaching and stops only inside 3m", () =>
{
    var r = new Rig();
    var cave = IslandCrystals.All.Single(c => c.AetheryteId == 4929);
    var farShardPos = cave.CrystalPosition + new Vector3(5.5f, 0f, 0f);
    r.Host.Game = r.Host.Game with { Territory = 1252, Position = farShardPos, ActiveFates = [1977] };
    r.Host.AutoArrive = false;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.South, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 15 && r.Host.Moves.Count == 0; i++) r.Step();
    Check(r.Host.Moves.Count == 1 && r.Host.IslandCrystalCalls == 0, "should navigate closer from 5.5m instead of interacting");
    Check(Vector3.Distance(r.Host.Moves[0], cave.CrystalPosition) <= 2.5f, "approach point not <= 2.5m");
    r.Host.Game = r.Host.Game with { Position = cave.CrystalPosition + new Vector3(2.0f, 0f, 0f) };
    r.Host.NavBusy = true;
    r.Step(1);
    Check(r.Host.NavStops >= 1, "did not stop owned navigation after entering <= 3m");
    r.Host.NavBusy = false;
    r.Until(Phase.WaitingFate, 30);
    Check(r.Host.IslandCrystalIds.SequenceEqual([4947u]), "did not teleport after entering <= 3m");
});
Test("post-stop inertia drift beyond 3m refuses interaction and re-approaches", () =>
{
    var r = new Rig();
    r.Host.Game = r.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(2.0f, 0f, 0f), ActiveFates = [2072] };
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 10 && r.Engine.Detail.Contains("等待"); i++) r.Step();
    r.Host.Game = r.Host.Game with { Position = NorthRoute.Camp + new Vector3(4.5f, 0f, 0f) };
    r.Host.AutoArrive = false;
    for (var i = 0; i < 10 && r.Host.Moves.Count == 0; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 0 && r.Host.Moves.Count >= 1, "interacted after drifting beyond 3m instead of re-approaching");
    r.Host.NavBusy = false;
    r.Host.Game = r.Host.Game with { Position = r.Host.Moves[^1] };
    r.Until(Phase.WaitingFate, 30);
    Check(r.Host.IslandCrystalIds.SequenceEqual([5572u]), "did not recover interaction after re-approach");
});
Test("live crystal object offset and hitbox radius drive approach coordinate instead of static ref", () =>
{
    var r = new Rig();
    r.Host.CrystalObjectOffset = new Vector3(5f, 0f, 0f);
    r.Host.CrystalHitboxRadius = 1.6f;
    var livePos = NorthRoute.Camp + r.Host.CrystalObjectOffset;
    r.Host.Game = r.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(12f, 0f, 0f), ActiveFates = [2072] };
    r.Host.AutoArrive = false;
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 15 && r.Host.Moves.Count == 0; i++) r.Step();
    var move = r.Host.Moves[0];
    var distFromLive = Vector2.Distance(new(move.X, move.Z), new(livePos.X, livePos.Z));
    Check(distFromLive >= 1.6f + CrystalProximity.MinSurfaceClearance - 0.05f &&
          distFromLive <= CrystalProximity.AllowedInteractDistance(1.6f),
        $"nav target did not respect live object offset & hitbox: move={move}, live={livePos}, dist={distFromLive}");
    r.Host.NavBusy = false;
    r.Host.Game = r.Host.Game with { Position = move };
    r.Until(Phase.WaitingFate, 30);
    Check(r.Host.IslandCrystalIds.SequenceEqual([5572u]), "did not interact using live crystal object");
});
Test("unloaded or untargetable crystal falls back to static approach without calling InteractWithObject", () =>
{
    var r = new Rig();
    r.Host.CrystalLoaded = false;
    r.Host.Game = r.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(2f, 0f, 0f), ActiveFates = [2072] };
    r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 18; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 0, "interacted with unloaded crystal");
    r.Host.CrystalLoaded = true;
    r.Host.CrystalTargetable = false;
    for (var i = 0; i < 8; i++) r.Step();
    Check(r.Host.IslandCrystalCalls == 0, "interacted with untargetable crystal");
    r.Host.CrystalTargetable = true;
    r.Until(Phase.WaitingFate, 30);
    Check(r.Host.IslandCrystalIds.SequenceEqual([5572u]), "did not interact once crystal became targetable");
});
Test("first menu timeout or too-far error actively re-approaches closer and second attempt succeeds", () =>
{
    foreach (var kind in new[] { CrystalFailureKind.MenuTimeout, CrystalFailureKind.TooFar })
    {
        var r = new Rig();
        r.Host.ScriptedCrystalFailures.Enqueue(kind);
        r.Host.Game = r.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(2.8f, 0f, 0f), ActiveFates = [2072] };
        r.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
        r.Until(Phase.WaitingFate, 60);
        Check(r.Host.IslandCrystalCalls == 2, $"{kind}: expected 2 attempts, got {r.Host.IslandCrystalCalls}");
        Check(r.Host.Moves.Count >= 1 &&
              Vector2.Distance(new(r.Host.Moves[0].X, r.Host.Moves[0].Z), new(NorthRoute.Camp.X, NorthRoute.Camp.Z)) <= 1.7f,
            $"{kind}: re-approach did not move closer (~1.5m)");
    }
});
Test("repeated crystal failures or blocked destination are bounded and enter recovery", () =>
{
    var rBlocked = NorthCampTrip(NorthRoute.Camp);
    rBlocked.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.DestinationBlocked);
    rBlocked.Until(Phase.Recovering, 40);
    Check(rBlocked.Host.CampCrystalCalls == 1 && rBlocked.Engine.RecoveryCount == 1,
        $"blocked destination should fail immediately: calls={rBlocked.Host.CampCrystalCalls}");

    var rFail = NorthCampTrip(NorthRoute.Camp);
    rFail.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.TooFar);
    rFail.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.MenuTimeout);
    rFail.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.MenuTimeout);
    rFail.Until(Phase.Recovering, 80);
    Check(rFail.Host.CampCrystalCalls <= 3 && rFail.Engine.RecoveryCount == 1,
        $"repeated failures must stay bounded: calls={rFail.Host.CampCrystalCalls}");
});
Test("submitted crystal teleport does not re-interact or re-submit before landing", () =>
{
    var r = NorthCampTrip(NorthRoute.Camp);
    r.Host.AutoPotTeleportArrival = false;
    r.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.SubmittedPending);
    for (var i = 0; i < 40 && r.Host.CampCrystalCalls == 0; i++) r.Step();
    Check(r.Host.CampCrystalCalls == 1, "setup did not submit first crystal request");
    r.Step(30);
    Check(r.Host.CampCrystalCalls == 1, $"re-submitted while SubmittedPending: calls={r.Host.CampCrystalCalls}");
    r.Host.Game = r.Host.Game with { Position = IslandCrystals.All.Single(c => c.AetheryteId == 5572).LandingPosition };
    r.Until(Phase.WaitingFate, 10);
});
Test("re-approach applies consistent 3m rule on south reroll cave/region and north reroll with wind handoff", () =>
{
    var rSouth = new Rig();
    rSouth.Host.CampArrival = true;
    rSouth.Start(SelfTreasure(EntryIsland.South) with { SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    rSouth.Until(Phase.Fighting);
    rSouth.Host.Game = rSouth.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    rSouth.Until(Phase.AwaitingHint);
    rSouth.Hint(new(HintKind.Found));
    SelfOpen(rSouth, true);
    rSouth.Host.PotObject = null;
    rSouth.Host.IslandCrystalIds.Clear();
    rSouth.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.TooFar);
    rSouth.Host.Game = rSouth.Host.Game with { Position = IslandCrystals.SouthCamp.CrystalPosition + new Vector3(2.8f, 0f, 0f) };
    rSouth.Hint(new(HintKind.SecondChance));
    rSouth.Until(Phase.AwaitingHint, 60);
    Check(rSouth.Host.IslandCrystalIds.SequenceEqual([4929u, 4929u]) && rSouth.Host.Moves.Count >= 1,
        $"South reroll cave did not re-approach and succeed: ids={string.Join(',', rSouth.Host.IslandCrystalIds)}");

    var rNorth = NorthSecond();
    rNorth.Host.CampCrystalCalls = 0;
    rNorth.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.MenuTimeout);
    rNorth.Hint(new(HintKind.Direction, Direction.West, DistanceBand.VeryFar));
    for (var i = 0; i < 60 && !rNorth.Engine.TreasureDetail.Contains("风脉"); i++) rNorth.Step();
    Check(rNorth.Host.CampCrystalCalls == 2 && rNorth.Engine.TreasureDetail.Contains("风脉"),
        $"North reroll did not re-approach and reach Wind handoff: calls={rNorth.Host.CampCrystalCalls}, detail={rNorth.Engine.TreasureDetail}");
});
Test("death combat zoning buff1531 stop external takeover and 600s deadline are respected during re-approach", () =>
{
    var rStop = new Rig();
    rStop.Host.Game = rStop.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(5.5f, 0f, 0f), ActiveFates = [2072] };
    rStop.Host.AutoArrive = false;
    rStop.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 15 && rStop.Host.Moves.Count == 0; i++) rStop.Step();
    rStop.Engine.Stop(rStop.Time);
    Check(rStop.Engine.State == Phase.Idle && rStop.Host.IslandCrystalCalls == 0, "Stop did not cancel approach");

    var rBuff = new Rig();
    rBuff.Host.Game = rBuff.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(5.5f, 0f, 0f), ActiveFates = [2072] };
    rBuff.Host.AutoArrive = false;
    rBuff.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 15 && rBuff.Host.Moves.Count == 0; i++) rBuff.Step();
    rBuff.Host.Game = rBuff.Host.Game with { HasTreasureStatus = true };
    rBuff.Step(2);
    Check(rBuff.Host.IslandCrystalCalls == 0 && rBuff.Engine.Detail.Contains("指引财宝"), "Buff 1531 did not pause approach");

    var rDead = new Rig();
    rDead.Host.Game = rDead.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(5.5f, 0f, 0f), ActiveFates = [2072] };
    rDead.Host.AutoArrive = false;
    rDead.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRevive: true, TreasureRoundSeconds: 600));
    for (var i = 0; i < 15 && rDead.Host.Moves.Count == 0; i++) rDead.Step();
    rDead.Host.Game = rDead.Host.Game with { Dead = true };
    rDead.Step(1);
    Check(rDead.Engine.State == Phase.Reviving && rDead.Host.IslandCrystalCalls == 0, "Death did not enter Reviving during approach");

    var rRound = new Rig();
    rRound.Host.CampArrival = true;
    rRound.Start(SelfTreasure(EntryIsland.South) with { SouthReturnToCamp = true, TreasureRoundSeconds = 600 });
    rRound.Until(Phase.Fighting);
    rRound.Host.Game = rRound.Host.Game with { ActiveFates = [], HasTreasureStatus = true };
    rRound.Until(Phase.AwaitingHint);
    rRound.Hint(new(HintKind.Found));
    SelfOpen(rRound, true);
    rRound.Host.PotObject = null;
    rRound.Host.ScriptedCrystalFailures.Enqueue(CrystalFailureKind.TooFar);
    rRound.Host.Game = rRound.Host.Game with { Position = IslandCrystals.SouthCamp.CrystalPosition + new Vector3(2.8f, 0f, 0f) };
    rRound.Hint(new(HintKind.SecondChance));
    rRound.Until(Phase.SearchingCandidates, 30);
    rRound.Step(605);
    Check(rRound.Engine.State == Phase.AbandoningTreasure && rRound.Engine.TreasureRoundsAbandoned == 1,
        $"re-approach reset 600s round deadline: state={rRound.Engine.State}, detail={rRound.Engine.Detail}");

    var rExt = new Rig();
    rExt.Host.NavBusy = true;
    rExt.Host.Game = rExt.Host.Game with { Territory = 1346, Position = NorthRoute.Camp + new Vector3(2.0f, 0f, 0f), ActiveFates = [2072] };
    rExt.Start(new(Controller: TreasureController.Dynamic, EntryIsland: EntryIsland.North, AutoRecoverNoTreasure: true, TreasureRoundSeconds: 600));
    var stopsExt = rExt.Host.NavStops;
    rExt.Step(15);
    Check(rExt.Host.NavStops == stopsExt && rExt.Host.IslandCrystalCalls == 0, "stopped external navigation during crystal approach");
});
Test("both islands select only the three EventObj pot bases ahead of nearer copper and silver",()=>{
    var p=new Vector3(712,69,271);
    var copper=new PotTreasureObject(11,p,2019,false,false,true);
    var silver=copper with {Id=12,BaseId=2007};
    foreach(var b in new uint[]{2014741,2014742,2014743})
    {
        var pot=new PotTreasureObject(13,p+6*Vector3.UnitZ,b,true,false,true);
        var scan=new[]{copper,silver,copper with {BaseId=b},silver with {IsEventObject=true},pot};
        Check(PotTreasureObject.Select(scan,p,0)==pot,"wrong box selected");
        Check(PotTreasureObject.Select(scan,p,copper.Id)==null,"preferred ordinary box accepted");
        Check(PotTreasureObject.Select(scan,p,0,new HashSet<ulong>{13})==null,"opened pot reused");
        foreach(var island in new[]{EntryIsland.North,EntryIsland.South})
        {
            var r=ReadySelf(island);r.Hint(new(HintKind.Found));
            r.Host.PotObject=pot with {Position=r.Host.Game.Position};
            SelfOpen(r);
            Check(r.Engine.CoffersOpened==1 && r.Host.DynamicInteractions==1,"valid island pot failed");
        }
    }
});
Test("pot selection rejects unknown base, unloaded, untargetable and wrong floor",()=>{
    var p=Vector3.Zero;
    var pot=new PotTreasureObject(9,p,2014741,true,false,true);
    Check(PotTreasureObject.Select([pot with {BaseId=2014744},pot with {Id=0},pot with {Targetable=false},
        pot with {Position=Vector3.UnitY*6.1f},pot with {Position=Vector3.UnitX*12.1f},pot with {Opened=true}],p,0)==null,"invalid scan accepted");
    Check(PotTreasureObject.Select([pot],p,888)==null,"lost bound target silently replaced");
});
Test("ordinary DR box reward never starts camp return while actual pot loads",()=>{
    var r=ReadyResilient(EntryIsland.North);r.Hint(new(HintKind.Found));
    var p=r.Host.Game.Position;var moves=r.Host.Moves.Count;
    r.Host.PotObject=new(11,p,2019,false,false,true);
    r.Step(2);r.Hint(new(HintKind.Reward));
    r.Host.PotObject=r.Host.PotObject with {Opened=true};r.Step(2);r.Step(16);
    Check(r.Engine.State==Phase.Opening && r.Engine.CoffersOpened==0 && r.Host.DynamicInteractions==0 &&
        r.Host.Camps==0 && r.Host.Moves.Count==moves && r.Engine.CandidateCount!=20,"ordinary chest hijacked search");
    r.Host.PotObject=new(12,p,2014743,true,false,true);SelfOpen(r);
    Check(r.Engine.CoffersOpened==1 && r.Host.DynamicInteractions==1,"delayed real chest missed");
});
Test("coin classification is island specific and excludes normal loot and gil",()=>{
    Check(PotReward.IsIslandCoin(1252,"获得了100枚十二城邦银币。") && PotReward.IsIslandCoin(1252,"获得了十二城邦金币") &&
        PotReward.IsIslandCoin(1346,"获得了160枚十二城邦白金币。") && PotReward.IsIslandCoin(1346,"获得了十二城邦白银币") &&
        !PotReward.IsIslandCoin(1252,"获得了十二城邦白银币") && !PotReward.IsIslandCoin(1346,"获得了1,000金币。") &&
        !PotReward.IsIslandCoin(1346,"获得了魔晶石"),"wrong reward class");
});
Test("ordinary reward plus pot temporarily disappearing cannot acknowledge a chest",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Found));r.Host.AutoOpenPot=false;r.Step(2);
    r.Hint(new(HintKind.Reward));r.Host.MissingPot=true;r.Step(3);
    Check(r.Engine.CoffersOpened==0 && r.Engine.State==Phase.Opening,"unattributed receipt plus unload counted");
    r.Hint(new(HintKind.SecondChance));r.Step();
    Check(r.Engine.CoffersOpened==1,"real second chance did not corroborate receipt");
});
Test("only the same pot id and base can provide opened or loot evidence",()=>{
    var r=ReadySelf();r.Host.AutoOpenPot=false;r.Hint(new(HintKind.Found));r.Step(2);
    var obj=r.Host.PotObject!;
    r.Host.PotObject=obj with {Opened=true,BaseId=2019,IsEventObject=false};r.Step(2);
    r.Host.PotObject=obj with {Opened=true,BaseId=2014741};r.Step(2);
    r.Host.PotObject=obj with {Opened=true,Id=999};r.Step(2);
    r.Host.MissingPot=true;r.Host.LootId=999;r.Step(2);
    Check(r.Engine.CoffersOpened==0,"foreign opened or loot evidence");
    r.Host.LootId=obj.Id;r.Step(2);
    Check(r.Engine.CoffersOpened==1,"matching native loot not recognized");
});
Test("failed interaction discards concurrent reward and old probe receipts cannot validate a later request",()=>{
    var r=ReadySelf();r.Host.AutoOpenPot=false;r.Host.InteractionAccepted=false;
    r.Hint(new(HintKind.Found));r.Host.OnPotInteraction=()=>r.Hint(new(HintKind.IslandReward));r.Step(2);
    r.Host.OnPotInteraction=null;r.Host.InteractionAccepted=true;r.Step(2);
    r.Engine.HandleHint(new(HintKind.IslandReward),r.Engine.RunId,r.Engine.ProbeId-1,r.Time,r.Time);
    r.Host.MissingPot=true;r.Step(2);
    Check(r.Engine.CoffersOpened==0 && r.Engine.State==Phase.Opening,"rejected or stale receipt leaked");
});
Test("expired first box then second chance after eight seconds resumes north camp with zero opens",()=>{
    var r=new Rig();r.Host.Game=r.Host.Game with {Territory=1346,ActiveFates=[2073]};
    r.Start(SelfTreasure(EntryIsland.North) with {Northern=new(),TreasureRoundSeconds=600,AutoRecoverNoTreasure=true});
    r.Until(Phase.Fighting);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);r.Hint(new(HintKind.Found));r.Host.MissingPot=true;r.Step(60);
    r.Hint(new(HintKind.Expired));r.Step(8);
    Check(r.Engine.State==Phase.AwaitingSecondChance && r.Host.Camps==0 && r.Engine.CoffersOpened==0,"early camp, stop or count");
    r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==20 && r.Host.Camps==1 && r.Engine.CoffersOpened==0 && r.Engine.RoundsCompleted==0,"north reroll lost");
});
Test("expiry grace on south island accepts late status and goes to camp once",()=>{
    var r=new Rig();r.Start(SelfTreasure() with {SouthReturnToCamp=true});
    r.Until(Phase.Fighting);r.Host.Game=r.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
    r.Until(Phase.AwaitingHint);r.Hint(new(HintKind.Found));r.Hint(new(HintKind.Expired));
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step(8);r.Hint(new(HintKind.SecondChance));r.Step(10);
    Check(r.Engine.State==Phase.AwaitingSecondChance && r.Host.Camps==0,"ignored delayed status");
    r.Host.Game=r.Host.Game with {HasTreasureStatus=true};r.Until(Phase.AwaitingHint);
    Check(r.Engine.CandidateCount==20 && r.Host.Camps==1 && r.Engine.CoffersOpened==0,"south reroll missed");
});
Test("orphan expiry in fresh probe and duplicate expiry cannot stop search or extend grace",()=>{
    var r=ReadySelf();r.Hint(new(HintKind.Expired));
    Check(r.Engine.State==Phase.AwaitingHint,"orphan expiry stopped probe");
    r.Hint(new(HintKind.Found));r.Hint(new(HintKind.Expired));r.Step(14);r.Hint(new(HintKind.Expired));r.Step(2);
    Check(r.Engine.State==Phase.Probe && r.Engine.CandidateCount==20 && r.Engine.CoffersOpened==0,"duplicate reset grace or buff wasted");
    r.Until(Phase.AwaitingHint);r.Hint(new(HintKind.Expired));
    Check(r.Engine.State==Phase.AwaitingHint,"late previous expiry interrupted new probe");
});
Test("expired discovery with status gone enters enabled recovery without false success",()=>{
    var r=ReadyResilient();r.Hint(new(HintKind.Found));r.Hint(new(HintKind.Expired));
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();r.Step(15);
    Check(r.Engine.State==Phase.Recovering && r.Engine.CoffersOpened==0 && r.Engine.RoundsCompleted==0,"lost status did not recover");
});
Test("expiry grace obeys original deadline and user stop",()=>{
    var r=TimedTreasure(60);r.Hint(new(HintKind.Found));r.Host.MissingPot=true;r.Step(46);
    r.Hint(new(HintKind.Expired));r.Step(14);
    Check(r.Engine.State==Phase.AbandoningTreasure && r.Engine.CoffersOpened==0,"deadline reset");
    var s=ReadySelf();s.Hint(new(HintKind.Found));s.Hint(new(HintKind.Expired));s.Engine.Stop(s.Time);
    s.Hint(new(HintKind.SecondChance));s.Step(40);
    Check(s.Engine.State==Phase.Idle && s.Host.Camps==0 && s.Host.DynamicInteractions==0,"stopped run resumed");
});
Test("expired continuation preserves earlier box count and does not finish on status loss",()=>{
    var r=ReadyResilient();r.Hint(new(HintKind.Found));SelfOpen(r,true);r.Hint(new(HintKind.SecondChance));
    r.Until(Phase.AwaitingHint);r.Hint(new(HintKind.Found));r.Hint(new(HintKind.Expired));
    r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    r.Host.Game=r.Host.Game with {HasTreasureStatus=false};r.Step();r.Step(31);
    Check(r.Engine.CoffersOpened==1 && r.Engine.RoundsCompleted==0 && r.Engine.State==Phase.Recovering,"expired reroll promoted to success");
});
Test("expiry and second chance queued between two updates are processed in event order",()=>{
    var r=ReadyResilient();r.Hint(new(HintKind.Found));
    var t=r.Time;r.Time+=.1;
    r.Engine.HandleHint(new(HintKind.Expired),r.Engine.RunId,r.Engine.ProbeId,t+.01,r.Time);
    r.Engine.HandleHint(new(HintKind.SecondChance),r.Engine.RunId,r.Engine.ProbeId,t+.02,r.Time);
    r.Step(.1);
    Check(r.Engine.State==Phase.Probe && r.Engine.CandidateCount==20 && r.Engine.CoffersOpened==0,"same-frame continuation dropped");
});
Test("revive within expiry grace does not navigate back to expired treasure",()=>{
    var r=ReadyResilient(EntryIsland.North);r.Hint(new(HintKind.Found));r.Hint(new(HintKind.Expired));
    var moves=r.Host.Moves.Count;
    ReviveSelf(r);r.Hint(new(HintKind.SecondChance));r.Until(Phase.AwaitingHint);
    Check(r.Host.Moves.Count==moves && r.Engine.CandidateCount==20 && r.Engine.CoffersOpened==0,"revival chased obsolete chest");
});
TimerChecks.Run(Test,Check);
Rig WithDr(long seconds,EntryIsland area=EntryIsland.South)
{
    var r=FirstCycle(Cycle(island:area) with {PrepositionSeconds=180});
    r.Host.Game=r.Host.Game with {ZoneServerId=100};
    r.Host.Dr=new(new(PotSide.South,false,Rig.Unix+seconds,"DR"),"snapshot");
    return r;
}
Test("DR only can send either island to its predicted side but never starts combat",()=>{
    foreach(var area in Enum.GetValues<EntryIsland>())
    {
        var r=WithDr(160,area);r.Until(Phase.WaitingFate);
        Check(r.Engine.Side==PotSide.South && r.Engine.TimerSummary.Contains("DR") && r.Host.TimerReports.Count>0 &&
            !r.Host.Commands.Contains("/bocchiillegal on"),"DR alone failed");
    }
});
Test("DR alone authorizes a stable long wait retry",()=>{
    var r=WithDr(1100);r.Until(Phase.PreparingExit);r.Until(Phase.ReentryDelay);
    Check(r.Engine.ReentriesAttempted==1 && r.Host.Commands.Contains("/pdr leaveduty"),"did not use single vote");
});
Test("unconfirmed island blocks DR only",()=>{
    var r=WithDr(1400);r.Host.Game=r.Host.Game with {ZoneServerId=0};r.Step(70);r.Step(4);
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.ReentriesAttempted==0,"unbound DR timer");
});
Test("DR failure does not block Linker",()=>{
    var r=WithDr(1300);r.Host.FailDr=true;NextTimer(r,Rig.Unix+150);r.Until(Phase.WaitingFate);
    Check(r.Engine.Side==PotSide.North && r.Engine.TimerSummary.Contains("Linker"),"exception blocked Linker");
});
Test("conflicting long waits remain on island until resolved",()=>{
    var r=WithDr(1400);NextTimer(r,Rig.Unix+1100);for(var i=0;i<35;i++)r.Step();
    Check(r.Engine.State==Phase.EvaluatingWait && r.Engine.ReentriesAttempted==0 && r.Engine.TimerReason.Contains("冲突"),"conflict spent budget");
    r.Host.Dr=DrTimerSample.Missing("gone");r.Until(Phase.PreparingExit);
});
Test("conflicting timers preposition for earliest without a speculative exit",()=>{
    var r=WithDr(135);NextTimer(r,Rig.Unix+1400);r.Until(Phase.WaitingFate);
    Check(r.Engine.Side==PotSide.South && r.Engine.ReentriesAttempted==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"wrong conflict action");
});
Test("new conflict before leave cancels planned retry",()=>{
    var r=WithDr(1200);r.Until(Phase.PreparingExit);NextTimer(r,Rig.Unix+140);r.Until(Phase.WaitingFate);
    Check(!r.Host.Commands.Contains("/pdr leaveduty") && r.Engine.Side==PotSide.North && r.Engine.ReentriesAttempted==0,"stale exit");
});
Test("matching new source during exit does not cancel a valid plan",()=>{
    var r=WithDr(1250);r.Until(Phase.PreparingExit);
    r.Host.Crowd=new(new PotStart(1976,Rig.Unix-555),"match");
    r.Until(Phase.ReentryDelay);
    Check(r.Host.Commands.Contains("/pdr leaveduty") && r.Engine.ReentriesAttempted==1,"changed source cancelled valid retry");
});
Test("60 second agreement applies during final exit check",()=>{
    foreach(var shift in new[]{21,60,61}){
        var r=WithDr(1250);r.Until(Phase.PreparingExit);
        r.Host.Dr=new(new(PotSide.South,false,Rig.Unix+1250-shift,"DR"),"adjustment");
        if(shift<=60)r.Until(Phase.ReentryDelay);
        else r.Until(Phase.EvaluatingWait);
        Check(r.Host.Commands.Contains("/pdr leaveduty")== (shift<=60),"exit shift "+shift);
    }
});
Test("moving within the threshold before exit cancels and refunds retry",()=>{
    var r=WithDr(1200);r.Until(Phase.PreparingExit);
    r.Host.Dr=new(new(PotSide.South,false,Rig.Unix+350,"DR"),"changed");
    r.Until(Phase.Choosing);
    Check(r.Engine.ReentriesAttempted==0 && !r.Host.Commands.Contains("/pdr leaveduty"),"threshold ignored");
});
Test("a single DR observation never enters the local FATE cache",()=>{
    var r=WithDr(350);r.Until(Phase.Choosing);
    r.Host.Dr=DrTimerSample.Missing("reload");r.Step(5);r.Step(30);
    Check(r.Engine.State==Phase.Choosing && r.Engine.LocalTimer=="暂无实测" && r.Engine.TimerSummary=="无有效计时","remote cache polluted");
});
Test("actual FATE overrides all three timers",()=>{
    var r=WithDr(1300);NextTimer(r,Rig.Unix+1300);r.Host.Crowd=new(new PotStart(1977,Rig.Unix-500),"ok");
    r.Host.Game=r.Host.Game with {ActiveFates=[1977]};r.Until(Phase.Fighting);
    Check(r.Host.ObservedFate==1977 && r.Engine.ReentriesAttempted==0,"lost actual FATE");
});
Test("three-way consensus excludes a dissenting DR timer",()=>{
    var r=WithDr(1400);NextTimer(r,Rig.Unix+141);r.Host.Crowd=new(new PotStart(1977,Rig.Unix-1660),"ok");
    r.Until(Phase.WaitingFate);
    Check(r.Engine.Side==PotSide.North && r.Engine.TimerSummary.Contains("Linker") && r.Engine.TimerSummary.Contains("Bocchi"),"missed consensus");
});
foreach(var island in new[]{EntryIsland.South,EntryIsland.North})
Test($"live radius stops approach early once, verifies vertical level and navigation release {island}",()=>{
    var r=ApproachingPot(island);var z=PotZones.For(island);
    var id=r.Host.Game.ActiveFates.First();var c=z.Center(z.SideForFate(id));
    var p=c+Vector3.UnitX*16;var stops=r.Host.NavStops;
    r.Host.Game=r.Host.Game with {Position=p+Vector3.UnitY*10,PotAreas=[new(id,c,25)]};
    r.Step();Check(r.Engine.State==Phase.Moving,"different level accepted");
    r.Host.Game=r.Host.Game with {Position=p};r.Step();r.Step();
    Check(r.Host.NavStops==stops+1 && r.Engine.State==Phase.WaitingFate && !r.Host.Commands.Contains("/bocchiillegal on"),"handed off before stop");
    r.Host.NavBusy=false;r.Until(Phase.Fighting);
    r.Step(16);r.Step(3);
    Check(r.Host.Traces.Count(t=>t.Contains("15秒仍未观察"))==1,"unverified battle startup");
    r.Host.Game=r.Host.Game with {InCombat=true};r.Step();r.Step();
    Check(r.Host.Commands.Count(t=>t=="/bocchiillegal on")==1 && r.Host.Traces.Count(t=>t.Contains("已观察到角色进入战斗"))==1,"duplicate handoff");
});
Test("no early handoff on missing, wrong, or smaller live FATE",()=>{
    var r=ApproachingPot();var c=PotZones.South.SouthCenter;
    r.Host.Game=r.Host.Game with {Position=c+Vector3.UnitX*7,PotAreas=[new(1977,c,5)]};
    r.Step();Check(r.Engine.State==Phase.Moving,"8m hard override");
    r.Host.Game=r.Host.Game with {Position=c+Vector3.UnitX*15,PotAreas=[new(2073,c,50)]};r.Step();
    Check(r.Engine.State==Phase.Moving,"wrong FATE");
    r.Host.Game=r.Host.Game with {Position=c,ActiveFates=[],PotAreas=[new(1977,c,30)]};r.Host.NavBusy=false;
    r.Step();r.Step();Check(!r.Host.Commands.Contains("/bocchiillegal on"),"phantom handoff");
});
Test("Bocchi rejecting command never counts as battle",()=>{
    var r=ApproachingPot();r.Host.NavBusy=false;r.Host.RejectBattle=true;
    r.Host.Game=r.Host.Game with {Position=PotZones.South.SouthCenter};
    r.Step();r.Step();Check(r.Engine.State!=Phase.Fighting && r.Host.Commands.Count(t=>t=="/bocchiillegal on")==1,"rejected command");
});
Test("progress despite idle every three seconds, no resubmission on detour",()=>{
    var r=ApproachingPot();var moves=r.Host.Moves.Count;r.Host.NavBusy=false;
    for(int i=0;i<8;i++){
        r.Host.Game=r.Host.Game with {Position=r.Host.Game.Position+Vector3.UnitX*4};r.Step(3);
    }
    Check(r.Engine.State==Phase.Moving && r.Host.Moves.Count==moves,"idle reissued while moving");
    r.Step(4);Check(r.Host.Moves.Count==moves+1,"genuine idle not replanned");
});
Test("small position jitter cannot extend owned navigation indefinitely",()=>{
    var r=ApproachingPot();var p=r.Host.Game.Position;var n=r.Host.NavStops;
    for(int i=0;i<5;i++){
        r.Host.Game=r.Host.Game with {Position=p+(i%2)*Vector3.UnitX*.4f};r.Step(3);
    }
    Check(r.Host.NavStops==n+1,"stalled navigation ignored");
});
foreach(var second in new uint[]{1976,1977})
Test($"completed submission cannot poison subsequent native travel to {second}",()=>{
    var r=new Rig();
    r.Host.Game=r.Host.Game with {Territory=1252,Position=IslandCrystals.SouthCamp.CrystalPosition,ActiveFates=[1977]};
    r.Start(SelfTreasure(EntryIsland.South));r.Until(Phase.WaitingFate);
    Check(r.Host.IslandCrystalIds.SequenceEqual([4947u]),"first travel missing");
    r.Host.CrystalSubmitted=true;r.Host.CrystalSequence=14;r.Host.CrystalLastFailure=CrystalFailureKind.SubmittedPending;
    r.Host.Game=r.Host.Game with {Position=new(0,100,0),ActiveFates=[second]};
    if(second==1977){r.Engine.Stop(r.Time);r.Start(SelfTreasure(EntryIsland.South));}else r.Step();
    r.Until(Phase.WaitingFate);
    uint target=second==1977?4947u:4930u;
    Check(r.Host.IslandCrystalIds.SequenceEqual([4947u,target]) &&
        IslandCrystals.AtCrystalLanding(r.Host.Game.Position,IslandCrystals.All.First(c=>c.AetheryteId==target),32,12),"second leg not verified");
});
Test("south reroll new segment ignores completed cave submission",()=>{
    var r=RelocationRig(second:true);r.Host.CrystalSubmitted=true;r.Host.CrystalSequence=18;
    int calls=r.Host.IslandCrystalCalls;r.Hint(new(HintKind.Direction,Direction.NorthWest,DistanceBand.VeryFar));
    r.Until(Phase.AwaitingHint);Check(r.Host.IslandCrystalCalls==calls+1 && r.Host.IslandCrystalIds.Last()==4928u,"stale cave submission");
});
Rig AfterNinjaProbe(float? remaining=17){
    var r=NorthNinja();r.Host.Job=r.Host.Job with {Hidden=false};r.Host.HideRemaining=remaining;
    r.Hint(new(HintKind.Direction,Direction.North,DistanceBand.Close));return r;
}
Test("Hide cooldown after item preserves reply and retry budget",()=>{
    var r=AfterNinjaProbe();int used=r.Host.ItemUses, moves=r.Host.Moves.Count, count=r.Engine.CandidateCount;
    for(int i=0;i<18;i++)r.Step();
    Check(r.Host.Hides==1 && r.Host.Moves.Count==moves && r.Host.ItemUses==used && count==r.Engine.CandidateCount && r.Host.Traces.Any(t=>t.Contains("冷却剩余")),"moved or reprobed");
    r.Host.HideRemaining=0;r.Until(Phase.AwaitingHint);
    Check(r.Host.Job.Hidden && r.Host.Hides==2 && r.Host.ItemUses==used+1,"did not resume");
});
Test("Hide cooldown ends early on safe route",()=>{
    var r=AfterNinjaProbe();r.Step(3);r.Host.Zones.Clear();r.Until(Phase.AwaitingHint);
    Check(r.Host.Hides==1 && r.Host.Job.Job==22,"unneeded Hide");
});
Test("Hide cooldown cannot block already reachable coffer",()=>{
    var r=NorthNinja();r.Host.Job=r.Host.Job with {Hidden=false};r.Host.HideRemaining=20;r.Host.PotObject=new(101,r.Host.Game.Position,2014742u,true,false,true);
    r.Hint(new(HintKind.Found));r.Until(Phase.AfterOpening,8);
    Check(r.Engine.CoffersOpened==2 && r.Host.Hides==1,"lost discovery");
});
Test("unreadable hide timer backs off without spamming action",()=>{
    var r=AfterNinjaProbe(null);for(int i=0;i<12;i++)r.Step();
    Check(r.Host.Hides==1 && r.Host.Traces.Count(t=>t.Contains("冷却读数不可用"))==4 && r.Engine.Active,"unsafe cast or blocked");
});
Test("user stop and external plan preserved during cooldown",()=>{
    var r=AfterNinjaProbe();r.Step(3);r.Host.ActivePlan=999;r.Step();r.Engine.Stop(r.Time);r.Step(18);
    Check(r.Host.ActivePlan==999 && r.Engine.State==Phase.Idle && r.Host.Hides==1,"foreign task interrupted");
});
Test("Hide cooldown does not delay escape",()=>{
    var r=AfterNinjaProbe();r.Step(3);r.Host.Game=r.Host.Game with {InCombat=true};r.Step();
    Check(r.Host.Notices.Any(t=>t.Contains("保留候选，尝试沿安全路线脱战")) && r.Host.Hides==1,"escape blocked");
});
Test("Hide cooldown never resets round expiry",()=>{
    var r=AfterNinjaProbe();r.Step(3);r.Step(601);
    Check(r.Engine.State==Phase.AbandoningTreasure && r.Engine.TreasureRoundsAbandoned==1,"timeout bypassed");
});
Console.WriteLine($"{passed} checks passed, {failed} failed.");
if (failed != 0) Environment.ExitCode = 1;

sealed class Rig
{
    public const long Unix=1_800_000_000;
    public readonly FakeHost Host=new();
    public readonly AutomationEngine Engine;
    public double Time;
    public Rig() { Engine=new(Host); }
    public void Start(RunOptions? options=null)
    { if (!Engine.Start(Host.Game,options ?? new(Controller:TreasureController.Assistant),Time)) throw new Exception("start failed: "+string.Join(";",Host.Notices)); }
    public void Step(double seconds=1) { Time+=seconds; Engine.Tick(Host.Game,Time,Unix+(long)Time); }
    public void Until(Phase phase,int limit=300)
    {
        for(var i=0;i<limit;i++)
        {
            if(Engine.State==phase)return;
            if(Engine.State==Phase.Faulted)throw new Exception($"Unexpected fault while waiting {phase}: {Engine.Detail}");
            Step();
        }
        throw new Exception($"Did not reach {phase}: {Engine.State}, {Engine.Detail}");
    }
    public void Hint(TreasureHint hint) => Engine.HandleHint(hint,Engine.RunId,Engine.ProbeId,Time,Time);
    public static Rig ReadyForHint(RunOptions? options=null)
    {
        var rig=new Rig(); rig.Start((options ?? new()) with {Controller=TreasureController.Assistant}); rig.Until(Phase.Fighting); rig.Step();
        rig.Host.Game=rig.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
        rig.Until(Phase.AwaitingHint); return rig;
    }
    public static Rig ReadyForBocchi(RunOptions? options=null)
    {
        var rig=new Rig();
        if (options?.EntryIsland==EntryIsland.North) rig.Host.Game=rig.Host.Game with {Territory=1346,ActiveFates=[2073]};
        rig.Start(options ?? new(Controller:TreasureController.Bocchi));rig.Until(Phase.Fighting);
        rig.Host.Farm=new(Started:true);rig.Host.Game=rig.Host.Game with {ActiveFates=[],HasTreasureStatus=true};
        rig.Until(Phase.BocchiTreasure);return rig;
    }
}
sealed class FakeHost : IAutomationHost
{
    public IReadOnlyList<CurrencyGood> Catalog=[];
    public PurchaseInventory Bag=PurchaseInventory.Missing;
    public int CurrencyReturns,ShopBegins,ShopEnds,ShopSubmits,ShopConfirms;
    public EntryIsland LastCurrencyIsland;
    public bool CurrencyReturnArrives=true,ShopReady=true,ShopForeignDialog,ShopThrows,ShopAutoReceipt=true;
    public readonly List<int> SubmitQuantities=[];
    private CurrencyGood? pendingGood;private int pendingTrades;
    public PurchaseInventory ReadPurchaseInventory()=>Bag;
    public IReadOnlyList<CurrencyGood> ReadPurchaseCatalog()=>Catalog;
    public bool RequestCurrencyReturn(EntryIsland island,out string detail)
    {CurrencyReturns++;LastCurrencyIsland=island;detail="test return";if(CurrencyReturnArrives)Game=Game with {Position=CurrencyProfile.Camp(island)};return true;}
    public bool ConfirmCurrencyReturn(EntryIsland island)=>false;
    public bool BeginCurrencyShop(CurrencyGood good,out string detail){ShopBegins++;detail="test shop";return true;}
    public CurrencyShopObservation ReadCurrencyShop(CurrencyGood good)
    {if(ShopThrows)throw new InvalidOperationException("test native failure");return new(ShopReady,false,ShopForeignDialog,"test");}
    public bool SubmitCurrencyPurchase(CurrencyGood good,int trades,out string detail)
    {ShopSubmits++;SubmitQuantities.Add(trades);pendingGood=good;pendingTrades=trades;detail="submitted";return true;}
    public void DriveCurrencyConfirmation(CurrencyGood good,int trades)
    {
        ShopConfirms++;if(!ShopAutoReceipt || pendingGood==null)return;
        var balance=Bag.Balances.ToDictionary();balance[good.Wallet]-=good.Cost*trades;
        var stacks=Bag.Stacks.ToList();stacks.Add(new(good.ItemId,good.HighQuality,good.ReceiveCount*trades));
        Bag=Bag with {Balances=balance,Stacks=stacks,EmptySlots=Math.Max(0,Bag.EmptySlots-1)};pendingGood=null;
    }
    public bool ShopCleanupReady=true;
    public bool CurrencyCleanupReady=>ShopCleanupReady;
    public string CurrencyBackendDetail=>"test pending cleanup";
    public void EndCurrencyShop(){ShopEnds++;pendingGood=null;}
    public GameSnapshot Game=new(true,true,1252,123,false,false,false,false,false,Vector3.Zero,false,[1977]);
    public readonly List<string> Commands=[], Notices=[];
    public readonly List<Vector3> Moves=[];
    public LinkerSnapshot Linker=new(false,"",[],"no linker");
    public bool AutoArrive=true, InteractionIsCoffer=true, StopAck=true; public uint[]? EntryFates;
    public bool AutoRuntimeEnabled, TravelBusyValue, AutoTravelArrival=true, CityCrystalAvailable=true, AutoEntryArrival=true;
    public TravelState? TravelStateOverride;
    public bool ThrowTravelRead, HasAethernetSequence, AutoAdvanceAethernetSequence=true;
    public uint AethernetSequence;
    public int AethernetStatus { get; set; }
    public int AethernetFailure { get; set; }
    public int CastCancels;
    public DrTaskState DrTaskStatus=DrTaskState.Idle;
    public string DrTaskDetail="FakeHost DR idle";
    public bool ThrowDrTaskRead, DrEntryAbortedValue;
    public string DrEntryDetailValue="";
    public bool BeginCityTravelSucceeds=true, BeginVillageTravelSucceeds=true;
    public bool PreservePositionOnVillage;
    public Vector3 VillageLandingPosition=VillageCoordinates.Anchor;
    public DrTaskObservation ReadDrEntryTask()
    {
        if(ThrowDrTaskRead)throw new InvalidOperationException("DR task probe failed");
        return new(DrTaskStatus,DrTaskDetail);
    }
    public bool DrEntryAborted=>DrEntryAbortedValue;
    public string DrEntryDetail=>DrEntryDetailValue;
    public bool Jumping {get;set;}
    public bool SouthReady=>!Game.InCombat;
    public bool NorthReady=>!Game.InCombat;
    public int Camps,Hides,Swaps;
    public JobState Job=new(1,22,false);
    public bool HideSucceeds=true,CampArrival=true;
    public bool RequestCamp(){Camps++;if(CampArrival)Game=Game with {Position=Game.Territory==AutomationEngine.Island?Routes.Aetherytes["调查队营地"]:NorthRoute.Camp};return true;}
    public bool ConfirmCamp()=>false;
    public int NorthTravelReturns,NorthTravelConfirms,CampCrystalCalls,IslandTravelReturns,IslandTravelConfirms,IslandCrystalCalls;
    public bool TravelReturnAccepted=true,TravelReturnArrival=true,TravelReturnNeedsConfirm,CampCrystalAccepted=true;
    public Vector3 CrystalObjectOffset {get;set;}
    public float CrystalHitboxRadius {get;set;}
    public bool CrystalLoaded {get;set;}=true;
    public bool CrystalTargetable {get;set;}=true;
    public bool CrystalActive {get;set;}
    public bool CrystalSubmitted {get;set;}
    public CrystalFailureKind CrystalLastFailure {get;set;}=CrystalFailureKind.None;
    public uint CrystalSequence {get;set;}
    public readonly Queue<CrystalFailureKind> ScriptedCrystalFailures=[];
    public CrystalProbe ProbeIslandCrystal(uint territory,Vector3 position)
    {
        if(!CrystalLoaded || !CrystalTargetable)return CrystalProbe.Missing;
        IslandCrystal? best=null;var bestPos=Vector3.Zero;var nearestSq=CrystalProximity.DiscoveryRadius*CrystalProximity.DiscoveryRadius;
        foreach(var c in IslandCrystals.All)
        {
            if(c.Territory!=territory)continue;
            var objPos=c.CrystalPosition+CrystalObjectOffset;
            var dSq=Vector3.DistanceSquared(position,objPos);
            if(!float.IsFinite(dSq) || dSq>nearestSq)continue;
            nearestSq=dSq;best=c;bestPos=objPos;
        }
        return best==null ? CrystalProbe.Missing :
            CrystalProbe.FromLiveObject(territory,position,best.AetheryteId,best.ObjectId,(ulong)best.ObjectId,bestPos,CrystalHitboxRadius);
    }
    public bool NearIslandCrystal(uint territory,Vector3 position) =>
        ProbeIslandCrystal(territory,position).CanInteract;
    public CrystalAttemptState ReadIslandCrystalState() =>
        new(CrystalActive,CrystalSubmitted,CrystalLastFailure,IslandCrystalDiagnostic,CrystalSequence);
    public void CancelIslandCrystal(string reason) { CrystalActive=false; }
    public string IslandCrystalDiagnostic="";
    public readonly List<string> IslandCrystalTargets=[];
    public readonly List<uint> IslandCrystalIds=[];
    private bool travelReturnPending;
    public Vector3 TravelReturnLanding=NorthRoute.Camp;
    public Vector3 SouthTravelReturnLanding=Routes.Aetherytes["调查队营地"];
    public readonly List<string> CampTravelEvents=[];
    public bool RequestNorthTravelReturn(out string reason)
    {
        NorthTravelReturns++;IslandTravelReturns++;CampTravelEvents.Add("亚返回");reason="test";
        if(Game.HasTreasureStatus)return false;
        if(!TravelReturnAccepted)return false;
        travelReturnPending=true;
        if(TravelReturnArrival && !TravelReturnNeedsConfirm)Game=Game with {Position=TravelReturnLanding};
        return true;
    }
    public bool ConfirmNorthTravelReturn()
    {
        NorthTravelConfirms++;IslandTravelConfirms++;
        if(!travelReturnPending || !TravelReturnNeedsConfirm)return false;
        travelReturnPending=false;
        if(TravelReturnArrival)Game=Game with {Position=TravelReturnLanding};
        return true;
    }
    public bool RequestIslandTravelReturn(EntryIsland island,out string reason)
    {
        if(island==EntryIsland.North)return RequestNorthTravelReturn(out reason);
        IslandTravelReturns++;CampTravelEvents.Add("南岛亚返回");reason="test";
        // Match real Plugin.CampTravel.RequestCurrencyReturn: refuse when Buff 1531 is active.
        if(Game.HasTreasureStatus){reason="存在指引财宝，拒绝亚返回";return false;}
        if(!TravelReturnAccepted)return false;
        travelReturnPending=true;
        if(TravelReturnArrival && !TravelReturnNeedsConfirm)Game=Game with {Position=SouthTravelReturnLanding};
        return true;
    }
    public bool ConfirmIslandTravelReturn(EntryIsland island)
    {
        if(island==EntryIsland.North)return ConfirmNorthTravelReturn();
        IslandTravelConfirms++;
        if(!travelReturnPending || !TravelReturnNeedsConfirm)return false;
        travelReturnPending=false;
        if(TravelReturnArrival)Game=Game with {Position=SouthTravelReturnLanding};
        return true;
    }
    public string ReadIslandCrystalDiagnostic()=>IslandCrystalDiagnostic;
    public bool TryIslandCrystal(uint placeId,out string diagnostic)
    {
        if(!IslandCrystals.TryFindByAetheryteId(Game.Territory,placeId,out var target))
            throw new Exception($"cross-island or unknown AetheryteId={placeId} for territory={Game.Territory}");
        if(!NearIslandCrystal(Game.Territory,Game.Position))
            throw new Exception("native interaction outside crystal range");
        IslandCrystalCalls++;
        if(Game.Territory==AutomationEngine.NorthIsland){CampCrystalCalls++;CampTravelEvents.Add("主水晶");}
        else CampTravelEvents.Add("南岛水晶:"+target.Name);
        IslandCrystalTargets.Add(target.Name);
        IslandCrystalIds.Add(placeId);
        diagnostic=IslandCrystalDiagnostic;
        if(ScriptedCrystalFailures.Count>0)
        {
            var kind=ScriptedCrystalFailures.Dequeue();
            CrystalSequence++;
            CrystalLastFailure=kind;
            CrystalSubmitted=kind==CrystalFailureKind.SubmittedPending;
            IslandCrystalDiagnostic=kind.ToString();
            diagnostic=IslandCrystalDiagnostic;
            return true;
        }
        CrystalLastFailure=CrystalFailureKind.None;
        CrystalSubmitted=false;
        if(!CampCrystalAccepted)return false;
        if(HasAethernetSequence && AutoAdvanceAethernetSequence){AethernetSequence++;AethernetStatus=2;}
        if(AutoPotTeleportArrival)Game=Game with {Position=target.LandingPosition};
        return true;
    }
    public JobState ReadJob()=>Job;
    public bool WearFails;
    public int GearJob(int number)=>number switch{1=>22,2 or 3=>30,4=>21,_=>0};
    public bool Wear(int number){Swaps++;if(WearFails)return false;Job=new(number,GearJob(number),false);return true;}
    public bool UseHide(){Hides++;Job=Job with {Hidden=HideSucceeds};return true;}
    public int TravelAborts;
    public readonly List<string> Travels=[];
    public int ItemUses, Interactions, NavStops, ShownDanger;
    public string DependencyError="";
    public BocchiFarmSnapshot Farm=new();
    public uint ObservedFate;
    public bool BeginBocchiObservation(uint fateId,out string error) { ObservedFate=fateId;Farm=new();error="";return true; }
    public BocchiFarmSnapshot ReadBocchiObservation()=>Farm;
    public bool CheckDependencies(RunOptions options,bool entry,bool needsCityTravel,out string error) { error=DependencyError;return error.Length==0; }
    public bool CheckCombatOwnership(out string error) { error="";return !AutoRuntimeEnabled; }
    public bool PrepareStartup(out bool waitForBocchiStop,out string error)
    {
        waitForBocchiStop=AutoRuntimeEnabled;error="";
        SendCommand("/bocchimobfarmer off"); SendCommand("/bocchiillegal off");
        AutoRuntimeEnabled=false;return true;
    }
    public bool TravelBusy=>TravelBusyValue;
    public TravelObservation ReadTravelState()
    {
        if(ThrowTravelRead)throw new InvalidOperationException("Lifestream IPC error");
        var state=TravelStateOverride ?? (TravelBusyValue ? TravelState.Busy : TravelState.Idle);
        return new(state, state.ToString());
    }
    public bool BeginCityTravel(out string error)
    {
        Travels.Add("city");
        if(!BeginCityTravelSucceeds){error="Lifestream.Teleport 暂不可用";return false;}
        error="";if(AutoTravelArrival)Game=Game with {Territory=1185,NearCityAetheryte=CityCrystalAvailable,Position=Vector3.Zero};return true;
    }
    public bool BeginVillageTravel(out string error)
    {
        Travels.Add("village");
        if(!BeginVillageTravelSucceeds){error="Lifestream.AethernetTeleportById 暂不可用";return false;}
        error="";if(AutoTravelArrival)Game=Game with {Territory=1278,Position=PreservePositionOnVillage ? Game.Position : VillageLandingPosition};return true;
    }
    public bool IslandTeleportReady=true,AutoReviveArrival,AutoPotTeleportArrival=true,ReviveCallInvoked=true;
    public int ReviveRequests;
    public bool CanIslandTeleport(out string reason){reason=IslandTeleportReady?"":"岛内加载未完成";return IslandTeleportReady;}
    public bool TryReturnAfterDeath(out string reason)
    {
        ReviveRequests++;reason="request";
        if(AutoReviveArrival && ReviveCallInvoked)Game=Game with {Dead=false,Position=Game.Territory==1346?new(882.2f,258.5f,882):new(834,73,-694)};
        return ReviveCallInvoked;
    }
    public void CancelTravel(){TravelAborts++;if(Game.Casting)CastCancels++;}
    public bool BattleStopConfirmed=>StopAck;
    public bool SendCommand(string command)
    {
        Commands.Add(command);
        if(RejectBattle && command=="/bocchiillegal on")return false;
        if(command=="/pdr leaveduty")Game=Game with {Territory=1278,HasTreasureStatus=false,Position=PreservePositionOnVillage ? Game.Position : VillageLandingPosition};
        if(AutoEntryArrival && command=="/pdrfe ocs")Game=Game with {Territory=1252,ActiveFates=EntryFates ?? [1977]};
        if(AutoEntryArrival && command=="/pdrfe ocn")Game=Game with {Territory=1346,ActiveFates=EntryFates ?? [2072]};
        return true;
    }
    public bool NavexReady=true,ThrowPlan,ThrowProject,NavexProjectNull;
    public int PlanStatus=1;
    public float? HideRemaining=0;
    public float? HideCooldownSeconds()=>HideRemaining;
    public readonly List<string> MoveEngines=[], StopEngines=[], QueryEngines=[];
    public bool NavigationReady()=>NavexReady;
    public List<AggroZone> Zones = [];
    public int SamplesLoaded, PlansCreated;
    public void LoadAggroSamples()=>SamplesLoaded++;
    public IReadOnlyList<AggroZone>? ScanAggro(float margin)=>Zones;
    public long PlanEpoch {get;set;}=1;
    public ulong ActivePlan {get;set;}
    public Vector3 Planned;
    public Func<Vector3,IReadOnlyList<Vector3>> PathFor = point=>[point];
    public List<ulong> Released=[];
    public ulong PlanGround(Vector3 from,Vector3 to){if(ThrowPlan)throw new InvalidOperationException();Planned=to;return (ulong)++PlansCreated;}
    public GroundPlan ReadGroundPlan(ulong id)=>new(ActivePlan==id?3:2,PathFor(Planned),PlanStatus);
    public bool ExecuteGroundPlan(ulong id){ActivePlan=id;return Navigate(Planned);}
    public void ReleaseGroundPlan(ulong id){Released.Add(id);if(ActivePlan==id){ActivePlan=0;StopEngines.Add("Navex");NavStops++;}}
    public Vector3? ProjectGround(Vector3 sample)
    {
        if(ThrowProject)throw new InvalidOperationException("Navex projection failed");
        return NavexReady && !NavexProjectNull && Routes.Finite(sample) ? sample : null;
    }

    public bool NavigationBusy=>NavBusy || ActivePlan!=0; public bool NavBusy=false;

    public Vector3? RecoveryPoint; public bool RecoveryOffset;
    public int ApproachQueries;
    public Vector3? FindTreasureApproach(Vector3 target,int attempt){QueryEngines.Add("Navex");ApproachQueries++;return RecoveryOffset ? target+new Vector3(8,0,0) : RecoveryPoint;}
    public bool Navigate(Vector3 point) { MoveEngines.Add("Navex"); Moves.Add(point);if(AutoArrive)Game=Game with {Position=point};return true; }
    public bool StopNavigation(){StopEngines.Add("Navex");NavStops++;return true;}
    public bool MountAccepted,AutoMountArrival;
    public int MountRequests;
    public bool TryMount(){MountRequests++;if(MountAccepted && AutoMountArrival)Game=Game with {Mounted=true};return MountAccepted;}
    public int Dismounts;
    public bool DismountAccepted=true;
    public void Dismount(){Dismounts++;if(DismountAccepted)Game=Game with {Mounted=false};}
    public bool ItemAgentAvailable=true,ItemReturnsFalseAfterCall;
    public Action? OnItemRequested;
    public bool UseTreasureItem() { if(!ItemAgentAvailable)return false;ItemUses++;OnItemRequested?.Invoke();return !ItemReturnsFalseAfterCall; }
    public bool TryInteractTreasure(out ulong id,out bool coffer) { id=(ulong)++Interactions;coffer=InteractionIsCoffer;return true; }
    public bool TreasureStillPresent(ulong id)=>false;
    public CrowdSample Crowd=CrowdSample.Missing;
    public int CrowdReads;
    public CrowdSample ReadCrowd(IslandIdentity island,long unix){CrowdReads++;return Crowd;}
    public DrTimerSample Dr=DrTimerSample.Missing("disabled");
    public bool FailDr;
    public DrTimerSample ReadDrTimer(IslandIdentity island,long unix)=>FailDr?throw new InvalidOperationException():Dr;
    public readonly List<string> TimerReports=[];
    public void LogTimer(string message)=>TimerReports.Add(message);
    public LinkerSnapshot ReadLinker()=>Linker;
    public PotTreasureObject? PotObject;
    public bool AutoOpenPot=true,MissingPot;
    public int DynamicInteractions;
    public Action? OnPotInteraction;
    public ulong LootId;
    public bool InteractionAccepted=true;
    public bool HasPotLootEvidence(ulong id)=>id!=0 && LootId==id;
    public PotTreasureObject? ReadPotTreasure(Vector3 origin,ulong preferredId,IReadOnlySet<ulong> excluded) =>
        MissingPot ? null : PotObject ??= new(100,Game.Position,2014742u, true,false,true);
    public bool InteractPotTreasure(ulong id,uint baseId)
    {
        DynamicInteractions++;OnPotInteraction?.Invoke();
        if(!InteractionAccepted || PotObject?.Id!=id || PotObject.BaseId!=baseId)return false;
        if(AutoOpenPot && PotObject is {} obj)PotObject=obj with {Opened=true};
        return true;
    }
    public int CountOtherPlayers(Vector3 origin,float radius)=>0;
    public void ShowDanger(IReadOnlyList<Point> points)=>ShownDanger=points.Count;
    public void RestoreMarkers() { }
    public readonly List<string> Traces=[];
    public void Trace(string category,string message)=>Traces.Add(category+" "+message);
    public bool RejectBattle;
    public void Notify(string text,bool error=false)=>Notices.Add(text);
}

sealed class LogFixture : IDisposable
{
    public static readonly DateTimeOffset Time=DateTimeOffset.Parse("2026-10-24T22:00:00+08:00");
    public string Path { get; }=System.IO.Path.Combine(AppContext.BaseDirectory,"CrescentPotBridge-"+Guid.NewGuid()+".log");
    public LogFixture()=>File.WriteAllText(Path,"");
    public static string Line(string body,DateTimeOffset? at=null)=>$"{at ?? Time:yyyy-MM-dd HH:mm:ss.fff zzz} [INF] [BOCCHI] [Pots] {body}\n";
    public void Append(string body,DateTimeOffset? at=null)=>File.AppendAllText(Path,Line(body,at));
    public void Dispose() { File.Delete(Path);File.Delete(Path+".old"); }
}

sealed class FakeDrTaskHelper
{
    public bool IsBusy { get; set; }
    public int CurrentTasksCount { get; set; }
    public string CurrentTaskName { get; set; } = "";
    public bool IsDisposed { get; set; }
}
abstract class FakeDrModuleBase(bool enabled, bool disposed, FakeDrTaskHelper? helper)
{
    public bool IsEnabled { get; } = enabled;
    public bool IsDisposed { get; } = disposed;
    protected FakeDrTaskHelper? TaskHelper { get; } = helper;
}
sealed class FakeDrModule(bool enabled, bool disposed, FakeDrTaskHelper? helper)
    : FakeDrModuleBase(enabled, disposed, helper);
