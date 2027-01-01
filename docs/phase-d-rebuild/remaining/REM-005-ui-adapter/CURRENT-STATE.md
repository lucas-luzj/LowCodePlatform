# REM-005 现状调查：UI Definition 适配与 C Runtime 集成

> Gate R0 交付物（只读调查，无代码改动）。基线 HEAD `20270ec`（分支 `remediation/remaining-r0`，已含 PCR-001～004 与 D0 文档整改）。
> 状态：`PLAN_SUBMITTED`（含阻塞项，见 `DEPENDENCY-MAP.md`）。
> 证据原则：所有结论以实际源码文件/方法/行号与测试为准；不按文件名推断能力，不以 Mock 结论冒充真实能力。

## 1. 结论摘要

1. **C 层统一编译链已存在且为唯一权威入口**：`src/frontend/src/ui-runtime/page-host/compile.ts#compileRuntimePlan`（173-259）完成 Schema 校验、交互解析、组件 Registry/ABI/props 校验、绑定解析与 RenderPlan 校验；`designer/workbench/compile.ts#compileToRenderPlan`（48-77）已是薄适配；`designer/preview/plan.ts#createPreviewPlan`（102-112）在克隆文档注入测试数据后调用同一链。**结论成立。**
2. **但 C 层存在"双渲染路径"**：`RuntimePageHost.vue` 在首个视图被 `adaptPageDataViews` 识别为 list/form/detail 时，**不渲染 `RenderPlanRenderer`**（1026-1035 的 `v-if="plan && !hasActiveDataView"`），改渲染 C2 的 `ListRenderer`/`FormRenderer`/`DetailView`（1037-1138）。`PreviewPanel.vue`（305）**始终只渲染 `RenderPlanRenderer`**。这构成预览/生产在"数据视图"路径上的真实分叉，c8 一致性测试仅覆盖 RenderPlan 路径。
3. **Schema 不支持业务模块的"结构化视图模型"**：`ViewDefinition`（`shared/contracts/types.ts:185-192`）只有 `view_id/title/description/data_source/context/layout`，没有实体/字段/列/分组/主从/权限状态的强类型定义。列表/表单/详情/主从的实体语义是通过 `data_source.parameters` 中的 **JSON 字符串参数**（`view_kind`、`entity_id`、`columns`、`fields`、`field_permissions`、`children`、`relationships` 等）隐式承载，由 `page-host/data-view-adapters.ts`（164-201、292/752/986）在运行期反序列化适配。
4. **条件显示、display_rules、字段权限、permission_requirements 在 C 运行时未真正求值/执行**：布局节点 `visible_when` 只被校验与透传（`renderer/LayoutNodeRenderer.vue` 完全不读取 `visible_when`）；`presentation.display_rules` 无运行时消费者；`permission_requirements` 只解析不校验（`interaction-runtime/runtime.ts` 无引用，测试 `c3-interaction-runtime.test.ts:373` 明确断言其"不阻止也不代替服务端授权"）；交互级 `condition` 仅支持受限 AST 求值，`ConditionRef` 需注入 `conditionResolver`，而 `RuntimePageHost.setupRuntime()`（324-346）未注入，故 ConditionRef 交互在运行时会以 `CONDITION_UNRESOLVED` 失败。
5. **组件 Registry 可扩展但强约束**：`component-registry/registry.ts` 仅允许 `builtin`（白名单 + form9 组织 + package_hash 匹配）与 `verified_package`（必须注入 verifier），`external` 一律拒绝；ABI 必须精确等于 `1.0`；内置清单 17 个（11 个 L1 + 6 个 L2）。props 顶层 `additionalProperties:false`，未知属性报 `UNKNOWN_PROP`（`props-validator.ts:151-152, 319`）。
6. **后端 UiDefinition 仅为管理端草稿存储**：`UiDefinitionEndpoints.cs` 全部路由挂 `PlatformAdminPolicy`（38-41），只有 GET/PUT（`base_revision` 乐观锁）/validate/preview；无发布、无已发布只读入口、无历史版本；`CompilePreview`（`UiDefinitionStore.cs:218-245`）返回 `preview=false/mock=false` + `UI_PREVIEW_NOT_COMPILED` warning；仅 Schema/语义验证，不产出 RenderPlan；前端 `UiDefinitionApiClient.pagePath`（`shared/api-client/ui-definition-api.ts:190-192`）指向 `/api/v1/management/...`，即 `RuntimePageHost` 实际读取的是管理端草稿接口。
7. **基线无 BusinessModule 源码与第二套 UI Runtime**：全仓 `grep BusinessModule|module-runtime|ModuleRenderer` 在 `src/frontend/src`、`src/backend/**/*.cs`、`*.csproj` 均无命中；仅存在**陈旧构建产物** `src/backend/Platform.Api/bin/Debug/net10.0/BusinessModule.{Application,Contracts,Domain,Infrastructure}.dll`（2026-12-29，无对应源码/工程引用）。C 层的双渲染路径属于同一 `RuntimePageHost` 内部分支，不是独立 module-runtime。

