# REM-002 现状图：Operation 完整业务写入体系（Gate R0）

- 任务包：DOC-D-REMAINING-001 / REM-002 Operation 完整业务写入体系
- 分支：`remediation/remaining-r0`，HEAD `20270ec`
- 状态：`PLAN_SUBMITTED`（Gate R0 只读调查与方案已提交；实施受 `BLOCKED: CONTRACT_UNDEFINED` 阻塞，见 `PROTOCOL-CHANGE-REQUEST.md`）
- 调查方式：仅静态读取源码、Schema、迁移与测试；未运行会改变数据库/文件的测试，未修改任何代码、Schema、迁移、配置或测试。
- 范围：`src/backend/Modules/Operation/**`、`Workflow/**`、`BusinessData/**`、`Platform.Api/Endpoints/*`、`Authorization` 公开面、`definitions/schemas/operation/*`、`database/migrations/001–010`、`tests/**`、`src/frontend/src`、`e2e`、`scripts`。

---

## Main 分支后续实现增量（2027-01-01）

以下内容是 Gate R0 静态基线之后的 main 分支实现，不回写或篡改上面的历史调查结论：

- 旧 CRUD 写入开关已移除并固定拒绝；Operation 是唯一当前业务记录写入入口。
- REM-OP-003 已冻结并完成首轮实现：`IBusinessDataTransactionScope` + `IBusinessDataWritePort`；Operation 的 entity create/update/delete 与子记录创建调用 BusinessData ambient-transaction port。
- `Operation.Infrastructure` 已移除对 `business.business_record` 的 INSERT/UPDATE/DELETE SQL；BusinessData 在调用方事务中负责 mapping resolve/compile/save、引用校验/规范化、删除策略及记录/关系持久化。
- Operation transaction scope 与 BDM repositories 共用同一 PostgreSQL connection/transaction；mapping 首次创建使用 transaction-level advisory lock。新增单测验证 BDM mapping provisioning 与 record insert 使用同一 scope。
- Operation 仍保留事务内业务记录读取/锁定用于 A3 记录授权和 expected_version；关系动作 REM-OP-006 仍为 Batch B，旧 relation endpoints 继续固定 403。
- 上述改动尚未执行统一测试或 CI；真实 PostgreSQL 故障回滚验证留待 R2-5。

## 1. 结论摘要

1. **单记录 Create/Update/Delete 已统一到 Operation**：`operation_kind` 仅支持 `update`（缺省）/`create`/`delete`（`OperationDefinitionParser.cs:109-119`、`operation-definition.schema.json:167-172`）；三种写入均走 `OperationRuntime.ExecuteAsync` 固定管线，同一 `IOperationTransaction` 内写 `business.business_record`、`operation.execution`、`operation.idempotency_record`、`operation.audit_event`、`operation.outbox_event`（`OperationRuntime.cs:81-375, 377-494, 750-892, 895-1283, 1285-1549`）。
2. **主从创建已实现，但只覆盖“主记录 + 子记录创建”**：`child_collections` 在 `create` 事务内先插主记录再逐条插子记录，任一失败整体回滚（`OperationRuntime.cs:1116-1156, 1551-1701`）；`parent_binding` 锁父记录并做父实体 PDP `update` + 记录级行范围授权后注入外键（`OperationRuntime.cs:1703-1793`）。
3. **子记录更新/删除/替换集合没有实现**：Schema 与 Parser 仅允许 `create` 使用 `child_collections`/`parent_binding`，`update`/`delete` 无子记录寻址、无子记录 expected_version、无替换集合语义（`OperationDefinitionParser.cs:287-317`、`operation-definition.schema.json:283-325`）。PCR-002 验收报告亦如实声明未实现（`docs/remediation/PCR-002/ACCEPTANCE-REPORT.md:17`）。
4. **Business Action 没有定义协议与执行入口**：Operation 契约中不存在 `business_action`/`action` 类型；效果只有 `set_field`（`OperationDefinitionParser.cs:495-507`、`OperationContractConstants.cs:66-67`）。BEP 是独立 DAG 执行计划（`BepRuntime.cs:13-19`、`BepEndpoints.cs:85`），不是 Business Action 定义协议；BEP 的 operation 节点会调用 `IOperationRuntime`（`BepRuntime.cs:1024-1030`），但 BEP 启动/节点检查点自身不经过 Operation。
5. **Workflow 启动/认领/完成/拒绝/转交均不经过 Operation**：`WorkflowEndpoints` 直接调用 `IWorkflowRuntime`（`WorkflowEndpoints.cs:289-424`），`WorkflowRuntime` 直接写 `workflow.*` 表（`PostgresWorkflowStore.cs:169-...`）；只有 Workflow 内部的 `operation` 步骤调用 `IOperationRuntime`（`WorkflowRuntime.cs:1544-1581`）。Workflow 模块自身无 Operation 执行记录、审计或 Outbox。
6. **仍有绕过 Operation 的写入路径**：
   - 旧 CRUD 端点默认 403 `LEGACY_WRITE_DISABLED`，但开关 `Runtime:LegacyRecordWrites:Enabled` 仍存在且测试夹具/e2e 仍在调用（`LegacyWritePolicy.cs:12-21`、`appsettings.json:13-15`、`RuntimeRecordEndpoints.cs:76/131/171`、`RuntimeRelationEndpoints.cs:62/118`）。
   - `RuntimeRelationEndpoints` 的 many-to-many link 创建/删除被禁用后，**Operation 没有对应关系写入类型**，当前无替代写路径。
   - BEP `execute/resume` 直接写 `operation.bep_instance`/`operation.bep_node_execution`（`BepEndpoints.cs:85/98`、`BepRuntime.cs:121`、`PostgresBepStore.cs:377/417/460`）。
   - Workflow `start/claim/complete/reject/transfer/cancel/resume` 与集成事件投递直接写 `workflow.*`（`WorkflowEndpoints.cs:109-192`、`IntegrationWorkflowEndpoints.cs:25`、`WorkflowRuntime.cs:47-807`）。
   - 前端 `RecordApiAdapter.create/update/delete` 仍指向旧 records 端点（`record-api-adapter.ts:165-290`），`RecordFormDataSource` 暴露 `create/update`（`data-sources.ts:86-111`）；e2e seed 与用例仍直接 POST records（`e2e/scripts/seed.mjs:386/408`、`e2e/tests/e2e.spec.ts:115`）。
