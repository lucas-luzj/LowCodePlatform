# REM-001 计算字段体系 · IMPLEMENTATION-PLAN

- 状态标签：`PLAN_SUBMITTED`（Gate R0 调查完成，计划待批准；未进入任何实现）
- 基线：`remediation/remaining-r0` @ `20270ec`
- 依据：`docs/phase-d-rebuild/adr/D-ADR-003-computed-fields.md`、`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md` §3、`docs/remediation/PCR-001/FIELD-USAGE-AUTHORIZATION.md`、`docs/phase-d-rebuild/risks/D0-OPEN-ISSUES.md`、任务书 3.6 / 5.3–5.7
- 原则：**只保留一套表达式引擎**（复用并提升现有 `Operation.Domain/Rules`，不新建第二套）；仅受限 JSON AST，不允许任意 JS/SQL；字段 `read` ≠ `compute`；所有结论以真实 PG + 真实 A3/BQM/Operation 链路验证。

---

## 0. 目标与首版范围

1. 建立统一计算字段协议（定义、AST、函数 Registry、依赖图、计算上下文/结果/错误、重算请求/状态），覆盖 `display` / `query` / `business` / `stored` 四种模式。
2. 建立依赖解析、循环检测、预算校验与权限传播执行点。
3. 与现有 A3 `usages` 模型、BQM 查询管线、Operation/BEP 写路径、Definition 发布版本绑定、REM-004 导出契约对接。
4. 按 D-ADR-003 与 D0 发布范围裁定，首版可发布范围建议：
   - `display`：**可纳入首版**（行内受控表达式，依赖与结果均获准才开放）；
   - `business`：**可纳入首版但需先解决 Operation/BEP 字段授权旁路**（GAP-CF-014/015）；
   - `query`：**首版暂拒**（等 BQM 合同与性能证据；发布 Schema 显式拒绝，运行时返回稳定错误码）；
   - `stored`：**首版暂拒**（待在线迁移、重算、并发与授权测试；发布 Schema 显式拒绝）。

---

## 1. R1 协议冻结项（须先提交 PCR 并获批准，禁止边实现边定协议）

### R1-1 `ComputedFieldDefinition` 契约（5.4）

- 变更点：`definitions/schemas/definition/field.schema.json`（及 `entity.schema.json` 引用）新增计算字段元数据；不新增 `type=computed` 作为基础字段类型（保留现有 16 个结果类型），改为字段级可选对象 `computed`（或 `computed_field`，命名由 D1 冻结），与普通字段互斥/约束：
  - 必填：`field_id`（沿用 `^[a-z][a-z0-9_]{0,149}$`）、`result_type`（必须是已注册基础字段类型之一，含 `type_config` 约束：money 需 `currency/precision/scale/rounding`，decimal 需 `precision/scale`，quantity 需 `precision/scale/unit`）、`mode`（封闭枚举 `display|query|business|stored`）、`expression`（受限 AST 引用 `operation/expression` 的新版本或 `computation/expression` Schema，见 R1-2）、`dependencies`（依赖引用数组，见 R1-4）、`expression_version`（整数，单调递增）、`schema_version`（契约版本）。
  - 可选：`usages`（声明允许用途子集，与 A3 策略取交集）、`description`、`enabled`（仅发布快照生效；草稿可改）。
  - 禁止：`default`（计算字段不接受默认值/客户端赋值）、`storage_hint.strategy=system_column` 与 `computed` 同时声明（stored 模式除外，且需 R1-6 迁移协议）。
  - 校验约束：`result_type` 与表达式静态推断类型必须兼容（见 R1-7）；`field_id` 不得与系统字段冲突（已有 `FieldValidator` 规则）；`mode` 不在首版范围（`query`/`stored`）时发布期 422 稳定错误码。
- 兼容性：现有无 `computed` 的字段定义不变；Schema 版本升级需声明兼容（新增可选属性，`additionalProperties:false` 的既有约束保留）。
- 安全：不接受可执行源码字符串；表达式只能是 JSON AST；`stored` 字段不接受客户端直接赋值。
- 测试要求：Schema 正反样例（合法/缺字段/未知 mode/未知 result_type/默认值/客户端赋值/与 storage_hint 冲突）；定义导入、发布、历史版本读取回归。

### R1-2 表达式 AST 契约（5.4）

