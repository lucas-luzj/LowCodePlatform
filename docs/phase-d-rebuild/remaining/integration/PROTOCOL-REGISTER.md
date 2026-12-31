# 协议变更登记册（PROTOCOL-REGISTER）

- 基线：`remediation/remaining-r0` @ `20270ec`
- 汇总自：五个工作包的 `PROTOCOL-CHANGE-REQUEST.md`
- **全部状态：`PROPOSED`（提案，未批准、未冻结）**；按任务书 3.1/3.4，未经批准不得实施
- 统计：5 个工作包共 **54 个变更点**（REM-001 11 · REM-002 9 · REM-003 18 · REM-004 10 · REM-005 6）

## 1. REM-001 计算字段体系（申请 Agent：REM-001；提案族 PCR-CF）

| 编号 | 主题 | 类型 | 关联既有协议 | R1 必须 | 状态 |
|---|---|---|---|---|---|
| PCR-CF-01 | 计算字段定义契约 `ComputedFieldDefinition`（`computed` 元数据：mode/result_type/expression/dependencies/expression_version/schema_version/usages） | 新增 | Definition field schema | 是 | PROPOSED |
| PCR-CF-02 | 表达式 AST 版本化扩展（实体/关系路径、聚合引用限定、计算字段禁用请求上下文；保留 1.0.0 兼容） | 修改/新增 | operation-contract/1.0.0 expression | 是 | PROPOSED |
| PCR-CF-03 | 安全函数 Registry 契约（元数据/签名/类型/确定性/模式白名单/版本） | 新增 | Operation 规则函数 | 是 | PROPOSED |
| PCR-CF-04 | 依赖图/无环/预算契约（引用格式、发布期构建、环拒绝、深度/节点/扇出/成本上限） | 新增 | — | 是 | PROPOSED |
| PCR-CF-05 | `ComputationContext` / `ComputationResult` / `ComputationError` 与稳定错误码 | 新增 | Operation/Query 错误码 | 是 | PROPOSED |
| PCR-CF-06 | `RecalculationRequest` / `RecalculationStatus` 与重算并发/回滚/幂等/租约协议（stored，首版暂拒但冻结协议） | 新增 | — | 是（协议） | PROPOSED |
| PCR-CF-07 | 四种模式语义与首版范围（display 纳入；business 条件纳入；query/stored 首版 Schema 拒绝 + 稳定错误码） | 新增/修订 | D-ADR-003 | 是 | PROPOSED |
| PCR-CF-08 | 权限传播规则（依赖闭包 read∩compute、Hidden/WriteOnly/Masked、聚合行域先于计算、用途复核、失败语义、缓存隔离） | 修改 | PCR-001 / PCR-004 | 是 | PROPOSED |
| PCR-CF-09 | 历史版本与引擎语义版本（发布快照固化表达式/依赖图/引擎版本；旧定义不漂移） | 修改 | PCR-003 版本绑定 | 是 | PROPOSED |
| PCR-CF-10 | 修正 `IsDerived`/`QUERY_DERIVED_FIELD_UNSUPPORTED` 契约（已批准 display 字段放行；`AggregateFieldSql` 第二道防御） | 修改 | PCR-004 | 否（随 display 实现） | PROPOSED |
| PCR-CF-11 | `compute` 用途执行点与 BQM/Operation 调用契约（不得以 read 代替 compute） | 修改 | PCR-001 | 否（随 R2 实现） | PROPOSED |

## 2. REM-002 Operation 完整业务写入（申请 Agent：REM-002；提案 PCR-REM002-001）

