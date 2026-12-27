# 原型 A-2 集成验收报告

- **阶段**：A-2（动态业务数据存储、Storage Mapping 与 CRUD Runtime，DOC-020）
- **契约基线**：`business-data-contract/1.0.0`（上游 A-1：`definition-contract/1.0.0`）
- **运行环境**：Windows 11 / `.NET SDK 11.0.101` / 目标框架 `net10.0` / 本机 PostgreSQL 18（无 Docker）
- **验收日期**：2026-12-27
- **准入结论**：**GO — A-2 全链路验收通过，允许进入下一阶段（A-3 查询/业务操作等）**

---

## 1. 全量构建与测试结果

| 门禁项 | 结果 |
|---|---|
| `dotnet build LowCodePlatform.sln`（`TreatWarningsAsErrors=true`） | **0 警告 / 0 错误**（17 个项目全部通过） |
| 全量 `dotnet test LowCodePlatform.sln --no-build`（直连本机 PG 18） | **900 通过 / 0 失败 / 0 跳过**（64.7 s） |

测试增长轨迹：
- A-1 基线退出：642 通过（`Definition.ContractTests` 19 + `Definition.UnitTests` 558 + `Definition.IntegrationTests` 65）
- A-2 Wave 1（`A2-01`/`A2-02`/`A2-03`）：+103 `BusinessData.UnitTests` + 25 `BusinessData.IntegrationTests`（合计 770）
- A-2 Wave 2（`A2-04`/`A2-05`）：+19 索引编译 PG 集成测试 + 81 Runtime 单测（含 `one_to_one` 限制及复合唯一索引部分 NULL 语义修复后，`BusinessData.UnitTests` 合计 **184**）
- A-2 Wave 3（`A2-06`/`A2-07`）：新增 Runtime HTTP API 集成测试、`SalesDemoEndToEndTests`（5 项）、`BusinessDataSecurityTests`（7 项），全量合计 **900 通过**（其中 `BusinessData.IntegrationTests` 合计 74 项）

---

## 2. 架构与安全审计结果

| 审计项 | 结论 |
|---|---|
| `Platform.Api` 内 Npgsql / 原始 SQL / 仓储直连 | **0 处**（仅引用 `BusinessData.Contracts`、`Application`、`Infrastructure` 用于 DI 装配） |
| `BusinessData.Application` 内 Npgsql / 原始 SQL 引用 | **0 处**（仅抽象注释提及） |
| `BusinessData.Infrastructure` 引用 `Definition.Infrastructure` | **0 处**（严格模块隔离） |
| `src/` 内硬编码数据库密码或 API Key | **0 处** |
| `src/backend/Modules/BusinessData` 使用 `double` / `float` 运算 | **0 处**（金额/数量全程纯字符串规范化与 `decimal`） |
| 注释掉 / 无理由跳过的测试 | **0 处**（仅 `[PostgresFact]` 属性在缺少 `PG_TEST_CONNECTION_STRING` 时的环境守卫） |
| 未授权 NuGet 依赖 | **无新增**（`Platform.Api.csproj` 仅新增 3 个模块 ProjectReference；无 ORM、无 Testcontainers） |
| 一对多与多对多存储边界 | `one_to_one`/`one_to_many`/`many_to_one` 以 `target` 实体的 `target_field_id` 为唯一事实来源不双写；`business.record_relation` 仅存 `many_to_many` |
| `StorageMapping` 不可变保护 | `003_record_relation_and_mapping.sql` 触发器 `trg_storage_mapping_immutable` + 破坏性升级检查 |
| 并发乐观锁与 `If-Match` | `PATCH`/`DELETE` 强制要求 `If-Match`（缺失/非法 `428`），支持 `"1"` / `1` / `W/"1"`；并发更新 1 个 `200`、1 个 `409 RECORD_VERSION_CONFLICT` |
| 审计与身份防伪造 | `created_by`/`modified_by`/`owner_user_id` 一律由服务端 `AdminIdentity.RequireOperatorId(context)` 派生；伪造系统字段返回 `SYSTEM_FIELD_WRITE_FORBIDDEN` |
| 请求体上限与注入防护 | 超 1 MiB 返回 `413 REQUEST_SIZE_EXCEEDED`；SQL 注入字符串原样存储不破表；未知字段返回 `UNKNOWN_FIELD`；跨实体/跨应用读取与引用被拒绝；软删除记录不可再读或被引用；无/错 API Key 返回 `401` |
| 索引编译 DDL 安全 | 仅接受 `StorageMapping.Indexes` 与白名单正则标识符，固定 DDL 模板，失败持久化记录 `failed` + 诊断 |

