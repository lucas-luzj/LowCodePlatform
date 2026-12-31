# D7-S1 实施计划（ImplementationPlan）

**任务编号：** D7-S1（关联审查项 AUD-002、AUD-003）
**状态：** `PLAN_SUBMITTED`（等待负责人批准；未批准前不修改任何业务代码）
**目标分支：** `fix/d7-s1-output-security`
**基线：** `main` @ `325885a7be55d60a55613220c68bea4792f17c4d`（已含 PCR-001～004、D7 P0 修复、D8、D0 裁决、Gate R1）
**编写日期：** 2026-12-31
**编写角色：** D0 主控 Agent（只读调查）

---

## 0. 结论摘要

| 审查项 | 根因（证据） | 修复方向 | 范围 |
|---|---|---|---|
| AUD-002 | `OperationReplayOutputProjector.ProjectRecordEnvelope`（`OperationReplayOutputProjector.cs:146-205`）只按 `FieldPolicyRule.Level` 的 `Hidden`/`WriteOnly`/`Masked` 分支裁剪，**从未调用 A3 `IFieldAccessEvaluator`，也未检查 `usages.read` 白名单**；因此 `Level=Read/Edit` 但 `usages` 不含 `read` 的字段仍会输出 | 投影器注入 A3 `IFieldAccessEvaluator`，输出前逐字段执行 `IsFieldAllowed(policies, fieldId, FieldAccessPurpose.Read)`；其余结构校验与掩码保持现状 | 只改 `OperationReplayOutputProjector` + 构造注入/测试；不动 A3 规则语义 |
| AUD-003 | `OperationRuntime.cs:595` 状态转换拒绝消息 `$"State transition for field '{group.Key}' from '{currentValue ?? "<missing>"}' is not allowed."` 把当前字段值拼入消息，该消息进入执行记录 `result_message`、审计 payload `result_message` 与 API 结果 `error.message` | 消息改为不含值：`State transition is not allowed for field '{fieldId}'.`；重放历史拒绝记录时对 `OPERATION_STATE_TRANSITION_INVALID` 统一返回不含值的规范消息 | 只改 `OperationRuntime.cs` 消息与重放脱敏；不改协议/错误码/Schema |

两项修复**均不新增协议、不改数据库 Schema、不新建第二套授权**。预计改动文件 3 个源码 + 2 个测试文件（1 改 1 新）+ 新增 1 个测试文件，另有交付文档。

---

## 1. 基线与环境

- 分支：`main` @ `325885a`；工作区干净（`git status --short` 为空）。
- 构建：`dotnet build LowCodePlatform.sln -v q --nologo`（0 错误 0 警告）。
- 真实 PostgreSQL 测试环境：pgserve + 内存盘 `R:\pgserve-data`（`localhost:5435`，`scripts/pgserve-testdb.ps1`），`PG_TEST_CONNECTION_STRING='Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres'`。
- 相关既有提交：D7 P0 修复 `6ec9bc7`（引入 `IFieldAccessEvaluator`，覆盖 Operation 表达式 compute 与 BEP read 节点，**未覆盖输出投影**）。

---

## 2. 调查结论（对应任务书 §三 的 10 个问题）

### Q1. `OperationReplayOutputProjector` 的完整调用链

```
HTTP POST /api/v1/runtime/applications/{app}/operations/{operationId}/execute
  → OperationEndpoints.ExecuteOperationAsync            (Platform.Api/Endpoints/OperationEndpoints.cs:161-204)
  → OperationRuntime.ExecuteAsync                       (Operation.Application/Services/OperationRuntime.cs:89)
      ├─ 首次执行（update/create/delete 三个事务分支）
      │    ProjectOutput(...)                           :792 / :1193 / :1464
      │    ProjectEventPayload(...)                     :824 / :1226 / :1495
      ├─ 幂等键命中（同主体）→ ResolveExistingIdempotencyAsync → ResolveIdempotencyInTransactionAsync
      │    → LoadReplayResultAsync                      :2188
      │        ProjectOutput(...)                       :2271（使用**当前调用者**的 authorizationDecision.FieldPolicies）
      │        ProjectEventPayload(...)                 :2308
      └─ 拒绝分支 CompleteRejectedAsync                 :1883（无输出投影）
```

