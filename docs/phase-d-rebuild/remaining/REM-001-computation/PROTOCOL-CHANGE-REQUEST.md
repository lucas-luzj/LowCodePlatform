# REM-001 计算字段体系 · PROTOCOL-CHANGE-REQUEST

- 状态标签：`PLAN_SUBMITTED`（R0 原始 PCR-CF-01～12 保持原提案状态；R2-1 新增 PCR-CF-13 类型化结果值合同冲突提案，未批准；本次未修改冻结 Schema）
- 基线：`remediation/remaining-r0` @ `20270ec`
- 结论：**确实需要协议变更**。现有 `D-ADR-003` 与 `docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md` §3 已给出方向性决策/契约草案，但缺少可执行的版本化契约（定义 Schema、AST 扩展、函数 Registry、依赖图/环/预算、Computation 协议对象、重算协议、错误码、版本语义、`compute` 执行点），必须走正式 PCR 批准与冻结后方可实现。

## 1. 变更总览

| 编号 | 变更点 | 类型 | 影响工程 | 优先级 |
|---|---|---|---|---|
| PCR-CF-01 | 计算字段定义契约（`ComputedFieldDefinition`）：字段 Schema 新增 `computed` 元数据（`mode`/`result_type`/`expression`/`dependencies`/`expression_version`/`schema_version`/`usages`） | 新增 | Definition/D1、D2、D4、D6 | R1 必须 |
| PCR-CF-02 | 表达式 AST 版本化扩展（实体/关系路径字段引用、聚合引用限定、计算字段禁用请求上下文引用；保留 1.0.0 兼容） | 修改/新增 | Operation（内核）、Workflow、BEP、BQM、Definition、D1 | R1 必须 |
| PCR-CF-03 | 安全函数 Registry 契约（函数元数据/签名/类型/确定性/模式白名单/版本；Schema 枚举与类型检查/求值/SQL 翻译唯一来源） | 新增 | 内核、D1、BQM、Definition | R1 必须 |
| PCR-CF-04 | 依赖图/无环/预算契约（引用格式、发布期构建、环拒绝、深度/节点/扇出/成本上限、快照固化） | 新增 | Definition/D2、D1、BQM、D6 | R1 必须 |
| PCR-CF-05 | `ComputationContext`/`ComputationResult`/`ComputationError` 与稳定错误码 | 新增 | D1、A3、BQM、Operation、REM-004 | R1 必须 |
| PCR-CF-06 | `RecalculationRequest`/`RecalculationStatus` 与重算并发/回滚/幂等/租约协议（stored 模式，首版暂拒但协议冻结） | 新增 | D1、D2、D3、迁移、D6 | R1 必须（协议）；R2 实现按批准范围 |
| PCR-CF-07 | 四种模式语义与首版范围（display 纳入；business 条件纳入；query/stored 首版发布 Schema 拒绝 + 运行时稳定错误码） | 新增/修订 | D1、Definition、BQM、Operation、D3 | R1 必须 |
| PCR-CF-08 | 权限传播规则（依赖闭包 `read`∩`compute`、`Hidden/WriteOnly/Masked`、聚合行域先于计算、用途复核、失败语义、缓存隔离） | 修改 PCR-001/PCR-004 契约 | A3、BQM、Operation、REM-004 | R1 必须 |
| PCR-CF-09 | 历史版本与引擎语义版本（发布快照固化表达式/依赖图/`expression_version`/引擎版本；旧定义不漂移；stored 不改写历史） | 修改 PCR-003 版本绑定 | Definition/D2、D3、D6 | R1 必须 |
| PCR-CF-10 | 修正现有 `IsDerived`/`QUERY_DERIVED_FIELD_UNSUPPORTED` 契约：未支持模式/未批准字段继续 422，已批准 display 字段放行；`AggregateFieldSql` 增加第二道防御 | 修改 PCR-004 | BQM、D6 | R2（随 display 实现） |
| PCR-CF-11 | `compute` 用途执行点与 BQM/Operation 调用契约（`FieldUsageCompute` 真正被消费；不得以 `read` 代替） | 修改 PCR-001 | A3、BQM、Operation、REM-004 | R2（随 R2-W4） |
| PCR-CF-12 | Operation/BEP 字段授权旁路修复契约（表达式读取字段须传播 `read`+`compute`；BEP read/compute 接入字段策略/类型检查或明确禁用） | 修改 PCR-001/Operation 契约 | Operation/BEP（D3）、A3 | R2（business 前置） |

