> **状态：SUPERSEDED（已作废，仅作历史存档）。** 本文件是第一轮 Phase D 开发（M1–M3，已回滚）之前的规划稿，**不得作为实施依据**。现行权威文档：[docs/phase-d-rebuild/README.md](phase-d-rebuild/README.md)（D0 重建文档，D-ADR-001～007）与 [docs/chatgpt-audit-phase-d/README.md](chatgpt-audit-phase-d/README.md)（审核与整改记录，PCR-001～004 已实施）。

# 《LowCodePlatform Phase D 详细开发任务计划》

> **原状态说明（保留）：** 规划稿（未实施，不进入当前范围）。
> 本文仅作为 Phase D 启动前的设计与任务拆分输入；实施必须等待 B/C 阶段审查整改（Wave 1–4）终审通过后，再从 D0 协议冻结开始。

**阶段名称：Business Module Studio（企业业务模块建模与设计器）**

(开发规划版) (允许提前设计) (实施依赖 B/C 收口)

## 一、Phase D 的目标与定位

Phase D 不是简单地开发一个拖拽表单设计器，而是要建立平台最核心的业务模块生产能力：

> 让普通业务人员通过可视化设计，定义企业业务对象、数据结构、业务关系、列表、表单、详情、计算字段和业务操作，最终生成能够在 PC 和手机上运行的业务模块。

例如，用户通过设计器创建一个「销售订单」模块，能够完成：

1. 定义销售订单、订单明细的数据结构。
2. 定义客户、产品等业务对象的关联关系。
3. 设计订单列表、搜索条件和数据展示。
4. 设计订单编辑表单和详情页面。
5. 定义数量、单价、金额、合计等计算字段。
6. 配置提交、审核、取消等业务操作。
7. 配置数据权限和字段权限。
8. 发布模块。
9. 用户在 PC 和手机浏览器中使用该模块。
10. 后续通过 Workflow 实现审核、审批和跨部门协作。

这里有一个非常重要的边界：

**Phase D 的核心产物是业务模块定义（Business Module Definition），而不是直接生成一套独立的业务代码。**

模块定义经过校验、发布后，由既有 Runtime 根据定义执行。

这意味着：

- BDM 负责业务对象和数据模型。
- BQM 负责查询和数据读取。
- A3 授权体系负责数据与字段访问控制。
- Operation 是唯一业务写入入口。
- BEP 负责受约束的业务计算与执行图。
- Workflow 负责跨时间、人员和系统的业务流程。
- C 层 UI Runtime 负责 UI 定义的渲染和交互执行。
- Phase D 负责把这些能力组织成业务人员可以使用的设计器。

不能因为设计器需要方便，就在 D 层重新实现一套数据访问、权限或业务执行体系。

---

## 二、Phase D 总体架构

## Business Module Studio

业务模块设计与管理工作台

**业务建模器**

实体、字段、关系、计算字段

**模块设计器**

单表、主从表、模块结构

**交互式 UI 设计器**

列表、表单、详情、布局、动作

**模块发布管理**

校验、版本、发布、回滚

**Business Module Definition**

统一、版本化、可校验、可发布的模块定义

**Definition Compiler / Validator**

静态检查、依赖检查、权限检查、兼容性检查、发布产物生成

**BDM**

数据模型

**BQM**

查询运行时

**Operation**

业务写入

**BEP**

业务执行

**Workflow**

业务流程

**C UI Runtime**

页面渲染

### 2.1 必须坚持的架构原则

| 原则       | 具体要求                             |
| -------- | -------------------------------- |
| 协议优先     | 先定义 Module Definition 等协议，再实现设计器 |
| 单一事实来源   | 模块定义是业务模块的权威描述                   |
| 不跨层执行    | Designer 不直接操作数据库或调用内部实现         |
| 写入统一入口   | 所有业务写操作通过 Operation              |
| 权限服务端执行  | 前端隐藏按钮不能代替服务端授权                  |
| 发布不可变    | 已发布版本不可直接修改                      |
| 定义与运行时分离 | 设计器不能依赖 Runtime 内部实现             |
| PC/移动端一致 | 一份业务定义，多端渲染                      |
| 可扩展      | 新字段类型、新组件、新动作可以按协议扩展             |
| AI 可参与   | AI 生成定义草稿，校验器决定能否接受              |

---

# 三、Phase D 阶段划分

我建议分为六个阶段：

1. **D0：业务模块元模型与协议冻结**

   (架构基础)

   确定 Business Module Definition 的结构、边界、版本、依赖和验证规范。
2. **D1：模块定义管理与编译校验体系**

   (定义基础设施)

   实现定义存储、校验、依赖解析、版本管理和发布产物。
3. **D2：业务模块 Runtime 集成**

   (运行时基础)

   将模块定义接入 BDM、BQM、Authorization、Operation 和 C UI Runtime。
4. **D3：业务建模器与模块设计器**

   (核心设计能力)

   实现实体、字段、关系、单表模块、主从模块、计算字段的可视化设计。
5. **D4：交互式 UI 设计器与业务动作配置**

   (用户体验)

   实现列表、表单、详情、布局、搜索、动作和交互设计。
6. **D5：端到端业务模块验证**

   (阶段验收)

   通过真实销售订单或采购申请场景验证完整设计、发布和运行流程。

