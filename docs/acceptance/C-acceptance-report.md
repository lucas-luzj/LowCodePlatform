# 阶段 C 纵向集成验收报告（C7-01）

- **阶段**：阶段 C（UI Runtime 与可视化设计器）— C7-01 纵向集成、app-shell 路由接线、前端端到端测试与验收
- **契约基线**：
  - UI Definition：`ui-definition-contract 1.0.0`（`schema_version = 1.0.0`）
  - Render Plan：`render-plan-contract 1.0.0`（`plan_version = 1.0.0`）
  - Component Manifest / ABI：`component-manifest` + `supported_runtime_abi = 1.0`
  - Interaction Runtime：C3-01 Interaction Definition / 动作 ABI（C3 类型与校验器）
- **运行环境**：
  - OS：Windows 11
  - Node：`v22.23.4`；npm：`10.9.9`
  - Vue：`3.5.48`；Vite：`6.4.6`；Vitest：`3.2.7`；TypeScript：`5.8.3`
  - 测试环境：`vitest` + `@vue/test-utils` + `jsdom`（无真实浏览器）
- **验收日期**：2026-12-28
- **准入结论**：**前端 C-7 集成范围 GO（带已知限制）** — 前端 `typecheck / lint / test / build` 全部门禁通过；纵向链路（设计 → 保存 → 运行时渲染 → Operation 交互）、RuntimePageHost 对 List/Form/Detail 数据绑定的真实挂载、审批任务入口（`#/tasks`，Mock/契约级）与路由/状态/安全测试通过。真实浏览器 Playwright E2E、真实后端/PG 联调与端到端审批仍未在本次范围完成，详见「已知限制」。

---

## 1. 全量构建与测试结果

### 1.1 前端门禁（真实运行）

| 门禁项 | 结果 |
|---|---|
| `npm run typecheck`（`vue-tsc --noEmit`） | **通过**（退出码 0，0 错误） |
| `npm run lint`（`eslint .`） | **通过**（退出码 0，0 错误 0 警告） |
| `npm run test`（`vitest run`） | **35 个测试文件 / 326 项测试通过 / 0 失败 / 0 跳过** |
| `npm run build`（`vue-tsc --noEmit && vite build`） | **通过**（219 modules transformed，2.37s；存在 chunk >500 kB 的非阻断提示） |

构建产物（`src/frontend/dist`）：

| 产物 | 大小 | gzip |
|---|---|---|
| `dist/index.html` | 0.41 kB | 0.30 kB |
| `dist/assets/index-B7ll04nM.css` | 49.76 kB | 7.34 kB |
| `dist/assets/index-Dwkd-asv.js` | 509.21 kB | 152.11 kB |
| `dist/assets/index-Dwkd-asv.js.map` | 2,131.32 kB | — |

测试增长：
- 基线（C0–C6）：29 个测试文件 / 293 项通过
- 首轮 C7：4 个测试文件 / 17 项通过（`c7-page-host` 8、`c7-vertical-flow` 2、`c7-app-shell-routing` 4、`c7-security` 3）
- 本次补齐 C7 缺口：2 个测试文件 / 16 项通过
  - `tests/c7-tasks.test.ts`：9 项（审批任务 API 契约 + 入口页面/路由）
  - `tests/c7-data-bindings.test.ts`：7 项（List/Form/Detail 真实挂载 + 诊断/安全）
- 合计：**35 个测试文件 / 326 项通过，既有 310 项零回归**

### 1.2 后端与集成测试说明

- 本次任务**未修改任何后端 C# 文件**、`definitions/**`、`database/**`、`package.json`、`package-lock.json`，因此未执行后端构建/全量测试，也无需后端回归。
- 后端 `tests/Ui.IntegrationTests/UiDefinitionApiTests.cs` 共含 14 个 `[Fact]` 测试方法（静态计数），但运行依赖 `PG_TEST_CONNECTION_STRING` 环境变量；本次执行环境该变量**未设置**，故**未运行** `Ui.IntegrationTests`，不在此声明其通过数。需由主控在具备本机 PostgreSQL 的环境中运行 `dotnet test tests/Ui.IntegrationTests/Ui.IntegrationTests.csproj` 并归档结果。
- 前端 C7 测试使用 mock `fetch` / 注入 fake API 客户端与 fake data source，**未连接真实后端或 PostgreSQL**；测试通过不等于后端集成测试通过。

---

## 2. 交付物与变更清单

### 2.1 新增（允许范围）

- `src/frontend/src/ui-runtime/page-host/`
  - `types.ts`：RuntimePageHost 公开类型（状态、viewport、数据源桥接、编译结果、暴露 API）
  - `compile.ts`：`compileRuntimePlan()`，复用 `shared/contracts` 校验器、Component Registry（Manifest/ABI/props_schema）与 C3 `parseInteractionDefinition`，将 UI Definition 编译为 Render Plan；任意 error 诊断拒绝产出 plan
  - `bindings.ts`：`applyBindingDataToPlan()` / `normalizeBindingRows()`，将注入数据源结果投影到 `data.data_list` 行数据
  - `RuntimePageHost.vue`：运行时页面宿主（加载/空/未保存/错误/校验失败/401/403 状态、响应式解析、Renderer 渲染、InteractionRuntime + OperationApiAdapter 交互、成功/拒绝/失败/OutcomeUnknown 反馈、reconcile 入口）
  - `index.ts`：模块导出
