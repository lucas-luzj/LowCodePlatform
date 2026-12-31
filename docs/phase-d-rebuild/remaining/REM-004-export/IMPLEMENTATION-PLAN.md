# REM-004 导出能力 · IMPLEMENTATION-PLAN

- 工作包：DOC-D-REMAINING-001 / REM-004 导出能力
- 状态标签：`PLAN_SUBMITTED`
- 基线：`remediation/remaining-r0` @ `20270ec`（Gate R0 只读调查，未编码）
- 前置批准：本计划与 `PROTOCOL-CHANGE-REQUEST.md` 需主控/上游（BQM、A3、D3）批准后方可进入编码；涉及文件存储/任务框架的新建基础设施需单独批准迁移与工程归属。
- 设计约束：**必须复用 BQM `QueryRuntime` 与 A3 PDP/字段策略**，不新建第二套查询引擎，不绕过 BQM 直读 `business.business_record`，不依赖前端控制字段/权限，不用 Mock 替代真实 PostgreSQL/真实文件服务测试。

---

## 1. 目标与非目标

### 1.1 目标（Phase 1）

提供统一、安全、可审计的**业务数据导出**能力：

- 当前列表导出：按列表当前筛选/排序/字段视图导出根实体记录；
- 按筛选导出：复用 BQM `filter`/`sort` 语义（含 `exists` 关联过滤）；
- 指定字段导出：显式字段集合 + 别名，按权限裁剪/脱敏后输出；
- 主从表导出：根实体 + to-one 关联投影；to-many 明细按批准方案处理（见 §3.4）；
- 导出格式：**仅 CSV**（UTF-8 BOM，RFC 4180 转义，防 CSV 公式注入）；
- 审计：导出请求/完成/失败/取消/下载均可追溯，不记录受限字段值。

### 1.2 非目标（Phase 1 明确不做）

- 不做 PDF、Word/Excel 模板引擎、报表设计器、定时报表、BI/数据仓库同步、跨应用导出；
- 不做前端拼装 CSV 或前端裁剪字段（前端只负责发起/下载）；
- 不做“绕过 BQM 的专用 SQL 导出”（例如直查 `business_record` 或自定义 SELECT 投影）；
- 不做对计算字段的独立表达式求值（由 REM-001 提供，导出只做权限复核与依赖传播接入）；
- 不做跨实体任意 join 的导出查询语言扩展（to-many 明细见 §3.4 的批准选项）。

---

## 2. 工程与目录（拟建，待批准）

- 复用：`src/backend/Modules/Query/**`（BQM 校验/编译/执行/运行时）、`src/backend/Modules/Authorization/**`（A3 PDP/字段策略/审计）。
- 拟新增（D3 Runtime 侧，具体工程名待主控确认）：
  - 导出契约与模型：`src/backend/Modules/Export/Export.Contracts/**`（请求/任务/状态/错误码/下载令牌 DTO）或并入 Query.Contracts 的 `export` 子命名空间（需 D1 契约评审）；
  - 导出应用服务：`src/backend/Modules/Export/Export.Application/**`（导出编排、BQM 迭代、CSV 写入、字段权限复核、任务状态机）；
  - 导出基础设施：`src/backend/Modules/Export/Export.Infrastructure/**`（任务仓储、文件存储抽象实现、清理/执行 Worker 依赖、下载令牌存储/签名）；
  - 宿主端点：`src/backend/Platform.Api/Endpoints/ExportEndpoints.cs` + `Program.cs` 注册；
  - 迁移：`database/migrations/011_export.sql`（导出任务表、导出文件表/下载令牌表，见 §9；仅在批准后新增）；
  - 前端（REM-005 负责）：列表/视图导出入口与任务进度/下载交互，不生成 CSV。
- 导出端点拟议路径（需 PCR 冻结）：
  - `POST /api/v1/runtime/applications/{applicationCode}/exports`（创建导出请求：同步返回文件流或返回 202 + 任务）
  - `GET /api/v1/runtime/applications/{applicationCode}/exports/{exportId}`（查询任务状态/元数据）
  - `POST /api/v1/runtime/applications/{applicationCode}/exports/{exportId}/cancel`（取消异步任务）
  - `POST /api/v1/runtime/applications/{applicationCode}/exports/{exportId}/download-token`（签发下载令牌，或创建时返回）
  - `GET /api/v1/runtime/exports/download/{token}`（受控下载；校验令牌 + 主体 + 过期 + 审计）
- 所有端点 `RequireAuthorization()`，使用 `AdminIdentity.RequireBusinessPrincipalContext`（与 `QueryEndpoints.cs:53,67` 一致），拒绝 bootstrap 凭据。

