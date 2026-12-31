# REM-004 导出能力 · TEST-COVERAGE-ANALYSIS

- 状态标签：`PLAN_SUBMITTED`
- 基线：`remediation/remaining-r0` @ `20270ec`
- 说明：仅统计/分析现有测试与缺口，未运行或修改测试；所有集成测试均依赖真实 PostgreSQL（`PG_TEST_CONNECTION_STRING`，未设置时 `PostgresFactAttribute` 自动 Skip）。

## 1. 现有测试资产（与导出相关）

### 1.1 真实 PostgreSQL 集成测试（`tests/Query.IntegrationTests`）

测试基础设施：
- `Support/PostgresFactAttribute.cs`：读取 `PG_TEST_CONNECTION_STRING`，未设置时 `Skip`（不是 Mock 替代）。
- `Support/AuthorizationTestDatabase.cs`：创建隔离临时数据库并按顺序应用迁移（001→…）后销毁；`PostgresQueryExecutorTests` 直接使用真实 PG 执行 SQL。
- `Api/QueryApiTestSupport.cs`、`Acceptance/SalesScenarioTestBase.cs`：HTTP + 认证 + PDP + BQM 全链路真实服务/数据库。

覆盖内容：
| 测试文件/类 | 关键用例 | 覆盖点 |
|---|---|---|
| `Api/QueryApiTests.cs` | `Query_FilterSortOffsetPagination_ReturnsProjectedRowsAndTotalCount`（L14）、`Query_CursorPagination_ReturnsNextCursorAndSupportsDefaultSort`（L207）、`Query_CursorPagination_TamperedOrCrossContextCursor_IsRejected`（L560） | offset `total_count/has_more`、cursor `next_cursor/has_more`、默认排序、游标篡改/跨上下文 400 |
| `Api/QueryApiTests.cs` | `Query_FieldSecurity_TrimsHiddenAndMasksFields_ForRootAndRelatedEntities`（L77）、`Query_ExistsRelationship_FiltersParentsWithoutRowFanOut`（L161）、`Query_RecordScopeCurrentDepartment_OnlyReturnsAuthorizedRows_AndIgnoresClientHeaders`（L371）、`Query_SqlInjectionPayloads_AreRejectedOrParameterized`（L407） | 根/关联字段裁剪与脱敏、exists 无 fanout、记录范围、客户端头伪造、SQL 注入 |
| `Api/QueryApiTests.cs` | `Query_Authentication_RejectsBootstrapAdminKey_SupportsDbPrincipal_AndRejectsInvalidCredentials`（L471）、`Query_ActiveDepartmentSwitch_ChangesScopeOwnershipAndAuditContext_AndRejectsNonMember`（L496） | 认证、bootstrap 拒绝、部门切换与审计上下文 |
| `Api/QueryApiContractTests.cs` | `OpenApiDocument_ExposesQueryAndAggregateEndpoints`（L48）、`QueryEndpoints_WithoutCredentials_Return401Unauthorized`（L67）、`Query_RequestBodyExceeding256KiB_Returns413WithStableCode`（L97）、`Query_InvalidSchema_Returns400WithDiagnostics`（L119） | 仅 query/aggregate 端点；401/413/400 契约 |
| `Api/PostgresQueryExecutorTests.cs` | `ExecuteListAsync_WhenCommandTimesOut_MapsToQueryTimeout`（L45） | 真实 PG `57014` → 504 `QUERY_TIMEOUT` |
| `Security/QueryFieldUsageAuthorizationTests.cs` | `UsagesReadOnly_AllowsProjection_DeniesFilterSortAggregate_WithUsageError`（L30）、`UsagesReadFilterSort_...`（L91）、`RelationshipFilter_WithUsageWhitelistMissingFilter_DeniedWithUsageError`（L135）、`LegacyPolicyWithoutUsages_BehaviorIsUnchanged`（L180）、`HiddenAndMaskedFields_BehaviorUnchangedWhenUsagesAreSet`（L217） | `read/filter/sort/aggregate` 用途白名单、关联 filter 用途、旧策略兼容、Hidden/Masked |
| `Security/QueryAuthorizationRemediationTests.cs` | `RelatedEntity_FieldPolicyAndUsage_RejectWithoutDataLeak`（L69）、`RelatedEntity_RecordScope_IsEnforcedInProjectAndExistsModes`（L222）、`NestedRelationship_ScopeAndFieldPolicies_AreEnforced`（L371）、`Aggregate_ScopeFieldUsageAndRelationships_AreEnforced`（L572）、`CursorPagination_DoesNotBypassScopeOrFieldUsage`（L694）、`ImplicitProjection_DoesNotReturnFieldsWithoutReadUsage`（L773）、`ErrorSemantics_DoNotLeakRestrictedFieldOrRecordExistence`（L814） | 关联/嵌套范围与字段用途、游标不绕过权限、隐式投影裁剪、错误不泄露存在性 |
| `Security/QueryReadPathPurityTests.cs` | `QueryReadPath_DoesNotWriteStorageMapping`（L18） | 读路径纯读、不写 storage_mapping |
| `Security/QuerySecurityAcceptanceTests.cs` | `Security08_SqlInjectionPayloads_...`（L16）、`UnknownOperatorsAndForgedQueryProperties_AreRejected`（L163）、`ForgedDepartmentRoleAndUserHeaders_CannotEscalatePrivileges`（L241） | 注入/伪造属性/伪造身份头 |
| `Acceptance/QueryGuardrailsAcceptanceTests.cs` | `Acceptance09_RelationshipCycle_IsRejectedWith422`（L16）、`RelationshipDepthExceeded_IsRejectedWith422`（L43）、`ToManyProjection_FanoutRisk_IsRejectedWith422`（L77）、`MultiCurrencyMoneyAggregate_...`（L136）、`Acceptance10_Pagination_PageSizeOver200_IsRejected`（L216）、`QueryBudgetOverruns_AreRejected`（L269） | 关系环/深度/fanout、分页上限 200、预算（投影/排序/分组/聚合/IN/关系/过滤深度） |
| `Acceptance/SalesScenarioAcceptanceTests.cs` | `Acceptance01`–`Acceptance07`、`AcceptancePagination_MobileAndDesktopModes_ApplySameAuthorizationScope` | 销售场景行范围/字段/聚合/分页权限 |

