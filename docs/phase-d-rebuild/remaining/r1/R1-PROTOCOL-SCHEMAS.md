# R1 协议 Schema 说明（R1-PROTOCOL-SCHEMAS）

- 基线：`remediation/r1-protocol`（基于 `remaining-r0` @ `d9400b3`）
- Schema 目录：`definitions/schemas/remaining/`
- 向量目录：`definitions/schemas/remaining/vectors/<schema-name>.vectors.json`
- 所有 Schema：JSON Schema **draft 2020-12**、唯一 `$id`（前缀 `https://schemas.lowcode-platform.local/remaining/`）、`additionalProperties: false` 封闭对象
- 契约测试：`tests/Protocol.ContractTests/`（真实 Schema 校验，无 Mock）；命令与结果见 [R1-CONTRACT-TEST-REPORT.md](R1-CONTRACT-TEST-REPORT.md)
- **未修改 `definitions/schemas/` 既有文件**（仅新增 `remaining/` 子目录）
- 状态：Batch A 的 9 个 Schema 已随 34 项协议冻结；Batch B 的 2 个 Schema 仍标注 `x-r1-status: draft` / `PROPOSED`；Batch C（REM-CF-006、REM-EX-005/006）不产出 Schema。Batch A Schema `$id` 中原有 `1.0.0-draft` URI 保持不变以维持引用稳定；冻结状态由登记册与 DECISION-001 §9 决定。

## 0. 总览

| # | Schema 文件 | 对应协议 | 批次 / 状态 | 用途 | 向量数（正/负） |
|---|---|---|---|---|---|
| 1 | `computed-field-definition.schema.json` | REM-CF-001（联动 REM-CF-007） | A / FROZEN | 计算字段定义契约 | 8（2/6） |
| 2 | `computation-expression-v2.schema.json` | REM-CF-002 | A / FROZEN | 计算表达式 AST v2 | 8（3/5） |
| 3 | `function-registry.schema.json` | REM-CF-003 | A / FROZEN | 安全函数 Registry 元数据 | 5（1/4） |
| 4 | `dependency-graph.schema.json` | REM-CF-004 | A / FROZEN | 依赖图 / 无环 / 预算产物 | 5（1/4） |
| 5 | `computation-protocol.schema.json` | REM-CF-005 | A / FROZEN | ComputationContext / Result / Error | 7（3/4） |
| 6 | `operation-write-extension.schema.json` | REM-OP-001 / 002 / 005（联动 004/006/007/008/009） | A / FROZEN | Operation 写入扩展（可选增量） | 9（4/5） |
| 7 | `business-module-definition.schema.json` | REM-BDM-001 / 002 / 003 | A / FROZEN | 模块定义 / 版本 / 精确引用 | 7（2/5） |
| 8 | `business-module-publication.schema.json` | REM-BDM-003 / 004 / 006 | A / FROZEN | 发布 job / 状态机 / 收据 / 激活 | 6（2/4） |
| 9 | `business-module-view-definition.schema.json` | REM-UI-001 | A / FROZEN | 业务视图定义契约 | 7（2/5） |
| 10 | `export-request.schema.json` | REM-EX-002 | B / PROPOSED（draft） | 导出请求 DTO | 5（1/4） |
| 11 | `field-permission-state.schema.json` | REM-UI-005 | B / PROPOSED（draft） | 字段权限状态映射 | 6（2/4） |

合计 11 个 Schema、11 个向量文件、73 条向量（正向 23、负向 50）。

## 1. computed-field-definition.schema.json（REM-CF-001）

- **对应协议**：REM-CF-001 计算字段定义契约；拒绝语义联动 REM-CF-007。
- **用途**：字段定义中 `computed` 元数据的可机读契约，供 Definition 发布期静态校验与消费方读取。
- **关键约束**：
  - 必填：`schema_version`（const `1.0.0`）、`field_id`、`mode`、`result_type`、`expression`、`dependencies`、`expression_version`。
  - `mode` 枚举仅 `display` / `business`：**首版可发布模式仅此两种**；`query` / `stored` 作为可发布计算字段被 Schema 拒绝（`x-r1-rejected-modes` 标注，稳定错误码 `COMPUTED_FIELD_UNSUPPORTED_MODE`）。
  - `expression` 通过 `$ref` 指向 `computation-expression-v2`（禁止 `context_ref`）。
  - `expression_version >= 2`；`dependencies` 为字段 ID 数组且唯一；`usages` 枚举 `read/filter/sort/aggregate/compute/export`。
  - `additionalProperties: false`：拒绝 `default`、`storage_hint` 等未声明字段（禁止客户端赋值语义）。
