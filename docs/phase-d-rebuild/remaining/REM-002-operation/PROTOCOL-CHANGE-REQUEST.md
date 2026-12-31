# REM-002 协议变更请求（PROTOCOL-CHANGE-REQUEST）

- 提案编号：PCR-REM002-001（Operation 完整业务写入体系；扩展现有未批准提案 `PCR-003-operation-aggregate-write.md`）
- 状态：**提案，未批准**（`BLOCKED: PROTOCOL_CHANGE_REQUIRED` / `BLOCKED: CONTRACT_UNDEFINED`）
- 所有者（建议）：Operation、BusinessData、A3、Workflow、BEP、Definition
- 影响工程：Operation、BusinessData、Authorization(A3)、Workflow、BEP、Definition、Platform.Api、D1/D3/D6
- 依据：`CURRENT-STATE.md`、`GAP-ANALYSIS.md`、`IMPLEMENTATION-PLAN.md`、`docs/phase-d-rebuild/adr/D-ADR-004-operation-write-model.md`、`docs/phase-d-rebuild/protocol-changes/PCR-003-operation-aggregate-write.md`、`docs/phase-d-rebuild/risks/D0-OPEN-ISSUES.md:9`。
- 约束：不复制 Workflow 引擎；不新增平行 CRUD；不让 D 直接调用写层或私有 SQL；不恢复旧写入口直接写入；父/子授权必须经 A3 正式能力；保持既有单记录 Operation 兼容。

---

## 1. 变更点总览

| 编号 | 变更点 | 原因（现状证据） | 影响工程 | 优先级 |
|---|---|---|---|---|
| PC-1 | `operation_kind` 扩展：子记录更新/删除/替换集合、关系 link/unlink、Business Action、Workflow 启动/任务动作 | 现仅 `update/create/delete`（`OperationDefinitionParser.cs:109-119`、Schema `:167-181`）；无子变更/关系/动作/流程类型 | Operation、Definition、Platform.Api | P0（阻塞 Phase D 写能力） |
| PC-2 | 聚合/子记录命令契约：`aggregate_mutations`（或等价字段）、子记录寻址/版本/集合替换语义、父子授权动作配置 | `child_collections`/`parent_binding` 仅 create（`OperationDefinitionParser.cs:287-317`）；父/子动作硬编码（`OperationContractConstants.cs:62-64`）；无子记录版本/寻址 | Operation、A3、Definition | P0 |
| PC-3 | BDM 事务协作端口契约：引用校验、规范化、删除策略、关系写入、storage mapping 在 Operation 事务内 | Operation 直接 SQL 写 `business.business_record`，缺 `ValidateReferencesAsync`/`ApplyDeletePoliciesAsync`（`PostgresOperationTransactionRunner.cs:206-305` vs `BusinessDataRuntime.cs:506-679,786`） | Operation、BusinessData | P0 |
| PC-4 | Workflow 动作 Operation 化与异步受理契约：`workflow_start`/`workflow_task_action`、标准 Outbox 事件、幂等消费、启动失败恢复、唯一约束 | Workflow 启动/任务直接写 `workflow.*`，无 Operation/幂等/审计/Outbox/PDP（`WorkflowRuntime.cs:47-807`、`WorkflowEndpoints.cs:109-192`） | Operation、Workflow、A3、Definition | P0 |
| PC-5 | Business Action 定义与执行契约（`business_action` 或 `action` + `action_binding`） | 无 Business Action 协议；`effect` 仅 `set_field`（`OperationDefinitionParser.cs:495-507`）；BEP 为 DAG（`BepModels.cs:132-160`） | Operation、BEP、Definition、D1/D3 | P0 |
| PC-6 | 关系写入 Operation 契约（many-to-many link/unlink） | 旧关系端点禁用后无 Operation 替代（`RuntimeRelationEndpoints.cs:62/118`；`OperationRuntime.cs` 无 relation） | Operation、BusinessData、A3 | P1（旧端点移除前置） |
| PC-7 | 幂等/并发/错误码/审计/Outbox 契约统一 | 高风险动作幂等策略不强制（`OperationRuntime.cs:161-167`）；各入口不一致（GAP-14）；错误码无聚合/动作/流程动作 | Operation、Platform.Api、Workflow、BEP | P0 |
| PC-8 | 定义版本与能力协商：`schema_version`/能力声明/向后兼容读取 | 现有 `operation-contract/1.0.0` + amendment；大扩展需版本化能力声明 | Operation、Definition、D1 | P1 |
| PC-9 | A3 授权模型扩展：关系级授权、可配置父/子动作、任务/动作目标授权、BEP read 授权 | 父/子动作硬编码；无关系级授权；BEP read 无 PDP（`BepRuntime.cs:793`、`BusinessDataRuntime.cs:128-177`） | A3、Operation、BEP、Workflow | P0 |