---

## 3. 第一阶段范围

### 3.1 当前列表导出

- 输入：`applicationCode`、`source.entity_id`、当前列表的 `filter`、`sort`、`projection`（或视图字段集）、`format=csv`。
- 服务端以 BQM `QueryValidator`/`QueryRuntime` 语义校验并执行；默认分页大小取 `page_size`（≤200，建议导出内部固定 200），按 cursor 或 offset 迭代，直到 `has_more=false` 或达到导出上限。
- 输出列顺序与字段别名由服务端确定并写入导出元数据/CSV 表头；不输出 `id/version` 之外未请求的隐藏字段。
- 导出不返回未脱敏值：`Masked` 字段按 `MaskStrategy` 脱敏（复用 `QueryRuntime.ApplyMask`，`QueryRuntime.cs:364-380`）。

### 3.2 按筛选导出

- 复用 BQM `filter` AST 与 SQL 编译（`FilterAstParser`、`QuerySqlCompiler.CompileFilterNode` L516-525、`AppendRelatedRecordPredicates` L449-469）；筛选字段必须通过 `filter` 用途与可读校验（`QueryValidator.cs:318-362`）。
- 导出前必须做行级授权：根实体与每个关联实体的 `RecordScope` 在 SQL 谓词内联（`QuerySqlCompiler.cs:83-89,449-469`），禁止“先导出后过滤”。
- 筛选摘要写入审计（仅字段 ID/操作符/规范化条件哈希或结构化摘要，不记录受限字段值）。

### 3.3 指定字段导出

- 请求显式 `projection` 时：
  - 逐字段校验存在性（不存在 → 400 `QUERY_FIELD_UNKNOWN`）、可读性（`Hidden`/`WriteOnly` → 403 `QUERY_FIELD_FORBIDDEN`）、`read` 与 `export` 用途（`usages != null` 且不含 `export` → 403 `QUERY_FIELD_USAGE_FORBIDDEN`）；任一字段不满足 → **整单拒绝 403，不生成文件、不返回部分数据**；
  - 派生字段：基线按 422 `QUERY_DERIVED_FIELD_UNSUPPORTED` 显式拒绝（与查询一致）；REM-001 后按 §5.4 依赖闭包复核。
- 未显式给出字段（列表默认导出）时：
  - 服务端计算“可导出字段集合”= 已发布实体字段 ∩ 可读（非 Hidden/WriteOnly）∩ `usages` 为空或包含 `export` ∩ 非派生（REM-001 后按依赖闭包判定）；
  - 仅对可导出字段生成列，不请求/不输出不可导出字段；此默认集合须在响应/任务元数据中可见（字段 ID 列表），便于审计与客户端展示。
- 不允许客户端通过 `projection` 指定别名绕过字段 ID 校验（别名仅影响 CSV 表头，权限按 `field_id` 校验）。

### 3.4 主从表导出

- **根 + to-one 关联**（`one_to_one` / 方向正确的 `many_to_one`）：复用 BQM `relationships[].mode = "project"`，关联实体独立 PDP（`QueryValidator.cs:890-893`）、目标 `RecordScope` 内联（`QuerySqlCompiler.cs:449-469`）、关联字段同样校验 `export`+`read` 与脱敏；CSV 列名使用关系别名路径（如 `customer.name`）。
- **根 + to-many 明细**（`one_to_many` / `many_to_many`）：
  - 现状 BQM 明确禁止 to-many `project`（422 `QUERY_FANOUT_RISK`，`QueryValidator.cs:882-888`、`QuerySqlCompiler.cs:471-480`），单次 BQM 无法返回子行。
  - **推荐 Phase 1 方案 A（不扩展 BQM，不绕过 BQM/A3）**：导出编排层对每个明细实体发起**子实体为根**的 BQM 查询：
    1. 先按 BQM 查询父实体当前页（≤200 行/页），取得父记录 ID 集合；
    2. 以子实体为 `source.entity_id`，用关系定义中的父引用字段（`ResolvedRelationshipDefinition.TargetFieldId`/方向）构造 `filter`：`in` 父 ID 列表，每批 ≤ `MaxInListItems = 200`（`QueryContractConstants.cs:15`）；
    3. 子实体查询同样走 `QueryValidator`（A3 独立 PDP/记录范围）+ `export` 字段校验 + `QueryRuntime` 整形；
    4. 导出层按父 ID 分组写入“父行 + 展开明细行”或主从两段式 CSV（格式需在 PCR 冻结，建议主从分节或独立 sheet 不适用于 CSV，采用“主记录列 + 明细列 + 父引用键”扁平行，行数计入总量）。
  - **备选方案 B（需 BQM 协议扩展 PCR）**：为导出模式新增 BQM `relationships[].mode = "export_children"`（受限、仅导出、按父批量返回子数组、强制行数上限与授权），由 BQM 统一编译/整形。该方案改动 BQM 核心，Phase 1 默认不采用，仅在主控要求单请求主从时走 PCR。
  - 无论 A/B，均不得直查 `business.business_record`，不得跳过子实体 A3/字段权限。
