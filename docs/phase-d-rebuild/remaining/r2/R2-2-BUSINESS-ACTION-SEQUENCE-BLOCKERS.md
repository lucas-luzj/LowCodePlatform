# R2-2 Business Action operation_sequence 协议阻塞清单

- 日期：2027-01-02
- 状态：`IMPLEMENTED_AND_VERIFIED_SLICES / R2-5_NOT_SIGNED_OFF`
- 对应冻结范围：REM-OP-005；Operation Definition Schema 与 vectors
- 目的：记录 operation_sequence 的协议约束、实现边界、持久执行/补偿与验收状态。

> 当前实现状态以 §17 和 `R2-MASTER-STATUS.md` 为准；§1–§16 保留逐步实现历史，部分早期 fail-closed/NOT_VERIFIED 描述已被后续实现和 CI 证据替代。Sequence unit/真实 PostgreSQL/B5 与 BEP 终态回写测试已在 CI 通过，但 R2-5 集中验收尚未签字，不能视为 Phase D 完成。

## 1. 当前可机读定义

当前 Business Action 定义可表达：
- `action_binding.type = bep`：BEP id 与可选 version；
- `action_binding.type = operation_sequence`：有序 steps；
- step DTO/Schema 已有首轮 `step_id`、精确 `operation_id@version`、`input_mapping`、`target_mapping`、`expected_version_mapping`、`output_projection` 与 `compensation`；
- `failure_policy` 为 reject/fail/compensate，sequence 必须显式提供。

Parser 已校验 JSON Pointer、step identity、前序 step 输出引用与补偿 mapping 形状；但尚未解析每步 Operation 的精确 Published definition，也未验证 mapping target pointer 与被引用 Operation 的 InputSchema/OutputSchema 完整兼容。

因此，协议表达能力已有第一轮扩展，但还不能构造已验证、可恢复、可审计的多 Operation 执行链。生产入口继续 fail-closed。

## 2. 已批准的协议语义（R2-DEC-04）

| ID | 决策问题 | 当前缺口 | 已批准语义 |
|---|---|---|---|
| BA-SEQ-01 | 每步输入来源 | step 只有 Operation id/version | 每步显式 `input_mapping`，映射只允许 input_ref、previous_step_output_ref 与受限 literal；不允许任意表达式/请求注入 |
| BA-SEQ-02 | 输出依赖 | 没有 output reference 语法 | 通过稳定 step_id 引用前序 step 的已投影 output；禁止引用未完成/失败步骤 |
| BA-SEQ-03 | 目标定位 | parent Action 有 target entity/record，step 没有 override | 默认继承 parent target；若允许 override，必须显式定义并在每步重新做 A3 + record-scope 授权 |
| BA-SEQ-04 | 并发版本 | 一个 expected_version 无法安全用于多个写步骤 | 每步显式 version mapping；不隐式复用父请求 expected_version；无版本映射时由 Operation 自身 concurrency policy 决定是否允许 |
| BA-SEQ-05 | 失败语义 | reject/fail/compensate 没有说明部分成功后如何处理 | fail 表示 fail-fast：停止后续步骤，已成功步骤保持已提交，receipt 标记 partial success；compensate 按成功步骤逆序执行；reject 仅用于 sequence 启动前拒绝 |
| BA-SEQ-06 | 补偿 | 只有 failure_policy=compensate，缺少补偿定义 | 每个可补偿 step 显式绑定精确版本 compensation Operation 与 input mapping；补偿重新授权、幂等、审计、Outbox；补偿失败状态 compensation_failed，不伪装回滚 |
| BA-SEQ-07 | 幂等恢复 | parent action 有 execution id，但无 step identity | step id 稳定；子 Operation 幂等键由 parent execution id + step id 确定性派生；持久 receipt 记录每步状态/输出/错误 |
| BA-SEQ-08 | 递归与循环 | Operation 可以再绑定 Business Action | 发布期构建依赖图，拒绝递归/环；sequence 不允许嵌套，最大嵌套深度 1 |
| BA-SEQ-09 | 预算 | 无 sequence 级步数/时间/输出大小限制 | max_steps=16；sequence 最大运行时长 10 分钟；step output projection 最大 64 KiB；平台可收紧，不允许请求放宽 |
| BA-SEQ-10 | 结果 | 无 sequence output schema | 最终 output 仅暴露显式 output projection；step receipt 持久记录状态/错误与输出摘要，未投影敏感值不返回调用方 |

