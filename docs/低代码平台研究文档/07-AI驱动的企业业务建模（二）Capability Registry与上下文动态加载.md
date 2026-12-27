# AI 驱动的企业业务建模体系（第二部分）：Capability Registry 与上下文动态加载

> **研究系列**：低代码平台研究文档 · 第 07 篇 / 共 22 篇  
> **原始来源**：ChatGPT 会话《低代码平台设计方案》· 第 7 轮助手回复 · https://chatgpt.com/share/6b2fb229-8840-83ec-8413-29354a1c1d13  
> **原文标题**：AI 驱动的企业业务建模体系（第二部分）：Capability Registry 与上下文动态加载  
> **触发提问**：继续研究  
> **整理说明**：正文为会话原文，仅统一了标题层级并移除界面提示语；引用链接保留原样。

---

上一阶段我们确定了：AI 不应该直接从自然语言生成 BDM，而应该先生成 Business Intent，再经过语义绑定和验证形成 BDM Change Set。

现在要解决下一个关键问题：

**当企业系统已经积累了大量业务对象、字段、关系、规则、操作、页面和流程时，AI 怎样准确找到当前任务需要的能力，而不必把整个系统装进上下文？**

这不仅是一个检索问题。它实际上涉及三件事：

1. 平台如何准确描述自己拥有哪些业务能力。
2. AI 如何根据意图逐步发现相关能力。
3. 平台如何保证 AI 找到的能力真实存在、版本正确、当前可用，并且有权使用。

我建议把它设计成一个独立的基础设施：**Capability Registry（业务能力注册中心）**，并配套一个 **Context Builder（上下文构建器）**。

先明确一个核心判断：

**向量数据库可以帮助发现候选能力，但不能成为业务能力的事实来源。** 能力是否存在、接口是什么、依赖什么、是否启用、版本是什么，必须由结构化注册信息决定。

## 一、先区分三个容易混淆的概念

我建议不要把 Capability Registry 简单理解成“给 AI 使用的工具列表”。它应该比工具列表高一个层次。

| 概念 | 回答的问题 | 典型内容 |
|---|---|---|
| Business Definition | 企业业务是什么 | 客户、订单、部门、库存规则 |
| Capability | 平台能够提供什么能力 | 查询客户、计算逾期、审批订单 |
| Tool / API | 如何调用某项能力 | `customer.search`、`order.approve` |

例如：

- `Customer` 是业务对象定义，不是执行能力。
- `customer.search` 是查询客户的业务能力。
- `query_records` 是平台提供的通用技术执行工具。
- `customer.search` 最终可以通过 `query_records` 执行，但两者不是同一个概念。

这一区分非常重要。

如果把所有能力都做成工具，最终会出现几百个甚至几千个工具，模型很难选择。如果只提供几个通用工具，又容易让模型直接操作底层数据，绕开业务语义。

我建议采用三层结构：

**业务能力层（Business Capability）**

客户查询、订单审批、库存预占、销售统计

**执行接口层（Execution Interface）**

参数 Schema、前置条件、权限要求、执行保证、结果结构

**技术执行层（Runtime Primitive）**

读取、计算、修改、事务、消息、外部 API

这样，AI 首先理解业务能力，再决定调用哪个执行接口，底层技术实现可以变化，而业务语义保持稳定。

---

## 二、Capability Registry 应该注册什么？

这里我建议采用一个统一注册中心，但不要把所有定义都变成同一种 Capability。

它应当管理六大类内容：

| 类别 | 注册内容 | 示例 |
|---|---|---|
| Data Capability | 数据和对象 | Customer、Order、Product |
| Semantic Capability | 业务语义 | 逾期定义、有效跟进、可用库存 |
| Operation Capability | 业务操作 | 提交订单、审核订单、预占库存 |
| Process Capability | 业务过程 | 销售审批、采购流程 |
| Interaction Capability | 交互能力 | 客户列表、订单表单、统计看板 |
| Integration Capability | 外部集成 | 微信通知、物流查询、设备数据接入 |