- 复用现有 AST 节点族（`literal/field_ref/input_ref/context_ref/unary/binary/conditional/call`），新增计算字段必需节点（版本化扩展，不破坏现有 Operation/BEP/Workflow 1.0.0）：
  - `field_ref` 扩展为可带实体/关系路径与字段 ID（`entity_path`/`relationship_path` + `field_id`，或新节点 `computed_field_ref`/`relation_field_ref`，由 D1 冻结）；禁止仅字符串路径拼接；
  - 聚合引用节点（仅 `query`/`display` 允许且需显式声明关系路径与聚合函数白名单，`stored`/`business` 首版禁止跨记录聚合或另立协议）；
  - 类型化字面量：null/bool/decimal/string/list（保持禁止二进制浮点，`RuleTypeChecker.ContainsFloatingPointLiteral` 语义）；
  - 保留 `context_ref` 但**计算字段不得引用请求相关上下文**（`principal_id`/`active_department_id`/`correlation_id`/`source`/`target_*`/`expected_version`），除非协议明确按模式限定（display/query 若允许须在缓存与授权绑定中显式处理；首版建议禁止以保证结果对记录确定）；
  - 明确 `expression_version` 与引擎版本绑定（见 R1-10）。
- 语义：禁止任意函数调用/SQL/脚本/非确定性函数（无时钟、随机、网络、IO、反射）；`null` 传播与 `coalesce` 分离；三值逻辑（Missing/Null/Unknown）沿用现有定义并写入协议。
- 测试要求：AST Schema 正反样例；旧版本表达式兼容；拒绝请求上下文引用（按模式）；解析深度/节点上限。

### R1-3 安全函数 Registry 契约（5.4）

- 将静态白名单升级为**版本化函数注册表契约**（逻辑契约，不要求改现有代码结构）：
  - 每个函数声明：`name`、`version`、`signature`（参数类型列表、可变参数上限）、`return_type`、`deterministic: true`、`null_semantics`（propagate/coalesce/strict）、`mode_allowlist`（display/query/business/stored 可用性）、`introduced_in`/`deprecated_in`。
  - 首版函数集：保留现有 12 个纯函数（`len/lower/upper/trim/contains/starts_with/ends_with/abs/min/max/round/coalesce`），新增计算字段必需且确定性函数：数值（`add/sub/mul/div/mod` 已为操作符；建议新增 `floor/ceil/trunc` 或由 `round` 模式扩展）、字符串拼接（`concat`）、日期时间（显式时区参数或纯日期运算，禁止隐式本地时区）、金额/数量运算（币种一致校验，不一致返回受控错误）、类型转换（受控 `to_decimal/to_string/to_date`，规则明确）。
  - 函数注册表是 Schema 枚举、类型检查、求值器分发、SQL 翻译（query 模式）的**唯一事实来源**；禁止四处硬编码（现状见 GAP-CF-004）。
- 兼容性：现有 1.0.0 表达式仅使用旧函数集；新增函数以版本化方式引入，旧 `expression_version` 行为不变。
- 安全：函数不得访问环境/时钟/随机/IO；时区必须由显式参数或定义元数据提供，不得依赖服务器本地时区；错误不得回显输入值。
- 测试要求：Registry 元数据与 Schema/类型检查/求值一致性测试；未知/非白名单/跨版本函数拒绝；每个函数正反例与空值/溢出/除零边界。

### R1-4 依赖图与无环/预算契约（5.4）

- `dependencies` 引用格式：本实体字段（`field_id`）或允许的关联/聚合引用（`relationship_path` + `field_id` + 聚合函数/条件，受模式限制）；每个依赖必须存在于已发布定义。
- 依赖图构建：发布（Definition）时静态构建有向图；节点=计算字段（或含叶子字段），边=依赖引用；支持多层传递依赖。
- 循环检测：拒绝自依赖、直接环、多层传递环、经关联/聚合的环；发布期 422 稳定错误码（如 `DEFINITION_COMPUTED_DEPENDENCY_CYCLE`，由 D1 冻结）。
- 预算（首版建议，D1 冻结前定标）：
  - 单表达式深度 ≤ 16、节点 ≤ 128（D-ADR-003 建议；与现有 Operation 32/500 区分，或明确复用并写明理由）；
  - 单字段依赖深度 ≤ 8、传递依赖节点数 ≤ 64、单字段直接依赖扇出 ≤ 32；
  - 单记录计算字段总数/单次请求计算字段数上限、跨记录聚合引用深度/数量上限（query 模式）；
  - 求值步数/超时（建议沿用可配置预算，display/query 单字段/单请求超时与总成本上限，stored 重算批次预算）。
