# DOC-019：低代码平台协议优先架构、独立工程边界与多 AI Agent 协同开发规范

> **研究系列**：低代码平台研究文档 · 第 22 篇 / 共 22 篇  
> **原始来源**：ChatGPT 会话《低代码平台设计方案 (3)》· 第 2 轮助手回复 · https://chatgpt.com/share/6b2fd476-c3ac-83ec-bf6e-0a37d8fb7314  
> **原文标题**：DOC-019：低代码平台协议优先架构、独立工程边界与多 AI Agent 协同开发规范  
> **触发提问**：**继续研究并生成《低代码平台协议优先架构、独立工程边界与多 AI Agent 协同开发规范》**  
> **整理说明**：正文为会话原文，仅统一了标题层级并移除界面提示语；引用链接保留原样。

---

我建议将这份规范定位为整个低代码平台的**最高级工程架构规范之一**，优先级高于具体模块的实施文档。

这次不仅整理上一轮的想法，还需要解决几个实际落地问题：

1. 如何划分独立工程，避免拆得过细或过粗。
2. 如何定义真正完整的协议，而不只是 API 请求和响应。
3. 如何保证不同 Agent 不会擅自修改其他项目或重复实现业务逻辑。
4. 如何让不同技术栈、不同模型实现的项目真正兼容。
5. 如何在保持模块独立的同时，处理跨模块事务、权限、事件和数据一致性。
6. 如何自动发现架构违规，而不是依靠人工检查文档。
7. 如何在协议升级时，避免所有项目被迫同时修改。

还有一个重要的架构取舍：**独立工程是开发和治理边界，不是微服务部署要求。** 第一阶段仍然采用模块化单体，先证明独立开发、契约兼容和集成验收可以成立，再考虑物理拆分。

以下是完整的独立工程规范。

**文档编号：** DOC-019  
**文档类型：** 平台级架构规范 / 工程治理规范  
**适用范围：** 低代码平台所有工程项目、模块、协议、开发人员及 AI Agent  
**文档状态：** 架构设计基线，实施前需完成评审和定稿  
**优先级：** 高于各模块的具体工程实施规范  
**关联文档：** DOC-001 至 DOC-018、DOC-020 及后续所有工程实施文档

---

## 第一章：文档目标与核心原则

### 1.1 建设背景

本低代码平台包含业务定义、数据存储、查询、权限、业务操作、流程、事件、集成、页面渲染、设计器、AI 助手等多个复杂子系统。

这些子系统之间存在大量依赖关系。

如果采用传统的集中式开发方式，容易出现：

1. 不同开发人员对业务概念理解不一致。
2. 一个模块为了完成自身功能，直接修改其他模块的内部实现。
3. 不同模块重复实现同一业务逻辑。
4. 模块之间形成隐式依赖，导致局部修改影响整个系统。
5. 接口变更无法及时通知所有调用方。
6. AI Agent 为完成当前任务，擅自扩大修改范围。
7. 不同模型生成的代码在单独运行时正常，组合后出现语义冲突。
8. 系统越来越依赖少数掌握整体代码和架构的人。

这些问题在多个 AI Agent 并行开发时会进一步放大。

因此，本平台采用一种新的工程组织方式：

**协议优先、边界隔离、独立实现、自动验证、统一集成。**

平台首先定义各工程之间的正式协议和责任边界，再由不同团队或 AI Agent 独立实现各自负责的工程。

各工程只能通过正式协议交互，不允许依赖其他工程的私有实现。

### 1.2 总体目标

本规范需要实现以下目标：

- 工程可以独立开发、构建、测试和修复。
- 不同 AI 模型可以分别承担不同工程的实现任务。
- 工程之间不需要共享完整代码上下文。
- 工程内部实现可以独立替换。
- 不同语言实现可以遵守相同协议。
- 模块之间不存在未经批准的跨层访问。
- 业务逻辑具有唯一权威责任方。
- 协议变化能够被自动检测和管理。
- 工程集成能够通过自动化测试验证。
- 整个平台能够持续演进，而不依赖单一模型或开发者。

### 1.3 核心架构原则

#### P1：协议优先

所有跨工程交互必须有正式协议。

先定义协议，再实现功能。

不得先让多个 Agent 自由开发，最后再尝试通过接口将它们拼接起来。

#### P2：职责唯一

每一个正式业务概念、数据事实和权威执行行为，都必须有明确的责任归属。

不允许多个工程同时成为同一业务事实的权威来源。

#### P3：实现独立

每个工程可以独立选择内部实现方式。

只要满足公开协议、运行时要求和测试标准，就不应限制其内部技术细节。

#### P4：依赖显式

工程只能依赖声明过的公开协议和批准的外部依赖。

禁止依赖其他工程的私有类、私有数据库表、内部文件结构和未公开函数。

#### P5：边界可验证

工程边界必须能够通过代码依赖检查、数据库权限、契约测试和集成测试进行验证。

不能仅依赖文档约束。

#### P6：实现可替换

任何一个工程都应该能够在不修改其他工程内部实现的情况下被替换。

替换的前提是新实现通过相同的协议符合性测试。

#### P7：渐进式分布式

逻辑工程独立不代表必须独立部署。

第一阶段使用模块化单体和独立 Worker，避免过早引入分布式系统复杂度。

#### P8：AI 受约束开发

AI Agent 不是架构决策者。

Agent 必须在明确的项目职责、任务范围、协议版本和修改权限内工作。

#### P9：机器可验证

重要约束应尽可能转化为 JSON Schema、OpenAPI、测试代码、依赖规则、静态检查和 CI 门禁。

#### P10：架构变更显式化

任何影响工程边界、协议、数据所有权、事务语义和安全边界的变更，都必须经过正式变更流程。

---

## 第二章：平台工程架构模型

### 2.1 三种边界必须区分

本平台必须区分以下三种边界。

| 边界 | 定义 | 是否必须独立 |
|---|---|---|
| 逻辑模块边界 | 业务职责和能力归属 | 必须 |
| 工程项目边界 | 代码、开发、测试和维护的归属 | 必须 |
| 部署进程边界 | 是否运行在独立进程或服务 | 不必须 |

例如：

Business Definition Runtime 和 Business Data Runtime 必须具有独立职责、独立工程和正式协议。

但是第一阶段可以编译进同一个 ASP.NET Core 后端程序。

以后如果业务数据运行时需要独立扩容，可以再将其部署成独立服务。

不能因为两个工程独立，就强制要求它们通过 HTTP 通信。

### 2.2 五层工程体系

平台工程体系划分为五个层次。

#### E0：平台宪法与架构治理层

负责：

- 平台架构原则。
- 模块职责划分。
- 工程边界。
- 依赖约束。
- 数据所有权。
- 安全原则。
- 协议变更治理。
- 架构决策记录。

不承担具体业务功能实现。

#### E1：平台公共协议层

负责定义：

- 跨工程数据结构。
- 请求和响应协议。
- 行为语义。
- 错误规范。
- 身份上下文。
- 事务和一致性规则。
- 版本兼容规则。
- 标准测试用例。

这是所有工程共同依赖的权威契约中心。

#### E2：独立工程实现层

每个工程独立实现自身负责的业务能力。

包括：

- 身份与组织。
- 授权与审计。
- 业务定义。
- 数据运行时。
- 查询运行时。
- 业务执行。
- 事件与工作管理。
- 集成运行时。
- 应用生命周期。
- UI Runtime。
- 设计器。
- 工作空间。
- AI 助手。
- 平台基础设施。

