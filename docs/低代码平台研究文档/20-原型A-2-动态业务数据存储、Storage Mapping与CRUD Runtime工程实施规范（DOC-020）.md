# DOC-020：原型 A-2——动态业务数据存储、Storage Mapping 与 CRUD Runtime 工程实施规范

> **研究系列**：低代码平台研究文档 · 第 20 篇 / 共 22 篇  
> **原始来源**：ChatGPT 会话《低代码平台设计方案 (2)》· 第 10 轮助手回复 · https://chatgpt.com/share/6b2fd149-19dc-83ec-a790-9c1f50605dee  
> **原文标题**：（该轮回复原文无独立标题，此标题按内容拟定）  
> **触发提问**：对，我同意，继续帮我整理成一份独立、完整、可以直接交给 AI 编码模型逐任务实施的工程规范  
> **整理说明**：正文为会话原文，仅统一了标题层级并移除界面提示语；引用链接保留原样。

---

这份规范我建议先正式定为 **DOC-020：《原型 A-2——动态业务数据存储、Storage Mapping 与 CRUD Runtime 工程实施规范》**。

它是交给 AI 编码模型的工程任务书，不是概念性架构介绍。文档将明确哪些内容必须实现、哪些内容禁止实现、接口和数据结构如何定义、任务之间如何依赖，以及每个任务通过什么测试才算完成。

我会特别处理三个容易让 AI 编码模型走偏的问题：

1. **动态不等于任意。** 实体、字段、关系和存储映射均来自 A-1 的正式定义，不能让客户端决定数据库表、列或 SQL。
2. **先保证数据正确，再优化性能。** 第一版采用共享业务记录表 + JSONB + 独立关系表，投影列和索引采用受控机制，不提前实现复杂的自动物理表生成。
3. **CRUD 不等于业务操作。** A-2 只建立数据运行时基础能力，不能提前把审批、订单提交、状态转换等业务行为塞进 CRUD。

以下文档可以独立保存为 Markdown，作为后续编码任务的权威依据。

<WritingBlock id="62031" variant="document"># DOC-020：原型 A-2——动态业务数据存储、Storage Mapping 与 CRUD Runtime 工程实施规范

- **文档编号：** DOC-020
- **文档类型：** 核心技术原型实施规范
- **所属阶段：** A-2
- **文档状态：** 工程实施基线
- **规范版本：** 1.0.0
- **依赖文档：** DOC-018、A-1《定义契约与动态数据运行时基础工程实施包》
- **目标读者：** AI 编码模型、后端开发人员、架构审查人员、测试人员
- **主要技术栈：** C# / .NET 10 LTS、ASP.NET Core、PostgreSQL 16+、Npgsql
- **前端：** 本阶段不开发业务 UI
- **实施原则：** 契约优先、增量实现、自动化验证、禁止擅自扩大范围

---

## 1. 文档目的

本规范定义低代码平台 A-2 阶段的完整工程实施要求。

A-1 已经建立了平台定义仓库，能够描述 Application、Entity、Field、Relationship 等业务定义，并完成定义保存、版本管理、Schema 校验和语义校验。

A-2 在此基础上建立动态业务数据运行时。

核心目标：

**平台能够根据已经发布的业务定义，在不为每个业务实体编写专用后端代码的情况下，完成业务记录的创建、读取、更新和删除，并保证数据类型、关系、事务、并发和版本的一致性。**

本阶段的最终交付物不是一个销售订单 Demo，而是一套可复用的动态数据运行时。

销售订单只是用于验证通用能力的测试业务。

### 1.1 A-2 完成后的能力

必须具备：

1. 根据 Entity Definition 生成 Storage Mapping。
2. 使用统一数据库结构存储动态业务实体。
3. 动态解析业务字段和业务类型。
4. 动态创建、读取、更新、删除业务记录。
5. 支持字段必填、类型、格式和基础约束校验。
6. 支持 Money、Quantity、Reference 等业务类型。
7. 支持主记录与明细记录的事务性创建。
8. 支持多对多关系记录。
9. 支持乐观并发控制。
10. 支持定义版本与 Storage Mapping 版本绑定。
11. 支持动态索引定义的生成和受控执行。
12. 支持统一审计字段。
13. 提供稳定、语言无关的 REST API。
14. 提供完整的自动化测试。
15. 为 A-3 的 BQM 查询运行时提供稳定的数据访问接口。

### 1.2 本阶段明确不实现的功能

以下功能不属于 A-2：

- BQM 动态查询设计器。
- 复杂跨实体查询。
- 自定义 SQL 查询。
- 任意 SQL 执行。
- 业务规则引擎。
- 复杂表达式执行。
- 状态机。
- 审批流程。
- Operation Runtime。
- 业务事件发布。
- 完整记录级和字段级授权系统。
- 动态 Vue 页面。
- 动态表单和列表。
- AI 自主修改业务定义。
- 自动为所有业务字段创建 PostgreSQL 物理列。
- 每个 Entity 自动创建独立物理表。
- 数据分库分表。
- 分布式事务。
- 完整数据迁移引擎。

注意：A-2 必须保留后续模块需要的接口边界，但不能提前实现这些模块。

---

## 2. 前置条件与工程基线

### 2.1 A-1 前置条件

开始 A-2 前，必须满足：

- A-1 项目可以正常构建。
- PostgreSQL 开发环境可正常启动。
- Application Definition 可以保存和读取。
- Entity Definition 可以保存和读取。
- Field Definition 已有明确类型体系。
- Relationship Definition 已有明确关系结构。
- Definition Version 可以创建和读取。
- JSON Schema Validation 已经可用。
- Semantic Validation 已经可用。
- 定义版本具备稳定 ID 和内容哈希。
- 销售 Demo 定义包可以导入。

A-2 不允许绕过 A-1 定义仓库，自行建立第二套 Entity 或 Field 定义体系。

### 2.2 技术基线

| 项目 | 规定 |
|---|---|
| 后端语言 | C# |
| 运行平台 | .NET 10 LTS |
| Web | ASP.NET Core |
| JSON | System.Text.Json |
| 数据库 | PostgreSQL 16+ |
| 数据访问 | Npgsql |
| 数据库迁移 | 显式 SQL Migration |
| API | REST |
| API 描述 | OpenAPI |
| 测试 | xUnit |
| 集成测试 | Testcontainers |
| 日志 | 结构化日志 |
| 依赖注入 | ASP.NET Core DI |
| 时间 | UTC |
| 主键 | UUID |
| 金额计算 | Decimal |
| 业务定义 | JSON Schema Draft 2020-12 |

允许使用轻量辅助库，但必须说明引入原因。

禁止因为方便而引入大型低代码框架、动态 SQL 框架或未经审查的代码生成引擎。

### 2.3 工程目录扩展

在 A-1 目录基础上增加：

