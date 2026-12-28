# 阶段 B 集成验收报告

- **阶段**：B-5（阶段 B 贯穿集成验收：Operation Runtime / 规则与审计 Outbox / BEP / Workflow + HumanTask）
- **契约基线**：`operation-contract/1.0.0`、`workflow-contract/1.0.0`（上游：`definition-contract/1.0.0`、`business-data-contract/1.0.0`、`authorization-contract/1.0.0`、`bqm-query-contract/1.0.0`）
- **运行环境**：Windows 11 / `.NET SDK 11.0.101` / 目标框架 `net10.0` / 本机 PostgreSQL 18（无 Docker）
- **验收日期**：2026-12-28
- **准入结论**：**GO — B-1 ~ B-5 全部验收项通过，允许进入 C 阶段收口/纵向集成（C 阶段前端产物未合并进本报告）**

---

## 1. 阶段范围与交付物

| 子阶段 | 范围 | 关键交付物 |
|---|---|---|
| B-1 | 同步单聚合 Operation 执行器（授权、前置条件、状态转换、并发、幂等、事务、审计、Outbox） | `Modules/Operation/Operation.{Contracts,Domain,Application,Infrastructure}`、`operation.*` 表（006 迁移） |
| B-2 | 受限类型化规则表达式、规则阶段与版本锁定、强审计/脱敏、Outbox 租约/重试/死信 | `Operation.Domain/Rules/**`、`Operation.Application/Services/OperationRuntime.cs`、`PostgresOperationAuditStore`、`PostgresOutboxDispatcher`、审计/Outbox 管理 API |
| B-3 | BEP 受约束 DAG（Read/Compute/Decision/Operation/Parallel/Join/End）、检查点与恢复、超时与预算 | `Operation.Domain/Bep/**`、`Operation.Application/Bep/BepRuntime.cs`、`PostgresBepStore`、BEP 管理与运行时 API |
| B-4 | Workflow 版本锁定、HumanTask 生命周期与授权、Timer/EventWait、补偿/人工恢复、显式迁移 | `Modules/Workflow/**`、`workflow.*` 表、Workflow 运行时/任务 API |
| B-5 | 真实 PG 18 销售订单贯穿 E2E 与验收报告 | `tests/Operation.IntegrationTests/Acceptance/B5PhaseBEndToEndTests.cs`、本报告 |

**B5-01 变更清单**：
- 新增 `tests/Operation.IntegrationTests/Acceptance/B5PhaseBEndToEndTests.cs`（真实 PG 18、WebApplicationFactory<Program>、临时库 001→006 迁移、HTTP 全链路）。
- 新增 `docs/acceptance/B-acceptance-report.md`（本报告）。
- **生产代码零改动**：审查 `Platform.Api/Program.cs`、`Endpoints/{Operation,Bep,Workflow}Endpoints.cs`、`ExceptionHandlingMiddleware.cs` 后未发现 B5 链路所需的最小接线缺陷；BEP 执行/实例查询、Workflow 启动/认领/完成、Operation 执行与管理端点均已在 `Program.cs` 正确映射并实测可达。未修改 `database/migrations/**`、`definitions/**`、A1/A2/A3 模块、前端、解决方案文件或其他测试工程。

---

## 2. 构建与测试结果

| 门禁项 | 结果 |
|---|---|
| `dotnet build LowCodePlatform.sln -v q` | **0 警告 / 0 错误**（55 个工程） |
| `dotnet build LowCodePlatform.sln --no-incremental -v q` | **0 警告 / 0 错误**（22.75 s） |
| 新增 B5 测试：`dotnet test tests/Operation.IntegrationTests/Operation.IntegrationTests.csproj --no-build --filter "FullyQualifiedName~B5PhaseBEndToEndTests"`（PG 18） | **1 通过 / 0 失败 / 0 跳过**（23.7 s） |
| `dotnet test tests/Operation.IntegrationTests/Operation.IntegrationTests.csproj --no-build`（PG 18） | **56 通过 / 0 失败 / 0 跳过**（2 m 29 s） |
| `dotnet test tests/Workflow.IntegrationTests/Workflow.IntegrationTests.csproj --no-build`（PG 18） | **15 通过 / 0 失败 / 0 跳过**（2 m 17 s） |
| 全量 `dotnet test LowCodePlatform.sln --no-build`（PG 18，连续两次） | **1761 通过 / 0 失败 / 0 跳过**（退出码 0，约 3 m 56 s） |
| 临时库清理（`pg_database WHERE datname LIKE 'lowcode_test_%'`） | **0 残留**（清理历史残留后，全量重跑结束实测 0） |

