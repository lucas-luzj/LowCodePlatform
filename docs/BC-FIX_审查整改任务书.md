# B/C 阶段代码审查整改任务书（BC-FIX-001 ~ BC-FIX-007）

- **基线**：`master` @ `50f015f`（B/C 阶段已推送；审查对象为 `373fdb2` 引入的 B/C 实现）
- **编制**：主控（2026-12-28）
- **适用对象**：`tasks/active/BC-FIX-001.yaml` ~ `BC-FIX-007.yaml` 的子 Agent 执行者与主控验收
- **目标**：修复审查报告 4 项 P1 + 3 项 P2；**不扩大功能范围**，不进入新阶段
- **总原则**：先安全收口，再谈功能。所有修复必须带回归测试，测试必须真实运行（PG 18 直连，禁止 Mock 替代集成测试）。

---

## 0. 审查结论与整改目标

| 编号 | 优先级 | 问题 | 任务 | 波次 |
|---|---|---|---|---|
| P1-01 | P1 | Operation 幂等重放先于授权；指纹仅含 input；幂等键无作用域 | `BC-FIX-001` | W1 |
| P1-02 | P1 | Operation 未执行 RecordScope / FieldPolicy | `BC-FIX-002` | W2（依赖 001） |
| P1-03 | P1 | BEP / Workflow 实例接口丢弃调用者身份，可越权读取/恢复/取消 | `BC-FIX-003` | W1 |
| P1-04 | P1 | Workflow 外部事件与全局定时器暴露给普通业务 API，`now` 由调用者控制 | `BC-FIX-004` | W2（依赖 003） |
| P2-01 | P2 | BEP / Workflow 已发布定义缺少数据库级不可变保护 | `BC-FIX-005` | W2（依赖 001） |
| P2-02 | P2 | 组件扩展体系边界不清，演示签名被当作安全机制 | `BC-FIX-006` | W1 |
| P2-03 | P2 | 缺少持续执行的 CI 门禁 | `BC-FIX-007` | W3（依赖全部） |

**红线（任何任务违反即打回）**：
1. 禁止修改 `database/migrations/001` ~ `007` 历史迁移；只允许新增 `008`（001 所有）与 `009`（005 所有）。
2. 禁止修改 `definitions/schemas/**`（Phase 0 已由主控冻结 `operation-definition.schema.json` 的 `scope` 字段，子 Agent 不得再改）。
3. 禁止修改 `Authorization.Contracts/**`、`Authorization.Application/Abstractions/AuthorizationAbstractions.cs`、`DefaultAuthorizationPdp.cs`、`DefaultFieldMasker.cs`；`002` 只能**新增**文件。
4. 禁止修改 `Definition/**`、`BusinessData/**`、`Query/**`（除非任务包显式列入 `allowed_paths`）。
5. 禁止引入 ORM、Testcontainers、新 NuGet/npm 依赖；禁止 `double/float` 处理金额；禁止拼接 SQL；禁止硬编码密码/API Key。
6. 禁止跳过、注释、删除既有测试来“通过”；签名变更必须同步更新调用方与测试。
7. 每个任务必须保持 `dotnet build LowCodePlatform.sln` **0 警告 0 错误**（`TreatWarningsAsErrors=true`）与前端 `typecheck/lint/test/build` 全绿。
8. 只改 `scope.allowed_paths`；交付时必须附 Change Manifest（`tasks/change-manifest-template.md`）。

---

## 1. 契约冻结与设计裁决（主控，子 Agent 不得更改）

### 1.1 幂等作用域与请求指纹（已落地，见 `docs/contracts/operation-contract-idempotency-amendment.md`）

- 作用域：`principal`。唯一性 `(application_id, operation_id, operation_version, principal_id, idempotency_key)`。
- 请求指纹：`SHA-256(canonical_json)`，字段固定为
  `active_department_id / application_id / expected_version / input / operation_id / operation_version / principal_id / target_record_id`。
- 执行顺序：`解析定义 → 输入校验 → 幂等键策略校验 → PDP 授权（403 先于任何幂等读取）→ 解析目标实体 → 计算指纹 → 按 principal 作用域查幂等 → 判定（replay / 409 冲突 / 409 进行中 / 新执行）→ 事务（claim → 锁记录 → 记录级授权 → 业务管线）`。
- 并发 claim 冲突：只能按同一 `principal` 作用域重新读取判定，绝不读取他人记录。
- 历史数据：迁移 008 回填 `request_fingerprint = 'legacy:' || input_hash`，历史键再次提交一律 `409 OPERATION_IDEMPOTENCY_CONFLICT`。
- Phase 0 已改动（已构建通过，`Operation.UnitTests` 288/288）：
  - `definitions/schemas/operation/operation-definition.schema.json`：`idempotency_policy.scope`（enum `["principal"]`，default `principal`）
  - `Operation.Contracts/OperationContractConstants.cs`：`IdempotencyScopePrincipal`
  - `Operation.Contracts/OperationModels.cs`：`OperationIdempotencyPolicy.Scope`
  - `Operation.Domain/Operations/OperationDefinitionParser.cs`：非 `principal` 作用域 → `OPERATION_DEFINITION_INVALID`

### 1.2 记录级 / 字段级授权执行契约（`BC-FIX-002` 落地）

在 `Authorization.Application` **新增**以下抽象（新文件 `Abstractions/RecordAuthorizationAbstractions.cs`，不得改 `AuthorizationAbstractions.cs`）：

```csharp
public sealed record RecordAuthorizationResource(
    Guid RecordId, Guid? OwnerDepartmentId, Guid? OwnerUserId, Guid CreatedBy);

public sealed record RecordAuthorizationContext(
    PrincipalContext Principal,
    AuthorizationDecision Decision,
    RecordAuthorizationResource Record,
    IReadOnlyCollection<string>? FieldsToWrite = null);

public sealed record RecordAuthorizationResult(
    bool Allowed,
    string? DenyCode,
    string? DenyMessage,
    IReadOnlyCollection<string> DeniedFields);

public interface IRecordAuthorizationEvaluator
{
    RecordAuthorizationResult Evaluate(RecordAuthorizationContext context);
}
```

