# LowCodePlatform

协议优先的低代码企业应用平台。以 **Definition（业务定义）** 为事实来源，由后端提供定义管理、动态业务数据存储、授权、查询（BQM）、业务执行（Operation / BEP）与 Workflow Runtime；前端提供 Vue 3 UI Runtime 和可视化设计器。

第一阶段采用**模块化单体 + Worker**（ADR-001）。模块通过正式契约隔离，禁止跨模块访问对方私有表或私有实现。

> **项目状态（2027-01-02）：Phase D 的 R2 正在开发，尚未完成；Phase E 已确认产品范围，尚未进入正式实施。** 本 README 的阶段状态以仓库中的 R2 总控台账、Phase D/E 执行计划和 GitHub Actions 实际结果为准。

## 当前开发进度

### 阶段总览

| 阶段 | 范围 | 当前状态 | 说明 |
|---|---|---|---|
| A-1 | Definition 定义契约与定义仓库 | 已完成（历史验收） | 定义、版本、Schema 校验与发布基础 |
| A-2 | BusinessData 动态数据存储 | 已完成（历史验收） | JSONB、Storage Mapping、CRUD Runtime |
| A-3 | Authorization / BQM | 已完成（历史验收，持续整改） | 授权、查询校验/编译/执行；后续整改持续加固 |
| B | Operation / BEP / Workflow Runtime | 已完成（历史验收，R2 持续扩展） | 业务执行、幂等、审计、Outbox 与流程运行时 |
| C | Vue 3 UI Runtime / Designer 基础 | 已完成（历史验收，R2 持续扩展） | UI 定义、RenderPlan、设计器与运行时基础 |
| BC-FIX / PCR | B/C 安全与架构整改 | 已完成对应整改批次 | 具体验收边界见各整改报告；不代表 R2 新增功能已验收 |
| D0 | Phase D 重建、架构与协议准备 | 已批准 | D0 文档、D-ADR-001～007、协议变更及执行边界已建立 |
| R1 | 冻结协议与兼容性门禁 | 已通过（含批准限制） | Batch A 34 项冻结；Batch B 17 项提案；Batch C 3 项延期 |
| R2 | Batch A 生产能力实现 | **进行中 / NOT_READY** | R2-0～R2-4 有部分实现；R2-5 尚未开始 |
| R3 / R4 | 后续协议批次与 Phase D 最终验收 | 未开始 | 必须满足各自 Gate 条件 |
| E | 平台产品化 | 产品范围已确认，未正式实施 | 依赖 Phase D 核心能力和验收 |

### R2 工作包状态（当前权威台账）

| 工作包 | 状态 | 已有实现 | 主要未完成项 |
|---|---|---|---|
| R2-0 基线 | IMPLEMENTED / NOT_VERIFIED | 旧 records/relations 写入口固定拒绝；Operation 与 BusinessData 事务写端口 | 全量构建、真实 PG、HTTP 负向及事务回归集中验收 |
| R2-1 表达式内核 | PARTIAL | 独立 Contracts / Engine；V1 迁移；V2 AST、Registry、类型、依赖与预算能力的实现增量 | A3 依赖闭包授权接线、Definition 发布快照、BQM display 消费、typed Result 完整兼容与验证 |
| R2-2 Operation | PARTIAL / NOT_VERIFIED | CRUD、主从创建；child_update / child_delete 首切片；Workflow Action 受理/consumer；Business Action、operation_sequence 执行与补偿链源码 | 新增代码编译与单测、真实 PG consumer/补偿/聚合写入验收；BEP 终态投影及授权/审计残项 |
| R2-3 BusinessModule | PARTIAL / NOT_VERIFIED | A3 保护的 Draft 保存、校验、编译预览；canonical hash；发布/激活存储与读取基础 | 精确引用解析、发布 API/job 编排、完整生命周期审计及端到端验证 |
| R2-4 UI Runtime | PARTIAL / NOT_VERIFIED | 统一 RenderPlan 生产渲染链、组件 Registry、list/create-form adapter、条件和 display_rules 部分能力 | ConditionRef provider、Query 版本解析、detail/form locator、字段权限投影及浏览器 E2E |
| R2-5 集中验收 | NOT_STARTED | 验收范围已定义 | 后端、真实 PostgreSQL、HTTP、前端、Playwright、CI 和安全复核 |

**状态定义：** 源码或测试源码存在不等于功能完成；测试通过不等于真实 PostgreSQL/API/E2E 验收通过。R2 只有在 R2-5 的集中验收证据满足要求后，才能关闭。

R2 开发遵循项目负责人已批准的 Batch A 范围。Batch B/C 未批准的协议不得自行扩展；未实现的语义必须 fail-closed，不得用推测实现替代协议。

详细状态和逐项证据：
- [R2 总控状态表](docs/phase-d-rebuild/remaining/r2/R2-MASTER-STATUS.md)
- [R2 实施计划](docs/phase-d-rebuild/remaining/r2/R2-IMPLEMENTATION-PLAN.md)
- [R2 协议门禁](docs/phase-d-rebuild/remaining/r2/R2-PROTOCOL-GATE.md)
- [R2 协议决策提案](docs/phase-d-rebuild/remaining/r2/R2-PROTOCOL-DECISION-PROPOSALS.md)
- [Phase D 重建文档索引](docs/phase-d-rebuild/README.md)
- [Phase D/E 统一执行计划](docs/phase-d-rebuild/DE-EXECUTION-PLAN.md)