---

## 2. 逐项变更说明

### PC-1 / PC-2 `operation_kind` 与聚合子记录命令

**现状**：`operation_kind ∈ {update, create, delete}`；`child_collections`/`parent_binding` 仅 create；`update`/`delete` 禁止（`OperationDefinitionParser.cs:109-119,287-317`；`operation-definition.schema.json:283-325`）；`IOperationTransaction` 只有单记录读写（`OperationRuntimeAbstractions.cs:149-262`）。

**建议变更（向后兼容增量）**：

1. `operation_kind` 增加：
   - `child_update`：更新一个或多个子记录；
   - `child_delete`：删除一个或多个子记录；
   - `replace_child_collection`：原子替换某关系下子记录集合；
   - `relation_link` / `relation_unlink`：many-to-many 关系链接创建/删除（见 PC-6）；
   - `business_action`：业务动作（见 PC-5）；
   - `workflow_start` / `workflow_task_action`：Workflow 动作（见 PC-4）。
2. 聚合子记录命令字段（建议 `aggregate_mutations`，或按 kind 的专用字段）：
   - 每项：`relationship_id`（已发布关系，方向/类型校验）、`input_field`（输入中承载子项/ID/版本的字段）、`operation`（`create|update|delete`）、可选 `id_field`、`expected_version_field`、`parent_binding`（父记录输入字段）。
   - `replace_child_collection`：声明 `relationship_id`、`input_field`、`collection_version_field?`；语义 = 在父记录锁内读取现有子记录集合，按输入做“保留/更新/新增/删除”差异计算，所有被删子记录逐条做 delete 授权与版本校验，所有新增/更新逐条做 create/update 授权与校验；任一失败整批回滚。可选 `delete_mode`（`soft_delete` 默认；`restrict`/`cascade` 由 BDM 端口按关系删除策略执行，禁止 Operation 自实现）。
   - 聚合请求可选 `expected_version` 语义：父记录版本 + 每个被改/删子记录版本（或集合 revision）。建议请求体支持 `child_versions: { <record_id>: <version> }` 或输入字段内携带；缺失按契约 409/400（由定义声明是否强制）。
3. 授权配置（避免硬编码）：
   - `authorization` 保留目标实体动作；新增可选 `parent_authorization: { action: "..." }`、`child_authorization: { create_action, update_action, delete_action }`、`relationship_authorization: { action: "..." }`。
   - 默认值保持现有兼容：`create` 子记录默认 `create`，`parent_binding` 默认 `update`（`OperationContractConstants.cs:62-64`）；但新 kind 必须显式声明，禁止隐式过宽动作。
4. Schema/Parser 双重校验：条件约束（如 `child_update/delete/replace` 仅允许对应 kind、必须声明关系/输入字段/版本策略；`create` 仍要求 `concurrency_policy.mode=none` 与 effects 非空；`delete` effects 为空等）参照 `OperationDefinitionParser.cs:287-317` 与 `operation-definition.schema.json:283-325`。
5. 子记录业务规则：明确子记录是否执行定义级 preconditions/rules/invariants（建议支持子级 `child_rules` 或对每个子项执行与目标实体相同的规则集；至少执行 A-2 Create/Update 值校验 + 字段策略 + 引用校验）；子记录审计/事件契约见 PC-7。

