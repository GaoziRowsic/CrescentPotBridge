using CrescentPotBridge.Core;
using Dalamud.Configuration;

namespace CrescentPotBridge;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 8;
    public bool ShowChatMessages { get; set; } = true;
    public CompletionAction AfterPot { get; set; } = CompletionAction.SingleWorldCycle;
    public double LongWaitSeconds { get; set; } = 600;
    public int ReentryRetries { get; set; } = 2;
    public int ComparisonRetries { get; set; } = 2;
    public bool AutoRecoverNoTreasure { get; set; } = true;
    public bool AutoRevive { get; set; } = true;
    public double TreasureRoundSeconds { get; set; } = 600;
    public int MaxRounds { get; set; }
    public DangerPolicy Danger { get; set; } = DangerPolicy.Manual;
    public SelectionMode Selection { get; set; } = SelectionMode.Linker;
    public EntryIsland EntryIsland { get; set; } = EntryIsland.South;
    public TreasureController Controller { get; set; } = TreasureController.Bocchi;
    public bool SouthReturnToCamp {get;set;} = true;
    public bool NavigationFallback {get;set;} = true;
    public NorthOptions Northern {get;set;} = new();
    public bool AvoidNorthReroll { get; set; } = true;
    public bool ShowAvoidanceRoute { get; set; }
    public float AggroMargin { get; set; } = 4;
    public float ReplanSeconds { get; set; } = 1.5f;
    public int DangerWaitSeconds { get; set; } = 30;
    public Navigator TreasureNavigation { get; set; } = Navigator.Navex;
    public bool UseBossMod { get; set; } = true;
    public bool UseOccs { get; set; }
    public bool DisableAeTargetSelector { get; set; }
    public bool UseMount { get; set; } = true;
    public double PrepositionSeconds { get; set; } = 300;
    public double ManualWaitSeconds { get; set; } = 1800;
    public CurrencyPurchaseSettings Purchases {get;set;} = new();
    public bool Upgrade()
    {
        var retired = (int)AfterPot is 0 or 1 or 2 or 4;
        if (Version >= 8 && !retired) return false;
        if (Version < 6)
        {
            if (Version < 2 && PrepositionSeconds == 120) PrepositionSeconds = 300;
            if (EntryIsland == EntryIsland.North) Controller = TreasureController.Bocchi;
        }
        // A former one-shot configuration must not start an unlimited run.
        if (Version is >= 5 and < 8 && (int)AfterPot == 1) MaxRounds = 1;
        if (retired || Version < 5) AfterPot = CompletionAction.SingleWorldCycle;
        Version = Math.Max(Version, 8);
        return true;
    }
    public RunOptions Options() => new(MaxRounds, Danger, Selection, UseBossMod, UseOccs,
        DisableAeTargetSelector, UseMount, ManualWaitSeconds: ManualWaitSeconds,
        PrepositionSeconds: PrepositionSeconds, EntryIsland: EntryIsland, Controller: Controller, AfterPot: AfterPot, TreasureNavigation: TreasureNavigation,
        SouthReturnToCamp: SouthReturnToCamp, NavigationFallback: NavigationFallback, Purchases: Purchases is {Enabled:true} ? Purchases.Copy() : null, Northern: Northern, AvoidNorthReroll: AvoidNorthReroll, AggroMargin: AggroMargin, ReplanSeconds: ReplanSeconds, DangerWaitSeconds: DangerWaitSeconds,
        LongWaitSeconds: LongWaitSeconds, ReentryRetries: ReentryRetries, ComparisonRetries: ComparisonRetries, AutoRecoverNoTreasure: AutoRecoverNoTreasure, AutoRevive: AutoRevive, TreasureRoundSeconds: TreasureRoundSeconds);
}