还需要一个横切类别：Governance Capability，描述权限、审计、事务、幂等、数据范围等保障能力。

这里有个重要的细节：

**注册中心不应该复制 BDM 的业务定义。**

例如，Customer 的字段定义已经存在于 BDM，那么 Capability Registry 只需要登记：

- 这个对象可以被发现；
- 它有哪些可用查询能力；
- 它的语义定义在哪里；
- 它依赖哪些关系、规则和权限；
- 它当前发布的版本是什么。

业务定义仍然以 BDM 为事实来源，注册中心保存索引、能力描述和引用。

这可以避免出现两个不同地方分别维护 Customer 字段定义的问题。

## 三、能力描述必须有正式契约

我建议每个 Capability 都有一个统一的元数据外壳，再根据类型提供不同的正式 Schema。

核心字段如下：

| 字段 | 用途 |
|---|---|
| `id` | 全局唯一能力标识 |
| `type` | 能力类别 |
| `name` | 稳定名称 |
| `description` | 人和 AI 都能理解的业务描述 |
| `domain` | 所属业务领域 |
| `version` | 能力版本 |
| `status` | 草案、已发布、停用等 |
| `input_schema` | 输入参数定义 |
| `output_schema` | 输出结果定义 |
| `preconditions` | 执行前提 |
| `effects` | 可能产生的副作用 |
| `guarantees` | 执行保证 |
| `permissions` | 权限要求 |
| `dependencies` | 依赖的业务定义和其他能力 |
| `examples` | 正例、反例和调用示例 |
| `source_ref` | 对应的 BDM 定义 |
| `owner` | 维护责任人 |

特别强调三个字段：

**1. Preconditions**

例如，`order.approve` 需要订单已经提交，审批人具备审批权限，订单仍处于允许审批的状态。

**2. Effects**

例如，审批订单可能改变订单状态、产生审批记录、发布订单已批准事件。

**3. Guarantees**

例如，审批操作幂等、状态转换受约束、审计记录不可缺失。

这样 AI 发现的不是一个“名字叫审批订单的函数”，而是一个完整的业务能力契约。

### 示例：订单审批能力

下面是一个简化的能力定义示例：

```json
{
  "id": "capability.sales.order.approve",
  "type": "operation",
  "name": "sales.order.approve",
  "version": "1.2.0",
  "status": "published",
  "domain": "sales",
  "description": "批准已提交的销售订单",
  "source_ref": {
    "entity": "sales.Order",
    "operation": "sales.Order.approve",
    "state_machine": "sales.Order.lifecycle"
  },
  "input_schema": {
    "type": "object",
    "properties": {
      "order_id": {
        "type": "string"
      },
      "comment": {
        "type": "string"
      }
    },
    "required": ["order_id"]
  },
  "preconditions": [
    "order.status == submitted",
    "actor.has_permission(order.approve)"
  ],
  "effects": [
    "order.status -> approved",
    "create_approval_record",
    "publish(order.approved)"
  ],
  "guarantees": [
    "idempotent",
    "transactional_state_change",
    "auditable"
  ],
  "dependencies": [
    "sales.Order",
    "sales.Order.lifecycle",
    "sales.Order.approve_policy"
  ]
}
```

这里的 `preconditions`、`effects` 只是便于说明的伪表达式。正式实现时，应该引用前面 BDM 体系里的类型化 Expression、Invariant、Policy 和 Event 定义，而不是允许模型自由编写可执行表达式。

## 四、能力注册中心应该如何组织？

我不建议把它实现成一个巨大的 JSON 文件，也不建议给每种能力单独部署一个服务。

结合前面 BDM 的六层结构，我建议采用：

**统一注册接口 + 分类元数据 + 正式定义引用 + 依赖索引。**

逻辑结构可以是：

**Capability Registry**

统一查询、注册、版本、状态和依赖管理

