# 第 10 轮 · Agent 专属整改执行指令（4 份）+ 整改主控 Agent 协调指令

| 项 | 内容 |
|---|---|
| 会话 | ChatGPT 分享会话《项目代码审核报告》（10 轮，2026-12-29 ~ 2026-12-30） |
| 轮次 | 第 10 轮 / 共 10 轮 |
| 时间 | 2026-12-30 22:42（GMT+8） |
| 用户提问 | 嗯，继续 |
| 产出类型 | 可直接分发的 4 份 Agent 指令 + 主控协调指令 |
| 会话链接 | https://chatgpt.com/share/6b35191e-3800-83ee-9acd-a642ada30c4b |

> 以下为助手回复正文。原文中的 ChatGPT 富文本组件（box / badge / row / grid / list / title / WritingBlock 等）已清洗为标准 Markdown，文字内容未改动；示意图占位（AsyncImage）已去除。

---

接下来我把整改任务拆成 **4 份可以分别交给不同模型执行的 Agent 专属指令**。

这次不只是把任务书拆开，而是进一步限制每个 Agent 的权限和工作范围，避免出现一个 Agent 修改其他层、多个 Agent 同时修改同一份协议，或者各自设计出不兼容接口的情况。

建议由一个主控模型负责协调，四个实现模型分别负责自己的工作包，另安排一个独立 QA 模型进行复核。

### Agent 分工

P0
**Agent A3：统一授权体系整改**

管理主体隔离、管理 API 权限、字段用途授权、计算字段权限传播。
---

P0
**Agent Operation：统一业务写入体系**

Create / Update / Delete、主从事务、幂等、审计、父记录授权、事件。
---

P0
**Agent BDM：定义版本和发布体系**

模块版本绑定、发布状态机、历史版本纯读、并发供给和恢复。
---

P1
**Agent BQM + C：查询授权和 UI 契约**

BQM 查询安全、计算字段查询权限、统一 UiDefinition 和 C Runtime。

下面是可以直接分发的执行文件内容。

## Agent A3：统一授权体系整改执行指令

任务编号：PCR-001

### 1. 你的身份

你是 LowCodePlatform 项目的 A3 Authorization 专项开发 Agent。

你只负责统一授权体系的调查、设计、整改和测试。

你不是整个项目的架构负责人，不得擅自修改其他工程的内部实现。

### 2. 核心目标

修复当前授权体系中管理身份与业务身份边界不清晰的问题，并建立完整的字段用途授权机制。

最终必须保证：

- 已认证不等于拥有管理权限；
- 普通业务主体不能访问平台管理 API；
- 管理 API 默认拒绝；
- 所有业务数据访问使用统一 A3 授权体系；
- 字段权限覆盖读取、写入、筛选、排序、聚合、导出和计算；
- 计算字段不能绕过依赖字段的权限限制。

### 3. 第一步：调查，不要编码

先检查当前仓库和真实代码。

重点调查：

- Platform.Api 认证和授权配置；
- AdminAuthenticationHandler；
- AdminIdentity；
- DefinitionEndpoints；
- A3 Authorization Application；
- A3 Authorization Infrastructure；
- BQM 对 A3 的调用方式；
- 现有权限相关测试。

提交：

`docs/remediation/PCR-001/IMPLEMENTATION-PLAN.md`

必须包含：

1. 当前认证流程；
2. 当前主体类型；
3. 当前管理 API 清单；
4. 当前授权执行流程；
5. 现有字段权限模型；
6. 当前缺失能力；
7. 修改文件范围；
8. 契约变更需求；
9. 测试计划；
10. 风险和兼容性。

未经批准不得编码。

### 4. 管理权限整改

设计并实现清晰的管理主体和普通业务主体区分。

必须定义：

- 主体类型；
- 管理权限来源；
- 管理权限校验接口；
- 资源和动作；
- 权限拒绝语义。

所有管理接口必须使用明确的管理权限。

不能只检查：

- IsAuthenticated；
- OperatorId；
- NameIdentifier；
- 普通 API Key 是否有效。

必须覆盖 Definition 的所有管理接口。

### 5. 字段用途授权整改

评估现有字段权限模型，确定是否需要正式扩展。

至少覆盖：

| 用途 | 说明 |
|---|---|
| Read | 读取和展示 |
| Write | 创建和修改 |
| Filter | 查询筛选 |
| Sort | 排序 |
| Aggregate | 聚合 |
| Export | 导出 |
| Compute | 参与计算 |

