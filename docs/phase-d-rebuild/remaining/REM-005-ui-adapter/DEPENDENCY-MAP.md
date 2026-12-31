# REM-005 依赖关系图

> 依据 `CURRENT-STATE.md` 与 `GAP-ANALYSIS.md`。区分"已有依赖（实际代码引用）"与"目标依赖（D5 实现所需接口）"；目标依赖只允许通过 C 层公开导出（`ui-runtime/page-host/index.ts`、`shared/contracts`、`shared/api-client`）或批准的协议端点，**禁止引用 C 内部 Vue 文件/内部 store/内部类**。

## 1. 依赖方向总览

```text
D1 契约（BusinessModule View Definition）
   │ 被依赖
   ▼
D2 设计器 / D5 适配器（唯一入口 toUiDefinition）
   │ 只产出标准 UiDefinition（shared/contracts/types.ts#UiDefinition）
   │ 只调用 C 公开 API：compileRuntimePlan / RenderPlanRenderer / resolveResponsivePlanDetailed
   ▼
C 层契约与运行时（shared/contracts、ui-runtime/*、shared/api-client）
   ├─ Component Registry / ABI / props_schema
   ├─ InteractionRuntime → OperationApiAdapter ──► B 层 Operation Runtime（固定版本 Operation）
   ├─ 数据适配器 → BQM（授权/字段裁剪） ──► A3 字段权限 / 字段脱敏（DefaultFieldMasker）
   ├─ UiDefinitionStore / UiDefinitionEndpoints（管理草稿，当前）
   └─ 已发布 UI 只读工件（待 PCR-UI-06 / PCR-002/003/004 批准）
   ▲
   │ 上游依赖
A3（字段权限状态/授权） · BQM（查询授权/投影） · Operation（写入/主从原子/幂等） · Definition（实体/字段/关系/发布）
   ▲
REM-001 计算字段（D-ADR-003 / PCR-004 查询用途授权）
```

## 2. C 层契约依赖（D5 直接依赖面）

