# 检测平台上位机 SDD v0.2

> **文档编号**：SDD-DET-001
> **版本**：v0.2（现行设计基线，合并 GM-IX-LX / GM-IX-OCS）
> **日期**：2026-12-07
> **对应需求**：[SRS_检测平台_v0.5.md](SRS_检测平台_v0.5.md)（定稿）
> **关联文档**：[ADR-002 合并 GM-IX-LX 与 OCS 变体](ADR-002_合并GM-IX-LX与OCS变体.md)、[OCS 控制协议分析](OCS_控制协议分析.md)、[L1 统一数据契约](../contracts/统一数据契约_v0.7.md)、[L2 GM-IX 数据与处理规范](../contracts/GM-IX_数据与处理规范_v1.0.md)
> **待关闭输入**：[docs/detection/README.md §5.1](README.md) 的 SDD-P2-1~7
> **并行事项**：OCS 协议实测已完成首轮（2026-11-11，TBD-O01/O02/O04/O05/O09 关闭）；基线数值仍待 golden DUT 数据（TBD-D05a/b）。见 [实测报告](OCS_协议实测报告_2026-11-11.md) 与 [基线数据收集方案](基线数据收集方案.md)。

## 1. 架构总览

### 1.1 解决方案布局（落地 D07）

```text
products/detection/
├─ Detection.sln
├─ config/
│  ├─ yinxun2_reference_calibration.json   # GM-IX 参考标定
│  ├─ config.txt                            # 设备全局默认参数
│  ├─ puf_apc_raw_v1.json                   # PUF raw patch 模型（实验性，默认）
│  └─ puf_apc_v1.json                       # PUF CNN 回退模型（实验性）
├─ src/
│  ├─ Detection.Core/           # 纯域模型，只依赖 BCL
│  ├─ Detection.Vendor/         # OCS 串口协议 + LGA50-D / GM-IX 接入（厂商归口）
│  ├─ Detection.Orchestration/  # 批次状态机、路径编排、组流水线、指标表
│  ├─ Detection.App/            # WinForms UI（LGA50 / 跳线维护）
│  ├─ Detection.App.Ocs/        # WPF UI 变体（GM-IX 通用曲线 + OCS 指标表 + PUF）
│  └─ Detection.Tests/          # 单元与契约测试
└─ README.md
```

现有 `products/gmix/src/Gmix.OcsVerify`、`Gmix.OcsCheck`、`Gmix.OcsCheck.App` 为占位骨架，按 §1.3 迁移表并入后删除，不在 `Gmix.sln` 留残。

### 1.2 依赖方向（不可逆）

```text
Detection.Core        → BCL
Detection.Vendor      → Detection.Core
Detection.Orchestration → Detection.Core + Detection.Vendor + Gmix.Core
Detection.App         → Detection.Core + Detection.Orchestration
Detection.App.Ocs     → Detection.Core + Detection.Orchestration
Detection.Tests       → 全部
```

约束：

- `Detection.App` / `Detection.App.Ocs` **不得引用** `Detection.Vendor`、`Gmix.Vendor`（NFR-006）。
- 厂商类型、`SerialPort` 字节操作、协议字符串只允许出现在 `Detection.Vendor`。
- GM-IX 通过 `Detection.Vendor` 的 `YinXun2*` 接入，LGA50-D 通过 `OfdrClient` 接入；两者统一由 `Detection.Orchestration` 的曲线源适配，不引用 `Gmix.Vendor`。
- 复用 `Gmix.Core` 的 `GroupStore` / `GroupAssembler` / `MetricsAggregator` / `SchemaModels` / `SchemaValidator` / `JsonAndFileStore`；检测层不复制这些实现（FR-095、§4.5.2）。

### 1.3 骨架迁移表

| 现有工程 | 内容 | 迁移目标 |
|---|---|---|
| `Gmix.OcsVerify/Domain.cs` | 核验域纯逻辑 | `Detection.Core`（并入域模型） |
| `Gmix.OcsCheck/Program.cs` | 编排进程骨架 | `Detection.Orchestration` |
| `Gmix.OcsCheck.App/Program.cs` | UI 骨架 | `Detection.App` |
| `Gmix.OcsCheck.App` 的图标资源 | 嵌入资源 | `Detection.App` 同名嵌入 |

迁移在实现阶段执行（本文档定稿后）；迁移提交单独一个 `refactor(detection)`，不与功能混提。

## 2. 进程与线程模型

### 2.1 单进程模型

检测平台采用**单进程**（WinForms UI + 后台编排线程），与 GMIX 的"采集进程 + 编排进程"双进程文件边界不同。理由：

- GMIX 双进程的动机是采集进程可强杀、与 UI 隔离崩溃域；检测平台的单路径耗时短（秒级），串口设备无 GMIX 的 `seg_count >= 2` 挂起风险。
- L2 的 staging/`.ready`/原子提交机制在**进程内**依然完整使用（§5.2），进程模型不影响数据完整性。

若后续实机发现 LGA50-D 采集驱动有崩溃风险（TBD-D10 实测结论），再把采集拆为子进程——接口边界已在 Vendor 层预留。

### 2.2 线程划分

| 线程 | 职责 | 纪律 |
|---|---|---|
| UI 线程 | 界面、状态展示、操作入口 | 不做串口/文件 IO（NFR-012）；通过 `SynchronizationContext` 收编排事件 |
| 编排线程（1） | 批次状态机主循环：路径遍历、切换→稳定→扫描→组提交 | 全批次唯一写者；对 UI 只发事件，不共享可变状态 |
| 串口 IO（每设备 1） | OCS 命令收发、定界读包 | 命令串行化：同一串口一次只有一条在途命令（FR-028）；队列满策略为阻塞（命令速率天然低于容量） |
| IO 线程池 | `detection.json` 写入、CSV 导出、日志 | `detection.json` 只由编排线程触发写入 |

### 2.3 串口独占与重连

- 打开串口时以独占模式持有；第二实例/外部程序占用即报传输类错误（FR-007/028，单实例见 §9.2）。
- 断连检测：写失败或读超时 → 关闭句柄 → 进入 `DeviceDisconnected` 状态 → UI 提示重连 → 重连成功后**强制重新查询 OCS 状态**（FR-005），并以查询结果为准继续，不信任内存缓存。

## 3. 模块设计

### 3.1 Detection.Core（纯域）

| 类型 | 职责 |
|---|---|
| `PathPlan` / `PathPlanEntry` | 64 条路径定义（`pathId`、`in`/`out`、1×8 路由、期望端口、N）；计划校验（FR-012） |
| `BatchState` / `PathState` / `Connectivity` / `AttentionFlag` / `ErrorClass` | 枚举（值域同 SRS §4.5.1/§4.6/§4.8/§4.14） |
| `DetectionBatch` / `PathResult` | `detection.json` 的内存模型（字段一一对应 SRS §6.2） |
| `BatchSummaryCalculator` | 汇总口径（`completed + measurementFailed + notAttempted = 64`，FR-070/074） |
| `FlagEvaluator` | 由 `connectivity` + `ilDb`/`rlDb` + 基线参考 + 峰证据 + 组完成状态（`validCount < averageCount` → `avg_incomplete`）派生 `flags[]`（FR-051）；无基线时跳过 `out_of_reference`（FR-063） |
| `BaselineCatalog` | `baseline.json` 的加载、校验、版本追加、按 `applicable` 匹配（FR-060~062） |
| `ConfigSnapshot`（检测侧） | 进 `configHash` 的字段集合与哈希计算（SRS §6.3） |

不读文件、不碰 UI、不做 IO；文件访问经 `JsonAndFileStore`（Gmix.Core）由 Orchestration 注入。

### 3.2 Detection.Vendor（厂商归口）

