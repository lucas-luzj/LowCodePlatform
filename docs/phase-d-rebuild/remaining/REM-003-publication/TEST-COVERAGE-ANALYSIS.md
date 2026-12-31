# REM-003 TEST-COVERAGE-ANALYSIS：现有测试覆盖与缺口

状态：`PLAN_SUBMITTED`（Gate R0）
基线：`remediation/remaining-r0` @ `20270ec`
范围：`tests/` 下全部测试工程 + `src/backend` 测试支撑；重点区分**真实 PostgreSQL 集成测试**与单元测试/内存假实现。

---

## 1. 测试基础设施现状

- 真实 PostgreSQL 集成测试均通过临时库 + 迁移 001–010 初始化：
  - `tests/Definition.IntegrationTests/Repositories/PostgresTestDatabase.cs`（`PostgresFact` 条件）
  - `tests/BusinessData.IntegrationTests/Support/BusinessDataTestDatabase.cs`
  - `tests/Query.IntegrationTests/Support/AuthorizationTestDatabase.cs`
  - `tests/Operation.IntegrationTests/Support/OperationTestDatabase.cs`
  - `tests/Workflow.IntegrationTests/Support/WorkflowTestDatabase.cs`
  - `tests/Ui.IntegrationTests/Support/UiTestDatabase.cs`（`MigrationFiles` 001–010，`UiTestDatabase.cs:16-28`）
- 连接串来自环境变量 `PG_TEST_CONNECTION_STRING`（如 `UiTestDatabase.cs:25-32`）；无连接串时 `PostgresFact` 跳过，不得据此宣称已通过。
- `tests/BusinessModule.UnitTests` 与 `tests/BusinessModule.IntegrationTests` **无任何 `.cs` 测试源码**（仅 `bin/obj`），`LowCodePlatform.sln` 无 BusinessModule 测试工程。

---

## 2. 现有测试覆盖（按域）

### 2.1 Definition

| 测试文件 / 类 | 类型 | 覆盖内容 | 证据 |
|---|---|---|---|
| `tests/Definition.IntegrationTests/Repositories/PublicationConsistencyTests.cs`（`PublicationConsistencyTests`） | 真实 PG | 最新已发布忽略草稿/管理语义不变；列表最新已发布；同版本并发发布仅一次成功（409）；已发布不可改不可重发不可回退；导入失败无残留且重试成功 | `PublicationConsistencyTests.cs:27-194` |
| `tests/Definition.IntegrationTests/Repositories/DefinitionLifecycleAndImmutabilityTests.cs` | 真实 PG | 生命周期 `draft→validated→published→deprecated`、`draft→published`、非法转换 409、废弃终态、未知版本 404、已发布/废弃原始 SQL 不可改不可删、元数据不可改、`current_version` 指针一致性、并发发布 | `DefinitionLifecycleAndImmutabilityTests.cs:22-384` |
| `tests/Definition.IntegrationTests/Repositories/ImportPackageAtomicTests.cs` | 真实 PG | 单事务导入应用+定义；复用已有应用；失败整体回滚；上下文不匹配回滚 | `ImportPackageAtomicTests.cs:19-154` |
| `tests/Definition.IntegrationTests/Repositories/DefinitionRepositoryTests.cs`、`ApplicationRepositoryTests.cs`、`DatabaseMigrationTests.cs` | 真实 PG | 仓储基础 CRUD、迁移幂等 | 文件存在 |
| `tests/Definition.IntegrationTests/Api/ManagementApiVersionAndLifecycleTests.cs` | 真实 PG（API） | `If-Match` 版本创建、并发创建 409、校验端点、发布合法/非法、已发布不可改不可删、伪造审计字段 | `ManagementApiVersionAndLifecycleTests.cs:16-323` |
| `tests/Definition.IntegrationTests/Api/ManagementApiDefinitionTests.cs`、`ManagementApiAuthorizationTests.cs`、`ManagementApiAuthConfigurationTests.cs`、`ManagementApiOpenApiAndAuthTests.cs`、`ManagementApiApplicationTests.cs` | API 集成 | 定义 CRUD、校验、权限/认证配置、OpenAPI | 文件存在 |
| `tests/Definition.IntegrationTests/Import/PackageImportIntegrationTests.cs` | 真实 PG（API/导入） | 包导入校验/持久化/失败 | 文件存在 |
| `tests/Definition.UnitTests/**` | 单元 | Schema/语义校验（application/entity/field/relationship/version）、字段类型、哈希、校验管道 | 文件存在 |
| `tests/Definition.ContractTests/**` | 契约 | Schema 文件 smoke、SalesDemo 包契约 | 文件存在 |

