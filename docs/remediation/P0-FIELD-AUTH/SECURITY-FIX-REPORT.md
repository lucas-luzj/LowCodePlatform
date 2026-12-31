# P0 字段授权旁路修复报告（Operation 表达式 / BEP read 与表达式）

- 决策依据：`DOC-D-REMAINING-DECISION-001` / `DEC-07`（APPROVED_PRIORITY_P0）
- 分支：`remediation/p0-field-auth`（worktree `LowCodePlatform-p0-field-auth`），基线 `749349f`
- 范围：仅修复 GAP-CF-014 / GAP-CF-015 / GAP-REM002-10 中的字段授权旁路；未新增计算字段功能、未改 PCR-001～004 冻结语义、未改迁移与 `docs/phase-d-rebuild/remaining/**`

## 1. 旁路现状（修复前）

| 编号 | 位置 | 现状 | 风险 |
|---|---|---|---|
| GAP-CF-014 | `OperationRuntime.cs:552,613,650-665,673,703,930,961,998,1038,1068,1361,1391`（基线行号） | preconditions / pre-effect rules / effects / invariants / post-effect rules 的 `RuleEvaluationContext` 直接使用 `snapshot.Data` / `mutableData` / `createdData` 原值；仅对变更字段做 write 用途检查 | 规则或 `set_field` 可读取 Hidden / WriteOnly / Masked 字段原值并写入可见字段，形成间接泄漏 |
| GAP-CF-015 | `BepRuntime.cs:34-49,739-820,823-880,1361-1434`（基线行号） | BEP 无 `IAuthorizationPdp`；`read` 节点 `BusinessDataRuntime.GetAsync` 返回整条记录（含全部字段）；`compute`/`decision`/`input_mapping`/`output_mapping`/`loop.exit_condition`/`edge.when` 可引用全部字段；`BuildEvaluationContext` 展平所有 read 数据 | 内部 BEP 节点绕过 A3，读取并传播受限字段到 operation 输入、节点输出、实例上下文与结果 |
| GAP-REM002-10 | `BepRuntime.cs:793,1748-1772` | BEP read 无 PDP/记录范围校验 | 可读取未授权实体/记录 |

## 2. 修复设计

### 2.1 A3 统一字段访问能力（单一权威实现）

新增：

- `Authorization.Application/Abstractions/FieldAccessAbstractions.cs`：`FieldAccessPurpose { Read, Compute }`、`FieldAccessDecision`（`AllowedFields` + `DeniedFields`，仅字段名不含值）、`IFieldAccessEvaluator`
- `Authorization.Application/Services/DefaultFieldAccessEvaluator.cs`：唯一规则实现，复用 `FieldPolicyRule` / `FieldPermissionLevel` / `usages` 与 `IFieldMasker`；在 `AddAuthorizationApplication` 注册为 Singleton（`AuthorizationApplicationServiceCollectionExtensions.cs`）

规则表（`IsFieldAllowed`）：

| 字段策略 | read | compute |
|---|---|---|
| 无规则（旧策略） | 允许 | 允许 |
| `Hidden` | 拒绝 | 拒绝 |
| `WriteOnly` | 拒绝 | 拒绝 |
| `Masked` | 允许（输出掩码） | **拒绝**（不得作为原始计算输入） |
| `Read` / `Edit` | 基础允许 | 基础允许 |
| 未定义 Level | 拒绝（fail-closed） | 拒绝（fail-closed） |
| `usages != null` | 还需包含 `read` | 还需包含 `compute` |

- `read` 与 `compute` 互不蕴含：有 `compute` 无 `read` 可用于计算但不可展示；有 `read` 无 `compute` 可展示不可参与计算。
- `ProjectReadableData`：用于 BEP read 输出，按 read 权限裁剪（Hidden/WriteOnly/缺 `read` 用途字段移除；Masked 调用 `IFieldMasker` 掩码）。

### 2.2 Operation 修复

