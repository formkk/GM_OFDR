# Gate 3 接口契约评审清单（PUF raw patch）v0.1

| 项 | 内容 |
|---|---|
| 文档编号 | REVIEW-PUF-001 |
| 版本 | v0.8（临时通过，硬件受限；O-04/O-05/T-02 已关；性能/回退测试已补；待 T-05/T-03） |
| 日期 | 2026-12-08 |
| 状态 | Gate 3 临时通过（2026-12-08 用户裁决）；**不构成产品基线**，不授权创建 `Detection.Puf` |
| 上游 | [PLAN_PUF_v0.1.md](PLAN_PUF_v0.1.md)（Gate 3）、[SDD_PUF_判决与模板补充_v0.1.md](SDD_PUF_判决与模板补充_v0.1.md)（§6.1.6） |
| 证据 | `CNN/runs/jumper_puf/gate3_open_set_20261208.json`、`e4_product_protocol_20261208.json` |
| 适用范围 | `Detection.Core/Puf` ← `Detection.Orchestration` ← `Detection.App.Ocs` 的 raw patch PUF 接口与模型文件 |

> 评审结论：**有条件通过（临时通过，2026-12-08 用户裁决）**。接口边界、纯计算属性、三态输出与 Gate 3 点估计已具备；真实未注册跳线、FNIR 样本两项未关闭；O-04（采样次数下限）、O-05（默认 raw 追认）与 T-02（raw 数值一致性夹具）已于 2026-12-08 关闭，见 §5。临时通过仅用于推进 L4/L5 研究与预研；不授权创建 `Detection.Puf`、不对外宣称 FMR/FNIR 达标。

## 1. 评审目标与边界

### 1.1 目标

满足 Gate 3 的“接口契约评审通过”判据，冻结以下四类契约：

1. **窗口契约**：`PufWindowExtractor.ExtractNoOverlap` 的输入轴、锚点、保护带、0% 不重叠、归一化与失败语义；
2. **模型契约**：`puf_apc_raw_v1.json` 的 schema、校验、版本、阈值来源与兼容策略；
3. **判决契约**：`PufRawEvaluator.ScoreRoute/Evaluate` 的输入、聚合、阈值、三态与失败分类；
4. **集成契约**：`MetricTableRunner` → `MetricTableViewModel` → UI 的数据边界、默认路径、回退与发布路径。

### 1.2 不在本次范围

- 不改 IL/RL/CSV、OCS 切换、锚点定位的既有口径；
- 不评审 CNN 嵌入路径的内部实现，只评审“raw 缺失时回退 CNN”的兼容行为；
- 不创建 `Detection.Puf` 工程，不定义未使用接口；
- L4 条件模板（schema v2）与 L5 ±lag/峰形态另立评审。

### 1.3 冻结原则

- 本清单中的签名、字段名、三态字符串、模型 `version` 一经签署，变更须升版并重新评审；
- 新增字段必须向后兼容；删除/改名字段必须升 `version`；
- 不得以“研究方便”为由在产品路径加入未评审的条件分支或静默默认值。

## 2. 现有接口清单

