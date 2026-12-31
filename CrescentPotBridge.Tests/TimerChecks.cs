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
            check(Vote(P(300,"D"),P(314,"L"),P(328,"B")) is {Conflict:true,Prediction.ExpectedSpawn:now+300},"chaining");
            check(Vote(P(300,"D"),P(316,"B"),null).Conflict,"16 seconds");
        });
        test("valid local beats consensus and expired local releases it",()=>{
            var b=P(60,"B");var l=P(63,"L");var d=P(67,"D");
            check(TimerDecision.Select(now,0,P(950,"local",PotSide.South),b,l,d).Prediction?.Side==PotSide.South,"local");
            check(TimerDecision.Select(now,0,P(-1,"local"),b,l,d).Prediction?.ExpectedSpawn==now+60,"stale local");
            check(Vote(P(-1,"B"),P(1801,"L"),P(0,"D")).Prediction==null,"bad dates");
        });
    }
}
