# PCR-004 实施计划：BQM 查询授权与 C 层 UI 契约整改

状态：Gate R0 已批准（按批准范围与设计决策实施，不另起体系）。

## 1. 任务理解与范围

依据 `docs/chatgpt-audit-phase-d/09-PhaseD重建前置条件整改任务书.md` 第六章（6.1–6.7）、
`10-Agent专属整改执行指令.md` Agent BQM-C、`docs/phase-d-rebuild/protocol-changes/PCR-004-c-ui-and-field-registry.md`
与 `PCR-001-authorization-and-query.md`，以及审核问题 P1-005（计算字段权限传播）与 P1-007（C 层 UI Runtime 复用）：

- **BQM（后端 Query 模块）**：确保查询入口（列表/关联/聚合/分页）不能绕过 A3 记录范围、字段策略与 PCR-001 字段用途；
  聚合不支持关联/派生字段时显式拒绝而非静默忽略；修复隐式投影绕过 `usages` 白名单的泄漏；
  定义并测试“不泄露受限记录/字段存在性与数据”的错误语义；计算字段与导出给出正式契约（基线无执行点，不伪造）。
- **C 层（前端 ui-runtime / designer）**：以 `ui-runtime/page-host/compile.ts#compileRuntimePlan` 为唯一权威
  UiDefinition→RenderPlan 编译器；`designer/workbench/compile.ts#compileToRenderPlan` 改为薄适配层；
  预览测试数据注入改为在克隆 UiDefinition 上注入后走同一编译器；补充预览/生产 RenderPlan 一致性测试（PC/Mobile）；
  交付 BusinessModuleDefinition → View Model → UiDefinition → RenderPlan → C 层 UI Runtime 映射契约文档。

工程边界：仅修改 `src/backend/Modules/Query/**`、`tests/Query.*Tests/**`、`src/frontend/src/designer/**`、
`src/frontend/src/ui-runtime/**` 与新增前端测试；不修改 Authorization/Operation/Definition/BusinessData/Workflow
内部实现；不新增迁移；不修改受保护文档目录；不 git commit/切分支/push。

## 2. 现有实现调查

### 2.1 BQM（后端）

- 入口：`Platform.Api/Endpoints/QueryEndpoints.cs`（`POST /query` 与 `/query/aggregate`），均要求业务主体认证；
  `QueryRuntime` 串联 JSON Schema 校验 → `QueryValidator.ValidateAndAuthorizeAsync` → `QuerySqlCompiler` /
  `AggregateSqlCompiler` → `PostgresQueryExecutor` → `ApplyListFieldSecurity`。
- 授权：`QueryValidator` 对根实体和每个关联实体分别调用 `IAuthorizationPdp.EvaluateAsync`（`read`，聚合时
  `RequireAggregate`），关联计划保存 `AuthorizedScope`、`FieldPolicies`、`TargetFields`；SQL 编译器在
  project 的 `LEFT JOIN ... ON` 与 exists 子查询的 `WHERE` 中内联 `AuthorizedScope` 与关联 filter；嵌套关联递归。
- 字段用途（PCR-001）：`QueryValidator` 在 projection/group_by 校验 `read`、filter 校验 `filter`、sort 校验 `sort`、
  aggregates 校验 `aggregate`；`AggregateSqlCompiler` / `AggregateFilterSqlCompiler` 复用 `AggregateFieldSql.EnsureFieldUsage`。
- 字段输出：`QueryRuntime.ShapeFields` 按 projection 裁剪并应用 Hidden/WriteOnly 丢弃与 Masked 脱敏；
  空 projection 时遍历原始 data。
- 聚合：`AggregateSqlCompiler` 根 scope 位于 WHERE 首位；`AllowAggregate` 由 `AuthorizeAsync` 校验。

**发现的缺口：**

1. **隐式投影绕过 `usages`**：`ShapeFields` 空 projection 分支只按 `Level` 过滤，未检查 `usages` 是否含 `read`；
   Level=Read 但 `usages=["filter"]` 的字段会随整行返回（根实体与关联实体均受影响）。显式 projection 分支同样缺少
   第二道 read 用途防线。
