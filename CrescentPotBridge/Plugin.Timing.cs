using System.Reflection;
using CrescentPotBridge.Core;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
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
