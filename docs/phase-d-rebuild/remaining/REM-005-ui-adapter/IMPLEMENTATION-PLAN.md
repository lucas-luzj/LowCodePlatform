# REM-005 实施计划（Gate R0 设计，不编码）

> 目标：建立 **BusinessModule View Definition → UiDefinition（Contract 1.0.0）→ compileRuntimePlan → RenderPlan（1.0.0 / ABI 1.0）→ C 层 UI Runtime** 的唯一适配链路。
> 硬约束（D-ADR-005 / PCR-004）：
> - **D 层只产出标准 `UiDefinition`**，不直接依赖 C 层内部 Vue 组件/内部类/内部 store；C 层负责编译、组件解析、渲染、响应式与 Operation 调用。
> - **禁止第二套 UI Runtime / 第二套 RenderPlan / 第二套组件 Registry / 第二套响应式解析 / 第二套编译器**。
> - 设计器预览与生产必须**同 Schema、同 Compiler、同 RenderPlan、同 Registry、同绑定与动作解析**。
> - 字段权限最终裁决在服务端 A3/BQM/Operation；前端只做展示层。
> - 条件表达式只允许受限 AST 或已注册表达式引用，禁止可执行源码/私有旁路字段。
> - 本计划涉及协议变更的条目均登记在 `PROTOCOL-CHANGE-REQUEST.md`，未经批准不得在 C/D 代码中先行启用。

## 0. 总体方案与工作包

```text
D1 契约（View Model）          D2/D5 适配器（唯一入口）            C 层（编译/渲染）
BusinessModuleViewDefinition ──► toUiDefinition(view, ctx) ──► UiDefinition(1.0.0)
                                                                   │ compileRuntimePlan
                                                                   ▼
                                                            RenderPlan(1.0.0)
                                                                   │ resolveResponsivePlanDetailed
                                                                   ▼
                                                    RenderPlanRenderer + Registry + InteractionRuntime
                                                                   │
                                                       OperationApiAdapter / BQM Adapter / A3
```

工作包（建议顺序，Gate 化）：

| 包 | 内容 | 责任 | 前置 |
|---|---|---|---|
| WP-1 | View Model 契约（D1）与 `UiDefinition` 映射规范冻结（PCR-UI-01） | D1 + C 评审 | D1 计划批准 |
| WP-2 | C 层补齐：节点条件求值/表达式供给、字段权限状态通道、多视图/路由、绑定参数与只读资源、数据视图统一渲染路径（PCR-UI-02～05） | C | PCR 批准 |
| WP-3 | C 层组件扩展：业务语义组件或数据视图正式组件化（PCR-UI-03） | C | WP-2 方案裁定 |
| WP-4 | 发布/已发布只读 UI 工件与版本绑定（PCR-UI-06） | C + Definition/BDM | PCR-002/003/004 |
| WP-5 | D5 唯一适配器 `businessModuleToUiDefinition`（纯函数、无副作用、确定性） | D5 | WP-1、WP-2 接口冻结 |
| WP-6 | D2 设计器预览接入统一编译链与数据视图预览 | D2/D5 | WP-2/WP-3 |
| WP-7 | 真实 API/DB E2E 与验收（PC/Mobile、权限拒绝、未知组件、Operation 写入、主从） | D5/D6 | WP-4、WP-5、WP-6 |

## 1. BusinessModule View Definition 契约草案（D1 层）

> 定位：D1 领域视图（可编辑模块语义），保存时由唯一适配器编译为 `UiDefinition`；不维护两份可独立编辑的权威对象（D-ADR-005）。
> 草案仅描述可序列化声明式结构；最终字段名/约束以 D1 契约冻结为准。所有结构必须可确定性映射到 Contract 1.0.0，不引入私有页面 JSON。

