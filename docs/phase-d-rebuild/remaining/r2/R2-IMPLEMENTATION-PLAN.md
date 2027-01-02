# Gate R2 实施计划（Batch A only）

- 决策日期：2027-01-01
- 状态：**APPROVED_TO_START**
- 主线：`main`（单人开发期唯一工作主线；不创建 feature/fix 分支，不使用 PR）
- 基线提交：`24a01cfb3d4692e892c344b03130a3ca27315e6f`（计划建立时 main HEAD）
- 冻结批准：[DECISION-001.md §9](../DECISION-001.md)
- 唯一协议基准：[R1-PROTOCOL-REGISTER.md](../r1/R1-PROTOCOL-REGISTER.md)

## 1. 授权边界

R2 实施范围为 Batch A 34 项，加上项目负责人于 2027-01-02 明确批准的 R2-DEC-01 至 R2-DEC-13 协议修订及其严格限定的实现子集。R2-DEC-09..13 只授权提案中列明的 Query exact-version/list subset、display_rules、ConditionRef、Detail/Form locator 与 field permission projection，不代表 Batch B 整体获批。

Batch B 其余项目（例如完整导出、完整 Query 高级能力、stored 重算、异步导出/下载令牌）及 Batch C 仍未获准；可以只读调查，不得新增生产行为。未批准的多对多关系写入、任意 SQL/JavaScript、第二套授权/查询/表达式/UI Runtime 和 Phase E 产品功能均不在本轮范围。

## 2. 冻结协议工作包

| 工作包 | 冻结范围 | 权威生产方 |
|---|---|---|
| REM-001 计算字段 | REM-CF-001/002/003/004/005/007/008/009/010/011 | Definition + 共享表达式内核 + A3/BQM |
| REM-002 Operation | REM-OP-001/002/003/004/005/007/009 | Operation + A3 + BusinessData；Workflow 通过 Operation.Contracts 端口 |
| REM-003 BusinessModule | REM-BDM-001..009、014、015、017、018 | BusinessModule / Definition / Operation / A3 |
| REM-005 UI Runtime | REM-UI-001/002/003/006 | C Runtime 唯一编译/渲染链 + D View 适配器 |

## 3. 实施顺序

### 执行策略覆盖（项目负责人 2027-01-01 明确批准）

采用 **开发优先、验证后置**：开发期间不等待 GitHub Actions 排队或完成，不因 CI 状态阻塞后续功能实现；先完成 R2 Batch A 全部可实施功能，再集中执行后端测试、真实 PostgreSQL 集成测试、前端 typecheck/lint/test/build、Playwright E2E 与 GitHub Actions，并按根因集中修复。开发期间可做必要的代码阅读、静态推理和小范围本地检查，但不得将未执行的检查描述为通过。

该执行策略只调整工作顺序，不豁免协议、安全、事务、并发、幂等、不可变性或 R2 出口验收要求。R2-DEC-01..13 已批准范围可以按提案推进协议/实现；其他 Batch B/C 依赖及范围外 PCR 仍必须 fail-closed，不得擅自扩大批准边界。

### R2-0：主线基线确认（验证后置）

确认 main 基线、工作树/提交关系和现有实现状态；本阶段不等待或要求 CI 全绿。复核 Query 测试播种迁移与旧写入口固定拒绝约束。完整测试和 CI 统一移至 R2-5 出口验收阶段。失败必须修复根因，不得删/弱化断言，不得用 Mock 替代 PostgreSQL。

### R2-1：共享表达式内核与基础计算（REM-001）

以 [R2-1-SOURCE-MAP.md](R2-1-SOURCE-MAP.md) 为本工作包唯一源码迁移和子阶段门禁依据；以 R1-DEPENDENCY-MAP DEC-01 为架构权威。必须建立独立 Platform.Expressions.Contracts / Platform.Expressions.Engine，不得让 Query/Definition/BQM/Workflow 依赖 Operation.Domain，也不得保留第二套 Rule AST/求值/类型/函数实现。

实施顺序固定为：R2-1.1 独立工程骨架 → R2-1.2 V1 Operation/BEP/Workflow 兼容迁移 → R2-1.3 V2 AST/Registry → R2-1.4 Money/Quantity/DateTime 类型与依赖 DAG/预算 → R2-1.5 A3 read+compute 依赖闭包授权端口 → R2-1.6 Definition 发布快照与 BQM display 消费。每一子阶段必须先通过 SOURCE-MAP 对应退出门禁，再进入下一阶段。

- V1 operation/expression/1.0.0 行为、已发布定义和错误码保持不变；V2 计算字段使用 R1 冻结 AST profile，禁止 context_ref，严格拒绝未知节点/属性/函数/模式。
- 首版只允许冻结的 display 与 business 边界；query/stored fail-closed。business 只有在 Operation/BEP 读取与字段授权完整闭环后才可生产启用。
- 依赖闭包由 A3 做权威 read + compute 判定；Hidden/WriteOnly/Masked 或用途不匹配一律拒绝。不能只调用一次 Compute 判定，也不能先读取原始值再事后过滤。
- V2 预算使用冻结上限：表达式深度 16、节点 128；依赖深度 8、依赖节点 64、直接扇出 32。V1 原预算不得静默变化。
- **已发现协议冲突**：冻结 computation-protocol.schema.json 的 Result.value 不接受 Money/Quantity 对象，与 REM-CF-001 正向向量及 D-ADR-003 类型语义不一致。R2-DEC-01 已获批准；在 typed union Schema/Contracts/vectors/serializer 与 Runtime 落地前，仍禁止对外发布不符合当前协议的 typed Result；依赖该序列化能力的 BQM display 暂时 BLOCKED。
- 验收必须覆盖 R1 AST/Registry vectors、旧 V1 全量兼容回归、精确类型/币种/单位、依赖环和预算、A3 真实 PG/HTTP 权限负向、历史语义版本；不得用 Mock 证明权限/数据库行为。

