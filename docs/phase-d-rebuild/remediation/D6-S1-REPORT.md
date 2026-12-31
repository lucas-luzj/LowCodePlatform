# D6-S1 报告：E2E 旧写入口迁移至 Operation API 与 CI 修复

**任务编号：** D6-S1（DEC-06 第一阶段：调用者迁移）
**分支：** `fix/d6-s1-e2e-operation`（基线 `main` @ `9c0dc61`）
**状态：** 已完成实施与本地 E2E 验证，待负责人确认合并

---

## 1. 目标与范围

按 DECISION-001 DEC-06 与整体推进顺序，D6-S1 负责：

1. 把 E2E（`e2e/scripts/seed.mjs`、`e2e/tests/e2e.spec.ts`）对旧直写端点 `/entities/{entity}/records` 的调用迁移掉，使 E2E 不再触发 `403 LEGACY_WRITE_DISABLED`；
2. 修复因此阻塞的 CI E2E 作业；
3. 不改协议、不改数据库 Schema/迁移、不恢复旧写入口能力、不删除既有测试断言。

DEC-06 的其余事项（前端 `RecordApiAdapter` 写路径迁移、测试夹具去开关、删除 `Runtime:LegacyRecordWrites:Enabled` 配置与旧端点实现、CI 旧写入调用扫描）不在 D6-S1 范围，列为后续工作（见 §5）。

## 2. 基线现状（调查结论）

- `e2e/scripts/seed.mjs`：客户与 2 张销售订单通过旧 `POST /api/v1/runtime/applications/sales_demo/entities/{customer,sales_order}/records` 创建；后端默认配置 `Runtime:LegacyRecordWrites:Enabled=false`（`appsettings.json:13-15`），`run-e2e.mjs` 未开启开关 → 播种阶段即 403 `LEGACY_WRITE_DISABLED`，E2E 在 CI 失败。
- `e2e/tests/e2e.spec.ts`：PC 用例通过同一旧端点创建一张订单。
- 第二个阻塞（E2E 继续运行后暴露）：运行时页面宿主 `RuntimePageHost.vue` 通过管理端只读端点 `GET /api/v1/management/applications/{app}/ui-definitions/{pageId}` 加载页面定义；PCR-001 将全部管理端路由收紧为 `PlatformAdmin`（bootstrap 管理凭据或 `ops_admin`/`platform_admin` 角色），业务主体（如 `sales_operator`）收到 `403 AUTH_ADMIN_PERMISSION_REQUIRED`，运行时页面进入 `forbidden` 状态。这是 PCR-001 引入的运行时回归，影响所有非管理员业务用户打开运行时页面，不只是 E2E。

## 3. 变更清单

| 文件 | 变更 | 说明 |
|---|---|---|
| `e2e/scripts/seed.mjs` | 新增 `createCustomerDefinition()`（`operation_kind: create`）并注册发布 `create_customer`；客户记录改由 `POST /runtime/applications/sales_demo/operations/create_customer/execute` 创建；草稿订单改由 `seedDraftOrders()` 以 fixture SQL 直接写入 `business.business_record`；不再调用任何旧写端点 | 见 §3.1 |
| `e2e/tests/e2e.spec.ts` | PC 用例的订单创建改为 fixture SQL 插入；新增用例 `legacy direct record writes stay permanently disabled`：用业务主体调用旧 `POST .../records` 断言 403 `LEGACY_WRITE_DISABLED` | 见 §3.1 |
| `src/backend/Platform.Api/Endpoints/UiDefinitionEndpoints.cs` | 新增运行时读取路由 `GET /api/v1/runtime/applications/{applicationCode}/ui-definitions/{pageId}`（`GetRuntimeUiDefinition`）：`RequireAuthorization()` + `AdminIdentity.RequireBusinessPrincipalContext`（拒绝 bootstrap Admin key），返回已保存定义；管理端 5 个路由保持 `PlatformAdmin` 不变 | 见 §3.2 |
| `src/frontend/src/shared/api-client/ui-definition-api.ts` | `UiDefinitionApiClient` 新增 `getRuntime(applicationCode, pageId)`（运行时路径）；`get/save/validate/preview/list` 仍为管理端路径（设计器使用） | 见 §3.2 |
| `src/frontend/src/ui-runtime/page-host/RuntimePageHost.vue` | 加载页面定义改用 `client.getRuntime(...)` | 见 §3.2 |
| `tests/Ui.IntegrationTests/Support/UiTestDatabase.cs`、`UiApiTestBase.cs`、`UiDefinitionApiTests.cs` | 新增业务主体夹具 `CreateBusinessPrincipalAsync`、`RuntimePagePath`；新增 4 个用例：业务主体运行时 GET 返回已保存定义且管理端 GET 仍 403 `AUTH_ADMIN_PERMISSION_REQUIRED`、匿名 401、bootstrap Admin key 403 `AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN`、缺失页面 404 `UI_DEFINITION_NOT_FOUND` | 真实 PostgreSQL |
| `src/frontend/tests/c6-ui-api-client.test.ts` | 新增 `getRuntime` URL 用例 | |
| `src/frontend/tests/c7-page-host.test.ts`、`c7-vertical-flow.test.ts` | 更新运行时 GET 期望路径为 runtime 路径 / 假后端接受 management 与 runtime 两条 UI 定义路径 | 断言未弱化 |

### 3.1 E2E 迁移：为什么订单是 fixture SQL

