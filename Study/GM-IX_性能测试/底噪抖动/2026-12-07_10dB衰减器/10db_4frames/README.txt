GM-IX 10 dB 衰减器数据：台阶前段（4 帧）
数据目录：devices/yinxun2/capture/roi_il_retest_20261201_152449
文件：state1_m1_000.bin ~ state1_m1_003.bin
格式：little-endian float64，每帧 160000 点，无文件头
轴：distance[i] = i * 0.0004258363425773126 m
电平：文件内为原始 reflection_db；显示电平 = 原始 − 90 dB
分段：台阶前 2.400014 ~ 2.835644 m（idx 5636 ~ 6659），每帧 1024 点
指标（均基于显示电平）：
  均值 = 段内 1024 点均值
  平均抖动 = |L - 均值| 的平均
  95% 抖动幅度 = |L - 均值| 的 95% 分位
  帧内最大抖动幅度 = max - min
segments.csv：台阶前段逐点电平（原始/显示两列），4096 行
summary_4frames.csv：4 帧
