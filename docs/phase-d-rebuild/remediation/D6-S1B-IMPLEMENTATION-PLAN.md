# D6-S1B 实施计划（Runtime UI 授权与发布边界整改）

**任务编号：** D6-S1B（审查项 AUD-D6-001、AUD-D6-002；关联 AUD-D6-003、AUD-D6-004、AUD-D6-005）
**状态：** `PLAN_SUBMITTED`（等待负责人批准；未批准前不修改业务代码）
**关联分支：** `fix/d6-s1-e2e-operation`（当前 `5cf4ece` 含 E2E 迁移 + 被审查否决的临时运行时端点实现，待按本计划拆分/重做）
**基线：** `main` @ `9c0dc61`
**编写日期：** 2026-12-31
**编写角色：** D0 主控 Agent（只读调查）

---

## 0. 结论摘要

| 审查项 | 审查结论 | 本计划处置 |
|---|---|---|
| AUD-D6-001 运行时 UI 读取缺应用级授权 | P1 阻断 | 在 A3 增加**应用级访问评估**（唯一授权权威，复用现有 `auth.access_policy` 实体策略，无新表/无新资源类型），运行时端点必须通过 A3 应用级门禁，`RequireBusinessPrincipalContext` 只做身份校验不作为授权 |
| AUD-D6-002 运行时返回草稿 | P1 架构阻断 | 引入**显式发布门禁**（最小过渡切片）：仅 `status='published'` 的定义可被运行时读取；任何保存自动回退为 `draft`；新增管理端 `publish` 端点（仅 PlatformAdmin）；未发布返回 `404 UI_DEFINITION_NOT_PUBLISHED`。不宣称完整 REM-UI-006（无可变版本历史/版本绑定），登记为协议增量并明确过渡边界 |
| AUD-D6-003 E2E SQL fixture | P2 非阻断 | 保留 SQL 仅作 E2E 测试播种；抽公共 fixture helper（seed 与 spec 共用），`definition_version`/`mapping_version` 改为从库内实际发布版本/映射解析，不写死 |
| AUD-D6-004 DEC-06 遗留 | P1 后续 | 原样保留在报告残留清单；D6-S1 通过 ≠ DEC-06 完成 |
| AUD-D6-005 远程 CI | 待执行 | D6-S1C：开 PR → GitHub Actions 全量 CI（含 e2e / merge-gate）→ 独立安全审查 → 负责人确认合并 |

**不合并、不扩范围**：本计划只修复运行时 UI 读取的授权与发布边界，不实现 UI 版本历史/发布工件绑定（REM-UI-006 完整版）、不改表达式引擎（对象值能力仍为已披露缺口）、不改 DEC-06 其余项。

---

## 1. 事实基线（代码证据）

