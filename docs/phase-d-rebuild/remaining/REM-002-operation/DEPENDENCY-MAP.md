# REM-002 依赖与接口面（DEPENDENCY-MAP）

- 状态：`PLAN_SUBMITTED`；其中 REM-OP-003（BusinessData transaction write port）已在 R1 冻结并于 2027-01-01 完成首轮实现，REM-002 其余扩展仍按各自冻结状态推进。
- 依据：实际 `.csproj` `ProjectReference`（`src/backend/Modules/*/*.csproj`）、`D0-DEPENDENCY-MATRIX.md`、代码注入点与测试夹具；不以 README 示意为准。

---

## 1. 当前工程依赖（实际引用）

| 工程 | 直接引用（相关） | 证据 |
|---|---|---|
| `Operation.Application` | `Platform.Application`、`Definition.Contracts`、`Definition.Domain`、`BusinessData.Contracts`、`BusinessData.Application`、`Authorization.Contracts`、`Authorization.Application`、`Operation.Contracts`、`Operation.Domain` | `src/backend/Modules/Operation/Operation.Application/Operation.Application.csproj:10-18` |
| `Operation.Infrastructure` | `Platform.Infrastructure`、`BusinessData.Contracts`、`Authorization.Contracts`、`Operation.Contracts/Domain/Application`、`Npgsql` | `Operation.Infrastructure.csproj:6-15` |
| `Workflow.Application` | `Platform.Application`、`Authorization.Contracts/Application`、`Operation.Contracts/Application`、`Workflow.Contracts/Domain` | `Workflow.Application.csproj:10-16` |
| `Workflow.Infrastructure` | `Platform.Infrastructure`、`Workflow.Contracts/Domain/Application`、`Npgsql` | `Workflow.Infrastructure.csproj:10-13` |
| `BusinessData.Application` | `Platform.Application`、`Definition.Contracts/Domain/Application`、`BusinessData.Contracts/Domain` | `BusinessData.Application.csproj:9-14` |
| `Platform.Api` | 全部模块的 C/A/I（含 Operation、Workflow、BusinessData、Authorization、Definition、Query） | `Platform.Api.csproj:11-30` |

依赖方向事实：**Workflow → Operation**（`Workflow.Application.csproj:13-14`），**Operation 不引用 Workflow**（`Operation.Application.csproj`、`Operation.Infrastructure.csproj` 无 Workflow 引用）。`D0-DEPENDENCY-MATRIX.md:41` 明确“当前生产工程图无 Operation → Workflow 的反向工程引用”；`ArchitectureBoundaryTests` 校验 Operation 不引用 `Npgsql`/`BusinessData.Infrastructure`/`Authorization.Infrastructure`（`tests/Operation.IntegrationTests/Security/ArchitectureBoundaryTests.cs:9-59`）。

---

## 2. 各上游依赖与接口面

### 2.1 A3（Authorization）

- **现有接口面**：
  - `IAuthorizationPdp.EvaluateAsync(AuthorizationRequest)`：实体级决策 + `AuthorizationDecision.FieldPolicies`；Operation 在 `OperationRuntime.cs:175-190`、子实体 `:1604-1613`、父实体 `:1763-1772` 调用。
  - `IRecordAuthorizationEvaluator.Evaluate(RecordAuthorizationContext)`：记录级行范围 + 字段写策略；Operation 在 `OperationRuntime.cs:2671-2684` 调用（预检 `:243-251`、锁内 `:519-527`、字段 `:658-666,1023-1031`、子记录 `:1666-1674`、父记录 `:1781-1789`、重放 `:2078-2086`）。
  - `PrincipalContext`（principal/department/roles/memberships）由 `AdminIdentity.RequireBusinessPrincipalContext` 构造（`OperationEndpoints.cs:169`、`WorkflowEndpoints.cs:297`、`RuntimeRecordEndpoints.cs:273`）。
- **REM-002 所需新增/明确接口（需 A3 批准，见 PCR）**：
  - 关系级授权判定（主体是否有权在 relationship 上 create/move/unlink 子记录）。
  - 父/子授权动作可配置（当前硬编码 `ChildPdpActionCreate="create"`、`ParentPdpActionUpdate="update"`，`OperationContractConstants.cs:62-64`）。
  - Workflow/BEP 动作的目标记录授权映射（任务关联记录/目标记录的 PDP + 记录级策略）。
  - 字段用途（`usages`）覆盖子记录/审批字段；BEP read 节点读取授权（现 `BusinessDataRuntime.GetAsync` 无 PDP，`BusinessDataRuntime.cs:128-177`）。
- **依赖边界**：Operation 不得自建权限判断（任务书 7）；只调用 A3 公开端口。

### 2.2 BusinessData（BDM）