#### E3：集成与验证层

负责：

- 工程依赖解析。
- 协议版本兼容检查。
- Provider Conformance。
- Consumer Contract Tests。
- 集成测试。
- 端到端测试。
- 安全测试。
- 性能测试。
- 统一构建和发布。

不直接替代各工程的业务实现。

#### E4：AI 工程协同层

负责：

- AI Agent 项目分配。
- 任务拆分。
- 上下文管理。
- 代码变更范围限制。
- 协议变更申请。
- 自动测试和反馈。
- 集成审核。
- 任务验收。

AI 工程协同层不能绕过其他层的规则。

### 2.3 工程总体关系

```text
Platform Constitution
        |
        v
Platform Protocol Center
        |
        +-------------------------+
        |                         |
        v                         v
  Independent Projects      Conformance Tests
        |                         |
        +------------+------------+
                     |
                     v
             Integration System
                     |
                     v
             Complete Platform
                     |
                     v
          AI Engineering Governance
```

说明：

1. 所有独立项目共同依赖平台宪法和正式协议。
2. 每个项目有自己的内部实现。
3. 所有项目必须通过协议符合性测试。
4. 集成系统负责组合工程并验证整体行为。
5. AI 工程协同系统管理开发任务，但不直接承担业务执行责任。

---

## 第三章：工程项目划分与责任归属

### 3.1 工程划分原则

不是每个类、每个功能或者每个逻辑子模块都应该成为独立工程。

一个工程应当具备：

1. 明确且相对独立的业务责任。
2. 相对稳定的对外协议。
3. 独立的内部实现和测试体系。
4. 明确的数据所有权。
5. 可独立交付的功能价值。
6. 能够由一个 Agent 或一个小型 Agent 团队负责。

工程粒度太大，会重新形成上下文庞大的集中式开发。

工程粒度太小，会导致大量细碎接口、依赖和协调成本。

建议以业务责任和独立交付能力作为主要划分依据。

### 3.2 首批工程项目

建议建立以下独立工程。

| 编号 | 工程项目 | 核心责任 |
|---|---|---|
| P01 | Platform Protocols | 平台公共协议 |
| P02 | Identity & Organization | 身份和组织 |
| P03 | Authorization & Audit | 权限决策和审计 |
| P04 | Business Definition | BDM、定义解析和校验 |
| P05 | Business Data Runtime | 动态业务数据存储和 CRUD |
| P06 | Query Runtime | BQM、查询编译和执行 |
| P07 | Operation Runtime | 业务操作和事务执行 |
| P08 | Rule & State Runtime | 规则、计算和状态机 |
| P09 | Event & Workflow Runtime | 事件、流程和任务 |
| P10 | Integration Runtime | API、Webhook、连接器和同步 |
| P11 | Application Lifecycle | 编译、版本和发布 |
| P12 | UI Runtime | 页面、列表、表单和交互渲染 |
| P13 | Designer Workbench | 可视化设计器 |
| P14 | Workspace Runtime | 工作空间、导航和个人工作台 |
| P15 | AI Assistant Runtime | Intent、AI 查询和业务协助 |
| P16 | Platform Infrastructure | 文件、日志、配置、Worker 等基础设施 |
| P17 | Integration & Verification | 统一集成和自动化验收 |

上述项目是工程责任边界，不代表最终必须有 17 个独立部署服务。

### 3.3 各工程详细责任

#### P01：Platform Protocols

负责：

- 公共数据结构。
- 通信协议。
- 统一错误规范。
- 版本兼容规范。
- 协议测试样例。
- 协议文档和变更记录。

不负责：

- 业务运行时。
- 数据库业务表。
- 实际业务规则执行。
- 页面渲染。
- 业务操作执行。

#### P02：Identity & Organization

负责：

- 用户和账号。
- 身份认证。
- 部门和组织。
- 用户部门关系。
- 当前激活部门验证。
- 服务主体和 AI Agent 身份。
- 组织上下文。

不负责：

- 权限规则的最终决策。
- 业务记录的可见范围计算。
- 页面菜单权限。

#### P03：Authorization & Audit

负责：

- RBAC、ABAC、ReBAC 授权决策。
- Object、Record、Operation、Field、Query Policy。
- 权限上下文和授权结果。
- 授权版本。
- 授权审计。
- 数据访问和操作审计。

不负责：

- 用户认证。
- 自行创建业务记录。
- 修改业务状态。
- 替代 Operation Runtime。

#### P04：Business Definition

负责：

- Application、Domain、Entity、Field。
- Relationship。
- Value Type。
- Definition Version。
- JSON Schema 校验。
- Semantic Validation。
- 定义依赖关系。
- 定义解析和规范化。

不负责：

- 业务记录存储。
- 动态 SQL 执行。
- 业务操作执行。
- UI 页面渲染。

#### P05：Business Data Runtime

负责：

- Storage Mapping。
- 业务记录存储。
- CRUD。
- Reference 验证。
- 主从明细持久化。
- 多对多关系存储。
- 乐观锁。
- 本地数据事务。
- 数据迁移接口。

不负责：

- 业务流程。
- 业务状态转换。
- 页面逻辑。
- 自行定义权限规则。
- 自行生成业务查询语义。

#### P06：Query Runtime

负责：

- BQM Query IR。
- 查询定义校验。
- 查询计划生成。
- SQL 编译。
- 查询执行。
- 分页、排序、聚合。
- 查询成本控制。
- 查询结果字段授权处理。

不负责：

- 业务数据写入。
- 业务状态修改。
- 自行决定用户身份。
- 自行定义业务对象结构。

#### P07：Operation Runtime

负责：

- 正式业务操作。
- Operation Definition。
- 执行上下文。
- 前置条件。
- 业务操作授权协调。
- 操作事务边界。
- 幂等。
- 并发控制。
- 执行结果。
- 业务审计协调。
- Outbox 写入协调。

不负责：

- UI 交互。
- 任意 SQL。
- 自行绕过规则引擎。
- 自行绕过权限引擎。

#### P08：Rule & State Runtime

负责：

- Expression AST。
- 受限表达式执行。
- 字段计算。
- Validation。
- Invariant。
- Decision。
- State Machine。
- Transition Guard。
- 规则版本。

不负责：

- 任意代码执行。
- 业务记录直接持久化。
- 自行发布外部事件。
- 取代 Operation Runtime 执行业务副作用。

#### P09：Event & Workflow Runtime

负责：

- Domain Event。
- Integration Event。
- Outbox/Inbox。
- Event Subscription。
- Workflow Definition/Instance。
- HumanTask。
- WorkItem。
- 异步执行和重试。
- 死信和重放。

不负责：

- 直接修改任意业务记录。
- 绕过正式 Operation 执行副作用。
- 自行判断授权。

#### P10：Integration Runtime

负责：

- Connector。
- External API。
- Webhook。
- 文件交换。
- 数据同步。
- 外部事件映射。
- 外部凭据引用。
- 集成执行记录。

不负责：

- 将外部系统状态直接认定为内部业务事实。
- 直接修改业务记录。
- 将外部 API 暴露为无限制内部能力。

#### P11：Application Lifecycle

负责：

- Application Version。
- Definition Package。
- Dependency Manifest。
- 编译。
- 构建产物。
- Release。
- Deployment。
- Migration Plan。
- 版本回滚和兼容性检查。

不负责：

- 自行执行任意业务操作。
- 修改已经发布的不可变产物。

#### P12：UI Runtime