| 类型 | 职责 |
|---|---|
| `IOcsTransport` | 串口抽象（`Open/Close/Write/ReadFrame`）；Mock 与真实实现共此接口 |
| `OcsSerialTransport` | 真实串口：按设备配置（1×8 = 9600、8×8 = 115200，8N1，`Handshake=None`）；按 `<...>` 严格定界读包（不接受内部空格、`?`、半帧）；超时 300 ms（8×8 整矩阵 500 ms）。见 [实测报告 §10](OCS_协议实测报告_2026-11-11.md) |
| `Ocs1x8Client` / `Ocs8x8Client` | 命令封装：`IDN?`/`SN?`/`RST`/`SETSW`/`QURSW`；发送前参数校验（**单路与整矩阵都校验非 0 输出唯一**；实测设备仅整矩阵强制，FR-025）；错误映射（§6） |
| `Lga50ScanSource` | LGA50-D 扫描触发与曲线接收；**语义待 TBD-D10**，先落接口与回放实现 |
| `OcsProtocolConstants` | 协议常量唯一来源（帧定界符、各设备波特率、命令字、`Handshake=None`）；**超时与重试不在此文件**——它们是配置项，默认值来自实测（§8.1）；其他文件不得出现协议字节/字符串字面量（规则 30） |
| `YinXun2NativeSdk` / `YinXun2Client` | GM-IX OCS SDK（`ocs_measurement.dll`）适配：`NativeLibrary` 加载 + 导出绑定（原生入口名与结构体只在此目录）、`open → setRoi → acquire_v4 → release → close` 成对释放、`n>1` 时只取 `spectrum_average_ready` 帧（n 为**非重叠分组**：每 n 次扫频在功率域平均后输出 1 帧）、rc → `ErrorClass` 映射。结构体按 `ocs_measurement.h` 默认对齐（`OcsResult` 56 / `OcsPeakResult` 48 / `OcsResultV4` 88 字节），测试用 `Marshal` 尺寸与偏移锁 ABI |
| `YinXun2ProtocolConstants` | GM-IX 常量唯一来源：DLL 与 `acquisition/bin` 布局、160000 点 / 425.836 µm / 68.133389 m、返回码与 `loss_status`；**就绪超时不在此文件**（调用方注入） |

错误分类在 Vendor 出口完成：`TransportError` / `ProtocolError` / `DeviceError`（对应 SRS §4.14 前三类）。

### 3.3 Detection.Orchestration（编排）

| 类型 | 职责 |
|---|---|
| `BatchRunner` | 批次状态机（§4）；对 UI 暴露事件 `PathStarted/PathCompleted/BatchStateChanged/Progress` |
| `PathExecutor` | 单路径流水线：切 1×8 → 切 8×8 → 回读 → 稳定等待 → N 次扫描 → 组提交 → `detection.json` 更新 |
| `GroupPipeline` | 组装与提交：staging 写入、`.ready` 交接、`GroupStore.Commit`；复用 `Gmix.Core.GroupStore`，`DataRoot = 批次目录`（B1） |
| `MetricsReader` | 从组内 `AVG/summary.json`（N=1 时 `R001/summary.json`）读 `totalIlDb`/`totalRlDb`，连同 `metricSource` 写入 `PathResult`（不重算） |
| `RecoveryService` | 批次恢复（§4.3） |
| `RetentionService` | 批次级清理（§5.5） |
| `DetectionStore` | `detection.json` 与 `index.csv` 的读写（§5.3） |
| `YinXun2PathMeasurer` | GM-IX 单路管线：`YinXun2Measurement` → 原生轴（160000 点 / 425.836 µm）屏蔽内部段 → `Lga50Metrics` → 按标定翻译到参考系；**不重采样**（契约 L-01/L-04）。阈值余量按 dB 斜率折算：参考系 M → 原生 α×M（30 dB → 29.96 dB） |
| `IPathMetricsMapper` / `YinXun2MetricsMapper` | 跨设备口径翻译：距离按轴传递换回参考系（`ToLga50Distance`）、IL 按 dB 斜率换回参考系尺度；RL 保持设备内部参考的相对量（beta 随会话漂移，TBD-Y11）。**斜率 α=0.9985±0.0051，2026-11-17 用 FVA-3150 已知衰减扫描验证（TBD-Y12 已闭合）；IL 不再放大 6.2%，但绝对零点仍需直通基线** |
| `YinXun2CurvePreparation` | GM-IX 计算前处理：把参考系 `mask_before_lga50_m` 换算成原生距离，之前的点置为后段中位电平，避免内部反射被当成第 9 峰；再叠加设备级 `LevelOffsetDb`（厂商 OCS_test 的 `rl_offset_db` 默认 −90.0 dB；显示/频谱平移，仅影响曲线与 RL，不影响 IL） |
| `ILga50CurveSource` | 指标表曲线源抽象：`Begin` / `TryNextCurve` / `End`；各设备交出自己的曲线与步距（轴由接入端给出，禁止插值），指标表不感知设备 |
| `OfdrCurveSource` | LGA50 实现：`STOP → 排空 → START → 收帧 → 解析`，帧长不符重试 3 次；一批只进一次 RAW 模式（原 `MetricTableRunner` 内逻辑原样搬移） |
| `YinXun2CurveSource` | GM-IX 实现：取一帧 ready → 原生轴屏蔽内部段后直接交给指标表，不插值、不改步距 |
| `MetricTableRunner` | 64 路表：逐路切 1×8 / 8×8 → 稳定 → 取一条曲线 → 11 列（按曲线源的 `MetersPerRow` 把米换算成该设备的行号）；测量类错误只废本行，设备类中止整批；可选 `IPathMetricsMapper` 在算完后翻译口径 |
| `Lga50Station` / `YinXun2Station` | 台架装配：打开设备（TCP 或 SDK 会话）与两台 OCS，注入对应曲线源与判据参数 |

### 3.4 Detection.App（UI）

| 视图 | 内容 |
|---|---|
| 主窗口 | 设备面板（三设备连接状态）、批次控制（开始/暂停/中止/重测）、进度条 |
| 指标表主界面（MVP 已实现） | **默认设备 `GM-IX`**（可切 `LGA50-D`）；连接参数（IP 或 SDK 目录、两台 OCS 串口、采样次数）；GM-IX 专属行：m/n（默认 m=1、**n=4**）；厂商 ROI 与曲线缺省视窗**由 A/D 锚点经标定派生**（参考系 4.440/10.601 m → 原生约 5.372/11.316 m），界面不再单列 ROI 与 SDK 目录（SDK 固定在仓库 `references/YinXun_2/customer`）；判据行：A/D 位置（参考系，米）、行→米系数（GM-IX 模式隐藏，由标定派生并恢复 LGA50 原值）、阈值余量（GM-IX 默认 22 dB，切回 LGA50 恢复用户原值）；64 行 × 11 列表格，双击行查看距离域曲线（**横轴为参考系**：GM-IX 从设备连出口起算，x = (i×原生步距 − AxisBM)/AxisA；纵轴仍为设备原生 dB；峰标记按本设备行数，**缺省视窗取 A/D 锚点**）。GM-IX 完成后状态栏提示"RL 为设备内部参考，不与 LGA50 同刻度"；导出文件名按设备前缀区分 |
| 矩阵视图 | 8×8 单元格：连通性缩写 + IL 值 + 角标（颜色图例按 SRS §4.6 呈现要求） |
| 详情面板 | 选中路径全字段：指标、证据、flags 及触发原因、OCS 状态、标定状态、组/scanId、耗时、重试、备注 |
| 批次历史 | 列出 `DETECTION_DATA` 下批次，可打开（FR-106） |
| 基线管理 | 导入、版本列表、匹配状态（无编辑功能，FR-065） |

操作护栏：中止/重测/复位/清理二次确认（FR-080）；运行中配置锁定（FR-118）。字符串集中资源文件（NFR-013）。

**操作员与工位**：批次启动对话框输入（非配置文件持久项），写入批次元数据（FR-079）；人工备注与关注标记自动继承该身份（FR-054）。

### 3.5 跳线台账维护（2026-11-13，对应 SRS §4.15）

**模型**：跳线是工件，端口是工位。

| 类型 | 职责 |
|---|---|
| `JumperRecord` | 一根已注册跳线：`Id`（`J-` + 六位注册日期 `yyMMdd` + 两位当日序号，如 `J-26111301`；序号按日重编）、可选备注、`Samples[]`；`Similarity(向量, MaxShift)` 取与该跳线全部模板的最大平移搜索余弦 |
| `JumperSample` | 一次提取的模板：锚点远端位置、帧数、分半重复性、float32 向量 |
| `JumperBinding` | 台账：`Registry`（跳线库，只增不删）+ `Installation[1..8]`（工况表）；`Register/AppendSample/Install/NextId` |
| `JumperFingerprint` | 纯函数：锚点定位、段提取与归一化、`ShiftedCosine`（平移搜索余弦）、阈值推导、`Compare`（全局一对一分配 + 逐口判定） |
| `JumperMaintenanceRunner` | 单口或 8 口采集；`CaptureBinding` 用于整套建库，`MeasurePort` 用于部分更换，`Check` 复用台账参数快照；`CaptureRaw` 只切光路收原始帧落盘（开发采集，不碰台账） |
| `JumperBindingStore` | 台账文件 v2（`jumper` / `sample` / `port` 三类行）；v1 明确拒绝 |
| `JumperCheckReport` | 检查诊断导出（逐口数值 + 实测向量） |

