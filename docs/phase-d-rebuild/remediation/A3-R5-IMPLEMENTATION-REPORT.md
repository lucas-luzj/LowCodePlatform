# A3-R5 Stage B 实施报告（待验证）

**任务编号：** A3-R5  
**实施分支：** `fix/a3-r5-department-context`  
**基线分支：** `fix/d6-s1-e2e-operation`  
**Draft PR：** https://github.com/lucas-luzj/LowCodePlatform/pull/2  
**状态：** IMPLEMENTED — VALIDATION PENDING  
**报告日期：** 2026-12-31

## 1. 实施范围

本分支按负责人已批准的补充裁决处理部门上下文安全与内部策略版本约束；未实施 `application.discover` 性能优化。

### 1.1 部门上下文校验

- 在 `ResourceAuthorizationRegistry` 增加唯一纯函数 `ValidateDepartmentContext(principal, nowUtc, out errorMessage)`。
- 活动部门为空时上下文合法；非空活动部门必须非空 Guid、存在于成员集合，并处于有效时间窗 `[ValidFrom, ValidTo)`。
- `DefaultResourceAuthorizationPdp`、`ResourcePolicyEvaluator` 和 `DefaultAuthorizationService` 缓存资格入口统一调用该函数。
- 无效部门上下文返回 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`；缓存入口在读取 revision 和缓存前拦截，并委托 PDP 保留审计路径。

### 1.2 目录层收口

- `PostgresPrincipalDirectory` 不再读取旧 `auth.principal.department_id` 作为成员回退来源。
- `InMemoryPrincipalDirectory` 删除空成员列表的旧字段回退，并按 `ValidFrom/ValidTo` 过滤成员。
- Migration 005 历史回填与同步触发器未修改。

### 1.3 ExpectedRevision

- 三个内部 Command 的 `ExpectedRevision` 已改为非空 `long`。
- 应用服务和 Store 对负数版本返回既有 `PolicyInvalid`（422）；版本不匹配仍为 `PolicyConflict`（409）。
- HTTP Request DTO 继续使用 `long?`，保持缺失/null/负数 HTTP 400 的既有校验。

## 2. 测试变更

新增或调整：

- `DefaultResourceAuthorizationPdpTests`：空成员、成员不匹配、过期、尚未生效；直接 evaluator 与 PDP 均失败关闭；预热 Permit 后以无效部门上下文请求，不能复用缓存 Permit。
- `InMemoryPrincipalDirectoryTests`：空成员不能使用旧活动部门回退；过期成员不能被选择。
- `PostgresPrincipalDirectoryTests`：删除成员表记录后，旧 principal.department_id 不得重新合成成员。
- `ResourcePolicyManagementServiceTests`：Create/Update/Revoke 负数版本均返回 422 且不改变数据。
- `PostgresResourcePolicyStoreTests`：真实 PostgreSQL Create/Update/Revoke 负数版本拒绝且 revision/audit/策略数据无副作用。

## 3. 验证状态

**CI 第一次运行（Run #11，commit `ccb3a506`）已结束，结果为 failure；失败原因是新增 PostgreSQL 目录测试缺少 `using Npgsql;`，导致 `NpgsqlCommand` 类型无法解析。该编译问题已在后续提交 `398e0d2` 修复。**

本次第一次运行中，frontend 与 e2e job 均成功；backend 在构建阶段失败，因此后端测试尚未执行。随后第二次运行（Run #12，commit `0abf3b0`）已通过构建（0 warning / 0 error）、前端全部检查及真实 API + Playwright E2E；但 Authorization.UnitTests 报告 8 failed / 291 passed。8 项失败均由测试辅助方法 `SeedPolicyAsync` 在每次创建策略时仍固定传入 `ExpectedRevision=0` 引起：第二次及后续 mutation 的当前 revision 已递增，因而正确触发 PolicyConflict。该测试辅助方法已在后续提交 `8b169ef` 修正为先读取当前 revision 再创建策略。**仍必须对最新分支重新运行完整 CI；Run #12 不能视为通过。**

已确认仓库 `.github/workflows/ci.yml` 的自动触发配置仅对目标分支 `main/master` 的 push/PR 生效；当前 Draft PR #2 目标为 `fix/d6-s1-e2e-operation`，因此未自动触发 CI。

需要在 GitHub Actions 页面选择 CI workflow，使用 `workflow_dispatch`，将分支设为 `fix/a3-r5-department-context`，执行完整流水线。若用户界面不可用，需要负责人授权后再调整 CI 触发配置。

必须通过：

1. `dotnet build LowCodePlatform.sln --no-incremental -v q`，0 warning / 0 error。
2. 全部后端测试工程串行执行，含真实 PostgreSQL 测试。
3. 前端 typecheck、lint、test、build。
4. 真实 Platform.Api + Playwright E2E。
5. 独立审查确认无 P0/P1。

## 4. 未完成事项与合并门禁

- 尚无 CI 结果，不能声称构建或测试通过。
- 尚未完成独立审查。
- 尚未批准合并；PR 保持 Draft。
- 不修改 `application.discover` 性能与审计语义。
- 不合并到 main，不改写共享历史。
