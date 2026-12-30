# PCR-001 实施计划：管理权限与字段用途授权整改

状态：Gate R0 已批准（主控批准本计划后实施）。

## 1. 任务理解与范围

依据 `docs/chatgpt-audit-phase-d/09-PhaseD重建前置条件整改任务书.md` 第三章、
`10-Agent专属整改执行指令.md` Agent A3 部分、`docs/phase-d-rebuild/protocol-changes/PCR-001-authorization-and-query.md`
以及审核问题 P1-001（管理接口权限边界）与 P1-005（字段用途/派生权限契约缺口）：

- 管理 API 默认拒绝，且“已认证”不再等于“管理权限”。
- 明确平台管理员/运维主体、普通业务主体、服务（bootstrap）主体边界。
- 扩展 A3 字段策略契约，支持 Read/Write/Filter/Sort/Aggregate/Export/Compute 用途白名单。
- BQM 查询授权与 Operation 写路径执行字段用途检查，拒绝时返回明确 403 语义且不泄露记录数据。
- 仅修改 Platform.Api、Authorization（A3）、Query 授权执行点及其测试；不改 Operation/Definition/BusinessData/Workflow
  内部实现（Operation 写路径仅使用 A3 提供的 `FieldPolicyRule.Usages` 既有评估入口，不新增跨层依赖）。
- 不新增数据库迁移：`field_policies_json` 为 JSONB，新增 `usages` 字段向后兼容。

## 2. 现有实现调查结论（证据见 AUTHORIZATION-ASSESSMENT.md）

- `Program.cs` 仅 `AddAuthorization()`，无全局 FallbackPolicy。
- `DefinitionEndpoints` 8 个路由中 4 个读接口未挂 `RequireAuthorization`；`ApplicationEndpoints` 读接口同样缺失。
- 认证处理器同时接受 bootstrap Admin key（`ops_admin` + `IsBootstrapCredential`）与 `auth.principal` API key；
  `AdminIdentity.RequireOperatorId` 只取主体 ID，不校验管理角色。
- `FieldPolicyRule` 仅有 `Level` 与 `MaskStrategy`，无用途维度；`QueryValidator.EnsureFieldReadable` 仅校验
  Hidden/WriteOnly；Operation 写路径 `DefaultRecordAuthorizationEvaluator` 仅按 Level 判断写权限。
- `PostgresAuthorizationPolicyStore` / `InMemoryAuthorizationPolicyStore` 以 JSON/对象存储字段策略。

## 3. 修改文件列表

### 3.1 源码

- `src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationModels.cs`
  - `FieldPolicyRule` 增加可选 `usages`（JSON 属性 `usages`，`IReadOnlyList<string>?`，默认 null）。
- `src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationContractConstants.cs`
  - 新增 `PlatformAdminRole = "platform_admin"`、`FieldUsageRead/Write/Filter/Sort/Aggregate/Export/Compute`
    与 `AllFieldUsages`。
- `src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationErrorCodes.cs`
  - 新增 `AdminPermissionRequired = "AUTH_ADMIN_PERMISSION_REQUIRED"`。
- `src/backend/Modules/Authorization/Authorization.Contracts/FieldPolicyValidation.cs`（新增）
  - 统一校验字段策略（Level 合法、usages 非空且属于 `AllFieldUsages`），非法抛
    `AuthorizationException.PolicyInvalid`（`AUTH_POLICY_INVALID`）。
- `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultAuthorizationPdp.cs`
  - 复用校验；合并多角色字段策略时保留/求交 usages 白名单（null 视为不受限）。
- `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultRecordAuthorizationEvaluator.cs`
  - 字段写检查叠加 `write` 用途白名单（Level 仍须 Edit/WriteOnly）。
- `src/backend/Modules/Authorization/Authorization.Application/Services/InMemoryAuthorizationPolicyStore.cs`
  - 保存时校验字段策略。
- `src/backend/Modules/Authorization/Authorization.Infrastructure/Persistence/PostgresAuthorizationPolicyStore.cs`
  - 保存/加载时校验字段策略；JSON 往返 `usages`。
- `src/backend/Modules/Query/Query.Contracts/QueryErrorCodes.cs`
  - 新增 `QueryFieldUsageForbidden = "QUERY_FIELD_USAGE_FORBIDDEN"`。
