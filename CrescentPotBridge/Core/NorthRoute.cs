using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed record NorthOptions(bool ReturnToCamp=true, bool UseWind=true, bool Escape=true,
    int RefinementSteps=12, bool UseNinja=false, int NinjaSet=0, int CombatSet=0,
    int HideRange=35, int ClearRange=45)
{
    public static readonly NorthOptions Default=new();
}

public readonly record struct JobState(int Set,int Job,bool Hidden);
public interface INorthActions
{
    bool Jumping { get; }
    bool NorthReady { get; }
    bool SouthReady { get; }
    bool RequestCamp();
    bool ConfirmCamp();
    JobState ReadJob();
    int GearJob(int number);
    bool Wear(int number);
    float? HideCooldownSeconds();
    bool UseHide();
}

public static class NorthRoute
{
    public static readonly Vector3 Camp=new(880,259.74f,880.06f);
    public static readonly Vector3 Current=new(-473.905f,96.862f,885.407f);
    public static Direction Sector(Vector3 p) =>
        (Direction)(((int)Math.Round(Math.Atan2(p.X-Camp.X,Camp.Z-p.Z)*4/Math.PI)+8)%8);
    public static string? Crystal(Direction side) => side switch
    {
        Direction.West=>"浮游遗迹", Direction.NorthWest=>"腐坏的街道前", Direction.North=>"沉没圣堂前", _=>null
    };
    public static bool CampDialog(string text)
    {
        var clean=string.Concat(text.Where(c=>!char.IsWhiteSpace(c)));
        return clean is "确定要回到“蜃景幻界新月岛北征之章”的开始地点吗？"
            or "确定要回到“新月岛北部”的开始地点吗？";
    }
    public static bool At(Vector3 p,Vector3 target,float radius,float height) =>
        MathF.Abs(p.Y-target.Y)<=height && Vector2.Distance(new(p.X,p.Z),new(target.X,target.Z))<=radius;
}

