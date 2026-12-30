# PCR-001 管理安全模型

## 1. 主体类型与权限来源

| 主体类型 | 凭据 | 服务端解析来源 | 管理权限 |
|---|---|---|---|
| 平台管理员 | `auth.principal` API key（SHA-256 哈希匹配） | `PostgresPrincipalDirectory` 读取 `auth.principal` / `auth.principal_role` / `auth.role`；角色码进入 `PrincipalContext.RoleCodes` 与 `ClaimTypes.Role` | 角色包含 `platform_admin` 或 `ops_admin` 时允许管理 API |
| 平台运维主体 | bootstrap Admin API key（`Admin:ApiKey` / `Admin:PreviousApiKeys`） | `AdminAuthenticationHandler` 映射为固定主体：`ops_admin` + `credential_kind=bootstrap` + `IsBootstrapCredential=true` | 允许管理 API；**禁止**用于业务运行期（`RequireBusinessPrincipalContext` 返回 403 `AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN`） |
| 普通业务用户 | `auth.principal` API key，角色如 `sales_user`/`sales_rep` | 同上 | **不允许**管理 API（403 `AUTH_ADMIN_PERMISSION_REQUIRED`）；按业务策略访问运行期 API |
| 服务/集成主体 | bootstrap Admin API key | 同上 | 仅集成网关与定时触发器（`RequireBootstrapServiceContext`）及管理 API |
| 未认证主体 | 无/无效凭据 | `AdminAuthenticationHandler` 返回 `NoResult`/`Fail` | 401 `UNAUTHORIZED` |

角色与 bootstrap 标记均由服务端解析并写入 `HttpContext.Items` 与 `ClaimsPrincipal`，客户端请求头中的角色/部门/UUID 不会被采信。

## 2. 管理策略 `PlatformAdmin`

实现：`src/backend/Platform.Api/Auth/PlatformAdminPolicy.cs:22`；注册：`src/backend/Platform.Api/Program.cs:71-78`。

判定条件（全部要求已认证）：

1. 凭据类型为 bootstrap（`credential_kind=bootstrap` claim 或 `PrincipalContext.IsBootstrapCredential`）；或
2. 服务端解析的角色包含 `ops_admin`（不区分大小写）；或
3. 服务端解析的角色包含 `platform_admin`（不区分大小写）。

失败语义：

| 场景 | HTTP | 错误码 | 产生位置 |
|---|---|---|---|
| 匿名访问任意需认证端点 | 401 | `UNAUTHORIZED` | `AdminAuthenticationHandler.HandleChallengeAsync` |
| 已认证但非管理员访问管理端点 | 403 | `AUTH_ADMIN_PERMISSION_REQUIRED` | `PlatformAdminAuthorizationResultHandler`（`PlatformAdminPolicy.cs:96`） |
| 管理处理器纵深防御命中（策略漏挂时） | 403 | `AUTH_ADMIN_PERMISSION_REQUIRED` | `AdminIdentity.RequireAdminOperatorId`（`AdminIdentity.cs:24`） |

全局默认拒绝：`Program.cs:74` 设置 `FallbackPolicy = RequireAuthenticatedUser`；`/health`（`Program.cs:92-100`）与 `/openapi/v1.json`（`Program.cs:90`）显式 `AllowAnonymous()`。

## 3. 管理路由矩阵（29 个 `/api/v1/management/**` 路由）

所有下列路由均挂 `.RequireAuthorization(PlatformAdminPolicy.Name)`；允许主体为「bootstrap 凭据 / `ops_admin` / `platform_admin`」，拒绝语义统一为 401（未认证）或 403 `AUTH_ADMIN_PERMISSION_REQUIRED`（非管理员）。

