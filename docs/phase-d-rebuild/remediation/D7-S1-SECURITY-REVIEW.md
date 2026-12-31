# D7-S1 独立安全审查报告（AUD-002 / AUD-003）

- 审查角色：D7-S1 独立审查 Agent（D6 QA 角色）
- 审查日期：2026-12-31
- 仓库：`D:/lucas-2026/LowCodePlatform`
- 分支：`fix/d7-s1-output-security`（基线 `main` @ `325885a`，分支已有提交 `a627138` 仅新增实施计划文档）
- 审查对象：工作区未提交改动（2 个源码文件、1 个既有单元测试文件）+ 2 个新增集成测试文件
- 审查原则：不信任实施报告结论，全部自行读代码、grep 全链路并实际执行构建/测试；未修改任何源码、测试、配置或既有文档

---

## 一、审查范围与方法

### 1.1 阅读的文件

| 文件 | 用途 |
| --- | --- |
| `src/backend/Modules/Operation/Operation.Application/Services/OperationReplayOutputProjector.cs` | 全文 328 行，投影器授权/掩码/形状校验逻辑 |
| `src/backend/Modules/Operation/Operation.Application/Services/OperationRuntime.cs` | 重点阅读 `ExecuteAsync` 授权决策、update/create/delete 输出与事件路径、`CompleteRejectedAsync`、`LoadReplayResultAsync`、`BuildInProgressResult`、`BuildAuditPayload`、`BuildComputeView`，并 grep 全部 `ProjectOutput` / `ProjectEventPayload` / `OperationExecutionResult` / `Output =` / `ResultMessage` |
| `src/backend/Modules/Authorization/Authorization.Application/Abstractions/FieldAccessAbstractions.cs` | A3 接口与语义注释 |
| `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultFieldAccessEvaluator.cs` | A3 授权判定与 `ProjectReadableData` 实现 |
| `src/backend/Modules/Authorization/Authorization.Application/Services/DefaultFieldMasker.cs` | 掩码实现（确认投影器未自建第二套掩码） |
| `src/backend/Modules/Operation/Operation.Application/DependencyInjection/OperationApplicationServiceCollectionExtensions.cs`、`AuthorizationApplicationServiceCollectionExtensions.cs` | DI 生命周期核对 |
| `src/backend/Modules/Operation/Operation.Application/Bep/BepRuntime.cs`（1117-1175 附近）、`src/backend/Platform.Api/Endpoints/OperationEndpoints.cs`（159-199） | 结果消费与外发路径核对，确认无绕过投影器的输出入口 |
| `tests/Operation.UnitTests/Services/OperationReplayOutputProjectorTests.cs` | 全文，含 11 个 `[Fact]`（既有 4 + 新增 7） |
| `tests/Operation.IntegrationTests/Security/OperationOutputFieldAuthorizationTests.cs` | 全文，6 个 `[PostgresFact]` |
| `tests/Operation.IntegrationTests/Security/OperationStateTransitionMessageSecurityTests.cs` | 全文，5 个 `[PostgresFact]` |
| `tests/Operation.IntegrationTests/Support/OperationApiTestBase.cs`、`OperationTestDatabase.cs`、`PostgresFactAttribute.cs` | 确认集成测试基于真实 PostgreSQL（Npgsql + WebApplicationFactory），未用 Mock 冒充 |

### 1.2 实际执行的命令与真实结果

> 环境：pgserve PostgreSQL 18.3 已在 `localhost:5435` 运行，未需重启。

| 命令 | 真实结果 |
| --- | --- |
| `git status --short`、`git branch --show-current`、`git diff main --stat`、`git diff main -- src tests` | 分支 `fix/d7-s1-output-security`；`git diff main -- src tests` 仅 3 个已跟踪文件（投影器 +10/-?、Runtime +16/-?、单元测试 +235），另有 2 个未跟踪集成测试文件与 2 个未跟踪实施/测试报告文档 |
| `dotnet build LowCodePlatform.sln -v q --nologo` | 成功：**0 个警告，0 个错误**（3.13s） |
| `dotnet test tests/Operation.UnitTests --no-build --nologo` | 通过：**328 通过 / 0 失败 / 0 跳过**（总计 328） |
| `PG_TEST_CONNECTION_STRING='Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres' dotnet test tests/Operation.IntegrationTests --no-build --nologo --filter "FullyQualifiedName~OperationOutputFieldAuthorizationTests\|FullyQualifiedName~OperationStateTransitionMessageSecurityTests"` | 通过：**11 通过 / 0 失败 / 0 跳过**（总计 11，9s） |
| 同上并加入 `FullyQualifiedName~RecordAuthorizationSecurityTests` | 通过：**23 通过 / 0 失败 / 0 跳过**（总计 23，17s） |
| `dotnet test tests/Authorization.UnitTests --no-build --nologo` | 通过：**204 通过 / 0 失败 / 0 跳过**（总计 204） |

