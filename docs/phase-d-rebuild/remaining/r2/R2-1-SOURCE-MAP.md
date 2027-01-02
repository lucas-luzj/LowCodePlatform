# R2-1 共享表达式内核：源码映射、实现边界与阻塞项

- 状态：**R2-1A 映射完成；R2-1.2 V1 共享内核迁移已落地（待集中回归）；R2-1.3/1.4/1.5/1.6 尚未全部完成**
- 日期：2027-01-01
- 基线：4cdb4471c2c7caac13fae931af063ebd03244903
- 授权：仅 R1 Batch A（REM-CF-001/002/003/004/005/007/008/009/010/011）
- 权威架构：R1-DEPENDENCY-MAP.md §1–2；DECISION-001.md DEC-01、DEC-07
- 权威契约：R1-PROTOCOL-REGISTER.md；definitions/schemas/remaining/ 对应 Schema 和 vectors
- 工作计划：R2-IMPLEMENTATION-PLAN.md

> 本文是 R2 实施映射，不是协议变更批准。任何与已冻结 Schema/协议语义不一致的行为都必须先提交 Protocol Change Request；不得在代码中自行“补全”冻结合同。

## 1. 架构裁决（不得重新讨论或绕过）

R1 的正式架构已裁定：共享表达式内核是两个独立工程：

- Platform.Expressions.Contracts：AST、类型、函数元数据、预算、计算上下文/结果/错误等跨层稳定契约。
- Platform.Expressions.Engine：解析、静态类型检查、受限求值、函数注册与分派、依赖图算法和预算执行。

依赖方向必须是：

```text
Operation / Workflow-BEP / BQM / Definition
                  |
                  v
       Platform.Expressions.Contracts
                  |
                  v
        Platform.Expressions.Engine
```

Contracts 不引用任何业务模块；Engine 只依赖 Contracts 和基础运行库。任何业务模块不得复制 AST、类型检查、求值器、函数表、依赖图算法或字段授权传播规则。

**不采用**旧 R0 方案中“让 Query/Definition 直接引用 Operation.Domain”的备选方式。R1 已明确禁止 Operation.Domain 成为其他层的公共依赖。Operation.Domain 可以保留 Operation 1.0.0 的兼容门面，但不得成为共享内核本体。

## 2. 现有源码映射

