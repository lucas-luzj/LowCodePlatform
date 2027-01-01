# R1 裁决后依赖地图（R1-DEPENDENCY-MAP）

- 基线：`remediation/r1-protocol`（基于 `remaining-r0` @ `d9400b3`）
- 依据：`../DECISION-001.md`（DEC-01～08）、`../integration/DEPENDENCY-MAP.md`（R0 调查）、各工作包 `DEPENDENCY-MAP.md`
- 性质：**裁决后的目标架构依赖与协议依赖**；协议状态为 `FROZEN`/`PROPOSED`/`DEFERRED`：Batch A 已冻结，Batch B/C 未批准；本文件不表示任何实现已存在
- 核心规则（DECISION-001 §8）：**任何一个业务能力只能有一个权威语义实现**；其他工程只能通过正式契约调用、组合或适配，不能复制核心逻辑

## 1. 权威来源与依赖方向（裁决后）

| 能力 | 唯一权威来源 | 其他层职责 | 允许依赖方向（→ 表示“依赖/调用”） | 禁止 |
|---|---|---|---|---|
| 授权 | A3（`IAuthorizationPdp` / `FieldPolicyRule.usages` / `IRecordAuthorizationEvaluator`） | 调用授权结果，不自行判权 | Operation → A3；BQM → A3；BEP → A3；Workflow → A3；BDM → A3；导出编排 → A3 | 各层自建授权判断/第二套 PDP |
| 业务数据查询 | BQM（`QueryRuntime` / `QueryValidator` / `QuerySqlCompiler` / `PostgresQueryExecutor`） | 提供查询定义与参数 | 导出编排 → BQM；UI 绑定 → BQM；模块快照 → Query 版本化产物 | 第二套查询引擎；导出直连 `business_record` |
| 业务写入 | Operation（`OperationRuntime`） | 提供操作定义与调用参数 | Workflow 适配器 → Operation.Contracts；BEP → Operation 端口；UI 动作 → Operation API；BDM 绑定 → Operation 已发布版本 | 绕过 Operation 直写业务记录；恢复旧写入口直接写入 |
| 流程执行 | Workflow（`WorkflowRuntime`） | Operation 统一发起业务写入；Workflow 保留自身状态机/任务/节点 | **Operation.Application 定义 `IWorkflowActionPort`（端口在 Operation 侧）→ Workflow 实现适配器**；Workflow 工程依赖 Operation.Contracts（方向 Workflow → Operation） | Operation 复制 Workflow 引擎；Workflow 反向被 Operation.Domain 依赖；Workflow 直写业务表绕过 Operation |
| 计算表达式 | **共享表达式内核** `Platform.Expressions.Contracts` + `Platform.Expressions.Engine` | 各层提供执行上下文 | Operation、Workflow/BEP、BQM、Definition → 共享内核（Contracts/Engine）；**禁止 Operation.Domain 成为其他层公共依赖** | D2/D3 各建 AST/求值器/函数表；任意 JS/SQL/动态脚本 |
| UI 编译与渲染 | C 层（`compileRuntimePlan` → `RenderPlan` → `RenderPlanRenderer` + Component Registry） | D 只提供业务视图定义并生成标准 `UiDefinition` | D5 适配器 → `UiDefinition`；C 宿主 → `RenderPlan` 单一渲染路径 | `RuntimePageHost` 保留 `ListRenderer`/`FormRenderer`/`DetailView` 独立生产分支；D 层自建渲染器 |
| 模块定义与发布 | D 层 BusinessModule 聚合版本（引用平台已发布精确版本） | 不复制 Definition 版本轴 | BDM → Definition/Operation/BEP/Workflow/Query/UI/Permission/StorageMapping 精确版本读端口 | 与 Definition 不一致的第二套版本体系；`latest` 动态引用 |
| 导出 | 导出编排层（复用 BQM + A3） | 提供受控导出端点与限额/审计 | 导出编排 → BQM；导出编排 → A3；导出 → 共享内核（计算字段依赖传播） | 第二套查询引擎；先全查再过滤；前端拼 CSV |