## 2. 当前编译与渲染链路图

```text
[管理端设计器]
  DesignerWorkbench / store / validation
        │  compileToRenderPlan (designer/workbench/compile.ts:48)
        │    └─ 委托 compileRuntimePlan（唯一权威编译器）
        │        + 可选 validateDesignerDocument(resolver/maxDepth)（引用解析/深度，不产 RenderPlan）
        ▼
  PreviewPanel.vue (61-84)
        │  createPreviewPlan (designer/preview/plan.ts:102)
        │    └─ preparePreviewDocument: deepClone + 仅向 data.data_list 注入 props.rows (49-96)
        │    └─ compileToRenderPlan → compileRuntimePlan
        │  resolvePreviewPlan (117-129) → resolveResponsivePlanDetailed(1280|375)
        ▼
  RenderPlanRenderer.vue  ◄── 始终渲染（预览只走此路径）

[生产宿主 RuntimePageHost.vue]
  UiDefinitionApiClient.get → GET /api/v1/management/applications/{app}/ui-definitions/{pageId}
        │  compileRuntimePlan(definition, {revision})  (111-116)
        │  adaptPageDataViews(definition)              (118-127)
        │  loadBindings → applyBindingDataToPlan(plan, states) (392-452, bindings.ts:50)
        │  resolveResponsivePlanDetailed(basePlan, viewportWidth) (235-243)
        ▼
  ┌─ hasActiveDataView == false ──► RenderPlanRenderer.vue (1026-1035)
  │      LayoutNodeRenderer → ComponentHost → Registry 组件
  │      click 事件 → matchClickInteractions → InteractionRuntime → OperationApiAdapter
  │
  └─ adaptedDataViews.length > 0 ──► ListRenderer / FormRenderer / DetailView (1037-1138)
         ListRenderer  ← ListDataSource (BQM)
         FormRenderer  ← FormDataSource (RecordFormDataSource/RecordApiAdapter；onSubmit 被宿主覆盖为 Operation)
         DetailView    ← DetailDataSource (HttpDetailDataSource/BQM)
```

## 3. UiDefinition Schema 现状

文件：`src/frontend/src/shared/contracts/types.ts`、`validators.ts`、`definitions/schemas/ui/ui-definition.schema.json`（`additionalProperties:false`）、`render-plan.schema.json`、`interaction.schema.json`、`component-manifest.schema.json`、`component-abi.schema.json`；版本 `UI_SCHEMA_VERSION='1.0.0'`、`RENDER_PLAN_VERSION='1.0.0'`、`SUPPORTED_RUNTIME_ABI='1.0'`（types.ts:6-8）。

