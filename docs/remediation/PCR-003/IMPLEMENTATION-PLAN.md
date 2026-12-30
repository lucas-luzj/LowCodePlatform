# PCR-003 实施计划：定义版本与发布一致性整改

状态：Gate R0 已批准（主控批准后实施）。

## 1. 任务理解

依据 `docs/chatgpt-audit-phase-d/09-PhaseD重建前置条件整改任务书.md` 第五章、
`10-Agent专属整改执行指令.md` Agent BDM 部分、`docs/phase-d-rebuild/protocol-changes/PCR-002-definition-publication.md`
（D0 视角编号不同，内容对应）以及审核问题 P1-006 / P1-002 / P1-009：

- 发布版本解析只能使用**已发布**定义：`version == null` 取最新已发布版本（忽略更新的草稿），
  无已发布版本返回 404；指定版本必须存在且已发布。
- 历史版本读取必须**纯读**：不得在读取路径编译或写入 `business.storage_mapping`，不得修改当前定义、
  当前映射、发布状态或版本绑定。
- 记录按自身绑定的 `definition_version`/`mapping_version` 解释；旧记录在新版本发布后仍按旧版本读取，
  显式 Update 才重绑定到最新已发布版本。
- 供给（Storage Mapping 编译持久化）只发生在显式写路径，按 `(application_id, entity_id, definition_version)`
  幂等，失败不留半成品，可重试；并发首次供给只产生一条映射行；事实来源为 PostgreSQL。
- 平台定义供给（Phase D BusinessModule 的 provisioner/gate）不在当前基线；本工作包交付上游契约：
  “发布版本精确绑定 + 显式供给点 + 纯读历史解析”，后续 D 层供给必须复用本契约。

## 2. 现有实现调查

- **定义存储**：`definition.application` / `definition.definition`（`current_version` 指针，权威版本为
  `definition_version`）/ `definition.definition_version`（`status`、`content_hash`、发布不可变触发器、
  `current_version = MAX(version)` 延迟约束触发器）。已发布版本仅允许 `published -> deprecated`，其余列不可改、不可删。
- **仓储**：`PostgresDefinitionRepository.GetAsync(version: null)` 按 `d.current_version` 取版本，这是**管理语义**；
  新版本草稿创建后 `current_version` 指向草稿，运行时调用 `GetAsync(version: null)` 会被草稿阻塞（422）。
  `ListAsync` 同样返回 `current_version` 行，`ListPublishedRelationshipsAsync` 过滤后可能漏掉“v1 已发布、v2 草稿”的关系。
- **解析器**：`RecordIdentityResolver.ResolvePublishedEntityAsync/RelationshipAsync` 使用 `GetAsync(version: null)`；
  `BusinessDataRuntime.GetAsync` 按“当前/最新”定义解析，不检查记录自身的 `definition_version`，也不校验映射存在。
- **映射解析**：`StorageMappingResolver.ResolveOrCompileAsync` 惰性编译并 `SaveAsync`；`GetAsync` 等读路径也会触发写。
  `business.storage_mapping` 有 `(application_id, entity_id, definition_version)` 与 `(..., mapping_version)` 唯一约束、
  内容不可变触发器；`SaveAsync` 唯一冲突抛 409，解析器捕获后重读已有行。
- **发布/导入**：`UpdateStatusAsync` 先 `FOR UPDATE` 锁定义主行再锁版本行，串行化同版本状态迁移；同版本并发发布只有一个成功，
  另一个得到 409 `DEFINITION_VERSION_IMMUTABLE`。`ImportPackageAtomicAsync` 单事务导入，失败整体回滚。
- **缓存**：无进程内版本/供给缓存，所有状态来自数据库。

## 3. 修改文件列表

### 3.1 Definition 仓储与契约

- `src/backend/Modules/Definition/Definition.Application/Abstractions/DefinitionAbstractions.cs`
  - `IDefinitionRepository` 新增：
    - `GetLatestPublishedAsync(applicationId, definitionType, definitionId, ct)`：`status='published' ORDER BY version DESC LIMIT 1`；
    - `GetPublishedAsync(applicationId, definitionType, definitionId, version, ct)`：指定版本且 `status='published'`；
    - `ListLatestPublishedAsync(applicationId, definitionType?, ct)`：每个定义取最新已发布版本（`DISTINCT ON`）。
  - 不修改 `GetAsync(version: null)`、`ListAsync` 的管理语义。