- **Data Catalog**
  对象、字段、关系
- **Semantic Catalog**
  业务术语、规则、指标
- **Operation Catalog**
  业务操作及契约
- **Process Catalog**
  流程、任务、触发器
- **Interaction Catalog**
  页面、视图、组件
- **Integration Catalog**
  外部系统和连接器
- **Governance Catalog**
  权限、审计、事务
- **Dependency Index**
  引用、依赖和影响关系

**BDM 正式定义与运行时能力**

这是一种逻辑架构，不意味着要部署八个独立服务。

初期完全可以使用 PostgreSQL 实现：

- 定义表保存能力元数据。
- BDM 表保存业务定义。
- 关系表保存依赖和引用。
- JSONB 保存不同类型的扩展契约。
- PostgreSQL 全文检索支持名称和描述检索。
- 向量索引作为语义候选检索的补充。

这样不需要一开始引入复杂的微服务、图数据库和独立搜索集群。

### 建议的注册数据表

| 表 | 主要职责 |
|---|---|
| `capability` | 能力基本信息 |
| `capability_version` | 能力版本和发布状态 |
| `capability_schema` | 输入、输出和契约 Schema |
| `capability_dependency` | 能力依赖 |
| `capability_binding` | 能力与 BDM 定义绑定 |
| `capability_example` | 正例、反例、使用示例 |
| `capability_tag` | 领域标签、语义分类 |
| `capability_change_log` | 注册信息变化记录 |

其中 `capability_binding` 特别重要。

例如，能力 `sales.order.approve` 绑定：

- Entity：`sales.Order`
- Operation：`sales.Order.approve`
- StateMachine：`sales.Order.lifecycle`
- Policy：`sales.Order.approve_policy`
- Event：`sales.Order.approved`

如果订单状态机更新了，系统就能发现审批能力可能需要重新验证。

---

## 五、最重要的机制：按需发现，而不是一次性列出所有能力

这是整个设计的核心。

假设企业系统有：

- 300 个业务对象；
- 5000 个字段；
- 200 个业务操作；
- 80 个流程；
- 300 个页面和视图；
- 数百条规则。

直接将这些定义全部塞进模型上下文，既浪费 Token，也会增加相似能力混淆的概率。

更好的方式是逐步发现。

我建议设计五级发现机制。

### 第一级：领域发现

先判断用户需求属于哪个业务领域。

例如：

> 帮我找出本月逾期的客户。

初步识别为销售或应收账款领域。

这里可以同时返回多个候选领域，而不是强行选一个。

### 第二级：业务对象发现

在候选领域中寻找相关对象：

- Customer
- SalesOrder
- Contract
- Receivable
- FollowUpRecord

这一层只返回简短描述、标识和相关性，不加载全部字段。

### 第三级：语义定义发现

根据需求中的业务词汇，进一步寻找：

- 逾期的正式定义；
- 最后跟进时间；
- 有效跟进记录；
- 当前部门范围；
- 客户负责人；
- 客户与合同、应收款的关系。

这里要特别重视语义检索。

“逾期客户”不一定对应一个叫 `overdue` 的字段。它可能是根据应收账款、合同期限、付款状态计算出来的业务概念。

### 第四级：操作和交互能力发现

根据 Intent 判断用户需要什么：

- 仅查询：查找 Query 能力。
- 修改业务定义：查找 BDM Change 能力。
- 执行业务动作：查找 Operation。
- 展示结果：查找 View、Page、Component。
- 自动化：查找 Workflow、Trigger、Schedule。

### 第五级：依赖闭包加载

最后，加载被选中能力的必要依赖。

例如，要生成一个订单审批页面，不能只加载 `order.approve`：

还需要：

- Order Entity；
- Order 字段；
- Order 状态机；
- 审批权限策略；
- 审批操作契约；
- 审批事件；
- 审批表单需要的 UI 组件。

但也不需要加载整个销售系统的所有定义。

