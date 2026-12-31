# 协议变更日志（PROTOCOL-CHANGE-LOG）

- 基线：`remediation/remaining-r0` @ `20270ec`
- 来源：各工作包 `PROTOCOL-CHANGE-REQUEST.md`（Gate R0 提案）
- **批准状态：全部为 `PROPOSED / 未批准`**；未经 D1 汇总、D0 审核与项目负责人批准，不得实施（任务书 §3.4、§5）
- 字段说明：按任务书 §5 要求，每项含 变更编号、申请 Agent、变更原因、当前协议、建议协议、受影响工程、兼容性影响、数据迁移影响、安全影响、测试要求、批准状态

---

## 1. REM-001 计算字段体系（申请 Agent：REM-001）

| 编号 | 变更原因 | 当前协议 | 建议协议 | 受影响工程 | 兼容性影响 | 数据迁移影响 | 安全影响 | 测试要求 | 批准状态 |
|---|---|---|---|---|---|---|---|---|---|
| PCR-CF-01 | 无计算字段定义契约，`field.schema.json` 无 computed 元数据（GAP-CF-001） | field schema `type` 枚举无 computed；`extensions` 任意属性可被标记绕过 | 新增 `computed` 对象（mode/result_type/expression/dependencies/expression_version/schema_version/usages） | Definition/D1/D2/D4/D6 | 新增可选字段；旧字段定义不变 | 无（JSON 定义，无表变更） | 发布期可静态校验；非法定义拒绝 | Schema 正负向量、发布期拒绝非法/越界模式 | PROPOSED |
| PCR-CF-02 | 现有 AST 在 `Operation.Domain/Rules`，仅 Operation/BEP/Workflow 可用，缺字段/关系路径引用（GAP-CF-003） | operation-contract/1.0.0 expression（无版本化字段路径、无模式限定） | 版本化 AST 扩展：实体/关系路径、聚合引用限定、计算字段禁用请求上下文；保留 1.0.0 兼容 | Operation 内核、Workflow、BEP、BQM、Definition、D1 | 新增 AST 版本，旧表达式继续有效 | 无 | 禁止请求上下文引用防止越权读取 | 解析/类型检查/求值一致性与兼容向量 | PROPOSED |
| PCR-CF-03 | 函数硬编码在四处（RuleFunctions/RuleOperators/Schema 枚举/求值器），无签名与版本（GAP-CF-004） | 硬编码函数集合，无 Registry | 安全函数 Registry 契约（元数据/签名/类型/确定性/模式白名单/版本），为唯一来源 | 共享内核、D1、BQM、Definition | 新增契约；旧函数映射到 v1 | 无 | 白名单函数、禁止任意 JS/SQL | Registry 单测、未知函数拒绝、跨模式一致 | PROPOSED |
| PCR-CF-04 | 无依赖解析/依赖图/环检测/预算（GAP-CF-002） | 无 depends_on/依赖图；仅 BEP 节点图与查询关系路径环检测 | 依赖图契约：引用格式、发布期构建、环拒绝、深度/节点/扇出/成本上限、快照固化 | Definition/D2、D1、BQM、D6 | 新增校验，旧定义无依赖字段不受影响 | 无 | 防环/防爆炸/资源上限 | 环/自依赖/传递环/超限/缺失依赖拒绝向量 | PROPOSED |
| PCR-CF-05 | 无 Computation Context/Result/Error 模型（GAP-CF-011） | 仅 `RuleEvaluationContext`/`RuleValue`/`OperationException` | 新增 ComputationContext/Result/Error 与稳定错误码 | D1、A3、BQM、Operation、REM-004 | 新增类型；错误码为新增集合 | 无 | 错误不泄露受限值/位置 | 错误语义与脱敏断言 | PROPOSED |
| PCR-CF-06 | 无 stored 重算协议与并发一致性（GAP-CF-008/012） | 无重算请求/状态/租约；记录仅 JSONB | RecalculationRequest/Status、幂等键、租约、失败重试/回滚、回填进度协议（首版暂拒但冻结） | D1、D2、D3、迁移、D6 | 新增协议；首版不启用 | 需迁移 011+（仅当实现时） | 并发重算一致性、防重复副作用 | 状态机/幂等/并发/失败回滚/回填测试 | PROPOSED |
| PCR-CF-07 | 四种模式无真实语义，D-ADR-003 未冻结范围（GAP-CF-005～008） | 仅枚举/文档，无运行语义 | 模式语义与首版范围：display 纳入；business 条件纳入；query/stored 首版 Schema 拒绝 + 稳定错误码 | D1、Definition、BQM、Operation、D3 | 新增模式约束；首版范围外定义被拒绝 | 无 | 首版拒绝高风险模式，避免半成品 | 模式矩阵正向/负向测试 | PROPOSED |
| PCR-CF-08 | 依赖权限传播未实现，`compute` 无执行点（GAP-CF-009/010） | `FieldPolicyRule.usages` 含 compute 但无执行点；Query 只查 read/filter/sort/aggregate | 权限传播规则：依赖闭包 read∩compute、Hidden/WriteOnly/Masked、聚合行域先于计算、用途复核、失败语义、缓存隔离 | A3、BQM、Operation、REM-004 | 修改 PCR-001/PCR-004 语义：新增 compute 检查，旧策略 usages=null 兼容 | 无 | 防计算/聚合/排序/导出间接泄漏 | 依赖受限字段、Masked/Hidden/WriteOnly、聚合、导出向量 | PROPOSED |
| PCR-CF-09 | 表达式/引擎无语义版本，历史版本结果可能漂移（GAP-CF-013） | 发布快照仅定义/映射版本；引擎无版本 | 发布快照固化表达式/依赖图/expression_version/引擎版本；旧定义不漂移；stored 不改写历史 | Definition/D2、D3、D6 | 修改 PCR-003 版本绑定（新增快照字段） | 定义 JSON 新增字段，无表迁移 | 历史一致性与可追溯 | 旧定义在新引擎下的结果一致性测试 | PROPOSED |
| PCR-CF-10 | 基线对派生字段一律 422，未区分已批准 display 字段（GAP-CF-005） | `QUERY_DERIVED_FIELD_UNSUPPORTED` 一律拒绝 | 修正契约：未支持模式/未批准字段继续 422，已批准 display 放行；`AggregateFieldSql` 第二道防御 | BQM、D6 | 随 display 实现生效，旧行为不变 | 无 | 防止未授权派生字段放行 | 派生字段放行/拒绝双向量 | PROPOSED |
| PCR-CF-11 | `compute` 用途无执行入口（GAP-CF-009） | 常量存在，无调用 | `compute` 执行点与 BQM/Operation 调用契约（不得以 read 代替 compute） | A3、BQM、Operation、REM-004 | 修改 PCR-001；旧策略兼容 | 无 | 执行点必须校验依赖字段 compute | 真实 PG 正负向量 | PROPOSED |