---

# 四、D0：业务模块元模型与协议冻结

(最高优先级)

这是整个 Phase D 最重要的阶段。

如果这里设计不清楚，后续各 Agent 就会各自创造字段定义、页面定义、模块定义和操作定义，最后必然发生协议冲突。

D0 不应以开发页面为目标，而应该以协议定稿为目标。

## D0-01：Business Module Definition 总体结构

需要确定一个统一的模块定义根对象。

建议至少包含：

```plaintext
BusinessModuleDefinition
├── identity
│   ├── moduleId
│   ├── moduleCode
│   ├── name
│   ├── description
│   └── category
│
├── metadata
│   ├── schemaVersion
│   ├── definitionVersion
│   ├── createdAt
│   └── dependencies
│
├── dataModel
│   ├── entities
│   ├── fields
│   ├── relations
│   └── computedFields
│
├── moduleStructure
│   ├── primaryEntity
│   ├── detailEntities
│   └── relatedEntities
│
├── views
│   ├── listViews
│   ├── formViews
│   └── detailViews
│
├── interactions
│   ├── actions
│   ├── triggers
│   └── navigation
│
├── permissions
│   ├── moduleAccess
│   ├── entityAccess
│   └── fieldAccess
│
└── lifecycle
    ├── draft
    ├── validation
    └── publication
```

注意：以上是逻辑结构，不代表最终 JSON Schema。具体字段必须由 D0 的协议设计任务确定。

## D0-02：字段类型体系

需要统一字段类型注册机制。

第一批基础类型建议：

| 类型             | 说明       |
| -------------- | -------- |
| Text           | 单行文本     |
| LongText       | 多行文本     |
| Integer        | 整数       |
| Decimal        | 精确小数     |
| Boolean        | 布尔值      |
| Date           | 日期       |
| DateTime       | 日期时间     |
| Time           | 时间       |
| Enum           | 枚举       |
| Reference      | 单记录关联    |
| MultiReference | 多记录关联    |
| Attachment     | 附件       |
| Image          | 图片       |
| Json           | 受约束 JSON |
| Computed       | 计算字段     |

这里要特别注意：

**Computed 不应简单地作为普通数据库字段类型。**

计算字段至少要区分：

- 只在查询时计算；
- 业务执行时计算；
- 需要持久化的派生字段。

要定义计算表达式、依赖关系、类型推导、空值规则、精度和错误处理。

用户之前明确要求支持自定义组件和新字段类型，因此还要设计字段类型扩展 ABI：

```plaintext
FieldTypeProvider
├── TypeIdentity
├── ValueSchema
├── Validation
├── Serialization
├── Deserialization
├── DefaultValue
├── EditorComponent
├── DisplayComponent
└── CapabilityDeclaration
```

不能允许插件通过任意 JavaScript 执行后端业务逻辑。

## D0-03：实体关系模型

需要支持：

- 一对一；
- 一对多；
- 多对一；
- 多对多；
- 主从表；
- 关联引用；
- 可选关联；
- 级联规则。

需要明确关系是业务语义，还是数据库物理外键。

不能简单地把 UI 中的主从表关系等同于数据库外键关系。

例如：

销售订单与订单明细：

```plaintext
SalesOrder
├── OrderNo
├── CustomerId
├── OrderDate
├── TotalAmount
└── Items[]
    ├── ProductId
    ├── Quantity
    ├── UnitPrice
    └── Amount
```

需要定义：

- 主记录和明细记录的创建顺序；
- 保存事务边界；
- 删除主记录时明细如何处理；
- 明细新增、修改、删除如何生成 Operation；
- 明细权限如何继承或单独定义；
- 并发修改和版本控制。

## D0-04：计算字段协议

建议将计算字段分成三个层次：

| 层次                | 用途          | 执行位置                |
| ----------------- | ----------- | ------------------- |
| Display Computed  | 页面展示计算      | UI Runtime 或查询投影    |
| Query Computed    | 查询、过滤、排序    | BQM 支持的受约束表达式       |
| Business Computed | 业务计算、金额、状态等 | BEP/Operation 受约束执行 |

需要定义：

- 支持函数；
- 运算符；
- 数据类型；
- 空值处理；
- 精度；
- 依赖字段；
- 循环依赖检测；
- 执行权限；
- 执行上下文；
- 错误码；
- 版本兼容性。

第一版函数库建议包括：

`IF`、`COALESCE`、`ROUND`、`ABS`、`MIN`、`MAX`、`SUM`、`COUNT`、`CONCAT`、`DATE`、`DATE_DIFF` 等。

所有函数都必须有确定的类型和执行语义，禁止把任意表达式直接解释成 SQL 或 JavaScript。

## D0-05：模块发布与版本协议

必须明确：

- Draft；
- Validated；
- Published；
- Deprecated；
- Archived。

需要回答：

1. Draft 能否修改？
2. Published 是否不可变？
3. 如何创建下一版本？
4. 如何处理运行中的实例？
5. 如何处理已发布版本依赖的字段类型和组件？
6. 如何回滚？
7. 数据库结构变更如何迁移？
8. 如何保证旧版本运行时可用？

我的建议：

发布版本是不可变的快照。