负责：

- Page Definition。
- View Definition。
- Layout。
- Component Registry。
- 页面渲染计划。
- 动态表单和列表。
- Interaction Runtime。
- PC/手机响应式布局。

不负责：

- 业务数据直接持久化。
- 业务规则最终执行。
- 权限最终决策。
- 任意 SQL 和任意 JS 执行。

#### P13：Designer Workbench

负责：

- 业务建模器。
- 模块设计器。
- 页面设计器。
- 交互设计器。
- 业务行为设计器。
- 设计时预览。
- Change Set。
- 设计诊断。

不负责：

- 自行成为业务定义的权威存储。
- 自行执行正式业务操作。
- 绕过编译和发布流程。

#### P14：Workspace Runtime

负责：

- Workspace。
- Navigation。
- Widget。
- Personal Workspace。
- Task Center 聚合视图。
- 用户工作入口。

不负责：

- 自行实现业务查询引擎。
- 自行定义业务权限。
- 自行修改业务状态。

#### P15：AI Assistant Runtime

负责：

- Intent。
- Capability Discovery。
- Context Package。
- AI 计划生成。
- Change Set 生成。
- AI 查询和业务协助。
- 用户确认流程。
- AI 执行追踪。

不负责：

- 任意 SQL。
- 任意数据库写入。
- 绕过 Operation Runtime。
- 自行赋予权限。
- 自主发布未经确认的正式业务定义。

#### P16：Platform Infrastructure

负责：

- 日志。
- 配置。
- 文件服务。
- Worker 基础设施。
- 缓存基础设施。
- 统一 Trace。
- 基础运行环境。
- 密钥和凭据基础设施接口。

不负责：

- 业务领域逻辑。
- 业务权限判断。
- 业务状态转换。

#### P17：Integration & Verification

负责：

- 工程组合。
- 依赖检查。
- 兼容性矩阵。
- 集成测试。
- 端到端测试。
- 性能和安全测试。
- 构建发布流水线。

不负责：

- 修改业务工程内部实现来掩盖问题。
- 代替业务工程定义接口。
- 绕过协议测试。

---

## 第四章：协议中心设计

### 4.1 协议中心的定位

Platform Protocols 是独立工程，也是平台所有工程共同遵守的权威契约来源。

它不是一个普通的公共代码库。

它包含的是：

- 数据契约。
- 行为契约。
- 通信契约。
- 语义契约。
- 安全契约。
- 事务契约。
- 版本契约。
- 标准测试契约。

协议中心不应依赖任何一个业务工程的内部实现。

### 4.2 协议分类

协议分为以下类别。

#### A. Common Protocol

公共基础协议：

- Identifier。
- Version。
- Timestamp。
- Decimal。
- Pagination。
- Correlation。
- Trace。
- Error。
- Diagnostic。
- File Reference。

#### B. Identity Context Protocol

身份和组织上下文：

- Principal。
- Initiator。
- Delegated Actor。
- Current Department。
- Execution Source。
- Session Context。
- Service Principal。
- AI Agent Identity。

#### C. Definition Protocol

业务定义：

- Application Definition。
- Domain Definition。
- Entity Definition。
- Field Definition。
- Relationship Definition。
- Definition Version。
- Definition Reference。
- Definition Diagnostic。

#### D. Data Protocol

数据运行时：

- Create Record。
- Read Record。
- Update Record。
- Delete Record。
- Record Reference。
- Storage Mapping。
- Transaction Context。
- Optimistic Concurrency。

#### E. Query Protocol

查询运行时：

- Query IR。
- Filter AST。
- Projection。
- Relationship。
- Aggregation。
- Sorting。
- Pagination。
- Query Result。
- Query Diagnostic。

#### F. Operation Protocol

业务操作：

- Operation Definition。
- Operation Request。
- Execution Context。
- Execution Plan。
- Idempotency。
- Operation Result。
- Compensation。
- Execution Status。

#### G. Authorization Protocol

授权：

- Authorization Request。
- Authorization Decision。
- Record Scope。
- Field Permission。
- Operation Permission。
- Query Policy。
- Obligations。
- Authorization Trace。

#### H. Rule & State Protocol

规则和状态：

- Expression AST。
- Rule Definition。
- Validation Result。
- Decision Result。
- State Machine。
- Transition Request。
- Transition Result。

#### I. Event Protocol

事件：

- Event Envelope。
- Domain Event。
- Integration Event。
- Outbox Message。
- Inbox Message。
- Event Subscription。
- Delivery Result。

#### J. UI Protocol

页面：

- Page Definition。
- View Definition。
- Component Manifest。
- Layout Definition。
- Interaction Definition。
- UI Render Plan。
- UI Diagnostic。

#### K. Integration Protocol

外部集成：

- Connector Manifest。
- Connection Definition。
- External API Contract。
- Webhook Envelope。
- Sync Checkpoint。
- File Exchange。
- External Identity Mapping。

### 4.3 协议必须定义语义，而不只是字段

每一个协议至少包括：

| 维度 | 定义要求 |
|---|---|
| Structure | 字段、类型、格式、必填和可选 |
| Meaning | 字段和操作的业务含义 |
| Preconditions | 执行前必须满足的条件 |
| Behavior | 成功和失败时的行为 |
| Context | 身份、部门、版本、执行来源 |
| Authorization | 谁负责授权和执行 |
| Consistency | 事务、幂等、并发和顺序 |
| Error | 错误码和恢复方式 |
| Compatibility | 升级、兼容和废弃 |
| Observability | Trace、审计和诊断 |

例如 CreateRecord 协议不能只定义：

```json
{
  "entity_id": "customer",
  "data": {
    "name": "张三"
  }
}
```

还必须定义：

- entity_id 是稳定的定义 ID，不是数据库临时主键。
- 使用哪个已发布定义版本。
- data 的字段标识规则。
- Missing、Null、Value 的区别。
- 系统字段是否允许客户端传入。
- Reference 如何验证。
- 当前部门如何确定。
- 授权在哪里执行。
- 幂等键如何处理。
- 乐观锁是否适用。
- 失败后是否产生部分结果。
- 返回结果包含哪些字段。
- 权限不足时返回什么错误。

### 4.4 协议与传输方式分离

业务协议不得绑定 HTTP、gRPC、消息队列或具体编程语言。

例如：

CreateRecord 是业务能力。

可以有以下不同适配方式：

- 进程内函数调用。
- REST API。
- 消息请求/响应。
- 后台 Worker 调用。

但所有适配方式必须遵循相同的业务语义。

协议层定义业务交互，传输层定义如何传递。

### 4.5 协议格式与工具

建议使用以下工具。

| 用途 | 推荐标准 |
|---|---|
| JSON 数据结构 | JSON Schema 2020-12 |
| HTTP API | OpenAPI |
| 事件消息 | AsyncAPI |
| 类型和枚举 | JSON Schema / OpenAPI Schema |
| 语义说明 | Markdown |
| 架构决策 | ADR |
| 标准示例 | JSON/YAML |
| 契约验证 | 自动化测试 |
| 兼容性检查 | Schema/API Diff 工具 |

注意：

1. JSON Schema 负责结构校验，不负责全部业务语义。
2. OpenAPI 负责 HTTP 接口描述，不代表业务协议已经完整。
3. AsyncAPI 用于消息交互描述，不代表事件处理语义可以省略。
4. Markdown 负责解释语义，不应成为唯一可验证的协议来源。

---

## 第五章：协议的权威性和数据所有权

