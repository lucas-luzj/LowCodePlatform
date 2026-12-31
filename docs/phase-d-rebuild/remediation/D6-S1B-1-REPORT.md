# D6-S1B-1 实施报告：UI 发布门禁与协议准备（应用级授权暂缓）

**任务编号：** D6-S1B-1（依据负责人裁决 DEC-D6-01～04；关联审查 AUD-D6-001/002/003/004/005）
**状态：** 已实施，待负责人审核/推送后进入 D6-S1C
**分支：** `fix/d6-s1-e2e-operation`（含 D6-S1A 迁移 + 本报告提交）
**基线：** `main` @ `9c0dc61`
**日期：** 2026-12-31

---

## 1. 裁决执行边界

| 裁决 | 结论 | 本阶段执行 |
|---|---|---|
| DEC-D6-01 过渡发布语义 | 有条件批准 | 已实现 `status` 最小过渡发布门禁：新建/保存恒 `draft`；发布前**重新执行完整定义验证**；`expected_revision` 行锁并发校验；已发布定义被编辑保存即回退 `draft`（无上一版本可用，文档明确）；**不宣称不可变发布** |
| DEC-D6-02 应用级授权 | **不批准推导规则** | **未实现任何应用级授权策略**；仅在 A3 提供 `IApplicationAccessEvaluator` 接口与 **fail-closed** 实现（全部拒绝 `AUTH_FORBIDDEN`）；运行时 UI 在 D6-S1B-2 定稿前**不进入生产可用状态** |
| DEC-D6-03 错误语义与顺序 | 批准 | 运行时统一 404 `UI_DEFINITION_NOT_PUBLISHED`（不存在/草稿/未发布）；顺序严格为：认证 → 拒绝 bootstrap Admin → 解析 application → 应用级授权 → 读取定义 → published 门禁 → 返回；无应用授权时 403 且不查询页面 |
| DEC-D6-04 协议登记 | 有条件批准 | `PROTOCOL-CHANGE-LOG.md` §8 追加 D6-CR-01/02/03，全部 `PROPOSED`；未修改 R1 冻结的 Batch A 34 项 |

**暂缓项**：D6-S1B-2（应用级授权模型）未启动实现，需先完成授权语义设计、A3 PDP 接口、策略存储结构、默认拒绝/跨应用边界并经独立评审。
**D6-S1A**：保留在分支（E2E 迁移），未合并；**D6-S1C**：未启动（远程 CI / PR / 独立审查待 B-2 完成后再做，因为运行时 UI 当前按裁决 fail-closed）。

---

## 2. 代码变更清单

