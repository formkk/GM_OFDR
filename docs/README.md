# 文档地图

> 本文件是仓库治理文档的唯一入口，只回答三件事：**哪份是正本、哪份是证据、哪份已过期**。
> 最后核对：2026-12-07。命名约定：**型号名 GM-IX 专指现行设备**；已退役的 QT2144 代一律写作 **GM-IX G1（QT2144，已退役）**，历史记录中 `device.model = "GM-IX"` 均指 G1；`detection.json` 用 `deviceInfo.ofdrPlatform` 区分平台（`QT2144` / `YinXun2` / `LGA50`）。定位口径：`products/detection`（检测平台）为产品主线；`products/gmix`（原 GM-IX G1）自 2026-11-17 起为**已冻结的历史设备线**，其代码中 `Gmix.Core`、`Gmix.Import` 仍被检测平台引用；`research/platform`（原 `ofdr_platform`）为未接入硬件的预研平台；`Study/` 为学习、研究及相关知识库。产品方向：OCS 光开关与 OFDR 设备组成检测系统，其上位机软件是 LGA50 自研上位机的后续版本（继承链 GM-IX G1 → LGA50 → 检测平台）；GM-IX-OCS 为 detection 内的 WPF 变体，`products/gmix-lx` 已于 2026-12-07 合并归档。

## 1. 三条规则

1. **正本唯一**：同一主题只有一个"现行正本"，其余要么是证据，要么是归档；副本不得与正本同名同版本号。
2. **契约分层**：L1 帧契约与 L2 记录/处理契约同放 `docs/contracts/`；两者是**层不同**，不是新旧关系。
3. **证据不改**：预研分析、测试报告、调研记录只追加勘误，不覆盖历史结论；结论变化时改正本，证据保留。

### 1.1 开发历史与目录对应

| 阶段 | 历史产物 | 当前承载目录 | 性质 |
|---|---|---|---|
| 0 | 昊衡 LGA-50 演示（未接硬件） | `research/demo-lga50/` | 行为基线，只读 |
| 1 | 演示分析后的试做上位机 | `research/platform/` | 预研，已冻结 |
| 2 | 映讯 HRAS 9000 接入 + GMIX 上位机（GM-IX G1） | `products/gmix/`（代码冻结）、`docs/archive/gmix-qt2144/`（证据）、`references/HRAS9000/`、`references/联讯/` | 产品第 1 代，**已退役（2026-11-17）** |
| 3 | 昊衡 LGA50 适配器 | `products/gmix/src/Gmix.Import/`、`devices/lga50/`、`docs/lga50/`、`references/lga50/` | 产品第 2 代 |
| 4 | OCS 1×8 + 8×8 DUT 检测平台 | `docs/detection/`、`products/detection/`、`products/gmix/src/Gmix.Ocs*`（骨架） | **产品主线** |
| 5 | GM-IX OFDR 接入核查 | `devices/yinxun2/`、`docs/detection/GM-IX_*`、`references/YinXun_2/` | **现行设备**：GM-IX（2026-11-17 确认；型号名专指本代） |
| 6 | GM-IX-LX 专用上位机（GM-IX OFDR） | `products/gmix-lx/`（归档）、`products/detection/`（正本） | 2026-11-23 从 `products/detection` fork；2026-12-07 全量合并回 detection，gmix-lx 降为只读归档 |
| 7 | GM-IX-GE 通用 DUT 单页上位机（GM-IX） | `products/gmix-ge/`、`docs/gmix-ge/` | 2026-11-26 从 GM-IX-LX 改写；2026-12-01 v1.1 增加 J1900 1920×1080 适配 |
| 8 | GM-IX-OCS 变体（通用曲线 + OCS 指标表 + PUF） | `products/detection/src/Detection.App.Ocs`、`docs/detection/ocs/` | 2026-12-07 合并进 detection，作为唯一产品主线的 WPF 变体 |
| 9 | GM-IX-CK 内部测试单页上位机（GM-IX） | `products/gmix-lx/src/GmixCk.App`、`docs/gmix-ck/` | 2026-12-07 定名 v0.9；内部测试专用，不属 detection 主线 |

