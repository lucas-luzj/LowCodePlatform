# REM-004 导出能力 · GAP-ANALYSIS

- 状态标签：`PLAN_SUBMITTED`（调查完成，缺口已识别；部分缺口阻塞，见各条）
- 基线：`remediation/remaining-r0` @ `20270ec`
- 说明：所有“责任层/工程”指 D0 提案的 BQM / D3 Runtime / A3 / C（D1 契约等）；是否阻塞 Phase D 指是否阻止 Phase D 导出能力宣称可用或阻塞 D3 运行时验收。

## 缺口清单

| 编号 | 缺口描述 | 证据 | 影响 | 责任层/工程 | 是否阻塞 Phase D |
|---|---|---|---|---|---|
| GAP-EX-001 | **`export` 用途无执行点**：A3 定义了 `FieldUsageExport="export"` 且策略校验接受，但 BQM/A3/端点均无任何消费；`QueryValidator` 只检查 `read/filter/sort/aggregate`。 | `AuthorizationContractConstants.cs:32,46`；`QueryValidator.cs:268-316,334-362,715-754,990-1004`；全仓 grep 仅常量与 `FieldPolicyRuleTests.cs:57`；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:3-5,78-90` | 无法在导出入口执行字段 `export` 白名单；若复用查询投影，`usages` 缺少 `export` 的字段会被导出（越权面）。 | BQM + A3（执行点）；D3 调用 | 是（导出安全门禁不存在） |
| GAP-EX-002 | **无导出端点/服务/协议**：无 `/export` 路由、无导出请求/任务模型、无导出错误码、无 OpenAPI。 | `Program.cs:100-121`；`Endpoints/QueryEndpoints.cs:11-41`；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:4,78`；`docs/remediation/PCR-004/ACCEPTANCE-REPORT.md:24,48` | 导出能力完全不可用；REM-005 UI 无接口可接。 | D3 运行时 / Platform.Api（宿主）；契约需 PCR | 是 |
| GAP-EX-003 | **文件存储与下载服务缺失**：无对象/本地文件存储抽象、无文件元数据表、无下载端点、无下载令牌/过期/访问校验；迁移 001–010 无文件相关表。 | `database/migrations/*`（表清单见 CURRENT-STATE §3）；grep `FileStorage/Blob/Download/Attachment/Storage` 仅命中 `business.storage_mapping/storage_index`（`StorageMappingCompiler.cs` 等）；无下载路由（`Program.cs:100-121`） | 异步大导出无法落盘与安全下载；无法实现文件访问权限、过期清理、下载审计。 | 平台基础设施 / D3；需新模块或基础设施工程 + 迁移 | 是（异步导出）；同步流式 CSV 可暂缓但需协议批准 |
| GAP-EX-004 | **无导出任务/作业框架**：仅有 `OutboxDispatcherHostedService`（Operation 专用）与 `WorkflowTimerWorker`（Workflow 专用），均默认关闭、按模块配置开关注册；无通用 job 表、租约认领、取消/重试/退避、并发配额、清理 Worker。 | `OperationOutboxEndpoints.cs:186-245`；`WorkflowTimerWorker.cs:11-71,80-95`；`Program.cs:55-64`；`006_operation_workflow_runtime.sql:189`（仅 outbox_event） | 大数据量导出无法异步执行、断点续跑、取消、失败重试与清理；只能同步长请求（受 10s 查询超时/HTTP 超时限制）。 | 平台/D3；可复用 `BackgroundService` 模式但需新建任务存储与 Worker | 是（异步导出） |
| GAP-EX-005 | **BQM 大数据量读取受限**：单页 ≤200；执行器把结果全量物化并在 1000 行静默 `break`；单查询 10s 超时；无流式/COPY；`MaxResultRows` 截断不报错。 | `QueryContractConstants.cs:9,19,20`；`PostgresQueryExecutor.cs:100-105,232-237,569-574`；`QueryAbstractions.cs:119-130`；无 `IAsyncEnumerable`（grep） | 不能用单次查询导出全量；导出需分页迭代并显式设置总量/大小/超时限制；若误用 1000 行截断会静默丢数据。 | BQM（导出模式/限额）；D3 编排 | 是（需在导出协议中明确分页迭代与上限，不得依赖静默截断） |
| GAP-EX-006 | **主从表（to-many）无法在单次 BQM 中返回子行**：BQM 禁止 to-many `project`（422 `QUERY_FANOUT_RISK`），`exists` 只过滤父行；嵌套深度上限 2。 | `QueryValidator.cs:882-888,938-945`；`QuerySqlCompiler.cs:471-480`；`QueryContractConstants.cs:10`；`QueryGuardrailsAcceptanceTests.cs:77` | “订单 + 订单明细”类主从导出无法直接投影子集合；需导出编排层对子实体分批 BQM 查询或扩展 BQM 协议（PCR）。 | BQM + D3；协议变更 | 是（若 Phase 1 主从表导出包含 to-many 明细） |
| GAP-EX-007 | **计算字段依赖传播未实现**：`compute` 无执行点；无依赖图/无环校验；查询层对派生字段仅 422 拒绝/隐式裁剪；`export`+依赖闭包+脱敏取最严的契约仅文档化。 | `QueryFieldCatalog.cs:106-165`；`QueryValidator.cs:947-969`；`QueryRuntime.cs:263-266,284-287`；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:38-76`；`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md:79-85` | REM-001 计算字段落地后，导出若无依赖闭包权限传播与 `compute` 复核，会通过计算值反推受限字段；当前基线因显式拒绝而无泄漏。 | REM-001（Definition/BQM 计算引擎）+ REM-004（导出复核） | 否（当前派生字段被 422 拒绝；但 REM-001 合并后成为阻塞） |
| GAP-EX-008 | **无导出专用审计事件**：仅有通用 `http.request` 审计（method/path/status）与 Operation 写审计；无导出实体、字段集合、筛选摘要、行数、文件 ID、下载事件；且不得记录受限字段值。 | `AuditMiddleware.cs:24-67`；`PostgresAuditTrail.cs:14-100`；`005_principal_department.sql:127-159`；`006_operation_workflow_runtime.sql:147-187` | 不满足 PCR-004 §4.7“导出操作记录操作者、应用、实体、字段集合与筛选条件摘要”；无法追溯下载行为与失败原因。 | A3（审计契约/写入）+ D3（导出事件） | 是（验收要求可审计） |
| GAP-EX-009 | **导出脱敏与“禁止先全查再过滤字段”缺少执行约束**：BQM SQL 始终取整行 `r0.data`，权限校验在执行前、整形在执行后；导出若另起路径容易先取全量再裁剪。 | `QuerySqlCompiler.cs:73-79,329-334`；`QueryRuntime.cs:151-206,238-299`；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:80-86` | 若实现方式错误会导致受限字段进入内存/文件；必须复用 BQM 执行前校验 + 整形结果，禁止导出层后置过滤。 | BQM + D3 | 是（安全不变量） |
| GAP-EX-010 | **无导出限额/配额/并发/清理契约**：无导出最大行数、文件大小、任务超时、临时文件 TTL、每主体/全局并发数、CSV 注入防护、幂等/重试上限定义。 | 全仓无 export 相关常量/配置（grep）；仅有 BQM `MaxPageSize=200`、`QueryTimeoutSeconds=10`、`MaxRequestBytes=256KiB`（`QueryContractConstants.cs:9,19,21`） | 大导出可能拖垮数据库/磁盘；重试风暴；临时文件泄漏；下载链接永久有效等风险。 | D3/平台；协议需 PCR | 是（协议与验收要求） |
| GAP-EX-011 | **导出入口的同步/异步边界未定义**：无小导出同步流式响应与大导出异步任务的阈值、任务归属主体（principal/active department/角色变化）、定义版本漂移处理、游标过期（15 分钟）在长任务中的处理。 | `QueryCursorProtector.cs:27,272-313`（游标绑定 principal/dept/defver，默认 15 分钟）；`QueryValidator.cs:147-149`（`ResolvePublishedEntityAsync(version: null)` 取最新发布）；无导出协议 | 长任务跨策略/定义版本变化时可能越权或失败不确定；游标不能直接跨长时间复用。 | D3 + BQM + A3；协议需 PCR | 是（协议要求） |
| GAP-EX-012 | **前端/UI 无导出入口与权限提示**：列表渲染无导出按钮，`BqmQueryAdapter` 仅 query/aggregate；REM-005 UI 尚无导出契约（字段选择、筛选导出、任务进度/下载）。 | `src/frontend/src/ui-runtime/list/ListRenderer.vue`、`DataList.vue`（无 export）；`bqm-query-adapter.ts:197-234`；`e2e/tests/e2e.spec.ts`（无导出用例） | 用户无法触发导出；若 UI 自行拼 CSV 会绕过服务端授权。 | REM-005 UI + C 宿主/适配器 | 否（Phase 1 后端可先交付；UI 集成需 REM-005） |
| GAP-EX-013 | **测试缺口**：无导出端点/服务/授权/审计/文件/任务测试；无真实 PG 导出测试；无 CSV 脱敏/字段裁剪/行范围负向测试；无下载令牌篡改/过期测试。 | `tests/Query.IntegrationTests/**`、`tests/Query.UnitTests/**`、`tests/Authorization.UnitTests/**` 均无 export 执行测试（仅 `FieldPolicyRuleTests.cs:57` 校验 usage 字符串） | 无法证明安全与正确性；违反“真实 PG、禁止 Mock 冒充能力”。 | D6 独立验证 + 各工程测试 | 是（Gate 验收） |
| GAP-EX-014 | **导出请求与 BQM 查询请求复用关系未定义**：导出是复用 `QueryRequest` 子集（filter/sort/projection/relationships）还是独立 DTO；`projection` 省略时的默认字段集（全字段 vs 可导出字段）；显式请求不可导出字段应 403 还是省略。 | `QueryModels.cs:36-46`；`QueryRuntime.cs:282-296`（隐式投影裁剪不报错）；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:86-89` | 客户端与后端语义不一致，可能导致部分文件生成或信息泄露（存在性）。 | D1/D3/BQM 契约；需 PCR | 是（协议要求） |

## 阻塞状态汇总

| 阻塞代码 | 对应缺口 | 说明 |
|---|---|---|
| `BLOCKED: CONTRACT_UNDEFINED` | GAP-EX-001/002/009/010/011/014 | 导出端点、`export` 用途执行点、导出任务/下载令牌/限额/审计事件协议尚未定义，需提交 PCR 并获批准（见 `PROTOCOL-CHANGE-REQUEST.md`）。 |
| `BLOCKED: DEPENDENCY_UNAVAILABLE` | GAP-EX-003/004 | 文件存储/下载服务、通用后台任务与导出任务存储不存在；异步导出依赖新建基础设施与迁移。 |
| `BLOCKED: CONTRACT_UNDEFINED`（条件性） | GAP-EX-006 | to-many 主从明细导出需 BQM 协议扩展或明确采用“子实体 BQM 分批查询”方案；方案需批准。 |
| `BLOCKED: DEPENDENCY_UNAVAILABLE`（REM-001 后） | GAP-EX-007 | 计算字段依赖图与 `compute` 执行点由 REM-001 提供；在其落地前派生字段导出按 422 拒绝。 |

## 非阻塞但需在计划中明确的边界

- 不新建第二套查询引擎：导出必须复用 `IQueryRuntime`（`QueryRuntime.cs:44-105`）+ `IQueryValidator`（A3 校验）+ `IQuerySqlCompiler`/`PostgresQueryExecutor`（`QuerySqlCompiler.cs:60-171`、`PostgresQueryExecutor.cs:70-200`）。
- 不复用单记录仓库 `PostgresBusinessRecordRepository` 作为导出读取路径（`PostgresBusinessRecordRepository.cs:51,57,226,253`）。
- 不把 `export` 权限仅放在前端或仅放在执行后整形；必须在 SQL 执行前完成授权与字段集合确定。
