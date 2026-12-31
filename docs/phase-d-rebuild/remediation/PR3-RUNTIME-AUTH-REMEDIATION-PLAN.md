> **历史方案归档（2027-01-01）**
>
> 原始文档来自已关闭且未合并的 PR #5 分支。原文中的“实施中 / merge blocked”状态仅反映 2026-12-31 当时情况，不是当前状态。将这份方案保留在 main，避免删除旧分支时丢失审查范围和待办背景。
>
> 已在当前 main 核实落地的修复：
> - 非活动业务主体：`AdminIdentity.RequireBusinessPrincipalContext` 在主线拒绝 inactive principal；`RuntimeInactivePrincipalTests` 使用 `[PostgresFact]`。
> - 归档应用：`RecordIdentityResolver.GetApplicationAsync` 仅允许 `Status == "active"`。
> - Operation/BEP 字段用途授权：参见 `docs/remediation/P0-FIELD-AUTH/SECURITY-FIX-REPORT.md` 与 `docs/phase-d-rebuild/remediation/D7-S1-SECURITY-REVIEW.md`。
> - A3 应用/页面资源授权：以 main 当前的 `auth.resource_policy` / `ResourceApplicationAccessEvaluator` 和对应真实 PostgreSQL 集成测试为准。
>
> 原始 PR #5 中剩余条目不得自动视为已完成。尤其是审计语义、缓存修订与失效、应用状态对所有运行时入口的一致执行、Operation/Query/BEP/Workflow 应用级授权覆盖、关系端点行范围和字段投影等，仍须按当前 main 逐项验证并纳入 D 阶段 R2/R3/R4 验收；不得直接照搬旧计划中的代码位置或测试状态。
>
> 当前开发规则：项目负责人已确定单人开发期只使用 main，不再用 feature 分支和 PR；正式发布后再恢复完整分支/PR 流程。
---

# PR #3 Runtime Authorization Remediation Plan

**Status:** Implementation in progress; merge blocked.
**Baseline:** PR #3 review target `db0a9f059b2a1e9b98c30b61cb21e7876e6dc022`.
**Branch:** `security/pr3-runtime-authorization-remediation`.
**Source:** Independent read-only review delivered on 2026-12-31. Findings are treated as hypotheses until each is reproduced against code/tests, then fixed or explicitly disproved.

## 1. Blocking findings

### R0 / P0 — Legacy record and relationship runtime paths bypass authorization

Affected:
- `RuntimeRecordEndpoints` and `RuntimeRelationEndpoints`
- `BusinessDataRuntime`
- business execution context and authorization integration

Required outcome:
1. Reject inactive and bootstrap principals at every business runtime boundary.
2. Enforce application status and A3 `application.access` before entity/relationship data access.
3. Enforce entity-level `IAuthorizationPdp` for each entity read/write action.
4. For record reads, enforce `RecordScope` before returning data and apply `IFieldAccessEvaluator.ProjectReadableData` before serialization.
5. For relation listing, authorize both source and target records against their respective entity policies/scopes; do not disclose links to records the caller cannot access.
6. Apply equivalent authorization to legacy create/update/delete/relation mutation paths if enabled. Default-deny when principal, policy, or required authorization context is absent.
7. Add real HTTP + PostgreSQL integration tests for inactive principal, no entity policy, cross-application/record scope, Hidden/Masked fields, and relation endpoint leakage.

No temporary unconditional allow, caller-provided identity, or post-response masking is acceptable.

### R1 / P1 — Archived applications remain usable

Required outcome:
1. Define one runtime rule: only application status `active` is available to business runtime.
2. Apply it consistently to discover, UI read/interact, Query, BusinessData records/relations, Operation, BEP and Workflow entry points.
3. Filter archived applications from discover results even if an old discover policy permits them.
4. Invalidate A3 application decision cache on status changes (existing invalidation must be retained and tested).
5. Add end-to-end tests that archive an application and verify all runtime surfaces fail closed, while management access remains available as specified.

### R2 / P1 — Entity/Query/Operation/BEP/Workflow do not enforce application.access

Required outcome:
1. Evaluate `application.access` independently before entity/operation/workflow execution.
2. Entity policy Permit must never imply application access.
3. Explicit application-level Deny and missing policy must reject before data reads, idempotency reads, execution creation, or workflow side effects.
4. Integrate the existing `IApplicationAccessEvaluator` into actual runtime call paths; do not leave it as dead registration.
5. Cover Query, record CRUD, Operation, BEP and Workflow using real HTTP integration tests: entity Permit + no app policy => 403; entity Permit + explicit app Deny => 403; app Permit + entity Deny => 403.

## 2. Important P2 follow-ups

- Audit event mapping: distinguish discover/admin/design/publish; PUT-to-revoked must emit revoke semantics; high-risk authorization must fail closed if audit dependency is absent or persistence fails.
- Correlation ID length: align request validation and database column width, with 100/101/128 boundary tests.
- Migration 005: prevent the legacy department sync trigger from reactivating a disabled membership; retain historical backfill semantics and add real PostgreSQL regression coverage.
- Cache: document the accepted policy-revision TOCTOU semantics or implement a version fence; add bounded eviction/TTL and tests if consistent with the approved cache contract.
- Replace tests that do not actually exercise the claimed cache-hit branch; add expiry-after-warmup tests and runtime-level application/archived tests.
- Align InMemory/PostgreSQL ExpectedRevision 404/409 ordering.

## 3. Execution order and gates

1. **R0 containment and implementation:** secure BusinessData record/relation runtime, with application and entity checks plus row/field filtering.
2. **R1/R2 shared application runtime gate:** apply status + application.access consistently to every runtime entry point.
3. **Integration coverage:** use real PostgreSQL and HTTP; do not replace end-to-end behavior with mocks.
4. **P2 fixes:** implement the audit, correlation, migration trigger and cache/test corrections in separately reviewable commits.
5. **Full validation:** Clean Baseline; all backend test projects serially; frontend typecheck/lint/tests/build; real API Playwright E2E; GitHub Actions all green.
6. **Independent re-review:** re-review the final head against every finding in the supplied report. No P0/P1 may remain open.
7. **Merge:** only after all gates and review pass. PR #3 remains unmerged until then.

## 4. Scope controls

- Preserve frozen protocol documents and A3 resource-policy semantics.
- Do not infer Entity Permit from application Permit or vice versa.
- Do not silently change the meaning of `application.access`, `application.discover`, or `page.read`.
- Do not remove tests, weaken assertions, or substitute mocks for real persistence/runtime tests.
- If a finding cannot be fixed without a protocol/architecture decision, stop that subtask, document the exact decision required, and keep the merge blocked.
