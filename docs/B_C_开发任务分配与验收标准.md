# form9 阶段 B / 阶段 C 开发任务分配与验收规范

-   文档编号：FORM9-ROADMAP-BC-001
-   版本：1.0.0
-   基线：Gitee `lucas-dxg/form9`，`master` 分支；A-1/A-2/A-3 已完成基线
-   用途：交由 Flash 大模型及其子 Agent 按任务包实施
-   原则：协议优先、任务隔离、可独立验收、禁止越界修改

------------------------------------------------------------------------

# 0. 执行前声明

本文档是阶段 B、C 的实施任务基线。它不是授权 Agent
自由重新设计平台的提示词。Agent
必须先核对仓库现状，再按本文档生成任务包和实施代码。

## 0.1 已知基线

  ----------------------------------------------------------------------------------------------------------------------------------
  子阶段                  契约                                                         已完成能力
  ----------------------- ------------------------------------------------------------ ---------------------------------------------
  A-1                     `definition-contract/1.0.0`                                  Application、Entity、Field、Relationship
                                                                                       定义、Schema/语义校验、定义仓库、版本与发布

  A-2                     `business-data-contract/1.0.0`                               PostgreSQL + JSONB、Storage Mapping、动态
                                                                                       CRUD、关系/主从数据、乐观并发

  A-3                     `authorization-contract/1.0.0`、`bqm-query-contract/1.0.0`   主体认证、PDP、RecordScope、字段权限、BQM
                                                                                       校验/编译/执行、聚合查询
  ----------------------------------------------------------------------------------------------------------------------------------

A-3 仓库验收报告记录：28 个工程构建通过，0 Warning/0 Error，1,282
项测试通过，0 失败、0 跳过。此数字是历史基线，不代表 B/C
完成后的测试总数。

## 0.2 固定技术与架构约束

1.  后端以仓库现有 `.NET 10`、ASP.NET Core、Npgsql、PostgreSQL
    为准；不要擅自升级框架或引入 ORM。
2.  前端采用 Vue 3 + TypeScript；前端不得访问数据库。
3.  PostgreSQL 是持久化数据库；业务记录沿用 A-2 JSONB 与投影/关系机制。
4.  第一阶段采用模块化单体 +
    Worker；逻辑模块独立，不要求每个模块成为微服务。
5.  跨模块只能依赖正式 Contracts/Abstractions，不得引用其他模块
    Infrastructure、私有类或私有表。
6.  单实例服务一个组织；不引入多租户、tenant_id、租户控制平面。
7.  金额、数量使用 Decimal；禁止以 binary float/double 作为财务事实。
8.  错误码稳定，不能依赖中文 message 进行客户端分支。
9.  正式业务写入只能经 Operation；UI、API、Workflow、AI 均不得绕过
    Operation 直接改业务字段。
10. 不执行任意 SQL、任意 C#、任意 JavaScript、任意 Vue
    源码、eval、反射或不受控动态导入。

## 0.3 A1/A2/A3 冻结红线

除非主控 Agent 提交明确的兼容性变更提案并经项目负责人批准，否则：

-   不修改 `definitions/**` 中已冻结的 A-1/A-3 Schema。
-   不修改 `database/migrations/001*` 至 `004*`。
-   不修改 `Modules/Definition/**`、`Modules/BusinessData/**`
    的既有实现。
-   不修改 `Authorization.Contracts/**`、`Query.Contracts/**` 及其公共
    Abstractions。
-   不修改 A-1/A-2/A-3 既有契约语义、错误码和 API 行为。
-   不得为实现 B/C 而在 A 模块中添加"临时方便接口"。
-   发现上游契约缺口时，停止依赖该缺口的实现，提交
    `Contract Change Proposal`，不得自行改动。

允许新增 B/C 模块、迁移、契约和 API
接入，但必须保持既有调用方兼容，并通过全量回归测试。

## 0.4 Agent 执行总规则

每个任务必须提供：

-   `task_id`、目标、Owner、依赖任务、基线契约版本。
-   `read_first`：精确到文件的必读清单。
-   `scope.allowed_paths`：允许修改的路径。
-   `scope.forbidden_changes`：明确禁止修改的路径/行为。
-   `deliverables`：代码、契约、Schema、迁移、测试、文档。
-   `verification_commands`：可复制执行的真实命令。
-   `acceptance`：可自动化验证的 Given/When/Then 或明确断言。
-   `change_manifest`：逐文件说明变更原因、影响和测试结果。

Agent
开始编码前先输出实施计划；涉及契约的任务必须先提交契约草案并等待主控确认。任务完成后必须提供真实命令输出，不能只声称"测试通过"。

------------------------------------------------------------------------

# 1. 阶段 B：业务行为与 Operation Runtime

## 1.1 阶段目标

实现受控业务操作执行能力，使平台能够基于已发布的业务定义执行正式业务行为，并保证授权、前置条件、规则、并发、事务、幂等、审计和事件的一致性。

B 阶段分为两个层次：

-   **B 核心闭环**：Operation Definition + 同步单聚合执行 +
    事务/幂等/审计/Outbox。
-   **B 扩展闭环**：BEP 受控执行图 + Workflow 长流程 + HumanTask +
    Wait/EventWait + 补偿/人工恢复。

不得把两层一次性揉成一个大型引擎。先通过 B 核心闭环，再逐步增加
BEP/Workflow。

## 1.2 B 阶段明确不做的内容

-   不实现任意脚本执行器。
-   不实现通用 BPMN 全量兼容。
-   不实现无限循环、任意递归或任意动态代码。
-   不把跨系统副作用伪装成数据库事务。
-   不在本阶段实现完整企业集成连接器市场。
-   不实现复杂的可视化流程设计器；该能力属于后续 Designer 扩展。
-   不允许 UI 直接调用 A-2 CRUD 来完成正式业务状态变更。
-   不自动推断业务审批规则、金额阈值、权限或补偿策略。

## 1.3 B 模块建议工程边界

具体目录必须先核对仓库工程命名和现有
`Modules/Authorization`、`Modules/Query`
结构；以下为目标边界，不得为了匹配名称而大规模搬迁既有代码。

``` text
Modules/
  Operation/
    Operation.Contracts/
    Operation.Domain/
    Operation.Application/
    Operation.Infrastructure/
  Workflow/
    Workflow.Contracts/
    Workflow.Domain/
    Workflow.Application/
    Workflow.Infrastructure/
  Rules/                       # 若规则能力本阶段落地
    Rules.Contracts/
    Rules.Domain/
    Rules.Application/
    Rules.Infrastructure/
```

模块依赖方向：

-   Contracts：只放跨模块 DTO、接口、错误码、版本常量。
-   Domain：纯领域模型、状态机、值对象，不引用 Infrastructure。
-   Application：用例编排，只依赖本模块 Domain/Contracts 和上游公开
    Abstractions。
-   Infrastructure：数据库、持久化、Worker、外部适配实现。
-   `Platform.Api` 只负责认证上下文、HTTP
    映射、依赖装配，不写业务执行逻辑、不直接访问 Npgsql。

Operation 可以消费 Definition、BusinessData、Authorization、Query
的公开接口；Workflow 消费 Operation 的公开接口。上游模块不得反向依赖
Operation/Workflow。

