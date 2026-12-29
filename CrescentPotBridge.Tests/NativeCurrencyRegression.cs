using CrescentPotBridge.Core;

static class NativeCurrencyRegression
{
    public static void Run(Action<string,Action> test,Action<bool,string> check,Func<Rig> shopping)
    {
        CurrencyGood Good(CurrencyWallet wallet=CurrencyWallet.NorthSilver,bool hq=false,int receive=1)=>
            new(wallet,CurrencyProfile.Get(wallet).Shops[0],14,51978,"商品",100,receive,99,hq,false);
        (NativeCurrencyShop,FakeNativeCurrencyApi) Open(CurrencyGood? good=null)
        {
            var r=new FakeNativeCurrencyApi();var s=new NativeCurrencyShop(r);var g=good??Good();
            r.State=r.State with {Territory=CurrencyProfile.Get(g.Wallet).Territory};
            check(s.Begin(g,0,out _),"begin failed");s.Tick(.1);return(s,r);
        }
        void Pump(NativeCurrencyShop s,double start=1,int count=60)
        {for(var i=0;i<count;i++)s.Tick(start+i*.2);}
        test("native filtered list identifies actual item despite visible-row count mismatch",()=>
        {
            var g=Good();check(NativeCurrencyMatcher.Find(g,[3,g.ItemId,4],[0,1,2,3,4,5],out _)==1,"old count equality condition retained");
        });
        test("native reordered runtime index is independent of original sheet row",()=>
        {
            var g=Good();check(NativeCurrencyMatcher.Find(g,[g.ItemId,3,4],[7,8,9],out _)==0,"used original row as runtime index");
        });
        test("native HQ matching does not conflate NQ merchandise",()=>
        {
            var g=Good(hq:true);check(NativeCurrencyMatcher.Find(g,[g.ItemId,g.ItemId+1_000_000],null,out _)==1,"HQ conflated");
        });
        test("native duplicate runtime items require reliable row mapping",()=>
        {
            var g=Good();check(NativeCurrencyMatcher.Find(g,[g.ItemId,g.ItemId],null,out _)<0,"ambiguous item guessed");
            check(NativeCurrencyMatcher.Find(g,[g.ItemId,g.ItemId],[2,14],out _)==1,"valid disambiguation ignored");
        });
        test("native unique visible item from a sheet with alternate prices needs target row",()=>
        {
            var g=Good();check(NativeCurrencyMatcher.Find(g,[g.ItemId],[5],out _,true)<0,"bought alternate-price row");
            check(NativeCurrencyMatcher.Find(g,[g.ItemId],[14],out _,true)==0,"exact target row refused");
        });
        test("native same item is routed by the four wallet-specific event IDs",()=>
        {
            foreach(var wallet in Enum.GetValues<CurrencyWallet>())
            {
                var g=Good(wallet);var (s,r)=Open(g);check(s.Observe(g).Ready,"not ready");
                check(s.Submit(g,2,out _) && r.StartEvents.Single()==g.ShopId && r.Buys.Single()==(1,2),"wrong shop/item routing");
                s.Close();Pump(s);check(!s.Busy && r.CompleteEvents.Single()==g.ShopId,"wrong event completed");
            }
        });
        test("native multiple-reward count is retained and not blocked by generic IPC limits",()=>
        {
            var g=Good(receive:3);var (s,r)=Open(g);check(s.Observe(g).Ready && s.Submit(g,2,out _) && r.Buys.Single().Trades==2,"multi-reward entry disabled");
        });
        test("native item-identification failure still owns and closes its shop",()=>
        {
            var g=Good();var (s,r)=Open(g);r.State=r.State with {Items=[1,2,3]};
            check(!s.Observe(g).Ready,"missing item falsely ready");s.Close();Pump(s);
            check(!s.Busy && r.Buys.Count==0 && r.Closes.Any(c=>c.Agent && c.Window) && r.CompleteEvents.Single()==g.ShopId,"failed recognition leaked shop");
        });
        test("native close captures event window even with unavailable AgentShop",()=>
        {
            var g=Good();var r=new FakeNativeCurrencyApi{AgentAvailable=false};var s=new NativeCurrencyShop(r);
            s.Begin(g,0,out _);s.Tick(.1);s.Close();Pump(s);
            check(!s.Busy && r.Closes.Any(c=>c.Window && c.Event && !c.Agent),"window cleanup depended on agent or item match");
        });
        test("native event-open timeout with no window still completes own event",()=>
        {
            var g=Good();var r=new FakeNativeCurrencyApi{AutoOpen=false};var s=new NativeCurrencyShop(r);s.Begin(g,0,out _);
            s.Close();Pump(s);check(!s.Busy && r.CompleteEvents.Single()==g.ShopId && r.Buys.Count==0,"unopened event never completed");
        });
        test("native Start exception retains cleanup ownership until verified clear",()=>
        {
            var g=Good();var r=new FakeNativeCurrencyApi{StartThrows=true};var s=new NativeCurrencyShop(r);
            check(s.Begin(g,0,out _) && s.Failed && s.Busy,"partially sent event discarded");Pump(s);
            check(!s.Busy && r.CompleteEvents.Single()==g.ShopId,"partially sent event not cleaned");
        });
        test("native quantity and purchase confirmation are sent only once per transaction",()=>
        {
            var g=Good();var (s,r)=Open(g);s.Submit(g,2,out _);
            r.State=r.State with {QuantityDialog=true};for(var i=0;i<4;i++)s.Confirm(g,2);
            check(r.Quantities.SequenceEqual(new[]{2}),"quantity repeated");
            r.State=r.State with {QuantityDialog=false,Confirmation=true,ConfirmationMatches=true};for(var i=0;i<4;i++)s.Confirm(g,2);
            check(r.Confirmations==1,"confirmation repeated");
        });
        test("native mismatching selected index or prompt never receives confirmation",()=>
        {
            var g=Good();var (s,r)=Open(g);s.Submit(g,2,out _);
            r.State=r.State with {QuantityDialog=true,SelectedIndex=9};s.Confirm(g,2);
            r.State=r.State with {QuantityDialog=false,SelectedIndex=1,Confirmation=true,ConfirmationMatches=false,ForeignDialog=true};s.Confirm(g,2);
            check(r.Quantities.Count==0 && r.Confirmations==0,"confirmed unrelated transaction");
        });
        test("native visible but unready quantity and confirmation windows are awaited",()=>
        {
            var g=Good();var (s,r)=Open(g);s.Submit(g,2,out _);
            r.State=r.State with {QuantityDialog=true,QuantityReady=false};s.Confirm(g,2);
            check(r.Quantities.Count==0 && !s.Failed,"early quantity callback aborted valid transaction");
            r.State=r.State with {QuantityReady=true};s.Confirm(g,2);
            r.State=r.State with {QuantityDialog=false,Confirmation=true,ConfirmationMatches=true,ConfirmationReady=false};s.Confirm(g,2);
            check(r.Confirmations==0 && !s.Failed,"early YesNo callback aborted valid transaction");
            r.State=r.State with {ConfirmationReady=true};s.Confirm(g,2);
            check(r.Quantities.Count==1 && r.Confirmations==1,"ready callback not performed");
        });
        test("native unverified or failed submission is never repeated",()=>
        {
            var g=Good();var (s,r)=Open(g);r.BuyThrows=true;
            check(!s.Submit(g,1,out _) && !s.Submit(g,1,out _) && r.Buys.Count==1 && s.Failed,"ambiguous buy repeated");
        });
        test("native verified receipt permits next batch but unverified receipt does not",()=>
        {
            var g=Good();var (s,r)=Open(g);check(s.Submit(g,1,out _) && !s.Submit(g,1,out _),"duplicate before receipt");
            s.ReceiptVerified();check(s.Submit(g,2,out _) && r.Buys.Count==2,"next verified batch blocked");
        });
        test("native changed catalog blocks purchasing even when item ID matches",()=>
        {
            var g=Good();var (s,r)=Open(g);r.State=r.State with {CatalogMatches=false};
            check(s.Observe(g).Failed && !s.Submit(g,1,out _) && r.Buys.Count==0,"changed price/currency ignored");
            s.Close();Pump(s);check(!s.Busy,"catalog mismatch prevented cleanup");
        });
        test("native external shop event receiver or window is never closed as owned",()=>
        {
            foreach(var kind in new[]{"event","receiver","window","dialog"})
            {
                var (s,r)=Open();r.State=kind switch
                {
                    "event"=>r.State with {ActiveEvent=1771029},"receiver"=>r.State with {Receiver=9999},
                    "window"=>r.State with {WindowAddress=9999},_=>r.State with {ForeignDialog=true}
                };
                s.Close();Pump(s);check(!s.Busy && s.Failed && r.Closes.Count==0 && r.CompleteEvents.Count==0,"closed foreign "+kind);
            }
        });
        test("native character or area change never sends old end-event into new context",()=>
        {
            foreach(var character in new[]{false,true})
            {
                var (s,r)=Open();r.State=character?r.State with {Character=99}:r.State with {Territory=1278};s.Close();Pump(s);
                check(!s.Busy && r.Closes.Count==0,"old close sent under new context");
            }
        });
        test("native zoning suspends closes until actual loaded context is known",()=>
        {
            var (s,r)=Open();r.State=r.State with {Available=false};s.Close();Pump(s);
            check(s.Busy && r.Closes.Count==0,"closed while zoning/unloaded");
            r.State=r.State with {Available=true};Pump(s,20);check(!s.Busy && r.Closes.Count>0,"did not resume verified cleanup");
        });
        test("native cleanup never treats fixed delay or close dispatch as actual completion",()=>
        {
            var (s,r)=Open();r.CloseClears=false;s.Close();Pump(s,1,200);
            check(s.Busy && r.Closes.Count==3 && r.CompleteEvents.Count==1,"UI was presumed closed or close spammed");
            r.Clear();Pump(s,50);check(!s.Busy,"actual late closure did not release cleanup");
        });
        test("native cleanup read exception does not discard ownership",()=>
        {
            var (s,r)=Open();r.ReadThrows=true;s.Close();Pump(s);
            check(s.Busy && r.Closes.Count==0,"exception silently cleared ownership");
            r.ReadThrows=false;Pump(s,20);check(!s.Busy,"read recovery failed");
        });
        test("native death or treasure preemption cancels shopping without buying again",()=>
        {
            var (s,r)=Open();r.State=r.State with {CanBuy=false};Pump(s);
            check(!s.Busy && r.Buys.Count==0 && r.CompleteEvents.Count==1,"preemption did not close own shop");
        });
        test("native stale transaction dialog prevents next submit until settled",()=>
        {
            var g=Good();var (s,r)=Open(g);r.State=r.State with {TransactionPending=true};
            check(!s.Observe(g).Ready && !s.Submit(g,2,out _),"pending server transaction ignored");
        });
        test("native Begin refuses existing UI without claiming or closing it",()=>
        {
            var g=Good();var r=new FakeNativeCurrencyApi();r.State=r.State with {WindowsClear=false,AgentActive=true};
            var s=new NativeCurrencyShop(r);check(!s.Begin(g,0,out _) && !s.Busy,"existing UI claimed");s.Close();Pump(s);
            check(r.StartEvents.Count==0 && r.Closes.Count==0,"existing UI modified");
        });
        test("currency engine waits for verified shop closure before resuming FATE work",()=>
        {
            var r=shopping();while(r.Host.ShopBegins==0)r.Step();r.Host.ShopCleanupReady=false;r.Host.Game=r.Host.Game with {ActiveFates=[1977]};
            for(var i=0;i<45;i++)r.Step();check(r.Engine.State==Phase.CurrencyPurchase && r.Host.ShopSubmits==0 && r.Host.ShopEnds==1,"resumed while shop remained active");
            r.Host.ShopCleanupReady=true;r.Until(Phase.EvaluatingWait);check(r.Engine.Active,"main loop did not resume");
        });
        test("currency window lease does not confuse replaced window or changed character",()=>
        {
            var lease=new CurrencyWindowLease(42,1252,new HashSet<uint>{1770927});
            check(lease.Capture(42,1252,true,1770927,12,1234) && lease.Owns(42,1252,1770927,12,1234),"exact window not captured");
            check(!lease.Owns(99,1252,1770927,12,1234) && !lease.Owns(42,1252,1770927,12,9999),"foreign window owned");
            check(lease.CaptureConfirmation(42,1252,1770927,77) && lease.OwnsConfirmation(42,1252,1770927,77),"confirm lease not captured");
            check(!lease.OwnsConfirmation(42,1252,1770927,88) && !lease.OwnsConfirmation(99,1252,1770927,77),"foreign confirm owned");
        });

        // --- 2026-12-23 Screenshot & Realistic Confirmation Dialog Regression Tests ---
        CurrencyGood Fixative()=>new(CurrencyWallet.NorthSilver,1771028,14,51978,"终极固定剂",1200,1,999,false,false);
        CurrencyConfirmationSnapshot ScreenshotDialog(
            bool visible=true,bool ready=true,bool yesEnabled=true,bool nodesLoaded=true,bool linked=true,
            string prompt="确定要用十二城邦白银币×1,200，\n换取以下道具吗？",
            string[]? itemTexts=null,string[]? qtyTexts=null,uint cid=0,string cname="",string[]? atkStrings=null)=>new()
        {
            Visible=visible,Ready=ready,YesEnabled=yesEnabled,NodesLoaded=nodesLoaded,
            WindowId=77,ParentId=linked?(ushort)12:(ushort)0,HostId=0,LinkedToShop=linked,
            PromptText=prompt,
            ItemTexts=itemTexts??["终极固定剂"],
            QuantityTexts=qtyTexts??["1"],
            CollectibleItemId=cid,CollectibleItemName=cname,AtkStrings=atkStrings??[]
        };

        test("native screenshot confirmation without item name in PromptText matches via separate item box",()=>
        {
            var g=Fixative();var (s,r)=Open(g);
            check(s.Submit(g,1,out _),"submit fixative failed");
            // Reproduce real screenshot: PromptText omits item name; item box displays 终极固定剂 & icon qty 1.
            // Also verify SendEvent leaving SelectedIndex=-1 does not silently block a fully verified dialog.
            r.State=r.State with {SelectedIndex=-1,Confirmation=true,ConfirmationReady=true,ConfirmationMatches=false,ConfirmationDialog=ScreenshotDialog(linked:false)};
            s.Tick(1.0);
            check(!s.Failed && s.Busy,"screenshot dialog falsely treated as foreign takeover");
            for(var i=0;i<3;i++)s.Confirm(g,1);
            check(r.Confirmations==1 && s.DiagnosticBranch=="匹配","screenshot dialog did not confirm exactly once");
        });
        test("native confirmation visible with unready or loading nodes waits then confirms once",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            // Frame 1: addon not ready
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(ready:false,yesEnabled:false,nodesLoaded:false,prompt:"",itemTexts:[],qtyTexts:[])};
            s.Tick(1.0);s.Confirm(g,1);
            check(!s.Failed && s.Busy && r.Confirmations==0 && s.DiagnosticBranch=="节点未就绪","unready frame aborted session");
            // Frame 2: prompt loaded ("换取以下道具吗？") but separate item box nodes not populated yet
            r.State=r.State with {ConfirmationDialog=ScreenshotDialog(itemTexts:[],qtyTexts:[])};
            s.Tick(1.2);s.Confirm(g,1);
            check(!s.Failed && s.Busy && r.Confirmations==0 && !s.Observe(g).ForeignDialog && s.DiagnosticBranch=="节点未就绪","empty item box falsely marked foreign");
            // Frame 3: item text populated, stackable quantity badge still loading
            r.State=r.State with {ConfirmationDialog=ScreenshotDialog(qtyTexts:[])};
            s.Tick(1.4);s.Confirm(g,1);
            check(!s.Failed && s.Busy && r.Confirmations==0 && s.DiagnosticBranch=="节点未就绪","unready qty badge aborted or confirmed early");
            // Frame 4: all nodes loaded -> confirm exactly once
            r.State=r.State with {ConfirmationDialog=ScreenshotDialog()};
            s.Tick(1.6);s.Confirm(g,1);s.Confirm(g,1);
            check(!s.Failed && r.Confirmations==1,"ready confirmation did not fire once");
        });
        test("native confirmation node-not-ready timeout retains ownership and closes cleanly without confirming",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(itemTexts:[],qtyTexts:[])};
            s.Tick(1.0);check(!s.Failed,"failed too early");
            s.Tick(6.5);
            check(s.Failed && s.DiagnosticBranch=="节点未就绪" && r.Confirmations==0,"not-ready timeout did not fail safely");
            Pump(s,7.0);
            check(!s.Busy && r.Closes.Any(c=>c.Confirmation && c.Window && c.Agent) && r.CompleteEvents.Single()==g.ShopId,"not-ready timeout dropped ownership");
        });
        test("native confirmation rejects mismatched item, quantity, currency, or cost and cleans up owned shop",()=>
        {
            (string Branch,CurrencyConfirmationSnapshot Dialog)[] cases=[
                ("商品不符",ScreenshotDialog(itemTexts:["图尔束腰衣"])),
                ("商品不符",ScreenshotDialog(cid:99999)),
                ("商品不符",ScreenshotDialog(cid:51978,cname:"图尔束腰衣")),
                ("数量不符",ScreenshotDialog(qtyTexts:["2"])),
                ("币种不符",ScreenshotDialog(prompt:"确定要用十二城邦白金币×1,200，\n换取以下道具吗？")),
                ("费用不符",ScreenshotDialog(prompt:"确定要用十二城邦白银币×2,400，\n换取以下道具吗？")),
                ("费用不符",ScreenshotDialog(prompt:"确定要用十二城邦白银币，换取以下道具吗？"))
            ];
            foreach(var (expectedBranch,dialog) in cases)
            {
                var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
                r.State=r.State with {Confirmation=true,ConfirmationDialog=dialog};
                s.Tick(1.0);s.Confirm(g,1);
                check(r.Confirmations==0 && s.Failed && s.DiagnosticBranch==expectedBranch,$"mismatch {expectedBranch} got {s.DiagnosticBranch} confirmations={r.Confirmations}");
                // Ownership must be retained so owned confirmation ("否") and shop are closed cleanly.
                check(s.Busy,"mismatch prematurely dropped ownership via Reset");
                Pump(s,1.5);
                check(!s.Busy && r.Closes.Any(c=>c.Confirmation && c.Window && c.Agent) && r.CompleteEvents.Single()==g.ShopId,$"mismatch {expectedBranch} did not cleanly close owned shop");
            }
        });
        test("native multi-trade and CollectibleTypedAtkValues confirmation verifies total cost and receive count",()=>
        {
            var g=new CurrencyGood(CurrencyWallet.NorthSilver,1771028,14,51978,"终极固定剂",1200,3,999,false,false);
            var (s,r)=Open(g);check(s.Submit(g,2,out _),"submit failed");
            // 2 trades * 1200 = 2,400 cost; 2 trades * 3 receive = 6 items
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(
                prompt:"确定要用十二城邦白银币×2,400，\n换取以下道具吗？",itemTexts:[],qtyTexts:["6"],cid:51978,cname:"终极固定剂")};
            s.Tick(1.0);s.Confirm(g,2);
            check(!s.Failed && r.Confirmations==1,"CollectibleTypedAtkValues multi-reward trade not confirmed");
        });
        test("native unstackable single item without quantity badge verifies via unit cost",()=>
        {
            var gear=new CurrencyGood(CurrencyWallet.NorthSilver,1771028,2,51990,"图尔束腰衣",1000,1,1,false,true);
            var (s,r)=Open(gear);check(s.Submit(gear,1,out _),"submit gear failed");
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(
                prompt:"确定要用十二城邦白银币×1,000，\n换取以下道具吗？",itemTexts:["图尔束腰衣"],qtyTexts:[])};
            s.Tick(1.0);s.Confirm(gear,1);
            check(!s.Failed && r.Confirmations==1,"unstackable single item rejected without qty badge");
        });
        test("native unrelated YesNo dialog is classified as foreign and never confirmed or closed",()=>
        {
            string[] foreignPrompts=[
                "确定要返回返回点吗？",
                "确定要接受复活吗？",
                "确定要丢弃「终极固定剂」吗？",
                "确定要离开当前副本吗？"
            ];
            foreach(var prompt in foreignPrompts)
            {
                var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
                r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(linked:false,prompt:prompt,itemTexts:[],qtyTexts:[])};
                s.Tick(1.0);s.Confirm(g,1);
                check(s.Failed && !s.Busy && s.DiagnosticBranch=="无关YesNo窗口" && r.Confirmations==0 && r.Closes.Count==0 && r.CompleteEvents.Count==0,
                    $"foreign YesNo '{prompt}' mishandled: branch={s.DiagnosticBranch} closes={r.Closes.Count}");
            }
        });
        test("native distinguishes normal transaction phases from real external takeover branches",()=>
        {
            // Normal full transaction phase progression: open -> submit -> unready dialog -> ready confirm -> pending -> receipt -> next submit
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit 1 failed");
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(ready:false)};
            s.Tick(1.0);s.Confirm(g,1);
            r.State=r.State with {ConfirmationDialog=ScreenshotDialog()};
            s.Tick(1.2);s.Confirm(g,1);
            r.State=r.State with {Confirmation=false,ConfirmationDialog=new(){Visible=false},TransactionPending=true};
            s.Tick(1.4);check(!s.Failed && !s.Observe(g).Ready && s.Observe(g).Pending,"pending transaction falsely failed");
            s.ReceiptVerified();
            r.State=r.State with {TransactionPending=false};
            check(s.Observe(g).Ready && s.Submit(g,1,out _) && r.Buys.Count==2,"verified receipt did not allow next normal batch");

            // Real external takeover branches each report specific diagnostic branch and never close foreign UI
            (string ExpectedBranch,Func<NativeShopSnapshot,NativeShopSnapshot> Mutate)[] takeovers=[
                ("事件变化",st=>st with {ActiveEvent=1771029}),
                ("接收者变化",st=>st with {Receiver=9999}),
                ("窗口变化",st=>st with {WindowAddress=9999,WindowId=99}),
                ("外部对话窗口",st=>st with {ExternalNonShopDialog=true})
            ];
            foreach(var (branch,mutate) in takeovers)
            {
                var (s2,r2)=Open(g);r2.State=mutate(r2.State);
                s2.Tick(1.0);
                check(s2.Failed && !s2.Busy && s2.DiagnosticBranch==branch && r2.Closes.Count==0 && r2.CompleteEvents.Count==0,
                    $"takeover {branch} got branch={s2.DiagnosticBranch} closes={r2.Closes.Count}");
            }
            // Active selected index change during confirmation refuses confirm, records branch, retains ownership & closes cleanly
            var (s3,r3)=Open(g);check(s3.Submit(g,1,out _),"submit 3 failed");
            r3.State=r3.State with {SelectedIndex=9,Confirmation=true,ConfirmationDialog=ScreenshotDialog()};
            s3.Confirm(g,1);
            check(r3.Confirmations==0 && s3.Failed && s3.DiagnosticBranch=="选中索引变化" && s3.Busy,"changed selected index did not fail with ownership");
            Pump(s3,1.5);check(!s3.Busy && r3.Closes.Any(c=>c.Confirmation && c.Window),"changed selected index did not clean up");
        });
        test("native user stop while awaiting confirmation never confirms and closes owned dialog",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(ready:false)};
            s.Tick(1.0);
            // User clicks stop -> Close()
            s.Close();
            // Even when confirmation becomes ready & fully matched after stop, Confirm must NEVER click Yes.
            r.State=r.State with {ConfirmationDialog=ScreenshotDialog(ready:true,yesEnabled:true)};
            s.Confirm(g,1);
            check(r.Confirmations==0,"confirmed purchase after user stop");
            Pump(s,1.5);
            check(!s.Busy && r.Confirmations==0 && r.Closes.Any(c=>c.Confirmation && c.Window && c.Agent) && r.CompleteEvents.Single()==g.ShopId,
                "user stop did not cleanly cancel and close owned shop");
        });
        test("native unverified confirmation ownership during close stays protected without touching dialog",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            // Blank unlinked confirmation dialog: ownership cannot be confirmed, so closing must NOT click or send EventComplete.
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(linked:false,ready:true,prompt:"",itemTexts:[],qtyTexts:[])};
            s.Close();
            Pump(s,1.0,40);
            check(s.Busy && r.Closes.Count==0 && r.CompleteEvents.Count==0 && s.DiagnosticBranch=="未确认确认框归属",
                $"unowned confirmation mishandled: busy={s.Busy} closes={r.Closes.Count} branch={s.DiagnosticBranch}");
            // Once the unverified dialog is dismissed externally, our own shop still closes cleanly.
            r.State=r.State with {Confirmation=false,ConfirmationDialog=new(){Visible=false}};
            Pump(s,12.0,40);
            check(!s.Busy && r.Closes.Any(c=>c.Window && c.Agent && !c.Confirmation) && r.CompleteEvents.Single()==g.ShopId,
                "owned shop failed to close after unverified dialog cleared");
        });
        test("currency engine stop during confirmation wait never confirms and incomplete cleanup blocks new buy or teleport",()=>
        {
            var r=shopping();
            r.Host.ShopAutoReceipt=false;
            while(r.Host.ShopSubmits==0)r.Step();
            // Engine is now in Receipt waiting for confirmation
            r.Host.ShopCleanupReady=false;
            r.Engine.Stop(r.Time);
            var confirmsAtStop=r.Host.ShopConfirms;
            for(var i=0;i<15;i++)r.Step();
            check(r.Host.ShopConfirms==confirmsAtStop && r.Host.ShopEnds>=1 && r.Engine.State==Phase.Idle,"engine confirmed after stop");

            // Incomplete cleanup after failed confirmation blocks new purchase and island teleport even when a pot FATE spawns
            var r2=shopping();
            r2.Host.ShopAutoReceipt=false;
            while(r2.Host.ShopSubmits==0)r2.Step();
            r2.Host.ShopForeignDialog=true;
            r2.Host.ShopCleanupReady=false;
            r2.Host.Game=r2.Host.Game with {ActiveFates=[1977]};
            var submitsBefore=r2.Host.ShopSubmits;
            var teleportsBefore=r2.Host.Commands.Count(c=>c.StartsWith("/pdr ptp"))+r2.Host.IslandCrystalCalls;
            for(var i=0;i<40;i++)r2.Step();
            check(r2.Engine.State==Phase.CurrencyPurchase && r2.Host.ShopSubmits==submitsBefore &&
                r2.Host.Commands.Count(c=>c.StartsWith("/pdr ptp"))+r2.Host.IslandCrystalCalls==teleportsBefore,
                "incomplete cleanup allowed duplicate submit or island teleport");
            r2.Host.ShopForeignDialog=false;
            r2.Host.ShopCleanupReady=true;
            r2.Until(Phase.EvaluatingWait);
            check(r2.Engine.Active && r2.Host.ShopSubmits==submitsBefore,"did not resume cleanly without re-submitting ambiguous trade");
        });

        // --- 2026-12-23 Review Follow-up Regression Tests (Empty Prompt, Prefix & Conflict Guards) ---
        test("native empty prompt with loaded item and quantity waits with ownership then confirms once",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            // Exact review repro: Visible=Ready=YesEnabled=NodesLoaded=true, LinkedToShop=false, PromptText="", ItemTexts=["终极固定剂"], QuantityTexts=["1"]
            var partial=ScreenshotDialog(linked:false,prompt:"",itemTexts:["终极固定剂"],qtyTexts:["1"]);
            var eval=CurrencyConfirmationEvaluator.Evaluate(g,1,partial);
            check(eval.Verdict==ConfirmationVerdict.NotReady && eval.Branch=="节点未就绪",$"empty prompt misclassified as {eval.Verdict}/{eval.Branch}");
            r.State=r.State with {SelectedIndex=-1,Confirmation=true,ConfirmationDialog=partial};
            s.Tick(1.0);s.Confirm(g,1);
            check(s.Busy && !s.Failed && s.DiagnosticBranch=="节点未就绪" && r.Confirmations==0 && r.Closes.Count==0,
                $"empty prompt dropped ownership or confirmed early: busy={s.Busy} failed={s.Failed} branch={s.DiagnosticBranch}");
            // Prompt finishes loading on a later tick -> confirm exactly once
            r.State=r.State with {ConfirmationDialog=ScreenshotDialog(linked:false)};
            s.Tick(1.5);s.Confirm(g,1);s.Confirm(g,1);
            check(!s.Failed && r.Confirmations==1 && s.DiagnosticBranch=="匹配","late-loaded prompt did not confirm exactly once");
        });
        test("native persistent empty prompt times out finitely and closes owned confirmation cleanly",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            var partial=ScreenshotDialog(linked:false,prompt:"",itemTexts:["终极固定剂"],qtyTexts:["1"]);
            r.State=r.State with {SelectedIndex=-1,Confirmation=true,ConfirmationDialog=partial};
            s.Tick(1.0);check(s.Busy && !s.Failed,"timed out too early");
            s.Tick(6.5);
            check(s.Failed && s.Busy && s.DiagnosticBranch=="节点未就绪" && r.Confirmations==0,"empty prompt timeout did not retain ownership");
            Pump(s,7.0);
            check(!s.Busy && r.Confirmations==0 && r.Closes.Any(c=>c.Confirmation && c.Window && c.Agent) && r.CompleteEvents.Single()==g.ShopId,
                "empty prompt timeout with owned item evidence did not cleanly cancel and close");
        });
        test("native user stop during empty prompt wait never confirms even after prompt arrives",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            r.State=r.State with {SelectedIndex=-1,Confirmation=true,ConfirmationDialog=ScreenshotDialog(linked:false,prompt:"",itemTexts:["终极固定剂"],qtyTexts:["1"])};
            s.Tick(1.0);
            s.Close();
            r.State=r.State with {ConfirmationDialog=ScreenshotDialog(linked:false)};
            s.Confirm(g,1);
            check(r.Confirmations==0,"confirmed after user stop during empty prompt wait");
            Pump(s,1.5);
            check(!s.Busy && r.Confirmations==0 && r.Closes.Any(c=>c.Confirmation && c.Window && c.Agent) && r.CompleteEvents.Single()==g.ShopId,
                "stop during empty prompt wait did not clean up owned dialog");
        });
        test("native inline item name rejects longer prefix variants and multi-item prompt clauses",()=>
        {
            string[] badPrompts=[
                "确定要用十二城邦白银币×1,200，购买「终极固定剂·改」吗？",
                "确定要用十二城邦白银币×1,200，换取终极固定剂·改×1吗？",
                "确定要用十二城邦白银币×1,200，换取终极固定剂+1×1吗？",
                "确定要用十二城邦白银币×1,200，换取终极固定剂（强效）×1吗？",
                "确定要用十二城邦白银币×1,200，换取「终极固定剂」与「图尔束腰衣」吗？"
            ];
            foreach(var prompt in badPrompts)
            {
                var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
                var dlg=ScreenshotDialog(prompt:prompt,itemTexts:[],qtyTexts:["1"]);
                var eval=CurrencyConfirmationEvaluator.Evaluate(g,1,dlg);
                check(eval.Verdict==ConfirmationVerdict.Mismatch && eval.Branch=="商品不符",
                    $"prefix/compound prompt falsely accepted: '{prompt}' -> {eval.Verdict}/{eval.Branch}");
                r.State=r.State with {Confirmation=true,ConfirmationDialog=dlg};
                s.Tick(1.0);s.Confirm(g,1);
                check(r.Confirmations==0 && s.Failed && s.Busy && s.DiagnosticBranch=="商品不符","prefix mismatch confirmed or lost ownership");
                Pump(s,1.5);check(!s.Busy && r.Closes.Any(c=>c.Confirmation && c.Window),"prefix mismatch did not close owned shop");
            }
        });
        test("native inline item name with legal quotes newlines and quantity suffix still matches",()=>
        {
            (CurrencyGood Good,int Trades,string Prompt,string[] Qty)[] validCases=[
                (Fixative(),1,"确定要用十二城邦白银币×1,200，\n购买「终极固定剂」×1吗？",[]),
                (Fixative(),1,"确定要用十二城邦白银币×1,200，\n换取『终极固定剂』\n×1吗？",[]),
                (Fixative(),2,"确定要用十二城邦白银币×2,400，换取终极固定剂×2吗？",[]),
                (Fixative(),1,"确定要用十二城邦白银币×1,200，购买「终极固定剂」吗？",["1"]),
                (new CurrencyGood(CurrencyWallet.NorthSilver,1771028,14,51979,"新月兑换券",1200,1,999,false,false),1,
                    "确定要用十二城邦白银币×1,200，换取「新月兑换券」×1吗？",[])
            ];
            foreach(var (g,trades,prompt,qty) in validCases)
            {
                var dlg=ScreenshotDialog(prompt:prompt,itemTexts:[],qtyTexts:qty);
                var eval=CurrencyConfirmationEvaluator.Evaluate(g,trades,dlg);
                check(eval.Verdict==ConfirmationVerdict.Matched,$"valid inline prompt rejected: '{prompt}' -> {eval.Verdict}/{eval.Branch}: {eval.Detail}");
            }
        });
        test("native conflicting item candidates in ItemTexts are rejected with owned cleanup",()=>
        {
            var g=Fixative();var (s,r)=Open(g);check(s.Submit(g,1,out _),"submit failed");
            var conflict=ScreenshotDialog(itemTexts:["终极固定剂","图尔束腰衣"]);
            var eval=CurrencyConfirmationEvaluator.Evaluate(g,1,conflict);
            check(eval.Verdict==ConfirmationVerdict.Mismatch && eval.Branch=="商品不符",$"conflicting items got {eval.Verdict}/{eval.Branch}");
            r.State=r.State with {Confirmation=true,ConfirmationDialog=conflict};
            s.Tick(1.0);s.Confirm(g,1);
            check(r.Confirmations==0 && s.Failed && s.Busy && s.DiagnosticBranch=="商品不符","conflicting items confirmed or dropped ownership");
            Pump(s,1.5);
            check(!s.Busy && r.Closes.Any(c=>c.Confirmation && c.Window && c.Agent) && r.CompleteEvents.Single()==g.ShopId,
                "conflicting items did not cleanly close owned shop");
        });
        test("native ordinary UI labels in ItemTexts do not trigger false item conflict",()=>
        {
            var g=Fixative();
            var withChrome=ScreenshotDialog(
                itemTexts:["货币交易","获得道具","终极固定剂","是","否","确认","取消","持有数量：5","费用：1,200","十二城邦白银币×1,200","不再显示"],
                qtyTexts:["1"]);
            var eval=CurrencyConfirmationEvaluator.Evaluate(g,1,withChrome);
            check(eval.Verdict==ConfirmationVerdict.Matched,$"ordinary UI labels falsely blocked confirmation: {eval.Verdict}/{eval.Branch}: {eval.Detail}");
        });
        test("native structured item ID vs name conflict rejects and untyped AtkStrings alone cannot approve",()=>
        {
            var g=Fixative();
            // ID matches but CollectibleItemName disagrees
            var idNameConflict=ScreenshotDialog(cid:51978,cname:"图尔束腰衣",itemTexts:["终极固定剂"]);
            var e1=CurrencyConfirmationEvaluator.Evaluate(g,1,idNameConflict);
            check(e1.Verdict==ConfirmationVerdict.Mismatch && e1.Branch=="商品不符",$"cid vs cname conflict got {e1.Verdict}/{e1.Branch}");
            // ID and CollectibleItemName match, but ItemTexts has a different item
            var cidItemAreaConflict=ScreenshotDialog(cid:51978,cname:"终极固定剂",itemTexts:["图尔束腰衣"]);
            var e2=CurrencyConfirmationEvaluator.Evaluate(g,1,cidItemAreaConflict);
            check(e2.Verdict==ConfirmationVerdict.Mismatch && e2.Branch=="商品不符",$"cid vs ItemTexts conflict got {e2.Verdict}/{e2.Branch}");
            // Separate item box missing, only untyped AtkStrings contains target name -> must NOT approve
            var atkOnly=ScreenshotDialog(itemTexts:[],qtyTexts:["1"],cid:0,cname:"",atkStrings:["终极固定剂"]);
            var e3=CurrencyConfirmationEvaluator.Evaluate(g,1,atkOnly);
            check(e3.Verdict==ConfirmationVerdict.NotReady && e3.Branch=="节点未就绪",$"arbitrary AtkStrings falsely approved item: {e3.Verdict}/{e3.Branch}");
        });
        test("native crescent confirmation does not distinguish HQ and NQ markers",()=>
        {
            var g=Fixative();
            var withHqGlyph=ScreenshotDialog(itemTexts:["终极固定剂\uE03C"],cid:51978+1_000_000u,cname:"终极固定剂\uE03C");
            var eval=CurrencyConfirmationEvaluator.Evaluate(g,1,withHqGlyph);
            check(eval.Verdict==ConfirmationVerdict.Matched,$"HQ marker unnecessarily blocked Crescent exchange: {eval.Verdict}/{eval.Branch}");
        });

        // --- 2026-12-23 Post-Live-Verification Optimizations (Status Detail & Closing Window Transition) ---
        test("currency completed purchase clears stale cleanup-wait status after actual closure",()=>
        {
            var r=shopping();
            r.Host.ShopCleanupReady=false;
            // Let purchase complete and enter Closing while cleanup is still pending
            while(r.Engine.PurchasesCompleted==0)r.Step();
            for(var i=0;i<15;i++)r.Step();
            check(r.Engine.State==Phase.CurrencyPurchase && r.Engine.PurchaseDetail.Contains("购买收尾尚未确认"),
                $"expected pending cleanup detail while shop still open, got: {r.Engine.PurchaseDetail}");
            // Once shop actually clears, main loop resumes and PurchaseDetail must update to completed status
            r.Host.ShopCleanupReady=true;
            r.Until(Phase.EvaluatingWait);
            check(r.Engine.PurchaseDetail.Contains("本批购买已完成，已恢复主流程") &&
                !r.Engine.PurchaseDetail.Contains("购买收尾尚未确认") && !r.Engine.PurchaseDetail.Contains("等待兑换窗口收尾"),
                $"stale cleanup detail remained after success: {r.Engine.PurchaseDetail}");
        });
        test("currency failure, partial success, and FATE preemption report accurate post-cleanup status",()=>
        {
            // 1. Failure after cleanup
            var failRig=shopping();
            failRig.Host.ShopAutoReceipt=false;
            while(failRig.Host.ShopSubmits==0)failRig.Step();
            failRig.Host.ShopForeignDialog=true;
            failRig.Until(Phase.EvaluatingWait);
            check(failRig.Engine.PurchasesCompleted==0 && failRig.Engine.PurchaseDetail.Contains("本次购买失败") &&
                failRig.Engine.PurchaseDetail.Contains("冷却") && !failRig.Engine.PurchaseDetail.Contains("本批购买已完成"),
                $"failure status wrong: {failRig.Engine.PurchaseDetail}");

            // 2. FATE preemption after cleanup
            var preemptRig=shopping();
            while(preemptRig.Host.ShopBegins==0)preemptRig.Step();
            preemptRig.Host.Game=preemptRig.Host.Game with {ActiveFates=[1977]};
            preemptRig.Until(Phase.EvaluatingWait);
            check(preemptRig.Engine.PurchaseDetail.Contains("因罐子FATE、寻宝或结束请求优先提前结束购物") &&
                preemptRig.Engine.PurchaseDetail.Contains("已恢复主流程") && !preemptRig.Engine.PurchaseDetail.Contains("本批购买已完成"),
                $"preempt status wrong: {preemptRig.Engine.PurchaseDetail}");

            // 3. Partial success (first item succeeds, second item fails to open/prepare)
            var g1=new CurrencyGood(CurrencyWallet.NorthSilver,1771028,14,51978,"终极固定剂",1200,1,999,false,false);
            var g2=new CurrencyGood(CurrencyWallet.NorthGold,1771029,2,51979,"图尔强化材",1200,1,999,false,false);
            var settings=new CurrencyPurchaseSettings{Enabled=true};
            settings.For(g1.Wallet).Threshold=1000;settings.For(g1.Wallet).Items[g1.Key]=new(){Enabled=true,Quantity=1,Priority=10};
            settings.For(g2.Wallet).Threshold=1000;settings.For(g2.Wallet).Items[g2.Key]=new(){Enabled=true,Quantity=1,Priority=5};
            var partialRig=new Rig();
            partialRig.Host.Game=partialRig.Host.Game with {Territory=1346,Position=CurrencyProfile.Camp(EntryIsland.North),ActiveFates=[]};
            partialRig.Host.Catalog=[g1,g2];
            partialRig.Host.Bag=new(true,new Dictionary<CurrencyWallet,int>{{CurrencyWallet.NorthSilver,5000},{CurrencyWallet.NorthGold,5000}},[],5);
            partialRig.Start(new RunOptions{EntryIsland=EntryIsland.North,Controller=TreasureController.Dynamic,Selection=SelectionMode.Linker,
                TreasureNavigation=Navigator.Vnavmesh,Purchases=settings});
            while(partialRig.Engine.PurchasesCompleted==0)partialRig.Step();
            // Fail the second item's shop preparation
            partialRig.Host.ShopForeignDialog=true;
            partialRig.Until(Phase.EvaluatingWait);
            check(partialRig.Engine.PurchasesCompleted==1 && partialRig.Engine.PurchaseDetail.Contains("部分商品购买成功") &&
                partialRig.Engine.PurchaseDetail.Contains("已完成1笔兑换") && partialRig.Engine.PurchaseDetail.Contains("已收尾并恢复主流程"),
                $"partial success status wrong: {partialRig.Engine.PurchaseDetail}");
        });
        test("native closing window address change after EventComplete observes release without failing or closing new address",()=>
        {
            // Reproduce 19:01:35 live sequence: verified receipt -> Close -> EventComplete -> same WindowId 132 with new address, observed=0, agent=True, same receiver
            var g=Fixative();var r=new FakeNativeCurrencyApi{AutoOpen=false};var s=new NativeCurrencyShop(r);
            r.State=r.State with {Territory=CurrencyProfile.Get(g.Wallet).Territory};
            check(s.Begin(g,0,out _),"begin failed");
            r.State=r.State with {AgentActive=true,Receiver=1234,WindowsClear=false,ActiveEvent=g.ShopId,
                WindowId=132,WindowAddress=unchecked((nint)0x252A00E9C90L),Items=[3,g.ItemId,4],VisibleRows=[0,1,2]};
            s.Tick(0.1);
            check(s.Submit(g,2,out _),"submit failed");
            r.State=r.State with {Confirmation=true,ConfirmationDialog=ScreenshotDialog(prompt:"确定要用十二城邦白银币×2,400，\n换取以下道具吗？",qtyTexts:["2"])};
            s.Tick(0.4);s.Confirm(g,2);
            check(r.Confirmations==1,"did not confirm");
            s.ReceiptVerified();
            r.CloseClears=false;
            s.Close();
            s.Tick(1.0); // close attempt 1 -> sends EventComplete
            check(r.CompleteEvents.Count==1 && r.Closes.Count==1,"initial close/EventComplete missing");

            // Now game transitions shop window address (same id=132, new address, observed=0, agent=True, same receiver, WindowsClear=false)
            r.State=r.State with {ActiveEvent=0,WindowId=132,WindowAddress=unchecked((nint)0x250F42AE4A0L),Confirmation=false,ConfirmationDialog=new(){Visible=false},WindowsClear=false};
            for(var i=0;i<15;i++)s.Tick(1.2+i*0.2);
            check(s.Busy && !s.Failed && s.DiagnosticBranch=="收尾窗口变化" && r.Closes.Count==1 && r.CompleteEvents.Count==1,
                $"closing address change failed or touched new address: busy={s.Busy} failed={s.Failed} branch={s.DiagnosticBranch} closes={r.Closes.Count} complete={r.CompleteEvents.Count}");

            // Game finishes releasing window/agent/OccupiedInEvent -> shop cleanly finishes without Failed
            r.Clear();
            Pump(s,5.0,40);
            check(!s.Busy && !s.Failed && r.Closes.Count==1 && r.CompleteEvents.Count==1 && r.Buys.Count==1,
                $"did not recover cleanly after release: busy={s.Busy} failed={s.Failed} closes={r.Closes.Count} complete={r.CompleteEvents.Count}");
        });
        test("native persistent interaction after closing window address change retains cleanup barrier",()=>
        {
            var g=Fixative();var (s,r)=Open(g);
            check(s.Submit(g,1,out _),"submit failed");
            s.ReceiptVerified();
            r.CloseClears=false;
            s.Close();
            s.Tick(1.0);
            // Same WindowId=12, changed address, never clears
            r.State=r.State with {ActiveEvent=0,WindowId=12,WindowAddress=0x99999,WindowsClear=false};
            Pump(s,1.5,120);
            check(s.Busy && !s.Failed && r.Closes.Count==1 && r.CompleteEvents.Count==1 && s.Detail.Contains("保留保护"),
                $"persistent post-address-change window dropped barrier or spammed close: busy={s.Busy} closes={r.Closes.Count} detail={s.Detail}");
        });
        test("native real external takeover during active purchase or closing with different ID/event/receiver/dialog stays protected",()=>
        {
            var g=Fixative();
            // 1. During active purchase (not closing): same WindowId with changed address IS genuine external takeover
            var (s1,r1)=Open(g);
            r1.State=r1.State with {WindowId=12,WindowAddress=0x99999};
            s1.Tick(1.0);
            check(!s1.Busy && s1.Failed && s1.DiagnosticBranch=="窗口变化" && r1.Closes.Count==0 && r1.CompleteEvents.Count==0,
                $"active purchase window takeover mishandled: busy={s1.Busy} branch={s1.DiagnosticBranch}");

            // 2. During closing AFTER EventComplete: different WindowId, foreign event, foreign receiver, or unrelated dialog remain foreign
            (string Branch,Func<NativeShopSnapshot,NativeShopSnapshot> Mutate)[] closingForeignCases=[
                ("窗口变化",st=>st with {ActiveEvent=0,WindowId=99,WindowAddress=0x99999,WindowsClear=false}),
                ("事件变化",st=>st with {ActiveEvent=1771029,WindowId=12,WindowAddress=0x99999,WindowsClear=false}),
                ("接收者变化",st=>st with {ActiveEvent=0,Receiver=9999,WindowId=12,WindowAddress=0x99999,WindowsClear=false}),
                ("外部对话窗口",st=>st with {ActiveEvent=0,ExternalNonShopDialog=true,WindowsClear=false}),
                ("无关YesNo窗口",st=>st with {ActiveEvent=0,Confirmation=true,ConfirmationDialog=ScreenshotDialog(linked:false,prompt:"确定要返回返回点吗？",itemTexts:[],qtyTexts:[]),WindowsClear=false})
            ];
            foreach(var (branch,mutate) in closingForeignCases)
            {
                var (s2,r2)=Open(g);r2.CloseClears=false;s2.Close();s2.Tick(1.0);
                var closesAfterFirst=r2.Closes.Count;var completesAfterFirst=r2.CompleteEvents.Count;
                r2.State=mutate(r2.State);
                s2.Tick(1.5);
                check(!s2.Busy && s2.Failed && s2.DiagnosticBranch==branch && r2.Closes.Count==closesAfterFirst && r2.CompleteEvents.Count==completesAfterFirst,
                    $"closing foreign {branch} mishandled: busy={s2.Busy} branch={s2.DiagnosticBranch} closes={r2.Closes.Count}");
            }
        });
        test("native user stop during closing window address change never submits or confirms again",()=>
        {
            var g=Fixative();var (s,r)=Open(g);
            check(s.Submit(g,1,out _),"submit failed");
            r.CloseClears=false;
            s.Close();
            s.Tick(1.0);
            r.State=r.State with {ActiveEvent=0,WindowId=12,WindowAddress=0x77777,WindowsClear=false,Confirmation=true,ConfirmationDialog=ScreenshotDialog()};
            s.Close(); // user stop during closing transition
            s.Tick(1.4);
            check(!s.Submit(g,1,out _),"re-submitted during closing");
            s.Confirm(g,1);
            check(r.Buys.Count==1 && r.Confirmations==0 && r.CompleteEvents.Count==1,"stop during closing allowed extra buy/confirm/EventComplete");
        });
        test("native closing window address change does not reset close attempts or duplicate EventComplete",()=>
        {
            var g=Fixative();var (s,r)=Open(g);
            check(s.Submit(g,1,out _),"submit failed");
            s.ReceiptVerified();
            r.CloseClears=false;
            s.Close();
            s.Tick(1.0); // attempt 1 (completeSent=true)
            check(r.Closes.Count==1 && r.CompleteEvents.Count==1,"attempt 1 wrong");
            // Transient address change: must NOT call Close or reset closeAttempts
            r.State=r.State with {ActiveEvent=0,WindowId=12,WindowAddress=0x88888,WindowsClear=false};
            for(var i=0;i<10;i++)s.Tick(1.5+i*0.5);
            check(r.Closes.Count==1 && r.CompleteEvents.Count==1,"called Close on unverified new address");
            // Window disappears but agent/occupied remains active -> only remaining 2 attempts (total 3), still only 1 EventComplete
            r.State=r.State with {WindowId=0,WindowAddress=0,WindowsClear=false};
            Pump(s,8.0,60);
            check(r.Closes.Count==3 && r.CompleteEvents.Count==1 && r.Buys.Count==1 && s.Busy,
                $"close retry cap or single EventComplete violated: closes={r.Closes.Count} completes={r.CompleteEvents.Count} buys={r.Buys.Count}");
        });
    }
}

