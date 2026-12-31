# REM-005 协议变更请求（PCR-UI）

> 状态：**提案，未批准**。所有条目在对应批准前不得在 C/D 代码中先行实现或启用（遵循 D-ADR-005 与 PCR-004 原则：不擅改权威 Schema、不建第二套渲染器/Registry）。
> 关联 D0 提案：PCR-002（定义发布）、PCR-003（Operation 聚合写入）、PCR-004（C 已发布页面接线与统一类型目录）；关联阻塞：`BLOCKED: CONTRACT_UNDEFINED`、`BLOCKED: PROTOCOL_CHANGE_REQUIRED`。

## PCR-UI-01：BusinessModule View Definition 契约与 → UiDefinition 映射规范

- **变更点**
  1. 新增 D1 领域契约 `BusinessModuleViewDefinition`（草案见 `IMPLEMENTATION-PLAN.md` §1）：`view_type`（list/form/detail/workspace）、`entity`、强类型 `fields/columns/groups/children/relationships`、`query`、`form`（含 `submit_action_id`）、`detail`、`actions[]`（固定 `operation_id@operation_version`）、`permissions`（仅展示提示）、`responsive`、`state_mapping`。
  2. 新增唯一适配器契约 `toUiDefinition(view, ctx) → AdapterResult<UiDefinition>`（纯函数、确定性、无副作用），输出必须为标准 `UiDefinition`（Contract 1.0.0）；适配器失败返回结构化诊断码（如 `ADAPTER_UNSUPPORTED_FIELD`、`ADAPTER_MISSING_SUBMIT_OPERATION`、`ADAPTER_UNSUPPORTED_CONDITION`、`ADAPTER_UNKNOWN_COMPONENT`）。
  3. 明确**禁止**以 `data_source.parameters` 的私有 JSON 字符串作为长期映射通道；现有 `view_kind`/`fields`/`columns`/`children` 等参数约定仅作为 C 层过渡兼容，需在 C 层提供强类型替代（配合 PCR-UI-03）。
- **原因**：现有 `UiDefinition.ViewDefinition` 无实体/字段/视图类型强类型（GAP-UI-01）；参数 JSON 约定不可校验、易分叉，无法满足 D-ADR-005 确定性编译与发布校验。
- **影响工程**：D1（契约）、D2（设计器领域视图）、D5（唯一适配器）、C（Schema/编译兼容）、D3（动作/Operation 契约对接）。
- **兼容性**：新增 D1 契约不改变既有 `UiDefinition` 1.0.0；适配器输出仍为既有结构；旧页面/旧 `UiDefinition` 保持可编译。参数约定的迁移需提供弃用期与显式诊断。
- **安全**：适配器不得生成可执行源码/SQL/私有字段；条件仅允许受限 AST 或已注册表达式引用；动作必须绑定固定版本 Operation，无 Operation 的表单提交在适配器阶段拒绝。
- **测试要求**：适配器确定性/幂等；输出必过 `validateUiDefinition` + `compileRuntimePlan`；无 Operation/未知字段/不支持条件/未批准组件的拒绝用例；映射快照测试；禁止私有字段/脚本/SQL 的负例。

## PCR-UI-02：节点条件求值、表达式供给与 display_rules 执行

- **变更点**
  1. `UiDefinition`/`RenderPlan` 节点条件支持：`visible_when` 允许 `ConditionRef`（现有）与受限 AST（与 `interaction-runtime/condition.ts` 同一 AST 模型，若批准）；明确节点级/组件级/`display_rules` 的求值时机与 fail-closed 语义。
  2. C 宿主（`RuntimePageHost`/`PreviewPanel`）注入统一 `conditionResolver`（表达式解析供给），预览与生产同源；未注册/版本不匹配/求值失败返回明确诊断（不静默显示）。
  3. `presentation.display_rules`（`condition + target + effect: show/hide/enable/disable/require/readonly`）在 RenderPlan 渲染/响应式解析后统一应用；目标解析规则（节点 id/组件 id）写入契约。
  4. 统一 C2 表单 `FormVisibilityRule` 与标准条件模型（或明确其为组件内部属性映射规则，由适配器降级映射并记录限制）。
