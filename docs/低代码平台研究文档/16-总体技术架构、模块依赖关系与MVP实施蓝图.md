# 第16阶段：低代码平台总体技术架构、模块依赖关系与 MVP 实施蓝图

> **研究系列**：低代码平台研究文档 · 第 16 篇 / 共 22 篇  
> **原始来源**：ChatGPT 会话《低代码平台设计方案 (2)》· 第 6 轮助手回复 · https://chatgpt.com/share/6b2fd149-19dc-83ec-a790-9c1f50605dee  
> **原文标题**：第16阶段：低代码平台总体技术架构、模块依赖关系与 MVP 实施蓝图  
> **触发提问**：继续  
> **整理说明**：正文为会话原文，仅统一了标题层级并移除界面提示语；引用链接保留原样。

---

前面已经分别研究了平台的业务建模、执行引擎、规则、查询、权限、设计器、工作体验、集成和工程化。

现在需要把这些研究结果真正合并成一套可以开发的整体架构。

这一阶段我会重点做三件事：

1. **去重：** 找出不同研究阶段中职责重叠的模块，避免实现时出现多套相似机制。
2. **收敛：** 确定平台的核心模块、数据所有权、依赖方向和统一执行链。
3. **落地：** 确定 MVP 必须实现什么、暂时不实现什么，以及第一版如何用完整业务验证。

这里有一个重要判断：

**我们不应该把之前研究的每一个概念都变成一个独立服务、独立数据库表或独立产品模块。**

研究阶段可以充分展开概念，但工程阶段必须合并同类项。否则平台还没开始服务用户，就会先背上一个极其庞大的基础设施负担。

---

## 一、重新定义平台：它究竟是什么？

我建议把平台定义为：

> 一个以统一业务定义为基础，以受控业务能力为执行单元，以编译和运行时为核心，以可视化设计和 AI 为构建入口的企业应用平台。

这个定义包含四个核心部分。

**平台的四个核心组成**

**1. 业务定义体系**

描述企业有什么业务对象、关系、规则、操作、流程、查询和页面。

BDM · BQM · BEP · Rule · StateMachine · UI Definition

**2. 编译与治理体系**

检查定义是否正确，分析依赖，验证权限和兼容性，生成可执行产物。

Compiler · Validator · Registry · Permission · Version · Release

**3. 业务运行体系**

按照定义执行查询、数据变更、业务操作、流程、事件和外部集成。

Data · Query · Operation · Workflow · Event · Integration Runtime

**4. 应用构建与使用体系**

让人和 AI 能够创建应用，并让最终用户通过 PC、手机和其他入口使用应用。

Designer · UI Runtime · Workspace · Task Center · AI Assistant

这四部分不是四个互相独立的产品。

它们围绕同一套业务定义协同工作：

- 设计器创建定义。
- 编译器验证并编译定义。
- 发布系统发布定义。
- 运行时解释和执行定义。
- AI 协助创建、修改、检查定义。
- 用户通过不同终端使用运行时能力。

因此，平台最重要的资产不是页面、流程图或代码，而是**经过版本化、可验证、可执行的业务定义及其语义**。

---

## 二、整体架构：从研究模型收敛到工程模型

### 2.1 建议的最终架构

我建议采用六层逻辑架构。

**低代码平台总体架构**

**L6 · 用户入口与设计体验层**

PC 应用 · 手机应用 · 设计器 · 工作台 · 任务中心 · AI · API / 微信入口

**L5 · 应用定义与发布层**

Application · Workspace · Page · View · Navigation · Release · Migration

**L4 · 统一定义与编译层**

BDM · BQM · Operation · Rule · StateMachine · BEP · Event · Definition Compiler

**L3 · 业务运行时层**

Data · Query · Authorization · Operation · Workflow · Event · Task · Integration Runtime

**L2 · 平台基础服务层**

Identity · Organization · Audit · File · Cache · Worker · Observability · Secret

**L1 · 基础设施层**

PostgreSQL · Object Storage · Redis（按需）· 消息系统（按需）· 操作系统 · 网络

这里需要说明两个问题。

**第一，逻辑分层不等于物理部署分层。**

例如 Authorization Runtime 是独立逻辑模块，但 MVP 阶段可以与其他模块部署在同一个后端进程中。

**第二，AI 不应该成为独立的业务执行层。**

AI 是定义构建和业务交互的智能入口。它必须调用现有的 Compiler、Capability Registry、Query Runtime 和 Operation Runtime，不能形成另一套平行的业务执行体系。

### 2.2 统一的主数据流

平台存在两条主链路。

**定义构建链路**

设计器 / AI / API

Definition Change Set

Schema + Semantic Validation

Dependency Analysis + Compiler

Immutable Application Artifact

Application Release

---

**业务运行链路**

PC / 手机 / API / AI / 微信

Identity + Organization Context

Authorization + Query / Operation

Runtime Plan Execution

Database Transaction + Audit + Outbox

Events / Workflow / Tasks / Integration

这两条链路需要相对独立。

业务定义的编译发布，不应该依赖业务用户正在访问的页面；业务运行也不应该每次都重新解析整个设计器定义。

---

## 三、前面各阶段的模块去重与职责合并

这是本阶段最重要的架构整理工作之一。

前面研究中为了充分讨论问题，很多概念被分别展开了。如果不做合并，工程实现时很容易出现多个模块同时管理同一种对象的情况。

我建议按下面的方式收敛。

### 3.1 需要合并的概念

| 原有概念 | 最终归属 | 处理方式 |
|---|---|---|
| BDM、Entity Definition、Field Definition | Business Definition | 统一业务数据定义 |
| Operation、Command、Domain Operation | Operation Definition | 统一正式业务操作定义 |
| BEP、Workflow Definition | Workflow / Execution Definition | BEP 作为执行计划 IR，Workflow 是持久化业务流程定义 |
| Rule、Validation、Invariant、Decision | Rule & Constraint Engine | 统一规则定义和执行框架，保留不同语义类型 |
| StateMachine、State Transition | State Machine Definition | 独立定义，不与 Workflow 混合 |
| Domain Event、Integration Event | Event Definition | 统一事件基础设施，保留事件类型和映射边界 |
| BQM、Query Definition、Search Definition | Query Definition | 查询统一走 BQM，搜索可以有专门的索引与检索能力 |
| Page、View、Form、List | UI Definition | 统一 UI 定义体系，保留各自模型 |
| Workspace、Navigation、Widget | Work Experience Definition | 统一工作体验配置 |
| Task、WorkItem、Notification | Work Management Runtime | 同属工作管理，但必须是不同对象 |
| Connector、Integration Adapter、Webhook | Integration Runtime | 统一集成管理，不统一所有协议的执行方式 |
| Capability Registry、Capability Binding | Capability Registry | 统一能力发现和绑定 |
| Application Version、Definition Version、Release | Application Lifecycle | 统一版本发布管理，但保留不同版本对象 |
| Audit、Execution Trace、Technical Log | Observability & Audit | 统一追踪标识，保留不同存储和用途 |