## 2. 共享表达式内核（DEC-01）

```text
Platform.Expressions.Contracts   （AST v2 / Function Registry 元数据 / 类型 / 错误码 / 版本）
        ^
        | 引用（只依赖 Contracts，不依赖 Operation.Domain）
Platform.Expressions.Engine      （求值器 / 类型检查 / 依赖图构建 / SQL 翻译适配 / 函数注册）
        ^        ^        ^        ^
        |        |        |        |
   Operation  Workflow/BEP  BQM  Definition/BDM 导出编排
   （规则/表达式） （节点表达式） （display/query 投影） （发布期校验/依赖图）
```

- 复用并迁移 `Operation.Domain/Rules` 现有 AST/求值器/类型检查到共享内核；Operation 既有 1.0.0 表达式语义不变（兼容层）。
- 函数 Registry（REM-CF-003）为 Schema 枚举、类型检查、求值分发、SQL 翻译的**唯一来源**。
- 模式范围：display 批准；business 有条件批准（先完成 D7）；query/stored 首版 Schema 拒绝（REM-CF-006 Batch C 暂缓，仅保留拒绝语义）。
- 内核语义版本与表达式版本随发布快照固化（REM-CF-009），旧定义不漂移。

## 3. Operation ↔ Workflow 端口与依赖方向（DEC-02）

```text
        ┌───────────────────────────────┐
        │ Operation.Contracts           │
        │  - OperationDefinition        │
        │  - IWorkflowActionPort (定义) │◄──────────┐
        │  - IWorkflowActionPort 调用方  │           │ 实现（适配器）
        └───────────────▲───────────────┘           │
                        │ 依赖（Workflow → Operation.Contracts，单向）
        ┌───────────────┴───────────────┐           │
        │ Workflow.Application / Infra  │───────────┘
        │  - WorkflowRuntime（状态机/任务/节点）      │
        │  - WorkflowActionPortAdapter              │
        └───────────────────────────────┘
```

- **端口归属**：`IWorkflowActionPort` 定义在 `Operation.Contracts`（或 Operation.Application.Abstractions）；Workflow 提供适配器实现；Operation Runtime 通过 DI 调用。依赖方向保持 **Workflow → Operation.Contracts**，禁止 Operation 引用 Workflow 工程。
- **事务边界**：Operation 受理事务与 Outbox 原子提交（execution/idempotency/audit/outbox）；Workflow 状态机自身独立事务；**不宣称跨 Runtime 自动原子事务**；以执行状态查询、Outbox 幂等消费、重试与恢复保证可靠性；`OutcomeUnknown` 不自动重试。
- **Workflow Task 入口**：`workflow_start` / `workflow_task_action` 经 Operation 统一命令入口受理（REM-OP-004）；旧 `WorkflowEndpoints` 过渡期收口，不得长期双轨直接写 `workflow.*`。
- **Workflow store 事务修复**：`PostgresWorkflowStore` 锁事务未覆盖实际写入（GAP-REM002-13）由 R2 修复或契约明确以幂等恢复兜底，不复制引擎。

## 4. BDM 事务协作端口（DEC-02 / REM-OP-003）

```text
Operation.Application ──► IBusinessDataWritePort / IBusinessDataTransactionScope（BusinessData 定义）
        │                         ▲
        │ 调用方                   │ 实现（在 Operation 事务作用域内执行）
        ▼                         │
Operation.Infrastructure ──► BusinessData.Infrastructure（引用校验/规范化/删除策略/关系写入/mapping）
```

- 端口定义在 `BusinessData.Contracts/Application`；依赖方向 **Operation → BusinessData**（Contracts），BusinessData.Infrastructure 实现端口；Platform.Api 组合根接线。
- Operation.Application 不接触 Npgsql；禁止 Operation 复制 BDM 引用校验/删除策略语义；`ResolveOrCompileMappingAsync` 在事务作用域内对齐（REM-BDM-007 发布期供给另走幂等端口）。

