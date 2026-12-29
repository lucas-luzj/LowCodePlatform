# B/C 阶段审查整改验收报告（BC-FIX-001 ~ BC-FIX-007）

- **基线**：`50f015f`（B/C 阶段完成状态）
- **验收提交**：`3a378c3`（master，已推送 `origin`）
- **验收日期**：2026-12-28
- **运行环境**：Windows 11 / `.NET SDK 11.0.101` / `net10.0` / 本机 PostgreSQL 18（无 Docker）/ Node 22 / Vue 3.5 / Vitest 3.2
- **准入结论**：**GO** — 审查报告 4 项 P1 + 3 项 P2 全部修复并验收；后端全量 **1863 通过 / 0 失败 / 0 跳过**，前端 **36 文件 / 333 测试通过**；`lowcode_test_%` 残留 0。

> **当前 GitHub 基线说明（2026-12-29 更新）**：`origin` 为
> `https://github.com/lucas-luzj/LowCodePlatform`，权威分支 `main`。此前记录的
> `b6918452` 已由 Wave 0–2 提交覆盖：`6bdf4fc`（Wave 0–1）、`6db7ce5`（Wave 2）。
> 历史验收提交 `3a378c3` 及第 2 节中间提交不在该 `main` 可见链中，仅作为原验收
> 记录保留；当前有效证据以第 4 节 Wave 1–4 的实测与 GitHub Actions 运行结果为准。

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

- **重放输出脱敏**：原 BC-FIX-007 验收时未完成；当前 Wave 1 的 BC-FIX-008 已关闭，并覆盖首次响应与重放响应。
- **集成凭据粒度**：事件网关 v1 使用平台服务凭据，尚未拆分为按集成方独立凭据/签名。
- **定时器默认关闭**：生产需显式配置 `Workflow:Timers:BackgroundEnabled=true` 才会启用后台 Worker；未启用时仅能由运维通过管理端点手工触发。
- **实例管理角色码**：`bep_admin` / `workflow_admin` / `platform_admin` 为约定角色码，暂无角色管理 API 变更。
- **组件体系**：v1 仅内置白名单 + 可注入 verifier 的 `verified_package` 通道；无远程分发/真实签名校验；`c1-registry.test.ts`、`c1-renderer.test.ts` 经主控授权做了最小入口适配（非内置测试组件改走 `verified_package` + stub verifier，断言未弱化）。
- **CI 真实运行**：`.github/workflows/ci.yml` 已通过 YAML 解析与本地命令核验；当前 `origin` 为 GitHub，仍需推送后在 GitHub Actions 页面确认实际运行结果。
- **浏览器 E2E**：原 BC-FIX-007 验收时未接入；当前 Wave 1 已新增真实 Playwright `e2e` job 并纳入 `merge-gate`，GitHub 托管 runner 运行仍待推送确认。
- **主工作区未跟踪目录**：`docs/BC阶段审查整改任务书/`（外部审查分拆文档，非本轮产物）保留未动，由用户决定去留。

### BC-FIX-007B 补充（当前工作区）

本工作区新增独立 `e2e/` 与 `node e2e/scripts/run-e2e.mjs`：临时库只执行迁移
必需 001–009 及当前更高编号迁移，启动真实 Platform.Api/Vite，HTTP/SQL 种子后运行 Chromium，最后清理进程
与库。PC/移动、Operation 幂等、审批合法/非法路径和 403 无副作用均为真实
Playwright 断言；CI 的 `merge-gate` 已包含 `e2e`。

具体本地命令、用例数、耗时及环境限制见
`docs/acceptance/BC-FIX-007B-e2e-report.md`。未推送执行的 GitHub Actions 明确标记
为“未运行”，不借用本地结果冒充 Actions 结果。

### Wave 1 补充（BC-FIX-008 / 010 / 007B）

当前 `main@b691845` 工作区继续完成三项复核整改：

- **BC-FIX-008**：重放与 claim conflict 路径在同一事务内锁定目标并复核当前
  RecordScope；首次响应与重放均按当前字段读取策略投影；缺失/软删除目标拒绝。