- 快照：发布快照固化依赖图（边与顺序）及 `expression_version`/引擎版本；历史版本读取不重算不漂移（见 R1-10）。
- 测试要求：合法 DAG、自环、2/3 层环、经关联/聚合环、缺失依赖、未发布依赖、超深/超节点/超扇出；发布失败无残留；历史版本快照不可变。

### R1-5 `Computation Context / Result / Error` 协议对象（5.4）

- `ComputationContext`（服务端构造，客户端不可注入）：
  - 实体/定义版本/映射版本、记录 ID/版本、模式（display/query/business/stored）、字段定义与结果类型、时区（显式，如 IANA 时区或 UTC）、币种上下文（money 字段）、依赖值（仅授权通过后填充）、服务端上下文（仅允许项，按 R1-2 限制）、预算/超时、主体/有效部门/策略状态（用于授权绑定与缓存键）。
- `ComputationResult`：
  - 值（类型化：null/bool/decimal/string/date/datetime/money{amount,currency}/quantity{value,unit}/list）、结果类型、`expression_version`/引擎版本、依赖闭包摘要（字段 ID 集合，不含值）、脱敏级别（最严传播结果）、计算状态（Computed/Denied/Error）、耗时/诊断（不泄露受限值/位置）。
- `ComputationError`：
  - 稳定错误码（见下）、HTTP 映射、字段 ID/模式/上下文、correlation_id；**禁止**包含依赖字段值、中间结果、受限字段存在性、精确位置暗示；
  - 首版错误码建议（D1 冻结）：`COMPUTED_FIELD_DEPENDENCY_FORBIDDEN`（403/依赖不可读或不可算）、`COMPUTED_FIELD_USAGE_FORBIDDEN`（403，用途不匹配）、`COMPUTED_FIELD_EVALUATION_FAILED`（422/计算错误，如除零/溢出/类型不匹配/币种不一致）、`COMPUTED_FIELD_BUDGET_EXCEEDED`（422/超时或预算）、`COMPUTED_FIELD_UNSUPPORTED_MODE`（422/首版暂拒 query/stored）、`COMPUTED_FIELD_TYPE_MISMATCH`（发布期 422）、`COMPUTED_FIELD_DEPENDENCY_CYCLE`（发布期 422）。
- 测试要求：错误响应不含受限值/中间值（负向断言子串）；各错误码 HTTP/语义稳定；上下文/结果序列化契约测试。

### R1-6 `Recalculation Request / Status` 协议（5.4，stored 模式，首版暂拒但协议需冻结）

- `RecalculationRequest`：请求 ID/幂等键、应用/实体、计算字段集合（或全量）、目标定义版本、触发原因（定义发布/写入/子表变更/手工/回填）、范围（记录 ID 列表/过滤条件/批次游标）、发起主体/部门、期望版本/并发策略、预算/超时、优先级。
- `RecalculationStatus`：`Pending|Running|Succeeded|PartiallyFailed|Failed|Cancelled`；进度（总数/已处理/失败数/跳过数）、批次游标、错误摘要（不泄露字段值）、开始/结束时间、租约/认领主体、重试次数。
- 一致性要求：
  - 写入事务内重算（同步）或事务后异步重算（需明确一致性窗口与读语义）；业务/存储计算失败阻止整个写事务（D-ADR-003）；
  - 乐观并发/版本检查（复用记录 `version`）或行锁/事务快照；失败回滚不残留半更新；
  - 幂等（同请求 ID 不重复生效）；租约/认领防并发重算冲突；重试上限/退避；
  - 回填完成后再激活可索引映射；迁移前后读写兼容；
  - 历史版本记录不重写，重算按记录绑定定义版本或显式升级策略（需 D1 冻结）。
- 测试要求：真实 PG 回填、并发写/重算冲突、失败回滚、幂等重试、租约超时恢复、迁移前后兼容（首版暂拒时仅做协议/拒绝测试）。

