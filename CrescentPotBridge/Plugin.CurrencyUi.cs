using System.Numerics;
using CrescentPotBridge.Core;
using Dalamud.Bindings.ImGui;

namespace CrescentPotBridge;

public sealed partial class Plugin
{
    private int currencyWalletIndex;
    private string currencyFilter="";
    private bool currencyOnlySelected;

    private static string ShortWalletName(CurrencyWallet wallet)=>wallet switch
    {
        CurrencyWallet.SouthSilver=>"南岛 · 银币",
        CurrencyWallet.SouthGold=>"南岛 · 金币",
        CurrencyWallet.NorthSilver=>"北岛 · 白银币",
        CurrencyWallet.NorthGold=>"北岛 · 白金币",
        _=>wallet.ToString()
    };

    private bool DrawCurrencyTab()
    {
        var changed=false;
        config.Purchases??=new();
        var settings=config.Purchases;
        var avail=ImGui.GetContentRegionAvail();
        var dl=ImGui.GetWindowDrawList();

        // --- Row 1: Unified Master Toggle + Live Purchase Status + Bag Slots (44px) ---
        const float topBarH=44f;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(12f,8f));
        if(ImGui.BeginChild("##CurTopBar",new Vector2(avail.X,topBarH),true,
            ImGuiWindowFlags.AlwaysUseWindowPadding|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse))
        {
            var innerW=ImGui.GetContentRegionAvail().X;
            ImGui.BeginDisabled(engine.Active);
            var enabled=settings.Enabled;
            if(CompactToggle("##CurMaster","空闲时自动购买",ref enabled))
            {
                settings.Enabled=enabled;
                changed=true;
            }
            ImGui.EndDisabled();

            ImGui.SameLine(0f,6f);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY()+4f);
            HelpMark("只兑换当前岛的钱币。没有寻宝状态、战斗与实际罐子FATE，且下一罐尚未临近时，才亚返回营地购买。失败后冷却并继续主流程。\n按四种钱币各自的原生兑换商店购买，同一商品可分别配置银币和金币规则，每笔重新核对币种、价格及所得数量。");
            var leftEndScreenX=ImGui.GetItemRectMax().X+12f;

            // Right-aligned bag slots pill + right-aligned fit-to-content status pill (never overlaps left toggle)
            var winPos=ImGui.GetWindowPos();
            var rightEndScreenX=winPos.X+ImGui.GetWindowSize().X-12f;
            var bagText=purchaseDisplay.Available?$"背包空格：{purchaseDisplay.EmptySlots}":"背包未读取";
            var bagW=MathF.Max(96f,ImGui.CalcTextSize(bagText).X+20f);
            var bagPos=new Vector2(rightEndScreenX-bagW,winPos.Y+10f);

            var isIdleDefault=!engine.Active && engine.PurchasesCompleted==0 &&
                (engine.PurchaseDetail is "自动购买未开启。" or "等待当前岛货币达到购买条件。");
            string statusFull,statusShort;
            Vector4 stBg,stBorder,stDot,stText;
            if(isIdleDefault)
            {
                if(settings.Enabled)
                {
                    statusShort="已启用（启动后生效）";
                    statusFull="已启用空闲时自动购买，点击「启动自动流程」后生效。";
                    stBg=ColGreenBg;stBorder=ColGreenBorder;stDot=ColGreen;stText=ColGreenText;
                }
                else
                {
                    statusShort="自动购买未开启";
                    statusFull="空闲时自动购买未开启。";
                    stBg=ColCardInner;stBorder=ColBorder;stDot=ColTextMuted;stText=ColTextMuted;
                }
            }
            else
            {
                statusFull=$"{engine.PurchaseDetail}（本次已核验 {engine.PurchasesCompleted} 笔）";
                statusShort=engine.PurchasesCompleted>0
                    ? $"{engine.PurchaseDetail} · 已核验{engine.PurchasesCompleted}笔"
                    : engine.PurchaseDetail;
                var isDone=engine.PurchaseDetail.Contains("已完成") || engine.PurchaseDetail.Contains("部分商品购买成功");
                var isWarn=engine.PurchaseDetail.Contains("失败") || engine.PurchaseDetail.Contains("尚未确认") || engine.PurchaseDetail.Contains("未确认") || engine.PurchaseDetail.Contains("异常");
                stBg=isWarn?ColAmberBg:isDone?ColGreenBg:ColCardInner;
                stBorder=isWarn?ColAmberBorder:isDone?ColGreenBorder:ColBorder;
                stDot=isWarn?ColAmber:isDone?ColGreen:settings.Enabled?ColAccent:ColTextMuted;
                stText=isWarn?ColAmber:isDone?ColGreenText:ColTextSoft;
            }

