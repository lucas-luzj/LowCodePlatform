# R1 安全审查（R1-SECURITY-REVIEW）

- 基线：`remediation/r1-protocol`（基于 `remaining-r0` @ `d9400b3`）
- 范围：54 项协议提案、11 个 R1 Schema 与 73 条测试向量的安全审查；**不审查/不修改任何业务运行时实现**
- 依据：`../DECISION-001.md` DEC-01～08（尤其 DEC-07 `APPROVED_PRIORITY_P0`）、`../integration/GATE-REPORT.md` 风险 R-01～R-09、`docs/remediation/PCR-004/QUERY-USAGE-AUTHORIZATION.md` §3
- 结论：R1 协议材料在授权、字段用途、错误不泄露、事务/幂等/并发、版本漂移、预览生产一致性、Mock 依赖方面**均有明确约束与负向向量/测试要求**；存在 1 项 P0（D7 旁路，独立分支处理）与若干 R2 必须验证项，列入 §6。

## 0. D7 P0 字段授权旁路修复的边界声明（DEC-07）

- **D7 P0 字段 compute/read 修复现已在 main**，本次 R1 仅校正审查记录中的历史状态，不重新修改业务实现。代码证据与真实 PostgreSQL 测试见 `docs/remediation/P0-FIELD-AUTH/SECURITY-FIX-REPORT.md`；Operation 输出投影和状态转换消息修复见 `docs/phase-d-rebuild/remediation/D7-S1-SECURITY-REVIEW.md`。
- D7 范围严格限制为：修复现有 Operation/BEP 字段授权旁路、复用现有 A3、添加必要安全负向测试；**不新增计算字段功能、不修改未批准的计算字段协议、不顺便重构其他 Operation/BEP 功能**。
- R1 为 D7 及后续 R2 定义**共享授权上下文**与**负向测试向量要求**（见 §2、§3）；R1 产出的 `computation-protocol`、`computed-field-definition`、`operation-write-extension` 等 Schema 负向向量作为协议层契约测试，真实 PostgreSQL 负向测试在 D7/R2 实施阶段补齐。

## 1. 逐项安全审查

### 1.1 授权旁路（授权唯一来源 A3）

| 审查项 | 审查结论 | 协议约束 / 证据 | 处置 |
|---|---|---|---|
| Operation 表达式读取原始 `snapshot.Data`（修复前 R-01） | **已在 main 修复** | 当前 `OperationRuntime` 注入 A3 `IFieldAccessEvaluator`，静态收集字段引用后按 `Compute` 用途 fail-closed，并使用 `BuildComputeView` 裁剪表达式上下文；详见 `docs/remediation/P0-FIELD-AUTH/SECURITY-FIX-REPORT.md`，真实 PostgreSQL Operation 安全测试 10 项通过 | P0 compute 旁路已不再是 main 的未修复项；D7-S1 又补充 Operation 输出 `read` 投影，见 `D7-S1-SECURITY-REVIEW.md`。AUD-004 成功审计 payload 仍保留 before/after 原值，单独登记为残余风险 |
| BEP `read` 节点读取未裁剪记录（修复前 R-01） | **已在 main 修复** | 当前 `BepRuntime` 对 read 节点执行 A3 `IAuthorizationPdp` + `IRecordAuthorizationEvaluator`，并用 `IFieldAccessEvaluator.ProjectReadableData` 裁剪/掩码；计算、decision、input mapping 等表达式引用还会检查 `Compute` 用途。详见 P0 字段授权修复报告，真实 PostgreSQL BEP 安全测试 8 项通过 | 仍需在 R2 对跨部门、Hidden/Masked、Resume 策略变化及节点状态语义做完整回归；节点级失败目前保留 BEP 实例状态响应语义，不代表所有运行时风险已关闭 |
| 父/子记录仅检查父存在、硬编码动作 | 协议已禁止 | REM-OP-002/009：父/子/关系授权可配置、事务内锁内复核、不得信任客户端父/子 UUID/归属/版本；Schema `operation-write-extension` 强制显式授权配置（`child_authorization` 三项必填） | R2 向量 V-01/V-02/V-05/V-06 |
| 关系写入无关系级授权 | 协议已禁止 | REM-OP-006/009：源/目标实体 PDP + 记录级授权 + 关系级授权 | R2 向量 V-06/V-17 |
| Workflow 启动/任务动作绕过 Operation 无 PDP | 协议已收口 | REM-OP-004：经 Operation 统一受理，目标记录/任务关联记录 PDP；候选角色/部门仅附加约束，不替代 A3 | R2 向量 V-15/V-16 |
| 模块管理仅统一管理员、未逐动作 | 协议已扩展 | REM-BDM-015：`module:create/edit_draft/validate/publish/activate/read_draft/read_history/read_publication`，默认拒绝，操作者仅来自服务端身份 | R2 逐动作 401/403/200 向量 |
| 计算字段/导出是否自建授权 | 无第二套授权 | REM-CF-008/011、REM-EX-003/004 均消费 A3；禁止 `read` 代替 `compute`；禁止导出层“先全查再过滤” | Schema 负向向量 + R2 真实 PG |
| 旧写入口旁路（`Runtime:LegacyRecordWrites:Enabled`） | 既有风险（R-06）；按 DEC-06 处理 | DEC-06：删除可重新启用配置，旧接口固定 403 `LEGACY_WRITE_DISABLED`；R1 不修改运行时 | 独立计划迁移调用者（e2e/前端/夹具）并移除开关；CI 增加旧写入调用扫描 |

