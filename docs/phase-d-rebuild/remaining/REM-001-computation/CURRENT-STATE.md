# REM-001 计算字段体系 · CURRENT-STATE

- 工作包：DOC-D-REMAINING-001 / REM-001 计算字段体系
- 阶段：Gate R0 调查（只读，未修改任何业务代码/测试/Schema/迁移/协议）
- 基线：分支 `remediation/remaining-r0`，HEAD `20270ec`
- 状态标签：`INVESTIGATING`（调查完成，待 Gate R0 审核）

## 0. 结论摘要

1. **已有受限表达式 AST/解析器/求值器/类型检查器**，位于 Operation 模块：`Operation.Domain/Rules/RuleExpression.cs`、`RuleEvaluator.cs`、`RuleTypeChecker.cs`。它被 Operation、BEP、Workflow 复用（`OperationRuntime`、`BepRuntime`、`WorkflowExpressionEvaluator`），但 **Query / Definition / BusinessData 均未引用**；它只是“Operation 规则表达式”，不是覆盖计算字段四种模式的统一计算内核。
2. **函数白名单是静态硬编码集合**（`RuleFunctions.Allowed`、`RuleOperators`、`RuleContextFields`），不是带签名/类型/版本元数据的 Registry；类型检查器与求值器各自用 `switch` 重复实现函数语义。仅支持 bool / decimal / string / list / null / missing / unknown，**没有 date / datetime / money / quantity / uuid / reference / enum 类型，没有时区语义、币种校验、scale 舍入策略**（只有 `round(x, digits)` 使用 `MidpointRounding.AwayFromZero`）。
3. **没有字段依赖解析、依赖图、循环依赖检测**。仓库唯一环检测是 BEP 节点图（`BepTopologicalSorter` + `BepGraphAnalysis.FindCycleNodes`），与字段依赖无关。
4. **四种模式（display / query / business / stored）均无“计算字段”的真实运行实现**：
   - `display`：服务端与前端均无计算逻辑；
   - `query`：BQM 对派生字段显式拒绝（422 `QUERY_DERIVED_FIELD_UNSUPPORTED`）或隐式投影裁剪；
   - `business`：只有 Operation `set_field` 效果与 BEP `compute` 节点用 `RuleEvaluator` 计算临时值，**不是**计算字段模型（无字段级定义、无依赖、无权限传播、无版本）；
   - `stored`：无计算列/重算表/回填/迁移，记录数据统一存于 `business_record.data` JSONB。
5. **A3 `compute` 用途只有契约常量与策略校验**：`FieldUsageCompute = "compute"` 进入 `AllFieldUsages`、`FieldPolicyValidation`、PDP 白名单交集合并；**全仓零执行点**（Query / Operation / BEP / Workflow 均不检查 `compute`）。
6. **BQM 识别并拒绝派生字段**：`QueryFieldCatalog.IsDerivedField` 检测 `type ∈ {computed,formula,derived}` 或 `is_computed/computed/formula/expression/derived_from` 标记；`QueryValidator.EnsureFieldExists` 在 projection/filter/group_by/aggregates/sort（根与关联）抛 422；`QueryRuntime.ShapeFields` 在显式与隐式投影中裁剪派生字段。第二道防线 `AggregateFieldSql.ResolveField` 未检查 `IsDerived`。
7. **Query Runtime 不支持计算字段**：SQL 始终读取整行 `r0.data` JSONB（`QuerySqlCompiler.cs:73-79`），运行时整形只做读取/裁剪/脱敏，无表达式求值或 SQL 表达式编译。
8. **Operation/BEP 的“business 计算”存在旁路风险**：Operation 表达式直接读取 `snapshot.Data` 原值（不受字段 read 策略约束），仅在写后对“变更字段”做写权限检查；BEP `read` 节点通过 `BusinessDataRuntime.GetAsync` 读取整条记录（无字段策略/脱敏），`compute`/`decision`/`input_mapping` 表达式可引用全部字段，且 BEP `compute` 只有解析校验、无静态类型检查。
9. **无 stored 字段重算机制与并发一致性保证**：无重算请求/任务/状态表，无迁移 011；仅有记录级乐观并发（`version`）与定义版本/映射版本绑定（PCR-003）。
10. **历史版本语义**：已发布定义/映射不可变、记录按 `definition_version` + `mapping_version` 精确绑定并可纯读历史（PCR-003）；但表达式/求值器无引擎版本或表达式版本，无依赖图快照，无法保证未来求值语义变更后历史定义结果不漂移。
11. **当前无计算字段结果泄漏通道（因显式拒绝）**，但已存在“业务规则/ BEP 表达式读受限字段后写入/输出”的间接通道（见 §5、§8），以及聚合/筛选/排序对派生字段若未来放开而无依赖闭包传播时的 oracle 泄漏风险（契约已定稿于 `docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md` §3）。