## 1.4 B-0：契约、领域模型与状态机冻结

**目标：** 在任何执行引擎编码前冻结 Operation/BEP/Workflow
的语言无关契约和核心语义。

### 任务分配

  ----------------------------------------------------------------------------------------------
  任务              Owner             工作内容                                 依赖
  ----------------- ----------------- ---------------------------------------- -----------------
  B0-01             Protocol Agent    Operation Definition JSON                无
                                      Schema、样例、版本规则                   

  B0-02             Protocol Agent    Operation Request/Result、Execution      B0-01
                                      Context、Error Contract                  

  B0-03             Domain Agent      Operation                                B0-01/02
                                      生命周期、执行状态、失败分类、幂等语义   

  B0-04             Protocol Agent    BEP DAG Schema、节点                     B0-01
                                      ABI、表达式/引用规则                     

  B0-05             Protocol Agent    Workflow Definition/Instance/Task/Wait   B0-04
                                      契约                                     

  B0-06             Test Agent        契约兼容测试、正反样例和跨模块测试骨架   B0-01\~05

  B0-07             主控 Agent        契约审查、ADR、版本冻结和任务包生成      全部
  ----------------------------------------------------------------------------------------------

### Operation Definition 最低字段

Operation 定义至少表达：

-   `operation_id`、`version`、`name`、`description`。
-   `target`：目标聚合/实体及定位方式。
-   `input_schema`、`output_schema`。
-   `preconditions`：执行前条件。
-   `authorization`：所需能力/资源动作，不由客户端传入最终授权结论。
-   `invariants`：业务不变量。
-   `rules`：引用已发布规则及版本。
-   `state_transitions`：允许的状态变化。
-   `transaction_policy`：事务边界声明。
-   `concurrency_policy`：版本/ETag/状态并发策略。
-   `idempotency_policy`：是否要求幂等键、作用域和保留期。
-   `effects`：领域内变更和待发外部副作用声明。
-   `domain_events`：事件类型和载荷 Schema。
-   `audit_policy`：审计字段和敏感信息策略。
-   `failure_policy`：业务拒绝、技术失败、结果未知的语义。
-   `compensation_policy`：可逆/可补偿/人工恢复声明。

Schema 不允许 `additionalProperties`
无约束地接收未知字段；所有引用必须可解析并校验版本。

### 核心状态语义

Operation 执行结果至少区分：

-   `Succeeded`：业务操作成功且事务已提交。
-   `Rejected`：业务条件不满足，属于确定的业务结果，不等同系统故障。
-   `Failed`：确定的技术失败，事务未产生已提交的业务效果。
-   `OutcomeUnknown`：无法确认外部副作用是否已发生；不得盲目重试。
-   `InProgress`：相同幂等键的执行仍在处理中。

### B-0 验收标准

1.  Operation Schema
    对正常、缺字段、未知字段、错误类型、非法版本、非法引用均有测试。
2.  同一 Schema 由 .NET 实现和 TypeScript 测试消费者解析，语义一致。
3.  Operation Definition 与运行实例/执行记录明确分离。
4.  所有状态、失败分类、幂等冲突和并发冲突有稳定错误码。
5.  事务边界和外部副作用边界有明确文字定义及测试向量。
6.  BEP 图禁止隐式循环；显式循环必须声明退出条件和最大迭代数。
7.  HumanTask、Wait、EventWait 的超时、取消和恢复语义已定义。
8.  生成 ADR、JSON Schema、OpenAPI/Event 样例、Contract Tests。
9.  未通过契约评审不得开始 B-1/B-2 的并行实现。

## 1.5 B-1：Operation 基础执行器（同步单聚合）

**目标：** 完成一个同步、单聚合、单数据库事务内的正式业务操作。

### 任务分配

  --------------------------------------------------------------------------------------------------------------------------
  任务              Owner             工作内容                             允许范围建议
  ----------------- ----------------- ------------------------------------ -------------------------------------------------
  B1-01             Operation Domain  Operation Definition                 `Modules/Operation/Operation.Domain/**`
                    Agent             模型、解析、版本引用                 

  B1-02             Operation App     执行上下文、执行管线、结果模型       `Modules/Operation/Operation.Application/**`
                    Agent                                                  

  B1-03             Operation Infra   执行记录、幂等记录、持久化接口实现   `Modules/Operation/Operation.Infrastructure/**`
                    Agent                                                  

  B1-04             API Agent         Operation HTTP Endpoint              `src/backend/Platform.Api/**` 中指定新文件
                                      和统一错误映射                       

  B1-05             Test Agent        Domain/Application/PG 集成测试       `tests/Operation.*Tests/**`

  B1-06             Integration Agent A1/A2/A3 公开接口装配与端到端测试    指定 DI/集成测试文件
  --------------------------------------------------------------------------------------------------------------------------

目录名称必须以仓库现有实际结构为准。主控 Agent 应在任务 YAML
中给出准确路径，不得让子 Agent 自行扩大目录权限。

### 执行管线（顺序不可随意调整）

1.  创建服务端 Execution Context。
2.  从可信服务端上下文获取 Principal；不得信任客户端传入的
    user/department/role。
3.  解析并锁定 Operation Definition 的精确版本。
4.  解析目标聚合和必要业务数据。
5.  调用 A-3 授权能力进行操作授权。
6.  检查前置条件。
7.  检查并发版本/ETag。
8.  读取并执行已发布规则；规则只按定义的 evaluation phase 执行。
9.  执行领域操作和不变量检查。
10. 写入业务数据、状态变更和必要流水。
11. 写入审计记录。
12. 在同一数据库事务中写入 Outbox 事件。
13. 提交事务。
14. 返回结构化结果和 correlation id。

若步骤 5\~12
任一步失败，必须按事务策略回滚。不能在事务提交前发送不可回滚的外部通知。

### 必须实现的能力

-   只执行已发布且版本明确的 Operation。
-   输入、输出 Schema 校验。
-   服务端授权；授权失败默认拒绝。
-   前置条件和状态转换校验。
-   并发冲突处理。
-   单事务内业务数据 + 审计 + Outbox 原子提交。
-   幂等记录。
-   稳定错误响应。
-   correlation id 和可追踪执行记录。
-   禁止直接接收 SQL、C# 代码、脚本或表达式字符串并执行。

### 幂等规则

-   相同 `idempotency_key` + 相同 `operation_id/version` +
    相同规范化输入 hash：返回已有执行结果，不重复产生副作用。
-   相同 key 但 Operation 不同：拒绝。
-   相同 key 但输入 hash 不同：拒绝，使用稳定冲突错误码。
-   相同 key 对应执行仍在进行：返回 `InProgress` 或明确的处理中响应。
-   幂等记录必须有唯一约束，不能只依赖进程内字典。
-   并发双提交必须只有一个执行获得成功提交权。

### B-1 验收标准

1.  未发布 Operation 不可执行。
2.  输入 Schema 不合法时拒绝，业务数据无变化。
3.  无授权时拒绝，业务数据、审计和 Outbox 均无部分写入。
4.  前置条件失败返回 `Rejected`，不记作技术异常。
5.  状态机不允许的转换被拒绝。
6.  并发版本不匹配返回明确冲突，不能覆盖其他用户修改。
7.  同 key 同输入连续提交 2 次，只产生 1 次业务变更、1 组审计/事件。
8.  同 key 不同输入必须拒绝。
9.  并发 20 个相同幂等请求，最多一个真正执行，其他请求得到相同结果或
    InProgress。