#### R2-1 开发进展（2027-01-01，CI 后置）

- V1 共享 Engine 迁移的源码证据与兼容回归责任已补入 `R2-1-SOURCE-MAP.md §2.2`；该状态仅表示实现已迁移，不代表历史行为回归已验收。
- 修复 V2 Function Registry 的 `min/max` 在 `null_semantics=skip` 后仅剩一个有效参数时错误拒绝的问题。原始调用参数数量仍由 Registry 签名在过滤前校验；所有参数被跳过时按既有规则返回 Null。提交：`11b2949a`。
- 本次未执行测试或等待 CI；该修复进入 R2-5 集中回归队列。
- `function-registry.1.0.0.json` 作为嵌入资源进入 Engine 程序集，`OperationApplicationServiceCollectionExtensions` 将固定 Registry 注册为单例；新增嵌入资源加载与 Operation DI 装配测试，未执行。
- 新增 V2 evaluator 用例覆盖 min/max Null-skip 单有效参数/全空参数，以及 Money/Quantity 币种/单位不匹配和乘法两种操作数顺序；仅内部强类型语义，外部 Result 仍受 R2-DEC-01 已批准但尚未落地，未执行。

#### R2-2 开发进展（2027-01-01，源码复核）

- 旧写入开关已从 `Platform.Api/appsettings.json` 移除；`LegacyWritePolicy.IsEnabled()` 固定返回 false，不读取配置；records POST/PATCH/DELETE 与 relations POST/DELETE 保留固定 403 兼容拒绝。
- 前端 `RecordApiAdapter` 的 create/update/delete 在本地验证后直接抛出 `LEGACY_WRITE_DISABLED`，不发 HTTP 写请求；`FormDataSource` 仅暴露读取能力。
- Operation/BusinessData/Query 测试夹具已采用数据库直接播种或只读授权准备，不再通过打开旧写入开关恢复 API 直写；Query 集成夹具已改为通过 `IRecordIdentityResolver` 与 `IStorageMappingResolver` 获取实际发布定义版本和映射版本，不再硬编码 `1/1`。E2E seed 通过 `create_customer` Operation 创建客户；订单金额对象暂由隔离测试数据库播种，原因是当前 Operation effects 不支持对象值写入；订单夹具现从已发布 Definition 与 Storage Mapping 元数据解析实际 `definition_version/mapping_version`，缺少映射时按供给端的 next-version 规则计算，不再固定写入 `1/1`。E2E 对旧入口保留专门的固定拒绝负向断言。
- `scripts/check-legacy-runtime-writes.ps1` 已加入仓库防回归检查，覆盖配置开关、服务端固定拒绝、前端适配器与 E2E 旧写调用。
- 以上是源码状态，不代表本轮集成回归已通过；尚未执行测试。关系 link/unlink 因冻结范围没有对应 Operation 写入类型，继续固定拒绝，不扩展 REM-OP-006。
- REM-OP-003 冻结事务端口已完成首轮实现：新增 `IBusinessDataTransactionScope`（ADO.NET provider-neutral connection/transaction handle）与 `IBusinessDataWritePort`；当前 Operation 可调用的写端口仅含 create/update/delete。BusinessDataRuntime 内部 relation 方法不暴露给 Operation，REM-OP-006 relation_link/unlink 仍属于 Batch B 并固定拒绝。
- Operation 的 create/update/delete 与子记录写入现通过 BDM port 执行；`IOperationTransaction` 暴露同一事务 scope，Operation.Infrastructure 已移除 business record INSERT/UPDATE/DELETE SQL；BusinessData mapping lookup/compile/save、reference validation、normalization、delete policies 和 record persistence 全部使用调用方事务。Mapping 首次创建在事务内取得 entity advisory xact lock，避免并发首建产生事务中断后的重试查询。
- 新增 BusinessData 单测断言 StorageMapping provisioning 与 record insert 收到同一个 transaction scope。真实 PostgreSQL 下 Operation+BDM+audit/outbox 故障回滚仍待 R2-5；本次未执行测试。
- Operation 已移除对 `IBusinessValueValidator` 的重复调用；父记录与子记录原始数据/patch 直接进入 BDM write port，由 BusinessData 在同一事务内执行值校验、Reference 规范化/完整性检查、mapping 与物理写入。Delete 同样委托 BDM 删除策略；Operation 对 BDM 失败按冻结错误码映射 `OPERATION_REFERENCE_INVALID` / `OPERATION_DELETE_RESTRICTED` 等稳定错误。真实 PostgreSQL 错误映射与回滚测试仍待 R2-5。
- 新增集中式 `BusinessDataOperationExceptionMapper`，将 BusinessData 的引用、删除限制、并发、字段策略、定义/映射、验证、数据库不可用、回滚失败等错误映射为稳定 Operation 错误码和通用消息；保留结构化诊断但不复制原始异常/字段消息。Runtime 的定义解析、关系解析、实体解析、create/update/delete 写入口统一使用该 mapper。新增全错误码映射单测（未执行）。
- `OperationRuntime.ExecuteAsync` 对调用方取消显式传播 `OperationCanceledException`，不再将请求取消误报为内部 500；事务取消仍由事务 runner 回滚。尚未执行取消路径集成回归。
- R2-2 新增事件类型 Outbox Router：`IOutboxEventTypeHandler` 按事件类型唯一匹配模块消费者，重复注册进入 non-retryable/dead-letter；任何未注册 event_type 均保持 retryable，不会被静默确认；只有显式注册的消费者才能返回成功。Operation DI 已注册 scoped Composite Router，增加路由/歧义/未注册事件 retryable 测试（未执行）。
- Outbox dispatcher 对消费者意外抛出的异常不再将原始 `Exception.Message` 写入 `last_error`，改用通用错误描述，避免连接串/凭据等异常细节进入持久化运维数据；新增真实 PostgreSQL 集成测试（未执行）。
- Composite Outbox Router 在构造时校验并快照每个 handler 的事件类型集合（精确 ordinal 匹配），避免运行期可变 `IReadOnlySet` 导致事件所有权漂移；非法事件类型注册在启动装配时拒绝，重复 handler 仍以 non-retryable/dead-letter 处理。新增快照/非法注册测试（未执行）。
- Operation DI 强制 `CompositeOutboxDeliveryHandler` 为唯一 `IOutboxDeliveryHandler`，先前注册的 NoOp/其他 handler 不得覆盖路由安全边界；新增 DI 负向装配测试（未执行）。
- R2-2 的 REM-OP-007 幂等收紧增量：Create/Delete 定义在 Parser 发布校验期强制 `idempotency_policy.required=true`；Integration/E2E fixture 同步迁移，Update 仍按定义配置。新增 Create/Delete 缺失幂等声明负向用例（未执行）。BusinessData 失败统一经 `BusinessDataOperationExceptionMapper` 映射稳定 Operation 错误码，敏感异常消息不进入对外 message；真实 PostgreSQL 错误映射与回滚仍待 R2-5。
- R2-2 剩余 Batch A 缺口：REM-OP-002 的受限聚合更新/删除语义、REM-OP-004 Workflow 动作受理与具备 `operation_execution_id` 幂等受理记录的 Workflow 消费适配器、REM-OP-005 Business Action 固定版本执行/受理，以及 REM-OP-009 的关系/任务目标授权接线和 REM-OP-007 的子记录审计/事件完整性。BEP read 的 A3 entity PDP + record scope + field projection/compute 用途限制已在 main 接线；Resume 对已成功 read 节点重新执行当前授权和数据读取，并清除/重算其下游 checkpoint，避免策略收紧后复用旧派生输出。新增真实 PG resume 策略收紧用例（未执行）；R2-5 仍须复验跨部门、Hidden/Masked、取消/崩溃恢复。PC-1/2/4/5/6/9 尚未批准的扩展继续 fail-closed；当前 Operation parser/runtime 仍只接受 update/create/delete，不能将事务端口或 Router 提交误报为 R2-2 完成。