### 5.1 唯一事实来源

每一个正式业务事实必须有唯一权威来源。

例如：

| 业务事实 | 权威工程 |
|---|---|
| 用户身份 | Identity |
| 当前组织上下文 | Identity |
| 授权结果 | Authorization |
| Entity 定义 | Business Definition |
| Field 类型定义 | Business Definition / Type Registry |
| 业务记录 | Business Data |
| 查询语义 | Query Runtime |
| 业务操作结果 | Operation Runtime |
| 规则定义 | Rule & State |
| 业务事件 | Event Runtime |
| 页面定义 | UI Definition / Designer |
| 应用发布版本 | Application Lifecycle |

其他工程可以保存缓存、索引、投影或只读副本，但不能擅自将其变成权威事实来源。

### 5.2 数据所有权

第一阶段可以使用一个 PostgreSQL 实例，但必须建立逻辑 Schema 所有权。

建议：

```text
platform
    基础平台数据

identity
    身份与组织数据

authorization
    权限与授权数据

definition
    业务定义数据

business
    业务记录数据

execution
    操作和流程执行数据

event
    事件和消息数据

integration
    外部集成数据

application
    应用版本和发布数据

infrastructure
    基础设施数据
```

具体 Schema 的归属必须与工程责任矩阵保持一致。

### 5.3 禁止直接访问其他工程私有数据

例如：

- UI Runtime 不允许直接读取 business.business_record。
- AI Runtime 不允许直接修改 definition.definition_version。
- Query Runtime 不允许修改业务记录。
- Workflow Runtime 不允许直接更新订单状态。
- Integration Runtime 不允许直接将外部状态写入业务 JSONB。

它们必须通过正式模块接口或协议获取能力。

### 5.4 数据库访问约束

需要使用多种机制共同保护边界：

1. 数据访问层模块化。
2. 每个工程拥有自己的 Repository。
3. 数据库 Schema 和表所有权明确。
4. 数据库账号尽可能遵循最小权限。
5. 静态代码扫描禁止跨工程私有访问。
6. 集成测试检查越权写入。
7. 禁止将数据库连接和内部 Repository 暴露给外部模块。

在模块化单体阶段，某些工程可以通过受控的内部事务适配器参与同一个数据库事务，但不得因此获得任意访问其他工程私有表的权利。

---

## 第六章：工程之间的依赖和通信规则

### 6.1 依赖方向

工程依赖必须显式声明。

禁止形成循环依赖。

例如：

```text
Identity
   ^
   |
Authorization
   ^
   |
Operation Runtime
   ^
   |
Workflow Runtime
```

实际系统还会存在其他依赖关系，但必须在正式依赖图中登记。

### 6.2 依赖分级

每个依赖分为：

- Required：必需依赖。
- Optional：可选依赖。
- Development：仅开发和测试依赖。
- Test：测试环境依赖。
- Adapter：通过适配器提供的可替换依赖。

每个项目必须声明依赖协议及版本。

### 6.3 禁止循环依赖

例如：

A 依赖 B，B 又依赖 A。

原则上必须重新划分公共契约，或者引入上层协调工程。

不能通过共享内部代码解决循环依赖。

### 6.4 依赖方向不等于请求链路

必须区分：

- 工程编译依赖。
- 运行时调用依赖。
- 数据读取依赖。
- 事件订阅依赖。
- 业务执行依赖。

例如 Query Runtime 可能依赖 Data Runtime 的只读访问能力，但不能因此成为 Data Runtime 的数据写入者。

### 6.5 同步与异步通信

同步调用适合：

- 读取定义。
- 查询数据。
- 权限决策。
- 执行正式操作。
- 获取配置和能力信息。

异步消息适合：

- 领域事件。
- 通知。
- 长时间任务。
- 外部集成。
- 数据同步。
- 后台计算。

不能为了形式上的独立，把所有内部调用都变成消息。

---

## 第七章：跨模块事务和一致性

### 7.1 基本原则

跨工程协作必须明确一致性等级。

每个操作应声明：

- Transaction Boundary。
- Isolation Requirement。
- Idempotency Policy。
- Concurrency Policy。
- Retry Policy。
- Compensation Policy。
- Result Uncertainty Handling。

### 7.2 本地 ACID 事务

当多个工程参与同一个必须原子提交的业务操作时，可以在模块化单体中使用统一事务协调。

例如销售订单提交：

1. 验证订单。
2. 验证库存条件。
3. 更新订单状态。
4. 写入库存预占流水。
5. 写入审计记录。
6. 写入 Outbox。

如果这些行为属于同一个本地一致性边界，必须保证全部成功或全部失败。

Operation Runtime 负责操作级事务协调。

具体数据写入仍由对应的数据所有者执行。

禁止调用方直接操作其他工程的 Repository。

事务参与方式必须通过受控的内部 Transaction Context 和模块接口定义。

不能把数据库连接作为普通公共 API 暴露。

### 7.3 长事务和 Saga

当操作涉及外部系统或无法共享本地事务时，采用 Saga。

要求：

- 每一步有独立操作 ID。
- 每一步支持幂等。
- 每一步有明确执行状态。
- 有超时和重试规则。
- 有结果未知处理。
- 有补偿操作或人工恢复机制。

补偿不是数据库回滚，而是新的业务操作。

### 7.4 Outbox 和 Inbox

事件必须遵循：

- 业务数据和 Outbox 在同一事务写入。
- Outbox 由 Worker 异步发布。
- 消费者使用 Inbox 或幂等记录去重。
- 默认至少一次投递。
- 不承诺 exactly-once。
- 必须有死信、重放和对账能力。

---

## 第八章：独立工程的标准结构

### 8.1 工程目录模板

每个独立工程采用统一目录规范。

```text
project-name/
├── README.md
├── PROJECT_CONTRACT.md
├── RESPONSIBILITIES.md
├── DEPENDENCIES.md
├── IMPLEMENTATION_PLAN.md
├── TEST_PLAN.md
├── CHANGELOG.md
├── VERSION
│
├── docs/
│   ├── architecture/
│   ├── decisions/
│   ├── operations/
│   └── troubleshooting/
│
├── contracts/
│   ├── consumed/
│   ├── provided/
│   └── adapters/
│
├── src/
│   ├── Domain/
│   ├── Application/
│   ├── Infrastructure/
│   ├── Adapters/
│   └── Host/
│
├── tests/
│   ├── Unit/
│   ├── Contract/
│   ├── Integration/
│   ├── Conformance/
│   ├── Security/
│   └── Performance/
│
├── examples/
│
├── tasks/
│   ├── active/
│   ├── completed/
│   └── backlog/
│
└── deployment/
```

不要求所有技术栈都使用相同目录名称，但职责分区必须清楚。

### 8.2 PROJECT_CONTRACT.md

必须说明：

1. 项目目标。
2. 对外提供的能力。
3. 依赖的公共协议。
4. 请求和响应语义。
5. 业务责任范围。
6. 数据所有权。
7. 安全要求。
8. 错误处理。
9. 版本兼容。
10. 不允许承担的职责。

### 8.3 RESPONSIBILITIES.md

必须明确：

- 本工程拥有的权威业务事实。
- 本工程可以修改的数据。
- 本工程不能修改的数据。
- 本工程可以调用的其他工程能力。
- 本工程禁止重复实现的能力。
- 本工程与其他工程的责任交界。

### 8.4 DEPENDENCIES.md

必须记录：