- 投影器由 DI 单例注册：`OperationApplicationServiceCollectionExtensions.cs:24`。
- `ProjectOutput` 三种形态：记录信封 `{record_id, version, data}`、删除信封 `{record_id, deleted}`、主从 `children[relationshipId][]`；`ProjectEventPayload` 投影 Outbox/事件 payload（`{record_id, version, data, operation_id, operation_version}`）。

### Q2. `ProjectRecordEnvelope()` 的全部调用者

仅 3 处，均在 `OperationReplayOutputProjector.cs` 内部：

| 调用点 | 行号 | 场景 |
|---|---|---|
| `ProjectOutput` 根记录 | :47 | 首次执行输出、重放输出（update/create） |
| `ProjectChildren` 子记录 | :137 | 主从创建 `children` 集合 |
| `ProjectEventPayload` 根记录 | :78 | 事件 payload（执行时与重放时） |

无其他工程直接调用。

### Q3. 正常响应 / 重放 / 幂等响应的投影路径

| 路径 | 入口 | 投影所用字段策略 | 现状问题 |
|---|---|---|---|
| 首次执行（update） | `ExecuteInTransactionAsync` → `:792` | 本次执行的 `authorizationDecision.FieldPolicies` | 仅按 Level 裁剪，忽略 `usages.read` |
| 首次执行（create / 主从） | `:1193`（子记录策略来自各子实体 `childDecision.FieldPolicies` :1646） | 同上 + 子实体策略 | 同上 |
| 首次执行（delete） | `:1464` | 同上（删除信封无 `data`） | 无字段输出，仅结构校验 |
| 幂等重放 | `ResolveExistingIdempotencyAsync` → `LoadReplayResultAsync` → `:2271` / `:2308` | **当前调用者**的 `authorizationDecision.FieldPolicies`（重算 PDP） | 投影器规则同首次，同样忽略 `usages.read` |
| 幂等 InProgress | `BuildInProgressResult` | 无输出 | 无风险 |

补充：执行记录 `execution.output` 存的是**执行时已投影的输出**（`:899/:1296/:1565`）；重放时在其上按当前策略再投影一次。因此策略收紧时重放会进一步裁剪；策略放宽时已裁剪字段不会恢复（安全方向正确）。幂等键按主体隔离（`FindIdempotencyByKeyAsync(..., principal.PrincipalId, ...)`，`:264`），不同主体不能复用同一幂等记录。

### Q4. 是否存在其他输出路径绕过 `OperationReplayOutputProjector`

- `OperationExecutionResult.Output` 只在这 4 处 `ProjectOutput` 结果赋值（`:899`、`:1296`、`:1565`、`LoadReplayResultAsync`），无其他写入点。
- `RuntimeRecordEndpoints` / `RuntimeRelationEndpoints` 写接口默认 403 `LEGACY_WRITE_DISABLED`（PCR-002），不构成输出路径。
- BEP 运行时的 `read` 节点已由 D7 修复走 `IFieldAccessEvaluator.ProjectReadableData`（`BepRuntime.cs:882`），不在本次范围。
- 结论：Operation 输出只有投影器这一条权威路径，修复投影器即覆盖首次/重放/幂等/事件 payload；`OperationRecordEnvelope` 即 `ProjectRecordEnvelope` 产出的 `{record_id, version, data}` 信封。

### Q5. A3 `IFieldAccessEvaluator` 的接口、参数与返回语义

文件：`Authorization.Application/Abstractions/FieldAccessAbstractions.cs`、`Authorization.Application/Services/DefaultFieldAccessEvaluator.cs`。

- `FieldAccessPurpose`：`Read` / `Compute`（`:11-15`）。
- `FieldAccessDecision(AllowedFields, DeniedFields)`：仅字段名，不含值（`:21-27`）。
- `IFieldAccessEvaluator`（`:43-61`）：
  - `bool IsFieldAllowed(IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies, string field, FieldAccessPurpose purpose)`
  - `FieldAccessDecision Evaluate(policies, fields, purpose)`
  - `JsonElement ProjectReadableData(policies, data)`
- `DefaultFieldAccessEvaluator.IsFieldAllowed` 规则（`:21-72`）：
  1. 字段名为空 → 拒绝；
  2. `fieldPolicies == null` 或无该字段规则 → **允许**（旧策略兼容，PCR-001/D7 冻结语义）；
  3. `Level` 未定义（`!Enum.IsDefined`）→ 拒绝（fail-closed）；
  4. `Hidden` / `WriteOnly` → 任何用途拒绝；
  5. `Masked` → 仅 `Read` 允许（作为 compute 输入拒绝）；
  6. `Read` / `Edit` → 基础允许；
  7. `usages == null` → 按上述基础结果；`usages != null` → 白名单：`Read` 需含 `"read"`，`Compute` 需含 `"compute"`，**互不蕴含**。