文件：`Operation.Application/Services/OperationRuntime.cs`；新增 `Operation.Domain/Rules/RuleExpressionFields.cs`（AST 静态遍历收集 `field_ref` / `input_ref`）。

- 注入 `IFieldAccessEvaluator`。
- update / create / delete 三分支所有表达式执行点（preconditions、pre-effect rules、effects、invariants、post-effect rules）：
  1. 静态收集表达式中 `field_ref` 字段名，调用 `IFieldAccessEvaluator.Evaluate(..., Compute)`；若存在 compute 不可用字段 → fail-closed，抛出 `OperationException(OperationErrorCodes.FieldForbidden, "One or more referenced fields are not permitted for computation: <字段名列表>.", 403)`。错误消息仅含字段名，绝不含字段值；异常在事务内抛出，整个事务回滚（无执行/幂等/审计/Outbox 行）。
  2. 表达式求值上下文使用 `BuildComputeView` 裁剪后的数据（仅保留 compute 允许字段），不再直接暴露 `snapshot.Data` / `mutableData` / `createdData` 原值。
- 关键行：update `OperationRuntime.cs:555,560,622,660,680,685,716`；create `:942,945,977,1015,1052,1057,1088`；delete `:1380,1383,1414`；辅助 `:2695,2716`。
- write 用途检查、输出投影/脱敏、幂等、审计、Outbox 逻辑保持不变。

### 2.3 BEP 修复

文件：`Operation.Application/Bep/BepRuntime.cs`。

- 注入 `IAuthorizationPdp`、`IRecordAuthorizationEvaluator`、`IFieldAccessEvaluator`；新增执行级 `FieldAuthorizationScope`（按 read 节点注册其 A3 `FieldPolicies`，所有字段判断委托 `IFieldAccessEvaluator`，不复制规则）。
- `read` 节点（`ExecuteReadAsync`）：
  1. 以实例主体对 `(ApplicationId, ApplicationCode, entity_id, action="read")` 调用 `IAuthorizationPdp`；非 Permit → 节点失败 `BEP_FORBIDDEN`，不读取记录。
  2. 读取后复用 `IRecordAuthorizationEvaluator` 校验记录范围；越权 → `BEP_FORBIDDEN`，不产出数据。
  3. 输出 `data` 经 `IFieldAccessEvaluator.ProjectReadableData` 裁剪：Hidden/WriteOnly/缺 `read` 用途字段不返回；Masked 按策略掩码。裁剪后的输出同时进入节点输出、`runtimeContext`、检查点与实例结果。
- 表达式限制：`compute`、`decision`、`operation.input_mapping`、`end.output_mapping`、`loop.exit_condition`、`read.record_id` 在解析后调用 `EnsureComputeAllowed`（静态 `field_ref` 与指向 read 节点输出的 `input_ref` 路径），引用 compute 不可用字段 → 节点失败 `OPERATION_FIELD_FORBIDDEN`（403 语义），消息仅含字段名、无值。`edge.when` 在裁剪后的上下文求值且受限引用按不匹配处理（fail-closed，无值泄漏）。
- `BuildEvaluationContext` 使用裁剪副本：read 节点输出仅保留 compute 允许字段后再展平为表达式字段与 `input_ref` 上下文，防止通过 `input_ref` 路径读取 Masked 值或形成比较 oracle。
- Resume 路径：对已成功的 read 节点重新评估 PDP 并注册字段策略；若当前策略拒绝则实例失败 `BEP_FORBIDDEN`（fail-closed）。

## 3. 对旧行为 / 旧测试的影响