```ts
// 草案：D1 View Model（非最终冻结）
interface BusinessModuleViewDefinition {
  view_schema_version: '1.0.0';
  module_id: string;                 // 模块标识
  view_id: string;                   // 对应 UiDefinition view_id
  title: string;
  entity: {
    entity_id: string;               // 业务实体（已发布 Definition）
    entity_code?: string;
    fields: ViewFieldRef[];          // 字段引用 + 展示/校验元数据
  };
  view_type: 'list' | 'form' | 'detail' | 'workspace';
  layout: ViewLayout;                // 布局意图（非像素级；映射到 stack/grid/flex）
  query?: ViewQuerySpec;             // 列表/详情/搜索
  form?: ViewFormSpec;               // 表单 + 主从子表
  detail?: ViewDetailSpec;           // 详情 + 关联
  actions: ViewActionSpec[];         // 业务动作（必须绑定固定版本 Operation）
  permissions: ViewPermissionSpec;   // 声明式展示提示（最终以 A3/BQM 为准）
  responsive?: ViewResponsiveSpec;   // PC/Mobile 断点意图
  state_mapping?: ViewStateMapping;  // 字段→表单/记录状态绑定
}

interface ViewFieldRef {
  field_id: string;
  label?: string;
  widget?: string;                   // 逻辑控件提示（text/select/date/reference/...），由 C 映射到组件
  format?: string;                   // plain_text/money/date/decimal/boolean/enum/reference
  required?: boolean;
  readonly?: boolean;
  placeholder?: string;
  help_text?: string;
  options?: Array<{ value: string | number; label: string }>;
  group?: string;
  visible_when?: ViewCondition;      // 受限条件（引用已注册表达式或受限 AST）
}

type ViewCondition =
  | { kind: 'expression_ref'; expression_id: string; expression_version?: number; arguments?: Record<string, string> }
  | { kind: 'field_compare'; field_id: string; operator: 'eq'|'ne'|'gt'|'gte'|'lt'|'lte'|'in'|'contains'; value?: unknown; values?: unknown[] };

interface ViewQuerySpec {
  query_id: string;
  query_version: number;
  filters?: Array<{ field_id: string; label?: string; operators?: string[]; default_operator?: string }>;
  search_fields?: string[];          // 只允许提交 BQM 允许参数
  sort?: Array<{ field_id: string; direction: 'asc' | 'desc' }>;
  pagination?: { mode: 'offset' | 'cursor'; page_size: number };
  columns: Array<{ field_id: string; title?: string; format?: string; sortable?: boolean; width?: number }>;
  row_actions?: ViewActionSpec[];
  view_modes?: Array<'table' | 'card'>;
  default_view_mode?: 'table' | 'card';
}

interface ViewFormSpec {
  mode: 'create' | 'edit';
  groups?: Array<{ group_id: string; title?: string; visible_when?: ViewCondition }>;
  fields: ViewFieldRef[];
  children?: Array<{                  // 主从子表
    relationship_id: string;
    title?: string;
    entity_id?: string;
    fields: ViewFieldRef[];
    min_rows?: number;
    max_rows?: number;
    allow_add?: boolean;
    allow_remove?: boolean;
  }>;
  submit_action_id: string;          // 必须指向 actions 中的 Operation 绑定；缺失则拒绝发布
}

interface ViewDetailSpec {
  fields: ViewFieldRef[];
  groups?: Array<{ group_id: string; title?: string }>;
  relationships?: Array<{ relationship_id: string; alias?: string; mode?: 'project' | 'exists'; fields: ViewFieldRef[] }>;
}

interface ViewActionSpec {
  action_id: string;
  label: string;
  scope: 'page' | 'row' | 'form_submit';
  operation: { operation_id: string; operation_version: number };  // 固定版本，禁止缺省
  input_mapping?: Array<{ target: string; source: 'context' | 'literal' | 'form_value' | 'selection' | 'record'; path?: string; value?: unknown }>;
  confirm?: { title?: string; message?: string; confirm_label?: string; cancel_label?: string };
  visible_when?: ViewCondition;
  permission_requirements?: Array<{ capability: string; resource?: string }>; // 仅展示提示
  result_handling?: { success_message?: string; error_message?: string; refresh_bindings?: string[]; navigate_to?: string };
}

interface ViewPermissionSpec {
  // 仅展示层提示；服务端 BQM/A3 返回的裁剪/脱敏/拒绝为最终事实
  field_states?: Record<string, 'hidden' | 'readonly' | 'masked' | 'write_only' | 'read' | 'edit'>;
  note?: string;
}

interface ViewResponsiveSpec {
  // 只表达同一逻辑视图的断点差异，不复制业务规则
  pc?: { columns?: number; layout?: 'stack' | 'grid'; density?: 'compact' | 'comfortable' | 'spacious' };
  mobile?: { layout?: 'stack'; columns?: 1; list_view_mode?: 'card'; actions?: 'inline' | 'bottom_bar' };
}

interface ViewLayout {
  type: 'list' | 'form' | 'detail' | 'custom';
  sections?: Array<{ section_id: string; title?: string; columns?: number; fields?: string[] }>;
}
```