这就是依赖闭包（Dependency Closure）。

### 发现过程示意

```text
用户需求
  │
  ▼
Intent Graph
  │
  ▼
领域候选
  │
  ├── 销售
  └── 财务
       │
       ▼
对象候选
  │
  ├── Customer
  ├── Receivable
  └── FollowUpRecord
       │
       ▼
业务语义匹配
  │
  ├── overdue_definition
  ├── last_valid_follow_up
  └── department_scope
       │
       ▼
能力匹配
  │
  ├── customer.search
  ├── receivable.calculate_overdue
  └── customer.list_view
       │
       ▼
依赖闭包
       │
       ▼
Context Package
```

这里还有一个重要设计：每一级发现都应该允许返回多个候选，保留候选的理由、证据和不确定性。只有达到必要的绑定条件，才能进入后续编译。

---

## 六、能力发现 API 应该长什么样？

我建议不要只提供一个模糊的 `search_capability(keyword)`。

至少需要以下几类 API：

| API | 用途 |
|---|---|
| `discover_domains` | 发现业务领域 |
| `discover_entities` | 发现业务对象 |
| `discover_semantics` | 发现业务术语和规则 |
| `discover_fields` | 发现字段 |
| `discover_relationships` | 发现对象关系 |
| `discover_operations` | 发现业务操作 |
| `discover_workflows` | 发现流程 |
| `discover_views` | 发现页面和视图 |
| `get_capability` | 获取指定能力完整契约 |
| `resolve_references` | 解析 BDM 引用 |
| `get_dependencies` | 获取依赖闭包 |
| `analyze_impact` | 分析定义变更影响 |

另外，应该提供一个统一入口：

`discover_capabilities(intent, constraints)`

它可以把多项发现组合起来，但内部仍然调用有明确边界的查询接口。

### 示例：查询客户能力

```json
{
  "query": {
    "intent": "查询需要优先跟进的逾期客户",
    "domain_candidates": ["sales", "finance"],
    "object_candidates": ["Customer"],
    "capability_types": [
      "semantic",
      "query",
      "view"
    ]
  },
  "constraints": {
    "published_only": true,
    "include_deprecated": false,
    "max_candidates": 10
  },
  "context": {
    "tenant": null,
    "organization_scope": "current_department",
    "active_department": "dept_001",
    "actor": "user_001"
  }
}
```

这个例子里的组织信息仅用于说明上下文传递，实际 ID 应由可信身份与组织服务提供，不能让模型自己填写或伪造。

还有一点：`tenant` 不需要成为这套平台的业务建模概念；这里的示例也不要求引入多租户体系。对于你确定的部署方式，企业实例和数据库隔离仍然可以作为部署层的边界。

### 发现结果不应该只返回名称

我建议返回：

- 候选 ID；
- 类型；
- 业务描述；
- 匹配原因；
- 证据来源；
- 当前版本；
- 状态；
- 依赖摘要；
- 是否需要进一步读取；
- 语义绑定置信度。

模型先看摘要，选中候选后再读取详细定义。

这比一次性返回大量 Schema 更有效。

---

## 七、Context Builder：真正控制 AI 上下文的组件

Capability Registry 负责保存和发现能力，Context Builder 则负责决定：

**当前这一轮 AI 任务究竟应该看到哪些信息？**

我建议 Context Builder 成为 AI 子系统中的正式组件，而不是 Agent 自己随意检索资料。

它接收：

- 当前 Intent；
- 当前对话目标；
- 用户身份与激活部门；
- 当前 BDM 版本；
- 已经确认的语义；
- 当前任务的 Token 预算；
- 任务类型和风险等级。

然后生成一个有边界的 Context Package。

### Context Package 分成六个部分

