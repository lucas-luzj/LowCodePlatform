# 本地开发环境初始化（A-3 及后续）

## 1. 环境变量

复制 `.env.example` 为 `.env` 或直接设置系统环境变量（禁止提交真实密码）：

```powershell
$env:PG_CONNECTION_STRING = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=CHANGE_ME"
```

- `PG_CONNECTION_STRING`：`Platform.Api` 运行连接串（`Database` 可指向 `lowcode_dev`）。
- `PG_TEST_CONNECTION_STRING`：集成测试连接串（指向 `postgres` 维护库，测试自行创建/删除临时库）。

## 2. 初始化开发库 `lowcode_dev`

仓库提供幂等脚本 `scripts/init-dev-db.ps1`（仅依赖本机 `psql`，自动查找 PATH 或 PostgreSQL 安装目录）：

```powershell
# 仅建库并执行 001 -> 002 -> 003 -> 004 迁移
./scripts/init-dev-db.ps1

# 同时种子基础授权数据（部门 dept_sales/dept_other、角色 sales_rep/sales_manager、
# 主体 sales.rep.a / sales.rep.b / sales.manager）
./scripts/init-dev-db.ps1 -SeedDemoAuth

# 指定自定义原始 API Key（不传则随机生成并在控制台打印一次）
./scripts/init-dev-db.ps1 -SeedDemoAuth -SalesRepAKey '<raw-key-a>' -SalesRepBKey '<raw-key-b>' -ManagerKey '<raw-key-m>'
```

说明：

- 脚本只把原始 API Key 的 **SHA-256 小写 hex** 写入 `auth.principal.api_key_hash`，数据库不保存明文。
- 重复执行安全（建库检查 + 001~004 幂等迁移 + `ON CONFLICT` 种子）。
- 自定义目标库：`-Database lowcode_dev_xxx`；指定 psql：`-PsqlPath 'C:\Program Files\PostgreSQL\18\bin\psql.exe'`。

## 3. 导入应用与配置访问策略

1. 启动 `Platform.Api` 并配置 `ADMIN_API_KEY`（管理 API 引导凭据）。
2. 通过管理 API 导入并发布定义包（`POST /api/v1/management/packages/import` + `POST .../publish`）。
3. 按导入后的 `application_id`、实体与角色向 `auth.access_policy` 写入记录范围（`record_scope_json`）、字段策略（`field_policies_json`）与 `allow_aggregate`；未配置策略的运行时查询一律 `403` 拒绝（fail-closed）。
4. 客户端使用 `Authorization: Bearer <raw-api-key>` 访问 `/api/v1/runtime/...`，服务端按 SHA-256 哈希解析 `auth.principal` 主体。

## 4. 相关文档

- 迁移清单与说明：`database/migrations/README.md`
- A-3 验收报告：`docs/acceptance/A-3-acceptance-report.md`