10. 在业务写入后、审计写入前、Outbox
    写入前、事务提交前注入故障，均不得留下部分提交。
11. 不出现 Operation/Application 对 Npgsql 的直接依赖；数据库访问仅在
    Infrastructure。
12. 全部测试通过，A1/A2/A3 原有测试零回归。

## 1.6 B-2：规则、状态转换、审计和 Outbox 可靠性

**目标：** 使 Operation
具备可解释的业务规则执行、完整审计和可靠事件投递。

**范围限定：** 本任务只实现 Operation
所必需的最小表达式子集、规则版本引用和 Outbox
投递基础设施，不等于完成独立的完整 Rules/Decision 系统或
Event/Task/Notification
系统。决策表全套能力、定时自动化、通知渠道、事件订阅管理和企业级事件编排应另立阶段任务；不得借
B2 擅自扩展。

### 任务分配

  ---------------------------------------------------------------------------------------
  任务                    Owner                   工作内容
  ----------------------- ----------------------- ---------------------------------------
  B2-01                   Rules Agent             受限类型化表达式 AST 与类型检查

  B2-02                   Rules Agent             表达式解释执行、函数白名单、资源预算

  B2-03                   Operation Agent         Rule 引用、执行阶段、规则结果接入
                                                  Operation

  B2-04                   Operation Agent         状态转换 Guard 与不变量执行

  B2-05                   Audit Agent             审计持久化、查询模型和敏感字段处理

  B2-06                   Event Agent             Outbox
                                                  Dispatcher、重试、租约、死信/失败处置

  B2-07                   Test Agent              故障注入、规则一致性和事件可靠性测试
  ---------------------------------------------------------------------------------------

### 规则引擎红线

-   表达式采用受限类型化 AST；CEL
    只能作为候选实现，不能未经评审直接引入。
-   表达式是纯函数，不执行 IO、网络、文件、数据库写入或任意代码。
-   明确 `Missing`、`Null`、`Unknown` 的语义。
-   Decimal 精度、舍入、溢出、币种/单位规则必须固定。
-   函数必须白名单注册，且有深度、节点数、执行时间等资源预算。
-   规则版本不可原地修改；Operation 必须锁定使用的规则版本。
-   UI Preview 只能提供体验反馈，服务端 Operation 才是最终裁决。

### Outbox 要求

-   Outbox 与业务变更处于同一数据库事务。
-   Dispatcher 使用租约/锁避免多 Worker 同时处理同一条记录。
-   事件投递采用至少一次语义；消费者必须支持幂等。
-   失败重试只针对可重试错误，采用有上限的退避策略。
-   达到上限后进入可观测的失败/死信状态，保留诊断信息。
-   不能声称数据库事务与外部系统形成了分布式原子事务。

### B-2 验收标准

1.  类型不匹配的表达式在发布/编译阶段被诊断，不在运行时静默转换。
2.  Null/Missing/Unknown 的真值表有完整单测。
3.  表达式不能调用任意文件、网络、反射或动态代码。
4.  资源超限有稳定错误码，不导致进程失控。
5.  同一 Operation 锁定的规则版本可从审计中还原。
6.  非法状态转换被拒绝；合法转换在并发下只成功一次。
7.  审计记录包含操作者、组织上下文、目标对象、Operation
    版本、结果、时间、correlation id；敏感值按策略脱敏。
8.  审计失败时，若策略要求强审计，则业务事务必须失败回滚。
9.  Outbox 记录与业务变更原子提交。
10. Dispatcher 崩溃重启后可继续投递，不丢失已提交事件。
11. 重复投递不会造成消费者重复业务效果。
12. 不可重试错误不会无限重试；达到重试上限后可检索和人工处置。

## 1.7 B-3：BEP 受约束执行图

**目标：**
将多个已定义能力组织为受约束的业务执行计划，不构造任意脚本引擎。

### 首期节点范围

-   `Read`
-   `Compute`
-   `Operation`
-   `Decision`
-   `Parallel`
-   `Join`
-   `End`

第二批节点：

-   `HumanTask`
-   `Wait`
-   `EventWait`
-   `SubProcess`
-   `Compensation`

首期不要求所有节点一次性实现。每个节点必须有明确输入/输出
Schema、错误语义、超时和资源预算。

### 任务分配

  任务    Owner               工作内容
  ------- ------------------- -----------------------------------------
  B3-01   Protocol Agent      BEP Definition Schema、节点 ABI、图约束
  B3-02   Domain Agent        DAG 校验、拓扑关系、循环/Join 语义
  B3-03   Runtime Agent       Read/Compute/Decision/End 节点
  B3-04   Runtime Agent       Operation 节点及上下文映射
  B3-05   Runtime Agent       Parallel/Join 与失败传播
  B3-06   Persistence Agent   BEP 执行实例、节点执行记录、恢复点
  B3-07   Test Agent          图校验、并行、恢复、超时和故障测试

### BEP 执行规则

-   执行图必须通过静态校验后才能发布。
-   所有节点 ID 唯一；引用边必须存在；输入输出类型必须兼容。
-   禁止隐式循环；显式循环必须声明退出条件和最大迭代次数。
-   并行节点必须声明 Join 策略，禁止隐含"全部完成"或"任一完成"的歧义。
-   每个节点执行有独立状态、开始/结束时间和诊断。
-   Operation 节点必须调用 B-1 的正式执行接口。
-   节点重试不得绕过 Operation 幂等机制。
-   长执行必须持久化检查点，进程重启后从安全检查点恢复。
-   结果未知时不得盲目重新执行有外部副作用的节点。

### B-3 验收标准

1.  环、悬空节点、重复节点 ID、不可达节点按规则拒绝或给出诊断。
2.  节点输入输出类型不匹配时不能发布。
3.  DAG 执行顺序确定且可复现。
4.  Decision 分支只允许走声明的边。
5.  Parallel/Join 的全部策略有测试，失败传播结果明确。
6.  任一节点失败时，执行实例状态准确，已完成节点不被无条件重复执行。
7.  Operation 节点重复恢复时不会产生重复业务副作用。
8.  进程被终止后，重启可从持久化状态恢复。
9.  节点超时和全局执行预算生效。
10. BEP 执行轨迹可按实例 ID 查询和诊断。

## 1.8 B-4：Workflow Runtime 与 HumanTask

**目标：** 支持跨时间、等待外部事件和人工参与的业务流程。

### 任务分配

  任务    Owner                    工作内容
  ------- ------------------------ ----------------------------------------
  B4-01   Protocol Agent           Workflow Definition/Instance/Task 契约
  B4-02   Workflow Domain Agent    Workflow 状态机、版本锁定和迁移规则
  B4-03   Workflow Runtime Agent   启动、暂停、恢复、取消和终止
  B4-04   HumanTask Agent          任务分配、候选人、认领、转交、完成
  B4-05   Workflow Runtime Agent   Timer/Wait/EventWait 与超时
  B4-06   Authorization Agent      人工任务读取/认领/处理授权接入
  B4-07   Test Agent               多角色审批、并发认领、超时、恢复测试

### HumanTask 最低字段

