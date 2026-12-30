# PCR-003 发布状态机

## 1. 当前基线状态（Definition Lifecycle）

`definition.definition_version.status` 取值与转换（由 `PostgresDefinitionRepository.UpdateStatusAsync`
与数据库触发器 `trg_definition_version_immutable` 双重保护）：

| 当前状态 | 允许目标 | 触发者 | 说明 |
|---|---|---|---|
| `draft` | `validated`、`published` | 管理端发布/校验流程 | 新定义与 `CreateVersionAsync` 创建的版本均为 `draft` |
| `validated` | `published` | 管理端发布流程 | 校验通过但尚未对外可见 |
| `published` | `deprecated` | 管理端废弃流程 | 仅允许该状态变更，其余列（`content`/`content_hash`/`published_at` 等）不可变 |
| `deprecated` | 无 | — | 终态，不可改不可删 |

约束与机制：
- 已发布版本内容不可变：触发器拒绝 `published` 行除 `published -> deprecated` 外的任何 `UPDATE`，
  拒绝删除 `published`/`deprecated` 行；`content_hash`、`published_at`、`version` 等全部受保护。
- `current_version` 指针必须等于 `MAX(version)` 且引用存在版本（延迟约束触发器）；它只是管理指针，
  不代表“已发布版本”。
- `UpdateStatusAsync` 先 `FOR UPDATE` 锁 `definition` 主行，再锁 `definition_version` 行，随后校验
  转换合法性，因此在同一事务边界内串行化同一版本的并发状态迁移。
- 发布成功判定：`UpdateStatusAsync` 返回 `status='published'` 且 `published_at` 非空并已提交。

## 2. 并发发布

- 同一版本两个并发 `published` 请求：先获得行锁者成功提交；后到者重新读取到
  `current_status='published'`，`published -> published` 不属于允许转换，抛出 409
  `DEFINITION_VERSION_IMMUTABLE`（冲突，非幂等成功）。测试
  `ConcurrentPublish_SameVersion_OnlyOneSucceeds` 验证仅一个成功、状态唯一、无重复版本行。
- 不同版本（v1、v2）发布相互独立，各自行锁，不互相阻塞业务读取；`current_version` 随新版本创建
  前移，但运行时只看 `status='published'`。

## 3. 供给状态（Storage Mapping）

- 供给事实以 `business.storage_mapping` 行是否存在为准，按 `(application_id, entity_id,
  definition_version)` 唯一。
- 映射行创建后不可变（内容不可改、不可删），仅允许 `active -> deprecated` 状态转换（受触发器保护）。
- 供给不是定义发布状态的一部分：定义可先 `published`，映射在首次显式写路径供给；历史读取缺少映射
  时显式 404 `STORAGE_MAPPING_NOT_FOUND`，不会在读路径补供给。
- 失败供给不写入行（编译/兼容性检查在内存完成后才单次 `INSERT`），失败后状态保持“未供给”，可重试。

## 4. 与任务书建议状态的对应

任务书 5.4 建议的模块级状态机（`Draft → Validating → Compiling → Provisioning → Ready → Published
→ Failed/Retired`）当前基线不存在 BusinessModule 工件，故以平台 Definition 生命周期 + 显式映射供给
落地，映射关系如下：

| 任务书状态 | 当前基线落点 |
|---|---|
| Draft | `definition_version.status='draft'` |
| Validating | 管理端校验流程（不在本工作包内部；状态可落 `validated`） |
| Compiling / Provisioning | 显式供给点 `StorageMappingResolver.ResolveOrCompileAsync`（写路径触发；产物 `storage_mapping`） |
| Ready | 定义 `published` 且对应 `storage_mapping` 行存在 |
| Published | 定义 `status='published'`；模块发布快照（Phase D）需额外记录精确绑定 |
| Failed | 供给抛错（422 `STORAGE_MAPPING_VERSION_MISMATCH`/`STORAGE_MAPPING_INVALID`）；不持久化半成品 |
| Retired | `status='deprecated'`；映射可 `deprecated` |

Phase D 重建模块发布时，应在模块版本记录中持久化上述状态（`Pending → Preparing → Ready → Active`
或本表状态），并复用本状态机的不可变、锁序与重试语义；不得另建平行定义体系。

## 5. 重试与恢复

- 发布失败（非法转换、数据库约束）不改变状态，可重试合法转换。
- 供给失败（编译失败 422、兼容性破坏 422、并发唯一冲突 409）不留下映射行；重试或升级到后续兼容
  版本可成功（测试 `BreakingUpgradeProvisioningFailure_LeavesNoResidue_AndRetryOnNextVersionSucceeds`、
  `CompilerFailureDuringProvisioning_LeavesNoMapping_AndRetrySucceeds`）。
- `ImportPackageAtomicAsync` 单事务导入，任一失败整体回滚（应用、定义、版本均不残留），修正后可重试
  （测试 `ImportPackageAtomicAsync_FailureLeavesNoPartialState_AndRetrySucceeds`）。
