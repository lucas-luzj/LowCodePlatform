# PCR-004 UI Definition 集成契约

## 1. 目标链路

```text
BusinessModuleDefinition（D 层，基线未建）
          ↓  适配器（D5 必须实现，唯一入口）
       View Model（列表/搜索/表单/详情/动作/权限状态）
          ↓  映射
       UiDefinition（C 层 Contract 1.0.0，已存在）
          ↓  compileRuntimePlan（唯一权威编译器）
       RenderPlan（RenderPlan 1.0.0 / ABI 1.0）
          ↓  RenderPlanRenderer + 组件 Registry + InteractionRuntime + 响应式解析
     C 层 UI Runtime
          ↓
        页面（PC / Mobile）
```

**基线事实**：仓库当前不存在 `BusinessModuleDefinition` 模块定义层（无 `BusinessModule.*` 后端工程/契约，D 层已回滚）。
本次交付的是 C 层统一编译管线（`compileRuntimePlan`）与下列映射契约；D5 重建时必须复用该管线与 `RenderPlanRenderer`，
**不得新建第二套模块渲染器/第二套 RenderPlan**。

## 2. 映射契约（BusinessModuleDefinition → UiDefinition）

| View Model 概念 | UiDefinition 落点 | 运行时消费 |
|---|---|---|
| 页面标识/标题 | `page_id`、`title`、`version`、`route`、`navigation` | `RenderPlan.page_id/page_title/revision` |
| 列表视图 | `views[].view_id`、`views[].layout`（`grid`/`stack` + `data.data_list` 组件） | `RenderPlan.root_layout` + `RenderPlanRenderer` |
| 搜索/筛选 | `views[].data_source.parameters`（`bqm_query` + literal/context 参数）与列表组件列配置 | `ResolvedBinding.parameters` → `BqmQueryAdapter` 构造 BQM 请求 |
| 表单 | 表单视图布局（`core.input`/`core.select`/`core.date_picker` 等）+ `interactions` 的 `submit` 触发命令 | `FormRenderer` 经 `InteractionRuntime` 调用 Operation，不直写业务记录 |
| 详情 | 详情视图布局（`data.field_display` 等只读组件）+ `data_source` 绑定 | `DetailView` 经 BQM 只读查询加载 |
| 组件属性 | 组件节点的 `component.component_id/version/props` | Registry 解析 + `props_schema` 校验，写入 `RenderPlan.components` |
| 数据绑定 | `views[].data_source`（`bqm_query` 或 `readonly_resource`，含 `parameters/pagination/sort/selection`） | `ResolvedBinding[]`；运行时由数据源适配器加载，不绕过 BQM/Operation 授权 |
| 事件绑定 | `interactions[].trigger`（`click`/`submit`/`row_action` 等 + `source_node_id`） | `InteractionRuntime` 触发器匹配 |
| 动作绑定 | `interactions[].action`（`command` 绑定 `operation_id@version`、`navigation`、`presentation` 等） | `OperationApiAdapter` / 导航回调；权限由服务端 Operation 最终裁决 |
| 条件显示 | 布局节点 `visible_when`（`expression_id`/`expression_version`）与 `presentation.display_rules` | `RenderPlan.root_layout` 保留；表达式解析在 D/C 扩展中按引用校验，禁止可执行源码 |
| 字段权限状态 | `data_source.parameters` 可携带 `field_permissions`（只读展示状态，如 `hidden`/`readonly`/`masked`）；**最终裁决在 BQM/A3** | 服务端已裁剪/脱敏；C 层只呈现服务端结果，不做权限裁决 |
| PC 布局 | 节点 `responsive` 覆盖（`lg`/`xl` 断点 props/columns/span/priority） | `resolveResponsivePlanDetailed` |
| Mobile 布局 | 节点 `responsive` 覆盖（`sm`/`md`）与移动端降级（横向 stack→纵向、grid→单列、列表→卡片） | 同一 `resolveResponsivePlanDetailed`（PC 375/1280 共享） |
| 动作/权限需求 | `interactions[].permission_requirements`（声明式，仅 UI 提示/校验参考） | 服务端授权为准；不替代 A3 |

### 2.1 字段权限状态边界

- C 层**不负责**业务数据权限最终裁决：`UiDefinition` 中可声明字段展示状态/只读提示，但服务端 BQM 查询结果已按
  A3 字段策略裁剪/脱敏（见 `BQM-AUTHORIZATION-ASSESSMENT.md`），Operation 写入按 A3 写用途裁决。
- 若服务端返回 `QUERY_FIELD_FORBIDDEN`/`QUERY_FIELD_USAGE_FORBIDDEN`，数据适配器映射为 `forbidden` 状态并展示明确错误，
  不通过前端隐藏字段替代服务端控制。

## 3. 统一编译与校验（已实现）

- 唯一权威入口：`src/frontend/src/ui-runtime/page-host/compile.ts#compileRuntimePlan`。
  - `validateUiDefinition`（Schema Contract 1.0.0）；
  - `parseInteractionDefinition`（交互契约）；
  - `resolveComponent(componentId, version, SUPPORTED_RUNTIME_ABI)` + `validateProps`（Registry/ABI/props）；
  - `buildResolvedComponents`（registry_key/abi_version/package_hash）；
  - `buildBindings`（bqm_query/readonly_resource）；
  - `validateRenderPlan`（RenderPlan 1.0.0 与 ABI 校验）。
- 设计器侧 `designer/workbench/compile.ts#compileToRenderPlan` 已改为薄适配层委托该编译器（仅附加设计器引用解析/深度诊断）。
- 预览侧 `designer/preview/plan.ts#createPreviewPlan` 在克隆的 UiDefinition 上注入测试数据后调用同一编译链。
- `PreviewPanel.vue` 与 `RuntimePageHost.vue` 均经同一编译入口与同一 `RenderPlanRenderer`；不存在第二套渲染器。

## 4. D5 必须遵守的约束

1. 模块定义→View Model→UiDefinition 的映射必须是**唯一适配器**，输出标准 `UiDefinition`（Contract 1.0.0），
   不扩展私有页面 JSON。
2. 模块工作区/列表/表单/详情必须经 `compileRuntimePlan` → `RenderPlanRenderer` 渲染；禁止新建模块专用渲染器、
   第二套组件 Registry 或第二套响应式解析。
3. 动作必须映射为 `InteractionDefinition` 的 `command`（绑定 Operation ID/版本），无 Operation 的表单提交必须显式失败，
   不得回落到直接写业务记录。
4. 模块定义发布快照需精确绑定 UiDefinition/Registry/ABI 版本，历史版本读取不漂移（与 PCR-002/003 契约一致）。
5. 字段权限状态仅作展示提示，数据读取/写入授权仍由 BQM/Operation 服务端执行。

## 5. 未覆盖/待建项

- 基线无 `BusinessModuleDefinition` 层与自动生成 UiDefinition 的适配器（D5 重建范围）；本次未伪造模块定义→UiDefinition 的自动生成器。
- 条件表达式解析器为声明式引用（`expression_id`/`expression_version`），实际求值由后续规则/表达式系统（D 层）提供；
  C 层仅校验引用与透传，不执行任意脚本。