---

## 1. 表达式能力现状（已有能力）

### 1.1 AST 与解析器

- 位置：`src/backend/Modules/Operation/Operation.Domain/Rules/RuleExpression.cs`
  - 受限 AST 节点：`LiteralExpression` / `FieldRefExpression(FieldId)` / `InputRefExpression(Path)` / `ContextRefExpression(Name)` / `UnaryExpression` / `BinaryExpression` / `ConditionalExpression` / `FunctionCallExpression`（L73-91）。
  - 操作符白名单 `RuleOperators`（L8-32）：`and/or/not/eq/ne/gt/gte/lt/lte/add/sub/mul/div/mod/in/not_in/coalesce`。
  - 函数白名单 `RuleFunctions`（L34-54）：`len/lower/upper/trim/contains/starts_with/ends_with/abs/min/max/round/coalesce`。
  - 服务端上下文白名单 `RuleContextFields`（L56-71）：`principal_id/active_department_id/correlation_id/source/target_record_id/target_entity_id/expected_version`。
  - 解析器 `RuleExpressionParser`（L97-345）：只接受 JSON AST（`kind` 判别），拒绝未知属性/未知节点/未白名单函数/非法字段名；解析深度上限 `OperationContractConstants.MaxExpressionDepth`（L127-130）；字段名正则 `^[a-z][a-z0-9_]{0,149}$`（L99、L200-210）；**不接受任意字符串表达式**。
- 对应 JSON Schema：`definitions/schemas/operation/expression.schema.json`（L1-158，节点与枚举与 C# 白名单一致），BEP schema 通过 `$ref` 复用（`definitions/schemas/bep/bep-definition.schema.json:10-11`）。

### 1.2 类型系统与静态检查

- `src/backend/Modules/Operation/Operation.Domain/Rules/RuleTypeChecker.cs`
  - `RuleValueType`：`Unknown/Null/Bool/Number/String/List`（L5-13）。
  - `RuleTypeEnvironment` 仅含 `Fields/Inputs/Context` 三张字典（L16-55），Context 默认类型硬编码（L36-54）。
  - 静态检查 `Check` / `CheckOrThrow` / `CheckBooleanOrThrow`（L70-112）；二元运算与函数参数/元数检查（L209-417）。
  - **限制**：`FieldRefExpression` 在环境中查不到时返回 `Unknown`（L125-128）；不支持日期/时间/金额/币种/数量/枚举/引用类型；`Add` 只允许数值（L259-269），无字符串拼接；无日期函数、无时区概念。
- Operation 发布期类型检查：`OperationDefinitionValidator.TypeCheckExpressions`（L232-256）只用 `input_schema` 构建输入类型环境（`BuildTypeEnvironment` L262-280），注释明确“聚合字段类型不属于定义文档，保持 Unknown，运行时检查”（L256-259）。

### 1.3 求值器与资源预算

