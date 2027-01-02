# Gate R2 总控状态表（唯一执行台账）

- 日期：2027-01-02
- 分支：`main`
- 状态：`IN_PROGRESS / NOT_READY`
- 权威范围：R1 冻结协议登记册中的 Batch A；R2-IMPLEMENTATION-PLAN.md
- 本文件用途：统一记录 R2 各工作包的**生产代码闭环状态**、协议阻塞和集中验收状态。
- 状态规则：代码/DTO/Schema/Parser/测试源码存在 ≠ Runtime 完成；测试源码存在 ≠ 测试通过；单测通过 ≠ 真实 PostgreSQL/API/E2E 验收通过。
- 验证策略：遵循负责人 2027-01-01 指令，开发期间不等待 CI；所有未执行检查明确标记 `NOT_RUN`，集中进入 R2-5。

> **当前结论：R2 尚未完成，不得进入 R2-5 集中验收，也不得宣称 Phase D 可交付。** 当前主要阻塞不是缺少更多 DTO/Schema/Parser，而是若干功能尚未形成端到端生产执行链，以及已批准协议尚未全部落实为生产实现。

## 0. 总体状态

| 工作包 | 状态 | 已有生产能力 | 主要未完成项 | 是否可关闭 |
|---|---|---|---|---|
| R2-0 基线 | `IMPLEMENTED / NOT_VERIFIED` | 旧记录/关系写入口固定拒绝；Operation/BDM 事务端口；基线文档 | main 全量构建、测试、真实 PG 与 HTTP 基线尚未集中执行 | 否，等 R2-5 |
| R2-1 表达式 | `PARTIAL / DISPLAY_PATH_IMPLEMENTED_NOT_VERIFIED` | 独立 Contracts/Engine；V1 迁移；V2 AST/Registry/类型/依赖图；Definition 1.1 computed validator + immutable snapshot；BQM display 的 A3 → Engine → typed Result 生产链已接通 | 真实 PG/HTTP 集成验收；snapshot_id pin 核验；relationship/aggregate 跨实体依赖；完整类型/精度/历史兼容回归；Operation/BEP business mode 与 query/stored 继续 fail-closed | 否 |
| R2-2 Operation | `PARTIAL / IMPLEMENTED_AND_VERIFIED_SLICES` | CRUD/主从创建；child_update/delete/replace 专用事务 Runtime；Workflow Task DEC-05 双阶段 A3 字段授权、审计脱敏、Outbox 加密与结果 read 投影；Business Action pinned-BEP 与 operation_sequence executor/receipt/compensation；BEP Succeeded/Rejected/Failed/OutcomeUnknown 回写父 Operation | 当前 CI 的 Operation unit/PG 测试已通过；关系 link 写入仍无获批 Operation 替代类型，其他 REM-OP-009/审计与 R2-5 集中验收仍未关闭 | 否 |
| R2-3 BusinessModule | `PARTIAL / IMPLEMENTED_AND_VERIFIED_SLICES` | A3-protected Draft/save/validate/compile-preview/history/publication/activation reads; canonical hash; immutable publication/activation repositories; exact entity/storage_mapping/relationship/ui_definition/operation/bep/workflow reference adapters (newest increments NOT_VERIFIED) | computed_field/query_definition/permission_definition adapters remain fail-closed; publish API/job orchestration, executable compile artifact and runtime module loading remain incomplete | 否 |
| R2-4 UI Runtime | `PARTIAL / IMPLEMENTED_AND_VERIFIED_SLICES` | 唯一 RenderPlan 生产渲染链；组件 Registry；list/create-form adapter；BQM field_permissions sidecar and bound list/form/detail projection; BusinessForm typed controls; visible_when; display_rules target/effect/ABI projection and restrictive merge | Exact ConditionRef provider, Query versioned resolver, create-form permission metadata binding, relationship field-permission projection and detail/form locator remain incomplete; no whole R2-4 sign-off | 否 |
| R2-5 集中验收 | `NOT_STARTED` | 验收范围已定义 | 后端/PG/API/前端/Playwright/CI/安全复核均需集中执行 | 尚不可开始 |

## 1. 防止重复工作的执行规则

以下规则从本次盘点起生效：

1. **先闭环再扩展定义层。** 已有 DTO、Domain、Parser、Schema、vectors 不再作为默认开发目标。只有发现明确且可复现的协议缺陷时才允许修改这些文件。
2. **每个任务必须指向一个生产调用链缺口。** 任务描述必须列出入口、调用者、服务、端口、持久化/事务、授权点、错误行为和测试证据；不能只写“补充支持某 operation kind”。
3. **不重复实现已有能力。** 开始任务前先检查本表及对应 SOURCE-MAP；已存在的能力只做接线/复用/修复，不另建第二套实现。
4. **未落地协议不得推测。** 任何涉及资源/动作授权、版本身份、canonical hash、条件 target/effect、Query 参数绑定等已批准但尚未实现的语义，生产入口一律 fail-closed，并登记协议阻塞。
5. **完成状态必须有证据。** 生产链完成需要实现位置与调用链证据；功能完成需要测试覆盖；验收通过需要真实执行结果。未执行测试统一记 `NOT_RUN`。
6. **每次提交只解决一个可验收的纵向切片。** 不再以大量零散 Schema/Parser 小提交累计“进度”；一个切片应从 API/consumer 进入，贯穿授权、事务、持久化、审计/事件和测试。
7. **不得因 R2-5 延后而降低安全要求。** 生产功能实现阶段仍需静态检查和必要的小范围验证；仅将完整回归/CI 延后。

## 2. R2-0 基线

### 已完成（源码层）
- 旧 records/relations 写入 API 固定拒绝，旧配置开关已移除；前端旧 RecordApiAdapter 写操作本地拒绝。
- Operation create/update/delete 通过 Operation Runtime；Operation 使用 BusinessData 的事务写端口，BusinessData 负责 mapping、引用校验、规范化、删除策略与持久化。
- Operation/BDM 使用调用方相同 PostgreSQL connection/transaction 的 ambient transaction scope。
- Query/E2E fixtures 已迁移到受控播种或 Operation 写入路径。

### 未完成
- R2-5 统一构建/测试与 HTTP 负向验收。
- 真实 PostgreSQL 下 Operation + BDM + audit/outbox 故障回滚、取消、并发等路径尚未集中复验。

**关闭条件：** R2-5 的基线构建、旧入口固定拒绝、事务原子性、并发/幂等真实 PG 测试全部通过。

## 3. R2-1 共享表达式内核

### 已有实现
- `Platform.Expressions.Contracts` 与 `Platform.Expressions.Engine` 独立工程。
- Operation V1 Parser/TypeChecker/Evaluator 已迁移到共享 Engine；Operation.Domain 保留兼容门面，Workflow 直接消费 Engine。
- V2 AST、函数 Registry、类型检查、求值、Money/Quantity 内部强类型、依赖图与预算能力已有实现增量。
- Definition entity schema 1.1.0 与 ComputedFieldDefinitionValidator 已接入发布校验；发布时构建并原子持久化 computed_definition_snapshot。
- BQM QueryRuntime 已接通 ComputedFieldDisplayProjector：精确版本快照校验 → A3 本地依赖 read+compute 授权/record scope → Engine 求值 → ComputationProtocol 1.1 typed Result；display 不落库、不参与 filter/sort/aggregate。
- Function Registry 作为固定嵌入资源加载；snapshot 固定 registry version/hash 与 engine semantic version，BQM 消费时再次校验。
- Money/Quantity 强类型算术、null 三值语义、typed scalar equality、固定 Registry 函数覆盖及边界测试源码存在；测试尚待集中执行。新增 BQM 真实 PG + HTTP 集成测试源码，尚未执行。

### 未闭环项
- R2-1.5：本地依赖 display 路径已调用 A3；relationship_path/aggregate_ref 跨实体依赖解析与逐实体 record scope 尚未实现；Operation/BEP business-mode consumer 未接入。
- R2-1.6：Definition/BQM display 源码链已接通；真实 PostgreSQL + HTTP 验收、snapshot_id 外部 pin 语义核验、历史纯读/Registry 漂移测试仍待完成。
- R2-DEC-01：typed Result 1.1 已进入 BQM display 响应；Money/Quantity 的真实 PG 端到端用例、历史协议兼容和完整类型矩阵仍待验收。
- V1 历史兼容、V2 类型/精度/预算、真实 A3 权限负向尚未集中执行。

### 下一步唯一任务方向
先完成 BQM computed display 的真实 PostgreSQL + HTTP 纵向验收，覆盖发布快照、A3 依赖拒绝/record scope、typed Result、不落库及禁止 filter/sort/aggregate；随后补齐 relationship/aggregate 快照解析和 Operation business-mode 的授权/事务闭环，保持 query/stored fail-closed。

**关闭条件：** V1 兼容回归、V2 vectors/类型矩阵/预算、真实 PG + HTTP A3 read/compute 负向、Definition 快照一致性及 BQM display 集成全部通过。

## 4. R2-2 Operation（当前关键路径）

### 4.1 已有生产能力
- 单记录 create/update/delete 统一走 Operation Runtime。
- BusinessData write port 与 Operation 事务 scope 共用事务；mapping、reference、validation、delete policy 和业务记录写入由 BusinessData 执行。
- 主记录 + 子记录创建的既有 `child_collections` 路径存在；父记录锁定、父实体 PDP/记录范围授权和外键注入已有实现。
- Operation 幂等、并发、审计、Outbox 基础设施已存在；Outbox event-type router 与 Workflow consumer 已接入。
- `child_update` 与 `child_delete` Runtime 首切片均已提交但未验证；`replace_child_collection` 已新增独立 handler，包含完整集合差异、逐项 A3/record scope/field policy、BDM 同事务写入、关系 delete_policy、父版本 touch 与测试源码。replace 已复用 BusinessData 平台固定 `MaxChildrenPerRequest=200`，按锁定现存子记录 + 显式 create 数跨 relationship 累计限制；所有 PostgreSQL 测试未执行。
- Workflow store 的实例锁回调已使用同一连接/事务；此能力只保证 Workflow 自身事务，不代表 Workflow 动作已经由 Operation 受理。
- BEP read 的 A3 entity PDP、record scope、field projection/compute 用途限制已有接线；Resume 会重新授权并重读成功 read 节点。

