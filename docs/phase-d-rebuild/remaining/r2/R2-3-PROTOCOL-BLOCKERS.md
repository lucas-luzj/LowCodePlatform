# R2-3 BusinessModule：协议阻塞项与当前可实现边界

- 日期：2027-01-01
- 状态：**DRAFT / 不代表协议变更已获批准**
- 范围：REM-BDM-001、REM-BDM-002、REM-BDM-015；A3-RESOURCE-AUTH-SPEC-001
- 当前允许：Draft / Schema Validate / exact-reference validation / Compile Preview
- 当前禁止：Published 生产发布、Activation、Runtime resolution、未授权管理 API

> **Compile Preview 能力边界**：当前 `BusinessModuleDraftCompiler` 只生成确定性的草稿绑定/引用预览元数据（包括精确引用收据与预览 artifact 摘要），不生成可执行业务应用、Query/Operation/UI 编译产物，也不证明 `content_hash` 的完整性。预览 `artifact_hash` 仅绑定该次预览元数据；在 canonical preimage 协议冻结前不得将其用作生产信任或发布完整性证明。

## 1. 已落地的实现

当前 main 已具备以下代码：

- BusinessModule.Contracts：定义、精确版本引用、诊断、草稿持久化契约。
- BusinessModule.Application：冻结 Schema 校验、精确引用检查、确定性 Compile Preview、Draft 保存服务。
- BusinessModule.Infrastructure：PostgreSQL 草稿 Repository、迁移 Runner。
- database/migrations/014_business_module_draft.sql：模块身份/版本表、修订号、内容哈希格式约束、版本指针一致性约束、已发布/归档版本不可变触发器。
- PostgreSQL 集成测试：首次创建、修订递增、过期 revision 冲突、同修订并发、首次创建竞争、迁移幂等、已发布行不可变。

以上代码仍以 GitHub Actions 和真实 PostgreSQL 集成测试结果为准。代码存在不等于门禁通过。

## 2. 阻塞一：REM-BDM-015 的逐动作授权无法由当前 A3 Registry 表达

REM-BDM-015 冻结动作集合：

- module:create
- module:edit_draft
- module:validate
- module:publish
- module:activate
- module:read_draft
- module:read_history
- module:read_publication

当前 A3 的 ResourceAuthorizationRegistry 只登记：

- application：discover、access、admin
- page：read、interact、design、publish

因此当前 A3 无法对上述 module actions 逐项建模。将所有动作粗略映射为 application.admin 会丢失 REM-BDM-015 要求的动作粒度；把 module actions 直接加入 Registry 又会改变 A3 冻结资源/动作契约。

**不得自行选择其中一种实现。** 在模块管理 API 开发前，需要批准协议变更，明确：

1. 是否新增 business_module resource type 与上述 action allowlist；
2. 资源 ID 的规范形式（建议以 application + module_code 为唯一定位，但需明确数据库/请求语义）；
3. 模块管理员如何映射为全部动作，及其与 application.admin 的关系；
4. 每个动作的审计事件、缓存/高风险策略及错误码映射；
5. 对现有 A3 application/page policy 的向后兼容要求。

在批准前，草稿服务只能作为内部 Application service，不暴露给普通业务主体的 HTTP 管理端点。PlatformAdmin-only 临时接口也不能替代逐动作 A3 验收。

## 3. 阻塞二：BusinessModule content_hash 的哈希输入尚未明确

当前冻结 Schema 将 content_hash 放在 BusinessModuleDefinition JSON 文档内部，同时该文档还包含 draft_revision、updated_at 等服务端维护字段。若对整个 JSON 直接计算哈希，会产生 content_hash 自引用；若随意排除字段，则会自行定义新的协议语义。

当前 Draft service 仅校验请求 envelope 的 ContentHash 与定义 JSON 中 content_hash 字段相等，并由数据库校验其 sha256:<64 lowercase hex> 形状；**尚未声称或实现服务端可复算的内容哈希校验**。

需要冻结：

1. canonical JSON 规则（对象属性排序、数组顺序、数字规范化、字符串转义、重复属性处理）；
2. 哈希 preimage 明确排除的服务端字段（至少需决定是否排除 content_hash、updated_at、draft_revision）；
3. 创建/修订时由客户端提交还是服务端重算 hash；
4. Compile Preview 的 artifact_hash 如何绑定 content_hash 与编译器/schema/精确引用；
5. 正反向哈希向量与跨语言复算向量。

在此语义冻结前，content_hash 只能作为不可信输入元数据保存，不得用于证明内容完整性、信任上游绑定或生产发布。

## 4. 下一步

1. 按项目负责人 2027-01-01 的开发优先、验证后置指令，继续完成 R2 中不依赖未批准协议的实现；开发期间不等待 CI。
2. 集中测试阶段再执行 backend build/test、真实 PostgreSQL 集成测试、frontend、Playwright 与 GitHub Actions；失败修复根因，不弱化断言、不用 Mock 替代 PostgreSQL。
3. 提交并评审上述两个协议变更请求。它们未获批准前，不得开放管理 API、逐动作授权、审计动作链或发布 Job。
4. 继续完善允许范围内的 Draft persistence、Schema vectors、并发/不可变性和精确引用检查；生产 Published、Activation、Runtime resolution 保持 fail-closed。
