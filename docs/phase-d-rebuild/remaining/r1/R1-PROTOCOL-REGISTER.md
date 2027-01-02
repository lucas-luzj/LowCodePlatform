# R1 协议登记册（R1-PROTOCOL-REGISTER）

- 依据：`DOC-D-REMAINING-DECISION-001`（`../DECISION-001.md`）§3 统一编号与三批次、§4 R1 授权范围
- 基线：分支 `remediation/r1-protocol`（基于 `remediation/remaining-r0` @ `d9400b3`）
- 范围：54 项协议变更提案统一编号、补齐接口要素；**未修改任何业务代码、既有 Schema、迁移或测试**
- 状态定义（严格限定）：
  - `FROZEN`：Batch A，34 项已由项目负责人于 2027-01-01 批准冻结；以本登记册记录的协议语义和原始标识为准
  - `PROPOSED`：Batch B，17 项仍为提案，未批准、未冻结
  - `DEFERRED`：Batch C，3 项暂缓；不得按已冻结协议实现
- **仅 Batch A 为 FROZEN；Batch B/C 未获批准；R2 只获准实施 Batch A**
- 统计：Batch A **34** 项（FROZEN）、Batch B **17** 项（PROPOSED，含并入的 REM-BDM-013）、Batch C **3** 项（DEFERRED），合计 54 项

## 0. 裁决调整与编号规则

统一编号：`REM-CF-001..011`、`REM-OP-001..009`、`REM-BDM-001..018`、`REM-EX-001..010`、`REM-UI-001..006`；旧 PCR/PC 编号仅保留为“历史关联”。

四项明确调整（DECISION-001 §3）：

1. `REM-CF-006`（原 PCR-CF-06，stored 重算完整协议）→ **DEFERRED**（Batch C）；仅保留模式边界/拒绝语义（由 REM-CF-007 承担），完整重算协议暂缓。
2. `REM-CF-010`（原 PCR-CF-10，BQM 派生字段契约修正）→ 随 display 计算的 BQM 集成一起冻结（Batch A，FROZEN）。
3. `REM-EX-005/006`（原 PCR-EX-05/06，异步任务与下载令牌协议）→ **DEFERRED**（Batch C）；先做同步 CSV。
4. `REM-BDM-013`（原 PC-13，计算字段与模块定义关系）→ 并入 REM-003 版本依赖模型（REM-BDM-002/010/012），**不再建立独立版本轴**；不单独冻结协议。

R1 产出的可机读 Schema（`definitions/schemas/remaining/`）与测试向量见 [R1-PROTOCOL-SCHEMAS.md](R1-PROTOCOL-SCHEMAS.md)；契约测试结果见 [R1-CONTRACT-TEST-REPORT.md](R1-CONTRACT-TEST-REPORT.md)。

## 1. REM-001 计算字段体系（REM-CF-001..011）

#### REM-CF-001 · 计算字段定义契约（ComputedFieldDefinition）
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-01
- 责任工程：Definition / D1 / D2 / D4 / D6｜生产方：Definition（定义校验/发布）｜消费方：BQM、Operation、REM-004 导出、REM-005 UI、共享表达式内核
- 请求/响应：定义文档字段 `computed`（mode/result_type/expression/dependencies/expression_version/usages/enabled）；Schema `computed-field-definition.schema.json`
- 授权：定义注册/发布需 Definition 管理授权（PlatformAdmin 或逐动作策略）；运行时按字段 usages 与 A3 裁决
- 错误码：`COMPUTED_FIELD_UNSUPPORTED_MODE`(422)、`COMPUTED_FIELD_TYPE_MISMATCH`(422)、`COMPUTED_FIELD_DEPENDENCY_INVALID`(422)
- 事务语义：定义发布与版本状态切换同一事务；失败无残留版本
- 幂等/并发：发布按定义版本唯一约束；并发发布同版本仅一成功（409）
- 兼容性：新增可选 `computed` 对象，旧字段定义不变；需 Definition Schema 版本声明
- 测试向量：正向 `computed-field-definition#valid_display_field`、`#valid_business_field`；负向 `#reject_query_mode`、`#reject_stored_mode`、`#reject_missing_expression`、`#reject_unknown_property_default`、`#reject_expression_version_1`、`#reject_unknown_result_type`

#### REM-CF-002 · 表达式 AST v2 扩展
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-02
- 责任工程：共享表达式内核（Platform.Expressions.Contracts/Engine）、D1｜生产方：D1 契约 + 共享内核｜消费方：Definition、BQM、Operation、Workflow、BEP
- 请求/响应：AST 节点集合（literal/field_ref/field_path_ref/aggregate_ref/input_ref/unary/binary/call/conditional）；Schema `computation-expression-v2.schema.json`
- 授权：表达式本身不判权；字段引用由执行上下文按 A3 依赖闭包校验
- 错误码：`COMPUTED_FIELD_TYPE_MISMATCH`(422)、`COMPUTED_FIELD_EVALUATION_FAILED`(422/500 按调用面)、`COMPUTED_FIELD_USAGE_FORBIDDEN`(403)
- 事务语义：纯函数求值，无副作用、无事务写入
- 幂等/并发：确定性求值，可缓存（按主体/部门/策略/定义版本隔离）
- 兼容性：保留 operation/expression/1.0.0 全部节点语义；新增 v2 节点；计算字段禁用 `context_ref`
- 测试向量：正向 `computation-expression-v2#valid_field_path_ref`、`#valid_aggregate_ref`、`#valid_conditional_and_call`；负向 `#reject_context_ref`、`#reject_unknown_node_kind`、`#reject_binary_missing_right`、`#reject_unknown_operator`、`#reject_call_empty_args`

#### REM-CF-003 · 安全函数 Registry 契约
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-03
- 责任工程：共享表达式内核、D1、BQM、Definition｜生产方：共享内核 Registry（唯一来源）｜消费方：类型检查、求值器、SQL 翻译、Schema 校验
- 请求/响应：函数元数据（name/version/signature/return_type/deterministic/null_semantics/mode_allowlist/introduced_in/deprecated_in）；Schema `function-registry.schema.json`
- 授权：仅白名单确定性函数；禁止任意 JS/SQL/反射/IO/网络/时钟/随机
- 错误码：`COMPUTED_FIELD_EVALUATION_FAILED`、`COMPUTED_FIELD_TYPE_MISMATCH`、未知函数拒绝 422
- 事务语义：无事务；纯函数
- 幂等/并发：确定性纯函数，Registry 版本不可变
- 兼容性：旧函数映射到 v1；新增函数按版本引入，旧 expression_version 不启用新函数
- 测试向量：正向 `function-registry#valid_registry`；负向 `#reject_non_deterministic`、`#reject_missing_return_type`、`#reject_unknown_mode_in_allowlist`、`#reject_empty_functions`

#### REM-CF-004 · 依赖图 / 无环 / 预算契约
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-04
- 责任工程：Definition/D2、D1、BQM、共享内核、D6｜生产方：Definition 发布期构建｜消费方：BQM、Operation、导出、共享内核
- 请求/响应：依赖图产物（nodes/dependencies/budget/acyclic/topological_order/engine_semantic_version）；Schema `dependency-graph.schema.json`
- 授权：缺失/未发布依赖拒绝；不提供跨权限依赖发现
- 错误码：`COMPUTED_FIELD_DEPENDENCY_CYCLE`(422)、`COMPUTED_FIELD_DEPENDENCY_INVALID`(422)、`COMPUTED_FIELD_BUDGET_EXCEEDED`(422)
- 事务语义：发布期构建并固化到发布快照，随发布事务提交；失败无残留
- 幂等/并发：图构建确定性；同版本发布幂等/冲突 409
- 兼容性：无 computed 字段定义不受影响；新增校验
- 测试向量：正向 `dependency-graph#valid_dag`；负向 `#reject_cycle_artifact`、`#reject_missing_budget`、`#reject_budget_out_of_range`、`#reject_node_unsupported_mode`

