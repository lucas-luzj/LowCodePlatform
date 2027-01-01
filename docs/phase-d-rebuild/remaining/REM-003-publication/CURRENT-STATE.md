# REM-003 CURRENT-STATE：BusinessModuleDefinition 发布体系现状调查

状态：`PLAN_SUBMITTED`（Gate R0 只读调查结论；阻塞项见文末）
调查基线：分支 `remediation/remaining-r0`，HEAD `20270ec`（含 PCR-001～004 与 D0 文档整改）
调查方式：只读源码/迁移/测试/文档核查；未修改代码、Schema、迁移、测试或配置，未提交。

---

## 0. 核心结论

1. **当前基线不存在 BusinessModuleDefinition / BusinessModuleVersion**：`src/` 全仓 grep `BusinessModule|ModuleDefinition|BusinessModuleVersion` 无匹配；`src/backend/Modules` 仅含 `Authorization / BusinessData / Definition / Operation / Query / Workflow` 六个模块；`LowCodePlatform.sln` 无 `BusinessModule.*` 工程；`tests/BusinessModule.UnitTests`、`tests/BusinessModule.IntegrationTests` 目录仅有历史 `bin/obj`，无任何 `.cs` 源文件。仅文档提及（`docs/phase-d-rebuild/adr/D-ADR-001-module-definition-platform-definition.md:5-9`、`docs/remediation/PCR-003/VERSION-BINDING-MODEL.md:7-8`、`docs/remediation/PCR-004/ACCEPTANCE-REPORT.md:16`）。
2. **平台侧已存在按“定义类型 + 定义编码”独立编号的版本体系**：`definition.definition_version` 以 `(definition_id, version)` 唯一，版本号按定义各自递增，**不存在跨定义/跨模块的统一版本号**（`database/migrations/001_definition_schema.sql:44-66`；`PostgresDefinitionRepository.CreateVersionAsync` 以 `MAX(version)+1` 生成，`src/backend/Modules/Definition/Definition.Infrastructure/Persistence/PostgresDefinitionRepository.cs:384-410`）。
3. **平台定义仅支持 `application / entity / relationship` 三种类型**：数据库 CHECK 与常量均限定（`001_definition_schema.sql:36`；`DefinitionContractConstants.cs:8-18`）。**不存在** ComputedField、QueryDefinition、PermissionDefinition、UiDefinition、Operation 作为 `definition.definition` 的类型；它们分别落在 Operation/Workflow/BEP 表、`ui.ui_definition`、`auth.access_policy`，或完全无存储（Query）。
4. **各域定义版本彼此独立且无统一发布快照**：Operation/BEP/Workflow 各自维护整数 `version` 与 `status`；UiDefinition 仅有 `revision`（单行覆盖，无版本历史）；Query 无定义存储（请求即席编译）；Permission 策略是单行 upsert（无版本/发布/不可变）。**没有任何表记录“模块版本 ↔ 平台定义/操作/UI/映射版本”的绑定关系**。
5. **PCR-003 已落地“已发布版本精确解析 + 记录绑定 + 纯读历史 + 显式写路径供给”**，但仅覆盖 `definition.definition_version`、`business.storage_mapping`、`business.business_record.definition_version/mapping_version` 三个平台工件（`docs/remediation/PCR-003/ACCEPTANCE-REPORT.md:7-15`）；模块级 provisioning job / 租约 / 发布代次 / 激活指针不存在（`docs/remediation/PCR-003/ACCEPTANCE-REPORT.md:35-38`、`docs/remediation/PCR-003/CONCURRENCY-AND-RECOVERY.md:56-61`）。
6. **现状发布不具备跨工件原子性、不可变模块产物与模块级状态机**：各定义类型各自 publish，互不感知；UiDefinition 没有发布/历史；Query/Permission 不可版本化；发布入口先读后校验再改状态，校验与状态变更不在同一事务（`DefinitionEndpoints.cs:258-285`）。

---

## 1. 平台 Definition 现状

### 1.1 存储与约束

