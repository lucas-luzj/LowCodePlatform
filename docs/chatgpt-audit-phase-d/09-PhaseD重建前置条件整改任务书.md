# 第 9 轮 · 《Phase D 重建前置条件整改任务书（PCR-001～004）》（DOC-D-REMEDIATION-001）

| 项 | 内容 |
|---|---|
| 会话 | ChatGPT 分享会话《项目代码审核报告》（10 轮，2026-12-29 ~ 2026-12-30） |
| 轮次 | 第 9 轮 / 共 10 轮 |
| 时间 | 2026-12-30 22:40（GMT+8） |
| 用户提问 | 生成整改任务书 |
| 产出类型 | 整改任务书（4 个工作包 + Gate R0–R4） |
| 会话链接 | https://chatgpt.com/share/6b35191e-3800-83ee-9acd-a642ada30c4b |

> 以下为助手回复正文。原文中的 ChatGPT 富文本组件（box / badge / row / grid / list / title / WritingBlock 等）已清洗为标准 Markdown，文字内容未改动；示意图占位（AsyncImage）已去除。

---

这份整改任务书将本次审核发现的问题拆分为四个独立整改工作包，分别交给 A3、Operation、BDM/Definition、BQM/C 层 Agent 实施。

我特别加入了**工程边界、前置依赖、禁止事项、ImplementationPlan 审批、测试证据和独立验收标准**，避免 Agent 只修改表面代码，或者为了完成任务擅自建立新的平行体系。

## Phase D 重建前置条件整改任务书

- 文档编号：DOC-D-REMEDIATION-001
- 版本：1.0
- 项目：LowCodePlatform
- 类型：架构整改与前置条件修复
- 适用阶段：Phase D 正式重新开发之前
- 整改模式：协议优先、独立工程、多 Agent 协同
- 当前状态：待 Agent 提交实施计划

---

## 第一章：任务背景与总体要求

### 1.1 背景

在 Phase D 原有代码审查和重建准备过程中，发现现有 A/B/C 层仍存在若干架构、安全和契约方面的问题。

这些问题不是单纯的功能缺陷，而是涉及平台底层能力的完整性。

如果直接启动 Phase D 开发，后续 Agent 很可能为了实现业务模块功能而：

1. 在 D 层重新实现权限判断；
2. 在 D 层建立第二套 CRUD 写入机制；
3. 绕过统一 Operation Runtime；
4. 在模块 Runtime 中自行处理字段权限；
5. 自行维护模块定义与平台定义的版本关系；
6. 建立独立 UI 渲染器，绕过 C 层 UI Runtime；
7. 通过跨层直接引用内部代码解决接口缺失。

这将破坏平台原有的分层架构和协议优先设计目标。

因此，在 Phase D 正式重新开发之前，必须先完成必要的上游整改。

### 1.2 本次整改目标

本次整改不是重新开发 A/B/C，而是修复已经识别的缺陷，并补齐 Phase D 必须依赖的正式契约。

核心目标：

- 建立可靠的管理主体和管理权限边界；
- 统一业务写入执行入口；
- 建立可靠的定义版本、发布和历史读取机制；
- 建立完整的字段用途授权机制；
- 明确模块定义与统一 UI Runtime 的集成协议；
- 通过真实集成测试证明整改有效；
- 确保后续 D1-D6 可以通过正式协议独立开发。

### 1.3 总体执行原则

所有 Agent 必须遵守：

1. 先提交 ImplementationPlan，审核批准后才能编码。
2. 不得擅自修改其他工程的内部实现。
3. 不得通过跨层引用内部类解决接口问题。
4. 不得私自修改已经冻结的协议。
5. 发现契约不足时提交 ProtocolChangeRequest。
6. 不得删除或弱化原有测试。
7. 不得使用 Mock 替代必要的真实 PostgreSQL 集成测试。
8. 不得把临时实现、TODO 或硬编码逻辑标记为完成。
9. 不得只提供测试数量，必须提供测试结果和关键证据。
10. 每个整改工作包必须通过独立复核。

