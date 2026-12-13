# 昊衡 LGA50-D：DEMO 与检测平台 RL/IL 算法对比

| 项 | 内容 |
|---|---|
| 文档编号 | DET-ALG-001 |
| 版本 | v0.1 |
| 日期 | 2026-11-23 |
| 范围 | 仅昊衡 LGA50-D OFDR；仅 **RL / IL** 的算法与公式。不含链路长度、峰事件表、GM-IX设备 |
| 对照对象 A | `research/demo-lga50`（昊衡参考软件 DEMO，只读行为基线） |
| 对照对象 B | `products/detection/src/Detection.Core/Lga50Metrics.cs`（检测平台） |
| 关联 | [LGA50 采集实测 D10](LGA50_采集实测_D10.md)、[SDD 检测平台 v0.1](SDD_检测平台_v0.1.md)、[SRS 检测平台 v0.4](SRS_检测平台_v0.4.md) |

## 1 结论摘要

1. **公式骨架同构**。峰检测、标记点、RL 三项、IL 三项、局部平均的表达式在两边逐项一致；同一输入、同一参数下两边应得到同一个数。
2. **数值差异全部来自参数来源**，共三处：A/D 锚点位置、SR 基准值、曲线单位与行距系数。
3. **鲁棒性差异两处**：阈值取法（绝对值 vs 相对噪声底）、越界与无效值处理（clamp 出数 vs 明确失败）。
4. **平台当前 IL 是"未修正相对值"**：SR 字段全 0 且无配置入口，因此 IL 的绝对值不能与 DEMO 的 IL 直接比较，只能比相对差与重复性。
5. **RL 是区间功率求和，不是峰值高度**。区间长度达数万点，噪声底贡献不可忽略，因此 A/D 位置不同会显著改变 RL-DUT，这是两边 RL 数值差异的主因。

| 维度 | DEMO | 平台 | 是否改变数值 |
|---|---|---|---|
| 公式结构 | 阈值分段 → 8 峰 → 区间求和 / 点功率差 | 同 | 否 |
| 曲线单位 | dBm（绝对） | dB_rel（相对，无绝对参考） | **是** |
| 阈值 | 固定绝对值（代码 −77.5，随包 config −85.0） | 中位电平 + 30 dB | 轻微 |
| 合并间隔 / 平均半窗 | 50 行 / 250 行 | 9.25 mm / 46.25 mm（@185 µm = 50 / 250 行） | 当前等价 |
| A / D 锚点 | 2500 行 / 32500 行 | 4.44 m / 10.6005 m（= 24000 / 57300 行 @185 µm） | **是，主因** |
| SR 基准 | config.txt 四组 ×8 路（随包为占位序列） | 全 0，无配置入口 | **是** |
| 无效值 | −999 | NaN | 仅表达 |
| 越界 | clamp 后仍出数 | 整行判失败 | **是** |

## 2 输入与预处理

### 2.1 曲线来源

两边用同一份设备数据：昊衡原始帧（`RAW_DATA_ON`），82 152 点，每点 `%9.2f` 一个十进制数，单位 dB。

- DEMO：整帧 ASCII 解码后逐行 `double.TryParse`，得到 `v`（[DataReceiver.cs L787-L801](../../research/demo-lga50/DataReceiver.cs)）。
- 平台：`OfdrClient.ParseRawPoints` 同格式解析，得到 `double[] levelsDb`。

### 2.2 线性化（两边同一式）

```
mW_i = 10 ^ ( v_i / 10 )
```

- DEMO 在解析时就把每点转成 mW 缓存（`mws`），RL 求和复用（L793-L797）。
- 平台由 `ToLinearPower` 统一转换（[Lga50Metrics.cs L319-L330](../../products/detection/src/Detection.Core/Lga50Metrics.cs)），遇到 NaN / Inf 直接抛出"电平非法"异常，不静默跳过。

> 关键约定：**一切求和与平均都在线性域（mW）进行，对数域（dB）不得直接相加或平均**。两边都遵守，且 DEMO 源码注释明确写了这一条（L1057-L1058、L1176-L1177）。

## 3 峰检测与标记点（RL/IL 的共同前置）

### 3.1 阈值