- `src/backend/Modules/Query/Query.Application/Validation/QueryValidator.cs`
  - 保留 `EnsureFieldReadable`；在 projection/group_by 叠加 `read`，filter（含 relationship filter）叠加 `filter`，
    sort 叠加 `sort`，aggregates 叠加 `aggregate` 用途校验。
- `src/backend/Modules/Query/Query.Application/Aggregation/AggregateFieldSql.cs`、
  `AggregateSqlCompiler.cs`、`AggregateFilterSqlCompiler.cs`
  - 第二道防线复用相同的 usage 校验。
- `src/backend/Platform.Api/Auth/PlatformAdminPolicy.cs`（新增）
  - 策略名 `PlatformAdmin`：已认证且（`credential_kind=bootstrap` / `PrincipalContext.IsBootstrapCredential`
    / 角色 `ops_admin` 或 `platform_admin`）。
  - `PlatformAdminAuthorizationResultHandler`：403 输出 `AUTH_ADMIN_PERMISSION_REQUIRED` JSON 信封；
    未认证仍走 401 challenge。
- `src/backend/Platform.Api/Auth/AdminIdentity.cs`
  - 新增 `RequireAdminOperatorId`，旧 `RequireOperatorId` 委托之；非管理员抛
    `AuthorizationException.Forbidden(AdminPermissionRequired)`。
- `src/backend/Platform.Api/Program.cs`
  - `AddAuthorization`：注册 `PlatformAdmin` 策略 + `FallbackPolicy = RequireAuthenticatedUser`；
    注册授权结果处理器；`/health` 与 `/openapi/v1.json` 显式 `AllowAnonymous()`。
- 管理端点统一挂 `PlatformAdmin` 策略：
  `DefinitionEndpoints`（8）、`ApplicationEndpoints`（3）、`PackageImportEndpoints`（1）、
  `UiDefinitionEndpoints`（5）、`OperationEndpoints` 管理组（3）、`BepEndpoints` 管理组（3）、
  `WorkflowEndpoints` 管理组（3，保留 `process-due-timers` 的 bootstrap-only 处理器校验）、
  `OperationAuditEndpoints`（1）、`OperationOutboxEndpoints`（2）。
- 运行期 `/api/v1/runtime/**` 保持既有“认证 + 业务主体检查”语义不变。

### 3.2 测试

- `tests/Authorization.UnitTests/Contracts/FieldPolicyRuleTests.cs`（新增）：usages 序列化往返、旧 JSON → null、
  非法 usage 拒绝（`AUTH_POLICY_INVALID`）、InMemory store 拒绝非法策略。
- `tests/Authorization.UnitTests/Services/FieldUsageAuthorizationTests.cs`（新增）：PDP 合并 usages（保留/求交/旧策略不变）、
  写路径 usage 白名单允许/拒绝。
- `tests/Query.UnitTests/Validation/QueryFieldUsageValidatorTests.cs`（新增）：projection/filter/group_by/sort/aggregate
  用途校验与 legacy 兼容。
- `tests/Query.IntegrationTests/Security/QueryFieldUsageAuthorizationTests.cs`（新增，真实 PG）：
  - `usages:["read"]`：projection 允许；filter/sort/aggregate 均 403 `QUERY_FIELD_USAGE_FORBIDDEN`；
  - `usages:["read","filter","sort"]`：filter/sort 允许、aggregate 拒绝；
  - 关系 filter 的用途拒绝；
  - 无 usages 旧策略行为不变；Hidden/Masked 行为不变。
- `tests/Operation.IntegrationTests/Security/RecordAuthorizationSecurityTests.cs`（新增用例，真实 PG）：
  - Level=Edit 但 `usages:["read"]` 写入被拒 403 `OPERATION_FIELD_FORBIDDEN`；
  - Level=Edit 且 `usages:["write"]` 写入成功。
- `tests/Definition.IntegrationTests/Api/ManagementApiAuthorizationTests.cs`（新增，真实 PG + WebApplicationFactory）：
  - 全部 29 个管理路由匿名 → 401 `UNAUTHORIZED`；
  - 真实 `auth.principal`（非管理角色 `sales_user`）+ API key 访问全部管理路由 → 403 `AUTH_ADMIN_PERMISSION_REQUIRED`
    且无副作用（定义/应用未创建）；
  - bootstrap admin key 仍可用；`platform_admin`/`ops_admin` 角色主体允许；
  - FallbackPolicy 配置断言（`RequireAuthenticatedUser`）与匿名 401 回归。