**界面分区**（SRS FR-132）：

| 区 | 内容 | 约束 |
|---|---|---|
| 用户区 | 注册范围（全部 / OUT1~8）、备注、判定阈值、「检查」「注册」「载入台账」「导出检查」 | 不暴露特征参数；注册范围=全部时新建台账并二次确认 |
| 开发区 | 原始帧保存目录、输入通道、每口帧数、「输入轮询（8×8=64 路）」勾选、「采集原始帧」、特征参数（仅新建台账时生效） | 原始采集不读写台账、不做特征提取；每次采集新建 `capture_yyyyMMdd_HHmmss` 子目录，路径命名 `inXX_outYY` |

**判定**（SRS FR-134）：相似度矩阵为「实测口 × 库中跳线」，按相似度降序做全局一对一分配（每口一根、每根只给一口），再逐口归类：

```text
本口未登记 + 无可靠匹配  → Missing（未登记）
本口未登记 + 有可靠匹配  → Mismatch（装的是 J-x，应在 OUTk）
识别为本口登记的那根      → Match
识别为库里另一根          → Mismatch（互换时填 SwapWith）
与全库都不像              → Unregistered（新工件）
全库都不像且重复性极低    → Uncertain（采集不可信）
```

**打分口径**（SRS FR-139）：`ShiftedCosine(a, b, MaxShift)` 在 ±`MaxShift` 点内平移，对重叠段各自去均值后求余弦并取最大值；`MaxShift = 0` 退化为普通余弦。平移吃的是两次采集锚点的残余错位（段长 0.9 m 重采样到 2048 点，每点约 0.44 mm，±2 点约 ±0.9 mm）。分半重复性、阈值推导、`Similarity` 一律走同一函数，否则阈值与打分不在同一口径。`MaxShift` 默认 2，写入台账 `maxShift` 行随成果落盘。

基准数据集 `capture_20261113_120431`（库 = IN1，探针 = IN2~IN8）实测：固定对齐 rank-1 43/56（排除光路异常 OUT1/OUT5 为 39/42），±2 平移 49/56（42/42）；同源最低相似度 0.06 → 0.19，异源最高不变（0.075）。

**帧数**（`Frames` 默认 8）：`capture_20261113_140445` 实测，同一路线前 m 帧平均对后 m 帧平均，64 条路径的同源相似度中位为 m=1 时 0.243、m=2 时 0.397、m=4 时 0.551，最低值为 0.041 / 0.162 / 0.368；继续翻倍边际递减，故取 8 兼顾耗时（采集时间与帧数成正比）。

**阈值标定**（`capture_20261113_142707`，全部 OUT 拔插一次且 OUT5/OUT6 互换，8 帧模板 × 8 帧探针）实测三个互不重叠的区间：异源 ≤0.08、换到别的口 0.28~0.33、同口重插 0.53~0.73。注意这里的「异源」把换口对排除在外，但身份比对时互换的两根线就是负样本；按全部 56 个异口对计算，全带余弦的真实安全窗是 [0.31, 0.53]，`MinSimilarity` 只能取约 0.42。启用下条「去慢变」后，换口降到 0.14~0.17、同口下限 0.489，安全窗 [0.169, 0.489]，`MinSimilarity` 取 0.30。现场 `AdviseThresholds` 推导值应落在同一量级，偏离过大须回查光路。

**去慢变**（`DetrendWindow` 默认 4，SRS FR-142）：提取时先减去 4 点居中滑动平均（边界复制），再去做均值与单位方差；窗长约 1.6 mm，只压制低频、保留细纹波。依据：换口那 0.31 不是两根线静态相像——同一会话内（#3 前 4 帧 vs 后 4 帧）换口只有 0.023 / −0.029，跨会话才升到 0.31，属于会话间慢变共模。开启后真换位负样本 0.310/0.278 → 0.169/0.141，同口下限 0.530→0.489，安全窗 0.220→0.320；同会话对照仅 −5%（0.454→0.431），说明不是靠削信号换来的。`w=2~8` 区间安全窗均在 0.28~0.32，取 4 不是精调尖峰；`w=0` 关闭（回到旧口径）。代价是 `d′` 由 8.75 略降到 8.19，收益集中在最坏负样本而非整体分布，且真换位样本只有 2 根线。实现为 `JumperFingerprint.RemoveSlowTrend`（O(n·w)，2048 点约 8k 次运算，无 FFT、无第三方依赖）。台账升到 v3 并新增 `detrend` 行；**v2 文件仍可直接加载**：它没有 `detrend` 行，加载时按 W=0 还原（该文件生成时的实际口径），检查也沿用 W=0，界面上标注「旧版台账：未去慢变，W=0」。v1 是「端口模板」旧模型，向量含义不同，直接拒绝。

**最近台账自动载入**（SRS FR-145）：注册保存、手动载入后把台账路径写入 `%LOCALAPPDATA%\GM-OFDR\jumper-recent.txt`；面板初始化与点「检查」时若内存中没有台账，先按该路径自动载入。这样重开程序后日常检查不必再选文件，更不必重新注册。路径失效时提示「最近台账已不在原路径，请用『载入台账』重新选择一次」，不做静默兜底。

**跨口身份的前提**：跳线换到另一 OUT 口后仍应与自身模板匹配。已由上述互换实验验证：换位后相似度 0.14~0.17（去慢变口径；未去慢变时 0.28~0.33），跨口可识别；样本仅两根线，登记为待扩样复核（TBD-D14），FR-130 仍只承诺「库内编号不随端口改变」。

**采集质量门控**（SRS FR-141）：比对之前先判「这次测得准不准」，与身份判定正交。

| 指标 | 计算 | 门槛 | 依据（四套全量数据） |
|---|---|---|---|
| 有效帧占比 | 有效帧 / `Frames` | ≥ 0.75 | 丢帧意味着该口采集不完整 |
| 锚点峰显著度 | 锚点峰值 − 跳线段中位电平 | ≥ 25 dB | 健康 37~54 dB；光路异常（双峰争霸）11.6 dB |
| 帧间一致性 | 剔除「与模板最不相似的一帧」后，剩余帧两两余弦的最小值（`TrimmedWorstPair`） | ≥ 0.08 | 15 个健康口次 ≥0.141、中位 0.185；3 帧退化的 OUT6 为 −0.065（`_140445`→`_142707`）。原始值 `WorstPair` 仅作诊断 |

不通过时该口判 `Uncertain`，文案给出具体原因（如「采集异常：帧间一致性 0.02，疑似端面未接好」），不再落到「未注册」或「装错」。

**异常口仍给身份线索**（SRS FR-143）：质量不合格的口**不参与**全局一对一分配（否则它的向量可能抢走正常口的匹配，把一个本可判准的口拉成未注册），但仍单独取该行相似度最高的库内跳线，并在文案里带上「最接近的是 X @OUTn（相似度 0.32），不足以判定 / 需复测确认」。这样「与 OUT6 互换」这类结论不会因为采集抖动而只报出一侧。

**两个指标的敏感度不同**：`Repeatability` 是前 4 帧均值对后 4 帧均值，个别坏帧会被其余帧稀释；`WorstPair` 是 28 对取最小，1 帧退化就归零。所以「重复性正常 + 帧间一致性 0.0x」可以同时成立，不是矛盾。实测样本（`capture_20261113_142707` OUT6）为第 6/7/8 帧锚点峰显著度掉到 9.7/10.0/10.4 dB、帧均值电平塌到 −108.8 dB，属「部分帧光路退化」。16 个健康口次的原始 `WorstPair` 实测 0.110~0.249，0.07/0.01 落在门外。

