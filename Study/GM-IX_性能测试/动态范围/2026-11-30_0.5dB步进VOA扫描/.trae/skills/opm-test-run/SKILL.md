---
name: opm-test-run
description: 执行 OPM_test 项目的标准插损（IL）测试流程，包括前置检查、采集参考、VOA 正反向扫描、OFDR 扫描、结果对齐比较与归档。当需要复跑 TP-001、验证 VOA 衰减精度、或对比 OFDR 与光功率计 IL 时使用。
---

# 标准 IL 测试执行技能（opm-test-run）

对应方案：[TP-001](../../../docs/02-测试方案/TP-001-VOA插损自动化测试.md)。执行前先读方案与硬件档案，确认光路未被改动。

## 0. 前置检查（任一不满足则停止）

| 检查项 | 判据 |
|---|---|
| 机箱连通 | `Test-NetConnection 192.168.5.5 -Port 8100` 成功 |
| 本机地址 | 以太网存在 `192.168.5.100/24` 辅助地址 |
| 光路 | 光源 → VOA 器件 2 → mOPM 8203 ch1，与方案 4.1 一致 |
| 功率计设置 | dBm、1310 nm、自动量程、平均 0.1 s |
| 参考值 | `reference.json` 中 `8203/1310` 存在且 <24 h；否则重采 |
| OFDR 独占 | 已关闭 GM-IX-LX / GM-IX-GE 进程（仅 OFDR 步骤需要） |
| 数据目录 | 本次将新建 `out/<时间戳>/`，历史目录不改动 |

## 1. 采集参考（二选一）

```powershell
# 方式 A：拆下 VOA 输入光纤直连 OPM，得绝对 IL
python voa_il.py ref --ref-mode bypass --opm 8203 --voa 8202 --dev 2 --wl 1310

# 方式 B：不拆纤，VOA 0 dB（默认，结果不含 VOA 固有插损）
python voa_il.py ref --ref-mode 0db    --opm 8203 --voa 8202 --dev 2 --wl 1310
```

判据：10 帧标准差 ≤0.02 dB；功率 ≤+10.5 dBm；方式 B 参考值应在 +9.0 dBm 附近（当前光路）。

## 2. VOA 正反向扫描

```powershell
python voa_il.py sweep --opm 8203 --voa 8202 --dev 2 --wl 1310 \
  --points 1,2,5,10,20 --samples 10 --settle 1.0 --tol 0.2 --tol20 0.5
```

判据：每点 10 帧；衰减误差 `|Δ−n| ≤0.2 dB`（n≤10），`≤0.5 dB`（n=20）；全部 PASS 才进入下一步。

输出：`out/<时间戳>/voa_il_raw.csv`、`voa_il_summary.csv`。

## 3. OFDR 扫描

```powershell
python ofdr_il.py --points 1,2,5,10,20 --frames 10 --roi-start 0.20 --roi-end 11.30
```

判据：切换后等待稳定（丢弃 ≤15 帧）；段差法前段 1.5–2.9 m、后段 5.0–8.5 m；记录 `IL_seg`、`IL_vendor` 与每帧 σ。

输出：`out/<时间戳>/ofdr_il_raw.csv`、`ofdr_il_summary.csv`。

## 4. 对齐比较

```powershell
python compare_il.py out/<OPM时间戳>/voa_il_summary.csv out/<OFDR时间戳>/ofdr_il_summary.csv
```

判据：按「方向 + 设定点」配对；输出 `il_compare.csv`（含 IL_OPM、IL_OFDR、偏差、平均/最大偏差）。

## 5. 结果判读

- 1/2/5 dB：段差法对 OPM 偏差应 ≤0.1 dB。
- 10 dB：偏差约 −0.33 dB 属已知系统偏差，可接受但需在报告声明。
- 20 dB：段差法超动态范围（约 −5.4 dB），**不得**据此判 OFDR 合格；需说明原因。
- 厂商 ROI IL 仅作参考，不得作为结论依据。

## 6. 异常处理

| 现象 | 处理 |
|---|---|
| SCPI 超时 | 重连 1 次；仍失败则该点标 `ERROR`，继续后续点，报告标 FAIL |
| 功率 < −60 dBm | 判光路中断，停止并检查光纤/光源 |
| 功率 > +10.5 dBm | 立即 VOA 20 dB，终止并记录 |
| 反向结果整体偏高 | 检查 SDK 残帧，增加丢弃帧或稳定判据后重跑 |
| SDK 打开失败 | 确认 GM-IX 进程已退出、DLL 路径正确 |

## 7. 完成后必须更新

- [ ] `docs/03-测试报告/` 新增或更新 TR（含数据目录路径）
- [ ] `docs/03-测试报告/README.md` 报告清单
- [ ] 项目 MEMORY：日期、运行目录、关键结果、异常、待办
- [ ] 若硬件/光路有变：`docs/01-硬件档案/` 与 `设备台账.csv`
