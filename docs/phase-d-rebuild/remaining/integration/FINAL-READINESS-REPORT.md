# FINAL-READINESS-REPORT — Phase D 启动就绪评估（Gate R0 结束）

- 日期：2026-12-31
- 基线：`remediation/remaining-r0` @ `20270ec`
- 评估人：主控 D0 Agent
- 依据：五个工作包 Gate R0 调查/计划文档、主控证据抽查、`GATE-REPORT.md`、`PROTOCOL-REGISTER.md`
- **最终结论：`NOT_READY`**（Phase D 不具备正式启动条件；Gate R1～R4 均未通过）

---

## 1. Phase D 是否具备启动条件？

**否。** 仅完成 Gate R0 调查；54 个协议变更点全部 `PROPOSED` 未批准、未冻结；存在未解决 P0/P1 问题；无实现与独立 QA；D1 ImplementationPlan 未启动。按任务书 §16，以下批准条件均未满足：五个工作包调查完成（是）之外，协议冻结、契约测试、写入边界完整、计算字段权限边界、模块发布版本模型、导出安全模型、C/D UI 适配边界、工程边界审核、D6 独立评估、无 P0/P1、D1 计划批准——均未达成。

## 2. 哪些能力已经实现（当前基线 `20270ec`，真实 PG/vitest 验证）

| 能力 | 状态 | 证据 |
|---|---|---|
| 管理 API 默认拒绝 + `PlatformAdmin` 策略 + 纵深防御 | 已实现 | `db74484`、`docs/remediation/PCR-001/`；29 路由 401/403 真实 PG 测试 |
| 字段用途授权（read/write/filter/sort/aggregate/export/compute 契约；read/filter/sort/aggregate/write 执行点） | 已实现（export/compute 仅契约） | `FieldPolicyRule.usages`、`QueryValidator`、`RecordAuthorizationEvaluator` |
| Operation create/update/delete、主从原子创建、父记录锁+PDP+行范围授权、幂等/审计/Outbox | 已实现 | `96da79f`、`OperationRuntime.cs`、`OperationWriteModelTests`（10 项真实 PG） |
| 旧 CRUD/关系写入口默认 403 `LEGACY_WRITE_DISABLED`（开关仅迁移窗口） | 已实现 | `LegacyWritePolicy.cs` |
| 已发布版本解析（忽略草稿）、记录按绑定 `definition_version` 读取、映射纯读 `ResolveExistingAsync`、显式供给点幂等 | 已实现 | `7bc1d4c`、`RecordIdentityResolver.cs`、`StorageMappingResolver.cs` |
| BQM 关联查询 PDP/记录范围（project/exists/嵌套）、聚合/游标授权、派生字段显式拒绝 | 已实现 | `23aeaef`、`QueryAuthorizationRemediationTests`（7 项） |
| C 层统一编译链（`compileRuntimePlan` 唯一编译器；预览同链；PC/Mobile RenderPlan 一致） | 已实现（仅 RenderPlan 路径） | `23aeaef`、`c8-preview-runtime-consistency.test.ts` |
| 定义发布不可变（触发器）、Operation 审计/Outbox、真实 PG 集成测试基线 | 已实现 | 迁移 001/009；后端 13 工程 1996 通过、前端 337 通过 |

## 3. 哪些能力只有协议（提案/契约，未实现）

- REM-001：计算字段定义/依赖图/函数 Registry/四种模式/`compute` 执行/重算协议——**全部仅提案**（PCR-CF-01～11）；`display` 无服务端实现，`query/stored` 基线 422 拒绝，`business` 只有 Operation `set_field`/BEP 临时表达式。
- REM-002：子记录更新/删除/替换集合、Business Action、关系 link/unlink、Workflow 动作 Operation 化、BDM 事务协作端口——**仅提案**（PCR-REM002-001 PC-1～9）。
- REM-003：BusinessModuleDefinition/Version、发布状态机、发布 job/收据、跨工件激活、UiDefinition/Query/Permission 版本化——**仅提案**（PCR-005 PC-01～18）。
- REM-004：导出端点/DTO/任务/令牌/审计/限额/to-many 方案——**仅提案**（PCR-EX-01～10）；基线无导出能力。
- REM-005：View Definition 契约与适配器、条件求值、业务语义组件统一 RenderPlan、绑定/动作补齐、字段权限状态映射、已发布 UI 工件——**仅提案**（PCR-UI-01～06）。

## 4. 哪些能力仍然缺失

