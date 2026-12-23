using System.Globalization;
using System.Text.RegularExpressions;

namespace CrescentPotBridge.Core;

public enum ConfirmationVerdict { None, NotReady, Matched, Mismatch, Foreign }

public sealed record CurrencyConfirmationSnapshot
{
    public bool Visible {get;init;}
    public bool Ready {get;init;}
    public bool YesEnabled {get;init;}
    public ushort WindowId {get;init;}
    public ushort ParentId {get;init;}
    public ushort HostId {get;init;}
    public bool LinkedToShop {get;init;}
    public bool NodesLoaded {get;init;}
    public string PromptText {get;init;}="";
    public string[] ItemTexts {get;init;}=[];
    public string[] QuantityTexts {get;init;}=[];
    public uint CollectibleItemId {get;init;}
    public string CollectibleItemName {get;init;}="";
    public string[] AtkStrings {get;init;}=[];
    public uint IconId {get;init;}
}

public sealed record ConfirmationEvaluation(ConfirmationVerdict Verdict,string Branch,string Detail);

public static class CurrencyConfirmationEvaluator
{
    private const char HqGlyph='\uE03C';
    private static readonly string[] ExchangeMarkers=["换取","交换","兑换","购买","购入","要花费","Exchange","Purchase","Buy"];
    private static readonly string[] ForeignMarkers=["复活","返回","退出副本","离开","丢弃","分解","精制","传送","组队","交易申请","Return","Leave","Discard","Revive","Teleport"];
    private static readonly string[] ItemAreaMarkers=["以下道具","以下物品","如下道具","the following item"];
    private static readonly HashSet<string> OrdinaryUiLabels=new(StringComparer.OrdinalIgnoreCase)
    {
        "是","否","确认","取消","确定","关闭","好的","返回","继续","中止",
        "Yes","No","OK","Cancel","Confirm","Close",
        "货币交易","交换确认","购买确认","兑换确认","道具交换","道具兑换",
        "道具","道具名","获得道具","交换道具","兑换道具","以下道具","对象道具","目标道具",
        "数量","个数","持有数量","交换数量","购买数","购买数量","需要数量","兑换数量","获得数量",
        "费用","花费","总计","合计","单价","价格","余额","所持数量","当前持有",
        "不再显示","不再提示","以后不再显示","以后不再提示","下次不再显示"
    };
    private static readonly string[] OrdinaryUiPrefixes=
    [
        "持有数量","交换数量","购买数","购买数量","需要数量","兑换数量","获得数量","所持数量","当前持有",
        "费用","花费","总计","合计","单价","价格","余额","需要","消耗","持有"
    ];
    private static readonly Regex TrailingQtyRegex=new(@"(?:\s*[×xX\*]\s*([0-9][0-9,]*))\s*$",RegexOptions.Compiled);
    private static readonly Regex LeadingQtyRegex=new(@"^([0-9][0-9,]*)\s*(?:个|枚|份)\s*",RegexOptions.Compiled);
    private static readonly Regex PureQtyRegex=new(@"^[×xX\*]?\s*([0-9][0-9,]*)$",RegexOptions.Compiled);
    private static readonly Regex ExchangeVerbRegex=new(@"(?:换取|兑换|交换|购买|购入|获得|Exchange\s+for|Purchase|Buy)",RegexOptions.Compiled|RegexOptions.IgnoreCase);
    private static readonly Regex TrailingPromptPunctRegex=new(@"\s*(?:吗\s*[？?]?|[？?。！!]+)\s*$",RegexOptions.Compiled);

