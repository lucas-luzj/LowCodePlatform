# DOC-D-REMAINING-DECISION-001 · Gate R0 八项架构裁决与 Gate R1 授权（权威记录）

- 版本：1.0
- 状态：**APPROVED_WITH_CONDITIONS**
- 关联任务书：DOC-D-REMAINING-001
- 关联调查提交：`e32671c`（R0 调查归档）
- 适用分支：`remediation/remaining-r0`
- 决策日期：2026-12-31
- 批准人：项目负责人

> 本批准仅代表**架构方向与工作范围获批**，不代表 54 项协议已冻结、不代表实现已批准、不代表 Phase D 已具备启动条件。
> 所有 Agent 必须以本文件为依据修订 ImplementationPlan 与协议草案。

## 1. 总体决策

- Gate R0：**PASSED**（维持通过）。
- 架构裁决：**APPROVED_WITH_CONDITIONS**（八项架构方向全部批准，范围受下述限制）。
- Gate R1：**PASSED_WITH_APPROVED_LIMITATIONS**（2027-01-01；负责人已批准 Batch A 34 项冻结清单）。
- Gate R2：**AUTHORIZED_TO_START（仅 Batch A）**；Gate R3：NOT_STARTED；Gate R4：**NOT_READY**（Phase D 尚未通过实现与独立 QA 门禁）。
- 54 项协议状态：Batch A 34 项 **FROZEN**；Batch B 17 项 **PROPOSED**；Batch C 3 项 **DEFERRED**。
- R0 调查分支保留，不得在其上直接开始实现。

## 2. 八项架构裁决

