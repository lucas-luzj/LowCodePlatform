# A3-R5 附件：应用发现接口（`application.discover`）性能优化调查计划

**任务编号：** `A3-R5`（§5，仅设计调查）  
**目标端点：** `GET /api/v1/runtime/applications`  
**对应代码：** `src/backend/Platform.Api/Endpoints/ApplicationEndpoints.cs` (`DiscoverRuntimeApplicationsAsync`, L196–243)  
**依据：** `A3-RESOURCE-AUTH-SPEC-001` v1.0.0 §11.2  
**状态：** 只读调查完成，**等待负责人批准，本任务不执行重构编码。**

---

## 1. 现状与性能影响分析

### 1.1 当前实现（N = `definition.application` 总行数）

```text
GET /api/v1/runtime/applications
  1. applications.ListAsync()                        -> 全表扫描，无 LIMIT / 分页
  2. foreach (record in records)                     -> O(N) 串行循环
       authorizationService.EvaluateResourceAsync(
         principal, (record.Id, "application", record.ApplicationCode), "discover")
       -> Indeterminate 则直接中断抛 503/Indeterminate
       -> IsPermitted 则加入返回列表
```

### 1.2 数据库访问次数与连接开销（每次 HTTP 请求）

当前 `PostgresApplicationRepository`、`PostgresResourcePolicyStore`、`PostgresAuditTrail` **每个方法调用各自调用 `_openConnection()` 获取并归还连接**，没有请求级连接复用。

设应用总数为 `N`，当前主体有效角色数 `> 0`：

| 场景 | 连接获取次数 | SQL 语句数 | 事务数 | 备注 |
|---|---|---|---|---|
| **冷路径 / 缓存未命中** | `1 + 3N`（List + Revision + ListActive + Audit） | `1 + 4N`（`List` 1 条 + `GetPolicyRevision` 1 条 + `ListActivePolicies` 含 `SET TRANSACTION READ ONLY` + `SELECT revision` + `SELECT resource_policy` 共 3 条（另加 BEGIN/COMMIT） + `INSERT auth.audit_event` 1 条） | `N` 个只读 `REPEATABLE READ` 事务 + `N` 次隐式写事务 | 每增加 1 个应用增加 3 次连接借还、2 次只读查询、1 次同步审计写入 |
| **热路径 / 全部缓存命中** | `1 + N` | `1 + N`（List + N 次 `GetPolicyRevision`） | 0（单语句 autocommit） | 仍呈 O(N) 串行 RTT，无批量化 |
| **无有效角色** | `1 + 2N`（List + `GetPolicyRevision`×2 + Audit） | `1 + 3N`（不含策略查询，但仍调 revision 与审计） | 0 | `DefaultAuthorizationService` 查 1 次 revision，PDP 内又查 1 次 revision |

**N 增长量级估算（单次请求、无并发）：**
- `N = 10`：冷路径 ~31 次连接借还 / ~41 条 SQL；热路径 ~11 次 RTT。
- `N = 100`：冷路径 ~301 次连接借还 / ~401 条 SQL（若单次 PG 往返+fsync 写入 1–3ms，单请求耗时可达 300ms–1.2s）；热路径 ~101 次 RTT。
- `N = 1000`：冷路径 ~3001 次连接借还 / ~4001 条 SQL，极易触发 Npgsql 连接池排队与请求超时；若并发 20 QPS，将直接压垮 PostgreSQL 写入 IOPS（同步 `auth.audit_event` 插入）和连接数。

### 1.3 审计事件数量与附带语义问题

- **事件放大**：冷路径每次发现接口请求会同步写入 **N 条** `auth.audit_event`（无论应用最终是否可见，Denied/NotApplicable 也逐条落库），在多应用租户下会产生大量低价值读审计噪声，并因 `auth.audit_event` 带 append-only 触发器且无分区，表体积膨胀极快。
- **语义偏差（顺带发现，待负责人确认）**：`DefaultResourceAuthorizationPdp.ResolveAuditEventName` (L250–252) 当前没有为 `application.discover` 定义独立分支，当决策为 `Permit` 时会落到兜底分支并记录为 `ApplicationAccessGranted`（而非专门的发现事件或 `ResourceAuthorization*`），可能导致审计分析将“看到应用列表”误判为“已进入应用”。

---

## 2. 批量策略查询可行性分析

### 2.1 数据库与索引基础

查看 `database/migrations/011_a3_resource_authorization.sql`：
- `auth.resource_policy_revision` 主键为 `application_id`。
- `auth.resource_policy` 索引 `ix_auth_resource_policy_lookup` 前导列为 `(application_id, resource_type, resource_id, action, status, subject_type, subject_id, department_scope, department_id)`。

完全支持在**单个 `REPEATABLE READ` 只读事务**内完成批量查询：

