# PCR-004 PC / Mobile 布局契约与验证

## 1. 共享响应式解析

预览与生产共用同一实现：`src/frontend/src/ui-runtime/responsive/resolver.ts#resolveResponsivePlanDetailed`。
- `PreviewPanel` → `resolvePreviewPlan(plan, 'pc'|'mobile')` → `resolveResponsivePlanDetailed(plan, 1280|375)`。
- `RuntimePageHost` → `resolveResponsivePlanDetailed(basePlan, viewportWidth)`（`'pc'→1280`、`'mobile'→375`、数值/对象宽度直传）。
- 响应式只改变 Presentation（布局 props/可见性/顺序/展示属性），不修改 `bindings` 与 `interactions`，保证 PC 与 Mobile
  共享同一业务语义与授权上下文。

## 2. 断点与降级规则

- 断点（`shared/design-tokens` 与 `responsive/breakpoints.ts`）：`sm < 480`、`md 768`、`lg 1024`、`xl 1280`；
  设备类别：`mobile < 768`、`tablet 768–1023`、`desktop >= 1024`。
- 节点级 `responsive` 覆盖：按断点匹配并默认向下级联（`cascade:true`），支持 `hidden`、`props`（含 `columns`/`direction`/
  `gap`/`priority`/`span` 等）；显式覆盖优先于移动端基础降级。
- 移动端基础降级（`degradeMobile:true`）：
  - `stack` 横向 → 纵向；
  - `grid` 多列 → 单列，移除超过视口宽度的 `min_column_width`；
  - `flex` 行布局 `nowrap` → `wrap`；
  - `data.data_list` / `data.business_list` 默认 `view_mode` → `cards`（`table` 保持并采用容器内横向滚动，`noForcedHorizontalScroll=true`）；
  - 触控目标最小 44px（`--f9-touch-target-min`），焦点可见样式。
- 断点/设备信息写入 `ResponsiveResolutionInfo`（`breakpoint`、`device`、`isMobile/isTablet/isDesktop`、`appliedOverrides`、
  `hiddenNodeIds`、`tableStrategies`、`noForcedHorizontalScroll`），供宿主/预览的 `data-*` 属性与测试断言使用。

## 3. 视口契约

| 视口 | 宽度 | 断点 | 设备 | 典型行为 |
|---|---|---|---|---|
| PC | 1280 | `xl` | `desktop` | 横向 Stack 保持横向；Grid 保留多列；DataList 保持表格 |
| Mobile | 375 | `sm` | `mobile` | Stack 转纵向；Grid 降为单列；DataList 转卡片；触控目标 ≥44px |

## 4. 验证

- 既有：`tests/c5-responsive.test.ts`（断点/设备、PC 与 Mobile 布局差异且绑定/交互一致）、
  `tests/c5-tokens-preview.test.ts`（PreviewPanel PC/Mobile 渲染、卡片降级、无强制横向滚动）、
  `tests/c4-validation-preview.test.ts`（PreviewPanel PC/手机切换）。
- 新增：`tests/c8-preview-runtime-consistency.test.ts`：
  - 同一 UiDefinition 经预览与生产编译后在 PC(1280)/Mobile(375) 响应式解析的 RenderPlan 深度相等；
  - 挂载 `PreviewPanel` 与 `RuntimePageHost` 后 PC/Mobile 的 `getPlan()` 深度相等；
  - 移动端 `breakpoint=sm`、`device=mobile`、`isMobile=true`，Grid 列数由 3 降为 1。
- 后端与前端全量测试结果见 `TEST-REPORT.md`。

## 5. 边界

- PC/Mobile 仅为同一 RenderPlan 的展示层解析；不得在某一端绕过绑定/交互解析或权限裁决。
- 移动端降级不改变组件 `component_id/version`、绑定 ID、交互定义与动作目标。
