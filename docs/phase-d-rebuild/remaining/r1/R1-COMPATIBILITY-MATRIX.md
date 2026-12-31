# R1 兼容性矩阵（R1-COMPATIBILITY-MATRIX）

- 基线：`remediation/r1-protocol`（基于 `remaining-r0` @ `d9400b3`）
- 对照基线：
  - `operation-contract/1.0.0`（含 PCR-002 已实施 amendment：`operation_kind`/`child_collections`/`parent_binding`、`operation-definition.schema.json`、`expression.schema.json`）
  - `authorization-contract/1.0.0`（`FieldPolicyRule.usages`、`FieldUsage*` 常量、`IAuthorizationPdp`、`IRecordAuthorizationEvaluator`）
  - `definition-contract/1.0.0`（`field.schema.json` / `entity.schema.json` / `relationship.schema.json` / `application.schema.json`）
  - `ui` schema 1.0.0（`ui-definition.schema.json` / `render-plan.schema.json` / `component-abi.schema.json` / `component-manifest.schema.json` / `interaction.schema.json`）
  - 已实施 PCR-001～004（提交 `db74484` / `96da79f` / `7bc1d4c` / `23aeaef`，视为当前基线；**R1 未修改其实现**）
- 兼容类型图例：`向后兼容`（旧行为不变）/ `新增可选`（增量可选字段或新类型）/ `需版本协商`（新语义须显式版本/能力声明）/ `不兼容拒绝`（旧行为被有意收紧或新输入被拒绝，须迁移说明与负向测试）
- 迁移影响列仅为**说明**，**R1 未执行任何迁移**（数据库迁移 011+ 属 R2 且需批准）

## 1. 总览

| 兼容类型 | 项数 | 代表项 |
|---|---|---|
| 向后兼容 | 14 | REM-CF-001/002/003/004/009、REM-OP-003（旧路径保留）、REM-OP-008、REM-BDM-016、REM-EX-004/007、REM-UI-002/003、REM-BDM-013 |
| 新增可选 | 23 | REM-CF-005/007/010/011、REM-OP-001/002/005/006/007、REM-BDM-001/002/003/004/005/006/007/008/009/010/011/012、REM-EX-001/002/003/008/009/010、REM-UI-001/004/005/006 |
| 需版本协商 | 6 | REM-OP-001/008、REM-BDM-002/005/011/014、REM-CF-002/009 |
| 不兼容拒绝 | 11 | REM-CF-007/008/011（旧定义读受限字段被拒）、REM-OP-003/009（行为收紧）、REM-EX-002/003（新导出端点严格拒绝）、REM-BDM-001（旧定义仅草稿）、REM-UI-003/006（旧管理面/双路径收口）、REM-CF-010（display 放行前 422 保持，放行后旧测试预期需更新） |
| 暂缓（DEFERRED） | 3 | REM-CF-006、REM-EX-005、REM-EX-006（不改变现有行为） |

> 注：上表为按主兼容属性归类，部分项同时具备“新增可选 + 需版本协商”或“新增可选 + 行为收紧”双重属性，逐项说明见 §2。

## 2. 逐项兼容性矩阵（54 项）

