# Phase D 重建剩余能力缺口与前置条件处理（DOC-D-REMAINING-001）· Gate R0 调查归档

- 基线：分支 `remediation/remaining-r0`，HEAD `e32671c`（R0 调查提交；其后为日志提交 `749349f`）
- 阶段：**Gate R0 PASSED**；负责人裁决 **APPROVED_WITH_CONDITIONS**（见 [DECISION-001.md](DECISION-001.md)）；**Gate R1 AUTHORIZED_TO_START**（协议冻结未完成）；Gate R2 / R3 `NOT_STARTED`；Gate R4 `NOT_READY`
- 结论：Phase D **`NOT_READY`**（详见 [integration/FINAL-READINESS-REPORT.md](integration/FINAL-READINESS-REPORT.md)）；54 项协议变更全部 `PROPOSED`，不得视为已批准
- 范围：本目录全部为只读调查产出与裁决记录，**未修改任何业务代码、Schema、迁移、测试或冻结协议**；D7 P0 安全修复与 D8 基线清理在各自独立分支进行

## 工作包与状态

| 编号 | 工作包 | 状态 | 缺口 | 协议变更提案 | 交付目录 |
|---|---|---|---|---|---|
| REM-001 | 计算字段体系 | `PLAN_SUBMITTED` | 18（GAP-CF-001～018） | 11（PCR-CF-01～11） | [REM-001-computation/](REM-001-computation/CURRENT-STATE.md) |
| REM-002 | Operation 完整业务写入 | `PLAN_SUBMITTED` | 15（GAP-REM002-01～15） | 9 变更点（PCR-REM002-001 · PC-1～9） | [REM-002-operation/](REM-002-operation/CURRENT-STATE.md) |
| REM-003 | BusinessModule 发布体系 | `PLAN_SUBMITTED` | 18（GAP-01～18） | 18 变更点（PCR-005 · PC-01～18） | [REM-003-publication/](REM-003-publication/CURRENT-STATE.md) |
| REM-004 | 导出能力 | `PLAN_SUBMITTED` | 14（GAP-EX-001～014） | 10（PCR-EX-01～10） | [REM-004-export/](REM-004-export/CURRENT-STATE.md) |
| REM-005 | UI Definition 适配与 C Runtime 集成 | `PLAN_SUBMITTED` | 17（GAP-UI-01～17） | 6（PCR-UI-01～06） | [REM-005-ui-adapter/](REM-005-ui-adapter/CURRENT-STATE.md) |

每个工作包目录均含 Gate R0 六件交付物：`CURRENT-STATE.md`、`GAP-ANALYSIS.md`、`IMPLEMENTATION-PLAN.md`、`DEPENDENCY-MAP.md`、`TEST-COVERAGE-ANALYSIS.md`、`PROTOCOL-CHANGE-REQUEST.md`。

## 集成文档（主控 D0 产出）

| 文件 | 内容 |
|---|---|
| [DECISION-001.md](DECISION-001.md) | **负责人裁决权威记录**：八项架构裁决（DEC-01～08）、Batch A/B/C、统一编号、R1 授权与出口条件 |
| [integration/DEPENDENCY-MAP.md](integration/DEPENDENCY-MAP.md) | 跨工作包依赖、权威定义源表、冲突 A–E 审查结论 |
| [integration/PROTOCOL-REGISTER.md](integration/PROTOCOL-REGISTER.md) | 全部 54 个协议变更点登记（状态均为 PROPOSED / 未批准） |
| [integration/PROTOCOL-CHANGE-LOG.md](integration/PROTOCOL-CHANGE-LOG.md) | 协议变更日志（按任务书第 5 节字段要求） |
| [integration/GATE-REPORT.md](integration/GATE-REPORT.md) | Gate R0 审核报告：完成项、证据、风险、阻塞、待裁决问题、下一步 |
| [integration/FINAL-READINESS-REPORT.md](integration/FINAL-READINESS-REPORT.md) | Phase D 启动就绪结论（NOT_READY）与 9 项必答问题 |

## 阅读顺序

1. 本 README → [GATE-REPORT.md](integration/GATE-REPORT.md)（先看结论与待裁决问题）
2. [FINAL-READINESS-REPORT.md](integration/FINAL-READINESS-REPORT.md)（就绪判断）
3. [DEPENDENCY-MAP.md](integration/DEPENDENCY-MAP.md)（谁依赖谁、是否冲突）
4. 各工作包 `CURRENT-STATE.md` → `GAP-ANALYSIS.md` → `IMPLEMENTATION-PLAN.md` → `PROTOCOL-CHANGE-REQUEST.md`
5. [PROTOCOL-REGISTER.md](integration/PROTOCOL-REGISTER.md) / [PROTOCOL-CHANGE-LOG.md](integration/PROTOCOL-CHANGE-LOG.md)

## 状态图例

`NOT_STARTED` · `INVESTIGATING` · `BLOCKED` · `PLAN_SUBMITTED` · `PLAN_APPROVED` · `CONTRACT_FROZEN` · `IMPLEMENTING` · `IMPLEMENTED` · `QA_PASSED` · `ACCEPTED`

当前：五个工作包均为 `PLAN_SUBMITTED`（调查完成、计划待批），协议变更全部为 `PROPOSED`（未批准、未冻结），实现为 `NOT_STARTED`。

## 下一步（需项目负责人决策，见 GATE-REPORT §6）

1. 批准 R0 调查结论并授权进入 **Gate R1 协议冻结**（范围见 GATE-REPORT §7）。
2. 对 8 项待裁决问题给出结论（共享表达式内核归属、Operation/Workflow 边界与端口归属、UI 双渲染路径裁定、导出 to-many 方案与同步先行、上游版本化范围、旧写入口调用者清理、BEP/Operation 字段授权旁路修复归属、陈旧构建产物清理）。
3. 在 R1 冻结前不批准任何业务代码实现（任务书 3.4）。
