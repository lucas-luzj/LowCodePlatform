# PCR-002 幂等与并发

## 1. 幂等键与请求指纹

- 唯一键：`(application_id, operation_id, operation_version, principal_id, idempotency_key)`（`uq_operation_idempotency_principal`）。
- 请求指纹 `OperationInputHasher.ComputeRequestFingerprint` 绑定：
  `active_department_id / application_id / expected_version / input / operation_id / operation_version / principal_id / target_record_id`。
- 相同键 + 相同指纹：重放已存储输出/事件/审计 ID（`idempotency_replayed=true`）；不同指纹或不同操作/版本：409 `OPERATION_IDEMPOTENCY_CONFLICT`；执行中：`status=InProgress`。
- 授权在幂等读取之前执行（fail closed），未授权主体不能通过已有幂等键获得重放结果。

## 2. create 幂等

- create 请求 `target_record_id` 为空；新记录 ID 在进入事务前分配，并写入 `operation.execution.target_record_id` 与 `operation.idempotency_record.target_record_id`。
- 重放/冲突解决时以幂等记录中的 `target_record_id` 作为重放目标记录，校验当前主体对已创建记录的读范围后返回存储结果。
- 被拒绝（Rejected）的 create 无业务记录；重放时若记录不存在则跳过记录范围锁定，直接返回存储的 Rejected 结果。
- 并发同键 create：唯一索引保证仅一个事务成功插入幂等声明；其余事务等待后得到 `IdempotencyClaimConflictException`，转入冲突解决并重放/返回 InProgress，不会产生第二条业务记录。

## 3. delete 幂等与并发

- delete 请求必须带 `target_record_id` 与 `expected_version`（缺失返回 409）。
- 幂等记录保存 `target_record_id` 与 `expected_version`；相同键重放返回存储的 `{record_id, deleted:true}`。
- delete 重放使用 `LockRecordIncludingDeletedAsync` 对已软删除记录重新校验记录范围，避免重放绕过授权。
- 并发 delete（相同 `expected_version`）：事务内 `SELECT ... FOR UPDATE` 串行化；先提交者软删除并 version+1，后到者查询不到活跃行但检测到含删除行存在 → 409 `OPERATION_CONCURRENCY_CONFLICT`；不同 `expected_version` 直接 409。
- 重复删除（非重放）：记录已软删除 → 409。

## 4. 事务内顺序

create/delete/update 均在单事务内先写 `operation.execution` 与幂等声明，再执行授权/业务校验/业务写入；失败整体回滚。并发场景下锁记录/唯一索引作为最终串行化点。