## 2. REM-002 Operation 完整业务写入（申请 Agent：REM-002；提案 PCR-REM002-001）

| 编号 | 变更原因 | 当前协议 | 建议协议 | 受影响工程 | 兼容性影响 | 数据迁移影响 | 安全影响 | 测试要求 | 批准状态 |
|---|---|---|---|---|---|---|---|---|---|
| PC-1 | `operation_kind` 仅 update/create/delete，无子记录/关系/动作/流程动作（GAP-REM002-01/06/07/08/09） | operation-contract/1.0.0 amendment（PCR-002 已提交） | `operation_kind` 扩展：子记录更新/删除/替换集合、关系 link/unlink、Business Action、Workflow 启动/任务动作 | Operation、Definition、Platform.Api | 增量扩展可选枚举；旧定义不变 | 无（定义 JSON） | 新增动作类型需逐类授权 | 解析/执行/授权/幂等/审计/Outbox 向量 | PROPOSED |
| PC-2 | 子记录仅 create 的 `child_collections`，无寻址/版本/替换语义（GAP-REM002-01/05） | `child_collections`/`parent_binding` 仅创建；父子动作硬编码 update/create | 聚合/子记录命令契约：`aggregate_mutations`（或等价）、子记录寻址/版本/集合替换、父子授权动作可配置 | Operation、A3、Definition | 新增命令；旧 create 行为不变 | 无 | 父记录授权、子记录归属校验 | 主从更新/删除/替换/回滚/越权向量 | PROPOSED |
| PC-3 | Operation 直接 SQL 写 `business_record`，缺引用校验/删除策略/规范化，mapping 写入独立连接（GAP-REM002-02/03/12） | Operation 仅 `UpdateRecordAsync`/`InsertRecordAsync`/`SoftDeleteRecordAsync`；BusinessData 有 `ValidateReferencesAsync`/`ApplyDeletePoliciesAsync` | BDM 事务协作端口：引用校验、规范化、删除策略、关系写入、storage mapping 在 Operation 事务内 | Operation、BusinessData | 新增端口；旧路径保留 | 无 | 防止悬挂引用与绕过删除策略 | 引用/删除策略/mapping 事务一致性测试 | PROPOSED |
| PC-4 | Workflow 启动/任务动作直接写 `workflow.*`，无 Operation 幂等/审计/Outbox/PDP（GAP-REM002-08/09/13） | WorkflowEndpoints → WorkflowRuntime 直写 | Workflow 动作 Operation 化与异步受理：`workflow_start`/`workflow_task_action`、标准 Outbox 事件、幂等消费、启动失败恢复、唯一约束 | Operation、Workflow、A3、Definition | 新增动作类型；旧 Workflow 端点保留过渡 | 需唯一约束/幂等表迁移（011+） | 目标记录 PDP/记录级授权；不复制引擎 | 启动/认领/完成/拒绝/转交经 Operation、重试幂等、事务边界 | PROPOSED |
| PC-5 | 无 Business Action 协议，`effect` 仅 `set_field`（GAP-REM002-07） | `effect.type` 仅 set_field；BEP 为 DAG 非 Action | Business Action 定义与执行契约（`business_action` / `action_binding`） | Operation、BEP、Definition、D1/D3 | 新增定义类型 | 无 | 动作版本固定、授权/幂等/审计 | 动作定义校验/执行/权限/审计向量 | PROPOSED |
| PC-6 | many-to-many 关系写入旧端点禁用后无 Operation 替代（GAP-REM002-06） | `RuntimeRelationEndpoints` 默认 403；Operation 无 relation | 关系写入 Operation 契约（many-to-many link/unlink） | Operation、BusinessData、A3 | 新增 relation 动作 | 无 | 关系级授权 | link/unlink 正负/越权/审计 | PROPOSED |
| PC-7 | 幂等覆盖不一致，错误码/审计/Outbox 契约不统一（GAP-REM002-14） | 仅 `idempotency_policy.required=true` 或调用方带键生效；各入口错误码不统一 | 幂等/并发/错误码/审计/Outbox 契约统一（高风险动作强制 required） | Operation、Platform.Api、Workflow、BEP | 修改现有策略默认值需评估旧调用 | 无 | 防重复副作用/防重放 | 幂等键/并发/审计/Outbox 覆盖矩阵 | PROPOSED |
| PC-8 | 大扩展需版本化能力声明与向后兼容读取（GAP-REM002-01） | `operation-contract/1.0.0` + amendment | 定义版本与能力协商：`schema_version`/能力声明/向后兼容读取 | Operation、Definition、D1 | 新增可选能力声明 | 无 | 防止旧执行器误执行新语义 | 版本协商/兼容读取测试 | PROPOSED |
| PC-9 | 父/子动作硬编码、无关系级授权、BEP read 无 PDP（GAP-REM002-05/10） | 父子动作硬编码 `update`/`create`；BEP read 经 BusinessDataRuntime.GetAsync 无字段级 PDP | A3 授权模型扩展：关系级授权、可配置父/子动作、任务/动作目标授权、BEP read 授权 | A3、Operation、BEP、Workflow | 修改 authorization-contract/1.0.0；旧策略默认兼容需评估 | 无 | 修复 BEP/Operation 字段授权旁路 | 真实 PG 越权向量（字段/行/关系/动作） | PROPOSED |

