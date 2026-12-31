# REM-003 IMPLEMENTATION-PLAN：BusinessModuleDefinition 定义/版本/发布/绑定体系

状态：`PLAN_SUBMITTED`（Gate R0 只读调查 + 设计计划；未编码）
阻塞项：`BLOCKED: CONTRACT_UNDEFINED`（上游精确绑定/分阶段准备/共用激活/Query·UI·Permission 版本化端口未批准）；`BLOCKED: SECURITY_BOUNDARY_UNCLEAR`（管理逐动作授权，PCR-001 范围）
基线：`remediation/remaining-r0` @ `20270ec`
依据：`docs/phase-d-rebuild/adr/D-ADR-001-module-definition-platform-definition.md`、`D-ADR-002-publication-consistency.md`、`protocol-changes/PCR-002-definition-publication.md`、`docs/remediation/PCR-003/*`、`docs/phase-d-rebuild/risks/D0-OPEN-ISSUES.md`

---

## 1. 设计目标与硬约束

**目标**：建立 `BusinessModuleDefinition`（设计资产）与 `BusinessModuleVersion`（不可变发布快照）的定义、版本、校验、编译、供给、发布、激活、运行时固定版本与历史纯读体系；把模块引用的 Entity/Relationship/ComputedField/Query/Operation/UiDefinition/Permission Definition/Storage Mapping 固定到**精确版本**，形成不可变产物与发布记录，支持失败恢复、多实例并发、回滚=发布新版本。

**硬约束（来自任务书禁止事项与 D-ADR）**：

1. **不新建与 Definition 不一致的平行版本体系**。模块版本是“设计资产聚合版本”，不替代、不重定义平台 `definition.definition_version` 的整数版本/生命周期/不可变触发器；模块快照只保存对平台精确定义版本号与 `storage_mapping.mapping_version` 的引用（`VERSION-BINDING-MODEL.md:31-38`）。
2. 不得修改已发布版本（任何表、任何层）；不得建议历史版本读取触发重新供给。
3. 不得以进程内缓存为唯一事实来源；事实来源必须是 PostgreSQL 行、唯一约束与触发器。
4. 不重做 PCR-003 已有能力（已发布解析、纯读映射、记录绑定、显式供给幂等/并发/不可变触发器）。
5. 运行时不得读取当前草稿替代发布产物；缺精确版本读契约或工件不兼容时显式拒绝，绝不回落到 `latest`。
6. 不访问上游私表；跨域只能通过正式端口/契约参与，上游未批准隔离/激活边界时保持不可发布（`D-ADR-002:9`）。

---

## 2. 领域模型（目标）

### 2.1 对象定义

| 对象 | 语义 | 版本/身份 | 归属 |
|---|---|---|---|
| `BusinessModuleDefinition` | 模块设计资产主身份：租户/应用 + `module_code`；拥有设计期实体/字段/关系、计算定义、视图/交互、对权限/动作/查询/UI 的声明性引用 | 稳定身份 `(application_id, module_code)`，不存内容 | D2 |
| `BusinessModuleVersion` | 某模块的一次完整发布候选/快照；含设计内容与对平台工件精确版本绑定 | `(module_definition_id, module_version)` 唯一，整数递增；`draft` 可编辑，提交后候选不可变，`published` 后整行不可变 | D2 |
| `BusinessModuleReference` | 模块版本 → 平台工件的精确绑定行 | `(module_version_id, target_type, target_code)` 唯一；含 `target_version`、`target_artifact_hash`、`mapping_version`、`artifact_ref` | D2（只存引用，不存第二套定义） |
| `CompiledModuleArtifact` | 确定性编译产物：规范化绑定清单 + 映射要求 + UI/查询/操作绑定清单 + 编译器/Schema/Registry 版本 | 内容寻址 `artifact_hash = sha256:`；不可变、不可删 | D2 |
| `PublicationJob` | 一次发布尝试的持久化编排状态（含 `publication_id`、目标模块版本、状态、租约、代次、尝试、错误诊断） | 主键 `publication_id`；唯一 `(application_id, module_code, target_module_version)`；可重试/接管 | D2 |
| `ProvisioningReceipt` | 准备阶段各上游工件的完成收据（类型、精确版本、哈希、状态、时间） | `(publication_id, artifact_type, artifact_ref)` 唯一；终态不可变 | D2（由上游端口回执写入） |
| `PublicationRecord` | 一次成功激活的不可变记录：`publication_id`、模块版本、产物哈希、绑定清单、前序发布、操作者、激活时间 | 主键/唯一；激活后不可改不可删；撤销靠新记录/指针 | D2 |
| `ModuleActivationPointer` | 每 `(application_id, module_code)` 当前激活发布指针与代次 | 唯一 `(application_id, module_code)`；仅允许受控 `compare-and-swap` 更新 `active_publication_id/generation` | D2 |
| `BusinessModuleVersion.status` | 模块版本生命周期（草稿/候选状态，见 §3） | 取值受 CHECK 限制，触发器保护终态/已发布 | D2 |

