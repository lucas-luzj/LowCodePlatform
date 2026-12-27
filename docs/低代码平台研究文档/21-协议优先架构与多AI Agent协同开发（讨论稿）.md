# 协议优先架构：独立工程边界与多 AI Agent 协同开发（讨论稿）

> **研究系列**：低代码平台研究文档 · 第 21 篇 / 共 22 篇  
> **原始来源**：ChatGPT 会话《低代码平台设计方案 (2)》· 第 11 轮助手回复 · https://chatgpt.com/share/6b2fd149-19dc-83ec-a790-9c1f50605dee  
> **原文标题**：（该轮回复原文无独立标题，此标题按内容拟定）  
> **触发提问**：我有一个想法，把各层之间的协议和规范设计并定稿，然后把每一层单独做了一个独立的项目，让不同的模型或agent在独立的情况下实现自己的这一层，让后层级之间只能通过协议规范进行通讯， 这样各层之间就能独立并行开发，并且也方便发现问题和修复。 不至于存在跨层执行或者逻辑不一致。不知道是…  
> **整理说明**：正文为会话原文，仅统一了标题层级并移除界面提示语；引用链接保留原样。

---

我认为这个想法不仅可行，而且**很可能是解决这个低代码平台复杂度、多人（多个 AI Agent）并行开发以及后期维护问题的关键架构决策。**

不过，我建议把它进一步提升为一套正式的工程方法：

## 契约优先、边界隔离、独立实现、统一集成

核心思想是：

**先定义系统各部分之间必须遵守的协议，再让不同的模型或 Agent 在不知道其他部分内部实现细节的情况下，独立完成自己的部分。**

各部分只能通过正式协议交换信息，不能跨越边界直接访问其他部分的内部数据、代码或私有逻辑。

这实际上是把我们之前设计的低代码平台，从一套由 AI 协助开发的软件，转变成一套可以由多个 AI 团队并行构建的软件工程体系。

但有一个重要区别需要先明确：

**独立开发不等于必须独立部署，也不等于每个模块都必须成为微服务。**

我建议先做到代码工程、接口契约、数据所有权和测试体系独立，物理部署仍采用模块化单体。等有明确的扩展或隔离需求，再决定是否拆分进程。

---

## 一、为什么这个方向值得采用

先看我们现在面临的问题。

假设让一个模型负责整个低代码平台，它需要同时理解：

- BDM 业务定义体系
- BQM 查询体系
- BEP 业务执行计划
- 数据存储和事务
- 权限体系
- 编译器
- UI Runtime
- Vue3 页面渲染
- 工作空间
- 集成体系
- AI 助手

这些部分之间存在大量依赖。

模型在实现某个功能时，很容易出现以下情况：

1. 为了让当前功能运行，直接修改其他模块的内部代码。
2. 业务规则在前端、后端和执行引擎中重复实现。
3. 某个模块修改了数据结构，却没有同步修改调用方。
4. 不同模型对同一个概念产生不同理解。
5. 一个问题修复后，意外破坏其他模块。
6. 为了快速完成任务，模型绕过原本设计的架构层。

这不仅是模型能力问题，也是工程组织方式的问题。

如果把边界和协议提前确定，那么每个 Agent 只需要关注：

- 自己负责什么。
- 自己不允许做什么。
- 输入是什么。
- 输出是什么。
- 出错时返回什么。
- 如何证明自己符合协议。

这样可以大幅降低每个 Agent 需要理解的上下文规模。

### 一个简单的例子

假设我们把动态数据运行时独立出来。

它不需要知道：

- 页面如何设计。
- Vue3 如何渲染表单。
- 用户如何拖拽字段。
- AI 如何理解自然语言。
- 工作空间如何组织菜单。

它只需要理解：

- Entity Definition 是什么。
- Field Definition 是什么。
- Storage Mapping 是什么。
- 如何创建、读取、更新和删除业务记录。
- 如何验证字段值。
- 如何执行事务和乐观锁。
- 如何向外部提供标准 API。

只要协议不变，UI 团队甚至可以使用完全不同的技术重新实现自己的部分，而不影响数据运行时。

这就是边界隔离的价值。