这里有几个容易误解的地方，需要进一步明确。

#### 3.2 规则引擎不能变成一个万能模块

虽然 Validation、Invariant、Decision、Policy、Transition Guard 都可以使用统一的表达式基础设施，但不能把它们全部做成一种 Rule。

它们的业务含义不同：

- Validation：检查输入是否符合要求。
- Invariant：检查业务事实是否满足不变量。
- Decision：根据条件产生决策结果。
- Policy：决定某主体是否可以做某件事，或者是否适用某项业务策略。
- Transition Guard：决定状态转换是否允许。

可以共享：

- Expression AST；
- 类型系统；
- 变量上下文；
- 函数注册表；
- 评估器；
- 执行预算；
- 诊断结果。

但必须分别定义执行阶段、失败语义和强制等级。

特别是授权 Policy，不应完全交给普通业务规则设计器管理。

#### 3.3 Task、WorkItem、Notification 不能合并

它们虽然都出现在员工工作台中，但生命周期完全不同。

举例：

销售订单需要经理审批：

1. 订单提交后产生审批任务。
2. 系统根据规则分配一个或多个 WorkItem。
3. 系统发送站内消息和微信通知。
4. 经理处理 WorkItem。
5. 业务 Operation 执行成功。
6. 任务和工作项完成。
7. 通知已读状态不影响任务结果。

如果把这些对象合并为一张任务表，后面会出现大量状态字段和特殊分支。

所以建议：

- Task：一项业务工作或工作过程。
- WorkItem：分配给某个处理者的工作单元。
- Notification：向某人传递的信息。
- Reminder：提醒某个时间或条件。
- Subscription：主动关注某个对象。

它们可以共享工作管理基础设施，但不能共享一个状态机。

#### 3.4 审计、执行追踪和日志不能合并存储

三者都需要关联一次业务操作，但用途不同：

- Audit：证明业务上发生了什么。
- Execution Trace：解释系统如何执行。
- Technical Log：记录技术故障和诊断信息。

例如，订单提交后库存扣减失败：

- 审计记录可能显示订单提交被拒绝。
- Execution Trace 显示库存检查节点失败。
- Technical Log 记录数据库异常或超时。

它们可以使用相同的 correlation_id，但不应被当成同一类记录。

---

## 四、最终工程模块清单

经过合并，我建议将平台收敛为 **14 个核心逻辑模块**。

这是我认为比之前 18 个工程模块更适合第一版实施的划分。

| 编号 | 模块 | 主要责任 |
|---|---|---|
| M01 | Identity & Organization | 用户、组织、登录身份、部门上下文 |
| M02 | Authorization & Audit | 授权决策、审计、安全策略 |
| M03 | Business Definition | BDM、关系、规则、状态机、操作、事件定义 |
| M04 | Query Definition & Runtime | BQM、查询编译、查询执行 |
| M05 | Execution & Workflow | Operation、BEP、Workflow、事务和幂等 |
| M06 | Data Runtime | 业务数据存储、关系、并发、索引 |
| M07 | Event & Work Management | 事件、任务、工作项、通知 |
| M08 | Integration Runtime | API、Webhook、数据同步、文件、连接器 |
| M09 | Application Lifecycle | 应用版本、编译、构建、发布、迁移 |
| M10 | UI Runtime | 页面、表单、列表、组件渲染 |
| M11 | Designer Workbench | 业务建模、行为、页面、权限和工作体验设计 |
| M12 | Workspace & Navigation | 工作空间、导航、个人工作台 |
| M13 | AI Assistant | 意图识别、能力发现、定义变更、自然语言入口 |
| M14 | Platform Infrastructure | Worker、文件、缓存、追踪、配置和基础设施适配 |

注意：这 14 个模块是逻辑所有权边界，不是 14 个微服务。

例如 M03 Business Definition 内部可以有多个独立子包：

```text
business-definition/
├── domain/
│   ├── entity/
│   ├── field/
│   ├── relationship/
│   └── aggregate/
├── expression/
├── rules/
├── state-machine/
├── operation-definition/
├── event-definition/
├── workflow-definition/
├── capability-registry/
├── compiler/
└── validation/
```

这样可以保持领域结构完整，又不会过早增加服务部署和通信复杂度。

### 4.1 核心模块的所有权边界

这一步需要比模块清单更严格。

| 模块 | 自己拥有的数据 | 不应该直接拥有的数据 |
|---|---|---|
| M01 | 用户、部门、成员关系 | 业务订单 |
| M02 | 授权策略、决策、审计记录 | 业务对象状态 |
| M03 | 业务定义、规则定义、能力注册信息 | 业务记录实例 |
| M04 | 查询定义、查询执行策略 | 业务记录实例 |
| M05 | 操作定义执行记录、流程实例 | 所有业务实体的内部表 |
| M06 | 业务记录、关系、业务存储映射 | 页面定义 |
| M07 | 事件投递、任务、工作项、通知 | 订单业务状态 |
| M08 | 连接、映射、同步、外部对象映射 | 外部系统的真实数据库 |
| M09 | 应用版本、构建、发布、迁移记录 | 业务交易记录 |
| M10 | UI 运行时所需配置与缓存 | 业务规则的最终执行结果 |
| M11 | 设计草稿、设计命令、预览结果 | 正式发布运行状态 |
| M12 | 工作空间、导航、Widget 配置 | 用户业务数据权限 |
| M13 | AI 会话、意图、提案、执行轨迹 | 绕过正式执行链的业务写入 |
| M14 | 平台配置、Worker 任务、基础设施状态 | 业务语义和授权决策 |

特别注意：M05 拥有操作执行协调和工作流实例，但具体业务记录仍然由 M06 按 BDM 所声明的存储映射管理。M05 不能变成一个拥有所有业务表的超级模块。

---

## 五、核心模块之间的真实依赖关系

模块数量确定后，必须明确哪些依赖是基础依赖，哪些是可选能力。

### 5.1 第一层：基础依赖

```mermaid
flowchart TB
    Identity[Identity & Organization]
    Authorization[Authorization & Audit]
    Definition[Business Definition]
    Data[Data Runtime]
    Infrastructure[Platform Infrastructure]

    Authorization --> Identity
    Definition --> Infrastructure
    Data --> Definition
    Data --> Infrastructure
    Authorization --> Infrastructure
```

这里需要注意：

