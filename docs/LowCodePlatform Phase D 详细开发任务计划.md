> **状态：SUPERSEDED（已作废，仅作历史存档）。** 本文件是第一轮 Phase D 开发（M1–M3，已回滚）之前的规划稿，**不得作为实施依据**。现行权威文档：[docs/phase-d-rebuild/README.md](phase-d-rebuild/README.md)（D0 重建文档，D-ADR-001～007）与 [docs/chatgpt-audit-phase-d/README.md](chatgpt-audit-phase-d/README.md)（审核与整改记录，PCR-001～004 已实施）。

下面将 Phase D 从总体开发计划进一步落实为可分配给不同 AI Agent 的工程任务书。

> **文档状态：规划稿（未实施，不进入当前范围）。** 本文是上文计划的配套多 Agent 任务书，待 B/C 阶段审查整改终审通过后随 D0 一并评审启用。

这份任务书的核心不是简单地把开发工作分成六份，而是建立一套**可以并行实施、独立测试、独立验收、最终通过冻结协议集成的开发机制**。

我建议将它作为 Phase D 的正式执行基线，后续每个 Agent 的任务都从这里派生，不允许 Agent 自行扩大职责范围或修改其他工程的协议。

**Phase D / Business Module Studio**

# 多 Agent 独立工程开发任务书

建议文档编号：DOC-D-001 · 版本：1.0 · 状态：待 D0 架构评审

---

开发模式 **协议优先、独立工程、并行实施**

核心交付 **可发布、可运行的业务模块**

工程组织 **6 个专业 Agent + 1 个集成协调角色**

实施前提 **A/B/C 协议基线可用，Wave 1R 安全问题完成收口**

# 第一部分：项目执行总规范

## 1.1 开发目标

Phase D 建立企业业务模块设计、定义、发布和运行的完整能力。

最终必须支持普通业务人员通过可视化方式设计：

- 单表业务模块；
- 主从表业务模块；
- 实体、字段及关联关系；
- 计算字段；
- 列表、搜索、表单和详情页面；
- 业务动作及交互；
- PC 和移动端布局；
- 模块权限配置；
- 模块版本及发布。

最终通过一个完整的销售订单模块进行验证。

## 1.2 架构基准

所有 Agent 必须遵守以下既定约束：

| 项目    | 约束                         |
| ----- | -------------------------- |
| 前端    | HTML5 + Vue3 + TypeScript  |
| 数据库   | PostgreSQL                 |
| 数据存储  | 支持 JSONB，具体存储策略由 BDM 契约决定  |
| 前后端通信 | 标准化 HTTP API / OpenAPI 契约  |
| 数据模型  | BDM                        |
| 查询    | BQM                        |
| 授权    | A3                         |
| 写操作   | Operation                  |
| 业务执行  | BEP                        |
| 工作流   | Workflow                   |
| UI 运行 | C UI Runtime               |
| 模块定义  | Business Module Definition |
| 发布    | 不可变版本快照                    |

### 特别强调

以下架构原则不允许被 Phase D 的任何 Agent 改变：

1. 不能绕过 Operation 实现业务写入。
2. 不能绕过 BQM 实现业务查询。
3. 不能绕过 A3 实现权限判断。
4. 不能在 D 层实现新的权限系统。
5. 不能在 D 层实现另一套 UI Runtime。
6. 不能通过任意 SQL 或 JavaScript 执行业务逻辑。
7. 不能修改已发布的模块定义。
8. 不能让前端成为最终权限判断者。

## 1.3 Agent 工作基本规则

每个 Agent 都必须遵守以下流程：

1. **读取任务**

   理解任务书、冻结协议和工程边界。
2. **检查依赖**

   确认所需上游协议已经冻结，不能使用猜测接口。
3. **独立实施**

   只在授权目录内开发，不修改其他工程。
4. **独立测试**

   运行自己的单元测试、契约测试和静态检查。
5. **提交交付**

   提供代码、测试、构建结果、依赖清单和变更说明。
6. **独立验收**

   由集成协调 Agent 或独立 QA Agent 检查交付。

任何 Agent 如果发现上游协议不满足实现需求，必须提交协议变更申请，不能自行修改上游接口。

---

# 第二部分：工程划分与职责边界

## 2.1 建议的独立工程结构

建议 Phase D 采用以下逻辑工程划分：

```text
LowCodePlatform/
│
├── contracts/
│   ├── business-module/
│   ├── entity-model/
│   ├── field-type/
│   ├── entity-relation/
│   ├── computed-expression/
│   ├── module-view/
│   ├── business-action/
│   ├── module-publication/
│   └── module-dependency/
│
├── src/
│   ├── backend/
│   │   └── Modules/
│   │       ├── ModuleDefinition/
│   │       └── BusinessModuleRuntime/
│   │
│   └── frontend/
│       └── modules/
│           ├── business-module-designer/
│           ├── data-model-designer/
│           └── ui-designer/
│
├── tests/
│   └── phase-d/
│       ├── contract/
│       ├── definition-engine/
│       ├── runtime-integration/
│       ├── designer/
│       ├── security/
│       └── e2e/
│
└── docs/
    └── phase-d/
```

以上是建议的目标结构，最终必须与现有仓库结构核对后确定。

**不得为了套用本任务书而直接移动现有 A/B/C 工程。**

## 2.2 Agent 职责矩阵

