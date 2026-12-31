# REM-004 导出能力 · CURRENT-STATE

- 工作包：DOC-D-REMAINING-001 / REM-004 导出能力
- 阶段：Gate R0 调查（只读，未修改任何代码/测试/Schema/迁移/协议）
- 基线：分支 `remediation/remaining-r0`，HEAD `20270ec`
- 状态标签：`INVESTIGATING`（调查完成，待 Gate R0 审核后进入计划批准）

## 0. 结论摘要

1. BQM 具备字段投影、offset/cursor 分页、主从（仅 to-one project / to-many exists 过滤）与真实 PostgreSQL 执行；但单页上限 200 行、执行器内存上限 1000 行且超限静默截断、单查询 10 秒超时，**不具备**面向大数据量导出的流式/分批扫描能力。
2. A3 已定义 `FieldUsageExport = "export"` 常量并允许在策略 `usages` 白名单中出现，但**全仓无任何端点/服务/校验器消费 `export`**，不存在真实执行点。
3. 仓库**不存在文件存储/Blob/下载服务**，也不存在导出任务表/下载令牌机制。
4. 存在可复用的 `BackgroundService` 轮询模式（Outbox、Workflow Timer），但**不存在通用后台任务/作业队列框架**。
5. 存在通用 HTTP 请求审计（`AuditMiddleware` → `auth.audit_event`）与 Operation 写审计（`operation.audit_event`），**不存在导出专用审计事件**。
6. 仓库**没有导出/报表端点，也没有前端导出调用**（仅有 TypeScript `export` 关键字与 BQM 查询适配器）。
7. 没有第二套列表查询引擎；除 BQM 外仅存在单记录仓库（含按引用计数/列表的删除策略辅助读取）/Operation 写路径/索引编译器对 `business.business_record` 的直连 SQL，导出不得复用这些旁路。

---

## 1. BQM 查询能力现状

### 1.1 请求契约与字段投影

- 请求模型：`src/backend/Modules/Query/Query.Contracts/QueryModels.cs:36-46`（`QueryRequest` 含 `source`、`projection`、`relationships`、`filter`、`group_by`、`aggregates`、`sort`、`pagination`）。
- 投影项：`QueryModels.cs:9-11`（`QueryProjectionItem(FieldId, Alias)`）；分页：`QueryModels.cs:25-29`（`PaginationSpec(Mode, Page, PageSize, Cursor)`）；关联：`QueryModels.cs:13-19`（`QueryRelationshipSpec` 支持 `mode`、`projection`、`filter`、嵌套 `relationships`）。
- 结果模型：`QueryModels.cs:71-87`（`QueryResultRow` 含 `id/version/data/relations`；`QueryResultPage` 含 `items/page/page_size/total_count/next_cursor/has_more`）。
- 预算常量：`src/backend/Modules/Query/Query.Contracts/QueryContractConstants.cs:8-22`
  - `DefaultPageSize = 20`、`MaxPageSize = 200`、`MaxRelationDepth = 2`、`MaxRelationshipsPerLevel = 10`、`MaxProjectionFields = 50`、`MaxFilterConditions = 50`、`MaxFilterDepth = 5`、`MaxInListItems = 200`、`MaxSortFields = 5`、`MaxGroupByFields = 5`、`MaxAggregates = 10`、`QueryTimeoutSeconds = 10`、`MaxResultRows = 1000`、`MaxRequestBytes = 256 * 1024`。
- 投影校验：`src/backend/Modules/Query/Query.Application/Validation/QueryValidator.cs:268-316`
  - 字段数 > 50 → `QUERY_BUDGET_EXCEEDED`（L279-284）；逐项校验标识符、别名唯一、字段存在、可读（Hidden/WriteOnly → 403 `QUERY_FIELD_FORBIDDEN`）、`read` 用途（→ 403 `QUERY_FIELD_USAGE_FORBIDDEN`，`EnsureFieldUsage` L990-1004）。
  - 省略 `projection` 时走隐式投影：`src/backend/Modules/Query/Query.Application/Services/QueryRuntime.cs:282-296`，返回所有可读且非派生字段；`ShapeFields` 对 `Hidden`/`WriteOnly` 及 `usages` 缺失 `read` 的字段裁剪（`IsFieldReadAllowed` L329-343）。