分项目明细（真实运行统计）：

| 测试工程 | 通过数 |
|---|---|
| `Definition.ContractTests` | 19 |
| `Definition.UnitTests` | 558 |
| `Definition.IntegrationTests`（PG 18） | 73 |
| `BusinessData.UnitTests` | 185 |
| `BusinessData.IntegrationTests`（PG 18） | 74 |
| `Authorization.UnitTests` | 124 |
| `Query.UnitTests` | 219 |
| `Query.IntegrationTests`（PG 18） | 53 |
| `Operation.UnitTests` | 288 |
| `Operation.IntegrationTests`（PG 18） | 56（含 B5-01 新增 1 条） |
| `Workflow.UnitTests` | 83 |
| `Workflow.IntegrationTests`（PG 18） | 15 |
| `Ui.IntegrationTests`（PG 18，迁移 001→007） | 14 |
| **合计** | **1761** |

说明：所有集成测试均通过 `PG_TEST_CONNECTION_STRING` 直连本机 PostgreSQL 18 真实执行，临时库由各测试基类创建并在 `DisposeAsync` 中以 `DROP DATABASE ... WITH (FORCE)` 清理；全量运行后 `lowcode_test_%` 残留为 0。未使用 Mock 替代 PG 集成测试。

---

## 3. B-1 ~ B-5 验收标准与测试映射

### B-1 Operation 基础执行器

| 验收项 | 覆盖测试 |
|---|---|
| 1. 未发布 Operation 不可执行 | `B1_01_UnpublishedOperation_CannotBeExecuted` |
| 2. 输入 Schema 非法拒绝且无业务变化 | `B1_02_InvalidInput_RejectedWithNoBusinessChange` |
| 3. 无授权拒绝且无部分写入 | `B1_03_UnauthorizedPrincipal_RejectedWithNoPartialWrites`、`B5_...`（viewer 执行返回 403 且无 execution/audit/outbox 行） |
| 4. 前置条件失败返回 `Rejected` | `B1_04_PreconditionFailure_ReturnsRejectedWithoutTechnicalFailure` |
| 5. 状态机非法转换拒绝 | `B1_05_InvalidStateTransition_ReturnsRejected`、`B5_...`（Order3 二次提交返回 `OPERATION_STATE_TRANSITION_INVALID`） |
| 6. 并发版本冲突明确返回 409 | `B1_06_ConcurrencyVersionMismatch_Returns409WithoutOverwrite`、`B5_...`（`expected_version=2` 冲突且无写入） |
| 7. 同 key 同输入只产生一次业务变更 | `B1_07_SameKeySameInput_ReplaysAndProducesSingleEffect`、`B5_...`（同 key 重放 `idempotency_replayed=true`，行数不变） |
| 8. 同 key 不同输入拒绝 | `B1_08_SameKeyDifferentInput_Returns409Conflict`、`B5_...`（409 `OPERATION_IDEMPOTENCY_CONFLICT`） |
| 9. 并发 20 个相同幂等请求 | `B1_09_ConcurrentSameIdempotencyKey_OnlyOneExecutes` |
| 10. 业务/审计/Outbox/提交前故障注入均无部分提交 | `B1_10_FaultInjection_RollsBackAllWrites`、`B2_08_StrongAuditFailureRollsBackBusinessTransaction` |
| 11. Application 不依赖 Npgsql，数据库访问仅在 Infrastructure | `B1_11_OperationApplication_DoesNotReferenceNpgsqlOrBusinessDataInfrastructure`、`B1_11_OperationInfrastructure_DoesNotReferenceBusinessDataInfrastructure`、`ArchitectureBoundaryTests` |
| 12. 全量测试通过、A1/A2/A3 零回归 | 全量 1761/1761 通过 |

