# 跨工作包依赖地图与冲突审查（Gate R0）

- 基线：`remediation/remaining-r0` @ `20270ec`
- 来源：REM-001～005 的 `DEPENDENCY-MAP.md` 汇总，经主控核对
- 状态：**R0 结论，非冻结契约**；所有接口面均为提案，须经 R1 协议冻结后生效

## 1. 权威定义源（Single Source of Truth）

任务书建议的平台工程规范，主控确认在五个方案中均未被违反（提案层面）：

| 能力 | 权威来源 | 其他层职责 | R0 核查结论 |
|---|---|---|---|
| 授权 | A3（`IAuthorizationPdp` / `FieldPolicyRule.usages` / `IRecordAuthorizationEvaluator`） | 调用授权结果，不自行判权 | 无方案提出第二套授权；REM-001/002/004 均要求扩展 A3 执行点而非自建 |
| 业务数据查询 | BQM（`QueryRuntime` / `QueryValidator` / `QuerySqlCompiler` / `PostgresQueryExecutor`） | 提供查询定义与参数 | REM-004 明确复用 BQM，不建独立查询引擎；REM-001 的 display/query 模式也须落 BQM |
| 业务写入 | Operation（`OperationRuntime`） | 提供操作定义与调用参数 | REM-002 明确全部写入收敛 Operation；Workflow/BEP 只提供端口，不复制引擎 |
| 流程执行 | Workflow（`WorkflowRuntime`） | 由 Operation 统一发起业务写入 | REM-002 提出 `IWorkflowActionPort` + 异步受理/幂等消费，不复制引擎；存在边界待裁决（见 §4-B） |
| 计算表达式 | 统一计算内核 + Function Registry（提案，归属待裁决） | 各层提供执行上下文 | **未定**：现内核在 `Operation.Domain/Rules`，Query/Definition 不引用；REM-001 提案要求提取共享内核（待裁决 D1） |
| UI 编译与渲染 | C 层（`compileRuntimePlan` → `RenderPlan` → `RenderPlanRenderer` / Registry） | D 只提供业务视图定义并生成标准 `UiDefinition` | REM-005 未提出第二套 Runtime；但发现 `RuntimePageHost` 双渲染路径（见 §4-E），须裁定 |
| 模块定义与发布 | D 层（BusinessModule 聚合版本）引用平台已发布定义版本 | 不复制 Definition 版本轴 | REM-003 明确复用 PCR-003（`GetPublishedAsync`/`GetLatestPublishedAsync`/`ResolveExistingAsync`），不新建平行版本体系 |

## 2. 工作包依赖图（协议/能力依赖，不表示必须串行）

```text
                         D0 主控（本目录 integration/）
                                    |
                                    v
                         D1 契约（Schema / 接口 / 错误码 / 测试向量）
                                    |
        +---------------------------+---------------------------+
        |                           |                           |
        v                           v                           v
   REM-001 计算字段            REM-002 统一写入            REM-003 模块发布
   (内核/A3/BQM/Operation)     (Operation/Workflow/BEP)     (Definition/上游版本化)
        |                           |                           |
        |  compute 依赖闭包          |  IWorkflowActionPort       |  精确版本绑定
        |  共享表达式内核            |  BDM 事务协作端口           |  UiDefinition/Query 版本化
        +-------------+-------------+---------------------------+
                      |
                      v
                 REM-004 导出（复用 BQM + A3 + REM-001 依赖传播 + 文件/任务基础设施）
                      |
                      v
                 REM-005 UI 适配（View Definition → UiDefinition → compileRuntimePlan → RenderPlan）
                      |
                      v
                   Phase D 正式启动（需 Gate R4）
```

## 3. 接口面矩阵（生产者 → 消费者）

