# REM-003 DEPENDENCY-MAP：依赖与接口面

状态：`PLAN_SUBMITTED`（Gate R0）
基线：`remediation/remaining-r0` @ `20270ec`

---

## 1. 复用 PCR-003 已有能力（不得重做）

| 能力 | 现有入口/证据 | REM-003 复用方式 | 不得做的事 |
|---|---|---|---|
| 已发布版本精确解析 | `IDefinitionRepository.GetLatestPublishedAsync` / `GetPublishedAsync` / `ListLatestPublishedAsync`（`DefinitionAbstractions.cs:61-88`；`PostgresDefinitionRepository.cs:108-197`） | 模块编译/发布/运行时按精确版本读取平台定义；历史纯读复用 | 不新增“模块侧最新已发布”回落逻辑；不改管理语义 `GetAsync(version:null)` |
| 纯读历史映射 | `IStorageMappingResolver.ResolveExistingAsync`（`BusinessDataAbstractions.cs:146-158`；`StorageMappingResolver.cs:30-39`） | 运行时/历史模块版本读取映射仅用纯读 | 不在读路径调用 `ResolveOrCompileAsync` |
| 记录版本绑定 | `business_record.definition_version/mapping_version`（`002:17-18`；`BusinessDataRuntime.cs:152-174`） | 保持现有记录绑定；模块版本不覆盖/不重写 | 不迁移/回退已有记录绑定；不按模块版本改写历史记录 |
| 显式幂等供给 | `StorageMappingResolver.ResolveOrCompileAsync`（`:41-119`）；唯一约束 `uq_storage_mapping_entity_def_ver`、`uq_storage_mapping_entity_mapping_ver`（`003:29-33`） | 模块发布 Provisioning 阶段通过正式端口按精确定义版本幂等准备/复用映射 | 不把“首次写请求”当唯一供给时机；不重复造映射表/编译逻辑 |
| 不可变触发器 | `001:75-127`（definition）、`003:54-94`（mapping）、`006:47-96`（operation）、`009:9-109`（BEP/Workflow） | 模块新表沿用同风格触发器；发布前核对上游已发布工件哈希 | 不修改/削弱现有触发器 |
| 并发发布串行化 | `PostgresDefinitionRepository.UpdateStatusAsync` 主行→版本行 `FOR UPDATE`（`:487-572`）；`CreateVersionAsync` 锁主行+`expectedBaseVersion`（`:346-406`） | 模块 job 唯一约束/租约/代次 + 激活指针 CAS 复用同思路 | 不用进程内锁作为正确性保证 |
| 错误语义 | `ENTITY_DEFINITION_NOT_FOUND/NOT_PUBLISHED`、`STORAGE_MAPPING_NOT_FOUND/VERSION_MISMATCH`、`DEFINITION_VERSION_IMMUTABLE`（`PCR-003/HISTORY-READ-SEMANTICS.md:60-70`） | 模块错误码映射/复用，不静默回退 | 不把缺工件当 200/空结果 |

---

## 2. 上游依赖（按域）

