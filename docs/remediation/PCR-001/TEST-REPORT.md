# PCR-001 测试报告

环境：Windows 11 + Git Bash，.NET SDK 11（目标框架 net10.0），PostgreSQL 18（`PG_TEST_CONNECTION_STRING` 已设置），
所有集成测试使用临时真实数据库与真实 HTTP/WebApplicationFactory/授权链路，无 Mock 替代。

## 1. 构建

命令：`dotnet build LowCodePlatform.sln -v q --nologo`

结果：`已成功生成。 0 个警告 0 个错误`（最终全量构建）。

## 2. 单元测试

| 命令 | 结果 |
|---|---|
| `dotnet test tests/Authorization.UnitTests --no-build -v q --nologo` | 通过 194，失败 0，跳过 0 |
| `dotnet test tests/Query.UnitTests --no-build -v q --nologo` | 通过 229，失败 0，跳过 0 |

新增关键用例：

- `FieldPolicyRuleTests`：`usages` 序列化/反序列化往返、旧 JSON（无 usages）→ null、无 usages 时省略属性、
  7 个合法用途、非法/空/null usage → `AUTH_POLICY_INVALID`、InMemory store 拒绝非法策略与 usages 往返。
- `FieldUsageAuthorizationTests`：PDP 旧策略保持 null、单策略 usages 保留、多角色白名单求交、null 规则不限制、
  WriteOnly 保留 usages、非法 usage fail-closed Indeterminate；写路径 Edit/WriteOnly 缺少 `write` 拒绝、
  含 `write` 允许、旧规则允许、Read+`write` 仍按 Level 拒绝。
- `QueryFieldUsageValidatorTests`：projection/filter/sort/group_by/aggregate 用途检查、旧策略允许、
  Hidden 优先 `QUERY_FIELD_FORBIDDEN`、关系 filter 用途拒绝。

## 3. 集成测试（真实 PostgreSQL）

| 命令 | 结果 |
|---|---|
| `dotnet test tests/Query.IntegrationTests --no-build -v q --nologo --filter "FullyQualifiedName~QueryFieldUsageAuthorizationTests"` | 通过 5，失败 0 |
| `dotnet test tests/Query.IntegrationTests --no-build -v q --nologo --filter "FullyQualifiedName~QueryApiTests\|FullyQualifiedName~SalesScenarioAcceptanceTests\|FullyQualifiedName~PostgresAuthorizationPolicyStoreTests\|FullyQualifiedName~QuerySecurityAcceptanceTests"` | 通过 26，失败 0 |
| `dotnet test tests/Definition.IntegrationTests --no-build -v q --nologo --filter "FullyQualifiedName~Api\|FullyQualifiedName~Import"` | 通过 51，失败 0（含新增 `ManagementApiAuthorizationTests` 4 个） |
| `dotnet test tests/Operation.IntegrationTests --no-build -v q --nologo --filter "FullyQualifiedName~RecordAuthorizationSecurityTests\|FullyQualifiedName~AuditQueryAndMaskingTests"` | 通过 16，失败 0（含新增 I09/I10） |
| `dotnet test tests/Workflow.IntegrationTests --no-build -v q --nologo --filter "FullyQualifiedName~SystemSchedulingBoundaryTests"` | 通过 4，失败 0 |
| `dotnet test tests/Ui.IntegrationTests --no-build -v q --nologo` | 通过 14，失败 0 |
| `dotnet test tests/BusinessData.IntegrationTests --no-build -v q --nologo --filter "FullyQualifiedName~Api"` | 通过 18，失败 0 |

### 关键用例与证据

**管理 API 负向/正向（`tests/Definition.IntegrationTests/Api/ManagementApiAuthorizationTests.cs`）**

- `AllManagementRoutes_Anonymous_Return401Unauthorized`：遍历 29 个管理路由，匿名请求全部 401 `UNAUTHORIZED`
  （含 JSON 信封、correlation_id）。