语义（冻结，fail-closed）：
- `Decision.Decision != Permit` → 拒绝。
- `RecordScopeAst` 与 Query 侧 `RecordScopeSqlCompiler` 语义一致：`all` / `none` / `created_by_self`（`created_by`）/ `owned_by_self`（`owner_user_id`）/ `current_department`（`owner_department_id == principal.ActiveDepartmentId`，无有效部门则拒绝）/ `specific_departments` / `managed_departments` / `union`（任一子项为真；空子项拒绝）/ `intersection`（全部子项为真；空子项拒绝）；未知 `kind` 或 `null` → 拒绝。
- 字段写策略：`FieldsToWrite` 中每个字段，`Decision.FieldPolicies` 无该字段规则 → 允许；`Edit` / `WriteOnly` → 允许；`Read` / `Masked` / `Hidden` → 拒绝；未知级别 → 拒绝。
- 拒绝码：范围拒绝 `OPERATION_FORBIDDEN`（403）；字段拒绝 `OPERATION_FIELD_FORBIDDEN`（403，`BC-FIX-002` 新增到 `OperationErrorCodes`）。
- Operation 集成：PDP 通过后，预检（幂等重放前）用**非锁定**读取当前记录做范围+声明效果字段的字段策略检查；事务内锁记录后再检查一次（防 TOCTOU）；计算 effects 后对实际写入字段再检查字段策略；任一拒绝即抛 403，事务整体回滚，不产生 execution / idempotency / audit / outbox 记录。

### 1.3 实例访问授权规则（`BC-FIX-003` 冻结 v1）

- 调用者必须是业务主体（`IsBootstrapCredential == false`），否则 403。
- 允许访问（读取 / 恢复 / 取消）当且仅当满足任一：
  1. `principal.PrincipalId == instance.PrincipalId`（实例发起人）；
  2. `instance.ActiveDepartmentId != null && principal.ManagedDepartmentIds.Contains(instance.ActiveDepartmentId.Value)`（实例所属部门负责人）；
  3. `principal.RoleCodes` 含管理角色：BEP 为 `bep_admin` 或 `platform_admin`；Workflow 为 `workflow_admin` 或 `platform_admin`。
- 否则 403：BEP 新增 `BepRuntimeErrorCodes.Forbidden = "BEP_FORBIDDEN"`；Workflow 复用 `WorkflowErrorCodes.Forbidden = "WORKFLOW_FORBIDDEN"`。
- 恢复执行身份：**以当前调用者身份继续执行**（不得用实例中保存的原始 Principal 重建执行身份）；实例原始发起人仅用于归属判断与展示。
- 实例不存在返回 404；存在但无权返回 403。

### 1.4 系统级调度与集成事件边界（`BC-FIX-004` 冻结）

- 普通业务 API 移除：`POST /api/v1/runtime/workflows/instances/{instanceId}/events`、`POST /api/v1/runtime/workflows/process-due-timers`。
- 外部事件入口：`POST /api/v1/integration/workflows/instances/{instanceId}/events`，仅接受**平台服务凭据**（Admin API key，`IsBootstrapCredential == true`）；业务主体 API key → 403 `WORKFLOW_FORBIDDEN`；未认证 → 401。请求体保持 `{step_id, event_id, payload}`。`AuditMiddleware` 已记录每个已认证请求（`http.request` + method/path + `bootstrap=true`），无需额外审计代码。
- 定时器：
  - 运行时 `IWorkflowRuntime.ProcessDueTimersAsync(CancellationToken)`，内部一律使用注入的 `TimeProvider.GetUtcNow()`，**不再接受调用者传入的时间**。
  - 后台执行：`Platform.Api/Workers/WorkflowTimerWorker.cs`（`BackgroundService`），由配置 `Workflow:Timers:BackgroundEnabled=true` 启用（与 Outbox 同模式，默认不启用），轮询间隔 `Workflow:Timers:PollIntervalSeconds`（默认 30，最小 1）。
  - 手工触发（运维）：`POST /api/v1/management/workflows/process-due-timers`，仅接受平台服务凭据（Admin API key），忽略/拒绝客户端时间，使用服务端时间；返回 `{ "processed": n }`。
  - 在 `AdminIdentity` 增加 `RequireBootstrapServiceContext(HttpContext)`：返回 `PrincipalContext`，非 bootstrap → 403 `WORKFLOW_FORBIDDEN`（供集成网关与运维端点共用）。

### 1.5 迁移编号（冻结）

| 迁移 | 归属任务 | 内容 |
|---|---|---|
| `008_bc_fix_operation_idempotency.sql` | `BC-FIX-001` | 幂等表作用域列 + 指纹列 + 回填 + 唯一索引替换 |
| `009_bep_workflow_definition_immutability.sql` | `BC-FIX-005` | `operation.bep_definition`、`workflow.definition` 已发布/废弃版本不可变触发器 |

要求：幂等（`IF NOT EXISTS` / `CREATE OR REPLACE FUNCTION` / `DROP TRIGGER IF EXISTS`）、不破坏已有数据、不改 001–007。

### 1.6 错误码新增清单（冻结）

| 错误码 | 位置 | 归属 |
|---|---|---|
| `OPERATION_FIELD_FORBIDDEN`（403） | `Operation.Contracts/OperationErrorCodes.cs` | `BC-FIX-002` |
| `BEP_FORBIDDEN`（403） | `Operation.Application/Abstractions/BepAbstractions.cs`（`BepRuntimeErrorCodes`） | `BC-FIX-003` |

