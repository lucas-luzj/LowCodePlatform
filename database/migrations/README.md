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

## 本地开发库初始化
- 一键建库并按序执行 `001` → `002` → `003` → `004` → `005`（可选种子基础授权数据）：
  `./scripts/init-dev-db.ps1 -SeedDemoAuth`（连接串取自 `PG_CONNECTION_STRING`，详见 `deployment/development/README.md`）。