    public static string Sanitize(string? raw,int maxLen=80)
    {
        if(string.IsNullOrWhiteSpace(raw))return "";
        var chars=raw.Select(c=>c is '\r' or '\n' or '\t'?' ':c).Where(c=>!char.IsControl(c)).ToArray();
        var collapsed=Regex.Replace(new string(chars),@"\s+"," ").Trim();
        return collapsed.Length<=maxLen?collapsed:collapsed[..maxLen]+"…";
    }
    public static bool IsExchangePrompt(string? raw)
    {
        var text=Sanitize(raw,300);
        if(text.Length==0)return false;
        return ExchangeMarkers.Any(m=>text.Contains(m,StringComparison.OrdinalIgnoreCase)) ||
            CurrencyProfile.All.Any(p=>text.Contains(p.Name,StringComparison.Ordinal));
    }
    public static bool IsForeignPrompt(string? raw)
    {
        var text=Sanitize(raw,300);
        return text.Length>0 && !IsExchangePrompt(text) && ForeignMarkers.Any(m=>text.Contains(m,StringComparison.OrdinalIgnoreCase));
    }
    public static bool RefersToItemArea(string? raw)
    {
        var text=Sanitize(raw,300);
        return ItemAreaMarkers.Any(m=>text.Contains(m,StringComparison.OrdinalIgnoreCase));
    }
    public static ConfirmationEvaluation Evaluate(CurrencyGood good,int trades,CurrencyConfirmationSnapshot dialog)
    {
        if(!dialog.Visible)return new(ConfirmationVerdict.None,"未打开","确认框未显示。");
        var prompt=Sanitize(dialog.PromptText,300);
        var itemTexts=dialog.ItemTexts.Select(t=>Sanitize(t,120)).Where(t=>t.Length>0).Distinct(StringComparer.Ordinal).ToArray();
        var qtyTexts=dialog.QuantityTexts.Select(t=>Sanitize(t,40)).Where(t=>t.Length>0).Distinct(StringComparer.Ordinal).ToArray();
        var collectibleName=Sanitize(dialog.CollectibleItemName,120);
        var atkStrings=dialog.AtkStrings.Select(t=>Sanitize(t,120)).Where(t=>t.Length>0).Distinct(StringComparer.Ordinal).ToArray();
        var summary=$"win={dialog.WindowId}, parent={dialog.ParentId}, host={dialog.HostId}, linked={dialog.LinkedToShop}, ready={dialog.Ready}, yes={dialog.YesEnabled}, nodes={dialog.NodesLoaded}, prompt=\"{Sanitize(prompt,48)}\", items=[{string.Join("|",itemTexts.Take(3))}], qty=[{string.Join("|",qtyTexts.Take(3))}], cid={dialog.CollectibleItemId}, cname=\"{Sanitize(collectibleName,32)}\", atk={atkStrings.Length}";

        if(prompt.Length>0 && IsForeignPrompt(prompt))
            return new(ConfirmationVerdict.Foreign,"无关YesNo窗口",$"检测到非兑换确认框：{summary}");

        if(!dialog.Ready || !dialog.YesEnabled || !dialog.NodesLoaded)
            return new(ConfirmationVerdict.NotReady,"节点未就绪",$"确认框已显示但尚未就绪：{summary}");

        // An empty PromptText (even if separate item/quantity nodes already loaded) is NOT
        // sufficient evidence of external takeover; retain session and wait finitely.
        if(prompt.Length==0)
            return new(ConfirmationVerdict.NotReady,"节点未就绪",$"确认框正文尚未加载，保留会话继续等待：{summary}");

        var isExchange=IsExchangePrompt(prompt);
        if(!isExchange && !dialog.LinkedToShop)
            return new(ConfirmationVerdict.Foreign,"无关YesNo窗口",$"确认框既无兑换特征也未绑定当前商店：{summary}");
        if(!isExchange)
            return new(ConfirmationVerdict.Mismatch,"正文/商品信息不匹配",$"已绑定商店的确认框正文不匹配兑换格式：{summary}");

        var refersItemArea=RefersToItemArea(prompt);
        var currency=CurrencyProfile.Get(good.Wallet).Name;
        var wrongCurrency=CurrencyProfile.All.FirstOrDefault(p=>p.Wallet!=good.Wallet && prompt.Contains(p.Name,StringComparison.Ordinal));
        if(wrongCurrency!=null || !prompt.Contains(currency,StringComparison.Ordinal))
            return new(ConfirmationVerdict.Mismatch,"币种不符",$"预期币种 {currency}，{(wrongCurrency!=null?$"但正文出现 {wrongCurrency.Name}":"正文未包含该币种")}；{summary}");

        var expectedCost=(long)good.Cost*trades;
        if(!TryExtractCurrencyCost(prompt,currency,out var actualCost))
            return new(ConfirmationVerdict.Mismatch,"费用不符",$"正文未解析到有效费用数值（预期 {expectedCost}）；{summary}");
        if(actualCost!=expectedCost)
            return new(ConfirmationVerdict.Mismatch,"费用不符",$"预期费用 {expectedCost}，实际读取 {actualCost}；{summary}");

        var parsedQuantities=new List<long>();
        foreach(var q in qtyTexts)
            if(TryParseQuantityToken(q,out var qv))parsedQuantities.Add(qv);

        // Source 1: Structured CollectibleItemId (base item ID only; HQ/NQ is intentionally not distinguished).
        if(dialog.CollectibleItemId>0)
        {
            var baseId=dialog.CollectibleItemId>=1_000_000?dialog.CollectibleItemId-1_000_000:dialog.CollectibleItemId;
            if(baseId!=good.ItemId)
                return new(ConfirmationVerdict.Mismatch,"商品不符",$"CollectibleItemId 不符：预期 {good.ItemId}，实际 {dialog.CollectibleItemId}；{summary}");
        }

        // Source 2: Structured CollectibleItemName.
        var structuredNameMatched=false;
        if(collectibleName.Length>0)
        {
            var clean=NormalizeItemCandidate(collectibleName,out var suffixQty);
            if(!string.Equals(clean,good.Name,StringComparison.Ordinal))
                return new(ConfirmationVerdict.Mismatch,"商品不符",$"CollectibleItemName 不符：预期 {good.Name}，实际 {clean}；{summary}");
            if(suffixQty.HasValue)parsedQuantities.Add(suffixQty.Value);
            structuredNameMatched=true;
        }

        // Source 3: Dedicated item-area text nodes (filter pure quantity tokens and ordinary UI labels,
        // and reject when multiple conflicting real item candidates exist).
        var itemCandidates=new List<string>();
        foreach(var t in itemTexts)
        {
            if(TryParseQuantityToken(t,out var qv)){parsedQuantities.Add(qv);continue;}
            var clean=NormalizeItemCandidate(t,out var suffixQty);
            if(clean.Length==0)continue;
            if(!string.Equals(clean,good.Name,StringComparison.Ordinal) && IsOrdinaryUiLabel(t,clean,prompt))continue;
            if(!itemCandidates.Contains(clean,StringComparer.Ordinal))itemCandidates.Add(clean);
            if(string.Equals(clean,good.Name,StringComparison.Ordinal) && suffixQty.HasValue)parsedQuantities.Add(suffixQty.Value);
        }
        if(itemCandidates.Count>1)
            return new(ConfirmationVerdict.Mismatch,"商品不符",$"独立商品区域存在多个冲突商品候选 [{string.Join(", ",itemCandidates)}]，拒绝确认；{summary}");
        var itemAreaMatched=false;
        if(itemCandidates.Count==1)
        {
            if(!string.Equals(itemCandidates[0],good.Name,StringComparison.Ordinal))
                return new(ConfirmationVerdict.Mismatch,"商品不符",$"独立商品区域不符：预期 {good.Name}，实际 {itemCandidates[0]}；{summary}");
            itemAreaMatched=true;
        }

        // Source 4: Complete inline item name in PromptText (only when prompt does NOT defer to item area).
        var inlinePromptMatched=false;
        if(!refersItemArea && TryExtractInlineItemFromPrompt(prompt,out var inlineItem,out var inlineQty))
        {
            if(!string.Equals(inlineItem,good.Name,StringComparison.Ordinal))
                return new(ConfirmationVerdict.Mismatch,"商品不符",$"正文商品名称不符：预期 {good.Name}，实际 {inlineItem}；{summary}");
            if(inlineQty.HasValue)parsedQuantities.Add(inlineQty.Value);
            inlinePromptMatched=true;
        }

        // If prompt refers to the separate item box and neither structured item name nor item-area text has loaded yet,
        // wait finitely as NotReady (do NOT approve from arbitrary untyped AtkStrings).
        if(!structuredNameMatched && !itemAreaMatched && !inlinePromptMatched)
        {
            if(refersItemArea)
                return new(ConfirmationVerdict.NotReady,"节点未就绪",$"确认框独立商品区域尚未加载有效商品名称；{summary}");
            return new(ConfirmationVerdict.Mismatch,"商品不符",$"确认框未解析到匹配目标商品 {good.Name} 的完整商品名称；{summary}");
        }

        var expectedReceive=(long)good.ReceiveCount*trades;
        if(parsedQuantities.Count>0)
        {
            var mismatch=parsedQuantities.FirstOrDefault(q=>q!=expectedReceive);
            if(mismatch!=0)
                return new(ConfirmationVerdict.Mismatch,"数量不符",$"预期获得数量 {expectedReceive}（trades={trades}, receive={good.ReceiveCount}），实际读取 {string.Join(',',parsedQuantities.Distinct())}；{summary}");
            return new(ConfirmationVerdict.Matched,"匹配",$"已核对商品 {good.Name}、数量 {expectedReceive}、币种 {currency}、费用 {expectedCost}；{summary}");
        }

        if(expectedReceive>1)
            return new(ConfirmationVerdict.Mismatch,"数量不符",$"预期获得数量 {expectedReceive} 但确认框未读到商品数量字段，拒绝确认；{summary}");

        if(good.StackSize==1)
            return new(ConfirmationVerdict.Matched,"匹配",$"已核对不可堆叠单件商品 {good.Name}、币种 {currency}、费用 {expectedCost}（无数量角标，按费用=单价核验数量1）；{summary}");

        return new(ConfirmationVerdict.NotReady,"节点未就绪",$"已匹配商品与费用，但可堆叠商品数量角标尚未读到，等待节点就绪；{summary}");
    }