#### REM-CF-005 · ComputationContext / Result / Error 与稳定错误码
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-05
- 责任工程：D1、A3、BQM、Operation、REM-004｜生产方：共享内核 + A3（上下文/结果/错误）｜消费方：BQM、Operation、导出、UI
- 请求/响应：context/result/error 三类对象（kind 判别）；Schema `computation-protocol.schema.json`
- 授权：context 携带 principal/department/requested_usages，由 A3 判定；错误不泄露字段值/中间结果/存在性
- 错误码：`COMPUTED_FIELD_DEPENDENCY_FORBIDDEN`(403)、`COMPUTED_FIELD_USAGE_FORBIDDEN`(403)、`COMPUTED_FIELD_EVALUATION_FAILED`(422)、`COMPUTED_FIELD_BUDGET_EXCEEDED`(422)、`COMPUTED_FIELD_UNSUPPORTED_MODE`(422)、`COMPUTED_FIELD_TYPE_MISMATCH`(422)、`COMPUTED_FIELD_DEPENDENCY_CYCLE`(422)、`COMPUTED_FIELD_DEPENDENCY_INVALID`(422)
- 事务语义：只读求值；无业务写入
- 幂等/并发：错误响应稳定、仅含 code/message/field_id/usage/correlation_id；结果缓存按上下文隔离
- 兼容性：新增类型与错误码；旧 Query/Operation 错误码不变
- 测试向量：正向 `computation-protocol#valid_context`、`#valid_result`、`#valid_error`；负向 `#reject_error_with_value`、`#reject_unknown_error_code`、`#reject_context_stored_mode`、`#reject_error_missing_correlation`

#### REM-CF-006 · stored 重算协议（RecalculationRequest/Status）
- 版本：v0.1-deferred｜批次：C｜冻结状态：DEFERRED｜历史关联：PCR-CF-06
- 责任工程：D1、D2、D3、迁移（011+）、D6｜生产方：D1 契约（后续阶段）｜消费方：Definition、BusinessData、Operation（后续阶段）
- 请求/响应：**完整重算协议暂缓，不产出 Schema**；仅保留模式边界与拒绝语义：stored 作为可发布计算字段被 Schema 拒绝（见 REM-CF-001/007）
- 授权：后续实现须服务端授权上下文执行并审计；首版不开放
- 错误码：首版仅 `COMPUTED_FIELD_UNSUPPORTED_MODE`(422)；重算相关错误码暂缓定义
- 事务语义：后续阶段定义重算批次/回滚；首版无事务行为
- 幂等/并发：后续阶段定义幂等键/租约/并发；首版不适用
- 兼容性：首版发布 Schema 拒绝 stored，不改变现有行为
- 测试向量：负向复用 `computed-field-definition#reject_stored_mode`；重算状态机向量暂缓（不伪造）

#### REM-CF-007 · 四种模式语义与首版范围
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-07
- 责任工程：D1、Definition、BQM、Operation、D3｜生产方：D1 契约 + Definition 发布校验｜消费方：BQM、Operation、导出、UI
- 请求/响应：模式语义表（display 纳入；business 有条件纳入且以 D7 完成为前置；query/stored 首版 Schema 拒绝）；拒绝语义见 REM-CF-001 Schema
- 授权：模式与字段 usages/依赖权限组合校验；未支持模式不得降级为普通字段
- 错误码：`COMPUTED_FIELD_UNSUPPORTED_MODE`(422)、`QUERY_DERIVED_FIELD_UNSUPPORTED`(422，过渡期保留)
- 事务语义：display 投影后计算不落库；business 在 Operation 事务快照内计算
- 幂等/并发：display 只读；business 结果不默认输出，依赖权限传播
- 兼容性：display 放行前保持既有 422 行为；query/stored 始终拒绝
- 测试向量：正向 `computed-field-definition#valid_display_field`；负向 `#reject_query_mode`、`#reject_stored_mode`、`computation-protocol#reject_context_stored_mode`

#### REM-CF-008 · 权限传播规则（read ∩ compute）
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-08
- 责任工程：A3、BQM、Operation/BEP、REM-004｜生产方：A3（依赖闭包权限决策）｜消费方：BQM、Operation、BEP、导出、UI
- 请求/响应：依赖闭包 `read` ∩ `compute` 决策；Hidden/WriteOnly 拒绝、Masked 最严传播；聚合行域先于计算
- 授权：A3 权威；`read` ≠ `compute`；不得以 read 代替 compute；失败 403 不回显
- 错误码：`COMPUTED_FIELD_DEPENDENCY_FORBIDDEN`(403)、`COMPUTED_FIELD_USAGE_FORBIDDEN`(403)、`QUERY_FIELD_FORBIDDEN`(403)
- 事务语义：授权在 SQL 编译/计算前完成；聚合关联行域内联于查询
- 幂等/并发：缓存按主体/部门/策略状态/定义版本隔离，不跨主体复用
- 兼容性：`usages == null` 旧策略兼容；新增 `compute` 仅作用于计算字段依赖
- 测试向量：负向 `computation-protocol#reject_error_with_value`（不泄露）、`#reject_unknown_error_code`；权限传播执行点向量为 R2 真实 PG 负向测试要求（见 R1-SECURITY-REVIEW）

#### REM-CF-009 · 历史版本与引擎语义版本
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-09
- 责任工程：Definition/D2、D3、D6、共享内核｜生产方：Definition 发布快照｜消费方：BQM、Operation、UI、导出
- 请求/响应：发布快照固化表达式 AST、依赖图、expression_version、函数版本集、engine_semantic_version；旧定义不漂移
- 授权：历史读取按当前主体当前授权；不得借历史版本绕过新策略
- 错误码：`COMPUTED_FIELD_EVALUATION_FAILED`、`MODULE_ARTIFACT_HASH_MISMATCH`（跨模块快照时）
- 事务语义：快照随发布事务不可变固化；stored 不改写历史（后续阶段）
- 幂等/并发：快照不可变；并发发布冲突 409
- 兼容性：旧定义无计算字段不受影响；旧 expression_version 行为保持
- 测试向量：负向 `computed-field-definition#reject_expression_version_1`、`dependency-graph#reject_budget_out_of_range`；引擎版本一致性为 R2 真实回归要求

#### REM-CF-010 · BQM 派生字段契约修正（随 display BQM 集成冻结）
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-10
- 责任工程：BQM、D6｜生产方：BQM 查询校验链｜消费方：查询端点、导出端点、UI
- 请求/响应：`QUERY_DERIVED_FIELD_UNSUPPORTED` 仅用于未支持模式/未批准字段；已批准 display 字段在投影/隐式投影按权限计算或裁剪；filter/sort/group_by/aggregate 对 display 计算字段仍拒绝
- 授权：投影按 A3 字段权限计算/裁剪；`AggregateFieldSql` 增加第二道防御
- 错误码：`QUERY_DERIVED_FIELD_UNSUPPORTED`(422)、`COMPUTED_FIELD_USAGE_FORBIDDEN`(403)
- 事务语义：只读查询；不写库
- 幂等/并发：查询只读；display 结果不缓存跨主体
- 兼容性：未批准模式下行为不变；display 放行需更新既有 2 个单测预期且不弱化拒绝覆盖
- 测试向量：正向 `computed-field-definition#valid_display_field`；负向 `computed-field-definition#reject_query_mode`、`#reject_stored_mode`；BQM 行为向量为 R2 要求

#### REM-CF-011 · `compute` 用途执行点与 BQM/Operation 调用契约
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-CF-11
- 责任工程：A3、BQM、Operation、REM-004｜生产方：A3 依赖闭包决策接口（消费 `FieldUsageCompute`）｜消费方：BQM、Operation、导出
- 请求/响应：依赖字段 `usages` 非空且缺 `compute` 时拒绝计算；不得以 `read` 代替 `compute`
- 授权：A3 权威；多角色交集；`usages == null` 兼容按协议默认计算许可
- 错误码：`COMPUTED_FIELD_USAGE_FORBIDDEN`(403)、`COMPUTED_FIELD_DEPENDENCY_FORBIDDEN`(403)
- 事务语义：执行点位于读取/计算前；无写入
- 幂等/并发：决策缓存隔离同 REM-CF-008
- 兼容性：修改 PCR-001 语义；旧策略兼容
- 测试向量：负向 `computation-protocol#reject_error_missing_correlation`、`#reject_unknown_error_code`；真实 PG 正负向量为 R2 要求