| 编号 | 事项 | 状态 | 核心决定 |
|---|---|---|---|
| DEC-01 | 共享表达式内核 | APPROVED | 建立独立共享内核 `Platform.Expressions.Contracts` + `Platform.Expressions.Engine`；复用并迁移 `Operation.Domain/Rules` 现有 AST/求值器/类型检查；Operation、Workflow/BEP、BQM、Definition 共用同一语义与函数 Registry。禁止 Operation.Domain 成为其他层公共依赖；禁止 D2/D3 各建引擎；禁止任意 JS/SQL/动态脚本。首版计算模式：display 批准；business 有条件批准（先完成 D7）；query 暂不支持；stored 暂不支持（完整重算协议本轮不冻结）。 |
| DEC-02 | Operation 与 Workflow 边界 | APPROVED | `Operation.Contracts` 定义 `IWorkflowActionPort`，Workflow 提供适配器实现，Operation Runtime 通过 DI 调用。Operation 负责统一受理、授权、幂等、审计、Outbox；Workflow 保留自身状态机/任务/节点/执行逻辑；**禁止复制 Workflow 引擎**。事务语义：Operation 受理事务与 Outbox 原子提交；Workflow Consumer 幂等消费；Workflow 自身状态独立事务；**不宣称跨 Runtime 自动原子事务**；以执行状态查询、重试与恢复保证可靠性。Workflow Task 的审批/驳回等业务入口也经 Operation 统一命令入口受理。 |
| DEC-03 | UI 双渲染路径 | APPROVED | 采用 RenderPlan 单一渲染路径：列表/表单/详情/关联数据视图全部通过 C 层正式组件或标准 RenderPlan 节点表达；`RuntimePageHost` 不再保留独立 `ListRenderer`/`FormRenderer`/`DetailView` 生产渲染分支。预览与生产共享 UiDefinition、Compiler、RenderPlan、Component Registry、条件求值、绑定解析、Action 解析；预览可用测试数据提供者但不得用第二套编译/渲染实现。条件求值失败必须 fail-closed；生产必须读已发布不可变 UI 工件，不得读管理草稿；`mock:true` 不得当作生产能力。 |
| DEC-04 | 导出方案 | APPROVED_WITH_CONDITIONS | 采用方案 A：导出编排层复用 BQM 组织受控查询，不建第二套查询引擎。首版先做**同步 CSV**；实施前必须解决 BQM `MaxResultRows=1000` 静默截断问题；同步 2,000 行上限必须以真实受控分页能力（分页顺序稳定、分页期间数据变化一致性）验证为前提。实施顺序：单实体同步 CSV → 受控分页 → 主从导出（方案 A，按子实体分批 BQM，父/子记录一致性策略）→ 异步导出/文件服务/下载令牌/任务状态机/过期清理（后续阶段，不必本轮一次建成）。导出需明确分页语义、最大行数/数据量、快照一致性、字段 export 授权、记录授权、CSV 注入防护、导出审计；A3 区分记录级 export 操作授权、字段级 export 用途授权与必要 read 授权。 |
| DEC-05 | 上游版本化范围与顺序 | APPROVED | Query Definition（不可变版本、精确引用，BQM）、UiDefinition（不可变版本、精确引用，C）、Permission Definition（不可变定义版本、精确绑定，A3）都必须有版本化语义，但不得建立三套相互独立的发布体系；BusinessModule 聚合以上版本形成发布快照。Permission 区分：① 权限定义（有版本）；② 运行时授权状态（用户/部门/角色实际授权与紧急撤销，由 A3 管理，不得因模块发布快照永久冻结；引入权限策略版本与授权状态修订号）。实施顺序：第一批 Query Definition 版本化 + UiDefinition 版本化（可并行）→ 第二批 Permission Definition 版本化 + A3 运行时授权修订机制 → 第三批 BusinessModule 发布聚合。上游版本引用未就绪前，BusinessModule 可创建草稿/验证/编译预览，**不得进入 Published**；发布必须引用确切版本，不得引用 `latest` 或动态当前草稿。 |
| DEC-06 | 旧写入口调用者清理 | APPROVED | 迁移所有旧写入口调用者（`e2e/scripts/seed.mjs`、`record-api-adapter.ts`、测试夹具及其他仓库内部调用者）到 Operation API。**删除 `Runtime:LegacyRecordWrites:Enabled`**，不得保留可重新启用旧写入的配置，任何环境不得保留旧接口直接写入能力；过渡期旧接口可保留但固定拒绝 `403 LEGACY_WRITE_DISABLED`（不贸然改变错误语义）。退出条件：全仓无有效旧写入调用；前端不再依赖旧写适配器；E2E 全部通过 Operation；测试夹具不再打开开关；CI 增加旧写入调用扫描；移除可重新启用配置与实现代码。 |
| DEC-07 | Operation/BEP 字段授权旁路 | **APPROVED_PRIORITY_P0** | Operation 与 BEP 分别修复自身字段授权旁路；A3 提供统一字段授权能力；禁止表达式与 BEP 节点直接读取未经授权的原始字段；计算依赖区分 `read` 与 `compute` 用途；覆盖 Hidden/WriteOnly/Masked 处理规则、计算依赖授权、错误信息泄漏、授权缓存隔离；系统级业务计算也必须有明确执行主体与授权目的，不得以内部调用为由跳过授权。**允许在 R1 正式冻结前建立独立 P0 安全修复分支实施**（独立 PR 与独立审查，不得直接修改 R0 调查分支）；范围严格限制为修复现有旁路、复用现有 A3、添加必要安全负向测试；**不新增计算字段功能、不改未批准的计算字段协议、不顺便重构其他 Operation/BEP 功能**。 |
| DEC-08 | 陈旧 BusinessModule DLL | APPROVED | 清理陈旧 BusinessModule DLL：检查 Git 跟踪、项目/测试引用与构建依赖；只删除受版本控制的陈旧产物及明确无效引用（不得简单删除整个 bin）；清理本地产物；检查 `.gitignore`；干净工作区完整构建；将检查加入基线检查脚本。 |

## 3. 协议冻结范围调整（三批次）

| 批次 | 范围 | 处理方式 |
|---|---|---|
| Batch A | P0 安全、统一写入、基础计算、模块发布、UI 统一 | 本轮优先冻结 |
| Batch B | 同步导出、Query/UI/Permission 版本绑定、完整绑定与交互能力 | 按依赖分阶段冻结 |
| Batch C | stored 重算、query 计算、异步导出、大规模文件下载基础设施、未批准的复杂关系聚合能力 | 保留为正式提案，**暂不冻结完整实现协议、不得标记已实现** |

四项明确调整：

1. `REM-CF-006`（原 PCR-CF-06，stored 重算完整协议）→ 暂缓（Batch C）。
2. `REM-CF-010`（原 PCR-CF-10，派生字段 BQM 集成修正）→ 随 display 计算的 BQM 集成一起冻结。
3. `REM-EX-005/006`（原 PCR-EX-05/06，异步任务与下载令牌协议）→ 暂缓（Batch C），先做同步 CSV。
4. `REM-BDM-013`（原 PC-13，计算字段与模块定义关系）→ 纳入 REM-003 版本依赖模型，不再建立重复的独立版本轴。

统一编号规则（旧 PCR 编号仅作历史关联）：