- 请求体上限 256KiB：`src/backend/Platform.Api/Endpoints/QueryEndpoints.cs:77-118`（`QueryApiSupport.ReadJsonBodyAsync`，超限 413）。

**结论**：BQM 支持显式字段投影（含别名、根/关联），也支持省略 projection 的隐式投影；投影数量上限 50，足够列表导出“指定字段导出”，但**投影是在服务端结果整形阶段裁剪**（见 1.4），SQL 始终取整行 `r0.data`。

### 1.2 分页（offset / cursor）与游标保护

- 校验：`QueryValidator.cs:756-792`（`ValidatePagination`）
  - 仅允许 `offset` / `cursor`；`page >= 1`；`page_size` 1..200；`cursor` 长度 ≤ `HmacQueryCursorProtector.MaxCursorLength = 2048`（`QueryCursorProtector.cs:22`）；非法 → 400 `QUERY_PAGINATION_INVALID`。
- SQL 编译：`src/backend/Modules/Query/Query.Application/Compilation/QuerySqlCompiler.cs:137-170`
  - cursor：`LIMIT page_size + 1`（`CursorLookaheadRows = 1`，L32、L144），无 `CountSql`；携带 cursor 时追加 keyset 谓词 `BuildCursorPredicate`（L919-999），并校验 cursor 绑定与排序键（L924-945）。
  - offset：`LIMIT/OFFSET` 参数化（L157-163），并生成同谓词 `CountSql`（L164-165）。
- 游标保护：`src/backend/Modules/Query/Query.Application/Compilation/QueryCursorProtector.cs:19-265`（`HmacQueryCursorProtector`）
  - HMAC-SHA256 签名、base64url；载荷绑定 `b`（查询上下文哈希）、排序键 `s`、值 `x`、签发/过期时间 `i/e`；默认有效期 15 分钟（L27），最大 24 小时（L46-49）；校验过期、时钟偏移、固定时间比较（L145-149、L189-198）；任何篡改/跨上下文/过期 → 400 `QUERY_PAGINATION_INVALID`（L261-264）。
  - 绑定内容：`QueryCursorProtector.cs:272-313`（`QueryCursorBinding.Compute` 覆盖 app/entity/definition version/principal/active department/effective sort/projection/filter/relationships）。
- 执行器分页行为：`src/backend/Modules/Query/Query.Infrastructure/Persistence/PostgresQueryExecutor.cs:70-200`
  - 读取结果后，cursor 模式用 `rawRows.Count > plan.PageSize` 判断 `has_more` 并截断 lookahead（L160-180），生成 `next_cursor`（`BuildNextCursorAsync` L274-316）；offset 模式计算 `total_count` 与 `has_more`（L138-145、L191-199）。
  - 游标默认排序 `modified_at desc, id asc`（`BuildEffectiveSort` L318-340）；系统字段排序值按需回表读取（`LoadSystemSortValuesAsync` L432-506）。

**结论**：BQM 分页契约完整（offset 有 total_count、cursor 有 has_more/next_cursor），游标有签名/绑定/过期；适合导出按页迭代。

### 1.3 大数据量读取约束

- 内存上限：`PostgresQueryExecutor.cs:100-105`（列表）与 `L232-237`（聚合）在 `rawRows.Count >= QueryContractConstants.MaxResultRows`（1000）时 `break`，**静默截断且不报错**；分页 SQL 本身 `LIMIT` 为 `page_size`（≤200）或 `page_size+1`，正常不会触及 1000，但该上限说明执行器是“全量物化到 List”而非流式。
- 超时：SQL 命令 `CommandTimeout = command.TimeoutSeconds`（`PostgresQueryExecutor.cs:569-574`；编译命令超时 `QueryContractConstants.QueryTimeoutSeconds = 10`，`QuerySqlCompiler.cs:148-152,166-170`）；PG `57014` 映射为 504 `QUERY_TIMEOUT`（`PostgresQueryExecutor.cs:147-158`）。
- 无流式接口：`IQueryExecutor` 仅 `ExecuteListAsync` / `ExecuteAggregateAsync`（`QueryAbstractions.cs:119-130`），返回物化 `QueryResultPage`；全仓无 `IAsyncEnumerable`、无 COPY/流式读取、无导出专用查询路径（grep 证据见 §8）。
- `QueryBudgetExceeded` 的覆盖面：仅投影/排序/聚合/分组/关联数量、IN 列表、过滤深度等（`QueryValidator.cs:282,372,403,728,820`；`FilterAstParser.cs:99,143,201`；`AggregateSqlCompiler.cs:53,60`）；**没有行数预算错误**（行数超限是静默截断，不是 4xx/5xx）。