7. **审计/Outbox 只覆盖 Operation 成功/业务拒绝路径**：Operation 成功与 `Rejected` 在事务内写 audit（`OperationRuntime.cs:856, 1249, 1515, 1913`），成功路径写 outbox（`:874, 1266, 1532`）；技术失败/校验失败回滚不落审计。BEP、Workflow、旧 CRUD、关系端点均不写 `operation.audit_event`/`operation.outbox_event`；全局 `AuditMiddleware` 只记录 HTTP 请求级 `http.request` 审计（`Middleware/AuditMiddleware.cs:15-62`），不是业务写入审计。
8. **Operation 与 BusinessData 写入语义存在差异**：Operation 直接通过 `PostgresOperationTransactionRunner` 写 `business.business_record`（`PostgresOperationTransactionRunner.cs:206-305`），**未执行** `BusinessDataRuntime` 的引用完整性校验（`BusinessDataRuntime.cs:786`）和删除策略（`BusinessDataRuntime.cs:506-679`：restrict/cascade/soft_delete/set_null、many-to-many 清理）；Create 也未调用 `NormalizeReferenceValues`（`BusinessDataRuntime.cs:75, 212, 474`）。`OperationRuntime` 依赖列表中没有引用校验器/删除策略端口（`OperationRuntime.cs:36-74`）。
9. **幂等与并发按入口不一致**：Operation 有 principal 作用域幂等键 + 请求指纹 + 唯一索引并发抢占 + `expected_version`/`FOR UPDATE`（`OperationRuntime.cs:255-362, 2006-2133`、`PostgresOperationTransactionRunner.cs:113-181, 238-305`、`008_bc_fix_operation_idempotency.sql`）；旧 CRUD 仅 update/delete 的 If-Match 乐观锁（`RuntimeRecordEndpoints.cs:136, 176`、`BusinessDataRuntime.cs:201-204, 267-270`）；Workflow 任务有条件 UPDATE 状态机并发（`PostgresWorkflowStore.cs:345-480`），但 Workflow Start 无幂等、`business_key` 仅普通索引非唯一（`006_operation_workflow_runtime.sql:317-318`）；BEP Start 无幂等，仅节点 Operation 用确定性幂等键 `bep:{instanceId}:{nodeId}`（`BepRuntime.cs:999`）。
10. **Workflow/BEP 的“实例锁事务”不覆盖实际写入**：`PostgresWorkflowStore.ExecuteWithInstanceLockAsync` 在连接 A 上开事务并持有 advisory xact lock（`PostgresWorkflowStore.cs:42-90`），但 `CreateInstanceAsync/UpdateInstanceAsync/CreateHumanTaskAsync/Try*` 等方法各自 `_openConnection` 新开连接自动提交（`PostgresWorkflowStore.cs:169-215, 225-255, 257-...`）；锁提供互斥，但回滚不会撤销这些写入。BEP 存储同样无跨方法事务（`PostgresBepStore.cs:377/417/460`）。

---

## 2. 完整业务写入路径图

### 2.1 Mermaid 总图