修改已发布模块必须产生新版本。运行中的业务记录和 Workflow 应当明确绑定所使用的模块版本或兼容策略，不能因修改设计器而意外改变历史业务行为。

## D0 交付物

| 编号    | 交付物                                    |
| ----- | -------------------------------------- |
| D0-01 | Business Module Definition JSON Schema |
| D0-02 | Field Type Registry Protocol           |
| D0-03 | Entity Relation Protocol               |
| D0-04 | Computed Field Expression Protocol     |
| D0-05 | Module Version & Publication Protocol  |
| D0-06 | Module Dependency Protocol             |
| D0-07 | Definition Validation Error Catalog    |
| D0-08 | 契约兼容性测试集                               |
| D0-09 | 架构决策记录 ADR                             |

**D0 验收标准：**

- 不同 Agent 能独立读取协议并实现各自模块。
- 同一个模块定义在不同实现中得到相同的校验结果。
- 不存在 Designer 私有字段与 Runtime 不认识的字段。
- 任何未声明的扩展字段都能被拒绝或按明确扩展机制处理。
- 已发布定义不可被静默覆盖。

---

# 五、D1：模块定义管理与编译校验体系

D1 是建立模块定义的服务端基础设施。

设计器负责编辑，D1 负责确保设计器提交的内容真实有效。

## D1-01：模块定义仓储

实现：

- 创建草稿；
- 读取草稿；
- 修改草稿；
- 删除草稿；
- 复制模块；
- 创建新版本；
- 查询版本历史；
- 获取发布版本；
- 模块定义导入导出。

必须通过正式协议实现，不允许设计器直接访问数据库表。

## D1-02：Definition Validator

校验分层：

**Schema Validation**

JSON 结构、必填项、数据类型、格式

**Semantic Validation**

字段、实体、关系、引用、表达式合法性

**Dependency Validation**

组件、字段类型、Operation、Workflow 依赖

**Security Validation**

权限、敏感字段、动作授权、表达式安全

**Publication Readiness**

兼容性、迁移计划、发布条件

校验结果应当标准化：

```plaintext
ValidationResult
├── valid
├── errors[]
├── warnings[]
├── diagnostics[]
└── dependencyReport
```

每个错误至少应包括：

- 错误代码；
- 所在路径；
- 问题描述；
- 严重程度；
- 修复建议；
- 是否阻断发布。

## D1-03：Definition Compiler

Compiler 不只是 JSON 转换器。

它要负责：

1. 解析定义；
2. 建立实体和字段符号表；
3. 解析关系依赖；
4. 解析计算表达式；
5. 检查依赖环；
6. 验证组件与字段类型兼容；
7. 生成运行时可消费的发布产物；
8. 生成依赖清单；
9. 生成稳定的内容哈希。

建议区分：

- 原始设计定义；
- 标准化定义；
- 编译后运行时产物。

不要让 Runtime 在每次请求时重新解析整个设计器 JSON。

## D1-04：发布与版本管理

实现：

- 发布前完整校验；
- 发布快照；
- 版本号；
- 内容哈希；
- 依赖锁定；
- 发布记录；
- 回滚策略；
- 兼容性检测。

**不能直接覆盖已经发布的 Definition。**

## D1 交付物

- Module Definition Repository API；
- Definition Validator；
- Definition Compiler；
- Publication Service；
- Version Resolver；
- Dependency Resolver；
- 标准错误目录；
- 自动化契约测试；
- 发布不可变性测试。

---

# 六、D2：业务模块 Runtime 集成

D2 不是重新开发 Runtime，而是把 Business Module Definition 正确接入已有的 B/A/C 层。

## D2-01：Business Module Runtime

负责：

- 模块加载；
- 版本解析；
- 发布定义缓存；
- 模块依赖加载；
- 运行时能力检查；
- 定义与 Runtime 版本匹配；
- 模块加载错误处理。

建议模块加载结果统一：

```plaintext
ResolvedBusinessModule
├── ModuleIdentity
├── DefinitionVersion
├── DefinitionHash
├── EntityDefinitions
├── ViewDefinitions
├── ActionDefinitions
├── PermissionReferences
└── RuntimeDependencies
```

## D2-02：BDM 集成

模块实体与 BDM 实体之间必须有清晰映射。

重点任务：

- 实体创建和映射；
- 字段定义映射；
- 字段类型兼容性；
- 实体关系映射；
- 固定系统字段；
- JSONB 数据存储；
- 数据模型版本迁移；
- 数据结构变更检测。

系统字段要继承平台已经确定的约定：

- 创建人；
- 创建时间；
- 修改人；
- 修改时间；
- 负责部门 ID；
- 负责人 ID；
- 流程状态。

不能让设计器删除或随意改变这些系统字段的语义。

## D2-03：BQM 集成

设计器定义的列表和查询条件必须映射到 BQM 的正式协议。

实现：

- 默认列表查询；
- 查询字段投影；
- 搜索条件；
- 排序；
- 分页；
- 关联查询；
- 聚合查询；
- 计算字段查询；
- 字段权限投影；
- RecordScope；
- 查询诊断。

不能通过设计器定义任意 SQL。

## D2-04：Authorization 集成

模块权限至少分为：

