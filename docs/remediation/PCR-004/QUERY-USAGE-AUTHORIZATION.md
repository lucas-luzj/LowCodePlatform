# PCR-004 查询字段用途与派生/导出授权契约

本文件在 PCR-001 `FieldPolicyRule.usages` 基础上，给出 BQM 查询侧的用途执行点、计算字段（compute）依赖传播契约、
导出（export）契约与错误语义。**基线声明**：当前仓库没有计算字段引擎、没有导出端点；下文 §3/§4 为正式契约定稿，
执行点待 D 层实现，本次不伪造实现。

## 1. 用途模型（沿用 PCR-001，不另建体系）

契约：`Authorization.Contracts.AuthorizationModels.cs` 的 `FieldPolicyRule.usages`（`IReadOnlyList<string>?`）；
常量：`AuthorizationContractConstants.FieldUsageRead/Write/Filter/Sort/Aggregate/Export/Compute`。
语义：

1. `usages == null`：兼容旧策略，仅由 `Level` 决定。
2. `usages != null`：白名单，仅列出的用途允许，未列出的一律拒绝。
3. `Level` 始终生效：`Hidden`/`WriteOnly` 永不可 read；`Masked` 允许 read 时按 `MaskStrategy` 脱敏。
4. 多角色 PDP 合并对非 null 白名单取交集（最小权限）。

## 2. 查询执行点（本次验证与补强）

| 查询位置 | 所需用途 | 第一道（`QueryValidator`） | 第二道 | 违反时错误 |
|---|---|---|---|---|
| projection（根/关联，显式） | `read` | `ValidateProjection` | `QueryRuntime.ShapeFields` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| 隐式投影（省略 projection，根/关联） | `read` | — | **`QueryRuntime.ShapeFields`（本次修复）** | 字段被裁剪，不返回（不报错，不泄露值） |
| group_by | `read` | `ValidateGroupBy` | `AggregateSqlCompiler` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| filter（根/关联/聚合 filter） | `filter` | `ParseAndValidateFilter` | `AggregateFilterSqlCompiler` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| sort（含 cursor 模式） | `sort` | `ValidateSort` | — | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| aggregates（带 field_id） | `aggregate` | `ValidateAggregates` | `AggregateSqlCompiler` | 403 `QUERY_FIELD_USAGE_FORBIDDEN` |
| 关联实体任意位置 | 同上 | 对每个关联实体独立 PDP，用 `TargetFields`/目标 `FieldPolicies` 校验 | 同上 | 同上 |
| 聚合请求携带 relationships | — | **显式拒绝（本次修复）** | — | 422 `QUERY_AGGREGATE_INVALID` |
| 派生/计算字段（任意位置） | — | **显式拒绝（本次修复）** | 运行时裁剪 | 422 `QUERY_DERIVED_FIELD_UNSUPPORTED` |

说明：
- `Hidden`/`WriteOnly` 优先返回 403 `QUERY_FIELD_FORBIDDEN`。
- `usages` 缺失 `read` 的字段在显式 projection 中返回 403；在隐式投影中直接不返回（防御性裁剪），保证不泄露值。
- 关联实体（project 与 exists、嵌套两层）的字段策略与用途与根实体同等生效，已由真实 PG 测试覆盖。
- 聚合根记录范围始终在 `AggregateSqlCompiler` 的 WHERE 首位（`AllowAggregate` 由 PDP 决策校验）。

## 3. 计算字段（`compute`）正式契约（基线无执行点，待 D 层实现）

### 3.1 元数据与依赖图

- 计算字段必须声明：`field_id`、结果类型、表达式（受限声明式表达式，不允许可执行源码）、
  依赖字段集合（本实体字段及允许的关联/聚合引用，引用必须带实体/关系路径与字段 ID）、可声明用途。
- 依赖图在定义发布（Definition/BDM）时静态构建并校验：
  1. 每个依赖字段必须存在且已发布；
  2. 依赖图必须**无环**（含自依赖、多层传递环、经关联/聚合的环），有环拒绝发布（422 稳定错误码）；
  3. 依赖深度/节点数受预算限制，超限拒绝发布；
  4. 发布快照固化依赖图，历史版本读取不重算/不漂移。

### 3.2 权限传播规则（A3 决策 + BQM 执行）

1. **依赖字段权限传播**：派生字段 `F` 的可读性/用途 = `F` 自身策略 ∩ 所有依赖字段（传递闭包）的对应权限。
   - 任一依赖字段不可读（`Hidden`/`WriteOnly`，或 `usages` 缺失 `read`）→ `F` 不可读；
   - 任一依赖字段的 `usages` 缺失 `compute` → `F` 不可计算/不可用；
   - 多层依赖递归传播，直到叶子字段；任一叶子不可用即整体不可用；
   - 聚合依赖（如 `sum(order_items.item_amount)`）还需传播被聚合字段的 `read`+`aggregate` 与被关联实体的记录范围：
     只有调用方有权读取且有权聚合的关联行参与计算；不得把受限关联行纳入结果（范围先于计算）。
