# REM-005 缺口分析

> 依据 `CURRENT-STATE.md` 的源码证据。编号 `GAP-UI-xx`。责任层指 D0 工程边界（`docs/phase-d-rebuild/D0-ENGINEERING-BOUNDARIES.md`）：C = 平台 UI 契约/编译/运行时；D2 = 模块/页面视图定义（设计器/适配器）；D3 = 业务动作与写入；D5 = 前端模块工作台/适配器/预览集成；D1 = 模块定义契约。阻塞 Phase D 指是否阻止 D5 进入编码或验收。

## 1. 能力清单对照（任务书 9.4）

| # | 能力 | 现状 | 已有证据 | 主要缺口 | 判定 |
|---|---|---|---|---|---|
| 1 | 列表 List | C2 `ListRenderer` 完整（BQM 分页/排序/筛选/列格式/行操作/卡片）；但经 `data_source.parameters` JSON 字符串适配，非 Schema 强类型；RenderPlan 路径仅 `data.data_list` 只读投影 | `ui-runtime/list/*`；`data-view-adapters.ts:292-750`；`c2-list.test.ts`；`c7-data-bindings.test.ts:297` | 参数约定隐式、无 Schema 校验；RenderPlan 绑定不传 filters/context；`data.data_list` 与 `ListRenderer` 能力不等价；预览不渲染数据视图 | **部分满足** |
| 2 | 表单 Form | C2 `FormRenderer` 完整（控件推导/校验/分组/子表/422/409/Operation 提交）；宿主无交互时拒绝提交 | `ui-runtime/form/*`；`RuntimePageHost.vue:784-833`；`c2-form.test.ts` | 表单元数据靠参数 JSON；RenderPlan 路径无表单模型（`core.input` 无值绑定/提交聚合）；`FormRenderer` 默认 `RecordFormDataSource` 直写回落；`visible_when` 为 C2 私有规则，非 `ConditionRef` | **部分满足** |
| 3 | 详情 Detail | C2 `DetailView`（只读字段/分组/关联/权限隐藏）；BQM 单条查询 | `ui-runtime/detail/*`；`data-view-adapters.ts:986-1170`；`c2-detail.test.ts` | 同上：参数 JSON 约定；RenderPlan 路径 `data.field_display` 不接绑定数据；无详情 Schema 语义 | **部分满足** |
| 4 | 主从表 Master-Detail | 表单 `children`（子表增删/校验/提交 `children` payload）；详情 `relationships`（project/exists）；列表 `relationships` | `form/types.ts:63-75`；`form-controller.ts:133+`；`detail/detail-definition.ts:255-330`；`c2-form.test.ts:312-399` | 仅数据视图路径；RenderPlan 路径无主从语义；`UiDefinition` 无主从契约；主从原子写依赖 PCR-002/003 Operation（后端已交付，D3 契约需绑定）；无 UiDefinition 级主从 E2E | **部分满足** |
| 5 | PC / Mobile 双布局 | `responsive` 覆盖（sm/md/lg/xl，hidden/props）、移动端基础降级、PC 1280/Mobile 375、`resolveResponsivePlanDetailed` 单实现 | `responsive/*`；`PC-MOBILE-LAYOUT.md`；`c5-responsive.test.ts`；`c8-preview-runtime-consistency.test.ts` | 只作用于 RenderPlan 布局树；**数据视图（List/Form/Detail）不受断点覆盖/降级**（Form/Detail 无移动端适配）；`hidden` 不保留节点，`visible_when` 不参与；复杂移动端交互（抽屉/底部操作栏/分步表单）无设计 | **部分满足（不可用卡片降级冒充完整 Mobile）** |
| 6 | 组件属性 | Manifest `props_schema` 强类型校验（未知属性拒绝）、ABI 1.0、17 个内置组件 | `component-registry/*`；`props-validator.ts`；`c1-registry.test.ts`；`c8-component-extension-boundary.test.ts` | 无页面/模块级属性扩展；无 form/detail/master-detail 专用组件；组件 props 不能声明数据绑定/权限语义；内置组件清单固定，扩展需改代码并发布版本 | **部分满足** |
| 7 | 数据绑定 | `DataBinding`（bqm_query/readonly_resource + parameters/pagination/sort/selection）、`buildBindings`、BQM 加载、错误映射 | `compile.ts:136-166`；`bindings.ts`；`RuntimePageHost.vue:366-452`；`c7-page-host.test.ts:388`；`c7-data-bindings.test.ts` | `readonly_resource` 无加载实现；context 参数运行时未解析（`literalParameters` 仅 literal；`resolveListBindingRequest` 仅 entity_id）；filters/selection 不进入 RenderPlan 加载；绑定数据只投影 `data.data_list`；无写回/刷新局部性 | **部分满足** |
| 8 | 动作绑定 | `InteractionDefinition.command` → `OperationApiAdapter`（幂等/If-Match/超时/reconcile/结果处理）；宿主 click/row_action/submit 接线 | `interaction-runtime/*`；`RuntimePageHost.vue:324-346, 551-628, 784-872`；`c3-interaction-runtime.test.ts` | 仅 click/row_action/submit 触发在宿主接线；无确认弹窗（`confirm` 未接入宿主）；`change/blur/load` 等触发未接线；`permission_requirements` 不执行（设计如此）；表单提交 input_mapping 自动补充（`withFormInputMapping`）是宿主隐式规则 | **部分满足** |
| 9 | 条件显示 | 交互级受限 AST 可求值；节点 `visible_when`/`display_rules` 校验透传 | `condition.ts:322-347`；`validators.ts:438-455, 1140-1170`；`designer/validation/validate.ts:142-160, 497-498, 658-662` | **节点 `visible_when` 运行时不求值**（`LayoutNodeRenderer` 无读取）；`display_rules` 无消费者；`ConditionRef` 交互缺 resolver 即失败；C2 表单 `visible_when` 是另一套模型；列表行操作 `visible_when` 已解析但 `ListRenderer` 未过滤（`ListRenderer.vue:104`） | **不满足（声明有余、执行不足）** |
| 10 | 权限控制 | 字段权限枚举 hidden/write_only/masked/read/edit；C2 列表/表单/详情展示层过滤；服务端 A3/BQM 兜底 | `entity-types.ts:28-30`；`detail-definition.ts:430-456`；`form-validation.ts:128-131`；`BQM-AUTHORIZATION-ASSESSMENT.md`；`DefaultFieldMasker.cs` | `UiDefinition`/`RenderPlan` 无一等字段权限状态；RenderPlan 组件路径不消费权限；权限靠 `data_source.parameters` 字符串约定；前端展示层 ≠ 安全边界（正确），但缺"服务端返回的字段权限状态如何进入 RenderPlan 组件渲染"的标准通道 | **部分满足** |
| 11 | 组件扩展 | `registerComponentPackage`：builtin 白名单 + verified_package（注入 verifier），external 拒绝；ABI 精确匹配 | `registry.ts:97-313`；`c8-component-extension-boundary.test.ts` | 无默认 verifier/组件包分发；新增内置需改 `builtins.ts`/`manifests.ts` 并改白名单；无版本并存/升级策略；无业务语义组件（表单容器/主从/查询表单） | **部分满足** |
| 12 | 设计器预览 | 与生产共用 `compileRuntimePlan`/`RenderPlanRenderer`/`resolveResponsivePlanDetailed`；克隆注入测试数据 | `workbench/compile.ts:48-77`；`preview/plan.ts`；`PreviewPanel.vue`；`c8-preview-runtime-consistency.test.ts` | **数据视图路径预览不渲染 C2 渲染器**（预览只渲染 RenderPlanRenderer）；只注入 `data.data_list.rows`；无表单/详情/主从预览数据；预览交互仅模拟；后端 `/preview` 为 mock 回显 | **部分满足（RenderPlan 路径一致，数据视图路径分叉）** |
| 13 | 生产运行 | `RuntimePageHost`：加载、编译、响应式、Registry 渲染、绑定、交互、状态/诊断/错误反馈 | `RuntimePageHost.vue`；`c7-page-host.test.ts`；`c7-vertical-flow.test.ts`；`e2e/tests/e2e.spec.ts` | 读取管理端草稿接口（非已发布只读工件）；多视图仅首视图进 RenderPlan；无视图切换/路由；数据视图与 RenderPlan 双分支；确认弹窗缺失 | **部分满足** |
| 14 | 统一适配（BusinessModule → UiDefinition） | **不存在**：基线无 `BusinessModuleDefinition` 与适配器；PCR-004 仅给映射契约文档 | `UI-DEFINITION-INTEGRATION.md` §5；全仓 grep 无 BusinessModule 源码 | 需 D5 新建唯一适配器；需 View Model 契约与 UiDefinition 映射规范；需解决参数 JSON 约定 vs 强类型契约 | **未满足（D5 范围）** |