其余复用既有错误码：`OPERATION_FORBIDDEN`、`OPERATION_IDEMPOTENCY_CONFLICT`、`OPERATION_IDEMPOTENCY_IN_PROGRESS`、`WORKFLOW_FORBIDDEN`。

---

## 2. 任务包清单

| 任务 | 标题 | 优先级 | Owner | 依赖 | 波次 | 文件 |
|---|---|---|---|---|---|---|
| BC-FIX-001 | Operation 幂等与授权顺序修复 | P1 | operation-agent | 无 | W1 | `tasks/active/BC-FIX-001.yaml` |
| BC-FIX-002 | Operation 记录级与字段级授权执行 | P1 | operation-agent | 001 | W2 | `tasks/active/BC-FIX-002.yaml` |
| BC-FIX-003 | BEP / Workflow 实例级授权 | P1 | workflow-agent | 无 | W1 | `tasks/active/BC-FIX-003.yaml` |
| BC-FIX-004 | Workflow 系统级调度与事件网关隔离 | P1 | workflow-agent | 003 | W2 | `tasks/active/BC-FIX-004.yaml` |
| BC-FIX-005 | BEP / Workflow 定义不可变保护 | P2 | operation-agent | 001 | W2 | `tasks/active/BC-FIX-005.yaml` |
| BC-FIX-006 | 组件扩展体系边界 | P2 | frontend-agent | 无 | W1 | `tasks/active/BC-FIX-006.yaml` |
| BC-FIX-007 | 自动化 CI 门禁 | P2 | ci-agent | 001–006 | W3 | `tasks/active/BC-FIX-007.yaml` |

**并行说明**：
- W1 可同时启动：`BC-FIX-001`、`BC-FIX-003`、`BC-FIX-006`（目录不重叠）。
- W2 可同时启动：`BC-FIX-002`、`BC-FIX-004`、`BC-FIX-005`（002 与 005 都改 `Operation.IntegrationTests/Support/OperationTestDatabase.cs` 的迁移清单——001 已把 008 加入，005 只追加 009；若冲突按 002 先合入、005 再 rebase 处理）。
- W3：`BC-FIX-007` 在全部 P1/P2 代码合入后执行。
- 每个任务验收通过后**单独** `git commit && git push`，禁止多任务混合提交。

---

## 3. 任务详情

### BC-FIX-001 — Operation 幂等与授权顺序修复（P1）

**现状问题**（`OperationRuntime.ExecuteAsync`）：
- 第 3 步幂等预检（`FindIdempotencyByKeyAsync` + `OperationIdempotencyEvaluator.Evaluate`）位于第 4 步 PDP 授权之前，无权限用户可用已有幂等键触发重放。
- `OperationInputHasher` 只哈希 `input`，不含 principal / active_department / target_record_id / expected_version。
- `operation.idempotency_record` 唯一约束不含 `principal_id`；`OperationIdempotencyRecord` 无指纹与作用域字段。

**实现要求**：
1. 新增迁移 `database/migrations/008_bc_fix_operation_idempotency.sql`：
   - `ALTER TABLE operation.idempotency_record ADD COLUMN IF NOT EXISTS principal_id UUID / active_department_id UUID / target_record_id UUID / expected_version BIGINT / request_fingerprint VARCHAR(80)`；
   - 从 `operation.execution` 回填既有行：`principal_id`、`active_department_id`、`target_record_id`、`expected_version`（execution 无 expected_version 列则回填 NULL）、`request_fingerprint = 'legacy:' || input_hash`；
   - `ALTER COLUMN principal_id SET NOT NULL`、`ALTER COLUMN request_fingerprint SET NOT NULL`（空表/回填后均可幂等执行）；
   - `DROP CONSTRAINT IF EXISTS uq_operation_idempotency`；`CREATE UNIQUE INDEX IF NOT EXISTS uq_operation_idempotency_principal ON operation.idempotency_record (application_id, operation_id, operation_version, principal_id, idempotency_key)`；
   - 增加 `ix_operation_idempotency_principal` 等必要查询索引（可选）。
2. `OperationRuntimeAbstractions.cs`：
   - `OperationIdempotencyRecord` 增加 `PrincipalId`、`ActiveDepartmentId`、`TargetRecordId`、`ExpectedVersion`、`RequestFingerprint`；
   - `IOperationTransaction.FindIdempotencyByKeyAsync(Guid applicationId, string operationId, int operationVersion, Guid principalId, string idempotencyKey, CancellationToken)`（签名变更，全部调用方/测试同步更新）。
3. `OperationInputHasher`：保留 `ComputeSha256Hex`；新增 `ComputeRequestFingerprint(Guid applicationId, string operationId, int operationVersion, Guid principalId, Guid? activeDepartmentId, Guid? targetRecordId, long? expectedVersion, JsonElement input)`，按契约冻结字段生成 canonical JSON 再 SHA-256（小写 hex）。
4. `OperationIdempotency.cs`：`IdempotencyRecordSnapshot` 增加 `PrincipalId`、`ActiveDepartmentId`、`TargetRecordId`、`ExpectedVersion`、`RequestFingerprint`；`OperationIdempotencyEvaluator.Evaluate` 先比对 operation/version/key，再比对 `RequestFingerprint`（不一致 → 新增 `ConflictRequestFingerprintMismatch`，错误码 `OPERATION_IDEMPOTENCY_CONFLICT`），再按 `status` 返回 InProgress / ReplayExisting。
5. `OperationRuntime.ExecuteAsync`：按契约 1.1 冻结顺序重排；PDP Deny 立即 403 且不触碰幂等表；`FindIdempotencyByKeyAsync` 传 `principalId`；事务内 `InsertIdempotencyAsync` 写入全部新字段；`ResolveClaimConflictAsync` 按 principal 作用域重新读取并判定。
6. `PostgresOperationTransactionRunner`：参数化 SQL 更新 insert/select/update（禁止字符串拼接）；`FindIdempotencyByKeyAsync` 使用新唯一键维度查询。
7. 更新受影响的既有测试（构造记录、fake transaction、集成测试）。

