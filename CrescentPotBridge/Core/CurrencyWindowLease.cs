namespace CrescentPotBridge.Core;

// Ownership is established from the active game event, not from whether a
// selected merchandise row happened to pass our matching logic.
public sealed class CurrencyWindowLease(ulong character,uint territory,IReadOnlySet<uint> allowedEvents)
{
    public uint EventId {get;private set;}
    public ushort AddonId {get;private set;}
    public nint Address {get;private set;}
    public ushort ConfirmAddonId {get;private set;}
    public bool Capture(ulong currentCharacter,uint currentTerritory,bool purchaseIssued,uint activeEvent,ushort addonId,nint address)
    {
        if(EventId!=0 || !purchaseIssued || currentCharacter!=character || currentTerritory!=territory ||
           !allowedEvents.Contains(activeEvent) || addonId==0 || address==0)return false;
        EventId=activeEvent;AddonId=addonId;Address=address;return true;
    }
    public bool Owns(ulong currentCharacter,uint currentTerritory,uint activeEvent,ushort addonId,nint address)=>
        OwnsEvent(currentCharacter,currentTerritory,activeEvent) && addonId==AddonId && address==Address;
    public bool OwnsEvent(ulong currentCharacter,uint currentTerritory,uint activeEvent)=>
        EventId!=0 && currentCharacter==character && currentTerritory==territory && activeEvent==EventId;
    public bool CaptureConfirmation(ulong currentCharacter,uint currentTerritory,uint activeEvent,ushort confirmAddonId)
    {
        if(confirmAddonId==0 || currentCharacter!=character || currentTerritory!=territory)return false;
        if(activeEvent!=0 && (EventId!=0?activeEvent!=EventId:!allowedEvents.Contains(activeEvent)))return false;
        ConfirmAddonId=confirmAddonId;return true;
    }
    public bool OwnsConfirmation(ulong currentCharacter,uint currentTerritory,uint activeEvent,ushort confirmAddonId)=>
        ConfirmAddonId!=0 && confirmAddonId==ConfirmAddonId && currentCharacter==character && currentTerritory==territory &&
        (activeEvent==0 || (EventId!=0?activeEvent==EventId:allowedEvents.Contains(activeEvent)));
    public void ClearConfirmation()=>ConfirmAddonId=0;
}