- DI：`AuthorizationApplicationServiceCollectionExtensions.cs:19,21` 已注册 `IFieldMasker`、`IFieldAccessEvaluator`；`OperationRuntime` 已注入 `IFieldAccessEvaluator`（D7 修复，`:44,58`）。

### Q6. `FieldPolicyRule.usages.read` 的现有表达

- 契约：`Authorization.Contracts/AuthorizationModels.cs` 中 `FieldPolicyRule` 带可选 `Usages`（JSON `usages`，`IReadOnlyList<string>?`）；常量 `AuthorizationContractConstants.FieldUsageRead = "read"` 等（PCR-001）。
- 执行点现状：
  - Query 校验/聚合（PCR-001/PCR-004）：`QueryValidator` 对 projection/filter/sort/aggregate 执行 usage 检查；
  - Operation 表达式 compute（D7）：`OperationRuntime` 静态收集表达式引用字段，`EnsureComputeReferencesAllowed` 用 `FieldAccessPurpose.Compute` 校验；
  - BEP read（D7）：`BepRuntime.cs:882` `ProjectReadableData`；
  - **Operation 输出投影：无执行点（本次缺口）**。

### Q7. Hidden / WriteOnly / Masked / 普通字段的输出处理矩阵

现状（`OperationReplayOutputProjector.cs:172-197`）与修复后（使用 `IsFieldAllowed(..., Read)`）对照：

| 字段状态 | 现状输出 | 修复后输出 | 依据 |
|---|---|---|---|
| 无规则（`unruled`） | 输出 | 输出（A3 旧策略兼容语义） | `IsFieldAllowed` 规则 2；既有单测 `ProjectOutput_CurrentReadPolicies_OmitsAndMasksSensitiveFields` 断言 `unruled: 42` 保留 |
| `Read`/`Edit`，`usages == null` | 输出 | 输出 | 规则 6/7 |
| `Read`/`Edit`，`usages` 含 `read` | 输出 | 输出 | 规则 7 |
| `Read`/`Edit`，`usages` **不含** `read`（如仅 `compute`/`filter`/`sort`/`aggregate`） | **错误输出（AUD-002）** | **不输出** | 规则 7 |
| `Hidden` | 不输出 | 不输出 | 规则 4 |
| `WriteOnly` | 不输出 | 不输出 | 规则 4 |
| `Masked`，`usages == null` 或含 `read` | 掩码输出 | 掩码输出（`IFieldMasker` 统一掩码） | 规则 5/7 |
| `Masked`，`usages` 不含 `read` | **错误掩码输出（AUD-002）** | **不输出** | 规则 5/7 |
| `Level` 未定义 | 抛 `OperationReplayOutputProjectionException`（fail-closed） | 同左（先抛，不进入输出） | 规则 3 + 现有 `:173-176` 校验 |
| `fieldPolicies == null` | 抛 `ArgumentNullException`（无输出） | 同左（fail-closed） | `:35/:63` |
| 掩码过程异常 | 抛 `OperationReplayOutputProjectionException` | 同左 | `:207-222` |
| 聚合/关联实体形状字段 | 抛异常（fail-closed） | 同左（在 read 判定之后仍保留） | `:191-194` |

> 说明：A3 `IsFieldAllowed` 对"字段无规则"按旧语义允许；这与任务书 §4.2 表格"策略缺失或无法确定 → 默认拒绝"存在字面张力。本计划的解释与处置见 §6 待确认项 #1。

### Q8. 输出投影是否存在字段授权上下文缺失

是。投影器只依赖 `IFieldMasker`，**没有任何授权上下文**（不持有 `IFieldAccessEvaluator`），把"Level 非 Hidden/WriteOnly"等同于"可输出"。调用方（`OperationRuntime`）虽然已持有并计算了 `authorizationDecision.FieldPolicies`，但投影器只用其中的 `Level`。修复只需把 A3 统一评估器注入投影器，在字段进入 `projectedData` 之前判定；调用方传参不变（`authorizationDecision.FieldPolicies` 已是当前调用者/当前执行的策略，重放路径 :2271 已按当前调用者重算）。

### Q9. 状态转换失败消息的传播链（AUD-003）