### R2-2：Operation 统一写入（REM-002）

- 按冻结 REM-OP-001/002/003/004/005/007/009 落地 create/update/delete、允许的一层主从聚合命令、业务动作及 Workflow 动作受理端口。
- Operation 是唯一业务写入权威入口；A3 是唯一授权裁决；BusinessData 通过正式事务协作端口提供聚合持久化，不复制存储映射/引用/删除规则。
- 高风险动作强制幂等键；expected_version 冲突稳定 409；审计与 Outbox 按冻结边界原子提交；拒绝/失败不得留下业务、幂等、审计或 Outbox 部分状态。
- 字段 compute、记录/子记录、应用和动作授权必须在实际调用点执行。
- 旧 records/relations 写端点任何环境固定 403 `LEGACY_WRITE_DISABLED`。迁移后端测试/E2E/内部调用者并删除可重新启用的 `Runtime:LegacyRecordWrites:Enabled` 开关。旧路由如因未批准的 UI 绑定暂时保留，只能固定拒绝，不能回退直写。
- 关系 link/unlink 若超出冻结 REM-OP 范围必须继续拒绝，不得私自引入 Batch B 的 REM-OP-006。
- 验收：真实 PostgreSQL + HTTP 覆盖 CRUD、一层主从原子性、行/字段范围、跨应用、幂等、并发、故障回滚、审计/Outbox 和 Workflow 受理。

##### Workflow store transaction-boundary fix（2027-01-01）

- `PostgresWorkflowStore.ExecuteWithInstanceLockAsync` 原先只在连接 A 持有 advisory xact lock，而回调中的每个 store 方法另开连接自动提交，导致异常不能回滚前序实例/任务/等待状态写入。
- 已增加 scoped store-local `AsyncLocal` transaction context + connection lease；实例锁回调内所有 store methods 复用同一 NpgsqlConnection/NpgsqlTransaction，所有命令显式 enlist；嵌套同实例锁复用 ambient scope，跨实例嵌套 fail-fast。
- `TryCompleteWaitForEventAsync` 在 ambient scope 中复用外层事务，在锁外仍保留本地事务；若等待状态已更新但 inbox 状态无法推进，会将 ambient transaction 标记 rollback-only 并抛出异常；即使上层捕获异常，也会在锁回调返回时拒绝提交，避免半完成。
- 新增 PostgreSQL 集成测试：在锁回调中先更新实例、随后注入异常，验证数据库仍保留原状态。未执行测试；事件 inbox 原有阶段恢复测试也需统一回归。
- Workflow 与 Operation 节点仍是两个独立事务；此修复只保证 Workflow 自身实例锁回调原子性，不宣称跨 Workflow/Operation 原子提交。BEP store 的跨方法事务缺口仍待修复。
#### R2-2 action-kind runtime safety increment（2027-01-01）