**必测用例**（PG 18 集成测试放 `tests/Operation.IntegrationTests/Security/IdempotencySecurityTests.cs`，单测放 `tests/Operation.UnitTests/`）：
- U-01 指纹对 `target_record_id`、`expected_version`、`principal_id`、`active_department_id`、`input` 敏感；键顺序无关。
- U-02 评估器矩阵：同指纹 Completed → Replay；指纹不一致 → Conflict；InProgress → InProgress；operation/version 不一致 → Conflict。
- I-01 无权限用户（PDP Deny）使用已有幂等键 → **403**，业务记录未变，未新增 execution / idempotency 行。
- I-02 用户 B（有权限）使用与 A 相同的幂等键字符串 → 不返回 A 的结果（独立执行或独立冲突），不读取 A 的执行记录。
- I-03 同用户、同输入、不同 `target_record_id` → 409 `OPERATION_IDEMPOTENCY_CONFLICT`，无第二次副作用。
- I-04 同用户、不同有效部门（`X-Active-Department-Id` 切换）→ 409 冲突，不重放。
- I-05 同用户、不同 `expected_version` → 409 冲突。
- I-06 同用户、完全一致 → `IdempotencyReplayed = true`，记录版本仅 +1。
- I-07 并发同 key 同 principal → 仅一次业务副作用，其余为重放或 InProgress。
- I-08 历史 `legacy:` 指纹行 → 409，不重放。
- 既有全部 `Operation.UnitTests` / `Operation.IntegrationTests` / `Workflow.IntegrationTests` 零回归。

**验收**：`dotnet build LowCodePlatform.sln --no-incremental` 0/0；`Operation.UnitTests`、`Operation.IntegrationTests`、`Workflow.IntegrationTests` 全通过；迁移 008 在空库与已有数据（含历史幂等行）上均幂等执行成功。

---

### BC-FIX-002 — Operation 记录级与字段级授权执行（P1）

**现状问题**：`OperationRuntime` 只检查 `authorizationDecision.Decision != Permit`，忽略 `RecordScope` 与 `FieldPolicies`；`LockRecordAsync` 只取 `id, application_id, entity_id, version, data`；写入不检查字段策略。

**实现要求**：
1. 按 1.2 冻结契约在 `Authorization.Application` 新增抽象与 `DefaultRecordAuthorizationEvaluator`，并在 `AuthorizationApplicationServiceCollectionExtensions` 注册（`TryAddSingleton`）。不修改 `AuthorizationAbstractions.cs`、`Authorization.Contracts/**`、`DefaultAuthorizationPdp.cs`。
2. `OperationRecordSnapshot` 增加 `OwnerDepartmentId`、`OwnerUserId`、`CreatedBy`；`PostgresOperationTransactionRunner.LockRecordAsync` SELECT 增加 `owner_department_id, owner_user_id, created_by`（保持 `FOR UPDATE` 与 `deleted_at IS NULL`）。
3. `IOperationTransaction` 增加 `Task<OperationRecordSnapshot?> GetRecordSnapshotAsync(Guid applicationId, Guid entityId, Guid recordId, CancellationToken)`（非锁定 SELECT，`deleted_at IS NULL`），用于幂等重放前的记录授权预检；同步更新实现与测试 fake。
4. `OperationErrorCodes` 新增 `FieldForbidden = "OPERATION_FIELD_FORBIDDEN"`（默认 403）。
5. `OperationRuntime`：
   - 注入 `IRecordAuthorizationEvaluator`；
   - PDP Permit 且指纹计算完成后、**查询/重放幂等记录之前**：`GetRecordSnapshotAsync` 读取当前记录 → 记录范围 + 声明效果字段（`definition.Effects` 的 `field_id` 去重）字段策略评估 → 拒绝 → 403（`OPERATION_FORBIDDEN` / `OPERATION_FIELD_FORBIDDEN`），不读/不写幂等表；记录不存在则继续走原流程（事务内返回 404）；
   - 事务内 `LockRecordAsync` 后用锁定快照再次评估记录范围（TOCTOU 防护）→ 拒绝 → 抛 403（整个事务回滚，不写 execution / idempotency / audit / outbox）；
   - 计算 effects 与 `changedFieldIds` 后、`UpdateRecordAsync` 前，按 `changedFieldIds` 评估字段写策略 → 拒绝 → 抛 403 `OPERATION_FIELD_FORBIDDEN`（回滚，无部分写入）；
   - 重放路径同样执行预检授权；返回结果保持既有契约。
6. 注意：`FieldPolicies` 为 `AuthorizationDecision` 返回的合并结果；无规则的字段默认允许写入（与 Query 侧“无规则=默认可读”一致），有规则且级别非 `Edit`/`WriteOnly` 即拒绝。

**必测用例**：
- U-01 评估器覆盖 8 种 scope kind 的真/假分支、嵌套 union/intersection、未知 kind 拒绝、`current_department` 无有效部门拒绝。
- U-02 字段矩阵：无规则允许；`Edit`/`WriteOnly` 允许；`Read`/`Masked`/`Hidden`/未知拒绝；`Decision != Permit` 拒绝。
- I-01 策略 `record_scope = current_department`，目标记录 `owner_department_id` 为其他部门 → 403 `OPERATION_FORBIDDEN`，记录未变，无 execution/idempotency/audit 行。
- I-02 同策略、目标记录属于当前部门 → 成功。
- I-03 `owned_by_self` / `created_by_self` 的允许与拒绝分支。
- I-04 字段策略 `amount: Read`（或 `Hidden`）且 Operation 效果修改 `amount` → 403 `OPERATION_FIELD_FORBIDDEN`，记录未变。
- I-05 字段策略 `amount: Edit` 或 `WriteOnly` → 成功。
- I-06 已存在幂等记录但当前记录范围不再允许 → 重放被拒 403（不返回旧结果）。
- 既有测试零回归（既有测试的 PDP 默认策略为 `all` + 无字段规则，应保持通过）。