| 事实 | 证据 |
|---|---|
| A3 策略模型只有**实体级**策略：`auth.access_policy(application_id, entity_code, role_code, effect, record_scope, field_policies…)`；无应用级/页面级/模块级资源 | `database/migrations/004_authorization_schema.sql:53-62`；`AuthorizationModels.cs:96-120`（`EntityAccessPolicy`、`AuthorizationRequest(Principal, ApplicationId, ApplicationCode, EntityCode, Action, RequireAggregate)`） |
| PDP 仅按 `(applicationId, entityCode, roleCodes)` 查策略，无匹配即 `Deny(AUTH_FORBIDDEN)`；`RequireBusinessPrincipalContext` 只校验"已认证且非 bootstrap 凭据" | `DefaultAuthorizationPdp.cs:27-78`；`AdminIdentity.cs:82-93` |
| 策略存储仅有 `ListPoliciesAsync(applicationId, entityCode, roleCodes)` 与 `SavePolicyAsync`，无按应用列举能力 | `AuthorizationAbstractions.cs:56-67`；`PostgresAuthorizationPolicyStore.cs:16-35,76-110`；`InMemoryAuthorizationPolicyStore.cs` |
| `ui.ui_definition` 已有 `status` 列且约束 `('draft','published','archived')`，但**从未写入过 published**；每 `(application_id, page_id)` 仅一行（`revision` 原地自增），无版本历史表 | `007_ui_definition.sql:8-24`；`UiDefinitionStore.cs:147-215`（插入恒 `'draft'`，更新不写 `status`） |
| 管理端 UI 定义仅 5 个路由（list/get/save/validate/preview），全部 `PlatformAdminPolicy`；无发布端点；`GetAsync` 无状态过滤 | `UiDefinitionEndpoints.cs:40-85`；`UiDefinitionStore.cs:30-55` |
| 运行时页面宿主经管理端 GET 加载定义 → PCR-001 收紧后业务主体 403，运行时报文 `forbidden` | `RuntimePageHost.vue:479`（改前 `client.get`）；E2E 实测 `Platform administrator permission is required to access this endpoint.` |
| 所有已认证 HTTP 请求由 `AuditMiddleware` 记入 `auth.audit_event`（`http.request` + 方法/路径/结果） | `AuditMiddleware.cs:24-67`；`Program.cs:88` |
| UI 定义引用不落数据：定义为 JSON 文档（页面/视图/组件/绑定/交互），不含业务记录数据；数据访问由 BQM/Operation 在调用时经 A3 PDP 逐实体/字段授权 | `UiDefinitionStore` 仅存 `content JSONB`；`QueryValidator.cs:148-260`；`OperationRuntime.cs` PDP 调用 |
| `allowed_page_ids` 仅是前端交互跳转白名单（`interaction-runtime`），不是服务端授权 | `interaction-runtime/runtime.ts:981`、`types.ts:436` |
| 既有协议草案：REM-UI-006（Batch A，READY_FOR_FREEZE）"已发布 UI 工件/版本绑定/管理运行面分离"；REM-BDM-011（Batch B）"UiDefinition 不可变版本/发布/精确读/引用校验"；REM-BDM-012（Batch B）"Permission Definition 版本" | `remaining/r1/R1-PROTOCOL-REGISTER.md`（§REM-UI-006、§REM-BDM-011/012）；`REM-005-ui-adapter/PROTOCOL-CHANGE-REQUEST.md:74-99` |

**根因**：PCR-001 把管理面整体收紧为 PlatformAdmin，暴露了平台此前从未把"UI 定义管理读取"与"运行时读取"分离，且 UI 定义从未有发布状态流转（status 列只是占位）。D6-S1 的临时实现只解决了"403→200"，没有建立授权边界与发布边界，审查否决成立。

---

## 2. 设计总览（两层门禁）

```
运行时读取请求 GET /api/v1/runtime/applications/{app}/ui-definitions/{pageId}
   │
   ├─ ① 认证 + 业务主体校验（RequireBusinessPrincipalContext：拒绝 bootstrap Admin key）
   │        └─ 不是授权，仅身份前提
   ├─ ② 解析应用（definition.application，按 applicationCode → applicationId；未知 404）
   ├─ ③ A3 应用级授权（新：IApplicationAccessEvaluator → 复用 auth.access_policy）
   │        └─ 主体在该应用无任何生效 permit 策略 → 403 AUTH_FORBIDDEN
   └─ ④ 发布门禁（UiDefinitionStore.GetPublishedAsync：仅 status='published'）
            └─ 无已发布定义（不存在或仅草稿）→ 404 UI_DEFINITION_NOT_PUBLISHED
   → 200 UiDefinitionRecord（published revision / content_hash / content）
```

写路径（仅管理面，PlatformAdmin）：

```
PUT  /api/v1/management/applications/{app}/ui-definitions/{pageId}          保存草稿（status 恒为 draft）
POST /api/v1/management/applications/{app}/ui-definitions/{pageId}/publish  发布当前修订（status → published，需 expected_revision）
```

---

## 3. 七个问题的明确回答

### Q1. 普通业务主体通过什么规则获得某个应用的 UI 读取权限？

**规则（唯一权威：A3）**：主体在该应用拥有**至少一条生效的 `permit` 实体访问策略**（`auth.access_policy` 中 `application_id = 目标应用`、`is_active = TRUE`、`effect = 'permit'`、`role_code ∈ 主体角色`），且主体 `IsActive`、角色非空。否则拒绝（`403 AUTH_FORBIDDEN`）。