- **正向向量**：`valid_display_field`（display + money 表达式）、`valid_business_field`（business 模式 + 函数调用）。
- **负向向量**：`reject_query_mode`（query 模式被拒）、`reject_stored_mode`（stored 模式被拒）、`reject_missing_expression`（缺必填）、`reject_unknown_property_default`（禁止 default/未知字段）、`reject_expression_version_1`（版本下限）、`reject_unknown_result_type`（非法枚举）。

## 2. computation-expression-v2.schema.json（REM-CF-002）

- **对应协议**：REM-CF-002 表达式 AST v2 扩展。
- **用途**：计算字段使用的受限类型化 AST；与 `operation/expression/1.0.0` 共享语义并向后兼容。
- **关键约束**：
  - 节点 `oneOf`：`literal`、`field_ref`、`field_path_ref`（`relationship_path` 1..8）、`aggregate_ref`（function 枚举 count/sum/min/max/avg + relationship_id）、`input_ref`、`unary`、`binary`、`call`（args 1..16）、`conditional`。
  - **不包含 `context_ref`**：计算字段禁止请求上下文引用（防跨主体缓存与越权读取）。
  - 封闭操作符与函数名模式；无任意 JS/SQL/脚本节点；`additionalProperties: false`。
- **正向向量**：`valid_field_path_ref`、`valid_aggregate_ref`、`valid_conditional_and_call`。
- **负向向量**：`reject_context_ref`（禁用请求上下文）、`reject_unknown_node_kind`（禁止脚本）、`reject_binary_missing_right`（缺必填）、`reject_unknown_operator`（非法枚举）、`reject_call_empty_args`（越界 minItems）。

## 3. function-registry.schema.json（REM-CF-003）

- **对应协议**：REM-CF-003 安全函数 Registry 契约。
- **用途**：函数元数据唯一来源，供 Schema 枚举、类型检查、求值分发与 SQL 翻译派生。
- **关键约束**：
  - 必填 `schema_version`、`registry_version >= 1`、`functions`（minItems 1）。
  - 函数条目必填 `name`、`version`、`signature`（parameters + return_type）、`deterministic`（const `true`）、`null_semantics`（propagate/skip/coalesce）、`mode_allowlist`、`introduced_in`。
  - `additionalProperties: false`；`deterministic` 强制为 true，非确定性函数（时钟/随机）不可注册。
- **正向向量**：`valid_registry`（coalesce/round）。
- **负向向量**：`reject_non_deterministic`（`deterministic:false`）、`reject_missing_return_type`（缺必填）、`reject_unknown_mode_in_allowlist`（非法枚举）、`reject_empty_functions`（越界 minItems）。

## 4. dependency-graph.schema.json（REM-CF-004）

- **对应协议**：REM-CF-004 依赖图 / 无环 / 预算契约。
- **用途**：发布期构建并固化的计算字段依赖图产物。
- **关键约束**：
  - 必填 `schema_version`、`root_field_id`、`nodes`（minItems 1）、`budget`、`acyclic`。
  - `acyclic` 必须为 `true`：环图产物不可发布（发布期拒绝 `COMPUTED_FIELD_DEPENDENCY_CYCLE`）。
  - `budget` 上限：`max_dependency_depth` 1..8、`max_dependency_nodes` 1..64、`max_fanout` 1..32、`max_expression_depth` 1..16、`max_expression_nodes` 1..128。
  - 节点 `mode` 仅 `display` / `business`；`dependencies` maxItems 32 且唯一。
