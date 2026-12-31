# Gate R1 审核报告（R1-GATE-REPORT）

- 材料审核日期：2026-12-31；负责人冻结批准日期：2027-01-01
- 基线：分支 `remediation/r1-protocol`（基于 `remediation/remaining-r0` @ `d9400b3`）
- 执行者：D0 Gate R1 协议整理 Agent（在 `DOC-D-REMAINING-DECISION-001` 授权下）
- 范围：统一编号、协议草案整理、JSON Schema、接口契约要素、错误码、正负测试向量、契约测试、依赖/兼容性/安全审查
- 授权边界遵守：**未实现业务功能、未修改业务运行时（`src/backend/**`、`src/frontend/**`）、未执行数据库迁移、未修改已冻结 PCR-001～004 实现、未修改 `definitions/schemas/` 既有文件、未修改 `tests/` 既有工程、未修改 `docs/phase-d-rebuild/remaining/` 既有文件**；仅新增 `definitions/schemas/remaining/`、`tests/Protocol.ContractTests/`、`docs/phase-d-rebuild/remaining/r1/` 及解决方案工程条目
- **Gate R1 最终结论：`PASSED_WITH_APPROVED_LIMITATIONS`**（负责人于 2027-01-01 批准 Batch A 34 项冻结）
- **Gate R2：`AUTHORIZED_TO_START`，仅实施 Batch A 34 项；Batch B/C 不在授权范围内**
- Gate 状态：Gate R0 = PASSED；Gate R1 = PASSED_WITH_APPROVED_LIMITATIONS；Gate R2 = AUTHORIZED_TO_START（Batch A only）；Gate R3 = NOT_STARTED；Gate R4 / Phase D = NOT_READY

## 1. R1 出口条件逐项核对（DECISION-001 §5，11 项）

