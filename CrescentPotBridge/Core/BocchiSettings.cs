using System.Text.Json;

namespace CrescentPotBridge.Core;

public static class BocchiSettings
{
    public static bool Validate(JsonElement root, TreasureController controller, out string error, EntryIsland island = EntryIsland.South)
    {
        if (!root.TryGetProperty("AutomatorConfig", out var config))
        { error = "Bocchi配置结构未适配。"; return false; }
        bool On(string name) => config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        if (controller == TreasureController.Bocchi && (!On("FarmPotChests") || !On("FarmRerollPotChests")))
        { error = "Bocchi寻宝模式请开启“自动开罐后宝箱”和“搜索二次机会点位”，由Bocchi连续处理首次宝箱及触发后的续罐。"; return false; }
        if (controller == TreasureController.Dynamic && (On("FarmPotChests") || On("FarmRerollPotChests")))
        { error = "助手自主寻宝模式请在Bocchi关闭“自动开罐后宝箱”和“搜索二次机会点位”，由助手接管首箱及续罐。"; return false; }
        if (controller == TreasureController.Assistant && On("FarmPotChests"))
        { error = "助手旧路线模式请关闭Bocchi“自动开罐后宝箱”，或将寻宝执行者改为Bocchi。"; return false; }
        if (On("EnableAutomaticTreasureHunt") || On("AutoRotateInstance"))
        { error = "请关闭Bocchi“活动间隙自动寻宝”和“自动副本轮换”，避免普通宝箱与进退岛流程抢占本轮任务。"; return false; }
        if (!On("DoFates") || !On("PreferPotFates"))
        { error = "请在Bocchi开启FATE及“魔法罐优先”。"; return false; }
        if (island == EntryIsland.North && (!On("DoNorthHornFate2072") || !On("DoNorthHornFate2073")))
        { error = "请在Bocchi的北岛FATE设置开启“被欺负的魔法罐”(2072)与“被吹飞的魔法罐”(2073)，否则到位后可能不参战。"; return false; }
        error = ""; return true;
    }
}