| 文件 | 变更 | 对应 |
|---|---|---|
| `src/backend/Platform.Infrastructure/Ui/UiDefinitionModels.cs` | 新增错误码 `UI_DEFINITION_NOT_PUBLISHED` | DEC-D6-03 |
| `src/backend/Platform.Infrastructure/Ui/UiDefinitionStore.cs` | ① `SaveAsync` 更新 SQL 增加 `status = 'draft'`；② 新增 `PublishAsync`（行锁 `FOR UPDATE` + `expected_revision` 校验 409 + 发布前对存储内容重新 `_validator.Validate` 失败抛 `UiDefinitionValidationException` + 置 `status='published'`/`updated_at`/`updated_by`，同修订重复发布幂等）；③ 新增 `GetPublishedAsync`（`AND d.status='published'`） | DEC-D6-01 |
| `src/backend/Modules/Authorization/Authorization.Application/Abstractions/ApplicationAccessAbstractions.cs`（新） | `IApplicationAccessEvaluator` + `ApplicationAccessDecision`（仅 Allow/ReasonCode，不含数据） | DEC-D6-02（A3 归属） |
| `src/backend/Modules/Authorization/Authorization.Application/Services/FailClosedApplicationAccessEvaluator.cs`（新） | fail-closed 默认实现：一律 `Deny(AUTH_FORBIDDEN)`；注释明确策略模型待 B-2 定稿 | DEC-D6-02 |
| `src/backend/Modules/Authorization/Authorization.Application/DependencyInjection/AuthorizationApplicationServiceCollectionExtensions.cs` | 注册 `IApplicationAccessEvaluator → FailClosedApplicationAccessEvaluator`（单例） | DEC-D6-02 |
| `src/backend/Platform.Api/Endpoints/UiDefinitionEndpoints.cs` | ① 管理组新增 `POST /{pageId}/publish`（`PublishUiDefinitionRequest{expected_revision}`；400/401/403/404/409/422/200）；② 运行时 GET 重写：`RequireBusinessPrincipalContext` → 校验标识 → `IApplicationRepository.GetByCodeAsync`（未知 404 `APPLICATION_NOT_FOUND`）→ `IApplicationAccessEvaluator.EvaluateAsync`（拒绝抛 `AuthorizationException.Forbidden` → 403 `AUTH_FORBIDDEN`）→ `store.GetPublishedAsync`（null → 404 `UI_DEFINITION_NOT_PUBLISHED`）→ 200 | DEC-D6-01/02/03 |
| `src/frontend/src/ui-runtime/page-host/RuntimePageHost.vue` | 404 `UI_DEFINITION_NOT_PUBLISHED` 时显示"页面尚未发布"文案；`UI_DEFINITION_NOT_FOUND` 文案不变 | 前端配合 |
| `e2e/scripts/seed.mjs` | 保存 UI 定义后调用管理端 publish（`expected_revision: 1`），为 B-2 后运行时读取做准备 | 协议准备 |
| `tests/Ui.IntegrationTests/Support/UiApiFactory.cs` | 支持可选 `configureServices`（测试注入 seam） | 测试 |
| `tests/Ui.IntegrationTests/UiDefinitionApiTests.cs` | 新增/重写发布与运行时门禁用例（见 §3） | 测试 |
| `tests/Ui.IntegrationTests/Support/UiTestDatabase.cs`、`UiApiTestBase.cs` | 业务主体夹具 `CreateBusinessPrincipalAsync`、`RuntimePagePath`（D6-S1 引入，保留） | 测试 |
| `tests/Authorization.UnitTests/Services/FailClosedApplicationAccessEvaluatorTests.cs`（新） | fail-closed 行为与 null 主体参数测试 | 测试 |
| `tests/Authorization.UnitTests/DependencyInjection/AuthorizationApplicationServiceCollectionExtensionsTests.cs` | 注册数 4→5 并断言 `IApplicationAccessEvaluator → FailClosedApplicationAccessEvaluator`（单例） | 测试 |
| `tests/Definition.IntegrationTests/Api/ManagementApiAuthorizationTests.cs` | 管理路由清单加入 publish 路由（29→30），业务主体 403 `AUTH_ADMIN_PERMISSION_REQUIRED` / 匿名 401 覆盖 | 测试 |
| `src/frontend/tests/c7-page-host.test.ts` | 新增 404 `UI_DEFINITION_NOT_PUBLISHED` → `unsaved` 状态与"页面尚未发布"文案断言 | 测试 |
| `docs/phase-d-rebuild/remaining/integration/PROTOCOL-CHANGE-LOG.md` | 追加 §8：D6-CR-01/02/03 三项 `PROPOSED` | DEC-D6-04 |

未改：`Authorization.Contracts`（策略/请求契约）、`auth.access_policy` 表结构与迁移、现有 PDP 判定、R1 冻结的 34 项 Batch A 文档、`Query/Operation/Workflow/BusinessData` 内部实现、数据库迁移（无新增）。

---

## 3. 行为矩阵（实现后）

