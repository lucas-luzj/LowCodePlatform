# R2 协议决策提案（负责人已批准）

- 日期：2027-01-02
- 状态：`APPROVED_FOR_R2_IMPLEMENTATION`
- 对应门禁：`R2-PROTOCOL-GATE.md`
- 目的：将 R2 的协议阻塞转换为可逐项批准、拒绝或修改的明确决策。
- 批准记录：项目负责人于 2027-01-02 在 ChatGPT 对 R2-DEC-01 至 R2-DEC-13 全部推荐方案作出明确整体批准。批准范围仅限本文件列明的 13 项决策，不代表批准 R1 Batch B/C 其他提案。
- 执行约束：将本文件作为 R2 协议修订基线；逐项更新权威协议登记册、Schema、vectors、Contracts 与实现任务。与既有 R1 FROZEN 合同冲突时，必须以本次明确批准的修订形成可追踪的 amendment，不得静默覆盖旧合同。

## 0. 批准记录

项目负责人已明确批准本文件版本中的全部推荐决策：`R2-DEC-01` 至 `R2-DEC-13`，无排除项、无保留项。批准时间：2027-01-02（对话确认）。后续若实现中发现需要改变已批准语义，必须另提修订决策，不得自行偏离。

本文建议优先采用最小、显式、可审计且默认拒绝的合同。任何跨步骤写入均不宣称跨事务原子性；任何 UI 条件均不构成授权；所有业务数据访问仍由 A3/BQM/Operation 服务端执行授权。

## 1. 决策总览

| ID | 阻塞 | 推荐决策 | 批准后解锁 |
|---|---|---|---|
| R2-DEC-01 | Computation Result 无法表示 Money/Quantity | 增加带 discriminator 的封闭 typed-value union | Engine typed result 对外序列化 |
| R2-DEC-02 | Computed Definition 发布快照不完整 | 不可变快照固定依赖图、Registry、Engine 语义版本 | Definition/BQM/Operation 精确消费 |
| R2-DEC-03 | replace collection 删除/差异/并发语义缺失 | 明确声明式全量替换 + 每子项授权/版本 + 单事务 | replace_child_collection Runtime |
| R2-DEC-04 | operation_sequence 每步映射与补偿缺失 | 显式 step mapping、receipt、fail-fast saga 语义 | sequence consumer/runtime |
| R2-DEC-05 | Workflow input property 与 A3 field usage 无映射 | 显式 property binding；未映射属性归 Workflow-only | Task input field authorization |
| R2-DEC-06 | BusinessModule action 不在 A3 Registry | 新增 business_module resource/action allowlist | 对外管理 API |
| R2-DEC-07 | BusinessModule content_hash 无 canonical preimage | 服务端 canonicalize + hash，排除服务端元数据 | hash 完整性校验 |
| R2-DEC-08 | Published/Activation/Runtime lifecycle 未闭环 | 不可变发布快照 + 独立 activation pointer + 精确解析 | Published/Activation/Runtime |
| R2-DEC-09 | Query Definition 发布与精确版本契约缺失 | query_id@version 只能解析不可变 published snapshot | BQM binding production |
| R2-DEC-10 | display_rules target/effect/priority 未定义 | 受限 target + 明确 effect 组合优先级 | display_rules compiler/runtime |
| R2-DEC-11 | ConditionRef 生产 resolver 缺失 | 精确版本引用 + 服务端 resolver；缺失拒绝 | visible_when / Interaction 条件生产接入 |
| R2-DEC-12 | Detail/Form record locator/parameter mapping 缺失 | 显式 record locator 与参数映射，禁止隐式猜测 | detail/form query/update adapter |
| R2-DEC-13 | Detail/Form/Query binding 的版本与字段权限上下文 | binding pin query/entity/field snapshot；授权状态由服务端投影 | 完整 detail/form binding |

---

## 2. R2-DEC-01 — Computation Result typed value

**现状/冲突**

冻结的 computation Result value 只接受 string/number/boolean/null；计算字段定义与类型语义同时要求 Money `{amount,currency}`、Quantity `{value,unit}`。降级为裸 decimal 会丢失币种/单位语义。

