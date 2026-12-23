# 原生货币购买修复：0.1.32 实现与验证边界说明

## 0.1.32 确认框识别与收尾修复

2026-12-23 `16:17:30–16:18:04` 实机日志与截图确认：提交兑换“终极固定剂”1 次后，`SelectYesno` 确认框正文为 `确定要用十二城邦白银币×1,200，\n换取以下道具吗？`（不含商品名），图标、数量角标 `1` 与商品名 `终极固定剂` 显示在正文下方独立区域。`0.1.31` 仅按 `PromptText.Contains(good.Name)` 校验并将不匹配直接标为 `ForeignDialog=true`，导致首帧误判“外部交互接管”并执行 `Reset()` 丢弃归属，既未点击确认，也因归属丢失无法关闭己方确认框与商店，最终卡在收尾等待。

本版（`0.1.32`，`AssemblyVersion = 0.1.32.0`）修改 `Core/NativeCurrencyShop.cs`、`Core/CurrencyWindowLease.cs`、`Core/CurrencyFlow.cs`、`Plugin.NativeCurrency.cs` 及 `CrescentPotBridge.Tests/NativeCurrencyRegression.cs`：

1. **结构化确认框读取（`Plugin.NativeCurrency.cs`）**：
   - 基于 `FFXIVClientStructs`（Dalamud API 15）读取 `AddonSelectYesno.PromptText`（空时回退 `StandardTypedAtkValues->PromptText`）、`CollectibleTypedAtkValues`（仅当 `CollectibleAtkValuesAvailable && AtkValuesCount >= 16` 且逐项校验 `AtkValueType` 后读取 `ItemId`/`ItemName`/`IconId`），以及 `UldManager.Nodes`（确认 `AtkLoadState.Loaded`）有界递归遍历（深度 ≤ 4、节点 ≤ 128、循环保护，排除 `PromptText`、全部按钮/长按按钮/复选框及 `WindowNode`），分别提取独立商品文本 `ItemTexts` 与 `AtkComponentIcon.QuantityText`/`AtkComponentDragDrop.AtkComponentIcon`/`AtkCounterNode` 数量文本 `QuantityTexts`；并读取 `AgentShop.DialogAddonId` 与 `SelectYesno.ParentId`/`HostId` 用于正向关联。
   - 分离 `ExternalNonShopDialog`（`SelectString`/`SelectIconString`/`Talk`），不再把未就绪或字段不符的 `SelectYesno` 混为外部对话。
2. **四要素核验、来源优先级与冲突拦截（`Core/NativeCurrencyShop.cs`）**：
   - 核对币种（匹配当前钱包且不含其他币种名）、总费用（精确解析币种邻近逗号数字并核对 `good.Cost * trades`）、完整商品名称与数量（`good.ReceiveCount * trades`）。新月岛确认框解析不区分 HQ/NQ（剥离 `\uE03C` 与 `1_000_000` 偏移比对基础商品与名称），保留配置键与存档兼容。
   - 按 `CollectibleItemId` → `CollectibleItemName` → 独立商品区 `ItemTexts`（先过滤纯数量及按钮/标题/持有数量/费用/币种等普通界面标签，拒绝多个商品候选冲突）→ 正文完整商品子句（仅正文未指向“以下道具”时启用，跳过未闭合引号内动词，拒绝 `终极固定剂·改` 等前缀误匹配）交叉校验；任意来源冲突即判 `Mismatch / 商品不符`。未定型 `AtkStrings` 仅用于脱敏诊断，不作为商品区缺失时的放行依据。
   - 数量字段缺失策略：预期获得数量 `> 1` 时一律拒绝；预期数量 `== 1` 且不可堆叠（`StackSize == 1`）时按总费用等于单价放行并记录说明；可堆叠商品数量角标暂未读到时返回 `NotReady` 有限等待，不盲点确认。
3. **区分等待与外部接管及失败收尾（`Core/NativeCurrencyShop.cs`、`Core/CurrencyWindowLease.cs`、`Core/CurrencyFlow.cs`）**：
   - 正文暂时为空（即便独立商品与数量节点已先加载）或节点未就绪均判 `NotReady / 节点未就绪`，保留会话有限等待（5 秒）；仅对明确无关正文（返回/复活/丢弃/退本等）或事件/接收者/商店窗口/外部对话变化触发外部接管释放。
   - 核验不符、选中索引变化、等待超时或用户手动停止后，绝不再发送确认回调；保留商店与已证实归属确认框（`CurrencyWindowLease.ConfirmAddonId`）的归属，对己方确认框发送取消回调 `FireCallbackInt(1)`（“否”）、关闭己方窗口与 Agent、取消交互并至多发送一次 `EventComplete`，未证实归属的确认框保持保护不盲点“是”或“否”。
   - 仍要求实际窗口、Agent 与 `OccupiedInEvent` 释放并连续稳定后才解除收尾屏障，否则禁止新购买、导航或岛内传送。

### 0.1.32 离线与实机边界

本版通过 Release 编译（0 错误，仅保留原有 3 条 `ReadOnlySeString.ExtractText` 弃用警告）及 551 项离线自动化测试（含截图快照、空正文等待、前缀与多候选冲突、普通 UI 标签、结构化 ID/名称冲突、用户停止与收尾屏障等），160 个宝箱点位 SHA256 仍为 `9693E910DCF2FF55B26D62D59B13F6682BB708E73777E1784891F3EF4C20564A`。离线测试不能替代游戏内实测，实际游戏购买确认、钱币扣减/物品增加、停止收尾与购物后岛内水晶传送仍需用户进游戏验证。