| 项 | 现状 | 证据 |
|---|---|---|
| 主表 | `definition.application`、`definition.definition`（`current_version` 管理指针） | `database/migrations/001_definition_schema.sql:9-38` |
| 类型约束 | `definition_type IN ('application','entity','relationship')` | `001_definition_schema.sql:36` |
| 版本表 | `definition.definition_version`，唯一 `(definition_id, version)`，字段 `status/content/content_hash/schema_version/base_version/validated_at/published_at` | `001_definition_schema.sql:44-66` |
| 生命周期取值 | `draft / validated / published / deprecated` | `001_definition_schema.sql:63`；`DefinitionLifecycleStatus.cs:3-9` |
| 内容哈希 | `sha256:` 前缀，哈希对象为 `document.Content`（非整文档） | `001_definition_schema.sql:65`；`DefinitionEndpoints.cs:126,230`；`CanonicalJsonHasher.cs:41-47` |
| 当前版本指针 | `definition.current_version` 必须存在且等于 `MAX(version)`（延迟约束触发器） | `001_definition_schema.sql:136-206` |
| 已发布不可变 | 触发器 `trg_definition_version_immutable`：`published` 仅允许 `published→deprecated`，其余列全不可变；`published/deprecated` 禁止 DELETE；`deprecated` 终态不可改 | `001_definition_schema.sql:75-127` |

### 1.2 仓储与生命周期

- `IDefinitionRepository`（`src/backend/Modules/Definition/Definition.Application/Abstractions/DefinitionAbstractions.cs:47-127`）提供：
  - 管理语义：`GetAsync(..., version:null)` 按 `d.current_version`（可能是草稿）；`ListAsync` 同（`PostgresDefinitionRepository.cs:38-79,199-224`）。
  - PCR-003 只读已发布语义：`GetLatestPublishedAsync`（`status='published' ORDER BY version DESC LIMIT 1`，忽略更新草稿，`PostgresDefinitionRepository.cs:108-137`）；`GetPublishedAsync(version)`（精确版本且已发布，`:139-170`）；`ListLatestPublishedAsync`（每定义最新已发布，`:172-197`）。
  - 写入：`CreateAsync` 仅允许 v1 草稿（`:263-323`）；`CreateVersionAsync` 锁 `definition` 主行、校验 `expectedBaseVersion == MAX(version)`、写入新草稿并前移 `current_version`（`:325-460`）。
  - 状态迁移：`UpdateStatusAsync` 先 `FOR UPDATE` 锁 `definition` 主行再锁版本行（`:487-530`），`IsAllowedTransition` 允许 `draft→validated|published`、`validated→published`、`published→deprecated`（`:724-730`），随后更新 `status/validated_at/published_at`（`:574-580`）。
  - 原子导入：`ImportPackageAtomicAsync` 单事务导入应用与全部 v1 草稿，任一失败整体回滚（`:624-701`）；调用方 `DefinitionPackageImporter.ImportEntriesAsync` 在校验通过后一次性调用（`DefinitionPackageImporter.cs:273-295`）。
- API 入口（`DefinitionEndpoints.cs`）：
  - 创建定义 `POST /api/v1/management/definitions`（`:23-31,83-132`）；创建版本 `POST .../versions` 要求 `If-Match` 版本（`:43-52,173-240`）。
  - 校验 `POST .../validate`（`:54-59,242-256`）；发布 `POST .../publish`（`:61-68,258-285`）。
  - 版本列表/读取 `GET .../versions`、`GET .../versions/{version}`（`:70-78,287-322`）。
  - **无废弃端点**：`published→deprecated` 仅仓储能力，未暴露 HTTP 路由（`DefinitionEndpoints.cs:16-81`）。
- 发布入口行为：`PublishDefinitionAsync` 先 `GetAsync(version:null)` 取当前版本 → 调用 `ValidateStoredAsync` 做 schema+语义校验 → `UpdateStatusAsync(record.Version, "published")`（`DefinitionEndpoints.cs:266-283`）。校验与状态迁移**不在同一事务**；`UpdateStatusAsync` 只对传入版本加锁，不校验该版本是否为当前最新草稿（若并发创建 v2，仍可发布先前读到的 v1）。

### 1.3 组合与引用关系

- Entity/Relationship 文档通过 `content` 内的字符串引用（如 `application_id`、`entity_id`、`relationship_type`）组合；语义校验在内存中基于 `ListAsync` 的**当前版本**集合进行（`DefinitionValidationCoordinator.cs:77-101`），不解析精确版本。
- 不存在 `computed_field` 类型或字段计算表达式存储（`DefinitionContractConstants.cs:8-18`；`definitions/schemas/definition/field.schema.json` 为现有字段类型；PCR-004 明确“基线 Definition 字段 Schema 无 computed 类型”，`docs/remediation/PCR-004/ACCEPTANCE-REPORT.md:9`）。

