# PCR-002 事务边界

## 1. 单事务范围（`IOperationTransactionRunner`）

`PostgresOperationTransactionRunner` 在单个 `NpgsqlConnection` + 单个 `NpgsqlTransaction` 内执行整个工作委托，成功提交、任何异常回滚并重抛原异常。

事务内写入/读取：

1. `operation.execution` 插入（`InProgress`）
2. `operation.idempotency_record` 插入（`InProgress`，唯一索引 `uq_operation_idempotency_principal` 冲突转 `IdempotencyClaimConflictException`）
3. 业务记录锁定/校验/写入：
   - update：`LockRecordAsync`（`FOR UPDATE`，`deleted_at IS NULL`）→ `UpdateRecordAsync`
   - create：`InsertRecordAsync`（主记录）→ 子集合逐条 `InsertRecordAsync`
   - delete：`LockRecordAsync` → `SoftDeleteRecordAsync`（`version=@expected AND deleted_at IS NULL`）
4. `operation.execution` 更新（`Succeeded`/`Rejected`）
5. `operation.idempotency_record` 更新（`Completed`）
6. `operation.audit_event` 插入（append-only）
7. `operation.outbox_event` 插入（pending）

以上任一失败（授权拒绝、业务校验失败、子记录失败、审计/Outbox/提交前故障注入）整体回滚，不留下执行/幂等/审计/Outbox/业务记录行。

## 2. 事务外步骤

- 已发布 Operation 定义解析、输入 JSON Schema 校验、幂等策略校验。
- 实体级 PDP 评估（在幂等查询之前，拒绝返回 403 且不触碰幂等表）。
- 幂等查重/指纹比较（独立短事务，授权通过后才执行）。
- 记录级授权非锁预检（update/delete，独立短事务）。
- `IStorageMappingResolver.ResolveOrCompileAsync` 使用独立连接解析/惰性编译 storage mapping 元数据（与既有 `BusinessDataRuntime` 一致；业务记录写入仍在 Operation 事务内）。

## 3. 原子性验证

- 主从创建：主记录先插入，任一子记录校验/字段策略/关系校验失败抛出 `OperationException` → 事务回滚，主记录行数为 0（`OperationWriteModelTests.CreateAggregate_ChildFailureOrInvalidRelationship_RollsBackWholeTransaction`）。
- 字段策略/业务校验失败：事务回滚，执行/幂等/审计/Outbox 均为 0。
- 审计/Outbox/commit 故障注入：既有 `OperationFaultInjectionTests` 回归通过。

## 4. 父记录锁顺序

`parent_binding` 在创建子记录前对父记录执行 `SELECT ... FOR UPDATE`（`deleted_at IS NULL`），并在同一事务内完成父实体 PDP 与记录级授权；父记录不存在/已删除/不可见时不写入子记录。
