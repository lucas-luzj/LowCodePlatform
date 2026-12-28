# 多 Agent 任务包调度指南（当前阶段：B / C）

## 阶段状态
- **A-1（定义契约与定义仓库，DOC-018）**：已通过终审并归档至 `tasks/completed/A04..A12*.yaml`（642/642 通过，报告见 `docs/acceptance/A-1-acceptance-report.md`）。
- **A-2（动态业务数据存储、Storage Mapping 与 CRUD Runtime，DOC-020）**：已通过终审、提交基线 `f4c63ba` 并归档至 `tasks/completed/A2-01..A2-07.yaml`（900/900 通过，报告见 `docs/acceptance/A-2-acceptance-report.md`）。
- **A-3（授权、BQM 查询校验/编译/执行与三角色安全验收，DOC-019）**：已通过终审、提交基线 `86eb7de` 并归档至 `tasks/completed/A3-01..A3-07.yaml`（**1282/1282 通过**，报告见 `docs/acceptance/A-3-acceptance-report.md`）。
- **A-3 Phase 0 基线（已冻结并编译通过，0 Warning / 0 Error，28 个工程）**：
  - 新模块骨架：`Modules/Authorization/`（4 工程）+ `Modules/Query/`（4 工程）+ 3 个测试工程已加入 `LowCodePlatform.sln`
  - 数据库迁移：`database/migrations/004_authorization_schema.sql`（幂等、`auth.principal` 仅存 API Key SHA-256 哈希）
  - BQM Schema：`definitions/schemas/query/bqm-query.schema.json`（Draft 2020-12，`additionalProperties: false`）
  - 冻结契约：`authorization-contract/1.0.0`、`bqm-query-contract/1.0.0`
- **当前基线契约版本**：`definition-contract/1.0.0` / `business-data-contract/1.0.0` / `authorization-contract/1.0.0` / `bqm-query-contract/1.0.0`


## B / C 阶段调度（FORM9-ROADMAP-BC-001）

- 基线提交：`8e926a7`（含审查修复 `a13859b` 与 B/C 任务规范文档）。
- Phase 0 脚手架：新增 `Modules/Operation/*`、`Modules/Workflow/*` 共 8 个工程与 4 个测试工程；新增 `database/migrations/006_operation_workflow_runtime.sql`、`007_ui_definition.sql`；任务包位于 `tasks/B/*.yaml`、`tasks/C/*.yaml`。
- 调度原则：主控负责契约冻结、DI/Program.cs 集成、验收、提交推送；子 Agent 只改各自 `scope.allowed_paths`，不得触碰冻结的 A1/A2/A3 文件与 `006/007` 迁移。
- 提交纪律：每个任务包独立验收后单独 `git commit && git push`，禁止多个任务混合提交。


## B / C 阶段完成状态（已推送 master）

- **Phase B（Operation / BEP / Workflow）已完成**：
  - B0 `5ee5fd3`（契约/Schema/规则 AST/状态机/图校验，Operation.UnitTests 171 + Workflow.UnitTests 78）
  - B1 `17b086c`（Operation Runtime：幂等/审计/Outbox/HTTP API，PG 集成测试 20）
  - B2 `976c2ce`（规则补强/审计查询脱敏/Outbox Dispatcher 可靠性，Operation.UnitTests 288 + 集成 40）
  - B3 `37e50ff`（BEP 执行图/Parallel/Join/检查点恢复，集成 55）
  - B4 `ba28b36`（Workflow/HumanTask/Timer/EventWait/授权/ManualRecovery，Workflow.UnitTests 83 + 集成 15）
  - B5 `7e05ba7`（销售订单贯穿 E2E + `docs/acceptance/B-acceptance-report.md`，全量后端 1761 通过）
- **Phase C（Vue3 UI Runtime / Designer）已完成**：
  - C0 `33363ba`（UI 协议 Schema + Vue3/TS 工程基线，前端 64 测试）
  - C1 `9bb6b50`（RenderPlanRenderer/Registry/L1/L2 组件）
  - C2 `200c634`（BQM Adapter/List/Form/Detail）
  - C3 `f4b96ad`（Interaction Runtime + Operation API Adapter）
  - C4 `d75e978`（Designer 工作台/命令/Undo-Redo/校验/预览）
  - C5 `5908e9a`（响应式/主题 tokens/质量检查）
  - C6 `5d828c1`（UI Definition 持久化/校验/预览 API + 前端客户端，Ui.IntegrationTests 14）
  - C7 `cb203cf` + `1a5d655`（设计器/运行时路由、RuntimePageHost、审批任务入口、数据绑定桥接、`docs/acceptance/C-acceptance-report.md`，前端 35 文件 326 测试）
