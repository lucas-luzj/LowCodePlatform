# REM-003 PROTOCOL-CHANGE-REQUEST：BusinessModuleDefinition 版本绑定与发布协议

状态：`PLAN_SUBMITTED`（提案，未批准；不编码）
提案编号建议：**PCR-005（REM-003）**（D0 已有 `PCR-002` 定义发布提案、整改任务书 `PCR-003` 为定义版本与发布一致性，为避免编号冲突，本文件以 `REM-003-PROTOCOL` 标识；若主控统一编号请以主控为准）
关联：`docs/phase-d-rebuild/protocol-changes/PCR-002-definition-publication.md`（`BLOCKED: CONTRACT_UNDEFINED`）、`docs/phase-d-rebuild/adr/D-ADR-001`、`D-ADR-002`、`docs/remediation/PCR-003/*`、`docs/remediation/PCR-004/ACCEPTANCE-REPORT.md`
基线：`remediation/remaining-r0` @ `20270ec`

---

## 0. 摘要

现有平台已具备单定义类型的版本/发布/不可变与 PCR-003 精确绑定，但缺少 `BusinessModuleDefinition/BusinessModuleVersion` 聚合层，且 Query/UI/Permission 无版本化契约、跨域发布无原子激活与不可见准备、发布无幂等收据。本提案定义新增/修改的协议点，使模块发布能绑定**精确平台版本**、具备完整状态机、不可变产物、发布收据、失败恢复、多实例一致性、历史纯读与回滚=新版本，同时**不新建与 Definition 不一致的版本体系**。

---

## 1. 变更点清单

| 编号 | 变更点 | 类型 | 影响工程 | 优先级 |
|---|---|---|---|---|
| PC-01 | `BusinessModuleDefinition` / `BusinessModuleVersion` Schema 与持久化契约 | 新增 | D1/D2 | P0 |
| PC-02 | 模块版本精确引用绑定模型（`version_reference`）与产物清单/聚合哈希 | 新增 | D1/D2 + 上游 | P0 |
| PC-03 | 模块发布状态机与 `publication_id` 幂等/预期修订协议 | 新增 | D2 + 上游发布端口 | P0 |
| PC-04 | 持久化发布 job/租约/代次/重试与收据查询协议 | 新增 | D2 + 上游 | P0 |
| PC-05 | 上游分阶段准备端口（不可见版本化工件 + 就绪校验） | 新增（上游） | Definition/Operation/BEP/Workflow/UI/Query/Permission/StorageMapping | P0 |
| PC-06 | 共用激活事务/激活指针协议（CAS + 期望前序发布/代次） | 新增（上游 + D2） | 上游 + D2 | P0 |
| PC-07 | 发布期 Storage Mapping 幂等准备端口（不依赖业务写流量） | 新增（BusinessData） | BusinessData + D2 | P0 |
| PC-08 | 运行时模块版本解析与精确绑定固定协议 | 新增（运行时） | D3 + BDM/BQM/Operation/BEP/Workflow/UI/A3 | P0 |
| PC-09 | 历史模块版本纯读与错误语义协议 | 新增/明确 | D3 + 上游 | P0 |
| PC-10 | Query Definition 版本/发布/不可变契约（或模块内嵌不可变查询产物绑定） | 新增（Query） | Query/BQM | P1 |
| PC-11 | UiDefinition 不可变版本/发布/精确读/服务端引用校验协议 | 修改（C/UI） | C 层 / Platform.Infrastructure.Ui | P1 |
| PC-12 | Permission Definition 版本/发布/不可变与模块绑定协议 | 新增（A3） | Authorization/A3 | P1 |
| PC-13 | ComputedField 定义/依赖图/版本契约（首个可发布范围外，需另行批准） | 新增（Definition） | Definition/Query | P2 |
| PC-14 | 平台定义/操作/流程发布前统一校验与发布事务化（预期修订） | 修改（上游） | Definition/Operation/Workflow/BEP | P1 |
| PC-15 | 模块管理逐动作授权与审计协议 | 修改（A3） | A3/Platform.Api | P0 |
| PC-16 | 缓存失效与事实来源协议（禁止内存唯一事实） | 新增（契约） | D2/D3 | P1 |
| PC-17 | 模块错误码/HTTP 语义/发布收据响应 Schema | 新增 | D1/D2/API | P0 |
| PC-18 | 新增迁移 011+（仅增量；不改 001–010） | 新增（DB） | D2/上游 | P0 |

