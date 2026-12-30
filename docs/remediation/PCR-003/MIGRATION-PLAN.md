# PCR-003 迁移计划

## 1. 数据库迁移

- **无新增迁移**，未修改 `database/migrations/001`–`010`。
- 复用现有结构：
  - `definition.definition` / `definition.definition_version` 及不可变触发器、`current_version` 约束触发器；
  - `business.storage_mapping` 的 `uq_storage_mapping_entity_def_ver`、
    `uq_storage_mapping_entity_mapping_ver`、不可变触发器；
  - `business.business_record` 的 `definition_version`/`mapping_version` 列与索引。

## 2. 契约变更

- `IDefinitionRepository` 新增只读方法（纯增量，不改变既有方法）：
  - `GetLatestPublishedAsync`
  - `GetPublishedAsync`
  - `ListLatestPublishedAsync`
- `IStorageMappingResolver` 新增 `ResolveExistingAsync`（纯增量）。
- `IRecordIdentityResolver` 签名不变，语义收紧为“仅已发布、最新已发布”。

## 3. 行为变化与兼容性

| 场景 | 旧行为 | 新行为 |
|---|---|---|
| v1 已发布、v2 草稿存在，运行时解析 | 取 `current_version`=v2 草稿 → 422 | 取最新已发布 v1，正常运行 |
| 只有草稿/无已发布版本 | 422 `ENTITY_DEFINITION_NOT_PUBLISHED` | 404 `ENTITY_DEFINITION_NOT_FOUND` / `RELATIONSHIP_NOT_FOUND` |
| 指定未发布版本 | 422 `ENTITY_DEFINITION_NOT_PUBLISHED` | 保持 422 |
| 读取记录时映射不存在 | 惰性编译并写入映射后返回 | 纯读，返回 404 `STORAGE_MAPPING_NOT_FOUND` |
| 读取记录绑定版本未发布/不存在 | 按当前定义解释 | 422/404 显式错误，不回退最新版本 |
| 管理端 `GetAsync(version:null)` / `ListAsync` | 按 `current_version` | 不变 |
| 写路径（Create/Update/Operation create） | 惰性供给映射 | 保持显式供给（幂等、并发安全） |

- API 响应信封、错误码与路径不变；仅运行时版本解析与读路径副作用按安全要求收紧。
- 旧数据无需迁移：既有记录已有 `definition_version`/`mapping_version` 绑定与对应映射行；若存在
  “有记录但无映射行”的历史脏数据，读取将显式返回 404 `STORAGE_MAPPING_NOT_FOUND`，需通过显式写
  操作或管理供给补齐（不在读路径补写）。

## 4. 发布与回滚

- 代码级变更，无 schema 变更；回滚代码即可恢复旧解析逻辑（不建议，会重新引入 P1-006 风险）。
- 建议部署顺序：先部署 Definition/BusinessData 库变更（同一模块化单体），再验证运行时读取与发布。
- 回滚不涉及数据修复；新增只读方法不影响旧调用方。

## 5. 测试与验证

- 真实 PostgreSQL 集成测试覆盖 12 项任务书测试与回归（详见 TEST-REPORT.md）。
- 构建 `dotnet build LowCodePlatform.sln -v q --nologo` 0 错误 0 警告。