| 部分 | 内容 | 目的 |
|---|---|---|
| System Contract | 平台规则和安全约束 | 明确 AI 能做什么 |
| Task Context | 当前任务和目标 | 让模型知道正在完成什么 |
| Confirmed Facts | 已确认的业务事实 | 避免反复猜测 |
| Candidate Definitions | 相关 BDM 候选定义 | 支持语义绑定 |
| Capability Contracts | 可用能力及调用契约 | 支持规划 |
| Constraints & Questions | 限制、未知和冲突 | 防止越界和误判 |

其中，System Contract 不应该随意压缩或被用户需求覆盖；业务定义则应根据当前任务动态加载。

### 一个重要的改进：区分三种上下文

我建议把上下文拆成三个逻辑区：

**A. 稳定上下文**

平台宪法、能力调用规则、表达式限制、变更流程等。变化很少，可以复用和缓存。

**B. 业务上下文**

当前企业的对象、关系、规则、权限、流程、页面等。根据任务动态加载，并绑定 BDM 版本。

**C. 会话上下文**

用户当前的目标、已经回答的问题、暂时假设、最近的变更计划等。随对话推进而变化。

不要把用户的所有历史聊天都放入会话上下文。应该将已经确认且有长期价值的内容提取成结构化业务事实。

## 八、检索不能只靠向量相似度

这是我认为注册中心设计中最容易踩坑的地方。

假设用户问：

> 查询逾期客户。

向量搜索可能找到：

- 客户回款逾期；
- 客户跟进逾期；
- 客户合同到期；
- 客户服务响应超时；
- 客户订单交付逾期。

这些结果在语言上很相似，但业务含义完全不同。

因此，我建议采用四阶段检索：

**1. 结构化过滤**

先按能力类型、领域、状态、版本、权限范围过滤。

**2. 关键词与语义检索**

通过名称、描述、业务术语、同义词和向量相似度找到候选。

**3. 关系与依赖验证**

检查对象关系、定义引用、依赖是否成立。

**4. 语义重排与人工澄清**

根据 Intent、业务定义和证据判断是否匹配，必要时向用户询问。

可以用如下检索评分作为初始设计：

\[
Score =
w_1 S_{\text{semantic}}+
w_2 S_{\text{domain}}+
w_3 S_{\text{type}}+
w_4 S_{\text{relation}}+
w_5 S_{\text{evidence}}
\]

但这里有一个关键限制：

**权限、发布状态、版本兼容性和硬性约束不能通过加权评分来补偿。**

例如，一个能力语义相似度达到 99%，但已经停用，就不能因为总分高而被选中。

因此应当先做硬过滤，再进行相关性排序。

### 业务术语库值得单独建设

我建议每个重要业务概念都能保存：

- 标准名称；
- 业务定义；
- 同义词；
- 常见口语表达；
- 反例；
- 所属领域；
- 对应 BDM 定义；
- 适用范围。

例如：

| 标准术语 | 可能的口语表达 | 对应语义 |
|---|---|---|
| 有效跟进 | 联系过、回访过、拜访过 | FollowUpRecord 的有效记录 |
| 应收逾期 | 欠款超期、到期没付 | Receivable 的逾期规则 |
| 部门范围 | 我们部门、本组、本部门客户 | 组织范围策略 |
| 未处理任务 | 待办、没完成的事 | Task 的待处理状态 |

这里不能把所有同义词都自动视为等价。比如“联系过”不一定等于“有效跟进”，应该保留业务定义的差别。

## 九、上下文依赖加载：不要无限扩展

依赖闭包有一个潜在问题：依赖可能非常多。

例如：

一个客户列表引用客户对象，客户对象引用联系人、部门、用户、合同、应收款、订单、跟进记录，而这些对象又有自己的关系和规则。

如果无条件展开所有依赖，最终仍然会把整个系统加载进上下文。

所以需要一个明确的依赖加载策略。

我建议将依赖分为四类：

| 依赖类型 | 是否默认加载 | 说明 |
|---|---|---|
| Required | 必须 | 缺失就不能正确理解或编译 |
| Semantic | 通常加载 | 理解业务含义所需 |
| Optional | 按需加载 | 非当前任务必需 |
| Related | 只展示摘要 | 相关但不直接参与任务 |