---

## 2. 变更点详述

### PC-01 模块定义/版本 Schema（`business-module.schema.json` / `business-module-version.schema.json`）

- **变更**：定义 `BusinessModuleDefinition` 稳定身份 `(application_code, module_code)` 与 `BusinessModuleVersion`（整数 `module_version` 自增、`status`、`schema_version`、设计内容、`content_hash`）。模块拥有设计期实体/字段/关系、计算定义、视图/交互及对权限/动作/查询/UI 的声明性引用（`D-ADR-001:5`）。
- **原因**：现状无模块定义资产（GAP-01）。
- **影响工程**：D1 契约、D2 存储、设计器/编辑器、编译器。
- **兼容性**：新增类型；旧 Phase D 定义导入仅作为草稿，经升级与重新校验，不得当有效发布快照（`D-ADR-001:11`）。
- **迁移影响**：新增 `module` schema 表（011+）；不改 001–010。
- **安全**：创建/编辑/提交按模块动作授权（PC-15）；服务端注入操作者/时间戳。
- **测试**：Schema 契约测试；真实 PG CRUD/唯一/版本自增/草稿修订/提交冻结。

### PC-02 精确引用绑定与产物模型

- **变更**：`module.version_reference` 每行 `(target_type, target_code, target_version, target_artifact_hash, mapping_version)`；`CompiledModuleArtifact` 规范化 JSON + `artifact_hash=sha256:`，哈希输入含所有精确版本/哈希/`mapping_version`/编译器·Schema·Registry 版本/设计快照哈希。禁止 `latest`/`current_version`/仅 Code/仅内容哈希（`VERSION-BINDING-MODEL.md:31-38`）。
- **原因**：各域版本独立，无统一精确绑定（GAP-02/03/08）。
- **影响工程**：D2、编译器、Definition/Operation/BEP/Workflow/UI/Query/Permission/StorageMapping 精确版本读。
- **兼容性**：复用 PCR-003 `GetPublishedAsync`/`GetLatestPublishedAsync`/`ResolveExistingAsync`；不改变平台定义版本号语义。
- **迁移影响**：新表；无旧数据迁移（模块层不存在）。
- **安全**：引用解析拒绝未发布/草稿版本；哈希校验防替换。
- **测试**：逐类型精确绑定断言、哈希可复算/变更敏感性、拒绝 latest/草稿/未发布、SQL JOIN 可追溯。

### PC-03 发布状态机与幂等协议

- **变更**：状态 `Draft→Validating→Compiling→Provisioning→Ready→Published`，异常 `ValidationFailed/CompilationFailed/ProvisioningFailed/PublicationFailed`；转换条件/触发者/重试/并发见 `IMPLEMENTATION-PLAN.md` §3。请求含 `publication_id`（幂等键）、`expected_draft_revision`、`request_hash`（意图指纹）。
- **原因**：现状无模块状态机、发布非事务、重复发布 409 歧义（GAP-07/10/14）。
- **影响工程**：D2 编排、管理 API、上游发布端口。
- **兼容性**：新增端点/资源；旧发布端点保持形状（`D-ADR-002:11`）。
- **迁移影响**：`module.publication_job`、`module.version.status` CHECK。
- **安全**：提交/激活需模块发布权限；同标识不同意图 409；审计记录操作者。
- **测试**：正常路径逐状态；四类失败路径；同标识幂等/冲突；同目标版本并发仅一 job；过期 worker generation 拒绝。

### PC-04 发布 job/租约/代次/收据