### 1.2 单元测试（不连库）

| 测试文件/类 | 关键用例 | 覆盖点 |
|---|---|---|
| `tests/Query.UnitTests/Validation/QueryValidatorTests.cs` | `Validate_PageSizeOutOfRange_ThrowsPaginationInvalid`（L539）、`Validate_PageZero_ThrowsPaginationInvalid`、`Validate_InvalidPaginationMode_ThrowsPaginationInvalid`；预算用例 L457-522 | 分页校验（0/201/非法模式）、预算超限 |
| `tests/Query.UnitTests/Validation/QueryFieldUsageValidatorTests.cs` | `Projection_WithUsageWhitelistMissingRead_ThrowsUsageForbidden`（L53）、`Filter/Sort/GroupBy/Aggregate` 用途用例（L67/88/102/116）、`RelationshipFilter/Projection` 用途（L209/233）、`Aggregate_WithRelationships_IsRejectedExplicitly`（L255）、`Projection_OnDerivedField_IsRejectedExplicitly`（L270） | `read/filter/sort/aggregate` 用途校验、派生字段 422 拒绝、聚合携带关系 422 |
| `tests/Query.UnitTests/Validation/QueryValidatorAggregateTests.cs`、`Compilation/QuerySqlCompilerTests.cs`、`Compilation/RecordScopeSqlCompilerTests.cs`、`Aggregation/AggregateSqlCompilerTests.cs`、`Validation/JsonBqmSchemaValidatorTests.cs`、`Validation/FilterAstParserTests.cs` | 编译/范围/聚合/Schema/过滤 AST | SQL 编译参数化、范围内联、Schema 校验 |
| `tests/Authorization.UnitTests/Contracts/FieldPolicyRuleTests.cs` | `FieldPolicyValidation_AllDocumentedUsages_AreAccepted`（L51-65，含 `export` L57、`compute` L58）、未知 usage 拒绝、`usages==null` 不写出 | 仅验证 `export`/`compute` 字符串可作为策略 usage 被接受 |
| `tests/Authorization.UnitTests/Services/FieldUsageAuthorizationTests.cs` | `Pdp_MultiplePermitRoles_UsageWhitelistsAreIntersected`（L48）、`Pdp_NullUsagesRuleDoesNotRestrictAnotherRoleWhitelist`（L69）、`RecordEvaluator_UsageWhitelistWithoutWrite_DeniesWrite`（L127）等 | PDP 用途交集、旧策略兼容、写用途 |
| `tests/Authorization.UnitTests/Services/DefaultAuthorizationPdpTests.cs` | 默认拒绝、deny 覆盖 permit、Indeterminate、非法 scope/level | PDP fail-closed |
| `tests/Authorization.UnitTests/Masking/DefaultFieldMaskerTests.cs`、`Services/DefaultRecordAuthorizationEvaluatorTests.cs` | 脱敏策略、记录范围评估 | 脱敏与范围评估 |