---

## 二、逐项审查结论表

| # | 检查项 | 结论 | 证据（文件:行号） |
| --- | --- | --- | --- |
| 1 | 所有 Operation 输出路径均执行统一 read 授权，无绕过投影器的输出入口 | **通过** | `OperationRuntime.cs` 共 4 处 `ProjectOutput`：update `796-799`、create `1197-1201`（含 children 策略）、delete `1468-1471`、重放 `2275-2279`；4 处 `ProjectEventPayload`：update `828-834`、create `1230-1236`、delete `1499-1505`、重放 `2312-2318`，与 grep 计数完全一致。返回值 `OperationExecutionResult.Output` 仅赋值 `projectedOutput`（`903`、`1300`、`1569`、`2352`），拒绝/进行中为 `null`（`1966`、`2379`）；`BuildInProgressResult` 无输出（`2369-2390`）；delete 信封走 `ProjectOutput`→`ProjectDeleteEnvelope` 仅返回 `record_id/deleted`（投影器 `42-45`、`89-110`）。grep 全后端未发现其他 `ProjectRecordEnvelope` 调用或绕过投影器直接外发 `execution.Output` 的路径：API 直接返回 runtime 结果（`OperationEndpoints.cs:193-198`），BEP 仅消费 `result.Output`（`BepRuntime.cs:1157-1160`），Workflow 仅消费 runtime 结果。 |
| 2 | 复用 A3 `IFieldAccessEvaluator`，无自建第二套授权/掩码；DI 生命周期正确 | **通过** | 投影器构造注入 `IFieldAccessEvaluator`（`OperationReplayOutputProjector.cs:22-32`），字段循环中唯一授权判定为 `_fieldAccessEvaluator.IsFieldAllowed(fieldPolicies, fieldId, FieldAccessPurpose.Read)`（`183-187`），未自写 Level/usages 判定；A3 实现 `DefaultFieldAccessEvaluator.cs:21-67` 明确 read/compute 独立（`58-66`）、无规则允许（`31-37`）、未定义 Level 拒绝（`39-42`）、Hidden/WriteOnly 拒绝（`46-47`）、Masked 仅 Read 允许（`48`）。掩码复用 A3 `IFieldMasker`（投影器 `213-228`），未新增掩码实现。DI：`OperationReplayOutputProjector` 单例（`OperationApplicationServiceCollectionExtensions.cs:24`），依赖 `IFieldAccessEvaluator` 与 `IFieldMasker` 均为单例（`AuthorizationApplicationServiceCollectionExtensions.cs:19-21`），无 captive dependency；集成测试通过 DI 解析并全部通过。 |
| 3 | 逐字段状态核对（无规则/Read/Edit/usages/Hidden/WriteOnly/Masked/未定义 Level/策略字典 null/聚合形状） | **通过** | 无规则：A3 `31-37` 允许，既有单测 `unruled=42` 保留（单测 `20-58`）；Read/Edit + usages null：A3 `49-50` + `58-61` 允许，既有单测 `readable/editable` 保留；usages 含/不含 read：A3 `63-66` 仅 `read` 放行，单测 `61-95` 覆盖 `compute`/`filter` 剔除、`read` 与 `read+compute` 保留；Hidden/WriteOnly：A3 `46-47` 拒绝，单测 `127-152` 验证即使 usages 含 `read` 仍剔除；Masked：A3 `48` 仅 Read 允许，单测 `97-124` 验证 `usages=["compute"]` 被剔除、`["read"]` 掩码 `138****8000`，集成 `OperationOutputFieldAuthorizationTests.cs:150-186` 真实链路验证；未定义 Level：投影器 `177-181` 先 `Enum.IsDefined` 抛 `ProjectionFailure`（fail-closed），A3 `39-42` 亦返回 false，单测 `155-176` 覆盖；策略字典 null：`ProjectOutput`/`ProjectEventPayload` 在 `40`、`68` 用 `ArgumentNullException.ThrowIfNull` 直接拒绝（fail-closed，不会输出）；聚合/关联实体形状：`197-200` + `ContainsRelatedEntity` `281-305` fail-closed，既有单测 `282-304` 保留。read 与 compute 未混用：投影器仅传 `Read`（`184`），`BuildComputeView`/`EnsureComputeReferencesAllowed` 仍传 `Compute`（`OperationRuntime.cs:2719`、`2738`），本次未改动。 |
| 4 | 重放/幂等使用当前调用者策略重新投影，无未投影输出外发 | **通过** | `LoadReplayResultAsync` 以当前 `authorizationDecision.FieldPolicies` 重投影持久化 `execution.Output`（`OperationRuntime.cs:2275-2279`），children 逐关系重新评估 PDP 取得 `childDecision.FieldPolicies`（`2222-2262`）；事件逐条重投影（`2312-2318`）；非 Succeeded 含 output / Succeeded 缺 output / 投影失败均抛 `UnsafeReplayException` fail-closed（`2264-2295`、`2299-2324`）。首次执行持久化原始信封（`838-845`、`1239-1246`、`1508-1515`），仅经重放投影后外发；首次响应输出均为 `projectedOutput`。集成测试验证策略收紧后重放剔除字段（`OperationOutputFieldAuthorizationTests.cs:70-111`）、策略放宽后按当前策略可见（`114-147`）、首次响应与事件 payload 均无禁用字段（`22-67`）。 |
| 5 | AUD-003 状态转换失败消息全链路不含字段值/目标值/`<missing>` | **通过** | 拒绝消息改为 `$"State transition is not allowed for field '{group.Key}'."`（`OperationRuntime.cs:599`），仅含字段 ID，不含 `currentValue`/目标值/`<missing>`；该消息经 `CompleteRejectedAsync` 写入 execution `result_message`（`1906-1913`）、审计 payload `result_message`（`1924-1932`、`BuildAuditPayload:2647`）与 API `Error.Message`（`1967-1971`）。全仓 grep `State transition`/`<missing>`：除投影器/定义期 `OperationStateMachine.cs:52`（生命周期定义状态，非业务字段值）与 UI 校验器外无其他运行时字段值消息；Runtime 无 `ILogger` 调用。重放时 `LoadReplayResultAsync` 对 `ResultCode == OPERATION_STATE_TRANSITION_INVALID` 强制返回规范消息 `"State transition is not allowed."`（`40`、`2328-2344`），覆盖历史旧消息场景；其他错误码仍返回原 `ResultMessage`（`2338`），语义不受影响。错误码常量 `OperationErrorCodes.StateTransitionInvalid = "OPERATION_STATE_TRANSITION_INVALID"` 未改（`OperationErrorCodes.cs:16`），API 仍 200 + `status=Rejected`；正常转换成功路径（`AllowedTransition_StillSucceeds`）通过。 |
| 6 | 测试质量：覆盖矩阵真实、断言有效、未弱化既有测试、非 Mock | **通过（附低风险测试缺口）** | 单元测试新增 7 个（`OperationReplayOutputProjectorTests.cs:61,97,127,155,178,208,239`），断言均为 `Assert.False(TryGetProperty)` / 精确值 / `Assert.Throws`，真实检查"剔除/掩码/失败关闭"，未用 Mock（使用真实 `DefaultFieldMasker` + `DefaultFieldAccessEvaluator`）；既有 4 个 `[Fact]` 仅替换构造函数为 `CreateProjector()`（`13-17`、`22`、`284`、`309`、`329`），`git diff main` 删除行仅为 4 处旧构造调用，无断言删除/弱化。集成测试 11 个：`OperationOutputFieldAuthorizationTests.cs` 6 个（`22,70,114,150,189,222`）+ `OperationStateTransitionMessageSecurityTests.cs` 5 个（`19,64,93,122,155`），均为 `[PostgresFact]`，基类为真实 `WebApplicationFactory` + Npgsql 独立测试库（`OperationApiTestBase.cs`、`OperationTestDatabase.cs`），非 Mock；S 用例逐条断言 API 响应、数据库 execution `ResultMessage` 与 audit payload `result_message` 均不含值且等于规范消息（`OperationStateTransitionMessageSecurityTests.cs:38-47,81-89,110-118,143-151`），重放断言规范消息（`50-60`），非"只看 HTTP 响应"。低风险缺口见第三节。 |
| 7 | 范围与合规：未触碰冻结路径，未改 A3/Query/Workflow/BusinessData/API/Schema/迁移/前端 | **通过** | `git diff main --stat -- src tests` 仅 `OperationReplayOutputProjector.cs`、`OperationRuntime.cs`、`OperationReplayOutputProjectorTests.cs`；`git status --short` 另有两个未跟踪新增集成测试文件与 docs 文档。对 `Authorization/`、`Query/`、`Workflow/`、`BusinessData/`、`Platform.Api/`、`definitions/schemas/`、`database/migrations/`、`src/frontend/` 的变更检索结果为 NONE；未修改 A3 规则语义（只新增调用方）。`OperationRuntime.cs` 仅改 2 处：状态转换消息 + 重放消息规范（diff 共 16 行）。 |
| 8 | 独立命令复核（构建 + 单元 + 真实 PostgreSQL 集成） | **通过** | 实际执行结果见 1.2：构建 0 警告 0 错误；`Operation.UnitTests` 328/328 通过；新增 11 个集成测试 11/11 通过、0 跳过（`PG_TEST_CONNECTION_STRING` 已设置，非跳过）；含 `RecordAuthorizationSecurityTests` 共 23/23 通过；`Authorization.UnitTests` 204/204 通过。 |
| 9 | 残留问题与范围边界判定 | **通过（不影响合并）** | 见第四节：执行记录/outbox 持久化原始信封、审计 payload 原始 `record.before/after` 与 `output`（AUD-004）、策略放宽后重放可见、历史审计行旧 `result_message`、Masked 字段嵌套对象形状的既有边界均属明确残留/不在本次范围，均不构成 AUD-002/AUD-003 绕过或值泄露，不影响合并结论。 |
| 10 | 最终合并结论 | **READY_FOR_MERGE** | 核心修复正确、统一复用 A3、所有输出路径已覆盖、AUD-003 全链路无值、测试真实充分且全绿；未发现阻断问题。 |