- 嵌套深度沿用 BQM `MaxRelationDepth = 2`（`QueryContractConstants.cs:10`）；超出按 422 `QUERY_RELATIONSHIP_DEPTH_EXCEEDED` 拒绝。

---

## 4. 导出任务协议

> 本节为协议提案，需写入 PCR 并由主控批准；同步/异步边界与任务归属主体是安全关键。

### 4.1 同步 / 异步边界

- **同步导出（streaming CSV）**：
  - 适用：预计/实际行数 ≤ `Export:SyncMaxRows`（建议 2,000，可配置）、字段数 ≤ 50、单页迭代可在 `Export:SyncTimeoutSeconds`（建议 30s，且单次 BQM 查询仍受 10s 超时约束）内完成；
  - 行为：`POST /exports` 直接返回 `200 OK`、`Content-Type: text/csv; charset=utf-8`、`Content-Disposition: attachment; filename=...`，边查边写响应流（不落盘、无下载令牌）；
  - 超限处理：若迭代中发现超过 `SyncMaxRows`，**不得静默截断**：终止并返回 422/413 稳定错误 `EXPORT_LIMIT_EXCEEDED`（建议 422）或提示改用异步（若异步可用）；已写出的部分响应必须明确失败/不产生可下载文件（HTTP 流式场景下通过预检 count 或先物化小批量避免半截文件；建议先执行 count 查询或限制同步最多 2,000 行并在超限时中断连接并记录审计失败）。
- **异步导出（任务 + 文件）**：
  - 适用：超过同步阈值、或客户端显式 `async=true`、或需要下载令牌/断点重试；
  - 行为：`POST /exports` 返回 `202 Accepted` + `{ export_id, status: "queued" }`；后台 Worker 执行；完成后状态 `completed`，返回文件元数据与（或单独签发）下载令牌；
  - 异步依赖：导出任务表 + 文件存储 + Worker（当前缺失，见 `GAP-EX-003/004`；未落地前 Phase 1 仅能交付同步路径，或需先批准基础设施）。
- 同步/异步阈值、最大行数、超时均为协议常量，写入契约并由配置覆盖（禁止客户端无限放大）。

### 4.2 任务归属主体

- 任务记录必须绑定**服务端校验后的主体快照**：
  - `principal_id`、`active_department_id`、`application_id/application_code`、`entity_code`、`entity_definition_version`（发布版本）、导出请求的规范化查询（source/projection/relationships/filter/sort/字段集/格式/筛选摘要）；
  - 创建时由 `AdminIdentity.RequireBusinessPrincipalContext` 取得，不接受客户端传入的主体/部门/角色（与 `QueryApiTests.cs:371` 的“忽略客户端头”一致）。
- 执行时：
  - 必须重新加载主体并按 `IAuthorizationPdp` 重新评估（策略可能已变更）；任一实体/字段不再授权 → 任务失败 `EXPORT_AUTHORIZATION_DENIED`（403 语义记录于任务/审计），**不生成可下载文件**；
  - 定义版本漂移：创建时记录 `entity_definition_version`；执行/续页时若已发布版本变化导致 cursor binding 失效（`QueryCursorProtector.cs:282` 绑定 `defver`），任务必须 fail-closed（`EXPORT_DEFINITION_CHANGED`），不得用旧权限/旧快照混跑；重试时重新解析最新发布版本并重新授权（或按协议固定版本读取，需 PCR 明确）。
  - 任务只能由创建主体（同一 `principal_id` + `active_department_id`）查看/取消/下载；管理员/运维代查需独立授权与审计（Phase 1 不支持跨主体访问）。

### 4.3 下载令牌与过期