- 实现位置：`Authorization.Application` 新增 `IApplicationAccessEvaluator`（或 `IAuthorizationPdp` 新方法 `EvaluateApplicationAccessAsync`），内部调用策略存储新增的按应用列举方法；`Platform.Api` 只消费决策结果，不自行写 SQL/规则。
- 策略存储：`IAuthorizationPolicyStore` 增加 `ListPoliciesByApplicationAsync(applicationId, roleCodes, ct)`（SQL：`WHERE application_id=@app AND is_active AND role_code = ANY(@roles)`，沿用现有 `ListActivePoliciesSql` 字段集）；`PostgresAuthorizationPolicyStore` 与 `InMemoryAuthorizationPolicyStore` 同步实现；`Authorization.UnitTests` 覆盖。
- 明确**不采用**：把 `RequireBusinessPrincipalContext` 当授权；在端点里自写角色/策略判断；给测试主体全部加管理员角色。
- 明确**不改**：A3 现有实体级 PDP 判定、`auth.access_policy` 表结构、策略契约（`EntityAccessPolicy`/`FieldPolicyRule`）。
- 说明：该规则是 REM-BDM-012（Permission Definition 版本/页面级资源权限）落地前的过渡授权语义——"能访问应用内任一实体的主体可读取该应用的页面定义元数据"；页面内业务数据的访问仍由 BQM/Operation 按实体/字段 PDP 逐次判定（见 Q4）。

### Q2. 如何防止主体读取其他应用的 UI 定义？

- 路由以 `applicationCode` 为作用域，端点先按 `applicationCode` 解析出 `applicationId`（未知应用 404 `APPLICATION_NOT_FOUND`，与 BQM 一致），再对该 `applicationId` 执行 A3 应用级评估；**绝不以客户端传入的 code 直接查内容后再授权**。
- 策略评估按 `application_id` 精确匹配：主体仅在应用 A 有 permit → 访问应用 B 时 A3 返回拒绝（403），响应体不含任何定义内容。
- 存储查询本身也按 `application_id + page_id` 限定（`GetPublishedAsync` 走 `application_code` join），不存在跨应用 page_id 串读。
- 负向测试：仅应用 A 有策略 → 请求应用 B 的页面 403 且响应不含 content；两应用都有策略但页面只在 A → 请求 B 同 pageId 返回 404；同一主体跨应用切换授权即时生效（每次请求重新评估，无缓存）。

### Q3. 如何防止业务主体读取未发布的 UI 草稿？

采用**显式发布门禁**（利用既有 `status` 列，无 Schema 变更）：

1. **保存即草稿**：`UiDefinitionStore.SaveAsync` 的更新 SQL 增加 `status = 'draft'`（插入已是 `'draft'`）。已发布页面一旦被编辑保存，立即从运行时面消失（fail-closed），直到重新发布。
2. **显式发布**：新增管理端端点 `POST /api/v1/management/applications/{applicationCode}/ui-definitions/{pageId}/publish`，请求 `{ "expected_revision": N }`：
   - 仅 `PlatformAdminPolicy` 可调用（位于管理端分组内）；
   - 行锁 + `WHERE revision = @expected_revision` 乐观并发；修订不匹配 → 409 `UI_REVISION_CONFLICT`；页面不存在 → 404 `UI_DEFINITION_NOT_FOUND`；
   - 更新 `status='published'`、`updated_at/updated_by`；同一修订重复发布幂等返回当前记录；
   - 发布内容即当前修订内容（保存时已通过 `UiDefinitionValidator` 校验）。
3. **运行时只读已发布**：`UiDefinitionStore.GetPublishedAsync(applicationCode, pageId)` 增加 `AND d.status = 'published'`；运行时端点只调用该方法。草稿/不存在统一返回 `404 UI_DEFINITION_NOT_PUBLISHED`（不区分"存在草稿"与"不存在"，避免草稿存在性泄漏；响应体不含 content）。
4. **过渡限制（如实记录，不宣称 REM-UI-006 完成）**：当前存储每 `(app,page)` 仅一行、`revision` 原地自增，**没有不可变发布版本历史与版本绑定**；"已发布"语义是"当前修订被显式标记为 published，且任何编辑都会使其失效"。完整的不可变发布工件/精确版本绑定/历史不漂移由 REM-UI-006 + REM-BDM-011 承担（见 Q5）。
5. 拒绝的备选方案：
   - 保持"读最新保存内容"→ 违反 D3 裁决与 AUD-D6-002，否决；
   - 现在直接做完整发布工件（新表/迁移 011/版本绑定）→ 属 REM-UI-006/BDM-011 完整范围，需要 R1 冻结与更大设计，不在 D6-S1B 最小整改内；列为后续协议工作；
   - 不做运行时读取、等完整发布机制 → 运行时页面与 CI E2E 持续不可用，且无法验证迁移，否决。

