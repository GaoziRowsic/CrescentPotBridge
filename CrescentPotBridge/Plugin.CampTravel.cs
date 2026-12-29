using CrescentPotBridge.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    // GeneralAction 8 is the game's island-adjusted 亚返回. Treasure returns
    // retain their original guards in Plugin.North.cs.
    public bool RequestNorthTravelReturn(out string reason)=>RequestCurrencyReturn(EntryIsland.North,out reason);

    public unsafe bool RequestCurrencyReturn(EntryIsland island,out string reason)
    {
        if(Client.TerritoryType!=(island==EntryIsland.North?AutomationEngine.NorthIsland:AutomationEngine.Island) || !FreeForAction() || Objects.LocalPlayer is not {} player ||
           player.StatusList.Any(s=>s.StatusId==1531) || Conditions[ConditionFlag.Mounted] ||
           NavigationBusy || TravelBusy)
        { reason="等待角色空闲、下坐骑且没有指引财宝";return false; }
        var actions=ActionManager.Instance();
        if(actions==null){reason="动作接口未就绪";return false;}
        var status=actions->GetActionStatus(ActionType.GeneralAction,8);
        if(status!=0){reason=$"亚返回暂不可用，动作状态={status}";return false;}
        var sent=actions->UseAction(ActionType.GeneralAction,8);
        reason=sent?"已请求亚返回，等待确认窗口及实际营地落点":"游戏未接受亚返回请求";
        WriteLog("CAMP-TRAVEL",reason);
        return sent;
    }

    public bool ConfirmNorthTravelReturn()=>Client.TerritoryType==AutomationEngine.NorthIsland && ConfirmCampCore(false);
    public bool ConfirmCurrencyReturn(EntryIsland island)=>Client.TerritoryType==(island==EntryIsland.North?AutomationEngine.NorthIsland:AutomationEngine.Island) && ConfirmCampCore(false);
    public bool RequestIslandTravelReturn(EntryIsland island,out string reason)=>RequestCurrencyReturn(island,out reason);
    public bool ConfirmIslandTravelReturn(EntryIsland island)=>ConfirmCurrencyReturn(island);
}
