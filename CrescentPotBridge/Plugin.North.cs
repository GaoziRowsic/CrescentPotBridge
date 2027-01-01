using CrescentPotBridge.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    public bool Jumping => Conditions[ConditionFlag.Jumping61] || Conditions[ConditionFlag.Jumping];
    private unsafe bool FreeForAction()
    {
        var actions=ActionManager.Instance();
        var dialog=GameGui.GetAddonByName<AddonSelectYesno>("SelectYesno",1);
        return Client.IsLoggedIn && Player.IsLoaded && Objects.LocalPlayer is {CurrentHp:>0,IsCasting:false,IsTargetable:true}
            && !Jumping && !Conditions[ConditionFlag.InCombat] && !Conditions[ConditionFlag.BetweenAreas]
            && !Conditions[ConditionFlag.BetweenAreas51] && (dialog==null || !dialog->AtkUnitBase.IsVisible)
            && actions!=null && actions->AnimationLock<=0;
    }
    public bool SouthReady => Client.TerritoryType==AutomationEngine.Island && FreeForAction();
    public bool NorthReady => Client.TerritoryType==AutomationEngine.NorthIsland && FreeForAction();
    private unsafe bool NorthAction(ActionType type,uint id)
    {
        if(!(NorthReady || (type==ActionType.GeneralAction && id==8 && SouthReady)) || Conditions[ConditionFlag.Mounted] ||
           Objects.LocalPlayer?.StatusList.Any(s=>s.StatusId==1531)!=true)return false;
        var actions=ActionManager.Instance();
        return actions!=null && actions->GetActionStatus(type,id)==0 && actions->UseAction(type,id);
    }
    public bool RequestCamp()=>NorthAction(ActionType.GeneralAction,8);
    public bool ConfirmCamp()=>ConfirmCampCore(true);
    private unsafe bool ConfirmCampCore(bool requireTreasure)
    {
        if(!AutomationEngine.IsIsland(Client.TerritoryType) || Conditions[ConditionFlag.InCombat] ||
            Objects.LocalPlayer is not {} player ||
            player.StatusList.Any(s=>s.StatusId==1531)!=requireTreasure)return false;
        var a=GameGui.GetAddonByName<AddonSelectYesno>("SelectYesno",1);
        if(a==null || !a->AtkUnitBase.IsVisible || a->YesButton==null ||
            !a->YesButton->IsEnabled || a->YesButton->AtkResNode==null || !a->YesButton->AtkResNode->IsVisible())return false;
        var prompt=a->PromptText==null?"":a->PromptText->NodeText.ToString();
        if(string.IsNullOrWhiteSpace(prompt) && a->AtkUnitBase.AtkValuesCount>0 &&
            a->AtkUnitBase.AtkValues[0].Type==FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String)
            prompt=a->AtkUnitBase.AtkValues[0].String.ToString();
        if(!(Client.TerritoryType==AutomationEngine.Island ? SouthRoute.CampDialog(prompt) : NorthRoute.CampDialog(prompt)))return false;
        a->AtkUnitBase.FireCallbackInt(0);
        return true;
    }
    public unsafe JobState ReadJob()
    {
        if(!Client.IsLoggedIn || !Player.IsLoaded || Objects.LocalPlayer is not {} player)return default;
        var gear=RaptureGearsetModule.Instance();
        return new(gear==null?0:gear->CurrentGearsetIndex+1,(int)Player.ClassJob.RowId,player.StatusList.Any(s=>s.StatusId==614));
    }
    public unsafe int GearJob(int number)
    {
        if(number is <1 or >100 || !Client.IsLoggedIn || !Player.IsLoaded)return 0;
        var gear=RaptureGearsetModule.Instance();
        if(gear==null || !gear->IsValidGearset(number-1))return 0;
        var set=gear->GetGearset(number-1);
        return set==null?0:set->ClassJob;
    }
    public unsafe bool Wear(int number)
    {
        if(!FreeForAction() || Conditions[ConditionFlag.Mounted] || GearJob(number)==0)return false;
        return RaptureGearsetModule.Instance()->EquipGearset(number-1,0)>=0;
    }
    public unsafe float? HideCooldownSeconds()
    {
        if (!Client.IsLoggedIn || !Player.IsLoaded || Client.TerritoryType!=AutomationEngine.NorthIsland ||
            Player.ClassJob.RowId!=30 || Objects.LocalPlayer==null) return null;
        var actions=ActionManager.Instance();
        if(actions==null)return null;
        const uint hide=2245;
        if(!actions->IsRecastTimerActive(ActionType.Action,hide))return 0;
        var total=actions->GetRecastTime(ActionType.Action,hide);
        var elapsed=actions->GetRecastTimeElapsed(ActionType.Action,hide);
        return float.IsFinite(total) && total>0 && float.IsFinite(elapsed) && elapsed>=0
            ? Math.Max(.05f,total-elapsed) : null;
    }
    public bool UseHide()=>ReadJob() is {Job:30,Hidden:false} && NorthAction(ActionType.Action,2245);
}
