# PCR-003 并发与恢复

## 1. 事实来源

- 唯一事实来源为 PostgreSQL：`definition.definition_version`（发布状态/不可变内容）、
  `definition.definition.current_version`（管理指针）、`business.storage_mapping`（供给产物）、
  `business.business_record`（记录绑定）。
- 无进程内版本缓存、无供给标记缓存；新实例/重启后直接读库得到一致状态（测试
  `NewInstance_AfterRestart_ReadsConsistentBoundState`）。

## 2. 并发发布

- 同一版本并发发布：`UpdateStatusAsync` 对 `definition` 主行与 `definition_version` 行加 `FOR UPDATE`
  锁并按同一锁序执行，串行化转换；仅一个成功，另一个 409 `DEFINITION_VERSION_IMMUTABLE`（测试
  `ConcurrentPublish_SameVersion_OnlyOneSucceeds`）。
- 并发创建版本：`CreateVersionAsync` 锁定义主行并校验 `expectedBaseVersion = MAX(version)`，冲突 409。
- 发布后内容不可变由触发器强制（测试 `PublishedVersion_IsImmutable_AndCannotBeRepublishedOrReverted`、
  `PublishedDefinitionAndProvisionedMapping_AreImmutable`）。

## 3. 并发读取

- 读取全部为单条/多条 `SELECT`，无写锁、无副作用；v1/v2 并发读取互不影响，映射/定义行数与内容不变
  （测试 `ConcurrentV1AndV2Reads_DoNotInterfere`、`HistoryRead_V1ThenV2_IsPureRead_AndPreservesCurrentDefinitionAndMappings`）。

## 4. 并发供给（多实例首次写入）

- 两个实例同时首次为同一 `(application_id, entity_id, definition_version)` 供给：
  - 两者都可能编译出相同 `mapping_version`；
  - `uq_storage_mapping_entity_def_ver` 保证只有一个 `INSERT` 成功；
  - 失败方捕获 409 后重读该 `(app, entity, def_version)` 行并返回胜者映射；
  - 两实例写入的记录均绑定同一 `mapping_version`，最终仅一条映射行（测试
    `TwoInstances_ConcurrentFirstWrite_ProvisionSingleMappingRow`）。
- 同实体不同定义版本并发首次供给：`uq_storage_mapping_entity_mapping_ver` 可能使后到者 409 且无对应
  `def_version` 行可重读，此时原样抛出 409；未产生半成品行，重试可成功。
- 映射行创建后不可变；`storage_index` 等衍生数据未在本次改动范围内，不参与版本绑定判定。

## 5. 失败与恢复

- **编译失败**：`ResolveOrCompileAsync` 在内存编译返回失败，抛 422 `STORAGE_MAPPING_INVALID`，无写入；
  重试成功（测试 `CompilerFailureDuringProvisioning_LeavesNoMapping_AndRetrySucceeds`）。
- **破坏性升级**：兼容性检查拒绝（422 `STORAGE_MAPPING_VERSION_MISMATCH`），无新映射行；记录仍按旧
  版本可读；发布兼容后续版本后供给成功（测试
  `BreakingUpgradeProvisioningFailure_LeavesNoResidue_AndRetryOnNextVersionSucceeds`）。
- **导入失败**：`ImportPackageAtomicAsync` 单事务，失败整体回滚，无应用/定义/版本残留；修正后重试
  成功（测试 `ImportPackageAtomicAsync_FailureLeavesNoPartialState_AndRetrySucceeds`）。
- **记录写入事务失败**：映射元数据在独立连接提交（既有行为），记录插入/更新回滚；映射行是幂等可复用
  的不可变产物，重试写入不会产生重复映射。
- **数据库提交结果未知**：重试时先读映射/定义状态（幂等）；发布状态重复提交返回 409 而非重复发布。

## 6. 缓存失效策略

- 当前无缓存需要失效；所有解析每次读库。未来若引入缓存，仅可作为派生加速层，键必须包含
  `(application_id, definition_type, definition_code, version)` 或映射主键，且不得作为供给/发布状态
  的唯一判据（禁止行为清单第 8 条）。

## 7. 已知限制

- 平台级 provisioning job/租约/发布代次属于 Phase D 模块发布层（ADR-002），当前基线不实现；上游
  契约已提供精确绑定、显式幂等供给点与纯读历史解析，D 层必须复用。
- 业务记录写入与映射供给不在同一事务（映射先行、独立连接）；若业务写入失败映射行保留，属可接受
  的幂等预供给产物。