| 能力域 | Schema 结构 | 证据 | 结论 |
|---|---|---|---|
| 页面 | `UiDefinition{schema_version, application_id?, page_id, title, description?, version, route, navigation?, views[], layout, interactions?, presentation?, context?}` | types.ts:366-380；validators.ts:1170-1300 | 支持；`page_id`/`view_id` 模式 `^[a-z][a-z0-9_]{0,99}$`（schema view） |
| 视图 | `ViewDefinition{view_id,title?,description?,data_source?,context?,layout}` | types.ts:185-192；schema `view` 336-362 | **仅通用视图**：无实体/字段/视图类型（list/form/detail）强类型 |
| 布局节点 | `stack/grid/flex/component`；节点 `id?/responsive?/visible_when?` | types.ts:147-183；validators.ts:717-760 | 支持基础布局与组件节点；无表格/表单/主从等语义容器节点 |
| 组件节点 | `ComponentReference{component_id, version, props?, children?}` | types.ts:171-181；validators.ts:689-716 | 支持；props 受 Registry `props_schema` 强校验 |
| 数据绑定 | `DataBinding{binding_id, source: bqm_query|readonly_resource, parameters[], pagination, sort, selection}` | types.ts:80-109；validators.ts:530-600 | 支持两类绑定；**只读资源仅声明，运行时无加载实现**（`RuntimePageHost.loadBindings` 仅处理 `sources.loadBinding` 或 `sources.list` + bqm_query，422-428） |
| 交互/动作 | `InteractionDefinition{trigger, condition?, input_mapping?, action, result_handling?, feedback?, error_handling?, permission_requirements?}`；Action：navigation/selection/input/command/presentation/composition | types.ts:237-351；interaction-runtime/types.ts；parse.ts:705 | 支持；command 绑定 `operation_id@operation_version` |
| 条件 | `ConditionRef{expression_id, expression_version?, arguments?}`；交互层另支持受限 AST | types.ts:67-71；interaction-runtime/condition.ts:1-347 | 节点/display_rules 仅引用；交互层 AST 可求值、引用需 resolver |
| 权限状态 | 无顶层字段权限模型；仅 `InteractionDefinition.permission_requirements`（声明式）与 `data_source.parameters` 约定中的 `field_permissions` 字符串 | types.ts:318-322, 353-364；data-view-adapters.ts:243-270 | **无一等公民字段权限状态**；隐藏/只读/脱敏靠参数约定 |
| 响应式 | `ResponsiveOverride{breakpoint: sm|md|lg|xl, hidden?, props?}` | types.ts:111-115；schema `responsiveOverride` 393 | 支持节点级断点覆盖 |
| 展示 | `PresentationDefinition{theme?, density?, display_rules?: DisplayRule[]}`；effect: show/hide/enable/disable/require/readonly | types.ts:353-364；validators.ts:1140-1170 | Schema 支持；**运行时无消费**（见 §6） |
| 多视图 | `views[]` 1..50 | validators.ts:1225-1245 | 编译仅取一个活动视图（见 §5），无视图切换运行时 |

## 4. 编译链现状（compileRuntimePlan）

`src/frontend/src/ui-runtime/page-host/compile.ts`：

1. 循环引用检查（177-184）→ `LAYOUT_CYCLE_DETECTED`；非对象 `INVALID_DEFINITION`（185-190）。
2. `validateUiDefinition(document)`（193）。
3. 对每个 interaction 调用 `parseInteractionDefinition`（197-210）。
4. 选活动视图：`options.activeViewId ? find(...) ?? views[0] : views[0]`（212-215）——**无 activeViewId 时只编译 `views[0]`**，其余视图不进入 `root_layout`。`RuntimePageHost` 调用时未传 `activeViewId`（111-116），`activeViewId` 计算属性（134-137）仅取 `views[0].view_id` 且未接入编译/切换。
5. `validateLayoutComponents`：递归 `resolveComponent(id, version, ABI)` + `validateProps`（81-108）。
6. 组装 `components`（110-134，`registry_key/abi_version/package_hash`）、`bindings`（136-166，遍历**全部** views 的 `data_source`，复制 parameters/pagination/sort/selection）、`interactions`（246，深拷贝）。
7. `validateRenderPlan(plan)`（250-253）；任一 error 诊断即 `ok:false`。

`RenderPlan`（types.ts:416-430）：`plan_version/page_id/page_title?/revision/source{definition_version}/root_layout/components/bindings/interactions/diagnostics`。注意 `RenderPlan` **不含 views**，也不含字段/权限/表达式求值结果。

`validateRenderPlan`（validators.ts:1359+）校验结构、ABI、components 引用等；不校验 `visible_when` 可解析性。

## 5. 渲染与数据视图现状（生产 vs 预览）

### 5.1 RenderPlanRenderer 路径