            var availStatusW=MathF.Max(80f,bagPos.X-8f-leftEndScreenX);
            var desiredStatusW=ImGui.CalcTextSize(statusShort).X+30f;
            var statusW=MathF.Min(availStatusW,MathF.Max(110f,desiredStatusW));
            var statusPos=new Vector2(bagPos.X-8f-statusW,winPos.Y+10f);

            var wdl=ImGui.GetWindowDrawList();
            wdl.AddRectFilled(statusPos,statusPos+new Vector2(statusW,24f),ImGui.GetColorU32(stBg),6f);
            wdl.AddRect(statusPos,statusPos+new Vector2(statusW,24f),ImGui.GetColorU32(stBorder),6f,ImDrawFlags.None,1f);
            wdl.AddCircleFilled(statusPos+new Vector2(11f,12f),3.3f,ImGui.GetColorU32(stDot));
            var fittedStatus=FitTextToWidth(statusShort,statusW-26f);
            var stSize=ImGui.CalcTextSize(fittedStatus);
            wdl.AddText(statusPos+new Vector2(20f,(24f-stSize.Y)*0.5f),ImGui.GetColorU32(stText),fittedStatus);
            ImGui.SetCursorScreenPos(statusPos);
            ImGui.InvisibleButton("##CurStatusTip",new Vector2(statusW,24f));
            if(ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.PushTextWrapPos(380f);
                ImGui.TextUnformatted(statusFull);
                ImGui.PopTextWrapPos();
                ImGui.EndTooltip();
            }

            wdl.AddRectFilled(bagPos,bagPos+new Vector2(bagW,24f),ImGui.GetColorU32(ColCardInner),6f);
            wdl.AddRect(bagPos,bagPos+new Vector2(bagW,24f),ImGui.GetColorU32(ColBorder),6f,ImDrawFlags.None,1f);
            var btSize=ImGui.CalcTextSize(bagText);
            wdl.AddText(bagPos+new Vector2((bagW-btSize.X)*0.5f,(24f-btSize.Y)*0.5f),ImGui.GetColorU32(ColTextSoft),bagText);
            ImGui.SetCursorScreenPos(bagPos);
            ImGui.InvisibleButton("##CurBagTip",new Vector2(bagW,24f));
            if(ImGui.IsItemHovered())ImGui.SetTooltip(purchaseDisplay.Detail);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();

        ImGui.Spacing();

        // --- Row 2: 4 Clickable Wallet Monitor + Selector Cards (68px) ---
        const float walletGap=8f;
        const float walletH=68f;
        var cardW=(avail.X-walletGap*3f)/4f;
        var rowStart=ImGui.GetCursorScreenPos();

