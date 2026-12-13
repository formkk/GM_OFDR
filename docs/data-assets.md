# 数据资产清单

> 本文件登记**不进入 git** 的原始数据与关键派生数据，用于干净克隆后的完整性与来源核对。
> 最后更新：2026-12-01。

## 1. 规则

1. 原始抓包、实机结果、运行时厂商 DLL、CNN 派生数据不入库；只入库脚本、文档、夹具与清单。
2. 新增或替换原始数据时，必须同步更新本表的**字节数、SHA256、采集参数、帧数**。
3. 校验命令：

```powershell
Get-FileHash -Algorithm SHA256 <文件> | Format-List
```

4. 哈希不一致时，先确认文件是否被重新采集或截断，不得直接覆盖历史结论。

## 2. LGA50-D 抓包（`devices/lga50/capture/`）

采集口径：`RAW_DATA_ON` 原始曲线流；点数以 `LENGTH` 回执为准（实测 82152 / 82153 两种，禁止写死）；185.0 µm/点；单帧 = 点数 × 10 + 1 字节；基线帧率 17~19 fps；X 轴为物理距离。协议依据见 [LGA50-D_远程控制协议分析.md](lga50/LGA50-D_远程控制协议分析.md)。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `raw_1m.bin` | 28,693,722 | `432587137715E6C85EAEEB6E6D9C49B0662A3784C5E81A03A837667B333E1AD9` | 1 m 尾纤，34 帧 |
| `raw_stream_01.bin` | 77,221,561 | `100A46F7FD8333CB6BC464E66EADEC66B157CDC70BF48C646975F9A287857BC6` | 2 m 尾纤，93 帧 |
| `result_stream_mode1.bin` | 1,908 | `D4CEAB6427499A8442F8B72E34B6D2B99A1D766C42A3E1F3E26D84EACD2FAF01` | 结果帧流（`MODE_1`），25 字节/帧 |
| `delay1000.bin` | 2,938 | `DFC8DBE4FF0023E23757EF30F107D69D428FF30B43F3357C88A6D87741AEA331` | `DELAY_1000` 下 6 秒结果帧 |
| `fiberstart0.bin` | 1,983 | `2785F038DE16F067A0534488D30098ED7016DB39EE9814B8F15CFCDF5BF64A54` | 起点切换为 0 的过渡帧 |
| `mode2_start1.bin` | 1,963 | `A8B96351B414D206AF9F9A9CFD8D4DA476EAE293D30747E2D2DC9B923AFB2F80` | `MODE_2` + 起点 1.000 结果帧 |
| `session_1m_raw.bin` | 0 | `E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855` | 空文件（会话未产出），保留为失败证据 |
| `raw_20261113.bin` | 821,521 | `5BAD0C7887198EB262C5B460DFCA6674A1148F6BE022A79C5E1DDF4F313A0469` | 2026-11-13 单帧（82152 点），`LENGTH`=82152；末端峰 index 12274 ≈ 2.2707 m、-43.57 dB，首值 -87.51、末值 -116.53 |

## 3. GM-IX 实机原始帧（`products/gmix/results/`）

格式：int16 小端、4 通道交织 `[ch0=P, ch1=S, ch2=A, ch3 忽略]`；单帧字节数 = `采样率(MHz) × 时长(ms) × 8000`；软件触发，`trigger_delay = 1 ms`（文件名另有标注除外）。

### 3.1 单段采集

| 文件 | 字节 | SHA256 | 参数 |
|---|---:|---|---|
| `raw-10mhz-1ms-1seg.bin` | 80,000 | `1E5E48966D02EAF04D7D776656275E9A49D7B8FF36C274CD090A1B3B43ECBEF7` | 10 MHz / 1 ms |
| `raw-50mhz-8ms-1seg.bin` | 3,200,000 | `07CEEC4A401D6745453FC5BB95612252B0F829BD810A8FB17555660FE40924E0` | 50 MHz / 8 ms |
| `raw-125mhz-10ms-1seg.bin` | 10,000,000 | `FE1657598E371287FA4702196606D2CC4A0A6FD16F1409006662410ED92C04FE` | 125 MHz / 10 ms |
| `raw-250mhz-10ms-1seg.bin` | 20,000,000 | `84A6778B0FFC58326E9821889E534DA127694A268EE4D693A06218B7825C79EB` | 250 MHz / 10 ms |
| `repeat_50mhz.bin` | 3,200,000 | `C2B68E5C43DE3C3EF590081FF5E368EA09F8E95CE2DF1CD392622F17B9A84D18` | 50 MHz / 8 ms 重复采集 |

### 3.2 千兆链路复测（`products/gmix/results/gigabit/`）