- `RenderPlanRenderer.vue`：解析 plan（`parseRenderPlan`）、提供 PageContext、捕获错误；`LayoutNodeRenderer.vue` 只按 `stack/grid/flex/component` 渲染，**不读取 `visible_when`、不应用 `display_rules`**。
- `ComponentHost.vue`：从 Registry 解析组件，转发 `click`/`row-click` 等事件（83-104）。
- `RuntimePageHost.vue`：`matchClickInteractions`（551-565）仅处理 `event === 'click'` 且 trigger.type === 'click'（`source_node_id` 或节点 `props.interaction_id`）；`change/blur/load/selection_change/key/init` 触发类型在宿主未接线。
- `applyBindingDataToPlan`（bindings.ts:50-92）：**仅**对 `component_id === 'data.data_list'` 且带 `binding_id` 的节点注入 `loading/error/rows`；`data.field_display` 等组件不接收绑定数据。`normalizeBindingRows` 兼容 `rows/items`/裸数组（28-44）。

### 5.2 数据视图路径（C2 渲染器）

- `RuntimePageHost.vue:118-143`：对**全部 views** 调用 `adaptPageDataViews`；`activeViewId` 取 `views[0]`；`hasActiveDataView` 判断首个视图是否适配成功。
- `data-view-adapters.ts#detectViewKind`（164-201）：优先 `data_source.parameters` 中字面量 `view_kind`（list/form/detail）；否则按组件启发式（`data.data_list`→list，输入组件→form，`data.field_display`→detail）；否则按 `view_id` 正则推断。
- 各视图适配器从 `data_source.parameters` 读取**JSON 字符串**参数：
  - list（292+）：`entity_id`（必需）、`columns`、`entity_fields`、`filters`、`sort`、`view_modes`、`default_view_mode`、`card`、`row_actions`、`relationships`、`initial_sort`、`field_permissions`/`hidden_fields`/`write_only_fields`；
  - form（752+）：`entity_id`、`entity_code`、`mode`、`fields/form_fields`、`entity_fields`、`groups`、`children`（主从子表）、`initial_values`、`submit_interaction_id`、`submit_operation_id`；
  - detail（986+）：`entity_id`、`record_id`、`fields/detail_fields`、`entity_fields`、`groups`、`relationships`、`field_permissions`。
- 列表/表单/详情/主从的数据结构在 C2 层已有完整定义：`ui-runtime/list/types.ts`（`ListDefinition`，含 `row_actions[].visible_when`、`relationships`）、`form/types.ts`（`FormChildDefinition` 63-75，`children` 主从子表，`min_rows/max_rows`）、`detail/types.ts` + `detail-definition.ts`（`relationships`、`field_permissions`、`visibleDetailFields` 456）。
- 渲染器：`ListRenderer.vue`（BQM 分页/排序/筛选/行操作/窄屏卡片）、`FormRenderer.vue`（字段控件、分组/字段 `visible_when` 联动、子表增删、服务端 422 映射、409 冲突）、`DetailView.vue`（只读字段、分组、关联 project/exists）。
- 宿主接线：列表行操作 → `onListViewRowAction`（835-872，支持 `interaction_id` 或直接 `operation`）；表单提交 → `makeFormSubmitHandler`（784-833），**无绑定交互时抛 `FORM_SUBMIT_UNBOUND` 拒绝直写**（801-808）；但 `FormRenderer` 自身在未传 `onSubmit` 时仍会回落 `dataSource.create/update`（`form/form-controller.ts:357-372`，即 `RecordFormDataSource`→`RecordApiAdapter`）——这是 C 层旧直写路径，D 层表单必须经宿主注入 `onSubmit`，不得直接复用 FormRenderer 默认路径。
- 数据加载：`loadBindings` 会跳过已被数据视图适配的 binding（398-403）；数据视图自行用 `listDataSource`（`HttpListDataSource`→`BqmQueryAdapter`）、`formDataSource`（默认 `RecordFormDataSource`→`RecordApiAdapter`）、`detailDataSource`（`HttpDetailDataSource`→`BqmQueryAdapter`）。
- **响应式**：`resolveResponsivePlanDetailed` 只作用于 `RenderPlan.root_layout`，**不影响数据视图渲染器**；`ListRenderer` 仅接收 `viewportWidth` 自行切换表格/卡片（c2-list 测试 576），`FormRenderer`/`DetailView` 无断点覆盖/移动端降级能力。

### 5.3 预览/生产一致性