---

## 第二章：整改工作包划分

本次整改分为四个工作包：

| 编号 | 负责工程 | 整改内容 | 优先级 |
|---|---|---|---|
| PCR-001 | A3 / Platform Authorization | 管理权限与字段用途授权基础 | P0 |
| PCR-002 | Operation Runtime / BEP | 统一业务写入模型 | P0 |
| PCR-003 | BDM / Definition | 定义版本与发布一致性 | P0 |
| PCR-004 | BQM / C UI Runtime | 查询授权与 UI Runtime 契约 | P1 |

其中 PCR-001 至 PCR-003 是 Phase D 正式实施的关键前置条件。

PCR-004 中的 BQM 字段用途授权是关键安全前置条件；C 层 UI 契约部分需要在 D5 开发前完成冻结。

各工作包可以并行调查，但涉及契约的修改必须先完成影响分析和审批。

---

## 第三章：PCR-001 管理权限与字段用途授权整改

### 3.1 任务目标

建立统一、明确、可测试的授权边界，确保：

- 已认证不等于拥有管理权限；
- 普通业务主体不能访问平台管理接口；
- 所有业务数据访问执行统一授权；
- 字段的不同使用方式受到明确控制；
- 计算字段和派生数据不会成为敏感数据泄漏通道。

### 3.2 当前需要重点核查的位置

重点调查：

- `Platform.Api/Program.cs`
- `Platform.Api/Auth/AdminIdentity.cs`
- `Platform.Api/Auth/AdminAuthenticationHandler.cs`
- `Platform.Api/Endpoints/DefinitionEndpoints.cs`
- A3 Authorization Application
- A3 Authorization Infrastructure
- BQM 查询授权相关实现

具体路径以当前仓库实际结构为准，不得假设目录和文件仍然存在。

### 3.3 子任务 A：管理主体与普通业务主体隔离

必须明确区分：

1. 平台管理员；
2. 平台运维主体；
3. 普通业务用户；
4. 服务主体；
5. 其他系统集成主体。

必须定义正式主体类型及其权限来源。

不能仅依赖：

- 是否通过认证；
- 是否具有 OperatorId；
- 是否具有 NameIdentifier；
- 是否存在某个普通 API Key。

管理 API 必须要求明确的管理权限。

### 3.4 子任务 B：管理 API 默认拒绝

检查所有管理接口。

至少覆盖：

- 创建定义；
- 查询定义列表；
- 读取定义；
- 修改定义；
- 创建定义版本；
- 校验定义；
- 发布定义；
- 查询版本列表；
- 读取历史版本；
- 撤销或废弃发布（如果系统支持）。

每个接口必须明确：

- 资源；
- 动作；
- 允许的主体；
- 权限检查位置；
- 拒绝时的错误语义。

不能只在部分 Endpoint 添加认证要求。

要求采用默认拒绝策略。

### 3.5 子任务 C：字段用途授权

必须分析并定义字段在不同用途下的权限：

- Read：读取和展示；
- Write：创建或修改；
- Filter：作为查询条件；
- Sort：作为排序依据；
- Aggregate：参与聚合计算；
- Export：参与数据导出；
- Compute：参与计算表达式。

如果现有授权模型无法直接表达这些用途，必须提交正式契约扩展方案。

不能简单地将字段可读权限等同于所有字段用途均可使用。

尤其需要防止：

- 不可读字段通过排序泄漏信息；
- 不可读字段通过筛选条件侧漏；
- 不可读字段通过聚合结果侧漏；
- 不可读字段通过计算字段间接泄漏；
- 受限字段通过导出接口泄漏。

### 3.6 子任务 D：计算字段权限传播

计算字段必须建立依赖分析机制。

例如：

```text
采购成本
销售价格
利润 = 销售价格 - 采购成本
```

如果用户无权读取采购成本，系统必须按照正式的安全策略决定利润是否允许读取。

