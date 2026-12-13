# 数据目录、设备命名与口径

## 设备命名（强制）

- 只用两个名称：**昊衡 FLA-T**（FLA-T 是 LGA50 的官方正式名称）、**GM-IX**。
- 新文档、脚本注释、清单、提交说明不得使用旧称；物理目录 `devices/yinxun2/` 保持不动（路径名不改）。
- 例外：厂商专名（“映讯技术支持”“映讯 QT2144”“映讯 HRAS”）保持原样；含旧称的历史文档已于 2026-12-06 重命名为 `GM-IX_*` / `GM-IX-G1_*`，新引用必须使用新文件名。
- GM-IX 只指现行设备；历史 GM-IX G1（`products/gmix/`）另属冻结设备线，不得与现行数据混称同一来源。

## `dataset/` 工作区

- `dataset/` 是 PUF ID 任务的整理视图，**整体不入库**（根 `.gitignore` 的 `dataset/`）。
- `raw/`、`perf/`、`windows/` 下的条目是 Windows junction，零拷贝；经它读写等价于原目录。
- 新增采集先落物理目录（`devices/...`、`CNN/data/rawdata/`），再运行 `dataset/scripts/sync_junctions.ps1`。
- junction **必须在普通 PowerShell 创建**：沙箱会把目标改写成影子路径，导致链接在沙箱外失效。
- **禁止对 junction 执行 `Remove-Item -Recurse`**（会递归删除目标内容）；删除链接用 `[IO.Directory]::Delete($link)`。
- 清单校验固定命令：`dataset/scripts/verify_inventory.ps1`，必须 `broken=0 csv_missing=0`。

## 路径映射

| 设备 | `dataset/` 视图 | 物理根 |
|---|---|---|
| GM-IX | `raw/GM-IX/`、`windows/GM-IX/`、`perf/GM-IX/` | `devices/yinxun2/capture/` |
| FLA-T | `raw/FLA-T/labeled`、`raw/FLA-T/calib`、`windows/FLA-T/20261120_f480` | `devices/lga50/capture/` |
| FLA-T | `raw/FLA-T/unlabeled`、`raw/FLA-T/calib` | `CNN/data/rawdata/` |
| — | `intermediate/CNN_runs_jumper_puf` | `CNN/runs/jumper_puf/` |

## 窗口口径（不可混用）

| 设备 | 每窗点数 | 点距 | 窗长 |
|---|---:|---:|---:|
| GM-IX | 2048 | 425.836 µm | **0.8721 m** |
| FLA-T | 2048 | 185.0 µm | **0.37888 m** |

同一字段、同一脚本、同一评估表内不得同时出现两种口径；跨设备比较必须先转成物理长度或明确标注口径。

## 标签组（不得混类）

- `C-01-U ~ C-08-U`：2 m，接口 UPC / 末端 APC，OUT1~8。
- `C-01 ~ C-08`（2 m UPC-UPC，IN 侧）与 `L-01 ~ L-08`（2 m UPC-APC，OUT 侧）：同一会话内两组身份。
- `C-11-U ~ C-18-U`：2 m UPC-UPC、末端 UPC，OUT1~8，独立身份组。

## 口径优先级

1. 原始帧 + 同目录 `manifest.csv` / `frames.csv` / `summary.txt` 实测；
2. `dataset/inventory.csv` 与 `dataset/INVENTORY.md`；
3. `docs/data-assets.md`。

冲突时以第 1 项为准，并在**同一次改动**中修正第 2、3 项；不得只改一处。

## 训练前必须过的数据闸门

- FLA-T `IN2 / IN6` 的 OUT2~OUT8 无回光：`f480_windows` 只覆盖 6 条完整通道，按 8 类训练前先确认，或显式降为 6 类。
- 2026-12-04 UPC 批（`C-11-U~C-18-U`）：窗口同源 0.156 / 异源 0.102，**不得进训练**，先复核锚点。
- `f480_targets_4r_20261120/_bad_in02_in06_20261120/` 为坏数据备份，遍历时排除。
- `stability_12h_20261118_1845` 第 18 轮中断，不得当完整 12 h 记录。
- `jumper_segments_20261118` 与 `_v2` 内容相同，只用一份。