```mermaid
flowchart TB
    subgraph HTTP["HTTP 入口 (Platform.Api/Endpoints)"]
        OPX["POST /api/v1/runtime/applications/{app}/operations/{id}/execute<br/>OperationEndpoints.cs:85"]
        BEPX["POST .../beps/{id}/execute, POST /api/v1/runtime/bep-instances/{id}/resume<br/>BepEndpoints.cs:85,98"]
        WFX["POST .../workflows/{id}/start; /workflows/instances/{id}/resume|cancel<br/>POST /api/v1/runtime/workflow-tasks/{id}/claim|complete|reject|transfer<br/>WorkflowEndpoints.cs:109-192"]
        WFI["POST /api/v1/integration/workflows/instances/{id}/events<br/>IntegrationWorkflowEndpoints.cs:25"]
        RR["POST/PATCH/DELETE .../entities/{entity}/records[/{id}]<br/>RuntimeRecordEndpoints.cs:22,42,55"]
        RL["POST/DELETE .../relationships/{rel}/links<br/>RuntimeRelationEndpoints.cs:20,41"]
    end

    subgraph POLICY["入口策略"]
        LWP["LegacyWritePolicy<br/>Runtime:LegacyRecordWrites:Enabled 默认 false<br/>否则 403 LEGACY_WRITE_DISABLED<br/>LegacyWritePolicy.cs:12-29"]
        AUTHN["RequireAuthorization + AdminIdentity.RequireBusinessPrincipalContext<br/>(拒绝 bootstrap Admin 用于 runtime)"]
    end

    subgraph RT["运行时"]
        OPRT["OperationRuntime.ExecuteAsync<br/>PDP 实体级 + 记录级 + 字段写策略<br/>幂等键/指纹 + 单事务<br/>OperationRuntime.cs:81-375"]
        BEPRT["BepRuntime<br/>实例/节点检查点直接写 operation.bep_*<br/>BepRuntime.cs:47-127"]
        WFRT["WorkflowRuntime<br/>实例/任务/等待直接写 workflow.*<br/>WorkflowRuntime.cs:47-807"]
    end

    subgraph TX["数据层与事务"]
        OPTX["PostgresOperationTransactionRunner<br/>单 NpgsqlConnection + 单事务<br/>business.business_record + operation.*<br/>PostgresOperationTransactionRunner.cs:40-70"]
        BDSTORE["PostgresBepStore<br/>每次调用独立连接，无跨方法事务<br/>PostgresBepStore.cs:377,417,460"]
        WFSTORE["PostgresWorkflowStore<br/>advisory lock 事务只锁不包写入<br/>实际写入各自新连接自动提交<br/>PostgresWorkflowStore.cs:42-90,169-255"]
        BDRT["BusinessDataRuntime<br/>Create/Update/Delete/Relation<br/>独立事务，无 PDP/字段策略<br/>BusinessDataRuntime.cs:55-356"]
    end

    subgraph OBS["审计 / Outbox / 事件"]
        OPTAB["operation.execution / idempotency_record<br/>operation.audit_event / outbox_event<br/>同一事务 (OperationRuntime.cs:419-446,819-874,1214-1267,1480-1533)"]
        DISP["PostgresOutboxDispatcher<br/>CompositeOutboxDeliveryHandler 按 event_type 路由<br/>任何未注册 event_type 均 retryable；无消费者不会被静默确认"]
        WFNO["无业务审计 / 无 Outbox"]
        BDNO["无业务审计 / 无 Outbox"]
        HTTPAUD["AuditMiddleware http.request 审计<br/>AuditMiddleware.cs:15-62"]
    end

    OPX --> AUTHN --> OPRT --> OPTX --> OPTAB --> DISP
    OPX -. "OpenAPI/异常" .-> HTTPAUD

    BEPX --> AUTHN --> BEPRT
    BEPRT -- "read 节点: IBusinessDataRuntime.GetAsync (无 PDP)" --> BDRT
    BEPRT -- "operation 节点: IOperationRuntime.ExecuteAsync<br/>幂等键 bep:{instance}:{node}<br/>BepRuntime.cs:999-1030" --> OPRT
    BEPRT --> BDSTORE --> WFNO

    WFX --> AUTHN --> WFRT
    WFI --> AUTHN --> WFRT
    WFRT -- "operation 步骤: IOperationRuntime.ExecuteAsync<br/>幂等键 workflow:{instance}:{step}<br/>WorkflowRuntime.cs:1544-1581" --> OPRT
    WFRT --> WFSTORE --> WFNO

    RR --> LWP
    RR --> AUTHN --> BDRT --> BDNO
    RL --> LWP
    RL --> AUTHN --> BDRT
    RR -. "GET 读接口保持开放" .-> BDRT
```

### 2.2 文本路径清单（入口 → 运行时 → 数据层 → 审计/Outbox）