### 4.2 关键未闭环项
| ID | 功能 | 当前断点 | 必须完成的生产闭环 |
|---|---|---|---|
| OP-AGG-01 | 子记录 update/delete/replace collection | 三种 Runtime 路径均已有源码；replace 已实现全量替换、published delete_policy、父版本 touch 与固定 200 条受影响子记录上限 | 真实 PostgreSQL 验收逐子记录授权/版本、BDM 同事务、整批回滚、审计/Outbox、安全重放与 parent version concurrency；DEC-03 未验证前不关闭 |
| OP-WF-01 | Workflow Start/Task Action | 精确 Workflow/Task target、A3 entity/record scope、pinned task InputSchema、action rules、受理/幂等/审计/Outbox、consumer durable receipt 与 Operation execution 终态回写；DEC-05 显式 workflow_only/entity_field binding、双阶段 A3 write 授权、当前策略重检、定义版本绑定、审计脱敏、Outbox 加密及 API 结果 read 投影均已接线 | 真实 PostgreSQL B5 acceptance/consumer、WriteOnly 投影、审计/Outbox 无明文泄露与幂等重放已在 CI run 53303344891 通过；仍待 R2-5 集中安全验收 |
| OP-BA-01 | Business Action | pinned BEP binding、operation_sequence acceptance/consumer/executor/receipt/replay/compensation 与 Operation parent finalization 已接通；BEP terminal status Succeeded/Rejected/Failed/OutcomeUnknown 按稳定 result code 回写父 execution；Running 保持 retryable；终态重放只 ack 不重复执行 | Operation unit/真实 PostgreSQL 178/178 在 CI run 53303344891 通过，覆盖 BEP 失败父级终态与幂等重放、sequence receipt/compensation；仍需 R2-5 对异常恢复、Outbox/audit 原子性和所有失败分支集中验收 |
| OP-AUTH-01 | REM-OP-009 目标授权 | Workflow Task Action 与 Business Action 已在 Operation acceptance 对目标实体/记录执行 A3；Workflow consumer 重新检查任务/实例访问；旧关系写入口固定拒绝 | 关系 link 写入尚无 Operation 替代类型；剩余目标类型/动作需按冻结 REM-OP-009 逐项验收，不得以 principal context 代替 PDP |
| OP-AUDIT-01 | 子记录/动作事件完整性 | Workflow/Business Action 受理与 consumer 完成/失败已有 Operation audit；child update/delete 已有子事件输出路径 | 集中验收子记录逐对象审计、关系写入替代路径、consumer retry/dead-letter 及跨模块事件原子性；不得把源码存在标记为通过 |

### 4.3 特别澄清：主从创建与聚合变更不能混为一谈
历史 REM-002 `CURRENT-STATE.md` 明确记录：主记录 + 子记录创建已实现；子记录 update/delete/replace collection 当时未实现。R2 已提交 child_update/child_delete 首切片，并于 2027-01-02 新增 replace Runtime first slice；三者均未验证。**create child collection 是已有窄能力，replace 已接入平台固定 200 条受影响子记录上限，仍待真实 PostgreSQL 验收。** 后续不得再次为已存在的主从创建重复造模型。

### 4.4 R2-2 执行顺序

1. child_update/child_delete Runtime 首切片均已存在；下一步只做静态调用链复核，确认 A3、parent/child record scope、expected_version、BusinessData 同事务、audit/outbox 和整批回滚，没有证据的地方不重复造代码。
2. replace_child_collection 已接入平台固定 200 条受影响子记录上限；下一步复核静态调用链并在 R2-5 真实 PostgreSQL 集中验收。
3. Workflow Start/Task Action acceptance、durable consumer receipt、Operation execution Succeeded/Failed 终态回写和审计源码已接通；DEC-05 task input field-usage binding 已有纵向实现，当前只修复静态/CI 暴露的具体问题并补齐验收证据，不再重复实现字段绑定。
4. Business Action pinned BEP binding acceptance/consumer、BEP instance execution-id 幂等和 Operation start execution finalization 已接通；operation_sequence acceptance/consumer、step receipt、forward execution、reverse compensation 与 parent finalization 源码已接通；待集中验证通过前不得将该能力视为可发布。
5. A3 task input field-usage mapping 已按已批准 R2-DEC-05 接入：Workflow Task 每个输入属性显式绑定 workflow_only/entity_field；entity_field 固定 entity/version/field/write，acceptance 与 consumer 均执行当前 A3 记录范围/字段写授权；只读/计算/system_column/relation_table 字段拒绝；consumer 使用父 Operation 的授权 action 重检；审计脱敏、Outbox 加密及 API 结果按当前 A3 read 投影已接入，并新增 PostgreSQL 验收测试源码。当前 IMPLEMENTED_NOT_VERIFIED，详见 [R2-2-WORKFLOW-TASK-FIELD-AUTH-BLOCKERS.md](R2-2-WORKFLOW-TASK-FIELD-AUTH-BLOCKERS.md)。
6. 当前 CI run 53303344891 已通过后端构建、Operation unit/PG、Workflow/BusinessData/Definition/Query/UI PG、前端和 Playwright；R2-5 仍需按完整矩阵集中验证父子原子性、授权、幂等、并发、故障恢复、审计/Outbox。
7. 不再新增聚合 Parser/Schema/vectors，除非纵向实现暴露出具体、可证明的冻结协议缺陷。

### 4.5 2027-01-02 child_update 首切片进度（未验证）

- 当时已提交 Runtime 入口放行 `child_update` 和 `child_delete`；replace 的入口与专用 handler 后续在 §11.22、§11.31 完成接线。
- 已新增 child update 执行方法：锁父记录并按显式 parent action 调 A3；锁子记录、核验 relationship FK 归属和子版本；按显式 child update action 调 A3；按实际 patch 字段执行记录/字段写授权；调用 BusinessData write port 更新。
- 子结果通过现有 ReplayOutputProjector 按 relationship 的 child FieldPolicy 投影；每个子记录/定义事件生成 child aggregate Outbox envelope；audit/execution/idempotency/outbox 在 Operation 事务内提交。
- 已补 aggregate idempotency replay 的父/子 A3 重授权、children 输出投影及子事件目标识别；若事件不能唯一匹配已授权子实体则 fail-closed。
- 已新增真实 PostgreSQL 集成测试源码：正向双子更新、幂等重放、第二条子记录 stale version 导致首条更新和所有 Operation 事务记录整体回滚；新增 parent/child record-scope 不可见时分别返回 403 且 BusinessData 不发生写入的负向测试。
- 目前仍是**未验证代码**：未执行 backend build、单测、PostgreSQL integration 或 CI。首切片对包含父侧 effects/state_transitions/preconditions/invariants/rules 的 child_update 定义明确返回 501，不静默忽略；后续必须基于冻结语义补齐或记录协议解释缺口。
- 代码提交：`8b9aff57`（错误码）、`afede737`/`82bf2e32`（Runtime）、`0e814573`/`0d56fe35`/`d379955a`/`6ec8f861`（重放授权与投影）、`d97f98fb`/`35bb438e`/`9431939d`/`000bfa60`/`804aa9a1`/`2cbf9b3d`、`4474c0a1`、`2bb2cdcc`、`929e7ed7`、`f92147d9`、`2540d43c`、`b392f3f5`、`58b0090b`（集成测试）。

### 4.6 2027-01-02 child_delete 首切片进度（未验证）

- 已接入 `child_delete` 专用 Runtime handler：父/子显式 A3 action、父版本和子版本检查、子记录归属校验、BusinessData 删除端口同事务执行。
- `delete_mode` 的 restrict/cascade override 当前 fail-closed；仅接受默认 BusinessData soft-delete 路径。BusinessData 对被删子实体自身的已发布 outgoing relationships 执行权威删除策略，Operation 不复制删除策略。
- 输出使用最小 `{record_id, deleted:true}` 子记录回执；ReplayOutputProjector 已支持该封闭回执形状。重放时区分 active/deleted child，重新检查子记录范围和事件投影策略。
- 已新增真实 PostgreSQL 集成测试源码覆盖多子删除、第二条子版本冲突整批回滚、软删除版本变化、Outbox 事件和幂等重放；显式 restrict/cascade override 返回 501 且无持久化副作用；新增跨父记录伪造子 ID 删除返回 404、父/子 record-scope 不可见时分别返回 403 且子记录保持 active 的负向测试；新增重复 child id 输入返回 422 且无 Operation 持久化副作用；成功删除后收紧 A3 record-scope、幂等重放必须返回 403 且不增加任何持久化记录的回归测试；尚未执行。



**R2-2 关闭条件：** 三类关键能力均有完整生产调用链；真实 PG/API 验证父子原子性、授权、幂等、并发、故障恢复、审计/Outbox；所有不支持动作仍明确拒绝。

### 4.7 2027-01-02 Workflow Operation acceptance 首切片进度（未验证）

