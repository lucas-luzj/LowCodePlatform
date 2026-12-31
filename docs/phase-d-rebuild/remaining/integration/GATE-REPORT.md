# Gate R0 审核报告（DOC-D-REMAINING-001）

- 审核日期：2026-12-31
- 基线：`remediation/remaining-r0` @ `20270ec`（`main@5c98772` + PCR-001～004 + D0 文档整改）
- 审核人：主控 D0 Agent（协调与架构审核）
- 范围：五个工作包 Gate R0 调查报告与 `IMPLEMENTATION-PLAN.md` 的完整性、证据真实性、架构冲突与协议缺口审查
- **审核结论：Gate R0 通过（调查完整、证据可核）；Gate R1（协议冻结）、R2（实现）、R3（独立 QA）、R4（Phase D 启动批准）均未通过。Phase D 就绪结论：`NOT_READY`。**

---

## 1. Gate 状态

| Gate | 要求 | 状态 | 说明 |
|---|---|---|---|
| R0 调查 | 五个工作包提交 6 件套调查/计划文档 | **PASSED** | 30 份文档，五包均 `PLAN_SUBMITTED` |
| R1 协议冻结 | 54 个变更点经 D1 汇总、D0 审核、负责人批准并冻结 | **NOT_STARTED** | 全部 `PROPOSED`；待负责人裁决 8 项问题后启动 |
| R2 实现 | 代码 + 真实 PG 集成测试 + 安全负向 + 构建 | **NOT_STARTED** | 任务书要求 R0 阶段禁止编码，本轮未改任何业务代码 |
| R3 独立 QA | D6 独立验证 | **NOT_STARTED** | 待 R2 |
| R4 启动批准 | 负责人确认 R0～R3 通过、无 P0/P1、D1 计划已批 | **NOT_STARTED** | 未满足 |

## 2. 已完成事项

1. **五个工作包只读调查完成**（未改业务代码/Schema/迁移/测试/协议）：
   - REM-001 计算字段：`docs/phase-d-rebuild/remaining/REM-001-computation/`（18 缺口，11 变更点）
   - REM-002 Operation 写入：`.../REM-002-operation/`（15 缺口，9 变更点，含完整写入路径图）
   - REM-003 模块发布：`.../REM-003-publication/`（18 缺口，18 变更点，含对象关系图/版本依赖图/发布状态机）
   - REM-004 导出：`.../REM-004-export/`（14 缺口，10 变更点）
   - REM-005 UI 适配：`.../REM-005-ui-adapter/`（17 缺口，6 变更点）
2. **主控复核关键结论**（抽查证据，见 §3）。
3. **集成文档**：`DEPENDENCY-MAP.md`（权威源表、接口面矩阵、冲突 A–E 审查）、`PROTOCOL-REGISTER.md`（54 项登记）、`PROTOCOL-CHANGE-LOG.md`（逐项字段完整）、`FINAL-READINESS-REPORT.md`。
4. **冲突审查结论**：A（计算字段）与 E（UI）存在需裁定的现状/归属问题；B（Operation/Workflow）方案未复制引擎但端口归属待定；C（模块发布）与 D（导出）无第二体系提案。

## 3. 证据抽查（主控复核）

| 结论 | 证据 | 复核 |
|---|---|---|
| 无 `BusinessModule` 源码；但存在陈旧构建产物 | `src/backend/Platform.Api/bin/Debug/net10.0/BusinessModule.*.dll`；`src/backend` 无 `BusinessModule` `.cs` | 已复核 |
| 管理 API 已统一 `PlatformAdmin`、旧写入口默认 403 | `PlatformAdminPolicy.cs`、`LegacyWritePolicy.cs`、`Program.cs` | 已复核（PCR-001/002 提交） |
| 旧写入口仍有调用者 | `e2e/scripts/seed.mjs:386/408` 调用 `.../records`；前端 `record-api-adapter.ts`；测试夹具开启 `Runtime:LegacyRecordWrites:Enabled` | 已复核 grep |
| `export` 用途无消费点 | `AuthorizationContractConstants.cs` 仅常量；全仓 grep 无执行点 | 已复核 |
| BQM 结果集 1000 行截断 | `PostgresQueryExecutor.cs:100-105,232-237`（`MaxResultRows`） | 已复核 |
| UI 双渲染路径 | `RuntimePageHost.vue:1026-1138` 分支渲染 `ListRenderer`/`FormRenderer`/`DetailView`；`PreviewPanel.vue:305` 只渲染 `RenderPlanRenderer` | 已复核 |
| Operation 删除未执行删除策略/引用校验 | `OperationRuntime.cs:1285-1549` 仅锁+软删；对比 `BusinessDataRuntime.cs:273-300,506-679,786` | 子 Agent 证据，主控抽查确认范围 |
| Operation/BEP 字段授权旁路 | `OperationRuntime.cs:650-665` 直接读 `snapshot.Data`；`BepRuntime.cs:793,1748-1772` 经 `BusinessDataRuntime.GetAsync` 无字段级 PDP | 子 Agent 证据，待 R1 复核修复方案 |
| 发布/供给能力 | PCR-003 的 `GetLatestPublishedAsync`/`GetPublishedAsync`/`ResolveExistingAsync` 已落地；无模块级发布 | 已复核（PCR-003 提交） |

