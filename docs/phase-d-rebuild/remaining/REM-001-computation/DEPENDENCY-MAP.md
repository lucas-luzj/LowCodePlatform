# REM-001 计算字段体系 · DEPENDENCY-MAP

- 状态标签：`INVESTIGATING`
- 基线：`remediation/remaining-r0` @ `20270ec`
- 说明：上游=REM-001 依赖其提供能力或契约的现有工程/工作包；下游=依赖 REM-001 交付的能力/契约的工程或 REM 工作包。行号证据见 `CURRENT-STATE.md` / `GAP-ANALYSIS.md`。

## 1. 上游依赖（REM-001 依赖谁）

| 上游 | 当前可依赖的真实能力（证据） | 缺失/需上游变更 | 对 REM-001 的影响 |
|---|---|---|---|
| **A3 Authorization** | `FieldPolicyRule.Usages`（`AuthorizationModels.cs:96-101`）；`FieldUsageRead/Write/Filter/Sort/Aggregate/Export/Compute` 常量与 `AllFieldUsages`（`AuthorizationContractConstants.cs:27-48`）；`FieldPolicyValidation`（`FieldPolicyValidation.cs:5-35`）；PDP 白名单交集合并（`DefaultAuthorizationPdp.cs:234-264`）；记录范围 `RecordScopeAst`；`IFieldMasker`。 | 无 `compute` 执行点（GAP-CF-009）；无依赖闭包权限传播服务（GAP-CF-010）；无“计算字段权限决策”接口；`DefaultRecordAuthorizationEvaluator` 仅校验写字段（`RecordAuthorizationEvaluator.cs:161-207`）。 | 权限传播（5.5）无法落地；需 A3 提供/批准依赖闭包决策契约与 `compute` 语义（PCR-001 修订）。 |
| **BQM Query** | 字段目录 `QueryFieldCatalog`（含 `IsDerived` 识别，`QueryFieldCatalog.cs:106-165`）；`QueryValidator` 的 read/filter/sort/aggregate 用途执行点（`QueryValidator.cs:311,354,389,449,752,990-1004`）；`QueryRuntime.ShapeFields` 裁剪/脱敏（`QueryRuntime.cs:238-299,329-343`）；SQL 编译与聚合/过滤编译器；游标绑定。 | 不支持计算字段（GAP-CF-005/006）；派生字段 422/裁剪；无 display 计算阶段；无 query 表达式编译/成本限制；`AggregateFieldSql` 缺第二道 `IsDerived` 防御；`QueryValidator` 解析定义默认取最新已发布（`QueryValidator.cs:147-149`）。 | display/query 模式必须在 BQM 内实现；REM-001 提供 AST/内核/依赖图/权限接口，BQM 提供执行点与投影整形位置。 |
| **Operation / BEP / Workflow** | 受限 AST/解析器/求值器/类型检查器/预算（`Operation.Domain/Rules/*`）；Operation 规则/效果/不变量执行与事务/锁/幂等（`OperationRuntime.cs`）；BEP 图校验/拓扑排序/compute 节点（`BepRuntime.cs:823-880`、`BepTopologicalSorter.cs:47-64`）；Workflow 表达式复用（`WorkflowExpressionEvaluator.cs:40-45,79-84`）；Operation 写字段权限校验（`OperationRuntime.cs:657-665`）。 | 表达式引擎归属 Operation、类型系统窄（GAP-CF-003/004）；Operation 表达式读原值无字段权限（GAP-CF-014）；BEP 无字段级 PDP/类型检查（GAP-CF-015）；BEP compute 不落库。 | 必须复用/提升该内核为唯一实现（不得新建第二套）；business 模式依赖 Operation 事务与权限修复。 |
| **Definition（平台定义/BDM）** | `field.schema.json`/`entity.schema.json` 与 `JsonDefinitionSchemaValidator`（L24-32）；`FieldValidator`（L59-69）与 `DefaultFieldTypeRegistry`；定义版本不可变与发布/历史读取（PCR-003）；`ResolvedEntityDefinition` 携带定义版本与内容（`QueryFieldCatalog.Build` 读取 `EntityRecord.Document.Content`）。 | 无计算字段 Schema/元数据（GAP-CF-001）；无依赖图/环/预算校验（GAP-CF-002）；无发布快照依赖图（GAP-CF-013）；字段类型注册表无计算类型。 | R1 契约需 Definition 冻结并发布；R2 校验/快照由 Definition 实现；REM-001 依赖发布后的定义版本快照。 |
| **数据库/迁移** | `business.business_record`（002）、`storage_mapping`（003）、`definition_version`（001）、`operation.bep_*`（006）；记录级 `version` 乐观并发。 | 无计算字段/重算表（GAP-CF-008/012）；stored 模式需新迁移（011+，当前首版暂拒）。 | 首版 display/business 无需新迁移；query 可能需索引/成本评估；stored 必须迁移与回填协议。 |
| **A3 策略存储** | `PostgresAuthorizationPolicyStore`/`InMemoryAuthorizationPolicyStore` 保存/加载校验 usage（`FieldPolicyValidation`）；无迁移（`field_policies_json` JSONB）。 | 无变化需求（`compute` 已在允许集合）。 | 无需改表；策略语义由 A3 扩展执行点。 |