### 1.2 字段用途 `read` / `compute` / `export` 区分

| 用途 | 协议要求 | 审查结论 | 负向向量 / 测试要求 |
|---|---|---|---|
| `read` | BQM 投影/读取按 A3 字段策略；`Hidden`/`WriteOnly` 拒绝；`Masked` 脱敏 | 既有 PCR-001/004 语义保持；REM-CF-008 扩展依赖传播 | `computed-field-definition#reject_query_mode`；R2 真实 PG 字段裁剪/脱敏断言 |
| `compute` | 依赖字段 `usages` 非空必须含 `compute`；不得以 `read` 代替；`usages==null` 按协议默认兼容 | REM-CF-008/011 明确执行点；R1 Schema `computation-protocol` 错误码含 `COMPUTED_FIELD_USAGE_FORBIDDEN`/`COMPUTED_FIELD_DEPENDENCY_FORBIDDEN` | `computation-protocol#reject_unknown_error_code`、`#reject_error_missing_correlation`；R2 依赖受限字段拒绝 403 |
| `export` | 根/关联/嵌套字段 `usages!=null` 必须含 `export` 且叠加 `read`；`Hidden`/`WriteOnly` 拒绝、`Masked` 脱敏；显式不可导出字段整单 403、不生成文件 | REM-EX-002/003/010；`export-request` Schema 禁止 `*` 通配与原始查询字段 | `export-request#reject_wildcard_field`、`#reject_unsupported_format`、`#reject_unknown_property`；R2 真实 PG 403 不生成文件 |
| 计算字段导出传播 | 自身 `export`∩`read` ∩ 依赖闭包 `read`∩`compute` ∩ 聚合叶子 `aggregate` 与目标实体范围 ∩ 最严脱敏 | REM-EX-010 联动 REM-CF-008；依赖受限则派生字段不可导出 | R2 在导出端点复跑 REM-001 负向向量 |

### 1.3 Hidden / WriteOnly / Masked 处理规则

| 状态 | 读取/计算 | 导出 | 写入 | 前端状态 | 审查结论 |
|---|---|---|---|---|---|
| `Hidden` | 拒绝（403，不暗示存在性） | 拒绝（整单 403） | 不可写（不可见字段不接受客户端赋值） | `field-permission-state.state=hidden`，`authoritative=false` | 协议一致；前端隐藏非安全门 |
| `WriteOnly` | 读取/计算拒绝 | 拒绝 | 允许写（按 write 用途） | `state=write_only` | 协议一致；写后可读性由 A3 决定 |
| `Masked` | 返回脱敏值；计算依赖按最严传播（不得用未脱敏原值反推） | 脱敏输出 | 按 write 策略 | `state=masked` 必须带 `mask_strategy`（Schema 强制） | Schema 负向 `field-permission-state#reject_masked_without_strategy` |
| 依赖传播 | 依赖闭包中任一 `Hidden/WriteOnly` → 计算字段拒绝；`Masked` 最严脱敏传播 | 同左 | — | — | REM-CF-008 明确 |
| 前端越权声明 | — | — | — | `authoritative` 必须 `false` | Schema 负向 `field-permission-state#reject_authoritative_true` |

### 1.4 错误信息不泄露