| 现有源码 | 当前职责 | R2-1 处理方式 |
|---|---|---|
| Operation.Domain/Rules/RuleExpression.cs | 旧 Rule AST、操作符/函数/上下文白名单、严格 JSON parser | 旧 1.0.0 AST 语义保留；解析与执行能力迁移到 Engine 的 legacy dialect；旧公开类型由兼容门面适配，禁止复制第二套实现 |
| Operation.Domain/Rules/RuleValue.cs | Missing/Null/Bool/Number/String/List/Unknown 运行值 | 迁移为共享运行时值模型；扩展 V2 必需的 date/datetime/UUID/enum/reference/money/quantity 等类型；V1 映射行为保持 |
| Operation.Domain/Rules/RuleTypeChecker.cs | 旧 AST 静态类型检查，类型仅覆盖 Unknown/Null/Bool/Number/String/List | 搬入共享 Engine；新增按字段元数据提供的类型环境、Money/Quantity 类型兼容检查和 V2 诊断 |
| Operation.Domain/Rules/RuleEvaluator.cs | 旧 AST 解释执行、三值逻辑和执行预算 | 搬入共享 Engine；V1 保留原函数/运算符语义及旧预算；V2 独立使用冻结的表达式预算与模式白名单 |
| Operation.Domain/Rules/RuleEvaluationContext.cs | 字段、输入、请求上下文读取 | 拆分 legacy V1 context 与服务端构造的 V2 computation context；V2 禁止请求上下文引用，客户端不能注入主体/部门/策略版本 |
| Operation.Domain/Rules/RuleExpressionFields.cs | 旧 AST 的 field_ref/input_ref 遍历 | 移入 Engine 通用 AST visitor；支持 V2 的 field_path_ref / aggregate_ref，并保留确定性去重和遍历预算 |
| Operation.Application/Validation/OperationDefinitionValidator.cs | Operation 定义的 Schema、V1 AST 与类型检查 | 保持 Operation 1.0.0 的现有校验入口；改为调用共享 Engine 的 V1 dialect，不改变已发布操作定义语义 |
| Operation.Application/Services/OperationRuntime.cs | 事务内表达式执行、BuildComputeView、EnsureComputeReferencesAllowed | 先保持旧 Operation 规则路径；计算字段专用执行必须走 A3 依赖闭包授权端口，不能把现有 Compute 单用途检查等同于完整计算字段权限 |
| Operation.Application/Bep/BepRuntime.cs / Operation.Domain/Bep/BepGraphValidator.cs | BEP 计算节点解析/运行与节点图校验 | 评估并迁移到共享 Engine；BEP 旧定义保持兼容。字段依赖 DAG 与 BEP 节点 DAG 是不同概念，禁止混用 |
| Workflow.Application/Services/WorkflowExpressionEvaluator.cs / Workflow.Domain/Workflows/WorkflowDefinitionValidator.cs | Workflow 对旧 Rule AST 的校验/求值 | 改为引用共享 Contracts/Engine，不再依赖 Operation.Domain 的 Rule 实现；保持旧表达式行为 |
| Authorization.Application/Abstractions/FieldAccessAbstractions.cs 与 DefaultFieldAccessEvaluator.cs | A3 唯一字段读/算授权判定 | 继续复用；不得在 Engine/BQM/Definition/Operation 自建字段权限判断器。依赖闭包由 A3 专用服务编排，单字段判定仍由该接口执行 |
| Query.Application/Validation/QueryValidator.cs、QueryRuntime.cs | BQM 查询校验和结果投影 | 只消费计算字段目录、依赖闭包授权服务与 Engine；首版只允许冻结 display 投影，不实现 query 计算/筛选/排序/聚合/导出 |
| Definition.Application/Validation/FieldValidator.cs、发布快照 | 字段定义合法性和发布 | 只消费 Contracts 的计算字段模型/验证端口；依赖图及类型检查委托共享 Engine；发布快照固定表达式、依赖图、函数版本与引擎语义版本 |

### 2.1 兼容要求

- Operation/BEP/Workflow 已有 operation/expression/1.0.0 不得改变解析、函数、三值逻辑、错误码、预算默认值或执行结果。
- 计算字段只使用 R1 冻结的 AST v2 profile；不能把 V1 的 context_ref、not_in 或二元 coalesce 自动带入 V2。
- V2 的 field_path_ref / aggregate_ref 必须按节点结构解析，不允许将关系路径拼成自由字符串。
- 解析/类型检查/求值的权威实现只存在于 Engine；旧模块的 facade 不得再保留平行 switch。

## 2.2 R2-1.2 V1 迁移现状（2027-01-01 源码核查）

以下代码路径已显示 OperationV1 的解析、静态类型检查和解释执行集中在共享 Engine；Operation.Domain 保留兼容公共类型/异常映射门面：

| 职责 | 当前共享实现 | 兼容调用路径 |
|---|---|---|
| 解析与 AST | `Platform.Expressions.Engine/Parsing/LegacyOperationV1ExpressionParser.cs` | `Operation.Domain/Rules/RuleExpression.cs` 将 Engine AST 映射为既有 RuleExpression |
| 静态类型检查 | `Platform.Expressions.Engine/Typing/LegacyOperationV1TypeChecker.cs` | `Operation.Domain/Rules/RuleTypeChecker.cs` 只适配环境与诊断 |
| 解释执行/预算 | `Platform.Expressions.Engine/Evaluation/LegacyOperationV1Evaluator.cs` | `Operation.Domain/Rules/RuleEvaluator.cs` 只适配预算、上下文和值 |
| Workflow 执行 | 同一 V1 Parser/Evaluator | `Workflow.Application/Services/WorkflowExpressionEvaluator.cs` 直接调用共享 Engine |
| Workflow 定义校验 | 同一 V1 Parser | `Workflow.Domain/Workflows/WorkflowDefinitionValidator.cs` 引用 Engine Parser |