例如：

生成客户查询页面时：

- Customer 的字段定义：Required。
- 客户负责人和部门关系：Required。
- 逾期定义：Semantic。
- 客户相关的所有订单字段：Optional。
- 供应商和采购模块：Related，通常不加载。

### 引入加载预算

Context Builder 应该有明确预算，而不是不断向模型追加资料。

建议分为：

- 必须上下文：不可随意裁剪。
- 关键业务定义：优先加载。
- 候选能力：只保留最相关的一小组。
- 示例：只加载最有代表性的正例和反例。
- 扩展上下文：需要时再按需读取。

我不建议现在就规定固定 Token 数量。不同模型、不同任务的上下文能力不同。应该使用预算策略，根据任务复杂度和模型上下文窗口动态计算。

更重要的是：**上下文预算不足时，应该暂停、分阶段处理或明确报告信息缺失，而不是静默删除关键约束。**

## 十、缓存、版本和一致性：这是企业平台不能忽略的部分

能力注册中心不能只考虑检索速度。

假设 AI 在早上读取了订单审批能力，下午管理员修改了审批规则。AI 仍然使用早上的旧定义生成 Change Set，就可能造成错误。

因此，我建议每个 Context Package 都有一个快照标识。

例如：

```text
context_package_id
created_at
intent_id
bdm_release_id
capability_registry_revision
definition_versions[]
permission_context_revision
dependency_manifest_hash
```

这里至少要处理五种缓存：

| 缓存 | 内容 | 失效条件 |
|---|---|---|
| Registry Cache | 能力目录摘要 | 注册信息更新 |
| Definition Cache | BDM 定义 | 对应定义发布新版本 |
| Dependency Cache | 依赖闭包 | 依赖关系改变 |
| Semantic Cache | 术语和向量索引 | 语义内容改变 |
| Context Cache | 完整上下文包 | 依赖版本或权限上下文改变 |

还要区分：

- 缓存的是业务定义；
- 缓存的是检索结果；
- 缓存的是权限判断；
- 缓存的是用户数据。

这几种缓存的安全要求不同。

尤其是权限判断，不能只根据之前的 AI 会话缓存结果来决定是否允许执行。真正执行操作时，必须重新验证当前用户身份、激活部门、数据范围和权限。

我建议采用：

**生成方案时锁定定义版本，真正执行时重新验证权限和业务前置条件。**

如果定义版本已经变化，就要检查 Change Set 是否仍然兼容，而不是直接沿用旧计划。

## 十一、权限过滤必须发生在检索过程中

还有一个容易忽略的问题：

如果 AI 能够检索到用户无权查看的业务对象、字段和操作定义，那么即使最后执行时权限校验失败，也可能已经泄露了业务结构和敏感信息。

所以能力发现本身也需要权限约束。

建议将访问分成四种：

1. **Discover**：是否可以知道某项能力存在。
2. **Read Definition**：是否可以查看完整业务定义。
3. **Plan**：是否可以基于该能力生成变更或执行计划。
4. **Execute**：是否可以实际调用。

例如，普通销售人员可能知道系统存在客户审批能力，但不能查看完整审批策略，也不能执行审批操作。

还应支持字段级权限和记录级权限。

这和传统菜单权限不一样。菜单隐藏并不能保护 AI 检索接口。

