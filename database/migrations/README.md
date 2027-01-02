# 数据库迁移说明

## 执行原则
- 所有迁移脚本从 `001` 递增编号。
- 必须可重复执行（幂等），不得破坏已有结构和数据。
- 目标数据库：PostgreSQL 16+（当前开发机为 PostgreSQL 18）。
- 连接串通过环境变量 `PG_CONNECTION_STRING` / `PG_TEST_CONNECTION_STRING` 提供，禁止硬编码密码。

## 迁移清单
- `001_definition_schema.sql`：A-1 定义仓库（`definition.application`、`definition.definition`、`definition.definition_version` + 唯一约束 + 外键 + 已发布版本不可变触发器）。
- `002_business_record.sql`：A-2 业务数据共享记录表（`business.business_record` + 系统物理列 + `definition_version`/`mapping_version` 绑定 + 软删除字段 + 归属/版本索引）。
- `003_record_relation_and_mapping.sql`：A-2 多对多关系表 `business.record_relation`、不可变存储映射表 `business.storage_mapping`（含不可变触发器）与受控索引注册表 `business.storage_index`。
- `004_authorization_schema.sql`：A-3 轻量授权模型（`auth.department`、`auth.principal` 仅存 API Key SHA-256 哈希、`auth.role`、`auth.principal_role`、`auth.access_policy` 记录范围与字段策略 JSONB）。
- `005_principal_department.sql`：多部门成员关系（`auth.principal_department`，含主部门/负责人/有效期/启停）、`auth.principal_role` 支持同一角色多部门作用域（`NULLS NOT DISTINCT` 唯一索引）、旧 `auth.principal.department_id` 回填与同步触发器、只追加审计表 `auth.audit_event`（含防改删触发器）。
- `006_operation_workflow_runtime.sql`：B 阶段运行时模型（`operation` 定义/执行/幂等/审计/Outbox、`operation.bep_definition` 与实例/节点执行、`workflow` 定义/实例/人工任务/等待/已处理事件），含 Operation 定义版本与审计表的不可变/只追加触发器。
- `007_ui_definition.sql`：C 阶段 UI 定义持久化（`ui.ui_definition`，基于 revision 的乐观并发控制）。
- `008_bc_fix_operation_idempotency.sql`：BC-FIX-001 Operation 幂等作用域（principal）与请求指纹：为 `operation.idempotency_record` 增加作用域/指纹列并从 `operation.execution` 回填历史行，替换全局唯一约束为按 principal 作用域唯一索引。
- `009_bep_workflow_definition_immutability.sql`：BC-FIX-005 `operation.bep_definition` 与 `workflow.definition` 已发布/废弃版本数据库级不可变保护（`trg_bep_definition_immutable`、`trg_workflow_definition_immutable`：published 仅允许转为 deprecated 且业务字段不变，deprecated 拒绝任何更新，published/deprecated 拒绝删除，draft 行允许编辑与删除）。
- `010_bc_fix_workflow_event_inbox.sql`：BC-FIX-010 持久化 Workflow 外部事件收件箱；保存来源、事件 ID、payload、租约、重试状态与完成时间，回填旧 `processed_event` 后由 `event_inbox` 统一承担去重与恢复。
- `011_a3_resource_authorization.sql`：A3-RESOURCE-AUTH-SPEC-001 统一资源授权模型（`auth.resource_policy` 支持 application/page 显式 permit/deny 策略、角色主体、全局/精确部门作用域、`NULLS NOT DISTINCT` 唯一索引与查询索引，以及 `auth.resource_policy_revision` 应用级策略版本号表）；不修改既有 `auth.access_policy` 等表。
- `012_auth_principal_department_trigger_no_reactivate.sql`：禁止已停用部门成员关系被直接更新为 active，防止绕过显式重新启用流程。
- `013_auth_access_policy_revision_trigger.sql`：将 `auth.access_policy` 的 INSERT/UPDATE/DELETE 纳入同一 `auth.resource_policy_revision` 应用级单调版本；覆盖存储层、管理写入口和直接 SQL，作为授权缓存的失效依据。
- `014_business_module_draft.sql`：REM-BDM-001 第一批草稿持久化（`business_module.module`、`business_module.module_version`），包含精确模块/版本唯一键、草稿修订号、内容与哈希约束、版本指针一致性检查及已发布/归档版本不可变触发器；不包含发布 Job、租约、上游预备、激活指针或运行时解析。
- `015_bep_operation_execution_idempotency.sql`：为 `operation.bep_instance` 增加可空 `operation_execution_id` 与非空唯一索引；仅 Operation Business Action 触发的 BEP start 使用该身份，保证 Outbox 至少一次投递不会创建重复 BEP 实例。
- `016_a3_business_module_resource_authorization.sql`：R2-DEC-06（负责人 2027-01-02 批准）扩展 `auth.resource_policy` 允许 `business_module` resource type 与 `create/edit_draft/validate/publish/activate/read_draft/read_history/read_publication` actions；不自动授予任何主体权限，未知动作仍拒绝。
- `017_business_module_publication_activation.sql`：R2-DEC-08 创建不可变 `business_module.publication_snapshot` 与独立 `business_module.activation_pointer`；发布快照精确绑定模块版本、schema/compiler version、content/artifact hash 和快照 JSON；激活指针按 activation_revision 乐观并发更新，可回滚到历史 publication，不修改历史快照。
- `018_operation_sequence_step_receipt.sql`：R2-DEC-04 建立 durable `operation.sequence_step_receipt`，按 parent execution + step_id/order 唯一记录每一步的固定 Operation 版本、child idempotency key、child execution、input hash、projected output、失败信息及 compensation Operation/执行状态；用于跨 Operation 独立事务的恢复与逆序补偿，不宣称跨 Operation 原子事务。
- `019_operation_execution_accepted_status.sql`：REM-OP-004 Workflow 动作受理将 Operation execution 状态记录为 `Accepted`，异步 consumer 再终结为 `Succeeded`/`Failed`；扩展 `chk_operation_exec_status` 约束以允许 `Accepted`（幂等）。
- `020_computed_definition_snapshot.sql`：R2-DEC-02 为已发布 entity version 持久化不可变 computed-definition snapshot，校验 snapshot 与发布定义版本/内容哈希/应用身份精确一致，并在事务提交时强制含 computed 字段的 entity 1.1.0 发布必须同时存在 snapshot。
- `021_ui_definition_publication_snapshot.sql`：R2-3/R2-4 为每个已发布 UI Definition revision 写入不可变 `ui.ui_definition_publication` 快照，按 application/page/revision 精确读取；更新/删除由数据库触发器拒绝，支持 BusinessModule 对 UI page 的 exact-version binding。

## 本地开发库初始化
- 一键建库并按序执行 `001` → `002` → `003` → `004` → `005`（可选种子基础授权数据）：
  `./scripts/init-dev-db.ps1 -SeedDemoAuth`（连接串取自 `PG_CONNECTION_STRING`，详见 `deployment/development/README.md`）。
