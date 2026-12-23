using System.Numerics;

namespace CrescentPotBridge.Core;

public sealed partial class AutomationEngine
{
    private enum NorthPotLeg { Return, Approach, Crystal }
    private NorthPotLeg northPotLeg;
    private double northPotLegAt,northPotNext,northPotPromptUntil,northPotProgressAt;
    private int northPotReturns,northPotWalks;
    private Vector3 northPotProgress;

    private void ResetNorthPotTravel(double now)
    {
        northPotLeg=NorthPotLeg.Return;
        northPotLegAt=northPotNext=northPotProgressAt=now;
        northPotPromptUntil=0;northPotReturns=northPotWalks=0;
        northPotProgress=game.Position;
    }

    private void NorthPotStep(NorthPotLeg leg,double now,string detail)
    {
        northPotLeg=leg;northPotLegAt=now;northPotNext=now+1;
        northPotPromptUntil=0;northPotProgressAt=now;northPotProgress=game.Position;
        Detail=detail;host.Notify(detail);
    }

    private void FailNorthPotTravel(double now,string reason)
    {
        StopOwnNavigation();CancelOwnedTravel();forcedVisitRecovery=true;
        Fault(now,"北岛营地传送失败，"+reason+"；等待空闲后恢复重进。");
    }

    private void TickNorthPotTravel(double now)
    {
        // This route is for travelling to a FATE between treasure rounds.
        // Neither a pending return confirmation nor a crystal request may
        // interrupt treasure that appeared after this trip was scheduled.
        if(game.HasTreasureStatus || game.InCombat || game.Casting)
        {
            StopOwnNavigation();potTeleportReadySince=-1;
            if(game.HasTreasureStatus)
            {
                northPotPromptUntil=0;
                CancelOwnedTravel();
            }
            Detail=game.HasTreasureStatus?"检测到指引财宝，暂停亚返回及水晶传送，保留当前寻宝。":"等待战斗或施法结束后继续北岛营地传送。";
            return;
        }
        if(Vector3.Distance(game.Position,PotZones.Aetherytes[teleport])<=35 ||
           Vector3.Distance(game.Position,Zone.Center(Side))<=8)
        {
            StopOwnNavigation();
            if(host.TravelBusy)return;
            ownsTravel=false;
            Change(Phase.WaitingFate,now,"已核对北岛目标水晶或罐子附近落点，继续前往任务。");return;
        }
        if(!host.CheckCombatOwnership(out _) || waitingBattleStop && !host.BattleStopConfirmed)return;
        if(now-islandArrivalAt<6)return;

        switch(northPotLeg)
        {
            case NorthPotLeg.Return:
                if(NorthRoute.At(game.Position,NorthRoute.Camp,48,10))
                {
                    NorthPotStep(NorthPotLeg.Approach,now,"已确认位于北岛营地，靠近营地主水晶后再传送。");return;
                }
                if(now-northPotLegAt>=40)
                {FailNorthPotTravel(now,"未确认亚返回抵达营地");return;}
                if(now<northPotPromptUntil)
                {
                    if(host.ConfirmNorthTravelReturn())northPotPromptUntil=0;
                    return;
                }
                if(now<northPotNext || host.NavigationBusy || host.TravelBusy)return;
                if(game.Mounted){host.Dismount();northPotNext=now+2;return;}
                if(!host.NorthReady || northPotReturns>=2)return;
                northPotReturns++;northPotNext=now+16;
                var sent=host.RequestNorthTravelReturn(out var reason);
                if(sent)northPotPromptUntil=now+7;
                Detail=$"北岛赶路亚返回 {northPotReturns}/2，受理={sent}；{reason}。";
                host.Notify(Detail);return;

            case NorthPotLeg.Approach:
                if(now-northPotLegAt>=45)
                {FailNorthPotTravel(now,"未能实际接近营地主水晶");return;}
                if(NorthRoute.At(game.Position,NorthRoute.Camp,4.4f,4))
                {
                    StopOwnNavigation();
                    if(host.NavigationBusy || host.TravelBusy)return;
                    if(now<northPotNext)return;
                    if(game.Mounted){host.Dismount();northPotNext=now+2;return;}
                    NorthPotStep(NorthPotLeg.Crystal,now,$"已接近北岛营地主水晶，准备交互并传送至{teleport}。");return;
                }
                if(Vector3.Distance(game.Position,northPotProgress)>1)
                {northPotProgress=game.Position;northPotProgressAt=now;}
                if(host.NavigationBusy)
                {
                    if(ownsNavigation && now-northPotProgressAt>=12)
                    {StopOwnNavigation();northPotNext=now+1;}
                    return;
                }
                if(host.TravelBusy || now<northPotNext)return;
                if(game.Mounted){host.Dismount();northPotNext=now+2;return;}
                if(!host.NavigationReady(Navigator.Vnavmesh))return;
                if(northPotWalks>=3)
                {FailNorthPotTravel(now,"三次导航后仍未到主水晶交互范围");return;}
                var outward=game.Position-NorthRoute.Camp;outward.Y=0;
                var approach=NorthRoute.Camp+(outward.LengthSquared()>1?Vector3.Normalize(outward):Vector3.UnitX)*3.4f;
                navigator=Navigator.Vnavmesh;northPotWalks++;
                northPotNext=now+10;northPotProgressAt=now;northPotProgress=game.Position;
                ownsNavigation=host.Navigate(approach,navigator);
                Detail=$"北岛营地主水晶接近 {northPotWalks}/3，受理={ownsNavigation}，实际进入交互范围后再传送。";
                host.Notify(Detail);return;

            case NorthPotLeg.Crystal:
                if(now-northPotLegAt>=50)
                {FailNorthPotTravel(now,$"主水晶传送至{teleport}后仍未实际抵达");return;}
                if(host.NavigationBusy || host.TravelBusy || now<northPotNext)return;
                if(game.Mounted){host.Dismount();northPotNext=now+2;return;}
                if(!NorthRoute.At(game.Position,NorthRoute.Camp,4.5f,4))
                {
                    NorthPotStep(NorthPotLeg.Approach,now,"角色尚未传送抵达目标且离开了主水晶交互范围，重新接近后核实。");return;
                }
                if(!host.CanIslandTeleport(out var blocked))
                {Detail="等待北岛主水晶传送条件，"+blocked;return;}
                if(potTeleportAttempts>=3)
                {FailNorthPotTravel(now,$"三次主水晶请求后仍未抵达{teleport}");return;}
                potTeleportAttempts++;northPotNext=now+15;
                var place=teleport switch {"沉没圣堂前"=>5572u,"浮游遗迹"=>5573u,"腐坏的街道前"=>5574u,_=>0u};
                var accepted=place!=0 && host.TryCampCrystal(place);
                var provider="Lifestream";
                if(accepted)ownsTravel=true;
                else if(!host.TravelBusy && !host.NavigationBusy)
                {
                    provider="DR";
                    accepted=host.SendCommand("/pdr ptp "+teleport);
                }
                Detail=$"北岛主水晶传送 {potTeleportAttempts}/3，目标{teleport}，{provider}派发={accepted}，等待实际落点。";
                host.Notify(Detail);return;
        }
    }
}