### 4.1 REM-OP-003 实现状态（2027-01-01）

- 新增 `IBusinessDataTransactionScope`（Contracts，暴露 provider-neutral `DbConnection/DbTransaction`，scope 不负责 commit/dispose）与 `IBusinessDataWritePort`（Application）。
- `BusinessDataRuntime` 同时实现 public Runtime 与 write port；create/update/delete/relationship link/unlink 均有 ambient-transaction 入口。引用校验、引用值规范化、delete policies、mapping resolve/compile/save 与 record/relation repository 操作均接受同一 scope。
- `PostgresOperationTransaction` 实现同一 scope；OperationRuntime 的 entity create/update/delete 与 child create 改走 BDM port。Operation.Infrastructure 已移除 business record INSERT/UPDATE/DELETE SQL；Operation 仍保留读取/锁定用于 A3 授权与 expected_version 预检。
- `StorageMappingResolver` 在 ambient transaction 内先取得 entity 级 `pg_advisory_xact_lock`，再读取/创建 mapping，避免并发首次创建在事务中触发 unique violation 后无法恢复；mapping 元数据与业务记录、Operation execution、idempotency、audit、outbox 共用调用方事务。
- 新增 BusinessData 单测断言 mapping provisioning 与 record insert 收到同一 transaction scope。该测试及真实 PostgreSQL Operation 故障回滚测试尚未执行，进入 R2-5 集中回归。
- `REM-OP-006` 关系动作仍属 Batch B；虽然 BDM port 已提供 relation link/unlink 原子方法，Operation 不得提前暴露未冻结的关系动作类型。

## 5. RenderPlan 单一渲染路径（DEC-03）

```text
BusinessModuleViewDefinition（REM-UI-001，D 层）
        │ 唯一适配器 toUiDefinition(view, ctx) → AdapterResult<UiDefinition>（D5）
        ▼
UiDefinition 1.0.0（标准契约，C 层校验）
        │ compileRuntimePlan（唯一编译器）
        ▼
RenderPlan（唯一渲染中间产物）
        │ RenderPlanRenderer + Component Registry（含 data.business_list / form.form / detail.detail）
        ▼
RuntimePageHost（生产，读已发布不可变 UI 工件） / PreviewPanel（预览，同编译链 + 测试数据提供者）
```

- 预览与生产共享：`UiDefinition`、Compiler、`RenderPlan`、Component Registry、条件求值（REM-UI-002）、绑定解析（REM-UI-004）、Action 解析；**禁止第二套编译/渲染实现**。
- `RuntimePageHost` 不再保留独立 `ListRenderer`/`FormRenderer`/`DetailView` 生产渲染分支（REM-UI-003）。
- 条件求值失败 fail-closed；生产必须读已发布不可变 UI 工件，不得读管理草稿；`mock:true` 不得当作生产能力（REM-UI-006）。
- 字段权限状态通道（REM-UI-005）仅展示层，服务端 A3/BQM 为最终事实。

## 6. 导出编排 → BQM / A3（DEC-04）

```text
ExportEndpoints / 导出编排（REM-EX-001/002）
        │
        ├──► A3：Action=read + 字段 usages 含 export（REM-EX-003/004）；记录范围 RecordScope
        ├──► BQM：QueryRuntime / QueryValidator / QuerySqlCompiler / PostgresQueryExecutor（复用，不建第二套）
        │       └── 先解决 MaxResultRows=1000 静默截断；受控分页（≤200/批，排序稳定）
        ├──► 共享内核：计算字段依赖传播（REM-EX-010 ↔ REM-CF-008/011）
        └──► 审计（REM-EX-007，append-only，不含受限值/令牌明文）
```