### 2.2 平台工件引用类型（`target_type`）

`entity`、`relationship`、`computed_field`、`query`、`operation`、`ui_definition`、`permission_definition`、`storage_mapping`。每行必须保存：

- `target_code`（平台定义编码/操作 ID/页面 ID/策略键）；
- `target_version`（**精确整数版本**；UI 为不可变版本号/内容寻址 ID；Permission 为版本号或快照哈希；Query 为版本号或不可变产物 ID）；
- `target_artifact_hash`（上游已发布版本的 `content_hash`/`mapping_hash`/产物哈希）；
- `mapping_version`（仅 entity 需要，引用 `business.storage_mapping.mapping_version`）；
- 拒绝保存 `latest`、`current_version`、仅模块 Code 或仅内容哈希而无版本号的引用（`VERSION-BINDING-MODEL.md:36-38`）。

**依赖关系**：`BusinessModuleVersion` 只引用**已发布**的平台定义版本（或其受审准备端口生成的不可见版本工件）；引用解析时若上游版本不存在/未发布/哈希不匹配 → 校验或编译失败，显式诊断，不回落。

### 2.3 建议存储（仅设计，不实施；新增迁移 011+，不修改 001–010）

建议 schema `module`：

- `module.definition(id, application_id, module_code, current_draft_version, created_at/by, modified_at/by)`，唯一 `(application_id, module_code)`。
- `module.version(id, module_definition_id, module_version, status, schema_version, content, content_hash, compiled_artifact_id, created_at/by, submitted_at/by, published_at)`，唯一 `(module_definition_id, module_version)`；CHECK 状态集；触发器：`published` 后全行不可改不可删（除受控状态说明见 §3），`deprecated/retired` 不可改不可删。
- `module.version_reference(id, module_version_id, target_type, target_code, target_version, target_artifact_hash, mapping_version, created_at)`，唯一 `(module_version_id, target_type, target_code)`；`module_version` 提交后不可改不可删。
- `module.compiled_artifact(id, artifact_hash UNIQUE, compiler_version, schema_version, registry_version, content JSONB, created_at)`；触发器禁止 UPDATE/DELETE。
- `module.publication_job(id/publication_id, module_definition_id, module_version_id, target_module_version, state, attempt_count, max_attempts, lease_owner, lease_until, generation, expected_draft_revision, expected_previous_publication_id, request_hash, error_code, error_message, diagnostics JSONB, created_at, updated_at, completed_at)`；唯一 `(module_definition_id, target_module_version)` 与 `(publication_id)`；CHECK 状态集。
- `module.provisioning_receipt(id, publication_id, artifact_type, artifact_ref, target_version, artifact_hash, status, detail JSONB, created_at, completed_at)`；唯一 `(publication_id, artifact_type, artifact_ref)`；触发器保护终态。
- `module.publication_record(id/publication_id PK, module_definition_id, module_version_id, module_version, artifact_hash, bindings_snapshot JSONB, previous_publication_id, activated_by, activated_at)`；触发器禁止 UPDATE/DELETE。
- `module.activation_pointer(application_id, module_code, active_publication_id, generation, updated_at, updated_by)`；唯一 `(application_id, module_code)`；触发器仅允许 `active_publication_id/generation` 前进（或仅由激活事务更新，拒绝删除）。
- 所有表对已发布/终态行启用与 `001`/`009` 同风格的 `BEFORE UPDATE OR DELETE` 触发器；已发布内容/哈希/版本/绑定不可改不可删。

> 说明：不把模块表放进 `definition` schema 以避免混淆平台定义版本；跨域引用用普通列 + 应用层校验 + 收据校验（不建跨 schema 外键指向可变表），但可对 `module.version_reference` 的 `(target_type,target_code,target_version)` 做发布时存在性/哈希核对。

---

## 3. 完整发布状态机

### 3.1 状态定义

| 状态 | 含义 | 可见性 | 可变性 |
|---|---|---|---|
| `Draft` | 设计期草稿；可编辑、可校验、可删除草稿 | 仅管理端 | 可编辑（仅草稿） |
| `Validating` | 已受理提交，正在做权限/预期修订/引用/语义校验 | 不可见 | 候选冻结（不可编辑） |
| `Compiling` | 确定性编译绑定清单与产物哈希 | 不可见 | 不可变候选 |
| `Provisioning` | 通过上游端口准备/校验不可见版本化工件，收集收据 | 不可见（旧版继续生效） | job/收据可追加 |
| `Ready` | 全部收据齐备且就绪校验通过，等待激活 | 不可见 | 不可变 |
| `Published` | 激活事务已提交，成为该模块当前激活版本（或指定历史已发布版本） | 运行时可见（按精确版本） | 不可变；撤销/回滚走新版本/新发布 |
| `ValidationFailed` | 校验失败 | 不可见 | 诊断保留；可重试/终止 |
| `CompilationFailed` | 编译失败 | 不可见 | 诊断保留；可重试/终止 |
| `ProvisioningFailed` | 准备/供给失败（含兼容性破坏、上游拒绝、超时） | 不可见 | 诊断保留；可重试或新发布 |
| `PublicationFailed` | 激活失败或提交结果未知后确认未提交 | 不可见 | 诊断保留；可查收据/重试；绝不自动回退旧版或重复激活 |