1. **Operation 旧策略（`usages == null`）**：`Read`/`Edit`/无规则字段仍可 compute，行为不变；`Hidden`/`WriteOnly` 字段即使 `usages == null` 也不再可作为表达式输入（本次修复的旁路）；`Masked` 字段 read/输出掩码不变，但不得作为计算输入。
2. **旧测试更新**：
   - `tests/Operation.IntegrationTests/Security/RecordAuthorizationSecurityTests.cs`：
     - `I05_FieldPolicyEditOrWriteOnly_ModifyingField_Succeeds` 原断言 `WriteOnly` 下引用 `business_status` 的操作成功（不安全行为）。现改为仅 `Edit` 成功；`WriteOnly` 拒绝由新测试覆盖。
     - `I09_FieldPolicyEditWithUsageWhitelistMissingWrite_...` 的 `usages` 由 `["read"]` 调整为 `["read","compute"]`，使其仍精准验证“缺 write 用途被拒”而非提前被 compute 门禁拦截。
     - `I10_FieldPolicyEditWithWriteUsage_...` 的 `usages` 由 `["write"]` 调整为 `["write","compute"]`：该操作规则/不变量引用 `business_status`，P0 后还需 `compute` 用途；测试仍验证 write 用途允许写入。
   - `tests/Authorization.UnitTests/DependencyInjection/AuthorizationApplicationServiceCollectionExtensionsTests.cs`：DI 服务数由 3 改为 4，并断言 `IFieldAccessEvaluator` 注册。
   - `tests/Operation.IntegrationTests/Bep/BepAcceptanceTests.cs`、`BepInstanceAuthorizationTests.cs`：显式构造 `OperationRuntime` 的测试辅助补传 `IFieldAccessEvaluator`（仅测试基础设施）。
3. **BEP 旧行为**：read 节点现在必须先通过 PDP 且返回裁剪字段；无策略/被拒绝主体将失败而非返回全量记录（预期安全修复）。既有使用 `sales_order` + 空 `FieldPolicies` 的 BEP 测试路径保持成功。

## 4. 测试

### 4.1 新增测试

- `tests/Authorization.UnitTests/Services/DefaultFieldAccessEvaluatorTests.cs`：规则表、`read`/`compute` 独立性、`usages` 白名单、未定义 Level、结果仅字段名、read 裁剪与掩码。
- `tests/Operation.IntegrationTests/Security/OperationFieldComputeAuthorizationTests.cs`（真实 PostgreSQL）：规则/效果引用 Hidden、WriteOnly、Masked 计算输入、`usages` 缺 `compute`、`usages` 含 `compute`、旧策略无 `usages` 回归、Masked 未引用时输出仍掩码、create invariant 引用 Hidden、delete rule 引用 Hidden；均校验 403 `OPERATION_FIELD_FORBIDDEN`、错误体不含字段值、无写入/无审计/无 Outbox。
- `tests/Operation.IntegrationTests/Security/BepFieldAuthorizationTests.cs`（真实 PostgreSQL）：read 输出裁剪 + Masked 掩码 + 允许字段正常 compute/decision；compute 引用 Hidden/WriteOnly/Masked 失败且无值泄漏；decision 引用 Hidden 失败；input_mapping 引用 Hidden 失败且 Operation 未执行；未授权主体 read 失败；记录范围越权 read 失败。

### 4.2 命令与结果

构建（0 错误 0 警告）：

```
dotnet build LowCodePlatform.sln -v q --nologo
已成功生成。0 个警告 0 个错误
```

单元测试：

```
dotnet test tests/Authorization.UnitTests/Authorization.UnitTests.csproj --no-build --nologo -v q
已通过! 失败: 0，通过: 204，已跳过: 0，总计: 204

dotnet test tests/Operation.UnitTests/Operation.UnitTests.csproj --no-build --nologo -v q
已通过! 失败: 0，通过: 321，已跳过: 0，总计: 321
```

新增集成测试（真实 PostgreSQL，`PG_TEST_CONNECTION_STRING`）：

```
dotnet test tests/Operation.IntegrationTests/Operation.IntegrationTests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~OperationFieldComputeAuthorizationTests"
已通过! 失败: 0，通过: 10，已跳过: 0，总计: 10

dotnet test tests/Operation.IntegrationTests/Operation.IntegrationTests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~BepFieldAuthorizationTests"
已通过! 失败: 0，通过: 8，已跳过: 0，总计: 8
```