---

## 3. 交付物清单

- **数据库迁移**：`database/migrations/002_business_record.sql`、`003_record_relation_and_mapping.sql`（幂等）
- **冻结契约与 Schema**：`definitions/schemas/storage/storage-mapping.schema.json`、`BusinessData.Contracts/**`、`BusinessData.Application/Abstractions/BusinessDataAbstractions.cs`
- **核心实现**：
  - `BusinessData.Domain/Storage/` & `BusinessData.Application/Mapping/`（`StorageMappingCompiler` + 兼容性检查）
  - `BusinessData.Domain/{Values,Validation}/` & `BusinessData.Application/Validation/`（16 种字段类型校验 + `Missing`/`Null`/`Value` 三态 Patch + Decimal/Money/Quantity/FileRef）
  - `BusinessData.Infrastructure/{Migrations,Persistence,Repositories}/`（002/003 迁移器、事务管理器、4 个 PG 仓储）
  - `BusinessData.Infrastructure/Indexing/PostgresStorageIndexCompiler.cs`（受控索引编译与 PG `NULLS DISTINCT` 重复检测）
  - `BusinessData.Application/Services/` & `DependencyInjection/`（`BusinessDataRuntime`、`RecordIdentityResolver`、`StorageMappingResolver`、DI 注册）
  - `BusinessData.Infrastructure/DependencyInjection/`（`PostgresDefinitionIdentityLookup` + DI 注册）
  - `Platform.Api/`（`RuntimeRecordEndpoints` 4 端点 + `RuntimeRelationEndpoints` 3 端点 + `ExceptionHandlingMiddleware` 统一 `{ code, message, correlation_id, diagnostics }` + `ApiErrorResponse` + OpenAPI）
- **端到端与安全测试**：
  - `tests/BusinessData.IntegrationTests/Api/`（7 个运行时端点、`If-Match` 428/409、ETag、413、OpenAPI）
  - `tests/BusinessData.IntegrationTests/Acceptance/SalesDemoEndToEndTests.cs`（5 条全链路验收）
  - `tests/BusinessData.IntegrationTests/Security/BusinessDataSecurityTests.cs`（7 条安全回归）
- **任务包归档**：`tasks/completed/A2-01.yaml` ~ `A2-07.yaml`

---

## 4. 审查期间已关闭缺陷

1. **`one_to_one` 聚合数量上限 `<= 1`**：`BusinessDataRuntime.PlanChildrenAsync` 已拒绝 `>1` 条子记录（`422 RELATIONSHIP_CARDINALITY_VIOLATION`），`BusinessDataRuntimeAggregateTests`（14/14）已覆盖验证。
2. **复合唯一索引部分 `NULL` 语义不一致**：`PostgresStorageIndexCompiler.DetectDuplicateValuesAsync` 已改为 `allNonNullPredicate` 对齐 PG 默认 `NULLS DISTINCT`，`ApplyIndexes_CompositeUniqueIndex_PartialNullTuples_MatchPostgresNullsDistinctSemantics`（PG 18）已通过验证。

---

## 5. 已知限制与后续建议

1. **`ValidateReferencesAsync` 事务边界**：`CreateAsync`/`UpdateAsync` 的引用存在性检查位于写事务外部，极端并发删除引用目标时存在理论 TOCTOU；后续在需要强一致时可收进同一事务加行级共享锁。
2. **`lowcode_dev` 运行库尚未初始化**：集成测试均在临时随机库自动建删完成；人工启动 `Platform.Api` 调试前需先创建 `lowcode_dev` 并按顺序执行 `001`、`002`、`003` 迁移。
3. **最小鉴权仍为过渡方案**：`ADMIN_API_KEY` 仅用于原型阶段派生操作人，不含真实用户、部门与 RBAC/ABAC/ReBAC 鉴权。
4. **`PostgresDefinitionIdentityLookup.cs` 目录归属**：目前位于 `BusinessData.Infrastructure/DependencyInjection/`（在 `allowed_paths` 内且功能正确），后续重构时可迁入 `Persistence/`。
5. **待提交 Git 基线**：建议立即执行一次 git 提交锁定 A-2 完整产出（含本次 `.gitignore` 忽略 `**/Properties/launchSettings.json` 的改动）。