public sealed partial class AutomationEngine
{
    private enum NorthLeg { None, Camp, CampProbe, Crystal, Wind, WindReset, Landing, Local }
    private bool NorthRun => options.UsesDynamicTreasure && currentIsland==EntryIsland.North && reroll;
    private NorthOptions N => options.North;
    private NorthLeg leg;
    private Direction? sector;
    private Vector3 intermediate;
    private int legRequests, refinements, badCampHints, windTries, northCrystalReapproaches;
    private uint northLastHandledCrystalSeq;
    private bool northNeedReapproach, northReapproachWalkIssued;
    private double legStart, northAction, nextCampRequest, promptUntil, landedSince;
    private readonly List<Vector3> breadcrumbs=[];
    private readonly List<Vector3> localProbes=[];
    private void BeginNorth(double now)
    {
        sector=null;leg=NorthLeg.None;badCampHints=windTries=refinements=0;
        localProbes.Clear();breadcrumbs.Clear();escaping=false;promptUntil=0;
        scanAt=planAt=avoidNoticeAt=now;zones=null;
        ResetHide();
        if(N.ReturnToCamp)SetLeg(NorthLeg.Camp,now,"续罐返回北部调查队营地，核对落点后重新定位。");
    }
    private void SetLeg(NorthLeg step,double now,string note)
    {
        StopOwnNavigation();ResetMountWait();leg=step;legStart=now;legRequests=0;
        northCrystalReapproaches=0;northNeedReapproach=northReapproachWalkIssued=false;
        northLastHandledCrystalSeq=host.ReadIslandCrystalState().Sequence;
        crystalRequestTarget = null;
        landedSince=-1;northAction=planAt=now;promptUntil=0;
        TreasureDetail=note;Change(Phase.SearchingCandidates,now,note);
    }
    private void NorthProbe(double now,string note,bool camp=false)
    {
        arrivedCandidate=null;
        StopOwnNavigation();leg=camp?NorthLeg.CampProbe:NorthLeg.None;
        nextAction=Math.Max(now+1,dynamicLastUse+6);carrotAttempts=0;
        Change(Phase.Probe,now,note);
    }
    private bool CampHint(double now,TreasureHint hint)
    {
        if(leg!=NorthLeg.CampProbe)return false;
        if(!NorthRoute.At(dynamicProbeOrigin,NorthRoute.Camp,48,10) ||
            NorthRoute.Crystal(hint.Direction) is not {} name || hint.Distance!=DistanceBand.VeryFar ||
            !dynamicSearch!.Candidates.Any(p=>NorthRoute.Sector(p)==hint.Direction))
        {
            if(++badCampHints<2)
                NorthProbe(now,"营地方向与保留点位不符，复核一次。",true);
            else NorthProbe(now,"未确认分区，保留候选，改从实际位置按原方向和距离探测。");
            return true;
        }
        sector=hint.Direction;dynamicSearch.RestrictTo(hint.Direction);
        intermediate=PotZones.Aetherytes[name];breadcrumbs.Clear();
        SetLeg(NorthLeg.Crystal,now,$"营地提示{Routes.DirectionName(hint.Direction)}，保留{dynamicSearch.Count}个原有续罐点，前往{name}。");
        return true;
    }
    private void TickNorthLeg(double now)
    {
        if(!DynamicReady(now,moving:true) || game.InCombat)return;
        if(now<northAction)return;
        if(leg is NorthLeg.Wind or NorthLeg.WindReset or NorthLeg.Local && !SafeReadTravelState().IsIdle)return;
        var p=game.Position;
        switch(leg)
        {
            case NorthLeg.Camp:
                var campTravel=SafeReadTravelState();
                if(NorthRoute.At(p,NorthRoute.Camp,48,10) && campTravel.IsIdle)
                {
                    breadcrumbs.Clear();
                    NorthProbe(now,"已核对北部调查队营地，使用圣灵药确定续罐区域。",true);
                    return;
                }
                if(now-legStart>=40)
                {
                    NorthProbe(now,$"未确认返回营地或等待旅行空闲超时（{DescribeTravelState(campTravel)}），不再重复返回，改从实际位置定位。");return;
                }
                if(campTravel.IsIdle && !NorthRoute.At(p,NorthRoute.Camp,48,10) && now<promptUntil)
                {
                    if(host.ConfirmCamp())promptUntil=0;
                    return;
                }
                if(legRequests>0 && now<nextCampRequest || legRequests>=2 || host.NavigationBusy || !campTravel.IsIdle)return;
                if(game.Mounted){host.Dismount();northAction=now+2;return;}
                if(!host.NorthReady)return;
                legRequests++;
                var accepted=host.RequestCamp();
                if(accepted)promptUntil=now+7;
                nextCampRequest=now+16;
                host.Notify($"续罐返回营地请求 {legRequests}/2，受理={accepted}，等待实际抵达。");
                return;
            case NorthLeg.Crystal:
                var crystalName=NorthRoute.Crystal(sector!.Value)!;
                var travel=SafeReadTravelState();
                var hasTarget=IslandCrystals.TryFindTarget(NorthIsland,crystalName,out var targetCrystal);
                if((hasTarget ? IslandCrystals.AtCrystalLanding(p,targetCrystal,32,12) : NorthRoute.At(p,intermediate,32,12)) && travel.IsIdle)
                {
                    ClearIslandCrystalWait("已确认北岛水晶落点");
                    breadcrumbs.Clear();
                    if(sector==Direction.West && N.UseWind)
                    {
                        intermediate=NorthRoute.Current;
                        SetLeg(NorthLeg.Wind,now,"已抵达浮游遗迹，前往风脉并等待上层落地。");
                    }
                    else NorthProbe(now,"已确认水晶落点，重新探测本区候选。");
                    return;
                }
                if(now-legStart>42)
                {
                    ClearIslandCrystalWait($"北岛续罐前往{crystalName}超时");
                    var diag=CrystalForLeg(crystalName).Detail;
                    NorthProbe(now,$"水晶传送未实际抵达或等待旅行空闲超时（{DescribeTravelState(travel)}），停止重复传送，保留该分区等待空闲后从实际位置探测"+(diag.Length>0?"（"+diag+"）":"")+"。");return;
                }
                if(!IslandCrystals.InCampArea(NorthIsland,p,55,12) || !travel.IsIdle)return;
                var northCrystalState=CrystalForLeg(crystalName);
                if(northCrystalState.Active)return;
                if(legRequests>0 && northCrystalState.Sequence!=0 && northCrystalState.Sequence!=northLastHandledCrystalSeq)
                {
                    northLastHandledCrystalSeq=northCrystalState.Sequence;
                    if(northCrystalState.LastFailure==CrystalFailureKind.DestinationBlocked)
                    {
                        ClearIslandCrystalWait($"北岛续罐目标水晶{crystalName}不可用");
                        NorthProbe(now,$"目标水晶{crystalName}不可用（{northCrystalState.Detail}），保留该分区从实际位置探测。");
                        return;
                    }
                    if(!northCrystalState.Submitted &&
                       northCrystalState.LastFailure is CrystalFailureKind.TooFar or CrystalFailureKind.MenuTimeout &&
                       legRequests<2 && northCrystalReapproaches<2)
                    {
                        northCrystalReapproaches++;
                        northNeedReapproach=true;
                        northReapproachWalkIssued=false;
                        northAction=now+0.5;
                        host.Notify($"北岛续罐第{legRequests}次交互未打开有效菜单（{northCrystalState.LastFailure}），重新靠近（补近{northCrystalReapproaches}/2）。");
                    }
                }
                var northProbe=host.ProbeIslandCrystal(NorthIsland,p);
                if(northNeedReapproach && northReapproachWalkIssued && !host.NavigationBusy && northProbe.CanInteract)
                    northNeedReapproach=false;
                if(!northProbe.CanInteract || northNeedReapproach)
                {
                    var approach=ComputeCrystalApproachTarget(p,IslandCrystals.NorthCamp,northProbe,northCrystalReapproaches);
                    if((legRequests==0 || northNeedReapproach))
                    {
                        northReapproachWalkIssued=true;
                        if(!GuardedMove(now,approach,precise:true))
                        {ResetSafeRoute();northAction=now+3;}
                    }
                    return;
                }
                if(planId!=0 || ownsNavigation)
                {
                    host.Notify($"北岛续罐已进入魔路允许交互距离，停止本助手导航（{FormatCrystalProbeLog(northProbe,IslandCrystals.NorthCamp)}）。");
                    StopOwnNavigation();
                }
                if(host.NavigationBusy)return;
                var verifiedNorthProbe=host.ProbeIslandCrystal(NorthIsland,p);
                if(!verifiedNorthProbe.CanInteract)
                {
                    northNeedReapproach=true;
                    northReapproachWalkIssued=false;
                    northAction=now+0.5;
                    return;
                }
                if(northCrystalState.Submitted)return;
                if(game.Mounted){host.Dismount();northAction=now+2;return;}
                if(legRequests>=2 || legRequests>0 && now-legStart<16 || !host.NorthReady)return;
                var sent=DispatchCrystal(crystalName);
                northAction=now+1;legRequests++;
                host.Notify($"北岛续罐传送至{crystalName}，请求{legRequests}/2，派发={sent}，等待实际抵达。");
                // The action gap is independent of how long the walk to the crystal took.
                if(legRequests==1)legStart=now;
                return;
            case NorthLeg.WindReset:
                if(NorthRoute.At(p,intermediate,1.6f,3) || now-legStart>12 || !GuardedMove(now,intermediate,precise:true))
                {
                    intermediate=NorthRoute.Current;
                    SetLeg(NorthLeg.Wind,now,"再次接近风脉触发点。");
                }
                return;
            case NorthLeg.Wind:
                if(host.Jumping && NorthRoute.At(p,NorthRoute.Current,12,30) || NorthRoute.At(p,NorthRoute.Current,1,4) || OnUpperLevel(p))
                {
                    SetLeg(NorthLeg.Landing,now,"停止行走，等待风脉落地并确认高度。");return;
                }
                if(now-legStart>90 || !GuardedMove(now,intermediate,precise:true))WindRetry(now);
                return;
            case NorthLeg.Landing:
                if(!host.Jumping && OnUpperLevel(p))
                {
                    if(landedSince<0)landedSince=now;
                    if(now-landedSince>=1)
                    {breadcrumbs.Clear();NorthProbe(now,"已核对上层落点，从高台重新探测西侧候选。");}
                    return;
                }
                landedSince=-1;
                if(now-legStart>15)WindRetry(now);
                return;
            case NorthLeg.Local:
                if(NorthRoute.At(p,intermediate,1.6f,3) && ClearAt(p,now))
                {NorthProbe(now,"已抵达局部探测点，使用圣灵药。");return;}
                if(now-legStart>25 || !GuardedMove(now,intermediate,precise:true))
                {leg=NorthLeg.None;StopOwnNavigation();BeginDynamicMove(now);}
                return;
        }
    }
    private static bool OnUpperLevel(Vector3 p)=>p.Y is >=145 and <=175 && p.X< -350 && p.Z>530;
    private void WindRetry(double now)
    {
        if(++windTries>=2)
        {
            NorthProbe(now,"未确认风脉落地，按实际位置继续探测，不假定已上高台。");return;
        }
        // Step out of the trigger first if the previous path ended on its edge.
        if(NorthRoute.At(game.Position,NorthRoute.Current,3,4) &&
            ProjectSafeGround(NorthRoute.Current-Vector3.UnitZ*5) is {} reset &&
            NorthRoute.At(reset,NorthRoute.Current,8,4) &&
            !NorthRoute.At(reset,NorthRoute.Current,3,4))
        {
            intermediate=reset;
            SetLeg(NorthLeg.WindReset,now,"风脉尚未通过，先退出触发范围。");
        }
        else SetLeg(NorthLeg.Wind,now,"风脉尚未通过，重新接近触发点。");
        northAction=now+3;
    }

