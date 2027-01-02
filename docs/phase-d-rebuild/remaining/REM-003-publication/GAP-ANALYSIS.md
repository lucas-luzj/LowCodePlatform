# REM-003 GAP-ANALYSIS：BusinessModuleDefinition 发布体系缺口清单

状态：`PLAN_SUBMITTED`（Gate R0）
基线：`remediation/remaining-r0` @ `20270ec`
证据原则：以下结论均来自源码/迁移/测试实际内容；无 Mock 能力冒充。

---

## 0. 缺口总览

| 编号 | 缺口 | 级别 | 是否阻塞 Phase D | 责任层/工程 |
|---|---|---|---|---|
| GAP-01 | 无 BusinessModuleDefinition / BusinessModuleVersion 实体与存储 | 阻断 | 是（D2/D3/D5 依赖） | D2 Definition Engine / 新增 Module 工程 |
| GAP-02 | 无模块版本快照与精确跨域版本绑定 | 阻断 | 是 | D2 + 上游 Definition/Operation/Query/UI |
| GAP-03 | 平台定义类型不足（无 ComputedField/Query/Permission/UI 类型） | 阻断 | 是 | Definition + 上游各域 |
| GAP-04 | Query 无定义存储/版本/发布，无法绑定进模块快照 | 阻断 | 是 | Query / BQM |
| GAP-05 | UiDefinition 无版本历史/发布/不可变；Preview 仅做验证，不生成 RenderPlan | 阻断 | 是（D5） | C 层 / Platform.Infrastructure.Ui |
| GAP-06 | Permission Definition 无版本/发布/不可变 | 高 | 是（安全前提） | Authorization / A3 |
| GAP-07 | 无模块级发布状态机与持久化 job/租约/代次/收据 | 阻断 | 是 | D2 / 发布编排 |
| GAP-08 | 无模块级不可变产物、聚合产物哈希与发布记录 | 阻断 | 是 | D2 |
| GAP-09 | 无跨工件原子激活与统一可见性边界 | 阻断 | 是 | 上游端口 + D2 |
| GAP-10 | 发布入口校验与状态变更非事务；并发下可发布旧版本 | 高 | 是 | Definition（+ 各域 publish） |
| GAP-11 | 供给仅靠写路径首次触发，发布不等于“已就绪” | 高 | 是 | BusinessData / D2 |
| GAP-12 | 无激活指针/回滚=新版本语义；废弃最新已发布会隐式回退 | 高 | 是 | Definition / D2 |
| GAP-13 | 各域发布校验门槛不一致（Operation/Workflow 发布不重校验） | 中 | 是 | Operation / Workflow |
| GAP-14 | 无发布幂等键/收据；超时重试返回 409 而非幂等结果 | 高 | 是 | D2 + 上游发布端口 |
| GAP-15 | 运行时无“按模块版本解析”能力；缺省解析最新已发布 | 阻断 | 是 | D3 运行时 + BDM/BQM/Operation/Workflow/UI |
| GAP-16 | 无缓存失效契约（当前无缓存，但未来缓存键/失效未定义） | 中 | 否（约束性） | D2/D3 |
| GAP-17 | 模块发布/版本绑定/跨工件一致性零测试覆盖 | 阻断 | 是 | QA / 测试工程 |
| GAP-18 | 管理授权未按动作细分，发布/激活/读取草稿无正式策略 | 高（依赖 PCR-001） | 是 | A3 / 管理面 |

---

## GAP-01 无 BusinessModuleDefinition / BusinessModuleVersion

- **描述**：全仓 `src/` 无 `BusinessModule`、`ModuleDefinition`、`BusinessModuleVersion` 类型、表、仓储或工程；`LowCodePlatform.sln` 无 BusinessModule 项目；`tests/BusinessModule.*` 目录仅剩 `bin/obj`，无测试源码。
- **证据**：`grep BusinessModule src` 无匹配；`src/backend/Modules` 目录仅 6 个模块；`LowCodePlatform.sln` 项目列表；`docs/remediation/PCR-003/VERSION-BINDING-MODEL.md:7-8`（“无，Phase D 已回滚”）；`docs/remediation/PCR-003/ACCEPTANCE-REPORT.md:35-38`；`docs/remediation/PCR-004/ACCEPTANCE-REPORT.md:16`。
- **影响**：无法承载设计期实体/字段/关系、视图/交互、对 Operation/Permission/Query/UI 的声明性引用；无法形成可发布、可版本化、可回滚的模块交付物；Phase D D2/D3/D5 无法启动。
- **责任层/工程**：D2 Definition Engine（模块定义与版本聚合）；需与主控确认工程边界（`docs/phase-d-rebuild/D0-ENGINEERING-BOUNDARIES.md`）。
- **是否阻塞 Phase D**：是。