## 2. REM-002 Operation 完整业务写入（REM-OP-001..009）

#### REM-OP-001 · `operation_kind` 扩展
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-1
- 责任工程：Operation、Definition、Platform.Api｜生产方：Operation 定义契约（增量）｜消费方：Operation Runtime、Definition 校验、Platform.Api
- 请求/响应：`operation_kind` 扩展枚举：update/create/delete + child_update/child_delete/replace_child_collection/relation_link/relation_unlink/business_action/workflow_start/workflow_task_action；Schema `operation-write-extension.schema.json`
- 授权：各 kind 逐类经 A3；父/子/关系/动作授权显式配置
- 错误码：`OPERATION_FORBIDDEN`(403)、`OPERATION_ACTION_FAILED`(422/500)、未知 kind 定义校验 422
- 事务语义：单事务内业务写入 + 审计 + Outbox；Workflow 动作受理不宣称与 Workflow 同事务
- 幂等/并发：高风险 kind 强制幂等 required=true；并发按 expected_version
- 兼容性：与 operation-contract/1.0.0 向后兼容（可选增量）；未声明能力的旧读取端拒绝新 kind
- 测试向量：正向 `operation-write-extension#valid_legacy_update`、`#valid_child_update`、`#valid_workflow_start`；负向 `#reject_unknown_kind`、`#reject_unknown_property`

#### REM-OP-002 · 聚合 / 子记录命令契约（aggregate_mutations）
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-2
- 责任工程：Operation、A3、Definition｜生产方：Operation 契约 + Definition 校验｜消费方：Operation Runtime、A3、UI 动作绑定
- 请求/响应：`aggregate_mutations`（relationship_id/input_field/operation/id_field/expected_version_field/parent_binding/delete_mode）；集合替换差异语义
- 授权：父/子动作可配置（parent_authorization/child_authorization），事务内锁内复核
- 错误码：`OPERATION_CHILD_FORBIDDEN`(403)、`OPERATION_CHILD_FIELD_FORBIDDEN`(403)、`OPERATION_CHILD_NOT_FOUND`(404)、`OPERATION_CHILD_VERSION_CONFLICT`(409)、`OPERATION_CHILD_COLLECTION_INVALID`(422)
- 事务语义：整批单事务；任一失败整批回滚；审计/Outbox 同事务
- 幂等/并发：父记录版本 + 子记录版本（或集合 revision）；幂等 required=true；同版本仅一成功
- 兼容性：旧 create 子集合行为不变；新 kind 必须显式声明
- 测试向量：正向 `operation-write-extension#valid_child_update`；负向 `#reject_child_update_missing_mutations`

#### REM-OP-003 · BDM 事务协作端口契约
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-3
- 责任工程：Operation、BusinessData｜生产方：BusinessData（`IBusinessDataWritePort`）｜消费方：Operation Runtime（经 `IBusinessDataTransactionScope`）
- 请求/响应：引用校验/规范化/删除策略/关系写入/storage mapping 在 Operation 事务作用域内执行
- 授权：引用/删除策略由 BDM 权威实现；跨应用/跨实体/已删引用拒绝
- 错误码：`OPERATION_REFERENCE_INVALID`(422)、`OPERATION_DELETE_RESTRICTED`(409)
- 事务语义：同一数据库事务；mapping 元数据写入与业务事务边界对齐
- 幂等/并发：事务内锁；mapping 单行唯一约束收敛
- 兼容性：现有 create/update/delete 保留；行为收紧（原可绕过请求按 BDM 契约拒绝）需版本说明
- 测试向量：Schema 不适用；R2 真实 PG 向量（V-08/V-09）见 R1-SECURITY-REVIEW 要求

#### REM-OP-004 · Workflow 动作 Operation 化与异步受理契约
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-4
- 责任工程：Operation、Workflow、A3、Definition｜生产方：Operation（`IWorkflowActionPort` 定义 + 受理）｜消费方：Workflow 适配器实现、D3、模块快照
- 请求/响应：`workflow_start` / `workflow_task_action` + `workflow_binding`；Outbox 事件 `workflow.start.requested` / `workflow.task.action.requested`
- 授权：目标记录/任务关联记录 PDP + 记录级授权 + 字段策略；候选角色/部门仅附加约束
- 错误码：`OPERATION_WORKFLOW_ACCEPTED`(200 受理)、`OPERATION_WORKFLOW_TASK_CONFLICT`(409)、`OPERATION_ACTION_FAILED`
- 事务语义：Operation 受理事务原子写 execution/idempotency/audit/outbox；Workflow 状态独立事务；不宣称跨 Runtime 原子事务
- 幂等/并发：幂等 required=true；消费者以 operation_execution_id 幂等；任务动作要求 expected_version
- 兼容性：旧 Workflow 端点过渡期保留并收口；不复制 Workflow 引擎
- 测试向量：正向 `operation-write-extension#valid_workflow_start`；负向 `#reject_unknown_kind`；真实 PG 向量 V-15/V-16 为 R2 要求

#### REM-OP-005 · Business Action 定义与执行契约
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-5
- 责任工程：Operation、BEP、Definition、D1/D3｜生产方：Operation 定义契约 + Runtime｜消费方：BEP/Operation/Workflow 引擎（经端口）、UI、模块快照
- 请求/响应：`business_action.action_binding`（bep 固定版本 / operation_sequence 固定版本步骤）
- 授权：目标实体/记录 PDP + 记录级授权 + 字段策略；BEP read 节点经 A3
- 错误码：`OPERATION_ACTION_FAILED`(422/500)、`OPERATION_FORBIDDEN`(403)
- 事务语义：动作受理与审计/Outbox 同事务；内部步骤各自受控事务
- 幂等/并发：幂等 required=true；固定版本执行
- 兼容性：新增定义类型；旧 BEP 定义/数据兼容
- 测试向量：正向 `operation-write-extension#valid_business_action`；负向 `#reject_business_action_idempotency_false`

#### REM-OP-006 · 关系写入 Operation 契约（many-to-many link/unlink）
- 版本：v1.0-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PC-6
- 责任工程：Operation、BusinessData、A3｜生产方：Operation（relation_link/relation_unlink）｜消费方：Operation Runtime、BusinessData、UI
- 请求/响应：`relation_binding`（relationship_id/source_input_field/target_input_field），仅 many_to_many
- 授权：源/目标实体 PDP + 记录级授权 + 关系级授权
- 错误码：`OPERATION_RELATION_FORBIDDEN`(403)、`OPERATION_RELATION_INVALID`(422)、`OPERATION_RELATION_NOT_FOUND`(404)
- 事务语义：经 BDM 端口写入，审计/Outbox 同事务
- 幂等/并发：自然键或幂等键；link 重复幂等/409；unlink 不存在 404
- 兼容性：新增 kind；既有关系数据不变；旧关系端点移除前置
- 测试向量：负向 `operation-write-extension#reject_relation_link_missing_binding`；其余 R2 向量 V-17 待 Batch B 冻结

#### REM-OP-007 · 幂等 / 并发 / 错误码 / 审计 / Outbox 统一
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-7
- 责任工程：Operation、Platform.Api、Workflow、BEP｜生产方：Operation 契约常量/校验｜消费方：所有 Operation 入口、审计、Outbox 消费者
- 请求/响应：高风险 kind 强制 `idempotency_policy.required=true`；统一错误码/审计/Outbox 事件类型；异步受理状态 `Accepted`
- 授权：授权拒绝在幂等读取前返回；重放按当前权限重新校验
- 错误码：复用 `OPERATION_FORBIDDEN`、`OPERATION_FIELD_FORBIDDEN`、`OPERATION_CONCURRENCY_CONFLICT`(409)、`OPERATION_IDEMPOTENCY_CONFLICT`(409)、`OPERATION_IDEMPOTENCY_IN_PROGRESS`(409)；新增 REM-OP-002/003/006 系列错误码
- 事务语义：受理事务内业务变更 + 审计 + Outbox 原子提交；OutcomeUnknown 不自动重试
- 幂等/并发：幂等键 scope=principal；并发 expected_version；高风险缺失幂等键 400
- 兼容性：旧 `update` 幂等策略按定义配置；收紧项列入版本说明
- 测试向量：负向 `operation-write-extension#reject_business_action_idempotency_false`、`#reject_relation_link_missing_binding`；执行状态向量为 R2 要求