---

## 2. BusinessData 运行时绑定现状（PCR-003）

- **记录绑定**：`business.business_record` 有 `definition_version`、`mapping_version` 非空列（`database/migrations/002_business_record.sql:17-18,39-43`），索引 `(application_id, entity_id, definition_version)`（`:71`）。
- **实体/关系解析**：`RecordIdentityResolver.ResolvePublishedEntityAsync`（`RecordIdentityResolver.cs:28-77`）：
  - `version == null` → `GetLatestPublishedAsync`，无已发布版本 404 `ENTITY_DEFINITION_NOT_FOUND`（`:211-221`）；
  - 指定 `version` → `GetPublishedAsync`，存在但未发布 422 `ENTITY_DEFINITION_NOT_PUBLISHED`（`:187-209,249-257`）；
  - 关系始终取最新已发布（`:79-145`），涉及关系列表取 `ListLatestPublishedAsync`（`:242-247`）。
- **Storage Mapping 解析**：
  - 纯读 `ResolveExistingAsync` 仅调用 `GetByEntityAndDefinitionVersionAsync`，不编译不写入（`StorageMappingResolver.cs:30-39`；`BusinessDataAbstractions.cs:146-158`）。
  - 显式供给 `ResolveOrCompileAsync`：按 `(application_id, entity_id, definition_version)` 幂等命中；否则取上一 active 映射、`MAX(mapping_version)+1`、`StorageMappingCompiler` 确定性编译、兼容性检查、单次 `INSERT`；唯一冲突 409 时重读同定义版本映射（`StorageMappingResolver.cs:41-119`）。
  - 仅在写路径调用：`BusinessDataRuntime.CreateAsync`（`:63-67`）、`UpdateAsync`（`:187-191`）、`PlanChildrenAsync`（`:431-433`）；`OperationRuntime` 的 create/update 委托运行时写路径。
- **读取纯读**：`BusinessDataRuntime.GetAsync` 先按最新已发布解析实体，再按记录自身 `DefinitionVersion` 精确解析已发布版本，调用 `ResolveExistingAsync`；映射缺失 404 `STORAGE_MAPPING_NOT_FOUND`，`mapping_version` 不一致 422（`BusinessDataRuntime.cs:128-177`）。全流程无写入。
- **写入重绑定**：`CreateAsync` 绑定当前最新已发布 `DefinitionVersion/MappingVersion`（`:84-99`）；`UpdateAsync` 显式重绑定到最新已发布版本与映射（`:218-226`）。
- **Query 读路径**：`QueryValidator.ResolveEntityAsync` 通过 `IRecordIdentityResolver.ResolvePublishedEntityAsync(version:null)` 取最新已发布（`QueryValidator.cs:149-187`），`ValidatedQueryPlan.EntityDefinitionVersion` 记录本次解析到的实体版本（`QueryAbstractions.cs:36-56`、`QueryValidator.cs:130`）；执行器直接读 `business.business_record`（`PostgresQueryExecutor.cs`），测试 `QueryReadPath_DoesNotWriteStorageMapping` 断言不写映射（`tests/Query.IntegrationTests/Security/QueryReadPathPurityTests.cs:17-18`）。

---

## 3. Operation / BEP / Workflow 定义现状

### 3.1 Operation

| 项 | 现状 | 证据 |
|---|---|---|
| 表 | `operation.definition`（`application_id, operation_id, current_version`）、`operation.definition_version`（`version/status/content/content_hash`） | `database/migrations/006_operation_workflow_runtime.sql:11-42` |
| 状态 | `draft/validated/published/deprecated`；触发器 `trg_operation_definition_version_immutable` 与 Definition 同构 | `006:39,47-96` |
| 注册草稿 | `PostgresOperationDefinitionRepository.RegisterDraftAsync`：锁 `operation.definition`（`FOR UPDATE`），若当前版本仍为 draft/validated 则 409；仅允许 `version = current+1`；插入 draft | `PostgresOperationDefinitionRepository.cs:149-344`（关键 `:173-192,254-269,291-310`） |
| 发布 | `PublishAsync`：锁 `operation.definition` 与当前版本行，`OperationStateMachine.EnsureTransition(status,'published')`，更新 `status/validated_at/published_at`；**发布时不重新校验文档**（校验在注册端点 `OperationDefinitionValidator`） | `:346-470`（`:358-414,417-431`）；`OperationEndpoints.cs:100-141` |
| 读取 | `GetPublishedAsync(app, opId, version?)`：`status='published'` 且 `(@version IS NULL OR version=@version) ORDER BY version DESC LIMIT 1`；`GetCurrentAsync` 按 `current_version` | `:90-147` |
| 运行时固定 | 执行时按 `request.OperationVersion` 调用 `GetPublishedAsync`；为空取最新已发布；`operation.execution` 保存 `operation_version`，审计/幂等按 `(application_id, operation_id, operation_version, idempotency_key)` 唯一 | `OperationRuntime.cs:104-122,394-418`；`006:130-144` |