- **变更**：持久化 `publication_job`（`publication_id` 主键、状态、`attempt_count/max_attempts`、`lease_owner/lease_until`、`generation`、诊断 JSON）；`provisioning_receipt`（`publication_id, artifact_type, artifact_ref, target_version, artifact_hash, status` 唯一）；查询接口按 `publication_id` 返回状态/收据/产物哈希/绑定/诊断/是否激活。
- **原因**：准备中断不可续跑、无收据、无发布查询（GAP-07/08/14）。
- **影响工程**：D2、上游端口回执。
- **兼容性**：新增表/端点；不复用 `operation.outbox_event` 或 `workflow.event_inbox` 数据表（`D-ADR-002:11` 仅借鉴租约模式）。
- **迁移影响**：新增表/触发器；无 001–010 修改。
- **安全**：收据终态不可改；租约/代次防过期 worker 写回；查询需授权。
- **测试**：崩溃接管、只补缺失收据、租约过期竞争、同标识重试复用收据、收据不可变。

### PC-05 上游分阶段准备端口

- **变更**：各上游提供受审端口（示例名，具体由上游定）：
  - `PrepareInvisibleVersionAsync(application, artifactRef, publicationId, contentHash, actor) → receipt`
  - `GetReceiptAsync(publicationId, artifactRef) → receipt`
  - 语义：按 `publicationId`/内容哈希幂等；准备产物**默认不可见**；重试复用已有；不修改已发布版本；不访问 D2 私表。
- **原因**：现有各域发布即全局可见，无法隔离准备阶段（GAP-09）；`D-ADR-002:9` 要求不可见准备 + 就绪校验 + 一次激活。
- **影响工程**：Definition/Operation/BEP/Workflow/UI/Query/Permission/StorageMapping。
- **兼容性**：新增能力；旧发布语义保留（向后兼容）；上游未提供时模块保持不可发布。
- **迁移影响**：各上游如需“待准备/不可见”状态需新增状态或暂存表（另行迁移，不改旧表语义）；不得改 001–010 已发布行。
- **安全**：准备阶段不可被运行时/普通管理读取；权限受控；不暴露私表。
- **测试**：真实 PG 下准备幂等、不可见性、失败重试、与激活边界一致性；跨工件收据齐全校验。

### PC-06 共用激活事务/激活指针

- **变更**：定义短激活事务协议：输入 `publication_id`、`expected_previous_publication_id`、`expected_generation`；校验全部收据与哈希；在同一受审事务内切换 D2 `activation_pointer` 与所有需共同切换的上游别名/指针；任一失败整体回滚；成功后写不可变 `publication_record`；提交结果未知按 `publication_id` 查询，不重复激活。
- **原因**：顺序发布暴露中间状态；无激活指针/代次（GAP-09/12）。
- **影响工程**：上游各域 + D2。
- **兼容性**：新增端口/字段；旧端点不变；若上游无法参与共同边界则模块发布不可用（`D-ADR-002:9`）。
- **迁移影响**：`module.activation_pointer`、`module.publication_record`；上游可选“当前发布指针”表/列。
- **安全**：CAS 防并发覆盖；激活需高权限；记录操作者；回滚=新版本/新记录，不改旧行。
- **测试**：两实例同时激活仅一个成功；期望指针/代次不符 409；激活中故障无部分切换；提交丢响应恢复；观察者只见完整旧/新版。

### PC-07 发布期 Storage Mapping 幂等准备端口

- **变更**：`IStorageMappingProvisioner`（或扩展现有抽象）：
  - `EnsureProvisionedAsync(applicationId, entityId, definitionVersion, publicationId, actor) → receipt(mappingVersion, mappingHash, status)`；
  - 幂等键复用 `uq_storage_mapping_entity_def_ver`（`003:32-33`）；已存在直接返回收据；否则确定性编译+兼容性检查+单次插入；冲突按现有重读语义收敛；不新增读路径写入。
- **原因**：现状映射仅在首次业务写路径供给，发布无法保证 Ready（GAP-11）。
- **影响工程**：BusinessData + D2。
- **兼容性**：保留 `ResolveOrCompileAsync` 写路径行为与 `ResolveExistingAsync` 纯读；新增显式发布期入口。
- **迁移影响**：无需改 `business.storage_mapping` 表；可新增收据/任务表（D2 侧）。
- **安全**：操作者/发布标识记录；不绕过兼容性检查（422 不残留）；不删除/修改已有不可变映射。
- **测试**：发布期供给成功/破坏性失败 422 无残留/同键幂等/并发两实例单行/读路径仍不写。