- 同一 `compileRuntimePlan`、同一 `RenderPlanRenderer`、同一 Registry、同一 `resolveResponsivePlanDetailed`（`RENDERING-PIPELINE.md` §5；`c8-preview-runtime-consistency.test.ts` 验证 RenderPlan 路径 deep-equal）。
- 真实分叉：① 数据视图路径（生产走 C2 渲染器，预览只走 `RenderPlanRenderer`）；② 预览仅注入 `data.data_list.props.rows`（`plan.ts:49-67`），不注入表单/详情/主从数据；③ 预览的交互为模拟日志（`PreviewPanel.vue:170-209`），不执行 Operation（符合设计）；④ 宿主 `loadBindings` 注入的 `rows` 在预览中不存在（除非测试数据）；⑤ 后端 `/preview` 仅校验并回显 `mock:true`（`UiDefinitionStore.cs:218-245`），不参与前端预览。
- `c8-preview-runtime-consistency.test.ts` 的 `buildConsistencyDocument` 用 `core.text`/`core.button` + `bqm_query`（无 `view_kind`、无 `entity_id`、无 data.data_list），不触发数据视图路径；`buildListDocument` 只测数据注入与编译，不挂载宿主对比。因此**不能据 c8 宣称数据视图路径预览/生产一致**。

## 6. 组件 Registry、绑定、动作、条件、权限现状

### 6.1 组件 Registry（`ui-runtime/component-registry/`）

- 注册入口：`registerComponentPackage(pkg, verifier?)`（registry.ts:97-223）；`registerComponent` 走 builtin 白名单（229-231）。
- 来源：`builtin`（`BUILTIN_COMPONENT_IDS` + `author.organization==='form9'` + `package_hash===expectedBuiltinPackageHash`，`isBuiltinAllowlisted` 68-84）；`verified_package`（必须注入 `verifier`，false/异常→`COMPONENT_PACKAGE_SIGNATURE_INVALID`）；其它→`EXTERNAL_COMPONENT_NOT_ALLOWED`。
- 解析：`resolveComponent(id, version, abi)`（237-313）ABI 精确匹配（`isAbiCompatible` 39-41），未注册→`UNKNOWN_COMPONENT`，每次内置解析复核白名单。
- 内置清单（`builtins.ts:28-46`）：L1 11 个 `core.text/container/button/input/select/date_picker/checkbox/radio/tabs/dialog/alert`；L2 6 个 `data.field_display/data.data_list/data.pagination/data.empty_state/data.loading_state/data.error_state`。**没有**专用 form/detail/master-detail/table/relation 组件；列表靠 `data.data_list`（表格+卡片），表单靠基础输入组件 + C2 FormRenderer，详情靠 `data.field_display`。
- Manifest/ABI：`ComponentManifest`（types.ts:532-545，含 signature/package_hash/permissions/capabilities/network_access/data_bindings/supported_runtime_abi/props_schema）；`ComponentAbi`（547-556）；内置签名/哈希仅为结构占位，非密码学验证（`manifest-helpers.ts` 注释）。
- 属性扩展：`props_schema` 支持 `string/number/integer/boolean/enum/array/object/union` + format/min/max/pattern/default；未知属性拒绝（props-validator.ts:151-152, 319）。**组件属性不能页面级自定义扩展**，新增能力需新增/升级组件 Manifest 并进白名单。

### 6.2 数据绑定协议

- `DataBinding`（types.ts:94-109）：`bqm_query{query_id, query_version}` 或 `readonly_resource{resource_id, resource_version?}`；`parameters: ParameterMapping{name, source: context|literal, path?, value?}`；`pagination{mode: offset|cursor, page_size}`；`sort`；`selection{none|single|multiple}`。
- 校验：`validators.ts` 530-600、1302-1320；禁止 raw SQL/可执行字段（`FORBIDDEN_FIELD_NAMES`，`scanForbidden`）。
- 运行时消费：`buildBindings` 全量复制（compile.ts:136-166）；`RuntimePageHost.loadBindings`（392-452）只支持 `sources.loadBinding(binding, context)` 或 `sources.list` + `binding.kind==='bqm_query'` 且参数中必须有字面量 `entity_id`（`resolveListBindingRequest` 366-390，仅取 `entity_id/query_id/query_version/pagination/sort`，**不传递 filters/context 参数/selection**）；`readonly_resource` 无内置加载实现；错误映射 `forbidden/unauthorized`→`forbidden` 状态（437-448）。
- 数据视图路径的参数传递：`data-view-adapters.ts` 从 `literal` 参数读取 JSON 字符串（`readJsonParam` 110-140），`context` 参数被忽略（`literalParameters` 70-88 仅取 literal）。