    public static bool HasUnambiguousOwnedItemEvidence(CurrencyGood good,CurrencyConfirmationSnapshot dialog)
    {
        if(!dialog.Visible)return false;
        var prompt=Sanitize(dialog.PromptText,300);
        if(prompt.Length>0 && IsForeignPrompt(prompt))return false;
        var matched=false;
        if(dialog.CollectibleItemId>0)
        {
            var baseId=dialog.CollectibleItemId>=1_000_000?dialog.CollectibleItemId-1_000_000:dialog.CollectibleItemId;
            if(baseId!=good.ItemId)return false;
            matched=true;
        }
        var cname=Sanitize(dialog.CollectibleItemName,120);
        if(cname.Length>0)
        {
            if(!string.Equals(NormalizeItemCandidate(cname,out _),good.Name,StringComparison.Ordinal))return false;
            matched=true;
        }
        var candidates=new List<string>();
        foreach(var raw in dialog.ItemTexts)
        {
            var t=Sanitize(raw,120);
            if(t.Length==0 || TryParseQuantityToken(t,out _))continue;
            var clean=NormalizeItemCandidate(t,out _);
            if(clean.Length==0)continue;
            if(!string.Equals(clean,good.Name,StringComparison.Ordinal) && IsOrdinaryUiLabel(t,clean,prompt))continue;
            if(!candidates.Contains(clean,StringComparer.Ordinal))candidates.Add(clean);
        }
        if(candidates.Count>1)return false;
        if(candidates.Count==1)
        {
            if(!string.Equals(candidates[0],good.Name,StringComparison.Ordinal))return false;
            matched=true;
        }
        return matched;
    }