**兼容性**：既有定义缺省 `operation_kind=update`，行为不变；新 kind 为显式选择；不修改既有必需字段语义。

**安全**：父/子/关系授权全部经 A3；禁止仅检查父存在；禁止信任客户端父/子 UUID 与归属；事务内锁内复核。

**测试要求**：见第 4 节向量 V-01～V-12。

---

### PC-3 BDM 事务协作端口

**现状**：Operation 通过 `PostgresOperationTransactionRunner` 直接 SQL 写 `business.business_record`（`PostgresOperationTransactionRunner.cs:206-305`），未执行 `BusinessDataRuntime` 的引用校验（`:786`）、`NormalizeReferenceValues`（`:989`）、删除策略（`:506-679`）；`IStorageMappingResolver.ResolveOrCompileAsync` 使用独立连接（`OperationRuntime.cs:1111-1113,1601-1603`）。

**建议变更**：

1. BusinessData 定义正式端口（建议置于 `BusinessData.Contracts/Application`，保持依赖方向 Operation → BusinessData）：
   - `IBusinessDataWritePort`：
     - `ValidateAndNormalizeAsync(entity, data, mode, transactionScope)`：引用规范化 + 引用完整性校验 + 值校验；
     - `ApplyDeletePoliciesAsync(entity, recordId, context, transactionScope)`：restrict/cascade/soft_delete/set_null + many-to-many 清理；
     - `InsertRecordAsync/UpdateRecordAsync/SoftDeleteRecordAsync`（或聚合命令端口）：在调用方事务作用域内执行；
     - `LinkRelationAsync/UnlinkRelationAsync`：many-to-many 关系写入（含源/目标存在与归属校验）；
     - `ResolveOrCompileMappingAsync(entity, context, transactionScope)`：mapping 元数据写入与业务事务边界对齐（或明确预解析缓存策略）。
   - 事务作用域抽象：由 Operation.Infrastructure 将 `IOperationTransaction` 适配为 BDM 的事务作用域接口（`IBusinessDataTransactionScope`），BusinessData.Infrastructure 实现端口；Platform.Api 组合根接线。Operation.Application 不接触 Npgsql。
2. 移除/收敛 D 私有 SQL：`PostgresOperationTransactionRunner` 对 `business.business_record` 的直接写入改为经端口（过渡期可保留，但新能力不得扩大直接 SQL 面）。
3. 关系删除策略与引用校验结果映射为 Operation 错误码（见 PC-7）。

**兼容性**：现有 Operation create/update/delete 行为保持；删除策略/引用校验补齐后，原先可绕过的请求将按 BusinessData 契约拒绝（需在版本说明中列为行为收紧，提供迁移/测试向量）。

**安全**：引用校验与删除策略在事务内由 BDM 权威实现，禁止 Operation 复制语义；跨应用/跨实体/已删引用拒绝。

**测试要求**：V-13～V-17（与 `BusinessDataRuntime` 行为一致性、删除策略、引用拒绝、回滚）。

---

### PC-4 Workflow 动作 Operation 化与异步受理

**现状**：`WorkflowEndpoints` 直接调 `IWorkflowRuntime`（`WorkflowEndpoints.cs:109-192,289-424`）；`WorkflowRuntime` 直接写 `workflow.*`（`PostgresWorkflowStore.cs`）；无 Operation 执行/幂等/审计/Outbox/PDP；`business_key` 非唯一（`006_operation_workflow_runtime.sql:317-318`）；Workflow store 锁事务不覆盖写入（`PostgresWorkflowStore.cs:42-90` vs `169-255`）。仅内部 `operation` 步骤调用 `IOperationRuntime`（`WorkflowRuntime.cs:1544-1581`），幂等键 `workflow:{instanceId}:{stepId}`（`:1573`）。

**建议变更**：