- Operation parser/schema 已具备 `business_action`、`workflow_start`、`workflow_task_action` 定义。2027-01-02 已为 Workflow Start/Task Action 接入专用异步受理链：固定 Workflow 版本/解析 Task target、A3 entity/record scope、Accepted execution + idempotency + audit + 标准 Outbox 原子提交；Workflow consumer 继续在独立事务执行。该代码与新增 B5 PostgreSQL 测试源码尚未编译/执行；action preconditions/rules/invariants 已在 A3-filtered compute view 上执行并将拒绝结果与幂等/审计原子持久化；effects/state_transitions/custom domain_events 仍 fail-closed。A3 field-policy 到 task input 字段的映射和 consumer failure→execution 状态闭环仍未完成；complete 的 task input 已按 pinned Workflow task InputSchema 做结构校验。`business_action` 的 pinned BEP binding 已接入异步受理/Outbox consumer，BEP instance 通过 operation_execution_id 去重；`operation_sequence` binding 与 reject/compensate failure policy 仍 fail-closed；BEP instance 创建成功后 Operation execution 已终结为 Succeeded 并记录 BEP instance id/status，BEP 后续运行终态仍由 BEP instance 独立记录。聚合 `child_update`/`child_delete` 已接入首切片但未验证；`replace_child_collection` 仍固定拒绝。
- Parser 进一步拒绝 action kind 声明直接业务字段 effects/state transitions；Business Action 选择 `failure_policy=compensate` 时必须声明非 none compensation policy。
- 补充 workflow start/task action、BEP fixed-version Business Action 的 parser 正向/负向测试；新增真实 PostgreSQL API 测试覆盖 workflow_start、workflow_task_action、business_action 三类 action kind，确保均不进入 CRUD，也不写 execution/idempotency/audit/outbox。测试未执行。
- 补齐冻结错误码 `OPERATION_WORKFLOW_TASK_CONFLICT` / `OPERATION_ACTION_FAILED` 与结果码 `OPERATION_WORKFLOW_ACCEPTED`。这些常量不代表 action executor 或 Outbox consumer 已完成。
- **仍未完成**：REM-OP-004 Workflow start/task action acceptance + `operation_execution_id` 幂等消费者；REM-OP-005 BEP/operation-sequence Business Action 执行消费者；REM-OP-002 child_update/child_delete/replace Runtime 真实 PostgreSQL 验收与完整审计/事件回归（replace 已有首轮实现，仍缺平台固定批量上限）；REM-OP-009 任务/关系目标授权。Workflow/Business Action operation_sequence 与未实现的 action kinds 继续 fail-closed。
#### R2-2 aggregate mutation contract groundwork（2027-01-02，定义层完成；child_update Runtime 首切片已提交，未验证）

- Operation.Contracts 新增 REM-OP-002 的 `aggregate_mutations` DTO，覆盖 relationship_id/input_field/operation/id_field/expected_version_field/parent_binding/delete_mode；Operation Domain 增加对应不可变定义模型。
- Operation.Contracts/Domain/Parser 已补齐 `parent_authorization.action` 与 `child_authorization.create_action/update_action/delete_action` 的声明、映射和非空/长度校验；aggregate kind 必须显式声明父/子授权动作。主 operation-definition.schema.json 与 operation-write-extension.schema.json 均已同步聚合 kind 枚举、aggregate_mutations、父/子授权声明及幂等/capability 条件，避免生产 Validator 仍按旧枚举拒绝新 kind，或 Schema 与 Parser 放行边界分叉。
- OperationDefinitionParser 已将 child_update/child_delete/replace_child_collection 纳入定义 kind allowlist（其中 child_update 与 child_delete 后续已接入未验证的 Runtime 首切片；replace 仍未启用），并拒绝在非聚合 kind 上声明父/子授权动作、空 aggregate_mutations 或未使用的 aggregate_mutations capability，以及拒绝当前未启用的 relationship_authorization，避免无效声明被静默忽略；并校验 aggregate kind 必须声明 `aggregate_mutations` capability 和至少一个 mutation；child_update 只允许 update、child_delete 只允许 delete；update/delete mutation 必须显式声明 id_field 与 expected_version_field，create 不得声明二者，parent_binding 若声明则必须与 mutation 的 relationship_id 一致并指向 input_schema 中 required string 字段，delete_mode 仅可用于 delete；aggregate input_field 必须映射到 input_schema 中 required 的 array-of-object，子记录 ID/version 字段必须分别为 required string/integer；仅 child_update/child_delete/replace_child_collection 可携带该字段；关系 ID、输入/标识/版本字段格式、operation/delete_mode、重复 relationship_id 均校验。
- child_update/child_delete/replace_child_collection 纳入高风险操作幂等必需校验。新增正向授权动作解析及缺少授权动作/capability/幂等策略/不支持授权声明负向单测源码；补充重复 relationship_id 与非 delete mutation 携带 delete_mode 的拒绝测试；同步更新 operation-write-extension 正向/负向向量，覆盖聚合动作缺少父/子授权与缺少幂等策略。历史真实 PG 集成测试源码曾覆盖 child_update/child_delete/replace_child_collection 均固定 501；本轮已移除 child_update 的 501 负向用例并新增正向/幂等重放/整批回滚测试。child_delete/replace 仍保留 501 负向覆盖。所有测试尚未执行。
- 上述历史提交只完成定义 DTO/Domain/Parser 边界，不是聚合写入 Runtime。2027-01-02 后续提交已接入 `child_update` 首个纵向切片：父/子记录锁、父/子显式 A3 action、子记录关系归属/版本/字段写策略、BDM 同事务更新、子输出/Outbox 投影、audit/idempotency/replay；新增 PostgreSQL 集成测试源码覆盖成功、重放和 stale child version 整批回滚。**这些代码与测试尚未编译或执行**。`child_delete` 后续也已接入专用 Runtime 首切片；`replace_child_collection` 仍 fail-closed；child_update/child_delete 中父侧规则/effects 暂时 fail-closed；集合替换差异语义须继续核实，不得自行推断。
- 相关提交：DTO/Domain/Parser `dd4bad7`、`7d987bc`、`205d7e6`、`f47a606`、`2fbec67`、`07ca564`、`41785dd`、`64a42c3`、`cb23d38`、`c156921`、`39e111c`、`5c44324`、`174b2df`、`a70a304`、`4ef671c`、`2bcd32e`、`7cfbadb`、`ecde202`、`e512428`、`34b3667`；测试/向量 `30a2bf5`、`86f206d`、`da38ef3`、`2e3f8a2`、`1157a9f`、`f38af27`、`ddca67c`、`b5542db`、`0bcf148`、`68f6797`、`6b284ba`、`4e94d39`、`67a668a`、`c504e16`、`1751b99`、`dd72020`、`a0bfcc4`、`34fdc34`、`924bc6e`、`0b9c8cd`、`42a9594`、`3e9b935`、`2347d49`、`52d99a2`、`9574069`、`e8a18dc`；Schema `5a20afc`、`23e4de9`、`5e25625`、`f057d58`、`e72fa1c`、`027a192`、`06e2743`、`81733a1`、`bce99e7`、`5c445aa`、`2042106`、`f241167`、`7346843`；文档 `512b6b3`、`cf18785`、`3aec7a4`、`671d999`、`ea78cb1`、`6fa22cc`。