```
OperationRuntime.cs:588-619（update 分支状态转换校验）
  currentValue = TryReadStringField(snapshot.Data, group.Key)   // :592，仅用于与 transition.From 比较，不外发
  message = $"State transition for field '{group.Key}' from '{currentValue ?? "<missing>"}' is not allowed."  // :595
  → CompleteRejectedAsync(..., StateTransitionInvalid, message) // :596-611
      ├─ tx.UpdateExecutionAsync(..., resultCode, message, ...) // :1898-1905 → operation.execution.result_message
      ├─ BuildAuditPayload(..., resultCode, message, ...)       // :1918-1927 → operation.audit_event.payload.result_message
      └─ return OperationExecutionResult { Status=rejected, Error = { Code, Message = message } }  // :1943-1972
            → OperationEndpoints.ExecuteOperationAsync 直接 Results.Ok(result)（HTTP 200，body 含 error.message）
  → 幂等重放：LoadReplayResultAsync :2326-2333 原样返回 execution.ResultMessage（历史记录仍含旧值）
```

- 无 `ILogger` 注入 `OperationRuntime`，该消息不进入应用日志；但进入**执行记录、审计 payload、HTTP 响应体**三处。
- 仅 update 分支存在状态转换校验（create/delete 无 `StateTransitions` 检查；`StateTransitions` 全文件仅 `:588-590` 一处）。
- 其他带值消息核查：`:549`/`:1376` 为版本号（`expectedVersion`/`snapshot.Version`），`:516` 为记录 ID，均非字段值；`OperationStateMachine.EnsureTransition`（领域定义生命周期）不涉及记录字段值；`CompleteRejectedAsync` 其他调用方的消息来自规则定义文本/业务校验诊断，非记录字段原值。均不在 AUD-003 范围。

### Q10. 如何证明所有相关路径都不再泄漏

1. **AUD-002**：单元测试直接覆盖 `ProjectOutput`/`ProjectEventPayload` 的全部字段状态组合（O01–O07）；真实 PG 集成测试走 HTTP 首次执行 + 幂等重放 + 策略变更后重放（O09–O11），断言响应 `output.data` 不含被拒字段名、DB `operation.execution.output` 与 `operation.outbox_event.payload` 同样不含；O12 用"同一持久化输出 + 两套不同调用者策略"在单元层证明按调用者独立投影，并在集成层用策略变更前后重放证明重放按当前策略重新裁剪。
2. **AUD-003**：真实 PG 集成测试执行触发状态转换拒绝的 Operation，断言：HTTP 响应体原文、`operation.execution.result_message`、`operation.audit_event.payload`（`result_message` 及整段 payload 文本）、重放结果 `error.message` 均不包含哨兵值；同时断言错误码仍为 `OPERATION_STATE_TRANSITION_INVALID`、状态 `rejected`、字段名仍可见（或按允许范围）、正常转换（S10）行为不变。

---

## 3. 修改方案

### 3.1 AUD-002：输出投影统一执行 A3 read 授权

**文件：** `src/backend/Modules/Operation/Operation.Application/Services/OperationReplayOutputProjector.cs`

1. 构造函数增加 `IFieldAccessEvaluator` 依赖：
   ```csharp
   public OperationReplayOutputProjector(IFieldMasker fieldMasker, IFieldAccessEvaluator fieldAccessEvaluator)
   ```
   DI 中 `IFieldAccessEvaluator` 已注册为单例（`AuthorizationApplicationServiceCollectionExtensions.cs:21`），无需改注册代码；`OperationReplayOutputProjector` 本身是单例（`OperationApplicationServiceCollectionExtensions.cs:24`），可安全注入单例。
2. `ProjectRecordEnvelope` 字段循环改为先做结构校验、再做 A3 read 判定、再做掩码/形状校验：
   ```csharp
   var policy = ResolvePolicy(fieldPolicies, fieldId);
   if (policy is not null && !Enum.IsDefined(policy.Level))
       throw ProjectionFailure();

   if (!_fieldAccessEvaluator.IsFieldAllowed(fieldPolicies, fieldId, FieldAccessPurpose.Read))
       continue;

   if (policy?.Level == FieldPermissionLevel.Masked)
   {
       projectedData[fieldId] = valueNode is null ? null : ProjectMaskedValue(valueNode, policy.MaskStrategy);
       continue;
   }

   if (AggregateProperties.Contains(fieldId) || ContainsRelatedEntity(valueNode))
       throw ProjectionFailure();

   projectedData[fieldId] = valueNode?.DeepClone();
   ```
   - 不新增任何授权判断分支：`Hidden`/`WriteOnly`/`Masked`/`usages` 白名单/未定义 Level 全部由 `IFieldAccessEvaluator` 决定；投影器只保留信封结构校验（record_id/version/data、聚合/关联实体 fail-closed）与掩码调用（`IFieldMasker`，与 A3 同一实现）。
   - 不采用 `ProjectReadableData` 整体替换的原因：会丢失 `ProjectRecordEnvelope` 现有的"聚合/关联实体形状字段 fail-closed 抛错"与"未定义 Level 抛错（而非静默丢弃）"语义；两者均需保留。掩码仍走 `IFieldMasker`，不引入第二套掩码实现。