**推荐决策**

将 Result.value 改为封闭 tagged union，新增必需的 `value_type` discriminator。允许值类型：`null|string|integer|decimal|boolean|date|datetime|uuid|enum|reference|money|quantity`。Money 固定为 `{amount: decimal, currency: ISO-4217 code}`；Quantity 固定为 `{value: decimal, unit: stable unit code}`。discriminator 与 payload 必须一致；未知类型、额外属性、非法 currency/unit 一律拒绝。

- Decimal 使用十进制字符串的规范表示，避免 JSON binary float 造成精度漂移。
- Result 继续包含既有 status/error 结构；失败结果不得携带部分值。
- 结果字段的 precision/scale/rounding 由已发布目标字段快照约束，不允许调用方指定舍入规则。

**需修改**：computation-protocol schema、正反向 vectors、Contracts serializer、跨语言兼容测试。**不改变**内部 Engine 的 Money/Quantity 类型语义。

**验收**：Money/Quantity 往返序列化；币种/单位不匹配拒绝；精度边界；未知 discriminator/字段拒绝；错误结果无 value；旧 scalar vectors 不回归。

## 3. R2-DEC-02 — Computed Definition immutable snapshot

**推荐决策**

Definition 每次发布生成不可变 `computed_definition_snapshot`，至少固定：

- application/entity/definition identity 与精确 definition version；
- computed field identity、表达式 AST/profile/version；
- 完整依赖闭包与稳定拓扑序；
- Function Registry id/version/content digest；
- Engine semantic version；
- 结果类型、precision/scale/rounding 配置；
- 发布时 Schema/validator compatibility version。

Snapshot ID 由服务端生成，内容不可变；修订必须产生新版本/新 snapshot。Runtime 只能按已发布的 snapshot ID 精确解析，禁止 Draft/latest fallback。历史 snapshot 保留只读。缓存键必须绑定主体、有效部门、A3 policy version、snapshot ID 与用途。

**授权顺序**：A3 对依赖闭包逐字段执行 read 与 compute 两种独立用途判定，并返回各实体 record scope；调用方必须在读取/聚合之前应用 record scope。任何依赖拒绝则整体拒绝，不先读后裁剪。

**验收**：发布后 Draft 修改不影响 snapshot；历史版本可复现；Registry/Engine 版本漂移拒绝；依赖闭包授权在读取前发生；跨主体/部门/策略缓存隔离。

## 4. R2-DEC-03 — replace_child_collection semantics

**推荐决策**

采用声明式全量替换语义：请求中的 child collection 是该 relationship 在本次操作完成后的完整期望集合。

- 每个子项必须带稳定 child record ID（新建子项使用显式 create item 形状）及适用的 expected_version；不允许通过数组位置识别记录。
- 请求未包含的现存子项视为待删除；空数组表示删除该 relationship 下全部子项。不得将“字段缺失”解释为空数组：字段缺失表示不修改该集合。
- 先锁父记录，再锁定该 relationship 下全部现存子记录并核验归属/版本；对父记录、每个保留/新增/删除子项分别执行显式 A3 action 与 record-scope/field usage 授权。
- 默认只使用 BusinessData 已发布关系删除策略；客户端不得覆盖 restrict/cascade。若策略拒绝，整个操作失败。
- 所有 create/update/delete 在同一 PostgreSQL transaction 中执行；任一失败全部回滚。审计与 Outbox 与业务写入同事务。
- 重复 ID、跨父 ID、未授权 ID、版本缺失/冲突、未知字段均拒绝；不得静默忽略输入。

**验收**：新增/更新/删除混合；空集合清空；字段缺失不变更；重复/跨父 ID；每子项 A3/record scope；stale version；第二项失败全回滚；幂等重放重新授权；Outbox/audit 原子性。

## 5. R2-DEC-04 — Business Action operation_sequence

**推荐决策**

采用显式、有序、非原子 Saga 序列，不把多个 Operation 伪装成一个数据库事务。