### PC-08 运行时模块版本解析协议

- **变更**：`IBusinessModuleRuntimeResolver`（D1 契约）：
  - `ResolvePublishedModuleAsync(app, moduleCode, int? moduleVersion)`：空按激活指针；指定取精确 `Published`；返回不可变快照（`publication_id, artifact_hash, bindings[]`）。
  - 下游按绑定精确版本调用各域只读端口；禁止缺省取最新已发布（当调用来自模块上下文）。
- **原因**：现状运行时无模块固定版本入口，上游新发布可穿透改变行为（GAP-15）。
- **影响工程**：D3 + BDM/BQM/Operation/BEP/Workflow/UI/A3。
- **兼容性**：新增端口；非模块调用可保持现有语义（但需明确不用于模块）。
- **迁移影响**：无表变更（读模块快照表）。
- **安全**：仍按当前主体执行 A3/BQM 授权；不因模块发布绕过字段/记录权限；历史查询用当前授权。
- **测试**：模块 v1 不受上游 v2 影响；缺省走激活指针；指定未发布/不存在显式错误；无回落 latest。

### PC-09 历史模块版本纯读协议

- **变更**：明确历史版本读取：只读 `module.version` + `version_reference` + `compiled_artifact` + `publication_record`；按绑定精确版本读上游；全链路 SELECT；缺失/不兼容显式错误（`MODULE_BINDING_UNRESOLVABLE` / `STORAGE_MAPPING_NOT_FOUND` / `MODULE_ARTIFACT_HASH_MISMATCH`）；历史版本不接受写命令；不宣称历史行快照（`D-ADR-001:9`）。
- **原因**：防止历史读取触发供给/改写当前（PCR-003 原则扩展到模块层；GAP-15）。
- **影响工程**：D3/上游。
- **兼容性**：与 PCR-003 纯读语义一致；错误码复用平台错误并新增模块错误。
- **迁移影响**：无。
- **安全**：历史读取按当前主体授权与当前数据契约；不绕过 A3/BQM。
- **测试**：v1 发布→v2 发布→读 v1/v2 行数/内容/指针不变；并行读；缺映射不补写；写命令拒绝。

### PC-10 Query Definition 版本/发布契约

- **变更（二选一，需主控/Query 负责人裁定）**：
  - A：在 Definition 增加 `query_definition` 类型（Schema、校验、发布、不可变、精确读），模块快照引用 `(query_code, version, content_hash)`；
  - B：模块快照内嵌不可变“查询产物”（BQM 规范化请求/编译产物哈希），并绑定实体/关系精确版本；运行时通过 Query 正式端口按产物执行。
- **原因**：Query 无定义存储/版本/发布（GAP-04）。
- **影响工程**：Query/BQM、Definition（若 A）、D2 编译器。
- **兼容性**：现有即席查询 API 保持不变；新增定义式查询能力。
- **迁移影响**：若 A 需扩展 001 `definition_type` CHECK（不可修改 001 已执行迁移 → 新增迁移 ALTER 约束需谨慎评估；优先新表/新类型迁移）。
- **安全**：查询定义发布需授权；字段用途/记录范围仍由 A3/BQM 当前策略执行；历史查询不泄露受限字段。
- **测试**：QueryDefinition CRUD/发布/不可变/精确读/模块绑定；真实 PG。

### PC-11 UiDefinition 不可变版本/发布协议

- **变更**：`ui.ui_definition` 由“单行当前草稿”扩展为“版本化不可变发布工件”：
  - 新增版本表/不可变快照（`page_id, version/revision, content_hash, status, published_at`）或内容寻址不可变工件；草稿仍可基于 `base_revision` 乐观并发编辑，但发布产生不可变版本；
  - 新增发布/版本读取端点与精确版本读端口；服务端校验 command 引用的 `operation_id/operation_version` 对已发布 Operation 存在（`UiDefinitionValidator.cs:598-616` 目前仅格式检查）；
  - 模块快照绑定精确 UI 版本/哈希；预览复用 C 层权威编译管线（非 `Mock`）。
