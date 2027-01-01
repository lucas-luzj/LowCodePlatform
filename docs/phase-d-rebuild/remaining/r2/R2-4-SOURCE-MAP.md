# R2-4 UI View Adapter / Runtime 源码映射与实施边界

- 日期：2027-01-01
- 目标协议：REM-UI-001/002/003/006（Batch A）
- 约束：REM-UI-004/005 属 Batch B，不得提前启用。

## 1. 当前实现位置

| 能力 | 当前源码 | 现状 |
|---|---|---|
| BusinessModuleViewDefinition Schema | definitions/schemas/remaining/business-module-view-definition.schema.json | 有冻结 Schema 与 vectors；没有 TypeScript adapter 实现。 |
| 标准 UiDefinition Schema | definitions/schemas/ui/ui-definition.schema.json | 1.0.0；包含 View、Layout、Interaction、Binding。 |
| 前端唯一运行时编译入口 | src/frontend/src/ui-runtime/page-host/compile.ts | compileRuntimePlan 校验 UiDefinition、Registry、Interaction，并生成 RenderPlan。 |
| 组件 Registry | src/frontend/src/ui-runtime/component-registry/* | 当前有 core.*、data.data_list、data.field_display 等；尚未看到 data.business_list、form.form、detail.detail。 |
| 前端 RenderPlan Runtime | src/frontend/src/ui-runtime/renderer/RenderPlanRenderer.vue 与 RuntimePageHost.vue | 现有生产渲染链路；应确认预览和生产都走同一 compileRuntimePlan。 |
| 后端 UI 验证 | Platform.Infrastructure.Ui/UiDefinitionValidator.cs | Schema + 语义校验。 |
| 后端 UI 草稿存储 | Platform.Infrastructure.Ui/UiDefinitionStore.cs | PostgreSQL 草稿、revision、content hash。 |
| 后端 Preview | UiDefinitionStore.CompilePreview | 目前只验证定义并返回原文，Preview.Mock=true；不是 RenderPlan 编译。 |
| Operation 绑定 | UiDefinitionValidator / Operation 版本 Repository | Schema 可表达 operation_id@operation_version；需证明适配器验证精确 published Operation。 |

## 2. 已确认的阻塞

### 2.1 唯一 View Adapter 尚不存在

需要新增纯函数 toUiDefinition(view, resolvedDependencies)；必须由冻结 View Definition + 精确已发布依赖快照产生标准 UiDefinition 1.0.0。适配器不得访问数据库、网络或私有 JSON 参数通道；同输入必须得到字节级确定的标准化输出。

### 2.2 Business semantic components 缺失

当前 Registry 只包含 data.data_list、data.field_display 等基础组件，未实现 REM-UI-003 所列 data.business_list、form.form、detail.detail。不能把旧 ListRenderer/FormRenderer/DetailView 当作新的统一 RenderPlan 组件，也不能在 RuntimePageHost 中保留第二条生产渲染路径。

新增组件必须有 manifest、props_schema、ABI、内置白名单、Vue implementation、事件映射与组件测试；所有事件必须通过 ComponentHost → InteractionHost，不得在组件内直接调用 Operation API。

### 2.3 Query 精确版本绑定依赖尚未冻结

View Schema 中 query_code/query_version 可表达精确引用，但 Query Definition 的持久化/发布契约（REM-BDM-010）属于 Batch B PROPOSED。当前不能证明 query_code@query_version 能解析为不可变已发布查询工件。因此可实现 adapter 的纯转换/校验边界，但依赖 Query 的生产数据绑定必须 fail-closed，不能回退到最新查询或私有 JSON 参数。

### 2.4 Operation 精确版本必须由服务端验证

View actions 包含 operation_id/operation_version。适配器或其受审依赖 resolver 必须验证精确 Operation 版本为 published，并将引用映射为标准 Interaction command；缺版本、草稿、未发布、哈希不一致均拒绝。客户端声明本身不能证明 Operation 存在。

### 2.5 现有后端 Preview 是 Mock

UiDefinitionStore.CompilePreview 当前返回 Mock=true，且不生成 RenderPlan。R1 明确禁止 mock:true 作为预览结果。R2-4 必须确定唯一权威路径：预览和生产都使用 compileRuntimePlan + 同一 Component Registry/ABI/Interaction parser，或把等价编译器移到服务端；不允许保留“后端 mock 预览 + 前端另一套生产编译”两套语义。

### 2.6 条件求值需同源 fail-closed

REM-UI-002 要求 visible_when 与 display_rules 共用 condition resolver，预览/生产语义一致。当前 interaction condition parser 不能自动视为 display_rules/visible_when 的完整统一实现；需要补齐统一解析/求值与失败诊断，并验证未知表达式 fail-closed。

## 3. 建议实施顺序

1. 定义 View Adapter 的输入快照 Contracts：ViewDefinition + exact Entity snapshot + exact Operation snapshot；Query resolver 在 Batch B 未冻结时明确 unavailable。
2. 实现纯函数 adapter 与 vectors：list/form/detail/workspace；字段映射只使用 Entity snapshot 中已发布字段；缺失/隐藏/未知类型拒绝或按协议诊断，不默默丢字段。
3. 实现 data.business_list、form.form、detail.detail manifests/components；统一通过 RenderPlanRenderer 与 InteractionHost。
4. 补齐 visible_when/display_rules 统一 condition resolver，并让预览/生产调用同一编译与条件语义。
5. 移除后端 Mock Preview 结果；管理预览由前端同一 compileRuntimePlan 编译，后端只负责受权读取/保存/校验定义；响应不得声称返回了不存在的 RenderPlan。
6. 实施 REM-UI-006 发布工件/已发布只读端点前，先确认它依赖的 REM-BDM-011/Query/Operation 版本协议均已冻结；未满足则只保留 Draft/Validate/Local Preview。
7. 用真实 API + Playwright 验证预览 RenderPlan 与生产 RenderPlan 深度相等；移动/桌面视口均走同一 Plan。

## 4. 不得做的捷径

- 不得把 Query 绑定的 parameters 塞进自定义 JSON 或扩展字段。
- 不得把未发布 Operation 自动替换为 latest。
- 不得用前端权限提示代替 A3/BQM/Operation 服务端授权。
- 不得在组件中直接调用 Record API 或 Operation API。
- 不得让后端返回 Mock=true 并将其展示为有效预览。
- 不得保留旧 ListRenderer/FormRenderer/DetailView 作为第二条生产渲染链。
- 不得提前实现 REM-UI-004/005 的 Batch B 功能。