| | DEMO | 平台 |
|---|---|---|
| 表达式 | `T = PeakThresholdDbm`（绝对值） | 默认 `T = median(v) + NoiseFloorMarginDb`；可切绝对值模式 |
| 默认值 | 代码 −77.5 dBm；随包 config.txt 覆盖为 −85.0；GUI 可改 | 余量 30 dB |
| 依据 | 人工设定 | 2026-11-12 全 64 路标定：余量 25/30/35 dB 均稳定检出 8 峰，等效阈值 ≈ −77.7 dBm |

```
T_abs  = PeakThresholdDb
T_rel  = median(v_0 … v_{N-1}) + NoiseFloorMarginDb
```

平台实现见 `ResolveThreshold`（[L226-L232](../../products/detection/src/Detection.Core/Lga50Metrics.cs)）。

### 3.2 分段与合并（两边算法同构）

```
候选段 = 满足 v_i > T 的极大连续行区间
gap_k  = start_{k+1} − end_k − 1        // 两段之间的未过阈行数
gap_k ≤ mergeGap  →  合并为同一个峰
```

- DEMO：`mergeGap` 以**行**计，默认 50 行（[L88](../../research/demo-lga50/DataReceiver.cs)、config.txt `PeakMergeGap`）。
- 平台：`PeakMergeGapM` 以**米**计，默认 0.00925 m；经 `RowsOfMeters` 换算（185 µm 下 = 50 行）。

### 3.3 峰的四元组（两边同式）

对合并后的段 `[start, end]`：

```
Index   = argmax_{i∈段} v_i            // 峰顶行号
Db      = max_{i∈段} v_i              // 峰顶电平
Width   = end − start + 1             // 段宽（行）
Centroid = Σ(i · mW_i) / Σ(mW_i)      // i ∈ 段，线性域加权质心
```

DEMO `MakePeak`（L1145-L1159）与平台 `MakePeak`（[L301-L317](../../products/detection/src/Detection.Core/Lga50Metrics.cs)）逐行同构，连 `wsum > 0` 的兜底分支都一样。

### 3.4 8 峰硬前提（两边一致）

```
peaks.Count ≠ 8  →  本帧不计算 RL/IL
```

- DEMO：整帧跳过，写入 badpeaks 日志（L884、L963-L969）。
- 平台：返回 `PathMetrics.Fail`，六项指标与长度全部置 NaN，并在 `Failure` 写明"峰数 n ≠ 8"（[L170-L173](../../products/detection/src/Detection.Core/Lga50Metrics.cs)）。

### 3.5 标记点（两边同式，取值不同）

设第 k 个峰（1 基）的质心为 `P_k`：

```
A  = MarkARow                          B  = round(P_4)
BB = round( (P_4 + P_5) / 2 )          CC = round( (P_6 + P_7) / 2 )
C  = round(P_7)                        D  = MarkDRow
E  = round(P_8)
```

| | A | D | 语义 |
|---|---|---|---|
| DEMO | 2500 行（= 0.5 m @0.0002） | 32500 行（= 6.5 m @0.0002） | 默认落在第 3、4 峰之间 / 第 7、8 峰之间 |
| 平台 | 4.44 m（= 24000 行 @0.000185） | 10.6005 m（= 57300 行 @0.000185） | 同上语义，按实测曲线重新标定 |

语义相同（都取"第 3、4 峰之间"与"第 7、8 峰之间"），但**具体行号不同**，因此积分区间不同——这是 RL 数值差异的第一来源。

平台另加前置校验（DEMO 没有）：

```
A ≥ 0  且  D ≤ N−1  且  A < D  且  BB、CC ∈ [A, D]
不满足 → 整行判失败，并给出 A / BB / CC / D / 点数
```

## 4 RL 算法与公式

### 4.1 公式

定义闭区间功率和：

```
S(x0, x1) = Σ_{i = round(x0) … round(x1)} mW_i
```

三项 RL：

```
RL-DUT = ToDb( S(A,  D ) )      // A → D，整段（含 DUT 与两侧跳线）
RL-IN  = ToDb( S(A,  BB) )      // A → BB，IN 侧
RL-OUT = ToDb( S(CC, D ) )      // CC → D，OUT 侧

ToDb(x) = x > 0 ? 10·log10(x) : 无效值
```

DEMO：`SumMwRange`（L1044-L1054）+ `ToDbm`（L1072），调用见 L904-L907。
平台：`SumRange`（L332-L341）+ `ToDbm`（L353-L356），调用见 [L193-L195](../../products/detection/src/Detection.Core/Lga50Metrics.cs)。

### 4.2 边界处理（两边不同）