- 依赖工程。
- 依赖协议。
- 版本范围。
- 必须或可选。
- 传输方式。
- 依赖失败时的处理方式。
- 兼容性要求。

---

## 第九章：多 AI Agent 协同开发规范

### 9.1 Agent 角色

建议建立以下 Agent 角色。

#### A. Architecture Agent

负责：

- 平台架构审查。
- 工程边界审查。
- 依赖关系审查。
- ADR 审查。
- 协议变更评估。

不能自行批准重大架构变更。

#### B. Protocol Agent

负责：

- 协议设计。
- Schema 编写。
- OpenAPI/AsyncAPI 定义。
- 错误规范。
- 兼容性检查。
- 标准测试样例。

不负责业务工程实现。

#### C. Project Agent

每个独立工程有自己的 Project Agent。

负责：

- 阅读项目规范。
- 实现工程内部功能。
- 编写测试。
- 提交变更。
- 维护项目文档。

不能修改其他工程的内部代码。

#### D. Test Agent

负责：

- 契约测试。
- Provider Conformance。
- Consumer Contract Tests。
- 集成测试。
- 边界和异常测试。

#### E. Integration Agent

负责：

- 工程组合。
- 依赖验证。
- 版本兼容。
- 集成问题定位。
- 端到端验收。

不能通过修改某个工程的私有实现绕过协议问题。

#### F. Security Review Agent

负责：

- 身份和权限边界检查。
- 敏感数据访问检查。
- AI 工具调用安全检查。
- 凭据和密钥检查。
- 外部连接安全检查。

#### G. Release Agent

负责：

- 构建产物。
- 版本清单。
- 发布验证。
- 部署包。
- 回滚和发布记录。

### 9.2 Agent 开发权限

每个 Agent 必须有明确的工作范围。

例如：

```yaml
agent_assignment:
  agent_id: agent_business_data_01

  project:
    id: P05
    name: BusinessDataRuntime

  allowed_actions:
    - read_project_files
    - modify_project_source
    - modify_project_tests
    - add_internal_documentation
    - run_project_tests

  allowed_protocols:
    - definition_contract
    - data_contract
    - identity_context
    - authorization_contract

  forbidden_actions:
    - modify_other_projects
    - modify_public_protocol
    - modify_database_schema_owned_by_other_project
    - bypass_authorization
    - execute_arbitrary_sql_from_definition
    - change_platform_architecture

  required_outputs:
    - implementation_plan
    - change_manifest
    - test_report
    - unresolved_issues
```

这是 Agent 权限模型的表达示例。

实际任务系统应将其转化为可检查的项目范围和工具权限。

### 9.3 Agent 标准任务流程

所有 Agent 必须遵循以下顺序：

1. 接收任务。
2. 读取平台宪法。
3. 读取项目责任说明。
4. 读取任务涉及的协议。
5. 检查协议版本和依赖。
6. 检查现有代码。
7. 输出实现计划。
8. 执行编码。
9. 执行单元测试。
10. 执行契约测试。
11. 执行项目集成测试。
12. 输出变更清单。
13. 提交验收。
14. 根据审核结果修复。

不得跳过现状检查直接生成完整项目。

不得在没有实现计划的情况下进行大范围修改。

### 9.4 Change Manifest

每次任务必须生成变更清单。

```yaml
change_manifest:
  task_id: P05-A2-003
  project_id: P05

  base_revision: "abc123"

  changed_files:
    - src/Storage/StorageMappingResolver.cs
    - tests/Storage/StorageMappingTests.cs

  added_capabilities:
    - storage_mapping_resolution

  protocol_changes: []

  database_changes:
    - migration_004

  dependency_changes: []

  tests:
    unit: passed
    contract: passed
    integration: passed
    security: not_run

  known_issues: []

  architecture_deviation: false
```

所有修改必须能追溯到具体任务。

### 9.5 禁止事项

Agent 不得：

- 修改其他工程的代码来解决自己的问题。
- 私自改变公共协议。
- 私自新增跨工程数据库访问。
- 重复实现已有业务能力。
- 通过临时字段绕过正式定义。
- 为通过测试而删除关键测试。
- 隐藏未解决问题。
- 擅自改变安全策略。
- 将未经批准的假设写成正式业务规则。
- 将编译通过等同于功能完成。

---

## 第十章：协议变更治理

### 10.1 协议变更申请

任何公共协议变更必须提交 Protocol Change Request。

至少包括：

- 变更原因。
- 当前协议。
- 建议协议。
- 影响工程。
- 兼容性分析。
- 数据迁移影响。
- 安全影响。
- 测试变化。
- 迁移方案。
- 回滚方案。

### 10.2 协议版本

采用语义化版本管理。

建议：

MAJOR：

- 删除字段。
- 修改字段含义。
- 改变行为语义。
- 改变错误处理语义。
- 改变一致性保证。

MINOR：

- 增加向后兼容的可选字段。
- 增加新的可选能力。
- 增加新的错误代码或枚举值，但必须确认消费者能够处理未知值。

PATCH：

- 修正文档。
- 修正示例。
- 不改变行为的描述调整。

注意：新增字段并不必然兼容，必须经过实际 Schema 和消费者测试。

### 10.3 版本独立管理

必须区分：

| 版本类型 | 说明 |
|---|---|
| Protocol Version | 协议版本 |
| Component Version | 工程实现版本 |
| Definition Version | 业务定义版本 |
| Application Release | 应用发布版本 |
| Database Migration Version | 数据库迁移版本 |
| Runtime ABI Version | 运行时扩展兼容版本 |

不能混用。

### 10.4 兼容性矩阵

集成系统维护：

```yaml
compatibility:
  business_data_runtime:
    component_version: "0.3.0"

    consumes:
      definition_contract: "^1.0.0"
      data_contract: "^1.0.0"
      identity_context: "^1.0.0"

    provides:
      data_contract: "1.0.0"
```

实际兼容性不能只依赖版本号判断。

还必须执行 Schema Diff、API Diff 和 Conformance Tests。

### 10.5 废弃流程

协议废弃必须经过：

1. 标记 Deprecated。
2. 给出替代方案。
3. 明确废弃时间或条件。
4. 通知所有消费者。
5. 提供兼容期。
6. 验证消费者迁移。
7. 才能正式移除。

不得直接删除仍被其他工程使用的协议。

---

## 第十一章：契约测试和工程验收

### 11.1 测试体系

每个工程至少包含：

1. Unit Tests。
2. Contract Tests。
3. Provider Conformance Tests。
4. Consumer Contract Tests。
5. Integration Tests。
6. Security Tests。
7. Resilience Tests。
8. Performance Tests。

不要求每个简单变更都执行全部测试，但正式发布必须达到该工程的测试门槛。

### 11.2 Provider Conformance

协议提供者必须证明自己遵守协议。

例如 Business Data Runtime：

- 正确处理字段类型。
- 正确处理 Missing、Null、Value。
- 正确执行 Reference 校验。
- 正确执行乐观锁。
- 正确执行主从事务。
- 正确处理软删除。
- 正确返回错误。
- 不接受非法系统字段写入。

### 11.3 Consumer Contract

协议消费者必须证明自己正确使用协议。

例如 UI Runtime：

- 只能通过正式 Query Protocol 查询。
- 只能通过 Operation Protocol 执行业务操作。
- 不直接修改业务记录。
- 能正确处理标准错误。
- 能正确处理异步状态。
- 能正确处理未知执行结果。
- 不绕过服务端权限。

### 11.4 Protocol Reference Simulator