每个 step 必须有稳定 `step_id`、精确 `operation_id@version`、`input_mapping`、`target_mapping`、`expected_version_mapping` 和受限 output projection。Mapping 只允许：
- parent input 的 JSON Pointer；
- 已成功前序 step 的 projected output JSON Pointer；
- Schema 中显式声明的 literal。

禁止任意表达式、动态 SQL、网络/IO、引用后序步骤或未成功步骤。默认 target 继承 parent target；覆盖 target 必须显式配置，并在该 step 重新做 A3 + record-scope。expected_version 不得隐式复用 parent version。

**失败策略**：
- `fail`：fail-fast，停止后续 step，已成功步骤保持已提交状态，receipt 明确记录 partial success。
- `compensate`：仅允许每个可补偿 step 显式绑定精确版本 compensation Operation 与 input mapping；按成功步骤逆序补偿。补偿是新 Operation，重新授权、幂等、审计、Outbox；补偿失败状态为 `compensation_failed`，不得假装回滚。
- `reject`：只用于 sequence 尚未启动前的验证/受理拒绝，不用于已有步骤成功后的回滚描述。

Parent execution + step_id 派生稳定 child idempotency key；持久 step receipt 记录 Pending/Running/Succeeded/Failed/Compensated/CompensationFailed、输出投影摘要与错误码。发布期拒绝递归/循环/超预算。

**建议初始预算**：最多 16 steps；最大嵌套深度 1（禁止 sequence 嵌套）；每步输出投影最多 64 KiB；全序列最多 10 分钟（可由平台配置收紧，不可由请求放宽）。

**验收**：每步精确版本、mapping、授权、崩溃恢复、并发重投、部分成功、逆序补偿、补偿失败、receipt 审计、输出脱敏。

## 6. R2-DEC-05 — Workflow Task Input property authorization

**推荐决策**

Workflow InputSchema 属性分为两类，必须显式声明：
1. `workflow_only`：只供 Workflow 表达式/任务决策使用，不映射业务 Entity field；不得写入业务记录。
2. `entity_field`：必须显式绑定精确 `entity_id + field_id + entity_definition_version`，property name 仅是 JSON 输入名，不具备字段身份含义。

entity_field 输入在 Task Action acceptance 和 consumer 执行前均检查目标实体/记录的 A3 policy 与字段 usage。用途按字段 binding 显式指定，默认 `write`；不得以 read/compute 替代 write。Hidden/Masked/WriteOnly 规则按 A3 冻结策略执行；输入值不得写入审计明文。策略版本在 acceptance receipt 中记录；consumer 使用当前策略重新授权，策略收紧则拒绝执行并以稳定错误码终结/可重放。

Workflow-only 属性不调用 Entity field evaluator，但仍受 Task visibility、InputSchema、Workflow definition 权限及大小/类型限制。

**验收**：两种属性；字段版本不匹配；write allow/deny；Hidden/Masked/WriteOnly；受理后策略收紧；Outbox 重投；审计脱敏；跨应用/实体拒绝。

## 7. R2-DEC-06 — BusinessModule A3 resource/action registry

**推荐决策**

在 A3 新增 resource type `business_module`，规范 resource identity 为 `application_id + module_code`。注册 REM-BDM-015 动作：
`create, edit_draft, validate, publish, activate, read_draft, read_history, read_publication`。

- 不把这些动作粗略映射到 `application.admin`。
- `application.admin` 可作为默认授予上述动作的上位管理能力，但 A3 policy 必须能对单动作显式 deny；deny 优先。
- publish/activate 属高风险动作，必须独立审计；若平台支持审批/二次确认，应通过既有策略机制，不在客户端绕过。
- 所有端点必须在读取/写入资源前做 PDP；错误不得泄露模块存在性。
- 兼容旧 A3 registry：未知 resource/action 继续 deny；新资源启用需策略迁移，不自动给所有主体授权。

**验收**：每个动作 allow/deny；application admin 映射；显式 deny 优先；跨应用隔离；未知动作 deny；审计与缓存失效。

## 8. R2-DEC-07 — BusinessModule canonical content hash

**推荐决策**