**验收**：`dotnet build` 0/0；`Authorization.UnitTests`、`Operation.UnitTests`、`Operation.IntegrationTests` 全通过。

---

### BC-FIX-003 — BEP / Workflow 实例级授权（P1）

**现状问题**：`BepEndpoints.ResumeBepAsync/GetBepInstanceAsync` 读取 `RequireBusinessPrincipalContext` 后丢弃；`IBepRuntime.ResumeAsync/GetInstanceAsync` 无调用者参数，`ResumeAsync` 从实例 context 重建原始 Principal 继续执行；`WorkflowEndpoints.ResumeWorkflowAsync/GetWorkflowInstanceAsync` 同样丢弃身份；`WorkflowRuntime.CancelAsync` 只校验是业务主体、不校验实例归属。

**实现要求**：
1. 接口签名变更（按 1.3）：
   - `IBepRuntime.ResumeAsync(Guid instanceId, PrincipalContext principal, CancellationToken)`、`IBepRuntime.GetInstanceAsync(Guid instanceId, PrincipalContext principal, CancellationToken)`；
   - `IWorkflowRuntime.ResumeAsync(Guid instanceId, PrincipalContext principal, CancellationToken)`、`IWorkflowRuntime.GetInstanceAsync(Guid instanceId, PrincipalContext principal, CancellationToken)`；
   - `DeliverEventAsync`、`ProcessDueTimersAsync` 本任务不动（归 `BC-FIX-004`）。
2. 实现实例访问判定（按 1.3；可在各模块内私有静态 helper，勿跨模块引用）：
   - `BepRuntime`：`GetInstanceAsync` / `ResumeAsync` 先 `EnsureBusinessPrincipal`（`IsBootstrapCredential == false`）→ 取实例（null → 404）→ 判定访问（否 → 403 `BEP_FORBIDDEN`）。`BepRuntimeErrorCodes` 新增 `Forbidden = "BEP_FORBIDDEN"`。
   - `BepRuntime.ResumeAsync`：移除通过 `ReadResumeMetadata` 重建 Principal 的执行路径，改为使用调用者 `principal` 作为 `RunAsync` 身份（`budget`、`businessKey` 仍从实例 context 读取）；可在实例 context `meta` 中记录 `last_resumed_by`（可选）。
   - `WorkflowRuntime`：`GetInstanceAsync` / `ResumeAsync` / `CancelAsync` 统一走实例访问判定（否 → 403 `WorkflowErrorCodes.Forbidden`）；`ResumeAsync` 将调用者 `principal` 作为 `actingPrincipal` 传给后续 `AdvanceAfterTaskAsync` / `AdvanceAfterWaitAsync` / `ContinueAsync`，确保 Operation 步骤以调用者身份执行。
3. `BepEndpoints` / `WorkflowEndpoints`：Get / Resume / Cancel 把 `RequireBusinessPrincipalContext(context)` 的结果传入运行时，不再 `_ =` 丢弃。
4. 更新既有测试与测试支撑（`BepAcceptanceTests`、`B4AcceptanceTests`、`B5PhaseBEndToEndTests` 等）以匹配新签名；B5 E2E 仍以发起人身份访问，应继续通过。

**必测用例**：
- I-01 BEP：发起人 GET / resume 成功。
- I-02 BEP：无角色、非本部门负责人的其他用户 GET → 403 `BEP_FORBIDDEN`；resume → 403 且实例状态/节点无变化。
- I-03 BEP：实例 `active_department_id` 的负责人（`ManagedDepartmentIds` 含该部门）GET / resume 成功。
- I-04 BEP：`role_codes` 含 `bep_admin` 或 `platform_admin` 可 GET / resume。
- I-05 BEP：resume 由负责人触发时，其后的 Operation 节点以**调用者**身份执行（断言 execution/audit 的 principal_id 为调用者）。
- I-06 Workflow：发起人 GET / resume / cancel 成功。
- I-07 Workflow：无关用户 GET / resume / cancel → 403 `WORKFLOW_FORBIDDEN`，实例无变化。
- I-08 Workflow：实例部门负责人、`workflow_admin`、`platform_admin` 可 GET / resume。
- I-09 HTTP 层：BEP / Workflow 实例接口未带凭据 401；业务主体 API Key 正常走授权；Admin bootstrap key 被 `RequireBusinessPrincipalContext` 拒绝 403。
- 既有测试零回归。

**验收**：`dotnet build` 0/0；`Operation.UnitTests`、`Operation.IntegrationTests`、`Workflow.UnitTests`、`Workflow.IntegrationTests` 全通过。

---

### BC-FIX-004 — Workflow 系统级调度与事件网关隔离（P1）

**现状问题**：`POST /api/v1/runtime/workflows/instances/{id}/events` 任何已认证业务用户可发外部事件；`POST /api/v1/runtime/workflows/process-due-timers` 接受客户端 `now` 并全局处理到期任务/等待，普通用户可提前推进全系统流程。

**实现要求**：
1. `WorkflowEndpoints`：移除业务运行时的 events 与 process-due-timers 端点（不再映射）。
2. `AdminIdentity` 新增 `RequireBootstrapServiceContext(HttpContext)`（见 1.4）。
3. 新增集成网关端点 `POST /api/v1/integration/workflows/instances/{instanceId}/events`（可在 `WorkflowEndpoints` 内新建独立 `MapGroup`，或新文件 `Platform.Api/Endpoints/IntegrationWorkflowEndpoints.cs` 并在 `Program.cs` 映射）：
   - `RequireBootstrapServiceContext` 守卫；请求体 `{step_id, event_id, payload}`；
   - 调 `IWorkflowRuntime.DeliverEventAsync`；404/409/400 语义保持现状；重复 `event_id` 返回 `Duplicate = true`。