| # | 写入入口（文件:行） | 是否经 Operation | 运行时/数据层 | 授权 | 幂等/并发 | 审计/Outbox |
|---|---|---|---|---|---|---|
| 1 | `POST .../operations/{operationId}/execute`（`OperationEndpoints.cs:85,159-199`） | **是** | `OperationRuntime` → `PostgresOperationTransactionRunner` → `business.business_record` + `operation.*` | 实体 PDP（`:181-190`）+ 记录级预检/锁内复核（`:232-253,519-527`）+ 字段写策略（`:658-666,1023-1031`）；父子授权（`:1604-1620,1763-1789`） | 幂等键（policy required 时强制）+ 请求指纹 + 唯一索引抢占（`:255-362,421-446`）；update `expected_version` 按 concurrency policy，delete 强制（`:529-547,1313-1319`）；`FOR UPDATE` 锁（`:505-514,1321-1339`） | 同事务 audit（`:856,1249,1515`）+ outbox（domain_events，`:874,1266,1532`）；Rejected 也写 audit（`:1913`）但无 outbox |
| 2 | `POST .../beps/{bepId}/execute`、`POST /api/v1/runtime/bep-instances/{instanceId}/resume`（`BepEndpoints.cs:85,98,219-256`） | **否（实例/节点状态）**；内部 operation 节点**是** | `BepRuntime` → `PostgresBepStore` 写 `operation.bep_instance`/`bep_node_execution`；节点 `operation` 调 `IOperationRuntime`（`BepRuntime.cs:1024-1030`）；`read` 调 `IBusinessDataRuntime.GetAsync`（`:793`） | 仅活跃业务主体 + 实例访问（发起人/部门管理者/`bep_admin`/`platform_admin`，`BepRuntime.cs:1729-1771`）；Start 无 PDP；read 节点无 PDP；operation 节点由 Operation 做 PDP | Start/Resume 无幂等；operation 节点用 `bep:{instanceId}:{nodeId}`（`:999`）；无并发版本保护 | BEP 实例/节点无 audit/outbox；operation 节点有（经 Operation） |
| 3 | `POST .../workflows/{workflowId}/start`（`WorkflowEndpoints.cs:109,289-318`） | **否** | `WorkflowRuntime.StartAsync` → `IWorkflowStore.CreateInstanceAsync` 写 `workflow.instance`，后续步骤（可能含 Operation）在 `ContinueAsync` 内执行（`WorkflowRuntime.cs:47-135,1306`） | 仅活跃业务主体（`WorkflowRuntime.cs:2350-2366`）；Start 无 PDP/无目标记录授权；实例读/恢复/取消按发起人/部门管理者/`workflow_admin`/`platform_admin`（`:2369-2403`） | 无幂等键；`business_key` 仅普通索引（`006_operation_workflow_runtime.sql:317-318`），重复 Start 创建新实例；无 expected_version | Workflow 自身无 audit/outbox；仅内部 operation 步骤产生（`WorkflowRuntime.cs:1544-1581`） |
| 4 | `POST .../workflow-tasks/{taskId}/claim|complete|reject|transfer`（`WorkflowEndpoints.cs:157-192,365-424`） | **否** | `WorkflowRuntime` → `IWorkflowStore.Try*HumanTaskAsync` 条件 UPDATE `workflow.human_task`，并推进 `workflow.instance`/`wait_state`（`WorkflowRuntime.cs:499-807`） | 任务参与者校验：assignee 或 candidate_roles/candidate_departments（`WorkflowRuntime.cs:2433-2499`）；非 PDP，非记录级/字段策略 | Claim/Complete/Reject/Transfer 条件 UPDATE 状态机（`PostgresWorkflowStore.cs:345-480`）；Complete/Reject 对同主体同结果重放返回恢复结果（`WorkflowRuntime.cs:583-588,663-672`）；Transfer 同 assignee 幂等（`:768-772`） | 无 audit/outbox |
| 5 | `POST /api/v1/integration/workflows/instances/{id}/events`（`IntegrationWorkflowEndpoints.cs:25,38-57`） | **否** | `WorkflowRuntime.DeliverEventAsync` → `workflow.event_inbox`/`wait_state`（`WorkflowRuntime.cs:1024`） | 仅 bootstrap Admin key（`IntegrationWorkflowEndpoints.cs:45`） | `(instance_id, step_id, event_id)` 唯一 + inbox 租约/去重（`WorkflowRuntime.cs:1024-1260`、`006_operation_workflow_runtime.sql:369-375`） | 无 audit/outbox |
| 6 | `POST/PATCH/DELETE .../entities/{entity}/records[/{id}]`（`RuntimeRecordEndpoints.cs:22-63`） | **否（默认拒绝）** | 开关开启时直接 `IBusinessDataRuntime.Create/Update/DeleteAsync`（`:91,148,178`）→ `BusinessDataRuntime` 自有事务写 `business.business_record` | 仅认证 + 活跃业务主体（`RuntimeApiSupport.BuildExecutionContext`，`:269-284`）；**无 PDP、无记录级授权、无字段策略** | Update/Delete 要求 `If-Match` 版本（`:136,176`、`BusinessDataRuntime.cs:201-204,267-270`）；Create 无幂等；Update/Delete 无幂等键 | 无业务 audit/outbox（仅 HTTP `AuditMiddleware`） |
| 7 | `POST/DELETE .../relationships/{rel}/links`（`RuntimeRelationEndpoints.cs:20-49`） | **否（默认拒绝；无 Operation 替代）** | 开关开启时直接 `IBusinessDataRuntime.CreateRelation/DeleteRelationAsync`（`:79,126`）写 `business.record_relation` | 仅认证 + 活跃业务主体；无 PDP/记录级授权 | 无幂等/版本 | 无业务 audit/outbox |
| 8 | `GET` 读接口（records/relations/query/workflow/bep 实例等） | 不适用（只读） | 直接读取 | 各异（见 `QueryEndpoints`、`WorkflowRuntime` 读访问等） | 不适用 | 不适用 |

### 2.3 事务边界要点