## 2. 缺口清单

### GAP-UI-01 视图模型缺少强类型契约（列表/表单/详情/主从）
- **描述**：`ViewDefinition` 仅有 `view_id/title/description/data_source/context/layout`，实体/字段/列/筛选/分组/子表/关联/行操作/权限状态均以 `data_source.parameters` 的 JSON 字符串隐式表达，由 `data-view-adapters.ts` 运行期反序列化。
- **证据**：`shared/contracts/types.ts:185-192`；`ui-definition.schema.json` `view` 336-362；`data-view-adapters.ts:164-201, 243-270, 292-1160`；`c7-data-bindings.test.ts:100-140`（`view_kind`/`field_permissions`/`filters` 均为 JSON 字符串参数）。
- **影响**：D 层输出 UiDefinition 时没有可校验的结构；参数拼写错误只到运行期才诊断（且多为 warning/error 混杂）；无法在 Schema/发布期保证视图完整性；预览/生产对参数解释可能分叉；与 D-ADR-005"设计器编辑 D1 领域视图、保存编译为 UiDefinition"的确定性目标不符。
- **责任层**：C（Schema 扩展/PCR）+ D1/D2（View Model 契约）+ D5（适配器）。
- **阻塞 Phase D**：**是（契约层）**。不阻塞 D1 文档起草，但阻塞 D5 对"标准 UiDefinition"的可靠产出与验收。