不能因为利润字段本身设置为可读，就忽略其依赖字段的权限。

需要支持：

- 依赖字段解析；
- 依赖关系验证；
- 权限传播；
- 循环依赖检测；
- 聚合表达式权限；
- 查询和导出权限。

### 3.7 必须完成的测试

#### 管理接口负向测试

使用不同主体分别访问全部管理接口：

| 主体 | 预期结果 |
|---|---|
| 平台管理员 | 根据具体管理权限允许访问 |
| 普通业务用户 | 拒绝 |
| 普通 API Key | 拒绝 |
| 未认证主体 | 拒绝 |
| 无相应管理权限的管理员 | 拒绝 |

#### 字段用途负向测试

覆盖：

- 不可读字段不能读取；
- 不可写字段不能写入；
- 不可筛选字段不能参与筛选；
- 不可排序字段不能参与排序；
- 不可聚合字段不能参与聚合；
- 不可导出字段不能导出；
- 计算字段不能绕过依赖字段权限。

必须通过真实 API 和真实授权链路验证。

### 3.8 交付物

```text
docs/remediation/PCR-001/
├── IMPLEMENTATION-PLAN.md
├── AUTHORIZATION-ASSESSMENT.md
├── ADMIN-SECURITY-MODEL.md
├── FIELD-USAGE-AUTHORIZATION.md
├── PROTOCOL-CHANGES.md
├── TEST-REPORT.md
└── ACCEPTANCE-REPORT.md
```

### 3.9 验收标准

- 所有管理 API 默认拒绝；
- 普通业务主体不能访问管理接口；
- 管理权限与身份认证明确分离；
- 字段用途权限有正式定义；
- 计算字段权限传播完整；
- 所有关键负向测试通过；
- 不存在第二套授权实现；
- 不存在绕过 A3 的管理或业务访问路径。

---

## 第四章：PCR-002 统一业务写入模型整改

### 4.1 任务目标

建立统一的 Operation 写入执行模型。

所有业务写操作都必须通过 Operation Runtime。

禁止模块 Runtime、API Endpoint 或其他业务入口绕过 Operation 直接调用底层数据写入能力。

### 4.2 当前重点调查范围

- Operation Runtime；
- Operation Application；
- Operation Infrastructure；
- BEP；
- BusinessData Runtime；
- BusinessData API；
- Audit；
- Outbox；
- Workflow。

以仓库真实实现为准。

### 4.3 子任务 A：定义统一写入契约

必须明确以下业务操作：

- Create；
- Update；
- Delete；
- Execute Business Action；
- Start Workflow；
- 必要的批量操作。

每种操作必须有正式输入和输出模型。

必须定义：

- Operation ID；
- Operation 类型；
- 目标实体；
- 目标记录；
- 输入参数；
- 执行主体；
- 幂等键；
- 并发控制信息；
- 执行结果；
- 错误码；
- 审计信息。

### 4.4 子任务 B：统一执行管线

必须明确统一执行顺序。

建议评估以下流程：

```text
请求进入
   ↓
主体身份确认
   ↓
Operation 定义解析
   ↓
输入校验
   ↓
授权检查
   ↓
并发与幂等检查
   ↓
业务规则执行
   ↓
数据事务执行
   ↓
审计记录
   ↓
Outbox / 事件处理
   ↓
结果返回
```

实际执行顺序应根据事务边界、审计要求和现有实现确定。

不能机械照搬上述示意流程。

必须明确：

- 哪些步骤在事务内；
- 哪些步骤在事务外；
- 哪些步骤允许重试；
- 哪些步骤必须幂等；
- 失败如何回滚；
- 事件如何避免重复发送。

### 4.5 子任务 C：主从表原子事务

必须支持主记录和多个子记录在同一个业务操作中的一致性写入。

例如：

```text
销售订单
 ├── 订单明细 1
 ├── 订单明细 2
 └── 订单明细 3
```

必须保证：