> 与 D-ADR-002 的 `Pending→Preparing→Ready→Active` 映射：`Pending = 受理后 Draft→Validating`（候选+job 同事务落库）；`Preparing = Compiling + Provisioning`；`Ready = Ready`；`Active = Published`（激活指针指向该发布）。失败统一落 `*Failed`，保留诊断、可重试或终止（`D-ADR-002:5-9`）。

### 3.2 状态转换表（转换条件 / 触发者 / 持久化效果 / 失败路径）

| # | 从 → 到 | 转换条件（守卫） | 触发者 | 持久化效果（事务边界） | 失败/异常 |
|---|---|---|---|---|---|
| T1 | 无 → `Draft` | 模块管理员创建模块或新版本；`module_code` 合法；`module_version = MAX+1`（或新模块 v1） | 管理端 `CreateModule` / `CreateModuleVersion`（操作者来自服务端身份） | 单事务插入 `module.definition`（首次）+ `module.version(status=Draft, content_hash)` | 唯一冲突 409；并发版本创建按模块主行 `FOR UPDATE` 串行 |
| T2 | `Draft` → `Validating` | 提交者具备发布权限；`expected_draft_revision == 当前草稿修订`；`publication_id` 幂等键首次出现或同意图重试；`request_hash` 一致 | 管理端 `SubmitPublication(publication_id, expected_draft_revision)` | **同一事务**：校验草稿未变 → 冻结候选（写 `content_hash`/引用清单）→ 插入 `publication_job(Validating, generation=1)` → 版本状态置 `Validating`；若同 `publication_id` 已存在且 `request_hash` 相同则返回现有 job（幂等），不同则 409 | 预期修订冲突 409；同版本已有未终结 job 409；权限拒绝 403 |
| T3 | `Validating` → `ValidationFailed` | 权限/引用/语义/schema 任一错误级诊断 | 发布编排 worker（持有 job 租约） | job 状态 + `diagnostics` 落库；版本状态 `ValidationFailed`；不改任何上游/公开指针 | 可重试（同 `publication_id` 同 `request_hash` 重新进入 `Validating`，受 `attempt_count/max_attempts` 限制）或终止 |
| T4 | `Validating` → `Compiling` | 校验全部通过；job 租约有效且 `generation` 匹配 | 发布编排 worker | job 状态推进；版本状态 `Compiling`；开始确定性编译 | 过期 worker 写回被 `generation` 条件更新拒绝 |
| T5 | `Compiling` → `CompilationFailed` | 编译失败（绑定解析缺失/未发布/哈希不符/编译器错误） | worker | job 诊断落库；版本 `CompilationFailed`；无产物/无上游写入 | 可重试或终止；修正后需新模块版本或重新提交 |
| T6 | `Compiling` → `Provisioning` | 产物生成成功：`compiled_artifact(artifact_hash)` 插入；绑定清单固化；`bindings_hash` 写入 job | worker（单事务插入不可变产物 + job 状态） | 插入 `module.compiled_artifact`（内容寻址，幂等 `ON CONFLICT DO NOTHING` 后读回）；版本 `Provisioning`；生成待准备收据清单（`status=pending`） | 产物插入失败/唯一冲突重读；若哈希不一致 409 |
| T7 | `Provisioning` → `ProvisioningFailed` | 任一上游准备失败（映射兼容性破坏 422、编译失败 422、上游版本不可用、端口拒绝、超时超限） | worker（调用正式供给端口） | 记录失败收据/诊断；版本 `ProvisioningFailed`；旧激活版本保持生效；已准备但不可见的工件按上游端口规则保留/可复用（不得公开可见） | 可重试（只补缺失收据，复用同 `publication_id`/同产物/同绑定）；永久失败保留诊断；不得通过读取触发恢复 |
| T8 | `Provisioning` → `Ready` | 全部所需收据 `succeeded`；就绪校验通过：每个引用精确版本存在且哈希匹配、实体映射行存在且 `mapping_version` 匹配、UI/Query/Permission/Operation/Workflow 工件就绪、无 pending 收据 | worker（就绪校验事务） | 写齐 `provisioning_receipt` 终态；版本/job `Ready`；`ready_at`；**不改变任何公开可见性/激活指针** | 校验不通过 → `ProvisioningFailed` |
| T9 | `Ready` → `Published` | 激活守卫：`expected_previous_publication_id == 当前指针`；`expected_generation == 当前 generation`；全部收据仍为成功且哈希匹配；所有需共同切换的别名/指针在同一受审事务可更新；权限复核通过 | 管理端 `ActivatePublication(publication_id, expected_previous_publication_id, expected_generation)`（或受审 worker 自动激活，二选一由主控批准） | **短激活事务**：锁定模块主行/指针 → 复核收据 → 更新 `activation_pointer(active_publication_id, generation+1)` → 插入不可变 `publication_record` → 版本/job `Published`；提交即成功 | 任一守卫失败/提交失败 → `PublicationFailed`；不部分切换；提交结果未知→查 job/收据/record，不重新激活旧版 |
| T10 | `Ready`/`ProvisioningFailed`/`CompilationFailed`/`ValidationFailed` → 对应重试状态 | 同 `publication_id`、同 `request_hash`、同候选内容；`attempt_count < max_attempts`；`Ready` 重试仅在就绪校验失败后按新 attempt 重新核验（不改变绑定） | 管理端 `RetryPublication(publication_id)` 或 worker 自动重试（按策略） | 仅更新 job 状态/尝试次数/租约/代次；复用已生成不可变产物与已成功收据，只补缺失项 | 超出 `max_attempts` 转终态失败（`*Failed` 保留）；同标识不同意图 409 |
| T11 | 任意非终态 → 终止（`ValidationFailed`/`CompilationFailed`/`ProvisioningFailed` 作为终态保留，或新增 `Cancelled` 可选） | 管理端取消或不可重试错误 | 管理端/worker | job 置终态，释放租约；版本保留诊断；不改变激活指针 | 已 `Published` 不可取消/回滚；回滚=发布新版本（§7） |