协议中心应提供参考模拟器。

它用于在真实 Provider 尚未完成时支持 Consumer 开发。

例如 Data Protocol Simulator 可以模拟：

- 正常记录创建。
- 记录不存在。
- 权限拒绝。
- 字段验证失败。
- 版本冲突。
- 网络超时。
- 重复请求。
- 执行结果未知。

模拟器必须使用正式协议和标准测试数据。

不能由 Agent 随意生成与真实协议不一致的 Mock。

### 11.5 测试门禁

建议 CI 设置以下门禁：

- Schema Validation 必须通过。
- OpenAPI/AsyncAPI 规范检查必须通过。
- 协议兼容检查必须通过。
- 单元测试必须通过。
- Provider/Consumer Conformance 必须通过。
- 架构依赖规则必须通过。
- 安全扫描不得有未处理的阻断级问题。
- 集成测试必须通过。

测试未通过不得进入正式集成主干。

---

## 第十二章：统一集成工程

### 12.1 集成工程职责

P17 负责将独立工程组合为可运行平台。

它维护：

- 工程注册表。
- 工程版本清单。
- 协议依赖清单。
- 兼容性矩阵。
- 集成构建配置。
- 集成测试环境。
- 端到端验收用例。
- 发布清单。

### 12.2 工程注册表

每个工程提供机器可读的 Manifest。

```yaml
project_id: P05
project_name: BusinessDataRuntime

component_version: 0.3.0

provided_contracts:
  - id: data_contract
    version: 1.0.0

consumed_contracts:
  - id: definition_contract
    range: "^1.0.0"

  - id: identity_context
    range: "^1.0.0"

  - id: authorization_contract
    range: "^1.0.0"

runtime:
  deployment_mode:
    - in_process
    - standalone_service

database:
  schema_owner:
    - business

conformance_profile: business_data_runtime_v1
```

这是逻辑示例，正式字段由协议中心统一定义。

### 12.3 集成构建

集成系统必须能够：

1. 获取所有工程版本。
2. 获取协议依赖。
3. 解析版本兼容性。
4. 检查缺失依赖。
5. 检查循环依赖。
6. 检查重复能力。
7. 组合工程。
8. 执行集成测试。
9. 生成完整构建清单。

### 12.4 集成问题分类

出现问题时，必须先确定责任类别：

- Protocol Defect：协议设计缺陷。
- Provider Defect：协议提供者实现错误。
- Consumer Defect：调用方使用错误。
- Integration Defect：组合或适配错误。
- Infrastructure Defect：运行环境问题。
- Architecture Defect：责任边界或依赖设计错误。
- Data Defect：数据迁移或数据质量问题。

不得把所有集成失败都归咎于某个工程。

---

## 第十三章：代码仓库和部署组织

### 13.1 第一阶段建议采用多工程目录或多仓库均可

不应过早将所有工程分别建立独立远程仓库。

建议初期采用统一工作区：

```text
lowcode-platform/
├── governance/
│   ├── constitution/
│   ├── architecture/
│   ├── adr/
│   └── policies/
│
├── platform-protocols/
│
├── projects/
│   ├── identity/
│   ├── authorization/
│   ├── business-definition/
│   ├── business-data/
│   ├── query-runtime/
│   ├── operation-runtime/
│   ├── rule-state-runtime/
│   ├── event-workflow/
│   ├── integration-runtime/
│   ├── application-lifecycle/
│   ├── ui-runtime/
│   ├── designer-workbench/
│   ├── workspace-runtime/
│   ├── ai-assistant/
│   ├── infrastructure/
│   └── integration-verification/
│
├── integration/
│   ├── composition/
│   ├── test-environment/
│   ├── compatibility/
│   └── release/
│
├── tasks/
│   ├── global/
│   ├── projects/
│   └── integration/
│
└── deployment/
    ├── development/
    ├── test/
    └── production/
```

每个 project 在代码结构、依赖和测试方面保持独立。

未来需要时，可以把单个 project 迁移到独立仓库。

### 13.2 为什么不建议第一天就建立大量独立 Git 仓库

多仓库会带来：

- 跨仓库版本协调。
- 依赖包发布。
- 分支管理。
- CI 流水线。
- 权限配置。
- 版本回退。
- 多 Agent 同步成本。

如果协议还不稳定，过早拆仓会增加成本。

建议先验证工程边界和协议，再逐步拆分仓库。

### 13.3 部署模式

第一阶段：

- 一个主要后端宿主。
- 多个独立模块程序集。
- 独立 Worker。
- 一个 PostgreSQL 实例。
- 统一日志和 Trace。
- 模块间使用受控接口。

后续可以根据需求将高负载或需要隔离的工程独立部署。

---

## 第十四章：技术栈与跨语言实现

### 14.1 不绑定单一实现语言

协议必须保持语言无关。

建议：

- 前端：Vue3 + TypeScript。
- 主原型后端：C# / .NET。
- 数据库：PostgreSQL。
- 数据结构：JSON Schema。
- HTTP 契约：OpenAPI。
- 消息契约：AsyncAPI。

其他工程可以采用 Java、Go 或其他合适技术，但必须遵守同一协议。

### 14.2 不共享语言专属领域模型

禁止把 C# Domain Entity 当作跨工程协议。

例如：

```csharp
public class Customer
{
    public Guid Id { get; set; }
    public string Name { get; set; }
}
```

它只能是某个工程内部模型。

跨工程应使用正式协议中的语言无关结构。

### 14.3 共享 SDK 的边界

允许提供：

- JSON Schema。
- OpenAPI Client。
- 错误码常量。
- 类型化 DTO。
- Decimal 编解码工具。
- Trace Context 工具。
- 标准测试数据。

不允许共享：

- 私有 Repository。
- 私有 ORM Entity。
- 业务内部 Service。
- 数据库连接。
- 内部状态对象。
- 隐式业务规则实现。

共享 SDK 必须是协议的便利实现，不是协议本身。

---

## 第十五章：AI Agent 的上下文管理

### 15.1 解决上下文过大的问题

每个 Agent 不应读取整个低代码平台所有设计文档。

必须使用按需上下文包。

一个项目的标准 Context Package 包括：

1. 平台宪法摘要。
2. 项目责任说明。
3. 项目协议依赖。
4. 当前任务说明。
5. 相关 ADR。
6. 必要的示例。
7. 测试要求。
8. 当前代码状态。

### 15.2 上下文分级

建议：

K0：平台宪法。

K1：工程边界和依赖关系。

K2：当前工程协议。

K3：当前任务。

K4：相关实现和测试。

K5：经验案例和历史问题。

默认只加载当前任务需要的内容。

### 15.3 Context Package 示例

```yaml
context_package:
  project_id: P05
  task_id: P05-A2-003

  platform_revision: "revision-id"

  project_contract_revision: "revision-id"

  required_protocols:
    - definition_contract@1.0.0
    - data_contract@1.0.0
    - identity_context@1.0.0

  allowed_definitions:
    - storage_mapping
    - field_type

  allowed_files:
    - PROJECT_CONTRACT.md
    - RESPONSIBILITIES.md
    - tasks/active/P05-A2-003.md

  forbidden_changes:
    - public_protocol
    - other_project_source
    - external_database_schema

  required_tests:
    - unit
    - contract
    - integration
```

实际系统应能根据任务自动生成上下文包。

### 15.4 小模型使用策略

不同任务不需要相同模型。

建议：