依赖方向也已在 `Operation.Domain.csproj` 中指向 `Platform.Expressions.Engine.csproj`；Workflow Domain/Application 源码直接引用 Engine。当前源码核查未发现 Operation.Domain 被 Workflow/Query/Definition 当作共享表达式内核依赖的证据。

**剩余核查责任（不能仅凭源码搬迁宣称 V1 兼容验收完成）：**
- R2-5 统一回归必须覆盖历史 Operation/BEP/Workflow 正向表达式、Missing/Null/Unknown 三值逻辑、函数边界、错误码/诊断路径及原预算默认值。
- 确认 BEP validator/runtime 的所有 V1 解析/执行入口均经过兼容 facade；禁止出现新建的本地 AST switch。
- 检查所有 csproj 依赖图，确认除 Operation 兼容门面外没有业务模块反向引用 Operation.Domain。

### 2.3 R2-1.3 V2 null-skip 回归增量（2027-01-01）

- `ComputedFieldV2Evaluator` 对 Registry `null_semantics=skip` 的 `min/max` 在过滤后只剩一个有效参数时已返回该值；原始调用参数数量仍在过滤前按 Registry 签名校验，全部被跳过时返回 Null。
- 新增 evaluator 单元用例覆盖 min/max 各自的“一个有效值 + 一个 Null”以及“全部 Null”路径。
- 本次只增加回归用例，尚未执行测试；进入 R2-5 集中回归队列。

## 3. R1 冻结计算字段契约到实现的对应关系

| 冻结协议 | Schema / 核心契约 | R2 实现责任 |
|---|---|---|
| REM-CF-001 | computed-field-definition.schema.json | Definition 字段级 computed 元数据校验；首版 display/business；query/stored 发布期拒绝 |
| REM-CF-002 | computation-expression-v2.schema.json | V2 封闭 AST、字段路径/聚合节点、禁用 context_ref、未知字段/节点/属性 fail-closed |
| REM-CF-003 | function-registry.schema.json | 唯一版本化 Registry；签名、参数数量/类型、返回类型、deterministic、null_semantics、mode_allowlist 由同一元数据驱动 |
| REM-CF-004 | dependency-graph.schema.json | Definition 发布期构建依赖图、缺失引用/自环/传递环拒绝、稳定拓扑序和预算校验 |
| REM-CF-005 | computation-protocol.schema.json | 服务端构造 Context；类型化 Result；错误码/消息不包含依赖值、中间结果或存在性 |
| REM-CF-007 | R1 登记册类型兼容与精度语义 | Money/Quantity/Decimal 的静态和运行时类型检查；币种/单位/scale/rounding 校验 |
| REM-CF-008 | 四种模式边界 | display 服务端投影；business 事务内且须通过 Operation/A3 前置；query/stored fail-closed |
| REM-CF-009 | 权限传播 | 依赖闭包的 read + compute 授权、Hidden/WriteOnly/Masked 拒绝、缓存隔离；调用 A3，不复制 PDP 规则 |
| REM-CF-010 | BQM display 接入 | 已授权投影后计算、不落库、不参与 filter/sort/group/aggregate/export；第二道 derived 防御 |
| REM-CF-011 | compute 用途执行点 | 明确消费 FieldUsageCompute；不得用 read 替代 compute；缺少必需用途则拒绝 |

## 4. 类型、函数和预算的实施边界


### 2.4 R2-1.3 固定 Registry 生产加载增量（2027-01-01）

- `function-registry.1.0.0.json` 已作为嵌入资源进入 `Platform.Expressions.Engine` 程序集；`JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault()` 只加载仓库固定版本，不接收请求方提供的 Registry JSON。
- `OperationApplicationServiceCollectionExtensions` 通过 `TryAddSingleton<IExpressionFunctionRegistry>` 将该固定 Registry 注册进生产 DI 容器；加载失败会使服务启动组合失败，不回退到空 Registry 或动态输入。
- 新增 embedded artifact loader 测试；尚未执行构建/测试。V2 evaluator/TypeChecker 尚未接入 Definition/BQM/Operation 生产消费链，不能据此宣称计算字段生产能力已启用。
### 4.1 类型系统

