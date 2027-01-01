# REM-002 实施计划（IMPLEMENTATION-PLAN）

- 状态：`PLAN_SUBMITTED`（Gate R0 方案提交；编码实施受 `BLOCKED: CONTRACT_UNDEFINED` 阻塞，待 PCR 批准后按 Gate 推进）
- 基线：`remediation/remaining-r0` HEAD `20270ec`
- 原则：只读调查已完成；不复制 Workflow 引擎；不新增平行 CRUD 引擎；不直接调数据库绕过 Operation；不恢复 `LEGACY_WRITE_DISABLED` 直接写入能力；父/子授权只走正式 A3 端口；所有结论以现有代码证据为准。
- 依赖文档：`CURRENT-STATE.md`、`GAP-ANALYSIS.md`、`DEPENDENCY-MAP.md`、`TEST-COVERAGE-ANALYSIS.md`、`PROTOCOL-CHANGE-REQUEST.md`。

---

## 1. 目标与范围

统一所有业务写入（Create/Update/Delete、主从聚合变更、Business Action、Start Workflow、Submit/Approve/Reject Workflow Task、关系写入）到 Operation 执行管线：

1. 每类写入有固定版本化的 Operation 定义（`operation_id` + `version`），无第二条业务写入路径。
2. 主从聚合在一个 `IOperationTransaction` 内完成：主记录 + 子记录增/改/删/替换；任一失败整批回滚。
3. 父/子/关系授权由 A3 PDP + 记录级授权 + 字段写策略在事务内复核，不能只检查父记录存在。
4. 幂等、并发、审计、Outbox、事件处理统一契约；Workflow/BEP 仅作为被 Operation 调用的执行引擎/协作端口，不复制其状态机。
5. 旧 CRUD 写入口（records/relations）最终移除开关与端点写能力；迁移期调用者全部迁移。

**不在本轮（R0）实施**：任何代码/Schema/迁移/配置/测试修改；不启动 D3 写能力开发（`D0-OPEN-ISSUES.md:9`）。

---

## 2. 6.4 统一执行管线 13 步（逐类操作适用性）

> 说明：10-Agent 指令第 5 节列 12 环（主体确认→返回结果），本计划按任务书 6.4 展开为 13 步，将“事务提交/失败回滚”单列为第 13 步，确保事务语义显式化。每步标注事务内外与适用操作。

