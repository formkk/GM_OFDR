# GM-IX-CK v0.9 内部测试专用上位机

| 项 | 内容 |
|---|---|
| 产品代号 | GM-IX-CK |
| 版本 | v0.9（内部测试） |
| 定位 | GM-IX 内部测试专用单页上位机 |
| 设备 | GM-IX（YinXun_2），UDP + 厂商 `ocs_measurement.dll` |
| 代码 | `products/gmix-lx/src/GmixCk.App`（程序集名 `GmixCk.App`） |
| 文档性质 | 内部测试定位说明；不是产品级 SRS/SDD |
| 关联 | [ADR-002](../detection/ADR-002_合并GM-IX-LX与OCS变体.md)、[SRS 检测平台 v0.5](../detection/SRS_检测平台_v0.5.md)、[SDD 检测平台 v0.2](../detection/SDD_检测平台_v0.2.md)、[OCS 变体增量](../detection/ocs/) |

## 1 定位

GM-IX-CK v0.9 是 **GM-IX 内部测试专用单页上位机**，用于研发和测试现场快速完成：

- OCS 1×8 + 8×8 通道设定与切路；
- 单路距离域曲线采集与观察；
- 8 峰自动判定 A/D，并把 A/D 应用到 ROI 起点/终点；
- IL-DUT / RL-DUT 快速检查。

它 **不面向客户交付，不作为量产放行、客户验收或正式检测结论的依据**。需要形成正式检测记录、64 路指标表或 PUF 状态时，使用产品主线的 GM-IX-OCS 变体。

## 2 与 GM-IX-OCS 的关系

| 维度 | GM-IX-OCS（产品主线变体） | GM-IX-CK（内部测试） |
|---|---|---|
| 治理级别 | `products/detection` 唯一产品主线的 WPF 变体 | 内部测试工具，不属于产品主线 |
| 代码承载 | `products/detection/src/Detection.App.Ocs` | `products/gmix-lx/src/GmixCk.App` |
| 文档承载 | 产品基线 SRS/SDD + `docs/detection/ocs/` 增量 | 本文件（定位说明） |
| UI | 两页签：通用曲线 + OCS 指标表 | 单页：距离域曲线 |
| 主要输出 | 64 行指标表、曲线、PUF 状态 | OCS 通道、曲线、IL-DUT / RL-DUT |
| 发布 | `releases/GM-IX-OCS`（产品发布） | `releases/GM-IX-CK`（内部使用） |
| CI | 参与 | 不参与 |
| 版本策略 | 产品版本 | v0.9，内部测试，无兼容性承诺 |

两者共享同一套 GM-IX 设备接入、8 峰判定、ROI / A/D 与电平偏移口径；差异在治理级别、界面范围和输出物。

## 3 承载关系

- **代码**：位于 `products/gmix-lx/src/GmixCk.App`，随 `products/gmix-lx/GmixLx.sln` 构建；只引用 `GmixLx.Core + GmixLx.Orchestration`，不引用 `GmixLx.Vendor`。
- **不迁入 detection**：依据 [ADR-002](../detection/ADR-002_合并GM-IX-LX与OCS变体.md)，`GmixCk.App` 不随迁；GM-IX-CK 为内部测试专用，不进入产品主线，避免与 GM-IX-OCS 形成双正本。
- **归档例外**：`products/gmix-lx` 整体为只读归档；GM-IX-CK 是该归档目录内**唯一允许继续维护的内部测试应用**。改动范围仅限 `GmixCk.App` 及其直接依赖的 Orchestration 支撑，不得借此恢复 GM-IX-LX 的产品功能。
- **文档**：本文件为 GM-IX-CK 的定位与承载正本；指标口径引用 detection 产品基线与 OCS 变体增量，不重复定义产品级需求。
- **发布**：`releases/GM-IX-CK`，仅内部使用；`releases/` 已在 `.gitignore` 中，不进入正式发布流程。
- **版本**：v0.9 表示内部测试版；不承诺接口、界面或指标口径的向后兼容。

## 4 功能范围

| 能力 | 状态 |
|---|---|
| 单页距离域曲线 | 保留 |
| OCS 1×8 + 8×8 通道设定（IN/OUT、串口、应用；仅切路） | 保留 |
| 8 峰自动判定 A/D | 保留 |
| “应用DUT坐标”写入 ROI 起点/终点 | 保留 |
| ROI 缺省 4.50 / 10.50 m | 固定缺省 |
| 检测结果区：`IN:X - OUT:Y`、IL-DUT、RL-DUT | 保留 |
| 单次采集、连续采集、保存曲线 CSV | 保留 |
| 64 行指标表、批次、PUF、跳线维护、LGA50-D 接入 | **不提供** |

## 5 口径边界