| 编号 | 主题 | 类型 | 关联既有协议 | 优先级 | 状态 |
|---|---|---|---|---|---|
| PC-1 | `operation_kind` 扩展：子记录更新/删除/替换集合、关系 link/unlink、Business Action、Workflow 启动/任务动作 | 修改 | operation-contract/1.0.0 amendment（PCR-002 已提交） | P0 | PROPOSED |
| PC-2 | 聚合/子记录命令契约：`aggregate_mutations`（或等价）、子记录寻址/版本/集合替换语义、父子授权动作配置 | 新增 | — | P0 | PROPOSED |
| PC-3 | BDM 事务协作端口契约：引用校验、规范化、删除策略、关系写入、storage mapping 在 Operation 事务内 | 新增 | D0 PCR-003 | P0 | PROPOSED |
| PC-4 | Workflow 动作 Operation 化与异步受理契约：`workflow_start`/`workflow_task_action`、标准 Outbox 事件、幂等消费、启动失败恢复 | 新增 | D-ADR-004 | P0 | PROPOSED |
| PC-5 | Business Action 定义与执行契约（`business_action` / `action_binding`） | 新增 | — | P0 | PROPOSED |
| PC-6 | 关系写入 Operation 契约（many-to-many link/unlink） | 新增 | — | P1 | PROPOSED |
| PC-7 | 幂等/并发/错误码/审计/Outbox 契约统一 | 修改 | operation-contract/1.0.0 | P0 | PROPOSED |
| PC-8 | 定义版本与能力协商（`schema_version` / 能力声明 / 向后兼容读取） | 修改 | operation-contract/1.0.0 | P1 | PROPOSED |
| PC-9 | A3 授权模型扩展：关系级授权、可配置父/子动作、任务/动作目标授权、BEP read 授权 | 修改 | authorization-contract/1.0.0 | P0 | PROPOSED |

## 3. REM-003 BusinessModule 发布体系（申请 Agent：REM-003；提案 PCR-005 / REM-003-PROTOCOL）

| 编号 | 主题 | 类型 | 关联既有协议 | 优先级 | 状态 |
|---|---|---|---|---|---|
| PC-01 | `BusinessModuleDefinition` / `BusinessModuleVersion` Schema 与持久化契约 | 新增 | — | P0 | PROPOSED |
| PC-02 | 模块版本精确引用绑定模型（`version_reference`）与产物清单/聚合哈希 | 新增 | PCR-003 精确绑定 | P0 | PROPOSED |
| PC-03 | 模块发布状态机与 `publication_id` 幂等/预期修订协议 | 新增 | — | P0 | PROPOSED |
| PC-04 | 持久化发布 job/租约/代次/重试与收据查询协议 | 新增 | — | P0 | PROPOSED |
| PC-05 | 上游分阶段准备端口（不可见版本化工件 + 就绪校验） | 新增（上游） | Definition/Operation/BEP/Workflow/UI/Query/Permission/StorageMapping | P0 | PROPOSED |
| PC-06 | 共用激活事务/激活指针协议（CAS + 期望前序发布/代次） | 新增 | — | P0 | PROPOSED |
| PC-07 | 发布期 Storage Mapping 幂等准备端口（不依赖业务写流量） | 新增 | PCR-003 | P0 | PROPOSED |
| PC-08 | 运行时模块版本解析与精确绑定固定协议 | 新增 | PCR-003 | P0 | PROPOSED |
| PC-09 | 历史模块版本纯读与错误语义协议 | 新增/明确 | PCR-003 | P0 | PROPOSED |
| PC-10 | Query Definition 版本/发布/不可变契约（或模块内嵌不可变查询产物绑定） | 新增 | BQM | P1 | PROPOSED |
| PC-11 | UiDefinition 不可变版本/发布/精确读/服务端引用校验协议 | 修改 | C/UI（`ui_definition`） | P1 | PROPOSED |
| PC-12 | Permission Definition 版本/发布/不可变与模块绑定协议 | 新增 | A3 | P1 | PROPOSED |
| PC-13 | ComputedField 定义/依赖图/版本契约（首版范围外，需另行批准） | 新增 | Definition/Query | P2 | PROPOSED |
| PC-14 | 平台定义/操作/流程发布前统一校验与发布事务化（预期修订） | 修改 | Definition/Operation/Workflow/BEP | P1 | PROPOSED |
| PC-15 | 模块管理逐动作授权与审计协议 | 修改 | PCR-001 PlatformAdmin | P0 | PROPOSED |
| PC-16 | 缓存失效与事实来源协议（禁止内存唯一事实） | 新增 | — | P1 | PROPOSED |
| PC-17 | 模块错误码/HTTP 语义/发布收据响应 Schema | 新增 | — | P0 | PROPOSED |
| PC-18 | 新增迁移 011+（仅增量；不改 001–010） | 新增（DB） | migrations | P0 | PROPOSED |

## 4. REM-004 导出能力（申请 Agent：REM-004；提案族 PCR-EX）