### GAP-UI-02 双渲染路径：数据视图不走 RenderPlan/RenderPlanRenderer
- **描述**：`RuntimePageHost` 在首个视图被识别为 list/form/detail 时抑制 `RenderPlanRenderer`，改渲染 C2 `ListRenderer/FormRenderer/DetailView`；预览 `PreviewPanel` 永远只渲染 `RenderPlanRenderer`。
- **证据**：`RuntimePageHost.vue:118-143, 1026-1138`；`PreviewPanel.vue:61-84, 305`；`data-view-adapters.ts:164-201, 1173-1223`；`c8-preview-runtime-consistency.test.ts:36-91`（测试文档不触发数据视图）。
- **影响**：违反 D-ADR-005"预览走同一编译/组件解析/渲染"与 PCR-004 §4.2"禁止新建模块专用渲染器"的精神（虽非独立模块运行时，但形成事实上的两套渲染路径）；预览无法验证列表/表单/详情/主从的真实渲染；响应式、权限、绑定、条件在两条路径行为不一致。
- **责任层**：C（运行时统一）+ D5（适配器输出选择）+ D2（设计器预览）。
- **阻塞 Phase D**：**是**。必须在 D5 实现前裁定：D 层视图映射到哪条路径（推荐：全部经 `RenderPlan` + Registry 组件，或明确数据视图为 C 正式组件并在预览同路径渲染），不得让 D 层另建渲染器。

