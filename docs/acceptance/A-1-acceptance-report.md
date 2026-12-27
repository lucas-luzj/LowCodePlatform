# 原型 A-1 集成验收报告

- **阶段**：A-1（定义契约与定义仓库，DOC-018）
- **契约基线**：`definition-contract/1.0.0`（JSON Schema Draft 2020-12）
- **运行环境**：Windows 11 / `.NET SDK 11.0.101` / 目标框架 `net10.0` / 本机 PostgreSQL 18（无 Docker）
- **验收日期**：2026-12-27
- **准入结论**：**GO — 允许启动 A-2（DOC-020：动态业务数据存储、Storage Mapping 与 CRUD Runtime）**

---

## 1. 全量构建与测试结果

| 门禁项 | 结果 |
|---|---|
| `dotnet build LowCodePlatform.sln`（`TreatWarningsAsErrors=true`） | **0 警告 / 0 错误**（11 个项目全部通过） |
| 全量 `dotnet test LowCodePlatform.sln --no-build`（直连本机 PG 18） | **642 通过 / 0 失败 / 0 跳过**（25.3 s） |

测试增长轨迹：
- Phase 0 骨架：5 通过（ContractTests）
- Wave 1（A04/A05/A06/A09）：559 通过（Unit 512 + Contract 19 + Integration 28）
- Wave 2（A07）：+42 语义校验单测
- Wave 3（A08 + A10）：+28 API 与整包导入集成测试（629 通过）
- Wave 4（A11）：+13 边界回归测试（**642 通过**）

---

## 2. 架构与安全审计结果

| 审计项 | 结论 |
|---|---|
| `Platform.Api` 内 Npgsql / 原始 SQL 引用 | **0 处** |
| `src/` 内硬编码数据库密码或 API Key | **0 处** |
| 注释掉 / 无理由跳过的测试 | **0 处**（仅 `PG_TEST_CONNECTION_STRING` 未设时跳过守卫） |
| 未授权 NuGet 依赖 | **无新增**（仅 Wave 1 追认 `A04` 在 `Definition.Application.csproj` 新增微软官方抽象包 `Microsoft.Extensions.DependencyInjection.Abstractions 10.0.1`；无 ORM、无 Testcontainers） |
| 已发布/已废弃定义版本不可变 | 代码状态机校验 + PostgreSQL 触发器 `trg_definition_version_immutable` 双重保障，经真库验证 |
| 并发版本创建保护 | `SELECT ... FOR UPDATE OF d` + `COALESCE(MAX(version), 0)` 权威版本校验，缺 `If-Match` 返回 `428`，版本落后/并发冲突返回 `409` |
| 审计字段防伪造 | `created_by` / `modified_by` 一律由服务端 `AdminIdentity.RequireOperatorId(context)` 派生 |
| 整包导入原子性 | 全量 Schema + 语义校验通过前不开写事务；任意校验错误返回 `422`，任意数据库错误单事务回滚零残留 |
| 跨模块边界 | 未提前塞入 A-2/A-3/B/C 功能（无业务数据 CRUD、无表达式执行、无审批流程、无 UI） |

---

## 3. 交付物清单

- **工程骨架**：`LowCodePlatform.sln`、`global.json`、`Directory.Build.props`、`.editorconfig`、`.gitignore`、`deployment/development/.env.example`
- **数据库迁移**：`database/migrations/001_definition_schema.sql`（幂等可重复执行）
- **冻结契约**：`definitions/schemas/**`（5 个 Draft 2020-12 Schema）+ `Definition.Contracts/**`
- **核心实现**：
  - `Definition.Application/Schema/`（离线 JSON Schema 校验器）
  - `Definition.Domain/FieldTypes/`（16 种字段类型注册表：13 实现 + 3 仅定义占位）
  - `Definition.Infrastructure/`（Canonical SHA-256 Hasher + Npgsql Repository + MigrationRunner）
  - `Definition.Application/Validation/`（6 个独立可组合校验器 + Pipeline，覆盖 `SV-001`~`SV-015`）
  - `Definition.Application/Import/`（`DefinitionPackageImporter` 整包原子导入）
  - `Platform.Api/`（`/health`、`/openapi/v1.json`、11 个管理 API、整包导入 API、最小写鉴权、统一异常中间件）
- **样例定义包**：`definitions/applications/sales-demo/`（1 应用 + 4 实体 + 3 关系，共 8 个完整合法 JSON）
- **文档与治理**：`docs/adr/ADR-001..003.md`、`tasks/completed/A04..A12.yaml`

---

## 4. 已知限制与进入 A-2 前须知

1. **关系方向约定**：`RelationshipValidator` 对 `one_to_one`/`one_to_many`/`many_to_one` 统一约定 `target` 持有指向 `source` 的 `target_field_id`。A-2 Storage Mapping Compiler 必须沿用该方向。
2. **最小写鉴权仅为 A-1 过渡方案**：当前基于 `ADMIN_API_KEY` 常量比较（fail-closed）派生操作者 UUID，不包含用户/多部门/RBAC/ABAC/ReBAC。
3. **`lowcode_dev` 运行库尚未初始化**：集成测试均在临时随机库自动建删完成；人工启动 `Platform.Api` 调试前需先创建 `lowcode_dev` 并执行 `001_definition_schema.sql`。
4. **Git 尚未提交**：当前工作区全部产出仍为 untracked 文件，建议立刻创建基线提交 `feat(a1): complete definition repository prototype (A-1)` 后再开启 A-2，便于后续精确 diff 审查。
5. **待验证项（非阻塞）**：`one_to_many` 之外的 `many_to_many` 多对多真实记录读写将在 A-2 验证。