| 层 | 接口/类型 | 现状 | 证据 |
|---|---|---|---|
| Core.Puf | `PufWindowExtractor.ExtractNoOverlap(levelsDb, axisStartM, pitchM, calibration, out failure)` | 返回 1~N 个 0% 不重叠 2048 点窗；失败返回 null + failure | [PufWindowExtractor.cs](../../products/detection/src/Detection.Core/Puf/PufWindowExtractor.cs) |
| Core.Puf | `PufRawModel.Load/Parse` | 读取/校验 `puf_apc_raw_v1.json`；非法时抛 `InvalidDataException` | [PufRawModel.cs](../../products/detection/src/Detection.Core/Puf/PufRawModel.cs) |
| Core.Puf | `PufRawEvaluator.ScoreRoute(float[][] windows)` | ≥4 窗；跨窗平均 patch → 逐 patch 余弦 → 8 patch 中位数；不足返回 null | [PufRawEvaluator.cs](../../products/detection/src/Detection.Core/Puf/PufRawEvaluator.cs) |
| Core.Puf | `PufRawEvaluator.Evaluate(int outPort, IList<float[][]> routes)` | ≥4 路由；逐身份路由中位数 → 最佳身份 → θ 三态 | 同上 |
| Core.Puf | `PufOutResult` | `OutPort/State/Detail/Determined/BestIndex/BestScore` | [PufEvaluator.cs](../../products/detection/src/Detection.Core/Puf/PufEvaluator.cs) |
| Orchestration | `MetricTableOptions.PufCalibration/PufMaxFrames` | 标定非空且帧数 >0 才累加；默认最多 8 帧 | [MetricTableRunner.cs](../../products/detection/src/Detection.Orchestration/MetricTableRunner.cs) |
| Orchestration | `MetricTableRow.PufFrameWindows` | `List<float[][]>`，每帧一个数组（1~N 个 2048 点窗），仅内存 | 同上 |
| App.Ocs | `MetricTableViewModel.ComputePuf/ComputePufRaw` | raw 模型存在时优先 raw；否则回退 CNN | [MetricTableViewModel.cs](../../products/detection/src/Detection.App.Ocs/ViewModels/MetricTableViewModel.cs) |
| App.Ocs | `AppPaths.PufRawModelPath`、csproj 复制 | 仓库路径 `products/detection/config/puf_apc_raw_v1.json` | [AppPaths.cs](../../products/detection/src/Detection.App.Ocs/AppPaths.cs) |
| 配置 | `puf_apc_raw_v1.json` | 8 身份 × 8 patch × 256 点；θ=0.1123024；provisional | [puf_apc_raw_v1.json](../../products/detection/config/puf_apc_raw_v1.json) |
| 研究 | `gate3_open_set.py` | 产品单元重插复核 + 4 根仿真未知开集评估 | [gate3_open_set.py](../../CNN/jumper_puf/gate3_open_set.py) |

## 3. 评审检查表

用法：评审人逐项勾选“结论”；“预审”是本清单起草时的建议，不等于签署结论。

### 3.1 窗口与预处理（W）

| # | 检查项 | 判据/验证方法 | 预审 | 结论 |
|---|---|---|---|---|
| W-01 | 只输出 0% 不重叠窗 | `ExtractNoOverlap` 下一窗起点紧贴当前窗起点；不补齐、不插值 | 通过 | ☐ |
| W-02 | 锚点与模型一致 | P8 10.80~12.75 m、P7 9.75~10.55 m、Guard 5 mm、2048 点、`window_mode=non_overlap` 与 JSON `anchors` 一致 | 通过 | ☐ |
| W-03 | 归一化口径固定 | 去 4 点慢趋势 + 零均值/单位方差；与 `export_puf_raw_model.py`、`window_overlap_eval.py` 同口径 | 通过 | ☐ |
| W-04 | 失败必须显式 | 点数不足、无锚点、跨距越界、窗越界、方差过小 → null + failure；不得静默兜底 | 通过 | ☐ |
| W-05 | NaN/Inf 防护 | 含 NaN/Inf 的窗不得进入判决；应由方差检查或显式校验剔除 | 需补测试 | ☐ |
| W-06 | 新旧窗口隔离 | `Extract`（4 滚动窗）与 `ExtractNoOverlap` 互不改写行为；CNN 路径仍用旧接口 | 通过 | ☐ |

### 3.2 模型与版本（M）

