using CrescentPotBridge.Core;

static class TimerChecks
{
    enum Direction { Upper,Lower }
    readonly record struct Row(uint TerritoryID, Direction LastSide, long LastSpawnedAtUnix, bool IsLocal);
    sealed record Scope(uint ZoneServerID,uint TerritoryID,Row? Record,long? ServerClockOffsetSeconds);
    sealed class Module(Scope snapshot)
    {
        public string ModuleIdentifier=>DrPotTimer.ModuleId;
        public bool IsEnabled {get;set;}=true;
        public bool IsInitialized=>true;
        public Scope Snapshot=snapshot;
    }
    sealed class CacheModule
    {
        public string ModuleIdentifier=>DrPotTimer.ModuleId;
        public bool IsInitialized=>true;
        public bool IsEnabled=>true;
        public Scope? Snapshot;
        public readonly Dictionary<uint,Row> Rows=new();
        public readonly System.Threading.Lock Gate=new();
    }
    sealed class Manager(object module)
    {
        public object GetModuleByName(string key)=>throw new KeyNotFoundException();
        public object[] Modules=>[new object(),module];
    }
    public static void Run(Action<string,Action> test,Action<bool,string> check)
    {
        const long now=1800000000;
        IslandIdentity island=new(1346,95);
        DrTimerSample Bar(string value,string? tooltip=null)=>DrPotTimer.Display(island,now,value,tooltip);
        test("DR countdown text units, tooltip and explicit side",()=>{
            check(Bar("北罐 04:59").Prediction is {Side:PotSide.North,ExpectedSpawn:now+299},"clock");
            check(Bar("南部 1分06秒").Prediction is {Side:PotSide.South,ExpectedSpawn:now+66},"units");
            check(Bar("180秒","上次北罐\n下次南罐").Prediction is {Side:PotSide.South,ExpectedSpawn:now+180},"tooltip");
        });
        test("DR ignores clock time, conflicting directions, unknown state and wrong ID",()=>{
            foreach(var s in new[]{"北罐 13:16:23","南北 12:44","北罐 00:00","北罐 30:01","南罐 05:65","未知 12:44","北岛 04:12","北罐 12:21 04:12"})
                check(Bar(s).Prediction==null,s);
            check(Bar("南 10:00","副本 ID: 123").Prediction==null,"foreign");
        });
        test("DR display needs real countdown movement and invalidates across islands",()=>{
            var f=new DrTimerFilter();
            DrTimerSample Read(int tick,uint id,string v)=>f.Observe(island with{Id=id},now+tick,
                DrPotTimer.Display(island with {Id=id},now+tick,v,null));
            check(Read(0,95,"北 10:00").Prediction==null && Read(2,95,"北 10:00").Prediction==null,"frozen");
            check(Read(4,95,"北 09:58").Prediction?.ExpectedSpawn==now+602,"moving");
            f.Reset();
            check(Read(6,96,"北 09:56").Prediction==null && Read(8,96,"北 09:54").Prediction==null,"stale display");
        });
        var row=new Row(1346,Direction.Upper,now-1200,false);
        var scope=new Scope(95,1346,row,5);
        DrTimerSample ReadScope(Scope value)=>DrPotTimer.Read(new Module(value),island,now,DrTimerSample.Missing("none"));
        test("DR reads typed snapshot, offset and opposite side",()=>{
            check(ReadScope(scope).Prediction is {Side:PotSide.South,ExpectedSpawn:now+595},"remote");
            check(ReadScope(scope with {Record=row with{LastSide=Direction.Lower,IsLocal=true}}).Prediction is
                {Side:PotSide.North,ExpectedSpawn:now+600},"local");
        });
        test("DR display and internal data cannot form a false majority",()=>{
            var conflict=DrPotTimer.Read(new Module(scope),island,now,Bar("北罐 09:55"));
            var ok=DrPotTimer.Read(new Module(scope),island,now,Bar("南罐 09:55"));
            check(conflict.Prediction==null && ok.Prediction?.Side==PotSide.South && !ok.DisplayOnly,"DR not reconciled");
        });
        test("DR rejects wrong instance, stale, future and mismatched snapshot",()=>{
            foreach(var bad in new[]{scope with{ZoneServerID=96},scope with{TerritoryID=1252},scope with{Record=null},
                scope with{Record=row with{TerritoryID=1252}},scope with{Record=row with{LastSpawnedAtUnix=now-1801}},
                scope with{Record=row with{LastSpawnedAtUnix=now+50}},scope with{ServerClockOffsetSeconds=999}})
                check(ReadScope(bad).Prediction==null,"invalid row accepted");
            check(DrPotTimer.Read(new Module(scope){IsEnabled=false},island,now,Bar("南 09:55")).Prediction==null,"disabled");
            check(DrPotTimer.Read(new Module(scope with {ZoneServerID=123}),island,now,Bar("南 09:55")).Prediction==null,"cross island");
        });
        PotPrediction P(long dt,string name,PotSide side=PotSide.North)=>new(side,false,now+dt,name);
        TimerDecision Vote(PotPrediction? a,PotPrediction? b,PotPrediction? c)=>TimerDecision.Select(now,0,null,a,b,c);
        test("all seven nonempty source subsets work independently",()=>{
            for(int i=1;i<=7;i++){
                var vote=Vote((i&1)!=0?P(301,"B"):null,(i&2)!=0?P(300,"L"):null,(i&4)!=0?P(315,"D"):null);
                check(!vote.Conflict && vote.Prediction?.ExpectedSpawn==now+((i&2)!=0?300:(i&1)!=0?301:315),"subset "+i);
            }
            check(Vote(null,null,null).Prediction==null,"fabricated");
        });
        test("unique agreeing pair wins in every permutation",()=>{
            var all=new[]{P(30,"B",PotSide.South),P(809,"L"),P(800,"D")};
            foreach(var a in all)foreach(var b in all.Where(x=>x!=a)){
                var vote=Vote(a,b,all.Single(x=>x!=a && x!=b));
                check(!vote.Conflict && vote.Prediction?.ExpectedSpawn==now+800,"priority bias");
            }
        });
        test("unresolved ties, overlapping windows and direction conflict",()=>{
            check(Vote(P(130,"B"),P(130,"L",PotSide.South),null) is {Conflict:true,Prediction:null},"direction tie");
            check(Vote(P(300,"D"),P(345,"L"),P(390,"B")) is {Conflict:true,Prediction.ExpectedSpawn:now+300},"chaining");
            check(Vote(P(300,"D"),P(361,"B"),null).Conflict,"61 seconds");
        });
        test("21-second observed discrepancy and inclusive 60-second agreement",()=>{
            foreach(var delta in new[]{16,21,59,60})
            {
                var vote=Vote(P(807,"B"),P(807+delta,"L"),null);
                check(!vote.Conflict && vote.Prediction?.ExpectedSpawn==now+807,"agreement "+delta);
            }
            check(Vote(P(807,"B"),P(828,"L",PotSide.South),null).Conflict,"different sides combined");
        });
        test("DR accepts both styles of parentheses and upper/lower in either region",()=>{
            foreach(var id in new uint[]{1346,1252})
            {
                DrTimerSample Read(string label)=>DrPotTimer.Display(new(id,95),now,label,null);
                check(Read("魔法罐（上） 13:45").Prediction is {Side:PotSide.North,ExpectedSpawn:now+825},"upper");
                check(Read("魔法罐 ( 下 ) 13:45").Prediction?.Side==PotSide.South,"lower");
                check(Read("魔法罐 (上) 13:45").Prediction?.Side==PotSide.North,"ascii upper");
                check(Read("魔法罐（下） 13:45").Prediction?.Side==PotSide.South,"cn lower");
            }
        });
        test("DR distinguishes previous side, countdown and next tooltip label",()=>{
            check(Bar("13:45","上次魔法罐（下）\n当前副本区将在00:09刷新魔法罐（上）。").Prediction is {Side:PotSide.North,ExpectedSpawn:now+825},"tooltip");
            check(Bar("13:45","上次魔法罐（上）").Prediction==null,"previous side");
            check(Bar("13:45","（下）").Prediction?.Side==PotSide.South,"tooltip shorthand");
            check(Bar("当前副本区将在00:09刷新魔法罐（上）。").Prediction==null,"09s instead of wall clock");
            check(Bar("（上） 13:45","下次魔法罐（下）").IsBlocked,"mixed");
            check(Bar("13:45").DisplayEpoch==now+825,"missing direction discarded time");
        });
        test("DR module list recovers when manager lookup by name fails",()=>{
            var module=new CacheModule();
            check(ReferenceEquals(module,DrPotTimer.FindInManager(new Manager(module))),"module not found");
        });
        test("DR missing snapshot falls back to zone-keyed row, with offset only for synced entries",()=>{
            var cache=new CacheModule();cache.Rows[island.Id]=row;
            DrTimerSample Read()=>DrPotTimer.Read(cache,island,now,Bar("10:00"));
            check(Read().Prediction is {Side:PotSide.South,ExpectedSpawn:now+600},"empty scope");
            cache.Snapshot=scope with{Record=null};
            check(Read().Prediction?.ExpectedSpawn==now+595,"offset");
            cache.Rows[island.Id]=row with{IsLocal=true,LastSide=Direction.Lower};
            check(Read().Prediction is {Side:PotSide.North,ExpectedSpawn:now+600},"local");
        });
        test("DR never selects another zone, mismatched territory, stale entry or older cache over snapshot",()=>{
            var cache=new CacheModule();cache.Rows[96]=row;
            DrTimerSample Read()=>DrPotTimer.Read(cache,island,now,DrTimerSample.Missing("none"));
            check(Read().Prediction==null,"foreign zone");
            cache.Rows[95]=row with{TerritoryID=1252};
            check(Read().Prediction==null,"foreign area");
            cache.Rows[95]=row with{LastSpawnedAtUnix=now-1800};
            check(Read().Prediction==null,"expired");
            cache.Rows[95]=row with{LastSide=Direction.Lower};
            cache.Snapshot=scope with {ZoneServerID=96};
            check(Read().Prediction==null,"loading snapshot");
            cache.Snapshot=scope;
            check(Read().Prediction?.Side==PotSide.South,"snapshot not preferred");
        });
        test("busy DR cache never blocks the framework tick",()=>{
            var cache=new CacheModule();cache.Rows[95]=row;
            using var ready=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
            var worker=Task.Run(()=>{lock(cache.Gate){ready.Set();release.Wait(3000);}});
            try{
                check(ready.Wait(2000),"worker");
                var result=DrPotTimer.Read(cache,island,now,Bar("（下） 10:00"));
                check(result.DisplayOnly && result.Detail.Contains("繁忙"),"blocked or read while locked");
            }
            finally{release.Set();worker.Wait();}
        });
        test("DR snapshot and bar allow a minute but never silently reverse sides",()=>{
            DrTimerSample Read(string v)=>DrPotTimer.Read(new Module(scope),island,now,Bar(v));
            check(Read("（下） 10:55").Prediction?.ExpectedSpawn==now+595,"60 seconds");
            check(Read("（下） 10:56").IsBlocked,"61 seconds");
            check(Read("（上） 09:55").IsBlocked,"side");
        });
        test("DR countdown crosses local midnight using remaining seconds only",()=>{
            var before=new DateTimeOffset(2027,1,1,23,59,50,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            var filter=new DrTimerFilter();
            DrTimerSample Read(int delta,string label)=>filter.Observe(island,before+delta,
                DrPotTimer.Display(island,before+delta,label,null));
            check(Read(0,"魔法罐（下） 09:17").Prediction==null,"first sample");
            check(Read(2,"魔法罐（下） 09:15").Prediction?.ExpectedSpawn==before+557,"initial countdown");
            check(Read(12,"魔法罐（下） 09:05").Prediction==null,"long gap");
            check(Read(14,"魔法罐（下） 09:03").Prediction?.ExpectedSpawn==before+557,"date change");
        });
        test("DR cache and bar reproduce same-island agreement without chat",()=>{
            var cache=new CacheModule();
            cache.Rows[island.Id]=new Row(island.Territory,Direction.Upper,now-1364,true);
            var both=DrPotTimer.Read(cache,island,now,Bar("魔法罐（下） 07:16"));
            check(both.Prediction is {Side:PotSide.South,ExpectedSpawn:now+436} &&
                both.Detail.Contains("信息栏与同岛缓存一致"),"not reconciled");
            var missing=DrPotTimer.Read(new CacheModule(),island,now,Bar("07:16"));
            check(missing.Prediction==null && missing.DisplayEpoch==now+436,"invented direction");
            check(!Vote(P(448,"B",PotSide.South),P(436,"L",PotSide.South),both.Prediction).Conflict,"timer mismatch");
        });
        test("native, Bocchi, Linker and DR timestamps retain their epoch across midnight",()=>{
            var midnight=new DateTimeOffset(2027,1,2,0,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            var spawn=midnight-1260;
            var clock=new PotClock();
            check(clock.Observe(island,new(2073,spawn),midnight-60),"observation rejected");
            var snap=new Module(new Scope(95,1346,new Row(1346,Direction.Lower,spawn,false),0));
            foreach(var at in new[]{midnight-60,midnight+60}){
                var crowd=CrowdSample.Filter([new(1346,95,null,"FATE",2073,spawn,3)],island,0,at);
                var b=PotClock.Predict(island,crowd.Start!.Value,at,"Bocchi");
                var l=PotPredictor.Select(new(true,"island",[new(2072,spawn-1800,spawn-1780,false),
                    new(2073,spawn,spawn+10,false)],""),at,EntryIsland.North);
                var dr=DrPotTimer.Read(snap,island,at,DrTimerSample.Missing("no bar")).Prediction;
                foreach(var result in new[]{clock.Local(island,at),b,l,dr})
                    check(result?.Side==PotSide.North && result.ExpectedSpawn==midnight+540,"midnight drift");
            }
        });
        test("valid local beats consensus and expired local releases it",()=>{
            var b=P(60,"B");var l=P(63,"L");var d=P(67,"D");
            check(TimerDecision.Select(now,0,P(950,"local",PotSide.South),b,l,d).Prediction?.Side==PotSide.South,"local");
            check(TimerDecision.Select(now,0,P(-1,"local"),b,l,d).Prediction?.ExpectedSpawn==now+60,"stale local");
            check(Vote(P(-1,"B"),P(1801,"L"),P(0,"D")).Prediction==null,"bad dates");
        });
    }
}