-   task id、workflow instance id、节点 id。
-   标题、说明、业务对象引用。
-   assignee、candidate users/groups。
-   due_at、SLA、优先级。
-   输入 Schema、完成结果。
-   状态：Pending、Claimed、Completed、Rejected、Cancelled、Expired。
-   创建/认领/完成时间、操作者和审计引用。

### Workflow 规则

-   Definition 与 Instance 分离。
-   实例启动时锁定 Workflow Definition 版本。
-   已运行实例不能因 Definition 发布新版本而自动改变行为。
-   版本迁移必须是显式操作，先验证兼容性并审批。
-   HumanTask 的认领、完成、转交都必须重新做服务端授权。
-   两人同时认领同一任务时只能有一个成功。
-   Wait/Timer/EventWait 必须可持久化、可恢复、可超时。
-   取消流程必须定义已完成副作用如何处理。
-   Compensation 是一个新的业务 Operation，不等同数据库 rollback。
-   补偿失败进入 ManualRecovery，不可静默忽略。

### B-4 验收标准

1.  Workflow 启动后记录并锁定 Definition 版本。
2.  发布新版本不改变旧实例的执行路径。
3.  非候选人不能认领任务；无权限人员不能完成任务。
4.  并发认领只有一个成功。
5.  完成任务必须校验输入 Schema 和当前任务状态。
6.  已完成/已取消任务不能再次完成。
7.  到期任务按定义进入 Expired 或触发超时路径。
8.  服务重启后 Timer/Wait/EventWait 状态不丢失。
9.  事件重复到达不会重复推进流程。
10. 补偿执行失败进入人工恢复队列，并保留原始失败和补偿诊断。
11. 流程迁移没有显式批准不得执行。
12. 流程轨迹能够追踪到 Operation 执行记录、审计和事件。

## 1.9 B-5：B 阶段集成与发布验收

### 贯穿业务样例

使用销售订单作为唯一标准验收场景：

1.  读取已发布的 Customer、Product、SalesOrder、SalesOrderItem 定义。
2.  创建订单草稿。
3.  执行计算金额 Operation。
4.  校验库存/价格等已明确配置的业务规则（不得臆造规则阈值）。
5.  提交订单 Operation，状态 Draft → Submitted。
6.  启动审批 Workflow。
7.  审批人认领 HumanTask。
8.  审批通过后调用批准 Operation，状态 Submitted → Approved。
9.  审批拒绝则调用拒绝 Operation，状态 Submitted → Rejected。
10. 验证审计、Outbox、幂等、授权和查询结果。

### B 阶段全量验收门禁

-   `dotnet build LowCodePlatform.sln --no-incremental`：0 Warning、0
    Error。
-   `dotnet test LowCodePlatform.sln`：所有测试通过，0 失败、0
    跳过（环境守卫测试除外，但验收环境必须提供 PG 连接）。
-   PostgreSQL 集成测试必须真实执行，不能只跑 Mock。
-   A1/A2/A3 既有测试必须全部通过。
-   关键事务路径必须有故障注入测试。
-   所有新契约都有 Schema 和兼容测试。
-   所有迁移可重复执行或具备明确的一次性迁移控制。
-   不允许引入 ORM、任意 SQL 拼接或未经批准的 NuGet 依赖。
-   安全审计确认不存在客户端自报身份、越权执行、字段权限绕过。
-   提交 B 阶段验收报告、Change Manifest、ADR、已知限制清单。

**B 阶段 GO 条件：** B-1 的同步单聚合闭环必须完整通过；BEP/Workflow
若未完成，不得宣称 B 全阶段完成。可以按已验收子阶段标记进度，但 C
的交互集成必须只依赖已冻结的 Operation API。

------------------------------------------------------------------------

# 2. 阶段 C：UI Runtime 与可视化设计器

## 2.1 阶段目标

构建 Vue 3 + TypeScript 的元数据驱动应用体验层。UI Runtime 消费 UI
Definition 和服务端授权后的数据/能力，生成 PC 与手机页面；Designer
负责创建、编辑、校验和预览 UI Definition。

C 阶段必须把以下内容分开：

1.  UI Definition：语言无关、可持久化的页面描述。
2.  UI Render Plan：服务端/编译器验证后供 Renderer 消费的安全执行计划。
3.  Component Registry：受控组件清单、版本和属性 Schema。
4.  Vue3 Renderer：只解释受控 Render Plan，不执行任意源代码。
5.  Designer：生成 UI Definition 的编辑器，不直接生成任意 Vue 组件代码。

## 2.2 C 阶段不做的内容

-   不生成或执行 AI 编写的 Vue SFC/JavaScript。
-   不使用 eval、Function、任意动态 import。
-   不允许 UI 直接连接 PostgreSQL。
-   不允许 UI 自己实现授权判断并将其作为安全边界。
-   不允许按钮直接调用 A-2 CRUD 来修改正式业务状态。
-   不实现任意像素定位、任意动画编辑、复杂 3D。
-   第一版不实现 CRDT 实时协同编辑。
-   不允许自定义组件直接访问数据库、任意 SQL、任意业务写入或任意文件。
-   不将页面布局与某个业务实体硬编码绑定。

## 2.3 C 模块建议工程边界

``` text
src/frontend/
  app-shell/
  ui-runtime/
    renderer/
    component-registry/
    data-adapters/
    interaction-runtime/
    responsive/
  designer/
    workbench/
    structure-tree/
    canvas/
    property-panel/
    command-history/
    validation/
    preview/
  shared/
    contracts/
    api-client/
    design-tokens/
    utilities/
```

若仓库当前没有前端工程，应由 C0 任务创建并补齐 package
scripts、TypeScript strict、lint、test、build、路由和 API
client。不能擅自改变后端解决方案结构。

## 2.4 C-0：UI 协议、组件 ABI 与前端工程基线

### 任务分配

  --------------------------------------------------------------------------------------
  任务                    Owner                   工作内容
  ----------------------- ----------------------- --------------------------------------
  C0-01                   Protocol Agent          UI Definition
                                                  Schema：Page/View/Layout/Interaction

  C0-02                   Protocol Agent          UI Render Plan 契约与编译诊断格式

  C0-03                   Protocol Agent          Component Manifest、Component
                                                  ABI、属性 Schema

  C0-04                   Frontend Foundation     Vue3/TS 工程、构建、测试、路由、API
                          Agent                   Client

  C0-05                   Backend Agent           UI Definition 读取/保存/校验 API
                                                  契约适配

  C0-06                   Test Agent              JSON Schema、ABI、TS 消费者契约测试

  C0-07                   主控 Agent              契约评审、版本冻结、任务包拆分
  --------------------------------------------------------------------------------------

### UI Definition 最低模型

-   Page：页面身份、标题、路由/导航元数据、版本。
-   View：可复用视图及数据上下文。
-   Information Model：页面使用的数据语义引用。
-   Layout Model：Stack、Grid、Flex 等受控布局树。
-   Interaction
    Model：触发器、条件、上下文映射、动作、结果处理、导航和反馈。
-   Context Model：当前用户/部门/记录/页面上下文的引用。
-   Presentation Model：主题、密度、显示规则和响应式覆盖。
-   Component Reference：组件 ID、版本、属性和子节点。
-   Data Binding：引用 BQM Query 或允许的只读数据源。
-   Command Binding：引用正式 Operation，不包含业务写入实现。