| 接口面 | 生产方 | 消费方 | 关联提案 | 当前状态 |
|---|---|---|---|---|
| 计算字段定义 / 依赖图 / 权限传播 | REM-001（D1 契约 + 共享内核） | BQM、Operation、REM-004 导出、REM-005（仅展示计算结果） | PCR-CF-01～11 | 提案，未批准 |
| `compute` 用途执行点 | A3 + BQM/Operation | REM-001、REM-004 | PCR-CF-08/11 | 未实现（仅常量） |
| 子记录聚合命令 / Business Action / 关系写入 | REM-002（Operation 契约） | D3、REM-003（模块快照引用）、REM-005（动作绑定） | PCR-REM002-001 PC-1/2/5/6 | 提案，未批准 |
| Workflow 动作 Operation 化端口 | REM-002 + Workflow | D3、REM-003 | PC-4 | 提案，未批准 |
| BDM 事务协作端口（引用校验/删除策略/mapping） | REM-002 + BusinessData | Operation、REM-003（供给） | PC-3 | 提案，未批准 |
| 模块版本精确引用绑定 | REM-003 | D3、REM-004（定义版本）、REM-005（UI 版本） | PCR-005 PC-02/08 | 提案，未批准 |
| UiDefinition 不可变版本/发布/只读工件 | REM-003 + REM-005（C 层） | D5、REM-003 模块快照 | PCR-005 PC-11 / PCR-UI-06 | 提案，未批准 |
| Query Definition 版本化 | REM-003 + BQM | 模块快照、导出 | PCR-005 PC-10 | 提案，未批准 |
| Permission Definition 版本化 | REM-003 + A3 | 模块快照 | PCR-005 PC-12 | 提案，未批准 |
| 导出任务/下载令牌/`export` 用途执行 | REM-004（BQM + A3 + 基础设施） | REM-005（导出入口）、D3 | PCR-EX-01～10 | 提案，未批准 |
| BusinessModule View Definition → UiDefinition 映射 | REM-005（C/D 适配） | D5、REM-003 | PCR-UI-01 | 提案，未批准 |
| 字段权限状态通道 | A3 + C 层 | REM-005、D5 | PCR-UI-05 | 提案，未批准 |

## 4. 冲突审查（任务书 §4 的 A–E）

### A. 计算字段：是否准备由 D2 与 D3 分别实现表达式引擎？——**存在重复实现倾向，方案未批准，需裁决**

- 现状：唯一表达式内核 `RuleExpression` / `RuleEvaluator` / `RuleTypeChecker` 位于 `Operation.Domain/Rules`，仅被 Operation / BEP / Workflow 引用；Query、Definition、BusinessData 不引用（REM-001 `CURRENT-STATE.md`、`GAP-CF-003`）。
- REM-001 方案：要求建立统一计算内核与 Function Registry，四种模式共用同一语义；**禁止** D2/D3 各自补 AST/求值器/函数表；提出 PCR-CF-02/03/05。
- 结论：方案层面无重复实现，但**共享内核的工程归属未裁决**（提升 `Operation.Domain/Rules` 为共享内核 / 新建 Contracts+Engine 工程 / 其他），且涉及工程边界与依赖方向变更，必须在 R1 前由负责人裁定（GATE-REPORT 决策 D1）。

### B. Operation 与 Workflow：Operation 是否准备复制 Workflow 引擎？——**方案未复制，但边界与端口归属需裁决**

- 现状：`Workflow.Application` 引用 `Operation.Contracts`（依赖方向 Workflow → Operation）；Workflow 启动/任务动作直接写 `workflow.*`，无 Operation 幂等/审计/Outbox/PDP（REM-002 `GAP-REM002-08/09`、`CURRENT-STATE.md`）。
- REM-002 方案：Operation 定义 `IWorkflowActionPort`（由 Workflow 实现适配器），Workflow 继续负责流程引擎；按 D-ADR-004 采用持久受理 + 幂等消费，不声称与业务写同事务；同时指出 `PostgresWorkflowStore` 的锁事务未覆盖实际写入（`GAP-REM002-13`）。
- 结论：无复制引擎的提案；但端口归属、依赖方向（Operation ↔ Workflow）、事务/事件语义须在 R1 冻结（决策 D2）。

### C. BusinessModule 发布：是否准备建立与 Definition 不一致的第二套版本体系？——**无冲突**

