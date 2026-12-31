# LowCodePlatform

协议优先的低代码企业应用平台。以**业务定义（Definition）**为唯一事实来源，由后端提供定义管理、动态业务数据存储、授权、查询（BQM）、业务执行（Operation / BEP）与工作流运行时，前端提供基于 Vue 3 的 UI Runtime 与可视化设计器。

> 第一阶段采用**模块化单体 + Worker**（ADR-001）：模块之间通过正式契约隔离，跨模块不得访问对方私有表或私有代码，保留后续按需拆分的能力。

## 当前进展

| 阶段 | 内容 | 状态 |
|---|---|---|
| A-1 | 定义契约与定义仓库（`Definition` 模块） | ✅ 已完成 |
| A-2 | 动态业务数据存储、Storage Mapping 与 CRUD Runtime（`BusinessData` 模块） | ✅ 已完成 |
| A-3 | 授权、BQM 查询校验/编译/执行（`Authorization`、`Query` 模块） | ✅ 已完成 |
| B | Operation / BEP / Workflow 运行时 | ✅ 已完成 |
| C | Vue 3 UI Runtime 与 Designer 工作台 | ✅ 已完成 |
| BC-FIX | 幂等与授权顺序、记录/字段级授权、实例访问控制、系统调度隔离、定义不可变、组件扩展边界、CI 门禁规范 | ✅ 已完成 |
| BC-FIX Wave 1–2 | 审查整改：认领人权限、幂等重放统一脱敏、前后端认证协议统一、Workflow 事件/Timer/HumanTask 恢复与原子推进、TaskParticipant 实例访问 | ✅ 已完成（`6bdf4fc`、`6db7ce5`） |
| BC-FIX Wave 3–4 | 真实浏览器 E2E 闭环、CI 真实运行、文档/任务状态统一、独立终审 | ✅ 已完成 |

- 基线契约版本：`definition-contract/1.0.0`、`business-data-contract/1.0.0`、`authorization-contract/1.0.0`、`bqm-query-contract/1.0.0`、`operation` / `bep` / `workflow` / `ui-definition` 1.0.0。
- 最新全量验证（2026-12-29）：后端 **1883 通过 / 0 失败 / 0 跳过**（13 个测试工程逐工程串行，真实 PostgreSQL 18）；前端 **36 个测试文件 / 333 项测试通过**，`typecheck / lint / test / build` 全部通过；真实浏览器 E2E **4/4**；GitHub Actions CI 全绿。详见 [BC-FIX 验收报告](docs/acceptance/BC-FIX-acceptance-report.md)。

## 核心模块

| 模块 | 目录 | 职责 |
|---|---|---|
| Definition | `src/backend/Modules/Definition` | 应用/实体/字段/关系定义、版本管理、JSON Schema 校验、定义包导入与发布 |
| BusinessData | `src/backend/Modules/BusinessData` | 基于 JSONB 的共享业务记录表、Storage Mapping、多对多关系、记录的 CRUD Runtime |
| Authorization | `src/backend/Modules/Authorization` | 主体/部门/角色、多部门成员关系、记录范围与字段策略（fail-closed） |
| Query | `src/backend/Modules/Query` | BQM 查询校验、编译与执行；**先授权后计算**，零任意 SQL，游标签名分页 |
| Operation | `src/backend/Modules/Operation` | Operation 运行时、BEP 执行图、幂等（principal 作用域）、审计、Outbox |
| Workflow | `src/backend/Modules/Workflow` | 流程定义/实例、人工任务、等待/定时器、事件处理、恢复与取消 |

每个模块内部按 `Contracts → Domain → Application → Infrastructure` 四层拆分，工程清单见 `src/backend/Modules/`。

## 架构概览

```mermaid
flowchart LR
    FE["Vue 3 前端<br/>Designer / UI Runtime / 任务"] --> API["Platform.Api<br/>Minimal API + OpenAPI"]
    API --> DEF[Definition]
    API --> BD[BusinessData]
    API --> AUTH[Authorization]
    API --> QRY[Query]
    API --> OP[Operation]
    API --> WF[Workflow]
    DEF -. 契约 .-> BD
    AUTH -. 策略 .-> BD
    AUTH -. 策略 .-> QRY
    OP --> BD
    OP --> AUTH
    OP --> WF
    WF --> OP
    BD --> PG[(PostgreSQL 16+)]
    DEF --> PG
    AUTH --> PG
    QRY --> PG
    OP --> PG
    WF --> PG
    API --> UI[ui.ui_definition]
    UI --> PG
```