## 2. 下游影响（谁依赖 REM-001）

| 下游 | 依赖内容 | 接口面/契约 | 备注 |
|---|---|---|---|
| **REM-004 导出能力** | 计算字段导出的依赖闭包权限传播、`export` 用途复核、脱敏最严传播、失败语义（拒绝不生成文件、不泄露值）；其 `GAP-EX-007` 明确标注“REM-001 落地后成为阻塞”。 | `docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md` §3.2 + §4.5；REM-001 R1-5/9 的权限决策接口与错误码。 | 导出不得在 REM-001 前自行实现计算逻辑或绕过 BQM；REM-004 仅调用 A3/BQM 执行点。 |
| **REM-005 UI 适配器 / D5 前端** | display 模式结果由服务端返回，前端只渲染；不得客户端求值；计算字段的权限/错误状态展示（不可用/裁剪）。 | BQM 查询响应中的计算字段值（受 `ShapeFields` 整形）与错误码；D1 契约中的计算字段元数据（供设计器展示/校验）。 | D4 数据设计器仅产出 D1 契约；D5 不实现权威求值。 |
| **REM-003 发布/供给** | 计算字段定义、依赖图、表达式/引擎版本随定义发布快照固化、不可变；发布失败无残留；历史版本纯读。 | Definition 发布快照内容扩展（R1-1/R1-4/R1-10）；PCR-002/PCR-003 版本绑定契约。 | 需与 REM-003 协调快照 Schema 版本与不可变触发器约束。 |
| **D2 定义引擎** | 计算字段元数据校验、依赖图/环/预算、发布快照。 | D1 冻结的 `ComputedFieldDefinition`/`DependencyGraph`/错误码；Definition 校验端口。 | 不得新建第二套表达式解析/求值。 |
| **D3 运行时** | display/query 查询链路、business 事务计算、stored 重算编排（若批准）。 | `IComputationEngine`（内核）、`IComputedFieldCatalog`（定义/依赖图）、`IComputationAuthorizationService`（A3 传播）、`IRecalculationService`（stored）。 | 运行时只调用批准端口，不直写业务数据（除既有写入路径）。 |
| **D6 独立验证** | 真实 PG 正/负向测试向量：类型/空值/精度/时区/错误/预算/环/依赖拒绝/跨部门/关联/聚合/导出/重算/历史一致性。 | 契约向量（Schema 正反样例、表达式向量、权限矩阵、错误码）；架构测试（单一引擎检查）。 | 只审公共边界，不修改断言绕过失败。 |
| **Workflow（现有）** | 表达式引擎提升/共享后保持 1.0.0 语义兼容；不得因迁移破坏输入映射/转移条件。 | `WorkflowExpressionEvaluator` 继续引用同一内核（R2-W1 兼容测试）。 | 低风险但必须回归。 |

## 3. 建议接口面（R1 冻结，R2 实现）

| 逻辑接口 | 责任方 | 输入/输出（概念） | 对应现有真实接口/类型 |
|---|---|---|---|
| `IComputationExpressionParser` / `IComputationEngine` | 共享内核（由 Operation.Domain/Rules 提升） | AST JSON → 类型检查/求值 → 类型化值/错误 | `RuleExpressionParser`、`RuleTypeChecker`、`RuleEvaluator`、`RuleValue`、`RuleEvaluationBudget` |
| `IFunctionRegistry` | 共享内核 | 函数元数据查询/版本化校验 | `RuleFunctions`（现状硬编码） |
| `IComputedFieldCatalog` | Definition/D2（发布快照读取） | 实体+定义版本 → 计算字段定义、依赖图、模式、`expression_version` | 现无；可扩展 `ResolvedEntityDefinition`/`QueryFieldCatalog` |
| `IComputationDependencyResolver` | Definition/D2 | 定义 → 依赖图、拓扑序、环/预算诊断 | 现无；`BepTopologicalSorter` 仅节点图参考 |
| `IComputationAuthorizationService` | A3 | 计算字段 + 用途 + 主体/部门/策略 → 允许/拒绝/最严脱敏/依赖闭包摘要 | 现无；复用 `IAuthorizationPdp`、`FieldPolicyRule`、`IFieldMasker` |
| `IRecalculationService` | D2/D3（stored，首版暂拒） | `RecalculationRequest` → `RecalculationStatus` | 现无 |
| 查询执行点 | BQM | 已授权投影 → `ShapeFields` 阶段计算/裁剪/错误映射 | `QueryValidator`、`QueryRuntime.ShapeFields`、`QueryErrorCodes` |
| 写执行点 | Operation/BEP | 事务内表达式计算/字段权限传播/输出投影 | `OperationRuntime`、`BepRuntime`、`RecordAuthorizationEvaluator`、`OperationReplayOutputProjector` |

## 4. 依赖方向图