```text
src/backend/
├── Platform.Api/
├── Platform.Application/
├── Platform.Domain/
├── Platform.Infrastructure/
│
└── Modules/
    └── BusinessData/
        ├── BusinessData.Domain/
        │   ├── Records/
        │   ├── Values/
        │   ├── Relationships/
        │   ├── Validation/
        │   └── Storage/
        │
        ├── BusinessData.Application/
        │   ├── Commands/
        │   ├── Queries/
        │   ├── Services/
        │   ├── Contracts/
        │   └── Abstractions/
        │
        ├── BusinessData.Infrastructure/
        │   ├── Persistence/
        │   ├── Repositories/
        │   ├── Mapping/
        │   ├── Indexing/
        │   └── Migrations/
        │
        └── BusinessData.Contracts/
            ├── Requests/
            ├── Responses/
            ├── Diagnostics/
            └── Schemas/

tests/
├── BusinessData.UnitTests/
├── BusinessData.ContractTests/
├── BusinessData.IntegrationTests/
├── BusinessData.SecurityTests/
└── BusinessData.ConformanceTests/

definitions/
└── applications/
    └── sales-demo/
```

目录职责：

- Domain：领域类型和核心规则，不依赖数据库。
- Application：业务数据用例、服务编排和接口定义。
- Infrastructure：PostgreSQL、Npgsql、索引和持久化实现。
- Contracts：稳定的 API 和数据契约。
- API：HTTP 接口，不直接操作 PostgreSQL。
- Tests：独立测试各层行为。

禁止将全部逻辑写在 Controller 中。

---

## 3. 核心架构设计

### 3.1 总体架构

```text
HTTP Request
    |
    v
Platform API
    |
    v
BusinessData Application
    |
    +----------------------+
    |                      |
    v                      v
Definition Resolver   Execution Context
    |                      |
    v                      |
Storage Mapping Resolver  |
    |                      |
    +----------+-----------+
               |
               v
       BusinessData Runtime
               |
      +--------+---------+
      |        |         |
      v        v         v
   Validator Repository Transaction
      |        |         |
      +--------+---------+
               |
               v
          PostgreSQL
```

各模块职责：

#### Definition Resolver

负责读取 A-1 中已经保存的定义。

输入：

- application_id
- entity_id
- definition_version

输出：

- Entity Definition
- Field Definitions
- Relationship Definitions
- Definition Version

不能直接从客户端提交的 JSON 作为正式业务定义执行。

#### Storage Mapping Resolver

负责读取与定义版本绑定的 Storage Mapping。

#### Value Validator

负责业务字段类型和约束验证。

#### Record Repository

负责通用业务记录的持久化。

#### Relationship Repository

负责关系记录的创建、读取和删除。

#### Transaction Manager

负责主从数据写入的原子事务。

#### BusinessData Runtime

负责统一组织上述能力，不允许 API 或其他模块绕过它直接修改业务记录。

---

## 4. 存储架构决策

### 4.1 第一版采用混合存储

第一版必须采用：

**PostgreSQL 共享业务记录表 + JSONB + 关系型系统字段 + 独立关系表。**

不采用每个 Entity 一张物理表的方案。

原因：

1. 新增业务实体不需要执行数据库建表。
2. 新增普通字段不需要执行数据库 DDL。
3. 可以统一开发 Repository。
4. 可以统一实现版本控制。
5. 可以为后续 BQM 建立统一查询入口。
6. 可以降低动态应用创建和发布的复杂度。

同时，不能将所有信息都塞进 JSONB。

以下数据应保留关系型结构：

- 记录 ID。
- Application ID。
- Entity ID。
- 所有权字段。
- 创建人。
- 创建时间。
- 修改人。
- 修改时间。
- 版本号。
- 多对多关系。
- 后续必要的索引投影。

### 4.2 第一版物理存储结构

PostgreSQL 使用以下逻辑 Schema：

```text
platform
definition
business
execution
infrastructure
```

A-2 主要使用：

```text
business.business_record
business.record_relation
business.storage_mapping
business.storage_index
```

其中 Storage Mapping 和索引管理表是否需要持久化，可以根据 A-1 Definition Repository 的实现决定，但必须保证其版本、状态和哈希可追溯。

### 4.3 business_record

Migration 文件：

```text
database/migrations/002_business_record.sql
```

建议结构：

```sql
CREATE TABLE business.business_record
(
    id UUID PRIMARY KEY,

    application_id UUID NOT NULL,
    entity_id UUID NOT NULL,

    owner_department_id UUID NULL,
    owner_user_id UUID NULL,

    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL,

    modified_by UUID NOT NULL,
    modified_at TIMESTAMPTZ NOT NULL,

    version BIGINT NOT NULL DEFAULT 1,

    data JSONB NOT NULL DEFAULT '{}'::jsonb,

    CONSTRAINT ck_business_record_version
        CHECK (version >= 1),

    CONSTRAINT ck_business_record_data_object
        CHECK (jsonb_typeof(data) = 'object')
);
```

索引：

```sql
CREATE INDEX ix_business_record_application_entity
ON business.business_record(application_id, entity_id);

CREATE INDEX ix_business_record_owner_department
ON business.business_record(
    application_id,
    entity_id,
    owner_department_id
);

CREATE INDEX ix_business_record_owner_user
ON business.business_record(
    application_id,
    entity_id,
    owner_user_id
);
```

注意：

- `created_by` 和 `modified_by` 必须由服务端 Execution Context 提供。
- 不允许客户端指定或修改这些系统字段。
- `owner_department_id` 和 `owner_user_id` 是数据归属信息，不等同于当前操作用户或当前激活部门。
- 系统字段不允许作为普通动态 JSONB 字段写入。
- `application_id`、`entity_id` 必须与定义仓库中的真实定义身份建立受控关联。
- 如果 A-1 已有稳定的 Definition ID 数据库外键，必须使用真实外键或等效完整性约束，不得重复创建第二套身份映射。

第一版不强制启用 PostgreSQL RLS。授权系统将在后续阶段统一建设，但 Repository 必须保留统一数据访问上下文接口。

### 4.4 record_relation

Migration 文件：

```text
database/migrations/003_record_relation.sql
```

建议结构：

```sql
CREATE TABLE business.record_relation
(
    id UUID PRIMARY KEY,

    application_id UUID NOT NULL,
    relationship_id UUID NOT NULL,

    source_record_id UUID NOT NULL,
    target_record_id UUID NOT NULL,

    created_at TIMESTAMPTZ NOT NULL,

    CONSTRAINT uq_record_relation
        UNIQUE (
            relationship_id,
            source_record_id,
            target_record_id
        ),

    CONSTRAINT fk_record_relation_source
        FOREIGN KEY (source_record_id)
        REFERENCES business.business_record(id),

    CONSTRAINT fk_record_relation_target
        FOREIGN KEY (target_record_id)
        REFERENCES business.business_record(id)
);
```

索引：

```sql
CREATE INDEX ix_record_relation_source
ON business.record_relation(
    relationship_id,
    source_record_id
);

CREATE INDEX ix_record_relation_target
ON business.record_relation(
    relationship_id,
    target_record_id
);
```

要求：

- 关系必须来自 Relationship Definition。
- 创建关系前验证两个记录均存在。
- 验证记录所属 Application 和 Entity 符合关系定义。
- 不允许客户端指定 relationship_id 之外的任意关系操作。
- 禁止跨应用引用，除非未来正式定义跨应用关系能力。
- 关系删除策略由 Relationship Definition 决定。

重要：数据库外键只能保证记录 ID 存在，不能替代运行时对 Application、Entity 和 Relationship 语义的验证。

### 4.5 主从明细存储

主从明细使用独立业务记录。

例如：