- `src/backend/Modules/Operation/Operation.Domain/Rules/RuleEvaluator.cs`
  - `RuleEvaluationBudget`：`MaxDepth/MaxNodes/MaxSteps/Timeout`（L8-20），默认取 `OperationContractConstants.cs:13-16`：深度 32、节点 500、步数 5000、超时 1000ms。
  - `Evaluate` 先计节点数（L28-44、`CountNodes` L553-587），求值时每步检查步数与超时（L589-616），超限抛 `OPERATION_RULE_BUDGET_EXCEEDED`。
  - 三值逻辑 `RuleValue`：显式区分 `Missing/Null/Unknown/Bool/Number/String/List`（`RuleValue.cs:5-13`）；`null` 传播与 `coalesce` 分离（`RuleEvaluator.cs:160-169,372-383,475-515`）。
  - 数值仅 `decimal`；除零/溢出抛 `OPERATION_RULE_EVALUATION_FAILED`（L186-189、L497-514）；`round` 仅支持 0..28 位、`MidpointRounding.AwayFromZero`（L334-370）。
  - 错误消息不回显字段值（仅操作符/函数/预算信息，L38-40、L59-61、L200、L503-513）。
- 上下文：`RuleEvaluationContext`（`RuleEvaluationContext.cs:9-63`）只接受 `fields/input/context` JSON 与字典，无 IO/时钟/随机/环境访问。

### 1.4 表达式引擎的现有使用点（全仓）

| 使用方 | 位置 | 用途 |
|---|---|---|
| Operation 规则/条件/效果 | `OperationRuntime.cs:553,614,652,674,704,931,962,1000,1039,1069,1362,1392` | 前置条件、规则、`set_field` 效果、不变量 |
| BEP 运行时 | `BepRuntime.cs:670-671,864-865,903-904,978-979,1237-1238,1307-1308,1440-1441` | loop 退出条件、compute 赋值、decision、input/output mapping、edge when、read record_id |
| Workflow | `WorkflowExpressionEvaluator.cs:40-45,79-84` | 步骤输入映射、转移条件 |
| Query | 无引用（grep 证据：`grep RuleEvaluator|RuleExpressionParser src/backend` 仅命中 Operation 与 Workflow） | — |
| Definition / BusinessData | 无引用 | — |

**结论**：表达式内核存在且质量较高（受限 AST、decimal、预算、三值逻辑、测试充分），但归属 Operation、类型系统过窄、与字段/实体/关联/聚合无耦合，**不能直接等同于统一计算字段引擎**（D-ADR-003 也要求“先对齐语义，不能假设可直接引用内部求值器”）。

---

## 2. 安全函数 Registry 现状

- **存在静态白名单，不存在 Registry 抽象**：
  - `RuleFunctions.Allowed`（`RuleExpression.cs:50-53`）与 `expression.schema.json:131-146` 是两份需手工同步的枚举；
  - 解析器校验（`RuleExpression.cs:293-296`）、类型检查（`RuleTypeChecker.cs:305-309`）、求值（`RuleEvaluator.cs:198-201`）各自校验/分发；
  - 没有函数签名、参数类型、返回类型、确定性标记、版本、引入/废弃策略等元数据对象，也没有注册/查询接口。
- 所有函数均为纯函数（无 IO/网络/反射/动态代码/时钟/随机），`RuleEvaluator.cs:23-25` 注释与实现一致。
- **缺口**：计算字段需要金额/币种、日期/时间/时区、字符串拼接、类型转换、聚合引用等能力，现白名单全部缺失；且类型检查与求值器 `switch` 双实现，扩展函数时容易漂移。

---

## 3. 依赖解析与循环依赖检测

