# REM-004 导出能力 · PROTOCOL-CHANGE-REQUEST

- 状态标签：`PLAN_SUBMITTED`（提案，未批准；不得据此开始编码）
- 基线：`remediation/remaining-r0` @ `20270ec`
- 关联文档：`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md`（export/compute 契约草案）、`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md`（usages 模型）、`docs/phase-d-rebuild/protocol-changes/PCR-001-authorization-and-query.md`
- 影响工程：BQM（`src/backend/Modules/Query/**`）、A3（`src/backend/Modules/Authorization/**`）、D3 Runtime / Platform.Api、D1 契约/OpenAPI、D6 独立验证；相邻 REM-001（计算字段）、REM-005（UI）。

## 0. 变更摘要

当前仓库没有任何导出端点/导出任务/下载令牌/导出审计/导出限额；`FieldUsageExport` 仅有常量与策略校验接受，无执行点（证据见 `CURRENT-STATE.md §2.1`）。本 PCR 提案新增统一的业务数据导出协议，**强制复用 BQM `QueryRuntime` + A3**，并定义导出任务、下载令牌、`export` 用途执行、审计事件与限额。

## 1. 变更点清单

| 编号 | 变更点 | 类型 | 原因/现状 | 影响工程 | 兼容性 | 安全要求 | 测试要求 |
|---|---|---|---|---|---|---|---|
| PCR-EX-01 | 新增导出端点组：`POST .../exports`、`GET .../exports/{exportId}`、`POST .../exports/{exportId}/cancel`、`POST .../exports/{exportId}/download-token`、`GET .../exports/download/{token}` | 新协议/OpenAPI | 现状无导出端点（`Program.cs:100-121`、`QueryEndpoints.cs:11-41`）；导出必须独立受控端点，不得复用查询响应后前端拼接（PCR-004 §4.1） | D1、D3/Platform.Api、D6 | 新端点，无旧客户端破坏；需版本化契约与错误码 | 认证+业务主体校验（拒绝 bootstrap）、`RequireAuthorization`、应用级授权；错误不含字段值 | OpenAPI 契约测试、401/403/404/413/422/429/504 语义、真实 PG 正负向量 |
| PCR-EX-02 | 定义导出请求 DTO：复用 BQM `QueryRequest` 子集（`source`/`projection`/`relationships`/`filter`/`sort`）+ `fields`（显式导出字段）/`format=csv`/`mode=sync|async`/`idempotency_key`（可选）；冻结默认字段集语义（省略字段时服务端计算可导出集合）与“显式不可导出字段整单拒绝 403、不生成文件” | 契约 | 现状 `QueryRequest`（`QueryModels.cs:36-46`）无导出字段/模式；隐式投影会静默裁剪（`QueryRuntime.cs:282-296`），导出需显式拒绝避免存在性泄露与部分文件 | D1、BQM、D3、REM-005 | 新增 DTO；不改变查询请求契约；`projection` 语义与查询一致（别名仅影响列名，权限按 `field_id`） | 字段集合由服务端按 A3 策略确定；客户端字段列表不能绕过权限；禁止导出层“先全查再过滤字段” | 单元：字段集合/错误语义；真实 PG：403 不生成文件、默认字段集、别名不绕过 |
| PCR-EX-03 | `export` 用途执行点：在 BQM 导出校验链中消费 `FieldUsageExport`（根实体、关联/嵌套关联实体、每个导出字段）；规则：`usages == null` 兼容旧行为（仅按 `Level`）；`usages != null` 必须含 `export`，并叠加 `read` 可读（`Hidden`/`WriteOnly` 拒绝）；`Masked` 按 `MaskStrategy` 脱敏 | 契约+执行点 | `FieldUsageExport` 仅定义于 `AuthorizationContractConstants.cs:32`，`QueryValidator.EnsureFieldUsage`（L990-1004）未调用 `export`；现状无执行点 | BQM（`QueryValidator`/导出校验）、A3（策略/PDP）、D3 | 旧策略 `usages==null` 行为不变；新增 `export` 检查仅影响导出端点，不影响查询端点 | 必须在 SQL 执行前完成；关联实体独立 PDP + 目标 `RecordScope`（内联 SQL）；失败统一 403 稳定码且不回显字段值；不得提供“导出原值”硬编码开关（PCR-004 §4.4） | 单元/真实 PG：缺 `export` 403、Hidden/WriteOnly 403、Masked 脱敏、`usages==null` 兼容、关联/嵌套字段、记录范围、默认字段集 |
| PCR-EX-04 | 明确导出 `Action` 语义：Phase 1 建议复用 `AuthorizationRequest.Action="read"` + 字段 `export` 用途；若 A3 要求独立 `Action="export"`，需扩展 `AuthorizationRequest`/PDP 策略匹配并保持旧策略兼容与默认拒绝 | 契约（待 A3 决策） | `AuthorizationRequest`（`AuthorizationModels.cs:115-121`）仅有 `Action` 字符串；`QueryValidator.AuthorizeAsync` 固定 `ActionRead="read"`（L23,L216） | A3、BQM、D3 | 若新增 action：未配置 `export` 策略的旧租户默认拒绝（需迁移/说明）；若复用 `read`：无需策略迁移但需明确审计区分 | 默认拒绝、显式 deny 优先、Indeterminate fail-closed；不得把 bootstrap 当业务主体 | A3 单元（action 匹配/兼容）、真实 PG（仅 read 策略但无 export usage 拒绝；独立 export 策略正向） |
| PCR-EX-05 | 导出任务协议与状态机：`queued → running → completed | failed | cancelled | expired`；同步/异步边界（`Export:SyncMaxRows` 默认 2,000；超限不得静默截断，返回稳定 `EXPORT_LIMIT_EXCEEDED` 或引导异步）；任务归属主体快照（principal_id/active_department_id/application/entity/definition_version/规范化请求）；执行时重新 PDP 鉴权、策略/定义版本漂移 fail-closed；取消/重试（最多 3 次，仅可重试失败）/失败清理/租约回收/并发限制（每主体 2、全局 4–8） | 新协议 + 数据模型 | 现状无导出任务/Worker；仅 Operation Outbox/Workflow Timer 专用 BackgroundService（`OperationOutboxEndpoints.cs:186-245`、`WorkflowTimerWorker.cs:11-71`）；游标默认 15 分钟且绑定 principal/defver（`QueryCursorProtector.cs:27,272-313`） | D3/Platform.Api、BQM、A3、D1；迁移 011（若异步） | 新协议；同步模式可先交付；异步依赖新表/Worker（`BLOCKED: DEPENDENCY_UNAVAILABLE`） | 任务仅创建主体可访问；执行时重新授权；不跨主体复用；错误不含记录值；不依赖 1000 行静默截断（`PostgresQueryExecutor.cs:100-105`） | 真实 PG + 真实 Worker：状态机、取消、重试分类/上限、并发 429、租约回收、定义/策略漂移 fail-closed、多页完整性 |
| PCR-EX-06 | 下载令牌协议：短期不透明令牌（随机 256-bit 存 SHA-256 哈希，或 HMAC 签名），绑定 `export_id`+`file_id`+`principal_id`+`active_department_id`+`issued_at`+`expires_at`（默认 10 分钟，上限 24h）；一次性/限次；下载校验令牌+主体+任务状态+文件未清理；不暴露存储路径；令牌不写日志/审计明文 | 新协议 | 现状无文件/下载/令牌（CURRENT-STATE §3）；`AuditMiddleware` 不记录请求体/URL 细节 | D3/Platform.Api、A3、D1；文件存储基础设施（缺失） | 新协议；同步导出无令牌，不影响同步路径 | 令牌绑定主体与部门；过期/撤销/篡改/跨主体统一拒绝；文件私有访问；防路径穿越；审计 `export.token_issued/rejected/downloaded` | 单元：令牌签名/过期/绑定；真实 PG/文件：篡改/过期/跨主体/重复使用/文件过期/下载审计 |
| PCR-EX-07 | 导出审计事件：`export.requested/completed/failed/cancelled/downloaded/token_issued/token_rejected`；字段：principal_id、active_department_id、application、entity、definition_version、字段 ID 集合（排序）、筛选摘要（字段/操作符/规范化哈希，不含值）、排序摘要、关系别名/字段、行数、文件字节数、file_id、export_id、阶段、稳定错误码、correlation_id；**禁止**记录受限字段值/原值/文件内容/令牌明文/凭据 | 审计契约 | 现有 `AuditMiddleware` 仅 `http.request`（`AuditMiddleware.cs:46-59`），`operation.audit_event` 仅写路径；无导出事件 | A3（`IAuditTrail`/`auth.audit_event`）、D3、D6 | 复用现有 append-only `auth.audit_event`（`005_principal_department.sql:127-159`）无需改表；若需结构化查询可新增导出审计表（需批准） | append-only；不记录敏感值；拒绝/失败也记录但不泄露存在性；审计失败不影响主流程但告警 | 真实 PG 断言 `auth.audit_event` 行内容（含不含受限值/令牌）；审计失败容错 |
| PCR-EX-08 | 导出限额/配置：`Export:SyncMaxRows`(2,000)、`Export:MaxRows`(50,000)、`Export:MaxFileBytes`(50MB)、`Export:MaxFields`(50)、`Export:SyncTimeoutSeconds`(30)、`Export:JobTimeoutSeconds`(600)、`Export:FileTtlHours`(24)、`Export:MaxActiveJobsPerPrincipal`(2)、`Export:MaxConcurrentJobs`(4–8)、`Export:PageSize`(≤200)、`Export:RetryMax`(3)；批次 IN ≤200（`MaxInListItems`）；CSV UTF-8 BOM/RFC4180/公式注入防护 | 契约+配置 | 现状无导出限额；BQM 仅 `MaxPageSize=200`、`QueryTimeoutSeconds=10`、`MaxRequestBytes=256KiB`（`QueryContractConstants.cs:9,19,21`）；`MaxResultRows=1000` 静默截断不可依赖 | D1、D3/Platform.Api、BQM | 新配置默认值；不改变查询端点限额 | 超限必须显式失败（`EXPORT_LIMIT_EXCEEDED`/`EXPORT_TIMEOUT`）并清理；不得静默截断；CSV 防公式注入/响应头注入 | 单元：限额计算；真实 PG/文件：超限拒绝、文件大小、超时、并发 429、清理 |
| PCR-EX-09 | to-many 主从明细导出：方案 A（推荐，不改 BQM）：导出编排层对明细实体发起子实体为根的 BQM 查询，按父引用字段 `in` 父 ID 分批（≤200），同一主体 + 子实体 A3/`export` 校验；方案 B（备选，需 BQM 协议扩展）：BQM 新增导出专用 to-many 模式（如 `export_children`）并定义行数上限/授权/整形 | 协议（需主控选型） | BQM 禁止 to-many `project`（422 `QUERY_FANOUT_RISK`，`QueryValidator.cs:882-888`、`QuerySqlCompiler.cs:471-480`）；Phase 1 范围含主从表导出 | BQM、D3、D1、REM-005 | 方案 A 不改查询契约，仅新增导出编排；方案 B 改变 BQM 契约需版本兼容 | 两种方案均不得绕过子实体 A3/字段 export/记录范围；不得直查 `business_record`；输出格式/行数计入总限额 | 真实 PG：主从 to-one project、to-many 方案 A 分批 200 边界与父 ID 映射、子实体越权拒绝、行数/大小限额 |
| PCR-EX-10 | 计算字段导出依赖传播接口（与 REM-001 联动）：导出侧消费 REM-001 的依赖图/权限判定，执行 `F` 自身 `export`+`read` ∩ 依赖闭包 `read` ∩ 依赖 `compute` ∩ 聚合依赖叶子 `aggregate` 与目标实体范围 ∩ 最严脱敏；基线显式 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`、默认集合排除 | 契约（依赖 REM-001） | 当前 `compute` 无执行点、无依赖图/循环检测（`QueryFieldCatalog.cs:106-165`、`QueryValidator.cs:947-969`；PCR-004 §3.3） | REM-001（Definition/BQM）、REM-004、A3 | 基线行为不变（派生字段拒绝）；REM-001 落地后导出接入依赖传播，需共同定义接口版本 | 依赖字段受限 → 派生字段不可导出；不通过计算值反推；失败统一 403 且不含依赖值；脱敏取最严 | REM-001 向量在导出端点复跑：Hidden/WriteOnly/Masked 依赖、多层/聚合依赖、无环/有环（发布期） |
| PCR-EX-11 | 导出错误码体系：`EXPORT_LIMIT_EXCEEDED`、`EXPORT_TIMEOUT`、`EXPORT_NOT_FOUND`、`EXPORT_NOT_READY`、`EXPORT_CONCURRENCY_EXCEEDED`、`EXPORT_DOWNLOAD_TOKEN_INVALID`、`EXPORT_AUTHORIZATION_DENIED`、`EXPORT_DEFINITION_CHANGED`；字段权限错误复用 `QUERY_FIELD_FORBIDDEN`/`QUERY_FIELD_USAGE_FORBIDDEN` 或新增 `EXPORT_FIELD_*`（PCR 冻结） | 契约 | 现状仅查询错误码（`QueryErrorCodes.cs`）；导出失败语义需稳定且不泄露 | D1、BQM、D3、REM-005 | 新增错误码；复用查询错误码可保持客户端一致 | 所有错误仅 `code/message/correlation_id`（及可选诊断），不含字段值/记录存在性；受限记录不进入文件 | 契约测试：每个错误码 HTTP 状态与响应体；不泄露断言 |
| PCR-EX-12 | 数据库迁移 011（异步导出）：`export.job`、`export.file`、`export.download_token`（字段/索引/约束见 `IMPLEMENTATION-PLAN.md §9`）；同步导出不建表 | Schema/迁移 | 迁移 001–010 无文件/导出表（CURRENT-STATE §3）；异步任务/文件/令牌需持久化 | D3/Platform.Api、DBA/迁移归属 | 新增迁移，不改现有表；需幂等/可回滚说明 | 任务/文件/令牌按主体隔离查询；令牌仅存哈希；文件私有；TTL 清理 | 迁移测试（真实 PG 001→011 幂等）；任务/令牌隔离与清理测试 |
| PCR-EX-13 | 文件存储抽象与实现（异步导出依赖）：`IExportFileStore`（Put/Get/Delete/Exists + 私有访问）、本地临时目录或对象存储实现、真实文件服务集成测试；不得用 Mock 冒充能力 | 基础设施协议 | 现状无文件存储/下载服务（grep 仅业务 storage_mapping 元数据） | 平台基础设施、D3、D6 | 新增接口；同步路径不依赖 | 私有访问、路径随机/白名单、权限最小化、TTL 清理、内容仅整形后 CSV | 真实文件服务集成测试（非 Mock）：写入/读取/删除/TTL/并发/路径安全 |

## 2. 需要 PCR 决策的开放点

1. **导出 `Action`**：复用 `read` + 字段 `export` 用途（推荐 Phase 1，兼容旧策略），还是新增 `Action="export"`（需 A3 策略迁移/默认拒绝）？（PCR-EX-04）
2. **同步/异步 Phase 1 交付范围**：若文件存储/任务框架未批准，是否先只交付同步 CSV（≤2,000 行）并将异步标记 `BLOCKED: DEPENDENCY_UNAVAILABLE`？
3. **to-many 主从明细方案**：方案 A（子实体 BQM 分批，推荐，不改 BQM）还是方案 B（BQM 新增 export_children 模式）？（PCR-EX-09）
4. **CSV 主从格式**：扁平行（父列重复 + 明细列）还是主从两段式分节；需 REM-005/D6 确认。
5. **字段权限错误码**：复用 `QUERY_FIELD_FORBIDDEN`/`QUERY_FIELD_USAGE_FORBIDDEN` 还是新增 `EXPORT_FIELD_*`。
6. **默认字段集**：列表导出省略字段时由服务端返回可导出字段集合；是否允许客户端请求“全部可导出字段”通配（建议显式或省略，禁止 `*` 绕过逐字段校验）。
7. **定义版本策略**：导出创建时固定已发布版本快照读取，还是始终按最新发布并在漂移时 fail-closed（推荐后者 Phase 1，避免跨版本混读；需与 PCR-002 发布一致性对齐）。
8. **审计存储**：复用 `auth.audit_event`（无迁移）还是新增 `export.audit_event`（结构化查询/保留策略更清晰，需迁移）。

## 3. 兼容性说明

- 查询端点/查询契约不变；`FieldUsageExport`/`FieldUsageCompute` 常量与 `FieldPolicyValidation` 已存在，不改变策略 JSON 格式与旧策略（`usages == null`）行为（`AuthorizationModels.cs:96-101`、`FieldPolicyValidation.cs:5-13`、`FieldPolicyRuleTests.cs:51-65`）。
- 新增导出端点/错误码/DTO 为增量契约；REM-005 按能力检测选择同步/异步；未实现异步时返回明确错误/仅提供同步。
- 若新增 `Action="export"` 或导出表，需要迁移与策略默认拒绝说明，不得默认放开旧租户。
- 导出不改变 BQM 现有 `MaxResultRows=1000` 行为，但导出不得依赖该截断作为完整性保证；导出侧限额显式报错。

## 4. 安全不变量（批准前置）

1. 导出必须走独立受控端点，认证+业务主体校验，拒绝 bootstrap；任务/文件/令牌仅创建主体访问。
2. 根实体与每个关联/嵌套关联实体分别调用 A3 PDP；`RecordScope` 在 SQL 编译期内联；禁止“先全查后过滤”。
3. 每个导出字段执行 `read` + `export` 用途校验；`Hidden`/`WriteOnly` 拒绝；`Masked` 脱敏；不可导出字段整单拒绝，不生成部分文件。
4. 计算字段按 REM-001 依赖闭包传播（`export`+`read`+`compute`+聚合 `aggregate`+最严脱敏）；基线显式 422。
5. 导出复用 BQM `QueryRuntime`/`QueryValidator`/`QuerySqlCompiler`/`PostgresQueryExecutor`；禁止第二套查询引擎/直连 `business_record`/前端拼装裁剪。
6. 文件/令牌私有访问、短期过期、绑定主体与部门、TTL 清理；CSV 公式注入与响应头注入防护。
7. 审计覆盖请求/完成/失败/取消/下载/令牌事件，记录主体/应用/实体/字段集合/筛选摘要/行数/文件标识，不记录受限字段值/令牌明文/文件内容。
8. 测试必须真实 PostgreSQL + 真实文件服务（异步阶段），禁止 Mock 冒充能力。

## 5. 影响与测试要求汇总

- 受影响工程/文件范围（实施阶段，需批准后）：
  - 契约：D1/OpenAPI、错误码、导出 DTO；
  - BQM：导出校验入口/`export` 用途执行/限额（`QueryValidator`/Query 模块）；
  - A3：确认 Action 语义/审计事件/策略兼容（`DefaultAuthorizationPdp`、`IAuditTrail`）；
  - D3/Platform.Api：`ExportEndpoints`、导出编排服务、Worker、文件存储适配、`Program.cs` 注册；
  - 迁移：`database/migrations/011_export.sql`（若异步）；
  - REM-001：依赖图/权限传播接口（导出消费）；
  - REM-005：导出 UI 入口与下载交互；
  - D6：真实 PG/真实文件/E2E 验收用例。
- 测试要求：见 `TEST-COVERAGE-ANALYSIS.md §3` 与 `IMPLEMENTATION-PLAN.md §10/§8.6`；每个 PCR 变更点至少对应正向+负向真实 PG 用例，权限拒绝/脱敏/范围/不泄露存在性/审计内容必须有断言；异步文件/令牌/任务测试不得使用 Mock 替代真实文件服务。

## 6. 批准与阻塞

- 本 PCR 提案当前状态：`PLAN_SUBMITTED`，未批准前不得实现或启用导出能力。
- 阻塞：
  - `BLOCKED: CONTRACT_UNDEFINED`：PCR-EX-01～11 需主控/上游批准（BQM/A3/D1/D3）；
  - `BLOCKED: DEPENDENCY_UNAVAILABLE`：文件存储/下载服务、通用任务框架/迁移 011（异步导出）；
  - `BLOCKED: DEPENDENCY_UNAVAILABLE`（条件性）：REM-001 计算字段依赖图/`compute` 执行点（REM-001 合并后导出接入）。
