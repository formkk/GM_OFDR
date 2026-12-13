# GM-IX 设备线（GM-IX OFDR）

以适配方式接入检测平台；本目录保留探针、基线采集工具与参考标定数据。产品代码归口 `products/detection/src/Detection.Vendor/`，已开始落地。

## 文档入口

| 内容 | 位置 |
|---|---|
| 硬件与 SDK 接入核查（接口、网络、数据形态、TBD-Y01~Y08） | [`docs/detection/GM-IX_硬件与SDK接入核查_2026-11-16.md`](../../docs/detection/GM-IX_硬件与SDK接入核查_2026-11-16.md) |
| 测试报告（轴、峰、重复性、无 DUT 基线、8 峰结论） | [`docs/detection/GM-IX_测试报告_2026-11-16.md`](../../docs/detection/GM-IX_测试报告_2026-11-16.md) |
| 厂商 SDK 与示例 | [`references/YinXun_2/`](../../references/YinXun_2/) |
| 基线数据清单（字节数 / SHA256） | [`docs/data-assets.md`](../../docs/data-assets.md) §7 |

## 目录

```
devices/yinxun2/
├─ capture/                  # 无 DUT / 2 m 基线、参考标定（不入库，清单见 docs/data-assets.md §7）
└─ tools/
   ├─ yx2_probe.py           # probe / sweep / baseline 三个子命令
   ├─ yx2_il_cal.py          # 衰减扫描 -> dB 刻度 alpha 拟合
   ├─ yx2_jumper_segments.py # 从稳定性采集提 S2 / OUT 跳线段数据集
   └─ yx2_jumper_windows.py  # 远端剔 5 mm、往前取 2048 原生点的窗口样本
```

## 运行前提

- Windows x64，Python 3.8+，只依赖标准库 `ctypes`。
- 主机与设备在同一二层网段（实测设备 `192.168.1.199`，UDP `10086`；资料初始地址 `192.168.1.10` 不在线）。
- SDK 默认路径 `references/YinXun_2/customer`，其中 `acquisition/bin/` 必须完整。

## 命令

```powershell
# 单帧/多帧探针：轴、电平、厂商峰、自算峰
python devices/yinxun2/tools/yx2_probe.py probe --frames 3

# 阈值 / 合并间距 / 起始偏移扫描
python devices/yinxun2/tools/yx2_probe.py sweep

# 无 DUT 基线：只统计 ready 帧，输出 mean/std/meta
python devices/yinxun2/tools/yx2_probe.py baseline --m 1 --n 10 --frames 100

# IL 标定：读取 att_* 目录，拟合 alpha = -slope/2
python devices/yinxun2/tools/yx2_il_cal.py

# 跳线段数据集：S2 = P3→P4（2 m UPC-UPC），OUT = P7→P8（1/2 m UPC-APC）
python devices/yinxun2/tools/yx2_jumper_segments.py `
  --out devices/yinxun2/capture/jumper_segments_20261118
```

`yx2_jumper_segments.py` 从 `--stability-yinxun2` 的 `round_*/inXX_outYY/frame_*.bin` 离线提段，不碰原始帧；
锚点用参考系窗口（P3/P4/P7/P8）而非峰序号，弱峰掉阈值不影响取段；输出 `segments.csv`、`routes.csv`、
`summary.json`、`vectors/*.f32`（2048 点 float32，NaN 表示无效帧）、`files.csv`（逐文件 SHA256）。

```powershell
# 2048 原生点窗口：远端剔除 5 mm，往前取 2048 点；2 m 跳线得 2 段，1 m 得 1 段
python devices/yinxun2/tools/yx2_jumper_windows.py `
  --out devices/yinxun2/capture/jumper_windows_20261118
```

`yx2_jumper_windows.py` 不做重采样：窗口长度 = 2048 × 425.836 µm = 0.872 m（参考系 0.904 m），
`segments.csv` 的 `window`、`vector_index`、`win_start/end_*` 给出每段的位置与向量索引；
`--stride-points 1024` 可得到 50% 重叠的更多样本。

接入 DUT 时用 `--out` 分目录、`--note` 记录光路，例如：

```powershell
python devices/yinxun2/tools/yx2_probe.py baseline --m 1 --n 10 --frames 100 `
  --out devices/yinxun2/capture/with_dut_2m --note "2 m jumper DUT; no OCS"
```

`sweep` 也支持 `--m/--n`，用于观察空间/时间平均对峰与指标的影响。

## 参考标定（2026-11-16）

`capture/reference_calibration_20261116.json`，由 11-13 LGA50 旧数据与 IN1→OUT1/2/5/6 配对拟合：

```text
轴：d_yinxun = 0.964511776 × d_lga50 + 1.089573026 m   (32 对峰，RMS 1.47 mm)
dB：L_yinxun = 0.941380 × L_lga50 + 94.183066          (RMS 1.54 dB，仅初步)
```

- 截距 1.089573 m 与设备内部参考峰一致；
- 1.089~3.289 m 是设备内部/到 1×8 的跳线，不是 DUT；DUT ROI 起点用 3.5 m；
- 仅 IN1 的 4 条 OUT 试点；IL/RL 传递与全 64 路验证待补；
- LGA50 是 `dB_rel`，因此这是“与 LGA50 一致”的参考标定，不是计量学绝对量。

## 设备 dB 刻度标定（2026-11-17）

`capture/ilcal_20261117/`，EXFO FVA-3150 单支路（OFDR → 1 m 跳线 → 衰减器 → 2 m UPC 跳线，1310 nm）：

```text
0/1/2/3/5/10 dB 正反扫，每点 40 帧（10 个 ready 帧）
L = 端面积分功率(5.78–5.98 m) − 内部参考积分功率(1.00–1.20 m)
全段：alpha = 0.9985 ± 0.0051，R² = 0.99974
正向 1.0044；反向 0.9927；alpha 重复性 0.0117
```

- 结论：设备 dB 刻度基本为 1.0；运行期 `DbAlpha` 已改为 0.9985，IL 不再按 1/0.9414 放大 6.2%。
- 0/1 dB 正反向差 −0.284/−0.191 dB 是衰减器低端迟滞；2–10 dB ≤0.103 dB。
- 复现：`python devices/yinxun2/tools/yx2_il_cal.py`；结果写入 `capture/ilcal_20261117/il_calibration_20261117.json`。
- 注意：上文 `L_yinxun = 0.941380 × L_lga50 + 94.183066` 是GM-IX→LGA50 的电平传递斜率，含参考系差异；设备自身 dB 刻度是 0.9985，两者不是同一个量。

## 约束

- 必须显式设置 ROI；不设置时 n=10 会返回 `peaks=0`、`main/IL/RL=NaN`。
- n 是分组平均：只有 `spectrum_average_ready=1` 的帧才是完整平均，中间帧不能当独立样本。
- `reflection_db` 的绝对参考面未确认，基线只能做差分，不得标成 dBm。
- 厂商峰位置按 425.836 µm 采样点量化，基线校验至少容忍 ±1 个采样点。
- `sweep` 输出的是“分段后再合并”的峰数，随阈值可能非单调（阈值改变段长/间隙）；它只用于诊断阈值与合并参数，不是指标口径。