1. **定义**：
   - `operation_kind = "workflow_start"`，`workflow_binding: { workflow_id, workflow_version? }`；`idempotency_policy.required = true`；`authorization.action` 绑定目标实体/记录（或工作流目标资源）PDP；支持 preconditions/rules。
   - `operation_kind = "workflow_task_action"`，`workflow_binding: { workflow_id?, action: "claim|complete|reject|transfer" }`；输入含 `task_id`、`expected_version`（任务版本/状态令牌）、`input`/`reason`/`to_principal_id`；`idempotency_policy.required = true`；`authorization.action` 映射任务关联业务实体/记录 PDP，并保留 Workflow 候选角色/部门策略作为附加约束。
2. **端口**：Operation 定义 `IWorkflowActionPort`（Operation.Application.Abstractions）；Workflow 模块实现适配器（依赖方向 Workflow → Operation，符合 `D0-DEPENDENCY-MATRIX.md:14-15,41`），内部调用既有 `IWorkflowRuntime.StartAsync/ClaimTaskAsync/CompleteTaskAsync/RejectTaskAsync/TransferTaskAsync`，**不复制**状态机/计时器/等待/事件 inbox。
3. **事务边界（按 D-ADR-004）**：
   - Start：Operation 事务内只写 execution（建议状态 `Accepted` 或 `InProgress` + `result_code=Accepted`）、idempotency、audit、outbox（标准事件 `workflow.start.requested`），**不**写 Workflow 实例；提交后由 Outbox 消费者幂等调用 `IWorkflowActionPort` 启动。不声称与业务写同事务。
   - Task 动作：Operation 事务内写受理 execution/idempotency/audit/outbox（`workflow.task.action.requested` 或直接结果）；由消费者幂等调用 Workflow 动作。可选经 PCR 批准的事务协作端口将任务状态写入纳入同一事务，但下游 operation 步骤仍在独立事务（保持 `workflow:{instance}:{step}` 幂等键）。
4. **Outbox 事件契约**：
   - `workflow.start.requested`：payload `{ application_code, workflow_id, workflow_version?, target_entity_id?, target_record_id?, input, context?, operation_execution_id, idempotency_key, correlation_id }`；`aggregate_type="workflow"`，`aggregate_id` 可用 operation execution id 或目标记录 id（需契约明确）。
   - `workflow.task.action.requested`：payload `{ task_id, action, input?, reason?, to_principal_id?, expected_version, operation_execution_id, correlation_id }`。
   - 事件类型/版本进入 Operation 契约常量与 Outbox Schema。
5. **幂等消费与恢复**：
   - 消费者以 `operation_execution_id`（或 `operation_idempotency_key`）为幂等键；Workflow 侧增加唯一约束/受理记录（如 `workflow.instance.source_operation_execution_id` 唯一，或 `workflow.command_acceptance` 表），保证重复投递/崩溃重试不产生第二个实例/不重复推进。
   - Outbox 重试/退避/死信沿用 `PostgresOutboxDispatcher`（`PostgresOutboxDispatcher.cs:19-340`）；`OutcomeUnknown` 不自动重试；死信提供受控重放/人工恢复入口（需管理授权与审计）。
   - 启动失败恢复：消费者先查已存在实例/受理状态；失败记录错误并重试；达到上限进入死信；Operation 侧可通过 execution 查询受理状态，不伪称已启动成功。
6. **Workflow store 事务**：要求 Workflow 修复 `ExecuteWithInstanceLockAsync` 与实际写入连接不一致（`PostgresWorkflowStore.cs:42-90,169-255`），或明确以幂等恢复兜底并在契约中声明边界；不复制引擎。
7. **旧入口**：`WorkflowEndpoints` 的 start/claim/complete/reject/transfer 在 D3 切换后收口到 Operation 执行端点（或保留薄包装但内部必须进入 Operation 管线，禁止直接调用 `IWorkflowRuntime` 绕过）；`IntegrationWorkflowEndpoints` 事件投递作为受信集成入口需纳入审计/授权契约（bootstrap 认证 + inbox 去重保留）。