3. `ProjectEventPayload` 复用同一 `ProjectRecordEnvelope`，自动获得 read 判定，无需单独改动。
4. 调用方（`OperationRuntime` 4 处 `ProjectOutput` + 4 处 `ProjectEventPayload`）传参不变；重放路径 `:2271` 已使用当前调用者 `authorizationDecision.FieldPolicies`。
5. 删除信封（`deleted`）路径无字段数据，不改。

### 3.2 AUD-003：状态转换错误消息脱敏

**文件：** `src/backend/Modules/Operation/Operation.Application/Services/OperationRuntime.cs`

1. `:595` 消息改为不含当前值与目标值：
   ```csharp
   var message = $"State transition is not allowed for field '{group.Key}'.";
   ```
   保留字段标识（任务书 §5.2 允许）与错误码 `OPERATION_STATE_TRANSITION_INVALID`；`TryReadStringField` 仍保留（仅用于与 `transition.From` 比较，不外发）。
2. 重放历史记录脱敏（`LoadReplayResultAsync`，`:2326-2333`）：当 `execution.ResultCode == OperationErrorCodes.StateTransitionInvalid` 时，`error.Message` 返回规范消息 `"State transition is not allowed."`（不含字段值；旧记录可能已持久化含值消息）。其他错误码保持原样返回，不影响既有重放语义。
3. 不改 `CompleteRejectedAsync`、`BuildAuditPayload`、`UpdateExecutionAsync` 的写入结构——消息源头脱敏后，执行记录、审计 payload、API 结果三处自然不再含值；审计仍保留 `result_code`、`result_message`、`input`、`record` 等结构（其中 `record`/`input` 的字段脱敏属 AUD-004，不在本次范围）。

### 3.3 修改文件清单与目的

| 文件 | 类型 | 修改目的 |
|---|---|---|
| `src/backend/Modules/Operation/Operation.Application/Services/OperationReplayOutputProjector.cs` | 改 | 注入 `IFieldAccessEvaluator`；`ProjectRecordEnvelope` 输出前执行 A3 `Read` 判定（AUD-002） |
| `src/backend/Modules/Operation/Operation.Application/Services/OperationRuntime.cs` | 改 | 状态转换拒绝消息脱敏（`:595`）；重放 `StateTransitionInvalid` 规范消息（`:2326-2333`）（AUD-003） |
| `tests/Operation.UnitTests/Services/OperationReplayOutputProjectorTests.cs` | 改 | 适配新构造参数；补充 `usages.read` 拒绝/允许、`Masked`+read 拒绝、`compute` 不蕴含 `read` 等单测（O01–O07、O12 单元层） |
| `tests/Operation.IntegrationTests/Security/OperationOutputFieldAuthorizationTests.cs` | 新 | 真实 PG：首次执行/幂等重放/策略变更重放/事件 payload 的字段 read 授权（O09–O11，O08 回归断言） |
| `tests/Operation.IntegrationTests/Security/OperationStateTransitionMessageSecurityTests.cs` | 新 | 真实 PG：状态转换失败消息在执行记录、审计 payload、HTTP 响应、重放中均不含哨兵值（S01–S10） |
| `docs/phase-d-rebuild/remediation/D7-S1-*.md` | 新 | 实施报告、测试报告、独立审查报告（本文件为计划） |

未改：`Authorization/**`（A3 规则语义不动）、`Query/**`、`Workflow/**`、`BusinessData/**`、`Platform.Api/**`、`definitions/schemas/**`、`database/migrations/**`、`src/frontend/**`、既有冻结协议文档。

### 3.4 接口复用方式（不新建授权机制）