- Data Runtime 依赖正式定义和存储映射，但不能依赖设计器。
- Authorization Runtime 依赖身份、组织关系和策略定义。
- Business Definition 不应依赖具体业务运行时。
- Infrastructure 提供技术能力，不解释业务语义。

### 5.2 第二层：业务执行依赖

```mermaid
flowchart TB
    Definition[Business Definition]
    Query[Query Runtime]
    Data[Data Runtime]
    Auth[Authorization]
    Execution[Execution & Workflow]
    Events[Event & Work Management]
    Integration[Integration Runtime]

    Query --> Definition
    Query --> Auth
    Query --> Data

    Execution --> Definition
    Execution --> Auth
    Execution --> Data
    Execution --> Events

    Events --> Definition
    Integration --> Definition
    Integration --> Auth
    Integration --> Execution
```

这里有一个需要避免的设计陷阱：

**Event Runtime 不应该直接调用所有业务模块的内部方法。**

它应当通过已注册的 Handler 或 Capability Binding 调用正式业务能力。

Integration Runtime 同样如此。

### 5.3 第三层：应用构建和体验依赖

```mermaid
flowchart TB
    Lifecycle[Application Lifecycle]
    Designer[Designer Workbench]
    UI[UI Runtime]
    Workspace[Workspace & Navigation]
    AI[AI Assistant]
    Definition[Business Definition]
    Query[Query Runtime]
    Execution[Execution Runtime]

    Designer --> Definition
    Designer --> Lifecycle
    Designer --> UI

    Lifecycle --> Definition

    UI --> Definition
    UI --> Query
    UI --> Execution

    Workspace --> UI
    Workspace --> Query
    Workspace --> Execution

    AI --> Definition
    AI --> Lifecycle
    AI --> Query
    AI --> Execution
```

AI 对 Query 和 Execution 的访问必须受意图和授权约束。尤其是写操作，必须经过 Operation Runtime 的正常确认和执行路径。

---

## 六、统一执行内核：避免多个入口出现多套业务逻辑

这套平台未来会有很多入口：

- PC 页面按钮；
- 手机页面按钮；
- 流程自动触发；
- 定时任务；
- Webhook；
- 外部 API；
- AI 对话；
- 微信交互；
- 设备事件。

如果每个入口都有自己的业务执行代码，平台最终会产生多套规则和权限逻辑。

因此需要一个非常明确的设计原则：

**入口可以不同，业务能力执行内核必须统一。**

### 6.1 所有入口最终汇聚到正式能力

```mermaid
flowchart TD
    PC[PC UI]
    Mobile[Mobile UI]
    AI[AI Assistant]
    API[External API]
    WeChat[WeChat]
    Timer[Scheduled Job]
    Webhook[Webhook]
    Device[Device Event]

    PC --> Gateway[Unified Request Gateway]
    Mobile --> Gateway
    AI --> Gateway
    API --> Gateway
    WeChat --> Gateway
    Timer --> Gateway
    Webhook --> Gateway
    Device --> Gateway

    Gateway --> Identity[Identity & Context]
    Identity --> Capability[Capability Resolution]
    Capability --> Auth[Authorization]
    Auth --> Plan[Execution Plan]
    Plan --> Operation[Operation Runtime]
    Operation --> Transaction[Business Transaction]
    Transaction --> Outbox[Transactional Outbox]
    Outbox --> Event[Event Runtime]
    Event --> Task[Workflow / Task / Integration]
```

这里的 Unified Request Gateway 是统一入口和执行上下文适配层，不应被设计成一个巨大、包含所有业务逻辑的中心控制器。

不同入口的身份认证方式不同，但必须转换为统一的执行上下文。

#### 6.2 统一 Execution Context

建议所有业务操作都具有统一上下文：

```json
{
  "execution_id": "exec-001",
  "correlation_id": "corr-001",

  "principal": {
    "type": "human_user",
    "id": "user-001"
  },

  "initiator": {
    "type": "human_user",
    "id": "user-001"
  },

  "current_department_id": "dept-001",

  "application": {
    "application_id": "sales",
    "release_id": "release-2.1"
  },

  "source": {
    "type": "mobile_ui",
    "client_id": "mobile-client"
  },

  "authorization": {
    "policy_revision": "rev-120"
  },

  "execution_mode": "interactive"
}
```

这里的 principal、initiator、delegated actor 必须严格区分：

- Principal：本次实际被授权的主体。
- Initiator：最初发起业务动作的人或系统。
- Delegated Actor：在委托关系下代为执行的人。

对于 AI 代理、定时任务和外部系统，Principal 不一定是人。

另外，客户端传入的部门 ID、用户 ID 和授权版本都必须由服务端验证，不能直接信任。

### 6.3 统一业务操作的执行阶段

每次正式 Operation 建议遵循以下阶段：

1. 建立执行上下文。
2. 加载并锁定操作定义版本。
3. 解析目标业务对象。
4. 执行权限检查。
5. 检查业务前置条件。
6. 检查数据版本和并发条件。
7. 执行业务规则。
8. 执行领域操作。
9. 更新业务状态和业务流水。
10. 写入审计记录。
11. 写入 Outbox。
12. 提交事务。
13. 异步发布事件。
14. 返回业务结果。

其中 4—11 的具体事务边界要由 Operation 的 Transaction Policy 决定，不是所有操作都必须使用同一种事务结构。

**绝不能在事务提交之前将业务成功事件发布到外部。**

---

## 七、MVP：第一版到底要实现哪些能力？

现在需要做一个非常重要的取舍。

前面研究的功能很多，但如果第一版同时开发完整工作流、复杂权限、AI、设备集成、MCP、离线操作、报表、组件市场，项目很可能会长期停留在基础设施建设阶段。

我建议把 MVP 定义为：

> 用户不编写代码，通过设计器建立一个包含业务对象、关系、计算、权限、列表、表单和操作的业务应用；发布后，PC 和手机用户都能正常使用。

第一版必须证明平台最核心的价值：

**不是能拖拽页面，而是能从业务定义自动生成一个真正可用的企业应用。**

### 7.1 P0：第一版必须具备

[MVP 必须实现]

| 模块 | 第一版实现范围 |
|---|---|
| Identity | 用户、部门、角色、登录、激活部门 |
| Authorization | 基本角色权限、记录范围、字段权限、操作权限 |
| BDM | Entity、Field、Relationship、主从明细、字段类型 |
| Expression | 基础计算、条件、常用函数、类型检查 |
| Rule | 字段校验、业务校验、简单决策 |
| Data Runtime | 创建、读取、修改、删除、关联、事务、乐观锁 |
| BQM | 单实体查询、关联查询、筛选、排序、分页、聚合 |
| Operation | 创建、修改、提交、撤销等正式业务操作 |
| State Machine | 基础业务状态及合法转换 |
| UI Runtime | 动态列表、表单、详情、关联选择 |
| Designer | 数据设计、列表设计、表单设计、简单操作设计 |
| Lifecycle | 定义版本、编译、预览、发布 |
| Workspace | 基础导航、个人入口 |
| Audit | 登录、数据修改、重要操作审计 |
| Infrastructure | 文件、日志、Worker、配置 |