## 3. REM-003 BusinessModule 发布体系（申请 Agent：REM-003；提案 PCR-005 / REM-003-PROTOCOL）

| 编号 | 变更原因 | 当前协议 | 建议协议 | 受影响工程 | 兼容性影响 | 数据迁移影响 | 安全影响 | 测试要求 | 批准状态 |
|---|---|---|---|---|---|---|---|---|---|
| PC-01 | 无 BusinessModuleDefinition/Version 实体与存储（GAP-01） | 无 | 新增模块定义/版本 Schema 与持久化契约 | D1/D2 | 新增 | 需迁移 011+ | 管理面权限 | Schema/持久化/版本不可变 | PROPOSED |
| PC-02 | 无模块版本快照与精确跨域版本绑定（GAP-02） | 平台定义逐类型版本，无聚合版本 | `version_reference` 精确引用 + 产物清单/聚合哈希 | D1/D2 + 上游 | 新增；复用 PCR-003 | 需表 | 防止版本漂移 | 绑定/哈希/不可变 | PROPOSED |
| PC-03 | 无模块发布状态机与幂等（GAP-07/14） | 各域 publish 各自为政，无 publication_id | 发布状态机 + `publication_id` 幂等/预期修订 | D2 + 上游发布端口 | 新增协议 | 需表 | 防重复发布/越权发布 | 状态机/幂等/并发 | PROPOSED |
| PC-04 | 无持久化 job/租约/代次/重试/收据（GAP-07） | 无 | 发布 job/租约/代次/重试与收据查询协议 | D2 + 上游 | 新增 | 需表 | 防多实例竞争/僵尸任务 | 租约/代次/恢复/多实例 | PROPOSED |
| PC-05 | 无分阶段准备端口（不可见版本化工件）（GAP-09） | 无 | 上游分阶段准备端口（不可见版本化工件 + 就绪校验） | Definition/Operation/BEP/Workflow/UI/Query/Permission/StorageMapping | 新增上游能力 | 需表 | 准备态不可见 | 不可见性/就绪校验 | PROPOSED |
| PC-06 | 无共用激活事务/激活指针（GAP-09/12） | 无 | 共用激活事务/激活指针（CAS + 期望前序发布/代次） | 上游 + D2 | 新增 | 需表 | 原子可见性 | 并发激活/回滚=新版本 | PROPOSED |
| PC-07 | 供给仅靠写路径首次触发（GAP-11） | `StorageMappingResolver.ResolveOrCompileAsync` 首次写触发 | 发布期 Storage Mapping 幂等准备端口（不依赖业务写流量） | BusinessData + D2 | 复用 PCR-003 供给点 | 无 | 发布即可用 | 幂等准备/并发单行 | PROPOSED |
| PC-08 | 运行时无按模块版本解析能力（GAP-15） | 缺省解析最新已发布 | 运行时模块版本解析与精确绑定固定协议 | D3 + BDM/BQM/Operation/BEP/Workflow/UI/A3 | 新增可选入口 | 无 | 运行会话固定版本 | 固定版本/历史纯读 | PROPOSED |
| PC-09 | 历史模块版本纯读语义未定义（GAP-15） | 无模块层历史读 | 历史模块版本纯读与错误语义协议 | D3 + 上游 | 新增 | 无 | 历史读无供给副作用 | 纯读/错误语义 | PROPOSED |
| PC-10 | Query 无定义存储/版本/发布（GAP-04） | 查询请求即席编译 | Query Definition 版本/发布/不可变契约（或模块内嵌不可变查询产物绑定） | Query/BQM | 新增 | 需表（若独立） | 查询版本固定 | 版本/不可变/绑定 | PROPOSED |
| PC-11 | UiDefinition 无版本历史/发布/不可变，预览为 Mock（GAP-05） | 管理端单行草稿 + `base_revision` | UiDefinition 不可变版本/发布/精确读/服务端引用校验协议 | C 层 / Platform.Infrastructure.Ui | 新增发布流程 | 需表 | 管理/运行面分离 | 发布/只读/历史/引用校验 | PROPOSED |
| PC-12 | Permission Definition 无版本/发布/不可变（GAP-06） | 单行 upsert | Permission Definition 版本/发布/不可变与模块绑定协议 | Authorization/A3 | 新增 | 需表 | 权限随模块版本固定 | 版本/不可变/绑定 | PROPOSED |
| PC-13 | ComputedField 定义/依赖图/版本契约（GAP-03） | 无 | 新增（首版范围外，需另行批准） | Definition/Query | 新增 | 需表（若 stored） | 依赖传播 | 与 REM-001 共用向量 | PROPOSED |
| PC-14 | 各域发布校验门槛不一致/非事务（GAP-10/13） | Definition/Operation/Workflow 发布不重校验 | 发布前统一校验与发布事务化（预期修订） | Definition/Operation/Workflow/BEP | 修改现有发布语义 | 无 | 防并发发布旧版本 | 并发发布/事务化 | PROPOSED |
| PC-15 | 管理授权未按动作细分（GAP-18） | PCR-001 统一 `PlatformAdmin` | 模块管理逐动作授权与审计协议 | A3/Platform.Api | 修改 PCR-001 策略模型 | 无 | 最小权限 | 逐动作正负向量 | PROPOSED |
| PC-16 | 无缓存失效契约（GAP-16） | 当前无缓存 | 缓存失效与事实来源协议（禁止内存唯一事实） | D2/D3 | 新增契约 | 无 | 防止陈旧授权/定义 | 失效/多实例一致 | PROPOSED |
| PC-17 | 无模块错误码/HTTP 语义/发布收据 Schema（GAP-07/14） | 无 | 模块错误码/HTTP 语义/发布收据响应 Schema | D1/D2/API | 新增 | 无 | 错误不泄露 | 契约测试 | PROPOSED |
| PC-18 | 无迁移（GAP-01～09） | 迁移 001–010 | 新增迁移 011+（仅增量；不改 001–010） | D2/上游 | 只增不改 | 新增表/列 | 迁移可重放 | 迁移幂等/重放 | PROPOSED |

