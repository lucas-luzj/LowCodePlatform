# ADR-002：A-1 定义仓库采用 PostgreSQL + Npgsql 显式 SQL

- **状态**：已采纳（基线）
- **决策**：使用 `definition.application`、`definition.definition`、`definition.definition_version` 三表，直接用 Npgsql + 参数化 SQL 访问，A-1 不引入 ORM。`definition.current_version` 仅作快捷指针，`definition_version` 为权威版本事实来源；已发布版本由代码检查 + 数据库触发器双重保证不可变。
- **环境适配**：开发机已运行 PostgreSQL 18 且无 Docker，集成测试直连本机 PG 18（连接串走环境变量 `PG_TEST_CONNECTION_STRING`，每次测试创建并清理独立临时库），不依赖 Testcontainers。
- **后果**：事务边界、行锁（`SELECT ... FOR UPDATE`）和唯一约束完全透明可控。