在授权模型上，可以参考 Google 的 [Zanzibar 授权系统](https://www.usenix.org/conference/atc19/presentation/pang) 对用户、对象和关系进行统一授权判断的思路，但不需要第一版就实现它那样的全球规模架构。

结合你的组织模型，至少要把以下内容作为权限决策输入：

- 当前用户；
- 当前激活部门；
- 用户角色；
- 用户所属部门；
- 部门负责人关系；
- 被访问对象；
- 目标操作；
- 字段和记录范围；
- 委托或系统执行身份。

还要注意：能力目录中可以保存权限策略引用，但不能把具体的用户授权结果写死在能力定义中。

MCP 的工具发现也有类似设计：工具列表可以根据请求携带的授权范围而不同；工具调用还应具备用户可见性和拒绝机制。[2](https://modelcontextprotocol.io/specification/2026-07-28/server/tools)[3](https://modelcontextprotocol.io/specification/2026-07-28)

---

## 十二、如何借鉴 MCP，而不是把平台做成 MCP 的附属品？

我认为 MCP 值得参考，但要明确它的定位。

MCP 是模型应用与外部工具、资源之间的标准连接协议，不是企业业务模型，也不是企业权限和事务体系。

它有三个值得借鉴的地方：

| MCP 机制 | 对平台的启发 |
|---|---|
| Tools | 将可执行能力描述成带输入 Schema 的工具 |
| Resources | 将业务定义、文档和上下文作为可读取资源 |
| Discovery | 动态发现能力，而不是预先写死所有工具 |

MCP 的工具发现机制支持列表动态变化、输入 Schema 描述和按授权范围返回可用工具；其架构也区分了工具、资源和提示模板。[4](https://modelcontextprotocol.io/docs/2026-07-28/learn/architecture)[2](https://modelcontextprotocol.io/specification/2026-07-28/server/tools)

我建议：

- 内部使用 Capability Registry 作为权威注册中心。
- 对 AI 内部提供统一的能力发现 API。
- 对外部 AI 工具客户端，可以通过 MCP Adapter 暴露经过授权的工具和资源。
- MCP Adapter 不直接访问数据库，也不绕过业务执行内核。

这样，未来可以支持 ChatGPT、其他模型、企业内部 Agent 或微信助手，而不需要让它们理解整套 BDM 内部结构。

## 十三、建议的完整架构

综合起来，我认为 AI 子系统可以形成下面这套结构：

**AI 交互入口**

PC 设计器 / 手机 / 微信 / 语音 / 外部 Agent

**Intent Engine**

需求理解、目标分解、歧义识别

**Context Builder**

上下文预算、依赖加载、版本快照、权限过滤

- **Capability Registry**
  能力发现、元数据、契约
- **BDM Repository**
  业务定义、版本、依赖

**AI Planning & Compilation**

语义绑定、变更规划、Change Set、验证

**统一业务运行时**

权限、事务、领域操作、流程、审计

这套架构中有三个重要边界：

- Registry 不负责执行业务。
- Context Builder 不负责决定业务规则是否合法。
- AI 不拥有最终权限，也不直接修改数据库。

每个组件的职责都比较清楚。

## 十四、实际开发应该分几期？

我不建议一开始就做完整的智能检索、向量索引、图依赖分析和多 Agent 系统。可以分四期实施。

1. **第一期：结构化能力注册中心**

   [建议优先实现]

   - 统一 Capability 元数据。
   - 注册 BDM 对象、字段、关系和操作。
   - 建立依赖关系。
   - 提供基本 Discover / Get API。
   - 支持版本和发布状态。

   暂时使用 PostgreSQL + JSONB + 关系表，不引入独立图数据库。
2. **第二期：Context Builder**

   - 根据 Intent 检索候选能力。
   - 加载依赖闭包。
   - 生成 Context Package。
   - 绑定 BDM 版本快照。
   - 做 Token 预算和缓存。

   这一期完成后，AI 就可以在有限上下文中完成相对可靠的业务建模。
3. **第三期：语义检索增强**

   - 业务术语库。
   - 同义词和口语表达。
   - PostgreSQL 全文检索。
   - 向量候选检索。
   - 混合排序和语义重排。
   - 检索质量评估。

   等实际业务定义积累到一定规模，再考虑更专业的向量检索基础设施。
4. **第四期：外部能力生态**

   - MCP Adapter。
   - 专业开发人员注册扩展能力。
   - 外部系统能力注册。
   - 能力版本兼容检查。
   - 能力调用审计和运行监控。

## 十五、这一阶段需要确定的设计决策

我认为可以先把下面这些原则作为架构基线：

| 设计问题 | 建议决策 |
|---|---|
| 能力定义存在哪里？ | 独立注册元数据，业务事实仍在 BDM |
| 是否所有能力都做成工具？ | 不做，区分业务能力、执行接口和技术原语 |
| 是否引入图数据库？ | 第一版不需要，关系表即可 |
| 是否需要向量数据库？ | 不是第一版必需，先结构化检索 |
| 是否把所有能力提供给 AI？ | 不，按 Intent 动态发现 |
| 是否缓存完整上下文？ | 可以，但必须绑定版本和依赖摘要 |
| 是否让 AI 直接调用数据库？ | 不允许，必须经过业务执行接口 |
| 权限在哪里判断？ | 检索、定义读取、规划和执行分别检查 |
| 外部 AI 如何接入？ | 通过适配器，内部保持统一能力契约 |

还有一个我认为应该补充的设计：**能力注册必须有生命周期。**

能力不仅有定义版本，还应有：

- Draft：尚未发布。
- Published：正式可用。
- Deprecated：不建议新任务使用。
- Disabled：暂时禁止使用。
- Retired：已经退出系统。

旧版本不能因为新版本发布就立即消失，因为历史业务流程和已启动实例可能仍然引用旧版本。

---

## 十六、我认为接下来最值得研究的方向

现在我们已经有了三个层次：

1. BDM：描述企业业务是什么。
2. BIM：描述用户想达到什么目标。
3. Capability Registry：描述平台拥有哪些可用业务能力。

但这三个东西还缺少一个关键环节：

**AI 如何将一个复杂业务目标，规划成一组正确、有顺序、有依赖、有事务边界的业务操作？**

例如用户说：

> 新建一个采购申请，金额超过 10 万需要部门经理审批，审批通过后自动生成采购订单并通知供应商。

AI 必须识别：

- 创建采购申请；
- 金额判断；
- 选择审批人；
- 创建审批任务；
- 等待审批结果；
- 生成采购订单；
- 通知供应商；
- 处理审批失败、订单创建失败和通知失败；
- 保证重复触发不重复生成订单。

这已经不是简单的能力检索了，而是一个 **Business Execution Planning（业务执行规划）** 问题。

我建议下一阶段研究：

---

## 下一阶段：AI 业务执行规划与可靠编排体系（第三部分）

重点研究：

1. 如何将 Intent Graph 转换为业务执行计划。
2. 如何选择和组合多个 Capability。
3. 如何自动推导操作之间的依赖关系。
4. 如何确定事务边界、幂等和补偿策略。
5. 如何区分同步操作、异步任务、事件和长期流程。
6. 如何生成 Workflow，而不是让 AI 直接编写任意流程代码。
7. 如何通过仿真发现流程死锁、重复执行和部分失败。
8. 如何让 AI 在运行时处理异常，但不能越权修改业务规则。

这部分会直接决定你的平台究竟只是一个“AI 帮助搭建表单和页面的低代码工具”，还是一个真正能够理解业务、组合业务能力、构建和运行企业应用的系统。

我的判断是：**后者才是这套平台最有长期价值的方向。**

参考资料：

- [MCP 架构与能力发现](https://modelcontextprotocol.io/docs/2026-07-28/learn/architecture)：动态发现、资源和工具的分层。
- [MCP Tools 规范](https://modelcontextprotocol.io/specification/2026-07-28/server/tools)：工具描述、参数 Schema、授权和人工确认。
- [JSON Schema 方言与词汇机制](https://json-schema.org/understanding-json-schema/reference/schema?highlight=dynamicref)：正式 Schema 的版本与扩展设计。
- [Google Zanzibar 论文](https://www.usenix.org/conference/atc19/presentation/pang)：关系型授权模型的架构参考。