**契约要点**：
1. `view_type` 明确四类视图；`entity`/`fields`/`columns`/`groups`/`children`/`relationships` 全部是强类型字段，不再以 JSON 字符串塞进 `data_source.parameters`。
2. 所有动作必须绑定 `operation_id + operation_version`；`form.submit_action_id` 必须可解析，否则适配器报错并拒绝产出（不回落直写）。
3. 条件统一为 `ViewCondition`：优先 `expression_ref`（对应 `ConditionRef`），或受限字段比较 AST；不允许脚本/模板。
4. `permissions.field_states` 仅提示；不承载授权裁决。
5. `responsive` 只声明断点差异；由 C 层 `responsive` 覆盖/降级执行。
6. 版本：`view_schema_version` + 引用已发布实体/查询/Operation 的精确版本；发布快照绑定全部版本。

## 2. UiDefinition 映射方案（D5 唯一适配器）

入口：`src/frontend/src/designer/...` 之外新增 D5 适配器（建议 `src/frontend/src/business-module/adapter/` 或独立 D5 包，**不进入 C 内部目录**），纯函数：
`toUiDefinition(view: BusinessModuleViewDefinition, ctx: AdapterContext): AdapterResult<UiDefinition>`；`AdapterResult` 失败时返回结构化诊断，不产出半成品。

### 2.1 页面级

| View Model | UiDefinition 落点 | 说明 |
|---|---|---|
| `module_id` + `view_id` | `page_id`（或 `page_id = module_id + '_' + view_id`，按 D1 命名规范） | 满足 `^[a-z][a-z0-9_]{0,99}$` |
| `title` | `title`、`route.name`、`navigation.label` | — |
| 版本 | `version`（发布版本号）、`application_id` | 发布快照精确绑定 |
| 多视图（list/form/detail） | 同一 `page_id` 下 `views[]`，或每视图一个 page + `navigation` 跳转（见 §2.8） | 推荐同页多视图 + C 多视图运行时（PCR-UI-04） |

### 2.2 列表视图（List + 搜索/筛选/排序/分页/行操作）

- 目标：**统一走 `RenderPlan` 路径**（推荐方案 A，见 §4 裁定）。在 C 层补齐/确认业务列表组件（PCR-UI-03）前，可过渡映射到现有 `data.data_list` + 绑定，但必须保证预览/生产同路径。
- 映射：
  - `view_id` → `ViewDefinition.view_id`；`layout` → `stack`/`grid` + 列表组件节点（`data.data_list` 或新 `data.business_list`）。
  - `query.query_id/query_version` + 实体 → `views[].data_source = { binding_id, source: { type: 'bqm_query', query_id, query_version }, parameters: [...], pagination, sort, selection }`。
  - 搜索/筛选参数：仅映射 BQM 允许的筛选字段到组件 `columns`/`filters` 配置与 `data_source.parameters`；不得拼接 SQL/表达式；`search_fields` 仅作为 UI 提示，实际查询参数由 BQM 授权决定。
  - 列配置 → 组件 `props.columns`（`field_id/title/format/sortable`）。
  - 行操作 → `props.row_actions`（`id/label/interaction_id`）并在 `interactions[]` 中为每个动作生成 `trigger: row_action` + `command` 绑定 Operation。
  - 分页 → `data_source.pagination` + 组件 `page_size`。
  - 权限状态 → `props.field_permissions`（或新标准通道，见 §2.7）；`hidden`/`write_only` 字段不进入列/筛选/查询投影。

