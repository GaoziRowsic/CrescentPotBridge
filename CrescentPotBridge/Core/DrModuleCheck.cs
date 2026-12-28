namespace CrescentPotBridge.Core;

public enum DrModuleState { Enabled, Disabled, Missing, Error }

public sealed record DrModuleSpec(string DisplayName, string LegacyName, string ModuleId);

public readonly record struct DrModuleObservation(
    string Module,
    DrModuleState State,
    string Detail,
    string DisplayName = "",
    string ModuleId = "",
    string QueriedBy = "")
{
    public bool IsWarning => State != DrModuleState.Enabled;

    private string IdentityLabel =>
        !string.IsNullOrEmpty(DisplayName) && !string.IsNullOrEmpty(ModuleId)
            ? $"{DisplayName}({Module}/{ModuleId})"
            : !string.IsNullOrEmpty(ModuleId)
                ? $"{Module}/{ModuleId}"
                : Module;

    private string SourceSuffix => string.IsNullOrEmpty(QueriedBy) ? "" : $"，来源={QueriedBy}";

    public string ShortLabel => State switch
    {
        DrModuleState.Enabled => $"{IdentityLabel}=已开启{SourceSuffix}",
        DrModuleState.Disabled => $"{IdentityLabel}=未开启(false{SourceSuffix})",
        DrModuleState.Missing => $"{IdentityLabel}=状态未知(null，新ID与旧名称均未查到，可能版本差异或未加载)",
        _ => $"{IdentityLabel}=查询异常({Detail})"
    };
}

public static class DrModuleCheck
{
    public static readonly IReadOnlyList<DrModuleSpec> AllSpecs =
    [
        new("蜃景幻界新月岛助手", "OccultCrescentHelper", "m_2776b38a"),
        new("退出副本指令", "LeaveDutyCommand", "m_9847479d"),
        new("特殊场景探索进入指令", "FieldEntryCommand", "m_23f455a4"),
        new("自动任务出发确认", "AutoCommenceDuty", "m_6f178894"),
        new("自动显示特殊场景探索副本 ID", "AutoDisplayZoneServerID", "m_b63e4d8c")
    ];