---

## 二、但不能简单地把每个模块拆成一个独立项目

这里有一个需要特别注意的问题。

我不建议直接把现有的 14 个逻辑模块全部变成独立微服务。

原因是：

**模块边界、协议边界、进程边界，是三个不同的概念。**

| 边界 | 解决的问题 | 是否必须独立 |
|---|---|---|
| 逻辑边界 | 谁负责什么业务 | 必须 |
| 代码工程边界 | 谁实现、维护哪些代码 | 建议独立 |
| 契约边界 | 模块之间如何通信 | 必须 |
| 数据所有权边界 | 谁可以修改哪些数据 | 必须 |
| 进程边界 | 是否独立运行 | 不一定 |
| 部署边界 | 是否独立发布和扩容 | 不一定 |

例如：

- Business Definition 是一个独立工程。
- Business Data Runtime 是一个独立工程。
- Query Runtime 是一个独立工程。
- UI Runtime 是一个独立工程。

它们有各自的代码仓库或工程目录、接口契约、测试套件。

但是第一版运行时可以编译进同一个后端程序，通过模块接口进行调用。

这样既能让不同 Agent 独立工作，又不会过早引入微服务的网络通信、分布式事务、服务发现和部署复杂度。

**我建议采用：独立工程开发，统一契约通信，模块化单体运行。**

---

## 三、我建议把架构重新组织成三个层次

这里不是推翻之前的 14 个模块，而是在它们上面增加一个新的工程组织结构。

[第一层]

**平台协议与契约层**

定义所有工程共同遵守的规则

- 数据定义协议
- 业务操作协议
- 查询协议
- 权限协议
- 事件协议
- UI 渲染协议
- 身份上下文协议
- 错误与诊断协议
- 版本与兼容协议
- 集成协议

[第二层]

**独立工程实现层**

不同 Agent 独立实现各自负责的能力

- Identity & Organization
- Authorization & Audit
- Business Definition
- Business Data Runtime
- Query Runtime
- Operation Runtime
- Event & Workflow
- Integration Runtime
- Application Lifecycle
- UI Runtime
- Designer Workbench
- Workspace Runtime
- AI Assistant
- Infrastructure

[第三层]

**集成与验收层**

负责把独立工程组合成完整的平台

契约一致性测试

跨模块集成测试

端到端业务验收

性能与安全测试

版本兼容性测试

统一构建与发布

这三个层次各自有不同的职责：

- 协议层不负责业务实现。
- 工程实现层不能自行修改公共协议。
- 集成层不能通过绕过协议来修复模块问题。

这三条应该成为平台工程宪法的一部分。

---

## 四、真正重要的是：每一层之间的协议必须足够完整

这里我认为是整个想法最关键的部分。

很多项目虽然有 API 文档，但依然无法真正独立开发。

原因是 API 只规定了输入输出格式，没有规定完整的语义。

例如，数据运行时提供：

```http
POST /records
```

请求：

```json
{
  "entity_id": "customer",
  "data": {
    "name": "张三"
  }
}
```

看起来接口已经定义好了。

但仍然存在很多问题：

- `entity_id` 是数据库 UUID 还是业务 code？
- 使用哪个 Entity Definition 版本？
- `name` 是字段 ID 还是字段 code？
- 缺失字段和 null 有什么区别？
- 创建记录时如何验证 Reference？
- 当前部门从哪里获取？
- 谁负责生成创建人和创建时间？
- 权限由谁执行？
- 如何处理重复提交？
- 如果创建失败，返回什么错误？
- 返回的记录是否包含没有权限查看的字段？

如果这些问题没有提前定义，不同 Agent 就会产生不同的理解。

因此，我们需要的不是简单的 API Specification，而是完整的 **Protocol Contract（协议契约）**。

### 每个协议至少要包含九个方面