## 3. 当前代码边界

- `business_action` + `action_binding.type=bep` 已接入专用 Operation acceptance / Outbox / BusinessActionOutboxEventHandler。
- BEP start 使用 parent Operation execution id 作为唯一幂等身份；Outbox 重投读取/恢复同一 BEP instance。
- `operation_sequence` 已接入 Operation Business Action acceptance、Outbox consumer、durable step executor 和 parent execution 终态回写；不进入同步 CRUD。
- 已有精确 Published Operation/compensation resolver、schema/type preflight、durable receipt、step-level deterministic idempotency/recovery、fail/reject/compensate 路径源码，以及真实 PostgreSQL repository 集成测试源码和 B5 sequence E2E 测试源码。
- 与 BEP binding 不同，sequence 每个 child Operation 独立通过 IOperationRuntime 执行；receipt 只记录 orchestration checkpoint，不宣称多个 child transaction 原子回滚。
- 当前 production gate 已打开；最新 CI run 53303344891 已执行 Sequence unit/Operation PostgreSQL/B5 E2E 测试并通过。DEC-04 的代码与测试切片已验证，但仍须在 R2-5 统一矩阵中检查所有故障恢复、并发、Outbox/audit 原子性，不得单凭本轮 CI 关闭整个 R2-2。

## 4. 实施与验收条件

项目负责人已批准 DEC-04；可以进入 Runtime 开发。必须按提案 §5 实施：显式 step_id、精确 operation_id@version、受限 input/target/expected_version/output mappings；fail-fast partial success receipt；compensate 按成功步骤逆序执行精确 compensation Operation；每步重新授权/审计/幂等；禁止跨 Operation 原子性承诺。最低验收需覆盖：

1. 所有 step 精确解析已发布 Operation 版本；任何缺失/草稿/版本漂移 fail-closed。
2. 发布期依赖图拒绝递归、环和预算超限。
3. 每步按冻结 input/target/version mapping 执行，重新走 Operation 自身 A3、record scope、field policy 和 BusinessData 事务。
4. parent execution + step receipt + deterministic idempotency key 支持进程崩溃后从第一个未完成步骤恢复。
5. 前序步骤成功、后续步骤失败、补偿成功/失败、重投与并发重复消费均有真实 PostgreSQL 测试。
6. 每个 child Operation 独立审计；parent Business Action 记录受理和最终汇总结果；Outbox 事件不重复投递业务副作用。
7. 不宣称 sequence 的多步骤写入跨多个 Operation transaction 原子回滚；除非另有冻结的 saga/compensation 语义。

## 5. 执行决定

- R2-DEC-04 已批准；新增最小 Schema/Contracts mapping 字段与持久 step receipt，按批准的预算限制执行。
- 已接通 sequence consumer、step receipt、重放/补偿；每个 child 通过普通 Operation Runtime 重新执行 A3、record-scope、field policy、幂等、审计和独立事务。
- 生产入口已允许 operation_sequence 的 fail/reject/compensate policy；必须在 R2-5 验收失败前及时恢复 fail-closed gate，不得将源码提交视为发布批准。
- 不把父 input 原样传递给所有步骤；不把 BEP node checkpoint 当作 Operation sequence step receipt。


## 6. 2027-01-02 DEC-04 schema/Contracts/Parser first slice (IMPLEMENTED_NOT_VERIFIED)

