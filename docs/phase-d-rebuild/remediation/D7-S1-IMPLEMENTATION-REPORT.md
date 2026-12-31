# D7-S1 实施报告（Implementation Report）

**任务编号：** D7-S1（AUD-002、AUD-003）
**分支：** `fix/d7-s1-output-security`（基线 `main` @ `325885a7be55d60a55613220c68bea4792f17c4d`）
**状态：** 已实施，待独立审查
**对应计划：** [D7-S1-IMPLEMENTATION-PLAN.md](D7-S1-IMPLEMENTATION-PLAN.md)（已批准实施）

---

## 1. 修改文件清单

| 文件 | 变更 | 对应审查项 |
|---|---|---|
| `src/backend/Modules/Operation/Operation.Application/Services/OperationReplayOutputProjector.cs` | 构造函数注入 A3 `IFieldAccessEvaluator`；`ProjectRecordEnvelope` 字段循环在掩码/形状校验前执行 `IsFieldAllowed(..., FieldAccessPurpose.Read)` | AUD-002 |
| `src/backend/Modules/Operation/Operation.Application/Services/OperationRuntime.cs` | `:595` 状态转换拒绝消息去除当前字段值；`LoadReplayResultAsync` 重放 `OPERATION_STATE_TRANSITION_INVALID` 时返回规范消息 | AUD-003 |
| `tests/Operation.UnitTests/Services/OperationReplayOutputProjectorTests.cs` | 适配构造签名；新增 8 个用例（`usages` 白名单、`Masked`+read、`Hidden/WriteOnly`+read、未定义 Level、策略字典 null、双调用者独立投影、事件 payload、子记录策略） | AUD-002 |
| `tests/Operation.IntegrationTests/Security/OperationOutputFieldAuthorizationTests.cs` | 新增（6 个用例，真实 PG） | AUD-002 |
| `tests/Operation.IntegrationTests/Security/OperationStateTransitionMessageSecurityTests.cs` | 新增（6 个用例，真实 PG；含历史旧消息重放脱敏） | AUD-003 |
| `docs/phase-d-rebuild/remediation/D7-S1-*.md` | 计划、实施报告、测试报告、独立审查报告 | 交付物 |

未改动：`Authorization/**`（A3 规则语义、契约、错误码均未动）、`Query/**`、`Workflow/**`、`BusinessData/**`、`Platform.Api/**`、`definitions/schemas/**`、`database/migrations/**`、`src/frontend/**`、既有冻结协议文档、既有安全测试断言。

## 2. 设计落点

### 2.1 AUD-002：输出投影统一执行 A3 read 授权

`OperationReplayOutputProjector`：

```csharp
public OperationReplayOutputProjector(
    IFieldMasker fieldMasker,
    IFieldAccessEvaluator fieldAccessEvaluator)
```

`ProjectRecordEnvelope` 字段循环：

```csharp
var policy = ResolvePolicy(fieldPolicies, fieldId);
if (policy is not null && !Enum.IsDefined(policy.Level))
    throw ProjectionFailure();

// Single authoritative A3 read decision (Hidden/WriteOnly/Masked/usages whitelist).
if (!_fieldAccessEvaluator.IsFieldAllowed(fieldPolicies, fieldId, FieldAccessPurpose.Read))
    continue;

if (policy?.Level == FieldPermissionLevel.Masked) { /* mask via IFieldMasker */ continue; }

if (AggregateProperties.Contains(fieldId) || ContainsRelatedEntity(valueNode))
    throw ProjectionFailure();

projectedData[fieldId] = valueNode?.DeepClone();
```

- 授权判定唯一来源：`IFieldAccessEvaluator.IsFieldAllowed`（A3 单例，`AuthorizationApplicationServiceCollectionExtensions.cs:21`）；掩码唯一来源：`IFieldMasker`。未新增服务/错误码/枚举，未改 `FieldPolicyRule`。
- 覆盖全部输出路径：`ProjectOutput`（update `:792`、create/主从 `:1193`、delete `:1464`、重放 `:2271`）与 `ProjectEventPayload`（`:824/:1226/:1495/:2308`）都经过 `ProjectRecordEnvelope`；delete 信封无字段数据，未改。
- 重放使用当前调用者 `authorizationDecision.FieldPolicies`（`:2271` 既有实现），修复后同样执行 read 判定。
- 结构校验语义保留：未定义 Level 抛 `OperationReplayOutputProjectionException`；聚合/关联实体形状字段抛异常；`fieldPolicies == null` 抛 `ArgumentNullException`（均 fail-closed）。
- 字段无规则沿用 A3 冻结旧语义（允许）；`Hidden/WriteOnly` 即使 `usages` 含 `read` 仍拒绝；`Masked` 需 `usages` 含 `read` 才掩码输出。

### 2.2 AUD-003：状态转换错误消息脱敏

- `OperationRuntime.cs` 状态转换拒绝消息：`$"State transition is not allowed for field '{group.Key}'."`（仅字段标识，不含当前值/目标值/`<missing>`）。`TryReadStringField` 仍用于与 `transition.From` 比较，不外发。
- 重放：`LoadReplayResultAsync` 对 `ResultCode == OPERATION_STATE_TRANSITION_INVALID` 返回 `StateTransitionReplayMessage = "State transition is not allowed."`，覆盖历史已持久化含值消息的重放外发；其他错误码保持原样。
- 传播链：消息源头脱敏后，`operation.execution.result_message`、`operation.audit_event.payload.result_message`、HTTP 响应 `error.message` 三处均不再含值；错误码 `OPERATION_STATE_TRANSITION_INVALID`、HTTP 200 + `status=Rejected` 语义不变。

