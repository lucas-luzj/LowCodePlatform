# PCR-001 验收报告（对照任务书 3.9）

| # | 验收标准 | 状态 | 证据 / 说明 |
|---|---|---|---|
| 1 | 所有管理 API 默认拒绝 | **已满足** | 29 个 `/api/v1/management/**` 路由全部挂 `PlatformAdmin`；`Program.cs:74` 设置 `FallbackPolicy = RequireAuthenticatedUser`；`/health`、`/openapi/v1.json` 显式 `AllowAnonymous`。`ManagementApiAuthorizationTests.AllManagementRoutes_Anonymous_Return401Unauthorized`（29 路由 401）。 |
| 2 | 普通业务主体不能访问管理接口 | **已满足** | 真实 `auth.principal`（`sales_user`）+ API key 遍历 29 路由全部 403 `AUTH_ADMIN_PERMISSION_REQUIRED` 且无副作用（应用/定义 0 行）。`AllManagementRoutes_BusinessPrincipal_Return403AdminPermissionRequired_WithoutSideEffects`。 |
| 3 | 管理权限与身份认证明确分离 | **已满足** | 认证（`AdminAuthenticationHandler`）只解析主体；管理授权由独立策略 `PlatformAdmin`（bootstrap 凭据或 `ops_admin`/`platform_admin` 角色）与 `AdminIdentity.RequireAdminOperatorId` 纵深防御完成。`AdminRolePrincipalsAndBootstrapCredential_AreAllowedOnManagementRoutes`。 |
| 4 | 字段用途权限有正式定义 | **已满足** | `FieldPolicyRule.usages` + 7 个用途常量 + `FieldPolicyValidation`；查询/写执行点均校验；`QueryFieldUsageAuthorizationTests` 与单元测试覆盖。Export/Compute 已定义契约但当前仓库无对应执行端点（见下）。 |
| 5 | 计算字段权限传播完整 | **未覆盖（阻塞/范围外）** | 当前 `Definition` 契约与 BQM 编译链没有计算字段依赖元数据、依赖图解析与循环检测能力；A3/BQM 侧无法在不修改 Definition/BusinessData 内部实现的前提下完成。`compute` 用途常量与校验基础已就绪，需主控裁决由 PCR-004/后续工作包补齐（详见 FIELD-USAGE-AUTHORIZATION.md §7、PROTOCOL-CHANGES.md §8）。 |
| 6 | 所有关键负向测试通过 | **部分满足** | 已通过：管理匿名 401、普通主体 403、bootstrap/管理员正向、字段不可读/不可筛选/不可排序/不可聚合、不可写字段写入、旧策略/Hidden/Masked 回归（真实 PG）。未覆盖：计算字段间接泄漏、导出接口拒绝（当前无导出端点/计算表达式执行点）。 |
| 7 | 不存在第二套授权实现 | **已满足** | 复用 `IAuthorizationPdp`、`IAuthorizationPolicyStore`、`AuthorizationDecision.FieldPolicies`、`IRecordAuthorizationEvaluator`；未新增平行策略存储或权限表。 |
| 8 | 不存在绕过 A3 的管理或业务访问路径 | **已满足（当前范围）** | 所有管理路由统一策略 + `RequireAdminOperatorId` 纵深防御；运行期继续走 `RequireBusinessPrincipalContext` + PDP。管理读接口不再匿名可读；无新增直写/绕过入口。 |

## 未完成/风险/需裁决

1. **计算字段权限传播（3.6）**：需要 Definition 提供计算字段依赖声明与 BQM 依赖图解析/传播策略，属于跨工程契约缺口；
   建议主控明确归属（PCR-004 BQM 或新增 PCR），并在契约中定义依赖字段不可读时的拒绝/脱敏语义。
2. **Export / Compute 执行点**：仓库当前无导出 API 与计算表达式引擎；用途常量已定义，后续实现必须复用本契约。
3. **管理权限细粒度**：当前统一 `PlatformAdmin` 策略；如需“设计者可读草稿但不可发布”等逐动作分级，需要扩展角色/动作
   策略（当前未纳入已批准计划）。
4. **`process-due-timers` 路由**：未挂 `PlatformAdmin`，保留 bootstrap-only 处理器校验（更严格），以维持既有
   `WORKFLOW_FORBIDDEN` 语义；已在 ADMIN-SECURITY-MODEL 说明。
5. **FallbackPolicy 可观测性**：当前所有生产端点均已显式标注授权/匿名，故 fallback 通过 DI 选项断言 +
   全部路由匿名 401 验证；未添加测试专用端点。

## 结论

除任务书 3.6“计算字段权限传播”与当前不存在的 Export/Compute 执行点外，PCR-001 的管理权限边界、默认拒绝、
字段用途契约与查询/写入执行点均已实现并由真实 PostgreSQL 集成测试验证。建议主控审核后进入独立 QA 复核，
并裁决计算字段传播的归属工作包。