- `OperationRuntime` 已注入 Operation-owned `IWorkflowActionPort`；Workflow 模块提供 `WorkflowActionPort` 实现。
- `workflow_start`：在 Operation 受理前解析已发布 Workflow 精确版本（请求未指定时固定当前 published version），写 `workflow.start.requested` Outbox payload（application/workflow/version/target/input/execution/idempotency/correlation）。
- `workflow_task_action`：解析 task/instance 目标，校验 application/workflow/version/target entity，验证 task id 与 task expected_version；按 `workflow_binding.action` 生成 `workflow.task.action.requested` payload。 Task target resolver 与 WorkflowRuntime 对齐：当前可见候选角色/部门可执行任务，不额外要求 instance owner/manager 访问权。
- 两种动作均在同一 Operation 事务中写 Accepted execution、Completed idempotency record、audit、Outbox；关联业务记录若存在，先做 A3 record-scope precheck，再在事务锁内复核并比较调用方提供的顶层 expected_version；若 concurrency_policy 要求版本，则必须提供 expected_version 且必须存在关联记录。Workflow 自身状态仍由既有 Outbox consumer 在独立事务执行，不宣称跨 Runtime 原子提交。
- 幂等 replay 在重新授权后返回原 Accepted execution，不重新创建 Outbox；task action replay 不用已变化的 task version 误判原请求为新冲突。
- Task Action 输入按 action 严格区分：complete 才能带 task input，reject 才能带 reason，transfer 才能带非空 UUID to_principal_id，claim 不接受这些附加字段；未知/不适用字段在受理前拒绝。
- 已添加 B5 集成测试源码覆盖 workflow_start 固定版本/陈旧业务记录版本拒绝/幂等重放/consumer 成功终态；workflow_task_action claim/complete/reject/transfer、pinned Task InputSchema 正负向校验、动作不适用字段拒绝、任务版本冲突与幂等重放；普通 Task candidate（非 instance owner/manager）通过 Operation claim；受理后任务被另一候选人并发领取时 consumer non-retryable failure→Operation Failed→失败结果幂等重放；未执行。
- 当前明确未闭环：action effects/state_transitions/custom domain_events 仍 fail-closed；preconditions/rules/invariants 已通过 A3-filtered compute view 在受理事务内执行，拒绝结果写入 execution/idempotency/audit 并支持幂等重放；DEC-05 task input 字段用途绑定已实现（见 §4.5/独立 blockers 文档），但其 B5 真实 PostgreSQL 与 consumer 端验收尚未执行；Workflow consumer 成功/不可重试失败现已分别把 Operation execution 终结为 Succeeded/Failed 并追加审计，retryable failure 保持可重试状态。上述问题不能标记为完整 REM-OP-004 验收。
- 代码提交：`9f16569f`（注入 port）、`b9220b9d`（Workflow acceptance/outbox）、`3a38ab36`（nullable audit target）、`d0fb5212`（replay 前目标授权）、`ac8991b7`/`3713eb5e`（输入/版本校验）、`d118dc5f`/`0e16f04a`/`61a8d3db`/`73dfe2b9`/`085998f7`（B5/构造注入测试源码）、`75a17d61`/`29522276`/`4d9dba9f`（pinned task input schema 接线与校验）、`51bf87ca`/`acf5aed0`/`8a569aac`/`26ae6648`/`1f19711f`/`a646b084`/`3ea6b02e`/`f2340479`/`bf4b7745`/`24770e29`/`983202c7`、`fe997441`、`4a1904c6`、`5c3595e5`/`bbc01785`/`186e8cc1`/`7f3b5e49`/`1b37addb`/`991c9995`/`ed573b28`/`445edfad`/`092faab4`/`6c3e5505`/`e90bfb8f`/`ca9a0358`/`44e1e721`（Workflow consumer 终态与审计、Task candidate 授权对齐、动作输入约束/非空 UUID 校验、complete/reject/transfer 正向、pinned input 正负向、不同候选人并发领取冲突、start/task 成功/失败重放 E2E 测试源码）、`be114186`/`23fd6c6d`/`69b0db5b`/`38dfe375`（unsupported reject/compensate fail-closed + 负向测试）、`6d9e4d8f`/`c08f8a38`/`f98f77d2`/`c601e33f`/`02bf3798`/`68df405c`/`843c2a3e`（A3-filtered action rule evaluation、rejected idempotent replay 与测试源码）。


- Follow-up hardening: `IWorkflowActionPort` now binds exact Workflow resolution to both application UUID and application code; acceptance and consumer pass the authoritative application UUID.
- Workflow Outbox consumer reloads the exact published parent Operation definition and compares the event's operation_kind/workflow_id/workflow_version/action against its immutable WorkflowBinding before execution. Invalid accepted envelopes are terminally finalized; retryable failures remain retryable.
- Added PostgreSQL test source for a tampered workflow_id Outbox payload and cross-application lookup rejection; not yet run.

### 4.8 2027-01-02 Business Action BEP 首切片进度（未验证）

- `business_action` Runtime 已允许 `action_binding.type=bep`，在 Operation 事务内完成 target A3/record-scope 授权、精确 published BEP version 解析、Accepted execution + idempotency + audit + `business_action.execute.requested` Outbox 原子提交。
- Outbox consumer `BusinessActionOutboxEventHandler` 重新加载精确 published Operation definition，核对 BEP binding、application、execution id、input hash 和 server-built target context，重建 active principal 后调用 `IBepRuntime.StartAsync`。
- `operation.bep_instance.operation_execution_id` 新增唯一部分索引；BepRuntime 在重投时读取/恢复同一实例，存储层 `ON CONFLICT` 防止并发重复创建。BEP 的 API/manual start 使用 NULL，不改变原行为。
- 新增 migration `015_bep_operation_execution_idempotency.sql`，Operation integration database 已纳入该迁移；新增 BepRuntime 重复 start、B5 Business Action outbox delivery 测试源码；新增断言受理后、Outbox consumer 执行前不存在 BEP instance 的异步边界测试；新增篡改持久 Outbox 的 pinned BEP version 后 consumer 必须拒绝启动、将 Operation execution 终结为 Failed、追加审计并幂等重放失败结果的负向测试；`failure_policy=reject` 与 `compensate`/manual_recovery 仍在受理前 501 fail-closed 且无持久化副作用；**均未执行**。
- BEP action 的 preconditions/rules/invariants 已在 A3-filtered compute view 上执行，拒绝结果与 idempotency/audit 同事务落地并可重放。
- operation_sequence binding、逐步 input/output mapping、durable receipt、fail/reject/逆序 compensation 已实现并通过当前 Operation unit/PG 测试；BEP 已将 Succeeded/Rejected/Failed/OutcomeUnknown 分别回写父 Operation execution/audit，Running 保持 retryable，终态重放不会再次启动 BEP。仍未闭环的是 R2-5 全矩阵验收及 relation link 写入替代协议；OutcomeUnknown 后的人工恢复/后续 reconciliation 仍需单独验证。

## 5. R2-3 BusinessModule

### 已有实现
- Contracts、Schema validation、精确引用检查、Draft Compiler/Preview 元数据。
- PostgreSQL Draft Repository 与 migration 014；revision 乐观并发、创建竞争、发布/归档行不可变性保护的测试源码已存在。

### 协议阻塞（不可由实现者自行决定）
1. REM-BDM-015 module:create/edit_draft/validate/publish/activate/read_draft/read_history/read_publication 逐动作授权不在当前 A3 ResourceAuthorizationRegistry 中；不能粗暴映射为 application.admin。
2. R2-DEC-07 已批准并已实现 canonical content hash、服务端复算、schema 1.1.0 与跨语言 vectors；编译/测试尚未执行，不能标记完整性验证通过。
3. Published module snapshot、activation pointer、精确版本读取和 Runtime resolution 的协议依赖尚未闭合。
4. Compile Preview 仅生成确定性草稿绑定/引用元数据，不是可执行应用或正式发布产物。

### 可做与禁止
- 可继续做不依赖上述阻塞的 Draft 内部一致性、Schema vectors、revision/并发、精确引用诊断。
- 不得开放普通业务主体管理 API，不得启用 Published/Activation/Runtime resolution，不得以 PlatformAdmin-only 临时接口替代 A3 逐动作授权。

**关闭条件：** 上述协议变更正式批准并实现；真实 PG 授权/并发/不可变性验收；Published 工件可按不可变精确版本解析。

## 6. R2-4 UI Runtime

### 已有实现
- `RuntimePageHost → compileRuntimePlan → RenderPlanRenderer` 为唯一生产渲染链；Preview 与 Production 共用编译入口。
- `data.business_list`、`form.form`、`detail.detail` Registry/组件存在；list offset 分页和显式 Interaction submit 已有实现。
- D5 纯函数 `toBusinessModuleUiDefinition` 仅支持 list 与 create-form，输入要求精确快照。
- `visible_when` 经统一 evaluateCondition；Preview/Runtime 可注入同一 ConditionRef resolver，缺失/失败 fail-closed。
- 后端 CompilePreview 已明确为 validation-only，不伪称 RenderPlan 预览。
- `presentation.display_rules` 已进入 RenderPlan，并由唯一 RenderPlanRenderer/LayoutNodeRenderer 路径执行；target 解析为全 View 范围唯一 node id/component id，show/hide 与 disabled/required/readonly ABI 投影采用限制优先合并；show/enable 作为正向 gate，hide/disable 优先；resolver 缺失/异常 fail-closed。C8 测试源码覆盖预览/生产一致性、target 歧义、ABI 投影与失败闭合，尚未执行。
- 2027-01-02 编译器 fail-closed 修复提交：`91444d6b2d573cad653a2eb7f9207dc7f95eb18d`；未运行前端测试/构建，仍标记 `NOT_RUN`。

### 未闭环项
1. D5 adapter 仍未接入生产页面加载：R2-3 没有已批准 Published module snapshot/activation/精确读取端口，不能从 Draft/latest 拼接生产页面。
2. Query Definition 的持久化/发布契约属于 Batch B；当前不能证明 query_code@query_version 指向不可变 published artifact，生产数据绑定必须 fail-closed。
3. `presentation.display_rules` 已实现稳定 target 解析、effect ABI 投影和限制优先冲突合并；未验证前端测试/构建。
4. Detail record-id 定位、form query/update 参数映射、workspace、完整 filter/sort/selection 语义缺少协议或实现。
5. 字段权限状态通道及其 Hidden/Masked/Readonly 等 UI 投影未完整闭环。
6. RenderPlan 深度一致性、真实 API 与 Playwright PC/Mobile 尚未集中执行。

**关闭条件：** 在协议允许范围内完成 Published 工件加载接线；display rules 仅在语义冻结后实现；真实 API + PG + Playwright 验证 Preview/Production 同一 RenderPlan 和授权行为。

## 7. R2-5 集中验收清单（目前全部 NOT_RUN）

| 类别 | 必须执行 | 状态 |
|---|---|---|
| Backend | solution build；所有 Unit/Integration tests；无弱化断言 | `NOT_RUN` |
| PostgreSQL | 使用真实 PostgreSQL 验证事务回滚、并发、幂等、revision、不可变性 | `NOT_RUN` |
| HTTP/API | 正向/负向授权、旧入口固定拒绝、错误码、版本冲突、取消与恢复 | `NOT_RUN` |
| Frontend | typecheck、lint、unit tests、production build | `NOT_RUN` |
| E2E | Playwright PC/Mobile；真实运行时页面、Operation、Workflow、UI 权限 | `NOT_RUN` |
| CI | GitHub Actions 全量结果 | `NOT_RUN` |
| Security/Architecture | A3 唯一授权、字段用途、跨层依赖、无第二 Runtime/SQL 写路径 | `NOT_RUN` |

不得提前将源码存在或旧阶段历史测试结果填入本轮验收结果。R2-5 只在 R2-1 至 R2-4 的可实施生产能力达到代码完成、协议阻塞已清楚隔离后启动。

## 8. 权威文档与冲突处理