---

## 三、发现的问题

### 阻断问题
未发现。

### 非阻断观察（低风险，建议但不强制本 PR 处理）

1. **低 — 历史旧消息重放的回归测试未直接构造旧数据**：`OperationStateTransitionMessageSecurityTests.cs:19-61` 重放的是本次新执行（持久化消息已是新格式），虽然覆盖了 `LoadReplayResultAsync` 的 `StateTransitionInvalid` 规范化分支（断言重放消息为 `"State transition is not allowed."`，`OperationRuntime.cs:2328-2344`），但未直接插入一条 `result_message` 含旧字段值的执行记录来证明历史数据被屏蔽。建议后续补一条直接写库构造历史记录的重放用例；当前代码分支对消息内容无条件替换，逻辑上已成立，不阻断合并。
2. **低 — 策略字典为 null 的 fail-closed 行为无显式单测**：`ProjectOutput`/`ProjectEventPayload` 在 `OperationReplayOutputProjector.cs:40,68` 抛 `ArgumentNullException`，属 fail-closed 且为既有行为；建议补一条断言，非必需。
3. **低 — 既有投影顺序边界（本次未引入）**：`OperationReplayOutputProjector.cs:189-195` 的 `Masked` 分支位于 `197-200` 聚合/关联实体形状校验之前；若 Masked 字段值为嵌套记录对象，会按字符串掩码而非 fail-closed。该顺序在 `main` 已存在，本次未改动，且仍经过 `IFieldMasker` 掩码，不构成本次回归；如需严格形状 fail-closed，建议另开任务调整顺序（先形状校验再掩码）。