- `src/frontend/src/app-shell/views/DesignerRouteView.vue`：`#/designer/{appCode}/{pageId}` 路由视图（GET 加载、404 空白页 revision=0、PUT 保存、409 冲突保留本地不覆盖、401/403 提示）
- `src/frontend/src/app-shell/views/RuntimeRouteView.vue`：`#/runtime/{appCode}/{pageId}` 路由视图（PC/手机视口切换、刷新、跳转设计器）
- `src/frontend/src/shared/api-client/workflow-task-api.ts`：`WorkflowTaskApiClient`（`listTasks/claim/complete/reject/transfer`，复用 ApiClient 的认证头、X-Correlation-Id、部门上下文、超时与 401/403/404/409/422 错误信封解析）
- `src/frontend/src/ui-runtime/page-host/data-view-adapters.ts`：`adaptPageDataViews()` 等视图适配器，将 UI Definition 的 `views/data_source/layout` 映射为 C2 `ListDefinition` / `FormDefinition` / `DetailDefinition`，不硬编码业务字段，无法识别时返回结构化诊断
- `src/frontend/src/app-shell/views/TasksRouteView.vue`：`#/tasks` 审批任务入口视图（待办列表、状态筛选、认领/完成/拒绝/转交、加载/空/错误/403/409/成功反馈、完成后刷新）
- `src/frontend/tests/c7-page-host.test.ts`
- `src/frontend/tests/c7-vertical-flow.test.ts`
- `src/frontend/tests/c7-app-shell-routing.test.ts`
- `src/frontend/tests/c7-security.test.ts`
- `src/frontend/tests/c7-tasks.test.ts`
- `src/frontend/tests/c7-data-bindings.test.ts`
- `docs/acceptance/C-acceptance-report.md`（本报告）

### 2.2 修改（允许范围）

- `src/frontend/src/app-shell/router.ts`：保留既有 `appRoutes` 列表与基础路由（`/`、`/runtime`、`/designer`）兼容，新增动态 hash 路由 `designer_page` / `runtime_page`，以及 `#/tasks` 与 `#/tasks/{appCode}`（`name: 'tasks'`，`appCode` 段格式校验/解码；不改动既有 `appRoutes` 数组以保持既有测试兼容）
- `src/frontend/src/app-shell/App.vue`：顶层导航 + 路由视图接线（Home / TasksRouteView / DesignerRouteView / RuntimeRouteView / PlaceholderView）、顶部导航新增“审批任务”入口、主题切换（`applyTheme`）、`onErrorCaptured` 错误边界、可选 API/运行时/任务客户端注入
- `src/frontend/src/app-shell/views/HomeView.vue`：补充 `#/tasks` / `#/tasks/{appCode}` 审批任务入口链接与环境状态
- `src/frontend/src/shared/api-client/index.ts`：导出 `workflow-task-api`
- `src/frontend/src/ui-runtime/page-host/RuntimePageHost.vue`：接入 `adaptPageDataViews`，按视图类型真实挂载 `ListRenderer` / `FormRenderer` / `DetailView`，支持注入 `dataSources.list/form/detail` 或默认 `HttpListDataSource` / `RecordFormDataSource` / `HttpDetailDataSource`；表单提交仅经 `onSubmit` 调用正式 Operation API（不写 A2 records）；适配失败/无数据源显示诊断占位；保留既有 binding 投影与 `loadBinding` 行为
- `src/frontend/src/ui-runtime/page-host/index.ts`：导出数据视图适配器与类型

### 2.3 未修改（红线遵守）

- 后端 `src/backend/**`、`tests/**` 后端测试：0 修改
- `definitions/**`、`database/**`：0 修改
- `src/frontend/package.json`、`package-lock.json`：0 修改
- `src/frontend/src/shared/api-client/api-client.ts`、`ui-definition-api.ts`：0 修改（仅新增 `workflow-task-api.ts` 并在 `index.ts` 导出）
- `src/frontend/src/ui-runtime` 其他子目录（`list/form/detail/renderer/components/data-adapters/interaction-runtime/responsive` 等）与 `designer/**`：0 修改（只读复用，未发现需要越界修复的 C2 组件 bug）
- 既有测试文件：0 修改

---

## 3. 公开 API / 路由

### 3.1 RuntimePageHost（`ui-runtime/page-host`）

- 组件：`RuntimePageHost`（`RuntimePageHost.vue`）
  - Props：`appCode`、`pageId`、`apiClient?`、`uiDefinitionApiClient?`、`viewport?`（`'pc' | 'mobile' | number | { width, height? }`）、`principal?`（`{ user?, department? }`）、`context?`（InteractionContext：`record/form/selection/page/user/department`）、`dataSources?`（`{ loadBinding?, list?, form?, detail? }`）、`statusChecker?`、`routeParams?`、`allowedPageIds?`、`allowedRoutePaths?`
  - 事件：`loaded`、`interaction-result`、`navigate`、`refresh`、`diagnostic`、`error`
  - 暴露：`pageId`、`revision`、`viewport`、`plan`、`status`、`diagnostics`、`load()`、`refresh()`，以及 `getPageId/getRevision/getStatus/getViewport/getPlan/getDefinition/getDiagnostics/getBindingStates/getInteractionContext/getFeedback`
  - 状态值：`idle | loading | ready | empty | unsaved | invalid | error | unauthorized | forbidden`
- 纯函数：`compileRuntimePlan(document, options?)`、`applyBindingDataToPlan(plan, states)`、`normalizeBindingRows(data)`、`adaptPageDataViews(definition, options?)`、`dataViewKindLabel(kind)`
- 数据绑定挂载：对识别出的列表/表单/详情视图，使用 `dataSources.list/form/detail` 或默认 `HttpListDataSource` / `RecordFormDataSource` / `HttpDetailDataSource`（BQM Query / 只读资源）提供数据；列表走 BQM 服务端分页/排序/筛选，表单提交回调仅调用正式 Operation API，详情/关联字段按服务端投影渲染；无数据源/无法识别绑定渲染诊断占位（`DATA_SOURCE_MISSING`、`DATA_VIEW_ENTITY_ID_MISSING`、`DATA_BINDING_UNSUPPORTED` 等）

### 3.2 app-shell 路由