```text
REM-CF-001..011   （原 PCR-CF-01..11）
REM-OP-001..009   （原 PC-1..9）
REM-BDM-001..018  （原 PC-01..18）
REM-EX-001..010   （原 PCR-EX-01..10）
REM-UI-001..006   （原 PCR-UI-01..06）
```

## 4. Gate R1 授权范围

**允许**：统一协议编号；整理 54 项提案；修订协议草案；生成 JSON Schema；生成接口契约；生成错误码定义；生成正向与负向测试向量；生成契约测试；提交 ProtocolChangeRequest；组织协议评审。

**禁止**：实现业务功能；修改业务运行时；执行数据库迁移；修改已冻结的 PCR-001～004 实现；在未批准协议前增加生产接口；以 Mock 假装协议实现已完成。

D7 P0 安全修复与 D8 构建产物清理按各自独立分支/PR 管理。

## 5. R1 出口条件（全部满足方可 R1 通过）

1. 所有首版必需协议有唯一编号；
2. 所有协议有明确生产方与消费方；
3. 所有 Schema 通过正反向校验；
4. 所有接口有错误码；
5. 所有接口有授权规则；
6. 所有事务边界明确；
7. 所有幂等与并发语义明确；
8. 所有版本兼容规则明确；
9. 所有 P0 安全协议具备负向测试向量；
10. D0 完成跨工作包冲突审查；
11. 项目负责人批准首版冻结清单。

R1 通过后才能对已批准协议对应工作包启动 R2；D0 不得自行宣布 R2 已获批准。

## 6. 最终状态

| 项 | 状态 |
|---|---|
| Gate R0 | PASSED |
| 架构裁决 | APPROVED_WITH_CONDITIONS |
| Gate R1 | PASSED_WITH_APPROVED_LIMITATIONS（Batch A 已冻结）|
| Gate R2 | AUTHORIZED_TO_START（仅 Batch A）|
| Gate R3 | NOT_STARTED |
| Gate R4 | NOT_READY |

## 7. 执行顺序（建议）

1. D7 P0 安全修复（独立分支，优先）
2. D8 基线清理（独立分支）
3. D0 更新架构裁决记录（本文件纳入 R0 文档索引）
4. D1 启动 Gate R1（统一编号、整理协议、生成契约测试）
5. 项目负责人 R1 审核（批准首版冻结清单；Agent 不得自行进入 R2）

## 9. 项目负责人补充批准（2027-01-01）

- 批准来源：项目负责人明确回复“同意，继续”，批准 R1 登记册 Batch A 全部 34 项作为首版 V1 冻结接口，并允许在此基础上启动 Gate R2 实际开发。
- 批准范围：R1-PROTOCOL-REGISTER 批次 A 的 34 项当前内容，包括请求/响应、授权、错误码、事务、幂等/并发、兼容性及拒绝语义。冻结内容与原始 Schema URI 标识；不因冻结而原位修改 JSON Schema 约束或 `$id`。原 URI 中的 `-draft` 是已登记标识的一部分，后续语义升级须发布新版本 URI。
- 不包含：Batch B 17 项仍为 `PROPOSED`；Batch C 3 项仍为 `DEFERRED`。R2 不得提前实现导出、Query/UI/Permission 独立版本化、完整 UI 绑定/动作运行时、stored/query 计算、异步导出或下载令牌。
- 门禁结果：R1 第 11 项满足；R1 以 `PASSED_WITH_APPROVED_LIMITATIONS` 通过；R2 获准启动，但实施范围仅限 Batch A。R3/R4 仍未通过，Phase D 仍为 `NOT_READY`。
- 变更规则：冻结协议语义不得原位修改。后续变更须提交 Protocol Change Request，说明兼容方案、迁移、消费者影响及正负向测试，批准后以新版本演进。
- 执行任务书：[R2-IMPLEMENTATION-PLAN.md](r2/R2-IMPLEMENTATION-PLAN.md)。

## 8. 平台强制工程规则

**任何一个业务能力只能有一个权威语义实现；其他工程只能通过正式契约调用、组合或适配，不能复制其核心逻辑。**

| 能力 | 权威来源 | 其他层职责 |
|---|---|---|
| 授权 | A3 | 调用授权结果 |
| 业务数据查询 | BQM | 提供查询定义与参数 |
| 业务写入 | Operation | 提供操作定义与调用参数 |
| 流程执行 | Workflow | Operation 统一发起业务写入 |
| 计算表达式 | 共享表达式内核 | 各层提供执行上下文 |
| UI 编译与渲染 | C 层 | D 提供业务视图定义 |
| 模块定义与发布 | D 层 | 引用平台已定义版本 |
