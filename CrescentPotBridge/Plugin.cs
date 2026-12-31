using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CrescentPotBridge.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace CrescentPotBridge;

public sealed partial class Plugin : IDalamudPlugin, IAutomationHost
{
    [PluginService] internal static IDalamudPluginInterface Pi { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IClientState Client { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IPlayerState Player { get; private set; } = null!;
    [PluginService] internal static ICondition Conditions { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IFateTable Fates { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static ISeStringEvaluator Strings { get; private set; } = null!;
    [PluginService] internal static IDtrBar Dtr { get; private set; } = null!;
    [PluginService] internal static IToastGui Toast { get; private set; } = null!;

    private const string Command = "/potbridge";
    private readonly Configuration config;
    private readonly AutomationEngine engine;
    private readonly ConcurrentQueue<(string Kind, RunOptions? Options)> requests = new();
    private readonly ConcurrentQueue<(TreasureHint Hint, long Run, long Probe, double Time)> hints = new();
    private readonly ConcurrentQueue<string> recent = new();
    private readonly string logPath;
    private readonly string bocchiLogPath;
    private BocchiFarmLog bocchiFarmLog;
    private Task<BocchiFarmSnapshot>? bocchiReadTask;
    private BocchiFarmSnapshot bocchiObservation = new();
    private double nextBocchiRead;
    private readonly DrEntryLog drEntryLog;
    private Task<(bool Aborted, string Detail)>? drLogTask;
    private double nextDrLogRead;
    private bool drEntryAborted;
    private string drEntryDetail = "";
    private LinkerSnapshot linker = new(false, "", [], "尚未读取Eureka Linker。");
    private double nextLinkerRead, nextTick, nextHeartbeat;
    private bool visible = true, disposed;
    private string dependencies = "启动时检查原生魔路、DR、Bocchi、战斗插件及导航。副本外旅行按需检查 Lifestream。";
    private FieldMarker[]? oldMarkers, ownMarkers;
    private bool logFailureReported;
    private double bocchiStopRequested = double.PositiveInfinity, bocchiStopConfirmed = double.NegativeInfinity;
    private uint markersTerritory;
    private readonly HashSet<string> stopMessages = ["[BOCCHI] 非法模式关闭"];
    private int directionEvents, foundEvents;
    private string drIslandDetail = "等待DR副本ID读数。";
    private static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

    public Plugin()
    {
        config = Pi.GetPluginConfig() as Configuration ?? new Configuration();
        if (config.Upgrade()) requests.Enqueue(("save", null));
        Directory.CreateDirectory(Path.Combine(Pi.ConfigDirectory.FullName, "Logs"));
        logPath = Path.Combine(Pi.ConfigDirectory.FullName, "Logs", "CrescentPotBridge.log");
        bocchiLogPath = Path.Combine(Pi.ConfigDirectory.Parent!.Parent!.FullName, "dalamud.log");
        bocchiFarmLog = new(bocchiLogPath);
        drEntryLog = new(bocchiLogPath);
        engine = new AutomationEngine(this,new PotClock(Path.Combine(Pi.ConfigDirectory.FullName,"pot-clock.json"),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),message=>WriteLog("CLOCK",message)));
        LoadBocchiStopMessages();
        if (!Commands.AddHandler(Command, new CommandInfo(OnCommand)
            { HelpMessage = "罐子助手：打开窗口；start启动；stop停止；exit结束本轮并退岛；status状态。" }))
            throw new InvalidOperationException("/potbridge命令被其他插件占用。");
        Framework.Update += OnUpdate;
        Chat.LogMessage += OnLogMessage;
        Chat.ChatMessage += OnChat;
        Toast.ErrorToast += OnErrorToast;
        Client.TerritoryChanged += OnTerritoryChanged;
        Pi.UiBuilder.Draw += Draw;
        Pi.UiBuilder.OpenMainUi += Open;
        Pi.UiBuilder.OpenConfigUi += Open;
        var cycle = config.AfterPot == CompletionAction.SingleWorldDualIsland
            ? $"南北岛轮换，每区重试上限{config.ReentryRetries}次，比较返回后额外重试上限{config.ComparisonRetries}次"
            : $"固定岛循环，每轮重试上限{config.ReentryRetries}次";
        var navigation = config.Controller == TreasureController.Dynamic ? $"自主寻宝导航 {config.TreasureNavigation}。" : "";
        Notify($"罐子助手1.0.0.8已加载，{cycle}，长等待阈值{config.LongWaitSeconds:0}秒。{navigation}未自动启动。");
    }

    private void Open() => visible = true;
    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "start": requests.Enqueue(("start", config.Options())); break;
            case "stop": requests.Enqueue(("stop", null)); break;
            case "exit": requests.Enqueue(("exit", null)); break;
            case "status": requests.Enqueue(("status", null)); break;
            default: visible = true; break;
        }
    }
    private void OnTerritoryChanged(uint territory)
    {
        drPotNotice.Clear();
        EndCrystal("区域变化，放弃旧窗口控制", CrystalFailureKind.SubmittedPending);
        crystalWasOccupied = false;
        crystalSettleUntil = 0;
        crystalDetail = "";
        crystalLastFailure = CrystalFailureKind.None;
        crystalLastSubmitted = false;
        nextLinkerRead = 0;
        linker = new(false, "", [], "区域变化后重新读取计时。");
        hints.Clear();
    }
    private void OnLogMessage(ILogMessage message)
    {
        if (disposed || message.LogMessageId is not (>= 10985 and <= 10989 or 10993 or 10994 or 10995)) return;
        try
        {
            // Evaluate the game's own switch expression. Do not assume numeric compass indices.
            var hint = message.LogMessageId is 10993 or 10995 ? new TreasureHint(HintKind.Expired) : message.LogMessageId == 10994 ? new TreasureHint(HintKind.SecondChance) : message.LogMessageId == 10985 ? new TreasureHint(HintKind.Found) :
                HintParser.FromText(Strings.EvaluateFromLogMessage(message.LogMessageId, message.Parameters.ToArray()).ExtractText());
            if (hint == null) return;
            if (hint.Kind == HintKind.Direction) hint = hint with { Distance = (DistanceBand)(message.LogMessageId-10985) };
            if (config.Controller == TreasureController.Dynamic)
                WriteLog("HINT",$"原生消息={message.LogMessageId}; kind={hint.Kind}; direction={hint.Direction}; distance={hint.Distance}; run={engine.RunId}; probe={engine.ProbeId}; state={engine.State}");
            hints.Enqueue((hint, engine.RunId, engine.ProbeId, Now));
        }
        catch (Exception ex) { Log.Warning(ex, "解析原生财宝事件失败。"); }
    }
    private void LoadBocchiStopMessages()
    {
        try
        {
            var root = Pi.ConfigDirectory.Parent?.Parent;
            if (root == null) return;
            var directory = Path.Combine(root.FullName,"installedPlugins","BOCCHI");
            if (!Directory.Exists(directory)) return;
            foreach (var file in Directory.EnumerateFiles(directory,"modules.automator.json",SearchOption.AllDirectories))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                if (document.RootElement.TryGetProperty("modules",out var modules) && modules.TryGetProperty("automator",out var automator) &&
                    automator.TryGetProperty("messages",out var messages) && messages.TryGetProperty("off",out var off) && off.GetString() is {Length:>0} text)
                    stopMessages.Add(text);
            }
        }
        catch (Exception ex) { Log.Warning(ex,"读取Bocchi停止提示的语言表失败，保留中文匹配。"); }
    }
    private void OnChat(IHandleableChatMessage message)
    {
        if (disposed) return;
        var text = message.OriginalMessage.ExtractText().Trim();
        if(text.Contains("当前副本区将在", StringComparison.Ordinal))
            ObserveDrNotice((ushort)message.LogKind,message.OriginalSender.ToString(),text);
        if (crystal != null && message.LogKind == XivChatType.ErrorMessage)
            OnCrystalErrorText(text);
        if(config.Controller==TreasureController.Dynamic && engine.Active &&
            PotReward.IsSelfReward((ushort)message.LogKind,(byte)message.SourceKind,(byte)message.TargetKind,text,Objects.LocalPlayer?.Name.ToString() ?? ""))
        {
            var kind=PotReward.IsIslandCoin(Client.TerritoryType,text) ? HintKind.IslandReward : HintKind.Reward;
            WriteLog("REWARD",$"本人奖励，来源待核对；kind={kind}; channel={(ushort)message.LogKind}; state={engine.State}; run={engine.RunId}; probe={engine.ProbeId}");
            hints.Enqueue((new(kind),engine.RunId,engine.ProbeId,Now));
        }
        if (!stopMessages.Contains(text) || Now < Volatile.Read(ref bocchiStopRequested)) return;
        Volatile.Write(ref bocchiStopConfirmed,Now);
        WriteLog("HANDOFF","收到本次Bocchi关闭完成提示；仍需导航空闲及实际战后状态。");
    }
    public bool BattleStopConfirmed => Volatile.Read(ref bocchiStopConfirmed) >= Volatile.Read(ref bocchiStopRequested) && !NavigationBusy;
    private GameSnapshot Snapshot()
    {
        var player = Objects.LocalPlayer;
        var running=Fates.Where(f=>PotZones.IsAnyPot(f.FateId) && f.State==FateState.Running)
            .Select(f=>new PotStart(f.FateId,f.StartTimeEpoch)).ToArray();
        var fates=running.Select(f=>f.FateId).Distinct().ToArray();
        return new(Client.IsLoggedIn, player != null && Player.IsLoaded, Client.TerritoryType, Player.ContentId,
            player is { CurrentHp: 0 }, Conditions[ConditionFlag.InCombat], player?.IsCasting ?? false,
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51], Conditions[ConditionFlag.Mounted],
            player?.Position ?? Vector3.Zero, player?.StatusList.Any(s => s.StatusId == 1531) ?? false, fates,
            Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.BoundByDuty56] || Conditions[ConditionFlag.BoundByDuty95],
            Client.TerritoryType == AutomationEngine.City && player != null && Objects.Any(o => o != null && o.IsValid() &&
                o.ObjectKind == ObjectKind.Aetheryte && Vector3.Distance(o.Position,player.Position) <= 30),
            ReadDrIslandId(),running.Length==1?running[0]:null);
    }
    private uint ReadDrIslandId()
    {
        if (!Client.IsLoggedIn || !Player.IsLoaded || !AutomationEngine.IsIsland(Client.TerritoryType) ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])
        { drIslandDetail = "当前不在已加载的新月岛内。"; return 0; }
        try
        {
            // Entries is read-only. Do not Get/Create/Remove DR's entry or invoke its click callback.
            var entry = Dtr.Entries.FirstOrDefault(e => e.Title == DrIslandId.EntryTitle);
            var id = entry is { Shown: true } ? DrIslandId.Parse(entry.Text?.TextValue) : 0;
            drIslandDetail = id != 0 ? $"DR副本ID原始读数：{id}，需连续稳定后确认。" :
                "未读到DR副本ID，请确认开启“自动显示特殊场景探索副本 ID”；本岛次数暂不猜测。";
            return id;
        }
        catch(Exception ex)
        { drIslandDetail = "DR副本ID暂不可读：" + ex.Message; return 0; }
    }
    private void OnUpdate(IFramework framework)
    {
        if (disposed) return;
        var now = Now;
        try
        {
            while (requests.TryDequeue(out var request))
            {
                switch (request.Kind)
                {
                    case "start": hints.Clear(); engine.Start(Snapshot(), request.Options ?? config.Options(), now); break;
                    case "stop": drEntryLog.Disarm(); drEntryAborted = false; drEntryDetail = ""; engine.Stop(now); hints.Clear(); break;
                    case "exit": engine.RequestExit(); break;
                    case "status": Notify($"{AutomationEngine.Label(engine.State)}：{engine.Detail}"); break;
                    case "check": dependenciesOk = CheckDependencies(config.Options(), true,
                        !AutomationEngine.IsIsland(Client.TerritoryType) && Client.TerritoryType != AutomationEngine.Village, out dependencies); break;
                    case "bocchi": SendCommand("/bocchicfg"); break;
                    case "linker": SendCommand("/el"); break;
                    case "save": Pi.SavePluginConfig(config); break;
                }
            }
            if (now < nextTick) return;
            nextTick = now + .1;
            PollCurrencyService(now);
            var game = Snapshot();
            if(!game.LoggedIn)drPotNotice.Clear();
            else drPotNotice.Observe(game.Territory,game.ZoneServerId,game.ActiveFates.Length!=0);
            if(visible || engine.Active)RefreshCurrencyDisplay(now);
            if (visible || engine.Active) linker = ReadLinker();
            if (engine.Active && drEntryLog.IsArmed) PollDrEntryLog(now);
            // Consume queued expiry/continuation before a missing box or a transient
            // status change can settle the old request in this same frame.
            if(engine.State is Phase.Opening or Phase.AwaitingSecondChance &&
                game.Ready && game.LoggedIn && !game.Dead && !game.Zoning &&
                game.Territory==PotZones.For(engine.RunningIsland).Territory)
                DrainTreasureHints(now);
            engine.Tick(game, now, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            DrainTreasureHints(now);
            if (crystal != null) PollCrystal(now);
            if (engine.Active && now >= nextHeartbeat)
            {
                nextHeartbeat = now + 30;
                WriteLog("STATE", string.Create(CultureInfo.InvariantCulture,
                    $"{engine.State}; territory={game.Territory}; drIsland={game.ZoneServerId}; island={engine.IslandDetail}; cycle={engine.CycleDetail}; retries={engine.ReentriesAttempted}; pos={game.Position}; buff1531={game.HasTreasureStatus}; mounted={game.Mounted}; combat={game.InCombat}; casting={game.Casting}; dead={game.Dead}; fates={string.Join(',',game.ActiveFates)}; route={engine.RouteName}:{engine.RouteProgress}/{engine.RouteCount}; linker={linker.Detail}; timers={string.Join(';',linker.Timers.Select(t=>$"{t.FateId}:spawn={t.SpawnTime},lastSeen={t.LastSeenAlive},alive={t.Alive}"))}; recoveries={engine.RecoveryCount}; revivedObserved={engine.DeathsRecovered}; reviveRequests={engine.ReviveRequestsIssued}; recovery={engine.RecoveryDetail}; entry={engine.EntryDetail}; drTask={engine.LastDrTask.State}; treasure={engine.TreasureDetail}; clock={engine.ClockDetail}; crowd={engine.CrowdDetail}; drTimer={engine.DrTimer}; consensus={engine.TimerSummary} {engine.TimerReason}; prediction={engine.PredictionDetail}; dual={engine.DualIslandDetail}; bocchi={engine.BocchiDetail}; purchases={engine.PurchasesCompleted}; purchase={engine.PurchaseDetail}; balances={string.Join(',',CurrencyProfile.All.Select(p=>$"{p.Wallet}:{purchaseDisplay.Balance(p.Wallet)}"))}"));
            }
        }
        catch (Exception ex)
        {
            WriteLog("ERROR", ex.ToString()); Log.Error(ex, "罐子助手主循环异常。");
            engine.Fault(now, "主循环异常：" + ex.Message);
        }
    }

    public LinkerSnapshot ReadLinker()
    {
        if (Now < nextLinkerRead) return linker;
        nextLinkerRead = Now + 1;
        try
        {
            var version = Pi.GetIpcSubscriber<int>("EurekaLinker.ApiVersion").InvokeFunc();
            if (version != 1) return linker = new(false, "", [], $"Eureka Linker IPC版本{version}尚未适配。");
            var key = Pi.GetIpcSubscriber<string>("EurekaLinker.Pot.GetInstanceKey").InvokeFunc() ?? "";
            var rows = Pi.GetIpcSubscriber<(uint FateId, long SpawnTime, long LastSeenAlive, bool Alive)[]>("EurekaLinker.Pot.GetTimers").InvokeFunc();
            return linker = new(true, key, rows?.Select(x => new TimerObservation(x.FateId,x.SpawnTime,x.LastSeenAlive,x.Alive)).ToArray() ?? [],
                $"IPC v1已连接；{rows?.Length ?? 0}条计时；{(key.Length == 0 ? "跟踪记录指纹未知" : "跟踪记录指纹已取得")}");
        }
        catch (Exception ex)
        {
            return linker = new(false, "", [], "Eureka Linker计时IPC不可用：" + ex.Message);
        }
    }
    public bool CheckDependencies(RunOptions options, bool entry, bool needsCityTravel, out string error)
    {
        var islandName = options.AfterPot == CompletionAction.SingleWorldDualIsland ? "南北岛轮换" : options.EntryIsland == EntryIsland.South ? "南岛" : "北岛";
        if (options.AfterPot == CompletionAction.SingleWorldDualIsland && options.Selection != SelectionMode.Linker)
        { error = "南北岛轮换请选择自动计时 + 实际FATE。"; return false; }
        if ((options.EntryIsland == EntryIsland.North || options.AfterPot == CompletionAction.SingleWorldDualIsland) && options.Controller == TreasureController.Assistant)
        { error = "北岛及南北岛轮换请选择Bocchi或助手自主寻宝。"; return false; }
        var required = new List<string> { "/vnav", "/pdr" };
        if (entry) required.Add("/pdrfe");
        required.Add("/bocchiillegal");
        if (options.UseBossMod) required.Add("/bmrai");
        if (options.UseOccs) required.Add("/occs");
        if (options.DisableAeTargetSelector) required.Add("/aeTargetSelector");
        foreach (var command in required)
            if (!Commands.Commands.ContainsKey(command)) { error = "缺少命令" + command + "，请启用对应插件。"; return false; }
        try
        {
            if (options.UsesNavex)
            {
                if (!NavexAvailable())
                {
                    error = "Navex 地面导航接口未就绪。请启用 Navex 0.9.5.0 或兼容版本，或把自主寻宝导航切换到 vnavmesh。";
                    return false;
                }
                if ((options.NavigationFallback || options.EntryIsland==EntryIsland.North || options.AfterPot==CompletionAction.SingleWorldDualIsland) && !HasSafePlans())
                { error="双导航或北岛续罐需要 Navex 的路线规划、读取、执行及释放接口。请检查 Navex 版本。";return false; }
                _ = navex.Ready; // Mesh loading is normal outside the target island.
                _ = navex.Busy;
            }
            _ = NavigationReady(Navigator.Vnavmesh);
            _ = NavigationBusy;
            if (!CheckBocchiConfig(options.Controller, options.EntryIsland, out error)) return false;
            if (options.AfterPot == CompletionAction.SingleWorldDualIsland)
            {
                if (!CheckBocchiConfig(options.Controller, EntryIsland.North, out error) ||
                    !CheckBocchiConfig(options.Controller, EntryIsland.South, out error)) return false;
            }
            if (entry && !NativeCrystalAvailable())
            {
                error = "游戏原生魔路交互接口未就绪，请检查当前客户端及 Dalamud 版本。";
                return false;
            }
            if (!LifestreamCheck.Validate(needsCityTravel ? ReadLifestreamCapabilities() : default,
                needsCityTravel, out _, out error))
            {
                if (entry) { dependenciesOk = false; dependenciesHaveWarning = false; dependencies = error; }
                return false;
            }
            if (needsCityTravel)
            {
                var lsTravel = ReadTravelState();
                if (!lsTravel.IsIdle)
                {
                    error = lsTravel.IsUnknown
                        ? $"Lifestream 状态未知（{lsTravel.Detail}），请确认 Lifestream 正常运行后再启动。"
                        : "Lifestream 已有旅行任务，请先等它完成或停止后再启动。";
                    if (entry) { dependenciesOk = false; dependenciesHaveWarning = false; dependencies = error; }
                    return false;
                }
            }
        }
        catch (Exception ex) { error = "插件接口检查失败：" + ex.Message; return false; }
        var drChecks = DrModuleCheck.ProbeAll(options, entry,
            m => Pi.GetIpcSubscriber<string, bool?>("DailyRoutines.IsModuleEnabled").InvokeFunc(m));
        var drWarning = DrModuleCheck.FormatWarnings(drChecks);
        if (entry) dependenciesHaveWarning = drWarning.Length > 0;
        if (drWarning.Length > 0)
        {
            WriteLog("DEPS", $"前置检查(entry={entry}, dual={options.AfterPot == CompletionAction.SingleWorldDualIsland})：{drWarning}");
            Log.Warning("{DrDependencyWarning}", drWarning);
        }
        var navigation = options.Controller == TreasureController.Dynamic ? $"自主寻宝使用 {options.TreasureNavigation}。" : "";
        error = islandName + "前置检查通过。vnavmesh 前往罐子任务，实际FATE出现后交接Bocchi。" + "岛内使用游戏原生魔路。" + navigation +
                (drWarning.Length > 0 ? " 提示：" + drWarning : "");
        if(entry)
        {
            dependenciesOk=true;
            dependencies=error;
        }
        return true;
    }
    private JsonDocument ReadBocchiConfig()
    {
        var root = Pi.ConfigDirectory.Parent ?? throw new InvalidOperationException("配置父目录不可用。");
        using var stream = new FileStream(Path.Combine(root.FullName, "BOCCHI.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonDocument.Parse(stream);
    }
    private bool CheckBocchiConfig(TreasureController controller, EntryIsland island, out string error)
    {
        using var document = ReadBocchiConfig();
        return BocchiSettings.Validate(document.RootElement, controller, out error, island);
    }
    public bool BeginBocchiObservation(uint fateId, out string error)
    {
        nextBocchiRead = 0;
        // Each handoff owns its reader; a previous background read cannot contaminate a new run.
        bocchiFarmLog.Disarm();
        bocchiFarmLog = new(bocchiLogPath);
        bocchiReadTask = null;
        bocchiObservation = new();
        var armed = bocchiFarmLog.Arm(fateId, DateTimeOffset.UtcNow, out error);
        if (armed) WriteLog("HANDOFF", $"观察本轮Bocchi FATE {fateId} 的新寻宝日志，不读取历史完成记录。");
        return armed;
    }
    public BocchiFarmSnapshot ReadBocchiObservation()
    {
        if (bocchiReadTask is { IsCompleted: true } completed)
        {
            var result = completed.GetAwaiter().GetResult();
            bocchiReadTask = null;
            nextBocchiRead = Now + .5;
            if (bocchiObservation != result) WriteLog("BOCCHI", $"started={result.Started}; finished={result.Finished}; success={result.Success}; secondChance={result.RerollSeen}; detail={result.Detail}; error={result.Error}");
            bocchiObservation = result;
        }
        if (bocchiReadTask == null && Now >= nextBocchiRead)
        {
            var reader = bocchiFarmLog;
            bocchiReadTask = Task.Run(reader.Poll);
        }
        return bocchiObservation;
    }
    public bool CheckCombatOwnership(out string error)
    {
        // Read-only diagnostic. Never rewrite another plugin's JSON while it is loaded.
        try
        {
            using var document = ReadBocchiConfig();
            if (BocchiControlFlags.Read(document.RootElement).AutomationEnabled)
            { error = "Bocchi自动运行尚未关闭，等待收尾后再接管。"; return false; }
        }
        catch (FileNotFoundException) { }
        catch (Exception ex) { error = "无法核对Bocchi已保存运行状态：" + ex.Message; return false; }
        error = ""; return true;
    }
    public bool PrepareStartup(out bool waitForBocchiStop,out string error)
    {
        waitForBocchiStop=false;
        try
        {
            using var document=ReadBocchiConfig();
            var flags=BocchiControlFlags.Read(document.RootElement);
            waitForBocchiStop=flags.AutomationEnabled;
            WriteLog("STARTUP",$"自动运行开关={flags.AutomationEnabled}; 刷怪模块开关={flags.FarmerModuleEnabled}（不等于Farmer.Running）。开始停止旧任务。");
            if (Commands.Commands.ContainsKey("/bocchimobfarmer") && !SendCommand("/bocchimobfarmer off"))
            { error="Bocchi停止刷怪命令派发失败。"; return false; }
            if (!SendCommand("/bocchiillegal off")) { error="Bocchi停止自动运行命令派发失败。"; return false; }
            error=""; return true;
        }
        catch(Exception ex) { error="启动准备失败："+ex.Message;return false; }
    }
    public DrTaskObservation ReadDrEntryTask()
    {
        try
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
                !a.IsDynamic && a.GetName().Name == "DailyRoutines" &&
                Pi.GetPlugin(a) is { IsLoaded: true, InternalName: "DailyRoutines" });
            return DrTaskReader.ReadFromAssembly(assembly);
        }
        catch (Exception ex)
        {
            return new(DrTaskState.Unknown, "查询 DailyRoutines 插件状态异常：" + ex.GetBaseException().GetType().Name);
        }
    }
    public bool DrEntryAborted => drEntryAborted;
    public string DrEntryDetail => drEntryDetail;
    private void PollDrEntryLog(double now)
    {
        if (drLogTask is { IsCompleted: true } completed)
        {
            var result = completed.GetAwaiter().GetResult();
            drLogTask = null;
            nextDrLogRead = now + .5;
            if (result.Aborted && !drEntryAborted)
            {
                drEntryAborted = true;
                drEntryDetail = result.Detail;
                WriteLog("DR-ENTRY", "观察到DR进岛任务放弃/超时：" + result.Detail);
            }
        }
        if (drLogTask == null && now >= nextDrLogRead && !drEntryAborted)
        {
            var reader = drEntryLog;
            drLogTask = Task.Run(reader.Poll);
        }
    }
    private static bool LifestreamLoaded() =>
        Pi.InstalledPlugins.Any(p => p.IsLoaded && string.Equals(p.InternalName, "Lifestream", StringComparison.OrdinalIgnoreCase));

    private static LifestreamCapabilities ReadLifestreamCapabilities() => new(
        LifestreamLoaded(),
        Pi.GetIpcSubscriber<bool>("Lifestream.IsBusy").HasFunction,
        Pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport").HasFunction,
        Pi.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportById").HasFunction);

    private static TravelObservation ReadExternalTravel()
    {
        try
        {
            var ipc = Pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
            if (ipc.HasFunction) return new(ipc.InvokeFunc() ? TravelState.Busy : TravelState.Idle);
            return LifestreamCheck.WithoutBusyIpc(LifestreamLoaded());
        }
        catch (Exception ex)
        {
            return new(TravelState.Unknown, Detail: "外部旅行状态读取异常 " + ex.GetType().Name);
        }
    }

    public TravelObservation ReadTravelState()
    {
        if (AutomationEngine.IsIsland(Client.TerritoryType))
        {
            if (crystal != null || CrystalMenuOpen())
            {
                crystalWasOccupied = true;
                return new(TravelState.Busy, Detail: "魔路交互中");
            }
            if (crystalWasOccupied)
            {
                if (Conditions[ConditionFlag.OccupiedInEvent]) return new(TravelState.Busy, Detail: "等待魔路交互结束");
                crystalWasOccupied = false;
            }
            if (Now < crystalSettleUntil) return new(TravelState.Busy, Detail: "等待魔路窗口收尾");
        }
        return ReadExternalTravel();
    }

    public bool TravelBusy => !ReadTravelState().IsIdle;

    public bool BeginCityTravel(out string error)
    {
        try
        {
            var teleport = Pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
            if (!teleport.HasFunction) { error = "Lifestream.Teleport 接口不可用，请确认已启用 Lifestream。"; return false; }
            if (TravelBusy) { error="Lifestream仍有其他旅行任务，未追加传送。";return false; }
            var accepted=teleport.InvokeFunc(AutomationEngine.CityAetheryte,0);
            WriteLog("TRAVEL",$"Lifestream.Teleport({AutomationEngine.CityAetheryte},0)={accepted}；目标图莱尤拉(1185)，需真实位置确认。");
            error=accepted?"":"Lifestream未接受图莱尤拉传送，请检查水晶解锁、传送条件和金币。";
            return accepted;
        }
        catch(Exception ex) {error="Lifestream主城传送失败："+ex.Message;return false;}
    }
    public bool BeginVillageTravel(out string error)
    {
        try
        {
            var aethernet = Pi.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportById");
            if (!aethernet.HasFunction) { error = "Lifestream.AethernetTeleportById 接口不可用，请确认已启用 Lifestream。"; return false; }
            if (TravelBusy) {error="Lifestream仍在忙，未请求都市传送。";return false;}
            var accepted=aethernet.InvokeFunc(AutomationEngine.VillageAetheryte);
            WriteLog("TRAVEL",$"Lifestream.AethernetTeleportById({AutomationEngine.VillageAetheryte})={accepted}；目标幻境村(1278)，需实际区域确认。");
            error=accepted?"":"Lifestream未接受幻境村都市传送，请检查目的地解锁。";
            return accepted;
        }
        catch(Exception ex){error="Lifestream都市传送失败："+ex.Message;return false;}
    }
    public unsafe bool CanIslandTeleport(out string reason)
    {
        if(!CurrencyCleanupReady){reason="商店窗口、交互或助手的购买会话尚未收尾，暂不传送";return false;}
        var player=Objects.LocalPlayer;var main=GameMain.Instance();var actions=ActionManager.Instance();
        if(!Client.IsLoggedIn || !Player.IsLoaded || player==null || !player.IsTargetable)
        { reason="角色尚未加载或不可交互";return false; }
        if(!AutomationEngine.IsIsland(Client.TerritoryType) || main==null || (int)main->TerritoryLoadState!=2)
        { reason="新月岛区域资源尚未就绪";return false; }
        if(player.IsCasting || Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            player.StatusList.Any(s=>s.StatusId==1531) || actions==null || actions->AnimationLock>0)
        { reason="战斗、施法、动作锁、读图或当前寻宝尚未结束";return false; }
        reason="区域加载、可交互及动作锁检查通过";return true;
    }
    public unsafe bool TryReturnAfterDeath(out string reason)
    {
        var player=Objects.LocalPlayer;
        var dead=Client.IsLoggedIn && player!=null && player.CurrentHp==0;
        var inIsland=AutomationEngine.IsIsland(Client.TerritoryType);
        if(!dead || !inIsland)
        { reason="只在新月岛死亡时请求返回";return false; }
        var agent=AgentRevive.Instance();
        int? agentState=agent==null ? null : (int)agent->State;
        var addon=GameGui.GetAddonByName<FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno>("SelectYesno",1);
        // Prefer a positively identified return prompt among concurrently open dialogs.
        for(var index=1;index<=8;index++)
        {
            var candidate=GameGui.GetAddonByName<FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno>("SelectYesno",index);
            if(candidate==null || !candidate->AtkUnitBase.IsVisible)continue;
            var node=candidate->PromptText!=null ? candidate->PromptText->NodeText.ToString() : "";
            var value=candidate->AtkUnitBase.AtkValuesCount>0 && candidate->AtkUnitBase.AtkValues[0].Type==FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String ? candidate->AtkUnitBase.AtkValues[0].String.ToString() : "";
            var owned=agent!=null && CampReturnPrompt.OwnsDialog(candidate->AtkUnitBase.Id,agent->AddonId);
            if(CampReturnPrompt.Matches(node,owned) || CampReturnPrompt.Matches(value,owned)){addon=candidate;break;}
            if(addon==null || !addon->AtkUnitBase.IsVisible)addon=candidate;
        }
        var visible=addon!=null && addon->AtkUnitBase.IsVisible;
        var text=visible && addon->PromptText!=null ? addon->PromptText->NodeText.ToString() : "";
        // Read the underlying prompt value as well: the displayed text node may be empty.
        var rawText="";
        if(visible && addon->AtkUnitBase.AtkValuesCount>0 && addon->AtkUnitBase.AtkValues[0].Type==FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String)
            rawText=addon->AtkUnitBase.AtkValues[0].String.ToString();
        var reviveOwned=visible && agent!=null && CampReturnPrompt.OwnsDialog(addon->AtkUnitBase.Id,agent->AddonId);
        text=CampReturnPrompt.ChooseText(text,rawText,reviveOwned);
        WriteLog("REVIVE-PROMPT",$"addonId={(visible ? addon->AtkUnitBase.Id : 0)}; agentAddonId={(agent!=null ? agent->AddonId : 0)}; node={JsonSerializer.Serialize(text)}; value={JsonSerializer.Serialize(rawText)}");
        var ready=visible && addon->YesButton!=null && addon->YesButton->IsEnabled && addon->YesButton->AtkResNode!=null && addon->YesButton->AtkResNode->IsVisible();
        var view=new DeathReturnView(dead,inIsland,
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51],player?.IsCasting ?? false,
            visible,ready,text,agentState,reviveOwned);
        var decision=DeathReturnPolicy.Decide(view);
        var diagnostic=$"agentPresent={agent!=null}; agentState={agentState?.ToString() ?? "null"}; dialogVisible={visible}; campPrompt={CampReturnPrompt.Matches(text,reviveOwned)}; reviveOwned={reviveOwned}; yesReady={ready}; plan={decision}";
        WriteLog("REVIVE",diagnostic);
        if(decision==DeathReturnDecision.Wait)
        {
            reason=view.Zoning || view.Casting ? "正在读图或执行动作，等待后再检查" :
                visible && !CampReturnPrompt.Matches(text,reviveOwned) ? "已有其他确认窗口，未点击；等待死亡返回提示" : "等待死亡返回按钮可用";
            return false;
        }
        // Same native return-point request used by CrescentChestBridge. A request
        // never counts as revival; the engine still observes actual living state.
        GameMain.ExecuteCommand(200,8,0,0,0);
        reason="已请求死亡返回（铜箱助手同款原生命令200/8），等待实际存活及读图确认";
        WriteLog("REVIVE",reason);return true;
    }
    public unsafe void CancelTravel()
    {
        if (AutomationEngine.IsIsland(Client.TerritoryType)) return;
        try
        {
            var abort = Pi.GetIpcSubscriber<object>("Lifestream.Abort");
            if (abort.HasAction) abort.InvokeAction();
        }
        catch(Exception ex){Log.Warning(ex,"停止本助手启动的Lifestream任务失败。");}
        if (Objects.LocalPlayer is {IsCasting:true,CastActionId:5}) GameMain.ExecuteCommand(105,0,0,0,0);
        WriteLog("TRAVEL","取消本助手启动的旅行任务，不追加进岛请求。");
    }
    private static DrModuleObservation ProbeDrModule(string module) =>
        DrModuleCheck.Probe(module, m => Pi.GetIpcSubscriber<string, bool?>("DailyRoutines.IsModuleEnabled").InvokeFunc(m));

    public bool SendCommand(string command)
    {
        try
        {
            if (command == "/bocchiillegal off") { bocchiFarmLog.Disarm(); Volatile.Write(ref bocchiStopRequested,Now); }
            var dispatched = Commands.ProcessCommand(command);
            if (!dispatched)
            {
                var baseCmd = DrModuleCheck.BaseCommand(command);
                var registered = baseCmd.Length > 0 && Commands.Commands.ContainsKey(baseCmd);
                var drModule = DrModuleCheck.ModuleForCommand(command);
                var drDetail = drModule != null ? $"；DR模块查询：{ProbeDrModule(drModule).ShortLabel}" : "";
                WriteLog("COMMAND", $"{command}; dispatched=False；命令{baseCmd}已注册={registered}{drDetail}（命令未执行）");
                return false;
            }
            if (command.StartsWith("/pdrfe ", StringComparison.Ordinal))
            {
                drEntryAborted = false; drEntryDetail = ""; nextDrLogRead = 0; drLogTask = null;
                var targetZone = command.Contains("ocn", StringComparison.OrdinalIgnoreCase)
                    ? AutomationEngine.NorthIsland : AutomationEngine.Island;
                drEntryLog.Arm(DateTimeOffset.UtcNow, targetZone);
            }
            WriteLog("COMMAND", command + "; dispatched=True（派发不代表完成）");
            return true;
        }
        catch (Exception ex) { WriteLog("ERROR", command + ": " + ex); return false; }
    }
    private static bool NavexAvailable() =>
        Pi.GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady").HasFunction &&
        Pi.GetIpcSubscriber<long>("Navex.Nav.SessionEpoch").HasFunction &&
        Pi.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID").HasFunction &&
        Pi.GetIpcSubscriber<Vector3,int,float,ulong>("Navex.Move.To").HasFunction &&
        Pi.GetIpcSubscriber<object>("Navex.Move.Stop").HasAction &&
        Pi.GetIpcSubscriber<Vector3,Vector3,Vector3?>("Navex.Query.Ground.NearestPoint").HasFunction;

    private readonly NavexNavigation navex = new(
        () => Pi.GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady").InvokeFunc(),
        () => Pi.GetIpcSubscriber<long>("Navex.Nav.SessionEpoch").InvokeFunc(),
        () => Pi.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID").InvokeFunc(),
        (point,mode,tolerance) => Pi.GetIpcSubscriber<Vector3,int,float,ulong>("Navex.Move.To").InvokeFunc(point,mode,tolerance),
        () => Pi.GetIpcSubscriber<object>("Navex.Move.Stop").InvokeAction(),
        (sample,extents) => Pi.GetIpcSubscriber<Vector3,Vector3,Vector3?>("Navex.Query.Ground.NearestPoint").InvokeFunc(sample,extents));

    public bool NavigationReady(Navigator navigator) => navigator == Navigator.Navex ? navex.Ready :
        Pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc();
    public bool VnavBusy => Pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc() ||
        Pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").InvokeFunc();
    public bool NavigationBusy => VnavBusy || engine.UsesNavex && navex.Busy;
    public bool Navigate(Vector3 point, Navigator navigator)
    {
        if (navigator == Navigator.Vnavmesh)
            return SendCommand(string.Create(CultureInfo.InvariantCulture, $"/vnav moveto {point.X:F3} {point.Y:F3} {point.Z:F3}"));
        if (VnavBusy) return false;
        var plan = navex.Start(point);
        WriteLog("NAVEX",$"Move.To ground target={point} plan={plan}");
        return plan != 0;
    }
    public Vector3? FindTreasureApproach(Vector3 target,int attempt,Navigator navigator)
    {
        var angle=(attempt%8)*MathF.PI/4;
        var radius=8f*(1+attempt/8);
        var sample=target+new Vector3(MathF.Cos(angle)*radius,0,MathF.Sin(angle)*radius);
        try
        {
            var point=navigator == Navigator.Navex ? navex.Nearest(sample) :
                Pi.GetIpcSubscriber<Vector3,float,float,Vector3?>("vnavmesh.Query.Mesh.NearestPoint").InvokeFunc(sample,3f,4f);
            WriteLog("APPROACH",$"{navigator} target={target}; attempt={attempt}; sample={sample}; mesh={point}");return point;
        }
        catch(Exception ex){WriteLog("APPROACH","网格查询不可用，保留寻宝并退避重试："+ex.Message);return null;}
    }
    public bool StopNavigation(Navigator navigator)
    {
        try
        {
            if (navigator == Navigator.Navex)
            {
                if (!navex.StopOwned()) return false;
                WriteLog("NAVEX","已对助手当前计划调用 Move.Stop。");
                return true;
            }
            if (!SendCommand("/vnav stop")) Pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction();
            return true;
        }
        catch(Exception ex){WriteLog("ERROR",$"停止 {navigator} 导航失败："+ex.Message);return false;}
    }
    public unsafe bool TryMount()
    {
        var manager = ActionManager.Instance();
        if(manager==null)return false;
        var status=manager->GetActionStatus(ActionType.GeneralAction,9);
        var accepted=manager->UseAction(ActionType.GeneralAction,9);
        WriteLog("MOUNT",$"随机坐骑请求接受={accepted}; actionStatus={status}；实际骑乘状态出现前不发导航。");
        return accepted;
    }
    public unsafe void Dismount() => GameMain.ExecuteCommand(101,0,0,0,0);
    public unsafe bool UseTreasureItem()
    {
        var agent = AgentInventoryContext.Instance();
        if (agent == null)
        {
            WriteLog("ITEM","任务道具2003296接口不可用，未发出请求。");
            return false;
        }
        var rawResult = agent->UseItem(2003296, (InventoryType)9999, 0, 0);
        // This native return is not a verified success/error code. A nonzero result
        // already accompanied a real hint in the 20:49 live log. Only native hints
        // can confirm the request; neither zero nor nonzero authorizes a retry here.
        WriteLog("ITEM",$"已调用任务道具2003296；原始返回={rawResult}（仅诊断，不判定成功或失败）；等待本次原生提示确认。");
        return true;
    }
    private void DrainTreasureHints(double now)
    {
        while(hints.TryDequeue(out var entry))
        {
            if(entry.Hint.Kind==HintKind.Found)foundEvents++;
            else if(entry.Hint.Kind==HintKind.Direction)directionEvents++;
            engine.HandleHint(entry.Hint,entry.Run,entry.Probe,entry.Time,now);
        }
    }

    private static bool IsPotReveal(IGameObject obj) =>
        PotTreasureObject.Allowed(obj.ObjectKind==ObjectKind.EventObj,obj.BaseId);

    public bool TryInteractTreasure(out ulong targetId, out bool actualCoffer)
    {
        targetId=0; actualCoffer=false;
        var player=Objects.LocalPlayer;
        if(player==null)return false;
        var target=Objects.Where(o=>o!=null && o.IsValid() && IsPotReveal(o) && o.IsTargetable &&
            Vector3.DistanceSquared(o.Position,player.Position)<=16)
            .MinBy(o=>Vector3.DistanceSquared(o.Position,player.Position));
        if(target==null || !InteractPotTreasure(target.GameObjectId,target.BaseId))return false;
        targetId=target.GameObjectId;actualCoffer=true;
        return true;
    }

    public bool TreasureStillPresent(ulong targetId) =>
        Objects.Any(o=>o!=null && o.IsValid() && o.GameObjectId==targetId && IsPotReveal(o)) &&
        !HasPotLootEvidence(targetId);

    private double nextBoxScanLog;
    private long scanProbe=-1;
    private ulong scanSelection;
    public PotTreasureObject? ReadPotTreasure(Vector3 origin, ulong preferredId,IReadOnlySet<ulong> excluded)
    {
        var candidates=new List<PotTreasureObject>();
        var now=Now;
        var trace=scanProbe!=engine.ProbeId || now>=nextBoxScanLog;
        foreach(var obj in Objects)
        {
            if(obj==null || !obj.IsValid() || obj.ObjectKind is not (ObjectKind.EventObj or ObjectKind.Treasure) ||
                !PotTreasureObject.Nearby(origin,obj.Position))continue;
            if(!IsPotReveal(obj))
            {
                if(trace && (obj.ObjectKind==ObjectKind.Treasure || obj.GameObjectId==preferredId))
                    WriteLog("BOX",$"排除非罐箱 id={obj.GameObjectId}; base={obj.BaseId}; kind={obj.ObjectKind}; 距发现点={Vector3.Distance(origin,obj.Position):F1}m");
                continue;
            }
            candidates.Add(new(obj.GameObjectId,obj.Position,obj.BaseId,true,HasPotLootEvidence(obj.GameObjectId),obj.IsTargetable));
        }
        var choice=PotTreasureObject.Select(candidates,origin,preferredId,excluded);
        if(trace || scanSelection!=(choice?.Id??0))
        {
            nextBoxScanLog=now+5;scanProbe=engine.ProbeId;scanSelection=choice?.Id??0;
            WriteLog("BOX",choice==null
                ? $"未找到可用专属箱，等待重扫；附近专属对象={candidates.Count}; 绑定id={preferredId}; probe={scanProbe}"
                : $"专属箱 id={choice.Id}; base={choice.BaseId}; kind=EventObj; 距发现点={Vector3.Distance(origin,choice.Position):F1}m; 可选={choice.Targetable}; probe={scanProbe}");
        }
        return choice;
    }
    public unsafe bool HasPotLootEvidence(ulong id)
    {
        var loot=Loot.Instance();if(loot==null || id==0)return false;
        foreach(var item in loot->Items)
            if(item.ItemId!=0 && item.ChestObjectId==id)return true;
        return false;
    }
    public unsafe bool InteractPotTreasure(ulong id,uint baseId)
    {
        var player=Objects.LocalPlayer;
        if(id==0 || player==null || !AutomationEngine.IsIsland(Client.TerritoryType))return false;
        var target=Objects.FirstOrDefault(o=>o!=null && o.IsValid() && o.GameObjectId==id &&
            IsPotReveal(o) && o.BaseId==baseId && o.IsTargetable && o.Address!=0);
        if(target==null || HasPotLootEvidence(id))return false;
        var distance=Vector3.Distance(player.Position,target.Position);
        if(!float.IsFinite(distance) || distance>4)return false;
        var system=TargetSystem.Instance();if(system==null)return false;
        Targets.Target=target;
        var sent=system->InteractWithObject((NativeObject*)target.Address)!=0;
        WriteLog("OPEN",$"罐箱交互id={id}; base={baseId}; kind=EventObj; 距离={distance:F1}m; accepted={sent}；等待开箱凭据");
        return sent;
    }

    public int CountOtherPlayers(Vector3 origin, float radius)
    {
        var self = Objects.LocalPlayer;
        if (self == null) return 0;
        return Objects.OfType<IPlayerCharacter>().Count(p => p.GameObjectId != self.GameObjectId && Routes.Finite(p.Position) && Vector3.Distance(p.Position,origin) <= radius);
    }
    public unsafe void ShowDanger(IReadOnlyList<Point> points)
    {
        RestoreMarkers();
        var controller = MarkingController.Instance();
        if (controller == null) return;
        oldMarkers = controller->FieldMarkers.ToArray();
        markersTerritory = Client.TerritoryType;
        ownMarkers = new FieldMarker[8];
        for (var i = 0; i < 8; i++)
        {
            var marker = new FieldMarker();
            if (i < points.Count)
            {
                var p = points[i].Position;
                marker.Position = p; marker.X = (int)(p.X*1000); marker.Y = (int)(p.Y*1000); marker.Z = (int)(p.Z*1000); marker.Active = true;
            }
            ownMarkers[i] = marker;
            controller->FieldMarkers[i] = marker; // Local-only display, no PlaceFieldMarker/network call.
        }
        Notify($"已显示{points.Count}个危险候选点的本地场标。危险区不会自动跑入。");
    }
    public unsafe void RestoreMarkers()
    {
        var old = oldMarkers; var own = ownMarkers;
        oldMarkers = ownMarkers = null;
        if (old == null || own == null) return;
        if (Client.TerritoryType != markersTerritory) return;
        var controller = MarkingController.Instance();
        if (controller == null) return;
        for (var i = 0; i < 8; i++)
        {
            var current = controller->FieldMarkers[i];
            // An external change takes ownership; don't overwrite a user's new marker.
            if (current.Active == own[i].Active && (!current.Active || Vector3.DistanceSquared(current.Position,own[i].Position) < .0001f))
                controller->FieldMarkers[i] = old[i];
        }
    }
    public void Notify(string text, bool error = false)
    {
        WriteLog(error ? "ERROR" : "INFO", text);
        recent.Enqueue(text); while (recent.Count > 10) recent.TryDequeue(out _);
        if (error) Log.Warning("{Status}", text);
        else Log.Information("{Status}", text);

        if (!config.ShowChatMessages) return;
        if (error) Chat.PrintError(text, "罐子助手");
        else Chat.Print(text, "罐子助手");
    }
    private void WriteLog(string kind, string text)
    {
        try
        {
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 5_000_000) File.Move(logPath, logPath + ".previous", true);
            File.AppendAllText(logPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{kind}] {text}{Environment.NewLine}");
        }
        catch (Exception ex) { if (!logFailureReported) { logFailureReported = true; Log.Warning(ex,"罐子助手文件日志不可写。"); } }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Framework.Update -= OnUpdate; Chat.LogMessage -= OnLogMessage; Chat.ChatMessage -= OnChat; Toast.ErrorToast -= OnErrorToast; Client.TerritoryChanged -= OnTerritoryChanged;
        Pi.UiBuilder.Draw -= Draw; Pi.UiBuilder.OpenMainUi -= Open; Pi.UiBuilder.OpenConfigUi -= Open;
        Commands.RemoveHandler(Command);
        requests.Clear(); hints.Clear();
        drEntryLog.Disarm();
        if (Framework.IsInFrameworkUpdateThread) {engine.Stop(Now,"插件卸载。");DisposeCurrencyServices();}
        else _ = Framework.RunOnFrameworkThread(() => {engine.Stop(Now,"插件卸载。");DisposeCurrencyServices();});
    }
}