目录角色：`products/` 放产品代码，`research/` 放预研与演示，`devices/` 放设备线抓包与实验工具，`references/` 放厂商资料，`docs/` 放治理文档。

## 2. 权威矩阵（按主题）

| 主题 | 正本 | 层级 / 状态 | 说明 |
|---|---|---|---|
| 跨设备 L1 帧 | [统一数据契约_v0.7.md](contracts/统一数据契约_v0.7.md) | L1，评审中未冻结 | `CurveScan`；条款编号 G/L/C/R/D/E |
| GM-IX 记录与处理 | [GM-IX_数据与处理规范_v1.0.md](contracts/GM-IX_数据与处理规范_v1.0.md) | L2，历史设备数据格式（只读，2026-11-17） | `scan.json` / `events.json` / `summary.json` / `calibration.json` / `group.json`；仅用于历史数据解析与追溯 |
| GM-IX 需求 | [GM-IX_上位机软件需求规格_SRS_v0.1.md](gmix/GM-IX_上位机软件需求规格_SRS_v0.1.md) | 历史设备线 GM-IX G1（冻结，2026-11-17 退役） | 功能、显示口径 DS、NFR；文首已标退役 |
| GM-IX 设计 | [GM-IX_上位机软件设计说明书_SDD_v0.1.md](gmix/GM-IX_上位机软件设计说明书_SDD_v0.1.md) | 历史设备线 GM-IX G1（冻结，2026-11-17 退役） | 进程/线程、模块、厂商边界；文首已标退役 |
| LGA50 设备协议 | [LGA50-D_远程控制协议分析.md](lga50/LGA50-D_远程控制协议分析.md) | 实测证据 | 厂商 PDF 在 `references/lga50/` |
| 预研平台需求 | [platform/SRS_OFDR_Platform_v0.9.md](platform/SRS_OFDR_Platform_v0.9.md) | 预研，冻结 | 未接硬件，不作产品基线 |
| 预研平台设计 | [platform/SDD_OFDR_Platform_v0.9.md](platform/SDD_OFDR_Platform_v0.9.md) | 预研，冻结 | `StandardScan` 保留预研形态 |
| 预研平台评审 | [platform/REVIEW_OFDR_Platform_v0.1.0.md](platform/REVIEW_OFDR_Platform_v0.1.0.md) | 预研，冻结 | 一期 v0.1.0 |
| CNN 评估 | [cnn/评估方案.md](cnn/评估方案.md) / [评估报告.md](cnn/评估报告.md) / [落地评估.md](cnn/落地评估.md) | 独立评估线 | 不改产品线，不改契约 |
| 跳线 PUF 数据集 | [jumper_puf/数据集构建与可行性评估_2026-11-18.md](../CNN/jumper_puf/数据集构建与可行性评估_2026-11-18.md) / [跳线身份方案 2026-11-30](../CNN/jumper_puf/数据集构建方案_跳线身份_2026-11-30.md) / [方法与数据 2026-12-01](../CNN/jumper_puf/可行性评估_方法与数据_2026-12-01.md) | 独立评估线 | 数据落 `devices/yinxun2/capture/`；只做指纹评估 |
| 跳线 PUF 研发计划 | [puf/PLAN_PUF_v0.1.md](puf/PLAN_PUF_v0.1.md) | 研究立项（Gate 0/1/2 已过，Gate 3 临时通过·硬件受限；L4/E2 FAIL、L5/E1 FAIL，v1 默认） | 需求 RS-PUF-001~008、阶段 0~4、Gate 0~4、TBD-PUF-01~08；临时通过不授权创建 `Detection.Puf` |
| 跳线 PUF 设计说明 | [puf/SDD_PUF_v0.1.md](puf/SDD_PUF_v0.1.md) | 研究设计稿 v0.6（不作产品基线） | 三态输出、ArcFace 候选扫参、端口不变性前提；产品化形态 C#；UPC 当前批次不可判别（R-PUF-12） |
| 跳线 PUF 判决与模板补充 | [puf/SDD_PUF_判决与模板补充_v0.1.md](puf/SDD_PUF_判决与模板补充_v0.1.md) | 研究设计稿 v0.1（SDD-PUF-003） | Du 2017 / Goki 2023 方法评估；E1~E4 离线实验；GM-IX-OCS 落地优先级与 TBD-PUF-12/13 |
| 跳线 PUF Gate 3 接口评审 | [puf/Gate3_接口契约评审清单_v0.1.md](puf/Gate3_接口契约评审清单_v0.1.md) | 评审清单 v0.8（临时通过；性能/回退测试已补；T-05/T-03 待关） | 冻结 raw patch 的窗口/模型/判决/集成接口；窗起点单样本敏感已登记；不授权建 `Detection.Puf` |
| 跳线 PUF MVP 验收 | [puf/MVP验收报告_v0.1.md](puf/MVP验收报告_v0.1.md) | 阶段 1 离线回放 v0.2（研究线） | 三态功能通过；跨天接受 90.8%、ID 0.998；APC 同类型未知 FMR@FNIR5% 0.78%；UPC 同类型不可判别；错接/重插未验证 |
| 培训与研究 | [Study/OFDR检测全流程培训_上位机开发者版.md](../Study/OFDR检测全流程培训_上位机开发者版.md) | 知识库 | 与契约冲突时以 `docs/contracts/` 为准 |
| 检测系统（OCS + OFDR） | [detection/README.md](detection/README.md) | 唯一产品主线：SRS v0.5 定稿、SDD v0.2 现行 | 设备 LGA50-D / GM-IX 双型；UI 为 `Detection.App` + `Detection.App.Ocs` 双变体 |
| OCS 变体需求（增量） | [detection/ocs/SRS_OCS变体_v0.1.md](detection/ocs/SRS_OCS变体_v0.1.md) | 现行（SRS-DET-002） | 只定义相对 SRS-DET-001 的差异；双页签、64 行指标表、PUF 三态 |
| OCS 变体设计（增量） | [detection/ocs/SDD_OCS变体_v0.1.md](detection/ocs/SDD_OCS变体_v0.1.md) | 现行（SDD-DET-002） | 装配、UI、数据流、线程、配置、PUF、验证；继承 SDD-DET-001 |
| GM-IX-CK 内部测试定位 | [gmix-ck/README.md](gmix-ck/README.md) | 内部测试专用（非产品主线） | 单页曲线 + OCS 通道 + IL-DUT/RL-DUT；不迁入 detection；发布 `releases/GM-IX-CK` |
| GM-IX-LX 设计（总册） | [gmix-lx/SDD_GM-IX-LX_v0.9.md](gmix-lx/SDD_GM-IX-LX_v0.9.md) | **历史参考（已合并归档）** | 正本改为 detection SRS v0.5 / SDD v0.2；本文保留追溯 |
| GM-IX-LX UI 设计（分册） | [gmix-lx/SDD_GM-IX-LX_UI_v0.1.md](gmix-lx/SDD_GM-IX-LX_UI_v0.1.md) | 历史参考（已合并归档） | WPF 迁移过程记录，不再作为正本 |
| GM-IX-LX UI 技术选型 | [gmix-lx/ADR-001_WPF与NET10.md](gmix-lx/ADR-001_WPF与NET10.md) | 历史参考（已接受） | net10 + WPF 选型依据；合并后技术栈沿用 |
| GM-IX-LX 合并决策 | [detection/ADR-002_合并GM-IX-LX与OCS变体.md](detection/ADR-002_合并GM-IX-LX与OCS变体.md) | 已接受（2026-12-07） | 唯一主线、命名、net10、PUF 暂居位置、gmix-lx 归档 |
| GM-IX-GE 通用 DUT 单页上位机 | [gmix-ge/README.md](gmix-ge/README.md) / [products/gmix-ge/README.md](../products/gmix-ge/README.md) | 现行产品分支（v1.1，2026-12-01） | 单页距离域曲线，设计画布按主屏比例自适应（Surface Go 2 1200×800 / J1900 1600×900）；移除 OCS 与指标表 |
| GM-IX-LX 迁移计划 | [gmix-lx/迁移清单_WPF_NET10.md](gmix-lx/迁移清单_WPF_NET10.md) | 草案（评审修订稿，待复审） | 阶段 0~5、任务编号 M-0x~M-5x、文件映射、验证与回退；命令需在 `products/gmix-lx` 下执行 |
| GM-IX 设备接入 | [硬件与 SDK 接入核查](detection/GM-IX_硬件与SDK接入核查_2026-11-16.md) / [测试报告](detection/GM-IX_测试报告_2026-11-16.md) / [双机对比报告](detection/OFDR双机对比报告_2026-11-16.md) / [基线校正方案](detection/GM-IX_基线校正方案_2026-11-17.md) | 现行设备（GM-IX）实测证据 | 8 峰口径已在 LGA50 产线 DUT 上验证，GM-IX 待同光路复测；绝对 dB 参考面未确认 |
| GM-IX 通讯与数据 | [通讯与数据分析](detection/GM-IX_通讯与数据分析_2026-11-17.md) | 实测证据（汇总，非正本） | UDP 10086 + `ocs_measurement.dll`；无 int16 原始数据；数值口径以核查/测试报告为准 |