| 契约部分 | 必须定义的内容 |
|---|---|
| 1. 数据结构 | 请求、响应、字段、类型、格式 |
| 2. 语义规则 | 每个字段和操作的准确含义 |
| 3. 行为规则 | 成功、失败、边界条件 |
| 4. 上下文 | 身份、部门、应用版本、执行来源 |
| 5. 权限 | 谁负责授权，调用方能否自行传入权限结果 |
| 6. 一致性 | 事务、幂等、并发、顺序、最终一致性 |
| 7. 错误处理 | 错误码、重试规则、未知结果 |
| 8. 版本兼容 | 协议升级、废弃、向后兼容 |
| 9. 可观测性 | Trace ID、Correlation ID、审计、诊断信息 |

例如，动态数据运行时的协议不仅要定义 `CreateRecordRequest`，还要明确：

- Definition Resolver 是谁。
- 字段校验在哪里执行。
- 权限在哪里强制执行。
- Storage Mapping 谁负责生成。
- 事务在哪里开启和提交。
- 审计记录在哪里生成。
- 业务事件在哪里写入 Outbox。

这才能真正避免跨层执行。

## 五、必须建立“唯一责任归属”，否则协议再完善也会产生逻辑冲突

我认为这是比 API 设计更重要的一件事。

每一个业务概念、规则和执行行为，都必须有唯一的权威责任方。

举几个我们平台中的例子：

| 业务能力 | 唯一权威责任方 | 其他模块可以做什么 |
|---|---|---|
| Entity、Field 定义 | Business Definition | 引用和读取 |
| 字段类型定义 | Field Type Registry | 使用类型及其验证能力 |
| Storage Mapping | Business Data Runtime | 消费映射结果 |
| 业务记录 CRUD | Business Data Runtime | 通过协议请求 |
| 业务查询语义 | Query Runtime | 提交 Query IR |
| SQL 生成与执行 | Query Runtime / Data Access | 不允许 UI 自行生成 |
| 业务状态转换 | Operation Runtime / State Machine | 提交正式操作 |
| 业务规则执行 | Rule Runtime | 提供规则定义、请求评估 |
| 用户身份 | Identity Runtime | 使用身份上下文 |
| 权限决策 | Authorization Runtime | 请求授权、执行授权义务 |
| 页面渲染 | UI Runtime | 提供页面定义 |
| 业务事件发布 | Event Runtime | 提交事件或使用 Outbox 契约 |

特别注意以下几个例子。

#### 例一：前端不能自己实现业务校验

UI 可以根据字段定义做即时校验，给用户提供友好的提示。

但是最终业务校验必须由后端权威执行。

前端校验是用户体验功能，不能作为业务安全保证。

#### 例二：UI 不能直接操作数据库

UI Runtime 只能通过 Query Protocol 读取数据，通过 Operation Protocol 执行业务操作。

不能因为某个页面需要更新订单状态，就直接调用数据 CRUD 接口修改状态字段。

#### 例三：AI 不能成为第二套业务执行引擎

AI 可以生成 Intent、Query Definition、Change Set 和 Execution Plan。

但它不能绕过 Operation Runtime 执行业务副作用。

#### 例四：权限不能由调用方自己决定

Query Runtime 和 Operation Runtime 必须执行服务端授权。

调用方可以提供经过认证的身份和组织上下文，但不能传入一个 `is_admin=true` 来决定自己拥有权限。

这些规则应该成为跨项目的强制约束，而不是开发建议。

### 建议建立一个责任归属登记表

每个概念只能有一个 Owner：

```yaml
concept: SalesOrderBusinessStatus
owner: BusinessDefinition
authoritative_runtime: OperationRuntime

allowed_consumers:
  - UIRuntime
  - QueryRuntime
  - WorkflowRuntime
  - AIAssistant

forbidden:
  - UIRuntimeDirectStateMutation
  - QueryRuntimeStateMutation
  - AIAssistantDirectDatabaseWrite
```

这只是表达形式的示例，实际应使用正式 Schema。

未来如果有人提出让 UI Runtime 自己修改订单状态，架构检查就可以直接指出：这违反了责任归属。

---

## 六、协议应该是独立的工程资产，而不是散落在代码中的接口定义

我建议单独创建一个项目：

**Platform Protocols（平台协议中心）**

这个项目不包含具体业务运行实现，也不依赖任何特定后端语言。

它只负责定义：