#### REM-OP-008 · 定义版本与能力协商
- 版本：v1.0-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PC-8
- 责任工程：Operation、Definition、D1｜生产方：Operation 定义契约｜消费方：Operation Runtime、管理端注册、Definition 校验
- 请求/响应：`schema_version` / `capabilities`（aggregate_mutations/business_action/workflow_actions/relation_write）/ 向后兼容读取
- 授权：管理端注册/发布授权；未声明能力拒绝
- 错误码：定义校验 422（未知能力/未声明能力的新 kind）
- 事务语义：发布不可变性沿用既有 definition_version 触发器
- 幂等/并发：版本唯一；并发发布冲突 409
- 兼容性：旧客户端/旧定义不受影响；新能力显式协商；回滚保留已发布定义数据
- 测试向量：正向 `operation-write-extension#valid_child_update`（含 capabilities）；负向 `#reject_unknown_kind`；版本协商向量待 Batch B 冻结

#### REM-OP-009 · A3 授权模型扩展
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-9
- 责任工程：A3、Operation、BEP、Workflow｜生产方：A3（关系级/父子动作/任务动作/BEP read 授权）｜消费方：Operation、BEP、Workflow、导出
- 请求/响应：`parent_authorization` / `child_authorization` / `relationship_authorization`；BEP read 节点经 A3；任务/动作目标授权
- 授权：A3 权威；默认动作保持旧行为（子 create、父 update），新定义必须显式声明
- 错误码：`OPERATION_FORBIDDEN`(403)、`OPERATION_CHILD_FORBIDDEN`(403)、`OPERATION_RELATION_FORBIDDEN`(403)
- 事务语义：授权在受理与锁内复核；决策不缓存跨事务
- 幂等/并发：权限变更后重放重新校验；缓存按主体/部门/策略版本隔离
- 兼容性：修改 authorization-contract/1.0.0；旧策略默认兼容需评估
- 测试向量：正向 `operation-write-extension#valid_child_update`（含授权配置）；负向向量（字段/行/关系/动作越权）为 R2 真实 PG 要求，见 R1-SECURITY-REVIEW

## 3. REM-003 BusinessModule 发布体系（REM-BDM-001..018）

#### REM-BDM-001 · BusinessModuleDefinition / BusinessModuleVersion Schema 与持久化契约
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-01
- 责任工程：D1/D2｜生产方：D1 契约 + D2 存储｜消费方：设计器、编译器、管理 API、D3
- 请求/响应：模块定义/版本（application_code/module_code/module_version/status/draft_revision/version_reference/content_hash）；Schema `business-module-definition.schema.json`
- 授权：模块管理逐动作授权（REM-BDM-015）；操作者/时间戳服务端注入
- 错误码：`MODULE_NOT_PUBLISHED`(404)、`MODULE_VERSION_NOT_FOUND`(404)、`MODULE_VERSION_CONFLICT`(409)
- 事务语义：版本自增与草稿修订同一事务；已发布版本不可变
- 幂等/并发：唯一约束 (application_code, module_code, module_version)；草稿乐观并发 expected_draft_revision
- 兼容性：新增类型；旧 Phase D 定义导入仅作草稿，需升级重校验
- 测试向量：正向 `business-module-definition#valid_draft`、`#valid_published`；负向 `#reject_missing_content_hash`、`#reject_invalid_status`

#### REM-BDM-002 · 模块版本精确引用绑定模型与产物清单/聚合哈希
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-02
- 责任工程：D1/D2 + 上游｜生产方：D2 编译器｜消费方：上游精确版本读端口、D3
- 请求/响应：`version_reference`（target_type/target_code/target_version/target_artifact_hash/mapping_version）；artifact_hash=sha256；禁止 latest/草稿/未发布
- 授权：引用解析拒绝未发布版本；哈希校验防替换
- 错误码：`MODULE_VERSION_NOT_PUBLISHED`(422)、`MODULE_BINDING_UNRESOLVABLE`(422)、`MODULE_ARTIFACT_HASH_MISMATCH`(422)
- 事务语义：绑定与产物随版本不可变存储
- 幂等/并发：哈希确定性可复算；版本不可变
- 兼容性：复用 PCR-003 `GetPublishedAsync`/`GetLatestPublishedAsync`/`ResolveExistingAsync`
- 测试向量：正向 `business-module-definition#valid_published`；负向 `#reject_latest_reference`、`#reject_published_missing_publication`

#### REM-BDM-003 · 模块发布状态机与 `publication_id` 幂等/预期修订协议
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-03
- 责任工程：D2 + 上游发布端口｜生产方：D2 编排 + 管理 API｜消费方：上游准备端口、D3
- 请求/响应：状态机 Draft→Validating→Compiling→Provisioning→Ready→Published；异常 ValidationFailed/CompilationFailed/ProvisioningFailed/PublicationFailed；`publication_id`、`expected_draft_revision`、`request_hash`；Schema `business-module-publication.schema.json`
- 授权：提交/激活需模块发布权限（module:publish / module:activate）
- 错误码：`PUBLICATION_ID_CONFLICT`(409)、`ACTIVATION_CONFLICT`(409)、`MODULE_VERSION_CONFLICT`(409)
- 事务语义：状态迁移持久化；发布记录不可变；激活事务 CAS
- 幂等/并发：同 publication_id 同意图幂等复用；不同意图 409；同目标版本并发仅一 job
- 兼容性：新增端点/资源；旧发布端点形状保持
- 测试向量：正向 `business-module-publication#valid_published`、`#valid_provisioning`；负向 `#reject_published_not_activated`、`#reject_invalid_state`、`#reject_failed_without_diagnostics`

#### REM-BDM-004 · 持久化发布 job / 租约 / 代次 / 重试与收据查询协议
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-04
- 责任工程：D2 + 上游｜生产方：D2 publication job/收据存储｜消费方：管理 API、Worker、上游端口
- 请求/响应：publication job（attempt_count/max_attempts/lease_owner/lease_until/generation/diagnostics）；provisioning_receipt 唯一约束；收据查询响应
- 授权：查询需模块发布/历史读取授权；收据终态不可改
- 错误码：`MODULE_VERSION_NOT_FOUND`(404)、`PUBLICATION_ID_CONFLICT`(409)
- 事务语义：租约/代次持久化；收据与状态更新事务化；过期 worker 写回被 generation 拒绝
- 幂等/并发：同标识重试复用收据；多实例仅一个有效租约
- 兼容性：新增表/端点；不复用 operation.outbox_event/workflow.event_inbox 数据表
- 测试向量：正向 `business-module-publication#valid_provisioning`；负向 `#reject_failed_receipt_without_error_code`、`#reject_invalid_state`

#### REM-BDM-005 · 上游分阶段准备端口（不可见版本化工件 + 就绪校验）
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-05
- 责任工程：Definition/Operation/BEP/Workflow/UI/Query/Permission/StorageMapping｜生产方：各上游 `PrepareInvisibleVersionAsync`/`GetReceiptAsync`｜消费方：D2 发布编排
- 请求/响应：按 publicationId/内容哈希幂等准备；产物默认不可见；返回收据
- 授权：准备阶段工件不可被运行时/普通管理读取；权限受控
- 错误码：`MODULE_BINDING_UNRESOLVABLE`(422)、`MODULE_ARTIFACT_HASH_MISMATCH`(422)
- 事务语义：准备独立事务；不修改已发布版本；失败无可见残留
- 幂等/并发：按 publicationId/哈希幂等；重试复用已有收据
- 兼容性：新增能力；旧发布语义保留；上游未提供时模块不可发布
- 测试向量：Schema 不适用；真实 PG 不可见性/幂等向量为 R2 要求