| Agent          | 工程所有权                   | 主要职责                       |
| -------------- | ----------------------- | -------------------------- |
| D1             | Contracts               | 协议、Schema、契约测试             |
| D2             | Module Definition       | 定义管理、Validator、Compiler、发布 |
| D3             | Business Module Runtime | BDM/BQM/A3/Operation 等适配   |
| D4             | Data Model Designer     | 实体、字段、关系、计算字段设计器           |
| D5             | UI Designer             | 列表、表单、详情、动作和布局设计器          |
| D6             | QA & Verification       | 独立测试、安全审查、E2E              |
| D0/Integration | 不独占生产工程                 | 架构协调、依赖管理、集成验收             |

这里的 D1-D6 是 Agent 编号，不代表开发阶段编号。

## 2.3 工程所有权原则

每个工程必须具有唯一的主责 Agent。

其他 Agent：

- 可以阅读；
- 可以通过公开接口调用；
- 可以提交问题；
- 可以提出协议修改建议；
- 不允许直接修改其内部实现。

集成协调 Agent 负责协调修改申请，但不能擅自代替工程所有者修改代码。

---

# 第三部分：Agent D1 —— Contract & Protocol Engineer

(协议基础工程)

## 3.1 任务目标

建立 Business Module Studio 所有工程共同遵循的协议体系。

D1 的成果必须是可执行协议，而不只是 Markdown 说明文档。

所有协议都必须具有：

- JSON Schema；
- 字段定义；
- 类型约束；
- 业务语义；
- 正反向示例；
- 版本规则；
- 错误码；
- 兼容性规则；
- 自动化契约测试。

## 3.2 任务清单

| ID     | 任务                           | 优先级 |
| ------ | ---------------------------- | --- |
| D1-001 | BusinessModuleDefinition 根协议 | P0  |
| D1-002 | Entity Definition 协议         | P0  |
| D1-003 | Field Definition 协议          | P0  |
| D1-004 | Field Type Registry 协议       | P0  |
| D1-005 | Entity Relation 协议           | P0  |
| D1-006 | Computed Expression 协议       | P0  |
| D1-007 | Module View 协议               | P0  |
| D1-008 | Business Action 协议           | P0  |
| D1-009 | Module Version 协议            | P0  |
| D1-010 | Dependency Manifest 协议       | P0  |
| D1-011 | Publication 协议               | P0  |
| D1-012 | Validation Diagnostic 协议     | P0  |
| D1-013 | Contract Test Suite          | P0  |
| D1-014 | 协议兼容性检查工具                    | P1  |

## 3.3 D1-001：BusinessModuleDefinition

必须定义统一的模块根对象。

建议逻辑结构：

```text
BusinessModuleDefinition
├── identity
├── metadata
├── entities
├── relations
├── computedFields
├── moduleStructure
├── views
├── actions
├── permissionReferences
├── dependencies
└── lifecycle
```

需要明确：

- 模块 ID 的唯一性；
- 模块编码规则；
- Schema Version；
- Definition Version；
- 模块依赖；
- 草稿与发布版本的区别；
- 模块内容哈希；
- 扩展属性的命名空间；
- 未知字段的处理策略。

## 3.4 D1-002 / 003：Entity 与 Field

必须统一字段描述。

建议包含：

```text
FieldDefinition
├── id
├── code
├── name
├── description
├── type
├── required
├── nullable
├── defaultValue
├── constraints
├── readOnly
├── unique
├── index
├── validation
└── extensions
```

必须特别明确：

- 字段编码是否允许修改；
- 修改字段类型时如何处理已有数据；
- 字段删除是否允许；
- 字段是否可以隐藏；
- 只读字段与计算字段的区别；
- 字段默认值的执行时机；
- 字段校验的前后端一致性。

## 3.5 D1-004：Field Type Registry

必须支持平台内置字段类型和外部扩展字段类型。

第一版基础字段类型：

- Text；
- LongText；
- Integer；
- Decimal；
- Boolean；
- Date；
- DateTime；
- Time；
- Enum；
- Reference；
- MultiReference；
- Attachment；
- Image；
- Json。

字段类型扩展协议至少包括：

```text
FieldTypeDescriptor
├── typeId
├── version
├── valueSchema
├── capabilities
├── validationContract
├── serializationContract
├── editorComponentRef
└── displayComponentRef
```

禁止字段类型插件直接获得数据库连接或任意后端执行能力。

## 3.6 D1-005：Entity Relation

需要统一：

- 关系类型；
- 关联字段；
- 基数；
- 可选性；
- 级联规则；
- 关联展示；
- 引用完整性；
- 关系权限。

需要重点区分：

业务关联、逻辑关联、物理外键。

不能默认所有业务关系都必须对应 PostgreSQL 外键。

## 3.7 D1-006：Computed Expression

定义安全表达式语言。

第一版支持：

- 算术运算；
- 比较；
- 逻辑运算；
- 条件表达式；
- 字符串函数；
- 数值函数；
- 日期函数；
- 聚合函数；
- 字段引用；
- 受约束的关联字段引用。

必须包含：

- AST 结构；
- 类型检查；
- 运算符优先级；
- 精度规则；
- 空值语义；
- 错误语义；
- 依赖图；
- 循环依赖检测。

禁止使用任意 JavaScript、C#、SQL 作为表达式语言。

## 3.8 D1-007 / 008：View 与 Action

View 至少支持：

- List；
- Form；
- Detail。

Action 至少支持：

- Navigation；
- OpenForm；
- ExecuteOperation；
- ExecuteBEP；
- StartWorkflow；
- Export；
- Dialog。