**为什么用剔除 1 帧后的量做判据**：原始最小对把单帧偶发退化（切换过渡、单帧丢包）放大成整口失效，而 `Repeatability` 又完全看不见。改为剔除「与模板最不相似的一帧」后重算最小对，标定结果：15 个健康口次从 `min 0.110 / 中位 0.164` 抬到 `min 0.141 / 中位 0.185`（门槛 0.08 的下方余量 0.030→0.061，翻倍），而 3 帧退化的 OUT6 只从 −0.121 抬到 −0.065，仍远低于门槛。即「容忍 1 帧、抓住 ≥2 帧」。有效帧不足 3 时无法剔除，`TrimmedWorstPair` 返回 NaN，门控回退到原始 `WorstPair`。

**逐帧诊断落盘**：检查报告 v2 在每个 `port` 行后追加 `frame <port> <n> anchor <m> prom <dB> cos <余弦>`，用来区分「少数帧退化」与「整口发散」；逐帧量不参与判定、不写入台账。

**路由切换后丢首帧**（SRS FR-144）：收满一帧原始曲线实测 450~801 ms，而机械切换后只稳定等待 200 ms，切换后第一次 `START` 可能仍取到切换前的在途扫描。因此每口切换后先取一帧丢弃（成本约一个扫描周期），正式帧从切换后的第二个扫描开始。预热帧失败只做重新同步（`Flush`），不改变本口结论。

### 3.6 `Detection.App.Ocs`（GM-IX 变体 UI）

| 项 | 设计 |
|---|---|
| 定位 | GM-IX 专用 WPF 变体：通用器件曲线 + 8×8 OCS 指标表 + PUF 状态 |
| 依赖 | `Detection.Core` + `Detection.Orchestration`；不引 Vendor |
| 页面 | 页一「通用曲线」：单路采集、ROI、峰标注；页二「OCS 指标表」：8×8 = 64 行 |
| 路径解析 | `AppPaths` 从 exe 向上查找 `references/YinXun_2/customer`、`products/detection/config/yinxun2_reference_calibration.json`、`products/detection/config/puf_apc_raw_v1.json`（缺失回退 `puf_apc_v1.json`）；缺失即报错 |
| 配置 | `config.txt` 由 csproj 复制到 exe 同目录；发布时生成 `config.default.txt`，不覆盖现场 `config.txt` |
| ROI 交互 | 拖动 A/B、修改起终点只用缓存帧重算并重绘，禁止触发采集 |
| 线程 | UI 线程只做展示；采集与指标表在后台任务执行，进度与取消经 `CancellationTokenSource` 传递 |

### 3.7 跳线 PUF（实验性）

| 项 | 设计 |
|---|---|
| 位置 | `Detection.Core/Puf`：`PufRawModel` / `PufRawEvaluator`（raw 默认）；`PufModel` / `PufEncoder` / `PufEvaluator`（CNN 回退）；`PufWindowExtractor` |
| 输入 | 每路由 N=4~8 帧；每帧全部 0% 不重叠 2048 窗（末端向近端，P8/P7 锚点 + 5 mm 保护带） |
| 推理 | 纯 C# raw patch：跨窗平均 patch → 逐 patch 余弦 → 8 patch 中位数；不依赖 Python/Torch/ONNX |
| 输出 | 每 OUT 口三态：「相符 / 与 OUTn 互换 / 未注册跳线 / 不可判定」 |
| 聚合 | 单路由 ≥4 窗；同一 OUT 至少 4 条有效 IN 路由，逐身份取中位数；每路由 ≥4 帧 |
| 采样次数 | raw 模型存在时默认 4、要求 ≥4；<4 在启动前拒绝并提示 |
| 发布 | raw + CNN 回退模型均随发布复制；raw 缺失/加载失败时回退 CNN，两者缺失才判不可判定 |
| 条件模板 | schema v2 可选 `conditions`（键 `in:<n>`）；逐身份条件优先、缺失回退全局；E2 FAIL，v1 全局继续默认，v2 仅研究 |
| 边界 | 不改写测量值、不生成放行结论；Gate 3 临时通过（硬件受限），默认 raw 已由用户追认；不新建 `Detection.Puf`，不对外宣称 FMR/FNIR 达标 |
| 版本 | `puf_apc_raw_v1.json`（产品默认）与 `puf_apc_raw_v2`（研究）均带 `version/threshold_status/calibration_source`；阈值、锚点、条件变更须升版 |

## 4. 批次状态机与编排时序

### 4.1 批次状态机

```text
Idle → SelfCheck → Running ⇄ Paused
                       ├→ Aborting → Aborted（终态）
                       └→ Completed | CompletedWithFailures（终态）
```

SelfCheck 失败回 `Idle` 并报配置/传输类错误。终态判定：遍历完成 → 存在 `Failed` 路径为 `CompletedWithFailures`，否则 `Completed`（FR-076）。

### 4.2 单路径流水线（PathExecutor）

```text
1. Switch1x8:   SETSW1-CHi          → 回读确认（失败按设备类重试）
2. Switch8x8:   SETSWi-OUTj         → 回读确认（同上）
3. Settle:      等待 T_settle（TBD-D04 实测，配置项，禁止写死）
4. Scan×N:      N 次扫描 → staging/<groupId>/R00k/（.ready 交接）
                —— N 次期间 OCS 不动（FR-029）；R00k 失败按 FR-033 重扫
5. GroupCommit: GroupPipeline 校验 → GroupStore.Commit（原子）
                validCount<N → AVG+incomplete（FR-038）；全部失败 → 路径 Failed
6. Evaluate:    MetricsReader → FlagEvaluator → PathResult
7. Persist:     DetectionStore 原子更新 detection.json（§5.3）
```

每步耗时计入 `durationMs` 分段（NFR-001）。

### 4.3 恢复流程（关闭 SDD-P2-4、SDD-P2-5）

异常退出后重启，`RecoveryService` 扫描 `DETECTION_DATA`：

1. 找到 `batchState = Running` 的批次目录（§5.3 运行中快照）。
2. **staging 半成品组**（SDD-P2-5）：`_staging/` 中无 `.ready` 完整交接的组**整体废弃重采**——删除该 staging 组，对应路径 `attempt + 1`（SDD-P2-4：`attempt` 递增唯一场景即批次恢复后的路径重做；批内采集级重扫不递增）。
3. 已提交的组不重采；`detection.json` 中已有终态的路径保持。
4. 用户确认后从首个未完成路径继续，或标记 `Aborted`（FR-078）。

### 4.4 重测批次（关闭终审 P1-3）

重测批次持有一个**子集 PathPlan**：由原批次 `detection.json` 中 `pathState ∈ {Failed, NotAttempted}` 的路径构造，沿用原批次的 `in/out/route1x8/N` 与配置。由此：

- 子集批次的 `total` = 重测路径数（**完整批次才为 64**）；
- `detection.json` 的 `paths[]` 长度 = `total`（SRS §6.2"长度 64"与 FR-070"恒为 64"按此理解，措辞修正登记 SRS v0.5）；
- 重测完成：新批次 `retryOf` = 原批次 ID；原批次只追加 `retestBatchIds`（`DetectionStore` 原子改写，§5.3），原结果字节级不变（TC-10）；
- 重测批次仍可再重测（链式 `retryOf`），`BatchSummaryCalculator` 按 `total` 口径汇总，不与原批次混合计数。

## 5. 数据与存储

### 5.1 目录布局

完全采用 [SRS §6.6](SRS_检测平台_v0.5.md)（`DETECTION_DATA/` → `BATCH-.../` → `GR-.../` → `Rxxx/`），本文不重复。补充两个 SRS 未指定的目录：

| 路径 | 用途 | 关闭 |
|---|---|---|
| `DETECTION_DATA/_baseline/` | `baseline.json` 版本库存放地 | SDD-P2-6 |
| `DETECTION_DATA/_log/<batchId>.log` | 按批次的 TX/RX 与运行日志 | FR-124、NFR-005 |

### 5.2 GroupStore 复用（B1）

`new GroupStore(batchDir)`——批次目录即 L2 数据根。`_staging/`、`.ready`、`Commit`（拒绝覆盖）、`MarkFailed` 全部原样复用；`EnforceRetention` **不用**（B3，由 §5.5 批次级清理取代）。`CleanupStaging` 在批次恢复时使用（§4.3）。

### 5.3 detection.json 写入策略（含运行中快照）