| 审查项 | 协议约束 | 证据 |
|---|---|---|
| 计算错误对象 | 仅允许 `kind/code/message/field_id/usage/correlation_id`；`additionalProperties:false`；错误码为 8 个冻结稳定码 | `computation-protocol#reject_error_with_value`（携带 value 被拒）、`#reject_unknown_error_code` |
| 错误消息内容 | 模板仅含字段 ID/用途/上下文/correlation_id；不含字段值/中间结果/存在性 | REM-CF-005 文本 + Schema 封闭对象 |
| 导出错误 | 统一 `code/message/correlation_id`；拒绝/失败不泄露记录存在性与字段值；不生成部分文件 | REM-EX-001/003/007；`export-request` 负向向量 |
| 模块错误 | 错误不泄露未授权对象存在性；精确目标仅在授权响应返回 | REM-BDM-017；`business-module-publication#reject_failed_without_diagnostics` |
| 授权失败不回显 | 字段/用途拒绝统一 403 且不回显依赖值 | REM-CF-008/011、REM-EX-003 |
| 审计不含敏感值 | 导出/Operation 审计不含受限值、文件内容、令牌明文；敏感字段递归脱敏 | REM-EX-007、REM-OP-007 |

### 1.5 事务 / 幂等 / 并发

| 审查项 | 协议要求 | Schema/向量约束 | 审查结论 |
|---|---|---|---|
| Operation 写入事务 | 业务写入 + 审计 + Outbox 同事务原子提交；任一失败整批回滚；`OutcomeUnknown` 不自动重试 | `operation-write-extension` 强制高风险 kind 幂等必填；`business-module-publication#reject_published_not_activated` 等状态约束 | 边界明确；跨 Runtime 不宣称原子事务（DEC-02） |
| 聚合子记录 | 父记录锁内差异计算；父/子版本校验；整批回滚；删除策略经 BDM 端口（不自实现） | `operation-write-extension#valid_child_update`、`#reject_child_update_missing_mutations` | 一致 |
| Workflow 异步受理 | Operation 受理事务与 Outbox 原子；Workflow 独立事务；消费者以 execution id 幂等；唯一约束防重复实例；死信受控重放 | `operation-write-extension#valid_workflow_start`、`#reject_unknown_kind` | 无“复制引擎”与“伪原子事务” |
| 模块发布 | `publication_id` 幂等、`request_hash` 意图指纹、`expected_draft_revision`、租约/代次/generation 拒绝过期 worker、收据终态不可改、激活 CAS | `business-module-publication` 正/负向量（Published/activated 组合、失败诊断、失败收据错误码） | 一致 |
| 导出 | 同步只读；幂等键绑定指纹；每主体并发限制；超限显式失败不静默截断；分页顺序稳定 | `export-request#valid_sync_csv`、`#reject_missing_fields`；BQM 1000 行截断需先解决 | 一致（异步状态机 Batch C 暂缓） |
| 并发冲突 | expected_version 冲突 409；同幂等键并发仅一成功；同 publication 目标版本并发仅一 job | 错误码 REM-OP-007/REM-BDM-017 | 一致 |

### 1.6 版本漂移

| 审查项 | 协议要求 | 证据 |
|---|---|---|
| 计算表达式/引擎版本 | 发布快照固化 AST/依赖图/expression_version/函数版本集/引擎语义版本；旧定义不漂移 | REM-CF-009；`computed-field-definition#reject_expression_version_1`、`dependency-graph#reject_budget_out_of_range` |
| 模块精确引用 | `version_reference` 必须整数 `target_version` + `target_artifact_hash` + `mapping_version`；禁止 latest/草稿/未发布 | REM-BDM-002；`business-module-definition#reject_latest_reference` |
| 运行时固定版本 | 模块上下文禁止缺省回落 latest；历史版本纯读无供给副作用 | REM-BDM-008/009 |
| 上游版本化 | Query/UI/Permission 必须版本化，但不得建三套独立发布体系；BusinessModule 聚合发布快照 | DEC-05；REM-BDM-010/011/012；REM-BDM-013 并入版本依赖模型 |
| UI 已发布工件 | 生产读已发布不可变工件，不读管理草稿；历史版本不漂移 | REM-UI-006 |
| 导出定义版本 | 导出创建固定定义版本或漂移 fail-closed（`EXPORT_DEFINITION_CHANGED`） | REM-EX-001/008 |

### 1.7 预览与生产一致性