| 编号 | 协议版本 | 对照基线 | 兼容类型 | 迁移影响（仅说明，不执行） |
|---|---|---|---|---|
| REM-CF-001 | v1.0-draft | definition-contract/1.0.0（field schema）；PCR-002 | 新增可选 + 需版本协商 | 字段 JSON 新增可选 `computed`；Definition Schema 版本声明升级；无表迁移；旧字段定义不变 |
| REM-CF-002 | v1.0-draft | operation-contract/1.0.0 expression；PCR-002 | 向后兼容 + 需版本协商 | 保留 1.0.0 全部节点；新增 v2 AST 节点供计算字段；旧 Operation/BEP/Workflow 表达式不变；无迁移 |
| REM-CF-003 | v1.0-draft | operation-contract/1.0.0（规则函数）；PCR-002 | 向后兼容 | 旧函数映射到 v1；Registry 元数据新增；旧 expression_version 不启用新函数；无迁移 |
| REM-CF-004 | v1.0-draft | definition-contract/1.0.0；PCR-003 版本绑定 | 新增可选 | 无 computed 字段定义不受影响；发布期新增环/预算校验；发布失败无残留；无迁移 |
| REM-CF-005 | v1.0-draft | operation-contract/1.0.0 错误模型；PCR-001 | 新增可选 | 新增 Computation 对象与 8 个稳定错误码；旧 Query/Operation 错误码不变；无迁移 |
| REM-CF-006 | v0.1-deferred | —（stored 未实现） | 向后兼容（暂缓） | 首版发布 Schema 拒绝 stored；无行为变化；重算表/迁移 011+ 仅后续批准阶段 |
| REM-CF-007 | v1.0-draft | PCR-004（`QUERY_DERIVED_FIELD_UNSUPPORTED`） | 新增可选 + 不兼容拒绝 | display 放行前保持既有 422；query/stored 首版 Schema 拒绝；business 需 D7 完成；不弱化拒绝覆盖 |
| REM-CF-008 | v1.0-draft | authorization-contract/1.0.0；PCR-001/PCR-004 | 新增可选 + 不兼容拒绝（收紧） | `usages==null` 旧策略兼容；`usages` 非空新增 compute 检查；读取 Hidden/WriteOnly 依赖的计算字段被拒（403），旧定义需迁移说明 |
| REM-CF-009 | v1.0-draft | PCR-003 发布快照；PCR-002 | 向后兼容 + 需版本协商 | 发布快照新增计算字段/引擎版本字段；旧定义无计算字段不受影响；定义 JSON 新增字段，无表迁移 |
| REM-CF-010 | v1.0-draft | PCR-004；BQM 既有 2 个单测 | 不兼容拒绝（放行边界） | 未批准模式下行为不变；display 放行需同步更新既有 2 个单测预期（新增模式区分用例），不得弱化拒绝覆盖；无表迁移 |
| REM-CF-011 | v1.0-draft | authorization-contract/1.0.0（compute 常量）；PCR-001 | 新增可选 + 不兼容拒绝（收紧） | 旧策略 `usages==null` 兼容；非空 usages 缺 compute 拒绝计算；无表迁移 |
| REM-OP-001 | v1.0-draft | operation-contract/1.0.0 + PCR-002 amendment | 新增可选 + 需版本协商 | 旧 `operation_kind` 缺省 update 不变；新 kind 显式选择；未声明能力旧读取端拒绝；定义 JSON 变更，无表迁移 |
| REM-OP-002 | v1.0-draft | operation-contract/1.0.0 amendment（`child_collections`） | 新增可选 | 旧 create 子集合行为不变；新增 aggregate_mutations；需定义版本发布；无表迁移（幂等/唯一约束迁移属 REM-OP-004/007） |
| REM-OP-003 | v1.0-draft | operation-contract/1.0.0；PCR-003 供给；BusinessDataRuntime | 新增可选 + 不兼容拒绝（收紧） | 旧路径保留；接入 BDM 引用校验/删除策略后原可绕过请求按 BDM 契约拒绝；需版本说明与真实 PG 一致性测试；无表迁移 |
| REM-OP-004 | v1.0-draft | operation-contract/1.0.0；Workflow 现有端点 | 新增可选 + 需版本协商 | 新增 workflow_start/workflow_task_action；旧 Workflow 端点过渡期保留并收口；需唯一约束/幂等表迁移（011+，仅说明） |
| REM-OP-005 | v1.0-draft | operation-contract/1.0.0（`effect` 仅 set_field） | 新增可选 | 新增 business_action 定义类型；旧 BEP 定义/数据兼容；旧 BEP 端点标记内部/迁移期；无表迁移（BEP 实例引用 execution 需迁移说明） |
| REM-OP-006 | v1.0-draft（Batch B） | operation-contract/1.0.0；旧关系端点 403 | 新增可选 | 新增 relation_link/unlink；旧关系端点保持 403；移除旧端点前须完成迁移与测试；无表迁移 |
| REM-OP-007 | v1.0-draft | operation-contract/1.0.0；PCR-002 幂等 | 新增可选 + 不兼容拒绝（收紧） | 高风险 kind 强制幂等 required=true（缺失 400）；统一错误码/审计/Outbox；旧 update 按定义配置；需错误码/事件契约与状态约束迁移（011+，仅说明） |
| REM-OP-008 | v1.0-draft（Batch B） | operation-contract/1.0.0 + amendment | 需版本协商 | 新增 schema_version/capabilities；旧定义兼容读取；未声明能力拒绝；定义 JSON 变更，无表迁移 |
| REM-OP-009 | v1.0-draft | authorization-contract/1.0.0；PCR-001/PCR-004 | 新增可选 + 不兼容拒绝（收紧） | 旧默认动作（子 create、父 update）兼容；新定义显式配置；BEP read 接入 A3 后原先绕过请求被拒；A3 策略存储需支持新动作/关系策略（迁移仅说明） |
| REM-BDM-001 | v1.0-draft | —（无模块层）；definition-contract/1.0.0 | 新增可选 + 不兼容拒绝（旧导入仅草稿） | 新增 module 表（011+，仅说明）；旧 Phase D 定义导入仅作草稿需升级重校验；不改 001–010 |
| REM-BDM-002 | v1.0-draft | PCR-003 精确绑定（GetPublishedAsync 等） | 新增可选 + 需版本协商 | 复用 PCR-003 读端口；新增 version_reference 表；拒绝 latest/草稿/未发布；不改平台版本号语义 |
| REM-BDM-003 | v1.0-draft | —（无模块状态机） | 新增可选 | 新增 publication_job/状态约束（011+，仅说明）；旧发布端点形状保持 |
| REM-BDM-004 | v1.0-draft | — | 新增可选 | 新增 job/租约/收据表（011+，仅说明）；不复用 outbox/event_inbox 表 |
| REM-BDM-005 | v1.0-draft | 各上游现有发布语义 | 新增可选 + 需版本协商 | 各上游新增不可见准备端口；旧发布语义保留；上游未提供时模块不可发布；上游“待准备/不可见”状态可能需新迁移（仅说明） |
| REM-BDM-006 | v1.0-draft | — | 新增可选 | 新增 activation_pointer/publication_record 表；上游可选当前发布指针列；CAS 激活；无 001–010 修改 |
| REM-BDM-007 | v1.0-draft | PCR-003 StorageMappingResolver | 新增可选 | 保留 `ResolveOrCompileAsync`/`ResolveExistingAsync`；新增发布期供给入口；无需改 `business.storage_mapping` 表 |
| REM-BDM-008 | v1.0-draft | PCR-003 版本解析；D3 缺省最新 | 新增可选 | 新增运行时解析端口；非模块调用保持现有语义；无表变更（读模块快照表） |
| REM-BDM-009 | v1.0-draft | PCR-003 纯读语义 | 新增可选 | 与 PCR-003 纯读一致；新增模块错误码；无表变更 |
| REM-BDM-010 | v0.1-draft（Batch B） | 即席查询 API；BQM | 新增可选 | 现有即席查询 API 不变；若选 A 需新增定义类型迁移（避免修改 001 CHECK）；待裁定 A/B |
| REM-BDM-011 | v0.1-draft（Batch B） | ui schema 1.0.0；`ui.ui_definition` 单行草稿 | 新增可选 + 需版本协商 | 现有 GET/PUT/validate/preview 路径尽量保持；新增版本/发布资源；新增迁移 011+（仅说明）；旧行回填草稿需评估 |
| REM-BDM-012 | v0.1-draft（Batch B） | authorization-contract/1.0.0；`auth.access_policy` 单行 upsert | 新增可选 + 需版本协商 | 现有策略存储/查询保留；新增版本化快照；旧策略按当前生效版本初始化；新增表迁移（仅说明） |
| REM-BDM-013 | v0.1-merged（Batch B 并入） | definition-contract/1.0.0；REM-BDM-002 | 向后兼容（并入） | 不新增独立版本轴/协议；`target_type=computed_field` 精确引用；无额外迁移 |
| REM-BDM-014 | v1.0-draft | Definition/Operation/BEP/Workflow 现有发布 API | 新增可选 + 需版本协商 | API 路径/响应形状保持；新增可选幂等键/收据字段；补事务化校验；无表变更（收据表由各域自定，仅说明） |
| REM-BDM-015 | v1.0-draft | PCR-001 PlatformAdmin 统一策略 | 新增可选 | 新增 module:* 动作策略；管理员映射为拥有全部动作；无表迁移（策略配置） |
| REM-BDM-016 | v0.1-draft（Batch B） | 当前无缓存 | 向后兼容 | 当前无缓存，新增约束无行为破坏；无迁移 |
| REM-BDM-017 | v1.0-draft | 现有错误信封 | 新增可选 | 新增 8 个模块错误码与发布收据响应 Schema；复用现有错误信封；无迁移 |
| REM-BDM-018 | v1.0-draft | 迁移 001–010 | 新增可选（仅增量） | 新增迁移 011+；不改 001–010；幂等重放；回滚不执行破坏性 DROP；**R1 不执行迁移** |
| REM-EX-001 | v0.1-draft（Batch B） | 无导出端点；PCR-004 | 新增可选 | 新端点无旧客户端破坏；同步先行；无表迁移（异步表属 Batch C） |
| REM-EX-002 | v1.0-draft（Batch B 草案） | BQM QueryRequest；PCR-004 | 新增可选 + 不兼容拒绝（严格拒绝） | 新增导出 DTO 不改查询契约；显式不可导出字段整单 403、不生成文件；`*` 被 Schema 拒绝；无迁移 |
| REM-EX-003 | v0.1-draft（Batch B） | authorization-contract/1.0.0（FieldUsageExport 仅常量）；PCR-001/004 | 新增可选 + 不兼容拒绝（导出端点） | `usages==null` 旧行为不变；仅导出端点新增 export 校验；缺 export/Hidden/WriteOnly 403；不影响查询端点 |
| REM-EX-004 | v0.1-draft（Batch B） | authorization-contract/1.0.0（Action 字符串） | 向后兼容（复用 read） | Phase 1 复用 Action=read + 字段 export，无需策略迁移；若改独立 export action 则旧租户默认拒绝需说明 |
| REM-EX-005 | v0.1-deferred | 无导出任务 | 向后兼容（暂缓） | 首版仅同步 CSV；异步任务表/Worker 属 Batch C；无行为变化 |
| REM-EX-006 | v0.1-deferred | 无文件/令牌 | 向后兼容（暂缓） | 同步导出不涉及令牌；无行为变化 |
| REM-EX-007 | v0.1-draft（Batch B） | `auth.audit_event` append-only | 新增可选 | 复用现有审计表（无迁移）；新增导出事件类型；不记录受限值/令牌明文 |
| REM-EX-008 | v0.1-draft（Batch B） | BQM 限额（MaxResultRows=1000）；PCR-004 | 新增可选 | 新增导出配置默认值；不改查询端点限额；需先解决 BQM 1000 行静默截断（受控分页）；无迁移 |
| REM-EX-009 | v0.1-draft（Batch B） | BQM 禁止 to-many project（422 FANOUT） | 新增可选 | 方案 A 不改 BQM 契约；仅新增导出编排分批；无迁移 |
| REM-EX-010 | v0.1-draft（Batch B） | PCR-004 派生字段 422；REM-CF-008 | 新增可选 | 基线派生字段拒绝行为不变；REM-001 落地后导出接入依赖传播；无迁移 |
| REM-UI-001 | v1.0-draft | ui schema 1.0.0；PCR-004 统一编译链 | 新增可选 | 新增 D1 契约；适配器输出既有 UiDefinition 1.0.0；旧页面/旧定义可编译；私有 JSON 参数过渡兼容；无迁移 |
| REM-UI-002 | v0.1-draft | ui schema 1.0.0（visible_when/ConditionRef） | 向后兼容 | ConditionRef 结构不变；新增受限 AST 支持需同步 ui/render-plan schema（R2 实施）；旧定义无 visible_when 不受影响 |
| REM-UI-003 | v0.1-draft | PCR-004 统一编译链；RuntimePageHost 双路径 | 新增可选 + 不兼容拒绝（旧分支下线） | 保留既有内置组件与 data.data_list；旧定义可编译；旧 ListRenderer/FormRenderer/DetailView 分支下线需弃用期与迁移诊断；无表迁移 |
| REM-UI-004 | v0.1-draft（Batch B） | ui schema 1.0.0 绑定/动作 | 新增可选 | 现有 bqm_query 行为保持；新增参数解析/触发类型为增量；无 Operation 表单提交拒绝（禁止回落旧写适配器）；无迁移 |
| REM-UI-005 | v1.0-draft（Batch B 草案） | ui schema 1.0.0；PCR-004 field_permissions 参数 | 新增可选 | 新增可选字段权限状态通道；旧定义缺省由服务端结果决定；旧 field_permissions 参数过渡兼容；无迁移 |
| REM-UI-006 | v1.0-draft | ui schema 1.0.0；`ui.ui_definition` 单行草稿；PCR-004 | 新增可选 + 不兼容拒绝（管理/运行面分离） | 保留现有管理端 GET/PUT/validate/preview 与草稿存储；新增发布/只读端点与表（011+，仅说明）；普通用户不得读草稿；`mock:true` 不得当预览；旧页面需迁移读取已发布工件 |