#### REM-BDM-006 · 共用激活事务 / 激活指针协议
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-06
- 责任工程：上游 + D2｜生产方：D2 激活事务 + 上游激活指针｜消费方：运行时解析器、管理 API
- 请求/响应：输入 publication_id / expected_previous_publication_id / expected_generation；校验收据与哈希；切换激活指针；写不可变 publication_record
- 授权：激活需高权限（module:activate）；记录操作者
- 错误码：`ACTIVATION_CONFLICT`(409)、`MODULE_ARTIFACT_HASH_MISMATCH`(422)
- 事务语义：同一受审短事务切换 D2 与上游指针；任一失败整体回滚；提交结果未知按 publication_id 查询
- 幂等/并发：CAS 防并发覆盖；两实例同时激活仅一个成功；回滚=新版本
- 兼容性：新增端口/字段；旧端点不变
- 测试向量：正向 `business-module-publication#valid_published`；负向 `#reject_published_not_activated`

#### REM-BDM-007 · 发布期 Storage Mapping 幂等准备端口
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-07
- 责任工程：BusinessData + D2｜生产方：`IStorageMappingProvisioner`（BusinessData）｜消费方：D2 发布编排
- 请求/响应：`EnsureProvisionedAsync(...) → receipt(mappingVersion, mappingHash, status)`
- 授权：记录操作者/发布标识；不绕过兼容性检查
- 错误码：`MODULE_BINDING_UNRESOLVABLE`(422)
- 事务语义：确定性编译 + 兼容性检查 + 单次插入；破坏性失败 422 无残留
- 幂等/并发：复用唯一约束 `uq_storage_mapping_entity_def_ver`；并发两实例单行
- 兼容性：保留 `ResolveOrCompileAsync` 写路径与 `ResolveExistingAsync` 纯读；新增显式发布期入口
- 测试向量：Schema 不适用；真实 PG 幂等/无残留向量为 R2 要求

#### REM-BDM-008 · 运行时模块版本解析与精确绑定固定协议
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-08
- 责任工程：D3 + BDM/BQM/Operation/BEP/Workflow/UI/A3｜生产方：`IBusinessModuleRuntimeResolver`（D1 契约）｜消费方：各运行时按绑定精确版本调用只读端口
- 请求/响应：`ResolvePublishedModuleAsync(app, moduleCode, moduleVersion?)` 返回不可变快照（publication_id/artifact_hash/bindings[]）
- 授权：仍按当前主体执行 A3/BQM 授权；模块发布不成为授权旁路
- 错误码：`MODULE_NOT_PUBLISHED`(404)、`MODULE_VERSION_NOT_FOUND`(404)、`MODULE_BINDING_UNRESOLVABLE`(422)
- 事务语义：只读快照；无供给副作用
- 幂等/并发：会话固定版本；禁止缺省回落 latest
- 兼容性：新增端口；非模块调用保持现有语义
- 测试向量：Schema 不适用；固定版本/无回落向量为 R2 要求

#### REM-BDM-009 · 历史模块版本纯读与错误语义协议
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-09
- 责任工程：D3 + 上游｜生产方：各域历史只读端口｜消费方：管理端历史查看、审计、运行时指定版本
- 请求/响应：只读 module.version + version_reference + compiled_artifact + publication_record；全链路 SELECT；历史版本不接受写命令
- 授权：历史读取按当前主体授权与当前数据契约，不放宽权限
- 错误码：`MODULE_BINDING_UNRESOLVABLE`(422)、`STORAGE_MAPPING_NOT_FOUND`(422)、`MODULE_ARTIFACT_HASH_MISMATCH`(422)
- 事务语义：纯读，无供给/写入
- 幂等/并发：可并发读；结果不漂移
- 兼容性：与 PCR-003 纯读语义一致
- 测试向量：Schema 不适用；历史纯读向量为 R2 要求

#### REM-BDM-010 · Query Definition 版本 / 发布 / 不可变契约
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PC-10
- 责任工程：Query/BQM、Definition（若选 A）、D2｜生产方：Query（版本化查询定义/产物）｜消费方：模块快照、导出编排、BQM
- 请求/响应：A（Definition 新增 query_definition 类型）或 B（模块快照内嵌不可变查询产物），待 Query 负责人裁定
- 授权：查询定义发布需授权；运行时字段用途/记录范围由 A3/BQM 当前策略执行
- 错误码：`MODULE_VERSION_NOT_PUBLISHED`(422)、`MODULE_BINDING_UNRESOLVABLE`(422)
- 事务语义：定义发布与不可变版本同一事务
- 幂等/并发：版本唯一；并发发布冲突 409
- 兼容性：现有即席查询 API 不变；新增定义式查询能力
- 测试向量：Schema 暂不产出（待裁定 A/B）；R2 真实 PG 向量要求见工作包

#### REM-BDM-011 · UiDefinition 不可变版本 / 发布 / 精确读 / 引用校验协议
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PC-11
- 责任工程：C 层 / Platform.Infrastructure.Ui / D5｜生产方：UiDefinition 发布工件存储｜消费方：D5、模块快照、运行时宿主
- 请求/响应：版本化不可变发布工件（page_id/version/content_hash/status/published_at）；草稿 base_revision 乐观并发；服务端校验 command 引用的 operation_id/version 已发布
- 授权：发布需授权；已发布不可改不可删；普通用户不得读草稿
- 错误码：`MODULE_VERSION_NOT_PUBLISHED`(422)、`MODULE_BINDING_UNRESOLVABLE`(422)
- 事务语义：发布产生不可变版本；草稿与发布分离
- 幂等/并发：发布版本唯一；并发发布冲突 409
- 兼容性：现有 GET/PUT/validate/preview 路径尽量保持；旧数据按草稿迁移
- 测试向量：Schema 暂不产出（Batch B）；R2 要求见 REM-005

#### REM-BDM-012 · Permission Definition 版本 / 发布 / 不可变与模块绑定协议
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PC-12
- 责任工程：Authorization/A3、D2｜生产方：A3（权限定义版本/不可变快照）｜消费方：模块快照、运行时授权（当前主体 + 绑定权限快照）
- 请求/响应：权限定义版本/哈希 + published_at；运行时授权状态由 A3 管理，不因模块发布永久冻结；引入权限策略版本与授权状态修订号
- 授权：高敏感；发布/激活需专门权限
- 错误码：`MODULE_BINDING_UNRESOLVABLE`(422)、`MODULE_VERSION_NOT_PUBLISHED`(422)
- 事务语义：发布不可变；历史模块读取按当前主体授权
- 幂等/并发：版本唯一；并发发布冲突 409
- 兼容性：现有策略存储/查询保留；旧策略按当前生效版本初始化
- 测试向量：Schema 暂不产出（Batch B）；越权负向为 R2 要求

#### REM-BDM-013 · 计算字段与模块定义关系（并入 REM-003 版本依赖模型）
- 版本：v0.1-merged｜批次：B（并入）｜冻结状态：PROPOSED｜历史关联：PC-13
- 责任工程：Definition/Query/模块版本依赖模型｜生产方：并入 REM-BDM-002 的 `version_reference`（target_type 含 `computed_field`）与 REM-BDM-001 模块版本｜消费方：模块发布、运行时解析
- 请求/响应：**不再建立独立版本轴、不单独定义协议**；计算字段作为 `target_type=computed_field` 的精确版本引用随模块版本绑定；计算字段定义/依赖图/表达式版本由 REM-CF-001/002/004/009 定义
- 授权：随模块发布与计算字段权限传播（REM-CF-008/011）
- 错误码：`MODULE_BINDING_UNRESOLVABLE`(422)、`MODULE_VERSION_NOT_PUBLISHED`(422)、`COMPUTED_FIELD_UNSUPPORTED_MODE`(422)
- 事务语义：随 REM-BDM-002/006 发布与激活事务
- 幂等/并发：随模块版本唯一与 CAS
- 兼容性：不新增重复版本轴；引用精确版本
- 测试向量：正向 `business-module-definition#valid_published`（含 target_type 枚举）；负向 `#reject_latest_reference`