- Contracts 已增加 `step_id`、`input_mapping`、`target_mapping`、`expected_version_mapping`、`output_projection` 与精确版本 `compensation` DTO。
- Mapping source 限定为 `input_ref`、`step_output_ref`、`literal`；JSON Pointer 采用 RFC 6901 语法。普通 step 只能引用前序 step 的 declared output_projection key；compensation mapping 可引用本 step 的已投影 output。
- Parser 已增加 step_id 格式/唯一性、16 steps 上限、mapping pointer/target 唯一性、previous-step 顺序、output projection key 引用、compensation policy consistency 与 null structure fail-closed 检查。
- Schema 已补充相应结构定义、failure_policy 必填与 compensate 时每步必须绑定 compensation；新增 schema vectors 覆盖正常映射、补偿映射、缺失 step_id、缺失 compensation、超过 16 steps。
- 新增 Parser 单测源码覆盖正常前序输出引用、禁止 forward reference、禁止引用未投影输出、补偿映射引用本 step output。
- **仍未实现**：精确 published Operation 版本解析/依赖图 cycle 与 sequence nesting 检查、step executor、持久 step receipt、deterministic child idempotency key、fail partial receipt、逆序 compensation consumer、10 分钟预算与 64 KiB projected output runtime enforcement。生产入口仍保持 501 fail-closed。所有新增 tests/vectors 未执行。


## 7. Durable step receipt persistence foundation (IMPLEMENTED_NOT_VERIFIED)

- Migration 018 创建 `operation.sequence_step_receipt`，记录 parent execution、step identity/order、精确 Operation version、child idempotency key/execution、mapped input hash、projected output、step error 与 compensation binding/status/execution。
- Receipt revision 用于 CAS 更新；Application repository contract 和 PostgreSQL repository 已实现 EnsurePending/Get/ListByParent/TryUpdate，并注册 DI。
- 仍未实现 sequence consumer、mapping evaluator、child Operation executor、per-step reauthorization integration、fail partial receipt finalization、reverse compensation worker、timeout/output-size budget；生产入口继续 fail-closed。
- Migration/repository tests 未执行。


- Migration 018 的后续硬化增加 DB trigger，校验 parent/child/compensation execution 与 receipt application/Operation version 一致，锁定不可变 step identity/bindings，revision 单调 +1，限制 receipt 状态机并禁止删除。仍未执行数据库迁移测试。

- 新增 PostgreSQL repository 集成测试源码覆盖 receipt 创建/重复 EnsurePending、状态 CAS、stale revision 拒绝、精确 child execution 绑定与按 parent 排序读取；未执行。

- 新增 deterministic child idempotency key helper：parent execution + step_id 的 SHA-256 派生 key，forward/compensation domain-separated；新增 unit test source，未运行。


## 8. Deterministic mapping evaluator first runtime primitive (IMPLEMENTED_NOT_VERIFIED)

- 新增 `OperationSequenceMappingEvaluator`，只执行 DEC-04 允许的三种 source：parent `input_ref`、已完成 step 的 `step_output_ref`、显式 `literal`；不执行表达式、不访问 IO。
- Input mapping 通过 RFC 6901 pointer 读取来源并构造新的 child input；缺失来源、未完成 step 引用、非法 pointer、重复 target、目标路径无法安全构造均拒绝。
- Output projection 只生成声明的 output_key，按 pointer 读取 child output；未声明字段不会进入下游可见输出；序列化后超过 64 KiB 拒绝。
- 新增单测源码覆盖 parent/step 混合映射与 JSON 类型保持、未完成 step 拒绝、重复 target/非法 pointer 拒绝、output projection 脱敏边界及 64 KiB 限制。
- 代码提交：`faebdd8d`（evaluator）、`d25fb6ab`（test source）、`9ec80fc4`（oversize fixture correction）。
- **边界：** 该 evaluator 尚未接入 sequence consumer；尚未执行 dotnet build/单测。不能标记 DEC-04 完成，生产入口继续 501 fail-closed。