    private static bool TryParsePositiveLong(string raw,out long value)
    {
        value=0;
        var clean=raw.Replace(",","",StringComparison.Ordinal).Trim();
        return clean.Length>0 && long.TryParse(clean,NumberStyles.Integer,CultureInfo.InvariantCulture,out value) && value>0;
    }
    private static bool TryParseQuantityToken(string raw,out long value)
    {
        value=0;
        var m=PureQtyRegex.Match(raw.Trim());
        return m.Success && TryParsePositiveLong(m.Groups[1].Value,out value);
    }
    private static string NormalizeItemCandidate(string raw,out long? qty)
    {
        qty=null;
        var s=raw.Replace(HqGlyph.ToString(),"",StringComparison.Ordinal).Trim();
        var lm=LeadingQtyRegex.Match(s);
        if(lm.Success && TryParsePositiveLong(lm.Groups[1].Value,out var lq))
        {
            qty=lq;
            s=s[lm.Length..].Trim();
        }
        var tm=TrailingQtyRegex.Match(s);
        if(tm.Success && TryParsePositiveLong(tm.Groups[1].Value,out var tq))
        {
            qty=tq;
            s=s[..tm.Index].Trim();
        }
        s=StripSingleOuterQuotes(s);
        if(!qty.HasValue)
        {
            var inner=TrailingQtyRegex.Match(s);
            if(inner.Success && TryParsePositiveLong(inner.Groups[1].Value,out var iq))
            {
                qty=iq;
                s=s[..inner.Index].Trim();
            }
        }
        return s.Trim();
    }
    private static string StripSingleOuterQuotes(string s)
    {
        if(s.Length<2)return s;
        (char Open,char Close)[] pairs=[('「','」'),('『','』'),('【','】'),('"','"')];
        foreach(var (open,close) in pairs)
        {
            if(s[0]==open && s[^1]==close && s.IndexOf(close,1,s.Length-2)<0)
                return s[1..^1].Trim();
        }
        return s;
    }
    private static bool IsOrdinaryUiLabel(string raw,string clean,string prompt)
    {
        if(prompt.Length>0 && (string.Equals(raw,prompt,StringComparison.Ordinal) || string.Equals(clean,prompt,StringComparison.Ordinal)))return true;
        if(OrdinaryUiLabels.Contains(raw) || OrdinaryUiLabels.Contains(clean))return true;
        foreach(var prefix in OrdinaryUiPrefixes)
        {
            if(!raw.StartsWith(prefix,StringComparison.Ordinal))continue;
            var rest=raw[prefix.Length..].TrimStart();
            if(rest.Length==0 || rest[0] is ':' or '：' or '×' or 'x' or 'X' || char.IsDigit(rest[0]))return true;
        }
        foreach(var profile in CurrencyProfile.All)
        {
            if(string.Equals(raw,profile.Name,StringComparison.Ordinal) || string.Equals(clean,profile.Name,StringComparison.Ordinal))return true;
            if(raw.StartsWith(profile.Name,StringComparison.Ordinal) &&
               Regex.IsMatch(raw[profile.Name.Length..],@"^\s*(?:[×xX\*]\s*)?[0-9][0-9,]*$"))return true;
        }
        return false;
    }
    private static bool TryExtractCurrencyCost(string prompt,string currencyName,out long cost)
    {
        cost=0;
        var idx=0;
        while((idx=prompt.IndexOf(currencyName,idx,StringComparison.Ordinal))>=0)
        {
            var after=prompt[(idx+currencyName.Length)..];
            var afterMatch=Regex.Match(after,@"^\s*(?:[×xX\*]\s*)?([0-9][0-9,]*)(?![0-9])");
            if(afterMatch.Success && TryParsePositiveLong(afterMatch.Groups[1].Value,out cost))return true;
            var before=prompt[..idx];
            var beforeMatch=Regex.Match(before,@"(?<![0-9])([0-9][0-9,]*)\s*(?:个|枚|份|点)?\s*$");
            if(beforeMatch.Success && TryParsePositiveLong(beforeMatch.Groups[1].Value,out cost))return true;
            idx+=currencyName.Length;
        }
        return false;
    }
    private static bool TryExtractInlineItemFromPrompt(string prompt,out string itemName,out long? qty)
    {
        itemName="";qty=null;
        Match? chosen=null;
        foreach(Match m in ExchangeVerbRegex.Matches(prompt))
        {
            if(InsideUnclosedQuote(prompt,m.Index))continue;
            chosen=m;
        }
        if(chosen==null)return false;
        var clause=prompt[(chosen.Index+chosen.Length)..].Trim();
        clause=TrailingPromptPunctRegex.Replace(clause,"").Trim();
        if(clause.Length==0 || RefersToItemArea(clause))return false;
        itemName=NormalizeItemCandidate(clause,out qty);
        return itemName.Length>0;
    }
    private static bool InsideUnclosedQuote(string text,int position)
    {
        int d1=0,d2=0,d3=0,d4=0;
        for(var i=0;i<position && i<text.Length;i++)
        {
            switch(text[i])
            {
                case '「':d1++;break;case '」':if(d1>0)d1--;break;
                case '『':d2++;break;case '』':if(d2>0)d2--;break;
                case '【':d3++;break;case '】':if(d3>0)d3--;break;
                case '"':d4^=1;break;
            }
        }
        return d1>0 || d2>0 || d3>0 || d4!=0;
    }
}

public sealed record NativeShopSnapshot
{
    public ulong Character {get;init;}
    public uint Territory {get;init;}
    public bool Available {get;init;}
    public bool CanBuy {get;init;}
    public bool WindowsClear {get;init;}
    public bool CatalogMatches {get;init;}
    public bool AgentActive {get;init;}
    public nint Receiver {get;init;}
    public uint ActiveEvent {get;init;}
    public uint[] Items {get;init;}=[];
    public uint[]? VisibleRows {get;init;}
    public bool RequireRowMapping {get;init;}
    public ushort WindowId {get;init;}
    public nint WindowAddress {get;init;}
    public uint DialogAddonId {get;init;}
    public int SelectedIndex {get;init;}=-1;
    public bool TransactionPending {get;init;}
    public bool QuantityDialog {get;init;}
    public bool QuantityReady {get;init;}
    public bool Confirmation {get;init;}
    public bool ConfirmationMatches {get;init;}
    public bool ConfirmationReady {get;init;}
    public bool ForeignDialog {get;init;}
    public bool ExternalNonShopDialog {get;init;}
    public CurrencyConfirmationSnapshot? ConfirmationDialog {get;init;}
    public string Detail {get;init;}="";
}
public interface INativeCurrencyApi
{
    NativeShopSnapshot Read(CurrencyGood good);
    void Start(CurrencyGood good);
    void Buy(int index,int trades);
    void ConfirmQuantity(int trades);
    void ConfirmPurchase();
    void Close(CurrencyGood good,NativeShopSnapshot snapshot,bool ownAgent,bool ownWindow,bool ownEvent,bool completeEvent,bool ownConfirmation=false);
}