- **Operation**：`PostgresOperationTransactionRunner.ExecuteAsync` 单连接单事务，成功提交、任何异常回滚并重抛（`PostgresOperationTransactionRunner.cs:40-70`）。事务内顺序：`operation.execution` 插入 → 幂等声明插入（唯一索引冲突抛 `IdempotencyClaimConflictException`）→ 业务记录锁/校验/写入（update/create/delete 分支）→ execution/idempotency 更新 → audit → outbox → commit hook（`OperationRuntime.cs:377-494`、`PostgresOperationTransactionRunner.cs:307-346,423-526,552-659`）。
- **Operation 事务外**：已发布定义解析、输入 Schema 校验、幂等策略校验、实体级 PDP、记录级非锁预检、幂等查重/重放（`OperationRuntime.cs`）。StorageMapping 不再在事务外独立 provision；写端口将 mapping resolve/compile/save 与 record write 放入同一个 Operation transaction scope。
- **主从创建**：主记录先调用 `IBusinessDataWritePort.CreateInTransactionAsync`，随后同事务逐关系 `ProcessChildCollectionAsync` 对子记录调用同一端口；父/子均由 BusinessData 负责值校验、引用规范化与物理写入。任一子记录校验/字段策略/关系失败抛错，整个 Operation transaction 回滚（真实 PostgreSQL 回归进入 R2-5）。
- **父记录绑定**：`ApplyParentBindingAsync` 在同一事务内 `LockRecordAsync` 锁父记录（`FOR UPDATE`，`deleted_at IS NULL`），父不存在/已删分别 404/409，父实体 PDP `update` + 记录级授权通过后才注入外键（`OperationRuntime.cs:1743-1792`、`PostgresOperationTransactionRunner.cs:113-141`）。
- **Workflow**：`ExecuteWithInstanceLockAsync` 开事务并取 `pg_try_advisory_xact_lock`（`PostgresWorkflowStore.cs:42-90`），但 store 写方法用独立连接自动提交（`:169-255,345-480`）；Operation 步骤在 `OperationRuntime` 独立事务中提交，与 Workflow 状态更新**不是同一事务**（`WorkflowRuntime.cs:121-133,1544-1581`），靠确定性幂等键重试恢复。
- **BEP**：实例/节点检查点写各自独立连接（`PostgresBepStore.cs:377/417/460`），operation 节点独立事务提交（`BepRuntime.cs:1024-1030`），靠 `bep:{instanceId}:{nodeId}` 幂等键恢复（测试 `BepAcceptanceTests.cs:882`）。
- **BusinessDataRuntime（旧入口）**：`CreateAsync` 主+子在一个 `IBusinessTransactionManager` 事务（`BusinessDataRuntime.cs:101-123`）；`UpdateAsync`/`DeleteAsync` 各一个事务（`:228-230,273-300`）；关系写入一个事务（`:316-326,341-349`）。

---

## 3. 逐题回答（任务书 1–10）

### Q1. 当前 Operation Definition 支持哪些 `operation_kind`？
仅 `update`（缺省）、`create`、`delete`：
- Schema：`operation_kind` enum 三个值，缺省 `update`；`child_collections`、`parent_binding` 顶层可选属性（`definitions/schemas/operation/operation-definition.schema.json:167-181`）；`allOf` 条件约束（`:283-325`）。
- 常量：`OperationContractConstants.cs:56-64,151-156`；领域模型 `OperationDefinition.cs:27-31,74-76`；Parser 校验 `OperationDefinitionParser.cs:109-119,284-317`。
- `child_collections`/`parent_binding` 仅 `create` 允许；`create` 要求 `concurrency_policy.mode=none` 且 `effects` 非空；`delete` 要求 `effects` 为空且运行期强制 `target_record_id` + `expected_version`（`OperationRuntime.cs:140-146,1305-1319`）。

### Q2. Update/Delete 是否具备完整授权与并发保护？
- **Update**：具备实体 PDP（`OperationRuntime.cs:169-190`）、记录级预检与锁内复核（`:229-253,519-527`）、字段写策略（`:637-666`）、`expected_version` 校验（仅 `concurrency_policy.mode` 为 `version`/`etag` 时强制；`:529-547`）、`LockRecordAsync FOR UPDATE` + 条件 `UPDATE ... WHERE version=@expected AND deleted_at IS NULL`（`PostgresOperationTransactionRunner.cs:113-141,272-305`）。
- **Delete**：具备实体 PDP + 记录级复核 + 强制 `expected_version`（缺失 409）+ 锁内版本比对；随后委托 `IBusinessDataWritePort.DeleteInTransactionAsync`，BusinessData 在同一事务中执行 restrict/cascade/soft_delete/set_null 与 many-to-many 清理，再进行条件软删。重复/并发删除 409；真实 PostgreSQL 删除策略回归进入 R2-5。
- **缺口**：单记录 Delete 策略与 Create/Update Reference 校验已委托 BusinessData 写端口；Operation 不再保留第二套 `IBusinessValueValidator` 调用。剩余问题是字段写策略只按“实际变更字段”评估，未覆盖未声明 effect 但被 input 影响的字段（effects 仅 `set_field`）；子记录尚无独立规则/审计/Outbox。授权拒绝/字段拒绝在事务内抛错回滚，不留 execution/idempotency/audit/outbox（既有测试覆盖，R2-5 统一回归待执行）。