### Phase E 产品化范围

Phase E 的产品范围已确认，但**目前不能视为已经开发或验收**。首个端到端产品示例为 CRM，范围包括：

- E0：应用生命周期、应用中心、安装与升级基础；
- E1：组织、用户、部门、角色和应用权限管理；
- E2：工作流设计器与审批产品界面；
- E3：工作台、待办、消息和通知；
- E4：AI 自然语言应用助手；
- E5：导航、仪表盘和报表；
- E6：可安装的 CRM 示例应用；
- E7：部署、升级、备份恢复和运维。

E 阶段不得另建数据、查询、授权、写入、Workflow 或 UI Runtime 体系；必须调用 D 阶段冻结的正式接口。完整范围与验收标准见 [Phase E 产品化任务书](docs/phase-e/README.md)。

## 架构概览

```mermaid
flowchart LR
    FE["Vue 3 前端<br/>Designer / UI Runtime"] --> API["Platform.Api<br/>Minimal API"]
    API --> DEF[Definition]
    API --> BD[BusinessData]
    API --> AUTH[Authorization]
    API --> QRY[Query / BQM]
    API --> OP[Operation / BEP]
    API --> WF[Workflow]
    DEF --> PG[(PostgreSQL)]
    BD --> PG
    AUTH --> PG
    QRY --> PG
    OP --> PG
    WF --> PG
```

核心模块：

| 模块 | 目录 | 职责 |
|---|---|---|
| Definition | `src/backend/Modules/Definition` | 应用/实体/字段/关系定义、版本管理、Schema 校验、定义包 |
| BusinessData | `src/backend/Modules/BusinessData` | JSONB 业务记录、Storage Mapping、关系与 CRUD Runtime |
| Authorization | `src/backend/Modules/Authorization` | 主体/部门/角色、记录范围、字段用途策略 |
| Query | `src/backend/Modules/Query` | BQM 查询校验、编译、执行与授权约束 |
| Operation | `src/backend/Modules/Operation` | 业务写入、BEP 执行、幂等、审计、Outbox |
| Workflow | `src/backend/Modules/Workflow` | 流程定义/实例、人工任务、事件、定时器与恢复 |

模块内部按 `Contracts → Domain → Application → Infrastructure` 分层。模块间通过正式接口/端口协作，不得访问其他模块私有表或私有代码。

## 技术栈

| 层 | 技术 |
|---|---|
| 后端 | ASP.NET Core Minimal API，.NET 10，Npgsql 显式参数化 SQL |
| 数据库 | PostgreSQL 16+（CI 使用 PostgreSQL 18） |
| 前端 | Vue 3、TypeScript、Vite、Vitest、ESLint |
| 工程 | .NET SDK 11.0.101（global.json）、Node.js 22、GitHub Actions |

## 目录结构

```text
LowCodePlatform/
├── src/backend/              # API、平台层与各业务模块
├── src/frontend/             # Vue 3 UI Runtime、Designer
├── database/migrations/      # 数据库迁移
├── definitions/              # JSON Schema、定义样例与演示应用
├── deployment/development/   # 本地开发环境
├── scripts/                  # 数据库与工程辅助脚本
├── tests/                    # 后端单元、契约、集成测试
├── e2e/                      # Playwright 真实浏览器 E2E
├── docs/                     # 架构、协议、Gate、验收与阶段计划
└── tasks/                    # Agent 任务包
```

## 快速开始

### 环境要求

- .NET SDK 11.0.101（按 `global.json`）
- Node.js 22 + npm
- PostgreSQL 16+（建议 18）
- PowerShell（数据库初始化脚本）

### 配置环境变量

参考 `deployment/development/.env.example`。不要提交真实密码或密钥。

```powershell
$env:PG_CONNECTION_STRING = "Host=localhost;Port=5432;Database=lowcode_dev;Username=postgres;Password=CHANGE_ME"
$env:PG_TEST_CONNECTION_STRING = "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=CHANGE_ME"
$env:ADMIN_API_KEY = "CHANGE_ME_AT_LEAST_32_RANDOM_CHARS"
$env:QUERY_CURSOR_SIGNING_KEY = "CHANGE_ME_AT_LEAST_32_BYTES_RANDOM_SECRET"
```

### 初始化数据库

```powershell
./scripts/init-dev-db.ps1 -SeedDemoAuth
```

该脚本目前负责 001～005 迁移；后续迁移请按 [数据库迁移说明](database/migrations/README.md) 的顺序执行。

### 启动服务

```bash
dotnet build LowCodePlatform.sln --no-incremental -v q
dotnet run --project src/backend/Platform.Api
npm ci --prefix src/frontend
npm run dev --prefix src/frontend
```

后端默认开发地址为 `http://localhost:63352`，健康检查：`/health`。前端 API 基地址可通过 `VITE_API_BASE_URL` 指定。