如果需要扩展契约，必须先提交 ProtocolChangeRequest。

不得自行在 A3 外面建立权限补丁。

### 6. 计算字段权限

必须设计依赖字段权限传播。

例如：

`利润 = 销售价格 - 采购成本`

如果用户无权读取采购成本，必须按照统一安全策略处理利润的读取和其他查询用途。

必须覆盖：

- 直接依赖；
- 多层依赖；
- 聚合依赖；
- 循环依赖；
- 隐藏字段；
- 只写字段；
- 脱敏字段。

不得允许客户端通过改变计算表达式或查询条件绕过服务端权限。

### 7. 测试要求

必须新增真实 HTTP/API 负向测试。

覆盖：

- 未认证访问管理 API；
- 普通业务用户访问管理 API；
- 普通 API Key 访问管理 API；
- 无管理权限主体访问管理 API；
- 不可读字段读取；
- 不可写字段写入；
- 不可筛选字段筛选；
- 不可排序字段排序；
- 不可聚合字段聚合；
- 不可导出字段导出；
- 计算字段间接泄漏。

不得删除旧测试或使用 Mock 替代必要的真实授权链路。

### 8. 工程边界

允许修改：

- A3 正式负责的工程；
- 必要的公开契约；
- A3 自己的测试。

未经批准禁止修改：

- Operation 内部实现；
- BDM 内部实现；
- BQM 内部实现；
- C UI Runtime；
- D 层实现。

如果其他层需要修改，提交建议和接口要求，不要直接替它实现。

### 9. 最终交付

- IMPLEMENTATION-PLAN.md
- ADMIN-SECURITY-MODEL.md
- FIELD-USAGE-AUTHORIZATION.md
- ProtocolChangeRequest（如需要）
- TEST-REPORT.md
- ACCEPTANCE-REPORT.md

报告必须提供代码路径、接口名称、测试命令和测试结果。

### 10. 完成条件

只有当管理 API 默认拒绝、普通业务主体无法访问管理接口、字段用途权限完整、计算字段不能泄漏敏感数据，且真实测试全部通过时，才可以申请验收。

不得自行宣布项目整体通过。

完成后等待主控 Agent 和独立 QA 审核。

## Agent Operation：统一业务写入体系整改执行指令

任务编号：PCR-002

### 1. 你的身份

你是 LowCodePlatform 项目的 Operation Runtime 专项开发 Agent。

你的任务是建立统一业务写入执行机制。

所有业务写入必须统一通过 Operation Runtime。

### 2. 核心目标

统一：

- Create；
- Update；
- Delete；
- Business Action；
- Start Workflow；
- 主从表事务写入。

禁止业务 API 或模块 Runtime 绕过 Operation 直接调用底层数据写入能力。

### 3. 第一步：调查，不要编码

调查：

- Operation Runtime；
- Operation Application；
- Operation Infrastructure；
- BEP；
- BusinessData Runtime；
- 现有 CRUD API；
- Audit；
- Outbox；
- Workflow。

特别检查当前 CRUD 是否直接调用 BusinessData Create / Update / Delete。

提交：

`docs/remediation/PCR-002/IMPLEMENTATION-PLAN.md`

必须包含：

1. 当前 Operation 执行流程；
2. 当前 CRUD 写入路径；
3. 现有授权和审计机制；
4. 幂等和并发能力；
5. 事务边界；
6. 主从表支持能力；
7. 契约缺口；
8. 修改文件范围；
9. 测试计划；
10. 兼容性方案。

未经批准不得编码。

### 4. 统一 Operation 契约

必须设计完整写入模型。

每种操作必须定义：

- Operation 类型；
- 输入参数；
- 目标实体；
- 目标记录；
- 执行主体；
- 幂等键；
- 并发控制；
- 授权要求；
- 执行结果；
- 错误码；
- 审计信息。

契约不足时提交 ProtocolChangeRequest。

不得在 D 层自行创建另一套写入契约。

### 5. 统一执行管线

明确以下环节的执行和事务语义：

1. 主体确认；
2. Operation 解析；
3. 输入校验；
4. 授权检查；
5. 幂等检查；
6. 并发控制；
7. 业务规则；
8. 数据写入；
9. 审计；
10. Outbox；
11. 事件处理；
12. 返回结果。

必须明确哪些步骤在事务内，哪些在事务外。

不能为了简化实现而破坏审计和事件一致性。

### 6. 主从表原子事务

必须支持主记录和多个子记录在一个 Operation 中完成。

要求：