**补充约束**：
- `Published` 是版本状态；**激活指针**决定运行时“当前模块版本”。同一模块可存在多个历史 `Published` 版本，但仅一个 `active_publication_id`（唯一约束 + CAS）。
- 状态迁移全部使用条件更新（`WHERE state = @expected AND generation = @generation`）与行锁；过期 worker（`lease_until < now()` 或 generation 不匹配）不得推进状态或写回结果。
- 重试按同一发布标识复用精确内容及绑定；同标识不同意图（`request_hash` 不同）冲突 409（`D-ADR-002:7`）。
- 准备过程可分批提交收据，但任何阶段不得改变公开可见性（`D-ADR-002:7`）。

### 3.3 状态机图

```mermaid
stateDiagram-v2
  [*] --> Draft: 创建模块/新版本（T1）
  Draft --> Validating: 提交发布（T2，预期草稿修订+publication_id）
  Validating --> ValidationFailed: 校验失败（T3）
  Validating --> Compiling: 校验通过（T4）
  Compiling --> CompilationFailed: 编译失败（T5）
  Compiling --> Provisioning: 产物持久化（T6）
  Provisioning --> ProvisioningFailed: 上游准备/供给失败（T7）
  Provisioning --> Ready: 收据齐备+就绪校验通过（T8）
  Ready --> Published: 激活事务提交（T9）
  Ready --> PublicationFailed: 激活守卫失败/提交失败（T9）
  ValidationFailed --> Validating: 同publication_id重试（T10）
  CompilationFailed --> Compiling: 同publication_id重试（T10）
  ProvisioningFailed --> Provisioning: 同publication_id只补缺失收据（T10）
  PublicationFailed --> Ready: 同publication_id复核后重试激活（T10）
  Draft --> [*]: 删除草稿（仅Draft）
  Published --> [*]: 终态不可变（新版本/新发布替代）
```

### 3.4 激活与成功判定（明确）

- **激活成功判定**：激活事务 `COMMIT` 返回成功且 `publication_record` 与 `activation_pointer.generation` 已持久化；并且按新绑定执行只读就绪探针（精确版本解析 + 映射存在性校验）全部成功。仅“job 写入 Ready”或“上游工件已准备”不等于发布成功。
- **提交结果未知**：按 `publication_id` 重新查询 `publication_job`/`provisioning_receipt`/`publication_record`/`activation_pointer`：若 record 存在且指针指向该 publication → 已成功，返回同一收据；若指针未变且 job 未 `Published` → 按未提交处理并允许重试（同标识幂等）；**绝不重新激活旧版本，绝不重复切换**（`D-ADR-002:9`）。
- **失败恢复**：失败保留诊断，旧激活版本继续生效；不得通过读取触发恢复；准备中断后重读收据只补缺失工件（`D-ADR-002:7`）。

---

## 4. 不可变产物模型

### 4.1 产物组成与哈希

`CompiledModuleArtifact.content`（规范化 JSON，键排序）包含：

