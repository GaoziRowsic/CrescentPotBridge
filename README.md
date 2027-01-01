# 新月岛罐子助手 · CrescentPotBridge

作者 **Gaozi** · v1.0.0.11 · 国服 Dalamud API 15

自动参与新月岛魔法罐 FATE、寻找首箱及续罐，支持固定岛循环、南北岛轮换、计时预测、自动复活和岛内钱币兑换。

## 本版更新

隔离连续水晶传送提交状态，按实际移动进度判定导航失败，支持依据游戏 FATE 边界提前交接战斗；助手自主移动统一使用 Navex，北岛续罐用药后按需等待隐遁冷却。详见 [v1.0.0.11 更新说明](RELEASE-NOTES-v1.0.0.11.md)。

## 安装

在游戏中输入 `/xlsettings`，添加并保存第三方插件库地址：

```text
https://raw.githubusercontent.com/GaoziRowsic/DalamudPlugins/main/plugins.json
```

然后使用 `/xlplugins` 搜索「新月岛罐子助手」并安装，输入 `/potbridge` 打开界面。正式发布包见 [DalamudPlugins Releases](https://github.com/GaoziRowsic/DalamudPlugins/releases)。

## 前置插件

- 已在南岛、北岛或幻境村时可不安装 Lifestream。需要从其他地点经图莱尤拉前往幻境村时，请启用 Lifestream。岛内使用游戏原生魔路。若已启用的 Lifestream 仍在旅行或状态不可读，助手会等待，避免同时操作。
- 请启用 Daily Routines、Bocchi 和 Navex。助手发起的地面移动、算路和地面投影统一使用 Navex，不再检查或调用 vnavmesh（战斗仍由 Bocchi 负责；Bocchi 3.6.3.0 自身会检查 vnavmesh，缺失时可能拒绝启动自动运行）。DR 用于退岛、特殊场景探索进岛和自动确认出发。南北岛轮换还需自动显示特殊场景探索副本 ID。无需开启旧版 DR 新月岛助手。
- 使用可选 DR 计时请开启“自动显示特殊场景探索副本 ID”和“自动通知新月岛区域事件”中的魔法罐计时。Eureka Linker 可独立提供计时。
- BMR：默认战斗联动；其他职业循环插件按自己的战斗配置使用。
- Bocchi 需要启用 FATE、魔法罐优先；北岛需启用两个魔法罐 FATE。助手自主寻宝时关闭 Bocchi 的自动开罐后宝箱和搜索二次机会点位，Bocchi 托管寻宝时开启这两项；两种模式均关闭活动间隙自动寻宝和自动副本轮换。

## 从源码构建

采用 .NET 10 SDK、Windows x64 与国服 Dalamud API 15。安装对应 SDK 后在本目录使用 PowerShell 7 运行：

```powershell
./build.ps1 -Restore
```

如 Dalamud 程序集目录与默认位置不同，使用 `-DalamudLibPath` 指定。构建脚本会编译插件及测试项目并执行离线检查。若 SDK 缺少 .NET 10 引用包，先使用已安装的 SDK 或准备相应 NuGet 缓存。第三方工具库采用 `CrescentPotBridge/Lib/` 中固定版本的程序集，其对应源码见 [third-party-source](third-party-source/README.md)。Dalamud 及客户端程序集由本机插件环境提供。

- [完整使用与历史变更说明](README-罐子助手.md)

## License

Copyright (c) 2026 Gaozi.

本项目中 Gaozi 自有代码及文档按 GNU General Public License version 3 only（SPDX: `GPL-3.0-only`）发布，详见根目录 [LICENSE](LICENSE)。本程序按许可证条款提供，不附带担保。

CrescentPotBridge is free software, licensed under the GNU General Public License, version 3 only. See [LICENSE](LICENSE) for the terms and the warranty disclaimer.

第三方组件和资料保留各自适用的许可及版权声明，详见 [第三方声明](CrescentPotBridge/Lib/THIRD-PARTY-NOTICES.md)、[点位来源](CrescentPotBridge/Data/POINTS-SOURCE.md) 和 [对应源码归档](third-party-source/README.md)。
