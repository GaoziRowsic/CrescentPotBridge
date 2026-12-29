using System.Numerics;
using CrescentPotBridge.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    private NativeCrystal? crystal;
    private string crystalDetail = "";
    private double crystalSettleUntil;
    private bool crystalWasOccupied;

    private static unsafe bool NativeCrystalAvailable() =>
        TargetSystem.MemberFunctionPointers.InteractWithObject != null &&
        AgentTelepotTown.MemberFunctionPointers.TeleportToAetheryte != null;

    private static unsafe AtkUnitBase* CrystalAddon() => GameGui.GetAddonByName<AtkUnitBase>("TelepotTown", 1);

    private static unsafe bool CrystalMenuOpen()
    {
        var addon = CrystalAddon();
        if (addon != null && addon->IsVisible) return true;
        var agent = AgentTelepotTown.Instance();
        return agent != null && agent->IsAgentActive();
    }

    private static IGameObject? NearbyShard(uint territory, Vector3 position)
    {
        IGameObject? found = null;
        var nearest = 36f;
        foreach (var obj in Objects)
        {
            if (obj == null || !obj.IsValid() || obj.ObjectKind != ObjectKind.EventObj ||
                !obj.IsTargetable || obj.Address == 0 || IslandCrystals.SourceId(territory, obj.BaseId) == 0) continue;
            var distance = Vector3.DistanceSquared(position, obj.Position);
            if (!float.IsFinite(distance) || distance > nearest) continue;
            nearest = distance;
            found = obj;
        }
        return found;
    }

    public bool NearIslandCrystal(uint territory, Vector3 position) =>
        territory == Client.TerritoryType && NearbyShard(territory, position) != null;

    public string ReadIslandCrystalDiagnostic() => crystalDetail;

    public unsafe bool TryIslandCrystal(uint aetheryteId, out string diagnostic)
    {
        var territory = Client.TerritoryType;
        diagnostic = "等待当前区域、角色、旅行和交互窗口空闲";
        if (!IslandCrystals.TryFindByAetheryteId(territory, aetheryteId, out var target) ||
            !FreeForAction() || !CurrencyCleanupReady || NavigationBusy || !ReadTravelState().IsIdle ||
            Player.ContentId == 0 || Conditions[ConditionFlag.Mounted] || Objects.LocalPlayer is not {} player)
            return false;

        var obj = NearbyShard(territory, player.Position);
        if (obj == null || obj.GameObjectId == 0)
        {
            diagnostic = "附近没有本岛可交互的魔路水晶";
            return false;
        }
        var sourceId = IslandCrystals.SourceId(territory, obj.BaseId);
        if (sourceId == 0 || sourceId == aetheryteId)
        {
            diagnostic = "当前魔路与目的地相同或来源无效";
            return false;
        }
        var system = TargetSystem.Instance();
        if (system == null || !NativeCrystalAvailable())
        {
            diagnostic = "客户端魔路交互接口未就绪";
            return false;
        }
        Targets.Target = obj;
        if (Targets.Target?.GameObjectId != obj.GameObjectId || CrystalMenuOpen()) return false;

        crystal = new(Player.ContentId, obj.GameObjectId, sourceId, target, Now, player.StatusList.Any(s => s.StatusId == 1531));
        crystalDetail = diagnostic = $"原生魔路 {sourceId} → {target.Name}({aetheryteId})，等待菜单";
        WriteLog("CRYSTAL", diagnostic);
        system->InteractWithObject((NativeObject*)obj.Address, true);
        return true;
    }

    private void EndCrystal(string reason)
    {
        if (crystal == null) return;
        crystalDetail = $"{crystal.SourceId} → {crystal.Destination.Name}，{reason}";
        crystal = null;
        crystalSettleUntil = Now + 0.5;
        WriteLog("CRYSTAL", crystalDetail);
    }

    public void CancelIslandCrystal(string reason)
    {
        if (crystal == null) return;
        try { PollCrystal(Now, reason); }
        catch (Exception ex) { EndCrystal("结束魔路交互时接口异常 " + ex.GetType().Name); }
    }

    private unsafe void PollCrystal(double now, string? cancel = null)
    {
        if (crystal is not {} request) return;
        if (!Client.IsLoggedIn || !Player.IsLoaded || Player.ContentId != request.Character ||
            Client.TerritoryType != request.Destination.Territory || Objects.LocalPlayer is not {} player ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])
        {
            EndCrystal("区域或角色状态变化，交由流程核验落点");
            return;
        }

        var external = ReadExternalTravel();
        if (!external.IsIdle)
        {
            EndCrystal("外部旅行忙碌或状态未知，放弃菜单控制");
            return;
        }

        if (player.CurrentHp == 0 || player.IsCasting || Conditions[ConditionFlag.InCombat] ||
            Conditions[ConditionFlag.Mounted] || CurrencyTaskPending || !NativeCrystalAvailable() ||
            request.TreasureAtStart != player.StatusList.Any(s => s.StatusId == 1531) || NavigationBusy)
            cancel ??= "角色、财宝或交互状态变化";
        if (request != crystal) return;
        var addon = CrystalAddon();
        var visible = addon != null && addon->IsVisible;
        var continuous = request.ObserveWindow(visible ? (nint)addon : 0, visible ? addon->Id : (ushort)0);
        if (!continuous && (visible || request.SubmittedAt == null))
        {
            EndCrystal("原菜单已消失或被替换，放弃控制");
            return;
        }
        var agent = AgentTelepotTown.Instance();
        if (!visible || !addon->IsReady || agent == null || !agent->IsAgentActive() || agent->Data == null)
        {
            if (cancel != null) EndCrystal(cancel);
            else if (request.SubmittedAt is {} sent)
            {
                if (IslandCrystals.AtLanding(player.Position, request.Destination) || now - sent >= 10)
                    EndCrystal("选择已提交，由当前流程核验落点");
            }
            else if (now - request.Started >= 6) EndCrystal("等待魔路窗口超时");
            return;
        }
        var selected = Targets.Target;
        if (selected == null || !selected.IsValid() || selected.ObjectKind != ObjectKind.EventObj ||
            !request.Matches(Player.ContentId, Client.TerritoryType, selected.GameObjectId) ||
            !(Vector3.DistanceSquared(player.Position, selected.Position) <= 36) ||
            IslandCrystals.SourceId(Client.TerritoryType, selected.BaseId) != request.SourceId)
        {
            EndCrystal("当前目标或交互距离已变化，放弃菜单控制");
            return;
        }

        var data = agent->Data;
        var entries = data->Entries;
        int count = Math.Min(data->AetheryteCount, entries.Length);
        if (count == 0 || data->CurrentAetheryte >= count || agent->AddonId == 0)
        {
            if (cancel != null || now - request.Started >= 6) EndCrystal("未取得有效魔路列表");
            return;
        }
        Span<CrystalEntry> rows = stackalloc CrystalEntry[count];
        for (var i = 0; i < count; i++)
        {
            ref var entry = ref entries[i];
            rows[i] = new(entry.TerritoryTypeId, entry.AetheryteId, entry.IsLocked, entry.IsUnusable);
        }
        var window = new CrystalWindow(addon->Id, (nint)addon, (nint)data, agent->AddonId);
        var action = request.Inspect(window, rows, data->CurrentAetheryte, now, cancel != null, out var index);
        switch (action)
        {
            case CrystalDecision.Submit:
                crystalDetail = $"{request.Destination.Name}({request.Destination.AetheryteId})，{request.Detail}";
                agent->TeleportToAetheryte(index);
                WriteLog("CRYSTAL", crystalDetail);
                break;
            case CrystalDecision.Close:
                addon->Close(true);
                EndCrystal(cancel ?? request.Detail);
                break;
            case CrystalDecision.Release:
                EndCrystal($"{request.Detail}，当前菜单来源={rows[data->CurrentAetheryte].Id}");
                break;
        }
    }
}