| # | 检查项 | 判据/验证方法 | 预审 | 结论 |
|---|---|---|---|---|
| M-01 | schema v1 字段完整 | `version/created/representation/input_points/patch_points/patches/threshold/sample_n/calibration/ids/anchors/prototypes` 全部存在 | 通过 | ☐ |
| M-02 | 加载校验严格 | `ids` 与 `prototypes` 数量一致、`patches×patch_points=input_points`、`anchors.points=input_points`、base64 长度正确；失败抛异常，不降级 | 通过 | ☐ |
| M-03 | 阈值可追溯 | `threshold_status`、`calibration_source` 指向 E4/L3/Gate 3 证据；运行时 θ 为常量，不自动调整 | 通过（provisional） | ☐ |
| M-04 | 身份命名契约 | `L-01`~`L-08`；`ParseHomePort` 取最后一段数字；非法 ID 行为需明确（当前落“未注册跳线”） | 需裁决 | ☐ |
| M-05 | 原型归一化 | 每个 patch 独立 L2 归一化；窗口侧先零均值/单位方差，再跨窗平均、再 L2 | 通过 | ☐ |
| M-06 | 旧模型兼容 | raw 缺失 → CNN `puf_apc_v1.json`；两者都缺 → 不可判定；回退可观测（Detail/状态栏） | 通过 | ☐ |
| M-07 | schema v2 已裁决/实现 | TBD-PUF-13 已裁决：optional `schema_version:2` + `conditions`；v1 只读；v1 携带 conditions 拒绝；E2 FAIL，v2 不默认启用 | 通过 | ☐ |
| M-08 | 发布与缺失 | 模型随发布复制到 `products/detection/config/`；缺失时回退而非默认值；文件大小约 88 KB | 通过 | ☐ |
| M-09 | 条件选择与回退 | `PufRawEvaluator` 逐身份命中条件原型；缺失身份/未知条件键回退全局；单测覆盖条件命中、缺身份回退、未知条件回退；E2 产品单元无增益，保持 v1 | 通过 | ☐ |
| M-10 | 条件模型注册 | `export_puf_raw_model.py --conditions in` 只写研究路径，禁止覆盖 v1 产品模型；v2 不随发布复制 | 通过 | ☐ |

### 3.3 判决与输出（E）

| # | 检查项 | 判据/验证方法 | 预审 | 结论 |
|---|---|---|---|---|
| E-01 | 最小输入 | `ScoreRoute` 少于 4 窗返回 null；`Evaluate` 有效路由少于 4 → `Determined=false` + “不可判定（有效路由 x/4）” | 通过 | ☐ |
| E-02 | 聚合顺序 | 逐 patch 余弦 → 8 patch 中位数 → 8 路由中位数；偶数个中位数取中间两值均值 | 通过 | ☐ |
| E-03 | 三态字符串冻结 | 仅“相符 / 与 OUTn 互换 / 未注册跳线 / 不可判定（原因）”；不得新增第四态 | 通过 | ☐ |
| E-04 | 阈值分支 | `bestScore < θ` → 未注册；`≥θ` 且 homePort==outPort → 相符；`≥θ` 且 homePort≠outPort → 互换 | 通过 | ☐ |
| E-05 | Detail 契约 | 固定含身份、分数、θ、有效路由数、`raw patch` 标识；分数 F4 | 通过 | ☐ |
| E-06 | 纯计算/并发 | 不读文件、不碰 UI、不写日志；只读模型；可并发调用 | 通过 | ☐ |
| E-07 | 并列最高分 | 当前取索引最小；需确认该确定性行为可接受 | 通过（记录） | ☐ |
| E-08 | 失败分类 | 模型错误、路由不足、窗口不足、计算异常可读；禁止 `catch {}` 吞掉协议/数据错误 | 通过 | ☐ |

### 3.4 编排与 UI（O）