**Definition 缺口**：无发布入口“校验与迁移并发竞态”测试（GAP-10）；无废弃端点测试；无幂等发布/收据测试（GAP-14）；无 `GetPublishedAsync` 缺失时运行时错误语义的 API 级覆盖（仓储层有）。

### 2.2 BusinessData（PCR-003 版本绑定/历史纯读/供给）

| 测试文件 / 类 | 类型 | 覆盖内容 | 证据 |
|---|---|---|---|
| `tests/BusinessData.IntegrationTests/Versioning/VersionBindingAndHistoryReadTests.cs` | 真实 PG | 12+ 项：发布 v1 绑定/单映射；v2 草稿不阻塞；v1→v2 历史读取纯读且不改当前定义/映射；v1/v2 并发读互不干扰；破坏性升级失败无残留且后续版本重试成功；编译失败无映射可重试；两实例并发首次写单映射；重启新实例一致；已发布定义/映射不可变；绑定可追溯（SQL JOIN）；v2 发布后 Update 前读 v1/Update 后绑 v2；已废弃版本显式错误不回退；缺映射 404 且读不写 | `VersionBindingAndHistoryReadTests.cs:58-437` |
| `tests/BusinessData.UnitTests/Runtime/**` | 单元（内存 Fake） | `RecordIdentityResolver` 新语义、`StorageMappingResolver` 纯读、运行时读写/聚合/删除、值校验 | `tests/BusinessData.UnitTests/Runtime/Fakes/InMemoryStores.cs` 等 |
| `tests/BusinessData.IntegrationTests/Api/**`、`Security/**`、`Repositories/**` | 真实 PG（API/仓储） | 记录/关系/聚合 API、安全、映射/索引仓储、事务、迁移 | 文件存在 |
| `tests/Query.IntegrationTests/Security/QueryReadPathPurityTests.cs` | 真实 PG | Query 读路径不写 `storage_mapping` | `QueryReadPathPurityTests.cs:17-18` |

**BusinessData 缺口**：无“发布期供给端口”测试（因为端口不存在，GAP-11）；无模块版本解析下的记录读取测试（GAP-15）。

### 2.3 Operation / BEP / Workflow

| 测试文件 / 类 | 类型 | 覆盖内容 | 证据 |
|---|---|---|---|
| `tests/Operation.UnitTests/Domain/OperationStateMachineTests.cs` | 单元 | Operation 生命周期允许/拒绝转换 | 文件存在 |
| `tests/Operation.IntegrationTests/Api/OperationApiTests.cs` | 真实 PG（API） | 注册→发布→读取；重复发布被拒；运行时认证/幂等/If-Match | `OperationApiTests.cs:10-103` |
| `tests/Operation.IntegrationTests/Acceptance/OperationAcceptanceTests.cs`、`B5PhaseBEndToEndTests.cs`、`OperationFaultInjectionTests.cs` | 真实 PG | 操作执行/写模型/故障注入 | 文件存在 |
| `tests/Operation.IntegrationTests/Security/BepDefinitionImmutabilityTests.cs` | 真实 PG | 已发布 BEP 全字段不可改不可删；仅 `published→deprecated` 后不可变；草稿可改可删；009 迁移幂等 | `BepDefinitionImmutabilityTests.cs:20-126` |
| `tests/Operation.IntegrationTests/Bep/**` | 真实 PG | BEP 图/执行/授权/恢复 | 文件存在 |
| `tests/Workflow.IntegrationTests/Security/WorkflowDefinitionImmutabilityTests.cs` | 真实 PG | 已发布 Workflow 全字段不可改不可删；仅允许废弃；草稿可改可删；009 迁移幂等 | `WorkflowDefinitionImmutabilityTests.cs:20-126` |
| `tests/Workflow.IntegrationTests/Acceptance/**` | 真实 PG | Workflow 启动/恢复/取消/事件收件箱/可靠性/授权/定时器 | 文件存在 |
| `tests/Workflow.UnitTests/**` | 单元 | 状态机、校验、表达式、Schema | 文件存在 |