### 3.2 BEP

| 项 | 现状 | 证据 |
|---|---|---|
| 表 | `operation.bep_definition`（`application_id, bep_id, version, status, content, content_hash, published_at`），唯一 `(application_id,bep_id,version)` | `006:219-234` |
| 状态 | `draft/published/deprecated`；迁移 009 触发器保护已发布不可变 | `006:232`；`009_bep_workflow_definition_immutability.sql:9-58` |
| 注册 | `PostgresBepStore.RegisterDraftAsync`：对同 `(app,bep_id)` 现有版本 `FOR UPDATE`，版本号 `MAX+1`，插入 draft | `PostgresBepStore.cs:91-227`（`:122-169,173-196`） |
| 发布 | `PublishAsync`：锁目标版本行；仅 `draft` 可发布；发布前调用 `BepGraphValidator.Validate`（不通过 422）；更新 `status/published_at` | `:229-375`（`:273-321,323-352`） |
| 运行时 | 启动时 `GetPublishedAsync(app, bepId, command.BepVersion)`（空取最新已发布），实例记录 `bep_version`；恢复按实例 `BepVersion` 精确取 | `BepRuntime.cs:78-108,155-159` |

### 3.3 Workflow

| 项 | 现状 | 证据 |
|---|---|---|
| 表 | `workflow.definition`（`application_id, workflow_id, version, status, content, content_hash, published_at`），唯一 `(application_id,workflow_id,version)` | `006:277-292` |
| 状态 | `draft/published/deprecated`；迁移 009 触发器保护 | `006:290`；`009:60-109` |
| 注册 | `PostgresWorkflowDefinitionRepository.RegisterDraftAsync`：先 `WorkflowDefinitionValidator.EnsureValid`；对最新版本 `FOR UPDATE`；最新为 draft 时 409；版本 `MAX+1` | `PostgresWorkflowDefinitionRepository.cs:85-248`（`:100,122-184`） |
| 发布 | `PublishAsync`：锁目标版本行；仅 `draft` 可发布；**发布时不重新校验**；更新 `status/published_at` | `:250-353`（`:273-314,317-330`） |
| 读取 | `GetPublishedAsync(app, workflowId, version?)`（空取最新已发布）、`GetPublishedByApplicationIdAsync`、`GetLatestAsync`（不筛状态） | `:355-429` |
| 运行时 | 启动按 `GetPublishedAsync(version)` 解析并 `WorkflowVersionPolicy.LockOnStart` 锁定版本，实例保存 `workflow_version`；迁移仅允许已发布目标版本且需显式批准 | `WorkflowRuntime.cs:63-107,328-460` |

---

## 4. Query 现状

- **没有 Query Definition 存储**：`database/migrations/001..010` 无 `query` schema 或查询定义表；`src/backend/Modules/Query` 无 `IQueryDefinitionRepository` 或定义模型；`QueryAbstractions.cs` 仅定义请求校验/计划/编译/执行/运行时接口（`QueryAbstractions.cs:82-145`）。
- **请求即席编译**：`QueryRuntime.QueryAsync/AggregateAsync` 每次请求执行 schema 校验→`QueryValidator.ValidateAndAuthorizeAsync`→SQL 编译→执行（`QueryRuntime.cs:44-105`）。
- 仅有的“绑定”是 `ValidatedQueryPlan.EntityDefinitionVersion`（本次解析到的实体已发布版本）与游标签名绑定（`QueryAbstractions.cs:36-69`），不持久化、不可作为发布产物引用。

---

## 5. UiDefinition 现状