- **正向向量**：`valid_dag`（含 topological_order 与 engine_semantic_version）。
- **负向向量**：`reject_cycle_artifact`（`acyclic:false`）、`reject_missing_budget`（缺必填）、`reject_budget_out_of_range`（深度 9 越界）、`reject_node_unsupported_mode`（query 模式节点）。

## 5. computation-protocol.schema.json（REM-CF-005）

- **对应协议**：REM-CF-005 ComputationContext / Result / Error 与稳定错误码。
- **用途**：计算执行上下文、结果与错误响应的统一协议对象（`kind` 判别）。
- **关键约束**：
  - `oneOf`：`context`（principal_id/application_code/entity_id/mode(display|business)/requested_usages/correlation_id 必填）、`result`（field_id/computed/masked/value 必填）、`error`（code/message/correlation_id 必填）。
  - `error.code` 为冻结稳定错误码枚举（`COMPUTED_FIELD_*` 共 8 个）；错误对象 `additionalProperties: false`，**禁止携带 value/中间结果/存在性**。
  - `context.mode` 仅 display/business，stored/query 被拒。
- **正向向量**：`valid_context`、`valid_result`、`valid_error`。
- **负向向量**：`reject_error_with_value`（错误携带值泄露）、`reject_unknown_error_code`（非法枚举）、`reject_context_stored_mode`（非法模式）、`reject_error_missing_correlation`（缺必填）。

## 6. operation-write-extension.schema.json（REM-OP-001 / 002 / 005）

- **对应协议**：REM-OP-001 `operation_kind` 扩展、REM-OP-002 聚合/子记录命令、REM-OP-005 Business Action；联动 REM-OP-004/006/007/008/009。
- **用途**：作为 `operation-contract/1.0.0`（`operation-definition.schema.json`）的**可选增量片段**；既有必需字段与 `update/create/delete` 语义完全保持不变。
- **关键约束**：
  - `operation_kind` 枚举扩展为 11 个：`update/create/delete` + `child_update/child_delete/replace_child_collection/relation_link/relation_unlink/business_action/workflow_start/workflow_task_action`。
  - `aggregate_mutations`：relationship_id/input_field/operation(create|update|delete) 必填，可选 id_field/expected_version_field/parent_binding/delete_mode(soft_delete|restrict|cascade)。
  - `business_action.action_binding` 二选一：`bep`（bep_id + 可选固定版本）或 `operation_sequence`（步骤固定版本）。
  - 条件约束：子记录 kind 必须带 `aggregate_mutations`；`business_action` / Workflow 动作 / 关系写入必须带对应 binding 且 `idempotency_policy.required=true`；`workflow_task_action` 必须声明 `action`。
  - 授权配置：`parent_authorization`、`child_authorization`（create/update/delete 动作）、`relationship_authorization`；`capabilities` 显式能力声明。
  - `additionalProperties: false`（禁止 SQL 等未声明字段）。
- **正向向量**：`valid_legacy_update`（向后兼容）、`valid_child_update`、`valid_workflow_start`、`valid_business_action`。
- **负向向量**：`reject_child_update_missing_mutations`、`reject_business_action_idempotency_false`、`reject_unknown_kind`（非法枚举）、`reject_relation_link_missing_binding`、`reject_unknown_property`（未知字段）。

## 7. business-module-definition.schema.json（REM-BDM-001 / 002 / 003）

- **对应协议**：REM-BDM-001 模块定义/版本、REM-BDM-002 精确引用绑定；REM-BDM-013 并入本模型（`target_type` 含 `computed_field`）。
- **用途**：BusinessModuleDefinition / BusinessModuleVersion 可机读契约（版本不可变、精确引用）。
- **关键约束**：
  - 必填 `schema_version`、`application_code`、`module_code`、`name`、`module_version >= 1`、`status`、`draft_revision >= 1`、`version_reference`、`content_hash`（`sha256:<64 hex>`）、`updated_at`。
  - `status` 枚举含正常路径（Draft/Validating/Compiling/Provisioning/Ready/Published/Archived）与异常路径（ValidationFailed/CompilationFailed/ProvisioningFailed/PublicationFailed）。
  - `version_reference` 每项必填 target_type（10 类，含 computed_field/query_definition/ui_definition/permission_definition/storage_mapping）、target_code、`target_version`（**整数 >= 1，禁止 latest**）、target_artifact_hash、mapping_version。
  - 状态条件：`Published` 必须含 `publication_id`、`published_at`、`artifact_hash` 且 `version_reference` 非空；失败态必须含 `diagnostics`。