### 2.3 搜索/筛选

- 映射到列表组件属性 + `data_source.parameters`（literal/context）；context 参数使用 `ParameterMapping{source:'context', path}`，由 C 层运行时解析（PCR-UI-04 补齐）。
- 不把搜索条件编译为任意表达式；操作符白名单由 BQM 契约限定（`BQM_FILTER_OPERATORS`）。
- 刷新：搜索结果通过绑定重新加载；若 C 层暂不支持局部刷新，按整页绑定重载（需在 PCR-UI-04 明确）。

### 2.4 表单（含字段校验/分组/条件显示）

- 目标：统一走 `RenderPlan` + 表单组件（或 C 层正式表单容器组件），由 `InteractionRuntime` 调 Operation。
- 映射：
  - `form.fields[]` → 表单布局节点（`grid`/`stack`）内字段组件节点（`core.input`/`core.select`/`core.date_picker`/`core.checkbox`/`core.radio` 或新 `form.field`）；每个节点 `props` 含 `field_id/name/label/required/readonly/disabled/options/placeholder/help_text/format`。
  - `groups` → `grid`/`stack` 分组容器 + `props.title`。
  - 字段 `visible_when` → 节点 `visible_when`（`ConditionRef`）或受限 AST（见 §2.6）。
  - `form.submit_action_id` → `interactions[]` 中 `trigger: submit` + `action: command{operation_id, operation_version}` + `input_mapping`（表单值 → Operation input 字段）+ `result_handling`（成功/失败/冲突反馈/刷新/关闭）。
  - 无 `submit_action_id` 或引用的 Operation 未发布/版本不匹配 → 适配器直接报错拒绝（不生成 UiDefinition，不回落 `RecordApiAdapter`）。
  - 字段权限状态：`readonly/hidden/masked/write_only` 映射到节点 `props.readonly/disabled` 与 `visible_when`/权限状态通道；`hidden` 字段不生成提交映射；服务端仍为最终裁决。
  - 校验：字段 `required` 与简单格式/长度约束映射到组件 props；复杂业务校验由 Operation 服务端返回 422 诊断，C 层映射到字段（沿用 C2 `mapServerDiagnostics` 语义）。

### 2.5 详情

- `detail.fields[]` → 详情布局（`grid`/`stack` + `data.field_display` 或新 `detail.field` 组件），`props.label/value/format/hide_label`。
- `groups` → 容器分组。
- `relationships` → 关联区块（project/exists）；BQM 查询参数与投影由详情查询适配（现有 `HttpDetailDataSource` 语义）承担；若走 RenderPlan 路径需 C 层提供关联数据绑定/组件（PCR-UI-03）。
- `data_source`：`bqm_query` 单条查询（`record_id` 来自 context/route 参数）；`field_permissions` 同 §2.7。

### 2.6 条件显示（visible_when / display_rules）