| 上游 | 现状能力 | REM-003 需要的正式能力/端口 | 当前状态/阻塞 |
|---|---|---|---|
| **Definition** | `definition.definition_version` 生命周期/不可变；只读已发布方法；`ImportPackageAtomicAsync` 仅 v1 草稿（`PostgresDefinitionRepository.cs:624-701`） | ① 精确定义版本只读（已有）；② 新定义类型（ComputedField 等）或明确替代绑定；③ 发布用例事务化/预期修订（GAP-10）；④ 不可见版本暂存与受审激活端口；⑤ 发布前校验一致性 | 部分具备；③④⑤ `BLOCKED: CONTRACT_UNDEFINED`（PCR-002） |
| **Operation** | 版本/不可变/发布；`GetPublishedAsync(version?)`；发布不重校验（`PostgresOperationDefinitionRepository.cs:346-470`） | ① 精确版本只读（已有）；② 发布前重校验/统一校验端口（GAP-13）；③ 不可见准备/受审激活；④ 发布幂等收据（GAP-14） | ①②部分；③④未批准 |
| **BEP / Workflow** | 版本/不可变；BEP 发布时图校验；Workflow 发布只查 draft；运行时实例锁定版本 | ① 精确版本只读（已有）；② Workflow 发布重校验（GAP-13）；③ 不可见准备/受审激活；④ 发布幂等收据 | 同上 |
| **Query / BQM** | 无定义存储/版本/发布；请求即席编译；`ValidatedQueryPlan.EntityDefinitionVersion` 仅内存（`QueryAbstractions.cs:36-56`） | ① QueryDefinition 版本/发布/不可变存储，或模块快照内嵌不可变查询产物并绑定实体精确版本；② 精确版本读；③ 发布前校验（实体版本/字段/权限） | `BLOCKED: CONTRACT_UNDEFINED`（PCR-004 仅定稿契约，无实现） |
| **UiDefinition / C 层** | `ui.ui_definition` 单行覆盖、无版本/发布/不可变、预览 Mock（`007:9-31`；`UiDefinitionStore.cs:88-233`） | ① 不可变版本化 UI 定义（版本号/内容寻址哈希）与发布状态；② 精确版本读；③ 服务端校验 command 引用对已发布 Operation/Entity 存在；④ 模块快照绑定精确 UI 版本；⑤ 预览复用 C 层权威编译管线 | `BLOCKED: CONTRACT_UNDEFINED`（PCR-004 映射契约已定稿） |
| **Storage Mapping** | 写路径首次供给；读纯读；不可变；`mapping_version` per-entity 递增 | ① `EnsureProvisionedAsync(application, entity, definitionVersion, actor/context)` 显式幂等准备/校验端口（发布期调用，不依赖业务写流量）；② 按精确键查询/复用；③ 准备可见性隔离（未激活不可见） | 未批准（GAP-11；`D-ADR-002:9`） |
| **Authorization / A3** | `auth.access_policy` 单行 upsert，无版本/发布/不可变（`004:53-74`） | ① Permission Definition 版本化/发布/不可变（或发布快照哈希）；② 管理面逐动作授权（模块创建/编辑/校验/发布/激活/读草稿/读历史）；③ 历史查询按当前主体授权 | `BLOCKED: SECURITY_BOUNDARY_UNCLEAR`（PCR-001 范围）+ `CONTRACT_UNDEFINED` |

---

## 3. 依赖方向图

```mermaid
flowchart TB
  subgraph D1["D1 契约（待批准/冻结）"]
    MC["ModuleDefinition / ModuleVersion 契约\n引用类型/状态机/收据/错误码"]
    PORTS["上游端口契约\nExactVersionRead / Prepare / Activate /\nValidation / ProvisioningReceipt"]
  end

  subgraph UP["上游平台（已有 + 待补端口）"]
    DEF["Definition\n(definition.definition_version)"]
    OP["Operation / BEP"]
    WF["Workflow"]
    BQM["Query / BQM"]
    UI["UiDefinition / C 层"]
    A3["Authorization / Permission"]
    BD["BusinessData\nStorage Mapping / Runtime"]
  end

  subgraph D2["D2 Definition Engine（REM-003 范围）"]
    MOD["BusinessModuleDefinition / Version\nPublicationJob / Receipt /\nCompiledArtifact / PublicationRecord /\nActivationPointer"]
    ORCH["Publication Orchestrator\n(Validating→Compiling→Provisioning→Ready→Published)"]
  end

  subgraph D3["D3 运行时"]
    RES["ModuleRuntimeResolver\n(精确版本/激活指针/历史纯读)"]
    RT["Runtime 调用面\nBDM/BQM/Operation/Workflow/UI"]
  end

  D1 --> D2
  D1 --> D3
  DEF --> PORTS
  OP --> PORTS
  WF --> PORTS
  BQM --> PORTS
  UI --> PORTS
  A3 --> PORTS
  BD --> PORTS
  PORTS --> ORCH
  MOD --> ORCH
  ORCH --> MOD
  MOD --> RES
  RES --> RT
  RT --> DEF
  RT --> OP
  RT --> WF
  RT --> BQM
  RT --> UI
  RT --> A3
  RT --> BD
```

约束：
- D2 只通过 `PORTS` 访问上游；**禁止** D2 直接读写 `definition.*`、`operation.*`、`workflow.*`、`ui.*`、`auth.*`、`business.*` 私表（`D-ADR-002:9`；`D0-ENGINEERING-BOUNDARIES.md`）。
- D3 不引用 D2 实现程序集；只通过 D1 发布快照公开端口取工件（`D0-DEPENDENCY-MATRIX.md:70-73`）。
- 现有 `Platform.Api` 仅做组合/鉴权/转发；不承载发布逻辑。