| 文件 | 字节 | SHA256 | 参数 |
|---|---:|---|---|
| `raw-g10.bin` | 80,000 | `3C9FCFFA01A0C719C48D40C93F526719CA10B31C41388D99F4C9603B216A0BFA` | 10 MHz / 1 ms |
| `raw-g10_10ms.bin` | 800,000 | `012F72F7E5869D751F03BBD8560836B6D10063EA873B5A922328FD95C89E75C1` | 10 MHz / 10 ms |
| `raw-g50_2ms.bin` | 800,000 | `9543843EAEE1E2376D171CD93C385C90BCA71A32A4750E6D2B91719995603FB2` | 50 MHz / 2 ms |
| `raw-g50_delay1.bin` | 3,200,000 | `83AFD815E8981CFBA82A1832753009A72208BE9E2A89486EBC7887A05778A7A1` | 50 MHz / 8 ms / delay 1 |
| `raw-g50_retry.bin` | 3,200,000 | `50358EB24610646664EE7C5722E92448A1E2095FF354884B06E8E5C3F3E041E3` | 50 MHz / 8 ms 复测 |
| `raw-g125.bin` | 10,000,000 | `B17A8812CB1C71D799CFEA55FDB695C74F8310E121640B69458BA2ED25C438BC` | 125 MHz / 10 ms |
| `raw-g250.bin` | 20,000,000 | `EB29EF26CE7BDCD7186BC13C9F33DA8A01479CA35E534CF18AA7E5FF1325D52E` | 250 MHz / 10 ms |
| `raw-g250_50ms.bin` | 100,000,000 | `51CD9F0B82330A5643D9FE3F268500F286A75D004086A0E7CD7BD78CBAA5CC31` | 250 MHz / 50 ms |
| `repeat_g250.bin` | 20,000,000 | `BD36FE39F22066FE966B693EAD1FB4EF341D5A9327F60EA63469D3266C8EBDD8` | 250 MHz / 10 ms 重复采集 |

## 4. 信号漂移验证（`products/gmix/investigations/signal-drift/`）

| 数据 | 规模 | 参数 |
|---|---|---|
| `raw_batch1/`（20 个 `frame_*.bin`） | 64,000,000 字节 | 50 MHz / 8 ms / delay 1，单帧 3,200,000 字节 |
| `ch0_raw_20frames.csv` | 不入库 | 同批次 ch0 原始采样导出 |
| `report.md` / `README.md` | 入库 | 结论与复现步骤 |

## 5. CNN 派生数据（`CNN/data/`、`CNN/runs/`）

- `.npy` 解析缓存、模型权重、训练指标均由脚本从上述原始数据生成，不入库。
- 复现前提：先恢复 `devices/lga50/capture/` 与 `products/gmix/results/` 的 raw，并按本表校验 SHA256；否则只能复跑代码，不能复现评估数值。

## 6. OCS 串口实测（`devices/ocs/capture/`）

采集口径：2026-11-11，COM3 = 8×8 @ 115200 8N1，COM4 = 1×8 @ 9600 8N1；只读命令各 100 次、切换命令各 50 次、8×8 整矩阵 30 次、1×8 长稳 1000 次；结束时已还原光路并回读校验。原始串口日志不入库。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `ocs-20261111-145325/raw.jsonl` | 515,130 | `6E99C48060E2AF09CECEFD39ECB1552C40E40C7870646510D5913EDF61EA2E89` | 1898 条 TX/RX 记录（ASCII + 十六进制 + 时延） |
| `ocs-20261111-145325/result.json` | 41,431 | `B54B55294D0D3242946B395296369D1952E2568696ED67738EE8CC6791B06CF6` | 结构化实测结果 |
| `ocs-20261111-145325/report.md` | 8,551 | `8B2A6B02FD97969975E642C74D072C4160F9A25F924770538C2EB08E193D993F` | 自动生成报告 |

结论见 [detection/OCS_协议实测报告_2026-11-11.md](detection/OCS_协议实测报告_2026-11-11.md)；可复现回包样例见 `tests/fixtures/ocs/protocol_frames.txt`。

## 7. GM-IX 无 DUT 基线（`devices/yinxun2/capture/`）

采集口径：2026-11-16，m=1、n=10、ROI 0~20 m，100 次 `acquire` 取 10 个 `ready` 帧；设备 `192.168.1.199:10086/UDP`，主机 `192.168.1.55/24`；直连设备，未接 OCS、未接 DUT。谱为 160,000 点 float64，步距 425.836343 µm，0~68.133389 m。采集工具见 `devices/yinxun2/tools/yx2_probe.py`。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `baseline_m1_n10_mean.bin` | 1,280,000 | `7B6C88119BFDEB04D51F28EA5A83D2BD3139DEA5D751E4DAEDCEAC38E5A76499` | 均值谱（float64，160,000 点） |
| `baseline_m1_n10_std.bin` | 1,280,000 | `35CBB4048F5F5565161AD230F036EEAA47983E6EFB511FAE5CAD19AEC2881329` | 逐点标准差（float64） |
| `baseline_m1_n10_meta.json` | 1,010 | `94098A5663432BBB80DF872F7911DB6A095D2A9EF03A873341D1110D04E2786D` | 元数据与统计 |