## 4. REM-004 导出能力（申请 Agent：REM-004）

| 编号 | 变更原因 | 当前协议 | 建议协议 | 受影响工程 | 兼容性影响 | 数据迁移影响 | 安全影响 | 测试要求 | 批准状态 |
|---|---|---|---|---|---|---|---|---|---|
| PCR-EX-01 | 无导出端点/服务/协议（GAP-EX-002） | 无 `/export` 路由 | 导出端点组（创建/查询/取消/下载令牌/下载） | D1、D3/Platform.Api、D6 | 新端点，无旧客户端破坏 | 无 | 认证+业务主体校验（拒 bootstrap）；错误不含字段值 | OpenAPI/401/403/404/413/422/429/504/真实 PG | PROPOSED |
| PCR-EX-02 | 导出请求 DTO 未定义，隐式投影会静默裁剪（GAP-EX-014/009） | BQM `QueryRequest` 无导出字段/模式 | 导出 DTO：QueryRequest 子集 + `fields`/`format=csv`/`mode`/`idempotency_key`；显式不可导出字段整单 403 | D1、BQM、D3、REM-005 | 新增 DTO，不改查询契约 | 无 | 字段集合服务端确定；禁止先全查再过滤 | 单元+真实 PG：403 不生成文件/默认字段集/别名不绕过 | PROPOSED |
| PCR-EX-03 | `export` 用途无执行点（GAP-EX-001） | 仅常量；QueryValidator 不查 export | BQM 导出校验链消费 `FieldUsageExport`（根/关联/嵌套），叠加 read 与脱敏 | BQM、A3、D3 | `usages==null` 旧行为不变；仅导出端点新增检查 | 无 | 执行前 SQL 校验；失败 403 稳定码 | 单元/真实 PG：缺 export、Hidden/WriteOnly、Masked、关联、行范围 | PROPOSED |
| PCR-EX-04 | 导出 Action 语义未定（GAP-EX-001） | `AuthorizationRequest.Action` 仅字符串；查询固定 `read` | 复用 `Action=read`+字段 export，或独立 `Action=export`（待 A3 决策） | A3、BQM、D3 | 若新增 action，旧租户默认拒绝需说明 | 无 | 默认拒绝、显式 deny 优先 | A3 单元+真实 PG 正向/负向 | PROPOSED |
| PCR-EX-05 | 无导出任务协议与状态机/异步框架（GAP-EX-003/004/011） | 无任务表/Worker；仅模块专用 BackgroundService | 任务协议与状态机（queued→running→completed/failed/cancelled/expired；同步/异步边界；归属主体快照；取消/重试/租约/并发） | D3/Platform.Api、BQM、A3、D1；迁移 011 | 新协议；同步可先行 | 需迁移 011（异步） | 执行时重新鉴权、策略漂移 fail-closed | 真实 PG+Worker：状态机/取消/重试/并发/漂移 | PROPOSED |
| PCR-EX-06 | 无下载令牌与文件访问控制（GAP-EX-003） | 无文件/下载/令牌 | 短期不透明令牌（绑定 export_id/file_id/principal/dept/时效，一次性/限次，私有访问） | D3/Platform.Api、A3、D1 | 新协议；同步导出不涉及 | 需文件/令牌存储 | 过期/撤销/篡改/跨主体拒绝；不暴露路径 | 单元+真实 PG/文件：篡改/过期/跨主体/审计 | PROPOSED |
| PCR-EX-07 | 无导出审计事件（GAP-EX-008） | 仅 `http.request` 与写路径审计 | 导出事件（requested/completed/failed/cancelled/downloaded/token_issued/token_rejected；不含受限值与令牌明文） | A3（`IAuditTrail`/`auth.audit_event`）、D3、D6 | 复用现有 append-only 表 | 无（可选新增表需批准） | 拒绝/失败也记录但不泄露存在性 | 真实 PG 断言审计行内容 | PROPOSED |
| PCR-EX-08 | 无导出限额/配额/清理契约（GAP-EX-010） | 无导出限额；BQM MaxResultRows=1000 静默截断 | 限额配置（SyncMaxRows 2,000 / MaxRows 50,000 / MaxFileBytes 50MB / 超时 / TTL / 并发 / CSV 注入防护） | D1、D3/Platform.Api、BQM | 新配置默认值；不改查询限额 | 无 | 超限显式失败并清理；不静默截断 | 限额/超时/并发/清理测试 | PROPOSED |
| PCR-EX-09 | to-many 主从无法单次 BQM 返回（GAP-EX-006） | BQM 禁止 to-many `project`（422 FANOUT） | 方案 A：导出编排层按子实体分批 BQM（推荐）；方案 B：BQM 扩展导出专用 to-many 模式 | BQM、D3、D1、REM-005 | 方案 A 不改查询契约；B 需版本兼容 | 无 | 子实体 A3/字段 export/行范围同样校验 | 真实 PG：分批边界/子实体越权/限额 | PROPOSED（待选型） |
| PCR-EX-10 | 计算字段导出依赖传播接口（GAP-EX-007） | 派生字段 422 拒绝，无依赖图 | 导出消费 REM-001 依赖图与权限判定（自身 export∩read ∩ 依赖闭包 read∩compute，脱敏取最严） | REM-001、REM-004、A3 | 基线行为不变；REM-001 落地后接入 | 无 | 依赖受限 → 派生字段不可导出 | REM-001 向量在导出端点复跑 | PROPOSED |