```sql
-- 1. 批量读取当前页/候选应用的权威 revision（缺失行默认为 0）
SELECT application_id, revision
FROM auth.resource_policy_revision
WHERE application_id = ANY(@application_ids);

-- 2. 批量读取全部候选应用下与当前主体角色相关的 active discover 策略
SELECT id, application_id, resource_type, resource_id, action, effect,
       subject_type, subject_id, department_scope, department_id, status,
       created_at, created_by, updated_at, updated_by
FROM auth.resource_policy
WHERE application_id = ANY(@application_ids)
  AND resource_type = 'application'
  AND action = 'discover'
  AND status = 'active'
  AND subject_type = 'role'
  AND subject_id = ANY(@role_codes)
ORDER BY application_id ASC, id ASC;
```

**收益对比（以冷路径、单页 50 个应用为例）：**
- 连接借还：`1 + 150 = 151` → `2`（或若应用表分页与策略表同连接，可降至 `1`–`2`）。
- 只读事务：`50` → `1`。
- 策略查询 SQL：`100` → `2`。
- 若为热路径缓存校验：只需 `1` 次 `SELECT application_id, revision WHERE application_id = ANY(@application_ids)`，再对 miss 子集执行第 2 条 SQL（或直接对整批执行 1 次查询，避免复杂两段式分支）。

### 2.2 潜在限制与注意点

1. **只读资源过滤条件**：`resource_id` 必须严格匹配对应 `application_code`（`StringComparison.Ordinal` 精确匹配）。因为不同应用的 `application_code` 不同，SQL 过滤到 `application_id = ANY(@application_ids)` 后，在内存中按 `(application_id, resource_id)` 与各应用的 `ApplicationRecord.ApplicationCode` 严格对齐（或 SQL 中使用 `unnest(@application_ids, @application_codes)` 精确配对 `JOIN`）。
   - **推荐 `unnest` 精确配对写法**：避免同一应用下历史残留或脏数据 `resource_id` 被无意义扫出。
2. **审计策略权衡（需负责人决策）**：
   - 选项 A（保持现状）：仍逐应用写入 `N` 条审计事件，改为单条批量 `INSERT`（1 次往返写入 N 行，但表膨胀问题仍在）。
   - 选项 B（推荐，需修订/澄清 §15 审计粒度）：对于 `application.discover` 这种列表发现接口，仅记录 **1 条汇总审计事件**（如记录可见数量、候选数量、correlation_id，不泄露不可见应用 ID/Code）；若发生 `Indeterminate` 或异常则记录失败事件。
   - **注意**：选项 B 涉及审计事件语义/Schema 确认，在负责人批准前不得擅自变更。

---

## 3. 批量决策与单资源 PDP 语义一致性保证

为杜绝“批量路径与单资源 PDP 逻辑分叉”，设计必须满足以下不变量：

1. **前置主体与部门校验完全复用**：
   - 在执行批量 SQL 之前，先调用与单资源 PDP / 缓存完全一致的校验逻辑：
     - `principal == null || PrincipalId == Guid.Empty || !IsActive || IsBootstrapAdmin` → 全批直接 `Deny(INVALID_PRINCIPAL_CONTEXT)`，不查库。
     - `ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, out _)` → 失败则全批直接 `Indeterminate(INVALID_DEPARTMENT_CONTEXT)`，不查库、不读/写缓存。
2. **评估内核完全复用**：
   - 在单个 `REPEATABLE READ` 只读事务快照中拿到 `(revisionsByAppId, policiesByAppId)`。
   - 对候选列表中每个应用 `(app.Id, app.ApplicationCode)`，构造相同 `AuthorizationResource(app.Id, "application", app.ApplicationCode)` 与 `action = "discover"`，直接调用 **同一个纯函数** `ResourcePolicyEvaluator.Evaluate(principal, resource, action, appPolicies, appRevision)`。
   - 因此自动继承：
     - 默认拒绝（无策略 → `NotApplicable`）。
     - `StringComparison.Ordinal` 精确匹配、禁通配符。
     - Deny Overrides、无 Priority。
     - 畸形策略 fail-closed（`Indeterminate(POLICY_EVALUATION_FAILED)`）。
     - `global` / `exact_department` 严格校验。
3. **错误处理一致**：
   - 策略存储不可用 / 查询失败 → 全批返回 `Indeterminate(POLICY_STORE_UNAVAILABLE)` → HTTP `503 AUTH_SERVICE_UNAVAILABLE`。
   - 任一应用评估结果 `Indeterminate` → 按现行端点语义 fail-closed 返回 `503` 或 `Indeterminate`，绝不静默跳过该应用或返回 `Permit`。
