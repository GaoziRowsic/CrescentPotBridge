# 第三方对应源码

随包 DLL 来自已确定版本的上游组件。以下归档保留版本树及原许可，便于在上游链接变化时取得对应源码。

| 源码归档 | 版本 / 提交 | 来源 |
| --- | --- | --- |
| [OmenTools-27fce383-source.zip](OmenTools-27fce383-source.zip) | `27fce383fea63eedcbde92fca4b81f6e8886be4e`（由 DLL ProductVersion 取得） | [AtmoOmen 原仓库的公开镜像](https://github.com/yamiYori/OmenTools/tree/27fce383fea63eedcbde92fca4b81f6e8886be4e) |
| [GuerrillaNtp-3.1.0-source.zip](GuerrillaNtp-3.1.0-source.zip) | v3.1.0 / `4288082155e87954bfe326692b96fc05644089f0` | [上游版本树](https://github.com/robertvazan/guerrillantp/tree/v3.1.0) |

归档 SHA-256：

- OmenTools-27fce383-source.zip：`B750B21EE4F6BA079A133FC89786A7C702A1252F0841CCD52FBBAFBCD7F55897`
- GuerrillaNtp-3.1.0-source.zip：`CBF3EAE3A7F534A5273E5FAC65269E37F4B7D3B30FA80CD5762669610E1597B1`

各自的项目文件、依赖声明和构建配置均随上游归档保留。OmenTools 使用 Dalamud.CN.NET.Sdk 15.0.0、DailyRoutines.CodeAnalysis 2.4.0、TinyPinyin 1.1.0 和 GuerrillaNtp 3.1.0；GuerrillaNtp 的项目文件声明 System.Memory 4.5.5。构建上游库时按各项目的原始说明和配置恢复依赖；在本助手的构建中直接引用 `CrescentPotBridge/Lib/` 里与正式包相同的 DLL。

许可证及来源详见 [第三方声明](../CrescentPotBridge/Lib/THIRD-PARTY-NOTICES.md)。