## 2. 逐项变更详情

### PCR-CF-01 计算字段定义契约

- **变更点**：`definitions/schemas/definition/field.schema.json` 新增可选对象 `computed`（与普通字段互斥约束）；`entity.schema.json` 字段数组沿用引用；Schema 版本号递增并声明兼容策略。对象字段：
  - `mode`：`display|query|business|stored`（封闭枚举）；
  - `result_type`：已注册基础字段类型；`type_config` 约束沿用现有 money/decimal/quantity/enum/reference 规则；
  - `expression`：引用计算表达式 Schema（PCR-CF-02）；
  - `dependencies`：依赖引用数组（PCR-CF-04）；
  - `expression_version`（整数 ≥1）、`schema_version`、可选 `usages`、`enabled`；
  - 禁止 `default`；stored 以外禁止 `storage_hint.strategy=system_column`；禁止客户端赋值语义写入契约。
- **原因**：GAP-CF-001；现有 Schema `type` 枚举无计算类型且 `extensions` 放行任意标记，只能靠 Query 事后 422。
- **影响工程**：Definition/D2（校验/发布）、D1（契约）、D4（设计器产出）、D6（向量）。
- **兼容性**：旧字段定义不变；新增可选属性需更新 `additionalProperties:false` 的封闭对象与 `JsonDefinitionSchemaValidator` 加载的 Schema 版本；旧客户端可忽略未知属性（按现有契约版本策略）。
- **安全**：不接受可执行源码；`stored` 字段拒绝客户端直接赋值；结果类型/精度约束发布期静态校验。
- **测试要求**：TC-CF-001、TC-CF-017、TC-CF-018；Schema 正反样例；发布/导入/历史读取回归。

### PCR-CF-02 表达式 AST 版本化扩展

- **变更点**：新增计算表达式 Schema（如 `definitions/schemas/computation/expression/2.0.0` 或 `operation/expression/2.0.0`，由 D1 冻结路径）：
  - 兼容 1.0.0 全部节点/操作符/函数；
  - 扩展字段引用支持实体/关系路径 + 字段 ID（禁止纯字符串路径拼接）；
  - 新增受控聚合引用节点（仅 `query`/`display` 且需显式关系路径与聚合函数白名单）；
  - 明确计算字段禁止请求相关 `context_ref`（`principal_id` 等），除非协议按模式另行限定；
  - 明确 `null` 传播、三值逻辑（Missing/Null/Unknown）、禁止任意函数/SQL/脚本/非确定性函数。
- **原因**：GAP-CF-003；现有 `FieldRefExpression` 仅 `field_id`，无路径/聚合/类型；`ContextRef` 含请求相关值。
- **影响工程**：共享内核（Operation.Domain/Rules 提升）、Workflow/BEP/Operation 兼容、BQM/Definition 消费、D1。
- **兼容性**：1.0.0 表达式（Operation/BEP/Workflow）语义与 Schema 不变；2.0.0 为计算字段使用；内核同时支持两版本或单版本向后兼容。
- **安全**：仍为封闭 AST；禁止动态执行/非确定性；请求上下文引用受限以防跨主体缓存/结果不稳定。
- **测试要求**：TC-CF-003、TC-CF-004、TC-CF-006；旧表达式全量回归；非法节点/路径/函数/上下文拒绝。

### PCR-CF-03 安全函数 Registry 契约

