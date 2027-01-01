namespace CrescentPotBridge.Core;

public static class PotReward
{
    // A receipt names the player, not the source object. Island coins are
    // corroborating evidence, never a prerequisite (wallet may be capped).
    public static bool IsIslandCoin(uint territory,string text) =>
        CurrencyProfile.All.Any(c=>c.Territory==territory && text.Contains(c.Name,StringComparison.Ordinal));

    // Game-generated system/loot channels only; ordinary chat and echoes cannot
    // acknowledge a chest. Named receipts must refer to the local character.
    public static bool IsSelfReward(ushort channel,byte source,byte target,string text,string localName)
    {
        if(channel is not (0x39 or 0x3E) || !text.Contains("获得了",StringComparison.Ordinal))return false;
        if(source is 2 or 3 or 4 || target is 2 or 3 or 4)return false;
        return source==1 || target==1 || text.StartsWith("获得了",StringComparison.Ordinal) ||
            localName.Length>0 && text.StartsWith(localName+"获得了",StringComparison.Ordinal);
    }
}
public sealed partial class AutomationEngine
{
    private int mountRequests;
    private double mountWaitUntil;
    private bool bypassMount;
    private void ResetMountWait(){mountRequests=0;mountWaitUntil=-1;bypassMount=false;}
    private bool PrepareMovementMount(double now,float distance)
    {
        if(!options.UseMount || distance<=25 || bypassMount || hidden)return true;
        if(game.Mounted)
        {
            if(mountRequests>0){host.Notify("已确认实际骑乘状态，开始导航。");mountRequests=0;}
            return true;
        }
        if(now<mountWaitUntil)return false;
        if(NorthRun && host.ReadJob() is {Job:30,Hidden:true})return true;
        if(mountRequests>=3)
        {
            bypassMount=true;host.Notify("三次坐骑请求后仍未确认骑乘，本段改为步行，插件继续运行。");return true;
        }
        StopOwnNavigation();
        mountRequests++;
        if(host.TryMount())
        {
            mountWaitUntil=now+5;
            host.Notify($"正在召唤坐骑（{mountRequests}/3），等待实际骑乘，不在召唤时发起导航。");
            return false;
        }
        // A rejected request did not start a mount cast. Preserve the old walking
        // fallback while logging why this segment could not mount.
        bypassMount=true;
        host.Notify("游戏未接受坐骑请求，本段步行；可在MOUNT日志查看动作状态。");
        return true;
    }
}