- 其他：`02c62df` WorkflowException 统一错误信封；`a13859b` 审查报告 F9-REV-001~005 修复；`86e9594` Phase 0 脚手架（含迁移 006/007）。
- 最终验证：后端 clean build 0/0，全量 `dotnet test LowCodePlatform.sln --no-build`（PG 18）**1761 通过 / 0 失败 / 0 跳过**；前端 `typecheck/lint/test/build` 全通过（**326 测试**）；`lowcode_test_%` 残留 **0**。

## A-3 关键架构红线（防走偏）
1. **先授权后计算**：`RecordScope` 必须由服务端编译器注入最外层 `WHERE`（关联投影注入 `ON`），发生在过滤、聚合、排序、分页之前；严禁先查全量再内存过滤。
2. **防一对多放大**：`mode == "project"` 禁止用于 `one_to_many` / `many_to_many`，必须用 `mode == "exists"`。
3. **多币种不混算**：`money` 字段做 `sum`/`avg` 必须按币种拆分或锁定单一币种，否则拒绝 `422 QUERY_CURRENCY_MIXING_FORBIDDEN`。
4. **零任意 SQL**：表别名固定 `r0`/`r1`...，字段、操作符、排序方向全部白名单 + 参数化；明确严格 SQL 三值 `NULL` 语义；`Hidden`/`WriteOnly` 永不返回，`Masked` 在结果投影层脱敏。
5. **模块隔离**：`Authorization.Infrastructure` 与 `Query.Infrastructure` 互不引用，且均不引用 `Definition.Infrastructure` / `BusinessData.Infrastructure`；`Platform.Api` 不引用 `Npgsql`。

## A-3 执行波次（严格按依赖启动，同波次可完全并行）

| 波次 | 并行任务 | 覆盖 DOC-019 | 说明 |
|---|---|---|---|
| Wave 1 | `A3-01`, `A3-02`, `A3-03` | `A3-01`~`A3-03`, `A3-06`, `A3-08`, `A3-10` | 目录严格互不重叠，可同时开 3 个会话并行执行 |
| Wave 2 | `A3-04`, `A3-05` | `A3-04`, `A3-05`, `A3-07`, `A3-09` | `A3-04` Q1/Q2 参数化 SQL Compiler；`A3-05` Q3 聚合编译器 |
| Wave 3 | `A3-06` → `A3-07` | `A3-08`, `A3-11`, `A3-12` | 串行：`A3-06` 接入 `Platform.Api`；`A3-07` 三角色安全验收 |
| Wave 4 | `A3-08`（主控） | 验收终审 | 审查全部 diff、安全审计、PG 18 全量测试并出报告 |

## 派发给子 Agent（DeepSeek v4.1 Flash）的固定 Prompt 模板

复制以下内容给子 Agent，并替换 `<TASK_FILE>`：

```text
你是低代码平台 A-3 阶段的受约束开发 Agent。
请严格按任务包 `<TASK_FILE>` 执行：
1. 先阅读任务包里的 `read_first` 文件，不要扫描无关文档。
2. 只允许修改 `scope.allowed_paths` 列出的路径，严禁触碰 `scope.forbidden_changes`。
3. 严禁修改已冻结的 JSON Schema、数据库迁移 001/002/003/004、A-1 `Definition` 模块、A-2 `BusinessData` 模块、`Authorization.Contracts/**`、`AuthorizationAbstractions.cs`、`Query.Contracts/**` 或 `QueryAbstractions.cs`。
4. 禁止提前实现 B/C 功能（无审批、无状态机、无 Operation Runtime、无 UI）。
5. 完成后必须运行 `verification_commands` 中的命令并贴出真实结果。
6. 按 `tasks/change-manifest-template.md` 输出 Change Manifest。
```

## 监督与打回红线
- 越界修改 `forbidden_changes` → 直接打回。
- 引入 ORM（EF Core/Dapper）、Testcontainers 或擅自新增 NuGet 包 → 直接打回。
- 使用 `double` 处理金额/数量、跳过/注释测试、硬编码数据库密码/明文 API Key → 直接打回。
- 拼接任意 SQL / 表名 / 未校验 JSON 路径 → 直接打回。
- `TreatWarningsAsErrors=true` 下存在任何编译警告或错误 → 直接打回。
- 本机没有 Docker，集成测试**统一直连本机 PostgreSQL 18**，读取环境变量 `PG_TEST_CONNECTION_STRING`（每个测试类创建独立临时库并在结束时删除）。
