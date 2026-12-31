using System.Reflection;
using CrescentPotBridge.Core;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    public void LogTimer(string message)=>WriteLog("TIMER",message);

    private readonly DrPotNotice drPotNotice=new();

    private void ObserveDrNotice(ushort channel,string sender,string text)
    {
        try
        {
            var area=Client.TerritoryType;
            if(!Client.IsLoggedIn || !AutomationEngine.IsIsland(area))return;
            var now=DateTimeOffset.Now;
            var id=ReadDrIslandId();
            var prediction=drPotNotice.Receive(new(area,id),channel,sender,text,now);
            if(prediction?.ExpectedSpawn is long eta)
                LogTimer($"DR 通知已接收，区域 {area}，岛 {(id==0?"待确认":id.ToString())}，{Routes.SideName(prediction.Side)} {DateTimeOffset.FromUnixTimeSeconds(eta).ToLocalTime():HH:mm}，待同岛核验。");
        }
        catch(Exception ex){LogTimer("DR 通知不可读 "+ex.GetType().Name);}
    }

    public DrTimerSample ReadDrTimer(IslandIdentity island,long unix)
    {
        if(ProbeDrModule(DrPotTimer.ModuleId).State==DrModuleState.Disabled)
        {
            drPotNotice.Clear();
            return DrTimerSample.Missing("模块未启用");
        }
        var display=DrTimerSample.Missing("未显示倒计时");
        try
        {
            var bar=Dtr.Entries.FirstOrDefault(x=>x.Title==DrPotTimer.EntryTitle && x.Shown);
            if(bar!=null)display=DrPotTimer.Display(island,unix,bar.Text?.TextValue,bar.Tooltip?.TextValue);
        }
        catch(Exception e){display=DrTimerSample.Missing("信息栏读取失败 "+e.GetType().Name);}
        DrTimerSample sample;
        try
        {
            var assembly=FindDrAssembly();
            sample=assembly==null?display.WithStatus("未定位 DR 程序集"):
                DrPotTimer.FindModule(assembly) is {} module?DrPotTimer.Read(module,island,unix,display):
                display.WithStatus("未定位 DR 计时模块");
        }
        catch(Exception e){sample=display.WithStatus("快照读取异常 "+e.GetBaseException().GetType().Name);}
        return drPotNotice.Combine(island,unix,sample);
    }

    private static Assembly? FindDrAssembly()
    {
        var candidates=AppDomain.CurrentDomain.GetAssemblies().Where(a=>
            !a.IsDynamic && a.GetName().Name=="DailyRoutines").ToArray();
        foreach(var a in candidates)
        {
            try
            {
                if(Pi.GetPlugin(a) is {IsLoaded:true,InternalName:"DailyRoutines"})return a;
            }
            catch(Exception){ /* A reload may invalidate the association. */ }
        }
        // During reload multiple copies can coexist. Never guess between them.
        if(candidates.Length!=1)return null;
        var name=candidates[0].GetName();
        if(Convert.ToHexString(name.GetPublicKeyToken()??[])!="874F450CEFC70B7E")return null;
        return Pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName=="DailyRoutines" && p.Version==name.Version)
            ?candidates[0]:null;
    }

    // Framework thread only. No plugin instances, delegates or Types survive a reload.
    // Only snapshot existing data. Do not start Bocchi, request a sync or contact its server.
    public CrowdSample ReadCrowd(IslandIdentity island,long unix)
    {
        try
        {
            var assembly=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>
                !a.IsDynamic && a.GetName().Name=="BOCCHI" && Pi.GetPlugin(a) is {IsLoaded:true,InternalName:"BOCCHI"});
            if(assembly==null)return new(null,"Bocchi 未加载");
            if(assembly.GetName().Version!=new Version(3,6,3,0))return new(null,"Bocchi 版本未验证，跳过众包");
            var helper=assembly.GetType("BOCCHI.Chains.ChainHelper",true)!;
            var type=assembly.GetType("BOCCHI.Modules.CeCrowdsource.CeCrowdsourceModule",true)!;
            const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic;
            var modules=helper.GetProperty("Modules",flags|BindingFlags.Static)?.GetValue(null);
            if(modules==null)return new(null,"Bocchi 模块尚未就绪");
            var get=modules.GetType().GetMethods(flags|BindingFlags.Instance).Single(m=>
                m.Name=="GetModule" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length==1 && m.GetParameters().Length==0);
            var module=get.MakeGenericMethod(type).Invoke(modules,null);
            if(module==null)return new(null,"Bocchi 众包未加载");
            return CrowdReader.Read(module,island,unix);
        }
        catch(Exception ex){return new(null,"Bocchi 众包不可读，"+ex.GetBaseException().GetType().Name);}
    }
}