V1 的 RuleValueType 只有 Unknown/Null/Bool/Number/String/List，不能直接承载 V2。共享内核必须有明确的静态类型与运行值模型，至少覆盖冻结结果类型和字段元数据中使用的：

- 基础类型：string、integer、decimal、boolean、date、datetime、uuid、enum、reference、list；
- 复合值：money {amount,currency}、quantity {value,unit}；
- 控制值：Missing、Null、Unknown（保持三值语义，不把 Missing 偷换成 Null）。

类型规则必须拒绝无定义的隐式转换。money 算术要按币种约束，quantity 算术要按单位约束；decimal/money/quantity 结果须按目标字段 type_config 的 precision/scale/rounding 校验。不得用字符串拼接或 JSON 数值猜测类型。

### 4.2 Function Registry

Registry 是函数签名、返回类型、确定性、空值语义、版本和模式白名单的唯一事实来源。Schema 函数枚举、解析校验、类型检查和求值分派必须通过一致性生成/测试对照 Registry；不能再分别维护常量集合与多份 switch。

- 保留 V1 函数语义作为 legacy dialect，不让 V2 新模式反向改变它们。
- V2 只启用已登记、deterministic=true 且 mode_allowlist 包含当前模式的函数。
- 禁止 now/random、IO、网络、反射、动态代码、SQL、任意脚本。
- 时区语义必须显式，不得读服务器本地时区或当前时间。

### 4.3 预算

- V1 继续使用现有 RuleEvaluationBudget，不在迁移时静默收紧或放宽。
- V2 使用冻结预算：表达式深度 ≤16、表达式节点 ≤128、依赖深度 ≤8、依赖节点 ≤64、直接扇出 ≤32。
- V2 求值步数和超时应按冻结协议的统一 Engine 预算入口执行；不得让 Operation、BQM 和 Definition 各自设不同阈值。
- 预算溢出返回 COMPUTED_FIELD_BUDGET_EXCEEDED；不返回表达式片段、字段值或中间值。

## 5. A3 计算依赖授权：必须是独立执行闭环

当前 IFieldAccessEvaluator 支持 Read / Compute，但单次 FieldAccessPurpose.Compute 判定并不等于计算字段的完整依赖闭包授权。

R2 必须在 A3 建立一个供 BQM/Operation 调用的计算依赖授权服务（具体端口名按 R1 Contracts 实施）：

1. Definition 提供已发布、版本固定的依赖闭包字段集合；Engine 不查权限、不读取数据库。
2. A3 对依赖闭包逐字段执行冻结要求的用途判定。按 REM-CF-009/011，read 与 compute 独立，不得互相替代；策略 usages == null 仅按冻结的旧策略兼容语义处理。
3. Hidden/WriteOnly/Masked 依赖不得作为原值输入；不得先读取原始 Json，再在计算后过滤结果。
4. 一旦任一依赖被拒绝，整个计算请求 fail-closed；外部错误不得泄露被拒字段的值、具体路径或字段存在性。
5. 只有 A3 授权完成后，调用方才可组装可计算输入；结果输出再按结果字段 read 授权与最严依赖限制裁剪。
6. 缓存键至少绑定主体、有效部门、策略版本、应用/实体/定义版本、表达式/引擎语义版本；不能跨主体共享授权结果。

注意：现有 Operation BuildComputeView / EnsureComputeReferencesAllowed 是 Operation 规则路径的既有安全修复，不自动等于 V2 的传递依赖闭包服务。BEP 若无法提供上述 A3 授权闭环，不得作为 business 计算字段执行入口。

## 6. ComputationResult 的 Money/Quantity 序列化（R2-DEC-01 已批准）

**R2-DEC-01 已批准；Schema/Contracts typed union 已新增，Engine/生产 consumer 接线与验证仍待完成**

