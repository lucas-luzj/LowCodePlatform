# PCR-001 字段用途授权模型

## 1. 用途模型

契约扩展：`Authorization.Contracts.AuthorizationModels.cs:96-101` 中 `FieldPolicyRule` 增加可选
`usages`（JSON 属性 `usages`，类型 `IReadOnlyList<string>?`，默认 `null`）。

用途常量（`AuthorizationContractConstants.cs:27-49`）：

| 常量 | 值 | 含义 | 当前执行点 |
|---|---|---|---|
| `FieldUsageRead` | `read` | 读取/展示（projection、group_by） | `QueryValidator` L302/L380 + 聚合 SQL 编译器 L88 |
| `FieldUsageWrite` | `write` | 创建/修改字段 | `DefaultRecordAuthorizationEvaluator` L192-200（Operation 写路径） |
| `FieldUsageFilter` | `filter` | 查询筛选（根 filter、relationship filter、aggregate filter） | `QueryValidator` L345 + 聚合 filter 编译器 L46 |
| `FieldUsageSort` | `sort` | 排序 | `QueryValidator` L743 |
| `FieldUsageAggregate` | `aggregate` | 聚合计算 | `QueryValidator` L440 + 聚合 SQL 编译器 L149 |
| `FieldUsageExport` | `export` | 导出 | 契约已定义；当前仓库无导出端点（见 PROTOCOL-CHANGES 未纳入项） |
| `FieldUsageCompute` | `compute` | 参与计算表达式 | 契约已定义；当前无计算表达式引擎执行点（见未纳入项） |

## 2. 语义

1. **`usages == null`（旧策略/缺省）**：兼容旧行为，仅由 `Level` 决定；不改变既有策略结果。
2. **`usages != null`（白名单）**：仅列出的用途允许，未列出的用途一律拒绝。
3. **基础 Level 仍然生效**：
   - `Hidden` / `WriteOnly` 永远不可 read（即使 `usages` 包含 `read`，read 检查先拒绝 `QUERY_FIELD_FORBIDDEN`）。
   - `Masked` 在允许 read 时仍按 `MaskStrategy` 脱敏。
   - 写用途要求 Level 为 `Edit` 或 `WriteOnly`，且 `usages` 为空或包含 `write`。
4. **多角色策略合并（PDP）**：`DefaultAuthorizationPdp.MergeUsages`（L234）对非 null 白名单取交集
   （least-privilege）；若所有匹配规则均为 `null`，合并结果保持 `null`；`null` 规则不限制另一角色的白名单。
5. **非法 usage**：加载/保存策略时由 `FieldPolicyValidation.ValidateFieldPolicies`（`FieldPolicyValidation.cs`）
   拒绝，抛 `AuthorizationException` 错误码 `AUTH_POLICY_INVALID`（HTTP 422 语义）；PDP 遇到非法策略
   fail-closed 返回 `Indeterminate`。

## 3. 兼容性

- 旧 JSON `{"level":"read"}` 反序列化为 `Usages == null`；`null` 时不写出 `usages` 属性（`JsonIgnore(WhenWritingNull)`）。
- `auth.access_policy.field_policies_json` 为 JSONB，无需迁移。
- 现有 `FieldPolicyRule(level)` / `FieldPolicyRule(level, maskStrategy)` 构造调用保持编译兼容。

## 4. 持久化

- `PostgresAuthorizationPolicyStore.SavePolicyAsync`（L152）保存前校验；`ListPoliciesAsync`（L129）反序列化后校验；
  System.Text.Json 自动往返 `usages`。
- `InMemoryAuthorizationPolicyStore.SavePolicyAsync`（L47）保存前校验，对象原样保存。
- 旧数据（无 usages）加载为 `null`，行为不变。

## 5. 查询执行点与错误语义

`QueryValidator` 在既有 `EnsureFieldReadable`（Hidden/WriteOnly → 403 `QUERY_FIELD_FORBIDDEN`）之后叠加
`EnsureFieldUsage`（L972-986）：

| 查询位置 | 所需用途 | 违反时错误 |
|---|---|---|
| `projection`（根实体/关系） | `read` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| `group_by` | `read` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| `filter`（根 filter、relationship filter、aggregate filter） | `filter` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| `sort` | `sort` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| `aggregates`（带 `field_id`） | `aggregate` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |

- 不可读（Hidden/WriteOnly）仍优先返回 `QUERY_FIELD_FORBIDDEN`。
- 拒绝发生在 SQL 执行前；错误消息仅包含字段 ID、用途与上下文（如 `projection`/`sort`），不包含任何记录值，
  不会泄露受限记录是否存在。
- 第二道防线：`AggregateSqlCompiler`（group_by→read、aggregates→aggregate）与
  `AggregateFilterSqlCompiler`（filter→filter）复用 `AggregateFieldSql.EnsureFieldUsage`。

## 6. Operation 写路径

`DefaultRecordAuthorizationEvaluator.EvaluateFieldPolicies`（`RecordAuthorizationEvaluator.cs:190-201`）：

```
无规则 → 可写（默认）
Level ∈ {Edit, WriteOnly} 且 (usages == null 或 usages 包含 "write") → 允许
其他（Level 不允许，或 usages 白名单不含 "write"）→ 拒绝 OPERATION_FIELD_FORBIDDEN（403）
```

Operation Runtime 已在 `ExecuteInTransactionAsync` 写入前调用 `IRecordAuthorizationEvaluator`（既有入口），
本次未修改 Operation 模块内部实现。

## 7. 未纳入项

- **计算字段权限传播（任务书 3.6）**：当前 `Definition` 契约/编译器没有计算字段依赖元数据与依赖图，
  无法在 A3/BQM 内部完成依赖解析、循环检测与传播；`compute` 用途已进入契约常量，执行点留待
  Definition/BQM 后续工作包（与 PCR-004 相关）。
- **Export**：当前仓库无导出端点，`export` 用途已进入契约常量；后续导出入口须调用同一 `IAuthorizationPdp` /
  `FieldPolicies` 并检查 `export`。