| 项 | 现状 | 证据 |
|---|---|---|
| 表 | `ui.ui_definition`：`application_id, page_id, revision, status, schema_version, content, content_hash, created/updated`；唯一 `(application_id, page_id)`；**无 version 列、无历史表、无不可变触发器** | `database/migrations/007_ui_definition.sql:9-31` |
| 状态 | CHECK 允许 `draft/published/archived`，但写入代码只插入 `'draft'`，更新从不改 `status` | `007:25`；`UiDefinitionStore.cs:150-155,178-191` |
| 保存语义 | `SaveAsync`：校验→规范化哈希→事务内 `FOR UPDATE` 读当前行→`base_revision` 必须等于当前 `revision`（首次必须 0）→`UPDATE revision=revision+1, content/content_hash/schema_version/updated_at`，**原地覆盖内容** | `UiDefinitionStore.cs:88-204`（`:120-138,140-176,178-203`） |
| 端点 | 仅 `GET` 列表/单页、`PUT` 保存、`POST validate`、`POST preview`；**无 publish/versions/history 端点** | `UiDefinitionEndpoints.cs:38-86` |
| 校验 | `UiDefinitionValidator` 仅做结构与内部引用完整性校验（含 command 绑定必须带 `operation_id` 与正整数 `operation_version` 的格式检查），**不解析已发布 Operation/Entity 是否存在** | `UiDefinitionValidator.cs:12,62,84,598-616`；`UiDefinitionStore.cs:24-28` 构造仅依赖连接与校验器 |
| 预览 | `CompilePreview` 仅复用 `_validator.Validate` 并返回 `Preview: false/Mock: false` 的验证结果及 `UI_PREVIEW_NOT_COMPILED` warning，不调用 C 层权威渲染管线 | `UiDefinitionStore.cs:208-233`；`UiDefinitionModels.cs:78-90` |
| 读取 | 仅按 `(application_code, page_id)` 读取唯一当前行，无版本参数 | `UiDefinitionStore.cs:30-54` |

---

## 6. Permission Definition 现状

- 权限策略存于 `auth.access_policy`：唯一 `(application_id, entity_code, role_code)`，字段 `effect/record_scope_json/field_policies_json/allow_aggregate/priority/is_active`，**无 version、无 status、无 published_at、无不可变触发器**（`database/migrations/004_authorization_schema.sql:53-74`）。
- `PostgresAuthorizationPolicyStore` 以 `INSERT ... ON CONFLICT (application_id, entity_code, role_code) DO UPDATE` 原地覆盖策略（`PostgresAuthorizationPolicyStore.cs:36-42,147`）。无发布/版本/快照/回滚语义。

---

## 7. Storage Mapping / Compiled Artifact / Publication Record 现状

| 对象 | 现状 | 证据 |
|---|---|---|
| Storage Mapping | `business.storage_mapping`：`(application_id, entity_id, definition_version, mapping_version, mapping_schema_version, compiler_version, status, mapping_hash, content)`；唯一 `(application_id,entity_id,mapping_version)` 与 `(application_id,entity_id,definition_version)`；`status IN ('active','deprecated')` | `database/migrations/003_record_relation_and_mapping.sql:11-49` |
| 不可变保护 | 触发器 `trg_storage_mapping_immutable`：禁止 DELETE；除 `status` 外全部列不可改；`deprecated` 不可再改状态 | `003:54-94` |
| 编译产物 | `StorageMappingCompiler` 内存确定性编译，`mapping_hash` 为 `sha256:` 前缀；仅由写路径供给触发 | `StorageMappingResolver.cs:64-105`；`003:47-48` |
| 发布事实/记录 | **无独立 publication record 表**；发布事实 = `definition_version.status='published' + published_at`；供给事实 = `storage_mapping` 行存在；二者无同一事务/同一记录关联 | `001:44-66`；`003:11-49`；`PCR-003/VERSION-BINDING-MODEL.md:13,60-65` |
| 供给状态机 | 无 job/租约/重试/收据表；失败不留行，靠调用方重试 | `PCR-003/PROVISIONING-DESIGN.md:36-44`；`CONCURRENCY-AND-RECOVERY.md:37-61` |

---

## 8. 12 类对象现状总表（任务书 7.3 范围）

