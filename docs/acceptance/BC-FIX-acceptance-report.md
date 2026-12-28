# B/C 阶段审查整改验收报告（BC-FIX-001 ~ BC-FIX-007）

- **基线**：`50f015f`（B/C 阶段完成状态）
- **验收提交**：`3a378c3`（master，已推送 `origin`）
- **验收日期**：2026-12-28
- **运行环境**：Windows 11 / `.NET SDK 11.0.101` / `net10.0` / 本机 PostgreSQL 18（无 Docker）/ Node 22 / Vue 3.5 / Vitest 3.2
- **准入结论**：**GO** — 审查报告 4 项 P1 + 3 项 P2 全部修复并验收；后端全量 **1863 通过 / 0 失败 / 0 跳过**，前端 **36 文件 / 333 测试通过**；`lowcode_test_%` 残留 0。

---

## 1. 整改范围与结果

| 审查项 | 任务 | 结论 | 关键交付 |
|---|---|---|---|
| P1-01 幂等重放先于授权、指纹不完整、无作用域 | BC-FIX-001 | ✅ | 迁移 008；principal 作用域唯一键；8 字段 `request_fingerprint`；PDP 403 先于幂等读取；并发 claim 同 principal 重读 |
| P1-02 Operation 未执行 RecordScope / FieldPolicy | BC-FIX-002 | ✅ | `IRecordAuthorizationEvaluator` + 默认评估器；幂等前非锁定预检、锁后范围复检、写前字段策略检查；`OPERATION_FIELD_FORBIDDEN` |
| P1-03 BEP/Workflow 实例接口丢弃调用者身份 | BC-FIX-003 | ✅ | Get/Resume/Cancel 统一实例访问判定（发起人/部门负责人/`bep_admin`·`workflow_admin`·`platform_admin`）；resume 以调用者身份执行 |
| P1-04 Workflow 事件/定时器暴露全局控制能力 | BC-FIX-004 | ✅ | 移除业务侧 events/timers；`/api/v1/integration/workflows/instances/{id}/events` 仅 bootstrap；`ProcessDueTimersAsync(ct)` 用 `TimeProvider`；`WorkflowTimerWorker` 配置启用；运维触发仅 bootstrap |
| P2-01 BEP/Workflow 已发布定义无数据库不可变保护 | BC-FIX-005 | ✅ | 迁移 009：`bep_definition`、`workflow.definition` published/deprecated 不可变触发器（仅 `published→deprecated`） |
| P2-02 组件扩展体系边界不清 | BC-FIX-006 | ✅ | 组件来源分类（builtin / verified_package / 拒绝 external）、builtin 白名单、verifier、`resolveComponent` fail-closed、架构文档 |
| P2-03 缺少持续 CI 门禁 | BC-FIX-007 | ✅ | `.github/workflows/ci.yml`（backend 串行全量测试 + PG 18 service、frontend 四门禁、merge-gate）；`docs/ci-gates.md` |

---

## 2. 提交映射

| 内容 | 提交 |
|---|---|
| Phase 0 契约增补 A（`operation-definition.schema.json` `scope`、`IdempotencyScopePrincipal`、`OperationIdempotencyPolicy.Scope`、解析器校验、`docs/contracts/operation-contract-idempotency-amendment.md`） | `4f0537e` |
| 任务书与 7 个任务包 | `f56bb39` / `c5ac333` |
| BC-FIX-006（组件扩展边界） | 分支 `ef6da7a` → 合并 `91d8fa9` |
| BC-FIX-001（幂等与授权顺序） | 分支 `62d1c51` → 合并 `b76a1ad` |
| BC-FIX-003（实例级授权） | 分支 `903f3d4` → 合并 `4750b95` |
| W1 验收记录 | `23eb7c2` |
| BC-FIX-005（定义不可变） | 分支 `809f5a9` → 合并 `dc1418f` |
| BC-FIX-002（记录级/字段级授权） | 分支 `fa51674` → 合并 `216616a` |
| BC-FIX-004（系统级调度隔离） | 分支 `6206850` → 合并 `1721b59` |
| W2 验收记录 + 007 任务包补充串行测试要求 | `1eccbcf` |
| BC-FIX-007（CI 门禁） | 分支 `fad187d` → 合并 `3a378c3` |