```text
D1 契约（ComputedFieldDefinition / AST / Function Registry / DependencyGraph / Computation* / Recalculation*）
        │
        ├──► Definition（D2）：字段校验 + 依赖图/环/预算 + 发布快照固化（版本/引擎版本）
        │            │
        │            ├──► A3：依赖闭包权限传播服务（read ∩ compute、脱敏、用途复核）
        │            │            │
        │            │            ├──► BQM：display 计算投影 / query 计划（首版暂拒）
        │            │            │            │
        │            │            │            └──► REM-004 导出（export + 依赖闭包 + 脱敏）
        │            │            │            └──► REM-005/D5 UI（仅渲染服务端结果）
        │            │            ├──► Operation/BEP（D3）：business 事务计算（需修复字段授权旁路）
        │            │            └──► stored 重算（首版暂拒；D2/D3 + 迁移）
        │            └──► REM-003 发布/供给（快照版本绑定、不可变）
        └──► 共享计算内核（由 Operation.Domain/Rules 提升，唯一实现；Operation/BEP/Workflow/Query/Definition 共用）
```

## 5. 与其他 REM 工作包接口面

| 工作包 | 共享接口/数据 | 边界约定 | 冲突风险 |
|---|---|---|---|
| REM-003 发布 | 定义发布快照 Schema（计算字段定义/依赖图/版本）、不可变触发器、发布失败回滚 | REM-003 管发布状态机与快照不可变；REM-001 管快照内计算字段内容与校验 | 若双方各自扩展发布快照 Schema 可能冲突；需由 D1 统一 Schema 版本与字段归属 |
| REM-004 导出 | A3 权限决策（`export` + 依赖闭包）、BQM 结果整形（计算值）、错误码、审计字段集合 | REM-001 提供计算与依赖传播；REM-004 只消费，不实现表达式/权限旁路；导出必须复用 BQM 执行前校验 | REM-004 若自建“先导出后过滤”或自行计算将重复/绕过；需在 REM-004 计划引用本协议 |
| REM-005 UI 适配器 | 计算字段元数据（D1）、BQM 响应计算值、错误/不可用状态 | 前端只展示服务端结果；不实现求值/依赖判断 | 前端若为 display 自算将违反 D-ADR-003 并产生双语义 |
| 其他 REM（若有发布/权限/查询相关） | `FieldUsageCompute` 执行点、错误码常量、`IsDerived` 行为变化 | 计算字段放行后 `QUERY_DERIVED_FIELD_UNSUPPORTED` 仅用于未支持模式/未批准字段；不得保留“永久拒绝”假设 | 依赖旧 422 行为的测试/文档需同步更新（D6 回归） |

## 6. 重复实现风险矩阵（重点提示主控）

| 能力 | 现有真实实现 | 可能重复实现的位置 | 约束 |
|---|---|---|---|
| 表达式 AST/解析/求值/类型检查 | `Operation.Domain/Rules/*`（被 Operation/BEP/Workflow 使用） | Query（display/query）、Definition（校验）、D3 运行时 | 必须提升/复用同一内核（R2-W1）；禁止复制（GAP-CF-003） |
| 函数白名单/元数据 | `RuleFunctions`/`RuleOperators`/`RuleContextFields` + `expression.schema.json` | 新增函数时各自 `switch`、Schema 手写枚举 | Registry 为唯一事实来源（R2-W2） |
| 依赖图/环检测 | 仅 BEP 节点图 `BepTopologicalSorter` | Definition 校验、Query 运行时、stored 重算 | 字段依赖图必须在 Definition 发布期构建并快照；不得在 Query/运行时各建一套 |
| 权限传播 | A3 `IAuthorizationPdp` + `FieldPolicyRule.Usages` | BQM `EnsureFieldUsage`、Operation `EvaluateFieldPolicies`、BEP 无 | 依赖闭包传播统一由 A3 服务提供（R2-W4）；BQM/Operation 只调用，不各自拼装传播规则 |
| 计算错误语义 | `OperationException`/`QueryException`/`BusinessDataException` | 新模块各自定义错误码/消息 | R1-5 冻结跨模块语义与稳定错误码；消息模板不含值 |
| 结果整形/脱敏 | `QueryRuntime.ShapeFields` + `IFieldMasker`、`OperationReplayOutputProjector` | 导出/display 新路径 | 复用现有整形/脱敏；计算值按最严依赖脱敏传播 |

## 7. 上游阻塞传递

- `BLOCKED: CONTRACT_UNDEFINED`（D1 契约未冻结）→ 阻塞 Definition 校验/发布、BQM display、Operation business、stored 协议。
- `BLOCKED: SECURITY_BOUNDARY_UNCLEAR`（D0 已登记；Operation/BEP 字段授权旁路）→ 阻塞 business 计算字段开放。
- `BLOCKED: DEPENDENCY_UNAVAILABLE`（共享内核归属未裁决）→ 阻塞任何跨模块计算实现（不得先建第二套）。
- 对 REM-004：REM-001 的 `compute`/依赖传播未落地前，导出必须继续按现有 422/裁剪语义拒绝派生字段；落地后需回归导出依赖闭包测试（REM-004 `GAP-EX-007`）。
