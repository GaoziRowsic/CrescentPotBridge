namespace CrescentPotBridge.Core;

public enum DrModuleState { Enabled, Disabled, Missing, Error }

public readonly record struct DrModuleObservation(string Module, DrModuleState State, string Detail)
{
    public bool IsWarning => State != DrModuleState.Enabled;

    public string ShortLabel => State switch
    {
        DrModuleState.Enabled => $"{Module}=已开启",
        DrModuleState.Disabled => $"{Module}=未开启(false)",
        DrModuleState.Missing => $"{Module}=未查到(null，可能改名或未加载)",
        _ => $"{Module}=查询异常({Detail})"
    };
}

public static class DrModuleCheck
{
    public static IReadOnlyList<string> RequiredModules(RunOptions options, bool entry)
    {
        var modules = new List<string> { "OccultCrescentHelper", "LeaveDutyCommand" };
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
        try
        {
            var result = query(module);
            return result switch
            {
                true => new(module, DrModuleState.Enabled, "IPC 返回 true"),
                false => new(module, DrModuleState.Disabled, "IPC 返回 false"),
                null => new(module, DrModuleState.Missing, "IPC 返回 null（模块可能未注册、未加载或已改名）")
            };
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            return new(module, DrModuleState.Error, $"{baseEx.GetType().Name}: {baseEx.Message}");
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
        if (trimmed.StartsWith("/pdr ptp", StringComparison.OrdinalIgnoreCase)) return "OccultCrescentHelper";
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