### B-2 规则、状态转换、审计与 Outbox

| 验收项 | 覆盖测试 |
|---|---|
| 1. 类型不匹配在发布/编译期诊断 | `B2_01_TypeMismatchDiagnosedAtPublishAndNotCoercedAtRuntime`、`Operation.UnitTests` 类型检查/契约测试 |
| 2. Null/Missing/Unknown 真值表完整单测 | `Operation.UnitTests/Rules/RuleEngineB2Tests.cs`（TruthTable_*、Evaluator_ShouldImplementThreeValuedLogic...） |
| 3. 表达式不能调用任意文件/网络/反射/动态代码 | `Operation.UnitTests` 白名单与 AST 测试（`FunctionWhitelist_ShouldContainExactlyTheControlledPureFunctions`、`Parser_ShouldNeverExecuteArbitraryExpressionStrings`） |
| 4. 资源超限稳定错误码 | `B2_02_BudgetExceededReturns422AndRollsBack`、`RuleBudgetExceeded_Returns422AndRollsBack`、`Budget_ShouldReject...` |
| 5. 规则版本可从审计还原 | `B2_03_RulePhasesExecuteInOrderAndRuleVersionsRestoreFromAudit` |
| 6. 非法转换拒绝；合法转换并发只成功一次 | `B2_04_ConcurrentLegalTransitionWithVersionPolicy_OnlyOneSucceeds`、`B2_04_ConcurrentLegalTransitionWithoutVersionPolicy_OnlyOneSucceedsOthersRejected` |
| 7. 审计字段完整、敏感值脱敏 | `B2_05_SensitiveFieldsMaskedRecursivelyAndRawValuesNeverPersisted`、`B2_05_AuditQueryStoreAndApi_FilterAndPaginate`、`B5_...`（`customer_id`/`total_amount` 在 audit payload 中替换为 `***`） |
| 8. 强审计失败回滚业务事务 | `B2_08_StrongAuditFailureRollsBackBusinessTransaction` |
| 9. Outbox 与业务变更原子提交 | `B2_09_OutboxEventCommittedAtomicallyWithBusinessChange` |
| 10. Dispatcher 崩溃重启继续投递 | `B2_10_DispatcherCrashSimulation_RestartContinuesDeliveryWithoutLoss`、`B2_10_DispatcherLeaseExpiry_AnotherWorkerTakesOver` |
| 11. 重复投递消费者幂等 | `B2_11_DuplicateDelivery_ConsumerIdempotentByStableEventId` |
| 12. 不可重试/达到上限进入死信并可人工处置 | `B2_12_DispatcherNonRetryableFailure_DeadLettersImmediatelyAndIsNeverRetried`、`B2_12_DispatcherRetryableFailureReachingMaxAttempts_DeadLetters`、`B2_12_DeadLetterEvent_IsRetrievableForManualHandlingViaApi`、`B2_06_ManagementOutboxEndpoints_DispatchAndList` |

### B-3 BEP 受约束执行图

| 验收项 | 覆盖测试 |
|---|---|
| 1. 环/悬空/重复/不可达节点拒绝并诊断 | `Bep_Publish_ShouldRejectInvalidGraphsWithDiagnostics`、`Operation.UnitTests/Bep/BepGraphTests.cs` |
| 2. 端口类型不匹配不可发布 | `Bep_Publish_ShouldRejectPortTypeMismatchAndMissingJoinPolicy` |
| 3. DAG 执行顺序确定可复现 | `Bep_DagExecutionOrder_ShouldBeDeterministicAndReproducible` |
| 4. Decision 只走声明边 | `Bep_Decision_ShouldOnlyFollowDeclaredMatchingEdge`、`Bep_Decision_NoMatchingEdge_ShouldFailWithStableCode` |
| 5. Parallel/Join 全部策略与失败传播 | `Bep_ParallelJoin_AllPolicy_ShouldPropagateBranchFailure`、`Bep_ParallelJoin_AnyPolicy_ShouldSucceedWithOneBranchAndFailWhenAllFail` |
| 6. 节点失败实例状态准确、已完成节点不重复执行 | `Bep_FailedNode_ShouldStopInstanceWithAccurateStateAndSkippedRemainder`、`Bep_OperationNode_Rejected_ShouldRejectInstanceAndStop` |
| 7. Operation 节点恢复不产生重复副作用 | `Bep_OperationNode_Resume_ShouldReuseIdempotencyKeyWithoutDuplicateSideEffects` |
| 8. 进程终止后可从持久化状态恢复 | `Bep_ProcessTermination_ResumeShouldSkipCompletedNodesAndContinue` |
| 9. 节点超时与全局预算生效 | `Bep_NodeTimeout_And_GlobalBudget_ShouldFailWithStableCodes` |
| 10. 执行轨迹按实例 ID 查询诊断 | `Bep_GetInstance_ShouldReturnTrajectoryByInstanceId`、`B5_...`（HTTP `POST .../beps/{bepId}/execute` + `GET /api/v1/runtime/bep-instances/{id}` 返回 9 节点完整轨迹） |

