# 第 5 轮 · 《Phase D 严格代码审查报告》

| 项 | 内容 |
|---|---|
| 会话 | ChatGPT 分享会话《项目代码审核报告》（10 轮，2026-12-29 ~ 2026-12-30） |
| 轮次 | 第 5 轮 / 共 10 轮 |
| 时间 | 2026-12-29 12:08 → 12:10（GMT+8） |
| 用户提问 | Phase D 已完成，请审核，感觉没有按你的要求开发，请仔细查看代码严肃审核 |
| 产出类型 | 严格代码审查报告（结论：不建议通过验收） |
| 会话链接 | https://chatgpt.com/share/6b35191e-3800-83ee-9acd-a642ada30c4b |

> 以下为助手回复正文。原文中的 ChatGPT 富文本组件（box / badge / row / grid / list / title / WritingBlock 等）已清洗为标准 Markdown，文字内容未改动；示意图占位（AsyncImage）已去除。

---

## Phase D 严格代码审查报告

不建议通过验收
存在发布阻断项

**审查仓库：** `lucas-luzj/LowCodePlatform`

**审查基线：** `1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b`

**审查范围：** Phase D M1、M2、M3 的实际代码、协议定义、运行时实现、前端设计器、验收报告，以及最新提交的 GitHub Actions 执行状态。

先说结论：

**你的感觉是对的。Phase D 确实实现了一批功能，但没有严格遵守我们之前确定的架构边界和开发任务要求。更重要的是，我发现了几个不能当作普通功能缺陷处理的问题，其中包括管理接口权限边界、历史版本请求引发运行时定义变更，以及主从记录关联的授权缺口。**

这不是简单地补几个测试或者完善一下界面就可以通过的情况。我不建议现在宣布 Phase D 正式验收通过，也不建议直接进入下一阶段。

---

### 一、总体审查结论

| 审查项目 | 结论 | 说明 |
|---|---|---|
| D0 协议优先 | 部分通过 | 有 Schema 和契约文档，但协议设计明显简化 |
| D1 定义引擎 | 基本完成 | 草稿、校验、编译、发布和不可变版本已经实现 |
| D2 业务模块运行时 | 需要整改 | 存在授权、版本和写入边界问题 |
| D3 运行时适配 | 部分完成 | 接入了 BDM、BQM、A3、Operation，但写操作没有统一经过 Operation |
| D4 数据模型设计器 | 部分完成 | 基础实体、字段、关系和公式设计已经有了，扩展字段类型机制不足 |
| D5 UI 设计器 | 未达到任务要求 | 没有真正完成与 C 层 UI Definition / UI Runtime 的统一 |
| D6 独立验证 | 证据不足 | 有测试，但关键安全边界没有被充分验证 |
| 多 Agent 独立工程 | 未按要求落实 | 实际代码组织和交付方式存在明显合并与耦合 |

#### 一个重要区别

我并不是认为这些代码质量很差。

从工程实现看，代码有一定规范性：

- 使用了 JSON Schema。
- 定义引擎有校验、编译和发布流程。
- 发布版本有数据库不可变保护。
- 后端使用了独立的 Application、Domain、Contracts、Infrastructure 项目。
- 有真实 PostgreSQL 集成测试。
- 有 Playwright 浏览器测试。

这些工作是有效的。

但我们之前制定 Phase D 任务书的目的，并不是单纯做出一个可以运行的销售订单演示，而是要建立一个能够持续扩展、各层独立演进、由协议约束的企业低代码平台。

目前实现更像是：

**在现有平台中增加了一套 BusinessModule 专用的定义管理、运行时和前端工作区。**

这与我们想要的通用业务模块体系还有明显差距。

---

### 二、P1：必须优先整改的问题

以下问题我认为不能进入下一阶段后再处理。

#### P1-001：业务主体可以访问模块管理接口，权限边界存在严重缺陷

安全阻断

相关代码：

- [BusinessModuleEndpoints.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Platform.Api/Endpoints/BusinessModuleEndpoints.cs)
- [AdminIdentity.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Platform.Api/Auth/AdminIdentity.cs)
- [AdminAuthenticationHandler.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Platform.Api/Auth/AdminAuthenticationHandler.cs)

这是我发现的第一个严重问题。

`BusinessModuleEndpoints` 中的管理接口使用：