- 简单 CRUD、DTO、单元测试：小模型。
- 独立模块实现：中等能力模型。
- 协议设计和架构审查：强模型。
- 安全、事务和跨模块一致性审查：强模型。
- 重复性代码修复：小模型。

不能仅以模型价格选择模型，还要考虑任务风险。

高风险任务必须有更严格的测试和审核。

---

## 第十六章：架构违规检测

### 16.1 必须自动检查的违规

包括：

1. 工程直接引用其他工程私有代码。
2. 循环依赖。
3. 未登记的协议依赖。
4. 跨工程私有数据库访问。
5. 未经批准的公共协议修改。
6. 业务能力重复实现。
7. UI 直接写业务数据。
8. AI 直接调用数据库。
9. Integration 直接修改内部业务状态。
10. 未执行服务端授权。
11. 未声明幂等和事务策略。
12. 运行时依赖未发布定义。
13. 不兼容协议组合。
14. 未经批准的外部网络访问。

### 16.2 检查手段

| 违规类型 | 检查手段 |
|---|---|
| 项目引用越界 | 静态依赖分析 |
| 循环依赖 | Dependency Graph |
| 数据库越权 | DB 权限和 SQL 检查 |
| 协议不兼容 | Schema/API Diff |
| 重复能力 | Capability Registry 检查 |
| 未授权操作 | Security Conformance |
| 事务缺失 | Operation Definition 检查 |
| 未声明版本 | Manifest 检查 |
| AI 越界 | 工具权限和执行轨迹检查 |

### 16.3 违规处理等级

- Error：阻断构建。
- Warning：允许开发，但禁止正式发布。
- Info：提示风险。

架构规则必须区分硬约束和建议。

不能将所有设计偏好都设置为构建阻断。

---

## 第十七章：实施路线

### 17.1 第一阶段：平台宪法与工程边界

交付：

- DOC-019。
- 工程责任矩阵。
- 依赖关系图。
- 数据所有权表。
- 违规规则清单。

验收：

- 每个工程责任明确。
- 不存在无法解释的循环依赖。
- 每项权威业务事实有唯一归属。

### 17.2 第二阶段：协议中心

交付：

- Platform Protocols。
- Common Protocol。
- Definition Protocol。
- Data Protocol。
- Error Catalog。
- Versioning Rules。
- Protocol Examples。

验收：

- JSON Schema 可以独立验证。
- 不依赖具体后端语言。
- 有完整语义说明。
- 有标准测试样例。

### 17.3 第三阶段：契约测试和模拟器

交付：

- Schema Validator。
- OpenAPI 检查器。
- 协议兼容检查器。
- Provider/Consumer 测试模板。
- Reference Simulator。

验收：

- 不同语言可以运行相同测试。
- 不兼容协议可以被检测。
- 未完成的 Provider 不阻塞 Consumer 开发。

### 17.4 第四阶段：独立工程模板

交付：

- Project Template。
- Agent Task Template。
- Change Manifest。
- Context Package。
- CI Template。
- Architecture Check。

验收：

- 可以从模板创建一个新工程。
- 可以独立构建和测试。
- 可以自动检查协议依赖。

### 17.5 第五阶段：三个工程并行验证

选择：

1. Business Definition Runtime。
2. Business Data Runtime。
3. UI Runtime。

要求：

- 不同 Agent 分别实现。
- 不允许修改其他工程代码。
- 只使用正式协议。
- 通过标准测试。
- 最终组合成一个可运行的销售业务示例。

### 17.6 第六阶段：扩大工程并行开发

完成三个工程的验证后，再逐步扩大到：

- Identity。
- Authorization。
- Query。
- Operation。
- Rule & State。
- Event & Workflow。
- Application Lifecycle。
- Integration。
- Workspace。
- AI Assistant。

---

## 第十八章：第一轮并行验证项目

### 18.1 验证目标

不能只验证三个项目能否分别启动。

真正要验证的是：

**不同 Agent 能否在不修改其他项目代码、不共享私有实现的情况下，完成一条完整的业务功能链路。**

### 18.2 验证场景

建立最小销售业务：

- Customer。
- Product。
- SalesOrder。
- SalesOrderItem。

#### Business Definition Runtime

负责：

- 保存定义。
- 验证定义。
- 解析定义。
- 输出标准定义结构。

#### Business Data Runtime

负责：

- 读取正式定义。
- 解析 Storage Mapping。
- 创建客户。
- 创建商品。
- 创建订单。
- 保存订单明细。
- 读取记录。
- 更新记录。
- 处理并发。

#### UI Runtime

负责：

- 读取页面定义。
- 通过 Query Protocol 获取数据。
- 显示客户列表。
- 显示商品列表。
- 创建订单。
- 编辑订单。
- 展示明细。

注意：如果该验证阶段尚未实现 Query Runtime，可以使用协议参考模拟器或一个经过批准的测试适配器，不能让 UI Runtime 私自生成生产 SQL。

### 18.3 验收标准

必须通过：

1. Definition Runtime 独立运行。
2. Data Runtime 独立运行。
3. UI Runtime 独立运行。
4. 三个工程使用相同协议版本。
5. 三个工程可以独立构建。
6. 三个工程不直接引用彼此私有代码。
7. UI 不直接访问业务数据库。
8. Data Runtime 不自行定义业务结构。
9. Definition Runtime 不承担业务记录 CRUD。
10. 不兼容协议能够被自动发现。
11. 模拟器能够支持未完成工程的开发。
12. 集成测试能够创建并显示销售订单。

---

## 第十九章：风险和限制

### 19.1 协议设计过度

如果所有内部方法都要定义成公共协议，会导致大量不必要的设计和维护成本。

解决：

只有真正跨越工程边界的能力才需要公共协议。

工程内部实现不应过度标准化。

### 19.2 工程拆分过细

如果每个小功能都变成独立项目，会产生大量协调成本。

解决：

以独立业务责任和可独立交付能力作为划分依据。

### 19.3 协议过早定稿

如果在没有验证实现的情况下，把所有协议一次性定稿，可能导致大量错误抽象。

解决：

采用分阶段协议定稿：

- Draft：讨论阶段。
- Review：评审阶段。
- Stable：正式可依赖。
- Deprecated：计划废弃。
- Retired：停止使用。

正式协议可以通过真实实现和测试逐步稳定。

### 19.4 过度追求语言无关

语言无关不代表必须消除所有语言差异。

解决：

公共协议保持语言无关，工程内部允许使用最适合自己的技术。

### 19.5 过早微服务化

独立工程如果直接全部拆成服务，会增加分布式事务、网络故障、服务发现和运维复杂度。

解决：

第一阶段模块化单体，保持工程独立。

### 19.6 过度依赖自动化检查

静态规则不能理解所有业务语义。

解决：

自动化检查负责硬约束，架构审核负责复杂决策，端到端业务测试负责验证真实行为。

### 19.7 Mock 与真实实现不一致

模拟器如果没有共享标准测试，会误导消费者。

解决：

Mock 必须通过相同 Conformance Tests。

### 19.8 Agent 责任冲突

多个 Agent 可能同时修改同一协议或共享工程。

解决：

通过任务锁、项目写权限、基线 Revision 和变更审核控制。

---

## 第二十章：最终架构决策

以下决策作为平台工程实施的正式基线。