| Hash 路由 | 视图 | 说明 |
|---|---|---|
| `#/` | `HomeView` | 导航、能力说明、环境状态、Design Tokens 预览 |
| `#/runtime` | `PlaceholderView` | 保持既有基础路由兼容（说明与入口提示） |
| `#/designer` | `PlaceholderView` | 保持既有基础路由兼容（说明与入口提示） |
| `#/designer/{appCode}/{pageId}` | `DesignerRouteView` | GET 加载已保存定义；404 创建空白页 `base_revision=0`；PUT 保存携带 `base_revision`；409 显示冲突且不覆盖；校验/预览/模式切换复用 DesignerWorkbench |
| `#/runtime/{appCode}/{pageId}` | `RuntimeRouteView` + `RuntimePageHost` | 渲染已保存页面；PC/手机视口切换；列表/表单/详情数据绑定真实挂载；交互按钮只调用正式 Operation API |
| `#/tasks` | `TasksRouteView` | 审批任务入口：展示当前主体待办 HumanTask（title/instance_id/step_id/status/due_at/priority），状态筛选 Pending/Claimed/Completed/Rejected/Expired/Cancelled，认领/完成（JSON 或 input_schema 表单字段校验）/拒绝/转交；403/409/网络错误明确反馈；按钮可用性仅展示，不代替服务端授权 |
| `#/tasks/{appCode}` | `TasksRouteView` | 同上，携带应用标识用于入口展示（任务列表仍为后端当前主体可见任务接口） |

其他：`resolveRoute()` / `normalizePath()` / `navigate()` / `initRouter()` 保持既有导出；`AppRoute` 新增可选 `params?: { appCode?, pageId? }`。`appRoutes` 数组保持既有三项不变，`#/tasks` 由 `resolveRoute` 解析并在 `App.vue` 顶部导航与 `HomeView` 中提供入口链接。

### 3.3 审批任务 API 客户端（`shared/api-client/workflow-task-api.ts`）

- 类：`WorkflowTaskApiClient`（构造参数支持 `ApiClient`、`WorkflowTaskApiClientConfig` 或 `{ apiClient }`）
- 方法：
  - `listTasks(status?, options?)` → `GET /api/v1/runtime/workflow-tasks`（可选 `?status=`）
  - `claim(taskId, options?)` → `POST /api/v1/runtime/workflow-tasks/{taskId}/claim`
  - `complete(taskId, input?, options?)` → `POST /api/v1/runtime/workflow-tasks/{taskId}/complete`，body `{ input }`
  - `reject(taskId, reason?, options?)` → `POST /api/v1/runtime/workflow-tasks/{taskId}/reject`，body `{ reason }`
  - `transfer(taskId, toPrincipalId, options?)` → `POST /api/v1/runtime/workflow-tasks/{taskId}/transfer`，body `{ to_principal_id }`
- 导出类型/常量：`WorkflowTask`、`WorkflowInstanceDetail`、`WorkflowTaskStatus`、`WORKFLOW_TASK_STATUSES`、`WorkflowTaskApiClientConfig`、`WorkflowTaskApiClientOptions`
- 错误处理：复用 `ApiClient`，服务端错误信封（code/message/correlation_id）映射为 `ApiError`，保留 401/403/404/409/422 的 `status`/`code`/`correlationId`；非法 taskId/空目标主体在本地拒绝且不发起请求

---

## 4. C-0 ~ C-7 验收标准映射

> 测试名称以实际运行输出为准；既有测试为 C0–C6 基线，本次新增 `c7-*` 覆盖 C7 集成要求。

### 4.1 C-0：UI 协议、组件 ABI 与前端工程基线

| 验收标准 | 测试文件 / 测试名 |
|---|---|
| 1. Page/View/Layout/Interaction JSON Schema 固定并有正反样例 | `tests/schemas.test.ts`（`ui-definition.schema.json 使用 Draft 2020-12 且根节点严格`、`样例目录包含四个契约的正反样例`、`ui-definition.valid.json 校验结果符合预期`、`ui-definition.invalid-*.json 校验结果符合预期`） |
| 2. Render Plan 与原始 UI Definition 分离 | `tests/c1-render-plan.test.ts`、`tests/c4-validation-preview.test.ts`（`合法定义编译结果通过 Render Plan 校验`） |
| 3. ABI 版本不匹配拒绝加载，不降级 | `tests/c1-registry.test.ts`（`ABI 版本不匹配的组件被拒绝注册与解析`）、`tests/c1-render-plan.test.ts`（`拒绝 plan_version 与 ABI 版本不匹配`）、`tests/c7-security.test.ts`（编译产物 ABI 断言） |
| 4. 未知组件属性/交互动作/非法绑定产生结构化诊断 | `tests/c1-registry.test.ts`（`未知属性、缺失必填属性被拒绝`、`基础类型、整数、枚举、数组、对象、union 非法值产生结构化诊断`）、`tests/c4-validation-preview.test.ts`（`未知组件、ABI 不兼容与 props_schema 非法均产生可定位 error 诊断`、`非法绑定…`） |
| 5. TypeScript Consumer 读取 .NET 契约样例 | `tests/contracts.test.ts`、`tests/schemas.test.ts` |
| 6. 前端 typecheck/lint/test/build 固定命令 | 本次真实运行：4 项全部通过（见第 1.1 节） |
| 7. API Client 统一处理认证/correlation id/错误码/超时 | `tests/api-client.test.ts`、`tests/c6-ui-api-client.test.ts` |
| 8. UI Definition 不含任意可执行源码字段 | `tests/schemas.test.ts`（`拒绝 SQL 字符串字段与原始表达式字段`）、`tests/c4-validation-preview.test.ts`（`禁止字段与源码/脚本内容产生 error 诊断`）、`tests/c7-security.test.ts`（`运行时编译拒绝包含可执行源码字段/SQL 字段与 Vue 源码字符串的定义`） |

### 4.2 C-1：UI Runtime Renderer 与 Component Registry