2. **用途复核**：`F` 被用于展示/筛选/排序/聚合/导出时，必须分别校验：
   - 展示/投影：`F` 可读且依赖闭包可读；
   - 筛选：`F` 的 `filter` 用途 + 依赖闭包可读（防止通过布尔盲注推断受限值）；
   - 排序：`F` 的 `sort` 用途 + 依赖闭包可读（防止排序推断受限值）；
   - 聚合：`F` 的 `aggregate` 用途 + 依赖闭包可读；聚合依赖还需叶子 `aggregate`；
   - 导出：`F` 的 `export` 用途 + 依赖闭包可读 + 脱敏规则。
3. **失败语义**：派生字段不可用/依赖受限时统一按字段权限拒绝：403 `QUERY_FIELD_FORBIDDEN`（字段自身不可读）或
   403 `QUERY_FIELD_USAGE_FORBIDDEN`（用途/依赖 compute 不允许）；错误消息只含字段 ID/用途/上下文，不包含依赖字段值、
   中间计算结果或记录内容。禁止“降级为 null/省略后继续返回其他字段”来暗示存在性（显式引用时拒绝；隐式投影时整字段裁剪）。
4. **不落库与脱敏**：计算字段不绕过 `Masked`：结果按自身 `MaskStrategy` 脱敏；依赖字段的脱敏级别取最严格者传播到
   中间值，不得通过计算结果反推受限字段原值。

### 3.3 基线现状

- `Definition` 字段 Schema 无 computed 类型，BQM 无表达式引擎、无依赖图构建/循环检测。
- 本次仅实现防御性显式拒绝：声明了派生标记的字段在任意查询位置返回 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`，
  隐式投影不返回派生字段；`compute` 用途常量与白名单校验沿用 PCR-001。
- **待办（D 层）**：定义计算字段元数据与依赖图、发布期无环校验、查询/导出执行点的依赖传播与用途复核、
  对应真实 PG 正/负向测试（含 `Hidden`/`WriteOnly`/`Masked` 依赖泄漏测试）。

## 4. 导出（`export`）正式契约（基线无导出端点，待 D 层实现）

1. 导出必须走独立受控端点（不得复用查询响应后前端拼接），入口执行与查询相同的认证/业务主体检查。
2. 根实体与每个关联/嵌套关联实体分别调用 `IAuthorizationPdp`，应用记录范围（scope）与字段策略；范围在 SQL 编译阶段
   内联，禁止“先导出后过滤”。
3. 导出字段必须校验 `export` 用途（`usages != null` 时必须包含 `export`），并叠加 `read` 可读检查（Hidden/WriteOnly 拒绝）。
4. `Masked` 字段在导出中必须按 `MaskStrategy` 脱敏；不得导出未脱敏原值；若业务需要原始导出，必须由 A3 明确策略
   （如 `Level=Edit/Read` 且显式 `export` 白名单）授权，不得在导出层硬编码例外。
5. 计算字段导出按 §3.2 复核 `export` + 依赖闭包可读 + 脱敏。
6. 错误语义：字段不可导出/不可读返回 403 稳定错误码且不生成文件、不回显字段值；受限记录不进入导出文件，
   不通过行数/错误差异泄露存在性。
7. 审计：导出操作记录操作者、应用、实体、字段集合与筛选条件摘要（不记录受限字段值）。

## 5. 错误码汇总（查询侧稳定码）

| 错误码 | HTTP | 场景 |
|---|---|---|
| `QUERY_FIELD_FORBIDDEN` | 403 | 字段 Hidden/WriteOnly 不可读（projection/filter/sort/group_by/aggregate/关联） |
| `QUERY_FIELD_USAGE_FORBIDDEN` | 403 | `usages` 白名单不允许当前用途（read/filter/sort/aggregate/export/compute） |
| `QUERY_AGGREGATE_INVALID` | 422 | 聚合请求携带 relationships 或聚合定义非法 |
| `QUERY_DERIVED_FIELD_UNSUPPORTED` | 422 | 基线无计算引擎，显式拒绝派生字段引用 |
| `QUERY_FIELD_UNKNOWN` | 400 | 字段不在已发布实体 Schema |
| `QUERY_PAGINATION_INVALID` | 400 | 游标篡改/过期/跨上下文/跨主体 |

所有错误响应仅包含 `code`/`message`/`correlation_id`（及可选诊断），不包含记录数据或字段值。