```text
SalesOrder
    |
    +--- SalesOrderItem 1
    |
    +--- SalesOrderItem 2
    |
    +--- SalesOrderItem 3
```

SalesOrderItem 使用独立 Entity Definition。

订单明细必须包含指向订单的 Reference 字段或通过关系定义建立对应关系。

不得把明细数组直接存入 SalesOrder 的 JSONB 中作为唯一数据来源。

主从明细聚合写入仅是 API 输入组织方式，底层仍然是多个独立记录。

---

## 5. Storage Mapping 契约

### 5.1 定位

Storage Mapping 是业务定义到物理存储的编译产物。

它不是用户配置的 SQL，也不是业务 Entity Definition 本身。

它负责：

- 业务字段到 JSONB 路径的映射。
- 业务字段到投影列的映射。
- 关系映射。
- 索引定义。
- 物理存储版本。
- 数据兼容性。
- 运行时字段解析。

Storage Mapping 由平台生成，用户和 AI 不得直接提交物理数据库表名、列名或 SQL。

### 5.2 Storage Strategy

第一版支持：

| Strategy | 含义 | 实现要求 |
|---|---|---|
| system_column | 系统物理列 | 仅平台固定字段 |
| jsonb | JSONB 字段 | 第一版动态字段默认策略 |
| indexed_projection | 关系型索引投影 | 第一版仅允许有限字段 |
| relation_table | 独立关系表 | 多对多关系 |

第一版暂不实现：

- 独立 Entity Table。
- 自定义 SQL View。
- 任意 JSON Path。
- 任意数据库列映射。
- 分区表自动创建。
- 外部数据源映射。

### 5.3 Storage Mapping JSON 示例

```json
{
  "mapping_id": "sales_order_storage",
  "mapping_version": 1,
  "entity_id": "sales_order",
  "application_id": "sales_demo",
  "definition_version": 1,
  "mapping_schema_version": "1.0.0",
  "storage_model": "shared_record_table",
  "record_table_id": "business_record",
  "fields": {
    "order_no": {
      "field_id": "order_no",
      "logical_type": "string",
      "strategy": "jsonb",
      "json_path": ["order_no"]
    },
    "order_date": {
      "field_id": "order_date",
      "logical_type": "date",
      "strategy": "jsonb",
      "json_path": ["order_date"]
    },
    "customer_id": {
      "field_id": "customer_id",
      "logical_type": "reference",
      "strategy": "jsonb",
      "json_path": ["customer_id"],
      "reference_entity_id": "customer"
    },
    "total_amount": {
      "field_id": "total_amount",
      "logical_type": "money",
      "strategy": "jsonb",
      "json_path": ["total_amount"]
    }
  },
  "relationships": [],
  "indexes": [],
  "compatibility": {
    "readable": true,
    "writable": true
  },
  "mapping_hash": "generated-by-platform"
}
```

上述内容是契约示意。正式实现中必须使用稳定的 UUID 或 A-1 中已经确定的稳定 Definition ID，不能混用展示名称和临时字符串 ID。

### 5.4 Mapping 必须绑定定义版本

每个 Mapping 必须记录：

- mapping_id
- mapping_version
- entity_id
- application_id
- definition_version
- mapping_schema_version
- mapping_hash
- created_at
- compiler_version
- status

同一 Entity 的不同定义版本可以生成不同 Mapping 版本。

禁止在已有 Mapping 上直接覆盖字段路径或物理策略。

### 5.5 Mapping Compiler

定义接口：

```csharp
public interface IStorageMappingCompiler
{
    Task<StorageMappingCompilationResult> CompileAsync(
        StorageMappingCompilationContext context,
        CancellationToken cancellationToken);
}
```

编译输入：

- Entity Definition。
- Field Definitions。
- Relationship Definitions。
- Field Type Registry。
- Storage Policy。
- 目标数据库能力描述。
- 编译器版本。

编译输出：

- Storage Mapping。
- Index Plan。
- Constraint Plan。
- Diagnostics。
- Mapping Hash。

编译规则：

1. 每个字段必须有合法的 Field Type。
2. 系统字段不得作为动态字段处理。
3. Reference 必须能解析目标 Entity。
4. 多对多必须使用关系表策略。
5. 不允许字段路径冲突。
6. 不允许未注册的存储策略。
7. 索引字段必须符合类型要求。
8. Mapping 必须与 Entity Definition 版本绑定。
9. 未知字段类型必须报错。
10. 编译器不得执行任意用户 SQL。

Mapping Compiler 必须是可重复执行的纯编译过程：相同输入和相同编译器版本产生相同 Mapping 内容和 Hash。

---

## 6. 字段类型和 JSON 序列化规范

### 6.1 第一版支持类型

必须支持：

```text
string
integer
decimal
boolean
date
datetime
uuid
enum
money
quantity
reference
phone
email
file
array
object
```

具体字段类型定义沿用 A-1 Type Registry。

不允许在 A-2 中重新发明第二套字段类型系统。

### 6.2 序列化统一原则

- JSON 属性名称使用稳定 field_id 或 A-1 明确确定的字段 code。
- 不使用中文显示名称作为 JSON Key。
- JSON 对象必须保持可扩展。
- 未知字段默认拒绝。
- 系统字段不能出现在业务 data 中。
- 字段缺失和显式 null 必须区分。
- Decimal、Money 和 Quantity 必须避免二进制浮点精度损失。
- Date 与 DateTime 必须使用不同语义。

### 6.3 Money

JSON：

```json
{
  "amount": "1250.50",
  "currency": "CNY"
}
```

约束：

- amount 使用规范化十进制字符串。
- currency 使用合法币种代码。
- 精度由 Money Type Definition 决定。
- 不允许无声舍入。
- 舍入模式必须明确。
- 不允许不同币种自动相加。

### 6.4 Quantity

JSON：

```json
{
  "value": "12.500",
  "unit": "kg"
}
```

约束：

- value 使用规范化十进制字符串。
- unit 必须来自合法单位定义或受控单位注册表。
- 单位维度必须兼容。
- 不允许将质量单位与长度单位直接相加。
- 第一版不实现复杂自动单位换算，但必须保证单位语义不丢失。

### 6.5 Reference

第一版建议 JSON 表示：

```json
"customer_id": "00000000-0000-0000-0000-000000000001"
```

Reference Definition 必须明确：

- target_application_id
- target_entity_id
- cardinality
- nullable
- delete_policy

写入时必须验证：

1. 目标记录存在。
2. 目标记录属于指定 Application。
3. 目标记录属于指定 Entity。
4. 当前关系允许引用。
5. 删除策略和引用约束符合定义。

Reference 不等于普通 UUID。

### 6.6 FileRef

文件字段只保存文件引用：

```json
{
  "file_id": "00000000-0000-0000-0000-000000000002",
  "file_name": "contract.pdf",
  "media_type": "application/pdf",
  "size": 102400
}
```

A-2 不负责上传、下载和文件存储服务。

FileRef 的真实性验证可以通过文件服务接口预留，但不能允许客户端伪造文件拥有权。

### 6.7 Null 与 Missing

必须明确：

- Missing：请求中没有这个字段。
- Null：请求明确传入 null。
- Value：请求传入有效值。

创建操作：