- **BC-FIX-010**：新增迁移 010 与 durable `workflow.event_inbox`，持久化 payload，
  使用租约与可恢复状态机处理崩溃、重复投递和多 Worker；恢复固定使用 Workflow owner。
- **BC-FIX-007B**：真实 PostgreSQL 18 + Platform.Api + Chromium Playwright 4/4 通过，
  E2E 合计 24.1 秒，临时库与进程清理完成；CI 已包含 backend/frontend/e2e/merge-gate。
- **基线修复**：移除 Query Cursor 重复局部 payload 类型；Operation/Workflow/UI
  集成测试数据库统一应用当前迁移 010。

联合验证结果：

| 门禁 | 结果 |
|---|---|
| `dotnet build LowCodePlatform.sln --no-incremental -v q` | 0 警告 / 0 错误 |
| 13 个后端测试工程串行执行 | **1877 通过 / 0 失败 / 0 跳过** |
| 前端 typecheck / lint / test / build | 36 文件 / 333 测试通过 |
| `node e2e/scripts/run-e2e.mjs` | 4/4 通过；24.1 秒；清库与进程清理成功 |
| 最终独立 diff review | 无高置信度问题 |

GitHub Actions 首次真实运行、required status checks 与 branch protection 仍需推送后
在仓库设置中确认。

### Wave 2：Workflow 可靠性（BC-AUDIT-004 ~ 007）

在 Wave 1 durable event inbox 基础上，补齐统一恢复协议：

| 审计项 | 落地结果 |
|---|---|
| BC-AUDIT-004 事件持久化与恢复 | 未完成 inbox 由 Worker 自动扫描；崩溃后按 payload/event id 恢复；失去 wait 竞态的陈旧事件永久完成为忽略，不进入无限 Retry |
| BC-AUDIT-005 Timer 推进与恢复 | due/completed/expired Wait 均可重入；`Running` 且无当前步骤的实例从 definition entry 恢复；并发 Worker 仅一方推进 |
| BC-AUDIT-006 HumanTask 状态推进原子性 | 同实例 PostgreSQL advisory lock 串行化完成/拒绝/恢复；相同完成请求幂等，冲突输入仍拒绝；Operation 副作用按持久化的 step actor 恢复，避免跨 principal 重复执行 |
| BC-AUDIT-007 TaskParticipant 实例访问策略 | 当前受理人或候选审批人可只读关联实例；Resume/Cancel 仍要求发起人、部门负责人或管理员；转派后新受理人可读，原受理人仅因仍是候选人而保留读取 |

恢复/锁实现位于 `WorkflowRuntime` 与 `PostgresWorkflowStore`：

- 对同一实例使用事务级 `pg_try_advisory_xact_lock`，锁等待不占用连接池等待连接；
- Timer Worker 可恢复 `Running`、已终止但未推进的 Task/Wait、到期 Timer，以及可重试事件；
- 每个步骤开始前把 acting principal 写入 Workflow 上下文，崩溃恢复时恢复原 principal，
  保持 Operation principal-scoped idempotency 的一致性；
- 事件活跃租约期间，通用恢复扫描不会从 `Running` 状态并发推进同一事件。

故障与并发验收覆盖：

- 事件登记/Wait 更新/推进后崩溃与无重复投递自动恢复；
- 事件竞态失败方终结，不无限 Retry；
- Timer 已完成但推进前崩溃，两个 Worker 并发恢复仅执行一次 Operation；
- HumanTask 已完成但推进前崩溃，两个相同完成请求并发恢复仅执行一次 Operation；
- 新实例 `Running/current_step_id=NULL` 的入口恢复；
- Task candidate/assignee 只读实例；Resume/Cancel/跨部门/无关用户拒绝。

### Wave 3：工程质量（BC-AUDIT-008 ~ 010）

