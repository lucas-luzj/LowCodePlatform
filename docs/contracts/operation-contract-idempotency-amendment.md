# operation-contract/1.0.0 增补 A：幂等作用域与请求指纹

- **状态**：已冻结（Phase 0，主控 2026-12-28）
- **适用范围**：`operation-contract/1.0.0` 向后兼容增补，不改变既有必填字段、不改变 `schema_version = 1.0.0`
- **关联整改项**：`BC-FIX-001`
- **落地位置**：
  - `definitions/schemas/operation/operation-definition.schema.json`（`idempotency_policy.scope`）
  - `Operation.Contracts/OperationContractConstants.cs`（`IdempotencyScopePrincipal`）
  - `Operation.Contracts/OperationModels.cs`（`OperationIdempotencyPolicy.Scope`）
  - `Operation.Domain/Operations/OperationDefinitionParser.cs`（拒绝非 `principal` 作用域）

## 1. 幂等键作用域（冻结）

- 唯一支持的作用域为 `principal`（`idempotency_policy.scope` 缺省即 `principal`）。
- 幂等键唯一性约束为：
  `(application_id, operation_id, operation_version, principal_id, idempotency_key)`
- 语义：**幂等键属于调用者本人**。其他用户使用相同字符串的幂等键，不会命中、也不会读取到前一个用户的执行结果。

## 2. 请求指纹（冻结）

`request_fingerprint = SHA-256( canonical_json )`，小写十六进制 64 字符。`canonical_json` 为包含以下字段的 JSON 对象（键按 ordinal 排序，`null` 显式写出，`input` 保持调用方语义、空输入为 `{}`）：

```json
{
  "active_department_id": "<uuid | null>",
  "application_id": "<uuid>",
  "expected_version": 1,
  "input": {},
  "operation_id": "approve_sales_order",
  "operation_version": 1,
  "principal_id": "<uuid>",
  "target_record_id": "<uuid | null>"
}
```

- `input_hash`（仅输入内容的哈希）继续保留用于审计与排障，**不再单独作为重放判定依据**。
- 重放判定：同作用域记录存在 + `operation_id`/`operation_version` 一致 + `request_fingerprint` 一致 + `status = Completed` → 重放原执行结果（`IdempotencyReplayed = true`）。
- 任一指纹字段不一致 → `409 OPERATION_IDEMPOTENCY_CONFLICT`，不得重放、不得覆盖原记录。
- `status = InProgress` → `409 OPERATION_IDEMPOTENCY_IN_PROGRESS`。

## 3. 执行顺序（冻结）

```text
解析已发布 Operation 定义
  → 输入 Schema 校验
  → 幂等键策略校验（required / 长度）
  → PDP 实体+动作授权（Deny 立即 403，不读取幂等表）
  → 解析目标实体（published）
  → 计算 request_fingerprint
  → 按 principal 作用域查询幂等记录并判定（重放 / 冲突 / 进行中 / 新执行）
  → 单事务：claim 幂等记录（唯一约束）→ 锁目标记录 → 记录级/字段级授权
           → 前置条件/状态机/规则/效果/不变量 → 更新记录 → 执行记录 → 审计 → Outbox → 提交
```

- 授权检查必须先于任何幂等重放读取。
- 事务内 `claim` 唯一约束冲突（并发）时，必须按同一 principal 作用域重新读取并判定，不得读取其他 principal 的记录。

## 4. 兼容与迁移

- 迁移 `008_bc_fix_operation_idempotency.sql`（由 `BC-FIX-001` 交付，禁止修改 001–007）：
  - `operation.idempotency_record` 新增 `principal_id`、`active_department_id`、`target_record_id`、`expected_version`、`request_fingerprint`；
  - 既有行从 `operation.execution` 回填 `principal_id` / `active_department_id` / `target_record_id`，`request_fingerprint` 回填为 `'legacy:' || input_hash`；
  - 删除旧约束 `uq_operation_idempotency`，新增唯一索引 `uq_operation_idempotency_principal (application_id, operation_id, operation_version, principal_id, idempotency_key)`。
- 历史记录指纹为 `legacy:` 前缀，永不与新指纹相等 → 历史键再次提交一律 `409 OPERATION_IDEMPOTENCY_CONFLICT`，杜绝误重放。