### R1-7 字段类型兼容、空值、精度舍入、时区、错误、超时（5.4）

- **字段类型兼容矩阵**（发布期静态检查 + 运行时复核）：
  - 数值：integer/decimal/quantity/money 运算结果类型规则；`decimal` 精度/scale 按字段 `type_config`；`money` 运算必须同币种（结果币种继承；混币种拒绝 `COMPUTED_FIELD_EVALUATION_FAILED`）；`quantity` 运算同 unit；除零/溢出返回受控错误；
  - 日期：date/datetime 仅允许显式确定性运算（如 `add_days`、`diff_days`、`date_part`），datetime 必须带显式时区语义（UTC 或字段/上下文声明时区），禁止隐式服务器本地时区/当前时间（`now()` 非确定性函数禁止）；
  - 字符串/布尔/枚举/uuid/reference：比较、`coalesce`、条件表达式类型合并规则（沿用并扩展 `RuleTypeChecker` 的兼容规则）；不支持的隐式转换一律拒绝，不静默转换；
  - 空值传播：`Missing/Null/Unknown` 三值语义写入协议；算术遇 null 传播（或按显式 `coalesce` 处理）；比较遇 null/unknown 返回 unknown；条件仅 definite true 进入 then；函数按 Registry `null_semantics` 声明；
  - 精度与舍入：`decimal` 精确十进制；`round` 明确模式（现有 `AwayFromZero` 需写入契约，或按字段 `type_config.rounding` 的 `half_up/half_even/floor/ceiling/truncate` 显式指定，禁止依赖默认值差异）；结果写入/返回前按结果字段 scale 校验/舍入策略统一；
  - 错误处理：所有计算错误映射为 R1-5 稳定错误码，不回显值/位置；预算超限与求值失败区分；display/query 单字段失败不泄露存在性（显式引用拒绝，隐式投影整字段裁剪）；
  - 超时与资源限制：单表达式/单字段/单请求/单批次四级预算；超时中断求值；查询模式额外 SQL 成本限制（无表达式索引承诺）。
- 测试要求：类型矩阵正反例、null/missing/unknown 真值表、decimal 精度/舍入（含 half_even/half_up/floor/ceiling/truncate 对比）、币种/单位不匹配、日期时区边界、错误消息不泄露值、预算/超时。

### R1-8 四种模式语义（5.3）

| 模式 | 协议语义（冻结项） | 首版范围 |
|---|---|---|
| `display` | 服务端在已授权 BQM 投影/裁剪后计算；不落库；不参与筛选/排序/聚合/导出；PC/移动使用同一服务端结果；依赖与结果均获准才开放；缓存按主体/有效部门/策略状态/定义版本绑定，不跨主体复用。 | 纳入（需先完成 R2-W4/W5） |
| `query` | BQM 内按类型编译至受控计划（封闭算子→受控 SQL/等价执行）；行域与用途授权在计算/分页/聚合之前治理；查询成本限制；不承诺表达式索引；派生字段可参与 filter/sort/group_by/aggregates 时分别复核用途与依赖闭包（禁止 oracle 泄漏）。 | 首版暂拒（发布 Schema 拒绝；运行时 `COMPUTED_FIELD_UNSUPPORTED_MODE`） |
| `business` | Operation 中按锁定行/事务快照运行；与 display/query 使用同一 AST 语义与同一函数 Registry；结果不默认输出；不直接触发外部副作用；写入目标字段仍需 `write` 权限；依赖读取需 `read`+`compute` 权限传播；无可用端口时拒绝。 | 纳入（需先解决 GAP-CF-014/015） |
| `stored` | 系统管理持久化字段；不接受客户端直接赋值；写入/子表变更/重算更新依赖并版本控制；回填完成后再激活可索引映射；业务/存储计算失败阻止整个写事务；重算协议见 R1-6。 | 首版暂拒（发布 Schema 拒绝） |

- 测试要求：各模式正反例；暂拒模式在 Schema/运行时稳定拒绝；display 不落库且与 business/query 同表达式结果一致（同引擎语义）；模式与字段类型/依赖组合校验。

### R1-9 权限传播规则（5.5，详见 §3）