| 步骤 | 内容 | 事务 | Create | Update | Delete | Create Master+Children | Create Child | Update/Delete Child / Replace Collection | Business Action | Start Workflow | Submit/Approve/Reject Task | 适用性说明 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 1 主体确认 | 从服务端认证上下文构造 `PrincipalContext`，拒绝 bootstrap Admin 用于 runtime | 外 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 所有入口统一由 `AdminIdentity.RequireBusinessPrincipalContext` 提供；见 `OperationEndpoints.cs:169`、`WorkflowEndpoints.cs:297` |
| 2 Operation 解析 | 解析已发布固定版本定义（`operation_id` + `operation_version`），拒绝未发布 | 外 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 复用 `OperationRuntime.cs:103-131`；新类型需契约扩展 |
| 3 输入校验 | JSON Schema + 目标/关系/子记录参数校验（禁止客户端伪造父 UUID/子归属） | 外 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | `OperationRuntime.cs:133-146`；关系/子参数现于事务内解析（`:1566-1597,1727-1739`），新契约要求前置可校验部分前置、关系存在性/授权在事务内复核 |
| 4 授权检查 | 实体 PDP + 记录级行范围 + 字段写策略 + 父/子/关系级授权；拒绝在幂等读取前返回 403 | 外预检 + 事务内锁内复核 | 适用 | 适用 | 适用 | 适用 | 适用（父 PDP + 父记录授权） | 适用（父/子 PDP + 双方记录授权 + 关系授权） | 适用（动作实体 PDP + 目标记录授权 + 字段策略） | 适用（目标记录 PDP/记录级授权；工作流定义可见性） | 适用（任务所属记录/实例 PDP + 候选策略 + 记录级授权） | 现 `OperationRuntime.cs:169-190,229-253,519-527,658-666,1023-1031,1604-1620,1763-1789`；BEP/Workflow 现无 PDP，需补 |
| 5 幂等检查 | 幂等键必填策略校验、principal 作用域查重、请求指纹、重放/冲突/InProgress | 外查重 + 事务内唯一索引抢占 | 适用（建议 create/action/start 强制 required） | 适用 | 适用（强制键+expected_version） | 适用 | 适用 | 适用 | 适用（强制 required） | 适用（强制 required，受理级幂等） | 适用（强制 required，任务动作级幂等） | 现 `OperationRuntime.cs:148-167,255-310,2006-2133`；Workflow/BEP 现缺失，见 GAP-08/09/10/14 |
| 6 并发控制 | `expected_version` 校验 + `SELECT ... FOR UPDATE` + 条件 UPDATE；聚合需父/子/成员版本或集合版本 | 事务内 | 不适用（`concurrency_policy.mode=none`，`OperationDefinitionParser.cs:287-293`） | 适用（按 policy） | 适用（强制） | 主适用；子创建无旧版本 | 适用（父锁） | 适用（每个被改/删子记录 expected_version 或集合 revision） | 适用（目标聚合版本） | 适用（启动幂等 + 受理记录唯一；不锁业务记录） | 适用（任务版本/状态条件 UPDATE + expected_version） | 现 `OperationRuntime.cs:505-547,1313-1357,1416-1430`；子记录并发保护需新契约 |
| 7 业务规则 | preconditions/state_transitions/rules/effects/invariants + A-2 值校验；子记录同样执行声明规则 | 事务内 | 适用 | 适用 | 适用（无 effects） | 主适用；子适用 | 子适用 | 适用 | 适用（Action 步骤/条件） | 不适用（流程引擎内部条件由其定义负责，但启动前 preconditions 适用） | 适用（任务提交输入 schema/规则） | 现主记录 `OperationRuntime.cs:549-746`；子记录缺（GAP-04） |
| 8 数据写入 | 经正式事务协作端口写目标记录/子记录/关系；禁止 D 私有 SQL 或直接调 BusinessDataRuntime | 事务内 | 适用 | 适用 | 适用（软删+删除策略） | 适用（主+子同一 `IOperationTransaction`） | 适用（子插入） | 适用（子更新/删除/替换；需引用校验与删除策略） | 适用（动作声明的写入组合；可复用 BEP 节点但 BEP 实例写入受 Operation 管辖） | 仅写“受理/幂等/审计/Outbox”（业务写由 Workflow 引擎在独立事务幂等消费） | 写“任务动作受理/幂等/审计/Outbox”+经 Workflow 命令端口执行任务状态迁移 | 现 `OperationRuntime.cs:750-765,1116-1156,1416-1430,1551-1701`；需补引用/删除策略/关系/子变更 |
| 9 审计 | 同事务 append-only `operation.audit_event`，含 before/after/output、子记录明细、敏感字段脱敏 | 事务内 | 适用 | 适用 | 适用 | 适用（父+子审计条目或聚合审计明细） | 适用 | 适用（每个子变更明细） | 适用 | 适用（受理审计；Workflow 执行结果可追加关联审计） | 适用（审批/驳回/提交审计） | 现 `OperationRuntime.cs:856,1249,1515,1913,2356-2426`；子记录独立审计缺（GAP-04）；Workflow/BEP 缺（GAP-08/09/10） |
| 10 Outbox | 同事务写 `operation.outbox_event`（声明 domain_events；新动作写标准事件类型） | 事务内 | 适用 | 适用 | 适用 | 适用（父+子事件契约） | 适用 | 适用（子事件/集合替换事件） | 适用 | 适用（`workflow.start.requested` 等标准事件） | 适用（`workflow.task.submitted/decided` 等） | 现 `OperationRuntime.cs:874,1266,1532,2428-2467`；BEP/Workflow 缺 |
| 11 事件处理 | 提交后异步分发：租约认领、重试、退避、死信；消费者幂等 | 事务外（异步） | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用（Workflow 消费受理事件并启动，失败重试/恢复） | 适用（Workflow 消费任务动作并推进，失败重试/恢复） | 现 `PostgresOutboxDispatcher.cs:19-340`，已注册 `CompositeOutboxDeliveryHandler` 按 event_type 路由；未注册 legacy domain event 保留 NoOp 兼容，未注册 `workflow.*` / `business_action.*` 事件保持 retryable；正式 Workflow/BEP 消费者与 operation_execution_id 幂等受理记录仍缺 |
| 12 返回结果 | 输出 Schema 校验 + 字段策略投影；异步动作返回受理结果（execution_id/status=InProgress 或 Accepted） | 事务内构造/提交后返回 | 适用 | 适用 | 适用 | 适用（含 children 输出） | 适用 | 适用 | 适用 | 适用（返回受理 ID，不谎称已完成） | 适用（返回受理/执行结果） | 现 `OperationRuntime.cs:769-781,1158-1176,1433-1443,2164-2324`；新异步状态需契约 |
| 13 事务提交/回滚 | 成功 commit；任何授权/校验/写入/审计/Outbox/提交前故障整体 rollback；技术失败不落审计/Outbox | 事务边界 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用 | 适用（受理事务与 Workflow 执行事务分离，见 6.6） | 适用（受理事务与 Workflow 任务迁移事务分离/协作端口约定） | 现 `PostgresOperationTransactionRunner.cs:40-70`；Workflow/BEP store 无整体事务需修复（GAP-13） |

