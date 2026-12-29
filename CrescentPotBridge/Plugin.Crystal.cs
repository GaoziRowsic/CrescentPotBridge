using System.Globalization;
using System.Numerics;
using CrescentPotBridge.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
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
    private CrystalFailureKind crystalLastFailure = CrystalFailureKind.None;
    private bool crystalLastSubmitted;
    private uint crystalSequence;
    private uint crystalLastBaseId;
    private float crystalLastHitbox;
    private Vector3 crystalLastObjPos, crystalLastRefPos;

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

    private static IGameObject? FindNearestShardObject(uint territory, Vector3 position, out CrystalProbe probe)
    {
        IGameObject? found = null;
        var nearestSq = CrystalProximity.DiscoveryRadius * CrystalProximity.DiscoveryRadius;
        uint foundSourceId = 0;
        foreach (var obj in Objects)
        {
            if (obj == null || !obj.IsValid() || obj.ObjectKind != ObjectKind.EventObj ||
                !obj.IsTargetable || obj.Address == 0) continue;
            var sourceId = IslandCrystals.SourceId(territory, obj.BaseId);
            if (sourceId == 0) continue;
            var distSq = Vector3.DistanceSquared(position, obj.Position);
            if (!float.IsFinite(distSq) || distSq > nearestSq) continue;
            nearestSq = distSq;
            found = obj;
            foundSourceId = sourceId;
        }
        if (found == null)
        {
            probe = CrystalProbe.Missing;
            return null;
        }
        probe = CrystalProbe.FromLiveObject(
            territory, position, foundSourceId, found.BaseId, found.GameObjectId, found.Position, found.HitboxRadius);
        return found;
    }

    public CrystalProbe ProbeIslandCrystal(uint territory, Vector3 position)
    {
        if (territory != Client.TerritoryType) return CrystalProbe.Missing;
        _ = FindNearestShardObject(territory, position, out var probe);
        return probe;
    }

    public bool NearIslandCrystal(uint territory, Vector3 position) =>
        ProbeIslandCrystal(territory, position).CanInteract;

    public string ReadIslandCrystalDiagnostic() => crystalDetail;

    public CrystalAttemptState ReadIslandCrystalState() =>
        new(crystal != null,
            crystal?.SubmittedAt != null || crystalLastSubmitted,
            crystal != null ? crystal.FailureKind : crystalLastFailure,
            crystalDetail,
            crystalSequence);

    private static string FormatVec(Vector3 v) =>
        string.Create(CultureInfo.InvariantCulture, $"<{v.X:F3}, {v.Y:F3}, {v.Z:F3}>");

    private void OnErrorToast(ref SeString message, ref bool isHandled)
    {
        if (disposed || crystal == null) return;
        OnCrystalErrorText(message.TextValue);
    }

    private void OnCrystalErrorText(string text)
    {
        if (crystal is not {} request) return;
        var selected = Targets.Target;
        var matchesTarget = selected != null && selected.IsValid() && selected.GameObjectId == request.SourceObject;
        if (!request.TryAcceptTooFarError(text, Now, matchesTarget,
                Conditions[ConditionFlag.InCombat], Objects.LocalPlayer?.IsCasting ?? false))
            return;
        EndCrystal(request.Detail, CrystalFailureKind.TooFar);
    }

    public unsafe bool TryIslandCrystal(uint aetheryteId, out string diagnostic)
    {
        var territory = Client.TerritoryType;
        diagnostic = "等待当前区域、角色、旅行和交互窗口空闲";
        if (!IslandCrystals.TryFindByAetheryteId(territory, aetheryteId, out var target) ||
            !FreeForAction() || !CurrencyCleanupReady || NavigationBusy || !ReadTravelState().IsIdle ||
            Player.ContentId == 0 || Conditions[ConditionFlag.Mounted] || Objects.LocalPlayer is not {} player)
            return false;

        var obj = FindNearestShardObject(territory, player.Position, out var probe);
        if (obj == null || obj.GameObjectId == 0 || !probe.Found)
        {
            diagnostic = "附近未加载本岛可交互的魔路水晶";
            WriteLog("CRYSTAL", string.Create(CultureInfo.InvariantCulture,
                $"territory={territory}; target={target.Name}({aetheryteId}); playerPos={FormatVec(player.Position)}; found=False; result=NotFound"));
            return false;
        }
        if (!probe.CanInteract)
        {
            crystalLastFailure = CrystalFailureKind.TooFar;
            crystalLastSubmitted = false;
            crystalSequence++;
            crystalDetail = diagnostic = $"距离水晶过远，暂不交互：{probe.Detail}";
            WriteLog("CRYSTAL", string.Create(CultureInfo.InvariantCulture,
                $"territory={territory}; source={probe.SourceId}(base={probe.BaseId}); target={target.Name}({aetheryteId}); playerPos={FormatVec(player.Position)}; objPos={FormatVec(probe.ObjectPosition)}; refPos={FormatVec(probe.ReferencePosition)}; d2={probe.Distance2D:F2}; d3={probe.Distance3D:F2}; dY={probe.HeightDiff:F2}; allowed={probe.AllowedDistance:F2}; hitbox={probe.HitboxRadius:F2}; result=TooFar"));
            return false;
        }
        var sourceId = probe.SourceId;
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

        crystalLastFailure = CrystalFailureKind.None;
        crystalLastSubmitted = false;
        crystalLastBaseId = probe.BaseId;
        crystalLastHitbox = probe.HitboxRadius;
        crystalLastObjPos = probe.ObjectPosition;
        crystalLastRefPos = probe.ReferencePosition;
        crystal = new(Player.ContentId, obj.GameObjectId, sourceId, target, Now, player.StatusList.Any(s => s.StatusId == 1531));
        var interactResult = system->InteractWithObject((NativeObject*)obj.Address, true);
        crystalDetail = diagnostic = $"原生魔路 {sourceId} → {target.Name}({aetheryteId})，等待菜单（{probe.Detail}）";
        WriteLog("CRYSTAL", string.Create(CultureInfo.InvariantCulture,
            $"territory={territory}; source={sourceId}(base={probe.BaseId}); target={target.Name}({aetheryteId}); playerPos={FormatVec(player.Position)}; objPos={FormatVec(probe.ObjectPosition)}; refPos={FormatVec(probe.ReferencePosition)}; d2={probe.Distance2D:F2}; d3={probe.Distance3D:F2}; dY={probe.HeightDiff:F2}; allowed={probe.AllowedDistance:F2}; hitbox={probe.HitboxRadius:F2}; interactResult={interactResult}; state=WaitingMenu"));
        return true;
    }

    private unsafe void EndCrystal(string reason, CrystalFailureKind failure)
    {
        if (crystal == null) return;
        var req = crystal;
        var addon = CrystalAddon();
        var addonVisible = addon != null && addon->IsVisible;
        var addonReady = addonVisible && addon->IsReady;
        var agent = AgentTelepotTown.Instance();
        var agentActive = agent != null && agent->IsAgentActive();
        var playerPos = Objects.LocalPlayer?.Position ?? Vector3.Zero;
        var d3 = Vector3.Distance(playerPos, crystalLastObjPos);
        var d2 = Vector2.Distance(new(playerPos.X, playerPos.Z), new(crystalLastObjPos.X, crystalLastObjPos.Z));
        var dy = MathF.Abs(playerPos.Y - crystalLastObjPos.Y);

        crystalLastFailure = failure;
        crystalLastSubmitted = req.SubmittedAt != null;
        crystalSequence++;
        crystalDetail = $"{req.SourceId} → {req.Destination.Name}，{reason}";
        crystal = null;
        crystalSettleUntil = Now + 0.5;
        WriteLog("CRYSTAL", string.Create(CultureInfo.InvariantCulture,
            $"territory={req.Destination.Territory}; source={req.SourceId}(base={crystalLastBaseId}); target={req.Destination.Name}({req.Destination.AetheryteId}); playerPos={FormatVec(playerPos)}; objPos={FormatVec(crystalLastObjPos)}; refPos={FormatVec(crystalLastRefPos)}; d2={d2:F2}; d3={d3:F2}; dY={dy:F2}; hitbox={crystalLastHitbox:F2}; addonVisible={addonVisible}; addonReady={addonReady}; agentActive={agentActive}; submitted={crystalLastSubmitted}; failure={failure}; reason={reason}"));
    }

    public void CancelIslandCrystal(string reason)
    {
        if (crystal == null) return;
        try { PollCrystal(Now, reason); }
        catch (Exception ex) { EndCrystal("结束魔路交互时接口异常 " + ex.GetType().Name, CrystalFailureKind.StateChanged); }
    }

    private unsafe void PollCrystal(double now, string? cancel = null)
    {
        if (crystal is not {} request) return;
        if (!Client.IsLoggedIn || !Player.IsLoaded || Player.ContentId != request.Character ||
            Client.TerritoryType != request.Destination.Territory || Objects.LocalPlayer is not {} player ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])
        {
            EndCrystal("区域或角色状态变化，交由流程核验落点",
                request.SubmittedAt != null ? CrystalFailureKind.SubmittedPending : CrystalFailureKind.StateChanged);
            return;
        }

        var external = ReadExternalTravel();
        if (!external.IsIdle)
        {
            EndCrystal("外部旅行忙碌或状态未知，放弃菜单控制", CrystalFailureKind.ExternalTakeover);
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
            EndCrystal("原菜单已消失或被替换，放弃控制", CrystalFailureKind.ExternalTakeover);
            return;
        }
        var agent = AgentTelepotTown.Instance();
        if (!visible || !addon->IsReady || agent == null || !agent->IsAgentActive() || agent->Data == null)
        {
            if (cancel != null)
                EndCrystal(cancel, request.SubmittedAt != null ? CrystalFailureKind.SubmittedPending : CrystalFailureKind.StateChanged);
            else if (request.SubmittedAt is {} sent)
            {
                if (IslandCrystals.AtLanding(player.Position, request.Destination) || now - sent >= 10)
                    EndCrystal("选择已提交，由当前流程核验落点", CrystalFailureKind.SubmittedPending);
            }
            else if (now - request.Started >= 6)
                EndCrystal("等待魔路窗口超时", CrystalFailureKind.MenuTimeout);
            return;
        }
        var selected = Targets.Target;
        if (selected == null || !selected.IsValid() || selected.ObjectKind != ObjectKind.EventObj ||
            !request.Matches(Player.ContentId, Client.TerritoryType, selected.GameObjectId) ||
            !CrystalProximity.CanMaintainMenu(player.Position, selected.Position, selected.HitboxRadius) ||
            IslandCrystals.SourceId(Client.TerritoryType, selected.BaseId) != request.SourceId)
        {
            EndCrystal("当前目标或交互距离已变化，放弃菜单控制",
                request.SubmittedAt != null ? CrystalFailureKind.SubmittedPending : CrystalFailureKind.TooFar);
            return;
        }

        var data = agent->Data;
        var entries = data->Entries;
        int count = Math.Min(data->AetheryteCount, entries.Length);
        if (count == 0 || data->CurrentAetheryte >= count || agent->AddonId == 0)
        {
            if (cancel != null || now - request.Started >= 6)
                EndCrystal("未取得有效魔路列表",
                    cancel != null ? CrystalFailureKind.StateChanged : CrystalFailureKind.MenuTimeout);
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
                WriteLog("CRYSTAL", string.Create(CultureInfo.InvariantCulture,
                    $"territory={request.Destination.Territory}; source={request.SourceId}; menuSource={rows[data->CurrentAetheryte].Id}; target={request.Destination.Name}({request.Destination.AetheryteId}); targetMatch=True; index={index}; addonVisible=True; addonReady=True; agentActive=True; state=Submitted; detail={request.Detail}"));
                break;
            case CrystalDecision.Close:
                addon->Close(true);
                EndCrystal(cancel ?? request.Detail, request.FailureKind != CrystalFailureKind.None ? request.FailureKind : CrystalFailureKind.StateChanged);
                break;
            case CrystalDecision.Release:
                EndCrystal($"{request.Detail}，当前菜单来源={rows[data->CurrentAetheryte].Id}", CrystalFailureKind.ExternalTakeover);
                break;
        }
    }
}
