# 随包组件与第三方版权声明

| 组件或资料 | 作者 / 来源 | 许可 |
| --- | --- | --- |
| OmenTools.dll | AtmoOmen；组件随 OCNFarmer 2.8.2.0 发布版取得 | MIT，见 [OmenTools.LICENSE](OmenTools.LICENSE) |
| GuerrillaNtp.dll 3.1.0 | Robert Važan and contributors，[上游仓库](https://github.com/robertvazan/guerrillantp) | Apache-2.0，见 [GuerrillaNtp.LICENSE](GuerrillaNtp.LICENSE)、[GuerrillaNtp.NOTICE](GuerrillaNtp.NOTICE)、[GuerrillaNtp.COPYRIGHT](GuerrillaNtp.COPYRIGHT) |
| .NET runtime 的 Index / Range 代码片段 | .NET Foundation and Contributors，经 GuerrillaNtp 引入 | MIT，见 [DotNetRuntime.LICENSE](DotNetRuntime.LICENSE) 与 GuerrillaNtp.NOTICE |
| 罐子候选点位 | Infi / Eureka Linker，[上游仓库](https://github.com/Infiziert90/EurekaTrackerAutoPopper) | MIT 上游许可，见 [EurekaLinker.LICENSE](../Data/EurekaLinker.LICENSE) 及 [POINTS-SOURCE.md](../Data/POINTS-SOURCE.md) |

OmenTools.dll 与 GuerrillaNtp.dll 保持取得时的原样，SHA-256 如下：

- OmenTools.dll：`48D8754DC35D68E2399EA6ADB3F346BCC0A433486A2DE281311C8B72B343D623`
- GuerrillaNtp.dll：`2C083C720ECBC2224FC728132B971B38EBC30D787A443A490B855E9B04D0094F`

OmenTools 的程序集版本元数据指向提交 `27fce383fea63eedcbde92fca4b81f6e8886be4e`。原项目地址为 https://github.com/AtmoOmen/OmenTools ，该提交可通过 [公开镜像](https://github.com/yamiYori/OmenTools/tree/27fce383fea63eedcbde92fca4b81f6e8886be4e) 获得。GuerrillaNtp 3.1.0 对应 [v3.1.0 标签](https://github.com/robertvazan/guerrillantp/tree/v3.1.0)，提交 `4288082155e87954bfe326692b96fc05644089f0`。两者对应源码归档详见 [third-party-source](../../third-party-source/README.md)。

助手使用 OmenTools 的原生商店事件功能。Dalamud、FFXIVClientStructs、Lumina、ImGui 绑定及工具库的环境依赖由用户安装的 Dalamud 环境提供。各组件保留其原有许可证。

本项目自身采用 GPL-3.0-only，以上上游许可及版权声明单独保留。正式二进制包对应源码通过 https://github.com/GaoziRowsic/CrescentPotBridge 提供。