### GAP-UI-03 布局节点 `visible_when` 运行时未求值
- **描述**：`visible_when` 被 Schema 校验、设计器引用校验并透传进 RenderPlan，但 `LayoutNodeRenderer.vue` 不读取；`resolveResponsivePlanDetailed` 只处理 `responsive.hidden`。`presentation.display_rules` 同样无运行时消费者。
- **证据**：`LayoutNodeRenderer.vue`（全文无 `visible_when`/`display_rules`）；`renderer/parse-plan.ts`（无相关逻辑）；`responsive/resolver.ts:120-390`；`validators.ts:438-455, 736-738, 1140-1170`；`c8-preview-runtime-consistency.test.ts:173-176`（仅断言 `visible_when` 被保留，不求值）。
- **影响**：D 层无法实现"按条件显示/隐藏/只读/禁用"的声明式 UI；若 D 层自行在组件 props 中编码条件将违反 D-ADR-005（禁止私有扩展/可执行源码）。
- **责任层**：C（运行时条件求值器/表达式解析供给）+ D1（表达式注册契约）。
- **阻塞 Phase D**：**是（条件显示为 9.4 必选能力）**。

### GAP-UI-04 交互 `ConditionRef` 与 `conditionResolver` 未在宿主注入
- **描述**：`evaluateCondition` 对 `ConditionRef` 要求 `conditionResolver`，否则抛 `CONDITION_UNRESOLVED`；`RuntimePageHost.setupRuntime()` 未提供 resolver。只有内联受限 AST 可执行。
- **证据**：`interaction-runtime/condition.ts:322-347`；`RuntimePageHost.vue:324-346`；`interaction-runtime/runtime.ts:340-357`。
- **影响**：UiDefinition 中按 Schema 声明的 `condition: {expression_id,...}` 交互在生产必然 invalid；D 层动作条件无法使用标准引用。
- **责任层**：C（宿主注入/表达式解析供给）+ D（表达式定义来源）。
- **阻塞 Phase D**：**是（与 GAP-UI-03 同一表达式能力）**。

### GAP-UI-05 字段权限状态无一等契约，RenderPlan 组件路径不消费
- **描述**：`UiDefinition`/`RenderPlan` 无字段权限字段；权限仅通过数据视图参数 `field_permissions`（JSON 字符串）进入 C2 定义；`applyBindingDataToPlan` 不读取权限；`RenderPlanRenderer` 组件（`core.input` 等）只有 `readonly/disabled` props。
- **证据**：`shared/contracts/types.ts`（无字段权限类型）；`data-view-adapters.ts:243-270`；`bindings.ts:50-92`；`data-adapters/entity-types.ts:28-30`；`detail-definition.ts:430-456`；`form-validation.ts:128-131`。
- **影响**：D 层无法以标准契约把"服务端返回的字段权限状态（hidden/readonly/masked/write_only）"映射到 RenderPlan 组件渲染；若在 D 层自行隐藏将把展示层当安全门（违反 D-ADR-005 与 PCR-004 §2.1）。
- **责任层**：C（权限状态投影契约）+ A3（服务端状态输出）+ D5（映射）。
- **阻塞 Phase D**：**是（权限控制为 9.4 必选能力；服务端 A3 已兜底，但前端标准呈现通道缺失）**。

### GAP-UI-06 数据绑定运行时能力不完整
- **描述**：① `readonly_resource` 无内置加载实现；② `context` 参数运行时未解析（`literalParameters` 只取 literal；`resolveListBindingRequest` 只取 `entity_id/query_id/version/pagination/sort`）；③ filters/selection 不进入 RenderPlan 加载请求；④ `applyBindingDataToPlan` 只投影 `data.data_list`，`data.field_display`/表单控件/详情不接数据；⑤ 绑定刷新仅整页/全量 `loadBindings`。
- **证据**：`compile.ts:136-166`；`RuntimePageHost.vue:366-452`；`bindings.ts:50-92`；`data-view-adapters.ts:70-88`；`c7-page-host.test.ts:388-456`。
- **影响**：D 层列表搜索/筛选/详情/表单编辑值加载无法只靠标准 `DataBinding` 完成；`readonly_resource` 绑定声明后无运行效果；参数中的 context 引用（如当前用户/路由参数）失效。
- **责任层**：C（绑定执行与投影）+ D5（适配器按契约使用）。
- **阻塞 Phase D**：**是（数据绑定为 9.4 必选能力）**。