## 4. 未完成事项

- Gate R1：54 个协议变更点未冻结；未统一编号（D0 提案 PCR-002/003 与整改任务书 PCR-002/003 互换；REM-003 建议 PCR-005）；未产出契约测试与正负向量。
- 所有实现（R2）未开始；无代码/测试/迁移变更。
- D1 ImplementationPlan 未启动（R4 前置）。
- 独立 QA（D6）未介入。

## 5. 主要风险（按严重度）

| 编号 | 风险 | 证据/缺口 | 级别 | 责任 |
|---|---|---|---|---|
| R-01 | **Operation/BEP 表达式字段授权旁路**：业务规则/计算可直接读取 Hidden/WriteOnly/Masked 原值并写入可见字段，形成间接泄漏；`compute` 用途无执行点 | GAP-CF-014/015/009；`OperationRuntime.cs:650-665`、`BepRuntime.cs:793` | P0（安全） | Operation/BEP + A3 |
| R-02 | **Operation Delete/Create 绕过 BusinessData 删除策略与引用校验**：可产生悬挂引用/未级联/非法引用 | GAP-REM002-02/03；`OperationRuntime.cs:1285-1549` vs `BusinessDataRuntime.cs:506-679,786` | P1（一致性） | Operation + BusinessData |
| R-03 | **Workflow/BEP 写入绕过 Operation**：无统一授权/幂等/审计/Outbox；Workflow/BEP store 锁事务未覆盖实际写入 | GAP-REM002-08/09/10/13 | P1 | Workflow/BEP + Operation |
| R-04 | **UI 双渲染路径 + 生产宿主读管理草稿 + 预览 Mock**：预览/生产一致性只覆盖 RenderPlan 路径 | GAP-UI-02/10/11/14；`RuntimePageHost.vue:1026-1138`、`UiDefinitionStore.cs:218-245` | P1 | C 层 |
| R-05 | **导出无安全门禁与基础设施**：`export` 无执行点；1000 行静默截断不可用；无文件/任务/令牌/审计 | GAP-EX-001～005/008/010 | P1 | BQM/A3 + 平台 |
| R-06 | **旧写入口调用者未清理**：e2e/前端/测试夹具仍调用旧 CRUD 或依赖迁移开关 | GAP-REM002-11；`e2e/scripts/seed.mjs:386/408` | P1（CI/E2E 风险） | Platform.Api + 前端 + e2e |
| R-07 | **共享表达式内核归属未定**：若裁决不当，D2/D3 可能各自实现 AST/求值器/函数表 | GAP-CF-003；REM-001 冲突提示 | P1（架构） | 负责人 + D1 |
| R-08 | **陈旧 `BusinessModule.*.dll`** 易被误判为基线能力 | `src/backend/Platform.Api/bin/Debug/net10.0/` | P2 | D1 前清理 |
| R-09 | 计算字段/导出/UI 上游版本化缺失，模块发布保持不可发布 | GAP-01～06、PC-10/11/12、PCR-UI-06 | P1（范围） | 负责人 + 上游 |

## 6. 阻塞项