### 2.1 事务内外边界（目标）

- **事务外**：主体确认、定义解析、输入 Schema、幂等策略校验、实体级 PDP、幂等查重/重放读取、记录级非锁预检、响应投影准备。
- **事务内**：execution/idempotency 声明、目标与父/子记录锁、记录级/字段/关系授权复核、并发版本、规则/校验、业务写入、审计、Outbox、提交前故障注入。
- **事务后**：Outbox 异步分发、事件消费者（Workflow 启动/推进、BEP 节点）、重试/死信/人工恢复。

---

## 3. 6.5 主从表授权与事务边界

### 3.1 授权（不得只查父记录存在）

1. **主实体**：实体级 PDP（`authorization.action`）+ 记录级行范围（`IRecordAuthorizationEvaluator`）+ 字段写策略（含 `usages=write`），沿用 `OperationRuntime.cs:169-190,519-527,658-666`。
2. **父记录绑定/子记录归属**：
   - 关系定义校验：已发布、类型 `one_to_many`/`one_to_one`、方向匹配、`target_field_id` 非空（现有 `OperationRuntime.cs:1566-1578,1727-1739`）。
   - 父记录 `LockRecordAsync FOR UPDATE`；不存在/已删分别 404/409（`:1743-1761`）。
   - 父实体 PDP 动作必须可配置（新契约 `parent_authorization.action`，不再硬编码 `update`，见 `OperationContractConstants.cs:62-64`）；记录级行范围授权复核（`:1781-1789`）。
   - **关系级授权**：新增 A3 能力判定主体是否有权在给定关系上创建/移动/解绑子记录（需 A3 提供端口/策略字段；当前无）。
3. **子记录**：
   - 子实体 PDP 动作按操作类型（create/update/delete），不再仅 `ChildPdpActionCreate`（`:1604-1620`）。
   - 子记录自身记录级授权（现有 create 用 synthetic snapshot，`:1657-1674`；update/delete 用锁内真实 snapshot 复核）。
   - 子字段写策略与输出投影按子实体 FieldPolicies（`:1666-1674`、`OperationReplayOutputProjector`）。
4. **集合/聚合授权**：替换集合必须对“被删旧子记录”逐条做 delete 授权与记录级复核，对新/改子记录逐条做 create/update 授权；任一拒绝整批回滚。
5. **禁止**：仅检查父记录存在；信任客户端 UUID/归属；D 层自建权限判断（必须走 A3 `IAuthorizationPdp`/`IRecordAuthorizationEvaluator`）。

### 3.2 事务边界