#### R2-2 Workflow consumer identity hardening（2027-01-02，代码已接线；回归未执行）

- Workflow Outbox consumer 已加入 Workflow Application DI 的事件类型注册；消费者仅处理 `workflow.start.requested` 与 `workflow.task.action.requested`。Task action 现通过 Workflow store ambient instance transaction 写入 durable receipt，receipt 与 task 状态/流程推进同事务；redelivery 先核对 receipt 再检查已变化的 task version/assignee，避免把已成功动作误报为冲突。
- 本轮静态复核发现 Task Action 分支调用缺少 `operation_execution_id` 参数，与 handler 方法签名不一致；已修复调用点传递服务端已核验的 executionId（提交 `e5e387b`）。未运行编译或测试，仍进入 R2-5 集中回归。
- 消费者不再从 Outbox payload 反序列化 `PrincipalContext`。它先以 `OutboxEvent.ExecutionId` 读取 Operation execution，校验 execution id、application id 与 `Accepted` 状态，再通过 Authorization 的 `IPrincipalDirectory.GetByIdAsync(principal_id, active_department_id)` 重建当前服务端主体。主体已停用、部门成员资格失效或 bootstrap 主体均拒绝执行。
- Workflow Start 的 Operation execution 幂等查重已复核：先按 `operation_execution_id` 查已有实例，再由实例锁内的唯一键插入收敛并发重复消费；重复命中会校验应用、Workflow ID/固定版本、主体、目标实体/记录。进一步收紧 `EnsureSameOperationStart`，将 `business_key` 纳入请求一致性校验，避免同一 execution ID 被不同业务键请求误判为同一启动。提交：`5b6297d`；测试未执行，仍纳入 R2-5。
- 此设计使用冻结事件信封和 Operation execution 持久记录作为主体身份来源，不新增未冻结的 principal/roles payload 字段；角色、部门成员关系不由事件生产方或客户端声明。
- 当前 Operation Runtime 仍在 action-kind acceptance 前 fail-closed，故没有生产路径会创建这些事件；Workflow consumer 接线不代表 REM-OP-004 已完成。Task action 已增加 `workflow.operation_action_receipt` 的事务内 Pending→Completed 收据：收据、任务状态推进和 Workflow instance/step 变更在同一 Workflow store ambient transaction 中提交；重复投递按 `operation_execution_id` 核对 application/task/action/request fingerprint，Completed 直接成功回放，意图不一致拒绝。若任务动作抛错，外层事务回滚 Pending 收据与任务变更，允许 Outbox retry。真实 PostgreSQL 测试已补覆盖 receipt rollback/completion/replay，但尚未执行；消费者端到端故障恢复仍待 R2-5。

### R2-2 Workflow Outbox consumer boundary correction（2027-01-01）

- Workflow Application DI 曾引用仓库中不存在的 `WorkflowOutboxEventHandler` 类型。已移除该未实现消费者的注册，避免依赖不存在的实现造成编译失败。
- 这不是 Workflow 消费能力完成：`IWorkflowActionPort` 当前仅提供精确 Workflow 版本解析与任务授权目标解析；Operation Runtime 对 `workflow_start` / `workflow_task_action` 仍在同步 CRUD 入口前固定拒绝，Workflow Outbox 事件仍无正式消费者，Composite Router 必须保持 retryable。
- 后续实现必须先补齐 Operation 持久受理（execution/idempotency/audit/outbox）、服务端主体上下文重建、Workflow start/task action 幂等消费与真实 PostgreSQL 故障恢复测试；不得仅注册一个空消费者或把事件标记成功。