- 唯一字段授权判定：`IFieldAccessEvaluator.IsFieldAllowed(..., FieldAccessPurpose.Read)`（A3 已注册单例）。
- 唯一掩码：`IFieldMasker.Mask`（与 A3 `DefaultFieldAccessEvaluator` 注入的是同一单例）。
- 不新增服务、不新增错误码、不新增枚举、不改 `FieldPolicyRule` 契约。

---

## 4. 测试计划

### 4.1 单元测试（`tests/Operation.UnitTests`）

文件：`Services/OperationReplayOutputProjectorTests.cs`（改）——构造改为 `new OperationReplayOutputProjector(new DefaultFieldMasker(), new DefaultFieldAccessEvaluator(new DefaultFieldMasker()))`，既有 4 个用例断言不变（`unruled` 仍输出、Masked 仍掩码、关联实体仍 fail-closed、record_id 不匹配仍 fail-closed）。新增用例：

- `usages:["compute"]` 且 `Level=Read` → 输出不含该字段（`compute` 不蕴含 `read`）
- `usages:["read"]` 且 `Level=Read` → 输出含该字段
- `usages:["read","compute"]` → 输出含该字段
- `Masked` + `usages:["compute"]`（不含 `read`）→ 不输出
- `Masked` + `usages:["read"]` → 掩码输出
- `Hidden`/`WriteOnly` + `usages:["read"]` → 不输出（Level 优先）
- 未定义 `Level` → 抛 `OperationReplayOutputProjectionException`
- `ProjectEventPayload` 对 `usages` 不含 `read` 字段同样剔除
- `ProjectOutput` 的 `children` 子记录应用子实体策略（`usages` 不含 `read` 剔除）
- 同一持久化输出 + 两套不同策略（调用者 A 可读 / 调用者 B 不可读）→ 结果各自独立（O12 单元层）

### 4.2 真实 PostgreSQL 集成测试

**文件 A：`tests/Operation.IntegrationTests/Security/OperationOutputFieldAuthorizationTests.cs`**（继承 `OperationApiTestBase`，复用 `SavePolicyAsync`/`RegisterAndPublishAsync`/`ExecuteOperationAsync` 模式，参照 `OperationFieldComputeAuthorizationTests`）

- O09 首次执行：`sales_order` 字段策略 `order_no: Level=Read, usages:["compute"]`（不可 read）、`customer_name` 等正常字段；执行提交 Operation → HTTP 200 `status=succeeded`，`output.data` 含正常字段、不含 `order_no`；DB `operation.execution.output` 与 `operation.outbox_event.payload` 同样不含。
- O10 幂等重放：同一主体同一幂等键重放 → `idempotency_replayed=true`，输出仍按当前策略裁剪；再将该字段策略改为 `usages:["read"]` 后重放 → 字段仍不出现（已持久化输出不含）；反向用例：执行时 `usages:["read"]` 输出含字段，随后策略改为 `usages:["compute"]` 再重放 → 重放输出不含该字段（证明按当前策略重新投影）。
- O11 幂等结果复用：重放返回 `output.data` 不含被拒字段；`events[].payload.data` 同样不含。
- O08 回归：无记录访问权限主体执行/读取被拒（403，无记录数据），复用现有 `RecordAuthorizationSecurityTests` 语义并加一条断言。

**文件 B：`tests/Operation.IntegrationTests/Security/OperationStateTransitionMessageSecurityTests.cs`**（继承 `OperationApiTestBase`）

- 构造含 `state_transitions`（`field_id=business_status, from="draft"`）的 Operation；创建记录使当前 `business_status` 为哨兵值（如 `"STATUS-SENTINEL-9f3a"` / 数字 / 标识符等，见 S02–S05），执行后：
  - HTTP 200，`status=rejected`，`error.code=OPERATION_STATE_TRANSITION_INVALID`，`error.message` 含字段名 `business_status`、不含哨兵值；
  - DB `operation.execution.result_message` 不含哨兵值；
  - DB `operation.audit_event` 该执行对应 payload 的 `result_message` 及整段 payload 文本不含哨兵值；
  - 同幂等键重放（若配置幂等）：`error.message` 为规范消息、不含哨兵值；
  - 正常转换（当前值 `draft`）→ `succeeded`、字段更新为 `submitted`（S10）。

### 4.3 测试矩阵映射

**AUD-002（O01–O12）**

