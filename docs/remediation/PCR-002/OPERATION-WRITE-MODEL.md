# PCR-002 Operation 写入模型

## 1. 统一写入契约（operation-contract/1.0.0 amendment）

在 `definitions/schemas/operation/operation-definition.schema.json` 上做向后兼容增量扩展，`$id` 与 `schema_version` 保持不变：

| 字段 | 类型 | 语义 |
|---|---|---|
| `operation_kind` | `update`（缺省）/ `create` / `delete` | 缺省等价 `update`，既有定义行为不变 |
| `child_collections` | `[{relationship_id, input_field}]` | 仅 `create`；主记录创建后在同一事务中创建子记录集合 |
| `parent_binding` | `{relationship_id, input_field}` | 仅 `create`；把子记录绑定到已存在且经授权的父记录 |

条件约束（Schema `allOf` + `OperationDefinitionParser` 双重校验）：

- `create`：`concurrency_policy.mode` 必须为 `none`；`effects` 必须非空；请求不得携带 `target_record_id`。
- `delete`：`effects` 必须为空；`child_collections`/`parent_binding` 禁止；请求必须携带 `target_record_id` 与 `expected_version`。
- `update`（含缺省）：禁止 `child_collections`/`parent_binding`。

## 2. 操作类型与输入输出

| 类型 | 请求 | 授权 | 数据写入 | 输出 |
|---|---|---|---|---|
| update（既有） | `target_record_id` + `expected_version` + `input` | 实体 PDP `authorization.action` + 记录级范围 + 字段写策略 | 锁记录、并发校验、effects 合并、`UpdateRecordAsync` | `{record_id, version, data}` |
| create | `input`（无 `target_record_id`） | 实体 PDP `authorization.action`；字段写策略覆盖全部 effect 字段（含 `usages=write`） | effects 基于 `input` 与空 `record {}` 求值；`BusinessValidationMode.Create`；插入 `business.business_record`（id 新 Guid、version=1、definition_version=已发布版本、mapping_version 来自 storage mapping、owner/created_by/modified_by=principal、deleted_at=null、data=规范化 JSON） | `{record_id, version:1, data}`，有子集合时附加 `children: { <relationship_id>: [{record_id, version, data}] }` |
| delete | `target_record_id` + `expected_version` + `input` | 实体 PDP `authorization.action`（缺省 `execute`）+ 记录级范围 | 锁记录、版本校验、`SoftDeleteRecordAsync`（`deleted_at/deleted_by/modified_by/modified_at`，version+1，`WHERE version=@expected AND deleted_at IS NULL`） | `{record_id, deleted:true}` |

审计、Outbox、幂等、执行记录均沿用既有 Operation 管线（同一事务）。

## 3. 主从表原子创建

`child_collections` 流程（`OperationRuntime.ProcessChildCollectionAsync`，`OperationRuntime.cs:1551`）：

1. 解析已发布 relationship，要求 `one_to_many`/`one_to_one`、源实体为当前主实体、`target_field_id` 非空；否则 422。
2. `input[input_field]` 必须为对象数组（`one_to_one` 最多 1 条）；否则 422。
3. 解析子实体与 storage mapping；子实体 PDP action=`create`，失败 403。
4. 每条子记录：注入父外键 `target_field_id=parentRecordId`（服务端生成，不信任客户端），
   `BusinessValidationMode.Create` 校验，A3 字段写策略（字段策略来自子实体 PDP 决策，含 `usages=write`），
   同事务 `InsertRecordAsync`。
5. 任一子记录失败抛出异常 → 整个 PostgreSQL 事务回滚（主记录也不存在）。
6. 输出 `children` 按子实体字段策略做输出投影。

## 4. 父记录授权（parent_binding）

`ApplyParentBindingAsync`（`OperationRuntime.cs:1703`）：

1. `input[input_field]` 必须是 UUID；解析 relationship，要求类型支持、`target.entity_id` 等于当前操作目标（子）实体、`target_field_id` 非空。
2. 解析父实体（relationship.source），事务内 `LockRecordAsync` 锁父记录快照。
3. 父记录不存在：若含删除行存在返回 409，否则 404；不存在/伪造 UUID 均不得建立关联。
4. 父实体 PDP action=`update`（`ParentPdpActionUpdate`），失败 403。
5. 记录级授权（行范围，`EvaluateRecordAuthorization`）校验父记录归属/部门，失败 403。
6. 注入父外键到子记录数据并纳入字段写策略检查，再执行 `Create` 校验与插入。

## 5. 未包含的能力（如实声明）

- 本次未新增“子记录修改/删除”的聚合 Operation 命令；主从原子写入覆盖主记录创建 + 子记录创建、父记录绑定创建。
- 业务流程启动（Start Workflow）仍由既有 Workflow 模块负责，不在本次 Operation 写模型范围内。