| 文档 | 作用 | 使用规则 |
|---|---|---|
| `R2-IMPLEMENTATION-PLAN.md` | R2 总计划、范围与执行策略 | 作为范围/顺序权威 |
| `R2-1-SOURCE-MAP.md` | 表达式内核源码映射与子阶段 | 作为 R2-1 技术细节权威 |
| `R2-3-PROTOCOL-BLOCKERS.md` | BusinessModule 协议阻塞 | 作为 R2-3 阻塞权威 |
| `R2-4-SOURCE-MAP.md` | UI Adapter/Runtime 源码映射 | 作为 R2-4 技术细节权威 |
| `R2-2-BUSINESS-ACTION-SEQUENCE-BLOCKERS.md` | Business Action operation_sequence 语义缺口 | 未获协议澄清前保持 fail-closed |
| `R2-2-WORKFLOW-TASK-FIELD-AUTH-BLOCKERS.md` | Workflow Task InputSchema 属性与 A3 field usage 绑定缺口 | 未获协议澄清前不推断 property→field_id |
| `R2-PROTOCOL-GATE.md` | R2 跨工作包协议决策总表 | 统一登记未批准协议门禁，防止跨层猜测 |
| `REM-002-operation/CURRENT-STATE.md` | Operation 历史基线及主从创建能力 | 需结合 R2-IMPLEMENTATION-PLAN 2027-01-02 增量阅读；历史基线不覆盖后续新增代码 |
| `R1-PROTOCOL-REGISTER.md` + 已批准 PCR/DEC | 冻结协议权威 | 优先于任何实现注释/临时方案 |

如文档状态冲突，以当前 main 源码和已批准冻结协议为准；先修正台账，不可通过修改文档掩盖代码缺口。

## 9. 当前盘点结论与下一动作

- 已确认之前重复工作的根因：大量增量集中在聚合 DTO/Domain/Parser/Schema/vectors，Runtime 尚未接线；定义层工作被误当作 R2-2 进度。本轮停止扩展这些定义层文件，转而完成 Workflow/BEP 的 Operation acceptance、Outbox consumer、幂等和执行终态回写。
- 本轮新增的 Workflow Start/Task Action、Business Action pinned BEP、A3-filtered action rules、规则拒绝幂等重放、consumer finalization 都有源码与 PostgreSQL 集成测试源码；**尚未编译或执行**。
- 主记录 + 子记录创建是既有窄能力；child_update/child_delete 已有专用 Runtime 首切片；replace_child_collection 仍协议阻塞。不得重新造主从创建模型。
- 本轮已静态复核 child_update/delete 的事务入口与专用 handler：父记录 FOR UPDATE/版本复核、显式 parent PDP、逐关系解析、逐子记录锁/归属/版本、child-specific PDP/record-scope、BusinessData 同事务写入/删除，以及 execution/idempotency/audit/outbox 同事务路径均存在；新增父/子 record-scope、跨父 ID、重复 ID、权限收紧后重放测试源码。该结论仅为源码核查，不代表测试通过。
- 本轮补齐 Business Action consumer 的关键负向证据：持久 Outbox binding 被篡改时拒绝启动、终结失败并审计；受理阶段不创建 BEP instance，只有 consumer 才启动。下一纵向工作继续核对 Workflow consumer 的 retryable/non-retryable 终态与审计一致性；不再增加聚合定义层字段。对 R2-PROTOCOL-GATE.md 中受阻语义继续保持 fail-closed，需要决策时提交清晰 PCR/DEC 草案，不自行批准或实现私有语义。
- R2-5 仍全部 NOT_RUN。按负责人指令，当前不启动 CI、不等待 CI；待可实施代码完成且协议阻塞清楚隔离后，再统一进行构建、真实 PostgreSQL、HTTP、Frontend、Playwright、CI 与安全复核。


## 10. 2027-01-02 协议提案与后续实现增量

- 已新增 `R2-PROTOCOL-DECISION-PROPOSALS.md`，将 R2-PROTOCOL-GATE 中的阻塞拆为 R2-DEC-01 至 R2-DEC-13，逐项给出推荐语义、协议变更范围和验收条件。
- 提案目前均为 `PENDING`，没有擅自修改 R1 FROZEN 协议。未获负责人批准的功能继续 fail-closed；协议文档本身不等于生产实现完成。
- Workflow Outbox consumer 静态复核发现：Task Action 的 `workflow_id` / `workflow_version` 在消费端按可选字段读取，字段缺失或类型错误会被当作“未提供”，从而跳过对 pinned workflow identity 的核验。生产 acceptance envelope 本来就必须携带这两个字段，因此已收紧为必填、正版本并与锁内解析的 Task target 精确比较。代码提交：`eecd2e4f1402884326a40f8f5a3715d83dd954d6`。
- 该修复尚未编译或执行测试；必须新增/补齐 Outbox consumer 负向集成测试，覆盖缺失、错误类型、非正版本和 workflow identity mismatch。不能把本提交标记为已验证。
- 下一步继续做不依赖协议批准的生产链静态审计与具体修复；优先检查 Workflow consumer 是否对 Operation acceptance definition/binding 做完整的服务端一致性核验，以及 Workflow/BEP consumer retryable/non-retryable 终态是否与 durable receipt 原子一致。禁止重复扩展 DTO/Parser/Schema。

## 11. 2027-01-02 项目负责人批准 R2 协议决策

- 项目负责人已明确整体批准 `R2-DEC-01` 至 `R2-DEC-13` 全部推荐方案；批准记录与具体语义见 `R2-PROTOCOL-DECISION-PROPOSALS.md` §17。
- Gate R2 协议状态由 `PROTOCOL_BLOCKED` 转为 `APPROVED / IMPLEMENTATION_IN_PROGRESS`。这只解除“协议决策未批准”阻塞，不代表 13 项协议修订、Runtime 或验收已经完成。
- R1 登记册已增加批准增补；本次批准不扩展到 R1 Batch B/C 其他提案。与 R1 FROZEN 条目冲突时必须建立明确 amendment。
- 执行顺序：DEC-06/07/08 → DEC-03/04/05 → DEC-01/02 → DEC-09..13。先协议 Schema/vectors/Contracts，再 Runtime，再真实 PostgreSQL/API/E2E。
- 在对应协议修订与实现通过验收前，生产入口保持 fail-closed；禁止把“批准”误记为“已实现”或“已验证”。
- 下一切片：先核查 A3 resource/action registry 与 BusinessModule Draft/Publish 生产调用链，建立 DEC-06 的精确协议 amendment 与 vectors；随后实现 PDP 接线和逐动作负向测试。不得临时绕过 A3。

### 11.1 R2-DEC-06 A3 BusinessModule action registry — implementation slice (NOT_VERIFIED)

- 已扩展 A3 Contract constants 与 ResourceAuthorizationRegistry：新增 business_module resource type，注册 create/edit_draft/validate/publish/activate/read_draft/read_history/read_publication 八个动作。
- business_module.publish 与 business_module.activate 被标记为 high-risk actions，要求执行点重新评估，避免复用授权决策缓存。
- 已升级 resource-policy.schema.json 至 1.1.0，新增正向 publish/activate-deny 与未知动作拒绝 vectors。
- 新增迁移 016_a3_business_module_resource_authorization.sql，扩展数据库 resource/action CHECK 约束；不自动授予任何角色权限，保持未知 resource/action fail-closed。
- A3 MigrationRunner、Operation/Workflow/UI 集成测试数据库迁移序列及迁移 README 已纳入 016。
- 新增 Registry 单元测试、Migration PostgreSQL 测试源码与 ResourcePolicy API 正/负向测试源码。
- 未执行编译、单元测试、真实 PostgreSQL 或 API 集成测试；此切片状态为 IMPLEMENTED_NOT_VERIFIED。BusinessModule Draft/Publish 端点目前仍须完成 A3 PDP 接线，不能因为策略词汇已注册就开放未经授权的 API。

### 11.2 R2-DEC-07 BusinessModule canonical content hash — implementation slice (NOT_VERIFIED)

- 新增 BusinessModuleContentHasher，按 RFC 8785/JCS 方向对对象属性排序、保留数组顺序、规范化 IEEE-754 数值表示、排除根级服务元数据并计算 SHA-256。
- 对重复 JSON object property 与非有限数值拒绝；哈希格式固定为 sha256:<lowercase hex>。
- Draft service 与 PostgreSQL repository 均服务端复算 content_hash；仅检查客户端提交的 hash 格式已不再足够。
- BusinessModuleDefinition Schema 增加 R2-DEC-07 canonicalization 扩展元数据。
- 新增测试覆盖对象 key 顺序不敏感、根级服务元数据排除、业务字段/数组顺序敏感、数字规范化、重复属性拒绝、非有限数值拒绝；更新 Draft service 与 repository 测试 fixture。
- 尚未编译、执行单元测试或真实 PostgreSQL 测试；状态 IMPLEMENTED_NOT_VERIFIED。RFC 8785 跨语言固定 vectors、Compile Preview artifact hash 绑定 compiler/schema/exact-reference receipts 仍需补齐。

### 11.3 R2-DEC-07 追加闭环进展

- BusinessModuleDefinition Schema 已升至 1.1.0；schema_version 与 $id 同步更新，旧 1.0.0-draft 保留为历史版本，不静默覆盖。
- 新增 business-module-content-hash.vectors.json 跨语言固定向量，并在单元测试中校验 canonical preimage 与 SHA-256 digest。
- Compile Preview artifact hash 已改为对 canonical JSON 计算，artifact 内容包含 schema/compiler version、application/module identity、draft revision、content_hash 和排序后的 exact version bindings。
- Draft compiler 也会校验 definition 内 content_hash 与服务端重算值一致；不只在 SaveDraft 入口校验。
- 所有新增测试仍未执行；DEC-07 当前状态仍为 IMPLEMENTED_NOT_VERIFIED。接下来应先做静态编译风险复核，再进入 DEC-08 发布快照/激活指针实现。

### 11.4 R2-DEC-08 Published / Activation / Runtime lifecycle — implementation slice (NOT_VERIFIED)

- 新增 migration 017_business_module_publication_activation.sql：不可变 publication_snapshot、独立 activation_pointer、模块版本绑定外键、publication 快照 hash 一致性 trigger、快照不可变 trigger、activation revision 单调递增 trigger。
- BusinessModuleMigrationRunner 已按顺序执行 014 + 017；migration README 已登记 017。
- 新增 BusinessModulePublishedSnapshot 与 BusinessModuleActivationPointer Schema/vectors；原 publication job schema 升至 1.1.0，删除 activated/activated_at 权威字段，避免发布与激活耦合。
- 新增 IBusinessModulePublicationRepository 合同及 PostgresBusinessModulePublicationRepository：PublishAsync 只接受 Ready 版本，在同一事务内完成 module_version Published 转换与 snapshot 插入；ActivateAsync 锁定模块并检查 expected activation revision，更新独立 pointer。
- 新增 PostgreSQL 集成测试源码覆盖 publication snapshot 写入/读取/不可变、activation revision 更新和 stale revision 拒绝。
- 尚未执行编译、Schema vectors、真实 PostgreSQL 集成测试；Runtime resolver、A3 publish/activate API 接线、publication job orchestration 与审计尚未完成。状态 IMPLEMENTED_NOT_VERIFIED。