- **原因**：UI 当前原地覆盖、无版本/发布/不可变（GAP-05）。
- **影响工程**：C 层 / Platform.Infrastructure.Ui / D5。
- **兼容性**：现有 `GET/PUT/validate/preview` 路径与响应尽量保持；新增版本/发布资源；旧数据按草稿迁移/首次发布生成 v1。
- **迁移影响**：新增迁移 011+（新增表/列，不修改 007 已发布行语义；需评估现有行回填为 revision 1 草稿）。
- **安全**：发布需授权；已发布 UI 不可改不可删；引用校验防指向不存在/未发布 Operation；预览不产生业务副作用。
- **测试**：版本/发布/不可变/精确读/引用校验/预览与生产一致；真实 PG（扩展 `UiTestDatabase` 迁移列表）。

### PC-12 Permission Definition 版本/发布协议

- **变更**：为权限策略引入版本化发布工件（版本号或不可变快照哈希 + `published_at`），模块版本引用精确权限版本/哈希；发布后策略不可改（变更需新版本）；运行时按模块绑定的权限版本 + 当前主体解析（或明确“当前主体 + 绑定权限快照哈希”语义，由 A3 裁定）。
- **原因**：`auth.access_policy` 单行 upsert 无版本/不可变（GAP-06）。
- **影响工程**：Authorization/A3、D2。
- **兼容性**：现有策略存储/查询可保留；新增版本化快照；旧策略按当前生效版本初始化。
- **迁移影响**：新增表/迁移；不修改 004 已发布行语义。
- **安全**：高敏感；发布/激活需专门权限；历史模块版本读取仍按当前主体授权（`D-ADR-001:9`），不因旧权限快照放宽。
- **测试**：版本/发布/不可变/模块绑定；策略变更不影响已发布模块版本绑定；越权负向测试；真实 PG。

### PC-13 ComputedField 契约（首个可发布范围外）

- **变更**：新增 `computed_field` 定义类型/Schema/依赖图无环校验/版本/发布/精确读；或明确首个可发布范围排除（`D0-OPEN-ISSUES.md:12` 已裁定 `query`/`stored` 计算不在首个可发布范围）。若纳入，需单独 PCR 与权限传播契约（PCR-004 `QUERY-USAGE-AUTHORIZATION.md` §3）。
- **原因**：现状无 computed 类型/引擎（PCR-004 验收 `ACCEPTANCE-REPORT.md:9`）。
- **影响工程**：Definition/Query/D2。
- **兼容性/迁移/安全/测试**：另行批准；不得在本工作包内私自实现。

### PC-14 平台发布前统一校验与发布事务化

- **变更**：Definition/Operation/BEP/Workflow 发布入口统一：在同一事务内锁定定义主行+目标版本，按预期修订/版本校验、重跑当前 Schema/语义/图校验、再迁移状态；返回幂等收据（`publication_id` 或版本+状态）；冲突明确 409/422。
- **原因**：GAP-10/13/14：校验与迁移分离、Operation/Workflow 发布不重校验、重复发布 409 无收据。
- **影响工程**：Definition/Operation/BEP/Workflow。
- **兼容性**：现有 API 路径/响应形状保持；新增可选幂等键/收据字段；旧调用方不传幂等键时保持现有行为但补事务化校验。
- **迁移影响**：无表变更（可能新增发布尝试/收据表由各域自定）。
- **安全**：发布权限校验；服务端操作者。
- **测试**：发布期间并发建版本/并发发布/损坏草稿发布 422/重复发布幂等或 409 明确语义；真实 PG。

### PC-15 模块管理逐动作授权与审计

- **变更**：为模块管理定义动作集合：`module:create`、`module:edit_draft`、`module:validate`、`module:publish`、`module:activate`、`module:read_draft`、`module:read_history`、`module:read_publication`；由 A3/授权模块执行（依赖 PCR-001 批准）；操作者/关联 ID 服务端注入并写 job/record/audit。
- **原因**：现状仅统一管理员策略（GAP-18；`D0-ARCHITECTURE-ASSESSMENT.md:12`）。
- **影响工程**：A3、Platform.Api、D2。
- **兼容性**：新增策略/动作；不影响现有管理员流程（可映射为管理员拥有全部动作）。
- **迁移影响**：无/策略配置。
- **安全**：职责分离、最小权限、审计不可篡改。
- **测试**：逐动作 401/403/200；伪造审计字段被忽略；越权读取草稿/历史被拒。

