# PCR-003 版本绑定模型

## 1. 概念与当前基线映射

| 概念 | 当前基线对应物 | 说明 |
|---|---|---|
| BusinessModuleDefinition | 无（Phase D 已回滚） | 设计资产，当前基线不实现；后续 D 层必须引用平台定义版本 |
| BusinessModuleVersion | 无（Phase D 已回滚） | 模块发布快照，需精确引用平台定义版本号 |
| PlatformDefinition | `definition.definition`（主行，`definition_type` + `definition_code`） | 稳定业务身份；`current_version` 仅管理指针 |
| PlatformDefinitionVersion | `definition.definition_version`（`definition_id, version`） | 权威版本行；`status`、`content_hash`、`content`；已发布不可变 |
| Storage Mapping | `business.storage_mapping`（`application_id, entity_id, definition_version, mapping_version`） | 绑定某实体定义版本的不可变编译产物；`entity_id` 指向定义主行 |
| Compiled Artifact | `storage_mapping.content` / `mapping_hash` | 确定性编译结果；由 `StorageMappingCompiler` 生成 |
| Publication Record | `definition_version` 行（`status='published'`、`published_at`）+ 对应 `storage_mapping` 行 | 发布事实与供给事实均持久化在 PostgreSQL |

## 2. 正式绑定链

```text
business_record
  ├── (application_id, entity_id) ──────────────► definition.definition.id (主行)
  ├── definition_version ──┐
  └── mapping_version ─────┤
                           ▼
business.storage_mapping
  UNIQUE (application_id, entity_id, definition_version)  ──► 唯一映射行
  UNIQUE (application_id, entity_id, mapping_version)
  definition_version ────────────────────────────► definition.definition_version.version
                                                   (definition_id = business_record.entity_id,
                                                    status = 'published', content_hash 不可变)
```

- 记录 `definition_version` 精确指向定义版本行；`mapping_version` 精确指向该定义版本唯一的
  `storage_mapping` 行（`mapping_version` 字段）。
- 运行时只通过 `(applicationCode, definitionType, definitionCode)` + 精确 `version` 解析；
  `version == null` 只取 `status='published' ORDER BY version DESC LIMIT 1`，绝不使用
  `current_version` 或草稿，也不通过 `ContentHash`/进程内状态推断版本。
- 发布快照（Phase D 模块版本）必须保存每个平台定义的精确版本号与映射版本号，不得保存 `latest`
  或仅保存模块 Code/ContentHash。

## 3. 绑定可追溯性

- 给定一条业务记录：`business_record.definition_version` → `definition.definition_version` 行（同
  `entity_id = definition_id`、`version`）→ `business.storage_mapping` 行（同 `application_id`、
  `entity_id`、`definition_version`），三者一一对应。
- `business_record.mapping_version` 必须等于该映射行的 `mapping_version`；`GetAsync` 读取时校验，
  不一致返回 422 `STORAGE_MAPPING_VERSION_MISMATCH`。
- 测试 `RecordBinding_IsTraceableToMappingAndDefinitionVersionRows` 用真实 SQL JOIN 断言该关系与唯一性。

## 4. 版本解析契约

| 调用 | 语义 | 无结果时 |
|---|---|---|
| `IDefinitionRepository.GetAsync(..., version: null)` | 管理语义：按 `current_version`（可能是草稿） | null |
| `IDefinitionRepository.GetLatestPublishedAsync` | 最新 `published` 版本，忽略更新草稿 | null |
| `IDefinitionRepository.GetPublishedAsync(..., version)` | 指定版本且 `published` | null |
| `IDefinitionRepository.ListLatestPublishedAsync` | 每个定义的最新 `published` 版本 | 空列表 |
| `IRecordIdentityResolver.ResolvePublishedEntityAsync(version: null)` | 最新已发布实体 | 404 `ENTITY_DEFINITION_NOT_FOUND` |
| `IRecordIdentityResolver.ResolvePublishedEntityAsync(version: N)` | 精确已发布版本 N | 404 不存在 / 422 未发布 |
| `IRecordIdentityResolver.ResolvePublishedRelationshipAsync` | 最新已发布关系及其源/目标实体 | 404 `RELATIONSHIP_NOT_FOUND` |

## 5. 供给绑定

- `business.storage_mapping` 行的存在即“该定义版本已供给”的持久事实；不设进程内标记。
- 映射行按 `(application_id, entity_id, definition_version)` 幂等；重复供给返回已有行。
- 平台级供给（Phase D BusinessModule 的 provisioner/gate）不在当前基线；后续 D 层供给必须复用
  “发布版本精确绑定 + 显式供给点 + 纯读历史解析”契约（见 PROVISIONING-DESIGN.md）。