- **字段级依赖解析**：不存在。全仓无 `depends_on` / `dependencies` / 依赖图构建代码（Definition 字段 schema 无该属性，`definitions/schemas/definition/field.schema.json:9-88`）。
- **字段级循环检测**：不存在。
- **唯一环检测**：BEP 节点图 `BepTopologicalSorter`（`src/backend/Modules/Operation/Operation.Domain/Bep/BepTopologicalSorter.cs:47-64,112-115`，调用 `BepGraphAnalysis.FindCycleNodes`；隐式环抛 `BEP_CYCLE_NOT_ALLOWED`，仅显式声明 loop 的环允许）。这是**节点图**环检测，不是字段依赖环检测。
- `QueryValidator.ValidateRelationshipsAsync` 有查询关系路径环检测（`QueryValidator.cs:864-869`，`QUERY_RELATIONSHIP_CYCLE`），同样与字段依赖无关。

---

## 4. 四种计算模式现状

| 模式 | 现状 | 证据 |
|---|---|---|
| `display` | **无实现**。服务端不计算派生值；前端 `src/frontend/src` 无 computed/formula 计算代码（grep 无命中）；BQM 对派生字段 422 或裁剪。 | `QueryValidator.cs:947-969`；`QueryRuntime.cs:263-266,284-287`；D-ADR-003 明确拒绝“UI 算一遍、后端又算一遍” |
| `query` | **无实现，显式拒绝**。BQM 请求模型无表达式/计算字段字段；派生字段在任意查询位置 422；聚合/过滤/排序同样被 `EnsureFieldExists` 拦截；SQL 只读取 `r0.data` 原始 JSONB。 | `QueryModels.cs:36-46`；`QueryValidator.cs:309,352,387,447,750`；`QueryFieldCatalog.cs:106-165`；`QuerySqlCompiler.cs:73-79`；`QueryErrorCodes.cs:11`；测试 `QueryFieldUsageValidatorTests.cs:270-286`、`QueryValidatorAggregateTests.cs:433-453` |
| `business` | **仅存在表达式计算能力，不是计算字段模型**。Operation `set_field` 效果用 `RuleEvaluator` 计算并写回记录字段；BEP `compute` 节点对赋值表达式求值写入运行时上下文输出（不落库）。两者都无“计算字段定义/依赖/权限传播/版本/模式元数据”。 | `OperationRuntime.cs:637-665`；`BepRuntime.cs:823-880`；`OperationDefinitionParser.cs:487-512`（效果只校验 field_id 正则）；`BepGraphValidator.cs:254-285,399-411`（compute 只解析表达式，不做类型检查） |
| `stored` | **无实现**。无计算列/计算字段存储表、无重算任务表、无回填、无迁移 011；记录数据统一在 `business.business_record.data` JSONB（`database/migrations/002_business_record.sql:11`），索引仅 `business.storage_index`（`003_record_relation_and_mapping.sql:124`）。 | 迁移 001–010 表清单（见 §7）；`BusinessDataRuntime.cs:128-176` 读路径；无 `recalc/recompute` 命中 |

**模式相关关键细节**：
- 字段定义契约 `definitions/schemas/definition/field.schema.json:23-43` 的 `type` 枚举**不含** `computed/formula/derived`；`extensions`/`type_config` 允许额外属性（L68-71、L85-88），因此“在合法字段上加 `extensions.is_computed` 标记”可绕过 Schema 校验到达 Query，被 `QueryFieldCatalog.IsDerivedField` 捕获并拒绝。
- 字段类型注册表 `DefaultFieldTypeRegistry.Create`（`Definition.Domain/FieldTypes/DefaultFieldTypeRegistry.cs:6-30`）注册 16 个基础类型（13 已实现 + file/array/object 仅定义占位），无计算类型；`FieldValidator.cs:59-69` 要求字段类型必须已注册，未知类型报 `FIELD_TYPE_UNKNOWN`。
- 定义 Schema 校验器 `JsonDefinitionSchemaValidator` 强制加载 field/entity/application/relationship Schema（`JsonDefinitionSchemaValidator.cs:24-32`），因此新增计算字段契约必须修改 `field.schema.json`（及 entity 可选引用）。

