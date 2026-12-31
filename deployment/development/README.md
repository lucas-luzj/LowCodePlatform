# 本地开发环境初始化（A-3 及后续）

## 1. 环境变量

复制 `.env.example` 为 `.env` 或直接设置系统环境变量（禁止提交真实密码）：

```powershell
$env:PG_CONNECTION_STRING = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=CHANGE_ME"
```

- `PG_CONNECTION_STRING`：`Platform.Api` 运行连接串（`Database` 可指向 `lowcode_dev`）。
- `PG_TEST_CONNECTION_STRING`：集成测试连接串（指向 `postgres` 维护库，测试自行创建/删除临时库）。本地推荐使用 pgserve 内存模式（见下节）：`Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres`。
- `ADMIN_API_KEY`（或 `Admin:ApiKey`）：**仅用于引导/运维**的共享管理密钥；运行时业务端点（记录/关系/查询）拒绝该凭据（`403 AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN`），业务调用必须使用 `auth.principal` 中独立主体的 API Key。`Admin:PreviousApiKeys` / `ADMIN_PREVIOUS_API_KEYS`（逗号或分号分隔）用于密钥轮换窗口，同一 `Admin:OperatorId` 保持不变。
- `QUERY_CURSOR_SIGNING_KEY`（或 `Query:CursorSigningKey`）：分页游标 HMAC-SHA256 签名密钥（至少 32 字节）。生产环境未配置或长度不足将启动失败；本地开发未配置时使用进程级随机密钥（仅单进程有效）。
- `X-Active-Department-Id`：业务请求可选请求头，指定本次操作的期望有效部门；服务端校验其必须是主体当前有效成员关系，否则返回 `403 AUTH_DEPARTMENT_FORBIDDEN`。未提供时使用主体主部门（primary membership）。

## 2. 测试数据库（pgserve + 内存盘数据目录）

本地集成测试统一使用 pgserve（嵌入式 PostgreSQL 18），**数据目录放在内存盘 `R:\pgserve-data`**（`--data`，脚本检测到 `R:` 盘时自动启用；Windows 上不传 `--data` 时集群实际落在 `%TEMP%` 临时目录，实测慢约 1.8 倍）。端口 5435，不触碰系统 5432 服务；重启或清空内存盘即得到全新测试库。CI 仍使用 5432 的 postgres service 容器。

```powershell
# 首次需安装一次（如尚未安装）
npm install -g pgserve --registry=https://registry.npmmirror.com

powershell -File scripts\pgserve-testdb.ps1 init      # 首次：准备 bun 硬链/二进制缓存并启动
powershell -File scripts\pgserve-testdb.ps1 start     # 启动（默认数据目录 R:\pgserve-data；无 R: 时退回临时模式）
powershell -File scripts\pgserve-testdb.ps1 status    # 查看状态、数据目录与连接串
powershell -File scripts\pgserve-testdb.ps1 stop      # 停止

$env:PG_TEST_CONNECTION_STRING = "Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres"
```

说明：`-DataDir 'D:\pgserve-data'` 可指定其他目录，`-DataDir ''` 强制使用 pgserve 默认临时模式。pgserve 会自动创建测试所需的临时库；`scripts/pg-ramdisk.ps1` 为 initdb 方案备选，已不推荐。

## 3. 初始化开发库 `lowcode_dev`

仓库提供幂等脚本 `scripts/init-dev-db.ps1`（仅依赖本机 `psql`，自动查找 PATH 或 PostgreSQL 安装目录）：

```powershell
# 仅建库并执行 001 -> 002 -> 003 -> 004 -> 005 迁移
./scripts/init-dev-db.ps1

# 同时种子基础授权数据（部门 dept_sales/dept_other、角色 sales_rep/sales_manager、
# 主体 sales.rep.a / sales.rep.b / sales.manager）
./scripts/init-dev-db.ps1 -SeedDemoAuth

# 指定自定义原始 API Key（不传则随机生成并在控制台打印一次）
./scripts/init-dev-db.ps1 -SeedDemoAuth -SalesRepAKey '<raw-key-a>' -SalesRepBKey '<raw-key-b>' -ManagerKey '<raw-key-m>'
```

说明：

- 脚本只把原始 API Key 的 **SHA-256 小写 hex** 写入 `auth.principal.api_key_hash`，数据库不保存明文。
- 重复执行安全（建库检查 + 001~005 幂等迁移 + `ON CONFLICT` 种子）。
- 自定义目标库：`-Database lowcode_dev_xxx`；指定 psql：`-PsqlPath 'C:\Program Files\PostgreSQL\18\bin\psql.exe'`。

## 4. 导入应用与配置访问策略

1. 启动 `Platform.Api` 并配置 `ADMIN_API_KEY`（管理 API 引导/运维凭据，仅可用于管理端点）与 `QUERY_CURSOR_SIGNING_KEY`（游标签名密钥）。生产环境两者必须为高熵随机值，否则启动失败。
2. 通过管理 API 导入并发布定义包（`POST /api/v1/management/packages/import` + `POST .../publish`）。
3. 按导入后的 `application_id`、实体与角色向 `auth.access_policy` 写入记录范围（`record_scope_json`）、字段策略（`field_policies_json`）与 `allow_aggregate`；未配置策略的运行时查询一律 `403` 拒绝（fail-closed）。
4. 客户端使用 `Authorization: Bearer <raw-api-key>` 访问 `/api/v1/runtime/...`，服务端按 SHA-256 哈希解析 `auth.principal` 主体。

## 5. 相关文档

- 迁移清单与说明：`database/migrations/README.md`
- A-3 验收报告：`docs/acceptance/A-3-acceptance-report.md`
