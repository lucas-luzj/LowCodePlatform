# PCR-003：Operation 聚合写入与异步动作

**提案，未批准。** 所有者：Operation、BusinessData、A3、Workflow；影响 D1–D4、D6。阻塞：`BLOCKED: PROTOCOL_CHANGE_REQUIRED`。

- **现状和缺口**：`operation-definition.schema.json` 的 `set_field` 与 `IOperationTransaction.UpdateRecordAsync` 落在既存单目标；`IBusinessDataRuntime` 另有 CRUD 及创建父子数据事务。未发现上游正式的原子聚合 Create/Update/Delete 与父记录授权协作端口，也未发现通用长任务/导出动作协议。
- **业务场景**：新增订单及多行明细、更新/删除已存在的聚合、审批启动；任意一行违反政策、约束或并发版本都不得部分写入。操作重试不能重复生成订单或审批。
- **建议变更**：定义版本化聚合命令、行归属/预期版本、服务端资源解析与同事务授权、有界事务操作及标准结果；走已有 Operation 的幂等、规则、审计、Outbox 契约。由上游提供批准的 BDM 事务协作，不让 D 直接调用写层。流程/导出按独立批准的异步受理、权限与状态处理；无合同则不发布相应动作。
- **替代与兼容**：拒绝分多次调用或 D 私有 SQL。保留现有单目标行为与版本协商；先加入新 Operation，D 管理的实体切换到该唯一写路径，并对旧端点列出迁移计划与拒绝条件，避免绕开。
- **向量**：同聚合正确增/改/删、重复/并发、旧 `expected_version`、不可见/外部门父及伪造归属拒绝、字段拒绝、审计与 Outbox 失败整批回滚、事件恢复不重启重复流程；回归传统 Operation。