## GAP-02 无模块版本快照与精确跨域版本绑定

- **描述**：各域版本轴完全独立（Definition per-definition version、Operation per-operation version、BEP per-bep version、Workflow per-workflow version、Storage Mapping per-entity mapping_version、UI page revision），没有任何表/记录保存“某模块版本引用了哪些定义的哪个精确版本”。运行时大量路径在未指定版本时取“最新已发布”。
- **证据**：
  - 独立版本生成：`PostgresDefinitionRepository.cs:384-410`；`PostgresOperationDefinitionRepository.cs:262-269`；`PostgresBepStore.cs:144-169`；`PostgresWorkflowDefinitionRepository.cs:153-184`。
  - 缺省取最新已发布：`RecordIdentityResolver.cs:211-221`；`OperationRuntime.cs:104-122`；`BepRuntime.cs:78-108`；`WorkflowRuntime.cs:63-107`；`QueryValidator.cs:149-187`。
  - 唯一已建立的精确绑定仅限 `business_record.definition_version/mapping_version`（`002:17-18`；`BusinessDataRuntime.cs:152-174`）。
- **影响**：无法回答“模块 v1 发布时绑定的是 Entity v2、Operation v1、UI revision 7、Mapping v3 的哪一份”；发布后上游再发布新版本会改变未固定调用的运行时行为（操作/查询/流程启动/UI 读取）；历史模块版本无法纯读复现。
- **责任层/工程**：D2 + 上游 Definition/Operation/Query/UI/StorageMapping 提供精确版本只读端口。
- **是否阻塞 Phase D**：是。

## GAP-03 平台定义类型不足

- **描述**：`definition.definition.definition_type` 原先仅允许 `application/entity/relationship`；本轮已新增 `query` 类型及 QueryDefinition schema/迁移，但 ComputedField、PermissionDefinition、UiDefinition、OperationDefinition 仍未统一纳入 Definition，也尚未形成所有类型共用的精确版本解析/发布清单。
- **证据**：`database/migrations/001_definition_schema.sql:36` + `011_query_definition_type.sql`；`DefinitionContractConstants.cs`；`definitions/schemas/definition/query.schema.json`；`JsonDefinitionSchemaValidator.cs`；`DefinitionValidationCoordinator.cs` 的 QueryDefinition 精确实体版本/哈希校验；`ui.ui_definition`（`007:9-31`）与 `auth.access_policy`（`004:53-74`）仍独立于 Definition。
- **影响**：模块无法把计算字段、查询、权限、UI、操作纳入统一“精确定义版本”引用；不同工件不可变性/发布语义不一致（有的有触发器，有的没有）；发布产物无法形成统一清单。
- **责任层/工程**：Definition（Schema/常量/迁移/校验）+ Query/Authorization/C 层。
- **是否阻塞 Phase D**：是（需 PCR 批准扩展定义类型或明确替代引用契约）。

## GAP-04 Query 无定义存储/版本/发布

- **描述**：BQM 仍以即席 QueryRequest 校验/编译执行；已新增一等 QueryDefinition Definition 类型、JSON Schema、数据库类型白名单迁移、精确 published entity version/content_hash 语义校验，但尚无 QueryDefinition 专用解析端口/运行时绑定端点，也未把 QueryDefinition 的 projection/filter/sort/pagination/parameters 编译成唯一可执行请求。
- **证据**：`011_query_definition_type.sql`；`definitions/schemas/definition/query.schema.json`；`JsonDefinitionSchemaValidator.cs`；`DefinitionValidationCoordinator.cs`；`QueryRuntime.cs` 仍接受即席 QueryRequest；`QueryAbstractions.cs` 尚无 QueryDefinition resolver/runtime binding contract。
- **影响**：Definition API 已可存储/版本化/发布 QueryDefinition，但 RuntimePageHost 尚不能通过 query_id + query_version 精确解析该不可变快照；模块仍无法保证视图绑定与实际执行使用同一查询版本/实体字段快照。
- **责任层/工程**：Query/BQM（新增 QueryDefinition 平台契约或模块快照内嵌不可变查询产物并绑定实体精确版本）。
- **是否阻塞 Phase D**：是（D5 UI 列表/搜索/导出依赖）。