关键技术决策见 `docs/adr/`：

- **ADR-001**：模块化单体 + Worker，不做微服务拆分。
- **ADR-002**：定义仓库采用 PostgreSQL + Npgsql 显式 SQL，不引入 ORM；已发布定义由代码检查 + 数据库触发器双重保证不可变。
- **ADR-003**：核心契约使用 JSON Schema Draft 2020-12（`additionalProperties: false`），.NET SDK 11.0.101 构建，目标框架 `net10.0`，`TreatWarningsAsErrors=true`。

## 技术栈

| 层 | 技术 |
|---|---|
| 后端 | ASP.NET Core Minimal API（net10.0）、Npgsql 显式参数化 SQL、JsonSchema.Net 7.4.0、OpenAPI |
| 数据库 | PostgreSQL 16+（开发与测试使用本机 PostgreSQL 18，无 Docker 依赖） |
| 前端 | Vue 3.5、TypeScript 5.8、Vite 6、Vitest 3 + `@vue/test-utils` + jsdom、ESLint 9 |
| 工程 | .NET SDK 11.0.101（`global.json` 固定）、Node.js 22、GitHub Actions 门禁规范（见 `docs/ci-gates.md`） |

## 目录结构

```text
LowCodePlatform/
├── src/
│   ├── backend/
│   │   ├── Platform.Api/              # Web 宿主、端点、鉴权、中间件、后台 Worker
│   │   ├── Platform.Application/      # 平台级应用服务
│   │   ├── Platform.Domain/           # 平台级领域模型
│   │   ├── Platform.Infrastructure/   # 数据库连接工厂、UI 定义存储与校验
│   │   └── Modules/                   # Definition / BusinessData / Authorization / Query / Operation / Workflow
│   └── frontend/src/
│       ├── app-shell/                 # 应用外壳与哈希路由（#/、#/runtime、#/designer、#/tasks）
│       ├── shared/                    # API 客户端、契约类型与校验器、设计令牌
│       ├── ui-runtime/                # 渲染器、组件注册表、数据适配器、交互运行时、页面宿主
│       └── designer/                  # 工作台、结构树、画布、属性面板、命令历史、校验、预览
├── database/migrations/               # 001~010 幂等 SQL 迁移
├── definitions/
│   ├── schemas/                       # 各领域 JSON Schema 与正反样例
│   └── applications/sales-demo/       # 销售演示应用定义
├── deployment/development/            # 本地开发环境说明与 .env 示例
├── scripts/init-dev-db.ps1            # 本地开发库初始化脚本
├── tests/                             # 13 个后端测试工程（单元 / 契约 / 集成）
├── docs/                              # 总体设计、架构规范、ADR、验收报告
└── tasks/                             # 多 Agent 任务包与调度指南
```

## 快速开始

### 1. 环境要求

- .NET SDK **11.0.101**（由 `global.json` 固定，`rollForward: latestPatch`）
- Node.js **22** 与 npm
- PostgreSQL **16+**（推荐 18）及 `psql` 客户端
- PowerShell（用于执行库初始化脚本）

### 2. 配置环境变量

参考 `deployment/development/.env.example`，**不要提交真实密码或密钥**：

| 变量 | 用途 |
|---|---|
| `PG_CONNECTION_STRING` | `Platform.Api` 运行连接串，例如 `Host=localhost;Port=5432;Database=lowcode_dev;Username=postgres;Password=CHANGE_ME` |
| `PG_TEST_CONNECTION_STRING` | 集成测试连接串，指向 `postgres` 维护库，测试会自行创建/删除临时库；本地推荐指向 pgserve 实例（`Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres`，见下方“本地测试数据库”） |
| `ADMIN_API_KEY`（或 `Admin:ApiKey`） | 引导/运维用共享管理密钥（至少 32 字符）；**运行时业务端点拒绝该凭据** |
| `ADMIN_PREVIOUS_API_KEYS` | 可选，密钥轮换窗口内仍接受的旧管理密钥（逗号或分号分隔） |
| `QUERY_CURSOR_SIGNING_KEY`（或 `Query:CursorSigningKey`） | 分页游标 HMAC-SHA256 签名密钥（至少 32 字节）；生产必填，未配置时非生产环境使用进程级随机密钥 |