- **正向向量**：`valid_draft`、`valid_published`。
- **负向向量**：`reject_published_missing_publication`（非法状态组合）、`reject_latest_reference`（latest 引用）、`reject_invalid_status`（非法枚举）、`reject_failed_without_diagnostics`（异常路径缺诊断）、`reject_missing_content_hash`（缺必填）。

## 8. business-module-publication.schema.json（REM-BDM-003 / 004 / 006）

- **对应协议**：REM-BDM-003 发布状态机与幂等、REM-BDM-004 job/租约/代次/收据、REM-BDM-006 激活事务。
- **用途**：发布 job / 状态机 / 收据 / 激活记录的可机读契约。
- **关键约束**：
  - 必填 `schema_version`、`publication_id`（UUID）、`module_code`、`module_version`、`state`、`expected_draft_revision`、`request_hash`、`attempt_count`、`max_attempts`（1..10）、`generation`、`activated`、`receipts`、`created_at`。
  - `state` 枚举含正常与异常路径；条件约束：`Published` ⇒ `activated=true` 且必须含 `activated_at`、`artifact_hash` 且 `receipts` 非空；非 Published ⇒ `activated=false`；失败态必须含 `diagnostics`。
  - `receipts` 项必填 artifact_type/artifact_ref/target_version/artifact_hash/status（prepared|failed）；`failed` 收据必须含 `error_code`。
- **正向向量**：`valid_published`、`valid_provisioning`。
- **负向向量**：`reject_published_not_activated`（非法状态转换/组合）、`reject_failed_without_diagnostics`、`reject_invalid_state`（非法枚举）、`reject_failed_receipt_without_error_code`。

## 9. business-module-view-definition.schema.json（REM-UI-001）

- **对应协议**：REM-UI-001 BusinessModule View Definition 契约与唯一适配器。
- **用途**：D 层业务视图定义的强类型契约，经唯一适配器确定性映射为标准 `UiDefinition 1.0.0`。
- **关键约束**：
  - 必填 `schema_version`、`view_id`、`view_type`（list/form/detail/workspace）、`entity`（entity_id + definition_version 精确版本）、`fields`（minItems 1）、`actions`。
  - `actions` 每项必须精确绑定 `operation_id` + `operation_version >= 1`。
  - `view_type=form` ⇒ 必须声明 `form.submit_action_id`。
  - `query` 精确引用 `query_code + query_version`；`permissions.field_states` 枚举与 REM-UI-005 对齐（仅展示提示）。
  - `additionalProperties: false`：禁止 `data_source.parameters` 私有 JSON 映射通道与可执行源码。
- **正向向量**：`valid_list_view`、`valid_form_view`。
- **负向向量**：`reject_form_missing_submit`、`reject_missing_entity`、`reject_action_missing_version`、`reject_private_parameters_channel`、`reject_invalid_view_type`。

## 10. export-request.schema.json（REM-EX-002，Batch B 草案）

- **对应协议**：REM-EX-002 导出请求 DTO（Batch B，`PROPOSED`，标注 `x-r1-status: draft`）。
- **用途**：同步 CSV 导出请求契约；复用 BQM QueryRequest 子集 + 显式字段集合。
- **关键约束**：
  - 必填 `schema_version`、`application_code`、`entity_id`、`fields`（1..50、唯一、字段 ID 模式，**禁止 `*`**）、`format`（const `csv`）、`mode`（sync|async；async 属 Batch C 暂缓，未冻结前拒绝 `EXPORT_NOT_READY`）。
  - 可选 `definition_version`、`idempotency_key`、`source`、`projection`、`filter`、`sort`、`relationships`。
  - `additionalProperties: false`：禁止 `raw_sql` 等客户端注入字段。