| # | 出口条件 | 状态 | 证据 | 说明/限制 |
|---|---|---|---|---|
| 1 | 所有首版必需协议有唯一编号 | **满足** | [R1-PROTOCOL-REGISTER.md](R1-PROTOCOL-REGISTER.md)：54 项统一编号（REM-CF-001..011、REM-OP-001..009、REM-BDM-001..018、REM-EX-001..010、REM-UI-001..006），旧 PCR/PC 编号保留为“历史关联”列 | 无遗漏、无重复编号 |
| 2 | 所有协议有明确生产方与消费方 | **满足** | 登记册逐项“责任工程/生产方/消费方”；[R1-DEPENDENCY-MAP.md](R1-DEPENDENCY-MAP.md) §8 接口面矩阵 | 生产方均为权威来源（A3/BQM/Operation/Workflow/共享内核/C 层/D 层） |
| 3 | 所有 Schema 通过正反向校验 | **满足** | `definitions/schemas/remaining/` 11 个 Schema + 11 个向量文件（73 条：正 23/负 50）；`tests/Protocol.ContractTests` 真实校验 14/14 通过；见 [R1-CONTRACT-TEST-REPORT.md](R1-CONTRACT-TEST-REPORT.md) | 覆盖 Batch A 核心协议及 Batch B 2 个 draft Schema（REM-EX-002、REM-UI-005）；Batch C 暂不产出完整 Schema（按裁决） |
| 4 | 所有接口有错误码 | **满足** | 登记册逐项“错误码”；`computation-protocol` 冻结 8 个 `COMPUTED_FIELD_*`；`business-module-*` 使用 REM-BDM-017 的 8 个 `MODULE_*` 错误码；Operation 新增/复用 `OPERATION_*`；导出 `EXPORT_*`/`QUERY_FIELD_*`；UI 适配器诊断 `ADAPTER_*` | Batch B/C 中暂缓实现项的错误码按提案登记；不伪造已实现 |
| 5 | 所有接口有授权规则 | **满足** | 登记册逐项“授权”；[R1-SECURITY-REVIEW.md](R1-SECURITY-REVIEW.md) §1、§2 共享授权上下文 | 授权唯一来源 A3；DEC-07 P0 compute/read 修复及 D7-S1 输出投影修复已在 main，并有真实 PostgreSQL 证据 |
| 6 | 所有事务边界明确 | **满足** | 登记册逐项“事务语义”；[R1-DEPENDENCY-MAP.md](R1-DEPENDENCY-MAP.md) §3/§4/§10：Operation 受理事务与 Outbox 原子、Workflow 独立事务、不宣称跨 Runtime 原子事务；BDM 在 Operation 事务内；发布激活短事务 CAS | 聚合/子记录整批回滚；导出只读；模块发布不可见准备 + 激活事务 |
| 7 | 所有幂等与并发语义明确 | **满足** | 登记册逐项“幂等/并发”；Schema 强制高风险动作幂等 required=true、模块发布 `publication_id`/`expected_draft_revision`/generation、精确版本冲突 409 | `OutcomeUnknown` 不自动重试；同键并发仅一成功 |
| 8 | 所有版本兼容规则明确 | **满足** | [R1-COMPATIBILITY-MATRIX.md](R1-COMPATIBILITY-MATRIX.md)：54 项逐项对照 operation-contract/1.0.0（含 PCR-002 amendment）、authorization-contract/1.0.0、definition-contract/1.0.0、ui schema、PCR-001～004 已实施语义 | 兼容类型分四类 + DEFERRED；迁移影响仅说明未执行 |
| 9 | 所有 P0 安全协议具备负向测试向量 | **满足（协议层）** | 50 条负向 Schema 向量（非法 mode/context_ref/错误值泄露/缺幂等/非法状态/版本漂移/通配符/前端权威声明等）；[R1-SECURITY-REVIEW.md](R1-SECURITY-REVIEW.md) §3 列出 NEG-AUTH-01～12 真实 PG/HTTP 负向测试要求 | 运行时真实 PG 负向测试属 D7 与 R2（本轮不执行，见限制 L1/L2） |
| 10 | D0 完成跨工作包冲突审查 | **满足** | [R1-DEPENDENCY-MAP.md](R1-DEPENDENCY-MAP.md) §10 冲突/循环检查；[R1-COMPATIBILITY-MATRIX.md](R1-COMPATIBILITY-MATRIX.md) §3；[R1-SECURITY-REVIEW.md](R1-SECURITY-REVIEW.md) §1/§5 | 无第二套引擎/授权/渲染器/版本轴；无依赖循环 |
| 11 | 项目负责人批准首版冻结清单 | **满足（2027-01-01）** | [DECISION-001.md §9](../DECISION-001.md) 记录负责人批准 Batch A 34 项；登记册已标记 `FROZEN` | R2 获准启动，严格限 Batch A |

条件统计：**10/11 满足，1/11 待项目负责人批准（条件 11）**。

## 2. 专项检查结果