#### R2-2 当前主线状态校正（2027-01-02，优先于上方历史状态描述）

本节基于当前 `main` 源码，覆盖本文件中早先“Runtime 仍只接受 CRUD”“Workflow consumer 尚不存在”“Business Action consumer 尚不存在”等历史记录；历史提交/测试记录保留作为过程证据，不再作为当前状态判断依据。

- Operation Runtime 当前允许同步 CRUD、`child_update`、`child_delete`，以及专用异步 `workflow_start`、`workflow_task_action`、pinned BEP `business_action` 受理分支。异步 action 不进入 CRUD 写入路径。
- Workflow Start / Task Action：固定 Workflow version / Task target，执行 A3 action + record-scope 授权；accepted execution、idempotency、audit、Outbox 同一 Operation transaction 提交。Task Action consumer 重建服务端 principal，并通过 Workflow ambient transaction 的 durable receipt 保证重投；Workflow Start 以 operation_execution_id 唯一绑定实例。
- Workflow consumer 成功后将 Operation execution 终结为 Succeeded，non-retryable failure 终结为 Failed，均追加 completion audit；retryable failure 不终结，Outbox 可重试。Operation idempotency replay 支持返回 Accepted、规则 Rejected、Succeeded 或 Failed 的持久结果。
- Workflow/Business Action 的 preconditions、rules、invariants 已在 A3-filtered compute view 上执行；规则拒绝时 execution + idempotency + audit 原子写入，不创建 Outbox，并支持安全幂等重放。Workflow complete input 按 Task 实例携带的 pinned InputSchema 校验；A3 field-usage 到任务输入字段的映射仍未冻结。
- Business Action 的 `action_binding.type=bep` 已接入：Operation acceptance 固定 BEP published version，写入 `business_action.execute.requested`；consumer 重新校验 Operation definition、BEP binding、input hash、target context 和服务端 principal 后启动 BEP。BEP instance 通过 `operation_execution_id` 唯一去重；migration `015_bep_operation_execution_idempotency.sql` 已加入测试迁移清单。BEP 终态与 Operation execution 的最终状态投影仍未完成。
- `operation_sequence` 已接入 Operation acceptance/Outbox consumer、精确 Published child/compensation resolver、mapping/schema compatibility preflight、durable step receipt、确定性 child idempotency、forward execution、fail/reject/逆序 compensation 与 parent terminal finalization；B5 PostgreSQL E2E 测试源码已新增，尚未执行 build/单测/真实 PG/CI。不得把源码接通视为验收通过。详见 `R2-2-BUSINESS-ACTION-SEQUENCE-BLOCKERS.md`。
- `child_update` 与 `child_delete` 已有专用 Runtime 首切片；`replace_child_collection` 仍 fail-closed。集合替换的差异/删除模式存在协议语义缺口，详见 `R2-2-AGGREGATE-RUNTIME-EXECUTION.md`，不得自行推断。
- 新增 Workflow Start/Task Action、Business Action BEP、BEP duplicate start、规则拒绝/幂等重放等 PostgreSQL 集成测试源码；Task Action 覆盖 claim/complete/reject/transfer、pinned InputSchema 正负向、candidate authorization 与并发版本冲突；Business Action reject/compensate 及 aggregate delete-mode override 负向测试也已加入。**所有这些新增测试尚未编译或执行**。真实 PostgreSQL、HTTP、前端、Playwright 和 CI 仍统一进入 R2-5。
- 因此 R2-2 仍为 `PARTIAL / NOT_VERIFIED`，未达到 Gate R2 关闭条件。尚缺 operation_sequence 协议与执行链、replace collection 协议与 Runtime、任务输入 field-policy 映射、BEP 终态投影、完整跨入口审计/故障恢复验收。
- 后续主线增量：Task target resolver 已与 WorkflowRuntime 对齐，允许有任务候选资格但非 instance owner/manager 的主体通过 Operation 受理；Task Action 输入按 claim/complete/reject/transfer 严格限制，complete 按 pinned Task InputSchema 校验，transfer 要求非空 UUID。B5 测试源码现覆盖四类动作、普通候选人、并发领取冲突、consumer failure 终态及 replay，尚未执行。
- Business Action `failure_policy=reject|compensate` 与非 none compensation policy 仍在受理前 fail-closed；已补 PostgreSQL 负向测试源码验证无 execution/idempotency/audit/outbox 副作用。child_delete 仅启用 BusinessData 默认 soft-delete 路径，显式 restrict/cascade override fail-closed 并有负向测试源码。上述测试未执行。

#### R2-1.4 算术失败边界增量（2027-01-02）

- V2 evaluator 新增除零、取模零与 Int64 加法溢出测试源码，均要求稳定失败码；纯 Engine 测试未执行，不改变 Definition/Query/Operation 生产消费链仍未接通的状态。

### R2-3 开发增量（2027-01-01，CI 后置）

