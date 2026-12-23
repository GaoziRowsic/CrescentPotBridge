namespace CrescentPotBridge.Core;

public static class SouthRoute
{
    public const string Camp="调查队营地", Cave="水晶洞窟";
    public static bool CampDialog(string text) =>
        string.Concat(text.Where(c=>!char.IsWhiteSpace(c))) is
            "确定要回到“蜃景幻界新月岛南征之章”的开始地点吗？" or "确定要回到“新月岛南部”的开始地点吗？";
    public static string? Crystal(Direction direction)=>direction switch
    {
        Direction.NorthWest=>"放浪神圣域遗迹",
        Direction.South or Direction.SouthWest=>"石塔水沼",
        _=>null
    };
}

public sealed partial class AutomationEngine
{
    private enum SouthLeg { None, Return, Cave, CaveProbe, Region }
    private SouthLeg southLeg;
    private string southCrystal="";
    private double southStart,southNext,southPrompt;
    private int southAttempts;
    private bool SouthRun=>Dynamic && reroll && currentIsland==EntryIsland.South && options.SouthReturnToCamp;

    private void BeginSouth(double now)=>SouthTravel(now,SouthLeg.Return,SouthRoute.Camp);

    private void SouthTravel(double now,SouthLeg stage,string crystal)
    {
        StopOwnNavigation();
        southLeg=stage;southCrystal=crystal;southAttempts=0;southStart=now;southNext=now+1;southPrompt=0;
        TreasureDetail=$"南岛续罐前往{crystal}，核实位置后继续。";
        Change(Phase.SearchingCandidates,now,TreasureDetail);
    }
    private void SouthProbe(double now,bool cave,string message)
    {
        southLeg=cave?SouthLeg.CaveProbe:SouthLeg.None;
        nextAction=Math.Max(now+1,dynamicLastUse+6);carrotAttempts=0;
        TreasureDetail=message;
        Change(Phase.Probe,now,message);
    }
    private void TickSouthLeg(double now)
    {
        if(!DynamicReady(now))return;
        bool camp=southLeg==SouthLeg.Return;
        if((camp || southLeg==SouthLeg.Cave) && NorthRoute.At(game.Position,Routes.Aetherytes[SouthRoute.Cave],32,12))
        {SouthProbe(now,true,"已到水晶洞窟，使用圣灵药确定南岛续罐区域。");return;}
        if(NorthRoute.At(game.Position,Routes.Aetherytes[southCrystal],camp?45:32,12))
        {
            if(camp)SouthTravel(now,SouthLeg.Cave,SouthRoute.Cave);
            else SouthProbe(now,false,$"已核对{southCrystal}落点，从实际位置复测。");
            return;
        }
        if(now<southPrompt)
        {
            if(host.ConfirmCamp())southPrompt=0;
            return;
        }
        if(host.TravelBusy || host.NavigationBusy || now<southNext)return;
        if(now-southStart>=40)
        {
            if(southLeg==SouthLeg.Region)
            {
                southLeg=SouthLeg.None;
                host.Notify("区域传送未抵达，保留已筛选候选，从实际位置导航。");
                BeginDynamicMove(now);
            }
            else SouthProbe(now,false,$"未确认抵达{southCrystal}，从实际位置定位。");
            return;
        }
        if(southAttempts>=2)return;
        if(game.Mounted){host.Dismount();southNext=now+2;return;}
        if(!host.SouthReady)return;
        southAttempts++;southNext=now+16;
        bool sent=camp?host.RequestCamp():host.SendCommand("/pdr ptp "+southCrystal);
        if(camp && sent)southPrompt=now+7;
        host.Notify($"南岛续罐 {southCrystal} 请求 {southAttempts}/2，派发={sent}，等待落点。");
    }
    private bool SouthHint(double now,TreasureHint hint)
    {
        if(southLeg!=SouthLeg.CaveProbe)return false;
        southLeg=SouthLeg.None;
        if(!NorthRoute.At(dynamicProbeOrigin,Routes.Aetherytes[SouthRoute.Cave],32,12) ||
           SouthRoute.Crystal(hint.Direction) is not {} crystal)return false;
        SouthTravel(now,SouthLeg.Region,crystal);
        return true;
    }
}