### Q3. 主从创建事务如何实现（同一 `IOperationTransaction`？回滚？）
是同一 `IOperationTransaction`：`ExecuteCreateInTransactionAsync` 先调用 BusinessData write port 写主记录，再对每个 `child_collections` 调用 `ProcessChildCollectionAsync`，子记录逐条调用同一 `IBusinessDataWritePort.CreateInTransactionAsync`；Operation transaction scope 通过 `IOperationTransaction : IBusinessDataTransactionScope` 共享同一 connection/transaction。任一子记录关系非法/校验失败/字段策略拒绝抛 `OperationException`，由 `PostgresOperationTransactionRunner` 捕获回滚整个事务（`:57-69`）；测试 `OperationWriteModelTests.cs:301-371` 断言失败后主/子记录行数均为 0、execution/idempotency/audit/outbox 均为 0。`parent_binding` 也在同一事务内锁父记录并授权（`:1007-1020,1703-1793`）。

### Q4. 子记录更新、删除、替换集合是否有统一执行入口？
**没有**。`operation_kind` 无子记录类型；`OperationRuntime` 只有 update 单目标、delete 单目标、create + `child_collections`；`IOperationTransaction` 只保留业务记录读取/锁定能力，物理 create/update/delete 统一通过 `IBusinessDataWritePort`（`OperationRuntimeAbstractions.cs:149-262`）。无子记录寻址/expected_version/批量替换/父授权组合语义。PCR-002 验收报告明确列为未完成项（`docs/remediation/PCR-002/ACCEPTANCE-REPORT.md:17`）。

### Q5. Business Action 是否已有定义协议与执行入口（BEP？Operation？）？
**没有独立 Business Action 定义协议**。Operation 只有 `update/create/delete` 与 `set_field` effect（`OperationDefinitionParser.cs:495-507`）；BEP 定义是 DAG（`BepDefinitionDocument`，`BepModels.cs:132-160`），执行入口 `BepEndpoints.cs:85`/`IBepRuntime`；BEP 的 operation 节点调用 `IOperationRuntime`（`BepRuntime.cs:1024-1030`）。BEP 可作为“动作编排”的现有载体，但 BEP 实例/节点状态写入不经 Operation，且无 audit/outbox、Start 无幂等。

### Q6. Workflow 启动、认领、完成、拒绝、转交通过什么入口执行，是否经过 Operation？
全部通过 `WorkflowEndpoints`（`WorkflowEndpoints.cs:109-192,289-424`）→ `IWorkflowRuntime`（`WorkflowRuntime.cs:47-807`）→ `IWorkflowStore`（`PostgresWorkflowStore.cs`）；外部事件通过 `IntegrationWorkflowEndpoints.cs:25` → `IWorkflowRuntime.DeliverEventAsync`。**均不经过 Operation**。只有 Workflow 定义中的 `operation` 步骤在 `ExecuteOperationStepAsync` 调用 `IOperationRuntime.ExecuteAsync`（`WorkflowRuntime.cs:1544-1581`），幂等键 `workflow:{instanceId}:{stepId}`（`:1573`），补偿键 `...:compensation`（`:1745`）。

### Q7. 是否存在绕过 Operation 的业务写入？
存在：
- 旧 CRUD：`RuntimeRecordEndpoints` POST/PATCH/DELETE（默认 403，开关可放行，`RuntimeRecordEndpoints.cs:76/131/171`）；`RuntimeRelationEndpoints` POST/DELETE（默认 403，`:62/118`）。**many-to-many link 无 Operation 替代**。
- BEP：`BepEndpoints.ExecuteBepAsync/ResumeBepAsync` → `BepRuntime` 写 `operation.bep_instance`/`bep_node_execution`（`BepEndpoints.cs:85/98,219-256`、`BepRuntime.cs:121`、`PostgresBepStore.cs:377/417/460`）。
- Workflow：Start/Resume/Cancel/Claim/Complete/Reject/Transfer/DeliverEvent 直接写 `workflow.*`（见 Q6）。
- 内部直接调用 `IBusinessDataRuntime` 写方法：仅 `RuntimeRecordEndpoints`、`RuntimeRelationEndpoints`（grep 全仓：`RuntimeRecordEndpoints.cs:91/148/178`、`RuntimeRelationEndpoints.cs:79/126`）；`BepRuntime` 仅调用读方法 `GetAsync`（`BepRuntime.cs:793`）；`OperationRuntime` 不注入 `IBusinessDataRuntime`，而是通过 `IOperationTransaction` 直接写 `business.business_record`（`OperationRuntime.cs:36-74`、`PostgresOperationTransactionRunner.cs:206-305`）。