public static class NativeCurrencyMatcher
{
    // Agent indices are runtime indices. A filtered/reordered SpecialShop list
    // need not have the same length or index as the sheet's original rows.
    public static int Find(CurrencyGood good,IReadOnlyList<uint> actual,uint[]? visibleRows,out string detail,bool requireRowMapping=false)
    {
        var encoded=good.ItemId+(good.HighQuality?1_000_000u:0);
        var matches=Enumerable.Range(0,actual.Count).Where(i=>actual[i]==encoded).ToArray();
        if(matches.Length==1 && !requireRowMapping){detail=$"实际商品列表唯一匹配，index={matches[0]}；不要求表行数与可见数量相等。";return matches[0];}
        if(matches.Length==0){detail=$"实际商品列表尚无目标 {encoded}，共 {actual.Count} 项。";return -1;}
        if(visibleRows?.Length==actual.Count)
        {
            var mapped=matches.Where(i=>visibleRows[i]==good.RowIndex).ToArray();
            if(mapped.Length==1){detail="同物品多条目，按有效可见行映射消歧。";return mapped[0];}
        }
        detail="同一实际商店存在多个相同物品条目，且没有可靠行映射，拒绝猜测购买。";return -1;
    }
}

public sealed class NativeCurrencyShop(INativeCurrencyApi api)
{
    private const double ConfirmNotReadyTimeoutSeconds=5.0;
    private CurrencyGood? good;
    private ulong character;
    private uint territory;
    private nint receiver;
    private CurrencyWindowLease? window;
    private bool closing,submitted,quantitySent,confirmationSent,completeSent;
    private double startedAt,closingAt=-1,nextClose,clearSince=-1,confirmNotReadySince=-1;
    private int index=-1,preBuySelectedIndex=-1,trades,closeAttempts;
    public bool Busy=>good!=null;
    public bool Failed {get;private set;}
    public string DiagnosticBranch {get;private set;}="";
    public string Detail {get;private set;}="购买执行：原生兑换商店（OmenTools 事件与游戏界面）。";