- 模块访问权限；
- 实体访问权限；
- 记录范围权限；
- 字段读取权限；
- 字段写入权限；
- 操作权限；
- 设计权限；
- 发布权限。

设计器可以配置权限引用或受约束的策略定义，但不能成为权限判断的最终执行者。

最终授权必须由 A3 服务端执行。

## D2-05：Operation 集成

这是 D2 最重要的写入边界。

所有写操作统一映射到 Operation：

```plaintext
UI Interaction
      ↓
Business Action
      ↓
Operation Reference
      ↓
Operation Runtime
      ↓
Authorization
      ↓
Transaction
      ↓
Database
```

实现：

- 创建记录；
- 更新记录；
- 删除记录；
- 主从记录保存；
- 批量操作；
- 自定义业务动作；
- 参数绑定；
- 结果处理；
- 幂等；
- 并发控制；
- 错误映射。

禁止：

- UI 直接 POST 任意实体；
- Designer 生成任意 SQL；
- 前端绕过 Operation 调用数据库写接口；
- 在模块 Runtime 中偷偷实现另一套 CRUD 写入引擎。

## D2-06：BEP / Workflow 集成

需要支持模块动作引用 BEP、Workflow。

但第一版不必开发复杂流程设计器。

建议：

- Business Action 可以引用已有 BEP。
- Business Action 可以启动已有 Workflow。
- 模块状态可以映射 Workflow 状态。
- Workflow 事件可以影响模块状态。
- 所有引用都必须有版本和权限检查。

## D2-07：C UI Runtime 集成

模块页面定义应该转换成 C 层正式 UI Definition。

不能让 D 层自行创造一套 Vue 组件渲染机制。

D2 应确定：

- Module View 到 UI Definition 的映射；
- 字段组件映射；
- 组件 Manifest/ABI；
- Render Plan；
- Interaction；
- 数据绑定；
- 动作调用；
- 错误状态；
- 权限状态；
- 移动端布局。

## D2 交付物

- Business Module Runtime；
- BDM Adapter；
- BQM Adapter；
- Authorization Adapter；
- Operation Adapter；
- BEP/Workflow Adapter；
- UI Definition Adapter；
- 模块运行时集成测试。

---

# 七、D3：业务建模器与模块设计器

(Phase D 的核心产品功能)

D3 开始开发用户可以实际操作的设计器。

建议把 D3 拆成三个独立设计区域。

## D3-01：业务对象设计器

用于设计企业业务实体。

功能：

- 创建实体；
- 修改实体名称和编码；
- 添加字段；
- 删除字段；
- 修改字段；
- 字段排序；
- 字段分组；
- 字段类型选择；
- 默认值；
- 必填；
- 唯一性；
- 索引建议；
- 系统字段识别；
- 字段说明；
- 字段依赖关系。

建议界面：

设计器应采用：

- 左侧：实体列表；
- 中间：字段结构；
- 右侧：字段属性；
- 底部或侧边：校验结果。

字段类型通过统一 Registry 获取，不应在前端硬编码全部字段类型。

## D3-02：关系设计器

功能：

- 新建关联；
- 选择关联实体；
- 定义关系类型；
- 设置关联字段；
- 设置删除规则；
- 设置关联显示字段；
- 定义关系权限；
- 预览关系图；
- 检查循环引用。

关系图需要支持实体多、关系复杂的情况。

建议第一版使用 2D 关系图，不需要引入复杂 3D 或图形引擎。

## D3-03：模块结构设计器

这是业务模块设计器的入口。

支持两类主要模块：

**单表模块**

```plaintext
Customer
├── CustomerName
├── Contact
├── Phone
├── Address
└── Status
```

**主从表模块**

```plaintext
SalesOrder
├── OrderNo
├── CustomerId
├── OrderDate
├── TotalAmount
└── Details
    ├── ProductId
    ├── Quantity
    ├── UnitPrice
    └── Amount
```

第一版必须重点支持主从表。

它是销售订单、采购申请、采购订单、入库单、出库单等常见业务模块的基础。

需要支持：

- 一个主实体；
- 多个从实体；
- 从表字段定义；
- 主从关联；
- 明细新增；
- 明细删除；
- 明细排序；
- 主表和明细计算；
- 主从权限；
- 保存事务策略。

## D3-04：计算字段设计器

功能：

- 选择计算字段；
- 选择依赖字段；
- 表达式编辑；
- 函数提示；
- 类型检查；
- 依赖图；
- 循环依赖提示；
- 测试数据；
- 计算结果预览；
- 错误诊断。

建议采用可视化表达式构建器 + 高级表达式编辑模式。

普通用户不应该被迫编写复杂公式。

## D3-05：自定义字段类型扩展

需要建立字段类型扩展管理界面。

开发人员可以扩展：

- 新字段类型；
- 新输入控件；
- 新展示控件；
- 数据校验器；
- 序列化规则；
- 默认值生成器。

但扩展必须声明：

- ABI 版本；
- 类型 ID；
- 输入输出 Schema；
- 组件依赖；
- 安全能力；
- 兼容性。

**自定义字段类型不意味着允许自定义任意后端执行代码。**

## D3 验收标准

用户可以不写代码，完成：