源码/向量核对发现：

- REM-CF-001 正向向量 valid_display_field 将 quantity × unit_price 的结果声明为 result_type=money。
- D-ADR-003 和 REM-001 类型语义定义 money 为 {amount,currency}，quantity 为 {value,unit}，并要求币种/单位一致性校验。
- 但当前冻结 computation-protocol.schema.json 的 Result value 仅接受 string/number/boolean/null，不接受 money/quantity 对象，也没有必填的结果类型 discriminator。

**R2-DEC-01 已批准；在实现与验收完成前：**

- 可以实现内部 Money/Quantity 强类型值与静态类型/算术检查；
- 必须先升级 computation-protocol Result.value 为带 value_type discriminator 的封闭 tagged union；落地前不得直接把对象塞入旧 Result value；
- 不得通过把 money 降级为裸 decimal/字符串来规避币种语义；
- 对依赖该序列化合同的 BQM display 正式输出暂列 BLOCKED: CONTRACT_CONFLICT；其他可独立验证的 Engine 单测/类型检查可以继续。

已批准语义见 R2-PROTOCOL-DECISION-PROPOSALS.md §2（R2-DEC-01）；新增版本化 `computation-protocol/1.1.0` Schema/vectors、`ComputationResultValue` tagged union、严格 JSON converter 与固定 kind/version 的 `ComputationResult`。Engine serializer 已固定输出 1.1.0，masked 时强制 typed null；Query 的 `ComputedFieldDisplayProjector` 已在生产投影中调用该 serializer。新增真实 PG + HTTP 集成测试源码覆盖 Definition publish snapshot → A3 → BQM typed display → 不落库，尚未执行。显式 snapshot_id pin 与历史协议读取仍待核验。

## 7. 实施分解与验收门禁

| 子阶段 | 交付 | 退出门禁 |
|---|---|---|
| R2-1.1 工程骨架 | Contracts/Engine 独立 csproj；Engine 只依赖 Contracts；Solution 注册 | dotnet build；依赖方向架构测试 |
| R2-1.2 V1 兼容迁移 | 旧 AST/parser/type-checker/evaluator 移至 Engine；Operation facade 与 Workflow/BEP 调用改为 Engine | Operation/Workflow/BEP 原测试全部保留通过；旧 V1 JSON 语义对照测试 |
| R2-1.3 V2 AST 与 Registry | V2 AST parser、strict profile、versioned Function Registry、类型检查和求值 | R1 所有 AST/Registry vectors 正反向；未知节点/函数/context_ref fail-closed |
| R2-1.4 类型与依赖图 | Money/Quantity/DateTime typed model；依赖收集、DAG、cycle 和冻结预算 | 类型矩阵、币种/单位不匹配、深度/节点/扇出/环负向测试 |
| R2-1.5 A3 依赖闭包端口 | read/compute 决策、Hidden/WriteOnly/Masked 拒绝、策略版本绑定缓存 | Authorization 单测 + 真实 PG/HTTP 负向；不泄露字段值/存在性 |
| R2-1.6 首个生产消费方 | Definition publish snapshot → BQM display 的源码链已接通；business 等 Operation/BEP 授权闭环完成后再启用 | 真实 PG/HTTP、历史版本纯读、snapshot_id pin 核验、BQM display 仅投影且不参与查询操作 |

未经该子阶段门禁，不得进入下一子阶段。R2-DEC-01 已授权的 Result schema amendment 不得静默改写历史 1.0.0；其他未批准协议冲突仍须单独提交 PCR。

## 8. 当前 R2-1 状态（2027-01-01 主线复核）

以下状态按当前 `main` 源码复核；“代码已存在”不等于子阶段门禁已通过。

