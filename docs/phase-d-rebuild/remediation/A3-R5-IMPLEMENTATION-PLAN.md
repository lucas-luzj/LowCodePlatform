# A3-R5：部门上下文安全修复与授权协议收尾整改实施计划

**任务编号：** `A3-R5`  
**优先级：** P1（部门成员关系校验与缓存一致性）/ P2（`expected_revision` 强制约束、应用发现优化调查）  
**目标分支：** `fix/d6-s1-e2e-operation`  
**任务书基线提交：** `02f1e280d8edac79c3c8167206356f909c0da4a0`（当前分支 HEAD 为 `1acd913`，仅多 1 行 `.workbuddy-ai/memory/2026-12-31.md` 日志补记，无源码差异）  
**依据：** `A3-RESOURCE-AUTH-SPEC-001` v1.0.0  
**当前阶段：** 阶段 A（只读调查完成，**未经负责人批准，未修改任何源码或测试文件**）  
**关联独立调查计划：** `docs/phase-d-rebuild/remediation/A3-R5-APP-DISCOVER-OPTIMIZATION-PLAN.md`

---

## 1. 问题根因（只读调查证据）

### 1.1 P1：部门成员关系校验绕过与三层不一致

| 位置 | 当前代码行为 | 根因与风险 |
|---|---|---|
| `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultResourceAuthorizationPdp.cs` (L72–83) | `activeDept == Guid.Empty \|\| (principal.DepartmentMemberships.Count > 0 && !principal.DepartmentMemberships.Any(m => m.DepartmentId == activeDept))` | **漏洞核心**：以 `DepartmentMemberships.Count > 0` 作为校验前置条件。当 `ActiveDepartmentId` 有值（非空且非 `Guid.Empty`）但 `DepartmentMemberships` 为空集合时，校验被静默跳过，随后 `exact_department` / `global` 策略均可正常返回 `Permit`。 |
| `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultAuthorizationService.cs` (L99–107) | 缓存入口 `IsCacheEligible` 复制了完全相同的 `principal.DepartmentMemberships.Count > 0 && ...` 条件 | **双重漏洞**：1）空 `DepartmentMemberships` 仍被判定为 `IsCacheEligible == true`，可直接读/写缓存；2）如果存在已缓存的 `Permit`，成员关系变为空后，只要 `ActiveDepartmentId` 与 `EffectiveRoleRevision` 未变，就会绕过 PDP 直接命中旧 `Permit`；3）`IsCacheEligible` 返回 `false` 时只是旁路缓存去调 PDP，而非显式失败关闭并阻断缓存读写（若将来有人直接调用缓存或新增旁路路径存在不一致风险）。 |
| `src/backend/Modules/Authorization/Authorization.Domain/ResourcePolicyEvaluator.cs` (L12–111) | `Evaluate` 未校验 `ActiveDepartmentId` 是否属于 `DepartmentMemberships`；`MatchesDepartmentScope` (L105–107) 仅判断 `activeDept != Guid.Empty && activeDept == policy.DepartmentId!.Value` | **纵深防御缺失**：直接调用 `ResourcePolicyEvaluator.Evaluate` 时，即使 `ActiveDepartmentId` 不在 `DepartmentMemberships` 中（或成员列表为空），仍会命中 `global` 或 `exact_department` 策略返回 `Permit`。 |
| `src/backend/Modules/Authorization/Authorization.Infrastructure/Persistence/PostgresPrincipalDirectory.cs` (L144–150) | 正常路径从 `auth.principal_department` 读取 `is_active` 且在 `[valid_from, valid_to)` 内的成员列表，但当 `memberships.Count == 0 && legacyDepartmentId is { } legacyDepartment` 时存在兼容性回填 `memberships.Add(new DepartmentMembership(legacyDepartment, IsPrimary: true))` | **关联风险记录**（不在本轮擅自改动，需负责人确认）：数据库层若成员表被清空但旧列 `auth.principal.department_id` 未同步清空，目录层会合成一条临时成员记录。 |
| `src/backend/Modules/Authorization/Authorization.Application/Services/InMemoryPrincipalDirectory.cs` (L89–90) | `|| (principal.DepartmentMemberships.Count == 0 && principal.ActiveDepartmentId == requested)` | **关联风险记录**：内存目录存在相同的空成员放行回退；建议在批准后同步核查是否保留或一并收紧。 |

