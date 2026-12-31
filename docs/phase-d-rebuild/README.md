# Phase D 重建 D0 文档索引

本目录是 Phase D 重建（基线 `bdcb2d0`）的 **D0 架构与契约准备** 交付物，2026-12-29 经项目负责人书面批准（见 [D0-APPROVAL.md](D0-APPROVAL.md)）。**D0 通过不等于 D1 已启动**：D1 须先按 [ImplementationPlan 模板](agent-plans/IMPLEMENTATION-PLAN-TEMPLATE.md) 提交计划，经项目负责人确认后才能编码。

> 编号说明：本目录 ADR 使用 **`D-ADR-`** 前缀（`D-ADR-001`～`D-ADR-007`），避免与既有 `docs/adr/ADR-001`～`ADR-003` 冲突。
> 状态说明：本目录早期两份规划稿（`docs/Phase D 详细开发任务计划.md`、`docs/LowCodePlatform Phase D 详细开发任务计划.md`）已标记 **SUPERSEDED**，不得作为实施依据。
> 当前执行入口：请以 [Phase D/E 统一执行计划](DE-EXECUTION-PLAN.md) 为阶段顺序和单主线规则依据，以 [Phase E 产品化任务书](../phase-e/README.md) 为 E 阶段范围依据。2026-12-31 的 [DECISION-001](remaining/DECISION-001.md) 授权 Gate R1 启动，但没有批准业务实现；协议仍须经过 R1 冻结和负责人批准。

## 阅读顺序

1. [D0-APPROVAL.md](D0-APPROVAL.md) — 批准范围、不包含的内容、各阶段前置约束
2. [D0-BASELINE-REPORT.md](D0-BASELINE-REPORT.md) — 基线确定与验证证据
3. [D0-ARCHITECTURE-ASSESSMENT.md](D0-ARCHITECTURE-ASSESSMENT.md) — A/B/C 现状与缺口核查
4. [D0-DEPENDENCY-MATRIX.md](D0-DEPENDENCY-MATRIX.md) — 工程依赖方向与边界
5. [D0-ENGINEERING-BOUNDARIES.md](D0-ENGINEERING-BOUNDARIES.md) — D0–D6 工程边界（提案）
6. [D0-TEST-AND-CI-PLAN.md](D0-TEST-AND-CI-PLAN.md) — 测试门禁与 CI 要求
7. 架构决策：[adr/](adr/) `D-ADR-001`～`D-ADR-007`
8. 协议变更提案：[protocol-changes/](protocol-changes/) `PCR-001`～`PCR-004`
9. 风险与阻塞：[risks/D0-OPEN-ISSUES.md](risks/D0-OPEN-ISSUES.md)
10. 计划模板：[agent-plans/IMPLEMENTATION-PLAN-TEMPLATE.md](agent-plans/IMPLEMENTATION-PLAN-TEMPLATE.md)
11. [Phase D/E 统一执行计划](DE-EXECUTION-PLAN.md) — 单主线开发规则、D 阶段 Gate、E 阶段范围和跨模块接口目录
12. [Phase E 产品化任务书](../phase-e/README.md) — 应用中心、组织权限、工作流、工作台、AI、报表、CRM 示例和运维

## 文档清单