- 主记录与所有子记录增/改/删/替换在同一 `IOperationTransaction`（单 NpgsqlConnection + 单事务）内执行；当前主从创建已如此（`OperationRuntime.cs:1116-1156`、`PostgresOperationTransactionRunner.cs:40-70`），新子变更复用同一模式。
- 锁顺序固定：父记录 → 主记录 → 子记录按 `relationship_id` 稳定顺序 → 子记录按输入/ID 稳定顺序，避免死锁。
- 业务记录写入必须经正式协作端口（PCR-003 建议的 BDM 事务协作），不得 D 私有 SQL；在端口落地前保留现状并标记基线债务，但新能力不得扩大直接 SQL 面。
- 引用完整性校验与删除策略（restrict/cascade/soft_delete/set_null、many-to-many 清理）必须由 BusinessData 正式端口在同一事务内提供，禁止 Operation 复制一套语义（GAP-02/03）。
- `IStorageMappingResolver.ResolveOrCompileAsync` 元数据写入需与事务边界对齐或明确预解析，避免事务回滚后 mapping 残留（GAP-12）。

---

## 4. 6.6 Operation 与 Workflow 边界

**硬约束**：不得复制 Workflow 引擎；不把 Workflow 状态机搬进 Operation；不建立 Operation → Workflow.Application 的反向工程引用（依赖方向保持 Workflow → Operation，见 `D0-DEPENDENCY-MATRIX.md:14-15,41`）。由 Operation 定义正式抽象端口，Workflow 模块实现适配器，宿主 DI 接线。

### 4.1 端口设计（Operation 定义、Workflow 实现）

- `IWorkflowActionPort`（建议位于 `Operation.Application.Abstractions`，由 Workflow 实现）：
  - `AcceptStartAsync(WorkflowStartRequest, OperationExecutionContext)`：幂等受理启动，返回受理/实例引用；内部调用既有 `IWorkflowRuntime.StartAsync`（不复制引擎）。
  - `ExecuteTaskActionAsync(WorkflowTaskActionRequest, OperationExecutionContext)`：按任务动作（claim/complete/reject/transfer）调用既有 `IWorkflowRuntime` 方法。
- 可选事务协作端口 `IWorkflowTransactionPort`（仅当 PCR 批准“同事务”时）：允许 Operation 事务持有 Workflow 状态写入连接；否则按 4.2 异步受理。

### 4.2 Start Workflow 经 Operation

1. 定义：`operation_kind = "workflow_start"`（或 `operation_kind = "action"` + `action_binding: { type: "workflow_start", workflow_id, workflow_version? }`），固定版本；`idempotency_policy.required = true`；`authorization.action` 绑定目标实体/记录 PDP；可选 `preconditions`/`rules`。
2. 同步阶段（Operation 事务内）：主体确认 → 定义解析 → 输入校验 → 目标记录 PDP + 记录级授权 → 幂等声明/指纹 → 写 `operation.execution`（状态建议 `Accepted`/`InProgress`）、`idempotency_record`、`audit_event`、`outbox_event`（标准事件 `workflow.start.requested`，payload 含 application/workflow_id/version/target/input/operation_execution_id/idempotency_key）→ commit。**不在此事务内写 Workflow 实例**（符合 D-ADR-004：“Workflow 启动走合规的持久事件/受理和幂等消费，不称其与业务写是一笔事务”）。
3. 异步消费：Outbox 消费者（幂等键 = `operation_execution_id` 或 `workflow:{execution_id}`）调用 `IWorkflowActionPort.AcceptStartAsync` → 既有 `WorkflowRuntime.StartAsync`；Workflow 侧以 `(application_id, workflow_id, business_key)` 或受理记录唯一约束保证重复消费不产生第二个实例（需迁移/契约新增唯一约束，见 PCR）。
4. 启动失败恢复：Outbox 重试/退避/死信；消费端按幂等键查已有实例/受理状态，崩溃后重放不重复；失败达到上限进入死信并允许受控重放/人工恢复；Operation 侧可通过 execution 查询/恢复接口查看受理状态，不自动重试 `OutcomeUnknown`。

### 4.3 Submit / Approve / Reject / Claim / Transfer Workflow Task 经 Operation

