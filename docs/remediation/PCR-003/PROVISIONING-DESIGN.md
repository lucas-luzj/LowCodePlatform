# PCR-003 供给设计（Provisioning）

## 1. 供给边界

- **显式供给点（写路径）**：`IStorageMappingResolver.ResolveOrCompileAsync(entity, context, ct)`。
  仅在 `BusinessDataRuntime.CreateAsync` / `UpdateAsync`、`PlanChildrenAsync`（聚合子记录创建）以及
  `OperationRuntime` 的 create / 子记录 create 路径调用。
- **纯读解析（读路径）**：`IStorageMappingResolver.ResolveExistingAsync(entity, ct)`。仅调用
  `IStorageMappingRepository.GetByEntityAndDefinitionVersionAsync`，返回已持久化映射或 `null`，
  **绝不编译、绝不写入**。
- 读路径（`BusinessDataRuntime.GetAsync`、Query 验证/执行、BEP read 节点、Delete/Relation 校验等）
  不调用 `ResolveOrCompileAsync`。

## 2. 供给流程（ResolveOrCompileAsync）

1. 按 `(application_id, entity_id, definition_version)` 查询已有映射；存在即返回（幂等命中）。
2. 查询该实体当前 active 映射（上一版本）与下一个 `mapping_version`（`MAX+1`）。
3. 使用 `StorageMappingCompiler` 纯内存确定性编译（无 I/O）。
4. 若上一映射存在，用 `StorageMappingCompatibilityChecker` 校验兼容性；破坏性变更
   （字段删除/类型或策略变化/唯一性变化/可空收紧/新增必填字段/关系破坏）→ 422
   `STORAGE_MAPPING_VERSION_MISMATCH`，**不写入**。
5. 单次 `INSERT INTO business.storage_mapping` 持久化；唯一约束冲突（409）时重读
   `(application_id, entity_id, definition_version)` 已有行返回（并发首次供给幂等收敛）；若仍无行则
   原样抛出 409。

## 3. 幂等与并发

- 幂等键：数据库唯一约束 `uq_storage_mapping_entity_def_ver (application_id, entity_id, definition_version)`。
- 并发首次供给：两个实例同时为同一实体定义版本供给时，一个 `INSERT` 成功，另一个触发唯一冲突并
  重读成功行；最终只有一条映射行，两个写路径都绑定到同一 `mapping_version`。测试
  `TwoInstances_ConcurrentFirstWrite_ProvisionSingleMappingRow` 用两个独立运行时实例验证。
- 同实体不同定义版本并发首次供给可能因 `uq_storage_mapping_entity_mapping_ver` 冲突返回 409（未持久化），
  重试可成功；该冲突不会留下半成品行。
- 不使用进程内 Dictionary/HashSet 作为“已供给”判据；所有判断来自 PostgreSQL。

## 4. 失败恢复

| 失败点 | 持久化影响 | 恢复 |
|---|---|---|
| 编译失败（422 `STORAGE_MAPPING_INVALID`） | 无映射行 | 修正/重试后成功 |
| 兼容性破坏（422 `STORAGE_MAPPING_VERSION_MISMATCH`） | 无映射行 | 发布兼容后续版本后供给成功 |
| 并发唯一冲突（409） | 无重复行 | 自动重读已有行或重试 |
| 写业务记录事务失败 | 映射行可能已提交（元数据独立事务）；业务记录回滚 | 映射行是可复用不可变产物，重试写入幂等 |
| 进程重启/多实例 | 状态全在数据库 | 新实例直接读取 `storage_mapping` / `definition_version` |

## 5. 纯读错误语义

- `GetAsync` 解析记录绑定的定义版本后调用 `ResolveExistingAsync`：
  - 返回 `null` → 404 `STORAGE_MAPPING_NOT_FOUND`（消息注明该定义版本尚未供给），不补写；
  - 映射 `mapping_version` 与记录 `mapping_version` 不一致 → 422 `STORAGE_MAPPING_VERSION_MISMATCH`。
- 读取未发布的绑定定义版本 → 422 `ENTITY_DEFINITION_NOT_PUBLISHED`；绑定版本不存在 → 404
  `ENTITY_DEFINITION_NOT_FOUND`。

## 6. 与 Phase D 供给的关系

当前基线**不包含** Phase D 的 `BusinessModule` / `PlatformDefinitionProvisioner` /
`BusinessModuleProvisioningGate`（Phase D 已回滚）。本工作包交付上游契约：

1. 发布版本精确绑定（`VERSION-BINDING-MODEL.md`）；
2. 显式供给点（本节）——D 层 provisioner/gate 必须调用本契约（或通过正式端口委托）完成平台定义
   版本到存储映射的准备，不得在读取时供给；
3. 纯读历史解析（`HISTORY-READ-SEMANTICS.md`）——D 层历史版本读取不得触发写入或回退当前定义。

后续若引入模块级 provisioning job/租约/收据，应复用本契约的幂等键与不可变产物，并在 D 层持久化状态
（ADR-002），不得把进程内缓存作为唯一事实来源。