- 主记录创建成功、全部子记录创建成功；
- 或者整个事务回滚。

不得出现主记录成功、部分子记录失败却仍被当作完整成功的情况。

必须支持：

- 主记录创建；
- 子记录创建；
- 子记录修改；
- 子记录删除；
- 主从关系校验；
- 父记录授权；
- 事务回滚。

### 4.6 子任务 D：父记录授权

创建或修改子记录时，必须验证：

1. 父记录存在；
2. 父实体与关系定义匹配；
3. 当前主体有权访问父记录；
4. 当前主体有权对关联关系执行相应操作；
5. 不存在跨用户、跨部门的越权关联。

不得仅凭客户端提供的 UUID 建立关系。

### 4.7 子任务 E：统一业务入口

对现有 CRUD API 进行梳理。

明确：

- 哪些接口继续保留为外部 API；
- 哪些接口需要改为 Operation 适配器；
- 是否存在旧入口绕过 Operation；
- 如何保证兼容性；
- 如何防止其他模块直接调用底层写入方法。

所有业务写入入口最终都必须进入同一执行管线。

底层数据写入能力可以保留，但只能作为 Operation 内部实现细节，不能作为普通业务入口。

### 4.8 必须完成的测试

1. Create 经 Operation 执行；
2. Update 经 Operation 执行；
3. Delete 经 Operation 执行；
4. 主从表事务成功；
5. 子记录失败导致整个事务回滚；
6. 不可见父记录不能关联；
7. 跨部门父记录不能越权关联；
8. 幂等键重复提交不会产生重复业务结果；
9. 并发修改符合并发策略；
10. 审计记录正确；
11. Outbox 事件不丢失、不重复产生业务副作用；
12. 未授权操作不能通过其他入口绕过 Operation。

必须使用真实 PostgreSQL 集成测试。

### 4.9 交付物

```text
docs/remediation/PCR-002/
├── IMPLEMENTATION-PLAN.md
├── OPERATION-WRITE-MODEL.md
├── OPERATION-API-CONTRACT.md
├── TRANSACTION-BOUNDARY.md
├── IDEMPOTENCY-AND-CONCURRENCY.md
├── MIGRATION-PLAN.md
├── TEST-REPORT.md
└── ACCEPTANCE-REPORT.md
```

### 4.10 验收标准

- 所有业务写操作统一经过 Operation；
- 主从写入具备明确原子性；
- 父记录授权正确；
- 幂等和并发控制有效；
- 审计与事件机制完整；
- 不存在普通业务入口绕过 Operation；
- 真实 PostgreSQL 集成测试通过。

---

## 第五章：PCR-003 定义版本与发布一致性整改

### 5.1 任务目标

建立 BusinessModuleDefinition 与平台定义之间可靠的版本绑定机制。

确保：

- 模块发布产物不可变；
- 模块版本能够精确绑定平台定义版本；
- 历史版本读取是纯读操作；
- 并发发布不会造成定义错乱；
- 失败发布能够安全恢复。

### 5.2 当前重点调查范围

- Definition；
- BDM；
- PlatformDefinitionProvisioner；
- StorageMappingResolver；
- Definition Version；
- Provisioning Gate；
- 发布和激活相关代码。

必须以当前代码为准。

### 5.3 子任务 A：定义版本绑定模型

明确以下概念：

1. BusinessModuleDefinition；
2. BusinessModuleVersion；
3. PlatformDefinition；
4. PlatformDefinitionVersion；
5. Storage Mapping；
6. Compiled Artifact；
7. Publication Record。

必须明确它们之间的关系。

不能只通过模块 Code 和 ContentHash 推断当前定义版本。

必须建立可以追溯的正式绑定关系。

### 5.4 子任务 B：发布状态机

必须定义发布状态。

至少分析：

- Draft；
- Validating；
- Compiling；
- Provisioning；
- Ready；
- Published；
- Failed；
- Retired。

可以根据现有架构调整，但必须有正式状态机。

明确：