    private bool Refine(double now,TreasureHint hint)
    {
        if(refinements>=N.RefinementSteps || !host.NavigationReady() ||
            hint.Distance is not (DistanceBand.Close or DistanceBand.Near) ||
            !NorthRoute.At(game.Position,dynamicProbeOrigin,3,4))return false;
        var close=hint.Distance==DistanceBand.Close;
        if(!close && dynamicSearch!.Count>1 && dynamicSearch.Target==null)return false;
        var origin=dynamicProbeOrigin;var heading=(int)hint.Direction*MathF.PI/4;
        var dir=new Vector3(MathF.Sin(heading),0,-MathF.Cos(heading));
        var step=close?8f:20f;
        if(localProbes.Any(q=>NorthRoute.At(q,origin,5,4)))step*=.5f;
        localProbes.Add(origin);
        foreach(var scale in new[]{1f,.75f,.5f,.25f})
        foreach(var turn in new[]{0f,.45f,-.45f})
        {
            var delta=new Vector3(MathF.Sin(heading+turn),0,-MathF.Cos(heading+turn))*step*scale;
            if(ProjectSafeGround(origin+delta) is not {} to || !Routes.Finite(to) ||
               MathF.Abs(to.Y-origin.Y)>4 || Vector3.Dot(to-origin,dir)<2.5f ||
               Vector3.Distance(origin+delta,to)>4 ||
               localProbes.Any(q=>NorthRoute.At(q,to,2.5f,4)))continue;
            intermediate=to;refinements++;
            SetLeg(NorthLeg.Local,now,$"北岛续罐局部搜索 {refinements}/{N.RefinementSteps}，按{Routes.DirectionName(hint.Direction)}提示短距离接近。");
            return true;
        }
        return false;
    }
}