- 统一采用 `ConditionRef`（`expression_id` + 可选版本 + `arguments`）作为 UiDefinition 标准；如 D1 允许受限字段比较，则适配器编译为 C 交互层同款受限 AST（`{operator, arguments:[{kind:'context', path}, {kind:'literal', value}]}`），**仅在 C 层明确支持节点 AST 求值后启用**（PCR-UI-02）。
- 适配器不生成 `script`/`expression` 源码；不支持的表达式类型在适配器阶段报 `UNSUPPORTED_CONDITION` 并拒绝发布。
- 映射到：布局/组件节点 `visible_when`；`presentation.display_rules`（`condition + target + effect: show/hide/enable/disable/require/readonly`）。
- C 层要求：`RenderPlanRenderer` 在渲染前对节点/组件求值（表达式引用经宿主注入的 `conditionResolver`；AST 直接求值）；求值失败按 fail-closed 处理（隐藏或显示明确诊断，不静默展示）。
- 交互级 `condition` 使用同一求值器/解析器。

### 2.7 字段权限状态

- 现状（`CURRENT-STATE.md` §6.5）：仅数据视图参数 `field_permissions`；RenderPlan 无通道。
- 目标方案（PCR-UI-05）：
  1. 在 `UiDefinition`/`RenderPlan` 增加标准字段权限状态投影（例如组件节点 `props` 中的受控 `field_permission` 枚举，或 `ViewDefinition`/`RenderPlan` 顶层 `field_states` 映射；具体形状由 C 契约冻结）。
  2. 适配器把 `ViewPermissionSpec.field_states` 映射到标准字段权限通道；服务端 BQM/A3 返回的裁剪/脱敏/拒绝优先覆盖本地提示（运行时以服务端结果为准）。
  3. 前端只做展示（隐藏/只读/脱敏展示），不将隐藏按钮/字段当安全门；服务端 `EnsureFieldReadable`/`DefaultFieldMasker`/Operation A3 为最终裁决。
  4. 权限拒绝错误码（`QUERY_FIELD_FORBIDDEN` 等）映射为明确 forbidden 状态与诊断，不吞掉。

### 2.8 事件与动作

- 每个 `ViewActionSpec` → `InteractionDefinition`：
  - `trigger`: 页面/表单提交→`submit`；行操作→`row_action`（`source_node_id` 或 `event_key`）；按钮点击→`click`（`source_node_id`）；字段变化→`change`（需 C 接线）。
  - `action`: `{ type:'command', command:{ operation_id, operation_version, target?:{entity_id, record_path}, idempotency?, timeout_ms? } }`；不允许缺 `operation_version`。
  - `input_mapping`: 按 `ViewActionSpec.input_mapping` 映射 `context/form_value/selection/record/literal` → Operation input；目标字段须在 Operation input Schema 内。
  - `confirm`: 映射到 `feedback.confirm`；要求 C 宿主接入确认流程（PCR-UI-04）。
  - `result_handling`: 映射 `success/rejected/failed/outcome_unknown` 分支、`refresh_bindings`、`navigation`、`feedback`、`error_handling`。
  - `permission_requirements`: 声明式透传；仅 UI 提示/审计，不替代服务端授权。
- 表单提交无 Operation → 拒绝（适配器错误 + 运行时 `FORM_SUBMIT_UNBOUND` 双重防线）。
- 主从写入：映射为单一 Operation 的聚合输入（`children` 输入结构），由 PCR-002/003 Operation 原子执行；适配器不拆成多次客户端写入。

### 2.9 PC / Mobile 双布局

- 同一逻辑 View 生成同一 `ViewDefinition.layout`；PC/Mobile 差异仅通过节点 `responsive` 覆盖表达：
  - PC：`lg/xl` 覆盖 `columns`/`direction`/`density`/`gap`/`span`/`priority`。
  - Mobile：`sm/md` 覆盖；C 层基础降级（横向 stack→纵向、grid→单列、列表表格→卡片、触控≥44px）由 `resolveResponsivePlanDetailed` 执行。