### B-4 Workflow Runtime 与 HumanTask

| 验收项 | 覆盖测试 |
|---|---|
| 1. 启动锁定 Definition 版本 | `B4_01_Start_RecordsAndLocksDefinitionVersion` |
| 2. 发布新版本不改变旧实例路径 | `B4_02_PublishNewVersion_DoesNotChangeRunningInstancePath` |
| 3. 非候选人不能认领；无权限不能完成 | `B4_03_UnauthorizedPrincipal_CannotClaimOrCompleteTask`、`B5_...`（outsider 认领返回 403 `WORKFLOW_FORBIDDEN`） |
| 4. 并发认领只有一个成功 | `B4_04_ConcurrentClaim_OnlyOneSucceeds` |
| 5. 完成任务校验输入 Schema 与状态 | `B4_05_CompleteTask_ValidatesInputSchemaAndState` |
| 6. 已完成/已取消任务不能再次完成 | `B4_06_CompletedOrCancelledTask_CannotCompleteAgain` |
| 7. 到期任务 Expired / 超时路径 | `B4_07_DueTaskExpiresAndTriggersTimeoutPath`、`B4_07b_TimerAndEventWaitTimeouts_AreProcessed` |
| 8. 重启后 Timer/Wait/EventWait 状态不丢失 | `B4_08_ServiceRestart_PreservesWaitStateAndResumes` |
| 9. 重复事件不重复推进流程 | `B4_09_DuplicateEvent_DoesNotAdvanceTwice` |
| 10. 补偿失败进入人工恢复并保留诊断 | `B4_10_CompensationFailure_EntersManualRecoveryWithDiagnostics` |
| 11. 迁移无显式批准不得执行 | `B4_11_Migration_RequiresExplicitApprovalAndCompatibility` |
| 12. 流程轨迹可追踪 Operation 执行/审计/事件 | `B4_12_Trace_ToOperationExecutionAuditAndEvents`、`B5_...`（`_workflow.operation_executions.approve_order` 关联 execution/audit/outbox） |

### B-5 贯穿业务样例（销售订单 E2E）

`B5_SalesOrder_EndToEnd_Import_Records_Operation_Bep_Workflow_And_Guards`（真实 PG 18、临时库迁移 001→006、`WebApplicationFactory<Program>`）覆盖：