该基线只用于差分与重复性检查，不可用于绝对 IL/RL 校准：`reflection_db` 参考面未确认。结论见 [GM-IX 测试报告](detection/GM-IX_测试报告_2026-11-16.md)。

### 7.1 2 m 跳线 DUT（`devices/yinxun2/capture/with_dut_2m/`）

采集口径：2026-11-16，在同一设备/网络/ROI 下接入 2 m 跳线作为 DUT；m=1、n=10、ROI 0~20 m、100 次 `acquire` 取 10 个 `ready` 帧。参考峰 1.089715 m，端面峰 3.116696 m，测得长度 2.026981 m（标称 2 m，表观比例 1.01349，+13,490 ppm）。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `baseline_m1_n10_mean.bin` | 1,280,000 | `54C6E635E80B7864C7FB7B825EB87EC26794A335516F60326194D0830A62609B` | 2 m 跳线均值谱（float64，160,000 点） |
| `baseline_m1_n10_std.bin` | 1,280,000 | `BD4374D1E1E0790609DA82BA9322FC8D2AC8730B169197DBC7E1D20D1C9150B6` | 逐点标准差（float64） |
| `baseline_m1_n10_meta.json` | 1,038 | `785504BFD3DD4BE7E99007DFA5B7D9F9A5A2E1761ABE7F8CEFD652A906BBF4D9` | 元数据与统计 |
| `delta_vs_no_dut.bin` | 1,280,000 | `4C87131D2053CEAC52C8C006A85A9EF380A5C2C0094281995003D5785D86BCE6` | 与 §7 无 DUT 均值谱的逐点差（float64） |
| `calibration_2m_jumper.json` | 2,571 | `7A5728E28767F138C5A372211019332C1C0281C23CDBE562BC8F00920140F1DA` | 初始化标定结果与限制 |

该组数据只建立了参考峰、DUT 跨距、表观比例与重复性；**没有完成绝对 IL/RL 标定**，原因见[测试报告 §4.7](detection/GM-IX_测试报告_2026-11-16.md)。

### 7.2 2 m 跳线第二会话复测（`devices/yinxun2/capture/with_dut_2m_session2/`）

同一光路重新打开设备后复测；m=1、n=10、ROI 0~20 m、100 次 `acquire`、10 个 `ready` 帧。用于量化会话间漂移：长度差 -1 个采样点（-0.426 mm），ROI IL +0.018 dB，ROI RL +0.371 dB，20~60 m 噪声中位 +0.408 dB。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `baseline_m1_n10_mean.bin` | 1,280,000 | `6F8F925877FD4B341CF1ADE655FD7508E601B14AC88697357E2CAC58FCAF90FB` | 第二会话均值谱 |
| `baseline_m1_n10_std.bin` | 1,280,000 | `25DE20FA7EB60FDCCF5223DCEE3F2830F863780816272ED11C4F3E11C08700C0` | 第二会话逐点标准差 |
| `baseline_m1_n10_meta.json` | 1,054 | `22D217E76A43A0163A2024F028787170DE365BE9DA3DDC26F5F396F05213D7E5` | 第二会话元数据 |
| `session_comparison.json` | 1,614 | `2A9A5577C9F4DD8D54F612123D8A4C140571DB41770C325BFF23FEE634B4D469` | 两会话对比（峰位/长度/IL/RL/噪声） |

### 7.3 11-13 LGA50 产线 DUT 参考峰表（`devices/yinxun2/capture/lga50_ref_20261113.json`）

来源：`CNN/data/rawdata/capture_20261113_142707` 每路第 0 帧，按 8 峰算法（中位 +30 dB、mergeGap 50 行）提取；64 路 × 8 峰 + LGA50 `dB_rel` 指标。原始数据集 401.1 MB 不入库，本表为派生参考。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `lga50_ref_20261113.json` | 157,986 | `139D264B1FE59912EF042F8F4D8B57BFDFBE9BEC9E0383E954C6FDDBAAEDE63E` | 64 路 × 8 峰（距离/电平/宽度/质心）+ IL/RL 指标 |

验证结论：64/64 路径均为 8 峰、A/D 锚点全部有效；可用于GM-IX 同光路测量后的轴/dB/IL-RL 传递参考。注意 LGA50 为 `dB_rel`，传递结果是“与 LGA50 一致”，不是计量学绝对量。

### 7.4 传递标定试点（`devices/yinxun2/capture/transfer_pilot_20261116.json`）