### GAP-UI-07 多视图仅首视图进入 RenderPlan，无视图切换/路由
- **描述**：`compileRuntimePlan` 无 `activeViewId` 时只编译 `views[0]`；`RuntimePageHost` 不传 `activeViewId`，`activeViewId` 仅取 `views[0]`；无视图切换、路由参数驱动视图、视图间导航。
- **证据**：`compile.ts:212-215`；`RuntimePageHost.vue:111-116, 134-143`；`designer/preview/plan.ts:88-93`。
- **影响**：一个业务模块通常包含列表/表单/详情多视图；当前生产无法在一个页面内切换视图（除非拆成多 page 并通过 navigation 跳转，但 `UiDefinition` 视图级路由未实现）。
- **责任层**：C（多视图运行时/路由）+ D2/D5（视图组织策略）。
- **阻塞 Phase D**：**是（模块列表→详情→表单流转必需）**。

### GAP-UI-08 数据视图路径的响应式与移动端能力不完整
- **描述**：`resolveResponsivePlanDetailed` 只作用于 RenderPlan 布局树；数据视图渲染器不受断点覆盖/降级影响。`ListRenderer` 仅按 `viewportWidth` 自切表格/卡片；`FormRenderer`/`DetailView` 无移动端布局设计。
- **证据**：`responsive/resolver.ts:395-439`；`RuntimePageHost.vue:235-243, 1050-1113`；`ListRenderer.vue` `viewportWidth`；`form/FormRenderer.vue`、`detail/DetailView.vue` 无 viewport/responsive 处理；`c5-responsive.test.ts`、`c5-tokens-preview.test.ts` 只覆盖 RenderPlan 组件。
- **影响**：D 层无法以"同一逻辑 View 的断点覆盖"表达 Mobile 表单/详情；若用简单卡片布局冒充完整 Mobile 能力，不满足任务书禁止项。
- **责任层**：C（数据视图移动端契约/组件）+ D5（PC/Mobile 映射）。
- **阻塞 Phase D**：**是（PC/Mobile 为 9.4 必选能力）**。

### GAP-UI-09 组件体系缺少业务语义组件与属性扩展机制
- **描述**：内置仅 11 L1 + 6 L2；无表单容器/字段控件映射（`core.input` 等不携带字段 id/校验规则/权限）、无主从容器、无查询条件区、无详情分组组件；props_schema 固定、未知属性拒绝；新增内置需改源码并更新白名单。
- **证据**：`builtins.ts:28-46`；`l1/manifests.ts:254-266`；`l2/manifests.ts:141-148`；`props-validator.ts:151-152, 291-320`；`registry.ts:68-84, 97-223`。
- **影响**：D 层标准 UiDefinition 若走 RenderPlan 路径，缺少承载列表/表单/详情/主从的组件；若全部走数据视图路径则触发 GAP-UI-02。
- **责任层**：C（组件扩展/新内置组件）+ D1/D2（组件需求契约）。
- **阻塞 Phase D**：**是（需在 GAP-UI-02 裁定后确定组件清单）**。

### GAP-UI-10 生产宿主读取管理端草稿，无已发布 UI 工件/版本绑定
- **描述**：`UiDefinitionEndpoints` 全部在 `/api/v1/management/...` 且 `PlatformAdminPolicy`；无发布端点、无已发布只读端点、无历史版本；`ui.ui_definition` 单行原地递增 revision，status 固定写入 `draft`；`RuntimePageHost` 经 `UiDefinitionApiClient` 读取该管理路径。
- **证据**：`UiDefinitionEndpoints.cs:35-85, 200-251`；`UiDefinitionStore.cs:95-245`；`007_ui_definition.sql`；`shared/api-client/ui-definition-api.ts:185-192`。
- **影响**：普通用户/运行时不能读取已发布 UI 工件；无法做到 D-ADR-005"发布快照绑定 UiDefinition/Registry/ABI 版本、历史不漂移"；与 PCR-002/003 发布一致性契约不对齐；预览/生产无法验证"已发布版本解析"。
- **责任层**：C + Definition/BDM（PCR-004 待批准项）+ D1（发布快照契约）。
- **阻塞 Phase D**：**是（阻塞发布与生产验收）**。