---

## 5. A3 `compute` 用途执行点核查

- 契约定义：
  - `src/backend/Modules/Authorization/Authorization.Contracts/AuthorizationContractConstants.cs:27-33`：`FieldUsageRead/Write/Filter/Sort/Aggregate/Export/Compute`；
  - 同文件 L38-48：`AllFieldUsages` 包含 `compute`；
  - `AuthorizationModels.cs:96-101`：`FieldPolicyRule(Level, MaskStrategy, Usages)`；
  - `FieldPolicyValidation.cs:5-35`：校验 usage 必须在 `AllFieldUsages` 中，否则 422 `AUTH_POLICY_INVALID`；
  - `DefaultAuthorizationPdp.MergeUsages`（`DefaultAuthorizationPdp.cs:234-264`）：多角色非 null 白名单取交集（最小权限）。
- **执行点**：全仓 grep `FieldUsageCompute` 仅命中上述契约文件与测试 `tests/Authorization.UnitTests/Contracts/FieldPolicyRuleTests.cs:56-72`（仅验证字符串被接受为合法 usage）。**Query、Operation、BEP、Workflow、Definition、BusinessData 无任何代码检查 `compute`**。
- 对比其他用途执行点（PCR-001/004 已实现）：
  - Query：`read`（`QueryValidator.cs:311,389` + `QueryRuntime.cs:329-343`）、`filter`（L354 + `AggregateFilterSqlCompiler.cs:46-50`）、`sort`（L752）、`aggregate`（L449 + `AggregateSqlCompiler.cs:149-153`）；
  - Operation 写：`write`（`RecordAuthorizationEvaluator.cs:190-201`）。
- 官方文档已确认：`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md` 第 1 节表格与 §7 未纳入项；`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:38-76` 定稿了 `compute` 依赖传播契约但标注“基线无执行点，待 D 层实现”。

---

## 6. BQM 对派生/计算字段的识别与处理

- **识别**：`src/backend/Modules/Query/Query.Application/Validation/QueryFieldCatalog.cs`
  - `Build`（L32-104）读取已发布实体 `content.fields`，为每个字段构造 `QueryFieldMetadata(..., IsDerived: IsDerivedField(...))`（L74-82）；
  - `IsDerivedField`（L106-133）：`logicalType ∈ {computed, formula, derived}`，或字段本体 / `type_config` / `extensions` 中存在派生标记；
  - `HasDerivedMarker`（L135-165）：`is_computed == true`、`computed` 为对象或 `true`、或非空 `formula/expression/derived_from`（对象/数组/字符串）；
  - 派生字段不会生成 `_currency` 合成维度（L87-92 过滤 `!IsDerived`）。