- **原因**：现状 `visible_when` 与 `display_rules` 仅校验透传不求值（GAP-UI-03）；交互 `ConditionRef` 无 resolver 即 `CONDITION_UNRESOLVED`（GAP-UI-04）；C2 表单条件模型割裂（GAP-UI-13）。
- **影响工程**：C（runtime/renderer/responsive/interaction-runtime）、D（表达式注册来源）、D5（条件映射）、D2（设计器条件编辑/校验）。
- **兼容性**：现有 `ConditionRef` 结构与 Schema 不变；新增 AST 支持需同步 `ui-definition.schema.json`/`render-plan.schema.json` 与前端校验器；旧定义无 `visible_when` 不受影响。未提供 resolver 时保持现有 fail-closed 行为。
- **安全**：仅受限运算符（eq/ne/gt/gte/lt/lte/and/or/not/in/contains）+ 深度/节点上限；禁止脚本/模板/动态代码；表达式解析器由受信任注册表提供，不接受页面内联源码。
- **测试要求**：节点 `visible_when`/`display_rules` 求值正反例；未注册表达式失败诊断；AST 深度/节点上限；预览与生产求值一致；交互 `ConditionRef` 经宿主 resolver 执行；C2 表单条件兼容映射。

## PCR-UI-03：组件扩展与业务语义组件（统一到 RenderPlan）

- **变更点**
  1. 在 C 层 Registry 增加/升级业务语义内置组件（建议命名与职责）：
     - `data.business_list`（列表：列/筛选/排序/分页/行操作/权限投影；替代 `data.data_list` 的有限只读投影）；
     - `form.form` / `form.field`（表单容器与字段控件：字段 id、校验、只读、条件、权限状态、提交映射）；
     - `detail.detail` / `detail.field`（详情：字段/分组/关联）；
     - 主从容器（`form.children` 或列表子表组件）；
     - 可选 `data.relation_view`（关联 project/exists 展示）。
  2. 明确数据视图统一路径（建议方案 A）：`RuntimePageHost` 只渲染 `RenderPlanRenderer`；C2 `ListRenderer/FormRenderer/DetailView` 能力封装为上述组件或 RenderPlan 节点，不再作为并行渲染分支；预览/生产/响应式/条件/权限/绑定全部同路径。
  3. 组件属性扩展规则：新组件必须提供受控 `props_schema`、`capabilities`、`data_bindings.supported_kinds`；破坏性变更升 ABI 版本；禁止 `additionalProperties` 任意透传。
  4. 受审核组件包（`verified_package`）正式 verifier 契约/分发流程（可选，若首版仅内置组件则明确"首版不开放外部包"）。
- **原因**：现状双渲染路径导致预览/生产分叉（GAP-UI-02）；内置组件缺少业务语义（GAP-UI-09）；数据视图响应式/条件/权限能力割裂（GAP-UI-08/13）。
- **影响工程**：C（Registry/组件实现/RenderPlan/RuntimePageHost/响应式）、D2（预览/属性面板）、D5（适配器组件映射）、D6（E2E）。
- **兼容性**：保留既有 17 个内置组件与 `data.data_list`；新增组件以新 `component_id@version` 注册；旧定义继续可编译。若未来移除 C2 并行分支，需提供迁移诊断与弃用期。
- **安全**：仍走 `registerComponentPackage` 白名单/ABI 校验；禁止 external；组件不得声明 `network_access.allowed=true`；props 不含可执行源码；数据访问只经绑定适配器。
- **测试要求**：新组件 Manifest/props/ABI/渲染测试；预览/生产同路径 deep-equal；响应式覆盖作用于新组件；旧组件兼容回归；未知组件/非法 props 拒绝；历史版本映射不漂移。