```csharp
.RequireAuthorization()
```

但 `RequireAuthorization()` 只代表必须通过身份认证，并不代表用户拥有模块管理权限。

更关键的是：

```csharp
AdminIdentity.RequireOperatorId(context)
```

这个方法只检查：

- 是否存在 `OperatorIdItemKey`；
- 或者是否存在 `NameIdentifier` / `sub` Claim。

它没有检查：

- 是否为 Bootstrap Admin；
- 是否拥有管理员角色；
- 是否拥有模块设计权限；
- 是否拥有模块发布权限。

而 `AdminAuthenticationHandler` 本身支持两种凭据：

1. Bootstrap Admin API Key；
2. 普通业务主体的 Principal API Key。

普通业务主体认证成功后，同样会设置 `NameIdentifier`。

因此，目前可以形成这样的调用链：

```text
普通业务用户
    |
    | 使用自己的 Principal API Key
    v
AdminAuthenticationHandler
    |
    | 认证成功，生成 NameIdentifier
    v
RequireAuthorization()
    |
    | 通过
    v
BusinessModuleEndpoints
    |
    | RequireOperatorId()
    | 只检查 NameIdentifier
    v
创建 / 修改 / 发布业务模块
```

这意味着，**普通业务用户有机会直接调用模块管理接口，修改甚至发布模块定义。**

而且：

- `ListModulesAsync` 没有额外的管理员身份检查；
- `GetModuleAsync` 没有额外的管理员身份检查；
- `ListVersionsAsync` 没有额外的管理员身份检查；
- `GetVersionAsync` 没有额外的管理员身份检查。

这不只是发布权限不足，而是整个管理 API 的权限边界没有建立起来。

**整改要求：**

1. 明确区分平台管理主体和普通业务主体。
2. 模块管理 API 必须执行明确的管理权限检查。
3. 创建、修改、校验、发布、查看草稿、查看历史版本分别定义权限。
4. 不能把“已认证”当作“拥有管理权限”。
5. 必须增加普通业务主体访问全部管理 API 的负向测试。
6. 必须增加不同管理角色之间的权限测试。

我建议使用平台统一授权体系实现，不要再单独做一套 BusinessModule 权限机制。

---

#### P1-002：访问历史模块版本可能修改当前运行时定义

数据与版本一致性阻断

相关代码：

- [BusinessModuleRuntimeService.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Application/Runtime/BusinessModuleRuntimeService.cs)
- [PlatformDefinitionProvisioner.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Application/Runtime/PlatformDefinitionProvisioner.cs)

这是一个比较隐蔽，但影响很大的问题。

目前运行时打开 Session 的过程大致是：

```text
OpenSessionAsync
    |
    v
根据 moduleCode / version 读取发布版本
    |
    v
ModuleArtifactValidator.Load
    |
    v
CreateSessionAsync
    |
    v
BusinessModuleProvisioningGate.RunAsync
    |
    v
PlatformDefinitionProvisioner.EnsureProvisionedAsync
```

问题在于：**读取历史版本也会触发平台定义供给。**

而 `PlatformDefinitionProvisioner` 对已有定义的处理是：

- 内容相同：不做修改；
- 内容不同：创建一个新的平台定义版本。

假设发生以下情况：

```text
业务模块 sales_order

模块版本 1：
    order_no
    customer
    total_amount

模块版本 2：
    order_no
    customer
    total_amount
    delivery_address
```

正常情况下：

```text
模块版本 1 -> 平台定义版本 1
模块版本 2 -> 平台定义版本 2
```

但现在：

1. 用户发布模块版本 2。
2. 运行时访问模块版本 2，平台定义升级到版本 2。
3. 某个调用请求 `GET /modules/sales_order?version=1`。
4. `OpenSessionAsync` 加载模块版本 1。
5. `CreateSessionAsync` 再次执行平台定义供给。
6. Provisioner 发现当前平台定义与模块版本 1 不同，于是生成新的平台定义版本，内容退回版本 1。

这意味着一个看似只读的历史版本查询，可能修改当前平台定义。

还有第二个问题：

`BusinessModuleProvisioningGate` 使用：

```csharp
moduleCode + "@" + contentHash
```

作为已供给标记。

如果版本 2 之前已经供给成功，那么历史版本 1 触发回退后，版本 2 的标记仍然存在。

之后再次访问版本 2：