- **现有接口面**：
  - 读/解析：`IRecordIdentityResolver.ResolvePublishedEntityAsync/ResolvePublishedRelationshipAsync`（`OperationRuntime.cs:196-198,1801-1804,1823-1825`）；`IStorageMappingResolver.ResolveOrCompileAsync`（`:1111-1113,1601-1603`）；`IBusinessValueValidator.Validate`（`:729-733,1093-1097,1636-1640`）。
  - 写方法（`IBusinessDataRuntime`）：`CreateAsync/UpdateAsync/DeleteAsync/CreateRelationAsync/DeleteRelationAsync`；公开 RuntimeRecord/Relation endpoints 仍由 BusinessData Runtime 自有事务调用。
  - 冻结事务端口（REM-OP-003）：`IBusinessDataWritePort` + `IBusinessDataTransactionScope`；`BusinessDataRuntime` 内部保留 create/update/delete/relation 的 ambient-transaction 方法；对 Operation 暴露的 `IBusinessDataWritePort` 仅包含 create/update/delete，relation link/unlink 不在端口中（REM-OP-006 Batch B 仍固定拒绝）。Operation 只传入自己持有的事务 scope，不提交/释放该 scope。
  - Operation 的 create/update/delete 与一层子记录写入已调用 `IBusinessDataWritePort`；Operation.Infrastructure 不再包含 `INSERT/UPDATE/DELETE business.business_record` 写 SQL。BusinessData 负责引用校验、引用值规范化、delete policies、mapping resolve/compile/save；StorageMappingRepository 使用同一连接/事务，事务内按 entity 获取 advisory xact lock 防止 mapping 首次创建竞态。
  - Operation 事务仍负责 execution/idempotency/audit/outbox；Operation 侧保留记录读取/锁定用于 A3 授权和 expected_version 检查，写入语义不再由 Operation SQL 实现。
- **剩余缺口/需求**：
  - 需要通过真实 PostgreSQL 故障注入验证 mapping metadata、business record、Operation execution、idempotency、audit、outbox 在同一事务内原子回滚（进入 R2-5）。
  - BusinessData port 已提供 relation link/unlink ambient-transaction 方法；但冻结 REM-OP-006 不在当前 Operation 写入范围，Operation API 不得擅自新增关系动作，旧 relation endpoints 继续固定 403（GAP-06）。
- **依赖边界**：Operation 不引用 `BusinessData.Infrastructure`（`ArchitectureBoundaryTests.cs:29-59`）；不得在 Operation 复制 BDM 语义。

### 2.3 BEP

- **现有接口面**：`IBepRuntime.StartAsync/ResumeAsync/GetInstanceAsync`（`BepEndpoints.cs:219-271`）；`IBepExecutionStore`/`IBepDefinitionRepository`（`BepRuntime.cs:27-28`）；`BepRuntime` 注入 `IOperationRuntime` 执行 operation 节点（`BepRuntime.cs:29-43,1024-1030`），注入 `IBusinessDataRuntime` 执行 read 节点（`:30,793`）。
- **现状问题**：BEP Start/Resume 直接写 `operation.bep_instance`/`bep_node_execution`（`BepRuntime.cs:121`、`PostgresBepStore.cs:377/417/460`），无 audit/outbox/幂等/实例 PDP（GAP-10）；read 节点无 PDP；BEP store 无跨方法事务（GAP-13）。
- **REM-002 接口面**：
  - BEP 作为 Business Action / Workflow 步骤的执行引擎时，由 Operation 通过端口调用（Operation 不引用 BEP 实现，避免反向依赖；端口由 Operation 定义、BEP 适配器实现，或由宿主组合）。
  - BEP 实例启动纳入 Operation 受理（幂等/审计/Outbox），节点 operation 继续用确定性幂等键 `bep:{instanceId}:{nodeId}`（`BepRuntime.cs:999`）。
  - BEP 需补齐 store 事务/审计/Outbox 或明确由 Operation 受理层统一承担。

### 2.4 Workflow

- **现有接口面**：`IWorkflowRuntime`（`WorkflowAbstractions.cs:291-361`：Start/Resume/Cancel/GetInstance/Migrate/List/Get/Claim/Complete/Reject/Transfer/ProcessDueTimers/DeliverEvent）；`IWorkflowStore`（`:100-257`）；`IWorkflowDefinitionRepository`（`:12-43`）。
- **现状**：`WorkflowRuntime` 依赖 `IOperationRuntime`（`WorkflowRuntime.cs:23,32`、`Workflow.Application.csproj:13-14`），在 operation 步骤调用 `_operations.ExecuteAsync`（`WorkflowRuntime.cs:1579-1581`）；Workflow 实例/任务写入不经过 Operation（GAP-08/09）；store 锁事务不覆盖写入（GAP-13）。
- **REM-002 接口面（方向保持 Workflow → Operation）**：
  - Operation 定义 `IWorkflowActionPort`（受理 Start / 执行 Task 动作），Workflow 模块实现适配器并注入宿主；Operation 不引用 Workflow 工程。
  - 受理事件 `workflow.start.requested`/`workflow.task.*` 由 Outbox 消费者投递到 Workflow 适配器；消费者幂等键绑定 `operation.execution.id`。
  - Workflow 需提供幂等启动约束（`business_key`/受理 ID 唯一）与任务动作版本/幂等语义；修复 store 事务边界或明确以幂等恢复兜底。
  - 不复制 Workflow 引擎：状态机/计时器/事件 inbox/任务推进仍归 Workflow。