## 3. 文档清单（按目录）

### 3.1 `docs/contracts/` — 契约正本

| 文件 | 性质 |
|---|---|
| `统一数据契约_v0.7.md` | L1 帧契约（评审中，未冻结） |
| `GM-IX_数据与处理规范_v1.0.md` | L2 记录与处理契约（ICD v1.0） |

### 3.2 `docs/gmix/` — 历史设备线 GM-IX G1（已退役，2026-11-17）

| 文件 | 性质 |
|---|---|
| `GM-IX_上位机软件需求规格_SRS_v0.1.md` | 历史基线：需求与验收（文首已标退役） |
| `GM-IX_上位机软件设计说明书_SDD_v0.1.md` | 历史基线：设计与实施状态（文首已标退役） |

该设备线的四份实测证据已移入 `docs/archive/gmix-qt2144/`（见 §3.9）；代码侧可执行证据仍在 `products/gmix/investigations/signal-drift/`（脚本、原始数据、报告），不入库。

### 3.3 `docs/lga50/` — 第二设备线

| 文件 | 性质 |
|---|---|
| `LGA50-D_远程控制协议分析.md` | 正本：该设备协议与实测口径 |

抓包与工具仍在 `devices/lga50/capture/`、`devices/lga50/tools/`；厂商 PDF 已归 `references/lga50/`。