| 文档 | 内容 |
|---|---|
| [D0-APPROVAL.md](D0-APPROVAL.md) | D0 Gate 批准记录与边界 |
| [D0-BASELINE-REPORT.md](D0-BASELINE-REPORT.md) | 重建基线 `bdcb2d0`、父链与验证证据 |
| [D0-ARCHITECTURE-ASSESSMENT.md](D0-ARCHITECTURE-ASSESSMENT.md) | 各模块现状、缺陷证据与上游缺口 |
| [D0-DEPENDENCY-MATRIX.md](D0-DEPENDENCY-MATRIX.md) | 依赖矩阵与允许/禁止依赖 |
| [D0-ENGINEERING-BOUNDARIES.md](D0-ENGINEERING-BOUNDARIES.md) | D0–D6 工程边界 |
| [D0-TEST-AND-CI-PLAN.md](D0-TEST-AND-CI-PLAN.md) | 测试层次、CI 门禁与验收证据 |
| [adr/D-ADR-001](adr/D-ADR-001-module-definition-platform-definition.md) | 模块定义与平台定义的关系 |
| [adr/D-ADR-002](adr/D-ADR-002-publication-consistency.md) | 发布一致性与恢复 |
| [adr/D-ADR-003](adr/D-ADR-003-computed-fields.md) | 计算字段统一模型 |
| [adr/D-ADR-004](adr/D-ADR-004-operation-write-model.md) | 统一业务写入 |
| [adr/D-ADR-005](adr/D-ADR-005-ui-definition-runtime.md) | 统一 UI Definition 与 C Runtime |
| [adr/D-ADR-006](adr/D-ADR-006-field-type-registry.md) | 统一 Field Type Registry |
| [adr/D-ADR-007](adr/D-ADR-007-relationship-types.md) | 关系类型与发布范围 |
| [protocol-changes/PCR-001](protocol-changes/PCR-001-authorization-and-query.md) | 模块管理权限、字段用途与派生值 |
| [protocol-changes/PCR-002](protocol-changes/PCR-002-definition-publication.md) | 分阶段定义供给与只读版本绑定 |
| [protocol-changes/PCR-003](protocol-changes/PCR-003-operation-aggregate-write.md) | Operation 聚合写入与异步动作 |
| [protocol-changes/PCR-004](protocol-changes/PCR-004-c-ui-and-field-registry.md) | C 已发布页面接线与统一类型目录 |
| [risks/D0-OPEN-ISSUES.md](risks/D0-OPEN-ISSUES.md) | 阻塞、风险与审批清单 |
| [agent-plans/IMPLEMENTATION-PLAN-TEMPLATE.md](agent-plans/IMPLEMENTATION-PLAN-TEMPLATE.md) | D1+ 实施计划模板 |

## 上游整改（PCR）落地状态

《Phase D 重建前置条件整改任务书》（见 [docs/chatgpt-audit-phase-d/](../chatgpt-audit-phase-d/README.md)）定义的四个整改工作包已在分支 `remediation/pcr-001-004` 实施并逐项提交，交付文档在 `docs/remediation/PCR-001`～`PCR-004`：

| 任务书编号 | 内容 | 交付文档 | 对应 D0 提案 |
|---|---|---|---|
| PCR-001 | 管理权限边界 + 字段用途授权 | [docs/remediation/PCR-001](../remediation/PCR-001/ACCEPTANCE-REPORT.md) | D0 PCR-001 |
| PCR-002 | 统一业务写入模型（Operation create/delete、主从原子创建、旧写入口禁用） | [docs/remediation/PCR-002](../remediation/PCR-002/ACCEPTANCE-REPORT.md) | D0 PCR-003 |
| PCR-003 | 定义版本与发布一致性（已发布版本解析、纯读历史、显式供给点） | [docs/remediation/PCR-003](../remediation/PCR-003/ACCEPTANCE-REPORT.md) | D0 PCR-002 |
| PCR-004 | BQM 查询授权 + C 层统一编译管线 | [docs/remediation/PCR-004](../remediation/PCR-004/ACCEPTANCE-REPORT.md) | D0 PCR-001 / PCR-004 |

> 注意：D0 提案编号与整改任务书编号在 PCR-002/003 上互换，上表已给出映射。

## 当前分支与协作状态

- 当前唯一开发主线：`main`。单人开发期不创建 feature/fix 分支，不使用 PR；正式发布后再启用完整分支和 PR 流程。该操作方式由项目负责人最新明确要求确定。
- 当前 main 基线：`21ba5e4`；执行计划和 Phase E 任务书已追加到 main。
- 当前远程还有 4 个非 main 分支。两个分支无独有提交：`fix/a3-r5-department-context`、`fix/runtime-authorization-p0-p1`；`copilot/metadata-driven-platform` 仅多一个无文件变更的空提交；`security/pr3-runtime-authorization-remediation` 仍有 5 个独有提交，包含运行时身份/应用状态安全修复候选，审查和移植前不得删除。
- 当前 GitHub 连接未提供远程分支删除操作，因此分支清理尚未执行；不能把候选清单当作已删除结果。
- 最近一次 CI：frontend、backend build、E2E 通过；backend Query.IntegrationTests 失败，已定位到旧 records 写接口播种夹具收到 403，须迁移夹具并全量复跑。
- 当前 Phase D 状态：Gate R0 通过；Gate R1 可启动但尚未冻结/批准；Gate R2/R3 未开始；Gate R4 未就绪。54 项协议提案均需按 DECISION-001 对账和分批冻结。