- `src/backend/Modules/Definition/Definition.Infrastructure/Persistence/PostgresDefinitionRepository.cs`
  - 实现上述三个只读查询，全部参数化 SQL，复用 `VersionSelectColumns/VersionSelectFrom`。

### 3.2 BusinessData 解析器与运行时

- `src/backend/Modules/BusinessData/BusinessData.Application/Services/RecordIdentityResolver.cs`
  - 实体 `version == null` → `GetLatestPublishedAsync`，无已发布版本 → 404 `ENTITY_DEFINITION_NOT_FOUND`；
  - 实体指定 `version` → `GetPublishedAsync`；未发布但存在 → 422 `ENTITY_DEFINITION_NOT_PUBLISHED`，不存在 → 404；
  - 关系解析与关系内源/目标实体解析改用最新已发布版本；无已发布版本 → 404；
  - 实体涉及关系改用 `ListLatestPublishedAsync`，不再被更新草稿遮蔽。
- `src/backend/Modules/BusinessData/BusinessData.Application/Abstractions/BusinessDataAbstractions.cs`
  - `IStorageMappingResolver` 新增纯读方法 `ResolveExistingAsync(entity, ct)`（返回 `StorageMapping?`，绝不编译、绝不写入）。
- `src/backend/Modules/BusinessData/BusinessData.Application/Services/StorageMappingResolver.cs`
  - 实现 `ResolveExistingAsync`：仅调用 `GetByEntityAndDefinitionVersionAsync`；
  - `ResolveOrCompileAsync` 保留为显式供给点，幂等/并发 409 重读逻辑不变。
- `src/backend/Modules/BusinessData/BusinessData.Application/Services/BusinessDataRuntime.cs`
  - `GetAsync`：先按 `(applicationCode, entityCode)` 解析实体主键；读取记录并校验存在/未删除/归属（仍 404）；
    再按记录 `DefinitionVersion` 解析该已发布定义版本；调用 `ResolveExistingAsync` 纯读映射；
    映射不存在 → 404 `STORAGE_MAPPING_NOT_FOUND`（提示该定义版本尚未供给）；`record.MappingVersion` 与映射行不一致
    → 422 `STORAGE_MAPPING_VERSION_MISMATCH`。不编译、不写入。
  - `CreateAsync`/`UpdateAsync`/`PlanChildrenAsync` 保留 `ResolveOrCompileAsync` 作为显式供给点。
  - `UpdateAsync` 保持“按最新已发布版本校验并重绑定 `DefinitionVersion`/`MappingVersion`”。

### 3.3 测试

- `tests/BusinessData.UnitTests/Runtime/Fakes/InMemoryStores.cs`：内存仓储实现新增三个只读方法。
- `tests/BusinessData.UnitTests/Runtime/RecordIdentityResolverTests.cs`：按新语义更新“草稿阻塞”旧断言
  （无已发布版本 → 404；显式版本未发布 → 422），新增“v2 草稿存在仍解析 v1 已发布”。
- `tests/BusinessData.UnitTests/Runtime/StorageMappingResolverTests.cs`：新增纯读测试（不编译、不写入）。
- `tests/BusinessData.UnitTests/Runtime/BusinessDataRuntimeGetUpdateTests.cs`：新增纯读/绑定缺失/绑定版本未发布测试。
- 新增 `tests/Definition.IntegrationTests/Repositories/PublicationConsistencyTests.cs`（真实 PG）：
  最新已发布忽略草稿、指定已发布版本、列表最新已发布、同版本并发发布仅一次成功、已发布产物不可变、
  导入失败无残留且重试成功。
- 新增 `tests/BusinessData.IntegrationTests/Versioning/VersionBindingAndHistoryReadTests.cs`（真实 PG）：
  覆盖任务书 5.7 的 12 项 + v1 记录 v2 发布后仍按 v1 读、Update 后重绑定 v2、读路径不写映射、
  绑定版本未发布/映射缺失显式错误、失败重试、两实例并发首次供给单行、新实例重启一致、绑定可追溯。
- 新增 `tests/Query.IntegrationTests/Security/QueryReadPathPurityTests.cs`（真实 PG）：
  Query 读路径不产生 `storage_mapping` 写入。

## 4. 依赖的正式契约

