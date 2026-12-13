# 改动工作流

## 验证命令（按改动范围执行）

- 改检测平台（`products/detection`，含 `Detection.App` 与 `Detection.App.Ocs`）：
  - `dotnet build products/detection/Detection.sln` → 0 警告 0 错误；
  - `dotnet run --project products/detection/src/Detection.Tests` → `PASS detection vendor+orchestration`，退出码 0。
- 改历史设备线 GM-IX G1（仅缺陷修复与文档同步）：
  - `dotnet build products/gmix/src/Gmix.sln` → 0 警告 0 错误；
  - `dotnet run --project products/gmix/src/Gmix.Tests` → PASS，退出码 0。
- 改预研平台（ofdr_platform）：
  - `dotnet build research/platform/src/OFDR.Platform.sln` → 0 警告 0 错误；
  - `dotnet run --project research/platform/src/OFDR.Verify` → `PASS 11+，FAIL 0，SKIP 0`，退出码 0。
- 改 L1 契约：
  - `powershell -File devices/lga50/tools/check_contract.ps1` → `PASS 7，FAIL 0`，退出码 0。
- 改 GM-IX-CK v0.9（内部测试单页上位机，`products/gmix-lx/src/GmixCk.App`），在 `products/gmix-lx` 下执行：
  - `dotnet build GmixLx.sln` → 0 警告 0 错误；
  - `dotnet run --project src/GmixLx.Tests --no-build` → `PASS gmix-lx vendor+orchestration`，退出码 0；
  - 内部发布：`dotnet publish src/GmixCk.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o ..\..\releases\GM-IX-CK`。
- 提交说明中写明实际执行的命令与结果（可粘贴原文），不得只写"已测试"；未执行的命令要说明原因。

## 文档与口径

- 行为变更必须同步文档：产品线进 `docs/detection/` SRS/SDD（OCS 变体增量进 `docs/detection/ocs/`）与 `docs/contracts/` ICD；L1 契约升版并更新变更记录；文档地图 `docs/README.md` 同步。
- GM-IX-CK（内部测试）变更同步 `docs/gmix-ck/README.md`；不得写成产品级 SRS/SDD，也不得进入 detection 主线文档。
- 新增需求必须带编号、优先级、来源、验收方法；未确认项登记 TBD/T 编号，不得写死猜测值。
- 口径变更（字段、公式、CSV 列、峰判定）必须同步 ICD、SRS、SDD、夹具与验证用例，并在提交说明中明确。

## 夹具与数据

- 新增测试数据一律放 `tests/fixtures/{platform,gmix,lga50,ocs}/` 并提交；**禁止依赖 `bin/`、`obj/` 或开发者本机路径**。
- 夹具缺失应报 FAIL，不得改成 SKIP。
- 原始抓包与实机结果不入库；新增或替换时同步 `docs/data-assets.md`（字节数、SHA256、采集参数）。
- 新增验证用例时同步更新验证入口清单与对应 SDD 的测试资产表。

## 任务执行纪律

- 用户给出明确任务（采集、导出、执行某一步）时，只做该任务；**禁止自行附加分析、对比、诊断、优化等未被要求的动作**（2026-12-01 用户明确要求）。
- 是否继续下一步，只用原任务里写明的门槛与产物判据，不得用自造指标替代。
- 发现异常先报事实与影响，由用户决定是否深挖；不得先跑多轮分析再回报。
- 任务完成以产物齐全可复现为准（路径、命令、数量、退出码），不以"看起来合理"为准。

## 提交

- 提交信息格式：`<type>(<scope>): <一句话为什么>`，type ∈ feat/fix/chore/docs/test/refactor；一次提交只做一件可描述的事。
- 不提交 `bin/`、`obj/`、`.vs/`、`*.user`、日志、临时脚本；`.trae/rules`、`.trae/skills` 属于团队资产，需提交。