| 子阶段 | 当前代码状态 | 仍需完成的验收/缺口 |
|---|---|---|
| R2-1.1 工程骨架 | **代码已存在**：独立 Contracts/Engine csproj 已加入 Solution；Engine 仅引用 Contracts | 依赖方向架构测试与完整 CI 证据仍需确认 |
| R2-1.2 V1 兼容迁移 | **主要代码已存在**：Operation Rule parser/type-checker/evaluator 为共享 Engine 兼容门面；Workflow 直接调用 Engine V1 parser/evaluator；BEP 经 Operation 兼容门面消费 | 需以全部 Operation/BEP/Workflow 历史回归测试证明 1.0.0 行为不变 |
| R2-1.3 V2 AST/Registry | **主要代码已存在，BQM display 已接入**：严格 V2 parser/evaluator、类型检查、固定 Registry；Definition snapshot 固定 Registry id/version/hash，Query projector 校验固定资源版本和 SHA-256 | 冻结 Schema/vectors、完整函数/类型矩阵、版本漂移与历史兼容仍待 R2-5；Operation business-mode consumer 未接入 |
| R2-1.4 类型/依赖图/预算 | **主要代码已存在**：内部 Money/Quantity 类型、类型检查、依赖图构建、循环/深度/节点/扇出预算 | 完整类型矩阵、精度/舍入、Money/Quantity typed result 及边界负向测试仍待 R2-5 |
| R2-1.5 A3 依赖闭包授权 | **本地依赖 display 链已接入**：Query projector 在 SQL 前调用 `IComputedFieldAuthorizationEvaluator`，对根字段/依赖字段执行 A3 read + compute、逐实体 record scope 与 policy revision 检查 | 新增真实 PG/HTTP 负向测试待执行；relationship_path/aggregate_ref 跨实体依赖尚未解析，Operation business-mode consumer 未接入，继续 fail-closed |
| R2-1.6 Definition/BQM display | **生产源码链已接通，IMPLEMENTED_NOT_VERIFIED**：Definition 1.1 schema/semantic validator；发布时构建并原子持久化 computed_definition_snapshot；QueryRuntime 在 SQL 前读取精确版本快照、校验哈希/Registry/Engine、A3 授权后执行 display 并输出 typed Result | 真实 PostgreSQL + HTTP 集成测试待执行；核验 snapshot_id 外部 pin、历史纯读、typed Money/Quantity 与跨实体依赖边界；query/stored 继续拒绝 |

### 2.6 R2-1.4 内部强类型算术回归增量（2027-01-01）

- 增加 Money/Quantity evaluator 用例：不同 currency 的 add/sub/compare、不同 unit 的 add/sub/compare 必须以 `COMPUTED_FIELD_TYPE_MISMATCH` 失败；Money × Quantity 两种操作数顺序均保留货币单位。
- 这些用例仅验证内部强类型语义，不改变冻结 ComputedFieldV2 Result Schema；Money/Quantity 对外对象序列化仍受 PCR-CF-13 阻塞。
- 本次未执行测试，进入 R2-5 集中回归。

### 当前阻塞与安全边界

R2-1.6 剩余协议缺口见 [R2-1.6-PROTOCOL-BLOCKERS.md](R2-1.6-PROTOCOL-BLOCKERS.md)。Definition 已通过不可变 1.1.0 schema 和 computed_definition_snapshot 承载本地计算字段依赖图；BQM display 生产调用链已接通。剩余问题是 relationship_path/aggregate_ref 跨实体解析、snapshot_id 外部 pin 语义核验及真实 PostgreSQL + HTTP 验收；不得据此开放 query/stored 或 Operation business-mode。

- 当前主线 CI 尚未取得最新提交的最终结果；不能把上述实现标记为通过。
- Function Registry artifact 是版本化静态输入，运行时必须按精确版本加载，不能从客户端请求接收 Registry。
- A3 不解析表达式、不读取记录、不执行计算；Definition 负责提供发布快照依赖闭包，BQM/Operation 负责先执行 A3 授权并应用每个实体的记录范围。
- PCR-CF-13 仍未获批：Money/Quantity 只允许内部强类型运算与测试，不得对外序列化为违反冻结 Result Schema 的对象。

### 2.5 R2-1.3 Registry 函数覆盖增量（2027-01-01）

