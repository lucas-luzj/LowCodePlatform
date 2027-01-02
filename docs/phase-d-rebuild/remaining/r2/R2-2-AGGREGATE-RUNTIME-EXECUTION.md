# R2-2 聚合子记录 Runtime 实施规格（执行基线）

- 日期：2027-01-02
- 对应冻结协议：REM-OP-002、REM-OP-003、REM-OP-007、REM-OP-009
- 目标：把现有 aggregate DTO/Domain/Parser/Schema 接入真实 Operation Runtime；本文不修改协议，不代表功能已经实现。
- 当前状态：`CHILD_UPDATE_AND_DELETE_IMPLEMENTED_IN_SOURCE / NOT_VERIFIED`

## 1. 已核实事实

1. REM-OP-002 在 `R1-PROTOCOL-REGISTER.md` 中标记为 Batch A / FROZEN。
2. main 已有 Operation Contracts DTO、Domain model、Parser、主 Schema 与 extension Schema；聚合 kind 为 `child_update`、`child_delete`、`replace_child_collection`。
3. Parser 已要求聚合 kind 声明 `aggregate_mutations` capability、至少一个 mutation、父/子 A3 动作和幂等 required=true。
4. update/delete mutation 必须声明 `id_field` 与 `expected_version_field`；mutation 的 `input_field` 指向 required array-of-object；相应 ID/version 子字段必须为 required string/integer。
5. `parent_binding` 绑定到同一 relationship_id，且指向 input_schema 中 required string 字段。
6. 2027-01-02 `child_update`、`child_delete` 已有专用 Runtime handler；`replace_child_collection` 后续也已接入首轮 handler。三条聚合 Runtime 路径及真实 PostgreSQL 测试源码均未编译/未执行。
7. `IOperationTransaction` 已提供按 application/entity/record 读取和 FOR UPDATE 锁定记录的能力；`IBusinessDataWritePort` 已提供同一事务中的 create/update/delete；无需增加第二套 SQL 写路径。
8. `OperationReplayOutputProjector.ProjectOutput` 已支持按 relationship_id 对 children 数组逐条应用子实体 FieldPolicy；`ProjectEventPayload` 可用相应实体的 FieldPolicy 投影事件。

## 2. 生产执行总流程

```text
OperationEndpoints
  -> OperationRuntime.ExecuteAsync
    -> application access + exact published Operation definition
    -> input schema + idempotency policy
    -> Operation target PDP (existing)
    -> parent record pre-check (existing)
    -> idempotency replay/conflict (existing)
    -> IOperationTransaction (single PostgreSQL transaction)
       -> lock parent record
       -> re-check parent record scope
       -> compare request.expected_version against parent.Version
       -> evaluate explicit parent_authorization.action through A3
       -> resolve exact published relationship and child entity
       -> evaluate explicit child action through A3
       -> lock each child row
       -> verify relationship FK points to this parent
       -> compare child expected_version
       -> evaluate child record scope and write-field policies
       -> BusinessData IBusinessDataWritePort update/delete (same transaction)
       -> write execution + idempotency + audit + outbox (same transaction)
    -> commit
```

No Operation code may write `business.business_record` directly. BusinessData remains authoritative for mapping, value/reference validation, normalization, delete policy and physical persistence.

## 3. child_update 第一切片

### 3.1 输入语义

以已存在的正向向量 `valid_child_update` 为基准：

- Operation target entity 是父实体；request.target_record_id 指向父记录。
- request.expected_version 是父记录版本，必须提供并与锁内父版本相等。
- 每个 aggregate mutation 的 input_field 指向 required array。
- 数组元素包含 id_field（非空 UUID string）和 expected_version_field（正整数）。
- 可选 parent_binding.input_field 必须等于 request.target_record_id；不能以它替代服务端父记录定位。
- 除 id/version/parent-binding 输入字段外，其余属性组成 child patch。
- relationship 必须是 one_to_many 或 one_to_one，source entity 必须等于 Operation target entity，target entity 是子实体，target_field_id 必须存在。
- 子记录锁内读取后，relationship.target_field_id 的实际值必须等于父记录 ID；不能仅凭客户端提供的 child UUID 判定归属。
- 同一 relationship 的输入中不允许重复 child ID；任何一个子记录失败，整个 Operation 事务回滚。