- `AllManagementRoutes_BusinessPrincipal_Return403AdminPermissionRequired_WithoutSideEffects`：真实写入
  `auth.role`/`auth.principal`（角色 `sales_user`）+ API key 哈希，遍历 29 个管理路由全部 403
  `AUTH_ADMIN_PERMISSION_REQUIRED`；随后查询 `definition.application`、`definition.definition` 均为 0 行（无副作用）。
- `AdminRolePrincipalsAndBootstrapCredential_AreAllowedOnManagementRoutes`：bootstrap key、`platform_admin`、
  `ops_admin` 角色主体均 200；`platform_admin` 创建应用返回 201 且 `created_by` 为该主体 ID；普通业务主体 403。
- `FallbackPolicy_RequiresAuthenticatedUser_AndUnannotatedRuntimeRouteDeniesAnonymous`：DI 校验
  `FallbackPolicy` 含 `DenyAnonymousAuthorizationRequirement`；运行期查询匿名 401；`/health` 与
  `/openapi/v1.json` 匿名 200。

**字段用途（`tests/Query.IntegrationTests/Security/QueryFieldUsageAuthorizationTests.cs`，真实 PG + HTTP）**

- `UsagesReadOnly_AllowsProjection_DeniesFilterSortAggregate_WithUsageError`：`usages:["read"]` 时 projection 200，
  filter/sort/aggregate 均 403 `QUERY_FIELD_USAGE_FORBIDDEN`。
- `UsagesReadFilterSort_AllowsFilterAndSort_DeniesAggregate`：`usages:["read","filter","sort"]` 时 filter+sort 200，
  aggregate 403 `QUERY_FIELD_USAGE_FORBIDDEN`。
- `RelationshipFilter_WithUsageWhitelistMissingFilter_DeniedWithUsageError`：关系过滤字段缺少 `filter` → 403。
- `LegacyPolicyWithoutUsages_BehaviorIsUnchanged`：无 usages 策略 projection/filter/sort/aggregate 均 200。
- `HiddenAndMaskedFields_BehaviorUnchangedWhenUsagesAreSet`：Masked 仍脱敏（`138****8000`）；Hidden 即使 usages 含
  read/filter 仍 403 `QUERY_FIELD_FORBIDDEN`。

**Operation 写路径（`tests/Operation.IntegrationTests/Security/RecordAuthorizationSecurityTests.cs`，真实 PG）**

- `I09_FieldPolicyEditWithUsageWhitelistMissingWrite_ModifyingField_Returns403FieldForbidden`：Edit + `usages:["read"]`
  修改 `business_status` → 403 `OPERATION_FIELD_FORBIDDEN`，记录版本/审计/执行/幂等/outbox 均无副作用。
- `I10_FieldPolicyEditWithWriteUsage_ModifyingField_Succeeds`：Edit + `usages:["write"]` → 200 Succeeded，版本 2。

## 4. 既有测试调整说明（修复不安全行为，非弱化）

1. 管理读接口在修复前允许匿名访问，以下测试用 `authenticated: false` 访问管理读接口，已改为携带 bootstrap
   管理凭据（`authenticated: true`）：
   - `tests/Definition.IntegrationTests/Api/ManagementApiApplicationTests.cs`（3 处）
   - `tests/Definition.IntegrationTests/Api/ManagementApiDefinitionTests.cs`（12 处）
   - `tests/Definition.IntegrationTests/Api/ManagementApiVersionAndLifecycleTests.cs`（11 处）
   - `tests/Definition.IntegrationTests/Import/PackageImportIntegrationTests.cs`（6 处功能读取；保留
     `ImportPackage_RequiresAuthentication` 的匿名 401 断言）
2. `tests/Operation.IntegrationTests/Audit/AuditQueryAndMaskingTests.cs`：业务主体 `OperatorApiKey` 访问管理审计接口
   原本期望 200，已改为 bootstrap 管理凭据；该用例其余匿名 401/参数校验断言保持不变。

未删除任何测试用例；断言强度未降低。