| # | 对象 | 是否存在 | 存储/载体 | 状态/版本 | 发布入口 | 不可变保护 | 版本绑定 | 运行时解析 |
|---|---|---|---|---|---|---|---|---|
| 1 | BusinessModuleDefinition | **否** | 无（仅文档） | 无 | 无 | 无 | 无 | 无 |
| 2 | BusinessModuleVersion | **否** | 无 | 无 | 无 | 无 | 无 | 无 |
| 3 | Entity Definition | 是 | `definition.definition` + `definition_version` | `draft/validated/published/deprecated`；按定义整数版本 | `DefinitionEndpoints.PublishDefinitionAsync` | 触发器 `001:75-127` | `business_record.definition_version` → `definition_version`；`storage_mapping.definition_version` | `RecordIdentityResolver` 取最新/精确已发布；`GetAsync` 按记录绑定 |
| 4 | Relationship Definition | 是 | 同上（`definition_type='relationship'`） | 同上 | 同上 | 同上 | 关系内容内嵌源/目标实体编码；记录关系表 `business.record_relation.relationship_id` 指向定义主行 | `ResolvePublishedRelationshipAsync` 取最新已发布 |
| 5 | ComputedField Definition | **否** | 无独立类型/存储；字段 Schema 无 computed 类型 | 无 | 无 | 无 | 无 | Query 显式拒绝派生字段（PCR-004） |
| 6 | Query Definition | **否** | 无表/无仓储；请求即席编译 | 无 | 无 | 无 | 仅 `ValidatedQueryPlan.EntityDefinitionVersion`（内存） | 每次请求按最新已发布实体校验编译 |
| 7 | Operation Definition | 是 | `operation.definition` / `definition_version` | 独立整数版本；`draft/validated/published/deprecated` | `POST .../operations/{app}/{id}/publish` | 触发器 `006:47-96` | 执行请求可带 `operation_version`（空=最新已发布）；`execution.operation_version` 记录 | `OperationRuntime.ExecuteAsync` 解析已发布版本 |
| 8 | UiDefinition | 是（仅草稿） | `ui.ui_definition`（单行/页面） | `revision` 乐观锁；`status` 恒为 `draft` | **无** | **无** | 无版本号；内容内嵌 `operation_id/operation_version` 字符串 | 仅管理读取当前行；无运行时发布版本解析 |
| 9 | Permission Definition | 部分（策略行） | `auth.access_policy` | 无版本/无状态 | **无**（upsert 即生效） | **无** | 以 `entity_code/role_code` 匹配，不绑定定义版本 | `DefaultAuthorizationPdp` 实时读取当前策略 |
| 10 | Storage Mapping | 是 | `business.storage_mapping` | `active/deprecated`；每实体 `mapping_version` 递增 | 写路径 `ResolveOrCompileAsync` 首次供给（非发布入口） | 触发器 `003:54-94` | `(application_id, entity_id, definition_version)` 唯一 | 读路径 `ResolveExistingAsync` 纯读 |
| 11 | Compiled Artifact | 部分 | `storage_mapping.content/mapping_hash`；Operation/BEP/Workflow/Definition 的 `content/content_hash` | 随各自版本 | 随各自发布 | 随各自触发器（UI/Query/Permission 无） | 无统一产物清单/聚合哈希 | 各自反序列化 `content` |
| 12 | Publication Record | **否**（仅分散字段） | `definition_version.status/published_at`、`operation/bep/workflow.definition_version.status/published_at`、`storage_mapping` 行 | 无统一发布标识/状态机/收据 | 无 | 无 | 无 | 无 |

---

## 9. 对象关系图（现状）