```json
{
  "module_code": "...",
  "module_version": 1,
  "compiler_version": "...",
  "schema_version": "...",
  "registry_version": "...",
  "bindings": [
    {"target_type":"entity","target_code":"order","target_version":2,"target_artifact_hash":"sha256:...","mapping_version":3},
    {"target_type":"relationship","target_code":"order_items","target_version":1,"target_artifact_hash":"sha256:..."},
    {"target_type":"operation","target_code":"create_order","target_version":1,"target_artifact_hash":"sha256:..."},
    {"target_type":"query","target_code":"order_list","target_version":1,"target_artifact_hash":"sha256:..."},
    {"target_type":"ui_definition","target_code":"order_page","target_version":4,"target_artifact_hash":"sha256:..."},
    {"target_type":"permission_definition","target_code":"order_default","target_version":1,"target_artifact_hash":"sha256:..."},
    {"target_type":"computed_field","target_code":"order_total","target_version":1,"target_artifact_hash":"sha256:..."}
  ],
  "design_snapshot_hash": "sha256:..."
}
```

- `artifact_hash = "sha256:" + SHA256(canonical(content))`；`bindings` 按 `(target_type,target_code)` 升序，确保确定性。
- 哈希输入**必须包含**：每个平台工件的精确版本号 + 上游 `content_hash`/`mapping_hash`、`mapping_version`、编译器/Schema/Registry 版本、设计快照哈希。不得只用模块 Code 或单个 `content_hash` 推断版本（`VERSION-BINDING-MODEL.md:36-38`）。
- 相同 `artifact_hash` 可跨发布复用（内容寻址幂等）；不同输入必须产生不同哈希。

### 4.2 不可变性保护

| 对象 | 保护 |
|---|---|
| `module.version`（`Published` 及候选冻结后） | DB 触发器拒绝 UPDATE/DELETE（除受控状态转换在提交前）；已发布行仅允许新增指向它的 publication record，不改行 |
| `module.version_reference` | 提交后（进入 `Validating`）不可 INSERT/UPDATE/DELETE |
| `module.compiled_artifact` | 触发器拒绝 UPDATE/DELETE |
| `module.provisioning_receipt` | 终态后拒绝修改/删除；仅允许 `pending→succeeded/failed` |
| `module.publication_record` | 触发器拒绝 UPDATE/DELETE（撤销/回滚用新记录/新版本） |
| `module.activation_pointer` | 仅允许激活事务 CAS 更新 `active_publication_id/generation`；拒绝 DELETE |
| 平台侧已发布工件 | 复用现有 `001/003/006/009` 触发器；新增 Query/UI/Permission 版本表须同样保护（上游协议） |

---

## 5. 发布一致性

### 5.1 模块版本 ↔ 平台工件精确绑定

- 提交/编译时把每个引用解析为**精确版本**并写入 `module.version_reference`；引用必须满足：
  - 平台定义版本存在且状态为 `published`（`GetPublishedAsync` 语义，`PostgresDefinitionRepository.cs:139-170`）；不接受 `current_version` 草稿（`GetAsync(version:null)` 为管理语义，`VERSION-BINDING-MODEL.md:50-58`）。
  - 上游 `content_hash` 与编译时读取一致；不一致 → `CompilationFailed`。
  - 实体引用必须包含对应 `storage_mapping` 的 `mapping_version`，且 `(application_id, entity_id, definition_version)` 唯一映射存在（`003:32-33`）。
- **禁止**在模块快照保存 `latest`/`current_version`/仅 Code；禁止运行时按模块 Code 重新解析最新。

### 5.2 发布记录与收据

- `PublicationRecord` 保存：`publication_id`、`module_code`、`module_version`、`artifact_hash`、`bindings_snapshot`（或引用 `compiled_artifact_id`）、`previous_publication_id`、`activated_by`、`activated_at`。激活事务写入后不可变。
- 每次发布尝试（含失败/重试）在 `publication_job` 保留尝试次数与诊断；成功激活生成一条 `publication_record`；重复激活同 `publication_id` 返回既有记录（幂等），不重复写。
- 发布收据查询协议：按 `publication_id` 返回状态、阶段、产物哈希、绑定清单、收据列表、诊断、是否已激活。

### 5.3 缓存失效策略

- **基线事实来源**：PostgreSQL（与 PCR-003 一致，无进程内版本/供给缓存；`CONCURRENCY-AND-RECOVERY.md:3-9`）。
- 若未来引入派生缓存：键必须包含 `(application_id, module_code, module_version, publication_id, artifact_hash)` 或映射主键；缓存值必须可由 DB 重建；每次解析可先读 `activation_pointer`/`publication_record` 的版本/代次做校验（或订阅失效），但**不得以缓存作为发布/激活/供给状态判据**。
- 激活提交后，新读请求因指针 `generation` 变化/缓存键含 `publication_id` 自然失效；多实例无需广播即可保证最终读到新指针（允许一次读竞争，但不得读取未提交或草稿）。禁止在进程内维护“当前激活版本”并作为唯一真相。

### 5.4 多实例/并发一致性