## 9. Exact published step resolver first slice (IMPLEMENTED_NOT_VERIFIED)

- 新增 `OperationSequenceDefinitionResolver`，逐步调用 `IOperationDefinitionRepository.GetPublishedAsync(applicationCode, operation_id, exact_version)`；不允许回退到 current/latest。
- 对缺失发布版本、返回版本/Operation id 不匹配、非法/重复 step identity、直接递归引用 parent Operation 均 fail-closed；允许不同 step 合法地引用同一 pinned Operation。
- 对解析出的 child definition 执行既有 `OperationDefinitionParser`，拒绝 child 本身再次声明 `operation_sequence`，落实最大嵌套深度 1 的第一道运行时防线。
- 返回值同时保留原 step binding、已发布记录、解析后的 domain definition 和稳定 step order，供后续 mapping/schema compatibility 与 consumer 使用。
- 代码提交：`89c0bb7f`（resolver）；`864656a9`（domain parsed definition 类型修正）。
- **边界：** 尚未接入发布 API 的依赖图校验或 sequence consumer；尚未校验 input/output mapping 与子 Operation InputSchema/OutputSchema 的完整类型兼容；尚未实现 compensation Operation 的精确解析；未执行编译/测试。生产入口继续 501 fail-closed。

## 10. Compensation binding exact-version resolution (IMPLEMENTED_NOT_VERIFIED)

- Resolver 对每个配置了 compensation 的 Step，额外按 compensation `operation_id + version` 查询 Published Operation。
- 不允许 compensation 指向 parent Operation 或当前正向 child Operation；拒绝缺失、非 Published、版本不一致、Operation id 不一致。
- compensation definition 也经过既有 Domain Parser，并拒绝 nested `operation_sequence`。
- `OperationSequenceResolvedStep` 现在同时携带正向 child 与 compensation 的 PublishedRecord/Domain Definition，供后续 compensation executor 使用。
- 注册 `OperationSequenceDefinitionResolver` 为 scoped Application 服务。
- Commits: `480835c4`（精确补偿解析），`197b9c1d`（DI 注册）。
- **未完成/未验证：** 未验证 compensation InputSchema 与 mapping 的静态类型兼容；未实现逆序补偿执行、补偿幂等和恢复；未执行编译/测试。不得据此宣称 compensation 功能完成。

- 2027-01-02 mapping evaluator hardening：输入 mapping target pointer 现在按 RFC 6901 解码后的 token 路径检测重叠；拒绝重复目标以及父/子路径重叠（例如 `/customer` 与 `/customer/id`），避免映射顺序改变结果或静默覆盖。新增单测覆盖该拒绝条件。Commits: `735ced45`（evaluator hardening）、`17497d63`（mapping evaluator tests）、`a1878524`（overlap regression test）。未执行编译/测试。

## 11. Published schema compatibility validation (IMPLEMENTED_NOT_VERIFIED)

- `OperationSequenceDefinitionResolver.ResolveAsync` 现在接收已解析的 parent `OperationDefinition`，解析完所有精确 Published child/compensation definitions 后，在返回 resolved steps 前调用 `OperationSequenceSchemaCompatibilityValidator`。
- 验证内容：每个 input mapping 的 parent/previous-step/literal source schema 与 child InputSchema target pointer 路径及 JSON type；output projection 的 child OutputSchema source pointer；target_mapping.entity_id 与 child Operation target entity；expected_version mapping 必须为 integer；默认 target 继承仅允许 parent/child target entity 一致；最后一步 projection 必须能映射到 parent OutputSchema 的 object properties。
- Compensation input/target/version mapping 也执行相同的静态结构和类型检查；step output schema 只暴露声明的 projection keys。
- Sequence step 和 compensation 仅允许同步 Operation kinds（create/update/delete/child_update/child_delete/replace_child_collection）；Workflow、BEP Business Action、nested sequence 等异步或递归目标在 resolver 阶段拒绝，避免 child receipt 无法准确代表异步副作用。
- 新增 resolver tests 源码覆盖精确版本、跨应用拒绝、缺失 pinned version、compensation 精确版本、parent recursion、重复引用、合法 schema mapping、source/target type mismatch、parent output mismatch、缺失 source pointer、target entity mismatch。
- Commits: `8547b03f`（限制同步 child kinds）、`4833db12`（schema compatibility 接入 resolver）、`67f71ee7`/`2add3276`/`2f78ff30`/`d5fc269c`/`134ce863`（测试与修正）。
- **仍未实现**：sequence consumer/receipt runtime 接线、step execution/recovery、partial failure finalization、逆序 compensation worker、10 分钟预算执行；所有新增测试未运行，生产入口继续 501 fail-closed。

