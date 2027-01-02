# R2-4 UI View Adapter / Runtime 源码映射与实施边界

- 日期：2027-01-01
- 目标协议：REM-UI-001/002/003/006（Batch A）
- 约束：REM-UI-004/005 属 Batch B，不得提前启用。

## 1. 当前实现位置

| 能力 | 当前源码 | 现状 |
|---|---|---|
| BusinessModuleViewDefinition Schema | definitions/schemas/remaining/business-module-view-definition.schema.json；src/frontend/src/business-module/view-adapter.ts | 有冻结 Schema 与 vectors；纯 TypeScript adapter 已实现 list 与 create-form，绑定精确 application/module/entity/Operation 快照输入；detail/workspace/query 参数扩展 fail-closed。 |
| 标准 UiDefinition Schema | definitions/schemas/ui/ui-definition.schema.json | 1.0.0；包含 View、Layout、Interaction、Binding。 |
| 前端唯一运行时编译入口 | src/frontend/src/ui-runtime/page-host/compile.ts | compileRuntimePlan 校验 UiDefinition、Registry、Interaction，并生成 RenderPlan。 |
| 组件 Registry | src/frontend/src/ui-runtime/component-registry/*；src/frontend/src/ui-runtime/components/l2/* | `data.business_list`、`form.form`、`detail.detail` 均有 manifest/ABI/Vue 实现；业务列表支持 BQM offset 分页，表单仅提交显式可写字段，详情只读显示。 |
| 前端 RenderPlan Runtime | src/frontend/src/ui-runtime/renderer/RenderPlanRenderer.vue 与 RuntimePageHost.vue | 生产 RuntimePageHost 已删除 ListRenderer/FormRenderer/DetailView 分支，只由 RenderPlanRenderer 渲染；Preview 与 Production 共用 compileRuntimePlan。 |
| 后端 UI 验证 | Platform.Infrastructure.Ui/UiDefinitionValidator.cs | Schema + 语义校验。 |
| 后端 UI 草稿存储 | Platform.Infrastructure.Ui/UiDefinitionStore.cs | PostgreSQL 草稿、revision、content hash。 |
| 后端 Preview API | UiDefinitionStore.CompilePreview | 只负责 Schema/语义验证；已明确返回 preview=false/mock=false + UI_PREVIEW_NOT_COMPILED，不宣称返回 RenderPlan。真正的本地预览在前端 PreviewPanel。 |
| Operation 绑定 | UiDefinitionValidator / Operation 版本 Repository | Schema 可表达 operation_id@operation_version；需证明适配器验证精确 published Operation。 |

## 2. 已确认的阻塞

### 2.1 View Adapter 已实现的范围与剩余边界

`src/frontend/src/business-module/view-adapter.ts` 已实现纯函数 `toBusinessModuleUiDefinition`：输入为冻结 View Definition 与精确 application/module/entity/Operation 发布快照上下文；不访问数据库或网络；同输入确定性输出标准 UiDefinition 1.0.0。当前仅接受 list 与 create-form；Operation id/version/kind、Query code/version 是否存在于精确 publishedQueries 快照、字段归属/重复、module_code 不匹配均 fail-closed。detail/workspace、form 查询/更新、Query 参数映射尚无冻结输入协议，禁止猜测。

### 2.2 Business semantic components 已实现的范围与剩余边界

`data.business_list` / `data.data_list` 共用 DataList；BQM offset 分页通过 ComponentHost → RuntimePageHost → BqmQueryAdapter，retry/page-change 均校验节点与 binding。筛选、动态排序、selection 与 Query 参数映射未在当前冻结 View Schema/Binding ABI 中定义，不实现私有通道。`form.form` 支持 required、readonly/hidden 过滤与显式 submit Interaction；`detail.detail` 支持只读 record projection，但 D5 adapter 在无 record 定位协议时不产出 detail。

所有事件通过 ComponentHost → InteractionHost，不在组件内直接调用 Operation API；RuntimePageHost 不保留旧 ListRenderer/FormRenderer/DetailView 第二条生产路径。

### 2.3 Query 精确版本绑定（R2-DEC-09 已批准）

R2-DEC-09 已批准：Query 引用统一为 query_id + query_version，只能解析不可变 Published Query Snapshot；snapshot 固定 Entity definition version、字段集合、filter/sort/page schema、compiler/runtime semantic version。禁止 latest/Draft fallback 与未声明 parameters。当前 R2 仅开放已冻结 list 查询子集；筛选/排序/聚合/导出等未批准能力仍不开放。Runtime BQM/A3 授权继续独立执行。

### 2.4 Operation 精确版本必须由服务端验证

View actions 包含 operation_id/operation_version。适配器或其受审依赖 resolver 必须验证精确 Operation 版本为 published，并将引用映射为标准 Interaction command；缺版本、草稿、未发布、哈希不一致均拒绝。客户端声明本身不能证明 Operation 存在。

### 2.5 预览与生产编译路径的当前状态

- 前端 `PreviewPanel` → `createPreviewPlan` → `compileToRenderPlan` → `compileRuntimePlan`；生产 `RuntimePageHost` 直接调用同一 `compileRuntimePlan`，两者共用 Component Registry/ABI/Interaction parser/RenderPlan 结构。预览测试数据只在克隆后的 UiDefinition 上注入，不修改原文档；预览交互只模拟，不触发真实业务副作用。
- 后端 `UiDefinitionStore.CompilePreview` 不承担 RenderPlan 编译；已改为诚实的 validation-only 响应 `preview=false/mock=false`，有效定义附加 `UI_PREVIEW_NOT_COMPILED` warning。
- 因此当前不存在“后端 mock 预览 + 前端另一套生产编译”的双编译语义；唯一 View Adapter 的 list/create-form 子集、业务组件与 RuntimePageHost 单 RenderPlan 路径已接通。完整筛选/排序/selection、detail/form query 参数、workspace、ConditionRef exact-version provider 与后端 RenderPlan/发布只读工件仍是独立缺口，不能宣称 R2-4 全部完成。

### 2.6 条件求值与 Display Rules（R2-DEC-10/11 已批准）

`visible_when` 已在 `LayoutNodeRenderer` 中通过统一 `evaluateCondition` 求值；`RuntimePageHost` 与 `PreviewPanel` 均可注入 `conditionResolver`，缺失 resolver/求值失败 fail-closed。`presentation.display_rules` 已由 `compileRuntimePlan` 编入 RenderPlan 并由 RenderPlanRenderer/LayoutNodeRenderer 消费；target 必须在所有 View 中唯一解析为 node id 或 component_id，show/hide 支持任意节点，enable/disable/require/readonly 仅投影到组件 Manifest 声明的 boolean ABI 属性；hide/disable 优先，required/readonly 只收紧，静态 disabled 与 visible_when/responsive hidden 不可被 enable/show 放宽。ConditionRef resolver provider 仍待 DEC-11 exact condition_id@version 实现；缺失/异常按 effect fail-closed。

## 3. 建议实施顺序

1. 定义 View Adapter 输入快照 Contracts：ViewDefinition + exact Entity/Operation/Query snapshots；Query 按 DEC-09 只解析 query_id@version Published Snapshot。
2. 实现纯函数 adapter 与 vectors：list/create-form/detail；Detail/Form 按 DEC-12 显式 locator 与参数映射；字段映射只使用 Entity snapshot 中已发布字段；缺失/歧义/隐藏/未知类型拒绝。workspace 仍保持未启用。
3. 完善 data.business_list 的 BQM 筛选/排序/分页/选择语义；实现 form.form、detail.detail manifests/components；全部统一通过 RenderPlanRenderer 与 InteractionHost。
4. DEC-10 display_rules target/effect/ABI 合并源码已接通，待前端回归；继续按 DEC-11 补齐 ConditionRef exact-version provider，预览/生产调用同一 resolver，且 UI 条件不承担授权。
5. 保持后端 Preview API 为明确的 validation-only 响应；管理预览由前端同一 compileRuntimePlan 编译，后端只负责受权读取/保存/校验定义；响应不得声称返回了不存在的 RenderPlan。
6. REM-UI-006 Published read-only endpoint 只消费已发布 UiDefinition 与其 pinned Query/Operation snapshots；缺失任何精确引用时 fail-closed。
7. 用真实 API + Playwright 验证预览 RenderPlan 与生产 RenderPlan 深度相等；移动/桌面视口均走同一 Plan。

## 4. 不得做的捷径

- 不得把 Query 绑定的 parameters 塞进自定义 JSON 或扩展字段。
- 不得把未发布 Operation 自动替换为 latest。
- 不得用前端权限提示代替 A3/BQM/Operation 服务端授权。
- 不得在组件中直接调用 Record API 或 Operation API。
- 不得让后端返回 Mock=true 并将其展示为有效预览。
- 不得保留旧 ListRenderer/FormRenderer/DetailView 作为第二条生产渲染链。
- 不得提前实现 REM-UI-004/005 的 Batch B 功能。

## 5. 2027-01-01 主线复核补充（实现前置事实）

本节基于当前 `main` 源码复核，优先级高于本文件前文中尚未逐行验证的概括性描述。

### 5.1 RuntimePageHost 仍存在两条生产渲染路径

`src/frontend/src/ui-runtime/page-host/RuntimePageHost.vue` 当前同时执行：

1. `compileRuntimePlan(definition)` 生成 RenderPlan；
2. `adaptPageDataViews(definition)` 再次解析 View；
3. 当 `hasActiveDataView` 为 true 时，模板通过 `v-if="plan && !hasActiveDataView"` 隐藏 `RenderPlanRenderer`；
4. 同一模板随后通过 `adaptedDataViews` 分支分别挂载 `ListRenderer`、`FormRenderer`、`DetailView`。

因此，**当前生产数据视图实际绕过 RenderPlanRenderer**。仅仅新增 View Adapter 或新增 Registry 组件，不会自动让这些组件进入生产渲染链。

### 5.2 Legacy adapter 仍读取私有 JSON 参数

`src/frontend/src/ui-runtime/page-host/data-view-adapters.ts` 通过 `literalParameters(view)` 读取 `data_source.parameters`，并解析 `view_kind`、`fields`、`columns`、`groups`、`children`、`relationships`、`field_permissions` 等私有约定。该路径只能作为历史兼容迁移对象，不能成为 D5 新适配器输出。

### 5.3 RenderPlan 绑定能力与事件能力存在具体缺口

- `page-host/bindings.ts` 的 `applyBindingDataToPlan` 已向 `data.data_list` 与 `data.business_list` 投影 loading/error/rows；尚未覆盖分页元数据、表单初值、详情记录、关联集合和统一状态投影。
- `ComponentHost.vue` 转发 `row-action`，`RuntimePageHost.onComponentEvent` 已通过 `resolveRowActionDispatch` 将事件解析为声明式 `row_action` Interaction，并在 `invokeInteraction` 中先执行 `authorizePageInteract()`，再进入 Interaction Runtime。`data.data_list` 与 `data.business_list` 以组件 ID 白名单限制事件来源，必须提供非空字符串形式的 BQM 记录 ID；未知 action、错误节点、非列表组件、缺少记录 ID，以及一个 action key 匹配多个 Interaction 的歧义情况均 fail-closed。
- 本次复核发现并修复一个映射缺陷：组件 action ID 是 `trigger.event_key`，不应强制等于内部 `interaction_id`。现在优先按显式 `event_key` 匹配；未声明 `event_key` 时才回退到 `interaction_id`。新增测试覆盖两者不同的合法场景，以及 action key 多重匹配时拒绝派发。
- 旧 `ListRenderer` 路径仍有独立 `onListViewRowAction`，其迁移/删除尚未完成。本次进一步修复其直接 Operation 绑定分支：合成 Interaction 显式映射 `selection.primary.id/version` 到 `target_record_id/expected_version`，携带列表实体 ID，并要求自动幂等键；避免只执行动作却丢失记录定位与并发版本上下文。宿主集成测试覆盖先 `page.interact` 授权、再 Operation 请求，以及请求体记录 ID/版本；显式 `interaction_id` 引用失效时不允许回退到 action 自带的直接 Operation，必须 fail-closed。该修复不代表双渲染路径已经消除。

### 5.4 必须先完成的迁移顺序

1. 先为 RenderPlan 组件路径补齐 row_action 宿主事件分发及真实测试，确保仍通过 page.interact 授权检查后才调用 Operation。
2. 将数据绑定加载状态统一投影到 RenderPlan 组件 props；不得让组件自行请求 API。
3. 逐类把 list/form/detail 的数据呈现能力封装为正式 Registry 组件，并为每个组件定义受限 manifest/props_schema/ABI 与组件测试。
4. 将现有 `adaptPageDataViews` 的合法能力迁移到正式组件/标准 UiDefinition 后，删除 `hasActiveDataView` 分流和 ListRenderer/FormRenderer/DetailView 生产挂载分支。
5. 新增 D5 `toUiDefinition` 纯适配器；对未冻结 Query 精确发布解析、字段权限状态通道、主从能力必须 fail-closed，不得以私有 parameters 兜底。
6. 通过 RenderPlan deep-equal、组件事件/Operation HTTP、真实 PostgreSQL 与 Playwright PC/Mobile 纵向验收后，才可更新 R2-4 完成状态。

### 5.5 当前明确禁止的“假完成”

- 仅添加 `data.business_list` 等空壳 Manifest，不算业务组件实现。
- 仅生成 UiDefinition 而生产仍走旧 C2 分支，不算统一渲染。
- 仅让组件事件触发 Operation、却绕过 page.interact 检查，不算动作接入。
- 仅把查询版本号写入 UiDefinition，不证明其指向不可变已发布查询工件。

### 5.6 2027-01-01 条件解析器注入增量

- `RuntimePageHost` 已新增可选 `conditionResolver(condition, context)` 注入端口，并将其传入 `InteractionRuntime`。
- 已新增真实宿主测试覆盖三种结果：解析为 true 时执行精确版本 Operation；解析为 false 时返回 skipped 且不请求 Operation；未注入 resolver 时返回 `CONDITION_UNRESOLVED` 且不请求 Operation。
- 该改动只补齐 C 层依赖注入边界，**不代表 D 层表达式注册/解析服务已经接入生产宿主**。当前仓库尚无可供 `RuntimePageHost` 使用的权威生产 resolver provider；调用方未提供时仍严格 fail-closed。
- 节点/组件 `visible_when` 与 `presentation.display_rules` 已有 RenderPlan 消费实现；ConditionRef exact-version provider 仍缺失，不能把 UI 条件完整链路描述为 REM-UI-002 完成。
- 后续必须由同一 resolver 同时服务交互条件、节点条件和预览；表达式版本缺失/不匹配、未知目标或求值异常均需产生诊断并 fail-closed。条件显示仅影响展示，不构成授权。

### 5.7 RenderPlan 节点 visible_when 消费增量

- `LayoutNodeRenderer` 现对每个布局节点消费 `visible_when`，通过 `RenderPlanRenderer.conditionEvaluator` 接收宿主求值能力。
- `RuntimePageHost` 使用当前受限 `InteractionContext` 调用统一 `evaluateCondition`；ConditionRef 仍由注入的权威 resolver 解析，未配置 resolver 或求值异常时节点不挂载并发出诊断。
- 递归的 stack/grid/flex/component children 均传递同一 evaluator。
- 已增加 renderer 测试覆盖 true/false 显示行为和无 resolver 时 fail-closed。 resolver 异常诊断仅返回稳定错误码和通用消息，不再把底层 exception message 透传到 UI；已有负向测试断言异常细节不泄露（未执行）。
- 本增量已完成布局节点 `visible_when` 与 DEC-10 display_rules target/effect/ABI 投影；ConditionRef exact-version provider 和完整 Preview/Production E2E 仍待实现/验证。

### 5.8 预览与生产共用 ConditionRef 求值入口

- `PreviewPanel` 新增可注入 `conditionResolver` 与 `conditionContext`；节点条件通过与 `RuntimePageHost` 相同的 `evaluateCondition` 执行，不再只透传表达式引用。
- 两侧均不内置表达式定义或默认“真”结果；缺失 resolver、版本不可用或解析异常均由 `evaluateCondition`/渲染器 fail-closed。
- C8 一致性测试增加同一个 resolver 同时注入预览与生产宿主的正反条件断言。
- D 层权威表达式注册来源仍需接入调用方；本次完成的是 C 层统一注入契约，不宣称已实现 D 表达式注册服务。
- DEC-10 已冻结 display_rules target 为 RenderPlan node_id/component_id，effect 为 visible/enabled/required/readonly，冲突取最严格；对应 target 唯一性和组件 ABI 映射已实现。

### 5.9 后端验证响应不再冒充预览（2027-01-01）

- `UiDefinitionStore.CompilePreview` 当前仅执行 Schema/语义验证，不能生成 RenderPlan。此前成功分支返回 `preview=true, mock=true`，容易被调用方误认为已有真实预览。
- 现改为 `preview=false, mock=false`，并在验证成功时附加 `UI_PREVIEW_NOT_COMPILED` warning；验证失败仍返回原有错误诊断。
- 该改动只消除错误能力声明，**不等于真实服务端 RenderPlan 编译已经实现**。R2-4 仍须完成唯一 View Adapter、正式业务组件、预览/生产同源编译与双渲染路径删除后，才能宣称 UI Runtime 闭环。
- 本次代码变更尚未执行测试；进入 R2-5 集中回归。



### 5.10 业务列表组件首个增量（2027-01-01）

- 新增 `data.business_list` 内置 Manifest，props_schema/capabilities/permissions 复用既有 `data.data_list` 合同；组件注册表将其绑定到已实现的 `DataList.vue`，不创建空壳组件或第二套列表实现。
- RenderPlan binding projection 已覆盖 `data.business_list`；PreviewPanel 测试数据注入也覆盖该组件。新业务列表在 `adaptPageDataViews` 中明确绕过旧 `view_id/view_kind/private parameters` 推断，不会被分流到 ListRenderer。 响应式解析在移动端自动降级为 cards，设计器质量检查也应用与 `data.data_list` 相同的表格横向滚动提示。
- row_action dispatch 允许且仅允许两个内置列表组件 `data.data_list` / `data.business_list` 发起；仍须匹配唯一声明式 Interaction，并在宿主授权后调用 Operation。新增 dispatch 与 RuntimePageHost 绑定路径测试。
- 注册表测试已增加白名单解析断言；组件行为仍由既有 DataList 组件测试覆盖。
- 这只是 REM-UI-003 的列表组件基础，不代表 View Adapter、`form.form`、`detail.detail` 或双渲染路径迁移完成；本次未执行测试，进入 R2-5 集中回归。

### 5.11 Business Form / Detail 组件与首个 D5 适配器增量（2027-01-01）

- 新增 `form.form` 与 `detail.detail` 两个内置 L2 Manifest/组件，并通过内置白名单 Registry 注册；组件不自行访问 API。
- RenderPlan binding projection 已覆盖 `form.form` 的 `initial_values` 与 `detail.detail` 的只读 `record`，并统一投影 loading/error/empty 状态；单记录组件必须恰好收到一行，0 行或多行均报 `SINGLE_RECORD_BINDING_REQUIRED`，禁止静默取第一行。
- `form.form` 的 submit 事件由 ComponentHost 传至 RuntimePageHost；宿主必须唯一匹配 `source_node_id` 精确一致的声明式 submit Interaction，注入 form values 与已加载记录 ID/version；Operation input 仅按定义中的显式 `input_mapping` 投影，不自动猜字段或目标记录，再经过 `authorizePageInteract()` 才能调用固定版本 Operation。必填字段在组件端作交互校验，服务端 Operation 仍为最终校验/授权入口。
- 新增 `src/frontend/src/business-module/view-adapter.ts`，按 REM-UI-001 View Definition 1.0.0 的强类型字段生成标准 UiDefinition；适配器校验实体定义版本、字段快照、Operation 精确版本、query 精确版本，并输出 `data.business_list` / create-only `form.form` 标准组件节点；`detail.detail` 已有内置组件/绑定投影，但 D5 不会在缺少 record-id 查询参数映射时产出它。
- create-form adapter 现在要求 `BusinessModuleViewAdapterContext` 携带精确 Operation 版本的 input field snapshot；每个可编辑可见字段必须被该 Operation input schema 接受，readonly/hidden 字段不进入映射。缺少 input schema 或字段不匹配分别返回 `ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE` / `ADAPTER_FORM_INPUT_FIELD_UNSUPPORTED`；新增负向测试，未执行。 同时携带 required input 字段集合；所有 Operation 必填输入必须由可编辑可见字段提供，否则返回 `ADAPTER_FORM_REQUIRED_INPUT_MISSING`。没有可验证的引用或能力时返回结构化诊断，不产出半成品。
- 适配器对当前冻结协议缺口保持 fail-closed：表单仅允许已确认的 create Operation；不接受表单 query（缺少记录定位参数映射），详情暂不产出（缺少 record_id → BQM Query 参数绑定）；workspace、字段权限状态通道也保持拒绝。详情组件可被标准 UiDefinition + 已授权 binding 独立使用，但 D5 当前不能凭空推断记录定位。
- Adapter 拒绝所有字段均 hidden 的视图（`ADAPTER_NO_VISIBLE_FIELDS`），避免生成空列表/表单/详情组件；新增负向测试，未执行。
- Adapter 对缺失/畸形运行上下文与发布快照索引返回 `ADAPTER_CONTEXT_INVALID` 诊断，不把调用方错误转成未处理异常；新增 null context 负向测试，未执行。
- 新增组件绑定与适配器测试，以及 RuntimePageHost 端到端组件提交测试；**本轮没有执行测试**，全部进入 R2-5 集中回归。
- `BusinessForm` 必填校验明确忽略 readonly 字段；补充空值 required readonly 字段不得阻止合法提交的组件测试，未执行。
- 编写本节时 `RuntimePageHost` 的 `hasActiveDataView` 与 ListRenderer/FormRenderer/DetailView 旧分支尚未删除；后续已在 §5.12 收敛为唯一 RenderPlanRenderer 路径。D5 View Adapter 的生产接线仍受 §5.13 的 Published 工件依赖阻塞。

### 5.12 RuntimePageHost 唯一 RenderPlan 渲染链与业务列表分页（2027-01-01）

- `RuntimePageHost.vue` 已删除 `adaptedDataViews` / ListRenderer / FormRenderer / DetailView 的生产模板分支；页面内容现在只由 `RenderPlanRenderer` 渲染。旧 `data-view-adapters.ts` 保留为迁移/测试工具，不再被 RuntimePageHost 调用。
- `RuntimePageHost.loadBindings` 现在统一加载 RenderPlan 的全部 binding；默认 BQM 查询仍由 `BqmQueryAdapter + HttpListDataSource` 处理，注入的 `loadBinding` 可接收当前 page。未配置数据源时组件保持空态，绑定失败投影为组件 error，不走第二渲染器。
- `data.business_list`/`data.data_list` 增加受控 BQM 分页：DataList 发出 `page-change`，宿主校验事件节点与 offset BQM binding 后更新页码并重新加载；cursor 或未声明分页模式不展示/不接受页码跳转。响应的 page/page_size/total_count/has_more 投影回组件；retry 事件也经宿主校验 binding 后重新加载。新增 RuntimePageHost 真实分页与 retry 测试。
- 已将原 ListRenderer 的核心 BQM 初始查询/分页测试与行操作授权测试迁移至 RenderPlan DataList/BusinessList；旧 C2 FormRenderer/DetailView 运行时测试已由新 form.form submit、detail.detail binding 与适配器 fail-closed 测试替代。未执行测试，统一进入 R2-5。
- 当前已实现固定 query/version、entity_id、初始排序和分页；View Definition 1.0.0 不包含筛选参数映射，详情记录定位参数、字段权限状态、完整 selection/sort/filter 语义属于未冻结/Batch B 依赖，仍不猜测、不开放。

### 5.13 Adapter production integration dependency（2027-01-01）

- `toBusinessModuleUiDefinition` 当前是纯函数库，生产代码搜索只有定义与测试引用；`RuntimePageHost` 仍从 UiDefinition API 加载标准 UiDefinition，不会自行加载 BusinessModule Draft/Published 工件。
- 这不是漏接一个前端 import：R2-3 尚无已批准的 Published module snapshot / activation pointer / 精确版本读取端口（REM-BDM-004/005/006/008 等），因此没有可安全传入 adapter 的已发布 module/entity/Operation 快照。不得用 Draft、latest 或本地临时数据冒充 published。
- 等 R2-3 发布工件与精确版本解析契约冻结并实现后，再新增 BusinessModule 页面加载器，将发布快照解析为 `BusinessModuleViewAdapterContext`，调用纯函数 adapter，最后把 UiDefinition 交给现有唯一 `RuntimePageHost → compileRuntimePlan → RenderPlanRenderer` 路径。

### 5.14 Runtime binding refresh race guard（2027-01-01）

- `RuntimePageHost.loadBindings` 为每轮绑定加载分配 generation token；页面 load/refresh 会使旧 generation 失效。旧页面或旧分页请求即使在新页面数据完成后返回，也不能覆盖当前 `bindingStates`。 组件卸载也会使未完成的页面/绑定加载失效。
- 新增宿主集成测试：第一次 BQM 请求延迟，触发页面 refresh 后第二次请求先返回；随后释放第一次旧响应，断言新记录仍显示、旧记录不出现。测试未执行，进入 R2-5。

### 5.15 View Adapter identifier validation（2027-01-01）

- Adapter 入口校验 field/action 标识符格式、校验包括 hidden 在内的全部 field 引用均属于精确发布实体快照，并拒绝重复 ID，避免无效字段和 action key 歧义；新增负向测试，未执行。
- Route path 校验拒绝 ASCII 控制字符与空白，新增换行路径负向测试，未执行。

### 5.16 BusinessForm field type compatibility（2027-01-01）

- 当前内置 `BusinessForm` 实际渲染的是原生 text input，没有 number/date/boolean/enum/reference 等控件与对应校验 ABI。View Adapter 因此读取精确发布实体字段类型快照：create-form 的可编辑字段仅允许 `string`；缺少类型元数据或类型不支持分别 fail-closed 为 `ADAPTER_ENTITY_FIELD_TYPE_UNAVAILABLE` / `ADAPTER_FORM_FIELD_TYPE_UNSUPPORTED`。readonly/hidden 字段不要求可编辑控件。 同时校验精确 Operation input schema 对应字段类型必须为 `string`，不匹配返回 `ADAPTER_OPERATION_INPUT_TYPE_MISMATCH`。
- 新增非 string 字段和缺失类型元数据负向测试，未执行。后续若扩展字段控件，需先补齐控件 ABI、输入规范化、客户端校验与服务端 Operation schema 一致性测试，再放宽 allowlist。
- create-form 将实体 required 与 Operation input schema required 合并投影到 BusinessForm；hidden 字段不进入表单。当前 create-only adapter 没有 readonly 字段初始值绑定，因此可见 readonly 字段明确拒绝（`ADAPTER_FORM_READONLY_FIELD_UNSUPPORTED`），避免渲染空只读输入。新增负向测试，未执行。 表单还必须覆盖实体定义全部 required 字段，否则返回 `ADAPTER_FORM_REQUIRED_ENTITY_FIELD_MISSING`。
- Interaction input mapping 现在在解析期拒绝重复 target、非法/空路径段及父子重叠 target；运行期 `resolveInputMapping` 再做一次相同冲突防御，防止映射顺序导致对象覆盖。RuntimePageHost 的 submit dispatch 还要求事件来源节点在当前 RenderPlan 中确实是 `form.form`，不只凭客户端传入的 node_id 匹配 Interaction。新增 parser/runtime 负向测试（未执行）。

## 6. 2027-01-02 R2-DEC-09..13 批准后实施基线

- DEC-09：Query 只按 query_id@version 解析不可变 Published Query Snapshot；固定 Entity version、fields、filter/sort/page schema 与 compiler/runtime semantic version；当前仅启用 list 子集。
- DEC-10：display_rules target 只允许 RenderPlan node_id/component_id；effect 为 visible/enabled/required/readonly；安全收紧优先、冲突取最严格，UI 规则不是授权边界。
- DEC-11：ConditionRef 精确 condition_id@version，服务端 resolver 读取 Published snapshot；true/false/error 三态；缺失、错误、版本漂移均 fail-closed。
- DEC-12：Detail/Form locator 必须显式来自 route parameter、parent binding 或 selection context 之一；映射为 Query/Operation 显式参数，不透传任意 URL 参数。
- DEC-13：Binding 固定 query/entity/field/module publication snapshots；字段权限投影由服务端 A3/BQM 生成，缺状态或快照不匹配拒绝。
- 以上均已批准，但本文件列出的对应 Runtime/Query/ConditionRef/Detail/Form 生产调用链尚未全部实现，不能因协议获批而标记完成。

### 5.9 Display Rules Runtime (IMPLEMENTED_NOT_VERIFIED)

- `compileRuntimePlan` now resolves each `display_rules.target` against the active page's complete View set. A target must identify exactly one stable `LayoutNode.id` or one unique `component.component_id`; missing/ambiguous targets fail compilation. Rules targeting another valid View are omitted from the current View's RenderPlan.
- The compiled RenderPlan carries `display_rules` and the shared `RenderPlanRenderer → LayoutNodeRenderer` path evaluates them with the same injected ConditionRef evaluator used by `visible_when`.
- `show/hide` apply to any layout node. `enable/disable/require/readonly` apply only to component nodes whose pinned component Manifest declares the corresponding boolean ABI prop (`disabled`, `required`, `readonly`); unsupported effects fail compile.
- Conflict merge is restrictive: hide dominates show; disable dominates enable; required/readonly are additive. If one or more show rules target a node, at least one show condition must be true and no hide condition may be true; enable rules use the same positive-gate model. `show` cannot override `visible_when` or responsive hiding, and `enable` cannot override a statically disabled component. Condition resolver failure is fail-closed: hide, disable, require or readonly according to the requested effect, with a safe runtime diagnostic.
- C8 tests now cover Preview/Production plan equality, hide/disable runtime projection, required/readonly ABI projection, static-disabled non-relaxation, missing/ambiguous targets and missing resolver fail-closed behavior. Tests/typecheck/build not yet run.

### 5.17 2027-01-02 main revalidation: RenderPlan is the only production renderer

- Re-read current `src/frontend/src/ui-runtime/page-host/RuntimePageHost.vue`: production imports `compileRuntimePlan`, `applyBindingDataToPlan` and `RenderPlanRenderer`; it does not import `adaptPageDataViews`, `ListRenderer`, `FormRenderer` or `DetailView`, and has no `hasActiveDataView`/`adaptedDataViews` branch.
- `RuntimePageHost.loadBindings` loads `compiled.plan.bindings`; default BQM bindings use `BqmQueryAdapter + HttpListDataSource`, while an injected `dataSources.loadBinding` handles explicitly supported custom bindings. `applyBindingDataToPlan` projects binding state into the same RenderPlan before responsive resolution.
- `data-view-adapters.ts` remains exported as a legacy migration/test utility, but is not a production render path. The current frontend regression test `src/frontend/tests/c7-data-bindings.test.ts` explicitly asserts RuntimePageHost does not import the legacy renderers or adapter.
- Therefore older statements in §§5.1/5.3/5.4/5.9/5.10/5.11 describing an active double-render path are historical and superseded by §5.12 plus this revalidation. Do not reintroduce the legacy branch.
- Remaining R2-4 blockers are not the render path: exact QueryDefinition Published Snapshot provider (DEC-09), server-backed ConditionRef exact-version resolver with true/false/error (DEC-11), explicit Detail/Form locator and parameter mapping (DEC-12), server A3/BQM field-permission projection (DEC-13), and D5 production loading from the R2-3 Published module snapshot. These remain fail-closed until their full contracts are connected.

### 5.18 BusinessForm typed field projection expanded (SOURCE_UPDATED_NOT_VERIFIED)

- BusinessModule View Adapter now supports the existing BusinessForm controls for entity field types string, integer, decimal, boolean, date, datetime and uuid; it emits the explicit field type into form.form props instead of silently defaulting every control to text. The form.form built-in manifest now declares the same optional type enum, so RenderPlan ABI validation accepts the typed projection.
- Exact Operation input-schema compatibility is checked: integer→integer, decimal→number/decimal, boolean→boolean, and string/date/datetime/uuid→string. Missing field metadata, unsupported entity types (for example money/quantity/reference) and mismatched Operation types remain fail-closed.
- Frontend adapter tests now cover the full supported type matrix and assert emitted field types; unsupported money remains rejected. The current CI verification run has not yet included this increment.

### 5.19 R2-4 server field-permission projection connected to BQM bindings (SOURCE_UPDATED_NOT_VERIFIED)

- Query.Contracts now includes QueryResultPage.field_permissions. QueryRuntime projects each entity field through the shared A3 IFieldAccessEvaluator for read/write/filter/sort/aggregate/export/compute and emits the A3-authoritative DEC-13 state enum: visible, masked, readonly, write_only or hidden. Unknown/missing A3 evaluation maps to hidden; hidden field identifiers remain in the permission map but their values are never returned.
- FieldAccessPurpose now models independent usages. WriteOnly permits only write; Read permits read/compute/query usages according to its explicit usage whitelist; Masked permits masked read and explicitly whitelisted query usages but never write/compute; Hidden fails closed. Existing PCR-004 usage whitelist semantics are preserved.
- BqmQueryAdapter validates and parses the field_permissions response ABI; HttpListDataSource preserves it instead of dropping it. RuntimePageHost's RenderPlan binding projection consumes the server sidecar: list/detail fields require can_read; bound forms keep fields with can_read or can_write, mark non-writable fields readonly, and strip write-only values from initial_values. A malformed explicit sidecar fails closed; absence remains compatible with older/custom data sources.
- QueryValidator retains the existing PCR-004 whitelist behavior; no new prohibition on masked filter/sort/aggregate was introduced. The projection reports the actual policy rather than changing it.
- Added PostgreSQL Query integration assertions for hidden/write_only/readonly/aggregate/compute state projection and frontend C2/C7 tests for required sidecar parsing, list-column hiding plus bound-form readonly/write_only behavior. Full CI verification for this increment is pending.

### 5.20 QueryDefinition first-class Definition type (SOURCE_UPDATED_NOT_VERIFIED)

- Added `query` to DefinitionContractConstants, the common envelope type enum, schema registry and PostgreSQL definition-type constraint (`011_query_definition_type.sql`).
- Added frozen QueryDefinition schema: exact entity id/version/content_hash, projection, parameterized filter template, static sort, bounded pagination, parameter declarations, compiler_version and runtime_version.
- DefinitionValidationCoordinator validates the exact published entity snapshot/hash and checks every projection/filter/sort field, declared parameter, parameter type/operator compatibility, page-size bounds and supported BQM version.
- Added Definition schema unit tests and PostgreSQL management API tests for valid query publication, entity hash mismatch and unknown field rejection.
- Remaining R2-DEC-09 work: QueryDefinition resolver/runtime binding contract, query_id+query_version-only BQM request, parameter substitution, exact Query/Entity/Field snapshot binding, and module publication id propagation. CI for this increment is pending.