1. **a) 定义导入与发布**：Admin Key 导入 `definitions/applications/sales-demo` 8 文件，发布 4 实体 + 3 关系。
2. **b) 授权种子**：`auth.department`、`auth.role`（`sales_rep` / `sales_manager` / `viewer`）、主体与成员关系（manager 含 `is_manager=true`）、`sales_order` permit 策略（`record_scope=all`）。
3. **c) 业务主体运行时记录**：`sales_rep` 通过 `/api/v1/runtime/applications/sales_demo/entities/{entity}/records` 创建 customer 与 3 张 draft `sales_order`（`total_amount` 为 Decimal `money` 对象）。
4. **d) Operation 管理端注册发布**：`submit_sales_order`（draft→submitted、`domain_events`、幂等 required、并发 `version`、审计敏感字段 `customer_id`/`total_amount`）与 `approve_sales_order`（submitted→approved、幂等 required、并发 none、审计敏感字段）。
5. **e) BEP 运行时**：`Read → Compute → Decision → Parallel → (Compute, Compute) → Join(all) → Operation(submit_sales_order) → End`；HTTP 执行返回 `Succeeded`、9 节点轨迹完整；`GET /api/v1/runtime/bep-instances/{id}` 可查；Order1 变为 submitted（version 2）；execution/audit/outbox（`sales_order.submitted`）落库。
6. **f) Workflow 运行时**：`human_task`（候选角色 `sales_manager`、`due_seconds=3600`、输入 Schema 校验 decision）→ `operation`（`approve_sales_order`）→ `end`；`sales_rep` 启动 workflow 后 Order2 先提交，manager 通过 HTTP `claim` / `complete` 完成任务；流程 `Completed`、任务 `Completed`、Order2 变为 approved（version 3），`approve_order` 的 execution/audit/outbox（`sales_order.approved`）可通过实例 context 追溯。
7. **g) 幂等/并发/失败/越权**：
   - Order3 重复同幂等键执行仅 1 次业务变更（`idempotency_replayed=true`，执行/审计/Outbox 不增加）；
   - 同 key 不同输入 409 `OPERATION_IDEMPOTENCY_CONFLICT`；
   - 并发 `expected_version` 不匹配 409 `OPERATION_CONCURRENCY_CONFLICT` 且无部分写入；
   - 未授权 viewer 执行 Operation 403 `OPERATION_FORBIDDEN` 且无任何 execution/idempotency/audit/outbox 行；
   - BEP 执行、BEP 实例查询、Workflow 启动、任务认领、Operation 执行使用 Admin Key 均返回 403 `AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN`；
   - 管理端点（导入/发布/注册）使用 Admin Key 成功（201/200）；
   - 已提交订单再次提交返回 `Rejected` + `OPERATION_STATE_TRANSITION_INVALID`，无 Outbox 行。
8. **h) 数据库一致性**：`business.business_record` 版本/状态（Order1 v2 submitted、Order2 v3 approved、Order3 v2 submitted）；`operation.execution`=5、`operation.idempotency_record`=5、`operation.audit_event`=5、`operation.outbox_event`=4；`operation.bep_instance`=1（Succeeded）且 `bep_node_execution`=9（全部 Succeeded、attempt=1、起止时间非空）；`workflow.instance`=1（Completed、current_step=done）且 `workflow.human_task`=1（Completed、claimed_by/completed_by=manager、due_at 非空、result.decision=approved）；审计 payload 中敏感字段全部脱敏为 `***`；Outbox 4 行均为 `pending`（默认 NoOp 投递）。

---

## 4. 安全与架构审计结果

| 审计项 | 结论 |
|---|---|
| 模块隔离 | `Operation.Application/Domain` 与 `Workflow.Application/Domain` 零 Npgsql 引用；Npgsql 仅在各自 `*.Infrastructure`；`Operation`/`Workflow` 均未引用 `BusinessData.Infrastructure` / `Authorization.Infrastructure` / `Definition.Infrastructure`；`Platform.Api` 零 Npgsql/原始 SQL（grep 无命中） |
| 零 ORM / 零未批准依赖 | B 阶段未引入 ORM、Dapper、Testcontainers 或任何新 NuGet 包；B5-01 未修改任何 `*.csproj` 或解决方案文件 |
| 金额/数量精度 | 规则引擎仅使用 `decimal`；`double`/`float` 只出现在 `RuleTypeChecker`/`RuleValue` 中对浮点字面量的显式拒绝逻辑，不参与业务事实计算 |
| 无硬编码密钥/密码 | `src/**` 中 `Password=` 0 处；Admin Key 来自配置/环境变量；测试主体 API Key 仅以 SHA-256 hex 落 `auth.principal.api_key_hash`；B5 测试使用测试专用高熵 Admin Key 字符串，不连接固定库 |
| 无跳过/注释测试 | 全量运行 0 跳过；仅 `PostgresFact` 在 `PG_TEST_CONNECTION_STRING` 未设置时的环境守卫（本次已注入，实际 0 跳过） |
| 幂等 | 幂等记录以 `operation.idempotency_record` 唯一约束 `(application_id, operation_id, operation_version, idempotency_key)` 为事实来源；同 key 同输入重放、不同输入 409、并发双提交仅一个事务获得提交权（B1_07/08/09、B5） |
| 审计 | 与业务写入同事务；`operation.audit_event` 触发器只追加；强审计失败回滚事务（B2_08）；敏感字段递归脱敏为 `***`（B2_05、B5） |
| Outbox | 与业务变更同事务写入；Dispatcher 租约、退避重试、死信、重复投递幂等（B2_09~B2_12）；默认不启动后台 Worker，事件保持 `pending` 可人工/运维触发 |
| 授权 | Operation 执行经 A-3 PDP 服务端 fail-closed 决策；BEP/Workflow/Operation 运行时均拒绝共享 Admin Key（403 `AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN`）；HumanTask 认领/完成按候选角色与状态机校验；客户端自报身份头不参与认证 |
| 状态与并发 | 状态转换仅允许定义声明；并发 `version` 不匹配 409 不覆盖；BEP 图发布前静态校验环/悬空/端口类型/Join 策略；Workflow 实例启动锁定版本，迁移需显式批准 |