| 情形 | DEMO | 平台 |
|---|---|---|
| 端点取整 | `round` | `round` |
| 端点越界 | `Clamp(i, 0, N−1)` 后继续 | 前置校验不通过即整行失败 |
| `i1 < i0` | 交换两端 | 不交换（前置校验保证 A<D、BB/CC⊂[A,D]） |
| 空曲线 | 返回 0 → 转出 −999 | 提前返回 `Fail("空曲线")` |

结论：**正常帧上两者结果一致；异常帧上 DEMO 会给一个被钳制过的数，平台明确不给数。**

### 4.3 为什么 RL 差异对 A/D 位置敏感

RL 是对区间内**所有点**的反射功率求和，不是取峰高：

```
RL-DUT = 10·log10( Σ_{i=A..D} mW_i )
       = 10·log10( P_signal + (D−A+1)·P_noise + … )
```

区间长达数万点，噪声底 `P_noise` 累计后不可忽略。A/D 位置一变，区间长度与所含强反射点数量都变，RL-DUT 随之变化。这就是为什么"公式一样、参数不同"会让 RL 出现可观偏差。

## 5 IL 算法与公式

### 5.1 局部平均（两边同一式）

```
L(x) = 10 · log10( (1/(i1−i0+1)) · Σ_{i=i0…i1} mW_i )

i0 = max(0,      round(x) − H)
i1 = min(N−1,    round(x) + H)
H  = 250 行          // = 46.25 mm @185 µm
```

即 **501 点、线性域平均后再转 dB**。

- DEMO `AvgDbmAround`（L1060-L1069）：先把中心钳制到 `[0, N−1]`。
- 平台 `AverageAround`（L343-L351）：中心不钳制（依赖 3.5 的前置校验）。

### 5.2 三项 IL（两边同式）

```
IL-DUT = ( L(A) − L(D) ) / 2  + SR_O        + SR_I[in] + SR_O[out]
IL-IN  = ( L(A) − L(BB) ) / 2 + SR_B[in]
IL-OUT = ( L(CC) − L(D) ) / 2 + SR_C[out]
```

DEMO 实现：L909-L934（并拆出 `ilDutRaw` / `ilInRaw` / `ilOutRaw` 打印）。
平台实现：[L197-L212](../../products/detection/src/Detection.Core/Lga50Metrics.cs)。

两个要点：

- **除以 2**：`L(A) − L(D)` 是往返（双程）功率差，单程 IL 取其一半。因此 `IL-IN + IL-DUT/1 + IL-OUT` 并不等于 `L(A) − L(D)`，三者是分段拆分，不是简单加和关系。
- **`L()` 的作用**：单点电平抖动大，取 ±250 行线性平均后 IL 才稳定；这也是为什么 IL 的重复性明显优于 RL-DUT 的逐点变化。

### 5.3 SR 基准（数据源不同，是 IL 绝对值差异的唯一来源）

> 2026-11-25 更新：8 峰判定已与 demo 对齐（绝对阈值 −77.5 dB、50 行合并、250 行半窗）；平台新增界面「电平偏移(dB)」，偏移非 0 时 RL 按 dBm 显示/导出。

| | DEMO | 平台 |
|---|---|---|
| 字段 | `SRO`（标量）、`SRI-1..8`、`SRO-1..8`、`SRB-1..8`、`SRC-1..8` | `SroBase`、`SriByIn[8]`、`SroByOut[8]`、`SrbByIn[8]`、`SrcByOut[8]` |
| 数据源 | 程序目录 `config.txt` | 无配置文件、无 UI 入口 |
| 实际取值 | 随包 config 为**占位测试序列**：`SRO=1`、`SRI-1..8 = 8,7,6,5,4,3,2,1`、`SRO-1..8 = 1..8`、`SRB-1..8 = 8..1`、`SRC-1..8 = 1..8` | 全 0 || 性质 | 非标定值 | 未修正 |

推论：若把 DEMO 随包 config 原样搬到平台，`IL-DUT` 会被系统性抬高 `1 + SRI[in] + SRO[out]`，最坏达 **+17 dB**。这是"照搬 demo config 会凭空多出 10 dB 以上"的原因，也说明该文件不是标定结果。

## 6 逐项差异汇总