| 工作包 | 阻塞代码 | 说明 |
|---|---|---|
| REM-001 | `BLOCKED: CONTRACT_UNDEFINED`；`BLOCKED: SECURITY_BOUNDARY_UNCLEAR`；`BLOCKED: DEPENDENCY_UNAVAILABLE` | 计算字段 Schema/AST/Registry/依赖图/重算协议未定义；Operation/BEP 字段授权旁路；共享内核归属未裁决 |
| REM-002 | `BLOCKED: CONTRACT_UNDEFINED`；`BLOCKED: PROTOCOL_CHANGE_REQUIRED`；`BLOCKED: SECURITY_BOUNDARY_UNCLEAR` | 子记录命令/Business Action/关系写入/BEP 动作未定义；Workflow 动作 Operation 化需协议变更；关系级/动作级授权 |
| REM-003 | `BLOCKED: CONTRACT_UNDEFINED`；`BLOCKED: SECURITY_BOUNDARY_UNCLEAR` | 模块 Schema/版本绑定/发布状态机/上游版本化未定义；管理逐动作授权 |
| REM-004 | `BLOCKED: CONTRACT_UNDEFINED`；`BLOCKED: DEPENDENCY_UNAVAILABLE` | 导出端点/任务/令牌/`export` 执行点未定义；文件存储、任务框架、迁移 011+ 缺失；to-many 方案未选型 |
| REM-005 | `BLOCKED: CONTRACT_UNDEFINED`；`BLOCKED: PROTOCOL_CHANGE_REQUIRED`；`BLOCKED: SECURITY_BOUNDARY_UNCLEAR` | View Model→UiDefinition 契约、字段权限状态通道；条件求值/多视图/数据视图统一/绑定/已发布 UI 工件；管理/运行面授权边界 |

## 7. 需要项目负责人裁决的问题

| 编号 | 问题 | 选项/建议 | 影响工作包 |
|---|---|---|---|
| D1 | **共享表达式内核归属** | 建议：提升现有 `Operation.Domain/Rules` 为版本化共享内核（或独立 Contracts+Engine 工程），Query/Definition 仅引用不复制；禁止 D2/D3 各建一套 | REM-001（阻塞 R1） |
| D2 | **Operation ↔ Workflow 边界与端口归属** | 建议：Operation 定义 `IWorkflowActionPort`，Workflow 实现；持久受理+幂等消费，不声称同事务；同时要求修复 Workflow/BEP store 事务覆盖 | REM-002（阻塞 R1） |
| D3 | **UI 双渲染路径裁定** | 建议：采用 REM-005 方案 A——数据视图能力组件化并统一到 RenderPlan；下线 `ListRenderer/FormRenderer/DetailView` 旁路；批准 PCR-UI-02/03 | REM-005（阻塞 R1） |
| D4 | **导出 to-many 方案与交付节奏** | 建议：方案 A（导出编排层按子实体分批 BQM，不改查询契约）；先同步 CSV（≤2,000 行），异步依赖文件/任务框架另行批准 | REM-004 |
| D5 | **上游版本化范围与顺序** | 建议：优先 UiDefinition 发布工件（PCR-UI-06/PC-11）与 Query Definition（PC-10），Permission（PC-12）随后；未批准前模块发布保持不可发布 | REM-003 / REM-005 |
| D6 | **旧写入口调用者清理** | 建议：e2e/前端/测试夹具改用 Operation 入口；设定开关移除版本与时间表；保留默认 403 | REM-002 |
| D7 | **BEP/Operation 字段授权旁路修复归属** | 建议：与 PCR-CF-08 / PC-9 一并批准，Operation 与 BEP 各自修复、A3 提供执行点；在修复前禁止开放 business 计算 | REM-001 / REM-002 |
| D8 | **陈旧构建产物清理与基线检查** | 建议：D1 前删除 `src/backend/Platform.Api/bin/**/BusinessModule.*` 并加入基线干净性检查 | REM-005 |

## 8. 下一步执行范围（R1 建议）

1. **D1 统一编号与汇总**：把 54 个变更点与 D0 既有 `protocol-changes/PCR-001～004` 合并编号；输出统一 `PROTOCOL-CHANGE-LOG`（已在本目录提供草案）。
2. **分批冻结**：
   - Batch A（P0 安全与写入）：PCR-CF-01～09、PCR-REM002-001（PC-1～5、7、9）、REM-003 PC-01～09/14/15/17/18、PCR-UI-01/02/03/05/06、PCR-EX-01～08；
   - Batch B（P1/P2）：PCR-CF-10/11、PC-6/8、REM-003 PC-10～13/16、PCR-EX-09/10、PCR-UI-04。
3. **R1 出口条件**：每个冻结协议具备 Schema/类型、接口、错误码、授权要求、事务边界、幂等并发规则、版本兼容、正负测试向量与契约测试；经 D0 审核与负责人批准。
4. **R1 期间禁止编码**（任务书 3.4）；R2 仅在对应协议冻结且 ImplementationPlan 批准后开始。

## 9. 工作包状态矩阵