| 依赖项 | 公开入口（文件） | 当前可用性 | D5 使用方式 | 缺口/前置 |
|---|---|---|---|---|
| UiDefinition / RenderPlan / Manifest 类型 | `src/frontend/src/shared/contracts/types.ts`（`UiDefinition` 366-380、`RenderPlan` 416-430、`ComponentManifest` 532-545） | 可用 | 适配器输出 `UiDefinition`；测试断言 `RenderPlan` | 缺 View Model 强类型映射（GAP-UI-01）、字段权限/条件标准字段（GAP-UI-03/05） |
| Schema/语义校验 | `shared/contracts/validators.ts`（`validateUiDefinition` 1170、`validateRenderPlan` 1359、`validateComponentManifest` 1658） | 可用 | 适配器输出后自检；发布前校验 | 节点 `visible_when` 仅结构校验；无 View Model 语义 |
| 唯一编译器 | `ui-runtime/page-host/compile.ts#compileRuntimePlan`（173-259），经 `page-host/index.ts` 导出 | 可用（PCR-004） | 预览/生产均经它；D5 不得自写编译器 | 只编译首视图；不产出条件求值/权限状态（GAP-UI-02/03/05/07） |
| 绑定投影 | `ui-runtime/page-host/bindings.ts#applyBindingDataToPlan` | 仅 `data.data_list` | 数据展示 | 只投影一种组件；不处理权限/表单/详情（GAP-UI-05/06） |
| 组件 Registry | `ui-runtime/component-registry/index.ts`（`resolveComponent`/`validateProps`/`registerBuiltinComponents`） | 可用（白名单/ABI 1.0） | 通过组件节点 `component_id@version` 引用 | 缺业务语义组件/属性扩展（GAP-UI-09） |
| 交互运行时 | `ui-runtime/interaction-runtime/index.ts`（`InteractionRuntime`、`OperationApiAdapter`、`parseInteractionDefinition`） | 可用（click/submit/row_action 经宿主） | `interactions[]` 声明式绑定 Operation | 确认/更多触发未在宿主接线；ConditionRef 无 resolver（GAP-UI-04/12） |
| 响应式解析 | `ui-runtime/responsive/index.ts`（`resolveResponsivePlanDetailed` 395） | 可用（RenderPlan 布局树） | 节点 `responsive` 覆盖 | 不覆盖数据视图渲染器（GAP-UI-08） |
| 渲染器 | `ui-runtime/renderer/index.ts`（`RenderPlanRenderer`/`LayoutNodeRenderer`） | 可用 | 仅消费 RenderPlan | 不求值 `visible_when`/`display_rules`（GAP-UI-03） |
| 页面宿主 | `ui-runtime/page-host/RuntimePageHost.vue`（经 `page-host/index.ts` 导出） | 可用（读管理草稿） | 生产承载页面 | 双渲染路径；读管理接口非已发布工件（GAP-UI-02/10） |
| 数据适配器 | `ui-runtime/data-adapters/index.ts`（`BqmQueryAdapter`、`RecordApiAdapter`、`HttpListDataSource`、`RecordFormDataSource`） | 可用 | 经宿主/数据视图使用 | `RecordApiAdapter` 直写不得用于 D 表单；`readonly_resource` 无实现 |
| UI Definition 客户端 | `shared/api-client/ui-definition-api.ts#UiDefinitionApiClient`（路径 `/api/v1/management/...`，190-192） | 可用（管理面） | 当前 `RuntimePageHost` 加载 | 无已发布只读端点/版本绑定（GAP-UI-10） |
| 设计器预览 | `designer/preview/plan.ts`（`createPreviewPlan`/`resolvePreviewPlan`）、`PreviewPanel.vue` | 可用（RenderPlan 路径） | D2 集成 | 不渲染数据视图；仅注入 data_list rows（GAP-UI-14） |
| 设计器编译薄适配 | `designer/workbench/compile.ts#compileToRenderPlan`（48-77） | 可用 | D2 编译 | 仅引用解析补充；无独立编译器（符合要求） |

## 3. 上游服务端依赖

### 3.1 UiDefinitionStore / UiDefinitionEndpoints

| 接口 | 位置 | 现状 | 对 D5 的影响 | 前置/阻塞 |
|---|---|---|---|---|
| `GET/PUT /api/v1/management/applications/{app}/ui-definitions/{pageId}` | `UiDefinitionEndpoints.cs:35-68` | 管理端草稿；`base_revision` 乐观锁；`PlatformAdminPolicy` | D5 发布前保存/更新草稿可用；生产运行不可用管理接口 | 管理/运行面分离；已发布只读工件（PCR-UI-06） |
| `POST .../{pageId}/validate` | `UiDefinitionEndpoints.cs:70-75, 200-219` | 服务端静态 Schema+语义校验 | 可作保存前结构校验 | 不与前端 Registry/ABI/props 等价（GAP-UI-11） |
| `POST .../{pageId}/preview` | `UiDefinitionEndpoints.cs:77-85, 221-251` | 返回 `mock:true` + 原始 definition，无 RenderPlan | 不能作为真实预览/一致性证据 | 需改为统一编译工件或明确仅结构校验 |
| `ui.ui_definition` 表 | `database/migrations/007_ui_definition.sql` | 单行 `(application_id,page_id)`，status 固定 `draft`；无历史版本/发布指针 | 无发布快照/历史读取 | 发布模型 + 版本快照（PCR-002/003/004、PCR-UI-06） |

### 3.2 A3 字段权限状态

