# 原型 A-3 集成验收报告

- **阶段**：A-3（授权、BQM 查询校验/编译/执行与三角色安全验收，DOC-019）
- **契约基线**：`authorization-contract/1.0.0`、`bqm-query-contract/1.0.0`（上游 A-2：`business-data-contract/1.0.0`，A-1：`definition-contract/1.0.0`）
- **运行环境**：Windows 11 / `.NET SDK 11.0.101` / 目标框架 `net10.0` / 本机 PostgreSQL 18（无 Docker）
- **验收日期**：2026-12-27
- **准入结论**：**GO — A-3 全链路验收通过，允许进入下一阶段（B / C）**

---

## 1. 全量构建与测试结果

| 门禁项 | 结果 |
|---|---|
| `dotnet build LowCodePlatform.sln --no-incremental`（`TreatWarningsAsErrors=true`） | **0 警告 / 0 错误**（28 个工程全部通过） |
| 全量 `dotnet test LowCodePlatform.sln --no-build`（直连本机 PG 18） | **1282 通过 / 0 失败 / 0 跳过** |
| 测试临时库清理（`pg_database WHERE datname LIKE 'lowcode_test_%'`） | **0 残留** |

分项目明细：

| 测试工程 | 通过数 |
|---|---|
| `Definition.ContractTests` | 19 |
| `Definition.UnitTests` | 558 |
| `Definition.IntegrationTests`（PG 18） | 65 |
| `BusinessData.UnitTests` | 185 |
| `BusinessData.IntegrationTests`（PG 18） | 73 |
| `Authorization.UnitTests` | 121 |
| `Query.UnitTests` | 215 |
| `Query.IntegrationTests`（PG 18） | 46 |
| **合计** | **1282** |

测试增长轨迹：
- A-2 基线退出：900 通过（Definition 642 + BusinessData 258）
- A-3 Wave 1（`A3-01`/`A3-02`/`A3-03`）：+121 `Authorization.UnitTests`、+122 `Query.UnitTests`、+15 `Query.IntegrationTests`（PG），合计 1158
- A-3 Wave 2（`A3-04`/`A3-05`）：+51 Q1/Q2 编译单测、+42 Q3 聚合编译单测，`Query.UnitTests` 合计 215，全量 1251
- A-3 Wave 3（`A3-06`/`A3-07`）：+14 查询 HTTP/执行器集成测试、+17 三角色验收与安全测试，`Query.IntegrationTests` 合计 46，全量 **1282**

---

## 2. 架构与安全审计结果