## 12. Durable forward execution and reverse compensation source (IMPLEMENTED_NOT_VERIFIED)

- 新增 `OperationSequenceExecutionService`，使用已解析的 pinned child definitions，逐步通过既有 `IOperationRuntime.ExecuteAsync` 执行同步 Operation；child 仍独立走 A3、record scope、field access、幂等、审计与自己的 BusinessData transaction。
- 每步先 EnsurePending durable receipt，再用 parent execution + step_id 确定性 idempotency key 调用 child；成功后保存 child execution id、mapped input hash 与 output projection。Outbox 重投读取已完成 receipt，不重复调用已成功步骤；Running step 使用同一 idempotency key 恢复。
- `failure_policy=fail` 停止后续步骤并保留 partial success；`reject` 仅允许所有映射在启动前从 parent input/literal 完成预检，不允许依赖 step output；`compensate` 对已成功步骤按逆序调用精确 pinned compensation Operation，并持久记录 Pending/Running/Compensated/CompensationFailed 状态与 execution id。
- `reject` 的 preflight 明确只覆盖映射可解析、child InputSchema、target-record 形状和 expected-version 的静态检查；每个 child 的 A3/record-scope/field policy 仍在其正常 Operation 执行中复核。若后续 child 在 sequence 已开始后因业务/授权失败，结果按 Failed 处理并保留已提交步骤，不把 reject 误作跨 child 原子回滚。
- 10 分钟预算按 parent execution StartedAt 计算，并在最后一个 child 完成及 parent output validation 后再次检查；超时后通过 child idempotency record 查询已提交执行，避免把已提交 child 错误标记为未执行；不确定的非终态 outcome 返回 retryable，不猜测成功/失败。
- Child output projection 失败时，receipt 仍记录 child Operation 已提交（Succeeded + 空 projection + projection error），并触发补偿，避免遗漏已发生的业务副作用。
- 新增 unit test 源码覆盖 fail-fast 执行、成功 receipt 重放、child 失败持久化、多个已成功步骤逆序补偿。未执行编译/单测；已新增 B5 真实 PostgreSQL E2E 源码覆盖 consumer/replay/compensation，但尚未执行编译/单测/PG E2E。
- **生产入口已接通**：OperationRuntime 在原 Business Action acceptance 事务中受理 sequence 并写 Outbox；BusinessActionOutboxEventHandler 重新解析固定 Operation definition、拒绝重复 JSON 属性和非 ABI context 字段，验证事件/执行身份、correlation id、business_key 与输入 hash，重建 active principal 后调用 executor；成功/失败分别终结 parent execution 并写 completion audit。所有 child/compensation 仍走普通 Operation Runtime。
- 新增真实 PostgreSQL B5 E2E 源码覆盖 sequence acceptance→consumer→child Operation→parent completion/replay、已提交 child 后续失败→逆序 compensation→恢复业务记录，以及 compensation 自身失败时持久化 CompensationFailed 且不伪装回滚；仍未运行。
- 新增并发 duplicate child idempotency in-progress 单测源码；executor 保持 Running receipt 并返回 retryable OutcomeUnknown，不把并发重复 delivery 误标为失败。
- **历史状态说明**：生产入口在当时提交后尚未验证；当前以 §17 最新 CI 证据为准。若后续集中验收失败，应先关闭入口，修复后再重新启用；不能把已启用等同于已验收。
- Commits: forward executor、service tests、compensation 与 projection recovery、timeout idempotency recovery、sequence acceptance 与 B5 E2E 测试；具体 SHA 以 GitHub 历史为准。