    public static DrModuleSpec? FindSpec(string? nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return null;
        var key = nameOrId.Trim();
        foreach (var spec in AllSpecs)
        {
            if (string.Equals(spec.LegacyName, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(spec.ModuleId, key, StringComparison.OrdinalIgnoreCase))
                return spec;
        }
        return null;
    }

    public static IReadOnlyList<DrModuleSpec> RequiredSpecs(RunOptions options, bool entry)
    {
        var specs = new List<DrModuleSpec>(5)
        {
            AllSpecs[0], // OccultCrescentHelper / m_2776b38a
            AllSpecs[1]  // LeaveDutyCommand / m_9847479d
        };
        if (entry)
        {
            specs.Add(AllSpecs[2]); // FieldEntryCommand / m_23f455a4
            specs.Add(AllSpecs[3]); // AutoCommenceDuty / m_6f178894
        }
        if (options.AfterPot == CompletionAction.SingleWorldDualIsland)
            specs.Add(AllSpecs[4]); // AutoDisplayZoneServerID / m_b63e4d8c
        return specs;
    }

    public static IReadOnlyList<string> RequiredModules(RunOptions options, bool entry) =>
        RequiredSpecs(options, entry).Select(s => s.LegacyName).ToArray();

    public static DrModuleObservation Probe(DrModuleSpec spec, Func<string, bool?> query)
    {
        // ① Priority 1: query new unique module identifier (DR 2.3.x+)
        Exception? newIdException = null;
        try
        {
            var idResult = query(spec.ModuleId);
            // ③ Respect explicit true or false from new ID; never overwrite with legacy name.
            if (idResult == true)
                return new(spec.LegacyName, DrModuleState.Enabled, $"新ID {spec.ModuleId} 返回 true", spec.DisplayName, spec.ModuleId, "新ID");
            if (idResult == false)
                return new(spec.LegacyName, DrModuleState.Disabled, $"新ID {spec.ModuleId} 返回 false", spec.DisplayName, spec.ModuleId, "新ID");
        }
        catch (Exception ex)
        {
            newIdException = ex.GetBaseException();
        }

        // ② / ④ New ID returned null or threw: try legacy internal name for compatibility.
        try
        {
            var legacyResult = query(spec.LegacyName);
            if (legacyResult == true)
            {
                var source = newIdException == null ? "旧名称回退" : "旧名称兼容";
                var detail = newIdException == null
                    ? $"新ID {spec.ModuleId} 返回 null；旧名称 {spec.LegacyName} 返回 true"
                    : $"新ID {spec.ModuleId} 异常({newIdException.GetType().Name})；旧名称 {spec.LegacyName} 返回 true";
                return new(spec.LegacyName, DrModuleState.Enabled, detail, spec.DisplayName, spec.ModuleId, source);
            }
            if (legacyResult == false)
            {
                var source = newIdException == null ? "旧名称回退" : "旧名称兼容";
                var detail = newIdException == null
                    ? $"新ID {spec.ModuleId} 返回 null；旧名称 {spec.LegacyName} 返回 false"
                    : $"新ID {spec.ModuleId} 异常({newIdException.GetType().Name})；旧名称 {spec.LegacyName} 返回 false";
                return new(spec.LegacyName, DrModuleState.Disabled, detail, spec.DisplayName, spec.ModuleId, source);
            }
            // ⑤ Both returned null (or new ID threw and legacy returned null).
            if (newIdException != null)
            {
                var errDetail = $"{newIdException.GetType().Name}: {newIdException.Message}；旧名称 {spec.LegacyName} 返回 null";
                return new(spec.LegacyName, DrModuleState.Error, errDetail, spec.DisplayName, spec.ModuleId, "新ID异常+旧名称null");
            }
            return new(spec.LegacyName, DrModuleState.Missing,
                $"新ID {spec.ModuleId} 与旧名称 {spec.LegacyName} 均返回 null（状态未知，请核对 DR 版本与模块）",
                spec.DisplayName, spec.ModuleId, "新ID+旧名称");
        }
        catch (Exception ex)
        {
            var legacyEx = ex.GetBaseException();
            var errDetail = newIdException == null
                ? $"新ID返回null；旧名称异常({legacyEx.GetType().Name}: {legacyEx.Message})"
                : $"新ID异常({newIdException.GetType().Name}: {newIdException.Message})；旧名称异常({legacyEx.GetType().Name}: {legacyEx.Message})";
            return new(spec.LegacyName, DrModuleState.Error, errDetail, spec.DisplayName, spec.ModuleId, "IPC异常");
        }
    }

    public static DrModuleObservation Probe(string module, Func<string, bool?> query)
    {
        var spec = FindSpec(module);
        if (spec != null) return Probe(spec, query);
        try
        {
            var result = query(module);
            return result switch
            {
                true => new(module, DrModuleState.Enabled, "IPC 返回 true", QueriedBy: "直接查询"),
                false => new(module, DrModuleState.Disabled, "IPC 返回 false", QueriedBy: "直接查询"),
                null => new(module, DrModuleState.Missing, "IPC 返回 null（模块可能未注册、未加载或已改名）", QueriedBy: "直接查询")
            };
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            return new(module, DrModuleState.Error, $"{baseEx.GetType().Name}: {baseEx.Message}", QueriedBy: "IPC异常");
        }
    }

    public static IReadOnlyList<DrModuleObservation> ProbeAll(RunOptions options, bool entry, Func<string, bool?> query)
    {
        var specs = RequiredSpecs(options, entry);
        var list = new List<DrModuleObservation>(specs.Count);
        foreach (var spec in specs)
            list.Add(Probe(spec, query));
        return list;
    }

    public static string FormatWarnings(IReadOnlyList<DrModuleObservation> observations)
    {
        var warnings = observations.Where(o => o.IsWarning).ToArray();
        if (warnings.Length == 0) return "";
        return "DR模块状态未确认（已放行，实际执行若失败请查看日志）：" +
               string.Join("；", warnings.Select(w => w.ShortLabel));
    }

    public static string FormatSummary(IReadOnlyList<DrModuleObservation> observations) =>
        string.Join("；", observations.Select(o => $"{o.Module}/{o.ModuleId}={o.State}({o.QueriedBy})"));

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