由服务端计算并验证 `content_hash`。哈希 preimage 为 BusinessModuleDefinition 的 canonical JSON，排除：
`content_hash`、`draft_revision`、`created_at`、`updated_at`、服务端审计字段和传输 envelope 元数据。保留业务语义字段、数组顺序和精确版本引用。

Canonical JSON 采用 RFC 8785 JCS（JSON Canonicalization Scheme）；拒绝重复 object property、非有限数字和超出 JSON/JCS 范围的数值。哈希算法 SHA-256，格式 `sha256:<lowercase hex>`。服务端保存前重算；客户端提交值不匹配则 422。Compile Preview artifact hash 另行对 canonical preview artifact 计算，并绑定 content hash、compiler version、schema version 和所有 exact-reference receipts。

**验收**：跨语言固定 vectors；对象 key 顺序无关；数组顺序敏感；排除字段变更不改变 hash；业务字段变更改变 hash；篡改 hash 拒绝；重复属性拒绝。

## 9. R2-DEC-08 — Published / Activation / Runtime lifecycle

**推荐决策**

区分三个实体：
- Draft revision：可变、带乐观锁。
- Published snapshot：不可变、服务端生成 publication_id，固定 module content hash、Schema/compiler version、Entity/Query/Operation/Workflow/UI 精确引用快照及校验收据。
- Activation pointer：按 application + module_code 指向一个 publication_id；更新采用 expected_activation_revision 乐观并发，不修改 publication。

Runtime 只接收 activation pointer 返回的 publication_id，再解析该 publication 内精确版本引用；禁止 latest/Draft fallback。历史 publication 可读取但不能被修改；回滚是 activation pointer 指向旧 publication，不重写旧工件。发布与激活是不同动作，分别执行 A3 与审计。

**验收**：发布快照不可变；并发激活冲突；旧 publication 回滚；引用版本缺失拒绝；Draft 后续变化不影响 Runtime；A3 逐动作授权。

## 10. R2-DEC-09 — Query Definition exact-version binding

**推荐决策**

Query 引用统一为 `query_id + query_version`，仅解析不可变 Published Query Snapshot。Query snapshot 固定 Entity definition version、字段集合、filter/sort/page schema、compiler/runtime semantic version。禁止 query latest、Draft fallback 和私有 parameters fallback。

Query binding 参数必须由冻结 schema 声明并按类型验证；未声明参数拒绝。当前 Batch A 只开放已冻结的 list 查询子集；筛选/排序/聚合/导出等未批准能力不因本提案自动开放。

**验收**：精确版本可重放；版本不存在/草稿拒绝；Entity version 漂移拒绝；未知参数拒绝；分页参数边界；跨主体授权仍由 BQM/A3 执行。

## 11. R2-DEC-10 — display_rules

**推荐决策**

规则 target 仅允许 RenderPlan 内稳定 node_id 或 component_id；不允许 CSS selector、任意路径或运行时动态查找。Effect 封闭为：
`visible, enabled, required, readonly`。

多个规则作用于同一 target/property 时按明确优先级合并：
- 安全收紧优先：readonly=true、enabled=false、visible=false 不得被低优先级规则放宽；
- required=true 只在 visible=true 且 enabled=true 时生效；
- 冲突采用最严格结果；同级冲突产生 compile diagnostic 并 fail-closed；
- display rules 只影响 UI，不替代服务端授权/校验。

**验收**：target 不存在/重复；effect 未知；规则冲突；预览/生产一致；客户端篡改不影响服务端 PDP/Operation；隐藏字段不得被当作安全边界。

## 12. R2-DEC-11 — ConditionRef resolver

**推荐决策**

ConditionRef 必须包含稳定 condition_id 与精确 condition_version，并绑定所属 application/definition publication snapshot。Resolver 只从已发布不可变快照读取；不接受裸表达式、不解析 latest、不回退 Draft。求值上下文由服务端构造，包含当前主体/部门/目标记录的最小授权后上下文；客户端不能注入身份或策略版本。

resolver 返回三态 true/false/error；error、缺失、版本不匹配均 fail-closed。UI visible_when false 隐藏节点；Interaction condition false 返回 skipped；resolver error 返回稳定诊断且不执行 Operation。ConditionRef 是展示/交互条件，不是授权决策。