### 3.2 授权顺序

- 父记录：先按冻结的 `parent_authorization.action` 调用 A3 PDP，再对锁内父快照执行记录范围复核。
- 子实体：按冻结的 `child_authorization.update_action` 调用 A3 PDP。
- 子记录：对每个锁内子快照执行记录范围复核；对实际 patch 字段执行字段写用途授权。
- `RequireBusinessPrincipalContext`、应用访问许可或父记录可见性均不能代替子实体 PDP 和子记录行范围授权。
- A3 deny、Hidden/WriteOnly/无 write usage、跨父关系、缺失子记录均 fail-closed。

### 3.3 并发与事务

- 锁父记录后验证 request.expected_version；当前实现不修改父记录，因此父 version 是锁内前置条件，实际防止同一子记录重复更新依赖 child expected_version。
- 每个子记录使用 `IOperationTransaction.LockRecordAsync`；按 expected_version_field 与锁内子版本逐条比较。
- 逐条调用 `IBusinessDataWritePort.UpdateInTransactionAsync`，ExpectedVersion 使用锁内版本。
- 不做独立提交；任何失败都由 Operation transaction runner 回滚父/子业务变更、execution、idempotency、audit、outbox。
- 不允许在子记录写入前读取或写入任何未授权子记录的数据到响应/审计明文之外的外部通道。

### 3.4 输出、审计和 Outbox

- 输出采用 `children[relationship_id]` 数组，每条包含 record_id/version/data；必须传给现有 `ProjectOutput` 的 childFieldPolicies，逐条执行当前 A3 Read/mask 投影。
- 一条 Operation execution 对应一条 operation audit；审计 payload 记录输入、输出和执行身份，敏感字段仍按既有 audit policy 处理。
- 每个已变更子记录按定义的 domain_events 生成对应 Outbox event，AggregateType/AggregateId 指向子实体/子记录，事件 payload 通过子实体 FieldPolicy 投影；所有事件和审计与业务写入同事务提交。
- 如现有 event payload schema/consumer 约束不允许子实体 envelope，则必须在实现中 fail-closed 并单独记录具体冲突；不得悄悄只发一条不含子变更的父记录事件。

### 3.5 暂不处理的定义语义

- child_update 的定义若包含直接修改父记录的 effects/state_transitions，不能静默忽略；首个切片应拒绝该组合，直到协议/执行语义明确。
- parent preconditions/rules/invariants 是否在父上下文还是每个子上下文执行，现有冻结登记册未定义清楚。第一切片只执行已明确的授权、关系、版本、字段策略和 BDM 写入；对包含需额外上下文解释的业务规则定义必须 fail-closed，不得自行解释为父记录规则。
- 不在此切片中实现 child_delete 或 replace_child_collection。

## 4. child_delete 第二切片（已提交源码，未验证）

- 已复用父记录锁、父 PDP、父 expected_version、关系解析、子实体 PDP、子记录锁、父子归属检查和子 expected_version。
- 已调用 `IBusinessDataWritePort.DeleteInTransactionAsync`，删除策略由 BusinessData 执行，不在 Operation 复制 restrict/cascade/soft_delete 逻辑。
- `delete_mode` 的 restrict/cascade override 当前 fail-closed；仅接受默认 BusinessData soft-delete 路径。BusinessData 对被删子实体自身的已发布 outgoing relationships 执行权威删除策略；Operation 不自实现 cascade。
- 输出使用最小 `{record_id, deleted:true}` 子记录回执；ReplayOutputProjector 仅接受严格的回执属性集合，不泄露删除前未授权字段。
- 子删除事件携带删除前 child snapshot，由子实体 FieldPolicy 投影后返回；持久 Outbox、audit、execution/idempotency 与删除在同事务。
- Replay 重新评估 parent/child A3，检查删除行仍为 deleted 状态并按 owner scope 授权；子事件通过 deleted-row identity 匹配授权实体。
- 已新增真实 PostgreSQL 集成测试源码覆盖多子删除、第二条子版本冲突整批回滚、软删除版本变化和幂等重放；显式 restrict/cascade override 另有 501 fail-closed 且无持久化副作用的负向测试；新增重复 child ID、跨父记录伪造 ID、父/子 record-scope 拒绝、权限收紧后的删除重放拒绝测试；未执行。