| 编号 | 场景 | 层 | 预期 |
|---|---|---|---|
| O01 | read 允许的普通字段 | 单测 + 集成 | 正常返回 |
| O02 | read 禁止的普通字段（`usages` 不含 `read`） | 单测 + 集成 | 不返回字段 |
| O03 | Hidden 字段 | 单测 + 集成（既有） | 不返回 |
| O04 | WriteOnly 字段 | 单测（既有） | 不返回 |
| O05 | Masked 且 read 允许 | 单测（既有）+ 集成 | 掩码值 |
| O06 | Masked 且 read 禁止 | 单测 + 集成 | 不返回 |
| O07 | 无法确定字段策略（未定义 Level / 掩码失败 / 策略字典 null） | 单测 | 拒绝（抛 `OperationReplayOutputProjectionException` / 无输出） |
| O08 | 无记录访问权限 | 集成（回归） | 403 / 无记录数据 |
| O09 | 首次执行裁剪 | 集成 | `output.data`/`execution.output`/outbox 均裁剪 |
| O10 | 重放裁剪 | 集成 | 按当前策略重放裁剪 |
| O11 | 幂等结果复用不绕过 | 集成 | 重放输出与事件 payload 均裁剪 |
| O12 | 不同调用者独立投影 | 单测 + 集成（策略变更重放） | 各自按自身策略 |

**AUD-003（S01–S10）**

| 编号 | 场景 | 断言点 | 预期 |
|---|---|---|---|
| S01 | 普通状态转换失败 | 响应/执行记录/审计 | 消息不含当前值 |
| S02 | 当前值为字符串 | 同上 | 不泄漏 |
| S03 | 当前值为数字（非字符串 → 旧消息输出 `<missing>` 分支） | 同上 | 不泄漏 |
| S04 | 当前值为敏感标识符 | 同上 | 不泄漏 |
| S05 | 目标值（input 中 `business_status`）含敏感内容 | 响应/执行记录/审计 | 不泄漏（消息本就不含目标值，回归断言） |
| S06 | API 返回错误 | HTTP body 原文 | 不泄漏 |
| S07 | 日志路径 | `OperationRuntime` 无 ILogger；以审计 payload/执行记录为持久化观测点 | 不泄漏 |
| S08 | 审计记录 | `operation.audit_event.payload` 原文 | 不泄漏 |
| S09 | 异常传播/重放 | 重放结果 `error.message`（含历史含值记录的脱敏） | 规范消息、不泄漏 |
| S10 | 正常状态转换 | 响应/记录状态 | 行为不变 |

### 4.4 回归测试命令（真实 PG）

```bash
export PG_TEST_CONNECTION_STRING='Host=localhost;Port=5435;Database=postgres;Username=postgres;Password=postgres'
dotnet build LowCodePlatform.sln -v q --nologo
dotnet test tests/Operation.UnitTests --no-build --nologo
dotnet test tests/Authorization.UnitTests --no-build --nologo
dotnet test tests/Operation.IntegrationTests --no-build --nologo \
  --filter "FullyQualifiedName~OperationOutputFieldAuthorizationTests|FullyQualifiedName~OperationStateTransitionMessageSecurityTests|FullyQualifiedName~OperationFieldComputeAuthorizationTests|FullyQualifiedName~BepFieldAuthorizationTests|FullyQualifiedName~RecordAuthorizationSecurityTests|FullyQualifiedName~OperationWriteModelTests|FullyQualifiedName~OperationApiTests|FullyQualifiedName~IdempotencySecurityTests|FullyQualifiedName~BepAcceptanceTests"
dotnet test tests/Protocol.ContractTests --no-build --nologo
cd src/frontend && npm run typecheck && npm run lint && npm run build
```

测试数据库信息、通过/失败/跳过数量、失败定位须写入 `D7-S1-TEST-REPORT.md`，不得编造。

---

## 5. 兼容性影响