| 工作包 | 关键缺失（详见各包 GAP-ANALYSIS） |
|---|---|
| REM-001 | 计算字段 Schema 元数据、依赖图/环检测/预算、安全函数 Registry、Computation Context/Result/Error、重算协议、`compute` 执行点、Operation/BEP 字段授权旁路修复、历史引擎语义版本 |
| REM-002 | 子记录聚合命令（改/删/替换集合）、Operation 删除策略与引用校验、Business Action 协议、Workflow/BEP 动作 Operation 化、关系写入、统一幂等/审计/Outbox、旧入口调用者清理 |
| REM-003 | BusinessModule 聚合版本与快照、发布状态机/job/租约/收据、跨工件原子激活与不可见准备、Query/UiDefinition/Permission 版本化、发布事务化与幂等、逐动作管理授权 |
| REM-004 | 导出端点与协议、`export` 用途执行点、文件存储/下载服务、导出任务框架与 Worker、下载令牌、导出审计、限额与 CSV 防护、to-many 主从导出方案 |
| REM-005 | 强类型 View Model 与映射契约、节点条件求值/`display_rules`、统一 RenderPlan 路径（消除双渲染）、绑定与动作运行时补齐、字段权限状态通道、已发布 UI 工件与管理/运行面分离、清理陈旧 DLL |

## 5. 是否存在未解决 P0/P1？

**是。**

- **P0**：R-01 Operation/BEP 表达式字段授权旁路（可读取 Hidden/WriteOnly/Masked 原值并写入可见字段；`compute` 无执行点）——GAP-CF-014/015/009。
- **P1**：R-02 Operation Delete/Create 绕过删除策略与引用校验；R-03 Workflow/BEP 写入绕过 Operation 且 store 锁事务未覆盖写入；R-04 UI 双渲染路径/生产读草稿/预览 Mock；R-05 导出无安全门禁与基础设施；R-06 旧写入口调用者（e2e/前端/测试夹具）未清理；R-07 共享表达式内核归属未定；R-09 上游版本化缺失导致模块发布不可发布。

## 6. 是否存在工程边界问题？

**是。**

1. 共享表达式内核归属：`Operation.Domain/Rules` 仅 Operation/BEP/Workflow 可用，Query/Definition 无法引用；不裁决将迫使 D2/D3 重复实现（REM-001 冲突 A）。
2. Operation 事务内直接 SQL 写 `business_record`，与 BusinessData 校验/删除策略/规范化双实现（GAP-REM002-12）；mapping 元数据在独立连接写入。
3. Workflow/BEP store 的锁事务不覆盖实际写入（GAP-REM002-13），与 Operation 事务边界需端口契约。
4. `RuntimePageHost` 数据视图分支是事实上的第二渲染路径（GAP-UI-02），与 PCR-004 统一编译链目标冲突。
5. 陈旧构建产物 `BusinessModule.*.dll` 无源码（GAP-UI-15），影响基线可信度。
6. 旧写入口仍被 e2e/前端/测试夹具调用（GAP-REM002-11），与"写入口默认禁用"策略不一致。

## 7. 是否存在未批准的协议变更？

**是。54 个变更点全部 `PROPOSED`，0 个已批准。** 见 `PROTOCOL-REGISTER.md` / `PROTOCOL-CHANGE-LOG.md`。此外 D0 既有 `protocol-changes/PCR-001～004` 仍为未批准提案，与整改任务书已实施的 PCR-001～004 编号存在互换，需 D1 在 R1 统一编号。

## 8. 是否存在依赖 Mock 的验收？

- 当前基线验收（PCR-001～004）均为真实 PostgreSQL 18 集成测试 + vitest，无 Mock 依赖。
- 现存 Mock 风险：`UiDefinitionStore.CompilePreview` 返回 `mock:true`（GAP-UI-10/11），C 层预览未走真实编译；本轮 R0 未新增任何 Mock 验收。
- 剩余能力（计算字段/导出/模块发布/UI 适配）无实现，不存在以 Mock 冒充完成的情况；其验收必须按任务书要求使用真实 PG/真实文件/真实浏览器。

## 9. D1 是否具备开始开发的条件？

**否。** D1 契约工作需在以下条件满足后才能启动：① 负责人批准 R0 结论并裁决 D1–D8（`GATE-REPORT.md` §7）；② 完成 Gate R1 协议冻结（含契约测试与正负向量）；③ 提交并经批准的 D1 `IMPLEMENTATION-PLAN.md`（当前未启动）。在此之前任何编码均违反任务书 §3.4。

---

## 结论

**`NOT_READY`** — 调查充分、证据可核、方案未发现第二套体系提案；但协议未冻结、P0/P1 未关闭、工程边界待裁决、实现与独立 QA 未开始。Phase D 正式启动须先完成 Gate R1→R4，且 `FINAL-READINESS-REPORT` 需在 R4 前重写为 `READY` 或 `READY_WITH_APPROVED_LIMITATIONS` 并经项目负责人确认。