### 3.4 `docs/detection/` — 检测系统（OCS + OFDR）

| 文件 | 性质 |
|---|---|
| `README.md` | 骨架：系统边界、检测流程、文档规划、已知事实、TBD-D01~D16 与 TBD-O01~O10 状态 |
| `SRS_检测平台_v0.5.md` | 定稿（SRS-DET-001）：范围、双设备、64 路径、测量口径、OCS 变体、PUF 实验性、批次状态机、验收用例、TBD |
| `SDD_检测平台_v0.2.md` | 现行设计基线（SDD-DET-001）：六工程布局、单进程模型、模块设计、批次状态机与恢复、`detection.json`、错误模型、测试策略 |
| `ADR-002_合并GM-IX-LX与OCS变体.md` | 已接受：detection 唯一主线、命名、net10、PUF 暂居 Core、gmix-lx 归档 |
| `ocs/SRS_OCS变体_v0.1.md` | 现行（SRS-DET-002）：OCS 变体增量需求 |
| `ocs/SDD_OCS变体_v0.1.md` | 现行（SDD-DET-002）：OCS 变体增量设计 |
| `ADR-001_System.IO.Ports.md` | 已接受：Vendor 层引入微软官方串口包的理由与约束 |
| `OCS_控制协议分析.md` | 正本：1×8 / 8×8 协议提取 + 2026-11-11 实机核对、实现约束、TBD-O01~O10 状态 |
| `OCS_协议实测报告_2026-11-11.md` | 证据：真机时序、错误码、唯一性、状态还原、未覆盖项 |
| `OCS_光口映射表.md` | 登记：面板丝印映射、级联接线表、待光学验证项（TBD-O08） |
| `LGA50_采集实测_D10.md` | 证据：扫描触发序列、帧边界、就绪判据、完成判定与超时归属（TBD-D10） |
| `基线数据收集方案.md` | 方案：TBD-D05a/D05b 的采集、统计、参考范围与峰窗口规则；不含数值 |
| `GM-IX_硬件与SDK接入核查_2026-11-16.md` | 证据：设备地址/网络、SDK 接口、轴与数据形态、TBD-Y01~Y08 |
| `GM-IX_测试报告_2026-11-16.md` | 证据：轴/峰、重复性、无 DUT 基线、8 峰口径（测试光纤不成立、产线 DUT 成立） |
| `GM-IX_通讯与数据分析_2026-11-17.md` | 证据：该设备通讯方式、数据形态、原始数据可得性、分析口径与双链路差异 |
| `GM-IX_基线校正方案_2026-11-17.md` | 方案：帧内基线斜率校正的目标、算法、代码落点、验证判据与风险 |
| `8峰判定对齐Demo与电平偏移参数_v0.1.md` | 口径正本：8 峰绝对阈值 −77.5、50/250 行、电平偏移注入点与实施状态（两上位机共用） |