| 审计项 | 落地结果 | 证据 |
|---|---|---|
| BC-AUDIT-008 GitHub CI 工作流 | `.github/workflows/ci.yml` 随 `6bdf4fc` 提交并推送；GitHub Actions 真实运行全绿 | Run #1（`6bdf4fc`）：backend / frontend / e2e / merge-gate 均 success（run 52408647705）；Run #2（Wave 2 `6db7ce5`）：四项 success（run 52413542289）；Run #3（Wave 3–4 `374e933`）：四项 success |
| BC-AUDIT-009 Playwright 真实 E2E | `e2e/` 独立工程 + runner；真实 Chromium + `Platform.Api` + PostgreSQL 18；`tasks/active/BC-FIX-007B.yaml` 归档至 `tasks/completed/` | 本轮本地运行 `node e2e/scripts/run-e2e.mjs`：**4/4 通过**，测试阶段 11.5s，runner 总 24.4s；结束输出 `Dropped temporary database`、进程停止 |
| BC-AUDIT-010 文档/提交/任务状态统一 | README 修正 CI 与 E2E 描述；`docs/ci-gates.md` 已知限制更新；`BC-FIX-007B.yaml` 移入 completed；Phase D 两份文档显式标注“规划稿（未实施）” | 本轮提交 |

### Wave 4：独立终审（本轮实测）

| 检查项 | 结果 |
|---|---|
| `dotnet build LowCodePlatform.sln`（含 `TreatWarningsAsErrors`） | 0 警告 / 0 错误 |
| 后端全量测试（13 个测试工程，逐工程串行，真实 PG 18） | **1883 通过 / 0 失败 / 0 跳过** |
| 前端 `typecheck` / `lint` / `test` / `build` | 全部通过；`test` 36 文件 / 333 测试 |
| 真实浏览器 E2E | 4/4 通过（见 Wave 3） |
| 迁移 | `001`–`010` 共 10 个迁移；E2E runner 与集成测试均从空库按序执行通过 |
| 临时库清理 | 遗留清理后重跑 `Definition.IntegrationTests`（73 通过）残留为 0 |
| 架构依赖静态核查 | `Platform.Api` 不引用 `Npgsql`；`Authorization`/`Query` Infrastructure 互不引用；各模块 Infrastructure 仅引用他模块 `Contracts`（`BusinessData.Infrastructure → Definition.Application` 为既有允许项）；`ArchitectureBoundaryTests` 随全量通过 |
| 契约一致性 | `Definition.ContractTests` 19 通过；契约冻结文件未在本轮改动 |

逐工程测试明细（通过数）：

| 工程 | 通过 |
|---|---|
| Authorization.UnitTests | 162 |
| BusinessData.IntegrationTests | 74 |
| BusinessData.UnitTests | 185 |
| Definition.ContractTests | 19 |
| Definition.IntegrationTests | 73 |
| Definition.UnitTests | 558 |
| Operation.IntegrationTests | 89 |
| Operation.UnitTests | 312 |
| Query.IntegrationTests | 53 |
| Query.UnitTests | 219 |
| Ui.IntegrationTests | 14 |
| Workflow.IntegrationTests | 42 |
| Workflow.UnitTests | 83 |

未关闭项与保留取舍：

- 无未解决的 P1；P2 项（P2-01 任务参与者实例访问、P2-02 CI 落地、P2-03 真实 E2E）均已闭环。
- 非阻断残留（P3，建议下一阶段处理）：共享 `src/frontend/src/shared/api-client/api-client.ts` 仍保留可选 `getApiKey → X-Api-Key` 头路径；app-shell 运行时已统一使用 `Authorization: Bearer`，后端不识别 `X-Api-Key`（缺 Bearer 即 401，fail-closed），且无生产调用方传入该选项，仅部分前端测试仍断言该头。本轮未改动以控制范围。
- 保留的已知设计取舍：BEP `Parallel` 为逻辑并行、Workflow 执行 Operation 未传 `expected_version`、`verified_package` 组件真实签名与密钥管理不在 v1、Outbox 与 Workflow Timer 后台默认关闭、组件仅内置白名单。
