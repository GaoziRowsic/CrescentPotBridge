using System.Text.Json;

namespace CrescentPotBridge.Core;

/// <summary>MobFarmerConfig.Enabled enables the module; actual Farmer.Running is separate runtime state.</summary>
public readonly record struct BocchiControlFlags(bool AutomationEnabled, bool FarmerModuleEnabled)
{
    public static BocchiControlFlags Read(JsonElement root)
    {
        static bool Enabled(JsonElement root, string name) => root.TryGetProperty(name,out var module) &&
            module.TryGetProperty("Enabled",out var value) && value.ValueKind == JsonValueKind.True;
        return new(Enabled(root,"AutomatorConfig"),Enabled(root,"MobFarmerConfig"));
    }
}