- REM-003 明确：模块版本仅作为聚合版本精确引用平台已发布定义/操作/流程/UI/查询/权限/映射版本；复用 PCR-003；不复制定义表、不合并版本轴。
- 阻塞：Query Definition、UiDefinition、Permission Definition 尚无版本/发布/不可变契约（`GAP-04/05/06`），模块发布在这些上游版本化未批准前保持不可发布。需裁决上游版本化范围与顺序（决策 D5）。

### D. 导出：是否准备建立独立查询引擎？——**无冲突**

- REM-004 明确：导出复用 BQM `QueryRuntime`/`QueryValidator`/`QuerySqlCompiler`/`PostgresQueryExecutor` + A3，不建第二套查询；禁止"先全查再过滤字段"与前端拼 CSV。
- 发现：`FieldUsageExport` 仅常量无消费点（`GAP-EX-001`）；`PostgresQueryExecutor` 达 `MaxResultRows=1000` 静默截断（`GAP-EX-005`），不可作为导出限额；to-many 主从导出与 BQM 的 `QUERY_FANOUT_RISK` 冲突，需选方案 A（编排层按子实体分批 BQM，推荐）或方案 B（BQM 协议扩展）（`GAP-EX-006`，决策 D4）。
- 缺失基础设施：无文件存储/下载服务、无通用任务框架（`GAP-EX-003/004`）。

### E. UI：D5 是否准备建立独立渲染器？——**方案未建立；但现状已存在双渲染路径，需裁定统一**

- 现状：PCR-004 已统一编译链（`compileRuntimePlan` 唯一编译器；`compileToRenderPlan` 薄适配；预览同链）。但 `RuntimePageHost.vue:1026-1138` 在首视图被 `data-view-adapters.ts` 识别为 list/form/detail 时改渲染 `ListRenderer` / `FormRenderer` / `DetailView`，`PreviewPanel.vue:305` 只渲染 `RenderPlanRenderer` —— 事实上的第二渲染路径（REM-005 `GAP-UI-02`，主控已复核确认）。
- REM-005 方案：不建第二套 UI Runtime；建议把 C 层数据视图能力组件化并统一到 RenderPlan（方案 A），由 D5 只产出标准 `UiDefinition`。
- 结论：无第二 Runtime 提案；双渲染路径裁定与 PCR-UI-02/03 批准是 R1 前置（决策 D3）。

## 5. 横切阻塞（跨工作包）

| 阻塞 | 涉及工作包 | 说明 | 解除条件 |
|---|---|---|---|
| 共享表达式内核归属 | REM-001 → REM-004/005 | 内核在 Operation.Domain，Query/Definition 无法复用 | 负责人裁定归属并批准 PCR-CF-02/03 |
| BEP/Operation 字段授权旁路 | REM-001、REM-002 | Operation 表达式直接读 `snapshot.Data` 原值；BEP `read` 节点经 `BusinessDataRuntime.GetAsync` 无字段级 PDP | 批准 A3 扩展（PC-9 / PCR-CF-08）并修复 |
| 上游版本化缺失 | REM-003 → REM-004/005 | Query/UiDefinition/Permission 无版本/发布/不可变 | 批准 PCR-005 PC-10/11/12 |
| 文件存储与任务框架缺失 | REM-004 | 异步导出无法落盘/下载/回收 | 批准基础设施模块与迁移 011+ |
| 旧写入口调用者未清理 | REM-002 | e2e `seed.mjs:386/408`、前端 `record-api-adapter.ts`、测试夹具仍用旧端点/开关 | 制定迁移计划并移除开关（PC-6/7 完成后） |
| 陈旧构建产物 | REM-005 | `src/backend/Platform.Api/bin/Debug/net10.0/BusinessModule.*.dll` 无源码 | D1 前清理并检查基线干净性 |
| 管理面/运行面 UI 未分离 | REM-005 | 生产宿主读取管理端草稿，preview 为 `mock:true` | 批准 PCR-UI-06 与 UiDefinition 发布工件 |