- Missing：使用默认值或按必填规则拒绝。
- Null：根据 nullable 规则决定是否接受。
- Value：执行类型和约束校验。

更新操作：

- Missing：保持原值。
- Null：清空字段，仅在允许 nullable 时执行。
- Value：替换字段值。

不得把 Missing 和 Null 统一转换成 C# null。

### 6.8 数值精度

禁止直接使用 C# double 作为金额和精确数量的计算类型。

使用 decimal。

对于 JSON 序列化和数据库 JSONB：

- 统一采用规范化十进制字符串。
- 不依赖 JavaScript Number 保存金额精度。
- 不允许 NaN 和 Infinity。
- 精度、最大值、最小值和舍入策略明确。

---

## 7. Field Type Registry 与 Value Validator

### 7.1 统一接口

沿用 A-1 的接口思想：

```csharp
public interface IFieldTypeDefinition
{
    string TypeId { get; }

    string Version { get; }

    JsonElement GetValueSchema();

    ValidationResult ValidateValue(
        JsonElement value,
        FieldValidationContext context);
}
```

可以增加专门的序列化能力，但必须保持接口职责清晰。

建议：

```csharp
public interface IFieldValueSerializer
{
    JsonElement Serialize(object value);

    object? Deserialize(
        JsonElement value,
        Type targetType);
}
```

### 7.2 Value Validator

统一入口：

```csharp
public interface IBusinessValueValidator
{
    ValidationResult Validate(
        EntityDefinition entity,
        JsonElement data,
        ValidationMode mode);
}
```

ValidationMode：

```text
Create
Update
```

必须验证：

- 字段存在。
- 字段类型。
- 必填。
- Nullable。
- 默认值。
- 长度。
- 数值范围。
- 枚举值。
- 字符串格式。
- Money 币种和精度。
- Quantity 数值和单位。
- Reference 结构和目标定义。

### 7.3 默认值

默认值应用规则：

- 仅创建阶段应用。
- 不得在读取阶段自动修改数据。
- 不得在普通更新阶段自动重置未传入字段。
- 默认值本身必须通过字段类型校验。
- 默认值不合法时，定义校验阶段应拒绝发布。

### 7.4 系统字段保护

以下字段由平台维护：

```text
id
application_id
entity_id
owner_department_id
owner_user_id
created_by
created_at
modified_by
modified_at
version
```

这些字段不允许作为普通业务字段写入 JSONB。

客户端不能通过请求体伪造：

- created_by
- created_at
- modified_by
- modified_at
- version

owner_department_id 和 owner_user_id 的赋值必须由服务端上下文及受控接口决定，不得直接信任客户端。

---

## 8. CRUD Runtime

### 8.1 核心接口

业务数据 Runtime 必须提供统一接口。

```csharp
public interface IBusinessDataRuntime
{
    Task<RecordResult> CreateAsync(
        CreateRecordCommand command,
        CancellationToken cancellationToken);

    Task<RecordResult> GetAsync(
        GetRecordQuery query,
        CancellationToken cancellationToken);

    Task<RecordResult> UpdateAsync(
        UpdateRecordCommand command,
        CancellationToken cancellationToken);

    Task DeleteAsync(
        DeleteRecordCommand command,
        CancellationToken cancellationToken);
}
```

内部 Repository：

```csharp
public interface IBusinessRecordRepository
{
    Task<BusinessRecord?> GetAsync(
        RecordIdentity identity,
        CancellationToken cancellationToken);

    Task InsertAsync(
        BusinessRecord record,
        IDbTransaction transaction,
        CancellationToken cancellationToken);

    Task<bool> UpdateAsync(
        BusinessRecord record,
        long expectedVersion,
        IDbTransaction transaction,
        CancellationToken cancellationToken);

    Task DeleteAsync(
        RecordIdentity identity,
        long expectedVersion,
        IDbTransaction transaction,
        CancellationToken cancellationToken);
}
```

Repository 不允许暴露任意 SQL 字符串给上层业务模块。

### 8.2 Create

处理顺序：

1. 验证 Application 和 Entity 存在。
2. 获取当前定义版本。
3. 获取对应 Storage Mapping。
4. 验证 Execution Context。
5. 验证请求字段。
6. 应用创建默认值。
7. 执行类型校验。
8. 执行 Reference 校验。
9. 分配记录 UUID。
10. 设置系统字段。
11. 构建业务记录。
12. 保存数据库。
13. 返回记录和版本号。

### 8.3 Get

读取必须使用完整 RecordIdentity：

```csharp
public sealed record RecordIdentity(
    Guid ApplicationId,
    Guid EntityId,
    Guid RecordId);
```

不能只依赖 record_id 查询并假设其所属 Entity。

返回结果必须验证：

- Application 一致。
- Entity 一致。
- 记录存在。
- 定义版本可兼容。
- 当前请求具备必要读取上下文。

A-2 的完整授权策略留待后续模块，但不能设计成 Repository 无法接收授权上下文。

### 8.4 Update

更新必须：

1. 获取记录。
2. 获取对应定义和 Mapping。
3. 验证 If-Match 或 expected_version。
4. 解析 Patch 字段。
5. 区分 Missing、Null 和 Value。
6. 校验新数据。
7. 更新 modified_by。
8. 更新 modified_at。
9. version + 1。
10. 使用原子条件更新。

更新必须使用乐观锁。

### 8.5 Delete

第一版默认使用 Soft Delete。

在 business_record 中增加：

```sql
ALTER TABLE business.business_record
ADD COLUMN deleted_at TIMESTAMPTZ NULL,
ADD COLUMN deleted_by UUID NULL;
```

删除策略：

- 普通查询默认排除已删除记录。
- 删除必须检查 expected_version。
- 删除必须写入审计信息。
- 不能因为软删除就跳过引用完整性检查。
- 不能将软删除当作业务撤销。
- 不能默认物理删除关联明细。

物理删除不属于普通 CRUD API。

对于订单、库存、财务等具有业务事实属性的记录，正式应用应通过后续 Operation Runtime 实现撤销、关闭或作废，而不是简单删除。

---

## 9. CRUD REST API 契约

### 9.1 基础路径

```text
/api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records
```

使用 code 仅作为 API 路由标识。服务端必须解析为稳定 ID，并校验定义状态。

### 9.2 Create

```http
POST /api/v1/runtime/applications/sales_demo/entities/customer/records
Content-Type: application/json
```

请求：

```json
{
  "data": {
    "customer_code": "C0001",
    "name": "示例客户",
    "contact_phone": "13800000000"
  }
}
```

响应：

```json
{
  "id": "00000000-0000-0000-0000-000000000001",
  "entity_id": "customer",
  "version": 1,
  "data": {
    "customer_code": "C0001",
    "name": "示例客户",
    "contact_phone": "13800000000"
  },
  "system": {
    "created_at": "2026-12-26T08:00:00Z",
    "modified_at": "2026-12-26T08:00:00Z"
  }
}
```

实际响应中的 entity_id 必须使用稳定 ID，示例中的字符串仅用于阅读。

成功状态码：201。

### 9.3 Get

```http
GET /api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId}
```

成功状态码：200。

不存在：404。

无权访问：403 或按统一安全策略返回不暴露资源存在性的 404。

### 9.4 Update

```http
PATCH /api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId}
If-Match: "1"
Content-Type: application/json
```

