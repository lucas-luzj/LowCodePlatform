# PCR-004 BQM 查询授权评估

范围：`src/backend/Modules/Query/**`（不改 Authorization/Operation/Definition/BusinessData/Workflow 内部实现）。
依据：任务书第六章 6.2/6.5、Agent BQM-C 指令第 3–4 节、审核问题 P1-005。

## 1. 查询入口与执行链

- 入口：`Platform.Api/Endpoints/QueryEndpoints.cs` 的 `POST /api/v1/runtime/applications/{app}/query`
  与 `/query/aggregate`，均要求已认证业务主体（bootstrap 管理凭据被拒绝）。
- 链路：`QueryRuntime.QueryAsync/AggregateAsync` → JSON Schema 校验（`JsonBqmSchemaValidator`）→
  `QueryValidator.ValidateAndAuthorizeAsync`（实体/关系解析、逐实体 PDP、字段/用途/关系/聚合/分页预算校验）→
  `QuerySqlCompiler`（Q1/Q2）或 `AggregateSqlCompiler`（Q3）→ `PostgresQueryExecutor` →
  `QueryRuntime.ApplyListFieldSecurity`（结果字段裁剪与脱敏）。
- 游标：`HmacQueryCursorProtector` 签名并绑定上下文（应用/实体/定义版本/排序/投影/filter/关系树/主体/活动部门，
  `QueryCursorProtector.cs`）；翻页复用同一 `ValidatedQueryPlan` 与同一 SQL 编译路径，WHERE 中的根 scope/关联 scope
  始终存在，游标只追加 keyset 谓词。

## 2. 逐项核查结果

| 项目 | 现有执行点 | 结论 |
|---|---|---|
| 字段投影 | `QueryValidator.ValidateProjection`（`read` + 可读）；`QueryRuntime.ShapeFields` 裁剪/脱敏 | **已修复隐式投影缺口**（见 §3.1） |
| 记录范围（根） | `QuerySqlCompiler.Compile` 首位 `CompileScope(r0, plan.RecordScope)`；`AggregateSqlCompiler.Compile` WHERE 首位 scope | 满足；聚合根 scope 有单测与真实 PG 测试 |
| 关联查询（project） | `QuerySqlCompiler.CompileProjectRelationship` + `AppendRelatedRecordPredicates`：关联实体 application/entity/soft-delete/`AuthorizedScope`/filter 全部内联 `LEFT JOIN ... ON`；嵌套递归 | 满足 |
| 关联查询（exists） | `QuerySqlCompiler.CompileExistsRelationship`：子查询 WHERE 内联同一组谓词；嵌套 exists/project 子节点递归附加 | 满足（新增真实 PG 跨用户/跨部门测试） |
| 关联字段策略/用途 | `QueryValidator.ValidateRelationshipsAsync` 对每个关联实体独立 PDP，projection/filter 用目标实体 `FieldPolicies`/`TargetFields` 校验 `read`/`filter`；嵌套同样递归 | 满足；`usages` 缺 read/filter 均 403 |
| 筛选 | 根/关联/聚合 filter 校验 `filter`；SQL 参数化（`FilterSqlCompiler`） | 满足 |
| 排序 | `ValidateSort` 校验 `read`+`sort`；`BuildOrderBy` 仅根字段 | 满足；游标模式同样校验 |
| 聚合 | `/aggregate` 走同一 validator：`AuthorizeAsync(requireAggregate:true)` 校验 `AllowAggregate`/`AUTH_AGGREGATE_FORBIDDEN`；group_by `read`、aggregates `aggregate`；`AggregateSqlCompiler`/`AggregateFilterSqlCompiler` 二道防线；根 scope 首位 | **已修复静默忽略关联**（见 §3.2） |
| 计算/派生字段 | 基线无计算字段引擎；`QueryFieldCatalog` 现识别派生声明并显式拒绝 | **已修复静默按存储字段读取**（见 §3.3）；完整契约见 `QUERY-USAGE-AUTHORIZATION.md` |
| 导出 | 基线无导出端点 | 契约已定义（`export` 用途），无执行点，不伪造 |
| 分页 | offset/cursor 共用编译路径；游标 HMAC 绑定主体与上下文 | 满足；新增游标授权/跨主体测试 |
| 错误语义 | 403 `QUERY_FIELD_FORBIDDEN`/`QUERY_FIELD_USAGE_FORBIDDEN` 在 SQL 前拒绝；消息仅含字段 ID/用途/上下文，不含记录值；受限记录与不存在记录查询返回相同空页 | 满足（见 §4） |

## 3. 本次发现并修复的缺口

### 3.1 隐式投影绕过 `usages`（根实体与关联实体）

- 位置：`QueryRuntime.ShapeFields`（`QueryRuntime.cs:238-310`）。
- 现象：请求省略 `projection` 时，`QueryValidator.ValidateProjection` 不校验任何字段，运行时只按 `Level`
  过滤 Hidden/WriteOnly，不检查 `usages` 是否包含 `read`。因此 `Level=Read` 但 `usages=["filter"]` 的字段会随整行返回。
