# PCR-004 渲染管线（唯一权威编译链）

## 1. 管线总览

```text
UiDefinition JSON（Contract 1.0.0）
   │
   ▼  compileRuntimePlan(document, { activeViewId?, revision? })   ← 唯一权威编译器
   │   1. 对象/循环引用检查（LAYOUT_CYCLE_DETECTED / INVALID_DEFINITION）
   │   2. validateUiDefinition（Schema 1.0.0）
   │   3. parseInteractionDefinition（交互 Schema/动作/条件引用）
   │   4. validateLayoutComponents（组件 Registry + ABI 1.0 + props_schema）
   │   5. buildResolvedComponents（registry_key/abi_version/package_hash）
   │   6. buildBindings（bqm_query / readonly_resource + parameters/pagination/sort/selection）
   │   7. 组装 RenderPlan（plan_version 1.0.0、revision、definition_version、root_layout、interactions）
   │   8. validateRenderPlan（RenderPlan 1.0.0 / ABI / 禁止字段）
   │   任一 error 诊断 → ok:false，不产出 RenderPlan
   ▼
RenderPlan
   │
   ├─ RuntimePageHost：applyBindingDataToPlan（仅绑定数据投影）→ resolveResponsivePlanDetailed(width)
   └─ PreviewPanel：createPreviewPlan（克隆 UiDefinition + 注入预览数据 → 同一 compileToRenderPlan）→ resolvePreviewPlan
   │
   ▼
RenderPlanRenderer（LayoutNodeRenderer / ComponentHost / ComponentErrorBoundary）
   + Component Registry（内置白名单/受审核包）
   + InteractionRuntime（click/submit/row_action → OperationApiAdapter / navigation）
   + 响应式解析（resolveResponsivePlanDetailed）
   ▼
页面（PC / Mobile）
```

## 2. 唯一权威编译器：`ui-runtime/page-host/compile.ts#compileRuntimePlan`

- 输入：任意 `unknown` UiDefinition 文档 + `{ activeViewId?, revision? }`。
- 输出：`{ ok:true, plan, diagnostics }` 或 `{ ok:false, diagnostics }`；任何 error 诊断拒绝产出 plan。
- 覆盖：Schema、组件 Registry 解析、ABI 校验、props 校验、绑定解析、交互解析、RenderPlan 版本/ABI 校验。
- 生产 `RuntimePageHost.vue` 直接调用它；`revision` 取已保存 UiDefinition 的 revision，`definition_version` 取文档 `version`。

## 3. 设计器适配层：`designer/workbench/compile.ts#compileToRenderPlan`

- 已删除旧的独立实现（重复的 `collectComponentRefs`、`buildResolvedComponents`、`buildBindings` 与手工 RenderPlan 组装）。
- 现状（`compile.ts:48`）：调用 `compileRuntimePlan` 完成全部编译与校验；仅将 `Diagnostic` 映射为 `DesignerDiagnostic`。
- 设计器专属选项：传入 `resolver`（查询/操作/页面/实体/表达式引用解析）或 `maxDepth` 时，额外调用
  `validateDesignerDocument(..., { designQuality:false })` 校验引用可解析性与布局深度；该检查**不参与** RenderPlan 组装，
  不产生第二套 RenderPlan。
- 导出签名 `CompileToRenderPlanOptions` / `CompileRenderPlanResult` 保持兼容，所有既有调用点（预览、c4/c5 测试）无需改动。

## 4. 预览路径：`designer/preview/plan.ts`

- `preparePreviewDocument`（`plan.ts:73`）：克隆 UiDefinition（原文档不被修改）→ 在活动视图布局上为 `data.data_list` / `data.business_list`
  注入测试数据（`props.rows`，已有 `rows` 时不覆盖）→ 交由 `compileToRenderPlan` → `compileRuntimePlan` 统一校验/编译。
- 不再在编译后的 `RenderPlan.root_layout` 上二次注入，注入结果同样经过 props/RenderPlan 校验。
- 新增显式选项 `injectTestData?: boolean`（默认 `true`；`false` 用于预览/生产一致性验证）。
- `resolvePreviewPlan` 与生产共用 `resolveResponsivePlanDetailed`；`PreviewPanel` 与 `RuntimePageHost` 共用
  `RenderPlanRenderer`、组件 Registry、InteractionRuntime。

## 5. 预览与生产一致性

同一 `UiDefinition` 与 `revision`：
- 编译产物 `RenderPlan`（`root_layout`、`components`、`bindings`、`interactions`、`diagnostics`、`revision`、
  `page_title`、`source.definition_version`）逐字段一致（预览注入测试数据为唯一显式输入差异）。
- 经 PC(1280)/Mobile(375) 响应式解析后的 RenderPlan 逐字段一致；`PreviewPanel` 与 `RuntimePageHost` 挂载后
  `getPlan()` 深度相等（见 `tests/c8-preview-runtime-consistency.test.ts`）。

## 6. 边界与禁止项

- 禁止新增第二套 UiDefinition→RenderPlan 编译器、第二套组件解析/props 校验或第二套 RenderPlan 结构。
- 禁止预览使用简化渲染器/简化校验：无效定义（未知组件、未知 ABI、非法 props、非法交互、非法绑定）在预览与生产均被同一编译器拒绝。
- 渲染器只消费 RenderPlan；数据加载走绑定适配器（BQM/Operation 服务端授权），权限最终裁决不在 C 层。