- Definition `IDefinitionRepository`（新增只读方法，向后兼容扩展）。
- BusinessData `IRecordIdentityResolver`（语义收紧：仅已发布、最新已发布）、`IStorageMappingResolver`
  （新增纯读方法）。
- 既有错误码：`ENTITY_DEFINITION_NOT_FOUND`、`ENTITY_DEFINITION_NOT_PUBLISHED`、`RELATIONSHIP_NOT_FOUND`、
  `STORAGE_MAPPING_NOT_FOUND`、`STORAGE_MAPPING_VERSION_MISMATCH`、`STORAGE_MAPPING_INVALID`。
- Operation / Query 仅通过公开抽象调用，无需修改其内部实现。

## 5. 需要修改的契约

- `IDefinitionRepository` 新增 3 个只读方法（纯增量，不改变既有方法语义）。
- `IStorageMappingResolver` 新增 `ResolveExistingAsync`（纯增量）。
- `IRecordIdentityResolver` 不变更签名，仅收紧已发布/最新已发布语义（与任务书和 ADR-001 一致）。
- 不新增数据库迁移，不修改 001–010。

## 6. 数据库迁移

无新增迁移。复用现有唯一约束与不可变触发器：
- `uq_storage_mapping_entity_def_ver`、`uq_storage_mapping_entity_mapping_ver`；
- `trg_storage_mapping_immutable`、`trg_definition_version_immutable`；
- `definition.definition_version` 行与 `business.storage_mapping` 行作为可追溯绑定事实。

## 7. 安全影响

- 运行时不再被更新的草稿阻塞，也不会静默使用未发布版本；无已发布版本直接 404。
- 历史读取不再产生任何写入副作用，消除“读取历史版本回退/覆盖当前定义或映射”的 P1-006/P1-002 风险。
- 读取缺少供给映射时显式拒绝（404 `STORAGE_MAPPING_NOT_FOUND`），不在读路径补写。
- 映射供给仅在显式写路径发生，依赖数据库唯一约束保证并发幂等，不依赖进程内状态。

## 8. 测试计划

真实 PostgreSQL 集成测试（禁止 Mock 数据库）：
1) v1 发布成功并绑定 v1/映射 v1；
2) v2 发布成功；v2 草稿存在时运行时仍解析 v1；
3) 显式读取 v1 不改变当前定义/映射（行数与内容不变、无新增映射行）；
4) 再读取 v2 得到 v2 结果；
5) v1/v2 并发读取互不破坏；
6) 同版本并发发布只成功一次（409）；
7) 供给失败（破坏性映射 422 / 编译失败）无残留映射行；
8) 失败后重试成功；
9) 新实例（重新构造仓储/解析器/运行时）读取一致状态；
10) 两实例并发首次写入只产生一条映射行；
11) 发布产物不可变（定义版本与存储映射）；
12) 记录 `definition_version`/`mapping_version` ↔ `storage_mapping` ↔ `definition_version` 行一一对应；
附加：v1 记录在 v2 发布后 Get 仍按 v1 解释；Update 后重绑定 v2；Query 读路径不写映射；
`BusinessData.UnitTests` 与 `Query.IntegrationTests` 相关回归。

## 9. 兼容性方案

- `IDefinitionRepository.GetAsync(version: null)` / `ListAsync` 管理语义保持不变，管理端行为不受影响。
- 运行时行为变化：原先“草稿阻塞返回 422”改为“忽略草稿取最新已发布；无已发布 404”；
  原先“读取时惰性补写映射”改为“读取纯读，缺失映射 404”。更新受影响的单元测试断言并在 TEST-REPORT 说明。
- 已有 API 响应结构与错误信封不变。

## 10. 风险和未决问题

- 当前基线无 BusinessModule/Provisioner/Provisioning Gate（Phase D 已回滚），平台级发布状态机以现有
  Definition 生命周期 + 显式映射供给点落地；Phase D 供给必须复用本契约（见 PUBLICATION-STATE-MACHINE.md、
  PROVISIONING-DESIGN.md）。
- 映射“解释数据”在当前基线为精确绑定校验（定义版本已发布、映射行存在、`mapping_version` 一致），
  不做字段重投影/重写；字段级存储策略沿用既有 JSONB 存储模型。
- 同实体不同定义版本并发首次供给可能因 `mapping_version` 唯一约束冲突返回 409，重试可成功；已在
  CONCURRENCY-AND-RECOVERY.md 说明。