- `BusinessModuleDraftCompiler` 不再把 Reference Resolver 的任意异常吞成“引用不存在”。现在仅对明确的 null/版本/哈希不匹配生成验证诊断；基础设施异常和取消信号传播给调用方，避免把依赖故障伪装成用户定义错误。
- `PostgresBusinessModuleDraftRepository.GetDraftAsync` 增加 `status='Draft'` 过滤，避免内部 Draft 读取端口在未来状态迁移后误返回 Published/Archived 版本。
- 新增单元测试覆盖 resolver 基础设施故障传播，并确认失败发生在 Draft Repository 写入之前。
- 该增量尚未执行测试；进入 R2-5 集中回归队列。内容哈希 preimage 与逐动作 A3 授权阻塞仍未解决，不开放管理 API 或 Published。

#### R2-3 deterministic preview regression increment（2027-01-01，未执行）

- 扩展 `BusinessModuleDraftCompilerTests`：同一组精确版本绑定以不同输入顺序提交时，Compile Preview 必须生成相同 artifact_hash，且工件绑定顺序稳定。
- 补充 mapping_version 漂移拒绝用例，并确认 reference resolver 基础设施异常/取消不会被伪装成“引用不存在”诊断。
- 这些是 Draft/Preview 纯函数与解析边界测试；不解除 content_hash canonical preimage 与逐动作 A3 授权协议阻塞，不开放 Published/Activation。
### R2-3：BusinessModule 定义与发布底座（REM-003）

实现草稿/修订/Schema 校验/依赖检查/编译产物/发布 job/租约/代次/收据/激活指针/历史纯读；管理端逐动作调用 A3 并审计；发布使用精确版本与 artifact_hash；失败不得半激活；重试按 publication_id/generation 幂等。按 DEC-05：Batch B 的 Query/UI/Permission 独立版本协议尚未冻结时，只允许模块草稿/验证/编译预览；缺上游精确版本必须 fail-closed，不得宣称完整 Published 生产快照就绪。REM-BDM-010/011/012/016 不得提前实现。

当前实现进度与未解决协议问题见 [R2-3-PROTOCOL-BLOCKERS.md](R2-3-PROTOCOL-BLOCKERS.md)。A3 Draft create/edit 分别使用 create/edit_draft，validate/compile-preview 使用 validate 动作，BusinessModule content_hash 已通过 canonical hasher 校验；Draft save 可在上游引用未发布时持久化结构有效内容。剩余阻塞是所有非空 version_reference 的 exact resolver adapters、真实 Preview artifact、publish API/发布编排与完整审计；当前不开放 publish API。

### R2-4：统一 UI View 适配与 Runtime（REM-005）

实现 View Definition → 标准 UiDefinition → 既有唯一 Compiler → RenderPlan → C Runtime 的确定性适配；预览/生产共享 Compiler/Registry/RenderPlan/条件语义；生产不读管理草稿；条件错误 fail-closed。仅实施 REM-UI-001/002/003/006；REM-UI-004/005 属 Batch B。若 REM-UI-006 必须依赖未冻结 REM-BDM-011，则暂停该子能力并记录依赖，不得发明第二版本轴。

当前源码映射与阻塞项见 [R2-4-SOURCE-MAP.md](R2-4-SOURCE-MAP.md)。已修复后端 `CompilePreview` 将 Schema/Semantic Validation 冒充真实预览的问题：无效定义返回 `preview=false/mock=false`，有效定义仅报告验证成功并给出 `UI_PREVIEW_NOT_COMPILED`，不再伪称生成 RenderPlan。真实服务端 RenderPlan 编译、BusinessModule Published 工件到 View Adapter 的生产接线，以及预览/生产共享服务端编译器仍未完成；RuntimePageHost 的生产双渲染分支已删除，当前页面只挂载 RenderPlanRenderer。

#### R2-4 开发增量（2027-01-01）

- 已新增 `data.business_list` 内置 Manifest，复用现有 `DataList.vue` 与相同 props ABI，并加入 Registry 白名单解析测试。
- RenderPlan binding projection、PreviewPanel 测试数据注入、唯一 Interaction row_action dispatch 已支持 `data.business_list`；该组件显式绕过旧 DataView 推断，RuntimePageHost 测试覆盖新组件走 RenderPlan 而非 ListRenderer。 移动端 cards 降级与设计器表格风险提示也已同步覆盖。
- 已新增 `form.form` 与 `detail.detail` 内置组件/Manifest，并补齐 RenderPlan 绑定状态投影；表单 submit 经宿主唯一 Interaction 匹配、page.interact 授权后才调用 Operation。新增纯函数 `toBusinessModuleUiDefinition`，对实体/字段/Operation 精确引用进行校验，支持业务列表与 create-only 表单适配。详情记录定位、表单编辑 query 参数、workspace、字段权限状态通道因当前冻结 View/Query/UI 协议缺口保持 fail-closed。
- 该组件与适配器增量不代表 REM-UI-003 完成；当时 RuntimePageHost 的双渲染生产分支尚未删除，后续已在 §5.12 收敛为唯一 RenderPlanRenderer 路径。
- PreviewPanel 和 RuntimePageHost 已确认复用 `compileRuntimePlan`；后端 Preview API 现为 validation-only，不再伪称生成 RenderPlan。
- `visible_when` 已由 LayoutNodeRenderer/PreviewPanel 使用同一 `evaluateCondition` 求值，RuntimePageHost 与 PreviewPanel 可注入 `conditionResolver`，缺失/失败 fail-closed；resolver exception message 已从 UI diagnostics 移除，仅保留受限错误码与通用消息。`presentation.display_rules` 已由 compileRuntimePlan 编入 RenderPlan，RenderPlanRenderer/LayoutNodeRenderer 通过 ConditionRef resolver 执行；target 唯一性、组件 boolean ABI、限制优先冲突合并和 resolver fail-closed 已实现，新增 C8 测试源码未运行。
- 新增 Business Form/Detail 组件、View Adapter、绑定投影和 RenderPlan 表单授权提交测试；本次前端测试未执行，进入 R2-5 集中回归。
- View Adapter 的 create-form 映射进一步要求精确 Operation 版本 input schema 与实体字段快照：拒绝未接受/类型不匹配的可编辑字段、缺失 Operation/entity required 字段、缺少控件 ABI 的非 string 字段、无初始值映射的 readonly 字段、重复 field/action ID、全隐藏字段、畸形上下文与不安全路由路径；新增对应负向测试，未执行。
- RuntimePageHost 已统一为唯一 RenderPlanRenderer 生产渲染链，并增加 BQM offset 分页、binding retry、单记录绑定基数校验；刷新/重新加载增加 binding generation token，旧请求响应不能覆盖新页面状态。新增乱序响应集成测试，未执行。