### 11.5 R2-DEC-08 follow-up hardening

- Publication snapshot trigger now checks snapshot JSON's schema_version/application_code/module_code/module_version/content_hash against the authoritative published module version, not only table columns.
- published_by / activated_by are nullable FKs to auth.principal; activation pointer cannot be deleted and must advance revision by exactly one on update.
- IBusinessModulePublicationRepository now exposes ResolveActivePublicationAsync, which joins activation_pointer to the exact publication_id snapshot. It never chooses latest/current version as a fallback.
- Added integration-test assertions for exact active publication resolution and forbidden activation pointer deletion. Still NOT_RUN.

### 11.6 协议资产静态校验

- 本轮修改的 11 份 JSON Schema/vector 文件均通过 JSON 语法解析检查。
- BusinessModule schema/compiler 语义版本同步为 1.1.0；canonical hash 与 canonical Compile Preview artifact hash 绑定该版本。
- 这只是 JSON 语法检查，不代表 JSON Schema vectors、C# 编译、单元测试或 PostgreSQL 集成测试已通过。

### 11.9 BusinessModule migration runner source-audit fix (NOT_VERIFIED)

- 对 R2-3 现有生产代码做调用前静态复核时，发现 `BusinessModuleMigrationRunner(PostgresConnectionFactory, ...)` 构造函数仍调用已不存在的 `ResolveMigrationPath`，而类内实际定义的是 `ResolveMigrationPaths`；同时目标字段为 `_migrationPaths`。该处会造成编译失败。
- 已修正为 `_migrationPaths = ResolveMigrationPaths(migrationPath)`，并从 GitHub 回读确认两个构造函数均初始化同一字段。
- 该修复只解决明确的源码编译缺陷，不代表 BusinessModule 已接入 Platform API，也不代表迁移、发布或激活链路完成。
- backend build、BusinessModule 单测及 PostgreSQL migration/integration tests 均未执行，状态仍为 `NOT_VERIFIED`。

### 11.10 DEC-06 BusinessModule A3 Draft API vertical slice (NOT_VERIFIED)

- Existing GET Draft continues to use A3 `read_draft`. New POST Draft uses `create` for initial module/version creation and `edit_draft` for subsequent revisions. New POST Validate and Compile Preview use the dedicated `validate` action; no route relies on `application.admin` or PlatformAdmin bypass.
- Save Draft verifies route/application/module/version identity, Draft status, expected next revision and canonical content hash, then persists schema-valid content without resolving upstream references. Validation and Compile Preview use exact-reference validation and reject unresolved references.
- Platform.Api references BusinessModule.Application and registers the existing offline schema validator, draft compiler/service, PostgreSQL draft repository and fail-closed reference resolver.
- Publish API/job orchestration and complete publication/activation lifecycle audit remain unimplemented; no production publish endpoint is exposed. Build/unit/PostgreSQL/API tests are not run.

### 11.11 BusinessModule A3 Draft API integration test source (NOT_RUN)

- Ui.IntegrationTests 临时数据库迁移清单已加入 014 BusinessModule draft、016 BusinessModule A3 resource/action 与 017 publication/activation migration。
- 新增 `BusinessModuleApiTests`：覆盖 GET Draft read_draft PDP、Draft create/edit A3 deny-before-write、未发布引用可保存、无引用 Draft 可 Validate/Compile Preview、未解析引用在 Validate/Compile Preview fail-closed。
- 测试通过真实 PostgreSQL repository 写入 Draft，并通过 HTTP + 真实认证/PDP 读取；目前只增加测试源码，尚未执行。
- 需在 R2-5 确认迁移顺序、测试数据库 fixture、HTTP 认证、PDP 审计及响应序列化均通过。R2-3 仍为 `PARTIAL`。

### 11.12 DEC-06 publication read + migration integrity corrections (NOT_VERIFIED)

- BusinessModule API 新增 publication snapshot 读取路由：`GET /api/v1/management/applications/{applicationCode}/business-modules/{moduleCode}/publications/{publicationId}`。读取前对精确 `application_id + module_code + read_publication` 执行 A3 PDP；授权后再读取 snapshot，并二次核对 publication 所属 application/module，避免跨模块 publication ID 被取回。
- Publication Repository 新增 `PostgresConnectionFactory` 构造函数并注册到 Platform.Api DI。
- 新增 API 集成测试源码：无 `read_publication` permit 返回 403；授权后返回精确 immutable publication snapshot。
- 修复 017 migration 的 PostgreSQL dollar-quote：原 `DO $` / `$;` 无效，现为 `DO $$` / `$$;`。
- 修复 016 migration 的事务所有权：移除脚本内 BEGIN/COMMIT，避免与 AuthorizationMigrationRunner 外层事务冲突；事务由 migration runner 统一管理。
- UiIntegrationTests 数据库迁移列表补齐 012/013，并按 014 → 016 → 017 顺序执行。
- 测试源码中的 publication snapshot JSON 插值已修正；API JSON assertion 使用 ASP.NET 默认 camelCase 属性名。
- 上述改动均为源码级修复/测试新增；未执行 PostgreSQL migration、dotnet build 或 tests。状态保持 `NOT_VERIFIED`，不能据此将 DEC-06/08 判为完成。

### 11.13 DEC-08 runtime exact activation resolution slice (NOT_VERIFIED)

- 新增 runtime 路由 `GET /api/v1/runtime/applications/{applicationCode}/business-modules/{moduleCode}`。
- 该路由要求 Business Principal，验证 application active，依次要求 A3 `application.access` 与 `business_module.read_publication`，然后只调用 `ResolveActivePublicationAsync` 解析 activation pointer 指向的确切 publication；没有“取最新 Published”回退。
- 未配置 activation pointer 时返回 `BUSINESS_MODULE_NOT_ACTIVE`；缺少任一授权均 fail-closed。
- 扩展 API 集成测试源码，覆盖 publication read 的 deny/permit，以及在 application.access + read_publication permit 后，通过 activation pointer 读取对应 publication 和 activation revision。
- 尚未实现 activate 管理端点/A3 activate 授权，也未实现业务模块完整 runtime binding/render/operation 执行。此路由只验证发布快照解析边界，不代表 DEC-08 完成。
- 未执行编译或集成测试，保持 `NOT_VERIFIED`。

### 11.14 DEC-08 activation management API slice (NOT_VERIFIED)

- 新增 `POST /api/v1/management/applications/{applicationCode}/business-modules/{moduleCode}/activate`，请求必须携带 `publication_id` 与 `expected_activation_revision`。
- 执行 A3 `business_module.activate` 后，先验证 publication 确实属于当前 application/module，再调用仓储更新 activation pointer；revision 冲突映射为 409，不会静默覆盖。
- 集成测试源码现在通过 HTTP 调用 activation API，覆盖无 activate permit 返回 403、授权后 revision 0 → 1 成功、重复使用 revision 0 返回 409，并继续验证 runtime 只读出 activation pointer 指向的 publication。
- 复核时发现之前 017 migration 的 dollar quote 修改没有真正写入；本轮用回读确认修复为合法 `DO $$ ... $$;`。同样修正了测试中两个 raw interpolated JSON 字符串的 `$"""` / `$$"""` 分隔符，避免把占位符当作字面文本。
- 仍未运行 dotnet build / tests / PostgreSQL migrations。DEC-08 尚缺完整发布编排与运行时消费链路，状态仍为 `NOT_VERIFIED`。

### 11.15 Activation API source review follow-up (NOT_RUN)

- Activation 集成测试增加了缺少 `business_module.activate` permit 的 403、授权成功后 revision 0→1、重复旧 revision 的 409，以及 runtime exact pointer 返回断言。
- Publication 测试 seed 改为在同一 PostgreSQL transaction 内分别执行 module 与 Ready module_version INSERT，避免依赖单条 Npgsql command 多语句行为；deferred current_version consistency trigger 在 commit 时检查完整聚合。
- 重新回读确认 017 migration 已包含合法 `DO $$ ... $$;`，016 migration 不再自行 BEGIN/COMMIT。
- 仍未执行测试或编译；所有 API 测试结果均为源码预期，不是运行结果。


### 11.16 DEC-03 aggregate collection lock primitive (IMPLEMENTED_NOT_VERIFIED)

- 在 Operation Application 增加可选事务能力接口 `IOperationAggregateCollectionReader`，避免改变既有 `IOperationTransaction` 的全部实现者/测试替身契约。
- PostgreSQL Operation transaction 实现 `LockRelatedRecordsAsync`：按 application/entity/relationship field/parent id 精确筛选活动子记录，按 UUID 稳定排序并在调用方同一事务内执行 `FOR UPDATE`，返回完整锁定快照；字段和值均使用参数绑定，不拼接 SQL。
- 该能力最初为 DEC-03 的“父锁后锁定现存子集合”提供基础设施；后续已接入 replace handler，并补齐 item-level create/update、差异计算、逐项 A3/record-scope/field policy、published delete policy 与同事务 audit/Outbox。
- 该阶段提交时 Runtime 尚未接入；当前状态已由 §11.22–§11.32 更新。仍缺平台固定批量上限，代码未编译/测试。


### 11.17 Operation write extension schema syntax correction (STATIC_JSON_VALIDATED)

- 对 DEC-03 相关的 `definitions/schemas/remaining/operation-write-extension.schema.json` 做源码回读时发现 `aggregate_mutation.allOf` 最后一项后存在 JSON 不允许的尾随逗号，导致该 Schema 无法被严格 JSON parser 读取。
- 已删除尾随逗号，并在提交前使用严格 JSON.parse 对完整文件重新解析成功。
- 这只证明该文件 JSON 语法有效；不代表 JSON Schema 语义、vectors、Parser 一致性或 Runtime 测试通过。后续仍需继续补齐 replace item-level contract。


### 11.18 DEC-03 replace item-level contract slice (IMPLEMENTED_NOT_VERIFIED)

