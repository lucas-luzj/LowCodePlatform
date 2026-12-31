# REM-001 计算字段体系 · TEST-COVERAGE-ANALYSIS

- 状态标签：`INVESTIGATING`（只读调查，未新增/修改测试）
- 基线：`remediation/remaining-r0` @ `20270ec`
- 判定口径：仅统计仓库现有测试；`[PostgresFact]`/`SalesScenarioTestBase`/`OperationApiTestBase` 等为真实 PostgreSQL 链路测试，其余为单元测试或内存替身；**不以 Mock 结论冒充真实计算能力**。

## 1. 现有测试清单（与计算字段相关）

| 测试文件 / 类 | 类型 | 现有覆盖 | 与计算字段的关系 |
|---|---|---|---|
| `tests/Operation.UnitTests/Domain/RuleExpressionTests.cs`（`RuleExpressionTests`） | 单元 | 解析全部节点、非法表达式拒绝、深度上限、类型检查正反例、未知字段类型放行、decimal 算术、三值逻辑（Missing/Null/Unknown）、coalesce/conditional/in、白名单函数、context 引用、除零/round 参数错误、节点/深度/步数/超时预算、`EvaluateCondition` 仅 definite true（L30-347）。 | 覆盖**现有规则表达式内核语义**，但无字段依赖/权限/实体类型环境/计算字段模式。 |
| `tests/Operation.UnitTests/Rules/RuleEngineB2Tests.cs`（`RuleEngineB2Tests`） | 单元 | 发布期输入类型诊断、类型不匹配无运行时转换、浮点字面量拒绝、函数元数/未知函数、and/or/not/eq/gt 真值表、null/missing/unknown 传播、函数白名单精确集合、非白名单函数/引用/节点拒绝、禁止任意表达式字符串执行、节点/深度/步数/超时预算、decimal 精确性、round 固定 `AwayFromZero`、溢出/除零/非 decimal 字面量（L38-532）。 | 证明**规则内核**有较好单测；但不覆盖计算字段定义/依赖/权限/业务结果写入/存储。 |
| `tests/Operation.UnitTests/Bep/BepGraphTests.cs` | 单元 | BEP 图校验/拓扑排序/环拒绝（compute 节点仅作字面量测试节点，L118-184）。 | 证明 BEP **节点图**环检测，不是字段依赖环。 |
| `tests/Operation.UnitTests/Contract/OperationContractCompatibilityTests.cs` | 单元 | Operation 契约兼容性。 | 与计算字段无直接关系（表达式 schema 兼容回归参考）。 |
| `tests/Operation.IntegrationTests/Bep/BepAcceptanceTests.cs`（`BepAcceptanceTests`） | 真实 PG（`[PostgresFact]`，`OperationApiTestBase`） | BEP 注册/发布/重复冲突、非法图拒绝、端口类型/join policy、DAG 确定性执行、decision、parallel/join、失败节点、read-compute-decision-operation-end 全流程（L754-755）、operation 节点拒绝/恢复/幂等、终止恢复、节点超时/全局预算、轨迹查询。compute 节点均为**字面量赋值**（如 L166-172、L524-540、L591-607、L630-649、L706-711）。 | 证明 BEP compute 节点可执行，但**不覆盖** compute 表达式引用业务字段、字段权限/脱敏、类型检查、依赖/循环、计算字段落库或输出安全。 |
| `tests/Operation.IntegrationTests/Acceptance/B5PhaseBEndToEndTests.cs` | 真实 PG | Operation 端到端流程（含 compute 节点，L1024-1058）。 | 同上，仅字面量/流程编排；无字段级计算/权限传播。 |
| `tests/Operation.IntegrationTests/Rules/*`、`Security/*` | 真实 PG | Operation 规则/前置条件/不变量/字段写权限/幂等/安全（既有 PCR-002）。 | 覆盖规则执行与写字段 `write` 用途；**未覆盖**表达式读取受限字段（GAP-CF-014）与 `compute` 用途。 |
| `tests/Authorization.UnitTests/Contracts/FieldPolicyRuleTests.cs` | 单元 | `usages` 序列化往返、旧 JSON 兼容、`read/write/filter/sort/aggregate/export/compute` 均被 `FieldPolicyValidation` 接受（L56-72）、非法 usage 拒绝、存储保存校验。 | 仅证明 `compute` 是**合法字符串**，无执行点/传播测试。 |
| `tests/Query.UnitTests/Validation/QueryFieldUsageValidatorTests.cs` | 单元 | `usages` 白名单在 projection/filter/sort/aggregate 的允许/拒绝、隐式投影裁剪、聚合带 relationships 422、`Projection_OnDerivedField_IsRejectedExplicitly`（L270-286：`extensions.is_computed` → 422 `QUERY_DERIVED_FIELD_UNSUPPORTED`）。 | 仅 1 个派生字段拒绝用例（显式 projection）；无隐式投影派生裁剪单测？隐式裁剪由其他用例/运行时测试覆盖（见下）；无依赖/计算值测试。 |
| `tests/Query.UnitTests/Validation/QueryValidatorAggregateTests.cs` | 单元 | 聚合字段/货币混用/分组/关系拒绝；`Validate_AggregateOnDerivedField_IsRejectedExplicitly`（L433-453：聚合派生字段 → 422）。 | 仅 1 个派生聚合拒绝用例；无 filter/sort/group_by 派生单测；无 `AggregateFieldSql` 第二道防御测试。 |
| `tests/Query.UnitTests/Validation/QueryValidatorTests.cs`、`FilterAstParserTests.cs`、`JsonBqmSchemaValidatorTests.cs` | 单元 | BQM 基础校验/过滤解析/Schema 校验。 | 无计算字段/表达式节点。 |
| `tests/Query.IntegrationTests/Security/QueryFieldUsageAuthorizationTests.cs` | 真实 PG（`[PostgresFact]`，`SalesScenarioTestBase`） | `usages` read-only 允许投影、拒绝 filter/sort/aggregate；read/filter/sort 组合；关联过滤缺 filter 拒绝；无 usages 旧策略兼容；Hidden/Masked 在 usages 下行为（L29-216）。 | 覆盖 read/filter/sort/aggregate 用途；**无 `compute`、无派生/计算字段用例**。 |
| `tests/Query.IntegrationTests/Security/QueryAuthorizationRemediationTests.cs` | 真实 PG（7 项 `[PostgresFact]`） | 关联实体字段策略/用途不泄漏；关联记录范围 project/exists；嵌套关系；聚合 scope/字段用途/relationships；游标不绕过；隐式投影不返回缺 read 用途字段（L772）；错误语义不泄露受限字段/记录存在性（L813）。 | 覆盖查询授权整改；**无派生字段/计算字段真实 PG 用例**（派生仅在单元测试）。 |
| `tests/Query.IntegrationTests/Security/QueryReadPathPurityTests.cs`、`QuerySecurityAcceptanceTests.cs`、`Acceptance/*` | 真实 PG | 历史读取纯读、查询安全验收、销售场景。 | 无计算字段。 |
| `tests/Definition.UnitTests/*`、`Definition.IntegrationTests/*` | 单元/真实 PG | 字段类型注册/校验、Schema 校验、定义导入/发布/生命周期/版本。 | 无 `computed` 字段 Schema/校验/依赖图/环用例（字段 Schema 当前无该能力）。 |
| `tests/BusinessData.UnitTests/*`、`BusinessData.IntegrationTests/*` | 单元/真实 PG | 记录写入/版本绑定/历史读取/索引/映射。 | 无 stored 计算字段/重算/回填/并发用例。 |
| `tests/Workflow.*` | 单元/真实 PG | Workflow 表达式输入映射/转移条件（复用规则内核）。 | 无计算字段/字段权限传播。 |
| 前端 `src/frontend/tests/*` | Vitest | C 层渲染/查询适配器/交互。 | 无计算字段/display 求值（grep 无 computed/formula）。 |

