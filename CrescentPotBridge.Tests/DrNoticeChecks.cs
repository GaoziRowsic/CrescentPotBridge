using CrescentPotBridge.Core;

static class DrNoticeChecks
{
    public static void Run(Action<string,Action> test,Action<bool,string> check)
    {
        var local=new DateTimeOffset(2026,12,31,23,54,30,TimeSpan.FromHours(8));
        long now=local.ToUnixTimeSeconds(),eta=now+870;
        var island=new IslandIdentity(1346,95);
        const string line="当前副本区将在00:09刷新魔法罐（上）。";
        var absent=DrTimerSample.Missing("none");
        DrPotNotice NewNotice(uint id=95)
        {
            var buffer=new DrPotNotice();
            buffer.Receive(island with{Id=id},1,"",line,local);
            return buffer;
        }
        test("DR chat reads local wall clock across midnight, month and year",()=>{
            var parsed=DrPotNotice.Parse(1,"",line,local);
            check(parsed is {Side:PotSide.North,Alive:false} && parsed.ExpectedSpawn==eta,"wrong ETA");
            var later=DrPotNotice.Parse(57,"", "[DR] 当前副本区将在 00：09 刷新魔法罐 (下)！",local);
            check(later?.Side==PotSide.South && later.ExpectedSpawn==eta,"lower");
            var sameDay=DrPotNotice.Parse(3,"DR",line,local.AddMinutes(10));
            check(sameDay?.ExpectedSpawn==eta,"same day");
        });
        test("DR chat rejects player channels, senders and unrelated or invalid text",()=>{
            foreach(var channel in new ushort[]{10,11,12,13,14,15,24})
                check(DrPotNotice.Parse(channel,"",line,local)==null,"player channel");
            check(DrPotNotice.Parse(57,"player",line,local)==null,"sender");
            foreach(var invalid in new[]{line+" other","quote: "+line,line.Replace("上","北岛"),line.Replace("00:09","24:09"),
                line.Replace("00:09","00:69"),line.Replace("00:09","23:53"),line.Replace("00:09","00:25"),line.Replace("（上）","")})
                check(DrPotNotice.Parse(1,"",invalid,local)==null,"unexpected match");
        });
        test("DR notification before island ID binds only after current visit is confirmed",()=>{
            var buffer=NewNotice(0);
            check(buffer.Combine(island with{Id=0},now+1,absent).Prediction==null,"unconfirmed");
            check(buffer.Combine(island,now+12,absent).Prediction?.ExpectedSpawn==eta,"early message lost");
            check(buffer.Combine(island,now+60,absent).Prediction?.ExpectedSpawn==eta,"binding expired");
            check(NewNotice(0).Combine(island,now+46,absent).Prediction==null,"late binding");
        });
        test("DR notices expire and never cross visits, territory or an active FATE",()=>{
            foreach(var other in new[]{island with{Id=97},island with{Territory=1252}}){
                var visit=NewNotice();
                check(visit.Combine(other,now+2,absent).Prediction==null,"foreign");
                check(visit.Combine(island,now+3,absent).Prediction==null,"stale");
            }
            var f=NewNotice();f.Observe(1346,95,true);
            check(f.Combine(island,now+1,absent).Prediction==null,"FATE");
            var leave=NewNotice();leave.Clear();
            check(leave.Combine(island,now+2,absent).Prediction==null,"left");
            check(NewNotice().Combine(island,eta,absent).Prediction==null,"expired");
        });
        test("DR chat alone supplies a single prediction, independent of assistant chat output",()=>{
            var notice=NewNotice();
            var fallback=notice.Combine(island,now,DrPotTimer.Display(island,now,"14:33",null));
            check(fallback.Prediction?.ExpectedSpawn==eta && fallback.Detail.Contains("聊天通知"),"chat fallback");
            var decision=TimerDecision.Select(now,0,null,null,null,fallback.Prediction);
            check(decision.Prediction?.Side==PotSide.North && !decision.Conflict,"no prediction");
            check(notice.Combine(island,now,DrPotTimer.Display(island,now,"10:00",null)).Prediction==null,"time-only conflict");
        });
        test("DR notice survives a frozen display and missing internal record",()=>{
            var buffer=NewNotice();
            var filter=new DrTimerFilter();
            foreach(var step in new[]{0,2,4})
            {
                var display=DrPotTimer.Display(island,now+step,"（上） 14:31",null);
                var merged=buffer.Combine(island,now+step,display.WithStatus("no record"));
                check(filter.Observe(island,now+step,merged).Prediction?.ExpectedSpawn==eta,"frozen label blocked notice");
            }
        });
        test("stable DR bar refines minute notice after two polls without another vote",()=>{
            var buffer=NewNotice();
            DrTimerSample Read(int tick,string text)=>buffer.Combine(island,now+tick,DrPotTimer.Display(island,now+tick,text,null));
            check(Read(0,"（上） 14:37").Prediction?.ExpectedSpawn==eta,"initial notice");
            check(Read(2,"（上） 14:35").Prediction?.ExpectedSpawn==eta+7,"seconds lost");
            check(Read(4,"（下） 14:33").Prediction==null,"direction conflict");
        });
        test("DR chat supplements precise data, counts once and respects conflicts and disabled state",()=>{
            var notice=NewNotice();
            DrTimerSample Sample(PotSide s,int shift)=>new(new(s,false,eta+shift,"DR"),"snapshot");
            var precise=notice.Combine(island,now,Sample(PotSide.North,7));
            check(precise.Prediction?.ExpectedSpawn==eta+7,"lost precision");
            check(TimerDecision.Select(now,0,null,new(PotSide.South,false,eta,"B"),null,precise.Prediction).Conflict,"double vote");
            check(notice.Combine(island,now,Sample(PotSide.South,0)).Prediction==null,"side mismatch");
            check(notice.Combine(island,now,Sample(PotSide.North,61)).Prediction==null,"drift");
            check(notice.Combine(island,now,DrTimerSample.Blocked("disabled")).Prediction==null,"disabled");
        });
    }
}