- **写入时机**：批次创建、每路径终态、批次终态、`retestBatchIds` 追加时；均为"写临时文件 + 原子改名"。
- **运行中快照**：SRS §6.2 的 `batchState`/`pathState` 枚举是终态语义；落盘文件在运行中允许两个快照值——`batchState: "Running"`、`pathState: "Pending"`。恢复与历史读取按"非终态即未完成"处理。SRS v0.5 可将这两个值回填进 schema 注记（不改终态语义）。
- **schemaVersion**：`"1.0"`（SDD-P2-7）。
- **`avgScanId`**：直接取 L2 `AV-YYYYMMDD-HHMMSS-NNN` 格式 ID（SDD-P2-3，与 L2 §2.1 一致）。
- **`index.csv`**：批次到达终态时生成一次；列 = SRS §6.6 所列（pathId, groupId, avgScanId, scanIds, 状态）。

### 5.4 基线与校准

- 基线只读导入：`BaselineCatalog` 扫描 `_baseline/`，校验 schema 与版本递增；匹配多条时由 UI 强制人工选择（FR-062）。
- `ofdrConfigHash` 在 SelfCheck 期读取一次并记入批次；`calibrationStatus` 三态判定在批次启动时完成（FR-036/037）。

### 5.5 清理与保留（关闭 SDD-P2-2）

清理统一归 `RetentionService`（数据维护模块），FR-089 的"曲线保留"与 FR-121 的"批次清理"是同一服务的两种策略：

| 策略 | 行为 |
|---|---|
| 整批删除 | 删除 `BATCH-*` 目录（含日志）；`_baseline/`、`_calibration/` 永不涉及 |
| 仅保留结果 | 批次内删除各 `GR-*/Rxxx/` 与 `AVG/` 的 `raw.bin`、`*.f64`，保留全部 JSON；`detection.json`/`index.csv` 保留 |
| 保留天数/批次数 | 按批次目录时间戳整批删除 |

默认值待 TBD-D12；执行前预览 + 二次确认（FR-122/080）。

## 6. 错误模型（对应 SRS §4.14）

| Vendor/内部异常 | 映射 | 批次行为 | flags |
|---|---|---|---|
| `TransportError`（串口打不开/写失败/读超时/断连） | 传输 | 单路径重试（次数/退避配置，默认待 TBD-D04）→ 仍败则 `Failed` | `measurement_failed` |
| `ProtocolError`（帧不完整/超长/不可解析） | 协议 | 同上 | `measurement_failed` |
| `DeviceError`（`<ERROR>`/`<ER_SetValue>`/回读不一致） | 设备 | 同上 | `measurement_failed` |
| 扫描失败/帧无效 | 测量 | 重扫 → 仍败 `Failed` 或 `notComputed` | `measurement_failed` / 无 |
| 标定缺失/hash 不一致 | 标定 | 不阻断；IL/RL `null` | `calibration_invalid` |
| 无适用基线 | 基线 | 不阻断 | `baseline_missing` |
| 配置非法 | 配置 | 阻止开批 | 启动期错误对话框 |

所有异常携带：类别、`pathId`（若有）、可读消息、原始 TX/RX 十六进制摘要、建议动作（NFR-014）。UI 按 `ErrorClass` 分色呈现。

## 7. 测试策略

| 层 | 手段 | 覆盖 |
|---|---|---|
| Detection.Core | 纯函数单测：计划校验、汇总口径、FlagEvaluator 四值×基线矩阵、BaselineCatalog 版本/匹配 | TC-16、TC-20、TC-06/07 |
| Detection.Vendor | `IOcsTransport` 注入字节流：合法/非法/超时/断连回包夹具（`tests/fixtures/ocs/`）；命令构造断言 | TC-03、TC-04、TC-17、TC-18 |
| Orchestration | Mock 三设备（虚拟串口或内存 transport）跑全批次：失败注入、中止、恢复、N>1 平均 | TC-01/02/05/08/09/10/27/28 |
| App | 人工走查 + TC-21/23 界面判据 | UI 相关 AC |
| 实机（并行解锁后） | OCS-only → LGA50-only → 联合冒烟 → TC-29 三批重复性 | TBD-O/D05 关闭后 |

夹具新增按规则 20 放 `tests/fixtures/ocs/`、`tests/fixtures/detection/`，不依赖本机路径。

## 8. 部署与配置

### 8.1 配置文件 `detection.config.json`

```text
ofdr:      { endpoint, 扫描参数(量程/分辨率/平均), timeoutMs }
ocs1x8:    { port, baud=9600,  handshake=none, timeoutMs=300, retry=2, backoffMs=[100,300] }
ocs8x8:    { port, baud=115200, handshake=none, timeoutMs=300, matrixTimeoutMs=500, retry=2, backoffMs=[100,300] }
plan:      { planVersion, entries[64] { pathId, in, out, route1x8, N } }
settleMs:  切换后固定等待——实测 STOP→切路→START 流程下 0 ms 首帧即为新状态（见 LGA50 采集实测 §9.2），默认 50 ms，配置校验范围 0~500 ms，0 为合法值
retention: { mode, days, batches, diskWarnBytes, diskHardBytes, logMaxBytes }
dataRoot:  DETECTION_DATA 路径
```

运行中锁定（FR-118）；变更在批次前完成并重算 `configHash`。

默认值依据：串口超时/重试来自[实测报告 §4](OCS_协议实测报告_2026-11-11.md)（取值规则 `max(300, p99×3 取整百)`，重试 2 次、退避 100/300 ms），**是实测值而非猜测值**，可按现场调整。

`settleMs` 口径已按 2026-11-12 实测修正：旧值 1000 ms / 下限 700 ms 依据的"读数稳定 0.69~0.96 s"实为**设备端流式排队滞后伪影**（连续推流时读到的帧落后 1.5~2.5 s），不是光路或电气稳定时间。在 `STOP → 切路 → START` 流程下，raw 与 result 两种模式、d ∈ {0,5,10,15,20,50,100,200,500,1000} ms 共 8 组配置**全部在 d=0 ms 首帧即命中新状态**。故默认取 50 ms（仅吸收 TCP/驱动抖动），0 为合法值，编排层只校验 `0 ≤ settleMs ≤ 500`。

时间预算（2026-11-12，5 批次 × 64 路实测）：单路 ≈ **1.05 s**（排空到帧边界 208 ms + 切路 22 ms + 原始帧 801 ms），整批 64 路 ≈ **68 s**（实测 66.0~72.8 s）；原始数据 50.1 MiB/批。

### 8.1.1 LGA50 采集硬约束（TBD-D10 / TBD-D13）

1. **一批只进一次 RAW 模式**：批次开始 `RAW_DATA_ON`，批次结束 `STOP` + `RAW_DATA_OFF`；路径之间不切换模式。
2. **每条路径独立取帧**：`STOP → 排空到帧边界（见到 `!` 且静默）→ 切 OCS → settleMs → START → 读满一帧（点数取自 `LENGTH` 回执）`。
3. **静默门禁**：每次 `STOP` 后必须观测静默（建议 300 ms 内 0 字节）；超时仍有数据 → 判"设备扫描不可控"（TBD-D13）并终止批次，禁止继续取帧，不得重试 `STOP`。
4. **指令白名单**：只允许 `STOP` / `START` / `LENGTH` / `RAW_DATA_ON` / `RAW_DATA_OFF` / `FIBER_START_x.xxx`；`LENGTH` 必须裸发，禁止拼接参数（`LENGTH_x` 会把设备带入不可远程终止的自主扫描）。
5. **就绪判据**：`0 < LENGTH < 1 000 000` 才允许 `START`；点数以 `LENGTH` 回执为准，禁止写死 82152/82153。
6. **帧完整判定**：以 `!` 定位帧边界，帧长须等于 `点数 × 10 + 1`（末点用 `\r`）；不符即判 `invalidFrame`。
7. **`RAW_DATA_ON` 之后不得再插 `STOP`**：实测"`STOP → RAW_DATA_ON → STOP → START`"后设备不推流（8 s 收 0 字节），而"`STOP → RAW_DATA_ON → START`"正常出帧。模式切换与启动之间不允许再发停止指令。

### 8.2 单实例

启动时获取命名 `Mutex`（`Global\GM_OFDR_Detection_App`）；获取失败弹窗退出（FR-007/TC-15）。

### 8.3 构建

