# PCR-002 Operation API 契约

## 1. 执行端点

- `POST /api/v1/runtime/applications/{applicationCode}/operations/{operationId}/execute`
- 请求体（`OperationRequest`）：
  - `operation_version`（可选）
  - `input`（对象，按 `input_schema` 校验）
  - `target_record_id`（update/delete 必填；create 必须为空）
  - `idempotency_key`（按 `idempotency_policy` 必填/可选，≤200 字符）
  - `expected_version`（delete 必填；update 按 `concurrency_policy`；也可由 `If-Match` 提供）
- 响应：`OperationExecutionResult`（`execution_id/status/operation_id/operation_version/output/error/idempotency_replayed/correlation_id/audit_id/events/completed_at`）。

## 2. 错误码与 HTTP 状态

| 场景 | HTTP | code |
|---|---|---|
| create 携带 `target_record_id` | 400 | `OPERATION_INPUT_INVALID` |
| delete 缺少 `expected_version` | 409 | `OPERATION_CONCURRENCY_CONFLICT` |
| 目标/父记录不存在 | 404 | `OPERATION_TARGET_NOT_FOUND` |
| 实体 PDP 拒绝 / 记录范围拒绝 / 父记录范围拒绝 | 403 | `OPERATION_FORBIDDEN` |
| 字段写策略拒绝（含 `usages` 缺少 `write`） | 403 | `OPERATION_FIELD_FORBIDDEN` |
| 业务值校验失败（Create 模式） | 422 | `OPERATION_INVARIANT_VIOLATED` |
| relationship 不存在/方向不符/子字段非法 | 422 | `OPERATION_INPUT_INVALID` 或 `OPERATION_DEFINITION_INVALID` |
| delete 版本不匹配 / 已删除 | 409 | `OPERATION_CONCURRENCY_CONFLICT` |
| 幂等指纹冲突 | 409 | `OPERATION_IDEMPOTENCY_CONFLICT` |
| 幂等执行中 | 200 | `status=InProgress`, `error.code=OPERATION_IDEMPOTENCY_IN_PROGRESS` |

## 3. 旧 CRUD 写入口（迁移窗口）

配置键：`Runtime:LegacyRecordWrites:Enabled`（缺省 `false`，`appsettings.json` 显式声明 false）。

默认关闭时以下端点返回 HTTP 403：

```json
{
  "code": "LEGACY_WRITE_DISABLED",
  "message": "Direct runtime record writes are disabled; use POST /api/v1/runtime/operations/{operationId}/execute.",
  "correlation_id": "..."
}
```

覆盖端点：

- `POST /api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records`
- `PATCH /api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records/{recordId}`
- `DELETE /api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records/{recordId}`
- `POST /api/v1/runtime/applications/{applicationCode}/relationships/{relationshipCode}/links`
- `DELETE /api/v1/runtime/applications/{applicationCode}/relationships/{relationshipCode}/links`

保持不变：所有 `GET` 读接口（记录读取、关系列表等）。开关显式为 `true` 时保留旧行为作为迁移窗口，仅测试夹具/迁移期使用。

实现位置：`src/backend/Platform.Api/Endpoints/LegacyWritePolicy.cs`、`RuntimeRecordEndpoints.cs`、`RuntimeRelationEndpoints.cs`。