## 5. replace_child_collection 第三切片：已批准语义与实施要求

R2-DEC-03 已由项目负责人批准。Runtime 必须按以下确定语义实施，不再等待协议澄清。当前 DTO/Schema 的表达能力不足时，应按 DEC-03 增加最小 item-level mapping/operation 字段与版本化 Schema，不得继续以缺少字段为由停留在 501。

1. 请求中出现的 relationship collection 是本次操作完成后的完整期望集合；未包含的现存子项视为待删除。
2. 字段缺失表示不修改集合；空数组表示清空该 relationship 下全部子项。
3. 每个 item 必须显式标记 create/update，并对 update/delete 提供稳定 child record ID 与 expected_version；不得通过数组位置识别记录。
4. 默认 target 继承 parent target；任何 target override 必须显式映射并在该 step/item 重新执行 A3 与 record-scope。
5. 父记录先锁定；随后锁定该 relationship 下全部现存子记录并检查归属/版本；父、保留/新增/删除子项分别执行 A3 action 与 record-scope/field usage。
6. 删除策略由 BusinessData 已发布 relationship policy 决定；客户端不得覆盖 restrict/cascade。任何策略拒绝则整体失败。
7. 所有 create/update/delete 在同一 PostgreSQL transaction 中执行；任一失败全部回滚，audit/Outbox 与业务写入同事务。
8. 不新增独立 collection revision；父 expected_version 是本次聚合操作的并发门禁，子项 expected_version 是逐子项并发门禁。平台配置固定最大批量上限；超限在受理阶段拒绝，客户端不得请求放宽。

## 6. 实施任务与验收

| ID | 任务 | 最低测试证据 |
|---|---|---|
| AGG-U-01 | child_update 父锁/父 A3/父版本/关系方向 | 父 PDP deny、父 record-scope 拒绝、跨范围父记录、父版本冲突、错误 relationship |
| AGG-U-02 | child update 子逐条锁/归属/版本 | 子不存在、子属于其他父、重复 child ID、子 record-scope 拒绝、子版本冲突 |
| AGG-U-03 | 子 A3 + FieldPolicy + BDM write port | 子 PDP deny、子 record-scope 拒绝、Hidden/WriteOnly/no write usage、合法 patch 正向 |
| AGG-U-04 | 整批事务/幂等/audit/outbox/output projection | 第二条子失败时父子数据与 execution/idempotency/audit/outbox 全回滚；重放不重复写；Masked/Hidden 输出正确 |
| AGG-D-01 | child_delete | restrict/soft_delete/cascade 的 BusinessData 语义、父/子 record-scope、跨父归属、重复 ID、版本、回滚、权限收紧后重放重授权 |
| AGG-R-01 | replace collection 语义核实与实现 | 完整集合替换、空集合、混合新增/更新/删除、集合并发、任一失败整体回滚 |

测试源码存在不代表测试通过；所有真实 PostgreSQL 集成测试统一进入 R2-5 执行。

## 7. 当前决策

- R2-DEC-03 已批准；replace_child_collection 必须按 §5 的全量替换语义实现。
- 当前 DTO/Schema/Parser 若不能表达 item-level create/update/delete，允许按批准语义做最小版本化扩展，并补齐 vectors/Contracts。
- 不实现关系 link/unlink（REM-OP-006 属 Batch B / PROPOSED）。
- 不将父子写操作拆成多个独立 Operation。
- 不直接 SQL 写业务记录。
- 复用 child_update/child_delete 已有事务执行路径，不复制第二套 Runtime。

## 8. 2027-01-02 mainline status correction

本节以当前 `main` 的 `OperationRuntime.cs` 为准，覆盖本文早期“child_delete 仍返回 501”的历史记录。

### 8.1 当前已存在的 Runtime 路径

- `child_update` 与 `child_delete` 均有独立事务内 Runtime 路径，不再仅停留在 DTO/Parser/Schema。
- 两者都要求 parent `target_record_id + expected_version`，并执行 parent PDP action、parent record-scope 授权和父记录锁版本检查。
- 每个 mutation 精确解析 published relationship，确认关系源实体与目标 parent 一致；仅允许 `one_to_many` / `one_to_one`。
- 每个 child 都逐条锁定，校验其外键确实指向当前 parent，逐条校验 child expected_version，并使用 child-specific PDP action。
- child update 只把显式允许字段交给 BusinessData write port；child delete 通过 BusinessData delete port 执行，不复制业务记录 SQL/删除策略。
- 子记录事件与 Operation execution/audit/outbox 处于 Operation transaction scope；任一 child 失败应使整批事务回滚。该行为仍需真实 PostgreSQL 集中验收。