- **变更点**：定义函数注册表元数据（`name/version/signature/return_type/deterministic/null_semantics/mode_allowlist/introduced_in/deprecated_in`）；Schema 函数枚举、类型检查、求值器分发、query SQL 翻译均从 Registry 派生/校验。首版保留现有 12 函数，新增计算字段所需确定性函数（数值/字符串拼接/日期时间显式时区/金额币种/数量单位/受控类型转换）。
- **原因**：GAP-CF-004；现有白名单四处硬编码且缺类型语义。
- **影响工程**：共享内核、D1、BQM、Definition。
- **兼容性**：旧函数行为与版本不变；新增函数按版本引入，旧 `expression_version` 不启用新函数。
- **安全**：纯函数、无 IO/网络/反射/时钟/随机；时区显式，禁止隐式本地时区；错误不回显输入值。
- **测试要求**：TC-CF-004、TC-CF-005；Registry 与 Schema/类型检查/求值一致性；每函数边界正反例。

### PCR-CF-04 依赖图/无环/预算契约

- **变更点**：定义 `dependencies` 引用结构；发布期构建依赖图、拓扑排序、环检测（自环/传递/关联/聚合）、预算校验（建议首版表达式深度 16/节点 128；依赖深度 8/节点 64/扇出 32，D1 定标）；发布快照固化依赖图；稳定发布期错误码（`COMPUTED_FIELD_DEPENDENCY_CYCLE`、`COMPUTED_FIELD_DEPENDENCY_INVALID`、`COMPUTED_FIELD_BUDGET_EXCEEDED` 等）。
- **原因**：GAP-CF-002/016；现无字段依赖图，唯一环检测是 BEP 节点图。
- **影响工程**：Definition/D2（实现）、D1（契约/错误码）、BQM/Operation（消费快照）、D6。
- **兼容性**：无 `computed` 字段的定义不受影响；发布失败无残留（复用现有发布事务/不可变约束）。
- **安全**：防递归/放大/DoS；缺失或未发布依赖拒绝。
- **测试要求**：TC-CF-002、TC-CF-006、TC-CF-016；真实 PG 发布正反例。

### PCR-CF-05 Computation 协议对象与错误码

- **变更点**：新增 `ComputationContext`、`ComputationResult`、`ComputationError` 契约（字段见 `IMPLEMENTATION-PLAN.md` R1-5）；冻结稳定错误码与 HTTP 映射（`COMPUTED_FIELD_DEPENDENCY_FORBIDDEN`、`COMPUTED_FIELD_USAGE_FORBIDDEN`、`COMPUTED_FIELD_EVALUATION_FAILED`、`COMPUTED_FIELD_BUDGET_EXCEEDED`、`COMPUTED_FIELD_UNSUPPORTED_MODE`、`COMPUTED_FIELD_TYPE_MISMATCH`、`COMPUTED_FIELD_DEPENDENCY_CYCLE`）；规定错误消息模板仅含字段 ID/用途/上下文/correlation_id，不含值/中间结果/存在性。
- **原因**：GAP-CF-011/017；现有 `RuleEvaluationContext`/`RuleValue` 与各模块错误模型不统一。
- **影响工程**：D1、A3、BQM、Operation、REM-004、D6。
- **兼容性**：现有 Query/Operation 错误码不变；新增计算字段专用码；旧派生字段 422 码在过渡期保留（见 PCR-CF-10）。
- **安全**：错误语义不泄露受限值/位置/存在性。
- **测试要求**：TC-CF-007、TC-CF-013；错误响应子串负向断言；错误码稳定性契约测试。

### PCR-CF-06 Recalculation Request/Status 协议（stored，首版暂拒）