- 不复制业务规则/绑定/动作；`bindings` 与 `interactions` 在 PC/Mobile 完全一致（现有 `c5-responsive` 保证）。
- 对数据视图（若保留为 C 正式组件）：必须把 List/Form/Detail 也纳入同一 `RenderPlan` 布局树与响应式解析（PCR-UI-03），否则不接受"仅 ListRenderer 卡片降级"作为完整 Mobile 方案。
- 复杂移动端形态（分步表单、底部操作栏、抽屉详情）由 D1 `ViewResponsiveSpec` 表达为布局/展示意图，映射到 C 组件 props/响应式覆盖，不自建移动端渲染器。

## 3. 组件 Registry 扩展方案（C 层）

- 原则：复用 `component-registry` 单一 Registry；不新建模块专用 Registry；不引入 `external` 组件。
- 扩展路径（按优先级）：
  1. **正式内置组件扩展**（推荐）：在 C 层新增/升级内置业务语义组件（例如 `data.business_list`、`form.form`/`form.field`、`detail.detail`、`data.relation_view` 等），通过 `manifests.ts` 定义 `props_schema` + 实现 + 更新白名单，版本按语义化版本管理（如 `1.1.0`）。必须由 C 所有者评审并纳入 `BUILTIN_COMPONENT_IDS`。
  2. **受审核组件包**：通过 `verified_package` + 注入 verifier 注册（现有机制）；需要正式 verifier 实现/签名校验与分发流程（PCR-UI-03 范围），D 层不得自行注入 verifier 或加载外部代码。
- `props_schema` 要求：
  - 新增字段权限/条件/绑定相关属性必须显式声明（受控 enum/object），不允许任意 `object` 透传脚本或 HTML；
  - `data_bindings.supported_kinds` 明确声明组件可消费的绑定类型；
  - ABI 维持 `1.0`；破坏性变更升 ABI 版本并同步 RenderPlan 校验。
- 组件版本固定：`UiDefinition` 组件节点必须写精确 `component_id@version`；发布快照绑定 Registry 版本/package_hash，历史版本读取不漂移（与 PCR-002/003 一致）。

## 4. 关键架构裁定：数据视图统一到 RenderPlan（建议）

> 本项是 REM-005 的核心冲突点，需主控/C 所有者裁定。

- **现状问题**：`RuntimePageHost` 存在 `RenderPlanRenderer` 与 C2 `ListRenderer/FormRenderer/DetailView` 双分支（GAP-UI-02）；预览只走前者，导致数据视图预览/生产不一致；响应式/条件/权限在两条路径语义不同。
- **方案 A（推荐）**：把 C2 列表/表单/详情/主从能力封装为 C 层正式 Registry 组件（或 RenderPlan 节点类型），在 `RenderPlan` 布局树中渲染；`RuntimePageHost` 统一只走 `RenderPlanRenderer`；预览/生产/响应式/条件/权限全部同路径。数据视图参数 JSON 约定由标准组件 props（强类型）替代。
- **方案 B（过渡）**：保留 C2 渲染器，但让 `PreviewPanel` 与 `RuntimePageHost` 都经同一"数据视图适配 + 同一渲染组件"路径，并把数据视图纳入 RenderPlan（即 RenderPlan 承载数据视图组件）。本质仍是方案 A 的组件化实现。
- **禁止方案**：D 层自建列表/表单/详情渲染器；或让预览只模拟 RenderPlan 而生产走另一路径；或用截图/手工比对宣称一致。
- 无论 A/B，验收标准均为：同一 `UiDefinition` + 同一 revision → 预览与生产 `getPlan()` 深度相等，且渲染 DOM 由同一组件树产生（真实浏览器 E2E 验证）。

## 5. Binding / Action 映射方案

### 5.1 Binding

- 标准输出：`views[].data_source` 仅使用 `bqm_query` 或 `readonly_resource`，参数仅 `context`/`literal`；禁止 raw SQL、禁止客户端拼接查询。
- 适配器职责：把 View Model 的实体/查询/筛选/排序/分页/投影映射为 `DataBinding`；字段投影仅包含可读字段（`hidden/write_only` 不投影）。
- C 层补齐（PCR-UI-04）：context 参数解析、filters/selection 传递、`readonly_resource` 加载、绑定数据投影到组件（列表/表单/详情/字段展示）、局部刷新与错误状态映射（forbidden/unauthorized/error）。
- 授权：BQM 查询走服务端授权与字段裁剪；前端不构造越权参数。