## 5. REM-005 UI Definition 适配与 C Runtime 集成（申请 Agent：REM-005）

| 编号 | 变更原因 | 当前协议 | 建议协议 | 受影响工程 | 兼容性影响 | 数据迁移影响 | 安全影响 | 测试要求 | 批准状态 |
|---|---|---|---|---|---|---|---|---|---|
| PCR-UI-01 | 无强类型 View Model 与 View→UiDefinition 映射契约（GAP-UI-01） | 视图靠 `data_source.parameters` 私有 JSON 约定 | BusinessModule View Definition 契约与唯一适配器；禁止私有 JSON 作为长期通道 | D1 + C + D5 | 新增契约；旧参数约定作过渡兼容 | 无 | D5 不得自造映射 | 契约/映射一致性/负向向量 | PROPOSED |
| PCR-UI-02 | 节点 `visible_when` 运行时未求值，`display_rules` 无消费者，`conditionResolver` 未注入（GAP-UI-03/04/13） | 声明存在，执行缺失 | 节点条件求值、表达式供给与 `display_rules` 执行协议 | C + D | 新增执行语义 | 无 | 条件不得作为权限替代 | 条件求值/交互条件/权限兜底测试 | PROPOSED |
| PCR-UI-03 | 数据视图走 `ListRenderer`/`FormRenderer`/`DetailView`，与 `RenderPlanRenderer` 双路径（GAP-UI-02/08/09） | `RuntimePageHost.vue:1026-1138` 双分支 | 业务语义组件与统一 RenderPlan 路径（C2 能力组件化），消除双渲染路径 | C | 统一到 RenderPlan，旧路径下线需迁移 | 无 | 渲染路径统一，权限状态一致 | 预览/生产 RenderPlan 一致 + PC/Mobile E2E | PROPOSED |
| PCR-UI-04 | 绑定与动作运行时补齐（`readonly_resource` 未加载、context 参数未解析、动作确认/结果处理未接线）（GAP-UI-06/12） | 绑定仅投影 `data.data_list`；动作接线不完整 | 数据绑定与动作运行时补齐（Operation 动作接线、确认、结果处理） | C | 新增能力，旧绑定兼容 | 无 | 动作必须服务端 Operation 授权 | 绑定解析/动作执行/失败处理测试 | PROPOSED |
| PCR-UI-05 | 字段权限状态无一等契约（GAP-UI-05/17） | `permission_requirements` 仅声明，RenderPlan 组件路径不消费 | 字段权限状态标准映射（A3 决策 → UiDefinition/RenderPlan 状态） | C + A3 | 新增状态通道；旧页面默认兼容 | 无 | 前端隐藏不作安全门，服务端 A3 兜底 | 权限状态映射/隐藏只读/服务端拒绝向量 | PROPOSED |
| PCR-UI-06 | 生产宿主读管理端草稿，无已发布 UI 工件/版本绑定，preview 为 Mock（GAP-UI-10/11/14） | 管理端单行 `ui_definition` + `base_revision`；`CompilePreview` mock:true | 已发布 UI 工件、版本绑定（UiDefinition/Registry/Operation/BQM/View Model）、管理/运行面分离 | C + Definition/BDM + A3 | 新增发布流程；管理端 API 保持 | 需迁移（发布工件表） | 普通用户不得读草稿；历史版本不漂移 | 发布/只读/历史/权限/预览真实编译 | PROPOSED |