### 6.3 动作绑定（Operation）

- `InteractionRuntime`（interaction-runtime/runtime.ts）：`invoke` 校验 trigger 类型/event_key（320-336）、条件求值（340-357）、`input_mapping` 解析（`context.ts`）、动作分发（navigation/selection/input/command/presentation/composition）；幂等键缓存/在途去重/成功缓存/`outcome_unknown` 阻止重复提交（208-214、相关实现）；`reconcile`。
- `OperationApiAdapter`（operation-adapter.ts:236+）：`POST /api/v1/runtime/applications/{app}/operations/{operation_id}/execute`，body 含 `operation_version/input/idempotency_key/target_record_id?/expected_version?`，`If-Match` 头（300-360）；校验 operation_id/version/input/idempotency；不提供 A2 CRUD 直写、不自动重试。
- 宿主接线：`setupRuntime`（324-346）构造 `OperationApiAdapter` + `InteractionRuntime`（无 `conditionResolver`）；`invokeInteraction`（567-628）走 `instance.invoke`；成功且 `refresh_bindings` 时重新加载绑定（611-614）。
- 确认：`FeedbackDefinition.confirm` 在 `use-interaction.ts`（218-244）与 `InteractionHost.vue`（124）实现确认态；**`RuntimePageHost` 未使用 `use-interaction`/`InteractionHost`，直接调 `runtime.invoke`，因此生产宿主不弹出确认**（`use-interaction.ts` 仅被自身导出，全仓无其它引用）。
- 权限：`permission_requirements` 仅解析（parse.ts:789+），运行时不做客户端拦截（`c3-interaction-runtime.test.ts:373` 断言其不阻止/不代替服务端授权）；服务端 403 映射为失败反馈。

### 6.4 条件显示

- 节点 `visible_when: ConditionRef`：Schema 校验（validators.ts:438-455、736-738）；设计器在提供 `resolver` 时校验引用可解析（`designer/validation/validate.ts:142-160, 497-498`），否则给 warning（未提供 resolver）；`compileRuntimePlan` 仅透传到 `RenderPlan.root_layout`（c8 测试断言保留）；`LayoutNodeRenderer` **不读取** `visible_when`；`resolveResponsivePlanDetailed` 只处理 `responsive` 覆盖的 hidden（不处理 `visible_when`）。**运行时不会按 visible_when 隐藏节点。**
- `presentation.display_rules`：Schema 校验（validators.ts:1140-1170）；设计器校验 condition 引用（validate.ts:658-662）；**C 运行时无任何消费者**。
- 交互 `condition`：`evaluateCondition`（condition.ts:322-347）支持受限 AST（eq/ne/gt/gte/lt/lte/and/or/not/in/contains，深度≤16、节点≤200）与 `ConditionRef`（需 `conditionResolver`，否则 `CONDITION_UNRESOLVED`）。宿主未注入 resolver。
- 数据视图内部有独立条件模型：`ListRowActionDefinition.visible_when`（`ConditionRef`，`list-definition.ts:548-561` 解析，ListRenderer 是否消费需按实际实现，见 `list/ListRenderer.vue` 行操作渲染）；`FormFieldDefinition/FormGroupDefinition.visible_when`（`FormVisibilityRule{field_id, operator, value}`，`form-validation.ts:118-140` 按值求值，c2-form 测试 274/297 覆盖）。这是 C2 私有条件模型，与 `UiDefinition` 的 `ConditionRef` 不统一。

### 6.5 字段权限与 A3

- 字段权限枚举：`FIELD_PERMISSION_LEVELS=['hidden','write_only','masked','read','edit']`（`data-adapters/entity-types.ts:28-30`）；`isReadablePermission` 排除 hidden/write_only（81-83）。
- 前端仅展示层：List/Form/Detail 定义中 `field_permissions` 控制不投影/不渲染/只读（`detail-definition.ts:430-456`、`form-validation.ts:128-131`、`list/bqm-builder.ts`）；列表/详情查询构造时不投影 Hidden/WriteOnly（c2-list 280、c2-detail 167 测试）。
- 服务端兜底：BQM 授权（PCR-004 `BQM-AUTHORIZATION-ASSESSMENT.md`、`QUERY-USAGE-AUTHORIZATION.md`）与 A3 `DefaultFieldMasker.cs`（确定性脱敏）、`RecordAuthorizationEvaluator.cs`；Operation 写入按 A3 写用途裁决。
- 在 RenderPlan 路径（`RenderPlanRenderer`）中：`core.input` 等组件只有 `readonly/disabled` 属性，**无字段权限映射机制**；`applyBindingDataToPlan` 不读取 `field_permissions`；`RenderPlan` 无权限字段。字段权限状态目前只能通过数据视图路径的 `data_source.parameters.field_permissions` 间接生效。