```text
Gate 认为版本 2 已经供给成功
    |
    v
直接跳过 Provisioning
    |
    v
实际平台定义仍然是版本 1
```

这样就可能形成持续的版本不一致。

**整改要求：**

1. 历史版本读取必须是纯读取，不能触发任何平台定义变更。
2. 运行时发布版本与平台定义版本之间必须有明确的绑定关系。
3. 不能使用进程内 `moduleCode + contentHash` 作为唯一的供给正确性依据。
4. 需要明确处理新版本发布、旧版本运行、回滚、并发访问。
5. 增加真实 PostgreSQL 集成测试：

- 发布 v1；
- 运行 v1；
- 发布 v2；
- 运行 v2；
- 查询 v1；
- 再次运行 v2；
- 验证平台定义没有被历史版本查询破坏。

这项必须修复后才能通过运行时版本管理验收。

---

#### P1-003：创建明细记录时没有验证父记录的访问权限

授权阻断

相关代码：

[BusinessModuleRuntimeService.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Application/Runtime/BusinessModuleRuntimeService.cs)

目前创建记录的核心过程：

```text
CreateRecordAsync
    |
    v
AuthorizeAsync(childEntity, create)
    |
    v
ResolveParentRelation
    |
    v
ParseClientData
    |
    v
EnsureFieldsWritable
    |
    v
构造 platformData
    |
    v
注入 ref_<relation>
    |
    v
BDM CreateAsync
```

问题出现在 `ResolveParentRelation`。

它只检查：

- 关系是否存在；
- 关系的目标实体是否是当前明细实体；
- 关系类型是否是 one_to_one / one_to_many。

但没有检查：

**当前用户是否有权访问指定的父记录。**

举个例子：

```text
销售人员 A：
    可以访问订单 A

销售人员 B：
    可以创建订单明细
    不能访问订单 A
```

如果 B 知道订单 A 的 UUID，就可能通过创建明细时指定：

```json
{
  "data": {
    "quantity": 100,
    "unit_price": 500
  },
  "parent": {
    "relation": "order_items",
    "record_id": "订单A的UUID"
  }
}
```

运行时目前只验证 B 是否有创建明细的权限，并没有验证 B 是否有权访问父订单 A。

之后再通过：

```text
ref_order_items = 订单A的UUID
```

建立关联。

这会让父子记录的授权边界变得不可靠。

**整改要求：**

1. 创建明细前必须通过 BQM 验证父记录存在且对当前主体可见。
2. 必须验证父实体的访问权限。
3. 必须验证父记录与当前关系的归属。
4. 必须防止通过父子关联绕过 RecordScope。
5. 增加跨部门、跨用户、不可见父记录的负向集成测试。

不能仅凭父记录 UUID 就允许建立主从关系。

---

#### P1-004：计算字段没有遵守 A3 字段级权限

数据泄露风险

相关代码：

- [BusinessModuleRuntimeService.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Application/Runtime/BusinessModuleRuntimeService.cs)
- [ComputedFieldEngine.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Domain/Runtime/ComputedFieldEngine.cs)

普通字段的返回逻辑会检查：

```csharp
!session.IsFieldReadable(decision, field.Code)
```

但对于计算字段：

```csharp
if (!field.IsComputed && !session.IsFieldReadable(...))
{
    continue;
}
```

计算字段直接跳过了字段权限检查。

也就是说，计算字段只要被计算出来，就会进入返回数据。

这意味着：

即使 A3 对某个计算字段设置了 Hidden 或 WriteOnly 策略，运行时仍然可能将该计算字段返回给用户。

这在企业应用里很危险。

例如：

```text
销售订单：

采购成本       Hidden
销售价格       Visible
利润           Computed = 销售价格 - 采购成本
```

如果用户没有利润字段的读取权限，但计算字段被无条件返回，就可能暴露敏感业务信息。

另外，`QueryViewAsync` 中也存在对计算字段无条件添加的逻辑。

**整改要求：**

- 计算字段必须纳入 A3 字段策略。
- 计算字段不能因为“不落库”就绕过字段授权。
- 计算字段依赖的字段也必须执行权限检查。
- 对聚合字段进行权限传播。
- 需要增加 Hidden、WriteOnly、Masked 三类计算字段负向测试。

尤其要明确：计算字段的权限应当在服务端统一执行，不能由前端隐藏字段代替。