SRS v0.5 定稿、SDD v0.2 现行；通道编排细节归 SDD §4，接线核验与基线细化设计随实现补充。OCS 协议已完成 2026-11-11 实机核对，结论见实测报告；基线数值待 golden DUT 数据集评审。工程骨架按 SDD §1.3 迁移后，统一承载于 `products/detection`。厂商协议文档在 `references/ocs/`，夹具在 `tests/fixtures/ocs/`，实测工具在 `devices/ocs/tools/`。

### 3.4.1 `docs/gmix-lx/` — GM-IX-LX（已合并归档）

> 2026-12-07 起，`products/gmix-lx` 全量合并进 `products/detection`；本节文档降为历史参考，不再作为需求或设计正本。正本见 §3.4 与 §2 的 detection 条目。

| 文件 | 性质 |
|---|---|
| `SDD_GM-IX-LX_v0.9.md` | 历史参考：合并前 v0.9 全软件设计 |
| `SDD_GM-IX-LX_UI_v0.1.md` | 历史参考：UI 结构与 WPF 迁移映射 |
| `基线_UI_2026-11-23.md` | 历史证据：WinForms 截图与曲线渲染性能 |
| `ADR-001_WPF与NET10.md` | 已接受：App 层迁移到 WPF + .NET 10 的决策 |
| `迁移清单_WPF_NET10.md` | 历史草案：迁移阶段与任务编号 |

### 3.4.2 `docs/gmix-ge/` — GM-IX-GE 通用 DUT 单页上位机（现行产品分支）

| 文件 | 性质 |
|---|---|
| `README.md` | 正本：定位与范围、单页 UI 设计、口径、验证与 TBD-GE-01~04；运行主机与画布适配 |

构建、测试与发布命令见 [products/gmix-ge/README.md](../../products/gmix-ge/README.md)。

### 3.4.3 `docs/gmix-ck/` — GM-IX-CK 内部测试单页上位机（非产品主线）

| 文件 | 性质 |
|---|---|
| `README.md` | 正本：GM-IX-CK v0.9 定位、与 GM-IX-OCS 的关系、承载边界、功能范围、口径与内部发布方式 |
| `ADR-001_UI配色方案.md` | 草案：6 套主题、语义色拆分、HighlightBrush、切换入口与验证方式 |

构建与内部发布命令见该 README；代码位于 `products/gmix-lx/src/GmixCk.App`，不进入 detection 主线与 CI。

### 3.5 `docs/platform/` — 预研平台（冻结）

| 文件 | 性质 |
|---|---|
| `SRS_OFDR_Platform_v0.9.md` | 正本：预研需求 |
| `SDD_OFDR_Platform_v0.9.md` | 正本：预研设计 + 一期实施记录 |
| `REVIEW_OFDR_Platform_v0.1.0.md` | 正本：一期评审摘要 |

### 3.6 `docs/evidence/` — 预研取证（非治理）

| 文件 | 性质 |
|---|---|
| `QT2144_qt_acq_反推说明书.md` | 证据：采集 SDK 反推 |
| `GM-IX-G1_QT2144_SDK接入说明书.md` | 证据：接入设计与调用示例 |
| `HRAS9000_上位机与QT2144_SDK_核实报告.md` | 证据：厂商上位机与 SDK 同一性核实 |