**兼容性**：既有 Workflow 定义/实例/任务数据保持；现有 `/workflows/.../start` 等端点在迁移期保留但需改为经 Operation 或明确标记废弃；Operation 定义按版本发布；`operation` 步骤既有幂等键不变。

**安全**：Start/Task 动作必须做目标记录/任务关联记录 PDP + 记录级授权 + 字段策略（审批意见等）；候选角色/部门仅作附加约束，不能替代 A3；bootstrap Admin 不得作为业务主体执行 runtime Operation。

**测试要求**：V-18～V-27（见第 4 节）。

---

### PC-5 Business Action 定义与执行契约

**现状**：无 Business Action 协议；Operation `effect` 仅 `set_field`（`OperationDefinitionParser.cs:495-507`）；BEP 为受控 DAG（`BepModels.cs:132-160`），其 Start/Resume 绕过 Operation 且无审计/Outbox/幂等（GAP-10）。

**建议变更**：

1. `operation_kind = "business_action"`（或 `action`）：
   - `action_binding`：至少支持 `{ type: "bep", bep_id, bep_version? }` 与 `{ type: "operation_sequence", steps: [...] }`（引用已发布 Operation/BEP 定义）；可选 `{ type: "workflow_start" | "workflow_task_action" }` 与 PC-4 统一。
   - 定义固定版本、输入/输出 Schema、`authorization.action`（目标实体/记录 PDP）、`idempotency_policy.required=true`、`audit_policy`、`domain_events`、失败/补偿策略（复用既有 `failure_policy`/`compensation_policy`，`OperationDefinitionParser.cs:221-276`）。
2. 执行：`OperationRuntime` 统一走 13 步管线；动作步骤通过端口调用既有 BEP/Operation/Workflow 引擎（不复制引擎）；BEP 实例/节点状态写入纳入 Operation 受理/审计/Outbox 或由 BEP 工程补齐同事务/审计（GAP-10/13）。
3. BEP `read` 节点必须经 A3 记录级授权（当前 `BusinessDataRuntime.GetAsync` 无 PDP，`BepRuntime.cs:793`）；BEP Start/Resume 纳入 Operation 受理（幂等/审计/Outbox/PDP）。
4. 错误码与结果：动作成功/拒绝/失败/OutcomeUnknown 沿用 Operation 状态；动作内部步骤执行记录关联 `operation.execution`（如 BEP 实例引用 execution id）。

**兼容性**：既有 BEP 定义/执行端点保留但标记为内部/迁移期；新动作以 Operation 定义发布；旧 BEP 数据兼容。

**安全**：动作授权/记录级/字段策略统一；BEP read 授权；禁止通过动作定义绕过 Operation 直接写业务记录（动作步骤仍走 Operation/BEP 受控节点）。

**测试要求**：V-28～V-32。

---

### PC-6 关系写入 Operation 契约

**现状**：`RuntimeRelationEndpoints` 的 POST/DELETE 默认 403（`RuntimeRelationEndpoints.cs:62/118`）；Operation 无关系写入；旧端点关闭后无替代路径。

**建议变更**：

1. `operation_kind = "relation_link" | "relation_unlink"`：
   - `relation_binding: { relationship_id, source_input_field, target_input_field }`；
   - 仅支持 `many_to_many`（与 `BusinessDataRuntime.ResolveManyToManyRelationshipAsync` 一致，`BusinessDataRuntime.cs:303-356,752-771`）；
   - 授权：源/目标实体 PDP + 源/目标记录级授权 + 关系级授权（PC-9）；禁止仅检查记录存在；
   - 幂等：自然键（relationship_id, source_record_id, target_record_id）或幂等键；link 重复按契约幂等/409；unlink 不存在按 404；
   - 写入经 BDM 端口（PC-3）；审计/Outbox 同事务；
   - 可选 `expected_version` 针对源/目标记录版本（若契约要求）。