注意：P0 不是要求每个模块都有完整的长期能力，而是要求它们能够共同支持一个完整业务闭环。

### 7.2 P1：第二阶段

[核心平台完善]

| 模块 | 第二阶段 |
|---|---|
| Workflow | 审批、会签、转交、超时、委托 |
| Task Center | 统一任务中心和工作项 |
| Event | Outbox、订阅、重试、死信、重放 |
| Notification | 站内通知、微信通知 |
| Advanced BQM | 复杂关联、统计报表、指标 |
| Advanced UI | 看板、仪表盘、移动端优化 |
| Designer | 高级页面交互、工作体验设计 |
| AI | 业务模型生成、设计修改、自然语言查询 |
| Migration | 业务定义升级和数据迁移 |
| Integration | HTTP Connector、Webhook、基础同步 |

### 7.3 P2：成熟平台能力

[长期能力]

- 完整 Saga 和复杂跨系统事务；
- 复杂决策表和规则版本治理；
- 多级代理、复杂职责分离；
- 高级分析和时序指标；
- 可视化集成编排；
- MCP Client 和生态连接器；
- 设备协议与高频遥测；
- 复杂离线业务执行；
- 高级组件扩展和第三方组件市场；
- 多人实时协同设计；
- AI Agent 自动任务编排；
- 工程工作台自动化。

这里不建议把 P2 写成第一版的技术前置依赖。

例如第一版可以预留 Event Handler 接口，但不需要先部署 Kafka；可以预留 Connector Manifest，但不需要先开发完整连接器市场。

### 7.4 第一版明确不做什么

| 暂缓项目 | 原因 |
|---|---|
| 微服务拆分 | 早期增加部署和通信复杂度 |
| 完整 ESB | 业务集成需求尚未充分验证 |
| 任意 JavaScript 执行 | 安全边界和治理成本高 |
| 任意像素级设计器 | 容易牺牲普通业务人员的易用性 |
| 完整 BPMN 兼容 | 不应让工作流标准决定整个业务模型 |
| 全面 Event Sourcing | 对普通业务 CRUD 不划算 |
| 完整离线写操作 | 数据一致性和冲突处理成本高 |
| AI 自主发布 | 需要更成熟的变更审查和安全体系 |
| 全面多租户 | 已确定不作为本项目的设计目标 |
| 自研数据库引擎 | 没有必要 |

---

## 八、第一版数据库总体设计

这一部分需要特别谨慎。

我们前面已经讨论过大量逻辑对象，但不能将所有定义对象都直接转换成数据库表。

我建议第一版数据库分成五个逻辑区域。

### 8.1 五个数据库区域

| 区域 | 内容 | 存储特点 |
|---|---|---|
| platform | 用户、部门、角色、权限、配置 | 关系型 |
| definition | 应用、定义、版本、发布 | 关系型 + JSONB |
| business | 用户实际创建的业务记录 | 关系型 + JSONB |
| execution | 操作、流程、任务、事件、幂等 | 关系型 |
| infrastructure | 文件、任务队列、审计、缓存元数据 | 关系型 + 外部存储 |

第一版可以使用一个 PostgreSQL 数据库，通过 Schema 或明确的表命名空间进行逻辑隔离。

不建议一开始就按每个模块创建独立数据库。

### 8.2 定义数据的存储

对于业务定义，建议采用统一的定义版本存储模型。

例如：

```sql
CREATE TABLE definition_version (
    id UUID PRIMARY KEY,
    application_id UUID NOT NULL,

    definition_type VARCHAR(80) NOT NULL,
    definition_id VARCHAR(200) NOT NULL,
    version INTEGER NOT NULL,

    definition JSONB NOT NULL,

    schema_version VARCHAR(40) NOT NULL,
    content_hash VARCHAR(100) NOT NULL,

    status VARCHAR(30) NOT NULL,

    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL,

    UNIQUE (
        application_id,
        definition_type,
        definition_id,
        version
    )
);
```

这个表只负责存储不可变的定义版本。

但是，不建议把所有定义都只放进这一张表而没有结构化索引。

例如：

- 定义依赖需要独立关系表；
- 应用发布需要独立发布表；
- 构建产物需要独立记录；
- 编译错误和诊断结果需要独立记录；
- 定义引用需要可以查询和检查。

可以采用 JSONB 保存定义正文，关系型表保存身份、版本、状态和索引字段。

### 8.3 业务记录的存储

对于业务数据，建议采用：

**系统字段关系型列 + 动态字段 JSONB + 主从明细独立实体。**

例如：

```sql
CREATE TABLE business_record (
    id UUID PRIMARY KEY,

    application_id UUID NOT NULL,
    entity_id VARCHAR(200) NOT NULL,

    owner_department_id UUID,
    owner_user_id UUID,

    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL,

    modified_by UUID NOT NULL,
    modified_at TIMESTAMPTZ NOT NULL,

    version BIGINT NOT NULL DEFAULT 1,

    data JSONB NOT NULL
);
```

这里有一个必须提前解决的问题：

不同 Entity 的动态字段如何实现高效索引？

建议由 BDM Compiler 生成 Storage Mapping 和 Index Plan。

例如：

- 普通低频字段留在 JSONB。
- 高频筛选字段根据存储策略建立表达式索引或投影列。
- 关系字段通过独立关系表。
- 金额、时间、状态等重要字段按实际查询需要建立索引。
- 不能让用户随意创建无限数量的数据库索引。

另外，系统字段名称和动态业务字段名称必须隔离，防止用户定义覆盖系统元数据。

### 8.4 主从明细存储

销售订单示例：

```text
sales_order
    id
    customer_id
    order_date
    total_amount
    status
    data

sales_order_item
    id
    order_id
    product_id
    quantity
    unit_price
    amount
    data
```

主从明细虽然在设计器里可以表现为一个完整表单，但运行时必须保持独立实体和明确的关系。

这样才能支持：

- 明细单独查询；
- 明细权限；
- 明细级校验；
- 明细汇总；
- 并发控制；
- 明细独立扩展；
- 主从事务一致性。

### 8.5 需要避免的两个极端

[不推荐]

**每个业务字段都创建物理数据库列**

用户每新增字段就需要数据库迁移，动态模型的管理和升级成本会非常高。

---

[不推荐]

**所有业务数据都放在一个 JSONB 字段，不做关系设计**

会使关联查询、索引、权限、事务、统计和数据约束越来越困难。

---

[推荐]

