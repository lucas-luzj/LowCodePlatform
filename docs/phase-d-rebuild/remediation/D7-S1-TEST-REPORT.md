# D7-S1 测试报告（Test Report）

**任务编号：** D7-S1（AUD-002、AUD-003）
**分支：** `fix/d7-s1-output-security`（基线 `main` @ `325885a`）
**测试时间：** 2026-12-31
**测试数据库：** pgserve 嵌入式 PostgreSQL 18.3，`localhost:5435`，`data_directory = R:/pgserve-data`（`scripts/pgserve-testdb.ps1`），`fsync=off`、`synchronous_commit=off`、`full_page_writes=off`
**连接串：** `Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres`
**构建环境：** .NET SDK 11 / `net10.0`，Windows

---

## 1. 执行的命令与真实结果

| # | 命令 | 结果 |
|---|---|---|
| 1 | `dotnet build LowCodePlatform.sln -v q --nologo` | 0 警告 0 错误（已成功生成） |
| 2 | `dotnet test tests/Operation.UnitTests --no-build --nologo` | 通过 329，失败 0，跳过 0 |
| 3 | `dotnet test tests/Authorization.UnitTests --no-build --nologo` | 通过 204，失败 0，跳过 0 |
| 4 | `dotnet test tests/Protocol.ContractTests --no-build --nologo` | 通过 14，失败 0，跳过 0 |
| 5 | `dotnet test tests/Operation.IntegrationTests --no-build --nologo` | 通过 130，失败 0，跳过 0（43s，真实 PostgreSQL） |
| 6 | 上述集成工程中筛选新增类（`--filter "FullyQualifiedName~OperationOutputFieldAuthorizationTests\|FullyQualifiedName~OperationStateTransitionMessageSecurityTests"`） | 通过 12，失败 0，跳过 0（8s） |
| 7 | `cd src/frontend && npm run typecheck && npm run lint && npm run build` | 全部通过（exit 0；build 4.44s） |

- 失败数：0；跳过数：0（无跳过用例）。
- 新增测试：单元 8 个 + 集成 12 个（`Operation.UnitTests` 321 → 329，`Operation.IntegrationTests` 118 → 130）。
- 既有测试无删除、无弱化：`OperationReplayOutputProjectorTests` 既有 4 个用例断言原样保留（仅构造签名改为 `CreateProjector()` 注入 `IFieldAccessEvaluator`）。

## 2. 新增测试清单

### 2.1 单元测试（`tests/Operation.UnitTests/Services/OperationReplayOutputProjectorTests.cs`）

| 用例 | 覆盖 |
|---|---|
| `ProjectOutput_UsagesWhitelistWithoutRead_OmitsField_ReadAllowsField` | `usages:["compute"]` / `["filter"]` 不含 `read` → 剔除；含 `read` → 保留 |
| `ProjectOutput_MaskedField_RequiresReadUsage` | `Masked` + `usages:["compute"]` → 剔除；`Masked` + `usages:["read"]` → 掩码输出 |
| `ProjectOutput_HiddenAndWriteOnly_RemainOmittedEvenWithReadUsage` | `Hidden/WriteOnly` 即使 `usages:["read"]` 仍剔除 |
| `ProjectOutput_UndefinedPermissionLevel_FailsClosed` | 未定义 Level → 抛 `OperationReplayOutputProjectionException` |
| `ProjectOutput_NullFieldPolicies_FailsClosed` | 策略字典为 null → 抛 `ArgumentNullException`（fail-closed） |
| `ProjectOutput_SamePersistedOutput_DifferentCallerPolicies_ProjectsIndependently` | 同一持久化输出 + 两套调用者策略 → 独立投影（有 read 返回 / 无 read 剔除） |
| `ProjectEventPayload_UsagesWhitelistWithoutRead_OmitsField` | 事件 payload 同样执行 read 白名单 |
| `ProjectOutput_Children_ApplyChildEntityReadPolicies` | `children` 子记录按子实体策略执行 read 白名单 |