| 审查项 | 协议要求 | 证据 |
|---|---|---|
| 单一编译/渲染链 | 预览与生产共享 `UiDefinition`、Compiler、`RenderPlan`、Component Registry、条件求值、绑定解析、Action 解析 | DEC-03；REM-UI-002/003/004；REM-UI-003 下线 `RuntimePageHost` 双渲染分支 |
| 预览数据提供者 | 预览可用测试数据提供者，但不得用第二套编译/渲染实现；`mock:true` 不得当作生产能力 | REM-UI-006 |
| 生产数据来源 | 生产必须读已发布不可变 UI 工件，不得读管理草稿；普通用户不得读草稿 | REM-UI-006；REM-BDM-011 |
| 条件失败语义 | 条件求值失败 fail-closed（不静默显示）；条件不得作为权限替代 | REM-UI-002；REM-UI-005 |
| 字段权限状态 | 前端状态仅展示层，`authoritative=false`；服务端 A3/BQM 为最终事实 | `field-permission-state#reject_authoritative_true` |
| 校验一致性 | `/validate` 覆盖组件 Registry/ABI/props/交互解析或明确仅结构校验；前后端同一定义同诊断 | REM-UI-006 |

### 1.8 Mock 依赖审查

| 审查项 | 结论 | 证据 |
|---|---|---|
| R1 契约测试是否用 Mock | **否**；`tests/Protocol.ContractTests` 使用 `JsonSchema.Net` 真实校验 Schema 正/负向量，无 Mock、无跳过 | [R1-CONTRACT-TEST-REPORT.md](R1-CONTRACT-TEST-REPORT.md) |
| 协议是否允许 Mock 冒充能力 | 禁止：REM-UI-006 `mock:true` 不得当预览/生产能力；REM-EX-005/006 文件/令牌测试禁止 Mock 替代真实文件服务；REM-OP/REM-BDM 测试必须真实 PostgreSQL | 各 PCR 安全要求汇总 |
| 异步/文件能力 | REM-EX-005/006 DEFERRED，未冻结前不得以 Mock/占位宣称已实现；同步 CSV 先行的限额/分页须真实 PG 验证 | DEC-04；R1-PROTOCOL-REGISTER |
| D7 修复验证 | 必须真实 HTTP + A3 PDP + BQM/Operation 链路负向测试，不得用 Mock 证明授权修复 | DEC-07；REM-001 安全要求 |
| 陈旧构建产物 | `BusinessModule.*.dll` 无源码，易被误判为基线能力；D8 独立分支清理，R1 不依赖其存在 | GATE-REPORT R-08；DEC-08 |

## 2. R1 定义的共享授权上下文（供 D7 与 R2 复用）

R1 在 `computation-protocol.schema.json#/$defs/context` 中固化共享授权上下文契约，D7 与各运行时须使用同一字段语义（不得各建字段）：

| 字段 | 必填 | 语义 | 约束 |
|---|---|---|---|
| `kind` | 是 | const `context` | 对象判别 |
| `principal_id` | 是 | 业务主体 UUID | 拒绝 bootstrap Admin 作为业务主体 |
| `active_department_id` | 否 | 有效部门 UUID | 记录级授权范围依据 |
| `application_code` | 是 | 应用编码 | 应用级授权范围 |
| `entity_id` | 是 | 目标实体 | 字段/记录策略对象 |
| `definition_version` | 否 | 定义版本（精确） | 版本漂移绑定 |
| `mode` | 是 | `display` / `business` | `query`/`stored` 被拒（`computation-protocol#reject_context_stored_mode`） |
| `requested_usages` | 是 | `read/compute/filter/sort/aggregate/export` 子集，非空唯一 | 依赖字段须同时满足 `read`∩`compute`；导出须 `export` |
| `policy_version` | 否 | 策略版本 | 缓存隔离键组成部分 |
| `correlation_id` | 是 | 关联标识 | 错误/审计关联；不含敏感值 |

共享授权上下文要求（D7 与 R2 共同遵守）：
1. 授权判定必须在读取/计算/SQL 编译前完成；拒绝优先于幂等读取；重放按当前权限重新校验。
2. 字段权限决策输出 `FieldPolicies`（含 `usages`、Hidden/WriteOnly/Masked 与脱敏策略），由 A3 权威产生；运行时不得自行推断。
3. 依赖闭包传播：计算字段/聚合/排序/筛选/导出均按依赖闭包 `read`∩`compute`（导出再加 `export`）；`Hidden/WriteOnly` 依赖拒绝、`Masked` 最严传播。
4. 缓存键必须包含 `principal_id + active_department_id + policy_version + definition_version`（模块上下文再加 `publication_id/generation/artifact_hash`），不得跨主体复用。
5. 错误响应仅含稳定 `code/message/correlation_id`（及可选 field_id/usage），不含值/中间结果/存在性。