| 依赖项 | 证据 | 现状 | D5 接口需求 | 阻塞 |
|---|---|---|---|---|
| 字段权限枚举 | `ui-runtime/data-adapters/entity-types.ts:28-30`（`hidden/write_only/masked/read/edit`） | C2 展示层使用 | 需要标准通道进入 RenderPlan 组件 props/节点状态 | GAP-UI-05 |
| 服务端脱敏/授权 | `DefaultFieldMasker.cs`、`RecordAuthorizationEvaluator.cs`、BQM `EnsureFieldReadable`（PCR-004 评估） | 已实现/有测试 | 服务端返回的裁剪/脱敏/拒绝为最终事实；前端映射 forbidden/字段状态 | 需契约明确"服务端字段权限状态→前端呈现"映射（PCR-UI-05） |
| 错误码 | `QUERY_FIELD_FORBIDDEN`/`QUERY_FIELD_USAGE_FORBIDDEN`（PCR-004 `BQM-AUTHORIZATION-ASSESSMENT.md`） | 适配器映射 `forbidden` | D5 展示明确错误、不吞掉 | 与权限状态统一 |

### 3.3 Operation 动作

| 依赖项 | 证据 | 现状 | D5 接口需求 | 阻塞 |
|---|---|---|---|---|
| Operation 执行 API | `interaction-runtime/operation-adapter.ts:300-360`（`POST .../operations/{id}/execute`，`operation_version`、`idempotency_key`、`target_record_id`、`expected_version`/`If-Match`） | 可用（PCR-002/003 已交付 create/delete/主从原子写） | 所有动作绑定固定版本 Operation；主从表单提交映射单一聚合 Operation | 需 D3 提供每个业务动作的 Operation 契约（含主从 input/输出） |
| 幂等/超时/reconcile | `runtime.ts`（在途去重、成功缓存、outcome_unknown 阻止重复提交、`reconcile`） | 可用 | 结果处理/反馈/刷新 | 宿主确认弹窗未接线（GAP-UI-12） |
| 权限需求 | `permission_requirements`（parse.ts:789+；c3 测试 373） | 仅声明 | 仅 UI 提示，不替代服务端 | 无需阻塞；需在 D1 契约声明清楚 |

### 3.4 REM-001 计算字段（及 D-ADR-003 / PCR-004 查询用途）

| 依赖项 | 证据 | 现状 | 对 REM-005 的影响 | 接口面 |
|---|---|---|---|---|
| 计算字段统一模型 | `docs/phase-d-rebuild/adr/D-ADR-003-computed-fields.md`；PCR-004 `QUERY-USAGE-AUTHORIZATION.md` §3；`BQM-AUTHORIZATION-ASSESSMENT.md` | 基线无计算引擎；BQM 对计算/聚合字段用途显式拒绝而非忽略（PCR-004 防御性实现）；计算字段权限传播契约待上游 | View Model 字段可能包含计算字段（只读、可能不可筛选/排序/写入）；列表列/详情/表单必须尊重字段能力与权限状态 | D5 适配器需从 REM-001 的字段类型/能力目录获取：字段是否可读/可写/可筛选/可排序/计算类型；不可用字段在适配器阶段拒绝或只读展示；不得在前端自行计算或拼接表达式 |
| 字段类型/能力目录 | PCR-004 `UI-DEFINITION-INTEGRATION.md` §3 提到的 Field Type 描述目录（未完全交付）；`D-ADR-006` | 部分（进程内类型校验；统一目录待 PCR-004 上游） | 组件/格式映射（`widget`/`format`）依赖字段类型目录 | 需要与 REM-001/Definition 对齐"字段类型→C 组件/格式"映射表；在目录冻结前，适配器只支持已批准基础类型 |
| 字段用途授权 | PCR-004 `QUERY-USAGE-AUTHORIZATION.md` | 服务端拒绝/裁剪 | 搜索/筛选/排序参数仅提交允许字段 | D5 不生成未授权字段参数；服务端拒绝时展示明确错误 |

> 与 REM-001 的边界：REM-005 只负责把"计算字段的字段引用/只读能力/权限状态"映射为标准 UiDefinition 展示与绑定参数；不实现计算引擎、不在前端求值、不定义计算字段公式。

## 4. 对其他 REM 工作包的接口面