#### REM-BDM-014 · 平台发布前统一校验与发布事务化
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-14
- 责任工程：Definition/Operation/BEP/Workflow｜生产方：各域发布入口（统一校验 + 事务）｜消费方：管理 API、D2 模块发布
- 请求/响应：同事务锁定义主行+目标版本；按预期修订校验；重跑 Schema/语义/图校验；返回幂等收据
- 授权：发布权限校验；服务端操作者
- 错误码：`MODULE_VERSION_CONFLICT`(409)、校验失败 422
- 事务语义：校验与状态迁移同一事务
- 幂等/并发：可选幂等键；并发发布冲突 409
- 兼容性：现有 API 路径/响应形状保持；不传幂等键时保持现有行为但补事务化校验
- 测试向量：Schema 不适用；并发/损坏草稿发布向量为 R2 要求

#### REM-BDM-015 · 模块管理逐动作授权与审计协议
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-15
- 责任工程：A3 / Platform.Api｜生产方：A3（模块管理动作策略）｜消费方：模块管理 API、审计
- 请求/响应：动作集合 `module:create`、`module:edit_draft`、`module:validate`、`module:publish`、`module:activate`、`module:read_draft`、`module:read_history`、`module:read_publication`
- 授权：逐动作授权，默认拒绝；操作者/关联 ID 仅来自服务端身份
- 错误码：401 / 403 `MODULE_FORBIDDEN`
- 事务语义：审计与操作同请求记录；审计不可篡改
- 幂等/并发：逐动作策略判定；不缓存跨主体
- 兼容性：新增策略/动作；管理员可映射为拥有全部动作
- 测试向量：负向授权向量为 R2 真实 PG 要求；Schema 不适用

#### REM-BDM-016 · 缓存失效与事实来源协议
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PC-16
- 责任工程：D2/D3｜生产方：D2 激活指针/代次｜消费方：D3 各运行时缓存（若引入）
- 请求/响应：PostgreSQL 唯一事实来源；缓存键含 (application_id, module_code, module_version, publication_id, generation/artifact_hash)
- 授权：不缓存未授权数据；激活后旧版本不得继续服务
- 错误码：不新增对外错误码
- 事务语义：激活后按指针代次失效
- 幂等/并发：多实例不依赖进程内通知
- 兼容性：当前无缓存，新增约束无行为破坏
- 测试向量：Schema 不适用；多实例/重启一致性为 R2 要求

#### REM-BDM-017 · 模块错误码 / HTTP 语义 / 发布收据响应 Schema
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-17
- 责任工程：D1/D2/API/客户端｜生产方：D1 契约 + Platform.Api｜消费方：管理客户端、上游、D3
- 请求/响应：错误码 `MODULE_NOT_PUBLISHED`(404)、`MODULE_VERSION_NOT_FOUND`(404)、`MODULE_VERSION_NOT_PUBLISHED`(422)、`MODULE_BINDING_UNRESOLVABLE`(422)、`MODULE_ARTIFACT_HASH_MISMATCH`(422)、`PUBLICATION_ID_CONFLICT`(409)、`ACTIVATION_CONFLICT`(409)、`MODULE_VERSION_CONFLICT`(409)；发布状态/收据响应 Schema（见 `business-module-publication.schema.json`）
- 授权：错误不泄露未授权存在性；精确目标仅在授权响应中返回
- 错误码：见上
- 事务语义：查询只读
- 幂等/并发：按 publication_id 幂等查询
- 兼容性：新增错误码/资源；复用现有错误信封
- 测试向量：负向 `business-module-publication#reject_invalid_state`、`#reject_failed_without_diagnostics`；错误码 HTTP 映射为 R2 契约测试要求

#### REM-BDM-018 · 新增迁移 011+（仅增量）
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PC-18
- 责任工程：D2/上游/迁移运行器｜生产方：迁移脚本 011+｜消费方：各模块存储、测试数据库
- 请求/响应：仅新增迁移（`011_business_module_definition_and_publication.sql` 及后续）；**不修改 001–010**
- 授权：最小权限；不暴露私表
- 错误码：不适用
- 事务语义：迁移幂等可重放；触发器保护不可变
- 幂等/并发：`IF NOT EXISTS`/`CREATE OR REPLACE FUNCTION`/`DROP TRIGGER IF EXISTS`
- 兼容性：增量表/索引/触发器；旧数据无影响；回滚不执行破坏性 DROP
- 测试向量：Schema 不适用；迁移幂等/重放为 R2 真实 PG 要求（**本轮不执行迁移**）

## 4. REM-004 导出能力（REM-EX-001..010）

#### REM-EX-001 · 导出端点组
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-01
- 责任工程：D1、D3/Platform.Api、D6｜生产方：Platform.Api（导出端点）｜消费方：UI 导出入口、外部受控客户端
- 请求/响应：`POST .../exports`、`GET .../exports/{exportId}`、`POST .../exports/{exportId}/cancel`、`POST .../exports/{exportId}/download-token`、`GET .../exports/download/{token}`（首版仅同步 CSV 必需 `POST .../exports`）
- 授权：认证 + 业务主体校验（拒绝 bootstrap）+ 应用级授权；任务/文件仅创建主体访问
- 错误码：`EXPORT_AUTHORIZATION_DENIED`(403)、`EXPORT_NOT_FOUND`(404)、`EXPORT_LIMIT_EXCEEDED`(413/422)、`EXPORT_CONCURRENCY_EXCEEDED`(429)、`EXPORT_TIMEOUT`(504)
- 事务语义：同步导出只读；异步任务状态机（暂缓，Batch C）
- 幂等/并发：同步可选 idempotency_key；每主体并发限制
- 兼容性：新端点，无旧客户端破坏
- 测试向量：Schema 见 `export-request`；端点/错误码向量为 Batch B 冻结后 R2 要求

#### REM-EX-002 · 导出请求 DTO
- 版本：v1.0-draft（Batch B 草案）｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-02
- 责任工程：D1、BQM、D3、REM-005｜生产方：D1 契约（导出 DTO）｜消费方：导出编排层、BQM 校验链、UI
- 请求/响应：复用 BQM QueryRequest 子集 + `fields`（显式字段，禁止 `*`）+ `format=csv` + `mode=sync|async` + `idempotency_key`；Schema `export-request.schema.json`
- 授权：字段集合服务端按 A3 确定；显式不可导出字段整单 403、不生成文件
- 错误码：`EXPORT_AUTHORIZATION_DENIED`(403)、`QUERY_FIELD_USAGE_FORBIDDEN`(403)、`EXPORT_LIMIT_EXCEEDED`(413/422)
- 事务语义：只读；不生成部分文件
- 幂等/并发：idempotency_key 绑定请求指纹；并发按主体限额
- 兼容性：新增 DTO，不改查询契约
- 测试向量：正向 `export-request#valid_sync_csv`；负向 `#reject_wildcard_field`、`#reject_unsupported_format`、`#reject_missing_fields`、`#reject_unknown_property`

#### REM-EX-003 · `export` 用途执行点
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-03
- 责任工程：BQM、A3、D3｜生产方：BQM 导出校验链（消费 `FieldUsageExport`）｜消费方：导出端点、导出编排
- 请求/响应：根实体/关联/嵌套实体逐字段校验：`usages == null` 兼容旧行为；`usages != null` 必须含 `export` 且叠加 `read`；Hidden/WriteOnly 拒绝；Masked 脱敏
- 授权：A3 权威；执行前 SQL 校验；失败 403 稳定码且不回显
- 错误码：`QUERY_FIELD_USAGE_FORBIDDEN`(403)、`EXPORT_AUTHORIZATION_DENIED`(403)
- 事务语义：SQL 执行前完成；禁止先全查再过滤
- 幂等/并发：只读；策略变更即时生效（fail-closed）
- 兼容性：`usages==null` 旧行为不变；仅导出端点新增检查
- 测试向量：Schema 不适用；真实 PG 负向向量为 R2 要求（缺 export、Hidden/WriteOnly、Masked、关联）