- 异步文件下载必须使用**短期、上下文绑定的不透明令牌**，不得暴露文件存储路径或可猜测 URL：
  - 建议：随机 256-bit token，服务端仅存 SHA-256 哈希（类似 API key 哈希 `ApiKeyHasher`）或 HMAC 签名 token（类似 `HmacQueryCursorProtector`，绑定 `export_id`、`principal_id`、`active_department_id`、`file_id`、`issued_at`、`expires_at`）；
  - 有效期：默认 10 分钟（可配置，上限 24h），一次性或短时多次（建议下载成功/尝试次数受限；重签需重新鉴权并审计）；
  - 下载校验：token 存在且未过期、未撤销、`export_id` 状态为 `completed`、请求主体与任务归属一致（同 principal + active department）、文件未被清理；失败统一 403/404 稳定码，不泄露文件是否存在；
  - 令牌签发/下载均写导出审计事件；
  - 令牌不得写入日志、URL 查询以外的审计明文（审计记录 `export_id`/`file_id` 而非 token 原值）。
- 同步导出无令牌（响应即文件），但仍需审计 `export.completed`。

### 4.4 取消 / 重试 / 失败 / 清理

- **状态机**：`queued → running → completed | failed | cancelled | expired`（终态不可逆；`completed → expired` 由清理任务驱动）。
- **取消**：`POST /exports/{exportId}/cancel`；仅创建主体可取消；`queued` 直接置 `cancelled`；`running` 设置取消标记（协作式，Worker 每批检查 `CancellationToken`/任务状态），停止后续 BQM 分页并删除已写入的临时文件；终态记录审计 `export.cancelled`。已完成/已过期不可取消。
- **重试**：仅对**可重试失败**（如瞬时数据库连接/超时 `QUERY_TIMEOUT`、Worker 崩溃租约过期）自动重试；默认最多 3 次，指数退避（如 5s/30s/120s），每次重试重新鉴权与重新开始（不续用已过期 cursor/临时半成品）；鉴权失败（403）、参数/字段不允许（400/403/422）、超限（`EXPORT_LIMIT_EXCEEDED`）**不重试**。手动重试需新建导出任务（不原地重置终态）。
- **失败**：记录稳定错误码、阶段（validate/query/write/download）、是否已产生临时文件（必须删除）、审计 `export.failed`；对客户端只返回 `export_id`/状态/错误码/关联 `correlation_id`，不回显字段值或受限记录存在性。
- **清理**：
  - 临时/成品文件 TTL 默认 24h（可配置）；`expired` 任务由清理 Worker 删除文件并更新状态；
  - Worker 崩溃/租约过期的 `running` 任务：租约超时（如 5 分钟无心跳）回收为 `queued` 或 `failed`（按重试策略），并清理残留文件；
  - 取消/失败立即删除半成品文件；
  - 数据库任务记录保留期（如 30 天）与审计记录按 A3 审计保留策略（审计 append-only 不删除）。

### 4.5 并发任务限制

- 每主体（principal + application）最多 `Export:MaxActiveJobsPerPrincipal`（建议 2）个 `queued/running` 任务；超限返回 429 `EXPORT_CONCURRENCY_EXCEEDED` 或排队（协议二选一，建议拒绝 429 并提示稍后重试，避免无限排队）。
- 全局 Worker 并发 `Export:MaxConcurrentJobs`（建议 4–8），由 Worker 批量认领（租约 + `FOR UPDATE SKIP LOCKED` 风格，避免多实例重复执行；若单实例部署也保留租约字段）。
- 同步导出并发同样受限（每主体 1 个同步导出 + 全局信号量），防止长请求打满连接池。
- 单次 BQM 分页查询复用 `QueryTimeoutSeconds=10`；导出总超时 `Export:JobTimeoutSeconds`（建议 600s，同步 30s），超时置 `failed`（`EXPORT_TIMEOUT`）。

---

## 5. 安全要求

### 5.1 行级授权

- 根实体与每个关联实体必须分别调用 `IAuthorizationPdp.EvaluateAsync`（`QueryValidator.cs:194-266` 的 `AuthorizeAsync`），使用 `Action="read"`（导出是否使用独立 action 需 PCR 明确；Phase 1 建议复用 `read` 权限 + 额外 `export` 字段用途，避免 A3 策略结构大改；若 A3 要求独立 `export` action，需 PCR 扩展 `AuthorizationRequest` 并兼容旧策略）。
- `RecordScope` 必须在 SQL 编译阶段内联（`QuerySqlCompiler.cs:83-89,449-469`），禁止先取全量再在导出层按行过滤；`scope=none`/不可判定（Indeterminate）fail-closed 拒绝。
- 受限记录不得进入文件；不通过行数、错误差异、耗时差异泄露存在性（统一 403/空结果语义，按 PCR-004 §4.6）。

### 5.2 字段 `export` 权限

