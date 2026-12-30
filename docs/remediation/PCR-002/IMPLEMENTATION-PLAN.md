# PCR-002 实施计划：统一业务写入模型整改

状态：Gate R0 已批准（主控批准后实施）。

## 1. 任务理解

依据 `docs/chatgpt-audit-phase-d/09-PhaseD重建前置条件整改任务书.md` 第四章、
`10-Agent专属整改执行指令.md` Agent Operation 部分、`docs/phase-d-rebuild/protocol-changes/PCR-003-operation-aggregate-write.md`
以及审核问题 P1-002 / P1-003 / P1-004：

- 所有业务写操作统一经过 Operation Runtime（Create / Update / Delete）。
- 在 `operation-definition.schema.json` 上做向后兼容的增量扩展：`operation_kind`（`update` 缺省 /
  `create` / `delete`）、`child_collections`、`parent_binding`，保持 `$id` 与 `schema_version` 不变，
  记为 `operation-contract/1.0.0 amendment`。
- 主从表原子创建、子记录失败整批回滚、父记录 PDP + 记录级授权。
- 旧 CRUD 写入口（RuntimeRecordEndpoints POST/PATCH/DELETE、RuntimeRelationEndpoints POST/DELETE）
  默认 403 `LEGACY_WRITE_DISABLED`，开关 `Runtime:LegacyRecordWrites:Enabled` 仅作迁移窗口；读接口不变。
- 不修改 A3 / Query 内部实现；不修改 Definition/BusinessData/Workflow 内部实现（仅复用既有公开接口
  `IStorageMappingResolver`、`IRecordIdentityResolver`、`IBusinessValueValidator`、`IRecordAuthorizationEvaluator`）。

## 2. 现有实现调查

- `OperationRuntime.ExecuteAsync` 固定管线：解析已发布定义 → 输入 schema 校验 → 幂等策略校验 →
  实体级 PDP（`authorization.action`，缺省 `execute`）→ 解析目标实体 → 请求指纹 →
  记录级授权预检 → 幂等查重/重放 → 单事务（execution、idempotency、锁记录、并发校验、
  preconditions、state_transitions、rules、effects、字段写策略、invariants、业务值校验、
  UpdateRecord、output 投影、execution/idempotency 更新、audit、outbox、commit）。
- `OperationRuntime` 仅支持单目标 `set_field` 更新；`target_record_id` 必填；
  `IOperationTransaction` 仅有 `GetRecordSnapshot/LockRecord/UpdateRecord`。
- `RuntimeRecordEndpoints` POST/PATCH/DELETE 直接调用 `IBusinessDataRuntime.Create/Update/DeleteAsync`；
  `RuntimeRelationEndpoints` POST/DELETE 直接调用 `CreateRelation/DeleteRelationAsync`，可绕过 Operation。
- `BusinessDataRuntime.PlanChildrenAsync` 已展示主从校验模式：解析已发布关系（`one_to_many`/`one_to_one`、
  源实体匹配、`target_field_id` 非空）、注入父外键、`BusinessValidationMode.Create` 校验、同一事务插入。
- A3 字段写策略由 `IRecordAuthorizationEvaluator` 评估 `AuthorizationDecision.FieldPolicies`（含 `usages` 的
  `write` 白名单）；`DefaultAuthorizationPdp` 提供实体级决策与记录范围。
- 幂等唯一索引 `uq_operation_idempotency_principal`；请求指纹绑定 application/operation/version/principal/
  active_department/target_record_id/expected_version/input。

## 3. 修改文件列表

### 3.1 契约与 Schema

- `definitions/schemas/operation/operation-definition.schema.json`
  - 顶层可选 `operation_kind`（enum update/create/delete）、`child_collections`、`parent_binding`；
  - `allOf` 条件：create 要求 `concurrency_policy.mode=none` 且 `effects` 非空；delete 要求 `effects` 为空；
    非 create 禁止 `child_collections`/`parent_binding`。`$id`/`schema_version` 不变。
- `src/backend/Modules/Operation/Operation.Contracts/OperationContractConstants.cs`
  - 新增 OperationKind 常量、子记录 PDP action `create`、父记录 PDP action `update`。