| 编号 | 主题 | 类型 | 关联既有协议 | 状态 |
|---|---|---|---|---|
| PCR-EX-01 | 导出端点组：`POST .../exports`、`GET .../exports/{exportId}`、`POST .../cancel`、`POST .../download-token`、`GET .../download/{token}` | 新协议/OpenAPI | 新增 | PROPOSED |
| PCR-EX-02 | 导出请求 DTO：复用 BQM `QueryRequest` 子集 + `fields`/`format=csv`/`mode=sync|async`/`idempotency_key`；显式不可导出字段整单 403 | 契约 | BQM QueryRequest | PROPOSED |
| PCR-EX-03 | `export` 用途执行点：BQM 导出校验链消费 `FieldUsageExport`（根/关联/嵌套），叠加 `read` 与脱敏 | 契约+执行点 | PCR-001 / PCR-004 | PROPOSED |
| PCR-EX-04 | 导出 `Action` 语义：复用 `Action=read` + 字段 `export`，或独立 `Action=export`（待 A3 决策） | 契约（待裁决） | AuthorizationRequest | PROPOSED |
| PCR-EX-05 | 导出任务协议与状态机（queued→running→completed/failed/cancelled/expired；同步/异步边界；归属主体快照；取消/重试/租约/并发） | 新协议 + 数据模型 | 迁移 011+ | PROPOSED |
| PCR-EX-06 | 下载令牌协议（短期不透明令牌，绑定 export_id/file_id/principal/dept/时效，一次性/限次，私有访问） | 新协议 | — | PROPOSED |
| PCR-EX-07 | 导出审计事件（requested/completed/failed/cancelled/downloaded/token_issued/token_rejected；不含受限值与令牌明文） | 审计契约 | `auth.audit_event` | PROPOSED |
| PCR-EX-08 | 导出限额/配置（SyncMaxRows 2,000；MaxRows 50,000；MaxFileBytes 50MB；超时/TTL/并发；CSV 注入防护） | 契约+配置 | — | PROPOSED |
| PCR-EX-09 | to-many 主从明细导出：方案 A（导出编排层按子实体分批 BQM，推荐）或方案 B（BQM 扩展） | 协议（待选型） | BQM | PROPOSED |
| PCR-EX-10 | 计算字段导出依赖传播接口（与 REM-001 联动） | 契约（依赖 REM-001） | PCR-CF-08 | PROPOSED |

## 5. REM-005 UI Definition 适配与 C Runtime 集成（申请 Agent：REM-005；提案族 PCR-UI）

| 编号 | 主题 | 阻塞代码 | 主要责任 | 状态 |
|---|---|---|---|---|
| PCR-UI-01 | BusinessModule View Definition 契约与唯一 UiDefinition 适配器 | `BLOCKED: CONTRACT_UNDEFINED` | D1 + C | PROPOSED |
| PCR-UI-02 | 节点条件求值、表达式供给与 `display_rules` 执行 | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | C + D | PROPOSED |
| PCR-UI-03 | 组件扩展与业务语义组件（统一到 RenderPlan，消除数据视图双渲染路径） | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | C | PROPOSED |
| PCR-UI-04 | 数据绑定与动作运行时补齐（`readonly_resource`、context 参数、Operation 动作接线） | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | C | PROPOSED |
| PCR-UI-05 | 字段权限状态标准映射 | `BLOCKED: CONTRACT_UNDEFINED` | C + A3 | PROPOSED |
| PCR-UI-06 | 已发布 UI 工件、版本绑定与管理/运行面分离 | `BLOCKED: PROTOCOL_CHANGE_REQUIRED` / `SECURITY_BOUNDARY_UNCLEAR` | C + Definition/BDM + A3 | PROPOSED |

## 6. 与既有 D0 提案/已实施 PCR 的关系

| 既有项 | 状态 | 本登记册关联 |
|---|---|---|
| D0 `protocol-changes/PCR-001`（授权与查询） | 未批准提案 | 被 PCR-CF-08/11、PCR-EX-03/04、PC-9 扩展 |
| D0 `protocol-changes/PCR-002`（定义发布） | 未批准提案 | 由 REM-003 PC-01～18 细化 |
| D0 `protocol-changes/PCR-003`（Operation 聚合写入） | 未批准提案 | 由 REM-002 PCR-REM002-001（PC-1～9）扩展 |
| D0 `protocol-changes/PCR-004`（C 页面与类型目录） | 未批准提案 | 由 REM-005 PCR-UI-01～06 细化 |
| 整改任务书 PCR-001～004（已实施提交 db74484/96da79f/7bc1d4c/23aeaef） | 已实施，视为当前基线 | 被 PCR-CF-08/09/11、PCR-EX-03、PC-9、PCR-UI-05 等修改，**须经批准后方可变更** |