## PCR-UI-04：数据绑定与动作运行时补齐

- **变更点**
  1. 绑定运行时：支持 `readonly_resource` 加载；`parameters` 的 `context` 解析（current_user/current_department/page/route/view/record/selection/form_state）；列表 `filters/selection` 传递到 BQM 请求（仅白名单字段/操作符）；绑定数据投影到新组件/字段展示；局部刷新/错误状态统一（forbidden/unauthorized/error）。
  2. 动作运行时：宿主接入 `feedback.confirm`（确认/取消）；扩展触发类型接线（`change`/`blur`/`load`/`selection_change`/`key`/`init` 按批准范围）；`input_mapping` 支持 `record` 来源与 `expected_version` 自动映射；`refresh_bindings` 局部刷新。
  3. 明确"无 Operation 表单提交拒绝"在运行时与适配器双重防线，禁止回落 `RecordApiAdapter`/`RecordFormDataSource` 直写；`FormRenderer` 默认直写回落需在 D 使用路径中禁用或提供显式 fail-closed 模式。
- **原因**：现状 `readonly_resource` 无实现、context/filters/selection 未传递、绑定仅投影 `data.data_list`（GAP-UI-06）；确认弹窗与部分触发未接线（GAP-UI-12）；表单默认直写风险（GAP-UI-16）。
- **影响工程**：C（bindings/data-adapters/interaction-runtime/RuntimePageHost）、D5（映射）、D3（Operation 输入契约）。
- **兼容性**：现有 `bqm_query` 行为保持；新增参数解析/触发类型为增量；`context` 解析失败按诊断/降级（明确规则），不改变旧 literal 语义。
- **安全**：BQM 授权/字段裁剪仍由服务端执行；context 参数不得越权构造查询；Operation 调用保持固定版本、幂等键、If-Match、超时不重试；确认仅为 UX，不替代服务端授权。
- **测试要求**：`readonly_resource` 加载；context 参数（各 source）解析；filters/sort/pagination/selection 请求断言；`QUERY_FIELD_FORBIDDEN` 展示；确认/取消；change/blur/load 触发；无 Operation 零写请求；幂等/reconcile 回归。

## PCR-UI-05：字段权限状态标准映射

- **变更点**
  1. 在 `UiDefinition`/`RenderPlan` 增加标准字段权限状态通道（形状待 C 冻结，建议：节点/字段组件 props 的受控 `field_permission: 'hidden'|'readonly'|'masked'|'write_only'|'read'|'edit'`，或 `RenderPlan` 顶层 `field_states` 映射；不得为任意对象旁路）。
  2. 适配器将 `BusinessModuleViewDefinition.permissions.field_states` 映射到该通道；服务端 BQM/A3 返回的裁剪/脱敏/拒绝优先覆盖本地提示；权限拒绝错误码映射为结构化 forbidden 状态与诊断。
  3. 明确边界：前端仅展示层（隐藏/只读/脱敏展示），不作为安全门；最终裁决在 BQM `EnsureFieldReadable`、A3 `DefaultFieldMasker`/记录授权、Operation 写用途。
  4. 字段权限状态与计算字段（REM-001）能力联动：计算字段只读/不可筛选/不可写状态由字段能力目录提供。
- **原因**：现状 RenderPlan 无字段权限通道，仅数据视图参数 `field_permissions`（GAP-UI-05/17）；D 层无法以标准契约表达服务端权限状态。
- **影响工程**：C（Schema/RenderPlan/渲染器/组件）、A3/BQM（服务端状态输出与错误码）、D1（`permissions` 声明）、D5（映射）、REM-001（计算字段能力）。
- **兼容性**：新增可选字段，旧定义缺省为未声明（由服务端结果决定）；不改变现有 `field_permissions` 参数兼容读取（过渡期）。
- **安全**：必须强调前端状态不构成授权；服务端拒绝/裁剪为最终事实；不得因前端隐藏字段而放宽服务端返回；脱敏值不在前端还原。
- **测试要求**：hidden/write_only/masked/readonly/read/edit 映射与渲染；服务端 A3 裁剪/脱敏集成测试；越权直接请求被拒（绕过前端）；计算字段只读/不可筛选；预览/生产一致。