| # | 检查项 | 判据/验证方法 | 预审 | 结论 |
|---|---|---|---|---|
| O-01 | 累加不侵入指标 | `Accumulate` 仅在 `PufCalibration != null && PufMaxFrames > 0` 时提窗；IL/RL/CSV 不变 | 通过 | ☐ |
| O-02 | 窗口仅内存 | `PufFrameWindows` 不落盘、不导出、不进 CSV/JSON | 通过 | ☐ |
| O-03 | 按 OUT 合并 | `ComputePufRaw` 按 OUT 收集行；每路由 ≥4 帧；≥4 路由才判 | 通过 | ☐ |
| O-04 | 采样次数下限 | raw 模型存在时 UI 默认 4；samples <4 在启动前拒绝并提示（`MetricTableViewModel.Start`） | 通过（2026-12-08） | ☑ |
| O-05 | raw 默认路径 | `Detection.App.Ocs` 默认加载 `puf_apc_raw_v1.json`；2026-12-08 用户追认这是 Gate 3 临时通过期间的默认行为，不改为配置开关；正式通过前仍受 T-05/T-03 约束 | 通过（2026-12-08 追认） | ☑ |
| O-06 | 回退路径 | raw 加载失败/缺失 → CNN；CNN 也缺失 → 不可判定；不得静默使用其他模型 | 通过 | ☐ |
| O-07 | UI 不参与 DUT | PUF 分数/状态不得影响 IL/RL/PASS/FAIL | 通过 | ☐ |
| O-08 | 取消与线程 | 取消后不残留窗口；结果 UI 线程回写；异常在状态栏可见 | 通过 | ☐ |

### 3.5 性能与内存（P）

| # | 检查项 | 判据/验证方法 | 预审 | 结论 |
|---|---|---|---|---|
| P-01 | 内存上限 | 64 路 × 8 帧 × 1~2 窗 × 2048 float ≈ 8 MB；实测 18.4 MB/批（含临时分配） | 通过（2026-12-09） | ☑ |
| P-02 | 计算增量 | 单 OUT：8 路由 × 8 patch × 256 点 × 8 身份量级；实测 64 路等价 27.0 ms/批（Debug） | 通过（2026-12-09） | ☑ |
| P-03 | 不保留完整帧 | 只保留窗口，不保留 N 帧完整曲线（否则约 650 MB） | 通过 | ☐ |
| P-04 | 分配与 GC | 每帧大数组的分配/释放策略需确认，避免批次内 GC 抖动 | 通过（18.4 MB/批，Debug） | ☑ |

### 3.6 测试与证据（T）

| # | 检查项 | 判据/验证方法 | 预审 | 结论 |
|---|---|---|---|---|
| T-01 | 现有单测 | `RunRawModel`：模型存在、8 身份、8 patch、256 点、原型维度、0% 窗、4 路由可判定、状态非空 | 通过 | ☐ |
| T-02 | raw 数值一致性夹具 | `tests/fixtures/gmix/puf_raw_validation.json`：4 窗 × 2048 点 + 8 身份期望分数；`PufValidationTests` 逐项对比，最大误差 <1e-6 | 通过（2026-12-08） | ☑ |
| T-03 | Gate 3 证据口径 | 产品单元 FNIR 0/72、仿真 FMR 0/256；明确 L3 的 n=256/64 是单路由块，不是产品单元 | 通过 | ☐ |
| T-04 | 仿真可复现 | seed、供体、噪声、每身份块数写入产物；可复跑 | 通过 | ☐ |
| T-05 | 真实未知跳线 | 4 根为仿真，不得替代真实陌生跳线；Gate 3 最终签署前必须补采 | **需补** | ☐ |
| T-06 | 回退测试 | raw 缺失 → CNN；两者缺失 → 不可判定；模型层测试 + publish 冒烟已确认两个模型均随发布复制；UI 回退待手工/真机 | 模型层通过 | ☑ |
| T-07 | 失败路径测试 | 模型维度错误、base64 长度错误、路由不足、窗口不足、anchors 缺失 | 通过（2026-12-09） | ☑ |
| T-08 | 性能测试 | 64 路批次 27.0 ms/批、18.4 MB/批（Debug） | 通过（2026-12-09） | ☑ |

### 3.7 兼容与发布（R）