### 1.3 前端/E2E

- `e2e/tests/e2e.spec.ts`：仅一个 spec，无导出用例（grep `export/download/导出/csv/xlsx` 无业务命中）。
- `src/frontend/src/ui-runtime/list/*`、`data-adapters/bqm-query-adapter.ts`：无导出调用/无 CSV 生成。

## 2. 现有覆盖与导出需求的差距

| 缺口 | 说明 | 证据 |
|---|---|---|
| 无导出端点测试 | 无 `/exports` 创建/状态/取消/下载令牌/下载的 HTTP 测试 | `QueryApiContractTests.cs:48` 仅断言 query/aggregate；全仓无 export 路由 |
| 无 `export` 用途执行测试 | 现有用例只覆盖 read/filter/sort/aggregate；`FieldPolicyRuleTests.cs:57` 仅验证策略校验接受字符串 | `QueryFieldUsageAuthorizationTests.cs` 全部用例；`QueryFieldUsageValidatorTests.cs` |
| 无“不可导出字段整单拒绝/不生成文件”测试 | 未验证显式请求字段缺 `export` → 403 且无文件/无部分输出；默认字段集仅含可导出字段 | 无相关测试 |
| 无 `Masked` 导出脱敏测试 | 现有脱敏仅查询响应（`QueryApiTests.cs:77`、`QueryFieldUsageAuthorizationTests.cs:217`），未覆盖 CSV 文件内容 | 同上 |
| 无关联字段 `export` 权限测试 | 现有测试覆盖关联 `read`/`filter`/范围，不覆盖 `export` 用途 | `QueryAuthorizationRemediationTests.cs:69,222,371` |
| 无主从/to-many 明细导出测试 | BQM 仅测试 to-many project 422（`QueryGuardrailsAcceptanceTests.cs:77`）；无导出编排按子实体 BQM 分批（`in` ≤200）测试 | `QueryGuardrailsAcceptanceTests.cs:77`；`QueryContractConstants.cs:15` |
| 无多页完整性/大导出测试 | 现有分页测试数据量小（销售场景 2–5 行），未验证 >200 行/数千行迭代、总数与 `has_more` 一致性、1000 行静默截断风险 | `QueryApiTests.cs:14,207`；`PostgresQueryExecutorTests.cs` 仅超时用例 |
| 无导出限额/并发/超时/清理测试 | 无 `EXPORT_LIMIT_EXCEEDED`、文件大小、任务超时、并发 429、TTL 清理、取消/重试测试 | 全仓无 export 实现/测试 |
| 无文件存储/下载令牌测试 | 无文件写入/读取、令牌签名/篡改/过期/跨主体/一次性、路径安全测试 | 无文件服务实现；grep 无命中 |
| 无异步任务/Worker 测试 | Outbox/Workflow Timer 有独立模块测试，但无导出任务表/租约/重试/回收测试 | `OperationOutboxEndpoints.cs:186-245`、`WorkflowTimerWorker.cs`；无 export job |
| 无导出审计测试 | 现有测试可能间接检查 `http.request` 审计上下文（`QueryApiTests.cs:496`），但无 `export.*` 事件、字段集合/筛选摘要/不含受限值断言 | `AuditMiddleware.cs:24-67`；`005_principal_department.sql:127-159` |
| 无计算字段依赖传播导出测试 | 现有仅 `QueryFieldUsageValidatorTests.cs:270` 断言派生字段 422；无依赖闭包/`compute`/`aggregate`/最严脱敏导出向量 | `QueryValidator.cs:947-969`；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:38-76` |
| 无前端/E2E 导出测试 | 无导出按钮/字段选择/筛选导出/任务进度/下载/错误提示的 Playwright 用例；无“禁止前端拼 CSV”验证 | `e2e/tests/e2e.spec.ts`；`ListRenderer.vue`/`DataList.vue` |
| 无导出纯读/架构约束测试 | 需验证导出不写 `storage_mapping`、不直连 `business_record`、不新增第二套 SQL 编译器 | `QueryReadPathPurityTests.cs:18` 仅覆盖查询读路径 |

## 3. 测试要求（供实施阶段）

- 真实 PostgreSQL：所有导出集成测试使用 `PG_TEST_CONNECTION_STRING` + 隔离临时库（沿用 `AuthorizationTestDatabase`/`SalesScenarioTestBase` 模式），不得用 InMemory/Mock 冒充导出/文件服务能力；异步文件阶段使用真实临时文件目录或真实对象存储适配器集成测试。
- 必测正向/负向向量（详见 `IMPLEMENTATION-PLAN.md §10` 与 §8.6）：
  - 行范围：`owned_by_self`、`current_department`、`specific/managed_departments`、跨部门/跨主体；`scope=none` 拒绝；
  - 字段：`Hidden`/`WriteOnly` 403、`usages` 缺 `export` 403、`usages` 缺 `read` 403、`usages==null` 兼容、`Masked` 脱敏输出、别名不绕过；
  - 关联：to-one project 字段权限/目标范围、exists 过滤、嵌套 2 层、to-many 方案 A 子实体 BQM 分批（200 边界）；
  - 派生/计算：基线 422、隐式/默认排除；REM-001 后依赖闭包/`compute`/`aggregate`/最严脱敏；
  - 大数据：>200 行多页、接近上限、超限拒绝（非静默截断）、超时、文件大小上限；
  - 任务：同步/异步边界、202 任务、取消、重试分类与上限、失败清理、并发 429、租约回收、定义版本/策略变更 fail-closed；
  - 令牌/下载：篡改、过期、跨主体/跨部门、重复使用/撤销、文件过期、审计事件；
  - 审计：`auth.audit_event` 内容断言（含字段集合/筛选摘要/行数/文件标识，不含受限值/令牌明文）；审计失败不影响请求；
  - 安全：SQL 注入、CSV 公式注入、响应头注入、错误不泄露存在性、不写 storage_mapping、无直连 business_record。
- 测试门禁：`dotnet test` 全量 + 真实 PG 环境；新增测试必须能在 CI/本地真实 PG 执行并可复现失败；Skip 仅在无 PG 环境且明确报告时允许，不得以 Skip 作为验收证据。