来源：11-13 LGA50 `capture_20261113_142707` 的 IN1→OUT1/2/5/6 参考峰 + 2026-11-16 YinXun_2 同路径峰表；4 路径 × 8 峰 = 32 对。

- 轴：`d_yx = 0.964511776 × d_lga + 1.089573026 m`，max 残差 6.10 mm，RMS 1.47 mm；
- dB：`L_yx = 0.941380 × L_lga + 94.183066`，max 残差 6.55 dB，RMS 1.54 dB。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `transfer_pilot_20261116.json` | 6,360 | `131E28640B74D4A65E607CE49572F3504A66F28A751EC84A1EACF45402B3E34C` | 32 对峰、轴拟合、dB 拟合、残差 |

轴截距 1.089573 m 与 YinXun_2 内部参考峰一致，物理上自洽。dB 拟合精度不足以单独作为绝对 IL/RL 标定；IL/RL 传递需用同一 8 峰算法在完整谱上重算。

### 7.5 YinXun_2 参考标定（`devices/yinxun2/capture/reference_calibration_20261116.json`）

由 §7.4 的 32 对峰拟合固化：轴 `a = 0.964511776`、`b = 1.089573026 m`；dB `α = 0.941380`、`β = 94.183066`。状态为 pilot；仅 IN1 的 OUT1/2/5/6，IL/RL 传递与全 64 路验证待补。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `reference_calibration_20261116.json` | 1,320 | `FC6C395981461B853B20E4A2F49251DB29FF60A47363DD22B106F58D181F4F8A` | 轴/dB 系数、内部参考峰、DUT ROI 起点、限制与后续项 |

### 7.6 设备 dB 刻度标定（`devices/yinxun2/capture/ilcal_20261117/`）

采集口径：2026-11-17，EXFO FVA-3150 单支路（OFDR → 1 m 跳线 → 衰减器 → 2 m UPC 跳线，1310 nm），m=1、n=4，每点 40 次 `acquire` 取 10 个 `ready` 帧；0/1/2/3/5/10 dB 正向 + 10/5/3/2/1/0 dB 反向，共 13 个 `att_*` 目录、39 个文件、33,318,464 字节。拟合 `α = −slope/2`，全段 α=0.9985±0.0051、R²=0.99974；正向 1.0044、反向 0.9927、重复性 0.0117。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `setup.json` | 3,304 | `E2045C2F66A28E04B0884389528BE810325AD41FEF80E65BEE05EA26F1DDD48A` | 光路、衰减器、波长、扫描口径与结果摘要 |
| `il_calibration_20261117.json` | 5,181 | `95377742557953D5758A6FD60F21353E57B94245A9BB4E5C7B36044FD6171998` | 13 个点的 L 值、正反向差、全/正向/反向拟合与验收 |

原始 `att_*/baseline_m1_n4_{mean,std,meta}` 保留在同一目录，校验时可逐文件重算；本表只固化结果与设置文件。

### 7.7 带标签新跳线 C-01-U ~ C-08-U（`devices/yinxun2/capture/jumpers_C01U_C08U_4r_20261118_141110/`）

采集口径：2026-11-18 14:11~14:35，GM-IX（`192.168.1.199:10086`），m=1、n=4、ROI 原生 `[5.372005, 11.313880] m`，64 路 × 8 帧 × 4 轮 = **2048 帧**，`frames_ok=2048 / failed=0 / path_failures=0`，原始帧 2,621,440,000 字节（2.44 GB），耗时 1409 s。

光路与标注：8×8 OCS 的 OUT1~OUT8 各接入一根新 2 m 跳线（接口端 UPC、末端 APC），编号 **C-01-U ~ C-08-U**（out_ch 1~8 一一对应）；IN 侧 S2 跳线未更换，身份仍按 in_ch。**物理身份共 16 根：S2 连接线 C-01~C-08 + OUT 负载线 C-01-U~C-08-U；本批 labels.csv 仅登记 OUT 8 行，S2 8 个身份按 in_ch 隐含。** 采集命令与完整说明见该目录 `session_note.md`。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `frames.csv` | 254,612 | `E65AAC924594893F4B90AEE2595468D45F329D8EA5AF9B0D4E989B3FA42AF7B8` | 逐帧索引与指标（2048 行） |
| `labels.csv` | 330 | `4645B92B21506CDC1684648E48608D4F8F62E523BD8B362DEAFF472DE0D829A6` | out_ch → C-0j-U 标签表 |

原始帧（`round_0001~0004/inXX_outYY/frame_00X.bin`，2048 × 1.28 MB）不入库，按 `session_note.md` 的命令可复采。