- Operation Contracts / Domain 增加 `item_operation_field`，`aggregate_mutation.operation` 现在允许 `replace`；replace definition 必须声明 item operation、id 与 expected-version 字段。
- Parser 校验 item operation 是 required string enum 且恰好为 `create|update`；id/version 在 item schema 中必须是可选字段（create item 不携带旧记录身份），字段名互不重叠；replace 不允许声明客户端 delete_mode，删除策略继续由 BusinessData 已发布关系策略决定。
- `operation-write-extension.schema.json` 已同步 replace 条件，并新增正向/负向 vectors；Operation parser unit test source 新增 replace item operation 正向及缺失 selector 负向测试。
- 这些是定义契约/静态校验切片，不代表 Runtime 已实现。Runtime 入口仍对 replace 返回 501；尚未编译、运行单测或执行 Schema vectors。


### 11.19 Core Operation schema synchronization (STATIC_JSON_VALIDATED)

- 继续核对后发现生产主 Schema `definitions/schemas/operation/operation-definition.schema.json` 也保留旧的 aggregate mutation operation enum，且存在同类尾随逗号；仅更新 extension Schema 不足以保证生产定义校验接受 replace。
- 已同步主 Schema：增加 `replace` operation 与 `item_operation_field`，并加入 replace 条件字段约束；修复尾随逗号。
- 对主 Schema、write extension Schema、vectors 文件分别严格 JSON.parse，三份文件均通过 JSON 语法解析。JSON Schema 语义校验与 C# 测试仍未执行。


### 11.20 Replace operation-kind/schema consistency (STATIC_JSON_VALIDATED)

- 主 Schema 与 write-extension Schema 的 root-level 条件均已补齐：`operation_kind=replace_child_collection` 时，所有 aggregate_mutations 必须使用 `operation=replace`；其他 aggregate kind 不能借此启用 replace mutation。
- 两份 Schema 与 vectors 再次严格 JSON.parse 成功。仍未运行 JSON Schema validator/vectors runner、C# build 或单测。


### 11.21 Replace fail-closed integration fixture alignment (SOURCE_UPDATED_NOT_RUN)

- 既有 `NonCrudOperationKinds_FailClosedBeforeTheCrudExecutionPipeline` 集成测试原来用 child-update mutation 形状伪装 replace definition；新 Parser 会正确拒绝这种定义，导致测试不再真正覆盖 Runtime 501。
- 已将 fixture 更新为合法的 `operation=replace + item_operation_field=create|update` 定义形状，继续验证 Runtime 在未实现前返回 501 且不产生 execution/idempotency/audit/outbox 副作用。
- 仅更新测试源码，尚未运行。


### 11.22 DEC-03 replace_child_collection Runtime 首轮接线 (IMPLEMENTED_NOT_VERIFIED)

- `OperationRuntime` 新增 `ExecuteReplaceChildCollectionInTransactionAsync` 并在 `operation_kind=replace_child_collection` 分支接入。
- 执行顺序：父记录已由主事务管线锁定并校验版本/记录范围 → 按父后子顺序锁定完整现存子集合 → 解析完整期望集合 → 每项明确 create/update → 未出现在 update 项中的现存子记录按 BDM 已发布删除策略删除。
- create/update/delete 分别执行子实体 PDP action 与记录范围/字段策略检查；跨父子 ID 不匹配按 ChildNotFound 处理；update 要求稳定 child id + expected_version；create 禁止携带旧记录 id/version；同一 update child 不允许重复。
- 所有写入复用同一 Operation transaction 和 `IBusinessDataWritePort`；子项事件、Operation execution/idempotency/audit/outbox 与业务写入在同一事务路径中。不同动作的字段策略按最严格等级合并，避免混合 create/update/delete 输出时采用宽松策略。
- 新增 PostgreSQL 集成测试源码覆盖“更新一个、创建一个、遗漏一个自动删除”的组合场景，并断言业务记录版本/软删除状态及 execution/idempotency/audit/outbox 数量。
- 当前仅为源码实现与测试源码；未执行 dotnet build、Operation 单测或 PostgreSQL 集成测试。不能标记 DEC-03 完成。需要重点验证 SQL 锁定、BDM delete policy、字段策略合并与事件数量。


### 11.23 DEC-03 replace deletion-policy enforcement (IMPLEMENTED_NOT_VERIFIED)

- 复核 BDM 后确认 `DeleteInTransactionAsync` 执行的是被删除子实体自身的 outgoing relationship policy，不能替代父子关系本身的 `delete_policy`。已修正 replace handler，直接按已发布父子关系策略处理遗漏子项：
  - `restrict`：拒绝移除，返回 409；
  - `set_null`：按 child update action 做 PDP + record scope + 关系字段 write policy，再通过 BDM update port 清空父引用；
  - `cascade` / `soft_delete`：按 child delete action 做 PDP + record scope，再通过 BDM delete port 执行软删除及子实体自身 outgoing policies；
  - 未知策略 fail-closed。
- 客户端不能传入 delete_mode 覆盖该策略。新增 stale child version 的整批回滚集成测试源码。
- 尚未执行真实 PostgreSQL 测试；set_null 可用性还需验证发布关系的 nullable 约束与 BDM update validator 一致。


### 11.24 DEC-03 replace test expansion + static source re-read (SOURCE_UPDATED_NOT_RUN)

- PostgreSQL integration test source 新增：
  - update + create + omitted-child cascade delete 的混合替换成功路径；
  - stale child expected_version 导致整次替换回滚；
  - empty desired collection 清空现存子集合。
- 回读主 Operation Schema、write-extension Schema、vectors 三份文件并分别执行严格 JSON.parse，均成功。
- Runtime/transaction/test 源码已从 GitHub 重新读取确认对应变更存在；这不是 C# 编译或测试证据。真实 PostgreSQL 集成测试仍未执行。


### 11.25 Replace deletion-policy PostgreSQL test source coverage (SOURCE_UPDATED_NOT_RUN)

- Integration fixture `SeedWriteApplicationAsync` 已支持参数化 published relationship `delete_policy` 与 child FK nullable 状态。
- 新增 restrict 负向测试：遗漏 child 时返回 409 `OPERATION_DELETE_RESTRICTED`，业务子记录与 Operation side-effect 计数保持不变。
- 新增 set_null 正向测试：遗漏 child 后保留子记录、parent_id 置 null、子记录版本递增。
- 修复 fixture 中 C# interpolated raw string delimiter，两个动态 JSON 文档使用 `$$"""` 与 `{{expression}}` 配对。
- 测试仍未运行。


### 11.26 Replace field-policy merge fail-closed hardening (SOURCE_UPDATED_NOT_RUN)

- 混合 create/update/delete 的输出字段策略合并已进一步处理未定义 `FieldPermissionLevel`：任一 action policy 出现未知枚举值时，合并结果按 Hidden 处理，不允许因数值比较把未知值提升为 Edit/Read。
- Usages 继续采用交集，策略等级取最严格；测试尚未运行。


### 11.27 Replace policy override protocol negative coverage (SOURCE_UPDATED_NOT_RUN)

- 新增 vector：replace definition 携带 `delete_mode` 必须 invalid。
- 新增 Parser 单测：拒绝客户端 delete policy override，并修正该测试输入 schema，避免被 id/version 必填错误干扰目标断言。
- vectors / Parser 测试尚未执行。


### 11.28 Replace parent-version aggregate concurrency gate (IMPLEMENTED_NOT_VERIFIED)

- 复核 DEC-03 后发现：仅锁父记录并比较 expected_version、但成功替换不递增父版本，会允许后续请求继续使用旧 parent version 成功执行，不能形成真正的乐观并发门禁。
- Replace handler 现于子项全部成功后，通过同一 `IBusinessDataWritePort.UpdateInTransactionAsync` 对父记录执行空 patch touch：业务字段不变，BDM 将 parent version +1；输出返回新父版本，audit before/after 使用对应数据。
- 新增/调整集成测试断言：成功 replace（含 empty/set_null）父版本递增；restrict 拒绝及 child stale 回滚时父版本不变。
- 该版本门禁仅在 replace handler 实施；现有 child_update/child_delete 的父版本语义未在本轮改变。真实 PostgreSQL 测试仍未执行。

### 11.29 Platform fixed aggregate batch limit (IMPLEMENTED_NOT_VERIFIED)

- 复用 BusinessData 平台级 `BusinessDataContractConstants.MaxChildrenPerRequest = 200` 作为 replace collection 单次受影响子记录总上限，不引入第二个可被客户端放宽的配置。
- `OperationAggregateBatchBudget` 按每个 relationship 的锁定现存子记录数 + 显式 create item 数累计；更新项已包含在现存集合中，不重复计数；跨多个 relationship 累加，超过 200 返回 422 `CHILD_COLLECTION_INVALID`。
- 检查发生在每个 relationship 锁定现存集合之后、该 relationship 任何 create/update/delete 写入之前；超限异常使整个 Operation 事务回滚。
- 新增 unit test 源码覆盖 200 边界、超限拒绝和跨 relationship 累计；尚未执行。
- Commits: `1d6a00f9`（预算 helper）、`5d075fbc`（Runtime 接线）、`398c7450`（测试）。


### 11.30 Replace stale parent-version regression source (SOURCE_UPDATED_NOT_RUN)

- 混合替换成功测试追加第二次请求：继续使用旧 parent expected_version=1，必须在父记录锁内返回 409 `OPERATION_CONCURRENCY_CONFLICT`。
- 同时断言第二次拒绝不增加 execution/idempotency/audit/outbox。该测试源码验证父版本 touch 真正构成后续 aggregate replace 的并发门禁；未执行。


### 11.31 Runtime operation-kind gate alignment (SOURCE_UPDATED_NOT_RUN)

- 复核发现 Runtime 顶层 enabled-kind allowlist 原先未包含新接入的 `replace_child_collection`，导致虽有 handler 仍会在入口先返回 501。
- 已将 replace kind 加入 allowlist，使其可进入后续专用 transaction handler；这项接线错误修复尚未通过运行测试验证。


### 11.32 Replace missing-field no-op semantics (IMPLEMENTED_NOT_VERIFIED)

- 复核 DEC-03 发现之前 Parser 强制 replace collection input field 必填，Runtime 也把字段缺失当成 422；这与已批准“字段缺失表示不修改、空数组表示清空”冲突。
- Parser 现允许 replace collection property 在 input_schema 中声明但不列入 required；child_update/child_delete 仍保持必填。
- Runtime 在 property 缺失时跳过该 relationship，不解析/锁定/修改子集合；显式空数组仍执行全量清空。父版本仅在实际 create/update/delete/set_null 发生时通过 BDM touch 递增。
- 新增 Parser 正向测试与 PostgreSQL 集成测试源码：缺失 relationship field 后 child/parent 版本与关系值不变，且不新增 child event。
- 测试未运行。