```mermaid
flowchart TB
  subgraph APP["definition schema"]
    APP_MASTER["definition.application\n(id, application_code)"]
    DEF["definition.definition\n(id, application_id, definition_type IN application/entity/relationship,\n definition_code, current_version)"]
    DEFV["definition.definition_version\n(id, definition_id, version, status draft/validated/published/deprecated,\n content, content_hash, published_at)"]
    APP_MASTER --> DEF
    DEF --> DEFV
  end

  subgraph BD["business schema"]
    BR["business.business_record\n(application_id, entity_id→definition.definition.id,\n definition_version, mapping_version)"]
    SM["business.storage_mapping\n(application_id, entity_id, definition_version, mapping_version,\n status active/deprecated, mapping_hash, content)"]
    RR["business.record_relation\n(relationship_id→definition.definition.id,\n source_record_id, target_record_id)"]
    SI["business.storage_index\n(mapping_id→storage_mapping.id)"]
    BR -- "definition_version 精确指向" --> DEFV
    BR -- "mapping_version 指向同实体映射" --> SM
    SM -- "(entity_id, definition_version) 精确指向" --> DEFV
    RR --> DEF
    SI --> SM
  end

  subgraph OP["operation schema"]
    OD["operation.definition\n(application_id, operation_id, current_version)"]
    ODV["operation.definition_version\n(version, status, content, content_hash)"]
    BEP["operation.bep_definition\n(application_id, bep_id, version, status, content)"]
    EXEC["operation.execution\n(operation_id, operation_version, ...)"]
    BEPI["operation.bep_instance\n(bep_id, bep_version, ...)"]
    OD --> ODV
    EXEC -- "按 (operation_id, operation_version) 逻辑引用（无 FK）" --> ODV
    BEPI -- "按 (bep_id, bep_version) 逻辑引用（无 FK）" --> BEP
  end

  subgraph WF["workflow schema"]
    WFD["workflow.definition\n(application_id, workflow_id, version, status, content)"]
    WFI["workflow.instance\n(workflow_id, workflow_version, ...)"]
    WFI -- "按 (workflow_id, workflow_version) 逻辑引用（无 FK）" --> WFD
  end

  subgraph UI["ui schema"]
    UID["ui.ui_definition\n(application_id, page_id UNIQUE, revision, status, content, content_hash)"]
  end

  subgraph AUTH["auth schema"]
    AP["auth.access_policy\n(application_id, entity_code, role_code UNIQUE, effect, scope/fields JSON)"]
  end

  subgraph QUERY["Query（无定义存储）"]
    QREQ["BQM 请求 JSON（每次即席校验/编译）"]
  end

  subgraph MODULE["BusinessModule（不存在）"]
    BMD["BusinessModuleDefinition ❌"]
    BMV["BusinessModuleVersion ❌"]
    PUBREC["Publication Record ❌"]
    BMD -. "未实现" .-> BMV
  end

  AP -- "entity_code 字符串匹配（不绑版本）" --> DEF
  UID -- "command.operation_id/operation_version 字符串（无校验/无 FK）" --> ODV
  QREQ -- "运行时解析最新已发布 entity/relationship" --> DEFV
  BEP -- "节点内 operation_id/version 字符串（无 FK）" --> ODV
  WFD -- "step.operation_id/version 字符串（无 FK）" --> ODV
  BMV -. "应绑定精确版本（设计目标）" .-> DEFV
  BMV -. "应绑定精确版本（设计目标）" .-> ODV
  BMV -. "应绑定精确版本（设计目标）" .-> WFD
  BMV -. "应绑定精确版本（设计目标）" .-> UID
  BMV -. "应绑定精确版本（设计目标）" .-> SM
```

要点：除 `business_record → definition_version`、`storage_mapping → definition_version` 有真实列/唯一约束绑定外，其余跨域引用均为 JSON 内容中的字符串逻辑引用或运行时“最新已发布”解析，没有外键、没有精确版本绑定表、没有模块聚合层。

---

## 10. 版本依赖图（现状）

```mermaid
flowchart LR
  subgraph IndependentVersionAxes["相互独立的版本轴（各自整数自增，无跨域版本关系）"]
    EV["Entity/Relationship Definition\nper-definition version: 1,2,3...\n(draft/validated/published/deprecated)"]
    OV["Operation Definition\nper-operation version: 1,2,3...\n(draft/validated/published/deprecated)"]
    BV["BEP Definition\nper-bep version: 1,2,3...\n(draft/published/deprecated)"]
    WV["Workflow Definition\nper-workflow version: 1,2,3...\n(draft/published/deprecated)"]
    UV["UiDefinition\npage revision: 1,2,3...（原地覆盖，无历史）"]
    MV["Storage Mapping\nper-entity mapping_version: 1,2,3...\n(active/deprecated)"]
    AV["Permission Policy\n无版本（单行 upsert）"]
    QV["Query\n无版本（即席编译）"]
  end

  EV -->|"写路径首次供给生成"| MV
  BREC["business_record\n(definition_version, mapping_version)"] -->|"固定精确版本"| EV
  BREC -->|"固定精确版本"| MV
  QREQ["BQM 请求"] -->|"每次取最新已发布"| EV
  ORUN["Operation 执行"] -->|"请求可指定 version，缺省最新已发布"| OV
  BRUN["BEP 启动"] -->|"请求可指定 version，缺省最新已发布"| BV
  WRUN["Workflow 启动"] -->|"请求可指定 version，缺省最新已发布；实例锁定"| WV
  UIRUN["UI 保存/读取"] -->|"唯一当前 revision"| UV
  AUTHZ["Authorization PDP"] -->|"当前策略行"| AV
  NOMOD["BusinessModuleVersion\n❌ 不存在"] -. "缺失：无法把 EV/OV/BV/WV/UV/MV/AV/QV 的精确版本固定到一个模块版本快照" .-> IndependentVersionAxes
```