**结论**：BQM 单次请求最多 200 行、10 秒、内存 1000 行上限；**不能**用一次 BQM 调用导出大数据量，导出必须按页（建议 cursor）迭代并在导出层设置总行数/文件大小/总超时/并发限制；不能依赖 `MaxResultRows` 静默截断保证完整性。

### 1.4 字段安全整形位置（与“先全查再过滤字段”相关）

- `QuerySqlCompiler.cs:73-79`：列表 SELECT 始终为 `r0.id, r0.version, r0.data`（整行 JSONB），加关联列 `{alias}_id/version/data`（L329-334）；投影字段并不下推到 SQL 列选择。
- 权限校验发生在 SQL 执行前（`QueryValidator.ValidateAndAuthorizeAsync` L52-131），结果裁剪/脱敏发生在执行后（`QueryRuntime.ApplyListFieldSecurity` L151-206、`ShapeFields` L238-299、`ApplyMask` L364-380）。
- 因此导出若复用 BQM，必须：**在 SQL 执行前**完成 `export` 用途/字段权限/记录范围校验（不能只靠执行后 ShapeFields），并且写入文件的必须是整形后的行，绝不能直接输出 `r0.data` 或未脱敏值。

### 1.5 主从 / 关联读取

- 校验：`QueryValidator.ValidateRelationshipsAsync` L794-936
  - 深度 > 2 → 422 `QUERY_RELATIONSHIP_DEPTH_EXCEEDED`（L810-815）；每层 > 10 → 400 `QUERY_BUDGET_EXCEEDED`（L817-822）；环路 → 422 `QUERY_RELATIONSHIP_CYCLE`（L864-869）；`mode` 仅 `project`/`exists`（L871-880）。
  - **to-many 禁止 project**：`project` + to-many → 422 `QUERY_FANOUT_RISK`（L882-888）；`exists` 仅作为父记录过滤条件，不返回子行。
  - 每个关联实体独立调用 PDP（`AuthorizeAsync` L892-893），并携带目标 `RecordScope`、`FieldPolicies`、`TargetFields`（`QueryRelationshipPlan` L915-932）。
- SQL 编译：`QuerySqlCompiler.cs:301-368`（project 用 `LEFT JOIN`，目标记录谓词/范围/过滤内联在 `ON`）；L370-447（exists 用 `EXISTS` 子查询）；L449-469（`AppendRelatedRecordPredicates` 把目标 `application_id/entity_id/deleted_at/scope/filter` 全部写入 join/子查询谓词，先于投影/过滤）；L471-480（project 再次拒绝 to-many）。
- 运行时整形：`QueryRuntime.cs:172-200`（按关系路径裁剪/脱敏关联字段，未知关系键丢弃）。
- 测试：`tests/Query.IntegrationTests/Api/QueryApiTests.cs:77`（根/关联 Hidden+Masked 裁剪）、`:161`（exists 无 fanout）；`tests/Query.IntegrationTests/Acceptance/SalesScenarioAcceptanceTests.cs:103`（关联客户范围与字段策略）；`QueryGuardrailsAcceptanceTests.cs:77`（to-many project 422）。