## 6. 汇总

| 工作包 | 变更点数 | 其中 R1 必须/高优先 | 批准状态 |
|---|---|---|---|
| REM-001 计算字段 | 11 | 9（PCR-CF-01～09） | 全部 PROPOSED |
| REM-002 Operation | 9 | 7（PC-1～5、7、9；PC-6/8 次优先） | 全部 PROPOSED |
| REM-003 发布体系 | 18 | 13（PC-01～09、14、15、17、18） | 全部 PROPOSED |
| REM-004 导出 | 10 | 全部 | 全部 PROPOSED |
| REM-005 UI 适配 | 6 | 全部 | 全部 PROPOSED |
| **合计** | **54** | — | **0 已批准 / 54 未批准** |

---

## 7. 负责人裁决与编号迁移（2026-12-31）

负责人裁决 `DOC-D-REMAINING-DECISION-001` 后：本日志 54 项仍全部为 `PROPOSED`；统一编号映射与 Batch A/B/C 划分见 `PROTOCOL-REGISTER.md` §7 与 `../DECISION-001.md`。R1 阶段将按新编号（`REM-CF/OP/BDM/EX/UI-xxx`）重新登记并冻结 Batch A 首版协议；R2 未获批准。

---

## 8. D6-S1B 协议变更提案（DEC-D6-04，2026-12-31）

