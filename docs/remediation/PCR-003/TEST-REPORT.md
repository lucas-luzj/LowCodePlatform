# PCR-003 测试报告

## 1. 环境

- 仓库：`D:/lucas-2026/LowCodePlatform`，分支 `remediation/pcr-001-004`
- 平台：Windows 11 + Git Bash；.NET SDK（项目目标 `net10.0`）
- 数据库：本机 PostgreSQL 18（`localhost:5432`），`PG_TEST_CONNECTION_STRING` 已设置；
  每个集成测试类使用独立临时数据库（`PostgresTestDatabase` / `BusinessDataTestDatabase` / `AuthorizationTestDatabase`），
  真实执行 SQL 与触发器，未 Mock 数据库。
- 构建：`dotnet build LowCodePlatform.sln -v q --nologo` → **0 错误 0 警告**。

## 2. 执行命令与结果

| 命令 | 结果 |
|---|---|
| `dotnet test tests/BusinessData.UnitTests --no-build --nologo -v q` | 通过 196，失败 0，跳过 0 |
| `dotnet test tests/Definition.IntegrationTests --no-build --nologo -v q --filter "FullyQualifiedName~PublicationConsistencyTests"` | 通过 5，失败 0，跳过 0 |
| `dotnet test tests/Definition.IntegrationTests --no-build --nologo -v q --filter "FullyQualifiedName~PublicationConsistencyTests\|FullyQualifiedName~DefinitionRepositoryTests\|FullyQualifiedName~DefinitionLifecycleAndImmutabilityTests\|FullyQualifiedName~ImportPackageAtomicTests"` | 通过 31，失败 0，跳过 0 |
| `dotnet test tests/BusinessData.IntegrationTests --no-build --nologo -v q --filter "FullyQualifiedName~VersionBindingAndHistoryReadTests"` | 通过 13，失败 0，跳过 0 |
| `dotnet test tests/BusinessData.IntegrationTests --no-build --nologo -v q --filter "FullyQualifiedName~VersionBindingAndHistoryReadTests\|FullyQualifiedName~RuntimeRecordApiTests\|FullyQualifiedName~SalesDemoEndToEndTests\|FullyQualifiedName~StorageMappingRepositoryTests\|FullyQualifiedName~BusinessDataSecurityTests"` | 通过 36，失败 0，跳过 0 |
| `dotnet test tests/Query.IntegrationTests --no-build --nologo -v q --filter "FullyQualifiedName~QueryReadPathPurityTests"` | 通过 1，失败 0，跳过 0 |
| `dotnet test tests/Query.IntegrationTests --no-build --nologo -v q --filter "FullyQualifiedName~QueryReadPathPurityTests\|FullyQualifiedName~QueryApiTests"` | 通过 12，失败 0，跳过 0 |
| `dotnet test tests/Operation.IntegrationTests --no-build --nologo -v q --filter "FullyQualifiedName~OperationWriteModelTests\|FullyQualifiedName~BepAcceptanceTests"` | 通过 25，失败 0，跳过 0 |

## 3. 任务书 5.7 的 12 项测试对应

| # | 任务书测试 | 测试（真实 PostgreSQL） | 结果 |
|---|---|---|---|
| 1 | v1 发布成功 | `PublicationConsistencyTests.GetLatestPublishedAsync_IgnoresNewerDraft_WhileManagementGetUsesCurrentVersion`；`VersionBindingAndHistoryReadTests.PublishV1_CreatesRecordBoundToV1_AndProvisionsSingleMapping` | 通过 |
| 2 | v2 发布成功（v2 草稿存在时运行时仍解析 v1） | `DraftV2_DoesNotBlockRuntime_AndLatestPublishedV1IsResolved`；`HistoryRead_V1ThenV2_IsPureRead_AndPreservesCurrentDefinitionAndMappings` | 通过 |
| 3 | 显式读取 v1 不改变当前定义/映射（行数与内容不变、无新增映射行） | `HistoryRead_V1ThenV2_IsPureRead_AndPreservesCurrentDefinitionAndMappings`（对比映射行/版本行快照、`current_version` 仍为 2） | 通过 |
| 4 | 再读取 v2 得到 v2 结果 | 同上（v2 记录返回 `definition_version=2`/`mapping_version=2` 及 `extra_note`） | 通过 |
| 5 | v1/v2 并发加载互不破坏 | `ConcurrentV1AndV2Reads_DoNotInterfere`（10×v1 + 10×v2 并发读，行数不变） | 通过 |
| 6 | 同版本并发发布只成功一次 | `PublicationConsistencyTests.ConcurrentPublish_SameVersion_OnlyOneSucceeds`（1 成功 1 次 409 `DEFINITION_VERSION_IMMUTABLE`） | 通过 |
| 7 | 供给失败（破坏性映射/编译失败）无残留 | `BreakingUpgradeProvisioningFailure_LeavesNoResidue_AndRetryOnNextVersionSucceeds`（422 后映射/记录行数不变）；`CompilerFailureDuringProvisioning_LeavesNoMapping_AndRetrySucceeds`（注入编译器首次失败，映射/记录 0 行） | 通过 |
| 8 | 失败后重试成功 | 上述两测试：破坏性 v2 失败后发布兼容 v3 供给成功；编译器失败后重试同一 v1 供给成功；`PublicationConsistencyTests.ImportPackageAtomicAsync_FailureLeavesNoPartialState_AndRetrySucceeds` | 通过 |
| 9 | 新实例/重启后状态恢复 | `NewInstance_AfterRestart_ReadsConsistentBoundState`（全新仓储/解析器/运行时读取 v1/v2 并写入 v2） | 通过 |
| 10 | 多实例并发首次供给不重复/不错误 | `TwoInstances_ConcurrentFirstWrite_ProvisionSingleMappingRow`（两个独立实例并发首次写入，仅 1 条映射行，2 条记录均绑定该映射） | 通过 |
| 11 | 发布产物不可变 | `PublicationConsistencyTests.PublishedVersion_IsImmutable_AndCannotBeRepublishedOrReverted`；`VersionBindingAndHistoryReadTests.PublishedDefinitionAndProvisionedMapping_AreImmutable`（raw SQL 改内容/哈希/删除被触发器拒绝） | 通过 |
| 12 | 版本绑定完整追溯 | `RecordBinding_IsTraceableToMappingAndDefinitionVersionRows`（SQL JOIN 断言记录/映射/定义版本行一一对应且唯一） | 通过 |