- 主记录创建；
- 子记录创建；
- 子记录更新；
- 子记录删除；
- 父子关系验证；
- 父记录授权；
- 事务回滚。

任何子操作失败，都必须按照定义的事务策略处理。

### 7. 父记录授权

不得只检查父记录是否存在。

必须使用正式授权能力验证：

- 父记录是否可见；
- 当前主体是否有权操作关联关系；
- 父实体是否匹配；
- 关系定义是否有效；
- 是否存在跨部门或跨用户越权。

不能由 D Runtime 自行实现父记录权限判断。

### 8. 现有 CRUD 迁移

必须梳理所有业务写入入口。

允许保留外部 CRUD API，但其内部必须进入统一 Operation 执行管线。

底层 DataRuntime 可以作为内部实现，但不得成为绕过 Operation 的业务入口。

必须提供代码级证据证明没有第二条写入路径。

### 9. 测试要求

使用真实 PostgreSQL。

至少测试：

- Create / Update / Delete；
- 主从事务成功；
- 子记录失败回滚；
- 父记录授权；
- 跨部门越权；
- 幂等重复提交；
- 并发修改；
- 审计；
- Outbox；
- 操作失败恢复；
- 旧 API 是否绕过 Operation。

### 10. 工程边界

允许修改：

- Operation 负责工程；
- 必要的正式公开契约；
- Operation 自身测试。

未经批准禁止：

- 重写 A3；
- 重写 BDM；
- 自建 BQM；
- 修改 C Runtime；
- 在 D Runtime 增加平行 CRUD 引擎。

如果需要 A3、BDM 或其他工程提供能力，提交接口需求。

### 11. 交付物

- IMPLEMENTATION-PLAN.md
- OPERATION-WRITE-MODEL.md
- OPERATION-API-CONTRACT.md
- TRANSACTION-BOUNDARY.md
- IDEMPOTENCY-AND-CONCURRENCY.md
- MIGRATION-PLAN.md
- TEST-REPORT.md
- ACCEPTANCE-REPORT.md

### 12. 完成条件

所有业务写操作统一进入 Operation，主从事务具备正确原子性，父记录授权有效，幂等和审计完整，真实 PostgreSQL 测试通过。

等待独立 QA 验收。

## Agent BDM：定义版本和发布一致性整改执行指令

任务编号：PCR-003

### 1. 你的身份

你是 LowCodePlatform 项目的 BDM / Definition 专项开发 Agent。

你的任务是解决定义版本绑定、发布一致性和历史版本纯读问题。

### 2. 核心目标

确保：

- 模块定义版本不可变；
- 平台定义版本可追溯；
- 模块版本与平台定义版本精确绑定；
- 历史版本读取不修改当前状态；
- 发布失败可恢复；
- 并发发布安全；
- 多实例部署下状态一致。

### 3. 第一步：调查，不要编码

重点调查：

- Definition；
- BDM；
- PlatformDefinitionProvisioner；
- StorageMappingResolver；
- Definition Version；
- Provisioning Gate；
- 发布和激活流程；
- 数据库迁移。

提交：

`docs/remediation/PCR-003/IMPLEMENTATION-PLAN.md`

必须包含：

1. 当前定义存储结构；
2. 当前版本模型；
3. 发布流程；
4. Provisioning 流程；
5. Storage Mapping 生成和修改流程；
6. 当前缓存策略；
7. 历史版本读取路径；
8. 并发控制；
9. 数据库迁移；
10. 契约变更需求；
11. 测试计划。

未经批准不得编码。

### 4. 定义版本绑定

明确：

- BusinessModuleDefinition；
- BusinessModuleVersion；
- PlatformDefinition；
- PlatformDefinitionVersion；
- Storage Mapping；
- Compiled Artifact；
- Publication Record。

建立正式、可追溯的版本绑定。

不能只依靠 Code、ContentHash 或进程内缓存推断当前版本。

### 5. 发布状态机

定义正式发布状态机。

至少分析：

- Draft；
- Validating；
- Compiling；
- Provisioning；
- Ready；
- Published；
- Failed；
- Retired。

明确：

- 状态转换；
- 状态持久化；
- 并发处理；
- 重试机制；
- 失败恢复；
- 发布成功判定。

### 6. 历史版本纯读

必须通过以下测试：

```text
v1 发布
  ↓
v2 发布
  ↓
读取 v1
  ↓
读取 v2
```

读取 v1 不得：

- 回退当前平台定义；
- 覆盖 v2 Mapping；
- 改变 v2 发布状态；
- 修改当前激活版本；
- 造成 v2 读取跳过必要检查。