### 3.7 `docs/cnn/` — 研究分支

| 文件 | 性质 |
|---|---|
| `评估方案.md` | 正本：任务定义与实验矩阵 |
| `评估报告.md` | 正本：评估结论 |
| `落地评估.md` | 正本：落地架构、阈值与阶段路线 |

### 3.8 `docs/assets/` — 项目自有资产

| 文件 | 说明 |
|---|---|
| `ofdr_platform.png` | 四层架构图（原在 `references/`） |
| `光脉OFDR演示系统.pptx` | 项目演示稿（原在 `references/`） |
| `OFDR平台软件设计总结_一期_7页.pptx` | 一期设计总结 |
| `gmix/厂商UI截图.jpg`、`gmix/厂商UI截图_N4.jpg`、`gmix/校准值.jpg` | GM-IX 实机证据截图（原散落在 GM-IX 根目录） |
| `ocs/` | OCS 光开关（1×8 / 8×8）实物照片（厂商协议文档在 `references/ocs/`） |

### 3.9 `docs/archive/gmix/` — 历史版本（只读）

| 文件 | 说明 |
|---|---|
| `上位机数据Schema_v0.1.md` | 旧 Schema（版本倒挂已修正，移入归档） |
| `上位机数据Schema_v0.2.md` | 被 ICD v1.0 取代 |
| `数据处理契约_v0.1.md` | Part B 已并入 ICD v1.0 |

### 3.9.1 `docs/archive/gmix-qt2144/` — 已退役设备线证据（只读）

| 文件 | 说明 |
|---|---|
| `测试报告.md` | 实机接入主报告（千兆网 QT2144 链路） |
| `测试报告_1000M.md` | 千兆链路补测章节 |
| `GM-IX_三级数据处理链路数据报告.md` | 三级链路（`qt_acq` → `ofdr` → `detect`）实测 |
| `上位机数据协议调研与讨论.md` | 协议选型过程记录 |

### 3.10 `Study/` — 学习、研究及相关知识库

| 文件 | 性质 |
|---|---|
| `OFDR检测全流程培训_上位机开发者版.md` | 正本：从光到文件的全流程培训 |
| `GM-IX_数据与处理规范_v1.0.md` | 学习用历史快照，**非正本**（见 §4） |

## 4. 过期与重复清单

| 文件 | 判定 | 处理 |
|---|---|---|
| `Study/GM-IX_数据与处理规范_v1.0.md` | 过期快照：867 行，缺 11-06 新增的 `ps_db`、`zeroPeak`、`distScale=0.9502` 等段落；SHA 与正本不同 | 保留在知识库并标注"过期快照"；正本见 `docs/contracts/` |
| `docs/archive/gmix-qt2144/测试报告.md` + `测试报告_1000M.md` | 主报告 + 补测章节，非重复 | 已随设备线退役归档，只读；先读主报告再读补测 |
| `docs/archive/gmix-qt2144/上位机数据协议调研与讨论.md` | 过程记录，非正本 | 已归档，只读 |
| `docs/archive/gmix/*`、`docs/archive/gmix-qt2144/*` | 历史版本与退役证据 | 只读，不作为实现依据 |
| `tests/fixtures/lga50/heng_capture_head.txt` | 已使用并入库 | P2 已统一到 `tests/fixtures/{platform,gmix,lga50}/` |

## 5. 数据资产（不进 git，清单见 [data-assets.md](data-assets.md)）

| 数据 | 位置 | 当前状态 |
|---|---|---|
| LGA50 抓包 | `devices/lga50/capture/`（约 101 MB） | 未入库 |
| GM-IX 实机结果 | `products/gmix/results/` | 被 `.gitignore` 忽略 |
| GM-IX 运行时 | `products/gmix/runtime/` | 被 `.gitignore` 忽略 |
| 漂移验证原始帧 | `products/gmix/investigations/signal-drift/raw*` | 被 `.gitignore` 忽略 |
| OCS 串口实测日志 | `devices/ocs/capture/` | 被 `.gitignore` 忽略 |
| GM-IX 无 DUT 基线 | `devices/yinxun2/capture/` | 被 `.gitignore` 忽略 |
| CNN 派生数据 | `CNN/data/`、`CNN/runs/` | 被 `.gitignore` 忽略 |