## 2. 现有覆盖能力结论

- **规则表达式内核**：单元测试覆盖较充分（解析、类型、三值逻辑、decimal、round、预算、白名单、禁止任意字符串执行），可作为共享内核语义基线回归。
- **BEP compute 节点**：仅有真实 PG 流程测试（字面量赋值），不能证明业务字段引用、权限、类型或计算字段能力。
- **派生字段**：仅 2 个 Query 单元测试（显式投影/聚合 422）证明“防御性拒绝”；无真实 PG 测试、无隐式投影派生裁剪的真实 PG/单元断言、无 filter/sort/group_by 派生测试。
- **A3 `compute`**：仅字符串合法性单测；无任何执行点/传播/拒绝测试。
- **display/query/business/stored 计算字段**：零测试（能力不存在）。
- **存储重算/历史语义**：零测试。

## 3. 缺口测试矩阵（必须新增）

| 编号 | 缺失场景 | 对应需求/缺口 | 测试层级与真实 PG | 验收要点 |
|---|---|---|---|---|
| TC-CF-001 | 计算字段定义 Schema 正反例（合法/缺字段/未知 mode/未知 result_type/默认值/客户端赋值/storage_hint 冲突/type_config 精度缺失） | GAP-CF-001；5.4 | Definition 契约/单元 + 导入/发布集成（真实 PG） | 422 稳定错误码；无残留 |
| TC-CF-002 | 依赖图构建：合法 DAG、自环、2/3 层传递环、经关联/聚合环、缺失/未发布依赖、依赖深度/节点/扇出超限 | GAP-CF-002；5.4 | Definition 单元 + 真实 PG 发布 | 发布期 422；快照固化依赖图 |
| TC-CF-003 | 表达式类型系统扩展：date/datetime/money/quantity/uuid/reference/enum；类型兼容矩阵；禁止请求上下文引用；旧 1.0.0 兼容 | GAP-CF-003/004/017；5.4 | 内核单元 + 契约 Schema | 静态拒绝不兼容；旧表达式回归 |
| TC-CF-004 | 函数 Registry 元数据与 Schema/类型检查/求值一致性；新增函数正反例；未知/非白名单/跨版本函数；空值/溢出/除零/币种/单位/时区边界 | GAP-CF-004/017；5.4 | 内核单元 + 契约测试 | 唯一事实来源；错误稳定 |
| TC-CF-005 | 空值传播（Missing/Null/Unknown）与 coalesce 分离；decimal 精度/scale；舍入策略 half_up/half_even/floor/ceiling/truncate；币种混用拒绝 | GAP-CF-017；5.4 | 内核单元 + 真实 PG 对照 | 跨模式结果一致；错误不泄露值 |
| TC-CF-006 | 资源限制：表达式深度/节点/步数/超时、依赖深度/节点/扇出、单请求计算数/成本、query 成本/超时 | GAP-CF-016；5.4 | 内核单元 + 查询/业务集成（真实 PG） | 稳定错误码；无资源拖垮 |
| TC-CF-007 | A3 依赖闭包权限：依赖 `Hidden`/`WriteOnly` 拒绝；依赖 `usages` 缺 `read`/`compute` 拒绝；多层传递；多角色交集；`Masked` 最严传播；缓存按主体/部门/策略/定义版本隔离 | GAP-CF-009/010；5.5 | Authorization 单元 + 真实 PG（BQM/Operation） | 403 字段/用途错误；消息不含值/存在性 |
| TC-CF-008 | BQM display：服务端计算值正确、不落库、不参与 filter/sort/aggregate/导出；显式投影依赖拒绝；隐式投影裁剪；关联/嵌套/跨部门；`QUERY_DERIVED_FIELD_UNSUPPORTED` 仅未支持模式 | GAP-CF-005；5.3 | 真实 PG（HTTP+A3+BQM） | 结果/裁剪/错误语义；不泄露 |
| TC-CF-009 | BQM query（若批准）：受控计划/成本限制；filter/sort/group_by/aggregate 的 `compute` 复核与依赖闭包；oracle 泄漏负向；与内核语义一致 | GAP-CF-006/010；5.3 | 真实 PG | 负向不泄露；语义对照 |
| TC-CF-010 | BQM 第二道防御：直接构造 plan 时 `AggregateFieldSql` 拒绝派生字段/未支持模式 | GAP-CF-006 | Query 单元 | 防御不依赖 validator 单点 |
| TC-CF-011 | Operation business：锁定行/事务快照计算、结果不默认输出、依赖 `read`+`compute` 传播、写目标字段 `write` 权限、无可用端口拒绝、失败回滚、并发冲突 | GAP-CF-007/014；5.3/5.5 | 真实 PG（Operation 集成） | 事务原子性；无旁路读取 |
| TC-CF-012 | BEP business 负向：read 节点/ compute / decision / input_mapping 不能读取未授权字段或绕过 A3；BEP compute 类型检查/依赖校验 | GAP-CF-015 | 真实 PG（BEP 集成） | 受限字段拒绝/不进入输出 |
| TC-CF-013 | 间接泄漏负向（核心）：`Hidden`/`WriteOnly`/`Masked` 依赖经计算字段在 projection/filter/sort/aggregate/export/排序/聚合结果中的侧漏；错误消息/状态码不含值/中间值/存在性 | GAP-CF-010/014/015；5.5；任务书 3.7 | 真实 PG（全链路）+ 子串断言 | 全部拒绝或裁剪且不泄露 |
| TC-CF-014 | 导出联动：计算字段导出复核 `export` + 依赖闭包可读 + 脱敏；拒绝不生成文件；审计字段集合不含值 | GAP-CF-010；REM-004 GAP-EX-007 | 真实 PG（导出端点） | 与 REM-004 契约一致 |
| TC-CF-015 | stored 重算（若批准）：回填、写入/子表变更触发、重算请求/状态/幂等/租约/重试、并发写与重算冲突、失败回滚无半更新、索引激活、迁移前后读写兼容 | GAP-CF-008/012；5.3 | 真实 PG（新迁移） | 并发/回滚/迁移兼容 |
| TC-CF-016 | 历史版本语义：V1/V2 定义同时存在时各自计算字段结果一致且可追溯；引擎/函数版本升级不改变旧定义结果；历史读取纯读不重算；stored 重算不改写历史 | GAP-CF-013；历史一致性 | 真实 PG（Definition/BusinessData/Query/Operation） | 快照/版本回归向量 |
| TC-CF-017 | 暂拒模式：`query`/`stored` 在发布 Schema 与运行时稳定拒绝（422 `COMPUTED_FIELD_UNSUPPORTED_MODE`）；不得静默当普通字段读写 | GAP-CF-005/006/008；首版范围 | Definition 单元 + 真实 PG | 明确拒绝、无副作用 |
| TC-CF-018 | 契约/架构测试：Schema 正反样例、错误码稳定、单一表达式内核/Registry（无重复类型/白名单）、旧 Operation/BEP/Workflow 1.0.0 回归 | GAP-CF-003/004/011；5.6/5.7 | Contract/Architecture 测试 + 全量回归 | 无第二套引擎；兼容 |

## 4. 测试门禁建议

1. 所有安全/权限/重算/历史一致性用例必须走**真实 PostgreSQL** + 真实 A3 PDP + 真实 HTTP 管线；不得用内存替身/Mock 作为“能力已完成”证据。
2. 错误响应统一断言：仅 `code`/`message`/`correlation_id`（及可选诊断），不含记录数据/依赖字段值/中间结果；负向用例附加禁止子串断言（参考 `QueryAuthorizationRemediationTests.AssertErrorWithTextAsync` L43-64）。
3. 现有测试全量回归（Operation/BEP/Workflow 表达式、Query 授权、Definition 发布、BusinessData 版本绑定）不得因共享内核提升或 `IsDerived` 行为变化而弱化/删除。
4. D6 独立验证从 D1 契约向量出发，覆盖 TC-CF-001～018；不以实现方自测替代独立验收。