2. 旧关系端点移除前置：先有 Operation 关系写模型与测试，再删除开关/端点（见 `IMPLEMENTATION-PLAN.md` 5.3）。

**兼容性**：新增 kind；既有 many-to-many 数据与关系定义不变。

**测试要求**：V-33～V-36。

---

### PC-7 幂等/并发/错误码/审计/Outbox 契约统一

**建议变更**：

1. **幂等策略强制**：定义校验要求 `create`、`delete`、`business_action`、`workflow_start`、`workflow_task_action`、`relation_link/unlink` 的 `idempotency_policy.required=true`（或由 Operation 运行时对高风险 kind 强制要求请求携带 `idempotency_key`，缺失 400）。保留 `update` 按定义配置。
2. **并发**：聚合命令要求父记录版本 + 每个被改/删子记录版本（或集合 revision）；任务动作要求 `expected_version`（任务版本/状态令牌）；关系写入按契约可选版本。
3. **审计**：
   - 聚合写入审计 payload 增加 `children` 明细（每个子记录 `relationship_id/record_id/action/before/after/version`），敏感字段递归脱敏（沿用 `MaskSensitiveFields`，`OperationRuntime.cs:2592-2669`）；或为每个子记录写独立 `operation.audit_event`（需契约明确二选一，推荐独立条目 + 聚合关联 `execution_id`，便于按记录追溯）。
   - Workflow/BEP 动作受理审计必须同事务；执行结果可追加关联审计（execution_id 关联）。
4. **Outbox**：
   - 标准事件类型与 payload Schema（PC-4/PC-5/PC-6）；
   - 子记录事件契约（是否每个子记录发事件或聚合事件含 children 明细；推荐聚合事件 + `children` 数组，避免事件风暴；若需子级订阅则另定义）；
   - 默认投递器 `NoOpOutboxDeliveryHandler`（`OutboxAbstractions.cs:98`）在生产启用消费者前不得宣称事件已处理；后台开关 `Operation:Outbox:BackgroundEnabled` 与消费者注册需在组合根明确。
5. **错误码（新增/统一）**：
   - `OPERATION_CHILD_FORBIDDEN`（403）、`OPERATION_CHILD_FIELD_FORBIDDEN`（403）、`OPERATION_CHILD_NOT_FOUND`（404）、`OPERATION_CHILD_VERSION_CONFLICT`（409）、`OPERATION_CHILD_COLLECTION_INVALID`（422）；
   - `OPERATION_DELETE_RESTRICTED`（409）、`OPERATION_REFERENCE_INVALID`（422）；
   - `OPERATION_RELATION_FORBIDDEN`（403）、`OPERATION_RELATION_INVALID`（422）；
   - `OPERATION_ACTION_FAILED`（500/422 视契约）、`OPERATION_WORKFLOW_ACCEPTED`（200 受理语义）、`OPERATION_WORKFLOW_TASK_CONFLICT`（409）；
   - 复用既有 `OPERATION_FORBIDDEN/FIELD_FORBIDDEN/CONCURRENCY_CONFLICT/IDEMPOTENCY_CONFLICT/IDEMPOTENCY_IN_PROGRESS`（`OperationErrorCodes.cs`）。
6. **执行状态**：异步受理建议新增 `Accepted`（或明确 `InProgress` + `result_code=Accepted`）；若新增需迁移 `operation.execution` 状态约束并更新 `OperationContractConstants.cs:19-23`；兼容旧客户端读取 `status`。

**测试要求**：V-37～V-42。

---

### PC-8 定义版本与能力协商

**建议变更**：

1. 新增能力声明（如 `capabilities: ["aggregate_mutations","business_action","workflow_actions","relation_write"]`）或提升 `schema_version` 至 `1.1.0`；读取端兼容 `1.0.0` 文档（缺省 update；拒绝未声明能力的新 kind）。
2. `operation-contract/1.0.0` 兼容读取：既有定义无需修改；新 kind 仅在声明/版本匹配时允许；管理端注册时按版本校验。
3. 发布不可变性沿用 `operation.definition_version` 触发器（`006_operation_workflow_runtime.sql:43-98`）。