#### REM-EX-004 · 导出 Action 语义
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-04
- 责任工程：A3、BQM、D3｜生产方：A3（Action 匹配语义）｜消费方：BQM 导出校验、审计
- 请求/响应：Phase 1 复用 `Action=read` + 字段 `export` 用途；若 A3 要求独立 `Action=export`，需扩展 `AuthorizationRequest` 并保持旧策略兼容与默认拒绝
- 授权：默认拒绝、显式 deny 优先、Indeterminate fail-closed；拒绝 bootstrap
- 错误码：`EXPORT_AUTHORIZATION_DENIED`(403)
- 事务语义：只读判定
- 幂等/并发：不缓存跨主体
- 兼容性：若新增 action 需说明旧租户默认拒绝
- 测试向量：Schema 不适用；A3 单元/真实 PG 向量为 R2 要求

#### REM-EX-005 · 导出任务协议与状态机
- 版本：v0.1-deferred｜批次：C｜冻结状态：DEFERRED｜历史关联：PCR-EX-05
- 责任工程：D3/Platform.Api、BQM、A3、D1、迁移 011+｜生产方：后续阶段任务框架｜消费方：后续阶段异步导出
- 请求/响应：**暂缓，不产出 Schema**；首版仅同步 CSV（≤2,000 行，显式超限失败，不静默截断）
- 授权：后续阶段任务仅创建主体访问、执行时重新 PDP 鉴权
- 错误码：首版仅 `EXPORT_LIMIT_EXCEEDED`、`EXPORT_NOT_READY`、`EXPORT_TIMEOUT`；任务状态机错误码暂缓
- 事务语义：暂缓定义；首版同步路径无任务表
- 幂等/并发：首版按请求幂等键/并发限额；异步租约/重试暂缓
- 兼容性：新协议后续阶段；同步先行
- 测试向量：首版负向复用 `export-request#reject_unsupported_format`；异步状态机向量暂缓（不伪造）

#### REM-EX-006 · 下载令牌协议
- 版本：v0.1-deferred｜批次：C｜冻结状态：DEFERRED｜历史关联：PCR-EX-06
- 责任工程：D3/Platform.Api、A3、D1、文件存储（后续阶段）｜生产方：后续阶段文件/令牌服务｜消费方：后续阶段下载端点
- 请求/响应：**暂缓，不产出 Schema**；短期不透明令牌/哈希存储/主体绑定/一次性或限次/TTL 后续定义
- 授权：后续阶段绑定主体与部门；过期/撤销/篡改/跨主体统一拒绝；不暴露路径
- 错误码：`EXPORT_DOWNLOAD_TOKEN_INVALID`(401/403)（保留名，暂缓实现）
- 事务语义：暂缓
- 幂等/并发：暂缓
- 兼容性：同步导出不涉及
- 测试向量：无（Batch C 暂缓）

#### REM-EX-007 · 导出审计事件
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-07
- 责任工程：A3（`IAuditTrail`/`auth.audit_event`）、D3、D6｜生产方：导出编排 + 审计 | 消费方：审计查询、合规
- 请求/响应：`export.requested/completed/failed/cancelled/downloaded/token_issued/token_rejected`；字段：主体/部门/应用/实体/定义版本/字段集合/筛选摘要/排序摘要/行数/字节数/file_id/export_id/阶段/错误码/correlation_id
- 授权：append-only；拒绝/失败也记录但不泄露存在性
- 错误码：审计失败不影响主流程但告警
- 事务语义：审计追加；不记录受限值/原值/文件内容/令牌明文
- 幂等/并发：事件按 export_id/correlation_id 关联
- 兼容性：复用现有 append-only 表
- 测试向量：Schema 不适用；审计内容断言为 R2 要求

#### REM-EX-008 · 导出限额 / 配置
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-08
- 责任工程：D1、D3/Platform.Api、BQM｜生产方：配置契约 + 导出编排｜消费方：导出端点、BQM 分页执行
- 请求/响应：`SyncMaxRows`(2,000)、`MaxRows`(50,000)、`MaxFileBytes`(50MB)、`MaxFields`(50)、超时/TTL/并发/CSV 注入防护；分页语义需先解决 BQM `MaxResultRows=1000` 静默截断
- 授权：超限显式失败并清理；不静默截断
- 错误码：`EXPORT_LIMIT_EXCEEDED`(413/422)、`EXPORT_TIMEOUT`(504)、`EXPORT_CONCURRENCY_EXCEEDED`(429)
- 事务语义：只读；失败清理临时文件
- 幂等/并发：每主体并发限制；分页顺序稳定
- 兼容性：新配置默认值；不改查询端点限额
- 测试向量：负向 `export-request#reject_wildcard_field`；限额/分页向量为 R2 要求

#### REM-EX-009 · to-many 主从明细导出（方案 A）
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-09
- 责任工程：BQM、D3、D1、REM-005｜生产方：导出编排层（按子实体分批 BQM）｜消费方：导出端点、UI
- 请求/响应：方案 A：对子实体发起以子实体为根的 BQM 查询，按父引用字段 `in` 父 ID 分批（≤200）；不修改 BQM 查询契约
- 授权：同一主体 + 子实体 A3/`export` 校验；行范围与字段用途同样校验
- 错误码：`EXPORT_LIMIT_EXCEEDED`、`QUERY_FIELD_USAGE_FORBIDDEN`(403)
- 事务语义：只读分批；父/子记录一致性策略随实现定义
- 幂等/并发：分批稳定排序；行数计入总限额
- 兼容性：不改 BQM 契约（方案 B 需版本兼容，不采用）
- 测试向量：Schema 不适用；分批边界/子实体越权向量为 R2 要求

#### REM-EX-010 · 计算字段导出依赖传播接口
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-EX-10
- 责任工程：REM-001、REM-004、A3｜生产方：REM-001 依赖图/权限判定接口｜消费方：导出校验链
- 请求/响应：导出字段自身 `export`+`read` ∩ 依赖闭包 `read` ∩ 依赖 `compute` ∩ 聚合叶子 `aggregate` 与目标实体范围 ∩ 最严脱敏
- 授权：依赖字段受限 → 派生字段不可导出；失败统一 403 且不含依赖值
- 错误码：`COMPUTED_FIELD_USAGE_FORBIDDEN`(403)、`COMPUTED_FIELD_DEPENDENCY_FORBIDDEN`(403)、`QUERY_DERIVED_FIELD_UNSUPPORTED`(422 基线)
- 事务语义：只读；计算在查询投影内
- 幂等/并发：缓存隔离同 REM-CF-008
- 兼容性：基线派生字段拒绝行为不变；REM-001 落地后接入
- 测试向量：负向 `computed-field-definition#reject_query_mode`；REM-001 向量在导出端点复跑为 R2 要求

## 5. REM-005 UI Definition 适配与 C Runtime 集成（REM-UI-001..006）

#### REM-UI-001 · BusinessModule View Definition 契约与唯一 UiDefinition 适配器
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-UI-01
- 责任工程：D1 + C + D5｜生产方：D1 契约（View Definition）+ D5 唯一适配器 `toUiDefinition`｜消费方：C 层编译链、D5、模块快照
- 请求/响应：`BusinessModuleViewDefinition`（view_type/entity/fields/actions/query/form/detail/permissions/responsive）；Schema `business-module-view-definition.schema.json`；输出标准 UiDefinition 1.0.0
- 授权：动作精确绑定 `operation_id@operation_version`；无 Operation 表单提交在适配器阶段拒绝；禁止私有 JSON 映射通道
- 错误码：适配器诊断 `ADAPTER_UNSUPPORTED_FIELD`、`ADAPTER_MISSING_SUBMIT_OPERATION`、`ADAPTER_UNSUPPORTED_CONDITION`、`ADAPTER_UNKNOWN_COMPONENT`(422)
- 事务语义：适配器纯函数、确定性、无副作用
- 幂等/并发：确定性输出可重复
- 兼容性：不改变既有 UiDefinition 1.0.0；旧参数约定过渡兼容
- 测试向量：正向 `business-module-view-definition#valid_list_view`、`#valid_form_view`；负向 `#reject_form_missing_submit`、`#reject_missing_entity`、`#reject_action_missing_version`、`#reject_private_parameters_channel`、`#reject_invalid_view_type`