- **变更点**：新增重算请求/状态模型与状态机（`Pending|Running|Succeeded|PartiallyFailed|Failed|Cancelled`）、幂等键、租约/认领、重试/退避、回滚语义、批次游标、回填与索引激活顺序、历史记录不重写/版本升级策略；明确同步/异步一致性窗口。
- **原因**：GAP-CF-008/012；无重算表/状态/并发协议。
- **影响工程**：D1、D2、D3、迁移（011+）、D6。
- **兼容性**：首版发布 Schema 拒绝 stored，不改变现有行为；协议冻结供后续批准实现。
- **安全**：重算在服务端授权上下文执行并审计；不接受客户端直接赋值；错误摘要不含受限值。
- **测试要求**：TC-CF-015（批准实现时）；首版仅协议/拒绝测试（TC-CF-017）。

### PCR-CF-07 四种模式语义与首版范围

- **变更点**：将 `IMPLEMENTATION-PLAN.md` R1-8 表格写入正式协议：display 服务端投影后计算不落库、不参与筛选/排序/聚合/导出；query 受控计划+成本限制+行域/用途先于计算；business 事务快照+结果不默认输出+依赖传播；stored 系统管理+重算+失败阻止事务；首版 `query`/`stored` 由发布 Schema 拒绝，运行时返回 `COMPUTED_FIELD_UNSUPPORTED_MODE`。
- **原因**：GAP-CF-005/006/007/008；D-ADR-003 已有决策但缺可执行契约与范围拒绝规则。
- **影响工程**：D1、Definition、BQM、Operation、D3、REM-004/005。
- **兼容性**：现有 `QUERY_DERIVED_FIELD_UNSUPPORTED` 行为在 display 放行前保持；放行后按模式区分。
- **安全**：模式与依赖/类型/权限组合校验；未支持模式不得降级为普通字段。
- **测试要求**：TC-CF-008、TC-CF-009、TC-CF-011、TC-CF-017。

### PCR-CF-08 权限传播规则

- **变更点**：在 PCR-001 `usages` 模型与 PCR-004 §3.2 草案基础上冻结：依赖闭包 `read` ∩ `compute`；`Hidden/WriteOnly` 拒绝、`Masked` 最严传播；聚合依赖叶子 `read`+`aggregate` 且关联行域先于计算；展示/筛选/排序/聚合/导出用途复核；失败 403 字段/用途拒绝且不回显；缓存按主体/部门/策略/定义版本绑定；`read` ≠ `compute`。
- **原因**：GAP-CF-009/010；`compute` 无执行点、无传播实现。
- **影响工程**：A3（决策服务/接口）、BQM、Operation/BEP、REM-004。
- **兼容性**：无 `computed` 字段/无 `usages` 旧策略行为不变；`usages` 非空时已有 read/filter/sort/aggregate 语义不变，新增 `compute` 仅作用于计算字段依赖。
- **安全**：防计算/聚合/筛选/排序/导出侧漏；防止把可读当可算。
- **测试要求**：TC-CF-007、TC-CF-011、TC-CF-012、TC-CF-013、TC-CF-014。

### PCR-CF-09 历史版本与引擎语义版本

- **变更点**：在 PCR-003 版本绑定模型上增加计算字段快照内容（表达式 AST、依赖图、`expression_version`、函数版本集、引擎语义版本）；引擎/函数语义变更须递增版本，旧定义按快照版本求值（或明确迁移/废弃）；历史记录读取按 `definition_version` 解析快照；stored 重算不改写历史版本记录（或显式升级协议）。
- **原因**：GAP-CF-013；现无引擎版本，历史结果可能漂移。
- **影响工程**：D1、Definition/D2、D3、D6。
- **兼容性**：现有发布快照结构扩展字段；旧定义无计算字段不受影响；旧 `expression_version` 行为保持。
- **安全**：防止借历史版本绕过新策略/语义；审计可追溯。
- **测试要求**：TC-CF-016、TC-CF-018。

### PCR-CF-10 BQM 派生字段契约调整（R2）