- 方案 A（DEC-04）：to-many 主从导出由导出编排层按子实体分批 BQM（REM-EX-009），不修改 BQM 查询契约。
- 实施顺序：单实体同步 CSV → 受控分页 → 主从导出（方案 A）→ 异步导出/文件服务/下载令牌（REM-EX-005/006，Batch C 暂缓）。
- 同步 2,000 行上限以真实受控分页能力（分页顺序稳定、分页期间数据变化一致性）验证为前提；超限显式失败（`EXPORT_LIMIT_EXCEEDED`），不得静默截断。

## 7. 版本引用链：Query / Ui / Permission → BusinessModule（DEC-05）

```text
上游版本化（分阶段）：
  第一批（可并行）: Query Definition 版本化（REM-BDM-010）  +  UiDefinition 版本化（REM-BDM-011 / REM-UI-006）
  第二批:            Permission Definition 版本化（REM-BDM-012）+ A3 运行时授权修订（权限定义版本 ≠ 运行时授权状态）
  第三批:            BusinessModule 发布聚合（REM-BDM-001..009）

BusinessModuleVersion.version_reference（精确版本 + artifact_hash + mapping_version）
        ├──► entity / relationship（Definition 已发布版本）
        ├──► computed_field（REM-CF-001/009 发布快照；REM-BDM-013 并入本模型，无独立版本轴）
        ├──► query_definition（REM-BDM-010）
        ├──► ui_definition（REM-BDM-011 / REM-UI-006）
        ├──► permission_definition（REM-BDM-012）
        ├──► operation / bep / workflow（Operation/Workflow 已发布版本）
        └──► storage_mapping（REM-BDM-007 发布期幂等准备）

上游版本引用未就绪前：BusinessModule 可创建草稿/验证/编译预览，**不得进入 Published**；
发布必须引用确切版本，禁止 latest/动态当前草稿（Schema 强制 target_version 为整数）。
```

- 运行时解析（REM-BDM-008）：`ResolvePublishedModuleAsync` 固定 `publication_id/artifact_hash/bindings[]`；禁止模块上下文回落 latest；历史版本纯读（REM-BDM-009）无供给副作用。
- 回滚 = 新版本/新记录，不修改已发布行；激活指针 CAS + 代次（REM-BDM-006）。

## 8. REM-001..005 接口面矩阵（R1 裁决后）

| 接口面 | 生产方（权威） | 消费方 | 关联协议 | R1 状态 |
|---|---|---|---|---|
| 计算字段定义 / 依赖图 / 权限传播 | Definition（发布）+ 共享内核 + A3 | BQM、Operation、导出、UI | REM-CF-001～011 | Batch A FROZEN；REM-CF-006 DEFERRED |
| 表达式 AST v2 / 函数 Registry | `Platform.Expressions.Contracts/Engine` | Operation、Workflow/BEP、BQM、Definition、导出 | REM-CF-002/003 | FROZEN |
| `compute` 用途执行点 | A3 + BQM/Operation | 计算字段、导出 | REM-CF-008/011 | FROZEN（D7 修复在独立分支前置） |
| 子记录聚合命令 / Business Action / 关系写入 | Operation 契约 | D3、模块快照、UI 动作绑定 | REM-OP-001/002/005/006 | A 就绪；REM-OP-006 Batch B |
| Workflow 动作 Operation 化端口 | Operation 定义 `IWorkflowActionPort`，Workflow 实现 | D3、模块快照 | REM-OP-004 | FROZEN |
| BDM 事务协作端口 | BusinessData 实现，Operation 调用 | Operation、模块发布供给 | REM-OP-003 | FROZEN |
| 模块定义/版本/精确绑定/发布状态机 | D2（BDM） | D3、管理 API、上游 | REM-BDM-001～009/014/017/018 | FROZEN |
| 上游版本化（Query/UI/Permission） | Query / C 层 / A3 | 模块快照、导出、UI 运行时 | REM-BDM-010/011/012 | Batch B PROPOSED |
| 导出端点/DTO/`export` 用途/限额/审计 | 导出编排 + BQM + A3 | UI 导出入口、D3 | REM-EX-001～004/007～010 | Batch B PROPOSED；REM-EX-005/006 DEFERRED |
| View Definition → UiDefinition 适配 | D1 契约 + D5 唯一适配器 | C 层编译链、模块快照 | REM-UI-001 | FROZEN |
| 条件求值 / RenderPlan 单一路径 | C 层 | 预览/生产宿主 | REM-UI-002/003/006 | FROZEN |
| 字段权限状态通道 | A3 + C 层 | D5、UI 组件 | REM-UI-005 | Batch B PROPOSED |
| 绑定与动作运行时 | C 层 | 预览/生产宿主 | REM-UI-004 | Batch B PROPOSED |

