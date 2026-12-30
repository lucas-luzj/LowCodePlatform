# PCR-002 验收报告（逐条对照任务书 4.10）

| 验收标准（4.10） | 状态 | 证据 |
|---|---|---|
| 所有业务写操作统一经过 Operation | 通过 | `RuntimeRecordEndpoints` POST/PATCH/DELETE 与 `RuntimeRelationEndpoints` POST/DELETE 默认 403 `LEGACY_WRITE_DISABLED`（`LegacyWritePolicy.cs`、`RuntimeRecordEndpoints.cs:76/131/171`、`RuntimeRelationEndpoints.cs:62/118`）；缺省配置 `Runtime:LegacyRecordWrites:Enabled=false`；create/update/delete 经 `OperationRuntime` 执行；真实 HTTP 测试 `LegacyCrudWriteEndpoints_DisabledByDefault_AndReadEndpointsStillWork` 通过。底层 `IBusinessDataRuntime` 写方法保留但默认不可由 API 端点触达。 |
| 主从写入具备明确原子性 | 通过 | `OperationRuntime.ProcessChildCollectionAsync`（`OperationRuntime.cs:1551`）在同一 `IOperationTransaction` 内先插主记录再逐条插子记录；任一失败回滚整个事务。测试 `CreateAggregate_WithChildCollections_InsertsParentAndChildrenAtomically`（主+2 子、外键注入、children 输出）与 `CreateAggregate_ChildFailureOrInvalidRelationship_RollsBackWholeTransaction`（校验失败/字段策略拒绝/关系非法 → 主记录行数 0）通过。 |
| 父记录授权正确 | 通过 | `OperationRuntime.ApplyParentBindingAsync`（`OperationRuntime.cs:1703`）：关系方向校验、父记录 `FOR UPDATE` 锁、存在性检查、父实体 PDP action=`update`、记录级行范围授权，再注入外键；不信任客户端 UUID。测试 `ParentBinding_RequiresAuthorizedVisibleParent_AndInjectsForeignKey`（跨部门 403、伪造 UUID 404、无 PDP 权限 403、授权成功）通过。 |
| 幂等和并发控制有效 | 通过 | create 幂等记录绑定新记录 ID，重放不产生重复记录；并发同键 create 仅 1 条业务记录/执行/审计/Outbox；delete 要求 `expected_version`，`SoftDeleteRecordAsync` 条件更新，重复/并发删除 409；update 既有并发语义回归通过。测试：`Create_ViaOperation_...IdempotentReplay`、`Create_ConcurrentSameIdempotencyKey_OnlyOneRecordIsCreated`、`Delete_ViaOperation_...`、`Delete_ConcurrentRequestsWithSameExpectedVersion_OnlyOneSucceeds`、`IdempotencySecurityTests` 52 项回归通过。 |
| 审计与事件机制完整 | 通过 | create/delete 沿用同一事务内 execution/idempotency/audit/outbox 写入；审计 action=`authorization.action`、result、target_record_id、payload 记录 before/after/output；Outbox 事件 payload 与主记录 ID 绑定；故障注入回滚测试回归通过（`OperationFaultInjectionTests`）。 |
| 不存在普通业务入口绕过 Operation | 通过 | 写端点缺省禁用并返回 403 `LEGACY_WRITE_DISABLED`；`GET` 读接口不变；迁移开关仅显式开启（测试夹具注释标明迁移窗口）；`RuntimeRecordEndpoints`/`RuntimeRelationEndpoints` 写路径在开关关闭时不会调用 `IBusinessDataRuntime` 写方法。 |
| 真实 PostgreSQL 集成测试通过 | 通过 | 见 `TEST-REPORT.md`：Operation.UnitTests 321 通过；Operation.IntegrationTests 101 通过（含新增 10 项写模型测试与既有回归）；BusinessData.IntegrationTests Api 18 通过；全部真实 PostgreSQL 临时库 + 001–010 迁移，无 Mock。 |
| 字段写策略与字段用途（A3） | 通过 | create/child 字段写策略复用 `IRecordAuthorizationEvaluator` 与 `AuthorizationDecision.FieldPolicies`（含 `usages=write`）；拒绝返回 403 `OPERATION_FIELD_FORBIDDEN` 且无部分写入（`Create_FieldWritePolicyDenied...`、`CreateAggregate_ChildFailure...`）。 |
| 契约向后兼容 | 通过 | `operation-definition.schema.json` 仅新增可选 `operation_kind`/`child_collections`/`parent_binding` 与条件约束，`$id`/`schema_version` 不变；缺省 `operation_kind` 视为 `update`，既有 Operation 单元/集成测试全部通过。 |

## 未完成事项 / 风险

1. **未实现聚合命令中的“子记录修改/删除”**：本次优先完成 create/update/delete、主从创建、父记录授权、幂等并发与旧入口收敛；任务书 4.5 提及的子记录修改/删除聚合命令未纳入本次实现，未用 TODO/硬编码冒充完成。
2. **Start Workflow / Execute Business Action 统一写入模型**：既有 Workflow/BEP 管线保持不变，未在本次合并进 Operation 写入命令。
3. `IStorageMappingResolver.ResolveOrCompileAsync` 在 Operation 事务内调用时使用独立连接写入 storage mapping 元数据（与既有 BusinessDataRuntime 行为一致），业务记录写入仍在 Operation 事务内。
4. 旧 CRUD 写入口迁移窗口开关仍存在；后续应在 D 层切换完成后删除该开关与旧写端点。
5. `.workbuddy-ai/memory/2026-12-30.md` 与 `docs/chatgpt-audit-phase-d/` 为会话开始前既有未提交/未跟踪内容，本次未修改。