### GAP-UI-11 后端 validate/preview 能力与前端编译链不等价
- **描述**：后端 `UiDefinitionValidator` 只做 JSON Schema + 语义/禁止字段/布局限制校验，不解析组件 Registry/ABI/props、不解析交互动作细节（仅结构引用）、不解析表达式引用；`CompilePreview` 返回 `preview=false/mock=false` 与原始 definition，并附 `UI_PREVIEW_NOT_COMPILED` warning；不产出 RenderPlan。
- **证据**：`UiDefinitionValidator.cs:56-100`；`UiDefinitionStore.cs:218-245`；`UiDefinitionModels.cs` `UiPreviewResult`；`UiDefinitionEndpoints.cs:200-251`。
- **影响**：服务端保存/校验通过的定义仍可能被前端 `compileRuntimePlan` 拒绝（未知组件/非法 props/非法交互）；"服务端预览"不能代表真实渲染；发布前缺少统一权威校验。
- **责任层**：C（服务端校验对齐/正式编译工件）+ D5（发布前以统一编译器校验）。
- **阻塞 Phase D**：**否（可在 D5 用前端编译链兜底），但阻塞发布质量门禁**。

### GAP-UI-12 动作确认、触发类型与结果处理在宿主未完整接线
- **描述**：`FeedbackDefinition.confirm` 仅在 `use-interaction.ts`/`InteractionHost.vue` 实现，`RuntimePageHost` 未使用；宿主仅处理 click/row_action/submit；`change/blur/load/selection_change/key/init` 未接线；`input_mapping` 对表单提交由宿主隐式补全（`withFormInputMapping`）。
- **证据**：`use-interaction.ts:218-244`；`InteractionHost.vue:124`；`RuntimePageHost.vue:551-628, 705-730, 784-872`；全仓 grep `InteractionHost|use-interaction` 仅自身导出。
- **影响**：D 层无法用标准 `feedback.confirm` 实现删除/提交前确认；字段级 change/blur 校验/联动不可用；动作确认只能由 D 层自建 UI（违反统一运行时）。
- **责任层**：C（宿主接线）+ D5（映射）。
- **阻塞 Phase D**：**否（可先仅用 click/submit/row_action），但影响 9.4 动作绑定完整性**。

### GAP-UI-13 数据视图内部条件模型与标准 ConditionRef 不统一
- **描述**：C2 表单 `visible_when` 为 `FormVisibilityRule{field_id, operator, value}`（`form-validation.ts:118-140`），列表行操作 `visible_when` 为 `ConditionRef` 但 `ListRenderer` 未过滤（`ListRenderer.vue:104`），详情无 `visible_when`；与 `UiDefinition` 节点 `visible_when`/`display_rules` 三套并存。
- **证据**：`form/types.ts:43-61`；`form-validation.ts:118-140`；`list/types.ts:40-47`；`ListRenderer.vue:104, 457-495`；`detail/types.ts`。
- **影响**：D 层映射条件显示需同时产出多套格式；语义不一致导致预览/生产/不同视图表现不同。
- **责任层**：C（统一条件模型/求值）+ D5（映射）。
- **阻塞 Phase D**：**否（可先按视图类型映射），但需在协议层收敛**。