4. 定时器：
   - `IWorkflowRuntime.ProcessDueTimersAsync(CancellationToken)`；`WorkflowRuntime` 内部 `var now = _timeProvider.GetUtcNow();`，删除 `now` 参数。
   - 新增 `Platform.Api/Workers/WorkflowTimerWorker.cs`：`BackgroundService`，构造注入 `IWorkflowRuntime`、`TimeProvider`、`IConfiguration`、`ILogger`；按 `Workflow:Timers:PollIntervalSeconds`（默认 30，最小 1）循环调用 `ProcessDueTimersAsync`，异常记录日志后继续；`Program.cs` 中当 `Workflow:Timers:BackgroundEnabled` 为 `"true"` 时 `AddHostedService<WorkflowTimerWorker>()`（与 Outbox 同模式）。
   - 运维手工触发：`POST /api/v1/management/workflows/process-due-timers`，仅 `RequireBootstrapServiceContext`；请求体不接受/不采信时间（忽略多余字段或 400），使用服务端时间；返回 `{ "processed": n }`。
5. `appsettings.json` 可增加默认配置节（`Workflow:Timers:BackgroundEnabled=false`、`PollIntervalSeconds=30`），并在 `deployment/` 文档说明生产开启方式（可选）。
6. 更新既有测试：`B4AcceptanceTests` 等直接调用 `ProcessDueTimersAsync(DateTimeOffset.UtcNow.AddSeconds(60))` 的测试改为注入可控 `TimeProvider`（推进时间后调用无参 `ProcessDueTimersAsync`）；`DeliverEventAsync` 直接调用保持不变。

**必测用例**：
- I-01 HTTP：`POST /api/v1/runtime/workflows/instances/{id}/events` 与 `POST /api/v1/runtime/workflows/process-due-timers` 对业务主体返回 404/405（路由已移除）。
- I-02 HTTP：集成网关 events 未认证 401；业务主体 API key → 403 `WORKFLOW_FORBIDDEN`；Admin key → 200 推进等待节点；重复 event_id → `duplicate=true`；错误 step → 409。
- I-03 HTTP：管理端 process-due-timers 业务主体 key → 403；Admin key → 200 且 `processed` 正确；请求体携带远未来 `now` 不影响结果（服务端时间生效）。
- I-04 运行时：`ProcessDueTimersAsync` 仅按注入 `TimeProvider` 时间处理到期 HumanTask / Timer / EventWait；未到期不处理。
- I-05 Worker：`WorkflowTimerWorker` 单元测试（fake `IWorkflowRuntime` + fake `TimeProvider`/短轮询）验证按间隔调用 `ProcessDueTimersAsync`、异常不终止循环（放 `tests/Workflow.UnitTests` 或 `Workflow.IntegrationTests`，需引用 `Platform.Api`）。
- I-06 既有 Workflow 集成测试零回归（B5 E2E 不调用已移除端点）。

**验收**：`dotnet build` 0/0；`Workflow.UnitTests`、`Workflow.IntegrationTests`、`Operation.IntegrationTests`（B5）全通过。

---

### BC-FIX-005 — BEP / Workflow 定义不可变保护（P2）

**现状问题**：迁移 006 只给 `operation.definition_version` 建了已发布不可变触发器；`operation.bep_definition`、`workflow.definition` 的已发布行可在数据库层直接修改/删除，破坏实例版本可追溯性。

**实现要求**：
1. 新增迁移 `database/migrations/009_bep_workflow_definition_immutability.sql`（不改 001–008）：
   - `operation.prevent_published_bep_definition_mutation()` + 触发器 `trg_bep_definition_immutable`（`BEFORE UPDATE OR DELETE ON operation.bep_definition FOR EACH ROW`）：
     - `DELETE`：`OLD.status IN ('published','deprecated')` → 抛 `integrity_constraint_violation`；
     - `UPDATE`：`OLD.status = 'published'` 仅允许 `NEW.status = 'deprecated'`，且 `id, application_id, bep_id, version, schema_version, content, content_hash, created_at, created_by, published_at` 全部不得变化；`OLD.status = 'deprecated'` 任何更新拒绝；
     - `draft` 行允许更新/删除。
   - `workflow.prevent_published_workflow_definition_mutation()` + 触发器 `trg_workflow_definition_immutable`（`BEFORE UPDATE OR DELETE ON workflow.definition`），字段为 `id, application_id, workflow_id, version, schema_version, content, content_hash, created_at, created_by, published_at`，规则同上。
   - 函数 `CREATE OR REPLACE`、触发器 `DROP TRIGGER IF EXISTS` 后重建，保证幂等。
2. 不修改仓储代码（`PostgresBepStore`/`PostgresWorkflowDefinitionRepository` 的发布路径为 draft→published，不受影响）；如发现既有代码会更新已发布行，须在 Change Manifest 中说明并仅做最小修正。
3. 测试数据库迁移清单：`OperationTestDatabase`、`WorkflowTestDatabase`、`UiTestDatabase` 追加 `008`（若 001 未加）与 `009`。
4. 更新 `database/migrations/README.md` 迁移清单（008、009 说明）。

**必测用例**（真实 PG 18，直连 SQL）：
- `tests/Operation.IntegrationTests/Security/BepDefinitionImmutabilityTests.cs`：
  - 发布 BEP 后直接 `UPDATE content` / `content_hash` / `version` / `bep_id` / `created_by` / `published_at` → 均报错；`UPDATE status='deprecated'` 成功；deprecated 后再 `UPDATE content` → 报错；`DELETE` published/deprecated → 报错；draft 行 `UPDATE content` 成功。