**兼容性**：旧客户端/旧定义不受影响；新能力显式协商；回滚可保留已发布定义数据。

**测试要求**：V-43～V-45（Schema 正反例、兼容读取、未声明能力拒绝）。

---

### PC-9 A3 授权模型扩展

**建议变更**：

1. 关系级授权：A3 提供关系操作权限判定（主体是否可在 relationship 上 link/unlink/绑定子记录），供 Operation 调用；不能由 Operation 自建判断。
2. 可配置授权动作：`parent_authorization.action`、`child_authorization.create/update/delete`、`relationship_authorization.action`；A3 按动作返回决策与 FieldPolicies。
3. 任务/动作授权：`workflow_task_action`/`business_action` 的目标记录 PDP + 记录级授权映射（任务关联 `target_record_id`/`target_entity_id` 或业务动作目标）；Workflow 候选角色/部门作为附加约束而非替代。
4. BEP read 节点授权：A3 提供记录读取授权（字段/行范围），BEP read 节点调用，不能直接 `GetAsync` 绕过（`BepRuntime.cs:793`、`BusinessDataRuntime.cs:128-177`）。
5. 字段用途（`usages`）覆盖子记录字段、审批结果字段、动作输出字段；沿用 `AuthorizationDecision.FieldPolicies` 与 `IRecordAuthorizationEvaluator`（`OperationRuntime.cs:2671-2684`）。

**兼容性**：默认动作值保持现有行为（子 `create`、父 `update`）；新定义显式配置；A3 策略存储需支持新动作/关系策略（迁移与测试）。

**测试要求**：V-46～V-52（跨部门/跨用户/关系拒绝/动作权限/字段用途/BEP read）。

---

## 3. 兼容性与迁移

1. **向后兼容**：`operation_kind` 缺省 `update` 不变；既有 `update/create/delete` 定义与单记录行为不变；既有 Operation/BEP/Workflow 数据表兼容；Schema 增量扩展，不删除既有字段。
2. **行为收紧**：Operation create/update/delete 接入 BDM 引用校验/删除策略后，原先可绕过的请求将按 BDM 契约拒绝；需在版本说明中声明并在真实 PG 测试中验证与 `BusinessDataRuntime` 一致性。
3. **旧入口**：`Runtime:LegacyRecordWrites:Enabled` 保持默认 false；新能力上线后按 `IMPLEMENTATION-PLAN.md` 5.2/5.3 迁移调用者并移除开关；移除前旧端点不得恢复直接写入能力。
4. **Workflow/BEP 入口**：迁移期保留现有端点但改为内部进入 Operation 管线或标记废弃；禁止长期双轨直接写 `workflow.*`/`operation.bep_*`。
5. **定义版本**：新 kind/能力需固定版本发布；旧定义不强制迁移；未声明能力的新 kind 在旧读取端拒绝（fail closed）。

---

## 4. 安全要求（必须满足）

- 所有业务写入经 Operation；授权拒绝在幂等读取前返回，重放按当前权限重新校验记录范围（沿用 `OperationRuntime.cs:229-310,2078-2086`）。
- 父/子/关系授权必须在事务内锁内复核；不得只检查父记录存在；不得信任客户端父/子 UUID/归属/版本。
- 字段写策略覆盖所有实际写入字段（含子记录、注入外键、审批字段），并校验 `usages=write`。
- 禁止 D 直接调用数据库/BusinessDataRuntime 写方法/BEP store/Workflow store 绕过 Operation；禁止恢复旧 CRUD 直接写入。
- Workflow 启动/任务动作/关系写入的异步受理必须 fail closed、幂等消费、可恢复；`OutcomeUnknown` 不自动重试。
- 审计/Outbox 与业务变更同事务（受理事务）；敏感字段脱敏；禁止把 bootstrap Admin 当业务主体。

---

## 5. 测试要求（协议向量）