| 操作 / 场景 | 结果 |
|---|---|
| 新建 UI 定义（PUT base_revision 0） | 201，`status='draft'` |
| 修改 UI 定义（PUT 新 base_revision） | 200，`revision+1`，`status='draft'`（已发布定义被编辑即从运行时失效，无上一版本回退） |
| 发布（POST publish，PlatformAdmin，`expected_revision` 匹配） | 200，`status='published'`，`revision`/`content_hash` 不变；同修订重复发布幂等 |
| 发布前存储内容校验失败（如被篡改/校验器变化） | 422 `UI_DEFINITION_INVALID` + diagnostics，`status` 保持 `draft` |
| 发布 `expected_revision` 不匹配 | 409 `UI_REVISION_CONFLICT` + `current_revision`，`status` 不变 |
| 发布不存在的页面 | 404 `UI_DEFINITION_NOT_FOUND` |
| 发布缺少/非法 `expected_revision` | 400 `INVALID_REQUEST` |
| 业务主体调用 publish / 其他管理路由 | 403 `AUTH_ADMIN_PERMISSION_REQUIRED`；匿名 401 |
| 运行时读取（默认 DI，fail-closed） | 业务主体一律 403 `AUTH_FORBIDDEN`，响应不含 `content`/`content_hash`/`schema_version`；不区分页面存在/草稿/缺失（不探测存在性） |
| 运行时读取（认证/顺序） | 匿名 401；bootstrap Admin key 403 `AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN`；未知应用 404 `APPLICATION_NOT_FOUND`（应用解析先于页面读取） |
| 运行时读取（测试 seam：应用级决策 Permit） | 草稿/未发布/编辑后 → 404 `UI_DEFINITION_NOT_PUBLISHED`；已发布 → 200 返回该修订内容与 hash；跨应用（seam 仅许可应用 A）访问应用 B 已发布页面 → 403 `AUTH_FORBIDDEN` 且无内容 |

**关于应用级授权（DEC-D6-02）**：生产 DI 只注册 `FailClosedApplicationAccessEvaluator`，因此当前运行时 UI 读取**对所有业务主体 403**，E2E 中运行时页面保持不可用（预期，直到 D6-S1B-2 定稿真实 A3 应用级授权）。集成测试中 `TestApplicationAccessEvaluator` 仅作为测试 seam 用于验证发布门禁/检查顺序/跨应用拒绝，不进入生产代码；代码注释与测试注释均标明。

---

## 4. 测试结果（真实 PostgreSQL：pgserve 5435 / `R:\pgserve-data`）

| 检查 | 结果 |
|---|---|
| `dotnet build LowCodePlatform.sln -v q --nologo` | 0 警告 0 错误 |
| `dotnet test tests/Ui.IntegrationTests --no-build` | **24 通过 / 0 失败 / 0 跳过**（原 14 + 新增/重写 10） |
| `dotnet test tests/Authorization.UnitTests --no-build` | **206 通过 / 0 失败 / 0 跳过**（原 204 + 2） |
| `dotnet test tests/Definition.IntegrationTests --no-build` | 82 通过 / 0 失败（含 `ManagementApiAuthorizationTests` 30 路由） |
| `dotnet test tests/Protocol.ContractTests --no-build` | 14 通过 / 0 失败 |
| 前端 `typecheck` / `lint` / `test` | 通过；37 文件 **338 通过** |
| 后端其余测试工程 | 全量 14 个测试工程全部通过、0 失败：Authorization.UnitTests 206、BusinessData.IntegrationTests 87、BusinessData.UnitTests 196、Definition.ContractTests 19、Definition.IntegrationTests 82、Definition.UnitTests 558、Operation.IntegrationTests 130、Operation.UnitTests 329、Protocol.ContractTests 14、Query.IntegrationTests 66、Query.UnitTests 233、Ui.IntegrationTests 24、Workflow.IntegrationTests 42、Workflow.UnitTests 83（合计 2069 通过） |
| E2E（`run-e2e.mjs`） | **预期未通过**：PC 用例运行时页面被 fail-closed 应用级授权拒绝（403 `AUTH_FORBIDDEN`）→ 页面 `forbidden`。这是 DEC-D6-02 裁决的直接结果（应用级授权未定稿前不批准生产可用）；D6-S1C 不启动，待 D6-S1B-2 完成后恢复 E2E 全绿 |

### 4.1 Ui 集成测试覆盖（新增/重写）