`dotnet build products/detection/Detection.sln`，.NET 10（`net10.0` / `net10.0-windows`），0 警告 0 错误；CI 在现有 workflow 增加该矩阵项（实现阶段提交）。WPF 变体发布：`dotnet publish src/Detection.App.Ocs -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false`。

### 8.4 外部依赖声明（规则 00 程序）

`Detection.Vendor` 需要 **`System.IO.Ports`**（微软官方 NuGet 包）——.NET 8 中 `SerialPort` 不在 BCL 内。规则 00 要求引入依赖前完成约束声明与 ADR：

- **理由**：OCS 为 RS232，无纯 BCL 替代；P/Invoke Win32 API 实现代价与维护成本远高于官方包。先例：`devices/ocs/tools/ocs_measure.ps1` 已用 `System.IO.Ports`（PowerShell 5 内置）完成协议实测，见[实测报告](OCS_协议实测报告_2026-11-11.md)。
- **范围**：仅 `Detection.Vendor` 引用；不向 Core/App 传递。
- **ADR**：`docs/detection/ADR-001_System.IO.Ports.md` 随首个实现提交先行创建，记录决策、版本与替代方案考量。

### 8.5 MVP：64 路指标表模式（2026-11-12 确认）

MVP 交付**只有指标表**，不落曲线、不写 L2 组、不跑基线比对：

| 维度 | MVP 口径 |
|---|---|
| 采集 | 每路取一帧原始曲线（`RAW_DATA_ON`，一批只进一次），曲线仅在内存中参与计算，**不落盘、不显示** |
| 指标 | 11 列：组别 / IN / OUT / IL-IN / IL-DUT / IL-OUT / RL-IN / RL-DUT / RL-OUT / DUT 光程 / 链路长度（列名与 demo 一致） |
| 算法 | IL 三段改用段差法（2026-12-05 裁定）：沿用 8 峰分段，段首/段尾各 k 点均值之差，DUT 保留 /2；RL、光程/链路长度仍按 demo 行为基线：阈值分段找峰 → 8 峰标记 A/B/BB/C/CC/D/E → 区间 mW 求和得 RL |
| 判据 | 8 峰为硬前提；**与 demo 完全一致**：绝对阈值 **−77.5 dB**（作用在已加「电平偏移」的电平上）、相邻过阈段合并固定 **50 行**、局部平均半窗固定 **250 行**；峰数 ≠ 8 判不可计算 |
| 锚点 | A = 4.440 m、D = 10.6005 m（契约参考系；按 demo「A 落第 3/4 峰间、D 落第 7/8 峰间」在 LGA50 上重锚定；UI 以米输入；光路变更后须重标，风险见 §10.3 R-D01）。GM-IX 经 `ToYinXunDistance` 换成原生轴上的同一物理位置 |
| 单位 | 行→米：LGA50 **185 µm/点**（UI 可调），GM-IX **原生 425.836 µm/点**（来自标定文件，不重采样）；新增界面参数**电平偏移(dB)**：曲线整体加该偏移后再判定与计算，默认 0，非 0 时 RL 按 **名义 dBm** 显示与导出（契约 §1.2；无绝对参考面，不得跨设备比较）；偏移在曲线入口只注入一次 |
| 失败语义 | 峰数 ≠ 8 → 该行判「不可计算」（指标置 NaN + 原因），不中止批次；设备/传输/协议错误 → 中止整批 |
| 性能 | LGA50 64 路约 **73 s**（切路 + 取帧 + 解析 + 计算）；GM-IX n=4 实测 64 路 **约 60 s**，另加原生屏蔽排序 |
| 落点 | `Detection.Core/Lga50Metrics`、`OcsSegmentMetrics`、`RoiMetrics`、`DeviceConfig`、`Puf/*`、`Detection.Orchestration/MetricTableRunner`、`MetricTableCsv`、`Lga50Station`、`YinXun2Station`、`Detection.App`、`Detection.App.Ocs` |

与 SRS 的关系：MVP 暂不产出 L2 `events.json`/基线/连通性证据，相应 Must 条目的落地推迟；正式裁剪需在 SRS 升版时登记。

> 2026-11-25 口径变更：8 峰判定改为与 demo 完全一致（绝对阈值 −77.5、50 行合并、250 行半窗），移除相对噪声底余量；新增界面「电平偏移(dB)」把 dB_rel 映射到**名义 dBm**（定义见 §8.5 单位行与契约 §1.2）。GM-IX原生轴下 50 行 ≈ 21.3 mm、250 行 ≈ 106.5 mm，与旧米制参数不同，真机需重录 64 路基线。

## 9. 输入关闭情况

| 编号 | 处置 |
|---|---|
| SDD-P2-1 | 连通性措辞属 SRS 文本，留 SRS v0.5 顺带修正；本文 §3.1 直接按四值枚举实现 |
| SDD-P2-2 | §5.5 清理统一归 `RetentionService` |
| SDD-P2-3 | §5.3 `avgScanId` 取 L2 `AV-` 格式 |
| SDD-P2-4 | §4.3 `attempt` 递增 = 批次恢复后路径重做 |
| SDD-P2-5 | §4.3 staging 半成品组废弃重采 |
| SDD-P2-6 | §5.1 `DETECTION_DATA/_baseline/` |
| SDD-P2-7 | §5.3 `schemaVersion = "1.0"` |
| 终审 P1-1 | §3.2 `OcsProtocolConstants` 与 §8.1 矛盾已解：超时/重试为配置项，默认值来自实测 |
| 终审 P1-2 | §8.4 外部依赖声明（`System.IO.Ports`）+ ADR-001 计划 |
| 终审 P1-3 | §4.4 重测批次 = 子集 PathPlan；SRS 措辞修正登记 v0.5 |
| 实测回流 | §3.2（波特率/流控/定界/唯一性）、§8.1（超时/重试默认值）已吸收[实测报告](OCS_协议实测报告_2026-11-11.md)结论；TBD-O01/02/04/05/09 关闭 |

## 10. 追溯与变更

### 10.1 SRS 覆盖映射

| SRS 需求区 | 本文落点 |
|---|---|
| FR-001~007 | §2.3、§3.2、§8.2 |
| FR-010~014 | §3.1 `PathPlan`、§8.1 |
| FR-020~029 | §3.2、§4.2 |
| FR-030~038 | §3.2 `Lga50ScanSource`、§4.2 |
| FR-040~047 | §3.1 `FlagEvaluator`、§3.3 `MetricsReader` |
| FR-050~054 | §3.1、§3.4 |
| FR-060~066 | §3.1 `BaselineCatalog`、§5.4 |
| FR-070~080 | §4.1~4.3 |
| FR-085~090 | §3.4、§5.3 |
| FR-095~106 | §5.1~5.3 |
| FR-110~112 | §3.1（导出）+ 后期实现 |
| FR-115~118 | §8.1 |
| FR-120~125 | §5.5 |
| FR-130~137 | §3.5 |
| FR-150~155 | §3.6 |
| FR-160~163 | §3.7 |
| NFR-001~015 | §2.2、§5.3、§6、§7、§8 |