- **变更点**：明确 `QUERY_DERIVED_FIELD_UNSUPPORTED` 仅用于未支持模式/未批准计算字段；已批准 display 计算字段在投影/隐式投影按权限计算或裁剪；`AggregateFieldSql.ResolveField` 增加 `IsDerived`/模式第二道防御；filter/sort/group_by/aggregate 对 display 计算字段仍拒绝（不参与）。
- **原因**：GAP-CF-005/006；现 `IsDerived` 一刀切 422，且第二道防线缺失。
- **影响工程**：BQM、D6。
- **兼容性**：未批准模式下行为不变；display 放行需同步更新既有 2 个单测预期（或新增模式区分用例），不得弱化拒绝覆盖。
- **安全**：计算字段不得进入 filter/sort/aggregate（display 模式），防止 oracle 泄漏。
- **测试要求**：TC-CF-008、TC-CF-010、TC-CF-013。

### PCR-CF-11 `compute` 用途执行点（R2）

- **变更点**：A3 提供依赖闭包权限决策接口并消费 `FieldUsageCompute`；BQM/Operation/导出调用该接口；明确依赖字段 `usages` 非空且缺 `compute` 时拒绝计算；不得以 `read` 代替 `compute`。
- **原因**：GAP-CF-009；`FieldUsageCompute` 仅常量与策略校验。
- **影响工程**：A3、BQM、Operation、REM-004。
- **兼容性**：`usages == null` 旧策略兼容（按既有语义 + 协议定义的默认计算许可，D1 冻结）；非空白名单严格校验。
- **安全**：最小权限；多角色交集；缓存隔离。
- **测试要求**：TC-CF-007、TC-CF-013、TC-CF-014。

### PCR-CF-12 Operation/BEP 字段授权旁路修复（R2，business 前置）

- **变更点**：Operation 表达式/效果读取字段须执行依赖权限传播（`read`+`compute`）与脱敏/拒绝；写目标字段仍需 `write`；`set_field` 目标校验字段存在与计算字段规则；BEP `read`/`compute`/`decision`/`input_mapping` 接入字段策略与类型检查（或协议明确 BEP 不得用于计算字段并禁止引用未授权字段）；BEP 引入 `IAuthorizationPdp` 依赖或经批准端口。
- **原因**：GAP-CF-014/015；现有旁路可将受限字段计算后写入/输出。
- **影响工程**：Operation/BEP（D3）、A3。
- **兼容性**：现有 Operation 规则/ BEP 表达式语义保持；新增字段权限校验可能使“读取 Hidden 字段”的旧定义在发布/运行时被拒绝——需迁移说明与测试更新（D6 审核）。
- **安全**：关闭间接泄漏通道；无可用端口时拒绝 business 计算。
- **测试要求**：TC-CF-011、TC-CF-012、TC-CF-013。

### PCR-CF-13 ComputationResult 的类型化 Money/Quantity 值（**待批准；不得提前实现对外序列化**）

- **发现方式**：R2-1 源码与冻结向量交叉核对。
- **现状冲突**：
  1. REM-CF-001 正向向量 valid_display_field 声明 result_type=money，表达式为 quantity × unit_price；
  2. D-ADR-003 / REM-001 R1-7 对 Money/Quantity 定义了 money={amount,currency}、quantity={value,unit}，并要求币种/单位一致性；
  3. 当前冻结 computation-protocol.schema.json 的 ComputationResult.value 仅允许 string/number/boolean/null，不能表达上述对象，也没有必填的结果类型 discriminator。