## 测试与 CI

### 本地验证命令

后端构建：

```bash
dotnet build LowCodePlatform.sln --no-incremental -v q
```

后端测试（需要真实 PostgreSQL；各集成测试工程会创建/删除临时数据库，按项目当前 CI 设计分别隔离运行）：

```bash
export PG_TEST_CONNECTION_STRING="Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres"
for csproj in tests/*/*.csproj; do
  dotnet test "$csproj" --logger trx || exit 1
done
```

前端：

```bash
npm ci --prefix src/frontend
npm --prefix src/frontend run typecheck
npm --prefix src/frontend run lint
npm --prefix src/frontend run test
npm --prefix src/frontend run build
```

真实浏览器 E2E 使用 Playwright Chromium、Platform.Api 和 PostgreSQL，具体运行方式见 [E2E 本地指南](docs/testing/e2e-local.md)。

### 最近一次 CI 实际结果

- 检查时间：2027-01-02（UTC）。
- 检查提交：`79557e039bdbbd8e633ee28b0fc792deaa259787`。
- GitHub Actions：<badge color="success">全部通过</badge>；11 个 Job（前端、后端构建/单测、6 组真实 PostgreSQL 集成、Playwright E2E、merge gate）均成功。
- [查看该次 CI 运行及各 Job 日志](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/53284673474)。
- 日志实测：后端单元/契约测试 2,043 项通过；真实 PostgreSQL 集成测试 532 项通过；前端 40 个测试文件、389 项通过；Chromium E2E 5/5 通过；后端构建、前端 typecheck/lint/build 均成功。
- 该结果证明提交 `79557e0` 对应代码通过了当前 CI 覆盖的回归，但**不代表 R2-1～R2-4 的所有协议能力均已实现，也不等于 R2-5 最终验收已关闭**。当前 R2 仍为进行中，缺失的精确版本解析、计算快照消费和完整 UI 绑定能力仍需继续实现。

CI 工作流：[`.github/workflows/ci.yml`](.github/workflows/ci.yml)。门禁设计说明：[docs/ci-gates.md](docs/ci-gates.md)。

## 工程与安全约束

- **契约优先**：冻结契约不可由单个模块擅自修改；协议变更必须走决策与兼容性门禁。
- **单一事实来源**：Definition 是业务结构与规则的权威定义。
- **统一写入**：业务写操作经 Operation；禁止恢复旧 records/relations 旁路写入口。
- **统一查询**：业务数据读取经 BQM，服务端先授权再过滤、聚合、排序和分页。
- **服务端授权**：A3 是唯一授权权威；UI 隐藏按钮不构成安全控制。
- **Fail-closed**：未知能力、未批准协议、无权限或不完整版本依赖必须明确拒绝。
- **定义不可变**：已发布定义按版本快照管理，不允许原地修改。
- **UI 仅声明式**：UI Definition / RenderPlan 不包含任意可执行源码。
- **警告即错误**：后端启用 `TreatWarningsAsErrors=true`。
- **真实集成测试**：关键数据库集成使用真实 PostgreSQL，不以 Mock 代替。

## 文档导航

| 文档 | 说明 |
|---|---|
| [Phase D 重建索引](docs/phase-d-rebuild/README.md) | D0、架构决策、协议整改与当前执行入口 |
| [Phase D/E 统一执行计划](docs/phase-d-rebuild/DE-EXECUTION-PLAN.md) | 阶段依赖、Gate 和开发规则 |
| [R2 总控状态表](docs/phase-d-rebuild/remaining/r2/R2-MASTER-STATUS.md) | R2 唯一进度台账 |
| [R2 实施计划](docs/phase-d-rebuild/remaining/r2/R2-IMPLEMENTATION-PLAN.md) | R2 工作包、任务与实施证据 |
| [R2 协议门禁](docs/phase-d-rebuild/remaining/r2/R2-PROTOCOL-GATE.md) | 协议阻塞与门禁状态 |
| [Phase E 产品化任务书](docs/phase-e/README.md) | E0～E7 产品范围和验收标准 |
| [ADR](docs/adr/) | 平台基础架构决策 |
| [数据库迁移说明](database/migrations/README.md) | 迁移顺序与约束 |
| [本地开发环境](deployment/development/README.md) | 环境配置 |
| [CI 门禁说明](docs/ci-gates.md) | CI 工作流与本地验证 |
| [E2E 本地指南](docs/testing/e2e-local.md) | Playwright 真实浏览器测试 |

## 当前明确限制

- R2 未通过 R2-5 前，不得宣称 Phase D 已交付。
- Phase E 虽已确认产品范围，但依赖 D 阶段接口和运行能力，尚未完成产品化验收。
- 集成测试依赖 PostgreSQL；缺少 `PG_TEST_CONNECTION_STRING` 时，部分测试可能跳过，因此必须检查 CI 环境变量和测试报告。
- `verified_package` 的真实签名验证、密钥管理与分发通道不在当前 v1 范围；组件扩展受内置白名单和既定边界约束。
- 当前部署形态为模块化单体 + Worker；不代表各模块已经拆分为独立服务或独立进程。
