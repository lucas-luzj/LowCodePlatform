# REM-002 缺口分析（GAP-ANALYSIS）

- 状态：`PARTIALLY_IMPLEMENTED_PENDING_R2-5`（单记录 CRUD 的 BusinessData 事务协作/引用与删除策略已接线；聚合子更新删除、Workflow/BEP/Business Action 仍受协议与实现缺口阻塞）
- 基线：`remediation/remaining-r0` HEAD `20270ec`
- 依据：`CURRENT-STATE.md` 的证据索引；所有结论以实际代码/测试为准，未以文件名或 Mock 推断能力。

---

## 1. 缺口清单

| 编号 | 缺口描述 | 证据（文件:行） | 影响 | 责任层/工程 | 是否阻塞 Phase D |
|---|---|---|---|---|---|
| GAP-REM002-01 | `operation_kind` 仅 `update/create/delete`；无子记录更新/删除/替换集合类型，无 aggregate 命令模型 | `OperationDefinitionParser.cs:109-119,287-317`；`operation-definition.schema.json:167-181,283-325`；`OperationRuntimeAbstractions.cs:149-262`；`docs/remediation/PCR-002/ACCEPTANCE-REPORT.md:17` | 主从聚合的“改/删子行/整集合替换”无统一写入口；只能拆多次 Operation（违反 D-ADR-004 原子聚合要求）或回退旧 CRUD | Operation（契约/运行时）+ BDM | 是（`BLOCKED: CONTRACT_UNDEFINED` / `PROTOCOL_CHANGE_REQUIRED`，需 PCR-003 审批） |
| GAP-REM002-02 | Operation Delete 曾未执行删除策略；现已通过 `IBusinessDataWritePort.DeleteInTransactionAsync` 在 Operation 原事务中委托 BusinessData Runtime，覆盖 restrict/cascade/soft_delete/set_null 与 many-to-many 清理 | `OperationRuntime.cs` 的 `DeleteBusinessRecordInTransactionAsync`；`BusinessDataRuntime.cs` 的 `DeleteInTransactionAsync` / `ApplyDeletePoliciesAsync` / `ApplyManyToManyDeletePolicyAsync`；`PostgresBusinessRecordRepository` 与 `PostgresRecordRelationRepository` 共用 `PostgresBusinessSession` | 删除策略与物理软删由唯一 BusinessData 写路径执行；回归证据待 R2-5 | Operation + BusinessData | 否（代码接线完成，R2-5 回归待执行） |
| GAP-REM002-03 | Operation Create/Update 曾只调用纯值 validator；现已改为把原始 patch/data 交给 BusinessData ambient-transaction write port，由 BusinessData 统一做值校验、Reference 规范化与引用完整性校验 | `OperationRuntime.cs` 的 `CreateBusinessRecordInTransactionAsync` / `UpdateBusinessRecordInTransactionAsync`；`BusinessDataRuntime.cs` 的 `CreateInTransactionAsync` / `UpdateInTransactionAsync` / `ValidateReferencesAsync` | 不再存在 Operation 与 BusinessData 两套值/引用校验路径；回归证据待 R2-5 | Operation + BusinessData | 否（代码接线完成，R2-5 回归待执行） |
| GAP-REM002-04 | 子记录创建缺少独立业务规则/不变量/状态转换、独立审计与独立领域事件；仅父记录一条 audit/outbox | `OperationRuntime.cs:1132-1156,1551-1701,1231-1267`（子循环只做校验/字段策略/插入；无 precondition/rule/invariant/event/audit） | 子记录写行为与主记录不一致；审计/事件无法按子记录追溯；不满足“所有写入可审计” | Operation | 是（审计/事件完整性） |
| GAP-REM002-05 | 父记录授权动作硬编码为 `update`（`ParentPdpActionUpdate`），子实体 PDP 动作硬编码为 `create`；关系级授权（主体是否有权操作该关系）未建模 | `OperationContractConstants.cs:62-64`；`OperationRuntime.cs:1604-1612,1763-1770`；关系定义无操作级授权字段（`OperationRuntime.cs:1566-1578,1727-1739` 仅方向/类型校验） | 无法表达“仅绑定某类父实体/关系”的细粒度策略；父实体 `update` 许可可能过宽或过窄 | A3 + Operation + Definition（PCR） | 是（授权模型需上游确认） |
| GAP-REM002-06 | many-to-many 关系 link 创建/删除无 Operation 写模型；旧端点默认禁用后无替代路径 | `RuntimeRelationEndpoints.cs:62/118`；`OperationRuntime.cs` 无 relation 写入；`OperationContractConstants.cs:56-64` 无 relation kind；Schema 无 relation 定义 | 迁移窗口关闭后关系写入不可用；若开启开关则绕过 Operation/审计 | Operation + BusinessData（PCR） | 是（`BLOCKED: CONTRACT_UNDEFINED`） |
| GAP-REM002-07 | 无 Business Action 定义协议与执行入口；`effect` 仅 `set_field` | `OperationDefinitionParser.cs:495-507`；`OperationContractConstants.cs:66-67`；`BepModels.cs:132-160`（BEP 为 DAG，非 Action 定义）；`BepEndpoints.cs:85` | 业务动作无法以固定版本定义、统一授权/幂等/审计；BEP 启动自身绕过 Operation | Operation + BEP + D1/D3（PCR） | 是（`BLOCKED: CONTRACT_UNDEFINED`） |
| GAP-REM002-08 | Workflow Start 不经过 Operation：无 Operation 执行/幂等/审计/Outbox，无目标记录 PDP/记录级授权；`business_key` 非唯一 | `WorkflowEndpoints.cs:109,289-318`；`WorkflowRuntime.cs:47-135`；`006_operation_workflow_runtime.sql:317-318`；`WorkflowRuntime.cs:2350-2403` | 启动审批/业务动作可绕过 Operation 授权/审计/幂等；重复 Start 产生重复实例；D-ADR-004/PCR-003 要求的“持久事件/受理 + 幂等消费”未建立 | Workflow + Operation + A3（PCR） | 是（`BLOCKED: PROTOCOL_CHANGE_REQUIRED`） |
| GAP-REM002-09 | Workflow Task Claim/Complete/Reject/Transfer 不经过 Operation；直接写 `workflow.human_task`/`workflow.instance`；无业务审计/Outbox/记录级授权/字段策略 | `WorkflowEndpoints.cs:157-192,365-424`；`WorkflowRuntime.cs:499-807,2433-2499`；`PostgresWorkflowStore.cs:345-480` | 审批提交/驳回等业务动作无统一 Operation 记录、审计、Outbox、幂等契约；权限仅 candidate roles/departments，未接入 A3 PDP/记录级策略 | Workflow + Operation + A3（PCR） | 是（`BLOCKED: PROTOCOL_CHANGE_REQUIRED`） |
| GAP-REM002-10 | BEP Start/Resume 与节点检查点写入绕过 Operation；BEP 无业务审计/Outbox/幂等/实例 PDP；read 节点直读 BusinessData 无 PDP | `BepEndpoints.cs:85,98,219-256`；`BepRuntime.cs:47-127,793,1729-1771`；`PostgresBepStore.cs:377,417,460`；无 audit/outbox 代码（grep 证据） | 动作编排入口无统一写模型；read 节点可能泄露未授权记录（`GetAsync` 无授权） | BEP + Operation + A3（PCR） | 是（`BLOCKED: CONTRACT_UNDEFINED`） |
| GAP-REM002-11 | 旧 CRUD 写入口开关仍存在且仍有调用者（测试夹具、e2e、前端适配器）；默认拒绝消息中的路径与实际端点不一致 | `LegacyWritePolicy.cs:12-21`；`appsettings.json:13-15`；`RuntimeRecordEndpoints.cs:76/131/171`；`RuntimeRelationEndpoints.cs:62/118`；`OperationApiTestBase.cs:42-58`；`RuntimeApiTestSupport.cs:42`；`QueryApiTestSupport.cs:41`；`WorkflowApiFactory.cs:43`；`e2e/scripts/seed.mjs:386/408`；`e2e/tests/e2e.spec.ts:115`；`record-api-adapter.ts:191/236/263`；`data-sources.ts:86-111`；消息见 `LegacyWritePolicy.cs:14-15` 对比实际路由 `OperationEndpoints.cs:49` | 旧写路径未真正删除；e2e 当前静态推断会 403；前端仍可构造旧写请求；运维消息误导 | Platform.Api + 前端 + e2e + 测试工程 | 是（旧入口清理是 6.7 验收项） |
| GAP-REM002-12 | Operation 曾直接 SQL 写 `business.business_record`，并由独立连接 provision StorageMapping；现已删除 Operation 物理记录写 SQL，create/update/delete 统一通过 BusinessData port，StorageMapping 查询/创建/保存/弃用均可加入同一 transaction scope | `OperationRuntime.cs` 的 BDM write wrappers；`OperationRuntimeAbstractions.cs` 仅暴露事务 scope；`PostgresOperationTransactionRunner.cs` 不再含 record INSERT/UPDATE/DELETE；`PostgresStorageMappingRepository.cs` 使用 `PostgresBusinessSession.OpenAsync(..., transaction, ...)`；`StorageMappingResolver.cs` 将 scope 传递至 mapping repository | Operation 与 BusinessData 共用同一 PostgreSQL connection/transaction，减少双实现与 mapping 悬挂风险；真实 PostgreSQL 原子回滚仍待 R2-5 | Operation + BusinessData | 否（代码接线完成，R2-5 回归待执行） |
| GAP-REM002-13 | Workflow/BEP 的“实例锁事务”不覆盖实际 store 写入（store 方法各开新连接自动提交），无法整体回滚 | `PostgresWorkflowStore.cs:42-90` vs `169-255,257-...`；`PostgresBepStore.cs:377,417,460`；`WorkflowRuntime.cs:121-133,1544-1581` | 进程在步骤间崩溃可能留下部分状态；依赖幂等/恢复逻辑兜底；审计/Outbox 无法与状态写入同事务 | Workflow + BEP（各自工程） | 是（可靠性；可由 Operation 受理 + 幂等消费缓解，但 store 事务需上游修复或正式端口保证） |
| GAP-REM002-14 | 幂等覆盖不一致：Operation 仅在 `idempotency_policy.required=true` 或调用方主动带键时生效；Workflow Start/BEP Start/旧 CRUD Create 无幂等 | `OperationRuntime.cs:161-167,256-310`；`WorkflowRuntime.cs:47-135`；`BepRuntime.cs:47-127`；`RuntimeRecordEndpoints.cs:68-103` | 未带键的 create/delete/start 重复请求可能产生重复业务记录/实例 | Operation + Workflow + BEP + Platform.Api（契约需规定高风险动作必须 required） | 是（需契约明确默认策略） |
| GAP-REM002-15 | 测试覆盖缺口：无子记录更新/删除/替换、Operation 删除策略、引用校验、Workflow/BEP 经 Operation、关系 link Operation、旧入口清理后回归、e2e 默认拒绝适配 | 见 `TEST-COVERAGE-ANALYSIS.md` | 无法证明统一写模型完整；e2e 与默认拒绝策略冲突 | 各工程测试 + D6 | 是（验收门禁） |