**结论**：BQM 支持嵌套最多 2 层、to-one 的 `project` 读取与 to-many 的 `exists` 过滤；**不支持在单次查询中返回 to-many 子记录集合**。因此“主从表导出”中：
- 主子为 to-one（many_to_one / one_to_one）可直接用 BQM project；
- 主→明细为 one_to_many / many_to_many 时，BQM 无法投影子行，Phase 1 若需导出明细，只能由导出编排层以“子实体为根实体”的 BQM 查询按父引用字段分批 `in` 过滤（每批 ≤ `MaxInListItems = 200`），并同样经过 A3 校验；或走协议变更扩展 BQM（需 PCR，见 `PROTOCOL-CHANGE-REQUEST.md`）。不得绕过 BQM 直查 `business_record`。

---

## 2. A3 授权与字段用途现状

- 用途常量：`src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationContractConstants.cs:27-48`
  - `read/write/filter/sort/aggregate/export/compute`，其中 `FieldUsageExport = "export"`（L32）、`FieldUsageCompute = "compute"`（L33），`AllFieldUsages` 包含全部 7 项（L38-48）。
- 字段策略模型：`src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationModels.cs:96-101`（`FieldPolicyRule(Level, MaskStrategy, Usages)`，`usages == null` 为兼容旧策略）。
- 策略合法性：`src/backend/Modules/Authorization/Authorization.Contracts/FieldPolicyValidation.cs:5-13`（非法 level/usage 拒绝 `AUTH_POLICY_INVALID`）。
- PDP 合并：`src/backend/Modules/Authorization/Authorization.Application/Services/DefaultAuthorizationPdp.cs:161-227`（字段策略合并，Level 取最严格、Mask 保留、`MergeUsages` L234-264 对非 null 白名单取交集）；`EvaluateAsync` 默认拒绝、显式 deny 覆盖 permit（见类注释与接口 `AuthorizationAbstractions.cs:80-88`）。
- 查询侧执行点：`QueryValidator.EnsureFieldUsage` L990-1004 仅被以下位置调用：
  - projection → `read`（L311）
  - filter（根/关联）→ `filter`（L354）
  - group_by → `read`（L389）
  - aggregates → `aggregate`（L449）
  - sort → `sort`（L752）
  - 无任何位置检查 `export` 或 `compute`。
- 写入侧执行点：`src/backend/Modules/Authorization/Authorization.Application/Services/RecordAuthorizationEvaluator.cs:161-207`（`Edit/WriteOnly` 且 `usages` 为空或含 `write` 才可写）。
- 记录范围：`RecordScopeAst`（`AuthorizationModels.cs:67-94`）；SQL 内联由 `QuerySqlCompiler.cs:83-89`（根）与 L449-469（关联）完成；`RecordScopeSqlCompiler.cs` 负责编译。

### 2.1 `export` 用途执行点核查（grep 全仓）

- `FieldUsageExport` 仅出现于：
  - `src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationContractConstants.cs:32,46`
  - `tests/Authorization.UnitTests/Contracts/FieldPolicyRuleTests.cs:57`（仅验证 usage 字符串可被策略校验接受）
- `src/backend`、`src/frontend/src` 内无其他引用；`AuthorizationContractConstants.FieldUsageExport` 未被任何服务/端点/校验器消费。
- 测试侧仅策略契约测试接受 `"export"`，**无导出端点/服务/授权执行测试**（`tests/Query.IntegrationTests/Security/QueryFieldUsageAuthorizationTests.cs` 只覆盖 read/filter/sort/aggregate）。
- PCR-004 文档明确声明基线无导出端点：`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:3-5,78-90`；`docs/remediation/PCR-004/ACCEPTANCE-REPORT.md:24,48`。

**结论**：`export` 用途目前是“契约已定义、零执行点”。

### 2.2 关联字段与计算字段的导出越权面

- 关联字段：
  - 每个关联实体已独立 PDP（`QueryValidator.cs:890-893`），目标 `FieldPolicies`/`RecordScope` 随计划传递（`QueryRelationshipPlan` 字段，`QueryAbstractions.cs:17-34`）；目标范围内联进 JOIN/EXISTS（`QuerySqlCompiler.cs:449-469`）。
  - 但 `ValidateProjection` 只检查 `read`，**不检查 `export`**（`QueryValidator.cs:309-311`）；若导出直接复用查询投影而不新增 `export` 校验，`usages` 白名单缺少 `export` 的关联字段会被导出。