- 左侧 `ROI IL / ROI RL` 是厂商 ROI 汇总值；右侧 `IL-DUT / RL-DUT` 是自查 8 峰口径。两者不是同一算法，**不保证数值相等**。
- 右侧 `IL-DUT` 以当前 ROI 起止作为 A/D 锚点，采用 ±250 行局部平均后取差值的一半；`RL-DUT` 采用 A→D 全谱线性功率积分。
- 电平偏移只在 Orchestration 注入一次；IL 为差值，偏移抵消；RL 随偏移平移。
- 峰阈值是绝对阈值，作用在已加偏移的电平上；修改电平偏移可能改变过阈峰数，从而影响 8 峰判定。
- 左侧参数在单页内全局有效，修改后在下一次采集生效；修改显示上限会把 ROI 重置为视窗 10%~90%；OCS 通道变化会清空旧检测结果。

## 6 色调方案

内部测试版提供 6 套可切换色调，入口位于主窗口右上角、软件版本前；仅会话内有效，重启默认清华紫。

| 色调 | 主背景 | 面板/卡片 | 强调色 | 曲线 / 峰 | 特点 |
|---|---|---|---|---|---|
| 蓝色调 | `#1B1F24` | `#232830` | `#4C8DFF` | `#98C379` / `#D19A66` | 参考 One Dark Pro |
| 清华紫 | `#12131C` | `#1B1D2B` | `#8B5CF6` | `#7AA2F7` / `#E0AF68` | 参考 Tokyo Night，墨蓝底配紫 |
| 多巴胺 | `#F6F8FA` | `#FFFFFF` | `#2563EB` | `#0E7490` / `#C2410C` | 参考 GitHub Light，亮底收敛饱和 |
| 工业橙 | `#1A1A1A` | `#252525` | `#FF7A00` | `#FFB300` / `#FFD600` | 传统工控 HMI，告警清晰（基准） |
| 早期 CRT 终端 | `#050A06` | `#0A120B` | `#22C55E` | `#39FF14` / `#CCFF66` | 碳黑底 + 荧光绿，复古终端 |
| 极夜蓝 Nord | `#242933` | `#2E3440` | `#5E81AC` | `#88C0D0` / `#D08770` | 官方 Nord 色板，页面压暗一阶 |

- 色彩语言分四层：
  - 背景色：`Page / Card / Input / Header`；
  - 主色：`Accent / Action / Continuous`（两个采集按钮、OCS“应用”、选中态）；
  - 高注意力色：`Highlight`（OCS 状态“未应用/已应用”、IL-DUT/RL-DUT）；
  - 通用字符色：`TextPrimary / TextMuted`。
- `SuccessBrush` 只保留给真正的成功/PASS 语义；危险红使用 `DangerBrush`；曲线/峰/游标/参考线属于数据色，不参与上述四层。
- 实现：`Themes/ThemeManager.cs` 维护 6 套调色板；`Tokens.xaml` 使用 `DynamicResource`，切换时替换画刷与渐变资源；`CurvePlotControl` 订阅 `ThemeChanged` 重建缓存画笔。
- 色调只影响 UI，不参与测量、IL/RL 口径或结果记录。
- 详细决策与备选方案见 [ADR-001：UI 配色与主题切换](ADR-001_UI配色方案.md)。

## 7 构建、发布与验证

命令在 `products/gmix-lx` 下执行：

```powershell
dotnet build GmixLx.sln
dotnet run --project src/GmixLx.Tests --no-build
```

判据：构建 0 警告 0 错误；测试输出 `PASS gmix-lx vendor+orchestration`，退出码 0。

内部发布：

```powershell
dotnet publish src/GmixCk.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=false -o ..\..\releases\GM-IX-CK
```

启动冒烟：窗口标题与右上角版本均为 `GM-IX-CK v0.9`；状态栏显示 `SDK 就绪`；OCS 区与检测结果区可见。

## 8 版本与转正路径

- v0.9：内部测试版，仅用于研发/测试现场。
- 如需转为产品功能，按 GM-IX-OCS 的承载路径处理：合并进 `products/detection`，新增对应 SRS/SDD 增量、测试与 CI，并使用正式发布目录；不得直接把 gmix-lx 归档代码作为客户交付基线。

## 9 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v0.9 | 2026-12-07 | 由内部代号 GMIX-CK（曾用显示名 GM-IX-CH v1.0）定名为 GM-IX-CK v0.9；明确内部测试定位、与 GM-IX-OCS 的关系及承载边界 |
| v0.9 | 2026-12-08 | 补充 6 套色调方案与切换实现记录；色调入口位于版本号前 |
| v0.9 | 2026-12-08 | 除工业橙外的 5 套主题改用成熟配色参考，统一背景层级、主色与高注意力色对比 |
| v0.9 | 2026-12-08 | 冷色主题的高注意力色改为冷色跨色相（冰青 / 紫 / 薰衣草紫 / 极光紫），不再使用暖琥珀 |
| v0.9 | 2026-12-08 | 高注意力色统一为主线主色同族提亮/加深一档，与工业橙“橙→琥珀”的关系一致 |
| v0.9 | 2026-12-08 | 多巴胺高注意力色改用绿色 `#2E7D32`（亮底上更醒目） |
| v0.9 | 2026-12-08 | 第五套由石墨青改为“早期 CRT 终端”（碳黑底 + 荧光绿） |