## 13. Publish-time dependency preflight (IMPLEMENTED_NOT_VERIFIED)

- `OperationEndpoints.PublishOperationAsync` 在调用 repository Publish 前读取 current draft，解析 parent Operation；当 binding 为 `operation_sequence` 时调用 `OperationSequenceDefinitionResolver`，对所有 pinned child/compensation Published versions、同应用归属、同步 Operation kind、schema/type mapping、target/version mapping 与 recursion/nesting 约束执行完整预检。
- 任一 child/compensation 缺失、未发布、跨应用、版本/文档身份不一致或 mapping schema 不兼容，publish endpoint 返回 422 `OPERATION_DEFINITION_INVALID`，不会调用 PublishAsync。
- Runtime consumer 接入后仍会重复执行 resolver，防止历史发布定义/数据漂移绕过执行时校验。
- 为关闭 preflight 与 PublishAsync 之间的 draft TOCTOU，Operation Definition repository 新增 expected-content-hash Publish overload；API 将预检时读取的 current.ContentHash 传入，repository 在事务内锁定 definition/version 后比较 hash，不一致返回 409 `OPERATION_CONCURRENCY_CONFLICT`，不会发布未经预检的新 draft。旧 overload 保留供既有内部调用；生产 API 使用 hash-guarded overload。
- 未执行编译、API tests 或 PostgreSQL 发布竞争测试；Business Action sequence runtime 入口已由 §12 接通但仍 `IMPLEMENTED_NOT_VERIFIED`。集中验收失败时必须先关闭入口，再修复和重新启用。

## 14. Schema compatibility soundness hardening (IMPLEMENTED_NOT_VERIFIED)

- Source JSON Pointer 现在要求路径上的每个 object property 都在对应 schema `required` 中；optional source property 不再被静态证明为必有值。Output projection 的 source pointer 同样执行该规则，防止 child 成功后才因可选输出缺失而失败。
- Array source pointer 访问 `/items/N/...` 时要求数组 `minItems >= N+1`；array-to-array mapping 要求 source 的 `minItems`/`maxItems` 能证明满足 target 的 cardinality bounds，未知边界按 fail-closed 处理。
- `BuildProjectedSchema` 将声明的 output keys 标记为 required，因为运行时 `ProjectOutput` 要么完整构造全部 key，要么整体失败。
- Create child/compensation 必须显式声明 `target_mapping` 且其 record id schema 只能为 null；非-create target mapping 只能为 string，拒绝 nullable target 造成中途执行失败。Forward create 的 compensation 还必须从同一步 output_projection 读取新建 record id，禁止错误继承 parent target。无 target mapping 的非-create step 继续继承 parent target，并由普通 Operation Runtime 校验目标记录。
- 新增 resolver tests 覆盖 optional source property、source/target 嵌套 required（包括 optional parent object 下的 nested required）、additionalProperties、array cardinality、array index existence、create null target 与 update non-null target；mapping target overlap 在 resolve 阶段提前拒绝。
- 输出 projection 上限与 sequence deadline 改为复用 Contracts 中的固定常量，避免实现层重复定义数值。
- 所有新增测试源码尚未执行；不改变生产验收状态。

## 15. 2027-01-02 Resolver 与恢复/补偿链静态复核增量（IMPLEMENTED_NOT_VERIFIED）

