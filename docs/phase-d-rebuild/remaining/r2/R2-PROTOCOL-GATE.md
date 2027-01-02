# Gate R2 协议决策总表

- 日期：2027-01-02
- 状态：`APPROVED / IMPLEMENTATION_IN_PROGRESS`
- 目的：汇总 R2 当前无法仅靠代码实现闭环的冻结协议缺口，避免不同工作包各自猜测并形成不兼容实现。
- 规则：本文件是决策索引。项目负责人已于 2027-01-02 整体批准 R2-DEC-01 至 R2-DEC-13 的推荐方案；允许按提案推进协议修订、Schema/vectors/Contracts 和生产实现。尚未完成协议落地与验收的能力仍不得提前标记完成。

## 1. 已批准决策的实施门禁

| 工作包 | 缺口 | 当前影响 | 决策文档 |
|---|---|---|---|
| R2-1 Computed Field | R2-DEC-01 已批准 typed-value union；待更新 Result Schema/vectors/serializer | 不得输出违反冻结 Schema 的 typed result | `R2-1-SOURCE-MAP.md` §相关 PCR-CF-13 |
| R2-1 Definition Snapshot | R2-DEC-02 已批准 immutable computed_definition_snapshot；待实现存储、发布与 exact resolver | BQM/Operation 不得从 Draft/latest 拼装计算定义 | `R2-1-SOURCE-MAP.md` §3–8；PCR-DEF-03 |
| R2-2 Aggregate Replace | R2-DEC-03 已批准全量替换、逐子项授权/版本与单事务语义；Runtime 已实现并接入固定 200 条预算 | 代码未验证；真实 PostgreSQL 整批回滚/幂等/并发验收前不得发布 | `R2-2-AGGREGATE-RUNTIME-EXECUTION.md` |
| R2-2 Business Action Sequence | R2-DEC-04 已批准；acceptance/consumer/executor/receipt/replay/compensation 与 schema soundness hardening 已接通；unit + B5 PG E2E 测试源码已补齐 | 生产入口源码已接通但未验证；build/unit/PG/CI 未通过前不得视为已验收/发布 | `R2-2-BUSINESS-ACTION-SEQUENCE-BLOCKERS.md` |
| R2-2 Workflow Task Input Authorization | R2-DEC-05 已批准；workflow_only/entity_field 显式绑定、两阶段授权与 exact app/workflow binding checks 已接线，集成测试待执行 | 保留 Task visibility、目标记录 A3 与 pinned InputSchema 校验；不将 property name 推断为实体字段；无映射的任意字段不自动授权 | `R2-2-WORKFLOW-TASK-FIELD-AUTH-BLOCKERS.md` |
| R2-3 BusinessModule Authorization | R2-DEC-06 已批准；A3 Registry/schema/migration 与 Draft create/edit_draft save、validate/compile-preview PDP 已接线 | Draft 管理 API 按动作授权；publish API/发布审计未实现，不开放 | `R2-3-PROTOCOL-BLOCKERS.md` §2 |
| R2-3 content_hash | R2-DEC-07 已批准；canonicalizer/schema 1.1.0/vectors 已提交并接入 Draft API，待编译与测试 | 服务端 canonical hash 校验已接线；未验证不视为完整性门禁通过 | `R2-3-PROTOCOL-BLOCKERS.md` §3 |
| R2-3 Published Lifecycle | R2-DEC-08 已批准；snapshot/activation repository、publication read、activate 与 exact active snapshot runtime read 已存在 | 无 publish API/发布编排/完整生命周期审计；exact reference resolver 未完成，不启用新发布能力 | `R2-3-PROTOCOL-BLOCKERS.md` §4 |
| R2-4 Query Binding | R2-DEC-09 已批准 query_id@version Published Snapshot；当前只开放 list 子集，待实现 | 不得用 latest 或私有 parameters fallback | `R2-4-SOURCE-MAP.md` §2.3 |
| R2-4 Display Rules | R2-DEC-10 已批准；RenderPlan target/effect/ABI 投影与限制优先合并源码已接通，C8 测试待执行 | missing/ambiguous target、无 boolean ABI prop、ConditionRef 未解析均 fail-closed；未验证不视为发布通过 | `R2-4-SOURCE-MAP.md` §5.9 |
| R2-4 ConditionRef Resolver | R2-DEC-11 已批准 exact condition_id@version resolver；provider/runtime 待实现 | 缺 resolver 时 visible_when 隐藏节点并 fail-closed；禁止 latest/Draft fallback | `R2-4-SOURCE-MAP.md` §2.5；R2-1 Definition Snapshot |
| R2-4 Detail/Form | R2-DEC-12/13 已批准 locator、精确 binding snapshot 与服务端权限投影；adapter/runtime 待实现 | adapter 只支持已冻结的 list/create-form 子集 | `R2-4-SOURCE-MAP.md` §2.1–2.2 |