### GAP-UI-14 预览仅支持 RenderPlan 路径与有限测试数据注入
- **描述**：`preparePreviewDocument` 只向 `data.data_list` 注入 `props.rows`；无表单初值/详情记录/主从子表/列表行操作数据；预览不渲染数据视图；后端 `/preview` 为 mock。
- **证据**：`preview/plan.ts:49-96`；`PreviewPanel.vue:170-209, 305`；`c8-preview-runtime-consistency.test.ts:248-285`。
- **影响**：D 层模块预览无法验证表单/详情/主从真实布局；只能验证"组件树"，不能证明与生产一致。
- **责任层**：D5（预览集成）+ C（预览同路径能力）。
- **阻塞 Phase D**：**是（与 GAP-UI-02 联动；预览一致性是 D-ADR-005 验收项）**。

### GAP-UI-15 陈旧 BusinessModule 构建产物与基线干净性
- **描述**：`src/backend/Platform.Api/bin/Debug/net10.0/BusinessModule.*.dll/pdb` 存在（2026-12-29），但无对应源码、无 csproj/sln 引用。
- **证据**：`find src/backend -name "*.cs" | grep -i business` 无结果；`grep BusinessModule --include=*.csproj --include=*.sln` 无结果；`ls -la .../BusinessModule.*` 显示 2026-12-29 产物。
- **影响**：可能误导"已有 BusinessModule 层"的判断或被误引用；不影响当前运行（未引用）。
- **责任层**：工程/构建卫生（非 D/C 契约）。
- **阻塞 Phase D**：**否**；建议在 D1 启动前清理构建产物或确认其来源。

### GAP-UI-16 表单默认直写回落风险（C 旧路径）
- **描述**：`FormRenderer` 在未传 `onSubmit` 时回落 `dataSource.create/update`（`RecordFormDataSource`→`RecordApiAdapter`），宿主通过注入 `onSubmit` 规避；但若 D 层/其他宿主直接复用 `FormRenderer` 会绕过 Operation。
- **证据**：`form/form-controller.ts:357-372`；`RuntimePageHost.vue:157-167, 784-833`；`c2-form.test.ts:601-642`（直写测试仍存在）。
- **影响**：D-ADR-005 要求"无 Operation 的 D 表单必须拒绝，不得回落直写"；当前保障仅在宿主一层。
- **责任层**：C（收紧默认直写）+ D5（不得直用默认路径）。
- **阻塞 Phase D**：**否（D5 遵守约束即可），但需 PCR 记录**。

### GAP-UI-17 操作/权限需求声明与执行边界文档化不足
- **描述**：`permission_requirements` 仅声明不执行（符合安全边界）；但 `UiDefinition`/`RenderPlan` 没有"服务端返回权限拒绝/字段脱敏"的结构化状态字段，仅数据适配器 `forbidden` 状态（`bindings.ts`/`RuntimePageHost.loadBindings`）。
- **证据**：`types.ts:318-322`；`parse.ts:789+`；`runtime.ts` 无引用；`c3-interaction-runtime.test.ts:373`；`RuntimePageHost.vue:434-448`。
- **影响**：D 层需要统一的"权限状态→展示"映射规范；当前只能靠错误码/脱敏值约定。
- **责任层**：C（错误/权限状态契约）+ A3/BQM + D5。
- **阻塞 Phase D**：**否（可先用现有 forbidden/错误码），但需协议明确**。

## 3. 阻塞结论

- **阻塞 Phase D（D5 编码/验收）**：GAP-UI-01、02、03/04、05、06、07、08、09、10、14。
- **非阻塞但需协议收敛**：GAP-UI-11、12、13、15、16、17。
- 对应阻塞代码（用于任务状态）：
  - `BLOCKED: CONTRACT_UNDEFINED` —— View Model→UiDefinition 强类型映射契约、字段权限状态契约、发布/已发布读取契约；
  - `BLOCKED: PROTOCOL_CHANGE_REQUIRED` —— 节点条件求值/表达式供给、多视图运行时、数据视图统一到 RenderPlan 或明确 C 正式组件、已发布 UI 工件；
  - `BLOCKED: SECURITY_BOUNDARY_UNCLEAR`（继承 D0/PCR-001）—— 管理面与运行面分离前的授权边界。