#### REM-UI-002 · 节点条件求值、表达式供给与 `display_rules` 执行
- 版本：v0.1-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-UI-02
- 责任工程：C + D｜生产方：C 宿主条件求值器 + D 表达式注册来源｜消费方：RuntimePageHost、PreviewPanel、RenderPlanRenderer
- 请求/响应：`visible_when`（ConditionRef 与受限 AST）、`display_rules`（condition+target+effect show/hide/enable/disable/require/readonly）；统一 conditionResolver
- 授权：条件不得作为权限替代；权限兜底由服务端 A3/BQM
- 错误码：`CONDITION_UNRESOLVED`、求值失败 fail-closed 诊断
- 事务语义：只读求值，无副作用
- 幂等/并发：同源求值，预览与生产一致
- 兼容性：现有 ConditionRef 结构不变；旧定义无 visible_when 不受影响
- 测试向量：Schema 暂不产出（复用既有 ui schema + R2 向量）；条件求值正反例为 R2 要求

#### REM-UI-003 · 组件扩展与业务语义组件（统一到 RenderPlan）
- 版本：v0.1-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-UI-03
- 责任工程：C｜生产方：C 层 Component Registry（`data.business_list`、`form.form`、`detail.detail` 等）｜消费方：RuntimePageHost、PreviewPanel、D5、D6
- 请求/响应：业务语义内置组件 + 受控 props_schema/capabilities/data_bindings；`RuntimePageHost` 只渲染 `RenderPlanRenderer`，下线 ListRenderer/FormRenderer/DetailView 生产分支
- 授权：组件白名单/ABI 校验；禁止 external/network_access；数据访问仅经绑定适配器
- 错误码：未知组件/非法 props 拒绝（422 诊断）
- 事务语义：无副作用渲染
- 幂等/并发：确定性编译/渲染
- 兼容性：保留既有内置组件与 `data.data_list`；旧定义可编译
- 测试向量：Schema 不产出新文件；预览/生产同路径 deep-equal 为 R2 E2E 要求

#### REM-UI-004 · 数据绑定与动作运行时补齐
- 版本：v0.1-draft｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-UI-04
- 责任工程：C｜生产方：C 运行时绑定/动作适配｜消费方：RuntimePageHost、D5、D3 Operation
- 请求/响应：`readonly_resource` 加载；context 参数解析；filters/selection 白名单传递；动作确认/结果处理/`input_mapping`/`refresh_bindings`
- 授权：动作必须服务端 Operation 授权；无 Operation 表单提交拒绝（适配器+运行时双防线）；禁止回落 RecordApiAdapter 直写
- 错误码：forbidden/unauthorized 结构化状态；`CONDITION_UNRESOLVED` 等诊断
- 事务语义：动作经 Operation 受控事务；客户端仅发起
- 幂等/并发：Operation 幂等键/If-Match/超时不重试
- 兼容性：现有 `bqm_query` 行为保持；新增参数解析/触发类型为增量
- 测试向量：Schema 暂不产出（Batch B）；R2 向量要求见 REM-005

#### REM-UI-005 · 字段权限状态标准映射
- 版本：v1.0-draft（Batch B 草案）｜批次：B｜冻结状态：PROPOSED｜历史关联：PCR-UI-05
- 责任工程：C + A3｜生产方：A3 决策 + C 字段状态通道｜消费方：RenderPlan 组件、D5 适配器、D5 页面
- 请求/响应：字段权限状态 `hidden|readonly|masked|write_only|read|edit`，`authoritative` 必须为 false（仅展示层）；Schema `field-permission-state.schema.json`
- 授权：前端状态不构成授权门；服务端 BQM `EnsureFieldReadable`/A3/Operation 为最终裁决
- 错误码：权限拒绝映射结构化 forbidden 状态与诊断
- 事务语义：只读状态通道
- 幂等/并发：服务端结果优先覆盖本地提示
- 兼容性：新增可选字段；旧定义缺省由服务端结果决定
- 测试向量：正向 `field-permission-state#valid_masked`、`#valid_hidden`；负向 `#reject_authoritative_true`、`#reject_masked_without_strategy`、`#reject_invalid_state`、`#reject_missing_field_id`

#### REM-UI-006 · 已发布 UI 工件、版本绑定与管理/运行面分离
- 版本：v1.0-draft｜批次：A｜冻结状态：FROZEN｜历史关联：PCR-UI-06
- 责任工程：C + Definition/BDM + A3｜生产方：C 层发布工件存储 + BDM 精确绑定｜消费方：RuntimePageHost、UiDefinitionApiClient、D5
- 请求/响应：发布快照绑定 UiDefinition 版本/哈希、Registry 版本、Operation/BQM/View Model 版本；新增已发布只读端点；validate/preview 与前端权威编译器对齐，禁止 `mock:true` 当预览
- 授权：管理端点维持 PlatformAdminPolicy；已发布只读端点按 A3 授权，普通用户不得读草稿
- 错误码：`MODULE_VERSION_NOT_PUBLISHED`(422)、`MODULE_BINDING_UNRESOLVABLE`(422)、403 未授权
- 事务语义：发布产生不可变版本；草稿与发布分离
- 幂等/并发：发布版本唯一；并发发布冲突 409
- 兼容性：保留现有管理端 GET/PUT/validate/preview 与草稿存储；新增发布/只读端点为增量
- 测试向量：Schema 暂不产出（复用 REM-BDM-011/UI-001 产物）；发布/只读/历史不漂移为 R2 真实 PG E2E 要求

## 6. 交叉引用

- Schema 与向量映射：[R1-PROTOCOL-SCHEMAS.md](R1-PROTOCOL-SCHEMAS.md)
- 依赖图：[R1-DEPENDENCY-MAP.md](R1-DEPENDENCY-MAP.md)
- 兼容性矩阵：[R1-COMPATIBILITY-MATRIX.md](R1-COMPATIBILITY-MATRIX.md)
- 安全审查：[R1-SECURITY-REVIEW.md](R1-SECURITY-REVIEW.md)
- 契约测试报告：[R1-CONTRACT-TEST-REPORT.md](R1-CONTRACT-TEST-REPORT.md)
- Gate R1 审核报告：[R1-GATE-REPORT.md](R1-GATE-REPORT.md)
- R2 实施计划：[R2-IMPLEMENTATION-PLAN.md](../r2/R2-IMPLEMENTATION-PLAN.md)

> 冻结声明：Batch A 34 项已于 2027-01-01 经项目负责人批准冻结；Batch B 17 项仍为 `PROPOSED`；Batch C 3 项仍为 `DEFERRED`。R2 仅可实施 Batch A，不得越界实现 B/C。原 JSON Schema `$id` URI 保持原样以维持引用稳定，其冻结状态以本登记册与 DECISION-001 §9 为准。

---

## R2 协议决策批准增补（2027-01-02）

- 批准来源：项目负责人于 2027-01-02 在 ChatGPT 对 `R2-PROTOCOL-DECISION-PROPOSALS.md` 中 R2-DEC-01 至 R2-DEC-13 的全部推荐方案作出明确整体批准。
- 批准范围：仅上述 13 项 R2 决策；**不等于** R1 Batch B 其余 17 项或 Batch C 3 项整体获批。
- 执行效力：上述 13 项作为 R2 实施的已批准协议修订基线。各项落地时必须在对应 REM 协议条目、Schema、vectors、Contracts 与测试中形成可追踪修订记录。
- 冲突处理：如与既有 Batch A FROZEN 条目冲突，保留历史版本并新增明确 amendment（关联 R2-DEC 编号）；禁止静默改写或绕过冻结合同。
- 版本/兼容：每项 Schema/Contract 变更均须声明版本与兼容策略；消费者不得通过 latest/Draft fallback 规避精确版本约束。
- 详细决策与批准表：见 [R2-PROTOCOL-DECISION-PROPOSALS.md](../r2/R2-PROTOCOL-DECISION-PROPOSALS.md) §17。