---

## 四、测试结果复核（独立实测）

| 测试集 | 命令 | 结果 |
| --- | --- | --- |
| 解决方案构建 | `dotnet build LowCodePlatform.sln -v q --nologo` | 0 警告 / 0 错误 |
| Operation 单元测试 | `dotnet test tests/Operation.UnitTests --no-build --nologo` | 328 通过 / 0 失败 / 0 跳过 |
| 新增安全集成测试（真实 PostgreSQL） | `PG_TEST_CONNECTION_STRING=... dotnet test tests/Operation.IntegrationTests --no-build --nologo --filter "FullyQualifiedName~OperationOutputFieldAuthorizationTests\|FullyQualifiedName~OperationStateTransitionMessageSecurityTests"` | 11 通过 / 0 失败 / 0 跳过 |
| 新增 + 既有授权安全集成测试 | 同上 filter 加入 `RecordAuthorizationSecurityTests` | 23 通过 / 0 失败 / 0 跳过 |
| Authorization 单元测试 | `dotnet test tests/Authorization.UnitTests --no-build --nologo` | 204 通过 / 0 失败 / 0 跳过 |

说明：`PostgresFactAttribute` 仅在未设置 `PG_TEST_CONNECTION_STRING` 时跳过；本次已设置连接串且 `已跳过: 0`，确认实际执行真实 PostgreSQL 18.3（localhost:5435），非 Mock/非跳过。