### PC-16 缓存失效与事实来源协议

- **变更**：明确 PostgreSQL 为唯一事实来源；若引入缓存，键必须含 `(application_id, module_code, module_version, publication_id, generation/artifact_hash)`；激活后通过指针代次/键变化失效；禁止以进程内缓存作为发布/激活/供给状态判据；多实例不得依赖进程内通知保证正确性。
- **原因**：GAP-16；`D-ADR-001/002` 与 PCR-003 原则。
- **影响工程**：D2/D3。
- **兼容性**：当前无缓存，新增约束无行为破坏。
- **迁移影响**：无。
- **安全**：防止旧版本继续服务；不缓存未授权数据。
- **测试**：清缓存/重启/多实例一致性；激活后读新版本；缓存键含 publication/generation。

### PC-17 错误码与响应 Schema

- **变更**：新增模块错误码（见 `IMPLEMENTATION-PLAN.md` §6.3）：`MODULE_NOT_PUBLISHED`(404)、`MODULE_VERSION_NOT_FOUND`(404)、`MODULE_VERSION_NOT_PUBLISHED`(422)、`MODULE_BINDING_UNRESOLVABLE`(422)、`MODULE_ARTIFACT_HASH_MISMATCH`(422)、`PUBLICATION_ID_CONFLICT`(409)、`ACTIVATION_CONFLICT`(409)、`MODULE_VERSION_CONFLICT`(409)；发布状态/收据响应 Schema（`publication_id, module_code, module_version, state, artifact_hash, bindings, receipts, diagnostics, activated`）。
- **原因**：现状无模块错误/收据契约。
- **影响工程**：D1/D2/API/客户端。
- **兼容性**：新增错误码/资源；复用现有错误信封（`ApiErrorResponse`/`UiErrorResponse` 风格由 D1 统一）。
- **迁移影响**：无。
- **安全**：错误不泄露未授权存在性/数据；精确目标仅在授权响应中返回。
- **测试**：各错误码触发路径与 HTTP 状态断言；错误消息不含敏感内容。

### PC-18 迁移 011+

- **变更**：仅新增迁移（建议 `011_business_module_definition_and_publication.sql` 及后续按上游需要拆分）；**不修改 001–010**。
- **原因**：GAP-01/07/08。
- **影响工程**：迁移运行器/测试数据库迁移列表（各 `*TestDatabase.cs` 需追加新迁移文件，测试改动属于后续实施，不在本轮）。
- **兼容性**：增量表/索引/触发器；旧数据无影响。
- **迁移影响**：幂等 SQL（`IF NOT EXISTS`/`CREATE OR REPLACE FUNCTION`/`DROP TRIGGER IF EXISTS`）沿用 001–010 风格；回滚方案为停用新功能/不删旧数据，不执行破坏性 DROP。
- **安全**：触发器保护不可变；最小权限；不暴露私表。
- **测试**：迁移幂等重跑、约束/触发器真实 PG 验证、旧库升级测试。

---

## 3. 兼容性、迁移与发布顺序

1. **无破坏性变更**：现有 Definition/Operation/BEP/Workflow/UI/Query/BusinessData 公开 API 与错误语义保持；PCR-003 只读方法与记录绑定不变。
2. **增量迁移**：001–010 冻结；新增 011+ 仅增量；各测试数据库迁移列表追加，不修改既有迁移文件。
3. **旧数据**：模块层无历史数据；旧 Phase D 定义导入仅作为草稿经升级/重校验（`D-ADR-001:11`）；UI 现有行可作为草稿初始版本（需迁移设计评审）。
4. **上线顺序**：先上游端口/版本化能力（PC-05/07/10/11/12/14）→ 模块 D2（PC-01～04/06/17/18）→ 运行时（PC-08/09/16）→ 管理授权（PC-15，依赖 PCR-001）。
5. **Feature 开关**：若需灰度，模块发布端点默认关闭/仅内部测试库启用，直到所有上游端口与授权就绪；不得以“部分可用”对外宣称可发布。