| # | 检查项 | 判据/验证方法 | 预审 | 结论 |
|---|---|---|---|---|
| R-01 | 路径解析 | `AppPaths.Resolve` 从 exe 向上查找；发布目录必须含 `products/detection/config/puf_apc_raw_v1.json` | 通过 | ☐ |
| R-02 | 非 OCS 变体不变 | `Detection.App` 不传 `PufCalibration`，行为不变；需回归确认 | 通过 | ☐ |
| R-03 | 不双份维护 | gmix-lx 归档副本不参与；PUF 代码只在 detection 维护（L-R1） | 通过 | ☐ |
| R-04 | 发布复制 | 模型随 csproj `None Include` 复制；不适用 `config.txt` 的“不覆盖现场”策略 | 通过 | ☐ |
| R-05 | 变更流程 | 模型/阈值/锚点任一变化 → 更新 `version/created/threshold_status` + 重新评审 | 通过 | ☐ |

### 3.8 待决项（D）

| # | 待决项 | 影响 | 建议 |
|---|---|---|---|
| D-01 | Gate 3 前 raw 默认是否允许（O-05） | 违反“Gate 3 前不改默认行为”的风险 | 评审追认，或改为显式配置开关 |
| D-02 | samples < 4 的 UI 行为（O-04） | 操作员可得到“不可判定”而非明确参数错误 | 启动前校验：raw 模型存在时强制 samples ≥4 |
| D-03 | raw 数值一致性夹具（T-02） | C# 与 Python 原型/分数漂移无法发现 | 新增 `tests/fixtures/gmix/puf_raw_validation.json` |
| D-04 | 真实未注册跳线补采（T-05） | Gate 3 无法最终签署 | 至少 4 根真实陌生跳线，按产品协议采集 |

## 4. Gate 3 数据侧证据（供评审引用）

| 项 | 结果 | 证据 |
|---|---|---|
| Gate 2 重插 | 11-19 `_rep_4r_`：产品单元 rank-1 1.000，同源中位 0.367→0.337（下降 8.3%） | `gate3_open_set_20261208.json` |
| 真实注册 FNIR | 0/72（Wilson 上限 5.1%） | 同上 |
| 仿真开集 FMR | 0/256（Wilson 上限 1.5%） | 同上 |
| 闭集误识 | 0/72 | 同上 |
| 阈值 | θ=0.1123024，provisional | `puf_apc_raw_v1.json` |
| 窗起点稳健性 | +1 点无误拒但同源中位降 0.05~0.28；−1 点 11-19 FNIR 28.1%；±2 点崩 | `robustness_sweep_20261209.json` |
| 性能 | 64 路等价 27.0 ms/批、18.4 MB/批（Debug） | `Detection.Tests` 输出 |

说明：仿真未知由 12-01 供体均值 patch 做傅里叶相位随机化生成，保留功率谱/幅度分布、破坏身份相位；**不是真实陌生跳线**。Gate 3 的最终签署仍需 D-04。

## 5. 评审结论与临时通过

**结论：有条件通过（临时通过，2026-12-08 用户裁决）。**

已满足：
- 接口边界清晰：Core 纯计算、Orchestration 只累加窗口、App 只做汇总与显示；
- 三态字符串、阈值分支、最小路由/窗口约束、失败分类均已固定；
- 模型 schema、加载校验、阈值来源可追溯；
- Gate 3 数据点估计通过（FNIR 0/72、仿真 FMR 0/256）。

已关闭（2026-12-08）：

- **O-04**：raw 模型存在时 UI 默认采样次数 4；<4 在启动前拒绝并提示。
- **O-05**：2026-12-08 用户追认 `Detection.App.Ocs` 默认加载 raw 模型，不改为配置开关；属于 Gate 3 临时通过期间的明确例外。
- **T-02**：新增 `puf_raw_validation.json`；C# `ScoreRoute` 与 Python 期望分数逐项对比，最大误差 <1e-6。

转正式通过前必须关闭（临时通过不豁免以下条件）：

1. **T-05 / D-04**：补真实未注册跳线；仿真结果不能替代；
2. **T-03**：FNIR 产品单元仅 72，Wilson 上限 5.1%；需补样本，或由评审明确接受该风险并记录。