请求：

```json
{
  "data": {
    "name": "修改后的客户名称"
  }
}
```

成功响应：

```json
{
  "id": "00000000-0000-0000-0000-000000000001",
  "version": 2,
  "data": {
    "customer_code": "C0001",
    "name": "修改后的客户名称",
    "contact_phone": "13800000000"
  }
}
```

版本冲突：

```http
409 Conflict
```

```json
{
  "code": "RECORD_VERSION_CONFLICT",
  "message": "记录已被其他用户修改，请重新读取后再操作"
}
```

如果 If-Match 缺失：

```http
428 Precondition Required
```

### 9.5 Delete

```http
DELETE /api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId}
If-Match: "2"
```

默认软删除。

成功状态码：204。

### 9.6 错误响应

统一采用：

```json
{
  "code": "FIELD_VALUE_INVALID",
  "message": "字段值不符合定义要求",
  "diagnostics": [
    {
      "code": "FIELD_VALUE_OUT_OF_RANGE",
      "severity": "error",
      "definition_id": "customer",
      "path": "data.customer_code",
      "message": "字段值超出允许范围"
    }
  ],
  "correlation_id": "00000000-0000-0000-0000-000000000003"
}
```

错误 code 必须稳定。

不得让客户端依赖中文 message 判断业务行为。

---

## 10. 主从明细与事务写入

### 10.1 聚合写入目标

A-2 必须支持一次请求创建主记录和多个明细记录，并保证原子性。

示例：

```http
POST /api/v1/runtime/applications/sales_demo/entities/sales_order/records
```

请求：

```json
{
  "data": {
    "order_no": "SO-20261226-001",
    "customer_id": "00000000-0000-0000-0000-000000000001"
  },
  "children": {
    "order_items": [
      {
        "product_id": "00000000-0000-0000-0000-000000000002",
        "quantity": {
          "value": "2",
          "unit": "piece"
        },
        "unit_price": {
          "amount": "100.00",
          "currency": "CNY"
        }
      }
    ]
  }
}
```

children 中的 key 必须解析为正式 Relationship Definition 或其稳定 code，不能接受任意 Entity 名称。

### 10.2 处理顺序

1. 解析主 Entity。
2. 解析主 Entity Definition。
3. 获取主 Entity Mapping。
4. 解析子关系定义。
5. 解析子 Entity Definition。
6. 校验所有主表输入。
7. 校验所有明细输入。
8. 验证 Reference。
9. 开启数据库事务。
10. 创建主记录。
11. 创建所有明细记录。
12. 建立关系。
13. 更新必要的系统字段。
14. 提交事务。
15. 返回主记录和明细记录 ID。

任意步骤失败，必须回滚整个事务。

### 10.3 聚合一致性边界

A-2 只支持简单主从写入。

暂不实现：

- 多层任意嵌套聚合。
- 任意跨聚合级联修改。
- 多数据库事务。
- 跨服务事务。
- Saga。

聚合写入深度第一版限制为主记录 + 一层明细。

### 10.4 事务接口

```csharp
public interface IBusinessTransactionManager
{
    Task<T> ExecuteAsync<T>(
        Func<IBusinessTransaction, Task<T>> operation,
        CancellationToken cancellationToken);
}
```

具体接口可根据 Npgsql 事务封装调整，但不能让上层业务代码自行拼接事务控制。

所有参与同一原子操作的 Repository 必须使用同一个事务对象。

---

## 11. Relationship 与删除约束

### 11.1 支持关系类型

沿用 A-1：

- one_to_one
- one_to_many
- many_to_one
- many_to_many

### 11.2 一对多

通过主从引用字段实现。

例如：

```text
SalesOrder
    |
    +--- SalesOrderItem.sales_order_id
```

字段映射必须来自 Relationship Definition。

### 11.3 多对多

通过 business.record_relation 实现。

必须验证：

- 源记录 Entity。
- 目标记录 Entity。
- Application 一致。
- Relationship Definition 有效。
- 不重复建立相同关系。

### 11.4 删除策略

第一版支持：

```text
restrict
cascade
set_null
soft_delete
```

默认：

```text
restrict
```

规则：

- restrict：被引用时拒绝删除。
- cascade：只允许定义明确声明的级联行为，并在同一事务中执行。
- set_null：目标字段必须允许为空。
- soft_delete：按明确的关系策略标记删除。

不得将 cascade 作为默认行为。

---

## 12. 并发控制

### 12.1 乐观锁

所有可更新记录必须具有 version。

更新 SQL：

```sql
UPDATE business.business_record
SET
    data = @data,
    modified_by = @modified_by,
    modified_at = @modified_at,
    version = version + 1
WHERE
    id = @record_id
    AND application_id = @application_id
    AND entity_id = @entity_id
    AND version = @expected_version
    AND deleted_at IS NULL;
```

受影响行数：

- 1：成功。
- 0：需要区分记录不存在、已删除或版本冲突。

不能将所有情况都错误地返回 500。

### 12.2 版本要求

- Create：version = 1。
- Update：version + 1。
- Delete：执行软删除时 version + 1。
- Read：返回当前 version。
- Update/Delete：必须提供 expected_version。

### 12.3 并发测试

必须测试：

两个客户端同时读取 version=1。

客户端 A 更新成功，version=2。

客户端 B 使用 version=1 更新，必须得到 409。

不能覆盖 A 的修改。

---

## 13. 动态索引管理

### 13.1 第一版索引范围

必须支持：

- Entity 定位索引。
- 所有权字段索引。
- 系统字段索引。
- 指定唯一字段索引。
- 少量 JSONB 表达式索引。

暂不支持：

- 用户任意 SQL 索引。
- 任意 PostgreSQL 函数索引。
- GIN 索引自动调优。
- 自动索引推荐 AI。
- 在线索引重建管理平台。

### 13.2 Index Definition

示例：

```json
{
  "index_id": "customer_code_unique",
  "entity_id": "customer",
  "name": "客户编码唯一索引",
  "fields": [
    "customer_code"
  ],
  "index_type": "btree",
  "unique": true,
  "scope": "entity"
}
```

Index Definition 必须引用正式 Field ID。

不接受客户端提交：

- table_name
- column_name
- sql
- where_clause
- function_expression

### 13.3 SQL 生成

由平台内部 Index Compiler 生成 SQL。

示例：

```sql
CREATE UNIQUE INDEX ix_customer_code
ON business.business_record(
    (data ->> 'customer_code')
)
WHERE entity_id = '实际的客户Entity UUID'
  AND deleted_at IS NULL;
```

必须注意：

- entity_id 必须是实际 UUID。
- JSON Path 必须来自可信 Mapping。
- 标识符必须由内部规则生成。
- 所有标识符必须经过白名单校验。
- 唯一索引创建前必须检测已有重复数据。
- 创建失败必须记录诊断。
- 不能因为索引失败而谎报索引已经生效。

### 13.4 索引预算

第一版采用简单预算：

- 每个 Entity 默认不自动创建业务字段索引。
- 只有显式声明的字段才创建。
- 唯一索引数量设定合理上限。
- 索引数量和创建状态可查询。
- 索引创建失败不允许静默忽略。

具体上限由项目配置决定，并在 README 中记录。

---