- 更新既有测试中编码旧不安全行为的用例：
  - `ManagementApiApplicationTests` / `ManagementApiDefinitionTests` / `ManagementApiVersionAndLifecycleTests` /
    `PackageImportIntegrationTests` 中管理读接口 `authenticated: false` → 携带 bootstrap 管理凭据；
  - `Operation.IntegrationTests/Audit/AuditQueryAndMaskingTests.cs` 中业务主体 `OperatorApiKey` 访问管理审计接口
    → 改为 bootstrap 管理凭据。

## 4. 依赖的正式契约

- `Authorization.Contracts`：`FieldPolicyRule`、`EntityAccessPolicy`、`AuthorizationDecision.FieldPolicies`、
  `AuthorizationException`、`AuthorizationContractConstants`、`AuthorizationErrorCodes`。
- `Query.Contracts`：`QueryErrorCodes`。
- `Platform.Api` 认证：`PrincipalContext`、`AdminAuthenticationHandler`（服务端解析主体与角色）。
- 复用既有 `IAuthorizationPdp` / `IAuthorizationPolicyStore` / `IRecordAuthorizationEvaluator`，不建立第二套授权实现。

## 5. 契约变更

- 增量字段：`FieldPolicyRule.usages`（可选，旧 JSON 兼容）。
- 新错误码：`AUTH_ADMIN_PERMISSION_REQUIRED`、`QUERY_FIELD_USAGE_FORBIDDEN`。
- 不修改已冻结的查询请求 JSON Schema 与 `operation-definition.schema.json`。
- 详见 `PROTOCOL-CHANGES.md`。

## 6. 数据库迁移

无。`auth.access_policy.field_policies_json` 为 JSONB，usages 随既有 JSON 文档存取；001–010 迁移历史不变。

## 7. 安全影响

- 管理面由“任意已认证主体可访问”收紧为“平台管理员/运维主体/bootstrap 凭据可访问”，普通业务主体 403。
- 未挂策略的管理路由（原读接口）不再匿名可读；`/health`、`/openapi/v1.json` 保持匿名。
- 字段策略可在 Level 之上叠加用途白名单；旧策略（无 usages）语义完全不变。
- 拒绝消息仅包含字段 ID/用途/上下文，不含记录值；查询在 SQL 执行前拒绝。

## 8. 测试计划与命令

```bash
dotnet build LowCodePlatform.sln -v q --nologo
dotnet test tests/Authorization.UnitTests --no-build
dotnet test tests/Query.UnitTests --no-build
dotnet test tests/Query.IntegrationTests --no-build --filter "FullyQualifiedName~QueryFieldUsageAuthorizationTests|FullyQualifiedName~SalesScenarioAcceptanceTests|FullyQualifiedName~QueryApiTests|FullyQualifiedName~PostgresAuthorizationPolicyStoreTests"
dotnet test tests/Definition.IntegrationTests --no-build --filter "FullyQualifiedName~Api|FullyQualifiedName~Import"
dotnet test tests/Operation.IntegrationTests --no-build --filter "FullyQualifiedName~RecordAuthorizationSecurityTests|FullyQualifiedName~AuditQueryAndMaskingTests"
```

## 9. 兼容性与风险

- 旧 `FieldPolicyRule` JSON（仅 level/mask_strategy）反序列化为 `usages == null`，行为不变。
- 既有依赖匿名访问管理读接口的测试更新为携带 bootstrap 管理凭据（修复而非弱化）。
- `WorkflowEndpoints.process-due-timers` 继续使用 bootstrap-only 处理器校验（比 `PlatformAdmin` 更严格），
  以保持既有 403 `WORKFLOW_FORBIDDEN` 错误语义。
- 未纳入本工作包：计算字段依赖解析/传播（需要 Definition 计算字段元数据与 BQM 编译链协作，任务书 3.6 与
  PCR-004 关联，留待后续/主控裁决）、导出接口与 Compute 用途执行点（当前仓库无导出端点/计算表达式引擎）、
  Policy 管理 REST API（当前无管理 API 写策略入口，校验落在 store 层）。

## 10. 验收标准映射

见 `ACCEPTANCE-REPORT.md`（逐条对照任务书 3.9）。