---

#### P1-005：普通 CRUD 写入绕过 Operation Runtime

架构阻断

相关代码：

[BusinessModuleRuntimeService.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Application/Runtime/BusinessModuleRuntimeService.cs)

之前明确规定：

**前端所有业务写操作必须通过 Operation。**

但现在实现中：

| 操作 | 当前路径 |
|---|---|
| 创建记录 | 直接调用 BDM |
| 更新记录 | 直接调用 BDM |
| 删除记录 | 直接调用 BDM |
| execute_operation | 调用 Operation |

代码中可以看到：

```csharp
_owner._dataRuntime.CreateAsync(...)
_owner._dataRuntime.UpdateAsync(...)
_owner._dataRuntime.DeleteAsync(...)
```

只有 `execute_operation` 才调用：

```csharp
_operationRuntime.ExecuteAsync(...)
```

M3 验收报告也明确承认了这一点。

这不是一个小的实现差异。

Operation 是平台的业务执行边界，承担的不只是数据库写入，还包括：

- 业务规则；
- 幂等；
- 状态流转；
- 审计；
- 事务；
- 业务事件；
- 执行结果；
- 后续工作流衔接。

现在普通 CRUD 直接走 BDM，相当于业务模块建立了一条独立于 Operation 的业务写入通道。

这会造成：

```text
路径 A：
UI -> BusinessModule -> Operation -> BDM

路径 B：
UI -> BusinessModule -> BDM
```

同一套业务数据存在两种写入机制。

**整改要求：**

不能只在验收报告中声明这是一个已知限制。

应该先进行 Operation 契约评估，明确：

- 通用 Create / Update / Delete 如何表达；
- 字段校验与默认值如何执行；
- 主从记录如何在同一事务中操作；
- 幂等键如何传递；
- 版本并发如何处理；
- 审计如何统一；
- 计算字段如何参与业务执行。

如果 Operation 现有契约无法表达这些操作，就应该扩展 Operation，而不是让 BusinessModule Runtime 自己承担第二套写入引擎。

---

### 三、P1：架构设计没有按原任务书落地

#### P1-006：D5 没有真正接入 C 层 UI Definition / UI Runtime

架构阻断

相关代码：