1. 创建单表模块。
2. 创建主从表模块。
3. 定义字段和关联。
4. 定义计算字段。
5. 保存模块草稿。
6. 重新打开后恢复设计状态。
7. 通过服务端 Validator 校验。
8. 导出标准模块定义。

---

# 八、D4：交互式 UI 设计器与业务动作配置

D4 的目标是让设计好的业务对象成为真正好用的业务应用。

这里要特别避免一个问题：

**不要把 UI 设计器做成简单的表单字段拖拽工具。**

用户真正需要的是能够设计业务人员日常使用的应用，而不是只能创建表单。

## D4-01：列表设计器

功能：

- 列字段；
- 字段宽度；
- 排序；
- 默认排序；
- 搜索字段；
- 高级筛选；
- 条件组合；
- 分组；
- 汇总；
- 操作列；
- 批量操作；
- 分页；
- 视图切换。

移动端必须支持独立的 Cell/Card 布局。

同一份数据模型，可以有不同的 PC 列表与手机列表表现。

## D4-02：表单设计器

功能：

- 字段拖放；
- 字段分组；
- 分栏；
- Tab；
- 折叠面板；
- 只读字段；
- 条件显示；
- 字段联动；
- 默认值；
- 必填规则；
- 帮助说明；
- 自定义组件；
- PC 和移动端布局。

建议把布局定义和字段定义分离。

同一个字段可以在不同表单中有不同展示方式，但其数据类型和业务含义不能改变。

## D4-03：详情页面设计器

支持：

- 基本信息；
- 关联数据；
- 明细表；
- 状态信息；
- 操作历史；
- 审批历史；
- 附件；
- 统计信息；
- 自定义展示区域。

详情页与编辑表单不能简单地复用同一套结构。

它们有不同的使用目的和交互语义。

## D4-04：业务动作设计器

动作类型：

| 动作               | 说明           |
| ---------------- | ------------ |
| Navigate         | 页面跳转         |
| OpenForm         | 打开表单         |
| Create           | 创建记录         |
| Update           | 修改记录         |
| Delete           | 删除记录         |
| ExecuteOperation | 调用 Operation |
| ExecuteBEP       | 执行 BEP       |
| StartWorkflow    | 启动 Workflow  |
| OpenDialog       | 打开对话框        |
| Export           | 导出数据         |

需要定义：

- 动作参数；
- 参数来源；
- 执行条件；
- 权限引用；
- 执行顺序；
- 成功处理；
- 失败处理；
- 用户反馈；
- 幂等要求。

不能允许动作设计器通过自定义 JavaScript 任意调用后端接口。

## D4-05：字段联动与交互

例如：

- 选择客户后自动显示客户联系人；
- 选择产品后自动填充规格和单价；
- 数量变化后自动计算金额；
- 明细变化后更新订单合计；
- 状态变化后显示对应操作按钮。

建议将交互分成：

1. UI 本地交互；
2. 查询联动；
3. 业务计算；
4. Operation 调用；
5. Workflow 事件。

不同类型必须使用各自正式协议。

不要把所有联动都做成前端 JavaScript 脚本。

## D4-06：权限感知 UI

实现：

- 无权限时不显示动作；
- 只读字段展示；
- 字段不可编辑；
- 敏感字段脱敏；
- 记录无权限提示；
- 服务端返回权限状态后更新 UI。

但必须记住：

前端隐藏操作只是用户体验优化，不能作为安全保证。

## D4-07：预览与响应式布局

必须支持：

- PC 预览；
- 平板预览；
- 手机预览；
- 真实数据预览；
- 模拟数据预览；
- 权限模拟；
- 不同状态预览。

## D4 验收标准

设计人员能够通过 UI 设计器完成：

- 列表；
- 搜索；
- 表单；
- 详情；
- 字段联动；
- 业务动作；
- PC 布局；
- 手机布局。

生成的 UI Definition 必须通过 C 层已有 Runtime 正常运行。

---

# 九、D5：端到端业务模块验证

D5 不建议用一堆互不相关的小测试作为最终验收。

必须选择一个真实业务场景，验证整个设计器和运行时链路。

我建议使用 **销售订单** 作为第一套完整示范。

## D5-01：创建销售订单模块

数据模型：

```plaintext
Customer
├── CustomerName
├── Contact
└── Phone

Product
├── ProductName
├── Specification
└── DefaultPrice

SalesOrder
├── OrderNo
├── CustomerId
├── OrderDate
├── Status
├── TotalAmount
└── Details[]
    ├── ProductId
    ├── Quantity
    ├── UnitPrice
    └── Amount
```

## D5-02：配置业务规则

例如：

- 订单编号必须唯一；
- 客户必填；
- 至少有一条订单明细；
- 数量必须大于零；
- 单价不能为负数；
- 明细金额 = 数量 × 单价；
- 订单总金额 = 明细金额之和。

这些规则要分别放在合适的层：

- 字段约束；
- Validator；
- BEP；
- Operation；
- Authorization。

不要全部写在 UI 组件中。

## D5-03：配置业务动作

初始版本：

```plaintext
Draft
  ├── Save
  ├── Submit
  └── Delete

Submitted
  ├── Start Approval Workflow
  └── Cancel

Approved
  ├── View
  └── Export
```

其中 Submit、Cancel 等业务状态变更通过 Operation 执行。