需要区分 UI 交互动作与真正的业务执行动作。

## 3.9 D1-009 / 010 / 011：版本与发布

发布产物必须有：

- 模块 ID；
- 发布版本；
- Schema Version；
- Definition Hash；
- 依赖版本；
- 编译器版本；
- 发布时间；
- 发布人；
- 发布审计信息。

发布定义不可变。

## 3.10 D1 交付目录

```text
contracts/business-module/
├── schemas/
├── examples/
│   ├── valid/
│   └── invalid/
├── test-vectors/
├── error-catalog/
├── compatibility/
├── docs/
└── README.md
```

## 3.11 D1 验收标准

1. 所有核心对象都有 JSON Schema。
2. 正确与错误定义都有测试样例。
3. 不同语言实现能够使用同一套测试样例。
4. 不存在依赖未声明的私有字段。
5. 协议升级具有兼容性规则。
6. Agent D2-D5 能只依赖协议文件完成各自实现。
7. 契约测试可通过 CI 独立执行。

---

# 第四部分：Agent D2 —— Module Definition Engine Engineer

(后端定义引擎)

## 4.1 任务目标

实现业务模块定义的服务端管理、校验、编译、依赖解析、版本管理和发布。

D2 不负责 UI 设计器，也不负责 BDM、BQM 的内部实现。

## 4.2 任务清单

| ID     | 任务                         | 优先级 |
| ------ | -------------------------- | --- |
| D2-001 | Definition Repository      | P0  |
| D2-002 | Draft Management           | P0  |
| D2-003 | Schema Validator           | P0  |
| D2-004 | Semantic Validator         | P0  |
| D2-005 | Dependency Resolver        | P0  |
| D2-006 | Expression Validator       | P0  |
| D2-007 | Definition Compiler        | P0  |
| D2-008 | Publication Service        | P0  |
| D2-009 | Version Resolver           | P0  |
| D2-010 | Content Hash               | P0  |
| D2-011 | Import/Export              | P1  |
| D2-012 | Compatibility Checker      | P0  |
| D2-013 | Definition Cache Interface | P1  |
| D2-014 | 完整测试集                      | P0  |

## 4.3 Definition Repository

实现以下服务：

```text
CreateDraft
GetDraft
UpdateDraft
DeleteDraft
CloneDraft
ListDrafts
GetPublishedVersion
ListVersions
```

所有操作必须经过正式授权。

必须考虑：

- 乐观并发控制；
- 草稿修改冲突；
- 版本隔离；
- 审计；
- 软删除或归档策略；
- 不同用户同时编辑。

## 4.4 Definition Validator

分层实现：

```text
DefinitionValidator
├── SchemaValidation
├── IdentityValidation
├── EntityValidation
├── FieldValidation
├── RelationValidation
├── ComputedExpressionValidation
├── ViewValidation
├── ActionValidation
├── DependencyValidation
├── SecurityValidation
└── PublicationValidation
```

校验错误必须符合 D1 的 Diagnostic 协议。

不能在各个 Validator 中随意返回不同格式的错误。

## 4.5 Definition Compiler

Compiler 必须输出确定性结果。

相同输入定义和相同编译器版本，应该得到相同的标准化结果和内容哈希。

需要：

- 解析定义；
- 构建符号表；
- 解析引用；
- 计算依赖；
- 生成 AST；
- 验证依赖图；
- 标准化定义；
- 生成 Runtime Definition；
- 生成依赖清单。

不得在编译过程中访问不受信任的外部服务执行用户代码。

## 4.6 Publication Service

发布必须是一个明确的服务端操作。

流程：

```text
Draft
  ↓
Schema Validation
  ↓
Semantic Validation
  ↓
Dependency Validation
  ↓
Security Validation
  ↓
Compilation
  ↓
Publication Snapshot
  ↓
Published
```

需要保证发布过程原子性。

如果编译成功但发布记录写入失败，不允许留下一个无法追踪的半发布状态。

## 4.7 数据库与迁移

D2 可以拥有自己的模块定义管理存储，但不能直接创建或修改 BDM 负责的业务实体存储结构。

建议定义引擎自己的表：

```text
module_definition_drafts
module_definition_versions
module_publications
module_dependencies
module_validation_results
```

具体字段和索引由 D2 根据 D1 协议设计。

必须提供：

- PostgreSQL Migration；
- 升级测试；
- 回滚或恢复说明；
- 数据完整性约束；
- 并发写入测试。

## 4.8 D2 交付目录

```text
ModuleDefinition/
├── Application/
├── Domain/
├── Infrastructure/
├── Api/
├── Persistence/
├── Migrations/
├── Tests/
└── README.md
```

具体目录应与现有后端架构一致，不要擅自引入另一套分层风格。

## 4.9 D2 验收标准

- 草稿可创建、修改、读取和恢复。
- 错误定义不能发布。
- 发布定义不可修改。
- 相同定义编译结果具有确定性。
- 依赖不存在时不能发布。
- 版本冲突能够正确处理。
- 发布失败能够恢复。
- 所有 API 都有授权和审计。
- 所有协议测试通过。

---

# 第五部分：Agent D3 —— Business Module Runtime Engineer

(运行时集成工程)

## 5.1 任务目标

把发布后的模块定义接入平台现有 Runtime。

D3 是连接 D2 和 A/B/C 的关键工程。

## 5.2 任务清单