### 10.2 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v0.1 | 2026-11-11 | 初稿：五工程布局与依赖、单进程模型、串口独占/重连、模块设计、批次状态机与路径流水线、恢复流程、detection.json 写入策略（含运行中快照）、错误模型、测试策略、配置与单实例；关闭 SDD-P2-2~7。落盘前终审修复：P1-1 超时常量矛盾、P1-2 `System.IO.Ports` 依赖声明与 ADR 计划、P1-3 重测批次子集计划（§4.4）、P2-1/P2-3 顺手修复。吸收 OCS 协议实测结论：8×8 波特率 115200、`Handshake=None`、完整帧发送、单路不校验唯一性、超时/重试默认值（300/500 ms、2 次、100/300 ms）；`settleMs` 仍待 TBD-O03 |
| v0.2 | 2026-11-12 | 按 LGA50 实测修正 `settleMs`：默认 1000 ms / 下限 700 ms → 默认 50 ms、范围 0~500 ms（旧依据"读数稳定 0.69~0.96 s"判为流式排队伪影，`STOP→切路→START` 下 d=0 ms 即得新状态）；补时间预算（1.05 s/路、68 s/批、50.1 MiB/批）；新增 §8.1.1 采集硬约束（一批一次 RAW、独立取帧、静默门禁、指令白名单、就绪判据、帧完整判定） |
| v0.3 | 2026-11-12 | 新增 §8.5 MVP 指标表模式：不落曲线、11 列口径、8 峰判据（中位 +30 dB）、A/D 24000/57300、185 µm、`dB_rel`、失败语义、64 路 73 s |
| v0.4 | 2026-11-13 | 新增 §3.5 跳线台账维护：跳线库（工件身份）+ 工况表（端口→跳线）两级模型、单口提取、累积多模板、全库比对与五态判定、台账文件 v2；登记 TBD-D14（跨端口/跨天可重复性未闭合）；跳线编号改为 `J-` + 六位注册日期 + 两位当日序号（`NextId` 按日重编，不跨日累计），避免两天各注册一根时撞号；界面按「用户区（检查/注册）/ 开发区（原始帧采集 + 特征参数）」分区，新增 `CaptureRaw` 与 FR-138 原始帧采集；开发采集支持输入轮询（8×8=64 路），落盘目录改为 `inXX_outYY` + `capture_yyyyMMdd_HHmmss` 批次目录，约定见 `CNN/data/rawdata/README.md` |
| v0.5 | 2026-11-16 | 新增 §3.2 GM-IX SDK 适配（`YinXun2NativeSdk` / `YinXun2Client` / `YinXun2ProtocolConstants`）与 §3.3 测量管线（`YinXun2PathMeasurer`）：复用 LGA50 11 列口径与 8 峰判据，判据点距取 `yinxun2_reference_calibration.json`。口径要点：结构体按头文件默认对齐（56/48/88 字节）、`n>1` 只取 `spectrum_average_ready` 帧、`rc` 在 Vendor 出口映射为 `ErrorClass`、`acquisition/bin` 仅在加载期加入 DLL 搜索路径。本次只覆盖离线可测部分（ABI 尺寸/偏移、错误映射、就绪帧循环）；真机冒烟（网络、ROI、粘包）尚未执行，仍登记在原 TBD 项 |
| v0.6 | 2026-11-16 | 新增 §3.3 曲线源抽象（`ILga50CurveSource` / `OfdrCurveSource` / `YinXun2CurveSource`）与 `YinXun2Station`；`MetricTableRunner` 改为从曲线源取曲线，LGA50 行为保持不变（一批一次 RAW、帧长不符重试 3 次、测量类错误只废本行）。新增统一异常基类 `DetectionException`（`OfdrException` / `YinXun2Exception` 派生），上层按 `ErrorClass` 判断"废本行/中止整批"。§3.4 指标表主界面新增设备下拉与GM-IX 参数行（SDK 目录、m/n、ROI），GM-IX 的行距强制取参考标定值并在界面回显；App 不引用 Vendor，两种设备经各自 Station 装配。验证：`Detection.sln` 0 警告 0 错误，`Detection.Tests` 退出码 0（新增GM-IX 指标表用例：切路、11 列口径、失败隔离） |
| v0.7 | 2026-11-16 | GM-IX 改为**原生轴计算**：删除 `YinXun2CalibrationTransform`（不再重采样到 LGA50 82152 点网格），曲线源直接交原生 160000 点 / 425.836 µm；`YinXun2CurvePreparation` 按 `mask_before_lga50_m` 换算出原生屏蔽边界。判据参数由"行"改为"米"（`MarkAM/MarkDM`、`PeakMergeGapM=9.25 mm`、`AvgHalfWindowM=46.25 mm`），运行期按各设备 `MetersPerRow` 换算；LGA50 在 185 µm 下换算结果不变（24000/57300 行、50/250 行），测试全部保持通过。新增 `IPathMetricsMapper` / `YinXun2MetricsMapper`：距离按轴传递换回参考系、IL 按 `DbAlpha` 换回参考系尺度，RL 保持设备内部参考（beta 漂移见 TBD-Y11）。标定文件新增 `yin_pitch_m`。App 的"行→米系数"对GM-IX 显示原生步距 |
| v0.8 | 2026-11-16 | 仅标注、不改行为：标定文件 `db` 节点补 `alpha_std_error = 0.032`、`alpha_status`、`beta_status`，模型与 Mapper 注明"斜率未验证、截距运行期不使用"；登记 TBD-Y12（dB 斜率是否成立，需已知衰减实验）。现状：α 的 4 条路径值为 0.869~1.010、均值距 1.0 约 1.8σ，IL 按 1/α 放大 6.2%，不得外报绝对 IL。轴斜率保持设备级常量（4 条路径 0.9642~0.9648，b 与内部段 1.0896 m 自洽），补标计划为全 64 路 + 独立长度基准 |
| v0.9 | 2026-11-16 | 按"原生轴 + 参考系 11 列"口径复核上位机并修复 3 处界面口径问题：① 设备切回 LGA50 时恢复用户原来的行→米系数（此前会残留GM-IX原生步距，导致 LGA50 距离放大 2.3 倍）；② GM-IX 的展示地址不再写入"跳线维护"的 LGA50 主机参数；③ 曲线窗口的峰合并间距改按本设备行数（此前硬编码 50 行，GM-IX原生轴下会误合并）并在标题标注步距。另：ROI 标签注明原生轴；GM-IX 完成后提示 RL 不跨设备同刻度；导出文件名加设备前缀；`DefaultMetrics` 更名 `DefaultNativeMetrics`。验证：构建 0 警告 0 错误，`Detection.Tests` 退出码 0（新增 LGA50 米→行换算断言与GM-IX峰间距断言） |
| v0.10 | 2026-11-16 | 失败可见化（不改判定口径）：不可计算行的 8 个指标格显示"—"而非空白，悬停给出具体原因；状态栏追加失败原因摘要（`MetricTableResult.DescribeFailures`，按条数降序、最多 3 类）。背景：GM-IX 首轮真机 64/64 判"峰数 N ≠ 8"，界面原本只留空白+悬停，操作员无法判断是没采到还是不可计算。新增 TBD-Y13（GM-IX 阈值余量 30 dB 是否应按 dB 斜率折算，折回参考系约 31.9 dB） |
| v0.11 | 2026-11-16 | 按裁定把GM-IX 的阈值余量按 dB 斜率折算：`ToNativeConfig` 中 `NoiseFloorMarginDb = 参考系余量 × DbAlpha`，LGA50 的 30 dB 在 α=0.9414 下对应原生 **28.24 dB**，使两设备的"高于噪声底多少 dB"是同一物理门槛。UI 仍以参考系 30 dB 输入，不新增输入项。TBD-Y13 由"待定"改为"已按 α 折算，待 α 验证后复核" |
| v0.12 | 2026-11-16 | GM-IX 默认阈值余量定为 **22 dB（参考系）**：真机 IN1→OUT1~8 实测 25 dB 只有 5/8 有效（OUT2/4/7 缺一个弱反射），22 dB 为 8/8 且无伪峰，20 dB 亦 8/8；两次复测一致。LGA50 保持 30 dB。切换设备时 UI 余量自动切到 22/30 并可编辑；`YinXun2PathMeasurer.DefaultReferenceMarginDb = 22` 为唯一来源，原生实际阈值 = α×22 ≈ 20.71 dB。TBD-Y13 记为"已定 22 dB，待更多路径确认"。同时修复切回 LGA50 时地址未恢复（恢复前把GM-IX展示地址误存为 LGA50 主机）的问题 |
| v0.13 | 2026-11-16 | 界面默认口径调整：① 设备下拉默认 `GM-IX`（可切 LGA50）；② GM-IX 的 ROI 默认改为 **5.000~11.500 m（原生轴）**，与 A/D 锚点区间一致；③ 双击打开的曲线窗口缺省视窗取本次 ROI（`MetricTableOptions/Row.ViewStartM/ViewEndM`，LGA50 仍全览），不再默认 0~全程。ROI 仅影响厂商峰/汇总与曲线视窗，不参与 8 峰指标计算 |
| v0.14 | 2026-11-16 | GM-IX 默认时间平均改为 **n=4**（原 10，非重叠分组：每 4 次扫频功率域平均输出 1 帧）。实测 IN1→OUT1~8：8/8 有效、距离与 n=10 一致到毫米、IL 差 ≤0.2 dB，8 路耗时 6.6 s（n=10 为 14.3 s）；全量 64 路 **64/64 有效、60.7 s**（n=10 为 122.1 s）。单一来源 `YinXun2ProtocolConstants.DefaultTemporalAverageN`，App 经 `YinXun2Station.DefaultTemporalAverageN` 读取。术语规范：UI/文档统一称"时间平均 n（n 次扫频）"，定义为非重叠分组平均，避免被误解为沿时间轴的滑动平滑 |
| v0.15 | 2026-11-16 | 去重与简化：① SDK 目录不再显示在界面，固定解析仓库内 `references/YinXun_2/customer`（缺失时开批报错）；② 移除独立的 ROI 起止输入，厂商 ROI 与曲线缺省视窗统一由 A/D 锚点经标定派生（参考系 → 原生），界面只剩一组起止，避免"两组起止以哪个为准"的歧义。11 列指标仍只受 A/D 影响，ROI 只影响厂商汇总与曲线视窗 |
| v0.16 | 2026-11-16 | 曲线横轴改为**参考系并从设备连出口起算**：`ILga50CurveSource` 新增 `AxisScaleM/AxisOffsetM`，GM-IX 取 `pitch/AxisA` 与 `−AxisBM/AxisA`，LGA50 回落为原生步距、零偏移。效果：P1 由原生 2.07 m 显示为 1.017 m，与 1 m 跳线和 LGA50 口径一致；内部段（原生 <1.2826 m）落在负距离，不再显示。曲线缺省视窗改用 A/D（参考系），厂商 ROI 仍按 A/D 换算为原生。测试新增“曲线轴步距/原点/首峰位置”断言 |
| v0.17 | 2026-11-16 | 按厂商 GUI 刻度修正GM-IX 电平：标定文件新增 `level_offset_db = −89.8`（由同帧 GUI/SDK 三处差 −89.96/−89.67/−89.85 得出，来源未确认，TBD-Y17），在 `YinXun2CurvePreparation` 统一叠加。效果：曲线噪声底 −126、1 m 峰 −51，与 GUI（−50.29~−51.48、噪声约 −130）一致；IL 为差值不受影响；RL 随电平同步下移。注意：数值接近昊衡的 −50，但两者仍是不同参考约定，不得据此并排为同一刻度（C-07） |
| v0.18 | 2026-11-17 | 设备 dB 刻度用 FVA-3150 0–10 dB 衰减扫描验证：α 由 0.9414 改为 **0.9985±0.0051**（R²=0.99974），IL 不再放大 6.2%；8 峰阈值余量原生折算由 20.71 改为 **21.97 dB**（参考系 22 dB 不变）。电平显示偏移裁定采用厂商 OCS_test 的 `rl_offset_db` 默认 **−90.0 dB**（实测均值 −89.83，差 0.17 dB）；该偏移仅影响曲线/RL，不影响 IL。TBD-Y12/Y17 闭合，TBD-Y13 待完整光路复核 |
| v0.19 | 2026-11-19 | 新增“设备调试”页签（排在指标表之前并默认选中），布局参照厂商 OCS_test：顶部 ROI IL/RL 两张卡片、中部原始距离域曲线、左下 Spatial/Temporal/ROI/显示上限与单次/连续/保存，右下 ROI 内峰表。新增 `YinXun2SingleSession`（Orchestration，App 不接触 Vendor）只取 ready 帧、按“中位 + 22 dB、合并 22 行”在 ROI 内找峰；卡片显示厂商 ROI 汇总值并标注“仅显示、非计量”（TBD-Y16）。LGA50 模式下整页禁用。验证：构建 0 警告 0 错误，`Detection.Tests` 退出码 0；真机采集待现场验证 |
| v0.20 | 2026-11-23 | 新增 §10.3 风险登记与 R-D01：A/D 锚点为固定米数，光路变更后不校验锚点与峰位的相对关系，指标会静默偏移。附实测影响：把 demo 默认锚点（2500/32500 行）套到本机曲线，`RL-DUT` 由 −48.84 变为 −46.17 dB_rel（差 2.67 dB），且 `RL-IN` 的积分域把 P1~P3 纳入 |
| v0.21 | 2026-11-25 | 术语补充：RL 的 dBm 口径统一改称「名义 dBm」（契约 §1.2），即经厂商显示偏移平移、量级同 dBm 但无绝对参考面的电平；§8.5 单位行与 2026-11-25 口径变更注同步。不改判定与计算逻辑 |
| v0.22（文档 v0.2） | 2026-12-07 | 合并 GM-IX-LX / GM-IX-OCS：新增 `Detection.App.Ocs` WPF 变体工程、`config/` 下 `config.txt` 与 `puf_apc_v1.json`；新增 §3.6 变体 UI 与 §3.7 跳线 PUF（实验性）；目标框架升级 net10；§8.5 算法改为 IL 段差法、RL/光程/链路仍按 demo；落点补 `OcsSegmentMetrics/RoiMetrics/DeviceConfig/Puf`。依据 [ADR-DET-002](ADR-002_合并GM-IX-LX与OCS变体.md) |
| v0.23 | 2026-12-08 | §3.7 更新为 raw patch 路线：`PufRawModel/PufRawEvaluator` 默认、CNN 回退；每路由 N=4~8 帧、0% 不重叠窗、逐身份路由中位数；新增 schema v2 条件模板（`in:<n>`，逐身份回退）；登记 Gate 3 临时通过（硬件受限）与 v2 待 E2。§1.1 补 `puf_apc_raw_v1.json` |
| v0.24 | 2026-12-08 | E2 条件模板 FAIL（11-19 同源 p10 +0.0039，判据 ≥0.03）：v1 全局继续默认，v2 仅研究；条件模板每路由样本 1/8，跨会话噪声更大 |
| v0.25 | 2026-12-08 | §3.7 采样次数：raw 模型默认 4、<4 启动前拒绝；新增 `puf_raw_validation.json` 与 C#/Python 分数一致性测试（Gate 3 O-04/T-02 关闭） |
| v0.26 | 2026-12-08 | O-05 追认：`Detection.App.Ocs` 默认 raw 属于 Gate 3 临时通过期间的明确例外；剩余 T-05/T-03 |
| v0.27 | 2026-12-09 | §3.7 发布：补 `puf_apc_v1.json` 复制，raw+CNN 回退模型随发布；性能 27.0 ms/18.4 MB、失败路径测试已补 |