派生窗口数据集 `devices/yinxun2/capture/jumper_windows_C01U_C08U_20261118/`（口径同前：2048 原生点 = 0.872 m、远端剔 5 mm、步进 2048，`labels.csv` 已随目录复制）：**8192 窗**（S2 4096 / OUT 4096），每身份 512 窗，0 无效；S2 同源 0.788 / 异源 0.030，OUT 同源 0.367 / 异源 0.032（跨轮同路由模板口径）。8 根新线均为 2 m，故 OUT 每帧得 2 窗（此前 1 m 组只有 1 窗）。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `segments.csv` | 1,887,708 | `AEAA5BA18F2CE634DB60BD6567C49EFB51D5FE87DB6813259F7CD89524B013A2` | 8192 条窗口索引（含 win_start/end、跨距、标签列 out_ch） |
| `summary.json` | 2,769 | `41F3C6CD38404DB649B710F9C5EF1AB07F57235AABB4B6D5857915AD60FD4EC3` | 采集/标定参数、计数、同源异源统计 |
| `labels.csv` | 330 | `4645B92B21506CDC1684648E48608D4F8F62E523BD8B362DEAFF472DE0D829A6` | 与采集目录一致 |
| `vectors/`（512 个 `.f32`） | 67,108,864 | 逐文件见 `files.csv`（`AEBFD914FE099A753975552C05205FD0ACD5AF46BD9224E9C3E8B5E586FECFA3`） | 2048 点 float32，按 会话/轮/路由/段 落盘 |

该数据集是跳线 PUF **微调阶段的身份标注数据**（8 类，单会话）；跨会话验证仍需另采一次会话，不能把本会话拆两半当跨会话结论。

### 7.8 重插后第 2 会话（`devices/yinxun2/capture/jumpers_C01U_C08U_rep_4r_20261119_091246/`）

采集口径：2026-11-19 09:12~09:36，同一台GM-IX（`192.168.1.199:10086`），m=1、n=4、ROI 原生 `[5.372005, 11.313880] m`，64 路 × 8 帧 × 4 轮 = 2048 帧，**2048 帧全部落盘（`ready=1`）**；`metric_ok=2043`，5 帧峰数≠8 导致指标为空，`path_failures=0`，原始帧 2.44 GB，耗时 1412 s。指标失败帧：R0002 IN1/OUT3 三帧（峰数 7）、R0003 IN1/OUT4 一帧（峰数 14）、R0003 IN7/OUT2 一帧（峰数 13）；**不是缺采**。

光路：C-01-U ~ C-08-U 八根跳线**全部拔出重插**（编号回到同一 OUT 口），其余链路与参数不变，用于跨会话 + 重插验证。**物理身份共 16 根：S2 C-01~C-08（按 in_ch 隐含）+ OUT C-01-U~C-08-U（显式）；重插仅涉及 OUT 8 根，S2 未重插。**

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `frames.csv` | 254,404 | `B64F81285F3FAEEFCBBC9D9E6A1E6D77116B866953D78DB999C9473CC4B89732` | 逐帧索引与指标 |
| `labels.csv` | 330 | `4645B92B21506CDC1684648E48608D4F8F62E523BD8B362DEAFF472DE0D829A6` | out_ch → C-0j-U 标签表 |

派生窗口数据集 `devices/yinxun2/capture/jumper_windows_C01U_C08U_rep_20261119/`（口径同 §7.7：2048 原生点 = 0.872 m、远端剔 5 mm、步进 2048）：**8192 窗**（S2 4096 / OUT 4096），每身份 512 窗，**0 无效**；S2 同源 0.756 / 异源 0.028，OUT 同源 0.377 / 异源 0.029。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `segments.csv` | 1,953,486 | `02495E0D2616FEA99173C5A09965CD28D622759ECFEB2FBB50C38377FE015B54` | 8192 条窗口索引 |
| `summary.json` | 2,788 | `E0BC564E951390AC7D935F6CB65EC522AE5FD4AF58AED76D75F301A60EDA4316` | 采集参数、计数、同源异源统计 |
| `labels.csv` | 330 | `4645B92B21506CDC1684648E48608D4F8F62E523BD8B362DEAFF472DE0D829A6` | 与采集目录一致 |
| `files.csv` | 66,232 | `D38234B2956F025D4EF68DFF84ED0D82E7944283C7568557B7D12D778D54447D` | 512 个 `vectors/*.f32` 逐文件清单 |

与 §7.7 第 1 会话配对构成跨会话证据，结论见 `CNN/jumper_puf/数据集构建与可行性评估_2026-11-18.md` §15.9。

### 7.9 FLA-T(LGA50) 末段 8 根 2 m 跳线窗口数据集（`devices/lga50/capture/f480_windows_4r_20261120/`）

采集：2026-11-20，设备 **FLA-T（FLA-T 为 LGA50 官方正式名称）**，`192.168.2.26:4300`；拓扑 OFDR → 1 m → 1×8 OCS(COM4) → 2 m → 8×8 OCS(COM3) → 2 m ×8（目标，OUT1~8）。64 路由 × 8 帧 × 4 轮 = 2048 帧，原始帧 1.68 GB。