Page 与 View 必须分离；一个 Page 可以组合多个 View，一个 View
可复用到多个 Page。

### Component Manifest 最低字段

`component_id`、`version`、`author`、`package_hash`、`signature`、`permissions`、`capabilities`、`network_access`、`data_bindings`、`supported_runtime_abi`、`props_schema`。

### C-0 验收标准

1.  Page/View/Layout/Interaction 的 JSON Schema 固定并有正反样例。
2.  Render Plan 与原始 UI Definition 分离。
3.  组件 ABI 版本不匹配时拒绝加载，不降级为执行未知组件。
4.  未知组件属性、未知交互动作和非法绑定产生结构化诊断。
5.  TypeScript Consumer 能读取 .NET 生成的契约样例。
6.  前端 `typecheck`、`lint`、`test`、`build` 均有固定命令。
7.  API Client 统一处理认证、correlation id、错误码和超时。
8.  UI Definition 不包含任意可执行源码字段。

## 2.5 C-1：UI Runtime Renderer 与 Component Registry

### 任务分配

  ------------------------------------------------------------------------------------------------
  任务                    Owner                   工作内容
  ----------------------- ----------------------- ------------------------------------------------
  C1-01                   Runtime Agent           Render Plan 解析、校验、版本兼容

  C1-02                   Runtime Agent           组件注册表和组件解析

  C1-03                   Runtime Agent           Layout Renderer：Stack/Grid/Flex

  C1-04                   Runtime Agent           页面生命周期、上下文与错误边界

  C1-05                   Component Agent         L1
                                                  基础组件：文本、容器、按钮、输入、选择、日期等

  C1-06                   Component Agent         L2 数据组件：数据展示、字段、状态、空态、加载态

  C1-07                   Test Agent              Renderer 单测、快照/契约测试、安全测试
  ------------------------------------------------------------------------------------------------

### 首批组件分层

-   L1 基础
    UI：Text、Container、Button、Input、Select、DatePicker、Checkbox、Radio、Tabs、Dialog、Alert。
-   L2
    通用数据：FieldDisplay、DataList、Pagination、EmptyState、LoadingState、ErrorState。
-   L3
    企业业务：UserPicker、DepartmentPicker、ReferencePicker、StatusTag、MoneyDisplay、AttachmentReference（只实现已定义协议的部分）。
-   L4 专业领域：留待后续扩展，不纳入 C 阶段必须完成范围。

### Renderer 规则

-   只消费通过校验的 Render Plan。
-   组件只能从 Registry 加载。
-   属性必须通过 props Schema 校验。
-   不支持的 ABI/组件显示明确错误占位，不静默忽略。
-   页面异常应局部隔离，不能让一个组件错误导致整个应用崩溃。
-   Renderer 不做最终授权；服务端响应是安全事实来源。

### C-1 验收标准

1.  从固定 JSON Render Plan 渲染出页面，不需要手写业务页面组件。
2.  未知组件、ABI 不兼容、属性非法均被拒绝并可诊断。
3.  布局树非法、循环引用、超深节点树被拒绝。
4.  组件不允许执行任意脚本。
5.  组件异常有边界处理和可观测错误。
6.  所有组件有键盘可访问性、基本焦点状态和禁用状态。
7.  单元测试覆盖每个 L1 组件的正常/边界属性。
8.  Registry 只暴露已注册且版本兼容的组件。

## 2.6 C-2：动态列表、表单、详情和数据绑定

### 任务分配

  任务    Owner           工作内容
  ------- --------------- --------------------------------------
  C2-01   Data UI Agent   BQM Query Adapter、分页/排序/筛选
  C2-02   List Agent      ListDefinition、列、筛选、视图模式
  C2-03   Form Agent      FormDefinition、字段绑定、校验、布局
  C2-04   Form Agent      主从明细、分组、条件显示、默认值
  C2-05   Detail Agent    详情视图、关联视图、只读字段
  C2-06   Data UI Agent   加载、空、错误、权限不足、重试状态
  C2-07   Test Agent      与 A2/A3 API 的真实集成测试

### 列表最低能力

-   数据源引用 BQM Query，不允许自行拼接 SQL。
-   列定义：字段引用、标题、宽度策略、显示格式、排序能力。
-   筛选：只暴露 Query Schema 支持的操作符。
-   分页：使用服务端分页/游标语义，不在浏览器加载全量数据模拟分页。
-   支持表格和手机卡片视图；看板/树视图可以作为后续扩展。
-   行操作必须引用正式 Interaction/Operation 定义。
-   字段权限由服务端执行；UI 不能通过隐藏列替代授权。

### 表单最低能力

-   字段绑定到 Definition 中已存在的字段。
-   控件类型由字段类型和组件注册表共同决定。
-   必填、只读、禁用、默认值、条件显示、分组。
-   主从明细的增删行和局部校验。
-   服务端校验错误按字段路径定位显示。
-   缺少 If-Match/版本信息时按 A2 契约处理，不擅自覆盖。
-   草稿仅在有正式数据/API 契约时实现，不得另建私有存储绕过 A2。

### C-2 验收标准

1.  一个未硬编码的 Entity Definition 可以驱动动态列表和表单。
2.  列表分页、排序、筛选均由 BQM 服务端执行。
3.  UI 不会请求 Hidden/WriteOnly 字段来绕过字段权限。
4.  Masked 字段只展示服务端脱敏结果。
5.  主从表单能正确构造 A2 所要求的数据结构。
6.  服务端字段错误可映射到对应控件。
7.  乐观并发冲突有明确提示，不能静默覆盖。
8.  手机端列表能切换为适合窄屏的卡片呈现。
9.  加载、空数据、网络错误、权限拒绝、数据冲突均有明确状态。
10. 前端不直接访问数据库，也不引入第二套业务数据缓存事实来源。

## 2.7 C-3：Interaction Runtime 与 Operation 集成

**目标：** 所有按钮、菜单、行操作和表单提交均通过统一 Interaction
Runtime 调用正式能力。

### InteractionDefinition 最低结构

-   `interaction_id`、`trigger`。
-   `condition`：受限表达式引用，不是 JS。
-   `context`：允许读取的页面/记录/选择上下文。
-   `input_mapping`：将上下文映射到 Operation 输入。
-   `action`：Navigation、Selection、Input、Command、Presentation、Composition
    中的受控动作。
-   `result_handling`：成功/拒绝/失败/结果未知处理。
-   `navigation`：受控页面导航。
-   `feedback`：确认、加载、成功、警告等。
-   `error_handling`：错误码到反馈状态映射。
-   `permission_requirements`：展示提示，不代替服务端授权。

### 任务分配

  任务    Owner            工作内容
  ------- ---------------- -----------------------------------------
  C3-01   Protocol Agent   Interaction Schema 与动作 ABI
  C3-02   Runtime Agent    Trigger/Condition/Context/Input Mapping
  C3-03   Runtime Agent    Operation API Adapter
  C3-04   Runtime Agent    成功/拒绝/失败/处理中/结果未知反馈
  C3-05   Runtime Agent    Navigation/Selection/Presentation 动作
  C3-06   Test Agent       重复点击、超时、断网、结果未知测试

### C-3 验收标准