- 修复：`QueryRuntime.cs:329` 新增统一 `IsFieldReadAllowed`：`Level ∉ {Hidden, WriteOnly}` 且
  （`usages == null` 或包含 `read`）。显式投影与隐式投影（根/关联）统一使用该判断；Masked 脱敏不变。
- 证据：`QueryAuthorizationRemediationTests.ImplicitProjection_DoesNotReturnFieldsWithoutReadUsage`、
  `RelatedEntity_FieldPolicyAndUsage_RejectWithoutDataLeak`（真实 PG）。

### 3.2 聚合请求静默忽略 `relationships`

- 位置：`QueryValidator.ValidateAndAuthorizeAsync`（`QueryValidator.cs:80-88`）。
- 现象：`AggregateSqlCompiler` 不编译任何关联条件，但 validator 会解析/授权 relationships，导致关联 filter/范围
  被静默忽略（例如聚合上的关联过滤不生效，语义与调用方预期不符，且存在后续误用风险）。
- 修复：`isAggregate && request.Relationships is { Count: > 0 }` 时在聚合校验前显式抛 422
  `QUERY_AGGREGATE_INVALID`（"Relationship queries are not supported in aggregate queries."）。
- 兼容性说明：旧单元测试 `Validate_MoneySumWithRelationshipFilter_DoesNotLockRootCurrency` 断言了“关联过滤不锁定根货币”
  的旧行为，已更新为 `Validate_AggregateWithRelationship_IsRejectedExplicitly`（断言 422），属安全收紧。

### 3.3 派生/计算字段静默按普通存储字段处理

- 位置：`QueryFieldCatalog.Build`（`QueryFieldCatalog.cs:74-140`）、`QueryValidator.EnsureFieldExists`
  （`QueryValidator.cs:959`）、`QueryRuntime.ShapeFields`。
- 现象：实体字段若声明了计算/派生元数据（`type` 为 computed/formula/derived，或字段/`type_config`/`extensions` 中
  `is_computed`/`computed`/`formula`/`expression`/`derived_from`），旧实现将其当普通存储字段读取 `data ->> field`，
  得到 null 而静默忽略，且隐式投影可能带出任意落库值。
- 修复：`QueryFieldMetadata.IsDerived` 标记；任何查询位置（projection/filter/sort/group_by/aggregates/关联目标）
  引用派生字段一律 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`；运行时永不返回派生字段；派生 money 字段不生成 currency 维度。
- 说明：基线 Definition 字段 Schema（`definitions/schemas/definition/field.schema.json`）没有 computed 类型，
  也没有计算字段引擎；本次为“显式拒绝而非忽略”的防御性实现，完整计算字段权限传播契约见
  `QUERY-USAGE-AUTHORIZATION.md` §3，执行点待 D 层实现。

## 4. 错误语义（不泄露存在性/数据）

- 字段不可读：403 `QUERY_FIELD_FORBIDDEN`（消息含字段 ID、Level、上下文）。
- 用途不允许：403 `QUERY_FIELD_USAGE_FORBIDDEN`（消息含字段 ID、usage、上下文）。
- 以上拒绝均发生在 SQL 执行前，响应无 `items`/`data`，消息不回显被拒绝字段值或记录内容。
- 记录存在性：受限记录与不存在记录在过滤查询下均返回 200、`items=[]`、`total_count=0`、`has_more=false`，
  响应体一致，无法据状态码/错误码/计数区分受限记录是否存在。
- 关联受限行：project 模式返回 `relations.{alias}=null`（无字段/错误差异）；exists 模式仅决定父行是否匹配，
  不会返回关联行数据。
- 实体/关系定义不存在（404）与无权读取（403）区分的是**已发布定义元数据**，不属于受限业务记录；定义发布状态本身
  由管理端公开契约约束。字段名未知（400 `QUERY_FIELD_UNKNOWN`）与字段不可读（403）区分的是已发布实体 Schema 元数据，
  同样不包含记录值；若后续需要隐藏字段目录存在性，应在 A3/Definition 发布面统一处理（不在 Query 内私建策略）。

## 5. 验证证据

- 真实 PostgreSQL 集成测试：`tests/Query.IntegrationTests/Security/QueryAuthorizationRemediationTests.cs`（7 个测试）。
- 单元测试：`QueryValidatorAggregateTests`、`QueryFieldUsageValidatorTests` 新增派生字段/聚合关联/关联用途用例。
- 详见 `TEST-REPORT.md`。

## 6. 残留风险与边界

1. 基线无计算字段引擎与导出端点：`compute`/`export` 只有契约与常量，无执行点（见 `QUERY-USAGE-AUTHORIZATION.md`）。
2. 聚合不支持关联/派生字段，现为显式 422；若 D 层需要聚合关联，应扩展 `AggregateSqlCompiler` 并复用同一 PDP/scope/usage 校验。
3. 字段目录存在性对调用方可见（已发布 Schema），如业务要求隐藏字段名需在 Definition/A3 元数据层统一裁决。