| ID     | 任务                       | 优先级 |
| ------ | ------------------------ | --- |
| D3-001 | Business Module Runtime  | P0  |
| D3-002 | Definition Loader        | P0  |
| D3-003 | Version Resolver         | P0  |
| D3-004 | BDM Adapter              | P0  |
| D3-005 | BQM Adapter              | P0  |
| D3-006 | A3 Authorization Adapter | P0  |
| D3-007 | Operation Adapter        | P0  |
| D3-008 | BEP Adapter              | P1  |
| D3-009 | Workflow Adapter         | P1  |
| D3-010 | C UI Definition Adapter  | P0  |
| D3-011 | Runtime Cache            | P1  |
| D3-012 | Compatibility Validation | P0  |
| D3-013 | Integration Tests        | P0  |

## 5.3 Definition Loader

负责：

- 获取已发布模块；
- 解析版本；
- 验证哈希；
- 检查依赖；
- 加载 Runtime Definition；
- 缓存；
- 处理模块不存在或依赖缺失。

必须避免把未发布草稿暴露给普通业务用户。

## 5.4 BDM Adapter

职责：

- 把模块实体定义映射到 BDM；
- 字段类型映射；
- 主从关系映射；
- 系统字段处理；
- 模型版本兼容。

不允许自己定义新的业务实体持久化协议。

## 5.5 BQM Adapter

职责：

- 列表查询；
- 查询字段投影；
- 筛选；
- 排序；
- 分页；
- 关联查询；
- 聚合；
- 计算字段查询。

所有查询必须通过 BQM。

不允许将 UI 提交的任意字段列表直接拼接成 SQL。

## 5.6 Authorization Adapter

职责：

- 模块访问权限；
- 实体访问权限；
- 记录范围；
- 字段读取；
- 字段写入；
- 动作授权。

必须复用 A3。

禁止实现第二套授权逻辑。

## 5.7 Operation Adapter

必须实现统一写操作映射：

```text
CreateRecord
UpdateRecord
DeleteRecord
SaveMasterDetail
ExecuteBusinessAction
```

其中 `SaveMasterDetail` 需要通过 Operation 的既有事务语义实现，不能自己维护第二套事务执行引擎。

## 5.8 BEP / Workflow Adapter

第一版只需要实现引用与启动能力：

- 调用 BEP；
- 启动 Workflow；
- 获取执行状态；
- 处理结果；
- 处理错误；
- 检查引用版本。

不要在 D3 中开发完整流程设计器。

## 5.9 UI Definition Adapter

将模块 View 定义映射成 C UI Runtime 能识别的 UI Definition。

要求：

- 不重复实现 Vue 组件渲染；
- 不引入独立的组件生命周期；
- 不创造私有数据绑定机制；
- 不绕过现有交互协议；
- 组件引用必须通过已注册组件 Manifest 解析。

## 5.10 D3 验收标准

- 只加载已发布版本。
- 版本和哈希验证正确。
- 查询通过 BQM。
- 写操作通过 Operation。
- 权限由 A3 决定。
- UI Definition 能由 C Runtime 渲染。
- 缺失依赖能够给出可诊断错误。
- Runtime 不依赖 Designer 内部实现。

---

# 第六部分：Agent D4 —— Data Model Designer Engineer

(前端业务建模器)

## 6.1 任务目标

实现普通业务人员可使用的可视化业务数据建模器。

D4 不负责定义后端业务数据执行规则，也不直接访问数据库。

## 6.2 任务清单

| ID     | 任务                      | 优先级 |
| ------ | ----------------------- | --- |
| D4-001 | Designer 工作台            | P0  |
| D4-002 | Entity Designer         | P0  |
| D4-003 | Field Designer          | P0  |
| D4-004 | Field Type Registry UI  | P0  |
| D4-005 | Relation Designer       | P0  |
| D4-006 | 单表模块设计                  | P0  |
| D4-007 | 主从表设计                   | P0  |
| D4-008 | Computed Field Designer | P0  |
| D4-009 | Expression Builder      | P1  |
| D4-010 | Dependency Graph        | P1  |
| D4-011 | Validation Panel        | P0  |
| D4-012 | Draft Save/Restore      | P0  |
| D4-013 | Import/Export UI        | P1  |
| D4-014 | Designer E2E            | P0  |

## 6.3 设计器总体布局

建议采用三栏式工作台：

**业务模块设计器** (草稿)

**结构**

实体列表

客户

产品

**销售订单**

订单明细

**字段**

当前实体字段

---

订单编号

客户

订单日期

订单金额

状态

**属性**

字段配置

字段编码

字段类型

默认值

约束

校验结果 · 错误 0 · 警告 0

布局示意：正式视觉和交互由设计器团队完善，不是最终 UI 规范。

## 6.4 Entity Designer

必须支持：

- 创建实体；
- 修改实体名称；
- 修改实体描述；
- 修改实体编码；
- 删除未使用实体；
- 实体字段排序；
- 实体复制；
- 实体引用关系；
- 系统实体标识。

## 6.5 Field Designer

必须支持：

- 字段添加；
- 字段删除；
- 字段排序；
- 字段分组；
- 类型选择；
- 必填；
- 默认值；
- 唯一性；
- 索引建议；
- 校验规则；
- 帮助文本；
- 只读配置；
- 字段扩展属性。

系统字段不能被删除或改变原有语义。

## 6.6 Relation Designer

支持：