## 9. 批次依赖 DAG

```text
Batch A（FROZEN，待负责人批准）
  REM-CF-001/002/003/004/005/007/008/009/010/011
  REM-OP-001/002/003/004/005/007/009
  REM-BDM-001..009, 014, 015, 017, 018
  REM-UI-001/002/003/006
        │
        ├──► Batch B（PROPOSED，按依赖分阶段冻结）
        │      REM-OP-006（关系写入，依赖 OP-002/003/009 授权与 BDM 端口）
        │      REM-OP-008（能力协商，依赖 OP-001 扩展）
        │      REM-BDM-010/011/012（上游版本化；依赖 REM-UI-006 UI 工件与 Query/A3 版本化）
        │      REM-BDM-013（并入版本依赖模型，无独立协议）
        │      REM-BDM-016（缓存失效，依赖 BDM-006/008 激活指针）
        │      REM-EX-001..004/007..010（同步 CSV，依赖 BQM 分页修正与 A3 export 执行点）
        │      REM-UI-004/005（绑定与权限状态，依赖 REM-UI-001/003 与 A3 状态输出）
        │
        └──► Batch C（DEFERRED，暂不冻结完整协议）
               REM-CF-006（stored 重算；仅保留拒绝语义）
               REM-EX-005（异步导出任务状态机）
               REM-EX-006（下载令牌/文件服务）
```

## 10. 依赖冲突与循环检查

| 检查项 | 结论 | 说明 |
|---|---|---|
| 共享表达式内核是否被复制 | 无（裁决后） | DEC-01 明确独立 `Platform.Expressions.Contracts/Engine`；禁止 D2/D3 自建；禁止 Operation.Domain 成为公共依赖 |
| Operation ↔ Workflow 循环依赖 | 无 | 端口在 Operation.Contracts，Workflow 实现并依赖 Operation.Contracts（单向）；Operation 不引用 Workflow 工程 |
| Operation → BusinessData 方向 | 无环 | Operation → BusinessData.Contracts；BusinessData.Infrastructure 实现端口；Operation.Application 不接触 Npgsql |
| 导出是否建第二套查询引擎 | 无 | 复用 BQM + A3；to-many 方案 A 仅编排层分批 |
| UI 是否建第二套渲染器 | 无（裁决后） | 统一 RenderPlan 单一路径；C 层组件化数据视图；D5 仅适配器 |
| 版本轴是否重复 | 无（裁决后） | 模块版本聚合精确引用上游版本；REM-BDM-013 并入版本依赖模型，不建独立轴 |
| 跨工作包协议冲突 | 无未决冲突 | REM-001 提供依赖图/权限传播接口，REM-004 消费；REM-005 消费 REM-CF-001 display 能力目录；REM-003 聚合引用上游精确版本 |
| 事务边界一致性 | 已明确 | Operation 受理事务与 Outbox 原子；Workflow 独立事务；BDM 在 Operation 事务内；发布激活短事务 CAS；不宣称跨 Runtime 原子事务 |
| 预览/生产一致性 | 已明确 | 共享 UiDefinition/Compiler/RenderPlan/Registry/条件求值/绑定解析；预览测试数据提供者不得成为第二实现；生产读已发布工件 |