- 状态转换条件；
- 谁可以触发；
- 失败如何处理；
- 是否允许重试；
- 并发发布如何处理；
- 发布产物如何激活；
- 发布成功如何判定。

### 5.5 子任务 C：历史版本纯读

必须保证以下过程安全：

```text
模块 v1 发布
      ↓
模块 v2 发布
      ↓
读取模块 v1
      ↓
读取模块 v2
```

读取 v1：

- 不得修改当前平台定义；
- 不得回退 Storage Mapping；
- 不得覆盖 v2 的发布状态；
- 不得改变 v2 的版本绑定；
- 不得造成后续 v2 加载跳过必要校验。

历史版本读取只能使用对应版本的不可变发布产物和绑定信息。

如果确实需要执行兼容性迁移或重新编译，必须通过独立的管理操作，不得隐藏在普通读取流程中。

### 5.6 子任务 D：供给机制和并发控制

必须明确：

- Provisioning 是否幂等；
- 版本之间是否隔离；
- 并发发布如何协调；
- 进程内缓存与数据库状态如何保持一致；
- 多实例部署如何协调；
- 失败恢复机制；
- 缓存失效策略。

不得只依赖进程内 Dictionary 或 HashSet 判断某个版本是否已经供给。

### 5.7 必须完成的测试

1. v1 发布成功；
2. v2 发布成功；
3. 读取 v1 不改变当前定义；
4. 再读取 v2 得到正确结果；
5. 两个版本并发加载；
6. 两个版本并发发布；
7. Provisioning 中途失败；
8. 失败后重试；
9. 服务重启后状态恢复；
10. 多实例环境下不会重复或错误供给；
11. 发布产物不可变；
12. 版本绑定能够完整追溯。

必须使用真实 PostgreSQL 集成测试。

### 5.8 交付物

```text
docs/remediation/PCR-003/
├── IMPLEMENTATION-PLAN.md
├── VERSION-BINDING-MODEL.md
├── PUBLICATION-STATE-MACHINE.md
├── PROVISIONING-DESIGN.md
├── HISTORY-READ-SEMANTICS.md
├── CONCURRENCY-AND-RECOVERY.md
├── MIGRATION-PLAN.md
├── TEST-REPORT.md
└── ACCEPTANCE-REPORT.md
```

### 5.9 验收标准

- 模块版本和平台定义版本明确绑定；
- 发布产物不可变；
- 历史版本读取纯读；
- 并发发布正确；
- 供给失败可恢复；
- 不依赖进程内状态作为唯一事实来源；
- 真实 PostgreSQL 测试通过。

---

## 第六章：PCR-004 BQM 查询授权与 C 层 UI 契约整改

### 6.1 任务目标

完成两项工作：

A. 建立 BQM 对字段用途、关联查询和计算字段的完整授权保护。

B. 明确模块定义与 C 层 UiDefinition / UI Runtime 的统一集成契约。

这两项工作必须保持职责分离。

BQM 负责查询和授权，不负责页面渲染。

C 层负责 UI Definition 和 UI Runtime，不负责业务数据权限的最终裁决。

### 6.2 BQM 子任务

必须核查：

- 字段投影；
- 记录范围；
- 关联查询；
- 筛选；
- 排序；
- 聚合；
- 计算字段；
- 导出；
- 分页。

必须确保查询入口不能通过特殊查询方式绕过 A3。

必须定义查询错误语义。

不能通过返回不同的错误信息泄露受限记录是否存在。

必须建立真实集成测试，验证：

- 不可读字段；
- 不可筛选字段；
- 不可排序字段；
- 不可聚合字段；
- 不可导出字段；
- 不可访问关联记录；
- 计算字段依赖受限字段。

### 6.3 C 层子任务：统一 UI Definition

必须调查：

- UiDefinition Schema；
- RenderPlan；
- RuntimePageHost；
- RenderPlanRenderer；
- Component Registry；
- Designer Preview；
- 生产 Runtime。