> 编号冲突提示：D0 的 `PCR-002`（定义发布）与整改任务书的 `PCR-002`（Operation 写入）编号互换；REM-003 建议自身提案记为 `PCR-005` / `REM-003-PROTOCOL`，最终编号由 D1 在 R1 统一。

---

## 7. 负责人裁决后的编号迁移与批次（DECISION-001）

> 以下为本登记册（R0 原编号）到 R1 统一编号的映射；R1 权威协议登记见 `../r1/R1-PROTOCOL-REGISTER.md`。**所有项状态仍为 `PROPOSED`（未批准、未冻结）**；Batch C 保留提案、暂不冻结完整实现协议。

| R0 原编号 | R1 统一编号 | 批次 | 裁决备注 |
|---|---|---|---|
| PCR-CF-01～05 | REM-CF-001～005 | A | 计算字段定义契约/AST/函数 Registry/依赖图/Computation 协议 |
| PCR-CF-06 | REM-CF-006 | C | stored 重算完整协议暂缓（仅冻结模式边界与拒绝语义） |
| PCR-CF-07 | REM-CF-007 | A | 四种模式语义与首版范围（display 批准、business 有条件、query/stored 拒绝） |
| PCR-CF-08 | REM-CF-008 | A | 权限传播规则（read 与 compute 区分） |
| PCR-CF-09 | REM-CF-009 | A | 历史版本与引擎语义版本 |
| PCR-CF-10 | REM-CF-010 | A | 随 display 计算的 BQM 集成一起冻结 |
| PCR-CF-11 | REM-CF-011 | A | compute 用途执行点 |
| PC-1～5 | REM-OP-001～005 | A | operation_kind 扩展/聚合子记录命令/BDM 事务协作端口/Workflow 动作 Operation 化/Business Action |
| PC-6 | REM-OP-006 | B | 关系写入 Operation 契约（many-to-many link/unlink） |
| PC-7 | REM-OP-007 | A | 幂等/并发/错误码/审计/Outbox 统一 |
| PC-8 | REM-OP-008 | B | 定义版本与能力协商 |
| PC-9 | REM-OP-009 | A | A3 授权模型扩展（关系级/父子动作/BEP read 授权） |
| PC-01～09 | REM-BDM-001～009 | A | 模块定义/精确绑定/发布状态机/job 收据/上游准备/激活/供给/运行时解析/历史纯读 |
| PC-10 | REM-BDM-010 | B | Query Definition 版本化（第一批上游版本化） |
| PC-11 | REM-BDM-011 | B | UiDefinition 版本化/发布工件（第一批上游版本化，与 BDM-010 并行） |
| PC-12 | REM-BDM-012 | B | Permission Definition 版本化（第二批；区分定义版本与运行时授权状态） |
| PC-13 | REM-BDM-013 | B（并入） | 纳入 REM-003 版本依赖模型，不再建立重复独立版本轴 |
| PC-14 | REM-BDM-014 | A | 发布前统一校验与事务化 |
| PC-15 | REM-BDM-015 | A | 模块管理逐动作授权与审计 |
| PC-16 | REM-BDM-016 | B | 缓存失效与事实来源协议 |
| PC-17 | REM-BDM-017 | A | 模块错误码/HTTP 语义/发布收据 Schema |
| PC-18 | REM-BDM-018 | A | 新增迁移 011+（仅增量） |
| PCR-EX-01～04 | REM-EX-001～004 | B | 同步 CSV 导出端点/DTO/export 用途执行点/Action 语义 |
| PCR-EX-05 | REM-EX-005 | C | 异步导出任务协议暂缓（先同步 CSV） |
| PCR-EX-06 | REM-EX-006 | C | 下载令牌协议暂缓 |
| PCR-EX-07～10 | REM-EX-007～010 | B | 导出审计/限额/to-many 方案 A/计算字段依赖传播接口 |
| PCR-UI-01～03 | REM-UI-001～003 | A | View Definition 契约与适配器/条件求值/统一 RenderPlan 路径 |
| PCR-UI-04 | REM-UI-004 | B | 数据绑定与 Operation Action 运行时补齐 |
| PCR-UI-05 | REM-UI-005 | B | 字段权限状态标准映射 |
| PCR-UI-06 | REM-UI-006 | A | 已发布 UI 工件/版本绑定/管理运行面分离 |

批次统计：Batch A 31 项、Batch B 15 项、Batch C 3 项（REM-CF-006、REM-EX-005、REM-EX-006），REM-BDM-013 并入版本依赖模型（计入 Batch B 关联项）。