1. 数据结构。
2. 语义规则。
3. 交互协议。
4. 错误规范。
5. 版本兼容规则。
6. 标准测试样例。
7. 协议变更历史。

建议目录：

```text
platform-protocols/
├── README.md
├── CONSTITUTION.md
├── VERSIONING.md
│
├── common/
│   ├── identity-context/
│   ├── execution-context/
│   ├── correlation/
│   ├── error/
│   ├── pagination/
│   └── diagnostics/
│
├── definition/
│   ├── application/
│   ├── entity/
│   ├── field/
│   ├── relationship/
│   └── definition-version/
│
├── data/
│   ├── record/
│   ├── storage-mapping/
│   ├── reference/
│   └── transaction/
│
├── query/
│   ├── query-ir/
│   ├── filter/
│   ├── projection/
│   └── query-result/
│
├── operation/
│   ├── operation-definition/
│   ├── operation-request/
│   ├── operation-result/
│   ├── execution-plan/
│   └── idempotency/
│
├── authorization/
│   ├── authorization-request/
│   ├── authorization-decision/
│   └── record-scope/
│
├── event/
│   ├── domain-event/
│   ├── integration-event/
│   └── event-envelope/
│
├── ui/
│   ├── page-definition/
│   ├── view-definition/
│   ├── component-manifest/
│   └── interaction-definition/
│
├── integration/
│   ├── connector-manifest/
│   ├── external-api/
│   └── webhook/
│
├── errors/
│   └── error-catalog.yaml
│
├── compatibility/
│   ├── compatibility-rules.md
│   └── compatibility-matrix.yaml
│
├── conformance/
│   ├── definition/
│   ├── data/
│   ├── query/
│   ├── operation/
│   ├── authorization/
│   └── event/
│
└── examples/
    ├── sales-demo/
    └── protocol-scenarios/
```

这里我有一个建议：

**协议文件本身应该是机器可读的，协议说明文档应该由机器可读定义辅助生成，而不是反过来。**

例如：

- JSON Schema 2020-12：定义 JSON 结构。
- OpenAPI：定义 HTTP 接口。
- AsyncAPI：可以用于事件消息契约。
- ADR：记录重要协议设计决策。
- Markdown：解释业务语义、边界和使用方式。
- Conformance Tests：验证具体实现是否遵守契约。

对于内部模块调用，不一定都需要 HTTP。可以采用语言无关的 Request/Response 契约，再分别定义进程内调用适配器、HTTP Adapter 或消息 Adapter。

也就是说，**业务协议不应该与传输协议绑定。**

例如，`CreateRecord` 是一个业务能力，既可以在同一进程中调用，也可以通过 HTTP 调用。两种方式应该遵循相同的请求、响应和错误语义。

---

## 七、每个独立项目都必须提供自己的“契约符合性测试”

这一点我建议列为硬性要求。

否则即使每个 Agent 都声称自己遵循了协议，也没有客观证据。

我建议建立三类测试。

### 1. Protocol Contract Tests

验证协议自身。

例如：

- JSON Schema 是否能正确验证合法和非法定义。
- Decimal 是否遵循统一精度规则。
- Null 和 Missing 是否有明确区别。
- 错误码是否符合统一规范。
- 版本兼容规则是否正确。

### 2. Provider Conformance Tests

验证协议提供者。

例如 Business Data Runtime 必须证明：

- 能正确读取 Entity Definition。
- 能正确执行 Storage Mapping。
- 能处理 Missing、Null、Value。
- 能正确处理乐观锁冲突。
- 能保证主从记录事务一致性。
- 能正确验证 Reference。
- 不能接受未经授权的系统字段修改。

### 3. Consumer Contract Tests

验证协议使用者。

例如 UI Runtime 必须证明：

- 不会直接修改业务记录底层存储。
- 只能使用正式 Query Protocol 获取业务数据。
- 页面操作只能调用正式 Operation。
- 能正确处理异步执行状态。
- 能正确处理未知执行结果。
- 能正确展示标准错误。

**建议的契约测试闭环**

**Platform Protocol**

定义标准请求、响应、行为和错误

- **Provider**
  提供者实现测试
- **Consumer**
  调用者兼容测试