---

## 11. 发布/并发/恢复/缓存现状小结

| 问题 | 现状 | 证据 |
|---|---|---|
| 发布原子性 | 单定义状态迁移在单事务；**跨定义/跨域无原子性**；`PublishDefinitionAsync` 的校验与迁移分属两次调用/事务；`ImportPackageAtomicAsync` 仅原子导入草稿，不发布 | `DefinitionEndpoints.cs:258-285`；`PostgresDefinitionRepository.cs:462-622,624-701` |
| 不可变产物 | Definition/Operation/BEP/Workflow 已发布行有触发器保护；Storage Mapping 有触发器；**UiDefinition/Permission 无不可变保护；无模块级不可变产物/聚合哈希** | `001:75-127`；`003:54-94`；`006:47-96`；`009:9-109`；`007:9-31`；`004:53-74` |
| 发布状态机 | 各域仅 `draft/validated/published/deprecated` 或 `draft/published/deprecated`；**无 Validating/Compiling/Provisioning/Ready、无 job/租约/代次/收据** | 同上；`PCR-003/PUBLICATION-STATE-MACHINE.md:42-59` |
| 运行时固定版本 | 记录绑定 `definition_version/mapping_version`（PCR-003）；Operation 执行记录 `operation_version`；BEP 实例记录 `bep_version`；Workflow 实例记录 `workflow_version`；**但调用未显式指定时均取“最新已发布”**；Query 每次最新；UI 无版本 | `BusinessDataRuntime.cs:152-174`；`OperationRuntime.cs:104-122`；`BepRuntime.cs:78-108`；`WorkflowRuntime.cs:63-107`；`QueryValidator.cs:149-187` |
| 历史读取纯读 | Definition/StorageMapping/BusinessData/Query 读路径纯读（PCR-003 测试覆盖）；**UI 无历史版本；Query 无历史绑定；Operation/BEP/Workflow 历史实例可精确读已发布版本** | `PCR-003/HISTORY-READ-SEMANTICS.md:12-46`；`VersionBindingAndHistoryReadTests.cs:103-176` |
| 发布失败恢复 | Definition 发布失败不改状态可重试；供给失败不留行；导入失败整体回滚；**无发布 job 可恢复/续跑；重复发布同版本返回 409 而非幂等收据** | `PCR-003/CONCURRENCY-AND-RECOVERY.md:37-48`；`PublicationConsistencyTests.cs:104-194` |
| 并发发布 | 同定义同版本发布由 `FOR UPDATE` 串行化，仅一个成功；`CreateVersionAsync` 按主行锁+`expectedBaseVersion` 冲突 409；**无跨定义/跨实例的发布 job 租约与激活代次** | `PostgresDefinitionRepository.cs:346-406,487-572`；`PublicationConsistencyTests.cs:104-136` |
| 缓存 | 后端未发现进程内版本/供给缓存（无 `IMemoryCache`/`ConcurrentDictionary` 持久化状态）；所有解析每次查 PostgreSQL | grep 无匹配；`PCR-003/CONCURRENCY-AND-RECOVERY.md:3-9,50-54` |

---

## 12. 现状限制与阻塞（供后续文档引用）

- `BLOCKED: CONTRACT_UNDEFINED`：跨域精确版本绑定端口、分阶段准备与共用激活事务未获上游批准（`docs/phase-d-rebuild/risks/D0-OPEN-ISSUES.md:8`；`protocol-changes/PCR-002-definition-publication.md:3-8`）。
- `BLOCKED: CONTRACT_UNDEFINED`：Query Definition、ComputedField Definition、Permission Definition 无版本化平台契约；UiDefinition 无不可变版本契约（`PCR-004/ACCEPTANCE-REPORT.md:9,16,34-40`；`004:53-74`；`007:9-31`）。
- 未实现 `BusinessModuleDefinition/Version`、模块级发布状态机、provisioning job/租约/收据、激活指针、发布记录（`PCR-003/ACCEPTANCE-REPORT.md:33-38`）。