4. **缓存一致性**：
   - 热路径若继续使用 `IResourceAuthorizationCache`，则每个应用仍用相同的 8 维 `ResourceAuthorizationCacheKey`（含各自的 `PolicyRevision`），先校验部门上下文再查缓存；`Indeterminate` 绝不入缓存。
   - 需在批量场景下补充契约一致性测试：随机/矩阵构造多角色、多部门、Permit/Deny 混合、缺失策略、畸形策略、撤销策略等样本，断言 `BatchEvaluate` 结果与逐个调用 `IAuthorizationService.EvaluateResourceAsync` 的 `(Decision, ReasonCodes, MatchedPolicyIds, PolicyRevision)` **逐项完全一致**。

---

## 4. 分页与最大结果数方案

### 4.1 两种分页策略对比

| 方案 | 做法 | 优点 | 缺点 |
|---|---|---|---|
| **方案 1：先分页扫描候选，再授权过滤** | SQL 按 `application_code > @cursor ORDER BY application_code ASC LIMIT @scanLimit` | 每次 DB 查询严格有界 | 若前 50 个应用用户均无权限，可能返回空数组但仍有下一页（必须暴露 `next_cursor` 让客户端继续翻页），或需循环多批次凑满 `limit` |
| **方案 2（推荐）：内部有界批次扫描 + 游标分页（凑满或触达上限）** | SQL 按 `application_code > @cursor ORDER BY application_code ASC LIMIT @batchSize`（如 `@batchSize = clamp(limit * 4, 50, 200)`），每批调用批量授权过滤，凑满 `limit` 条或扫描达到单请求安全上限（如最多 `MAX_SCAN = 1000`）即停止并返回 `next_cursor` | 无“全表内存加载”；绝不泄露无权应用总数量；不会轻易出现“有权限却返回空页”；单请求 DB 负载有硬上限 | 在极端稀疏权限（如 10,000 个应用中用户只有最后 1 个权限）下仍需翻页 |

### 4.2 参数与契约建议（需协议审批）

- 查询参数（可选、默认兼容）：
  - `limit`：默认 `50`，最小 `1`，最大 `200`（超限返回 `400 INVALID_REQUEST`）。
  - `cursor`：按 `application_code` 编码的不透明游标（建议复用 Query 模块 HMAC 签名/校验或 Base64Url 编码并严格校验非法值返回 `400`；不得暴露内部 UUID `application_id`）。
- 响应结构注意：
  - 当前 `GET /api/v1/runtime/applications` 返回裸数组 `RuntimeApplicationSummaryResponse[]`。
  - **改为 `{ items, next_cursor, has_more }` 属于破坏性 HTTP 协议变更**（需走协议变更日志审批，并在前端同步切换；由于项目尚无历史兼容包袱，若决定分页可直接切换最新格式，否则暂保留数组结构并仅在后端引入内部上限或待统一协议升级时改响应体）。

---

## 5. 推荐分阶段落地路径（待负责人批准后立项）

1. **前置条件**：完成 A3-R5 P1（统一 `ValidateDepartmentContext`、修复缓存绕过）与 P2（非空 `expected_revision`）。
2. **Phase 1（内部性能优化，零协议变更）**：
   - 在 `IResourcePolicyStore` / `PostgresResourcePolicyStore` / `InMemoryResourcePolicyStore` 新增批量只读方法（例如 `ListActivePoliciesBatchAsync`），使用单个 `REPEATABLE READ` 只读事务 + `unnest` 精确配对。
   - 在 `IAuthorizationService` / `DefaultAuthorizationService` 或专用批量评估方法中复用 `ValidateDepartmentContext` + `ResourcePolicyEvaluator.Evaluate` + 现有 `IResourceAuthorizationCache`。
   - 保持 `GET /api/v1/runtime/applications` 响应体不变，仅消除 N+1 连接与事务放大，并添加一致性对比测试与 SQL 计数断言测试。
3. **Phase 2（协议与审计收口，需单独审批）**：
   - 确定 `application.discover` 审计粒度（汇总 1 条 vs 批量逐条）及独立事件名（修复当前复用 `ApplicationAccessGranted` 的偏差）。
   - 确定分页响应结构（`items` / `next_cursor` / `has_more`）、`limit` 上限与最大扫描上限。

---

## 6. 待负责人裁决项

1. 是否批准 Phase 1（仅批量读路径优化、零 API 变更）作为独立后续任务实施？
2. `application.discover` 的审计粒度：选择 **批量逐条写入** 还是 **单次请求汇总 1 条**？是否同时修正 `Permit` 误记为 `ApplicationAccessGranted`？
3. 分页契约：是否批准将 `GET /api/v1/runtime/applications` 响应体切换为 `{ items, next_cursor, has_more }`？默认/最大 `limit`（建议 50/200）与单请求最大扫描数（建议 1000）是否合适？