```powershell
$env:PG_CONNECTION_STRING = "Host=localhost;Port=5432;Database=lowcode_dev;Username=postgres;Password=CHANGE_ME"
$env:PG_TEST_CONNECTION_STRING = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=CHANGE_ME"
$env:ADMIN_API_KEY = "CHANGE_ME_AT_LEAST_32_RANDOM_CHARS"
$env:QUERY_CURSOR_SIGNING_KEY = "CHANGE_ME_AT_LEAST_32_BYTES_RANDOM_SECRET"
```

### 3. 初始化开发数据库

```powershell
# 创建 lowcode_dev 并执行 001~005 幂等迁移；-SeedDemoAuth 额外种子演示主体
./scripts/init-dev-db.ps1 -SeedDemoAuth

# 脚本当前只覆盖 001~005，继续按序执行 006~010（均幂等）
Get-ChildItem database/migrations/006_*.sql, database/migrations/007_*.sql, database/migrations/008_*.sql, database/migrations/009_*.sql, database/migrations/010_*.sql |
  ForEach-Object { psql -h localhost -p 5432 -U postgres -d lowcode_dev -v ON_ERROR_STOP=1 -f $_.FullName }
```

- 种子会创建部门 `dept_sales` / `dept_other`、角色 `sales_rep` / `sales_manager`、主体 `sales.rep.a` / `sales.rep.b` / `sales.manager`。
- 原始 API Key 仅在控制台打印一次，数据库只保存 SHA-256 哈希；请妥善保存。
- 迁移清单与说明见 [`database/migrations/README.md`](database/migrations/README.md)。

### 4. 启动后端

```bash
dotnet build LowCodePlatform.sln --no-incremental -v q
dotnet run --project src/backend/Platform.Api
```

默认开发配置监听 `http://localhost:63352`（HTTPS：`https://localhost:63351`）。健康检查：

```bash
curl http://localhost:63352/health
```

OpenAPI 文档在开发环境通过 `/openapi/v1.json` 暴露（`MapOpenApi`）。

### 5. 启动前端

```bash
npm ci --prefix src/frontend
npm run dev --prefix src/frontend
```

前端使用哈希路由：

- `#/`：工作台首页
- `#/runtime/{appCode}/{pageId}`：渲染已保存的页面
- `#/designer/{appCode}/{pageId}`：页面设计器
- `#/tasks`、`#/tasks/{appCode}`：审批任务入口（契约/Mock 级）

前端 API 基地址可通过 `VITE_API_BASE_URL` 指定（未设置时取当前页面 origin）。

### 6. 导入应用与访问策略（可选，体验完整链路）

1. 使用管理密钥调用管理 API 导入并发布定义包：`POST /api/v1/management/packages/import`。
2. 按导入后的 `application_id`、实体与角色向 `auth.access_policy` 写入 `record_scope_json`、`field_policies_json` 与 `allow_aggregate`；未配置策略的运行时查询一律 `403` 拒绝（fail-closed）。
3. 客户端使用 `Authorization: Bearer <raw-api-key>` 访问 `/api/v1/runtime/...`；可选请求头 `X-Active-Department-Id` 指定有效部门（必须是主体当前有效成员关系）。

更多说明见 [`deployment/development/README.md`](deployment/development/README.md)。

## 测试与质量门禁

### 后端

#### 本地测试数据库（pgserve + 内存盘数据目录）