| 工作包 | 调查 | 计划 | 协议 | 实现 | 阻塞 |
|---|---|---|---|---|---|
| REM-001 | `INVESTIGATING` → 完成 | `PLAN_SUBMITTED` | `PROPOSED` | `NOT_STARTED` | `CONTRACT_UNDEFINED` / `SECURITY_BOUNDARY_UNCLEAR` / `DEPENDENCY_UNAVAILABLE` |
| REM-002 | 完成 | `PLAN_SUBMITTED` | `PROPOSED` | `NOT_STARTED` | `CONTRACT_UNDEFINED` / `PROTOCOL_CHANGE_REQUIRED` / `SECURITY_BOUNDARY_UNCLEAR` |
| REM-003 | 完成 | `PLAN_SUBMITTED` | `PROPOSED` | `NOT_STARTED` | `CONTRACT_UNDEFINED` / `SECURITY_BOUNDARY_UNCLEAR` |
| REM-004 | 完成 | `PLAN_SUBMITTED` | `PROPOSED` | `NOT_STARTED` | `CONTRACT_UNDEFINED` / `DEPENDENCY_UNAVAILABLE` |
| REM-005 | 完成 | `PLAN_SUBMITTED` | `PROPOSED` | `NOT_STARTED` | `CONTRACT_UNDEFINED` / `PROTOCOL_CHANGE_REQUIRED` / `SECURITY_BOUNDARY_UNCLEAR` |

## 10. 关联文件

- 协议登记：[PROTOCOL-REGISTER.md](PROTOCOL-REGISTER.md)（54 项，0 已批准）
- 协议变更日志：[PROTOCOL-CHANGE-LOG.md](PROTOCOL-CHANGE-LOG.md)
- 依赖与冲突：[DEPENDENCY-MAP.md](DEPENDENCY-MAP.md)
- 就绪结论：[FINAL-READINESS-REPORT.md](FINAL-READINESS-REPORT.md)

---

## 11. 项目负责人裁决（2026-12-31，DOC-D-REMAINING-DECISION-001）

权威记录见 [../DECISION-001.md](../DECISION-001.md)。裁决后状态：

| 项 | 状态 |
|---|---|
| Gate R0 | **PASSED**（维持通过；本报告 §1～§10 为 D0 审核记录，保持原样） |
| 架构裁决 | **APPROVED_WITH_CONDITIONS**（DEC-01～08 全部批准架构方向，范围受限制） |
| Gate R1 | **AUTHORIZED_TO_START**（允许统一编号/协议草案/Schema/契约/错误码/测试向量/契约测试；禁止实现业务功能） |
| Gate R2 / R3 | `NOT_STARTED` |
| Gate R4 / Phase D | `NOT_READY`（Phase D 继续保持 NOT_READY） |
| 54 项协议 | 全部保持 `PROPOSED`，不得视为已批准 |

八项裁决要点（DEC-01～08）：共享表达式内核独立化（`Platform.Expressions.Contracts/Engine`，display 批准、business 有条件、query/stored 首版拒绝）；Operation 定义 `IWorkflowActionPort`、Workflow 实现，持久受理/异步消费/幂等恢复、不宣称跨 Runtime 原子事务；UI 统一 RenderPlan 单一路径、预览与生产同编译链不同数据提供者、生产读已发布 UI 工件；导出方案 A（BQM 编排）、同步 CSV 先行且先解决 1000 行静默截断与受控分页；Query/UiDefinition/Permission 版本化（Permission 区分定义版本与运行时授权状态），BusinessModule 聚合版本、上游未就绪不得 Published；迁移旧写入口调用者并**删除** `Runtime:LegacyRecordWrites:Enabled`；D7 Operation/BEP 字段授权旁路作为 **P0 优先修复**（允许独立分支/PR 在 R1 前实施，范围严格限制）；D8 清理陈旧 BusinessModule DLL 并加入基线检查。

协议批次调整：Batch A（P0 安全、统一写入、基础计算、模块发布、UI 统一）本轮优先冻结；Batch B（同步导出、Query/UI/Permission 版本绑定、完整绑定与交互能力）按依赖分阶段冻结；Batch C（stored 重算、query 计算、异步导出、大规模文件下载、未批准复杂关系聚合）保留提案、暂不冻结完整协议。四项调整：REM-CF-006 暂缓；REM-CF-010 随 display BQM 集成冻结；REM-EX-005/006 暂缓；REM-BDM-013 并入版本依赖模型。统一编号：`REM-CF-001..011`、`REM-OP-001..009`、`REM-BDM-001..018`、`REM-EX-001..010`、`REM-UI-001..006`（旧 PCR 编号仅作历史关联）。

R1 授权与出口条件：见 DECISION-001 §4/§5（11 项出口条件；R1 通过后方可 R2，D0 不得自行宣布 R2 批准）。

D7 / D8 独立分支：`remediation/p0-field-auth`（独立 worktree，P0 字段授权旁路修复）、`remediation/d8-baseline-cleanup`（陈旧 BusinessModule 产物清理 + 基线检查脚本）。