### Q4. UI 定义中的实体、查询、Operation 引用是否需要额外权限验证？

- **数据与动作**：页面定义只含 UI 元数据（视图/组件/绑定/交互/引用名），不含业务记录数据。页面运行时发出的查询/操作分别由 BQM（`QueryValidator` 逐实体 PDP + 字段用途）与 Operation（PDP + 记录级授权）在调用时强制授权；未授权实体/字段/操作会在数据面被拒绝，不依赖页面读取授权。
- **元数据可见性**：读取页面定义会暴露该应用内的实体名/字段标签/操作名等设计元数据。D6-S1B 采用应用级门禁（有应用内任一 permit 即可读页面元数据）；"仅返回页面引用资源均被授权/按视图过滤"的更细粒度规则依赖 REM-BDM-012 的权限定义（页面/资源级权限）与 REM-UI-005 字段权限状态，**本次不做**，在报告中记为已知限制。
- **边界**：`validate`/`preview` 仍在管理面（PlatformAdmin）；`allowed_page_ids` 仅是前端交互白名单，不参与服务端授权；运行时端点不返回任何业务数据。

### Q5. 如何与 D5 的 UiDefinition 版本化及 BusinessModule 发布机制衔接？

- D6-S1B 是 **REM-UI-006（管理/运行面分离 + 已发布只读）与 REM-BDM-011（发布/草稿分离）的最小过渡切片**，与其方向一致、不另起体系：
  - 运行时路由保持 `/api/v1/runtime/applications/{app}/ui-definitions/{pageId}`，响应沿用 `UiDefinitionRecord`（含 `status`、`revision`、`content_hash`），后续 REM-UI-006/BDM-011 可在不破坏该路由的前提下扩展精确版本参数/返回绑定信息；
  - 发布入口放在管理面 `ui-definitions/{pageId}/publish`，未来可扩展为生成不可变发布工件（`publication_id`/`version`/`content_hash`）并把 `status` 列替换为发布指针表；
  - BusinessModule 发布（REM-003/REM-BDM-003）将把模块版本精确绑定到 UiDefinition 版本/哈希；D6-S1B 不实现模块绑定，也不宣称模块发布可用；
  - DEC-05 的第一批（Query/UiDefinition 版本化）由 REM-BDM-011 承担；D6-S1B 的 publish 端点与新运行时路由需在 R1 协议登记册登记为 `REM-UI-006` 部分实现（见 §6），R1 冻结清单与负责人批准前不视为协议冻结。
- 与 D5 前端职责保持一致：`UiDefinitionApiClient.get()` 管理端（设计器）、`getRuntime()` 运行时（`RuntimePageHost`）；预览仍走管理面，不使用 `mock:true` 冒充生产。

### Q6. 如果发布工件机制尚未完成，临时过渡方案的安全边界是什么？

| 边界 | 约束 |
|---|---|
| 谁能发布 | 仅 `PlatformAdmin`（bootstrap 管理凭据或 `ops_admin`/`platform_admin` 角色）；业务主体调用 publish 返回 403 `AUTH_ADMIN_PERMISSION_REQUIRED` |
| 运行时能读到什么 | 仅 `status='published'` 的当前修订内容；草稿/未发布/已编辑失效一律 404 `UI_DEFINITION_NOT_PUBLISHED`，不返回任何草稿内容 |
| 谁能读运行时 | 已认证业务主体（拒绝 bootstrap Admin key）+ A3 应用级授权通过；否则 401/403 `AUTH_FORBIDDEN`，响应不含 content |
| 编辑与发布一致性 | 保存（PUT）原子置 `status='draft'`；发布需 `expected_revision` 匹配（409 冲突）；并发保存/发布由行锁串行化 |
| 审计 | 发布/保存请求均由 `AuditMiddleware` 记入 `auth.audit_event`（`http.request`：主体、方法、路径、状态码、correlation id） |
| 不提供的保证（明确记录） | 无不可变发布快照、无版本历史/回滚、无版本绑定/防漂移、无模块级发布绑定——这些属 REM-UI-006 / REM-BDM-011，D6-S1B 不宣称满足 |
| 回滚 | 若需撤回：管理端将页面改为草稿（保存）即从运行时面移除；发布端点无副作用写业务数据 |