**已建立**：[data-assets.md](data-assets.md) 记录 LGA50 抓包、GM-IX 结果、漂移数据与 OCS 串口实测日志的字节数、SHA256 和采集参数；干净克隆可验证什么、不能复现什么，见该文 §8。

## 6. 新增内容放哪

| 内容 | 放置位置 |
|---|---|
| L1 / L2 契约 | `docs/contracts/` |
| 产品需求、设计、测试报告 | `docs/detection/`（现行主线）；历史 GM-IX 的需求/设计留在 `docs/gmix/`，不再新增 |
| GM-IX-OCS 变体的需求、设计、发布文档 | `docs/detection/ocs/`；增量文档必须声明继承 SRS-DET-001 / SDD-DET-001 |
| GM-IX-LX 历史文档 | 保留在 `docs/gmix-lx/`，只读；不再新增，正本归 `docs/detection/` |
| GM-IX-GE 通用 DUT 单页上位机的设计、发布文档 | `docs/gmix-ge/`；构建/测试/发布命令见 `products/gmix-ge/README.md` |
| GM-IX-CK 内部测试单页上位机的定位与变更 | `docs/gmix-ck/`；不写产品级 SRS/SDD，构建/发布见该目录 README |
| 检测系统需求、设计、基线管理设计 | `docs/detection/` |
| 预研平台文档 | `docs/platform/` |
| 预研取证、SDK 分析 | `docs/evidence/` |
| CNN 评估 | `docs/cnn/` |
| 学习、研究、专题笔记、培训 | `Study/` |
| 厂商二进制、手册 | `references/`（禁止复制进源码树） |
| 项目自有图、演示稿 | `docs/assets/` |
| 历史版本 | `docs/archive/<线>/` |
| 已退役设备线证据 | `docs/archive/gmix-qt2144/` |
| 过程证据与探针 | 对应线的 `investigations/`，结论回写正本 |

## 7. 已解决与仍待处理

**已解决（2026-11-10，含 2026-11-25 补充）**
1. 物理收口：原 `GM-IX/docs`、`LGA50/docs`、`CNN/docs` 已并入 `docs/`；`docs/` 根不再混放厂商 SDK 取证。
2. 版本倒挂：`上位机数据Schema_v0.1.md` 与 v0.2 一并移入 `docs/archive/gmix/`。
3. 参考目录：LGA50 厂商 PDF 已归 `references/lga50/`；项目自有图与 PPT 已移出 `references/`。
4. `Study/` 定位为学习、研究及相关知识库，不并入治理文档根。
5. 夹具统一到 `tests/fixtures/{platform,gmix,lga50,ocs}/`，代码与文档路径已同步。
6. 数据资产清单已建立：[data-assets.md](data-assets.md)。
7. CI 已覆盖 GM-IX 构建、`Gmix.Tests`、预研平台验证与 L1 契约检查。
8. `.trae/rules` 已按"products/gmix 产品主线 / research/platform 预研"重写。
9. `devices/lga50/README.md` 入口已建立，指向契约、协议分析与数据清单。
10. `add-scan-source` 技能已补产品线归口（`Gmix.Acquirer`/`Gmix.Import`），与规则 30 对齐。
11. GM-IX-LX v0.9 设计总册已建立（`docs/gmix-lx/SDD_GM-IX-LX_v0.9.md`，SDD-LX-001）；原 UI SDD 降为分册 SDD-LX-001-A（2026-11-25）。
12. 8 峰判定对齐与电平偏移文档已从会话临时区归入 `docs/detection/8峰判定对齐Demo与电平偏移参数_v0.1.md`（2026-11-25）。

**仍待处理**
1. `SourceType` 取值：L1 契约只有 `Lianxun | HengLga50`；预研 SDD 仍为三值含 `Replay`。预研字段不得回流产品。
2. `devices/lga50/capture/` 与 `products/gmix/results/` 的原始数据按体积与版权边界不入库，只保留哈希清单；CNN 复现需先恢复数据。
