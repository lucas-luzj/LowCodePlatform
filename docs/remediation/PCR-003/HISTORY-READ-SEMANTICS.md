# PCR-003 历史读取语义

## 1. 目标场景

```text
v1 发布 → v2 发布（或 v2 草稿存在）→ 读取 v1 → 读取 v2
```

读取 v1 必须：不修改当前平台定义、不回退 Storage Mapping、不覆盖 v2 发布状态、不改变 v2 版本绑定、
不跳过 v2 加载所需校验；只能使用 v1 对应的不可变发布产物与绑定信息。

## 2. 运行时读取路径（BusinessDataRuntime.GetAsync）

1. 按 `(applicationCode, entityCode)` 通过 `ResolvePublishedEntityAsync(version: null)` 解析**最新已发布**
   实体，取得应用主键与定义主键（忽略更新草稿；无已发布版本 → 404 `ENTITY_DEFINITION_NOT_FOUND`）。
2. 按 `(applicationId, entityId, recordId)` 读取记录；不存在/已删除/跨实体/跨应用 → 404 `RECORD_NOT_FOUND`。
3. 按记录自身 `DefinitionVersion` 解析该**精确已发布**定义版本：
   - 该版本不存在 → 404 `ENTITY_DEFINITION_NOT_FOUND`；
   - 该版本存在但未发布（draft/validated/deprecated）→ 422 `ENTITY_DEFINITION_NOT_PUBLISHED`；
   - 绝不静默回落到最新版本。
4. 调用 `IStorageMappingResolver.ResolveExistingAsync(boundEntity)` **纯读**查询
   `(application_id, entity_id, definition_version)` 映射行：
   - 不存在 → 404 `STORAGE_MAPPING_NOT_FOUND`（不编译、不补写）；
   - `mapping.MappingVersion != record.MappingVersion` → 422 `STORAGE_MAPPING_VERSION_MISMATCH`。
5. 返回记录数据与系统元数据（含记录自身 `definition_version`/`mapping_version`）。

全流程只执行 `SELECT`，不产生任何 `INSERT/UPDATE/DELETE`。

## 3. 版本解析规则

| 场景 | 结果 |
|---|---|
| 只有 v1 发布 | 运行时解析 v1 |
| v1 发布，v2 草稿（`current_version=2`） | 运行时仍解析 v1；管理端 `GetAsync(version:null)` 仍按管理语义返回 v2 草稿 |
| v1、v2 均发布 | 运行时最新解析 v2；记录按各自绑定版本读取 |
| 指定 `version` 且已发布 | 返回该精确版本 |
| 指定 `version` 未发布 | 422 `ENTITY_DEFINITION_NOT_PUBLISHED` |
| 指定 `version` 不存在 | 404 `ENTITY_DEFINITION_NOT_FOUND` |
| 无任何已发布版本 | 404（实体 `ENTITY_DEFINITION_NOT_FOUND` / 关系 `RELATIONSHIP_NOT_FOUND`） |
| 关系存在更新草稿 | 关系解析与实体涉及关系列表均取最新已发布版本，不被草稿遮蔽 |

## 4. Query 读路径

- `QueryValidator` 仅通过 `IRecordIdentityResolver` 解析已发布实体/关系（最新已发布），不调用
  `IStorageMappingResolver.ResolveOrCompileAsync`；Query 执行器直接读取 `business.business_record`。
- 测试 `QueryReadPath_DoesNotWriteStorageMapping` 断言执行 Query 前后 `business.storage_mapping` 行数为 0。

## 5. 写路径与显式升级

- `CreateAsync`：解析最新已发布定义 → `ResolveOrCompileAsync` 显式供给（幂等）→ 记录绑定当前
  `DefinitionVersion`/`MappingVersion`。
- `UpdateAsync`：解析最新已发布定义 → `ResolveOrCompileAsync` 显式供给 → 校验补丁 → 记录重绑定到
  最新 `DefinitionVersion`/`MappingVersion`（显式升级语义）。
  - v1 记录在 v2 发布后、未更新前 `GetAsync` 仍按 v1 解释；
  - 经 v2 兼容 `UpdateAsync` 后绑定变为 v2；破坏性升级被兼容性检查拒绝（422），记录保持 v1 绑定。
- `DeleteAsync` / 关系操作：解析最新已发布定义/关系，不写映射。
- Operation update/create/delete 沿用既有路径；Operation update 的目标实体解析现为“最新已发布”，
  符合预期；Operation create 仍为显式供给点。

## 6. 失败与错误语义汇总

| 错误码 | HTTP | 触发 |
|---|---|---|
| `ENTITY_DEFINITION_NOT_FOUND` | 404 | 无已发布版本、指定版本不存在、记录绑定版本不存在 |
| `ENTITY_DEFINITION_NOT_PUBLISHED` | 422 | 指定版本/记录绑定版本存在但非 `published` |
| `RELATIONSHIP_NOT_FOUND` | 404 | 无已发布关系 |
| `STORAGE_MAPPING_NOT_FOUND` | 404 | 记录绑定定义版本尚未供给（读取纯读不补写） |
| `STORAGE_MAPPING_VERSION_MISMATCH` | 422 | 映射兼容性破坏或记录 `mapping_version` 与映射行不一致 |
| `STORAGE_MAPPING_INVALID` | 422 | 映射编译失败 |
| `RECORD_NOT_FOUND` | 404 | 记录不存在/已删除/跨实体/跨应用 |

## 7. 数据解释说明

当前基线业务数据统一存储在 `business_record.data`（JSONB），Storage Mapping 描述字段存储策略与索引
计划。`GetAsync` 的“按绑定版本解释”落实为：精确已发布定义版本解析 + 该版本映射存在性校验 +
`mapping_version` 一致性校验，不重写已存 JSONB；字段级校验与归一化仍按绑定定义版本执行。
