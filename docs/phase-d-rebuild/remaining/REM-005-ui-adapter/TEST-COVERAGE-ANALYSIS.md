# REM-005 测试覆盖分析

> 统计口径：`src/frontend/tests/*.test.ts` 共 37 个文件、`^\s*it(` 共 304 处（源码静态计数，未在本轮执行测试）；后端 `tests/Ui.IntegrationTests/UiDefinitionApiTests.cs` 14 个 `[Fact]/[Theory]`；E2E `e2e/tests/e2e.spec.ts` 4 个 `test()`。本轮 Gate R0 只读，未运行测试、未改测试。

## 1. 现有测试清单（与 UI 适配相关）

### 1.1 前端 vitest

| 文件 | 用例数（静态） | 覆盖主题 | 与 REM-005 相关性 |
|---|---|---|---|
| `contracts.test.ts` | 5 | 契约类型/常量/常量一致性 | 高（Schema 基线） |
| `schemas.test.ts` | 10 | JSON Schema 合法/非法样例（含 UI samples） | 高 |
| `c1-l1-components.test.ts` | 11 | L1 内置组件渲染 | 中 |
| `c1-l2-components.test.ts` | 10 | L2 组件（DataList/FieldDisplay/Pagination/状态组件） | 高 |
| `c1-registry.test.ts` | 12 | Registry 注册/解析/ABI/props | 高 |
| `c1-render-plan.test.ts` | 10 | RenderPlan 校验/解析 | 高 |
| `c1-renderer.test.ts` | 12 | RenderPlanRenderer/LayoutNodeRenderer/ComponentHost | 高 |
| `c1-security.test.ts` | 3 | 禁止源码/SQL/外部组件 | 高 |
| `c2-bqm-query-adapter.test.ts` | 15 | BQM 请求构造/授权错误映射 | 高 |
| `c2-list.test.ts` | 15 | 列表定义解析/渲染/分页排序筛选/卡片降级/行操作 | 高 |
| `c2-form.test.ts` | 15 | 表单定义/控件/条件显示/子表/校验/409/422/直写路径 | 高 |
| `c2-detail.test.ts` | 8 | 详情定义/查询投影/权限隐藏/关联/状态 | 高 |
| `c2-security.test.ts` | 5 | 数据适配器安全边界 | 中 |
| `c3-interaction-schema.test.ts` | 15 | 交互 Schema 解析/非法样例 | 高 |
| `c3-interaction-runtime.test.ts` | 14 | Operation 调用/幂等/重试/结果/权限/条件/导航/组合 | 高 |
| `c3-interaction-ui.test.ts` | 6 | use-interaction/InteractionHost 确认/反馈 | 高（但生产宿主未用） |
| `c3-operation-adapter.test.ts` | 8 | Operation API 适配/超时/响应解析 | 高 |
| `c3-security.test.ts` | 4 | 交互安全边界 | 中 |
| `c4-designer-state.test.ts` | 11 | 设计器 store/命令/历史 | 中 |
| `c4-validation-preview.test.ts` | 8 | 设计器校验/预览/PC手机/无效定义 | 高 |
| `c4-workbench*.test.ts` | 8 | 设计器工作台/组件 | 中 |
| `c5-responsive.test.ts` | 7 | 断点/设备/PC-Mobile 语义一致/降级/视口 | 高 |
| `c5-tokens-preview.test.ts` | 5 | 设计令牌/预览 PC/Mobile/卡片 | 高 |
| `c5-quality-security.test.ts` | 11 | 质量/安全规则 | 中 |
| `c6-ui-api-client.test.ts` | 10 | UI Definition API 客户端（保存/冲突/校验/预览） | 高 |
| `c7-page-host.test.ts` | 8 | 宿主加载/状态/无效定义/绑定投影/PC-Mobile/交互反馈 | 高 |
| `c7-data-bindings.test.ts` | 7 | 数据视图挂载（List/Form/Detail）/BQM 分页/Operation 提交/权限隐藏/诊断 | 高 |
| `c7-vertical-flow.test.ts` | 2 | 设计→保存→运行时渲染→Operation 交互；409 冲突 | 高 |
| `c7-security.test.ts` | 3 | 运行时安全 | 中 |
| `c7-app-shell-routing.test.ts` | 4 | 应用壳路由 | 中 |
| `c7-tasks.test.ts` | 9 | 任务中心 | 低 |
| `c8-component-extension-boundary.test.ts` | 7 | 组件扩展边界（白名单/verifier/external/ABI/network） | 高 |
| `c8-preview-runtime-consistency.test.ts` | 4 | 预览/生产 RenderPlan deep-equal；面板挂载一致；测试数据注入；未知组件/ABI/props 同拒 | 高 |
| 其它（`api-client`/`app-shell`/`security`） | 22 | 基础客户端/壳/安全 | 低-中 |