### 5.2 Action

- 标准输出：`interactions[].action` 为 `command`（`operation_id@operation_version`）或 `navigation`/`presentation`/`composition`；`submit` 必须绑定 Operation。
- 输入映射：显式 `input_mapping`（`context/literal/form_value/selection`），`record` 来源需 C 支持（PCR-UI-04）；`expected_version` 来自 `record.version`（If-Match 并发控制）。
- 幂等：自动幂等键（`OperationApiAdapter.buildAutoIdempotencyKey`）或 `provided` 模式；超时/未知结果不自动重试，走 `reconcile`。
- 确认：`feedback.confirm` → C 宿主确认弹窗（PCR-UI-04）。
- 权限：`permission_requirements` 仅声明；服务端 403/422 映射为结构化反馈；不把隐藏按钮当安全门。

## 6. 预览与生产一致性方案

必须同时满足五同：

| 维度 | 要求 | 证据/门禁 |
|---|---|---|
| 同 Schema | 预览与生产消费同一 `UiDefinition`（Contract 1.0.0），预览仅克隆+注入测试数据，不修改原文档 | `createPreviewPlan` 单测；`c8` 原文档不变断言 |
| 同 Compiler | 预览 `compileToRenderPlan` → `compileRuntimePlan`；生产 `compileRuntimePlan`；禁止设计器独立编译器 | 代码审查 + `compile.ts` 薄适配单测 |
| 同 RenderPlan | 同一输入+revision 产出 deep-equal `RenderPlan`（含 `components/bindings/interactions/root_layout`）；PC/Mobile 响应式解析后仍 deep-equal | 扩展 `c8` 覆盖数据视图/多视图/条件/权限 |
| 同 Registry | 预览与生产使用同一 Registry 实例/白名单/ABI/props 校验；未知组件/非法 props 两处同拒 | `c8` 负例；`c8-component-extension-boundary` |
| 同绑定与动作解析 | 绑定参数解析、条件求值、Operation 调用/幂等/确认/结果处理共用同一实现；预览仅模拟副作用，不执行真实写入 | 真实浏览器 E2E（生产）+ 预览模拟日志断言 |

- 测试数据注入扩展：表单初值/详情记录/主从子表/列表行/字段权限状态通过显式 `testData` 注入，注入发生在编译前克隆文档上（保持与生产同校验）。
- 后端 `/preview` 若保留，必须改为调用与前端同语义的校验/编译工件，或明确标注为"仅结构校验、非渲染预览"，不得宣称预览一致（PCR-UI-06）。
- 验收禁止用截图证明一致：必须比较 `RenderPlan` 结构（deep-equal）与真实浏览器中的组件/属性/动作/网络请求（Playwright 断言）。

## 7. 9.6 验收清单（草案）

> 对应任务书 9.6；D5 编码完成后逐项以真实 API/PostgreSQL/浏览器验证。