## 14. Storage Mapping 与定义版本兼容

### 14.1 基本原则

业务定义版本和 Mapping 版本必须分别管理。

示例：

```text
Customer Definition v1
    |
    +--- Storage Mapping v1

Customer Definition v2
    |
    +--- Storage Mapping v2
```

不能因为 Definition 更新就自动覆盖已有 Mapping。

### 14.2 第一版版本策略

A-2 采用以下简化规则：

- 运行时记录创建时绑定 Entity 的定义版本。
- Mapping 必须绑定该定义版本。
- 已发布 Mapping 不可原地修改。
- 旧版本记录必须可以读取。
- 对不兼容的新版本写入默认拒绝，直到完成后续迁移或兼容性验证。

### 14.3 允许的兼容变化

第一版可以支持：

- 新增可选字段。
- 新增具有合法默认值的字段。
- 修改字段显示名称。
- 调整描述。

以下变化必须拒绝或标记为需要迁移：

- 删除已使用字段。
- 修改字段类型。
- 修改 Reference 目标 Entity。
- 修改字段存储策略。
- 修改唯一约束。
- 修改不可空约束。
- 修改关系基数。

A-2 不实现完整数据迁移，但必须能检测并报告这些不兼容变化。

---

## 15. Execution Context 与安全边界

### 15.1 Execution Context

数据运行时必须接收服务端构建的上下文。

```csharp
public sealed class BusinessExecutionContext
{
    public Guid ExecutionId { get; init; }

    public Guid PrincipalId { get; init; }

    public Guid InitiatorId { get; init; }

    public Guid? CurrentDepartmentId { get; init; }

    public string Source { get; init; } = "";

    public string CorrelationId { get; init; } = "";

    public string ApplicationReleaseId { get; init; } = "";
}
```

第一版可以使用简化的身份实现，但不能把客户端传入的 user_id 或 department_id 直接当作可信上下文。

### 15.2 安全要求

必须做到：

1. 参数化 SQL。
2. 不接受客户端表名。
3. 不接受客户端列名。
4. 不接受客户端 JSON Path。
5. 不接受客户端 SQL。
6. 不接受客户端伪造系统字段。
7. 不允许跨 Application 读取记录。
8. 不允许跨 Entity 读取记录。
9. 不允许通过 Reference 绕过目标实体校验。
10. 对请求大小、字段数量和集合大小设定上限。

A-2 的授权能力是最小安全边界，不等于完整 Authorization Runtime。

后续 A-3 将接入统一记录范围和字段授权体系。

---

## 16. 错误码规范

必须使用稳定错误码。

### 16.1 定义错误

```text
APPLICATION_NOT_FOUND
ENTITY_DEFINITION_NOT_FOUND
ENTITY_DEFINITION_NOT_PUBLISHED
STORAGE_MAPPING_NOT_FOUND
STORAGE_MAPPING_VERSION_MISMATCH
STORAGE_MAPPING_INVALID
```

### 16.2 字段错误

```text
UNKNOWN_FIELD
SYSTEM_FIELD_WRITE_FORBIDDEN
FIELD_REQUIRED
FIELD_NULL_NOT_ALLOWED
FIELD_TYPE_MISMATCH
FIELD_VALUE_OUT_OF_RANGE
FIELD_VALUE_INVALID
FIELD_FORMAT_INVALID
```

### 16.3 Reference 错误

```text
REFERENCE_TARGET_NOT_FOUND
REFERENCE_TARGET_ENTITY_MISMATCH
REFERENCE_TARGET_APPLICATION_MISMATCH
REFERENCE_INVALID
RELATIONSHIP_NOT_FOUND
RELATIONSHIP_CARDINALITY_VIOLATION
RELATIONSHIP_DUPLICATE
```

### 16.4 记录错误

```text
RECORD_NOT_FOUND
RECORD_ALREADY_DELETED
RECORD_VERSION_CONFLICT
RECORD_DELETE_RESTRICTED
RECORD_APPLICATION_MISMATCH
RECORD_ENTITY_MISMATCH
```

### 16.5 事务与系统错误

```text
TRANSACTION_FAILED
TRANSACTION_ROLLBACK_FAILED
STORAGE_OPERATION_FAILED
INDEX_CREATION_FAILED
DATABASE_UNAVAILABLE
REQUEST_SIZE_EXCEEDED
```

错误响应必须统一使用 A-1 Diagnostic 格式。

---

## 17. 测试规范

### 17.1 Unit Tests

必须覆盖：

- Mapping Compiler。
- Field Type Registry。
- Value Validator。
- Decimal 序列化。
- Money 校验。
- Quantity 校验。
- Reference 校验逻辑。
- Missing 与 Null。
- 默认值。
- 系统字段保护。
- Delete Policy。

### 17.2 Contract Tests

必须覆盖：

- Storage Mapping Schema。
- Create Request Schema。
- Update Request Schema。
- Record Response Schema。
- Diagnostic Schema。
- JSON 往返。
- 中文字符。
- 日期和时间。
- UUID。
- 大数值。
- Decimal 精度。
- 数组顺序。
- 未知字段拒绝。

### 17.3 Integration Tests

使用真实 PostgreSQL Testcontainers。

必须覆盖：

- Migration 执行。
- Create。
- Get。
- Update。
- Delete。
- 主从事务。
- Reference。
- Many-to-many。
- 乐观锁。
- 软删除。
- 唯一索引。
- 索引失败。
- 事务回滚。

禁止用 SQLite 代替 PostgreSQL 集成测试。

### 17.4 Security Tests

必须覆盖：

- SQL 注入字符串。
- 伪造系统字段。
- 跨 Entity 访问。
- 跨 Application 访问。
- 无效 Reference。
- 任意表名注入。
- 任意 JSON Path 注入。
- 超大 JSON 请求。
- 非法字段类型。
- 通过软删除记录访问接口绕过过滤。

### 17.5 测试编号

建议编号：

```text
A2-SM-001 ~ A2-SM-020    Storage Mapping
A2-VT-001 ~ A2-VT-030    Value Type
A2-CR-001 ~ A2-CR-030    CRUD
A2-RL-001 ~ A2-RL-020    Relationship
A2-TX-001 ~ A2-TX-020    Transaction
A2-CC-001 ~ A2-CC-015    Concurrency
A2-IDX-001 ~ A2-IDX-015   Index
A2-SEC-001 ~ A2-SEC-020   Security
```

测试报告必须包含：

- 测试编号。
- 测试目的。
- 输入。
- 预期结果。
- 实际结果。
- 是否通过。
- 失败原因。

---

## 18. AI 编码任务拆分

本章是直接交给 AI 编码模型执行的任务列表。

**强制要求：每次只执行一个任务。任务完成后必须先测试和审查，再执行下一个任务。**

AI 不得自行跳过任务、改变依赖关系或同时重构其他模块。

### A2-00：项目现状检查

目标：

检查 A-1 当前工程状态，确认 A-2 的前置条件。

必须完成：

- 检查项目目录。
- 检查已有 Definition Schema。
- 检查 Entity/Field/Relationship 实现。
- 检查 Repository。
- 检查 PostgreSQL Migration。
- 检查测试项目。
- 检查现有 API 契约。

交付：

```text
tasks/active/A2-00-project-assessment.md
```