### 1.2 后端与 E2E

| 测试 | 覆盖 | 局限 |
|---|---|---|
| `tests/Ui.IntegrationTests/UiDefinitionApiTests.cs`（14） | 管理端 GET/PUT/validate/preview、`base_revision` 冲突、校验错误、权限 | 仅管理端草稿；无发布/已发布读取/历史版本；preview 为 mock 回显 |
| `e2e/tests/e2e.spec.ts`（4） | PC 身份进入已发布模块创建记录并执行 Operation 一次；审批；禁止身份不能读/改/执行/推进；Mobile 模块卡片渲染且 Operation 可用 | 针对 C 层既有页面（非 BusinessModule→UiDefinition 适配）；无主从/条件显示/字段权限状态/多视图/预览对比 |

## 2. 按 9.4 能力清单的覆盖矩阵

| 能力 | 已有覆盖 | 缺口（需新增测试） |
|---|---|---|
| List | `c2-list` 全量；`c7-data-bindings:297`（宿主挂载 ListRenderer）；`c8` 仅 data.data_list 预览注入 | 无"BusinessModule 列表→UiDefinition→RenderPlan→统一渲染"测试；无预览/生产列表一致；无 filters/context 参数传递；无多视图列表切换 |
| Form | `c2-form` 全量（含子表/条件/409/422）；`c7-data-bindings:440`（宿主注入 Operation，不写 records） | 无表单走 RenderPlan 路径测试；无 BusinessModule 表单映射；无提交确认；无 `ConditionRef` 条件；无主从经 UiDefinition 的 E2E |
| Detail | `c2-detail` 全量；`c7-data-bindings:528,575`（DetailView/HttpDetailDataSource） | 无详情走 RenderPlan 路径；无 BusinessModule 详情映射；无预览详情 |
| Master-Detail | `c2-form:312-399`（子表增删/校验/children payload）；`c2-detail:328`（关联 project/exists）；`c7-data-bindings` 未覆盖子表 | 无 UiDefinition 级主从（`children` 参数→FormRenderer→单一 Operation 原子写）；无主从失败回滚可见；无主从移动端 |
| PC/Mobile | `c5-responsive`、`c5-tokens-preview`、`c8`（RenderPlan 路径 1280/375 deep-equal）、`e2e` Mobile 卡片 | 无数据视图（Form/Detail）移动端；无响应式覆盖作用于数据视图；无复杂移动端（分步表单/底部操作栏）验收 |
| 组件属性 | `c1-registry`、`c1-render-plan`、`c8-component-extension-boundary`、`c8` 非法 props/未知 ABI 同拒 | 无新增业务组件 props_schema 契约测试；无组件版本升级/历史 Registry 不漂移测试 |
| 数据绑定 | `c2-bqm-query-adapter`、`c7-page-host:388`（注入 fake source 投影 rows）、`c7-data-bindings`（BQM 分页/详情投影） | 无 `readonly_resource` 加载；无 context 参数解析；无 selection/局部刷新；无绑定权限拒绝（QUERY_FIELD_FORBIDDEN）在 RenderPlan 路径的展示测试 |
| 动作绑定 | `c3-interaction-runtime`（14）、`c3-operation-adapter`、`c3-interaction-ui`、`c7-page-host:524`（反馈）、`c7-vertical-flow:204` | 无 `feedback.confirm` 在生产宿主的确认流程测试；无 change/blur/load 触发；无 row_action 经 UiDefinition 的端到端（c7-data-bindings 行操作覆盖有限）；无权限需求声明不阻止/不替代服务端测试（c3:373 已覆盖交互层） |
| 条件显示 | `c2-form:274,297`（C2 私有 visible_when）；`c3-interaction-runtime:422`（交互 AST 条件/跳过）；`c4-validation-preview`（表达式引用解析） | **无节点 `visible_when` 运行时求值测试**（c8 仅断言保留）；**无 `display_rules` 运行时消费测试**；无 `ConditionRef` 交互在宿主的求值测试（无 resolver 即失败）；无列表行操作 `visible_when` 过滤测试 |
| 权限控制 | `c2-list:280`（不投影 hidden/write_only）、`c2-detail:167,203,328`（隐藏/脱敏）、`c2-form`（hidden 不提交）、`c7-data-bindings:297,528`；后端 A3/BQM 授权测试（PCR-004） | 无字段权限状态进入 RenderPlan 组件的测试；无服务端 A3 裁剪/脱敏→前端展示的集成测试（前端 mock 与真实服务端分离）；无权限拒绝错误码在统一渲染路径的可见性测试 |
| 组件扩展 | `c8-component-extension-boundary`（白名单/verifier/external/ABI/network） | 无 `verified_package` 真实注册成功并渲染的完整链路；无组件包分发/版本化测试；无新增内置业务组件测试 |
| 设计器预览 | `c4-validation-preview`、`c5-tokens-preview`、`c8-preview-runtime-consistency` | **无数据视图（list/form/detail）预览与生产一致测试**；无表单/详情/主从预览测试数据；无预览条件显示/权限状态测试；无多视图预览 |
| 生产运行 | `c7-page-host`、`c7-data-bindings`、`c7-vertical-flow`、`e2e`（4） | 无已发布 UI 只读工件读取/版本绑定/历史不漂移测试；无管理草稿不可被普通用户读取的测试；无双渲染路径统一后的端到端回归；无 BusinessModule→UiDefinition→RenderPlan 全链路 E2E |
| 统一适配 | 无（PCR-004 仅文档契约） | 需新增 D5 适配器单元测试（确定性、诊断、无私有字段、无 Operation 拒绝）、契约快照测试、与 C 编译器的属性测试 |