- 创建关联；
- 选择关联实体；
- 选择关系类型；
- 选择关联字段；
- 配置级联；
- 配置展示字段；
- 检查循环引用；
- 检查关联完整性。

## 6.7 Master-Detail Designer

这是必须重点实现的能力。

需要让用户可以通过界面建立：

```text
销售订单
  ├── 订单编号
  ├── 客户
  ├── 日期
  └── 订单明细
        ├── 产品
        ├── 数量
        ├── 单价
        └── 金额
```

需要支持多个明细实体，而不应该把模型限制成只有一个 Detail。

## 6.8 Computed Field Designer

实现：

- 选择计算字段；
- 选择依赖字段；
- 公式编辑；
- 函数选择；
- 表达式校验；
- 类型检查；
- 循环依赖提示；
- 测试数据输入；
- 结果预览。

D4 只负责表达式的编辑和提交。

真正的语义校验必须由 D2 的服务端 Validator 决定。

## 6.9 D4 验收标准

用户无需编写代码即可：

1. 创建实体。
2. 添加字段。
3. 配置字段类型。
4. 创建实体关系。
5. 创建单表模块。
6. 创建主从表模块。
7. 创建计算字段。
8. 保存草稿。
9. 重新打开草稿。
10. 通过服务端校验。

---

# 第七部分：Agent D5 —— UI Designer Engineer

(前端交互设计工程)

## 7.1 任务目标

实现可视化 UI 设计器，帮助用户为业务模块创建列表、表单、详情和业务交互。

D5 不负责业务实体的底层存储和业务执行。

## 7.2 任务清单

| ID     | 任务                       | 优先级 |
| ------ | ------------------------ | --- |
| D5-001 | UI Designer 工作台          | P0  |
| D5-002 | Component Palette        | P0  |
| D5-003 | List Designer            | P0  |
| D5-004 | Search Designer          | P0  |
| D5-005 | Form Designer            | P0  |
| D5-006 | Detail Designer          | P0  |
| D5-007 | Layout Designer          | P0  |
| D5-008 | Responsive Layout        | P0  |
| D5-009 | Business Action Designer | P0  |
| D5-010 | Interaction Designer     | P0  |
| D5-011 | Permission-aware UI      | P0  |
| D5-012 | PC/Mobile Preview        | P0  |
| D5-013 | Runtime Preview          | P0  |
| D5-014 | UI Designer E2E          | P0  |

## 7.3 UI Designer 工作台

建议布局：

- 左侧：组件面板；
- 中间：页面画布；
- 右侧：属性面板；
- 顶部：页面切换、预览、保存、校验；
- 底部：错误和警告。

## 7.4 List Designer

支持：

- 列字段选择；
- 字段排序；
- 字段宽度；
- 默认排序；
- 搜索字段；
- 高级筛选；
- 分组；
- 汇总；
- 操作列；
- 批量动作；
- PC 列表布局；
- 移动端卡片布局。

## 7.5 Form Designer

支持：

- 字段拖放；
- 分组；
- 分栏；
- Tab；
- 折叠面板；
- 字段只读；
- 字段隐藏；
- 必填规则；
- 条件显示；
- 字段联动；
- 帮助文本；
- 自定义组件。

必须区分字段的数据约束和 UI 的显示规则。

不能通过 UI 隐藏字段来实现权限控制。

## 7.6 Detail Designer

支持：

- 基本信息；
- 明细区域；
- 关联数据；
- 附件；
- 操作记录；
- 审批历史；
- 状态信息；
- 汇总数据。

## 7.7 Business Action Designer

第一版必须支持：

- 页面跳转；
- 打开表单；
- 调用 Operation；
- 调用 BEP；
- 启动 Workflow；
- 打开对话框；
- 导出。

动作定义必须引用正式协议。

禁止：

- 任意 JavaScript；
- 任意 URL 后端执行；
- 自由拼装 API；
- 绕过 Operation 的写操作。

## 7.8 Interaction Designer

建议把交互划分为五类：

| 类型       | 示例        | 执行体系               |
| -------- | --------- | ------------------ |
| UI Local | 显示/隐藏区域   | UI Runtime         |
| Query    | 根据客户查询联系人 | BQM                |
| Computed | 计算金额      | Expression Runtime |
| Business | 提交订单      | Operation/BEP      |
| Workflow | 发起审批      | Workflow           |

## 7.9 响应式设计

必须同时支持：

- PC；
- 平板；
- 手机。

一份模块定义可以拥有不同的 PC 与 Mobile 布局。

不能要求手机端简单缩放 PC 页面。

## 7.10 D5 验收标准

设计人员可以通过 UI 设计器完成：

- 列表；
- 搜索；
- 表单；
- 详情；
- 交互；
- 业务动作；
- PC 预览；
- 手机预览。

最终产物必须通过 C UI Runtime 运行。

---

# 第八部分：Agent D6 —— QA & Independent Verification Engineer

(独立质量门禁)

D6 不负责主要生产功能开发。

它的工作是验证其他 Agent 的交付是否真正符合协议、安全和业务要求。

## 8.1 任务清单

| ID     | 任务                          | 优先级 |
| ------ | --------------------------- | --- |
| D6-001 | Contract Test               | P0  |
| D6-002 | Definition Engine Test      | P0  |
| D6-003 | Runtime Integration Test    | P0  |
| D6-004 | Designer Component Test     | P0  |
| D6-005 | Security Test               | P0  |
| D6-006 | PostgreSQL Integration Test | P0  |
| D6-007 | Playwright E2E              | P0  |
| D6-008 | Compatibility Test          | P0  |
| D6-009 | Performance Test            | P1  |
| D6-010 | Release Acceptance          | P0  |