- `tests/Workflow.IntegrationTests/Security/WorkflowDefinitionImmutabilityTests.cs`：同上矩阵（`workflow.definition`）。
- 既有 BEP / Workflow 发布与运行测试零回归。

**验收**：`dotnet build` 0/0；新增不可变测试通过；`Operation.IntegrationTests`、`Workflow.IntegrationTests` 零回归；迁移 009 可重复执行。

---

### BC-FIX-006 — 组件扩展体系边界（P2）

**现状问题**：组件注册表是浏览器进程内 `Map`，仅支持内置组件；`manifest-helpers.ts` 的 `deterministicPackageHash` 是确定性伪哈希、`signature` 是演示固定值，容易被误当作真实完整性/签名校验。

**实现要求**：
1. `registry.ts`：
   - `ComponentRegistryEntry` 增加 `source: 'builtin' | 'verified_package'`（不再支持 `external`）与 `integrity: 'builtin-allowlist' | 'verified-package'`；
   - 新增 `registerComponentPackage(pkg: ComponentPackageDescriptor, verifier?: ComponentPackageVerifier): ValidationResult`：
     - `source: 'builtin'`：仅允许内置白名单（`builtins.ts` 导出的内置 component_id 集合）且 manifest 的 `author.organization === 'form9'` 与 `package_hash` 匹配内置期望值，否则 `COMPONENT_PACKAGE_UNVERIFIED`；
     - `source: 'verified_package'`：必须提供 `verifier`（`ComponentPackageVerifier { verify(pkg): boolean }`），缺省或无 verifier 一律拒绝 `COMPONENT_PACKAGE_UNVERIFIED`；verifier 返回 false 拒绝 `COMPONENT_PACKAGE_SIGNATURE_INVALID`；
     - `source: 'external'` 或未知：一律拒绝 `EXTERNAL_COMPONENT_NOT_ALLOWED`，绝不动态执行远程/未审核组件代码。
   - 保留 `registerComponent(manifest, component)` 作为内置注册兼容入口，但内部必须走 builtin 白名单校验（非内置 id → 拒绝）。
   - `resolveComponent` 保持 fail-closed：未知/ABI 不匹配/未通过校验的组件一律拒绝渲染。
2. `manifest-helpers.ts`：把 `deterministicPackageHash` 语义正名为“内置组件确定性摘要（非密码学哈希）”（可保留导出名以兼容测试，但注释/文档必须明确非安全机制）；`createBuiltinManifest` 生成的 `signature.key_id` 固定 `form9-builtin`，并在文档声明内置组件完整性由白名单保证，`signature` 字段不对内置组件做密码学验证。
3. `docs/architecture/component-extension-boundary.md`（新增）：三层职责表（Component Contract / Component Package / Component Runtime）、v1 策略（仅内置 + 白名单校验；受审核组件包为后续阶段；禁止服务端上传任意 Vue/JS 并在浏览器执行；UI Definition 只作数据，不执行代码）、诊断码清单。
4. 不改 `definitions/schemas/**`（Manifest Schema 冻结）。

**必测用例**（新增 `src/frontend/tests/c8-component-extension-boundary.test.ts`）：
- 内置组件注册与解析正常；ABI 不匹配拒绝（沿用）。
- `registerComponent` 传入非内置 component_id → 拒绝，注册表不变。
- `registerComponentPackage`：external → `EXTERNAL_COMPONENT_NOT_ALLOWED`；verified_package 无 verifier → `COMPONENT_PACKAGE_UNVERIFIED`；verifier 返回 false → `COMPONENT_PACKAGE_SIGNATURE_INVALID`；verifier 返回 true 且 ABI 兼容 → 注册并可解析；ABI 不兼容 → 拒绝。
- builtin 包 `author.organization` 非 `form9` 或 `package_hash` 不匹配 → `COMPONENT_PACKAGE_UNVERIFIED`。
- `network_access.allowed=true` 仍被拒绝（既有）。
- 既有 35 个前端测试文件零回归。

**验收**：`npm --prefix src/frontend run typecheck && lint && test && build` 全通过。

---

### BC-FIX-007 — 自动化 CI 门禁（P2）

**现状问题**：仓库无 `.github/workflows`；验收报告为人工执行；无持续构建/测试/安全回归门禁。

**实现要求**：
1. 新增 `.github/workflows/ci.yml`：
   - 触发：`push`（`master`、`main`）、`pull_request`（`master`、`main`）、`workflow_dispatch`；
   - 顶层 `permissions: contents: read`、`concurrency` 按 ref 取消进行中任务、job `timeout-minutes`；
   - `backend` job（ubuntu-latest）：
     - `services.postgres`: `image: postgres:18`，env `POSTGRES_PASSWORD: postgres`、`POSTGRES_DB: postgres`，端口 `5432:5432`，`options` 带 `pg_isready` 健康检查；
     - `actions/checkout@v4`、`actions/setup-dotnet@v4`（`global-json-file: global.json`，回退 `dotnet-version: 11.0.x`）、NuGet 缓存；
     - `dotnet build LowCodePlatform.sln --no-incremental -v q`；
     - 后端测试按测试工程**串行**执行（遍历 `tests/*/*.csproj` 逐个 `dotnet test --no-build --logger trx --results-directory TestResults/<project>`，任一失败即 job 失败），env `PG_TEST_CONNECTION_STRING=Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres`、`DOTNET_CLI_TELEMETRY_OPTOUT=1`；上传 TestResults 工件（`if: always()`）。
       - 原因：实测并行跑全量时，多个集成测试工程同时创建/删除临时库，会导致 `Definition/BusinessData/Workflow.IntegrationTests` 偶发 `DisposeAsync` 删库失败（单工程运行全部通过）；串行执行是稳定的门禁方式。
     - 架构边界与安全回归测试（`ArchitectureBoundaryTests`、`Security` 命名空间下 BC-FIX 新增测试）随全量测试执行；可在 job 内增加一个显式 `--filter` 步骤打印门禁摘要（可选，避免重复执行则不加）。
   - `frontend` job（ubuntu-latest）：`actions/setup-node@v4`（node 22，npm cache 指向 `src/frontend/package-lock.json`）；`npm ci --prefix src/frontend`；依次 `typecheck`、`lint`、`test`、`build`。
   - `merge-gate` job：`needs: [backend, frontend]`、`if: always()`，两者均为 success 才通过，作为分支保护必选检查。