| 审计项 | 结论 |
|---|---|
| `Platform.Api` 内 Npgsql / 原始 SQL / 仓储直连 | **0 处**（端点只经 `IBusinessDataRuntime` / `IQueryRuntime`；查询执行仅在 `Query.Infrastructure`） |
| `Authorization.Application` / `Query.Application` 内 Npgsql / SQL 客户端引用 | **0 处** |
| `Authorization.Infrastructure` / `Query.Infrastructure` 引用 `Definition.Infrastructure` / `BusinessData.Infrastructure` | **0 处**（严格模块隔离） |
| 新增 NuGet 依赖 / ORM / Testcontainers | **无**（仅 `Platform.Api.csproj` 新增 6 个 Authorization/Query 模块 ProjectReference；A-3 模块 csproj 零改动） |
| 硬编码数据库密码 / 明文 API Key | **0 处**（`auth.principal.api_key_hash` 仅存 64 位小写 SHA-256 hex，DDL 有 `^[0-9a-f]{64}$` 约束；admin key 仅走配置/环境变量；测试中 `Password=unused` 为 A-1/A-2 既有占位串，非真实凭据） |
| 跳过 / 注释测试 | **0 处**（仅 `[PostgresFact]` 在未设置 `PG_TEST_CONNECTION_STRING` 时的环境守卫，本次全量 0 跳过） |
| 冻结基线零改动 | 自 Phase 0 基线 `00ed8ea` 起，`definitions/**`、`database/migrations/**`、`Modules/Definition/**`、`Modules/BusinessData/**`、`Authorization.Contracts/**`、`AuthorizationAbstractions.cs`、`Query.Contracts/**`、`QueryAbstractions.cs` 均 **0 改动** |
| 先授权后计算 | `RecordScope` 由服务端编译为参数化布尔表达式，固定注入最外层 `WHERE`（`application_id`/`entity_id`/`deleted_at IS NULL` + Scope）且先于 filter/group/aggregate；`project` 关联的目标 Scope 写入 `LEFT JOIN ... ON`，`exists` 写入 `EXISTS (...)`；验收用例证明 A 看不到 B 的订单且 `total_count`、聚合结果均不包含 B |
| 防一对多放大 | `project` 仅允许 to-one 方向，`one_to_many` / `many_to_many` / 反向 `many_to_one` 一律要求 `exists`，否则 `422 QUERY_FANOUT_RISK` |
| 多币种不混算 | `money` 的 `sum`/`avg` 必须锁定单一币种或按币种维度分组，否则 `422 QUERY_CURRENCY_MIXING_FORBIDDEN`；聚合编译器在未锁单币种时自动追加 `(data -> 'field' ->> 'currency')` 维度，永不直接相加不同币种 |
| SQL 注入与标识符白名单 | 全部值参数化（Guid/数组/文本/数值/分页）；字段标识符二次 `^[a-z][a-z0-9_]{0,149}$`、别名 `^[a-z][a-z0-9_]{0,63}$`、固定表别名 `r0/r1/r2...`；`LIKE`/`ILIKE` 转义 `\ % _` 并带 `ESCAPE '\'`；严格 SQL 三值 `NULL` 语义（`NULL` 不匹配 `eq`/`ne`/`in`/`not_in`，仅 `is_null`/`is_not_null` 匹配） |
| 认证兼容与多用户主体 | 保留 `Admin:ApiKey`/`ADMIN_API_KEY` 既有路径且完全不访问 `auth.*`（A-1/A-2 既有 900 测试零回归）；非 admin 凭据按 SHA-256 查 `IPrincipalDirectory`，查表失败只告警并 401，绝不放行；`PrincipalContext` 只从服务端 `HttpContext.Items` 读取，不信任客户端 `user_id`/`department_id`/`role` 头或 body |
| 字段权限执行 | 显式请求 `Hidden`/`WriteOnly` 字段用于投影/过滤/排序/分组/聚合返回 `403 QUERY_FIELD_FORBIDDEN`；结果投影对主实体与关联实体同时剔除 `Hidden`/`WriteOnly` 并用 `IFieldMasker` 脱敏 `Masked` 字段（`phone`/`email`/`default`/`full`，异常与日志不泄露原值） |
| 请求体上限 / 超时 / 行数 | 运行时写接口 1 MiB、查询接口 256 KiB 均在 JSON 解析前用 Content-Length 预检 + 有界流拦截，超出 `413`；`PostgresQueryExecutor` 强制 `CommandTimeout = TimeoutSeconds`，PG `57014`/超时映射 `504 QUERY_TIMEOUT`；列表与聚合读取上限 `MaxResultRows = 1000` |
| 错误响应兼容 | `ExceptionHandlingMiddleware` 统一捕获 `BusinessDataException` / `DefinitionDomainException` / `AuthorizationException` / `QueryException`，输出 `{ code, message, correlation_id, diagnostics }`（无诊断时保持既有 A-1/A-2 响应形状） |
| DI 生命周期 | `Program.cs` 将 `IAuthorizationPdp` 由 Singleton 调整为 Scoped 以匹配 Scoped 的 `IAuthorizationPolicyStore`，通过 Development 作用域校验；`IFieldMasker` 保持 Singleton |

说明：`Query.Infrastructure/Persistence/PostgresQueryExecutor.cs` 的 `ToJsonElement` 保留了 `double`/`float` 的防御性标量转换分支（仅当 PostgreSQL 返回 `float8` 时触发）。A-3 编译器对 `money`/`quantity`/`decimal`/`integer` 一律生成 `::numeric` 表达式，Npgsql 映射为 `decimal`，不会走该分支；金额/数量运算全程无 `double`。

---

## 3. 交付物清单

