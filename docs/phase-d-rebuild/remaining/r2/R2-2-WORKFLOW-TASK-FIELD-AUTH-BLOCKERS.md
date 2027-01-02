# R2-2 Workflow Task Input 字段授权协议阻塞

- 日期：2027-01-02
- 状态：`APPROVED / IMPLEMENTATION_REQUIRED`
- 对应冻结协议：REM-OP-004、REM-OP-009、A3 authorization-contract/1.1.0
- 目的：明确 Workflow Task Action 的 InputSchema 校验与 A3 字段用途授权之间缺失的绑定语义；按已批准 R2-DEC-05 实施显式字段绑定；禁止运行时按 property name 猜测。

## 1. 当前已实现且边界明确的能力

1. Operation 受理阶段通过 `IWorkflowActionPort` 解析当前主体可见的 Task/Workflow Instance，并校验 application、workflow id/version、target entity/record 与 expected task version。
2. 若 Task 关联业务记录，Operation 对目标实体/记录执行 A3 PDP 与 record-scope 授权；在受理事务内锁定并再次检查目标记录。
3. `complete` action 的 input 按 Task 实例携带的 pinned Workflow InputSchema 校验；consumer 在 Workflow 自身事务中再次检查 Task 目标、版本和主体访问。
4. Outbox consumer 从 Operation execution 重建服务端 Principal，不信任客户端或事件 payload 中的角色/部门身份。
5. Workflow Task Action 的 durable receipt、task 状态推进与 Workflow instance/step 变化在 Workflow ambient transaction 内提交；non-retryable consumer failure 会终结 Operation execution 并追加审计。

以上是目标记录/任务可见性、输入结构校验、幂等与事务能力，不等同于 Task input 的 A3 field-usage 授权已经完成。

## 2. 冻结协议无法直接给出的映射

REM-OP-004 要求目标记录/任务关联记录 PDP、记录级授权和字段策略；当前 Workflow Task InputSchema 是 JSON Schema，属性仅有 JSON property name、type、required 等结构约束。它没有冻结以下绑定：

- Task input property（例如 `decision`、`comment`、`amount`）如何映射到某个已发布 Entity 的 field_id；
- Task input 是否必须映射到 target entity 字段，还是可包含不持久化的 Workflow 专属输入；
- 对输入字段适用 `read`、`compute`、`write` 中哪些 A3 usages，以及在 Task Action 的哪个阶段检查；
- `hidden`、`write_only`、`masked` 等字段状态如何应用于新提交的 Task input；
- Operation acceptance 与 Workflow consumer 之间策略修订时，如何处理已受理但尚未消费的 input；
- 字段拒绝时稳定错误码、审计脱敏和 Outbox payload 的最小化规则。

JSON property name 不等于 Definition field_id。不能仅因名称相同就将 Workflow InputSchema 属性传给 `IFieldAccessEvaluator`；也不能把整个 Task input 作为 target entity patch 写入或套用所有目标实体字段策略。

## 3. 已批准的协议决策（R2-DEC-05）

| ID | 已批准字段规则 | 执行要求 |
|---|---|---|
| WF-AUTH-01 | workflow_only / entity_field 两类 property 必须显式标注 | workflow_only 不映射 Entity field；entity_field 必须绑定 entity_id + field_id + entity_definition_version |
| WF-AUTH-02 | entity_field 默认用途为 write；用途必须显式声明 | 不允许从 JSON property name 推断 field_id；workflow_only 不调用 Entity field evaluator |
| WF-AUTH-03 | acceptance 与 consumer 两阶段均检查 | consumer 使用当前 A3 policy 重新授权；策略收紧则拒绝执行并记录稳定终态 |
| WF-AUTH-04 | 审计与 Outbox 不保存未脱敏敏感输入 | 按 field usage 与既有 audit projection 脱敏；不得回显 Hidden/Masked 原值 |
| WF-AUTH-05 | binding 固定 Entity definition version | 版本漂移、跨应用或目标实体不一致均拒绝；不得 latest fallback |

## 4. 当前执行边界