> 所有集成测试使用真实 PostgreSQL 临时库 + 迁移 001–010（及新增迁移若批准），禁止 Mock 冒充；故障注入需证明业务记录、业务事件、审计、幂等结果遵守契约。

| 向量 | 场景 |
|---|---|
| V-01 | 子记录更新成功/字段策略拒绝/版本冲突/跨部门父或子授权拒绝/整批回滚 |
| V-02 | 子记录删除成功/restrict 拒绝/cascade 或 soft_delete 级联/set_null/重复删除 409/父授权拒绝 |
| V-03 | 替换子集合：保留+更新+新增+删除混合成功；任一失败整批回滚；并发替换冲突；旧集合保留 |
| V-04 | 子记录独立审计/聚合审计明细与 Outbox 事件契约 |
| V-05 | 父记录授权：不可见父、跨部门父、伪造 UUID、无 PDP 动作、关系方向/类型非法均拒绝且无写入 |
| V-06 | 关系级授权：无关系权限的主体绑定/解绑被拒绝；有权限成功 |
| V-07 | 主从创建：主+多子成功；子校验/字段策略/关系/引用/删除策略失败整批回滚 |
| V-08 | Operation 删除策略：restrict/cascade/soft_delete/set_null、many-to-many 清理与 BDM 行为一致 |
| V-09 | Operation 引用校验：不存在/跨应用/跨实体/已删引用拒绝；reference 规范化一致 |
| V-10 | 幂等键必填策略：create/delete/action/start/task 缺键 400；重复同键重放；异指纹 409；并发同键仅一成功 |
| V-11 | 并发：同 expected_version 更新/删除仅一成功；聚合父子并发；任务并发 |
| V-12 | 故障注入：audit/outbox/commit 失败整批回滚；OutcomeUnknown 不自动重试 |
| V-13 | Business Action：定义注册/发布/执行成功/拒绝/失败/补偿；固定版本；审计/Outbox |
| V-14 | BEP 动作：read 节点授权拒绝；operation 节点经 Operation；重复 Start 不重复实例；恢复不重复副作用 |
| V-15 | Workflow Start 经 Operation：PDP/记录级授权、幂等、Outbox 受理、重复请求不重复实例、崩溃/重试/死信恢复 |
| V-16 | Workflow Task Submit/Approve/Reject/Claim/Transfer 经 Operation：授权、expected_version、幂等、审计、Outbox、并发/重复 |
| V-17 | 关系 link/unlink 经 Operation：授权、存在/归属校验、幂等、审计/Outbox |
| V-18 | 旧入口清理：开关移除后旧写端点 404/405 且无业务/审计/Outbox 写入；前端/e2e 走 Operation |
| V-19 | 定义兼容：旧定义缺省 update 行为不变；新 kind 需能力声明/版本；未声明能力拒绝 |
| V-20 | 架构边界：Operation 不引用 Workflow/BusinessData.Infrastructure；Workflow 适配器依赖 Operation 契约；无反向引用 |

（V-01～V-20 为最小集合，具体测试文件/用例由各工程在实施阶段补充，映射见 `TEST-COVERAGE-ANALYSIS.md` T-01～T-16。）

---

## 6. 审批与阻塞

- 本 PCR 未批准前：不得实施 REM-002 编码；不得启用 D3 写能力；不得新增绕过 Operation 的临时路径。
- 阻塞代码：`BLOCKED: PROTOCOL_CHANGE_REQUIRED`（Workflow/Operation 边界、聚合写、旧入口收口）、`BLOCKED: CONTRACT_UNDEFINED`（子记录命令/Business Action/关系写入/BEP 动作协议）、`BLOCKED: SECURITY_BOUNDARY_UNCLEAR`（关系级/动作级授权、BEP read 授权）。
- 批准条件：Operation、BusinessData、A3、Workflow、BEP、Definition 负责人书面确认 PC-1～PC-9；更新 ADR-004/PCR-003 状态；冻结 Schema/错误码/事件契约；确定迁移与测试门禁。