- [business-module-contract.md](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/docs/contracts/business-module-contract.md)
- [business-module-runtime-api.md](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/docs/contracts/business-module-runtime-api.md)
- [module-runtime 前端代码](https://github.com/lucas-luzj/LowCodePlatform/tree/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/frontend/src/module-runtime)

这是与我们之前设计思路差异最大的地方之一。

原来的架构是：

```text
Business Module Definition
          |
          v
      Definition
          |
          v
      UI Definition
          |
          v
      C 层 UI Runtime
          |
          v
       PC / Mobile
```

业务模块应该负责描述业务模型和业务页面定义，而真正的 UI 渲染、组件系统、交互机制、布局能力应该复用 C 层。

现在的实现则是：

```text
Business Module Definition
          |
          v
BusinessModule Runtime API
          |
          v
module-runtime 前端
          |
          v
独立渲染列表 / 表单 / 详情
```

验收报告也明确承认：

> 模块运行时工作区直接消费模块解析结果与运行时 API，但未生成 C 层 UiDefinition JSON。

这相当于又建立了一套 UI Runtime。

问题是以后平台会出现两套界面体系：

1. 传统 UI Definition + C 层 UI Runtime；
2. BusinessModule 专用 Runtime。

这会带来非常明显的长期成本：

- 两套组件定义；
- 两套表单渲染；
- 两套列表渲染；
- 两套交互机制；
- 两套权限呈现逻辑；
- 两套 PC / Mobile 适配；
- 两套组件扩展体系。

以后新增一个字段类型，可能需要修改两套渲染器。

以后新增一个表单组件，也可能需要实现两次。

**这正是我们最初希望通过协议优先和分层架构避免的问题。**

整改要求：

1. BusinessModule Definition 中的 View 应能映射到 UI Definition。
2. UI Definition 应由统一的适配器生成。
3. 模块工作区必须复用 C 层 UI Runtime。
4. 模块设计器必须复用或扩展 C 层已有组件体系。
5. 不允许继续扩展一套独立的 `module-runtime` 渲染引擎来解决问题。

---

#### P1-007：UI Definition 协议过于简单，无法支撑我们设计的交互式 UI 体系

当前 View 定义主要是：

```json
{
  "code": "sales_order_list",
  "name": "销售订单列表",
  "type": "list",
  "entity": "sales_order",
  "fields": [],
  "search_fields": [],
  "default_sort": {},
  "page_size": 20,
  "actions": [],
  "details": []
}
```

这可以描述一个基础列表页面，但还不能称为完整的 UI 定义体系。

我们之前要求的内容包括：

- 页面组件和组件属性；
- 页面布局；
- PC / Mobile 不同布局；
- 组件之间的数据绑定；
- 交互动作；
- 事件和联动；
- 条件显示；
- 表单字段布局；
- 列表列配置；
- 详情页布局；
- 权限感知的组件行为；
- 组件扩展；
- 预览和运行时一致性。

当前 Schema 没有足够的结构表达这些内容。

特别是 PC 和移动端：

**当前 View 没有独立的设备布局定义。**

虽然前端有移动端卡片展示，但这并不等于设计器已经具备 PC / Mobile 双布局设计能力。

我的判断是：当前 D5 完成的是一个销售订单专用的通用列表/表单工作区，不是任务书要求的 UI 设计器。

---

#### P1-008：计算字段的四种模式没有真正实现不同的运行语义

相关代码：

- [ComputedFieldEngine.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Domain/Runtime/ComputedFieldEngine.cs)
- [ModuleRuntimeModel.cs](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/backend/Modules/BusinessModule/BusinessModule.Domain/Runtime/ModuleRuntimeModel.cs)
- [FieldInspector.vue](https://github.com/lucas-luzj/LowCodePlatform/blob/1ecba3bdcfa06d8a9094e38c140ab60bc5cef07b/src/frontend/src/studio/FieldInspector.vue)

目前契约声明了四种计算模式：

| 模式 | 设计含义 |
|---|---|
| display | 仅展示时计算 |
| query | 查询时计算 |
| business | 业务动作执行时计算 |
| stored | 保存后持久化计算结果 |

但实际计算引擎没有根据 `field.Computed.Mode` 选择不同的执行方式。

目前计算引擎基本上是：

```text
读取记录
    -> 计算所有计算字段

创建记录
    -> 计算所有计算字段

更新记录
    -> 计算所有计算字段
```

并且 `PlatformDefinitionGenerator` 对计算字段统一执行：

```csharp
if (field.IsComputed)
{
    continue;
}
```

也就是说，计算字段全部不落库。

这就导致：

- `display` 和 `query` 没有真正区分；
- `business` 没有真正绑定业务执行阶段；
- `stored` 也没有真正持久化。

目前只是 UI 上有四个选项，运行时没有对应的四套语义。

**这是一个协议定义和运行时行为不一致的问题。**

建议不要在现有实现上简单增加几个 `if`。

应该先重新明确计算字段的执行模型：

```text
表达式定义
    |
    +-- Display Compute
    |
    +-- Query Compute
    |
    +-- Business Compute
    |
    +-- Stored Compute
```

尤其是 Stored Compute，需要考虑：

- 持久化触发时机；
- 依赖字段变更；
- 关联明细变化；
- 事务一致性；
- 历史数据重算；
- 并发更新。

---

### 四、P2：协议和功能能力存在明显缺失

这些问题不一定需要阻止所有代码继续开发，但不能被当作已经完成的能力。

#### P2-001：字段类型注册机制没有实现

我们之前明确提出：

> 常用字段类型应当作为内置组件，同时允许通过扩展机制增加新的字段类型。

目前：

- JSON Schema 使用固定 enum；
- C# 使用固定类型判断；
- 前端 `catalog.ts` 使用固定数组；
- `types.ts` 使用固定 Union Type。

例如：

```ts
export type FieldType =
  | 'text'
  | 'long_text'
  | 'integer'
  | 'decimal'
  | 'money'
  | 'boolean'
  | 'date'
  | 'datetime'
  | 'time'
  | 'enum'
  | 'reference'
  | 'multi_reference'
  | 'attachment'
  | 'image'
  | 'json'
  | 'computed';
```

这不是可扩展字段类型注册机制。

如果未来想增加：

- 手机号码；
- 身份证号码；
- 地址；
- 地理位置；
- 组织机构；
- 用户选择；
- 商品选择；
- 复杂业务对象选择；
- 自定义业务组件；

就必须修改多个核心位置。

这会直接破坏协议优先架构。

建议建立统一 Field Type Registry 契约：

```text
FieldTypeDefinition
    |
    +-- Type Identity
    +-- Value Schema
    +-- Validation Rules
    +-- Storage Mapping
    +-- Query Mapping
    +-- Default Value
    +-- UI Component Binding
    +-- Serialization
    +-- Extension Manifest
```

并明确内置字段类型和扩展字段类型的兼容规则。

#### P2-002：关系类型虽然定义了四种，实际只支持部分关系

契约声明：

- one_to_one；
- one_to_many；
- many_to_one；
- many_to_many。

但 `PlatformDefinitionGenerator` 对关系的处理只覆盖：

```csharp
one_to_one
one_to_many
```

`many_to_one` 和 `many_to_many` 没有完整的物理映射和运行时支持。

这意味着契约允许定义某些关系，但实际运行时无法完整实现。

更严重的是，设计器会让用户选择这些关系类型，容易造成“设计时支持、运行时不支持”的误导。

建议：

- 暂不支持的关系类型不能被设计器当作完整功能开放；
- 或者补齐 BDM 映射、查询、写入、关联选择和删除语义；
- 每种关系都必须有真实 PG 集成测试。

#### P2-003：Workflow 依赖没有成为完整的业务动作能力

目前 Action 类型：

```text
create
update
delete
execute_operation
navigate
export
```

没有 `start_workflow`。

虽然模块依赖定义里已经有 workflows，但动作定义无法直接启动 Workflow。

M3 报告也承认：

- 工作流审批在现有审批任务页面完成；
- 模块侧动作不包含 `start_workflow`；
- 导出第一版未实现。

这意味着当前 Workflow 集成只是通过外部 API 和既有任务页面完成了演示，不是完整的模块动作体系。

建议统一定义业务动作类型，不要只围绕销售订单当前需要的几个按钮设计。

#### P2-004：模块列表查询存在固定字段上限

运行时有：

```csharp
private const int MaxProjectionFields = 50;
```

但协议允许一个实体最多 200 个字段。

当模块配置超过 50 个可读字段时，投影会被截断。

这会造成：

- 设计器中配置的字段无法完整展示；
- 某些字段在运行时返回数据中消失；
- 用户无法理解为什么配置了字段却没有显示。

建议要么提高和动态计算投影限制，要么明确将字段数量上限纳入统一契约，而不是让 Schema 允许 200 个、运行时只支持 50 个。

---

### 五、还有一个需要优先核查的运行时问题

#### P1-009：读取模块目录会触发所有已发布模块的供给

在 `ListModulesAsync` 中，流程是：

```text
读取所有已发布模块
    |
    v
遍历每个模块
    |
    v
CreateSessionAsync
    |
    v
EnsureProvisionedAsync
    |
    v
再检查当前用户是否有 read 权限
```

也就是说，权限检查发生在平台定义供给之后。

这有两个问题：

1. 一个普通业务用户打开模块目录，就可能触发所有已发布模块的平台定义供给。
2. 即使用户根本没有某个模块的访问权限，也会先触发该模块的供给动作。

这不符合最小权限原则，也让一个只读目录 API 带有大量写入副作用。

建议：

- 模块目录读取不应默认触发全部模块的供给；
- 权限检查与供给动作必须重新设计；
- 只有明确需要运行某个模块且具备相应权限时，才触发必要的供给；
- 供给必须具有可恢复、可观测的状态。

---

### 六、开发组织方式也没有按多 Agent 任务书执行

这一点需要单独说，因为它会影响后续所有阶段。

之前的核心要求是：

> 先冻结协议，再把各层作为独立工程交给不同 Agent 实现。Agent 只能通过正式协议协作，不能跨层直接修改和依赖内部实现。

但实际提交记录显示：

| 提交 | 实际内容 |
|---|---|
| `c6ada97` | 一次性提交 D0 契约、D1 定义引擎、D3/D4 设计器等多个部分 |
| `1ed7e6d` | D2 运行时集成，同时直接引用多个现有模块的 Application 工程 |
| `1ecba3b` | D5 销售订单验收、唯一索引修复、表单默认值修复 |

这里有几个问题。

#### 1. 没有体现各 Agent 独立工程边界

后端虽然拆成了：

```text
BusinessModule.Contracts
BusinessModule.Domain
BusinessModule.Application
BusinessModule.Infrastructure
```

但 D1、D2、D3 并没有形成真正独立的工程边界。

尤其 D2 直接引用：

```xml
< ProjectReference Include="Definition.Application" />
< ProjectReference Include="BusinessData.Application" />
< ProjectReference Include="Authorization.Application" />
< ProjectReference Include="Query.Application" />
< ProjectReference Include="Operation.Application" />
```

这意味着 BusinessModule Application 对多个其他模块的 Application 层产生了直接编译依赖。

即使目前引用的是 Application 中公开的抽象接口，也需要认真评估是否应该把跨模块依赖收敛到稳定的 Contracts / Ports。

否则，其他模块内部实现变化可能影响 BusinessModule 编译和运行。

#### 2. D4 和 D5 没有形成独立的前端工程边界

当前 Studio 和 Module Runtime 都在同一个 frontend 工程内。

这本身不是绝对错误，但没有落实之前要求的：

- 独立实现；
- 独立测试；
- 独立依赖；
- 独立契约；
- 独立集成。

#### 3. 没有看到充分的协议冻结与跨 Agent 验收证据

代码里有契约文档，但我没有看到足够证据证明：

- D1 先冻结协议；
- D2 只能通过冻结协议实现；
- D3 只能通过冻结接口适配；
- D4/D5 没有擅自增加运行时语义；
- D6 独立验证了各工程的接口兼容性。

这正是之前希望通过多 Agent 独立开发解决的问题。

**建议后续不要再以“提交了多少代码、测试通过多少”作为主要完成标准。必须增加工程边界和协议一致性审查。**

---

### 七、测试结果：有一定价值，但不足以证明 Phase D 已经完成

我检查了最新 GitHub Actions。

**最新提交 CI：`1ecba3b`**

Frontend
通过

Playwright E2E
通过

Backend 全量测试
当时仍在运行

---
Workflow Run #5 · 52446310606
[查看 GitHub Actions](https://github.com/lucas-luzj/LowCodePlatform/actions/runs/52446310606)

也就是说，README 中声称的全量测试结果有验收报告记录，但在我检查最新提交时，最新 CI 的后端测试还没有结束。我不会把尚未完成的 CI 说成已经通过。

更重要的是，即使所有测试最终都通过，也不能证明上述问题不存在。

#### 当前测试覆盖的盲区

| 应有测试 | 当前审查发现 |
|---|---|
| 普通业务用户调用管理 API | 没有看到充分负向覆盖 |
| 不同角色的模块发布权限 | 没有看到完整覆盖 |
| 历史版本读取不改变当前定义 | 没有看到覆盖 |
| 历史版本和当前版本并发运行 | 没有看到覆盖 |
| 创建明细时验证父记录访问权限 | 没有看到覆盖 |
| 计算字段 Hidden / WriteOnly | 没有看到覆盖 |
| 计算字段模式差异 | 没有看到覆盖 |
| CRUD 必须经 Operation | 当前实现本身不符合 |
| UI Definition 与 C Runtime 一致性 | 当前实现明确未完成 |
| 自定义字段类型注册和扩展 | 当前实现没有完成 |

目前 1939 项后端测试、407 项前端测试和 7 条 E2E，能够说明工程具备一定测试基础。

但**测试数量不能替代架构验收和安全验收**。

销售订单这个样例也不能代表：

- 多租户隔离；
- 多部门业务；
- 多角色字段权限；
- 复杂主从关系；
- 多对多关联；
- 自定义字段类型；
- 复杂计算字段；
- 多版本并发运行；
- 多模块依赖；
- PC / Mobile 复杂页面设计。

这些才是低代码平台后续能否扩展的关键。

---

### 八、我对当前 Phase D 的重新定性

我建议不要继续使用目前的：

```text
Phase D M1 完成
Phase D M2 完成
Phase D M3 完成
Phase D 完成
```

这样的状态描述。

建议调整为：

| 阶段 | 重新定性 |
|---|---|
| D0 | 协议初步实现，待架构复核 |
| D1 | 定义引擎基础功能完成，待复核 |
| D2 | 运行时初步实现，存在 P1 问题 |
| D3 | 平台适配初步实现，写入边界未满足 |
| D4 | 基础数据模型设计器完成，扩展能力不足 |
| D5 | 销售订单工作区演示完成，通用 UI 设计体系未完成 |
| D6 | 初步测试完成，独立架构和安全验收未完成 |

**Phase D 整体状态：待整改，不予最终验收。**

---

### 九、整改优先级和建议执行顺序

我不建议现在让 Agent 继续增加功能。应该先冻结 Phase D 的新功能开发，建立一个专门的整改波次。

**Wave D-FIX-0：安全边界整改**

必须先处理：

- P1-001 管理 API 权限隔离；
- P1-003 父记录授权验证；
- P1-004 计算字段 A3 权限；
- P1-009 模块目录供给副作用。

验收标准：普通业务主体无法操作管理 API，不能通过父子关系或计算字段绕过 A3，未授权模块访问不能触发不必要的管理级写入。

**Wave D-FIX-1：版本与数据一致性**

必须处理：

- P1-002 历史版本读取副作用；
- 平台定义版本和模块版本的绑定；
- 多版本并发访问；
- 发布失败和供给失败的恢复机制。

验收标准：读取历史版本不能改变当前运行版本；新旧版本并发访问不能相互破坏。

**Wave D-FIX-2：统一业务执行体系**

必须处理：

- P1-005 CRUD 绕过 Operation；
- P1-008 计算字段执行模式；
- Workflow 动作接入；
- 主从记录的事务一致性。

验收标准：业务写入只有一条正式执行路径，计算字段定义和实际执行语义一致。

**Wave D-FIX-3：UI 体系重新收敛**

必须处理：

- P1-006 BusinessModule 与 C 层 UI Runtime 脱节；
- P1-007 UI Definition 能力不足；
- P2-001 字段类型扩展；
- PC / Mobile 布局和组件扩展机制。

验收标准：业务模块设计器产生统一 UI Definition，实际运行由 C 层 UI Runtime 渲染。

**Wave D-FIX-4：独立终审**

D6 重新建立完整的验收矩阵：

- 契约兼容性；
- 模块工程依赖边界；
- 安全与越权；
- 真实 PostgreSQL 集成；
- 真实浏览器 E2E；
- 历史版本和并发；
- PC / Mobile；
- 真实销售订单业务链路。

验收报告必须包含实际 Commit SHA、测试证据、未解决问题和明确结论。

### 十、对后续 Agent 的特别要求

这次我尤其不希望再次出现这样的情况：

Agent 收到一个很大的任务，然后自行理解、自行简化协议、自行决定实现边界，最后通过几个演示用例就宣布完成。

下一轮整改必须采用更严格的流程：

1. 每个问题先由主控确认技术方案。
2. Agent 先提交 ImplementationPlan，不能直接修改代码。
3. 明确允许修改的文件和禁止修改的模块。
4. 涉及协议变更必须先提交 ProtocolChangeRequest。
5. 每个 P1 必须有失败测试，再有修复测试。
6. 修复完成后由另一个 Agent 独立复核。
7. 不允许把未实现功能降级成“已知限制”后直接验收。
8. 不允许通过修改测试、减少测试覆盖或改变验收标准让任务转绿。

尤其是 P1-005 和 P1-006，不能因为当前销售订单能够正常操作，就认为它们可以暂时接受。

---

### 最终判断

我认为这次 Phase D 的问题不在于开发人员没有认真写代码，而在于**实现过程中逐渐偏离了平台最初的架构目标**。

当前代码已经具备一个业务模块系统的雏形，但还没有形成我们想要的：

- 统一业务定义体系；
- 统一业务执行体系；
- 统一 UI 定义与运行时；
- 可扩展字段类型体系；
- 严格的跨层协议边界；
- 可独立开发和独立验证的工程体系。

如果现在继续在这个基础上开发 Phase E，未来很可能需要付出更大的代价重新统一。

**我的建议是：暂停 Phase E，先完成 D-FIX 整改，并且不要把所有问题都交给同一个 Agent 修复。**

下一步我建议直接形成正式的《Phase D 严格审查整改任务书》，把以上问题拆成可独立投喂不同 AI Agent 的任务包，附上允许修改路径、依赖关系、修复方案、负向测试和验收标准。这样可以直接在 GitHub 中逐项执行和追踪。
