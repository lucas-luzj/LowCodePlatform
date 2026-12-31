# R1 契约测试报告（R1-CONTRACT-TEST-REPORT）

- 基线：`remediation/r1-protocol`（基于 `remaining-r0` @ `d9400b3`）
- 执行日期：2026-12-31
- 测试工程：`tests/Protocol.ContractTests/Protocol.ContractTests.csproj`（net10.0、xunit 2.9.3、`JsonSchema.Net 7.4.0`，与仓库现有工程一致）
- 工程接入：`dotnet sln LowCodePlatform.sln add tests/Protocol.ContractTests/Protocol.ContractTests.csproj`（已写入解决方案，新增 1 个测试工程引用）
- 测试性质：**纯 Schema / 向量校验**（真实 `JsonSchema.Net` 求值，无 Mock、无跳过、不依赖数据库）

## 1. 执行命令与真实结果

### 1.1 构建

```text
$ dotnet build LowCodePlatform.sln -v q --nologo

已成功生成。
    0 个警告
    0 个错误
```

### 1.2 契约测试

```text
$ dotnet test tests/Protocol.ContractTests --no-build --nologo

D:\lucas-2026\LowCodePlatform\tests\Protocol.ContractTests\bin\Debug\net10.0\Protocol.ContractTests.dll (.NETCoreApp,Version=v10.0)的测试运行
总共 1 个测试文件与指定模式相匹配。

已通过! - 失败:     0，通过:    14，已跳过:     0，总计:    14，持续时间: 587 ms - Protocol.ContractTests.dll (net10.0)
```

- 结果：**14 / 14 通过，0 失败，0 跳过**
- 用例构成：
  - `SchemaVectorTests.Vectors_ShouldMatchSchemaValidationExpectation` × 11（每个向量文件 1 个 theory 用例，逐条校验文件内全部 73 条向量）
  - `SchemaFilesSmokeTests.AllRepositorySchemas_ShouldDeclareDraft202012AndHaveUniqueId` × 1（扫描 `definitions/schemas/**/*.schema.json`，全部 draft 2020-12 且 `$id` 全局唯一）
  - `SchemaFilesSmokeTests.RemainingSchemas_ShouldHaveUniqueIdsAndAtLeastOneVectorFileEach` × 1（11 个 remaining Schema 均有对应向量文件、`$id` 唯一）
  - `SchemaFilesSmokeTests.EveryVectorFile_ShouldContainPositiveAndNegativeVectors` × 1（每文件至少 1 正 + 2 负，`schema_id` 可解析）

## 2. Schema 与向量覆盖统计

| Schema | 协议 | 向量总数 | 正向 | 负向 |
|---|---|---|---|---|
| `computed-field-definition` | REM-CF-001 | 8 | 2 | 6 |
| `computation-expression-v2` | REM-CF-002 | 8 | 3 | 5 |
| `function-registry` | REM-CF-003 | 5 | 1 | 4 |
| `dependency-graph` | REM-CF-004 | 5 | 1 | 4 |
| `computation-protocol` | REM-CF-005 | 7 | 3 | 4 |
| `operation-write-extension` | REM-OP-001/002/005 | 9 | 4 | 5 |
| `business-module-definition` | REM-BDM-001/002/003 | 7 | 2 | 5 |
| `business-module-publication` | REM-BDM-003/004/006 | 6 | 2 | 4 |
| `business-module-view-definition` | REM-UI-001 | 7 | 2 | 5 |
| `export-request` | REM-EX-002（Batch B draft） | 5 | 1 | 4 |
| `field-permission-state` | REM-UI-005（Batch B draft） | 6 | 2 | 4 |
| **合计** | 11 个 Schema | **73** | **23** | **50** |

负向覆盖类别：非法 mode（query/stored 作为可发布计算字段被拒）、缺必填、非法枚举、越界/未知字段、非法状态转换/状态组合、请求上下文引用、错误值泄露、通配符字段、前端权威声明等。

## 3. 说明与限制

- 本轮契约测试为协议层 Schema/向量校验；**不包含**真实 PostgreSQL 集成测试、HTTP 端点测试或业务运行时测试（R1 禁止实现业务功能/修改运行时，且按任务要求本轮不需要跑数据库集成测试）。
- 未修改既有 `tests/` 工程与既有测试；未删除/弱化任何既有测试。
- 测试工程仅引用 NuGet 包（`JsonSchema.Net 7.4.0`、`Microsoft.NET.Test.Sdk 17.14.1`、`xunit 2.9.3`、`xunit.runner.visualstudio 3.1.4`），无业务工程引用；仓库根通过向上查找 `global.json` 定位（与 `SchemaFilesSmokeTests.cs` 方式一致）。
- 未执行 `git commit` / 切分支 / `push`；仅新增文件与解决方案工程条目。