## 3. 调查结论修正（对已批准计划 Q3 / §6.5 的事实更正）

实施中发现计划中的一处事实描述有误，已按真实行为实现并更正记录：

- 计划 Q3 写"执行记录 `execution.output` 存的是执行时已投影输出"——**实际不是**：`UpdateExecutionAsync(..., output, ...)` 持久化的是未投影的原始输出信封（`OperationRuntime.cs:838-845`，create `:1296` 附近同构），`BuildAuditPayload` 与 Outbox 记录同样保存原始 `output`/`payload`。返回给调用者的 `OperationExecutionResult.Output` 与 `Events[].Payload` 是投影后的结果。
- 因此重放时 `LoadReplayResultAsync` 对持久化的原始输出**按当前调用者策略重新投影**：策略收紧则字段被剔除；策略放宽且当前调用者确有 `read` 时字段重新可见（符合任务书"必须使用当前调用者的授权上下文重新投影"的要求）。
- 影响：单元/集成测试相应断言"响应/重放/返回事件"被裁剪，而非"DB 中原始执行输出被裁剪"。DB 内原始 `execution.output` / `outbox_event.payload` / `audit_event.payload` 的字段级脱敏属于 **AUD-004（审计 payload 脱敏）** 范围，本任务未改动，已在 §5 残留风险中列明。
- 该修正不改变修复方案与范围；对调用者可见的输出/重放/事件均按当前调用者 A3 read 策略投影。

## 4. 兼容性影响

- API 协议、错误码、HTTP 语义、Schema、迁移：无变化。
- 未配置 `usages` 的旧策略输出行为不变（`usages == null` 时 `IsFieldAllowed` 与旧 Level 分支等价，含 `unruled` 字段保留）；仅显式配置 `usages` 且不含 `read` 的字段由"错误输出"变为"剔除"（修复目标）。
- `OperationReplayOutputProjector` 构造函数增加 `IFieldAccessEvaluator` 参数：内部 DI 单例类型，DI 解析无需改注册；仅单测直接构造点同步。
- 既有测试：`Operation.UnitTests` 329 通过（原 321 + 新增 8，既有 4 个投影器用例断言未改）、`Operation.IntegrationTests` 130 通过（原 118 + 新增 12）、`Authorization.UnitTests` 204、`Protocol.ContractTests` 14，全部 0 失败。

## 5. 残留风险与未覆盖项（如实披露）

1. **AUD-004 范围**：`operation.audit_event.payload` 的 `record.before/after`、`input`、`output` 仍为原始记录/输出（未按字段策略脱敏）；`operation.execution.output` 与 `operation.outbox_event.payload` 也保存原始信封。这些是服务端持久化数据，不经 Operation 响应/重放直接外发（响应与重放均按当前调用者策略投影）；但审计/Outbox 的字段级脱敏需在 AUD-004 处理。本次 S 测试对审计 payload 的断言限定在 `result_message` 字段（消息路径），未断言整段 payload 不含记录原值——这是 AUD-004 的职责。
2. **重放放宽策略**：当前调用者被授予 `read` 后，重放历史执行会返回该字段（按当前调用者上下文重新投影，符合任务书要求）。若产品要求"历史重放永久固化首次执行可见性"，需另行定义（不在本次范围）。
3. **字段无显式规则**：按负责人批准的 A3 旧语义允许输出；"无法确定"（未定义 Level / 策略字典 null / 掩码失败 / 信封非法）fail-closed。
4. **日志**：`OperationRuntime` 无 `ILogger`，状态转换消息不写应用日志；持久化观测点为执行记录与审计 payload，已覆盖。
5. **幂等主体隔离**：幂等键按主体隔离，跨用户不能重放同一记录；"不同调用者独立投影"以单测（同一持久化输出 + 两套策略）与集成测试（同一主体策略变更前后重放）验证。
6. **历史持久化行**：旧版本已写入 DB 的 `result_message` 含值行未做数据迁移（任务禁止 Schema/数据变更）；重放路径已返回规范消息，不再外发。

## 6. 独立审查与后续处理

独立审查 Agent（D6 QA 角色）自行读代码并重跑构建/测试，结论 **`READY_FOR_MERGE`**，未发现阻断问题（详见 [D7-S1-SECURITY-REVIEW.md](D7-S1-SECURITY-REVIEW.md)）。3 项低风险观察的处理：

1. 历史旧消息重放用例缺失 → 已补 `RejectedTransition_Replay_HistoricalLegacyMessage_IsSanitized`（直接写库构造旧格式 `result_message` 含值行后重放，验证返回规范消息且不泄漏）。
2. 策略字典 null 无显式单测 → 已补 `ProjectOutput_NullFieldPolicies_FailsClosed`。
3. Masked 分支位于聚合/关联实体形状校验之前的既有顺序 → `main` 既有行为，本次未引入也未改动；如需严格形状 fail-closed 另开任务评估。

## 7. 交付与状态

- 构建：`dotnet build LowCodePlatform.sln -v q --nologo` → 0 警告 0 错误。
- 测试：见 [D7-S1-TEST-REPORT.md](D7-S1-TEST-REPORT.md)。
- 独立审查：见 [D7-S1-SECURITY-REVIEW.md](D7-S1-SECURITY-REVIEW.md)（`READY_FOR_MERGE`）。
- 本任务完成不代表 R2 通过，也不代表 Phase D 可启动。