**Integration Conformance**

使用真实模块组合，验证跨模块行为

[验收通过]

**允许进入集成主干**

还可以进一步提供一个非常有价值的工具：

**Protocol Reference Simulator（协议参考模拟器）。**

每个协议都有一个可运行的模拟服务。

例如 UI Agent 开发时，真实的 Data Runtime 还没有完成，它可以使用模拟器：

- 返回符合契约的客户列表。
- 模拟分页。
- 模拟权限拒绝。
- 模拟版本冲突。
- 模拟网络超时。
- 模拟执行结果未知。

这样前后层可以真正并行开发，而不必等待对方完成。

但模拟器必须遵循与真实实现相同的测试集，不能由 Agent 随意编造。

---

## 八、不同 Agent 应该如何独立工作

我建议给每一个独立工程建立统一的 Agent 开发规范。

每个项目都应该有以下文件：

```text
project/
├── README.md
├── PROJECT_CONTRACT.md
├── RESPONSIBILITIES.md
├── DEPENDENCIES.md
├── IMPLEMENTATION_PLAN.md
├── TEST_PLAN.md
├── CHANGELOG.md
├── adr/
├── src/
├── tests/
├── examples/
└── tasks/
```

其中最重要的是三个文件。

**PROJECT_CONTRACT.md**

明确：

- 本项目实现哪些协议。
- 本项目依赖哪些协议。
- 本项目对外提供哪些能力。
- 输入输出语义。
- 不允许承担哪些职责。

**RESPONSIBILITIES.md**

明确：

- 本项目负责的唯一业务事实。
- 不允许重复实现的其他模块能力。
- 可以读取哪些外部信息。
- 可以通过什么方式请求其他模块。

**DEPENDENCIES.md**

明确：

- 依赖哪些项目。
- 依赖哪些协议版本。
- 依赖哪些外部基础设施。
- 哪些依赖是可选的。
- 依赖不满足时如何处理。

### Agent 的标准开发流程

1. **读取协议**

   只读取当前项目需要的公共协议、项目责任说明和任务上下文，不加载整个低代码平台的全部文档。
2. **生成实现计划**

   明确模块边界、接口实现、内部设计、测试用例和不做的事情。
3. **先通过协议测试**

   使用已有 Conformance Tests 和模拟器，确认实现方向正确。
4. **独立编码**

   只修改当前项目代码，不得擅自修改其他工程。
5. **执行测试**

   单元测试、契约测试、集成测试、边界测试。
6. **提交变更清单**

   记录修改文件、接口变化、依赖变化、测试结果和未解决问题。
7. **集成审核**

   由集成 Agent 验证兼容性，不能仅凭项目自身测试通过就认为完成。

特别建议增加一个禁止事项：

**如果 Agent 发现协议不能满足自己的实现需求，它不能私自修改协议，而是提交 Protocol Change Request。**

协议修改需要评估所有消费者的影响，并通过版本升级和兼容性测试。

---

## 九、协议本身也必须有严格的版本治理

这会直接决定多个 Agent 并行开发时能不能长期保持一致。

我建议协议采用独立版本管理，并使用类似语义化版本的规则：

| 版本变化 | 示例 | 兼容性 |
|---|---|---|
| Patch | 修正说明、增加不改变行为的示例 | 通常兼容 |
| Minor | 增加可选字段或新能力 | 在兼容规则允许时兼容 |
| Major | 改变字段含义、删除字段、改变执行语义 | 不兼容 |

但是不能简单认为增加字段就一定兼容。

例如，一个原本允许 `null` 的字段突然变成必填，即使没有删除任何字段，也可能破坏消费者。

所以还要有一个独立的兼容性检查器。

建议每个实现明确声明：

```json
{
  "component_id": "business_data_runtime",
  "component_version": "0.3.0",
  "protocol_dependencies": {
    "definition_contract": "^1.0.0",
    "data_contract": "^1.0.0",
    "identity_context": "^1.0.0",
    "authorization_contract": "^1.0.0"
  }
}
```

版本管理还应区分：

- Protocol Version：协议结构和语义版本。
- Component Version：工程实现版本。
- Definition Version：业务定义版本。
- Application Release：应用发布版本。
- Database Migration Version：数据库迁移版本。