### Q7. 如何保证管理端仍然只有 PlatformAdmin 可以访问？

- 管理端分组保持 `.RequireAuthorization(PlatformAdminPolicy.Name)` 不变，新增 `publish` 路由加入同一分组；不修改现有 5 个管理路由的任何授权。
- 测试补充（真实 PG + HTTP）：业务主体对 list/get/save/validate/preview/**publish** 全部 403 `AUTH_ADMIN_PERMISSION_REQUIRED`；匿名 401；bootstrap Admin key 仍可用（既有测试回归）；管理端 GET 返回草稿（含未发布内容）仅管理员可见。
- 前端 `UiDefinitionApiClient.get/save/validate/preview/list/publish` 仍只用于设计器/管理场景；`RuntimePageHost` 仅调用 `getRuntime`。

---

## 4. 详细设计与变更范围

### 4.1 后端 A3（Authorization 模块）

| 文件 | 变更 |
|---|---|
| `Authorization.Application/Abstractions/AuthorizationAbstractions.cs` | `IAuthorizationPolicyStore` 增加 `ListPoliciesByApplicationAsync(Guid applicationId, IReadOnlyCollection<string> roleCodes, CancellationToken)` |
| `Authorization.Infrastructure/Persistence/PostgresAuthorizationPolicyStore.cs` | 实现上述方法（复用现有列投影与参数化风格，SQL 仅按 `application_id` + `role_code = ANY(@role_codes)` + `is_active`） |
| `Authorization.Application/Services/InMemoryAuthorizationPolicyStore.cs` | 同步实现（单元测试用） |
| `Authorization.Application/Abstractions/ApplicationAccessAbstractions.cs`（新） | `IApplicationAccessEvaluator` + `ApplicationAccessDecision`（Permit/Deny，含 reason code，仅字段/原因不含数据） |
| `Authorization.Application/Services/DefaultApplicationAccessEvaluator.cs`（新） | 规则：主体 null/`!IsActive` → Deny；角色为空 → Deny；无生效 permit 策略 → Deny；否则 Permit（角色比较忽略大小写；deny-only 不授予；仅 `effect='permit'` 计数） |
| `Authorization.Application/DependencyInjection/AuthorizationApplicationServiceCollectionExtensions.cs` | 注册 `IApplicationAccessEvaluator` 单例 |

不改：`Authorization.Contracts`（`EntityAccessPolicy`、`AuthorizationRequest`、错误码常量复用 `AUTH_FORBIDDEN`）、`auth.access_policy` 表结构与迁移、现有 PDP 判定。

### 4.2 后端 UI 定义存储与端点（Platform.Infrastructure / Platform.Api）

| 文件 | 变更 |
|---|---|
| `Platform.Infrastructure/Ui/UiDefinitionStore.cs` | ① `SaveAsync` 更新 SQL 增加 `status = 'draft'`；② 新增 `PublishAsync(applicationCode, pageId, expectedRevision, operatorId)`（事务 + `FOR UPDATE`，缺失 404 / 修订冲突 `UiRevisionConflictException` / 更新 `status='published'`、`updated_at`、`updated_by`，已发布同修订幂等返回）；③ 新增 `GetPublishedAsync(applicationCode, pageId)`（`AND d.status = 'published'`）；④ 新增 `UiDefinitionNotPublishedException` 或返回 null 由端点映射 |
| `Platform.Infrastructure/Ui/UiErrorCodes.cs`（或现有常量类） | 新增 `UiDefinitionNotPublished = "UI_DEFINITION_NOT_PUBLISHED"`（复用现有 `UI_DEFINITION_NOT_FOUND`、`UI_REVISION_CONFLICT`） |
| `Platform.Api/Endpoints/UiDefinitionEndpoints.cs` | ① 管理组新增 `POST /{pageId}/publish`（`PublishUiDefinitionAsync`，body `{ expected_revision }`，`AdminIdentity.RequireOperatorId` 记操作人，409/404/400 语义与既有 save 一致，OpenAPI `.Produces`）；② 运行时路由 `GET /api/v1/runtime/applications/{applicationCode}/ui-definitions/{pageId}` 改为：`RequireBusinessPrincipalContext` → 解析应用（注入 `IApplicationRepository.GetByCodeAsync`，未知 404 `APPLICATION_NOT_FOUND`）→ `IApplicationAccessEvaluator.EvaluateAsync` 拒绝 403 `AUTH_FORBIDDEN` → `store.GetPublishedAsync` 为 null 返回 404 `UI_DEFINITION_NOT_PUBLISHED` → 200 记录 |

端点依赖注入检查：`UiDefinitionEndpoints` 方法参数注入即可（minimal API 参数注入），`IApplicationRepository` 与 `IApplicationAccessEvaluator` 已在 DI 中（需确认 `Program.cs` 已注册 `IApplicationRepository`——`RecordIdentityResolver` 使用中，已注册）。

### 4.3 前端（C 层）

| 文件 | 变更 |
|---|---|
| `src/frontend/src/shared/api-client/ui-definition-api.ts` | 保留 `getRuntime`；`RuntimePageHost` 继续调用 `getRuntime`；可选新增 `publish(applicationCode, pageId, expectedRevision)` 供管理端/脚本复用（非必须，若加需单测） |
| `src/frontend/src/ui-runtime/page-host/RuntimePageHost.vue` | 404 处理：`UI_DEFINITION_NOT_PUBLISHED` 与 `UI_DEFINITION_NOT_FOUND` 均进入 `unsaved`（或明确文案"页面未发布/不存在"），不展示任何定义内容；403 → `forbidden` 保持 |
| `src/frontend/tests/c6-ui-api-client.test.ts` | 已有 `getRuntime` 用例；如加 `publish` 则补 URL/方法/body 用例 |
| `src/frontend/tests/c7-page-host.test.ts`、`c7-vertical-flow.test.ts` | 运行时 GET 走 runtime 路径断言（已有）；新增 404 `UI_DEFINITION_NOT_PUBLISHED` 状态用例 |

设计器 `DesignerRouteView` / `PreviewPanel` 仍用管理端 `get/save/validate/preview`，不改。

### 4.4 E2E 与 fixture（AUD-D6-003 处理）

| 文件 | 变更 |
|---|---|
| `e2e/scripts/seed.mjs` | 保存 UI 定义（PUT，revision 1）后调用 `POST /api/v1/management/applications/sales_demo/ui-definitions/e2e_orders/publish`（`{ expected_revision: 1 }`，admin 凭据）；订单播种改调共享 fixture helper |
| `e2e/scripts/order-fixture.mjs`（新） | 导出 `insertDraftSalesOrderFixture(client, {...})`：`definition_version` 从 `definition.definition_version`（`status='published'` 的最新版本）查询得到；`mapping_version` 从 `business.storage_mapping` 查询（无映射时取 1 并在注释说明）；供 seed 与 spec 共用，SQL 仅存在于 E2E 测试准备代码 |
| `e2e/tests/e2e.spec.ts` | PC 用例订单改用同一 fixture helper；其余断言不变；`legacy direct record writes stay permanently disabled` 保留 |
| `e2e/scripts/run-e2e.mjs` | 无需改配置（默认旧写关闭、`create_customer`/`create_sales_order` 已发布逻辑在 seed） |

说明：fixture SQL 仅在 E2E 测试进程内、对临时测试库执行；生产 API 无任何 SQL 播种入口；Operation create 对象值缺口继续按 REM-CF/REM-OP 跟踪。

---

## 5. 测试矩阵（全部真实 PostgreSQL + HTTP；禁止 Mock 充数）

### 5.1 授权（A3）

| 编号 | 场景 | 预期 |
|---|---|---|
| A01 | 主体在应用 A 有生效 permit 策略 | 应用级评估 Permit |
| A02 | 主体无任何策略 | Deny（403 `AUTH_FORBIDDEN`） |
| A03 | 主体仅在应用 B 有策略，请求应用 A | Deny（403，无 content） |
| A04 | 策略 `is_active=false` | Deny |
| A05 | 仅 `effect='deny'` 策略 | Deny |
| A06 | 主体无角色 / 已停用 | Deny |
| A07 | 多角色、角色大小写差异 | 匹配且 Permit |
| A08 | 主体有应用 A 策略，请求应用 A 的已发布页面 | 200，返回 published 内容 |

### 5.2 运行时读取与发布边界（Ui.IntegrationTests，真实 PG）

| 编号 | 场景 | 预期 |
|---|---|---|
| U01 | 页面已保存未发布 + 主体有应用策略 | 404 `UI_DEFINITION_NOT_PUBLISHED`，无 content |
| U02 | 管理端 publish（PlatformAdmin）后业务主体读取 | 200，content/revision/content_hash 与发布修订一致，status=published |
| U03 | 发布后再次 PUT 保存新修订 | 保存成功且 status 回 `draft`；运行时立即 404 `UI_DEFINITION_NOT_PUBLISHED` |
| U04 | 重新发布新修订 | 运行时 200 返回新修订 |
| U05 | publish 的 `expected_revision` 不匹配 | 409 `UI_REVISION_CONFLICT`，status 不变 |
| U06 | publish 不存在的页面 | 404 `UI_DEFINITION_NOT_FOUND` |
| U07 | 业务主体调用 publish | 403 `AUTH_ADMIN_PERMISSION_REQUIRED` |
| U08 | 匿名访问运行时读取 | 401 |
| U09 | bootstrap Admin key 访问运行时读取 | 403 `AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN` |
| U10 | 跨应用：主体仅在应用 A 有策略，请求应用 B 已发布页面 | 403 `AUTH_FORBIDDEN`，响应不含 content |
| U11 | 跨应用：主体在 A/B 均有策略，请求 B 中不存在的 pageId | 404 `UI_DEFINITION_NOT_PUBLISHED`（或应用不存在时 404 `APPLICATION_NOT_FOUND`） |
| U12 | 管理端 5 路由 + publish 对业务主体 | 全部 403 `AUTH_ADMIN_PERMISSION_REQUIRED`；管理端 GET 仍返回草稿给管理员 |
| U13 | 既有 `Get`/`Put`/`List`/`Validate`/`Preview` 测试 | 行为不变（仅新增 status 回退断言在 U03） |

### 5.3 单元测试

- `Authorization.UnitTests`：`DefaultApplicationAccessEvaluatorTests`（A01–A07 规则）、`InMemoryAuthorizationPolicyStoreTests` 补 `ListPoliciesByApplicationAsync`。
- 前端：`c6-ui-api-client.test.ts`（`getRuntime` 已有；如加 `publish` 补用例）、`c7-page-host.test.ts`（运行时 GET URL + 404 `UI_DEFINITION_NOT_PUBLISHED` 状态）。

### 5.4 E2E 与全量回归

- `node e2e/scripts/run-e2e.mjs`（真实 Platform.Api + Vite + Playwright + 真实 PG）：5 用例全部通过。
- 后端：`dotnet build` 0 警告 0 错误；`Operation.UnitTests`、`Authorization.UnitTests`、`Operation.IntegrationTests`、`Ui.IntegrationTests`、`Definition.IntegrationTests`（含 `ManagementApiAuthorizationTests`）、`Protocol.ContractTests` 全绿。
- 前端：`npm run typecheck`、`lint`、`test`（全量）、`build`。

---

## 6. 协议与治理影响

- **新增/变更的 API 面**（需登记为协议增量，属于 `REM-UI-006` 部分实现 + `REM-BDM-011` 发布/草稿分离的最小切片）：
  1. `POST /api/v1/management/applications/{applicationCode}/ui-definitions/{pageId}/publish`（PlatformAdmin；body `{ expected_revision }`；200 `UiDefinitionRecord`，409 `UI_REVISION_CONFLICT`，404 `UI_DEFINITION_NOT_FOUND`，400 `INVALID_REQUEST`）。
  2. `GET /api/v1/runtime/applications/{applicationCode}/ui-definitions/{pageId}`（业务主体 + A3 应用级授权；200 仅 `status='published'`；403 `AUTH_FORBIDDEN`；404 `UI_DEFINITION_NOT_PUBLISHED`；404 `APPLICATION_NOT_FOUND`；401/403 bootstrap 语义同其他运行时端点）。
  3. 新错误码 `UI_DEFINITION_NOT_PUBLISHED`（C/UI 错误码族）。
  4. 语义变更：`PUT` 保存后 `status` 恒为 `draft`；`status='published'` 只能经 publish 端点设置。
- **协议登记**：在 `docs/phase-d-rebuild/remaining/integration/PROTOCOL-CHANGE-LOG.md` / `r1/R1-PROTOCOL-REGISTER.md` 追加记录（关联 REM-UI-006、REM-BDM-011），标注"部分实现/过渡切片，待 R1 冻结与负责人批准；完整不可变工件与版本绑定未实现"。
- **Schema**：无迁移（复用 `status` 列；`published_at/published_by` 列与版本历史表留待 REM-BDM-011）。
- **安全审查**：D6-S1C 由独立 Agent 按本计划测试矩阵复核（授权、跨应用、草稿不可读、管理端保持、错误不泄漏）。

---

## 7. 兼容性、迁移与回滚

- 现有管理端测试（GET 返回 draft、PUT 创建/更新、409、validate/preview）保持不变；唯一行为变化：`PUT` 更新后 `status` 明确写回 `draft`（此前不写，插入时已是 draft，实际对外无差异，除"已发布后被编辑"的新场景）。
- 现有 E2E/前端：`RuntimePageHost` 改为运行时路径后，E2E seed 需执行 publish；设计器不受影响。
- 既有数据库无历史 published 行（基线从未写入），无需数据迁移；已有草稿页面在 publish 前运行时 404 `UI_DEFINITION_NOT_PUBLISHED`（符合"未发布不可见"）。
- 回滚：回退本次端点/存储改动即回到"运行时 403"状态；无数据破坏性变更。

---

## 8. 风险与需负责人裁决事项

1. **过渡发布语义是否批准**：Q3 的"status 翻转 + 编辑即失效"最小门禁，还是要求直接实现 REM-UI-006/BDM-011 的不可变发布工件（新表/迁移 011/版本绑定，范围与周期明显更大）？本计划推荐前者作为 D6-S1B 最小整改，完整版另行排期。
2. **应用级授权规则是否批准**：Q1 的"应用内任一生效 permit 实体策略即可读取该应用页面定义元数据"（不新增权限资源/表）。若要求更细的页面/资源级权限，需要先做 REM-BDM-012 权限定义，D6-S1B 将变为 `BLOCKED: CONTRACT_UNDEFINED`。
3. **错误语义确认**：运行时对"不存在/仅草稿"统一返回 404 `UI_DEFINITION_NOT_PUBLISHED`（避免草稿存在性泄漏），管理端仍 404 `UI_DEFINITION_NOT_FOUND`。
4. **协议登记**：确认将上述 2 个路由 + 1 个错误码登记为 REM-UI-006 部分实现（`PROTOCOL-CHANGE-LOG`），不改变 R1 已冻结项，也不宣称 REM-UI-006 完成。

---

## 9. 分支与实施阶段（D6-S1A / B / C）

- **D6-S1A（保留）**：E2E 迁移（`seed.mjs` 客户走 `create_customer`、订单 fixture、`e2e.spec.ts` 去旧写 + 403 断言）+ 报告；从 `5cf4ece` 中剥离被否决的临时运行时端点实现（`UiDefinitionEndpoints` 运行时路由、`getRuntime`、相关测试与前端改动回退或改为按本计划重做）。
- **D6-S1B（本计划，待批准后实施）**：§4 全部改动 + §5 测试；单独提交，附协议登记与报告。
- **D6-S1C**：推送分支/开 PR → GitHub Actions 全量 CI（backend/frontend/e2e/merge-gate）→ 独立安全审查 Agent 复核 → 负责人确认合并。
- 分支策略：在当前 `fix/d6-s1-e2e-operation` 上按 A/B 两个提交整理；未获批准前不改业务代码（本文件仅为计划）。

---

## 10. 验收证据（实施完成后提交）

- 代码 diff 与逐项对应 AUD-D6-001 / AUD-D6-002；无 Schema 迁移；冻结协议文件无改动（除新增协议登记条目）。
- 构建 0 警告 0 错误；§5 全部测试命令与真实输出（通过/失败/跳过、测试库信息）。
- 本地 E2E 5 passed；远程 PR CI 全绿截图/链接（D6-S1C）。
- 报告：`docs/phase-d-rebuild/remediation/D6-S1B-REPORT.md`（设计落点、测试矩阵证据、过渡限制、残留与 DEC-06 未完成项）。