**缺口**：无 Operation/Workflow 发布前重校验测试（GAP-13）；无跨域（模块）绑定/发布测试；无发布幂等/收据测试；BEP/Workflow 无“发布期间并发建版本”测试。

### 2.4 Query

| 测试文件 / 类 | 类型 | 覆盖内容 | 证据 |
|---|---|---|---|
| `tests/Query.IntegrationTests/Api/QueryApiTests.cs` | 真实 PG（API） | 列表/过滤/排序/分页、字段安全、关联 exists、聚合、记录范围、SQL 注入、认证、游标 | `QueryApiTests.cs:14-560` |
| `tests/Query.IntegrationTests/Security/QueryAuthorizationRemediationTests.cs`、`QueryFieldUsageAuthorizationTests.cs`、`QuerySecurityAcceptanceTests.cs`、`QueryReadPathPurityTests.cs` | 真实 PG | 查询授权修复、字段用途、安全验收、读路径不写映射 | 文件存在 |
| `tests/Query.UnitTests/**` | 单元 | Schema 校验、Filter AST、SQL 编译、聚合编译、验证器 | 文件存在 |

**缺口**：无 QueryDefinition 存储/版本/发布测试（对象不存在，GAP-04）；无“查询绑定到实体精确版本”测试（当前仅内存 `EntityDefinitionVersion`）。

### 2.5 UiDefinition

| 测试文件 / 类 | 类型 | 覆盖内容 | 证据 |
|---|---|---|---|
| `tests/Ui.IntegrationTests/UiDefinitionApiTests.cs` | 真实 PG（API） | 401/404；创建 revision 1；匹配 base_revision 更新到 2；过期 base_revision 409 不覆盖；非法 422 不落库；validate 不落库且分级诊断；preview 合法返回 `mock` 且无业务副作用/非法 422；列表；哈希稳定；组件引用查询；缺应用 404；缺/非法 body 400 | `UiDefinitionApiTests.cs:12-395` |

**缺口**：无发布/版本历史/不可变测试（能力不存在，GAP-05）；无“已发布 UI 版本被后续编辑影响”负向测试；无“预览与生产 RenderPlan 一致性”后端集成测试（C 层测试在 `e2e/`/前端，不在本后端工程）。

### 2.6 其他

- `tests/Authorization.UnitTests/**`：授权策略/掩码/记录范围单元测试（内存）；无 Permission Definition 版本/发布测试（能力不存在，GAP-06）。
- `tests/Workflow.IntegrationTests/Security/**`、`tests/Operation.IntegrationTests/Security/**`：不可变/幂等/授权；无模块发布相关。

---

## 3. 覆盖缺口矩阵（对照 REM-003 需求与 7.7 验收）