---

## 五、残留风险与范围边界

以下为已识别但**不在 D7-S1（AUD-002/AUD-003）范围**或属明确接受的残留，均不构成本次合并阻断：

1. **执行记录与 outbox 持久化原始信封**：`OperationRuntime.cs:838-845`、`1239-1246`、`1508-1515` 将未投影 `output` 写入 execution；outbox 行同样保存原始 payload（`822`、`1224`、`1493`）。外发前已由 `ProjectOutput` / `ProjectEventPayload`（首次响应与重放）统一投影；如需数据库静态加密/最小化，属后续数据治理任务。
2. **审计 payload 原始记录值（AUD-004）**：`BuildAuditPayload`（`2628-2657`）仍写入 `record.before/after`、原始 `output` 与 `input`，仅按 `AuditPolicy.SensitiveFields` 做配置化掩码。这是 AUD-004 跟踪范围，本次未改（符合任务边界）。
3. **策略放宽后重放可见**：持久化原始输出 + 当前调用者策略重投影的既定语义，集成测试 `Update_Replay_UsesCurrentPolicy_NotExecutionTimePolicy` 明确断言；属设计预期。
4. **历史审计行中的旧 `result_message`**：新执行不再写入含值消息；重放 API 对 `StateTransitionInvalid` 强制返回规范消息（`2328-2344`），但历史已落库的 audit 行文本本身不会回写清理。如需清洗需单独数据修复任务。
5. **AUD-003 范围外的其他拒绝消息**：本次仅修复状态转换消息；预置条件/不变量/规则消息来自定义配置（可能引用字段名或自定义文本），不包含系统拼接的字段当前值；如后续要求所有消息脱敏可单独评估。
6. **工作区非源码文件**：`.workbuddy-ai/memory/2026-12-31.md` 存在既有修改（主控记忆记录，非源码/测试/配置），提交时建议排除；`docs/phase-d-rebuild/remediation/D7-S1-IMPLEMENTATION-REPORT.md`、`D7-S1-TEST-REPORT.md` 为实施方未跟踪文档，与本审查报告并列，不影响代码合规。

---

## 六、最终结论

**READY_FOR_MERGE**

理由：
- AUD-002 根因已消除：投影器统一调用 A3 `IFieldAccessEvaluator.IsFieldAllowed(..., Read)`（`OperationReplayOutputProjector.cs:184`），4 处 `ProjectOutput` 与 4 处 `ProjectEventPayload` 全部覆盖首次 update/create/delete、重放、幂等、事件 payload 与 children；未发现其他输出入口绕过；Masked 仅在 read 允许时掩码、Hidden/WriteOnly 永不输出、未定义 Level 与 null 策略 fail-closed、无规则沿用 A3 允许语义。
- AUD-003 根因已消除：状态转换拒绝消息不含当前值/目标值/`<missing>`（`OperationRuntime.cs:599`），API 响应、执行记录 `result_message`、审计 payload 与重放响应均不泄露；错误码与 HTTP 200 + `Rejected` 语义、正常状态转换行为不变。
- 未修改冻结协议/API/Schema/迁移/A3 规则/Query/Workflow/BusinessData/前端；既有测试断言未被删除或弱化；新增测试使用真实 PostgreSQL，构建 0 警告 0 错误，328 + 11 + 204 测试全绿（含 23 项安全集成测试）。
- 未发现阻断问题；仅存在低风险测试覆盖建议与已声明的范围外残留（AUD-004 等），不影响本次合并。

---

## 七、声明

本审查 Agent 未修改任何源码、测试、配置或既有文档，未执行 `git commit`、切换分支或 `git push`；仅新增本审查报告 `docs/phase-d-rebuild/remediation/D7-S1-SECURITY-REVIEW.md`。