---

## 2. 任务书 6.3 操作类型矩阵（现状对照）

| 操作类型 | 现状 | 证据 | 结论 |
|---|---|---|---|
| Create | **已实现（单记录）** | `OperationRuntime.cs`；`BusinessDataRuntime.CreateInTransactionAsync`；测试 `OperationWriteModelTests.cs`（待 R2-5 回归） | 经 Operation；PDP/记录级/字段策略/幂等/审计/Outbox；BDM 同事务负责值校验、Reference 规范化与引用完整性 |
| Update | **已实现（单目标）** | `OperationRuntime.cs`；`BusinessDataRuntime.UpdateInTransactionAsync`；测试 `OperationWriteModelTests.cs`（待 R2-5 回归） | 经 Operation；PDP+记录级+字段策略+版本+审计/Outbox；BDM 同事务负责值校验与引用完整性 |
| Delete | **已实现（单目标软删）** | `OperationRuntime.cs:1285-1549`；测试 `OperationWriteModelTests.cs:137-249` | 经 Operation；强制 `expected_version`+锁+PDP+审计；缺删除策略/引用检查（GAP-02） |
| Create Master With Children | **已实现（主 + 子创建）** | `OperationRuntime.cs:1132-1156,1551-1701`；测试 `OperationWriteModelTests.cs:251-371` | 同一 `IOperationTransaction` 原子回滚；子实体 PDP `create`+字段策略；缺子规则/审计/事件（GAP-04）、引用校验（GAP-03） |
| Create Child | **已实现（`parent_binding` 绑定既有父记录；或 `child_collections` 随父创建）** | `OperationRuntime.cs:1007-1020,1703-1793`；测试 `OperationWriteModelTests.cs:374-451` | 父记录锁+父实体 PDP `update`+记录级行范围；缺关系级授权/可配置父动作（GAP-05） |
| Update Child | **未实现（`NOT_STARTED`）** | 无子记录 update 契约/运行时；`OperationDefinitionParser.cs:300-310` 禁止非 create 使用 child 字段；`OperationRuntimeAbstractions.cs:149-262` 仅单记录方法 | 无统一入口；需新 Operation 类型/子记录命令契约（PCR） |
| Delete Child | **未实现（`NOT_STARTED`）** | 同上；Delete 分支只处理 `target_record_id`（`OperationRuntime.cs:1305-1430`） | 无统一入口；需父授权+子删除策略+expected_version 契约（PCR） |
| Replace Child Collection | **未实现（`NOT_STARTED`）** | 无集合替换定义/运行时；`child_collections` 仅 create 输入（`OperationRuntime.cs:1132-1156`） | 无统一入口；需原子替换语义（删除旧行/更新/新增+冲突策略）（PCR） |
| Business Action | **未实现（`NOT_STARTED`）** | `OperationDefinitionParser.cs:495-507` 仅 `set_field`；无 action 定义 Schema/端点；BEP 为 DAG 编排（`BepModels.cs:132-160`） | 无定义协议/统一执行入口；需 PCR（GAP-07） |
| Start Workflow | **未统一（绕过 Operation）** | `WorkflowEndpoints.cs:109,289-318`；`WorkflowRuntime.cs:47-135`；无 Operation/幂等/审计/Outbox；无 PDP | 需按 6.6 设计经 Operation 受理 + 持久事件/幂等消费（GAP-08） |
| Submit Workflow Task | **未统一（绕过 Operation）** | `WorkflowEndpoints.cs:166-174,376-388`；`WorkflowRuntime.cs:559-637`；直接 store 写入（`PostgresWorkflowStore.cs:368-392`） | 需经 Operation 的提交动作契约（授权/幂等/审计/Outbox/重试）（GAP-09） |
| Approve/Reject Workflow Task | **未统一（绕过 Operation）** | `WorkflowEndpoints.cs:176-183,390-402`；`WorkflowRuntime.cs:639-725`；Reject 直接写 task 状态并推进（`:701-723`） | 需经 Operation 的审批/驳回动作契约；保留 Workflow 状态机引擎，不复制引擎（GAP-09） |

