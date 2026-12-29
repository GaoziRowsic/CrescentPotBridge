namespace CrescentPotBridge.Core;

public enum DrModuleState { Enabled, Disabled, Missing, Error }

public readonly record struct DrModuleObservation(string Module, DrModuleState State, string Detail)
{
    public bool IsWarning => State != DrModuleState.Enabled;

    public string ShortLabel => State switch
    {
        DrModuleState.Enabled => $"{Module}=已开启",
        DrModuleState.Disabled => $"{Module}=未开启(false)",
        DrModuleState.Missing => $"{Module}=未查到(null，模块可能未加载或 DR 版本不兼容)",
        _ => $"{Module}=查询异常({Detail})"
    };
}

public static class DrModuleCheck
{
    private static readonly IReadOnlyDictionary<string, string> ModuleIds = new Dictionary<string, string>
    {
        ["LeaveDutyCommand"] = "m_9847479d",
        ["FieldEntryCommand"] = "m_23f455a4",
        ["AutoCommenceDuty"] = "m_6f178894",
        ["AutoDisplayZoneServerID"] = "m_b63e4d8c"
    };

    public static IReadOnlyList<string> RequiredModules(RunOptions options, bool entry)
    {
        var modules = new List<string> { "LeaveDutyCommand" };
        if (entry)
        {
            modules.Add("FieldEntryCommand");
            modules.Add("AutoCommenceDuty");
        }
        if (options.AfterPot == CompletionAction.SingleWorldDualIsland)
            modules.Add("AutoDisplayZoneServerID");
        return modules;
    }

    public static DrModuleObservation Probe(string module, Func<string, bool?> query)
    {
        var key = ModuleIds.GetValueOrDefault(module, module);
        try
        {
            var result = query(key);
            if (result is null && key != module)
            {
                key = module;
                result = query(key);
            }
            return result switch
            {
                true => new(module, DrModuleState.Enabled, $"{key} 返回 true"),
                false => new(module, DrModuleState.Disabled, $"{key} 返回 false"),
                null => new(module, DrModuleState.Missing, $"已查询 {ModuleIds.GetValueOrDefault(module, module)} 和旧名称，状态未知")
            };
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            return new(module, DrModuleState.Error, $"{baseEx.GetType().Name} ({key}): {baseEx.Message}");
        }
    }

    public static IReadOnlyList<DrModuleObservation> ProbeAll(RunOptions options, bool entry, Func<string, bool?> query)
    {
        var modules = RequiredModules(options, entry);
        var list = new List<DrModuleObservation>(modules.Count);
        foreach (var module in modules)
            list.Add(Probe(module, query));
        return list;
    }

    public static string FormatWarnings(IReadOnlyList<DrModuleObservation> observations)
    {
        var warnings = observations.Where(o => o.IsWarning).ToArray();
        if (warnings.Length == 0) return "";
        return "DR模块状态未确认（已放行，实际执行若失败请查看日志）：" +
               string.Join("；", warnings.Select(w => w.ShortLabel));
    }

    public static string? ModuleForCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var trimmed = command.Trim();
        if (trimmed.StartsWith("/pdr leaveduty", StringComparison.OrdinalIgnoreCase)) return "LeaveDutyCommand";
        if (trimmed.StartsWith("/pdrfe", StringComparison.OrdinalIgnoreCase)) return "FieldEntryCommand";
        return null;
    }

    public static string BaseCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        var trimmed = command.Trim();
        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }
}

public readonly record struct LifestreamCapabilities(
    bool PluginLoaded, bool HasIsBusy, bool HasCityTeleport, bool HasVillageAethernet);

public static class LifestreamCheck
{
    public static TravelObservation WithoutBusyIpc(bool loaded) => loaded
        ? new(TravelState.Unknown, Detail: "Lifestream 已加载但 IsBusy 不可用")
        : new(TravelState.Idle);

    public static bool Validate(LifestreamCapabilities caps, bool needsCityTravel, out string summary, out string error)
    {
        summary = "岛内使用游戏原生魔路。";
        error = "";
        if (!needsCityTravel) return true;
        if (!caps.PluginLoaded)
        {
            error = "前往图莱尤拉和幻境村需要 Lifestream。请启用插件，或在幻境村或岛内启动。";
            return false;
        }
        var missing = new List<string>();
        if (!caps.HasIsBusy) missing.Add("Lifestream.IsBusy");
        if (!caps.HasCityTeleport) missing.Add("Lifestream.Teleport");
        if (!caps.HasVillageAethernet) missing.Add("Lifestream.AethernetTeleportById");
        if (missing.Count == 0) return true;
        error = $"副本外旅行缺少接口 {string.Join("、", missing)}，请检查 Lifestream。";
        return false;
    }
}