## GAP-05 UiDefinition 无版本历史/发布/不可变；Preview 仅做验证，不生成 RenderPlan

- **描述**：`ui.ui_definition` 每 `(application_id, page_id)` 仅一行，`revision` 仅用于乐观并发，更新原地覆盖 `content`；`status` 永远 `'draft'`，无发布端点/状态迁移/历史表/不可变触发器；`CompilePreview` 返回 `Preview:false/Mock:false` 与 `UI_PREVIEW_NOT_COMPILED` warning；仅回显校验结果，不走 C 层权威编译器。
- **证据**：`007_ui_definition.sql:9-31`；`UiDefinitionStore.cs:88-204,208-233`；`UiDefinitionEndpoints.cs:38-86`；`UiDefinitionModels.cs:78-90`；`UiDefinitionApiTests.cs:247-286`（断言 `mock` 预览，无发布测试）。
- **影响**：模块发布无法绑定不可变 UI 工件；发布后继续编辑草稿会改变已发布页面；无法回滚/读取历史 UI；预览不能证明与生产渲染一致（C 层一致性测试独立于后端存储）。
- **责任层/工程**：C 层 / Platform.Infrastructure.Ui（新增不可变版本/发布模型）；D5 适配器。
- **是否阻塞 Phase D**：是。

## GAP-06 Permission Definition 无版本/发布/不可变

- **描述**：`auth.access_policy` 唯一键 `(application_id, entity_code, role_code)`，`PostgresAuthorizationPolicyStore` 以 `ON CONFLICT DO UPDATE` 原地覆盖；无版本、无发布状态、无不可变保护；策略以 `entity_code` 字符串匹配，不绑定实体定义版本。
- **证据**：`004_authorization_schema.sql:53-74`；`PostgresAuthorizationPolicyStore.cs:36-42,147`。
- **影响**：模块发布无法固定“该模块版本对应的权限策略版本”；发布后策略变更会立即改变已发布模块行为；无法审计/回滚/历史复现；与 D-ADR-001“权限声明性引用、A3 权威”缺少版本化接口。
- **责任层/工程**：Authorization/A3（版本化权限定义或发布快照哈希）；D2 绑定。
- **是否阻塞 Phase D**：是（安全前提，参见 `D0-OPEN-ISSUES.md:7` PCR-001 安全边界）。

## GAP-07 无模块级发布状态机与持久化 job/租约/代次/收据

- **描述**：现状只有各定义类型各自的 `draft/validated/published/deprecated` 状态；无 `Validating/Compiling/Provisioning/Ready` 阶段，无持久化发布 job、租约（lease）、代次（generation）、尝试次数、错误诊断、供给收据；发布过程不可中断续跑。
- **证据**：`001:63`；`006:39,232,290`；`007:25`；`PCR-003/PUBLICATION-STATE-MACHINE.md:42-59`；`PCR-003/PROVISIONING-DESIGN.md:54-65`；`PCR-003/ACCEPTANCE-REPORT.md:35-38`；`D-ADR-002` 提出的 `Pending→Preparing→Ready→Active` 尚未实现（`docs/phase-d-rebuild/adr/D-ADR-002-publication-consistency.md:5-9`）。
- **影响**：多阶段发布无法观测/重试/恢复；准备中断后无法判断哪些工件已完成；过期 worker 可能覆盖结果；无法证明“旧版本继续生效”。
- **责任层/工程**：D2（新增 module 发布 job/收据/状态机迁移）；需上游供给端口配合。
- **是否阻塞 Phase D**：是。

## GAP-08 无模块级不可变产物、聚合产物哈希与发布记录

