namespace CrescentPotBridge.Core;

public sealed record TimerDecision(PotPrediction? Prediction, bool Conflict, string Reason)
{
    public const int AgreementSeconds=60;
    public bool SoleLinker {get;init;}
    public static bool Valid(PotPrediction? p,long now,long completed) =>
        p is { Alive:false, Side:PotSide.North or PotSide.South, ExpectedSpawn:long epoch } &&
        epoch>now && epoch>completed && epoch<=now+1800;

    // One vote per plugin, irrespective of how many ways that plugin exposes its timer.
    public static TimerDecision Select(long now,long completed,PotPrediction? local,
        PotPrediction? bocchi,PotPrediction? linker,PotPrediction? dr)
    {
        if(Valid(local,now,completed))return new(local,false,"本岛实测优先");
        var rows=new[]{bocchi,linker,dr}.OfType<PotPrediction>().Where(p=>Valid(p,now,completed))
            .OrderBy(p=>p.ExpectedSpawn).ThenBy(p=>p.Side).ThenBy(p=>p.Source,StringComparer.Ordinal).ToArray();
        if(rows.Length==0)return new(null,false,"无有效计时");
        if(rows.Length==1)return new(rows[0],false,"单源有效"){SoleLinker=rows[0]==linker};

        // A chain of 0/45/90 seconds is not a three-way agreement.
        var groups=rows.Select((p,i)=>rows.Skip(i)
            .Where(q=>q.Side==p.Side && q.ExpectedSpawn-p.ExpectedSpawn<=AgreementSeconds).ToArray()).ToArray();
        var best=groups.Max(g=>g.Length);
        if(best>=2 && groups.Count(g=>g.Length==best)==1)
        {
            var group=groups.Single(g=>g.Length==best);
            return new(group[0] with {Source=string.Join(" + ",group.Select(p=>p.Source))},false,
                best==rows.Length?$"同侧误差≤{AgreementSeconds}秒，取较早值":"两源一致，排除偏离值");
        }
        // Exact tie on opposite sides gives no defensible destination.
        var first=rows[0];
        if(rows.Any(p=>p.ExpectedSpawn==first.ExpectedSpawn && p.Side!=first.Side))
            return new(null,true,"同一时刻方向冲突，留岛复核");
        return new(first,true,"来源冲突，按最早时间备战，暂不退岛");
    }
}