不得修改现有业务代码。

验收：

提交现状报告，列出已完成、缺失、冲突和风险。

### A2-01：建立 BusinessData 模块骨架

目标：

建立独立 BusinessData 模块。

允许修改：

```text
src/backend/Modules/BusinessData/
```

必须完成：

- Domain 项目。
- Application 项目。
- Infrastructure 项目。
- Contracts 项目。
- 项目引用关系。
- DI 注册。
- 基础单元测试。

禁止：

- 实现完整 CRUD。
- 修改 A-1 Definition 模型。
- 引入新的数据库访问框架。

验收：

所有项目构建成功，模块依赖方向符合规范。

### A2-02：定义 Storage Mapping Schema

目标：

建立 Storage Mapping 的正式 JSON Schema。

必须支持：

- Mapping Identity。
- Definition Version。
- Field Mapping。
- Relationship Mapping。
- Index Definition。
- Compatibility。
- Mapping Hash。

交付：

```text
docs/contracts/schemas/storage-mapping.schema.json
```

以及样例文件。

验收：

正确样例通过，不合法策略和字段映射失败。

### A2-03：实现 Storage Mapping Domain Model

目标：

建立 Mapping 的 C# 类型。

必须实现：

- StorageMapping。
- FieldStorageMapping。
- RelationshipStorageMapping。
- IndexDefinition。
- MappingCompilationResult。
- MappingDiagnostic。

验收：

JSON Schema 与 C# 类型能够正确往返序列化。

### A2-04：实现 Storage Mapping Compiler

目标：

从 A-1 Entity/Field/Relationship Definition 生成 Mapping。

必须完成：

- 字段类型解析。
- JSONB 默认策略。
- Reference Mapping。
- Many-to-many Mapping。
- 索引定义解析。
- 不支持策略拒绝。
- Mapping Hash 生成。

验收：

相同输入产生相同 Mapping Hash。

### A2-05：实现 PostgreSQL Migration

目标：

建立 A-2 物理数据库结构。

必须创建：

- business schema。
- business_record。
- record_relation。
- 必要索引。
- 软删除字段。
- 相关完整性约束。

验收：

空数据库可以从 Migration 001 连续执行至 A-2 最新版本。

重复启动不能造成错误的重复迁移。

### A2-06：实现 Field Type Registry

目标：

复用 A-1 字段类型定义，完善 A-2 运行时序列化。

必须实现：

- String。
- Integer。
- Decimal。
- Boolean。
- Date。
- DateTime。
- UUID。
- Enum。
- Money。
- Quantity。
- Reference。
- Phone。
- Email。
- File。
- Array。
- Object。

验收：

所有字段类型均有 Unit Tests。

### A2-07：实现 Value Validator

目标：

实现 Create 和 Update 两种字段校验模式。

必须完成：

- Required。
- Nullable。
- Missing。
- Null。
- 默认值。
- 长度。
- 数值范围。
- 枚举。
- 格式。
- Money。
- Quantity。
- Reference 基础结构。

验收：

所有非法输入均返回稳定 Diagnostic。

### A2-08：实现 Record Repository

目标：

建立统一的 PostgreSQL 数据访问层。

必须完成：

- Insert。
- Get。
- Update。
- Soft Delete。
- System Fields。
- Version。
- Application/Entity 过滤。
- 参数化 SQL。

禁止：

- Repository 接受客户端 SQL。
- 直接暴露数据库连接给 Controller。
- 使用动态表名。

验收：

Integration Tests 全部通过。

### A2-09：实现 Relationship Repository

目标：

支持关系记录。

必须完成：

- One-to-many 引用验证。
- Many-to-one 引用验证。
- Many-to-many 创建。
- Many-to-many 删除。
- 重复关系检测。
- 目标 Entity 检查。
- 跨 Application 拒绝。

验收：

Relationship Tests 全部通过。

### A2-10：实现 BusinessData Runtime

目标：

将 Definition Resolver、Mapping Resolver、Validator 和 Repository 组合为统一运行时。

必须完成：

- Create。
- Get。
- Update。
- Delete。
- Execution Context。
- 统一 Diagnostic。
- Mapping Version 检查。

验收：

不直接调用 Repository 的 API 也能通过 Runtime 完成基本 CRUD。

### A2-11：实现乐观锁

目标：

实现 If-Match 和 Version。

必须完成：

- Create 初始版本。
- Get 返回版本。
- Update 版本检查。
- Delete 版本检查。
- 409 冲突响应。
- 428 缺失版本响应。

验收：

双客户端并发测试通过。

### A2-12：实现聚合写入

目标：

实现主记录 + 一层明细记录的事务性创建。

必须完成：

- Relationship 解析。
- 主记录校验。
- 明细校验。
- Reference 校验。
- 事务。
- 全部成功提交。
- 任意失败全部回滚。

验收：

故意制造一个明细校验错误，确认主记录和其他明细均未写入。

### A2-13：实现 Index Compiler

目标：

将 Index Definition 转换为受控 PostgreSQL 索引操作。

必须完成：

- 字段 ID 解析。
- JSONB 路径解析。
- 索引名称生成。
- 唯一索引重复数据检测。
- 索引创建。
- 创建失败诊断。
- 索引状态记录。

禁止：

- 任意 SQL。
- 任意函数。
- 任意表名。
- 任意 WHERE 子句。

验收：

无效 Index Definition 无法执行 DDL。

### A2-14：实现 Runtime API

目标：

提供 REST API。

必须完成：

- Create。
- Get。
- Update。
- Delete。
- 聚合创建。
- 统一错误格式。
- OpenAPI。
- If-Match。

验收：

HTTP Integration Tests 全部通过。

### A2-15：销售定义包完整验收

目标：

使用 A-1 的销售定义包验证整个 A-2。

必须创建：

- Customer。
- Product。
- SalesOrder。
- SalesOrderItem。

测试：

- 创建客户。
- 创建商品。
- 创建订单。
- 创建订单明细。
- 读取订单。
- 修改订单。
- 修改订单明细。
- 软删除客户。
- 删除被引用记录。
- 并发更新订单。
- 主从事务回滚。

验收：

不需要编写任何销售订单专用后端 Repository。

### A2-16：自动化回归和文档

目标：

完成 A-2 发布候选版本。

必须交付：

- 自动化测试报告。
- API 文档。
- Schema 文档。
- Migration 说明。
- 架构说明。
- 已知限制。
- 未完成项。
- A-3 接口依赖清单。

验收：

从空数据库开始，按照 README 可以完整复现 A-2。

---

## 19. AI 任务执行通用模板

每次给 AI 编码模型下达任务时，必须采用以下模板。

```text
你正在实施低代码平台 DOC-020（A-2）。

首先阅读：
1. docs/constitution/platform-principles.md
2. docs/constitution/ai-development-rules.md
3. docs/architecture/project-structure.md
4. DOC-020
5. 本任务依赖的已完成任务报告

本次任务编号：
[A2-XX]

任务目标：
[复制对应任务的目标]

允许修改：
[列出允许修改的目录和文件]

禁止修改：
1. 不得修改无关模块。
2. 不得修改 A-1 已有稳定契约，除非任务明确要求。
3. 不得新增未经批准的架构。
4. 不得实现本任务范围之外的功能。
5. 不得直接访问其他模块私有数据库表。
6. 不得使用任意 SQL 或任意代码执行。

实施步骤：
1. 阅读现有实现。
2. 对照规范列出差异。
3. 提交实施计划。
4. 按计划增量修改。
5. 编写测试。
6. 执行全部相关测试。
7. 检查是否破坏已有测试。
8. 提交交付报告。

交付报告必须包括：
- 修改文件。
- 实现功能。
- 接口变化。
- 数据库变化。
- 测试命令。
- 测试结果。
- 未完成项。
- 风险。
- 与 DOC-020 不一致的地方。

未经批准，不得扩大任务范围。
```