- **描述**：现有哈希仅各自 `content_hash`（Definition 对 `document.Content`、Operation/BEP/Workflow 对整文档序列化、UI 对规范化内容、Mapping 对映射内容），没有跨工件统一清单、聚合哈希、编译器/Schema/Registry 版本记录；无独立 publication record 表；发布事实只散落在各版本行的 `status/published_at`。
- **证据**：`DefinitionEndpoints.cs:126,230`；`CanonicalJsonHasher.cs:41-47`；`PostgresOperationDefinitionRepository.cs:157-158`；`PostgresBepStore.cs:108-109`；`PostgresWorkflowDefinitionRepository.cs:102-103`；`UiDefinitionStore.cs:102-104`；`003:23,47-48`；`001:44-66`。
- **影响**：无法校验“模块发布产物是否完整且未被替换”；无法追溯发布由谁、何时、基于哪些精确版本；无法给运行时/审计提供单一发布凭据。
- **责任层/工程**：D2（module 产物/发布记录表与触发器）。
- **是否阻塞 Phase D**：是。

## GAP-09 无跨工件原子激活与统一可见性边界

- **描述**：Definition/Operation/BEP/Workflow 各自 publish 各自提交；无跨表/跨模块共同事务或统一可见性切换；模块层不存在“当前激活指针”。准备阶段工件无法“不可见地暂存”，因为各域发布即全局可见（除 UI 草稿外）。
- **证据**：`DefinitionEndpoints.cs:258-285`；`OperationEndpoints.cs:129-141`；`PostgresBepStore.cs:229-375`；`PostgresWorkflowDefinitionRepository.cs:250-353`；`D-ADR-002:7-9`（要求短激活事务同时校验收据并切换指针；上游不能隔离准备工件则保持不可发布）。
- **影响**：顺序发布暴露中间状态；部分成功导致模块引用与上游实际可见版本不一致；无法保证“观察者只见完整旧版或完整新版”。
- **责任层/工程**：上游 Definition/Operation/BEP/Workflow/UI/StorageMapping 提供“准备不可见工件 + 受审激活端口”；D2 编排。
- **是否阻塞 Phase D**：是（当前为 `BLOCKED: CONTRACT_UNDEFINED`）。

## GAP-10 发布入口校验与状态变更非事务；并发可发布旧版本

- **描述**：`PublishDefinitionAsync` 先 `GetAsync(version:null)`（按 `current_version` 读，无锁），再 `ValidateStoredAsync`（校验上下文取 `ListAsync` 当前版本集合），最后 `UpdateStatusAsync(record.Version,'published')`。校验与迁移非同一事务；`UpdateStatusAsync` 只锁并迁移传入版本，不校验其仍为最新/未被并发版本取代；并发创建新草稿后仍可发布旧版本。
- **证据**：`DefinitionEndpoints.cs:266-283`；`DefinitionValidationCoordinator.cs:77-101`；`PostgresDefinitionRepository.cs:487-572`；`PublicationConsistencyTests.cs:104-136` 仅验证同版本并发，不覆盖“发布期间并发建版本/校验基于过期上下文”。
- **影响**：校验结论可能基于过期定义集合；发布目标与用户预期当前版本不一致；并发发布缺少统一幂等/预期修订校验。
- **责任层/工程**：Definition（发布用例事务化/预期修订）与各域发布入口统一。
- **是否阻塞 Phase D**：是（模块发布依赖可信的平台发布端口）。

## GAP-11 供给仅靠写路径首次触发，发布不等于“已就绪”

- **描述**：Storage Mapping 只在 `BusinessDataRuntime.Create/Update/PlanChildren`（及 Operation 写路径委托）调用 `ResolveOrCompileAsync` 时首次编译落库；发布定义不触发供给；读路径缺映射返回 404 `STORAGE_MAPPING_NOT_FOUND` 且不补写。模块“发布完成”若要求所有实体映射就绪，现状无法在无业务写入时建立 Ready。
- **证据**：`StorageMappingResolver.cs:41-119`；`BusinessDataRuntime.cs:63-67,187-191,431-433,159-167`；`PCR-003/PROVISIONING-DESIGN.md:5-12,46-52`。
- **影响**：模块发布后首个写请求仍可能触发编译/兼容性失败（422）或并发 409；发布前无法验证所有映射兼容性；无法声明“Ready”。
- **责任层/工程**：BusinessData（提供按精确定义版本幂等准备/校验映射的正式端口）+ D2 发布编排。
- **是否阻塞 Phase D**：是。