---

## 4. 安全要求汇总

- 发布/激活/读草稿/读历史逐动作授权（PC-15），默认拒绝；操作者/关联 ID 仅来自服务端认证身份（沿用 `AdminIdentity.RequireOperatorId` 模式，不信任请求体审计字段）。
- 已发布模块版本/产物/收据/发布记录不可改不可删；激活指针仅受控 CAS 更新；回滚=新版本。
- 运行时仍执行 A3/BQM 当前主体授权与字段/记录范围；模块发布不成为授权旁路；历史模块版本读取不得放宽权限或泄露受限字段。
- 准备阶段工件不可见；不访问上游私表；错误消息不泄露未授权对象存在性。
- 迁移/触发器需真实 PG 负向测试（原始 SQL 篡改被拒）。

---

## 5. 测试要求（协议批准前提）

全部发布/版本/绑定/恢复/并发/授权/迁移测试必须使用**真实 PostgreSQL**（临时库+迁移 001–010+新增 011+），禁止 Mock DB 或仅内存 Fake 结论；至少覆盖：

1. 模块定义/版本 CRUD、草稿修订、提交冻结、唯一约束；
2. 状态机正常路径逐状态 + 四类失败路径 + 旧版继续生效；
3. `publication_id` 幂等/同意图复用/不同意图 409/重试只补缺失；
4. 同模块同目标版本并发发布（两实例）仅一个成功；
5. 精确绑定逐类型（entity/relationship/computed_field/query/operation/ui/permission/storage_mapping）+ 哈希复算 + 拒绝 latest/草稿/未发布；
6. 不可变产物/发布记录/收据原始 SQL 篡改与删除被拒；
7. 不可见准备 + 激活事务原子性/失败无部分切换/提交未知恢复；
8. 租约过期接管 + 过期 worker 写回被 generation 拒绝 + 崩溃恢复；
9. 发布期映射供给成功/破坏性失败无残留/幂等/读路径不写；
10. 运行时按模块版本固定、激活指针缺省、缺绑定显式错误、历史纯读（v1→v2→读 v1→读 v2 无写入）、回滚=新版本；
11. 多实例/重启一致、缓存失效（若引入）；
12. 逐动作授权与审计；迁移幂等重跑；既有平台回归（PCR-003 12 项、Definition/Operation/BEP/Workflow/UI/Query 既有测试）全通过。

---

## 6. 待主控裁决事项

1. 本提案编号与归档位置（建议纳入 `docs/phase-d-rebuild/protocol-changes/` 或 `docs/remediation/` 统一编号）。
2. Query 定义采用“新增平台定义类型”还是“模块快照内嵌不可变查询产物”（PC-10 A/B）。
3. Permission 历史语义：模块历史版本读取时权限按“当前主体 + 当前策略”还是“当前主体 + 绑定权限快照”（安全优先建议前者，仅绑定版本用于审计/一致性声明；需 A3 裁定）。
4. 上游是否批准“不可见准备 + 共用激活事务”；若不批准，模块发布范围须收缩为“仅引用已发布且已就绪工件”的受限发布，且不得宣称跨工件原子性。
5. 激活触发方式：管理端显式 `activate` 还是 Ready 后受审 worker 自动激活（影响权限与审计模型）。
6. 首个可发布范围是否排除 ComputedField（与 D0 裁定一致），以及 UI/Query/Permission 是否在首个模块发布范围内。

---

## 7. 结论

本提案不新建与平台 Definition 不一致的版本体系：模块版本只作为设计资产聚合版本，精确绑定平台已发布定义/操作/流程/UI/查询/权限/映射版本，复用 PCR-003 的版本解析、纯读历史、显式供给与不可变保护。待主控批准本协议及上游端口后，方可进入 D1 契约冻结与实施；当前状态 `PLAN_SUBMITTED`，阻塞项 `BLOCKED: CONTRACT_UNDEFINED`、`BLOCKED: SECURITY_BOUNDARY_UNCLEAR`。
