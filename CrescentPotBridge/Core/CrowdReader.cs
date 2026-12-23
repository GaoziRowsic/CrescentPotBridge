using System.Collections;
using System.Reflection;

namespace CrescentPotBridge.Core;

// Bocchi 3.6.3.0 retains the island scope used for the current list. Compare that
// snapshot, not just the player's current territory, while the server syncs.
public static class CrowdReader
{
    private const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static T Field<T>(object o,string name) =>
        (T)(o.GetType().GetField(name,Flags)?.GetValue(o)??throw new MissingFieldException(name));
    private static T Get<T>(object o,string name)
    {
        var prop=o.GetType().GetProperty(name,Flags)??throw new MissingMemberException(name);
        return (T)prop.GetValue(o)!;
    }
    public static CrowdSample Read(object module,IslandIdentity island,long unix)
    {
        if(!Field<bool>(module,"wasEnabled") || !Get<bool>(module,"Connected") ||
           Get<bool>(module,"WaitingForZoneServerId") || !Field<bool>(module,"hasPresenceScope"))
            return new(null,"众包未连接或等待岛 ID");
        var scope=Field<object>(module,"lastPresenceScope");
        if(!Get<bool>(scope,"IsIsland") || Get<uint>(scope,"TerritoryId")!=island.Territory ||
            Get<uint>(scope,"ZoneServerId")!=island.Id || island.Id==0)
            return new(null,"众包同步区域或岛 ID 尚未匹配");
        var list=Get<IList>(module,"Records");
        if(list.Count>1024)return new(null,"众包记录数异常");
        var rows=new List<CrowdRow>();
        foreach(object row in list)
        {
            if(Get<string>(row,"EventType")!="FATE" || !PotZones.IsAnyPot(Get<uint>(row,"EventID")))continue;
            rows.Add(new(Get<uint>(row,"TerritoryID"),Get<int>(row,"ZoneServerID"),
                Get<string?>(row,"InstanceID"),"FATE",Get<uint>(row,"EventID"),
                Get<long>(row,"LastSpawnedAt"),Get<int>(row,"SourceCount")));
        }
        if(!ReferenceEquals(list,Get<IList>(module,"Records")) || !scope.Equals(Field<object>(module,"lastPresenceScope")))
            return new(null,"众包正在更新，稍后重读");
        return CrowdSample.Filter(rows,island,Get<uint>(scope,"InstanceId"),unix);
    }
}