## GAP-12 无激活指针/回滚=新版本语义；废弃最新已发布隐式回退

- **描述**：运行时“最新已发布”= `status='published' ORDER BY version DESC LIMIT 1`；没有独立的 active/current published 指针。若最新已发布版本被 `published→deprecated`，运行时自动回退到更旧的已发布版本（隐式回滚）；没有“回滚=发布新版本”的显式模型。Definition 无废弃 HTTP 端点，Operation/BEP/Workflow 亦无。
- **证据**：`PostgresDefinitionRepository.cs:118-127`；`RecordIdentityResolver.cs:211-221`；`OperationRuntime.cs:104-122`；`PostgresDefinitionRepository.cs:724-730`；`DefinitionEndpoints.cs:16-81`（无 deprecate 路由）。
- **影响**：废弃行为可能意外改变线上解析结果；缺少显式激活/回滚审计；模块发布需要指针+代次而非“最高版本”推断。
- **责任层/工程**：Definition/Operation/BEP/Workflow 版本解析契约 + D2 激活指针。
- **是否阻塞 Phase D**：是。

## GAP-13 各域发布校验门槛不一致

- **描述**：Operation 在注册草稿时校验，`PublishAsync` 只做状态机转换（`OperationStateMachine.EnsureTransition`），不重校验内容；Workflow 在注册时 `EnsureValid`，发布只检查 `status=='draft'`；BEP 发布时调用 `BepGraphValidator.Validate`；Definition 发布端点重跑 schema+语义校验；UiDefinition 无发布校验。
- **证据**：`OperationEndpoints.cs:119-123`；`PostgresOperationDefinitionRepository.cs:413-414`；`PostgresWorkflowDefinitionRepository.cs:100,308-314`；`PostgresBepStore.cs:323-336`；`DefinitionEndpoints.cs:270-274`。
- **影响**：无法用统一“Validating”阶段保证所有工件在发布时通过当前 Schema/引用校验；上游契约/依赖变化后旧草稿可能带病发布。
- **责任层/工程**：Operation/Workflow（发布前重校验或统一验证端口）。
- **是否阻塞 Phase D**：是（模块发布 Validating/Compiling 阶段需要统一校验结果）。

## GAP-14 无发布幂等键/收据；超时重试返回 409

- **描述**：各发布入口无 `publication_id`/幂等键；重复发布已发布版本按非法状态转换返回 409（Definition `published→published` 不允许；Operation/BEP/Workflow 同）；客户端超时后重试无法区分“已成功”与“冲突”，也没有收据可查。
- **证据**：`PostgresDefinitionRepository.cs:567-572,724-730`；`PublicationConsistencyTests.cs:104-136`（冲突 409 `DEFINITION_VERSION_IMMUTABLE`）；`PostgresBepStore.cs:315-321`；`PostgresWorkflowDefinitionRepository.cs:308-314`；`PCR-003/CONCURRENCY-AND-RECOVERY.md:48`（重复提交返回 409）。
- **影响**：不满足 D-ADR-002“同标识重复/不同意图冲突”要求；网络重试可能造成误判；无法审计发布尝试。
- **责任层/工程**：D2（publication_id/收据/幂等）；上游发布端口需支持按标识查询结果。
- **是否阻塞 Phase D**：是。

## GAP-15 运行时无“按模块版本解析”能力

- **描述**：运行时按 `(applicationCode, code)` + 可选版本解析，缺省取最新已发布；没有模块版本/发布快照解析端口；UI 仅按页面当前行；Query 每次最新；Permission 实时当前策略。运行时不存在“固定到某模块版本”的入口。
- **证据**：`RecordIdentityResolver.cs:28-77`；`OperationRuntime.cs:104-122`；`BepRuntime.cs:78-108`；`WorkflowRuntime.cs:63-107`；`QueryValidator.cs:149-187`；`UiDefinitionStore.cs:30-54`；`PostgresAuthorizationPolicyStore.cs`（当前策略查询）。
- **影响**：模块发布后无法保证其运行行为与发布快照一致；上游新版本发布会“穿透”改变模块行为；无法支持模块版本历史纯读。
- **责任层/工程**：D3 运行时 + BDM/BQM/Operation/BEP/Workflow/UI/A3 的精确版本只读端口。
- **是否阻塞 Phase D**：是。