> 依据负责人裁决 `DEC-D6-01～04`：以下三项登记为 **PROPOSED**；不修改 R1 已冻结的 Batch A 34 项（`../r1/R1-PROTOCOL-REGISTER.md` 保持原状）。D6-S1B-1 已实现其中发布门禁的过渡切片，**不宣称 REM-UI-006 完成**；随后 `D6-CR-03` 已按 `A3-RESOURCE-AUTH-SPEC-001` 第一阶段完成落地与真实 E2E 验证（详见 `../../remediation/A3-PHASE1-ACCEPTANCE-REPORT.md`）。

| 编号（提案） | 关联 | 变更点 | 当前状态 | 说明 |
|---|---|---|---|---|
| D6-CR-01 | REM-UI-006（部分） | 运行时 UI 定义读取接口 `GET /api/v1/runtime/applications/{applicationCode}/ui-definitions/{pageId}`：仅已认证业务主体（拒绝 bootstrap Admin key）+ A3 资源授权（`application.access` → `page.read`）+ 仅返回 `status='published'` 的定义；应用未授权 403 `APPLICATION_ACCESS_DENIED`，页面未授权 403 `PAGE_ACCESS_DENIED`，授权不可用 503 `AUTH_SERVICE_UNAVAILABLE`；不存在/草稿/未发布统一 404 `UI_DEFINITION_NOT_PUBLISHED`；检查顺序为 认证 → 拒绝 bootstrap → 校验标识 → 解析应用 → `application.access` → `page.read` → 读取已发布定义（按 `application_id` 限定） | **IMPLEMENTED（待合并评审）** | 端点与 A3 资源授权均已接入并完成真实 PG 与 Playwright E2E 验证；不可变发布工件仍属 REM-UI-006 |
| D6-CR-02 | REM-UI-006 / REM-BDM-011（部分） | UI 定义发布/读取状态语义：新建恒 `draft`；`PUT` 保存更新原子置 `draft`（编辑已发布定义即失效，无历史版本回退）；管理端 `POST .../ui-definitions/{pageId}/publish`（仅 PlatformAdmin + A3 `application.access` + `page.publish`，body `{ expected_revision }`，发布前重新执行完整定义验证，失败 422 `UI_DEFINITION_INVALID`，修订不匹配 409 `UI_REVISION_CONFLICT`，缺失 404 `UI_DEFINITION_NOT_FOUND`，同修订重复发布幂等）；新错误码 `UI_DEFINITION_NOT_PUBLISHED`；**过渡门禁，不是不可变发布工件**（无版本历史/精确版本绑定/防漂移） | **PROPOSED（过渡切片已实施）** | D6-S1B-1 已实现过渡发布门禁；A3 第一阶段已补齐管理端 `PUT`/`publish` 资源授权门禁（无 bootstrap Admin 绕过）；完整不可变发布工件与版本绑定仍属 REM-UI-006/REM-BDM-011 后续工作 |
| D6-CR-03 | REM-BDM-012 / REM-UI-006（A3） | 统一资源授权模型（`A3-RESOURCE-AUTH-SPEC-001`）：覆盖 `application`（`discover`/`access`/`admin`）与 `page`（`read`/`interact`/`design`/`publish`）、仅 `subject_type=role`、部门作用域 `global`/`exact_department`、默认拒绝、Deny Overrides、区分大小写精确匹配、禁通配符、PostgreSQL 策略持久化（迁移 011）+ 强制 `expected_revision` 与原子审计、JSON Schema + 契约测试、§15.1 标准审计事件与高风险 fail-closed、§16.1 标准 ReasonCode、Revision 验证缓存及高风险动作绕过、管理端与运行时 API；不得由实体策略隐式推导资源权限 | **IMPLEMENTED（A3-R1～R4 完成，待合并评审）** | 已按 `A3-RESOURCE-AUTH-SPEC-001` 全文 §0–§22 完整落地，旧占位类 `FailClosedApplicationAccessEvaluator` 已删除，401 错误码已统一为 `AUTH_UNAUTHORIZED`；详见 `../../remediation/A3-PHASE1-ACCEPTANCE-REPORT.md` |
