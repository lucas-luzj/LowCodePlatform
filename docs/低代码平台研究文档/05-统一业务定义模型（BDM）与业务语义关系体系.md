# 统一业务定义模型（BDM）与业务语义关系体系研究

> **研究系列**：低代码平台研究文档 · 第 05 篇 / 共 22 篇  
> **原始来源**：ChatGPT 会话《低代码平台设计方案》· 第 5 轮助手回复 · https://chatgpt.com/share/6b2fb229-8840-83ec-8413-29354a1c1d13  
> **原文标题**：统一业务定义模型（BDM）与业务语义关系体系研究  
> **触发提问**：继续研究  
> **整理说明**：正文为会话原文，仅统一了标题层级并移除界面提示语；引用链接保留原样。

---

前两轮已经解决了两个基础问题：

- 企业业务能力应该如何定义、组合和扩展。
- 组合后的业务如何执行，并保证事务、幂等、并发、恢复和审计。

现在进入第三个基础问题：

**如何用一套统一的机器可读模型，描述企业业务本身？**

我认为这是整个低代码平台最重要的架构决策之一。

如果业务对象、字段、计算公式、权限、审批流程、操作、页面分别由不同设计器独立定义，最后就会出现很多彼此不一致的配置：

- 页面认为订单可以修改，业务规则却不允许。
- 流程引用的字段已经被删除。
- AI 修改了字段定义，却不知道还有计算公式依赖它。
- 同一个审批条件在流程和页面中各写了一遍。
- 手机端、PC 端和 API 对同一业务对象的理解不同。

所以，不能把 BDM 理解为一个更大的 JSON 配置文件。

我建议把它定义为：

> **BDM 是企业业务语义的统一描述体系。它定义业务对象是什么、对象之间有什么关系、业务必须遵守什么规则、允许执行什么操作，以及这些业务定义如何被不同入口和运行组件共同使用。**

本轮的目标，是确定这套模型的概念边界、核心结构、关系约束和编译方式。

---

## 一、先确定一个原则：业务定义只有一个事实来源

假设我们要建立一个销售订单模块。

它包含：

- 销售订单主表。
- 销售订单明细。
- 客户。
- 商品。
- 仓库。
- 销售人员。
- 订单金额计算。
- 订单审批。
- 库存预占。
- 发货操作。
- 数据权限。
- PC 和手机页面。

传统低代码系统可能把这些内容分别保存在：

```text
数据表设计器
页面设计器
表单设计器
流程设计器
权限设计器
报表设计器
自动化设计器
```

这种划分对于用户界面是合理的，但如果它们各自拥有独立的业务语义，就会产生重复定义。

我建议改成：

**统一业务定义模型 BDM**

唯一的业务语义来源

- **对象与字段**
  *Entity / Field*
- **关系与约束**
  *Relationship / Invariant*
- **规则与计算**
  *Expression / Decision*
- **操作与生命周期**
  *Operation / State*
- **权限与事件**
  *Policy / Event*
- **界面与交互**
  *View / Page*

- PC Renderer
- Mobile Renderer
- Workflow Engine
- Operation Engine
- AI Agent
- API Gateway

这里有一个非常重要的区别：

- 业务定义只有一套。
- 不同设计器可以分别编辑其中不同部分。
- 不同运行组件可以读取同一套定义。
- 不同终端可以有不同的呈现方式。

例如，订单金额的计算规则应该定义一次。

PC 表单、手机表单、报表、流程和 AI 都应该引用它，而不是各自重新实现一遍。

---

## 二、BDM 不应该只有十个平级定义域

之前提出的十个定义域：

Entity、View、Page、Expression、Policy、Operation、Decision、Workflow、Event、Integration。

这个分类可以作为目录，但从语义上看，它们并不处于同一层级。

例如：

- Entity 是业务对象定义。
- Field 是对象的组成部分。
- Relationship 是对象之间的关系。
- Expression 是计算或判断逻辑。
- Operation 是业务行为。
- Workflow 是行为的编排。
- View 是数据的呈现方式。
- Page 是界面组合方式。

如果将它们完全平级管理，后续依赖关系会比较混乱。

我建议重新划分为六个语义层。

**M1：业务概念层**

[描述业务是什么]

Entity、Field、ValueType、Relationship、Aggregate、Domain。

---

**M2：业务约束层**

[描述业务必须遵守什么]

Invariant、Validation、Expression、Decision、Policy、Constraint。

---

**M3：业务行为层**

[描述业务可以做什么]

Command、Operation、StateMachine、Event、Query。

---

**M4：业务过程层**

[描述业务如何协同完成]

Workflow、Trigger、Schedule、Task、Saga、Integration。

---

**M5：交互呈现层**

[描述用户如何使用]

View、Page、Form、List、Dashboard、Interaction、ResponsiveLayout。

---

**M6：治理与发布层**

[描述如何管理和运行]

Permission、Version、Dependency、Audit、Release、Migration、Extension。

这样划分有两个好处：

1. 每个设计器都能明确自己管理哪些业务定义。
2. 编译器可以按照语义层之间的依赖关系进行检查。

但需要说明：这六层不是六个必须独立部署的服务，也不是数据库必须分成六套表。它们是业务定义的逻辑分类。

---

## 三、业务对象模型：Entity 不等于数据库表

这是 BDM 的第一块核心。

传统低代码平台常常把“一个模块”直接映射成“一张数据表”。

这对于简单的信息登记很方便，但无法准确表达复杂业务。

例如，销售订单包含：

- 订单主信息。
- 多条商品明细。
- 客户。
- 销售人员。
- 仓库。
- 审批记录。
- 出库记录。

这些东西虽然都和订单有关，却不是同一种业务对象，也不应该全部塞进订单的一张表中。

### 1. 区分六种业务概念