| 工作包（假定编号，以主控任务书为准） | 与本包的接口 | 本包提供 | 本包需要 |
|---|---|---|---|
| REM-001 计算字段 | 字段能力/类型/权限状态 | 字段在 UI 的展示/只读/绑定映射规则 | 字段能力目录、计算字段权限状态、类型→组件映射 |
| REM-002/003 定义发布/版本（若为 D1/D2 契约/发布） | View Model 契约、发布快照 | UiDefinition 映射规范、版本绑定字段清单（UiDefinition/Registry/ABI/Operation/Query） | 发布快照结构、历史只读读取接口 |
| REM-004 设计器/模块定义（若存在） | `BusinessModuleViewDefinition` 编辑器产出 | 适配器 `toUiDefinition` 的输入契约、诊断码 | 设计器保存前校验入口、领域视图模型 |
| REM-006 业务动作/写入（若为 D3） | Operation 动作契约 | `ViewActionSpec` → `InteractionDefinition(command)` 映射 | 每个动作的 `operation_id@version`、input/output Schema、主从聚合输入 |
| D2 设计器 | 预览/编辑 | 统一编译链调用、预览测试数据扩展方案 | 数据视图预览同路径、属性面板字段/组件元数据 |
| D5 适配器/工作台 | 唯一适配器 | 契约与映射表、诊断码、验收清单 | 本计划批准、PCR-UI-01～06 |
| D6 E2E/验收 | 真实链路 | 9.6 验收清单、RenderPlan 对比用例 | 真实 API/DB 环境、已发布工件、权限主体 |

## 5. 允许/禁止依赖（硬约束）

**允许**：
- D 层依赖 `shared/contracts`（类型/校验器）、`ui-runtime/page-host` 公开导出（`compileRuntimePlan`）、`ui-runtime/responsive`（`resolveResponsivePlanDetailed`）、`ui-runtime/renderer`（`RenderPlanRenderer`）、`shared/api-client`（正式 API 客户端）、`designer/preview`（仅 D2 集成）。
- 通过协议端点读取已发布工件/调用 Operation/BQM。

**禁止**：
- D 层 import C 内部 Vue 文件（如 `RuntimePageHost.vue` 内部函数、`data-view-adapters.ts` 内部私有函数）或复制其实现。
- D 层自建列表/表单/详情/主从渲染器、第二套组件 Registry、第二套响应式解析、第二套编译器。
- D 层使用 `RecordApiAdapter`/`RecordFormDataSource` 直写业务记录；无 Operation 的表单提交必须失败。
- D 层注入 `ComponentPackageVerifier` 或加载外部组件代码。
- 把隐藏按钮/字段当安全门；绕过服务端 BQM/A3/Operation 授权。
- 以截图/手工比对宣称预览与生产一致。

## 6. 阻塞项（Gate R0 状态）

| 阻塞代码 | 内容 | 责任方 | 解除条件 |
|---|---|---|---|
| `BLOCKED: CONTRACT_UNDEFINED` | BusinessModule View Definition 强类型契约及 → UiDefinition 映射规范未冻结（GAP-UI-01） | D1 + C 评审 | PCR-UI-01 批准；D1 契约冻结 |
| `BLOCKED: CONTRACT_UNDEFINED` | 字段权限状态标准通道（GAP-UI-05） | C + A3 | PCR-UI-05 批准 |
| `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | 节点条件求值/表达式供给（GAP-UI-03/04） | C + D | PCR-UI-02 批准 |
| `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | 数据视图统一到 RenderPlan/正式组件、多视图运行时、绑定补齐（GAP-UI-02/06/07/08/09） | C | PCR-UI-03/04 批准并实现 |
| `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | 已发布 UI 只读工件/版本绑定/管理运行面分离（GAP-UI-10） | C + Definition/BDM | PCR-UI-06 + PCR-002/003/004 批准 |
| `BLOCKED: SECURITY_BOUNDARY_UNCLEAR` | 管理面授权边界（继承 D0/PCR-001） | A3/平台管理 | PCR-001 批准 |