### 1.2 P1 补充：部门成员关系权威来源与缓存版本规则说明

- 经检查 `database/migrations/005_principal_department.sql`、`database/migrations/011_a3_resource_authorization.sql` 与 `AuthorizationModels.cs`：
  - `auth.principal_department` **没有**独立版本号字段（仅含 `principal_id`, `department_id`, `is_primary`, `is_manager`, `is_active`, `valid_from`, `valid_to`, `created_at`）。
  - 权威来源为服务端 `auth.principal_department`（由 `PostgresPrincipalDirectory` 实时按 `is_active` 和 `[valid_from, valid_to)` 过滤后构造 `PrincipalContext.DepartmentMemberships` 与 `ActiveDepartmentId`）。
  - **按任务书 §2.2 约束，本计划不自行引入未经定义的部门成员版本字段，也不修改 `ResourceAuthorizationCacheKey` 结构。**
  - 缓存一致性保障策略：
    1. 在缓存键查询（`_cache.TryGet`）和缓存写入（`_cache.Set`）之前，**无条件**先执行统一的部门上下文校验。
    2. 校验失败立即返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`，**绝不读取旧缓存、绝不写入缓存**，且不得仅依赖 `InvalidatePrincipal` 清理作为安全防线。
    3. 外部成员关系变更触发器仍保留 `IResourceAuthorizationCache.InvalidatePrincipal(principalId)` 作为性能/及时性辅助（如 A3 验收报告 §4.2 所述，当前仓库尚无身份管理写接口）。

### 1.3 P2：`expected_revision` 强制约束缺口

| 文件 | 当前定义 / 行为 | 缺口 |
|---|---|---|
| `src/backend/Modules/Authorization/Authorization.Contracts/ResourceAuthorizationModels.cs` (L111, L125, L135) | `CreateResourcePolicyCommand`、`UpdateResourcePolicyCommand`、`RevokeResourcePolicyCommand` 均为 `long? ExpectedRevision` | 内部调用者可传入 `null` 跳过并发版本校验。 |
| `src/backend/Modules/Authorization/Authorization.Application/Services/ResourcePolicyManagementService.cs` (L81–152) | 未对 `ExpectedRevision` 做非负/非空校验，直接透传给 `_store` | 应用服务层没有独立阻断非法版本参数。 |
| `src/backend/Modules/Authorization/Authorization.Infrastructure/Persistence/PostgresResourcePolicyStore.cs` (L553, L575) | `ExecuteMutationAsync` 接受 `long? expectedRevision`；`if (expectedRevision is { } expected && expected != currentRevision)` | 传入 `null` 时直接跳过乐观锁冲突检查（静默覆盖）。 |
| `src/backend/Modules/Authorization/Authorization.Application/Services/InMemoryResourcePolicyStore.cs` (L282–289) | `EnsureExpectedRevision(long? expectedRevision, long currentRevision)` | 同上，传入 `null` 时跳过版本检查。 |
| `src/backend/Platform.Api/Endpoints/ResourcePolicyEndpoints.cs` (L183–184, L238–239, L281, L299) | HTTP 入口已校验 `request.ExpectedRevision is null \|\| request.ExpectedRevision < 0` 返回 `400 INVALID_REQUEST` | HTTP 契约本身已合规；L299 存在多余空条件 `request?.ExpectedRevision`，改为 `.Value` 即可。 |

**额外发现的校验顺序差异：**
- `PostgresResourcePolicyStore.ExecuteMutationAsync` 先锁应用行、读 `currentRevision`、校验 `expectedRevision != currentRevision`（抛 409），再执行 `UPDATE`/`REVOKE` 查不到记录抛 404。
- `InMemoryResourcePolicyStore` 在 `UpdatePolicyAsync` / `RevokePolicyAsync` 中先查策略是否存在（抛 404），再校验 `expectedRevision`（抛 409）。
- 本计划将在测试中传有效 `currentRevision` 覆盖 404 路径，并说明是否统一 `InMemoryResourcePolicyStore` 与 `PostgresResourcePolicyStore` 的校验顺序（推荐统一为“先验 `expectedRevision < 0` → 再按 PostgreSQL 行为先锁/验 revision 还是先查存在”，不改变现有 HTTP 404/409 对外契约）。

---

## 2. 影响范围

### 2.1 受影响模块与文件

**生产代码（预计修改 7 个文件）：**
1. `src/backend/Modules/Authorization/Authorization.Domain/ResourceAuthorizationRegistry.cs`
   - 新增单一权威纯函数 `ValidateDepartmentContext(PrincipalContext? principal, out string? errorMessage)`：
     - `principal.ActiveDepartmentId is null` → 返回 `true`（允许无活动部门，仅匹配 `global` 策略，`exact_department` 返回 `NotApplicable`）。
     - `activeDept == Guid.Empty` → 返回 `false`。
     - `principal.DepartmentMemberships is null || principal.DepartmentMemberships.Count == 0` → 返回 `false`。
     - `!principal.DepartmentMemberships.Any(m => m is not null && m.DepartmentId == activeDept)` → 返回 `false`。
     - **严禁出现 `Count > 0` 作为是否校验的前置条件。**
   - 说明：`DepartmentMembership` 的 `IsActive` 与 `[ValidFrom, ValidTo)` 由服务端目录层 `PostgresPrincipalDirectory` 权威过滤；本函数不修改 `DepartmentMembership` 契约结构。如负责人要求在纯函数中同时二次核验 `ValidFrom`/`ValidTo`（需显式传入 `DateTimeOffset now`），可在批准时指定，否则保持现有契约签名。
2. `src/backend/Modules/Authorization/Authorization.Domain/ResourcePolicyEvaluator.cs`
   - 在 `Evaluate` 入口（完成 `principal/resource/policies` 非空检查后、匹配策略之前）调用 `ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, out _)`；失败直接返回 `ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonInvalidDepartmentContext, policyRevision)`。
   - `MatchesDepartmentScope` 仍保留 `activeDept != Guid.Empty && activeDept == policy.DepartmentId!.Value` 作为双重防线（且 `global` 策略仅在 `ValidateDepartmentContext` 通过后才允许匹配）。
3. `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultResourceAuthorizationPdp.cs`
   - 将 L72–83 内联校验替换为调用 `ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, out _)`，不满足时走 `FinalizeWithAuditAsync` 返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`。