## 7. 后端 UI 定义存储与端点

- 迁移 `database/migrations/007_ui_definition.sql`：表 `ui.ui_definition(id, application_id, page_id, revision, status, schema_version, content JSONB, content_hash, created_by/updated_by, ...)`；唯一约束 `(application_id, page_id)`；status 检查 `draft/published/archived`；**单行原地递增 revision，无历史版本表**。
- `UiDefinitionStore.cs`：`GetAsync`（33-61）、`ListAsync`（63-93）、`SaveAsync`（95-207，校验→canonical JSON→sha256 content_hash→`FOR UPDATE` 锁→`base_revision` 比对→insert/update，状态固定 `draft`，冲突抛 `UiRevisionConflictException` 409）；`Validate`（209）；`CompilePreview`（218-245，校验通过返回 `Preview=false, Mock=false` + `UI_PREVIEW_NOT_COMPILED` warning，**不生成 RenderPlan**）；`FindComponentReferencesAsync`。
- `UiDefinitionEndpoints.cs`：BasePath `/api/v1/management/applications/{applicationCode}/ui-definitions`（35），组级 `RequireAuthorization(PlatformAdminPolicy.Name)`（40-41）；GET 列表/详情、PUT 保存、POST `/{pageId}/validate`、POST `/{pageId}/preview`；无发布/取消发布/已发布只读/历史版本端点。
- `UiDefinitionValidator.cs`：JSON Schema Draft 2020-12（离线 `definitions/schemas/ui/ui-definition.schema.json`）+ 禁止字段扫描（script/sql/eval/...，23-45）+ 布局深度≤32/节点≤2000/重复节点/循环 + 引用完整性 + 绑定校验；**仅静态校验，无组件 Registry/ABI/props 校验，无表达式引用解析**（`CommandOperationReferenceMissing` 等为结构检查）。
- 管理面与运行面未分离：`RuntimePageHost` 通过 `UiDefinitionApiClient` 读取的仍是 `/api/v1/management/...` 路径。

## 8. 设计器校验与预览

- `designer/validation/validate.ts#validateDesignerDocument`（563+）：引用解析（页面/视图/组件/表达式/交互/操作）、布局深度、质量规则；`resolver` 由调用方注入；`designQuality` 可关闭。
- `designer/preview/plan.ts`：`preparePreviewDocument` 克隆文档、仅向 `data.data_list` 注入 `props.rows`（49-96）；`createPreviewPlan` 调 `compileToRenderPlan`；`resolvePreviewPlan` 调 `resolveResponsivePlanDetailed`。
- `PreviewPanel.vue`：编译结果→`RenderPlanRenderer`（305）；PC/手机切换（1280/375）；交互点击为模拟日志（170-209），不执行 Operation；`getPlan()/getBasePlan()/getResponsiveInfo()` 暴露供测试。
- 设计器没有数据视图（list/form/detail）的专用预览渲染：若定义使用 `view_kind` 等参数，预览仍只按 `RenderPlanRenderer` 渲染组件树（`data.data_list` 无 `rows` 时显示空/预览测试数据；表单组件无数据模型；详情 `data.field_display` 无值）。

## 9. 基线第二套 Runtime / BusinessModule 核查

| 检查 | 命令/范围 | 结果 |
|---|---|---|
| 前端 BusinessModule/module-runtime/ModuleRenderer | `grep -rni "BusinessModule|module-runtime|ModuleRenderer" src/frontend/src` | 0 命中 |
| 后端 BusinessModule 源码/csproj/sln | `find src/backend -name "*.cs" \| grep -i "business\|module"`；`grep -rn BusinessModule --include=*.csproj --include=*.sln` | 无源码、无工程引用；仅 `src/backend/Platform.Api/bin/Debug/net10.0/BusinessModule.*.dll`（2026-12-29 陈旧构建产物，无 pdb 对应源码） |
| 独立 module-runtime 目录 | `find . -type d -name "*module-runtime*"` | 无 |
| C 层渲染入口 | `src/frontend/src/ui-runtime/` | 单一 `RuntimePageHost.vue`；内部存在 RenderPlanRenderer 与 C2 List/Form/Detail 两条渲染分支（见 §5） |