审批通过 Workflow 执行。

## D5-04：真实运行测试

验证完整流程：

1. 设计人员创建销售订单模块。
2. 创建实体和字段。
3. 配置主从表。
4. 配置计算字段。
5. 设计列表、表单和详情。
6. 配置业务动作。
7. 校验模块。
8. 发布模块。
9. 普通业务人员打开模块。
10. 新建销售订单。
11. 修改销售订单。
12. 查询销售订单。
13. 执行提交操作。
14. 启动审批流程。
15. 检查权限。
16. 检查操作审计。
17. 在手机浏览器使用模块。

## D5-05：非功能验收

| 类别    | 验收内容             |
| ----- | ---------------- |
| 安全    | 未授权用户无法越权读写      |
| 数据一致性 | 主从保存具备事务一致性      |
| 并发    | 并发修改得到明确冲突处理     |
| 版本    | 发布版本不可被直接修改      |
| 兼容    | 旧版本模块能够按约定运行     |
| 性能    | 大量字段、复杂列表和关联查询可控 |
| 恢复    | 服务重启后模块仍可加载      |
| 移动端   | 手机浏览器完整使用        |
| 审计    | 关键业务操作可追踪        |
| 可维护   | 模块定义可导出、校验和重新导入  |

---

# 十、开发任务拆分与 Agent 分工

考虑到你已经决定采用协议优先、独立工程、不同 Agent 并行开发的模式，我建议不要把 D0-D5 简单分配给六个 Agent。

应该按**长期稳定的工程边界**分配。

这样不会出现每一个阶段都需要重新分配工程所有权的问题。

## 10.1 建议的 Agent 组织结构

(架构协调)

**Phase D Integration Agent**

负责协议审查、依赖关系、集成和最终验收

**Agent D1**

Module Contract

元模型、Schema、协议

**Agent D2**

Definition Engine

Validator、Compiler、版本

**Agent D3**

Business Runtime

BDM/BQM/Operation 集成

**Agent D4**

Data Model Designer

实体、字段、关系、计算

**Agent D5**

UI Designer

列表、表单、详情、交互

**Agent D6**

Test & QA

契约、集成、E2E、兼容

说明：

- Agent D1 是协议所有者。
- Agent D2 是定义引擎所有者。
- Agent D3 是服务端 Runtime 适配所有者。
- Agent D4 是业务建模器所有者。
- Agent D5 是 UI 设计器所有者。
- Agent D6 是独立质量验证者。

Agent D6 不应由 D2、D3 自己代替验收。

## 10.2 工程边界

| Agent | 负责工程                              | 不允许做的事情          |
| ----- | --------------------------------- | ---------------- |
| D1    | `contracts/business-module`       | 不实现 UI 或 Runtime |
| D2    | `modules/module-definition`       | 不修改 BDM/BQM 内部实现 |
| D3    | `modules/business-module-runtime` | 不自行定义协议          |
| D4    | `designer/data-model`             | 不直接访问数据库         |
| D5    | `designer/ui-designer`            | 不执行业务规则和写操作      |
| D6    | `tests/phase-d`                   | 不直接修改生产实现来让测试通过  |

如果现有仓库结构不完全符合以上目录，不要为了迁就这个计划马上移动现有工程。先做目录映射，再确定工程边界。

## 10.3 任务优先级和依赖关系

| 任务                   | 依赖            | 可否并行        |
| -------------------- | ------------- | ----------- |
| D0 协议定义              | A/B/C 已有协议    | 否，先冻结核心协议   |
| D1 Definition Engine | D0            | D0 冻结后      |
| D2 Runtime Adapter   | D0 + B/C 接口   | 可与 D1 部分并行  |
| D3 数据建模器             | D0            | 可与 D1/D2 并行 |
| D4 UI 设计器            | D0 + C UI ABI | 可与 D3 并行    |
| D5 端到端验证             | D1-D4         | 主要串行        |

这里允许并行的前提是：**Agent 只能依赖已冻结的协议，不允许自行修改上游契约来满足自己的实现。**

---

# 十一、详细任务编号清单

以下编号建议作为 GitHub Issues、Milestones 和 Agent 任务文件的统一编号。

## D0：协议冻结

| ID    | 任务                             | 优先级 |
| ----- | ------------------------------ | --- |
| D0-01 | Business Module Definition 根模型 | P0  |
| D0-02 | Entity/Field 元模型               | P0  |
| D0-03 | Entity Relation 协议             | P0  |
| D0-04 | Computed Field 表达式协议           | P0  |
| D0-05 | Module View 协议                 | P0  |
| D0-06 | Business Action 协议             | P0  |
| D0-07 | Module Version 协议              | P0  |
| D0-08 | Dependency Manifest 协议         | P0  |
| D0-09 | Extension ABI                  | P1  |
| D0-10 | Validation Diagnostic 协议       | P0  |
| D0-11 | Contract Test Suite            | P0  |
| D0-12 | D0 架构冻结审查                      | P0  |

## D1：定义管理引擎