### 8.2 当前明确不支持的语义

- `replace_child_collection` 已进入专用 Runtime first slice；当前实现状态与剩余缺口见 §8.4–§8.12。平台固定最大批量上限尚未接入，测试未运行，不能标记完成。
- child_update/child_delete/replace_child_collection 定义若包含 parent-side effects、state transitions、preconditions、invariants 或 rules，当前仍 fail-closed。不能假定这些规则只针对 parent 或 child，也不能把 pre-effect 规则与 aggregate post-state invariant 混为一谈。
- child_delete 的 `delete_mode` 只允许当前明确支持的 `soft_delete`；显式 restrict/cascade override 不支持，BusinessData 继续执行实体已发布的删除策略。
- 不得把 DTO/Schema 中存在的 delete_mode 或 replace mutation 直接解释成 Runtime 语义。

### 8.3 验收状态

- 上述 Runtime 代码和集成测试源码已存在，但本轮尚未编译或执行。
- R2-5 必须使用真实 PostgreSQL 验证：parent/child PDP 拒绝、跨 parent child id 不泄漏存在性、parent/child expected_version 冲突、单个 child 失败整批回滚、BusinessData delete policy、审计/outbox 原子性、重复请求幂等重放。
- 在这些测试通过前，状态为 `IMPLEMENTED_NOT_VERIFIED`，不能标记 aggregate runtime 完成。


### 8.4 DEC-03 implementation follow-up: collection lock + item selector

- `IOperationAggregateCollectionReader.LockRelatedRecordsAsync` 已增加并由 PostgreSQL Operation transaction 实现；查询仅返回当前 application/entity、relationship FK 指向目标 parent 的 active rows，按 UUID 排序后在当前事务中 `FOR UPDATE`。
- Replace definition 增加 `item_operation_field`；`aggregate_mutation.operation=replace` 表示该 relationship 是声明式完整期望集合，item operation enum 仅允许 `create|update`。ID/version 字段在定义中声明，但在 item schema 中保持 optional，具体按 item operation 条件要求；Parser 拒绝字段名冲突与客户端 delete_mode。
- 新增 parser 测试源码与 vectors；相关 Schema 严格 JSON 语法已修复并可解析。
- replace 已接入 Runtime，并实现 item payload partition、现存集合差异、逐项授权/字段策略、BDM create/update/delete port、published relationship delete_policy、同事务审计/Outbox 与 parent version touch。
- 仍缺平台固定批量上限；真实 PostgreSQL 测试未运行。当前为首轮 Runtime 已实现、未验证，不是 501。


### 8.5 DEC-03 replace_child_collection Runtime first vertical slice

- Runtime 已新增 replace handler：父记录由既有主事务管线先锁定；随后使用 `IOperationAggregateCollectionReader` 锁定该 parent 的全部 active child rows（PostgreSQL 按 UUID 顺序 `FOR UPDATE`）。
- 输入项必须显式标记 `create|update`；update 必须携带 child id + expected_version 并且属于当前 parent 的锁定子集合；create 不接受旧 child id/version。重复 update id 拒绝。
- replace 是完整期望集合：保留/更新仅由 update 项表达；create 项新增；所有未在 update 项中保留的现存子记录都走 BusinessData delete port，删除策略由已发布关系策略决定；空数组因此表示清空集合。
- create/update/delete 分别使用 child_authorization 对应 action 做 PDP；每个既有 child 做记录范围授权，create 使用主体归属构造合成记录上下文并检查写字段。不同动作返回字段策略合并时采用最严格等级及 usages 交集。
- 业务写入通过同一事务中的 `IBusinessDataWritePort`；Operation execution/idempotency/audit/outbox 仍在该事务中写入。domain event 为每个变更子项产生记录。
- 新增集成测试源码覆盖 update+create+implicit delete 组合。尚未运行编译或 PostgreSQL 测试；当前属于实现未验证，不是已完成/已验收。


#### 8.6 Published relationship delete policy enforcement