---

## 3. 阻塞项

| 阻塞代码 | 范围 | 解除条件 |
|---|---|---|
| `BLOCKED: CONTRACT_UNDEFINED` | 子记录更新/删除/替换集合、Business Action、关系 link 写模型、BEP 动作协议 | 审批 `PROTOCOL-CHANGE-REQUEST.md` 中 REM-002 PCR（扩展现有 PCR-003 或新 PCR）；冻结 Operation 契约/错误码/事务协作端口 |
| `BLOCKED: PROTOCOL_CHANGE_REQUIRED` | Workflow Start/Task 经 Operation 的统一写模型、持久事件/受理/幂等消费 | Operation/Workflow/A3/BDM 联合批准 PCR；明确事务边界与异步受理契约 |
| `BLOCKED: SECURITY_BOUNDARY_UNCLEAR` | 父/子/关系级授权动作、字段用途、BEP read 节点授权 | A3 批准授权模型扩展（PCR-001 后续）；Operation 不得自行实现权限判断（任务书 7） |

> 注：现有单记录 Create/Update/Delete 与主从创建能力已存在，但 Phase D 的 D3 写能力按 `D0-OPEN-ISSUES.md:9` 在 PCR-003 批准前不得开发或启用；REM-002 实施必须先解除上述契约阻塞。
