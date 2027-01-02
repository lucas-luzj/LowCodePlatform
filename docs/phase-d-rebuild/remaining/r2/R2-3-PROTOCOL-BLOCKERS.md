# R2-3 BusinessModule：协议阻塞项与当前可实现边界

- 日期：2027-01-01
- 状态：**APPROVED AMENDMENTS / IMPLEMENTATION IN PROGRESS**
- 范围：REM-BDM-001、REM-BDM-002、REM-BDM-015；A3-RESOURCE-AUTH-SPEC-001
- 当前允许：A3-protected Draft create/edit/save；Schema Validate；reference-free Compile Preview；读取既有 publication snapshot/activation pointer；按已存在 publication 执行 Activation 的源码路径（未验证）
- 当前禁止：新 Published 生产发布（无 publish API/编排）；任何 unresolved reference fallback；BusinessModule 应用执行；未经测试/审计验证的 Activation 不得标记为生产可用；未授权管理 API

> **Compile Preview 能力边界**：当前 `BusinessModuleDraftCompiler` 只生成确定性的草稿绑定/引用预览元数据（包括精确引用收据与预览 artifact 摘要），不生成可执行业务应用、Query/Operation/UI 编译产物。`content_hash` canonical preimage 已按 R2-DEC-07 冻结并接入服务端校验；预览 `artifact_hash` 仍仅绑定该次预览元数据，不可作为生产发布完整性证明。当前 exact-reference resolver 默认对所有非空引用 fail-closed，因此只有无引用 Draft 可成功 validate/compile-preview。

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

负责人已批准 R2-DEC-06；A3 Registry、Schema 1.1.0、migration 016 与测试源码已提交。Draft create/edit/validate/read API 已按动作接入 PDP，仍需执行测试并补齐 publish/activate/history/publication 其余端点的逐动作审计。\n\n当前 A3 的 ResourceAuthorizationRegistry 已登记：

- application：discover、access、admin
- page：read、interact、design、publish
- business_module：create、edit_draft、validate、publish、activate、read_draft、read_history、read_publication

所有动作必须按 business_module resource 精确匹配；不得粗略映射为 application.admin。未实现的管理入口保持 fail-closed。

**批准方案（R2-DEC-06）：** 新增 business_module resource type，resource identity 为 application_id + module_code，动作采用上列八项；publish/activate 为 high-risk actions。未自动授予任何角色权限；显式 deny 优先，未知 resource/action 拒绝。

1. 是否新增 business_module resource type 与上述 action allowlist；
2. 资源 ID 的规范形式（建议以 application + module_code 为唯一定位，但需明确数据库/请求语义）；
3. 模块管理员如何映射为全部动作，及其与 application.admin 的关系；
4. 每个动作的审计事件、缓存/高风险策略及错误码映射；
5. 对现有 A3 application/page policy 的向后兼容要求。

Draft create/edit/validate/read 已逐动作接入 PDP；尚未完成的 publish/activate/history/publication 入口仍不得开放。PlatformAdmin-only 临时接口不能替代逐动作 A3 授权。

## 3. R2-DEC-07 content_hash canonicalization (IMPLEMENTED_NOT_VERIFIED)

原始问题是 content_hash 自引用及服务端维护字段是否纳入 preimage。负责人已批准 R2-DEC-07，并冻结根级排除字段与 RFC 8785 JCS canonicalization。

负责人已批准 R2-DEC-07。已新增 RFC 8785 JCS canonicalizer，服务端重算 SHA-256，并在 Draft service 与 PostgreSQL repository 两个边界校验；新增哈希单元测试源码。测试尚未执行，仍标记 NOT_VERIFIED。

批准语义（R2-DEC-07，已批准）：

1. canonicalization 使用 RFC 8785 JCS；对象 key 按 UTF-16 ordinal 排序，数组顺序保留，数字采用 IEEE-754/ECMAScript 兼容最短表示，字符串按 JCS 规则编码。
2. 根级 preimage 排除：content_hash、draft_revision、created_at、updated_at、created_by、updated_by、artifact_hash、publication_id、published_at、diagnostics；嵌套业务对象中同名字段不排除。
3. 服务端在 Draft service 与 Repository 两个边界重新计算 SHA-256；客户端提交的 hash 必须与服务端计算结果及定义内 content_hash 一致，否则拒绝。
4. hash 格式为 sha256:<lowercase hex>；重复 object property、非有限数字和无法 canonicalize 的内容拒绝。
5. Compile Preview artifact 先固定 compiler/schema version、application/module identity、draft revision、content_hash 与精确版本引用，再对 canonical artifact JSON 计算 SHA-256。后续发布工件仍须绑定 publication snapshot 与完整验证收据。

BusinessModuleDefinition Schema 已升至 1.1.0，新增 x-content-hash amendment 元数据；新增跨语言固定 vectors。当前代码已实现 Draft content hash 校验与 Compile Preview canonical artifact hash，但尚未执行编译/测试，仍为 NOT_VERIFIED。
## 4. 下一步

1. 按项目负责人 2027-01-01 的开发优先、验证后置指令，继续完成 R2 中不依赖未批准协议的实现；开发期间不等待 CI。
2. 集中测试阶段再执行 backend build/test、真实 PostgreSQL 集成测试、frontend、Playwright 与 GitHub Actions；失败修复根因，不弱化断言、不用 Mock 替代 PostgreSQL。
3. 为 entity/relationship/computed_field/query_definition/ui_definition/permission_definition/storage_mapping/operation/bep/workflow 实现逐类型 exact-version reference adapters，返回精确 artifact_hash/mapping_version；缺少 adapter 继续 fail-closed。
4. 在 reference adapters 和真实 compile artifact 完成后，再实现 publish API/发布编排/完整审计；Activation 只允许指向已存在 immutable publication，未验证前不得标记生产可用。
5. 执行 Draft API、hash、并发/不可变性与真实 PostgreSQL tests；失败修复根因，不弱化门禁。