## 8.2 必须检查的安全问题

- 越权读取；
- 越权写入；
- 字段数据泄漏；
- RecordScope 绕过；
- Operation 绕过；
- 非法表达式；
- 未授权动作执行；
- 发布权限绕过；
- 版本覆盖；
- 依赖混淆；
- 恶意扩展组件。

## 8.3 必须建立的集成测试

至少测试：

1. 创建模块草稿；
2. 校验模块；
3. 发布模块；
4. 读取发布版本；
5. Runtime 加载；
6. 创建业务数据；
7. 查询业务数据；
8. 修改业务数据；
9. 检查字段权限；
10. 检查记录权限；
11. 执行业务动作；
12. 创建新模块版本；
13. 旧版本仍然正常运行。

## 8.4 销售订单 E2E

必须真实使用：

- PostgreSQL；
- 后端 API；
- Chromium；
- 前端 UI；
- 真实授权机制。

禁止只使用 Mock API 宣称完整 E2E 通过。

## 8.5 D6 验收输出

每次验收必须生成：

```text
AcceptanceReport
├── baselineCommit
├── testedCommit
├── contractResults
├── buildResults
├── unitTestResults
├── integrationResults
├── securityResults
├── e2eResults
├── knownIssues
├── waivedIssues
└── finalDecision
```

验收报告必须关联真实 Git Commit SHA 和测试运行记录。

---

# 第九部分：跨 Agent 协作协议

这一部分是整个任务书最重要的执行规范之一。

## 9.1 依赖关系

**D1：Contracts**

唯一协议来源

**D2：Definition Engine**

**D4：Data Model Designer**

**D3：Business Runtime**

**D5：UI Designer**

**D6：Independent QA**

独立验证所有工程及最终集成结果

依赖关系说明：D2/D4/D5 可以在冻结的协议基础上并行；D3 还依赖 B/C 已有正式契约。D6 从早期就建立测试，而不是等所有代码完成才介入。

## 9.2 协议变更申请

任何 Agent 发现协议不足时，必须提交：

```text
ProtocolChangeRequest
├── requestId
├── requestingAgent
├── affectedContract
├── currentLimitation
├── proposedChange
├── backwardCompatibility
├── affectedProjects
├── migrationPlan
├── testImpact
└── approvalStatus
```

处理规则：

1. 提出变更。
2. 分析影响范围。
3. 由 D1 评估协议正确性。
4. 由集成协调角色确认架构影响。
5. 批准后更新协议版本。
6. 生成迁移或兼容测试。
7. 通知所有受影响 Agent。

未经批准，禁止直接修改冻结协议。

## 9.3 跨工程通信

Agent 之间只允许通过以下方式协作：

- 冻结协议；
- OpenAPI；
- JSON Schema；
- Contract Test；
- 明确的工程接口；
- 变更申请；
- 正式集成问题单。

禁止：

- 依赖其他工程内部类；
- 直接引用其他工程数据库表；
- 复制其他工程内部实现；
- 通过反射访问私有接口；
- 通过临时字段绕过正式协议。

---

# 第十部分：每个 Agent 的统一交付模板

建议所有 Agent 使用完全一致的交付格式。

这样即使使用不同模型，也能按照相同标准验收。

\# Agent 工程交付报告\
\
\## 1. 基本信息\
\
\- Agent 编号：\
\- 工程名称：\
\- 任务编号：\
\- 基线 Commit：\
\- 当前 Commit：\
\- 负责人：\
\- 完成日期：\
\
\## 2. 任务完成情况\
\
\| 任务 ID | 任务名称 | 状态 | 说明 |\
\|---|---|---|---|\
\| | | | |\
\
状态只能使用：\
\- DONE\
\- PARTIAL\
\- BLOCKED\
\- NOT_STARTED\
\
\## 3. 工程变更\
\
\### 新增文件\
\
列出文件路径及用途。\
\
\### 修改文件\
\
列出文件路径及修改原因。\
\
\### 删除文件\
\
列出文件路径及删除原因。\
\
\## 4. 协议遵循情况\
\
\- 使用的协议版本：\
\- 使用的 Schema：\
\- Contract Test 结果：\
\- 是否存在未批准的协议修改：\
\
\## 5. 测试结果\
\
\| 测试类型 | 命令 | 结果 | 证据 |\
\|---|---|---|---|\
\| Build | | | |\
\| Unit Test | | | |\
\| Contract Test | | | |\
\| Integration Test | | | |\
\| Static Analysis | | | |\
\
\## 6. 安全检查\
\
\- 是否存在绕过授权：\
\- 是否存在直接数据库访问：\
\- 是否存在任意代码执行：\
\- 是否存在敏感数据泄漏：\
\- 是否存在版本覆盖：\
\- 其他风险：\
\
\## 7. 依赖与限制\
\
\- 上游依赖：\
\- 下游依赖：\
\- 未完成事项：\
\- 已知问题：\
\- 需要其他 Agent 协助的事项：\
\
\## 8. 最终声明\
\
\- [ ] 所有变更均在授权目录内\
\- [ ] 没有擅自修改冻结协议\
\- [ ] 没有删除或弱化测试\
\- [ ] 所有完成状态均有实际证据\
\- [ ] 所有测试均真实执行\
\- [ ] 已提交完整代码和交付报告\
\
\*\*Agent 最终结论：\*\*\
\
DONE / PARTIAL / BLOCKED\

