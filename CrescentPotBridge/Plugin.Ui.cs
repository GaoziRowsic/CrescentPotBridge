using System.Numerics;
using CrescentPotBridge.Core;
using Dalamud.Bindings.ImGui;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    private enum UiTab { Overview, Treasure, Cycle, Recovery, Currency, Logs }

    private UiTab activeTab = UiTab.Overview;
    private bool compactUi;
    private bool pendingResize;
    private Vector2 lastFullWindowSize = new(880, 560);
    private bool? dependenciesOk;
    private bool dependenciesHaveWarning;

    // Dark Plum-Obsidian & Rose-Berry Theme (inspired by modern card-based Dalamud layouts)
    private static readonly Vector4 ColWinBg = new(0.094f, 0.082f, 0.114f, 0.96f);
    private static readonly Vector4 ColSideBg = new(0.075f, 0.063f, 0.090f, 1.00f);
    private static readonly Vector4 ColCardBg = new(0.118f, 0.102f, 0.145f, 1.00f);
    private static readonly Vector4 ColCardInner = new(0.090f, 0.078f, 0.114f, 1.00f);
    private static readonly Vector4 ColBorder = new(0.200f, 0.173f, 0.243f, 1.00f);
    private static readonly Vector4 ColDivider = new(0.165f, 0.141f, 0.208f, 1.00f);
    private static readonly Vector4 ColFrameBg = new(0.082f, 0.071f, 0.106f, 1.00f);
    private static readonly Vector4 ColFrameHover = new(0.145f, 0.122f, 0.184f, 1.00f);
    private static readonly Vector4 ColFrameActive = new(0.188f, 0.145f, 0.220f, 1.00f);
    private static readonly Vector4 ColText = new(0.945f, 0.925f, 0.969f, 1.00f);
    private static readonly Vector4 ColTextSoft = new(0.812f, 0.776f, 0.859f, 1.00f);
    private static readonly Vector4 ColTextMuted = new(0.608f, 0.569f, 0.675f, 1.00f);
    private static readonly Vector4 ColAccent = new(0.878f, 0.451f, 0.541f, 1.00f);
    private static readonly Vector4 ColAccentHover = new(0.922f, 0.525f, 0.608f, 1.00f);
    private static readonly Vector4 ColAccentPill = new(0.275f, 0.165f, 0.220f, 1.00f);
    private static readonly Vector4 ColAccentBorder = new(0.478f, 0.267f, 0.341f, 1.00f);
    private static readonly Vector4 ColGreen = new(0.298f, 0.831f, 0.604f, 1.00f);
    private static readonly Vector4 ColGreenText = new(0.490f, 0.910f, 0.729f, 1.00f);
    private static readonly Vector4 ColGreenBg = new(0.098f, 0.169f, 0.145f, 1.00f);
    private static readonly Vector4 ColGreenBorder = new(0.180f, 0.349f, 0.290f, 1.00f);
    private static readonly Vector4 ColAmber = new(0.941f, 0.694f, 0.353f, 1.00f);
    private static readonly Vector4 ColAmberBg = new(0.235f, 0.169f, 0.125f, 1.00f);
    private static readonly Vector4 ColAmberBorder = new(0.478f, 0.337f, 0.220f, 1.00f);
    private static readonly Vector4 ColRed = new(0.788f, 0.290f, 0.353f, 1.00f);
    private static readonly Vector4 ColRedHover = new(0.859f, 0.353f, 0.416f, 1.00f);
    private static readonly Vector4 ColRedBg = new(0.243f, 0.118f, 0.141f, 1.00f);
    private static readonly Vector4 ColRedBorder = new(0.510f, 0.212f, 0.263f, 1.00f);
    private static readonly Vector4 ColDarkText = new(0.102f, 0.063f, 0.078f, 1.00f);

    private void Draw()
    {
        if (disposed) return;
        if (config.ShowAvoidanceRoute && engine.Active) DrawAvoidanceRoute();
        if (!visible) return;

        PushTheme();
        try
        {
            if (compactUi) DrawCompactWindow();
            else DrawFullWindow();
        }
        finally
        {
            PopTheme();
        }
    }

    private static void PushTheme()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 11f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 9f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1.2f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 6f));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(9f, 5f));

        ImGui.PushStyleColor(ImGuiCol.WindowBg, ColWinBg);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColCardBg);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, ColCardBg);
        ImGui.PushStyleColor(ImGuiCol.Border, ColBorder);
        ImGui.PushStyleColor(ImGuiCol.Text, ColText);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, ColTextMuted);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ColFrameBg);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ColFrameHover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, ColFrameActive);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.157f, 0.133f, 0.200f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.220f, 0.184f, 0.278f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColAccentPill);
        ImGui.PushStyleColor(ImGuiCol.Header, ColAccentPill);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.345f, 0.204f, 0.271f, 1f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, ColAccent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, ColAccent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, ColAccentHover);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, ColAccent);
        ImGui.PushStyleColor(ImGuiCol.Separator, ColDivider);
    }

    private static void PopTheme()
    {
        ImGui.PopStyleColor(19);
        ImGui.PopStyleVar(12);
    }

    private void DrawFullWindow()
    {
        ImGui.SetNextWindowSizeConstraints(new Vector2(780, 500), new Vector2(1400, 960));
        if (pendingResize)
        {
            ImGui.SetNextWindowSize(lastFullWindowSize, ImGuiCond.Always);
            pendingResize = false;
        }
        else
        {
            ImGui.SetNextWindowSize(lastFullWindowSize, ImGuiCond.FirstUseEver);
        }

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (!ImGui.Begin("新月岛罐子助手 1.0.0.10###CrescentPotBridge", ref visible, flags))
        {
            ImGui.End();
            return;
        }

        try
        {
            lastFullWindowSize = ImGui.GetWindowSize();
            var avail = ImGui.GetContentRegionAvail();
            const float sideWidth = 186f;

            // Left Fixed Sidebar
            ImGui.PushStyleColor(ImGuiCol.ChildBg, ColSideBg);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 12f));
            if (ImGui.BeginChild("##Sidebar", new Vector2(sideWidth, avail.Y), false, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                DrawSidebar();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor();

            // Vertical hairline separator
            var dl = ImGui.GetWindowDrawList();
            var winPos = ImGui.GetWindowPos();
            dl.AddLine(new Vector2(winPos.X + sideWidth, winPos.Y), new Vector2(winPos.X + sideWidth, winPos.Y + avail.Y), ImGui.GetColorU32(ColDivider), 1f);

            ImGui.SameLine(0f, 0f);

            // Right Main Content Area
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16f, 12f));
            if (ImGui.BeginChild("##MainArea", new Vector2(avail.X - sideWidth, avail.Y), false, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                var changed = false;
                changed |= DrawTopBar();
                ImGui.Spacing();

                var bodyHeight = ImGui.GetContentRegionAvail().Y;
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
                if (ImGui.BeginChild("##TabBody", new Vector2(-1, bodyHeight), false))
                {
                    switch (activeTab)
                    {
                        case UiTab.Overview: changed |= DrawOverviewTab(); break;
                        case UiTab.Treasure: changed |= DrawTreasureTab(); break;
                        case UiTab.Cycle: changed |= DrawCycleTab(); break;
                        case UiTab.Recovery: changed |= DrawRecoveryTab(); break;
                        case UiTab.Currency: changed |= DrawCurrencyTab(); break;
                        case UiTab.Logs: DrawLogsTab(); break;
                    }
                }
                ImGui.EndChild();
                ImGui.PopStyleVar(2);
                ImGui.PopStyleColor();

                if (changed)
                {
                    dependenciesOk = null;
                    requests.Enqueue(("save", null));
                }
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawSidebar()
    {
        var width = ImGui.GetContentRegionAvail().X;

        // Brand Header + Compact toggle
        var headerStart = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var moonCenter = headerStart + new Vector2(10f, 11f);
        dl.AddCircleFilled(moonCenter, 8.5f, ImGui.GetColorU32(new Vector4(ColAccent.X, ColAccent.Y, ColAccent.Z, 0.18f)));
        dl.AddCircle(moonCenter, 8.5f, ImGui.GetColorU32(ColAccent), 20, 1.4f);
        dl.AddCircleFilled(moonCenter + new Vector2(-1.5f, 0f), 4.2f, ImGui.GetColorU32(ColAccent));
        dl.AddCircleFilled(moonCenter + new Vector2(1.5f, -0.5f), 3.6f, ImGui.GetColorU32(ColSideBg));

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 24f);
        ImGui.TextUnformatted("罐子助手");
        ImGui.SameLine(12f + width - 40f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6f, 2f));
        if (ImGui.Button("精简##Compact", new Vector2(40f, 22f)))
        {
            compactUi = true;
            pendingResize = true;
        }
        ImGui.PopStyleVar();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("切换为精简悬浮窗（不中断当前挂机）");

        ImGui.TextColored(ColTextMuted, "v1.0.0.10 · API 15");
        ImGui.Spacing();

        // Sidebar Live Status Badge
        var (statusColor, statusBg, statusBorder, statusHeading) = GetStatusVisual();
        var badgePos = ImGui.GetCursorScreenPos();
        var badgeSize = new Vector2(width, 46f);
        dl.AddRectFilled(badgePos, badgePos + badgeSize, ImGui.GetColorU32(statusBg), 8f);
        dl.AddRect(badgePos, badgePos + badgeSize, ImGui.GetColorU32(statusBorder), 8f, ImDrawFlags.None, 1f);
        dl.AddCircleFilled(badgePos + new Vector2(13f, 15f), 3.8f, ImGui.GetColorU32(statusColor));
        dl.AddText(badgePos + new Vector2(23f, 8f), ImGui.GetColorU32(statusColor), TruncateText(statusHeading, 11));
        var shownIsland = engine.Active ? engine.RunningIsland : config.EntryIsland;
        var islandTag = shownIsland == EntryIsland.North ? "北岛" : "南岛";
        var idPart = engine.CurrentIslandId != 0 ? $"ID {engine.CurrentIslandId}" : $"DR:{DrTaskShort(engine.LastDrTask.State)}";
        dl.AddText(badgePos + new Vector2(11f, 26f), ImGui.GetColorU32(ColTextSoft), $"{islandTag} · {idPart}");
        ImGui.Dummy(badgeSize);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{AutomationEngine.Label(engine.State)}\n{engine.Detail}\n{drIslandDetail}");

        ImGui.Spacing();
        ImGui.Spacing();

        // Navigation Tabs
        DrawNavItem(UiTab.Overview, "运行总览", "总览核心状态与快捷设置");
        DrawNavItem(UiTab.Treasure, "寻宝与避怪", "南北岛续罐、避怪参数与忍者隐遁");
        DrawNavItem(UiTab.Cycle, "循环与计时", "多源计时对比、轮换与重试预算");
        DrawNavItem(UiTab.Recovery, "恢复与战斗", "自动恢复、复活、整轮时限与战斗联动");
        DrawNavItem(UiTab.Currency, "货币与购买", "四种钱币监控、自动兑换与购买队列");
        DrawNavItem(UiTab.Logs, "日志与诊断", "DR/进岛诊断、原生提示与运行记录", recent.Count > 0 ? recent.Count.ToString() : null);

        // Pin Footer to Bottom of Sidebar
        var footerHeight = engine.Active ? 130f : 114f;
        var remaining = ImGui.GetContentRegionAvail().Y - footerHeight;
        if (remaining > 4f) ImGui.Dummy(new Vector2(1f, remaining));

        ImGui.Separator();
        ImGui.Spacing();

        // Quick Shortcut Buttons (Existing Linker / Bocchi)
        var halfBtn = (width - 6f) * 0.5f;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(4f, 4f));
        if (ImGui.Button("Linker##SideLinker", new Vector2(halfBtn, 24f))) requests.Enqueue(("linker", null));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("打开 Eureka Linker (/el)");
        ImGui.SameLine(0f, 6f);
        if (ImGui.Button("Bocchi##SideBocchi", new Vector2(halfBtn, 24f))) requests.Enqueue(("bocchi", null));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("打开 Bocchi 设置 (/bocchicfg)");
        ImGui.PopStyleVar();

        ImGui.Spacing();

        // Live state line
        var dotPos = ImGui.GetCursorScreenPos() + new Vector2(5f, 7f);
        dl.AddCircleFilled(dotPos, 3.5f, ImGui.GetColorU32(statusColor));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 14f);
        ImGui.TextColored(engine.Active ? statusColor : ColTextMuted,
            engine.Active ? "运行中 · 设置已锁定" : "未运行 · 空闲待命");

        ImGui.Spacing();

        // Primary Start / Stop Action Buttons
        if (!engine.Active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, ColAccent);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColAccentHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColAccent);
            ImGui.PushStyleColor(ImGuiCol.Text, ColDarkText);
            if (ImGui.Button("启动自动流程##StartMain", new Vector2(width, 32f)))
                requests.Enqueue(("start", config.Options()));
            ImGui.PopStyleColor(4);
        }
        else
        {
            if (engine.ExitRequested)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, ColAmberBg);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColAmberBg);
                ImGui.PushStyleColor(ImGuiCol.Border, ColAmberBorder);
                ImGui.PushStyleColor(ImGuiCol.Text, ColAmber);
                ImGui.Button("已预约本轮后退岛##ExitQueued", new Vector2(width, 26f));
                ImGui.PopStyleColor(4);
            }
            else
            {
                if (ImGui.Button("完成本轮后退岛##ExitMain", new Vector2(width, 26f)))
                    requests.Enqueue(("exit", null));
            }
            ImGui.PushStyleColor(ImGuiCol.Button, ColRed);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColRedHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColRed);
            ImGui.PushStyleColor(ImGuiCol.Text, ColText);
            if (ImGui.Button("立即停止##StopMain", new Vector2(width, 30f)))
                requests.Enqueue(("stop", null));
            ImGui.PopStyleColor(4);
        }
    }

    private void DrawNavItem(UiTab tab, string label, string tooltip, string? badge = null)
    {
        var active = activeTab == tab;
        var width = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, 34f);

        if (ImGui.InvisibleButton($"##nav_{tab}", size))
            activeTab = tab;

        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        if (active)
        {
            dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(ColAccentPill), 7f);
            dl.AddRect(pos, pos + size, ImGui.GetColorU32(ColAccentBorder), 7f, ImDrawFlags.None, 1f);
            dl.AddRectFilled(pos + new Vector2(0f, 7f), pos + new Vector2(3.5f, size.Y - 7f), ImGui.GetColorU32(ColAccent), 2f);
        }
        else if (hovered)
        {
            dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(0.16f, 0.135f, 0.20f, 0.85f)), 7f);
        }

        var textColor = active ? ColText : hovered ? ColTextSoft : ColTextMuted;
        dl.AddCircleFilled(pos + new Vector2(15f, size.Y * 0.5f), active ? 3.2f : 2.3f,
            ImGui.GetColorU32(active ? ColAccent : ColTextMuted));
        var textSize = ImGui.CalcTextSize(label);
        dl.AddText(pos + new Vector2(26f, (size.Y - textSize.Y) * 0.5f), ImGui.GetColorU32(textColor), label);

        if (!string.IsNullOrEmpty(badge))
        {
            var bSize = ImGui.CalcTextSize(badge);
            var bMin = new Vector2(pos.X + width - bSize.X - 18f, pos.Y + (size.Y - 17f) * 0.5f);
            var bMax = new Vector2(pos.X + width - 6f, bMin.Y + 17f);
            dl.AddRectFilled(bMin, bMax, ImGui.GetColorU32(new Vector4(0.165f, 0.141f, 0.208f, 1f)), 8f);
            dl.AddText(new Vector2(bMin.X + 6f, bMin.Y + (17f - bSize.Y) * 0.5f), ImGui.GetColorU32(ColTextSoft), badge);
        }

        if (hovered) ImGui.SetTooltip(tooltip);
    }

    private bool DrawTopBar()
    {
        var changed = false;
        var availX = ImGui.GetContentRegionAvail().X;

        if (activeTab == UiTab.Overview)
        {
            // Quick Mode Segmented Control: 南岛 / 北岛 / 南北轮换
            ImGui.BeginDisabled(engine.Active);
            var modeIdx = config.AfterPot == CompletionAction.SingleWorldDualIsland ? 2
                : config.EntryIsland == EntryIsland.North ? 1 : 0;
            if (SegmentedControl("##TopMode", ["南岛", "北岛", "南北轮换"], ref modeIdx, 210f))
            {
                if (modeIdx == 2)
                {
                    config.AfterPot = CompletionAction.SingleWorldDualIsland;
                    if (config.Controller == TreasureController.Assistant) config.Controller = TreasureController.Dynamic;
                    config.Selection = SelectionMode.Linker;
                }
                else
                {
                    config.AfterPot = CompletionAction.SingleWorldCycle;
                    config.EntryIsland = modeIdx == 1 ? EntryIsland.North : EntryIsland.South;
                    if (config.EntryIsland == EntryIsland.North && config.Controller == TreasureController.Assistant)
                        config.Controller = TreasureController.Dynamic;
                }
                changed = true;
            }
            ImGui.EndDisabled();

            ImGui.SameLine(0f, 10f);

            // Precheck status button
            var checkBg = dependenciesOk == true ? (dependenciesHaveWarning ? ColAmberBg : ColGreenBg) : dependenciesOk == false ? ColRedBg : ColFrameBg;
            var checkBorder = dependenciesOk == true ? (dependenciesHaveWarning ? ColAmberBorder : ColGreenBorder) : dependenciesOk == false ? ColRedBorder : ColBorder;
            var checkText = dependenciesOk == true ? (dependenciesHaveWarning ? ColAmber : ColGreenText) : dependenciesOk == false ? ColAccentHover : ColTextSoft;
            var checkLabel = dependenciesOk == true ? (dependenciesHaveWarning ? "前置通过，有警告" : "前置检查通过") : dependenciesOk == false ? "前置有缺失" : "检查前置";

            ImGui.PushStyleColor(ImGuiCol.Button, checkBg);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColFrameHover);
            ImGui.PushStyleColor(ImGuiCol.Border, checkBorder);
            ImGui.PushStyleColor(ImGuiCol.Text, checkText);
            if (ImGui.Button(checkLabel + "##TopCheck", new Vector2(104f, 28f)))
                requests.Enqueue(("check", null));
            ImGui.PopStyleColor(4);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(dependencies);
        }
        else
        {
            var (title, subtitle) = activeTab switch
            {
                UiTab.Treasure => ("寻宝策略与北岛避怪", "内置 160 点位不变 · 仅自主寻宝 + Navex 启用避怪与脱战"),
                UiTab.Cycle => ("多源计时监控与循环配置", "实际 FATE 优先，其次同岛实测，Bocchi、Linker 和 DR 同级"),
                UiTab.Recovery => ("恢复守护与战斗联动", "无寻宝自动恢复、死亡返营、整轮 600 秒时限与战斗设置"),
                UiTab.Currency => ("货币监控与自动购买", "点击下方钱币卡片切换配置 · 仅兑换当前岛且空闲时执行"),
                _ => ("日志与状态诊断", "原生提示计数、DR 任务状态与最近运行记录")
            };
            ImGui.TextUnformatted(title);
            ImGui.SameLine(0f, 12f);
            ImGui.TextColored(ColTextMuted, subtitle);
        }

        // Right Close Button
        ImGui.SameLine(16f + availX - 26f);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColRedBg);
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Text, ColTextMuted);
        if (ImGui.Button("X##CloseWin", new Vector2(26f, 26f))) visible = false;
        ImGui.PopStyleColor(4);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("隐藏窗口（输入 /potbridge 可重新打开）");

        ImGui.Separator();
        return changed;
    }

    private bool DrawOverviewTab()
    {
        var changed = false;
        var avail = ImGui.GetContentRegionAvail();
        const float gap = 10f;
        var kpiW = (avail.X - gap * 2f) / 3f;

        // Top 3 KPI Cards
        DrawKpiCard("##KpiRounds", new Vector2(kpiW, 64f), "本轮统计（完成 / 开箱）",
            $"{engine.RoundsCompleted} / {engine.CoffersOpened}",
            $"Bocchi {engine.BocchiFarmsCompleted} 轮 · 超时放弃 {engine.TreasureRoundsAbandoned} 轮",
            ColAccent, 1f);
        ImGui.SameLine(0f, gap);

        var shownIsland = engine.Active ? engine.RunningIsland : config.EntryIsland;
        var potShort = ShortPredictionSummary();
        DrawKpiCard("##KpiPot", new Vector2(kpiW, 64f), $"下一罐预测（{(shownIsland == EntryIsland.North ? "北岛" : "南岛")}）",
            potShort,
            $"长等待阈值 {config.LongWaitSeconds:0}s · 提前 {config.PrepositionSeconds:0}s",
            ColAmber, 0.55f);
        ImGui.SameLine(0f, gap);

        var (stCol, _, _, stLabel) = GetStatusVisual();
        DrawKpiCard("##KpiGuard", new Vector2(kpiW, 64f), "守护与恢复状态",
            TruncateText(stLabel, 8),
            $"恢复 {engine.RecoveryCount} · 复活 {engine.DeathsRecovered} · DR:{DrTaskShort(engine.LastDrTask.State)}",
            stCol, 1f);

        ImGui.Spacing();

        if(engine.Active && engine.State is Phase.Choosing or Phase.EvaluatingWait or Phase.PreparingExit)
        {
            TextColoredWrapped(ColTextSoft,$"Bocchi {TruncateText(engine.CrowdTimer,14)}   ·   Linker {TruncateText(engine.LinkerTimer,14)}   ·   DR {TruncateText(engine.DrTimer,14)}");
            TextColoredWrapped(ColAmber,$"采用 {engine.TimerSummary}   {engine.TimerReason}");
        }
        // Balanced 2-Column Body (exact remaining height, zero double scrollbars)
        var colW = (avail.X - gap) * 0.5f;
        var bodyAvailY = MathF.Max(320f, ImGui.GetContentRegionAvail().Y);

        // Left Column: 核心流程设置 + 前置状态摘要
        if (BeginCard("##CardCore", new Vector2(colW, bodyAvailY), "核心流程设置", "常用速调"))
        {
            ImGui.BeginDisabled(engine.Active);
            var innerW = ImGui.GetContentRegionAvail().X;

            // Entry Island
            ImGui.TextColored(ColTextSoft, config.AfterPot == CompletionAction.SingleWorldDualIsland ? "优先进入区域" : "进岛区域");
            ImGui.SetNextItemWidth(innerW);
            var entryIsland = (int)config.EntryIsland;
            if (ImGui.Combo("##OvIsland", ref entryIsland, "南岛（南征之章）\0北岛（北征之章）\0"))
            {
                config.EntryIsland = (EntryIsland)entryIsland;
                if ((config.EntryIsland == EntryIsland.North || config.AfterPot == CompletionAction.SingleWorldDualIsland) &&
                    config.Controller == TreasureController.Assistant)
                    config.Controller = TreasureController.Dynamic;
                changed = true;
            }

            ImGui.Spacing();
            ImGui.TextColored(ColTextSoft, "寻宝执行者");
            ImGui.SameLine();
            HelpMark(config.Controller == TreasureController.Dynamic
                ? "助手自主寻宝：读取原生提示与 160 点位筛选导航；请在 Bocchi 关闭自动开罐后宝箱与搜索二次机会点位。"
                : config.Controller == TreasureController.Bocchi
                    ? "Bocchi 寻宝：请在 Bocchi 开启自动开罐后宝箱与搜索二次机会点位；助手负责蹲点与循环。"
                    : "助手旧路线：仅南岛可用，保留原固定方向路线。");
            var allowAssistant = config.EntryIsland == EntryIsland.South && config.AfterPot != CompletionAction.SingleWorldDualIsland;
            TreasureController[] controllers = allowAssistant
                ? [TreasureController.Dynamic, TreasureController.Bocchi, TreasureController.Assistant]
                : [TreasureController.Dynamic, TreasureController.Bocchi];
            var ctrlIdx = Math.Max(0, Array.IndexOf(controllers, config.Controller));
            var ctrlLabels = allowAssistant ? new[] { "助手自主寻宝", "Bocchi", "旧路线" } : new[] { "助手自主寻宝", "Bocchi 寻宝" };
            if (SegmentedControl("##OvCtrl", ctrlLabels, ref ctrlIdx, innerW))
            {
                config.Controller = controllers[ctrlIdx];
                changed = true;
            }

            if (config.Controller == TreasureController.Dynamic)
            {
                ImGui.Spacing();
                ImGui.TextColored(ColTextSoft, "自主寻宝导航");
                ImGui.SameLine();
                HelpMark("前往罐子 FATE 固定使用 vnavmesh；自主寻宝可选 Navex（支持双导航与北岛避怪）或仅 vnavmesh。");
                var navIdx = (int)config.TreasureNavigation;
                if (SegmentedControl("##OvNav", ["Navex（推荐）", "仅 vnavmesh"], ref navIdx, innerW))
                {
                    config.TreasureNavigation = (Navigator)navIdx;
                    changed = true;
                }
            }

            ImGui.Spacing();
            ImGui.TextColored(ColTextSoft, "岛内罐子选择");
            ImGui.BeginDisabled(config.AfterPot == CompletionAction.SingleWorldDualIsland);
            ImGui.SetNextItemWidth(innerW);
            var sel = (int)config.Selection;
            if (ImGui.Combo("##OvSel", ref sel, "自动计时 + 实际FATE\0固定北罐\0固定南罐\0"))
            {
                config.Selection = (SelectionMode)sel;
                changed = true;
            }
            ImGui.EndDisabled();

            ImGui.Spacing();
            var thirdW = (innerW - 12f) / 3f;
            ImGui.BeginGroup();
            ImGui.TextColored(ColTextMuted, "长等待(秒)");
            ImGui.SetNextItemWidth(thirdW);
            var lw = (int)config.LongWaitSeconds;
            if (ImGui.InputInt("##OvLw", ref lw, 0, 0)) { config.LongWaitSeconds = Math.Clamp(lw, 0, 7200); changed = true; }
            ImGui.EndGroup();
            ImGui.SameLine(0f, 6f);

            ImGui.BeginGroup();
            ImGui.TextColored(ColTextMuted, "提前出发(秒)");
            ImGui.SetNextItemWidth(thirdW);
            var prep = (int)config.PrepositionSeconds;
            if (ImGui.InputInt("##OvPrep", ref prep, 0, 0)) { config.PrepositionSeconds = Math.Clamp(prep, 0, 1800); changed = true; }
            ImGui.EndGroup();
            ImGui.SameLine(0f, 6f);

            ImGui.BeginGroup();
            ImGui.TextColored(ColTextMuted, "整轮时限(秒)");
            ImGui.SetNextItemWidth(thirdW);
            var roundSec = (int)config.TreasureRoundSeconds;
            if (ImGui.InputInt("##OvRound", ref roundSec, 0, 0)) { config.TreasureRoundSeconds = Math.Clamp(roundSec, 0, 7200); changed = true; }
            ImGui.EndGroup();

            ImGui.EndDisabled();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            ImGui.TextColored(ColTextMuted, "前置状态");
            TextColoredWrapped(dependenciesOk == true ? (dependenciesHaveWarning ? ColAmber : ColGreenText) : dependenciesOk == false ? ColAccentHover : ColTextSoft, dependencies);
        }
        EndCard();

        ImGui.SameLine(0f, gap);

        // Right Column: Top 自动化守护 (snug fit) + Bottom 实时运行状态 (fills remaining height)
        var isDynamic = config.Controller == TreasureController.Dynamic;
        var isNavex = isDynamic && config.TreasureNavigation == Navigator.Navex;
        var hasNorth = config.EntryIsland == EntryIsland.North || config.AfterPot == CompletionAction.SingleWorldDualIsland;
        var switchCount = 3 + (isNavex ? 1 : 0) + (isNavex && hasNorth ? 1 : 0);
        const float rightGap = 12f; // ImGui.Spacing() + ItemSpacing.Y
        var guardH = MathF.Min(bodyAvailY - 110f, 54f + switchCount * 44f);
        var liveH = MathF.Max(98f, bodyAvailY - guardH - rightGap);

        ImGui.BeginGroup();
        if (BeginCard("##CardGuard", new Vector2(colW, guardH), "自动化守护", "快捷开关"))
        {
            ImGui.BeginDisabled(engine.Active);

            if (isNavex)
            {
                var fb = config.NavigationFallback;
                if (ToggleSwitch("##OvFb", "双导航容错", "Navex 受阻或未就绪时自动切换 vnavmesh", ref fb))
                { config.NavigationFallback = fb; changed = true; }
                ImGui.Separator();
            }

            if (isNavex && hasNorth)
            {
                var avoid = config.AvoidNorthReroll;
                if (ToggleSwitch("##OvAvoid", "北岛避怪（首箱与续罐）", "线段几何检查 + 危险绕行 + 备用同等校验", ref avoid))
                { config.AvoidNorthReroll = avoid; changed = true; }
                ImGui.Separator();
            }

            var rec = config.AutoRecoverNoTreasure;
            if (ToggleSwitch("##OvRec", "无寻宝自动恢复", "含进岛异常、幻境村坐标核验与 DR 三态退避", ref rec))
            { config.AutoRecoverNoTreasure = rec; changed = true; }
            ImGui.Separator();

            var rev = config.AutoRevive;
            if (ToggleSwitch("##OvRev", "死亡自动返营并继续", "保留剩余候选与开箱进度，不重置 600 秒时限", ref rev))
            { config.AutoRevive = rev; changed = true; }
            ImGui.Separator();

            var mount = config.UseMount;
            if (ToggleSwitch("##OvMount", "长距离移动使用坐骑", "确认实际骑乘后再导航，不中断召唤读条", ref mount))
            { config.UseMount = mount; changed = true; }

            ImGui.EndDisabled();
        }
        EndCard();

        ImGui.Spacing();

        if (BeginCard("##CardLive", new Vector2(colW, liveH), "实时运行状态", AutomationEngine.Label(engine.State)))
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, ColCardInner);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f));
            var innerLiveH = MathF.Max(54f, ImGui.GetContentRegionAvail().Y);
            if (ImGui.BeginChild("##CardLiveInner", new Vector2(-1, innerLiveH), true, ImGuiWindowFlags.AlwaysUseWindowPadding))
            {
                ImGui.TextColored(ColAccent, $"[{AutomationEngine.Label(engine.State)}]");
                ImGui.SameLine();
                ImGui.TextWrapped(engine.Detail);

                var subLine = engine.State is Phase.Entering or Phase.Recovering or Phase.TravelingToCity or Phase.TravelingToVillage
                    ? engine.EntryDetail
                    : engine.State == Phase.Reviving
                        ? engine.RecoveryDetail
                        : engine.State == Phase.BocchiTreasure
                            ? engine.BocchiDetail
                            : config.Controller == TreasureController.Dynamic
                                ? engine.TreasureDetail
                                : engine.CycleDetail;
                TextColoredWrapped(ColTextSoft, subLine);

                ImGui.Spacing();
                ImGui.Separator();
                if (engine.RouteName.Length > 0)
                    TextColoredWrapped(ColTextMuted, $"路线：{engine.RouteName} ({engine.RouteProgress}/{engine.RouteCount})");
                else
                    TextColoredWrapped(ColTextMuted, $"购买状态：{engine.PurchaseDetail}（已核验 {engine.PurchasesCompleted} 笔）");
            }
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
        }
        EndCard();
        ImGui.EndGroup();

        return changed;
    }

    private bool DrawTreasureTab()
    {
        var changed = false;
        var avail = ImGui.GetContentRegionAvail();
        const float gap = 10f;
        var colW = (avail.X - gap) * 0.5f;

        if (config.Controller != TreasureController.Dynamic)
        {
            if (BeginCard("##NotDynamic", new Vector2(avail.X, 150f), "当前非“助手自主寻宝”模式"))
            {
                ImGui.TextWrapped(config.Controller == TreasureController.Bocchi
                    ? "当前寻宝执行者为「Bocchi 寻宝」：寻宝、续罐及危险点均由 Bocchi 自身设置控制。如需使用本页的南北岛回营、双导航与北岛避怪功能，请在「运行总览」切换为「助手自主寻宝」。"
                    : "当前寻宝执行者为「助手旧路线（仅南岛）」：保留原南岛固定方向路线，危险区处理策略可在「恢复与战斗」页调整。");
                ImGui.Spacing();
                ImGui.BeginDisabled(engine.Active);
                if (ImGui.Button("切换为助手自主寻宝##SwitchDyn"))
                {
                    config.Controller = TreasureController.Dynamic;
                    changed = true;
                }
                ImGui.EndDisabled();
            }
            EndCard();
            return changed;
        }

        ImGui.BeginDisabled(engine.Active);

        // Left Column: Reroll & Escape + Ninja Hide
        ImGui.BeginGroup();
        const float leftGap = 12f; // ImGui.Spacing() + ItemSpacing.Y
        var topH = Math.Clamp(avail.Y * 0.54f, 250f, 296f);
        var botH = MathF.Max(180f, avail.Y - topH - leftGap);
        var isNavex = config.TreasureNavigation == Navigator.Navex;
        var hasNorth = config.EntryIsland == EntryIsland.North || config.AfterPot == CompletionAction.SingleWorldDualIsland;
        var north = config.Northern ?? NorthOptions.Default;
        var (nCamp, nWind, nEscape, nSteps, nNinja, nSet, nCombat, nNear, nFar) = north;

        if (BeginCard("##CardReroll", new Vector2(colW, topH), "续罐定位与遇敌脱战", "首箱不套用回营/风脉"))
        {
            var southCamp = config.SouthReturnToCamp;
            if (ToggleSwitch("##TrSouthCamp", "南岛续罐返回营地重新定位", "回营后按方向传送水晶洞窟 / 圣域 / 石塔", ref southCamp))
            { config.SouthReturnToCamp = southCamp; changed = true; }

            if (isNavex && hasNorth)
            {
                ImGui.Separator();
                if (ToggleSwitch("##TrNCamp", "北岛续罐回营地定位并传送", "营地探测后按西/西北/北分区传送水晶", ref nCamp)) changed = true;
                if (nCamp)
                {
                    if (ToggleSwitch("##TrNWind", "西侧续罐尝试风脉上高台", "核验上层落点高度，未上台最多重试一次", ref nWind)) changed = true;
                }
                if (ToggleSwitch("##TrNEscape", "北岛遇敌后尝试脱战", "覆盖首箱与续罐，4 秒无进展自动换向", ref nEscape)) changed = true;

                ImGui.Spacing();
                ImGui.TextColored(ColTextSoft, "北岛续罐近距离补探步数（0～12）");
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                if (ImGui.InputInt("##TrNSteps", ref nSteps)) { nSteps = Math.Clamp(nSteps, 0, 12); changed = true; }
            }
            else
            {
                ImGui.Spacing();
                TextColoredWrapped(ColTextMuted, "北岛续罐选项在「北岛 / 南北轮换」且寻宝导航为 Navex 时启用。");
            }
        }
        EndCard();

        ImGui.Spacing();

        if (BeginCard("##CardNinja", new Vector2(colW, botH), "北岛续罐忍者隐遁（测试）", "仅续罐生效"))
        {
            if (isNavex && hasNorth && config.AvoidNorthReroll)
            {
                if (ToggleSwitch("##TrNinja", "开启危险区切忍者隐遁", "须填写有效套装编号，恢复套装须与原职业一致", ref nNinja))
                    changed = true;
                if (nNinja)
                {
                    ImGui.Spacing();
                    var halfW = (ImGui.GetContentRegionAvail().X - 8f) * 0.5f;

                    ImGui.BeginGroup();
                    ImGui.TextColored(ColTextMuted, "忍者套装 (1～100)");
                    ImGui.SetNextItemWidth(halfW);
                    if (ImGui.InputInt("##NSet", ref nSet, 0, 0)) { nSet = Math.Clamp(nSet, 0, 100); changed = true; }
                    ImGui.EndGroup();
                    ImGui.SameLine(0f, 8f);
                    ImGui.BeginGroup();
                    ImGui.TextColored(ColTextMuted, "恢复套装 (0=自动)");
                    ImGui.SetNextItemWidth(halfW);
                    if (ImGui.InputInt("##NCombat", ref nCombat, 0, 0)) { nCombat = Math.Clamp(nCombat, 0, 100); changed = true; }
                    ImGui.EndGroup();
                    if (engine.Active && engine.NinjaDisabledForRun)
                        TextColoredWrapped(ColAmber, "本次运行已临时禁用自动切忍者。");

                    ImGui.BeginGroup();
                    ImGui.TextColored(ColTextMuted, "准备隐遁距离 (米)");
                    ImGui.SetNextItemWidth(halfW);
                    if (ImGui.InputInt("##NNear", ref nNear, 0, 0)) { nNear = Math.Clamp(nNear, 15, 60); changed = true; }
                    ImGui.EndGroup();
                    ImGui.SameLine(0f, 8f);
                    ImGui.BeginGroup();
                    ImGui.TextColored(ColTextMuted, "恢复职业距离 (米)");
                    ImGui.SetNextItemWidth(halfW);
                    if (ImGui.InputInt("##NFar", ref nFar, 0, 0)) { changed = true; }
                    ImGui.EndGroup();
                }
            }
            else
            {
                TextColoredWrapped(ColTextMuted, "需同时选择 Navex、包含北岛且开启右侧「北岛避怪」后可配置忍者隐遁。");
            }
        }
        EndCard();
        ImGui.EndGroup();

        ImGui.SameLine(0f, gap);

        // Right Column: Avoidance & Dual-Nav Parameters
        if (BeginCard("##CardAvoid", new Vector2(colW, avail.Y), "避怪与双导航参数", isNavex && hasNorth ? "首箱+续罐" : null))
        {
            var innerW = ImGui.GetContentRegionAvail().X;
            ImGui.TextColored(ColTextSoft, "自主寻宝导航");
            var navIdx = (int)config.TreasureNavigation;
            if (SegmentedControl("##TrNav", ["Navex（推荐）", "仅 vnavmesh"], ref navIdx, innerW))
            {
                config.TreasureNavigation = (Navigator)navIdx;
                changed = true;
            }

            if (config.TreasureNavigation == Navigator.Navex)
            {
                ImGui.Spacing();
                var fb = config.NavigationFallback;
                if (ToggleSwitch("##TrFb", "双导航容错（Navex → vnavmesh）", "覆盖南北岛首箱/续罐与脱战地面投影", ref fb))
                { config.NavigationFallback = fb; changed = true; }
            }

            if (isNavex && hasNorth)
            {
                ImGui.Separator();
                var avoid = config.AvoidNorthReroll;
                if (ToggleSwitch("##TrAvoid", "开启北岛避怪（首箱与续罐）", "避让同级/高级/未知等级普通敌人，±6m 高度裁剪", ref avoid))
                { config.AvoidNorthReroll = avoid; changed = true; }

                if (avoid)
                {
                    var showRoute = config.ShowAvoidanceRoute;
                    if (ToggleSwitch("##TrOverlay", "显示避怪路线与估算范围", "画面绘制绿线安全路径与红圈估算危险区", ref showRoute))
                    { config.ShowAvoidanceRoute = showRoute; changed = true; }

                    ImGui.Separator();
                    var margin = config.AggroMargin;
                    ImGui.TextColored(ColTextSoft, $"额外安全距离：{margin:F1} 米");
                    ImGui.SetNextItemWidth(innerW);
                    if (ImGui.SliderFloat("##TrMargin", ref margin, 0f, 12f, "%.1f m"))
                    { config.AggroMargin = Math.Clamp(margin, 0f, 12f); changed = true; }

                    var replan = config.ReplanSeconds;
                    ImGui.TextColored(ColTextSoft, $"重新规划间隔：{replan:F1} 秒");
                    ImGui.SetNextItemWidth(innerW);
                    if (ImGui.SliderFloat("##TrReplan", ref replan, 0.5f, 5f, "%.1f s"))
                    { config.ReplanSeconds = Math.Clamp(replan, 0.5f, 5f); changed = true; }

                    var wait = config.DangerWaitSeconds;
                    ImGui.TextColored(ColTextSoft, "受阻点重试间隔（5～120 秒）");
                    ImGui.SetNextItemWidth(innerW);
                    if (ImGui.InputInt("##TrWait", ref wait))
                    { config.DangerWaitSeconds = Math.Clamp(wait, 5, 120); changed = true; }
                }
            }

            ImGui.Spacing();
            ImGui.Separator();
            TextColoredWrapped(ColTextMuted, "提示：估算范围基于本机 Bocchi 样本，无法保证完全不引怪。前往罐子 FATE 仍需 vnavmesh。");
        }
        EndCard();

        nNear = Math.Clamp(nNear, 15, 60);
        nFar = Math.Clamp(nFar, nNear + 1, 90);
        var updatedNorth = new NorthOptions(nCamp, nWind, nEscape, Math.Clamp(nSteps, 0, 12), nNinja,
            Math.Clamp(nSet, 0, 100), Math.Clamp(nCombat, 0, 100), nNear, nFar);
        if (updatedNorth != north)
        {
            config.Northern = updatedNorth;
            changed = true;
        }

        ImGui.EndDisabled();
        return changed;
    }

    private bool DrawCycleTab()
    {
        var changed = false;
        var avail = ImGui.GetContentRegionAvail();
        const float gap = 10f;
        var shownIsland = engine.Active ? engine.RunningIsland : config.EntryIsland;

        // Top Card: Timer sources
        const float topH = 190f;
        if (BeginCard("##CardTimers", new Vector2(avail.X, topH), $"多源计时总览（{(shownIsland == EntryIsland.North ? "北岛" : "南岛")}）",
            engine.CurrentIslandId != 0 ? $"ID {engine.CurrentIslandId}" : "未确认岛ID"))
        {
            var innerW = ImGui.GetContentRegionAvail().X;
            var boxW = (innerW - 24f) / 4f;

            DrawTimerSourceBox("##TsClock", new Vector2(boxW, 70f), "同岛实测", engine.LocalTimer, ColGreenText);
            ImGui.SameLine(0f, 8f);
            DrawTimerSourceBox("##TsCrowd", new Vector2(boxW, 70f), "Bocchi 众包", engine.CrowdTimer, ColTextSoft);
            ImGui.SameLine(0f, 8f);
            DrawTimerSourceBox("##TsLinker", new Vector2(boxW, 70f), "Eureka Linker", engine.LinkerTimer, ColAccentHover);
            ImGui.SameLine(0f, 8f);
            DrawTimerSourceBox("##TsDr", new Vector2(boxW, 70f), "DR 魔法罐", engine.DrTimer, ColTextSoft);

            ImGui.Spacing();
            TextColoredWrapped(ColAmber, engine.TimerSummary+"  "+engine.TimerReason);
            TextColoredWrapped(ColTextMuted, engine.DualIslandDetail.Length > 0 ? engine.DualIslandDetail : engine.CycleDetail);
        }
        EndCard();

        ImGui.Spacing();

        // Bottom 2-Column Settings (exact remaining height after Spacing)
        var colW = (avail.X - gap) * 0.5f;
        var botH = MathF.Max(220f, ImGui.GetContentRegionAvail().Y);

        ImGui.BeginDisabled(engine.Active);
        if (BeginCard("##CardCycleLeft", new Vector2(colW, botH), "循环方式与出发阈值"))
        {
            var innerW = ImGui.GetContentRegionAvail().X;
            ImGui.TextColored(ColTextSoft, "循环方式");
            ImGui.SameLine();
            HelpMark("固定岛循环仅在所选南岛或北岛重进；南北岛轮换在两岛间独立计数并在额度用尽后比较返回更早刷新的岛。");
            var modeIdx = config.AfterPot == CompletionAction.SingleWorldDualIsland ? 1 : 0;
            if (SegmentedControl("##CyMode", ["固定岛循环", "南北岛轮换"], ref modeIdx, innerW))
            {
                config.AfterPot = modeIdx == 1 ? CompletionAction.SingleWorldDualIsland : CompletionAction.SingleWorldCycle;
                if (config.AfterPot == CompletionAction.SingleWorldDualIsland)
                {
                    if (config.Controller == TreasureController.Assistant) config.Controller = TreasureController.Dynamic;
                    config.Selection = SelectionMode.Linker;
                }
                changed = true;
            }

            ImGui.Spacing();
            var halfW = (innerW - 8f) * 0.5f;

            ImGui.BeginGroup();
            ImGui.TextColored(ColTextSoft, "提前出发（秒，0～1800）");
            ImGui.SetNextItemWidth(halfW);
            var lead = (int)config.PrepositionSeconds;
            if (ImGui.InputInt("##CyLead", ref lead, 30, 60)) { config.PrepositionSeconds = Math.Clamp(lead, 0, 1800); changed = true; }
            ImGui.EndGroup();
            ImGui.SameLine(0f, 8f);

            ImGui.BeginGroup();
            ImGui.TextColored(ColTextSoft, "长等待阈值（秒，0～7200）");
            ImGui.SetNextItemWidth(halfW);
            var lw = (int)config.LongWaitSeconds;
            if (ImGui.InputInt("##CyLw", ref lw, 60, 300)) { config.LongWaitSeconds = Math.Clamp(lw, 0, 7200); changed = true; }
            ImGui.EndGroup();

            ImGui.Spacing();
            ImGui.TextColored(ColTextSoft, "最多完成次数（0 = 不限）");
            ImGui.SameLine();
            HelpMark("重进重试不计入完成次数；达到设定上限后停止。重试上限本身不会停止插件。");
            ImGui.SetNextItemWidth(innerW);
            var maxR = config.MaxRounds;
            if (ImGui.InputInt("##CyMaxR", ref maxR)) { config.MaxRounds = Math.Clamp(maxR, 0, 9999); changed = true; }

            ImGui.Spacing();
            TextColoredWrapped(ColTextMuted, $"预计刷新前 {config.PrepositionSeconds / 60:0.##} 分钟开始传送蹲点；Bocchi 的蹲点时间不控制助手出发。");
        }
        EndCard();

        ImGui.SameLine(0f, gap);

        if (BeginCard("##CardCycleRight", new Vector2(colW, botH), "重试预算与副本 ID"))
        {
            var innerW = ImGui.GetContentRegionAvail().X;
            ImGui.TextColored(ColTextSoft, config.AfterPot == CompletionAction.SingleWorldDualIsland
                ? "每个区域重试上限（0～100）" : "每轮找岛重试上限（0～100）");
            ImGui.SameLine();
            HelpMark("首次进岛及首箱和全部续罐结束后评估等待。超过阈值按次数重进，预计刷新提前则留岛，填 0 跳过普通重试。");
            ImGui.SetNextItemWidth(innerW);
            var retries = config.ReentryRetries;
            if (ImGui.InputInt("##CyRetries", ref retries)) { config.ReentryRetries = Math.Clamp(retries, 0, 100); changed = true; }

            if (config.AfterPot == CompletionAction.SingleWorldDualIsland)
            {
                ImGui.Spacing();
                ImGui.TextColored(ColTextSoft, "比较返回后额外重试次数（0～100）");
                ImGui.SameLine();
                HelpMark("两边额度用尽后若另一边更早刷新则返回一次；若匹配到不同副本ID且等待更晚，只在返回区域额外重试。");
                ImGui.SetNextItemWidth(innerW);
                var extra = config.ComparisonRetries;
                if (ImGui.InputInt("##CyExtra", ref extra)) { config.ComparisonRetries = Math.Clamp(extra, 0, 100); changed = true; }
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextColored(ColTextSoft, "DR 副本 ID 与本岛重进统计");
            ImGui.TextWrapped(drIslandDetail);
            TextColoredWrapped(ColTextMuted, engine.IslandDetail);
        }
        EndCard();
        ImGui.EndDisabled();

        return changed;
    }

    private bool DrawRecoveryTab()
    {
        var changed = false;
        var avail = ImGui.GetContentRegionAvail();
        const float gap = 10f;
        var colW = (avail.X - gap) * 0.5f;

        ImGui.BeginDisabled(engine.Active);

        // Left Card: 自动恢复、复活与整轮超时
        if (BeginCard("##CardRecLeft", new Vector2(colW, avail.Y), "自动恢复、复活与超时"))
        {
            var innerW = ImGui.GetContentRegionAvail().X;

            var rec = config.AutoRecoverNoTreasure;
            if (ToggleSwitch("##RcAuto", "无寻宝状态时记录问题并自动恢复", "含进岛超时退避、幻境村坐标核验与传送失败恢复", ref rec,
                "持有财宝状态时保护当前寻宝不退岛；进岛超时达到单批上限后延长退避继续重试，不永久停机。"))
            { config.AutoRecoverNoTreasure = rec; changed = true; }

            ImGui.Separator();

            var rev = config.AutoRevive;
            if (ToggleSwitch("##RcRevive", "死亡后自动返回营地并继续", "确认死亡窗口后返营，复活后保留候选继续探测", ref rev))
            { config.AutoRevive = rev; changed = true; }

            ImGui.Separator();
            ImGui.Spacing();

            ImGui.TextColored(ColTextSoft, "整轮寻宝超时退岛（秒，0 = 关闭）");
            ImGui.SameLine();
            HelpMark("默认 600 秒。从 FATE 结束开始计时，首箱、续罐、绕行、切导航与复活共用此上限；超时等待脱战和导航停止后放弃本轮退岛。");
            ImGui.SetNextItemWidth(innerW);
            var limit = (int)config.TreasureRoundSeconds;
            if (ImGui.InputInt("##RcLimit", ref limit, 60, 120)) { config.TreasureRoundSeconds = Math.Clamp(limit, 0, 7200); changed = true; }

            ImGui.Spacing();
            ImGui.TextColored(ColTextSoft, config.Controller == TreasureController.Dynamic
                ? "自主寻宝单箱超时（分钟，1～120）" : "危险区手动等待（分钟，1～120）");
            ImGui.SetNextItemWidth(innerW);
            var manualMin = Math.Clamp((int)(config.ManualWaitSeconds / 60), 1, 120);
            if (ImGui.SliderInt("##RcManual", ref manualMin, 1, 120, "%d 分钟"))
            { config.ManualWaitSeconds = manualMin * 60; changed = true; }

            ImGui.Spacing();
            ImGui.TextColored(ColTextSoft, "危险区策略（仅助手旧路线）");
            ImGui.BeginDisabled(config.Controller != TreasureController.Assistant);
            ImGui.SetNextItemWidth(innerW);
            var danger = (int)config.Danger;
            if (ImGui.Combo("##RcDanger", ref danger, "显示场标并等待手动\0放弃并退岛\0"))
            { config.Danger = (DangerPolicy)danger; changed = true; }
            ImGui.EndDisabled();

            ImGui.Spacing();
            ImGui.Separator();
            TextColoredWrapped(ColTextMuted, $"累计记录：自动恢复 {engine.RecoveryCount} 次 ｜ 观察到复活 {engine.DeathsRecovered} 次 ｜ 返营请求 {engine.ReviveRequestsIssued} 次");
        }
        EndCard();

        ImGui.SameLine(0f, gap);

        // Right Card: 坐骑与战斗插件联动
        if (BeginCard("##CardBattleRight", new Vector2(colW, avail.Y), "坐骑与战斗联动", "罐子战斗由 Bocchi 负责"))
        {
            var mount = config.UseMount;
            if (ToggleSwitch("##BtMount", "长距离移动使用坐骑", "确认实际骑乘状态后再发导航，不打断读条", ref mount))
            { config.UseMount = mount; changed = true; }
            ImGui.Separator();

            var bmr = config.UseBossMod;
            if (ToggleSwitch("##BtBmr", "启动 BMR AI", "战斗交接时启用 /bmrai，结束时关闭", ref bmr))
            { config.UseBossMod = bmr; changed = true; }
            ImGui.Separator();

            var occs = config.UseOccs;
            if (ToggleSwitch("##BtOccs", "战斗联动 /occs", "战斗时发送 /occs on，结束时发送 off", ref occs))
            { config.UseOccs = occs; changed = true; }
            ImGui.Separator();

            var ae = config.DisableAeTargetSelector;
            if (ToggleSwitch("##BtAe", "战斗前关闭 AE 自动选目标", "进战前发送 /aeTargetSelector，避免选错目标", ref ae))
            { config.DisableAeTargetSelector = ae; changed = true; }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextColored(ColTextSoft, "当前模式联动要求");
            ImGui.TextWrapped(config.Controller == TreasureController.Dynamic
                ? "自主寻宝：请在 Bocchi 关闭「自动开罐后宝箱」「搜索二次机会点位」「活动间隙自动寻宝」「自动副本轮换」；保留 FATE、魔法罐优先及北岛两个魔法罐 FATE。"
                : config.Controller == TreasureController.Bocchi
                    ? "Bocchi 模式：请在 Bocchi 开启 FATE、魔法罐优先、自动开罐后宝箱、搜索二次机会点位；关闭活动间隙自动寻宝与自动副本轮换。"
                    : "旧路线模式：Bocchi 仅负责战斗，请关闭 Bocchi 自动开罐后宝箱，并停止其他独立寻宝脚本。");
            ImGui.Spacing();
            TextColoredWrapped(ColTextMuted, "副本外启动路线：Lifestream 传图莱尤拉主水晶 → 都市传送网到幻境村 → DR 进岛；已在村内或岛内自动跳过。");
        }
        EndCard();

        ImGui.EndDisabled();
        return changed;
    }

    private void DrawLogsTab()
    {
        var showChat = config.ShowChatMessages;
        if (ToggleSwitch("##ShowChatMessages", "在游戏聊天栏显示罐子助手运行信息",
            "关闭后也会隐藏警告和报错，运行记录与日志文件照常保留。", ref showChat))
        {
            config.ShowChatMessages = showChat;
            requests.Enqueue(("save", null));
        }
        ImGui.Spacing();
        var avail = ImGui.GetContentRegionAvail();

        // Top Diagnostic Card
        const float topH = 182f;
        if (BeginCard("##CardDiag", new Vector2(avail.X, topH), "实时诊断与 DR 状态", $"DR:{DrTaskShort(engine.LastDrTask.State)}"))
        {
            TextColoredWrapped(ColTextSoft, $"原生财宝提示：方向 {directionEvents} 次 ｜ 发现财宝 {foundEvents} 次 ｜ 自动恢复 {engine.RecoveryCount} 次 ｜ 复活 {engine.DeathsRecovered} 次");
            TextColoredWrapped(ColTextMuted, $"进岛诊断：{engine.EntryDetail}");
            TextColoredWrapped(ColTextMuted, $"DR 状态：{engine.LastDrTask.State}（{engine.LastDrTask.Detail}）");
            TextColoredWrapped(ColTextMuted, $"商店底层诊断：{CurrencyBackendDetail}");
            TextColoredWrapped(ColTextMuted, $"日志文件：{logPath}");
        }
        EndCard();

        ImGui.Spacing();

        var botH = MathF.Max(100f, ImGui.GetContentRegionAvail().Y);
        if (BeginCard("##CardRecent", new Vector2(avail.X, botH), "最近运行记录"))
        {
            if (engine.CurrentRoute is { DangerPoints.Length: > 0 } route && ImGui.CollapsingHeader("当前旧路线危险点坐标"))
            {
                for (var i = 0; i < route.DangerPoints.Length; i++)
                    ImGui.TextColored(ColAmber, $"{i + 1}: {route.DangerPoints[i].Position}");
                ImGui.Separator();
            }

            var lines = recent.ToArray();
            if (lines.Length == 0)
            {
                ImGui.TextColored(ColTextMuted, "暂无运行记录。");
            }
            else
            {
                for (var i = lines.Length - 1; i >= 0; i--)
                {
                    var line = lines[i];
                    var col = line.Contains("超时") || line.Contains("失败") || line.Contains("异常") || line.Contains("错误")
                        ? ColAmber : ColTextSoft;
                    ImGui.TextColored(col, "• ");
                    ImGui.SameLine(0f, 4f);
                    ImGui.TextWrapped(line);
                }
            }
        }
        EndCard();
    }

    private void DrawCompactWindow()
    {
        var compactSize = new Vector2(360f, 152f);
        if (pendingResize)
        {
            ImGui.SetNextWindowSize(compactSize, ImGuiCond.Always);
            pendingResize = false;
        }
        else
        {
            ImGui.SetNextWindowSize(compactSize, ImGuiCond.Always);
        }

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

        var (stCol, _, stBorder, stLabel) = GetStatusVisual();
        ImGui.PushStyleColor(ImGuiCol.Border, engine.Active ? stBorder : ColBorder);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 11f));

        if (!ImGui.Begin("新月岛罐子助手 1.0.0.10###CrescentPotBridge", ref visible, flags))
        {
            ImGui.End();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
            return;
        }

        try
        {
            var dl = ImGui.GetWindowDrawList();
            var width = ImGui.GetContentRegionAvail().X;
            var shownIsland = engine.Active ? engine.RunningIsland : config.EntryIsland;
            var islandShort = shownIsland == EntryIsland.North ? "北岛" : "南岛";

            // Row 1: Status dot + Phase + Island badge + Expand button
            var row1Pos = ImGui.GetCursorScreenPos();
            dl.AddCircleFilled(row1Pos + new Vector2(5f, 10f), 4.5f, ImGui.GetColorU32(stCol));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 16f);
            ImGui.TextUnformatted(engine.Active ? TruncateText(stLabel, 11) : "罐子助手 · 未运行");

            ImGui.SameLine(0f, 8f);
            if (engine.Active)
            {
                ImGui.TextColored(stCol, $"[{islandShort}]");
            }
            else
            {
                ImGui.TextColored(ColTextMuted, "v1.0.0.10");
            }

            ImGui.SameLine(14f + width - 44f);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6f, 2f));
            if (ImGui.Button("展开##ExpandMini", new Vector2(44f, 22f)))
            {
                compactUi = false;
                pendingResize = true;
            }
            ImGui.PopStyleVar();

            ImGui.Separator();
            ImGui.Spacing();

            // Row 2: Contextual primary telemetry line
            if (!engine.Active)
            {
                var modeLabel = config.AfterPot == CompletionAction.SingleWorldDualIsland
                    ? $"南北轮换 · 优先{islandShort}"
                    : $"固定{islandShort}循环";
                ImGui.TextColored(ColTextSoft, modeLabel);
                var badgeText = dependenciesOk == true ? (dependenciesHaveWarning ? "前置 ⚠" : "前置 ✓") : dependenciesOk == false ? "前置缺失" : "待检查";
                var badgeCol = dependenciesOk == true ? (dependenciesHaveWarning ? ColAmber : ColGreenText) : dependenciesOk == false ? ColAccentHover : ColTextMuted;
                var bW = ImGui.CalcTextSize(badgeText).X;
                ImGui.SameLine(14f + width - bW);
                ImGui.TextColored(badgeCol, badgeText);
            }
            else if (engine.State is Phase.Entering or Phase.Recovering or Phase.Reviving or Phase.TravelingToCity or Phase.TravelingToVillage)
            {
                var summary = engine.State == Phase.Reviving ? engine.RecoveryDetail : engine.EntryDetail;
                ImGui.TextColored(ColAmber, TruncateText(summary, 22));
                var drTag = $"DR:{DrTaskShort(engine.LastDrTask.State)}";
                ImGui.SameLine(14f + width - ImGui.CalcTextSize(drTag).X);
                ImGui.TextColored(engine.LastDrTask.State == DrTaskState.Busy ? ColAmber : ColGreenText, drTag);
            }
            else if (config.Controller == TreasureController.Dynamic && engine.CandidateCount > 0)
            {
                ImGui.TextColored(ColText, $"候选 {engine.CandidateCount}（排除 {engine.CandidateExclusions}）");
                var navTag = config.TreasureNavigation.ToString();
                ImGui.SameLine(14f + width - ImGui.CalcTextSize(navTag).X);
                ImGui.TextColored(ColTextMuted, navTag);
            }
            else
            {
                var idLabel = engine.CurrentIslandId != 0 ? $"岛 ID {engine.CurrentIslandId}" : $"{islandShort}待命";
                ImGui.TextColored(ColTextSoft, idLabel);
                var pred = ShortPredictionSummary();
                ImGui.SameLine(14f + width - ImGui.CalcTextSize(pred).X);
                ImGui.TextColored(ColAmber, pred);
            }

            // Row 3: Compact counters
            ImGui.TextColored(ColTextMuted,
                $"完成 {engine.RoundsCompleted} ｜ 开箱 {engine.CoffersOpened} ｜ 恢复 {engine.RecoveryCount} ｜ 复活 {engine.DeathsRecovered}");

            ImGui.Spacing();

            // Row 4: Action buttons (exact existing actions)
            if (!engine.Active)
            {
                var startW = width - 98f;
                ImGui.PushStyleColor(ImGuiCol.Button, ColAccent);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColAccentHover);
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColAccent);
                ImGui.PushStyleColor(ImGuiCol.Text, ColDarkText);
                if (ImGui.Button("启动##MiniStart", new Vector2(startW, 28f)))
                    requests.Enqueue(("start", config.Options()));
                ImGui.PopStyleColor(4);

                ImGui.SameLine(0f, 8f);
                if (ImGui.Button("检查前置##MiniCheck", new Vector2(90f, 28f)))
                    requests.Enqueue(("check", null));
            }
            else
            {
                var stopW = (width - 8f) * 0.45f;
                var exitW = width - stopW - 8f;
                ImGui.PushStyleColor(ImGuiCol.Button, ColRed);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColRedHover);
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColRed);
                ImGui.PushStyleColor(ImGuiCol.Text, ColText);
                if (ImGui.Button("停止##MiniStop", new Vector2(stopW, 28f)))
                    requests.Enqueue(("stop", null));
                ImGui.PopStyleColor(4);

                ImGui.SameLine(0f, 8f);
                if (engine.ExitRequested)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, ColAmberBg);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColAmberBg);
                    ImGui.PushStyleColor(ImGuiCol.Border, ColAmberBorder);
                    ImGui.PushStyleColor(ImGuiCol.Text, ColAmber);
                    ImGui.Button("已预约本轮后退岛##MiniExitQueued", new Vector2(exitW, 28f));
                    ImGui.PopStyleColor(4);
                }
                else
                {
                    if (ImGui.Button("完成本轮后退岛##MiniExit", new Vector2(exitW, 28f)))
                        requests.Enqueue(("exit", null));
                }
            }
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
        }
    }

    // --- Reusable UI Helpers (pure ImGui + ImDrawList) ---

    private static bool BeginCard(string id, Vector2 size, string? title, string? rightBadge = null)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 11f));
        var open = ImGui.BeginChild(id, size, true, ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (open && !string.IsNullOrEmpty(title))
        {
            var innerW = ImGui.GetContentRegionAvail().X;
            ImGui.TextUnformatted(title);
            if (!string.IsNullOrEmpty(rightBadge))
            {
                var bW = ImGui.CalcTextSize(rightBadge).X;
                ImGui.SameLine(14f + innerW - bW);
                ImGui.TextColored(ColTextMuted, rightBadge);
            }
            ImGui.Spacing();
        }
        return open;
    }

    private static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private static void DrawKpiCard(string id, Vector2 size, string label, string value, string sub, Vector4 accent, float fillRatio)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 8f));
        if (ImGui.BeginChild(id, size, true, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var availX = ImGui.GetContentRegionAvail().X;
            ImGui.TextColored(ColTextMuted, label);
            var valSize = ImGui.CalcTextSize(value);
            ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX() + 4f, 12f + availX - valSize.X));
            ImGui.TextColored(accent, value);
            ImGui.TextColored(ColTextMuted, sub);

            var dl = ImGui.GetWindowDrawList();
            var p = ImGui.GetCursorScreenPos();
            var barW = availX;
            dl.AddRectFilled(p, p + new Vector2(barW, 3f), ImGui.GetColorU32(ColDivider), 1.5f);
            dl.AddRectFilled(p, p + new Vector2(barW * Math.Clamp(fillRatio, 0f, 1f), 3f), ImGui.GetColorU32(accent), 1.5f);
            ImGui.Dummy(new Vector2(barW, 4f));
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private static void DrawTimerSourceBox(string id, Vector2 size, string title, string detail, Vector4 titleCol)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColCardInner);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 7f));
        if (ImGui.BeginChild(id, size, true, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar))
        {
            ImGui.TextColored(titleCol, title);
            ImGui.TextWrapped(detail);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    private static bool ToggleSwitch(string id, string title, string subtitle, ref bool value, string? tooltip = null)
    {
        var availX = ImGui.GetContentRegionAvail().X;
        var start = ImGui.GetCursorScreenPos();
        const float toggleW = 36f;
        const float toggleH = 19f;
        const float rowH = 34f;

        var changed = false;
        if (ImGui.InvisibleButton(id, new Vector2(availX, rowH)))
        {
            value = !value;
            changed = true;
        }

        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        var alpha = ImGui.GetStyle().Alpha;

        var titleCol = ColText with { W = ColText.W * alpha };
        var subCol = ColTextMuted with { W = ColTextMuted.W * alpha };
        dl.AddText(start + new Vector2(0f, 1f), ImGui.GetColorU32(titleCol), title);
        dl.AddText(start + new Vector2(0f, 17f), ImGui.GetColorU32(subCol), subtitle);

        var tPos = new Vector2(start.X + availX - toggleW, start.Y + (rowH - toggleH) * 0.5f);
        var trackCol = value
            ? (hovered ? ColAccentHover : ColAccent)
            : (hovered ? new Vector4(0.29f, 0.25f, 0.36f, 1f) : new Vector4(0.23f, 0.20f, 0.29f, 1f));
        trackCol.W *= alpha;
        dl.AddRectFilled(tPos, tPos + new Vector2(toggleW, toggleH), ImGui.GetColorU32(trackCol), toggleH * 0.5f);

        var knobX = value ? tPos.X + toggleW - toggleH * 0.5f : tPos.X + toggleH * 0.5f;
        var knobCol = (value ? Vector4.One : ColTextSoft) with { W = alpha };
        dl.AddCircleFilled(new Vector2(knobX, tPos.Y + toggleH * 0.5f), 7f, ImGui.GetColorU32(knobCol));

        if (hovered && !string.IsNullOrEmpty(tooltip))
            ImGui.SetTooltip(tooltip);

        return changed;
    }

    private static bool SegmentedControl(string id, string[] labels, ref int selected, float width)
    {
        var changed = false;
        var count = labels.Length;
        if (count == 0) return false;

        var start = ImGui.GetCursorScreenPos();
        const float h = 28f;
        var dl = ImGui.GetWindowDrawList();
        var alpha = ImGui.GetStyle().Alpha;

        ImGui.BeginGroup();
        dl.AddRectFilled(start, start + new Vector2(width, h), ImGui.GetColorU32(ColFrameBg with { W = alpha }), 6f);
        dl.AddRect(start, start + new Vector2(width, h), ImGui.GetColorU32(ColBorder with { W = alpha }), 6f, ImDrawFlags.None, 1f);

        var segW = (width - 6f) / count;
        for (var i = 0; i < count; i++)
        {
            var segMin = new Vector2(start.X + 3f + i * segW, start.Y + 3f);
            var segMax = new Vector2(segMin.X + segW, start.Y + h - 3f);
            ImGui.SetCursorScreenPos(segMin);
            if (ImGui.InvisibleButton($"{id}_{i}", segMax - segMin))
            {
                if (selected != i) { selected = i; changed = true; }
            }
            var hovered = ImGui.IsItemHovered();
            var isSel = selected == i;
            if (isSel)
            {
                dl.AddRectFilled(segMin, segMax, ImGui.GetColorU32(ColAccentPill with { W = alpha }), 4.5f);
                dl.AddRect(segMin, segMax, ImGui.GetColorU32(ColAccentBorder with { W = alpha }), 4.5f, ImDrawFlags.None, 1f);
            }
            else if (hovered)
            {
                dl.AddRectFilled(segMin, segMax, ImGui.GetColorU32(ColFrameHover with { W = alpha }), 4.5f);
            }

            var ts = ImGui.CalcTextSize(labels[i]);
            var textCol = (isSel ? ColText : hovered ? ColTextSoft : ColTextMuted) with { W = alpha };
            dl.AddText(new Vector2(segMin.X + (segW - ts.X) * 0.5f, segMin.Y + ((segMax.Y - segMin.Y) - ts.Y) * 0.5f),
                ImGui.GetColorU32(textCol), labels[i]);
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, h));
        ImGui.EndGroup();
        return changed;
    }

    private static void TextColoredWrapped(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    private static void HelpMark(string tip)
    {
        ImGui.TextColored(ColTextMuted, "(?)");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(340f);
            ImGui.TextUnformatted(tip);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }

    private (Vector4 Color, Vector4 Bg, Vector4 Border, string Label) GetStatusVisual() => engine.State switch
    {
        Phase.Idle or Phase.Completed => (ColTextMuted, ColCardInner, ColBorder, AutomationEngine.Label(engine.State)),
        Phase.Faulted => (ColAccentHover, ColRedBg, ColRedBorder, AutomationEngine.Label(engine.State)),
        Phase.Recovering or Phase.Reviving or Phase.TreasureBlocked or Phase.ReturningFromIsland or Phase.AbandoningTreasure =>
            (ColAmber, ColAmberBg, ColAmberBorder, AutomationEngine.Label(engine.State)),
        Phase.Probe or Phase.AwaitingHint or Phase.SearchingCandidates or Phase.Opening or Phase.AfterOpening or Phase.AwaitingSecondChance or Phase.BocchiTreasure =>
            (ColAccent, ColAccentPill, ColAccentBorder, AutomationEngine.Label(engine.State)),
        _ => (ColGreenText, ColGreenBg, ColGreenBorder, AutomationEngine.Label(engine.State))
    };

    private string ShortPredictionSummary()
    {
        if(engine.Active && engine.State is Phase.Choosing or Phase.EvaluatingWait)
            return engine.TimerSummary.Split(" · ")[0];
        var p = engine.PredictionDetail;
        if (string.IsNullOrWhiteSpace(p) || p.Contains("尚未确认") || p.Contains("无有效计时"))
            return "待确认";
        var side = p.Contains("北罐") ? "北罐" : p.Contains("南罐") ? "南罐" : "罐子";
        var colon = p.IndexOf(':');
        if (colon >= 2 && colon + 6 <= p.Length)
            return $"{side} {p.Substring(colon - 2, 8)}";
        return TruncateText(p, 12);
    }

    private static string DrTaskShort(DrTaskState state) => state switch
    {
        DrTaskState.Busy => "运行中",
        DrTaskState.Idle => "空闲",
        _ => "未知"
    };

    private static string TruncateText(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + "…";
}