- Resolver 明确拒绝非 `business_action` parent；防止被其他 Operation kind 误用 sequence resolver。新增负向单测源码。
- Published child 与 compensation 均按精确 application / operation_id / version / Published status / document identity 解析；child 与 compensation 只允许同步 Operation kinds，nested sequence 与 Business Action child 被拒绝。
- Schema compatibility validator 对 compensation 建立独立的“当前步骤及此前步骤可用输出”闭包。补偿只能依赖触发该补偿时已确定存在的输出；不得依赖未来步骤输出。Parser 已有同类前序引用约束，resolver 再次 fail-closed，覆盖历史已发布定义。
- 修复 compensation target_mapping / expected_version_mapping 的 schema lookup 边界：forward mapping 只读取当前步骤之前的投影；compensation mapping 只读取当前及之前步骤投影。
- Child output projection 不完整时，durable receipt 保存已成功 child execution 和可安全投影的部分输出；compensation 可以使用其中已存在的 key。若所需补偿来源仍缺失，补偿 mapping fail-closed，并记录 `CompensationFailed`，不伪装回滚。
- Timeout recovery 会从 child execution 记录恢复真实 terminal error code/message；已提交 child 的部分输出仍进入补偿输入上下文。Running forward/compensation receipt 在映射无法安全重建时保留为可重试的 `OutcomeUnknown`，不错误终结。
- 当前源码/测试增量提交包括 `64ed237d`、`3fb6f9df`、`b5a4ca2a`、`aa99f4ee`、`1fa3454b`、`32021edc` 及本轮相关提交。上述新增与既有 Sequence 单元测试、真实 PostgreSQL、B5 E2E 均尚未取得通过证据；统一标记 `IMPLEMENTED_NOT_VERIFIED`，必须由 R2-5 验收。
## 16. 2027-01-02 Execution recovery hardening（IMPLEMENTED_NOT_VERIFIED）

- 当 step receipt 为 Running 且超过 10 分钟预算时，必须查询 Operation idempotency record / child execution 才能判定已提交结果。若 transaction lookup capability 不可用，executor 返回 retryable `OutcomeUnknown` 并保留 Running receipt；禁止把“无法查询”当作“child 不存在”，从而误报 timeout/失败。
- Create step 的 compensation 必须将本步骤 projected output 中创建的记录 ID 映射到同一 entity 的 compensation Operation；跨实体 compensation 会在发布/解析期拒绝，避免把创建记录的 UUID 错当成另一实体记录 ID。
- 新增单测源码覆盖 transaction lookup 缺失时 Running receipt 不被终结，以及 create compensation 跨实体拒绝。测试尚未执行。

## 17. 2027-01-02 latest Operation/BEP/Sequence verification

- Verified commit: `84d08e3d483cc2b874e64157dee5bf9444f804a3`.
- GitHub Actions run: [53303344891](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/53303344891); all jobs successful, including backend build, backend unit, Operation PostgreSQL integration, E2E and merge gate.
- Operation unit/contract suite: **561 passed, 0 failed**.
- Operation real PostgreSQL integration suite: **178 passed, 0 failed**. This includes the B5 Business Action BEP failure test, Sequence acceptance/consumer/step receipt/replay/compensation paths and existing child collection/Workflow Action coverage.
- The new BEP parent-result mapping is verified: BEP Succeeded/Rejected/Failed/OutcomeUnknown maps to the corresponding parent Operation execution terminal status/result code; Running remains retryable; terminal redelivery acknowledges without repeating the BEP side effect.
- The new Sequence resolver/mapping/forward executor/recovery/compensation tests are included in the passing Operation unit/PG suites. This does not promise cross-Operation atomic rollback; each child Operation remains independently committed and compensation is a saga-style recovery action.
- Remaining R2-2 work is not zero: relation link writes still lack an approved Operation replacement contract; the complete REM-OP-009 action matrix, all rare recovery/error permutations, Outbox/audit atomicity and R2-5 security/acceptance matrix remain open.
- Therefore this document's earlier sections that say "not executed" are historical implementation notes; this section is the current verification record. Do not mark R2-2 or Phase D complete until R2-5 sign-off.
