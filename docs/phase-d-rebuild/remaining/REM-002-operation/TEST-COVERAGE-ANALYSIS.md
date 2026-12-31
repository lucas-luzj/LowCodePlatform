# REM-002 测试覆盖分析（TEST-COVERAGE-ANALYSIS）

- 状态：`PLAN_SUBMITTED`
- 方法：静态读取测试源码与夹具；未运行测试（避免改变数据库/环境）。测试均使用真实 PostgreSQL 临时库并顺序应用 `database/migrations/001–010`（`OperationTestDatabase.cs:61-78,114-128`、`WorkflowTestDatabase.cs:71-76,124-131`），未见以 Mock 冒充运行时能力；单元测试的替身仅用于领域/契约/解析器（如 `Operation.UnitTests`）。

---

## 1. 现有测试清单（与 REM-002 相关）

| 测试工程/文件 | 类 | 用例数（静态统计） | 真实 PG | 覆盖点 | 证据 |
|---|---|---|---|---|---|
| `tests/Operation.IntegrationTests/WriteModel/OperationWriteModelTests.cs` | `OperationWriteModelTests` | 10 `[PostgresFact]` | 是 | create 成功/幂等重放/审计/Outbox；字段策略拒绝；业务校验失败 422；delete 软删/版本/并发/重复；主从创建成功；子失败/字段策略/关系非法回滚；parent_binding 跨部门 403/伪造 UUID 404/无 PDP 403/成功注入；并发同键 create 仅一条；旧写端点默认 403 与 GET 可用 | `OperationWriteModelTests.cs:15-570` |
| `tests/Operation.UnitTests/Domain/OperationWriteModelParserTests.cs` | `OperationWriteModelParserTests` | 9 `[Fact]`（另有 `[Theory]` 见文件） | 否（领域/Schema 单元） | `operation_kind` 缺省 update；create+child_collections/parent_binding；delete 空 effects；create 并发/effects 拒绝；delete effects 拒绝；非 create 禁止 child/parent；非法 relationship_id/input_field/重复关系 | `OperationWriteModelParserTests.cs:14-133` |
| `tests/Operation.IntegrationTests/Api/OperationApiTests.cs` | `OperationApiTests` | 5 | 是 | 管理注册/发布/查询/重复发布 409；bootstrap Admin 执行 403；未认证 401；缺幂等键 400 且无写入；If-Match 版本 | `OperationApiTests.cs:10-130` |
| `tests/Operation.IntegrationTests/Security/RecordAuthorizationSecurityTests.cs` | `RecordAuthorizationSecurityTests` | 9（含 `[Theory]`） | 是 | 记录级部门/所有者/创建者范围；字段读/隐藏/写策略；重放按当前权限重投影；锁内复核；`usages=write` 白名单 | `RecordAuthorizationSecurityTests.cs:11-410` |
| `tests/Operation.IntegrationTests/Security/IdempotencySecurityTests.cs` | `IdempotencySecurityTests` | 10 | 是 | 幂等键作用域/指纹冲突/重放/未授权不泄露/并发 | `IdempotencySecurityTests.cs` |
| `tests/Operation.IntegrationTests/Security/IdempotencyMigrationTests.cs` | `IdempotencyMigrationTests` | 2 | 是 | 008 迁移回填与唯一索引 | `IdempotencyMigrationTests.cs` |
| `tests/Operation.IntegrationTests/Acceptance/OperationFaultInjectionTests.cs` | `OperationFaultInjectionTests` | 3（`[PostgresTheory]` 3 行） | 是 | audit/outbox/commit 故障注入整体回滚，业务记录不变、execution/idempotency/audit/outbox 为 0 | `OperationFaultInjectionTests.cs:39-85` |
| `tests/Operation.IntegrationTests/Outbox/OutboxDispatcherTests.cs` | `OutboxDispatcherTests` | 9 | 是 | Outbox 与业务同事务提交；成功/重试退避/非重试死信/达上限死信/租约接管/崩溃恢复/重复投递消费者幂等/并发认领 | `OutboxDispatcherTests.cs:121-430` |
| `tests/Operation.IntegrationTests/Outbox/OutboxManagementApiTests.cs` | `OutboxManagementApiTests` | 2 | 是 | 管理分发/列表、死信可查 | `OutboxManagementApiTests.cs:26-160` |
| `tests/Operation.IntegrationTests/Audit/AuditQueryAndMaskingTests.cs` | `AuditQueryAndMaskingTests` | 3 | 是 | 敏感字段递归脱敏且原文不落库；审计查询过滤/分页；强审计失败回滚业务事务 | `AuditQueryAndMaskingTests.cs:16-280` |
| `tests/Operation.IntegrationTests/Bep/BepAcceptanceTests.cs` | `BepAcceptanceTests` | 15 | 是 | BEP 定义注册/发布/图校验；DAG 顺序；decision；parallel/join；失败停止；read+compute+decision+operation+end 全流程；operation 节点 Rejected；Resume 复用幂等键不重复副作用；进程终止恢复；预算/超时；实例查询 | `BepAcceptanceTests.cs:157-1152` |
| `tests/Operation.IntegrationTests/Bep/BepInstanceAuthorizationTests.cs` | `BepInstanceAuthorizationTests` | 6 | 是 | BEP 实例发起人/无关用户/管理者访问；恢复；权限不变 | `BepInstanceAuthorizationTests.cs` |
| `tests/Workflow.IntegrationTests/Acceptance/B4AcceptanceTests.cs` | `B4AcceptanceTests` | 15 | 是 | Start 锁定义版本；发布新版本不影响运行实例；未授权任务 Claim/Complete 403；并发 Claim 仅一成功；Complete 输入 Schema/状态；重复完成幂等与取消不可完成；超时；重启恢复；事件去重；补偿失败人工恢复；迁移审批；**B4_12 追溯 Operation execution/audit/outbox**；Reject 分支；Transfer 校验 | `B4AcceptanceTests.cs:105-759` |
| `tests/Workflow.IntegrationTests/Acceptance/SystemSchedulingBoundaryTests.cs` | `SystemSchedulingBoundaryTests` | 6 | 是 | 旧事件/计时器路由移除；集成网关认证边界/幂等/冲突；管理计时器仅 bootstrap；注入 TimeProvider；后台 worker | `SystemSchedulingBoundaryTests.cs:105-465` |
| `tests/Workflow.IntegrationTests/Acceptance/WorkflowEventInboxRecoveryTests.cs` | `WorkflowEventInboxRecoveryTests` | 8 | 是 | 崩溃后持久 payload 复用；wait/advance 恢复；并发 worker；丢失事件终态忽略；前向迁移幂等 | `WorkflowEventInboxRecoveryTests.cs:16-284` |
| `tests/Workflow.IntegrationTests/Acceptance/WorkflowInstanceAuthorizationTests.cs` | `WorkflowInstanceAuthorizationTests` | 6 | 是 | 发起人/无关用户/管理者/任务参与者读/恢复/取消权限；HTTP 401/403/业务主体；Resume Operation 步骤以调用者身份执行 | `WorkflowInstanceAuthorizationTests.cs:119-346` |
| `tests/Workflow.IntegrationTests/Acceptance/WorkflowReliabilityRecoveryTests.cs` | `WorkflowReliabilityRecoveryTests` | 3 | 是 | 计时器/任务完成/无 current_step 崩溃恢复 | `WorkflowReliabilityRecoveryTests.cs:11-128` |
| `tests/BusinessData.IntegrationTests/Api/RuntimeRecordApiTests.cs` | `RuntimeRecordApiTests` | 7 | 是 | 旧 records 端点 Create/Get/Update/Delete/If-Match/422/413（夹具开启迁移开关） | `RuntimeRecordApiTests.cs` |
| `tests/BusinessData.IntegrationTests/Api/RuntimeRelationApiTests.cs` | `RuntimeRelationApiTests` | 4 | 是 | 旧 relations 端点 link 列表/创建/删除（夹具开启迁移开关） | `RuntimeRelationApiTests.cs` |
| `tests/BusinessData.IntegrationTests/Api/RuntimeAggregateApiTests.cs` | `RuntimeAggregateApiTests` | 3 | 是 | 旧 aggregate 主从创建 HTTP 行为（夹具开启迁移开关） | `RuntimeAggregateApiTests.cs` |
| `tests/BusinessData.UnitTests/Runtime/BusinessDataRuntimeAggregateTests.cs` 等 | `BusinessDataRuntime*Tests` | 多个单元测试 | 否（单元/内存替身） | BusinessDataRuntime 主从、删除策略、引用校验等内部语义（非 Operation 路径） | `BusinessData.UnitTests/Runtime/*` |
| `tests/Operation.IntegrationTests/Security/ArchitectureBoundaryTests.cs` | `ArchitectureBoundaryTests` | 2 | 否 | Operation.Application/Infrastructure 不引用 Npgsql/BusinessData.Infrastructure/Authorization.Infrastructure（仅引用检查，不覆盖 SQL/语义） | `ArchitectureBoundaryTests.cs:9-59` |