### Q8. 审计、Outbox、事件是否覆盖所有写入路径？
- Operation：同事务 audit + outbox（成功/Rejected）；outbox 使用 `CompositeOutboxDeliveryHandler`（`OperationApplicationServiceCollectionExtensions.cs`、`OutboxAbstractions.cs`）按 event_type 唯一路由；构造时校验并快照注册集合，任何未注册 event_type 均 retryable；无消费者不会被静默确认；Operation DI 移除其他 `IOutboxDeliveryHandler` 注册，保证该 Router 是唯一投递入口，Workflow/BEP 正式消费者和 operation_execution_id 幂等受理记录仍待实现，后台分发需 `Operation:Outbox:BackgroundEnabled=true`（`Program.cs:55-62`）；`domain_events` 为空时不产生 outbox。；BusinessData 写入/定义解析异常统一经 `BusinessDataOperationExceptionMapper` 映射为稳定 Operation 错误码，消费者意外异常的原始 Message 不写入 outbox.last_error
- BEP：无 audit/outbox（实例/节点表仅运行检查点）；operation 节点由 Operation 产生。
- Workflow：无 audit/outbox；operation 步骤由 Operation 产生；Workflow 上下文记录 `operation_executions`（含 execution/audit/events，`WorkflowContext.cs:119-130`）。
- 旧 CRUD/关系：无业务 audit/outbox；仅 HTTP `AuditMiddleware`（`AuditMiddleware.cs:15-62`，`http.request`，失败仅日志不阻断）。
- 结论：审计/Outbox 不覆盖所有写入路径；业务写入审计仅 Operation 路径完整。

### Q9. 幂等键与版本冲突如何处理（各入口差异）？
- Operation：幂等键 principal 作用域唯一索引 `(application_id, operation_id, operation_version, principal_id, idempotency_key)`（`008_bc_fix_operation_idempotency.sql`），指纹绑定 application/operation/version/principal/active_department/target_record_id/expected_version/input（`OperationInputHasher`，`OperationRuntime.cs:217-227`）；同键同指纹重放、异指纹 409 `OPERATION_IDEMPOTENCY_CONFLICT`、执行中返回 InProgress（`:255-310,2006-2133`）；并发同键唯一索引抢占转冲突解决（`:348-362`）；`expected_version` 不匹配/并发更新 409（`:541-547,759-765,1351-1357,1424-1430`）。
- 旧 CRUD：Update/Delete 必须 `If-Match`，版本不符 409/428；无幂等键（`RuntimeRecordEndpoints.cs:136,176`、`BusinessDataRuntime.cs:201-204,267-270`）。
- BEP：Start/Resume 无幂等；operation 节点确定性键 `bep:{instanceId}:{nodeId}`（`BepRuntime.cs:999`）；无版本冲突参数（除节点输入里可带 expected_version 传给 Operation）。
- Workflow：Start 无幂等（`business_key` 非唯一）；任务 Claim/Complete/Reject/Transfer 条件 UPDATE + 状态机冲突 409；Complete/Reject 同主体同结果重放恢复（`WorkflowRuntime.cs:583-588,663-672`）；Operation 步骤键 `workflow:{instanceId}:{stepId}`；事件 `(instance, step, event_id)` 唯一去重（`WorkflowRuntime.cs:1024-1260`）。

### Q10. 旧写入口是否仍有有效调用者？
是：
- **测试夹具**显式开启 `Runtime:LegacyRecordWrites:Enabled=true`：`OperationApiTestBase.cs:42-58`（默认 `legacyRecordWritesEnabled=true`，并在 `SeedBusinessRecordsAsync` 通过旧 records 端点播种，`:271-291`）；`BusinessData.IntegrationTests/Api/RuntimeApiTestSupport.cs:42`；`Query.IntegrationTests/Api/QueryApiTestSupport.cs:41`；`Workflow.IntegrationTests/Support/WorkflowApiFactory.cs:43`。
- **e2e**：`e2e/scripts/seed.mjs:386` 创建 customer、`:408` 创建 sales_order（旧 POST records）；`e2e/tests/e2e.spec.ts:115` 旧 POST records；`e2e/scripts/run-e2e.mjs:203-211` 启动环境**未设置** `Runtime:LegacyRecordWrites:Enabled=true`，而 `appsettings.json:13-15` 为 false → 按当前代码 e2e 播种/用例会收到 403 `LEGACY_WRITE_DISABLED`（未运行验证，静态证据）。
- **前端**：`src/frontend/src/ui-runtime/data-adapters/record-api-adapter.ts:191/236/263` 的 create/update/delete 指向旧 records 端点；`data-sources.ts:86-111` 的 `RecordFormDataSource` 暴露 create/update；交互运行时的 Operation 调用已走 `operation-adapter.ts:323`。
- **脚本**：`scripts/init-dev-db.ps1` 仅初始化数据库，无业务写入调用。

---

## 4. 授权/幂等/审计矩阵（按入口）