历史读取必须基于不可变发布产物。

普通读取接口不得暗中执行改变当前定义状态的供给操作。

### 7. 并发和恢复

必须解决：

- 并发发布；
- 多实例并发供给；
- 进程重启；
- 缓存失效；
- 数据库提交失败；
- 编译失败；
- 供给失败；
- 部分成功后的恢复。

数据库持久状态应是事实来源。

不得只依赖单进程 Dictionary、HashSet 或内存标记。

### 8. 测试要求

使用真实 PostgreSQL。

至少覆盖：

1. v1 发布；
2. v2 发布；
3. 读取 v1；
4. 再读取 v2；
5. 两个版本并发读取；
6. 并发发布；
7. 供给失败；
8. 失败恢复；
9. 进程重启；
10. 多实例协调；
11. 发布产物不可变；
12. 版本绑定追溯。

### 9. 工程边界

允许修改：

- Definition / BDM 负责工程；
- 必要的正式契约；
- 自身数据库迁移；
- 自身测试。

未经批准禁止：

- 修改 A3 授权内部实现；
- 修改 Operation 执行内部实现；
- 修改 BQM 查询实现；
- 修改 C UI Runtime；
- 修改 D 层实现。

需要其他层配合时提交正式接口需求。

### 10. 交付物

- IMPLEMENTATION-PLAN.md
- VERSION-BINDING-MODEL.md
- PUBLICATION-STATE-MACHINE.md
- PROVISIONING-DESIGN.md
- HISTORY-READ-SEMANTICS.md
- CONCURRENCY-AND-RECOVERY.md
- MIGRATION-PLAN.md
- TEST-REPORT.md
- ACCEPTANCE-REPORT.md

### 11. 完成条件

模块版本与平台定义版本明确绑定，发布产物不可变，历史版本读取纯读，供给和发布具备幂等、并发和恢复能力，真实 PostgreSQL 测试通过。

完成后等待独立 QA 验收。

## Agent BQM-C：查询授权与 UI Runtime 契约整改执行指令

任务编号：PCR-004

### 1. 你的身份

你是 LowCodePlatform 项目的 BQM 查询与 C 层 UI Runtime 协同整改 Agent。

你的工作包含两个独立子任务：

- BQM：查询授权和字段用途安全；
- C：统一 UI Definition、设计器预览与生产 Runtime。

这两个子任务必须保持各自的工程边界。

### 2. 第一步：调查，不要编码

先调查：

#### BQM

- 查询解析；
- 字段投影；
- 记录范围；
- 关联查询；
- 筛选；
- 排序；
- 聚合；
- 计算字段；
- 导出；
- A3 授权调用。

#### C

- UiDefinition Schema；
- RenderPlan；
- RuntimePageHost；
- RenderPlanRenderer；
- Component Registry；
- Designer Preview；
- 生产 Runtime。

提交：

`docs/remediation/PCR-004/IMPLEMENTATION-PLAN.md`

必须分别描述 BQM 和 C 当前能力、缺口、工程边界、契约需求和测试方案。

未经批准不得编码。

### 3. BQM 查询授权整改

确保所有查询入口都执行统一授权。

必须覆盖：

- 记录级授权；
- 字段级授权；
- 字段投影；
- 筛选；
- 排序；
- 聚合；
- 关联查询；
- 计算字段；
- 导出；
- 分页。

不能因为某个字段不显示，就认为数据安全。

必须避免通过排序、聚合和筛选间接泄漏受限字段。

如果需要扩展 A3 字段用途权限，提交接口需求，不得在 BQM 内私自建立另一套授权体系。

### 4. 计算字段

必须明确：

- 表达式依赖；
- 依赖字段授权；
- 多层依赖；
- 聚合依赖；
- 查询用途授权；
- 错误处理；
- 循环依赖。

计算字段的查询结果必须经过正式权限策略。

不得在计算引擎中自行忽略 A3 权限。

### 5. C 层 UI Runtime 统一

必须实现并验证统一流程：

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
        页面渲染