| 资源 | 方法/路径 | 动作 | 允许主体 | 检查位置 | 拒绝语义 |
|---|---|---|---|---|---|
| 应用 | `POST /api/v1/management/applications` | create | 平台管理员/运维/bootstrap | `ApplicationEndpoints.cs:16-17` | 401/403 |
| 应用 | `GET /api/v1/management/applications` | list | 同上 | 同上 | 401/403 |
| 应用 | `GET /api/v1/management/applications/{applicationCode}` | get | 同上 | 同上 | 401/403 |
| 定义 | `POST /api/v1/management/definitions` | create | 同上 | `DefinitionEndpoints.cs:20-21` | 401/403 |
| 定义 | `GET /api/v1/management/definitions` | list | 同上 | 同上 | 401/403 |
| 定义 | `GET /api/v1/management/definitions/{applicationId}/{definitionType}/{definitionId}` | get | 同上 | 同上 | 401/403 |
| 定义 | `POST .../{definitionId}/versions` | create-version | 同上 | 同上 | 401/403 |
| 定义 | `POST .../{definitionId}/validate` | validate | 同上 | 同上 | 401/403 |
| 定义 | `POST .../{definitionId}/publish` | publish | 同上 | 同上 | 401/403 |
| 定义 | `GET .../{definitionId}/versions` | list-versions | 同上 | 同上 | 401/403 |
| 定义 | `GET .../{definitionId}/versions/{version}` | get-version | 同上 | 同上 | 401/403 |
| 包导入 | `POST /api/v1/management/packages/import` | import | 同上 | `PackageImportEndpoints.cs:24-25` | 401/403 |
| UI 定义 | `GET /api/v1/management/applications/{app}/ui-definitions` | list | 同上 | `UiDefinitionEndpoints.cs:42-43` | 401/403 |
| UI 定义 | `GET .../ui-definitions/{pageId}` | get | 同上 | 同上 | 401/403 |
| UI 定义 | `PUT .../ui-definitions/{pageId}` | save | 同上 | 同上 | 401/403 |
| UI 定义 | `POST .../ui-definitions/{pageId}/validate` | validate | 同上 | 同上 | 401/403 |
| UI 定义 | `POST .../ui-definitions/{pageId}/preview` | preview | 同上 | 同上 | 401/403 |
| Operation | `POST /api/v1/management/operations` | register | 同上 | `OperationEndpoints.cs:55-56` | 401/403 |
| Operation | `POST /api/v1/management/operations/{app}/{op}/publish` | publish | 同上 | 同上 | 401/403 |
| Operation | `GET /api/v1/management/operations/{app}/{op}` | get | 同上 | 同上 | 401/403 |
| Operation 审计 | `GET /api/v1/management/operations/audit` | query | 同上 | `OperationAuditEndpoints.cs:68-69` | 401/403 |
| Outbox | `POST /api/v1/management/outbox/dispatch` | dispatch | 同上 | `OperationOutboxEndpoints.cs:74-75` | 401/403 |
| Outbox | `GET /api/v1/management/outbox` | list | 同上 | 同上 | 401/403 |
| BEP | `POST /api/v1/management/beps` | register | 同上 | `BepEndpoints.cs:55-56` | 401/403 |
| BEP | `POST /api/v1/management/beps/{app}/{bep}/publish` | publish | 同上 | 同上 | 401/403 |
| BEP | `GET /api/v1/management/beps/{app}/{bep}` | get | 同上 | 同上 | 401/403 |
| Workflow | `POST /api/v1/management/workflows` | register | 同上 | `WorkflowEndpoints.cs:83` | 401/403 |
| Workflow | `POST /api/v1/management/workflows/{app}/{wf}/publish` | publish | 同上 | `WorkflowEndpoints.cs:92` | 401/403 |
| Workflow | `GET /api/v1/management/workflows/{app}/{wf}` | get | 同上 | `WorkflowEndpoints.cs:98` | 401/403 |

### 特殊路由：`POST /api/v1/management/workflows/process-due-timers`

- 仍要求认证（`.RequireAuthorization()`），处理器内 `RequireBootstrapServiceContext` 仅接受 bootstrap 凭据；
- 匿名 → 401；普通业务主体 → 403 `WORKFLOW_FORBIDDEN`；bootstrap → 200；
- 该守卫比 `PlatformAdmin` 更严格（`platform_admin` 非 bootstrap 主体也会被处理器拒绝），因此保留原有错误语义，不重复挂 `PlatformAdmin`。

### 运行期路由（未改变语义）

`/api/v1/runtime/**`、`/api/v1/integration/**` 继续使用 `RequireBusinessPrincipalContext` / `RequireBootstrapServiceContext`，bootstrap 凭据在运行期业务端点返回 403 `AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN`。

## 4. 调用点审计（`RequireOperatorId` → `RequireAdminOperatorId`）

| 文件 | 位置 | 端点性质 |
|---|---|---|
| `DefinitionEndpoints.cs` | create / create-version | 管理 |
| `ApplicationEndpoints.cs` | create application | 管理 |
| `PackageImportEndpoints.cs` | import | 管理 |
| `UiDefinitionEndpoints.cs` | save ui definition | 管理 |
| `OperationEndpoints.cs` | register / publish operation | 管理 |
| `BepEndpoints.cs` | register / publish bep | 管理 |
| `WorkflowEndpoints.cs` | register / publish workflow | 管理 |
| `OperationOutboxEndpoints.cs` | manual dispatch worker id | 管理 |

运行期端点均使用 `RequireBusinessPrincipalContext`，未发现误用。
