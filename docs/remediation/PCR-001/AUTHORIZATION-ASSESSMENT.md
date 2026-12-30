# PCR-001 授权现状评估

## 1. 审核问题来源

- P1-001（`docs/chatgpt-audit-phase-d/08-当前代码审核-D0通过D1未批准.md:49`）：管理接口权限边界不合格。
- P1-005（同文件 `:198`）：计算/派生字段权限传播未闭环，字段用途契约缺失。
- `docs/phase-d-rebuild/risks/D0-OPEN-ISSUES.md:7`：`BLOCKED: SECURITY_BOUNDARY_UNCLEAR`。
- `docs/phase-d-rebuild/protocol-changes/PCR-001-authorization-and-query.md`：建议变更与向量。

## 2. 整改前证据（基于原始代码）

| 位置 | 问题 |
|---|---|
| `Platform.Api/Program.cs`（原 L69） | 仅 `builder.Services.AddAuthorization()`，无 `FallbackPolicy`，无管理策略。 |
| `Platform.Api/Endpoints/DefinitionEndpoints.cs`（原 L32-40、L69-77） | `ListDefinitions`、`GetDefinition`、`ListDefinitionVersions`、`GetDefinitionVersion` 未调用 `RequireAuthorization()`。 |
| `Platform.Api/Endpoints/ApplicationEndpoints.cs`（原 L26-33） | `ListApplications`、`GetApplication` 未要求认证。 |
| `Platform.Api/Auth/AdminIdentity.cs`（原 L19-40） | `RequireOperatorId` 仅从 `HttpContext.Items`/claims 取 GUID，不校验管理角色；普通 `auth.principal` API key 也可通过认证并进入管理端点。 |
| `Platform.Api/Auth/AdminAuthenticationHandler.cs`（原 L75-99、L146-179） | bootstrap Admin key 映射为 `ops_admin` + `IsBootstrapCredential=true`；同时接受数据库 `auth.principal` API key。认证成功不等于管理权限。 |
| `Authorization.Contracts/AuthorizationModels.cs`（原 L96-98） | `FieldPolicyRule` 只有 `Level` 与 `MaskStrategy`，无法表达 Read/Write/Filter/Sort/Aggregate/Export/Compute 用途。 |
| `Query.Application/Validation/QueryValidator.cs`（原 L948-960） | `EnsureFieldReadable` 仅拒绝 Hidden/WriteOnly；可读字段在所有查询用途（projection/filter/sort/group_by/aggregate）均可用。 |
| `Authorization.Application/Services/RecordAuthorizationEvaluator.cs`（原 L160-199） | Operation 写路径只按 Level（Edit/WriteOnly）判断，无 `write` 用途白名单。 |
| `Authorization.*/...PolicyStore.cs` | 字段策略 JSON 无 usages 校验；未知用途无拒绝语义。 |

## 3. 修复后对照

| 缺陷 | 修复 | 验证 |
|---|---|---|
| 管理读接口匿名可访问 | 全部 29 个 `/api/v1/management/**` 路由挂 `PlatformAdmin` 策略；`Program.cs` 设置 `FallbackPolicy = RequireAuthenticatedUser` | `ManagementApiAuthorizationTests.AllManagementRoutes_Anonymous_Return401Unauthorized`（29 路由 401） |
| 已认证 ≠ 管理员 | `PlatformAdminPolicy` 要求 bootstrap 凭据或 `ops_admin`/`platform_admin` 角色；`PlatformAdminAuthorizationResultHandler` 返回 403 `AUTH_ADMIN_PERMISSION_REQUIRED` | `AllManagementRoutes_BusinessPrincipal_Return403AdminPermissionRequired_WithoutSideEffects` |
| 纵深防御缺失 | `AdminIdentity.RequireAdminOperatorId` 校验平台管理员，`RequireOperatorId` 委托；所有调用点均确认位于管理端点 | 同上 + 现有管理 API 回归 |
| 字段用途契约缺失 | `FieldPolicyRule.Usages`（JSON `usages`）+ 7 个用途常量 + `FieldPolicyValidation` | `FieldPolicyRuleTests`、`QueryFieldUsageValidatorTests` |
| 查询用途越权 | `QueryValidator` 在保留 read 检查后叠加 read/filter/sort/aggregate 用途检查；聚合 SQL 编译器第二道防线 | `QueryFieldUsageAuthorizationTests`（真实 PG） |
| 写入用途越权 | `DefaultRecordAuthorizationEvaluator` 对带 `usages` 的规则要求包含 `write` | `FieldUsageAuthorizationTests`、`RecordAuthorizationSecurityTests.I09/I10` |
| 非法策略值 | `PostgresAuthorizationPolicyStore` / `InMemoryAuthorizationPolicyStore` 在保存/加载时抛 `AUTH_POLICY_INVALID`；PDP 对异常策略 fail-closed | `FieldPolicyRuleTests`、`Pdp_InvalidUsageFromStore_FailsClosedIndeterminate` |

## 4. 未改变项（确认）

- 运行期 `/api/v1/runtime/**` 仍要求认证 + `RequireBusinessPrincipalContext`（拒绝 bootstrap key）。
- `WorkflowEndpoints /api/v1/management/workflows/process-due-timers` 保持 bootstrap-only 处理器校验
  （比 `PlatformAdmin` 更严格，维持 `WORKFLOW_FORBIDDEN` 语义）。
- 数据库迁移 001–010 未修改，无新增迁移。