- **数据库迁移**：`database/migrations/004_authorization_schema.sql`（幂等；`auth.principal` 仅存 API Key SHA-256 哈希）
- **冻结契约与 Schema**：`definitions/schemas/query/bqm-query.schema.json`、`Authorization.Contracts/**`、`Authorization.Application/Abstractions/AuthorizationAbstractions.cs`、`Query.Contracts/**`、`Query.Application/Abstractions/QueryAbstractions.cs`
- **Authorization 实现**：
  - `Authorization.Domain/RecordScopeNormalizer.cs`
  - `Authorization.Application/Services/`（`DefaultAuthorizationPdp`、`DefaultFieldMasker`、`InMemoryAuthorizationPolicyStore`、`InMemoryPrincipalDirectory`）+ `DependencyInjection/AddAuthorizationApplication()`
  - `Authorization.Infrastructure/{Migrations,Security,Persistence,DependencyInjection}/`（004 迁移器、`ApiKeyHasher`、`PostgresPrincipalDirectory`、`PostgresAuthorizationPolicyStore`、`AddAuthorizationInfrastructure()`）
- **Query 实现**：
  - `Query.Domain/Filtering/FilterAstParser.cs`
  - `Query.Application/Schema/JsonBqmSchemaValidator.cs`（离线加载 `bqm-query.schema.json`，`Fetch` 显式抛异常）
  - `Query.Application/Validation/QueryValidator.cs` + `QueryFieldCatalog.cs`（字段/权限/关系/聚合/预算/多币种校验与 PDP 授权规划）
  - `Query.Application/Compilation/`（`RecordScopeSqlCompiler`、`QuerySqlCompiler`、`QueryCursorCodec`、`SqlCompilationHelpers`）
  - `Query.Application/Aggregation/`（`AggregateSqlCompiler`、`AggregateFilterSqlCompiler`、`AggregateFieldSql`、`AggregateCurrencyLock`、`AggregateSqlParameterBuilder`）
  - `Query.Application/Services/QueryRuntime.cs` + `DependencyInjection/AddQueryApplication()`
  - `Query.Infrastructure/Persistence/PostgresQueryExecutor.cs` + `DependencyInjection/AddQueryInfrastructure()`
- **Platform.Api 接入**：
  - `Endpoints/QueryEndpoints.cs`（`POST /api/v1/runtime/applications/{applicationCode}/query` 与 `/query/aggregate`，已进 OpenAPI）
  - `Auth/AdminAuthenticationHandler.cs` + `AdminIdentity.cs`（admin key 向后兼容 + `auth.principal` 哈希主体解析）
  - `Middleware/ExceptionHandlingMiddleware.cs` + `ApiErrorResponse.cs`（统一 `{ code, message, correlation_id, diagnostics }`）
  - `Program.cs`（DI 装配与端点映射）
- **测试**：
  - `tests/Authorization.UnitTests/`（121：脱敏、Scope AST 规范化、内存策略库/主体目录、PDP fail-closed 与多角色合并、DI）
  - `tests/Query.UnitTests/`（215：BQM Schema、Filter AST、QueryValidator、Q1/Q2 编译、Q3 聚合编译）
  - `tests/Query.IntegrationTests/`（46：Authorization 仓储 15、查询 HTTP/执行器 14、三角色验收与安全 17）
- **任务包归档**：`tasks/completed/A3-01.yaml` ~ `A3-07.yaml`

---

## 4. 审查期间已关闭问题

1. **A3-01 flaky 单测**：`DefaultAuthorizationPdpTests.EvaluateAsync_MultiplePermitRoles_UnionsRecordScopes` 使用随机 Guid 策略 Id，PDP 按 `Priority desc, Id asc` 合并导致 union 子节点顺序不稳定；已将断言改为顺序无关比较，连跑 3 次稳定 121/121（生产逻辑无需改动）。
2. **DI 生命周期冲突（A3-06 接入时发现）**：A3-01 注册的 Singleton `IAuthorizationPdp` 依赖 Scoped `IAuthorizationPolicyStore`，Development 作用域校验会失败；`Program.cs` 已替换为 Scoped 注册并通过集成测试。

A3-06 / A3-07 审查未发现生产缺陷，`src/**` 零修改。

---

## 5. 已知限制与后续建议