| # | 项 | DEMO | 平台 | 是否改变数值 | 性质 |
|---|---|---|---|---|---|
| 1 | 曲线单位 | dBm | dB_rel | **是** | 数据源差异，需设备绝对参考 |
| 2 | 阈值来源 | 固定绝对值（−77.5 / config −85.0） | 中位 + 30 dB | 轻微 | 鲁棒性策略 |
| 3 | 合并间隔 | 50 行 | 9.25 mm（@185 µm = 50 行） | 当前否 | 单位口径 |
| 4 | 平均半窗 | 250 行 | 46.25 mm（@185 µm = 250 行） | 当前否 | 单位口径 |
| 5 | A / D 锚点 | 2500 / 32500 行 | 24000 / 57300 行 | **是（主因）** | 标定取值 |
| 6 | SR 基准 | config 四组 ×8（占位序列） | 全 0 | **是** | 未接入标定 |
| 7 | 无效值 | −999 | NaN | 否（仅表达） | 展示口径 |
| 8 | 越界处理 | clamp 后出数 | 整行失败 | **是** | 鲁棒性策略 |
| 9 | 峰后处理 | 阈值法无旁瓣抑制（旧 `FindPeaks` 参数保留未启用） | `PeakEventFilter`（10 mm / 8 dB 旁瓣、5 mm 合并） | 否 | 仅距离域曲线页事件表，不参与指标 |
| 10 | 平行实现 | — | 曲线页 ROI IL 用同一 `(L(A)−L(D))/2` | 否 | 同公式另一处呈现 |

## 7 等效性如何验证

判据：**同一组 `levelsDb`、同 A/D 行号、SR=0、同行距** 下，两边 RL/IL 六项应逐项相等（容差 1e-9）。

- 平台侧已用合成 8 峰曲线固定住口径（[CurveMappingTests.cs L168-L248](../../products/detection/src/Detection.Tests/CurveMappingTests.cs)）：
  - 9.25 mm → 50 行、46.25 mm → 250 行、4.44 m → 24000 行、10.6005 m → 57300 行；
  - 等功率段 → IL 三项均为 0；
  - SR 按通道叠加 → `IL-DUT = 原始值 + SRO + SRI + SRO(out)`；
  - 7 峰 → 判不可计算且不造假值；标记点越界 → 判失败；
  - 相对阈值 = 中位 + 30 dB；绝对模式保持 −77.5。
- DEMO 侧无单元测试，但其日志已把六项拆解打印（`IL-DUT = 原始值(..) + SRO(..) + SRI-i(..) + SRO-j(..) = ..`、`RL-*`，L946-L950），可与平台逐帧、逐项对照。

## 8 与 DEMO 数值完全对齐仍缺的输入

| 缺口 | 现状 | 对齐所需 | 处置原则 |
|---|---|---|---|
| SR 标定值 | 平台全 0 | 昊衡标定流程产出的 SRI / SRO / SRB / SRC | 不照搬 DEMO 占位序列；未取得前保持 0，并在界面/CSV 标注"未修正" |
| A / D 锚点 | 4.44 / 10.6005 m | 确认与 DEMO 同语义的锚点位置 | 已按实测曲线标定，语义一致 |
| 绝对功率参考 | 曲线为 dB_rel | 设备绝对参考（厂商资料未提供） | 登记 TBD，不写死猜测值 |
| 无效值表达 | NaN | 展示层映射为 `--` | 不改算法 |

## 9 依据

| 内容 | 位置 |
|---|---|
| DEMO 曲线解析与 mW 缓存 | `research/demo-lga50/DataReceiver.cs` L787-L801 |
| DEMO 阈值默认与参数 | 同上 L76-L91、L294；`research/demo-lga50/config.txt` |
| DEMO 8 峰门槛与标记点 | 同上 L882-L893 |
| DEMO RL 三项 | 同上 L904-L907 |
| DEMO IL 三项 + SR | 同上 L908-L934 |
| DEMO 区间求和 / 局部平均 / 无效值 | 同上 L1044-L1072 |
| DEMO 峰检测 | 同上 L1094-L1159 |
| 平台参数与默认值 | `products/detection/src/Detection.Core/Lga50Metrics.cs` L20-L94 |
| 平台指标计算 | 同上 L158-L220 |
| 平台阈值解析 | 同上 L226-L232 |
| 平台峰检测 / 求和 / 平均 | 同上 L301-L356 |
| 平台站级默认参数 | `products/detection/src/Detection.Orchestration/Lga50Station.cs` L28-L37 |
| 平台口径测试 | `products/detection/src/Detection.Tests/CurveMappingTests.cs` L168-L248 |