**临时通过范围（2026-12-08 用户裁决）**：

| 项 | 内容 |
|---|---|
| 允许 | L4 条件模板、L5 ±lag 的离线实验与产品预研；`Detection.Core/Puf` 内 raw patch 的维护与缺陷修复 |
| 不允许 | 创建 `Detection.Puf`；对外宣称 FMR≤1%/FNIR≤5%；作为正式发布依据 |
| 转正触发 | 硬件可用后补 ≥4 根真实陌生跳线、真机端到端（含重插/跨天）、FNIR 样本补足、本清单完成签署 |
| 记录 | PLAN v0.21、SDD v0.10 同步登记；临时通过不改变 Gate 3 数据结论 |

不影响本次评审：L4 条件模板已实现但 E2 FAIL（不默认）；L5 ±lag/峰形态 E1 FAIL（停止）；L6 1-bit 未进入产品路径。

## 6. 签署表

| 角色 | 姓名 | 结论 | 日期 | 条件/备注 |
|---|---|---|---|---|
| 算法/研究 | | ☐ 通过 ☐ 有条件通过 ☐ 不通过 | | |
| 产品/架构 | | ☐ 通过 ☐ 有条件通过 ☐ 不通过 | | |
| 测试 | | ☐ 通过 ☐ 有条件通过 ☐ 不通过 | | |
| 项目负责人 | | ☐ 通过 ☐ 有条件通过 ☐ 不通过 | | |

**裁决记录**：2026-12-08 用户裁决 Gate 3 临时通过（硬件受限），允许推进 L4/L5 研究与预研；正式签署仍待上表完成与 §5 条件关闭。

## 7. 追溯

- Gate 3 证据：`CNN/runs/jumper_puf/gate3_open_set_20261208.json`、`.log`
- 实验脚本：`CNN/jumper_puf/gate3_open_set.py`
- Gate 定义：[PLAN_PUF_v0.1.md](PLAN_PUF_v0.1.md) §6
- 落地设计：[SDD_PUF_判决与模板补充_v0.1.md](SDD_PUF_判决与模板补充_v0.1.md) §6.1
- TBD：TBD-PUF-03（FMR/FNIR 目标值）、TBD-PUF-08（性能预算）、TBD-PUF-13（schema v2 条件字段）

## 8. 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v0.1 | 2026-12-08 | 首版：基于现有 raw patch 接口起草 Gate 3 评审清单；预审“有条件通过”；列出 O-04/O-05/T-02/T-05/T-03 五项条件 |
| v0.2 | 2026-12-08 | 用户裁决 Gate 3 临时通过（硬件受限）；明确允许/不允许范围与转正触发；正式签署仍待条件关闭 |
| v0.3 | 2026-12-08 | L4 schema v2 已实现：M-07 改为已裁决/实现，新增 M-09 条件回退、M-10 条件模型注册；v1 默认不变 |
| v0.4 | 2026-12-08 | E2 FAIL（11-19 同源 p10 仅 +0.0039）：M-07/M-09 标注 v2 不默认、继续 v1 全局 |
| v0.5 | 2026-12-08 | E1 FAIL（最大 lag 异源 p90 +0.0269、峰宽 1 点）：L5 停止，不进入产品 |
| v0.6 | 2026-12-08 | O-04/T-02 关闭：采样次数默认 4、<4 启动前拒绝；新增 puf_raw_validation.json 与 C#/Python 分数一致性测试；构建 0/0、Tests PASS |
| v0.7 | 2026-12-08 | O-05 关闭：用户追认 `Detection.App.Ocs` 默认 raw，不改为配置开关；剩余 T-05/T-03 待硬件/样本 |
| v0.8 | 2026-12-09 | 硬件前收尾：性能 27.0 ms/18.4 MB、失败路径测试、CNN 回退模型发布已补；窗起点单样本敏感登记为风险 |