## PCR-UI-06：已发布 UI 工件、版本绑定与管理/运行面分离

- **变更点**
  1. 新增 UI Definition 发布流程与只读工件：发布快照精确绑定 `UiDefinition` 版本/content_hash、`Component Registry` 版本（组件 `component_id@version/package_hash/abi_version`）、`Operation` 版本、`BQM query` 版本、`View Model` 版本；历史版本读取不漂移（与 PCR-002/003 契约一致）。
  2. 新增已发布只读读取端点（面向运行态用户，A3/授权管控），普通用户不得读取管理草稿；`RuntimePageHost`/`UiDefinitionApiClient` 改为读取已发布工件（或由宿主注入已发布定义来源），不再直读 `/api/v1/management/...`。
  3. `ui.ui_definition` 扩展发布模型（发布指针/版本快照/状态流转 draft→published→archived 的正式端点与审计）；不覆盖现有草稿存储语义。
  4. 后端 validate/preview 与前端权威编译器对齐：`/validate` 覆盖组件 Registry/ABI/props/交互解析（或明确仅结构校验并调整命名/语义）；`/preview` 返回真实编译工件或明确标注仅结构校验、非渲染预览，禁止 `mock:true` 被误当预览。
  5. 清理陈旧 `BusinessModule.*.dll` 构建产物（工程卫生，不属协议但建议随 D1 基线清理）。
- **原因**：现状管理端草稿存储、无发布/只读/历史版本（GAP-UI-10）；前后端校验不等价（GAP-UI-11）；管理面与运行面未分离（D0/PCR-001 安全阻塞）。
- **影响工程**：C（endpoints/store/migrations/客户端）、Definition/BDM（发布一致性）、A3（只读授权）、D1（发布快照字段）、D5（读取来源）、D6（E2E）。
- **兼容性**：保留现有管理端 GET/PUT/validate/preview 行为与草稿存储；新增发布/只读端点与表结构为增量迁移；旧页面可继续读取旧路径但需在批准后迁移。
- **安全**：管理端点维持 `PlatformAdminPolicy`；已发布只读端点按 A3 授权且不暴露草稿；发布操作审计；版本绑定防漂移；禁止普通用户读取管理面。
- **测试要求**：发布/读取/历史版本不漂移；普通用户读草稿被拒、读已发布工件成功；并发/重启/失败恢复；Registry/ABI/Operation/Query 版本绑定校验；前后端校验一致性（同一定义同诊断）；真实 API/PostgreSQL E2E。

## 汇总表

| 编号 | 主题 | 阻塞代码 | 主要责任 | 批准前禁止 |
|---|---|---|---|---|
| PCR-UI-01 | View Definition 契约与唯一适配器 | `BLOCKED: CONTRACT_UNDEFINED` | D1 + C | D5 产出非标准/私有 JSON 映射 |
| PCR-UI-02 | 条件求值/表达式/display_rules | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | C + D | 用脚本/私有条件旁路 |
| PCR-UI-03 | 业务语义组件与统一 RenderPlan 路径 | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | C | 新建第二套渲染器/Registry |
| PCR-UI-04 | 绑定与动作运行时补齐 | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | C | D 层自建数据/动作适配 |
| PCR-UI-05 | 字段权限状态标准映射 | `BLOCKED: CONTRACT_UNDEFINED` | C + A3 | 前端隐藏当安全门 |
| PCR-UI-06 | 已发布 UI 工件/版本绑定/面分离 | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` / `SECURITY_BOUNDARY_UNCLEAR` | C + Definition/BDM + A3 | 普通用户读管理草稿、宣称生产可用 |
