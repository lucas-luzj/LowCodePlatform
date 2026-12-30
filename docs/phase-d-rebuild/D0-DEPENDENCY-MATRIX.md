# D0：依赖矩阵

类型：`C = Contracts`，`D = Domain`，`A = Application`，`I = Infrastructure`；`Plat` 指 `Platform`。箭头从**消费者**指向依赖。依据 `LowCodePlatform.sln` 和各 `.csproj` 的 `ProjectReference`、前端 `package.json`/实际 import，不以 README 示意图为准。

## 现状：后端直接工程引用

| 模块及职责 | 各工程直接引用（同模块以短名表示） | 公开面与测试工程（均在 `tests/`） |
|---|---|---|
| Platform：公共基础设施及组合根 | `Plat.D → 无`；`Plat.A → Plat.D`；`Plat.I → Plat.A`；`Platform.Api → Plat.A, Plat.I`，及下列六个模块的 `C/A/I`（不直接引用各 `D`） | `Platform.Api/Endpoints`、OpenAPI、`Plat.I/Ui` 的 C 侧 UI 存储/校验；宿主接线由各 API 集成工程覆盖，UI 为 `Ui.IntegrationTests` |
| Definition：定义、语义校验、版本库 | `C → 无`；`D → Plat.D, C`；`A → Plat.A, C, D`；`I → Plat.I, C, D, A` | `DefinitionDocument`、`DefinitionAbstractions.cs`、Definition/包导入 HTTP；`Definition.ContractTests`、`.UnitTests`、`.IntegrationTests` |
| BusinessData：存储映射及记录/关系 | `C → Definition.C`；`D → Plat.D, Definition.C/D, C`；`A → Plat.A, Definition.C/D/A, C/D`；`I → Plat.I, Definition.C/A, C/D/A` | `IBusinessDataRuntime`、`IRecordIdentityResolver`、Storage Mapping 契约；`BusinessData.UnitTests`、`.IntegrationTests` |
| Authorization：主体、PDP、记录/字段策略 | `C → Definition.C`；`D → Plat.D, C`；`A → Plat.A, C/D`；`I → Plat.I, C/D/A` | `PrincipalContext`、`IPrincipalDirectory`、`IAuthorizationPdp`、`IRecordAuthorizationEvaluator`；`Authorization.UnitTests`，真实持久化用例在 `Query.IntegrationTests/Authorization` |
| Query：BQM 验证、授权计划、执行 | `C → Definition.C, Authorization.C`；`D → Plat.D, Definition.C, BusinessData.C, Authorization.C, C`；`A → Plat.A, Definition.C/D/A, BusinessData.C/A, Authorization.C/A, C/D`；`I → Plat.I, Definition.C, BusinessData.C, Authorization.C, C/D/A` | `QueryRequest`、`IQueryRuntime`、BQM HTTP；`Query.UnitTests`、`.IntegrationTests` |
| Operation：命令、规则、BEP、审计、Outbox | `C → 无`；`D → C`；`A → Plat.A, Definition.C/D, BusinessData.C/A, Authorization.C/A, C/D`；`I → Plat.I, BusinessData.C, Authorization.C, C/D/A` | `IOperationRuntime`、`IBepRuntime`、Operation/BEP HTTP；`Operation.UnitTests`、`.IntegrationTests` |
| Workflow：流程与任务运行时 | `C → Authorization.C`；`D → C, Operation.D`；`A → Plat.A, Authorization.C/A, Operation.C/A, C/D`；`I → Plat.I, C/D/A` | `IWorkflowRuntime`、Workflow HTTP/事件网关；`Workflow.UnitTests`、`.IntegrationTests` |

主工程均有 `.csproj` 构建入口（`dotnet build <工程.csproj>`，会构建声明的依赖）。已验证整个 solution；未逐一验证隔离打包或独立部署。测试工程额外引用实现以构建夹具，不视为生产依赖许可。