        for(var i=0;i<CurrencyProfile.All.Length;i++)
        {
            var profile=CurrencyProfile.All[i];
            var wRule=settings.For(profile.Wallet);
            var balance=purchaseDisplay.Balance(profile.Wallet);
            var selected=currencyWalletIndex==i;
            var enabledItems=wRule.Items.Values.Count(x=>x!=null && x.Enabled && x.Quantity>0);

            var pos=new Vector2(rowStart.X+i*(cardW+walletGap),rowStart.Y);
            ImGui.SetCursorScreenPos(pos);
            if(ImGui.InvisibleButton($"##WalletCard_{i}",new Vector2(cardW,walletH)))
                currencyWalletIndex=i;
            var hovered=ImGui.IsItemHovered();

            var bg=selected?new Vector4(0.180f,0.114f,0.153f,1f):hovered?ColFrameHover:ColCardBg;
            var border=selected?ColAccent:hovered?ColAccentBorder:ColBorder;
            dl.AddRectFilled(pos,pos+new Vector2(cardW,walletH),ImGui.GetColorU32(bg),9f);
            dl.AddRect(pos,pos+new Vector2(cardW,walletH),ImGui.GetColorU32(border),9f,ImDrawFlags.None,selected?1.6f:1f);

            // Top-left: short wallet name
            dl.AddText(pos+new Vector2(11f,8f),ImGui.GetColorU32(selected?ColText:ColTextSoft),ShortWalletName(profile.Wallet));

            // Top-right: compact rule badge
            var badgeText=!wRule.Enabled?"未启用":$"开·{enabledItems}项";
            var bSize=ImGui.CalcTextSize(badgeText);
            var bW=bSize.X+12f;
            var bMin=new Vector2(pos.X+cardW-bW-9f,pos.Y+7f);
            var bMax=bMin+new Vector2(bW,17f);
            var bBg=!wRule.Enabled?ColCardInner:selected?ColAccentPill:ColGreenBg;
            var bBorder=!wRule.Enabled?ColBorder:selected?ColAccentBorder:ColGreenBorder;
            var bCol=!wRule.Enabled?ColTextMuted:selected?ColAccentHover:ColGreenText;
            dl.AddRectFilled(bMin,bMax,ImGui.GetColorU32(bBg),8f);
            dl.AddRect(bMin,bMax,ImGui.GetColorU32(bBorder),8f,ImDrawFlags.None,1f);
            dl.AddText(new Vector2(bMin.X+6f,bMin.Y+(17f-bSize.Y)*0.5f),ImGui.GetColorU32(bCol),badgeText);

            // Middle-left: balance; Middle-right: threshold
            var balText=balance<0?"未读取":balance.ToString("N0");
            var reached=balance>=0 && wRule.Enabled && balance>=wRule.Threshold;
            var balCol=reached?ColAmber:selected?ColText:ColTextSoft;
            dl.AddText(pos+new Vector2(11f,29f),ImGui.GetColorU32(balCol),balText);

            var thText=$"阈值 {wRule.Threshold}";
            var thSize=ImGui.CalcTextSize(thText);
            dl.AddText(new Vector2(pos.X+cardW-thSize.X-10f,pos.Y+30f),ImGui.GetColorU32(ColTextMuted),thText);

            // Bottom progress bar toward threshold
            var barW=cardW-22f;
            var barMin=pos+new Vector2(11f,54f);
            var ratio=balance<=0?0f:Math.Clamp((float)balance/Math.Max(1,wRule.Threshold),0f,1f);
            var barCol=!wRule.Enabled?ColTextMuted:reached?ColAmber:selected?ColAccent:ColGreen;
            dl.AddRectFilled(barMin,barMin+new Vector2(barW,4f),ImGui.GetColorU32(ColDivider),2f);
            if(ratio>0f)
                dl.AddRectFilled(barMin,barMin+new Vector2(MathF.Max(4f,barW*ratio),4f),ImGui.GetColorU32(barCol),2f);

            if(hovered)
                ImGui.SetTooltip($"{profile.Name}\n当前余额：{balText}\n触发余额：{wRule.Threshold} ｜ 最低保留：{wRule.Reserve}\n规则状态：{(wRule.Enabled?"已启用":"未启用")}（已选 {enabledItems} 项商品）\n点击切换下方配置列表");
        }
        ImGui.SetCursorScreenPos(rowStart);
        ImGui.Dummy(new Vector2(avail.X,walletH));

        ImGui.Spacing();