- `src/backend/Modules/Operation/Operation.Contracts/OperationModels.cs`
  - 新增 `OperationChildCollection`、`OperationParentBinding`；`OperationDefinitionDocument` 增加三个可选属性。
- `src/backend/Modules/Operation/Operation.Domain/Operations/OperationDefinition.cs`
  - 新增领域记录与 `OperationKind`/`ChildCollections`/`ParentBinding`。
- `src/backend/Modules/Operation/Operation.Domain/Operations/OperationDefinitionParser.cs`
  - 解析并校验新增字段与条件语义（create 并发/effects、delete 空 effects、关系/输入字段格式、重复关系）。

### 3.2 Operation 运行时与事务

- `src/backend/Modules/Operation/Operation.Application/Abstractions/OperationRuntimeAbstractions.cs`
  - `IOperationTransaction` 增加 `InsertRecordAsync`、`SoftDeleteRecordAsync`、
    `LockRecordIncludingDeletedAsync`、`RecordExistsIncludingDeletedAsync`；
  - 新增 `OperationRecordInsert`。
- `src/backend/Modules/Operation/Operation.Infrastructure/Persistence/PostgresOperationTransactionRunner.cs`
  - 实现上述事务方法（单连接单事务，`business.business_record` 插入/软删除/含删除锁）。
- `src/backend/Modules/Operation/Operation.Application/Services/OperationReplayOutputProjector.cs`
  - 支持 delete 输出 `{record_id, deleted:true}` 与 create 输出顶层 `children`（按子实体字段策略投影）。
- `src/backend/Modules/Operation/Operation.Application/Services/OperationRuntime.cs`
  - 注入 `IStorageMappingResolver`；按 `operation_kind` 分派 create/delete/update；
  - create：effects 基于 `input` 与空 `record {}` 求值、字段写策略、`BusinessValidationMode.Create`、
    解析 published 定义版本与 storage mapping 版本、同事务插入记录（id/version=1/owner/created_by/
    modified_by/deleted_at=null）、输出 `{record_id, version:1, data}`、审计/Outbox/幂等沿用；
  - delete：锁记录、PDP + 记录级授权、要求 `expected_version`、同事务软删除（version+1）、
    输出 `{record_id, deleted:true}`；
  - create 可选 `child_collections`：事务内先建主记录，再逐关系解析、注入父外键、子实体 PDP `create` +
    字段写策略 + `Create` 校验、插入子记录；任一失败抛错回滚整个事务；输出 `children`；
  - create 可选 `parent_binding`：解析 relationship、锁父记录、校验存在/方向/关系、父实体 PDP `update` +
    记录级行范围授权，再注入外键创建子记录；
  - 幂等重放适配 create/delete（create 以幂等记录中的新记录 ID 为重放目标；delete 以含删除锁复核范围）。

### 3.3 Platform.Api 入口

- `src/backend/Platform.Api/Endpoints/LegacyWritePolicy.cs`（新增）
  - `Runtime:LegacyRecordWrites:Enabled`（缺省 false），禁用时 403 `LEGACY_WRITE_DISABLED`，
    消息指向 `/api/v1/runtime/operations/{operationId}/execute`。
- `src/backend/Platform.Api/Endpoints/RuntimeRecordEndpoints.cs`
  - POST/PATCH/DELETE 前置校验开关；GET 不变。
- `src/backend/Platform.Api/Endpoints/RuntimeRelationEndpoints.cs`
  - POST/DELETE 前置校验开关；GET 不变。
- `src/backend/Platform.Api/appsettings.json`
  - 显式声明 `Runtime:LegacyRecordWrites:Enabled=false`。

### 3.4 测试

- `tests/Operation.IntegrationTests/Support/OperationApiFactory`：显式开启迁移窗口开关（注释说明）；
  新增可关闭开关的构造参数。
- `tests/Operation.IntegrationTests/Support/OperationTestDatabase.cs`：补充记录计数/软删除状态查询辅助方法。
- 新增 `tests/Operation.IntegrationTests/WriteModel/OperationWriteModelTests.cs`：
  create 成功/字段策略拒绝/校验失败 422/审计 Outbox、delete 成功/版本冲突/重复删除、
  主从创建成功/子失败整批回滚/关系非法、父记录授权（跨部门/伪造 UUID）、幂等重复与并发、旧入口默认 403 与读可用。
