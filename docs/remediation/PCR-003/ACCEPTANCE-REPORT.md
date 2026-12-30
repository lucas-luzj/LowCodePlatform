# PCR-003 验收报告

对照 `docs/chatgpt-audit-phase-d/09-PhaseD重建前置条件整改任务书.md` 5.9 验收标准逐条说明。

## 1. 验收标准对照（5.9）

| 验收标准 | 状态 | 证据 / 说明 |
|---|---|---|
| 模块版本和平台定义版本明确绑定 | 已满足（上游契约；模块层不在基线） | 当前基线无 BusinessModule（Phase D 已回滚）。平台侧已建立 `business_record.definition_version/mapping_version ↔ business.storage_mapping ↔ definition.definition_version` 精确绑定与可追溯断言（`RecordBinding_IsTraceableToMappingAndDefinitionVersionRows`）；`VERSION-BINDING-MODEL.md` 明确模块版本必须保存精确版本号，不得用 Code/ContentHash 推断。模块发布快照属 Phase D D 层，须复用本契约。 |
| 发布产物不可变 | 已满足 | 定义已发布版本由触发器保护（内容/哈希/时间戳不可改、不可删，仅 `published→deprecated`）；`storage_mapping` 内容不可改不可删。测试 `PublishedVersion_IsImmutable_AndCannotBeRepublishedOrReverted`、`PublishedDefinitionAndProvisionedMapping_AreImmutable`。 |
| 历史版本读取纯读 | 已满足 | `BusinessDataRuntime.GetAsync` 按记录绑定版本解析已发布定义 + `ResolveExistingAsync` 纯读映射，不编译不写入；Query 读路径不写映射；测试 `HistoryRead_V1ThenV2_IsPureRead_AndPreservesCurrentDefinitionAndMappings`、`ConcurrentV1AndV2Reads_DoNotInterfere`、`QueryReadPath_DoesNotWriteStorageMapping`。 |
| 并发发布正确 | 已满足 | 同版本并发发布仅一个成功、另一个 409；锁序串行化；测试 `ConcurrentPublish_SameVersion_OnlyOneSucceeds`。 |
| 供给失败可恢复 | 已满足 | 编译失败/破坏性映射 422/并发唯一冲突均不残留映射行；失败后可重试成功；导入失败整体回滚并可重试；测试 `BreakingUpgradeProvisioningFailure_LeavesNoResidue_AndRetryOnNextVersionSucceeds`、`CompilerFailureDuringProvisioning_LeavesNoMapping_AndRetrySucceeds`、`ImportPackageAtomicAsync_FailureLeavesNoPartialState_AndRetrySucceeds`。 |
| 不依赖进程内状态作为唯一事实来源 | 已满足 | 无进程内版本/供给缓存；所有解析与幂等基于 PostgreSQL 行与唯一约束；测试 `NewInstance_AfterRestart_ReadsConsistentBoundState`、`TwoInstances_ConcurrentFirstWrite_ProvisionSingleMappingRow`。 |
| 真实 PostgreSQL 测试通过 | 已满足 | 全部新增与回归测试真实连接 PostgreSQL 18 临时库；详见 `TEST-REPORT.md`（构建 0 错误 0 警告；新增/回归共 196 单元 + 31 Definition 集成 + 36 BusinessData 集成 + 12 Query 集成 + 25 Operation 集成全部通过）。 |

## 2. 任务书 5.7 的 12 项测试

全部 12 项已完成并通过真实 PostgreSQL 集成测试，逐项对应见 `TEST-REPORT.md` 第 3 节。

## 3. 任务书 5.3–5.6 子任务

- 5.3 版本绑定模型：`VERSION-BINDING-MODEL.md` 明确 7 个概念及关系；平台侧可追溯绑定已落地并测试。
  模块层 `BusinessModuleDefinition/Version` 当前基线不存在，已说明后续复用契约（部分：上游已满足，模块层待 Phase D）。
- 5.4 发布状态机：`PUBLICATION-STATE-MACHINE.md` 给出当前 Definition 生命周期状态机、转换条件、触发者、
  并发与失败处理，并映射任务书建议状态到当前基线；模块级 provisioning job/租约/代次属 Phase D（部分：
  平台状态机已满足，模块级状态机未实现，原因是 D 已回滚）。
- 5.5 历史版本纯读：已满足（见上）。
- 5.6 供给机制与并发控制：`PROVISIONING-DESIGN.md`、`CONCURRENCY-AND-RECOVERY.md` 明确幂等、版本隔离、
  并发协调、失败恢复、无进程内唯一事实来源；平台级 provisioner/gate 不在基线，已说明后续复用本契约（部分：
  上游供给点与并发恢复已满足，D 层 provisioner 待实现）。

## 4. 未完成 / 限制与风险

1. **Phase D 模块发布层未实现**：`BusinessModule`、`PlatformDefinitionProvisioner`、
   `BusinessModuleProvisioningGate`、模块版本快照与 provisioning job/租约/收据在当前基线不存在（Phase D
   已回滚）。本工作包按批准决策交付上游契约（发布版本精确绑定 + 显式供给点 + 纯读历史解析），
   文档明确后续 D 层供给必须复用，不新建平行体系。
2. **无新增数据库迁移**：复用现有唯一约束与不可变触发器，未新增 011；未修改 001–010。
3. **映射“解释数据”范围**：当前基线数据统一存储于 `business_record.data` JSONB，读取按绑定版本校验
   定义已发布、映射存在与 `mapping_version` 一致，不做字段重投影或历史数据重写。
4. **同实体不同定义版本并发首次供给**：可能因 `mapping_version` 唯一约束冲突返回 409（无残留），
   重试可成功；已在 CONCURRENCY-AND-RECOVERY.md 记录。
5. **既有单元测试调整**：4 个旧测试断言“草稿阻塞运行时 422”已按新语义更新为 404/未发布显式错误，
   并在 TEST-REPORT.md 第 5 节说明；未删除或弱化覆盖。

## 5. 结论

PCR-003 计划范围内子任务 A–D 与 5.7 的 12 项测试均已完成；平台侧版本解析、纯读历史读取、显式幂等供给、
并发发布与失败恢复、绑定追溯均通过真实 PostgreSQL 验证。Phase D 模块级发布/供给层待 D 层按本契约实现。
建议提交主控与独立 QA 复核；本报告不自行宣布整体通过。