        // --- Row 3 + Row 4: Active Wallet Rule Toolbar + Full-Height Goods Table ---
        var wallet=(CurrencyWallet)Math.Clamp(currencyWalletIndex,0,CurrencyProfile.All.Length-1);
        var activeProfile=CurrencyProfile.Get(wallet);
        var rule=settings.For(wallet);

        var allWalletGoods=purchaseCatalog.Where(g=>g.Wallet==wallet).ToArray();
        var goods=allWalletGoods
            .Where(g=>currencyFilter.Length==0 || g.Name.Contains(currencyFilter,StringComparison.OrdinalIgnoreCase))
            .Where(g=>!currencyOnlySelected || (rule.Items.TryGetValue(g.Key,out var it) && it.Enabled))
            .OrderByDescending(g=>rule.Items.TryGetValue(g.Key,out var it) && it.Enabled)
            .ToArray();

        var bottomH=MathF.Max(220f,ImGui.GetContentRegionAvail().Y);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(12f,10f));
        if(ImGui.BeginChild("##CurMainCard",new Vector2(avail.X,bottomH),true,
            ImGuiWindowFlags.AlwaysUseWindowPadding|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse))
        {
            var innerW=ImGui.GetContentRegionAvail().X;

            // Card Header Line
            ImGui.TextUnformatted($"{activeProfile.Name}规则");
            ImGui.SameLine(0f,10f);
            ImGui.TextColored(ColTextMuted,$"共 {allWalletGoods.Length} 项 · 当前显示 {goods.Length} 项");
            var rightTag=engine.Active?"运行中已锁定":"已选商品置顶";
            var rtW=ImGui.CalcTextSize(rightTag).X;
            ImGui.SameLine(12f+innerW-rtW);
            ImGui.TextColored(engine.Active?ColAmber:ColTextMuted,rightTag);

            ImGui.Spacing();

            // Single-Row Rule Toolbar
            ImGui.BeginDisabled(engine.Active);
            var walletEnabled=rule.Enabled;
            if(CompactToggle("##CurWalletEn","启用本币",ref walletEnabled))
            {
                rule.Enabled=walletEnabled;
                changed=true;
            }
            ImGui.SameLine(0f,10f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ColTextMuted,"触发");
            ImGui.SameLine(0f,4f);
            var threshold=rule.Threshold;
            ImGui.SetNextItemWidth(62f);
            if(ImGui.InputInt("##CurThresh",ref threshold,0,0)){rule.Threshold=Math.Clamp(threshold,1,9999);changed=true;}

            ImGui.SameLine(0f,8f);
            ImGui.TextColored(ColTextMuted,"保留");
            ImGui.SameLine(0f,4f);
            var reserve=rule.Reserve;
            ImGui.SetNextItemWidth(54f);
            if(ImGui.InputInt("##CurReserve",ref reserve,0,0)){rule.Reserve=Math.Clamp(reserve,0,9999);changed=true;}
            ImGui.EndDisabled();

            // Search + Only-Selected Filter + Help (remain interactive even while running)
            ImGui.SameLine(0f,10f);
            var filterBtnW=MathF.Max(74f,ImGui.CalcTextSize("仅看已选").X+16f);
            var helpBtnW=MathF.Max(64f,ImGui.CalcTextSize("说明(?)").X+16f);
            var cardRightX=ImGui.GetWindowPos().X+ImGui.GetWindowSize().X-12f;
            var searchW=MathF.Max(80f,cardRightX-ImGui.GetCursorScreenPos().X-filterBtnW-helpBtnW-12f);
            ImGui.SetNextItemWidth(searchW);
            ImGui.InputTextWithHint("##CurSearch","搜索商品名称...",ref currencyFilter,100);

            ImGui.SameLine(0f,6f);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(6f,3f));
            ImGui.PushStyleColor(ImGuiCol.Button,currencyOnlySelected?ColAccentPill:ColFrameBg);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered,currencyOnlySelected?ColAccentPill:ColFrameHover);
            ImGui.PushStyleColor(ImGuiCol.Border,currencyOnlySelected?ColAccentBorder:ColBorder);
            ImGui.PushStyleColor(ImGuiCol.Text,currencyOnlySelected?ColText:ColTextSoft);
            if(ImGui.Button("仅看已选##CurOnlySel",new Vector2(filterBtnW,24f)))
                currencyOnlySelected=!currencyOnlySelected;
            ImGui.PopStyleColor(4);
            if(ImGui.IsItemHovered())ImGui.SetTooltip("仅筛选显示已勾选启用的商品（纯界面过滤，不影响已保存配置）");

            ImGui.SameLine(0f,6f);
            ImGui.PushStyleColor(ImGuiCol.Button,ColCardInner);
            ImGui.PushStyleColor(ImGuiCol.Text,ColTextMuted);
            ImGui.Button("说明(?)##CurHelpBtn",new Vector2(helpBtnW,24f));
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar();
            if(ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.PushTextWrapPos(380f);
                ImGui.TextUnformatted($"批量数量表示兑换次数，每次所得显示在商品行。\n补足数量表示目标持有量（含普通背包、身上装备与兵装库，不含雇员及鞍囊）。\n优先级越大越先购买，预算和背包空格在队列内共享。\n\n{purchaseCatalogDetail}");
                ImGui.PopTextWrapPos();
                ImGui.EndTooltip();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Full-Height Themed Goods Table
            var tableH=MathF.Max(140f,ImGui.GetContentRegionAvail().Y);
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg,new Vector4(0.157f,0.133f,0.200f,1f));
            ImGui.PushStyleColor(ImGuiCol.TableBorderStrong,ColBorder);
            ImGui.PushStyleColor(ImGuiCol.TableBorderLight,ColDivider);
            ImGui.PushStyleColor(ImGuiCol.TableRowBg,new Vector4(0.094f,0.082f,0.114f,1f));
            ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt,new Vector4(0.110f,0.094f,0.133f,1f));
            if(ImGui.BeginTable("currency-goods",7,
                ImGuiTableFlags.BordersInnerH|ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollY|ImGuiTableFlags.Resizable,
                new Vector2(-1,tableH)))
            {
                ImGui.TableSetupColumn("购买",ImGuiTableColumnFlags.WidthFixed,36);
                ImGui.TableSetupColumn("商品与兑换价格");
                ImGui.TableSetupColumn("持有",ImGuiTableColumnFlags.WidthFixed,44);
                ImGui.TableSetupColumn("模式",ImGuiTableColumnFlags.WidthFixed,112);
                ImGui.TableSetupColumn("数量",ImGuiTableColumnFlags.WidthFixed,64);
                ImGui.TableSetupColumn("优先级",ImGuiTableColumnFlags.WidthFixed,54);
                ImGui.TableSetupColumn("预计花费",ImGuiTableColumnFlags.WidthFixed,68);
                ImGui.TableSetupScrollFreeze(0,1);
                ImGui.TableHeadersRow();

                var plan=CurrencyPurchasePlan.Build(CurrencyProfile.Get(wallet).Island,settings,purchaseCatalog,purchaseDisplay);
                foreach(var good in goods)
                {
                    ImGui.PushID(good.Key);
                    if(!rule.Items.TryGetValue(good.Key,out var item))item=new();
                    ImGui.TableNextRow();
                    if(item.Enabled)
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1,ImGui.GetColorU32(new Vector4(0.196f,0.122f,0.165f,0.85f)));

                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(engine.Active);
                    var use=item.Enabled;
                    if(ImGui.Checkbox("##enabled",ref use)){item.Enabled=use;rule.Items[good.Key]=item;changed=true;}
                    ImGui.EndDisabled();

                    ImGui.TableNextColumn();
                    ImGui.TextColored(item.Enabled?ColText:ColTextSoft,$"{good.Name}{(good.HighQuality?" HQ":"")}");
                    ImGui.TextColored(ColTextMuted,$"{good.Cost:N0} 币 → {good.ReceiveCount} 个{(good.Unique?" · 唯一":"")}");
                    if(ImGui.IsItemHovered())ImGui.SetTooltip($"商店 {good.ShopId} / 条目 {good.RowIndex} / 物品 {good.ItemId}\n堆叠上限 {good.StackSize}");

                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(purchaseDisplay.Available?purchaseDisplay.Owned(good).ToString():"—");

                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(engine.Active);
                    var mode=(int)item.Mode;ImGui.SetNextItemWidth(-1);
                    if(ImGui.Combo("##mode",ref mode,"每批次数\0补足持有量\0")){item.Mode=(CurrencyQuantityMode)mode;rule.Items[good.Key]=item;changed=true;}

                    ImGui.TableNextColumn();
                    var quantity=item.Quantity;ImGui.SetNextItemWidth(-1);
                    if(ImGui.InputInt("##quantity",ref quantity,0,0)){item.Quantity=Math.Clamp(quantity,0,9999);rule.Items[good.Key]=item;changed=true;}

                    ImGui.TableNextColumn();
                    var priority=item.Priority;ImGui.SetNextItemWidth(-1);
                    if(ImGui.InputInt("##priority",ref priority,0,0)){item.Priority=Math.Clamp(priority,0,999);rule.Items[good.Key]=item;changed=true;}
                    ImGui.EndDisabled();

                    ImGui.TableNextColumn();
                    var planned=plan.FirstOrDefault(p=>p.Good.Key==good.Key);
                    if(planned==null)ImGui.TextColored(ColTextMuted,"—");
                    else ImGui.TextColored(ColAmber,((long)planned.Trades*good.Cost).ToString("N0"));

                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleColor(5);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();

        return changed;
    }

    private static bool CompactToggle(string id,string label,ref bool value)
    {
        const float toggleW=34f;
        const float toggleH=18f;
        const float rowH=24f;
        var textSize=ImGui.CalcTextSize(label);
        var totalW=toggleW+7f+textSize.X;
        var start=ImGui.GetCursorScreenPos();

        var changed=false;
        if(ImGui.InvisibleButton(id,new Vector2(totalW,rowH)))
        {
            value=!value;
            changed=true;
        }
        var hovered=ImGui.IsItemHovered();
        var dl=ImGui.GetWindowDrawList();
        var alpha=ImGui.GetStyle().Alpha;

        var tPos=new Vector2(start.X,start.Y+(rowH-toggleH)*0.5f);
        var trackCol=value
            ?(hovered?ColAccentHover:ColAccent)
            :(hovered?new Vector4(0.29f,0.25f,0.36f,1f):new Vector4(0.23f,0.20f,0.29f,1f));
        trackCol.W*=alpha;
        dl.AddRectFilled(tPos,tPos+new Vector2(toggleW,toggleH),ImGui.GetColorU32(trackCol),toggleH*0.5f);

        var knobX=value?tPos.X+toggleW-toggleH*0.5f:tPos.X+toggleH*0.5f;
        var knobCol=(value?Vector4.One:ColTextSoft) with {W=alpha};
        dl.AddCircleFilled(new Vector2(knobX,tPos.Y+toggleH*0.5f),6.5f,ImGui.GetColorU32(knobCol));

        var labelCol=ColText with {W=ColText.W*alpha};
        dl.AddText(new Vector2(start.X+toggleW+7f,start.Y+(rowH-textSize.Y)*0.5f),ImGui.GetColorU32(labelCol),label);
        return changed;
    }

    private static string FitTextToWidth(string text,float maxWidth)
    {
        if(string.IsNullOrEmpty(text) || maxWidth<=12f)return "";
        if(ImGui.CalcTextSize(text).X<=maxWidth)return text;
        var len=text.Length;
        while(len>1 && ImGui.CalcTextSize(text[..len]+"…").X>maxWidth)len--;
        return text[..len]+"…";
    }
}