    public bool Begin(CurrencyGood selection,double now,out string detail)
    {
        if(Busy){detail="上次兑换会话尚未收尾。";return false;}
        var state=api.Read(selection);
        if(!selection.Valid || state.Character==0 || state.Territory!=CurrencyProfile.Get(selection.Wallet).Territory ||
           !state.Available || !state.CanBuy || !state.WindowsClear || !state.CatalogMatches)
        {detail="兑换前置条件不满足："+state.Detail;return false;}
        good=selection;character=state.Character;territory=state.Territory;receiver=0;
        window=new(character,territory,new HashSet<uint>{selection.ShopId});
        Failed=closing=submitted=quantitySent=confirmationSent=completeSent=false;
        startedAt=now;closingAt=clearSince=confirmNotReadySince=-1;nextClose=0;
        index=preBuySelectedIndex=-1;trades=closeAttempts=0;DiagnosticBranch="";
        try{api.Start(selection);Detail=$"已请求商店事件 {selection.ShopId}，等待实际商品列表；币种 {CurrencyProfile.Get(selection.Wallet).ItemId}。";}
        catch(Exception ex){Fail("商店开启异常，先清理本次事件："+ex.Message,"商店开启异常");}
        detail=Detail;return true; // even a partially sent Start remains owned until cleanup
    }
    public CurrencyShopObservation Observe(CurrencyGood selection)
    {
        if(good!=selection || !Busy)return new(false,false,false,Detail,Failed);
        var state=api.Read(selection);Bind(state);
        if(!Same(state))return new(false,false,true,"角色、区域或商店上下文已变化。",true);
        if(TryClassifyForeign(selection,state,out var foreignBranch,out var foreignReason))
            return new(false,false,true,$"[{foreignBranch}] {foreignReason}",true);
        if(closing || Failed)return new(false,true,false,Detail,Failed);
        if(!state.CatalogMatches)return new(false,false,false,"游戏表中的物品、品质、币种、价格或所得数量已改变。",true);
        if(!state.CanBuy)return new(false,true,false,"角色动作状态尚未允许兑换："+state.Detail);
        if(!OwnAgent(state) || state.Items.Length==0)return new(false,true,false,"等待本次商店接收者及实际商品列表；"+state.Detail);
        var eval=EvaluateConfirmation(selection,state);
        if(eval.Verdict==ConfirmationVerdict.NotReady)
            return new(false,true,false,$"[{eval.Branch}] {eval.Detail}");
        if(eval.Verdict==ConfirmationVerdict.Mismatch)
            return new(false,false,false,$"[{eval.Branch}] {eval.Detail}",true);
        if(state.QuantityDialog || eval.Verdict==ConfirmationVerdict.Matched || state.TransactionPending)
            return new(false,true,false,"等待本笔数量、购买确认或服务端交易完成。");
        var found=NativeCurrencyMatcher.Find(selection,state.Items,state.VisibleRows,out var reason,state.RequireRowMapping);
        Detail=reason+" "+state.Detail;
        return new(found>=0,false,false,Detail);
    }
    public bool Submit(CurrencyGood selection,int count,out string detail)
    {
        detail="本次交易尚未核验或商店不匹配。";
        if(submitted || count is <1 or >99 || !selection.Valid || count>selection.StackSize/selection.ReceiveCount || !Observe(selection).Ready)return false;
        var state=api.Read(selection);Bind(state);
        if(!Same(state) || TryClassifyForeign(selection,state,out _,out _) || !OwnAgent(state) || !state.CanBuy || !state.CatalogMatches ||
           state.QuantityDialog || IsConfirmationVisible(state) || state.TransactionPending)return false;
        index=NativeCurrencyMatcher.Find(selection,state.Items,state.VisibleRows,out detail,state.RequireRowMapping);if(index<0)return false;
        preBuySelectedIndex=state.SelectedIndex;
        trades=count;submitted=true;quantitySent=confirmationSent=false;confirmNotReadySince=-1;
        window?.ClearConfirmation();
        try{api.Buy(index,count);Detail=detail=$"已向原生商店提交 index={index}, trades={count}, event={selection.ShopId}, preSelected={preBuySelectedIndex}；等待双向收据。";return true;}
        catch(Exception ex){Fail("购买提交异常，不重发该笔："+ex.Message,"购买提交异常");detail=Detail;return false;}
    }
    public void Confirm(CurrencyGood selection,int count)
    {
        if(!submitted || closing || Failed || good!=selection || trades!=count)return;
        var state=api.Read(selection);Bind(state);
        if(!Same(state) || !OwnAgent(state) || !state.CanBuy || !state.CatalogMatches)return;
        if(TryClassifyForeign(selection,state,out var foreignBranch,out var foreignReason))
        {
            FailForeign(foreignBranch,foreignReason);
            return;
        }
        if(NativeCurrencyMatcher.Find(selection,state.Items,state.VisibleRows,out _,state.RequireRowMapping)!=index)
        {
            Fail($"[商品列表变化] 实际商品索引已不再指向 index={index}，拒绝确认并收尾。{state.Detail}","商品列表变化");
            return;
        }
        var selectedChanged=state.SelectedIndex>=0 && state.SelectedIndex!=index && state.SelectedIndex!=preBuySelectedIndex;
        if(selectedChanged)
        {
            Fail($"[选中索引变化] 预期索引 {index}，实际 {state.SelectedIndex}（提交前 {preBuySelectedIndex}），拒绝确认并收尾。{state.Detail}","选中索引变化");
            return;
        }
        try
        {
            if(state.QuantityDialog)
            {
                if(state.SelectedIndex!=index)
                {
                    if(state.SelectedIndex>=0)
                        Fail($"[选中索引变化] 数量窗口选中索引不符：预期 {index}，实际 {state.SelectedIndex}，拒绝确认并收尾。","选中索引变化");
                    else
                    {
                        DiagnosticBranch="选中索引未就绪";
                        Detail=$"[选中索引未就绪] 数量窗口可见但 SelectedIndex={state.SelectedIndex}，等待与预期索引 {index} 一致。";
                    }
                    return;
                }
                if(state.QuantityReady && !quantitySent){quantitySent=true;api.ConfirmQuantity(count);}
                return;
            }
            var eval=EvaluateConfirmation(selection,state);
            if(eval.Verdict==ConfirmationVerdict.NotReady)
            {
                DiagnosticBranch=eval.Branch;
                Detail=$"[{eval.Branch}] 确认框等待节点就绪，暂不确认：{eval.Detail}";
                return;
            }
            if(eval.Verdict==ConfirmationVerdict.Mismatch)
            {
                CaptureOwnedConfirmation(selection,state);
                Fail($"[{eval.Branch}] 确认框内容与本次交易不符，拒绝确认并取消关闭：{eval.Detail}",eval.Branch);
                return;
            }
            if(eval.Verdict!=ConfirmationVerdict.Matched)return;
            // For structured real-dialog snapshots, require either SelectedIndex==index OR unchanged/unset (-1 / preBuy)
            // because AgentShop.SendEvent may not update SelectedItemIndex while the dialog itself verified all 4 fields.
            // For legacy snapshots without ConfirmationDialog, preserve strict SelectedIndex==index.
            if(state.ConfirmationDialog==null && state.SelectedIndex!=index)
            {
                Fail($"[选中索引变化] 预期索引 {index}，实际 {state.SelectedIndex}，拒绝确认并收尾。","选中索引变化");
                return;
            }
            CaptureOwnedConfirmation(selection,state);
            var ready=state.ConfirmationDialog?.Ready??state.ConfirmationReady;
            var yesEnabled=state.ConfirmationDialog?.YesEnabled??state.ConfirmationReady;
            if(ready && yesEnabled && !confirmationSent)
            {
                confirmationSent=true;
                api.ConfirmPurchase();
                DiagnosticBranch="匹配";
                Detail=$"[匹配] 已确认本次原生兑换（selected={state.SelectedIndex}/{index}, dialogAddon={state.DialogAddonId}）：{eval.Detail}";
            }
        }
        catch(Exception ex){Fail("购买确认异常，不重复确认："+ex.Message,"购买确认异常");}
    }
    public void ReceiptVerified()
    {
        submitted=false;quantitySent=confirmationSent=false;confirmNotReadySince=-1;preBuySelectedIndex=-1;
        window?.ClearConfirmation();
    }
    public void Close(){if(Busy)closing=true;}
    public void Tick(double now)
    {
        if(good is not {} selection)return;
        NativeShopSnapshot state;
        try{state=api.Read(selection);Bind(state);}
        catch(Exception ex){Fail("读取商店异常，等待可验证的收尾状态："+ex.Message,"读取商店异常");return;}
        if(!state.Available){closing=true;Detail="角色正在读图或尚未加载，等待可验证状态再收尾，不派发商店事件。";return;}
        if(!Same(state))
        {
            // Never close UI or send a game event under another character/zone.
            DiagnosticBranch="上下文变化";
            Detail="角色或区域已变化，释放旧会话，不向新区域发送旧商店事件。";Reset();return;
        }
        if(TryClassifyForeign(selection,state,out var foreignBranch,out var foreignReason))
        {
            FailForeign(foreignBranch,foreignReason);
            return;
        }
        if(!closing)
        {
            if(!state.CanBuy || now-startedAt>=180)
            {
                Fail("角色状态变化或购买会话超时，结束本次购买。","状态或会话超时");
            }
            else if(submitted)
            {
                var eval=EvaluateConfirmation(selection,state);
                if(eval.Verdict==ConfirmationVerdict.NotReady)
                {
                    if(confirmNotReadySince<0)confirmNotReadySince=now;
                    DiagnosticBranch=eval.Branch;
                    Detail=$"[{eval.Branch}] 确认框已显示但节点尚未就绪，保留会话继续读取：{eval.Detail}";
                    if(now-confirmNotReadySince>=ConfirmNotReadyTimeoutSeconds)
                    {
                        if(CanOwnConfirmation(selection,state,eval))CaptureOwnedConfirmation(selection,state);
                        Fail($"[{eval.Branch}] 确认框节点等待超过{ConfirmNotReadyTimeoutSeconds:0}秒仍未就绪，停止确认并进入收尾：{eval.Detail}",eval.Branch);
                    }
                }
                else if(eval.Verdict==ConfirmationVerdict.Mismatch)
                {
                    confirmNotReadySince=-1;
                    if(CanOwnConfirmation(selection,state,eval))CaptureOwnedConfirmation(selection,state);
                    Fail($"[{eval.Branch}] 确认框核对不符，拒绝确认并进入收尾：{eval.Detail}",eval.Branch);
                }
                else
                {
                    confirmNotReadySince=-1;
                    if(eval.Verdict==ConfirmationVerdict.Matched)CaptureOwnedConfirmation(selection,state);
                }
            }
        }
        if(!closing)return;
        if(closingAt<0)closingAt=now;
        var ownAgent=OwnAgent(state);
        var ownWindow=window?.Owns(character,territory,selection.ShopId,state.WindowId,state.WindowAddress)==true;
        var ownEvent=state.ActiveEvent==selection.ShopId;
        var closeEval=EvaluateConfirmation(selection,state);
        var ownConfirmation=CanOwnConfirmation(selection,state,closeEval);
        if(ownConfirmation)CaptureOwnedConfirmation(selection,state);
        var confirmVisible=IsConfirmationVisible(state);
        var confirmReady=state.ConfirmationDialog?.Ready??state.ConfirmationReady;
        if(state.Available && confirmVisible && !ownConfirmation)
        {
            DiagnosticBranch="未确认确认框归属";
            Detail=$"[未确认确认框归属] 存在未证实归属的确认框，保持保护不操作外部窗口；{closeEval.Detail}";
            clearSince=-1;
            return;
        }
        var closingAddressChanged=IsClosingWindowAddressTransition(state);
        if(state.Available && closingAddressChanged)
        {
            // After EventComplete is sent during closing, the game may briefly reconstruct or
            // relocate the same shop addon while tearing down the event. Do not claim ownership
            // of the new address, do not close it, do not reset closeAttempts or resend EventComplete,
            // and do not mark the verified trade as failed; continue observing actual release.
            clearSince=-1;
            DiagnosticBranch="收尾窗口变化";
            Detail=now-closingAt>=15
                ? $"[收尾窗口变化] 商店收尾尚未实际确认（窗口地址变化为 id={state.WindowId}@{state.WindowAddress:X}，原 id={window!.AddonId}@{window.Address:X}，不操作新地址窗口）；保留保护，禁止新购买和传送。 {state.Detail}"
                : $"[收尾窗口变化] 收尾阶段检测到同ID商店窗口地址变化（id={state.WindowId}@{state.WindowAddress:X}，原 id={window!.AddonId}@{window.Address:X}），不关闭新地址窗口，继续观察窗口与交互实际释放。 {state.Detail}";
            return;
        }
        if(state.Available && now>=nextClose && closeAttempts<3 && (!state.WindowsClear || !completeSent))
        {
            // If our own confirmation dialog just appeared and is not yet ready for cancel callback,
            // wait briefly (up to 3s from closingAt) before burning a close attempt.
            if(confirmVisible && ownConfirmation && !confirmReady && now-closingAt<3)
            {
                Detail=$"[收尾等待确认框就绪] 保留归属，等待确认框就绪后取消：{closeEval.Detail}";
                return;
            }
            nextClose=now+1.5;closeAttempts++;
            // Complete even when merchandise matching failed, or Start never
            // produced a window. The event ID is the one we ourselves sent.
            var complete=!completeSent;
            try
            {
                api.Close(selection,state,ownAgent,ownWindow,ownEvent,complete,ownConfirmation);
                if(complete)completeSent=true;
            }
            catch(Exception ex){Detail="原生商店收尾调用异常："+ex.Message;}
        }
        if(state.Available && state.WindowsClear)
        {
            if(clearSince<0)clearSince=now;
            // Quarantine a late opening event; do not use a fixed two-second
            // delay as evidence that the event and its UI have ended.
            if(completeSent && now-clearSince>=1 && now-closingAt>=3 && now-startedAt>=5)
            {Detail="本次商店事件已结束，窗口及交互状态已连续确认关闭。";Reset();}
        }
        else clearSince=-1;
        if(Busy && now-closingAt>=15)Detail="商店收尾尚未实际确认；已限制关闭重试，保留保护，禁止新购买和传送。 "+state.Detail;
    }
    private bool Same(NativeShopSnapshot s)=>s.Character==character && s.Territory==territory;
    private bool OwnAgent(NativeShopSnapshot s)=>receiver!=0 && s.AgentActive && s.Receiver==receiver;
    private static bool IsConfirmationVisible(NativeShopSnapshot s)=>s.ConfirmationDialog?.Visible??s.Confirmation;
    private ConfirmationEvaluation EvaluateConfirmation(CurrencyGood selection,NativeShopSnapshot s)
    {
        if(s.ConfirmationDialog is {} dialog)
            return CurrencyConfirmationEvaluator.Evaluate(selection,Math.Max(1,trades),dialog);
        if(!s.Confirmation)return new(ConfirmationVerdict.None,"未打开","确认框未显示。");
        if(s.ForeignDialog && !s.ConfirmationMatches)return new(ConfirmationVerdict.Foreign,"无关YesNo窗口","检测到未匹配确认框。");
        if(!s.ConfirmationMatches)return new(ConfirmationVerdict.Mismatch,"正文/商品信息不匹配","确认框文本与目标商品不匹配。");
        if(!s.ConfirmationReady)return new(ConfirmationVerdict.NotReady,"节点未就绪","确认框尚未就绪。");
        return new(ConfirmationVerdict.Matched,"匹配","确认框已匹配。");
    }
    private bool CanOwnConfirmation(CurrencyGood selection,NativeShopSnapshot s,ConfirmationEvaluation eval)
    {
        if(!IsConfirmationVisible(s))return false;
        var hasShopOwnership=OwnAgent(s) || s.ActiveEvent==selection.ShopId ||
            window?.Owns(character,territory,selection.ShopId,s.WindowId,s.WindowAddress)==true;
        if(s.ConfirmationDialog is {} dialog)
        {
            if(eval.Verdict==ConfirmationVerdict.Foreign)return false;
            if(dialog.WindowId!=0 && window?.OwnsConfirmation(character,territory,s.ActiveEvent,dialog.WindowId)==true)return true;
            if(!hasShopOwnership)return false;
            if(dialog.LinkedToShop)return true;
            if(!submitted)return false;
            return eval.Verdict is ConfirmationVerdict.Matched or ConfirmationVerdict.Mismatch ||
                eval.Verdict==ConfirmationVerdict.NotReady &&
                (CurrencyConfirmationEvaluator.IsExchangePrompt(dialog.PromptText) ||
                 CurrencyConfirmationEvaluator.HasUnambiguousOwnedItemEvidence(selection,dialog));
        }
        return hasShopOwnership && s.ConfirmationMatches;
    }
    private void CaptureOwnedConfirmation(CurrencyGood selection,NativeShopSnapshot s)
    {
        if(s.ConfirmationDialog is {Visible:true,WindowId:>0} dialog)
            window?.CaptureConfirmation(character,territory,s.ActiveEvent!=0?s.ActiveEvent:selection.ShopId,dialog.WindowId);
    }
    private bool TryClassifyForeign(CurrencyGood selection,NativeShopSnapshot s,out string branch,out string reason)
    {
        if(s.ExternalNonShopDialog)
        {
            branch="外部对话窗口";
            reason=$"检测到非商店对话窗口（SelectString/SelectIconString/Talk），不操作外部窗口。{s.Detail}";
            return true;
        }
        if((s.AgentActive || !s.WindowsClear) && s.ActiveEvent!=0 && s.ActiveEvent!=selection.ShopId)
        {
            branch="事件变化";
            reason=$"当前活动事件已变为 {s.ActiveEvent}（预期 {selection.ShopId}），释放归属不关闭外部窗口。{s.Detail}";
            return true;
        }
        if(receiver!=0 && s.AgentActive && s.Receiver!=0 && s.Receiver!=receiver)
        {
            branch="接收者变化";
            reason=$"AgentShop 接收者已变为 {s.Receiver:X}（原 {receiver:X}），释放归属不关闭外部窗口。{s.Detail}";
            return true;
        }
        if(window is {Address:not 0} && s.WindowAddress!=0 && (s.WindowAddress!=window.Address || s.WindowId!=window.AddonId))
        {
            if(IsClosingWindowAddressTransition(s))
            {
                // Handled in Tick as a closing-phase transitional state (not external takeover,
                // not owned for closing, and never clears the cleanup barrier).
            }
            else
            {
                branch="窗口变化";
                reason=$"商店窗口已变为 id={s.WindowId}@{s.WindowAddress:X}（原 id={window.AddonId}@{window.Address:X}），释放归属不关闭外部窗口。{s.Detail}";
                return true;
            }
        }
        if(s.ConfirmationDialog is {} dialog)
        {
            if(dialog.Visible)
            {
                var eval=CurrencyConfirmationEvaluator.Evaluate(selection,Math.Max(1,trades),dialog);
                if(eval.Verdict==ConfirmationVerdict.Foreign)
                {
                    branch=eval.Branch;
                    reason=$"检测到与本次兑换无关的确认框，释放归属不操作外部窗口：{eval.Detail}";
                    return true;
                }
                if(!submitted && !dialog.LinkedToShop &&
                   !(dialog.WindowId!=0 && window?.OwnsConfirmation(character,territory,s.ActiveEvent,dialog.WindowId)==true))
                {
                    branch="无关YesNo窗口";
                    reason=$"尚未提交购买却出现未绑定商店的确认框，释放归属不操作外部窗口：{eval.Detail}";
                    return true;
                }
            }
        }
        else if(s.ForeignDialog)
        {
            branch="外部对话窗口";
            reason=$"检测到非本次购买的外部对话或确认窗口，释放归属不操作外部窗口。{s.Detail}";
            return true;
        }
        branch="";reason="";return false;
    }
    private bool IsClosingWindowAddressTransition(NativeShopSnapshot s)=>
        closing && completeSent && window is {Address:not 0} &&
        s.WindowAddress!=0 && s.WindowId==window.AddonId && s.WindowAddress!=window.Address;
    private void Bind(NativeShopSnapshot s)
    {
        if(!Same(s) || TryClassifyForeign(good!,s,out _,out _))return;
        if(receiver==0 && s.AgentActive && s.Receiver!=0)receiver=s.Receiver; // independent of a merchandise match
        if((OwnAgent(s) || s.ActiveEvent==good!.ShopId) && s.WindowId!=0 && s.WindowAddress!=0)
            window?.Capture(character,territory,true,good!.ShopId,s.WindowId,s.WindowAddress);
    }
    private void Fail(string reason,string branch=""){Failed=true;closing=true;if(branch.Length>0)DiagnosticBranch=branch;Detail=reason;}
    private void FailForeign(string branch,string reason)
    {
        Failed=true;DiagnosticBranch=branch;
        Detail=$"[{branch}] {reason}";
        Reset();
    }
    private void Reset(){good=null;receiver=0;window=null;submitted=false;confirmNotReadySince=-1;preBuySelectedIndex=-1;}
}