---

## 4. 对其他 REM 工作包的接口面

> 说明：本轮仅调查 REM-003；以下按能力面定义接口，供主控与相邻 REM 工作包对齐。若其他工作包编号/命名不同，以主控任务书为准。

| 工作包/能力 | 应向 REM-003 提供 | 应从 REM-003 消费 | 兼容/冲突约束 |
|---|---|---|---|
| **模块设计资产/编辑器**（REM 模块定义源） | `ModuleDefinitionDocument`（设计期实体/字段/关系/视图/交互/权限与动作声明、`schema_version`）；草稿修订号 | 校验诊断；草稿/版本状态；发布结果/收据 | 不在设计资产中保存平台定义副本作为运行时真相；不自行分配平台版本号 |
| **编译器**（REM 编译） | 确定性 `Compile(moduleVersionCandidate) → CompiledModuleArtifact`（含绑定清单、产物哈希、编译器/Schema/Registry 版本）；不读最新、只读精确版本输入 | 冻结候选与精确绑定清单；编译失败诊断回写 | 相同输入必须同哈希；不得在编译中写上游表/触发供给 |
| **发布编排/供给**（REM 发布） | —（本工作包即发布体系） | 向各上游端口发起幂等准备、收集收据、就绪校验、激活 | 不把读取当恢复；不把后台最终一致当原子可见 |
| **运行时**（REM 运行时） | 当前主体/授权上下文；调用记录绑定 | `IBusinessModuleRuntimeResolver` 精确快照；历史纯读语义；错误码 | 禁止运行时按模块 Code 取最新或读草稿；禁止读路径供给 |
| **UI 适配**（REM UI/C） | 不可变 UiDefinition 版本 + 精确版本读 + 服务端引用校验 | 模块快照中的精确 UI 版本/哈希；复用 C 层唯一编译/渲染管线 | 不建第二套渲染器；不引用可变当前行 |
| **Query 定义**（REM 查询） | 版本化查询定义或不可变查询产物 + 实体精确版本绑定 + 字段权限校验 | 模块快照精确查询版本；运行时按绑定执行 | 查询定义不得依赖“最新实体”解析 |
| **权限/审计**（REM 权限） | Permission Definition 版本化/快照；逐动作管理授权；操作者身份 | 发布/激活审计记录、权限快照哈希 | 不以 `entity_code` 当前策略替代版本绑定；历史读取按当前主体授权 |
| **测试/验收**（REM QA） | 真实 PG 测试基础设施（临时库+迁移 001..010+未来 011+） | 7.7 验收清单场景与错误码 | 禁止 Mock DB 冒充；禁止仅内存测试宣称发布正确 |

---

## 5. 依赖风险与冲突提示

1. **最大冲突风险**：若 D2 为“尽快可发布”而新建一套模块自己的 Entity/Field/Version 表（或把模块版本号塞进 `definition.definition_version` 复用同一版本轴），将与 `D-ADR-001`（模块是设计资产、编译为 BDM 定义包及映射要求）与 `PCR-002` 冲突，且破坏 PCR-003 精确绑定。必须坚持：**模块版本只引用平台精确定义版本，不复制/不并行定义版本**。
2. **上游阻塞**：`D0-OPEN-ISSUES.md:8` 的 `BLOCKED: CONTRACT_UNDEFINED`（PCR-002）直接阻塞模块发布 P2/P3；`D0-OPEN-ISSUES.md:7`（PCR-001）阻塞管理授权。解除条件：上游批准端口/策略并有真实 PG 证据。
3. **Query/UI/Permission 缺口**：这三类当前没有“精确版本 + 发布 + 不可变”契约；若主控不允许新增平台定义类型，则模块快照必须内嵌不可变产物哈希并绑定上游已发布版本，且运行时仍须通过上游正式端口读取——不得由 D2 私表伪造。
4. **平台发布入口不幂等/校验非事务**（GAP-10/14）：模块发布若直接复用现有 HTTP 发布入口会继承 409 重试歧义与校验竞态；必须通过正式发布端口或补齐上游语义后再接入。
5. **UI 预览 Mock 与 C 层权威管线不一致**（GAP-05）：模块发布不得以 `UiDefinitionStore.CompilePreview` 的 `Mock` 结果作为编译产物；必须接入 C 层唯一编译链（`docs/remediation/PCR-004/RENDERING-PIPELINE.md`）。