- **拟变更**：新增带显式 result_type discriminator 的结果值联合类型：基础标量维持现有兼容值；Money 使用 { amount: decimal-string, currency: ISO-4217 }；Quantity 使用 { value: decimal-string, unit: string }。结果精度/scale/rounding 仍按已发布目标字段 type_config 校验，不由 JSON 数字浮点语义决定。
- **需要同步的合同面**：Computation protocol Schema（须发布新版本 URI，不得原位覆盖已冻结 URI）、正向/负向 vectors、Protocol.ContractTests、类型序列化契约、错误码/消息中不泄露输入值规则。需增加 Money/Quantity 正向对象和缺 discriminator/币种不匹配/单位不匹配/精度溢出负向向量。
- **兼容性原则**：旧结果版本的标量值保持原样；新结果对象必须通过显式协议版本/语义版本协商，消费者不得凭 JSON 形状猜测类型；不得将 money 降级为裸 decimal/字符串来绕过币种语义。
- **影响工程**：D1、Platform.Expressions.Contracts/Engine、Definition、BQM、REM-005（只消费服务端结果）、Protocol.ContractTests；若需触及其他已冻结字段，另行列项审批。
- **安全**：错误消息不返回依赖值/中间值/具体受限字段存在性；Money/Quantity 序列化不能绕过 A3 依赖授权或脱敏。
- **测试要求**：money 正确返回 amount/currency；quantity 正确返回 value/unit；多币种/多单位、超 precision/scale、错误对象夹带原始值均拒绝；历史 schema version 读写兼容。
- **状态**：本项仅为 PCR 提案，尚未获负责人/D1/A3/BQM/Definition/REM-005 批准。批准前不得改动冻结 Schema，不得把对外 typed Result 标记为已实现。

## 3. 兼容性总结

- **向后兼容**：无 `computed` 字段的定义/查询/写入/策略行为不变；Operation/BEP/Workflow 1.0.0 表达式语义不变；`usages == null` 旧策略行为不变；现有 `QUERY_DERIVED_FIELD_UNSUPPORTED` 在 display 放行前保持。
- **需显式版本升级**：Definition 字段 Schema、计算表达式 Schema、发布快照结构、错误码集合、`expression_version`/引擎版本；D1 需给出兼容声明与旧版本读取策略。
- **不兼容风险点**：Operation/BEP 表达式读取字段的权限校验（PCR-CF-12）会拒绝既有“读取 Hidden 字段”的规则定义；需在 PCR 中明确发布期/运行时拒绝与迁移建议，并由 D6 更新负向断言而非弱化安全要求。

## 4. 安全要求汇总

1. 仅受限 JSON AST；禁止任意 JS/SQL/脚本/反射/IO/网络/非确定性函数（时钟、随机）。
2. 依赖闭包 `read` ∩ `compute`；`Hidden/WriteOnly` 拒绝；`Masked` 最严传播；`read` ≠ `compute`。
3. 聚合依赖行域与聚合许可先于计算；关联/嵌套按目标实体独立 PDP。
4. 错误/失败/耗时/位置不泄露受限值、中间结果、存在性；隐式投影裁剪不暗示存在。
5. 缓存按主体/有效部门/策略状态/定义版本绑定，不跨主体复用。
6. stored 字段不接受客户端赋值；重算在服务端授权上下文执行并审计；失败阻止写事务。
7. 禁止客户端/前端实现权威求值；禁止第二套表达式引擎/函数 Registry/授权实现。

## 5. 测试要求汇总

- 每个 PCR-CF 项均须提供：契约向量（Schema 正反样例）、单元测试、真实 PostgreSQL 集成测试、安全负向测试、兼容回归测试；对应 `TEST-COVERAGE-ANALYSIS.md` TC-CF-001～018。
- 权限/泄漏/重算/历史一致性不得用 Mock 证明；必须真实 HTTP + A3 PDP + BQM/Operation 链路。
- 旧行为回归：Operation/BEP/Workflow 表达式测试、Query 授权测试、Definition 发布/历史测试、BusinessData 版本绑定测试全绿。

## 6. 批准与后续

- 需批准方：D1 契约负责人、A3、BQM、Operation/BEP、Definition（D2）、D3、D6 独立验证；涉及发布快照变更需 REM-003 协同，涉及导出需 REM-004 协同，涉及 UI 消费需 REM-005/D5 协同。
- 本文件记录的 PCR-CF-01～13 均不得被解释为自动批准。R1 Batch A 已冻结的协议/Schema 仍为唯一生产依据；任何合同冲突必须待负责人批准对应 PCR、新版本 Schema 与向量后方可对外实现。当前 PCR-CF-13 尚未批准。