### 11.33 DEC-04 operation_sequence contract first slice (IMPLEMENTED_NOT_VERIFIED)

- Contracts 新增显式 step_id、input/target/expected_version mapping、output projection 与 exact compensation Operation DTO。
- Operation Definition Schema 增加 RFC 6901 JSON Pointer mapping source union（input_ref/step_output_ref/literal）、16-step schema cap、failure_policy 必填和 compensate 时逐 step compensation required。
- Parser 校验 step_id 唯一、映射 pointer、目标字段重复、只引用已完成前序 step 的已投影 output key；补偿映射允许引用本 step 的已投影 output；拒绝 null/未知 source 结构。
- 新增 schema vectors 与 Parser 测试源码。JSON 语法静态检查成功；Schema vectors/Parser 单测未执行。
- Sequence Runtime/consumer/receipt/compensation 源码已接通；未执行 unit/PG/B5/CI，DEC-04 仍为 IMPLEMENTED_NOT_VERIFIED，不得标记验收完成。


### 11.34 DEC-04 projected-output reference hardening and parser coverage (SOURCE_UPDATED_NOT_RUN)

- Sequence `step_output_ref` 不再只检查 step_id 是否为前序步骤；Parser 现在还要求 pointer 第一段必须命中该 step 声明的 `output_projection.output_key`，防止读取未投影的原始 step output。
- Compensation mapping 可引用本 step 的 projected output；普通 step mapping 不能自引用当前 step 或引用后序 step。
- 新增 Parser 测试源码覆盖 16-step 上限、compensate 必须每步声明补偿、未投影输出引用拒绝；Schema vectors 已补齐 Operation Definition root required fields 与 vector metadata。
- 仅静态源码/JSON 语法检查；测试未执行。


### 11.35 DEC-04 durable step receipt persistence foundation (IMPLEMENTED_NOT_VERIFIED)

- 新增 migration `018_operation_sequence_step_receipt.sql`：以 parent_execution_id + step_id/order 唯一保存固定 Operation 版本、step status、child idempotency/execution、input hash、projected output、错误信息与 compensation binding/status/execution；revision 用于 CAS 更新。
- Operation Integration Test DB migration list 已加入 018；Migration README 已登记。
- Application 增加 `IOperationSequenceStepReceiptRepository` / receipt record / create/update DTO；Infrastructure 新增 `PostgresOperationSequenceStepReceiptRepository`，实现 EnsurePending、Get、ListByParent 与 revision CAS TryUpdate，并完成 DI 注册。
- 该仓库尚未接入 sequence consumer，也未运行 PostgreSQL migration/repository tests；不代表 durable orchestration 已完成。


### 11.36 Sequence receipt persistence integrity hardening (SOURCE_UPDATED_NOT_RUN)

- Migration 018 增加数据库 trigger：receipt application 必须匹配 parent/child/compensation execution application；child/compensation execution 必须匹配 receipt 固定的 Operation id/version。
- step identity、固定 Operation/compensation binding、child idempotency key、input hash 与创建时间不可更新；revision 每次更新必须恰好 +1；receipt 禁止删除。
- 数据库状态机约束 Pending/Running/Succeeded/Failed 与 compensation Pending/Running/Compensated/CompensationFailed 的合法迁移，并要求成功 step 有 child execution + projected output、补偿成功/失败有相应 execution/error 证据。
- migration SQL 与 repository 尚未在 PostgreSQL 执行；这些 trigger/constraint 仍待真实数据库验证。


### 11.37 Sequence receipt repository integration test source (SOURCE_UPDATED_NOT_RUN)

- 新增 PostgreSQL 集成测试源码：插入 parent/child/compensation execution，EnsurePending 幂等复用，Pending→Running→Succeeded CAS 更新，stale revision 与非法状态回退拒绝，精确 child Operation id/version 绑定，Running→Compensated 补偿状态推进与 parent receipt list 读取。
- 该测试依赖 Migration 018；尚未在 PostgreSQL 执行，不能视为迁移或 repository 验证通过。


### 11.38 Deterministic sequence child idempotency keys (SOURCE_UPDATED_NOT_RUN)

- 新增 `OperationSequenceIdempotencyKey`：由 parent execution UUID + stable step_id 通过 SHA-256 派生，forward step 与 compensation 使用 domain-separated key；重复投递可复现同一 key，不同 step/parent/compensation 不同。
- 新增 unit test source 覆盖确定性、step/parent 区分、compensation domain separation 与空 identity 拒绝。尚未运行。


### 11.39 DEC-04 deterministic mapping evaluator primitive (IMPLEMENTED_NOT_VERIFIED)

- 新增 `OperationSequenceMappingEvaluator`：支持 parent input / 已完成前序 step projected output / literal 三种来源，按 RFC 6901 pointer 生成子 Operation input；不允许表达式或 IO。
- 新增 output projection：只返回显式 output_key，按 pointer 从 child output 取值，并在序列化后执行 64 KiB 上限。
- 新增单测源码覆盖映射值类型保持、未完成 step 引用、重复 target、非法 pointer、输出投影不泄露未声明字段与超限拒绝。
- 该 primitive 尚未接入 BusinessActionOutboxEventHandler / sequence consumer；精确 Published Operation binding resolver、发布期递归/环检查、durable receipt consumer、child Operation 执行、终态汇总/逆序补偿、10 分钟预算仍未完成。
- 相关提交：`faebdd8d`、`d25fb6ab`、`9ec80fc4`、`985998f5`。
- 未执行 dotnet build / 单测 / PostgreSQL 测试；生产入口继续 501 fail-closed，DEC-04 不关闭。

### 11.40 R2-3 BusinessModule draft management API slice (IMPLEMENTED_NOT_VERIFIED)

- Platform.Api now references BusinessModule.Application and registers the BusinessModule schema validator, draft compiler/service, PostgreSQL draft repository and an exact-version entity/storage-mapping resolver. Only entity references are enabled; unsupported reference types remain fail-closed.
- Added `POST .../versions/{moduleVersion}/draft` with A3 `create` for initial module/version and `edit_draft` for subsequent revisions; it validates the route/application identity, Draft status, expected next revision and canonical content hash, then persists schema-valid draft content without requiring upstream references to be published.
- Added A3 `validate`-protected `POST .../validate` and `POST .../compile-preview` endpoints. Validation/preview still resolve exact references and reject unresolved references. The current default resolver returns null for all reference kinds; no reference type is yet enabled until its exact adapter is implemented.
- This does not add publication orchestration or a publish endpoint. Existing immutable publication/activation repositories and exact active snapshot runtime lookup remain separate; activation cannot create or infer a publication.
- Ui.IntegrationTests now cover A3 denial-before-write, save with unpublished references, validation/preview fail-closed behavior, no-reference preview and the exact entity/hash/storage-mapping resolver; run 53303344891 passed the UI PostgreSQL integration suite 56/56.

### 11.41 DEC-04 sequence schema compatibility soundness hardening (IMPLEMENTED_NOT_VERIFIED)

- Schema source JSON Pointer 必须沿途保证 property required；output projection source 也必须保证存在。Projected output schema 将声明 key 标为 required。
- Array pointer index 必须由 `minItems` 保证存在；array mapping 对 source/target `minItems` 与 `maxItems` 做保守包含关系校验，未知界限拒绝。
- Create step/compensation 必须显式将 target record id 映射为 null；非-create 的显式 target mapping 只接受 string，防止 nullable id 运行时失败。
- 新增 resolver tests 覆盖 optional source、source/target 嵌套 required（含 optional parent object）、additionalProperties、array cardinality/index、mapping target overlap、create/update target semantics 与 create compensation 必须引用本步创建 record id。Sequence duration 与 projection byte limit 统一引用 Contracts 常量。
- 尚未执行 build/unit/PG/CI；DEC-04 继续 `IMPLEMENTED_NOT_VERIFIED`。

### 11.42 BusinessModule publication history read path (IMPLEMENTED_NOT_VERIFIED)

- 新增有界 `ListPublicationsAsync`（默认 100、最大 100）和 `GET .../business-modules/{moduleCode}/history`，只返回不可变 publication snapshots，按 module version 倒序；新增 A3 `read_publication` 精确单快照读取，并校验 application/module scope 防止 IDOR。
- History/publication/draft/runtime active reads 分别执行 A3 read actions；create/edit/validate/compile-preview/read/activate 均写独立审计摘要（只含 hash/revision/count/publication identity，不含业务内容）。
- Ui Integration test 源码覆盖 read_history/read_publication deny/permit、publication identity、跨模块 IDOR 与 limit guard；尚未执行。
- Publish API/上游精确引用适配器/完整 publication job 仍未完成，不能把 history read path 视为 R2-3 完成。

### 11.43 ComputationProtocol 1.1 typed result union (IMPLEMENTED_NOT_VERIFIED)

- 保留冻结 `computation-protocol/1.0.0-draft`；新增版本化 `computation-protocol/1.1.0` Schema 与 vectors，result 要求 `protocol_version=1.1.0` 和封闭 `value_type` union。
- `Platform.Expressions.Contracts` 新增 `ComputationResultValue` tagged union、严格 converter（重复/未知属性、discriminator mismatch、decimal JSON number/exponent/leading-zero/negative-zero、非法 currency/unit shape 拒绝）、`ComputationResult` 固定 kind/version 与 ExpressionValue adapter。
- Engine 新增 `ComputedFieldV2ResultSerializer`；Money/Quantity 使用 decimal string，masked result 在序列化前强制 typed null；未知/Missing/List 不允许序列化。
- Operation.UnitTests 新增 converter、Engine serializer、schema vectors tests 源码；尚未执行。Definition/BQM consumer、协议协商与历史读取尚未接入，不能启用生产 display。

### 11.44 Definition schema 1.1.0 computed-field vertical slice (IMPLEMENTED_NOT_VERIFIED)

- 新增不可变 common envelope/field/entity 1.1.0 schemas；仅 Entity 接受 1.1.0，Application/Relationship 仍 1.0.0，旧 schema URI 未修改。
- Definition schema validator 根据 document type + schema_version 选择精确 schema，强制注册 ComputedFieldDefinition 与 ComputationExpressionV2 本地依赖。
- `ComputedFieldDefinitionValidator` 已接入默认语义 pipeline：校验字段身份/类型/readonly/default、解析 AST、校验 dependencies 与 AST 引用、拒绝直接自依赖，并对本实体字段执行静态类型检查；local dependency graph 使用共享 builder 检查环与预算。relationship/aggregate/input refs 因无 snapshot/type environment 继续 fail-closed。
- 新增 sample 与 schema/semantic tests 源码；未执行。完整依赖图/发布快照/A3/运行时消费仍未闭环。