## 3. 负向测试向量要求（D7 与 R2 必须覆盖）

R1 已交付的协议层 Schema 负向向量（真实运行通过，见 R1-CONTRACT-TEST-REPORT）：

| 类别 | 负向向量 |
|---|---|
| 非法计算模式 | `computed-field-definition#reject_query_mode`、`#reject_stored_mode`、`computation-protocol#reject_context_stored_mode`、`dependency-graph#reject_node_unsupported_mode` |
| 请求上下文越权 | `computation-expression-v2#reject_context_ref` |
| 错误泄露 | `computation-protocol#reject_error_with_value`、`#reject_unknown_error_code`、`#reject_error_missing_correlation` |
| 高风险动作缺幂等/绑定 | `operation-write-extension#reject_business_action_idempotency_false`、`#reject_child_update_missing_mutations`、`#reject_relation_link_missing_binding` |
| 非法状态转换/失败无诊断 | `business-module-publication#reject_published_not_activated`、`#reject_failed_without_diagnostics`、`#reject_invalid_state`、`#reject_failed_receipt_without_error_code`、`business-module-definition#reject_published_missing_publication`、`#reject_failed_without_diagnostics` |
| 版本漂移/非精确引用 | `business-module-definition#reject_latest_reference` |
| 导出通配/注入 | `export-request#reject_wildcard_field`、`#reject_unknown_property` |
| 前端当安全门 | `field-permission-state#reject_authoritative_true`、`#reject_masked_without_strategy` |
| 私有映射通道/缺版本 | `business-module-view-definition#reject_private_parameters_channel`、`#reject_action_missing_version` |

已落地的 D7 P0 修复证据及 R2 仍需执行的真实 PostgreSQL 负向回归要求（**R1 不执行**）：

| 编号 | 场景 | 期望 |
|---|---|---|
| NEG-AUTH-01 | Operation 表达式读取 `Hidden` 字段并写入可见字段 | 拒绝 403，无写入、无审计值泄露 |
| NEG-AUTH-02 | Operation 表达式读取 `WriteOnly` 字段 | 拒绝 403 |
| NEG-AUTH-03 | Operation 表达式读取 `Masked` 字段用于计算 | 仅脱敏值参与计算或拒绝，不得使用原值反推 |
| NEG-AUTH-04 | 依赖字段 `usages` 非空但缺 `compute`（仅有 `read`） | 拒绝计算 `COMPUTED_FIELD_USAGE_FORBIDDEN` |
| NEG-AUTH-05 | BEP `read` 节点读取跨部门/隐藏字段 | 经 A3 拒绝，不得绕过 |
| NEG-AUTH-06 | 导出字段缺 `export` 用途 / 为 `Hidden`/`WriteOnly` | 整单 403，不生成文件 |
| NEG-AUTH-07 | 导出字段为 `Masked` | 输出脱敏值 |
| NEG-AUTH-08 | 子记录越权/伪造父 UUID/无关系级授权 | 拒绝且无写入 |
| NEG-AUTH-09 | 无权限主体读取模块草稿/历史版本 | 拒绝 403；普通用户仅可读已发布工件 |
| NEG-AUTH-10 | 错误响应/审计/日志子串断言 | 不含受限字段值、令牌明文、中间结果、存在性提示 |
| NEG-AUTH-11 | 预览与生产同定义条件求值 | 结果一致；未注册表达式 fail-closed 诊断；`mock:true` 不产生业务写入 |
| NEG-AUTH-12 | 策略变更后重放同一幂等键请求 | 按当前权限重新校验，越权拒绝 |

## 4. 安全不变量（协议冻结前置）

