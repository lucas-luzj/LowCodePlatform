# D-ADR-004：统一业务写入

**已采纳（随 D0 于 2026-12-29 批准）；依赖的上游能力在对应 PCR 交付前不得实现或启用。** 负责人：Operation、BusinessData、A3、Workflow、D1/D3；依赖 [PCR-003](../protocol-changes/PCR-003-operation-aggregate-write.md)。

**决策。** Create / Update / Delete、主从变更以及业务动作一律引用固定 `operation_id` 与版本，经 `IOperationRuntime` 执行；不调用记录 CRUD 端点作为 fallback。上游通过正式事务协作端口处理一个聚合的一批变更，Data 层提供存储/校验语义，D 不接触存储接口。预期版本适用于被修改的聚合，服务端记录要受控锁定；关系归属、父记录可见与授权必须在事务内复核。

拟议顺序：固定定义版本 → 验证入口/输入及实体授权 → 目标权限预检 → 同事务抢占幂等并锁定父/子、复核范围/关系/写字段与预期版本 → 执行规则和计算 → 全部变更 → 加控制的输出、强审计与 Outbox → 提交 → 异步分发。重复请求始终以当前权限重查、重新投影；冲突/授权拒绝不落业务变更；业务拒绝可按原契约保留审计/执行结论，技术/审计/Outbox 失败回滚整批写。Workflow 启动走合规的持久事件/受理和幂等消费，不称其与业务写是一笔事务。导出等长任务只有在明确授权、状态、取消和重复消费的正式协议存在后开放。

**证据。** `OperationRuntime` 执行现有目标的 `set_field`，已有锁、规则、幂等/重放、并发、审计/Outbox；`IBusinessDataRuntime.CreateAsync` 的父子数据层事务与 Operation 不是同一个正式边界。`WorkflowRuntime` 消费 Operation，不宜反向创建工程引用。`OperationFaultInjectionTests` 等只证明已有单记录路径。

**替代与迁移。** 多次串联 Operation、补偿来模拟单聚合原子性、直接调用数据 Runtime 均拒绝。保留现有单目标 Operation 和原客户端兼容行为，新行为用经批准的版本/能力明示。D 只接新路径；管理的实体要防止旧写入口绕过已批准策略，影响已集成方的切换须单列版本、通知和回归。

**验收。** 高风险，需上游。真实 PostgreSQL 验证一次 Operation 完成父子增/改/删；跨用户/部门、不可见父、错误归属、禁止字段均拒绝；重复、争用、旧版本、执行中撤权和各故障点证明业务记录、业务事件、审计与幂等结果遵守契约。