## 3. 与已实施 PCR-001～004 的兼容性要点

| 已实施项 | R1 是否修改其实现 | 兼容性处理 | 迁移影响（仅说明） |
|---|---|---|---|
| PCR-001（授权与查询/PlatformAdmin） | **否**（R1 仅协议/Schema/向量） | REM-CF-008/011 扩展 `usages=compute` 执行点；REM-OP-009 扩展关系级/动作级授权；REM-BDM-015 扩展逐动作授权；旧策略 `usages==null` 兼容 | 无表迁移；R2 需 A3 策略能力与负向测试 |
| PCR-002（Operation 写入/旧写入口默认 403） | **否** | REM-OP-001～009 为向后兼容增量；新 kind 需能力声明；旧定义缺省 update 不变；`Runtime:LegacyRecordWrites:Enabled` 按 DEC-06 后续删除（独立计划） | 无表迁移；R2 行为收紧项需版本说明 |
| PCR-003（定义版本/发布/供给/精确绑定） | **否** | REM-CF-009 扩展发布快照字段；REM-BDM-001～009 复用精确绑定/纯读/显式供给；新增模块层表（011+） | 新增迁移 011+（仅说明，不执行） |
| PCR-004（C 页面/统一编译链/字段用途草案） | **否** | REM-CF-010 修正 `QUERY_DERIVED_FIELD_UNSUPPORTED`（display 放行需更新 2 个单测预期）；REM-UI-001～006 统一 RenderPlan 与已发布 UI 工件；REM-EX-003 消费 `FieldUsageExport` | 无 001–010 修改；UI 发布表迁移 011+（仅说明） |