关键回归（真实 PostgreSQL；`OperationApiTests`、`OperationWriteModelTests`、`RecordAuthorizationSecurityTests`、`IdempotencySecurityTests`、`OperationFaultInjectionTests`、`BepAcceptanceTests`、`BepInstanceAuthorizationTests`、`RuleOperationIntegrationTests`、`B5PhaseBEndToEndTests`、`AuditQueryAndMaskingTests` 联合过滤）：

```
dotnet test tests/Operation.IntegrationTests/Operation.IntegrationTests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~OperationApiTests|FullyQualifiedName~OperationWriteModelTests|FullyQualifiedName~RecordAuthorizationSecurityTests|FullyQualifiedName~IdempotencySecurityTests|FullyQualifiedName~OperationFaultInjectionTests|FullyQualifiedName~BepAcceptanceTests|FullyQualifiedName~BepInstanceAuthorizationTests|FullyQualifiedName~RuleOperationIntegrationTests|FullyQualifiedName~B5PhaseBEndToEndTests|FullyQualifiedName~AuditQueryAndMaskingTests"
首轮：失败 1（RecordAuthorizationSecurityTests.I10，旧测试未包含 compute 用途），通过 70，总计 71
```

按上节更新 I09/I10 后单独复跑 `RecordAuthorizationSecurityTests`：

```
已通过! 失败: 0，通过: 12，已跳过: 0，总计: 12
```

（其余 70 项在首轮已通过，I09/I10 更新只影响该测试类。）

## 5. 残留风险与未覆盖项

1. **Operation 输出投影的 `usages` 检查**：按批准范围“输出投影/脱敏逻辑保持不变”，`OperationReplayOutputProjector` 仍仅按 `Hidden`/`WriteOnly`/`Masked` Level 处理，未对 `usages` 白名单缺 `read` 的字段做输出剔除（`usages` 的 read/compute 判定已在 A3 能力中实现并用于 BEP read 裁剪与计算门禁）。若后续要求 Operation 输出也遵循 `usages.read`，需单独变更。
2. **Operation 成功路径审计 payload**：按“审计逻辑保持不变”，成功执行的 `audit_event.payload` 仍包含 `record.before/after` 原值，仅按 `audit_policy.sensitive_fields` 掩码；受限字段值可能出现在内部强审计记录中（不返回给业务主体）。拒绝路径事务回滚，不产生审计行。若要求审计 payload 按 A3 字段策略脱敏，需协议确认。
3. **Operation 状态迁移校验**：`state_transitions` 仍直接读取当前字段值并在失败消息中显示 `from` 值（非表达式上下文，未在批准范围）。当迁移字段被标为 Hidden 时，迁移失败消息可能暴露该字段当前值；建议后续单独修复。
4. **BEP `edge.when` 受限字段引用**：按不匹配（false）处理而非返回 403 节点错误；因求值上下文已裁剪且静态检查拒绝，未发现值泄漏或 oracle，但错误码语义与其他表达式节点不同。
5. **BEP 节点级授权失败语义**：沿用 BEP 既有模型以节点 `Failed` + `error_code`（`BEP_FORBIDDEN` / `OPERATION_FIELD_FORBIDDEN`）返回，HTTP execute 端点仍返回 200 + 实例状态；未改动 BEP 端点/响应契约。实例级 `Get/Resume` 越权仍抛 `OperationException(403)`。
6. **Workflow 表达式 / Query 其他路径**：未在本次批准范围（Workflow 无字段表达式求值；Query 已有独立字段用途检查，未改动）。
7. **未覆盖**：未新增 BEP 审批/Workflow 组合字段策略用例；未做性能压测；`Operation` 创建带子集合场景的表达式计算门禁未单独新增用例（子集合无表达式求值）。