- **并发发布**：唯一约束 `(application_id, module_code, target_module_version)` 保证同模块同目标版本仅一个 job；同 `publication_id` 幂等；同标识不同 `request_hash` 409；不同模块/不同版本可并行，不互相阻塞。
- **worker 租约与代次**：`publication_job` 使用 `lease_owner/lease_until/generation`；领取租约用条件更新（`WHERE state=@expected AND (lease_until IS NULL OR lease_until < now())` 并 `generation=generation+1`）；每次状态推进校验 `lease_owner + generation`，过期 worker 写回影响 0 行并放弃。
- **激活互斥**：激活事务锁定 `module.activation_pointer`（`FOR UPDATE`）与 `module.version` 行；比较 `expected_previous_publication_id` 与 `expected_generation`；不匹配 409；同一模块任意时刻仅一个激活指针值，观察者只能看到完整旧版或完整新版。
- **跨工件可见性**：若上游不能提供不可见准备工件与可靠激活边界，模块发布保持 `BLOCKED: CONTRACT_UNDEFINED`（`D-ADR-002:9`），不得用后台最终一致冒充原子对外可见。
- **锁序**：统一为 `module.definition` → `module.version` → `publication_job` → `activation_pointer` → `publication_record`；上游激活端口按其公布锁序参与同一短事务。

### 5.5 失败恢复矩阵

| 失败点 | 持久化状态 | 恢复动作 | 禁止 |
|---|---|---|---|
| 校验失败 | `ValidationFailed` + 诊断 | 同 `publication_id` 重试或新建版本 | 自动发布/修改已提交候选 |
| 编译失败 | `CompilationFailed`，无产物/无上游写入 | 修正设计→新版本；或同标识重试（若为瞬态错误） | 写半成品产物/把草稿当产物 |
| 供给失败 | `ProvisioningFailed`，保留成功收据/诊断；旧版生效 | 同标识只补缺失收据；兼容性问题发布新版本 | 读取路径补供给；删除已成功不可变收据 |
| 准备后 worker 崩溃 | job 租约过期，状态停在 `Provisioning`/`Ready` | 新 worker 接管租约+代次，重读收据补缺失 | 过期 worker 覆盖；把租约过期当作失败回滚 |
| 激活失败 | `PublicationFailed`，指针未变，旧版生效 | 查收据后同标识重试激活；或终止 | 部分切换/顺序切换暴露中间态 |
| 激活提交结果未知 | 不确定 | 按 `publication_id` 查 record/指针：已提交则返回成功；未提交则重试 | 重新激活旧版；重复激活造成两个版本并存 |
| 重复请求 | 同标识幂等返回既有 job/record | — | 重复创建版本/重复供给/重复写发布记录 |

---

## 6. 运行时解析与固定版本模型

### 6.1 新增运行时端口（设计）

- `IBusinessModuleRuntimeResolver`：
  - `ResolvePublishedModuleAsync(applicationCode, moduleCode, int? moduleVersion = null)`：
    - `moduleVersion == null` → 按 `activation_pointer` 取当前激活的 `publication_record` → 对应 `module.version`（`Published`）；
    - 指定 `moduleVersion` → 精确 `(module_code, module_version)` 且 `Published`；不存在/未发布 → 404/422 显式错误（不回落 `latest`，不读草稿）。
  - `ResolveModuleVersionAsync(applicationCode, moduleCode, moduleVersion)`：精确只读；仅允许 `Published` 历史版本。
  - 返回不可变快照：`artifact_hash` + 精确绑定清单（含每个工件的 `target_version`/`content_hash`/`mapping_version`）+ `publication_id`。
- 读取该快照后，下游必须按绑定中的精确版本调用各域端口（`IDefinitionRepository.GetPublishedAsync`、Operation/BEP/Workflow 的精确版本读、UI/Query/Permission 的精确版本读），不得再调用“最新已发布”解析。

### 6.2 与 PCR-003 记录绑定的关系

- **保留并复用** `business_record.definition_version/mapping_version` 精确绑定（`002:17-18`；`BusinessDataRuntime.GetAsync` `:152-174`）。模块发布**不修改**已有记录的绑定列。
- 模块版本用于：
  1. 固定模块入口工件（UI 页面版本、Query 版本、Operation/Workflow/BEP 版本、Permission 版本、ComputedField 版本）；
  2. 提供该模块默认的实体/关系/映射精确版本解析上下文；
  3. 若需要记录级模块归属，可在新增列中记录创建时的 `module_code/module_version/publication_id`（只增不改；历史记录缺省按自身 `definition_version/mapping_version` 解释，绝不回退）。
- **禁止**：运行时读取当前草稿替代发布产物；禁止读路径调用 `ResolveOrCompileAsync`；禁止在读取历史模块版本时补供给。

### 6.3 错误语义（建议）