4. `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultAuthorizationService.cs`
   - 在 `EvaluateResourceAsync` 最前部（任何 `_policyStore.GetPolicyRevisionAsync` / `_cache.TryGet` 之前）对已通过基本主体校验且 `ActiveDepartmentId` 非空的请求执行 `ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, out _)`；不满足时**不查缓存、不写缓存、不调存储**，直接委托 `_pdp.EvaluateAsync`（确保审计记录一致且稳定返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`）。
   - 同时移除 `IsCacheEligible` 中原有的 `Count > 0` 缺陷逻辑，复用 `ResourceAuthorizationRegistry.ValidateDepartmentContext`。
5. `src/backend/Modules/Authorization/Authorization.Contracts/ResourceAuthorizationModels.cs`
   - 将 `CreateResourcePolicyCommand.ExpectedRevision`、`UpdateResourcePolicyCommand.ExpectedRevision`、`RevokeResourcePolicyCommand.ExpectedRevision` 从 `long?` 改为 `long`。
6. `src/backend/Modules/Authorization/Authorization.Application/Services/ResourcePolicyManagementService.cs`
   - 在 `CreatePolicyAsync` / `UpdatePolicyAsync` / `RevokePolicyAsync` 入口校验 `command.ExpectedRevision < 0` → 抛出 `AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.")`。