### R2-5：集成、安全及出口验收

接入真实 Platform.Api；用真实 PostgreSQL/HTTP/前端/Playwright 做正负向纵向验收。至少覆盖未认证、bootstrap/inactive principal、归档应用、application.access 撤销、实体拒绝、记录越权、Hidden/WriteOnly/Masked、compute/read 混淆、版本漂移、发布并发/故障、重复幂等、旧写接口固定 403。输出逐协议实现矩阵、实施报告、测试报告及残余风险清单；高风险改动须保留独立 QA 复核证据。

新增/迁移后的专项回归清单：
- BusinessData/Operation：同一 PostgreSQL connection/transaction 覆盖 StorageMapping acquire/read/save/deprecate 与父/子 record insert/update/delete；引用无效、删除 restrict/cascade/set_null、mapping 冲突、rollback 后无残留；BusinessDataException 到 Operation 稳定错误码映射与敏感消息脱敏。
- Outbox：精确唯一 handler 路由、重复 handler non-retryable、所有未注册 event_type retryable（不得静默成功）、handler 返回 Retryable/NonRetryable 的租约/退避/死信行为。
- Expressions：固定生产 Registry 的全部函数均有执行用例且测试集合与 Registry 精确对齐；min/max skip null、all-null、Unknown；Null 三值语义的 TypeChecker 与 Runtime 对齐；类型签名、模式 allowlist、预算/精度边界。
- UI Runtime：唯一 RenderPlan 路径；BQM offset 分页请求/响应投影、cursor 拒绝、retry；form 仅提交显式映射且排除 hidden/readonly 字段、error 状态不可提交；detail/form 单记录 binding 0/多行 fail-closed；View Adapter 的 exact published module/entity/Query/Operation version、Operation input schema accepted/required field 与实体 required 字段完整覆盖、实体字段类型与 BusinessForm 控件 ABI 兼容、row-action kind、唯一 field/action ID、route path 验证。
- UI Definition Preview：验证成功不得伪装 `preview=true/mock=true`；`UI_PREVIEW_NOT_COMPILED` warning 需被调用端正确呈现。


## 4. 强制工程规则

1. 逻辑改动提交 main；一个功能闭环可包含多个文件的原子提交。
2. 禁止 force push、重写共享历史、删除既有迁移、弱化测试断言。
3. PostgreSQL 集成工程串行执行，避免连接数耗尽。
4. 跨模块只通过冻结 Contracts/Schema/Port/Event Envelope；禁止读写其他模块私有表/类/Store。
5. 缺 Batch B/C 依赖时 fail-closed；不得把旧草案误当冻结协议。
6. 未取得对应证据不得宣称 R2/R3/R4 或 Phase D 完成。

## 5. R2 出口条件

- 34 项 Batch A 每项均有实现状态和测试证据；因 Batch B 依赖而不能生产启用的能力必须明确标注阻塞，不能假报完成。
- 所有可启用能力通过真实 PostgreSQL/HTTP 正负向集成测试。
- 后端/前端构建及测试、E2E、GitHub Actions 全绿。
- 冻结协议消费者符合 Schema/错误码/授权/事务/幂等/版本语义。
- 独立安全/架构复核无未处置 P0/P1；负责人审核 R2 报告后才进入 R3。

## 6. 首轮执行队列

1. R2-0：核验 main 基线与现有实现状态，不等待 CI。
2. R2-2a：完成旧写入测试夹具迁移并移除旧写开关；旧 API 保持固定拒绝。
3. R2-1：按 R2-1-SOURCE-MAP 顺序完成共享表达式内核 V1 迁移、V2、类型/函数/依赖预算及 A3 授权闭环；Definition 发布快照的未冻结 Schema/存储问题提交 PCR 并保持 fail-closed。
4. R2-3：Draft save/Validate/Compile Preview API 源码已接通并采用 A3 逐动作授权、canonical content hash；下一步实现各 target_type 的 exact version resolver，再完成真实 Preview artifact、publish API 与发布审计。
5. R2-4：完成 REM-UI-001/002/003/006 冻结范围的 View Adapter/RenderPlan/唯一渲染链；Batch B 绑定/动作能力保持阻塞。
6. R2-5：所有可实施功能完成后，统一执行完整测试、CI、真实 PostgreSQL/HTTP 与 E2E 验收并集中修复。

任何冻结协议内部冲突都应停止该局部实现并提交 Protocol Change Request，不得由 Agent 自行改写。