## 4. 附加测试

- v1 记录在 v2 发布后 Get 仍按 v1 解释、Update 后重绑定 v2：
  `UpdateAfterV2Publish_RebindsRecordToV2_WhileGetBeforeUpdateStaysV1`（通过）。
- 绑定版本被废弃后读取显式失败不回退最新版本：
  `Get_RecordBoundToDeprecatedVersion_ThrowsExplicitErrorWithoutFallback`（422 `ENTITY_DEFINITION_NOT_PUBLISHED`）。
- 记录无已供给映射读取 404 且不写入；绑定版本不存在 404：
  `Get_RecordWithoutProvisionedMapping_ThrowsStorageMappingNotFound_AndReadDoesNotWrite`。
- Query 读路径不产生 `storage_mapping` 写入：
  `QueryReadPathPurityTests.QueryReadPath_DoesNotWriteStorageMapping`（通过）。
- 单元测试新增：`RecordIdentityResolverTests`（最新已发布忽略草稿、无已发布 404、显式未发布 422、
  指定缺失版本 404、关系最新已发布忽略草稿）、`StorageMappingResolverTests`（`ResolveExistingAsync`
  纯读不编译不写入 ×2）、`BusinessDataRuntimeGetUpdateTests`（映射缺失纯读 404、绑定版本未发布/不存在
  显式错误、映射版本不一致 422）。

## 5. 既有测试调整说明（未删除/弱化覆盖）

按新安全语义更新以下断言（旧断言验证“草稿阻塞运行时 422”，属于任务书要求消除的旧行为）：

| 测试 | 旧断言 | 新断言 | 理由 |
|---|---|---|---|
| `RecordIdentityResolverTests.ResolvePublishedEntityAsync_NonPublishedEntity_ThrowsEntityDefinitionNotPublished`（重命名为 `..._NoPublishedVersion_ThrowsEntityDefinitionNotFound`） | 无已发布版本时 422 `ENTITY_DEFINITION_NOT_PUBLISHED` | 404 `ENTITY_DEFINITION_NOT_FOUND` | 设计决策 A：无已发布版本 → 404 |
| `RecordIdentityResolverTests.ResolvePublishedRelationshipAsync_NonPublishedRelationship_ThrowsEntityDefinitionNotPublished`（重命名为 `..._NoPublishedVersion_ThrowsRelationshipNotFound`） | 422 | 404 `RELATIONSHIP_NOT_FOUND` | 设计决策 A：仅已发布、无已发布 → 404 |
| `BusinessDataRuntimeCreateTests.CreateAsync_DraftEntity_ThrowsEntityDefinitionNotPublished`（重命名为 `..._DraftOnlyEntity_HasNoPublishedVersionAndThrowsNotFound`） | 422 | 404 + 不编译映射、无记录写入 | 同上，并验证无副作用 |
| `BusinessDataRuntimeAggregateTests.CreateAsync_ChildrenKeyUnpublishedRelationship_IsRejected`（重命名为 `..._IsRejectedAsNotFound`） | 422 | 404 `RELATIONSHIP_NOT_FOUND` + 无记录写入 | 同上 |

同时保留并新增“指定未发布版本 → 422”覆盖（`ResolvePublishedEntityAsync_ExplicitNonPublishedVersion_ThrowsEntityDefinitionNotPublished`）。

## 6. 证据与复现

- 所有集成测试均真实连接临时 PostgreSQL 数据库执行迁移与 SQL；无内存数据库/仓储替身。
- `CompilerFailureDuringProvisioning_LeavesNoMapping_AndRetrySucceeds` 仅对编译器做故障注入
  （`FailOnceCompiler` 包装真实 `StorageMappingCompiler`），持久化仍走真实
  `PostgresStorageMappingRepository` / `PostgresBusinessRecordRepository`。
- 可用上述命令在设置 `PG_TEST_CONNECTION_STRING` 后独立复现。