## 5. 2027-01-02 批准后实施进度

### R2-DEC-06
- A3 Registry/Contract constants 新增 business_module 与八个动作；publish/activate 标记 high-risk。
- resource-policy schema 1.1.0、正反向 vectors、migration 016、迁移执行器与测试数据库已更新。
- Draft create/edit/validate/read API 已按 A3 create/edit_draft/validate/read_draft 接线；现有 publication read/activate 也有 A3 动作检查。新增 Draft API 集成测试源码未执行；publish API/发布编排与 read_history 等剩余管理入口未实现，整体状态 IMPLEMENTED_NOT_VERIFIED。

### R2-DEC-07
- 新增 BusinessModuleContentHasher：对象 key ordinal 排序、数组顺序保留、根级服务元数据排除、重复属性拒绝、非有限数字拒绝、SHA-256。
- Draft service 与 PostgreSQL repository 均重新计算并比较 content_hash，客户端不再能仅提交任意格式正确的 hash。
- 新增 canonicalization/hash invariants 单元测试，并更新 Draft service / repository 集成测试 fixture。
- 尚未执行编译、单测或真实 PostgreSQL；状态 IMPLEMENTED_NOT_VERIFIED。

### R2-DEC-08
- 新增 migration 017：publication_snapshot 与 activation_pointer 两张表；发布快照外键绑定 Published module_version，DB trigger 强制 snapshot JSON 身份/hash/version 与 Published module_version 一致并禁止快照更新/删除；activation pointer 使用独立 activation_revision，且只能指向同模块 publication、禁止删除。
- 新增 PublishedSnapshot 与 ActivationPointer 两份独立 JSON Schema/vectors；原 publication job schema 升至 1.1.0，移除 activated/activated_at 权威字段。
- 新增 PostgresBusinessModulePublicationRepository：PublishAsync 仅接受 Ready 版本并在单事务内写 Published metadata + immutable snapshot；ActivateAsync 按 expectedActivationRevision 更新指针，支持回滚到既有 publication；ResolveActivePublicationAsync 只通过 activation_pointer 精确联接 publication_id，不存在 latest fallback。
- 新增 PostgreSQL 集成测试源码覆盖发布快照、激活 revision、陈旧 revision 拒绝与快照不可变；尚未执行。
- 现有 publication read、activate（A3 activate）与 active snapshot read 路由已接线，但尚未执行真实 PostgreSQL/API 测试；publish API、完整 publication job/receipt orchestration 与发布审计仍未完成；状态 IMPLEMENTED_NOT_VERIFIED。

## 10. Draft management API vertical slice (IMPLEMENTED_NOT_VERIFIED)

- Platform.Api now references BusinessModule.Application and registers the offline BusinessModule JSON Schema validator, draft compiler/service, PostgreSQL draft repository and a fail-closed exact-reference resolver.
- Added A3-protected routes:
  - `POST /api/v1/management/applications/{applicationCode}/business-modules/{moduleCode}/versions/{moduleVersion}/draft` uses `create` for initial module/version and `edit_draft` for subsequent revisions, verifies application/module/version, expected next revision and canonical content hash, then persists a structurally valid Draft.
  - `POST .../validate` and `POST .../compile-preview` use `validate` and return validation diagnostics/preview without publishing.
- Save Draft intentionally does **not** resolve upstream references: drafts may be authored before referenced entity/query/operation/workflow/UI artifacts are published. Validation and compile-preview still resolve every reference fail-closed. The current default resolver returns unavailable for all non-empty references until exact adapters for each target type are implemented; therefore a reference-bearing draft can be saved but cannot yet validate or compile successfully.
- No BusinessModule publish endpoint is exposed. Activation remains limited to an existing immutable publication snapshot; this work does not provision upstream artifacts or bypass publication/activation gates.
- Added Ui.IntegrationTests source for A3 denial-before-write, saving with unpublished references, validation/compile-preview rejection of unresolved references, and successful validate/compile-preview for a reference-free draft. Tests/build/CI not yet run.

## 8. BusinessModule publication history route (IMPLEMENTED_NOT_VERIFIED)

- `IBusinessModulePublicationRepository.ListPublicationsAsync` 与 PostgreSQL 实现按精确 application/module 返回不可变 publication snapshots，按 module_version/published_at 倒序；默认上限 100，调用方只能请求 1–100，不支持无界读取。
- 新增 `GET /api/v1/management/applications/{applicationCode}/business-modules/{moduleCode}/history`，读取前执行 A3 `business_module + read_history`，并记录 `business_module.read_history` 审计摘要（仅数量与 limit，不含 snapshot payload）。
- 新增 `GET /api/v1/management/applications/{applicationCode}/business-modules/{moduleCode}/publications/{publicationId}`，执行 A3 `read_publication`，并在响应前校验 publication 的 application/module scope，防止跨模块 publication IDOR；审计只记录 publication id/version，不记录 snapshot 内容。
- `create`、`edit_draft`、`read_draft`、`validate`、`compile_preview`、`read_history`、`read_publication`、`read_active_publication` 与 `activate` 成功/拒绝结果均记录独立审计摘要；只包含版本、修订号、hash、数量、publication id/revision 等元数据，不包含 draft/snapshot 业务内容。
- 新增 Ui Integration test 源码覆盖 read_history/read_publication deny/permit、精确 publication snapshot、跨模块 IDOR 拒绝与超限拒绝；尚未执行。
- 这不代表发布编排/Publish API/上游 exact-reference adapters 已完成；production publish remains unavailable。