---

## 2. 按 REM-002 要求覆盖情况

| 要求/场景 | 覆盖状态 | 证据 | 说明 |
|---|---|---|---|
| Create / Update / Delete（Operation） | 覆盖 | `OperationWriteModelTests.cs`（create/delete）；既有 `OperationAcceptanceTests`/`IdempotencySecurityTests`（update） | 单记录路径充分 |
| 主从事务成功 | 覆盖 | `OperationWriteModelTests.cs:251-299` | 主 + 2 子、外键注入、children 输出、计数 |
| 子记录失败回滚 | 覆盖 | `OperationWriteModelTests.cs:301-371` | 校验失败/字段策略/关系非法三种，主/子/execution/... 均 0 |
| 父记录授权 | 覆盖 | `OperationWriteModelTests.cs:374-451` | 跨部门 403、伪造 UUID 404、无 PDP 403、成功 |
| 跨部门越权 | 覆盖（父/记录级） | 同上 + `RecordAuthorizationSecurityTests.cs` | 子记录自身记录级/字段策略仅 create 场景 |
| 幂等重复提交 | 覆盖 | `OperationWriteModelTests.cs:15-85,137-200,454-499`；`IdempotencySecurityTests` | create/delete/update |
| 并发修改 | 覆盖（单记录） | `OperationWriteModelTests.cs:211-249,454-499` | delete 并发、create 同键并发；无子记录并发 |
| 审计 | 覆盖（Operation 主记录） | `OperationWriteModelTests.cs` 计数/字段；`AuditQueryAndMaskingTests` | 无子记录独立审计验证 |
| Outbox | 覆盖（Operation） | `OperationWriteModelTests.cs` 计数/事件；`OutboxDispatcherTests` | 无 Workflow/BEP/旧入口 outbox |
| 操作失败恢复 | 部分 | `OperationFaultInjectionTests`（audit/outbox/commit）；Workflow/BEP 恢复测试 | 无聚合子记录中途失败注入（现有校验失败已覆盖回滚）；无 Workflow 经 Operation 受理恢复 |
| 旧 API 是否绕过 Operation | 覆盖默认拒绝 | `OperationWriteModelTests.cs:501-570` | 仅验证 403；未验证开关关闭时无调用/无写入的调用级证据；未覆盖关系端点默认拒绝之外的语义 |
| 真实 PostgreSQL | 覆盖 | `OperationTestDatabase.cs:61-78`、`WorkflowTestDatabase.cs:71-76` | 临时库 + 001–010 迁移 |

