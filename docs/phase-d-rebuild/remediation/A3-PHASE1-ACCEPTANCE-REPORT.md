# A3 统一资源授权模型与协议（A3-R1 ～ A3-R4）验收报告

**规范编号：** `A3-RESOURCE-AUTH-SPEC-001`（v1.0.0，全文 §0–§22）
**分支：** `fix/d6-s1-e2e-operation`
**基线提交：** `dc1f7fd`（及本次 A3-R1～R4 全量合规收尾改动）
**日期：** 2026-12-31
**验收结论：** **A3-R1 ～ A3-R4 全部完成，G1–G11 全绿通过（无历史兼容遗留，已全部对齐最新规范）。**

---

## 1. A3-R1 ～ A3-R4 完成度总览

| 阶段 | 核心交付 | 状态 |
|---|---|---|
| **A3-R1**：Contracts / Schema / 向量 | `Authorization.Contracts` 模型与接口、`ResourceAuthorizationRegistry`、2 个 JSON Schema（`resource-policy`、`resource-authorization-audit`）、14 条正负向量、`AuthorizationSchemaTests`；ReasonCode 全部统一为 §16.1 标准 11 项；401 统一为 `AUTH_UNAUTHORIZED` | **DONE** |
| **A3-R2**：PDP / 持久化 / 审计 / 缓存 | 迁移 `011_a3_resource_authorization.sql`、`PostgresResourcePolicyStore`（快照读/行锁/原子审计/软撤销）、`ResourcePolicyEvaluator`（Deny Overrides/Ordinal 精确匹配/禁通配/部门范围）、§15.1 标准审计事件名、§15.3 高风险动作审计失败 fail-closed、区分 `POLICY_STORE_UNAVAILABLE` 与 `POLICY_REVISION_UNAVAILABLE`、§14.8 写操作强制 `expected_revision`、删除过时 `FailClosedApplicationAccessEvaluator` | **DONE** |
| **A3-R3**：Application / Page 接入 | `application.access` / `discover`（`GET /api/v1/runtime/applications`）/ `admin`（`PUT /api/v1/management/applications/{applicationCode}` + 缓存失效）、`page.read` / `interact`（`POST /api/v1/runtime/applications/{applicationCode}/ui-definitions/{pageId}/interact/authorize`）/ `design` / `publish`、§14 四个管理端策略 API | **DONE** |
| **A3-R4**：安全回归与 G1–G11 核对 | 后端 14 工程串行 **2,189/2,189** 通过、前端 `typecheck`/`lint`/**338/338** 通过、Playwright 真实浏览器 E2E **5/5** 通过（含防探测与 `forbidden` 状态）、`check-clean-baseline.ps1` OK | **DONE** |

---

## 2. G1–G11 Gate 逐项核对（§20）

| Gate | 内容 | 证据 / 验证 | 结论 |
|---|---|---|---|
| **G1** | Contracts | `Authorization.Contracts`、11 个 §16.1 ReasonCode、10 个 §15.1 审计事件、`AUTH_UNAUTHORIZED` 统一 | PASS |
| **G2** | Schema | `011_a3_resource_authorization.sql` + `definitions/schemas/authorization/*.schema.json` + `AuthorizationSchemaTests`（正负向量全过） | PASS |
| **G3** | PDP | `DefaultResourceAuthorizationPdpTests`（默认拒绝/Deny Overrides/非法资源动作/异常 fail-closed/高风险审计失败 fail-closed/`POLICY_REVISION_UNAVAILABLE`） | PASS |
| **G4** | PostgreSQL | `PostgresResourcePolicyStoreTests` + `AuthorizationMigrationTests`（快照一致性/唯一约束 `NULLS NOT DISTINCT`/行锁/409/软撤销/原子审计） | PASS |
| **G5** | Application | `application.access` / `application.discover` / `application.admin` 独立校验、无 bootstrap 绕过、应用更新失效缓存 | PASS |
| **G6** | Page | `page.read` / `page.interact` / `page.design` / `page.publish` 独立校验、未发布统一 `404 UI_DEFINITION_NOT_PUBLISHED` | PASS |
| **G7** | Cross-App | `UiDefinitionApiTests` + `ResourcePolicyApiTests`（跨应用策略修改/撤销返回 404，跨应用访问拒绝 403 且无存在性泄漏） | PASS |
| **G8** | Department | `exact_department` 与 `global` 部门上下文校验、`ActiveDepartmentId` 服务端解析、部门不匹配返回 `NotApplicable` | PASS |
| **G9** | Cache | 8 维缓存键（含 SHA-256 `EffectiveRoleRevision` 与 DB `PolicyRevision`）、高风险绕过、撤销与应用更新立即失效 | PASS |
| **G10** | Regression | 后端 14 工程 2,189/2,189（Entity/Query/Operation/Workflow/Definition/BusinessData/UI/Protocol 零回归）、前端 338/338、Playwright E2E 5/5 | PASS |
| **G11** | Security Review | 全仓复扫无旧 `"UNAUTHORIZED"`、`FailClosedApplicationAccessEvaluator`、旧 ReasonCode 或旧审计事件名残留；无 Entity 语义改动；无通配符/优先级绕过 | PASS |

---

## 3. 验证命令与结果

- `dotnet build LowCodePlatform.sln -v q --nologo`：**0 警告 0 错误**
- `scripts/check-clean-baseline.ps1`：**CLEAN-BASELINE CHECK: OK**
- 后端 14 个测试工程串行执行：**2,189 通过 / 0 失败 / 0 跳过**
  - `Authorization.UnitTests`: 294 | `BusinessData.UnitTests`: 196 | `BusinessData.IntegrationTests`: 87
  - `Definition.ContractTests`: 19 | `Definition.UnitTests`: 558 | `Definition.IntegrationTests`: 82（含 35 条管理端路由鉴权矩阵）
  - `Operation.UnitTests`: 329 | `Operation.IntegrationTests`: 130 | `Protocol.ContractTests`: 17（含新增 `AuthorizationSchemaTests`）
  - `Query.UnitTests`: 233 | `Query.IntegrationTests`: 76 | `Ui.IntegrationTests`: 43
  - `Workflow.UnitTests`: 83 | `Workflow.IntegrationTests`: 42
- 前端 `typecheck` / `lint` / `vitest`：**37 文件 338 通过**（上一轮验证后未再修改 `src/frontend/`）
- 真实浏览器 Playwright E2E（`node e2e/scripts/run-e2e.mjs`）：迁移 001–011 全量应用并清理，**5 passed（11.1s / 总计 22.6s）**

---

## 4. 外部与非本规范范围说明

1. **远程 CI / PR**：本机未安装 `gh` CLI，GitHub Actions 流水线（`backend`/`frontend`/`e2e`/`merge-gate`）与 PR 合并需在 GitHub 网页端执行确认。
2. **外部身份管理触发器（§10.3）**：仓库目前尚无用户/角色/部门成员管理的写入端点；`IResourceAuthorizationCache` 已暴露 `InvalidatePrincipal` / `InvalidateApplication` / `InvalidateAll`，且新接入的 `PUT /api/v1/management/applications/{applicationCode}` 已调用 `InvalidateApplication`。未来身份管理端点上线时须同步调用对应失效方法。
3. **非 Phase 1 范围**：Entity 授权重构、不可变 Permission Definition 发布系统（`REM-BDM-012`）、不可变 UI 发布工件（`REM-UI-006`）、`compute`/`export` 用途扩展（`REM-CF-008/011`、`REM-EX-003/004`）仍属各自后续工作包，本阶段保持严格隔离未修改。