- 计算/派生字段：
  - 识别：`src/backend/Modules/Query/Query.Application/Validation/QueryFieldCatalog.cs:106-165`（`IsDerivedField`：类型 `computed/formula/derived` 或标记 `is_computed`/`computed`/`formula`/`expression`/`derived_from`）。
  - 查询侧显式拒绝：`QueryValidator.EnsureFieldExists` L947-969（`metadata.IsDerived` → 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`）；隐式投影裁剪：`QueryRuntime.ShapeFields` L263-266、L284-287。
  - `compute` 依赖传播契约（依赖闭包、无环、`export`+`read`+`compute` 复核、脱敏取最严）仅存在于 `docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:38-76`，**无执行代码**；`Definition` 无 computed 字段依赖图，无循环检测（同文档 L70-76；`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md:79-85`）。
  - 当前不存在“派生字段导出泄漏”是因为派生字段在查询层被 422/裁剪；但 REM-001 落地后，导出必须实现依赖闭包权限传播，否则会出现越权面。
- `Masked`：`QueryRuntime.ApplyMask` L364-380 使用 `IFieldMasker.Mask`；导出必须复用同一脱敏，不得输出原值。
- 错误语义：字段 Hidden/WriteOnly → 403 `QUERY_FIELD_FORBIDDEN`（`QueryValidator.cs:971-983`）；usage 不允许 → 403 `QUERY_FIELD_USAGE_FORBIDDEN`（L990-1004）；错误消息不含字段值。

---

## 3. 文件存储 / 下载服务现状

- 全仓 grep `FileStorage|Blob|Download|Attachment|Storage`（`src/backend`、`database/migrations`、`src/frontend`）结果：
  - `src/backend/Modules/BusinessData` 中的 `Storage*` 全部是**业务字段存储映射/索引元数据**（如 `StorageMappingCompiler.cs`、`StorageMappingResolver`、`StorageIndexCompiler`、`business.storage_mapping`、`business.storage_index`，迁移 `003_record_relation_and_mapping.sql:11,124`），与文件/对象存储无关。
  - 无对象存储（MinIO/S3/Azure Blob）、无本地文件服务接口、无文件元数据表、无下载端点、无附件字段处理。
- 迁移 001–010 的表清单（`grep CREATE TABLE` 实证）：
  - `001`：`definition.application/definition/definition_version`
  - `002`：`business.business_record`
  - `003`：`business.storage_mapping/record_relation/storage_index`
  - `004`：`auth.department/principal/role/principal_role/access_policy`
  - `005`：`auth.principal_department`、`auth.audit_event`
  - `006`：`operation.definition/definition_version/execution/idempotency_record/audit_event/outbox_event/bep_definition/bep_instance/bep_node_execution`、`workflow.definition/instance/human_task/wait_state/processed_event`
  - `007`：`ui.ui_definition`
  - `010`：`workflow.event_inbox`
  - 无 `export_job`/`file`/`blob`/`attachment`/`download_token` 表。
- 前端无下载/导出入口（见 §5）。

**结论**：文件存储与下载服务完全缺失，是异步导出（落盘/对象存储 + 下载令牌）的硬依赖；Phase 1 若只做同步流式 CSV 响应，可暂不依赖文件存储，但需协议批准。

---

## 4. 后台任务框架现状

- `OutboxDispatcherHostedService : BackgroundService`：`src/backend/Platform.Api/Endpoints/OperationOutboxEndpoints.cs:186-245`
  - 仅在 `Operation:Outbox:BackgroundEnabled=true` 时注册（`Program.cs:55-62`）；循环 `DispatchAsync(batchSize, workerId, stoppingToken)`，轮询间隔默认 5s（L204-205），使用 `IServiceScopeFactory` 创建 scope（L216-218）。
- `WorkflowTimerWorker : BackgroundService`：`src/backend/Platform.Api/Workers/WorkflowTimerWorker.cs:11-71`
  - 仅在 `Workflow:Timers:BackgroundEnabled=true` 时注册（`Program.cs:64`、`WorkflowTimerWorker.cs:80-95`）；循环调用 `IWorkflowRuntime.ProcessDueTimersAsync`（L41-45），默认 30s，使用注入的 `TimeProvider`（L18-24、L57）。
- 持久化 outbox：`operation.outbox_event`（`database/migrations/006_operation_workflow_runtime.sql:189`）；`IOutboxDispatcher` 在 `Operation` 模块内，语义绑定 Operation 事件。
- 没有通用 job/queue 表、租约/认领（lease/claim）、重试退避、任务取消/清理框架；没有导出任务 Worker。

**结论**：可复用“条件注册的 `BackgroundService` + `IServiceScopeFactory` + 轮询 + `TimeProvider`”模式，但导出任务持久化/租约/重试/清理需新建（或显式复用 outbox 模式并新增导出任务表），属于缺失基础设施。

---

## 5. 导出审计现状

- 通用 HTTP 审计：`src/backend/Platform.Api/Middleware/AuditMiddleware.cs:24-67`
  - 每个已认证请求在 `finally` 中写一条 `action = "http.request"`、`resource_type = "endpoint"`、`resource_id = "METHOD path"`、`result = 状态码/exception`、`correlation_id`、`details = { bootstrap }`；不记录请求体/响应体/字段值；审计失败仅告警不影响请求（L61-64）。
  - 落库：`src/backend/Modules/Authorization/Authorization.Infrastructure/Persistence/PostgresAuditTrail.cs:14-100` 写入 `auth.audit_event`；表结构 `database/migrations/005_principal_department.sql:127-145`（`details JSONB` 必须为 object，append-only 触发器 L147-159）。
- Operation 写审计：`database/migrations/006_operation_workflow_runtime.sql:147-187`（`operation.audit_event`，含 `operation_id/version/principal/target/action/result/input_hash/payload`，append-only 触发器 L176-187）；由 `PostgresOperationTransactionRunner.cs:558` 写入；读取模型 `PostgresOperationAuditStore.cs`。
- 无导出专用审计：无 `export.*` action 常量/写入点；`AuditMiddleware` 只能提供“某路径被调用”，缺少导出实体、字段集合、筛选摘要、导出行数、文件标识、下载事件等。

**结论**：有可复用的 append-only 审计基础设施（`IAuditTrail` / `auth.audit_event`），但导出专用审计事件需新增（且必须避免记录受限字段值）。

---

## 6. 现有导出/报表端点与前端导出调用

- 后端端点清单：`src/backend/Platform.Api/Endpoints/` 共 14 个文件，`Program.cs:100-121` 映射：
  - `MapApplicationEndpoints`、`MapDefinitionEndpoints`、`MapPackageImportEndpoints`、`MapRuntimeRecordEndpoints`、`MapRuntimeRelationEndpoints`、`MapQueryEndpoints`、`MapOperationEndpoints`、`MapOperationAuditEndpoints`、`MapOperationOutboxEndpoints`、`MapBepEndpoints`、`MapWorkflowEndpoints`、`MapIntegrationWorkflowEndpoints`、`MapUiDefinitionEndpoints`。
  - 无 export/report 路由。
- 查询端点仅两个：`src/backend/Platform.Api/Endpoints/QueryEndpoints.cs:11-41`（`POST /api/v1/runtime/applications/{applicationCode}/query` 与 `/query/aggregate`）。
- 前端：
  - grep `download|导出|export`（排除 TS 语法 `export` 关键字）在 `src/frontend/src` 无业务导出入口；列表渲染 `src/frontend/src/ui-runtime/list/ListRenderer.vue`、`DataList.vue` 无导出按钮；`bqm-query-adapter.ts:197-234` 仅调用 `/query` 与 `/query/aggregate`。
  - `e2e/tests/e2e.spec.ts` 无导出用例（`find e2e` 仅 `e2e/tests/e2e.spec.ts` 一个 spec）。
- 契约文档亦声明无导出端点：`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:4`、`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md:84-85`。

**结论**：确认无任何现有导出/报表端点或前端导出调用。

---

## 7. 是否存在第二套查询实现 / 绕过 BQM 的读取路径

grep `business.business_record` 的 SQL 全部命中如下：

| 位置 | 用途 | 是否列表查询旁路 |
|---|---|---|
| `src/backend/Modules/Query/Query.Infrastructure/Persistence/PostgresQueryExecutor.cs:468-470` | cursor 系统字段排序值回表（`LoadSystemSortValuesAsync`），使用已验证 plan 的 application/entity/record id，在已授权行之后执行 | 否（BQM 内部辅助） |
| `src/backend/Modules/BusinessData/BusinessData.Infrastructure/Repositories/PostgresBusinessRecordRepository.cs:51,57,226,253` | 单记录 `GetAsync`（按 id/identity，L51/57）与按引用计数/列表（`CountActiveByReferenceAsync`/`ListActiveByReferenceAsync`，L226/253）；后者由 `BusinessDataRuntime` 删除策略（Restrict/Cascade/SoftDelete）调用（`BusinessDataRuntime.cs:544`），由 `RuntimeRecordEndpoints`（`GET /{recordId:guid}` 等，`RuntimeRecordEndpoints.cs:20-55`）使用单记录路径 | 非 BQM 列表查询引擎；但存在“按引用读取记录”的旁路能力，导出不得复用（不经过 BQM 投影/记录范围/字段策略/用途校验） |
| `src/backend/Modules/Operation/Operation.Infrastructure/Persistence/PostgresOperationTransactionRunner.cs:93,122,163,192,212,248,283` | Operation 写事务内读取/写入记录 | 否（写路径） |
| `src/backend/Modules/BusinessData/BusinessData.Infrastructure/Indexing/PostgresStorageIndexCompiler.cs:216` | 索引编译扫描 | 否（定义/索引维护） |

- 查询主链路唯一入口：`QueryEndpoints` → `IQueryRuntime`（`QueryRuntime.QueryAsync/AggregateAsync`）→ `IQueryValidator` + `IQuerySqlCompiler` / `IAggregateSqlCompiler` → `PostgresQueryExecutor`。`QueryRuntime.cs:44-105`。
- 查询纯读测试：`tests/Query.IntegrationTests/Security/QueryReadPathPurityTests.cs:17-33`（读路径不写 storage_mapping）。
- 前端唯一查询适配器：`bqm-query-adapter.ts:197-234`。

**结论**：不存在第二套列表/聚合查询实现；导出必须走 BQM `IQueryRuntime` 链路（或在其内部扩展 export 模式），不得复用 `PostgresBusinessRecordRepository` 或直写 SQL。

---

## 8. 关键证据索引

- BQM 契约：`src/backend/Modules/Query/Query.Contracts/QueryModels.cs`、`QueryContractConstants.cs`、`QueryErrorCodes.cs`
- BQM 运行时：`src/backend/Modules/Query/Query.Application/Services/QueryRuntime.cs`、`Validation/QueryValidator.cs`、`Validation/QueryFieldCatalog.cs`、`Compilation/QuerySqlCompiler.cs`、`Compilation/QueryCursorProtector.cs`
- BQM 执行器：`src/backend/Modules/Query/Query.Infrastructure/Persistence/PostgresQueryExecutor.cs`
- A3：`src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationContractConstants.cs`、`AuthorizationModels.cs`、`FieldPolicyValidation.cs`；`Authorization.Application/Services/DefaultAuthorizationPdp.cs`、`RecordAuthorizationEvaluator.cs`；`Authorization.Infrastructure/Persistence/PostgresAuditTrail.cs`
- 宿主/端点/中间件/Worker：`src/backend/Platform.Api/Program.cs`、`Endpoints/QueryEndpoints.cs`、`Middleware/AuditMiddleware.cs`、`Workers/WorkflowTimerWorker.cs`、`Endpoints/OperationOutboxEndpoints.cs`
- 迁移：`database/migrations/001`–`010`
- 测试：`tests/Query.UnitTests/**`、`tests/Query.IntegrationTests/**`、`tests/Authorization.UnitTests/**`
- 契约文档：`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md`、`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md`