- 每个导出列必须同时满足：字段存在（`QUERY_FIELD_UNKNOWN`）、可读（`Hidden`/`WriteOnly` 拒绝 403 `QUERY_FIELD_FORBIDDEN`）、`usages` 为空或包含 `export`（否则 403 `QUERY_FIELD_USAGE_FORBIDDEN`）。
- **不得仅在前端控制导出字段**：字段集合由服务端根据请求 + A3 策略确定；客户端请求的不可导出字段整单拒绝，不静默省略（默认字段集除外，由服务端生成并记录）。
- `Masked` 字段在 CSV 中必须输出脱敏值（复用 `IFieldMasker`/`QueryRuntime.ApplyMask`），不得提供“导出原始值”的隐藏开关；若业务需要原始导出，必须由 A3 策略显式授权（`Level=Read/Edit` 且 `usages` 显式含 `export`），导出层不得硬编码例外（PCR-004 §4.4）。

### 5.3 关联字段权限

- 每个关联实体的字段策略独立生效（`QueryRelationshipPlan.FieldPolicies`/`AuthorizedScope`，`QueryAbstractions.cs:17-34`）；关联投影字段同样校验 `export`+`read` 与脱敏；关联 `filter` 字段校验 `filter` 用途（`QueryValidator.cs:354`）。
- 关联目标记录范围在 JOIN/EXISTS 谓词内联，未授权关联行不参与投影；关联为空输出空值，不泄露目标记录存在性。
- to-many 明细方案 A 中，每个子实体 BQM 查询必须携带同一主体与子实体 A3 策略，父 ID 批次过滤不得成为绕过子实体范围的通道。

### 5.4 计算字段依赖权限（对接 REM-001）

- 基线：派生字段在任意查询位置 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`（`QueryValidator.cs:947-969`），隐式投影裁剪（`QueryRuntime.cs:263-266,284-287`）；导出必须保持一致：显式请求派生字段 → 422，默认字段集排除派生字段。
- REM-001 落地后（按 `docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:38-76`）：
  - 派生字段 `F` 导出 = `F` 自身 `export`+`read` ∩ 依赖闭包全部字段可读（`Hidden`/`WriteOnly` 或 `usages` 缺 `read` → 拒绝）∩ 依赖字段 `usages` 含 `compute` ∩ 聚合依赖还需叶子 `aggregate` 与被关联实体记录范围；
  - 依赖闭包脱敏取最严格级别并传播，不得通过计算值反推受限字段；
  - 任一层失败统一 403 `QUERY_FIELD_FORBIDDEN`/`QUERY_FIELD_USAGE_FORBIDDEN`（显式引用拒绝，不降级为 null）。
- 导出层不得自行解析表达式或读取未发布依赖；依赖图与校验由 REM-001 提供接口（见 `DEPENDENCY-MAP.md`）。

### 5.5 数据范围与文件访问权限

- 应用/实体/定义版本：导出仅允许已发布实体（`QueryValidator.cs:156-161` 的 Published 检查），解析路径只读（`QueryReadPathPurityTests.cs:17-33` 的纯读要求）；不写 `storage_mapping`。
- 文件访问：文件仅通过下载令牌端点访问，令牌绑定 `export_id` + `principal_id` + `active_department_id` + `file_id` + 过期时间；下载时校验任务归属与状态；不提供公开/静态目录访问；文件名服务端生成并做字符白名单/长度限制，响应头防注入。
- 文件内容：仅包含服务端整形后的 CSV；不写入原始 `r0.data`、不写调试字段、不写隐藏字段；CSV 单元格防公式注入（以 `= + - @ \t \r` 开头加前缀 `'` 或按协议转义），防止打开端执行公式。
- 传输与存储：HTTPS（由宿主配置）；临时文件目录权限最小化、文件名随机、完成后按 TTL 删除；若未来对象存储，使用私有桶 + 服务端签名下载，不公开桶。

### 5.6 禁止“先全查再过滤字段”

- 强制流程：`解析请求 → 确定导出字段集合（A3 字段策略 + export/read 用途） → QueryValidator 完整校验（根/关联 scope、filter/sort 用途、派生拒绝） → 执行前失败即拒绝（不执行 SQL、不生成文件） → 按页 BQM 执行 → 服务端整形/脱敏 → 仅整形结果写入 CSV`。
- 不得调用 BQM 查询获取未授权字段后再在导出层删除列；不得在导出层自行读 `business_record`；不得把 `r0.data` 直接序列化到 CSV。
- BQM 现有 SQL 取整行 `r0.data`（`QuerySqlCompiler.cs:73-79`）是既有实现事实；导出层不得因此绕过执行前校验或直接使用原始行，必须消费 `QueryRuntime` 返回的 `QueryResultPage`（已整形/脱敏）或同等的服务端整形结果。

---