| 验收标准 | 测试文件 / 测试名 |
|---|---|
| 1. 固定 JSON Render Plan 渲染页面 | `tests/c1-renderer.test.ts`（`从固定样例 Render Plan 渲染出页面，无需手写业务页面组件`） |
| 2. 未知组件/ABI/非法属性拒绝并可诊断 | `tests/c1-renderer.test.ts`（`未知组件显示明确错误占位并输出结构化诊断`、`ABI 不兼容的 Render Plan 被拒绝并展示诊断`、`非法属性显示错误占位并产生诊断`） |
| 3. 布局树非法/循环/超深拒绝 | `tests/c1-render-plan.test.ts`（`拒绝布局树循环引用`、`拒绝超过深度上限的布局树`、`拒绝超过节点数量上限的布局树`、`拒绝重复节点 id`） |
| 4. 组件不允许执行任意脚本 | `tests/c1-security.test.ts`（`不包含 eval / new Function / 动态 import / v-html 等可执行注入入口`）、`tests/c7-security.test.ts` |
| 5. 组件异常边界与可观测错误 | `tests/c1-renderer.test.ts`（`单个组件抛错被局部错误边界捕获，不影响其他组件与整页`） |
| 6. 键盘可访问性/焦点/禁用状态 | `tests/c1-l1-components.test.ts`（Button/Input/Select/DatePicker/Checkbox/Radio/Tabs/Dialog/Alert 各用例） |
| 7. 每个 L1 组件正常/边界属性单测 | `tests/c1-l1-components.test.ts`、`tests/c1-l2-components.test.ts` |
| 8. Registry 只暴露已注册且版本兼容组件 | `tests/c1-registry.test.ts`（`未知组件与版本不匹配返回结构化诊断且不降级执行`、`内置 L1/L2 组件通过 Manifest 注册且可解析`） |

### 4.3 C-2：动态列表、表单、详情和数据绑定

| 验收标准 | 测试文件 / 测试名 |
|---|---|
| 1. 未硬编码 Entity Definition 驱动动态列表/表单 | `tests/c2-list.test.ts`（`未硬编码 Entity Definition 驱动动态列表` 两条）、`tests/c2-form.test.ts`（`未硬编码 Entity Definition 驱动动态表单`） |
| 2. 列表分页/排序/筛选由 BQM 服务端执行 | `tests/c2-bqm-query-adapter.test.ts`、`tests/c2-list.test.ts`（`buildBqmQuery 分页/排序/筛选与操作符白名单`、`useList 控制器状态与交互`） |
| 3. UI 不请求 Hidden/WriteOnly 字段 | `tests/c2-bqm-query-adapter.test.ts`（`字段权限：Hidden/WriteOnly 不投影，Masked 保留服务端脱敏值`）、`tests/c2-list.test.ts`（`生成 offset 分页、排序与筛选请求，且不包含 Hidden/WriteOnly 字段`）、`tests/c2-detail.test.ts`（`buildDetailQuery 不投影 Hidden/WriteOnly…`） |
| 4. Masked 字段只展示服务端脱敏结果 | `tests/c2-bqm-query-adapter.test.ts`、`tests/c2-detail.test.ts`（`HttpDetailDataSource 通过 BQM Query 加载单条记录并保留 Masked 值`、`只读字段展示、Masked 遵循服务端返回…`） |
| 5. 主从表单正确构造 A2 结构 | `tests/c2-form.test.ts`（`buildRecordPayload 构造 { data, children: { relationshipCode: [...] } }`、`min_rows/max_rows 约束明细增删`） |
| 6. 服务端字段错误映射到控件 | `tests/c2-form.test.ts`（`422 服务端字段诊断按字段路径映射到主表与明细控件`、`FormRenderer 展示服务端字段错误与 409 冲突提示`） |
| 7. 乐观并发冲突明确提示不静默覆盖 | `tests/c2-form.test.ts`（`编辑模式缺少版本信息时按 A-2 契约拒绝提交，不静默覆盖`、`409 冲突明确提示且不覆盖本地值/版本`） |
| 8. 手机端列表卡片呈现 | `tests/c2-list.test.ts`（`窄屏 <768px 切换为卡片视图，宽屏渲染表格`）、`tests/c7-page-host.test.ts`（`PC/手机视口切换：响应式隐藏节点与 DataList 卡片降级生效`） |
| 9. 加载/空/错误/权限/冲突状态 | `tests/c2-list.test.ts`（`loading/empty/error/forbidden/conflict 状态与重试`）、`tests/c2-detail.test.ts`（`加载/成功/空/错误/权限拒绝与重试状态`） |
| 10. 前端不直接访问数据库/无第二数据缓存事实源 | `tests/c2-security.test.ts`（`不引入数据库驱动，list/form/detail 不直接拼接运行时 API 路径`）、`tests/c7-security.test.ts` |

### 4.4 C-3：Interaction Runtime 与 Operation 集成

| 验收标准 | 测试文件 / 测试名 |
|---|---|
| 1. 所有正式业务按钮最终调用 B 的 Operation API | `tests/c3-operation-adapter.test.ts`（`调用正式 Operation API 并携带 URL/body/idempotency_key/If-Match`）、`tests/c7-vertical-flow.test.ts`（完整链路点击按钮断言 `/operations/{id}/execute`） |
| 2. 不存在通过 A2 CRUD 绕过 Operation 的业务状态修改入口 | `tests/c3-security.test.ts`（`不存在绕过 Operation 的 A2 CRUD 写入路径或非 POST 客户端写方法`）、`tests/c7-vertical-flow.test.ts`（断言无 `/records` 调用）、`tests/c7-security.test.ts`（扫描 `page-host`/`app-shell` 无 `/records`） |
| 3. 重复触发按幂等规则处理 | `tests/c3-interaction-runtime.test.ts`、`tests/c3-operation-adapter.test.ts`（`自动幂等键对相同输入稳定复用，不同输入生成不同键`）、`tests/c7-vertical-flow.test.ts`（重复点击不重复请求） |
| 4. Rejected 显示业务原因 | `tests/c3-interaction-ui.test.ts`（`Rejected 显示业务原因…`）、`tests/c7-page-host.test.ts`（`交互结果反馈：Rejected / Failed / OutcomeUnknown 与 403 拒绝均有明确展示`） |
| 5. Failed 提供可恢复反馈与 correlation id | `tests/c3-interaction-ui.test.ts`（`Failed 显示 correlation_id`）、`tests/c7-page-host.test.ts`（failed 反馈断言 `data-correlation-id`/`data-error-code`） |
| 6. OutcomeUnknown 明确告知且不直接重提 | `tests/c3-interaction-ui.test.ts`（`OutcomeUnknown 提供确认入口且不重复提交`）、`tests/c7-page-host.test.ts`（`outcome_unknown` 反馈与确认按钮） |
| 7. 长耗时 Loading/InProgress 状态 | `tests/c3-interaction-ui.test.ts`（`加载态与 InProgress 状态…`、`点击触发 Command，加载中禁用并显示 Loading…`） |
| 8. 无权限由服务端拒绝，前端隐藏/禁用仅辅助 | `tests/c3-operation-adapter.test.ts`（HTTP 403 映射）、`tests/c7-page-host.test.ts`（403 拒绝反馈）、`tests/c7-app-shell-routing.test.ts`（页面 GET 403/401 提示） |
| 9. Input Mapping 只读白名单上下文 | `tests/c3-interaction-runtime.test.ts`、`tests/c3-interaction-schema.test.ts` |
| 10. 未知 action type 拒绝 | `tests/c3-interaction-ui.test.ts`（`未知 action type 拒绝执行并显示诊断`）、`tests/c3-interaction-schema.test.ts` |