---

## 5. 已知限制与后续建议

1. **BEP Parallel 非真并发**：`BepRuntime` 按确定性拓扑顺序顺序执行分支节点，`Parallel`/`Join` 提供分支声明与 `all`/`any` 汇总语义，但不创建并发线程或任务；适合受控执行图，不承诺墙钟并行加速。
2. **Outbox 默认 NoOp 投递**：`Operation:Outbox:BackgroundEnabled` 默认未启用，`OutboxDispatcherHostedService` 不注册；默认事件停留在 `pending`，需通过管理 API 手动 dispatch 或显式开启后台配置。当前未内置外部消息中间件连接器，不声称与外部系统形成分布式事务。
3. **Workflow 候选部门按 GUID 匹配**：`WorkflowRuntime.IsCandidateAuthorized` 将 `candidate_departments` 与主体有效部门/成员关系的 GUID（`D`/`N` 格式）比较，而不是部门 code；样例中的 `"sales"` 代码不会直接匹配。B5 验收使用 `candidate_roles=["sales_manager"]` 与空候选部门，符合当前实现。
4. **审计/Outbox 管理查询仅要求已认证**：`GET /api/v1/management/operations/audit` 与 `/api/v1/management/outbox` 当前只校验认证，未区分 `ops_admin` 与业务主体角色；后续如需最小权限可增加运维角色/作用域校验。
5. **Workflow 内 Operation 步骤不传递 `expected_version`**：当前 `WorkflowRuntime.ExecuteOperationStepAsync` 构造的 `OperationRequest` 未设置 `ExpectedVersion`，因此 `concurrency_policy.mode=version/etag` 的 Operation 在 Workflow 步骤内会返回 409。B5 中 `submit_sales_order` 保持 `version` 策略并通过直接 API 与 BEP（BEP 会传递 context 的 `expected_version`）执行；Workflow 的审批步骤使用 `approve_sales_order`（`concurrency_policy=none`）。若后续需要版本并发 Operation 进入 Workflow，需在 Workflow 运行时补充版本传递/检查点语义（本次按允许范围未改 Workflow 模块）。
6. **BEP 运行恢复与外部副作用**：`OutcomeUnknown`/`InProgress` 不自动重试；恢复依赖持久化节点检查点，长执行外部集成仍需按 ADR/规范补充幂等消费者。
7. **C 阶段前端尚未与本报告合并**：`Ui.IntegrationTests` 14 项通过（使用 007 UI 迁移），但前端 `typecheck`/`lint`/`test`/`build` 与 PC/手机浏览器 E2E 属于 C 阶段验收报告范围，不在本 B 报告结论内。
8. **测试临时库前缀**：Operation/Workflow 集成测试临时库使用 `lowcode_test_b1_` / `lowcode_test_b4_` 前缀，UI 集成测试使用 `lowcode_test_c_` 前缀，均满足 `lowcode_test_%` 清理检查；本次验收前清理了历史残留（18 个），清理后重跑全量与 B5 均为 0 残留。