1.  所有正式业务按钮最终调用 B 的 Operation API。
2.  不存在通过 A2 CRUD 绕过 Operation 的业务状态修改入口。
3.  同一交互重复触发时，按 Operation 幂等规则处理。
4.  `Rejected` 显示业务原因，不显示成系统崩溃。
5.  `Failed` 提供可恢复反馈和 correlation id。
6.  `OutcomeUnknown` 明确告知结果待确认，不直接再次提交新操作。
7.  长耗时操作有 Loading/InProgress 状态。
8.  无权限操作由服务端拒绝，前端隐藏/禁用仅是辅助体验。
9.  Input Mapping 只能读取白名单上下文，不能访问任意对象或全局变量。
10. 未知 action type 必须拒绝，不得动态执行。

## 2.8 C-4：可视化设计器工作台

**目标：**
业务人员能够通过结构树、画布和属性面板设计页面与交互，产出正式 UI
Definition。

### 工作台布局

-   左侧：页面/视图/组件结构树。
-   中间：设计画布。
-   右侧：随选中对象变化的属性面板。
-   顶部：撤销、重做、预览、校验、保存。
-   底部：诊断列表、错误定位、警告。
-   业务人员模式：常用业务属性、向导化配置。
-   专业人员模式：高级布局、绑定、交互和组件属性。

### 任务分配

  任务    Owner              工作内容
  ------- ------------------ ------------------------------------
  C4-01   Designer Agent     Designer Document State 与选中模型
  C4-02   Designer Agent     结构树、添加/删除/复制/移动组件
  C4-03   Designer Agent     画布与拖放布局编辑
  C4-04   Designer Agent     动态属性面板与属性 Schema 表单
  C4-05   Designer Agent     DesignerCommand、增量 Patch
  C4-06   Designer Agent     Undo/Redo 命令历史
  C4-07   Validation Agent   实时诊断、错误定位、修复建议
  C4-08   Test Agent         编辑器状态、序列化往返和 E2E 测试

### 编辑模型红线

-   所有编辑行为转化为 `DesignerCommand`。
-   Command 产生增量 Patch，不直接随意改写底层定义对象。
-   Undo/Redo 基于命令历史。
-   保存必须带 `base_revision`。
-   冲突时返回显式冲突信息，不得静默覆盖服务器新版本。
-   第一版采用乐观并发、Change Set 和显式冲突处理，不引入 CRDT。
-   画布只是定义编辑器，不是最终运行时页面的另一套独立实现。

### C-4 验收标准

1.  用户可从空白 Page 添加 View、容器和基础组件。
2.  可在结构树中选择、移动、复制、删除组件。
3.  属性面板根据组件 Schema 动态生成。
4.  编辑结果可序列化为合法 UI Definition。
5.  保存后重新加载，结构和属性一致。
6.  Undo/Redo 可逆且不丢失其他节点修改。
7.  非法属性和非法绑定即时产生诊断。
8.  结构树、画布、属性面板三者状态一致。
9.  并发 revision 冲突时阻止覆盖并提供冲突信息。
10. 设计器不得把 Vue 源代码或 JavaScript 当作页面定义保存。

## 2.9 C-5：响应式、多端预览与设计质量

### 任务分配

  任务    Owner                 工作内容
  ------- --------------------- --------------------------------------------
  C5-01   Responsive Agent      断点、Stack/Grid/Flex 响应式规则
  C5-02   Responsive Agent      PC/手机布局覆盖和交互变化
  C5-03   Design System Agent   Design Tokens、密度和主题
  C5-04   Preview Agent         设计器预览模式与真实 Runtime 共用 Renderer
  C5-05   Validation Agent      溢出、不可见、空容器、点击区域等检查
  C5-06   Test Agent            PC/手机视口 E2E 测试

### 验收标准

1.  同一个业务定义可在 PC 和手机上运行。
2.  允许不同布局，但不允许业务语义分叉。
3.  响应式断点、内容优先级和交互变化有明确定义。
4.  手机无强制横向滚动（确实需要的专业表格除外，且必须有降级策略）。
5.  交互控件具备足够触控区域和焦点状态。
6.  设计器预览与生产 Runtime 使用同一 Renderer。
7.  设计质量检查至少覆盖：溢出、不可见组件、空容器、横向滚动、点击区域、对比度、表单密度、操作反馈。
8.  主题只影响 Presentation，不改变业务数据和 Operation 语义。

## 2.10 C-6：设计器保存、校验、预览与发布边界

C 阶段只负责 UI Definition
的设计、校验、保存和预览。应用整体编译/发布生命周期属于后续
Lifecycle/Release 阶段；不得在 C 阶段私自实现一套独立发布系统。

### 验收标准

1.  UI Definition 保存使用 revision/乐观并发。
2.  校验结果有错误、警告、信息三级或等价明确级别。
3.  错误包含稳定 code、路径、定位信息和诊断消息。
4.  无效定义不能进入可运行 Render Plan。
5.  Preview
    不执行真实业务副作用；需要演示操作时使用明确的测试数据/模拟模式。
6.  页面定义引用的 Entity、Query、Operation、Component
    均必须可解析且版本兼容。
7.  删除或升级组件时，能够识别引用它的页面并报告影响。
8.  不在此阶段实现 AI 自动改写并直接提交定义；AI 只能在后续以受限 Change
    Set 接入。

## 2.11 C-7：C 阶段纵向集成验收

以销售订单为贯穿样例，业务人员能够：

1.  创建销售订单列表页。
2.  创建销售订单详情页。
3.  创建销售订单录入表单。
4.  配置客户、商品和订单明细引用。
5.  配置列表筛选、排序和分页。
6.  配置金额展示和服务端校验反馈。
7.  配置"保存草稿"与"提交订单"交互；正式业务动作调用 Operation。
8.  配置审批任务入口；若 B Workflow 未通过验收，只允许对已冻结的
    HumanTask API 做 Mock/契约测试，不得假称端到端审批已完成。
9.  预览 PC 和手机布局。
10. 保存、重新加载并验证定义一致性。

### C 阶段全量验收门禁

-   前端 `typecheck`、`lint`、`test`、`build` 全部通过。
-   后端全量构建和测试通过。
-   B/A1/A2/A3 回归测试全部通过。
-   UI Definition/Render Plan/Component ABI 均有契约测试。
-   Playwright 或仓库认可的浏览器 E2E 覆盖核心用户路径。
-   安全检查证明无 eval、任意动态 import、任意脚本执行。
-   检查 UI 不直接访问数据库、不绕过
    Operation、不以客户端权限判断作为安全边界。
-   PC 和手机视口验收均通过。
-   输出 C 阶段验收报告、Change Manifest、ADR、已知限制。

------------------------------------------------------------------------

# 3. 多 Agent 波次与依赖关系

