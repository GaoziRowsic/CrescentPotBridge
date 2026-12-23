namespace CrescentPotBridge.Core;

public enum DeathReturnDecision { Wait, RequestReturn, ConfirmReturn }
public sealed record DeathReturnView(bool Dead,bool InIsland,bool Zoning,bool Casting,
    bool DialogVisible,bool ButtonReady,string Prompt,int? AgentState,bool ReviveOwned=false);

public static class DeathReturnPolicy
{
    public static DeathReturnDecision Decide(DeathReturnView view)
    {
        if(!view.Dead || !view.InIsland || view.Zoning || view.Casting)return DeathReturnDecision.Wait;
        if(view.DialogVisible)
            return CampReturnPrompt.Matches(view.Prompt,view.ReviveOwned) && view.ButtonReady ? DeathReturnDecision.ConfirmReturn : DeathReturnDecision.Wait;
        // The 0.1.14 live session stayed dead for six minutes because AgentRevive
        // was absent or had another enum value. It is diagnostic evidence only.
        // A verified dead character may request Return without this agent gate.
        return DeathReturnDecision.RequestReturn;
    }
}