**关系型数据与 JSONB 混合存储**

用关系型结构保证关键业务约束，用 JSONB 支持动态字段，用编译器管理存储映射和索引。

---

## 九、第一版技术栈建议

你已经明确了 Vue3、PostgreSQL 和标准前后端协议，后端语言不希望被提前限定。

我认为这条路线合理。

但还需要明确哪些技术应该固定，哪些应该保持可替换。

### 9.1 建议的技术基线

| 领域 | 推荐方案 | 是否固定 |
|---|---|---|
| 前端 | Vue 3 + TypeScript | 固定 |
| UI 基础 | 组件化设计系统 | 固定接口，不固定组件库 |
| 数据库 | PostgreSQL | 固定 |
| 动态字段 | JSONB | 固定 |
| 定义格式 | JSON Schema | 固定规范 |
| API | REST + OpenAPI | 固定基础协议 |
| 实时通信 | SSE / WebSocket | 按场景选择 |
| 表达式 | CEL 或自建受限 AST | 先验证再确定 |
| 后端语言 | C# / Java / Go / TypeScript 等 | 保持开放 |
| ORM | 按后端语言选型 | 不作为架构依赖 |
| 缓存 | 进程内缓存，必要时 Redis | 按规模引入 |
| 消息系统 | PostgreSQL Outbox + Worker | MVP |
| 工作流引擎 | 自有定义模型和执行接口 | MVP 先自建轻量执行 |
| 文件存储 | 抽象接口 + 本地/对象存储实现 | 固定接口 |
| 部署 | Docker / 容器化 | 推荐 |

#### 9.2 后端语言如何选择？

这里我不建议现在就通过语言偏好做决定。

应该用一项真实的技术验证任务比较：

- JSON Schema 验证；
- 类型化表达式执行；
- PostgreSQL JSONB 访问；
- 事务和并发控制；
- OpenAPI 生成；
- 后台 Worker；
- 性能和部署；
- AI 编码工具的实际开发效率。

候选语言可以考虑：

| 语言 | 优势 | 需要验证的地方 |
|---|---|---|
| C# / .NET | 类型系统、异步、工具链、企业开发生态成熟 | 动态定义解释器和运行时设计 |
| Java | 企业生态和成熟框架丰富 | 工程复杂度、开发效率 |
| Go | 部署简单、并发和服务开发方便 | 复杂领域模型表达和开发体验 |
| TypeScript | 前后端语言统一、动态数据处理方便 | 后端强约束、运行时类型安全 |

我倾向于先对 C#/.NET 和 Java 做原型验证，但不在没有验证之前将它们写入平台宪法。

#### 9.3 不建议第一版引入的基础设施

- Kubernetes；
- Kafka；
- Elasticsearch / OpenSearch；
- 独立分布式工作流集群；
- 独立规则引擎服务；
- 多数据库分片；
- 多层缓存集群。

这些技术并非不重要，而是应该在明确的规模、吞吐和故障隔离需求出现时再引入。

---

## 十、前后端统一协议与运行时协议

这是整个架构中另一个非常重要的部分。

平台不是传统的前后端 CRUD 系统。前端页面是根据业务定义动态渲染的，因此前后端必须有稳定的运行时协议。

建议将协议分成四类。

### 10.1 四类核心协议

| 协议 | 主要用途 |
|---|---|
| Management API | 管理应用、定义、版本、发布 |
| Runtime Query API | 查询业务数据 |
| Runtime Operation API | 执行正式业务操作 |
| Runtime Metadata API | 获取页面渲染所需的定义和运行时元数据 |

另有 Integration API，面向外部系统和连接器。

### 10.2 页面加载协议

用户打开销售订单列表时，前端不应该自行推断字段、权限和组件。

可以通过一个页面运行时接口获取完整的渲染上下文：

```json
{
  "application": {
    "id": "sales",
    "release_id": "release-2.1"
  },
  "page": {
    "id": "sales.order.list",
    "type": "list"
  },
  "view": {
    "id": "sales.order.list.desktop"
  },
  "context": {
    "current_department_id": "dept-001"
  },
  "definition": {
    "entity_id": "sales.order",
    "query_id": "sales.order.list"
  },
  "components": [],
  "permissions": {
    "can_create": true,
    "can_export": false
  }
}
```

这里的权限结果只能用于前端展示和交互控制，真正查询和执行时仍然必须由服务端重新授权。

### 10.3 列表查询协议

建议将前端的筛选、排序和分页转换为 BQM 的受限查询请求。

```json
{
  "query_id": "sales.order.list",
  "parameters": {
    "status": "submitted"
  },
  "filter": {
    "operator": "and",
    "conditions": [
      {
        "field": "order_date",
        "operator": "gte",
        "value": "2026-01-01"
      }
    ]
  },
  "sort": [
    {
      "field": "created_at",
      "direction": "desc"
    }
  ],
  "page": {
    "size": 20,
    "cursor": null
  }
}
```

前端不能提交任意 SQL，也不能直接指定任意数据库字段。

服务端需要根据 Query Definition 校验字段、类型、关系、分页策略和授权范围。

### 10.4 Operation 协议

页面按钮不能直接提交某几个字段让后端任意修改。

应该调用一个正式的 Operation：

```json
{
  "operation_id": "sales.order.submit",
  "target_id": "order-001",
  "input": {
    "remark": "客户已确认"
  },
  "idempotency_key": "request-001"
}
```

后端加载正式 Operation Plan，完成授权、业务校验、状态转换和事务处理。

这意味着页面只需要知道：

- 哪个操作可以调用；
- 需要什么输入；
- 执行中是什么状态；
- 成功后如何反馈；
- 失败或结果未知时如何呈现。

它不需要知道业务规则的内部实现。

### 10.5 PC 与手机的协议关系

PC 和手机共享：

- BDM；
- BQM；
- Operation；
- 权限；
- 业务语义；
- 业务状态。

但不必共享完全相同的 UI Definition。

例如：

销售订单列表：

- PC：数据表格、多列筛选、批量操作。
- 手机：卡片列表、重点字段、快速搜索、少量高频操作。

销售订单详情：

- PC：主信息、明细表格、关联记录、操作历史。
- 手机：核心信息优先、明细卡片、底部操作栏。

因此，页面布局和交互应该根据 Device Profile 选择不同的 View，而不是把桌面页面简单缩小。

---

## 十一、用销售订单验证完整平台

现在我们需要确定一个统一的 MVP 验证场景。

我建议使用销售订单，而不是简单的客户信息管理。

原因是销售订单能同时检验：

- 多个业务对象；
- 一对多关系；
- 业务值类型；
- 计算字段；
- 业务规则；
- 权限；
- 状态机；
- 正式操作；
- PC/手机页面；
- 发布升级。