**验收**：精确版本；跨应用引用拒绝；false 不触发副作用；error 不泄露底层异常；预览/生产同一 resolver；A3 授权独立执行。

## 13. R2-DEC-12 — Detail/Form record locator and mapping

**推荐决策**

Detail/Form 记录定位必须显式声明 locator：
- route parameter、parent binding 或 selection context 三者之一；
- 每种来源必须有类型、必填性、来源 node/binding identity；
- locator 最终只生成 BQM 的显式参数，不得把任意 URL/query string 透传为 SQL/Query 参数。

Detail query 必须固定 query_id@version，且 Query parameter schema 显式声明 locator 参数。Form update 必须固定 Operation id@version，显式 input_mapping 和 target_record_id/version mapping；缺任一项不产出可执行 UiDefinition。Create form 不需要 record locator，但仍需精确 Operation input schema。

**验收**：缺参/畸形/多来源歧义拒绝；记录不存在/越权按统一错误处理；expected_version 传递；Operation A3 最终授权；不支持的 mapping fail-closed。

## 14. R2-DEC-13 — Binding snapshots and field permission projection

**推荐决策**

每个 Runtime binding 固定 query snapshot、entity snapshot、field snapshot 与 module publication ID。Runtime response 的字段权限状态由服务端 A3/BQM 投影，枚举限定为 `visible, masked, readonly, write_only, hidden`（若现行 A3 使用不同规范枚举，以 A3 权威合同为准并在批准时同步修订）。

- Hidden 不下发值；Masked 只下发 mask projection，禁止作为 compute/input 原值。
- Readonly 可读不可提交修改；WriteOnly 仅允许写入指定用途，不回显旧值。
- 前端状态只负责展示，服务端仍对每次 Query/Operation 重新授权。
- 缺失权限状态或快照版本不一致时拒绝 binding，不默认为 visible。

**验收**：每种权限状态；值不泄露；表单提交绕过 UI 仍被服务端拒绝；策略收紧后 refresh/replay；PC/Mobile 同一授权结果。

---

## 15. 批准后执行顺序

1. **安全/信任基础**：R2-DEC-06、07、08（A3 module actions、canonical hash、publication lifecycle）。
2. **执行语义**：R2-DEC-03、04、05（aggregate replace、sequence、Workflow input mapping）。
3. **计算字段**：R2-DEC-01、02（typed result、immutable definition snapshot）。
4. **UI 绑定**：R2-DEC-09 至 13（Query、display rules、ConditionRef、locator、permission projection）。

每项批准后，先更新权威协议与 vectors，再实现 Contracts/Schema/validator，再接生产调用链，最后补真实 PostgreSQL/HTTP/E2E 测试。禁止先写 Runtime 再倒推协议。

## 16. 不依赖批准、可立即继续的工作

以下工作不需要改变冻结协议，继续执行，不应被本提案拖住：

- child_update/child_delete 已有 Runtime 的静态调用链审计与具体缺陷修复；不重复实现。
- Workflow Start/Task Action 与 Business Action pinned-BEP 路径的源码核查、错误终态/重放/审计一致性修复。
- R2-1 Engine 内部类型、预算、Registry/vector 一致性；但不对外序列化 Money/Quantity Result。
- BusinessModule Draft、Schema、revision 并发、精确引用与 Compile Preview 元数据一致性。
- RenderPlan 唯一渲染链、已冻结 list/create-form 子集、事件授权宿主与绑定投影的内部缺陷修复。
- 所有受阻生产功能继续 fail-closed；R2-5 集中验证仍按负责人既定节奏后置。

## 17. 批准记录模板

| ID | 决定（APPROVE/REJECT/REVISE） | 批准人 | 日期 | 备注/修订版 |
|---|---|---|---|---|
| R2-DEC-01 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-02 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-03 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-04 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-05 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-06 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-07 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-08 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-09 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-10 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-11 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-12 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |
| R2-DEC-13 | APPROVED | 项目负责人 | 2027-01-02 | 本文件推荐方案 |

