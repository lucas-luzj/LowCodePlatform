# PCR-001 契约增量说明

## 1. 当前契约

- `Authorization.Contracts`：`FieldPolicyRule(Level, MaskStrategy)`、`AuthorizationDecision.FieldPolicies`、
  `EntityAccessPolicy`、`AuthorizationRequest`。
- `Query.Contracts`：`QueryErrorCodes`。
- `Platform.Api`：`AdminAuthenticationDefaults` / `AdminIdentity`。

## 2. 问题与真实使用场景

- 管理 API 没有独立于“已认证”的管理授权契约与错误码（P1-001）。
- 字段策略只有读写等级，无法表达“可读但不可筛选/排序/聚合”的用途边界（P1-005）：
  例如订单成本字段允许展示，但禁止作为筛选条件、排序键或聚合输入，否则可通过结果侧漏敏感信息。

## 3. 增量内容

### 3.1 `FieldPolicyRule.usages`

- 位置：`Authorization.Contracts/AuthorizationModels.cs:96-101`
- JSON 属性：`usages`，类型 `IReadOnlyList<string>?`，默认 `null`，`WhenWritingNull` 时省略。
- 允许值：`read`、`write`、`filter`、`sort`、`aggregate`、`export`、`compute`
  （`AuthorizationContractConstants.cs:27-49`）。
- 校验：`FieldPolicyValidation`（非法值 → `AUTH_POLICY_INVALID`）。

### 3.2 错误码

| 错误码 | 常量 | HTTP | 语义 |
|---|---|---|---|
| `AUTH_ADMIN_PERMISSION_REQUIRED` | `AuthorizationErrorCodes.AdminPermissionRequired` | 403 | 已认证但缺少平台管理员权限（访问管理端点） |
| `QUERY_FIELD_USAGE_FORBIDDEN` | `QueryErrorCodes.QueryFieldUsageForbidden` | 403 | 字段策略 `usages` 白名单不允许当前查询用途；消息不含记录值 |
| `AUTH_POLICY_INVALID`（既有） | `AuthorizationErrorCodes.PolicyInvalid` | 422 语义 | 字段策略包含非法 Level 或未知 usage（加载/保存时拒绝） |

## 4. 兼容性影响

- 旧策略（无 `usages`）反序列化为 `null`，语义完全不变。
- 旧 JSON 持久化数据可直接加载；新 JSON 在 `usages` 非空时包含该属性，旧客户端/存储忽略未知属性即可。
- 既有构造调用 `new FieldPolicyRule(level)`、`new FieldPolicyRule(level, maskStrategy)` 保持源码兼容。
- 无数据库迁移（JSONB 字段内扩展）。

## 5. 迁移方案

无需数据迁移。需要限制用途时，向既有 `auth.access_policy.field_policies_json` 中对应字段规则增加 `usages`
数组即可；移除 `usages` 即回到旧行为。

## 6. 测试方案

- 契约/序列化：`FieldPolicyRuleTests`（往返、旧 JSON、省略 null、非法 usage）。
- 查询执行：`QueryFieldUsageValidatorTests`（单元）、`QueryFieldUsageAuthorizationTests`（真实 PG）。
- 写路径：`FieldUsageAuthorizationTests`（单元）、`RecordAuthorizationSecurityTests.I09/I10`（真实 PG）。
- 管理权限：`ManagementApiAuthorizationTests`（真实 PG + WebApplicationFactory，29 路由正负测试）。

## 7. 受影响 Agent / 工程

- A3 / Platform.Api（本工作包实现）。
- BQM（PCR-004）：查询授权应继续复用 `AuthorizationDecision.FieldPolicies` 与 `usages`，不得另建字段权限表；
  导出与计算表达式执行点需检查 `export` / `compute` 用途。
- D 层：通过公开 API/协议访问，不直接读取策略存储。

## 8. 未纳入项（需主控裁决/后续工作包）

1. **计算字段依赖传播**（任务书 3.6）：需要 Definition 提供计算字段依赖元数据、BQM 做依赖图解析/循环检测，
   并定义“依赖字段不可读时派生字段拒绝或脱敏”的正式策略；当前仓库缺少计算字段契约与执行点。
2. **Export / Compute 执行点**：当前无导出接口与计算表达式引擎；用途常量与校验基础已就绪。
3. **Policy 管理 REST API**：当前无管理端点写入策略；校验已在两个 PolicyStore 边界生效。
4. **逐动作细粒度管理权限**（如只读草稿 vs 发布）：当前按已批准设计采用统一 `PlatformAdmin` 策略覆盖全部管理路由；
   后续如需“设计者可读不可发布”等分级，可在同一策略体系上扩展角色/动作要求。