- [ ] **A1 契约**：BusinessModule View Definition 契约冻结；`toUiDefinition` 为唯一适配器；输出通过 `validateUiDefinition` 与 `compileRuntimePlan`。
- [ ] **A2 列表/搜索**：列表视图（列/筛选/排序/分页/行操作）经统一编译链渲染；筛选/搜索仅提交 BQM 允许参数；BQM 授权拒绝（字段/记录）明确展示，不泄露。
- [ ] **A3 表单**：表单视图字段/分组/校验/条件显示正确；提交必须绑定 Operation（无绑定显式失败且不发写请求）；409/422/403 反馈正确；不调用 A2 直写接口。
- [ ] **A4 详情**：详情视图只读字段/分组/关联（project/exists）正确；Hidden/WriteOnly 不渲染；Masked 遵循服务端返回。
- [ ] **A5 主从表**：表单子表增删/校验/提交 `children`；单一 Operation 聚合原子写入（依赖 PCR-002/003）；失败回滚可见。
- [ ] **A6 PC/Mobile**：同一逻辑视图在 1280/375 下 RenderPlan 仅展示差异（绑定/交互一致）；移动端降级/触控目标生效；表单/详情/列表均有明确移动端呈现，不以简单卡片冒充完整能力。
- [ ] **A7 组件属性**：组件 `component_id@version` + props 经 Registry/ABI/props_schema 校验；未知组件/非法 props/未知 ABI 在预览与生产同拒并给结构化诊断。
- [ ] **A8 数据绑定**：bqm_query/readonly_resource、context/literal 参数、分页/排序/筛选/selection 按契约生效；字段投影受权限约束。
- [ ] **A9 动作绑定**：click/submit/row_action（及批准的其它触发）→ Operation 固定版本；幂等/If-Match/超时/outcome_unknown/reconcile/确认/结果处理生效；权限需求仅声明，服务端裁决。
- [ ] **A10 条件显示**：节点 `visible_when`、`display_rules`、交互 `condition` 在运行时正确求值；表达式引用未注册/不支持类型显式失败；无脚本/源码执行。
- [ ] **A11 权限控制**：字段权限状态（hidden/readonly/masked/write_only）标准通道映射；前端仅展示；服务端 A3/BQM 兜底验证（越权请求被拒，不靠前端隐藏）。
- [ ] **A12 组件扩展**：内置组件扩展走 C 评审/白名单/版本管理；verified_package 仅经 verifier；禁止 external；无第二 Registry。
- [ ] **A13 设计器预览**：预览与生产同 Schema/Compiler/RenderPlan/Registry/绑定与动作解析；同一定义 PC/Mobile `RenderPlan` deep-equal；数据视图/表单/详情/主从均可预览（同路径）。
- [ ] **A14 生产运行**：已发布 UI 工件只读读取（非管理草稿）；版本绑定精确（UiDefinition/Registry/ABI/Operation）；历史版本读取不漂移；普通用户不能读草稿；无第二套 UI Runtime/Renderer。
- [ ] **A15 真实 E2E**：Playwright 真实浏览器 + 真实 API/PostgreSQL：从 D 设计→保存→发布→C 正式渲染→授权 BQM 查询→Operation 提交（含主从/权限拒绝/错误可见/移动端）；断言 RenderPlan 与网络请求，不以截图替代。

## 8. 风险与待主控裁定

1. **是否准备建独立渲染器**：现状没有独立 module-runtime，但 `RuntimePageHost` 的双渲染分支是事实上的第二路径；若不裁定统一到 RenderPlan，D5 极易被迫在 D 层再建渲染器（明确禁止）。**建议主控在 Gate R0 明确方案 A**，并把 PCR-UI-02/03 列为 D5 前置。
2. **Schema 演进 vs 兼容**：新增 View Model/字段权限/条件求值/多视图可能触及 Contract 1.0.0；必须按 PCR 流程增量扩展，保持旧 `UiDefinition` 兼容，不擅改权威 Schema（PCR-004 原则）。
3. **发布链路依赖**：已发布 UI 只读工件依赖 PCR-002/003/004 批准与实现；未批准前 D5 不得宣称生产可用。
4. **后端校验对齐**：前端 `compileRuntimePlan` 与服务端 `UiDefinitionValidator` 能力不一致，发布门禁需统一（建议服务端调用等价校验或发布前以统一编译器为准）。
5. **陈旧构建产物**：`BusinessModule.*.dll` 无源码；D 层重建前清理/确认，避免误判基线能力。
6. **安全边界**：管理面/运行面未分离（`PlatformAdminPolicy` 覆盖管理端点，运行时读管理接口）；在 PCR-001/004 授权边界解决前，不开放普通用户/生产运行。