切窗口径（与 §7.3 的 `extract_lga50_windows.py` 一致）：锚点 P8（≈12.12 m）、近端 P7（≈10.05 m）、自锚点往回切 2048 点（0.37888 m）、两端各剔 5 mm；向量 = 4 点滑动均值去趋势 → 零均值 → 单位方差 float32。身份口径 **out_ch（8 类）**，in_ch 只作通道变量。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `segments.csv` | 1,685,063 | `7260E58CD9ECCE9F0A3D61292E60BEA05E1F77B29495FCFBF79362A10A805867` | 8987 行（8807 有效窗 + 180 拒绝帧） |
| `labels.csv` | 94 | `4DD6411FD13112A920B809C84DDBE2DE3B7BD73AC6F8E4C482FF2A78857A2B40` | out_ch → C-0j-U |
| `summary.json` | 707 | `8455AA5741BD683E5168845748F3A537C97FEDC0B9BF2D95E4D811C72F6C74F0` | 参数、计数、同/异身份自检 |
| `vectors/` | 72,146,944 | 256 个 `.f32`（会话 1 × 轮 4 × 路由 64） | 每文件 2048 点 × N 窗，float32 |

统计：有效窗 **8807**（每帧 4~5 窗），拒绝 **180 帧**（跨距落在 [0.9, 2.3] m 之外，P7/P8 锁到鬼峰，占 8.8%）。自检：同身份单帧余弦中位 **0.034**、异身份 **0.000**。

使用注意：
- 同路由（同 IN + 同 OUT）跨轮 rank-1：k=1 **0.630**、k=8 **0.773**（机会 0.125）。
- 跨路由（换 IN）rank-1 仅 **0.127** → 签名**不跨通道迁移**，评估必须固定路由。
- 把 8 个 IN 通道混在同一池里做 k=8 平均时 rank-1 可达 0.92，但该数字包含通道签名，**不能**当作跨通道可迁移证据。
- CH2 / CH6 两条通道接近机会（k=8 分别 0.11 / 0.06），使用前需单独排查。

### 7.10 16 根 2 m 跳线（连接 8 + 负载 8）第 1 会话（`devices/yinxun2/capture/jumpers_C01_08_L01_08_4r_20261201_140238/`）

采集口径：2026-12-01 14:02~14:26，GM-IX（`192.168.1.199:10086`），m=1、n=4、ROI 原生 `[5.372005, 11.313880] m`，`--live-yinxun2-capture 8` 连跑 4 轮，64 路 × 8 帧 × 4 轮 = **2048 帧**，`r1~r4` 各 512 帧，0 缺失，原始帧 2,621,440,000 字节（2.44 GB）。

光路：OFDR → 测试引线 → 1×8 OCS(COM4) → C-01~C-08（8 根 2 m UPC-UPC）→ 8×8 OCS(COM3) → L-01~L-08（8 根 2 m UPC-APC）→ 末端。身份由通道直接给出：`in_ch 1~8 → C-01~C-08`、`out_ch 1~8 → L-01~L-08`，无需人工标注。**会话 B（重插）未采集**（2026-12-01 用户决定）。

接口标注（2026-12-04 用户确认）：本会话 8 根负载跳线 L-01~L-08 的**末端为 APC**（UPC-APC）；下一批将把 8×8 OCS 之后的 8 根更换为 2 m **UPC-UPC（末端 UPC）**，编号 **C-11-U ~ C-18-U**，作为独立身份组另行采集与登记，不与本会话的 L-01~L-08 混类。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `r1/scans.csv` | 12,340 | `FA91982A662056585154696C00AC33590E3DF908ED0DC41A5E9642CC3764F697` | 512 帧索引与耗时 |
| `r1/meta.json` | 389 | `3B650A20467B3888BD9EB3AB11547B1FEF57B23B58F4AB6620D1EC085036414F` | 第 1 轮参数与耗时 |
| `r2/scans.csv` | 12,338 | `A60ECF31DD9FD895F477D631388CEDCAF3CF27ED6715BFD8862BDE3D34473050` | 512 帧索引与耗时 |
| `r2/meta.json` | 389 | `F1C16D4C75CFA7FFFC733D06AC821D3E3027402245C4915F423793DFE426494F` | 第 2 轮参数与耗时 |
| `r3/scans.csv` | 12,340 | `902EB5DFEC40B01575F588C78A935312BA0E8F0201A45AD5EB9DF2411FB5DE24` | 512 帧索引与耗时 |
| `r3/meta.json` | 389 | `EC1188694BC722D09972609A0EB0BCAC1B11BAA8BC6AE90190A40CADA4ADA677` | 第 3 轮参数与耗时 |
| `r4/scans.csv` | 12,339 | `45410F522E47939F3AB8706CA06DE20AB5FC8EB570D7335FD6C3F1BB675FBC8C` | 512 帧索引与耗时 |
| `r4/meta.json` | 389 | `8E5FD534AD9CA3246148661E3BDF4FC42824FBDCF0CC731507DAA19A80965ED2` | 第 4 轮参数与耗时 |