2. **聚合静默忽略关联**：`QueryValidator` 会校验并授权聚合请求中的 `relationships`，但 `AggregateSqlCompiler` 不编译任何
   关联条件——关联 filter/范围被静默忽略，违反“不支持必须显式拒绝”。现有单测
   `Validate_MoneySumWithRelationshipFilter_DoesNotLockRootCurrency` 断言了该旧行为，需更新并说明。
3. **派生/计算字段静默按普通字段处理**：`QueryFieldCatalog` 将所有声明字段（含 `extensions` 中的计算声明）当作存储字段，
   SQL 读取 `data ->> field` 得到 null，无显式拒绝；基线无计算字段引擎。
4. **导出**：无导出端点（`export` 用途常量已存在，无执行点）。

### 2.2 C 层（前端）

- 权威编译器：`ui-runtime/page-host/compile.ts#compileRuntimePlan`（schema 校验、interaction 解析、组件 Registry
  解析与 ABI 校验、props 校验、bindings 解析、RenderPlan 校验），`RuntimePageHost.vue` 调用它，随后
  `resolveResponsivePlanDetailed` 做响应式解析。
- 设计器编译器：`designer/workbench/compile.ts#compileToRenderPlan` 独立实现了一套组件解析/绑定构造/RenderPlan 组装，
  仅调用 `validateDesignerDocument` 做 schema/组件/props 校验；不调用 interaction 解析器，也不走权威编译器。
- 预览：`designer/preview/plan.ts#createPreviewPlan` 调用 `compileToRenderPlan` 后，在 **编译结果** `root_layout`
  上注入 `data.data_list` 的 `rows` 测试数据（测试数据不参与编译校验）；`PreviewPanel.vue` 使用 `createPreviewPlan`
  + `resolvePreviewPlan`。
- 响应式：预览与生产均复用 `resolveResponsivePlanDetailed`（PC 1280 / Mobile 375）。

**发现的缺口：**

1. 两套编译器：组件解析（含 ABI/自定义 resolver/package_hash 回退）、bindings 构造、RenderPlan 组装重复实现；
   预览/生产对同一文档的 RenderPlan 可能漂移（例如设计器编译器未执行 interaction 解析）。
2. 预览测试数据在编译后注入，注入内容未经权威编译器的 props/RenderPlan 校验。

## 3. 修改文件列表

### 3.1 BQM 源码

- `src/backend/Modules/Query/Query.Contracts/QueryErrorCodes.cs`
  - 新增 `QueryDerivedFieldUnsupported = "QUERY_DERIVED_FIELD_UNSUPPORTED"`（422）。
- `src/backend/Modules/Query/Query.Application/Abstractions/QueryAbstractions.cs`
  - `QueryFieldMetadata` 增加可选 `bool IsDerived = false`（向后兼容）。
- `src/backend/Modules/Query/Query.Application/Validation/QueryFieldCatalog.cs`
  - 识别实体字段声明中的计算/派生元数据（`type` 为 computed/formula/derived，或字段/`extensions` 中
    `is_computed`/`computed`/`formula`/`expression` 声明），标记 `IsDerived=true`；不生成其 currency 维度。
