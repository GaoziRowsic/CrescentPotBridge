# 新月岛罐子助手 v1.0.0.1 发布说明

发布日期：2026-12-25  
作者：`Gaozi`  
内部名称：`CrescentPotBridge`（兼容旧版配置）  
运行环境：.NET 10 (`net10.0-windows`) · Windows `x64` · Dalamud API `15`  
基准源码：`v1.0.0.0` 公开版（562 项自动化测试通过，0 项失败）

---

## 本版更新（DR 模块前置检查精准放行与运行期诊断增强）

针对部分玩家在 Daily Routines (DR) 界面已开启 `OccultCrescentHelper` 等模块、但 `DailyRoutines.IsModuleEnabled` IPC 查询返回 `false`、`null` 或异常导致无法启动的问题，本版在不改变原有插件依赖和核心逻辑的前提下，调整了前置检查策略并补充运行期诊断日志：

- **DR 模块 IPC 校验改为软提示放行**：
  - 对 DR 的 5 个模块（`OccultCrescentHelper`、`LeaveDutyCommand`、`FieldEntryCommand`、`AutoCommenceDuty`、`AutoDisplayZoneServerID`）的状态查询不再一票否决启动或 FATE 交接。
  - 若 IPC 返回 `false`、`null`（可能模块改名或未加载）或抛出异常，会在「检查前置」结果和日志 `[DEPS]` 中明确记录各模块返回值，同时放行启动与运行。
- **保留其余硬性前置保护**：
  - 仍强制校验核心命令（`/vnav`、`/pdr`、`/pdrfe`、`/bocchiillegal` 及对应战斗开关命令）、Navex IPC（选择 Navex 自主寻宝时）、vnavmesh IPC 及 `BOCCHI.json` 防冲突配置，避免缺少核心依赖或与 Bocchi 抢占控制权。
- **运行期命令未执行诊断增强**：
  - 实际派发 `/pdr ptp`、`/pdr leaveduty`、`/pdrfe` 等命令失败（`dispatched=False`）时，日志 `[COMMAND]` 会记录基础命令是否已注册及对应 DR 模块的实时查询结果，便于准确定位未能执行的具体原因。
- **版本同步与无业务改动**：
  - 版本号更新为 `1.0.0.1`（`AssemblyVersion`、`FileVersion`、`ProductVersion`、manifest、启动提示及完整/精简窗口标题）。
  - 保留全部 160 个宝箱点位（`pot-points.json` SHA256 不变）、默认配置键、UI 布局、自动购买及全部寻宝/避怪/恢复逻辑。

---

## 依赖与开源声明

- 开源协议：`GPL-3.0-only`（见同目录 `LICENSE` 与 `SOURCE-AND-LICENSE.md`）。
- 随包包含 `OmenTools.dll` 与 `GuerrillaNtp.dll` 及对应许可证与 `THIRD-PARTY-NOTICES.md`。
- 本次 Release 构建与 562 项离线自动化测试日志见同目录 `validation.txt`。