### 4.5 C-4：可视化设计器工作台

| 验收标准 | 测试文件 / 测试名 |
|---|---|
| 1. 空白 Page 添加 View/容器/基础组件 | `tests/c4-designer-state.test.ts`（`空白页初始化…`、`通过 DesignerCommand 从空白 Page 添加 View、容器和基础组件`）、`tests/c4-workbench.test.ts`（`布局包含结构树/画布/属性面板/工具栏/诊断区，并支持面板添加…`）、`tests/c7-vertical-flow.test.ts`（空白页 → 添加容器/文本/按钮/属性） |
| 2. 结构树选择/移动/复制/删除 | `tests/c4-designer-state.test.ts`（`结构树命令：复制/删除/上移/下移/重排…`）、`tests/c4-workbench-components.test.ts` |
| 3. 属性面板按 Schema 动态生成 | `tests/c4-workbench-components.test.ts`、`tests/c4-workbench.test.ts` |
| 4. 编辑结果序列化为合法 UI Definition | `tests/c4-designer-state.test.ts`、`tests/c7-vertical-flow.test.ts`（保存 PUT body 断言） |
| 5. 保存后重新加载结构与属性一致 | `tests/c4-designer-state.test.ts`（`序列化后重新 load，结构与属性保持一致`）、`tests/c7-vertical-flow.test.ts`（保存后运行时 GET 重新加载渲染一致） |
| 6. Undo/Redo 可逆且不丢失其他节点修改 | `tests/c4-designer-state.test.ts`（`Undo/Redo 基于命令历史可逆，且不丢失其他节点修改`）、`tests/c4-workbench.test.ts` |
| 7. 非法属性/绑定即时诊断 | `tests/c4-validation-preview.test.ts`、`tests/c4-workbench.test.ts`（诊断定位） |
| 8. 结构树/画布/属性面板状态一致 | `tests/c4-workbench.test.ts`、`tests/c4-workbench-components.test.ts` |
| 9. revision 冲突阻止覆盖并提供冲突信息 | `tests/c4-workbench.test.ts`（`注入保存回调：冲突时阻止覆盖并显示冲突信息…`）、`tests/c7-vertical-flow.test.ts`（`409 保存冲突在界面显示且不覆盖服务器版本`） |
| 10. 不保存 Vue 源码/JavaScript | `tests/c4-validation-preview.test.ts`（`禁止字段与源码/脚本内容产生 error 诊断`）、`tests/c7-security.test.ts` |

### 4.6 C-5：响应式、多端预览与设计质量

| 验收标准 | 测试文件 / 测试名 |
|---|---|
| 1. 同一业务定义 PC/手机运行 | `tests/c5-responsive.test.ts`（`同一业务定义在 PC 与手机端布局不同但绑定与交互语义一致`）、`tests/c7-page-host.test.ts`（`PC/手机视口切换…`） |
| 2. 不同布局但业务语义不分叉 | `tests/c5-responsive.test.ts`、`tests/c5-tokens-preview.test.ts`（`applyTheme … 不修改 UI Definition 与 Operation 语义`） |
| 3. 断点/内容优先级/交互变化定义 | `tests/c5-responsive.test.ts`（断点、级联、span/交互属性变化） |
| 4. 手机无强制横向滚动（专业表格降级策略） | `tests/c5-responsive.test.ts`、`tests/c5-quality-security.test.ts`（`横向滚动风险…`）、`tests/c7-page-host.test.ts`（DataList 卡片降级） |
| 5. 触控区域与焦点状态 | `tests/c5-responsive.test.ts`（`触控区域工具函数返回手机 44px…`）、`tests/c5-quality-security.test.ts`（`点击区域不足…`） |
| 6. 预览与生产 Runtime 共用 Renderer | `tests/c5-tokens-preview.test.ts`（`PreviewPanel 通过 compile → resolveResponsivePlan → RenderPlanRenderer 渲染…`）、`tests/c4-validation-preview.test.ts`（`PreviewPanel 复用 RenderPlanRenderer，支持 PC/手机切换且不触发真实 Operation`） |
| 7. 设计质量检查覆盖项 | `tests/c5-quality-security.test.ts`（溢出、不可见、空容器、横向滚动、点击区域、对比度、表单密度、操作反馈） |
| 8. 主题只影响 Presentation | `tests/c5-tokens-preview.test.ts`、`tests/c7-app-shell-routing.test.ts`（`App … 支持主题切换`） |

### 4.7 C-6：设计器保存、校验、预览与发布边界