---

## 3. 缺失场景（GAP）

| 编号 | 缺失场景 | 影响 | 建议测试（真实 PG） |
|---|---|---|---|
| T-01 | 子记录更新（单子/多子）经 Operation：授权、字段策略、expected_version、回滚 | 无能力验证 | 新增 `OperationAggregateMutationTests`：父锁+子锁、逐子 PDP/记录级、版本冲突 409、失败回滚 |
| T-02 | 子记录删除经 Operation：父授权、删除策略（restrict/cascade/set_null/soft_delete）、子记录授权、并发 | 无能力验证 | 同文件：各 delete_policy 正反向、跨部门子记录拒绝、重复删除 409 |
| T-03 | 替换子集合（原子删旧+增新+改旧）：部分失败整批回滚、集合并发、审计明细 | 无能力验证 | 同文件：旧集合保留/全替换、混合变更、故障注入回滚 |
| T-04 | Operation Delete 的引用完整性/删除策略（当前完全缺失） | 高风险一致性缺口 | 在真实 PG 上验证 restrict 拒绝、cascade/soft_delete 级联、set_null、many-to-many 清理；与 `BusinessDataRuntime.DeleteAsync` 结果比对 |
| T-05 | Operation Create/Update 的引用校验与 reference 规范化 | 可写入悬挂引用 | 引用不存在/跨应用/跨实体/已删记录拒绝；reference 值规范化一致 |
| T-06 | 子记录独立审计/事件（若契约要求） | 可追溯性不足 | 断言 audit 明细含子记录 before/after、outbox 事件含子记录/聚合标识 |
| T-07 | Business Action 定义/执行（BEP 或新 action 类型）经 Operation：版本、授权、幂等、审计、Outbox、失败恢复 | 无能力验证 | 契约/单元 + 集成：action 成功/拒绝/并发/重复/补偿 |
| T-08 | Start Workflow 经 Operation：PDP/记录级授权、幂等键、重复请求不重复实例、受理 Outbox 消费、崩溃恢复、死信重放 | 当前无覆盖且无实现 | 真实 PG + 注入消费者崩溃/重复投递；断言唯一实例与 operation execution/audit/outbox |
| T-09 | Submit/Approve/Reject/Claim/Transfer Task 经 Operation：PDP+候选策略、expected_version、幂等、审计、Outbox、并发/重复 | 当前无覆盖且无实现 | 真实 PG：未授权 403、错误版本 409、重复提交重放、Outbox 重试不重复推进 |
| T-10 | 关系 link 创建/删除经 Operation（many-to-many） | 当前无替代写路径 | 正反向授权、记录存在/跨应用拒绝、幂等、审计/Outbox |
| T-11 | 旧写入口清理回归：开关移除后端点 404/405、无任何业务/审计/Outbox 写入；前端/e2e 改走 Operation | 旧路径残留风险 | API 集成测试 + e2e 回归；grep 门禁测试（可选 CI 脚本） |
| T-12 | BEP Start/Resume 经 Operation 受理：幂等、PDP、审计/Outbox、read 节点授权 | 当前 BEP 绕过且 read 无授权 | BEP 集成：未授权 read 拒绝、重复 Start 不重复实例、恢复不重复副作用 |
| T-13 | Workflow/BEP store 事务回滚验证（GAP-13） | 部分写入/状态不一致风险 | 在步骤间注入异常/进程终止，断言 store 回滚或幂等恢复后状态一致 |
| T-14 | 幂等键必填策略：create/delete/action/start/task 未带键必须 400（契约规定时） | 重复提交风险 | 契约/集成测试覆盖各类型 |
| T-15 | 默认拒绝测试扩展到关系端点与开关关闭后的调用级证据 | 绕过风险 | 扩展 `LegacyCrudWriteEndpoints_DisabledByDefault_AndReadEndpointsStillWork` 至 relations 与“不触发 BusinessDataRuntime 写方法”断言 |
| T-16 | e2e 当前静态推断会因默认禁用旧 records 端点而失败 | CI/验收失败 | 迁移 `e2e/scripts/seed.mjs`、`e2e/tests/e2e.spec.ts` 到 Operation；新增负向用例验证 403 |

---

## 4. 结论

- 现有测试对**单记录 Operation 写模型**（create/update/delete）、**主从创建**、**父记录绑定授权**、**幂等/并发/审计/Outbox/故障回滚** 有真实 PG 覆盖，证据充分。
- 对**子记录改/删/替换**、**Business Action**、**Workflow/BEP 经 Operation**、**关系写入 Operation 化**、**旧入口清理**、**删除策略/引用校验经 Operation** 均无测试且当前无实现；需按 `IMPLEMENTATION-PLAN.md` 在 PCR 批准后补齐 P0 场景（T-01～T-16）。
- 不得以 `BusinessData.UnitTests` 的 Runtime 单元测试或 `RuntimeRecordApiTests` 的旧入口测试替代 Operation 路径验收；也不得用 Mock 结果宣称统一写模型完成。