> 风险提示：陈旧 `BusinessModule.*.dll` 虽非源码、未被 csproj 引用，但存在于 `bin/` 中，可能被误当作"已有 BusinessModule 实现"的证据；D 层重建时应清理构建目录并确保无隐藏依赖。此不属于本轮可修改范围，仅记录。

## 10. 关键证据索引

| 主题 | 文件:行 |
|---|---|
| UiDefinition 类型 | `src/frontend/src/shared/contracts/types.ts:366-380` |
| View/Layout/Component | 同上 `147-192` |
| DataBinding / Responsive / Interaction / Presentation | 同上 `94-115, 237-364` |
| RenderPlan 类型 | 同上 `386-430` |
| Schema 校验 | `src/frontend/src/shared/contracts/validators.ts:438-455, 689-760, 990-1170, 1170-1359` |
| 权威编译 | `src/frontend/src/ui-runtime/page-host/compile.ts:173-259` |
| 设计器编译薄适配 | `src/frontend/src/designer/workbench/compile.ts:48-77` |
| 预览计划 | `src/frontend/src/designer/preview/plan.ts:49-149` |
| 预览面板 | `src/frontend/src/designer/preview/PreviewPanel.vue:61-84, 170-209, 305` |
| 生产宿主 | `src/frontend/src/ui-runtime/page-host/RuntimePageHost.vue:111-143, 227-243, 324-346, 392-452, 784-872, 1026-1138` |
| 绑定数据投影 | `src/frontend/src/ui-runtime/page-host/bindings.ts:50-92` |
| 数据视图适配 | `src/frontend/src/ui-runtime/page-host/data-view-adapters.ts:164-201, 243-270, 292, 752, 986, 1173-1223` |
| Registry | `src/frontend/src/ui-runtime/component-registry/registry.ts:39-41, 68-84, 97-223, 237-313` |
| 内置组件 | `src/frontend/src/ui-runtime/component-registry/builtins.ts:28-46`；`components/l1/manifests.ts:254-266`；`components/l2/manifests.ts:141-148` |
| props 校验 | `src/frontend/src/ui-runtime/component-registry/props-validator.ts:151-152, 291-320` |
| 条件求值 | `src/frontend/src/ui-runtime/interaction-runtime/condition.ts:1-347` |
| 交互运行时 | `src/frontend/src/ui-runtime/interaction-runtime/runtime.ts:320-357`；`parse.ts:705-800` |
| Operation 适配 | `src/frontend/src/ui-runtime/interaction-runtime/operation-adapter.ts:236-360` |
| 确认交互 | `src/frontend/src/ui-runtime/interaction-runtime/use-interaction.ts:218-244`；`InteractionHost.vue:124` |
| 响应式解析 | `src/frontend/src/ui-runtime/responsive/resolver.ts:120-439`；`breakpoints.ts:44-92` |
| 渲染器 | `src/frontend/src/ui-runtime/renderer/RenderPlanRenderer.vue`；`LayoutNodeRenderer.vue`；`ComponentHost.vue:83-104` |
| 表单主从/权限 | `src/frontend/src/ui-runtime/form/types.ts:63-75`；`form-controller.ts:133, 357-372`；`form-validation.ts:118-140`；`detail/detail-definition.ts:255-330, 430-456` |
| 后端存储 | `src/backend/Platform.Infrastructure/Ui/UiDefinitionStore.cs:95-245`；`UiDefinitionEndpoints.cs:35-85, 200-251`；`UiDefinitionValidator.cs:23-100` |
| 迁移 | `database/migrations/007_ui_definition.sql` |
| 前端客户端路径 | `src/frontend/src/shared/api-client/ui-definition-api.ts:185-192` |
| 测试 | `src/frontend/tests/c8-preview-runtime-consistency.test.ts`；`c7-page-host.test.ts`；`c7-data-bindings.test.ts`；`c8-component-extension-boundary.test.ts`；`c3-interaction-runtime.test.ts:373`；`e2e/tests/e2e.spec.ts` |