1. **`ToJsonElement` 的 `double`/`float` 防御分支**：见第 2 节说明；建议后续将标量转换限定为 `decimal`/`long`/`bool`/`string`/时间类型，移除 `float8` 转换以免被误用。
2. **聚合 Filter 编译重复实现**：`Query.Application/Aggregation/AggregateFilterSqlCompiler.cs` 因 Wave 2 并行约束独立实现了一套参数化 Filter 编译；后续可抽取到 `Query.Domain` 与 `Compilation/QuerySqlCompiler` 共用，减少语义漂移风险。
3. **`IAuthorizationPdp` 注册方式**：当前在 `Program.cs` 移除 Singleton 描述符后重新注册 Scoped；更干净的做法是后续将 `AddAuthorizationApplication()` 中的 PDP 注册改为 Scoped（需同步调整对应 DI 单测）。
4. **cursor 默认排序的辅助查询**：默认 `modified_at desc, id asc` 游标需执行器追加一条参数化辅助查询读取当前页最后一行系统排序列，以保持冻结主查询列布局不变；存在极小的额外查询开销。
5. **BQM Schema 与预算错误码分层**：`page_size > 200`、投影/排序/分组/聚合/IN 列表/关系数量超限在 JSON Schema 阶段即被拒绝，返回 `400 QUERY_SCHEMA_INVALID`；filter 深度 > 5 与条件总数 > 50 返回 `400 QUERY_BUDGET_EXCEEDED`。客户端应按实际稳定错误码分支。
6. **运行库初始化**：人工启动 `Platform.Api` 前需创建 `lowcode_dev` 并依次执行 `001` → `002` → `003` → `004` 迁移；A-3 多用户模式还需向 `auth.*` 写入部门、主体、角色、策略（API Key 仅存 SHA-256 hex）。
7. **admin key 仍为引导凭据**：`ADMIN_API_KEY` 用于管理 API 与引导场景，对应主体角色固定为 `admin`；运行时查询权限仍由 `auth.policy` 决定（无策略即 403 拒绝），后续可移除 admin 引导路径或改为仅管理 API 使用。

---

## 6. 终审后改进（已知限制关闭记录）

以下改进在 A-3 基线 `86eb7de` 之后以独立提交完成，不改变任何冻结契约、Schema、迁移或公共 API 语义（除注明外）：

1. **`PostgresQueryExecutor.ToJsonElement` 移除 `double`/`float` 分支**：标量转换仅处理 `string`/`bool`/`int`/`long`/`short`/`decimal`/`Guid`/时间类型，其余走字符串兜底；金额/数量路径始终为 `::numeric` → `decimal`。
2. **统一 Filter SQL 编译器**：新增共享 `Query.Application/Compilation/FilterSqlCompiler.cs`，Q1/Q2（`QuerySqlCompiler`）与 Q3（`AggregateFilterSqlCompiler`）均改为薄适配器，共用分组遍历、操作符分派、LIKE 转义、严格三值 NULL 语义与 **money 币种感知比较**。顺带修复 Q1/Q2 对 money 对象过滤只比较 `amount` 忽略 `currency` 的不一致（新增 `Compile_MoneyFilter_ComparesAmountAndCurrency` 覆盖）；LIKE 操作符对数值型字段统一拒绝。
3. **`IAuthorizationPdp` 生命周期修正**：`AddAuthorizationApplication()` 直接注册为 Scoped（与 Scoped 策略库/主体目录匹配），`Program.cs` 删除原“移除 Singleton 描述符再重注册”的临时绕过逻辑；对应 DI 单测同步更新。
4. **开发库初始化脚本**：新增 `scripts/init-dev-db.ps1`（建库 + 001→004 幂等迁移 + 可选 `-SeedDemoAuth` 种子部门/角色/三个主体，API Key 仅存 SHA-256 hex），配套文档 `deployment/development/README.md` 与迁移 README 说明；已在本机 PG 18 临时库验证幂等与哈希一致性。
5. **仍保留的已知限制**：cursor 默认排序辅助查询（第 5 节第 4 条）、BQM Schema 先于预算校验的错误码分层（第 5 节第 5 条）、`ADMIN_API_KEY` 引导凭据（第 5 节第 7 条）保持不变。