```mermaid
flowchart LR
    Web["Vue 应用 / C Layer"] --> API["Platform.Api 组合根"]
    API --> DEF[Definition]
    API --> DATA[BusinessData]
    API --> AUTH[Authorization]
    API --> Q[Query]
    API --> OP[Operation + BEP]
    API --> WF[Workflow]
    API --> UI["Platform.Infrastructure.Ui"]
    DATA --> DEF
    AUTH --> DEF
    Q --> DATA
    Q --> AUTH
    Q --> DEF
    OP --> DATA
    OP --> AUTH
    OP --> DEF
    WF --> OP
    WF --> AUTH
```

当前生产工程图无 Operation → Workflow 的反向工程引用；README 中的双向示意不能作为依赖许可。既存跨模块 Domain 引用（如 `Workflow.Domain → Operation.Domain`、`Query.Application → Definition.Domain`）不是 D 可复制的范式。`PostgresOperationTransactionRunner.UpdateRecordAsync` 在 Operation 基础设施访问业务记录存储：没有引用 `BusinessData.Infrastructure` 不等于没有私表耦合。旧安全边界用例 `ArchitectureBoundaryTests` 检查引用，不覆盖所有 SQL/跨层语义。记录为基线债务，D 不扩散也不在 D0 改写。

## 现状：前端与端到端

| 单元 | 实际依赖和职责 | 对外面 / 测试 / 构建 |
|---|---|---|
| `src/frontend` (`form9-frontend`) | Vue；Vite/TypeScript/Vitest/ESLint 开发依赖。`app-shell` 组装 `designer`、`ui-runtime`、`shared`；`designer/preview` 导入 C renderer/responsive，`ui-runtime/page-host` 依赖共享 API 和契约。不是独立 npm workspace 包。 | `UiDefinition`、组件 Registry、`RuntimePageHost`；`src/frontend/tests`；本包可 `npm --prefix src/frontend run build`，内部目录没有独立构建入口。 |
| `e2e` (`lowcode-platform-e2e`) | 独立 lockfile；Playwright、pg、TypeScript。测试脚本依赖真实 PostgreSQL、后端和前端，不属于生产依赖。 | `node e2e/scripts/run-e2e.mjs`；`e2e/tests/e2e.spec.ts`；包安装独立，执行需完整环境。 |

## 目标与禁止项

```mermaid
flowchart LR
    H["Platform.Api / Worker / app-shell"] --> D2[D2 Definition Engine]
    H --> D3[D3 Runtime]
    H --> D4[D4 Data Designer]
    H --> D5[D5 UI Designer]
    D2 --> D1[D1 Contracts]
    D3 --> D1
    D4 --> D1
    D5 --> D1
    D2 -. "待批准：定义发布、A3、类型与 UI 校验" .-> U[上游公开契约]
    D3 -. "待批准：固定版本、聚合 Operation、发布 UI" .-> U
    D5 --> C[C 设计/运行时公开入口]
    D6[D6 集成/验收] -. "只通过公开入口验证" .-> H
```

| 消费者 | 可直接依赖 | 明确禁止 |
|---|---|---|
| D1 | 版本化基础标准或显式批准的上游 Schema 引用；无业务实现引用 | D2–D6、宿主、数据实现 |
| D2 | D1；经审核的 Definition/BDM/A3/C 校验与供给端口；自己的持久化适配器 | D3/设计器；上游 Domain、内部仓库或表；业务 CRUD |
| D3 | D1；通过发布快照公开端口取工件；A3/BQM/Operation/BEP/Workflow/C 的公开契约 | D2 实现程序集、业务数据写接口、内部事务/SQL/C 第二套渲染 |
| D4 / D5 | D1 客户端契约；D4 使用类型目录，D5 使用 C 公开 API | 互相源码引用；绕过契约调用运行时；复制类型清单或加载未知 UI 组件 |
| D6 / 组合根 | D6 通过宿主的 HTTP、Schema 与真实环境验证；宿主可接线适配器 | 生产引用 D6；宿主变成跨边界业务服务；循环、项目引用或条件导入绕过白名单 |

目标硬门禁检查源引用、编译产物、TS import 与 SQL 所有权。未批准的虚线边目前不可用；不得以引用上游实现类来让图“先跑通”。详见 [CI 方案](D0-TEST-AND-CI-PLAN.md)。