- **API 协议**：不变。`OperationExecutionResult` 结构、错误码 `OPERATION_STATE_TRANSITION_INVALID`、HTTP 200 + `status=rejected` 语义不变；仅 `error.message` 文本变化（本就不是稳定契约，且含值是缺陷）。
- **输出内容**：对未配置 `usages` 的旧策略，输出与现状完全一致（`usages == null` 时 A3 基础规则与现有 Level 分支等价）；仅当策略显式配置 `usages` 且不含 `read` 时，输出由"错误包含"变为"剔除"——这是本次修复目标。
- **A3 契约**：不改 `FieldPolicyRule`、不改 `DefaultFieldAccessEvaluator` 语义、不新增用途常量。
- **数据库**：无 Schema 变更、无迁移；历史 `operation.execution.result_message`/审计 payload 中的旧值保留在库中（不执行数据迁移），但重放路径对 `StateTransitionInvalid` 返回规范消息，不再经 API 外发。
- **既有测试**：`OperationReplayOutputProjectorTests` 仅构造签名适配；`RecordAuthorizationSecurityTests`、`OperationFieldComputeAuthorizationTests`、`BepFieldAuthorizationTests` 等预期无改动（若因构造签名或消息文本出现失败，按真实原因处理并在测试报告说明，不弱化断言）。
- **前端**：无影响（仅类型检查/lint/build 回归）。

---

## 6. 风险与待确认项

1. **"策略缺失默认拒绝"与 A3 旧语义的张力（需负责人确认）**：任务书 §4.2 表格写"策略缺失或无法确定 → 按默认拒绝"，但 §4.1 要求复用 A3 `IFieldAccessEvaluator`，且 §六 禁止修改 A3 字段授权规则整体语义；A3 冻结语义是"字段无规则 → 允许（旧策略兼容）"（`DefaultFieldAccessEvaluator.cs:32-37`，既有单测断言 `unruled: 42` 输出）。本计划处置：**"无法确定"（未定义 Level、策略字典为 null、掩码失败、信封结构非法）一律 fail-closed；"字段无规则"沿用 A3 旧语义允许**，否则将改变 PCR-001/D7 冻结语义并破坏未配置字段策略的既有 Operation 输出。如负责人要求"无规则即拒绝"，需同步修订 A3 语义与既有测试，属于 A3 协议变更（超出本任务禁止范围），请裁决。
2. **历史持久化数据**：旧执行记录/审计 payload 的 `result_message` 已含值，任务禁止 Schema 变更与数据迁移；本计划仅对重放路径脱敏，库内历史行保持原样。若要求清理历史行，需单独授权数据修复任务。
3. **审计 payload 的 `record.before/after` 与 `input` 未按字段策略脱敏**（AUD-004，独立任务，不在本次范围）；本次只消除状态转换消息这一条泄漏路径。
4. **其他拒绝消息**：版本冲突消息含版本号（非字段值）、目标记录 ID（非字段值），不属 AUD-003；业务校验诊断文本来自校验器/规则定义，已核查不含记录原值，不在本次范围。
5. **重放语义细节**：执行记录存储的是执行时已投影输出，策略放宽后重放不会恢复已裁剪字段（安全方向）；策略收紧后重放会进一步裁剪——已在 O10 用例中固定。
6. **构造签名变更**：`OperationReplayOutputProjector` 构造函数增加参数，属内部 DI 类型，非公共协议；仅单测直接构造点需同步。

---

## 7. 验收证据（实施完成后提交）

- 代码 diff（仅 2 个源码文件 + 测试文件），逐条对应 AUD-002 / AUD-003。
- 构建：`dotnet build LowCodePlatform.sln` 0 错误 0 警告。
- 测试：上述命令的真实输出、通过/失败/跳过数、测试库信息（pgserve 5435 / `R:\pgserve-data`）、新增测试清单。
- `docs/phase-d-rebuild/remediation/D7-S1-IMPLEMENTATION-REPORT.md`：修改文件、每项修改对应审查问题、设计落点、兼容性。
- `docs/phase-d-rebuild/remediation/D7-S1-TEST-REPORT.md`：命令与结果、矩阵 O01–O12/S01–S10 逐项证据。
- `docs/phase-d-rebuild/remediation/D7-S1-SECURITY-REVIEW.md`：**独立审查 Agent** 读取代码后出具（不得由实施 Agent 自审替代），对照任务书 §八 十项审查重点逐项结论。
- 冻结协议文件、`database/migrations/**`、`src/frontend/**`、`Authorization/**` 无改动（`git diff --stat` 佐证）。

---

## 8. 明确不做（对应任务书 §六 禁止事项）

不改协议/API 结构/Schema；不新建字段授权服务或第二套授权引擎；不改 A3 规则语义；不扩展计算字段或 Business Expression；不动 Workflow、Query Runtime、UI Runtime；不恢复 `Runtime:LegacyRecordWrites:Enabled`；不删除或弱化既有安全测试；不用 Mock 替代真实 PG 测试；不顺手重构无关代码。若实施中发现必须超出上述范围，停止并提交变更申请。