如果销售订单能够通过设计器创建并正常运行，平台的核心架构就得到了一次有意义的验证。

### 11.1 业务模型

第一版需要四个主要业务对象：

**销售订单业务模型**

**Customer · 客户**

客户编码、名称、联系人、电话、地址、负责销售

一对多

**SalesOrder · 销售订单**

订单编号、客户、日期、总金额、订单状态、负责人、负责部门

一对多

**SalesOrderItem · 订单明细**

商品、数量、单价、折扣、金额

多对一

**Product · 商品**

商品编码、名称、规格、计量单位、默认售价

关系：

- 一个客户可以拥有多个订单。
- 一个订单包含多条明细。
- 每条明细引用一个商品。
- 订单总金额由明细计算得出。
- 订单归属于某个部门和负责人。

这里的订单状态不应直接由表单修改，而应通过正式操作改变。

### 11.2 计算定义

订单明细：

\[
\text{Amount} =
\text{Quantity}\times\text{UnitPrice}\times(1-\text{Discount})
\]

订单总额：

\[
\text{TotalAmount}=\sum_{i=1}^{n}\text{ItemAmount}_i
\]

但工程实现还必须规定：

- Money 的币种；
- Decimal 精度；
- 舍入模式；
- 折扣取值范围；
- 明细删除或修改后总额如何更新；
- 已提交订单是否允许重新计算；
- 订单历史金额如何保留。

我建议第一版采用 Decimal 精确计算，不使用浮点数进行货币运算。

### 11.3 状态机

第一版订单状态可以简化为：

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Submitted: 提交
    Submitted --> Approved: 审批通过
    Submitted --> Rejected: 审批驳回
    Rejected --> Draft: 修改后重新提交
    Approved --> Cancelled: 取消
    Draft --> Cancelled: 作废