- 冻结：依赖闭包传递规则、`read`/`compute` 双重要求、`Hidden/WriteOnly/Masked` 处理、聚合依赖的行域/聚合许可先于计算、用途复核（展示/筛选/排序/聚合/导出）、失败语义（403 字段/用途拒绝，不回显依赖值/中间值/存在性）、缓存隔离、不把 `read` 等同 `compute`。
- 测试要求：`Hidden`/`WriteOnly`/`Masked` 依赖、`usages` 缺 `compute`、多层传递、聚合依赖行域、filter/sort/aggregate/export oracle 负向测试（真实 PG）。

### R1-10 历史版本与引擎语义版本（5.4/历史一致性）

- 冻结：
  - 定义发布快照固化计算字段定义、表达式 AST、依赖图、`expression_version`、所需函数版本集与引擎语义版本；
  - 引擎/函数语义变更必须递增版本，旧版本定义按快照版本求值（或明确迁移/废弃策略），不得静默漂移；
  - 历史记录读取按其 `definition_version` 解析计算字段快照；stored 字段重算不得改写历史版本记录（或按显式版本升级协议）；
  - 查询默认取最新已发布定义时，计算结果与所解析定义版本绑定（plan 记录版本）。
- 测试要求：V1/V2 定义同时存在时各自计算结果一致且可追溯；引擎版本升级回归；历史纯读不写映射/不重算。

---

## 2. R2 实现项（R1 批准后）

| 工作项 | 内容 | 责任层/工程 | 依赖 | 关键测试 |
|---|---|---|---|---|
| R2-W1 | **共享计算内核**：将 `Operation.Domain/Rules` 提升/抽为唯一权威内核（方案 A：新建共享内核工程由 Operation/Query/Definition/Workflow 引用；方案 B：Operation.Domain 作为公共依赖——需主控按 D0 工程边界裁决，禁止复制）。内核包含 AST、解析器、类型检查器、求值器、预算、三值逻辑、错误码映射；不保留第二套实现。 | D1 裁决 + Operation（内核维护）+ D2/BQM | R1-2/3/7 | 内核语义测试；跨模块一致性测试；无重复引擎的架构测试 |
| R2-W2 | **函数 Registry 实现**：以 Registry 为唯一事实来源生成/校验 `expression.schema.json` 枚举，替换 `RuleFunctions` 硬编码分发；实现新增函数（数值/字符串/日期时区/金额币种/类型转换）；类型检查与求值共用元数据。 | Operation/共享内核 + D1 | R1-3 | Registry 一致性、函数正反例、空值/溢出/币种/时区 |
| R2-W3 | **Definition 校验与发布快照**：扩展 `field.schema.json`/`entity.schema.json`；`FieldValidator`/新增 `ComputedFieldValidator` 做结果类型/依赖存在性/无环/预算/模式范围/禁用默认值与客户端赋值校验；发布快照固化依赖图与版本；导入/发布/历史读取回归。 | Definition（D2） | R1-1/4/10 | 真实 PG 发布正反例、环/超限/缺失依赖拒绝、快照不可变、历史纯读 |
| R2-W4 | **A3 `compute` 执行点与传播服务**：新增/复用 A3 服务计算依赖闭包权限（自身策略 ∩ 传递依赖的 `read`+`compute` 与脱敏级别），供 BQM/Operation/导出调用；`FieldUsageCompute` 真正被消费；缓存键绑定主体/部门/策略状态/定义版本。 | A3 + BQM/Operation 调用 | R1-5/9 | 单元 + 真实 PG：Hidden/WriteOnly/Masked 依赖、usages 缺 compute、多角色交集、缓存隔离 |
| R2-W5 | **BQM display 模式**：`QueryValidator` 放行已批准模式的派生字段并执行依赖传播/用途校验；`QueryRuntime` 在 `ShapeFields` 阶段调用共享内核按已授权投影计算（不落库、不参与 filter/sort/aggregate）；隐式投影裁剪规则明确；`QUERY_DERIVED_FIELD_UNSUPPORTED` 仅用于未支持模式/未批准字段；`AggregateFieldSql` 增加第二道 `IsDerived` 防御。 | BQM | R1-8/9、R2-W1/W2/W4 | 真实 PG：display 值、依赖拒绝、mask、跨部门/关联、不落库、非 filter/sort/aggregate |
| R2-W6 | **BQM query 模式（若后续批准）**：受控 SQL/执行计划翻译，成本限制，filter/sort/group_by/aggregate 的依赖闭包与用途复核；与内核语义一致性对照测试（空值/精度/舍入/币种）。 | BQM + 内核 | R1-8（暂拒则不启动） | 真实 PG 正反例、oracle 泄漏负向、成本/超时 |
| R2-W7 | **Operation/BEP business 模式**：Operation 计算字段在锁定行事务快照内求值并写回（仅已批准端口）；依赖读取执行 `read`+`compute` 传播；输出不默认暴露；BEP read/compute 接入字段策略与类型检查（或明确 BEP 不得用于计算字段）；修复 GAP-CF-014/015。 | Operation/BEP（D3）+ A3 | R1-8/9、R2-W1/W2/W4 | 真实 PG：事务回滚、并发锁、依赖拒绝、BEP 负向、无旁路 |
| R2-W8 | **stored 模式与重算（若后续批准）**：迁移新表（计算字段元数据/重算请求/状态/租约）、写入与子表变更触发重算、回填/索引激活、并发与失败回滚、幂等重试、历史兼容。 | D2/D3 + 迁移 | R1-6/10（首版暂拒） | 真实 PG：回填、并发、失败回滚、迁移前后兼容 |
| R2-W9 | **导出联动（REM-004）**：导出端点对计算字段复核 `export` + 依赖闭包可读 + 脱敏最严传播；不生成文件于拒绝时；审计记录字段集合（不含值）。 | REM-004 + A3/BQM | R1-9、R2-W4 | 真实 PG 导出正反例、脱敏、无泄漏 |
| R2-W10 | **错误码/可观测/审计**：稳定错误码常量（Query/Definition/Operation 各自契约，语义一致）、结构化诊断（不含值）、审计事件（计算字段定义变更、拒绝、重算请求，不记录受限值）。 | 各模块 + A3 | R1-5 | 错误语义不泄露测试、审计断言 |