## 6. 大数据量约束

| 约束 | 建议值（可配置） | 说明/证据 |
|---|---|---|
| 单页 BQM 大小 | ≤ 200（`MaxPageSize`） | `QueryContractConstants.cs:9`；导出内部固定 200 或更小 |
| 同步导出最大行数 | 2,000 | 超限不静默截断，返回 `EXPORT_LIMIT_EXCEEDED` 或引导异步 |
| 异步导出最大行数 | 50,000（建议；硬上限） | 超过按 `EXPORT_LIMIT_EXCEEDED` 失败并审计；不得依赖执行器 1000 行静默截断（`PostgresQueryExecutor.cs:100-105`） |
| 最大文件大小 | 50 MB | 写入前/写入中累计字节超限即失败并删除半成品 |
| 最大导出字段数 | 50（`MaxProjectionFields`） | `QueryContractConstants.cs:12` |
| 单次 BQM 查询超时 | 10s（`QueryTimeoutSeconds`） | `QueryContractConstants.cs:19`；超时 504 `QUERY_TIMEOUT` |
| 同步总超时 | 30s | 含分页迭代与写流 |
| 异步任务总超时 | 600s | Worker 租约/心跳；超时失败 `EXPORT_TIMEOUT` |
| 请求体大小 | 256 KiB（`MaxRequestBytes`） | `QueryContractConstants.cs:21`；导出请求复用限制 |
| 临时/成品文件 TTL | 24h | 清理 Worker 删除；取消/失败立即删除 |
| 每主体并发任务 | 2 | 超限 429 `EXPORT_CONCURRENCY_EXCEEDED` |
| 全局 Worker 并发 | 4–8 | 可配置；租约防重 |
| 游标有效期 | 15 分钟（`HmacQueryCursorProtector.DefaultLifetime`） | `QueryCursorProtector.cs:27`；异步任务不得跨过期复用旧 cursor，必要时重新起查（同一查询上下文重新验证/重新绑定）或使用 offset 分页但需注意大偏移性能与一致性 |
| IN 批次大小 | ≤ 200（`MaxInListItems`） | `QueryContractConstants.cs:15`；to-many 子查询按父 ID 分批 |
| 导出关系深度/数量 | ≤2 层 / ≤10 每层 | `QueryContractConstants.cs:10-11` |
| CSV 防护 | UTF-8 BOM + 公式注入前缀 + RFC4180 转义 | 安全要求 §5.5 |

- 迭代策略：优先 `cursor` 模式（避免大 OFFSET 性能退化与数据漂移；`PostgresQueryExecutor.cs:160-189`）；若客户端筛选含不可稳定排序字段，仍需自动追加 `id` 排序（`BuildEffectiveSort` L318-340）。每页重新走 `QueryValidator`/`QueryRuntime` 或复用已校验 plan 但必须保持同一 principal/defver 绑定；若定义版本/策略变化按 §4.2 fail-closed 或重新授权。
- 禁止依赖执行器 `MaxResultRows=1000` 截断作为限额：该截断无错误信号，导出必须由自身限额与 `has_more` 判断完整性。

---

## 7. 导出审计

- 复用 `IAuditTrail`（`AuthorizationAbstractions.cs:35-37`）/ `auth.audit_event`（`005_principal_department.sql:127-159`，append-only）或新增导出审计表（若需结构化查询）；Phase 1 建议通过 `IAuditTrail.RecordAsync` 写 `auth.audit_event`，`details` 仅存非敏感摘要字符串。
- 必须记录的事件（action 命名待 PCR 冻结）：
  - `export.requested`：principal_id、active_department_id、application、entity、definition_version、请求模式（sync/async）、字段 ID 集合（排序后）、筛选摘要（字段/操作符/条件哈希，**不含值**）、排序摘要、关系别名/字段、导出上限配置；
  - `export.completed`：export_id、行数、文件字节数、文件 ID（不含存储路径）、耗时、是否脱敏列存在（不记录列值）；
  - `export.failed`：export_id、阶段、稳定错误码、是否重试、是否已清理临时文件；
  - `export.cancelled`：export_id、取消时状态、已写行数；
  - `export.downloaded`：export_id、file_id、principal_id、active_department_id、结果；不记录下载令牌原值；
  - `export.token_issued` / `export.token_rejected`（过期/篡改/主体不匹配）。