**变更规模**：`50f015f..3a378c3` 共 70 个文件，+7015 / −303。新增迁移 008、009；未修改 001–007 历史迁移；`definitions/schemas/**` 仅 Phase 0 冻结的 `idempotency_policy.scope` 增补。

---

## 3. 验证结果（真实运行）

### 3.1 构建

- `dotnet build LowCodePlatform.sln --no-incremental -v q`：**0 警告 / 0 错误**（最终 master `3a378c3`）。

### 3.2 后端测试（W2 合并后，逐测试工程串行，PG 18 直连）

| 测试工程 | 通过 | 失败 | 跳过 |
|---|---|---|---|
| Definition.ContractTests | 19 | 0 | 0 |
| Definition.UnitTests | 558 | 0 | 0 |
| Definition.IntegrationTests | 73 | 0 | 0 |
| BusinessData.UnitTests | 185 | 0 | 0 |
| BusinessData.IntegrationTests | 74 | 0 | 0 |
| Authorization.UnitTests | 162 | 0 | 0 |
| Query.UnitTests | 219 | 0 | 0 |
| Query.IntegrationTests | 53 | 0 | 0 |
| Operation.UnitTests | 308 | 0 | 0 |
| Operation.IntegrationTests | 85 | 0 | 0 |
| Workflow.UnitTests | 83 | 0 | 0 |
| Workflow.IntegrationTests | 30 | 0 | 0 |
| Ui.IntegrationTests | 14 | 0 | 0 |
| **合计** | **1863** | **0** | **0** |

基线 1761 → 1863，新增 102 项（001：+19 单测 +10 集成；002：+38 授权单测 +1 契约 +9 集成；003：+6 BEP +5 Workflow 集成；004：+6 Workflow 集成；005：+4 BEP +4 Workflow 集成）。BC-FIX-007 仅新增 `.github/**` 与文档，未改代码，未重跑全量。

**重要环境发现**：`dotnet test LowCodePlatform.sln` 并行跑 13 个测试工程时，多个集成工程同时建库/删库会导致 `Definition/BusinessData/Workflow.IntegrationTests` 偶发 `DisposeAsync` 失败（单工程复跑全部通过）。因此验收与 CI 门禁统一按测试工程**串行**执行。

### 3.3 前端门禁

| 门禁 | 结果 |
|---|---|
| `npm --prefix src/frontend run typecheck` | 通过（exit 0） |
| `npm --prefix src/frontend run lint` | 通过（exit 0，0 错误 0 警告） |
| `npm --prefix src/frontend run test` | **36 文件 / 333 测试通过 / 0 失败 / 0 跳过**（基线 326 + 新增 c8 7 项） |
| `npm --prefix src/frontend run build` | 通过（既有 chunk >500kB 非阻断提示） |

### 3.4 安全回归用例定位

| 用例组 | 测试位置 |
|---|---|
| 幂等 U-01/U-02 | `tests/Operation.UnitTests/Services/OperationInputHasherTests.cs`、`Domain/OperationIdempotencyEvaluatorTests.cs` |
| 幂等 I-01~I-08、迁移 008 AC-05 | `tests/Operation.IntegrationTests/Security/IdempotencySecurityTests.cs`、`IdempotencyMigrationTests.cs` |
| 记录/字段授权 U-01/U-02、I-01~I-06 | `tests/Authorization.UnitTests/Services/DefaultRecordAuthorizationEvaluatorTests.cs`、`tests/Operation.IntegrationTests/Security/RecordAuthorizationSecurityTests.cs` |
| 实例授权 I-01~I-09（BEP/Workflow） | `tests/Operation.IntegrationTests/Bep/BepInstanceAuthorizationTests.cs`、`tests/Workflow.IntegrationTests/Acceptance/WorkflowInstanceAuthorizationTests.cs` |
| 系统边界 I-01~I-05、AC-04 | `tests/Workflow.IntegrationTests/Acceptance/SystemSchedulingBoundaryTests.cs`、`WorkflowTimerWorkerTests.cs` |
| 定义不可变 BEP/Workflow | `tests/Operation.IntegrationTests/Security/BepDefinitionImmutabilityTests.cs`、`tests/Workflow.IntegrationTests/Security/WorkflowDefinitionImmutabilityTests.cs` |
| 组件扩展边界 | `src/frontend/tests/c8-component-extension-boundary.test.ts`（7 项） |
| CI 门禁 | `.github/workflows/ci.yml` + `docs/ci-gates.md` |

