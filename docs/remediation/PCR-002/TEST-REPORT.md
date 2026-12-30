# PCR-002 测试报告

环境：Windows 11 + Git Bash；.NET SDK 11（目标 net10.0）；PostgreSQL 18 localhost:5432；`PG_TEST_CONNECTION_STRING` 已设置；所有集成测试使用真实 PostgreSQL 临时数据库（每个测试类实例独立建库并执行 001–010 迁移），无 Mock 替代。

## 1. 构建

```bash
dotnet build LowCodePlatform.sln -v q --nologo
```

结果：`0 个警告，0 个错误`。

## 2. 单元测试

```bash
dotnet test tests/Operation.UnitTests --no-build
```

结果：通过 321 / 失败 0 / 跳过 0。
新增 `tests/Operation.UnitTests/Domain/OperationWriteModelParserTests.cs`（10 项）：operation_kind 缺省 update、create+child_collections、create+parent_binding、delete 空 effects、create 并发/effects 约束拒绝、delete effects 拒绝、非 create 禁止 child_collections/parent_binding、非法 relationship_id/input_field/重复关系拒绝。

## 3. 新增真实 PostgreSQL 集成测试

```bash
dotnet test tests/Operation.IntegrationTests --no-build --filter "FullyQualifiedName~OperationWriteModelTests"
```

结果：通过 10 / 失败 0 / 跳过 0（`tests/Operation.IntegrationTests/WriteModel/OperationWriteModelTests.cs`）：

| 测试 | 覆盖 |
|---|---|
| `Create_ViaOperation_PersistsRecordWithAuditOutboxAndIdempotentReplay` | create effects/输出/系统字段/审计/Outbox/幂等重放不重复建记录 |
| `Create_FieldWritePolicyDenied_Returns403FieldForbiddenWithoutWrites` | A3 字段写策略拒绝 403 无副作用 |
| `Create_BusinessValidationFailure_Returns422WithoutWrites` | `BusinessValidationMode.Create` 校验失败 422 无副作用 |
| `Delete_ViaOperation_SoftDeletesIncrementsVersionAndEnforcesConcurrency` | delete 软删除、version+1、幂等重放、重复删除 409、过期版本 409、缺少 expected_version 409 |
| `Delete_ConcurrentRequestsWithSameExpectedVersion_OnlyOneSucceeds` | 并发 delete 仅一个成功、另一个 409 |
| `CreateAggregate_WithChildCollections_InsertsParentAndChildrenAtomically` | 主 + 2 子同事务创建、外键注入、children 输出、审计/Outbox |
| `CreateAggregate_ChildFailureOrInvalidRelationship_RollsBackWholeTransaction` | 子记录校验失败 422 / 字段策略拒绝 403 / 关系非法 422 → 主记录行数 0、无执行/幂等/审计/Outbox |
| `ParentBinding_RequiresAuthorizedVisibleParent_AndInjectsForeignKey` | 跨部门父记录 403、伪造父 UUID 404、无 PDP 权限 403、授权通过后注入外键成功 |
| `Create_ConcurrentSameIdempotencyKey_OnlyOneRecordIsCreated` | 8 并发同幂等键 create：仅 1 条执行/记录/审计/Outbox，仅 1 个非重放成功 |
| `LegacyCrudWriteEndpoints_DisabledByDefault_AndReadEndpointsStillWork` | 真实 HTTP：records POST/PATCH/DELETE 与 links POST/DELETE 缺省 403 `LEGACY_WRITE_DISABLED`；GET 记录 200、GET 关系 200 |

## 4. Operation 既有回归

```bash
dotnet test tests/Operation.IntegrationTests --no-build --filter "FullyQualifiedName~OperationApiTests|FullyQualifiedName~OperationAcceptanceTests|FullyQualifiedName~RecordAuthorizationSecurityTests|FullyQualifiedName~IdempotencySecurityTests|FullyQualifiedName~RuleOperationIntegrationTests|FullyQualifiedName~OperationFaultInjectionTests|FullyQualifiedName~AuditQueryAndMaskingTests|FullyQualifiedName~ArchitectureBoundaryTests"
```

结果：通过 52 / 失败 0 / 跳过 0。

```bash
dotnet test tests/Operation.IntegrationTests --no-build --filter "FullyQualifiedName~B5PhaseBEndToEndTests|FullyQualifiedName~BepAcceptanceTests|FullyQualifiedName~BepInstanceAuthorizationTests"
```

结果：通过 22 / 失败 0 / 跳过 0。

```bash
dotnet test tests/Operation.IntegrationTests --no-build --filter "FullyQualifiedName~OutboxDispatcherTests|FullyQualifiedName~OutboxManagementApiTests|FullyQualifiedName~BepDefinitionImmutabilityTests|FullyQualifiedName~IdempotencyMigrationTests"
```

结果：通过 17 / 失败 0 / 跳过 0。

合计 Operation.IntegrationTests 通过 101 / 失败 0。

## 5. BusinessData API 回归（旧写入口迁移窗口）

```bash
dotnet test tests/BusinessData.IntegrationTests --no-build --filter "FullyQualifiedName~Api"
```

结果：通过 18 / 失败 0 / 跳过 0。

说明：`RuntimeApiTestSupport.cs` 显式设置 `Runtime:LegacyRecordWrites:Enabled=true`（注释标明迁移窗口），未删除或弱化任何既有断言；Operation 夹具同理。

## 6. 关键证据

- create 记录：`business.business_record` version=1、owner_department_id=principal active department、modified_by=principal；`operation.audit_event` 1 条 action=`customer.write` result=`Succeeded`；`operation.outbox_event` 1 条 `customer.created`；`operation.execution/idempotency_record` 各 1 条。
- 幂等重放：同键同指纹返回 `idempotency_replayed=true` 且记录/执行/审计/Outbox 计数不变。
- 回滚：子记录失败后 `CountBusinessRecordsAsync("write_app","w_parent")=0`、`w_child=0`、execution/idempotency/audit/outbox=0。
- 旧入口默认拒绝：真实 HTTP 403，响应 `code=LEGACY_WRITE_DISABLED`，message 非空；GET 返回 200。