---

# 第十一部分：GitHub Issue 与任务管理规范

建议把本任务书转换为 GitHub Milestones 和 Issues。

## 11.1 Milestone

| Milestone | 内容                  |
| --------- | ------------------- |
| PHASE-D0  | Protocol Freeze     |
| PHASE-D1  | Definition Engine   |
| PHASE-D2  | Runtime Integration |
| PHASE-D3  | Data Model Designer |
| PHASE-D4  | UI Designer         |
| PHASE-D5  | E2E & Acceptance    |

## 11.2 Issue 模板

\# [D?-XXX] 任务标题\
\
\## 1. 基本信息\
\
\- Phase：D?\
\- Task ID：D?-XXX\
\- Owner Agent：Agent D?\
\- Priority：P0 / P1 / P2\
\- Status：READY / IN_PROGRESS / BLOCKED / REVIEW / DONE\
\- Milestone：PHASE-D?\
\
\## 2. 任务目标\
\
说明本任务要解决的问题和预期结果。\
\
\## 3. 输入依赖\
\
\- 冻结协议：\
\- 上游工程：\
\- 前置任务：\
\- 基线 Commit：\
\
\## 4. 具体要求\
\
列出必须实现的功能、行为及约束。\
\
\## 5. 工程边界\
\
\### 允许修改\
\
列出明确授权的目录。\
\
\### 禁止修改\
\
列出其他工程和冻结协议目录。\
\
\### 允许依赖\
\
列出允许引用的正式接口和包。\
\
\## 6. 交付物\
\
\- 生产代码：\
\- 测试代码：\
\- 文档：\
\- 数据库迁移：\
\- 契约更新（如获批准）：\
\
\## 7. 测试要求\
\
列出必须执行的测试命令及预期结果。\
\
\## 8. 验收标准\
\
使用可验证、可重复的条件，不使用“功能基本完成”等模糊描述。\
\
\## 9. 风险和注意事项\
\
说明安全、兼容性、并发、性能及数据迁移风险。\
\
\## 10. 完成条件\
\
\- [ ] 实现完成\
\- [ ] 测试通过\
\- [ ] 契约一致\
\- [ ] 无未批准的跨工程修改\
\- [ ] 提交 SHA 已记录\
\- [ ] 交付报告已提交\
\- [ ] 独立审查通过\

---

# 第十二部分：实施顺序与并行开发安排

虽然工程上可以并行，但不建议一开始就让六个 Agent 同时写大量生产代码。

我建议采用下面的执行节奏。

## 第一波：协议与工程骨架

| Agent | 任务                                        |
| ----- | ----------------------------------------- |
| D1    | 完成核心协议                                    |
| D2    | 创建 Definition Engine 工程骨架，准备 Validator 接口 |
| D3    | 梳理 BDM/BQM/A3/Operation/C 的正式接口           |
| D4    | 创建 Designer 工程骨架                          |
| D5    | 创建 UI Designer 工程骨架                       |
| D6    | 建立 Contract Test 和测试环境                    |

这一波允许各 Agent 并行，但 D2-D5 不能擅自假设未冻结的协议。

## 第二波：核心功能实现

| Agent | 核心任务                                   |
| ----- | -------------------------------------- |
| D1    | 完成协议兼容性和契约测试                           |
| D2    | Repository、Validator、Compiler          |
| D3    | Definition Loader、BDM/BQM/Operation 适配 |
| D4    | Entity、Field、Relation Designer         |
| D5    | List、Form、Detail Designer              |
| D6    | 持续集成测试和安全测试                            |

## 第三波：高级能力

| Agent | 核心任务                                 |
| ----- | ------------------------------------ |
| D2    | Publication、Version、Dependency       |
| D3    | BEP、Workflow、UI Adapter              |
| D4    | Computed Field、Expression Builder    |
| D5    | Action、Interaction、Responsive Layout |
| D6    | Runtime 集成与 E2E                      |

## 第四波：集成和验收

所有 Agent 暂停新增功能，集中解决：

- 契约不一致；
- 版本兼容；
- 权限漏洞；
- 数据一致性；
- 真实浏览器问题；
- 移动端问题；
- 发布和恢复问题。

最后由 D6 进行独立验收。

---

# 第十三部分：Phase D 总体验收门禁

我建议设立四个硬门禁。

| 门禁      | 通过条件                |
| ------- | ------------------- |
| Gate D0 | 协议完整、冻结、契约测试通过      |
| Gate D1 | 定义管理、校验、编译、发布可靠     |
| Gate D2 | 业务模块能够接入现有 Runtime  |
| Gate D3 | 设计器可用，销售订单完整 E2E 通过 |

其中 Gate D0 没有通过之前，不允许多个 Agent 大规模开发正式业务功能。

Gate D1 没有通过之前，不允许以未校验的模块定义作为正式运行时输入。

Gate D2 没有通过之前，不允许将 Designer 预览结果当作真实业务运行结果。

Gate D3 没有通过之前，不允许宣布 Phase D 完成。

## 最终验收必须回答的问题