| 用例 | 覆盖 |
|---|---|
| `Publish_PublishedDefinition_RuntimeServesOnlyPublished_AndEditRevertsToDraft` | 草稿运行时 404 → 发布 200 → 运行时 200 内容/hash 一致 → 编辑保存退回 draft → 运行时立即 404（无旧版本）→ 重新发布 → 运行时 200 新修订 |
| `Publish_RevisionMismatch_Returns409_WithCurrentRevision_AndStaysDraft` | 发布并发校验 409 + `current_revision` + 状态不变 |
| `Publish_MissingPage_Returns404` | 发布缺失页面 404 |
| `Publish_InvalidStoredDefinition_Returns422_AndStaysDraft` | 发布前重新验证失败 422 + diagnostics + 状态保持 draft |
| `Publish_ByBusinessPrincipal_Returns403AdminRequired_AndAnonymous401` | 管理端 publish 仅 PlatformAdmin；匿名 401；非法 body 400 |
| `RuntimeGet_FailClosedApplicationAuthorization_Returns403WithoutContent` | 默认 DI fail-closed：已发布/不存在页面均 403 `AUTH_FORBIDDEN` 且无内容泄漏；管理端 GET 对业务主体仍 403 |
| `RuntimeGet_ApplicationScopedDecision_CrossApplicationDeniedWithoutContent` | seam 许可应用 A：A 的已发布页面 200；跨应用 B 403 且无内容 |
| `RuntimeGet_WithoutAuthentication_Returns401` | 匿名 401 |
| `RuntimeGet_BootstrapAdminKey_Returns403BootstrapForbidden` | bootstrap Admin 不可调用运行时接口 |
| `RuntimeGet_UnknownApplication_Returns404ApplicationNotFound` | 应用解析先于页面读取，未知应用 404 |

### 4.2 对既有测试的调整（均记录理由）

- `AuthorizationApplicationServiceCollectionExtensionsTests`：服务注册数 4→5（新增 `IApplicationAccessEvaluator` 注册），并新增断言验证注册类型与生命周期；属新增注册的预期更新，非弱化。
- `ManagementApiAuthorizationTests`：管理路由清单加入 publish 路由、计数 29→30；保持全部路由 401/403 负向断言。
- `UiDefinitionApiTests`：D6-S1 中被否决的 4 个运行时用例（业务主体直读成功等）已按本裁决重写为发布门禁 + fail-closed 授权用例，未保留旧的不安全断言。

---

## 5. 协议与治理

- `PROTOCOL-CHANGE-LOG.md` §8 追加 D6-CR-01（运行时读取接口）、D6-CR-02（发布/读取状态语义）、D6-CR-03（应用级授权模型），全部 `PROPOSED`；D6-CR-03 标注"等待单独裁决"。
- 未修改 `r1/R1-PROTOCOL-REGISTER.md` 的 Batch A 冻结项；未修改任何已冻结协议文件。
- 无数据库迁移（复用 `status` 列）；无新表。

---

## 6. 残留与后续

1. **D6-S1B-2（暂缓）**：应用级资源授权模型——授权主体、资源标识、操作类型、默认拒绝、跨应用边界、A3 PDP 接口与策略存储结构；需独立设计评审后实施，并替换 `FailClosedApplicationAccessEvaluator`；届时补齐真实授权下的正向/跨应用负向测试并恢复 E2E。
2. **D6-S1C（未启动）**：PR、GitHub Actions 全量 CI（backend/frontend/e2e/merge-gate）、独立安全审查、协议登记复核、合并。
3. **完整 REM-UI-006 / REM-BDM-011**：不可变发布工件、版本历史/精确版本绑定/防漂移、模块发布绑定——D6-S1B-1 明确不宣称完成。
4. **AUD-D6-003（P2）**：E2E 订单 fixture helper 统一（seed 与 spec 共用）、`definition_version`/`mapping_version` 从库内实际解析而非写死；未在 B-1 处理（E2E 当前被授权阻断），随 B-2/D6-S1C 一并处理。
5. **AUD-D6-004**：DEC-06 其余清理项（前端 `RecordApiAdapter` 写路径、测试夹具旧写开关、删除 `Runtime:LegacyRecordWrites:Enabled` 与旧端点、CI 旧写扫描）仍未做。

> **后续状态更新（2026-12-31）：** 本报告第 1 条“D6-S1B-2（暂缓）”已由 `A3-RESOURCE-AUTH-SPEC-001` 第一阶段完成落地并替代 DI 中的 `FailClosedApplicationAccessEvaluator`（提交 `dc1f7fd`）；真实浏览器 E2E 已恢复全绿。完整验收与已知差异见 `A3-PHASE1-ACCEPTANCE-REPORT.md`。
6. **AUD-D6-005**：远程 CI 验证待 D6-S1C。