## GAP-16 无缓存失效契约

- **描述**：当前后端未使用进程内版本/供给缓存（无 `IMemoryCache`/`ConcurrentDictionary` 状态），每次解析查库；但没有定义未来缓存键、失效与多实例一致性契约，也没有禁止把内存当唯一事实来源的测试断言（仅 PCR-003 文档约束）。
- **证据**：`src/backend` grep 无缓存使用；`PCR-003/CONCURRENCY-AND-RECOVERY.md:3-9,50-54`；`docs/phase-d-rebuild/D0-OPEN-ISSUES.md`（无缓存协议）。
- **影响**：D 层若引入缓存易违反“不以内存为唯一事实来源”；多实例发布后缓存失效策略未定义会导致旧版本继续被服务。
- **责任层/工程**：D2/D3 契约层。
- **是否阻塞 Phase D**：否（但实施前必须写入协议）。

## GAP-17 模块发布/版本绑定/跨工件一致性零测试覆盖

- **描述**：`tests/BusinessModule.UnitTests`、`tests/BusinessModule.IntegrationTests` 无源码；无模块定义/版本/发布状态机/job 租约/激活/回滚/历史纯读/多实例发布测试。现有测试只覆盖单域版本与 PCR-003 平台绑定。
- **证据**：`tests/BusinessModule.*` 目录仅 `bin/obj`；`LowCodePlatform.sln` 无 BusinessModule 测试工程；现有覆盖见 `TEST-COVERAGE-ANALYSIS.md`。
- **影响**：无真实 PG 证据证明模块发布正确性；D-ADR-001/002 验收场景（v1/v2 并行读、准备失败、崩溃接管、激活故障、提交未知）全部未执行。
- **责任层/工程**：QA/测试工程 + 实现工程。
- **是否阻塞 Phase D**：是（D0 测试门禁要求真实 PG，见 `D0-TEST-AND-CI-PLAN.md`）。

## GAP-18 管理授权未按动作细分

- **描述**：管理端点使用统一 `PlatformAdminPolicy` + `AdminIdentity.RequireOperatorId`；无“模块管理/发布/激活/读草稿/读历史”逐动作授权；`UiDefinitionEndpoints`/`DefinitionEndpoints` 仅要求管理员策略。模块发布是新管理动作，需要正式授权点。
- **证据**：`Program.cs:71-78`；`DefinitionEndpoints.cs:20-21`；`UiDefinitionEndpoints.cs:42-43`；`D0-ARCHITECTURE-ASSESSMENT.md:12`（A3 管理授权风险）；`D0-OPEN-ISSUES.md:7`（PCR-001）。
- **影响**：发布/激活可被任意管理员调用，缺少职责分离与审计语义；不满足 D-ADR-001“管理权限”前置。
- **责任层/工程**：A3/Authorization（PCR-001 后续逐动作策略）+ D2 端点。
- **是否阻塞 Phase D**：是（安全前置；当前 `BLOCKED: SECURITY_BOUNDARY_UNCLEAR` 在 PCR-001 范围）。

---

## 缺口与 Phase D 阻塞关系小结

- **必须先由上游协议/实现补齐**：GAP-02（精确绑定端口）、GAP-03/GAP-04/GAP-05/GAP-06（Query/UI/Permission/ComputedField 版本化）、GAP-09（不可见准备与共用激活边界）、GAP-11（发布期供给端口）、GAP-18（逐动作管理授权）。对应 `BLOCKED: CONTRACT_UNDEFINED` / `BLOCKED: SECURITY_BOUNDARY_UNCLEAR`。
- **D2 自身必须实现**：GAP-01、GAP-07、GAP-08、GAP-14、GAP-16（契约）、GAP-12（激活指针/回滚语义）、GAP-17 测试。
- **复用而非重做**：PCR-003 已提供的 `GetLatestPublishedAsync` / `GetPublishedAsync` / `ResolveExistingAsync` / 记录绑定 / 不可变触发器 / 并发串行化必须复用，不得新建平行定义/版本体系（见 `IMPLEMENTATION-PLAN.md` §2、`DEPENDENCY-MAP.md`）。