---

## 4. 关键设计裁决（已落地）

1. **幂等作用域与指纹**（`docs/contracts/operation-contract-idempotency-amendment.md`）：唯一键 `(application_id, operation_id, operation_version, principal_id, idempotency_key)`；`request_fingerprint = SHA-256(canonical JSON)`（application_id / operation_id / operation_version / principal_id / active_department_id / target_record_id / expected_version / input）；历史行 `legacy:` 前缀永不误重放。
2. **记录级/字段级授权**：`IRecordAuthorizationEvaluator` 纯函数 fail-closed；字段写策略 `Edit`/`WriteOnly` 允许，`Read`/`Masked`/`Hidden`/未知拒绝；拒绝码 `OPERATION_FORBIDDEN` / `OPERATION_FIELD_FORBIDDEN`。
3. **实例访问授权 v1**：发起人、实例所属部门负责人、管理角色（`bep_admin`/`workflow_admin`/`platform_admin`）；恢复执行使用当前调用者身份，不再重建原始 Principal。
4. **系统边界**：外部事件走集成网关且仅接受平台服务凭据（Admin API key，`IsBootstrapCredential`）；定时器使用注入 `TimeProvider`，`WorkflowTimerWorker` 通过 `Workflow:Timers:BackgroundEnabled=true` 启用（默认关闭，与 Outbox 同模式），Worker 以 `IServiceScopeFactory` 解析 Scoped `IWorkflowRuntime`。
5. **迁移编号**：008（幂等作用域/指纹）、009（BEP/Workflow 定义不可变），均幂等可重跑。

---

## 5. 已知限制与后续建议

- **重放输出脱敏**：幂等重放返回的结果未按当前字段策略重新脱敏（本次仅保证重放前完成记录范围与声明效果字段策略校验）；输出投影脱敏属后续能力。
- **集成凭据粒度**：事件网关 v1 使用平台服务凭据，尚未拆分为按集成方独立凭据/签名。
- **定时器默认关闭**：生产需显式配置 `Workflow:Timers:BackgroundEnabled=true` 才会启用后台 Worker；未启用时仅能由运维通过管理端点手工触发。
- **实例管理角色码**：`bep_admin` / `workflow_admin` / `platform_admin` 为约定角色码，暂无角色管理 API 变更。
- **组件体系**：v1 仅内置白名单 + 可注入 verifier 的 `verified_package` 通道；无远程分发/真实签名校验；`c1-registry.test.ts`、`c1-renderer.test.ts` 经主控授权做了最小入口适配（非内置测试组件改走 `verified_package` + stub verifier，断言未弱化）。
- **CI 真实运行**：`.github/workflows/ci.yml` 已通过 YAML 解析与本地命令核验；需推送后在 GitHub Actions 页面确认实际运行结果。仓库远端当前为 Gitee（`origin`），GitHub 侧需确认镜像/推送链路。
- **浏览器 E2E**：真实 Playwright E2E 仍未接入（C 阶段既有已知限制），后续新增 `e2e` job 并纳入 `merge-gate`。
- **主工作区未跟踪目录**：`docs/BC阶段审查整改任务书/`（外部审查分拆文档，非本轮产物）保留未动，由用户决定去留。