| 概念 | 含义 | 例子 |
|---|---|---|
| Entity | 有独立身份和生命周期的业务对象 | 客户、销售订单 |
| Value Object | 由属性值决定意义的对象 | 金额、地址、数量 |
| Collection | 一组同类型对象 | 订单明细集合 |
| Relationship | 对象之间的业务关系 | 订单属于客户 |
| Aggregate | 需要维护一致性的业务对象边界 | 订单及其明细 |
| Domain | 业务领域或边界上下文 | 销售、库存、采购 |

这里特别需要引入 DDD（领域驱动设计）中的 Aggregate（聚合）概念。

聚合不是简单的主表加子表，而是一个业务一致性边界。外部通过聚合根修改内部对象，以保证相关不变量。微软的领域建模资料也强调，聚合边界应由需要共同维护的业务不变量决定，而不是由数据库表的关系决定。[1](https://github.com/microsoftdocs/architecture-center/blob/main/docs/microservices/model/tactical-domain-driven-design.md)[2](https://www.dddesigner.com/en/guide/)

### 2. 主表和明细表不一定天然构成聚合

例如销售订单：

```text
SalesOrder
  ├── SalesOrderLine
  ├── SalesOrderLine
  └── SalesOrderLine
```

订单明细通常不能脱离订单独立存在，也不能绕过订单修改，因此可以作为订单聚合内部的子实体。

但客户和商品不应该直接成为订单聚合内部的对象：

```text
SalesOrder
  ├── CustomerId
  ├── SalespersonId
  └── Lines
        ├── ProductId
        └── Quantity
```

订单引用客户和商品的身份，而不是把客户和商品整个嵌入订单。

原因是：

- 客户有自己的生命周期。
- 商品有自己的生命周期。
- 多张订单可以引用同一个客户或商品。
- 修改客户资料不应该导致历史订单被重新修改。
- 商品当前价格变化不应该自动改变已确认订单的成交价格。

因此，订单明细还需要保存成交时的商品名称、单价、单位等业务快照。

这也说明：**关系引用与历史快照是两种不同的业务语义，不能混为一谈。**

### 3. BDM 应该允许用户定义聚合边界

建议 Entity 定义中增加：

```yaml
entity:
  id: sales_order
  name: 销售订单

  aggregate:
    root: true

  children:
    - sales_order_line

  references:
    - customer
    - salesperson
    - warehouse
```

其中：

- `children` 表示聚合内部对象。
- `references` 表示外部对象引用。
- `root` 表示是否为聚合根。

不过，聚合边界不能只由用户拖拽决定。编译器还应该检查：

- 子对象是否被其他聚合独立引用。
- 是否存在跨聚合的强一致性要求。
- 是否有不合理的大聚合。
- 是否存在绕过聚合根直接修改子对象的操作。

**建议：第一版只支持一个聚合根下的有限层级子对象，不急于支持任意深度、任意嵌套的对象图。**

这样可以显著降低数据加载、事务和并发控制的复杂度。

---

## 四、字段模型：字段不仅仅是名称和类型

你之前已经确定，业务数据主要使用 PostgreSQL JSONB 存储。这是一个重要约束。

但我建议不要把 BDM 的字段模型设计成 PostgreSQL JSONB 字段的简单映射。

字段首先是业务语义，其次才是存储结构。

### 1. 字段应该具备完整的语义属性

例如：

```yaml
field:
  id: total_amount
  name: 订单总金额

  type:
    kind: decimal
    precision: 18
    scale: 2

  semantic:
    meaning: 订单商品金额合计
    unit: CNY

  required: true
  nullable: false

  source:
    kind: calculated
    expression: sales_order.calculate_total

  storage:
    mode: materialized
```

这里的关键是把字段的不同维度分开：

| 维度 | 说明 |
|---|---|
| Identity | 字段唯一 ID |
| Display | 名称、说明、显示格式 |
| Type | 数据类型、精度、枚举 |
| Constraint | 必填、范围、唯一性 |
| Semantic | 业务含义、单位、编码 |
| Source | 用户输入、系统生成、计算 |
| Storage | JSONB、系统列、关联查询、物化 |
| Security | 可见、可读、可写权限 |
| Lifecycle | 字段在哪些状态允许修改 |

这样，同一个字段就能被表单、计算、权限、报表和 AI 正确理解。

### 2. 字段类型体系应该分成三层

我建议采用：

**第一层：基础类型**

- String
- Integer
- Decimal
- Boolean
- Date
- DateTime
- Time
- Enum
- JSON
- Binary / FileRef

**第二层：业务值类型**

- Money
- Percentage
- Quantity
- Duration
- Address
- PhoneNumber
- Email
- UserRef
- DepartmentRef
- ObjectRef

**第三层：复合结构类型**

- Object
- Array
- Collection
- Reference
- MasterDetail
- PolymorphicReference

例如金额不能仅仅是 Decimal。

金额还需要货币单位、精度、舍入方式和计算规则。

数量也不应该只是一个 Decimal。它可能还需要单位、换算关系和精度。

对于你希望支持的计算字段，这一点尤其重要。

例如：

```text
订单金额 = 数量 × 单价
```

如果数量是“箱”，单价是“元/件”，那么必须先明确单位换算关系。

否则，表达式类型正确，也可能在业务上算错。

### 3. 系统字段应该属于平台保留字段域

你之前确定的六个系统字段：

- 创建人
- 创建时间
- 修改人
- 修改时间
- 负责部门 ID
- 负责人 ID

以及流程状态，都应该由平台统一定义和控制。

我建议将其分为两类：

| 类型 | 字段 |
|---|---|
| 审计字段 | created_by、created_at、updated_by、updated_at |
| 组织与流程字段 | owner_department_id、owner_user_id、workflow_status |

但这里有一个需要修正的地方：

**流程状态不应该在所有业务对象上都被视为一个完全通用的字段。**

一个订单可能同时有：

- 订单状态。
- 审批状态。
- 付款状态。
- 发货状态。

它们是不同的状态机。

平台可以提供统一的状态管理机制，但不能把这些状态合并成一个 `workflow_status`。

---

## 五、关系模型：必须区分数据库关系和业务关系

关系模型是另一个容易做错的地方。

例如：

- 一个客户可以有多张订单。
- 一个订单属于一个客户。
- 一个用户可以属于多个部门。
- 一个部门可以有多个用户。
- 一个订单可以有多个商品。
- 一个商品可以出现在多张订单中。

如果只用数据库外键表示关系，无法充分表达业务语义。

### 1. 建议支持六类关系

| 关系类型 | 语义 | 例子 |
|---|---|---|
| Reference | 引用另一个对象 | 订单引用客户 |
| Composition | 强拥有关系 | 订单包含订单明细 |
| Association | 一般关联 | 客户与联系人 |
| Membership | 成员关系 | 用户属于部门 |
| Hierarchy | 层级关系 | 部门上下级 |
| Dependency | 业务依赖 | 出库单来源于销售订单 |

其中最重要的是 Composition 和 Reference。

**Composition：**

- 子对象的生命周期依赖父对象。
- 一般不能独立存在。
- 通过父对象的操作修改。
- 可以作为同一聚合的一部分。

**Reference：**

- 被引用对象有独立身份。
- 不应该因为父对象删除就自动删除。
- 通常通过 ID 或引用对象访问。

### 2. 关系应该有业务约束

例如：

```yaml
relationship:
  id: sales_order_customer
  from: sales_order
  to: customer

  kind: reference

  cardinality:
    from: many
    to: one

  constraints:
    required: true
    allow_delete_target: false
    snapshot_fields:
      - customer_name
      - customer_tax_number
```

这个定义告诉平台：

- 一张订单必须有一个客户。
- 一个客户可以关联多张订单。
- 被订单引用的客户不能随意删除。
- 订单需要保存成交时的客户信息快照。

再例如，用户和部门关系：

```yaml
relationship:
  id: user_department
  from: user
  to: department

  kind: membership

  cardinality:
    from: many
    to: many

  attributes:
    - membership_status
    - joined_at
    - position
```

这里还需要补充一个平台级约束：

用户可以属于多个部门，但每次业务操作必须有明确的激活部门。

激活部门是执行上下文，不是用户与部门关系本身。

### 3. 关系需要支持生命周期和有效期

例如员工从销售一部调到销售二部。

如果只修改当前部门关系，历史业务可能失去原来的组织归属。

因此，成员关系可以增加：

```text
valid_from
valid_to
status
```

这样系统能够回答：

- 某员工现在属于哪个部门？
- 某张历史订单发生时，他属于哪个部门？
- 某次审批发生时，他是否具有对应组织权限？

这对于审批审计和历史数据权限非常重要。

---

## 六、业务不变量：这是 BDM 最重要的组成部分

前面讨论了字段、关系和状态，但还没有真正定义一个对象必须始终满足什么条件。

这就是 Invariant（业务不变量）。

它不是普通表单校验。

普通表单校验通常是：

> 用户填写订单时，订单金额不能为空。

业务不变量则是：

> 一个已取消的订单不能再发货。

两者的重要程度不同。

### 1. 区分四种规则

| 规则类型 | 解决的问题 | 示例 |
|---|---|---|
| Field Constraint | 字段值是否合法 | 数量必须大于零 |
| Object Invariant | 对象必须始终满足什么条件 | 订单总金额不能为负 |
| Relationship Constraint | 对象之间必须满足什么关系 | 订单客户必须有效 |
| Transition Guard | 状态转换需要满足什么条件 | 已取消订单不能发货 |

还有一种容易混淆的规则：

**业务决策规则（Decision）**。

例如：

> 订单金额超过 10 万元需要总经理审批。

这不是不变量。

它是决定流程走向的业务决策。

### 2. 不变量必须作用于所有修改入口

假设一个销售订单有约束：

```text
订单状态 = 已取消
    ⇒ 不允许发货
```

那么下面这些入口都必须遵守：

- PC 页面。
- 手机页面。
- AI 助手。
- 微信接口。
- API。
- 定时任务。
- 自动化流程。

如果只是把“发货按钮”隐藏掉，并不能保证业务正确。

真正的校验应该位于业务操作执行层。

例如：

```yaml
invariant:
  id: sales_order.not_ship_after_cancel
  entity: sales_order

  expression:
    not:
      all:
        - status == "cancelled"
        - operation == "ship"

  enforcement:
    level: operation_execution

  severity: error
```

上面是概念表达，最终需要定义更严格的表达式语法。

### 3. 不变量应该具有执行级别

我建议至少分成：

- `DISPLAY`：只用于页面提示。
- `VALIDATION`：提交时校验。
- `OPERATION`：业务操作执行前强制检查。
- `TRANSACTION`：必须与数据修改处于同一事务。
- `GLOBAL`：需要跨对象或跨系统协调。

例如：

| 约束 | 级别 |
|---|---|
| 客户名称不能为空 | VALIDATION |
| 订单不能重复提交 | OPERATION |
| 库存不能小于零 | TRANSACTION |
| 同一客户不能被重复分配独占销售负责人 | 视业务实现，可能需要 TRANSACTION 或 GLOBAL |

这里必须注意：`GLOBAL` 不代表数据库可以自动实现跨系统原子约束，而是表示需要更高层的协调和一致性策略。

### 4. 不变量需要依赖分析

例如：

```text
订单总金额 = Σ(明细数量 × 明细单价)
```

这条规则依赖：

- 订单明细集合。
- 明细数量。
- 明细单价。

如果用户修改了单价，系统应该知道订单总金额需要重新计算。

如果用户删除了明细，也必须重新计算。

因此，每个表达式和不变量都要记录依赖字段和依赖对象。

这也是后续 AI 增量修改业务模型时能够准确分析影响范围的基础。

---

## 七、计算字段、公式与决策应该采用统一的表达式体系

我建议不要为计算字段、表单校验、流程条件、权限规则分别开发四套表达式语言。

应该有一套统一的类型化表达式体系，但允许不同场景使用不同的能力子集。

例如：

| 使用场景 | 是否允许副作用 |
|---|---|
| 计算字段 | 不允许 |
| 表单校验 | 不允许 |
| 决策条件 | 不允许 |
| 权限判断 | 不允许 |
| 业务操作 | 允许通过显式操作执行 |
| 流程编排 | 允许通过节点调用操作 |

这里可以继续研究 [CEL（Common Expression Language）](https://cel.dev/overview/cel-overview)，它适合类型化、受限、可嵌入的表达式计算。

但我不建议把 CEL 原始语法直接暴露给普通业务用户。

应该提供：

- 可视化公式编辑器。
- 字段拖拽。
- 函数选择。
- 类型检查。
- 实时计算预览。
- 高级表达式编辑模式。

例如，用户看到的是：

**订单总金额**

[SUM] 订单明细

[数量] ✗ [单价]

预览：¥12,580.00

[类型检查通过]

但底层保存的是结构化表达式定义，而不是一段由界面拼接的任意代码。

### 1. 计算字段需要明确计算模式

我建议至少支持四种：

| 模式 | 含义 | 示例 |
|---|---|---|
| Virtual | 读取时计算 | 当前订单的剩余金额 |
| Materialized | 修改时计算并保存 | 订单总金额 |
| Snapshot | 在业务时点固定 | 成交时商品单价 |
| Aggregated | 从关联对象汇总 | 客户累计销售额 |

这四种模式不能混淆。

例如，订单总金额通常可以作为 Materialized 字段，避免每次读取都扫描所有明细。

但是成交时商品名称和价格应该是 Snapshot，不能因为商品档案更新就跟着变化。

客户累计销售额可能是 Aggregated，但必须明确统计范围、刷新机制和数据一致性要求。

### 2. 计算字段必须形成依赖图

例如：

```text
quantity ─────┐
              ├── line_amount ───┐
unit_price ───┘                  │
                                 ├── total_amount
discount ────────────────────────┘
```

编译器需要检查：

- 是否存在循环依赖。
- 依赖字段是否存在。
- 输入输出类型是否兼容。
- 是否存在空值传播问题。
- 是否需要重新计算。
- 是否需要保存计算结果。

如果公式出现：

```text
A = B + 1
B = A + 1
```

必须在发布之前检测出循环依赖。

---

## 八、状态机应该是业务对象的一等定义

之前我们已经讨论过流程状态，但现在要明确：

**业务对象的状态和业务流程实例的状态不是同一件事。**

例如销售订单：

```text
订单状态：
草稿 → 待审批 → 已确认 → 履约中 → 已完成
                     ↓
                   已取消
```

审批流程本身也有状态：

```text
流程状态：
运行中 → 等待审批 → 已完成
                  ↓
                已终止
```

审批任务还有自己的状态：

```text
任务状态：
待处理 → 已同意
       → 已拒绝
       → 已转交
       → 已取消
```

这三个状态机应该独立定义。

### 1. 每个状态机都应该声明状态、转换和守卫条件

例如：

```yaml
state_machine:
  id: sales_order.lifecycle
  entity: sales_order

  initial_state: draft

  states:
    - draft
    - pending_approval
    - confirmed
    - fulfilling
    - completed
    - cancelled

  transitions:
    - id: submit
      from: draft
      to: pending_approval
      operation: sales_order.submit

    - id: approve
      from: pending_approval
      to: confirmed
      operation: sales_order.approve

    - id: start_fulfillment
      from: confirmed
      to: fulfilling
      operation: sales_order.start_fulfillment

    - id: complete
      from: fulfilling
      to: completed
      operation: sales_order.complete

    - id: cancel
      from:
        - draft
        - pending_approval
        - confirmed
      to: cancelled
      operation: sales_order.cancel
```

实际的状态转换定义还需要包含：

- 角色和权限。
- 前置条件。
- 必须执行的领域操作。
- 产生的事件。
- 失败后的状态。
- 是否允许撤销。
- 是否允许重复调用。

### 2. 状态字段不能被普通对象更新操作直接修改

例如：

```text
sales_order.status = "completed"
```

这应该被禁止。

完成订单必须调用：

```text
sales_order.complete
```

由这个操作统一检查：

- 当前订单是否处于履约中。
- 是否还有未发货明细。
- 是否完成必要的业务校验。
- 是否需要生成完成记录。
- 是否应该发布订单完成事件。

这样可以避免状态被任意修改。

### 3. 允许用户定义状态机，但平台控制状态转换机制

业务搭建者应该可以：

- 增加业务状态。
- 定义允许的状态转换。
- 设置状态转换条件。
- 指定执行操作。
- 定义状态变化后的通知。

但不能绕过平台的权限、事务、幂等和审计机制。

这使状态机成为业务模型的一部分，而不是某个流程设计器里的临时配置。

---

## 九、业务操作和事件必须形成统一的语义关系

现在我们已经有了：

- Entity。
- Field。
- Relationship。
- Invariant。
- Expression。
- StateMachine。

接下来是业务行为。

这里我建议引入三个不同的概念：

| 概念 | 含义 | 例子 |
|---|---|---|
| Query | 读取业务信息 | 查询客户订单 |
| Command | 表达一次业务意图 | 提交销售订单 |
| Domain Event | 已经发生的业务事实 | 销售订单已提交 |

它们不能互相替代。

例如：

```text
Command:
  sales_order.submit
```

这是一个请求，表达“希望提交订单”。

执行成功后：

```text
Event:
  sales_order.submitted
```

这是一个事实，表达“订单已经成功提交”。

如果提交失败，就不能发布 `sales_order.submitted` 事件。

### 1. 事件应该是业务事实，而不是数据库操作记录

以下事件有明确业务意义：

- 客户已创建。
- 订单已提交。
- 订单已审批。
- 库存已预占。
- 商品已出库。
- 付款已确认。

以下则不应该直接作为领域事件：

- 数据库记录更新。
- 某个字段发生变化。
- 某张表新增一行。

后者可以作为技术审计日志或数据变更事件，但不能自动当作业务事实。

DDD 的领域事件设计也强调，事件应该表达领域中有意义的事实，而不是简单记录数据库插入。[1](https://github.com/microsoftdocs/architecture-center/blob/main/docs/microservices/model/tactical-domain-driven-design.md)[2](https://www.dddesigner.com/en/guide/)

### 2. 一个操作可以产生多个事件

例如：

```text
sales_order.submit
```

成功后可能产生：

```text
sales_order.submitted
sales_order.approval_required
```

不过，我建议尽量避免同一个操作产生过多互相重叠的事件。

更好的做法是：

- 只发布已经发生的业务事实。
- 后续决策由事件订阅策略处理。
- 不把尚未发生的动作伪装成事件。

例如：

`order.submitted` 是事实。

`approval_required` 更适合作为根据订单金额和规则计算出的决策结果，除非业务确实将其定义为一个独立事实。

### 3. 事件和操作需要建立明确关系

```yaml
operation:
  id: sales_order.submit

  input:
    order_id: ObjectRef

  effects:
    - transition:
        entity: sales_order
        from: draft
        to: pending_approval

  emits:
    - sales_order.submitted
```

然后由事件订阅机制触发后续流程：

```yaml
subscription:
  event: sales_order.submitted

  actions:
    - operation: sales_order.evaluate_approval
```

这使得事件机制可以独立于具体页面和流程存在。

---

## 十、权限必须进入业务语义模型，而不是仅仅附着在页面上

你之前已经明确了权限模型需要覆盖：

- 用户。
- 角色。
- 部门负责人。
- 记录级权限。
- 操作级权限。
- 字段级可见和可编辑权限。

现在需要把它们统一纳入 BDM。

### 1. 权限应该有四个维度

| 权限维度 | 控制内容 | 示例 |
|---|---|---|
| Object Policy | 能否访问对象 | 是否可以访问销售订单 |
| Record Policy | 能看到哪些记录 | 只能看到自己负责的订单 |
| Operation Policy | 能执行哪些业务操作 | 能否审批订单 |
| Field Policy | 能读取或修改哪些字段 | 不能修改成交单价 |

另外还需要考虑：

- 当前激活部门。
- 业务数据所属部门。
- 当前用户的角色。
- 部门负责人关系。
- 记录负责人。
- 流程当前节点和任务处理者。

### 2. 权限策略应该和业务对象分离，但允许对象引用它

例如：

```yaml
policy:
  id: sales_order.read

  target:
    entity: sales_order

  rules:
    any:
      - owner_user_id == context.current_user.id

      - owner_department_id in
        context.managed_departments
```

这里需要注意，`managed_departments` 必须由可信的组织服务计算，不能由 AI 或客户端任意传入。

再例如：

```yaml
policy:
  id: sales_order.approve

  target:
    operation: sales_order.approve

  rules:
    all:
      - context.current_user.id
        == task.assignee_id

      - task.status == "pending"
```

这样，同一个权限定义可以被：

- 页面按钮。
- API。
- AI 操作。
- 工作流。
- 批量任务。

共同引用。

### 3. 权限检查必须在服务端执行

页面隐藏按钮只是用户体验优化。

真正的权限检查必须在业务操作执行时完成。

尤其要防止：

- AI 代替用户越权操作。
- 用户修改 HTTP 参数绕过部门限制。
- 批量操作访问无权读取的记录。
- 通过关联对象间接读取敏感字段。
- 流程使用发起人权限执行本应由审批人执行的动作。

我建议所有操作明确权限执行主体：

```text
Execution Principal:
  initiator
  current_actor
  delegated_actor
  system_actor
```

例如，一个自动化流程由用户发起，但第二天才执行。

系统必须明确它是：

- 以发起人的身份继续执行。
- 以当前任务处理人的身份执行。
- 以受限系统身份执行。

不能默认继承最初发起人的全部权限。

---

## 十一、交互模型与业务模型分离，但必须建立强关联

现在可以进一步回答一个重要问题：

为什么页面模型不能直接定义业务行为？

因为页面是业务对象的一种呈现形式，不应该成为业务规则的唯一载体。

例如：

一个销售订单有：

- PC 列表。
- 手机列表。
- PC 详情。
- 手机详情。
- 审批工作台。
- 统计看板。
- 客户门户中的订单视图。

它们都在展示同一个业务对象。

但交互方式可以完全不同。

### 1. 页面应该绑定业务能力，而不是直接操作字段

例如 PC 订单详情页：

```text
[保存草稿]
[提交审批]
[取消订单]
[确认发货]
```

这些按钮应该分别调用：

```text
sales_order.save_draft
sales_order.submit
sales_order.cancel
sales_order.ship
```

而不是由按钮直接执行 SQL 或任意修改对象字段。

这样，同一个业务操作就可以被：

- PC 按钮调用。
- 手机按钮调用。
- AI 调用。
- 自动化流程调用。
- 微信语音助手调用。

### 2. 页面模型需要支持多种数据呈现方式

我建议将 View 和 Page 分开。

| 定义 | 作用 | 例子 |
|---|---|---|
| View | 定义业务数据如何展示 | 列表、卡片、表格、时间线 |
| Page | 定义页面如何组合 | 订单详情页、审批页 |
| Component | 定义视觉组件 | 文本框、按钮、商品选择器 |
| Interaction | 定义用户交互 | 点击、选择、确认、跳转 |
| Layout | 定义布局结构 | 双栏、卡片、响应式布局 |

例如：

```text
SalesOrder
  ├── View: sales_order.table
  ├── View: sales_order.mobile_card
  ├── View: sales_order.timeline
  ├── Page: sales_order.detail_pc
  ├── Page: sales_order.detail_mobile
  └── Page: sales_order.approval
```

这比把所有内容都塞进一个页面定义更加灵活。

### 3. 组件需要有能力契约

例如一个商品选择组件：

```text
Component:
  product_selector

Input:
  warehouse_id
  category_filter

Output:
  product_ref

Interactions:
  select
  search
  clear
```

组件只负责选择和展示商品。

如果需要添加商品明细，应该调用业务操作，而不是直接绕过业务规则写入订单。

这样可以支持专业开发者扩展组件，同时不会破坏统一业务语义。

---

## 十二、PostgreSQL + JSONB：业务模型如何映射到数据库？

现在我们已经从业务语义角度定义了对象、关系、规则和操作，接下来必须考虑如何落地。

你之前确定使用 PostgreSQL，业务数据主要采用 JSONB。这一方向可以继续，但我建议采用**关系型结构与 JSONB 混合存储**，而不是所有东西都放进 JSONB。

### 1. 三种存储方式

| 存储方式 | 适用内容 | 例子 |
|---|---|---|
| 关系型列 | 高频查询、关联、约束、索引 | ID、状态、负责人、部门 |
| JSONB | 动态业务字段 | 客户自定义属性、订单扩展信息 |
| 关联表 | 多对多、主从、历史关系 | 用户部门关系、订单明细 |

例如销售订单：

```text
sales_order
  id
  order_no
  customer_id
  owner_user_id
  owner_department_id
  status
  version
  data JSONB
  created_at
  updated_at
```

订单明细：

```text
sales_order_line
  id
  order_id
  product_id
  quantity
  unit_price
  line_amount
  data JSONB
```

这里不建议将订单明细全部放入订单 JSONB 数组中。

原因是订单明细通常需要：

- 单独查询。
- 分页。
- 排序。
- 汇总。
- 关联商品。
- 参与库存操作。
- 独立进行数据权限检查。

采用独立关系表更容易满足这些要求。

而对于客户的非核心扩展字段，放在 JSONB 中通常更合适。

### 2. 不要把 JSONB 当作没有类型的任意字典

虽然数据存储使用 JSONB，但平台必须有正式字段 Schema。

例如：

```json
{
  "customer_level": "A",
  "industry": "制造业",
  "annual_revenue": 12000000
}
```

平台仍然需要知道：

- `customer_level` 是枚举。
- `industry` 是字符串。
- `annual_revenue` 是 Decimal。
- 哪些字段必填。
- 哪些字段允许为空。
- 哪些字段需要索引。
- 哪些字段允许用户修改。

因此：

**业务定义是强类型的，存储可以是动态的。**

另外，JSONB 的字段类型、索引、唯一性和外键约束不能像普通关系型列一样自然地表达。对关键业务约束，应该使用专门的关系列、数据库约束或领域操作，不要依赖应用层任意读取 JSONB 后再判断。

### 3. 建议将平台定义数据与业务数据分离

平台定义表可以包括：

| 表 | 用途 |
|---|---|
| bdm_domain | 业务领域 |
| bdm_entity | 对象定义 |
| bdm_field | 字段定义 |
| bdm_relationship | 关系定义 |
| bdm_expression | 表达式 |
| bdm_invariant | 业务不变量 |
| bdm_policy | 权限策略 |
| bdm_operation | 操作定义 |
| bdm_state_machine | 状态机 |
| bdm_event | 事件定义 |
| bdm_workflow | 流程定义 |
| bdm_view | 视图定义 |
| bdm_page | 页面定义 |
| bdm_component | 组件定义 |
| bdm_dependency | 依赖关系 |
| bdm_release | 发布版本 |

这些表存储的是平台的业务定义，而不是实际业务记录。

建议所有定义资产都采用统一的版本管理机制。

已发布版本不可原地修改；修改产生新版本，发布时生成依赖快照。

---

## 十三、用销售订单完整验证 BDM

前面我们已经有很多抽象概念。现在需要验证这些概念是否真的能够共同描述一个业务。

下面给出一个相对完整的销售订单模型。

### 1. 对象关系

**销售订单 SalesOrder**

[聚合根]

订单编号、客户、销售人员、仓库、金额、订单状态

*Composition：内部拥有*

**订单明细 SalesOrderLine**

商品、数量、单位、成交单价、明细金额

---

*外部对象引用（Reference）*

- **客户 Customer**
  *客户身份与成交快照*
- **商品 Product**
  *商品身份与商品快照*
- **销售人员 User**
  *订单负责人*
- **仓库 Warehouse**
  *履约仓库*

---

**关联业务记录**

- 审批实例
- 库存预占记录
- 出库单
- 发货单

这里审批实例、库存预占、出库单和发货单都有自己的生命周期，不应该直接作为订单内部的普通子对象随意修改。

### 2. 对象定义

```yaml
entity:
  id: sales_order
  name: 销售订单
  domain: sales

  aggregate:
    root: true

  fields:
    - order_no
    - customer_id
    - salesperson_id
    - warehouse_id
    - total_amount
    - order_status

  children:
    - sales_order_line

  references:
    - customer
    - user
    - warehouse
```

订单明细：

```yaml
entity:
  id: sales_order_line
  name: 销售订单明细

  aggregate:
    root: false
    parent: sales_order

  fields:
    - product_id
    - quantity
    - unit
    - unit_price
    - line_amount
```

### 3. 计算定义

```text
明细金额 = 数量 × 成交单价

订单金额 = SUM(所有明细金额)

订单应付金额 =
  订单金额 - 优惠金额 + 运费 + 税额
```

需要注意：

- 成交单价是订单快照。
- 商品当前价格变化不影响历史订单。
- 数量必须大于零。
- 金额计算使用 Decimal。
- 舍入规则必须统一。
- 订单总金额必须由明细计算得出，不能同时允许用户任意修改。

### 4. 业务不变量

```text
订单明细数量 > 0

订单明细单价 >= 0

订单总金额 >= 0

已取消订单不能发货

已提交订单不能直接修改成交单价

已完成订单不能再次完成

实际出库数量不能超过允许出库数量
```

这些规则分别由字段约束、对象不变量、状态转换约束和库存领域操作执行。

### 5. 操作定义

```text
sales_order.create
sales_order.save_draft
sales_order.submit
sales_order.approve
sales_order.reject
sales_order.cancel
sales_order.reserve_inventory
sales_order.ship
sales_order.complete
```

这些操作都通过统一能力契约注册。

### 6. 事件定义

```text
sales_order.created
sales_order.submitted
sales_order.approved
sales_order.rejected
sales_order.cancelled
sales_order.shipped
sales_order.completed
```

事件描述已经发生的业务事实。

### 7. 权限定义

```text
销售人员：
  只能查看自己负责的订单

部门经理：
  可以查看当前管理部门的订单

财务：
  可以查看涉及财务审批的订单

仓库人员：
  可以处理授权仓库的出库任务
```

字段权限还可以进一步规定：

- 销售人员不能修改审批结果。
- 仓库人员不能修改订单成交价格。
- 财务人员可以查看金额，但不一定能修改订单明细。

### 8. 流程定义

```text
创建订单
    ↓
计算订单金额
    ↓
提交订单
    ↓
检查信用额度
    ↓
是否需要财务审批？
    ├── 是 → 财务审批
    └── 否
          ↓
检查库存
    ↓
库存预占
    ↓
安排发货
    ↓
实际出库
    ↓
订单完成
```

这个业务定义可以同时供：

- PC 订单管理。
- 手机订单管理。
- 审批工作台。
- 仓库工作台。
- AI 业务助手。
- API 集成。
- 自动化任务。

共同使用。

这才是统一业务定义模型真正的价值。

---

## 十四、BDM 编译器：把业务定义变成可以执行的系统

我认为 BDM 不能仅仅是一个配置存储系统。

它应该配套一个正式的编译器。

业务定义是源代码，编译结果才是运行时能够直接使用的定义。

### 1. 编译流程

**BDM 源定义**

*对象、字段、关系、规则、操作、流程、页面*

**1. Schema 校验**

*格式、字段、类型、必填项*

**2. 语义绑定**

*对象引用、字段引用、操作引用、上下文绑定*

**3. 依赖分析**

*依赖图、循环依赖、影响范围、版本兼容*

**4. 业务约束检查**

*不变量、权限、状态机、副作用、事务边界*

**5. 业务仿真**

*正常、异常、边界、并发和权限测试*

**6. 生成运行定义**

*运行时对象、索引、操作契约、流程定义、页面定义*

**7. 发布与版本锁定**

### 2. 编译器应该产生什么？

不建议运行时每次执行都重新解析全部 BDM。

编译后可以产生：

| 编译产物 | 用途 |
|---|---|
| Entity Runtime Schema | 运行时对象和字段定义 |
| Relationship Index | 关系查询和引用校验 |
| Expression Plan | 编译后的表达式 |
| Invariant Plan | 业务不变量检查计划 |
| Permission Plan | 权限执行计划 |
| Operation Plan | 操作输入输出和执行契约 |
| State Machine Plan | 状态转换定义 |
| Workflow Plan | 可执行流程定义 |
| View Plan | PC、手机等视图定义 |
| Dependency Manifest | 依赖版本快照 |

编译产物应该具有确定的版本和内容摘要，便于缓存、回滚和排查问题。

### 3. 修改定义应该采用增量 Change Set

这与你之前希望 AI 不要每次重生成整个模块的要求一致。

例如，用户说：

> 销售订单增加一个客户行业字段，并在订单列表中显示。

AI 不应该重新生成整个销售订单模块。

它应该生成一个 Change Set：

```text
Change Set:
  1. Add field customer_industry_snapshot
  2. Add field relationship or snapshot mapping
  3. Modify sales_order.list view
  4. Add dependency references
```

编译器检查：

- 新字段是否存在。
- 类型是否正确。
- 字段是否与现有字段冲突。
- 页面引用是否有效。
- 是否影响历史数据。
- 是否需要数据迁移。
- 是否存在权限问题。

只有通过检查后才允许发布。

---

## 十五、必须进一步确定的四个架构问题

BDM 的主要概念已经比较清晰，但我不建议现在就开始冻结最终 Schema。还有四个问题会显著影响设计。

### 问题一：聚合边界应该由谁决定？

我的建议：

- 平台提供默认规则。
- 业务搭建者通过主从关系进行初步建模。
- 编译器检查事务边界和引用关系。
- 专业开发者可以定义复杂聚合。

不要要求普通业务用户学习 DDD 的全部概念。

设计器可以用“主数据、明细数据、关联数据”等业务语言表达，平台内部再映射为 Entity、Aggregate 和 Relationship。

### 问题二：所有对象是否都使用 JSONB？

我的建议是混合存储。

- 动态业务字段采用 JSONB。
- 关键系统字段采用关系型列。
- 高频查询字段可以物化为关系型列。
- 主从关系采用独立表。
- 重要约束采用数据库约束和领域操作共同保证。

不要因为低代码需要灵活，就牺牲数据库查询和一致性能力。

### 问题三：是否应该采用事件溯源？

我的建议是：**第一版不要全面采用 Event Sourcing（事件溯源）。**

普通业务模块采用当前状态存储，加独立审计记录和业务事件即可。

对于库存流水、财务流水等需要强历史追溯的业务，可以采用不可变业务流水模型。

只有当业务确实需要通过事件历史重建状态、时间点查询或复杂审计时，再考虑完整事件溯源。

事件溯源的优势是保留状态变化的完整历史，但同时会增加事件版本、投影、重建和运维复杂度。[4](https://software-architecture-guild.com/guide/architecture/domains/domain-model-building-blocks/)[5](https://softwaremill.com/implementing-event-sourcing-using-a-relational-database/)

### 问题四：BDM 是不是必须采用一个超级 Schema？

我的建议是：**统一元模型，不统一成一个巨大的对象结构。**

例如：

```text
BDM
  ├── Entity Definition
  ├── Relationship Definition
  ├── Expression Definition
  ├── Policy Definition
  ├── Operation Definition
  ├── State Machine Definition
  ├── Workflow Definition
  ├── Event Definition
  ├── View Definition
  └── Page Definition
```

每个定义域有自己的正式 Schema，但通过统一的 ID、类型引用、版本和依赖机制连接。

这样既有统一性，又不会让整个系统变成一个无法维护的超级 JSON。

---

## 十六、我建议最终采用的 BDM 核心规范

经过本轮研究，我建议把统一业务定义模型收敛为以下十二个核心定义域：

| 定义域 | 核心职责 | 必要程度 |
|---|---|---|
| Domain | 业务领域及边界 | 必须 |
| Entity | 业务对象、字段、聚合 | 必须 |
| Relationship | 对象关系 | 必须 |
| Expression | 计算和条件表达式 | 必须 |
| Invariant | 业务不变量 | 必须 |
| Policy | 权限及访问策略 | 必须 |
| Operation | 业务行为和操作契约 | 必须 |
| StateMachine | 对象生命周期 | 必须 |
| Event | 业务事实和事件 | 必须 |
| Workflow | 跨操作编排 | 必须 |
| View | 数据展示模型 | 必须 |
| Page | 页面布局和交互 | 必须 |

Integration、Task、Schedule、Component、Report 等则可以作为扩展定义域。

其中，Task 可以先作为平台内置业务对象，Integration 可以作为操作执行能力的一种扩展，Report 可以作为独立的呈现与查询定义。

**最重要的不是十二个名字，而是它们之间的引用必须有明确类型和版本。**

例如：

```text
Page
  └── View
        └── Entity
              ├── Fields
              ├── Relationships
              ├── Invariants
              ├── Policies
              ├── Operations
              │     └── Events
              └── StateMachine
                    └── Workflow
```

这不是唯一的依赖方向，但它表达了业务定义之间的基本关联。

---

## 十七、我对整个架构的进一步判断

到目前为止，我们已经形成了三个相互支撑的基础体系：

[第一部分]

**企业业务能力本体**

定义平台能够做什么。

通用原语、领域操作、业务模板。

---

[第二部分]

**业务组合与执行一致性**

定义如何组合，以及如何保证正确执行。

类型、数据流、事务、幂等、并发、补偿、持久化流程。

---

[第三部分]

**统一业务定义模型**

定义企业业务究竟是什么。

对象、关系、字段、不变量、权限、操作、状态、事件、页面。

三者关系可以概括为：

\[
\text{BDM}+\text{Capability Registry}
\xrightarrow{\text{Compiler}}
\text{Executable Business System}
\]

这里还需要加入运行时执行保障：

\[
\text{Executable Business System}
+\text{Execution Runtime}
=\text{Reliable Business Application}
\]

我认为这已经开始接近一套完整的低代码业务操作系统，而不只是传统意义上的表单、流程和报表设计器。

### 下一阶段：AI 如何理解和构建整套企业业务？

接下来最值得研究的是第四部分：

**《AI 驱动的业务建模、能力发现与增量编译体系》**

我建议重点解决五个问题：

1. AI 如何从用户的自然语言中提取业务对象、关系、规则、操作和交互意图。
2. 如何让 AI 按需发现平台能力，而不是把整个系统 Schema 都放入上下文。
3. 如何将模糊需求转化为结构化 BDM，并识别缺失、冲突和歧义。
4. 如何生成最小 Change Set，避免 AI 重写整个模块。
5. 如何让 AI 在发布之前通过静态验证、业务仿真和影响分析，确保修改不会破坏现有业务。

我还想特别深入一个问题：

**能否让 AI 不直接生成 BDM，而是先生成一份“业务意图模型”，再由平台编译器负责将其逐步转换成 BDM？**

我的倾向是肯定的。

因为用户说“我想让销售经理看到本部门所有逾期客户”，这句话并没有明确指定：

- 哪个客户对象。
- 什么叫逾期。
- 销售经理的部门范围如何确定。
- 是否包含下级部门。
- 逾期客户应该如何排序。
- 是增加一个视图，还是创建一个待办工作台。

如果 AI 直接生成最终配置，就很容易把猜测当成事实。

更可靠的方式应该是：

```text
自然语言需求
    ↓
业务意图模型
    ↓
缺失信息与歧义识别
    ↓
能力和业务定义发现
    ↓
BDM Change Set
    ↓
编译与验证
    ↓
仿真
    ↓
用户确认
    ↓
发布
```

这会成为你希望实现的“普通人用自然语言搭建复杂企业应用”的核心技术路线。

**我的建议是下一步优先研究业务意图模型（Business Intent Model），而不是立即开始设计 AI Agent 的提示词。** 先确定 AI 应该理解什么、输出什么、哪些事情必须向用户确认，才能真正避免小模型实施走偏。