| 编号 | 架构决策 | 结论 |
|---|---|---|
| ADR-019-001 | 是否采用协议优先 | 采用 |
| ADR-019-002 | 是否独立划分工程 | 采用 |
| ADR-019-003 | 是否要求独立部署 | 第一阶段不要求 |
| ADR-019-004 | 是否建立公共协议中心 | 必须 |
| ADR-019-005 | 是否允许跨工程访问私有代码 | 禁止 |
| ADR-019-006 | 是否允许跨工程访问私有数据库 | 禁止 |
| ADR-019-007 | 是否允许不同语言实现 | 允许 |
| ADR-019-008 | 是否采用统一契约测试 | 必须 |
| ADR-019-009 | 是否建立协议参考模拟器 | 必须 |
| ADR-019-010 | 是否允许 Agent 修改公共协议 | 必须申请和审核 |
| ADR-019-011 | 是否允许 Agent 修改其他工程 | 默认禁止 |
| ADR-019-012 | 是否允许模块化单体运行 | 第一阶段推荐 |
| ADR-019-013 | 是否建立统一集成工程 | 必须 |
| ADR-019-014 | 是否建立统一 Agent 开发规范 | 必须 |
| ADR-019-015 | 是否自动检查架构违规 | 必须 |
| ADR-019-016 | 是否采用渐进式协议稳定机制 | 必须 |

---

## 第二十一章：DOC-019 的最终验收标准

本规范不能仅以文档完成作为验收。

至少应满足以下条件：

- [ ] 平台工程项目清单已确定。
- [ ] 所有工程有唯一责任归属。
- [ ] 所有权威业务事实有明确 Owner。
- [ ] 所有工程依赖关系已登记。
- [ ] 不存在未经批准的循环依赖。
- [ ] 公共协议中心结构已建立。
- [ ] 协议与传输方式分离。
- [ ] 协议包含完整语义。
- [ ] 协议版本管理规则已确定。
- [ ] 数据库所有权规则已确定。
- [ ] 跨模块事务规则已确定。
- [ ] Provider Conformance 测试机制已建立。
- [ ] Consumer Contract 测试机制已建立。
- [ ] 协议参考模拟器已建立。
- [ ] 独立工程模板已建立。
- [ ] Agent 任务规范已建立。
- [ ] Change Manifest 已建立。
- [ ] Context Package 已建立。
- [ ] 架构违规自动检查已建立。
- [ ] 三个独立工程完成并行验证。
- [ ] 销售业务纵向切片集成通过。

---

## 第二十二章：与其他设计文档的关系

DOC-019 是工程组织和协议治理规范，不取代已有业务架构设计。

| 文档 | 内容 | 与 DOC-019 的关系 |
|---|---|---|
| DOC-001 | 产品定位和原则 | 平台产品基线 |
| DOC-002 | 总体技术架构 | 平台总体架构 |
| DOC-003 | BDM | 业务定义协议来源 |
| DOC-004 | 规则表达式 | 规则协议来源 |
| DOC-005 | BQM | 查询协议来源 |
| DOC-006 | Operation/BEP | 执行协议来源 |
| DOC-007 | 身份和权限 | 身份授权协议来源 |
| DOC-008 | 事件和工作管理 | 事件协议来源 |
| DOC-009 | UI Runtime 和设计器 | UI 协议来源 |
| DOC-010 | Workspace | 工作空间协议来源 |
| DOC-011 | 集成连接器 | 集成协议来源 |
| DOC-012 | 数据存储和迁移 | 数据所有权及存储实现来源 |
| DOC-013 | 应用编译和发布 | 生命周期协议来源 |
| DOC-014 | AI 协同 | AI 工程和运行规范来源 |
| DOC-015 | 工程实施规范 | 开发流程来源 |
| DOC-016 | MVP 蓝图 | 实施优先级来源 |
| DOC-018 | 核心技术原型规范 | 原型验证总体规划 |
| DOC-020 | A-2 动态数据运行时 | 具体工程实施规范 |

DOC-019 不重新定义 BDM、BQM、BEP 等业务模型，而是规定这些模型如何成为正式协议、由哪个工程负责、如何被其他工程使用。

### 最终结论

低代码平台采用：

**协议优先 + 独立工程 + 唯一责任归属 + 多 Agent 并行实现 + 自动化契约验证 + 统一集成。**

第一阶段采用模块化单体运行，不提前进行全面微服务化。

所有工程必须：

1. 有明确责任。
2. 有正式协议。
3. 有独立测试。
4. 有明确依赖。
5. 有数据所有权。
6. 有版本管理。
7. 有可追踪的变更记录。
8. 能够通过统一集成验收。

平台的长期目标不是让一个 AI 模型掌握整个系统，而是让多个不同能力、不同技术栈的 Agent 都能够在严格边界内完成自己的工作，并最终组合成一个行为一致、可验证、可维护的完整平台。

---

### 我对这份规范还有三个重要的补充判断

文档已经形成了总体规范，但我不建议立即把所有工程交给不同 Agent 开始实施。这里还有三个需要在真正进入工程阶段前解决的问题。

#### 1. 协议中心必须有自己的发布机制

不能只是一个 Git 文件夹。

建议后续把它做成一个轻量的协议仓库和协议发布体系：

- 协议有唯一 ID。
- 每次正式发布有不可变版本。
- 每个工程锁定自己依赖的协议版本。
- CI 自动检查协议兼容性。
- 历史版本可追溯。
- 不能让 Agent 在本地修改一份 Schema 后，就认为公共协议已经变更。

这会成为所有 Agent 的共同依据。

#### 2. 需要把“协议符合性”与“功能完成”分开

一个工程可能完全符合协议，却没有实现所有要求的功能。

反过来，一个工程可能功能很多，却违反了架构边界。

因此验收必须有两个独立维度：

| 维度 | 检查内容 |
|---|---|
| 契约符合性 | 是否遵循协议、边界和行为语义 |
| 功能完整性 | 是否完成项目要求的业务功能 |

二者都通过才能算工程完成。

#### 3. 需要一个统一的工程注册与集成清单

随着项目增加，不能依靠人工记忆：

- 哪些工程已经完成？
- 哪些工程正在开发？
- 哪些协议版本被使用？
- 哪些工程相互兼容？
- 哪些测试已经通过？
- 哪些工程仍然使用模拟器？
- 哪些工程存在未解决的架构问题？

建议后续建立 `Platform Engineering Manifest`，由它记录整个平台的实际工程状态，而不是让各个项目各自维护一份不一致的清单。

---

### 下一步实施顺序

我建议接下来先不要直接进入 A-3 的编码规范，而是先做一次 DOC-019 的落地分解，形成三个紧密关联的工程交付物：

1. **DOC-019-A：《平台工程责任矩阵与模块依赖规范》**：把 17 个工程的输入、输出、数据所有权、允许调用和禁止调用具体化。
2. **DOC-019-B：《Platform Protocols 协议中心设计与版本治理规范》**：把协议目录、Schema 组织、协议发布、兼容性检查和参考模拟器具体化。
3. **DOC-019-C：《多 AI Agent 独立工程开发、任务分配与自动集成规范》**：把 Agent 角色、权限、上下文包、任务包、变更清单、CI 门禁和验收流程具体化。

**我尤其建议先研究 DOC-019-A。** 因为如果工程责任和依赖关系还没有定稿，直接设计数百个协议结构，很容易在后续发现协议属于错误的工程，或者两个工程重复拥有同一能力。

这三个子规范完成后，再统一修订 A-1、A-2、A-3、B、C 的工程实施包。这样以后不同模型接到任务时，拿到的不只是开发说明，而是一份有明确边界、有标准接口、有测试依据、有禁止事项的完整工程任务包。