| ID    | 任务                       | 优先级 |
| ----- | ------------------------ | --- |
| D1-01 | Definition Repository    | P0  |
| D1-02 | Draft 管理                 | P0  |
| D1-03 | JSON Schema Validator    | P0  |
| D1-04 | Semantic Validator       | P0  |
| D1-05 | Dependency Resolver      | P0  |
| D1-06 | Expression Validator     | P0  |
| D1-07 | Definition Compiler      | P0  |
| D1-08 | Publication Service      | P0  |
| D1-09 | Version Resolver         | P0  |
| D1-10 | Definition Hash          | P1  |
| D1-11 | Definition Import/Export | P1  |
| D1-12 | 发布不可变性测试                 | P0  |

## D2：Runtime 集成

| ID    | 任务                          | 优先级 |
| ----- | --------------------------- | --- |
| D2-01 | Business Module Runtime     | P0  |
| D2-02 | BDM Adapter                 | P0  |
| D2-03 | BQM Adapter                 | P0  |
| D2-04 | Authorization Adapter       | P0  |
| D2-05 | Operation Adapter           | P0  |
| D2-06 | BEP Adapter                 | P1  |
| D2-07 | Workflow Adapter            | P1  |
| D2-08 | UI Definition Adapter       | P0  |
| D2-09 | Module Runtime Cache        | P1  |
| D2-10 | Module Dependency Loader    | P0  |
| D2-11 | Runtime Compatibility Check | P0  |
| D2-12 | Runtime Integration Tests   | P0  |

## D3：业务建模器

| ID    | 任务                      | 优先级 |
| ----- | ----------------------- | --- |
| D3-01 | Designer 工作台框架          | P0  |
| D3-02 | Entity Designer         | P0  |
| D3-03 | Field Designer          | P0  |
| D3-04 | Field Type Registry UI  | P0  |
| D3-05 | Relation Designer       | P0  |
| D3-06 | 单表模块设计                  | P0  |
| D3-07 | 主从表模块设计                 | P0  |
| D3-08 | Computed Field Designer | P0  |
| D3-09 | Expression Builder      | P1  |
| D3-10 | Dependency Graph        | P1  |
| D3-11 | Module Validation Panel | P0  |
| D3-12 | Draft Save/Restore      | P0  |
| D3-13 | Module Import/Export UI | P1  |
| D3-14 | D3 设计器 E2E              | P0  |

## D4：交互式 UI 设计器

| ID    | 任务                       | 优先级 |
| ----- | ------------------------ | --- |
| D4-01 | UI Designer 工作台          | P0  |
| D4-02 | Component Palette        | P0  |
| D4-03 | List Designer            | P0  |
| D4-04 | Search Designer          | P0  |
| D4-05 | Form Designer            | P0  |
| D4-06 | Detail Designer          | P0  |
| D4-07 | Layout Designer          | P0  |
| D4-08 | Responsive Layout        | P0  |
| D4-09 | Business Action Designer | P0  |
| D4-10 | Interaction Designer     | P0  |
| D4-11 | Permission-aware UI      | P0  |
| D4-12 | PC/Mobile Preview        | P0  |
| D4-13 | Runtime Preview          | P0  |
| D4-14 | D4 E2E 测试                | P0  |

## D5：完整业务验证

| ID    | 任务           | 优先级 |
| ----- | ------------ | --- |
| D5-01 | 销售订单模块定义     | P0  |
| D5-02 | 主从数据模型       | P0  |
| D5-03 | 计算字段和规则      | P0  |
| D5-04 | 列表/表单/详情设计   | P0  |
| D5-05 | Operation 集成 | P0  |
| D5-06 | Workflow 集成  | P1  |
| D5-07 | 权限验证         | P0  |
| D5-08 | PC 端 E2E     | P0  |
| D5-09 | 移动端 E2E      | P0  |
| D5-10 | 并发和安全测试      | P0  |
| D5-11 | 发布和版本兼容测试    | P0  |
| D5-12 | Phase D 最终验收 | P0  |

---

# 十二、测试与质量门禁

我建议 Phase D 不能只依靠前端 Vitest 和后端单元测试。

至少要建立六层测试。

| 测试层              | 主要检查                          |
| ---------------- | ----------------------------- |
| Contract Test    | 各工程是否符合冻结协议                   |
| Unit Test        | Validator、Compiler、表达式等单元逻辑   |
| Component Test   | Designer 组件行为                 |
| Integration Test | BDM/BQM/Operation/Workflow 集成 |
| Security Test    | 越权、字段泄漏、非法动作                  |
| E2E Test         | 从设计到发布再到真实业务运行                |

### 必须重点测试的场景

1. 非法字段类型不能发布。
2. 不存在的实体关系不能发布。
3. 计算字段循环依赖不能发布。
4. 无效 Operation 引用不能发布。
5. 未授权人员不能修改模块。
6. 未授权人员不能发布模块。
7. 已发布模块不能被直接修改。
8. 新版本不能破坏旧版本运行。
9. 前端不能绕过 Operation 写入数据。
10. 关联查询必须服从 BQM 和 A3 权限。
11. 隐藏字段不能通过 API 返回。
12. 手机端布局必须能够正常使用。
13. 主从表保存必须保持事务一致性。
14. 并发更新必须正确检测冲突。
15. 自定义组件不能突破 ABI 和安全边界。

### CI 门禁建议

每个独立工程至少有：