既有用例（断言未改）：`ProjectOutput_CurrentReadPolicies_OmitsAndMasksSensitiveFields`（含 `unruled: 42` 保留）、`ProjectOutput_RelatedEntityEnvelope_FailsClosed`、`ProjectOutput_RecordIdentityMismatch_FailsClosed`、`ProjectEventPayload_UsesTargetFieldPolicy`。

### 2.2 集成测试 A（`tests/Operation.IntegrationTests/Security/OperationOutputFieldAuthorizationTests.cs`）

| 用例 | 覆盖 |
|---|---|
| `Update_OutputOmitsFieldWithoutReadUsage_FirstExecution_Replay_Outbox` | 首次执行输出、返回事件 payload、幂等重放输出均剔除 `usages` 不含 `read` 的 `order_no`；HTTP 响应原文不含字段值 |
| `Update_Replay_ReprojectsWithCurrentCallerPolicy` | 执行时 `usages:["read"]` 可见 → 策略收紧为 `["compute"]` 后重放输出与事件 payload 均剔除 |
| `Update_Replay_UsesCurrentPolicy_NotExecutionTimePolicy` | 执行时 `["compute"]` 剔除 → 策略放宽为 `["read"]` 后重放按当前调用者可见（重新投影，非复用原始输出） |
| `Update_MaskedField_RequiresReadUsageForMaskedOutput` | `Masked`+`["compute"]` 剔除；`Masked`+`["read"]` 输出全掩码 `***` |
| `Create_OutputOmitsFieldWithoutReadUsage` | create 路径（`:1193`）同样执行 read 白名单；字段 `Edit`+`["compute","write"]` 可写但输出剔除 |
| `Execute_WithoutRecordAccess_Returns403WithoutRecordData` | 无记录访问权限主体 403 `OPERATION_FORBIDDEN`，响应不含记录数据 |

### 2.3 集成测试 B（`tests/Operation.IntegrationTests/Security/OperationStateTransitionMessageSecurityTests.cs`）

| 用例 | 覆盖 |
|---|---|
| `RejectedTransition_Response_Execution_Audit_DoNotLeakCurrentValue` | 当前值 `approved` 不出现在 HTTP 响应原文、`execution.result_message`、审计 `payload.result_message`；重放返回规范消息 `State transition is not allowed.` 且不含值 |
| `RejectedTransition_Replay_HistoricalLegacyMessage_IsSanitized` | 直接写库构造历史旧格式 `result_message`（含 `approved`）后重放 → 返回规范消息 `State transition is not allowed.`，响应不含旧值 |
| `RejectedTransition_NumericCurrentValue_DoesNotLeakOrEmitMissingMarker` | 当前值为数字（直接构造记录数据）→ 消息不含数值、不含 `<missing>` |
| `RejectedTransition_SensitiveIdentifierCurrentValue_DoesNotLeak` | 当前值为敏感标识符 `TOKEN-9f3a-7c2e` → 响应/执行记录/审计 `result_message` 均不泄漏 |
| `RejectedTransition_TargetInputValue_DoesNotLeak` | 输入 `note` 中的目标哨兵值与当前值均不出现在响应/执行记录/审计 `result_message` |
| `AllowedTransition_StillSucceeds` | 正常状态转换行为不变（`Succeeded`，`business_status` 更新为 `submitted`，version 2） |

## 3. 测试矩阵对照

### AUD-002（O01–O12）