明确以下映射：

```text
BusinessModuleDefinition
          ↓
       View Model
          ↓
       UiDefinition
          ↓
       RenderPlan
          ↓
     C 层 UI Runtime
          ↓
        页面
```

必须明确：

- 列表；
- 搜索；
- 表单；
- 详情；
- 组件属性；
- 数据绑定；
- 事件绑定；
- 动作绑定；
- 条件显示；
- 字段权限状态；
- PC 布局；
- Mobile 布局。

不能因为现有模块 Runtime 可以展示字段，就认为已完成 UI Runtime 复用。

### 6.4 设计器预览与生产 Runtime 一致性

设计器预览和生产运行时必须尽可能共享：

- Schema；
- Definition Compiler；
- RenderPlan；
- 组件 Registry；
- 属性校验；
- 数据绑定解析；
- 动作解析。

不允许设计器使用一套简化渲染器，生产运行时再使用另一套实现。

### 6.5 必须完成的测试

#### BQM

- 记录级授权；
- 字段用途授权；
- 关联查询授权；
- 计算字段权限；
- 聚合权限；
- 导出权限；
- 越权查询负向测试。

#### C 层

- 模块定义成功生成 UiDefinition；
- UiDefinition 成功生成 RenderPlan；
- RenderPlan 能由正式 Runtime 渲染；
- 设计器预览和生产渲染结果一致；
- PC / Mobile 布局均可运行；
- 组件属性和数据绑定校验正确；
- 无第二套模块渲染器。

### 6.6 交付物

```text
docs/remediation/PCR-004/
├── IMPLEMENTATION-PLAN.md
├── BQM-AUTHORIZATION-ASSESSMENT.md
├── QUERY-USAGE-AUTHORIZATION.md
├── UI-DEFINITION-INTEGRATION.md
├── RENDERING-PIPELINE.md
├── PC-MOBILE-LAYOUT.md
├── TEST-REPORT.md
└── ACCEPTANCE-REPORT.md
```

### 6.7 验收标准

- BQM 查询授权完整；
- 计算字段不能泄露受限数据；
- 关联查询不能绕过记录权限；
- 模块定义可映射为统一 UiDefinition；
- 设计器与生产 Runtime 使用统一渲染管线；
- PC / Mobile 均通过测试。

---

## 第七章：多 Agent 独立工程协作要求

### 7.1 Agent 分配

| Agent | 负责范围 | 不允许修改 |
|---|---|---|
| A3-Agent | PCR-001 | Operation、BDM、C 内部实现 |
| Operation-Agent | PCR-002 | A3、BDM、BQM 内部实现 |
| BDM-Agent | PCR-003 | A3、Operation、C 内部实现 |
| BQM-Agent | PCR-004 查询部分 | A3 内部实现、C 内部实现 |
| C-Agent | PCR-004 UI 部分 | A3、BDM、Operation 内部实现 |
| QA-Agent | 独立测试与复核 | 不得擅自改变验收标准 |
| D0-Agent | 架构协调与集成 | 不得代替各工程实现内部逻辑 |

如果现有仓库尚未完全形成独立工程，应先在各自现有工程边界内实施，不得以创建空项目或复制代码的方式伪造独立性。

### 7.2 每个 Agent 开工前必须提交

`IMPLEMENTATION-PLAN.md`

内容至少包括：

1. 任务理解；
2. 现有实现调查；
3. 修改文件列表；
4. 依赖的正式契约；
5. 需要修改的契约；
6. 数据库迁移；
7. 安全影响；
8. 测试计划；
9. 兼容性方案；
10. 风险和未决问题。

计划未经批准不得编码。

### 7.3 契约变更流程

如果某个 Agent 发现接口不足：

提交：

`docs/remediation/protocol-changes/PCR-<编号>.md`

必须包含：

- 当前契约；
- 问题；
- 真实使用场景；
- 推荐修改；
- 兼容性影响；
- 迁移方案；
- 测试方案；
- 受影响 Agent。