---

## 0.1.31 历史实现说明（原原生购买回归）

## 先前失败的证据与边界

旧日志复核窗口为 2026-12-22 22:59 至 2026-12-23 14:15：32 次商店开启/准备尝试，32 次就绪超时，0 次购买提交和核验成功。它失败在商品识别之前，不能归因于钱币不足或交易被服务器拒绝。旧日志只写“等待商店或核验商品条目”，没有足够字段定位具体失败判断。

旧版 Native 代码强制 `SpecialShopEventHandler.VisibleItems.Count == AgentShop.ItemReceiveCount`，并强制原始表行与运行时索引映射一致。实际商店过滤、排序或不同结构导致映射不可用时，即使目标已在实际商品列表中也会拒绝。OCNFarmer 2.8.2.0 的购买代码遍历 `AgentShop.ItemReceiveSpan` 匹配物品与 HQ 编码，再用实际索引提交。

旧版只有商品识别成功才记录 `purchaseReceiver`，故识别失败可能导致没有关闭实际打开的 Agent/UI。流程结束只等待两秒、没有核验窗口和交互释放。同次进岛购物后的 14 次传送中 12 次失败，未购物的 43 次传送全部实际抵达；这支持残留交互阻挡传送的判断，属于相关证据，不能单凭旧日志断言每一次传送失败均由商店残留造成。

## 当前路径

`Core/NativeCurrencyShop.cs` 实现商店会话和实际索引匹配；`Plugin.NativeCurrency.cs` 接入真实游戏表、Agent、UI 与 OmenTools。保留 `Core/CurrencyWindowLease.cs` 的角色、区域、事件、窗口 ID/地址校验。

1. 只在既有空闲购物时机、当前岛兑换区、下坐骑、无导航旅行及外部交互时开始。
2. 重读游戏 `SpecialShop` 表核对原币种、价格、物品、HQ 和每次所得数量，发送所选商店 ID 的 `EventStartPackt`。
3. 首次收到本次接收者或可确认的本事件窗口时独立建立归属，不要求商品匹配先成功。外部事件/窗口/接收者变化则交还控制，不操作外部 UI。
4. 遍历真实 `AgentShop.ItemReceiveSpan`，使用物品 ID 加 HQ 编码匹配。目标唯一且原始表无同物品变体时不要求 VisibleItems 行数/排序相等。原表存在多条同物品兑换或实际列表出现多个匹配时，要求有效可见行映射明确对应配置条目，避免买错价格。
5. 通过 `AgentExtension.SendEvent(AgentId.Shop, 1, ...)` 提交实际商品索引与兑换次数，数量/确认窗口回调仅限选中索引、物品、会话及提示均匹配时执行一次。
6. 上层保留阈值、最低余额、共享背包容量、优先级、唯一限制、目标持有量、分批和收据双向核验。未核验不得重复下单；下一批先确认上一笔收据。
7. 完成、失败、停止及抢占后，关闭已归属窗口/Agent、取消对应游戏交互，并对自己发起的商店事件发送一次 EventComplete。最多三次关闭尝试，不无限派发结束事件。实际窗口、Agent 与 OccupiedInEvent 均释放并连续稳定后再恢复循环/下一商品；CanIslandTeleport 同时检查收尾屏障。

## 删除与保留

已删除 `Plugin.OmniCurrency.cs`、`Core/OmniCurrencyShop.cs`、`Tests/OmniCurrencyRegression.cs` 以及 Omni 专用商品限制、提示和接口入口。没有保留闲置的双购买后端。

恢复随包 OmenTools 与其类型加载依赖 GuerrillaNtp 的项目引用，两组件均为旧正式版已有的原样 DLL。仅开启 GamePacketManager，禁用其他 32 个服务；不启用其授时、自动化服务。相关许可与来源保留于 `CrescentPotBridge/Lib/`。没有对 OCNFarmer 或 OmniToolbox 的运行依赖，没有接入或修改其验证代码。

配置键、默认开关、玩家配置、旧正式包均未变；本版正式发布版本号更新为 `0.1.31`（`AssemblyVersion = 0.1.31.0`）。160 个点位 SHA256 仍为 `9693E910DCF2FF55B26D62D59B13F6682BB708E73777E1784891F3EF4C20564A`。原有计时缓存、Bocchi 众包、双导航、自动复活、循环模式和整轮 600 秒保护保持原实现。

## 真实接口边界

Release 构建可验证本机 Dalamud/FFXIVClientStructs/OmenTools 的签名兼容性；纯逻辑测试可验证过滤重排匹配、同币种/不同事件、会话归属、异常和收尾屏障。它们不能证明实际游戏窗口、事件状态及服务端交易已成功。

事件状态暂时不可读、窗口永久不释放、读取接口持续异常时，当前实现不会伪造“已关闭”或再次下单；显示诊断并保留屏障。若状态确实无法恢复，仍可能需要人工处理，不能承诺任何异常下零接管。卸载最多保留 20 秒的自己会话收尾，未确认则记录原因后停止服务。

待实机核对：四种钱币实际兑换及收据、原生事件状态字段/接收者归属、隐藏或过滤的商品列表、数量窗口与 YesNo 回调、识别失败后无残留商店、购物后岛内水晶传送。本版已产出 0.1.31 正式包与离线验证日志，未自动安装、加载插件或驱动实时游戏购买。