| 验收标准 | 测试文件 / 测试名 |
|---|---|
| 1. UI Definition 保存使用 revision/乐观并发 | `tests/c6-ui-api-client.test.ts`（`save 使用 PUT 提交 base_revision 与 definition`、409 冲突映射）、`tests/c7-vertical-flow.test.ts`（PUT body 断言 + 409 冲突不覆盖） |
| 2. 校验结果错误/警告/信息三级 | `tests/c4-validation-preview.test.ts`、`tests/c4-workbench.test.ts`（`data-validation-summary`） |
| 3. 错误包含稳定 code/路径/定位信息 | `tests/c4-validation-preview.test.ts`（诊断 code/path）、`tests/c7-page-host.test.ts`（运行时无效定义诊断 code/path） |
| 4. 无效定义不能进入可运行 Render Plan | `tests/c4-validation-preview.test.ts`（`无效定义不得进入可运行 Render Plan；合法定义编译结果通过 Render Plan 校验`）、`tests/c7-page-host.test.ts`（`无效定义在运行时被拒绝：不渲染业务组件，显示诊断`） |
| 5. Preview 不执行真实业务副作用 | `tests/c4-validation-preview.test.ts`（`PreviewPanel 复用 RenderPlanRenderer…且不触发真实 Operation`、`PreviewPanel 对无效定义显示诊断且不渲染 Renderer；预览测试数据不写回设计器文档`） |
| 6. 引用的 Entity/Query/Operation/Component 可解析且版本兼容 | `tests/c4-validation-preview.test.ts`（`非法绑定：缺失 query/version、SQL 字符串、command 缺失字段与不可解析引用`）、`tests/c1-registry.test.ts`（ABI/版本） |
| 7. 删除/升级组件识别引用页面并报告影响 | `tests/c4-validation-preview.test.ts`（`findComponentReferences 返回引用组件的页面/节点，用于升级或删除影响分析`） |
| 8. 不实现 AI 自动改写直接提交 | 代码范围内无 AI 改写/提交路径；设计器仅通过 DesignerCommand 编辑 |

### 4.8 C-7：C 阶段纵向集成验收（1–10 逐项）

| 序号 | C-7 验收项 | 对应测试文件 / 测试名 | 结论 |
|---|---|---|---|
| 1 | 创建销售订单列表页 | `tests/c2-list.test.ts`（`未硬编码 Entity Definition 驱动动态列表`、`ListRenderer 按不同定义渲染不同表头与数据`）、`tests/c7-vertical-flow.test.ts`（设计器空白页添加组件并保存销售订单页面）、`tests/c7-page-host.test.ts`（`数据绑定由注入的 fake data source 提供，并投影到 data.data_list 行数据`）、`tests/c7-data-bindings.test.ts`（`列表视图挂载 ListRenderer：BQM 分页/排序/筛选与 Hidden/WriteOnly 不投影`、`默认 HttpListDataSource 走服务端 BQM 分页：翻页请求携带 page=2`） | **通过（页面搭建 + RuntimePageHost 真实挂载 ListRenderer + BQM 服务端分页/排序/筛选）** |
| 2 | 创建销售订单详情页 | `tests/c2-detail.test.ts`（`DetailDefinition 解析与查询构造`、`DetailController 与 DetailView 状态与关联渲染`）、`tests/c7-data-bindings.test.ts`（`详情视图挂载 DetailView：展示只读字段与关联数据，Hidden 字段不渲染`、`默认 HttpDetailDataSource 通过 BQM 单条查询加载详情并仅投影可读字段`） | **通过（组件层 + RuntimePageHost 真实挂载 DetailView，含默认 BQM 详情数据源）** |
| 3 | 创建销售订单录入表单 | `tests/c2-form.test.ts`（`FormDefinition 解析与字段类型驱动控件`、`未硬编码 Entity Definition 驱动动态表单`、`必填/格式校验与主从明细`）、`tests/c7-data-bindings.test.ts`（`表单视图挂载 FormRenderer：字段校验通过后通过 onSubmit 调用正式 Operation，不写 A2 records`） | **通过（组件层 + RuntimePageHost 真实挂载 FormRenderer，提交走 Operation）** |
| 4 | 配置客户、商品和订单明细引用 | `tests/c2-form.test.ts`（`buildRecordPayload 构造 { data, children… }`、`min_rows/max_rows 约束明细增删`）、`tests/c2-detail.test.ts`（关联 project/exists 渲染）、`tests/c2-list.test.ts`（关系/字段投影）、`tests/c7-data-bindings.test.ts`（详情 relationships 参数映射为 BQM relationships 投影并在 DetailView 渲染明细） | **通过（组件层 + page-host 详情关联适配；完整多页面引用导航仍由 InteractionRuntime 处理）** |
| 5 | 配置列表筛选、排序和分页 | `tests/c2-list.test.ts`（`生成 offset 分页、排序与筛选请求…`、`cursor 分页携带 cursor 与 page_size`、`排序、筛选与翻页驱动新的 BQM 请求`）、`tests/c7-data-bindings.test.ts`（列表 initial_filters/排序/翻页驱动 BQM 请求） | **通过（组件层 + RuntimePageHost 挂载）** |
| 6 | 配置金额展示和服务端校验反馈 | `tests/c1-l2-components.test.ts`（FieldDisplay 格式化）、`tests/c2-form.test.ts`（`422 服务端字段诊断按字段路径映射到主表与明细控件`、`FormRenderer 展示服务端字段错误与 409 冲突提示`） | **通过（组件层）；Decimal 精度由后端/契约保证** |
| 7 | 配置“保存草稿”与“提交订单”交互；正式业务动作调用 Operation | `tests/c7-vertical-flow.test.ts`（`空白页经设计器添加组件/属性/交互并保存，运行时渲染并点击按钮调用正式 Operation API`）、`tests/c7-page-host.test.ts`（`交互结果反馈：Rejected / Failed / OutcomeUnknown 与 403 拒绝均有明确展示`）、`tests/c3-operation-adapter.test.ts`（`调用正式 Operation API 并携带 URL/body/idempotency_key/If-Match`） | **通过** |
| 8 | 配置审批任务入口（B Workflow 未验收时仅允许 HumanTask Mock/契约测试） | `tests/c7-tasks.test.ts`（`listTasks/claim/complete/reject/transfer 调用后端实际路径、方法与请求体`、`解析 401/403/404/409/422 错误信封并保留 code/status/correlation_id`、`拒绝非法 taskId 且不发起网络请求`、`加载待办任务列表、展示字段并按状态筛选`、`认领/完成/拒绝/转交调用正确 URL、方法与 body，成功后刷新列表`、`无 input_schema 字段时支持 JSON 文本输入完成，并拒绝非法 JSON`、`403/409/网络错误显示明确反馈；按钮可用性仅作展示不代替服务端拒绝`、`列表加载 403 显示无权访问，加载中与空列表状态明确`、`hash 路由 #/tasks 与 #/tasks/{appCode} 解析并在 App 中渲染，首页与顶部导航含入口`） | **已覆盖（HumanTask API 契约 + Mock 页面/路由测试；不声称端到端审批完成）** |
| 9 | 预览 PC 和手机布局 | `tests/c5-tokens-preview.test.ts`（`PreviewPanel … PC/手机布局不同`）、`tests/c4-workbench.test.ts`（预览切换）、`tests/c7-page-host.test.ts`（`PC/手机视口切换：响应式隐藏节点与 DataList 卡片降级生效`）、`tests/c7-app-shell-routing.test.ts`（主题切换） | **通过（vitest+jsdom 视口模拟，非真实浏览器）** |
| 10 | 保存、重新加载并验证定义一致性 | `tests/c7-vertical-flow.test.ts`（PUT body 含 `base_revision=0` + `definition`，运行时 GET 加载同一保存定义并渲染；`409 保存冲突在界面显示且不覆盖服务器版本`）、`tests/c4-designer-state.test.ts`（`序列化后重新 load，结构与属性保持一致`） | **通过** |