| 需求/场景 | 现有覆盖 | 缺口级别 | 应新增测试（真实 PG，禁止 Mock DB） |
|---|---|---|---|
| 模块定义/版本 CRUD 与草稿修订 | 无 | 阻断 | `ModuleDefinitionRepositoryTests`：创建/版本自增/唯一约束/草稿修订/提交冻结 |
| 模块发布状态机正常路径 | 无 | 阻断 | `ModulePublicationStateMachineTests`：逐状态持久化/操作者/时间/收据 |
| 校验/编译/供给/激活失败路径 | 无 | 阻断 | `ModulePublicationFailureTests`：四种 `*Failed`、旧版继续生效、无半成品可见 |
| 发布幂等/同标识冲突 | 无（Definition 仅 409 重复发布） | 阻断 | `ModulePublicationIdempotencyTests`：同标识同意图复用、不同意图 409、无重复版本/记录 |
| 同模块同目标版本并发发布 | Definition 同版本有（`PublicationConsistencyTests`），模块无 | 阻断 | `ModuleConcurrentPublicationTests`：两实例并发仅一个 job 成功；409/幂等 |
| 模块版本 ↔ 平台精确版本绑定 | 平台侧记录绑定有（`RecordBinding_IsTraceable...`），模块无 | 阻断 | `ModuleVersionBindingTests`：逐类型精确版本/哈希/mapping_version；拒绝 latest/草稿/未发布 |
| 不可变产物/发布记录 | 平台侧各表触发器有；模块无 | 阻断 | `ModuleArtifactImmutabilityTests`：原始 SQL UPDATE/DELETE 被拒；产物哈希可复算；发布记录不可改 |
| 跨工件原子激活/可见性 | 无 | 阻断 | `ModuleAtomicActivationTests`：激活事务失败无部分切换；观察者只见完整旧/新版 |
| 准备崩溃/租约接管/过期 worker | Workflow 有租约/收件箱先例（010）但模块无 | 阻断 | `ModuleProvisioningLeaseTests`：崩溃接管、generation 拒绝过期写回、只补缺失收据 |
| 激活失败/提交未知 | 无 | 阻断 | `ModuleActivationRecoveryTests`：提交丢响应后按 publication_id 查真实结果；不重复激活旧版 |
| 供给失败/重试/读不供给 | 平台侧有（`VersionBindingAndHistoryReadTests`） | 高 | 模块发布期供给：破坏性映射失败无残留、同标识重试成功、读路径不写映射 |
| 运行时按模块版本固定/解析 | 平台侧有记录绑定/精确解析 | 阻断 | `ModuleRuntimeResolutionTests`：模块 v1 解析不受上游新版本影响；缺省走激活指针；缺绑定显式错误 |
| 历史模块版本纯读 | 平台侧有（`HistoryRead_V1ThenV2...`、`ConcurrentV1AndV2Reads...`） | 阻断 | `ModuleHistoryReadTests`：v1 发布→v2 发布→读 v1→读 v2，行数/内容/指针不变；缺映射显式错误不补写 |
| 回滚=发布新版本 | 无 | 高 | `ModuleRollbackTests`：以旧绑定建新版本发布；旧版本仍不可变可纯读；无 UPDATE 旧行 |
| 多实例/重启一致性 | 平台侧有（`TwoInstances_ConcurrentFirstWrite...`、`NewInstance_AfterRestart...`） | 高 | `ModuleMultiInstanceTests`：两实例读一致；重启一致；无内存判据 |
| 缓存失效（若引入） | 无 | 中 | `ModuleCacheInvalidationTests`：激活后新请求读新版；缓存键含 publication/generation；清缓存仍正确 |
| 管理逐动作授权/审计 | 平台管理端有基础授权测试；无模块动作 | 高 | `ModuleAuthorizationTests`：发布/激活/读草稿/读历史 401/403；操作者来源服务端 |
| Query 定义版本/发布 | 无 | 阻断 | 上游实现后：`QueryDefinitionPublishTests`（版本/发布/不可变/精确读） |
| UI 定义版本/发布/不可变 | 无（仅草稿 revision） | 阻断 | 上游实现后：`UiDefinitionVersionTests`（版本历史/发布/不可变/精确读/引用校验） |
| Permission 定义版本/发布 | 无 | 阻断 | 上游实现后：`PermissionDefinitionVersionTests`（版本/发布/不可变/绑定） |
| Operation/Workflow 发布重校验 | 无 | 中 | 上游补齐后：`PublishRevalidationTests`（损坏/过期草稿发布被拒 422） |
| 平台回归 | 已有（见 §2） | — | 实施后全量回归，确保 001–010 语义不被破坏 |

---

## 4. 结论

- **已有**：PCR-003 平台侧（Definition 发布/不可变/并发/纯读/绑定追溯）与 BusinessData 版本绑定/历史纯读/供给失败恢复、Operation/BEP/Workflow 不可变、UI 草稿乐观并发、Query 安全与纯读均有真实 PG 测试。
- **完全缺失**：BusinessModule 全部测试（测试工程无源码）、模块发布状态机/失败恢复/并发/租约/激活、跨工件精确绑定、历史模块版本纯读、回滚=新版本、Query/UI/Permission 版本化、发布幂等收据、管理逐动作授权。
- **门禁**：任何 D 层实现宣称“可发布/可回滚/历史纯读”前，必须补齐 §3 中标“阻断/高”的真实 PG 测试并通过；不得用单元测试/内存 Fake/仅构建成功替代。