| 检查项 | 结果 | 证据/说明 |
|---|---|---|
| 协议遗漏 | **无遗漏** | 54 项全部登记（CF 11 + OP 9 + BDM 18 + EX 10 + UI 6）；四项裁决调整已落实：REM-CF-006 → DEFERRED（仅保留模式边界/拒绝语义）、REM-CF-010 随 display BQM 集成冻结（Batch A）、REM-EX-005/006 → DEFERRED、REM-BDM-013 并入 REM-003 版本依赖模型不再独立版本轴 |
| 协议重复 | **无重复** | 编号唯一；REM-CF-011 与 REM-CF-008 职责区分（执行点 vs 传播规则）；REM-BDM-013 已并入避免重复版本轴；D0 旧 PCR-002/003 与整改任务书 PCR-002/003 的编号互换已通过统一编号消解（旧编号仅作历史关联） |
| 依赖循环 | **无** | 共享表达式内核独立（`Platform.Expressions.Contracts/Engine`），禁止 Operation.Domain 成为公共依赖；Workflow → Operation.Contracts 单向（`IWorkflowActionPort` 定义在 Operation 侧）；Operation → BusinessData.Contracts 单向；导出 → BQM/A3；模块 → 上游精确版本读端口（单向） |
| 事务不一致 | **无发现** | Operation 受理事务与 Outbox 原子；Workflow 自身独立事务且不宣称跨 Runtime 原子；BDM 在 Operation 事务作用域内；模块发布不可见准备 + 激活 CAS 短事务；回滚=新版本；导出只读 |
| 授权旁路 | **Operation/BEP 字段 compute/read 的 DEC-07 P0 修复已存在于 main** | `OperationRuntime` 注入 A3 `IFieldAccessEvaluator`，表达式引用先校验 `compute` 并使用 `BuildComputeView`；`BepRuntime` read 节点先执行 A3 PDP、记录范围与 `ProjectReadableData`，表达式引用按 compute 校验。真实 PG 测试见 `docs/remediation/P0-FIELD-AUTH/SECURITY-FIX-REPORT.md`（Operation 10、BEP 8）；D7-S1 的输出 read 投影/状态迁移错误消息修复及独立审查见 `docs/phase-d-rebuild/remediation/D7-S1-SECURITY-REVIEW.md`。仍有 AUD-004 审计 payload 原值留存等明确残余，不代表所有审计/运行时风险已关闭。 |
| 版本漂移 | **无发现（协议层）** | 发布快照固化表达式/依赖图/引擎版本；模块精确整数版本 + artifact_hash；禁止 latest/草稿；运行时固定版本、历史纯读；导出漂移 fail-closed；Schema 负向向量 `business-module-definition#reject_latest_reference` 等 |
| 预览生产不一致 | **无发现（协议层）** | DEC-03 RenderPlan 单一渲染路径；预览与生产共享 UiDefinition/Compiler/RenderPlan/Registry/条件求值/绑定解析/Action 解析；生产读已发布不可变工件；`mock:true` 不得当预览；REM-UI-006 覆盖 |
| Mock 依赖 | **无 Mock 冒充** | R1 契约测试使用真实 `JsonSchema.Net` 校验 73 条向量；协议明确禁止以 Mock 证明授权/文件/令牌/事务能力；REM-EX-005/006 暂缓不宣称已实现 |

## 3. 交付物清单（均在本次分支新增）

文档（`docs/phase-d-rebuild/remaining/r1/`）：

1. `R1-PROTOCOL-REGISTER.md` — 54 项统一编号登记册（含全部协议要素、批次、冻结状态、历史关联）
2. `R1-PROTOCOL-SCHEMAS.md` — 11 个 Schema 的协议编号/用途/关键约束/正负向量说明
3. `R1-DEPENDENCY-MAP.md` — 裁决后依赖图、端口与方向、冲突/循环检查
4. `R1-COMPATIBILITY-MATRIX.md` — 54 项兼容性矩阵与迁移影响说明
5. `R1-SECURITY-REVIEW.md` — 逐项安全审查、D7 边界、共享授权上下文、负向测试要求、风险处置
6. `R1-CONTRACT-TEST-REPORT.md` — 真实构建/测试命令与通过数、向量统计
7. `R1-GATE-REPORT.md` — 本报告

Schema 与向量（`definitions/schemas/remaining/`）：

- 11 个 `*.schema.json`：`computed-field-definition`、`computation-expression-v2`、`function-registry`、`dependency-graph`、`computation-protocol`、`operation-write-extension`、`business-module-definition`、`business-module-publication`、`business-module-view-definition`、`export-request`、`field-permission-state`
- 11 个 `vectors/*.vectors.json`（73 条：正 23 / 负 50）

契约测试（`tests/Protocol.ContractTests/`）：

- `Protocol.ContractTests.csproj`（已通过 `dotnet sln add` 加入 `LowCodePlatform.sln`）
- `TestSupport/ProtocolSchemaCatalog.cs`、`SchemaFilesSmokeTests.cs`、`SchemaVectorTests.cs`

## 4. 未完成 / 限制（影响结论）