原始帧 `r1~r4/inNN_outMM/frame_000~007.bin`（2048 × 1,280,000 字节，float64 × 160,000 点）不入库；按 §7 同款命令 `--live-yinxun2-capture 8 <outDir>` 可复采。

派生窗口数据集（`yx2_jumper_windows.py`，2048 原生点起，末端剔 5 mm、不重叠切块，S2=P4 锚点、OUT=P8 锚点；向量为 4 点滑动均值去趋势 → 零均值 → 单位方差 float32）：

| 目录 | 块长 | 每段块数 | 目录字节 | `segments.csv` SHA256 | `summary.json` SHA256 |
|---|---|---:|---:|---|---|
| `jumper_windows_C01_08_L01_08_20261201/` | 2048 | 4096 | 68,829,871 | `81BA9BD7EE70EA3FD87FB80D0DFF950D87AC546746DB96BF5661EE345DCAB859` | `F31720767197BB6F207BE17B680062C9CDC616113D257E4E49B39D5991CCE008` |
| `jumper_windows_C01_08_L01_08_20261201_b1024/` | 1024 | 8192 | 70,457,625 | `0D9D9CBED9DBC444C0535A01068EB43CC048A83C03F6DC6162BD74F5B33139F9` | `4CB5F704C819CCF2CFE2D152A92B3B99BC6452BED6D1DB35B49633AD3D7D5337` |
| `jumper_windows_C01_08_L01_08_20261201_b512/` | 512 | 18432 | 82,879,465 | `95B13A3F27428A3C51FD820347B6529191641876975D0DFA1C3EAAE19E18F5F9` | `1878F483816F3677DAC6E64B4D90251241387CDCC3968BFCBD2254CE0DA5B851` |
| `jumper_windows_C01_08_L01_08_roll4_20261201/` | 2048（每段滚动 4 窗） | 8192 | 137,566,067 | `F1A43481A5160452882BEABF425848BE4D438ABB1B50BF72F5FC68B41EF7EED4` | `4F11D3891CB3FC11C556AE55DEA59414B7C8DD060A7C39696415156108B44749` |

有效块数（S2 / OUT）：2048 → 4096 / 4096；1024 → 8192 / 8192；512 → 18432 / 18432，0 无效。`labels.csv` 为 `in_ch→C-0i`、`out_ch→L-0j`（16 行）。

### 7.11 16 根 2 m 跳线第 2 会话（单轮，`devices/yinxun2/capture/jumpers_C01_08_L01_08_1r_20261204_141339/`）

采集口径：2026-12-04 14:13~14:26，**GM-IX（`192.168.1.199:10086`），与 §7.10（2026-12-01）为同一台 OFDR 设备**，同一 SDK `references/YinXun_2/customer` 与标定 `products/gmix-lx/config/yinxun2_reference_calibration.json`；m=1、n=4，ROI 原生 `[5.372005311440001, 11.313880107488] m`，160,000 点，步距 0.0004258363425773126 m。`--live-yinxun2-capture 8` 单轮，64 路 × 8 帧 = **512 帧**，0 缺失，原始帧 **655,360,000 字节**（0.61 GB）。

光路与身份：与 §7.10 相同，OFDR → 1×8 OCS(COM4) → C-01~C-08（2 m UPC-UPC）→ 8×8 OCS(COM3) → L-01~L-08（2 m UPC-APC，**末端 APC**）→ 末端；`in_ch 1~8 → C-01~C-08`、`out_ch 1~8 → L-01~L-08`。

批次与划分说明（2026-12-04 用户裁定）：

- 只采 1 轮；无会话内“轮 1-2 注册 / 轮 3-4 查询”的划分，跨会话评估仅 P2（注册 A 全部 → 查询 B 全部）可用；
- 本次未记录跳线重插状态（用户仅说明已重新接好 OCS 光路），跨天+重插结论需结合后续批次判断；
- 下一批：8×8 OCS 之后的 8 根更换为 2 m **UPC-UPC（末端 UPC）** 跳线，编号 **C-11-U ~ C-18-U**，作为独立身份组另行采集与登记，不与 L-01~L-08 混类。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `scans.csv` | 12,850 | `BBD81BC7EB8467C601DFF913C36DDE42C05A30F78EED834523597FBBE451BD80` | 512 帧索引与耗时 |
| `meta.json` | 389 | `C10E6AA4FB0918EFC48E78CE3798C8F510DDC75C0B53E24769A980557E328630` | 参数与耗时（elapsed 747,172 ms） |