| 入口 | 实体 PDP | 记录级授权 | 字段写策略 | 幂等 | 并发/版本 | 业务审计 | Outbox |
|---|---|---|---|---|---|---|---|
| Operation execute | 有（`OperationRuntime.cs:181`） | 有（预检+锁内，`:232,519,1341`） | 有（`:658,1023`；子记录 `:1666`） | 有（按 policy；键+指纹+唯一索引） | update 按 policy；delete 强制；create 无 | 有（成功/Rejected 同事务） | 有（domain_events 同事务） |
| Operation create child | 子实体 PDP `create`（`:1604-1620`） | 有（子 synthetic snapshot，`:1666`） | 有（子决策 FieldPolicies，`:1666-1674`） | 随父 Operation | 随父 Operation | 仅父记录一条 audit，子无独立 audit | 仅父记录 domain_events，子无独立事件 |
| Operation parent binding | 父实体 PDP `update`（`:1763-1779`） | 父记录行范围（`:1781-1789`） | 注入外键纳入字段策略（`:1791-1792,1023`） | 随父 Operation | 父记录 `FOR UPDATE` 锁 | 随父 Operation | 随父 Operation |
| BEP execute/resume | 无（仅主体/实例访问） | 无 | 无（operation 节点除外） | 无（节点键由 Operation 保证） | 无 | 无 | 无（节点经 Operation 时有） |
| Workflow start/resume/cancel | 无（仅主体/实例访问） | 无 | 无 | 无 | 无 | 无 | 无 |
| Workflow task claim/complete/reject/transfer | 无（仅候选角色/部门） | 无 | 无 | 部分（条件 UPDATE/终态重放） | 条件 UPDATE 状态机 | 无 | 无 |
| Workflow event deliver | 无（仅 bootstrap Admin） | 不适用 | 无 | inbox 唯一/租约去重 | 状态机/租约 | 无 | 无 |
| Legacy records POST/PATCH/DELETE | 无 | 无 | 无 | 无 | update/delete If-Match；create 无 | 无 | 无 |
| Legacy relations POST/DELETE | 无 | 无 | 无 | 无 | 无 | 无 | 无 |

---

## 5. 关键证据索引

- Operation 契约/解析：`src/backend/Modules/Operation/Operation.Contracts/OperationModels.cs:197-267`、`OperationContractConstants.cs:56-64,151-156`、`Operation.Domain/Operations/OperationDefinition.cs:15-31,74-76`、`OperationDefinitionParser.cs:109-119,284-317,495-507,513-564`、`definitions/schemas/operation/operation-definition.schema.json:167-181,283-325`。
- Operation 运行时：`src/backend/Modules/Operation/Operation.Application/Services/OperationRuntime.cs:81-375,377-494,895-1283,1285-1549,1551-1701,1703-1793,1859-1950,2006-2133,2164-2324,2356-2483,2671-2704`。
- Operation 事务/表：`src/backend/Modules/Operation/Operation.Application/Abstractions/OperationRuntimeAbstractions.cs:149-269`、`Operation.Infrastructure/Persistence/PostgresOperationTransactionRunner.cs:40-70,113-181,206-305,307-346,423-526,552-659`、`database/migrations/006_operation_workflow_runtime.sql`、`008_bc_fix_operation_idempotency.sql`。
- BEP：`Operation.Application/Bep/BepRuntime.cs:29-127,739-800,949-1089,1729-1771`、`Operation.Infrastructure/Bep/PostgresBepStore.cs:377,417,460`、`Platform.Api/Endpoints/BepEndpoints.cs:85,98,219-256`。
- Workflow：`Workflow.Application/Services/WorkflowRuntime.cs:47-135,499-807,1544-1581,2350-2499`、`Workflow.Infrastructure/Persistence/PostgresWorkflowStore.cs:42-90,169-255,345-480`、`Platform.Api/Endpoints/WorkflowEndpoints.cs:109-192,289-424`、`IntegrationWorkflowEndpoints.cs:25,38-57`。
- BusinessData：`BusinessData.Application/Services/BusinessDataRuntime.cs:55-356,506-679,786-987`；`BusinessData.Application/Abstractions/BusinessDataAbstractions.cs:273-350`。
- 旧入口：`Platform.Api/Endpoints/LegacyWritePolicy.cs:12-29`、`RuntimeRecordEndpoints.cs:68-188,269-284`、`RuntimeRelationEndpoints.cs:54-136`、`Platform.Api/appsettings.json:13-15`。
- 审计/Outbox：`Platform.Api/Middleware/AuditMiddleware.cs:15-62`、`Operation.Application/Abstractions/OutboxAbstractions.cs`（Composite Router）、`Operation.Application/DependencyInjection/OperationApplicationServiceCollectionExtensions.cs:26`、`Operation.Infrastructure/Persistence/PostgresOutboxDispatcher.cs:19-80,160-340`、`Platform.Api/Program.cs:55-62`。
- 测试：`tests/Operation.IntegrationTests/WriteModel/OperationWriteModelTests.cs`（10 项）、`Operation.UnitTests/Domain/OperationWriteModelParserTests.cs`（10 项）、`tests/Workflow.IntegrationTests/Acceptance/*`、`tests/BusinessData.IntegrationTests/Api/*`。
- 前端/e2e：`src/frontend/src/ui-runtime/data-adapters/record-api-adapter.ts:165-290`、`data-sources.ts:86-111`、`interaction-runtime/operation-adapter.ts:323`、`src/frontend/src/shared/api-client/workflow-task-api.ts:76`、`e2e/scripts/seed.mjs:386,408,429,448`、`e2e/tests/e2e.spec.ts:115,146,243`、`e2e/scripts/run-e2e.mjs:203-211`。