7. `src/backend/Modules/Authorization/Authorization.Infrastructure/Persistence/PostgresResourcePolicyStore.cs`
   - `ExecuteMutationAsync` 参数 `long? expectedRevision` 改为 `long expectedRevision`。
   - 入口（开启事务前或事务内锁前）校验 `expectedRevision < 0` → 抛 `AuthorizationException.PolicyInvalid(...)`。
   - 移除 `expectedRevision is { } expected` 可空判断，强制执行 `if (expectedRevision != currentRevision) throw AuthorizationException.PolicyConflict(...)`。
8. `src/backend/Modules/Authorization/Authorization.Application/Services/InMemoryResourcePolicyStore.cs`
   - `EnsureExpectedRevision(long? expectedRevision, long currentRevision)` 改为 `EnsureExpectedRevision(long expectedRevision, long currentRevision)`，强制校验 `< 0`（抛 `PolicyInvalid` 422）与 `!= currentRevision`（抛 `PolicyConflict` 409）。
9. `src/backend/Platform.Api/Endpoints/ResourcePolicyEndpoints.cs`
   - 保持 HTTP Request DTO `long? ExpectedRevision` 不变（用于精确区分 JSON 缺失/`null` → `400 INVALID_REQUEST`）。
   - 传入 Command 时使用 `request.ExpectedRevision.Value`（含 L299 移除多余 `?.`）。

**测试代码（预计修改 2–3 个文件）：**
1. `tests/Authorization.UnitTests/Services/DefaultResourceAuthorizationPdpTests.cs`
   - 保留全部现有测试。
   - 修正 `SeedPolicyAsync` 中 `ExpectedRevision: null`（改为先 `GetPolicyRevisionAsync` 传入当前 revision）。
   - 新增 R5-01 ～ R5-10 全部单元测试（涵盖 PDP 直调、`ResourcePolicyEvaluator` 直调、`DefaultAuthorizationService` 预热缓存后变更成员关系/无效部门上下文场景）。
2. `tests/Authorization.UnitTests/Services/ResourcePolicyManagementServiceTests.cs`
   - 保留全部现有测试。
   - 将 `CreateCommand`、`UpdateAndRevoke_MissingPolicy_ThrowPolicyNotFound404`、`CrossApplicationAccess_ReturnsNullOnGetAndThrowsPolicyNotFoundOnMutations` 中 `ExpectedRevision: null` 改为显式有效 revision（如 `0L` 或动态读取当前 revision）。
   - 新增应用服务与 `InMemoryResourcePolicyStore` 负向测试：`ExpectedRevision < 0` 抛 `PolicyInvalid`（422）、`ExpectedRevision != currentRevision` 抛 `PolicyConflict`（409）。