原始帧 `inNN_outMM/frame_000~007.bin`（512 × 1,280,000 字节，float64 × 160,000 点）不入库；按同一命令 `--live-yinxun2-capture 8 <outDir>` 可复采。

### 7.12 新一批 UPC 负载跳线第 1 会话（单轮，`devices/yinxun2/capture/jumpers_C01_08_C11U_C18U_1r_20261204_143108/`）

采集口径：2026-12-04 14:31~14:43，**GM-IX（`192.168.1.199:10086`），与 §7.10 / §7.11 为同一台 OFDR 设备**，同一 SDK 与标定；m=1、n=4，ROI 原生 `[5.372005311440001, 11.313880107488] m`，160,000 点，步距 0.0004258363425773126 m。`--live-yinxun2-capture 8` 单轮，64 路 × 8 帧 = **512 帧**，0 缺失，原始帧 **655,360,000 字节**（0.61 GB）。

光路与身份：OFDR → 1×8 OCS(COM4) → C-01~C-08（2 m UPC-UPC）→ 8×8 OCS(COM3) → **C-11-U ~ C-18-U（2 m UPC-UPC，末端 UPC）** → 末端；`in_ch 1~8 → C-01~C-08`、`out_ch 1~8 → C-11-U ~ C-18-U`（按 OUT1~OUT8 顺序，2026-12-04 用户确认）。

批次说明：

- 本批负载跳线**末端为 UPC**（上一批 §7.11 为 APC），作为**独立身份组**（8 类），不与 L-01~L-08 混类；
- 只采 1 轮；无会话内轮次划分，跨会话评估仅 P2 可用；
- 提取窗口仍按 P8 锚点（10.80~12.75 m 参考系）；UPC 端面反射强度与 APC 不同，提取时先检查 P8 显著度，异常则该路由报无效而不是改口径。

| 文件 | 字节 | SHA256 | 内容 |
|---|---:|---|---|
| `scans.csv` | 12,850 | `C656F6772653FEA119EE4C5D868A5C9096B5A9E927F06EC885B1C2C76812D186` | 512 帧索引与耗时 |
| `meta.json` | 389 | `EE81CF24C15BB52877F7BF422DDE79C1B523DC761D5FABADF280C7D346E5EFE9` | 参数与耗时 |

原始帧 `inNN_outMM/frame_000~007.bin` 不入库；按同一命令可复采。

### 7.13 11-16 64 路 4 帧（`devices/yinxun2/capture/full64_4f_20261116_174053/`）

采集口径：2026-11-16，GM-IX（`192.168.1.199:10086`），64 路 × **4 帧** = 256 帧，**312.5 MB**；目录内无 `frames.csv`/`session_note`/`meta`，采集参数（m/n/ROI）未记录，也无正式身份标签。光路：GM-IX → S1 → 1×8 OCS(COM4) → S2(2 m UPC-UPC) → 8×8 OCS(COM3) → OUT1~8 在位跳线 → 末端。

复用核验（2026-12-06）：按标准标定与 P4/P8 锚点切 2048 点窗，0 无效；S2 模板与 11-18 / 12-01 / 12-04 均为 **8/8 对角匹配**（对角中位 0.49 / 0.28 / 0.28，非对角 ≈0），确认 S2 即同一批 C-01~C-08；OUT 模板与后续会话仅 0~1/8 匹配、对角 ≈0，属 11-18 前的旧批次，**不可当 L-01~L-08**。

用途：仅 S2 可作辅助训练/无标签预训练（`in_ch → C-01~C-08` 伪标签，已由模板 8/8 核验）；帧间余弦 S2 0.109 / OUT 0.026，单轮 4 帧，**不做验证/测试**。

## 8. 干净克隆的验证边界

| 能力 | 干净克隆可用性 | 依赖 |
|---|---|---|
| GMIX 构建与 `Gmix.Tests` | 可用 | `tests/fixtures/gmix/schema_v02_sample/`（已入库） |
| 预研平台构建与 `OFDR.Verify` | 可用 | `tests/fixtures/platform/`、`tests/fixtures/lga50/`（已入库） |
| LGA50 契约机械检查 | 可用 | `docs/contracts/`（已入库） |
| LGA50 抓包解析 / CNN 评估 | **不可用** | 需恢复本节原始数据并校验哈希 |
| OCS 协议实测复现 | **不可用** | 需真机串口；仅回包样例与结论可查 |
| GM-IX 基线复现 | **不可用** | 需恢复 `devices/yinxun2/capture/` 并按 §7 校验 SHA256 |
| LGA50 产线参考表复现 | **不可用** | 需恢复 `CNN/data/rawdata/capture_20261113_142707` 后重跑提取脚本 |