### 10.3 风险登记

| 编号 | 风险 | 状态 |
|---|---|---|
| R-D01 | A/D 锚点为固定米数，光路变更后静默失效 | 开放 |

#### R-D01 A/D 锚点为固定米数，光路变更后静默失效

- **现状**：`Lga50Station.DefaultMetrics()` 把 A/D 设为固定米数 **4.440 m / 10.6005 m**（§8.5），由 2026-11-12 的 64 路实测光路（1×8 + 8×8 + 两段跳线，末端 E ≈ 11.14 m）标定而来。契约语义是「A 落第 3/4 峰之间、D 落第 7/8 峰之间」（与 demo 相同），但代码只校验 `0 ≤ A < BB ≤ CC < D ≤ 末点`（`Lga50Metrics.Compute`），**不校验锚点与峰的实际相对位置**。
- **触发条件**：更换跳线（长度变化）、增减光开关模块、移动入口端接点，或把点距系数改错。
- **后果（静默失效）**：8 峰仍为 8，指标照常输出、无告警，但三个 RL 的积分域错位，IL 的四个局部平均中心也随之偏移。实测：把 demo 默认 2500/32500 行（0.50~6.50 m）套到本机同一帧，`RL-DUT` 由 −48.84 变为 −46.17 dB_rel（差 2.67 dB），`RL-IN` 的 A→BB 把 P1~P3 一并纳入，`RL-OUT` 的右端点落在 P4/P5 之间。
- **检出方式**：对比曲线页显示的 8 个峰位置与 A/D 行号；或人工核对每批输出的锚点行号与 P3/P4/P7/P8 行号。
- **缓解措施**：
  1. 现场每次变更光路后必须重标 A/D，并把最终值随配置快照纳入 `configHash`；
  2. 结果与日志同时输出锚点行号和 8 峰位置，便于人工核对（曲线页已显示峰位）；
  3. 待评估（需登记后实施）：把 A/D 改为「跟随峰位」（如 `A = P3 + ΔA`、`D = P7 + ΔD`），或在计算前增加「锚点必须落于指定峰之间」的显式校验，不满足则判该行不可计算。
- **关联**：TBD-04（点距未实测闭合）、§8.5 锚点口径。