- 客户（`customer`，全标量字段）通过 `create_customer` Operation 创建成功（HTTP 200，`output.record_id`），E2E 正常覆盖 Operation create 路径。
- 销售订单（`sales_order`）的 `total_amount` 是 `money` 类型（对象 `{ amount, currency }`）且为必填字段。实测定义 `create_sales_order`（`set_field` 引用 `input_ref: total_amount`）执行返回 `422 OPERATION_RULE_EVALUATION_FAILED: Effect expression did not produce a concrete value.`。根因：Operation 表达式引擎 `RuleValueKind` 仅支持 Bool/Number/String/List（`RuleValue.cs:6-15`），`RuleValue.FromJson` 对 JSON 对象返回 `Unknown`，`set_field` 无法产出对象值；`OperationDefinitionParser` 仅支持 `set_field` 一种效果类型。
- 该限制属于表达式内核/Operation 契约能力缺口，修复需要扩展表达式值模型（对象值）与类型检查，超出 D6-S1（P1 迁移 + 修 CI）范围，且应纳入共享表达式内核/REM-CF 统一设计，不在本任务私自扩展。
- 因此 E2E 订单以 fixture SQL 写入 `business.business_record`（`definition_version=1`、`mapping_version=1`、归属部门/操作人正确），不调用旧写端点；后续表达式支持对象值后应改为 `create_sales_order` Operation（残留项见 §5）。

### 3.2 运行时 UI 定义读取端点

- 新增路由位于 `UiDefinitionEndpoints` 的运行时分组，标签 `Runtime - UI Definitions`；授权为已认证 + 业务主体（`RequireBusinessPrincipalContext` 拒绝 bootstrap Admin key，语义与 Query/Operation 运行时端点一致）。
- 返回内容与管理端 GET 相同的 `UiDefinitionRecord`（当前基线 UI 定义只有保存修订，无发布状态；"已发布不可变工件/版本绑定"仍属 REM-UI-006，本次仅做运行时/管理端读取面分离的最小修复，避免继续破坏业务主体运行时页面）。
- 管理端 5 个路由（list/get/save/validate/preview）仍强制 `PlatformAdmin`；`ManagementApiAuthorizationTests`、`Ui.IntegrationTests` 全绿。

## 4. 验证结果

| 检查 | 命令 | 结果 |
|---|---|---|
| 后端构建 | `dotnet build LowCodePlatform.sln -v q --nologo` | 0 警告 0 错误 |
| E2E（真实 Platform.Api + Vite + Playwright + 真实 PostgreSQL） | `node e2e/scripts/run-e2e.mjs`（pgserve 5435 / `R:\pgserve-data`） | **5 passed**（PC、legacy-write-disabled、approval、forbidden identity、mobile），`E2E completed in 15.4s`，临时库自动清理 |
| Ui 集成测试 | `dotnet test tests/Ui.IntegrationTests --no-build` | 18 通过 / 0 失败（原 14 + 新增 4） |
| Definition 集成测试 | `dotnet test tests/Definition.IntegrationTests --no-build` | 82 通过 / 0 失败（含 `ManagementApiAuthorizationTests`） |
| 协议契约测试 | `dotnet test tests/Protocol.ContractTests --no-build` | 14 通过 / 0 失败 |
| 前端类型检查 / lint / 测试 | `npm run typecheck`、`npm run lint`、`npm test` | 通过；37 文件 **338 通过**（原 337 + 新增 `getRuntime` 1） |

说明：本地运行 E2E 时为规避执行环境对 Playwright 临时 trace 产物批量删除的限制，临时关闭了 trace 后运行验证，验证完毕已恢复 `e2e/playwright.config.ts` 原样（未提交任何配置改动）；CI 的 Playwright 配置不变。

## 5. 残留与后续（DEC-06 其余事项）

1. **Operation create 不支持对象值字段**：含 `money`/对象型必填字段的实体（如 `sales_order.total_amount`）目前无法通过 `create` Operation 写入；E2E 订单以 fixture SQL 播种。建议在共享表达式内核（REM-CF/REM-OP 协议）补充对象值/对象构造能力后，将 E2E 订单与 UI 用例改回 `create_sales_order` Operation。
2. **前端 `RecordApiAdapter.create/update/delete`** 仍指向旧 `records` 端点（`RecordFormDataSource` 表单数据源使用）；迁移到 Operation 需要表单-Operation 绑定设计，属 REM-005/D5 范围，未在 D6-S1 改动。
3. **测试夹具仍开启旧写开关**：`OperationApiTestBase.cs:56`、`RuntimeApiTestSupport.cs:42`、`QueryApiTestSupport.cs:41`、`WorkflowApiFactory.cs:43` 仍以 `Runtime:LegacyRecordWrites:Enabled=true` 播种；需在夹具迁移到 Operation/SQL 后移除。
4. **开关与旧端点实现未删除**：`Runtime:LegacyRecordWrites:Enabled`、`LegacyWritePolicy` 及旧 POST/PATCH/DELETE 映射保留固定 `403 LEGACY_WRITE_DISABLED`（DEC-06 过渡期要求）。
5. **CI 旧写入调用扫描未添加**：DEC-06 退出条件之一，待调用者清理完成后加入。
6. **新增运行时 UI 定义读取端点**属 API 面扩展（REM-UI-006 方向的最小实现），建议在 R1 协议登记册中补记并由负责人确认；当前返回最新保存修订，未引入发布工件/版本绑定。