## 2. 批准后的实施顺序

1. **先落实安全和内容完整性**：DEC-06 A3 module resource/action 与 PDP 管理端点；DEC-07 canonical hash 与 compile artifact hash。
2. **再落实执行确定性**：DEC-03 aggregate replace、DEC-04 operation_sequence、DEC-05 Workflow task field authorization。
3. **再落实计算字段**：DEC-01 typed Result、DEC-02 immutable Definition snapshot 与 A3 read/compute 授权。
4. **最后落实 UI 绑定**：DEC-09 Query exact version、DEC-10 display_rules、DEC-11 ConditionRef、DEC-12 Detail/Form locator、DEC-13 permission projection。

## 3. 当前可继续实现的范围

- Operation CRUD、child_update/delete、Workflow action、pinned BEP Business Action 的既有 Runtime 生产链继续做静态审计和实现修复。
- Workflow/Business Action 的 A3-filtered preconditions/rules/invariants、Operation execution finalization、idempotent replay 已有源码实现，等待 R2-5 验收。
- BusinessModule Draft/Schema/精确引用校验与 Compile Preview 元数据可继续做内部一致性修复。
- UI 的单 RenderPlan Runtime、list/create-form adapter、已冻结组件 ABI 可继续做不改变协议的缺陷修复。
- 所有新增能力仍必须 fail-closed；不得因为协议门禁而绕过 A3 或改用前端权限提示。

## 4. R2 关闭原则

- 代码可以在协议批准前完成的部分应继续完成。
- 受阻能力不得标记完成，不得用 mock、最新版本 fallback、admin bypass 或私有 JSON 参数绕过。
- R2-5 集中验收只能证明已实现且协议允许的范围；测试通过不能替代协议批准。
- Gate R2 最终状态应区分：`IMPLEMENTED_AND_VERIFIED`、`IMPLEMENTED_NOT_VERIFIED`、`PROTOCOL_BLOCKED`，不能将后两者合并为“完成”。


## 5. 决策提案入口（2027-01-02）

- 已将本门禁中的协议阻塞逐项转换为正式提案：[`R2-PROTOCOL-DECISION-PROPOSALS.md`](R2-PROTOCOL-DECISION-PROPOSALS.md)。
- 提案共 13 项：R2-DEC-01 至 R2-DEC-13；每项包含推荐语义、协议修改范围、验收条件和解锁范围。
- 项目负责人已整体批准 R2-DEC-01 至 R2-DEC-13（2027-01-02）；批准记录见提案文件 §17。
- 13 项决策已获批准；实现必须遵循提案，不得另行发明语义。未完成协议落地/实现/验证的功能继续 fail-closed。
- 不依赖协议批准的实现工作不停止，按提案 §16 与 R2-MASTER-STATUS 执行；不得以提案文档提交替代生产代码闭环。

## 6. 2027-01-02 批准后实施跟踪

- R2-DEC-06 已完成第一切片：A3 resource/action registry、schema 1.1.0、vectors、migration 016 与测试源码已提交。
- 状态：IMPLEMENTED_NOT_VERIFIED；尚未完成 BusinessModule 管理 API 的 PDP 接线，不能标记 DEC-06 完成。
- 其余 DEC-01..05、DEC-07..13 已获批准但尚待协议/Runtime 实现；各自按提案顺序推进。

### DEC-08 progress
- Publication snapshot and independent activation pointer schemas, migration 017 and PostgreSQL repository slice have been added.
- Runtime resolver, A3 management endpoint integration and tests remain incomplete; status IMPLEMENTED_NOT_VERIFIED.