- 禁止记录：受限字段值、脱敏前原值、完整筛选值（尤其对 Hidden/受限字段）、文件内容、令牌明文、API Key/凭据。
- `AuditMiddleware` 继续记录 `http.request`（`AuditMiddleware.cs:46-59`），导出事件与其通过 `correlation_id` 关联；审计失败不影响主流程但需日志告警（沿用 L61-64 模式）。
- 审计写入需在关键节点保证：请求拒绝（403/422）也应记录 `export.failed`（字段集合/错误码，不含值）；下载拒绝记录 `export.token_rejected`。

---

## 8. 必须复用 BQM `QueryRuntime` + A3

- 导出校验必须调用/复用 `QueryValidator.ValidateAndAuthorizeAsync`（`QueryValidator.cs:52-131`）：
  - 解析已发布实体/关系（只读、版本绑定）、根与关联实体 PDP、`RecordScope`、字段策略、filter/sort/group_by/aggregate 用途校验、派生拒绝、预算限制；
  - 导出新增的 `export` 用途校验应作为同一校验链的扩展（建议在 BQM 查询模块内新增导出专用校验入口或复用 `ValidatedQueryPlan` + 导出字段复核器，而不是在导出层另写一套字段/SQL 逻辑）。
- 导出执行必须复用 `IQueryRuntime.QueryAsync`（`QueryRuntime.cs:44-74`）或复用其内部同一 pipeline（schema 校验 → `IQueryValidator` → `IQuerySqlCompiler` → `IQueryExecutor` → `ApplyListFieldSecurity`）；分页迭代通过同一 `QueryRuntime` 发起，携带相同 `applicationCode`、`rawRequest`（调整 pagination）与 `PrincipalContext`。
- 若为导出在 Query 模块内新增方法（如 `ExportAsync`/`ValidateForExportAsync`），必须复用 `QueryValidator`、`QuerySqlCompiler`、`PostgresQueryExecutor`、`ShapeFields`/`ApplyMask` 的实现，不得复制 SQL 编译器或绕开 `RecordScopeSqlCompiler`。
- A3 调用点：根/关联 `IAuthorizationPdp.EvaluateAsync`（`DefaultAuthorizationPdp.cs`，`Action` 与 `RequireAggregate` 语义沿用）；字段策略读取 `AuthorizationDecision.FieldPolicies`；`FieldUsageExport` 校验必须在执行前完成；`Masked` 使用 `IFieldMasker`。
- 禁止：新增独立 SQL 查询器、直连 `business.business_record`（见 `CURRENT-STATE.md §7` 的直连清单）、前端过滤/拼装、缓存越权结果跨主体复用。

---

## 9. 数据库与契约变更摘要（需批准）

- 迁移 `011_export.sql`（拟）：
  - `export.job`（id、application_id、entity_code、definition_version、principal_id、active_department_id、request_json 规范化、status、error_code、row_count、file_id、attempt、lease_owner、lease_expires_at、created_at、started_at、completed_at、expires_at 等）；
  - `export.file`（id、job_id、storage_key、size_bytes、sha256、content_type、created_at、expires_at、deleted_at）；
  - `export.download_token`（token_hash、job_id、file_id、principal_id、active_department_id、issued_at、expires_at、revoked_at、max_uses/uses）；
  - 约束：状态枚举检查、`expires_at` 索引、按主体/状态的并发查询索引；append-only 不适用于任务表（需状态更新），但需防越权访问的应用层校验。
- 无现有表可复用（`auth.audit_event` 仅审计、`operation.outbox_event` 绑定 Operation 事件）；若主控要求先不建表，Phase 1 仅同步导出，异步部分标记 `BLOCKED: DEPENDENCY_UNAVAILABLE`。
- 契约/OpenAPI：新增导出端点、DTO、错误码（`EXPORT_*`）、`export` 用途执行语义；错误码建议：`EXPORT_FIELD_FORBIDDEN`（或复用 `QUERY_FIELD_FORBIDDEN`/`QUERY_FIELD_USAGE_FORBIDDEN`，PCR 决定）、`EXPORT_DERIVED_FIELD_UNSUPPORTED`（或复用 422）、`EXPORT_LIMIT_EXCEEDED`、`EXPORT_TIMEOUT`、`EXPORT_NOT_FOUND`、`EXPORT_NOT_READY`、`EXPORT_CONCURRENCY_EXCEEDED`、`EXPORT_DOWNLOAD_TOKEN_INVALID`、`EXPORT_AUTHORIZATION_DENIED`、`EXPORT_DEFINITION_CHANGED`。所有错误仅含 `code/message/correlation_id`，不含记录值。

---

## 10. 测试计划（真实 PostgreSQL，禁止 Mock 冒充能力）

- 单元（不连库，仅纯函数/校验/CSV/令牌）：
  - 导出字段选择与 `export` 用途判定（复用 `QueryValidator`/`FieldPolicyValidation`）；派生字段 422；CSV 转义与公式注入前缀；令牌签名/过期/绑定；状态机/重试分类/限额计算。
