# REM-004 导出能力 · DEPENDENCY-MAP

- 状态标签：`PLAN_SUBMITTED`
- 基线：`remediation/remaining-r0` @ `20270ec`
- 说明：本文件列出导出能力对上游/相邻能力的依赖、当前可用性、缺失项、接口面与阻塞状态；不修改任何代码/契约。

## 1. 依赖总览

| 依赖 | 当前状态 | 证据 | 对 REM-004 的影响 | 阻塞代码 |
|---|---|---|---|---|
| BQM 查询引擎（`IQueryRuntime` / `IQueryValidator` / `IQuerySqlCompiler` / `PostgresQueryExecutor`） | **可用**（分页/投影/关联/真实 PG 执行已具备；无 export 模式与大数据量导出限额） | `QueryRuntime.cs:44-105`；`QueryValidator.cs:52-131,268-316,756-792,794-936`；`QuerySqlCompiler.cs:60-171`；`PostgresQueryExecutor.cs:70-200`；测试 `QueryApiTests.cs`、`QueryFieldUsageAuthorizationTests.cs` | 导出必须复用其校验/编译/执行/整形；需新增导出用途复核与限额，不新建查询引擎 | `BLOCKED: CONTRACT_UNDEFINED`（export 执行点/导出协议未定义）；to-many 明细另见 `BLOCKED: CONTRACT_UNDEFINED`（GAP-EX-006） |
| A3 授权（PDP、`RecordScope`、`FieldPolicyRule.usages`、`FieldUsageExport`、`FieldUsageCompute`、脱敏 `IFieldMasker`） | **部分可用**：PDP/记录范围/字段策略/用途白名单/脱敏已实现；`export`/`compute` 无执行点 | `AuthorizationContractConstants.cs:27-48`；`AuthorizationModels.cs:67-101`；`DefaultAuthorizationPdp.cs:161-264`；`RecordAuthorizationEvaluator.cs:161-207`；`QueryValidator.cs:990-1004`；`QueryRuntime.cs:329-343,364-380` | 导出授权直接依赖 A3；需在导出执行点消费 `export`，并在计算字段落地后消费 `compute` 依赖闭包；`usages == null` 兼容语义必须保持 | `BLOCKED: CONTRACT_UNDEFINED`（export 执行语义/是否独立 action 需 PCR） |
| 文件存储 / 下载服务（对象存储/本地文件、文件元数据、下载端点、下载令牌） | **缺失**（全仓无实现；仅业务字段 storage_mapping/storage_index 元数据） | `database/migrations/001`–`010` 无文件表；grep `FileStorage/Blob/Download/Attachment` 无业务命中；`Program.cs:100-121` 无下载路由；`StorageMappingCompiler.cs` 为字段存储映射非文件服务 | 异步导出/大文件/下载令牌/文件访问权限/清理无法实现；同步 CSV 响应可暂不依赖文件存储 | `BLOCKED: DEPENDENCY_UNAVAILABLE`（异步导出）；同步路径仍需导出协议批准 |
| 后台任务执行框架（通用 job/worker/租约/重试/清理） | **仅模式可复用，无通用框架**：`OutboxDispatcherHostedService`（Operation 专用，条件注册）、`WorkflowTimerWorker`（Workflow 专用，条件注册） | `OperationOutboxEndpoints.cs:186-245`；`WorkflowTimerWorker.cs:11-71,80-95`；`Program.cs:55-64`；`006_operation_workflow_runtime.sql:189`（仅 outbox_event） | 异步导出任务执行、取消、重试、并发控制、清理需新建任务表/Worker/租约；可复用 `BackgroundService + IServiceScopeFactory + 轮询 + TimeProvider` 模式 | `BLOCKED: DEPENDENCY_UNAVAILABLE`（异步导出） |
| 审计（`IAuditTrail` / `auth.audit_event`，append-only） | **可用（通用请求审计）**；无导出专用事件 | `AuditMiddleware.cs:24-67`；`PostgresAuditTrail.cs:14-100`；`005_principal_department.sql:127-159`；`006_operation_workflow_runtime.sql:147-187`（Operation 审计） | 可复用 `IAuditTrail.RecordAsync` 记录 `export.*` 事件；需定义事件字段与“不记录受限值/令牌”规则 | 非阻塞（协议需在 PCR 中补充审计事件定义） |
| 定义/发布版本解析（Published 实体/关系、定义版本、只读供给） | **可用**（BQM 只读解析已发布实体/关系；`QueryReadPathPurityTests` 验证纯读） | `QueryValidator.cs:133-192`；`QueryValidator.cs:156-161`；`QueryRuntime.cs`；`QueryReadPathPurityTests.cs:17-33`；`QueryCursorProtector.cs:282`（defver 绑定） | 导出需记录/绑定定义版本，处理长任务期间发布版本变化（fail-closed 或重新授权）；不写 storage_mapping | 非阻塞（漂移策略需 PCR 明确） |
| 前端/UI 运行时（REM-005） | **未接入导出**（列表渲染无导出入口；BQM 适配器仅 query/aggregate） | `ListRenderer.vue`/`DataList.vue`（无 export）；`bqm-query-adapter.ts:197-234`；`e2e/tests/e2e.spec.ts` 无导出用例 | 导出按钮/字段选择/筛选导出/任务进度/下载由 REM-005 接入；后端先冻结端点与权限错误语义 | 非阻塞 Phase 1 后端，但阻塞端到端验收 |
| 计算字段（REM-001） | **缺失**（无计算引擎/依赖图；查询层派生字段 422 拒绝/隐式裁剪；`compute` 无执行点） | `QueryFieldCatalog.cs:106-165`；`QueryValidator.cs:947-969`；`QueryRuntime.cs:263-266,284-287`；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:38-76` | 基线导出按 422 拒绝派生字段即可；REM-001 合并后导出必须接入依赖闭包权限传播与 `export`+`read`+`compute`+脱敏复核，否则出现越权面 | 当前非阻塞；REM-001 落地后成为导出安全前置（`BLOCKED: DEPENDENCY_UNAVAILABLE` 直至接口提供） |
| D1 契约/OpenAPI/错误码 | **需新增**：无导出 DTO/错误码/端点契约 | `QueryModels.cs:36-87`（仅查询模型）；`QueryErrorCodes.cs`（仅查询错误码）；`docs/phase-d-rebuild/agent-plans/IMPLEMENTATION-PLAN-TEMPLATE.md`（需提交计划与 PCR） | 导出契约（请求/任务/下载令牌/错误码）需 D1/主控批准并版本化 | `BLOCKED: CONTRACT_UNDEFINED` |
| 数据库迁移（011 导出表） | **不存在** | `database/migrations/` 001–010；`README.md` | 异步任务/文件/令牌需新迁移；同步路径无新表 | `BLOCKED: DEPENDENCY_UNAVAILABLE`（异步）；迁移需批准 |

## 2. 与 BQM 的接口面

- 复用入口：`IQueryRuntime.QueryAsync(applicationCode, rawRequest, principal, cancellationToken)`（`QueryAbstractions.cs:132-138`）。
- 复用校验：`IQueryValidator.ValidateAndAuthorizeAsync`（`QueryAbstractions.cs:87-94`）；导出新增 `export` 用途复核应扩展在同一校验链（建议在 `QueryValidator`/Query 模块内提供导出校验入口，返回同一 `ValidatedQueryPlan` 或扩展 plan 携带 `ExportableFields`），不得在导出层复制字段/关系解析。
- 复用 SQL/执行：`IQuerySqlCompiler.Compile`、`IQueryExecutor.ExecuteListAsync`（`QueryAbstractions.cs:109-130`）；分页模式/游标语义沿用 `QueryCursorProtector`（`QueryCursorProtector.cs:19-265`）。
- 需要 BQM 配合的变更点（详见 `PROTOCOL-CHANGE-REQUEST.md`）：
  1. `export` 用途校验执行点（根/关联/嵌套，执行前）；
  2. 导出分页迭代契约（是否新增 `export` 模式/专用请求 DTO，或复用 `QueryRequest` 子集）；
  3. 大导出限额与 `MaxResultRows` 静默截断的导出侧处理（不得静默丢行）；
  4. to-many 主从明细：方案 A（导出编排层子实体 BQM 分批查询，无需 BQM 改动）或方案 B（BQM 新增 export_children 模式，需 PCR）；
  5. 定义版本漂移/cursor 过期在长任务中的语义（fail-closed/重新授权）。
- 不依赖/不复用：`PostgresBusinessRecordRepository`（单记录仓库）、`PostgresOperationTransactionRunner`（写事务）、`PostgresStorageIndexCompiler`（索引编译）。

## 3. 与 A3 的接口面

- 复用：`IAuthorizationPdp.EvaluateAsync`（`AuthorizationAbstractions.cs:80-88`）获取 `AuthorizationDecision`（`RecordScope`、`FieldPolicies`、`AllowAggregate`）；`RecordScopeAst`/`FieldPolicyRule`（`AuthorizationModels.cs:67-101`）；`IFieldMasker`（`DefaultFieldMasker.cs`）脱敏；`IAuditTrail`（`AuthorizationAbstractions.cs:35-37`）审计。
- 需要 A3 配合的变更点：
  1. 明确导出是否复用 `Action="read"` + 字段 `export` 用途，或新增 `Action="export"`（若新增，需 PDP/策略兼容与默认拒绝语义，旧策略 `usages == null` 行为不得改变）；
  2. `FieldUsageExport` 执行点与错误码映射（403 `QUERY_FIELD_USAGE_FORBIDDEN` 或 `EXPORT_*`，PCR 决定）；
  3. 导出审计事件字段规范（主体/部门/字段集合/筛选摘要/行数/文件标识，不记录受限值/令牌）；
  4. 计算字段依赖传播（与 REM-001 共同定义：`compute`、依赖闭包、`aggregate`、最严脱敏）。

## 4. 与 REM-001（计算字段）的接口面

- REM-001 需提供（契约待其定义，REM-004 只消费）：
  - 计算字段元数据：`field_id`、结果类型、声明式表达式、依赖字段集合（含关系/聚合路径）、可声明用途；
  - 发布期静态校验：依赖存在、无环（含传递/关系/聚合环）、深度/节点预算、发布快照固化依赖图（对应 PCR-004 §3.1）；
  - 权限传播接口/判定：给定主体与字段，返回派生字段是否可读/可导出及依赖闭包失败原因（不得返回依赖字段值）；
  - 查询侧对 `compute`/派生字段的执行与 422/403 语义（REM-001 落地后替换当前 `QUERY_DERIVED_FIELD_UNSUPPORTED` 防御性拒绝）。
- REM-004 导出侧承诺：
  - 在 `export` 字段校验阶段调用 REM-001 依赖闭包判定：`F` 自身 `export`+`read` ∩ 依赖闭包 `read` ∩ 依赖 `compute` ∩ 聚合依赖叶子 `aggregate` 与目标实体记录范围 ∩ 最严脱敏传播；
  - 不自行解析表达式/依赖图；不在导出层降级为 null 或省略显式请求字段；失败统一 403 稳定码且不泄露依赖值；
  - 默认导出字段集排除不可用派生字段；显式请求不可用派生字段整单拒绝；
  - 测试联动：REM-001 的 `Hidden`/`WriteOnly`/`Masked` 依赖泄漏向量需在导出端点复跑真实 PG 用例。
- 当前状态：REM-001 未实现；Phase 1 导出按 422 拒绝派生字段（与 `QueryValidator.cs:947-969` 一致），待 REM-001 合并后接入。

## 5. 与 REM-005（UI）的接口面

- 后端提供给 REM-005：
  - 导出端点与 DTO/OpenAPI（创建/状态/取消/下载令牌/下载）；同步流式与异步任务两种模式（若异步未落地则仅同步，UI 需按能力降级/提示）；
  - 错误码与稳定失败语义（403 字段/用途、422 派生/限额、429 并发、404/410 令牌/文件过期）；不返回字段值；
  - 导出字段元数据：可导出字段集合可由服务端按策略返回（或由导出响应/校验错误告知），前端只展示可选字段，不自行判定安全；
  - 下载方式：同步响应直接浏览器下载；异步使用短期下载令牌/受控下载端点，不暴露存储路径。
- REM-005 需保证：
  - 导出入口（列表工具栏/筛选后导出/字段选择）调用服务端导出端点；**不得**从 `/query` 结果在前端拼 CSV 或裁剪字段（禁止仅前端控制导出字段）；
  - 前端可按服务端返回的可导出字段展示选择项，但最终以服务端 403/422 为准；
  - 任务进度/取消/下载交互与状态机一致；错误提示不展示受限字段信息；
  - E2E 使用真实 API/数据库（含权限拒绝/脱敏/令牌过期/取消场景），不使用 Mock 结果冒充导出能力。

## 6. 阻塞与解除条件

| 阻塞代码 | 依赖/缺口 | 解除条件 |
|---|---|---|
| `BLOCKED: CONTRACT_UNDEFINED` | 导出端点/任务/下载令牌/限额/审计/export 执行语义未定义（GAP-EX-001/002/009/010/011/014） | 主控/上游批准 `PROTOCOL-CHANGE-REQUEST.md`，冻结 OpenAPI/契约/错误码/迁移方案 |
| `BLOCKED: CONTRACT_UNDEFINED` | to-many 主从明细导出方案（GAP-EX-006） | 批准方案 A（子实体 BQM 分批查询）或方案 B（BQM 协议扩展 PCR）；Phase 1 计划默认方案 A |
| `BLOCKED: DEPENDENCY_UNAVAILABLE` | 文件存储/下载服务、通用任务框架（GAP-EX-003/004） | 新建/批准文件存储抽象与实现、导出任务表/Worker/迁移；或批准 Phase 1 仅同步导出并延后异步 |
| `BLOCKED: DEPENDENCY_UNAVAILABLE`（条件性） | 计算字段依赖图与 `compute` 执行点（GAP-EX-007，REM-001） | REM-001 交付依赖图/权限传播接口并合并；导出侧接入并补真实 PG 测试 |
| 非阻塞 | REM-005 UI 入口、D6 独立验证 | 后端契约冻结后并行接入；E2E 真实环境验收 |