它们不能混为一谈。

另外，协议升级时不应要求所有项目同时升级。应该有一份机器可读的兼容矩阵，明确哪些实现版本可以和哪些协议版本组合。

---

## 十、一个容易忽视的问题：协议隔离不等于数据库隔离

这里需要专门提醒。

假设我们把 Business Data Runtime 和 Query Runtime 做成两个独立工程。

如果两个 Agent 都可以直接操作同一批数据库表，那么即使 API 设计得再漂亮，也可能发生：

- Query Runtime 直接修改业务数据。
- UI Runtime 为了性能直接查询内部表。
- Workflow Runtime 自己维护一份订单状态。
- AI Runtime 绕过业务操作写 JSONB。
- 不同项目自行理解数据库字段。

这会让协议边界失效。

所以我建议采用：

**数据库逻辑 Schema 所有权 + Repository 所有权 + 统一访问协议。**

例如：

| 数据范围 | 所有者 | 其他模块 |
|---|---|---|
| definition.* | Definition Runtime | 通过定义接口读取 |
| business.* | Business Data Runtime | 通过 Data/Query 接口访问 |
| execution.* | Operation/Workflow Runtime | 通过执行接口访问 |
| identity.* | Identity Runtime | 通过身份接口访问 |
| authorization.* | Authorization Runtime | 通过授权接口访问 |

Query Runtime 可能需要读取业务数据，但不代表它可以直接修改业务数据。

第一阶段可以在同一个 PostgreSQL 实例中，通过模块专属 Repository 和数据库访问策略实现边界。后期再视需要升级到独立数据库或独立服务。

同时要注意：数据库权限、代码依赖规则和集成测试需要共同约束。仅仅在文档中写“禁止访问”是不够的。

## 十一、还有一个必须提前解决的难题：跨模块事务

这是独立工程化之后最容易出现架构冲突的地方。

例如销售订单提交：

1. 检查订单。
2. 检查库存。
3. 修改订单状态。
4. 生成库存预占记录。
5. 写入业务审计。
6. 写入领域事件 Outbox。

这些操作可能涉及多个模块。

如果各模块完全独立地开启事务，就可能出现订单已经提交，但库存预占失败的情况。

我建议采用两种执行模式。

**模式 A：单数据库本地事务**

对于必须保证原子性的操作，Operation Runtime 负责业务执行编排和事务边界，其他模块通过正式接口参与执行。

模块接口不能暴露数据库连接、SQL 或私有 Repository。

在模块化单体阶段，可以通过受控的内部事务上下文实现共同事务，而不需要把所有数据库操作变成远程调用。

**模式 B：跨系统长事务**

涉及外部 ERP、支付、物流等系统时，采用 BEP/Saga：

- 每一步是独立正式操作。
- 每一步有明确结果。
- 支持幂等。
- 有超时和重试策略。
- 失败时执行补偿操作。
- 结果未知时先查询或对账。

不能把所有模块调用都简单理解为一次数据库事务。

这意味着：**协议除了定义普通 Request/Response，还必须定义事务参与方式、执行边界和一致性保证。**

---

## 十二、我建议最终形成的工程体系

把前面的想法归纳起来，我建议建立五个工程层次：

**01. 平台宪法**

所有项目共同遵守，未经正式决策不能修改。

- 架构原则
- 模块职责
- 依赖规则
- 安全边界
- 数据所有权
- 禁止事项

---

**02. 平台协议中心**

所有项目共同依赖的权威契约。

- JSON Schema
- OpenAPI / AsyncAPI
- 类型与语义定义
- 错误码
- 版本兼容
- 标准测试样例

---

**03. 独立工程项目**

每个项目有独立负责人、代码、任务、测试和发布版本。

- 独立开发
- 独立构建
- 独立测试
- 独立修复
- 只通过正式协议交互

---

**04. 统一集成平台**

负责组合、测试和发布，不替代各项目内部实现。

- 依赖管理
- 兼容性检查
- 模块组合
- 集成测试
- 端到端测试

---

**05. AI 工程管理体系**

