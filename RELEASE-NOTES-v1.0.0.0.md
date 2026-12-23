# 新月岛罐子助手 v1.0.0.0 发布说明

发布日期：2026-12-23  
作者：`Gaozi`  
内部名称：`CrescentPotBridge`（兼容旧版配置）  
运行环境：.NET 10 (`net10.0-windows`) · Windows `x64` · Dalamud API `15`  
基准源码：`0.1.33` 正式版（558 项自动化测试通过，0 项失败）

---

## 本版说明

`v1.0.0.0` 为「新月岛罐子助手」首个公开发布版本。本版基于已核验的 `0.1.33` 正式版源码构建，仅更新版本号（`1.0.0.0`）、作者信息（`Gaozi`）及发布说明，**完整保留 `0.1.33` 的全部 UI、自动购买、寻宝、导航、战斗、计时与恢复逻辑**，不修改任何默认配置键或宝箱点位。

### 核心功能概览

- **双岛循环与三源计时**：支持固定岛循环（南岛 / 北岛）与南北岛轮换，按区域与 DR 副本 ID 记录重进次数；结合助手实测缓存、Bocchi 众包参考与 Eureka Linker 计时评估等待与提前出发（实际罐子 FATE 始终最优先）。
- **自主寻宝与避怪脱战**：内置全部 160 个宝箱点位（`pot-points.json` SHA256：`9693E910DCF2FF55B26D62D59B13F6682BB708E73777E1784891F3EF4C20564A`），支持 Navex 与 vnavmesh 双导航容错、南岛续罐回营定位、北岛首箱与续罐避怪脱战、北岛续罐回营分区与风脉上层路线、可选忍者隐遁及整轮默认 600 秒时限保护。
- **四种岛内钱币原生自动购买**：支持南岛银币/金币、北岛白银币/白金币监控与空闲自动兑换；按各自 SpecialShop 事件独立开启，支持正文与独立商品区分离读取、部分节点/空正文有限等待、完整商品名称精确匹配及多候选冲突拦截、商品/数量/币种/总费用交叉核验（新月岛不区分 HQ/NQ）、双向收据核验、防重复提交与安全收尾屏障。
- **异常恢复与界面体验**：支持进岛异常与幻境村坐标核验恢复、DR 任务三态只读检测与保守退避、死亡自动返营并继续；暗色卡片分栏 UI（6 个分类页 + 精简悬浮窗），无多余滚动条，内置 `images/icon.png` 魔法罐封面图标。

### 变更摘要（相对 0.1.33）

- 版本号统一更新为 `1.0.0.0`（`AssemblyVersion`、`FileVersion`、`ProductVersion`、manifest、启动提示、完整/精简窗口标题及侧栏版本）。
- `CrescentPotBridge.json` 中 `Author` 从 `Local` 更新为 `Gaozi`。
- 保持 `Name` 为 `新月岛罐子助手`，`InternalName` 为 `CrescentPotBridge`（兼容旧配置）。
- 同步更新 `README.md` 并新增本发布说明。
- 无业务逻辑、UI 布局、依赖或点位改动。

### 安装与核对

1. 停止并卸载旧版本插件（如曾加载开发预览版 `dev-preview` 请先移除）。
2. 将 `CrescentPotBridge-1.0.0.0.zip` 解压到独立目录，确保以下文件位于同一目录：
   - `CrescentPotBridge.dll`、`CrescentPotBridge.json`
   - `OmenTools.dll`、`GuerrillaNtp.dll` 及对应许可证与 `THIRD-PARTY-NOTICES.md`
   - `images/icon.png`
3. 在 Dalamud 中加载插件，核对作者为 `Gaozi`、版本为 `1.0.0.0`（`/potbridge` 打开界面核对标题与侧栏版本）。

### 依赖与声明

- 随包包含 `OmenTools.dll` 与 `GuerrillaNtp.dll`（仅启用原生商店事件传输服务），许可证见 `OmenTools.LICENSE`、`GuerrillaNtp.LICENSE` 与 `THIRD-PARTY-NOTICES.md`。
- 不包含 `OCNFarmer.dll`、`OmniToolbox.dll`、`Omni.Verification.dll` 或 Dalamud 自带程序集。
- 完整构建与 558 项离线自动化测试日志见同目录 `validation.txt`。