**实施顺序建议**：R1（协议冻结，PCR 批准）→ R2-W1/W2（内核与 Registry）→ R2-W3（Definition 契约/发布）→ R2-W4（A3 传播）→ R2-W5（display）→ R2-W7（business，含修复旁路）→ R2-W9（导出联动）→ R2-W6/W8（query/stored，仅后续批准时）。

---

## 3. 权限传播规则（5.5，必须逐条实现与测试）

1. **依赖闭包**：计算字段 `F` 的可读性/可用性 = `F` 自身字段策略 ∩ 所有依赖字段（传递闭包）的对应权限。任一依赖不可读（`Hidden`/`WriteOnly`，或 `usages` 非空且缺 `read`）→ `F` 不可读/不可用；任一依赖 `usages` 非空且缺 `compute` → `F` 不可计算；多层递归直到叶子字段。
2. **用途复核**：`F` 用于展示/投影 → `F` 可读 + 依赖闭包可读；用于 filter → `F` 的 `filter` + 依赖闭包可读（防布尔盲注）；用于 sort → `F` 的 `sort` + 依赖闭包可读（防排序推断）；用于 aggregate → `F` 的 `aggregate` + 依赖闭包可读（聚合依赖还需叶子 `aggregate`）；用于 export → `F` 的 `export` + 依赖闭包可读 + 脱敏。**禁止把 `read` 权限等同于 `compute` 权限**。
3. **聚合依赖**：`sum(order_items.item_amount)` 类依赖须传播被聚合字段 `read`+`aggregate` 与被关联实体记录范围；仅调用方有权读取且有权聚合的关联行参与计算；行域先于计算。
4. **受限级别与脱敏**：`Masked` 依赖的最严脱敏级别传播到中间值/结果（或拒绝，按协议），不得通过计算结果反推原值；`Hidden`/`WriteOnly` 依赖直接拒绝，不降级为 null/省略后继续返回其他字段暗示存在性（显式引用拒绝；隐式投影整字段裁剪）。
5. **失败语义**：派生字段不可用/依赖受限统一按字段权限拒绝：403 `QUERY_FIELD_FORBIDDEN`（字段自身不可读）或 403 `QUERY_FIELD_USAGE_FORBIDDEN`（用途/依赖 `compute` 不允许）；错误消息仅含字段 ID/用途/上下文，不含依赖值、中间结果、记录内容。
6. **缓存隔离**：按主体/有效部门/策略状态/定义版本绑定，不跨主体复用授权或计算结果。
7. **business/stored 特有**：
   - business 计算在锁定行/事务快照内执行；依赖读取同样传播 `read`+`compute`；结果不默认输出；写目标字段需 `write` 权限；无可用端口时拒绝；
   - stored 字段不接受客户端直接赋值；系统重算须在服务端权限上下文执行并审计；重算结果写入不得绕过字段 `write`/授权策略。