- Replace 不再把所有遗漏项一律删除。按父子关系已发布的 `delete_policy` 执行：`restrict` 拒绝；`set_null` 通过 child update PDP/record/field auth + BDM update 清空 FK；`cascade`/`soft_delete` 通过 child delete PDP/record auth + BDM delete 软删除；未知策略拒绝。
- 说明：BDM Delete port 执行的是被删除子实体自身 outgoing relationship policies；它不能替代父子关系本身的 delete_policy，因此 replace handler 显式处理父子关系策略，再委托 BDM 完成子记录物理/逻辑写入。
- 新增 stale child version 整批回滚测试源码。所有测试仍未运行。


#### 8.7 Replace integration scenarios added

- 新增 PostgreSQL 集成测试源码：update + create + omitted-child cascade delete；stale child version 在前一个子项已执行 update 后触发，断言整个事务回滚；空 desired array 清空现存子集合。
- 当前测试 fixture 的父子关系 delete_policy 为 cascade；restrict/set_null 分支已有 Runtime 实现但尚无对应真实 PostgreSQL 集成覆盖。
- 所有测试源码仍未运行。


#### 8.8 Relationship policy test fixtures

- Integration fixture 可参数化关系 delete_policy 与 FK nullable 状态。
- 新增 restrict 拒绝删除遗漏 child、set_null 将遗漏 child 的 parent FK 置 null并递增版本的 PostgreSQL 测试源码。
- 仍未运行；需要在真实数据库验证 relationship snapshot 解析、nullable reference 写入与策略错误映射。


#### 8.9 Client delete-policy override negative coverage

- 新增 vectors 与 Parser 单测，明确 replace definition 不得声明 `delete_mode`；运行时只读取已发布关系的 delete_policy。
- 静态源码已提交，vectors/单测未执行。


#### 8.10 Parent version as aggregate optimistic concurrency gate

- Replace 成功后通过 BDM write port 对父记录执行空 patch touch，使 parent version +1；后续 replace 必须提供新的 parent expected_version。父记录锁仍保证并发请求按顺序执行，旧 expected_version 的后续请求在锁内失败。
- 子项全部失败或关系 restrict 拒绝时，父版本 touch 不发生；set_null/cascade 成功路径会与子项修改同事务递增父版本。
- 此行为仅接入 replace handler；child_update/child_delete 原有 parent version 语义未在本轮变更。

#### 8.11 DEC-03 platform-fixed maximum batch size (IMPLEMENTED_NOT_VERIFIED)

- 复用 BusinessData 平台级 `BusinessDataContractConstants.MaxChildrenPerRequest = 200` 作为 replace collection 的单次受影响子记录总上限，不引入第二个可被客户端放宽的配置。
- `OperationAggregateBatchBudget` 按每个 relationship 的锁定现存子记录数 + 显式 create item 数累计预算；更新项已经包含在现存集合中，不重复计数；跨多个 relationship 累加，超过 200 返回 422 `CHILD_COLLECTION_INVALID`。
- 检查发生在每个 relationship 锁定现存集合之后、该 relationship 任何 create/update/delete 写入之前；超限异常使整个 Operation 事务回滚。
- 新增 unit test 源码覆盖 200 边界、超限拒绝和跨 relationship 累计；尚未执行。
- Commits: `1d6a00f9`（预算 helper）、`5d075fbc`（Runtime 接线）、`398c7450`（测试）。


- 混合替换成功集成测试源码增加旧 parent expected_version 二次请求，预期在 parent lock 后 409 且无新增 side effects；测试未执行。


- 顶层 Operation Runtime enabled-kind allowlist 已补入 `replace_child_collection`；否则专用 handler 会被入口 allowlist 先行 501。源码已修复，未运行。


#### 8.12 Missing collection field versus empty collection

- Replace collection property 在 input_schema 中必须声明为 array，但不要求出现在顶层 required；字段缺失表示该 relationship 不变更，空数组表示清空。
- Runtime 在字段缺失时跳过该 relationship，不解析关系、不锁定子集合、不修改子项；若本次所有 relationship 都缺失且无其他变更，则不 touch parent version。
- 真实输入包含集合时，父版本仅在实际子项 create/update/delete/set_null 成功后递增。新增 Parser 与 PostgreSQL 测试源码；未运行。