1. 定义：`operation_kind = "workflow_task_action"`（或 `action_binding.type = "workflow_task_action"`，`action` ∈ `claim|complete|reject|transfer`）；输入含 `task_id`、`expected_version`（任务版本/状态令牌）、`input`/`reason`/`to_principal_id`；`idempotency_policy.required = true`；`authorization.action` 映射到任务业务实体/记录 PDP，保留 Workflow 候选角色/部门策略作为附加约束（不能只靠它）。
2. 同步阶段（Operation 事务内）：主体确认 → 定义解析 → 输入校验 → 目标/任务关联记录的 PDP + 记录级授权 + 字段策略（审批意见/结果字段）→ 幂等声明/指纹 → 写 execution/idempotency/audit/outbox（`workflow.task.submitted` / `workflow.task.decided`）→ commit。
3. 执行阶段：通过 `IWorkflowActionPort.ExecuteTaskActionAsync` 调用既有 `WorkflowRuntime`（保持其状态机、条件 UPDATE、输入 Schema、实例推进逻辑）。事务边界二选一（由 PCR 决定）：
   - **推荐（与 D-ADR-004 一致）**：受理与执行分离——Outbox 消费者幂等执行 Workflow 动作；任务动作重复请求由 Operation 幂等重放 + Workflow 条件 UPDATE/终态重放双重保证。
   - 备选（仅当 PCR 批准事务协作端口）：任务状态写入与 Operation audit/outbox 同事务；但下游 `operation` 步骤仍在独立事务执行（保持幂等键 `workflow:{instance}:{step}`）。
4. 重试/幂等：Operation 幂等键防重复受理；Workflow 任务动作已有条件 UPDATE/终态重放（`WorkflowRuntime.cs:583-588,663-672`）；Outbox 重试不重复推进；`OutcomeUnknown` 不自动重试，进入人工恢复。
5. 不复制引擎：任务状态机、实例推进、计时器、等待、事件 inbox 仍由 Workflow 模块负责；Operation 只负责“业务动作入口 + 授权/幂等/审计/Outbox + 调用端口”。

### 4.4 BEP 与 Business Action

- BEP 保留为受控 DAG 执行引擎；其 Start/Resume 也应按 4.2 思路纳入 Operation 受理（或作为 Business Action 的内部执行端口），BEP 实例/节点状态写入与 audit/outbox 一致性由 BEP 工程修复（GAP-10/13）。
- Business Action 定义协议（PCR）：`operation_kind = "action"` + `action_binding`（可引用 BEP 定义或有序 Operation 步骤/Workflow 动作），由 `OperationRuntime` 统一授权/幂等/审计/Outbox；动作步骤经端口调用现有引擎，禁止平行引擎。

---

## 5. 6.7 旧写入口清理计划

### 5.1 调用者清单（证据见 `CURRENT-STATE.md` Q10）

| 调用者 | 位置 | 调用内容 | 迁移策略 |
|---|---|---|---|
| Operation 集成测试夹具 | `tests/Operation.IntegrationTests/Support/OperationApiTestBase.cs:42-58,271-291` | 默认开启开关，`SeedBusinessRecordsAsync` POST records | 改用直接数据库播种 helper（仅测试夹具）或已发布 create Operation；夹具默认 `legacyRecordWritesEnabled=false`；保留默认拒绝测试 |
| BusinessData API 测试 | `tests/BusinessData.IntegrationTests/Api/RuntimeApiTestSupport.cs:42`、`RuntimeRecordApiTests.cs`、`RuntimeRelationApiTests.cs`、`RuntimeAggregateApiTests.cs` | 开启开关测试旧 CRUD/关系行为 | 迁移为“Operation 契约测试”+ 保留少量直接 `BusinessDataRuntime` 单元/仓储测试；旧 HTTP 写测试改为断言 403/404 |
| Query API 测试 | `tests/Query.IntegrationTests/Api/QueryApiTestSupport.cs:41` | 开启开关播种 | 改用数据库 helper 或 Operation 播种 |
| Workflow API 测试 | `tests/Workflow.IntegrationTests/Support/WorkflowApiFactory.cs:43` | 开启开关播种 | 改用数据库 helper 或 Operation 播种 |
| e2e 播种脚本 | `e2e/scripts/seed.mjs:386,408` | POST records 创建 customer/sales_order | 发布 create Operation（customer/order，含主从）并用 Operation execute 播种；或仅测试夹具直接 SQL 播种（需明确 e2e 允许 fixture SQL 边界） |
| e2e 用例 | `e2e/tests/e2e.spec.ts:115` | POST records 创建 order | 改走 `operations/.../execute`；验证 `LEGACY_WRITE_DISABLED` 的负向用例保留 |
| 前端记录适配器 | `src/frontend/src/ui-runtime/data-adapters/record-api-adapter.ts:191,236,263`；`data-sources.ts:86-111` | create/update/delete 调旧 records 端点 | 移除写方法或改由 `OperationApiAdapter`（`operation-adapter.ts:323`）实现；表单数据源写操作迁移到 Operation 定义；读 `get/query` 保留 |
| 前端 Workflow Task | `src/frontend/src/shared/api-client/workflow-task-api.ts:76` | 直接调 `/api/v1/runtime/workflow-tasks` | 6.6 落地后改为调用对应 Operation execute；保留任务列表/详情只读或按新契约 |
| 脚本 | `scripts/init-dev-db.ps1` | 仅数据库初始化 | 无需迁移；检查是否新增业务播种脚本并约束走 Operation |