sealed class FakeNativeCurrencyApi:INativeCurrencyApi
{
    public NativeShopSnapshot State=new(){Character=42,Territory=1346,Available=true,CanBuy=true,WindowsClear=true,CatalogMatches=true,QuantityReady=true,ConfirmationReady=true};
    public bool AutoOpen=true,AgentAvailable=true,CloseClears=true,StartThrows,BuyThrows,ReadThrows;
    public List<uint> StartEvents=[],CompleteEvents=[];
    public List<(int Index,int Trades)> Buys=[];
    public List<int> Quantities=[];
    public List<(bool Agent,bool Window,bool Event,bool Confirmation)> Closes=[];
    public int Confirmations;
    public NativeShopSnapshot Read(CurrencyGood good)
    {if(ReadThrows)throw new InvalidOperationException("test read unavailable");return State;}
    public void Start(CurrencyGood good)
    {
        StartEvents.Add(good.ShopId);
        if(AutoOpen)State=State with {AgentActive=AgentAvailable,Receiver=AgentAvailable?1234:0,WindowsClear=false,ActiveEvent=good.ShopId,
            WindowId=12,WindowAddress=5678,Items=[3,good.ItemId+(good.HighQuality?1_000_000u:0),4],VisibleRows=[0,1,2,3,4,5]};
        if(StartThrows)throw new InvalidOperationException("partial Start");
    }
    public void Buy(int index,int trades){Buys.Add((index,trades));State=State with {SelectedIndex=index};if(BuyThrows)throw new InvalidOperationException("ambiguous buy");}
    public void ConfirmQuantity(int trades)=>Quantities.Add(trades);
    public void ConfirmPurchase()=>Confirmations++;
    public void Close(CurrencyGood good,NativeShopSnapshot snapshot,bool ownAgent,bool ownWindow,bool ownEvent,bool completeEvent,bool ownConfirmation=false)
    {Closes.Add((ownAgent,ownWindow,ownEvent,ownConfirmation));if(completeEvent)CompleteEvents.Add(good.ShopId);if(CloseClears)Clear();}
    public void Clear()=>State=State with {WindowsClear=true,AgentActive=false,Receiver=0,ActiveEvent=0,WindowId=0,WindowAddress=0,
        QuantityDialog=false,Confirmation=false,ForeignDialog=false,ExternalNonShopDialog=false,ConfirmationDialog=null,TransactionPending=false};
}