---

## 5. 安全与架构审计

| 审计项 | 结论 / 证据 |
|---|---|
| `page-host` / `app-shell` / `workflow-task-api` 无 `eval`、`new Function`、动态 `import()`、`require`、`document.write`、直接 `fetch` | **通过**：`tests/c7-security.test.ts` 扫描 `src/ui-runtime/page-host/**`、`src/app-shell/**` 全部 `.ts/.vue`；`tests/c7-data-bindings.test.ts` 追加扫描 `workflow-task-api.ts`、`data-view-adapters.ts`、`TasksRouteView.vue`、`router.ts`、`App.vue` |
| 无 SQL 字符串拼接/构造 | **通过**：`tests/c7-security.test.ts` 扫描 `page-host`/`app-shell`；`tests/c7-data-bindings.test.ts` 扫描新增任务客户端与适配器；C2 `tests/c2-security.test.ts` 覆盖数据层 |
| 不保存/执行 Vue 源码与脚本字段 | **通过**：`tests/c7-security.test.ts`（编译拒绝 `script`/Vue 源码字段）、`tests/c4-validation-preview.test.ts`、`tests/schemas.test.ts` |
| 按钮/表单提交只调用正式 Operation API，不调用 A2 records CRUD 修改业务状态 | **通过**：`tests/c7-vertical-flow.test.ts` 断言调用 `/api/v1/runtime/applications/{app}/operations/{id}/execute` 且无 `/records` 调用；`tests/c7-data-bindings.test.ts` 表单视图测试断言仅调用 Operation API、注入的 `FormDataSource.create/update` 未被调用且无 `/records` 请求；`tests/c3-security.test.ts` 静态扫描；`tests/c7-security.test.ts` 扫描 `page-host`/`app-shell` 无 `/records` |
| 交互请求头与请求体契约 | **通过**：`tests/c7-vertical-flow.test.ts` 断言 `If-Match: "3"`、`operation_version`、`input`、`target_record_id`、`expected_version`、`idempotency_key`（`f9-itx-` 前缀）及重复点击幂等去重 |
| Hidden/WriteOnly 不投影，Masked 不还原 | **通过（既有 C2/C3 测试）**：`tests/c2-bqm-query-adapter.test.ts`、`tests/c2-detail.test.ts`、`tests/c2-security.test.ts`；本次未修改相关代码 |
| 预览/设计器不触发真实副作用 | **通过**：`tests/c4-validation-preview.test.ts`（PreviewPanel 不触发真实 Operation、预览数据不写回文档）；`DesignerRouteView` 仅调用 `UiDefinitionApiClient` GET/PUT，不调用 Operation |
| 组件 ABI/Manifest/属性校验 | **通过**：`tests/c1-registry.test.ts`、`tests/c1-render-plan.test.ts`、`tests/schemas.test.ts`；`compileRuntimePlan` 复用 `resolveComponent` + `validateProps` + `validateRenderPlan` |
| 运行时无效定义不进入 Renderer | **通过**：`tests/c7-page-host.test.ts`（`data-state="invalid"`，诊断展示，不渲染 `.f9-text`/`.f9-button`） |
| 前端不访问数据库/不引入数据库驱动 | **通过**：`tests/c1-security.test.ts`、`tests/c2-security.test.ts`、`tests/c7-security.test.ts`；无后端/数据库改动 |
| 无客户端自报身份作为授权边界 | **通过**：RuntimePageHost 与 TasksRouteView 不自行判定授权；401/403 完全由服务端响应驱动，操作/任务 403 映射为明确拒绝反馈（`tests/c7-page-host.test.ts`、`tests/c7-tasks.test.ts`）；任务入口页面按钮可用性仅作展示（`data-hint="authorization"`），不替代服务端授权 |
| 认证/部门/correlation id 注入 | **通过**：`tests/api-client.test.ts`、`tests/c6-ui-api-client.test.ts`；`tests/c7-tasks.test.ts` 断言 `WorkflowTaskApiClient` 经同一 `ApiClient` 注入 `X-Api-Key`、`X-Active-Department-Id`、`X-Correlation-Id`；C7 测试使用同一 `ApiClient` |
| 既有测试零回归 | **通过**：既有 310 项全部通过，未修改既有测试文件（新增 2 个 `c7-*` 测试文件 / 16 项） |

---

## 6. 已知限制与后续建议