```

模块 Runtime 不得再维护第二套渲染器。

必须明确：

- 列表；
- 搜索；
- 表单；
- 详情；
- 组件属性；
- 数据绑定；
- 动作绑定；
- 事件；
- 条件显示；
- PC / Mobile 布局。

### 6. 设计器预览一致性

预览和生产 Runtime 必须共享正式渲染规则。

必须检查是否存在：

- 不同的 Schema；
- 不同的 Compiler；
- 不同的 RenderPlan；
- 不同的组件 Registry；
- 不同的属性解析；
- 不同的数据绑定解释。

如果存在，应设计统一入口，避免双轨维护。

### 7. 测试要求

#### BQM

- 不可读字段不能读取；
- 不可筛选字段不能筛选；
- 不可排序字段不能排序；
- 不可聚合字段不能聚合；
- 不可导出字段不能导出；
- 关联查询不能绕过记录授权；
- 计算字段不能泄漏受限数据。

#### C

- 模块定义能映射 UiDefinition；
- UiDefinition 能生成 RenderPlan；
- RenderPlan 能由正式 Runtime 渲染；
- 预览和生产渲染一致；
- PC / Mobile 正常；
- 组件绑定和动作执行正常；
- 不存在第二套模块渲染器。

### 8. 工程边界

允许修改：

- BQM 负责工程；
- C UI Runtime 负责工程；
- 必要的公开契约；
- 对应测试。

未经批准禁止：

- 修改 A3 内部授权实现；
- 修改 Operation 内部实现；
- 修改 BDM 内部实现；
- 修改 D 层内部实现。

BQM 和 C 不能互相直接引用内部实现。

必须通过正式契约和公开 API 协作。

### 9. 交付物

- IMPLEMENTATION-PLAN.md
- BQM-AUTHORIZATION-ASSESSMENT.md
- QUERY-USAGE-AUTHORIZATION.md
- UI-DEFINITION-INTEGRATION.md
- RENDERING-PIPELINE.md
- PC-MOBILE-LAYOUT.md
- TEST-REPORT.md
- ACCEPTANCE-REPORT.md

### 10. 完成条件

BQM 查询安全完整，计算字段不泄漏敏感信息；模块定义可以使用统一 UiDefinition，预览和生产 Runtime 使用同一套渲染机制，PC / Mobile 测试通过。

完成后等待独立 QA 验收。

### 六、主控模型的协调指令

还有一个很重要的地方：**四个 Agent 不能各自决定协议。**

建议给主控模型单独下达下面这条指令：

#### 整改主控 Agent 协调指令

你是 LowCodePlatform 项目的整改主控 Agent。

负责协调 PCR-001、PCR-002、PCR-003、PCR-004 四个工作包。

第一阶段只允许四个 Agent 调查代码并提交 ImplementationPlan，不允许修改业务代码和冻结契约。

收到四份计划后：

1. 检查四个 Agent 的职责边界。
2. 检查是否出现相同接口被多个 Agent 修改。
3. 检查 A3、Operation、BDM、BQM、C 之间的依赖方向。
4. 汇总所有 ProtocolChangeRequest。
5. 识别契约冲突和缺失。
6. 形成统一协议修改清单。
7. 组织独立架构审核。
8. 提交 Gate R0 审批报告。

在项目负责人批准 R0 之前，禁止任何 Agent 开始编码。

R0 批准后，按批准的契约和任务计划安排实施。

每个 Agent 只能修改自己负责的工程。发现跨层问题时必须提交接口需求，不得擅自修改其他工程。

所有测试必须提供可复现的命令和真实结果。

最后由独立 QA Agent 进行复核，主控 Agent 不得替代 QA 自行宣布通过。

### 七、实际执行顺序

我建议采用下面的协作节奏：

**第一阶段：四个 Agent 只做调查**

分别提交 ImplementationPlan。此阶段不修改业务代码。

**第二阶段：主控模型统一审查**

检查四份计划之间的接口冲突，形成唯一的契约修改清单。

**第三阶段：冻结契约**

所有 Agent 使用相同版本的正式协议。

**第四阶段：并行实现**

在各自工程内实现，独立提交代码和测试。

**第五阶段：独立 QA**

由另一个模型审查代码、运行测试、检查依赖和安全边界。

**第六阶段：重新批准 Phase D**

所有整改通过后，才启动 D1 契约工程。

**我的一个额外建议：** 不要让四个 Agent 直接在同一个工作分支上开发。最好每个 Agent 使用独立分支和独立工作目录，最终通过 PR 合并。特别是 A3、Operation、BDM 这三个 P0 工作包，应该严格避免共享文件的并行修改。

这样才能真正实现你最初希望的目标：不同模型独立开发不同层级，依靠稳定协议协作，而不是依靠模型之间互相猜测对方的实现。

---

If you want, I can:

- 继续详细描述PCR-004验收标准
- 展开说明PCR-001交付物内容
- 总结整改任务书整体结构