本地集成测试统一使用 [pgserve](https://www.npmjs.com/package/pgserve)（嵌入式 PostgreSQL 18），**数据目录放在内存盘**：`--data R:\pgserve-data`（脚本在检测到 `R:` 盘时自动启用；Windows 上 pgserve 默认不传 `--data` 时集群实际落在 `%TEMP%` 临时目录，实测比内存盘慢约 1.8 倍）。集群不触碰系统 PostgreSQL 5432 服务，重启/清空内存盘即得到全新测试库。首次需安装一次（`npm install -g pgserve --registry=https://registry.npmmirror.com`），之后：

```powershell
# 首次：确保 CLI/bun 硬链/二进制缓存就绪并启动（幂等，可重复执行）
powershell -File scripts\pgserve-testdb.ps1 init
# 日常（默认数据目录 R:\pgserve-data；无 R: 盘时自动退回 pgserve 临时模式）
powershell -File scripts\pgserve-testdb.ps1 start      # 启动（端口 5435，自动关闭 fsync/synchronous_commit/full_page_writes）
powershell -File scripts\pgserve-testdb.ps1 status     # 查看状态、数据目录与连接串
powershell -File scripts\pgserve-testdb.ps1 stop

# 指向 pgserve 后运行测试
$env:PG_TEST_CONNECTION_STRING = "Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres"
```

> 可选参数：`-DataDir 'D:\pgserve-data'` 指定其他目录；`-DataDir ''` 强制使用 pgserve 默认临时模式。脚本自动处理 pgserve 在 Windows 上的两个打包问题（bun 硬链、embedded-postgres 二进制缓存）。CI（GitHub Actions）仍使用 5432 的 `postgres` service 容器，不依赖 pgserve。`scripts/pg-ramdisk.ps1` 为 initdb 方案的备选，已不推荐。

#### 运行测试

```bash
# 构建（0 警告 0 错误）
dotnet build LowCodePlatform.sln --no-incremental -v q

# 串行执行全部测试工程（与 CI 等价；集成测试需要 PG_TEST_CONNECTION_STRING）
export PG_TEST_CONNECTION_STRING="Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres"
for csproj in tests/*/*.csproj; do
  project="$(basename "$csproj" .csproj)"
  dotnet test "$csproj" --no-build --logger trx --results-directory "TestResults/${project}" || exit 1
done
```

> 测试工程须**串行**执行：集成测试会为每个测试类创建并在结束时 `DROP DATABASE ... WITH (FORCE)` 临时库，并发运行多个工程会偶发删库失败。测试依赖真实 PostgreSQL 18，不使用 Docker / Testcontainers；pgserve 内存模式重启即清空，适合一次性测试库。

### 前端

```bash
npm ci --prefix src/frontend
npm --prefix src/frontend run typecheck
npm --prefix src/frontend run lint
npm --prefix src/frontend run test
npm --prefix src/frontend run build
```

CI 门禁清单、分支保护建议与更多说明见 [`docs/ci-gates.md`](docs/ci-gates.md)。

## API 概览

所有业务 API 以 `/api/v1` 为前缀，分为管理面（`/management`，使用 Admin Key）与运行时面（`/runtime`，使用主体 Bearer Key）：

| 前缀 | 用途 |
|---|---|
| `/api/v1/management/applications` | 应用查询 |
| `/api/v1/management/definitions` | 定义版本创建、校验、发布 |
| `/api/v1/management/packages` | 定义包导入/发布 |
| `/api/v1/management/operations`、`/beps`、`/workflows` | Operation / BEP / Workflow 定义管理与发布 |
| `/api/v1/management/outbox` | Outbox 查询与手动派发 |
| `/api/v1/management/applications/{applicationCode}/ui-definitions` | UI 页面定义的保存、校验与预览 |
| `/api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records` | 记录 CRUD |
| `/api/v1/runtime/applications/{applicationCode}/relationships/{relationshipCode}/links` | 关系操作 |
| `/api/v1/runtime/applications/{applicationCode}/query` | BQM 查询与聚合 |
| `/api/v1/runtime/applications/{applicationCode}/operations`、`/beps`、`/workflows` | 运行时执行、实例与人工任务 |
| `/api/v1/integration/workflows/instances` | 仅 bootstrap 用途的系统级事件入口 |

错误响应统一为错误信封；鉴权失败、策略未配置、字段受限等场景一律 fail-closed。

## 配置项

`src/backend/Platform.Api/appsettings.json` 中的主要配置：

| 配置键 | 默认值 | 说明 |
|---|---|---|
| `Database:ConnectionStringEnvVar` | `PG_CONNECTION_STRING` | 运行连接串所在环境变量名 |
| `Workflow:Timers:BackgroundEnabled` | `false` | 是否启用 `WorkflowTimerWorker` 后台轮询 |
| `Workflow:Timers:PollIntervalSeconds` | `30` | 定时器轮询间隔（秒） |
| `Operation:Outbox:BackgroundEnabled` | 未设置（关闭） | 设为 `true` 启用 Outbox 后台派发 |

## 工程约束

- **契约唯一**：`definitions/schemas/**` 与已冻结契约版本不得随意变更；核心契约 `additionalProperties: false`。
- **先授权后计算**：`RecordScope` 由服务端编译器注入最外层 `WHERE`，发生在过滤、聚合、排序、分页之前。
- **零任意 SQL**：表别名、字段、操作符、排序方向全部白名单 + 参数化；`Hidden`/`WriteOnly` 永不返回，`Masked` 在投影层脱敏。
- **定义不可变**：已发布/废弃的 Definition、Storage Mapping、BEP/Workflow 定义由数据库触发器拒绝修改或删除。
- **UI 仅数据**：UI Definition / Render Plan 不包含可执行源码；组件仅允许内置白名单，未知/未校验组件 fail-closed 拒绝渲染。
- **警告即错误**：`TreatWarningsAsErrors=true`，任何编译警告都会导致构建失败。
- **集成测试直连 PG 18**：不引入 ORM、Testcontainers 或 Mock 替代数据库集成测试。

## 文档导航

| 文档 | 说明 |
|---|---|
| [`docs/低代码平台总体设计与分系统工程规范/README.md`](docs/低代码平台总体设计与分系统工程规范/README.md) | 00~17 总体设计与各系统规范 |
| [`docs/低代码平台研究文档/README.md`](docs/低代码平台研究文档/README.md) | 研究与背景文档 |
| [`docs/adr/`](docs/adr/) | 架构决策记录（ADR-001~003） |
| [`docs/architecture/component-extension-boundary.md`](docs/architecture/component-extension-boundary.md) | 组件扩展体系边界（v1 冻结） |
| [`docs/contracts/`](docs/contracts/) | 契约修订说明 |
| [`docs/acceptance/`](docs/acceptance/) | 各阶段验收报告 |
| [`docs/ci-gates.md`](docs/ci-gates.md) | CI 门禁与本地等价命令 |
| [`docs/testing/e2e-local.md`](docs/testing/e2e-local.md) | 本地真实浏览器 E2E 运行指南 |
| [`docs/Phase D 详细开发任务计划.md`](docs/Phase%20D%20详细开发任务计划.md) | Phase D 规划稿（**未实施**，待 B/C 整改终审后从 D0 启动） |
| [`docs/LowCodePlatform Phase D 详细开发任务计划.md`](docs/LowCodePlatform%20Phase%20D%20详细开发任务计划.md) | Phase D 多 Agent 任务书规划稿（**未实施**） |
| [`database/migrations/README.md`](database/migrations/README.md) | 数据库迁移清单 |
| [`deployment/development/README.md`](deployment/development/README.md) | 本地开发环境配置 |
| [`definitions/schemas/ui/README.md`](definitions/schemas/ui/README.md) | UI 协议 Schema 说明 |
| [`tasks/README.md`](tasks/README.md) | 多 Agent 任务包调度指南 |
| [`docs/B_C_开发任务分配与验收标准.md`](docs/B_C_开发任务分配与验收标准.md) | B/C 阶段任务分配与验收标准 |

## 已知限制

- 真实浏览器 Playwright E2E 已接入（`e2e/`，真实 Chromium + `Platform.Api` + PostgreSQL 18），作为关键业务 Smoke 切片，不替代后端全量契约/集成测试。
- 集成测试依赖 PostgreSQL 18，无法脱离 PG 运行；需设置 `PG_TEST_CONNECTION_STRING`，否则集成测试会被跳过（CI 中已注入）。
- `verified_package` 组件的真实签名校验、密钥管理与分发通道不在 v1 范围；当前仅支持内置组件白名单。
- CI 工作流 `.github/workflows/ci.yml` 已提交并在 GitHub Actions 实际运行通过；门禁清单与本地等价命令见 `docs/ci-gates.md`。
- Phase D（Business Module Studio）仅有规划稿，尚未实施；启动以 B/C 整改终审通过后的 D0 协议冻结为前置条件。
- 不计多租户；第一阶段为模块化单体部署，尚未拆分为独立 Worker 进程。