### 5.2 兼容与迁移策略

1. **阶段 1（契约冻结后）**：新增 Operation 定义类型与端点/错误码；旧端点保持默认 403 `LEGACY_WRITE_DISABLED`；修复禁用消息路径为实际 `/api/v1/runtime/applications/{applicationCode}/operations/{operationId}/execute`（`LegacyWritePolicy.cs:14-15` vs `OperationEndpoints.cs:49`）。
2. **阶段 2（调用者迁移）**：按 5.1 逐个迁移测试夹具/e2e/前端；每迁移一处增加对应 Operation 集成测试；迁移期仅测试夹具允许显式 `legacyRecordWritesEnabled=true`，生产默认值保持 false。
3. **阶段 3（开关移除）**：当以下条件全部满足后删除 `LegacyWritePolicy`、`Runtime:LegacyRecordWrites:Enabled` 配置、`RuntimeRecordEndpoints` 的 POST/PATCH/DELETE 与 `RuntimeRelationEndpoints` 的 POST/DELETE 映射（或统一返回 404/405），并同步更新 `MIGRATION-PLAN`/OpenAPI：
   - 全仓（`src/backend`、`src/frontend/src`、`e2e`、`scripts`、`tests`）grep 无业务写调用旧端点（仅保留断言默认拒绝的测试）；
   - create/update/delete/聚合/关系/Business Action/Workflow 动作均有已发布 Operation 定义与真实 PG 测试；
   - D3 已切换到新写路径并通过 Gate；
   - e2e 全绿且无 `LegacyRecordWrites` 环境变量；
   - 读接口（GET records/relations）保留不变。
4. **回滚策略**：代码回滚可恢复旧端点；已发布 Operation 定义与业务记录数据兼容；开关移除前保留一次版本发布通知与回归记录（D-ADR-004 替代与迁移要求）。

### 5.3 移除条件清单（验收门禁）

- [ ] `grep -R "Runtime:LegacyRecordWrites\|LegacyRecordWrites" src tests e2e scripts` 仅剩历史文档/测试断言（无写调用）。
- [ ] 旧写端点无调用者；`RuntimeRecordEndpoints` 仅保留 GET；`RuntimeRelationEndpoints` 仅保留 GET。
- [ ] 前端无 `RecordApiAdapter.create/update/delete` 调用路径；e2e 不依赖旧写端点。
- [ ] 新增负向测试：旧写端点返回 404/405（或明确拒绝码）且无任何业务行/审计/Outbox 写入。
- [ ] many-to-many link 有 Operation 写模型替代（GAP-06 解除）后才可移除关系写端点。

---

## 6. 6.8 验收清单

### 6.8.1 功能与一致性（真实 PostgreSQL，无 Mock 冒充）