### 2.5 Definition（BDM/Definition）

- **现有接口面**：Operation 定义仓储 `IOperationDefinitionRepository.GetPublishedAsync/GetCurrentAsync/RegisterDraftAsync/PublishAsync`（`OperationRuntimeAbstractions.cs:22-46`）；已发布实体/关系解析 `IRecordIdentityResolver`（`OperationRuntime.cs:196-198,1800-1825`）。
- **REM-002 需求**：
  - Operation Schema/Parser/定义版本扩展（子记录命令、关系写入、Business Action、Workflow 动作）需 Definition/Operation 契约版本管理；保持 `$id`/`schema_version` 向后兼容增量（参照 PCR-002 做法，`operation-definition.schema.json:1-5,167-181`）。
  - 固定版本绑定：`operation_version` 必须解析已发布版本；Workflow/BEP 定义版本与 Operation 定义版本精确绑定（`WorkflowRuntime.cs:64-77,2105`、`BepRuntime.cs:78-93`）。
  - 关系/实体定义需支持授权动作配置（若 PCR 采纳关系级授权）。

### 2.6 D3（Phase D 运行时）

- **定位**：`D0-ENGINEERING-BOUNDARIES.md:9` 规定 D3 通过发布快照公开端口、A3+BQM 查询、Operation 写和 BEP/Workflow 正式编排；D3 不直写数据层。
- **对 D3 的接口面（REM-002 交付）**：
  - 公开 Operation 定义/执行契约：所有写动作（Create/Update/Delete/聚合/关系/Business Action/Workflow Start/Task 动作）只能通过 `IOperationRuntime`（或 D3 宿主适配的 Operation execute 端点）调用；D3 禁止直接调用 `IBusinessDataRuntime` 写方法、`IWorkflowStore`、`IBepExecutionStore` 或私有 SQL（`D0-DEPENDENCY-MATRIX.md:72`）。
  - D3 需要 Operation 提供：固定版本解析、输入/输出 Schema、错误码、幂等键/expected_version 语义、审计/Outbox 查询、异步受理状态查询与恢复入口。
  - 与 D3 的阻塞：REM-OP-003 事务端口已冻结并实现；D3 写能力仍须等待 REM-002 完整动作/授权/版本合同及 R2-5 真实 PG 验收，不能仅凭端口存在就启用。

---

## 3. 对其他 REM 工作包的接口面

| 工作包 | 接口/协作点 | 约束 |
|---|---|---|
| A3 相关 REM | PDP/记录级/字段策略/关系级授权；父/子/任务/动作授权动作 | 由 A3 批准授权模型；Operation 只调用公开端口，不自建判断 |
| BusinessData/BDM 相关 REM | 事务协作端口：引用校验、规范化、删除策略、记录/关系读写；`IStorageMappingResolver` 边界 | 不在 Operation 复制 BDM 语义；不直连 BDM 仓储 |
| BEP 相关 REM | BEP 定义/执行端口；受理与实例/节点事务/审计/Outbox/幂等；read 节点授权 | BEP 保留 DAG 引擎，不平行重建；Operation 不引用 BEP 实现 |
| Workflow 相关 REM | `IWorkflowActionPort` 实现；任务动作语义；幂等启动唯一约束；store 事务修复 | 依赖方向 Workflow → Operation；不复制引擎；启动走受理+幂等消费 |
| Definition 相关 REM | Operation Schema/Parser 扩展；定义版本发布/固定版本解析；关系定义授权字段 | 向后兼容增量；不破坏既有 `update` 默认语义 |
| D3/D6 | 统一写入口、验收向量、真实 PG 与 e2e 证据 | D3 不直写；D6 只通过公开入口验证；旧入口清理门禁 |

---

## 4. 依赖风险与顺序

1. **契约阻塞优先**：REM-OP-003 已冻结并实现；其他 REM-002 动作/授权扩展若仍处于 `BLOCKED: CONTRACT_UNDEFINED` 或 `BLOCKED: PROTOCOL_CHANGE_REQUIRED`，对应子能力不得编码。
2. **A3 关系级/任务级授权**是父/子/Workflow 动作统一写模型的前置；未批准前不得以“只查父存在”或角色判断替代。
3. **BDM 事务协作端口**已落地；R2-5 必须验证 Operation 传入的事务 scope 与 BDM mapping/record repository 使用同一 PostgreSQL transaction，任何失败均整体回滚。
4. **Workflow 幂等启动唯一约束/store 事务修复**是 Start Workflow 经 Operation 后“重复消费不重复启动、失败可恢复”的前提；否则异步受理只能做到“至多一次提交、可能重复实例”的不完整语义。
5. **D3 依赖**：D3 写能力必须等待 REM-002 契约与端口冻结，且只依赖公开契约，不引用上游实现类。