3. `tests/Query.IntegrationTests/Authorization/PostgresResourcePolicyStoreTests.cs`
   - 保留全部现有真实 PostgreSQL 测试。
   - 新增真实 PostgreSQL 集成测试：
     - R5-03/04/05/06/09/10 相关场景（特别是从真实 `auth.principal_department` 停用/过期成员关系后重新加载主体并授权，以及构造 `ActiveDepartmentId` 有值但 `DepartmentMemberships=[]` 调用 PDP / `DefaultAuthorizationService` 必须返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`）。
     - P2 `PostgresResourcePolicyStore` 负向测试：`ExpectedRevision = -1` 在 `Create` / `Update` / `Revoke` 均抛 `AuthorizationException`（`PolicyInvalid`，422），不递增 revision、不写审计事件。

**明确不在本次修改范围内的文件：**
- `ResourceAuthorizationRegistry` 的资源类型（`application`、`page`）与 Action 注册表。
- Deny Overrides 算法与无 Priority 语义。
- Entity 既有授权模型（`auth.access_policy`、`RecordScope`、`FieldPolicyRule`、`IFieldAccessEvaluator`、`DefaultAuthorizationPdp`）。
- 任何 API 路由、HTTP 状态码与错误码契约。
- `definitions/schemas/authorization/*.schema.json` 及已冻结协议。
- `ApplicationEndpoints.DiscoverRuntimeApplicationsAsync`（仅提交独立调查计划，不编码重构）。
- 无关 UI / Query / Operation / Workflow 业务逻辑。

---

## 3. 兼容性分析

1. **HTTP API 契约完全向后兼容**：
   - `ResourcePolicyEndpoints` 的请求 DTO 仍保持 `long? ExpectedRevision`，JSON 缺失、`null`、负数仍返回 `400 INVALID_REQUEST`；版本不匹配仍返回 `409 POLICY_CONFLICT`。
   - 错误码、响应结构、路由均无变化。
2. **内部 C# Command 契约收紧（有意的破坏性内部变更）**：
   - `CreateResourcePolicyCommand` / `UpdateResourcePolicyCommand` / `RevokeResourcePolicyCommand` 的 `ExpectedRevision` 从 `long?` 改为 `long`。
   - 全仓 Grep 已确认调用方仅 `ResourcePolicyEndpoints.cs` 与 4 个测试文件（`PostgresResourcePolicyStoreTests.cs`、`UiDefinitionApiTests.cs`、`ResourcePolicyManagementServiceTests.cs`、`DefaultResourceAuthorizationPdpTests.cs`），无外部消费方；项目本身无历史兼容性包袱。
3. **正常业务主体行为无回退**：
   - 经 `PostgresPrincipalDirectory` 正常解析出的带部门主体，其 `DepartmentMemberships` 必包含 `ActiveDepartmentId`；无部门主体其 `ActiveDepartmentId` 为 `null`（走 `global` 匹配，`exact_department` 返回 `NotApplicable`）。
   - 仅当调用方传入伪造/失配/空成员列表却携带非空 `ActiveDepartmentId` 时，从“误放行”修正为“失败关闭 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`”。
4. **既有 `EntityAccessPolicy` 与 Query/Operation/Workflow 零影响**：
   - 不改动 `PrincipalContext`、`DepartmentMembership`、`IAuthorizationPdp`、`RecordScopeAst`、`IFieldAccessEvaluator`。

---

## 4. 测试方案

### 4.1 R5-01 ～ R5-10 必测矩阵

| 编号 | 场景 | 覆盖层级 | 预期结果 |
|---|---|---|---|
| R5-01 | `ActiveDepartmentId` 为空，`global` Permit | 单元测试（PDP + Evaluator + Service） | `Permit` |
| R5-02 | `ActiveDepartmentId` 为空，`exact_department` Permit | 单元测试（PDP + Evaluator + Service） | `NotApplicable` |
| R5-03 | `ActiveDepartmentId` 有值，成员列表为空 | 单元测试（PDP + Evaluator + Service）+ PG 集成测试 | `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`，不得 Permit，不查/不写缓存 |
| R5-04 | `ActiveDepartmentId` 不在成员列表中 | 单元测试（PDP + Evaluator + Service）+ PG 集成测试 | `Indeterminate(INVALID_DEPARTMENT_CONTEXT)` |
| R5-05 | `ActiveDepartmentId` 在有效成员列表中 | 单元测试 + PG 集成测试（`auth.principal_department`） | 正常匹配 |
| R5-06 | 部门成员关系失效后再次授权（含 PG `is_active=false` / 过期） | 单元测试 + PG 集成测试 | 不得继续 `Permit`（目录重查拒绝 403 或空成员上下文返回 `Indeterminate`） |
| R5-07 | 已缓存 `Permit`，成员关系变为空 | 单元测试（`DefaultAuthorizationService` + `ResourceAuthorizationCache`） | 不得命中旧 `Permit`，返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`，且旧缓存未被返回 |
| R5-08 | 部门上下文无效且缓存中存在旧决策（含 `Permit`/`Deny`） | 单元测试（预置缓存键 + 无效 `DepartmentMemberships`） | 必须失败关闭，返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)` |
| R5-09 | 部门 A 策略与部门 B 当前上下文 | 单元测试 + PG 集成测试 | 不得 `Permit`（返回 `NotApplicable`） |
| R5-10 | `global` 策略在有效部门上下文下 | 单元测试 + PG 集成测试 | 正常匹配（`Permit`） |

### 4.2 P2 `expected_revision` 必测项

1. `ResourcePolicyManagementService`：`Create` / `Update` / `Revoke` 传入 `ExpectedRevision = -1` 抛出 `PolicyInvalid`（422），不调用存储写入。
2. `InMemoryResourcePolicyStore`：`ExpectedRevision = -1` 抛 `PolicyInvalid`（422）；版本不匹配抛 `PolicyConflict`（409）。
3. `PostgresResourcePolicyStore`（真实 PG）：`Create` / `Update` / `Revoke` 传入 `ExpectedRevision = -1` 抛 `PolicyInvalid`（422），`revision` 不变、无 `auth.audit_event` 新增；保留既有 409/并发串行测试。
4. `ResourcePolicyApiTests`（真实 PG + HTTP）：保留现有 400（缺失/负数）与 409（版本冲突）测试全部通过。

### 4.3 阶段 C 全量验证清单

- `dotnet build LowCodePlatform.sln -v q --nologo`（0 警告 0 错误）
- `Authorization.UnitTests`
- `Protocol.ContractTests`
- `Query.IntegrationTests`（含 `PostgresResourcePolicyStoreTests`）
- `Ui.IntegrationTests`（含 `ResourcePolicyApiTests`、`UiDefinitionApiTests`）
- 全部 14 个后端测试工程串行执行（防 PG 连接耗尽）
- 前端 `typecheck` / `lint` / `vitest`
- Playwright 真实浏览器 E2E（`node e2e/scripts/run-e2e.mjs`）
- `scripts/check-clean-baseline.ps1`

---

## 5. 风险分析与待负责人确认项

| 风险 / 决策点 | 说明 | 建议 |
|---|---|---|
| **R1：成员关系校验是否叠加 `ValidFrom`/`ValidTo` 二次校验？** | 当前 `PostgresPrincipalDirectory` SQL 已过滤有效期与 `is_active`。直接构造 `PrincipalContext` 的测试或内部代码可能传入已过期 `DepartmentMembership`。 | 阶段 B 默认只做非空+包含校验（不修改 `DepartmentMembership` 契约，避免引入时钟依赖）；如负责人要求纯函数同时校验 `ValidFrom`/`ValidTo`，请批准时明确。 |
| **R2：`PostgresPrincipalDirectory` L146–150 与 `InMemoryPrincipalDirectory` L89–90 的空成员回退** | 若 `auth.principal_department` 被清空但旧列 `auth.principal.department_id` 未清空，目录层仍会合成成员关系。 | 本轮**不改动** `PostgresPrincipalDirectory` 以避免影响未迁移旧测试；提请负责人决定是否在后续独立项中清理 legacy 回退。 |
| **R3：`ResourcePolicyManagementService` 的 `ExpectedRevision < 0` 错误码** | HTTP 层已拦 `400 INVALID_REQUEST`，应用服务/存储层无 `INVALID_REQUEST` 工厂方法，现有均为 `AuthorizationException.PolicyInvalid`（422）。 | 使用既有 `AuthorizationException.PolicyInvalid`，不新增未经批准的错误码。 |
| **R4：R5-07 / R5-08 缓存中存在旧决策时的行为** | 在 `DefaultAuthorizationService` 入口拦截后直接调 PDP，返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)` 且不读/不写缓存；是否需要顺便调用 `_cache.InvalidatePrincipal(principal.PrincipalId)`？ | 不建议在每次无效请求时做全用户缓存驱逐（存在 DoS 抖动风险），保持只拦截不读不写；若负责人要求立即驱逐，请批准时明确。 |
| **R5：`ApplicationEndpoints.DiscoverRuntimeApplicationsAsync` 审计事件名偏差** | 见独立调查文档 §3：`application.discover` Permit 当前被 `ResolveAuditEventName` 记为 `ApplicationAccessGranted`。 | 本轮仅在优化调查文档中记录，未获批准前不改审计事件名。 |
| **R6：合并门禁限制** | 本机无 `gh` CLI，远程 GitHub Actions 结果需在网页端确认；阶段 D 必须由**未参与实施的独立 Agent** 审查后才能评估 merge readiness。 | 严格按流程执行。 |

---

## 6. 实施与审批状态

- **阶段 A（当前）：** 已完成只读调查，本计划与 `A3-R5-APP-DISCOVER-OPTIMIZATION-PLAN.md` 待负责人审阅批准。
- **阶段 B–D：** 未启动。收到负责人明确批准后再进入编码实施。

---

## 7. 负责人补充裁决与实施基线更新（2026-12-31）

本节为后续批准的补充裁决，**优先于 §1、§2、§5 中与本节冲突的早期调查建议**。不得继续按早期“待确认”文字实施。

### 7.1 部门上下文统一校验

- 唯一规则入口：`ResourceAuthorizationRegistry.ValidateDepartmentContext(PrincipalContext? principal, DateTimeOffset nowUtc, out string? errorMessage)`。
- `ActiveDepartmentId == null`：上下文合法；该主体不能匹配 `exact_department` 策略。
- `ActiveDepartmentId == Guid.Empty`：无效。
- 非空活动部门必须在 `DepartmentMemberships` 中存在匹配成员，且 `ValidFrom == null || ValidFrom <= nowUtc`、`ValidTo == null || ValidTo > nowUtc`。
- PDP、`ResourcePolicyEvaluator`、`DefaultAuthorizationService` 缓存入口复用该规则；任何无效上下文均返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`。
- 缓存入口必须在 revision 查询、缓存读取和缓存写入前验证。无效请求委托 PDP 走审计路径；不得读取或写入缓存，不得以 `InvalidatePrincipal` 代替安全校验。

### 7.2 部门目录权威来源

- PostgreSQL 目录不再从 `auth.principal.department_id` 合成成员关系；只信任经过 `is_active` 与有效期过滤的 `auth.principal_department` 记录。
- InMemory 目录删除空成员列表时按旧 `ActiveDepartmentId` 放行的回退，并按同一有效期规则过滤成员。
- Migration 005 的历史数据回填和同步触发器保留；本次只移除运行时 fallback，不删除迁移历史。

### 7.3 ExpectedRevision 强制约束

- 三个内部 Command 的 `ExpectedRevision` 均为非空 `long`；Store 不接受 null 以绕过并发控制。
- Create、Update、Revoke 的负数版本在应用服务与 Store 边界均拒绝，返回既有 `PolicyInvalid`（422）；版本不匹配返回 `PolicyConflict`（409）。
- HTTP DTO 继续使用 `long?`，缺失/null/负数保持 HTTP 400 `INVALID_REQUEST`；不改变现有 HTTP 路由和响应结构。

### 7.4 明确排除项

- `application.discover` 的 N+1、分页、批量查询和审计事件命名/粒度仍属于独立调查，不在本轮实施。
- 不新增部门成员版本字段；不修改 A3 冻结协议、Entity 授权体系或其他模块；不删除现有测试。

### 7.5 当前实现与验证状态

- 实施分支：`fix/a3-r5-department-context`。
- Draft PR：`#2`，目标分支 `fix/d6-s1-e2e-operation`；未合并。
- 已补充部门上下文、目录回退、缓存重用、ExpectedRevision 的单元及 PostgreSQL 集成测试。
- **测试尚未获得远程 CI 结果，当前不能标记通过或 READY_FOR_MERGE。** 仓库 `.github/workflows/ci.yml` 的自动触发目标仅为 `main/master`，本 PR 的目标分支不在触发范围。需要在 GitHub Actions 页面通过 `workflow_dispatch` 选择分支 `fix/a3-r5-department-context` 执行 CI，或由负责人另行批准调整 CI 触发范围。
- 在全量 CI（含真实 PostgreSQL、全部后端测试、前端、E2E）通过且独立审查完成前，保持 Draft，不合并。