- 新增 `ComputedFieldV2EvaluatorTests.Evaluate_ImplementsEveryFunctionInThePinnedProductionRegistry`，直接加载嵌入的固定 Registry，并对 15 个生产白名单函数逐一执行代表性参数用例，防止 Registry 声明与 evaluator 实现分叉。
- 覆盖 abs/ceil/coalesce/contains/ends_with/floor/len/lower/max/min/round/starts_with/trim/trunc/upper；仅测试用例已写入，未执行。
- 该测试不替代 type checker 对签名/参数类型/模式 allowlist 的验证，也不解决 PCR-CF-13 的 Money/Quantity Result 序列化冲突。

### 2.7 R2-1.4 类型矩阵回归增量（2027-01-01）

- `ComputedFieldV2TypeCheckerTests.Check_UsesExactDateAndDateTimeTypesAndPreservesTypedArithmetic` 增加 DateTime 同类型排序比较、Date 与 DateTime 混比拒绝、Money × Quantity 保留币种、Money / Number 保留 Money 类型的正负向用例。
- 该用例补充静态类型矩阵，不代表 Date/DateTime 时区语义、decimal 精度/舍入边界、Money/Quantity 外部 Result 序列化或生产消费链已验收；测试未执行，进入 R2-5。

### 2.8 R2-1.4 Null 三值语义类型检查对齐（2027-01-01）

- 修复 V2 TypeChecker 与 Runtime Null 传播不一致：逻辑/条件表达式允许 Null 作为三值输入；数值、Money、Quantity 与 concat 在 Null 与合法操作数组合下保留静态结果类型；`in`/`contains` 的 Null 传播不绕过非 Null 操作数的 List/Boolean 类型约束。
- 新增正向/负向类型检查测试，覆盖 Null + Decimal、Money + Null、Null × Quantity、Null and Boolean、Null 条件分支、Null in List，以及错误的非 Boolean/List 另一侧仍被拒绝。测试未执行，进入 R2-5。
- V2 evaluator 现在在执行任何分支前通过共享 AST visitor 独立核验结构节点数与深度预算；`MaxNodes` 不再依赖实际执行步数，因此 `false AND` / `true OR` 等短路表达式不能隐藏超预算的未执行分支。`MaxSteps` 仍单独限制实际执行步数；求值器在根节点返回后再次检查时间预算，避免最后一个长函数调用超时后仍返回成功。新增短路 AST 超节点预算负向测试（未执行）。

### 2.9 R2-1.4 算术失败边界回归增量（2027-01-02）

- 新增 V2 evaluator 测试覆盖除零、取模零与 Int64 加法溢出；三类情况均要求返回稳定的 `COMPUTED_FIELD_EVALUATION_FAILED`，不得返回部分/非有限数值。
- 仅新增 Engine 纯单元测试源码，未执行；不改变冻结表达式 Schema、Result Schema 或计算字段生产接线状态。

### 2.10 Typed scalar equality regression increment（2027-01-01，未执行）

- 新增 V2 evaluator 正向测试，验证 Date、DateTime（同一 UTC instant 的不同时区表示）、Uuid、Enum、Reference 五类 typed scalar 的 equality 结果稳定；不涉及将 Money/Quantity typed Result 对外序列化。
- 该测试补齐纯 Engine 类型行为覆盖；Definition 发布快照、依赖图持久化、关系路径解析及 Query/BQM 生产接入仍受 R2-1.6 协议阻塞。

## Definition schema 1.1.0 slice (IMPLEMENTED_NOT_VERIFIED)

- Added immutable common envelope/field/entity 1.1.0 schema URIs. Entity-only version dispatch; Application and Relationship remain 1.0.0. Legacy schema files and URIs remain untouched.
- Added ComputedFieldDefinitionValidator to the default Definition pipeline: identity/type/readonly/default checks, strict ComputationExpressionV2 parse, declared dependency parity, direct self-cycle rejection, and local-field static type checking. Relationship/aggregate/input refs remain fail-closed pending snapshot resolver.
- Added valid computed entity sample and schema/semantic tests. Not executed.