1. 授权唯一来源 A3；任何层不得自建授权判断或第二套 PDP。
2. 业务写入唯一来源 Operation；Workflow/BEP/UI 不得直写业务记录；旧写入口不得重新启用。
3. 表达式为受限 AST；禁止任意 JS/SQL/动态脚本；计算字段禁用 `context_ref`；函数必须确定性白名单。
4. `read` ≠ `compute` ≠ `export`；依赖闭包传播；`Hidden/WriteOnly` 拒绝、`Masked` 最严传播。
5. 错误/审计/日志不泄露受限值、中间结果、存在性、令牌明文。
6. 事务边界明确：Operation 受理事务与 Outbox 原子；不宣称跨 Runtime 原子事务；`OutcomeUnknown` 不自动重试。
7. 版本固定与精确引用；禁止 latest/草稿；历史读取按当前主体授权。
8. 预览与生产同编译/渲染链；生产读已发布不可变工件；`mock:true` 非生产能力。
9. 测试不得用 Mock 冒充能力；授权/泄漏/版本/一致性必须真实 PG/真实 HTTP 验证。

## 5. R1 发现的协议级安全风险与处置

| 编号 | 风险 | 级别 | 处置 | 责任/状态 |
|---|---|---|---|---|
| SR-01 | Operation/BEP 字段授权旁路（修复前 R-01） | **P0，修复已在 main** | Operation `BuildComputeView`/Compute 授权、BEP PDP/记录范围/read 投影/Compute 限制均有实现与真实 PG 测试；D7-S1 的输出 `read` 投影也已合入 main | P0 原始缺陷已关闭；R2 仍需完整复测和检查 AUD-004 等残余风险 |
| SR-02 | 计算字段 `business` 模式若在 D7 前开放会放大旁路 | P0（条件） | DEC-01 规定 business 有条件批准（先完成 D7）；Schema 允许 business 但 R2 不得在 D7 验收前启用 | 由 R1 出口条件与 R2 门禁约束 |
| SR-03 | 导出 `Action` 语义（复用 read vs 独立 export）未最终裁定（REM-EX-004） | P1 | 协议保留两选项并标注待 A3 决策；Phase 1 推荐复用 read + 字段 export；Batch B 冻结前由 A3 确认 | REM-EX-004（Batch B PROPOSED） |
| SR-04 | BQM `MaxResultRows=1000` 静默截断若被导出误用导致数据缺失 | P1 | DEC-04 要求先解决截断并验证受控分页（顺序稳定、分页期间变化一致性）；导出超限显式失败 `EXPORT_LIMIT_EXCEEDED`；同步 2,000 行上限以真实分页验证为前提 | REM-EX-008（Batch B）+ R2 验证 |
| SR-05 | 旧写入口调用者仍存在（e2e/前端/测试夹具） | P1 | DEC-06：迁移调用者、删除 `Runtime:LegacyRecordWrites:Enabled`、旧接口固定 403 `LEGACY_WRITE_DISABLED`；CI 增加旧写入调用扫描 | 独立计划；R1 未改运行时 |
| SR-06 | 生产宿主读管理草稿 + `mock:true` 预览 | P1 | DEC-03 + REM-UI-006：生产读已发布不可变 UI 工件；普通用户不得读草稿；`mock:true` 不得当预览 | Batch A READY_FOR_FREEZE；R2 实施验证 |
| SR-07 | 陈旧 `BusinessModule.*.dll` 无源码易被误判能力 | P2 | D8 独立分支 `remediation/d8-baseline-cleanup` 清理并加入基线检查 | D8 分支处理中 |
| SR-08 | 管理端逐动作授权缺失（仅 PlatformAdmin） | P1 | REM-BDM-015 定义 `module:*` 动作集合与默认拒绝；操作者服务端注入 | Batch A READY_FOR_FREEZE；R2 验证 |
| SR-09 | 上游版本化（Query/UI/Permission）未就绪时模块可能被误发布 | P1 | DEC-05：上游未就绪前模块不得进入 Published；Schema 强制 Published 需精确引用与发布标识 | REM-BDM-010/011/012（Batch B）；Schema 已约束 |

## 6. 审查结论

- R1 协议与 Schema 层面：**无未处置的协议设计级授权旁路**；DEC-07 Operation/BEP 字段 compute/read P0 修复和 D7-S1 输出投影修复均已在当前 main，具备对应真实 PostgreSQL 测试报告。R2 仍须按 NEG-AUTH-01～12 复测最终集成链路，并处理已记录的审计 payload 原始值等残余，不得把历史 P0 修复报告等同于 Phase D 全部安全验收。
- 需要 R2 真实 PostgreSQL/HTTP 验证的安全项：NEG-AUTH-01～12、导出 403 不生成文件、分页完整性、模块发布不可见准备与激活原子性、预览/生产一致性。
- **未用 Mock 冒充任何能力验证**；R1 契约测试为真实 Schema 校验。