让不同模型和 Agent 能够按照统一规则协作。

- 项目任务包
- 上下文包
- Agent 职责
- 变更清单
- 自动测试
- 集成审核

### 推荐的实施顺序

我不建议现在就让多个 Agent 同时开始写代码。应该先完成协议体系，否则只是把原来的混乱分散到多个项目中。

| 阶段 | 工作内容 | 交付物 |
|---|---|---|
| P0 | 平台宪法和边界 | 架构约束、责任归属矩阵 |
| P1 | 协议总目录和依赖关系 | Protocol Catalog |
| P2 | 核心协议定稿 | Schema、API、语义说明 |
| P3 | 契约测试体系 | Conformance Tests、模拟器 |
| P4 | 独立工程模板 | 标准项目骨架、Agent 规范 |
| P5 | 小规模并行验证 | 两到三个独立项目 |
| P6 | 扩大并行开发 | 完整模块工程体系 |
| P7 | 集成和持续交付 | 自动兼容检查、集成测试、发布 |

我建议第一轮只选择三个工程验证：

1. **Business Definition Runtime**：提供业务定义读取、解析和校验。
2. **Business Data Runtime**：消费定义协议，实现动态数据存储。
3. **UI Runtime**：消费定义和数据协议，实现动态列表、表单。

这三个工程能够验证最核心的跨层关系：

```text
Business Definition
        │
        │ Definition Protocol
        ▼
Business Data Runtime
        │
        │ Data / Query Protocol
        ▼
UI Runtime
```

注意，这只是职责依赖图，不代表所有请求都必须按这个方向串行转发。每个模块仍然可以在授权等公共能力上依赖对应的正式协议。

这三个工程如果能够由不同 Agent 独立完成，并且在不互相修改代码的情况下通过集成测试，就说明这套方法已经得到初步验证。

---

## 十三、我认为还应该增加一个重要机制：协议变更委员会

这里的“委员会”不一定需要真人团队，可以由一个独立的架构审核 Agent 配合人工决策完成。

它不负责开发业务功能，只负责：

- 审核协议变更。
- 检查模块职责冲突。
- 检查循环依赖。
- 检查跨层调用。
- 检查重复业务逻辑。
- 检查版本兼容。
- 审核是否破坏已有实现。
- 维护架构决策记录。

尤其要避免一种情况：

Agent A 认为某个能力属于自己，Agent B 也认为属于自己。

这不是编码问题，而是架构责任冲突。应该先解决责任归属，再开始编码。

---

## 最后的判断

我非常赞同你提出的方向，但我想把它再推进一步：

我们不应该只是把低代码平台拆成多个独立项目。

我们应该把它设计成一套**能够让多个 AI Agent 在受约束的条件下独立实现、自动验证、持续集成的工程体系**。

它有几个长期价值：

1. 模型可以更换。一个项目由 GPT 开发，另一个项目由其他模型开发，不影响整体。
2. 可以并行。不同 Agent 不需要共享整个项目的复杂上下文。
3. 可以局部重写。某一层实现不满意，可以整体替换，只要继续符合协议。
4. 可以定位问题。接口错误、实现错误和集成错误可以分开诊断。
5. 可以控制成本。小模型只需要理解自己的协议和项目任务，不需要理解整个低代码平台。
6. 可以持续演进。协议和实现版本独立管理，不必每次升级都重写全部模块。

但有一条底线必须坚持：

**协议是边界，责任归属是边界的依据，自动化测试是边界的守卫。三者缺一不可。**

我建议下一步不要急着继续 A-3 的实现细节，而是先新增一份更高优先级的架构总规范：

**DOC-019：《低代码平台协议优先架构、独立工程边界与多 AI Agent 协同开发规范》**

这份文档应该先于 A-1、A-2、A-3 以及后续 B、C 项目的实施规范，成为所有独立工程的共同约束。然后重新审查现有 DOC-018、DOC-020，确保它们符合新的独立工程和协议边界。

这样后面每一个工程实施包，就不再是一个孤立的开发说明，而是可以直接交给不同 AI Agent 执行、并且能够自动验证是否符合整个系统架构的标准任务包。