## 12. 2027-01-02：修复后全量 CI 回归基线（已通过，不等于 R2-5 关闭）

- 验证提交：79557e039bdbbd8e633ee28b0fc792deaa259787（main）。
- GitHub Actions：[53284673474](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/53284673474)，11/11 jobs 成功，merge-gate 成功。
- 后端 build：成功；永久 legacy runtime write deny 检查：成功。
- 后端单元/契约测试：2,043 passed，0 failed，0 skipped。
- 真实 PostgreSQL 集成测试：532 passed，0 failed，0 skipped，覆盖 BusinessData、Definition、Operation、Query、UI、Workflow。
- 前端：typecheck、lint、build 成功；40 个测试文件、389 passed。
- 真实 Platform.Api + Chromium Playwright：5/5 passed，覆盖 PC 创建草稿订单并执行 Operation、旧记录写入口固定拒绝、审批流程、越权身份拒绝、移动端卡片与 Operation 交互。
- 该次 CI 成功取代本文前面各小节中“本轮测试未执行/NOT_RUN”的历史记录，但仅对提交 79557e0 和当前 workflow 实际执行的测试范围有效；后续代码提交仍需重新验证。
- 本次通过证明当前实现基线稳定，不代表 R2-1～R2-4 已全部达到协议完成状态。R2-5 仍未启动正式集中验收，原因是仍有生产能力缺口：R2-1 Definition immutable computed snapshot / A3 dependency-closure / BQM display 消费；R2-3 各类精确版本引用适配器与完整发布编排；R2-4 ConditionRef provider、Query published snapshot、Detail/Form locator 与服务端字段权限投影。
- 因此本表 R2-0～R2-4 的 PARTIAL / NOT_VERIFIED 状态不因 CI 通过而自动升级；逐项状态只有在对应协议能力、生产调用链和测试证据全部闭环后才更新。R2-5 的最终验收仍须在所有可实施功能完成后执行。


## 11. 2027-01-02 latest CI verification evidence

- Verified commit: `84d08e3d483cc2b874e64157dee5bf9444f804a3`
- GitHub Actions run: [53303344891](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/53303344891)
- Result: all jobs successful, including backend build, frontend, backend unit tests, six PostgreSQL integration suites, Playwright E2E and merge gate.
- Backend unit/contract suites: **2,062 passed, 0 failed** (BusinessData 197; Authorization 332; BusinessModule 27; Definition Contract 19; Definition 574; Operation 561; Protocol Contract 21; Query 243; Workflow 88).
- PostgreSQL integration suites: **541 passed, 0 failed** (BusinessData 93; Definition 85; Query 84; Operation 178; Workflow 45; UI 56).
- Playwright E2E: **5 passed, 0 failed**.
- This run includes the BEP terminal-outcome parent execution regression and exact published entity/storage-mapping BusinessModule reference adapter tests, in addition to the Operation Sequence and Workflow Task DEC-05 regression suites.
- **Scope limitation:** this is not the R2-5 comprehensive acceptance sign-off. R2 remains `IN_PROGRESS / NOT_READY`; R2-1 cross-entity dependency closure/complete published computed snapshots, R2-2 relation link write replacement and other remaining Operation acceptance, R2-3 non-entity exact reference adapters/publish orchestration/executable artifact, and R2-4 ConditionRef/Query snapshot/Detail/Form production bindings remain open. Do not promote any whole work package to complete based solely on this green CI run.

### 11.45 R2-1 Definition snapshot → BQM computed display vertical slice (SOURCE_UPDATED_NOT_RUN)

- DefinitionEndpoints.PublishDefinitionAsync now builds the immutable computed-definition snapshot and calls PublishWithComputedSnapshotAsync with the exact definition version; snapshot persistence remains atomic with publication.
- ComputedFieldDisplayProjector is registered in Platform.Api and called by QueryRuntime before SQL execution for derived display projections. It reads the immutable snapshot by exact application/entity/definition-version, verifies identity/snapshot hash/Registry version+hash/Engine semantic version, calls A3 for root read and dependency read+compute, intersects returned record scopes, and evaluates through the shared V2 Engine.
- Computed display output is serialized through ComputedFieldV2ResultSerializer as the typed computation-protocol/1.1.0 result. It is not persisted and remains unavailable for filter/sort/group/aggregate.
- Added ComputedFieldDisplayIntegrationTests against real PostgreSQL + Platform.Api HTTP: published local dependency snapshot, dependency read-without-compute denial, authorized typed integer result, masked typed null, no JSONB persistence, and derived-field filter/sort/aggregate rejection.
- NOT_RUN: the integration test has not yet completed a non-cancelled CI run. DEC-02 external snapshot_id pin semantics, relationship/aggregate dependency resolution and historical Registry/Engine drift tests remain open.

### 11.46 R2-3 exact BusinessModule reference resolver expansion (SOURCE_UPDATED_NOT_RUN)

- BusinessModuleVersionReferenceResolver now supports exact published references for entity, storage_mapping, relationship, ui_definition, operation, bep and workflow.
- Entity/storage_mapping remain read-only and are verified as an exact entity-definition + active mapping pair, including mapping hash/version. Relationship uses exact IDefinitionRepository.GetPublishedAsync and verifies application/type/code/version/published status/content hash; mapping_version=1 pins the resolver adapter contract and does not infer source/target entity versions. UI uses exact published revision; Operation/BEP/Workflow use their own exact published repositories. No latest fallback or storage provisioning.
- Added resolver tests for exact identity/version/hash and cross-application rejection across the newly supported types. NOT_RUN pending a non-cancelled UI PostgreSQL integration job.
- computed_field, query_definition and permission_definition remain fail-closed because their owner identity/versioned repositories are not yet available. Publish orchestration, executable artifact generation and runtime module loading remain open.

### 11.47 R2-4 RuntimePageHost single RenderPlan production path revalidated

- Current main RuntimePageHost compiles one RenderPlan, loads the plan's bindings through BqmQueryAdapter/HttpListDataSource, projects binding state with applyBindingDataToPlan, then renders only through RenderPlanRenderer. The old direct ListRenderer/FormRenderer/DetailView branch is absent.
- Added a source-map revalidation note so earlier historical descriptions of a double-render path are not treated as current implementation.
- R2-4 remains PARTIAL: QueryDefinition now has a first-class Definition schema/type and exact published entity version/hash validation, but the QueryDefinition runtime resolver/binding_snapshot (query id/version + entity/field snapshot + module publication id), server ConditionRef resolver, create-form permission metadata binding, relationship field-permission projection, explicit Detail/Form locator and D5 published-module production binding are still open.

### 11.48 R2 integration CI findings and targeted fixes (2027-01-02)

- CI run 53310180708: backend build, backend unit tests, frontend tests, Workflow/Definition/BusinessData/Operation PostgreSQL suites and Playwright E2E passed.
- Query.IntegrationTests: 84/85 passed. The new computed-display test reached the aggregate guard but was denied earlier (403) because the test role lacked aggregate usage; the fixture now grants only the aggregate usage needed to exercise the derived-field rejection (expected 422).
- Ui.IntegrationTests: 60/61 passed. Compile-preview returned 404 for an intentionally unpublished exact entity reference because RecordIdentityResolver represents expected absence as DefinitionDomainException(404); the BusinessModule resolver now converts only that expected not-found case to unresolved-binding while preserving infrastructure/other domain failures.
- A BEP application identity property mismatch was fixed before this run. Latest main includes the corrected ApplicationDbId check.
- PR #8 is a CI-only verification head based on the latest main snapshot after these fixes; full rerun is queued. Do not mark R2-1/R2-3 verified until Query and UI PostgreSQL suites pass and the merge gate is green.

### 11.49 R2-4 BusinessForm typed controls expanded

- BusinessModule View Adapter now projects exact entity field types into BusinessForm for string/integer/decimal/boolean/date/datetime/uuid and validates compatibility against the exact published Operation input schema (decimal→number/decimal; date/datetime/uuid→string).
- Unsupported field types such as money/quantity/reference, missing entity type metadata and mismatched Operation input types remain fail-closed.
- Frontend adapter tests cover the full supported type matrix. This is source-updated but not yet included in a green CI run.

### 11.50 R2-4 A3 field-permission sidecar and RenderPlan consumption

- Query responses now carry the required field_permissions projection computed from the same A3 IFieldAccessEvaluator used by the backend. Each field uses the approved DEC-13 state enum (visible/masked/readonly/write_only/hidden) plus independent filter/sort/aggregate/export/compute capabilities; missing evaluator state maps to hidden.
- BqmQueryAdapter rejects missing/malformed permission snapshots. RuntimePageHost applies the projection to bound RenderPlan components: list/detail fields require visible/readonly/masked; bound forms keep visible/readonly/masked/write_only, make readonly/masked fields readonly, and never hydrate write_only values. Missing/custom permission metadata hides fields, and bound fields stay hidden while loading/error.
- FieldAccessPurpose now covers all usage categories; WriteOnly/Masked/Read/Edit semantics and usage whitelists are tested. Existing PCR-004 masked query-usage behavior is preserved.
- Added Query PostgreSQL assertions and frontend C7 list/form tests. This is source-updated but not yet CI-verified.

### 11.51 QueryDefinition becomes a first-class Definition snapshot

- Added Definition type `query`, common envelope support, `definition/query/1.0.0` schema and migration `011_query_definition_type.sql`.
- QueryDefinition pins `entity.definition_id`, `entity.definition_version` and `entity.content_hash`; its frozen projection/filter parameter schema/sort/pagination/compiler/runtime versions are schema-validated.
- DefinitionValidationCoordinator now requires the exact referenced entity version to be published, verifies its content hash, validates projection/filter/sort field references, declared parameter names/types, filter operator/type compatibility, pagination bounds and supported BQM compiler/runtime version.
- Added schema unit tests and PostgreSQL management API tests for valid publication, entity hash mismatch and unknown field rejection.
- This closes only the Definition storage/schema/semantic-validation slice of R2-DEC-09/REM-003 GAP-03/GAP-04. QueryDefinition runtime resolver, query_id+query_version BQM binding, binding_snapshot, module publication id and exact runtime entity snapshot enforcement remain open; no R2-4 sign-off.
