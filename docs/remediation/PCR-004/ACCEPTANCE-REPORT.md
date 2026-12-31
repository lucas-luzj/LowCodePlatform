# PCR-004 验收报告（对照任务书 6.7）

## 1. 6.7 验收标准逐条对照

| # | 验收标准 | 状态 | 证据 / 说明 |
|---|---|---|---|
| 1 | BQM 查询授权完整 | **已满足** | 根/关联（project+exists、嵌套）逐实体 PDP；记录范围内联 SQL（含聚合根 scope）；字段可读/用途（read/filter/sort/aggregate）在 validator 与 SQL/运行时双道校验；隐式投影 `usages` 绕过已修复；聚合携带 relationships 显式 422；游标复用同一编译路径并绑定主体上下文。真实 PG 测试 `QueryAuthorizationRemediationTests` 7 项 + 回归 40 项全通过；`Query.UnitTests` 233 项全通过。 |
| 2 | 计算字段不能泄露受限数据 | **部分满足（契约定稿 + 显式拒绝；基线无计算引擎）** | 基线 Definition 字段 Schema 无 computed 类型、BQM 无计算表达式引擎/依赖图；本次不伪造引擎。已实现防御性显式拒绝：派生字段声明在任意查询位置返回 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`，隐式投影永不返回派生字段（单测覆盖）。完整 `compute` 依赖传播、无环、多层/聚合/导出复核契约已在 `QUERY-USAGE-AUTHORIZATION.md` §3 定稿，执行点待 D 层实现。 |
| 3 | 关联查询不能绕过记录权限 | **已满足** | `QuerySqlCompiler` 在 project 的 LEFT JOIN ON 与 exists 子查询 WHERE 内联目标 `AuthorizedScope`/filter，嵌套递归；`QueryRuntime` 按目标 `FieldPolicies` 裁剪/脱敏。真实 PG 覆盖：project 跨用户关联行为 null、exists 跨用户父行被排除、两层嵌套越权目标被排除、关联 Hidden/usage 拒绝 403 且无数据。 |
| 4 | 模块定义可映射为统一 UiDefinition | **部分满足（契约定稿；基线无 BusinessModuleDefinition 层）** | 基线仓库无 BusinessModule 模块定义层/适配器（D 层已回滚）。本次交付 `UI-DEFINITION-INTEGRATION.md` 的完整映射契约（列表/搜索/表单/详情/组件属性/数据绑定/事件与动作/条件显示/字段权限状态/PC-Mobile）并明确 D5 必须复用 C 层编译管线与 RenderPlanRenderer；未伪造模块定义生成器。 |
| 5 | 设计器与生产 Runtime 使用统一渲染管线 | **已满足** | `compileRuntimePlan` 为唯一权威编译器；`compileToRenderPlan` 删除独立实现改为薄适配层；预览在克隆 UiDefinition 注入测试数据后走同一编译链；`PreviewPanel`/`RuntimePageHost` 共用 `RenderPlanRenderer`、Registry、InteractionRuntime、`resolveResponsivePlanDetailed`。`c8-preview-runtime-consistency.test.ts` 证明预览与生产 RenderPlan deep-equal。 |
| 6 | PC / Mobile 均通过测试 | **已满足** | 1280(PC/xl/desktop) 与 375(Mobile/sm/mobile) 视口经同一响应式解析；预览/生产编译与挂载后 `getPlan()` 在 PC/Mobile 均 deep-equal；既有 c5 响应式/预览测试 + 新增 c8 测试通过。前端 37 文件 337 测试、typecheck/lint/build 全通过。 |

## 2. 任务书 6.5 测试清单对照

### BQM
| 测试项 | 状态 | 说明 |
|---|---|---|
| 记录级授权 | 已满足 | 根 scope（列表/聚合/游标）、关联 scope（project/exists/嵌套），真实 PG。 |
| 字段用途授权 | 已满足 | projection/filter/sort/group_by/aggregates 及关联实体；隐式投影裁剪；真实 PG + 单测。 |
| 关联查询授权 | 已满足 | 跨用户/跨部门 project 与 exists、嵌套两层、关联字段策略；真实 PG。 |
| 计算字段权限 | 部分满足 | 契约定稿（`QUERY-USAGE-AUTHORIZATION.md` §3）+ 显式拒绝/裁剪单测；基线无计算引擎，无端到端计算字段测试。 |
| 聚合权限 | 已满足 | `AllowAggregate`/`AUTH_AGGREGATE_FORBIDDEN`、根 scope、字段用途、不可聚合/越权分组、relationships 显式 422；真实 PG。 |
| 导出权限 | 未覆盖（基线无端点） | `export` 契约与字段脱敏规则在 `QUERY-USAGE-AUTHORIZATION.md` §4 定稿；基线无导出 API，不伪造。 |
| 越权查询负向测试 | 已满足 | 受限字段/记录、跨主体游标、聚合越权、错误语义不泄露存在性/数据；真实 PG。 |

### C 层
| 测试项 | 状态 | 说明 |
|---|---|---|
| 模块定义成功生成 UiDefinition | 部分满足（契约定稿） | 基线无 BusinessModuleDefinition 层；映射契约已交付，D5 实现适配器。 |
| UiDefinition 成功生成 RenderPlan | 已满足 | 权威编译器 + 既有 c1/c4/c5/c7 测试 + 新增 c8。 |
| RenderPlan 能由正式 Runtime 渲染 | 已满足 | `RuntimePageHost` + `RenderPlanRenderer`；c7/c8 挂载测试。 |
| 设计器预览和生产渲染结果一致 | 已满足 | c8 预览/生产 RenderPlan deep-equal（编译、响应式、挂载 PC/Mobile）。 |
| PC / Mobile 布局均可运行 | 已满足 | c5/c8；1280/375 断点与降级。 |
| 组件属性和数据绑定校验正确 | 已满足 | 权威编译器 props/Registry/ABI/绑定/交互校验；c1/c4/c7/c8。 |
| 无第二套模块渲染器 | 已满足（C 层） | 删除设计器独立编译实现；预览与生产共用权威编译器与渲染器；D5 约束写入 `UI-DEFINITION-INTEGRATION.md` §4。 |

## 3. 交付物

`docs/remediation/PCR-004/`：`IMPLEMENTATION-PLAN.md`、`BQM-AUTHORIZATION-ASSESSMENT.md`、
`QUERY-USAGE-AUTHORIZATION.md`、`UI-DEFINITION-INTEGRATION.md`、`RENDERING-PIPELINE.md`、`PC-MOBILE-LAYOUT.md`、
`TEST-REPORT.md`、`ACCEPTANCE-REPORT.md`（8 份）。

## 4. 未完成/风险/需主控裁决

1. **计算字段引擎与权限传播执行点**：基线无计算字段元数据/表达式引擎/依赖图；本次交付契约与显式拒绝，执行点归属 D 层
   （或独立工作包），需在 D 层实现依赖图无环校验、`compute` 传播与展示/筛选/排序/聚合/导出复核及真实 PG 测试。
2. **导出端点**：基线无导出 API；`export` 用途与脱敏契约已定稿，后续端点必须复用该契约。
3. **BusinessModuleDefinition → UiDefinition 适配器**：基线无模块定义层；D5 必须按 `UI-DEFINITION-INTEGRATION.md`
   实现唯一适配器并复用 C 层编译/渲染管线，禁止新建第二套渲染器。
4. **字段目录存在性**：已发布 Schema 的字段名对调用方可枚举（400 vs 403）；如需隐藏字段目录存在性，应在 Definition/A3
   元数据发布面统一处理，不在 Query 内私建策略。