2. `docs/ci-gates.md`（新增）：门禁清单、分支保护建议（master 要求 `merge-gate` 通过）、本地等价命令、已知限制（真实浏览器 E2E 尚未接入，见 C 验收报告；接入后新增 `e2e` job）。
3. 不添加任何真实密钥；PostgreSQL 服务密码仅为一次性测试容器密码。

**必测用例 / 验证**：
- YAML 语法校验通过（本地 `python -c "import yaml,sys; yaml.safe_load(open('.github/workflows/ci.yml',encoding='utf-8'))"` 或等效）。
- 工作流中引用的命令在本地均可执行：`dotnet build LowCodePlatform.sln --no-incremental -v q`、`npm --prefix src/frontend run typecheck/lint/test/build`。
- `global.json` 存在且 `setup-dotnet` 配置与之匹配；`src/frontend/package-lock.json` 存在。
- 说明：GitHub Actions 真实运行需推送后在仓库 Actions 页面确认；本任务以 YAML 校验 + 命令存在性核验为验收依据，并在 Change Manifest 中注明。

**验收**：`ci.yml` YAML 合法、包含 backend（含 PG 18 集成测试与安全回归）/ frontend（typecheck+lint+test+build）/ merge-gate；文档完整。

---

## 4. 波次与派发

| 波次 | 并行任务 | 说明 |
|---|---|---|
| W1 | `BC-FIX-001`、`BC-FIX-003`、`BC-FIX-006` | 目录互不重叠，可同时开 3 个会话 |
| W2 | `BC-FIX-002`、`BC-FIX-004`、`BC-FIX-005` | 002 依赖 001；004 依赖 003；005 依赖 001（迁移清单） |
| W3 | `BC-FIX-007` | 全部代码合入后配置 CI 门禁 |
| W4 | 主控终审 | 全量构建/测试、diff 审查、安全审计、验收报告、提交推送 |

**派发 Prompt 模板**（替换 `<TASK_FILE>`）：

```text
你是 form9 低代码平台 B/C 阶段整改的受约束开发 Agent。
请严格按任务包 `<TASK_FILE>` 执行：
1. 先读任务包 read_first 列出的文件与 docs/BC-FIX_审查整改任务书.md 对应章节，不要扫描无关文档。
2. 只允许修改 scope.allowed_paths 列出的路径，严禁触碰 scope.forbidden_changes。
3. 严格遵守 docs/BC-FIX_审查整改任务书.md 第 1 节“契约冻结与设计裁决”，不得自行更改作用域、指纹字段、错误码、迁移编号、实例授权规则。
4. 禁止修改 database/migrations/001~007、definitions/schemas/**、已冻结 A1/A2/A3 文件；禁止跳过/删除既有测试。
5. 完成后必须真实运行 verification_commands 并贴出完整结果；集成测试必须直连本机 PostgreSQL 18（PG_TEST_CONNECTION_STRING），禁止 Mock 替代。
6. 按 tasks/change-manifest-template.md 输出 Change Manifest。
```

---

## 5. 主控验收门禁（W4）

1. `git status` 检查：仅允许任务包列出的路径变更；`database/migrations/001~007`、`definitions/schemas/**`（除 Phase 0 已冻结的 `scope` 字段）零改动。
2. `dotnet build LowCodePlatform.sln --no-incremental -v q` → 0 警告 0 错误。
3. `dotnet test LowCodePlatform.sln --no-build`（加载 `PG_TEST_CONNECTION_STRING`，PG 18）→ 0 失败 0 跳过；记录总数与分项目数；`lowcode_test_%` 残留 0。
4. `npm --prefix src/frontend run typecheck && lint && test && build` 全通过。
5. 安全回归核对：P1-01 ~ P1-04、P2-01 的必测用例在测试代码中可定位且真实执行；`ArchitectureBoundaryTests` 无越界引用（Authorization.Application 新增 evaluator 不引入 Npgsql/Query/Infrastructure；Platform.Api 不引用 Npgsql）。
6. 产出 `docs/acceptance/BC-FIX-acceptance-report.md`；更新 `tasks/README.md`（BC-FIX 状态）；更新工作区日志；分任务提交并推送 master。

## 6. 已知取舍（写入验收报告）

- 幂等重放返回的结果未按当前字段策略重新脱敏（输出投影脱敏属后续能力）；本次只保证重放前完成记录范围与写入字段策略校验。
- 外部事件网关 v1 使用平台服务凭据（Admin API key），尚未拆分为按集成方独立凭据/签名；已与业务主体凭据隔离。
- 定时器后台 Worker 默认不启用（与 Outbox 同模式），生产需显式配置 `Workflow:Timers:BackgroundEnabled=true`。
- 实例管理角色名 `bep_admin` / `workflow_admin` / `platform_admin` 为约定角色码，暂无角色管理 API 变更。
- 组件体系 v1 仅支持内置白名单组件；受审核外部组件包的签名校验与分发属后续阶段。
- CI 真实运行需推送后在 GitHub Actions 验证；真实浏览器 Playwright E2E 仍未接入（C 阶段已知限制）。