---

## 4. 工程边界（5.6）

- **单一表达式内核**：`Operation.Domain/Rules` 为现有唯一实现；R2-W1 提升为共享内核后，Operation/BEP/Workflow/Query/Definition 全部引用同一实现；**禁止**在 Query/Definition 复制 AST/解析器/求值器/函数表；架构测试（D6）扫描重复类型名/重复函数白名单。
- **职责分离**：
  - D1：Schema/契约/错误码/协议对象/兼容声明；不含运行时；
  - D2（Definition）：计算字段元数据校验、依赖图、发布快照、版本化；不执行查询/写业务数据；
  - A3：权限决策与依赖闭包传播服务；不实现表达式求值；
  - BQM：查询授权与受控执行（display/query 阶段计算调用内核）；不私建授权规则；
  - Operation/BEP（D3）：业务计算与事务边界；不私建第二套权限判断；
  - REM-004 导出：复用 BQM/A3 校验与结果整形，不后置过滤；
  - D4：仅产出/校验 D1 契约，客户端不实现权威求值；stored 字段禁止客户端赋值；
  - D5/前端：只展示服务端结果，禁止“UI 算一遍、后端又算一遍”；
  - D6：独立验证，不修改断言绕过失败。
- **禁止项**：任意 JS/SQL 执行；非确定性函数；在客户端/前端计算权威值；把 `read` 当 `compute`；Mock 证明引擎完成；第二套表达式引擎/函数注册表/授权实现；新增平行查询/写入旁路。
- **共享内核归属风险**：需主控在 R1 冻结前裁决（新建共享内核工程 vs 允许跨模块引用 Operation.Domain），避免 Operation 工程边界被破坏或产生循环依赖。

---

## 5. 测试方案

1. **单元测试（内核/Registry/Definition）**：AST 解析/类型检查/求值/三值逻辑/decimal 精度/舍入/币种/时区/错误/预算；Registry 元数据与 Schema 一致性；依赖图构建/环/预算；发布校验正反例。
2. **真实 PostgreSQL 集成测试（禁止 Mock 冒充）**：
   - Definition：计算字段发布、环/超限拒绝、快照不可变、历史版本读取、导入导出；
   - BQM display：计算值正确、依赖 `Hidden/WriteOnly/Masked` 拒绝、`usages` 缺 `read`/`compute` 拒绝、关联/跨部门、隐式投影裁剪、不参与 filter/sort/aggregate、错误不泄露值；
   - Operation/BEP business：事务内计算、回滚、并发锁、依赖传播、输出不默认暴露、BEP 旁路修复负向；
   - REM-004 导出：`export` + 依赖闭包 + 脱敏、拒绝不生成文件、审计；
   - query/stored（若批准）：受控计划/成本限制、oracle 负向、回填/重算并发/失败回滚/迁移兼容/历史语义。
3. **安全负向测试（必须）**：不可读字段经计算字段/聚合/筛选/排序/导出间接泄漏；错误消息/状态码不泄露存在性与值；多角色策略交集；跨主体缓存隔离；客户端注入表达式/上下文被拒绝。
4. **架构/契约测试**：Schema 正反样例；跨端一致性；单一引擎检查；错误码稳定性；版本兼容（旧 Operation 表达式/BEP/Workflow 1.0.0 回归）。
5. **回归门禁**：现有 196 单元 + Definition/BusinessData/Query/Operation 集成测试全绿；前端 typecheck/lint/test 回归（若有 UI 消费）。

---

## 6. 验收标准（5.7 清单）