- [ ] Create / Update / Delete 单记录经 Operation；字段策略拒绝/业务校验失败/并发冲突/重复删除返回约定错误码且无部分写入。
- [ ] 主从聚合：主+子创建成功；任一子记录校验/授权/字段策略/关系非法/并发失败整批回滚（主/子/execution/idempotency/audit/outbox 均为 0）。
- [ ] 子记录更新/删除/替换集合：同一 Operation 原子完成；逐子记录授权/版本/删除策略；父记录锁与授权复核；失败整批回滚。
- [ ] 父记录授权：跨部门/跨用户/不可见父/已删父/伪造 UUID/无 PDP 权限均拒绝且无写入；不信任客户端父 UUID。
- [ ] 关系级授权与 many-to-many link 写模型（经 Operation）生效，无绕过。
- [ ] Business Action 定义/执行经 Operation：固定版本、授权、幂等、审计、Outbox、重试/恢复。
- [ ] Start Workflow 经 Operation 受理：幂等、重复请求不产生重复实例、Outbox 事件可重放、启动失败恢复（崩溃/重试/死信/人工恢复）。
- [ ] Workflow Task Submit/Approve/Reject/Claim/Transfer 经 Operation：授权（PDP+记录级+候选策略）、幂等、并发冲突、审计、Outbox、重试；不复制 Workflow 引擎。
- [ ] 删除策略（restrict/cascade/soft_delete/set_null、many-to-many）与引用完整性校验经 Operation 与 BusinessData 正式端口一致生效。
- [ ] 子记录独立审计/事件契约（或聚合审计明细）满足可追溯要求。

### 6.8.2 安全与边界

- [ ] 所有业务写入口经 Operation；代码级证据（端点/调用图/grep）证明无第二条写入路径。
- [ ] 授权拒绝在幂等读取之前 fail closed；重放按当前权限重新校验记录范围；字段策略含 `usages=write`。
- [ ] Operation 事务内复核父/子/关系授权；不存在仅检查父记录存在。
- [ ] Operation 不引用 Workflow 实现；Workflow 适配器依赖 Operation 契约；无反向工程引用/循环。
- [ ] 旧写端点默认禁用且无直接写入能力；移除开关后不存在绕过。

### 6.8.3 幂等、并发、审计、Outbox

- [ ] 幂等键唯一索引/指纹/重放/冲突/InProgress 契约覆盖 create/update/delete/action/start/task；高风险动作强制 required。
- [ ] 并发争用（同键并发、同 expected_version 并发、子记录并发、任务并发）仅一个成功；其余 409/重放符合契约。
- [ ] 审计 append-only、同事务、敏感字段脱敏；Outbox 同事务、租约/重试/退避/死信、消费者幂等。
- [ ] 故障注入（审计前/Outbox 前/提交前/进程崩溃）证明业务记录、业务事件、审计、幂等结果遵守契约；OutcomeUnknown 不自动重试。

### 6.8.4 旧入口清理与文档

- [ ] 5.3 门禁全部通过；`LegacyWritePolicy`/配置/旧写路由移除；OpenAPI/契约文档/迁移计划同步。
- [ ] 测试覆盖矩阵（`TEST-COVERAGE-ANALYSIS.md`）中 P0 缺口全部补齐并通过真实 PG。
- [ ] 依赖矩阵更新（`DEPENDENCY-MAP.md`），PCR 批准记录与实现提交可追溯。

---

## 7. 建议实施顺序（PCR 批准后）

| 阶段 | 内容 | 依赖 | 退出条件 |
|---|---|---|---|
| S0 | 审批 PCR（`PROTOCOL-CHANGE-REQUEST.md`），冻结契约/错误码/端口 | Operation/BDM/A3/Workflow/BEP 负责人 | 解除 `BLOCKED: CONTRACT_UNDEFINED` / `PROTOCOL_CHANGE_REQUIRED` |
| S1 | 契约扩展：子记录命令/关系写入/Business Action/Workflow 动作 Operation 类型 + Schema/Parser/错误码 | S0 | 单元/契约/Schema 测试通过 |
| S2 | 事务协作端口：引用校验、删除策略、事务内授权端口、映射解析边界 | S1 + BusinessData | 真实 PG 双路径一致性测试 |
| S3 | OperationRuntime：子记录增改删/替换、关系写入、Business Action 执行、Workflow 受理/任务动作端口 | S2 | 写模型集成测试全绿 |
| S4 | Workflow/BEP 适配器：`IWorkflowActionPort` 实现、受理事件消费者、幂等/恢复、store 事务修复 | S3 + Workflow/BEP | 启动/任务/恢复测试全绿 |
| S5 | 旧入口清理：迁移测试夹具/e2e/前端，移除开关与旧写路由 | S3/S4 | 5.3 门禁通过 |
| S6 | 全量回归（真实 PG + e2e + D6 验收） | S5 | 6.8 清单全部勾选 |