```

注意，这个状态机只描述订单自身状态。

审批流程实例状态和审批工作项状态仍然是独立对象。

第一版可以先实现订单提交和基本状态转换，审批可以作为第二阶段能力。如果为了验证端到端业务链路而实现简化审批，也应使用正式 Operation 和独立的审批任务对象，而不是把审批状态硬塞进订单状态字段。

### 11.4 业务操作

至少需要：

| Operation | 输入 | 主要效果 |
|---|---|---|
| sales.order.create | 客户、日期、明细 | 创建订单 |
| sales.order.update | 订单、修改内容 | 更新草稿 |
| sales.order.add_item | 订单、商品、数量 | 增加明细 |
| sales.order.remove_item | 订单、明细 | 删除明细 |
| sales.order.recalculate | 订单 | 重新计算金额 |
| sales.order.submit | 订单、备注 | 提交订单 |
| sales.order.cancel | 订单、原因 | 取消订单 |

其中：

- Draft 才允许修改明细。
- Submitted 以后不允许随意修改。
- Approved 后不能通过普通修改接口改变金额。
- 取消必须检查状态和权限。
- 重复提交不能重复产生业务副作用。

### 11.5 权限验证

至少建立以下角色：

| 角色 | 权限 |
|---|---|
| 销售人员 | 创建订单、查看本人订单、修改草稿 |
| 销售经理 | 查看管理范围内订单、审批订单 |
| 系统管理员 | 管理定义和配置 |
| 财务人员 | 查看已批准订单及相关金额信息 |

必须测试：

1. 销售人员不能查看无权访问的订单。
2. 切换激活部门后，查询范围发生变化。
3. 用户不能通过修改 API 参数突破数据范围。
4. 用户不能直接修改订单状态。
5. 没有审批权限的用户不能审批。
6. 字段不可见时，服务端也不能通过查询或导出泄露该字段。

### 11.6 页面设计

- ![modern enterprise CRM sales order desktop web application dashboard table clean professional UI](images/img-42.jpg) **PC 订单工作台**
  订单表格、筛选、批量操作、统计概览。
- ![modern mobile CRM sales order management application UI order cards clean professional design](images/img-43.jpg) **手机订单工作台**
  订单卡片、快速检索、状态提示和高频操作。
- ![enterprise sales order detail page web application customer order line items clean UI](images/img-25.jpg) **订单详情**
  主信息、明细、金额、操作历史。
- ![modern enterprise form builder drag and drop interface desktop application UI](images/img-44.jpg) **设计器**
  字段、关系、布局、交互和预览。

这些只是视觉方向参考。真正的页面必须由我们的 UI Definition 和 Runtime Renderer 生成，而不是为销售订单单独编写一套固定页面。

---

## 十二、从销售订单验证反推第一版开发任务树

现在有了业务验证场景，可以反过来安排开发顺序。

这里不建议按照“先把所有模块写完，再做业务应用”的顺序。

应该采用**纵向切片（Vertical Slice）**：每次开发一小段从定义到运行的完整能力，逐步建立平台。

例如先支持一个实体的创建、查询和页面渲染，再支持关系，再支持主从明细，再支持正式操作。

这样每一步都能看到真实运行结果。

### 12.1 第一阶段：平台骨架

[先完成]

| 任务 | 内容 | 验收 |
|---|---|---|
| P01-001 | 创建工程仓库 | 目录和模块边界确定 |
| P01-002 | 建立统一 API 规范 | OpenAPI 可生成 |
| P01-003 | 建立统一错误模型 | 错误分类一致 |
| P01-004 | 建立 PostgreSQL 基础结构 | 迁移可执行 |
| P01-005 | 建立身份和组织模型 | 用户、部门可用 |
| P01-006 | 建立登录和会话 | 用户可以登录 |
| P01-007 | 建立激活部门上下文 | 每次请求验证部门 |
| P01-008 | 建立审计基础设施 | 关键操作可追溯 |
| P01-009 | 建立自动化测试 | CI 能够运行 |

### 12.2 第二阶段：BDM 和数据运行时

| 任务 | 内容 | 验收 |
|---|---|---|
| P02-001 | Entity Schema | 创建实体定义 |
| P02-002 | Field Schema | 创建字段定义 |
| P02-003 | Field Type Registry | 字段类型注册 |
| P02-004 | Relationship Schema | 定义实体关系 |
| P02-005 | Definition Repository | 保存和读取定义版本 |
| P02-006 | Schema Validator | 非法定义被拒绝 |
| P02-007 | Semantic Validator | 类型、引用、关系正确 |
| P02-008 | Storage Mapping | 生成数据存储映射 |
| P02-009 | Data Runtime | 动态数据 CRUD |
| P02-010 | Optimistic Concurrency | 并发修改检测 |

阶段结束时，应该能够不写业务代码，定义一个客户实体，并通过 API 创建、读取和修改客户数据。

### 12.3 第三阶段：BQM 和授权

| 任务 | 内容 | 验收 |
|---|---|---|
| P03-001 | Query Definition | 定义查询 |
| P03-002 | Filter AST | 筛选表达式 |
| P03-003 | Sorting | 排序 |
| P03-004 | Pagination | 分页 |
| P03-005 | Relationship Query | 关联查询 |
| P03-006 | RecordScope | 记录范围过滤 |
| P03-007 | Field Policy | 字段权限 |
| P03-008 | Query Compiler | 编译安全查询计划 |
| P03-009 | Query Runtime | 执行查询 |
| P03-010 | Query Conformance Tests | 查询语义验证 |

阶段结束时，不同用户能够通过同一查询定义看到不同授权范围的数据。

### 12.4 第四阶段：业务行为

| 任务 | 内容 | 验收 |
|---|---|---|
| P04-001 | Expression Engine | 计算表达式 |
| P04-002 | Validation Engine | 输入和业务校验 |
| P04-003 | State Machine | 状态转换 |
| P04-004 | Operation Definition | 正式操作定义 |
| P04-005 | Operation Runtime | 操作执行 |
| P04-006 | Idempotency | 防止重复执行 |
| P04-007 | Transaction Policy | 事务边界 |
| P04-008 | Audit Integration | 操作审计 |
| P04-009 | Outbox | 事务事件 |
| P04-010 | Operation Tests | 完整行为验证 |

阶段结束时，可以定义一个销售订单提交操作，并保证状态转换、权限和事务一致性。

### 12.5 第五阶段：UI Runtime 和设计器

| 任务 | 内容 | 验收 |
|---|---|---|
| P05-001 | Component Registry | 组件注册 |
| P05-002 | UI Definition Schema | 页面定义 |
| P05-003 | UI Compiler | 生成渲染计划 |
| P05-004 | Runtime Renderer | 动态页面渲染 |
| P05-005 | List Renderer | 动态列表 |
| P05-006 | Form Renderer | 动态表单 |
| P05-007 | Interaction Runtime | 页面交互 |
| P05-008 | Designer Workbench | 可视化设计 |
| P05-009 | PC Responsive View | PC 页面 |
| P05-010 | Mobile Responsive View | 手机页面 |

阶段结束时，设计器能够建立销售订单列表和表单，发布后自动渲染。

### 12.6 第六阶段：应用生命周期

| 任务 | 内容 | 验收 |
|---|---|---|
| P06-001 | Application Model | 应用定义 |
| P06-002 | Definition Version | 定义版本 |
| P06-003 | Dependency Analysis | 依赖检查 |
| P06-004 | Build Artifact | 构建产物 |
| P06-005 | Compatibility Check | 兼容性检查 |
| P06-006 | Preview Environment | 预览 |
| P06-007 | Application Release | 正式发布 |
| P06-008 | Rollback | 定义版本回退 |
| P06-009 | Migration Framework | 迁移框架 |
| P06-010 | Release Tests | 发布测试 |

阶段结束时，能够将设计器中的销售订单应用发布到正式运行环境。

### 12.7 第七阶段：工作体验与 AI

这部分可以与前面部分并行开发，但不能提前依赖尚未稳定的运行时接口。

| 任务 | 内容 | 验收 |
|---|---|---|
| P07-001 | Navigation Definition | 动态导航 |
| P07-002 | Workspace Definition | 工作空间 |
| P07-003 | Personal Workspace | 个人工作台 |
| P07-004 | Task Model | 任务基础模型 |
| P07-005 | Notification | 基础通知 |
| P07-006 | Intent IR | 意图结构 |
| P07-007 | Capability Discovery | 能力发现 |
| P07-008 | Change Set Generator | AI 生成增量变更 |
| P07-009 | AI Definition Assistant | 自然语言建模 |
| P07-010 | AI Permission Guard | AI 操作授权 |

注意：AI 不应成为 P01—P06 的开发前置条件。先建立确定性的定义和运行时，再让 AI 使用这些能力。

---

## 十三、如何判断 MVP 真正完成？

不能用“页面已经做出来了”“数据库表已经建好了”作为验收。

我建议建立一套端到端验收标准。

**MVP 最终验收：销售订单应用**

1. **从零创建应用**

   管理员创建销售应用，不编写业务代码。
2. **设计业务模型**

   定义客户、商品、订单和订单明细，配置关系。
3. **定义业务规则**

   设置必填、金额计算、数量校验、订单状态。
4. **设计页面**

   配置 PC 列表、手机列表、表单和详情。
5. **配置业务操作**

   创建、修改、提交、撤销订单。
6. **配置权限**

   销售人员只能查看授权范围内的订单。
7. **编译和发布**

   定义通过验证，生成不可变发布产物。
8. **实际使用**

   用户在 PC 和手机上创建和管理订单。
9. **验证业务安全**

   重复提交、并发修改、越权操作均得到正确处理。
10. **修改和升级**

    增加一个字段、调整页面布局，发布新版本，原有订单不丢失。

另外建议增加一个特别重要的验收：

**业务应用升级后，已经发生的业务事实不能因为定义变化而被错误解释。**

例如：

- 老订单的历史金额不能因为新计算公式变化而自动改变。
- 已经提交的订单不能因为新版本状态机增加了状态就变成非法数据。
- 正在运行的流程必须明确使用旧版本还是迁移到新版本。
- 字段类型变化必须有明确迁移策略。
- 用户权限变化必须按新的授权策略执行，而不是沿用旧的缓存授权。

这比单纯的 CRUD 测试更能证明平台架构是否成熟。

---

## 十四、整体架构中还需要提前解决的六个关键风险

在正式进入开发之前，我认为还有六个问题值得特别关注。

#### 14.1 BDM 会不会变成过于复杂的万能模型？

这是最大的风险之一。

如果所有业务概念都要先抽象成统一元模型，再通过层层映射才能使用，最终设计器可能非常难用，运行时也会很复杂。

我的建议：

- BDM 只承载真正通用的业务语义。
- 专业领域可以通过扩展定义表达。
- 不要为了理论完整性，把所有行业概念都放进核心模型。
- 普通用户只接触业务语言，专业人员才接触底层模型。

#### 14.2 编译器会不会成为所有功能的瓶颈？

Compiler 不应承担所有运行时工作。

建议区分：

| 阶段 | 处理内容 |
|---|---|
| 定义时 | Schema、语义、依赖、类型 |
| 编译时 | 生成运行计划、索引计划、UI 计划 |
| 运行时 | 权限、数据访问、业务校验、执行 |
| 发布时 | 兼容性、依赖锁定、迁移检查 |

不要每次用户打开页面，都重新完整编译应用。

#### 14.3 JSONB 会不会导致后期性能失控？

JSONB 是动态模型的基础，但不是性能优化的万能方案。

必须有：

- 字段查询频率统计；
- 索引策略；
- 重要字段投影；
- 查询成本预算；
- 大数据量分页策略；
- 历史数据归档；
- 业务记录与分析数据分离的演进路径。

尤其不能允许业务用户无限制地创建复杂跨实体查询。

#### 14.4 UI Runtime 会不会被设计成固定模板系统？

这是你前面特别关注的问题。

我的建议是：

- 页面类型只负责提供初始结构。
- 页面布局采用约束式布局。
- View 可以在多个 Page 中复用。
- PC 和手机可以有不同布局。
- 组件通过 Manifest 扩展。
- 交互行为引用正式 Operation。
- 不限制页面只能使用固定的几个区域。

但同时也不建议第一版支持任意像素定位和任意 JavaScript。

要做到的是**自由表达业务界面，而不是自由执行任意程序**。

#### 14.5 AI 会不会最终变成另一个不受控的开发平台？

必须始终坚持：

AI 负责理解意图、发现能力、提出变更；平台负责验证、编译、授权和执行。

AI 可以生成复杂的定义，但不能拥有绕过定义体系的第二条执行通道。

#### 14.6 会不会过早追求通用性？

这是低代码平台非常常见的陷阱。

我建议每增加一个抽象层，都问三个问题：

1. 它是否解决了两个以上真实业务场景的重复问题？
2. 它是否让业务设计更简单，而不是更复杂？
3. 它是否有独立的验收方式？

如果三个问题都无法回答，就先不要增加这个抽象。

---

## 十五、我建议最终形成的设计文档体系

前面研究内容已经相当庞大。为了避免继续累积散乱的文档，我建议从现在开始建立一个正式的设计文档体系。

| 文档编号 | 文档名称 | 内容 |
|---|---|---|
| DOC-001 | 平台产品定位与设计原则 | 目标、用户、产品边界 |
| DOC-002 | 总体技术架构 | 六层架构、模块边界 |
| DOC-003 | 企业业务本体与 BDM | 对象、字段、关系、领域 |
| DOC-004 | 业务规则与表达式引擎 | Rule、Expression、Decision |
| DOC-005 | BQM 查询体系 | 查询 IR、查询安全、统计 |
| DOC-006 | Operation 与 Workflow | 执行计划、事务、幂等 |
| DOC-007 | 身份、组织与授权 | Identity、RBAC、ABAC、ReBAC |
| DOC-008 | 事件与工作管理 | Event、Task、WorkItem、Notification |
| DOC-009 | UI Runtime 与设计器 | 页面、组件、交互、响应式 |
| DOC-010 | 工作空间与多端体验 | Workspace、导航、个人工作台 |
| DOC-011 | 集成与连接器 | API、Webhook、同步、MCP、设备 |
| DOC-012 | 数据存储与迁移 | PostgreSQL、JSONB、索引、事务 |
| DOC-013 | 应用编译与发布 | Compiler、Artifact、Release |
| DOC-014 | AI 协同开发体系 | Intent、Change Set、工程 Agent |
| DOC-015 | 工程规范与开发实施 | ADR、任务包、测试、CI/CD |
| DOC-016 | MVP 实施蓝图 | 第一版范围、任务树、验收标准 |

这里要特别区分两种文档：

- **设计规范：** 说明系统最终应该是什么样。
- **实施规范：** 说明工程团队应该按照什么顺序、什么约束实现。

两者不能混成一份过于庞大的文档。

---

## 十六、最终架构决策总结

经过这次整体收敛，我建议把第一版的核心技术决策暂时冻结为以下内容。

| 决策领域 | 当前建议 |
|---|---|
| 产品形态 | 元数据驱动的企业低代码应用平台 |
| 前端 | Vue 3 + TypeScript |
| 数据库 | PostgreSQL |
| 动态数据 | 关系型列 + JSONB |
| 后端 | 保持语言开放，先做原型验证 |
| 部署形态 | 模块化单体 + 后台 Worker |
| 业务定义 | 统一 BDM |
| 查询体系 | BQM |
| 业务执行 | Operation Runtime + BEP |
| 规则体系 | 受限类型化表达式 + 规则引擎 |
| 权限 | RBAC + ABAC + ReBAC 混合 |
| UI | 元数据驱动 Vue Runtime |
| 设计器 | 业务数据、行为、页面、治理、工作体验设计 |
| AI | Intent + Capability + Change Set |
| API | REST + OpenAPI |
| 事件 | PostgreSQL Outbox + Worker 起步 |
| 发布 | 不可变 Application Artifact |
| 工程方式 | 契约优先、规范驱动、AI 增量开发 |
| MVP 验证 | 完整销售订单应用 |

这些决策可以作为第一版架构基线，但还不应全部视为已经完成技术验证的最终结论。尤其是后端语言、表达式引擎和运行时编译方式，应该通过小规模原型验证后再正式冻结。

---

## 十七、下一步：不要马上写代码，先做三个架构验证原型

这是我认为最值得执行的建议。

在正式开发之前，不需要先把所有模块都实现。先做三个小型原型，能够排除最重要的技术风险。

[原型 A · 最高优先级]

**动态业务模型与数据运行时**

验证：

- JSON Schema 定义 Entity 和 Field。
- 定义主从关系。
- 编译存储映射。
- 动态 CRUD。
- JSONB 索引。
- 多部门记录权限。
- 并发修改保护。

目标：证明动态业务数据能够可靠运行。

---

[原型 B · 最高优先级]

**业务操作与执行引擎**

验证：

- Operation Definition。
- 类型化表达式。
- 前置条件和业务不变量。
- 状态机。
- 数据库事务。
- 幂等。
- Outbox。

目标：证明动态业务定义不仅能存数据，还能可靠改变业务状态。

---

[原型 C · 第二优先级]

**动态 UI 与设计器**

验证：

- UI Definition。
- 组件注册。
- 列表和表单渲染。
- 页面交互调用 Operation。
- PC 和手机不同布局。
- 页面预览和发布。

目标：证明业务定义可以生成真正可用、可扩展的应用界面。

三个原型最好使用同一套业务定义样例和同一组 API 契约，最终组合成一个最小销售订单应用。

**我建议下一阶段就进入《低代码平台核心技术原型设计与验证规范》。**

这一次不再继续增加平台功能概念，而是逐个验证最关键的技术假设，最终产出：

1. 第一版正式目录结构。
2. 完整的核心 JSON Schema。
3. PostgreSQL 初始数据库结构。
4. 前后端 API 契约。
5. Runtime ABI 第一版。
6. 三个原型的详细开发任务包。
7. 自动化测试和验收用例。
8. 后端语言的对比验证结果。

这样就能从目前的架构研究，真正进入可以交给 AI 编程模型逐项实施的阶段。