- **正向向量**：`valid_sync_csv`。
- **负向向量**：`reject_wildcard_field`（`*` 通配）、`reject_unsupported_format`（非法枚举）、`reject_missing_fields`（缺必填）、`reject_unknown_property`（未知字段）。

## 11. field-permission-state.schema.json（REM-UI-005，Batch B 草案）

- **对应协议**：REM-UI-005 字段权限状态标准映射（Batch B，`PROPOSED`，标注 `x-r1-status: draft`）。
- **用途**：UI/RenderPlan 字段权限状态通道；**仅展示层**，不构成授权门。
- **关键约束**：
  - 必填 `schema_version`、`field_id`、`state`（hidden/readonly/masked/write_only/read/edit）、`source`（server_policy|adapter_declaration）、`authoritative`。
  - `authoritative` 必须为 const `false`：拒绝将前端状态声明为权威授权。
  - `state=masked` ⇒ 必须提供 `mask_strategy`（partial/full/hash/none）。
- **正向向量**：`valid_masked`、`valid_hidden`。
- **负向向量**：`reject_authoritative_true`（前端当安全门）、`reject_masked_without_strategy`、`reject_invalid_state`（非法枚举）、`reject_missing_field_id`（缺必填）。

## 12. 向量文件格式与契约测试

向量文件格式（`*.vectors.json`）：

```json
{
  "schema": "<schema-name>",
  "schema_id": "https://schemas.lowcode-platform.local/remaining/<schema-name>/1.0.0-draft",
  "protocol": "REM-XXX-NNN",
  "vectors": [
    { "name": "valid_x", "description": "...", "expected": "valid", "instance": { } },
    { "name": "reject_x", "description": "...", "expected": "invalid", "instance": { } }
  ]
}
```

契约测试 `tests/Protocol.ContractTests/`：
- `SchemaFilesSmokeTests`：扫描 `definitions/schemas/**/*.schema.json` 断言全部为 draft 2020-12 且 `$id` 全局唯一；断言每个 remaining Schema 有对应向量文件且每文件至少 1 正 + 2 负；检查向量 `schema_id` 存在。
- `SchemaVectorTests`：使用 `JsonSchema.Net 7.4.0` 加载全部 remaining Schema 注册到 `SchemaRegistry`（支持跨 Schema `$ref`），逐条校验 `expected` 与 `IsValid` 一致。
- 无 Mock、无跳过；真实运行结果见 [R1-CONTRACT-TEST-REPORT.md](R1-CONTRACT-TEST-REPORT.md)。

## R2-DEC-07 Schema Amendment（2027-01-02）

项目负责人已批准 BusinessModule canonical content hash 语义。为避免旧客户端把“任意格式正确的 SHA-256 字符串”误认为符合新语义，BusinessModuleDefinition Schema 从 1.0.0-draft 修订为 1.1.0：
- $id：business-module-definition/1.1.0；
- schema_version：1.1.0；
- content_hash：服务端复算的 RFC 8785 JCS canonical JSON SHA-256；
- 根级服务元数据排除字段、对象 key 排序、数组顺序、重复属性/非有限数值拒绝规则记录在 Schema 的 x-content-hash 扩展；
- 新增跨语言固定向量：business-module-content-hash.vectors.json。
旧 1.0.0-draft 作为历史协议版本保留；新版本不静默改变旧协议语义。

## R2-DEC-08 Schema Amendments（2027-01-02）

为落实 Published 与 Activation 分离，新增两份独立 Schema 与 vectors：
- business-module-published-snapshot.schema.json：不可变 Published snapshot，固定 publication_id、application/module/version、definition schema/compiler version、content_hash、artifact_hash、snapshot 与 published_at；不含 activated 状态。
- business-module-activation.schema.json：独立 activation pointer，固定 publication_id 与 activation_revision；每次切换/回滚都递增 revision。
- 原 business-module-publication.schema.json 修订为 1.1.0，继续描述 publication job/terminal result；移除 activated/activated_at 权威字段，ActivationPointer 是唯一运行时激活事实来源。