## 3.1 B 阶段推荐波次

  ----------------------------------------------------------------------------------------------------
  波次              并行任务                          进入条件                 波次出口
  ----------------- --------------------------------- ------------------------ -----------------------
  B-W0              B0-01\~B0-06                      A3 GO                    契约草案和测试向量

  B-W0-Review       B0-07                             W0 完成                  契约冻结

  B-W1              B1-01、B1-03、B1-05（测试骨架）   Operation Contract 冻结  Domain/Infra/测试骨架

  B-W2              B1-02、B1-04                      W1 接口已稳定            Application/API

  B-W3              B1-06、B1-05 完整集成             W1/W2 完成               Operation 核心闭环

  B-W4              B2-01、B2-02、B2-05、B2-06        B1 GO；各自契约冻结      Rule/Audit/Outbox

  B-W5              B2-03、B2-04、B2-07               W4 基础能力完成          规则和事务集成

  B-W6              B3-01、B3-02、B4-01、B4-02        B0 的 BEP/Workflow       图和流程模型
                                                      契约冻结                 

  B-W7              B3-03、B3-04、B3-06               B3 模型通过              BEP 基础节点

  B-W8              B3-05、B3-07                      W7 完成                  并行/Join/恢复

  B-W9              B4-03、B4-04、B4-05               Workflow 模型通过        Workflow/HumanTask

  B-W10             B4-06、B4-07                      W9 完成                  授权与可靠性验收

  B-W11             B-5 主控集成                      所有纳入范围的任务完成   B 阶段验收报告
  ----------------------------------------------------------------------------------------------------

禁止并行的情况：两个 Agent
同时修改同一契约、同一数据库迁移、同一事务边界或同一状态机语义。此类任务必须先由主控合并设计。

## 3.2 C 阶段推荐波次

  -------------------------------------------------------------------------------------------
  波次              并行任务                            进入条件            波次出口
  ----------------- ----------------------------------- ------------------- -----------------
  C-W0              C0-01\~C0-03、C0-04、C0-06          B Operation API     UI 契约和前端骨架
                                                        基本稳定；A3 GO     

  C-W0-Review       C0-05、C0-07                        W0 草案完成         UI 契约冻结

  C-W1              C1-01、C1-02、C1-07                 Render Plan/ABI     Renderer 核心
                                                        冻结                

  C-W2              C1-03、C1-04、C1-05、C1-06          W1 基础接口稳定     基础组件库

  C-W3              C2-01、C2-02、C2-03、C2-05          BQM/API 契约可用    列表/表单/详情

  C-W4              C2-04、C2-06、C2-07                 W3 完成             数据页面集成

  C-W5              C3-01\~C3-06                        Operation API 冻结  Interaction
                                                                            Runtime

  C-W6              C4-01、C4-05、C4-08                 UI Definition 冻结  编辑模型

  C-W7              C4-02、C4-03、C4-04、C4-06、C4-07   W6 接口稳定         设计器工作台

  C-W8              C5-01\~C5-06                        Renderer/Designer   多端预览
                                                        基本完成            

  C-W9              C-6、C-7 主控集成                   B/C 依赖能力已验收  C 阶段验收报告
  -------------------------------------------------------------------------------------------

C-W0
中前端工程骨架可以与后端契约草案并行，但不得提前固化未经评审的字段结构。

------------------------------------------------------------------------

# 4. 所有任务统一使用的 YAML 任务包模板

每个具体任务都必须生成独立 YAML 文件。以下模板是最低要求：

``` yaml
task_id: B1-02
title: Implement Operation Execution Pipeline
phase: B
wave: B-W2
owner: operation-application-agent

base:
  repository: lucas-dxg/form9
  branch: master
  required_contracts:
    - operation-contract/1.0.0
    - definition-contract/1.0.0
    - business-data-contract/1.0.0
    - authorization-contract/1.0.0
  baseline_commit: "<由主控从实际仓库读取并填写>"

read_first:
  - "<精确文件路径>"
  - "<精确文件路径>"

dependencies:
  - B0-07
  - B1-01

scope:
  allowed_paths:
    - "<精确允许目录或文件>"
  forbidden_changes:
    - definitions/**
    - database/migrations/001*
    - database/migrations/002*
    - database/migrations/003*
    - database/migrations/004*
    - Modules/Definition/**
    - Modules/BusinessData/**
    - Modules/Authorization/**
    - Modules/Query/**
    - "<其他任务拥有的目录>"

contracts:
  provides:
    - "<本任务实现的公开接口>"
  consumes:
    - "<本任务消费的公开接口>"
  must_not:
    - "引用其他模块 Infrastructure"
    - "绕过授权或 Operation"

deliverables:
  - implementation
  - unit_tests
  - integration_tests
  - contract_tests
  - change_manifest

acceptance:
  - id: B1-02-AC-01
    given: "请求没有可信 Principal"
    when: "执行 Operation"
    then: "拒绝执行，且无业务数据变更"
  - id: B1-02-AC-02
    given: "前置条件不满足"
    when: "执行 Operation"
    then: "返回 Rejected，不产生部分提交"

verification_commands:
  - "dotnet build LowCodePlatform.sln --no-incremental"
  - "dotnet test <指定测试工程>"

change_manifest:
  required: true
  path: "tasks/change-manifest-template.md"

stop_conditions:
  - "发现必须修改冻结契约"
  - "发现任务依赖未冻结"
  - "发现上游接口语义不明确"
  - "需要新增未批准 NuGet 包"
```

注意：`baseline_commit` 必须由主控读取当前仓库实际 HEAD
后填写，不能复制旧任务的提交号。每个任务的 `allowed_paths`
必须具体到当前仓库存在的路径；上面模板中的占位符不得直接派发。

------------------------------------------------------------------------

# 5. Flash 大模型统一执行 Prompt

以下内容可以作为 Flash 的固定系统任务说明，每次派发只替换任务文件名。

``` text
你是 form9 低代码平台的受约束软件工程 Agent。

你的任务是严格实现指定 YAML 任务包，不是重新设计平台。

【开始前】
1. 读取当前仓库 HEAD、工作区状态和指定任务文件。
2. 只阅读任务 read_first 指定的文件及完成任务所必需的直接依赖。
3. 核对任务依赖是否已完成、契约版本是否匹配。
4. 输出实施计划：拟修改文件、实现步骤、测试方法。
5. 若契约、状态机、事务边界或错误语义不明确，立即停止并报告，不得猜测。

【开发规则】
1. 只允许修改 scope.allowed_paths。
2. 严禁修改 scope.forbidden_changes。
3. 不得修改已冻结的 A1/A2/A3 契约、Schema、数据库迁移和模块实现。
4. 不得引用其他模块 Infrastructure、私有类、私有数据库表。
5. 跨模块通信只能使用正式 Contracts/Abstractions。
6. 不得擅自引入 ORM、任意 SQL、脚本执行器、eval、动态代码执行。
7. 不得擅自新增 NuGet/npm 依赖；如确实必要，先提交依赖变更提案。
8. 不得删除、跳过、注释或弱化测试来使测试通过。
9. 不得改变已有稳定错误码和 API 语义。
10. 金额和数量不得使用 double/float 作为业务事实。
11. 不得将 Mock 测试结果描述为 PostgreSQL 集成测试通过。
12. 不得自行扩展任务范围。

【完成要求】
1. 实现任务 deliverables 中全部内容。
2. 为 acceptance 每一项提供自动化测试或可复现的验收步骤。
3. 执行 verification_commands 并提供真实输出。
4. 检查 git diff，确认没有越界修改。
5. 生成 Change Manifest，逐文件说明变更。
6. 列出未完成事项、已知限制和风险。
7. 不得声称未执行的测试已经通过。

【停止条件】
一旦发现必须修改冻结契约、跨越任务目录、改变上游语义或需要未经批准的新依赖，停止编码，输出问题和最小化变更提案，等待主控批准。

最终输出：
- 任务完成状态
- 修改文件列表
- 契约变化（无变化也要明确写无）
- 测试命令和真实结果
- Acceptance 逐项结果
- Change Manifest
- 风险和遗留问题
```