D0 审批后才能修改。

其他 Agent 不得在自己的分支私自增加接口字段或修改 DTO 语义。

### 7.4 跨工程依赖

允许：

- 正式 NuGet 包；
- 正式 OpenAPI；
- 冻结 JSON Schema；
- 公开接口；
- 明确版本的契约包；
- 正式事件定义。

禁止：

- 直接引用其他工程内部 Application 类；
- 访问其他工程内部数据库表；
- 复制其他工程业务逻辑；
- 形成循环依赖；
- 通过临时 DTO 传递未经批准的数据。

---

## 第八章：测试与独立验收

### 8.1 测试层次

每个工作包必须包含：

1. 单元测试；
2. 契约测试；
3. API 集成测试；
4. PostgreSQL 集成测试；
5. 权限负向测试；
6. 并发测试（适用时）；
7. 失败恢复测试（适用时）；
8. 回归测试。

### 8.2 测试证据

每项测试必须记录：

- 测试名称；
- 执行命令；
- 测试环境；
- 测试数据；
- 执行结果；
- 日志位置；
- 失败原因；
- 是否真实调用数据库和授权链路。

不能只提交：

“所有测试通过”。

必须能由独立 QA Agent 复现。

### 8.3 独立验收

实现 Agent 不能自己宣布任务通过。

QA Agent 必须独立检查：

- 代码；
- 契约；
- 测试；
- 安全负向场景；
- 工程依赖；
- 数据库迁移；
- CI 结果。

每个工作包必须有独立验收报告。

---

## 第九章：整改顺序与阶段门禁

### Gate R0：实施计划批准

四个工作包分别提交 ImplementationPlan。

通过条件：

- 责任边界明确；
- 修改范围明确；
- 契约依赖明确；
- 测试方案明确；
- 不存在未经批准的跨层修改。

### Gate R1：契约方案冻结

通过条件：

- 所需契约变更已提交；
- D0 已批准；
- 兼容性和迁移方案明确；
- 正负测试向量齐全。

### Gate R2：各工作包实现完成

通过条件：

- PCR-001 至 PCR-004 实现完成；
- 所有必要测试通过；
- 无临时绕过；
- CI 通过；
- 迁移安全。

### Gate R3：独立复核

通过条件：

- QA 独立复核通过；
- 关键安全负向测试通过；
- 真实 PostgreSQL 集成测试通过；
- 架构依赖检查通过；
- 不存在遗留 P0/P1 缺陷。

### Gate R4：Phase D 启动批准

只有完成 R0-R3 后，才可以批准 D1 开始正式实施。

注意：

本整改任务书不自动授权 Phase D D1-D6 开始编码。

---

## 第十章：禁止行为与违规处理

以下行为一律视为整改不合格：

1. 仅在 API 上增加登录验证，不实现管理权限；
2. 通过直接调用底层 CRUD 绕过 Operation；
3. 在模块 Runtime 中自行判断父记录权限；
4. 仅检查父记录是否存在；
5. 通过隐藏计算字段绕过字段授权；
6. 只在前端限制字段，不在服务端授权；
7. 历史版本读取触发当前定义回退；
8. 仅依赖进程内缓存判断版本供给状态；
9. 设计器使用独立渲染器；
10. 通过复制上游代码形成第二套实现；
11. 删除原有测试；
12. 将真实集成测试改为 Mock；
13. 关闭 CI 安全检查；
14. 把未完成实现标记为 DONE；
15. 未经批准修改其他 Agent 的协议；
16. 通过硬编码样例数据伪造功能完成。

发现上述情况，QA Agent 必须记录缺陷，不能因为功能演示成功而放行。

---

## 第十一章：最终交付目录