- 继续执行已实现的 Task visibility、目标实体/记录 A3、record-scope、Task expected_version 和 pinned InputSchema 校验。
- 不把 JSON property name 自动转换成 Entity field_id。
- 不将 Task input 当作业务记录 patch，不在 Operation 或 Workflow 中自行写业务记录。
- 不以 Task candidate role/department 代替 A3。
- DEC-05 已批准：workflow_only 属性不映射 Entity field；entity_field 属性必须绑定精确 entity_id + field_id + entity_definition_version，默认用途 write。acceptance 与 consumer 两阶段均执行授权，consumer 使用当前策略重新授权；策略收紧则拒绝。实现完成前相关输入继续 fail-closed。

## 5. 验收要求（DEC-05 已批准）

真实 PostgreSQL + HTTP 测试至少覆盖：无映射的 Workflow 专属输入、映射字段的 read/write usage、Hidden/WriteOnly/Masked、跨部门/跨应用 Task、受理后策略变更、Outbox 重投、审计脱敏和失败结果幂等重放。测试必须同时验证 Operation acceptance 与 Workflow consumer，不得只测试 InputSchema validator。

## 9. Workflow Operation application/binding identity hardening (IMPLEMENTED_NOT_VERIFIED)

- `IWorkflowActionPort.ResolvePublishedWorkflowVersionAsync` now requires both authoritative application UUID and application code. The Workflow adapter resolves application UUID through `IApplicationRepository`, verifies the supplied code, then resolves the exact published Workflow version by application UUID.
- Operation acceptance and Outbox consumption pass the same application UUID; this closes the case where a tampered event payload supplies another application's code while retaining the original Operation execution id.
- Workflow Outbox consumer now reloads the exact published parent Operation definition by accepted execution operation_id/version and verifies ApplicationDbId, lifecycle, operation_kind, workflow_id, pinned workflow_version (start), and action (task action) against the immutable binding before invoking Workflow runtime.
- Start events additionally verify the exact parent input hash, idempotency key, correlation id, target entity and target record against the accepted execution; task-action events carry and verify the accepted input hash and correlation id. Task-action consumer also re-resolves the task and requires its target business record to equal the accepted Operation execution target.
- Malformed/mismatched accepted envelopes now terminally finalize the parent Operation execution rather than leaving it Accepted indefinitely. Retryable runtime/authorization failures remain unfinalized and retryable.
- Added PostgreSQL acceptance test source that tampers workflow_id in the persisted Outbox payload and asserts parent failure + idempotent replay; added cross-application port lookup assertion. Tests not yet run.

## 6. 2027-01-02 已批准 DEC-05 的纵向实现增量（IMPLEMENTED_NOT_VERIFIED）

- Task input authorization port 现要求父 Operation 的 `authorization.action`，acceptance 与 Outbox consumer 使用同一个 pinned action；consumer 不再硬编码 `update`。
- `entity_field` 绑定按 exact application/entity/version/field 解析；target record 的 `definition_version` 必须与绑定版本一致；字段必须存在且可写，`readonly=true`、computed、`system_column`、`relation_table` 拒绝；同一 entity field 不允许由多个 task input property 重复绑定。
- Acceptance 与 consumer 对实际提交的 entity_field 属性执行 A3 PDP、record scope、field `write` usage 检查；workflow_only 属性不进入 entity field 授权集合。consumer 重新使用当前 A3 policy，策略收紧后会终态拒绝，不完成任务。
- `OperationRecordSnapshot` 增加 `DefinitionVersion`，PostgreSQL record snapshot 查询同步读取；用来阻止 Workflow Task 对旧/不同定义版本的记录应用新版本字段绑定。
- Workflow Task action 的所有 Operation audit payload 自动脱敏 task `input` 下所有属性值；Outbox 只保存 `input_protected`，不保存明文输入。
- 新增 `WorkflowTaskResultProjector`：Workflow API 的 instance/task/list/claim/complete/reject/transfer 返回路径，对 entity_field 结果按当前 A3 read + record scope + FieldPolicy 投影；Hidden/WriteOnly 不回显，Masked 走既有 masker，workflow_only 仍保留 workflow 语义值。
- 新增 B5 PostgreSQL 集成测试源码：只读字段绑定拒绝、acceptance 后策略收紧由 consumer 重检拒绝、WriteOnly 字段结果 API 不回显、审计/Outbox 不泄露明文 task input。所有新增测试仍需 CI 全绿验证。