1. **无真实浏览器 Playwright E2E**：本次 C7 测试基于 `vitest + @vue/test-utils + jsdom`，PC/手机视口通过 `viewport` 宽度/断点与响应式解析验证，未进行真实浏览器渲染、布局溢出、触控尺寸与真实 hash 导航端到端测试；C 阶段门禁要求的 Playwright 或仓库认可的浏览器 E2E 仍需由主控/后续任务补齐。
2. **后端 Ui.IntegrationTests 未在本次运行**：执行环境未设置 `PG_TEST_CONNECTION_STRING`，未运行 `tests/Ui.IntegrationTests`（14 个 `[Fact]`，静态计数）；前端 C7 使用 mock `fetch` / fake API 客户端与 fake data source，未与真实 ASP.NET Core + PostgreSQL 联调。审批任务入口测试同样基于 mock fetch 的后端路径/字段契约，不声称端到端审批已完成。
3. **离线结构校验不查询数据库解析引用**：`compileRuntimePlan` 与设计器默认校验不访问数据库，不解析 Entity/Query/Operation/Expression 的真实存在性（设计器无 resolver 时产生 `UNVERIFIED_*` warning）；Operation 的存在性、版本、权限、前置条件、状态机与并发最终由服务端 Operation API 裁决。
4. **UI Definition 与 C2 定义的字段映射约定**：UI Definition Schema 未新增 C2 定义字段，`RuntimePageHost` 的 `data-view-adapters.ts` 通过 `view.data_source.parameters` 的 literal 参数（如 `entity_id`、`entity_code`、`record_id`、`mode`、`field_permissions`、`hidden_fields`、`write_only_fields`、`filters`、`initial_filters`、`relationships`、`groups`、`children` 等 JSON/CSV 字符串）与 `layout` 中受控组件属性（`data.data_list.columns`、`core.input`/`core.select`/`core.date_picker`/`core.checkbox`、`data.field_display` 等）推导 C2 List/Form/Detail 定义；复杂 C2 定义（主从明细、分组、详情关联）需通过对应 literal JSON 参数提供。该映射为运行时适配，不是独立持久化的 C2 定义存储。
5. **表单提交必须绑定 Operation**：`FormRenderer` 在 RuntimePageHost 中始终注入 `onSubmit`，通过 C3 InteractionRuntime 调用正式 Operation API；若表单视图未声明 `trigger.type='submit'` 交互且未提供 `submit_operation_id/submit_operation_version` 参数，则提交会以 `FORM_SUBMIT_UNBOUND` 失败并提示，不会回退为 A2 records 写入。`FormDataSource` 仅用于只读加载（`load`），默认 `RecordFormDataSource` 的 `create/update` 在 page-host 中不会被调用。
6. **审批任务入口范围**：`#/tasks` 调用后端全局 `/api/v1/runtime/workflow-tasks`（由服务端按当前主体过滤可见任务），`#/tasks/{appCode}` 仅作为入口展示的应用标识，后端接口不接受按应用过滤参数；任务操作的真实授权、候选人校验、并发认领冲突与状态机由服务端 Workflow Runtime 裁决，本次未运行真实后端/PG 联调。
7. **预览使用模拟数据**：`PreviewPanel` 注入 `DEFAULT_PREVIEW_TEST_DATA`，命令交互仅记录模拟日志，不触发真实 Operation；与生产 Runtime 共用 Renderer 与响应式解析，但数据/交互副作用为 mock。
8. **响应式 span/priority 序列化限制（既有 C5）**：`resolveResponsivePlanDetailed` 将 `priority`/`span` 以非枚举属性挂载在 Render Plan 节点上，直接 `JSON.stringify` 会丢失；渲染与 `LayoutNodeRenderer` 读取正常，但若后续需要将响应式解析结果持久化/跨 Worker 传输需改为可序列化结构。
9. **主题切换范围**：`App.vue` 顶栏主题切换调用 `applyTheme` 仅写入 CSS 变量与 `data-f9-theme`，只影响 Presentation；页面定义自身的 `presentation.theme` 不会被运行时自动覆盖或持久化。
10. **Hash 路由限制**：未引入 `vue-router`，动态路由参数通过手写段解析；不支持服务端 history fallback 深链，刷新后依赖 hash；`appCode`/`pageId` 段仅做格式校验，不校验应用/页面是否存在（由 API 404 驱动空白页/未保存状态）。
11. **客户端注入要求**：`RuntimePageHost` 执行 Operation 需要注入 `apiClient`（或通过 `App` 的 `apiClient` prop）；仅注入 `uiDefinitionApiClient` 时可加载/渲染页面，但交互/表单提交会以 `OPERATION_CLIENT_MISSING` 失败提示，数据视图无数据源时显示 `DATA_SOURCE_MISSING` 诊断占位。`TasksRouteView` 需要 `workflowTaskApiClient` 或 `apiClient`，否则显示 `CLIENT_MISSING`。`App` 默认客户端基于当前 origin/环境变量构造，未配置真实认证信息时请求会由服务端 401 拒绝。
12. **构建体积提示**：`vite build` 输出 chunk 大于 500 kB 的非阻断提示（当前单入口未做代码分割）；不影响构建通过，后续可在 Lifecycle 阶段按需引入路由级拆包。

---

## 7. 验收结论

- 前端工程门禁：**GO**（`typecheck`、`lint`、`test` 326/326、`build` 全部通过；既有 310 项零回归）。
- C7 纵向集成核心链路：**GO**（空白页设计 → 保存 PUT（`base_revision` + `definition`）→ 运行时 GET 加载 → Render Plan 编译与渲染 → 列表/表单/详情视图适配并挂载 C2 `ListRenderer`/`FormRenderer`/`DetailView`（注入或默认数据源，BQM 服务端分页/排序/筛选，Hidden/WriteOnly 不投影）→ 点击交互按钮/表单提交调用正式 Operation API（URL/body/idempotency_key/If-Match）→ 成功/拒绝/失败/OutcomeUnknown 反馈 → 409 冲突不覆盖 → 401/403 明确提示 → PC/手机视口切换 → hash 路由切换 → `#/tasks` 审批任务入口（列表/筛选/认领/完成/拒绝/转交、403/409/网络反馈）→ 安全静态扫描）。
- 未完成/需主控跟进：真实浏览器 E2E、后端 `Ui.IntegrationTests` 在 PG 环境执行、真实 ASP.NET Core/PostgreSQL 联调与端到端审批验证。以上均已登记为已知限制，不影响本次允许范围内交付物与自动化门禁结论。