| 场景 | 错误 |
|---|---|
| 模块无激活发布 | 404 `MODULE_NOT_PUBLISHED` |
| 指定模块版本不存在 | 404 `MODULE_VERSION_NOT_FOUND` |
| 指定模块版本非 `Published` | 422 `MODULE_VERSION_NOT_PUBLISHED` |
| 快照引用平台版本缺失/未发布 | 422 `MODULE_BINDING_UNRESOLVABLE`（附精确 target 信息） |
| 映射未供给（历史读） | 404 `STORAGE_MAPPING_NOT_FOUND`（复用 PCR-003） |
| 映射哈希/版本不一致 | 422 `MODULE_ARTIFACT_HASH_MISMATCH` / `STORAGE_MAPPING_VERSION_MISMATCH` |
| 同发布标识不同意图 | 409 `PUBLICATION_ID_CONFLICT` |
| 激活期望指针/代次不符 | 409 `ACTIVATION_CONFLICT` |
| 并发发布同模块同版本 | 409 `MODULE_VERSION_CONFLICT` |

---

## 7. 历史版本纯读语义与回滚

### 7.1 历史版本纯读

- 读取历史模块版本 `vN` 必须：只读该版本不可变 `module.version` + `version_reference` + `compiled_artifact` + 对应 `publication_record`（若已激活过）；按绑定精确版本读取平台工件；仅执行 SELECT。
- 禁止：写 `business.storage_mapping`、写 `definition.*`、修改 `activation_pointer`、修改任何 `current_version`、把历史版本“升级”到最新、触发 provisioning/恢复 job。
- 缺少精确版本读契约或工件缺失/不兼容 → 显式拒绝（`MODULE_BINDING_UNRESOLVABLE` / `STORAGE_MAPPING_NOT_FOUND` / `MODULE_ARTIFACT_HASH_MISMATCH`），**绝不回落到 `latest` 或补供给**（`D-ADR-001:9`）。
- 历史业务查询若获准：使用绑定的定义/映射、当前主体授权、当前符合契约的数据；不宣称历史行快照；历史版本不接受写命令（`D-ADR-001:9`）。
- 现有纯读保证可复用：`BusinessDataRuntime.GetAsync`（`:128-177`）、`ResolveExistingAsync`（`StorageMappingResolver.cs:30-39`）、Query 读路径（`QueryReadPathPurityTests.cs:17-18`）。

### 7.2 回滚 = 发布新版本

- 回滚不得修改/删除已发布模块版本，不得改 `activation_pointer` 指向旧版本而绕过发布（激活指针只由新发布激活事务更新；如主控批准“切回旧发布”也必须是新发布记录，见下）。
- 推荐语义：创建**新的模块版本** `vN+1`，其设计内容与绑定清单等同于目标旧版本（引用旧版本相同的精确平台工件版本/映射版本）；走完整 `Validating→Compiling→Provisioning→Ready→Published`；编译产物哈希因 `module_version` 不同而不同，但上游工件按精确键复用（不重新编译/不重复供给已有映射；若需新供给走显式端口）；激活 `vN+1` 成为当前指针。旧版本 `vN` 保留为历史 `Published`，可纯读。
- 任何“撤销/下线”通过新发布/新状态记录表达（如新增版本标记停用），不得 UPDATE 已发布行（`D-ADR-001:7`；`D-ADR-002:13`）。

---

## 8. 实施步骤（仅计划，不编码）

| 阶段 | 内容 | 前置/阻塞 | 交付/退出条件 |
|---|---|---|---|
| P0 协议批准 | 提交本目录 `PROTOCOL-CHANGE-REQUEST.md`；主控批准上游精确版本端口、供给端口、激活端口、Query/UI/Permission 版本化、管理授权 | 当前 `BLOCKED: CONTRACT_UNDEFINED` / `SECURITY_BOUNDARY_UNCLEAR` | 协议签字；明确首个可发布范围 |
| P1 契约与迁移设计 | 冻结模块 Schema、表/触发器/唯一约束/锁序、状态机事件、收据/错误码、端口接口；评审迁移 011+ 与回滚方案 | P0 | 契约冻结（Gate D1） |
| P2 平台上游端口补齐 | Definition/Operation/BEP/Workflow/UI/Query/Permission/StorageMapping 提供精确版本读、发布期校验、幂等准备、不可见暂存、受审激活参与 | P0/P1 | 各域真实 PG 测试通过；不新建平行定义体系 |
| P3 D2 模块定义与版本 | 模块 CRUD、草稿修订、版本快照、引用绑定、编译产物、状态机、job/租约/代次/收据/发布记录/激活指针、管理端点与逐动作授权 | P1/P2 | 模块草稿→发布全链路真实 PG 测试 |
| P4 运行时固定版本 | `IBusinessModuleRuntimeResolver`；各运行时按模块绑定精确版本调用；历史纯读；缓存契约 | P3 | v1 发布→v2 发布→读 v1→读 v2 真实 PG 验收 |
| P5 并发/恢复/回滚 | 两实例并发发布、同标识重复/冲突、准备崩溃接管、激活故障/提交未知、过期 worker、回滚=新版本 | P3/P4 | D-ADR-001/002 验收场景全通过 |
| P6 UI/Query/Permission/ComputedField 接入 | D5 适配器复用 C 层唯一编译/渲染管线；Query 定义/权限版本化接入；计算字段依赖图与权限传播 | P2 | 对应 PCR 批准后实施 |

