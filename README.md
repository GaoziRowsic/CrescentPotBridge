# 新月岛罐子助手 · CrescentPotBridge

作者 **Gaozi** · v1.0.0.2 · 国服 Dalamud API 15

自动参与新月岛魔法罐 FATE、寻找首箱及续罐，支持固定岛循环、南北岛轮换、计时预测、自动复活和岛内钱币兑换。

## 安装

在游戏中输入 `/xlsettings`，添加并保存第三方插件库地址：

```text
https://raw.githubusercontent.com/GaoziRowsic/DalamudPlugins/main/plugins.json
```

然后使用 `/xlplugins` 搜索「新月岛罐子助手」并安装，输入 `/potbridge` 打开界面。正式发布包见 [DalamudPlugins Releases](https://github.com/GaoziRowsic/DalamudPlugins/releases)（对应源码标签 `v1.0.0.2`）。

## 前置插件

- Daily Routines、Bocchi、vnavmesh：必须启用。DR 需要新月岛助手（`m_2776b38a`）、退出副本指令（`m_9847479d`）、快捷特殊场景探索进入指令（`m_23f455a4`）、自动任务出发确认（`m_6f178894`）；南北岛轮换还需要自动显示特殊场景探索副本 ID（`m_b63e4d8c`）。v1.0.0.2 优先查询新唯一标识符并兼容旧内部名称。
- Lifestream：副本外启动涉及主城及幻境村传送时需要。
- Eureka Linker：补充刷新计时。Navex：选择自主寻宝 Navex 导航时需要。
- BMR：默认战斗联动；其他职业循环插件按自己的战斗配置使用。
- Bocchi 需要启用 FATE、魔法罐优先；北岛需启用两个魔法罐 FATE。助手自主寻宝时关闭 Bocchi 的自动开罐后宝箱和搜索二次机会点位，Bocchi 托管寻宝时开启这两项；两种模式均关闭活动间隙自动寻宝和自动副本轮换。

## 从源码构建

采用 .NET 10 SDK、Windows x64 与国服 Dalamud API 15。安装对应 SDK 后在本目录使用 PowerShell 7 运行：

```powershell
./build.ps1 -Restore
```

如 Dalamud 程序集目录与默认位置不同，使用 `-DalamudLibPath` 指定。构建脚本会编译插件及测试项目并执行离线检查（v1.0.0.2 共 611 项通过、0 项失败）。第三方工具库采用 `CrescentPotBridge/Lib/` 中固定版本的程序集，其对应源码见 [third-party-source](third-party-source/README.md)。Dalamud 及客户端程序集由本机插件环境提供。

- [完整使用与历史变更说明](README-罐子助手.md)
- [v1.0.0.2 发布说明](RELEASE-NOTES-v1.0.0.2.md)
- [v1.0.0.2 离线验证记录](validation-1.0.0.2.txt)（611 项通过）

## License

Copyright (c) 2026 Gaozi.

本项目中 Gaozi 自有代码及文档按 GNU General Public License version 3 only（SPDX: `GPL-3.0-only`）发布，详见根目录 [LICENSE](LICENSE)。本程序按许可证条款提供，不附带担保。

CrescentPotBridge is free software, licensed under the GNU General Public License, version 3 only. See [LICENSE](LICENSE) for the terms and the warranty disclaimer.

第三方组件和资料保留各自适用的许可及版权声明，详见 [第三方声明](CrescentPotBridge/Lib/THIRD-PARTY-NOTICES.md)、[点位来源](CrescentPotBridge/Data/POINTS-SOURCE.md) 和 [对应源码归档](third-party-source/README.md)。