- **拒绝**：
  - `QueryValidator.EnsureFieldExists`（L947-969）：字段存在但 `IsDerived` → 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`；
  - 调用位置：projection（L309）、filter（L352，根与关联）、group_by（L387）、aggregates（L447）、sort（L750）；关系实体使用同一校验（L897-898）。
  - 错误码：`QueryErrorCodes.cs:11`。
- **运行时裁剪**：`QueryRuntime.ShapeFields`（L238-299）显式投影跳过 `IsDerived`（L263-266），隐式投影跳过 `IsDerived`（L284-287）。
- **第二道防线缺口**：`AggregateFieldSql.ResolveField`（`AggregateFieldSql.cs:94-192`）不检查 `IsDerived`，若未来有路径绕过 `QueryValidator`（如直接构造 plan），聚合编译器会把派生字段当普通 JSONB 字段读取空值。
- **契约边界**：BQM JSON Schema `definitions/schemas/query/bqm-query.schema.json` 无表达式/计算字段节点；`QueryRequest` 无计算表达式参数（`QueryModels.cs:36-46`）。

---

## 7. Query Runtime 与 SQL 编译现状

- `QueryRuntime`（`src/backend/Modules/Query/Query.Application/Services/QueryRuntime.cs`）：`QueryAsync`/`AggregateAsync` 流程为 JSON Schema 校验 → `IQueryValidator.ValidateAndAuthorizeAsync` → `IQuerySqlCompiler`/`IAggregateSqlCompiler` → `IQueryExecutor` → `ApplyListFieldSecurity`（L44-105、L151-206）。**没有任何计算/表达式求值阶段**。
- SQL 编译 `QuerySqlCompiler.Compile`（L60-171）：SELECT `r0.id, r0.version, r0.data` 整行（L73-79），投影字段不下推；过滤/排序/聚合均编译为对 `r0.data` JSONB 的受控表达式（`AggregateFieldSql.cs:88-192`）；无表达式索引/计算列。
- 聚合：`AggregateSqlCompiler` 校验 `group_by`→read、aggregates→aggregate（L88-92、L149-153）；货币混用检查 `EnsureMoneyCurrencySafe`（`QueryValidator.cs:478-512`）。派生字段在 validator 已被拒。
- 游标：`QueryCursorBinding.Compute` 绑定应用/实体/定义版本/主体/部门/投影/过滤/排序/关系（`QueryCursorProtector.cs:272-313`），与计算字段无关。
- 查询解析实体默认取最新已发布版本（`QueryValidator.cs:147-149` `ResolvePublishedEntityAsync(version: null)`），plan 携带 `EntityDefinitionVersion`（`QueryAbstractions.cs:52`）。

---

## 8. Operation / BEP 的 business 计算现状与安全边界

### 8.1 Operation Runtime

- 执行管线（`OperationRuntime.cs:19-26` 类注释、`ExecuteAsync`）：解析已发布定义 → 输入校验 → 幂等 → A3 PDP → 事务内锁记录 → 并发检查 → 前置条件 → 规则 → 效果 → 不变量 → 写权限检查 → 值校验 → 更新记录 → 输出/事件投影 → 审计/outbox。
- 表达式计算点：
  - 前置条件（L552-553）、pre_condition/validation/decision 规则（L608-636）、`set_field` 效果（L637-655，`RuleEvaluator.Evaluate(effect.Value, ...)`）、不变量与 post 规则（L670-726）；
  - 计算环境为 `snapshot.Data` 原值 + 输入 + 服务端上下文（`RuleEvaluationContext`，L552、L613、L651、L673、L703）。
- **权限**：
  - 记录级授权在事务内重检（L519-526 等）；
  - 写权限只对 `changedFieldIds` 检查（L657-665，调用 `EvaluateRecordAuthorization` → `RecordAuthorizationEvaluator.EvaluateFieldPolicies` L161-207，要求 `Edit/WriteOnly` 且 `usages` 空或含 `write`）；
  - 输出/事件投影按读取策略裁剪脱敏（`OperationReplayOutputProjector.ProjectOutput` L29-54、`ProjectEventPayload` L57-80；`OperationRuntime.cs:778`、`1172`、`1440`）。
- **缺口**：表达式读取字段时**不检查** `read`/`compute` 用途，也不脱敏/屏蔽 `Hidden`/`Masked` 字段；`set_field` 的 `field_id` 只做正则校验（`OperationDefinitionParser.cs:487-512`），不校验字段是否存在/是否计算字段。即“授权发布者可以定义一条规则把 Hidden 字段计算后写入可写可见字段”，形成间接泄漏通道（当前无计算字段概念，但业务规则已具备该能力）。

### 8.2 BEP Runtime

- `compute` 节点：`BepRuntime.ExecuteCompute`（L823-880）遍历 `config.assignments`，`RuleExpressionParser.Parse` + `RuleEvaluator.Evaluate`，输出写入节点结果 JSON（不写业务记录）；失败返回 `BEP_COMPUTE_FAILED`（L871-879）。
- 发布校验：`BepGraphValidator` 对 compute 只校验 assignments 非空、name 非空、expression 可被 `RuleExpressionParser.Parse`（L254-285、L399-411）；**无类型检查、无字段引用解析、无字段权限/依赖传播**。
- `read` 节点：`BepRuntime.ExecuteReadAsync`（L739-820）通过 `BusinessDataRuntime.GetAsync`（L793）读取记录并序列化为节点输出；**不经过 PDP 字段策略/脱敏**；`BusinessDataRuntime.GetAsync`（L128-176）也不做字段级授权。
- 鉴权：BEP 只做实例级主体校验 `EnsureBusinessPrincipal`（L1729）与 `EnsureInstanceAccess`（L1748-1772：本人/管理部门/`bep_admin`/`platform_admin`），没有 `IAuthorizationPdp` 字段/记录级授权（`BepRuntime` 无 `IAuthorizationPdp` 依赖，构造函数 L34-49）。
- 风险：BEP `compute`/`decision`/`operation.input_mapping` 表达式可读取 read 节点返回的全部字段（含 Hidden/WriteOnly/Masked），并把结果传给 `operation` 节点或最终上下文；这是现有“business 计算”的间接泄漏面。

### 8.3 Workflow

- `WorkflowExpressionEvaluator`（L40-45、L79-84）复用同一 AST/求值器处理输入映射与转移条件；同样无字段权限传播。

---

## 9. 存储与重算（stored 模式）现状

- 数据库迁移（`database/migrations/001..010`）表清单：
  - `definition.application/definition/definition_version`（001）；
  - `business.business_record`（002:11）；
  - `business.storage_mapping/record_relation/storage_index`（003:11,100,124）；
  - `auth.department/principal/role/principal_role/access_policy`（004/005）；
  - `operation.definition/definition_version/execution/idempotency_record/audit_event/outbox_event/bep_definition/bep_instance/bep_node_execution`、`workflow.definition/instance/human_task/wait_state/processed_event`（006）；
  - `ui.ui_definition`（007）；010 仅 workflow.event_inbox。
  - **无计算字段存储表、无重算请求/状态表、无任务队列表（除 outbox/event_inbox）**。
- 记录写入：`BusinessDataRuntime.CreateAsync/UpdateAsync` 写入 `business_record.data` JSONB，带 `version` 乐观并发（`UpdateRecordAsync` 预期版本，冲突 409）；记录绑定 `definition_version`/`mapping_version` 并在读取时校验映射版本一致（`BusinessDataRuntime.cs:152-174`）。
- 无 stored 字段回填、无子表变更触发重算、无索引激活、无重算并发协调/幂等（全仓 grep `recalc|recompute|recalculate|stored_field|computed_field` 无命中）。

---

## 10. 历史版本语义现状

- 已发布定义版本不可变（触发器保护，`docs/remediation/PCR-003/ACCEPTANCE-REPORT.md` §1）；记录绑定 `definition_version` + `mapping_version`，历史读取纯读不重写（`BusinessDataRuntime.cs:152-176`；PCR-003 测试 `HistoryRead_V1ThenV2_IsPureRead_AndPreservesCurrentDefinitionAndMappings` 等）。
- 版本解析契约：`ResolvePublishedEntityAsync(version: null)` 取最新已发布；指定 version 取精确版本（`docs/remediation/PCR-003/VERSION-BINDING-MODEL.md` §4）。
- **计算相关缺口**：
  - 表达式 AST/求值器/函数集合没有 `engine_version` 或 `expression_version`（`RuleExpression.cs`、`RuleEvaluator.cs` 无版本字段；`RuleValue` 无版本元数据）；
  - 无依赖图随定义版本固化（因为无依赖图）；
  - 若未来求值语义（函数行为、舍入、空值传播、类型转换）变化，历史定义的计算结果会随当前引擎漂移；
  - stored 模式没有“值版本/重算版本/迁移前后读写兼容”设计。

---

## 11. 间接泄漏风险面（当前与未来）

- **当前**：Query 对派生字段显式拒绝 + 隐式裁剪，聚合/筛选/排序不接触派生值（`QueryValidator.cs:947-969`、`QueryRuntime.cs:263-266,284-287`）；但：
  1. Operation 表达式读取原始 `snapshot.Data`（含 Hidden/Masked/WriteOnly 字段）并写入变更字段，仅校验变更字段的 `write` 用途，不校验读取来源的 `read`/`compute`（`OperationRuntime.cs:637-665`）——可通过“业务规则把受限字段算入可见字段”泄漏；
  2. BEP read 节点读取整条记录不裁剪（`BepRuntime.cs:793` + `BusinessDataRuntime.cs:128-176`），compute/decision/input_mapping 可引用全部字段；BEP 无字段级 PDP（`BepRuntime.cs:34-49,1748-1772`）；
  3. 错误语义：Query 字段存在性通过 400 `QUERY_FIELD_UNKNOWN` 与 403 区分（PCR-004 验收报告 §4.4 已记录）；RuleEvaluator 错误消息不含值（`RuleEvaluator.cs:503-513`）。
- **未来（若放开计算字段）**：
  - filter/sort/aggregate 对计算字段的 oracle 推断（依赖受限字段时通过布尔/排序/聚合侧漏）——PCR-004 §3.2 已定稿传播规则；
  - 导出（REM-004）未复核 `compute` 依赖闭包与脱敏；
  - `Masked` 依赖字段的脱敏级别未传播（当前无计算字段，故无实现）；
  - 跨记录/聚合依赖需要行域与聚合许可先于计算（`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md:56-57`）。

---

## 12. 证据索引（关键文件）

- 表达式/规则：`src/backend/Modules/Operation/Operation.Domain/Rules/{RuleExpression,RuleEvaluator,RuleTypeChecker,RuleEvaluationContext,RuleValue}.cs`
- Operation 运行时/校验：`Operation.Application/Services/OperationRuntime.cs`、`OperationReplayOutputProjector.cs`、`Validation/OperationDefinitionValidator.cs`、`Domain/Operations/OperationDefinitionParser.cs`
- BEP：`Operation.Domain/Bep/{BepGraphValidator,BepTopologicalSorter}.cs`、`Operation.Application/Bep/BepRuntime.cs`
- Workflow：`Workflow.Application/Services/WorkflowExpressionEvaluator.cs`
- Query：`Query.Application/Validation/{QueryFieldCatalog,QueryValidator}.cs`、`Services/QueryRuntime.cs`、`Compilation/QuerySqlCompiler.cs`、`Aggregation/{AggregateFieldSql,AggregateSqlCompiler,AggregateFilterSqlCompiler}.cs`、`Contracts/{QueryModels,QueryErrorCodes,QueryContractConstants}.cs`、`Abstractions/QueryAbstractions.cs`
- Authorization：`Authorization.Contracts/{AuthorizationContractConstants,AuthorizationModels,FieldPolicyValidation}.cs`、`Authorization.Application/Services/{DefaultAuthorizationPdp,RecordAuthorizationEvaluator}.cs`
- Definition：`definitions/schemas/definition/{field,entity}.schema.json`、`Definition.Application/Validation/{FieldValidator,DefinitionValidationPipeline}.cs`、`Definition.Domain/FieldTypes/DefaultFieldTypeRegistry.cs`、`Definition.Application/Schema/JsonDefinitionSchemaValidator.cs`
- 迁移：`database/migrations/001..010`
- 契约/审计文档：`docs/phase-d-rebuild/adr/D-ADR-003-computed-fields.md`、`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md`、`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md`、`docs/remediation/PCR-003/VERSION-BINDING-MODEL.md`、`docs/phase-d-rebuild/risks/D0-OPEN-ISSUES.md`