- `src/backend/Modules/Query/Query.Application/Validation/QueryValidator.cs`
  - 聚合请求携带 `relationships` 时在聚合校验前显式抛 422 `QUERY_AGGREGATE_INVALID`；
  - `EnsureFieldExists` 命中派生字段时抛 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`（projection/filter/sort/group_by/
    aggregates 及关联实体统一生效）。
- `src/backend/Modules/Query/Query.Application/Services/QueryRuntime.cs`
  - 统一 `IsFieldReadAllowed`：Level 非 Hidden/WriteOnly 且（`usages==null` 或包含 `read`）；
  - 显式/隐式投影均按该规则裁剪（隐式投影根实体与关联实体生效），派生字段永不返回；Masked 脱敏保持不变。

### 3.2 BQM 测试

- `tests/Query.IntegrationTests/Security/QueryAuthorizationRemediationTests.cs`（新增，真实 PostgreSQL）：
  - 关联实体字段策略拒绝（projection/filter 命中 Hidden 或 `usages` 缺 read/filter）→ 403 且无数据；
  - 关联实体记录范围：跨部门/跨用户关联行 project 与 exists 两种 mode 均不可见；
  - 嵌套关联（两层，project 下 exists）：目标范围与字段策略生效；
  - 聚合：不可聚合字段（`usages` 缺 aggregate）/越权分组被拒；根记录范围生效；聚合携带 relationships 显式 422；
  - 游标翻页不绕过范围/字段用途授权；跨主体游标被拒；
  - 错误语义：受限字段/记录与不存在场景不泄露存在性/数据（响应不含受限值/记录内容）；
  - 隐式投影不返回 `usages` 缺 `read` 的字段（根实体与关联实体）。
- `tests/Query.UnitTests/Validation/QueryValidatorAggregateTests.cs`
  - 更新 `Validate_MoneySumWithRelationshipFilter_DoesNotLockRootCurrency` → 断言 422 `QUERY_AGGREGATE_INVALID`
    （原行为静默忽略关联，已按安全整改显式拒绝）；新增派生字段显式拒绝单测。
- `tests/Query.UnitTests/Validation/QueryFieldUsageValidatorTests.cs`（或新增类）
  - 关联实体 `usages` 缺 read 的 projection 拒绝；聚合带关联拒绝；派生字段拒绝。

### 3.3 C 层源码

- `src/frontend/src/designer/workbench/compile.ts`
  - 删除独立组件解析/绑定构造/RenderPlan 组装实现；`compileToRenderPlan` 改为薄适配层：
    调用 `compileRuntimePlan`（权威编译），仅将 `Diagnostic` 映射为 `DesignerDiagnostic`；
    保留 `resolver`/`maxDepth` 设计器选项时附加 `validateDesignerDocument`（`designQuality:false`）做引用/深度校验，
    不参与 RenderPlan 组装。
- `src/frontend/src/designer/preview/plan.ts`
  - 克隆 UiDefinition → 在活动视图布局上注入预览测试数据 → 调用 `compileToRenderPlan`（委托权威编译器）；
    新增显式选项 `injectTestData?: boolean`（默认 true，`false` 时禁用注入用于一致性验证）；
    不再在编译后的 plan 上二次注入。
- `src/frontend/src/ui-runtime/page-host/compile.ts`
  - 保持唯一权威编译器；如有必要仅做最小文档/类型补充（不改变既有行为）。

### 3.4 C 层测试

- `tests/c8-preview-runtime-consistency.test.ts`（新增，vitest）：
  - 同一含组件/绑定/交互/条件显示/响应式的 UiDefinition，`createPreviewPlan` 与 `compileRuntimePlan`
    产出 deep-equal RenderPlan；经 `resolvePreviewPlan` 与 `resolveResponsivePlanDetailed` 在 PC(1280)/Mobile(375)
    解析后仍 deep-equal；
  - `PreviewPanel` 与 `RuntimePageHost` 挂载后 PC/Mobile 的 `getPlan()` deep-equal；
  - 预览测试数据仅注入克隆文档、不修改原文档，且注入后的 plan 通过权威编译器校验；
  - 未知组件/未知 ABI/props 非法仍由权威编译器拒绝。
- 保留既有 c1/c4/c5/c7 测试并确保全量通过（不删除/弱化）。

## 4. 契约与交付文档

`docs/remediation/PCR-004/` 8 份：IMPLEMENTATION-PLAN.md、BQM-AUTHORIZATION-ASSESSMENT.md、
QUERY-USAGE-AUTHORIZATION.md（含 compute 依赖传播与 export 正式契约、基线无执行点声明）、
UI-DEFINITION-INTEGRATION.md（BusinessModuleDefinition→View Model→UiDefinition 映射与 D 层待建说明）、
RENDERING-PIPELINE.md（唯一权威编译器/预览适配/响应式共享）、PC-MOBILE-LAYOUT.md、
TEST-REPORT.md（真实命令与输出）、ACCEPTANCE-REPORT.md（逐条对照 6.7）。

## 5. 验证计划

- 后端：`dotnet build LowCodePlatform.sln -v q --nologo`（0 错误 0 警告）；
  `dotnet test tests/Query.UnitTests --no-build`；`dotnet test tests/Query.IntegrationTests --no-build --filter`
  新增类 + `SalesScenarioAcceptanceTests`、`QueryFieldUsageAuthorizationTests`、`QueryApiTests`、`QuerySecurityAcceptanceTests`、
  `QueryGuardrailsAcceptanceTests` 等关键回归类。
- 前端（`src/frontend`）：`npm run typecheck`、`npm run lint`、`npm test`、`npm run build` 全部通过。