- 新增 `tests/Operation.UnitTests/Domain/OperationWriteModelParserTests.cs` 与 schema 用例：
  operation_kind/child_collections/parent_binding 解析与拒绝规则。
- 调整测试夹具（显式开启开关，非删除/弱化）：
  `tests/BusinessData.IntegrationTests/Api/RuntimeApiTestSupport.cs`、
  `tests/Query.IntegrationTests/Api/QueryApiTestSupport.cs`、
  `tests/Workflow.IntegrationTests/Support/WorkflowApiFactory.cs`。

## 4. 依赖的正式契约

- `operation-contract/1.0.0` + 本次批准的 amendment（operation_kind / child_collections / parent_binding）。
- A3：`IRecordAuthorizationEvaluator`、`AuthorizationDecision.FieldPolicies`（含 `FieldPolicyRule.Usages`）、
  `AuthorizationRequest`/`IAuthorizationPdp`。
- BusinessData 公开抽象：`IRecordIdentityResolver`、`IStorageMappingResolver`、`IBusinessValueValidator`、
  `BusinessValidationMode`。
- Operation 既有幂等/审计/Outbox 表与错误信封。

## 5. 需要修改的契约

仅 `operation-definition.schema.json` 的向后兼容增量扩展（上述），不改 `$id` / `schema_version`，
不改既有必需字段语义；旧 operation 文档与样例继续有效。

## 6. 数据库迁移

无新增迁移。复用 `business.business_record`（含 `deleted_at/deleted_by/version`）与
`operation.execution/idempotency_record/audit_event/outbox_event` 现有列。

## 7. 安全影响

- 旧 CRUD 写入口默认关闭，所有写路径收敛至 Operation；开关仅迁移窗口显式开启。
- create/child 字段写策略复用 A3 `IRecordAuthorizationEvaluator`（含 `usages=write`），不绕过。
- 子记录 PDP action `create`；父记录 PDP action `update` + 记录级行范围授权，禁止仅凭客户端 UUID 关联。
- 父记录/目标记录不可见或跨部门返回 403，伪造/不存在父记录返回 404，无部分写入。
- 审计/Outbox/幂等与业务写入同一事务，失败整体回滚。

## 8. 测试计划

真实 PostgreSQL 集成测试（禁止 Mock）：
1) create 成功（effects/输出/审计/Outbox/版本/系统字段）；字段写策略拒绝 403；校验失败 422；
2) update 既有回归全部保持；
3) delete 成功（软删除、version+1）；expected_version 冲突 409；重复删除 404/409；
4) 主从创建（主 + 2 子，外键注入正确，输出 children）；
5) 子记录校验失败/字段策略拒绝/关系非法 → 主记录行数 0；
6) 跨部门父记录不可关联 403；伪造父 UUID 拒绝 404；子实体 PDP 拒绝 403；
7) 幂等键重复提交不产生重复记录（create replay）；
8) 并发：同幂等键两个 create 只成功一个；delete 并发版本冲突；
9) 旧 CRUD 写入口默认 403 `LEGACY_WRITE_DISABLED`（真实 HTTP），GET 读接口仍可用；
10) Operation.UnitTests + Operation.IntegrationTests 关键类回归。

## 9. 兼容性方案

- 旧 operation 定义未声明 `operation_kind` 视为 `update`，行为不变。
- 旧测试若通过旧写接口播种，在测试夹具中显式设置 `Runtime:LegacyRecordWrites:Enabled=true`，
  在 TEST-REPORT 标注为迁移窗口回归；生产/默认配置保持 false。
- 读接口（GET）与底层 `IBusinessDataRuntime` 写方法保留，但 API 端点默认不可达写方法。

## 10. 风险与未决问题

- 未实现“子记录修改/删除”聚合命令（任务书 4.5 提及），本次优先保证 create/delete/主从创建/父授权/
  幂等并发/旧入口收敛；已在 ACCEPTANCE-REPORT 如实列为后续扩展。
- `StorageMappingResolver.ResolveOrCompileAsync` 在 Operation 事务内调用时使用独立连接写入 mapping 元数据，
  与业务写入事务解耦（与既有 BusinessDataRuntime 一致）。
- 子记录字段策略基于子实体 PDP `create` 决策；若应用未配置子实体策略则 fail-closed 403。