**风险提示（给主控）**：若在 P2 之前由 D2 自建 Query/UI/Permission 版本存储或自建与 `definition.definition_version` 并行的定义表，将违反 D-ADR-001 与 PCR-002，必须停止并改为申请上游端口。

---

## 9. 7.7 验收清单（建议；全部真实 PostgreSQL，禁止 Mock DB）

| # | 验收项 | 断言要点 | 关联缺口 |
|---|---|---|---|
| A1 | 模块定义/版本存储 | 创建模块、创建 v1/v2 草稿、唯一约束、`current_draft_version` 与版本行一致；草稿可编辑、提交后冻结 | GAP-01 |
| A2 | 发布状态机正常路径 | `Draft→Validating→Compiling→Provisioning→Ready→Published` 逐状态持久化；每步状态/时间/操作者/诊断可查 | GAP-07 |
| A3 | 校验/编译/供给/激活失败路径 | 分别触发 `ValidationFailed`/`CompilationFailed`/`ProvisioningFailed`/`PublicationFailed`；旧激活版本继续生效；无半成品可见 | GAP-07/09/11 |
| A4 | 同标识幂等与冲突 | 同 `publication_id` 同 `request_hash` 重复提交返回同一 job/收据；同标识不同内容 409；不产生重复版本/重复激活 | GAP-14 |
| A5 | 同模块同目标版本并发发布 | 两实例同时提交，仅一个 job 成功；另一 409/幂等；无重复版本行 | GAP-07 |
| A6 | 精确版本绑定 | 模块快照逐项保存 entity/relationship/computed_field/query/operation/ui/permission 精确版本与 `mapping_version`；拒绝 `latest`/草稿；哈希可复算 | GAP-02/03/04/05/06 |
| A7 | 不可变产物 | 已发布模块版本、引用行、编译产物、收据、发布记录无法 UPDATE/DELETE（含原始 SQL）；撤销/回滚不改旧行 | GAP-08 |
| A8 | 原子激活与可见性 | 激活事务同时校验全部收据、CAS 指针、写发布记录；观察者只见完整旧版或完整新版；准备阶段不可见 | GAP-09 |
| A9 | 激活失败/提交未知恢复 | 激活中故障不部分切换；提交响应丢失后按 `publication_id` 查询得到真实结果；不重复激活旧版 | GAP-09/14 |
| A10 | 准备后崩溃与租约接管 | worker 在 Provisioning/Ready 崩溃，租约过期后新实例接管只补缺失收据；过期 worker 写回被 generation 拒绝 | GAP-07 |
| A11 | 供给失败与重试 | 破坏性映射 422/编译失败不残留映射行；同标识重试只补缺失；兼容后续版本可成功；读取不触发供给 | GAP-11 |
| A12 | 运行时固定版本 | 模块 v1 发布后，上游发布新版本不改变模块 v1 解析结果；运行时按模块绑定精确版本解析；缺省模块解析走激活指针而非最高版本 | GAP-15 |
| A13 | 历史版本纯读 | v1 发布→v2 发布→读 v1→读 v2：v1 读取不写任何表、不改当前定义/映射/指针/发布记录；映射缺失显式错误不补写 | GAP-15 |
| A14 | 回滚=发布新版本 | 以 v1 绑定创建 v3 并发布激活；v1 行与历史仍不可变、仍可纯读；无 UPDATE 旧发布/旧指针回退 | GAP-12 |
| A15 | 多实例/重启一致性 | 两个独立运行时实例/新实例重启后读取一致绑定状态；事实来源全在 PG；无进程内缓存判据 | GAP-16 |
| A16 | 缓存失效（若引入） | 激活后新请求读到新发布；缓存键含 `publication_id/generation`；清除缓存仍可正确解析 | GAP-16 |
| A17 | 权限与审计 | 发布/激活/读草稿/读历史逐动作授权；非授权 401/403；操作者来自服务端身份并写入 job/record | GAP-18 |
| A18 | 平台回归不破坏 | PCR-003 12 项、Definition 生命周期/不可变/导入原子、Operation/BEP/Workflow 不可变、UI API、Query 纯读测试全部通过 | 全局 |

---

## 10. 明确不做的事（边界）

- 不修改 `database/migrations/001`–`010`；不修改已发布行语义；不弱化任何现有触发器/唯一约束。
- 不把模块版本号与平台定义版本号合并为同一整数；不用模块 Code/内容哈希替代精确版本号（`VERSION-BINDING-MODEL.md:36-38`）。
- 不在读取路径触发供给/恢复；不以内存缓存作为发布/供给状态唯一事实来源。
- 不重做 PCR-003 已交付能力；不在 D 层私建 Query/UI/Permission 平行定义存储（需上游协议批准）。
- 本文件为设计计划，不包含任何代码/迁移/测试改动。
