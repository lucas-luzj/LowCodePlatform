# PCR-004 测试报告

环境：Windows 11 + Git Bash，.NET SDK 11（目标 net10.0），PostgreSQL 18 localhost:5432（真实 PG，`PG_TEST_CONNECTION_STRING`），
Node.js 22，vitest 3.2.7。所有集成测试使用真实 PostgreSQL 与完整 HTTP 管道，无 Mock 充数。

## 1. 后端构建

命令：`dotnet build LowCodePlatform.sln -v q --nologo`

```text
已成功生成。
    0 个警告
    0 个错误
```

## 2. 后端单元测试

命令：`dotnet test tests/Query.UnitTests --no-build`

```text
已通过! - 失败: 0，通过: 233，已跳过: 0，总计: 233，持续时间: 188 ms - Query.UnitTests.dll (net10.0)
```

新增/更新用例：
- `QueryValidatorAggregateTests.Validate_AggregateWithRelationship_IsRejectedExplicitly`
  （替换原 `Validate_MoneySumWithRelationshipFilter_DoesNotLockRootCurrency`：旧测试断言聚合静默忽略关联的旧行为，
  按安全整改更新为断言 422 `QUERY_AGGREGATE_INVALID`）。
- `QueryValidatorAggregateTests.Validate_AggregateOnDerivedField_IsRejectedExplicitly`
- `QueryFieldUsageValidatorTests.RelationshipProjection_WithUsageWhitelistMissingRead_ThrowsUsageForbidden`
- `QueryFieldUsageValidatorTests.Aggregate_WithRelationships_IsRejectedExplicitly`
- `QueryFieldUsageValidatorTests.Projection_OnDerivedField_IsRejectedExplicitly`

## 3. 后端集成测试（真实 PostgreSQL）

新增：`tests/Query.IntegrationTests/Security/QueryAuthorizationRemediationTests.cs`（7 个测试）

命令：
`dotnet test tests/Query.IntegrationTests --no-build --filter "FullyQualifiedName~QueryAuthorizationRemediationTests"`

```text
失败: 0，通过: 7，已跳过: 0，总计: 7，持续时间: 1 m 20 s - Query.IntegrationTests.dll (net10.0)
```

覆盖：
1. `RelatedEntity_FieldPolicyAndUsage_RejectWithoutDataLeak`：关联实体 Hidden/usage 缺 read/filter 拒绝 403 且无数据；
   关联隐式投影裁剪 `usages` 缺 read 字段、Masked 仍脱敏。
2. `RelatedEntity_RecordScope_IsEnforcedInProjectAndExistsModes`：跨用户/跨部门关联行 project 返回 null、exists 排除父行；
   关联 Hidden filter 403。
3. `NestedRelationship_ScopeAndFieldPolicies_AreEnforced`：两层嵌套（order_items exists → item_product exists）目标范围
   排除越权商品；嵌套目标 usage/hidden 字段拒绝 403。
4. `Aggregate_ScopeFieldUsageAndRelationships_AreEnforced`：聚合根 scope 仅统计本人 2 条；不可聚合字段/越权分组/缺 filter
   用途均 403；聚合携带 relationships 显式 422。
5. `CursorPagination_DoesNotBypassScopeOrFieldUsage`：cursor 模式缺 sort 用途 403；翻页仅本人记录；跨主体游标 400。
6. `ImplicitProjection_DoesNotReturnFieldsWithoutReadUsage`：隐式投影不返回 `usages` 缺 read 字段。
7. `ErrorSemantics_DoNotLeakRestrictedFieldOrRecordExistence`：受限字段错误不回显秘密值/记录内容；受限记录与不存在记录
   响应体完全一致（200 空页）。

关键回归命令：
`dotnet test tests/Query.IntegrationTests --no-build --filter "FullyQualifiedName~QueryAuthorizationRemediationTests|FullyQualifiedName~SalesScenarioAcceptanceTests|FullyQualifiedName~QueryFieldUsageAuthorizationTests|FullyQualifiedName~QueryApiTests|FullyQualifiedName~QuerySecurityAcceptanceTests|FullyQualifiedName~QueryGuardrailsAcceptanceTests"`

```text
已通过! - 失败: 0，通过: 40，已跳过: 0，总计: 40，持续时间: 1 m 50 s - Query.IntegrationTests.dll (net10.0)
```

## 4. 前端检查与测试（`src/frontend`）

命令与结果：

| 命令 | 结果 |
|---|---|
| `npm run typecheck` | 通过（`vue-tsc --noEmit` 无输出/无错误） |
| `npm run lint` | 通过（`eslint .` 无输出/无错误） |
| `npm test` | `Test Files 37 passed (37)`，`Tests 337 passed (337)` |
| `npm run build` | 通过（`vue-tsc --noEmit && vite build`，220 modules，`dist/assets/index-nx0KifZI.js` 等产物生成；仅 chunk 体积提示） |

新增：`tests/c8-preview-runtime-consistency.test.ts`（4 个测试）：
1. 同一含组件/绑定/交互/条件显示/响应式的 UiDefinition，`createPreviewPlan` 与 `compileRuntimePlan` 产出 deep-equal
   RenderPlan；PC(1280)/Mobile(375) 经 `resolvePreviewPlan` 与 `resolveResponsivePlanDetailed` 后 deep-equal。
2. 挂载 `PreviewPanel` 与 `RuntimePageHost`，PC 与 Mobile 的 `getPlan()` deep-equal。
3. 预览测试数据注入在克隆 UiDefinition 上完成、原文档不变、注入结果经权威编译器校验；`injectTestData:false` 时
   预览与生产 RenderPlan 完全一致。
4. 未知组件、非法 props、未知 ABI 在预览与生产/设计器路径均被统一拒绝（`UNKNOWN_COMPONENT`、`INVALID_PROP_TYPE`、
   `UNSUPPORTED_ABI`）。

既有前端测试（c1–c7 共 36 个文件 333 个测试）全部保留并通过，未删除或弱化。

## 5. 已知限制

- 基线无计算字段引擎与导出端点：`compute`/`export` 仅有契约与防御性显式拒绝/裁剪，无端到端执行点测试（见
  `QUERY-USAGE-AUTHORIZATION.md` §3/§4 与 `ACCEPTANCE-REPORT.md`）。
- 基线无 `BusinessModuleDefinition` 层：无“模块定义自动生成 UiDefinition”的端到端测试（D5 范围）。