| 编号 | 限制 | 影响 | 后续条件 |
|---|---|---|---|
| L1 | **已解除（2027-01-01）**：负责人已批准 Batch A 34 项，R1 条件 11 满足 | 不再阻塞 R1/R2；Batch B/C 仍未批准 | 以 DECISION-001 §9 和冻结登记册为审批证据 |
| L2 | **已核实过时**：`remediation/p0-field-auth` 不在当前远程分支列表；其 DEC-07 P0 修复代码已存在于当前 main，且报告记录真实 PostgreSQL 测试（Operation 10、BEP 8）；D7-S1 的输出投影与状态迁移错误消息修复也在 main | 原“P0 实施中”阻塞已解除；不得据此将 Phase D/R2 视为通过。审计 payload 原始 `before/after`、BEP 节点失败 HTTP 语义等范围外残余仍须独立评估 | 保留 P0 修复报告与 D7-S1 安全审查作为证据；残余风险纳入后续安全整改与 R2 测试 |
| L3 | R1 未执行真实 PostgreSQL/HTTP 集成测试（本轮范围与要求为纯 Schema/向量校验；R1 禁止实现业务功能） | 权限传播/聚合/导出/模块发布/UI 一致性的运行时验证尚未发生 | 对应协议冻结后由 R2 按各工作包测试要求执行，不得用 Mock 替代 |
| L4 | Batch B 的 `export-request`、`field-permission-state` 仅为 draft Schema；REM-BDM-010/011/012、REM-EX-001～004/007～010、REM-UI-004/005 等仅登记协议要素未产出完整 Schema | 这些协议未达到冻结条件 | 按依赖分阶段（上游版本化 → 模块绑定 → 同步导出/绑定交互）在后续冻结批次补齐 |
| L5 | Batch C（REM-CF-006、REM-EX-005/006）仅保留拒绝语义/提案，未冻结完整协议、未产出 Schema/向量 | 不得标记已实现；stored 重算/异步导出/下载令牌不可用 | 后续阶段单独批准 |
| L6 | D8 陈旧 `BusinessModule.*.dll` 清理在独立分支 `remediation/d8-baseline-cleanup`，不在本分支 | 不影响 R1 协议交付，但基线卫生待 D8 完成 | D8 独立 PR 合并并加入基线检查 |
| L7 | 导出 `Action` 语义（复用 `read` + 字段 `export` vs 独立 `export`）为 REM-EX-004 待 A3 决策项 | Batch B 冻结前需确认 | A3 在 REM-EX-004 冻结前给出结论 |

## 5. 本轮变更范围核对

- 修改的文件：`LowCodePlatform.sln`（仅加入 `tests/Protocol.ContractTests/Protocol.ContractTests.csproj`）
- 新增目录：`definitions/schemas/remaining/`、`tests/Protocol.ContractTests/`、`docs/phase-d-rebuild/remaining/r1/`
- 未修改：`src/backend/**`、`src/frontend/**`、`definitions/schemas/` 既有文件、`tests/` 既有工程、`docs/phase-d-rebuild/remaining/` 既有文件、`database/migrations/**`
- 未执行：`git commit`、切分支、`push`、数据库迁移
- 注：工作区中 `.workbuddy-ai/memory/2026-12-31.md` 的改动非本 R1 工作产生（未触碰），提交时由主控核对处理

## 6. 结论

**Gate R1 最终结论：`PASSED_WITH_APPROVED_LIMITATIONS`**

- 依据：原 10 项材料/技术出口条件满足；负责人于 2027-01-01 批准 Batch A 34 项，条件 11 满足，11/11 出口条件通过。
- 限制：见 §4（L2～L7）。R2 仍须完成真实 PostgreSQL/HTTP 集成验证；Batch B/C 尚未冻结；Batch C 能力保持禁用。
- **Gate R2 已获准启动，但仅限 Batch A**；R3/R4 未通过，Phase D 仍为 `NOT_READY`。

## 7. 待项目负责人决策/审核

1. Batch A 已冻结：以 DECISION-001 §9 和登记册为准。
2. R2 按 [R2-IMPLEMENTATION-PLAN.md](../r2/R2-IMPLEMENTATION-PLAN.md) 完成 Batch A 实现及真实集成验证。
3. REM-EX-004 导出 Action 语义、Batch B 分阶段冻结顺序仍待后续专项批准。
4. Batch C 保持 DEFERRED，不得实现。