- Build；
- Unit Test；
- Contract Test；
- Static Analysis；
- Dependency Check。

集成阶段增加：

- PostgreSQL Integration；
- Runtime Integration；
- Playwright E2E；
- Security Test；
- Publication Compatibility Test。

不允许某个 Agent 通过跳过测试、删除断言或降低测试强度来完成任务。

---

# 十三、建议的开发节奏

这里给出的是工作量规划，不是承诺日期。不同 Agent 并行时，实际进度主要取决于协议冻结质量和集成问题数量。

| 阶段     | 主要工作          | 估计工作量        |
| ------ | ------------- | ------------ |
| D0     | 元模型、协议、契约测试   | 5–8 人日       |
| D1     | 定义管理、校验、编译、发布 | 8–12 人日      |
| D2     | Runtime 集成    | 10–15 人日     |
| D3     | 业务建模器         | 12–18 人日     |
| D4     | UI 设计器        | 15–22 人日     |
| D5     | 完整业务验证        | 6–10 人日      |
| **合计** |               | **56–85 人日** |

以上是工程量估算，多个 Agent 并行可以缩短日历时间，但不会消除集成、审查和修复成本。

---

# 十四、Phase D 明确不做的事情

为了避免 Phase D 无限膨胀，建议明确排除以下内容：

| 暂不纳入               | 原因                    |
| ------------------ | --------------------- |
| 完整 ERP 业务套件        | 应建立在平台基础能力之上          |
| 完整 BPMN 流程设计器      | Workflow 应独立演进        |
| 任意 JavaScript 后端脚本 | 破坏安全与可控执行体系           |
| 任意 SQL 查询设计器       | 绕过 BQM                |
| 任意 SQL 写入          | 绕过 Operation          |
| 独立权限引擎             | 复用 A3                 |
| 新的 Vue 渲染引擎        | 复用 C UI Runtime       |
| 复杂报表设计器            | 后续独立阶段                |
| 多租户能力              | 不属于当前架构目标             |
| AI 自动生成并直接发布模块     | AI 只能生成草稿，必须经过校验和发布治理 |

AI 可以作为设计器中的辅助能力：

- 根据描述生成实体和字段；
- 根据 Excel 表头建议字段；
- 根据业务描述生成列表和表单草稿；
- 检查字段设计问题；
- 建议关联关系；
- 生成计算表达式；
- 解释发布错误。

但 AI 不能绕过 Definition Validator、Authorization 和 Publication Service。

---

# 十五、Phase D 的完成定义

我建议不要以“设计器页面完成”作为 Phase D 的完成标准。

而是采用以下五项最终标准：

## Phase D Definition of Done

1. **定义标准化**

   所有业务模块都能通过统一的 Business Module Definition 描述，且协议和版本机制完整。
2. **设计能力完整**

   普通用户可以通过可视化方式创建单表、主从表、字段关系、计算字段、列表、表单和详情。
3. **运行链路完整**

   模块能够通过既有 BDM、BQM、A3、Operation、BEP、Workflow 和 C Runtime 正常工作。
4. **发布体系可靠**

   定义校验、依赖解析、发布快照、不可变版本和兼容性检查全部具备。
5. **真实业务通过**

   至少一个完整销售订单模块可以从设计、发布到 PC/手机端真实运行，并通过安全、并发和集成测试。

---

# 十六、我建议现在先做的事情

虽然 Wave 1R 仍在修复，但 Phase D 的设计和协议规划可以提前进行。

不过我建议把工作分成两条线：

**当前允许开展：**

- D0 协议研究；
- D0 架构设计；
- D0 契约草案；
- D0 独立工程目录规划；
- D0 契约测试样例；
- D3/D4 低保真交互原型研究。

**暂时不允许进入正式实现：**

- D1 依赖 B/C 最终接口的 Runtime 实现；
- D2 对 B/C 生产工程的修改；
- D3/D4 基于未冻结协议的正式开发；
- D5 端到端验收。

这样可以在 Wave 1R 修复期间提前完成设计准备，但不会让新功能建立在尚未通过安全复核的 B/C 基础上。

## 第一批应该启动的任务

我建议先建立一个 Phase D 专项任务集：

**Phase D / D0** (建议首先启动)

**Business Module Definition & Contract Freeze**

先完成以下六个任务：

- D0-01：Business Module Definition 根模型
- D0-02：Entity / Field 元模型
- D0-03：Entity Relation 协议
- D0-04：Computed Field 表达式协议
- D0-05：Module View / Action 协议
- D0-06：Version / Dependency / Publication 协议

**交付要求：**

每个协议必须包括 JSON Schema、字段语义、状态机、错误码、版本兼容规则、正反向示例、契约测试。

**最重要的一点：不要让 D0 变成一个 Agent 写一份大文档、其他 Agent 看文档自行发挥。** 应当让 D0 产生真正可执行的协议文件、Schema 和 Contract Test。以后每个 Agent 的实现都必须通过这些契约测试。

我建议下一步直接将这份计划进一步拆成 **《Phase D 多 Agent 独立工程开发任务书》**：为每个任务补齐输入协议、输出文件、允许修改的目录、禁止修改的目录、前置依赖、测试命令、验收标准和 GitHub Issue 模板，便于直接交给不同模型并行实施。