1. 模块定义是否完全独立于具体 UI 实现？
2. 同一份定义是否可以在不同 UI 终端运行？
3. 业务字段是否有统一语义？
4. 计算表达式是否可验证、可重复执行？
5. 模块发布是否真正不可变？
6. 是否能够正确处理模块升级？
7. 所有业务写入是否经过 Operation？
8. 所有查询是否经过 BQM？
9. 所有授权是否经过 A3？
10. UI 是否真正复用 C Runtime？
11. 是否能够完整支持主从表？
12. 是否能够由普通业务人员完成基本模块设计？
13. 是否能够安全扩展自定义字段类型和组件？
14. 是否能够通过真实 PostgreSQL 和浏览器测试？

---

# 第十四部分：特别增加——AI Agent 防走偏机制

结合之前开发过程中遇到的问题，我建议在 Phase D 加入一套专门针对 AI Agent 的限制机制。

这比增加更多文档更重要。

## 14.1 每个任务必须有明确边界

禁止使用：

- 完成整个模块；
- 优化相关代码；
- 根据实际情况调整架构；
- 适当增加必要功能；
- 参考现有代码灵活实现。

这些描述对 AI Agent 来说太宽泛。

必须明确：

- 输入；
- 输出；
- 修改文件范围；
- 允许调用的接口；
- 禁止行为；
- 测试；
- 验收条件。

## 14.2 Agent 必须先提交实施计划

正式编码前，Agent 必须先提交：

```text
ImplementationPlan
├── Understanding
├── Dependencies
├── FilesToCreate
├── FilesToModify
├── FilesNotToModify
├── InterfaceUsage
├── TestPlan
└── Risks
```

只有计划通过审查后，才能开始实施。

## 14.3 Agent 不得自行降低验收标准

明确禁止：

- 删除测试；
- 跳过失败测试；
- 修改测试期望来匹配错误实现；
- 将真实测试改成 Mock；
- 将 P0/P1 问题降级；
- 用 TODO 代替核心功能；
- 伪造构建和测试结果；
- 将未实现功能标记为 DONE。

## 14.4 Agent 必须报告不确定性

当协议没有定义某项行为时，必须报告：

```text
BLOCKED: CONTRACT_UNDEFINED
```

而不是自行发明实现。

当依赖工程没有提供所需接口时：

```text
BLOCKED: DEPENDENCY_UNAVAILABLE
```

当发现上游协议存在设计问题时：

```text
BLOCKED: PROTOCOL_CHANGE_REQUIRED
```

这样可以避免 AI 为了完成任务而绕过架构。

## 14.5 自动化检查

建议后续逐步增加：

- 文件路径修改白名单；
- 依赖图检查；
- Contract Test；
- API 兼容性检查；
- 禁止依赖内部程序集的检查；
- SQL/动态执行安全扫描；
- CI 变更范围检查。

---

# 第十五部分：正式启动建议

结合目前 B/C 的整改进度，我建议 Phase D 采用下面的启动方式。

## Phase D 启动路线

1. **建立 Phase D 独立工作区**

   创建任务目录、Agent 目录、协议目录和测试目录。先做结构准备，不修改既有 B/C 生产工程。
2. **启动 D1 协议工程**

   先做 BusinessModuleDefinition、Entity、Field、Relation、ComputedExpression 等核心协议。
3. **启动 D6 契约测试框架**

   协议设计和测试样例同步完成，不允许先写实现、最后补协议。
4. **并行启动 D2-D5 工程骨架**

   只完成项目结构、依赖声明、接口适配计划和低保真原型。
5. **冻结 D0 核心协议**

   通过架构审查后，才进入正式实现。
6. **进入 D1-D5 迭代**

   按冻结协议并行实施，定期集成和独立验收。

## 我认为还需要特别关注的三个设计问题

在正式启动 D0 之前，有三个问题最好先做出架构决策。

**第一：业务数据模型和 UI 模块定义是否完全分离？**

我的建议是分离。

一个 Entity 可以被多个模块引用，一个模块也可以包含多个 Entity。不要让 Entity 的定义依赖某个具体表单或列表页面。

**第二：计算字段到底由谁执行？**

我的建议是先建立统一表达式协议，再区分执行位置：

- UI 展示计算；
- BQM 查询计算；
- BEP/Operation 业务计算。

不能让不同 Runtime 各自解释同一个表达式却得到不同结果。

**第三：模块发布与数据库结构升级如何协调？**

这是 Phase D 最大的长期风险之一。

发布一个模块新版本，并不意味着可以立即破坏现有数据结构。必须设计独立的数据迁移计划、兼容策略和失败恢复机制。

尤其要避免出现：模块定义已经发布，但数据库迁移失败，导致模块无法运行。

---

## 最终建议

我建议将这份任务书作为 Phase D 的执行总纲，但不要立即把所有任务都交给 Agent。

**最合理的下一步是先正式启动 D0。**

在 D0 中，建议再设立一个独立的架构审查角色，专门回答：

- Business Module Definition 的边界到底是什么；
- Entity 与 Module 的关系是什么；
- 计算字段的执行语义是什么；
- 主从表的事务语义是什么；
- 模块发布和数据迁移如何协调；
- UI Definition 与 Business Module Definition 如何解耦；
- 自定义字段类型和组件如何扩展。

这些问题一旦明确，后面的 Agent 才真正具备独立开发的条件。

我尤其建议：**D0 不要一次性冻结所有细节，而是先冻结核心协议，再逐步冻结扩展协议。** 否则为了追求一次性完整，很容易让 D0 本身变成一个过于庞大的设计项目。

这份任务书可以作为后续生成每个 Agent 专项任务书、GitHub Issues 和独立工程 README 的统一来源。