```text
docs/remediation/
├── README.md
├── PCR-001/
│   ├── IMPLEMENTATION-PLAN.md
│   ├── ADMIN-SECURITY-MODEL.md
│   ├── FIELD-USAGE-AUTHORIZATION.md
│   ├── TEST-REPORT.md
│   └── ACCEPTANCE-REPORT.md
├── PCR-002/
│   ├── IMPLEMENTATION-PLAN.md
│   ├── OPERATION-WRITE-MODEL.md
│   ├── OPERATION-API-CONTRACT.md
│   ├── TRANSACTION-BOUNDARY.md
│   ├── TEST-REPORT.md
│   └── ACCEPTANCE-REPORT.md
├── PCR-003/
│   ├── IMPLEMENTATION-PLAN.md
│   ├── VERSION-BINDING-MODEL.md
│   ├── PUBLICATION-STATE-MACHINE.md
│   ├── HISTORY-READ-SEMANTICS.md
│   ├── TEST-REPORT.md
│   └── ACCEPTANCE-REPORT.md
├── PCR-004/
│   ├── IMPLEMENTATION-PLAN.md
│   ├── BQM-AUTHORIZATION-ASSESSMENT.md
│   ├── UI-DEFINITION-INTEGRATION.md
│   ├── RENDERING-PIPELINE.md
│   ├── TEST-REPORT.md
│   └── ACCEPTANCE-REPORT.md
├── protocol-changes/
├── integration/
│   ├── DEPENDENCY-CHECK-REPORT.md
│   └── CROSS-MODULE-TEST-REPORT.md
└── FINAL-REMEDIATION-REPORT.md
```

---

## 第十二章：主控 Agent 启动指令

你是 LowCodePlatform 项目的整改主控 Agent。

请严格执行本任务书。

你的首要任务不是立即编码，而是：

1. 检查当前 GitHub 仓库最新状态；
2. 确认本任务书适用的代码基线；
3. 检查现有工程边界；
4. 将 PCR-001 至 PCR-004 分配给对应 Agent；
5. 要求所有 Agent 首先提交 ImplementationPlan；
6. 审核各计划之间的契约和依赖关系；
7. 识别跨层依赖和潜在循环依赖；
8. 统一提交 ProtocolChangeRequest；
9. 组织契约冻结；
10. 通过 Gate R0 后再批准具体工作包编码。

不要因为各 Agent 都能独立提交代码，就认为它们可以同时修改相同的契约。

允许并行调查，但契约修改必须协调。

允许并行实现，但必须建立在已批准契约上。

允许独立测试，但最终必须进行跨模块集成验证。

本次整改完成后，提交 FINAL-REMEDIATION-REPORT.md。

报告必须明确：

- 每项缺陷是否修复；
- 对应代码提交；
- 对应契约版本；
- 对应测试证据；
- 未完成事项；
- 遗留风险；
- 是否建议批准 Phase D D1 启动。

**在项目负责人批准之前，不得自动启动 Phase D D1-D6 功能开发。**

---

## 最终验收原则

本次整改的目的不是让当前代码暂时能够满足 Phase D 的功能需求，而是让平台形成可靠、统一、可扩展的底层能力。

如果某个功能必须通过绕过 A3、BQM、Operation 或 C Runtime 才能实现，说明上游契约或能力仍未完成。

**必须先修复架构边界，再开发业务功能。**

宁可报告阻塞，也不能通过建立第二套体系绕过问题。

### 建议的 Agent 分派顺序

我建议不要一次性把四个工作包全部交给 Agent 编码。

1. **第一轮：** 四个 Agent 并行调查，只提交 ImplementationPlan，不修改代码。
2. **第二轮：** 主控 Agent 审核契约冲突，形成统一的协议变更方案。
3. **第三轮：** 契约批准后，各 Agent 分别实现。
4. **第四轮：** QA Agent 独立复核，主控 Agent 进行跨工程集成验收。

其中 PCR-001、PCR-002、PCR-003 最重要，建议优先投入资源。

**下一步最值得做的是先生成四份独立 Agent 执行提示词**，让每个模型只拿到自己的任务、允许修改的工程范围和验收标准，避免把整份任务书交给每个模型后出现越权修改。
