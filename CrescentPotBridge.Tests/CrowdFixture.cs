sealed record FixtureScope(bool IsIsland,uint TerritoryId,uint ZoneServerId,uint InstanceId);
sealed record FixtureRecord(uint TerritoryID,int ZoneServerID,string InstanceID,string EventType,uint EventID,long LastSpawnedAt,int SourceCount);
sealed class CrowdFixture
{
    public bool wasEnabled=true,hasPresenceScope=true;
    public bool Connected{get;set;}=true;
    public bool WaitingForZoneServerId{get;set;}
    public FixtureScope lastPresenceScope=new(true,1346,3276800,0);
    public List<FixtureRecord> Records{get;}=[new(1346,3276800,"","FATE",2073,Rig.Unix-1500,2)];
}