- 真实 PostgreSQL 集成（`PG_TEST_CONNECTION_STRING`，沿用 `PostgresFactAttribute`/`AuthorizationTestDatabase` 或新建等价支持）：
  - 同步导出：列表导出、筛选导出、指定字段导出、字段别名/顺序、`total`/`has_more` 完整性（>200 行多页）、`Masked` 脱敏、`Hidden`/`WriteOnly` 403、`usages` 缺 `export` 403、`filter`/`sort` 用途、记录范围（owned_by_self/current_department/跨部门）、关联 project 字段权限与目标 scope、exists 过滤、to-one 主从、to-many 明细（方案 A：子实体分批 BQM，批边界 200 与父 ID 映射）；
  - 异步导出（若落地）：任务创建 202、Worker 执行、完成下载、令牌过期/篡改/跨主体拒绝、取消（queued/running）、重试上限、失败清理、并发 429、清理 TTL、定义版本/策略变更 fail-closed、重启/租约回收；
  - 审计：`auth.audit_event` 行内容断言（principal/active dept/action/resource/字段集合/筛选摘要/不含受限值）；审计失败不影响请求；
  - 纯读：导出不写 `business.storage_mapping`；不直连 `business_record`（架构测试/代码扫描可加）；
  - 负向：不可导出字段整单拒绝不生成文件/无部分文件；超限不静默截断；CSV 注入；SQL 注入参数化（沿用 `QueryApiTests.cs:407` 模式）。
- 前端/E2E（REM-005/D6）：真实浏览器从列表/筛选触发导出、字段选择、下载/错误提示；不得客户端拼 CSV；需与后端同步/异步协议一致。
- 测试命令/环境：沿用仓库 `dotnet test` 与 `PG_TEST_CONNECTION_STRING`；真实文件服务测试不得用 Mock 代替（异步阶段需真实临时目录/对象存储适配器集成测试）。

---

## 8.6 验收清单

- [ ] 导出仅走独立受控端点；认证、业务主体校验（拒绝 bootstrap）、审计关联 `correlation_id` 完整。
- [ ] 根实体与每个关联/嵌套关联实体分别调用 A3 PDP；`RecordScope` 在 SQL 编译阶段内联，无“先全查后过滤”。
- [ ] 每个导出字段执行 `read` 可读 + `export` 用途校验；`Hidden`/`WriteOnly` 拒绝；`usages` 缺 `export` 拒绝；`Masked` 按 `MaskStrategy` 脱敏。
- [ ] 显式请求不可导出字段整单拒绝 403，不生成文件、不返回部分数据；默认字段集由服务端计算并可见/可审计。
- [ ] 派生/计算字段：基线显式 422 拒绝、默认集合排除；REM-001 后按依赖闭包复核 `export`+`read`+`compute`+最严脱敏，失败不降级。
- [ ] 导出复用 BQM `QueryRuntime` + `QueryValidator` + `IQuerySqlCompiler`/`PostgresQueryExecutor`；无第二套查询引擎、无直连 `business_record`、无前端拼装/裁剪。
- [ ] 同步/异步边界明确；同步超限不静默截断；异步任务归属主体、定义版本/策略漂移 fail-closed。
- [ ] 下载令牌短期、上下文绑定（export/file/principal/active dept）、过期/撤销/一次性/失败语义；文件访问需权限校验；不暴露存储路径。
- [ ] 取消、重试（可重试分类与上限）、失败清理、临时文件 TTL 清理、每主体/全局并发限制均实现并有测试。
- [ ] 大数据量限额（行数/文件大小/字段数/超时/批次）生效且可审计；不依赖执行器 1000 行静默截断。
- [ ] 导出审计覆盖 requested/completed/failed/cancelled/downloaded/token 事件，记录主体/应用/实体/字段集合/筛选摘要/行数/文件标识，不记录受限字段值与令牌明文。
- [ ] CSV 转义与公式注入防护；响应头安全；UTF-8 BOM。
- [ ] 真实 PostgreSQL 集成测试覆盖正向/负向向量（含权限、脱敏、范围、多页完整性、主从、令牌、审计）；异步阶段使用真实文件服务测试而非 Mock。
- [ ] 协议/OpenAPI/迁移/错误码经 PCR 批准并与实现一致；兼容旧策略（`usages == null` 行为不变）。
- [ ] 与 REM-001（计算字段）和 REM-005（UI）接口面按 `DEPENDENCY-MAP.md` 对齐并有联调验收。