------------------------------------------------------------------------

# 6. 主控 Agent 的职责与验收机制

主控 Agent
不应同时承担所有模块编码。其核心工作是控制契约、任务边界、集成顺序和质量门禁。

## 6.1 主控必须完成的工作

1.  从实际仓库读取 HEAD 和目录结构。
2.  对照本文档核验每个任务的 `allowed_paths`。
3.  将每项任务写成独立 YAML。
4.  冻结公共契约后才允许 Provider/Consumer 并行。
5.  每个 Agent 完成后审查 git diff 和 Change Manifest。
6.  对新增迁移做顺序、幂等性和升级/回滚审查。
7.  运行跨模块 Contract Tests。
8.  运行 PostgreSQL 真实集成测试。
9.  执行安全审查和故障注入。
10. 更新任务状态和验收报告。

## 6.2 任务状态

只允许以下状态：

-   `DRAFT`：任务草案。
-   `READY`：依赖、契约和目录范围均已确认。
-   `IN_PROGRESS`：正在实施。
-   `BLOCKED`：依赖或契约问题阻塞。
-   `IMPLEMENTED`：代码完成，但未验收。
-   `VERIFIED`：自动化验收通过。
-   `REJECTED`：越界或不符合标准，退回。
-   `ARCHIVED`：验收报告完成并归档。

Agent 自己不得将任务从 `IMPLEMENTED` 标记为
`VERIFIED`；必须由主控执行验收。

## 6.3 一票否决项

出现以下任意情况，任务直接退回：

-   修改未授权目录。
-   修改 A1/A2/A3 冻结文件。
-   跨模块引用 Infrastructure。
-   绕过授权或正式 Operation。
-   使用任意 SQL/代码执行。
-   引入未经批准的依赖。
-   测试被删除、跳过、注释或弱化。
-   关键事务路径没有故障测试。
-   幂等只在内存实现。
-   结果未知时盲目重试外部副作用。
-   UI 直接写业务数据。
-   UI 执行任意生成的 JS/Vue 代码。
-   将 Mock 结果冒充真实集成测试。

------------------------------------------------------------------------

# 7. 最终项目级验收：销售订单端到端闭环

B、C
完成后，不以"每个模块单独通过"作为平台完成的判据。必须进行一次真实纵向集成。

## 7.1 标准业务链路

``` text
业务定义
  Customer / Product / SalesOrder / SalesOrderItem
        |
        v
定义校验与发布（A1）
        |
        v
动态数据存储与 CRUD（A2）
        |
        v
查询与授权（A3）
        |
        v
Operation 执行业务操作（B）
        |
        +----> 审计
        |
        +----> Outbox / Domain Event
        |
        v
Workflow / HumanTask（B）
        |
        v
UI Runtime / Designer（C）
        |
        v
PC 浏览器 + 手机浏览器
```

## 7.2 必须通过的场景

1.  管理员建立销售订单应用定义。
2.  创建客户、商品、订单和订单明细。
3.  发布定义。
4.  普通用户登录并在有效部门上下文中工作。
5.  用户创建订单草稿。
6.  用户查询订单列表、筛选、排序和查看详情。
7.  系统计算订单金额，Decimal 精度正确。
8.  用户提交订单，Operation 检查权限、状态、规则和并发。
9.  提交成功后产生审计和 Outbox 事件。
10. 审批人收到待办并认领。
11. 审批通过或拒绝，Operation 完成状态转换。
12. 未授权用户不能查看或操作不属于其数据范围的订单。
13. Hidden/WriteOnly 字段不泄漏，Masked 字段按策略脱敏。
14. 重复提交不会产生重复副作用。
15. 并发更新产生冲突，不丢失更新。
16. 服务进程在流程等待期间重启，流程可恢复。
17. 同一页面在 PC 和手机上均可使用。
18. 修改页面布局不改变业务定义、业务数据和 Operation 语义。
19. 发布新定义版本后，历史执行和历史流程仍可追溯原版本。
20. 对关键失败路径进行故障注入，验证事务、幂等和恢复。

## 7.3 最终 GO 条件

-   A1/A2/A3/B/C 的契约测试全部通过。
-   所有后端工程 0 Warning、0 Error。
-   所有前端类型检查、Lint、单元测试、构建通过。
-   PostgreSQL 集成测试真实执行。
-   销售订单完整链路通过。
-   PC 和手机端核心场景通过。
-   越权、并发、重复请求、事务失败、进程重启场景通过。
-   所有任务都有 Change Manifest。
-   所有新增契约都有版本和兼容性检查。
-   所有已知限制均登记，不允许隐瞒未完成能力。

------------------------------------------------------------------------

# 8. 建议写入仓库的文件结构

``` text
tasks/
  README.md
  change-manifest-template.md
  B/
    README.md
    B0-01-operation-definition-contract.yaml
    B0-02-operation-execution-contract.yaml
    B0-03-operation-state-and-idempotency.yaml
    B0-04-bep-contract.yaml
    B0-05-workflow-human-task-contract.yaml
    B0-06-contract-tests.yaml
    B0-07-contract-review.yaml
    B1-01-operation-domain.yaml
    B1-02-operation-application.yaml
    B1-03-operation-infrastructure.yaml
    B1-04-operation-api.yaml
    B1-05-operation-tests.yaml
    B1-06-operation-integration.yaml
    ... 
  C/
    README.md
    C0-01-ui-definition-contract.yaml
    C0-02-render-plan-contract.yaml
    C0-03-component-abi.yaml
    C0-04-frontend-foundation.yaml
    C0-05-backend-ui-api.yaml
    C0-06-ui-contract-tests.yaml
    C0-07-contract-review.yaml
    C1-01-render-plan-parser.yaml
    C1-02-component-registry.yaml
    ...
  completed/
    B-acceptance-report.md
    C-acceptance-report.md
```

此目录结构是建议目标。若仓库已有约定目录，应沿用现有约定，不为目录形式而搬迁已有任务。

------------------------------------------------------------------------

# 9. 实施优先级建议

建议按以下顺序推进：

1.  **先完成 B0**：这是后续所有 B Agent 的共同基础。
2.  **完成 B1**：尽早验证 Operation 是否能安全调用 A2、A3。
3.  **完成 B2**：把规则、审计和 Outbox 纳入同一事务正确性验证。
4.  **完成 B3/B4**：在单操作可靠后再增加流程复杂度。
5.  **C0 与 B1 后半段可有限并行**：前提是 UI 协议与 Operation API
    已冻结。
6.  **完成 C1/C2/C3**：先实现运行时，不先追求设计器的复杂交互。
7.  **完成 C4/C5**：再实现设计器和响应式体验。
8.  **最后执行纵向集成**：不能用各模块单测代替真实业务链路。

**最重要的执行纪律：每一个 Agent
只完成一个有明确边界的任务；每一个任务只依赖已冻结的协议；每一个阶段只有在自动化验收通过后才允许进入下一阶段。**