## 4. 版本协商与拒绝规则汇总

1. **版本协商**：Operation 定义扩展（REM-OP-001/008）通过 `schema_version`/`capabilities` 显式协商；未声明能力的新 kind 在旧读取端必须拒绝（fail closed）。
2. **精确版本引用**：模块版本、View Definition 动作、查询、UI、权限、计算字段均必须引用精确整数版本；`latest`/动态草稿被 Schema 拒绝（`business-module-definition#reject_latest_reference`）。
3. **不兼容拒绝清单**：
   - 计算字段 `mode=query|stored` 作为可发布定义 → Schema 拒绝（`computed-field-definition#reject_query_mode`、`#reject_stored_mode`）。
   - 表达式 `context_ref` 用于计算字段 → Schema 拒绝（`computation-expression-v2#reject_context_ref`）。
   - 错误对象携带值/未知错误码 → Schema 拒绝（`computation-protocol#reject_error_with_value`、`#reject_unknown_error_code`）。
   - 高风险 Operation 动作缺幂等必填 / 新 kind 缺绑定 → Schema 拒绝（`operation-write-extension#reject_business_action_idempotency_false` 等）。
   - 非法模块发布状态组合/失败无诊断/失败收据无错误码 → Schema 拒绝（`business-module-publication#reject_published_not_activated` 等）。
   - 导出通配符 `*`/非 csv/未知字段 → Schema 拒绝（`export-request#reject_wildcard_field` 等）。
   - 前端权限状态声明 `authoritative=true` → Schema 拒绝（`field-permission-state#reject_authoritative_true`）。
   - View Definition 缺 `operation_version`/私有 `data_source.parameters` → Schema 拒绝（`business-module-view-definition#reject_action_missing_version`、`#reject_private_parameters_channel`）。
4. **无破坏性变更声明**：R1 未修改任何既有 Schema/业务代码/迁移/测试工程；所有既有契约文件保持原样（`git status` 仅新增文件，见 [R1-GATE-REPORT.md](R1-GATE-REPORT.md)）。