- [ ] R1 协议（计算字段定义 Schema、AST、函数 Registry、依赖图/环/预算、Computation 协议对象、重算协议、类型/空值/精度/时区/错误/超时语义、版本语义）获 PCR 批准并冻结。
- [ ] 仅一套表达式引擎/函数 Registry，无第二套实现；任意 JS/SQL/非确定性函数/请求上下文越权引用被拒绝。
- [ ] 发布期：结果类型兼容、依赖存在且已发布、无环（自环/传递/关联/聚合）、预算上限、模式范围（query/stored 首版拒绝）、禁止默认值/客户端赋值全部可验证，失败无残留。
- [ ] 四种模式语义按批准范围实现：display 服务端计算不落库；business 事务快照计算且不默认输出；query/stored 未批准时发布与运行时稳定拒绝；已批准模式行为一致（同一 AST/函数/空值/精度/舍入语义）。
- [ ] 权限传播：依赖闭包 `read`+`compute`、`Hidden/WriteOnly/Masked`、聚合依赖行域先于计算、展示/筛选/排序/聚合/导出用途复核全部生效；`compute` 不再是“仅有常量无执行点”。
- [ ] 间接泄漏负向测试通过：计算字段/聚合/筛选/排序/导出无法推断受限字段；错误与失败语义不泄露值/存在性/中间结果。
- [ ] 历史版本：发布快照固化定义/依赖/表达式/引擎版本；V1/V2 结果可追溯且不漂移；历史读取纯读；stored 重算不改写历史（若批准）。
- [ ] 资源与稳定性：深度/节点/依赖深度/扇出/步数/超时/请求成本上限生效并返回稳定错误码；无 N+1/放大查询（query 模式）。
- [ ] 真实 PG 集成测试与安全负向测试全部通过；现有测试无回归；D6 独立验证通过。
- [ ] 文档：`CURRENT-STATE.md`、`GAP-ANALYSIS.md`、`IMPLEMENTATION-PLAN.md`、`DEPENDENCY-MAP.md`、`TEST-COVERAGE-ANALYSIS.md`、`PROTOCOL-CHANGE-REQUEST.md` 与本计划一致。

---

## 7. 风险与缓解

| 风险 | 说明 | 缓解 |
|---|---|---|
| 第二套表达式引擎 | Query/Definition 为实现 display/query 另写 AST/求值器 | R1 冻结单一内核；D6 架构测试扫描重复实现；主控裁决共享内核归属 |
| C# 求值与 SQL 语义漂移（query） | 空值/精度/舍入/币种在 C# decimal 与 PG numeric 不一致 | 首版暂拒 query；若批准，先定义对照测试向量与受控翻译规则 |
| Operation/BEP 旁路泄漏 | 现有表达式读取原值、BEP 无字段 PDP | 纳入 business 模式前置条件；R2-W7 修复后再开放 business 计算字段 |
| 前端重复计算 | display 在客户端自算 | 协议禁止；服务端返回结果；D5 仅渲染 |
| 协议范围膨胀 | 四种模式+聚合+跨记录一次设计 | 首版仅 display（+business 修复后）；query/stored 发布 Schema 拒绝 |
| 历史语义漂移 | 引擎升级改变旧定义结果 | 快照绑定 `expression_version`/引擎版本；版本化函数 Registry；回归向量 |
| 性能/拒绝服务 | 复杂表达式/跨记录聚合/N+1 | 深度/节点/依赖/扇出/步数/超时/请求成本预算；查询成本限制；无表达式索引承诺 |
| 错误信息侧漏 | 错误包含依赖字段/值/位置 | 稳定错误码+固定消息模板；负向子串断言；诊断仅字段 ID/用途/上下文 |
| 共享内核迁移破坏现有 Operation/BEP/Workflow | 现有表达式测试依赖 Operation.Domain | 保留 1.0.0 行为兼容测试；渐进迁移；不改现有语义默认值 |

---

## 8. 待主控裁决事项

1. **共享内核归属**：新建共享计算内核工程（需 D1 契约与工程边界更新）还是允许 Query/Definition 引用 `Operation.Domain`；无论哪种，必须唯一实现。
2. **首版范围确认**：是否确认 `query`/`stored` 首版仅 Schema 拒绝（符合 D-ADR-003 与 D0 发布范围裁定）；若要求首版支持，需追加迁移、重算与性能验收资源。
3. **business 模式开放前置**：是否把修复 Operation/BEP 字段授权旁路（GAP-CF-014/015）列为 business 计算字段的硬前置。
4. **`expression_version`/引擎版本策略**：旧定义按快照版本求值 vs 强制升级迁移；影响历史一致性验收方式。