---

## 20. A-2 总体验收标准

A-2 只有全部满足以下条件，才能标记完成。

| 编号 | 验收内容 | 必须通过 |
|---|---|---|
| AC-01 | 项目构建成功 | 是 |
| AC-02 | PostgreSQL Migration 完整 | 是 |
| AC-03 | Storage Mapping Schema 正确 | 是 |
| AC-04 | Mapping Compiler 可用 | 是 |
| AC-05 | 业务字段类型完整 | 是 |
| AC-06 | Decimal 精度无损 | 是 |
| AC-07 | Money 校验正确 | 是 |
| AC-08 | Quantity 校验正确 | 是 |
| AC-09 | Reference 校验正确 | 是 |
| AC-10 | CRUD 完整 | 是 |
| AC-11 | 主从明细事务一致 | 是 |
| AC-12 | 多对多关系正确 | 是 |
| AC-13 | 乐观锁正确 | 是 |
| AC-14 | 软删除正确 | 是 |
| AC-15 | 索引定义安全 | 是 |
| AC-16 | 系统字段不可伪造 | 是 |
| AC-17 | 无任意 SQL 入口 | 是 |
| AC-18 | 自动化测试完整 | 是 |
| AC-19 | 销售定义包通过 | 是 |
| AC-20 | README 可复现 | 是 |

任何一个关键验收失败，都不能将 A-2 标记为完成。

---

## 21. 性能与容量基线

本阶段不要求进行大规模分布式性能优化，但必须避免明显错误的设计。

建议准备以下基准数据：

- 10 个 Entity。
- 每个 Entity 10 个动态字段。
- 总计 100,000 条业务记录。
- 至少一个具有 10,000 条明细的主从场景。
- 包含 Money、Quantity、Reference。
- 包含软删除记录。

测试：

1. 单记录创建。
2. 单记录读取。
3. 单记录更新。
4. 单记录软删除。
5. 主从事务创建。
6. JSONB 字段读取。
7. Reference 验证。
8. 并发更新冲突。

性能指标先作为记录和回归基线，不应在缺乏硬件环境的情况下编造绝对吞吐量承诺。

必须记录：

- CPU。
- 内存。
- 数据库版本。
- 数据规模。
- 测试客户端并发数。
- P50。
- P95。
- P99。
- 错误率。
- 数据库执行时间。

后续 A-3 可以基于这些数据进一步评估查询和索引策略。

---

## 22. A-2 完成后的模块接口

A-2 完成后，必须向后续模块提供稳定接口。

### 22.1 提供给 A-3

```text
IBusinessDataRuntime
IBusinessRecordRepository
IStorageMappingResolver
IFieldTypeRegistry
IBusinessValueValidator
IRecordIdentityResolver
```

A-3 不允许直接访问业务记录表并绕过这些接口。

A-3 需要的数据访问能力应当由后续 Query Repository 或受控 Query Executor 提供，而不是把 CRUD Repository 当成通用查询接口。

### 22.2 提供给 B

```text
IBusinessDataRuntime
IBusinessTransactionManager
IBusinessRecordRepository
IStorageMappingResolver
IBusinessExecutionContext
```

B 的 Operation Runtime 可以在受控事务内调用数据运行时。

但正式业务操作必须经过 Operation Runtime，不得将 CRUD API 作为正式业务行为入口。

### 22.3 提供给 C

C 不直接访问 BusinessData Runtime。

C 的数据请求通过 A-3 的 BQM，业务行为通过 B 的 Operation Runtime。

这样可以保持：

```text
UI Runtime
    |
    +--- Query Runtime
    |
    +--- Operation Runtime
              |
              v
       BusinessData Runtime
              |
              v
          PostgreSQL
```

---

## 23. 最终架构约束

以下内容属于 A-2 的硬性工程规则：

1. 业务 Entity 定义与物理数据库表结构分离。
2. Storage Mapping 必须由平台生成。
3. 动态字段默认采用 JSONB。
4. 系统字段使用固定关系型列。
5. 多对多使用独立关系表。
6. 主从明细使用独立业务记录。
7. Money 和 Quantity 必须保持精确数值语义。
8. Reference 必须进行目标实体和记录校验。
9. 所有更新必须支持乐观并发。
10. 主从写入必须使用数据库事务。
11. 删除默认采用软删除和 Restrict 语义。
12. 索引必须来自受控 Index Definition。
13. 不允许任意 SQL。
14. 不允许客户端伪造系统字段。
15. Repository 不得暴露任意 SQL 接口。
16. 运行时必须绑定正式定义和 Mapping 版本。
17. 不允许通过 CRUD 绕过未来的业务操作体系。
18. 不能为销售 Demo 编写专用数据访问代码。
19. 所有重要行为必须有自动化测试。
20. 所有实现必须符合 DOC-020。

---

## 24. 本文档的完成定义

DOC-020 描述的是 A-2 的实施目标和工程契约。

**文档完成不代表 A-2 代码完成。**

A-2 代码只有在第 20 章全部验收通过，并且第 18 章所有实施任务均有交付报告后，才可以标记为完成。

A-2 完成后，平台应当具备一套真正可复用的动态业务数据基础设施，为 A-3 的动态查询和权限执行提供可靠的数据基础。

下一阶段 DOC-021：

**《原型 A-3：动态查询、BQM Query IR、SQL 编译与授权执行基础工程实施规范》**

该阶段将建立统一的动态查询编译体系，使列表、关联选择器、报表、AI 查询和未来分析功能都使用同一套受控查询内核。</WritingBlock>

### 实施前，我建议额外做一次架构审查

这份 DOC-020 已经可以作为 A-2 的实施基线。不过在真正交给编码模型之前，有三个决策值得特别留意：

1. **定义版本绑定方式。** 需要确认 A-1 中 `definition_id`、数据库 UUID 和业务 code 的实际关系，避免后续 Mapping 引用不稳定标识。
2. **主从明细的关系表达。** 建议确认一对多关系究竟由明细实体的 Reference 字段作为唯一事实来源，还是同时维护独立关系记录。不要重复存储同一关系事实。
3. **JSONB Decimal 规范。** 我在文档中选择十进制字符串，以保证跨语言精度；后续 C#、Vue、Java 等实现必须遵循相同序列化规则。

其中第二点尤其重要：**一对多关系不应该既保存明细中的 `sales_order_id`，又无必要地重复保存一份关系表记录。** 多对多才是第一版独立 `record_relation` 表的主要用途。

下一步最合适的工作，是对 DOC-020 做一次严格的技术挑刺，重点审查数据库结构、关系一致性、版本兼容和事务边界，修订后再冻结为 1.0.0 实施基线。