## 3. 关键缺口场景（必须补测）

1. **预览/生产一致性（扩展 c8）**
   - 列表/表单/详情/主从定义（含 `view_kind`/`entity_id`/`fields`/`children`/`relationships`）经 `createPreviewPlan` 与 `RuntimePageHost` 编译+渲染后 `getPlan()` deep-equal；PC(1280)/Mobile(375) 均一致；若统一为组件化路径，断言渲染组件树一致。
   - 条件显示（节点 `visible_when` / `display_rules`）在预览与生产求值结果一致（含表达式未注册失败路径）。
   - 字段权限状态（hidden/readonly/masked/write_only）在两路径一致。
2. **多视图/路由**
   - 同页 list/form/detail 视图切换、route 参数驱动、activeViewId 编译对应视图；`RenderPlan.root_layout` 与当前视图一致。
3. **绑定补齐**
   - `readonly_resource` 加载；context 参数解析；filters/sort/pagination/selection 传递；`QUERY_FIELD_FORBIDDEN` 映射 forbidden 并展示；绑定刷新局部性。
4. **动作补齐**
   - 宿主 `feedback.confirm` 确认/取消；change/blur/load 触发；row_action `visible_when`；Operation 幂等/If-Match/outcome_unknown/reconcile 在统一路径回归；无 Operation 表单提交拒绝且零写请求。
5. **主从**
   - UiDefinition 级子表 `children` → FormRenderer → 单一 Operation 聚合写入；原子失败回滚；详情关联 project/exists。
6. **权限边界**
   - 真实 A3/BQM：隐藏字段不返回/脱敏值仅展示；越权写入 403；前端隐藏不作为安全门（绕过前端直接请求仍被拒）。
7. **发布/版本**
   - 已发布 UI 只读读取（普通用户可读、草稿不可读）；UiDefinition/Registry/ABI/Operation 版本绑定；历史版本读取不漂移；并发/重启/失败恢复。
8. **适配器**
   - `toUiDefinition` 确定性（同输入同输出、无时间戳/随机）；输出始终通过 `validateUiDefinition` + `compileRuntimePlan`；无 `submit_action_id`/未知字段/未批准组件/未注册表达式均返回结构化错误；不产生脚本/SQL/私有字段。
9. **组件扩展**
   - 新增内置业务组件注册/解析/props 校验/ABI 拒绝；`verified_package` verifier 通过/失败；external 拒绝；历史版本组件映射不漂移。
10. **真实 E2E（Playwright）**
    - 从 D 设计/保存/发布 → C 正式渲染 → 授权 BQM 查询 → Operation 提交（含主从）→ 权限拒绝/错误可见 → PC/Mobile；断言 RenderPlan 与网络请求，不以截图替代。

## 4. 测试门禁建议（D0-TEST-AND-CI-PLAN 对齐）

- 单元/契约：D5 适配器 + C Schema/编译器/Registry/交互/响应式全量通过；新增/修改 Schema 必须有合法+非法样例。
- 集成：真实 API/PostgreSQL（已发布工件、BQM 授权、Operation 主从原子写、A3 脱敏）；禁止用 mock 结论替代。
- E2E：Playwright 真实浏览器 PC + Mobile；断言 RenderPlan 结构、网络请求、错误码可见；截图仅作辅助，不作为一致性证据。
- 回归门禁：`c8-preview-runtime-consistency` 扩展为覆盖全部视图类型；无第二套编译器/Registry/渲染器的静态检查（grep/架构测试）。

## 5. 本轮未执行说明

- 本轮 Gate R0 只读调查，**未运行** vitest/后端测试/E2E，未修改任何测试文件；上述数量为源码静态统计，用例通过与覆盖率需在实施阶段以实际运行结果为准。