| 编号 | 场景 | 验证用例 | 结果 |
|---|---|---|---|
| O01 | read 允许的普通字段 | 单测 `CurrentReadPolicies`、集成 `Update_Replay_ReprojectsWithCurrentCallerPolicy`（首次） | 通过 |
| O02 | read 禁止的普通字段（`usages` 不含 `read`） | 单测 `UsagesWhitelistWithoutRead`、集成 `Update_OutputOmits...`、`Create_OutputOmits...` | 通过 |
| O03 | Hidden | 单测 `CurrentReadPolicies`、`HiddenAndWriteOnly...` | 通过 |
| O04 | WriteOnly | 单测 `CurrentReadPolicies`、`HiddenAndWriteOnly...` | 通过 |
| O05 | Masked 且 read 允许 | 单测 `MaskedField_RequiresReadUsage`、集成 `Update_MaskedField...`（allowed 分支） | 通过 |
| O06 | Masked 且 read 禁止 | 单测 `MaskedField_RequiresReadUsage`、集成 `Update_MaskedField...`（denied 分支） | 通过 |
| O07 | 无法确定字段策略 | 单测 `UndefinedPermissionLevel_FailsClosed`、`NullFieldPolicies_FailsClosed`（均 fail-closed） | 通过 |
| O08 | 无记录访问权限 | 集成 `Execute_WithoutRecordAccess_Returns403WithoutRecordData` + 既有 `RecordAuthorizationSecurityTests` | 通过 |
| O09 | 首次执行裁剪 | 集成 `Update_OutputOmits...`、`Create_OutputOmits...` | 通过 |
| O10 | 重放裁剪 | 集成 `Update_OutputOmits...`（重放段）、`Update_Replay_ReprojectsWithCurrentCallerPolicy` | 通过 |
| O11 | 幂等结果复用不绕过 | 集成 `Update_OutputOmits...`（`idempotency_replayed=true` 且输出/事件裁剪） | 通过 |
| O12 | 不同调用者独立投影 | 单测 `SamePersistedOutput_DifferentCallerPolicies_ProjectsIndependently` + 集成策略变更重放（收紧/放宽两向） | 通过 |

### AUD-003（S01–S10）

| 编号 | 场景 | 验证用例 | 结果 |
|---|---|---|---|
| S01 | 普通状态转换失败消息不含当前值 | `RejectedTransition_Response_Execution_Audit_DoNotLeakCurrentValue` | 通过 |
| S02 | 当前值为字符串 | 同上（`approved`） | 通过 |
| S03 | 当前值为数字 | `RejectedTransition_NumericCurrentValue...` | 通过 |
| S04 | 当前值为敏感标识符 | `RejectedTransition_SensitiveIdentifierCurrentValue...` | 通过 |
| S05 | 目标值含敏感内容 | `RejectedTransition_TargetInputValue...` | 通过 |
| S06 | API 返回错误 | 全部 S 用例断言 HTTP 响应原文 | 通过 |
| S07 | 日志路径 | `OperationRuntime` 无 `ILogger`，消息不写应用日志；以执行记录 + 审计 payload 为持久化观测点 | 通过（设计核查 + 持久化断言） |
| S08 | 审计记录 | 全部 S 用例断言 `audit.payload.result_message`（整段 payload 的 `record.before` 为原始记录，属 AUD-004） | 通过 |
| S09 | 异常传播/重放 | `RejectedTransition_Response_Execution_Audit_DoNotLeakCurrentValue` 重放段（规范消息）+ `RejectedTransition_Replay_HistoricalLegacyMessage_IsSanitized`（历史含值旧消息被屏蔽）+ 响应无 `stackTrace` | 通过 |
| S10 | 正常状态转换 | `AllowedTransition_StillSucceeds` | 通过 |

## 4. 说明

- 集成测试全部使用真实 PostgreSQL（pgserve 5435 / `R:\pgserve-data`），未使用 Mock 替代数据库或 HTTP。
- 测试过程中发现并修正了三处测试假设（不影响产品代码）：
  1. 执行记录/Outbox 持久化的是原始输出信封，重放时按当前调用者策略重新投影（见实施报告 §3）；断言改为"响应/重放/返回事件"裁剪。
  2. create 路径字段写授权要求 `Level ∈ {Edit, WriteOnly}` 且 `usages` 含 `write`；测试策略改为 `Edit + ["compute","write"]`（可写、不可读）。
  3. 审计 payload 的 `record.before/after` 含原始记录值（AUD-004 范围），S 用例对审计的断言限定在 `result_message` 字段。
- 无失败用例、无跳过用例、无被删除或弱化的既有断言。
- 独立审查（`D7-S1-SECURITY-REVIEW.md`）结论 `READY_FOR_MERGE`，提出 3 项低风险观察；其中两项测试覆盖建议已在本报告内补强（`ProjectOutput_NullFieldPolicies_FailsClosed`、`RejectedTransition_Replay_HistoricalLegacyMessage_IsSanitized`），第三项（Masked 分支位于形状校验之前的既有顺序）为 `main` 既有行为、本次未改动，留待后续任务评估。
